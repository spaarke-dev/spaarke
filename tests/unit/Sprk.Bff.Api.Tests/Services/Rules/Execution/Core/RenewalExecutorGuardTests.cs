using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Dataverse;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;

/// <summary>
/// spaarke-rules-engine-r1 task 405n: no renewal write from a plan whose inputs have changed, one writer per right, and one Task per member of a period.
/// The real executor, guards, W3 and W5 over one store with row versions (<see cref="RenewalWorld"/>); two executors share the store and the lease.
/// </summary>
public sealed class RenewalExecutorGuardTests
{
    private const string Raise = "period:4";
    private const string Instruction = "period:4/instruction";
    private const string Due = "period:4/due";
    private const string Grace = "period:4/grace";
    private const string Reminder = "reminder";

    private static readonly Guid Run = Guid.Parse("405e0000-0000-4000-8000-0000000000a1");
    private static readonly Guid NewRun = Guid.Parse("405e0000-0000-4000-8000-0000000000a2");
    private static readonly DateTime OldDue = new(2026, 6, 1);
    private static readonly DateTime NewDue = new(2026, 9, 1);

    private readonly RenewalWorld _world = new();

    // ── A plan that still holds ──

    [Fact(DisplayName = "405n must-not-fire: a plan whose inputs are unchanged writes its period and its Tasks, with the engine's lease held through W3's own")]
    public async Task AnEqualPlan_IsApplied()
    {
        var result = await _world.RunAsync(_world.Make(other: true), Run);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Should().HaveCount(5).And.OnlyContain(i => i.State == nameof(IntentState.Applied) && i.Code == null);
        _world.DueOnRow.Should().Be(OldDue);
        _world.Members.Should().Equal(Instruction, Due, Grace, Reminder);
        _world.Lease.IsHeld(RenewalRightGuard.LeaseIdOf(RenewalWorld.RightId)).Should().BeFalse("it is released at the end");
    }

    [Fact(DisplayName = "405n order: the state W3 is given is read before the facts, once per pass, and never again between the facts and the write")]
    public async Task TheStateIsReadBeforeTheFacts()
    {
        await _world.RunAsync(_world.Make().Only(Raise, Due), Run);

        var firstWrite = _world.Log.IndexOf("w3 write");
        _world.Log.Take(firstWrite).Where(l => l is "read state" or "facts").Should().Equal("read state", "facts");
        _world.Log.Skip(firstWrite).Where(l => l is "read state" or "facts" || l == "create " + Due).Should()
            .Equal("read state", "facts", "create " + Due);
    }

    [Fact(DisplayName = "405n: the lease is confirmed just before each write: after the period's Tasks were looked up and before the last read of its row, and before W3's write")]
    public async Task TheLeaseIsConfirmedBeforeEachWrite()
    {
        await _world.RunAsync(_world.Make(), Run);

        var ours = RenewalRightGuard.LeaseIdOf(RenewalWorld.RightId);
        _world.Lease.Calls.Where(c => c.EndsWith(ours, StringComparison.Ordinal)).Should().Equal(
            "acquire " + ours, "renew " + ours, "renew " + ours, "renew " + ours, "renew " + ours, "release " + ours);

        // Between the first renewal and the first write there are W3's own reads only: it starts with the right.
        var beforeW3 = _world.Log.Take(_world.Log.IndexOf("w3 write")).SkipWhile(l => l != "renew").ToList();
        beforeW3.Should().StartWith(["renew", "read right"]);
        beforeW3.Skip(1).Should().NotContain(l => l == "renew" || l == "facts" || l == "read state" || l == "read tasks");
        foreach (var member in new[] { Instruction, Due, Grace })
        {
            var create = _world.Log.IndexOf("create " + member);
            _world.Log.GetRange(create - 3, 3).Should().Equal(["read tasks", "renew", "read row"], member);
        }
    }

    [Fact(DisplayName = "405n: the lease is the right's own: one right's renewal writes do not wait for another right's")]
    public async Task ALease_HoldsUpItsOwnRightOnly()
    {
        var request = _world.RequestOf(_world.Make(), Run);
        await using var one = _world.Guard().Begin(request);
        await using var two = _world.Guard().Begin(request with { RightId = RenewalWorld.OtherRight, RunId = NewRun });
        await using var sameRight = _world.Guard().Begin(request with { RunId = NewRun });

        (await one.PassAsync(RenewalWorld.RuleKey, RenewalWorld.Period, [], raises: false, CancellationToken.None)).Proof.Should().NotBeNull();
        await two.PassAsync(RenewalWorld.RuleKey, RenewalWorld.Period, [], raises: false, CancellationToken.None);

        _world.Lease.IsHeld(RenewalRightGuard.LeaseIdOf(RenewalWorld.RightId)).Should().BeTrue();
        _world.Lease.IsHeld(RenewalRightGuard.LeaseIdOf(RenewalWorld.OtherRight)).Should().BeTrue();
        await FluentActions.Awaiting(() => sameRight.PassAsync(RenewalWorld.RuleKey, RenewalWorld.Period, [], raises: false, CancellationToken.None))
            .Should().ThrowAsync<RenewalGuardUnavailableException>();
    }

    [Fact(DisplayName = "405n must-not-fire: a plan with no renewal part reads nothing more and takes no lease, with no recorded inputs")]
    public async Task APlanWithNoRenewalPart_IsAsBefore()
    {
        var plan = _world.Make(other: true).Only(Reminder) with { Inputs = null };

        var result = await _world.RunAsync(plan, Run);

        result.Intents!.Single().State.Should().Be(nameof(IntentState.Applied));
        _world.Log.Should().Equal("create " + Reminder);
        _world.Lease.Calls.Should().BeEmpty();
    }

    // ── A plan that no longer holds ──

    [Theory(DisplayName = "405n must-fire: a plan made from other inputs writes no row, no Task and no date; its other intents run, and the execution is not a failure")]
    [InlineData("a fact")]
    [InlineData("the Action's type")]
    [InlineData("the Action's base date")]
    [InlineData("the Action's right")]
    [InlineData("the Action is gone")]
    [InlineData("the release")]
    [InlineData("no recorded inputs")]
    [InlineData("the period was paid")]
    public async Task ASupersededPlan_WritesNothingOfThePeriod(string changed)
    {
        await _world.RunAsync(_world.Make().Only(Raise), Run); // the row stands, from the plan's own inputs
        var plan = _world.Make(version: 4, other: true);
        switch (changed)
        {
            case "a fact": _world.Grant = RenewalWorld.NewGrant; break;
            case "the Action's type": _world.Changed = n => n with { ActionTypeCode = "ASSET.OTHER" }; break;
            case "the Action's base date": _world.Changed = n => n with { ActionBaseDate = n.ActionBaseDate.PlusDays(1) }; break;
            case "the Action's right": _world.Changed = n => n with { ActionRightId = RenewalWorld.OtherRight }; break;
            case "the Action is gone": _world.Changed = _ => null; break;
            case "the release": _world.Changed = n => n with { ReleaseContentHash = "sha256:" + new string('8', 64) }; break;
            case "no recorded inputs": plan = plan with { Inputs = null }; break;
            case "the period was paid": _world.Write(_world.Renewal, IpRenewalDecisionRules.OutcomeColumn, new OptionSetValue((int)IpFactCodes.OutcomePaid)); break;
        }

        var (version, transactions) = (_world.Renewal.RowVersion, _world.Transactions);

        var result = await _world.RunAsync(plan, NewRun, finalDelivery: true);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Take(4).Should().OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.RenewalSuperseded);
        result.Intents![4].Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.Applied) && i.Code == null);
        _world.Members.Should().Equal(Reminder);
        (_world.Renewal.RowVersion, _world.Transactions).Should().Be((version, transactions));
    }

    [Theory(DisplayName = "405n (uac-r2 2026-12-23): inputs stored in another text write nothing of the period, on every delivery and with no lease or fact read; what the period's own row says about its Tasks goes first, as always")]
    [InlineData(null, ExecutorCodes.RenewalInputsNotComparable, ExecutorCodes.RenewalInputsNotComparable)]
    [InlineData((long)IpFactCodes.OutcomePaid, ExecutorCodes.RenewalInputsNotComparable, ExecutorCodes.PeriodSettled)]
    [InlineData(1L, ExecutorCodes.PeriodOutcomeUnknown, ExecutorCodes.PeriodOutcomeUnknown)]
    public async Task InputsInAnotherText_WriteNothing(long? outcome, string raiseCode, string taskCode)
    {
        await _world.RunAsync(_world.Make().Only(Raise), Run);
        _world.Write(_world.Renewal, IpRenewalDecisionRules.OutcomeColumn, Option(outcome));
        var plan = _world.Make(version: 4, other: true);
        plan = plan with { Inputs = _world.Make().Inputs is { } inputs ? inputs with { TextFormat = inputs.TextFormat + 1 } : throw new InvalidOperationException("the test's premise") };
        var (version, transactions) = (_world.Renewal.RowVersion, _world.Transactions);
        _world.Log.Clear();
        _world.Lease.Calls.Clear();

        var raiseOnly = await _world.RunAsync(plan, NewRun);
        var tasksOnly = await _world.RunAsync(plan.Only(Instruction, Due, Grace, Reminder), NewRun, finalDelivery: true);

        (raiseOnly.State, tasksOnly.State).Should().Be((PlanExecutionState.Executed, PlanExecutionState.Executed));
        raiseOnly.Intents![0].Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == raiseCode);
        tasksOnly.Intents!.Take(3).Should().OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == taskCode);
        _world.Members.Should().Equal(Reminder);
        (_world.Renewal.RowVersion, _world.Transactions).Should().Be((version, transactions));
        _world.Log.Should().NotContain("facts");
        _world.Lease.Calls.Should().BeEmpty();
    }

    [Fact(DisplayName = "405n: a plan is superseded for the period whose inputs changed; what the run wrote itself (row, Tasks, next date) is no change, so a redelivery finishes")]
    public async Task ARunsOwnWrites_DoNotSupersedeIt()
    {
        var plan = _world.Make();
        _world.BeforeCreate = c => c.Columns.TryGetValue(CreateTaskHandler.TypeCodeColumn, out var type) && Equals(type, RenewalWorld.DeadlineType)
            ? throw new TimeoutException("stopped before the due Task") : Task.CompletedTask;
        (await _world.RunAsync(plan, Run)).State.Should().Be(PlanExecutionState.Failed);
        _world.Members.Should().Equal(Instruction);
        _world.Renewals.Should().ContainSingle();

        _world.BeforeCreate = null;
        var again = await _world.RunAsync(plan, Run);

        again.State.Should().Be(PlanExecutionState.Executed);
        again.Intents!.Should().OnlyContain(i => i.Code == null);
        _world.Members.Should().Equal(Instruction, Due, Grace);
        _world.Transactions.Should().Be(1, "the period is written once");
    }

    [Theory(DisplayName = "405n: inputs that cannot be read or computed are never taken for equal: retried with nothing written, and the final delivery ends the execution Failed with the rest of the plan done")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task InputsThatCannotBeRead_AreRetried(bool faults, bool finalDelivery)
    {
        var plan = _world.Make(other: true);
        if (faults)
            _world.InputsFault = new TimeoutException("facts");
        else
            _world.Changed = n => n with { Facts = Spaarke.Rules.Evaluation.FactSnapshot.Create([]) };

        var result = await _world.RunAsync(plan, Run, finalDelivery);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalInputsUnavailable));
        result.Intents![0].Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.Failed) && i.Code == ExecutorCodes.RenewalInputsUnavailable);
        _world.Renewals.Should().BeEmpty();
        _world.Members.Should().Equal(finalDelivery ? [Reminder] : Array.Empty<string>());

        _world.InputsFault = null;
        _world.Changed = n => n;
        (await _world.RunAsync(plan, Run)).State.Should().Be(PlanExecutionState.Executed);
        _world.Members.Should().BeEquivalentTo([Instruction, Due, Grace, Reminder]);
    }

    private static Exception UnreadReinstatement() => new InvalidOperationException("facts", new IpReinstatementUnreadException());

    [Theory(DisplayName = "405d must-fire: the right's reinstatement cannot be read among the facts: the period's Tasks wait and the run is retried, in both positions of the renewal switch; the final delivery ends the execution Failed with the rest of the plan done, never executed, and a repeat makes what is left once")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task AReinstatementThatCannotBeRead_IsRetried(bool switchedOn, bool finalDelivery)
    {
        _world.SwitchedOn = switchedOn;
        var plan = _world.Make(other: true).Only(Instruction, Due, Reminder);
        _world.InputsFault = UnreadReinstatement();

        var result = await _world.RunAsync(plan, Run, finalDelivery);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalInputsUnavailable));
        result.Intents![0].Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.Failed) && i.Code == ExecutorCodes.RenewalInputsUnavailable);
        result.Reviews.Should().BeNull();
        _world.Members.Should().Equal(finalDelivery ? [Reminder] : Array.Empty<string>());

        _world.InputsFault = null;
        (await _world.RunAsync(plan, Run)).State.Should().Be(PlanExecutionState.Executed);
        _world.Members.Should().BeEquivalentTo([Instruction, Due, Reminder]);
    }

    [Theory(DisplayName = "405d must-fire: a run that wrote a Task, or an item that waits for a person, and then cannot read the right's reinstatement is repeated: what it wrote is there once, and the rest is made. In both positions of the renewal switch")]
    [InlineData(true, ContentGate.Auto)]
    [InlineData(true, ContentGate.Confirm)]
    [InlineData(false, ContentGate.Auto)]
    [InlineData(false, ContentGate.Confirm)]
    public async Task AReinstatementThatCannotBeReadHalfway_LeadsToNoSecondRow(bool switchedOn, ContentGate gate)
    {
        _world.SwitchedOn = switchedOn;
        var plan = _world.Make(other: true).Only(Instruction, Due, Reminder);
        // Another rule's Task first, then the period's two.
        plan = plan with { Plan = plan.Plan with { Intents = plan.Plan.Intents.OrderBy(i => i.MemberKey == Reminder ? 0 : 1).Select(i => i is CreateTaskIntent task ? task with { Gate = gate } : i).ToList() } };
        var run = _world.Store(plan, "first");
        var there = MadeRows().Count;
        var creates = 0;
        _world.BeforeCreate = _ =>
        {
            if (++creates == 2) // the instruction Task's; the due Task's pass reads next
                _world.InputsFault = UnreadReinstatement();
            return Task.CompletedTask;
        };

        var first = await _world.RunAsync(plan, run);

        (first.State, first.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalInputsUnavailable));
        var made = MadeRows();
        made.Should().HaveCount(there + 2, "the test's premise: two of the three were made");

        _world.BeforeCreate = null;
        _world.InputsFault = null;
        (await _world.RunAsync(plan, run)).State.Should().Be(PlanExecutionState.Executed);
        MadeRows().Should().HaveCount(there + 3).And.Contain(made);
        MadeRows().Select(r => r.GetAttributeValue<string>(EngineEventColumns.MemberKey)).Where(m => m is not null).Should().BeEquivalentTo([Reminder, Instruction, Due]);

        (await _world.RunAsync(plan, run)).State.Should().Be(PlanExecutionState.Executed);
        MadeRows().Should().HaveCount(there + 3);

        List<Entity> MadeRows() => _world.Events.Values.Where(r => r.Contains(EngineEventColumns.IntentKey)).ToList();
    }

    // ── A finished period ──

    [Theory(DisplayName = "405n must-fire: a period whose row is finished when a Task is about to be created gets no Task, whatever W3 answered; one that is open or on hold gets them")]
    [InlineData(IpFactCodes.OutcomePaid, true)]
    [InlineData(IpRenewalDecisionRules.OutcomeNotPayable, true)]
    [InlineData(IpFactCodes.OutcomeNotPaid, true)]
    [InlineData(IpFactCodes.OutcomeOnHold, false)]
    [InlineData(null, false)]
    public async Task AFinishedPeriod_GetsNoTask(long? outcome, bool finished)
    {
        await _world.RunAsync(_world.Make().Only(Raise), Run);
        _world.Write(_world.Renewal, IpRenewalDecisionRules.OutcomeColumn, outcome is { } o ? new OptionSetValue((int)o) : null);
        var tasksOnly = _world.Make(version: 4).Only(Instruction, Due, Grace); // nobody asks W3: the row itself decides

        var result = await _world.RunAsync(tasksOnly, NewRun);

        result.State.Should().Be(PlanExecutionState.Executed);
        if (finished)
        {
            result.Intents!.Should().HaveCount(3).And.OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodSettled);
            _world.Members.Should().BeEmpty();
            SaidOf(result, tasksOnly).Should().NotContain(d => d.Severity == RunDiagnosticSeverity.Review, "a settled period is information only");
        }
        else
        {
            _world.Members.Should().Equal(Instruction, Due, Grace);
        }
    }

    [Theory(DisplayName = "Row 135: a period whose own row is cancelled is finished with no agreed meaning: nothing is claimed or created for it, its intents say that a person must look, and the rest of the plan runs, in both positions of the renewal switch")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACancelledPeriod_IsShown_AndNothingOfItIsMade(bool switchedOn)
    {
        await _world.RunAsync(_world.Make().Only(Raise), Run);
        _world.Write(_world.Renewal, IpRenewalDecisionRules.OutcomeColumn, new OptionSetValue((int)IpRenewalDecisionRules.OutcomeCancelled));
        _world.SwitchedOn = switchedOn;
        var plan = _world.Make(version: 4, other: true); // made from the row as it is now
        var (version, transactions, claims) = (_world.Renewal.RowVersion, _world.Transactions, Claims());

        var result = await _world.RunAsync(plan, NewRun, finalDelivery: true);

        result.State.Should().Be(PlanExecutionState.Executed);
        if (switchedOn)
            result.Intents![0].Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodOutcomeUnknown);
        else
            result.Intents![0].State.Should().Be(nameof(IntentState.HeldNoHandler));
        result.Intents!.Skip(1).Take(3).Should().OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodOutcomeUnknown);
        result.Intents![4].State.Should().Be(nameof(IntentState.Applied));
        _world.Members.Should().Equal(Reminder);
        Claims().Should().Be(claims + 1, "only the other rule's Task is claimed");
        (_world.Renewal.RowVersion, _world.Transactions, _world.Renewals.Count).Should().Be((version, transactions, 1));
        var said = SaidOf(result, plan);
        said.Should().ContainSingle(d => d.Severity == RunDiagnosticSeverity.Review)
            .Which.Should().BeEquivalentTo(new RunDiagnostic(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review));
        RunDiagnostics.StatusOf(said).Should().Be(RulesRunStatus.CompletedWithDiagnostics);

        int Claims() => _world.Events.Values.Count(r => r.Contains(EngineEventColumns.IntentKey));
    }

    private static IReadOnlyList<RunDiagnostic> SaidOf(PlanExecutionResult result, RenewalWorld.MadePlan plan) =>
        RunDiagnostics.WithExecution([], result.Intents, plan.Inputs, result.Reviews, out _);

    [Fact(DisplayName = "405n must-fire (uac-r2 2026-12-22): a period that stands abandoned under the standing instruction gets no Task from an ordinary plan, with a code of its own, though nobody asks W3 (asked: DoNotRenewExecutionTests)")]
    public async Task AnOrdinaryPlan_OverAStandingAbandonment_CreatesNothing()
    {
        await _world.RunAsync(_world.Make().Only(Raise), Run);
        Decide(IpFactCodes.OutcomeAbandoned, IpRenewalDecisionRules.DecisionAbandon, IpRenewalDecisionRules.ActorStanding);

        var result = await _world.RunAsync(_world.Make(version: 4, other: true).Only(Instruction, Due, Grace, Reminder), NewRun);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Take(3).Should().OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodStandingAbandoned);
        _world.Members.Should().Equal(Reminder);
    }

    [Theory(DisplayName = "405n must-fire (uac-r2 2026-12-22): a row at the period's id that is not IP's own row of this right and period says neither finished nor open: no Task, a code of its own; once it is right again the next evaluation creates the Tasks")]
    [InlineData("a person made it", null)]
    [InlineData("made for a person", null)]
    [InlineData("about another right", null)]
    [InlineData("a person made it", IpFactCodes.OutcomePaid)] // what an untrusted row says about the outcome counts for nothing
    public async Task AnUntrustedRow_CreatesNothing(string kind, long? outcome)
    {
        await _world.RunAsync(_world.Make().Only(Raise), Run);
        var (row, person) = (_world.Renewal, new EntityReference("systemuser", RenewalWorld.Person));
        var (column, value) = kind switch
        {
            "a person made it" => (IpRenewalPeriodWriter.CreatedByColumn, person),
            "made for a person" => (IpRenewalPeriodWriter.CreatedOnBehalfByColumn, person),
            _ => (IpRenewalPeriodWriter.RightColumn, new EntityReference(IpRenewalPeriodWriter.RightTable, RenewalWorld.OtherRight)),
        };
        var before = row.GetAttributeValue<EntityReference>(column);
        row[column] = value;
        row[IpRenewalDecisionRules.OutcomeColumn] = Option(outcome);
        var tasksOnly = _world.Make(version: 4, other: true).Only(Instruction, Due, Grace, Reminder);

        var result = await _world.RunAsync(tasksOnly, NewRun);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Take(3).Should().OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodRowUntrusted);
        _world.Members.Should().Equal(Reminder);

        row[column] = before;
        row[IpRenewalDecisionRules.OutcomeColumn] = null;
        (await _world.RunAsync(tasksOnly, NewRun)).State.Should().Be(PlanExecutionState.Executed);
        _world.Members.Should().BeEquivalentTo([Reminder, Instruction, Due, Grace]);
    }

    [Theory(DisplayName = "405n must-fire (uac-r2 2026-12-22): an outcome this build does not know is neither finished nor open: nothing of the period is written, with a code of its own, by a plan made before it and by one made after it, and it is no retry")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task AnUnknownOutcome_WritesNothing(bool planMadeAfter, bool asksW3)
    {
        await _world.RunAsync(_world.Make().Only(Raise), Run);
        var plan = _world.Make(version: 4, other: true);
        _world.Write(_world.Renewal, IpRenewalDecisionRules.OutcomeColumn, Option(1));
        if (planMadeAfter)
            plan = _world.Make(version: 4, other: true);
        var (version, transactions) = (_world.Renewal.RowVersion, _world.Transactions);

        var result = await _world.RunAsync(asksW3 ? plan : plan.Only(Instruction, Due, Grace, Reminder), NewRun);

        plan.Inputs.Should().NotBeNull("the run is recorded, with no entry for this period when its row was unknown already");
        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.SkipLast(1).Should().HaveCount(asksW3 ? 4 : 3)
            .And.OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodOutcomeUnknown);
        _world.Members.Should().Equal(Reminder);
        (_world.Renewal.RowVersion, _world.Transactions).Should().Be((version, transactions));
    }

    [Theory(DisplayName = "405n must-fire: what arrives on the period's row between the guard's read and a Task's create is seen by the last read: that Task is not created")]
    [InlineData("paid", ExecutorCodes.PeriodSettled)]
    [InlineData("a person's Abandon", ExecutorCodes.PeriodSettled)]
    [InlineData("standing abandonment", ExecutorCodes.PeriodStandingAbandoned)]
    [InlineData("an outcome this build does not know", ExecutorCodes.PeriodOutcomeUnknown)]
    [InlineData("a person's row", ExecutorCodes.PeriodRowUntrusted)]
    [InlineData("on hold", null)]
    public async Task WhatArrivesBeforeTheCreate_IsSeen(string arrives, string? code)
    {
        var looks = 0;
        _world.BeforeRead = q =>
        {
            // The look-up of the due Task: each Task has two reads, its held items and its Task. The guard has read the row, and the create has not begun.
            if (RenewalWorld.NameOf(q) != "tasks" || ++looks != 4)
                return Task.CompletedTask;
            switch (arrives)
            {
                case "paid": Decide(IpFactCodes.OutcomePaid, IpRenewalDecisionRules.DecisionPay, IpRenewalDecisionRules.ActorUser); break;
                case "a person's Abandon": Decide(IpFactCodes.OutcomeAbandoned, IpRenewalDecisionRules.DecisionAbandon, IpRenewalDecisionRules.ActorUser); break;
                case "standing abandonment": Decide(IpFactCodes.OutcomeAbandoned, IpRenewalDecisionRules.DecisionAbandon, IpRenewalDecisionRules.ActorStanding); break;
                case "an outcome this build does not know": Decide(1, null, null); break;
                case "a person's row": _world.Renewal[IpRenewalPeriodWriter.CreatedByColumn] = new EntityReference("systemuser", RenewalWorld.Person); break;
                case "on hold": Decide(IpFactCodes.OutcomeOnHold, null, null); break;
            }

            return Task.CompletedTask;
        };

        var result = await _world.RunAsync(_world.Make().Only(Raise, Instruction, Due), Run);

        result.State.Should().Be(PlanExecutionState.Executed);
        looks.Should().Be(5, "the test's premise: these four, and the look at the open Tasks after the plan (405ap)");
        result.Intents![2].Should().Match<IntentOutcome>(i => i.Code == code && i.State == (code == null ? nameof(IntentState.Applied) : nameof(IntentState.NotChosen)));
        _world.Members.Should().Equal(code is null ? [Instruction, Due] : [Instruction]);
    }

    [Theory(DisplayName = "405n: the last read of the period's row fails: no Task is created and the run is retried; on the final delivery the rest of the plan runs and the execution ends Failed")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFailedLastRead_IsRetried(bool finalDelivery)
    {
        var plan = _world.Make(other: true).Only(Instruction, Due, Grace, Reminder); // nobody asks W3, so the by-id read is the guard's own
        _world.BeforeRead = q => RenewalWorld.NameOf(q) == "row" ? throw new TimeoutException("dataverse") : Task.CompletedTask;

        var first = await _world.RunAsync(plan, Run, finalDelivery);

        (first.State, first.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalInputsUnavailable));
        _world.Members.Should().Equal(finalDelivery ? [Reminder] : Array.Empty<string>());

        _world.BeforeRead = null;
        (await _world.RunAsync(plan, Run)).State.Should().Be(PlanExecutionState.Executed);
        _world.Members.Should().BeEquivalentTo([Instruction, Due, Grace, Reminder]);
    }

    [Fact(DisplayName = "405n (uac-r2 2026-12-22): a period whose Task a person deleted is not finished by that: the next evaluation creates that Task again, and only that one")]
    public async Task ADeletedTask_DoesNotFinishThePeriod()
    {
        await _world.RunAsync(_world.Make(version: 3), Run);
        _world.Events.Remove(_world.TaskRow(Due).Id);

        var result = await _world.RunAsync(_world.Make(version: 4), NewRun);

        result.Intents!.Skip(1).Select(i => i.Code).Should().Equal(ExecutorCodes.PeriodTaskExists, null, ExecutorCodes.PeriodTaskExists);
        _world.Members.Should().BeEquivalentTo([Instruction, Due, Grace]);
    }

    [Fact(DisplayName = "405n: the read just before a create fails: nothing is created and the run is retried; the retry creates the Tasks of the open period")]
    public async Task AFailedReadBeforeACreate_IsRetried()
    {
        var plan = _world.Make();
        _world.BeforeRead = q => RenewalWorld.NameOf(q) == "rows" && _world.Renewals.Count == 1 ? throw new TimeoutException("dataverse") : Task.CompletedTask;

        var first = await _world.RunAsync(plan, Run);

        (first.State, first.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalInputsUnavailable));
        _world.Renewals.Should().ContainSingle("the test's premise: the period was written, then the read failed");
        _world.Members.Should().BeEmpty();

        _world.BeforeRead = null;
        (await _world.RunAsync(plan, Run)).State.Should().Be(PlanExecutionState.Executed);
        _world.Members.Should().Equal(Instruction, Due, Grace);
    }

    // ── One Task per member ──

    [Theory(DisplayName = "405n G1 must-fire: the period's Tasks exist under an older rule version, open, closed or inactive: the new release creates none and names each")]
    [InlineData("open")]
    [InlineData("closed")]
    [InlineData("inactive")]
    public async Task TasksOfAnOlderVersion_AreThePeriodsTasks(string state)
    {
        await _world.RunAsync(_world.Make(version: 3), Run);
        var existing = new[] { Instruction, Due, Grace }.Select(m => _world.TaskRow(m)).ToList();
        foreach (var row in existing.Where(_ => state != "open"))
        {
            _world.Write(row, EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Completed), RenewalWorld.Person);
            _world.Write(row, EventStateColumns.StateCode, new OptionSetValue(state == "inactive" ? 1 : 0), RenewalWorld.Person);
        }

        var result = await _world.RunAsync(_world.Make(version: 4), NewRun);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Skip(1).Select(i => (i.State, i.Code, i.EventId)).Should().Equal(
            existing.Select(r => (nameof(IntentState.AlreadyApplied), (string?)ExecutorCodes.PeriodTaskExists, (Guid?)r.Id)));
        _world.Members.Should().Equal(Instruction, Due, Grace);
    }

    [Fact(DisplayName = "405n G1 must-not-fire: a due Task does not stand for the period's grace Task, though both have one type")]
    public async Task ADueTask_DoesNotSuppressTheGraceTask()
    {
        await _world.RunAsync(_world.Make(version: 3).Only(Raise, Due), Run);

        var result = await _world.RunAsync(_world.Make(version: 4), NewRun);

        result.Intents!.Select(i => (i.State, i.Code)).Should().Equal(
            (nameof(IntentState.Applied), null), (nameof(IntentState.Applied), null),
            (nameof(IntentState.AlreadyApplied), ExecutorCodes.PeriodTaskExists), (nameof(IntentState.Applied), null));
        _world.Members.Should().BeEquivalentTo([Due, Instruction, Grace]);
    }

    [Fact(DisplayName = "405n G1 must-fire: the period's Tasks, completed before the grace date with no renewal row, are found by the evaluation of another Action: no second one")]
    public async Task TheCompletionActionsEvaluation_CreatesNoSecondTask()
    {
        await _world.RunAsync(_world.Make().Only(Instruction, Due, Grace), Run);
        _world.Renewals.Should().BeEmpty("the test's premise: no renewal row was recorded");
        _world.Write(_world.TaskRow(Due), EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Completed), RenewalWorld.Person);

        var result = await _world.RunAsync(_world.Make(action: RenewalWorld.OtherAction), NewRun);

        result.Intents!.Skip(1).Should().HaveCount(3).And.OnlyContain(i => i.Code == ExecutorCodes.PeriodTaskExists);
        _world.Members.Should().Equal(Instruction, Due, Grace);
    }

    [Theory(DisplayName = "405n G1: a row that looks like the period's Task and is not the engine's own for it suppresses nothing; the Task is created and the row's id is in its outcome")]
    [InlineData("a person made it")]
    [InlineData("a person made it, and its Action is about another right")]
    public async Task ALookalike_DoesNotSuppressTheTask(string kind)
    {
        var from = _world.Make(version: 3);
        await _world.RunAsync(from.Only(Due), Run);
        var row = _world.TaskRow(Due);
        if (kind != "a person made it") // Task 405ag: a verified row of such an Action is the period's Task (MovedActionTests).
        {
            var other = Guid.NewGuid();
            _world.Events[other] = Copy(_world.Events[RenewalWorld.ActionId], other);
            _world.Events[other][EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", RenewalWorld.OtherRight);
            var rule = from.Plan.Intents[0].Rule;
            _world.Write(row, EngineEventColumns.SourceAction, new EntityReference(EngineEventColumns.Table, other), RenewalWorld.Person);
            row[EngineEventColumns.IntentKey] = IntentId.Compute(other.ToString("D"), rule, IntentKind.CreateTask, Due);
            row.Sealed();
        }

        row["createdby"] = new EntityReference("systemuser", RenewalWorld.Person);

        var result = await _world.RunAsync(_world.Make(version: 4).Only(Due), NewRun);

        var outcome = result.Intents!.Single();
        (outcome.State, outcome.Code, outcome.LookalikeEventId).Should().Be((nameof(IntentState.Applied), ExecutorCodes.PeriodTaskLookalike, row.Id));
        outcome.EventId.Should().NotBeNull().And.NotBe(row.Id);
        _world.Events.Should().ContainKey(outcome.EventId!.Value);
    }

    [Theory(DisplayName = "405h with 405n G1 must-fire: a row this application created that is not verified is never the period's Task and gives no second one: a code and its id, no retry; the rest of the plan runs")]
    [InlineData("its member was changed")]
    [InlineData("its member was changed to another's")]
    [InlineData("its Task type was changed")]
    [InlineData("its Task type and its member were changed")]
    [InlineData("its key was changed")]
    [InlineData("its source Action was changed")]
    [InlineData("its source Action is empty")]
    [InlineData("its source Action is empty and its member was changed")]
    [InlineData("its release was changed")]
    [InlineData("its rule was emptied")]
    [InlineData("its origin was changed")]
    [InlineData("it has no seal")]
    public async Task ATaskThatIsNotVerified_IsShownToAPerson_AndGivesNoSecond(string kind)
    {
        var made = kind == "its member was changed" ? Grace : Due;
        await _world.RunAsync(_world.Make(version: 3).Only(made), Run);
        var row = _world.TaskRow(made);
        void Set(string column, object? value) => _world.Write(row, column, value, RenewalWorld.Person);
        switch (kind)
        {
            case "its member was changed": Set(EngineEventColumns.MemberKey, Due); break;
            case "its member was changed to another's": Set(EngineEventColumns.MemberKey, "period:5/due"); break;
            case "its Task type was changed": Set(CreateTaskHandler.TypeCodeColumn, "PAT.OTHER"); break;
            case "its Task type and its member were changed":
                Set(CreateTaskHandler.TypeCodeColumn, "PAT.OTHER");
                Set(EngineEventColumns.MemberKey, "period:5/due");
                break;
            case "its key was changed": Set(EngineEventColumns.IntentKey, "another key"); break;
            case "its source Action was changed": Set(EngineEventColumns.SourceAction, new EntityReference(EngineEventColumns.Table, RenewalWorld.OtherAction)); break;
            case "its source Action is empty": Set(EngineEventColumns.SourceAction, null); break;
            case "its source Action is empty and its member was changed":
                Set(EngineEventColumns.SourceAction, null);
                Set(EngineEventColumns.MemberKey, "period:5/due");
                break;
            case "its release was changed": Set(EngineEventColumns.ReleaseId, "another-release"); break;
            case "its rule was emptied": Set(EngineEventColumns.RuleKey, null); break;
            case "its origin was changed": Set(EngineEventColumns.Source, new OptionSetValue(0)); break;
            case "it has no seal": Set(EngineEventColumns.EngineSeal, null); break;
        }

        var result = await _world.RunAsync(_world.Make(version: 4, other: true).Only(Due, Reminder), NewRun);

        result.State.Should().Be(PlanExecutionState.Executed, "another read would say the same");
        result.Intents![0].Should().Match<IntentOutcome>(i =>
            i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodTaskUnproven && i.LookalikeEventId == row.Id && i.EventId == null);
        result.Intents![1].State.Should().Be(nameof(IntentState.Applied));
        _world.Events.Values.Count(r => r.Contains(EngineEventColumns.MemberKey)).Should().Be(2, "the row and the other rule's Task");
    }

    [Theory(DisplayName = "405n G1 must-not-fire: two rules of one slot use one member with two Task types on purpose: each has its Task, and a later version of both finds both and makes no third")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoRulesOfOneSlot_EachHaveTheirTask(bool switchedOn)
    {
        const string second = "EP-PAT-ANNUITY-REPORT", type = "PAT.ANNUITY.REPORT";
        _world.SwitchedOn = switchedOn;
        RenewalWorld.MadePlan Both(int version)
        {
            var made = _world.Make(version: version).Only(Due);
            var first = (CreateTaskIntent)made.Plan.Intents.Single();
            var other = RenewalWorld.TaskOf(RenewalWorld.ActionId, first.Trace with { Rule = RenewalWorld.RuleOf(second, version) }, Due, type, first.DueDate!.Value);
            return made with
            {
                Plan = made.Plan with { Intents = [first, other] },
                Inputs = made.Inputs! with { Periods = [.. made.Inputs.Periods, .. made.Inputs.Periods.Where(p => p.Period == 4).Select(p => p with { RuleKey = second })] },
            };
        }

        var made = await _world.RunAsync(Both(3), Run);
        made.Intents!.Select(i => (i.State, i.Code)).Should().Equal((nameof(IntentState.Applied), null), (nameof(IntentState.Applied), null));
        var tasks = made.Intents!.Select(i => i.EventId).ToList();

        var later = await _world.RunAsync(Both(4), NewRun);

        later.Intents!.Select(i => (i.State, i.Code, i.EventId)).Should().Equal(tasks.Select(t => (nameof(IntentState.AlreadyApplied), (string?)ExecutorCodes.PeriodTaskExists, t)));
        _world.Members.Should().Equal(Due, Due);
    }

    [Fact(DisplayName = "405h with 405n G1 must-not-fire: a Task of another period that is not verified keeps nothing of this period from being created")]
    public async Task AnotherPeriodsTaskThatIsNotVerified_DoesNotSuppress()
    {
        await _world.RunAsync(_world.Make(version: 3, period: 5).Only("period:5/due"), Run);
        _world.Write(_world.TaskRow("period:5/due"), EngineEventColumns.ReleaseId, "another-release", RenewalWorld.Person);

        var result = await _world.RunAsync(_world.Make(version: 4).Only(Due), NewRun);

        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.Applied) && i.Code == null && i.LookalikeEventId == null);
    }

    [Theory(DisplayName = "405n G1 must-fire (uac-r2 2026-12-23): a Task whose source Action is empty and whose key proves nothing here answers 'cannot tell': no second Task, a code and its id, no retry; the period's other members are created")]
    [InlineData("open")]
    [InlineData("closed")]
    [InlineData("inactive")]
    public async Task ATaskWithNoSource_NotProven_CreatesNoSecond(string state)
    {
        await _world.RunAsync(_world.Make(action: RenewalWorld.OtherAction).Only(Due), Run); // its key is of the other Action, which its link no longer names
        var row = _world.TaskRow(Due);
        _world.Write(row, EngineEventColumns.SourceAction, null);
        if (state != "open")
            _world.Write(row, EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Completed), RenewalWorld.Person);
        if (state == "inactive")
            _world.Write(row, EventStateColumns.StateCode, new OptionSetValue(1), RenewalWorld.Person);

        var result = await _world.RunAsync(_world.Make(version: 4, other: true), NewRun);

        result.State.Should().Be(PlanExecutionState.Executed, "another read would say the same");
        result.Intents![2].Should().Match<IntentOutcome>(i =>
            i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodTaskUnproven && i.LookalikeEventId == row.Id && i.EventId == null);
        _world.Members.Should().BeEquivalentTo([Due, Instruction, Grace, Reminder]);
    }

    [Theory(DisplayName = "405n G1 must-not-fire (uac-r2 2026-12-23): a row with no source Action that fails the trust check stays a look-alike: the Task is created")]
    [InlineData("createdby")]
    [InlineData("createdonbehalfby")]
    public async Task AnUntrustedTaskWithNoSource_SuppressesNothing(string column)
    {
        await _world.RunAsync(_world.Make(action: RenewalWorld.OtherAction).Only(Due), Run);
        var row = _world.TaskRow(Due);
        _world.Write(row, EngineEventColumns.SourceAction, null);
        row[column] = new EntityReference("systemuser", RenewalWorld.Person);

        var result = await _world.RunAsync(_world.Make(version: 4).Only(Due), NewRun);

        result.Intents!.Single().Should().Match<IntentOutcome>(i =>
            i.State == nameof(IntentState.Applied) && i.Code == ExecutorCodes.PeriodTaskLookalike && i.LookalikeEventId == row.Id);
        _world.Members.Should().Equal(Due, Due);
    }

    [Fact(DisplayName = "405n G1 (uac-r2 2026-12-23): the period's proven Task answers, whatever other row has no source Action")]
    public async Task AProvenTask_WinsOverAnUnprovenOne()
    {
        await _world.RunAsync(_world.Make(version: 3).Only(Due), Run);
        var proven = _world.TaskRow(Due);
        foreach (var id in new[] { Guid.Parse("00000000-0000-4000-8000-000000000001"), Guid.Parse("ffffffff-ffff-4fff-bfff-ffffffffffff") }) // read before it and after it
        {
            var other = Copy(proven, id);
            other[EngineEventColumns.SourceAction] = null;
            other[EngineEventColumns.IntentKey] = "another key";
            _world.Events[id] = other;
        }

        var result = await _world.RunAsync(_world.Make(version: 4).Only(Due), NewRun);

        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.Code == ExecutorCodes.PeriodTaskExists && i.EventId == proven.Id);
    }

    [Theory(DisplayName = "405n G1 must-not-fire: a Task of another right or another period is not the period's, and is no look-alike")]
    [InlineData("right")]
    [InlineData("period")]
    public async Task AnotherPeriodsTask_DoesNotSuppress(string other)
    {
        await _world.RunAsync(_world.Make(version: 3, period: other == "period" ? 5 : RenewalWorld.Period).Only(Due, "period:5/due"), Run);
        var row = _world.Events.Values.Single(r => r.Contains(EngineEventColumns.MemberKey));
        if (other == "right")
            row[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, RenewalWorld.OtherRight);
        row.Sealed();

        var result = await _world.RunAsync(_world.Make(version: 4).Only(Due), NewRun);

        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.Applied) && i.Code == null && i.LookalikeEventId == null);
    }

    [Fact(DisplayName = "405n G1: the look-up does not answer a held item as the period's Task; the evaluation of another rule version plans the item again and makes no Task beside it (slice 2g)")]
    public async Task AHeldItem_IsNotThePeriodsTask()
    {
        var held = _world.Make(version: 3).Only(Due);
        held = held with { Plan = held.Plan with { Intents = held.Plan.Intents.Select(i => i with { Gate = Spaarke.Rules.Model.ContentGate.Confirm }).ToList() } };
        (await _world.RunAsync(held, _world.Store(held, "first"))).Intents!.Single().State.Should().Be(nameof(IntentState.AwaitingConfirmation), "the test's premise");
        var plan = _world.Make(version: 4).Only(Due);
        var found = await new RenewalPeriodTaskGuard(_world.Entities.Object, NullLogger<RenewalPeriodTaskGuard>.Instance)
            .FindAsync(_world.RequestOf(plan, NewRun), (CreateTaskIntent)plan.Plan.Intents.Single(), null, CancellationToken.None);

        var result = await _world.RunAsync(plan, NewRun);

        found.Should().Be(default(PeriodTaskLookup));
        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.AwaitingConfirmation) && i.Code == ExecutorCodes.HeldItemUpdated && i.LookalikeEventId == null);
        _world.Members.Should().BeEmpty();
    }

    [Fact(DisplayName = "405n G1: a Task that appears after the plan began is seen by the look-up just before that member's create")]
    public async Task ATaskThatAppears_IsSeenByTheNextLook()
    {
        Guid? made = null;
        _world.BeforeCreate = async c =>
        {
            if (made is not null || !Equals(c.Columns.GetValueOrDefault(CreateTaskHandler.TypeCodeColumn), RenewalWorld.DeadlineType))
                return;
            made = Guid.Empty;
            // Another run that holds no lease here: the store answers it directly.
            var newer = _world.Make(version: 4).Plan.Intents.OfType<CreateTaskIntent>().Single(i => i.MemberKey == Grace);
            var request = _world.RequestOf(_world.Make(version: 4), NewRun);
            var create = PlanExecutor.ClaimOf(request, newer, newer.Gate, OutcomeApplyMode.Apply, new CreateTaskHandler().ClaimColumns(new OutcomeContext(
                request, newer, newer.Gate, new EngineRunRoute(EngineRunKind.Evaluation, NewRun))), GateSettings.None, decidedOn: null);
            made = (await _world.CreateAsync(new EngineRunRoute(EngineRunKind.Evaluation, NewRun), create, null, CancellationToken.None)).EventId;
        };

        var result = await _world.RunAsync(_world.Make(version: 3), Run);

        result.Intents![3].Should().Match<IntentOutcome>(i => i.Code == ExecutorCodes.PeriodTaskExists && i.EventId == made);
        _world.Members.Should().BeEquivalentTo([Instruction, Due, Grace]);
    }

    [Theory(DisplayName = "405n G1: a look-up that faults creates nothing and is retried; on the final delivery the rest of the plan runs and the execution ends Failed")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFaultedLookUp_CreatesNothing(bool finalDelivery)
    {
        _world.BeforeRead = q => RenewalWorld.NameOf(q) == "tasks" ? throw new TimeoutException("dataverse") : Task.CompletedTask;
        var plan = _world.Make(other: true);

        var result = await _world.RunAsync(plan, Run, finalDelivery);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.PeriodTasksUnread));
        _world.Members.Should().Equal(finalDelivery ? [Reminder] : Array.Empty<string>());

        _world.BeforeRead = null;
        (await _world.RunAsync(plan, Run)).State.Should().Be(PlanExecutionState.Executed);
        _world.Members.Should().BeEquivalentTo([Instruction, Due, Grace, Reminder]);
    }

    // ── 405ap: the period's open work, before a do-not-pay record ──

    public static TheoryData<int, bool, bool> UnreadOpenWork()
    {
        var data = new TheoryData<int, bool, bool>();
        foreach (var read in new[] { 1, 2 })
            foreach (var faults in new[] { true, false })
                foreach (var finalDelivery in new[] { false, true })
                    data.Add(read, faults, finalDelivery);
        return data;
    }

    [Theory(DisplayName = "405ap must-fire: the period's open work cannot be read, or there are more rows than one read returns, when the side is chosen or just before the record's create: neither side, and the run is retried; on the final delivery the rest of the plan runs and the execution ends Failed")]
    [MemberData(nameof(UnreadOpenWork))]
    public async Task OpenWorkThatIsNotRead_CreatesNeitherSide(int read, bool faults, bool finalDelivery)
    {
        var plan = Alternatives(_world.Make(other: true).Only(Raise, Due, Grace, Reminder));
        ClientDoesNotRenew();
        var reads = 0;
        _world.BeforeRead = q => RenewalWorld.NameOf(q) == "tasks" && ++reads == read && faults ? throw new TimeoutException("dataverse") : Task.CompletedTask;
        _world.HasMore = q => RenewalWorld.NameOf(q) == "tasks" && reads == read && !faults;

        var first = await _world.RunAsync(plan, Run, finalDelivery);

        reads.Should().Be(read, "the test's premise");
        (first.State, first.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.PeriodTasksUnread));
        first.Intents!.Skip(1).Take(3).Should().OnlyContain(i => i.State == nameof(IntentState.Failed) || i.State == nameof(IntentState.NotReached));
        _world.Members.Should().Equal(finalDelivery ? [Reminder] : Array.Empty<string>());

        (_world.BeforeRead, _world.HasMore) = (null, null);
        (await _world.RunAsync(plan, Run)).State.Should().Be(PlanExecutionState.Executed);
        _world.Members.Should().BeEquivalentTo([Record, Reminder]);
    }

    [Theory(DisplayName = "405ap must-not-fire: what is not the period's open work leaves the record to be made: an open Task of another right, of another period, or of another member with the same Task type; a closed Task of another version; a verified Task of another right under the plan's own key")]
    [InlineData("another right")]
    [InlineData("another right, under the plan's own key")]
    [InlineData("another period")]
    [InlineData("another member")]
    [InlineData("completed")]
    [InlineData("inactive")]
    public async Task WhatIsNotThePeriodsOpenWork_DoesNotCount(string kind)
    {
        var ownKey = kind == "another right, under the plan's own key";
        var row = await MadeAsync(Due, ownKey ? 4 : 3);
        switch (kind)
        {
            case "another right" or "another right, under the plan's own key":
                row[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, RenewalWorld.OtherRight);
                break;
            case "another period": Rename(row, "period:5/due"); break;
            case "another member": Rename(row, Reminder); break;
            case "completed": _world.Write(row, EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Completed), RenewalWorld.Person); break;
            case "inactive": _world.Write(row, EventStateColumns.StateCode, new OptionSetValue(1), RenewalWorld.Person); break;
        }

        row.Sealed();
        var result = await AbandonedAsync();

        RecordIsMade(result);
    }

    [Theory(DisplayName = "405ap must-fire: an open row of the period that is not verified, or a Task of the same rule and member with another Task type, gives neither side, with its own code, and is shown and left as it is")]
    [InlineData("its release was changed", ExecutorCodes.PeriodTaskUnproven)]
    [InlineData("its member was changed", ExecutorCodes.PeriodTaskUnproven)]
    [InlineData("its right was changed", ExecutorCodes.PeriodAbandoned)]
    [InlineData("its key is not the one of its rule and member", ExecutorCodes.PeriodTaskUnproven)]
    [InlineData("another Task type", ExecutorCodes.PeriodTaskOtherType)]
    public async Task AnOpenRowThatCannotBeTheOpenSide_GivesNeither(string kind, string code)
    {
        var row = await MadeAsync(Due);
        switch (kind)
        {
            case "its release was changed": row[EngineEventColumns.ReleaseId] = "another-release"; break;
            case "its member was changed": row[EngineEventColumns.MemberKey] = "period:5/due"; break;
            case "its right was changed": row[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, RenewalWorld.OtherRight); break;
            case "its key is not the one of its rule and member":
                row[EngineEventColumns.IntentKey] = new string('a', 64);
                row.Sealed();
                break;
            case "another Task type":
                row[CreateTaskHandler.TypeCodeColumn] = "PAT.OTHER";
                row.Sealed();
                break;
        }

        var before = Copy(row, row.Id);

        var result = await AbandonedAsync();

        if (code == ExecutorCodes.PeriodAbandoned) // Under another key, a row that names another right is that right's.
            RecordIsMade(result);
        else
            NeitherSide(result, code, row);
        row.Attributes.Should().BeEquivalentTo(before.Attributes);
    }

    [Theory(DisplayName = "405ap must-fire: a closed Task of one version beside an open Task, or beside an open row that is not verified, of another: the open one decides, whatever the order of the ids")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task OpenWorkDecidesBesideAClosedTask(bool verified, bool closedFirst)
    {
        var made = await MadeAsync(Due, 2);
        _world.Events.Remove(made.Id);
        Guid low = Guid.Parse("00000000-0000-4000-8000-000000000001"), high = Guid.Parse("ffffffff-ffff-4fff-bfff-ffffffffffff");
        var closed = Copy(made, closedFirst ? low : high);
        closed[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Completed);
        var open = Copy(made, closedFirst ? high : low);
        open[EngineEventColumns.RuleVersion] = "3";
        open[EngineEventColumns.IntentKey] = IntentId.Compute(RenewalWorld.ActionId.ToString("D"), RenewalWorld.RuleOf(RenewalWorld.RuleKey, 3), IntentKind.CreateTask, Due);
        _world.Events.Add(closed.Id, closed.Sealed());
        _world.Events.Add(open.Id, open.Sealed());
        if (!verified)
            open[EngineEventColumns.ReleaseId] = "another-release";

        var result = await AbandonedAsync();

        NeitherSide(result, verified ? ExecutorCodes.PeriodOpenSideKept : ExecutorCodes.PeriodTaskUnproven, open);
    }

    [Theory(DisplayName = "405ap: every open Task of the period and its slot's rules counts, the plan's own rule or not: the instruction Task, a grace Task the plan does not hold, a Task under another mark, and one of another rule of the slot")]
    [InlineData("instruction")]
    [InlineData("grace")]
    [InlineData("another mark")]
    [InlineData("another rule of the slot")]
    public async Task EveryOpenTaskOfThePeriod_Counts(string kind)
    {
        const string second = "EP-PAT-ANNUITY-REPORT";
        var row = await MadeAsync(kind switch { "instruction" => Instruction, "grace" => Grace, _ => Due });
        if (kind == "another mark")
            Rename(row, "period:4~4051ee00aaaa4000800000000000c106/due");
        else if (kind == "another rule of the slot")
            Rename(row, Due, second, "PAT.ANNUITY.REPORT");
        row.Sealed();

        var result = await AbandonedAsync(plan => plan with
        {
            Inputs = plan.Inputs! with { Periods = [.. plan.Inputs.Periods, .. plan.Inputs.Periods.Select(p => p with { RuleKey = second })] },
        });

        NeitherSide(result, ExecutorCodes.PeriodOpenSideKept, row);
    }

    [Theory(DisplayName = "405ap (uac-r2, 2026-12-28): an open Task or held item of the period whose rule is in another slot of the content in force does not count, also with the part and Task type of a Task of the plan")]
    [InlineData(Due, RenewalWorld.DeadlineType)]
    [InlineData(Due, "PAT.OTHER")]
    [InlineData(Grace, RenewalWorld.DeadlineType)]
    [InlineData(Due, null)]
    public async Task ATaskOfARuleInAnotherSlot_DoesNotCount(string member, string? type)
    {
        await OfRuleAsync(member, "EP-PAT-OTHER-SLOT", type);
        _world.RuleSlots["EP-PAT-OTHER-SLOT"] = "ANOTHER";

        var result = await AbandonedAsync();

        RecordIsMade(result, others: type is null ? 0 : 1);
    }

    [Theory(DisplayName = "405ap (uac-r2, 2026-12-28): an open Task or held item of the period whose rule is in no slot of the content in force gives neither side and is shown, whatever its part and Task type; so does one of a rule of the slot that planned nothing now")]
    [InlineData(Due, RenewalWorld.DeadlineType, false)]
    [InlineData(Due, "PAT.OTHER", false)]
    [InlineData(Grace, RenewalWorld.DeadlineType, false)]
    [InlineData(Grace, "PAT.OTHER", false)]
    [InlineData(Due, null, false)]
    [InlineData(Grace, "PAT.OTHER", true)]
    public async Task ATaskOfARuleThatLeftTheSlot_GivesNeitherSide(string member, string? type, bool ofTheSlot)
    {
        var row = await OfRuleAsync(member, "EP-PAT-ANNUITY-BEFORE", type);
        if (ofTheSlot)
            _world.RuleSlots["EP-PAT-ANNUITY-BEFORE"] = "RENEWAL";

        var result = await AbandonedAsync();

        NeitherSide(result, ExecutorCodes.PeriodOpenSideKept, row);
    }

    [Fact(DisplayName = "405ap must-fire: when the slot of an open Task's rule cannot be read now, neither side is made and the run is retried")]
    public async Task ASlotThatIsNotRead_CreatesNeitherSide()
    {
        await OfRuleAsync(Due, "EP-PAT-ANNUITY-BEFORE", RenewalWorld.DeadlineType);
        _world.RuleSlotsFault = new TimeoutException("content");

        var result = await AbandonedAsync();

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.PeriodTasksUnread));
        _world.Members.Should().Equal(Due);
    }

    [Fact(DisplayName = "405ap must-fire: a release is in force and cannot be loaded now: whose an open Task is cannot be told, so neither side is made and the run is retried; once the release loads, the run has its answer")]
    public async Task AReleaseThatCannotBeLoaded_CreatesNeitherSide()
    {
        var row = await OfRuleAsync(Due, "EP-PAT-ANNUITY-BEFORE", RenewalWorld.DeadlineType);
        var store = new Tests.Services.Rules.Store.RulesStoreRig();
        (await store.ImportAsync()).Outcome.Should().Be(Sprk.Bff.Api.Services.Rules.Store.ReleaseImportOutcome.Applied);
        store.Files.Dataverse.Rows.TryRemove(Tests.Services.Rules.Store.RulesStoreRig.ManifestFileId, out var manifest).Should().BeTrue();
        store.Cache.Invalidate(EvaluateActionJobHandler.TenantKey);
        _world.Rules = store.Store;

        var unread = await AbandonedAsync();

        (unread.State, unread.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.PeriodTasksUnread));
        _world.Members.Should().Equal(Due);

        store.Files.Dataverse.Rows[manifest!.Id] = manifest;
        NeitherSide(await AbandonedAsync(), ExecutorCodes.PeriodOpenSideKept, row);
    }

    [Fact(DisplayName = "405ap: the slot of a rule is the one of the release in force: none before a release, then the release's own for each of its rules, and none for a rule it does not hold")]
    public async Task TheSlotsAreTheOnesOfTheReleaseInForce()
    {
        var store = new Tests.Services.Rules.Store.RulesStoreRig();
        var reader = new RenewalInputsReader(_world.Entities.Object, new ServiceCollection().AddSingleton(store.Store).BuildServiceProvider(), store.Time,
            RenewalGuards.Switch(true), NullLogger<RenewalInputsReader>.Instance);
        (await reader.ReadRuleSlotsAsync(CancellationToken.None)).Should().BeEmpty();

        (await store.ImportAsync()).Outcome.Should().Be(Sprk.Bff.Api.Services.Rules.Store.ReleaseImportOutcome.Applied);

        var slots = await reader.ReadRuleSlotsAsync(CancellationToken.None);
        slots["US-PAT-MAINT-FEE"].Distinct().Should().ContainSingle().Which.Should().NotBeNullOrWhiteSpace();
        slots["US-PAT-MAINT-FEE-DISCOUNTED"].Distinct().Should().Equal(slots["US-PAT-MAINT-FEE"].Distinct());
        slots[RenewalWorld.RuleKey + "-OF-NO-RELEASE"].Should().BeEmpty();
    }

    /// <summary>An open Task of <paramref name="member"/>, or with no <paramref name="type"/> an open held item, that <paramref name="rule"/> made.</summary>
    private async Task<Entity> OfRuleAsync(string member, string rule, string? type)
    {
        var row = await MadeAsync(member);
        Rename(row, member, rule, type);
        if (type is null)
        {
            row.Attributes.Remove(CreateTaskHandler.TypeCodeColumn);
            row[EngineEventColumns.ConfirmationState] = new OptionSetValue((int)EngineConfirmationState.Pending);
        }

        return row.Sealed();
    }

    [Theory(DisplayName = "405ap with 405ag: an open Task whose own Action is about another right now, or about none, still counts, and is shown with that code too; an Action that cannot be read is a retry")]
    [InlineData("moved", ExecutorCodes.PeriodTaskActionMoved)]
    [InlineData("no right", ExecutorCodes.ActionWithoutRight)]
    [InlineData("unread", null)]
    public async Task AnOpenTaskWhoseActionIsElsewhere_Counts(string kind, string? code)
    {
        await _world.RunAsync(_world.Make(version: 3, action: RenewalWorld.OtherAction).Only(Due), Run);
        var row = _world.TaskRow(Due);
        if (kind == "unread")
            _world.BeforeRow = (_, id) => id == RenewalWorld.OtherAction ? throw new TimeoutException("dataverse") : Task.CompletedTask;
        else
            _world.Events[RenewalWorld.OtherAction][EngineEventRegardingLock.RightColumn] = kind == "moved" ? new EntityReference("sprk_ipright", RenewalWorld.OtherRight) : null;

        var result = await AbandonedAsync();

        if (code is null)
        {
            (result.State, result.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.PeriodTasksUnread));
            _world.Members.Should().Equal(Due);
            return;
        }

        result.Intents!.Skip(1).Should().OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodOpenSideKept && i.LookalikeEventId == row.Id);
        result.Reviews!.Select(r => (r.Code, r.RowIds!.Single())).Should().BeEquivalentTo([(ExecutorCodes.PeriodOpenSideKept, row.Id), (code, row.Id)]);
        _world.Members.Should().Equal(Due);
    }

    private const string Record = Raise + "/do-not-pay";

    /// <summary>The Task of <paramref name="member"/>, made by an earlier evaluation under <paramref name="version"/> of the rule.</summary>
    private async Task<Entity> MadeAsync(string member, int version = 3)
    {
        await _world.RunAsync(_world.Make(version: version).Only(member), Run);
        return _world.TaskRow(member);
    }

    /// <summary>Gives <paramref name="row"/> another member, rule or Task type, with the key an evaluation would have given it. The caller seals it.</summary>
    private static void Rename(Entity row, string member, string rule = RenewalWorld.RuleKey, string? type = null)
    {
        row[EngineEventColumns.MemberKey] = member;
        row[EngineEventColumns.RuleKey] = rule;
        row[CreateTaskHandler.TypeCodeColumn] = type ?? row[CreateTaskHandler.TypeCodeColumn];
        row[EngineEventColumns.IntentKey] = IntentId.Compute(RenewalWorld.ActionId.ToString("D"), RenewalWorld.RuleOf(rule, 3), IntentKind.CreateTask, member);
    }

    private void ClientDoesNotRenew() => _world.Rights[RenewalWorld.RightId][IpRenewalDecisionWriter.InstructionColumn] = new OptionSetValue(659490002);

    /// <summary>An evaluation under version 4 of the rule, whose plan has the due Task and the record as the period's alternatives, when IP confirms the abandonment.</summary>
    private Task<PlanExecutionResult> AbandonedAsync(Func<RenewalWorld.MadePlan, RenewalWorld.MadePlan>? with = null)
    {
        ClientDoesNotRenew();
        var plan = Alternatives(_world.Make(version: 4).Only(Raise, Due));
        return _world.RunAsync(with is null ? plan : with(plan), NewRun);
    }

    private static RenewalWorld.MadePlan Alternatives(RenewalWorld.MadePlan plan)
    {
        var due = plan.Plan.Intents.OfType<CreateTaskIntent>().Single(i => i.MemberKey == Due);
        var record = due with
        {
            MemberKey = Record,
            IntentId = IntentId.Compute(plan.Plan.Source!.ActionId, due.Rule, IntentKind.CreateTask, Record),
            Alternative = PlanAlternative.DoNotPayRecord,
            ClosedOutcome = ContentCompletionOutcome.Abandoned,
        };
        return plan with
        {
            Plan = plan.Plan with
            {
                Intents = plan.Plan.Intents.SelectMany(i => i switch
                {
                    RaiseRenewalIntent => new[] { i, record },
                    CreateTaskIntent task when task.MemberKey.StartsWith(Raise + "/", StringComparison.Ordinal) => [task with { Alternative = PlanAlternative.OpenTasks }],
                    _ => [i],
                }).ToList(),
            },
        };
    }

    private void RecordIsMade(PlanExecutionResult result, int others = 1)
    {
        result.State.Should().Be(PlanExecutionState.Executed, result.Code);
        result.Intents!.Skip(1).Select(i => (i.State, i.Code)).Should().Equal((nameof(IntentState.Applied), null), (nameof(IntentState.NotChosen), ExecutorCodes.PeriodAbandoned));
        result.Reviews.Should().BeNull();
        _world.Members.Should().HaveCount(1 + others).And.Contain(Record);
    }

    private void NeitherSide(PlanExecutionResult result, string code, Entity row)
    {
        result.State.Should().Be(PlanExecutionState.Executed, result.Code);
        result.Intents!.Skip(1).Should().HaveCount(2).And.OnlyContain(i =>
            i.State == nameof(IntentState.NotChosen) && i.Code == code && i.EventId == null && i.LookalikeEventId == row.Id);
        result.Reviews!.Select(r => (r.Code, r.RowIds!.Single())).Should().Equal((code, row.Id));
        _world.Members.Should().NotContain(Record);
    }

    // ── The lease ──

    [Theory(DisplayName = "405n lease must-fire: lost, or its store not reachable, just before a write: nothing more is written there, and the retry creates the rest once")]
    [InlineData("acquire", 1, false)]
    [InlineData("renew", 1, false)] // before W3
    [InlineData("renew", 3, false)] // before the due Task
    [InlineData("renew", 3, true)]
    public async Task ALeaseThatIsNotThere_StopsTheWrite(string operation, int time, bool lost)
    {
        var ours = RenewalRightGuard.LeaseIdOf(RenewalWorld.RightId);
        var seen = 0;
        _world.Lease.Fails = (o, id) =>
        {
            if (o != operation || id != ours || ++seen != time)
                return false;
            if (lost)
                _world.Lease.Advance(TimeSpan.FromHours(1));
            return !lost;
        };
        var plan = _world.Make();

        var first = await _world.RunAsync(plan, Run);

        (first.State, first.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalLeaseUnavailable));
        _world.Renewals.Should().HaveCount(operation == "renew" && time > 1 ? 1 : 0);
        _world.Members.Should().Equal(time == 3 ? [Instruction] : Array.Empty<string>());

        _world.Lease.Fails = null;
        (await _world.RunAsync(plan, Run)).State.Should().Be(PlanExecutionState.Executed);
        _world.Members.Should().Equal(Instruction, Due, Grace);
        _world.Renewals.Should().ContainSingle();
    }

    [Theory(DisplayName = "405n lease: not available on the final delivery ends the execution Failed, never Executed, with the rest of the plan done")]
    [InlineData("acquire")]
    [InlineData("renew")]
    public async Task ALeaseThatIsNotThere_OnTheFinalDelivery_EndsFailed(string operation)
    {
        _world.Lease.Fails = (o, id) => o == operation && id == RenewalRightGuard.LeaseIdOf(RenewalWorld.RightId);

        var result = await _world.RunAsync(_world.Make(other: true), Run, finalDelivery: true);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalLeaseUnavailable));
        _world.Renewals.Should().BeEmpty();
        _world.Members.Should().Equal(Reminder);
    }

    [Fact(DisplayName = "405n: two runs of one right at the same moment give one set of Tasks: the second waits for its retry")]
    public async Task TwoRunsAtOnce_GiveOneSetOfTasks()
    {
        PlanExecutionResult? second = null;
        var newer = _world.Make(version: 4);
        _world.BeforeCreate = async _ =>
        {
            _world.BeforeCreate = null;
            second = await _world.RunAsync(newer, NewRun);
        };

        var first = await _world.RunAsync(_world.Make(version: 3), Run);

        first.State.Should().Be(PlanExecutionState.Executed);
        (second!.State, second.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalLeaseUnavailable));
        (await _world.RunAsync(newer, NewRun)).State.Should().Be(PlanExecutionState.Executed);
        _world.Members.Should().Equal(Instruction, Due, Grace);
        _world.Renewals.Should().ContainSingle();
    }

    // ── An old plan and a new one ──

    [Theory(DisplayName = "405n: an old and a new plan of one right, in both orders: the newer dates stand on the row, and an old plan that comes second changes no Task")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OldAndNewPlan_TheNewerDatesStand(bool oldFirst)
    {
        var old = _world.Make(version: 3);
        if (oldFirst)
            await _world.RunAsync(old, Run);
        _world.Grant = RenewalWorld.NewGrant;
        (await _world.RunAsync(_world.Make(version: 4), NewRun)).State.Should().Be(PlanExecutionState.Executed);
        _world.DueOnRow.Should().Be(NewDue);
        var tasks = Versions();

        var again = await _world.RunAsync(old, Run);

        again.Intents!.Should().OnlyContain(i => i.Code == ExecutorCodes.RenewalSuperseded);
        _world.DueOnRow.Should().Be(NewDue);
        Versions().Should().Equal(tasks);
        _world.Members.Should().HaveCount(3);
    }

    [Theory(DisplayName = "405n must-fire: the old plan pauses between its comparison and its write until its lease has ended and the new plan has finished: it writes nothing, and its retry is superseded")]
    [InlineData(1)] // before the period's row
    [InlineData(3)] // before the due Task
    public async Task AnOldPlanPausedAfterItsComparison_WritesNothing(int pauseAt)
    {
        var old = _world.Make(version: 3);
        var passes = 0;
        _world.AfterInputs = async () =>
        {
            if (++passes != pauseAt)
                return;
            _world.AfterInputs = null;
            _world.Lease.Advance(TimeSpan.FromMinutes(3));
            _world.Grant = RenewalWorld.NewGrant;
            var newer = _world.Make(version: 4);
            (await _world.RunAsync(pauseAt == 1 ? newer : newer.Only(Raise), NewRun)).State.Should().Be(PlanExecutionState.Executed);
        };

        var paused = await _world.RunAsync(old, Run);

        paused.State.Should().Be(PlanExecutionState.Failed);
        paused.Code.Should().Be(ExecutorCodes.RenewalLeaseUnavailable);
        _world.DueOnRow.Should().Be(NewDue);
        var tasks = Versions();
        _world.Members.Should().HaveCount(pauseAt == 1 ? 3 : 1, "the due Task the old plan was about to create is not there");

        (await _world.RunAsync(old, Run)).Intents!.Should().OnlyContain(i => i.Code == ExecutorCodes.RenewalSuperseded);
        _world.DueOnRow.Should().Be(NewDue);
        Versions().Should().Equal(tasks);
    }

    [Theory(DisplayName = "405n with W3's row state, must-fire: the old plan pauses inside W3, before W3 reads the row, and the new plan writes it: ip_renewal.changed, the newer dates stand, and the retry is superseded")]
    [InlineData(true)]
    [InlineData(false)] // "no row" was the state
    public async Task AnOldPlanPausedInsideW3_IsAnsweredChanged(bool rowExists)
    {
        if (rowExists)
            await _world.RunAsync(_world.Make(version: 2).Only(Raise), Guid.NewGuid());
        var old = _world.Make(version: 3);
        InsideW3(async () =>
        {
            _world.Lease.Advance(TimeSpan.FromMinutes(3));
            _world.Grant = RenewalWorld.NewGrant;
            (await _world.RunAsync(_world.Make(version: 4), NewRun)).State.Should().Be(PlanExecutionState.Executed);
        });

        var paused = await _world.RunAsync(old, Run, finalDelivery: true);

        (paused.State, paused.Code).Should().Be((PlanExecutionState.Failed, IpRenewalPeriodRules.ChangedCode));
        _world.DueOnRow.Should().Be(NewDue);
        _world.Members.Should().HaveCount(3);

        (await _world.RunAsync(old, Run)).Intents!.Should().OnlyContain(i => i.Code == ExecutorCodes.RenewalSuperseded);
        _world.DueOnRow.Should().Be(NewDue);
    }

    [Theory(DisplayName = "405n with W3's row state: the new plan pauses inside W3 and the old plan, compared before the change, writes first: ip_renewal.changed, and the retry is equal and writes the newer dates")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ANewPlanPausedInsideW3_WritesOnItsRetry(bool rowExists)
    {
        if (rowExists)
            await _world.RunAsync(_world.Make(version: 2).Only(Raise), Guid.NewGuid());
        var old = _world.Make(version: 3).Only(Raise);
        _world.Grant = RenewalWorld.NewGrant;
        var plan = _world.Make(version: 4);
        var calls = 0;
        InsideW3(async () =>
        {
            calls++;
            _world.Lease.Advance(TimeSpan.FromMinutes(3));
            _world.Grant = RenewalWorld.OldGrant; // what the old plan's comparison read
            (await _world.RunAsync(old, Run)).State.Should().Be(PlanExecutionState.Executed);
            _world.Grant = RenewalWorld.NewGrant;
            _world.DueOnRow.Should().Be(OldDue, "the test's premise: the old plan wrote first");
        });

        var paused = await _world.RunAsync(plan, NewRun);

        paused.State.Should().Be(PlanExecutionState.Failed);
        paused.Intents![0].Code.Should().Be(ExecutorCodes.HandlerFault);
        calls.Should().Be(1, "W3 is called once per delivery");
        _world.Members.Should().BeEmpty();

        (await _world.RunAsync(plan, NewRun)).State.Should().Be(PlanExecutionState.Executed);
        _world.DueOnRow.Should().Be(NewDue);
        _world.Members.Should().Equal(Instruction, Due, Grace);
    }

    [Fact(DisplayName = "405n with W3's row state, must-fire: a row that changed while the facts were read is ip_renewal.changed, also when it already has the plan's values; the retry finishes")]
    public async Task ARowThatChangedWhileTheFactsWereRead_IsChanged()
    {
        await _world.RunAsync(_world.Make(version: 3).Only(Raise), Run);
        var plan = _world.Make(version: 3).Only(Raise, Due);
        _world.AfterInputs = () =>
        {
            _world.AfterInputs = null;
            _world.Write(_world.Renewal, "sprk_note", "another writer");
            return Task.CompletedTask;
        };
        var transactions = _world.Transactions;

        var first = await _world.RunAsync(plan, Run, finalDelivery: true);

        (first.State, first.Code).Should().Be((PlanExecutionState.Failed, IpRenewalPeriodRules.ChangedCode));
        _world.Transactions.Should().Be(transactions, "W3 would have answered that nothing needs writing");
        _world.Members.Should().BeEmpty();

        (await _world.RunAsync(plan, Run)).State.Should().Be(PlanExecutionState.Executed);
        _world.Members.Should().Equal(Due);
    }

    // ── The standing instruction of the period (405f) ──

    [Theory(DisplayName = "405n: a plan that does not say the period's standing instruction (null) is not one that says NONE: it is applied, it hands W3 neither, and the standing already on the period stays")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StandingNotKnown_SetsAndClearsNothing(bool standsAbandoned)
    {
        _world.Rights[RenewalWorld.RightId][IpRenewalDecisionWriter.InstructionColumn] = new OptionSetValue(standsAbandoned ? 659490002 : 659490001);
        var plan = _world.Make();
        plan.Plan.Intents.OfType<RaiseRenewalIntent>().Single().StandingDecision.Should().BeNull("the test's premise: a plan stored before 405f");
        await _world.RunAsync(plan.Only(Raise), Run);
        var before = Standing();
        before.Outcome.Should().Be(standsAbandoned ? (int)IpFactCodes.OutcomeAbandoned : null, "W5 decides from its own reading");

        var result = await _world.RunAsync(plan, Run);

        result.Intents![0].Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.Applied) && i.Code == null, "null is no difference");
        Standing().Should().Be(before);

        typeof(IpRenewalPeriod).GetProperties().Where(p => p.Name.Contains("Standing", StringComparison.Ordinal))
            .Should().BeEmpty("what W3 is handed has no place for a standing; one that is added is null for this plan, never NONE");

        (int? Outcome, int? Decision, int? Actor) Standing() => (Choice(IpRenewalDecisionRules.OutcomeColumn),
            Choice(IpRenewalDecisionRules.DecisionColumn), Choice(IpRenewalDecisionRules.DecisionActorColumn));
        int? Choice(string column) => _world.Renewal.GetAttributeValue<OptionSetValue>(column)?.Value;
    }

    // ── 405ap: what an open Task that is there already says of an instruction that was not applied ──

    private const string PersonsText = "Called the client.\r\n\r\n  Waiting for an answer \n";
    private static readonly string Told = InstructionWalk.NotAppliedText + Environment.NewLine;

    [Theory(DisplayName = "405ap must-fire: a plan whose walk ended adds the sentence to the period's open Tasks, once, also on redelivery; a later plan whose walk does not end takes exactly it out; a person's text stays to the last character, no other column changes and the seal verifies")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheSentence_ComesOnceAndGoes(bool switchedOn)
    {
        _world.SwitchedOn = switchedOn;
        await _world.RunAsync(_world.Make(other: true), Run);
        _world.Write(_world.TaskRow(Due), PlanExecutor.DescriptionColumn, PersonsText, RenewalWorld.Person);
        var before = _world.Members.Select(m => (Member: m, Columns: Unwritten(_world.TaskRow(m)))).ToList();
        var ended = _world.Make(other: true).WhoseWalkEnded();

        (await _world.RunAsync(ended, NewRun)).State.Should().Be(PlanExecutionState.Executed);

        TextOf(Due).Should().Be(Told + PersonsText);
        new[] { TextOf(Instruction), TextOf(Grace), TextOf(Reminder) }.Should().Equal(InstructionWalk.NotAppliedText, InstructionWalk.NotAppliedText, null);
        var versions = Versions();
        (await _world.RunAsync(ended, NewRun)).State.Should().Be(PlanExecutionState.Executed);
        (await _world.RunAsync(ended, Guid.NewGuid())).State.Should().Be(PlanExecutionState.Executed);
        Versions().Should().Equal(versions, "each Task says it already");

        (await _world.RunAsync(_world.Make(other: true), Guid.NewGuid())).State.Should().Be(PlanExecutionState.Executed);

        TextOf(Due).Should().Be(PersonsText);
        new[] { TextOf(Instruction), TextOf(Grace), TextOf(Reminder) }.Should().Equal(null, null, null);
        _world.Members.Should().Equal(before.Select(b => b.Member));
        foreach (var (member, columns) in before)
        {
            Unwritten(_world.TaskRow(member)).Should().BeEquivalentTo(columns);
            EngineRowSeal.Verify(_world.TaskRow(member), RenewalWorld.App).Verified.Should().NotBeNull();
        }
    }

    [Fact(DisplayName = "405ap must-fire: under an instruction that covers the period the plan has no instruction Task, and the open one that is there loses the sentence too")]
    public async Task AnInstructionTaskThatIsNotPlanned_LosesTheSentence()
    {
        await _world.RunAsync(_world.Make().WhoseWalkEnded(), Run);
        await _world.RunAsync(_world.Make().WhoseWalkEnded(), NewRun);
        TextOf(Instruction).Should().Be(InstructionWalk.NotAppliedText, "the test's premise");

        await _world.RunAsync(_world.Make().Only(Raise, Due, Grace), Guid.NewGuid());

        TextOf(Instruction).Should().BeNull();
    }

    [Theory(DisplayName = "405ap must-not-fire: a Task that is closed, inactive, not proven, another rule's or another period's, a sentence a person changed, and a plan that is not of now: no text is written")]
    [InlineData("closed")]
    [InlineData("inactive")]
    [InlineData("not proven")]
    [InlineData("another rule")]
    [InlineData("another period")]
    [InlineData("first part changed")]
    [InlineData("second part changed")]
    [InlineData("the grant date changed")]
    [InlineData("the grant date changed, with the switch off")]
    [InlineData("the period is abandoned")]
    public async Task WhatIsNotAnOpenTaskOfThePeriod_IsNotTold(string kind)
    {
        await _world.RunAsync(_world.Make().Only(Raise, Due), Run);
        var row = _world.TaskRow(Due);
        var plan = _world.Make().WhoseWalkEnded().Only(Raise, Due);
        switch (kind)
        {
            case "closed": _world.Write(row, EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Completed), RenewalWorld.Person); break;
            case "inactive": _world.Write(row, EventStateColumns.StateCode, new OptionSetValue(1), RenewalWorld.Person); break;
            case "not proven": _world.Write(row, EngineEventColumns.ReleaseId, "another-release", RenewalWorld.Person); break;
            case "another period":
                await _world.RunAsync(_world.Make(period: 5).Only("period:5/due"), Guid.NewGuid());
                row = _world.TaskRow("period:5/due");
                break;
            case "another rule":
                row[EngineEventColumns.RuleKey] = "OTHER-RULE";
                row[EngineEventColumns.IntentKey] = IntentId.Compute(RenewalWorld.ActionId.ToString("D"), RenewalWorld.RuleOf("OTHER-RULE", 3), IntentKind.CreateTask, Due);
                row.Sealed();
                break;
            case "first part changed": _world.Write(row, PlanExecutor.DescriptionColumn, InstructionWalk.NotAppliedText.Replace("counted differently", "numbered differently", StringComparison.Ordinal), RenewalWorld.Person); break;
            case "second part changed": _world.Write(row, PlanExecutor.DescriptionColumn, InstructionWalk.NotAppliedText.Replace("please decide", "please ask", StringComparison.Ordinal), RenewalWorld.Person); break;
            case "the grant date changed": _world.Grant = RenewalWorld.NewGrant; break;
            case "the grant date changed, with the switch off": (_world.Grant, _world.SwitchedOn) = (RenewalWorld.NewGrant, false); break;
            case "the period is abandoned":
                _world.Write(_world.Renewal, IpRenewalDecisionRules.OutcomeColumn, Option((int)IpFactCodes.OutcomeAbandoned));
                plan = _world.Make().WhoseWalkEnded().Only(Raise, Due);
                break;
        }

        var before = (row.RowVersion, row.GetAttributeValue<string>(PlanExecutor.DescriptionColumn));

        var result = await _world.RunAsync(plan, NewRun);

        (row.RowVersion, row.GetAttributeValue<string>(PlanExecutor.DescriptionColumn)).Should().Be(before);
        result.State.Should().Be(PlanExecutionState.Executed);
        if (kind == "another period")
            TextOf(Due).Should().Be(InstructionWalk.NotAppliedText, "the test's premise: the plan's own Task is told");
        if (kind.EndsWith("part changed", StringComparison.Ordinal))
        {
            await _world.RunAsync(_world.Make().Only(Raise, Due), Guid.NewGuid());
            row.RowVersion.Should().Be(before.RowVersion, "nor is a changed sentence taken out");
        }
    }

    [Fact(DisplayName = "405ap must-fire: the description has no room for the sentence: nothing is cut or written, the run ends well and the Task is shown with a code of its own; once a person shortened it, the next plan adds the sentence")]
    public async Task ATaskWithNoRoom_IsShown()
    {
        await _world.RunAsync(_world.Make().Only(Raise, Due), Run);
        var row = _world.TaskRow(Due);
        var room = PlanExecutor.DescriptionMaxLength - Told.Length;
        _world.Write(row, PlanExecutor.DescriptionColumn, new string('x', room + 1), RenewalWorld.Person);
        var version = row.RowVersion;
        var plan = _world.Make().WhoseWalkEnded().Only(Raise, Due);

        var result = await _world.RunAsync(plan, NewRun);

        result.State.Should().Be(PlanExecutionState.Executed, "another try would say the same");
        result.Reviews.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new RunDiagnostic(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, RenewalWorld.RuleKey, Due, Code: "rules.exec.period_task_text_full", RowIds: [row.Id]));
        row.RowVersion.Should().Be(version);

        _world.Write(row, PlanExecutor.DescriptionColumn, new string('x', room), RenewalWorld.Person);
        (await _world.RunAsync(plan, NewRun)).Reviews.Should().BeNull();
        TextOf(Due).Should().Be(Told + new string('x', room));
        ExecutorCodes.PeriodTaskTextFullText.Should().Contain("Shorten the description");
    }

    [Theory(DisplayName = "405ap must-fire: a Task that a person changes after its version was read under the lease is not written and the run is tried again; the next delivery writes above the person's text, and does not write a Task that was closed")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATaskThatChangedSinceItWasRead_IsTriedAgain(bool closes)
    {
        await _world.RunAsync(_world.Make().Only(Raise, Due), Run);
        var row = _world.TaskRow(Due);
        var plan = _world.Make().WhoseWalkEnded().Only(Raise, Due);
        string? changed = null;
        _world.BeforeRead = q =>
        {
            // The writer's own read of the Task, after the pass read its version.
            if (changed is null && q.EntityName == EngineEventColumns.Table && q.TopCount == 1 && q.ColumnSet.Columns.Contains(PlanExecutor.DescriptionColumn))
            {
                _world.Write(row, closes ? EventStateColumns.StatusCode : PlanExecutor.DescriptionColumn, closes ? new OptionSetValue(EventStatusCode.Completed) : PersonsText, RenewalWorld.Person);
                changed = row.RowVersion;
            }

            return Task.CompletedTask;
        };

        var first = await _world.RunAsync(plan, NewRun);

        changed.Should().NotBeNull("the test's premise");
        (first.State, first.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.PeriodTasksUnread));
        row.RowVersion.Should().Be(changed);
        (await _world.RunAsync(plan, NewRun)).State.Should().Be(PlanExecutionState.Executed);
        TextOf(Due).Should().Be(closes ? null : Told + PersonsText);
    }

    [Fact(DisplayName = "405ap: the open Tasks cannot be read after the plan: the run is tried again, with nothing created twice")]
    public async Task OpenTasksThatCannotBeRead_AreARetry()
    {
        await _world.RunAsync(_world.Make().Only(Raise, Due), Run);
        var plan = _world.Make().WhoseWalkEnded().Only(Raise, Due);
        _world.BeforeRead = q => q.EntityName == EngineEventColumns.Table && q.ColumnSet.Columns.Contains(PlanExecutor.DescriptionColumn)
            ? Task.FromException(new TimeoutException()) : Task.CompletedTask;

        var result = await _world.RunAsync(plan, NewRun);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.PeriodTasksUnread));
        _world.BeforeRead = null;
        (await _world.RunAsync(plan, NewRun)).State.Should().Be(PlanExecutionState.Executed);
        _world.Members.Should().Equal(Due);
        TextOf(Due).Should().Be(InstructionWalk.NotAppliedText);
    }

    [Theory(DisplayName = "405ap: a check pass tells the Tasks of its own period only")]
    [InlineData("period:4", true)]
    [InlineData("period:5", false)]
    public async Task ACheckPass_TellsItsOwnPeriod(string asked, bool told)
    {
        await _world.RunAsync(_world.Make().Only(Raise, Due), Run);
        var request = _world.RequestOf(_world.Make().WhoseWalkEnded().Only(Raise, Due), NewRun) with { CheckPeriod = new RenewalCheckPeriod(asked, [RenewalWorld.RuleKey]) };

        (await _world.Executor().ExecuteAsync(request, CancellationToken.None)).State.Should().Be(PlanExecutionState.Executed);

        TextOf(Due).Should().Be(told ? InstructionWalk.NotAppliedText : null);
    }

    [Theory(DisplayName = "405ap: the sentence is taken out only where it is a whole line, with one line end, and whatever is around it stays")]
    [InlineData("S", "")]
    [InlineData("S\r\nnote", "note")]
    [InlineData("S\nnote", "note")]
    [InlineData("dates\r\nS\r\n\r\n note ", "dates\r\n\r\n note ")]
    [InlineData("warning\r\nS", "warning")]
    [InlineData("warning\nS", "warning")]
    [InlineData("S\r\nnote\r\nS", "note")]
    [InlineData("my S\r\nnote", "my S\r\nnote")]
    [InlineData("S Done.\r\nnote", "S Done.\r\nnote")]
    [InlineData("note", "note")]
    [InlineData("", "")]
    [InlineData(null, null)]
    public void OnlyTheWholeLine_IsTakenOut(string? pattern, string? left)
    {
        string? Text(string? of) => of?.Replace("S", InstructionWalk.NotAppliedText, StringComparison.Ordinal);

        NotAppliedSentence.TextOf(Text(pattern), applies: false).Should().Be(Text(left));
        if (pattern?.Contains('S', StringComparison.Ordinal) == true)
            NotAppliedSentence.TextOf(Text(pattern), applies: true).Should().Be(Text(pattern), "it says it already");
    }

    private string? TextOf(string member) => _world.TaskRow(member).GetAttributeValue<string>(PlanExecutor.DescriptionColumn);

    /// <summary>Every column of a row but its description and who wrote it last.</summary>
    private static Dictionary<string, object> Unwritten(Entity row) =>
        row.Attributes.Where(a => a.Key is not (PlanExecutor.DescriptionColumn or "modifiedby")).ToDictionary(a => a.Key, a => a.Value);

    // ── Helpers ──

    /// <summary>Runs <paramref name="other"/> once inside the next W3 call: after its state was read and compared, before W3 reads the row.</summary>
    private void InsideW3(Func<Task> other) => _world.BeforeRead = async q =>
    {
        if (RenewalWorld.NameOf(q) != "right")
            return;
        _world.BeforeRead = null;
        await other();
    };

    private List<(string, string)> Versions() => _world.Events.Values.Where(r => r.Contains(CreateTaskHandler.TypeCodeColumn) && r.Contains(EngineEventColumns.MemberKey))
        .Select(r => (r.GetAttributeValue<string>(EngineEventColumns.MemberKey)!, r.RowVersion)).ToList();

    /// <summary>The period row's outcome, decision and who decided, as stored now.</summary>
    private void Decide(long? outcome, long? decision, long? actor)
    {
        _world.Write(_world.Renewal, IpRenewalDecisionRules.OutcomeColumn, Option(outcome));
        _world.Write(_world.Renewal, IpRenewalDecisionRules.DecisionColumn, Option(decision));
        _world.Write(_world.Renewal, IpRenewalDecisionRules.DecisionActorColumn, Option(actor));
    }

    private static OptionSetValue? Option(long? value) => value is { } v ? new OptionSetValue((int)v) : null;

    private static Entity Copy(Entity source, Guid id)
    {
        var copy = new Entity(source.LogicalName, id) { RowVersion = source.RowVersion };
        foreach (var (column, value) in source.Attributes)
            copy[column] = value;
        return copy;
    }
}
