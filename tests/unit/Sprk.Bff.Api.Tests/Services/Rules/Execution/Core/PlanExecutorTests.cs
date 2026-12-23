using System.Collections.Concurrent;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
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

        PlanExecutor.ClaimOf(request, Task("a"), ContentGate.Auto, OutcomeApplyMode.Apply, columns, GateSettings.None).IsTask
            .Should().BeTrue("a PlanEventKind.Task the CreateTask handler applies is a Task");
        PlanExecutor.ClaimOf(request, Task("a") with { EventKind = PlanEventKind.SystemAction }, ContentGate.Auto, OutcomeApplyMode.Apply, columns, GateSettings.None).IsTask
            .Should().BeFalse("a SystemAction row is an Action: unassigned");
        PlanExecutor.ClaimOf(request, Task("a", ContentGate.Confirm), ContentGate.Confirm, mode: null, columns, GateSettings.None).IsTask
            .Should().BeFalse("a held item is no Task until a person confirms it");
        PlanExecutor.ClaimOf(request, Task("a", ContentGate.Manual), ContentGate.Manual, mode: null, columns, GateSettings.None).IsTask.Should().BeFalse();
        PlanExecutor.ClaimOf(request, Other(IntentKind.Notify, "n"), ContentGate.Auto, OutcomeApplyMode.Apply, columns, GateSettings.None).IsTask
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

        PlanExecutor.ClaimOf(request, mapped, ContentGate.Auto, OutcomeApplyMode.Apply, columns, GateSettings.None).AssigneeRoles
            .Should().Be(new TaskAssigneeCodes("assignedAttorney1", "assignedParalegal1", null), "the rule's map, in its schema spelling");
        PlanExecutor.ClaimOf(request, mapped, ContentGate.Auto, OutcomeApplyMode.Apply, columns, byType).AssigneeRoles
            .Should().Be(new TaskAssigneeCodes("assignedToExternal", null, null), "a Task type override replaces the whole map, before a rule override");
        PlanExecutor.ClaimOf(request, mapped, ContentGate.Auto, OutcomeApplyMode.Apply, columns, byRule).AssigneeRoles
            .Should().Be(new TaskAssigneeCodes(null, null, "assignedAttorney2"));
        PlanExecutor.ClaimOf(request, Task("a"), ContentGate.Auto, OutcomeApplyMode.Apply, columns, GateSettings.None).AssigneeRoles.Should().BeNull("an unmapped rule Task is task 404");

        PlanExecutor.ClaimOf(request, mapped with { EventKind = PlanEventKind.SystemAction }, ContentGate.Auto, OutcomeApplyMode.Apply, columns, byType).AssigneeRoles
            .Should().BeNull("a SystemAction is never assigned");
        PlanExecutor.ClaimOf(request, mapped with { Gate = ContentGate.Confirm }, ContentGate.Confirm, mode: null, columns, byType).AssigneeRoles
            .Should().BeNull("a held item is no Task until a person confirms it");
        PlanExecutor.ClaimOf(request, Other(IntentKind.Notify, "n"), ContentGate.Auto, OutcomeApplyMode.Apply, columns, byType).AssigneeRoles.Should().BeNull();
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
        var executor = new PlanExecutor(registry, _store, GateSettings.None, NullLogger<PlanExecutor>.Instance);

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

    // ── Stored plans of a later build (tests/fixtures/rules-plans) ──

    [Theory(DisplayName = "A plan with either member of a later build is refused by the executor itself: nothing claimed, nothing applied")]
    [InlineData(StoredPlanFixtures.Case.Both)]
    [InlineData(StoredPlanFixtures.Case.AlternativeOnly)]
    [InlineData(StoredPlanFixtures.Case.ClosedOutcomeOnly)]
    public async Task APlanThatNeedsANewerBuild_IsNotExecuted(StoredPlanFixtures.Case held)
    {
        var handler = new RecordingHandler(IntentKind.CreateTask);
        var plan = StoredPlanFixtures.DoNotRenew(held);

        var result = await Executor(handler).ExecuteAsync(Request(plan, RunA), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Failed);
        result.Code.Should().Be(ExecutorCodes.PlanNeedsNewerBuild);
        result.Intents!.Select(o => o.State).Should().HaveCount(plan.Intents.Count).And.OnlyContain(s => s == nameof(IntentState.NotReached));
        _store.Rows.Should().BeEmpty();
        handler.Applied.Should().BeEmpty();
    }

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
        var other = new PlanExecutor(new OutcomeHandlerRegistry([otherHandler]), otherStore, GateSettings.None, NullLogger<PlanExecutor>.Instance);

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
        new(new OutcomeHandlerRegistry([handler]), _store, settings ?? GateSettings.None, NullLogger<PlanExecutor>.Instance);

    private static PlanExecutionRequest Request(OutcomePlan plan, Guid run) =>
        new(run, Action, Guid.Parse("40200000-0000-4000-8000-000000000002"), null, "2027.Q1-full-draft", "settings-1", "corr-402", plan);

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
            return System.Threading.Tasks.Task.FromResult(OutcomeApplyResult.Done);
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

            return System.Threading.Tasks.Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, Rows[create.IntentKey].Id));
        }

        public Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct) =>
            System.Threading.Tasks.Task.FromResult(Rows.TryGetValue(intentKey, out var row)
                ? new EngineClaimHolder(row.Id, row.Run.ToString("D"), null)
                : null);

        public Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct) =>
            System.Threading.Tasks.Task.FromResult(Rows.TryGetValue(intentKey, out var row) && row.Id == eventId && row.Run == route.RunId
                                                   && Rows.TryRemove(intentKey, out _));
    }
}
