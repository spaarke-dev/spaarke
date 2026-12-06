// Regression anchor for GitHub issue #3492. On DEV, 77 active documents were marked indexed (sprk_searchindexed = true) under index
// names the search no longer reads (spaarke-knowledge-index-v2, spaarke-file-index). Search never found them, nothing re-indexed them,
// and nothing showed they needed indexing: every indexing path only ever writes the flag true, under the current index.
//
// The scheduled StaleIndexNameReindexJob is pinned here: it finds active documents marked indexed under any other index name (or none),
// marks each one not indexed, and queues it for indexing again through the real app-only seam (PostUploadIndexingEnqueuer), whose queued
// RagIndexing job stamps the document indexed again when it succeeds. A document that cannot be queued stays marked not indexed; a job
// the queue refuses puts the stamp back and fails the run, so the host's retry finds the document again.
//
// The job is real and runs through its scheduled-job entry point; so is the enqueuer. Doubles sit at the boundaries only: Dataverse is a
// small in-memory IGenericEntityService that evaluates the job's query (equal, not-equal with Dataverse's null and letter-case rules,
// null, an OR group, order and top count), and the Service Bus wire is JobSubmissionService mocked at its own method, as the enqueuer's
// own tests do.

using System.Text.Json;
using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Jobs;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3492_StaleIndexNameReindexTests
{
    private const string Tenant = "a221a95e-6abc-4434-aecc-e48338a1b2f2";
    private const string Current = "spaarke-files-index";
    private const string Retired = "spaarke-knowledge-index-v2";

    private readonly FakeDataverse _dataverse = new();
    private readonly Mock<IRagService> _rag = new(MockBehavior.Strict);
    private readonly List<(string Tenant, string Item, string? Document, string? Index)> _chunkRemovals = [];
    private readonly List<object?> _stampAtRemoval = [];
    private readonly Mock<JobSubmissionService> _queue;
    private readonly List<JobContract> _queued = [];
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 6, 2, 50, 0, TimeSpan.Zero));
    private readonly PostUploadIndexingOptions _indexingOptions = new();

    public Issue3492_StaleIndexNameReindexTests()
    {
        var sbOptions = Options.Create(new ServiceBusOptions
        {
            QueueName = "test-jobs",
            CommunicationQueueName = "test-comms",
            ConnectionString = "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=v",
        });
        _queue = new Mock<JobSubmissionService>(MockBehavior.Strict, sbOptions, Mock.Of<ILogger<JobSubmissionService>>(), new Mock<ServiceBusClient>().Object);
        _queue.Setup(q => q.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Callback<JobContract, CancellationToken>((job, _) => _queued.Add(job))
            .Returns(Task.CompletedTask);
        RemovingOldChunks(returns: 3);
    }

    private void RemovingOldChunks(int returns = 3, Exception? throws = null)
    {
        var setup = _rag.Setup(r => r.DeleteSupersededFileChunksAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()));
        void Record(string t, string i, string? d, string? x)
        {
            _chunkRemovals.Add((t, i, d, x));
            _stampAtRemoval.Add(d is null ? null : _dataverse.Row(Guid.Parse(d))["sprk_searchindexname"]);
        }

        if (throws is not null)
        {
            setup.Callback<string, string, string?, string?, CancellationToken>((t, i, d, x, _) => Record(t, i, d, x)).ThrowsAsync(throws);
            return;
        }

        setup.Callback<string, string, string?, string?, CancellationToken>((t, i, d, x, _) => Record(t, i, d, x)).ReturnsAsync(returns);
    }

    private static Guid Doc(int n) => Guid.Parse($"{n:x8}-3492-4000-8000-000000000001");

    private StaleIndexNameReindexJob CreateJob(bool enabled = true, string? tenant = Tenant, bool aiRegistered = true, int max = 200)
    {
        var services = new ServiceCollection();
        services.AddSingleton(_dataverse.Service);
        services.AddSingleton(_rag.Object);
        services.AddSingleton<IOptions<PostUploadIndexingOptions>>(Options.Create(_indexingOptions));
        services.AddSingleton<ISearchIndexNameResolver>(new SearchIndexNameResolver(Options.Create(new AiSearchOptions { KnowledgeIndexName = Current })));
        services.AddSingleton<IPostUploadIndexingEnqueuer>(new PostUploadIndexingEnqueuer(
            Mock.Of<IFileIndexingService>(MockBehavior.Strict),
            _queue.Object,
            Mock.Of<IDocumentDataverseService>(MockBehavior.Strict),
            TestDocumentIndexParentResolver.Over(),
            new SearchIndexNameResolver(Options.Create(new AiSearchOptions { KnowledgeIndexName = Current })),
            Options.Create(_indexingOptions),
            NullLogger<PostUploadIndexingEnqueuer>.Instance));
        if (aiRegistered)
        {
            services.AddSingleton(Mock.Of<IKnowledgeDeploymentService>());
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AzureAd:TenantId"] = tenant })
            .Build();

        return new StaleIndexNameReindexJob(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            configuration,
            Mock.Of<IOptionsMonitor<StaleIndexNameReindexOptions>>(o =>
                o.CurrentValue == new StaleIndexNameReindexOptions { Enabled = enabled, MaxDocumentsPerRun = max }),
            _time,
            NullLogger<StaleIndexNameReindexJob>.Instance);
    }

    private static JobRunContext Run(Guid? runId = null) =>
        new(runId ?? Guid.NewGuid(), "corr-3492", JobRunTrigger.Scheduled, new Dictionary<string, object>());

    private static T Value<T>(JobRunResult result, string name) => JsonDocument.Parse(result.ResultJson!).RootElement.GetProperty(name).Deserialize<T>()!;

    private static RagIndexingJobPayload Payload(JobContract job) =>
        JsonSerializer.Deserialize<RagIndexingJobPayload>(job.Payload!.RootElement.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

    // ── found, marked, queued ───────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_ADocumentStampedWithARetiredIndex_IsMarkedNotIndexedAndQueuedForIndexingAgain()
    {
        var completedOn = new DateTime(2026, 6, 9, 10, 0, 0, DateTimeKind.Utc);
        _dataverse.Add(Doc(1), indexed: true, indexName: Retired, completedOn: completedOn, driveId: "drive-1", itemId: "item-1", fileName: "lease.pdf", fileSize: 4096, mimeType: "application/pdf");
        var runId = Guid.NewGuid();

        var result = await CreateJob().ExecuteAsync(Run(runId), CancellationToken.None);

        result.Success.Should().BeTrue();
        Value<int>(result, "requeued").Should().Be(1);
        var row = _dataverse.Row(Doc(1));
        row["sprk_searchindexed"].Should().Be(false, "the row now says what is true: search cannot find this document");
        row["sprk_searchindexname"].Should().BeNull();
        row["sprk_searchindexcompletedon"].Should().BeNull();

        var job = _queued.Should().ContainSingle().Subject;
        job.JobType.Should().Be(RagIndexingJobHandler.JobTypeName);
        job.IdempotencyKey.Should().Be($"rag-index-drive-1-item-1-version-stale-index-{runId:N}",
            "an earlier index of the same file within the queue's memory must not turn the re-index into a no-op");
        var payload = Payload(job);
        payload.TenantId.Should().Be(Tenant);
        payload.DocumentId.Should().Be(Doc(1).ToString());
        payload.DriveId.Should().Be("drive-1");
        payload.ItemId.Should().Be("item-1");
        payload.FileName.Should().Be("lease.pdf");
        payload.Source.Should().Be("StaleIndexNameReindex");

        _chunkRemovals.Should().Equal([(Tenant, "item-1", Doc(1).ToString("D"), Retired)],
            "the stamp is the only pointer to the old chunks, so they are removed before it is cleared");
        _stampAtRemoval.Should().Equal([Retired], "the removal runs while the row still names the retired index");
        Value<int>(result, "oldChunksRemoved").Should().Be(3);
    }

    [Fact]
    public async Task ExecuteAsync_OnlyActiveDocumentsMarkedIndexedUnderAnotherIndex_AreTouched()
    {
        _dataverse.Add(Doc(1), indexed: true, indexName: Retired);
        _dataverse.Add(Doc(2), indexed: true, indexName: "spaarke-file-index");
        _dataverse.Add(Doc(3), indexed: true, indexName: Current);
        _dataverse.Add(Doc(4), indexed: true, indexName: "Spaarke-Files-Index");      // Dataverse compares text without letter case
        _dataverse.Add(Doc(8), indexed: true, indexName: " " + Current);            // listed as stale, and handled, not skipped
        _dataverse.Add(Doc(5), indexed: false, indexName: null);
        _dataverse.Add(Doc(6), indexed: null, indexName: null);
        _dataverse.Add(Doc(7), indexed: true, indexName: Retired, state: 1);        // inactive

        var result = await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        Value<int>(result, "staleFound").Should().Be(3);
        Value<int>(result, "alreadyCurrent").Should().Be(0);
        _queued.Select(j => Payload(j).DocumentId).Should().BeEquivalentTo([Doc(1).ToString(), Doc(2).ToString(), Doc(8).ToString()]);
        _dataverse.Updated.Should().BeEquivalentTo([Doc(1), Doc(2), Doc(8)]);
        _dataverse.Row(Doc(3))["sprk_searchindexed"].Should().Be(true);
        _dataverse.Row(Doc(7))["sprk_searchindexed"].Should().Be(true);
    }

    [Fact]
    public async Task ExecuteAsync_ADocumentMarkedIndexedWithNoIndexName_IsTreatedAsStale()
    {
        _dataverse.Add(Doc(1), indexed: true, indexName: null);

        await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        _dataverse.Row(Doc(1))["sprk_searchindexed"].Should().Be(false);
        _queued.Should().ContainSingle();
        _chunkRemovals.Should().BeEmpty("no index is named, so there is nowhere to remove chunks from");
    }

    [Fact]
    public async Task ExecuteAsync_ADocumentIndexedAgainSinceTheListing_IsLeftAlone()
    {
        _dataverse.Add(Doc(1), indexed: true, indexName: Retired);
        _dataverse.RestampBeforeReadBack[Doc(1)] = Current;

        var result = await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        Value<int>(result, "alreadyCurrent").Should().Be(1);
        _dataverse.Updated.Should().BeEmpty();
        _queued.Should().BeEmpty();
        _chunkRemovals.Should().BeEmpty();
        _dataverse.Row(Doc(1))["sprk_searchindexname"].Should().Be(Current);
    }

    // ── the old chunks ──────────────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<Exception> UnreachableIndexes => new()
    {
        new SdapProblemException("INDEX_NOT_ALLOWED", "Index not allowed"),
        new Azure.RequestFailedException(404, "The index was not found."),
    };

    [Theory]
    [MemberData(nameof(UnreachableIndexes))]
    public async Task ExecuteAsync_TheRetiredIndexIsNotAllowListedOrGone_SkipsTheRemovalAndStillReindexes(Exception unreachable)
    {
        _dataverse.Add(Doc(1), indexed: true, indexName: Retired);
        RemovingOldChunks(throws: unreachable);

        var result = await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        Value<int>(result, "oldIndexUnreachable").Should().Be(1);
        Value<int>(result, "oldChunkFaults").Should().Be(0);
        _queued.Should().ContainSingle();
    }

    [Fact]
    public async Task ExecuteAsync_TheOldChunksCannotBeRemoved_CountsItAndStillReindexes()
    {
        _dataverse.Add(Doc(1), indexed: true, indexName: Retired);
        RemovingOldChunks(throws: new InvalidOperationException("delete refused"));

        var result = await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        result.Success.Should().BeTrue();
        Value<int>(result, "oldChunkFaults").Should().Be(1);
        _dataverse.Row(Doc(1))["sprk_searchindexed"].Should().Be(false, "search visibility comes first; the leftover chunks are logged");
        _queued.Should().ContainSingle();
    }

    [Fact]
    public async Task ExecuteAsync_ASecondRun_FindsNothingAndWritesNothing()
    {
        _dataverse.Add(Doc(1), indexed: true, indexName: Retired);
        await CreateJob().ExecuteAsync(Run(), CancellationToken.None);
        _dataverse.Updated.Clear();
        _queued.Clear();

        var second = await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        Value<int>(second, "staleFound").Should().Be(0);
        _dataverse.Updated.Should().BeEmpty();
        _queued.Should().BeEmpty();
    }

    // ── not queued ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_ADocumentWithNoFile_IsMarkedNotIndexedAndNotQueued()
    {
        _dataverse.Add(Doc(1), indexed: true, indexName: Retired, driveId: null, itemId: null);

        var result = await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        result.Success.Should().BeTrue();
        Value<int>(result, "notQueued").Should().Be(1);
        _dataverse.Row(Doc(1))["sprk_searchindexed"].Should().Be(false, "it is not in the index search reads, and can be sent there by hand");
        _queued.Should().BeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_IndexingSwitchedOff_SkipsTheRunAndTouchesNothing()
    {
        // Marking now would leave the documents "not indexed" for good: nothing re-indexes them when indexing comes back on.
        _indexingOptions.PostUploadEnqueueEnabled = false;
        _dataverse.Add(Doc(1), indexed: true, indexName: Retired);

        var result = await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        result.Skipped.Should().BeTrue();
        Value<string>(result, "skippedReason").Should().Be("indexing-disabled");
        _dataverse.Row(Doc(1))["sprk_searchindexed"].Should().Be(true);
        _dataverse.Updated.Should().BeEmpty();
        _queued.Should().BeEmpty();
        _chunkRemovals.Should().BeEmpty();
    }

    // ── failures ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_TheQueueRefusesTheJob_PutsTheStampBackAndFailsTheRunSoTheRetryFindsItAgain()
    {
        var completedOn = new DateTime(2026, 6, 9, 10, 0, 0, DateTimeKind.Utc);
        _dataverse.Add(Doc(1), indexed: true, indexName: Retired, completedOn: completedOn);
        _dataverse.Add(Doc(2), indexed: true, indexName: Retired);
        _queue.Setup(q => q.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ServiceBusException("queue unavailable", ServiceBusFailureReason.ServiceCommunicationProblem));
        var runId = Guid.NewGuid();   // the host's retry of a run keeps its id

        var act = () => CreateJob().ExecuteAsync(Run(runId), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        var row = _dataverse.Row(Doc(1));
        row["sprk_searchindexed"].Should().Be(true);
        row["sprk_searchindexname"].Should().Be(Retired);
        row["sprk_searchindexcompletedon"].Should().Be(completedOn);
        _dataverse.Row(Doc(2))["sprk_searchindexed"].Should().Be(true, "the run stops at the first refused job; the rest wait for the retry");

        _queue.Setup(q => q.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Callback<JobContract, CancellationToken>((job, _) => _queued.Add(job))
            .Returns(Task.CompletedTask);
        var retry = await CreateJob().ExecuteAsync(Run(runId), CancellationToken.None);

        Value<int>(retry, "requeued").Should().Be(2);
        _queued.Select(j => j.IdempotencyKey).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task ExecuteAsync_TheRunIsCancelledWhileQueueing_PutsTheStampBackDespiteTheCancelledToken()
    {
        _dataverse.Add(Doc(1), indexed: true, indexName: Retired);
        using var run = new CancellationTokenSource();
        _queue.Setup(q => q.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Returns(async (JobContract _, CancellationToken _) =>
            {
                await run.CancelAsync();
                throw new OperationCanceledException(run.Token);
            });

        var act = () => CreateJob().ExecuteAsync(Run(), run.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        var row = _dataverse.Row(Doc(1));
        row["sprk_searchindexed"].Should().Be(true, "a stamp left cleared and unqueued would never be picked up again");
        row["sprk_searchindexname"].Should().Be(Retired);
    }

    [Fact]
    public async Task ExecuteAsync_OneDocumentCannotBeMarked_IsNotQueuedAndTheOthersAreHandled()
    {
        _dataverse.Add(Doc(1), indexed: true, indexName: Retired);
        _dataverse.Add(Doc(2), indexed: true, indexName: Retired);
        _dataverse.UpdateFailures.Add(Doc(1));

        var result = await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        result.Success.Should().BeTrue();
        Value<int>(result, "markFaults").Should().Be(1);
        _dataverse.Row(Doc(1))["sprk_searchindexed"].Should().Be(true, "unmarked documents are never queued: the next run tries again");
        _queued.Select(j => Payload(j).DocumentId).Should().Equal(Doc(2).ToString());
    }

    [Fact]
    public async Task ExecuteAsync_NoDocumentCanBeMarked_FailsTheRun()
    {
        _dataverse.Add(Doc(1), indexed: true, indexName: Retired);
        _dataverse.UpdateFailures.Add(Doc(1));

        var act = () => CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        _queued.Should().BeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_DataverseCannotBeRead_FailsTheRunAndWritesNothing()
    {
        _dataverse.Add(Doc(1), indexed: true, indexName: Retired);
        _dataverse.ListingFailure = new TimeoutException("Dataverse did not answer");

        var act = () => CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>();
        _dataverse.Updated.Should().BeEmpty();
        _queued.Should().BeEmpty();
    }

    // ── bounds and switches ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_MoreStaleDocumentsThanTheCap_HandlesTheOldestAndLeavesTheRestForTheNextRun()
    {
        _dataverse.Add(Doc(3), indexed: true, indexName: Retired, createdOn: new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc));
        _dataverse.Add(Doc(1), indexed: true, indexName: Retired, createdOn: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        _dataverse.Add(Doc(2), indexed: true, indexName: Retired, createdOn: new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc));

        var first = await CreateJob(max: 2).ExecuteAsync(Run(), CancellationToken.None);

        Value<bool>(first, "moreRemaining").Should().BeTrue();
        _dataverse.Updated.Should().Equal(Doc(1), Doc(2));

        var second = await CreateJob(max: 2).ExecuteAsync(Run(), CancellationToken.None);

        Value<bool>(second, "moreRemaining").Should().BeFalse();
        _dataverse.Updated.Should().Equal(Doc(1), Doc(2), Doc(3));
    }

    [Theory]
    [InlineData(10_000, 5000)]
    [InlineData(0, 1)]
    public async Task ExecuteAsync_ACapOutsideDataversesLimits_IsClamped(int configured, int expectedTop)
    {
        await CreateJob(max: configured).ExecuteAsync(Run(), CancellationToken.None);

        _dataverse.LastTopCount.Should().Be(expectedTop);
    }

    [Theory]
    [InlineData(false, Tenant, true, "disabled")]
    [InlineData(true, null, true, "no-tenant-configured")]
    [InlineData(true, Tenant, false, "ai-search-unavailable")]
    public async Task ExecuteAsync_SwitchedOffOrUnconfigured_SkipsAndTouchesNothing(bool enabled, string? tenant, bool ai, string reason)
    {
        _dataverse.Add(Doc(1), indexed: true, indexName: Retired);

        var result = await CreateJob(enabled, tenant, ai).ExecuteAsync(Run(), CancellationToken.None);

        result.Skipped.Should().BeTrue();
        Value<string>(result, "skippedReason").Should().Be(reason);
        _dataverse.Updated.Should().BeEmpty();
        _queued.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void TheJobIsRegisteredDailyAndOnByDefault(string? enabled, bool expectedEnabled)
    {
        var settings = new Dictionary<string, string?>();
        if (enabled is not null)
        {
            settings["StaleIndexNameReindex:Enabled"] = enabled;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDistributedMemoryCache();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddAnalysisServicesModule(configuration);

        using var provider = services.BuildServiceProvider();
        var registration = provider.GetServices<ScheduledJobRegistration>().Single(r => r.Job.JobId == "stale-index-name-reindex");

        registration.Enabled.Should().Be(expectedEnabled);
        registration.CronSchedule.Should().Be("50 2 * * *");
    }

    // ── the in-memory Dataverse ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <c>sprk_document</c> rows, the job's query evaluated the way Dataverse does (text compared without letter case; "not equal"
    /// here never matches an empty column, the stricter reading — the job names the empty case on its own, so it holds either way),
    /// by-id reads, and by-id updates where <see cref="DBNull"/> clears a column and a cancelled token fails, as the live client does.
    /// </summary>
    private sealed class FakeDataverse
    {
        private readonly Dictionary<Guid, Dictionary<string, object?>> _rows = [];
        private int _sequence;

        public FakeDataverse()
        {
            var mock = new Mock<IGenericEntityService>(MockBehavior.Strict);
            mock.Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression query, CancellationToken _) => List(query));
            mock.Setup(s => s.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string table, Guid id, string[] columns, CancellationToken _) => Read(table, id, columns));
            mock.Setup(s => s.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string table, Guid id, Dictionary<string, object> fields, CancellationToken ct) => Update(table, id, fields, ct));
            Service = mock.Object;
        }

        public IGenericEntityService Service { get; }

        /// <summary>Documents indexed again (to this index name) between the listing and the job's read-back.</summary>
        public Dictionary<Guid, string> RestampBeforeReadBack { get; } = [];

        public int? LastTopCount { get; private set; }

        public List<Guid> Updated { get; } = [];

        public HashSet<Guid> UpdateFailures { get; } = [];

        public Exception? ListingFailure { get; set; }

        public void Add(
            Guid id,
            bool? indexed,
            string? indexName,
            DateTime? completedOn = null,
            string? driveId = "drive",
            string? itemId = null,
            string? fileName = "file.docx",
            int? fileSize = 1024,
            string? mimeType = null,
            int state = 0,
            DateTime? createdOn = null)
        {
            _rows[id] = new Dictionary<string, object?>
            {
                ["statecode"] = state,
                ["createdon"] = createdOn ?? new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(_sequence++),
                ["sprk_searchindexed"] = indexed,
                ["sprk_searchindexname"] = indexName,
                ["sprk_searchindexcompletedon"] = completedOn,
                ["sprk_graphdriveid"] = driveId,
                ["sprk_graphitemid"] = itemId ?? (driveId is null ? null : $"item-{id:N}"),
                ["sprk_filename"] = fileName,
                ["sprk_filesize"] = fileSize,
                ["sprk_mimetype"] = mimeType,
            };
        }

        public IReadOnlyDictionary<string, object?> Row(Guid id) => _rows[id];

        private EntityCollection List(QueryExpression query)
        {
            if (ListingFailure is not null)
            {
                throw ListingFailure;
            }

            query.EntityName.Should().Be("sprk_document");
            LastTopCount = query.TopCount;
            var rows = _rows.Where(r => Matches(query.Criteria, r.Value));
            foreach (var order in query.Orders)
            {
                order.AttributeName.Should().Be("createdon");
                rows = rows.OrderBy(r => (DateTime)r.Value["createdon"]!);
            }

            if (query.TopCount is { } top)
            {
                rows = rows.Take(top);
            }

            return new EntityCollection(rows.Select(r => ToEntity(r.Key, r.Value, query.ColumnSet)).ToList());
        }

        private static bool Matches(FilterExpression filter, Dictionary<string, object?> row)
        {
            var results = filter.Conditions.Select(c => Matches(c, row)).Concat(filter.Filters.Select(f => Matches(f, row)));
            return filter.FilterOperator == LogicalOperator.And ? results.All(r => r) : results.Any(r => r);
        }

        private static bool Matches(ConditionExpression condition, Dictionary<string, object?> row)
        {
            var value = row[condition.AttributeName];
            return condition.Operator switch
            {
                ConditionOperator.Null => value is null,
                ConditionOperator.Equal => value is not null && Same(value, condition.Values.Single()),
                ConditionOperator.NotEqual => value is not null && !Same(value, condition.Values.Single()),
                _ => throw new NotSupportedException($"The fake does not evaluate {condition.Operator}."),
            };
        }

        private static bool Same(object value, object other) =>
            value is string text && other is string otherText
                ? string.Equals(text, otherText, StringComparison.OrdinalIgnoreCase)
                : Equals(value, other);

        private static Entity ToEntity(Guid id, Dictionary<string, object?> row, IEnumerable<string> columns)
        {
            var entity = new Entity("sprk_document", id);
            foreach (var column in columns)
            {
                if (row[column] is { } value)
                {
                    entity[column] = value;
                }
            }

            return entity;
        }

        private static Entity ToEntity(Guid id, Dictionary<string, object?> row, ColumnSet columns) => ToEntity(id, row, columns.Columns);

        private Entity Read(string table, Guid id, string[] columns)
        {
            table.Should().Be("sprk_document");
            if (RestampBeforeReadBack.Remove(id, out var index))
            {
                _rows[id]["sprk_searchindexed"] = true;
                _rows[id]["sprk_searchindexname"] = index;
            }

            return ToEntity(id, _rows[id], columns);
        }

        private Task Update(string table, Guid id, Dictionary<string, object> fields, CancellationToken ct)
        {
            table.Should().Be("sprk_document");
            ct.ThrowIfCancellationRequested();
            if (UpdateFailures.Contains(id))
            {
                throw new InvalidOperationException("Dataverse refused the update");
            }

            Updated.Add(id);
            foreach (var (column, value) in fields)
            {
                _rows[id].Should().ContainKey(column);
                _rows[id][column] = value is DBNull ? null : value;
            }

            return Task.CompletedTask;
        }
    }
}
