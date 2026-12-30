using System.Collections.Concurrent;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;

/// <summary>
/// spaarke-rules-engine-r1 task 402: the executor's loop (declared order), atomic claims (each intent once, under concurrency and retry),
/// gates (settings and callers only tighten), partial state and compensation. The claim store is an in-memory alternate key (the real one is
/// the <c>sprk_event_intentkey</c> key through the one server create: <c>RecordCreationServicePipelineSeamTests.EngineCreate</c>).
/// </summary>
public sealed class PlanExecutorTests
{
    private static readonly Guid Action = Guid.Parse("40200000-0000-4000-8000-000000000001");
    private static readonly Guid RunA = Guid.Parse("40200000-0000-4000-8000-0000000000a1");
    private static readonly Guid RunB = Guid.Parse("40200000-0000-4000-8000-0000000000b1");

    private readonly ClaimStore _store = new();

    // ── Task 404 (owner 2026-12-10: Tasks follow Assigned To): only a rule Task the CreateTask handler applies is a Task ─────

    [Fact]
    public void AssignedTo_IsDecidedForARuleTask_AndNeverForAnActionAClaimOrAHeldItem()
    {
        var request = Request(Plan(Task("a")), RunA);
        var columns = new Dictionary<string, object?>();

        PlanExecutor.ClaimOf(request, Task("a"), ContentGate.Auto, OutcomeApplyMode.Apply, columns, GateSettings.None, decidedOn: null).IsTask
            .Should().BeTrue("a PlanEventKind.Task the CreateTask handler applies is a Task");
        PlanExecutor.ClaimOf(request, Task("a") with { EventKind = PlanEventKind.SystemAction }, ContentGate.Auto, OutcomeApplyMode.Apply, columns, GateSettings.None, decidedOn: null).IsTask
            .Should().BeFalse("a SystemAction row is an Action: unassigned");
        PlanExecutor.ClaimOf(request, Task("a", ContentGate.Confirm), ContentGate.Confirm, mode: null, columns, GateSettings.None, decidedOn: null).IsTask
            .Should().BeFalse("a held item is no Task until a person confirms it");
        PlanExecutor.ClaimOf(request, Task("a", ContentGate.Manual), ContentGate.Manual, mode: null, columns, GateSettings.None, decidedOn: null).IsTask.Should().BeFalse();
        PlanExecutor.ClaimOf(request, Other(IntentKind.Notify, "n"), ContentGate.Auto, OutcomeApplyMode.Apply, columns, GateSettings.None, decidedOn: null).IsTask
            .Should().BeFalse("another kind's claim row is not a Task");
    }

    // ── Task 421: the Task's assignee role map rides on its create, the settings override first ─────────────────

    [Fact]
    public void AssigneeRoles_RideOnARuleTaskOnly_AndTheSettingsOverrideWins()
    {
        var request = Request(Plan(Task("a")), RunA);
        var columns = new Dictionary<string, object?>();
        var mapped = Task("a") with { Assignees = new RuleTaskAssignees { AssignedTo = RuleAssigneeRole.AssignedAttorney1, AssignedTo1 = RuleAssigneeRole.AssignedParalegal1 } };
        var byType = new GateSettings
        {
            Assignees = new TaskAssigneeSettings
            {
                ByTaskType = new Dictionary<string, TaskAssigneeCodes>(StringComparer.Ordinal) { ["PAT.RESP.OA"] = new("assignedToExternal", null, null) },
                ByRuleKey = new Dictionary<string, TaskAssigneeCodes>(StringComparer.Ordinal) { ["US-PAT-OA-NONFINAL"] = new(null, null, "assignedAttorney2") },
            },
        };
        var byRule = new GateSettings
        {
            Assignees = new TaskAssigneeSettings
            {
                ByRuleKey = new Dictionary<string, TaskAssigneeCodes>(StringComparer.Ordinal) { ["US-PAT-OA-NONFINAL"] = new(null, null, "assignedAttorney2") },
            },
        };

        PlanExecutor.ClaimOf(request, mapped, ContentGate.Auto, OutcomeApplyMode.Apply, columns, GateSettings.None, decidedOn: null).AssigneeRoles
            .Should().Be(new TaskAssigneeCodes("assignedAttorney1", "assignedParalegal1", null), "the rule's map, in its schema spelling");
        PlanExecutor.ClaimOf(request, mapped, ContentGate.Auto, OutcomeApplyMode.Apply, columns, byType, decidedOn: null).AssigneeRoles
            .Should().Be(new TaskAssigneeCodes("assignedToExternal", null, null), "a Task type override replaces the whole map, before a rule override");
        PlanExecutor.ClaimOf(request, mapped, ContentGate.Auto, OutcomeApplyMode.Apply, columns, byRule, decidedOn: null).AssigneeRoles
            .Should().Be(new TaskAssigneeCodes(null, null, "assignedAttorney2"));
        PlanExecutor.ClaimOf(request, Task("a"), ContentGate.Auto, OutcomeApplyMode.Apply, columns, GateSettings.None, decidedOn: null).AssigneeRoles.Should().BeNull("an unmapped rule Task is task 404");

        PlanExecutor.ClaimOf(request, mapped with { EventKind = PlanEventKind.SystemAction }, ContentGate.Auto, OutcomeApplyMode.Apply, columns, byType, decidedOn: null).AssigneeRoles
            .Should().BeNull("a SystemAction is never assigned");
        PlanExecutor.ClaimOf(request, mapped with { Gate = ContentGate.Confirm }, ContentGate.Confirm, mode: null, columns, byType, decidedOn: null).AssigneeRoles
            .Should().BeNull("a held item is no Task until a person confirms it");
        PlanExecutor.ClaimOf(request, Other(IntentKind.Notify, "n"), ContentGate.Auto, OutcomeApplyMode.Apply, columns, byType, decidedOn: null).AssigneeRoles.Should().BeNull();
    }

    [Fact]
    public async Task AssigneeRoles_TheExecutorPassesItsRunSettings_ToTheCreate()
    {
        var handler = new RecordingHandler(IntentKind.CreateTask);
        var settings = new GateSettings
        {
            Assignees = new TaskAssigneeSettings
            {
                ByTaskType = new Dictionary<string, TaskAssigneeCodes>(StringComparer.Ordinal) { ["PAT.RESP.OA"] = new("assignedParalegal2", null, null) },
            },
        };

        var result = await Executor(handler, settings).ExecuteAsync(Request(Plan(Task("a")), RunA), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed);
        _store.Rows.Values.Should().ContainSingle().Which.Create.AssigneeRoles.Should().Be(new TaskAssigneeCodes("assignedParalegal2", null, null));
    }

    // ── Atomic claims ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TwoRunsOfOnePlan_Concurrently_CreateEachTaskExactlyOnce_AndApplyEachOnce()
    {
        var handler = new RecordingHandler(IntentKind.CreateTask);
        var plan = Plan(Task("a"), Task("b"), Task("c"));

        var results = await System.Threading.Tasks.Task.WhenAll(
            Enumerable.Range(0, 8).Select(i => Executor(handler).ExecuteAsync(Request(plan, RunOf(i)), CancellationToken.None)));

        results.Should().OnlyContain(r => r.State == PlanExecutionState.Executed);
        _store.Rows.Should().HaveCount(3, "one row per intent, whoever races (FR-17)");
        handler.Applied.GroupBy(id => id).Should().OnlyContain(g => g.Count() == 1,
            "a claim held by ANOTHER run is already applied, never applied again");
    }

    [Fact]
    public async Task DuplicateDeliveriesOfOneRun_Concurrently_CreateEachTaskExactlyOnce_AndNeverCompensateEachOther()
    {
        // Every delivery of a run carries the same run id (task 401's deterministic id): the production race.
        var handler = new RecordingHandler(IntentKind.CreateTask);
        var plan = Plan(Task("a"), Task("b"), Task("c"));

        var results = await System.Threading.Tasks.Task.WhenAll(
            Enumerable.Range(0, 8).Select(_ => Executor(handler).ExecuteAsync(Request(plan, RunA), CancellationToken.None)));

        results.Should().OnlyContain(r => r.State == PlanExecutionState.Executed);
        _store.Rows.Should().HaveCount(3, "one row per intent (FR-17)");
        _store.Creates.Should().Be(3);
        handler.Compensated.Should().BeEmpty();
    }

    [Fact]
    public async Task AResumingDeliveryWhoseHandlerFaults_NeitherCompensatesNorReleasesTheOtherDeliverysClaim()
    {
        var handler = new RecordingHandler(IntentKind.CreateTask) { FaultOn = "a" };
        _store.Seed(IdOf("a"), RunA);

        var result = await Executor(handler).ExecuteAsync(Request(Plan(Task("a")), RunA), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Failed);
        result.Code.Should().Be(ExecutorCodes.HandlerFault);
        handler.Compensated.Should().BeEmpty("the claim and its effect belong to the delivery that created it");
        _store.Rows.Should().ContainKey(IdOf("a"));
    }

    [Fact]
    public async Task ARetryAfterAHandlerFault_ResumesFromTheFailedIntent_AndNoRowIsCreatedTwice()
    {
        var handler = new RecordingHandler(IntentKind.CreateTask) { FaultOn = "b" };
        var plan = Plan(Task("a"), Task("b"), Task("c"));

        var first = await Executor(handler).ExecuteAsync(Request(plan, RunA), CancellationToken.None);

        first.State.Should().Be(PlanExecutionState.Failed);
        first.Code.Should().Be(ExecutorCodes.HandlerFault);
        first.Intents!.Select(i => i.State).Should().Equal("Applied", "Failed", "NotReached");
        handler.Compensated.Should().Equal(IdOf("b"));
        _store.Rows.Keys.Should().BeEquivalentTo([IdOf("a")], "the failed intent's claim was released; the applied one kept");

        handler.FaultOn = null;
        var retry = await Executor(handler).ExecuteAsync(Request(plan, RunA), CancellationToken.None);

        retry.State.Should().Be(PlanExecutionState.Executed);
        _store.Rows.Should().HaveCount(3);
        _store.Creates.Should().Be(3 + 1, "a, then b (released), then on retry b and c; a's claim was held");
    }

    [Fact]
    public async Task AClaimHeldByThisRun_IsResumed_AndAClaimOfAnotherRunIsAlreadyApplied()
    {
        var handler = new RecordingHandler(IntentKind.CreateTask);
        _store.Seed(IdOf("a"), RunA);
        _store.Seed(IdOf("b"), RunB);

        var result = await Executor(handler).ExecuteAsync(Request(Plan(Task("a"), Task("b")), RunA), CancellationToken.None);

        result.Intents!.Select(i => i.State).Should().Equal("Applied", "AlreadyApplied");
        handler.Applied.Should().Equal(IdOf("a"));
        _store.Creates.Should().Be(0);
    }

    // ── Task 405c: a held claim whose row is gone when it is read (a person may delete a Task at any moment) ─────────

    [Theory(DisplayName = "405c must-fire: the claim is held and its row is gone when read: a claim fault, nothing applied under it; the redelivery creates the Task")]
    [InlineData(false, ContentGate.Auto, "Applied")]
    [InlineData(true, ContentGate.Auto, "Applied")]
    [InlineData(false, ContentGate.Confirm, "AwaitingConfirmation")]
    [InlineData(true, ContentGate.Manual, "ReviewItem")]
    public async Task AHolderThatIsGone_IsAClaimFault_AndTheRedeliveryCreatesTheTask(bool ownClaim, ContentGate gate, string afterTheRetry)
    {
        var handler = new RecordingHandler(IntentKind.CreateTask);
        var plan = Plan(Task("a", gate), Task("b"));
        _store.Seed(IdOf("a"), ownClaim ? RunA : RunB);
        _store.DeletedOnceHeld = IdOf("a");

        var first = await Executor(handler).ExecuteAsync(Request(plan, RunA), CancellationToken.None);

        first.State.Should().Be(PlanExecutionState.Failed);
        first.Code.Should().Be(ExecutorCodes.ClaimFault);
        first.Intents!.Select(i => (i.State, i.Code)).Should().Equal(("Failed", ExecutorCodes.ClaimFault), ("NotReached", (string?)null));
        first.Intents![0].EventId.Should().BeNull("a row that is gone is never reported as the intent's");
        handler.Applied.Should().BeEmpty();
        handler.Compensated.Should().BeEmpty();
        _store.Rows.Should().BeEmpty();

        var retry = await Executor(handler).ExecuteAsync(Request(plan, RunA), CancellationToken.None);

        retry.State.Should().Be(PlanExecutionState.Executed);
        retry.Intents!.Select(i => i.State).Should().Equal(afterTheRetry, "Applied");
        _store.Rows[IdOf("a")].Run.Should().Be(RunA);
        _store.Creates.Should().Be(2);
    }

    [Fact(DisplayName = "405c must-fire: the same on the final delivery is still owed: the rest of the plan runs, the execution fails with the claim fault, and a re-drive creates the Task")]
    public async Task AHolderThatIsGone_OnTheFinalDelivery_IsStillOwed()
    {
        var handler = new RecordingHandler(IntentKind.CreateTask);
        var plan = Plan(Task("a"), Task("b"));
        _store.Seed(IdOf("a"), RunB);
        _store.DeletedOnceHeld = IdOf("a");

        var final = await Executor(handler).ExecuteAsync(Request(plan, RunA) with { FinalDelivery = true }, CancellationToken.None);

        final.State.Should().Be(PlanExecutionState.Failed);
        final.Code.Should().Be(ExecutorCodes.ClaimFault);
        final.Intents!.Select(i => (i.State, i.Code)).Should().Equal(("Failed", ExecutorCodes.ClaimFault), ("Applied", (string?)null));
        final.Intents![0].EventId.Should().BeNull();
        handler.Applied.Should().Equal(IdOf("b"));

        var redrive = await Executor(handler).ExecuteAsync(Request(plan, RunA), CancellationToken.None);

        redrive.State.Should().Be(PlanExecutionState.Executed);
        redrive.Intents!.Select(i => i.State).Should().Equal("Applied", "Applied");
        _store.Rows[IdOf("a")].Run.Should().Be(RunA);
    }

    [Fact(DisplayName = "405c must-fire: a renewal claim whose row is gone on the final delivery holds back its period's Tasks; IP is not asked and the rest of the plan runs")]
    public async Task ARenewalHolderThatIsGone_OnTheFinalDelivery_HoldsBackItsPeriod()
    {
        var renewal = Confirming();
        _store.Seed(Raise().IntentId, RunB);
        _store.DeletedOnceHeld = Raise().IntentId;

        var final = await Executor(GateSettings.None, new RecordingHandler(IntentKind.CreateTask), renewal)
            .ExecuteAsync(Request(Plan(Raise(), Record(), Open("due"), Task("b")), RunA) with { FinalDelivery = true }, CancellationToken.None);

        final.State.Should().Be(PlanExecutionState.Failed);
        final.Code.Should().Be(ExecutorCodes.ClaimFault);
        final.Intents!.Select(i => i.State).Should().Equal("Failed", "NotReached", "NotReached", "Applied");
        renewal.Applied.Should().BeEmpty();
        _store.Rows.Keys.Should().Equal(IdOf("b"));
    }

    [Theory(DisplayName = "405c must-not-fire: a holder that exists is AlreadyApplied with its id, on an ordinary and on the final delivery")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AHolderThatExists_IsAlreadyApplied(bool finalDelivery)
    {
        _store.Seed(IdOf("a"), RunB);

        var result = await Executor(new RecordingHandler(IntentKind.CreateTask))
            .ExecuteAsync(Request(Plan(Task("a")), RunA) with { FinalDelivery = finalDelivery }, CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Single().Should().Match<IntentOutcome>(o => o.State == "AlreadyApplied" && o.EventId == _store.Rows[IdOf("a")].Id);
    }

    // ── Gates ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(ContentGate.Auto, true, "Applied", (int)EngineConfirmationState.AutoCreated, (int)EngineConfidenceBand.Green, "Apply")]
    [InlineData(ContentGate.Confirm, true, "AwaitingConfirmation", (int)EngineConfirmationState.Pending, (int)EngineConfidenceBand.Yellow, null)]
    [InlineData(ContentGate.Manual, true, "ReviewItem", (int)EngineConfirmationState.Pending, (int)EngineConfidenceBand.Red, null)]
    [InlineData(ContentGate.Draft, true, "Drafted", (int)EngineConfirmationState.Pending, (int)EngineConfidenceBand.Yellow, "Draft")]
    [InlineData(ContentGate.Draft, false, "AwaitingConfirmation", (int)EngineConfirmationState.Pending, (int)EngineConfidenceBand.Yellow, null)]
    public async Task EachGate_ClaimsItsRow_AndAppliesOnlyWhatTheGateAllows(
        ContentGate gate, bool canDraft, string state, int confirmation, int band, string? mode)
    {
        var handler = new RecordingHandler(IntentKind.CreateTask) { CanDraft = canDraft };

        var result = await Executor(handler).ExecuteAsync(Request(Plan(Task("a", gate)), RunA), CancellationToken.None);

        result.Intents!.Single().State.Should().Be(state);
        var row = _store.Rows[IdOf("a")];
        ((int)row.Create.Confirmation).Should().Be(confirmation);
        ((int)row.Create.Band).Should().Be(band);
        handler.Modes.Should().Equal(mode is null ? [] : [Enum.Parse<OutcomeApplyMode>(mode)], "a Confirm or Manual gate applies nothing until a person acts");
        if (mode is null)
            row.Create.Columns.Should().NotContainKey(PlanExecutor.DescriptionColumn, "no Task exists until it is confirmed (ADR-041): the row is the held item")
                .And.ContainKey(PlanExecutor.NameColumn).WhoseValue.Should().BeOfType<string>().Which.Should().StartWith(gate == ContentGate.Manual ? "Review: " : "Confirm: ");
        else
            row.Create.Columns[PlanExecutor.DescriptionColumn].Should().Be("handler text");
    }

    [Fact]
    public void Settings_Tighten_AndNeitherSettingsNorACaller_Loosen()
    {
        var auto = Task("a", ContentGate.Auto);
        var confirm = Task("b", ContentGate.Confirm);
        var tighter = new GateSettings { ByRuleKey = new Dictionary<string, ContentGate> { [auto.Rule.RuleKey] = ContentGate.Confirm } };
        var looser = new GateSettings { ByKind = new Dictionary<IntentKind, ContentGate> { [IntentKind.CreateTask] = ContentGate.Auto } };

        GatePolicy.Effective(auto, tighter).Should().Be(ContentGate.Confirm, "settings may lower Auto to Confirm");
        GatePolicy.Effective(confirm, looser).Should().Be(ContentGate.Confirm, "settings never loosen a rule's gate");
        GatePolicy.Effective(Task("c", ContentGate.Manual), GateSettings.None, requested: ContentGate.Auto).Should().Be(ContentGate.Manual,
            "a caller never loosens a rule's gate");
        GatePolicy.Effective(auto, GateSettings.None, requested: ContentGate.Draft).Should().Be(ContentGate.Draft);
        GatePolicy.Effective(auto, GateSettings.None, requested: (ContentGate)99).Should().Be(ContentGate.Manual, "an undefined gate fails closed");
    }

    [Fact]
    public async Task ASettingThatTightensAutoToConfirm_HoldsTheTaskForConfirmation()
    {
        var handler = new RecordingHandler(IntentKind.CreateTask);
        var intent = Task("a", ContentGate.Auto);
        var settings = new GateSettings { ByRuleKey = new Dictionary<string, ContentGate> { [intent.Rule.RuleKey] = ContentGate.Confirm } };

        var result = await Executor(handler, settings).ExecuteAsync(Request(Plan(intent), RunA), CancellationToken.None);

        result.Intents!.Single().Should().Match<IntentOutcome>(o => o.Gate == "Confirm" && o.State == "AwaitingConfirmation");
        handler.Modes.Should().BeEmpty();
    }

    // ── Task 405c: a Task planned closed is claimed closed, or not at all ───────────────────────────────────────

    [Fact(DisplayName = "405c must-fire: a Task planned closed is claimed closed on the day of the decision, never on the plan's, and carries no assignee, not even a customer's override")]
    public async Task ATaskPlannedClosed_IsClaimedClosed_AndUnassigned()
    {
        var plan = Plan(Raise(), Record(), Open("due"), Task("b"));
        var settings = new GateSettings
        {
            Assignees = new TaskAssigneeSettings
            {
                ByTaskType = new Dictionary<string, TaskAssigneeCodes>(StringComparer.Ordinal) { ["PAT.RESP.OA"] = new("assignedParalegal2", null, null) },
            },
        };

        var result = await Executor(settings, new RecordingHandler(IntentKind.CreateTask), Confirming()).ExecuteAsync(Request(plan, RunA), CancellationToken.None);

        result.Intents!.Select(i => i.State).Should().Equal("Applied", "Applied", "NotChosen", "Applied");
        var closed = _store.Rows[IdOf(RecordMember)].Create;
        closed.Closed.Should().Be(new EngineEventClosed(ContentCompletionOutcome.Abandoned, DecidedOn));
        closed.Closed!.ClosedOn.Should().Be(DateOnly.FromDateTime(DecidedOn)).And.NotBe(plan.AsOf.ToDateOnly(), "the test's premise");
        closed.IsTask.Should().BeTrue();
        closed.AssigneeRoles.Should().BeNull();
        var open = _store.Rows[IdOf("b")].Create;
        open.Closed.Should().BeNull("must not fire: an ordinary Task is created open");
        open.AssigneeRoles.Should().NotBeNull();
    }

    [Theory(DisplayName = "405ap must-fire: a period stands abandoned and the answer has no moment of the decision, or one that is not in UTC: no record and no Task, the run is tried again, and on the last delivery the period is still owed while the rest runs; with the moment the retry makes the record")]
    [InlineData("none", false)]
    [InlineData("none", true)]
    [InlineData("not in UTC", false)]
    public async Task AnAbandonmentWithoutItsMoment_GivesNeitherSide(string moment, bool finalDelivery)
    {
        var plan = Plan(Raise(), Record(), Open("due"), Task("b"));
        var unsaid = new RecordingHandler(IntentKind.RaiseRenewal)
        {
            Answer = OutcomeApplyResult.Done with
            {
                PeriodStanding = IpRenewalPeriodStanding.StandingAbandoned,
                DecidedOn = moment == "none" ? null : DateTime.SpecifyKind(DecidedOn, DateTimeKind.Unspecified),
            },
        };

        var result = await Executor(GateSettings.None, new RecordingHandler(IntentKind.CreateTask), unsaid)
            .ExecuteAsync(Request(plan, RunA) with { FinalDelivery = finalDelivery }, CancellationToken.None);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.PeriodDecisionMomentMissing));
        result.Intents![1].Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.Failed) && i.Code == ExecutorCodes.PeriodDecisionMomentMissing);
        _store.Rows.Keys.Should().Equal(finalDelivery ? [Raise().IntentId, IdOf("b")] : [Raise().IntentId]);

        (await Executor(GateSettings.None, new RecordingHandler(IntentKind.CreateTask), Confirming()).ExecuteAsync(Request(plan, RunA), CancellationToken.None))
            .State.Should().Be(PlanExecutionState.Executed);
        _store.Rows.Keys.Should().BeEquivalentTo(Raise().IntentId, IdOf(RecordMember), IdOf("b"));
    }

    [Theory(DisplayName = "405c must-fire: a Task planned closed whose gate a customer tightened is refused, listed once with its rule and period, and nothing is written (a held item would be open work)")]
    [InlineData(ContentGate.Confirm)]
    [InlineData(ContentGate.Manual)]
    [InlineData(ContentGate.Draft)]
    public async Task ATaskPlannedClosed_IsNeverHeld(ContentGate gate)
    {
        var handler = new RecordingHandler(IntentKind.CreateTask) { CanDraft = true };

        // The gate of the rule's Tasks, the record among them; the period is raised and confirmed.
        var result = await Executor(GateSettings.None, handler, Confirming())
            .ExecuteAsync(Request(Plan(Raise(), Record() with { Gate = gate }, Open("due") with { Gate = gate }), RunA), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents![1].Should().Match<IntentOutcome>(o => o.State == nameof(IntentState.Refused) && o.Code == ExecutorCodes.ClosedRecordHeld);
        result.Reviews.Should().Equal(new RunDiagnostic(
            RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, Rule().RuleKey, "period:1", Code: ExecutorCodes.ClosedRecordHeld));
        _store.Rows.Keys.Should().Equal(Raise().IntentId);
        handler.Modes.Should().BeEmpty();
    }

    [Theory(DisplayName = "405c must-fire: a plan that holds one side of a renewal period without the other is refused before anything is applied, also when it was stored before the mark existed")]
    [InlineData("record, stored before the mark")]
    [InlineData("record")]
    [InlineData("record with another period's open Task")]
    [InlineData("record with another rule's open Task")]
    [InlineData("record with an unmarked due Task")]
    [InlineData("record that names no period")]
    [InlineData("open Task")]
    public async Task ALoneAlternative_IsRefused(string what)
    {
        PlanIntent[] tasks = what switch
        {
            "record, stored before the mark" => [Record() with { Alternative = null }],
            "record" => [Record()],
            "record with another period's open Task" => [Record(), Task("period:2/due") with { Alternative = PlanAlternative.OpenTasks }],
            "record with another rule's open Task" => [Record(), Task("period:1/due", rule: Rule() with { RuleKey = "US-OTHER" }) with { Alternative = PlanAlternative.OpenTasks }],
            "record with an unmarked due Task" => [Record(), Task("period:1/due")],
            "record that names no period" => [Task("a") with { ClosedOutcome = ContentCompletionOutcome.Abandoned }, Open("due")],
            _ => [Open("due")],
        };
        var renewal = Confirming();

        var result = await Executor(GateSettings.None, new RecordingHandler(IntentKind.CreateTask), renewal)
            .ExecuteAsync(Request(Plan([Task("b"), Raise(), .. tasks]), RunA), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Failed);
        result.Code.Should().Be(ExecutorCodes.AlternativeMissing);
        result.Intents![2].Should().Match<IntentOutcome>(o => o.State == nameof(IntentState.Failed) && o.Code == ExecutorCodes.AlternativeMissing);
        _store.Rows.Should().BeEmpty("nothing was claimed, not even the intents before it");
        renewal.Applied.Should().BeEmpty();
    }

    [Fact(DisplayName = "405c: a plan stored before the closed outcome existed loads and executes as before: its Task is created open")]
    public async Task APlanStoredWithoutTheField_ExecutesAsBefore()
    {
        var task = Task("a");
        task = task with { DueDate = new LocalDate(2027, 3, 1), Trace = task.Trace with { Steps = [new TraceStep { Operator = "anchor", Value = new LocalDate(2026, 12, 1) }] } };
        var json = System.Text.Encoding.UTF8.GetString(PlanJson.Canonical(Plan(task)));
        json.Should().NotContain("closedOutcome", "an open Task's stored form is unchanged");

        var result = await Executor(new RecordingHandler(IntentKind.CreateTask)).ExecuteAsync(Request(PlanJson.Parse(json), RunA), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed);
        _store.Rows[IdOf("a")].Create.Closed.Should().BeNull();
    }

    // ── Handlers: closed registry, not built yet, unknown ───────────────────────────────────────────────────────

    [Fact]
    public async Task AKindWithNoHandlerYet_IsHeld_NothingIsWritten_AndThePlanGoesOn()
    {
        var handler = new RecordingHandler(IntentKind.CreateTask);
        var plan = Plan(Task("a"), Other(IntentKind.Notify, "n"), Task("c"));

        var result = await Executor(handler).ExecuteAsync(Request(plan, RunA), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Select(i => i.State).Should().Equal("Applied", "HeldNoHandler", "Applied");
        result.Intents![1].Code.Should().Be(ExecutorCodes.HandlerNotAvailable);
        _store.Rows.Should().HaveCount(2);
    }

    [Fact]
    public async Task AKindOutsideTheClosedSet_FailsTheRun_AndTheRestIsNotReached()
    {
        var registry = new OutcomeHandlerRegistry([], [IntentKind.Notify]);
        var executor = RenewalGuards.Executor(registry, _store);

        var result = await executor.ExecuteAsync(Request(Plan(Other(IntentKind.Notify, "n"), Task("b")), RunA), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Failed);
        result.Code.Should().Be(ExecutorCodes.UnknownKind);
        result.Intents!.Select(i => i.State).Should().Equal("NotReached", "Failed");
        _store.Rows.Should().BeEmpty("the plan is refused before any intent is applied");
    }

    [Fact]
    public void TheRegistry_RefusesTwoHandlersForOneKind_AndAHandlerOutsideTheSet()
    {
        var twice = () => new OutcomeHandlerRegistry([new RecordingHandler(IntentKind.CreateTask), new RecordingHandler(IntentKind.CreateTask)]);
        twice.Should().Throw<InvalidOperationException>();
        var outside = () => new OutcomeHandlerRegistry([new RecordingHandler(IntentKind.CreateTask)], [IntentKind.Notify]);
        outside.Should().Throw<InvalidOperationException>();
    }

    // ── Partial state: a refusal goes on, a claim fault stops ───────────────────────────────────────────────────

    [Fact]
    public async Task ARefusedClaim_IsRecorded_AndThePlanGoesOn()
    {
        _store.RefuseKey = IdOf("a");
        var result = await Executor(new RecordingHandler(IntentKind.CreateTask)).ExecuteAsync(Request(Plan(Task("a"), Task("b")), RunA), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Select(i => (i.State, i.Code)).Should().Equal(("Refused", "record_creation.denied"), ("Applied", (string?)null));
    }

    [Fact]
    public async Task AClaimTheServerCreateCouldNotDecide_IsAFault_NeverARefusal()
    {
        _store.UnavailableKey = IdOf("a");
        var result = await Executor(new RecordingHandler(IntentKind.CreateTask)).ExecuteAsync(Request(Plan(Task("a"), Task("b")), RunA), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Failed, "a check that faulted is retried");
        result.Code.Should().Be(ExecutorCodes.ClaimFault);
        result.Intents!.Select(i => i.State).Should().Equal("Failed", "NotReached");
    }

    [Fact]
    public async Task AClaimFault_StopsTheRunForARetry_WithWhatWasDoneKept()
    {
        _store.FaultKey = IdOf("b");
        var result = await Executor(new RecordingHandler(IntentKind.CreateTask)).ExecuteAsync(Request(Plan(Task("a"), Task("b"), Task("c")), RunA), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Failed);
        result.Code.Should().Be(ExecutorCodes.ClaimFault);
        result.Intents!.Select(i => i.State).Should().Equal("Applied", "Failed", "NotReached");
        _store.Rows.Keys.Should().BeEquivalentTo([IdOf("a")]);
    }

    // ── The claim row: stamps, the rule tier's warning (task 213) ───────────────────────────────────────────────

    [Fact]
    public async Task TheClaimRow_IsStampedFromThePlan_AndADraftRuleCarriesItsWarning()
    {
        var reference = new PlanRuleReference { RuleKey = "US-PAT-OA", Version = 7, ContentHash = "sha256:" + new string('b', 64), Assurance = ContentAssurance.MigratedDraft };
        var verified = Task("v");

        await Executor(new RecordingHandler(IntentKind.CreateTask)).ExecuteAsync(Request(Plan(Task("a", rule: reference), verified), RunA), CancellationToken.None);

        var row = _store.Rows[IdOf("a", reference)].Create;
        row.SourceActionId.Should().Be(Action);
        row.Stamp.Should().Be(new EngineEventStamp("US-PAT-OA", "7", "2027.Q1-full-draft", reference.ContentHash) { EngineVersion = "engine-1", CalendarVersion = "USPTO 2027.1" });
        row.MemberKey.Should().Be("a");
        row.Columns[PlanExecutor.DescriptionColumn].Should().BeOfType<string>().Which.Should().StartWith(AssuranceText.NotVerified)
            .And.EndWith("handler text", "the handler's own description is kept after the warning");
        _store.Rows[IdOf("v")].Create.Columns[PlanExecutor.DescriptionColumn].Should().Be("handler text", "a rule with no draft tier carries no warning");
    }

    [Fact]
    public void ACalendarStampThatWouldNotFit_IsLeftOff_NeverMadeUnwritable()
    {
        PlanExecutor.CalendarStampOf(["USPTO 2027.1", "EPO 2027.1"]).Should().Be("USPTO 2027.1;EPO 2027.1");
        PlanExecutor.CalendarStampOf(Enumerable.Repeat("CALENDAR 2027.1", 5).ToList()).Should().BeNull();
        PlanExecutor.CalendarStampOf([]).Should().BeNull();
    }

    // ── Codes fit sprk_processingjob.sprk_errorcode (50) ───────────────────────────────────────────────────────

    [Fact]
    public void EveryExecutorCode_FitsTheRunErrorCodeColumn()
    {
        string[] codes = [.. ExecutorCodes.All, RecordCreationService.EngineClaimHeldCode, RecordCreationService.EngineOriginRefusedCode, "rules.exec.fault"];
        codes.Should().OnlyContain(c => c.Length > 0 && c.Length <= 50, "sprk_processingjob.sprk_errorcode holds 50 characters");
        codes.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void TheRunRecord_KeepsTheHeldIntents_WhenItMustTrim()
    {
        var many = Enumerable.Range(0, 400).Select(i => new IntentOutcome("sha256:" + i.ToString("D64"), "CreateTask", "Auto", "Applied", null, Guid.NewGuid()))
            .Append(new IntentOutcome("sha256:" + new string('f', 64), "Notify", "Auto", "HeldNoHandler", ExecutorCodes.HandlerNotAvailable)).ToList();
        var state = new RulesRunState { RunId = RunA, Execution = new RunExecution("Executed", null, many) };

        var json = state.Serialize();

        json.Length.Should().BeLessThanOrEqualTo(RulesRunState.MaxLength);
        var read = RulesRunState.TryParse(json)!;
        read.Execution!.IntentsTruncated.Should().BeTrue();
        read.Execution.Intents.Should().ContainSingle().Which.State.Should().Be("HeldNoHandler");
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────────────────────

    private const string RecordMember = "period:1/do-not-pay";

    private PlanExecutor Executor(GateSettings settings, params IOutcomeHandler[] handlers) =>
        RenewalGuards.Executor(new OutcomeHandlerRegistry(handlers), _store, settings);

    /// <summary>A RaiseRenewal stand-in that answers as W3 does when W5 confirms the abandonment; W5's own answer is in <c>DoNotRenewExecutionTests</c>.</summary>
    private static RecordingHandler Confirming() =>
        new(IntentKind.RaiseRenewal) { Answer = OutcomeApplyResult.Done with { PeriodStanding = IpRenewalPeriodStanding.StandingAbandoned, DecidedOn = DecidedOn } };

    /// <summary>When the period was decided, as IP says it.</summary>
    private static readonly DateTime DecidedOn = new(2026, 5, 3, 23, 59, 59, DateTimeKind.Utc);

    private static CreateTaskIntent Record() =>
        Task(RecordMember) with { ClosedOutcome = ContentCompletionOutcome.Abandoned, Alternative = PlanAlternative.DoNotPayRecord };

    private static CreateTaskIntent Open(string task) => Task("period:1/" + task) with { Alternative = PlanAlternative.OpenTasks };

    private static RaiseRenewalIntent Raise() => new()
    {
        IntentId = IntentId.Compute(Action.ToString("D"), Rule(), IntentKind.RaiseRenewal, "period:1"),
        MemberKey = "period:1",
        Gate = ContentGate.Auto,
        Trace = Trace(Rule()),
        PeriodNumber = 1,
        PeriodKind = ParametersCyclePeriodKind.Maintenance,
        BasisDate = new LocalDate(2023, 6, 13),
        BasisDateKind = "GRANT",
        DueDate = new LocalDate(2026, 12, 14),
    };

    // ── Stored plans of another build (tests/fixtures/rules-plans) ──

    [Theory(DisplayName = "A plan whose only new content is a diagnostic kind is executed: every Task of its block is claimed once")]
    [MemberData(nameof(StoredPlanFixtures.DiagnosticsOnly), MemberType = typeof(StoredPlanFixtures))]
    public async Task APlanWithANewDiagnosticKind_IsExecuted(string fixture)
    {
        var handler = new RecordingHandler(IntentKind.CreateTask);
        var plan = PlanJson.Parse(StoredPlanFixtures.Json(fixture));

        var result = await Executor(handler).ExecuteAsync(Request(plan, RunA), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed);
        _store.Rows.Keys.Should().BeEquivalentTo(plan.Intents.Select(i => i.IntentId));
        handler.Applied.Should().Equal(plan.Intents.Where(i => i.Gate == ContentGate.Auto).Select(i => i.IntentId));
    }

    [Theory(DisplayName = "405f: standingDecision changes nothing this build does with a plan: it is executed as the same plan without it")]
    [MemberData(nameof(StoredPlanFixtures.StandingDecision), MemberType = typeof(StoredPlanFixtures))]
    public async Task APlanWithAStandingDecision_IsExecutedAsThePlanWithoutIt(string fixture)
    {
        var plan = PlanJson.Parse(StoredPlanFixtures.Json(fixture));
        var without = plan with { Intents = plan.Intents.Select(i => i is RaiseRenewalIntent renewal ? renewal with { StandingDecision = null } : i).ToList() };
        plan.Intents.OfType<RaiseRenewalIntent>().Single().StandingDecision.Should().NotBeNull();
        var handler = new RecordingHandler(IntentKind.CreateTask);
        var otherHandler = new RecordingHandler(IntentKind.CreateTask);
        var otherStore = new ClaimStore();
        var other = RenewalGuards.Executor(new OutcomeHandlerRegistry([otherHandler]), otherStore);

        var result = await Executor(handler).ExecuteAsync(Request(plan, RunA), CancellationToken.None);
        var expected = await other.ExecuteAsync(Request(without, RunA), CancellationToken.None);

        // Each claim generates its own row id; everything else is the same, the held renewal included.
        result.Should().BeEquivalentTo(expected, options => options.Excluding(info => info.Path.EndsWith("EventId")));
        result.Intents!.Should().ContainSingle(o => o.State == nameof(IntentState.HeldNoHandler));
        _store.Rows.Should().NotBeEmpty();
        _store.Rows.Values.Select(r => r.Create).Should().BeEquivalentTo(otherStore.Rows.Values.Select(r => r.Create));
        handler.Applied.Should().Equal(otherHandler.Applied);
    }

    private PlanExecutor Executor(IOutcomeHandler handler, GateSettings? settings = null) =>
        RenewalGuards.Executor(new OutcomeHandlerRegistry([handler]), _store, settings);

    private static PlanExecutionRequest Request(OutcomePlan plan, Guid run) =>
        new(run, Action, Guid.Parse("40200000-0000-4000-8000-000000000002"), null, "2027.Q1-full-draft", "settings-1", "corr-402", plan,
            RenewalInputs: RenewalInputsDouble.InputsOf(plan, Guid.Parse("40200000-0000-4000-8000-000000000002")), Caller: Sprk.Bff.Api.Services.Rules.Facts.FactCaller.ForBackgroundRun());

    private static Guid RunOf(int i) => Guid.Parse($"40200000-0000-4000-8000-0000000001{i:D2}");

    private static PlanRuleReference Rule() => new() { RuleKey = "US-PAT-OA-NONFINAL", Version = 7, ContentHash = "sha256:" + new string('a', 64) };

    private static string IdOf(string member, PlanRuleReference? rule = null) =>
        IntentId.Compute(Action.ToString("D"), rule ?? Rule(), IntentKind.CreateTask, member);

    private static DerivationTrace Trace(PlanRuleReference rule) => new()
    {
        Rule = rule,
        EffectiveDate = new LocalDate(2026, 11, 30),
        Steps = [],
        Facts = [],
        Authorities = [],
    };

    private static CreateTaskIntent Task(string member, ContentGate gate = ContentGate.Auto, PlanRuleReference? rule = null) => new()
    {
        IntentId = IdOf(member, rule),
        MemberKey = member,
        Gate = gate,
        Trace = Trace(rule ?? Rule()),
        EventKind = PlanEventKind.Task,
        TypeCode = "PAT.RESP.OA",
        BlockId = "block-1",
    };

    private static PlanIntent Other(IntentKind kind, string member) => kind switch
    {
        IntentKind.Notify => new NotifyIntent
        {
            IntentId = IntentId.Compute(Action.ToString("D"), Rule(), kind, member),
            MemberKey = member,
            Gate = ContentGate.Auto,
            Trace = Trace(Rule()),
            Template = "t",
            RecipientRole = "owner",
            Channel = default,
        },
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static OutcomePlan Plan(params PlanIntent[] intents) => new()
    {
        SchemaVersion = OutcomePlan.SupportedSchemaVersion,
        Source = new PlanSource { ActionId = Action.ToString("D"), ActionTypeCode = "US.PAT.OA.NONFINAL.MAILED" },
        AsOf = new LocalDate(2026, 12, 1),
        Release = "2027.Q1-full-draft",
        EngineVersion = "engine-1",
        CalendarVersions = ["USPTO 2027.1"],
        Intents = intents,
        Diagnostics = [],
    };

    /// <summary>A handler that records what it was asked; faults on one member key when told to.</summary>
    private sealed class RecordingHandler(IntentKind kind) : IOutcomeHandler
    {
        public IntentKind Kind => kind;

        public bool CanDraft { get; init; }

        public string? FaultOn { get; set; }

        public OutcomeApplyResult Answer { get; init; } = OutcomeApplyResult.Done;

        public ConcurrentQueue<string> AppliedQueue { get; } = new();

        public List<string> Applied => [.. AppliedQueue];

        public List<OutcomeApplyMode> Modes { get; } = [];

        public List<string> Compensated { get; } = [];

        public IReadOnlyDictionary<string, object?> ClaimColumns(OutcomeContext context) =>
            new Dictionary<string, object?> { ["sprk_eventname"] = "Respond", [PlanExecutor.DescriptionColumn] = "handler text" };

        public Task<OutcomeApplyResult> ApplyAsync(OutcomeContext context, OutcomeApplyMode mode, CancellationToken ct)
        {
            if (context.Intent.MemberKey == FaultOn)
                throw new InvalidOperationException("handler fault");
            AppliedQueue.Enqueue(context.Intent.IntentId);
            lock (Modes)
                Modes.Add(mode);
            return System.Threading.Tasks.Task.FromResult(Answer);
        }

        public Task CompensateAsync(OutcomeContext context, CancellationToken ct)
        {
            Compensated.Add(context.Intent.IntentId);
            return System.Threading.Tasks.Task.CompletedTask;
        }
    }

    /// <summary>The <c>sprk_event_intentkey</c> alternate key, in memory: one row per key, whoever races.</summary>
    private sealed class ClaimStore : IEngineEventCreator
    {
        private int _creates;

        public ConcurrentDictionary<string, (Guid Id, Guid Run, EngineEventCreate Create)> Rows { get; } = new();

        public int Creates => _creates;

        public string? RefuseKey { get; set; }

        public string? FaultKey { get; set; }

        public string? UnavailableKey { get; set; }

        /// <summary>A person deletes the row holding this key right after the create answered ClaimHeld, before the holder is read.</summary>
        public string? DeletedOnceHeld { get; set; }

        public void Seed(string key, Guid run) => Rows[key] = (Guid.NewGuid(), run, null!);

        public Task<EngineEventCreateResult> CreateAsync(EngineRunRoute route, EngineEventCreate create, string? correlationId, CancellationToken ct)
        {
            if (create.IntentKey == FaultKey)
                throw new TimeoutException("dataverse");
            if (create.IntentKey == UnavailableKey)
                return System.Threading.Tasks.Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.Unavailable, null, "record_creation.check_failed"));
            if (create.IntentKey == RefuseKey)
                return System.Threading.Tasks.Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.Refused, null, "record_creation.denied"));

            var id = Guid.NewGuid();
            if (Rows.TryAdd(create.IntentKey, (id, route.RunId, create)))
            {
                Interlocked.Increment(ref _creates);
                return System.Threading.Tasks.Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.Created, id));
            }

            var held = Rows[create.IntentKey].Id;
            if (create.IntentKey == DeletedOnceHeld)
                Rows.TryRemove(create.IntentKey, out _);
            return System.Threading.Tasks.Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, held));
        }

        public Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct) =>
            System.Threading.Tasks.Task.FromResult(Rows.TryGetValue(intentKey, out var row)
                ? new EngineClaimHolder(row.Id, row.Run.ToString("D"), null) { Verified = true, Resumable = true }
                : null);

        public Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct) =>
            System.Threading.Tasks.Task.FromResult(Rows.TryGetValue(intentKey, out var row) && row.Id == eventId && row.Run == route.RunId
                                                   && Rows.TryRemove(intentKey, out _));
    }
}
