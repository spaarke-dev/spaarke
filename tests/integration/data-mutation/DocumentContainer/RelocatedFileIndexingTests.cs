// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/DocumentContainer/**`
//   - Justification: the PublicContracts facade through which a relocation re-keys the RAG index (unified-access-
//     control-r2 task 166 f1-v1, owner round 37 item 1). Each test pins what is written or DELETED in the index and in
//     which order: the new item's index job is enqueued BEFORE any old chunk is removed; nothing is removed when the
//     enqueue fails or indexing is switched off; only this document's chunks while the old item is another record's file.
//
// Doubles are module boundaries only: IPostUploadIndexingEnqueuer (the existing indexing seam) and IRagService (the index).
// The #1510 probe (task 177) runs the real enqueuer into the real RagIndexingJobHandler; its doubles are Service Bus
// (JobSubmissionService), Dataverse (IDataverseService), the idempotency store and the file pipeline (IFileIndexingService).

using System.Text.Json;
using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Sprk.Bff.Api.Telemetry;
using Xunit;
using JobStatus = Sprk.Bff.Api.Services.Jobs.JobStatus;

namespace Sprk.Bff.Api.Tests.DataMutation.DocumentContainer;

public class RelocatedFileIndexingTests
{
    private const string Tenant = "tenant-166";
    private static readonly Guid Document = Guid.Parse("4d000000-0000-4000-8000-0000000016f1");

    private readonly Mock<IPostUploadIndexingEnqueuer> _enqueuer = new(MockBehavior.Strict);
    private readonly Mock<IRagService> _rag = new(MockBehavior.Strict);
    private readonly List<string> _order = new();
    private readonly List<(string SpeFileId, string? OnlyFor, string? Index)> _deletes = new();

    private RelocatedFileIndexing Facade(string? tenant = Tenant) => new(
        _enqueuer.Object,
        _rag.Object,
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AzureAd:TenantId"] = tenant }).Build(),
        NullLogger<RelocatedFileIndexing>.Instance);

    private static RelocatedFileIndexRequest Request(bool oldItemRemoved = true, string? previousIndex = "spaarke-files-matter-index")
        => new(Document, "b!target", "01NEWITEM", "memo.docx", 1234, "01OLDITEM", oldItemRemoved, previousIndex);

    private void Enqueue(PostUploadIndexingResult result)
        => _enqueuer.Setup(e => e.EnqueueAppOnlyIfApplicableAsync(It.IsAny<PostUploadIndexingRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((PostUploadIndexingRequest _, CancellationToken _) =>
            {
                _order.Add("enqueue");
                return result;
            });

    private void Deletes(Func<string?, Exception?>? faultFor = null)
        => _rag.Setup(r => r.DeleteSupersededFileChunksAsync(Tenant, It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns((string _, string speFileId, string? onlyFor, string? index, CancellationToken _) =>
            {
                _order.Add($"delete {index ?? "(default)"}");
                _deletes.Add((speFileId, onlyFor, index));
                return faultFor?.Invoke(index) is { } fault ? Task.FromException<int>(fault) : Task.FromResult(3);
            });

    [Fact]
    public async Task TheNewItemIsEnqueuedFirst_ThenEveryOldChunkIsRemoved_FromThePreviousAndTheDefaultIndex()
    {
        Enqueue(PostUploadIndexingResult.Submitted(Guid.NewGuid()));
        Deletes();

        var outcome = await Facade().ReindexRelocatedFileAsync(Request());

        outcome.Settled.Should().BeTrue();
        _order.Should().Equal("enqueue", "delete spaarke-files-matter-index", "delete (default)");
        _deletes.Should().OnlyContain(d => d.SpeFileId == "01OLDITEM" && d.OnlyFor == null, "the old item is gone: ALL its chunks go");
        _enqueuer.Verify(e => e.EnqueueAppOnlyIfApplicableAsync(It.Is<PostUploadIndexingRequest>(r =>
            r.TenantId == Tenant && r.DriveId == "b!target" && r.ItemId == "01NEWITEM" && r.FileName == "memo.docx"
            && r.DocumentId == Document.ToString("D") && r.Source == RelocatedFileIndexing.SourceTag), It.IsAny<CancellationToken>()), Times.Once,
            "the copy is BFF-written, so the app-only RagIndexing job may read it");
    }

    [Fact]
    public async Task WhileTheOldItemIsAnotherRecordsFile_OnlyThisDocumentsChunksOfItAreRemoved()
    {
        Enqueue(PostUploadIndexingResult.Submitted(Guid.NewGuid()));
        Deletes();

        await Facade().ReindexRelocatedFileAsync(Request(oldItemRemoved: false, previousIndex: null));

        _deletes.Should().ContainSingle().Which.Should().Be(("01OLDITEM", Document.ToString("D"), (string?)null));
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("FeatureFlagDisabled")]
    [InlineData("MissingTenantId")]
    public async Task WhenTheNewItemIsNotEnqueued_NoOldChunkIsRemoved_AndItIsPending(string why)
    {
        Enqueue(why == "failed" ? PostUploadIndexingResult.Failed("ServiceBusException") : PostUploadIndexingResult.Skipped(why));

        var outcome = await Facade().ReindexRelocatedFileAsync(Request());

        outcome.Settled.Should().BeFalse("the repeat call retries; the document is never made unsearchable by a re-index that will not come");
        _rag.Verify(r => r.DeleteSupersededFileChunksAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ANewItemThatIsNotIndexable_StillHasTheOldChunksRemoved()
    {
        Enqueue(PostUploadIndexingResult.Skipped("NonIndexableContentType"));
        Deletes();

        var outcome = await Facade().ReindexRelocatedFileAsync(Request());

        outcome.Settled.Should().BeTrue();
        _deletes.Should().HaveCount(2);
    }

    [Fact]
    public async Task WhenAnOldChunkCannotBeRemoved_ItIsPending()
    {
        Enqueue(PostUploadIndexingResult.Submitted(Guid.NewGuid()));
        Deletes(index => index is null ? new InvalidOperationException("2 of 3 superseded chunks could not be deleted") : null);

        var outcome = await Facade().ReindexRelocatedFileAsync(Request());

        outcome.Settled.Should().BeFalse();
        outcome.Detail.Should().Contain("could not be removed");
    }

    [Fact]
    public async Task AnIndexTheAllowListNoLongerAdmits_IsSkipped_TheOthersAreCleaned()
    {
        Enqueue(PostUploadIndexingResult.Submitted(Guid.NewGuid()));
        Deletes(index => index is not null
            ? new SdapProblemException("INDEX_NOT_ALLOWED", "Index not allowed", "not on the allow-list", 400)
            : null);

        var outcome = await Facade().ReindexRelocatedFileAsync(Request());

        outcome.Settled.Should().BeTrue();
        _deletes.Select(d => d.Index).Should().Equal("spaarke-files-matter-index", null);
    }

    [Fact]
    public async Task WithRagSwitchedOff_NothingWasEverIndexed_SoItIsSettled()
    {
        Enqueue(PostUploadIndexingResult.Submitted(Guid.NewGuid()));
        Deletes(_ => new FeatureDisabledException("ai.rag.disabled", "RAG is off"));

        var outcome = await Facade().ReindexRelocatedFileAsync(Request());

        outcome.Settled.Should().BeTrue();
    }

    /// <summary>
    /// #1510 probe (unified-access-control-r2 task 177): the relocation sends no parent, so the JOB HANDLER — not the
    /// enqueue — must recover it from the document row, or the moved file's new chunks carry no parent and it drops out
    /// of record-scoped search and parent-scoped RAG. Runs the REAL enqueuer (its job captured where Service Bus would
    /// take it) into the REAL handler; the doubles are Dataverse, the idempotency store and the file pipeline.
    /// </summary>
    [Fact]
    public async Task Issue1510_TheRelocatedFile_IsIndexedByTheJobHandler_UnderTheDocumentsParent()
    {
        var matter = Guid.Parse("4d000000-0000-4000-8000-0000000017a1");
        var submitted = new List<JobContract>();
        var jobs = new Mock<JobSubmissionService>(MockBehavior.Loose,
            Options.Create(new ServiceBusOptions { QueueName = "test-jobs" }),
            NullLogger<JobSubmissionService>.Instance, new Mock<ServiceBusClient>().Object);
        jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Callback<JobContract, CancellationToken>((job, _) => submitted.Add(job))
            .Returns(Task.CompletedTask);
        var enqueuer = new PostUploadIndexingEnqueuer(
            Mock.Of<IFileIndexingService>(), jobs.Object, Mock.Of<IDocumentDataverseService>(), TestDocumentIndexParentResolver.Over(),
            Mock.Of<ISearchIndexNameResolver>(r => r.GetDefaultIndexName() == "spaarke-files-index"), Options.Create(new PostUploadIndexingOptions()),
            NullLogger<PostUploadIndexingEnqueuer>.Instance);
        Deletes();

        var outcome = await new RelocatedFileIndexing(enqueuer, _rag.Object,
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AzureAd:TenantId"] = Tenant }).Build(),
                NullLogger<RelocatedFileIndexing>.Instance)
            .ReindexRelocatedFileAsync(Request());

        outcome.Settled.Should().BeTrue();
        var job = submitted.Should().ContainSingle().Subject;

        // The document row still names its matter: the relocation moved the file, not the filing.
        var dataverse = new Mock<IDataverseService>();
        var row = new Entity("sprk_document", Document) { ["sprk_matter"] = new EntityReference("sprk_matter", matter) { Name = "Acme v. Widget" } };
        dataverse.Setup(d => d.RetrieveAsync("sprk_document", Document, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(row);
        var idempotency = new Mock<IIdempotencyService>();
        idempotency.Setup(i => i.TryAcquireProcessingLockAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        FileIndexRequest? indexed = null;
        var files = new Mock<IFileIndexingService>();
        files.Setup(f => f.IndexFileAppOnlyAsync(It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
            .Callback<FileIndexRequest, CancellationToken>((r, _) => indexed = r)
            .ReturnsAsync(FileIndexingResult.Succeeded(3, TimeSpan.FromSeconds(1), Document.ToString("D")));
        var names = new Mock<ISearchIndexNameResolver>();
        names.Setup(n => n.GetDefaultIndexName()).Returns("spaarke-files-index");

        var result = await new RagIndexingJobHandler(files.Object, idempotency.Object, dataverse.Object, names.Object,
                TestDocumentIndexParentResolver.Over(dataverse.Object), new RagTelemetry(), new Sprk.Bff.Api.Services.NotificationService(Moq.Mock.Of<Spaarke.Dataverse.IGenericEntityService>(), Microsoft.Extensions.Logging.Abstractions.NullLogger<Sprk.Bff.Api.Services.NotificationService>.Instance), NullLogger<RagIndexingJobHandler>.Instance, TestMigrationGuard.Native())
            .ProcessAsync(job, CancellationToken.None);

        result.Status.Should().Be(JobStatus.Completed);
        indexed.Should().NotBeNull();
        indexed!.ParentEntity.Should().Be(new ParentEntityContext("matter", matter.ToString(), "Acme v. Widget"),
            "the moved file's chunks must stay under the record the document is filed to");
    }


    [Fact]
    public async Task WithNoTenantConfigured_NothingIsEnqueuedOrRemoved_AndItIsPending()
    {
        var outcome = await Facade(tenant: null).ReindexRelocatedFileAsync(Request());

        outcome.Settled.Should().BeFalse();
        _enqueuer.VerifyNoOtherCalls();
        _rag.VerifyNoOtherCalls();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // RefreshRefiledDocumentIndexAsync (spaarkeai-word-add-in-r1 task 154; ADR-013 path C: the email-document filing
    // mirror reaches the index only through this facade). The item did NOT move: one app-only job, nothing deleted.
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    private static RefiledDocumentIndexRequest Refiled(string discriminator = "refile-pass1")
        => new(Document, "b!drive", "01ITEM", "mail.eml", "EmailDocumentFilingMirror", discriminator);

    [Fact]
    public async Task ARefiledDocument_IsEnqueuedAppOnly_UnderTheCallersSourceAndPassKey_WithItsDocumentId_AndNoParent()
    {
        Enqueue(PostUploadIndexingResult.Submitted(Guid.NewGuid()));

        var outcome = await Facade().RefreshRefiledDocumentIndexAsync(Refiled());

        outcome.Settled.Should().BeTrue();
        _enqueuer.Verify(e => e.EnqueueAppOnlyIfApplicableAsync(It.Is<PostUploadIndexingRequest>(r =>
            r.TenantId == Tenant && r.DriveId == "b!drive" && r.ItemId == "01ITEM" && r.FileName == "mail.eml"
            && r.DocumentId == Document.ToString("D") && r.CorrelationId == Document.ToString("N")
            && r.Source == "EmailDocumentFilingMirror" && r.VersionDiscriminator == "refile-pass1"
            && r.ParentEntity == null), It.IsAny<CancellationToken>()), Times.Once,
            "no parent is sent: the job decides it from the document row when it runs");
    }

    [Fact]
    public async Task ARefreshWithNoTenantConfigured_EnqueuesNothing_AndIsPending()
    {
        var outcome = await Facade(tenant: null).RefreshRefiledDocumentIndexAsync(Refiled());

        outcome.Settled.Should().BeFalse();
        outcome.Detail.Should().Contain("tenant");
        _enqueuer.VerifyNoOtherCalls();
        _rag.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ARefreshWhoseEnqueueThrows_IsPending_AndNeverThrows()
    {
        _enqueuer.Setup(e => e.EnqueueAppOnlyIfApplicableAsync(It.IsAny<PostUploadIndexingRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("service bus is down"));

        var outcome = await Facade().RefreshRefiledDocumentIndexAsync(Refiled());

        outcome.Settled.Should().BeFalse();
        outcome.Detail.Should().Contain(nameof(InvalidOperationException));
    }

    [Theory]
    [InlineData("failed", false)]
    [InlineData("FeatureFlagDisabled", false)]
    [InlineData("MissingSpeIdentifiers", false)]
    [InlineData("NonIndexableContentType", true)]
    public async Task ARefreshThatIsNotEnqueued_IsPendingUnlessTheFileIsNotIndexable(string why, bool settled)
    {
        Enqueue(why == "failed" ? PostUploadIndexingResult.Failed("ServiceBusException") : PostUploadIndexingResult.Skipped(why));

        var outcome = await Facade().RefreshRefiledDocumentIndexAsync(Refiled());

        outcome.Settled.Should().Be(settled);
    }

    // ---- IndexBffUploadedDocumentAsync: the third caller family (BFF app-only uploads, via PostUploadFollowUp) ----

    private static UploadedDocumentIndexRequest Uploaded(string? documentId = "4d000000-0000-4000-8000-0000000016f2") =>
        new("b!drive", "01UPLOAD", "brief.pdf", 3, "application/pdf", documentId, "ExternalUpload", "corr-xyz");

    [Fact]
    public async Task AnUploadedDocument_IsEnqueuedAppOnly_WithTheTenantFromConfig_NoParent_AndTheCallersSourceAndCorrelation()
    {
        Enqueue(PostUploadIndexingResult.Submitted(Guid.NewGuid()));

        var outcome = await Facade().IndexBffUploadedDocumentAsync(Uploaded());

        outcome.Settled.Should().BeTrue();
        _enqueuer.Verify(e => e.EnqueueAppOnlyIfApplicableAsync(It.Is<PostUploadIndexingRequest>(r =>
            r.TenantId == Tenant && r.DriveId == "b!drive" && r.ItemId == "01UPLOAD" && r.FileName == "brief.pdf"
            && r.FileSizeBytes == 3 && r.ContentType == "application/pdf" && r.DocumentId == "4d000000-0000-4000-8000-0000000016f2"
            && r.Source == "ExternalUpload" && r.CorrelationId == "corr-xyz" && r.ParentEntity == null
            && r.VersionDiscriminator == null), It.IsAny<CancellationToken>()), Times.Once,
            "no parent is sent: the job decides it from the document row when it runs");
        _rag.VerifyNoOtherCalls();
    }

    /// <summary>
    /// bff-performance-r1 FR-02: the document attach route's request, through the facade into the REAL enqueuer, becomes ONE app-only
    /// <c>RagIndexing</c> job that names the document, carries no parent, is written under the caller's tenant (the tenant the inline
    /// index-file route used) and names the uploader the final-failure bell goes to.
    /// </summary>
    [Fact]
    public async Task AnAttachedDocument_BecomesOneAppOnlyRagIndexingJob_WithTheDocument_TheCallersTenant_AndTheUploader()
    {
        var submitted = new List<JobContract>();
        var jobs = new Mock<JobSubmissionService>(MockBehavior.Loose,
            Options.Create(new ServiceBusOptions { QueueName = "test-jobs" }),
            NullLogger<JobSubmissionService>.Instance, new Mock<ServiceBusClient>().Object);
        jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Callback<JobContract, CancellationToken>((job, _) => submitted.Add(job))
            .Returns(Task.CompletedTask);
        var enqueuer = new PostUploadIndexingEnqueuer(
            Mock.Of<IFileIndexingService>(), jobs.Object, Mock.Of<IDocumentDataverseService>(), TestDocumentIndexParentResolver.Over(),
            Mock.Of<ISearchIndexNameResolver>(), Options.Create(new PostUploadIndexingOptions()),
            NullLogger<PostUploadIndexingEnqueuer>.Instance);
        const string uploader = "03000000-0000-4000-8000-0000000000e1";
        const string callerTenant = "03000000-0000-4000-8000-0000000000a1";

        var outcome = await new RelocatedFileIndexing(enqueuer, _rag.Object,
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AzureAd:TenantId"] = Tenant }).Build(),
                NullLogger<RelocatedFileIndexing>.Instance)
            .IndexBffUploadedDocumentAsync(Uploaded() with
            {
                Source = "DocumentAttach",
                UploaderObjectId = uploader,
                CallerTenantId = callerTenant,
                FirstIndex = true,
            });

        outcome.Settled.Should().BeTrue();
        var job = submitted.Should().ContainSingle().Subject;
        job.JobType.Should().Be(RagIndexingJobHandler.JobTypeName);
        var payload = System.Text.Json.JsonSerializer.Deserialize<RagIndexingJobPayload>(
            job.Payload!, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        payload.DocumentId.Should().Be("4d000000-0000-4000-8000-0000000016f2");
        payload.ParentEntity.Should().BeNull("the job decides the parent from the document row");
        payload.TenantId.Should().Be(callerTenant);
        payload.UploaderObjectId.Should().Be(uploader);
        payload.FirstIndex.Should().BeTrue("task 030 review: the attach route's first index reaches the job, which then clears no parent");
        _rag.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AnUploadedDocumentWithNoTenantConfigured_IsStillOffered_WithAnEmptyTenant_AsTheFollowUpAlwaysDid()
    {
        Enqueue(PostUploadIndexingResult.Skipped("MissingTenantId"));

        var outcome = await Facade(tenant: null).IndexBffUploadedDocumentAsync(Uploaded());

        outcome.Settled.Should().BeTrue("a skip is not a failure of the upload");
        _enqueuer.Verify(e => e.EnqueueAppOnlyIfApplicableAsync(It.Is<PostUploadIndexingRequest>(r => r.TenantId == ""),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AnUploadedDocumentWhoseEnqueueReturnsFailed_IsPendingWithTheReason_AndNeverThrows()
    {
        Enqueue(PostUploadIndexingResult.Failed("ServiceBusException"));

        var outcome = await Facade().IndexBffUploadedDocumentAsync(Uploaded());

        outcome.Settled.Should().BeFalse();
        outcome.Detail.Should().Be("ServiceBusException");
    }

    [Fact]
    public async Task AnUploadedDocumentWhoseEnqueueThrows_IsPending_AndNeverThrows()
    {
        _enqueuer.Setup(e => e.EnqueueAppOnlyIfApplicableAsync(It.IsAny<PostUploadIndexingRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("service bus is down"));

        var outcome = await Facade().IndexBffUploadedDocumentAsync(Uploaded());

        outcome.Settled.Should().BeFalse();
        outcome.Detail.Should().Contain(nameof(InvalidOperationException));
    }

    [Theory]
    [InlineData("FeatureFlagDisabled")]
    [InlineData("NonIndexableContentType")]
    public async Task AnUploadedDocumentThatIsSkipped_IsSettled_ItIsNotAFailureOfTheUpload(string why)
    {
        Enqueue(PostUploadIndexingResult.Skipped(why));

        var outcome = await Facade().IndexBffUploadedDocumentAsync(Uploaded());

        outcome.Settled.Should().BeTrue();
        outcome.Detail.Should().Contain(why);
    }

    [Fact]
    public async Task AnUploadedDocumentWhoseCallerCancels_PropagatesTheCancellation()
    {
        using var cts = new CancellationTokenSource();
        _enqueuer.Setup(e => e.EnqueueAppOnlyIfApplicableAsync(It.IsAny<PostUploadIndexingRequest>(), It.IsAny<CancellationToken>()))
            .Returns((PostUploadIndexingRequest _, CancellationToken token) =>
            {
                cts.Cancel();
                token.ThrowIfCancellationRequested();
                return Task.FromResult(PostUploadIndexingResult.Submitted(Guid.NewGuid()));
            });

        var act = () => Facade().IndexBffUploadedDocumentAsync(Uploaded(), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task PostUploadFollowUp_IndexesThroughTheFacade_NotTheEnqueuer_AndLogsAPendingOutcome()
    {
        var facade = new Mock<IRelocatedFileIndexing>(MockBehavior.Strict);
        UploadedDocumentIndexRequest? seen = null;
        facade.Setup(f => f.IndexBffUploadedDocumentAsync(It.IsAny<UploadedDocumentIndexRequest>(), It.IsAny<CancellationToken>()))
            .Callback((UploadedDocumentIndexRequest r, CancellationToken _) => seen = r)
            .ReturnsAsync(RelocatedFileIndexOutcome.Pending("ServiceBusException"));
        var logger = new Mock<Microsoft.Extensions.Logging.ILogger>();
        logger.Setup(l => l.IsEnabled(It.IsAny<Microsoft.Extensions.Logging.LogLevel>())).Returns(true);
        var jobs = new Mock<JobSubmissionService>(MockBehavior.Strict,
            Options.Create(new ServiceBusOptions { QueueName = "test-jobs" }),
            NullLogger<JobSubmissionService>.Instance, new Mock<ServiceBusClient>().Object).Object; // the id is not a GUID: no profile job

        await Sprk.Bff.Api.Services.Ai.Jobs.PostUploadFollowUp.QueueIndexingAndProfileAsync(
            "Matter", Guid.NewGuid(), "not-a-guid",
            new Sprk.Bff.Api.Services.Ai.Jobs.PostUploadFilePointers("b!drive", "01UPLOAD", "brief.pdf", 3, null),
            "application/pdf", "ConsoleUpload", "[TEST]", facade.Object, jobs,
            "corr-1", logger.Object);

        seen.Should().NotBeNull();
        seen!.ItemId.Should().Be("01UPLOAD");
        seen.Source.Should().Be("ConsoleUpload");
        seen.CorrelationId.Should().Be("corr-1");
        seen.DocumentId.Should().Be("not-a-guid");
        var warnings = logger.Invocations
            .Where(i => i.Method.Name == "Log" && Equals(i.Arguments[0], Microsoft.Extensions.Logging.LogLevel.Warning))
            .Select(i => i.Arguments[2]?.ToString() ?? string.Empty)
            .ToList();
        warnings.Should().Contain(m => m.Contains("Queueing indexing") && m.Contains("ServiceBusException"),
            "a pending outcome is logged like a failed enqueue always was");
    }

    [Fact]
    public async Task ARefreshNeverDeletesAChunk_TheItemDidNotMove()
    {
        Enqueue(PostUploadIndexingResult.Submitted(Guid.NewGuid()));

        await Facade().RefreshRefiledDocumentIndexAsync(Refiled());

        _rag.VerifyNoOtherCalls();
    }

    /// <summary>
    /// uac-r2 condition 3: a re-file sends no parent, so the JOB HANDLER decides it from the document row WHEN IT RUNS
    /// (RagIndexingJobHandler: <c>DecideAsync(payload.DocumentId)</c>, not the enqueue). The real facade, enqueuer and handler
    /// run; the row names the NEW matter when the handler reads it, as after a re-file. The job input carries the document id
    /// and no parent; the chunks take the NEW filing.
    /// </summary>
    [Fact]
    public async Task ARefiledDocument_IsIndexedByTheJobHandler_UnderTheNewFiling_NotTheStaleOne()
    {
        var newMatter = Guid.Parse("4d000000-0000-4000-8000-0000000018a2");
        var submitted = new List<JobContract>();
        var jobs = new Mock<JobSubmissionService>(MockBehavior.Loose,
            Options.Create(new ServiceBusOptions { QueueName = "test-jobs" }),
            NullLogger<JobSubmissionService>.Instance, new Mock<ServiceBusClient>().Object);
        jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Callback<JobContract, CancellationToken>((job, _) => submitted.Add(job))
            .Returns(Task.CompletedTask);
        var enqueuer = new PostUploadIndexingEnqueuer(
            Mock.Of<IFileIndexingService>(), jobs.Object, Mock.Of<IDocumentDataverseService>(), TestDocumentIndexParentResolver.Over(),
            Mock.Of<ISearchIndexNameResolver>(r => r.GetDefaultIndexName() == "spaarke-files-index"), Options.Create(new PostUploadIndexingOptions()),
            NullLogger<PostUploadIndexingEnqueuer>.Instance);

        var outcome = await new RelocatedFileIndexing(enqueuer, _rag.Object,
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AzureAd:TenantId"] = Tenant }).Build(),
                NullLogger<RelocatedFileIndexing>.Instance)
            .RefreshRefiledDocumentIndexAsync(Refiled());

        outcome.Settled.Should().BeTrue();
        var job = submitted.Should().ContainSingle().Subject;
        var payload = job.Payload!.RootElement.Deserialize<RagIndexingJobPayload>()!;
        payload.DocumentId.Should().Be(Document.ToString("D"));
        payload.ParentEntity.Should().BeNull("a stale parent must not travel in the job: the row is read when the job runs");
        _rag.VerifyNoOtherCalls();

        // The mirror's write lands between the enqueue and the job: the row now names the NEW matter only.
        var dataverse = new Mock<IDataverseService>();
        var row = new Entity("sprk_document", Document) { ["sprk_matter"] = new EntityReference("sprk_matter", newMatter) { Name = "New matter" } };
        dataverse.Setup(d => d.RetrieveAsync("sprk_document", Document, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(row);
        var idempotency = new Mock<IIdempotencyService>();
        idempotency.Setup(i => i.TryAcquireProcessingLockAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        FileIndexRequest? indexed = null;
        var files = new Mock<IFileIndexingService>();
        files.Setup(f => f.IndexFileAppOnlyAsync(It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
            .Callback<FileIndexRequest, CancellationToken>((r, _) => indexed = r)
            .ReturnsAsync(FileIndexingResult.Succeeded(3, TimeSpan.FromSeconds(1), Document.ToString("D")));
        var names = new Mock<ISearchIndexNameResolver>();
        names.Setup(n => n.GetDefaultIndexName()).Returns("spaarke-files-index");

        var result = await new RagIndexingJobHandler(files.Object, idempotency.Object, dataverse.Object, names.Object,
                TestDocumentIndexParentResolver.Over(dataverse.Object), new RagTelemetry(), new Sprk.Bff.Api.Services.NotificationService(Moq.Mock.Of<Spaarke.Dataverse.IGenericEntityService>(), Microsoft.Extensions.Logging.Abstractions.NullLogger<Sprk.Bff.Api.Services.NotificationService>.Instance), NullLogger<RagIndexingJobHandler>.Instance, TestMigrationGuard.Native())
            .ProcessAsync(job, CancellationToken.None);

        result.Status.Should().Be(JobStatus.Completed);
        indexed.Should().NotBeNull();
        indexed!.ParentEntity.Should().Be(new ParentEntityContext("matter", newMatter.ToString(), "New matter"),
            "the re-filed document's chunks take the parent of its NEW filing");
        indexed.ReplaceParentEntity.Should().BeTrue("the old parent is replaced, not kept");
    }
}
