using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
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
        _rig.WriteChecks.Should().Equal([ClosureTestRig.SiblingB], "the caller's Write is asked for every sibling the close writes");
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

    [Fact(DisplayName = "409a B2: with the production right source every close is 503 rules.closure.unavailable, and nothing is written or enqueued")]
    public async Task ProductionRightSource_Is503_BeforeAnyWrite()
    {
        var result = await CloseAsync(ClosureTestRig.TaskA, service: _rig.ProductionService());

        result.Refusal!.Status.Should().Be(StatusCodes.Status503ServiceUnavailable);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.Unavailable);
        NothingWritten();
    }

    [Fact(DisplayName = "409a B2: a right that is not the Task's Action's is the uniform not-found, and the seam is asked for the Task's source Action")]
    public async Task MismatchedRight_IsTheUniformNotFound()
    {
        var asked = new List<(Guid Action, Guid Right)>();
        var result = await CloseAsync(ClosureTestRig.TaskA, service: _rig.Service((action, right, _) =>
        {
            asked.Add((action, right));
            return Task.FromResult(ActionRightCheck.Mismatch);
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
        _rig.WriteChecks.Should().BeEmpty();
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
