using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Api.Admin;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Admin;

/// <summary>
/// The wire contract and the safety rules of the intake run admin endpoints (spaarke-intake-pipeline-r1 task 023, FR-15, NFR-06):
/// <c>GET /api/admin/intake/runs[/{runId}]</c>, <c>GET /api/admin/intake/dlq</c> and <c>POST /api/admin/intake/dlq/redrive</c>. The real
/// BFF host (real <c>SystemAdmin</c> policy, real routes, real <c>DeadLetterQueueService</c> with its queue allow-list, real
/// <see cref="IntakeRunStore"/> and <see cref="IntakeRunJobHandler"/>) over two doubled boundaries: Dataverse and Service Bus.
/// </summary>
/// <remarks>Maintain-class (ADR-038, endpoint contract and a write path that re-drives queue work). No test here reads a message body back out of a response.</remarks>
public sealed class IntakeRunsAdminEndpointsContractTests : IClassFixture<IntakeAdminHostFixture>
{
    private const string Base = "/api/admin/intake";
    private const string SecretOne = "CONFIDENTIAL-PAYLOAD-ONE";
    private const string SecretTwo = "CONFIDENTIAL-PAYLOAD-TWO";
    private const string SecretThree = "CONFIDENTIAL-RAW-BODY-THREE";

    private readonly IntakeAdminHostFixture _fixture;

    public IntakeRunsAdminEndpointsContractTests(IntakeAdminHostFixture fixture)
    {
        _fixture = fixture;
    }

    private FakeDlqServiceBus Bus => _fixture.Bus;

    // ── Authorization: every route, 401 then 403 (ADR-008, FR-15a) ──────────────────────────────────────────

    public static TheoryData<string, string> Routes() => new()
    {
        { "GET", $"{Base}/runs" },
        { "GET", $"{Base}/runs/{Guid.NewGuid()}" },
        { "GET", $"{Base}/dlq" },
        { "POST", $"{Base}/dlq/redrive" },
        { "POST", $"{Base}/runs/{Guid.NewGuid()}/redrive" },
    };

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task EveryRoute_WithNoToken_Is401_AndTouchesNothing(string method, string path)
    {
        var bed = _fixture.Arrange();
        using var client = _fixture.CreateUnauthenticatedClient();

        var response = await client.SendAsync(Request(method, path));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        Bus.ReceiverQueues.Should().BeEmpty();
        bed.Dataverse.Writes.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task EveryRoute_ForANonAdministrator_Is403_AndTouchesNothing(string method, string path)
    {
        var bed = _fixture.Arrange();
        using var client = _fixture.CreateNonAdminClient();

        var response = await client.SendAsync(Request(method, path));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Bus.ReceiverQueues.Should().BeEmpty();
        bed.Dataverse.Writes.Should().BeEmpty();
    }

    private static HttpRequestMessage Request(string method, string path) =>
        new(new HttpMethod(method), path)
        {
            Content = method == "POST" ? JsonContent.Create(new { sequenceNumbers = new long[] { 1001 } }) : null,
        };

    // ── Runs: the list ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ListRuns_ByStatusAndStage_ReturnsOnlyMatchingIntakeRuns_NewestFirst_AndNeverAnOfficeJob()
    {
        var bed = _fixture.Arrange();
        var now = DateTime.UtcNow;
        var older = SeedRun(bed, 1, status: ProcessingJobStatus.InProgress, stage: "Analyse", createdOn: now.AddHours(-2));
        var newer = SeedRun(bed, 2, status: ProcessingJobStatus.InProgress, stage: "Analyse", createdOn: now.AddHours(-1));
        var otherStage = SeedRun(bed, 3, status: ProcessingJobStatus.InProgress, stage: "Classify", createdOn: now.AddMinutes(-30));
        var done = SeedRun(bed, 4, status: ProcessingJobStatus.Completed, stage: "Record", createdOn: now.AddMinutes(-20));
        var office = SeedRun(bed, 5, status: ProcessingJobStatus.InProgress, stage: "Analyse", createdOn: now, jobType: ProcessingJobType.DocumentSave);
        var ipChange = SeedRun(bed, 6, status: ProcessingJobStatus.InProgress, stage: "Analyse", createdOn: now, jobType: ProcessingJobType.IpFactsChanged);
        using var client = _fixture.CreateAdminClient();

        var filtered = await GetAsync(client, $"{Base}/runs?status=inprogress&stage=analyse");
        var all = await GetAsync(client, $"{Base}/runs");

        filtered.Status.Should().Be(HttpStatusCode.OK);
        RunIds(filtered.Body).Should().Equal(newer, older);
        RunIds(all.Body).Should().Equal(done, otherStage, newer, older);
        RunIds(all.Body).Should().NotContain(office, "an Office job is never an intake run (FR-06b)").And.NotContain(ipChange, "nor is an IP change request");
        filtered.Body!["runs"]![0]!["status"]!.GetValue<string>().Should().Be("InProgress");
        filtered.Body["runs"]![0]!["currentStage"]!.GetValue<string>().Should().Be("Analyse");
    }

    [Fact]
    public async Task ListRuns_WithATop_PagesNewestFirst_AndSaysWhetherThereIsMore()
    {
        var bed = _fixture.Arrange();
        var now = DateTime.UtcNow;
        var oldest = SeedRun(bed, 1, ProcessingJobStatus.Pending, "Receive", now.AddHours(-3));
        var middle = SeedRun(bed, 2, ProcessingJobStatus.Pending, "Receive", now.AddHours(-2));
        var newest = SeedRun(bed, 3, ProcessingJobStatus.Pending, "Receive", now.AddHours(-1));
        using var client = _fixture.CreateAdminClient();

        var first = await GetAsync(client, $"{Base}/runs?top=2&page=1");
        var second = await GetAsync(client, $"{Base}/runs?top=2&page=2");

        RunIds(first.Body).Should().Equal(newest, middle);
        first.Body!["hasMore"]!.GetValue<bool>().Should().BeTrue();
        RunIds(second.Body).Should().Equal(oldest);
        second.Body!["hasMore"]!.GetValue<bool>().Should().BeFalse();
    }

    /// <summary>Tasks 041 and 044: a request a person started from an email or from Copilot, left without its run, is shown beside the runs.</summary>
    [Fact]
    public async Task ListRuns_ShowsTheAcceptedRequestsThatHaveNoRun_AndNoOthers()
    {
        var bed = _fixture.Arrange();
        var email = Guid.Parse("04100000-0000-4000-8000-0000000000e9");
        void SeedRequest(int number, int channel, int stage = IntakeRequestStages.Submitted, int state = 0, bool ofAnEmail = true, bool hasRun = false)
        {
            var row = new Entity(IntakeRunStore.RequestEntity, Guid.Parse($"04100000-0000-4000-8000-{number:D12}"))
            {
                [IntakeRunStore.RequestChannel] = new OptionSetValue(channel),
                [IntakeRunStore.RequestIntakeStage] = new OptionSetValue(stage),
                ["statecode"] = new OptionSetValue(state),
                ["sprk_name"] = SecretOne,
                ["createdon"] = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc).AddMinutes(-number),
            };
            if (ofAnEmail)
                row["sprk_regardingcommunication"] = new EntityReference("sprk_communication", email);
            if (hasRun)
                row[IntakeRunStore.RequestCurrentRun] = new EntityReference(IntakeRunStore.RunEntity, Guid.NewGuid());
            bed.Dataverse.Seed(row);
        }

        SeedRequest(1, IntakeChannels.Console);
        SeedRequest(2, IntakeChannels.Console, hasRun: true);
        SeedRequest(3, IntakeChannels.Email);
        SeedRequest(4, IntakeChannels.Console, stage: IntakeRequestStages.Closed);
        SeedRequest(5, IntakeChannels.Console, state: 1);
        SeedRequest(6, IntakeChannels.Console, ofAnEmail: false);
        SeedRequest(7, IntakeChannels.Console);
        SeedRequest(8, IntakeChannels.Copilot, ofAnEmail: false);
        SeedRequest(9, IntakeChannels.Copilot, ofAnEmail: false, hasRun: true);
        SeedRequest(10, IntakeChannels.Copilot, state: 1, ofAnEmail: false);
        SeedRequest(11, IntakeChannels.Copilot, stage: IntakeRequestStages.Closed, ofAnEmail: false);
        SeedRequest(0, IntakeChannels.Copilot, ofAnEmail: false);
        using var client = _fixture.CreateAdminClient();

        var (status, body, text) = await GetAsync(client, $"{Base}/runs?stage=analyse");

        status.Should().Be(HttpStatusCode.OK);
        var waiting = body!["requestsWithoutRun"]!.AsArray();
        waiting.Select(r => r!["requestId"]!.GetValue<Guid>().ToString("D")[^2..]).Should().Equal(["08", "07", "01", "00"], "the oldest first, over both");
        waiting[1]!["communicationId"]!.GetValue<Guid>().Should().Be(email);
        waiting[0]!["communicationId"].Should().BeNull("a request from Copilot names no email");
        waiting[0]!["createdOn"].Should().NotBeNull();
        text.Should().NotContain(SecretOne);
    }

    [Fact]
    public async Task ListRuns_WhenTheRequestsCannotBeRead_StillListsTheRuns_AndSaysSoWithNull()
    {
        var bed = _fixture.Arrange();
        var run = SeedRun(bed, 1, ProcessingJobStatus.InProgress, "Analyse", DateTime.UtcNow);
        bed.Dataverse.Mock.Setup(d => d.RetrieveMultipleAsync(
                It.Is<Microsoft.Xrm.Sdk.Query.QueryExpression>(q => q.EntityName == IntakeRunStore.RequestEntity), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("down"));
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await GetAsync(client, $"{Base}/runs");

        status.Should().Be(HttpStatusCode.OK);
        RunIds(body).Should().Equal(run);
        body!["requestsWithoutRun"].Should().BeNull();
    }

    [Theory]
    [InlineData("status=bogus")]
    [InlineData("status=9")]
    [InlineData("stage=bogus")]
    [InlineData("stage=3")]
    [InlineData("top=0")]
    [InlineData("top=many")]
    [InlineData("page=0")]
    [InlineData("status=completed,failed")] // a flag combination is not a status (it parsed as Failed)
    [InlineData("status=1,2")]
    [InlineData("status=completed,")]
    [InlineData("stage=receive,store")] // nor a stage (it parsed as Classify)
    [InlineData("stage=analyse,")]
    public async Task ListRuns_WithAValueThatIsNotValid_Is400WithAStableErrorCode(string query)
    {
        _fixture.Arrange();
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await GetAsync(client, $"{Base}/runs?{query}");

        status.Should().Be(HttpStatusCode.BadRequest);
        body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.InvalidRequestCode);
        body["correlationId"].Should().NotBeNull();
    }

    // ── Runs: one run ───────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetRun_OfAHeldRun_ShowsItsStagesAndAdminAttention_AndNoDocumentText()
    {
        var (bed, runId, _) = await HeldRunAsync();
        using var client = _fixture.CreateAdminClient();

        var (status, body, text) = await GetAsync(client, $"{Base}/runs/{runId}");

        status.Should().Be(HttpStatusCode.OK);
        var run = body!["run"]!;
        run["status"]!.GetValue<string>().Should().Be("InProgress");
        run["adminAttention"]!["code"]!.GetValue<string>().Should().Be(IntakeRunCodes.HarnessDisabled);
        run["adminAttention"]!["message"]!.GetValue<string>().Should().NotBeNullOrWhiteSpace();
        body["held"]!["code"]!.GetValue<string>().Should().Be(IntakeRunCodes.HarnessDisabled);
        var stages = body["stages"]!.AsArray().ToDictionary(s => s!["name"]!.GetValue<string>(), s => s!["completed"]!.GetValue<bool>());
        stages.Keys.Should().Equal("Receive", "Store", "Classify", "Route", "Analyse", "Build", "Persist", "Approve", "Return", "Record");
        stages["Classify"].Should().BeTrue("the AI stage ran before the hold");
        stages["Build"].Should().BeFalse();
        text.Should().NotContain(IntakeRunTestBed.SecretDocumentText).And.NotContain(IntakeRunTestBed.SecretReasoning);
        bed.ClassifyCalls.Should().Be(1);
    }

    [Fact]
    public async Task GetRun_ShowsTheStatusEmailsThatWereNotSent_AsKeysAndCodesOnly()
    {
        // Task 020 (FR-12) review F4: a failed requester status email is a run-state entry; the admin read lists it.
        var (bed, runId, _) = await HeldRunAsync();
        var row = bed.Dataverse.Get(IntakeRunStore.RunEntity, runId);
        var state = IntakeRunState.Parse(row.GetAttributeValue<string>(IntakeRunStore.RunState));
        state.StatusEmailFailures = new Dictionary<string, string>
        {
            [IntakeRunStore.StatusEmailFailureKey(IntakeRequestStages.NeedsTriage)] = "intake.status_email_send_failed",
        };
        row[IntakeRunStore.RunState] = state.Serialize();
        bed.Dataverse.Seed(row);
        using var client = _fixture.CreateAdminClient();

        var (status, body, text) = await GetAsync(client, $"{Base}/runs/{runId}");

        status.Should().Be(HttpStatusCode.OK);
        var failures = body!["statusEmailFailures"]!.AsArray();
        failures.Should().HaveCount(1);
        failures[0]!["key"]!.GetValue<string>().Should().Be($"status-email-failed:{IntakeRequestStages.NeedsTriage}");
        failures[0]!["code"]!.GetValue<string>().Should().Be("intake.status_email_send_failed");
        text.Should().NotContain("@", "no address");
    }

    /// <summary>Task 405an: a mark "deleted by a person" of the rules engine, as the application writes it.</summary>
    private static Entity DeletionMark() => Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder.DeletionMarkRequest(
        new Sprk.Bff.Api.Services.Rules.Evaluation.ActionDeletionMark(Guid.NewGuid(), Guid.NewGuid(), 1, [], Guid.NewGuid(), NodaTime.Instant.FromUtc(2026, 12, 26, 9, 0)),
        ofPeriod: false, Guid.NewGuid()).Target;

    [Fact(DisplayName = "405an (uac-r2 2026-12-26): the run list, the single run and its re-drive never show or take a mark of the rules engine")]
    public async Task ADeletionMark_IsNeitherListedNorOpened()
    {
        var bed = _fixture.Arrange();
        var run = SeedRun(bed, 8, ProcessingJobStatus.Completed, "Record", DateTime.UtcNow);
        var mark = DeletionMark();
        mark[IntakeRunStore.RunCreatedOn] = DateTime.UtcNow;
        bed.Dataverse.Seed(mark);
        using var client = _fixture.CreateAdminClient();

        var list = await GetAsync(client, $"{Base}/runs");
        var opened = await GetAsync(client, $"{Base}/runs/{mark.Id}");

        RunIds(list.Body).Should().Equal(run);
        opened.Status.Should().Be(HttpStatusCode.NotFound);
        opened.Body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.RunNotFoundCode);

        var redriven = await PostAsync(client, $"{Base}/runs/{mark.Id}/redrive", new { });
        redriven.Status.Should().Be(HttpStatusCode.NotFound);
        bed.Dataverse.Writes.Should().BeEmpty();
        Bus.Sent.Should().BeEmpty();
    }

    [Theory]
    [InlineData(ProcessingJobType.DocumentSave)]
    [InlineData(ProcessingJobType.IpFactsChanged)]
    public async Task GetRun_ForAnotherJobTypeOrAnUnknownId_Is404WithTheSameErrorCode(ProcessingJobType jobType)
    {
        var bed = _fixture.Arrange();
        var office = SeedRun(bed, 7, ProcessingJobStatus.InProgress, "Analyse", DateTime.UtcNow, jobType);
        using var client = _fixture.CreateAdminClient();

        var officeAnswer = await GetAsync(client, $"{Base}/runs/{office}");
        var unknownAnswer = await GetAsync(client, $"{Base}/runs/{Guid.NewGuid()}");

        officeAnswer.Status.Should().Be(HttpStatusCode.NotFound);
        unknownAnswer.Status.Should().Be(HttpStatusCode.NotFound);
        officeAnswer.Body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.RunNotFoundCode);
        unknownAnswer.Body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.RunNotFoundCode);
    }

    // ── Runs: re-drive a held run with nothing in a DLQ (#3353) ─────────────────────────────────────────────

    [Fact]
    public async Task RedriveRun_OfAHeldRun_Is202_MarksTheRunBeforeSendingOneJob_LeavesTheDlqAlone_AndTheRunResumes()
    {
        var (bed, runId, message) = await HeldRunAsync();
        bed.Options.CurrentValue = new IntakePipelineOptions(); // the operator re-enabled the harness
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await PostAsync(client, $"{Base}/runs/{runId}/redrive", new { });

        status.Should().Be(HttpStatusCode.Accepted);
        body!["runId"]!.GetValue<Guid>().Should().Be(runId);
        body["redriveCount"]!.GetValue<int>().Should().Be(1);
        body["heldCode"]!.GetValue<string>().Should().Be(IntakeRunCodes.HarnessDisabled);
        body["heldStage"]!.GetValue<string>().Should().Be("Analyse");
        var row = bed.Dataverse.Get(IntakeRunStore.RunEntity, runId);
        row.GetAttributeValue<int>(IntakeRunStore.RunRedriveCount).Should().Be(1);
        row.GetAttributeValue<DateTime?>(IntakeRunStore.RunLastRedrive).Should().NotBeNull();
        var sent = Bus.Sent.Should().ContainSingle().Which;
        sent.Queue.Should().Be(IntakeAdminHostFixture.JobsQueue);
        sent.MarkerWrittenBeforeSend.Should().BeTrue("the re-drive marker is written before the job is sent");
        sent.Message.Subject.Should().Be(IntakeRunJobHandler.JobTypeName);
        Bus.ReceiverQueues.Should().BeEmpty("no DLQ is read: the run re-drive needs no dead-lettered message");
        Bus.Completed.Should().BeEmpty();
        Bus.DeadLettersOf(IntakeAdminHostFixture.JobsQueue).Should().Contain(m => m.SequenceNumber == message.SequenceNumber);

        // The job is delivered to the real orchestrator: the run resumes from its stored state.
        var job = JsonSerializer.Deserialize<JobContract>(sent.Message.Body.ToString(), FakeDlqServiceBus.Json)!;
        job.SubjectId.Should().Be(runId.ToString("D"));
        job.CorrelationId.Should().Be(IntakeRunTestBed.CorrelationId);
        job.DeliveryCount = 1;
        var outcome = await bed.CreateHandler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
        bed.ClassifyCalls.Should().Be(1, "a stored classification is never paid for again after a re-drive");
    }

    [Fact]
    public async Task RedriveRun_OfARunThatIsNotHeld_Is409NotHeld_AndMarksAndSendsNothing()
    {
        var bed = _fixture.Arrange();
        var runId = SeedRun(bed, 31, ProcessingJobStatus.InProgress, "Analyse", DateTime.UtcNow);
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await PostAsync(client, $"{Base}/runs/{runId}/redrive", new { });

        status.Should().Be(HttpStatusCode.Conflict);
        body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.RunNotHeldCode);
        body["correlationId"].Should().NotBeNull();
        bed.Dataverse.Writes.Should().BeEmpty();
        Bus.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task RedriveRun_OfAReplyBehindAnOpenReview_Is409UntilThatReviewEnds_ThenItIsCurrentAndSent()
    {
        var bed = _fixture.Arrange();
        var review = await bed.CreateRunAsync("review");
        (await bed.Store.MakeCurrentRunAsync(IntakeRunTestBed.RequestId, review, CancellationToken.None)).Should().BeTrue();
        var reply = await bed.CreateRunAsync("reply");
        var owner = IntakeRunStore.ClaimOwner(Guid.NewGuid());
        await bed.Store.TryClaimAsync(bed.Run(reply), owner, CancellationToken.None);
        await bed.Store.WriteRunAsync(reply, owner,
            s => s.Held = new IntakeRunHold(IntakeRunStage.Receive.ToString(), IntakeRunCodes.ReplyWaitsForOpenReview, bed.Time.GetUtcNow()),
            null, release: true, CancellationToken.None);
        var writes = bed.Dataverse.Writes.Count;
        Guid Current() => bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId)
            .GetAttributeValue<EntityReference>(IntakeRunStore.RequestCurrentRun).Id;
        using var client = _fixture.CreateAdminClient();

        var early = await PostAsync(client, $"{Base}/runs/{reply}/redrive", new { });

        early.Status.Should().Be(HttpStatusCode.Conflict);
        early.Body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.RunReviewOpenCode);
        bed.Dataverse.Writes.Count.Should().Be(writes);
        Bus.Sent.Should().BeEmpty();
        Current().Should().Be(review);

        var ended = bed.Dataverse.Get(IntakeRunStore.RunEntity, review);
        ended[IntakeRunStore.RunStatus] = new OptionSetValue((int)ProcessingJobStatus.Completed);
        bed.Dataverse.Seed(ended);
        var late = await PostAsync(client, $"{Base}/runs/{reply}/redrive", new { });

        late.Status.Should().Be(HttpStatusCode.Accepted);
        Current().Should().Be(reply, "only the current run can be approved");
        Bus.Sent.Should().ContainSingle();
    }

    private static async Task HoldAsync(IntakeRunTestBed bed, Guid run, string code)
    {
        var owner = IntakeRunStore.ClaimOwner(Guid.NewGuid());
        await bed.Store.TryClaimAsync(bed.Run(run), owner, CancellationToken.None);
        await bed.Store.WriteRunAsync(run, owner,
            s => s.Held = new IntakeRunHold(IntakeRunStage.Receive.ToString(), code, bed.Time.GetUtcNow()), null, release: true, CancellationToken.None);
    }

    [Fact]
    public async Task RedriveRun_OfARunWhoseSendFailed_BehindAnOpenReview_Is409_AndSendsNothing()
    {
        var bed = _fixture.Arrange();
        var review = await bed.CreateRunAsync("review");
        await bed.Store.MakeCurrentRunAsync(IntakeRunTestBed.RequestId, review, CancellationToken.None);
        var unsent = await bed.CreateRunAsync("unsent");
        await HoldAsync(bed, unsent, IntakeRunCodes.EnqueueFailed);
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await PostAsync(client, $"{Base}/runs/{unsent}/redrive", new { });

        status.Should().Be(HttpStatusCode.Conflict);
        body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.RunReviewOpenCode);
        Bus.Sent.Should().BeEmpty();
    }

    [Theory]
    [InlineData(IntakeRequestStages.Closed, 0)]
    [InlineData(IntakeRequestStages.Returned, 0)]
    [InlineData(IntakeRequestStages.Submitted, 1)]
    public async Task RedriveRun_OfAnUnsentRunOnARequestThatHasEnded_Is409_AndDoesNotReopenIt(int stage, int state)
    {
        var bed = _fixture.Arrange();
        var reply = await bed.CreateRunAsync("reply");
        await HoldAsync(bed, reply, IntakeRunCodes.ReplyWaitsForOpenReview);
        var request = bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
        request[IntakeRunStore.RequestIntakeStage] = new OptionSetValue(stage);
        request["statecode"] = new OptionSetValue(state);
        bed.Dataverse.Seed(request);
        var writes = bed.Dataverse.Writes.Count;
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await PostAsync(client, $"{Base}/runs/{reply}/redrive", new { });

        status.Should().Be(HttpStatusCode.Conflict);
        body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.RequestEndedCode);
        bed.Dataverse.Writes.Count.Should().Be(writes);
        Bus.Sent.Should().BeEmpty();
    }

    [Theory]
    [InlineData(IntakeRunCodes.ReplyWaitsForOpenReview)]
    [InlineData(IntakeRunCodes.EnqueueFailed)]
    [InlineData(IntakeRunCodes.EmailNotTaken)]
    public async Task RedriveRun_OfAnEmailsRun_AsksTheDoorAgain_AndIs409WhenTheEmailMayNotBeUsed(string code)
    {
        var bed = _fixture.Arrange();
        var email = Guid.Parse("04000000-0000-4000-8000-0000000000c9");
        // Its filing was never written, so the door cannot tell whether it may be used.
        bed.Dataverse.Seed(new Entity("sprk_communication", email) { ["sprk_direction"] = new OptionSetValue(100000000) });
        var run = await bed.Store.CreateRunAsync(IntakeRunTestBed.RequestId, IntakeMailboxStep.PassFor(email).PassKey,
            [IntakeRunTestBed.DocumentId], email.ToString("D"), initiatedBy: null, CancellationToken.None);
        await HoldAsync(bed, run, code);
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await PostAsync(client, $"{Base}/runs/{run}/redrive", new { });

        status.Should().Be(HttpStatusCode.Conflict);
        body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.RunEmailRefusedCode);
        Bus.Sent.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RedriveRun_OfAnEmailsRun_Is409_WhileItsRequestHasARegardingTypeWithoutARecord(bool hasTypeOnly)
    {
        // The door over the in-memory rows: the host's own one reads the tables' columns from Dataverse.
        var world = new Sprk.Bff.Api.Tests.Services.Communication.SubmitAsRequestWorld();
        var bed = _fixture.Arrange(world.Intake.Bed, Sprk.Bff.Api.Tests.Services.Communication.IntakeMailboxStepFiledLevelTests.Door(world));
        var email = Guid.Parse("04000000-0000-4000-8000-0000000000ca");
        var requestRef = new EntityReference(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
        bed.Dataverse.Seed(new Entity("sprk_communication", email)
        {
            ["sprk_direction"] = new OptionSetValue(100000000),
            ["sprk_associationprovenance"] = Sprk.Bff.Api.Tests.Services.Communication.IntakeMailboxStepTests.Trail(),
            ["sprk_regardingservicerequest"] = requestRef,
        });
        if (hasTypeOnly)
        {
            var request = bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
            request["sprk_regardingrecordtype"] = new EntityReference("sprk_recordtype_ref", Guid.NewGuid());
            bed.Dataverse.Seed(request);
        }

        var run = await bed.Store.CreateRunAsync(IntakeRunTestBed.RequestId, IntakeMailboxStep.PassFor(email).PassKey,
            [IntakeRunTestBed.DocumentId], email.ToString("D"), initiatedBy: null, CancellationToken.None);
        await HoldAsync(bed, run, IntakeRunCodes.EmailNotTaken);
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await PostAsync(client, $"{Base}/runs/{run}/redrive", new { });

        if (hasTypeOnly)
        {
            status.Should().Be(HttpStatusCode.Conflict);
            body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.RunEmailRefusedCode);
            Bus.Sent.Should().BeEmpty();
        }
        else
        {
            status.Should().Be(HttpStatusCode.Accepted);
            Bus.Sent.Should().ContainSingle();
        }
    }

    [Theory]
    [InlineData(ProcessingJobStatus.Completed)]
    [InlineData(ProcessingJobStatus.Failed)]
    [InlineData(ProcessingJobStatus.Cancelled)]
    public async Task RedriveRun_OfATerminalRun_Is409Terminal_AndMarksAndSendsNothing(ProcessingJobStatus terminal)
    {
        var bed = _fixture.Arrange();
        var runId = SeedRun(bed, 32, terminal, "Record", DateTime.UtcNow);
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await PostAsync(client, $"{Base}/runs/{runId}/redrive", new { });

        status.Should().Be(HttpStatusCode.Conflict);
        body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.RunTerminalCode);
        bed.Dataverse.Writes.Should().BeEmpty();
        Bus.Sent.Should().BeEmpty();
    }

    [Theory]
    [InlineData(ProcessingJobType.DocumentSave)]
    [InlineData(ProcessingJobType.IpFactsChanged)]
    public async Task RedriveRun_ForAnotherJobTypeOrAnUnknownId_Is404_AndMarksAndSendsNothing(ProcessingJobType jobType)
    {
        var bed = _fixture.Arrange();
        var office = SeedRun(bed, 33, ProcessingJobStatus.InProgress, "Analyse", DateTime.UtcNow, jobType);
        using var client = _fixture.CreateAdminClient();

        var officeAnswer = await PostAsync(client, $"{Base}/runs/{office}/redrive", new { });
        var unknownAnswer = await PostAsync(client, $"{Base}/runs/{Guid.NewGuid()}/redrive", new { });

        officeAnswer.Status.Should().Be(HttpStatusCode.NotFound);
        unknownAnswer.Status.Should().Be(HttpStatusCode.NotFound);
        officeAnswer.Body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.RunNotFoundCode);
        bed.Dataverse.Writes.Should().BeEmpty();
        Bus.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task RedriveRun_WithoutDocuments_OfARunThatWaitsForIt_Is202_RecordsWhoAndWhen_AndTheRunEndsWithoutThem()
    {
        var bed = _fixture.Arrange();
        var runId = await bed.HeldAtReturnAsync(IntakeRunCodes.ReturnReleaseFailed, CoreAncestorResolver.ReturnReleaseHoldCodes.SubjectRestricted);
        using var client = _fixture.CreateAdminClient();
        var list = await GetAsync(client, $"{Base}/runs");
        var before = await GetAsync(client, $"{Base}/runs/{runId}");
        (bed.Door.HoldWith, bed.Door.HoldDetail) = (null, null);

        var answer = await PostAsync(client, $"{Base}/runs/{runId}/redrive?withoutDocuments=true", new { });

        list.Body!["runs"]!.AsArray().Single(r => r!["runId"]!.GetValue<Guid>() == runId)!["adminAttention"]!["message"]!.GetValue<string>()
            .Should().Contain("waits for an administrator's decision").And.Contain("Access Permission");
        before.Body!["held"]!["awaitsDecision"]!.GetValue<bool>().Should().BeTrue();
        before.Body["withoutDocuments"].Should().BeNull();
        answer.Status.Should().Be(HttpStatusCode.Accepted);
        var job = JsonSerializer.Deserialize<JobContract>(Bus.Sent.Should().ContainSingle().Which.Message.Body.ToString(), FakeDlqServiceBus.Json)!;
        job.DeliveryCount = 1;
        (await bed.CreateHandler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);
        bed.Door.WithoutDocuments.Should().Equal(false, true);
        var after = await GetAsync(client, $"{Base}/runs/{runId}");
        after.Body!["withoutDocuments"]!["decidedBy"]!.GetValue<string>().Should().Be("test-admin-jobs-user-id");
        after.Body["withoutDocuments"]!["decidedOn"]!.GetValue<DateTimeOffset>().Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5));
    }

    [Theory]
    [InlineData("true", HttpStatusCode.Conflict, IntakeRunsAdminEndpoints.RunNotAwaitingDecisionCode)]
    [InlineData("yes", HttpStatusCode.BadRequest, IntakeRunsAdminEndpoints.InvalidRequestCode)]
    [InlineData("", HttpStatusCode.BadRequest, IntakeRunsAdminEndpoints.InvalidRequestCode)]
    public async Task RedriveRun_WithoutDocuments_OfAnotherHold_OrWithAValueThatIsNotOne_IsRefused_AndMarksAndSendsNothing(
        string value, HttpStatusCode expected, string code)
    {
        var (bed, runId, _) = await HeldRunAsync();
        var writes = bed.Dataverse.Writes.Count;
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await PostAsync(client, $"{Base}/runs/{runId}/redrive?withoutDocuments={value}", new { });

        status.Should().Be(expected);
        body!["errorCode"]!.GetValue<string>().Should().Be(code);
        body["correlationId"].Should().NotBeNull();
        bed.Dataverse.Writes.Count.Should().Be(writes);
        Bus.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task RedriveRun_WithoutDocuments_ByACallerWithoutAnObjectId_Is401_AndMarksAndSendsNothing()
    {
        var bed = _fixture.Arrange();
        var runId = await bed.HeldAtReturnAsync(IntakeRunCodes.ReturnReleaseFailed, CoreAncestorResolver.ReturnReleaseHoldCodes.SubjectRestricted);
        var writes = bed.Dataverse.Writes.Count;
        using var client = _fixture.CreateAdminClient();
        client.DefaultRequestHeaders.Add(AdminJobsFakeAuthHandler.NoObjectIdHeader, "1");

        var (status, body, _) = await PostAsync(client, $"{Base}/runs/{runId}/redrive?withoutDocuments=true", new { });

        status.Should().Be(HttpStatusCode.Unauthorized);
        body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.CallerUnknownCode);
        bed.Dataverse.Writes.Count.Should().Be(writes);
        bed.Run(runId).State.WithoutDocuments.Should().BeNull();
        Bus.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task RedriveRun_WithoutDocuments_OfAReplyThatWaitsForAnOpenReview_IsRefused_BeforeItTakesTheRequest()
    {
        var bed = _fixture.Arrange();
        var reply = await bed.CreateRunAsync("reply");
        await HoldAsync(bed, reply, IntakeRunCodes.ReplyWaitsForOpenReview);
        var writes = bed.Dataverse.Writes.Count;
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await PostAsync(client, $"{Base}/runs/{reply}/redrive?withoutDocuments=true", new { });

        status.Should().Be(HttpStatusCode.Conflict);
        body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.RunNotAwaitingDecisionCode);
        bed.Dataverse.Writes.Count.Should().Be(writes);
        Bus.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task RedriveRun_AfterAnotherAdministratorDecided_Is409NotHeld_AndSendsNothing()
    {
        var bed = _fixture.Arrange();
        var runId = await bed.HeldAtReturnAsync(IntakeRunCodes.ReturnReleaseFailed, CoreAncestorResolver.ReturnReleaseHoldCodes.SubjectRestricted);
        bed.Time.SetUtcNow(DateTimeOffset.UtcNow); // the host's clock
        await bed.Store.RecordRedriveAsync(runId, CancellationToken.None, requireHeld: true, "another-admin", withoutDocuments: true);
        using var client = _fixture.CreateAdminClient();

        foreach (var query in new[] { "", "?withoutDocuments=true" })
        {
            var (status, body, _) = await PostAsync(client, $"{Base}/runs/{runId}/redrive{query}", new { });
            status.Should().Be(HttpStatusCode.Conflict);
            body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.RunNotHeldCode);
        }

        Bus.Sent.Should().BeEmpty();
        bed.Run(runId).State.WithoutDocuments!.By.Should().Be("another-admin");
    }

    [Fact]
    public async Task RedriveRun_WhenTheJobCannotBeSent_Is503_WithTheMarkerKept_AndNothingSent()
    {
        var (bed, runId, _) = await HeldRunAsync();
        Bus.SendFault = _ => new ServiceBusException("the send was refused", ServiceBusFailureReason.ServiceBusy);
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await PostAsync(client, $"{Base}/runs/{runId}/redrive", new { });

        status.Should().Be(HttpStatusCode.ServiceUnavailable);
        body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.RunRedriveUnavailableCode);
        body["redriveCount"]!.GetValue<int>().Should().Be(1);
        bed.Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<int>(IntakeRunStore.RunRedriveCount).Should().Be(1, "the marker shows the re-drive was tried");
        bed.Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<string>(IntakeRunStore.RunErrorCode)
            .Should().Be(IntakeRunCodes.HarnessDisabled, "the run is still held: nothing resumed it");
        Bus.Sent.Should().BeEmpty();
    }

    // ── DLQ: the list ───────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ListDlq_ShowsOnlyIntakeMessages_WithIdsReasonAndDeliveryCount_AndNeverABodyPropertiesOrErrorText()
    {
        var bed = _fixture.Arrange();
        var runId = SeedRun(bed, 11, ProcessingJobStatus.InProgress, "Analyse", DateTime.UtcNow);
        var intake = IntakeRunJobHandler.CreateJob(IntakeRunTestBed.RequestId, runId, IntakeRunTestBed.CorrelationId);
        var intakeMessage = Bus.AddDeadLetter(IntakeAdminHostFixture.JobsQueue, intake, "Poisoned", deliveryCount: 5, secret: SecretOne);
        Bus.AddDeadLetter(IntakeAdminHostFixture.JobsQueue, new JobContract { JobType = "SendCommunication", SubjectId = "x" }, secret: SecretTwo);
        Bus.AddDeadLetter(IntakeAdminHostFixture.CompletionQueue, new JobContract { JobType = "SendCommunication", SubjectId = "y" }, "WrongQueue");
        Bus.AddRaw(IntakeAdminHostFixture.RequestQueue, $"not a job contract {SecretThree}", "InvalidFormat");
        using var client = _fixture.CreateAdminClient();

        var (status, body, text) = await GetAsync(client, $"{Base}/dlq");

        status.Should().Be(HttpStatusCode.OK);
        text.Should().NotContain(SecretOne).And.NotContain(SecretTwo).And.NotContain(SecretThree)
            .And.NotContainEquivalentOf("rawBody").And.NotContainEquivalentOf("properties").And.NotContainEquivalentOf("errorDescription");
        var queues = body!["queues"]!.AsArray().ToDictionary(q => q!["queue"]!.GetValue<string>(), q => q!["messages"]!.AsArray());
        queues.Keys.Should().BeEquivalentTo("jobs", "engine-requests", "engine-completions");

        queues["jobs"].Should().ContainSingle("another job's message on the jobs queue is not intake's");
        var listed = queues["jobs"][0]!;
        listed["sequenceNumber"]!.GetValue<long>().Should().Be(intakeMessage.SequenceNumber);
        listed["runId"]!.GetValue<Guid>().Should().Be(runId);
        listed["jobId"]!.GetValue<Guid>().Should().Be(intake.JobId);
        listed["jobType"]!.GetValue<string>().Should().Be(IntakeRunJobHandler.JobTypeName);
        listed["reason"]!.GetValue<string>().Should().Be("Poisoned");
        listed["deliveryCount"]!.GetValue<int>().Should().Be(5);
        listed["redrivable"]!.GetValue<bool>().Should().BeTrue();

        queues["engine-completions"].Should().ContainSingle();
        queues["engine-completions"][0]!["redrivable"]!.GetValue<bool>().Should().BeFalse("a WrongQueue message is listed, never re-driven");
        queues["engine-completions"][0]!["jobType"]!.GetValue<string>().Should().Be("other");
        queues["engine-requests"].Should().ContainSingle("an unreadable message on an engine queue is listed by its reason alone");
        queues["engine-requests"][0]!["redrivable"]!.GetValue<bool>().Should().BeFalse();
    }

    [Fact]
    public async Task ListDlq_ForANamedQueue_ReadsThatQueueOnly()
    {
        _fixture.Arrange();
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await GetAsync(client, $"{Base}/dlq?queue=engine-completions");

        status.Should().Be(HttpStatusCode.OK);
        body!["queues"]!.AsArray().Select(q => q!["queue"]!.GetValue<string>()).Should().Equal("engine-completions");
        Bus.ReceiverQueues.Should().OnlyContain(q => q == IntakeAdminHostFixture.CompletionQueue);
    }

    [Fact]
    public async Task ListDlq_WhenAQueueCannotBeRead_Is503ForThatQueue_AndAnUnavailableSectionInTheFullList()
    {
        _fixture.Arrange();
        Bus.ReceiverFault = queue => queue == IntakeAdminHostFixture.RequestQueue
            ? new ServiceBusException("the entity is not reachable", ServiceBusFailureReason.ServiceCommunicationProblem)
            : null;
        using var client = _fixture.CreateAdminClient();

        var named = await GetAsync(client, $"{Base}/dlq?queue=engine-requests");
        var full = await GetAsync(client, $"{Base}/dlq");

        named.Status.Should().Be(HttpStatusCode.ServiceUnavailable);
        named.Body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.DlqUnavailableCode);
        full.Status.Should().Be(HttpStatusCode.OK);
        var sections = full.Body!["queues"]!.AsArray().ToDictionary(q => q!["queue"]!.GetValue<string>());
        sections["engine-requests"]!["available"]!.GetValue<bool>().Should().BeFalse();
        sections["engine-requests"]!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.DlqUnavailableCode);
        sections["jobs"]!["available"]!.GetValue<bool>().Should().BeTrue();
    }

    [Fact]
    public async Task ListDlq_ForAnUnknownQueueName_Is400_AndNoReceiverIsOpened()
    {
        _fixture.Arrange();
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await GetAsync(client, $"{Base}/dlq?queue=sdap-communication");

        status.Should().Be(HttpStatusCode.BadRequest);
        body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.InvalidRequestCode);
        Bus.ReceiverQueues.Should().BeEmpty();
    }

    // ── Re-drive ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Redrive_OfAHeldRun_MarksTheRunBeforeSending_AndTheRunResumesWithoutRepeatingTheAiStage()
    {
        var (bed, runId, message) = await HeldRunAsync();
        bed.Options.CurrentValue = new IntakePipelineOptions(); // the operator re-enabled the harness
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await PostAsync(client, $"{Base}/dlq/redrive", new { sequenceNumbers = new[] { message.SequenceNumber } });

        status.Should().Be(HttpStatusCode.OK);
        body!["redriven"]!.GetValue<int>().Should().Be(1);
        var item = body["items"]![0]!;
        item["outcome"]!.GetValue<string>().Should().Be("redriven");
        item["runId"]!.GetValue<Guid>().Should().Be(runId);
        item["redriveCount"]!.GetValue<int>().Should().Be(1);

        var row = bed.Dataverse.Get(IntakeRunStore.RunEntity, runId);
        row.GetAttributeValue<int>(IntakeRunStore.RunRedriveCount).Should().Be(1);
        row.GetAttributeValue<DateTime?>(IntakeRunStore.RunLastRedrive).Should().NotBeNull();
        Bus.Sent.Should().ContainSingle();
        var sent = Bus.Sent[0];
        sent.Queue.Should().Be(IntakeAdminHostFixture.JobsQueue);
        sent.MarkerWrittenBeforeSend.Should().BeTrue("the re-drive marker is written before the message is re-driven");
        sent.Message.Subject.Should().Be(IntakeRunJobHandler.JobTypeName);
        Bus.Completed.Should().Equal((IntakeAdminHostFixture.JobsQueue, message.SequenceNumber));

        // The re-driven message is delivered to the real orchestrator: the run resumes from its stored state.
        var redriven = JsonSerializer.Deserialize<JobContract>(sent.Message.Body.ToString(), FakeDlqServiceBus.Json)!;
        redriven.SubjectId.Should().Be(runId.ToString("D"));
        redriven.DeliveryCount = 1;
        var outcome = await bed.CreateHandler().ProcessAsync(redriven, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
        bed.ClassifyCalls.Should().Be(1, "a stored classification is never paid for again after a re-drive (FR-15b)");
        bed.TextReads.Should().Be(1);
    }

    [Theory]
    [InlineData(ProcessingJobStatus.Completed)]
    [InlineData(ProcessingJobStatus.Failed)]
    [InlineData(ProcessingJobStatus.Cancelled)]
    public async Task Redrive_OfATerminalRun_Is409Terminal_AndSendsAndMarksNothing(ProcessingJobStatus terminal)
    {
        var bed = _fixture.Arrange();
        var runId = SeedRun(bed, 21, terminal, "Record", DateTime.UtcNow);
        var message = Bus.AddDeadLetter(
            IntakeAdminHostFixture.JobsQueue, IntakeRunJobHandler.CreateJob(IntakeRunTestBed.RequestId, runId, IntakeRunTestBed.CorrelationId), "Poisoned");
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await PostAsync(client, $"{Base}/dlq/redrive", new { sequenceNumbers = new[] { message.SequenceNumber } });

        status.Should().Be(HttpStatusCode.Conflict);
        body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.RunTerminalCode);
        body["items"]![0]!["outcome"]!.GetValue<string>().Should().Be("refused");
        body["items"]![0]!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.RunTerminalCode);
        Bus.Sent.Should().BeEmpty("nothing is re-driven for a finished run");
        Bus.Completed.Should().BeEmpty("the message stays dead-lettered");
        bed.Dataverse.Writes.Should().NotContain(w => w.Fields.ContainsKey(IntakeRunStore.RunRedriveCount), "a finished run is not marked");
    }

    [Fact]
    public async Task Redrive_OfSeveralTerminalRuns_Is409Terminal_WithEveryItemRefused()
    {
        var bed = _fixture.Arrange();
        var first = Bus.AddDeadLetter(IntakeAdminHostFixture.JobsQueue, JobFor(SeedRun(bed, 22, ProcessingJobStatus.Completed, "Record", DateTime.UtcNow)), "Poisoned");
        var second = Bus.AddDeadLetter(IntakeAdminHostFixture.JobsQueue, JobFor(SeedRun(bed, 23, ProcessingJobStatus.Failed, "Analyse", DateTime.UtcNow)), "Poisoned");
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await PostAsync(client, $"{Base}/dlq/redrive", new { sequenceNumbers = new[] { first.SequenceNumber, second.SequenceNumber } });

        status.Should().Be(HttpStatusCode.Conflict, "every message was refused because its run is finished");
        body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.RunTerminalCode);
        body["items"]!.AsArray().Select(i => i!["errorCode"]!.GetValue<string>()).Should().OnlyContain(c => c == IntakeRunsAdminEndpoints.RunTerminalCode).And.HaveCount(2);
    }

    [Fact]
    public async Task Redrive_OfATerminalRunAndAMessageThatFailedToSend_Is200WithPerMessageOutcomes_Not409()
    {
        var bed = _fixture.Arrange();
        var live = SeedRun(bed, 24, ProcessingJobStatus.InProgress, "Analyse", DateTime.UtcNow);
        var finished = SeedRun(bed, 25, ProcessingJobStatus.Completed, "Record", DateTime.UtcNow);
        var failing = Bus.AddDeadLetter(IntakeAdminHostFixture.JobsQueue, JobFor(live), "Poisoned");
        var terminal = Bus.AddDeadLetter(IntakeAdminHostFixture.JobsQueue, JobFor(finished), "Poisoned");
        Bus.SendFault = _ => new ServiceBusException("the send was refused", ServiceBusFailureReason.ServiceBusy);
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await PostAsync(client, $"{Base}/dlq/redrive", new { sequenceNumbers = new[] { failing.SequenceNumber, terminal.SequenceNumber } });

        status.Should().Be(HttpStatusCode.OK, "a message was tried and failed: the operator needs the per-message answer, not a refusal of the whole request");
        body!["redriven"]!.GetValue<int>().Should().Be(0);
        body["refused"]!.GetValue<int>().Should().Be(1);
        body["failed"]!.GetValue<int>().Should().Be(1);
        var outcomes = body["items"]!.AsArray().ToDictionary(i => i!["sequenceNumber"]!.GetValue<long>(), i => (i!["outcome"]!.GetValue<string>(), i["errorCode"]!.GetValue<string>()));
        outcomes[failing.SequenceNumber].Should().Be(("failed", IntakeRunsAdminEndpoints.DlqRedriveFailedCode));
        outcomes[terminal.SequenceNumber].Should().Be(("refused", IntakeRunsAdminEndpoints.RunTerminalCode));
        Bus.Completed.Should().BeEmpty("the failed message stays dead-lettered");
    }

    [Fact]
    public async Task Redrive_OfATerminalRunAndAMissingMessage_Is200WithPerMessageOutcomes_Not409()
    {
        var bed = _fixture.Arrange();
        var finished = SeedRun(bed, 26, ProcessingJobStatus.Cancelled, "Analyse", DateTime.UtcNow);
        var terminal = Bus.AddDeadLetter(IntakeAdminHostFixture.JobsQueue, JobFor(finished), "Poisoned");
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await PostAsync(client, $"{Base}/dlq/redrive", new { sequenceNumbers = new[] { terminal.SequenceNumber, 999_998L } });

        status.Should().Be(HttpStatusCode.OK, "not every message was refused as terminal");
        body!["refused"]!.GetValue<int>().Should().Be(2);
        body["items"]!.AsArray().Select(i => i!["errorCode"]!.GetValue<string>())
            .Should().BeEquivalentTo(IntakeRunsAdminEndpoints.RunTerminalCode, IntakeRunsAdminEndpoints.DlqMessageNotFoundCode);
    }

    // A re-drive by sequence number on a real broker: a dead-lettered message is not deferred, so the broker's MessageNotFound on the
    // deferred receive must not end the attempt, and the scan must reach a message deeper than its first batch (task 023 review).

    [Fact]
    public async Task Redrive_OfAMessageDeeperThanTheFirstScanBatch_IsFoundAndReDriven_AndTheOthersStayInTheDlq()
    {
        var bed = _fixture.Arrange();
        var runId = SeedRun(bed, 61, ProcessingJobStatus.InProgress, "Analyse", DateTime.UtcNow);
        for (var i = 0; i < 59; i++)
        {
            Bus.AddDeadLetter(IntakeAdminHostFixture.JobsQueue, new JobContract { JobType = "SendCommunication", SubjectId = i.ToString() }, "Poisoned");
        }

        var target = Bus.AddDeadLetter(IntakeAdminHostFixture.JobsQueue, JobFor(runId), "Poisoned");
        target.SequenceNumber.Should().BeGreaterThan(Bus.DeadLettersOf(IntakeAdminHostFixture.JobsQueue)[49].SequenceNumber, "the target is beyond the first batch of 50");
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await PostAsync(client, $"{Base}/dlq/redrive", new { sequenceNumbers = new[] { target.SequenceNumber } });

        status.Should().Be(HttpStatusCode.OK);
        body!["redriven"]!.GetValue<int>().Should().Be(1);
        Bus.Sent.Should().ContainSingle().Which.Queue.Should().Be(IntakeAdminHostFixture.JobsQueue);
        Bus.Completed.Should().Equal((IntakeAdminHostFixture.JobsQueue, target.SequenceNumber));
        Bus.DeadLettersOf(IntakeAdminHostFixture.JobsQueue).Should().HaveCount(59, "every other message stays in the DLQ");
        Bus.Abandoned.Should().HaveCount(59, "the messages scanned past were released back, not completed or dropped");
    }

    [Fact]
    public async Task Redrive_OfAMessageBeyondTheScanBound_FailsThatItem_AndSendsAndCompletesNothing()
    {
        var bed = _fixture.Arrange();
        var runId = SeedRun(bed, 62, ProcessingJobStatus.InProgress, "Analyse", DateTime.UtcNow);
        var fillers = DeadLetterQueueService.MaxScanMessages;
        for (var i = 0; i < fillers; i++)
        {
            Bus.AddDeadLetter(IntakeAdminHostFixture.JobsQueue, new JobContract { JobType = "SendCommunication", SubjectId = i.ToString() }, "Poisoned");
        }

        var target = Bus.AddDeadLetter(IntakeAdminHostFixture.JobsQueue, JobFor(runId), "Poisoned");
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await PostAsync(client, $"{Base}/dlq/redrive", new { sequenceNumbers = new[] { target.SequenceNumber } });

        status.Should().Be(HttpStatusCode.OK);
        body!["items"]![0]!["outcome"]!.GetValue<string>().Should().Be("failed", "the scan is bounded: the item is reported, not scanned for ever");
        Bus.Sent.Should().BeEmpty();
        Bus.Completed.Should().BeEmpty();
        Bus.DeadLettersOf(IntakeAdminHostFixture.JobsQueue).Should().HaveCount(fillers + 1);
        Bus.ReceiveBatches.Sum(b => b.Count).Should().Be(fillers, "no more than the bound is held at once");
    }

    [Fact]
    public async Task Redrive_OfSeveralMessages_AnswersPerMessage_AndOnlyTheAcceptedOnesAreSent()
    {
        var bed = _fixture.Arrange();
        var live = SeedRun(bed, 31, ProcessingJobStatus.InProgress, "Analyse", DateTime.UtcNow);
        var finished = SeedRun(bed, 32, ProcessingJobStatus.Completed, "Record", DateTime.UtcNow);
        var good = Bus.AddDeadLetter(IntakeAdminHostFixture.JobsQueue, JobFor(live), "Poisoned");
        var terminal = Bus.AddDeadLetter(IntakeAdminHostFixture.JobsQueue, JobFor(finished), "Poisoned");
        var foreign = Bus.AddDeadLetter(IntakeAdminHostFixture.JobsQueue, new JobContract { JobType = "SendCommunication", SubjectId = live.ToString("D") }, "Poisoned");
        var noRun = Bus.AddDeadLetter(IntakeAdminHostFixture.JobsQueue, JobFor(Guid.NewGuid()), "Poisoned");
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await PostAsync(client, $"{Base}/dlq/redrive",
            new { sequenceNumbers = new[] { good.SequenceNumber, terminal.SequenceNumber, foreign.SequenceNumber, noRun.SequenceNumber, 999_999L } });

        status.Should().Be(HttpStatusCode.OK, "one message was re-driven");
        body!["redriven"]!.GetValue<int>().Should().Be(1);
        body["refused"]!.GetValue<int>().Should().Be(4);
        var outcomes = body["items"]!.AsArray().ToDictionary(i => i!["sequenceNumber"]!.GetValue<long>(), i => i!["errorCode"]?.GetValue<string>());
        outcomes[good.SequenceNumber].Should().BeNull();
        outcomes[terminal.SequenceNumber].Should().Be(IntakeRunsAdminEndpoints.RunTerminalCode);
        outcomes[foreign.SequenceNumber].Should().Be(IntakeRunsAdminEndpoints.DlqMessageNotFoundCode, "another job's message is not told apart from a missing one");
        outcomes[noRun.SequenceNumber].Should().Be(IntakeRunsAdminEndpoints.RunNotFoundCode);
        outcomes[999_999L].Should().Be(IntakeRunsAdminEndpoints.DlqMessageNotFoundCode);
        Bus.Sent.Should().ContainSingle().Which.Message.Subject.Should().Be(IntakeRunJobHandler.JobTypeName);
        Bus.Completed.Should().Equal((IntakeAdminHostFixture.JobsQueue, good.SequenceNumber));
    }

    [Theory]
    [InlineData(IntakeEngineJobTypes.Completed)]
    [InlineData("SendCommunication")]
    public async Task Redrive_OfAWrongQueueMessage_IsNeverSent_WhateverItsJobType(string jobType)
    {
        var bed = _fixture.Arrange();
        var runId = SeedRun(bed, 41, ProcessingJobStatus.InProgress, "Analyse", DateTime.UtcNow);
        var message = Bus.AddDeadLetter(
            IntakeAdminHostFixture.CompletionQueue, new JobContract { JobType = jobType, SubjectId = runId.ToString("D") }, DeadLetterQueueService.WrongQueueReason);
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await PostAsync(client, $"{Base}/dlq/redrive",
            new { queue = "engine-completions", sequenceNumbers = new[] { message.SequenceNumber } });

        status.Should().Be(HttpStatusCode.OK);
        body!["items"]![0]!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.DlqNotRedrivableCode);
        Bus.Sent.Should().BeEmpty();
        Bus.Completed.Should().BeEmpty();
        bed.Dataverse.Writes.Should().NotContain(w => w.Fields.ContainsKey(IntakeRunStore.RunRedriveCount));
    }

    [Theory]
    [InlineData("engine-requests", IntakeAdminHostFixture.RequestQueue, IntakeEngineJobTypes.Request)]
    [InlineData("engine-completions", IntakeAdminHostFixture.CompletionQueue, IntakeEngineJobTypes.Completed)]
    public async Task Redrive_FromAnEngineQueue_GoesBackToThatQueue_NeverToTheJobsQueue(string logical, string queue, string jobType)
    {
        var bed = _fixture.Arrange();
        var runId = SeedRun(bed, 51, ProcessingJobStatus.InProgress, "Analyse", DateTime.UtcNow);
        var dispatch = new IntakeEngineDispatchId(runId, IntakeEngineOperations.Segment, 1);
        var failed = new JobContract
        {
            JobType = jobType,
            SubjectId = runId.ToString("D"),
            CorrelationId = IntakeRunTestBed.CorrelationId,
            IdempotencyKey = dispatch.Key,
            Attempt = 5, // dead-lettered after its attempts were spent
            MaxAttempts = 5,
            Payload = JsonDocument.Parse($"{{\"operation\":\"segment\",\"runId\":\"{runId:D}\",\"dispatchAttempt\":1}}"),
        };
        var message = Bus.AddDeadLetter(queue, failed, "MaxRetriesExceeded");
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await PostAsync(client, $"{Base}/dlq/redrive", new { queue = logical, sequenceNumbers = new[] { message.SequenceNumber } });

        status.Should().Be(HttpStatusCode.OK);
        body!["queue"]!.GetValue<string>().Should().Be(logical);
        body["items"]![0]!["outcome"]!.GetValue<string>().Should().Be("redriven");
        Bus.Sent.Should().ContainSingle().Which.Queue.Should().Be(queue);
        Bus.Sent[0].Message.Subject.Should().Be(jobType);
        Bus.ReceiverQueues.Should().OnlyContain(q => q == queue);

        // The re-driven body is a fresh first attempt that the consumer's own envelope check accepts (a 0 or an unknown key would be
        // dead-lettered InvalidFormat at once, so the re-drive would only move the message from one DLQ to the same one).
        var sentBody = Bus.Sent[0].Message.Body.ToString();
        JsonNode.Parse(sentBody)!["attempt"]!.GetValue<int>().Should().BeGreaterThanOrEqualTo(1);
        if (jobType == IntakeEngineJobTypes.Request)
        {
            AssertPassesTheEngineEnvelope(sentBody, runId, dispatch.Key);
        }
    }

    /// <summary>
    /// A port of <c>entrypoint/envelope.py parse_request</c>'s checks on the envelope: the closed key set, types, positive attempt counts,
    /// the job type, the payload's closed id set, and the subject and idempotency key agreeing with the payload.
    /// </summary>
    private static void AssertPassesTheEngineEnvelope(string body, Guid runId, string idempotencyKey)
    {
        var doc = JsonNode.Parse(body)!.AsObject();
        var required = new[] { "jobId", "jobType", "subjectId", "correlationId", "idempotencyKey", "attempt", "maxAttempts", "payload", "createdAt" };
        var allowed = required.Append("isAtMaxAttempts").ToHashSet();

        doc.Select(p => p.Key).Where(k => !allowed.Contains(k)).Should().BeEmpty("the engine rejects an unknown field");
        required.Where(k => !doc.ContainsKey(k)).Should().BeEmpty("the engine rejects a missing field");
        doc["jobType"]!.GetValue<string>().Should().Be("IntakeEngineRun");
        doc["attempt"]!.GetValue<int>().Should().BeGreaterThanOrEqualTo(1, "the engine rejects attempt < 1 as bad_attempt");
        doc["maxAttempts"]!.GetValue<int>().Should().BeGreaterThanOrEqualTo(1);
        DateTimeOffset.TryParse(doc["createdAt"]!.GetValue<string>(), out _).Should().BeTrue();
        var payload = doc["payload"]!.AsObject();
        payload.Select(p => p.Key).Should().BeEquivalentTo("operation", "runId", "dispatchAttempt");
        payload["runId"]!.GetValue<string>().Should().Be(runId.ToString("D"));
        doc["subjectId"]!.GetValue<string>().Should().Be(runId.ToString("D"));
        doc["idempotencyKey"]!.GetValue<string>().Should().Be(idempotencyKey);
    }

    [Theory]
    [InlineData("{\"sequenceNumbers\":[]}")]
    [InlineData("{\"sequenceNumbers\":[0]}")]
    [InlineData("{\"sequenceNumbers\":[-4]}")]
    [InlineData("{}")]
    [InlineData("{\"queue\":\"sdap-communication\",\"sequenceNumbers\":[1001]}")]
    [InlineData("not json")]
    public async Task Redrive_WithABodyThatIsNotValid_Is400_AndReadsAndWritesNothing(string json)
    {
        var bed = _fixture.Arrange();
        using var client = _fixture.CreateAdminClient();

        var response = await client.PostAsync($"{Base}/dlq/redrive", new StringContent(json, Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadAsync(response)).Body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.InvalidRequestCode);
        Bus.ReceiverQueues.Should().BeEmpty();
        bed.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Redrive_WithMoreThanTheBatchLimit_Is400()
    {
        _fixture.Arrange();
        using var client = _fixture.CreateAdminClient();

        var (status, body, _) = await PostAsync(client, $"{Base}/dlq/redrive",
            new { sequenceNumbers = Enumerable.Range(1001, IntakeRunsAdminEndpoints.MaxRedriveBatch + 1).Select(n => (long)n).ToArray() });

        status.Should().Be(HttpStatusCode.BadRequest);
        body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.InvalidRequestCode);
    }

    [Fact]
    public async Task Redrive_WhenTheDlqCannotBeRead_Is503_AndNothingIsMarkedOrSent()
    {
        var (bed, _, message) = await HeldRunAsync();
        Bus.ReceiverFault = _ => new ServiceBusException("not reachable", ServiceBusFailureReason.ServiceTimeout);
        using var client = _fixture.CreateAdminClient();
        var before = bed.Dataverse.Writes.Count;

        var (status, body, _) = await PostAsync(client, $"{Base}/dlq/redrive", new { sequenceNumbers = new[] { message.SequenceNumber } });

        status.Should().Be(HttpStatusCode.ServiceUnavailable);
        body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.DlqUnavailableCode);
        Bus.Sent.Should().BeEmpty();
        bed.Dataverse.Writes.Skip(before).Should().BeEmpty();
    }

    // ── The service: allow-listed queue, default unchanged ─────────────────────────────────────────────────

    [Fact]
    public async Task DeadLetterQueueService_WithAQueueNotOnTheAllowList_IsRefusedBeforeAnyReceiverOpens()
    {
        _fixture.Arrange();
        using var scope = _fixture.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<DeadLetterQueueService>();

        var act = async () => await service.GetSummaryAsync(CancellationToken.None, "office-jobs");
        var redrive = async () => await service.RedriveMessagesAsync(new Sprk.Bff.Api.Models.Jobs.RedriveRequest { SequenceNumbers = [1] }, CancellationToken.None, "some-other-queue");

        await act.Should().ThrowAsync<ArgumentException>();
        await redrive.Should().ThrowAsync<ArgumentException>();
        Bus.ReceiverQueues.Should().BeEmpty();
        service.AllowedQueueNames.Should().BeEquivalentTo(
            IntakeAdminHostFixture.JobsQueue, IntakeAdminHostFixture.RequestQueue, IntakeAdminHostFixture.CompletionQueue, "sdap-communication");
    }

    [Fact]
    public async Task DeadLetterQueueService_WithNoQueueName_StillReadsTheJobsQueue()
    {
        _fixture.Arrange();
        using var scope = _fixture.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<DeadLetterQueueService>();

        var summary = await service.GetSummaryAsync();

        summary.QueueName.Should().Be(IntakeAdminHostFixture.JobsQueue);
        Bus.ReceiverQueues.Should().Equal(IntakeAdminHostFixture.JobsQueue);
    }

    // ── Arrangement ─────────────────────────────────────────────────────────────────────────────────────────

    private static JobContract JobFor(Guid runId) => IntakeRunJobHandler.CreateJob(IntakeRunTestBed.RequestId, runId, IntakeRunTestBed.CorrelationId);

    /// <summary>
    /// A run the real orchestrator took through Receive, Store, Classify (one AI call) and Route, then held at Analyse because its harness
    /// was switched off; its job is dead-lettered on the jobs queue, as the processor does for a held run.
    /// </summary>
    private async Task<(IntakeRunTestBed Bed, Guid RunId, ServiceBusReceivedMessage Message)> HeldRunAsync()
    {
        var bed = _fixture.Arrange();
        bed.Options.CurrentValue = new IntakePipelineOptions { Harnesses = { ["nda"] = false } };
        var runId = await bed.CreateRunAsync();
        var job = IntakeRunTestBed.Job(runId, deliveryCount: 5);
        var held = await bed.CreateHandler().ProcessAsync(job, CancellationToken.None);
        held.Status.Should().Be(JobStatus.Poisoned, "the run is held for an administrator");
        return (bed, runId, Bus.AddDeadLetter(IntakeAdminHostFixture.JobsQueue, job, "Poisoned"));
    }

    private static Guid SeedRun(
        IntakeRunTestBed bed, int number, ProcessingJobStatus status, string stage, DateTime createdOn, ProcessingJobType jobType = ProcessingJobType.IntakeRun)
    {
        var id = Guid.Parse($"02300000-0000-4000-8000-{number:D12}");
        bed.Dataverse.Seed(new Entity(IntakeRunStore.RunEntity, id)
        {
            [IntakeRunStore.RunJobType] = new OptionSetValue((int)jobType),
            [IntakeRunStore.RunStatus] = new OptionSetValue((int)status),
            [IntakeRunStore.RunCurrentStage] = stage,
            [IntakeRunStore.RunRequest] = new EntityReference(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId),
            [IntakeRunStore.RunCreatedOn] = createdOn,
        });
        return id;
    }

    private static IEnumerable<Guid> RunIds(JsonNode? body) => body!["runs"]!.AsArray().Select(r => r!["runId"]!.GetValue<Guid>());

    private static async Task<(HttpStatusCode Status, JsonObject? Body, string Text)> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text)?.AsObject(), text);
    }

    private static async Task<(HttpStatusCode Status, JsonObject? Body, string Text)> GetAsync(HttpClient client, string path) =>
        await ReadAsync(await client.GetAsync(path));

    private static async Task<(HttpStatusCode Status, JsonObject? Body, string Text)> PostAsync(HttpClient client, string path, object body) =>
        await ReadAsync(await client.PostAsJsonAsync(path, body));
}
