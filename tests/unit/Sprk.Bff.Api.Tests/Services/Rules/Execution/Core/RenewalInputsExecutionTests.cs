using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Xunit;
using ServedFacts = Sprk.Bff.Api.Services.Rules.Facts.FactSnapshot;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;

/// <summary>
/// spaarke-rules-engine-r1 task 405n (uac-r2 2026-12-23): every answer of the comparison of a renewal plan's inputs, with the renewal switch on and off; a fact
/// the fingerprint does not count; an outcome of another period this build does not know; and a rule of the committed full release that counts from the
/// filing date. The real executor, guards and W3 over <see cref="RenewalWorld"/>.
/// </summary>
public sealed class RenewalInputsExecutionTests
{
    private const string Raise = "period:4";
    private const string Instruction = "period:4/instruction";
    private const string Due = "period:4/due";
    private const string Grace = "period:4/grace";
    private const string Reminder = "reminder";
    internal const string UncountedFact = "asset.claimsCount";

    private static readonly Guid Run = Guid.Parse("405e0000-0000-4000-8000-0000000000a1");
    private static readonly Guid NewRun = Guid.Parse("405e0000-0000-4000-8000-0000000000a2");

    private readonly RenewalWorld _world = new();

    /// <summary>The plan of period 4, and a world in which the comparison answers <paramref name="answer"/>.</summary>
    private async Task<RenewalWorld.MadePlan> ArrangeAsync(string answer)
    {
        if (answer.StartsWith("another period", StringComparison.Ordinal))
            await RaisePeriod3Async();
        if (answer == "another period's outcome is unknown, before the plan")
            SetOutcome(3, 1);
        var plan = _world.Make(other: true);
        var inputs = plan.Inputs!;
        switch (answer)
        {
            case "changed": _world.Grant = RenewalWorld.NewGrant; break;
            case "not comparable": return plan with { Inputs = inputs with { TextFormat = inputs.TextFormat - 1 } };
            case "not recorded": return plan with { Inputs = null };
            case "not read": _world.InputsFault = new TimeoutException("facts"); break;
            case "not computed": _world.Changed = n => n with { Facts = FactSnapshot.Create([]) }; break;
            case "a fact that is not counted":
                return plan with
                {
                    Inputs = inputs with
                    {
                        Periods = [.. inputs.Periods.Select(p => p with { Fingerprint = null, NotCountedRule = RenewalWorld.RuleKey, NotCountedFact = UncountedFact })],
                    },
                };
            case "another period's outcome is unknown, after the plan": SetOutcome(3, 1); break;
        }

        return plan;
    }

    private async Task RaisePeriod3Async()
    {
        (await _world.RunAsync(_world.Make(period: 3).Only("period:3"), Run)).State.Should().Be(PlanExecutionState.Executed);
        _world.Renewals.Should().ContainSingle("the test's premise: another period's row");
    }

    private void SetOutcome(int period, long? outcome) =>
        _world.Write(_world.RenewalOf(period), IpRenewalDecisionRules.OutcomeColumn, outcome is { } o ? new OptionSetValue((int)o) : null);

    private Guid Period3 => _world.RenewalOf(3).Id;

    // ── The switch ──

    [Theory(DisplayName = "405n must-fire: with the renewal switch off no answer of the comparison withholds or delays a Task: the period's Tasks are created by one delivery that is not the last, with no code, and the answer is shown to a person once")]
    [InlineData("changed", ExecutorCodes.RenewalSuperseded)]
    [InlineData("not comparable", ExecutorCodes.RenewalInputsNotComparable)]
    [InlineData("not recorded", ExecutorCodes.RenewalInputsUnavailable)]
    [InlineData("not read", ExecutorCodes.RenewalInputsUnavailable)]
    [InlineData("not computed", ExecutorCodes.RenewalInputsUnavailable)]
    [InlineData("a fact that is not counted", ExecutorCodes.RenewalFactNotCounted)]
    [InlineData("another period's outcome is unknown, before the plan", ExecutorCodes.NeighbourOutcomeUnknown)]
    [InlineData("another period's outcome is unknown, after the plan", ExecutorCodes.NeighbourOutcomeUnknown)]
    public async Task SwitchedOff_TheTasksAreCreated(string answer, string code)
    {
        var plan = await ArrangeAsync(answer);
        _world.SwitchedOn = false;
        var (renewals, transactions) = (_world.Renewals.Count, _world.Transactions);

        var result = await _world.RunAsync(plan, NewRun);

        (result.State, result.Code).Should().Be((PlanExecutionState.Executed, (string?)null));
        result.Intents![0].State.Should().Be(nameof(IntentState.HeldNoHandler));
        result.Intents.Skip(1).Should().HaveCount(4).And.OnlyContain(i => i.State == nameof(IntentState.Applied) && i.Code == null);
        _world.Members.Should().Equal(Instruction, Due, Grace, Reminder);
        (_world.Renewals.Count, _world.Transactions).Should().Be((renewals, transactions), "nothing is written to IP");

        var review = result.Reviews.Should().ContainSingle().Subject;
        review.Should().Match<RunDiagnostic>(r => r.Kind == RunDiagnostics.RenewalInputsReviewKind && r.Severity == RunDiagnosticSeverity.Review
            && r.RuleKey == RenewalWorld.RuleKey && r.MemberKey == Raise && r.Code == code);
        review.MissingFacts.Should().BeEquivalentTo(code == ExecutorCodes.RenewalFactNotCounted ? [UncountedFact] : null as string[]);
        review.RowIds.Should().BeEquivalentTo(code == ExecutorCodes.NeighbourOutcomeUnknown ? [Period3] : null as Guid[]);
        var kept = RunDiagnostics.WithExecution([], result.Intents, plan.Inputs, result.Reviews, out _);
        RunDiagnostics.StatusOf(kept).Should().Be(RulesRunStatus.CompletedWithDiagnostics);
    }

    [Theory(DisplayName = "405n must-fire: with the renewal switch on the same answers write nothing of the period; only a read that failed is tried again")]
    [InlineData("changed", ExecutorCodes.RenewalSuperseded, false)]
    [InlineData("not comparable", ExecutorCodes.RenewalInputsNotComparable, false)]
    [InlineData("not recorded", ExecutorCodes.RenewalSuperseded, false)]
    [InlineData("not read", ExecutorCodes.RenewalInputsUnavailable, true)]
    [InlineData("not computed", ExecutorCodes.RenewalInputsUnavailable, true)]
    [InlineData("a fact that is not counted", ExecutorCodes.RenewalFactNotCounted, false)]
    [InlineData("another period's outcome is unknown, before the plan", ExecutorCodes.NeighbourOutcomeUnknown, false)]
    [InlineData("another period's outcome is unknown, after the plan", ExecutorCodes.NeighbourOutcomeUnknown, false)]
    public async Task SwitchedOn_NothingOfThePeriodIsWritten(string answer, string code, bool retried)
    {
        var plan = await ArrangeAsync(answer);
        var (renewals, transactions) = (_world.Renewals.Count, _world.Transactions);

        var result = await _world.RunAsync(plan, NewRun);

        (result.State, result.Code).Should().Be(retried ? (PlanExecutionState.Failed, code) : (PlanExecutionState.Executed, null));
        if (retried)
            result.Intents![0].Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.Failed) && i.Code == code);
        else
            result.Intents!.Take(4).Should().OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == code);
        _world.Members.Should().Equal(retried ? [] : [Reminder]);
        (_world.Renewals.Count, _world.Transactions).Should().Be((renewals, transactions));
        if (code is not (ExecutorCodes.RenewalFactNotCounted or ExecutorCodes.NeighbourOutcomeUnknown))
        {
            result.Reviews.Should().BeNull("the intents' code says it");
            return;
        }

        var review = result.Reviews.Should().ContainSingle().Subject;
        (review.Kind, review.Severity, review.RuleKey, review.MemberKey, review.Code).Should()
            .Be((RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, RenewalWorld.RuleKey, Raise, code));
        review.MissingFacts.Should().BeEquivalentTo(code == ExecutorCodes.RenewalFactNotCounted ? [UncountedFact] : null as string[]);
        review.RowIds.Should().BeEquivalentTo(code == ExecutorCodes.NeighbourOutcomeUnknown ? [Period3] : null as Guid[], "the ids, never what the rows hold");
    }

    [Fact(DisplayName = "405n: with the renewal switch off the look-up and the lease stay on: a period that has its Tasks gets no second set, and a lease another run holds is waited for")]
    public async Task SwitchedOff_TheTaskGuardAndTheLeaseStayOn()
    {
        _world.SwitchedOn = false;
        await _world.RunAsync(_world.Make(version: 3), Run);
        _world.Grant = RenewalWorld.NewGrant;

        var second = await _world.RunAsync(_world.Make(version: 4), NewRun);

        second.Intents!.Skip(1).Should().HaveCount(3).And.OnlyContain(i => i.Code == ExecutorCodes.PeriodTaskExists);
        _world.Members.Should().Equal(Instruction, Due, Grace);

        _world.Lease.Fails = (operation, id) => operation == "acquire" && id == RenewalRightGuard.LeaseIdOf(RenewalWorld.RightId);
        var waiting = await _world.RunAsync(_world.Make(version: 4), NewRun);
        (waiting.State, waiting.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalLeaseUnavailable));
    }

    [Fact(DisplayName = "405n (uac-r2 2026-12-23) must-fire: with the renewal switch off, a due Task closed as Completed and the same period planned again by another Action: no second Task for any member, instruction, due or grace")]
    public async Task SwitchedOff_AnotherActionPlansTheSamePeriod_NoMemberGetsASecondTask()
    {
        _world.SwitchedOn = false;
        await _world.RunAsync(_world.Make(), Run);
        var made = new[] { Instruction, Due, Grace }.Select(m => _world.TaskRow(m).Id).ToList();
        _world.Write(_world.TaskRow(Due), EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Completed), RenewalWorld.Person);

        var result = await _world.RunAsync(_world.Make(action: RenewalWorld.OtherAction), NewRun);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Skip(1).Select(i => (i.State, i.Code, i.EventId)).Should().Equal(
            made.Select(id => (nameof(IntentState.AlreadyApplied), (string?)ExecutorCodes.PeriodTaskExists, (Guid?)id)));
        _world.Members.Should().Equal(Instruction, Due, Grace);
        _world.Renewals.Should().BeEmpty("the switch is off");
    }

    [Theory(DisplayName = "405n: with the renewal switch off a read of the period's row that fails holds nothing back; a row that can be read and is finished still means no Task")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SwitchedOff_ThePeriodsOwnRow(bool readFails)
    {
        await _world.RunAsync(_world.Make().Only(Raise), Run);
        SetOutcome(4, IpFactCodes.OutcomePaid);
        var plan = _world.Make(version: 4, other: true);
        _world.SwitchedOn = false;
        if (readFails)
            _world.BeforeRead = q => RenewalWorld.NameOf(q) is "row" or "rows" ? throw new TimeoutException("dataverse") : Task.CompletedTask;

        var result = await _world.RunAsync(plan, NewRun);

        result.State.Should().Be(PlanExecutionState.Executed);
        if (!readFails)
            result.Intents!.Skip(1).Take(3).Should().OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodSettled);
        _world.Members.Should().Equal(readFails ? [Instruction, Due, Grace, Reminder] : [Reminder]);
    }

    // ── The plan of an earlier planner (task 405ap) ──

    /// <summary>The plan as <paramref name="planner"/> recorded it: its number, and the fingerprint it gives the same inputs.</summary>
    private RenewalWorld.MadePlan MadeBy(int planner, RenewalWorld.MadePlan plan)
    {
        var recorded = plan.Inputs!.Periods.Single();
        recorded.Fingerprint.Should().Be(Under(RenewalInputsFingerprint.PlannerNumber), "the helper's premise: the inputs of the plan");
        return plan with { Inputs = plan.Inputs with { PlannerNumber = planner, Periods = [recorded with { Fingerprint = Under(planner) }] } };

        string? Under(int number) => RenewalInputsFingerprint.Compute(new RenewalFingerprintInput
        {
            Slot = recorded.Slot,
            ReleaseContentHash = _world.ReleaseHash,
            Facts = RenewalGuards.WithReinstatement(RenewalInputsDouble.Facts(("asset.dates.grant", FactValue.OfDate(RenewalWorld.OldGrant))), RenewalWorld.RightId, []),
            RecordedDate = null,
            Period = recorded.Period,
            PeriodOutcome = RenewalPeriodOutcome.NoOutcome,
            History = RenewalHistory.Of([]),
            ParentHistoryUnreadable = false,
            PlannerNumber = number,
        }).Value;
    }

    /// <summary>The real RaiseRenewal handler over the real W3, counted.</summary>
    private sealed class CountedRaise(RaiseRenewalHandler real) : IRenewalOutcomeHandler
    {
        public int Calls { get; private set; }

        public IntentKind Kind => real.Kind;

        public bool CanDraft => real.CanDraft;

        public IReadOnlyDictionary<string, object?> ClaimColumns(OutcomeContext context) => real.ClaimColumns(context);

        public Task<OutcomeApplyResult> ApplyAsync(OutcomeContext context, OutcomeApplyMode mode, CancellationToken ct)
        {
            Calls++;
            return real.ApplyAsync(context, mode, ct);
        }

        public Task<OutcomeApplyResult> RaiseAsync(OutcomeContext context, RenewalWriteProof proof, CancellationToken ct)
        {
            Calls++;
            return real.RaiseAsync(context, proof, ct);
        }

        public Task CompensateAsync(OutcomeContext context, CancellationToken ct) => real.CompensateAsync(context, ct);
    }

    /// <summary>One delivery of <paramref name="plan"/>, with how the run's earlier one left its intents, and how often W3 was called.</summary>
    private async Task<(PlanExecutionResult Result, int W3Calls)> DeliverAsync(RenewalWorld.MadePlan plan, IReadOnlyList<IntentOutcome>? earlier = null)
    {
        var raise = new CountedRaise(_world.Raise());
        var result = await _world.Executor(_world.SwitchedOn ? [raise, new CreateTaskHandler()] : null).ExecuteAsync(_world.RequestOf(plan, NewRun) with { EarlierIntents = earlier }, CancellationToken.None);
        return (result, raise.Calls);
    }

    private static void IsShownAsTooOld(PlanExecutionResult result, RenewalWorld.MadePlan plan)
    {
        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Take(4).Should().OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.RenewalPlannerTooOld);
        result.Reviews.Should().ContainSingle().Which.Should().Match<RunDiagnostic>(r => r.Kind == RunDiagnostics.RenewalPeriodReviewKind && r.Severity == RunDiagnosticSeverity.Review
            && r.RuleKey == RenewalWorld.RuleKey && r.MemberKey == Raise && r.Code == "rules.exec.renewal_planner_too_old");
        RunDiagnostics.StatusOf(RunDiagnostics.WithExecution([], result.Intents, plan.Inputs, result.Reviews, out _)).Should().Be(RulesRunStatus.CompletedWithDiagnostics);
    }

    [Theory(DisplayName = "405ap must-fire: with the renewal switch on no renewal is raised from the plan of a planner before 8: W3 is not called, nothing of the period is written, the period is shown with a code of its own, and the rest of the plan runs")]
    [InlineData(6, "")]
    [InlineData(7, "")]
    [InlineData(0, "")]
    [InlineData(7, "changed")]
    [InlineData(7, "not comparable")]
    [InlineData(7, "a fact that is not counted")]
    public async Task APlanOfAnEarlierPlanner_RaisesNothing(int planner, string answer)
    {
        var plan = answer.Length == 0 ? MadeBy(planner, _world.Make(other: true)) : await ArrangeAsync(answer);
        plan = plan with { Inputs = plan.Inputs! with { PlannerNumber = planner } };

        var (result, calls) = await DeliverAsync(plan);

        IsShownAsTooOld(result, plan);
        (calls, _world.Transactions, _world.Renewals.Count).Should().Be((0, 0, 0));
        _world.Members.Should().Equal(Reminder);
    }

    [Theory(DisplayName = "405ap: a plan that recorded no inputs, and so no planner, keeps its answer and W3 is not called; the plans of planner 8 and of this build's planner are raised")]
    [InlineData("not recorded", 0)]
    [InlineData("planner 8", 1)]
    [InlineData("", 1)]
    public async Task APlanWithoutAPlanner_AndOneOfPlanner8(string answer, int calls)
    {
        RenewalInputsFingerprint.PlannerNumber.Should().Be(9, "the test's premise");
        var plan = answer == "planner 8" ? MadeBy(8, _world.Make(other: true)) : await ArrangeAsync(answer);

        var delivered = await DeliverAsync(plan);

        delivered.W3Calls.Should().Be(calls);
        delivered.Result.Reviews.Should().BeNull();
        delivered.Result.Intents!.Take(4).Should().OnlyContain(i => calls == 1
            ? i.State == nameof(IntentState.Applied) && i.Code == null
            : i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.RenewalSuperseded);
        _world.Members.Should().Equal(calls == 1 ? [Instruction, Due, Grace, Reminder] : [Reminder]);
    }

    [Theory(DisplayName = "405ap: the raise of an earlier planner's plan counts as applied from what the run stored of it, or from the period's row beside the run's own claim: the rest of the ordinary plan is made without a call to W3; from the claim alone, the row alone or a stored 'already applied' it does not, and nothing more of the period is written")]
    [InlineData("stored as applied", true)]
    [InlineData("stored as applied, no row", true)]
    [InlineData("row and claim", true)]
    [InlineData("claim, no row", false)]
    [InlineData("row, no claim", false)]
    [InlineData("row, and a person's row with the claim's key", false)]
    [InlineData("claim, no row, stored as already applied", false)]
    [InlineData("claim, no row, another intent stored as applied", false)]
    public async Task ARaiseAppliedBefore(string left, bool applied)
    {
        var plan = _world.Make(other: true);
        (await _world.RunAsync(plan.Only(Raise), Run)).State.Should().Be(PlanExecutionState.Executed);
        var claim = _world.Events.Values.Single(r => r.GetAttributeValue<string>(EngineEventColumns.IntentKey) == plan.Plan.Intents[0].IntentId);
        if (left.Contains("no row", StringComparison.Ordinal))
            _world.Renewals.Clear();
        if (left.Contains("no claim", StringComparison.Ordinal))
            _world.Events.Remove(claim.Id);
        if (left.Contains("a person's row", StringComparison.Ordinal))
            claim["createdby"] = new EntityReference("systemuser", RenewalWorld.Person);
        var (transactions, rows) = (_world.Transactions, _world.Renewals.Count);
        IntentOutcome Stored(string member, IntentState state) =>
            new(plan.Plan.Intents.Single(i => i.MemberKey == member).IntentId, "RaiseRenewal", "Auto", state.ToString(), null, claim.Id);
        IReadOnlyList<IntentOutcome>? earlier = left switch
        {
            "stored as applied" or "stored as applied, no row" => [Stored(Raise, IntentState.Applied)],
            "claim, no row, stored as already applied" => [Stored(Raise, IntentState.AlreadyApplied)],
            "claim, no row, another intent stored as applied" => [Stored(Due, IntentState.Applied)],
            _ => null,
        };
        var old = MadeBy(7, plan);

        var (result, calls) = await DeliverAsync(old, earlier);

        calls.Should().Be(0);
        (_world.Transactions, _world.Renewals.Count).Should().Be((transactions, rows), "IP is not written");
        if (!applied)
        {
            IsShownAsTooOld(result, old);
            _world.Members.Should().Equal(Reminder);
            return;
        }

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Reviews.Should().BeNull();
        result.Intents![0].Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.AlreadyApplied) && i.Code == null && i.EventId == claim.Id);
        result.Intents.Skip(1).Should().HaveCount(4).And.OnlyContain(i => i.State == nameof(IntentState.Applied));
        _world.Members.Should().Equal(Instruction, Due, Grace, Reminder);
    }

    [Fact(DisplayName = "405ap negative: whether the raise was applied cannot be read now: nothing of the period is written and the run is retried; the retry finishes the plan")]
    public async Task ARaiseWhoseClaimCannotBeRead_IsRetried()
    {
        var plan = _world.Make(other: true);
        await _world.RunAsync(plan.Only(Raise), Run);
        _world.BeforeClaimRead = _ => throw new TimeoutException("dataverse");

        var (result, calls) = await DeliverAsync(MadeBy(7, plan));

        (result.State, result.Code, calls).Should().Be((PlanExecutionState.Failed, ExecutorCodes.ClaimFault, 0));
        _world.Members.Should().BeEmpty();

        _world.BeforeClaimRead = null;
        (await DeliverAsync(MadeBy(7, plan))).Result.State.Should().Be(PlanExecutionState.Executed);
        _world.Members.Should().Equal(Instruction, Due, Grace, Reminder);
    }

    [Theory(DisplayName = "405ap must-not-fire: with the renewal switch off the Tasks of an earlier planner's plan are created as before, and nothing is shown")]
    [InlineData(6)]
    [InlineData(7)]
    public async Task SwitchedOff_AnEarlierPlannersTasksAreCreated(int planner)
    {
        _world.SwitchedOn = false;

        var (result, _) = await DeliverAsync(MadeBy(planner, _world.Make(other: true)));

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Reviews.Should().BeNull();
        _world.Members.Should().Equal(Instruction, Due, Grace, Reminder);
        (_world.Transactions, _world.Renewals.Count).Should().Be((0, 0));
    }

    // ── Another period of the right ──

    [Fact(DisplayName = "405n: an outcome of another period this build does not know is no retry; a read that fails beside it still is; once the outcome is known the same run's period is planned again and written")]
    public async Task AnUnknownOutcomeOfAnotherPeriod_BesideAFailedRead()
    {
        var plan = await ArrangeAsync("another period's outcome is unknown, after the plan");
        _world.InputsFault = new TimeoutException("facts");
        (await _world.RunAsync(plan, NewRun)).Code.Should().Be(ExecutorCodes.RenewalInputsUnavailable);

        _world.InputsFault = null;
        _world.Changed = n => n with { Facts = FactSnapshot.Create([]) };
        (await _world.RunAsync(plan, NewRun)).Code.Should().Be(ExecutorCodes.RenewalInputsUnavailable, "a fact that could not be read, beside the row");

        _world.Changed = n => n;
        (await _world.RunAsync(plan, NewRun)).State.Should().Be(PlanExecutionState.Executed);
        _world.Members.Should().Equal(Reminder);

        SetOutcome(3, IpFactCodes.OutcomePaid);
        (await _world.RunAsync(_world.Make(version: 4), NewRun)).State.Should().Be(PlanExecutionState.Executed);
        _world.Members.Should().Equal(Reminder, Instruction, Due, Grace);
    }

    [Theory(DisplayName = "405n must-fire: another period's row that changes after the plan was made supersedes it, whatever fact names it")]
    [InlineData("it is paid")]
    [InlineData("it is recorded with no payment")]
    [InlineData("it was not paid")]
    [InlineData("it is new")]
    public async Task AnotherPeriodsRow_ThatChanges_SupersedesThePlan(string change)
    {
        if (change != "it is new")
            await RaisePeriod3Async();
        var plan = _world.Make(version: 4, other: true);
        if (change == "it is new")
            await RaisePeriod3Async();
        else
            SetOutcome(3, change == "it is paid" ? IpFactCodes.OutcomePaid : change == "it was not paid" ? IpFactCodes.OutcomeNotPaid : IpRenewalDecisionRules.OutcomeNotPayable);

        var result = await _world.RunAsync(plan, NewRun);

        result.Intents!.Take(4).Should().OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.RenewalSuperseded);
        _world.Members.Should().Equal(Reminder);
    }

    [Fact(DisplayName = "405n: a parent's payment history the source calls unavailable is an input of its own: equal while it stays so, changed when it becomes so or ends")]
    public void TheParentsHistory_ThatCannotBeRead_Counts()
    {
        var plan = _world.Make().Plan;
        static RenewalInputsRead With(RenewalInputsRead read, params string[] unavailable) => read with
        {
            Facts = FactSnapshot.Create(read.Facts.Names.Select(n => KeyValuePair.Create(n, read.Facts.TryGet(n, out var value) ? value : FactValue.Null))
                .Append(KeyValuePair.Create("asset.unavailableFacts", FactValue.OfCodes(unavailable)))),
        };
        var now = RenewalInputsDouble.Now(RenewalWorld.RightId);
        var (readable, unreadable) = (With(now, "links"), With(now, "links", "parent.lastPaidPeriod"));

        Ask(readable, readable).Should().Be(RenewalInputsAnswer.Equal);
        Ask(unreadable, unreadable).Should().Be(RenewalInputsAnswer.Equal);
        Ask(readable, unreadable).Should().Be(RenewalInputsAnswer.Changed);
        Ask(unreadable, readable).Should().Be(RenewalInputsAnswer.Changed);

        RenewalInputsAnswer Ask(RenewalInputsRead planned, RenewalInputsRead at) => RenewalInputsReader.Compare(
            RenewalInputsDouble.InputsOf(plan, RenewalWorld.RightId, _ => planned), RenewalWorld.RuleKey, RenewalWorld.Period, RenewalWorld.RightId, at).Inputs;
    }

    // ── A rule of the committed full release ──

    internal const string FilingRule = "AE-TM-C1007";

    /// <summary>The committed full release; with <paramref name="uncounted"/>, as a later one could be: that rule also reads a fact this build does not count.</summary>
    internal static ReleaseBundleContent FullRelease(bool uncounted = false)
    {
        var bundle = JsonNode.Parse(File.ReadAllBytes(Path.Combine(RulesReleaseFiles.ReleasesFolder, "2027.Q1-full-draft2", "bundle.json")))!;
        if (uncounted)
        {
            bundle["artifacts"]!.AsArray().Select(a => a!["content"]!).OfType<JsonObject>().Single(c => c["ruleKey"]?.GetValue<string>() == FilingRule)
                ["match"]!["tests"]!.AsArray().Add(new JsonObject { ["attr"] = UncountedFact, ["test"] = "isNull", ["value"] = true });
        }

        var load = ReleaseBundleReader.Read(JsonSerializer.SerializeToUtf8Bytes(bundle));
        load.Problems.Should().BeEmpty();
        return load.Content!;
    }

    internal static FactSnapshot FilingFacts(LocalDate filing) => FactSnapshot.Create(RenewalInputsDouble.Facts(
            ("asset.ipType", FactValue.OfText("TRADEMARK")), ("asset.office.st3Code", FactValue.OfText("AE")), ("asset.filingType.code", FactValue.OfText("XX-TM-APP")),
            ("asset.filingType.routeCode", FactValue.OfText("NATIONAL")), ("asset.status.stageCode", FactValue.OfText("REGISTERED")),
            ("asset.renewalScope.code", FactValue.OfText("ENGINE_MANAGED")), ("asset.renewalInstruction.code", FactValue.OfText("ASK")), ("asset.renewalInstruction.source", FactValue.OfText("DEFAULT")),
            ("asset.dates.filing", FactValue.OfDate(filing)), ("asset.dates.registration", FactValue.OfDate(new LocalDate(2026, 1, 1)))) is var counted
        ? counted.Names.Select(n => KeyValuePair.Create(n, counted.TryGet(n, out var value) ? value : FactValue.Null))
            .Append(KeyValuePair.Create("asset.renewal", FactValue.Null)).Append(KeyValuePair.Create(UncountedFact, FactValue.Null))
        : []);

    /// <summary>The real evaluation of the registration Action, and what the real reader records of it.</summary>
    private async Task<(RenewalWorld.MadePlan Plan, PlanExecutionRequest Request)> PlanAsync(ReleaseBundleContent content, LocalDate filing)
    {
        var registered = new LocalDate(2026, 1, 1);
        const string Registered = "ASSET.REGISTRATION.RECORDED";
        var plan = Evaluator.Evaluate(new EvaluationContext
        {
            Action = new EvaluationAction { ActionId = RenewalWorld.ActionId.ToString("D"), TypeCode = Registered, BaseDate = registered },
            Facts = FilingFacts(filing),
            Rules = content.Rules.Where(r => r.Document.RuleKey == FilingRule).ToList(),
            Calendars = content.Calendars,
            Parameters = content.Parameters,
            Catalog = content.Catalog,
            Settings = new EvaluationSettings { EngineVersion = "test", Release = content.ReleaseId },
            AsOf = registered,
            CalendarKnownAt = Instant.FromUtc(2026, 12, 9, 0, 0),
        });
        plan.Intents.OfType<RaiseRenewalIntent>().Should().ContainSingle("the test's premise: the rule plans a period").Which.DueDate.Should().Be(filing.PlusYears(10));

        var reader = new RenewalInputsReader(_world.Entities.Object, new ServiceCollection().BuildServiceProvider(), TimeProvider.System, RenewalGuards.Switch(true),
            NullLogger<RenewalInputsReader>.Instance);
        var inputs = await reader.RecordAsync(plan, content, "sha256:" + new string('9', 64), new ServedFacts
        {
            RightId = RenewalWorld.RightId,
            FamilyId = RenewalWorld.Family,
            ContractVersion = "1.6.0",
            ReferenceRelease = "test",
            AsOf = Instant.FromUtc(2026, 1, 1, 0, 0),
            ActionId = null,
            Source = Sprk.Bff.Api.Services.Rules.Facts.FactSource.Ip,
            Facts = FilingFacts(filing),
            NullFacts = [],
        }, Registered, registered, RenewalWorld.RightId, CancellationToken.None);
        inputs.Should().NotBeNull();
        _world.Changed = n => n with { ActionTypeCode = Registered, ActionBaseDate = registered, Facts = FilingFacts(filing) };
        var made = new RenewalWorld.MadePlan(plan, inputs);
        return (made, _world.RequestOf(made, Run) with { OfficeZones = PlanExecutionRequest.OfficeZonesOf(content.Calendars) });
    }

    [Theory(DisplayName = "405n must-fire: a renewal of the committed full release that counts from the filing date: with another filing date at the write the old date reaches neither the period's row nor a Task; with the same one it does")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARenewalFromTheFilingDate_FollowsIt(bool changed)
    {
        var (_, request) = await PlanAsync(FullRelease(), new LocalDate(2018, 3, 1));
        var planned = _world.Changed;
        if (changed)
            _world.Changed = n => planned(n)! with { Facts = FilingFacts(new LocalDate(2018, 9, 1)) };

        var result = await _world.Executor().ExecuteAsync(request, CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed);
        if (changed)
        {
            result.Intents!.Should().OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.RenewalSuperseded);
            _world.Renewals.Should().BeEmpty();
            _world.Members.Should().BeEmpty();
        }
        else
        {
            result.Intents!.Should().OnlyContain(i => i.State == nameof(IntentState.Applied));
            _world.DueOnRow.Should().Be(new DateTime(2028, 3, 1));
            _world.Members.Should().Contain("period:1/due");
        }
    }

    [Fact(DisplayName = "405n must-fire: a release rule that reads a fact this build does not count: recorded with the rule and the fact's name and no fingerprint; its period is not written, in one attempt, and a person is shown both")]
    public async Task ARuleThatReadsAnUncountedFact_IsShown()
    {
        var (made, request) = await PlanAsync(FullRelease(uncounted: true), new LocalDate(2018, 3, 1));
        made.Inputs!.Periods.Should().ContainSingle().Which.Should().Be(new RenewalPeriodInput(FilingRule, FilingRule, 1, null, FilingRule, UncountedFact));

        var result = await _world.Executor().ExecuteAsync(request, CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Should().OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.RenewalFactNotCounted);
        (_world.Renewals.Count, _world.Members.Count).Should().Be((0, 0));
        var review = result.Reviews.Should().ContainSingle().Subject;
        (review.RuleKey, review.MemberKey, review.Code).Should().Be((FilingRule, "period:1", ExecutorCodes.RenewalFactNotCounted));
        review.MissingFacts.Should().Equal(UncountedFact);
    }
}
