using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>
/// spaarke-rules-engine-r1 task 409a (FR-19, FR-23; design 6.2, 8.7; decisions of 2026-12-11): the quick close over the real engine writer and the
/// real completion enqueuer. The caller's route-level Write check is the endpoint's (ClosureAuthTests); here the caller's check is per sibling.
/// </summary>
public sealed class ClosureServiceTests
{
    private readonly ClosureTestRig _rig = new();

    private Task<ClosureResult> CloseAsync(Guid task, TaskCloseRequest? request = null, ClosureService? service = null, bool bulk = false) =>
        (service ?? _rig.Service()).CloseAsync(task, request ?? ClosureTestRig.Request(), _rig.Caller(), bulk, "corr-409", CancellationToken.None);

    // ── AC1: a valid close closes the Task (and its firstCompletes sibling, in one write) and enqueues its completion ──

    [Fact(DisplayName = "409a AC1: a quick close with a valid outcome closes the Task, closes its open firstCompletes sibling by block in ONE write, and enqueues the completion once")]
    public async Task ValidClose_ClosesTheTaskAndItsSibling_InOneWrite_AndEnqueuesTheCompletion()
    {
        var result = await CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request(completedDate: new DateOnly(2027, 1, 15)));

        result.Refusal.Should().BeNull();
        var close = result.Value!;
        close.Status.Should().Be("Completed");
        close.SiblingsClosed.Should().Be(1);
        close.Completion.Should().Be(nameof(CompletionRecordState.Enqueued));
        close.Repeated.Should().BeFalse();

        var write = _rig.Writes.Should().ContainSingle("the Task and its sibling go in one all-or-nothing write").Subject;
        write.Select(w => w.Id).Should().Equal(ClosureTestRig.TaskA, ClosureTestRig.SiblingB);

        _rig.Status(ClosureTestRig.TaskA).Should().Be(EventStatusCode.Completed);
        _rig.Outcome(ClosureTestRig.TaskA).Should().Be(CompletionOutcomeChoice.Of(ContentCompletionOutcome.Completed));
        _rig.Rows[ClosureTestRig.TaskA].GetAttributeValue<DateTime>(EventStateColumns.CompletedDate).Should().Be(new DateTime(2027, 1, 15));
        var run = ClosureRunId.For(ClosureTestRig.TaskA, CompletionOutcomeChoice.Of(ContentCompletionOutcome.Completed)).ToString("D");
        _rig.Rows[ClosureTestRig.TaskA].GetAttributeValue<string>(EngineEventColumns.RunId).Should().Be(run);
        _rig.Rows[ClosureTestRig.TaskA].GetAttributeValue<string>(EngineEventColumns.FieldProvenance)
            .Should().Contain(EngineEventColumns.CompletionOutcome).And.Contain("\"closedBy\":\"" + ClosureTestRig.Person.ToString("D"));

        _rig.Status(ClosureTestRig.SiblingB).Should().Be(EventStatusCode.Closed);
        _rig.Outcome(ClosureTestRig.SiblingB).Should().Be(CompletionOutcomeChoice.ClosedByBlock);
        _rig.Rows[ClosureTestRig.SiblingB].Contains(EventStateColumns.CompletedDate).Should().BeFalse("Closed by block carries no completed date");
        _rig.Rows[ClosureTestRig.SiblingB].GetAttributeValue<string>(EngineEventColumns.RunId).Should().Be(run, "the siblings get the close's run id");

        _rig.Status(ClosureTestRig.ClosedSiblingC).Should().Be(EventStatusCode.Completed, "a closed member is not touched");
        _rig.Status(ClosureTestRig.OtherGroupD).Should().Be(EventStatusCode.Open, "another group is not touched");
        _rig.Claims.Rows.Should().ContainSingle();
        _rig.Submitted.Should().ContainSingle();
        _rig.WriteChecks.Should().Equal([ClosureTestRig.SourceAction, ClosureTestRig.SiblingB], "the caller's Write is asked for every sibling the close writes");
    }

    [Fact(DisplayName = "409a: a non-Completed outcome closes the Task as Closed with no completed date, cascades nothing, and records no completion Action it does not declare")]
    public async Task NotApplicable_IsClosed_WithNoDate_AndNoCascade()
    {
        var result = await CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request("NotApplicable"));

        result.Value!.Status.Should().Be("Closed");
        result.Value.SiblingsClosed.Should().Be(0);
        result.Value.Completion.Should().Be(nameof(CompletionRecordState.NothingToRecord));
        _rig.Writes.Should().ContainSingle().Which.Should().ContainSingle();
        _rig.Outcome(ClosureTestRig.TaskA).Should().Be(CompletionOutcomeChoice.Of(ContentCompletionOutcome.NotApplicable));
        _rig.Rows[ClosureTestRig.TaskA].Contains(EventStateColumns.CompletedDate).Should().BeFalse();
        _rig.Status(ClosureTestRig.SiblingB).Should().Be(EventStatusCode.Open);
        _rig.Submitted.Should().BeEmpty();
    }

    // ── AC2 and the shape: 400s, nothing written ──

    [Theory(DisplayName = "409a AC2: an invalid outcome code is 400 and nothing is read or written")]
    [InlineData("Done")]
    [InlineData("completed")]
    [InlineData("0")]
    [InlineData("")]
    public async Task InvalidOutcome_Is400(string outcome)
    {
        var result = await CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request(outcome));

        result.Refusal!.Status.Should().Be(StatusCodes.Status400BadRequest);
        result.Refusal.ErrorCode.Should().BeOneOf(ClosureCodes.InvalidOutcome, ClosureCodes.InvalidRequest);
        NothingWritten();
    }

    [Fact(DisplayName = "409a AC2: an outcome the catalog does not declare for the Task type is 400 and nothing is written")]
    public async Task OutcomeNotInTheCatalogForTheType_Is400()
    {
        var result = await CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request("Waived"));

        result.Refusal!.Status.Should().Be(StatusCodes.Status400BadRequest);
        result.Refusal.ErrorCode.Should().Be(CloseCodes.OutcomeNotInCatalog);
        NothingWritten();
    }

    [Fact(DisplayName = "409a design 8.7: a future-dated completion is 400; a backdated one is accepted")]
    public async Task FutureDatedCompletion_Is400()
    {
        var future = await CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request(completedDate: ClosureTestRig.Today.AddDays(1)));

        future.Refusal!.ErrorCode.Should().Be(ClosureCodes.FutureCompletion);
        NothingWritten();

        (await CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request(completedDate: ClosureTestRig.Today))).Value.Should().NotBeNull("today is not the future");
    }

    [Fact(DisplayName = "409a: a request with no right is 400")]
    public async Task NoRight_Is400()
    {
        var result = await CloseAsync(ClosureTestRig.TaskA, new TaskCloseRequest("Completed", null, null));

        result.Refusal!.ErrorCode.Should().Be(ClosureCodes.InvalidRequest);
        NothingWritten();
    }

    // ── Decision B2: the right source ──

    [Fact(DisplayName = "409a B2: with no right source every close is 503 rules.closure.unavailable, and nothing is written or enqueued")]
    public async Task NoRightSource_Is503_BeforeAnyWrite()
    {
        var result = await CloseAsync(ClosureTestRig.TaskA, service: _rig.UnwiredService());

        result.Refusal!.Status.Should().Be(StatusCodes.Status503ServiceUnavailable);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.Unavailable);
        _rig.BlockReads.Should().Be(0, "no sibling is read before the 503");
        NothingWritten();
    }

    [Fact(DisplayName = "409a B2: a right that is not the Task's Action's is the uniform not-found, and the seam is asked for the Task's source Action")]
    public async Task MismatchedRight_IsTheUniformNotFound()
    {
        var asked = new List<(Guid Action, Guid Right)>();
        var result = await CloseAsync(ClosureTestRig.TaskA, service: _rig.Service((_, action, right, _, _) =>
        {
            asked.Add((action, right));
            return Task.FromResult(ClosureRightCheck.RequestMismatch);
        }));

        result.Refusal!.UniformNotFound.Should().BeTrue();
        asked.Should().Equal([(ClosureTestRig.SourceAction, ClosureTestRig.Right)]);
        NothingWritten();
    }

    // ── Decision 2: already closed ──

    [Fact(DisplayName = "409a D2: the same close again on a closed Task is a 200 that re-runs the enqueue and writes nothing")]
    public async Task SameCloseAgain_Is200_AndRerunsTheEnqueue()
    {
        (await CloseAsync(ClosureTestRig.TaskA)).Value.Should().NotBeNull();

        var again = await CloseAsync(ClosureTestRig.TaskA);

        again.Value!.Repeated.Should().BeTrue();
        again.Value.Completion.Should().Be(nameof(CompletionRecordState.Enqueued), "the same recorder resumes its own claim");
        _rig.Writes.Should().ContainSingle("the repeat writes nothing");
        _rig.Claims.Rows.Should().ContainSingle("one completion Action");
    }

    [Fact(DisplayName = "409a D2: another outcome on a closed Task is 409 rules.closure.already_closed and nothing is written")]
    public async Task AnotherOutcomeOnAClosedTask_Is409()
    {
        (await CloseAsync(ClosureTestRig.TaskA)).Value.Should().NotBeNull();

        var other = await CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request("NotApplicable"));

        other.Refusal!.Status.Should().Be(StatusCodes.Status409Conflict);
        other.Refusal.ErrorCode.Should().Be(ClosureCodes.AlreadyClosed);
        _rig.Writes.Should().ContainSingle();
        _rig.Outcome(ClosureTestRig.TaskA).Should().Be(CompletionOutcomeChoice.Of(ContentCompletionOutcome.Completed));
    }

    [Fact(DisplayName = "409a D2: a failed enqueue keeps the close and answers 503; the same close again retries the enqueue")]
    public async Task FailedEnqueue_KeepsTheClose_AndTheRepeatRetriesIt()
    {
        _rig.FailJobs = true;

        var failed = await CloseAsync(ClosureTestRig.TaskA);

        failed.Refusal!.Status.Should().Be(StatusCodes.Status503ServiceUnavailable);
        failed.Refusal.ErrorCode.Should().Be(ClosureCodes.CompletionNotEnqueued);
        _rig.Status(ClosureTestRig.TaskA).Should().Be(EventStatusCode.Completed, "the close is kept");

        _rig.FailJobs = false;
        var retried = await CloseAsync(ClosureTestRig.TaskA);

        retried.Value!.Repeated.Should().BeTrue();
        retried.Value.Completion.Should().Be(nameof(CompletionRecordState.Enqueued));
        _rig.Submitted.Should().ContainSingle();
        _rig.Writes.Should().ContainSingle();
    }

    // ── Task 409c: the caller's Read/Write on the source Action (uac-r2 route pass K1) ──

    [Theory(DisplayName = "409c must-fire: a source Action the caller cannot change, or whose check faults, is one 403 source_action_not_writable; the right seam is never asked and nothing is written or enqueued")]
    [InlineData("not-writable")]
    [InlineData("fault")]
    public async Task SourceActionNotWritable_Is403_BeforeTheRightSeam_AndNothingIsWritten(string kind)
    {
        if (kind == "fault")
            _rig.FaultingWriteChecks.Add(ClosureTestRig.SourceAction);
        else
            _rig.NotWritable.Add(ClosureTestRig.SourceAction);
        var asked = 0;
        var service = _rig.Service((_, _, _, _, _) => { asked++; return Task.FromResult(ClosureRightCheck.Matches); });

        var result = await CloseAsync(ClosureTestRig.TaskA, service: service);

        result.Refusal!.Status.Should().Be(StatusCodes.Status403Forbidden);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.SourceActionNotWritable);
        result.Refusal.Detail.Should().NotContain(ClosureTestRig.SourceAction.ToString("D"));
        asked.Should().Be(0, "the right seam is asked only after the caller's check on the source Action");
        _rig.WriteChecks.Should().Equal([ClosureTestRig.SourceAction], "no sibling is asked about either");
        NothingWritten();
    }

    [Fact(DisplayName = "409c must-fire: the same close again on a closed Task does not re-run the completion enqueue for a caller who cannot change the source Action")]
    public async Task SameCloseAgain_SourceActionNotWritable_Is403_AndEnqueuesNothingNew()
    {
        (await CloseAsync(ClosureTestRig.TaskA)).Value.Should().NotBeNull();
        var submitted = _rig.Submitted.Count;
        _rig.NotWritable.Add(ClosureTestRig.SourceAction);

        var again = await CloseAsync(ClosureTestRig.TaskA);

        again.Refusal!.ErrorCode.Should().Be(ClosureCodes.SourceActionNotWritable);
        _rig.Submitted.Should().HaveCount(submitted);
        _rig.Writes.Should().ContainSingle("only the first close wrote");
    }

    [Fact(DisplayName = "409c review F1 must-fire: a Task re-pointed to another engine Action between the caller's check and the record records nothing under that Action")]
    public async Task TaskRepointedAfterTheCheck_RecordsNothing()
    {
        var other = _rig.AddOtherAction();
        _rig.RepointAfterWrite = (ClosureTestRig.TaskA, other, ClosureTestRig.MemberA);

        var result = await CloseAsync(ClosureTestRig.TaskA);

        result.Refusal!.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.CompletionRefused, "closing again would not help");
        result.Refusal.ReasonCode.Should().Be(CompletionCodes.StampMismatch);
        _rig.WriteChecks.Should().NotContain(other, "the caller was never asked about the Action the Task was moved to");
        _rig.Claims.Rows.Should().BeEmpty();
        _rig.Submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "405an must-fire: the same close again after a person deleted the Action it recorded is refused with a reason of its own and a text that says what to do; nothing is recorded or evaluated")]
    public async Task SameCloseAgain_ItsActionWasDeleted_IsRefusedWithItsOwnText()
    {
        (await CloseAsync(ClosureTestRig.TaskA)).Value.Should().NotBeNull();
        var (key, claim) = _rig.Claims.Rows.Should().ContainSingle().Subject;
        _rig.Claims.Rows.Clear();
        _rig.Submitted.Clear();
        var outcome = new ActionDeletionOutcome(key, claim.Create.SourceActionId, RunId: null);
        var mark = RunRecorder.DeletionMarkRequest(new ActionDeletionMark(claim.Id, ClosureTestRig.Right, null, [], null, NodaTime.Instant.FromUtc(2027, 1, 16, 9, 0)) { Outcome = outcome },
            ofPeriod: false, Guid.NewGuid()).Target;
        mark["createdby"] = mark["modifiedby"] = new EntityReference("systemuser", ClosureTestRig.Engine);
        _rig.ConfirmRuns[mark.Id] = mark;

        var refusal = (await CloseAsync(ClosureTestRig.TaskA)).Refusal!;

        (refusal.Status, refusal.ErrorCode, refusal.ReasonCode).Should().Be((422, ClosureCodes.CompletionRefused, "rules.completion.deleted_by_person"));
        refusal.Detail.Should().Be(CompletionCodes.DeletedByPersonDetail);
        _rig.Claims.Rows.Should().BeEmpty();
        _rig.Submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "409c must-fire: a Task re-pointed to another engine Action during a REPEAT close, after the caller's check, records nothing under that Action")]
    public async Task RepeatClose_TaskRepointedAfterTheCheck_RecordsNothing()
    {
        var other = _rig.AddOtherAction();
        _rig.FailJobs = true;
        (await CloseAsync(ClosureTestRig.TaskA)).Refusal!.ErrorCode.Should().Be(ClosureCodes.CompletionNotEnqueued);
        _rig.FailJobs = false;
        var claims = _rig.Claims.Rows.Count;
        var service = _rig.Service((_, _, _, _, _) =>
        {
            _rig.Repoint(ClosureTestRig.TaskA, other, ClosureTestRig.MemberA);
            return Task.FromResult(ClosureRightCheck.Matches);
        });

        var again = await service.CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request(), _rig.Caller(), bulk: false, "corr-409", CancellationToken.None);

        again.Refusal!.ErrorCode.Should().Be(ClosureCodes.CompletionRefused);
        again.Refusal.ReasonCode.Should().Be(CompletionCodes.StampMismatch);
        _rig.WriteChecks.Should().NotContain(other);
        _rig.Submitted.Should().BeEmpty();
        _rig.Claims.Rows.Should().HaveCount(claims);
    }

    [Fact(DisplayName = "409c must-not-fire: a refused create (a record number collision) keeps the 503 retry answer, and closing again records the completion")]
    public async Task RefusedCreate_KeepsTheRetryAnswer_AndTheRepeatRecords()
    {
        _rig.Claims.RefuseCreatesWith = "record_number_unavailable";

        var refused = await CloseAsync(ClosureTestRig.TaskA);
        _rig.Claims.RefuseCreatesWith = null;
        var again = await CloseAsync(ClosureTestRig.TaskA);

        refused.Refusal!.Status.Should().Be(StatusCodes.Status503ServiceUnavailable);
        refused.Refusal.ErrorCode.Should().Be(ClosureCodes.CompletionNotEnqueued);
        refused.Refusal.ReasonCode.Should().Be("record_number_unavailable");
        again.Value!.Repeated.Should().BeTrue();
        _rig.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "409c must-not-fire: a completion claim held by a row that is not verified keeps the 503 retry answer: it is the one refusal of the enqueuer an administrator can correct while the Task stays closed")]
    public async Task UnverifiedCompletionHolder_KeepsTheRetryAnswer()
    {
        _rig.Claims.HoldersUnverified = true;
        _rig.FailJobs = true;
        await CloseAsync(ClosureTestRig.TaskA); // the claim is there now
        _rig.FailJobs = false;

        var refusal = (await CloseAsync(ClosureTestRig.TaskA)).Refusal!;

        (refusal.Status, refusal.ErrorCode, refusal.ReasonCode).Should().Be((503, ClosureCodes.CompletionNotEnqueued, "rules.exec.claim_holder_unverified"));
        _rig.Submitted.Should().BeEmpty();
    }

    // ── uac-r2 (2026-12-23): a write that ended without an answer ──

    [Theory(DisplayName = "405b must-fire (uac-r2, 2026-12-23): a write that ends without an answer is 503 close_unconfirmed, which never says the Task was not closed; the same close again closes it once and records its completion once, whether or not the write went through")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AWriteWithNoAnswer_IsUnconfirmed_AndTheRepeatFinishesOnce(bool wentThrough)
    {
        Action noAnswer = () => throw new TimeoutException("the write timed out");
        (_rig.OnWritten, _rig.OnWriting) = (wentThrough ? noAnswer : null, wentThrough ? null : noAnswer);
        var request = ClosureTestRig.Request(completedDate: new DateOnly(2027, 1, 15));

        var refusal = (await CloseAsync(ClosureTestRig.TaskA, request)).Refusal!;

        (refusal.Status, refusal.ErrorCode, refusal.Detail).Should().Be(
            (503, "rules.closure.close_unconfirmed", "We couldn't confirm that the task was closed. Try again; it won't be closed twice."));
        _rig.Status(ClosureTestRig.TaskA).Should().Be(wentThrough ? EventStatusCode.Completed : EventStatusCode.Open);
        _rig.Claims.Rows.Should().BeEmpty();
        _rig.Submitted.Should().BeEmpty();
        (_rig.OnWritten, _rig.OnWriting) = (null, null);

        var again = (await CloseAsync(ClosureTestRig.TaskA, request)).Value!;
        var third = (await CloseAsync(ClosureTestRig.TaskA, request)).Value!;

        (again.Repeated, again.Completion).Should().Be((wentThrough, nameof(CompletionRecordState.Enqueued)));
        third.Repeated.Should().BeTrue();
        _rig.Status(ClosureTestRig.TaskA).Should().Be(EventStatusCode.Completed);
        _rig.Writes.Should().ContainSingle("it is closed once");
        _rig.Claims.Rows.Should().ContainSingle("its completion is recorded once");
        _rig.Submitted.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle("and evaluated once");
    }

    [Fact(DisplayName = "409c must-fire: a Task re-pointed between the caller's check and the write is 409 row_changed and stays open")]
    public async Task TaskRepointedBeforeTheWrite_Is409_AndStaysOpen()
    {
        var other = _rig.AddOtherAction();
        var service = _rig.Service((_, _, _, _, _) =>
        {
            _rig.Repoint(ClosureTestRig.TaskA, other, ClosureTestRig.MemberA);
            return Task.FromResult(ClosureRightCheck.Matches);
        });

        var result = await service.CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request(), _rig.Caller(), bulk: false, "corr-409", CancellationToken.None);

        result.Refusal!.Status.Should().Be(StatusCodes.Status409Conflict);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.RowChanged);
        _rig.Writes.Should().BeEmpty();
        _rig.Submitted.Should().BeEmpty();
        _rig.Status(ClosureTestRig.TaskA).Should().Be(EventStatusCode.Open);
    }

    [Fact(DisplayName = "409c: within one request a refusal on an Action is remembered, an allow never is (a right lost between two items refuses the second)")]
    public async Task OneCaller_RemembersARefusal_NeverAnAllow()
    {
        var caller = _rig.Caller();
        var service = _rig.Service();
        Task<ClosureResult> Close() => service.CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request(), caller, bulk: true, "corr-409", CancellationToken.None);

        (await Close()).Value.Should().NotBeNull();
        _rig.NotWritable.Add(ClosureTestRig.SourceAction);
        (await Close()).Refusal!.ErrorCode.Should().Be(ClosureCodes.SourceActionNotWritable, "the first allow was not remembered");
        var asked = _rig.WriteChecks.Count;
        (await Close()).Refusal!.ErrorCode.Should().Be(ClosureCodes.SourceActionNotWritable);

        _rig.WriteChecks.Should().HaveCount(asked, "the refusal was remembered");
    }

    // ── Decision 3: the cascade ──

    [Fact(DisplayName = "409a D3: a sibling the caller cannot write is 403 rules.closure.sibling_not_writable, naming no sibling, and NOTHING is written")]
    public async Task SiblingNotWritable_Is403_AndNothingIsWritten()
    {
        _rig.NotWritable.Add(ClosureTestRig.SiblingB);

        var result = await CloseAsync(ClosureTestRig.TaskA);

        result.Refusal!.Status.Should().Be(StatusCodes.Status403Forbidden);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.SiblingNotWritable);
        result.Refusal.Detail.Should().NotContain(ClosureTestRig.SiblingB.ToString("D"));
        NothingWritten();
    }

    [Fact(DisplayName = "409a D3: a sibling check that faults or times out refuses (fails closed) and nothing is written")]
    public async Task SiblingCheckFault_FailsClosed()
    {
        _rig.FaultingWriteChecks.Add(ClosureTestRig.SiblingB);

        var result = await CloseAsync(ClosureTestRig.TaskA);

        result.Refusal!.ErrorCode.Should().Be(ClosureCodes.SiblingNotWritable);
        NothingWritten();
    }

    [Fact(DisplayName = "409a D3: the cascade is all-or-nothing: a sibling that changed between the read and the write is 409 and NEITHER row is written")]
    public async Task ChangedSibling_RollsTheWholeCloseBack()
    {
        _rig.ChangeBeforeWrite = ClosureTestRig.SiblingB;

        var result = await CloseAsync(ClosureTestRig.TaskA);

        result.Refusal!.Status.Should().Be(StatusCodes.Status409Conflict);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.RowChanged);
        _rig.Writes.Should().BeEmpty();
        _rig.Status(ClosureTestRig.TaskA).Should().Be(EventStatusCode.Open);
        _rig.Status(ClosureTestRig.SiblingB).Should().Be(EventStatusCode.Open);
        _rig.Submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "409a (ADR-041): a group whose close gate is not Auto leaves the siblings open and says so")]
    public async Task ConfirmGatedGroup_LeavesTheSiblingsOpen()
    {
        _rig.Members[(EventOutcomeTestData.RuleKey, 3, ClosureTestRig.MemberA)] =
            new ClosureMemberRule(ContentCloseMode.Quick, ContentTaskClass.Recommended, RuleClosurePolicy.FirstCompletes, ContentGate.Confirm);

        var result = await CloseAsync(ClosureTestRig.TaskA);

        result.Value!.SiblingsClosed.Should().Be(0);
        result.Value.SiblingsAwaitingConfirmation.Should().Be(1);
        _rig.Status(ClosureTestRig.SiblingB).Should().Be(EventStatusCode.Open);
        _rig.WriteChecks.Should().Equal([ClosureTestRig.SourceAction], "only the source Action (409c); a sibling left for a confirmation is not asked about");
    }

    // ── Design 8.7: close modes ──

    [Theory(DisplayName = "409a design 8.7: a decision member is never quick-closed (400), single or in bulk, and nothing is written")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DecisionMember_Is400(bool bulk)
    {
        _rig.Members[(EventOutcomeTestData.RuleKey, 3, ClosureTestRig.MemberA)] =
            new ClosureMemberRule(ContentCloseMode.Decision, ContentTaskClass.Recommended, RuleClosurePolicy.FirstCompletes, ContentGate.Auto);

        var result = await CloseAsync(ClosureTestRig.TaskA, bulk: bulk);

        result.Refusal!.Status.Should().Be(StatusCodes.Status400BadRequest);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.DecisionMember);
        NothingWritten();
    }

    [Theory(DisplayName = "409c must-not-fire (pins owner decision 2026-12-12): a Confirm-mode member is still quick-closable, block and lone; the later confirm_member refusal is a deliberate edit of this test")]
    [InlineData("block")]
    [InlineData("lone")]
    public async Task ConfirmModeMember_StillQuickCloses(string kind)
    {
        var task = ClosureTestRig.TaskA;
        if (kind == "block")
        {
            _rig.Members[(EventOutcomeTestData.RuleKey, 3, ClosureTestRig.MemberA)] =
                new ClosureMemberRule(ContentCloseMode.Confirm, ContentTaskClass.Recommended, RuleClosurePolicy.FirstCompletes, ContentGate.Auto);
        }
        else
        {
            task = Guid.Parse("40900000-0000-4000-8000-0000000000ab");
            _rig.Rows[task] = ClosureTestRig.RenewalTask(task);
            _rig.LoneRules[(EventOutcomeTestData.RuleKey, 3, ClosureTestRig.RenewalMember)] = new ClosureLoneRule(ContentCloseMode.Confirm, ContentTaskClass.Recommended);
        }

        var result = await CloseAsync(task, bulk: false);

        result.Refusal.Should().BeNull();
        _rig.Writes.Should().NotBeEmpty();
    }

    [Fact(DisplayName = "409a design 8.7: a Mandatory member closed other than Completed needs a confirmation (400); Completed is allowed")]
    public async Task MandatoryMember_OnlyCompletedIsQuick()
    {
        _rig.Members[(EventOutcomeTestData.RuleKey, 3, ClosureTestRig.MemberA)] =
            new ClosureMemberRule(ContentCloseMode.Quick, ContentTaskClass.Mandatory, RuleClosurePolicy.FirstCompletes, ContentGate.Auto);

        var refused = await CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request("NotApplicable"));

        refused.Refusal!.ErrorCode.Should().Be(ClosureCodes.NeedsConfirm);
        NothingWritten();
        (await CloseAsync(ClosureTestRig.TaskA)).Value.Should().NotBeNull();
    }

    [Fact(DisplayName = "409a: a Task whose rule member is not in the applied release is refused (422): how it closes is unknown")]
    public async Task UnknownMember_Is422()
    {
        _rig.Members.Clear();

        var result = await CloseAsync(ClosureTestRig.TaskA);

        result.Refusal!.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.MemberUnknown);
        NothingWritten();
    }

    [Fact(DisplayName = "409a: a row that is not an engine Task is refused (422) and nothing is written; an absent Task is the uniform not-found")]
    public async Task NotAnEngineTask_Is422_AndAbsentIsNotFound()
    {
        var person = Guid.Parse("40900000-0000-4000-8000-0000000000e1");
        _rig.Rows[person] = new Entity(EngineEventColumns.Table, person) { [EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Open) };

        (await CloseAsync(person)).Refusal!.ErrorCode.Should().Be(ClosureCodes.NotEngineTask);
        (await CloseAsync(Guid.Parse("40900000-0000-4000-8000-0000000000ff"))).Refusal!.UniformNotFound.Should().BeTrue();
        NothingWritten();
    }

    [Fact(DisplayName = "409a D4: the close's run id is deterministic over (Task, outcome)")]
    public void RunId_IsDeterministic()
    {
        var completed = CompletionOutcomeChoice.Of(ContentCompletionOutcome.Completed);
        ClosureRunId.For(ClosureTestRig.TaskA, completed).Should().Be(ClosureRunId.For(ClosureTestRig.TaskA, completed));
        ClosureRunId.For(ClosureTestRig.TaskA, completed).Should().NotBe(ClosureRunId.For(ClosureTestRig.TaskA, CompletionOutcomeChoice.ClosedByBlock));
        ClosureRunId.For(ClosureTestRig.TaskA, completed).Should().NotBe(ClosureRunId.For(ClosureTestRig.SiblingB, completed));
    }

    // ── uac-r2 pass 1, F1: the sibling set is bounded by the creator and the source Action, and the target's block id is the engine's ──

    [Fact(DisplayName = "409a F1: a forged row from another creator with the same block, group and Action is never a sibling: not checked, not closed, not counted")]
    public async Task ForgedRowFromAnotherCreator_IsNeverASibling()
    {
        var forged = Guid.Parse("40900000-0000-4000-8000-0000000000f0");
        _rig.Rows[forged] = ClosureTestRig.TaskRow(forged, ClosureTestRig.MemberB, creator: ClosureTestRig.Forger);
        _rig.NotWritable.Add(forged);

        var result = await CloseAsync(ClosureTestRig.TaskA);

        result.Value!.SiblingsClosed.Should().Be(1, "only the engine's own sibling");
        _rig.WriteChecks.Should().Equal([ClosureTestRig.SourceAction, ClosureTestRig.SiblingB], "the forged row is not asked about, so it cannot turn the close into a 403");
        _rig.Status(forged).Should().Be(EventStatusCode.Open);
        _rig.Writes.Single().Select(w => w.Id).Should().NotContain(forged);
    }

    [Fact(DisplayName = "409a F1: a forged row is not counted as awaiting confirmation either")]
    public async Task ForgedRow_IsNotCountedAsAwaitingConfirmation()
    {
        _rig.Members[(EventOutcomeTestData.RuleKey, 3, ClosureTestRig.MemberA)] =
            new ClosureMemberRule(ContentCloseMode.Quick, ContentTaskClass.Recommended, RuleClosurePolicy.FirstCompletes, ContentGate.Confirm);
        var forged = Guid.Parse("40900000-0000-4000-8000-0000000000f0");
        _rig.Rows[forged] = ClosureTestRig.TaskRow(forged, ClosureTestRig.MemberB, creator: ClosureTestRig.Forger);

        var result = await CloseAsync(ClosureTestRig.TaskA);

        result.Value!.SiblingsAwaitingConfirmation.Should().Be(1, "SiblingB only");
    }

    [Fact(DisplayName = "409a F1: a row of the same creator and block under another source Action is never a sibling")]
    public async Task RowUnderAnotherAction_IsNeverASibling()
    {
        var other = Guid.Parse("40900000-0000-4000-8000-0000000000f2");
        var row = ClosureTestRig.TaskRow(other, ClosureTestRig.MemberB);
        row[EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, Guid.Parse("40900000-0000-4000-8000-000000000199"));
        _rig.Rows[other] = row;

        var result = await CloseAsync(ClosureTestRig.TaskA);

        result.Value!.SiblingsClosed.Should().Be(1);
        _rig.Status(other).Should().Be(EventStatusCode.Open);
    }

    [Fact(DisplayName = "409a F1: a target whose block id is not the engine's key for its Action and rule is refused (422) before any sibling read; nothing written")]
    public async Task ForgedTargetBlockId_IsRefused()
    {
        _rig.Rows[ClosureTestRig.TaskA] = ClosureTestRig.TaskRow(ClosureTestRig.TaskA, ClosureTestRig.MemberA, block: "block-renewal-1");

        var result = await CloseAsync(ClosureTestRig.TaskA);

        result.Refusal!.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.BlockMismatch);
        _rig.BlockReads.Should().Be(0);
        NothingWritten();
    }

    [Fact(DisplayName = "409a F1: a block with more candidates than any engine block is refused (422), never truncated; nothing written")]
    public async Task OversizedBlock_IsRefused()
    {
        for (var i = 0; i < ClosureService.MaxBlockCandidates; i++)
        {
            var id = Guid.NewGuid();
            _rig.Rows[id] = ClosureTestRig.TaskRow(id, ClosureTestRig.MemberB);
        }

        var result = await CloseAsync(ClosureTestRig.TaskA);

        result.Refusal!.ErrorCode.Should().Be(ClosureCodes.BlockMismatch);
        NothingWritten();
    }

    [Theory(DisplayName = "409a K2: exactly one of the member key and the block id is refused (422); nothing written")]
    [InlineData(true, ClosureCodes.StampMismatch)] // 409a K3: with no member key the intent key is no CreateTask intent of the Action, refused first
    [InlineData(false, ClosureCodes.BlockMismatch)]
    public async Task HalfMarkedBlockMember_IsRefused(bool dropMember, string code)
    {
        _rig.Rows[ClosureTestRig.TaskA].Attributes.Remove(dropMember ? EngineEventColumns.MemberKey : EngineEventColumns.BlockId);
        _rig.Rows[ClosureTestRig.TaskA].Sealed();

        var result = await CloseAsync(ClosureTestRig.TaskA);

        result.Refusal!.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        result.Refusal.ErrorCode.Should().Be(code);
        NothingWritten();
    }

    // ── uac-r2 409a K3: the engine stamps are writer-only on BFF paths only (a person can PATCH them natively) ──

    [Fact(DisplayName = "409a K3 must-fire: a Task whose sprk_sourceaction was natively re-pointed at another engine Action is 422 stamp_mismatch; nothing asked, written or enqueued")]
    public async Task TaskRepointedAtAnotherEngineAction_Is422()
    {
        var other = Guid.Parse("40900000-0000-4000-8000-000000000199");
        _rig.Rows[other] = EventOutcomeTestData.EngineRow(other, (ClosureService.CreatedByColumn, new EntityReference("systemuser", ClosureTestRig.Engine)));
        _rig.Rows[ClosureTestRig.TaskA][EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, other);
        var asked = 0;

        var result = await CloseAsync(ClosureTestRig.TaskA, service: _rig.Service((_, _, _, _, _) =>
        {
            asked++;
            return Task.FromResult(ClosureRightCheck.Matches);
        }));

        result.Refusal!.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.StampMismatch);
        asked.Should().Be(0, "the right seam is never asked about an Action the Task was not created under");
        _rig.BlockReads.Should().Be(0);
        NothingWritten();
    }

    // ── Task 405b: the source Action was deleted ──

    private void EmptyTheSourceAction() => _rig.Rows[ClosureTestRig.TaskA].Attributes.Remove(EngineEventColumns.SourceAction);

    private void SourceActionDeleted(ClosureResult result)
    {
        (result.Refusal!.Status, result.Refusal.ErrorCode).Should().Be((422, ClosureCodes.SourceActionDeleted));
        result.Refusal.Detail.Should().Be("This task no longer names the Action it came from (deleted or removed). It can't be closed any more; someone who may delete records can delete it.");
        NothingWritten();
    }

    [Fact(DisplayName = "409a K3, 405b must-fire: a Task whose source Action does not exist any more after the caller's check is 422 source_action_deleted; nothing written")]
    public async Task TaskWhoseSourceActionIsGone_Is422()
    {
        _rig.Rows.TryRemove(ClosureTestRig.SourceAction, out _);

        SourceActionDeleted(await CloseAsync(ClosureTestRig.TaskA));
    }

    [Theory(DisplayName = "405b must-fire: a Task whose source Action is empty and whose other stamps are the engine's is 422 source_action_deleted, from its own row alone; nothing written")]
    [InlineData("open")]
    [InlineData("filed under another Action since")]
    [InlineData("filed under its own right since")]
    [InlineData("already closed")]
    public async Task EmptySourceAction_OnTheEnginesOwnTask_IsDeleted(string how)
    {
        if (how == "already closed")
            (await CloseAsync(ClosureTestRig.TaskA)).Refusal.Should().BeNull();
        if (how == "filed under another Action since")
            _rig.Rows[ClosureTestRig.TaskA][EngineEventCreator.RegardingEventColumn] = new EntityReference(EngineEventColumns.Table, _rig.AddOtherAction());
        if (how == "filed under its own right since")
        {
            var task = _rig.Rows[ClosureTestRig.TaskA];
            task[EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", task.GetAttributeValue<EntityReference>(EngineEventColumns.EngineRight).Id);
        }

        EmptyTheSourceAction();
        var (writes, submitted, asked) = (_rig.Writes.Count, _rig.Submitted.Count, 0);
        _rig.WriteChecks.Clear();

        var result = await CloseAsync(ClosureTestRig.TaskA, service: _rig.Service((_, _, _, _, _) =>
        {
            asked++;
            return Task.FromResult(ClosureRightCheck.Matches);
        }));

        (result.Refusal!.Status, result.Refusal.ErrorCode).Should().Be((422, ClosureCodes.SourceActionDeleted));
        asked.Should().Be(0);
        _rig.WriteChecks.Should().BeEmpty("no other row is asked about");
        (_rig.Writes.Count, _rig.Submitted.Count).Should().Be((writes, submitted));
    }

    [Theory(DisplayName = "405b must-NOT-fire: an empty source Action on a row that does not carry the engine's other stamps keeps no_source_action; nothing written")]
    [InlineData("person-created")]
    [InlineData("created-for-a-person")]
    [InlineData("on-behalf")]
    [InlineData("no-member-key")]
    [InlineData("no-intent-key")]
    [InlineData("rule-version")]
    [InlineData("no-application-identity")]
    public async Task EmptySourceAction_OnAnotherRow_IsNotDeleted(string how)
    {
        EmptyTheSourceAction();
        var row = _rig.Rows[ClosureTestRig.TaskA];
        switch (how)
        {
            case "person-created":
                row[ClosureService.CreatedByColumn] = new EntityReference("systemuser", ClosureTestRig.Forger);
                break;
            case "created-for-a-person":
                row[RecordCreatorPersonColumn.LogicalName] = new EntityReference("systemuser", ClosureTestRig.Forger);
                break;
            case "on-behalf":
                row[EngineTaskOrigin.CreatedOnBehalfByColumn] = new EntityReference("systemuser", ClosureTestRig.Forger);
                break;
            case "no-member-key":
                row.Attributes.Remove(EngineEventColumns.MemberKey);
                break;
            case "no-intent-key":
                row.Attributes.Remove(EngineEventColumns.IntentKey);
                break;
            case "rule-version":
                row[EngineEventColumns.RuleVersion] = "v3";
                break;
            default:
                _rig.Dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Guid.Empty);
                break;
        }

        (await CloseAsync(ClosureTestRig.TaskA)).Refusal!.ErrorCode.Should().Be(ClosureCodes.NoSourceAction);
        NothingWritten();
    }

    [Fact(DisplayName = "405b must-NOT-fire: a wrong stamp keeps stamp_mismatch, also when the Action it names does not exist")]
    public async Task WrongStamp_WithTheActionGone_StaysAMismatch()
    {
        _rig.Rows.TryRemove(ClosureTestRig.SourceAction, out _);
        _rig.Rows[ClosureTestRig.TaskA][EngineEventColumns.MemberKey] = ClosureTestRig.MemberB;

        (await CloseAsync(ClosureTestRig.TaskA)).Refusal!.ErrorCode.Should().Be(ClosureCodes.StampMismatch);
        NothingWritten();
    }

    [Theory(DisplayName = "405b must-NOT-fire: a read that faults, of the Action or of the application's own identity, is the retryable 503, never source_action_deleted")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FaultedRead_IsRetryable(bool ofTheAction)
    {
        if (ofTheAction)
        {
            _rig.FaultingReads.Add(ClosureTestRig.SourceAction);
        }
        else
        {
            EmptyTheSourceAction();
            _rig.Dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("the read timed out"));
        }

        var refusal = (await CloseAsync(ClosureTestRig.TaskA)).Refusal!;

        (refusal.Status, refusal.ErrorCode).Should().Be((503, ClosureCodes.Unavailable));
        NothingWritten();
    }

    [Theory(DisplayName = "409a K3 must-NOT-fire (coordinator correction): a Task under a person-recorded source Action (a person's create, on someone's behalf, or the application's own; no engine stamp, its right the link people set) still closes with its block")]
    [InlineData("person")]
    [InlineData("on-behalf")]
    [InlineData("application")]
    public async Task TaskUnderAPersonRecordedAction_StillCloses(string how)
    {
        var action = _rig.PersonsAction();
        switch (how)
        {
            case "person":
                action[ClosureService.CreatedByColumn] = new EntityReference("systemuser", ClosureTestRig.Forger);
                break;
            case "on-behalf":
                action[EngineTaskOrigin.CreatedOnBehalfByColumn] = new EntityReference("systemuser", ClosureTestRig.Forger);
                break;
            default:
                break;
        }

        var result = await CloseAsync(ClosureTestRig.TaskA);

        result.Refusal.Should().BeNull();
        result.Value!.SiblingsClosed.Should().Be(1);
        result.Value.Completion.Should().Be(nameof(CompletionRecordState.Enqueued), "the enqueue asks the same rule and records the completion too");
        _rig.Status(ClosureTestRig.TaskA).Should().Be(EventStatusCode.Completed);
        _rig.Status(ClosureTestRig.SiblingB).Should().Be(EventStatusCode.Closed);
    }

    [Theory(DisplayName = "409a K3 must-fire: a stamped Task a person created, or whose intent key is not its member's under its Action, is 422 stamp_mismatch")]
    [InlineData("person-created")]
    [InlineData("member-changed")]
    [InlineData("rule-changed")]
    public async Task TaskTheEngineDidNotCreateAsStamped_Is422(string how)
    {
        var row = _rig.Rows[ClosureTestRig.TaskA];
        switch (how)
        {
            case "person-created":
                row[ClosureService.CreatedByColumn] = new EntityReference("systemuser", ClosureTestRig.Forger);
                break;
            case "member-changed":
                row[EngineEventColumns.MemberKey] = ClosureTestRig.MemberB;
                break;
            default:
                row[EngineEventColumns.RuleKey] = "US-TM-OTHER";
                break;
        }

        var result = await CloseAsync(ClosureTestRig.TaskA);

        result.Refusal!.ErrorCode.Should().Be(ClosureCodes.StampMismatch);
        NothingWritten();
    }

    [Fact(DisplayName = "409a K3 must-fire: a Task the BFF created app-only FOR a person (createdby the app, sprk_createdbyperson set) is 422 stamp_mismatch; nothing written")]
    public async Task TaskTheAppCreatedForAPerson_Is422()
    {
        // uac-r2 finding: Office quick-create, the chat create and the child-records POST create sprk_event as the application for a person;
        // that person could patch the stamps and the computable intent key natively. The field-secured creator-person column says whose row it is.
        _rig.Rows[ClosureTestRig.TaskA][RecordCreatorPersonColumn.LogicalName] = new EntityReference("systemuser", ClosureTestRig.Forger);

        var result = await CloseAsync(ClosureTestRig.TaskA);

        result.Refusal!.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.StampMismatch);
        NothingWritten();
    }

    [Fact(DisplayName = "409a K3: the close and the enqueue read sprk_createdbyperson (an unread column would let a person's row through)")]
    public void TheTaskColumns_IncludeTheCreatorPerson() =>
        EngineTaskOrigin.TaskColumns.Should().Contain(RecordCreatorPersonColumn.LogicalName);

    [Fact(DisplayName = "409a K3 must-fire: a row whose block id (and member key) was natively changed to join the block is never closed by a sibling's completion")]
    public async Task RowNativelyJoinedToTheBlock_IsNeverClosed()
    {
        // Two engine rows of the same Action and creator from ANOTHER rule's block, re-marked natively: block id, group and member key set to
        // this block's; the intent key stays the one each was created with.
        var joined = Guid.Parse("40900000-0000-4000-8000-0000000000f3");
        var renamed = Guid.Parse("40900000-0000-4000-8000-0000000000f4");
        _rig.Rows[joined] = ClosureTestRig.TaskRow(joined, "ext1", intentKey: ClosureTestRig.IntentKeyOf("ext1", ruleKey: "US-TM-OTHER"));
        _rig.Rows[renamed] = ClosureTestRig.TaskRow(renamed, ClosureTestRig.MemberB, intentKey: ClosureTestRig.IntentKeyOf(ClosureTestRig.MemberB, ruleKey: "US-TM-OTHER"));

        var result = await CloseAsync(ClosureTestRig.TaskA);

        result.Value!.SiblingsClosed.Should().Be(1, "only the sibling the plan names");
        result.Value.SiblingsNotClosed.Should().Be(2);
        result.Value.SiblingsNotClosedCode.Should().Be(ClosureCodes.SiblingNotInPlan);
        _rig.Writes.Single().Select(w => w.Id).Should().Equal(ClosureTestRig.TaskA, ClosureTestRig.SiblingB);
        _rig.Status(joined).Should().Be(EventStatusCode.Open);
        _rig.Status(renamed).Should().Be(EventStatusCode.Open);
        _rig.WriteChecks.Should().Equal([ClosureTestRig.SourceAction, ClosureTestRig.SiblingB], "a row the plan does not name is not even asked about");
    }

    [Fact(DisplayName = "409a K3 must-fire: a sibling whose member key is not in the stored block plan is never closed; the Task closes and the sibling is reported")]
    public async Task SiblingNotInThePlan_IsNeverClosed()
    {
        _rig.PlanMembers.RemoveAll(m => m.Member == ClosureTestRig.MemberB);

        var result = await CloseAsync(ClosureTestRig.TaskA);

        result.Value!.SiblingsClosed.Should().Be(0);
        result.Value.SiblingsNotClosed.Should().Be(1);
        result.Value.SiblingsNotClosedCode.Should().Be(ClosureCodes.SiblingNotInPlan);
        _rig.Writes.Single().Select(w => w.Id).Should().Equal(ClosureTestRig.TaskA);
        _rig.Status(ClosureTestRig.SiblingB).Should().Be(EventStatusCode.Open);
        _rig.Submitted.Should().ContainSingle("the Task's own close still records its completion");
    }

    [Theory(DisplayName = "409a K3: with no stored plan (it did not fit, the run is gone, or the run does not plan the Task) only the Task closes; the siblings are reported, never guessed")]
    [InlineData("not-stored")]
    [InlineData("no-run")]
    [InlineData("no-run-id")]
    [InlineData("target-not-planned")]
    public async Task NoStoredPlan_ClosesTheTaskAlone(string how)
    {
        switch (how)
        {
            case "not-stored":
                _rig.PlanStored = false;
                break;
            case "no-run":
                _rig.RunExists = false;
                break;
            case "no-run-id":
                _rig.Rows[ClosureTestRig.TaskA].Attributes.Remove(EngineEventColumns.RunId);
                break;
            default:
                _rig.PlanMembers.RemoveAll(m => m.Member == ClosureTestRig.MemberA);
                break;
        }

        var result = await CloseAsync(ClosureTestRig.TaskA);

        result.Value!.SiblingsClosed.Should().Be(0);
        result.Value.SiblingsNotClosed.Should().Be(1);
        result.Value.SiblingsNotClosedCode.Should().Be(ClosureCodes.BlockPlanUnavailable);
        _rig.Writes.Single().Select(w => w.Id).Should().Equal(ClosureTestRig.TaskA);
        _rig.Status(ClosureTestRig.SiblingB).Should().Be(EventStatusCode.Open);
    }

    [Theory(DisplayName = "409a K3: a run row that is not intact, not this Action's and right's run, or whose plan does not match its hash is 422 block_plan_untrusted; nothing written")]
    [InlineData("foreign-created")]
    [InlineData("foreign-modified")]
    [InlineData("hash")]
    [InlineData("another-right")]
    public async Task UntrustedRun_Is422_AndNothingIsWritten(string how)
    {
        var request = ClosureTestRig.Request();
        switch (how)
        {
            case "foreign-created":
                _rig.RunCreator = ClosureTestRig.Forger;
                break;
            case "foreign-modified":
                _rig.RunModifier = ClosureTestRig.Forger;
                break;
            case "hash":
                _rig.PlanHashOverride = "sha256:" + new string('b', 64);
                break;
            default:
                // The Task, its sibling, its Action and the request agree on another right than the run's (task 408b B1: any disagreement is refused earlier).
                var other = Guid.Parse("40900000-0000-4000-8000-0000000000f9");
                request = request with { RightId = other };
                foreach (var id in new[] { ClosureTestRig.TaskA, ClosureTestRig.SiblingB, ClosureTestRig.SourceAction })
                    _rig.Rows[id][EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, other);
                foreach (var id in new[] { ClosureTestRig.TaskA, ClosureTestRig.SiblingB, ClosureTestRig.SourceAction })
                    _rig.Rows[id].Sealed();
                break;
        }

        var result = await CloseAsync(ClosureTestRig.TaskA, request);

        result.Refusal!.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.BlockPlanUntrusted);
        NothingWritten();
    }

    [Fact(DisplayName = "409a K3 must-not-fire: an untampered block close reads the run once and closes the planned sibling, reporting none left open")]
    public async Task UntamperedBlockClose_StillCloses()
    {
        var result = await CloseAsync(ClosureTestRig.TaskA);

        result.Value!.SiblingsClosed.Should().Be(1);
        result.Value.SiblingsNotClosed.Should().Be(0);
        result.Value.SiblingsNotClosedCode.Should().BeNull();
        _rig.RunReads.Should().Be(1);
        _rig.Status(ClosureTestRig.SiblingB).Should().Be(EventStatusCode.Closed);
    }

    [Fact(DisplayName = "409a K3 must-not-fire: a Task that closes alone (its own group) closes and reports nothing left open; task 405h: the stored plan is read once, to see that it names no other member")]
    public async Task LoneTask_Closes()
    {
        var lone = Guid.Parse("40900000-0000-4000-8000-0000000000a9");
        _rig.Rows[lone] = _rig.LoneTask(lone);

        var result = await CloseAsync(lone);

        result.Value!.SiblingsClosed.Should().Be(0);
        result.Value.SiblingsNotClosed.Should().Be(0);
        _rig.RunReads.Should().Be(1);
        _rig.Status(lone).Should().Be(EventStatusCode.Completed);
    }

    // ── uac-r2 ruling on lone members: a member key and no block id closes alone only when the release says it is no block member ──

    [Fact(DisplayName = "409a lone member must-fire: a real block member whose sprk_blockid was natively blanked is 422 block_mismatch; nothing written")]
    public async Task BlockMemberWithItsBlockIdBlanked_Is422BlockMismatch()
    {
        _rig.Rows[ClosureTestRig.TaskA].Attributes.Remove(EngineEventColumns.BlockId);
        _rig.Rows[ClosureTestRig.TaskA].Sealed();

        var result = await CloseAsync(ClosureTestRig.TaskA);

        result.Refusal!.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.BlockMismatch);
        NothingWritten();
        _rig.Status(ClosureTestRig.SiblingB).Should().Be(EventStatusCode.Open);
    }

    [Fact(DisplayName = "409a lone member must-fire: a member key with no block id whose rule the release does not hold is 422 block_mismatch (the release says nothing)")]
    public async Task LoneMemberOfARuleTheReleaseDoesNotHold_Is422BlockMismatch()
    {
        var renewal = Guid.Parse("40900000-0000-4000-8000-0000000000aa");
        _rig.Rows[renewal] = ClosureTestRig.RenewalTask(renewal);
        _rig.RulesHeld.Clear();

        var result = await CloseAsync(renewal);

        result.Refusal!.ErrorCode.Should().Be(ClosureCodes.BlockMismatch);
        NothingWritten();
    }

    [Fact(DisplayName = "409a lone member must-not-fire: a CycleSchedule renewal Task (member key, no block id, no block member in the release) closes alone and its completion is recorded")]
    public async Task CycleScheduleRenewalTask_ClosesAloneAndRecordsItsCompletion()
    {
        var renewal = Guid.Parse("40900000-0000-4000-8000-0000000000aa");
        _rig.Rows[renewal] = ClosureTestRig.RenewalTask(renewal);

        var result = await CloseAsync(renewal);

        result.Refusal.Should().BeNull();
        result.Value!.SiblingsClosed.Should().Be(0);
        result.Value.SiblingsNotClosed.Should().Be(0);
        result.Value.Completion.Should().Be(nameof(CompletionRecordState.Enqueued));
        _rig.Status(renewal).Should().Be(EventStatusCode.Completed);
        _rig.Status(ClosureTestRig.SiblingB).Should().Be(EventStatusCode.Open, "a lone member names no siblings");
        _rig.BlockReads.Should().Be(0);
        _rig.RunReads.Should().Be(0);
    }

    // ── uac-r2 ruling on lone members' close mode: the CycleSchedule's close mode and class at the Task's own version ──

    private static readonly Guid Renewal = Guid.Parse("40900000-0000-4000-8000-0000000000ab");

    [Theory(DisplayName = "409a lone member must-fire: a Decision-mode CycleSchedule Task is refused decision_member (as a block decision member), single and bulk; nothing written")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DecisionModeLoneMember_IsRefused(bool bulk)
    {
        _rig.Rows[Renewal] = ClosureTestRig.RenewalTask(Renewal);
        _rig.LoneRules[(EventOutcomeTestData.RuleKey, 3, ClosureTestRig.RenewalMember)] = new ClosureLoneRule(ContentCloseMode.Decision, ContentTaskClass.Recommended);

        var result = await CloseAsync(Renewal, bulk: bulk);

        result.Refusal!.ErrorCode.Should().Be(ClosureCodes.DecisionMember);
        NothingWritten();
    }

    [Theory(DisplayName = "409a lone member must-fire: a Mandatory CycleSchedule Task closed any way but Completed is refused needs_confirm (as a block member); nothing written")]
    [InlineData("NotApplicable")] // the renewal Task type's other catalog outcome (an outcome outside the catalog is refused first, 400)
    public async Task MandatoryLoneMember_NotCompleted_IsRefused(string outcome)
    {
        _rig.Rows[Renewal] = ClosureTestRig.RenewalTask(Renewal);
        _rig.LoneRules[(EventOutcomeTestData.RuleKey, 3, ClosureTestRig.RenewalMember)] = new ClosureLoneRule(ContentCloseMode.Quick, ContentTaskClass.Mandatory);

        var result = await CloseAsync(Renewal, ClosureTestRig.Request(outcome));

        result.Refusal!.ErrorCode.Should().Be(ClosureCodes.NeedsConfirm);
        NothingWritten();
    }

    [Fact(DisplayName = "409a lone member must-not-fire: a Mandatory CycleSchedule Task closed as Completed closes alone")]
    public async Task MandatoryLoneMember_Completed_Closes()
    {
        _rig.Rows[Renewal] = ClosureTestRig.RenewalTask(Renewal);
        _rig.LoneRules[(EventOutcomeTestData.RuleKey, 3, ClosureTestRig.RenewalMember)] = new ClosureLoneRule(ContentCloseMode.Quick, ContentTaskClass.Mandatory);

        var result = await CloseAsync(Renewal);

        result.Refusal.Should().BeNull();
        _rig.Status(Renewal).Should().Be(EventStatusCode.Completed);
    }

    [Fact(DisplayName = "409a lone member must-fire: no answer from the release (no CycleSchedule entry for the member) is 422 member_unknown; nothing written")]
    public async Task LoneMemberWithNoReleaseAnswer_Is422()
    {
        _rig.Rows[Renewal] = ClosureTestRig.RenewalTask(Renewal);
        _rig.LoneRules.Clear();

        var result = await CloseAsync(Renewal);

        result.Refusal!.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.MemberUnknown);
        NothingWritten();
    }

    [Fact(DisplayName = "409a lone member: held versions that disagree answer at the Task's OWN version (its intent key's), never the stamped later one")]
    public async Task DisagreeingVersions_UseTheTasksOwnVersion()
    {
        // Created at version 3 (its intent key), restamped to 4 by a recalculation; the release holds both, v3 Quick and v4 Decision.
        _rig.Rows[Renewal] = ClosureTestRig.RenewalTask(Renewal);
        _rig.Rows[Renewal][EngineEventColumns.RuleVersion] = "4";
        _rig.Rows[Renewal].Sealed();
        _rig.RulesHeld.Add((EventOutcomeTestData.RuleKey, 4));
        _rig.LoneRules[(EventOutcomeTestData.RuleKey, 4, ClosureTestRig.RenewalMember)] = new ClosureLoneRule(ContentCloseMode.Decision, ContentTaskClass.Recommended);

        var result = await CloseAsync(Renewal);

        result.Refusal.Should().BeNull("version 3, the Task's own, is Quick");
        _rig.Status(Renewal).Should().Be(EventStatusCode.Completed);
    }

    [Fact(DisplayName = "409a lone member must-fire: when the Task's own version is not held (only a later one is), the close is 422 member_unknown")]
    public async Task OwnVersionNotHeld_Is422()
    {
        _rig.Rows[Renewal] = ClosureTestRig.RenewalTask(Renewal);
        _rig.Rows[Renewal][EngineEventColumns.RuleVersion] = "4";
        _rig.Rows[Renewal].Sealed();
        _rig.RulesHeld.Clear();
        _rig.RulesHeld.Add((EventOutcomeTestData.RuleKey, 4));
        _rig.LoneRules.Clear();
        _rig.LoneRules[(EventOutcomeTestData.RuleKey, 4, ClosureTestRig.RenewalMember)] = new ClosureLoneRule(ContentCloseMode.Quick, ContentTaskClass.Recommended);

        var result = await CloseAsync(Renewal);

        result.Refusal!.ErrorCode.Should().Be(ClosureCodes.MemberUnknown);
        NothingWritten();
    }

    // ── uac-r2 pass 1, F2: dates and faults ──

    [Fact(DisplayName = "409a F2: a completion date before 1900-01-01 or before the Task was created is 400; the creation day's local eve is accepted")]
    public async Task CompletionBeforeTheTask_Is400()
    {
        (await CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request(completedDate: new DateOnly(1899, 12, 31)))).Refusal!.ErrorCode
            .Should().Be(ClosureCodes.CompletionBeforeTask);
        (await CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request(completedDate: new DateOnly(2026, 12, 31)))).Refusal!.ErrorCode
            .Should().Be(ClosureCodes.CompletionBeforeTask, "created 2027-01-02 UTC");
        NothingWritten();

        (await CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request(completedDate: new DateOnly(2027, 1, 1)))).Value
            .Should().NotBeNull("a caller west of UTC can be on 2027-01-01 when the Task is created at 09:00 UTC on 2027-01-02");
    }

    [Fact(DisplayName = "409a F2: a thrown fault reading the Task answers 503 rules.closure.unavailable (not a 500) and nothing is written")]
    public async Task FaultReadingTheTask_Is503()
    {
        _rig.FaultingReads.Add(ClosureTestRig.TaskA);

        var result = await CloseAsync(ClosureTestRig.TaskA);

        result.Refusal!.Status.Should().Be(StatusCodes.Status503ServiceUnavailable);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.Unavailable);
        _rig.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "409a F2: a thrown fault reading the siblings answers 503 and nothing is written")]
    public async Task FaultReadingTheSiblings_Is503()
    {
        _rig.FailBlockReads = true;

        var result = await CloseAsync(ClosureTestRig.TaskA);

        result.Refusal!.ErrorCode.Should().Be(ClosureCodes.Unavailable);
        NothingWritten();
    }

    [Fact(DisplayName = "409a K4: a sibling deleted between the read and the write is 409 rules.closure.row_changed and neither row is written")]
    public async Task SiblingDeletedMidClose_Is409()
    {
        _rig.DeleteBeforeWrite = ClosureTestRig.SiblingB;

        var result = await CloseAsync(ClosureTestRig.TaskA);

        result.Refusal!.Status.Should().Be(StatusCodes.Status409Conflict);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.RowChanged);
        _rig.Writes.Should().BeEmpty();
        _rig.Status(ClosureTestRig.TaskA).Should().Be(EventStatusCode.Open);
    }

    // ── uac-r2 pass 2, F1: a repeat close records the completion under the STORED close date ──

    [Fact(DisplayName = "409a pass 2 F1: Completed on 01-05, the enqueue fails before the claim; a retry with no date records under 01-05, and a retry naming 01-10 is 409")]
    public async Task CompletedRetry_UsesTheStoredDate_AndRefusesAnother()
    {
        _rig.Claims.FailCreates = true;
        var first = await CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request(completedDate: new DateOnly(2027, 1, 5)));
        first.Refusal!.ErrorCode.Should().Be(ClosureCodes.CompletionNotEnqueued);
        _rig.Claims.Rows.Should().BeEmpty("the outage came before the completion Action existed");
        _rig.Claims.FailCreates = false;

        var other = await CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request(completedDate: new DateOnly(2027, 1, 10)));
        other.Refusal!.Status.Should().Be(StatusCodes.Status409Conflict);
        other.Refusal.ErrorCode.Should().Be(ClosureCodes.CompletedDateMismatch);
        other.Refusal.Detail.Should().Be("This Task is already closed, with another completion date. This attempt changed nothing.");
        _rig.Claims.Rows.Should().BeEmpty("a retry naming another date records nothing");

        var retry = await CloseAsync(ClosureTestRig.TaskA);

        retry.Value!.Repeated.Should().BeTrue();
        retry.Value.Completion.Should().Be(nameof(CompletionRecordState.Enqueued));
        _rig.Claims.Rows.Should().ContainSingle().Which.Value.Create.Columns[EngineEventColumns.BaseDate]
            .Should().Be("2027-01-05", "the stored completed date, not the retry's today (2027-01-20)");
        _rig.Writes.Should().ContainSingle("the retry writes nothing");
    }

    [Fact(DisplayName = "409a pass 2 F1: a non-Completed close stores its date in the outcome's provenance; a repeat reads it back, and another date is 409")]
    public async Task NonCompletedRetry_ReadsTheDateFromProvenance()
    {
        (await CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request("NotApplicable", new DateOnly(2027, 1, 6)))).Value.Should().NotBeNull();
        _rig.Rows[ClosureTestRig.TaskA].GetAttributeValue<string>(EngineEventColumns.FieldProvenance).Should().Contain("\"closedOn\":\"2027-01-06\"");
        ClosureService.StoredCloseDate(_rig.Rows[ClosureTestRig.TaskA], EventStatusCode.Closed).Should().Be(new DateOnly(2027, 1, 6));

        (await CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request("NotApplicable", new DateOnly(2027, 1, 7)))).Refusal!.ErrorCode
            .Should().Be(ClosureCodes.CompletedDateMismatch);
        (await CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request("NotApplicable"))).Value!.Repeated.Should().BeTrue();
        (await CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request("NotApplicable", new DateOnly(2027, 1, 6)))).Value!.Repeated.Should().BeTrue();
        _rig.Writes.Should().ContainSingle();
    }

    [Fact(DisplayName = "409a pass 2 F1: a closed Task whose close date cannot be read refuses a repeat (409) rather than guess a date")]
    public async Task RepeatWithNoStoredDate_IsRefused()
    {
        (await CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request("NotApplicable"))).Value.Should().NotBeNull();
        _rig.Rows[ClosureTestRig.TaskA].Attributes.Remove(EngineEventColumns.FieldProvenance);

        (await CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request("NotApplicable"))).Refusal!.ErrorCode
            .Should().Be(ClosureCodes.CompletedDateMismatch);
    }

    // ── uac-r2 pass 2, K2: the source Action is sprk_sourceaction only ──

    [Fact(DisplayName = "409a pass 2 K2: a Task filed under its own Action only by its regarding lookup is 422 no_source_action (405b: that Action exists, so it is never source_action_deleted); nothing read past it, nothing written")]
    public async Task OnlyARegardingAction_Is422()
    {
        var row = _rig.Rows[ClosureTestRig.TaskA];
        row.Attributes.Remove(EngineEventColumns.SourceAction);
        row[EngineEventCreator.RegardingEventColumn] = new EntityReference(EngineEventColumns.Table, ClosureTestRig.SourceAction);
        var asked = 0;

        var result = await CloseAsync(ClosureTestRig.TaskA, service: _rig.Service((_, _, _, _, _) =>
        {
            asked++;
            return Task.FromResult(ClosureRightCheck.Matches);
        }));

        result.Refusal!.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.NoSourceAction);
        asked.Should().Be(0);
        NothingWritten();
    }

    // ── uac-r2 pass 2, K4 (optional): the 1900 floor holds on a row with no createdon ──

    [Fact(DisplayName = "409a pass 2 K4: a date before 1900-01-01 is 400 on a row with no createdon too")]
    public async Task FloorHolds_WithoutCreatedOn()
    {
        _rig.Rows[ClosureTestRig.TaskA].Attributes.Remove(ClosureService.CreatedOnColumn);

        (await CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request(completedDate: new DateOnly(1899, 12, 31)))).Refusal!.ErrorCode
            .Should().Be(ClosureCodes.CompletionBeforeTask);
        NothingWritten();
    }

    [Fact(DisplayName = "409a: the bulk cap defaults to 200")]
    public void BulkCap_DefaultsTo200() => new ClosureOptions().BulkCap.Should().Be(200);

    private void NothingWritten()
    {
        _rig.Writes.Should().BeEmpty();
        _rig.Status(ClosureTestRig.TaskA).Should().Be(EventStatusCode.Open);
        _rig.Status(ClosureTestRig.SiblingB).Should().Be(EventStatusCode.Open);
        _rig.Claims.Rows.Should().BeEmpty();
        _rig.Submitted.Should().BeEmpty();
    }
}
