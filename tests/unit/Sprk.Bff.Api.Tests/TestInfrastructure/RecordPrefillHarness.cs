// Shared set-up of the RecordPrefill job tests (spaarkeai-mcp-bff-api-r3 task 023): the real RecordDraftStore over the in-memory tenant
// cache, the REAL MatterPreFillService / ProjectPreFillService, the real IdempotencyService over an in-memory IDistributedCache, and
// doubles only at module boundaries: the cache's faults, the text extractor, the Binding resolver, the pre-fill AI facade and job
// submission. Used by RecordPrefillJobHandlerTests (data-mutation), RecordPrefillJobTenantIsolationTests (tenant) and RecordPrefillJobIdempotencyTests (regression).

using System.Collections.Concurrent;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Services.Records.Jobs;
using Sprk.Bff.Api.Services.Workspace;
using Sprk.Bff.Api.Tests.Services.Records;

namespace Sprk.Bff.Api.Tests.Shared.Records;

internal sealed class RecordPrefillHarness
{
    public const string TenantId = "11111111-1111-4111-8111-111111111111";
    public const string OtherTenant = "22222222-2222-4222-8222-222222222222";
    public const string Oid = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";
    public const string OtherOid = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb";

    // Sentinels: each must never appear in any log line, the job payload or a model-visible string.
    public const string FileNameSentinel = "SENTINEL-FILENAME-023-b81f.pdf";
    public const string HintSentinel = "SENTINEL-HINT-023-6c2d";
    public const string TextSentinel = "SENTINEL-EXTRACTED-TEXT-023-91ae";
    public const string ModelSentinel = "SENTINEL-MODEL-OUTPUT-023-d47b";
    public const string ExceptionSentinel = "SENTINEL-EXCEPTION-MESSAGE-023-5f0c";

    public static readonly RecordDraftOwner Owner = RecordDraftOwner.TryCreate(TenantId, Oid)!;

    private readonly Mock<ITextExtractor> _extractor = new();

    public RecordPrefillHarness(FakeTimeProvider? time = null)
    {
        Time = time ?? new FakeTimeProvider(new DateTimeOffset(2026, 12, 13, 9, 0, 0, TimeSpan.Zero));
        Cache = new RecordingTenantCache();
        Stages = new StageHistoryCache(Cache);
        Store = new RecordDraftStore(Stages, Log<RecordDraftStore>(), Time);
        LockRedis = new LockRedis(Time);
        Idempotency = new IdempotencyService(
            new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())),
            LockRedis.NewStore(),
            Log<IdempotencyService>(),
            Time);

        _extractor.Setup(t => t.IsSupported(It.IsAny<string>())).Returns(true);
        _extractor
            .Setup(t => t.ExtractAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<Stream, string, CancellationToken>((stream, name, _) =>
            {
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                ExtractorInputs.Add((name, copy.ToArray()));
            })
            .Returns(() => ExtractorFault is { } fault ? Task.FromException<TextExtractionResult>(fault) : Task.FromResult(ExtractedText is null
                ? new TextExtractionResult { Success = false }
                : new TextExtractionResult { Success = true, Text = ExtractedText }));

        Routing
            .Setup(r => r.ResolveActionAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult(ActionId));

        Ai
            .Setup(a => a.RunPrefillActionAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns<string, string, string, string?, string?, CancellationToken>((consumerType, text, name, tenant, trace, ct) =>
            {
                AiCalls.Add((consumerType, tenant, trace));
                OnAi?.Invoke();
                return AiAnswer(ct);
            });
    }

    public FakeTimeProvider Time { get; }

    public RecordingTenantCache Cache { get; }

    public StageHistoryCache Stages { get; }

    public RecordDraftStore Store { get; }

    /// <summary>The Redis that holds the processing locks (#4300).</summary>
    public LockRedis LockRedis { get; }

    public IIdempotencyService Idempotency { get; }

    public Mock<IConsumerRoutingService> Routing { get; } = new();

    public Mock<IWorkspacePrefillAi> Ai { get; } = new();

    public ConcurrentQueue<string> Lines { get; } = new();

    public ConcurrentBag<(string FileName, byte[] Bytes)> ExtractorInputs { get; } = [];

    public ConcurrentBag<(string ConsumerType, string? TenantId, string? Trace)> AiCalls { get; } = [];

    /// <summary>The Action the Binding names; <c>null</c> = no Action bound.</summary>
    public Guid? ActionId { get; set; } = Guid.Parse("7a7a7a7a-7a7a-47a7-87a7-7a7a7a7a7a7a");

    /// <summary>When set, the text extractor throws it.</summary>
    public Exception? ExtractorFault { get; set; }

    /// <summary>The text the extractor returns; <c>null</c> = nothing extracted.</summary>
    public string? ExtractedText { get; set; } = $"An engagement letter. {TextSentinel}";

    /// <summary>What the bound Action returns (default: all four pre-fill fields, values carrying the model sentinel).</summary>
    public Func<CancellationToken, Task<JsonElement>> AiAnswer { get; set; } = _ => Task.FromResult(JsonSerializer.SerializeToElement(new
    {
        matterName = $"Matter {ModelSentinel}",
        matterDescription = $"Described {ModelSentinel}",
        matterTypeName = "Litigation",
        practiceAreaName = "Employment",
        projectName = $"Project {ModelSentinel}",
        projectDescription = $"Project described {ModelSentinel}",
        projectTypeName = "Review",
        confidence = 0.8,
    }));

    /// <summary>Runs when the bound Action is called (the "extracting" moment).</summary>
    public Action? OnAi { get; set; }

    public int AiCallCount => AiCalls.Count;

    public ILogger<T> Log<T>() => new SharedLogger<T>(Lines);

    /// <summary><c>Analysis:Enabled</c>. When <c>false</c> the services get the stand-in DI registers then: <see cref="NullWorkspacePrefillAi"/>.</summary>
    public bool AnalysisEnabled { get; set; } = true;

    /// <summary><c>DocumentIntelligence:Enabled</c>. When <c>false</c> DI registers <see cref="NullTextExtractor"/> and <see cref="NullWorkspacePrefillAi"/>.</summary>
    public bool DocumentIntelligenceEnabled { get; set; } = true;

    private ITextExtractor Extractor => DocumentIntelligenceEnabled ? _extractor.Object : new NullTextExtractor(Log<NullTextExtractor>());

    private IWorkspacePrefillAi PrefillAi =>
        AnalysisEnabled && DocumentIntelligenceEnabled ? Ai.Object : new NullWorkspacePrefillAi(Log<NullWorkspacePrefillAi>());

    public MatterPreFillService Matter() => new(Extractor, Routing.Object, Log<MatterPreFillService>(), PrefillAi);

    public ProjectPreFillService Project() => new(Extractor, Routing.Object, Log<ProjectPreFillService>(), PrefillAi);

    public RecordPrefillJobHandler Handler() => new(Store, Matter(), Project(), Idempotency, Log<RecordPrefillJobHandler>(), Time);

    public Mock<JobSubmissionService> Jobs(List<JobContract> submitted)
    {
        var options = new Mock<IOptions<ServiceBusOptions>>();
        options.Setup(o => o.Value).Returns(new ServiceBusOptions());
        var jobs = new Mock<JobSubmissionService>(
            MockBehavior.Loose, options.Object, Mock.Of<ILogger<JobSubmissionService>>(), new Mock<ServiceBusClient>().Object);
        jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Callback<JobContract, CancellationToken>((job, _) => submitted.Add(job))
            .Returns(Task.CompletedTask);
        return jobs;
    }

    public RecordPrefillQueue Queue(Mock<JobSubmissionService> jobs) => new(jobs.Object, Store, Time, Log<RecordPrefillQueue>());

    /// <summary>A draft with <paramref name="files"/> files (the first named with the sentinel) and a sentinel hint.</summary>
    public async Task<RecordDraft> CreateDraftAsync(
        RecordDraftKind kind = RecordDraftKind.Create,
        string recordType = RecordFieldSets.Matter,
        int files = 1,
        RecordUpdateProposal? proposal = null,
        RecordDraftOwner? owner = null)
    {
        var created = await Store.CreateAsync(
            owner ?? Owner,
            new RecordDraftNew(
                kind,
                recordType,
                new Dictionary<string, string> { ["title"] = HintSentinel },
                Enumerable.Range(0, files)
                    .Select(i => new RecordDraftFileInput(i == 0 ? FileNameSentinel : $"extra-{i}.docx", "application/octet-stream", [1, 2, 3, (byte)i]))
                    .ToList(),
                IdempotencyKey: null,
                Proposal: proposal));
        if (!created.IsOk)
        {
            throw new InvalidOperationException("the test draft was not created");
        }

        return created.Value!;
    }

    /// <summary>Queues the draft through the real producer and returns the job it submitted.</summary>
    public async Task<JobContract> QueuedJobAsync(RecordDraft draft, RecordDraftOwner? owner = null)
    {
        var submitted = new List<JobContract>();
        var jobs = Jobs(submitted);
        var o = owner ?? Owner;
        var outcome = await Queue(jobs).QueueAsync(draft.DraftId, o.TenantId, o.Oid, "corr-023");
        if (outcome != RecordPrefillQueueOutcome.Queued)
        {
            throw new InvalidOperationException("the test draft was not queued");
        }

        return submitted.Single();
    }

    /// <summary>A job built by hand with the payload's owner and draft id as given (a hostile or stale message).</summary>
    public static JobContract RawJob(string draftId, string tenant, string oid, string kind = "create", int deliveryCount = 1, Guid? jobId = null) => new()
    {
        JobId = jobId ?? Guid.NewGuid(),
        JobType = RecordPrefillJobHandler.JobTypeName,
        SubjectId = draftId,
        CorrelationId = "corr-023",
        IdempotencyKey = RecordPrefillJobHandler.IdempotencyKey(draftId),
        DeliveryCount = deliveryCount,
        Payload = JsonSerializer.SerializeToDocument(
            new RecordPrefillPayload(draftId, tenant, oid, kind, Time0), new JsonSerializerOptions(JsonSerializerDefaults.Web)),
    };

    private static readonly DateTimeOffset Time0 = new(2026, 12, 13, 9, 0, 0, TimeSpan.Zero);

    public async Task<RecordDraft?> ReadAsync(string draftId, RecordDraftOwner? owner = null) =>
        (await Store.GetAsync(owner ?? Owner, draftId)).Value;

    public static IReadOnlyList<RecordPreFillStage> StagesOf(IEnumerable<(string DraftId, RecordPreFillStage? Stage)> history, string draftId) =>
        history.Where(h => h.DraftId == draftId && h.Stage is not null).Select(h => h.Stage!.Value).ToList();
}

/// <summary>An <see cref="ILogger{T}"/> that keeps every line (message, structured values, exception, scopes) in a shared queue.</summary>
internal sealed class SharedLogger<T>(ConcurrentQueue<string> lines) : ILogger<T>
{
    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull
    {
        lines.Enqueue($"scope: {state}");
        return null;
    }

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        var values = state is IEnumerable<KeyValuePair<string, object?>> kv ? string.Join(" ", kv.Select(p => $"{p.Key}={p.Value}")) : string.Empty;
        lines.Enqueue($"[{typeof(T).Name}] {logLevel}: {formatter(state, exception)} | {values} | {exception}");
    }
}

/// <summary>
/// An <see cref="ITenantCache"/> decorator that records the pre-fill stage of every draft metadata write, in order, and can fail the next
/// metadata write once. Everything else goes to the wrapped <see cref="RecordingTenantCache"/>.
/// </summary>
internal sealed class StageHistoryCache(RecordingTenantCache inner) : ITenantCache
{
    private int _failNextMetaSet;

    public ConcurrentQueue<(string DraftId, RecordPreFillStage? Stage)> History { get; } = new();

    /// <summary>Makes the next metadata write throw (once), as a Redis fault would.</summary>
    public void FailNextMetaWrite() => Interlocked.Exchange(ref _failNextMetaSet, 1);

    public Task<T?> GetAsync<T>(string tenantId, string resource, string id, int version, string cacheInstance = "default", CancellationToken ct = default) =>
        inner.GetAsync<T>(tenantId, resource, id, version, cacheInstance, ct);

    public Task SetAsync<T>(string tenantId, string resource, string id, int version, T value, TimeSpan? ttl = null, string cacheInstance = "default", CancellationToken ct = default)
    {
        if (resource == RecordDraftStore.MetaResource && value is RecordDraft draft)
        {
            if (Interlocked.Exchange(ref _failNextMetaSet, 0) == 1)
            {
                throw new InvalidOperationException("redis unreachable");
            }

            History.Enqueue((draft.DraftId, draft.PreFill?.Stage));
        }

        return inner.SetAsync(tenantId, resource, id, version, value, ttl, cacheInstance, ct);
    }

    public Task RemoveAsync(string tenantId, string resource, string id, int version, string cacheInstance = "default", CancellationToken ct = default) =>
        inner.RemoveAsync(tenantId, resource, id, version, cacheInstance, ct);

    public Task<T> GetOrCreateAsync<T>(string tenantId, string resource, string id, int version, Func<CancellationToken, Task<T>> factory, TimeSpan? ttl = null, string cacheInstance = "default", CancellationToken ct = default) =>
        inner.GetOrCreateAsync(tenantId, resource, id, version, factory, ttl, cacheInstance, ct);

    public Task<bool> TrySetIfAbsentAsync<T>(string tenantId, string resource, string id, int version, T value, TimeSpan ttl, string cacheInstance = "default", CancellationToken ct = default) =>
        inner.TrySetIfAbsentAsync(tenantId, resource, id, version, value, ttl, cacheInstance, ct);

    public Task<bool> RemoveIfValueAsync<T>(string tenantId, string resource, string id, int version, T expected, string cacheInstance = "default", CancellationToken ct = default) =>
        inner.RemoveIfValueAsync(tenantId, resource, id, version, expected, cacheInstance, ct);
}
