using System.IO.Compression;
using System.Text;
using Azure;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using FluentAssertions;
using Sprk.Onboarding.Job.Staging;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Staging;

/// <summary>The contract suite against the in-memory reference store (always runs).</summary>
public class InMemoryStagingStoreTests : StagingStoreContractTests
{
    private readonly InMemoryStagingStore _store = new();

    protected override IStagingStore Store => _store;

    protected override Task<byte[]?> StoredAsync(string name) => Task.FromResult(_store.Stored(name));

    protected override Task PlantAsync(string name, byte[] content)
    {
        _store.Plant(name, content);
        return Task.CompletedTask;
    }

    protected override TestLogs Logs { get; } = new();
}

/// <summary>
/// Reaches the Azurite blob emulator the Blob contract tests run against. The address defaults to the emulator's well-known
/// development storage shorthand (<c>UseDevelopmentStorage=true</c>, no key in the repo); set
/// <c>ONBOARDING_AZURITE_CONNECTION_STRING</c> to point elsewhere. Locally the tests SKIP, naming the reason, when the emulator
/// is unreachable (also under a generic <c>CI=true</c>, for example the advisory solution run, which has no emulator); only
/// <c>ONBOARDING_REQUIRE_AZURITE=true</c>, which the image workflow sets after starting Azurite, makes an unreachable emulator FAIL them.
/// </summary>
internal static class Azurite
{
    private const string ConnectionStringVariable = "ONBOARDING_AZURITE_CONNECTION_STRING";
    private const string DefaultAddress = "UseDevelopmentStorage=true";

    private static readonly Lazy<(BlobServiceClient? Service, string? Failure)> Probe = new(() =>
    {
        try
        {
            var connection = Environment.GetEnvironmentVariable(ConnectionStringVariable);
            var service = new BlobServiceClient(string.IsNullOrWhiteSpace(connection) ? DefaultAddress : connection, ProbeOptions());
            service.GetPropertiesAsync().GetAwaiter().GetResult();
            return (new BlobServiceClient(string.IsNullOrWhiteSpace(connection) ? DefaultAddress : connection), null);
        }
        catch (Exception ex)
        {
            return (null, $"Azurite is not reachable ({ex.GetType().Name}). Start it (docker run -p 10000:10000 mcr.microsoft.com/azure-storage/azurite:3.35.0 azurite-blob --blobHost 0.0.0.0 --skipApiVersionCheck) or set {ConnectionStringVariable}.");
        }
    });

    internal const string RequireVariable = "ONBOARDING_REQUIRE_AZURITE";

    /// <summary>Pure: only an explicit <c>true</c> in <see cref="RequireVariable"/> makes the emulator required. <c>CI</c> alone does not.</summary>
    internal static bool IsRequired(string? requireValue) =>
        string.Equals(requireValue, "true", StringComparison.OrdinalIgnoreCase);

    private static bool Required => IsRequired(Environment.GetEnvironmentVariable(RequireVariable));

    /// <summary>The emulator's service client; skips the test (or fails it where Azurite is required) when it cannot be reached.</summary>
    public static BlobServiceClient Service()
    {
        var (service, failure) = Probe.Value;
        if (service is not null)
        {
            return service;
        }

        if (Required)
        {
            throw new InvalidOperationException($"{failure} The Blob contract tests are required here.");
        }

        Skip.If(true, failure);
        throw new InvalidOperationException("unreachable");
    }

    /// <summary>A service client over the same emulator with caller-supplied client options (for example a fault-injecting pipeline policy).</summary>
    public static BlobServiceClient Service(BlobClientOptions options)
    {
        Service(); // skips or fails exactly like the plain overload
        var connection = Environment.GetEnvironmentVariable(ConnectionStringVariable);
        return new BlobServiceClient(string.IsNullOrWhiteSpace(connection) ? DefaultAddress : connection, options);
    }

    private static BlobClientOptions ProbeOptions()
    {
        var options = new BlobClientOptions();
        options.Retry.MaxRetries = 0;
        options.Retry.NetworkTimeout = TimeSpan.FromSeconds(3);
        return options;
    }
}

/// <summary>Needs no emulator: when an unreachable Azurite fails the Blob tests instead of skipping them.</summary>
public class AzuriteRequirementTests
{
    [Theory]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData("false", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlyTheExplicitRequireFlag_MakesAzuriteRequired(string? value, bool expected)
    {
        Azurite.IsRequired(value).Should().Be(expected);
    }
}

/// <summary>
/// Faults the part upload at the transport. <see cref="FaultKind.Replay"/> sends the same signed request a second time after the first
/// succeeded (a lost response, then the SDK resend). <see cref="FaultKind.Rival"/> first runs <see cref="RivalWrite"/> (another writer
/// storing the part under ANOTHER upload id), then sends the real request. Added right before the transport, so signing is untouched.
/// </summary>
internal sealed class UploadFaultPolicy : HttpPipelinePolicy
{
    public enum FaultKind { Replay, Rival }

    private readonly FaultKind _kind;

    public UploadFaultPolicy(FaultKind kind) => _kind = kind;

    public int PutBlobCount { get; private set; }

    public Func<Task>? RivalWrite { get; set; }

    public override void Process(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline) =>
        ProcessAsync(message, pipeline).AsTask().GetAwaiter().GetResult();

    public override async ValueTask ProcessAsync(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline)
    {
        var isPartUpload = message.Request.Method == RequestMethod.Put
            && !message.Request.Uri.ToString().Contains("comp=", StringComparison.Ordinal)
            && message.Request.Headers.TryGetValue("x-ms-meta-" + BlobStagingStore.UploadIdMetadataKey, out _);
        if (!isPartUpload)
        {
            await ProcessNextAsync(message, pipeline).ConfigureAwait(false);
            return;
        }

        PutBlobCount++;
        if (_kind == FaultKind.Rival)
        {
            await RivalWrite!().ConfigureAwait(false);
            await ProcessNextAsync(message, pipeline).ConfigureAwait(false);
            return;
        }

        await ProcessNextAsync(message, pipeline).ConfigureAwait(false);
        // The response is "lost": the same request goes out again and meets the blob the first send created.
        await ProcessNextAsync(message, pipeline).ConfigureAwait(false);
    }
}

/// <summary>The contract suite against <see cref="BlobStagingStore"/> on Azurite, plus the Blob-only behaviours.</summary>
public class BlobStagingStoreTests : StagingStoreContractTests, IAsyncLifetime
{
    private readonly TestLogs _logs = new();
    private BlobContainerClient? _container;
    private BlobStagingStore? _store;

    protected override IStagingStore Store => _store ?? throw new InvalidOperationException("Not initialised.");

    protected override TestLogs Logs => _logs;

    protected override async Task<byte[]?> StoredAsync(string name)
    {
        var blob = _container!.GetBlobClient(name);
        return (await blob.ExistsAsync()).Value ? (await blob.DownloadContentAsync()).Value.Content.ToArray() : null;
    }

    protected override Task PlantAsync(string name, byte[] content) => _container!.GetBlobClient(name).UploadAsync(BinaryData.FromBytes(content));

    public async Task InitializeAsync()
    {
        var service = Azurite.Service();
        _container = service.GetBlobContainerClient($"onb-test-{Guid.NewGuid():N}");
        await _container.CreateAsync();
        _store = new BlobStagingStore(_container, _logs.For<BlobStagingStore>());
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DeleteIfExistsAsync();
        }
    }

    [SkippableFact]
    public async Task Blob_PartIsStoredAsGzipNdjson_AtTheDocumentedName()
    {
        await Store.WriteRowsAsync(BatchA, StagingArea.Raw, "sprk_matter", 7, Rows(0, 3));

        var blob = _container!.GetBlobClient($"{BatchA:D}/raw/sprk_matter/00007.ndjson.gz");
        (await blob.ExistsAsync()).Value.Should().BeTrue();
        await using var stream = await blob.OpenReadAsync();
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        var lines = (await reader.ReadToEndAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        lines.Should().HaveCount(3);
        lines[0].Should().StartWith("{\"id\":0,");
    }

    [SkippableFact]
    public async Task Blob_ReportAndLedger_AreStoredAtTheDocumentedNames()
    {
        await Store.PutReportAsync(BatchA, StagingReportName.MappingSummary, Json("{}"));
        await Store.AppendLedgerEntryAsync(BatchA, "sprk_event", "00002-ff", Json("{}"));

        (await _container!.GetBlobClient($"{BatchA:D}/reports/mapping-summary.json").ExistsAsync()).Value.Should().BeTrue();
        (await _container.GetBlobClient($"{BatchA:D}/ledger/sprk_event/00002-ff.json").ExistsAsync()).Value.Should().BeTrue();
    }

    [SkippableFact]
    public async Task Blob_AStrayBlobUnderARowsPrefix_IsIgnoredByReadsAndListings()
    {
        await Store.WriteRowsAsync(BatchA, StagingArea.Raw, "t", 1, Rows(0, 2));
        await _container!.GetBlobClient($"{BatchA:D}/raw/t/notes.txt").UploadAsync(BinaryData.FromString("stray"));
        await _container.GetBlobClient($"{BatchA:D}/raw/Bad_Table/00001.ndjson.gz").UploadAsync(BinaryData.FromString("stray"));

        (await ToListAsync(Store.ReadRowsAsync(BatchA, StagingArea.Raw, "t"))).Should().HaveCount(2);
        (await Store.ListTablesAsync(BatchA, StagingArea.Raw)).Should().Equal("t");
    }

    [SkippableFact]
    public async Task Blob_ACorruptPart_FailsWithTheCorruptCode_NamingNoContent()
    {
        await _container!.GetBlobClient($"{BatchA:D}/raw/t/00001.ndjson.gz").UploadAsync(BinaryData.FromString($"not gzip {SentinelValue}"));

        var act = () => ToListAsync(Store.ReadRowsAsync(BatchA, StagingArea.Raw, "t"));

        var thrown = (await act.Should().ThrowAsync<StagingException>()).Which;
        thrown.Code.Should().Be(StagingErrorCodes.PartCorrupt);
        thrown.Message.Should().NotContain(SentinelValue);
        Logs.Lines.Should().NotContain(l => l.Contains(SentinelValue));
    }

    [SkippableFact]
    public async Task Blob_APartThatIsNotValidRows_FailsWithTheCorruptCode()
    {
        await using var buffer = new MemoryStream();
        await using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
        {
            await gzip.WriteAsync(Encoding.UTF8.GetBytes($"[\"{SentinelValue}\"]\n"));
        }

        buffer.Position = 0;
        await _container!.GetBlobClient($"{BatchA:D}/raw/t/00001.ndjson.gz").UploadAsync(buffer);

        var act = () => ToListAsync(Store.ReadRowsAsync(BatchA, StagingArea.Raw, "t"));

        var thrown = (await act.Should().ThrowAsync<StagingException>()).Which;
        thrown.Code.Should().Be(StagingErrorCodes.PartCorrupt);
        thrown.Message.Should().NotContain(SentinelValue);
    }

    [SkippableFact]
    public async Task Blob_TwoWritersOfTheSamePart_ExactlyOneWins()
    {
        var writes = Enumerable.Range(0, 6)
            .Select(i => Task.Run(async () =>
            {
                try
                {
                    await Store.WriteRowsAsync(BatchA, StagingArea.Raw, "t", 1, Rows(i * 100, 5));
                    return (Won: true, Code: (string?)null);
                }
                catch (StagingException ex)
                {
                    return (Won: false, Code: ex.Code);
                }
            }))
            .ToList();

        var results = await Task.WhenAll(writes);

        results.Count(r => r.Won).Should().Be(1);
        results.Where(r => !r.Won).Should().OnlyContain(r => r.Code == StagingErrorCodes.PartExists);
        (await ToListAsync(Store.ReadRowsAsync(BatchA, StagingArea.Raw, "t", 1))).Should().HaveCount(5);
    }

    [SkippableFact]
    public async Task Blob_TwoAppendersOfTheSameLedgerEntry_WithDifferentContent_ExactlyOneWins()
    {
        var appends = Enumerable.Range(0, 5)
            .Select(i => Task.Run(async () =>
            {
                try
                {
                    await Store.AppendLedgerEntryAsync(BatchA, "t", "chunk-1", Json($"{{\"writer\":{i}}}"));
                    return true;
                }
                catch (StagingException ex) when (ex.Code == StagingErrorCodes.LedgerConflict)
                {
                    return false;
                }
            }))
            .ToList();

        var results = await Task.WhenAll(appends);

        results.Count(won => won).Should().Be(1);
        (await ToListAsync(Store.ReadLedgerAsync(BatchA, "t"))).Should().ContainSingle();
    }
}

/// <summary>Needs no emulator: what a listing of the ledger area and the downloads after it say together.</summary>
public class BlobStagingStoreLedgerListingTests
{
    private static readonly Guid Batch = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");

    [Fact]
    public async Task AListedEntryThatIsNotFound_StopsTheReadOfTheTable_AndASingleOneIsNone()
    {
        var store = Store(listed: ["c-1.json", "c-2.json", "c-3.json"], stored: ["c-1.json", "c-3.json"]);

        var read = () => ReadAsync(store);

        (await read.Should().ThrowAsync<StagingException>()).Which.Code.Should().Be(StagingErrorCodes.LedgerUnreadable);
        (await ReadAsync(store, "c-2")).Should().BeEmpty();
        (await ReadAsync(store, "c-1")).Should().Equal("c-1");
    }

    [Fact]
    public async Task AListedNameThatIsNoChunkId_StopsTheReadOfTheTable_BeforeAnEntryIsGiven()
    {
        var store = Store(listed: ["c-1.json", "Odd Name.json"], stored: ["c-1.json", "Odd Name.json"]);
        var given = new List<string>();

        var read = () => ReadAsync(store, given: given);

        (await read.Should().ThrowAsync<StagingException>()).Which.Code.Should().Be(StagingErrorCodes.LedgerUnreadable);
        given.Should().BeEmpty();
    }

    [Fact]
    public async Task AWholeTable_IsReadInTheOrderOfTheListing()
    {
        var store = Store(listed: ["c-1.json", "c-2.json"], stored: ["c-1.json", "c-2.json"]);

        (await ReadAsync(store)).Should().Equal("c-1", "c-2");
    }

    private static BlobStagingStore Store(string[] listed, string[] stored)
    {
        var prefix = StagingPaths.LedgerPrefix(Batch, "t");
        return new(new FakeContainer([.. listed.Select(name => prefix + name)], [.. stored.Select(name => prefix + name)]), new TestLogs().For<BlobStagingStore>());
    }

    private static async Task<List<string>> ReadAsync(BlobStagingStore store, string? chunkId = null, List<string>? given = null)
    {
        given ??= [];
        await foreach (var entry in store.ReadLedgerAsync(Batch, "t", chunkId))
        {
            given.Add(entry.ChunkId);
        }

        return given;
    }

    private sealed class FakeContainer(string[] listed, string[] stored) : BlobContainerClient
    {
        public override AsyncPageable<BlobItem> GetBlobsAsync(
            BlobTraits traits = BlobTraits.None, BlobStates states = BlobStates.None, string? prefix = null, CancellationToken cancellationToken = default) =>
            AsyncPageable<BlobItem>.FromPages(
            [
                Page<BlobItem>.FromValues(
                    [.. listed.Where(name => name.StartsWith(prefix ?? string.Empty, StringComparison.Ordinal)).Select(name => BlobsModelFactory.BlobItem(name: name))],
                    null, new FakeResponse()),
            ]);

        public override BlobClient GetBlobClient(string blobName) => new FakeBlob(stored.Contains(blobName));
    }

    private sealed class FakeBlob(bool isThere) : BlobClient
    {
        public override Task<Response<BlobDownloadResult>> DownloadContentAsync(CancellationToken cancellationToken) => isThere
            ? Task.FromResult(Response.FromValue(BlobsModelFactory.BlobDownloadResult(BinaryData.FromString("{}")), new FakeResponse()))
            : throw new RequestFailedException(404, "Test.", BlobErrorCode.BlobNotFound.ToString(), null);
    }

    private sealed class FakeResponse : Response
    {
        public override int Status => 200;
        public override string ReasonPhrase => "OK";
        public override Stream? ContentStream { get; set; }
        public override string ClientRequestId { get; set; } = string.Empty;
        public override void Dispose() { }
        protected override bool ContainsHeader(string name) => false;
        protected override IEnumerable<HttpHeader> EnumerateHeaders() => [];
        protected override bool TryGetHeader(string name, out string value) { value = string.Empty; return false; }
        protected override bool TryGetHeaderValues(string name, out IEnumerable<string> values) { values = []; return false; }
    }
}

/// <summary>A part write whose upload is sent twice (a lost response, then the SDK resend) must not fail a completed stage.</summary>
public class BlobStagingStoreUploadRetryTests : IAsyncLifetime
{
    private static readonly Guid Batch = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");
    private const string Sentinel = "SENTINEL-CUSTOMER-VALUE-7731";

    private readonly TestLogs _logs = new();
    private BlobContainerClient? _container;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DeleteIfExistsAsync();
        }
    }

    private async Task<BlobStagingStore> StoreWithAsync(UploadFaultPolicy policy)
    {
        var options = new BlobClientOptions();
        options.AddPolicy(policy, HttpPipelinePosition.BeforeTransport);
        _container = Azurite.Service(options).GetBlobContainerClient($"onb-test-{Guid.NewGuid():N}");
        await _container.CreateAsync();
        var rival = Azurite.Service().GetBlobContainerClient(_container.Name); // a client without the fault policy
        policy.RivalWrite = () => rival.GetBlobClient($"{Batch:D}/raw/t/00001.ndjson.gz")
            .UploadAsync(BinaryData.FromString("rival part"), new BlobUploadOptions { Metadata = new Dictionary<string, string> { [BlobStagingStore.UploadIdMetadataKey] = "rival" } });
        return new BlobStagingStore(_container, _logs.For<BlobStagingStore>());
    }

    private static async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> Rows(int count)
    {
        await Task.CompletedTask;
        for (var i = 0; i < count; i++)
        {
            yield return new Dictionary<string, object?> { ["id"] = i, ["name"] = Sentinel };
        }
    }

    [SkippableFact]
    public async Task ASendRepeatedAfterALostResponse_WithTheSameUploadId_IsSuccess()
    {
        var policy = new UploadFaultPolicy(UploadFaultPolicy.FaultKind.Replay);
        var store = await StoreWithAsync(policy);

        var written = await store.WriteRowsAsync(Batch, StagingArea.Raw, "t", 1, Rows(4));

        written.Should().Be(4);
        policy.PutBlobCount.Should().Be(1);
        var read = new List<IReadOnlyDictionary<string, object?>>();
        await foreach (var row in store.ReadRowsAsync(Batch, StagingArea.Raw, "t", 1))
        {
            read.Add(row);
        }

        read.Should().HaveCount(4);
        _logs.Lines.Should().NotContain(l => l.Contains(Sentinel));
    }

    [SkippableFact]
    public async Task APartStoredUnderAnotherUploadId_IsStillPartExists()
    {
        var policy = new UploadFaultPolicy(UploadFaultPolicy.FaultKind.Rival);
        var store = await StoreWithAsync(policy);

        var act = () => store.WriteRowsAsync(Batch, StagingArea.Raw, "t", 1, Rows(4));

        (await act.Should().ThrowAsync<StagingException>()).Which.Code.Should().Be(StagingErrorCodes.PartExists);
        (await _container!.GetBlobClient($"{Batch:D}/raw/t/00001.ndjson.gz").GetPropertiesAsync()).Value.Metadata
            .Should().Contain(BlobStagingStore.UploadIdMetadataKey, "rival");
        _logs.Lines.Should().NotContain(l => l.Contains(Sentinel));
    }
}

/// <summary>Needs no emulator: a bad argument must fail before any request is sent, so an unreachable store never sees it.</summary>
public class BlobStagingStoreArgumentTests
{
    private static readonly Guid Batch = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");

    private static BlobStagingStore UnreachableStore()
    {
        var options = new BlobClientOptions();
        options.Retry.MaxRetries = 0;
        options.Retry.NetworkTimeout = TimeSpan.FromSeconds(2);
        // Nothing listens on port 1: any request would fail with a transport error, not an ArgumentException.
        var container = new BlobContainerClient(new Uri("http://127.0.0.1:1/unreachable"), options);
        return new BlobStagingStore(container, new TestLogs().For<BlobStagingStore>());
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData("..")]
    [InlineData("UPPER")]
    [InlineData("")]
    public async Task BadTableName_IsRefusedBeforeAnyRequest(string table)
    {
        var store = UnreachableStore();

        var write = () => store.WriteRowsAsync(Batch, StagingArea.Raw, table, 1, Empty());
        var read = () => Drain(store.ReadRowsAsync(Batch, StagingArea.Raw, table));
        var ledger = () => store.AppendLedgerEntryAsync(Batch, table, "c", BinaryData.FromString("{}"));

        await write.Should().ThrowAsync<ArgumentException>();
        await read.Should().ThrowAsync<ArgumentException>();
        await ledger.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task EmptyBatch_UndefinedReport_AndBadChunk_AreRefusedBeforeAnyRequest()
    {
        var store = UnreachableStore();

        var emptyBatch = () => store.ListTablesAsync(Guid.Empty, StagingArea.Raw);
        var validation = () => store.PutValidationReportAsync(Guid.Empty, BinaryData.FromString("{}"));
        var textFile = () => store.PutTextFileAsync(Guid.Empty, (_, _) => Task.CompletedTask);
        var report = () => store.PutReportAsync(Batch, (StagingReportName)42, BinaryData.FromString("{}"));
        var chunk = () => store.AppendLedgerEntryAsync(Batch, "t", "../x", BinaryData.FromString("{}"));

        await emptyBatch.Should().ThrowAsync<ArgumentException>();
        await validation.Should().ThrowAsync<ArgumentException>();
        await textFile.Should().ThrowAsync<ArgumentException>();
        await report.Should().ThrowAsync<ArgumentException>();
        await chunk.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task AValidCall_DoesReachTheTransport_SoTheTestsAboveProveSomething()
    {
        var store = UnreachableStore();

        var act = () => store.ListTablesAsync(Batch, StagingArea.Raw);

        (await act.Should().ThrowAsync<Exception>()).Which.Should().NotBeOfType<ArgumentException>();
    }

    private static async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> Empty()
    {
        await Task.CompletedTask;
        yield break;
    }

    private static async Task Drain(IAsyncEnumerable<IReadOnlyDictionary<string, object?>> rows)
    {
        await foreach (var _ in rows)
        {
        }
    }
}
