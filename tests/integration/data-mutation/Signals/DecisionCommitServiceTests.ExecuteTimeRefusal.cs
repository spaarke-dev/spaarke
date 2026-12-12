using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging;
using Moq;
using Sprk.Bff.Api.Api.Signals;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Xunit;
using IntakeBed = Sprk.Bff.Api.Tests.Integration.DataMutation.Intake.IntakeApprovalTestBed;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;

/// <summary>
/// Ontology task 240 (found in the intake-pipeline-r1 task 017 review): the commit route re-runs every executor's checks when it
/// executes (the base class runs <c>PreflightAsync</c> again), and a condition can change between the route's preflight and that
/// re-check. Two executor-wide defects, fixed here for every action:
/// <list type="number">
/// <item>A step refused cleanly at execute time (nothing written, nothing possibly written, no earlier step landed) answers what
/// the preflight would have answered (403 / 422 / 503) and frees the review id, instead of a resumable Failed / 500.</item>
/// <item>A preflight that THROWS at execute time (before any write) is a clean 503: nothing claimed as possibly written, review id
/// reusable; it used to end "may have been applied", not resumable, and a retry met 409.</item>
/// </list>
/// Must-not-fire: a refusal after an earlier step landed, or one that names a possibly-written record, keeps its Failed outcome.
/// D-17 on every path: no Decision Record and no Signal change.
/// </summary>
public sealed partial class DecisionCommitServiceTests
{
    private static void AssertNoRecordAndNoSignalChange(Rig rig, string because)
    {
        rig.Records.Should().BeEmpty(because);
        rig.SignalUpdates.Should().BeEmpty(because);
        rig.Status(Primary).Should().Be(Open, because);
    }

    private static int StatusOf(DecisionCommitResult result) =>
        DecisionResultMapper.ToHttp(result, Http()).Should().BeOfType<ProblemHttpResult>().Subject.StatusCode;

    [Theory]
    [InlineData(DecisionActionReasons.NotAuthorized, DecisionCommitStatus.Forbidden, StatusCodes.Status403Forbidden)]
    [InlineData(DecisionActionReasons.InvalidState, DecisionCommitStatus.Refused, StatusCodes.Status422UnprocessableEntity)]
    [InlineData(DecisionActionReasons.Disabled, DecisionCommitStatus.Unavailable, StatusCodes.Status503ServiceUnavailable)]
    public async Task Task240_ARefusalAtExecuteTime_AnswersTheStatusThePreflightWouldHaveGiven_AndFreesTheReviewId(
        string reason, DecisionCommitStatus expected, int httpStatus)
    {
        var rig = IntakeRig();
        var review = IntakeReview();
        // The preflight passed (no Refusal scripted); the executor's own re-check refuses, with nothing written.
        rig.Executors["approve-intake"].Result = DecisionActionOutcome.Refused("approve-intake", reason, "Changed since the check.");

        var result = await rig.CommitAsync(review);

        result.Status.Should().Be(expected);
        result.ReasonCode.Should().Be(reason);
        result.ActionCode.Should().Be("approve-intake");
        result.Resumable.Should().BeFalse("there is nothing to resume: the review id is free for a fresh attempt");
        result.Landed.Should().BeEmpty();
        result.PossiblyLanded.Should().BeEmpty();
        StatusOf(result).Should().Be(httpStatus);
        AssertNoRecordAndNoSignalChange(rig, "a step refused at execute time wrote nothing (D-17)");

        // The condition now allows it: the SAME review id is a fresh review, not a stored failure.
        rig.Executors["approve-intake"].Result = null;
        var retried = await rig.CommitAsync(review);

        retried.Status.Should().Be(DecisionCommitStatus.Recorded, retried.Detail);
        retried.Replayed.Should().BeFalse("the first attempt left no stored outcome");
        rig.Records.Should().ContainSingle();
        rig.Status(Primary).Should().Be(Resolved);
    }

    [Fact]
    public async Task Task240_APreflightThatThrowsAtExecuteTime_Is503_NothingPossiblyWritten_AndTheReviewIdIsReusable()
    {
        var rig = IntakeRig();
        var executor = new ScriptedBaseExecutor("approve-intake", rig);
        rig.RealExecutors = [executor];
        // The route's own preflight (call 1) answers; the re-check inside ExecuteAsync (call 2) faults.
        executor.PreflightFaults.Enqueue(null);
        executor.PreflightFaults.Enqueue(new TimeoutException("no answer"));
        var log = new ListLogger();
        rig.CommitLogger = log;
        var review = IntakeReview();

        var result = await rig.CommitAsync(review);

        result.Status.Should().Be(DecisionCommitStatus.Unavailable);
        result.ReasonCode.Should().Be(DecisionCommitReasons.StepFailed);
        result.Resumable.Should().BeFalse();
        result.Landed.Should().BeEmpty();
        result.PossiblyLanded.Should().BeEmpty("the fault was before any write, so nothing may have been applied");
        result.Detail.Should().Be(DecisionExec.CheckFaultDetail).And.NotContain("may have been applied").And.NotContain("no answer");
        // The exception (type and stack) reaches the log, with the review id and the action: the answer carries only the fixed text.
        log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.EventId == DecisionCommitEvents.StepFailed
            && e.Exception is TimeoutException && e.Message.Contains(review.ReviewId.ToString("D"), StringComparison.OrdinalIgnoreCase)
            && e.Message.Contains("approve-intake"));
        StatusOf(result).Should().Be(StatusCodes.Status503ServiceUnavailable);
        executor.WriteCalls.Should().Be(0, "a fault in the check never reaches the write");
        AssertNoRecordAndNoSignalChange(rig, "a faulted check wrote nothing (D-17)");

        var retried = await rig.CommitAsync(review);

        retried.Status.Should().Be(DecisionCommitStatus.Recorded, retried.Detail);
        retried.Replayed.Should().BeFalse("a retry is not a 409 against a stored failure");
        executor.WriteCalls.Should().Be(1);
        rig.Records.Should().ContainSingle();
    }

    [Fact]
    public async Task Task240_ACancelledCallerToken_DuringTheExecuteTimeCheck_IsNeverSwallowed()
    {
        // The writes run on the route's uncancellable token, so the base is asked directly: a preflight cancelled by the CALLER's
        // token still propagates; only a fault is turned into a clean answer.
        var rig = IntakeRig();
        var executor = new ScriptedBaseExecutor("approve-intake", rig);
        using var cts = new CancellationTokenSource();
        executor.PreflightFaults.Enqueue(new OperationCanceledException(cts.Token));
        cts.Cancel();

        var act = () => executor.ExecuteAsync(
            new DecisionActionRequest(Http(), Primary, new DecisionRecordRef("sprk_servicerequest", IntakeRequest), null, null, new Dictionary<string, string?>()),
            cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        executor.WriteCalls.Should().Be(0);
    }

    [Fact]
    public async Task Task240_MustNotFire_ARefusalAfterAnEarlierStepLanded_StaysAResumableFailed500()
    {
        // The revision landed; the next step then refuses with a reason the preflight maps to 403. Landed work is never freed.
        var rig = new Rig();
        rig.Executors["add-todo"].Result = DecisionActionOutcome.Refused("add-todo", DecisionActionReasons.NotAuthorized, "no");
        var review = PathBReview(inquiry: false);

        var result = await rig.CommitAsync(review);

        result.Status.Should().Be(DecisionCommitStatus.Failed);
        result.Resumable.Should().BeTrue("a step that was refused wrote nothing; what landed is resumed, never repeated");
        result.Landed.Select(l => l.Entity).Should().Contain("sprk_budgetrevision");
        StatusOf(result).Should().Be(StatusCodes.Status500InternalServerError);
        AssertNoRecordAndNoSignalChange(rig, "no Decision Record on a failed review (D-17)");

        // The same review id is still the stored failure: a repeat returns it and runs nothing again.
        var again = await rig.CommitAsync(review);
        again.Replayed.Should().BeTrue();
        rig.Log.Count(l => l == "execute:revise-budget").Should().Be(1);
    }

    [Fact]
    public async Task Task240_MustNotFire_AStepThatNamesAPossiblyWrittenRecord_StaysAFailed500()
    {
        var rig = IntakeRig();
        var subject = new DecisionRecordRef("sprk_servicerequest", IntakeRequest);
        rig.Executors["approve-intake"].Result = DecisionActionOutcome.Failed(
            "approve-intake", DecisionActionReasons.WriteFailed, "It may have been applied.", possiblyWritten: [subject]);

        var result = await rig.CommitAsync(IntakeReview());

        result.Status.Should().Be(DecisionCommitStatus.Failed);
        result.Resumable.Should().BeFalse();
        result.PossiblyLanded.Should().ContainSingle().Which.Id.Should().Be(IntakeRequest);
        StatusOf(result).Should().Be(StatusCodes.Status500InternalServerError);
        AssertNoRecordAndNoSignalChange(rig, "no Decision Record on a failed review (D-17)");
    }

    [Fact]
    public async Task Task240_APreflightFaultAtExecuteTime_AfterAnEarlierStepLanded_NamesNothingPossiblyWritten_AndResumes()
    {
        // add-todo is a real base executor: its re-check faults after revise-budget landed. The fault is before add-todo's write, so
        // it is not "may have been applied"; the landed revision is kept and the review resumes (it is never repeated).
        var rig = new Rig();
        var todo = new ScriptedBaseExecutor("add-todo", rig);
        rig.RealExecutors = rig.Executors.Values.Where(e => e.Code != "add-todo").Cast<IDecisionActionExecutor>().Append(todo).ToList();
        todo.PreflightFaults.Enqueue(null);
        todo.PreflightFaults.Enqueue(new TimeoutException("no answer"));
        var log = new ListLogger();
        rig.CommitLogger = log;
        var review = PathBReview(inquiry: false);

        var failed = await rig.CommitAsync(review);

        failed.Status.Should().Be(DecisionCommitStatus.Failed);
        // The stored failure's detail is read by the person with a landed revision beside it: it must not say nothing was done.
        failed.Detail.Should().Be(DecisionExec.CheckFaultDetail).And.NotContain("nothing was done");
        log.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.EventId == DecisionCommitEvents.StepFailed && e.Exception is TimeoutException);
        failed.Landed.Select(l => l.Entity).Should().Contain("sprk_budgetrevision");
        failed.PossiblyLanded.Should().BeEmpty();
        failed.Resumable.Should().BeTrue();
        StatusOf(failed).Should().Be(StatusCodes.Status500InternalServerError);
        AssertNoRecordAndNoSignalChange(rig, "no Decision Record on a failed review (D-17)");

        var resumed = await rig.CommitAsync(review with { Retry = true });

        resumed.Status.Should().Be(DecisionCommitStatus.Recorded, resumed.Detail);
        rig.Log.Count(l => l == "execute:revise-budget").Should().Be(1, "what landed is never repeated");
        todo.WriteCalls.Should().Be(1);
    }

    [Fact]
    public async Task Task240_ACheckFaultOutcome_FromAnyExecutor_Is503_ReviewIdFree_AndItsExceptionIsLogged()
    {
        // The shape every executor that overrides ExecuteAsync answers (revise-budget, the messages, the inquiry): DecisionExec.CheckFault.
        var rig = IntakeRig();
        var log = new ListLogger();
        rig.CommitLogger = log;
        rig.Executors["approve-intake"].Result = DecisionExec.CheckFault("approve-intake", new TimeoutException("no answer"));
        var review = IntakeReview();

        var result = await rig.CommitAsync(review);

        result.Status.Should().Be(DecisionCommitStatus.Unavailable);
        result.ReasonCode.Should().Be(DecisionCommitReasons.StepFailed);
        result.Resumable.Should().BeFalse();
        result.PossiblyLanded.Should().BeEmpty();
        StatusOf(result).Should().Be(StatusCodes.Status503ServiceUnavailable);
        log.Entries.Should().ContainSingle(e => e.Exception is TimeoutException && e.Message.Contains(review.ReviewId.ToString("D"), StringComparison.OrdinalIgnoreCase));
        AssertNoRecordAndNoSignalChange(rig, "a faulted check wrote nothing (D-17)");

        rig.Executors["approve-intake"].Result = null;
        (await rig.CommitAsync(review)).Status.Should().Be(DecisionCommitStatus.Recorded);
    }

    // -- A resume whose only step is refused at execute time (the one path with landed writes and executed.Count == 1) --------

    [Fact]
    public async Task Task240_AResumeOfALandedInquiry_WhoseExecuteIsRefused_AnswersTheStatus_KeepsTheStoredFailure_AndTheUnfinishedPointer()
    {
        var rig = new Rig();
        var inquiry = rig.Executors["send-budget-inquiry"];
        inquiry.Result = InquiryFailed(DecisionSendFailure.NotSent);
        var review = PathBReview(inquiry: true, revise: false, todo: false);

        var failed = await rig.CommitAsync(review);
        failed.Resumable.Should().BeTrue("the service request landed and the email provably did not go out");
        failed.Landed.Should().Contain(new DecisionCommitRef("sprk_servicerequest", ServiceRequestId));

        // The retry sends only (SendOnlyAsync); its own validation refuses (a nothing-written Invalid, as ToOutcome maps it).
        inquiry.Result = DecisionActionOutcome.Refused("send-budget-inquiry", DecisionActionReasons.InvalidParameter, "The inquiry is not complete; nothing was created or sent.");
        var refused = await rig.CommitAsync(review with { Retry = true });

        refused.Status.Should().Be(DecisionCommitStatus.Refused);
        refused.Replayed.Should().BeFalse("the retry ran");
        StatusOf(refused).Should().Be(StatusCodes.Status422UnprocessableEntity);
        rig.Records.Should().BeEmpty();
        rig.SignalUpdates.Should().BeEmpty();
        rig.Status(Primary).Should().Be(Open);
        (await rig.Service().ReadUnfinishedAsync(Http(), Primary, CancellationToken.None)).Should().NotBeNull(
            "the landed service request is still unrecorded, so the item stays held");

        // The stored failure was put back: a repeat without Retry returns it, and runs nothing.
        var repeat = await rig.CommitAsync(review);
        repeat.Status.Should().Be(DecisionCommitStatus.Failed);
        repeat.Replayed.Should().BeTrue();
        repeat.Landed.Should().Contain(new DecisionCommitRef("sprk_servicerequest", ServiceRequestId));
        Count(rig, "execute:send-budget-inquiry").Should().Be(2);

        // A further Retry resumes with the SAME landed service request: no second one is ever created.
        inquiry.Result = null;
        var finished = await rig.CommitAsync(review with { Retry = true });

        finished.Status.Should().Be(DecisionCommitStatus.Recorded, finished.Detail);
        inquiry.Requests.Skip(1).Should().OnlyContain(r => r.Landed != null && r.Landed.SequenceEqual(new[] { LandedServiceRequest }));
        rig.Records.Should().ContainSingle();
    }

    [Fact]
    public async Task Task240_ARealCreateExecutor_WhoseReReadInTheWriteFaults_Is503_NothingPossiblyWritten_AndTheReviewIdIsReusable()
    {
        // add-todo is a real ChildCreateExecutorBase: the core's entity-set read faults at execute time, before its create (F4).
        var rig = new Rig();
        var entities = new Mock<Spaarke.Dataverse.IGenericEntityService>();
        var reads = 0;
        entities.Setup(e => e.GetEntitySetNameAsync("sprk_matter", It.IsAny<CancellationToken>()))
            .Returns(() => ++reads == 1 ? Task.FromException<string>(new TimeoutException("no answer")) : Task.FromResult("sprk_matters"));
        var creates = 0;
        var cores = new Mock<DecisionRouteCores> { CallBase = false };
        cores.Setup(c => c.CreateChildAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<System.Text.Json.JsonElement>(), It.IsAny<CancellationToken>()))
            .Callback(() => creates++)
            .ReturnsAsync(new RouteReply(201, System.Text.Json.JsonSerializer.SerializeToElement(new { id = TodoId }), null, null));
        var probe = new Mock<Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe>(
            new HttpClient(), new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe>.Instance, null!, null!)
        { CallBase = false };
        probe.Setup(p => p.GetCallerRightsAsync(It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Spaarke.Dataverse.AccessRights.Read | Spaarke.Dataverse.AccessRights.Write | Spaarke.Dataverse.AccessRights.AppendTo);
        probe.Setup(p => p.CallerHoldsPrivilegeAsync(It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        probe.Setup(p => p.GetCallerSystemUserIdAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(Caller);
        Rig.AnswerAccessWindowFormsFromThePlainQuestions(probe);
        rig.ProbeOverride = probe.Object; // the commit's access window answers the executor's rights asks from the route's own probe
        var todo = new AddTodoExecutor(probe.Object, cores.Object, entities.Object);
        rig.RealExecutors = rig.Executors.Values.Where(e => e.Code != "add-todo").Cast<IDecisionActionExecutor>().Append(todo).ToList();
        // The route's own preflight of add-todo reads nothing of the entity set; the write's read is the first (and faulting) one.
        var review = PathBReview(inquiry: false, revise: false);

        var result = await rig.CommitAsync(review);

        result.Status.Should().Be(DecisionCommitStatus.Unavailable);
        result.ReasonCode.Should().Be(DecisionCommitReasons.StepFailed);
        result.Resumable.Should().BeFalse();
        result.PossiblyLanded.Should().BeEmpty();
        StatusOf(result).Should().Be(StatusCodes.Status503ServiceUnavailable);
        creates.Should().Be(0, "the create was never attempted");
        rig.Records.Should().BeEmpty();
        rig.SignalUpdates.Should().BeEmpty();

        // The condition clears: the SAME review id is a fresh review (not a 409), and the create now runs once.
        (await rig.CommitAsync(review)).Status.Should().Be(DecisionCommitStatus.Recorded);
        creates.Should().Be(1);
    }

    // -- The intake transitions re-run their checks inside the write (task 240 item 6) --------------------------------------

    /// <summary>The route over the REAL intake executors on a service double whose checks pass: the transition's own answer is scripted.</summary>
    private static (Rig Rig, Mock<IntakeApprovalService> Service) IntakeRouteRig()
    {
        var rig = IntakeRig();
        var service = new IntakeBed().ServiceMock();
        service.Setup(s => s.CheckAsync(It.IsAny<HttpContext>(), It.IsAny<Guid>(), It.IsAny<IntakeApprovalAction>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IntakeApprovalResult(IntakeApprovalOutcome.Done));
        rig.RealExecutors = [new ApproveIntakeExecutor(service.Object), new RejectIntakeExecutor(service.Object)];
        return (rig, service);
    }

    [Fact]
    public async Task Task240_AnIntakeApproval_WhoseWriteReReadFaults_Is503_NothingPossiblyWritten_AndTheReviewIdIsReusable()
    {
        var (rig, service) = IntakeRouteRig();
        var calls = 0;
        // The transition's check or its read of the approved versions faulted, before it wrote anything.
        service.Setup(s => s.ApproveAsync(It.IsAny<HttpContext>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ++calls == 1
                ? new IntakeApprovalResult(IntakeApprovalOutcome.Unavailable, Detail: "The request could not be read right now; nothing was written.") { NothingWritten = true }
                : new IntakeApprovalResult(IntakeApprovalOutcome.Done));
        var review = IntakeReview();

        var result = await rig.CommitAsync(review);

        result.Status.Should().Be(DecisionCommitStatus.Unavailable);
        result.ReasonCode.Should().Be(DecisionCommitReasons.StepFailed);
        result.Resumable.Should().BeFalse();
        result.Landed.Should().BeEmpty();
        result.PossiblyLanded.Should().BeEmpty("the fault was before the transition wrote anything");
        result.Detail.Should().Be(DecisionExec.CheckFaultDetail);
        StatusOf(result).Should().Be(StatusCodes.Status503ServiceUnavailable);
        AssertNoRecordAndNoSignalChange(rig, "a faulted check wrote nothing (D-17)");

        var retried = await rig.CommitAsync(review);

        retried.Status.Should().Be(DecisionCommitStatus.Recorded, retried.Detail);
        retried.Replayed.Should().BeFalse("the first attempt left no stored outcome (not a 409)");
        calls.Should().Be(2);
    }

    [Fact]
    public async Task Task240_MustNotFire_AnIntakeApproval_WhoseWriteFaults_StaysAFailed500_NamingTheRequestAsPossiblyWritten()
    {
        var (rig, service) = IntakeRouteRig();
        service.Setup(s => s.ApproveAsync(It.IsAny<HttpContext>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IntakeApprovalResult(IntakeApprovalOutcome.Unavailable, Detail: "The approval could not be saved right now; try again."));

        var result = await rig.CommitAsync(IntakeReview());

        result.Status.Should().Be(DecisionCommitStatus.Failed);
        result.PossiblyLanded.Should().ContainSingle().Which.Id.Should().Be(IntakeRequest);
        result.Resumable.Should().BeFalse();
        StatusOf(result).Should().Be(StatusCodes.Status500InternalServerError);
        AssertNoRecordAndNoSignalChange(rig, "no Decision Record on a failed review (D-17)");
    }

    // -- DI-183 (#3356): the budget inquiry's create, through the real outcome mapping and the real commit route ------------------

    [Fact]
    public async Task Di183_AnInquiryCreateWhoseOutcomeIsUnknown_IsAFailed500_NamingTheServiceRequestAsPossiblyWritten_NotResumable_NoRecordNoSignalChange()
    {
        var rig = new Rig();
        rig.Executors["send-budget-inquiry"].Result = BudgetInquiryActionExecutor.ToOutcome(
            new BudgetInquiryResult(BudgetInquiryOutcome.CreateOutcomeUnknown, ServiceRequestId));
        var review = PathBReview(inquiry: true, revise: false, todo: false);

        var result = await rig.CommitAsync(review);

        result.Status.Should().Be(DecisionCommitStatus.Failed);
        result.ReasonCode.Should().Be(DecisionActionReasons.WriteFailed);
        result.Resumable.Should().BeFalse("a retry could create a second service request");
        result.SendChoiceRequired.Should().BeFalse();
        result.Landed.Should().BeEmpty("it is not known to have landed");
        result.PossiblyLanded.Should().ContainSingle().Which.Should().Be(new DecisionCommitRef("sprk_servicerequest", ServiceRequestId));
        result.Detail.Should().Contain("may have been created").And.Contain("Nothing was sent");
        result.Detail.Should().NotContain("could not be created");
        StatusOf(result).Should().Be(StatusCodes.Status500InternalServerError);
        AssertNoRecordAndNoSignalChange(rig, "a failed create writes no Decision Record and closes no Signal (D-17)");

        // The stored failure is returned on a repeat: nothing runs a second create.
        var repeat = await rig.CommitAsync(review);
        repeat.Replayed.Should().BeTrue();
        repeat.Resumable.Should().BeFalse();
        Count(rig, "execute:send-budget-inquiry").Should().Be(1);
    }

    [Fact]
    public async Task Di183_AnInquiryCreateRefusedBeforeAnythingWasWritten_Is503StepFailed_NothingPossiblyWritten_AndTheReviewIdIsFree()
    {
        var rig = new Rig();
        rig.Executors["send-budget-inquiry"].Result = BudgetInquiryActionExecutor.ToOutcome(
            new BudgetInquiryResult(BudgetInquiryOutcome.CreateFailed, Error: "The service request could not be created."));
        var review = PathBReview(inquiry: true, revise: false, todo: false);

        var result = await rig.CommitAsync(review);

        result.Status.Should().Be(DecisionCommitStatus.Unavailable);
        result.ReasonCode.Should().Be(DecisionCommitReasons.StepFailed);
        result.Resumable.Should().BeFalse();
        result.Landed.Should().BeEmpty();
        result.PossiblyLanded.Should().BeEmpty();
        result.Detail.Should().Be(DecisionExec.CheckFaultDetail);
        StatusOf(result).Should().Be(StatusCodes.Status503ServiceUnavailable);
        AssertNoRecordAndNoSignalChange(rig, "a create refused before it was sent wrote nothing (D-17)");

        rig.Executors["send-budget-inquiry"].Result = null;
        var retried = await rig.CommitAsync(review);

        retried.Status.Should().Be(DecisionCommitStatus.Recorded, retried.Detail);
        retried.Replayed.Should().BeFalse("the first attempt left no stored outcome");
    }

    /// <summary>A real <see cref="DecisionExecutorBase"/>: <see cref="DecisionExecutorBase.ExecuteAsync"/> re-runs its preflight, which
    /// answers (or faults) as scripted, one entry per call; its write only counts.</summary>
    private sealed class ScriptedBaseExecutor(string code, Rig rig) : DecisionExecutorBase
    {
        public override string Code => code;

        /// <summary>One entry per preflight call, in order: null answers "would proceed", an exception is thrown.</summary>
        public Queue<Exception?> PreflightFaults { get; } = new();

        public int WriteCalls { get; private set; }

        public override Task<DecisionActionOutcome?> PreflightAsync(DecisionActionRequest request, CancellationToken ct)
        {
            rig.Log.Add($"preflight:{code}");
            if (PreflightFaults.Count > 0 && PreflightFaults.Dequeue() is { } fault)
                throw fault;
            return Task.FromResult<DecisionActionOutcome?>(null);
        }

        protected override Task<DecisionActionOutcome> WriteAsync(DecisionActionRequest request, CancellationToken ct)
        {
            WriteCalls++;
            rig.Log.Add($"execute:{code}");
            return Task.FromResult(DecisionActionOutcome.Done(code));
        }
    }
}
