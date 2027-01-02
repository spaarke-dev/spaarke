using System.Security.Cryptography;
using System.Text;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.Storage;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Tests.Finance.Files;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Onboarding;

/// <summary>spaarke-data-onboarding-r1 task 036c: the staged-report reader (path from the batch id and its report hash, size cap before the read, hash before
/// return) and the onboarding admin options' start-up validation.</summary>
public sealed class OnboardingStagedReportReaderTests
{
    private static readonly Guid Batch = Guid.Parse("0036c000-0000-4000-8000-0000000000b1");
    private const string Container = "onboarding-staging";
    private static readonly byte[] Report = Encoding.UTF8.GetBytes("{\"triggerPolicyHash\":\"x\"}");
    private static readonly string Hash = Convert.ToHexStringLower(SHA256.HashData(Report));
    private static readonly string ReportPath = $"{Batch:D}/reports/validation-{Hash}.json";

    /// <summary>What is no report hash: another case, another length, other characters, a path, and a hash with something beside it.</summary>
    public static TheoryData<string?> NoReportHashes() => new()
    {
        null, "", Hash.ToUpperInvariant(), Hash[..63], Hash + "0", Hash[..63] + "g", $" {Hash}", $"{Hash}\n", Hash[..61] + "../", $"../{Hash}", $"{Hash}/../x",
    };

    private static (OnboardingStagedReportReader Reader, InMemoryBlobGateway Gateway) Reader(int cap = 1024, bool seed = true)
    {
        var gateway = new InMemoryBlobGateway();
        if (seed)
        {
            gateway.Seed(Container, ReportPath, Report);
        }

        return (new OnboardingStagedReportReader(gateway, Container, cap, NullLogger.Instance), gateway);
    }

    [Fact(DisplayName = "036c: the report's path is built from the batch id and its report hash only")]
    public void ThePath_IsBuiltFromTheBatchIdAndItsReportHash()
    {
        OnboardingStagedReportReader.PathOf(Batch, Hash).Should().Be(ReportPath);
        FluentActions.Invoking(() => OnboardingStagedReportReader.PathOf(Guid.Empty, Hash)).Should().Throw<ArgumentException>();
    }

    [Theory(DisplayName = "034 must-fire: a value that is no report hash gives no path and asks storage nothing")]
    [MemberData(nameof(NoReportHashes))]
    public async Task AValueThatIsNoReportHash_IsRefusedBeforeStorage(string? hash)
    {
        var (reader, gateway) = Reader();

        var result = await reader.ReadVerifiedAsync(Batch, hash!, CancellationToken.None);

        result.Should().Be(new OnboardingStagedReport(OnboardingStagedReportStatus.HashInvalid));
        gateway.Calls.Should().BeEmpty();
        FluentActions.Invoking(() => OnboardingStagedReportReader.PathOf(Batch, hash!)).Should().Throw<ArgumentException>();
    }

    [Theory(DisplayName = "034 must-fire: a report under a name without its hash is not read")]
    [InlineData("validation.json")]
    [InlineData("validation-latest.json")]
    public async Task AReportUnderAnotherName_IsNotRead(string name)
    {
        var (reader, gateway) = Reader(seed: false);
        gateway.Seed(Container, $"{Batch:D}/reports/{name}", Report);

        var result = await reader.ReadVerifiedAsync(Batch, Hash, CancellationToken.None);

        result.Status.Should().Be(OnboardingStagedReportStatus.Missing);
        gateway.Calls.Should().OnlyContain(call => call.EndsWith($"{Container}/{ReportPath}", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "036c must-not-fire: a report whose SHA-256 equals the batch's hash is returned")]
    public async Task AMatchingReport_IsVerified()
    {
        var (reader, _) = Reader();

        var result = await reader.ReadVerifiedAsync(Batch, Hash, CancellationToken.None);

        result.Status.Should().Be(OnboardingStagedReportStatus.Verified);
        result.Content.Should().Equal(Report);
    }

    [Fact(DisplayName = "036c must-fire: a report whose SHA-256 differs is refused and its bytes are not returned")]
    public async Task ADifferentReport_IsRefused_AndNotReturned()
    {
        var (reader, gateway) = Reader();
        gateway.Overwrite(Container, ReportPath, Encoding.UTF8.GetBytes("{\"triggerPolicyHash\":\"y\"}"), DateTimeOffset.UtcNow);

        var result = await reader.ReadVerifiedAsync(Batch, Hash, CancellationToken.None);

        result.Status.Should().Be(OnboardingStagedReportStatus.HashMismatch);
        result.Content.Should().BeNull();
    }

    [Fact(DisplayName = "036c must-fire: a report over the cap is refused without being opened")]
    public async Task AReportOverTheCap_IsNotOpened()
    {
        var (reader, gateway) = Reader(cap: Report.Length - 1);

        var result = await reader.ReadVerifiedAsync(Batch, Hash, CancellationToken.None);

        result.Status.Should().Be(OnboardingStagedReportStatus.TooLarge);
        gateway.Calls.Should().NotContain(c => c.StartsWith("open ", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "036c must-not-fire: a report exactly at the cap is read")]
    public async Task AReportAtTheCap_IsRead()
    {
        var (reader, _) = Reader(cap: Report.Length);

        (await reader.ReadVerifiedAsync(Batch, Hash, CancellationToken.None)).Status.Should().Be(OnboardingStagedReportStatus.Verified);
    }

    [Fact(DisplayName = "036c review K3: the read buffer is sized by the report's measured length, not by the cap")]
    public async Task TheReadBuffer_IsSizedByTheReport_NotByTheCap()
    {
        var inner = new InMemoryBlobGateway();
        inner.Seed(Container, ReportPath, Report);
        var gateway = new BufferRecordingGateway(inner);
        var reader = new OnboardingStagedReportReader(gateway, Container, 1024 * 1024, NullLogger.Instance);

        var result = await reader.ReadVerifiedAsync(Batch, Hash, CancellationToken.None);

        result.Status.Should().Be(OnboardingStagedReportStatus.Verified);
        gateway.FirstReadBufferLength.Should().Be(Report.Length + 1, "one byte past the measured length, never the 1 MB cap");
    }

    [Fact(DisplayName = "036c: a report that changed after the size check is not read")]
    public async Task AReportChangedAfterTheSizeCheck_IsNotRead()
    {
        var (reader, gateway) = Reader();
        gateway.BeforeOp = (op, name) =>
        {
            if (op == "open")
            {
                gateway.BeforeOp = null;
                gateway.Overwrite(Container, ReportPath, Encoding.UTF8.GetBytes("{}"), DateTimeOffset.UtcNow);
            }
        };

        var result = await reader.ReadVerifiedAsync(Batch, Hash, CancellationToken.None);

        result.Status.Should().NotBe(OnboardingStagedReportStatus.Verified);
        result.Content.Should().BeNull();
    }

    [Fact(DisplayName = "036c: no report blob is Missing; no staging store is NotConfigured")]
    public async Task MissingAndNotConfigured()
    {
        var (reader, _) = Reader(seed: false);
        (await reader.ReadVerifiedAsync(Batch, Hash, CancellationToken.None)).Status.Should().Be(OnboardingStagedReportStatus.Missing);

        var unconfigured = new OnboardingStagedReportReader(null, Container, 1024, NullLogger.Instance);
        (await unconfigured.ReadVerifiedAsync(Batch, Hash, CancellationToken.None)).Status.Should().Be(OnboardingStagedReportStatus.NotConfigured);
    }

    [Fact(DisplayName = "036c: the production constructor builds no gateway when no staging endpoint is set")]
    public async Task TheProductionConstructor_WithNoEndpoint_IsNotConfigured()
    {
        var reader = new OnboardingStagedReportReader(Options.Create(new OnboardingAdminOptions()), new StubCredential(),
            NullLogger<OnboardingStagedReportReader>.Instance);

        (await reader.ReadVerifiedAsync(Batch, Hash, CancellationToken.None)).Status.Should().Be(OnboardingStagedReportStatus.NotConfigured);
    }

    // ── The pairs (034, slice 10) ──

    [Fact(DisplayName = "034 slice 10: the pairs are read under their own name, with the report's checks")]
    public async Task ThePairs_AreReadUnderTheirOwnName()
    {
        var path = OnboardingStagedReportReader.PairsPathOf(Batch, Hash);
        path.Should().Be($"{Batch:D}/reports/pairs-{Hash}.json");
        var (reader, gateway) = Reader();

        (await reader.ReadPairsAsync(Batch, Hash, CancellationToken.None)).Status.Should().Be(OnboardingStagedReportStatus.Missing, "the report is not the pairs");
        gateway.Seed(Container, path, Report);
        (await reader.ReadPairsAsync(Batch, Hash, CancellationToken.None)).Content.Should().Equal(Report);
        gateway.Overwrite(Container, path, Encoding.UTF8.GetBytes("{}"), DateTimeOffset.UtcNow);
        var changed = await reader.ReadPairsAsync(Batch, Hash, CancellationToken.None);
        changed.Status.Should().Be(OnboardingStagedReportStatus.HashMismatch);
        changed.Content.Should().BeNull();
    }

    [Theory(DisplayName = "034 slice 10 must-fire: a request's value that is no hash asks storage nothing")]
    [MemberData(nameof(NoReportHashes))]
    public async Task PairsUnderNoHash_AreRefusedBeforeStorage(string? hash)
    {
        var (reader, gateway) = Reader();

        (await reader.ReadPairsAsync(Batch, hash!, CancellationToken.None)).Status.Should().Be(OnboardingStagedReportStatus.HashInvalid);
        gateway.Calls.Should().BeEmpty();
        FluentActions.Invoking(() => OnboardingStagedReportReader.PairsPathOf(Batch, hash!)).Should().Throw<ArgumentException>();
    }

    // ── Options ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "036c must-not-fire: unset options validate (an unset team or staging is a runtime refusal, not a start failure)")]
    public void UnsetOptions_Validate() =>
        new OnboardingAdminOptionsValidator().Validate(null, new OnboardingAdminOptions()).Succeeded.Should().BeTrue();

    [Fact(DisplayName = "036c / uac-r2 K-a must-not-fire: a team by id (alone, or with its name and unit beside it), with a managed-identity endpoint, validates")]
    public void WellFormedOptions_Validate()
    {
        var validator = new OnboardingAdminOptionsValidator();
        validator.Validate(null, new OnboardingAdminOptions
        {
            BatchApproverTeamId = Guid.NewGuid().ToString(),
            StagingBlobEndpoint = "https://staging.blob.core.windows.net",
        }).Succeeded.Should().BeTrue();
        validator.Validate(null, new OnboardingAdminOptions
        {
            BatchApproverTeamId = Guid.NewGuid().ToString(),
            BatchApproverTeamName = "Onboarding Batch Approvers",
            BatchApproverBusinessUnitId = Guid.NewGuid().ToString(),
        }).Succeeded.Should().BeTrue();
    }

    [Fact(DisplayName = "uac-r2 K-a must-fire: the approver team by name and business unit alone (no id) fails options validation")]
    public void ANameOnlyTeam_FailsValidation()
    {
        var result = new OnboardingAdminOptionsValidator().Validate(null, new OnboardingAdminOptions
        {
            BatchApproverTeamName = "Onboarding Batch Approvers",
            BatchApproverBusinessUnitId = Guid.NewGuid().ToString(),
        });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("BatchApproverTeamId is required");
    }

    [Fact(DisplayName = "uac-r2 K-a must-fire: the host's start-up validation refuses a name-only approver team (ValidateOnStart); with the id it starts")]
    public void TheStartUpValidation_RefusesANameOnlyTeam()
    {
        static IStartupValidator StartupOf(Dictionary<string, string?> settings) =>
            new ServiceCollection()
                .AddLogging()
                .AddOnboardingAdminModule(new ConfigurationBuilder().AddInMemoryCollection(settings).Build())
                .AddMonitoringModule(new ConfigurationBuilder().AddInMemoryCollection(settings).Build())
                .BuildServiceProvider()
                .GetRequiredService<IStartupValidator>();

        var nameOnly = StartupOf(new()
        {
            ["OnboardingAdmin:BatchApproverTeamName"] = "Onboarding Batch Approvers",
            ["OnboardingAdmin:BatchApproverBusinessUnitId"] = Guid.NewGuid().ToString(),
        });
        FluentActions.Invoking(nameOnly.Validate).Should().Throw<OptionsValidationException>()
            .Which.Message.Should().Contain("BatchApproverTeamId is required");

        var byId = StartupOf(new()
        {
            ["OnboardingAdmin:BatchApproverTeamId"] = Guid.NewGuid().ToString(),
            ["OnboardingAdmin:BatchApproverTeamName"] = "Onboarding Batch Approvers",
            ["OnboardingAdmin:BatchApproverBusinessUnitId"] = Guid.NewGuid().ToString(),
        });
        FluentActions.Invoking(byId.Validate).Should().NotThrow();

        var monitoring = StartupOf(new() { ["MonitoringAdmin:TeamId"] = "not-a-guid" }); // task 043: its own module
        FluentActions.Invoking(monitoring.Validate).Should().Throw<OptionsValidationException>()
            .Which.Message.Should().Contain("MonitoringAdmin:TeamId must be");
    }

    // ── uac-r2 gate (2026-12-09) K-d: four-eyes off is logged at start ───────────────────────────────────────────────

    [Fact(DisplayName = "uac-r2 K-d must-fire: RequireFourEyes=false logs one start-up Warning with ids and flags only")]
    public void FourEyesOff_LogsAWarning_WithIdsAndFlagsOnly()
    {
        var log = new CapturingLogger();
        var team = Guid.NewGuid();

        var result = new OnboardingAdminOptionsValidator(log).Validate(null, new OnboardingAdminOptions
        {
            BatchApproverTeamId = team.ToString(),
            RequireFourEyes = false,
        });

        result.Succeeded.Should().BeTrue("four-eyes off is an owner decision, not a start failure");
        var entry = log.Entries.Should().ContainSingle().Which;
        entry.Level.Should().Be(LogLevel.Warning);
        entry.Message.Should().Contain("RequireFourEyes is False").And.Contain(team.ToString());
        entry.Values.Keys.Should().BeEquivalentTo(new[] { "Section", "RequireFourEyes", "BatchApproverTeamId", "{OriginalFormat}" },
            "only the switch and the team id are logged");
        entry.Values["RequireFourEyes"].Should().Be(false);
        entry.Values["BatchApproverTeamId"].Should().Be(team);
    }

    [Fact(DisplayName = "uac-r2 K-d must-not-fire: four-eyes on (the default) logs nothing")]
    public void FourEyesOn_LogsNothing()
    {
        var log = new CapturingLogger();

        new OnboardingAdminOptionsValidator(log).Validate(null, new OnboardingAdminOptions { BatchApproverTeamId = Guid.NewGuid().ToString() })
            .Succeeded.Should().BeTrue();

        log.Entries.Should().BeEmpty();
    }

    /// <summary>Records every entry the validator logs: level, formatted message and the structured values.</summary>
    private sealed class CapturingLogger : ILogger<OnboardingAdminOptionsValidator>
    {
        public List<(LogLevel Level, string Message, Dictionary<string, object?> Values)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception),
                state is IEnumerable<KeyValuePair<string, object?>> values ? values.ToDictionary(v => v.Key, v => v.Value) : []));
    }

    public static TheoryData<string> BadOptions() => new()
    {
        "team-id-not-a-guid", "team-id-empty-guid", "name-without-unit", "unit-without-name", "name-and-unit-without-id", "endpoint-with-key",
        "endpoint-http", "container-invalid", "cap-zero", "cap-too-large", "baseline-cap-zero", "baseline-cap-negative",
    };

    [Theory(DisplayName = "036c must-fire: a malformed option fails at start")]
    [MemberData(nameof(BadOptions))]
    public void MalformedOptions_Fail(string shape)
    {
        var options = shape switch
        {
            "team-id-not-a-guid" => new OnboardingAdminOptions { BatchApproverTeamId = "approvers" },
            "team-id-empty-guid" => new OnboardingAdminOptions { BatchApproverTeamId = Guid.Empty.ToString() },
            "name-without-unit" => new OnboardingAdminOptions { BatchApproverTeamName = "Approvers" },
            "unit-without-name" => new OnboardingAdminOptions { BatchApproverBusinessUnitId = Guid.NewGuid().ToString() },
            "name-and-unit-without-id" => new OnboardingAdminOptions
            {
                BatchApproverTeamName = "Approvers",
                BatchApproverBusinessUnitId = Guid.NewGuid().ToString(),
            },
            "endpoint-with-key" => new OnboardingAdminOptions { StagingBlobEndpoint = "DefaultEndpointsProtocol=https;AccountName=a;AccountKey=b" },
            "endpoint-http" => new OnboardingAdminOptions { StagingBlobEndpoint = "http://staging.blob.core.windows.net" },
            "container-invalid" => new OnboardingAdminOptions { StagingContainer = "Bad_Name" },
            "cap-zero" => new OnboardingAdminOptions { MaxReportBytes = 0 },
            "baseline-cap-zero" => new OnboardingAdminOptions { BaselineCap = 0 },
            "baseline-cap-negative" => new OnboardingAdminOptions { BaselineCap = -1 },
            _ => new OnboardingAdminOptions { MaxReportBytes = OnboardingAdminOptions.MaxMaxReportBytes + 1 },
        };

        new OnboardingAdminOptionsValidator().Validate(null, options).Failed.Should().BeTrue();
    }

    [Theory(DisplayName = "045: the cap of the baseline pass is set or empty, and has no default")]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(250)]
    public void BaselineCap_SetOrEmpty_IsValid(int? cap)
    {
        new OnboardingAdminOptions().BaselineCap.Should().BeNull();
        new OnboardingAdminOptionsValidator().Validate(null, new OnboardingAdminOptions { BaselineCap = cap }).Succeeded.Should().BeTrue();
    }

    /// <summary>Delegates to <see cref="InMemoryBlobGateway"/> and records the buffer length of the first read of an opened stream.</summary>
    private sealed class BufferRecordingGateway(InMemoryBlobGateway inner) : BlobGateway
    {
        public int? FirstReadBufferLength { get; private set; }

        public override Task UploadAsync(string container, string blobName, BinaryData content, string? contentType, CancellationToken cancellationToken) =>
            inner.UploadAsync(container, blobName, content, contentType, cancellationToken);

        public override Task<BlobCreateResult> CreateIfNotExistsAsync(string container, string blobName, Stream content, string? contentType,
            IReadOnlyDictionary<string, string> metadata, CancellationToken cancellationToken) =>
            inner.CreateIfNotExistsAsync(container, blobName, content, contentType, metadata, cancellationToken);

        public override Task<BlobOverwriteResult> OverwriteIfMatchAsync(string container, string blobName, Stream content, string? contentType,
            IReadOnlyDictionary<string, string> metadata, Azure.ETag ifMatch, CancellationToken cancellationToken) =>
            inner.OverwriteIfMatchAsync(container, blobName, content, contentType, metadata, ifMatch, cancellationToken);

        public override Task<(BinaryData Content, string? ContentType)?> DownloadContentAsync(string container, string blobName, CancellationToken cancellationToken) =>
            inner.DownloadContentAsync(container, blobName, cancellationToken);

        public override async Task<Stream?> OpenReadAsync(string container, string blobName, Azure.ETag? ifMatch, CancellationToken cancellationToken) =>
            await inner.OpenReadAsync(container, blobName, ifMatch, cancellationToken).ConfigureAwait(false) is { } stream
                ? new RecordingStream(stream, length => FirstReadBufferLength ??= length)
                : null;

        public override Task<BlobPropertiesInfo?> GetPropertiesAsync(string container, string blobName, CancellationToken cancellationToken) =>
            inner.GetPropertiesAsync(container, blobName, cancellationToken);

        public override Task<IReadOnlyDictionary<string, string>?> GetTagsAsync(string container, string blobName, CancellationToken cancellationToken) =>
            inner.GetTagsAsync(container, blobName, cancellationToken);

        public override IAsyncEnumerable<BlobListingItem> ListAsync(string container, string prefix, bool includeMetadata, CancellationToken cancellationToken) =>
            inner.ListAsync(container, prefix, includeMetadata, cancellationToken);

        public override Task<bool> DeleteIfExistsAsync(string container, string blobName, Azure.ETag? ifMatch, CancellationToken cancellationToken) =>
            inner.DeleteIfExistsAsync(container, blobName, ifMatch, cancellationToken);

        private sealed class RecordingStream(Stream inner, Action<int> onRead) : Stream
        {
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => inner.Length;
            public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override int Read(byte[] buffer, int offset, int count)
            {
                onRead(count);
                return inner.Read(buffer, offset, count);
            }

            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                onRead(buffer.Length);
                return inner.ReadAsync(buffer, cancellationToken);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) inner.Dispose();
                base.Dispose(disposing);
            }
        }
    }

    private sealed class StubCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("no token in tests");

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("no token in tests");
    }
}
