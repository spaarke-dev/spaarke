// Regression anchor for GitHub issue #3667 (follow-up of spaarke-ai-platform-consolidation-r1 task 043, #3657): when the document
// profile finished BEFORE the document's first index ran, the profile queued its own re-index and the first index then indexed the
// same content again (dev, 2026-12-11, an outbound .eml: the [ProfileReindex] job at 14:17:20 and the post-send first index at
// 14:17:21 both wrote the same chunk). Exactly one index must read the row after the profile wrote its party names, in every order:
//
//   - profile first: no completed index yet, so the profile queues nothing; the first index reads the names itself (one index);
//   - first index first: the index completed before the profile, so the profile queues one re-index (task 043's guarantee);
//   - overlap: the index read the row before the profile wrote it and stamped after the profile looked at the row; the index job
//     reads the names again after its stamp and indexes once more;
//   - no profile: one index, no re-index, no second pass.
//
// Both handlers and the enqueuer are real. Doubles sit at their boundaries only: one in-memory document row shared by every reader and
// writer (the profile's names, the index's completion stamp), the profile service, the file index pipeline (which "reads" the names
// from that row when it runs, as FileIndexingService does), the idempotency store and the Service Bus wire.

using System.Text.Json;
using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Jobs;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Sprk.Bff.Api.Telemetry;
using Xunit;
using JobStatus = Sprk.Bff.Api.Services.Jobs.JobStatus;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3667_ProfileReindexDoubleIndexTests
{
    private const string FileName = "outbound-email.eml";
    private const string Drive = "drive-3667";
    private const string Item = "item-3667";
    private const string Tenant = "tenant-3667";
    private const string ProfileOrganizations = "Acme Holdings; Birch Partners";
    private const string ProfilePeople = "Dana Reyes";
    private static readonly Guid DocumentId = Guid.Parse("1f6e698a-3667-4000-8000-0000000000a1");

    /// <summary>The key of the document's first index (the post-send enrichment step, the upload: no discriminator).</summary>
    private static readonly string FirstIndexKey = $"rag-index-{Drive}-{Item}";

    // ── the one document row every reader and writer shares ─────────────────────────────────────────────────────────────

    private string? _organizations;
    private string? _people;
    private DateTime? _completedOn;
    private DateTime? _legacyIndexedOn;

    // ── doubles ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    private readonly Mock<IAppOnlyAnalysisService> _analysis = new();
    private readonly Mock<IIdempotencyService> _idempotency = new();
    private readonly Mock<IDocumentDataverseService> _documents = new();
    private readonly Mock<IGenericEntityService> _rows = new();
    private readonly Mock<IFileIndexingService> _files = new();
    private readonly Mock<JobSubmissionService> _queue;
    private readonly CapturingLogger<AppOnlyDocumentAnalysisJobHandler> _profileLog = new();
    private readonly List<JobContract> _queued = [];

    /// <summary>What each index pass read from the row: the names it stamped on the chunks (the last one is what search holds).</summary>
    private readonly List<(string? Organizations, string? People)> _indexReads = [];

    /// <summary>Runs inside an index pass, after it read the names and before it returns (a profile that lands mid-index).</summary>
    private Func<Task>? _duringFirstIndexPass;

    /// <summary>Runs right after the index job's completion stamp is written (a profile that lands after the stamp).</summary>
    private Func<Task>? _afterFirstStamp;

    public Issue3667_ProfileReindexDoubleIndexTests()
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

        _idempotency.Setup(x => x.IsEventProcessedAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        _idempotency.Setup(x => x.TryAcquireProcessingLockAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _idempotency.Setup(x => x.TryAcquireProcessingLockAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _idempotency.Setup(x => x.MarkEventAsProcessedAsync(It.IsAny<string>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _idempotency.Setup(x => x.ClearEventProcessedAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _idempotency.Setup(x => x.ReleaseProcessingLockAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        // The profile service writes its fields (the party names) and returns success, as AppOnlyAnalysisService does.
        _analysis.Setup(a => a.AnalyzeDocumentAsync(DocumentId, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback(() =>
            {
                _organizations = ProfileOrganizations;
                _people = ProfilePeople;
            })
            .ReturnsAsync(() => AppOnlyDocumentAnalysisResult.Success(DocumentId, profileUpdate: null));

        // The row as GetDocumentAsync answers it (the profile job's read): the file pointer and the index stamps.
        _documents.Setup(d => d.GetDocumentAsync(DocumentId.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new DocumentEntity
            {
                Id = DocumentId.ToString(),
                Name = FileName,
                FileName = FileName,
                FileSize = 4096,
                MimeType = "message/rfc822",
                GraphDriveId = Drive,
                GraphItemId = Item,
                Status = DocumentStatus.Active,
                SearchIndexCompletedOn = _completedOn,
                SearchIndexedOn = _legacyIndexedOn,
            });

        // The index job's completion stamp.
        _documents.Setup(d => d.UpdateDocumentAsync(DocumentId.ToString(), It.IsAny<UpdateDocumentRequest>(), It.IsAny<CancellationToken>()))
            .Returns<string, UpdateDocumentRequest, CancellationToken>(async (_, update, _) =>
            {
                if (update.SearchIndexCompletedOn is { } completed)
                {
                    _completedOn = completed;
                    if (_afterFirstStamp is { } hook)
                    {
                        _afterFirstStamp = null;
                        await hook();
                    }
                }
            });

        // The party columns as the index job reads them (before and after the index).
        _rows.Setup(r => r.RetrieveAsync("sprk_document", DocumentId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var row = new Entity("sprk_document", DocumentId);
                row["sprk_extractorganization"] = _organizations;
                row["sprk_extractpeople"] = _people;
                return row;
            });

        // The index pipeline reads the names from the row part-way through (FileIndexingService.ReadPartyNamesAsync) and writes 1 chunk.
        _files.Setup(f => f.IndexFileAppOnlyAsync(It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
            .Returns<FileIndexRequest, CancellationToken>(async (_, _) =>
            {
                _indexReads.Add((_organizations, _people));
                if (_duringFirstIndexPass is { } hook)
                {
                    _duringFirstIndexPass = null;
                    await hook();
                }

                return new FileIndexingResult { Success = true, ChunksIndexed = 1, SpeFileId = Item, DocumentId = DocumentId.ToString() };
            });
    }

    // ── the pieces ──────────────────────────────────────────────────────────────────────────────────────────────────────

    private PostUploadIndexingEnqueuer Enqueuer() =>
        new(
            Mock.Of<IFileIndexingService>(),
            _queue.Object,
            _documents.Object,
            TestDocumentIndexParentResolver.Over(),
            Mock.Of<ISearchIndexNameResolver>(r => r.GetDefaultIndexName() == "spaarke-files-index"),
            Options.Create(new PostUploadIndexingOptions()),
            NullLogger<PostUploadIndexingEnqueuer>.Instance);

    private AppOnlyDocumentAnalysisJobHandler ProfileHandler() =>
        new(
            _analysis.Object,
            _idempotency.Object,
            new Mock<DocumentTelemetry>().Object,
            _profileLog,
            new Sprk.Bff.Api.Services.Office.OfficeJobStatusService(
                Mock.Of<IProcessingJobService>(),
                Mock.Of<Sprk.Bff.Api.Services.Office.IJobStatusService>(),
                TimeProvider.System,
                NullLogger<Sprk.Bff.Api.Services.Office.OfficeJobStatusService>.Instance),
            _documents.Object,
            Enqueuer(),
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["TENANT_ID"] = Tenant }).Build());

    private RagIndexingJobHandler IndexHandler() =>
        new(
            _files.Object,
            _idempotency.Object,
            _documents.Object,
            Mock.Of<ISearchIndexNameResolver>(r => r.GetDefaultIndexName() == "spaarke-files-index"),
            TestDocumentIndexParentResolver.Over(),
            new RagTelemetry(),
            new Sprk.Bff.Api.Services.NotificationService(Mock.Of<IGenericEntityService>(), NullLogger<Sprk.Bff.Api.Services.NotificationService>.Instance),
            NullLogger<RagIndexingJobHandler>.Instance,
            TestMigrationGuard.Native(),
            _rows.Object);

    private static JobContract ProfileJob() => new()
    {
        JobId = Guid.NewGuid(),
        JobType = AppOnlyDocumentAnalysisJobHandler.JobTypeName,
        SubjectId = DocumentId.ToString(),
        CorrelationId = "corr-3667-profile",
        IdempotencyKey = AppOnlyDocumentAnalysisJobHandler.ProfileIdempotencyKey(DocumentId),
        Attempt = 1,
        MaxAttempts = 3,
        Payload = JsonDocument.Parse(JsonSerializer.Serialize(new AppOnlyDocumentAnalysisPayload
        {
            DocumentId = DocumentId,
            Source = "OutboundEmailArchival",
            EnqueuedAt = DateTimeOffset.UtcNow,
        })),
    };

    /// <summary>The document's first index, as the post-send enrichment step queues it (item key, a parent from the communication).</summary>
    private static JobContract FirstIndexJob() => new()
    {
        JobId = Guid.NewGuid(),
        JobType = RagIndexingJobHandler.JobTypeName,
        SubjectId = DocumentId.ToString(),
        CorrelationId = "corr-3667-send",
        IdempotencyKey = FirstIndexKey,
        Attempt = 1,
        MaxAttempts = 3,
        Payload = JsonDocument.Parse(JsonSerializer.Serialize(new RagIndexingJobPayload
        {
            TenantId = Tenant,
            DriveId = Drive,
            ItemId = Item,
            FileName = FileName,
            DocumentId = DocumentId.ToString(),
            ParentEntity = new Sprk.Bff.Api.Models.Ai.ParentEntityContext(Sprk.Bff.Api.Models.Ai.ParentEntityContext.EntityTypes.Matter, Guid.NewGuid().ToString(), "Matter 3667"),
            Source = "OutboundEmail",
            EnqueuedAt = DateTimeOffset.UtcNow,
        })),
    };

    private Task<JobOutcome> RunProfileAsync() => ProfileHandler().ProcessAsync(ProfileJob(), CancellationToken.None);

    private Task<JobOutcome> RunFirstIndexAsync() => IndexHandler().ProcessAsync(FirstIndexJob(), CancellationToken.None);

    /// <summary>Delivers every re-index the profile queued to the index handler (the queue drained).</summary>
    private async Task RunQueuedReindexesAsync()
    {
        foreach (var job in _queued.ToList())
        {
            (await IndexHandler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);
        }
    }

    private void SearchHoldsTheProfileNames() =>
        _indexReads.Last().Should().Be((ProfileOrganizations, ProfilePeople), "the last index written must carry the names the profile wrote");

    // ── profile first ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ProfileFirst_TheProfileQueuesNoReindex_AndTheFirstIndexIsTheOnlyIndex()
    {
        // Dev, 2026-12-11: the profile finished at 14:17:19, the post-send step queued the first index at 14:17:21.
        (await RunProfileAsync()).Status.Should().Be(JobStatus.Completed);

        _queued.Should().BeEmpty("no index has completed, so the first index is still to come and reads the profile's names itself");
        _profileLog.Entries.Should().Contain(e => e.Message.Contains("[ProfileReindex] No re-index") && e.Message.Contains("no completed index"));

        (await RunFirstIndexAsync()).Status.Should().Be(JobStatus.Completed);
        await RunQueuedReindexesAsync();

        _indexReads.Should().ContainSingle("exactly one index runs");
        SearchHoldsTheProfileNames();
    }

    // ── first index first (task 043's guarantee) ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task FirstIndexFirst_TheProfileQueuesOneReindex_AndItCarriesTheProfileNames()
    {
        (await RunFirstIndexAsync()).Status.Should().Be(JobStatus.Completed);
        _completedOn.Should().NotBeNull();
        _indexReads.Should().ContainSingle().Which.Should().Be(((string?)null, (string?)null), "the profile had not written yet");

        (await RunProfileAsync()).Status.Should().Be(JobStatus.Completed);

        var reindex = _queued.Should().ContainSingle("the index completed before the profile, so the profile re-indexes once").Subject;
        reindex.IdempotencyKey.Should().StartWith($"{FirstIndexKey}-version-profile-");

        await RunQueuedReindexesAsync();

        _indexReads.Should().HaveCount(2);
        SearchHoldsTheProfileNames();
    }

    [Fact]
    public async Task FirstIndexFirst_ADocumentIndexedBeforeTheLifecycleColumns_StillGetsTheReindex()
    {
        // A document indexed before R3 carries only the legacy stamp; it has chunks all the same.
        _legacyIndexedOn = new DateTime(2025, 3, 1, 9, 0, 0, DateTimeKind.Utc);

        await RunProfileAsync();

        _queued.Should().ContainSingle();
    }

    // ── the two overlapping ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Overlap_TheProfileLandsAfterTheIndexReadTheRowAndBeforeItsStamp_TheIndexJobIndexesAgain()
    {
        // The first index has read the (empty) names; the profile writes its names, finds no completion stamp and queues nothing.
        _duringFirstIndexPass = async () => (await RunProfileAsync()).Status.Should().Be(JobStatus.Completed);

        (await RunFirstIndexAsync()).Status.Should().Be(JobStatus.Completed);
        await RunQueuedReindexesAsync();

        _queued.Should().BeEmpty("the row had no completion stamp when the profile looked");
        _indexReads.Should().HaveCount(2, "the index job saw the names change during its run and indexed once more");
        _indexReads[0].Should().Be(((string?)null, (string?)null));
        SearchHoldsTheProfileNames();
        _completedOn.Should().NotBeNull();
    }

    [Fact]
    public async Task Overlap_TheProfileLandsRightAfterTheStamp_TheNamesStillReachTheIndex()
    {
        // The narrowest window: the profile writes after the stamp, so it sees a completed index and queues its re-index; the index
        // job's read after its stamp may see the new names as well. Both are allowed (safe side); the chunks must end with the names.
        _afterFirstStamp = async () => (await RunProfileAsync()).Status.Should().Be(JobStatus.Completed);

        (await RunFirstIndexAsync()).Status.Should().Be(JobStatus.Completed);
        await RunQueuedReindexesAsync();

        _queued.Should().ContainSingle();
        _indexReads.Count.Should().BeInRange(2, 3);
        SearchHoldsTheProfileNames();
    }

    [Fact]
    public async Task Overlap_TheSecondPassFails_TheMarkerIsClearedAndTheJobIsRetried()
    {
        _duringFirstIndexPass = async () => await RunProfileAsync();
        var passes = 0;
        _files.Setup(f => f.IndexFileAppOnlyAsync(It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
            .Returns<FileIndexRequest, CancellationToken>(async (_, _) =>
            {
                passes++;
                _indexReads.Add((_organizations, _people));
                if (_duringFirstIndexPass is { } hook)
                {
                    _duringFirstIndexPass = null;
                    await hook();
                }

                return passes == 1
                    ? new FileIndexingResult { Success = true, ChunksIndexed = 1 }
                    : new FileIndexingResult { Success = false, ErrorMessage = "Search service throttled" };
            });

        var outcome = await RunFirstIndexAsync();

        outcome.Status.Should().Be(JobStatus.Failed, "a retry must index again: the chunks may still lack the names");
        _idempotency.Verify(x => x.ClearEventProcessedAsync(FirstIndexKey, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Overlap_TheSecondPassThrows_TheMarkerIsStillCleared()
    {
        _duringFirstIndexPass = async () => await RunProfileAsync();
        var passes = 0;
        _files.Setup(f => f.IndexFileAppOnlyAsync(It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
            .Returns<FileIndexRequest, CancellationToken>(async (_, _) =>
            {
                passes++;
                _indexReads.Add((_organizations, _people));
                if (_duringFirstIndexPass is { } hook)
                {
                    _duringFirstIndexPass = null;
                    await hook();
                }

                return passes == 1
                    ? new FileIndexingResult { Success = true, ChunksIndexed = 1 }
                    : throw new HttpRequestException("search unavailable");
            });

        var outcome = await RunFirstIndexAsync();

        outcome.Status.Should().Be(JobStatus.Failed);
        _idempotency.Verify(x => x.ClearEventProcessedAsync(FirstIndexKey, It.IsAny<CancellationToken>()), Times.Once);
    }

    // ── no profile ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task NoProfile_TheFirstIndexRunsOnce_AndNothingIsReindexed()
    {
        (await RunFirstIndexAsync()).Status.Should().Be(JobStatus.Completed);
        await RunQueuedReindexesAsync();

        _queued.Should().BeEmpty();
        _indexReads.Should().ContainSingle("names that did not change during the index need no second pass");
        _idempotency.Verify(x => x.ClearEventProcessedAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task NoProfile_AProfileThatFails_QueuesNoReindex_AndTheFirstIndexRunsOnce()
    {
        _analysis.Setup(a => a.AnalyzeDocumentAsync(DocumentId, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AppOnlyDocumentAnalysisResult.Failed(DocumentId, "Text extraction failed"));
        _completedOn = new DateTime(2026, 12, 11, 14, 17, 10, DateTimeKind.Utc); // even with a completed index

        (await RunProfileAsync()).Status.Should().NotBe(JobStatus.Completed);
        _queued.Should().BeEmpty();

        _completedOn = null;
        (await RunFirstIndexAsync()).Status.Should().Be(JobStatus.Completed);

        _indexReads.Should().ContainSingle();
    }

    // ── the two rules on their own ──────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true, false, null, true)]   // the R3 completion stamp
    [InlineData(false, true, null, true)]   // the legacy date only
    [InlineData(false, false, true, true)]  // the legacy flag only
    [InlineData(false, false, false, false)]
    [InlineData(false, false, null, false)] // never indexed
    public void HasCompletedIndex_ReadsAnyOfTheThreeStamps(bool completedOn, bool indexedOn, bool? indexed, bool expected)
    {
        var row = new DocumentEntity
        {
            Id = DocumentId.ToString(),
            Name = FileName,
            SearchIndexCompletedOn = completedOn ? DateTime.UtcNow : null,
            SearchIndexedOn = indexedOn ? DateTime.UtcNow : null,
            SearchIndexed = indexed,
        };

        AppOnlyDocumentAnalysisJobHandler.HasCompletedIndex(row).Should().Be(expected);
    }

    [Fact]
    public void PartyNamesChangedDuringIndex_ComparesTheNamesAsTheIndexStampsThem()
    {
        static RagIndexingJobHandler.PartyNames Names(string orgs, string people) =>
            new(ProfilePartyNames.Parse(orgs), ProfilePartyNames.Parse(people));

        var none = Names("", "");
        var some = Names("Acme", "Dana Reyes");

        RagIndexingJobHandler.PartyNamesChangedDuringIndex(none, some).Should().BeTrue("the profile wrote names during the index");
        RagIndexingJobHandler.PartyNamesChangedDuringIndex(some, some).Should().BeFalse();
        RagIndexingJobHandler.PartyNamesChangedDuringIndex(none, none).Should().BeFalse("a profile with no names changes nothing on the chunks");
        RagIndexingJobHandler.PartyNamesChangedDuringIndex(Names("Acme; Birch", ""), Names("Acme, Birch", "")).Should().BeFalse("the same names stored another way");
        RagIndexingJobHandler.PartyNamesChangedDuringIndex(null, some).Should().BeTrue("a failed read before the index takes the safe side");
        RagIndexingJobHandler.PartyNamesChangedDuringIndex(null, none).Should().BeFalse();
        RagIndexingJobHandler.PartyNamesChangedDuringIndex(some, null).Should().BeFalse("nothing to compare with after a failed read");
    }

    // ── the logger ──────────────────────────────────────────────────────────────────────────────────────────────────────

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception), exception));
    }
}
