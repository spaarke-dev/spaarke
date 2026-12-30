using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Jobs;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Telemetry;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using OfficeJobStatus = Sprk.Bff.Api.Models.Office.JobStatus;

namespace Sprk.Bff.Api.Tests.Api.Office;

/// <summary>
/// Issue #3136 (spaarkeai-word-add-in-r1 ISS-041): a Generate Profile request has its OWN job row, which only its job moves,
/// and the pane polls <c>GET /api/office/jobs/{jobId}</c> with the id from the 202 and ends its wait on that row.
/// </summary>
/// <remarks>
/// <para>
/// <b>The defect.</b> The pane ended its wait when the DOCUMENT's status left Pending. Every profile job writes that status, so a
/// profile job an earlier action (a version save) left running ended the wait with its own Completed while this click's job
/// was still going, and the new fields showed only after Refresh. The 202 already named a job, but the job had no row to read.
/// </para>
/// <para>
/// <b>Two halves.</b> The HTTP half (<see cref="OfficeGenerateProfileJobRowContractTests"/>) pins what the route creates, who can
/// read it, and what a refused request leaves behind. The handler half (<see cref="AppOnlyDocumentAnalysisJobHandlerJobRowTests"/>)
/// pins the row's lifecycle: Queued, Running, then Completed or Failed, and that a job from any other producer touches no row.
/// Both run over <see cref="OfficeVersionSaveWorld"/>'s in-memory <c>sprk_processingjob</c> rows, the same rows the save's own status
/// reads are tested against.
/// </para>
/// </remarks>
public class OfficeGenerateProfileJobRowContractTests : IClassFixture<OfficeGenerateProfileJobRowWebAppFactory>
{
    private static readonly Guid DocumentId = Guid.Parse("3f6d9a2c-1b4e-4c7a-9d5f-8a2b1c3d4e5f");
    private static readonly string Route = $"/api/office/documents/{DocumentId}/generate-profile";

    private const int Pending = 100000001;
    private const int Failed = 100000004;

    private readonly OfficeGenerateProfileJobRowWebAppFactory _factory;

    public OfficeGenerateProfileJobRowContractTests(OfficeGenerateProfileJobRowWebAppFactory factory)
    {
        _factory = factory;
        _factory.Reset();
        _factory.ResetStatus();
        _factory.World.FailNextJobCreate = false;
    }

    private HttpClient Client(string? oid = null)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-caller-token");
        if (oid is not null)
        {
            client.DefaultRequestHeaders.Add("X-Test-Oid", oid);
        }

        return client;
    }

    private async Task<Guid> GenerateAsync(string? oid = null)
    {
        _factory.GrantWrite(DocumentId);
        var response = await Client(oid).PostAsync(Route, content: null);
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("jobId").GetGuid();
    }

    [Fact]
    public async Task Post_GenerateProfile_CreatesTheRequestsJobRow_QueuedAndOwnedByTheCaller_AndTheJobCarriesItsId()
    {
        var jobId = await GenerateAsync();

        _factory.QueuedJobs.Should().ContainSingle().Which.JobId.Should().Be(jobId, "the queued job is the row's job");
        var row = _factory.World.ReadJob(jobId);
        row.Should().NotBeNull("the 202 names a job the pane can poll, so it has a row");
        row!.Status.Should().Be(0, "Queued: nothing has started it yet");
        row.Name.Should().StartWith("Generate Profile");
        row.Result.Should().Contain("\"createdBy\":\"test-user-oid\"", "ownership reads the creator the request authenticated");
    }

    [Fact]
    public async Task Get_Job_ByTheCallerWhoClickedGenerateProfile_ReturnsItsStatus()
    {
        var jobId = await GenerateAsync();

        var response = await Client().GetAsync($"/api/office/jobs/{jobId}");

        response.StatusCode.Should().Be(HttpStatusCode.OK, "whoever clicked Generate Profile reads their own job");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("jobId").GetGuid().Should().Be(jobId);
        body.RootElement.GetProperty("status").GetString().Should().Be("Queued");
        body.RootElement.GetProperty("jobType").GetString().Should().Be("AiProcessing");
    }

    [Fact]
    public async Task Get_Job_ByAnotherUser_Returns403_AndTheBodyNamesNothingOfTheJob()
    {
        // The route's own answer for another user's save job (JobOwnershipFilter): 403, never the status.
        var jobId = await GenerateAsync();

        var response = await Client(oid: "someone-else").GetAsync($"/api/office/jobs/{jobId}");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain("\"status\":\"Queued\"").And.NotContain("AiProcessing");
    }

    [Fact]
    public async Task Get_Job_ThatDoesNotExist_Returns404_TheAnswerAVanishedProfileJobGives()
    {
        var response = await Client().GetAsync($"/api/office/jobs/{Guid.NewGuid()}");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Get_Job_WhenUnauthenticated_Returns401()
    {
        var jobId = await GenerateAsync();
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Unauthenticated", "true");

        var response = await client.GetAsync($"/api/office/jobs/{jobId}");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Post_GenerateProfile_WhenTheJobRowCannotBeCreated_Answers503_QueuesNothing_AndPutsTheStatusBack()
    {
        _factory.GrantWrite(DocumentId);
        _factory.SetStatus(Failed);
        _factory.World.FailNextJobCreate = true;

        var response = await Client().PostAsync(Route, content: null);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, "a job nobody could follow is not accepted");
        _factory.QueuedJobs.Should().BeEmpty();
        _factory.Status.Should().Be(Failed, "nothing was queued, so nothing would ever move the status on from Pending");
    }

    [Fact]
    public async Task Post_GenerateProfile_WhenTheQueueRefuses_LeavesItsRowFailed_NotQueuedForever()
    {
        _factory.GrantWrite(DocumentId);
        _factory.SetStatus(Failed);
        _factory.RefuseNextSubmit();
        var rowsBefore = _factory.World.JobRows.Keys.ToHashSet();

        var response = await Client().PostAsync(Route, content: null);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        var row = _factory.World.JobRows.Keys.Where(id => !rowsBefore.Contains(id)).Select(id => _factory.World.ReadJob(id)!)
            .Should().ContainSingle("the request's own row").Subject;
        row.Name.Should().StartWith("Generate Profile");
        row.Status.Should().Be(3, "Failed: nothing will ever run it");
        _factory.Status.Should().Be(Failed);
    }

    [Fact]
    public async Task Post_GenerateProfile_WhenTheCallerLacksWrite_CreatesNoRow()
    {
        _factory.GrantReadOnly(DocumentId);
        var rowsBefore = _factory.World.JobRows.Count;

        var response = await Client().PostAsync(Route, content: null);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _factory.World.JobRows.Count.Should().Be(rowsBefore, "a refused request must write nothing");
    }

    [Fact]
    public async Task Post_GenerateProfile_StillWritesPendingBeforeTheRowAndTheSubmit()
    {
        _factory.GrantWrite(DocumentId);
        _factory.SetStatus(Failed);

        var response = await Client().PostAsync(Route, content: null);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        _factory.Status.Should().Be(Pending);
        _factory.StatusWrites.Should().ContainSingle().Which.JobsQueuedAtTheTime.Should().Be(0);
    }
}

/// <summary>The Pending-status fixture with <see cref="IProcessingJobService"/> over <see cref="OfficeVersionSaveWorld"/>'s job rows.</summary>
public sealed class OfficeGenerateProfileJobRowWebAppFactory : OfficeGenerateProfilePendingWebAppFactory
{
    public OfficeVersionSaveWorld World { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IProcessingJobService>();
            services.AddSingleton(JobRowsOver(World).Object);
        });
    }

    /// <summary><see cref="IProcessingJobService"/> reading and writing the world's job rows.</summary>
    internal static Mock<IProcessingJobService> JobRowsOver(OfficeVersionSaveWorld world)
    {
        var jobs = new Mock<IProcessingJobService>();
        jobs.Setup(j => j.CreateProcessingJobAsync(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((object job, CancellationToken _) => world.RecordJob(job));
        jobs.Setup(j => j.GetProcessingJobAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => world.ReadJob(id));
        jobs.Setup(j => j.UpdateProcessingJobAsync(It.IsAny<Guid>(), It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Callback((Guid id, object update, CancellationToken _) => world.UpdateJob(id, update))
            .Returns(Task.CompletedTask);
        return jobs;
    }
}

/// <summary>
/// The Generate Profile job's row through the job handler: Queued when the request is made, Running while the profile is
/// produced, then Completed or Failed — the row the pane polls — and no row at all for a job from any other producer.
/// </summary>
public class AppOnlyDocumentAnalysisJobHandlerJobRowTests
{
    private static readonly Guid DocumentId = Guid.Parse("3f6d9a2c-1b4e-4c7a-9d5f-8a2b1c3d4e5f");

    private readonly OfficeVersionSaveWorld _world = new();
    private readonly Mock<IAppOnlyAnalysisService> _analysis = new();
    private readonly Mock<IProcessingJobService> _rows;
    private readonly OfficeJobStatusService _officeJobs;

    public AppOnlyDocumentAnalysisJobHandlerJobRowTests()
    {
        _rows = OfficeGenerateProfileJobRowWebAppFactory.JobRowsOver(_world);
        // Dataverse refuses an update whose sprk_errormessage is over its 2,000-character limit; so does this row store.
        _rows.Setup(j => j.UpdateProcessingJobAsync(It.IsAny<Guid>(), It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Returns((Guid id, object update, CancellationToken _) =>
            {
                if (update.GetType().GetProperty("ErrorMessage")?.GetValue(update) is string { Length: > 2000 })
                {
                    throw new InvalidOperationException("sprk_errormessage is longer than 2000 characters.");
                }

                _world.UpdateJob(id, update);
                return Task.CompletedTask;
            });
        _officeJobs = new OfficeJobStatusService(
            _rows.Object, Mock.Of<IJobStatusService>(), TimeProvider.System, NullLogger<OfficeJobStatusService>.Instance);
    }

    private AppOnlyDocumentAnalysisJobHandler Handler(IIdempotencyService? locks = null)
    {
        var idempotency = new Mock<IIdempotencyService>();
        idempotency
            .Setup(i => i.TryAcquireProcessingLockAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        return new AppOnlyDocumentAnalysisJobHandler(
            _analysis.Object,
            locks ?? idempotency.Object,
            new Mock<DocumentTelemetry>().Object,
            NullLogger<AppOnlyDocumentAnalysisJobHandler>.Instance,
            _officeJobs);
    }

    /// <summary>Creates the request's row the way <c>OfficeProfileQueue</c> does, and the job that names it.</summary>
    private async Task<JobContract> RequestAsync(string source = OfficeProfileQueue.JobSource, int attempt = 1)
    {
        var rowId = await _officeJobs.CreateAsync(
            new JobStatusResponse
            {
                JobId = Guid.Empty,
                Status = OfficeJobStatus.Queued,
                JobType = JobType.AiProcessing,
                CurrentPhase = "Queued",
                CompletedPhases = new List<CompletedPhase>(),
                CreatedAt = DateTimeOffset.UtcNow,
                CreatedBy = "test-user-oid",
            },
            "Generate Profile - test", $"key-{Guid.NewGuid():N}", "{}", initiatedBy: null, CancellationToken.None);

        return new JobContract
        {
            JobId = rowId,
            JobType = AppOnlyDocumentAnalysisJobHandler.JobTypeName,
            SubjectId = DocumentId.ToString(),
            IdempotencyKey = AppOnlyDocumentAnalysisJobHandler.ProfileIdempotencyKey(DocumentId, rowId),
            Attempt = attempt,
            MaxAttempts = 3,
            Payload = JsonDocument.Parse(JsonSerializer.Serialize(new { DocumentId, Source = source })),
        };
    }

    private async Task<JobStatusResponse> RowOfAsync(JobContract job) =>
        (await _officeJobs.GetAsync(job.JobId, userId: null, CancellationToken.None))!;

    [Fact]
    public async Task Row_GoesQueued_Running_Completed_AndIsRunningWhileTheProfileIsProduced()
    {
        var job = await RequestAsync();
        (await RowOfAsync(job)).Status.Should().Be(OfficeJobStatus.Queued);

        OfficeJobStatus? seenWhileProfiling = null;
        _analysis
            .Setup(a => a.AnalyzeDocumentAsync(DocumentId, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns(async (Guid _, string? _, CancellationToken _) =>
            {
                seenWhileProfiling = (await RowOfAsync(job)).Status;
                return AppOnlyDocumentAnalysisResult.Success(DocumentId, profileUpdate: null);
            });

        var outcome = await Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(Sprk.Bff.Api.Services.Jobs.JobStatus.Completed);
        seenWhileProfiling.Should().Be(OfficeJobStatus.Running, "the pane sees the job running before it ends");
        var row = await RowOfAsync(job);
        row.Status.Should().Be(OfficeJobStatus.Completed);
        row.CurrentPhase.Should().Be("Complete");
        row.CompletedAt.Should().NotBeNull();
        row.CreatedBy.Should().Be("test-user-oid", "the transitions keep the creator, so the owner can still read it");
        row.Error.Should().BeNull();
    }

    [Fact]
    public async Task Row_GoesFailed_WhenTheProfileFailsForGood()
    {
        var job = await RequestAsync();
        _analysis
            .Setup(a => a.AnalyzeDocumentAsync(DocumentId, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AppOnlyDocumentAnalysisResult.Failed(DocumentId, "File type '.xyz' not supported"));

        var outcome = await Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(Sprk.Bff.Api.Services.Jobs.JobStatus.Poisoned);
        var row = await RowOfAsync(job);
        row.Status.Should().Be(OfficeJobStatus.Failed);
        row.Error.Should().NotBeNull();
        _world.JobRows[job.JobId]["ErrorMessage"].Should().Be(AppOnlyDocumentAnalysisJobHandler.FailureCodePermanent,
            "the row holds a short classified message, not the analysis's text");
    }

    [Fact]
    public async Task Row_StaysRunning_WhenAFailureWillBeRetried_AndGoesFailedOnTheLastDelivery()
    {
        var firstDelivery = await RequestAsync(attempt: 1);
        _analysis
            .Setup(a => a.AnalyzeDocumentAsync(DocumentId, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AppOnlyDocumentAnalysisResult.Failed(DocumentId, "The model is busy"));

        await Handler().ProcessAsync(firstDelivery, CancellationToken.None);
        (await RowOfAsync(firstDelivery)).Status.Should().Be(OfficeJobStatus.Running, "a retry is coming, so the request is not over");

        var lastDelivery = await RequestAsync(attempt: 3);
        await Handler().ProcessAsync(lastDelivery, CancellationToken.None);
        (await RowOfAsync(lastDelivery)).Status.Should().Be(OfficeJobStatus.Failed, "no retry is left");
    }

    // ── The processing lock (#4300) ──────────────────────────────────────────────────────────────────────────────────

    private void ProfileSucceeds() => _analysis
        .Setup(a => a.AnalyzeDocumentAsync(DocumentId, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
        .ReturnsAsync(AppOnlyDocumentAnalysisResult.Success(DocumentId, profileUpdate: null));

    private void VerifyProfiled(int times) => _analysis.Verify(
        a => a.AnalyzeDocumentAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Exactly(times));

    [Theory]
    [InlineData("held")]
    [InlineData("no answer")]
    public async Task ARefusedOrUnavailableLock_IsRetried_AndOnTheLastDeliveryTheRowGoesFailed(string why)
    {
        ProfileSucceeds();
        var redis = new LockRedis();
        var locks = redis.NewInstance();
        async Task<(JobOutcome Outcome, OfficeJobStatus Row)> DeliverAsync(int attempt)
        {
            var job = await RequestAsync(attempt: attempt);
            if (why == "held") (await locks.TryAcquireProcessingLockAsync(job.IdempotencyKey, "another job")).Should().BeTrue();
            redis.Down = why == "no answer";
            var outcome = await Handler(locks).ProcessAsync(job, CancellationToken.None);
            redis.Down = false;
            return (outcome, (await RowOfAsync(job)).Status);
        }

        var first = await DeliverAsync(attempt: 1);
        var last = await DeliverAsync(attempt: 3);

        first.Outcome.Status.Should().Be(Sprk.Bff.Api.Services.Jobs.JobStatus.Failed, "a retry, never done or poisoned");
        first.Row.Should().Be(OfficeJobStatus.Queued, "a retry is coming, so the request is not over");
        last.Outcome.Status.Should().Be(Sprk.Bff.Api.Services.Jobs.JobStatus.Failed, "the processor dead-letters the final delivery");
        last.Row.Should().Be(OfficeJobStatus.Failed, "no retry is left");
        VerifyProfiled(0);
    }

    [Fact]
    public async Task ASecondJobWithTheSameKey_RefusedWhileTheFirstRuns_IsRetried_ThenEndsDone_AndItsOwnRowGoesCompleted()
    {
        // #4944: the Office save queues again on a retry, so two jobs with one key are a normal case.
        var locks = new LockRedis().NewInstance();
        var firstJob = await RequestAsync();
        var secondJob = await RequestAsync();
        secondJob.IdempotencyKey = firstJob.IdempotencyKey;
        JobOutcome? whileRunning = null;
        _analysis
            .Setup(a => a.AnalyzeDocumentAsync(DocumentId, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                whileRunning ??= await Handler(locks).ProcessAsync(secondJob, CancellationToken.None);
                return AppOnlyDocumentAnalysisResult.Success(DocumentId, profileUpdate: null);
            });

        (await Handler(locks).ProcessAsync(firstJob, CancellationToken.None)).Status.Should().Be(Sprk.Bff.Api.Services.Jobs.JobStatus.Completed);
        whileRunning!.Status.Should().Be(Sprk.Bff.Api.Services.Jobs.JobStatus.Failed);
        (await RowOfAsync(secondJob)).Status.Should().Be(OfficeJobStatus.Queued);

        (await Handler(locks).ProcessAsync(secondJob, CancellationToken.None)).Status.Should().Be(Sprk.Bff.Api.Services.Jobs.JobStatus.Completed);

        (await RowOfAsync(secondJob)).Status.Should().Be(OfficeJobStatus.Completed, "the retry met the processed marker");
        VerifyProfiled(1);
    }

    [Fact]
    public async Task ATakeThatLandedWithoutAnAnswer_DoesNotCostTheRedeliveryItsProfile()
    {
        ProfileSucceeds();
        var redis = new LockRedis { LoseAnswerOf = LockRedis.Take };
        var locks = redis.NewInstance();
        var job = await RequestAsync();

        (await Handler(locks).ProcessAsync(job, CancellationToken.None)).Status.Should().Be(Sprk.Bff.Api.Services.Jobs.JobStatus.Failed);
        (await Handler(locks).ProcessAsync(job, CancellationToken.None)).Status.Should().Be(Sprk.Bff.Api.Services.Jobs.JobStatus.Completed);

        VerifyProfiled(1);
        (await RowOfAsync(job)).Status.Should().Be(OfficeJobStatus.Completed);
    }

    [Fact]
    public async Task Row_GoesFailed_WhenTheProfileThrowsSomethingThatIsNotRetried()
    {
        var job = await RequestAsync();
        _analysis
            .Setup(a => a.AnalyzeDocumentAsync(DocumentId, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("The profile action is misconfigured."));

        var outcome = await Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(Sprk.Bff.Api.Services.Jobs.JobStatus.Poisoned);
        (await RowOfAsync(job)).Status.Should().Be(OfficeJobStatus.Failed);
    }

    [Fact]
    public async Task AJobFromAnotherProducer_TouchesNoRow()
    {
        // A save's profile job and email intake use this job type too and have no row. Must-not-fire.
        var job = await RequestAsync(source: "EmailAttachment");
        var updatesBefore = _rows.Invocations.Count(i => i.Method.Name == nameof(IProcessingJobService.UpdateProcessingJobAsync));
        _analysis
            .Setup(a => a.AnalyzeDocumentAsync(DocumentId, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AppOnlyDocumentAnalysisResult.Success(DocumentId, profileUpdate: null));

        await Handler().ProcessAsync(job, CancellationToken.None);

        _rows.Invocations.Count(i => i.Method.Name == nameof(IProcessingJobService.UpdateProcessingJobAsync))
            .Should().Be(updatesBefore, "only a Generate Profile request has a row to move");
        (await RowOfAsync(job)).Status.Should().Be(OfficeJobStatus.Queued);
    }

    [Fact]
    public async Task AJobWhoseRowIsGone_StillProfilesTheDocument()
    {
        var job = await RequestAsync();
        _world.JobRows.Remove(job.JobId);
        _analysis
            .Setup(a => a.AnalyzeDocumentAsync(DocumentId, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AppOnlyDocumentAnalysisResult.Success(DocumentId, profileUpdate: null));

        var outcome = await Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(Sprk.Bff.Api.Services.Jobs.JobStatus.Completed, "a missing row never fails the profile");
    }

    [Fact]
    public void TheHandler_RequiresTheRowService()
    {
        // S4: it is a required dependency, so a host cannot be built that silently skips the row.
        var build = () => new AppOnlyDocumentAnalysisJobHandler(
            _analysis.Object,
            Mock.Of<IIdempotencyService>(),
            new Mock<DocumentTelemetry>().Object,
            NullLogger<AppOnlyDocumentAnalysisJobHandler>.Instance,
            officeJobs: null!);

        build.Should().Throw<ArgumentNullException>().WithParameterName("officeJobs");
    }

    [Fact]
    public async Task Row_GoesFailed_WhenTheProfileThrowsWithA5000CharacterMessage()
    {
        // S1: the exception's message used to be stored in sprk_errormessage (2,000 characters). Dataverse refused the update,
        // the failure was swallowed, and the row stayed Running until the pane's own cap.
        var job = await RequestAsync();
        var longMessage = new string('x', 5000);
        _analysis
            .Setup(a => a.AnalyzeDocumentAsync(DocumentId, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException(longMessage));

        await Handler().ProcessAsync(job, CancellationToken.None);

        (await RowOfAsync(job)).Status.Should().Be(OfficeJobStatus.Failed);
        var stored = _world.JobRows[job.JobId]["ErrorMessage"]!.ToString()!;
        stored.Length.Should().BeLessThanOrEqualTo(200);
        stored.Should().NotContain("xxx", "the exception's text is logged, never stored");
        stored.Should().Contain(nameof(InvalidOperationException));
    }

    [Fact]
    public async Task Row_StaysCompleted_WhenARedeliveryRunsAfterTheRequestFinished()
    {
        // S2: Completed is final. A redelivery that is not recognised as processed (its key mark never landed, or its
        // lock was taken over) used to write Running and then Failed over the Completed row.
        var job = await RequestAsync();
        _analysis
            .Setup(a => a.AnalyzeDocumentAsync(DocumentId, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AppOnlyDocumentAnalysisResult.Success(DocumentId, profileUpdate: null));
        await Handler().ProcessAsync(job, CancellationToken.None);
        (await RowOfAsync(job)).Status.Should().Be(OfficeJobStatus.Completed);

        _analysis.Reset();
        _analysis
            .Setup(a => a.AnalyzeDocumentAsync(DocumentId, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("The profile action is misconfigured."));
        await Handler().ProcessAsync(job, CancellationToken.None);

        var row = await RowOfAsync(job);
        row.Status.Should().Be(OfficeJobStatus.Completed);
        row.Error.Should().BeNull();
        row.CurrentPhase.Should().Be("Complete");
    }

    [Fact]
    public async Task Row_StillMovesQueuedToRunningToCompleted_ForAFirstDelivery()
    {
        // S2 must-not-fire: the guard stops a write over Completed only.
        var job = await RequestAsync();
        var seen = new List<OfficeJobStatus>();
        _analysis
            .Setup(a => a.AnalyzeDocumentAsync(DocumentId, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns(async (Guid _, string? _, CancellationToken _) =>
            {
                seen.Add((await RowOfAsync(job)).Status);
                return AppOnlyDocumentAnalysisResult.Success(DocumentId, profileUpdate: null);
            });

        await Handler().ProcessAsync(job, CancellationToken.None);

        seen.Should().Equal(OfficeJobStatus.Running);
        (await RowOfAsync(job)).Status.Should().Be(OfficeJobStatus.Completed);
    }
}
