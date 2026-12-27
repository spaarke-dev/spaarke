// Regression anchor for GitHub issue #3657 (spaarke-ai-platform-consolidation-r1 task 043, FR-21). A document whose index attempt failed
// and was never retried (or whose retry job was lost) stayed out of search with no completion stamp and nothing to find it by.
//
// The scheduled UnindexedDocumentCatchUpJob is pinned here: it selects active documents that have a file and no
// sprk_searchindexcompletedon, older than the grace period, that were not queued within the retry period; queues each one through the
// real app-only seam (PostUploadIndexingEnqueuer) under a fixed idempotency key; and stamps sprk_searchindexqueuedon (never the
// completion fields: only the indexing job stamps those). It pages its reads, caps the jobs it queues per run, is OFF by default, and
// fails a run only when a retry could finish the work.
//
// The job is real and runs through its scheduled-job entry point; so is the enqueuer. Doubles sit at the boundaries only: Dataverse is
// a small in-memory IGenericEntityService that evaluates the job's query (equal, null, not-null, less-than, less-or-equal, an OR group,
// order, a left outer link with a condition on its alias, and paging by cookie), and the Service Bus wire is JobSubmissionService mocked at its own method.
//
// NOT covered, and why: the owner's 2026-12-08 criterion (re-index a document whose profile completed after its last index) cannot be
// built from an existing column, so no test pins it; see notes/task-043-notes.md.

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
using Spaarke.Dataverse.Onboarding;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Jobs;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3657_UnindexedDocumentCatchUpTests
{
    private const string Tenant = "a221a95e-6abc-4434-aecc-e48338a1b2f2";
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeDataverse _dataverse = new(Now.UtcDateTime);
    private readonly Mock<JobSubmissionService> _queue;
    private readonly List<JobContract> _queued = [];
    private readonly FakeTimeProvider _time = new(Now);
    private readonly PostUploadIndexingOptions _indexingOptions = new();
    private readonly CapturingLogger<UnindexedDocumentCatchUpJob> _log = new();

    public Issue3657_UnindexedDocumentCatchUpTests()
    {
        var sbOptions = Options.Create(new ServiceBusOptions
        {
            QueueName = "test-jobs",
            CommunicationQueueName = "test-comms",
            ConnectionString = "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=v",
        });
        _queue = new Mock<JobSubmissionService>(MockBehavior.Strict, sbOptions, Mock.Of<ILogger<JobSubmissionService>>(), new Mock<ServiceBusClient>().Object);
        QueueAccepts();
    }

    private void QueueAccepts() =>
        _queue.Setup(q => q.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Callback<JobContract, CancellationToken>((job, _) => _queued.Add(job))
            .Returns(Task.CompletedTask);

    private static Guid Doc(int n) => Guid.Parse($"{n:x8}-3657-4000-8000-000000000002");

    private UnindexedDocumentCatchUpJob CreateJob(
        bool enabled = true,
        string? tenant = Tenant,
        bool aiRegistered = true,
        int max = 50,
        int graceMinutes = 60,
        int retryAfterHours = 24)
    {
        var services = new ServiceCollection();
        services.AddSingleton(_dataverse.Service);
        services.AddSingleton(TestMigrationGuard.Over(_dataverse.Service));   // task 016: the real guard, over the same rows
        services.AddSingleton<IOptions<PostUploadIndexingOptions>>(Options.Create(_indexingOptions));
        services.AddSingleton<IPostUploadIndexingEnqueuer>(new PostUploadIndexingEnqueuer(
            Mock.Of<IFileIndexingService>(MockBehavior.Strict),
            _queue.Object,
            Mock.Of<IDocumentDataverseService>(MockBehavior.Strict),
            TestDocumentIndexParentResolver.Over(),
            Mock.Of<ISearchIndexNameResolver>(r => r.GetDefaultIndexName() == "spaarke-files-index"),
            Options.Create(_indexingOptions),
            NullLogger<PostUploadIndexingEnqueuer>.Instance));
        if (aiRegistered)
        {
            services.AddSingleton(Mock.Of<IKnowledgeDeploymentService>());
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AzureAd:TenantId"] = tenant })
            .Build();

        return new UnindexedDocumentCatchUpJob(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            configuration,
            Mock.Of<IOptionsMonitor<UnindexedDocumentCatchUpOptions>>(o =>
                o.CurrentValue == new UnindexedDocumentCatchUpOptions
                {
                    Enabled = enabled,
                    MaxDocumentsPerRun = max,
                    GraceMinutes = graceMinutes,
                    RetryAfterHours = retryAfterHours,
                }),
            _time,
            _log);
    }

    private static JobRunContext Run() =>
        new(Guid.NewGuid(), "corr-3657-catchup", JobRunTrigger.Scheduled, new Dictionary<string, object>());

    private static T Value<T>(JobRunResult result, string name) => JsonDocument.Parse(result.ResultJson!).RootElement.GetProperty(name).Deserialize<T>()!;

    private static RagIndexingJobPayload Payload(JobContract job) =>
        JsonSerializer.Deserialize<RagIndexingJobPayload>(job.Payload!.RootElement.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

    private IEnumerable<Guid> QueuedDocuments => _queued.Select(j => Guid.Parse(Payload(j).DocumentId!));

    // ── what it selects ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_ADocumentWithAFileAndNoCompletionStamp_IsQueuedOnceUnderTheCatchUpKeyAndStampedQueuedNotCompleted()
    {
        _dataverse.Add(Doc(1), driveId: "drive-1", itemId: "item-1", fileName: "lease.pdf", fileSize: 4096, mimeType: "application/pdf");

        var result = await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        result.Success.Should().BeTrue();
        result.ProcessedItems.Should().Be(1);
        Value<int>(result, "enqueued").Should().Be(1);

        var job = _queued.Should().ContainSingle().Subject;
        job.JobType.Should().Be(RagIndexingJobHandler.JobTypeName);
        job.SubjectId.Should().Be(Doc(1).ToString());
        job.CorrelationId.Should().Be("corr-3657-catchup");
        job.IdempotencyKey.Should().Be("rag-index-drive-1-item-1-version-catchup",
            "an earlier index of the same file within the queue's memory must not turn the catch-up into a no-op");
        var payload = Payload(job);
        payload.TenantId.Should().Be(Tenant);
        payload.DocumentId.Should().Be(Doc(1).ToString());
        payload.DriveId.Should().Be("drive-1");
        payload.ItemId.Should().Be("item-1");
        payload.FileName.Should().Be("lease.pdf");
        payload.Source.Should().Be("UnindexedDocumentCatchUp");

        var row = _dataverse.Row(Doc(1));
        row["sprk_searchindexqueuedon"].Should().Be(Now.UtcDateTime);
        row["sprk_searchindexcompletedon"].Should().BeNull("only the indexing job stamps completion, when the file is really in the index");
        _dataverse.Updated.Should().Equal(Doc(1));
    }

    [Fact]
    public async Task ExecuteAsync_OnlyActiveDocumentsWithAFileAndNoStampPastTheGracePeriodAndNotRecentlyQueued_AreQueued()
    {
        var old = Now.UtcDateTime.AddDays(-2);
        _dataverse.Add(Doc(1));                                                                 // eligible
        _dataverse.Add(Doc(2), completedOn: old);                                               // indexed
        _dataverse.Add(Doc(3), driveId: null, itemId: null);                                    // no file
        _dataverse.Add(Doc(4), itemId: null, driveId: "drive-only", clearItem: true);           // half a pointer
        _dataverse.Add(Doc(5), createdOn: Now.UtcDateTime.AddMinutes(-10));                     // too recent: its own upload may still index it
        _dataverse.Add(Doc(6), createdOn: Now.UtcDateTime.AddMinutes(-60));                     // exactly the grace period: eligible
        _dataverse.Add(Doc(7), state: 1);                                                       // inactive
        _dataverse.Add(Doc(8), queuedOn: Now.UtcDateTime.AddHours(-1));                         // queued within the retry period
        _dataverse.Add(Doc(9), queuedOn: Now.UtcDateTime.AddHours(-25));                        // queued before the retry period: eligible again

        var result = await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        result.Success.Should().BeTrue();
        QueuedDocuments.Should().BeEquivalentTo([Doc(1), Doc(6), Doc(9)]);
        _dataverse.Updated.Should().BeEquivalentTo([Doc(1), Doc(6), Doc(9)]);
        _dataverse.Row(Doc(2))["sprk_searchindexqueuedon"].Should().BeNull("an indexed document is not touched");
    }

    [Fact]
    public async Task ExecuteAsync_ADocumentWithNoRecordedSize_IsStillQueued()
    {
        _dataverse.Add(Doc(1), fileSize: null, mimeType: null);

        await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        QueuedDocuments.Should().Equal(Doc(1));
    }

    // ── what an import brings (data onboarding task 016: FR-19, design §9.3) ────────────────────────────────────────

    public static TheoryData<ImportBatchStatus> EveryBatchStatus => new(Enum.GetValues<ImportBatchStatus>());

    [Theory]
    [MemberData(nameof(EveryBatchStatus))]
    public async Task ExecuteAsync_ADocumentOfABatch_IsReadAndQueuedExactlyWhenTheBatchIsReleasedOrRolledBack(ImportBatchStatus status)
    {
        _dataverse.Add(Doc(1), batch: _dataverse.AddBatch(status));
        _dataverse.Add(Doc(2));

        var result = await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        var ended = status is ImportBatchStatus.Released or ImportBatchStatus.RolledBack;
        QueuedDocuments.Should().Equal(ended ? [Doc(1), Doc(2)] : [Doc(2)]);
        _dataverse.Updated.Should().Equal(ended ? [Doc(1), Doc(2)] : [Doc(2)], "a suppressed document is not stamped queued");
        Value<int>(result, "selected").Should().Be(ended ? 2 : 1, "the query leaves a suppressed document out");
        Value<int>(result, "notQueued").Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_ADocumentWhoseContentWasNotMigrated_IsNotRead_EvenInAReleasedBatch()
    {
        _dataverse.Add(Doc(1), batch: _dataverse.AddBatch(ImportBatchStatus.Released), contentNotMigrated: true);
        _dataverse.Add(Doc(2), contentNotMigrated: true);
        _dataverse.Add(Doc(3), contentNotMigrated: null);   // the column was added after the row: empty, not No
        _dataverse.Add(Doc(4), contentNotMigrated: false);

        var result = await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        QueuedDocuments.Should().Equal(Doc(3), Doc(4));
        _dataverse.Updated.Should().Equal(Doc(3), Doc(4));
        Value<int>(result, "selected").Should().Be(2);
    }

    // The query leaves these out like the rows of a batch, so the run counts them apart: a flag with no batch behind it.
    [Fact]
    public async Task ExecuteAsync_DocumentsHeldBackByTheContentFlagWithoutABatch_AreCountedInTheResultAndTheHeartbeat()
    {
        _dataverse.Add(Doc(1), contentNotMigrated: true);
        _dataverse.Add(Doc(2), contentNotMigrated: true);
        _dataverse.Add(Doc(3), contentNotMigrated: true, completedOn: Now.UtcDateTime.AddDays(-2));   // not one the run is for
        _dataverse.Add(Doc(4), contentNotMigrated: true, batch: _dataverse.AddBatch(ImportBatchStatus.Loaded));
        _dataverse.Add(Doc(5));

        var result = await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        QueuedDocuments.Should().Equal(Doc(5));
        Value<int>(result, "flagWithoutBatch").Should().Be(2);
        Value<int>(result, "selected").Should().Be(1);
        _log.Entries.Single(e => e.EventId == UnindexedDocumentCatchUpJob.Heartbeat).Message.Should().Contain("flagWithoutBatch=2");
        _dataverse.Counts.Should().Be(1, "one count query per run");
    }

    [Fact]
    public async Task ExecuteAsync_TheFlagCountFails_TheRunGoesOnAndReportsNoNumber()
    {
        _dataverse.CountFailure = new TimeoutException("count");
        _dataverse.Add(Doc(1), contentNotMigrated: true);
        _dataverse.Add(Doc(2));

        var result = await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        result.Success.Should().BeTrue();
        QueuedDocuments.Should().Equal(Doc(2));
        JsonDocument.Parse(result.ResultJson!).RootElement.GetProperty("flagWithoutBatch").ValueKind.Should().Be(JsonValueKind.Null);
    }

    // The query's filter is coarser than the guard: it cannot tell that a released batch names no person, and the guard's answer decides.
    [Theory]
    [InlineData(ImportBatchStatus.Released)]
    [InlineData(ImportBatchStatus.RolledBack)]
    public async Task ExecuteAsync_ADocumentOfABatchThatNamesNoPerson_IsReadButNotQueued_AndIsCountedUnderTheGuardsReason(ImportBatchStatus status)
    {
        _dataverse.Add(Doc(1), batch: _dataverse.AddBatch(status, withPerson: false));
        _dataverse.Add(Doc(2));

        var result = await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        QueuedDocuments.Should().Equal(Doc(2));
        _dataverse.Updated.Should().Equal([Doc(2)], "a suppressed document is not stamped queued");
        JsonDocument.Parse(result.ResultJson!).RootElement.GetProperty("notQueuedReasons")
            .GetProperty(MigrationGuard.ReasonPersonMissing).GetInt32().Should().Be(1);
    }

    [Theory]
    [InlineData(ImportBatchStatus.Loaded, false)]
    [InlineData(ImportBatchStatus.Released, true)]
    public async Task ExecuteAsync_MoreSuppressedDocumentsThanTheScanBound_DoNotKeepANewerDocumentOut(ImportBatchStatus status, bool contentNotMigrated)
    {
        const int bound = UnindexedDocumentCatchUpJob.MaxRowsScannedPerRun;
        var batch = _dataverse.AddBatch(status);
        for (var i = 1; i <= bound + 1; i++)
        {
            _dataverse.Add(Doc(i), createdOn: Now.UtcDateTime.AddDays(-30).AddSeconds(i), batch: batch, contentNotMigrated: contentNotMigrated);
        }

        _dataverse.Add(Doc(bound + 2), createdOn: Now.UtcDateTime.AddDays(-1));

        var result = await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        QueuedDocuments.Should().Equal(Doc(bound + 2));
        Value<int>(result, "selected").Should().Be(1);
        Value<bool>(result, "scanLimitReached").Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_DocumentsOfAReleasedBatch_AreReadInPagesWithACookieAndQueuedOnce()
    {
        const int total = 450;
        var released = _dataverse.AddBatch(ImportBatchStatus.Released);
        for (var i = 1; i <= total; i++)
        {
            _dataverse.Add(Doc(i), createdOn: Now.UtcDateTime.AddDays(-5).AddMinutes(i), batch: i % 2 == 0 ? released : null);
        }

        await CreateJob(max: 1000).ExecuteAsync(Run(), CancellationToken.None);

        QueuedDocuments.Should().OnlyHaveUniqueItems().And.HaveCount(total);
        _dataverse.Queries.Select(q => (q.PageNumber, q.HasCookie)).Should().Equal((1, false), (2, true), (3, true));
    }

    [Theory]
    [InlineData()]
    [InlineData("sprk_importbatch")]
    [InlineData("sprk_contentnotmigrated")]
    public async Task ExecuteAsync_WhereTheLandingColumnsDoNotAllExist_NamesOnlyThoseThatDo_AndQueuesAsBefore(params string[] present)
    {
        _dataverse.LandingColumns = present;
        _dataverse.Add(Doc(1));
        _dataverse.Add(Doc(2), completedOn: Now.UtcDateTime.AddDays(-2));

        await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        QueuedDocuments.Should().Equal(Doc(1));
        var query = _dataverse.LastQuery!;
        query.ColumnSet.Columns.Where(c => c is "sprk_importbatch" or "sprk_contentnotmigrated").Should().BeEquivalentTo(present);
        query.LinkEntities.Should().HaveCount(present.Contains("sprk_importbatch") ? 1 : 0, "without the batch column there is nothing to join on");
        query.Criteria.Filters.Should().HaveCount(1 + present.Length, "the retry period, and one condition group per column that exists");
    }

    // Where Dataverse cannot say which landing columns exist, the query names them all: a document of an import stays held back.
    [Fact]
    public async Task ExecuteAsync_TheColumnCheckFails_StillHoldsBackWhatAnImportBrought()
    {
        _dataverse.MetadataFailure = new TimeoutException("metadata");
        _dataverse.Add(Doc(1), batch: _dataverse.AddBatch(ImportBatchStatus.Loaded));
        _dataverse.Add(Doc(2), contentNotMigrated: true);
        _dataverse.Add(Doc(3));

        await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        QueuedDocuments.Should().Equal(Doc(3));
        _dataverse.Updated.Should().Equal(Doc(3));
    }

    // The same check failing where the columns do not exist: the query is refused, and the run fails instead of reading unguarded.
    [Fact]
    public async Task ExecuteAsync_TheColumnCheckFailsAndTheQueryIsRefused_FailsTheRunAndQueuesNothing()
    {
        _dataverse.MetadataFailure = new TimeoutException("metadata");
        _dataverse.LandingColumns = [];
        _dataverse.Add(Doc(1));

        var act = () => CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*sprk_importbatch*");
        QueuedDocuments.Should().BeEmpty();
        _dataverse.Updated.Should().BeEmpty();
    }

    // The query let the document through (its batch is released); the guard's own read of the batch fails, and that answer decides.
    [Fact]
    public async Task ExecuteAsync_TheGuardCannotReadTheBatch_DoesNotQueueItsDocument()
    {
        _dataverse.BatchReadFailure = new TimeoutException("batch");
        _dataverse.Add(Doc(1), batch: _dataverse.AddBatch(ImportBatchStatus.Released));
        _dataverse.Add(Doc(2));

        var result = await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        QueuedDocuments.Should().Equal(Doc(2));
        _dataverse.Updated.Should().Equal(Doc(2));
        JsonDocument.Parse(result.ResultJson!).RootElement.GetProperty("notQueuedReasons")
            .GetProperty(MigrationGuard.ReasonBatchUnreadable).GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task ExecuteAsync_FilesTheSeamWouldSkipAnyway_AreCountedNotQueuedNotStampedAndUseNoSlotOfTheCap()
    {
        _dataverse.Add(Doc(1), fileSize: 0);                              // EmptyFile (oldest)
        _dataverse.Add(Doc(2), mimeType: "video/mp4");                    // NonIndexableContentType
        _dataverse.Add(Doc(3));                                           // eligible

        var result = await CreateJob(max: 1).ExecuteAsync(Run(), CancellationToken.None);

        QueuedDocuments.Should().Equal(Doc(3));
        Value<int>(result, "enqueued").Should().Be(1);
        Value<int>(result, "notQueued").Should().Be(2);
        var reasons = JsonDocument.Parse(result.ResultJson!).RootElement.GetProperty("notQueuedReasons");
        reasons.GetProperty("EmptyFile").GetInt32().Should().Be(1);
        reasons.GetProperty("NonIndexableContentType").GetInt32().Should().Be(1);
        _dataverse.Updated.Should().Equal([Doc(3)], "a skipped file is not 'queued', so its stamp is not set");
    }

    // ── cap, paging, idempotency ────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_MoreDocumentsThanTheCap_QueuesTheOldestAndTheNextRunTakesTheRest()
    {
        _dataverse.Add(Doc(3), createdOn: Now.UtcDateTime.AddDays(-1));
        _dataverse.Add(Doc(1), createdOn: Now.UtcDateTime.AddDays(-3));
        _dataverse.Add(Doc(2), createdOn: Now.UtcDateTime.AddDays(-2));

        var first = await CreateJob(max: 2).ExecuteAsync(Run(), CancellationToken.None);

        Value<bool>(first, "capReached").Should().BeTrue();
        QueuedDocuments.Should().Equal(Doc(1), Doc(2));

        var second = await CreateJob(max: 2).ExecuteAsync(Run(), CancellationToken.None);

        Value<bool>(second, "capReached").Should().BeFalse();
        QueuedDocuments.Should().Equal(Doc(1), Doc(2), Doc(3));
        _queued.Select(j => j.IdempotencyKey).Should().OnlyHaveUniqueItems("each document has its own key");
    }

    [Fact]
    public async Task ExecuteAsync_ExactlyAsManyDocumentsAsTheCap_DoesNotReportTheCapReached()
    {
        _dataverse.Add(Doc(1));
        _dataverse.Add(Doc(2));

        var result = await CreateJob(max: 2).ExecuteAsync(Run(), CancellationToken.None);

        Value<int>(result, "enqueued").Should().Be(2);
        Value<bool>(result, "capReached").Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_ASecondRunOverTheSameState_SendsTheSameIdempotencyKey()
    {
        _dataverse.Add(Doc(1), driveId: "drive-1", itemId: "item-1");
        _dataverse.UpdateFailures.Add(Doc(1));   // the queued stamp cannot be written, so the document is selected again

        await CreateJob().ExecuteAsync(Run(), CancellationToken.None);
        await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        _queued.Select(j => j.IdempotencyKey).Should().Equal(
            "rag-index-drive-1-item-1-version-catchup",
            "rag-index-drive-1-item-1-version-catchup");
    }

    [Fact]
    public async Task ExecuteAsync_ADocumentStillNotIndexedAfterTheRetryPeriod_IsQueuedAgainUnderTheSameKey()
    {
        _dataverse.Add(Doc(1), driveId: "drive-1", itemId: "item-1");
        await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        await CreateJob().ExecuteAsync(Run(), CancellationToken.None);
        _queued.Should().ContainSingle("it was queued moments ago, so the next run leaves it alone");

        _time.Advance(TimeSpan.FromHours(25));
        await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        _queued.Select(j => j.IdempotencyKey).Should().Equal(
            "rag-index-drive-1-item-1-version-catchup",
            "rag-index-drive-1-item-1-version-catchup");
        _dataverse.Row(Doc(1))["sprk_searchindexqueuedon"].Should().Be(Now.UtcDateTime.AddHours(25));
    }

    [Fact]
    public async Task ExecuteAsync_ADocumentThatGetsItsCompletionStamp_IsNotSelectedAgain()
    {
        _dataverse.Add(Doc(1));
        await CreateJob().ExecuteAsync(Run(), CancellationToken.None);
        _dataverse.Row(Doc(1))["sprk_searchindexcompletedon"] = Now.UtcDateTime;   // what RagIndexingJobHandler does when it finishes
        _time.Advance(TimeSpan.FromDays(3));

        await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        _queued.Should().ContainSingle();
    }

    [Fact]
    public async Task ExecuteAsync_ManyDocuments_ReadsInPagesWithACookieAndQueuesEachOnce()
    {
        const int total = 450;
        for (var i = 1; i <= total; i++)
        {
            _dataverse.Add(Doc(i), createdOn: Now.UtcDateTime.AddDays(-5).AddMinutes(i));
        }

        var result = await CreateJob(max: 1000).ExecuteAsync(Run(), CancellationToken.None);

        Value<int>(result, "pages").Should().Be(3);
        Value<int>(result, "enqueued").Should().Be(total);
        QueuedDocuments.Should().OnlyHaveUniqueItems().And.HaveCount(total);
        _dataverse.Queries.Select(q => (q.PageNumber, q.HasCookie, q.PageSize, q.TopCount)).Should().Equal(
            (1, false, 200, (int?)null),
            (2, true, 200, null),
            (3, true, 200, null));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(10_000, 1000)]
    public async Task ExecuteAsync_ACapOutsideItsLimits_IsClamped(int configured, int expected)
    {
        for (var i = 1; i <= 1001; i++)
        {
            _dataverse.Add(Doc(i), createdOn: Now.UtcDateTime.AddDays(-5).AddMinutes(i));
        }

        var result = await CreateJob(max: configured).ExecuteAsync(Run(), CancellationToken.None);

        Value<int>(result, "enqueued").Should().Be(expected);
    }

    [Fact]
    public async Task ExecuteAsync_MoreRowsThanTheScanBound_StopsReadingAtTheBoundAndSaysSo()
    {
        for (var i = 1; i <= UnindexedDocumentCatchUpJob.MaxRowsScannedPerRun + 1; i++)
        {
            _dataverse.Add(Doc(i), mimeType: "video/mp4", createdOn: Now.UtcDateTime.AddDays(-30).AddSeconds(i));
        }

        var result = await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        result.Success.Should().BeTrue();
        Value<int>(result, "selected").Should().Be(UnindexedDocumentCatchUpJob.MaxRowsScannedPerRun);
        Value<bool>(result, "scanLimitReached").Should().BeTrue();
        _queued.Should().BeEmpty();
    }

    // ── switches ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false, Tenant, true, true, "disabled")]
    [InlineData(true, null, true, true, "no-tenant-configured")]
    [InlineData(true, Tenant, false, true, "ai-search-unavailable")]
    [InlineData(true, Tenant, true, false, "indexing-disabled")]
    public async Task ExecuteAsync_SwitchedOffOrUnconfigured_SkipsAndReadsAndWritesNothing(bool enabled, string? tenant, bool ai, bool indexingOn, string reason)
    {
        _indexingOptions.PostUploadEnqueueEnabled = indexingOn;
        _dataverse.Add(Doc(1));

        var result = await CreateJob(enabled, tenant, ai).ExecuteAsync(Run(), CancellationToken.None);

        result.Success.Should().BeTrue();
        result.Skipped.Should().BeTrue();
        Value<string>(result, "skippedReason").Should().Be(reason);
        _dataverse.Queries.Should().BeEmpty("a skipped run does not read Dataverse");
        _dataverse.Updated.Should().BeEmpty();
        _queued.Should().BeEmpty();
        _log.Entries.Count(e => e.EventId == UnindexedDocumentCatchUpJob.Heartbeat).Should().Be(1);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void TheJobIsRegisteredHourlyAndOffByDefault(string? enabled, bool expectedEnabled)
    {
        var settings = new Dictionary<string, string?>();
        if (enabled is not null)
        {
            settings["UnindexedDocumentCatchUp:Enabled"] = enabled;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDistributedMemoryCache();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddAnalysisServicesModule(configuration);

        using var provider = services.BuildServiceProvider();
        var registration = provider.GetServices<ScheduledJobRegistration>().Single(r => r.Job.JobId == "unindexed-document-catch-up");

        registration.Enabled.Should().Be(expectedEnabled);
        registration.CronSchedule.Should().Be("20 * * * *");
    }

    // ── failures ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_TheQueueRefusesTheFirstJob_FailsTheRunAndStampsNothingSoTheRetryFindsItAgain()
    {
        _dataverse.Add(Doc(1));
        _dataverse.Add(Doc(2));
        _queue.Setup(q => q.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ServiceBusException("queue unavailable", ServiceBusFailureReason.ServiceCommunicationProblem));

        var act = () => CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        _dataverse.Updated.Should().BeEmpty();
        _log.Entries.Count(e => e.EventId == UnindexedDocumentCatchUpJob.Heartbeat).Should().Be(1);

        QueueAccepts();
        var retry = await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        Value<int>(retry, "enqueued").Should().Be(2);
    }

    [Fact]
    public async Task ExecuteAsync_TheQueueRefusesALaterJob_EndsTheRunWithWhatWasQueuedAndTheNextRunRevisitsTheRest()
    {
        _dataverse.Add(Doc(1));
        _dataverse.Add(Doc(2));
        _dataverse.Add(Doc(3));
        var calls = 0;
        _queue.Setup(q => q.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Returns((JobContract job, CancellationToken _) =>
            {
                if (++calls > 1)
                {
                    throw new ServiceBusException("queue unavailable", ServiceBusFailureReason.ServiceBusy);
                }

                _queued.Add(job);
                return Task.CompletedTask;
            });

        var result = await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        result.Success.Should().BeTrue("a retry would repeat the document that worked, and the next tick revisits the rest");
        result.ErrorMessage.Should().NotBeNullOrEmpty();
        Value<int>(result, "enqueued").Should().Be(1);
        Value<int>(result, "queueFaults").Should().Be(1);
        _dataverse.Updated.Should().Equal([Doc(1)], "the refused document and those after it were not stamped");

        QueueAccepts();
        await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        QueuedDocuments.Skip(1).Should().BeEquivalentTo([Doc(2), Doc(3)]);
    }

    [Fact]
    public async Task ExecuteAsync_TheQueuedStampCannotBeWritten_CountsItAndLogsNoMessageOrFileName()
    {
        _dataverse.Add(Doc(1), fileName: "privileged-settlement-terms.pdf");
        _dataverse.Add(Doc(2));
        _dataverse.UpdateFailures.Add(Doc(1));

        var result = await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        result.Success.Should().BeTrue();
        Value<int>(result, "stampFaults").Should().Be(1);
        QueuedDocuments.Should().Equal(Doc(1), Doc(2));
        var warning = _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning).Subject;
        warning.Message.Should().Contain(Doc(1).ToString()).And.Contain("InvalidOperationException");
        warning.Message.Should().NotContain("privileged").And.NotContain("refused");
        warning.Exception.Should().BeNull("the exception object carries its message");
        _log.Entries.Select(e => e.Message).Should().OnlyContain(m => !m.Contains("privileged-settlement-terms"));
    }

    [Fact]
    public async Task ExecuteAsync_DataverseCannotBeRead_FailsTheRunAndWritesNothing()
    {
        _dataverse.Add(Doc(1));
        _dataverse.ListingFailure = new TimeoutException("Dataverse did not answer");

        var act = () => CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>();
        _dataverse.Updated.Should().BeEmpty();
        _queued.Should().BeEmpty();
        _log.Entries.Count(e => e.EventId == UnindexedDocumentCatchUpJob.Heartbeat).Should().Be(1);
    }

    [Fact]
    public async Task ExecuteAsync_TheRunIsCancelledWhileQueueing_StopsAndDoesNotStampTheDocument()
    {
        _dataverse.Add(Doc(1));
        using var run = new CancellationTokenSource();
        _queue.Setup(q => q.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Returns(async (JobContract _, CancellationToken _) =>
            {
                await run.CancelAsync();
                throw new OperationCanceledException(run.Token);
            });

        var act = () => CreateJob().ExecuteAsync(Run(), run.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _dataverse.Updated.Should().BeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_ASuccessfulRun_LogsOneHeartbeatAndNoFileNames()
    {
        _dataverse.Add(Doc(1), fileName: "privileged-settlement-terms.pdf");

        await CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        _log.Entries.Count(e => e.EventId == UnindexedDocumentCatchUpJob.Heartbeat).Should().Be(1);
        _log.Entries.Select(e => e.Message).Should().OnlyContain(m => !m.Contains("privileged-settlement-terms"));
    }

    // ── the logger ──────────────────────────────────────────────────────────────────────────────────────────────────

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, EventId EventId, string Message, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, eventId, formatter(state, exception), exception));
    }

    // ── the in-memory Dataverse ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <c>sprk_document</c> rows and the job's query evaluated the way Dataverse does it: conditions (equal, null, not-null, less-than,
    /// less-or-equal, in), an OR group, a left outer link to the import batch with conditions on its alias, order by created-on, and paging by cookie (the cookie continues after the last row returned, so
    /// rows that leave the filter between pages do not shift the next page). By-id updates fail on a cancelled token, and for ids in
    /// <see cref="UpdateFailures"/>, as the live client does. A query that names a landing column this environment does not have
    /// (<see cref="LandingColumns"/>) fails, as in Dataverse.
    /// </summary>
    private sealed class FakeDataverse
    {
        private static readonly string[] AllLandingColumns = ["sprk_importbatch", "sprk_contentnotmigrated"];
        private readonly Dictionary<Guid, Dictionary<string, object?>> _rows = [];
        private readonly Dictionary<Guid, Entity> _batches = [];
        private readonly DateTime _now;
        private int _sequence;

        public FakeDataverse(DateTime now)
        {
            _now = now;
            var mock = new Mock<IGenericEntityService>(MockBehavior.Strict);
            mock.Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression query, CancellationToken _) => List(query));
            mock.Setup(s => s.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string table, Guid id, Dictionary<string, object> fields, CancellationToken ct) => Update(table, id, fields, ct));
            mock.Setup(s => s.RetrieveAsync("sprk_importbatch", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, Guid id, string[] _, CancellationToken _) => BatchReadFailure is null ? _batches[id] : throw BatchReadFailure);
            mock.Setup(s => s.GetColumnMetadataAsync("sprk_document", It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => MetadataFailure is null
                    ? LandingColumns.ToDictionary(c => c, c => new ColumnMetadata(c, null, null, null, null))
                    : throw MetadataFailure);
            Service = mock.Object;
        }

        public IGenericEntityService Service { get; }

        /// <summary>One entry per query the job sent.</summary>
        public List<(int PageNumber, bool HasCookie, int PageSize, int? TopCount)> Queries { get; } = [];

        public QueryExpression? LastQuery { get; private set; }

        /// <summary>The landing columns <c>sprk_document</c> has in this environment; default, both.</summary>
        public string[] LandingColumns { get; set; } = AllLandingColumns;

        public List<Guid> Updated { get; } = [];

        public HashSet<Guid> UpdateFailures { get; } = [];

        public Exception? ListingFailure { get; set; }

        /// <summary>How many count queries were sent (<c>ReturnTotalRecordCount</c>); they are not in <see cref="Queries"/>.</summary>
        public int Counts { get; private set; }

        public Exception? CountFailure { get; set; }

        /// <summary>Thrown when the columns of <c>sprk_document</c> are asked for.</summary>
        public Exception? MetadataFailure { get; set; }

        /// <summary>Thrown when an import batch is read by id (the guard's read, not the query's join).</summary>
        public Exception? BatchReadFailure { get; set; }

        public void Add(
            Guid id,
            DateTime? completedOn = null,
            DateTime? queuedOn = null,
            string? driveId = "drive",
            string? itemId = null,
            bool clearItem = false,
            string? fileName = "file.docx",
            int? fileSize = 1024,
            string? mimeType = null,
            int state = 0,
            DateTime? createdOn = null,
            Guid? batch = null,
            bool? contentNotMigrated = false)
        {
            _rows[id] = new Dictionary<string, object?>
            {
                ["statecode"] = state,
                ["createdon"] = createdOn ?? _now.AddDays(-2).AddMinutes(_sequence++),
                ["sprk_searchindexcompletedon"] = completedOn,
                ["sprk_searchindexqueuedon"] = queuedOn,
                ["sprk_graphdriveid"] = driveId,
                ["sprk_graphitemid"] = clearItem ? null : itemId ?? (driveId is null ? null : $"item-{id:N}"),
                ["sprk_filename"] = fileName,
                ["sprk_filesize"] = fileSize,
                ["sprk_mimetype"] = mimeType,
                ["sprk_importbatch"] = batch is { } batchId ? new EntityReference("sprk_importbatch", batchId) : null,
                ["sprk_contentnotmigrated"] = contentNotMigrated,
            };
        }

        /// <summary>Adds an import batch; a released or rolled-back one names its person unless <paramref name="withPerson"/> is false.</summary>
        public Guid AddBatch(ImportBatchStatus status, bool withPerson = true)
        {
            var id = Guid.NewGuid();
            _batches[id] = TestMigrationGuard.BatchRow(id, status, withPerson);
            return id;
        }

        public Dictionary<string, object?> Row(Guid id) => _rows[id];

        private EntityCollection List(QueryExpression query)
        {
            if (ListingFailure is not null)
            {
                throw ListingFailure;
            }

            query.EntityName.Should().Be("sprk_document");
            var counting = query.PageInfo.ReturnTotalRecordCount;
            LastQuery = counting ? LastQuery : query;
            foreach (var column in Names(query).Intersect(AllLandingColumns).Except(LandingColumns))
            {
                throw new InvalidOperationException($"'sprk_document' entity doesn't contain attribute with Name = '{column}'");
            }

            if (counting)
            {
                Counts++;
                query.TopCount.Should().BeNull("Dataverse refuses it together with a count");
                return CountFailure is null
                    ? new EntityCollection { TotalRecordCount = _rows.Count(r => Matches(query.Criteria, r.Value, query.LinkEntities)) }
                    : throw CountFailure;
            }

            Queries.Add((query.PageInfo.PageNumber, !string.IsNullOrEmpty(query.PageInfo.PagingCookie), query.PageInfo.Count, query.TopCount));
            query.Orders.Should().ContainSingle().Which.AttributeName.Should().Be("createdon");

            var ordered = _rows
                .Where(r => Matches(query.Criteria, r.Value, query.LinkEntities))
                .OrderBy(r => (DateTime)r.Value["createdon"]!)
                .ThenBy(r => r.Key)
                .ToList();

            if (!string.IsNullOrEmpty(query.PageInfo.PagingCookie))
            {
                var parts = query.PageInfo.PagingCookie.Split('|');
                var afterCreated = new DateTime(long.Parse(parts[0]), DateTimeKind.Utc);
                var afterId = Guid.Parse(parts[1]);
                ordered = ordered
                    .Where(r => (DateTime)r.Value["createdon"]! > afterCreated
                        || ((DateTime)r.Value["createdon"]! == afterCreated && r.Key.CompareTo(afterId) > 0))
                    .ToList();
            }

            var size = query.PageInfo.Count > 0 ? query.PageInfo.Count : 5000;
            var page = ordered.Take(size).ToList();
            var collection = new EntityCollection(page.Select(r => ToEntity(r.Key, r.Value, query.ColumnSet)).ToList())
            {
                MoreRecords = ordered.Count > size,
            };
            if (page.Count > 0)
            {
                var last = page[^1];
                collection.PagingCookie = $"{((DateTime)last.Value["createdon"]!).Ticks}|{last.Key}";
            }

            return collection;
        }

        /// <summary>The document's own columns the query names: selected, joined on, or in a condition with no link alias.</summary>
        private static IEnumerable<string> Names(QueryExpression query)
        {
            static IEnumerable<ConditionExpression> All(FilterExpression filter) => filter.Conditions.Concat(filter.Filters.SelectMany(All));
            return query.ColumnSet.Columns
                .Concat(query.LinkEntities.Select(l => l.LinkFromAttributeName))
                .Concat(All(query.Criteria).Where(c => string.IsNullOrEmpty(c.EntityName)).Select(c => c.AttributeName));
        }

        private bool Matches(FilterExpression filter, Dictionary<string, object?> row, DataCollection<LinkEntity> links)
        {
            var results = filter.Conditions.Select(c => Matches(c, row, links)).Concat(filter.Filters.Select(f => Matches(f, row, links)));
            return filter.FilterOperator == LogicalOperator.And ? results.All(r => r) : results.Any(r => r);
        }

        /// <summary>A column of the joined import batch; null where the left outer join found none.</summary>
        private object? Joined(LinkEntity link, string column, Dictionary<string, object?> row)
        {
            link.JoinOperator.Should().Be(JoinOperator.LeftOuter, "any other join drops every document without a batch");
            link.LinkCriteria.Conditions.Should().BeEmpty("a condition on an outer link filters nothing out");
            (link.LinkFromAttributeName, link.LinkToEntityName, link.LinkToAttributeName).Should().Be(("sprk_importbatch", "sprk_importbatch", "sprk_importbatchid"));
            return row["sprk_importbatch"] is EntityReference batch ? _batches[batch.Id].GetAttributeValue<OptionSetValue>(column)?.Value : null;
        }

        private bool Matches(ConditionExpression condition, Dictionary<string, object?> row, DataCollection<LinkEntity> links)
        {
            var value = string.IsNullOrEmpty(condition.EntityName)
                ? row[condition.AttributeName]
                : Joined(links.Single(l => l.EntityAlias == condition.EntityName), condition.AttributeName, row);
            return condition.Operator switch
            {
                ConditionOperator.Null => value is null,
                ConditionOperator.NotNull => value is not null,
                ConditionOperator.Equal => value is not null && Equals(value, condition.Values.Single()),
                ConditionOperator.In => value is not null && condition.Values.Contains(value),
                ConditionOperator.LessThan => value is DateTime d && d < (DateTime)condition.Values.Single(),
                ConditionOperator.LessEqual => value is DateTime d && d <= (DateTime)condition.Values.Single(),
                _ => throw new NotSupportedException($"The fake does not evaluate {condition.Operator}."),
            };
        }

        private static Entity ToEntity(Guid id, Dictionary<string, object?> row, ColumnSet columns)
        {
            var entity = new Entity("sprk_document", id);
            foreach (var column in columns.Columns)
            {
                // A column the row never had is absent, as in Dataverse (task 016's guard columns on a native row).
                if (row.TryGetValue(column, out var stored) && stored is { } value)
                {
                    entity[column] = value;
                }
            }

            return entity;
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
                column.Should().Be("sprk_searchindexqueuedon", "the catch-up writes only the queued stamp");
                _rows[id].Should().ContainKey(column);
                _rows[id][column] = value is DBNull ? null : value;
            }

            return Task.CompletedTask;
        }
    }
}
