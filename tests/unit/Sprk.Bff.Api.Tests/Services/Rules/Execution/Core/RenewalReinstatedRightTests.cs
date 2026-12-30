using FluentAssertions;
using Moq;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;

/// <summary>
/// spaarke-rules-engine-r1 task 405d, slice 1: every reader of a period's row counts a period at or below the skip limit of the right's reinstatements as
/// finished. The real executor, guards, W3, W5 and IP's reader of the reinstatements over one store (<see cref="RenewalWorld"/>).
/// </summary>
public sealed class RenewalReinstatedRightTests
{
    private const string Raise = "period:4";
    private const string Due = "period:4/due";
    private const int Period = RenewalWorld.Period;

    private static readonly Guid Run = Guid.Parse("405d0000-0000-4000-8000-0000000000a1");
    private static readonly Guid NewRun = Guid.Parse("405d0000-0000-4000-8000-0000000000a2");

    private readonly RenewalWorld _world = new();

    // ── A plan that is delivered again ──

    [Theory(DisplayName = "405d: the period's raise claim is held by another run and its open row is at the skip limit: no Task, in both positions of the switch and for both kinds of plan; above the limit the Tasks are created")]
    [InlineData(4, true, false, false)]
    [InlineData(4, false, false, false)]
    [InlineData(4, true, true, false)]
    [InlineData(4, false, true, false)]
    [InlineData(7, true, false, false)]
    [InlineData(3, true, false, true)]
    [InlineData(null, true, false, true)]
    [InlineData(null, false, false, true)]
    public async Task AReplay_MakesNoTaskForASkippedPeriod(int? lapsedPeriod, bool switchedOn, bool alternatives, bool created)
    {
        await RaisedAsync();
        _world.Reinstate(lapsedPeriod);
        _world.SwitchedOn = switchedOn;
        var version = _world.Renewal.RowVersion;
        var plan = alternatives ? WithAlternatives(_world.Make().Only(Raise, Due)) : _world.Make();

        var result = await _world.RunAsync(plan, NewRun);

        result.State.Should().Be(PlanExecutionState.Executed);
        if (created)
        {
            result.Intents!.Skip(1).Should().OnlyContain(i => i.State == nameof(IntentState.Applied));
            _world.Members.Should().HaveCount(3);
            return;
        }

        if (alternatives)
            result.Intents!.Skip(1).Should().OnlyContain(i => i.State == nameof(IntentState.NotChosen));
        else
            result.Intents!.Skip(1).Should().OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodSettled);
        _world.Members.Should().BeEmpty();
        _world.Renewal.RowVersion.Should().Be(version, "the row stays history");
    }

    [Theory(DisplayName = "405d: the same run is delivered again and W3 answers Settled for the skipped row: no Task, for both kinds of plan")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASettledResend_MakesNoTask(bool alternatives)
    {
        await RaisedAsync();
        _world.Reinstate(Period);
        var plan = alternatives ? WithAlternatives(_world.Make().Only(Raise, Due)) : _world.Make();

        var result = await _world.RunAsync(plan, Run);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents![0].State.Should().Be(nameof(IntentState.Applied), "W3 answers a re-send");
        result.Intents.Skip(1).Should().OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodSettled);
        _world.Members.Should().BeEmpty();
    }

    [Fact(DisplayName = "405d: a reinstatement recorded after the plan's inputs were compared is seen by the last read before the Task")]
    public async Task AReinstatementBeforeTheCreate_IsSeen()
    {
        await RaisedAsync();
        var plan = _world.Make().Only(Due);
        _world.BeforeRead = q =>
        {
            if (RenewalWorld.NameOf(q) == "tasks" && _world.Reinstatements.Count == 0)
                _world.Reinstate(Period);
            return Task.CompletedTask;
        };

        var result = await _world.RunAsync(plan, NewRun);

        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodSettled);
        _world.Members.Should().BeEmpty();
    }

    [Theory(DisplayName = "405d: while the right's reinstatement is not trusted no Task of any period is created, in both positions of the switch; the run says that a person must look")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ANotTrustedReinstatement_MakesNoTask(bool switchedOn)
    {
        await RaisedAsync();
        var plan = _world.Make();
        IpReinstatementSamples.ChangedForAPerson(_world.Reinstate(Period - 1));
        _world.SwitchedOn = switchedOn;

        var result = await _world.RunAsync(plan, NewRun);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Skip(1).Should().OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodOutcomeUnknown);
        _world.Members.Should().BeEmpty();
        RunDiagnostics.WithExecution(null, result.Intents, plan.Inputs, result.Reviews, out _).Should().Contain(d => d.Severity == RunDiagnosticSeverity.Review);
    }

    [Theory(DisplayName = "405d: the reinstatements cannot be read just before a Task: the delivery fails and creates nothing, in both positions of the switch, and the next one creates the Task")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnreadReinstatements_AreRetried(bool switchedOn)
    {
        await RaisedAsync();
        _world.SwitchedOn = switchedOn;
        var plan = _world.Make().Only(Due);
        _world.ReinstatementsFault = new TimeoutException("records");

        var result = await _world.RunAsync(plan, NewRun);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalInputsUnavailable));
        _world.Members.Should().BeEmpty();
        _world.ReinstatementsFault = null;
        (await _world.RunAsync(plan, NewRun)).State.Should().Be(PlanExecutionState.Executed);
        _world.Members.Should().Equal(Due);
    }

    [Theory(DisplayName = "405d: the period's row says that it is paid and the reinstatements cannot be read: the delivery is tried again and creates nothing, in both positions of the switch, and the next one finds the period settled")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnreadReinstatements_NeverHideTheRow(bool switchedOn)
    {
        await RaisedAsync();
        var plan = _world.Make().Only(Due);
        _world.SwitchedOn = switchedOn;
        _world.AfterInputs = () =>
        {
            _world.Write(_world.Renewal, IpRenewalDecisionRules.OutcomeColumn, new Microsoft.Xrm.Sdk.OptionSetValue((int)IpFactCodes.OutcomePaid));
            _world.ReinstatementsFault = new TimeoutException("records");
            _world.AfterInputs = null;
            return Task.CompletedTask;
        };

        var result = await _world.RunAsync(plan, NewRun);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalInputsUnavailable));
        _world.Members.Should().BeEmpty();

        _world.ReinstatementsFault = null;
        _world.SwitchedOn = false; // the comparison then holds nothing back, so the row alone answers
        (await _world.RunAsync(plan, NewRun)).Intents!.Single().Code.Should().Be(ExecutorCodes.PeriodSettled);
        _world.Members.Should().BeEmpty();
    }

    [Fact(DisplayName = "405d must-not-fire: the period's own row cannot be read and its reinstatements can: with the switch off the Task is created, as before")]
    public async Task AnUnreadRow_IsAsBefore()
    {
        await RaisedAsync();
        var plan = _world.Make().Only(Due);
        _world.SwitchedOn = false;
        _world.BeforeRead = q => RenewalWorld.NameOf(q) == "row" ? throw new TimeoutException("row") : Task.CompletedTask;

        (await _world.RunAsync(plan, NewRun)).State.Should().Be(PlanExecutionState.Executed);

        _world.Members.Should().Equal(Due);
    }

    [Theory(DisplayName = "405d must-fire: the switch is off, the right's reinstatement leaves the period behind, and neither the plan's inputs nor the period's row can be read: the limit alone says that the period is finished, so there is no Task")]
    [InlineData(4)]
    [InlineData(5)]
    public async Task AnUnreadRow_OfASkippedPeriod_MakesNoTask(int limit)
    {
        await RaisedAsync();
        var plan = _world.Make().Only(Due);
        _world.Reinstate(limit);
        _world.SwitchedOn = false;
        _world.InputsFault = new TimeoutException("inputs");
        _world.BeforeRead = RowFaults;

        var result = await _world.RunAsync(plan, NewRun);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodSettled);
        _world.Members.Should().BeEmpty();
    }

    [Fact(DisplayName = "405d must-fire: the switch is off, the plan's period starts at the limit and ends above it, and its row cannot be read: the delivery is tried again and creates nothing; the next one creates the Task")]
    public async Task AnUnreadRow_OfABlockAcrossTheLimit_IsRetried()
    {
        await RaisedAsync();
        _world.Write(_world.Renewal, IpRenewalPeriodWriter.PeriodsCoveredColumn, 2);
        _world.Reinstate(Period);
        _world.SwitchedOn = false;
        var plan = Through(_world.Make().Only(Raise, Due), Period + 1);
        _world.InputsFault = new TimeoutException("inputs");
        _world.BeforeRead = RowFaults;

        var result = await _world.RunAsync(plan, Run);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalInputsUnavailable));
        _world.Members.Should().BeEmpty();

        _world.BeforeRead = null;
        (await _world.RunAsync(plan, Run)).State.Should().Be(PlanExecutionState.Executed);
        _world.Members.Should().Equal(Due);
    }

    // ── Each read of the guard ──

    [Theory(DisplayName = "405d must-fire: what each read of the period answers when the reinstatements are known and the period's row, or the application's identity, cannot be read, in both positions of the switch: at or below the limit finished; across it unavailable; not trusted unknown; above the limit and without a reinstatement as before")]
    [InlineData("limit 4", null, "Finished", "Finished")]
    [InlineData("limit 5", null, "Finished", "Finished")]
    [InlineData("limit 5", 5, "Finished", "Finished")]
    [InlineData("limit 4", 5, "unavailable", "unavailable")]
    [InlineData("not trusted", null, "UnknownOutcome", "UnknownOutcome")]
    [InlineData("not trusted", 5, "UnknownOutcome", "UnknownOutcome")]
    [InlineData("limit 3", null, "unavailable", "NoRow")]
    [InlineData("none", null, "unavailable", "NoRow")]
    public async Task AnUnreadRow_IsWhatTheLimitSays(string reinstatement, int? through, string switchedOn, string switchedOff)
    {
        await RaisedAsync();
        foreach (var on in new[] { true, false })
            foreach (var identity in new[] { true, false })
            {
                _world.SwitchedOn = on;
                _world.Reinstatements.Clear();
                _world.BeforeRead = null;
                _world.Entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(RenewalWorld.App);
                await using var session = _world.Guard().Begin(_world.RequestOf(Through(_world.Make(), through), Run));
                var proof = (await session.PassAsync(RenewalWorld.RuleKey, Period, [], raises: false, CancellationToken.None)).Proof!;
                if (reinstatement != "none")
                {
                    var record = _world.Reinstate(reinstatement == "not trusted" ? 3 : reinstatement[^1] - '0');
                    if (reinstatement == "not trusted")
                        IpReinstatementSamples.ChangedForAPerson(record);
                }

                if (identity)
                    _world.Entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("identity"));
                else
                    _world.BeforeRead = RowFaults;

                var because = $"switch {on}, identity {identity}";
                (await Said(() => proof.ReadPeriodRowAsync(CancellationToken.None))).Should().Be(on ? switchedOn : switchedOff, because);
                (await Said(() => session.ReadPeriodRowAsync(Period, CancellationToken.None))).Should().Be(switchedOn, because + ": the read itself never says no row");
            }

        static async Task<string> Said(Func<Task<IpRenewalPeriodRowState>> read)
        {
            try
            {
                return (await read()).ToString();
            }
            catch (RenewalGuardUnavailableException)
            {
                return "unavailable";
            }
        }
    }

    [Fact(DisplayName = "405d must-not-fire: a period at the limit whose row can be read and covers a term above it is as its row says, also when the plan does not say how far it goes")]
    public async Task AReadableBlockAcrossTheLimit_IsAsItsRowSays()
    {
        await RaisedAsync();
        _world.Write(_world.Renewal, IpRenewalPeriodWriter.PeriodsCoveredColumn, 2);
        _world.Reinstate(Period);
        await using var session = _world.Guard().Begin(_world.RequestOf(_world.Make(), Run));

        (await session.ReadPeriodRowAsync(Period, CancellationToken.None)).Should().Be(IpRenewalPeriodRowState.Open);
    }

    [Fact(DisplayName = "405d: each use of the guard's row read answers Finished for a skipped open row: the read itself, a pass and a look whose recorded inputs answer alone, and the last read of a proof")]
    public async Task EachUseOfTheRowRead_SeesTheLimit()
    {
        await RaisedAsync();
        await using var before = _world.Guard().Begin(_world.RequestOf(_world.Make(), Run));
        var proof = (await before.PassAsync(RenewalWorld.RuleKey, Period, [], raises: false, CancellationToken.None)).Proof!;
        _world.Reinstate(Period);

        (await before.ReadPeriodRowAsync(Period, CancellationToken.None)).Should().Be(IpRenewalPeriodRowState.Finished);
        (await proof.ReadPeriodRowAsync(CancellationToken.None)).Should().Be(IpRenewalPeriodRowState.Finished);
        (await before.PassAsync("ANOTHER-RULE", Period, [], raises: false, CancellationToken.None)).Row.Should().Be(IpRenewalPeriodRowState.Finished);
        (await before.LookAsync("ANOTHER-RULE", Period, CancellationToken.None)).Now.Row.Should().Be(IpRenewalPeriodRowState.Finished);
        (await before.ReadPeriodRowAsync(Period + 1, CancellationToken.None)).Should().Be(IpRenewalPeriodRowState.NoRow, "it is above the limit");
        (await before.ReadPeriodRowAsync(Period - 1, CancellationToken.None)).Should().Be(IpRenewalPeriodRowState.Finished, "W3 makes no new row at or below the limit");
    }

    [Theory(DisplayName = "405d: the comparison of a plan with the inputs of now answers how the period stands with the limit of the same facts: finished at the limit, with a row and without one, open above it, not known while the reinstatement is not trusted")]
    [InlineData(Period, Period, true, "Finished")]
    [InlineData(Period - 1, Period, true, "Finished")]
    [InlineData(Period, Period - 1, true, "Open")]
    [InlineData(Period, Period - 1, false, "UnknownOutcome")]
    public async Task TheComparison_SeesTheLimit(int period, int lapsedPeriod, bool trusted, string state)
    {
        await RaisedAsync();
        var record = _world.Reinstate(lapsedPeriod);
        var request = _world.RequestOf(_world.Make(period: period), NewRun);
        if (!trusted)
            IpReinstatementSamples.ChangedForAPerson(record);

        await using var session = _world.Guard().Begin(request);

        (await session.LookAsync(RenewalWorld.RuleKey, period, CancellationToken.None)).Now.Row.ToString().Should().Be(state);
        (await session.PassAsync(RenewalWorld.RuleKey, period, [], raises: false, CancellationToken.None)).Now.Row.ToString().Should().Be(state);
    }

    [Fact(DisplayName = "405d: reinstatements that cannot be read are a failed read of the row, never a right without one")]
    public async Task UnreadReinstatements_AreAFailedRead()
    {
        await RaisedAsync();
        await using var session = _world.Guard().Begin(_world.RequestOf(_world.Make(), Run));
        _world.ReinstatementsFault = new TimeoutException("records");

        (await FluentActions.Awaiting(() => session.ReadPeriodRowAsync(Period, CancellationToken.None)).Should().ThrowAsync<RenewalGuardUnavailableException>())
            .Which.Code.Should().Be(ExecutorCodes.RenewalInputsUnavailable);
    }

    // ── StateOf ──

    [Theory(DisplayName = "405d StateOf: a row whose last covered period is at or below the skip limit is Finished, also when it is open; one whose outcome is not known stays unknown; above the limit and without one the row decides")]
    [InlineData(null, 1, 4, "Finished")]
    [InlineData(null, 1, 9, "Finished")]
    [InlineData(null, null, 4, "Finished")]
    [InlineData((long)IpFactCodes.OutcomeOnHold, 1, 4, "Finished")]
    [InlineData((long)IpFactCodes.OutcomePaid, 1, 4, "Finished")]
    [InlineData((long)IpFactCodes.OutcomeCancelled, 1, 4, "Finished")]
    [InlineData((long)IpFactCodes.OutcomeCancelled, 1, 3, "Cancelled")]
    [InlineData((long)IpFactCodes.OutcomeCancelled, 1, null, "Cancelled")]
    [InlineData(1L, 1, 4, "UnknownOutcome")]
    [InlineData(null, 2, 4, "Open")]
    [InlineData(null, 1, 3, "Open")]
    [InlineData(null, 1, null, "Open")]
    [InlineData((long)IpFactCodes.OutcomeOnHold, 1, null, "Open")]
    public void StateOf_AsksTheLimit(long? outcome, int? covered, int? limit, string state)
    {
        var row = new IpRenewalDecisionRow { Id = Guid.NewGuid(), PeriodNumber = Period, PeriodsCovered = covered, Outcome = outcome };
        IpRenewalRowReader.StateOf(row, limit).ToString().Should().Be(state);
    }

    [Fact(DisplayName = "405d StateOf: a standing abandonment at the skip limit is Finished, above it StandingAbandoned")]
    public void StateOf_AStandingAbandonment()
    {
        var row = new IpRenewalDecisionRow
        {
            Id = Guid.NewGuid(),
            PeriodNumber = Period,
            Outcome = IpFactCodes.OutcomeAbandoned,
            Decision = IpRenewalDecisionRules.DecisionAbandon,
            DecisionActor = IpRenewalDecisionRules.ActorStanding,
        };
        IpRenewalRowReader.StateOf(row, Period - 1).Should().Be(IpRenewalPeriodRowState.StandingAbandoned, "the test's premise");
        IpRenewalRowReader.StateOf(row, Period).Should().Be(IpRenewalPeriodRowState.Finished);
    }

    // ── The inputs of a plan ──

    [Fact(DisplayName = "405d: the period's fingerprint leaves out the open row of a skipped period, and still counts what was recorded there; without a limit the open row counts")]
    public void TheFingerprint_LeavesOutASkippedOpenRow()
    {
        var open = OwnRow(3, null);
        Print(3, open).Should().Be(Print(3), "a skipped open row is not the right's open period");
        Print(null, open).Should().NotBe(Print(null));
        Print(2, open).Should().NotBe(Print(2));
        Print(3, OwnRow(3, IpFactCodes.OutcomePaid)).Should().NotBe(Print(3));

        static string Print(int? limit, params IpRenewalDecisionRow[] rows)
        {
            var world = new RenewalWorld();
            return RenewalInputsDouble.InputsOf(world.Make().Plan, RenewalWorld.RightId, n => n with
            {
                Facts = limit is { } through ? WithLimit(n.Facts, through) : n.Facts,
                Rows = rows.Select(r => (r.PeriodNumber!.Value, r)).ToList(),
            })!.Periods.Single().Fingerprint!;
        }
    }

    // ── A check pass ──

    [Theory(DisplayName = "405d CheckPeriod: a period at or below the skip limit is refused as a whole, in both positions of the switch, before anything is read or written for it")]
    [InlineData(4, true)]
    [InlineData(4, false)]
    [InlineData(9, true)]
    public async Task ACheckPass_RefusesASkippedPeriod(int lapsedPeriod, bool switchedOn)
    {
        var plan = _world.Make(other: true);
        _world.Reinstate(lapsedPeriod);
        _world.SwitchedOn = switchedOn;
        _world.Log.Clear();

        var result = await CheckAsync(plan);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Take(4).Should().OnlyContain(i => i.State == nameof(IntentState.Refused) && i.Code == ExecutorCodes.PeriodSettled && i.EventId == null);
        result.Intents![4].Code.Should().Be(ExecutorCodes.NotInThisPass);
        result.Reviews.Should().BeNull();
        _world.Log.Should().BeEmpty();
        _world.Lease.Calls.Should().BeEmpty();
        _world.Members.Should().BeEmpty();
        _world.Renewals.Should().BeEmpty();
    }

    [Theory(DisplayName = "405d CheckPeriod must-not-fire: a period above the limit is checked, and so is a block that starts at the limit and ends above it")]
    [InlineData(3, null)]
    [InlineData(null, null)]
    [InlineData(4, 5)]
    public async Task ACheckPass_GoesOnAboveTheLimit(int? lapsedPeriod, int? through)
    {
        if (through is not null)
        {
            await RaisedAsync();
            _world.Write(_world.Renewal, IpRenewalPeriodWriter.PeriodsCoveredColumn, 2);
        }

        _world.Reinstate(lapsedPeriod);
        var plan = _world.Make();
        plan = Through(plan, through);

        var result = await CheckAsync(plan);

        result.Intents!.Should().NotContain(i => i.State == nameof(IntentState.Refused) && i.Code == ExecutorCodes.PeriodSettled);
        if (through is null)
            _world.Members.Should().HaveCount(3);
    }

    [Fact(DisplayName = "405d CheckPeriod: while the reinstatement is not trusted the pass is refused with the code of a period that cannot be told")]
    public async Task ACheckPass_IsRefusedForANotTrustedReinstatement()
    {
        var plan = _world.Make();
        IpReinstatementSamples.ChangedForAPerson(_world.Reinstate(2));

        var result = await CheckAsync(plan);

        result.Intents!.Should().OnlyContain(i => i.State == nameof(IntentState.Refused) && i.Code == ExecutorCodes.PeriodOutcomeUnknown);
        _world.Renewals.Should().BeEmpty();
    }

    [Theory(DisplayName = "405d CheckPeriod: reinstatements that cannot be read fail the pass, in both positions of the switch, and nothing is written")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACheckPass_IsRetriedWhenTheReinstatementsCannotBeRead(bool switchedOn)
    {
        var plan = _world.Make();
        _world.ReinstatementsFault = new TimeoutException("records");
        _world.SwitchedOn = switchedOn;

        var result = await CheckAsync(plan);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalInputsUnavailable));
        (_world.Renewals.Count, _world.Members.Count).Should().Be((0, 0));
    }

    // ── The next period ──

    [Fact(DisplayName = "405d: the period after an abandoned and reinstated one is planned by two Actions: one row and one set of Tasks, and the row of the period left behind is not touched")]
    public async Task TwoActionsForTheNextPeriod_MakeOneSetOfTasks()
    {
        await RaisedAsync();
        _world.Write(_world.Renewal, IpRenewalDecisionRules.OutcomeColumn, new Microsoft.Xrm.Sdk.OptionSetValue((int)IpFactCodes.OutcomeAbandoned));
        var (left, version) = (_world.Renewal.Id, _world.Renewal.RowVersion);
        _world.Reinstate(Period);

        (await _world.RunAsync(_world.Make(period: Period + 1), NewRun)).State.Should().Be(PlanExecutionState.Executed);
        var members = _world.Members.ToList();
        members.Should().BeEquivalentTo("period:5/instruction", "period:5/due", "period:5/grace");
        (await _world.RunAsync(_world.Make(period: Period + 1, action: RenewalWorld.OtherAction), Guid.Parse("405d0000-0000-4000-8000-0000000000a3"))).State
            .Should().Be(PlanExecutionState.Executed);

        _world.Members.Should().Equal(members);
        _world.Renewals.Should().HaveCount(2);
        _world.Renewals[left].RowVersion.Should().Be(version);
    }

    // ── Helpers ──

    /// <summary>The period's raise is applied by <see cref="Run"/>; its row is open and it has no Task.</summary>
    private async Task RaisedAsync()
    {
        (await _world.RunAsync(_world.Make().Only(Raise), Run)).State.Should().Be(PlanExecutionState.Executed, "the test's premise");
        _world.Renewals.Should().ContainSingle();
    }

    /// <summary>The period's own row cannot be read; every other read answers.</summary>
    private static Task RowFaults(Microsoft.Xrm.Sdk.Query.QueryExpression q) => RenewalWorld.NameOf(q) == "row" ? throw new TimeoutException("row") : Task.CompletedTask;

    /// <summary>The plan with a period that goes to <paramref name="through"/>.</summary>
    private static RenewalWorld.MadePlan Through(RenewalWorld.MadePlan plan, int? through) => plan with
    {
        Plan = plan.Plan with { Intents = plan.Plan.Intents.Select(i => i is RaiseRenewalIntent raise ? raise with { ThroughPeriodNumber = through } : i).ToList() },
    };

    private Task<PlanExecutionResult> CheckAsync(RenewalWorld.MadePlan plan) => _world.Executor().ExecuteAsync(
        _world.RequestOf(plan, NewRun) with { CheckPeriod = new RenewalCheckPeriod(Raise, [RenewalWorld.RuleKey]) }, CancellationToken.None);

    private static RenewalWorld.MadePlan WithAlternatives(RenewalWorld.MadePlan plan)
    {
        var due = plan.Plan.Intents.OfType<CreateTaskIntent>().Single();
        const string record = Raise + "/do-not-pay";
        return plan with
        {
            Plan = plan.Plan with
            {
                Intents =
                [
                    .. plan.Plan.Intents.OfType<RaiseRenewalIntent>(),
                    due with
                    {
                        MemberKey = record, IntentId = IntentId.Compute(RenewalWorld.ActionId.ToString("D"), due.Rule, IntentKind.CreateTask, record),
                        Alternative = PlanAlternative.DoNotPayRecord, ClosedOutcome = ContentCompletionOutcome.Abandoned,
                    },
                    due with { Alternative = PlanAlternative.OpenTasks },
                ],
            },
        };
    }

    private static IpRenewalDecisionRow OwnRow(int period, long? outcome) => new()
    {
        Id = Spaarke.Dataverse.Ip.IpRenewalRowId.RowIdOf(RenewalWorld.RightId, null, period),
        RightId = RenewalWorld.RightId,
        PeriodNumber = period,
        Outcome = outcome,
    };

    private static FactSnapshot WithLimit(FactSnapshot facts, int through) => FactSnapshot.Create(
        facts.Names.Select(n => KeyValuePair.Create(n, facts.TryGet(n, out var value) ? value : FactValue.Null)).Concat(
        [
            KeyValuePair.Create("asset.renewal.reinstatement.skippedThroughPeriod", FactValue.OfInteger(through)),
            KeyValuePair.Create("asset.renewal.reinstatement.reinstatedOn", FactValue.OfDate(new LocalDate(2026, 12, 1))),
            KeyValuePair.Create("asset.renewal.reinstatement.hasDesignItemRows", FactValue.OfBoolean(false)),
        ]));
}
