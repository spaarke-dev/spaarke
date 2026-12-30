using FluentAssertions;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Recalculation;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using W = Sprk.Bff.Api.Tests.Services.Rules.Recalculation.RecalculationWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Recalculation;

/// <summary>
/// The dates a recalculation writes to a renewal period's Tasks (task 405n, slice 2b): the apply, the rollback and the rollback's preview go through the
/// renewal guard, in both positions of the renewal switch, and Tasks of other rules do not notice. One right with a renewal Task of period 4 and a Task of
/// another rule (<c>m1</c>), each with two dates that the later release moves by two weeks.
/// </summary>
public class RecalculationRenewalGuardTests
{
    private const string Member = "period:4/due";
    private const string DueDate = EventStateColumns.DueDate;
    private const string FinalDate = EngineEventColumns.FinalDueDate;

    private static readonly Guid Evaluation = Guid.Parse("405e2b00-0000-4000-8000-0000000e0001");
    private static readonly Guid ApplyRun = Guid.Parse("405e2b00-0000-4000-8000-0000000f0001");
    private static readonly Guid OtherRun = Guid.Parse("405e2b00-0000-4000-8000-0000000f0002");
    private static readonly Guid RollbackRun = Guid.Parse("405e2b00-0000-4000-8000-0000000f00b1");

    private static readonly LocalDate Due = new(2026, 6, 1);
    private static readonly LocalDate Final = new(2026, 12, 1);
    private static readonly LocalDate NewDue = new(2026, 6, 15);
    private static readonly LocalDate NewFinal = new(2026, 12, 15);
    private static readonly DateOnly[] Before = [new(2026, 6, 1), new(2026, 12, 1)];
    private static readonly DateOnly[] After = [new(2026, 6, 15), new(2026, 12, 15)];

    private static OutcomePlan Earlier() => W.Plan(W.Release1, W.TaskIntent(Member, 1, Due, Final), W.TaskIntent("m1", 1, Due, Final));

    private static OutcomePlan Later() => W.Plan(W.Release2, W.TaskIntent(Member, 2, NewDue, NewFinal), W.TaskIntent("m1", 2, NewDue, NewFinal));

    /// <summary>Both Tasks as the earlier release made them, and the change set of the later one, which is in force.</summary>
    private static async Task<(W World, RecalculationChangeSet Set)> ComputedAsync(
        bool switchedOn, ChangeSetOrigin origin = ChangeSetOrigin.Release, Action<W>? first = null)
    {
        var world = new W { SwitchedOn = switchedOn };
        world.AddPeriod(4);
        first?.Invoke(world);
        (await world.EvaluateAsync(Earlier(), Evaluation, W.Release1)).State.Should().Be(PlanExecutionState.Executed);
        world.Members().Should().Equal(Member, "m1");
        var set = await world.ComputeAsync(ApplyRun, [new RecalculationInput(W.Action, Later(), W.Release2, W.Right) { Renewal = world.RenewalOf(Later()) }], origin);
        set.Items.Count(i => i.Kind == ChangeSetItemKind.Changed).Should().Be(4, "two dates of two Tasks");
        world.Steps.Clear();
        return (world, set);
    }

    /// <summary>The change set applied, and the earlier release in force again.</summary>
    private static async Task<(W World, RecalculationChangeSet Set)> AppliedAsync(
        bool switchedOn, ChangeSetOrigin origin = ChangeSetOrigin.Release, Action<W>? first = null)
    {
        var (world, set) = await ComputedAsync(switchedOn, origin, first);
        (await ApplyAsync(world, set)).Items.Should().OnlyContain(i => i.State == RecalculationItemState.Written);
        world.InForce = W.Release1;
        world.Steps.Clear();
        return (world, set);
    }

    private static Task<RecalculationWriteResult> ApplyAsync(W world, RecalculationChangeSet set) =>
        world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

    private static Task<RecalculationWriteResult> RollbackAsync(W world, RecalculationChangeSet set) =>
        world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

    private static Task<RecalculationWriteResult> PreviewAsync(W world, RecalculationChangeSet set) =>
        world.Rollback().PreviewAsync(set, FactCaller.ForBackgroundRun(), CancellationToken.None);

    private static DateOnly?[] DatesOf(W world, string member) =>
        [W.DateOf(world.TaskOf(member), DueDate), W.DateOf(world.TaskOf(member), FinalDate)];

    private static void Dates(W world, string member, DateOnly[] expected) => DatesOf(world, member).Should().Equal(expected.Cast<DateOnly?>());

    private static List<RecalculationItemOutcome> Of(RecalculationWriteResult result, W world, string member) =>
        result.Items.Where(i => i.TaskId == world.TaskOf(member).Id).ToList();

    /// <summary>The renewal Task's two dates ended as <paramref name="state"/> with <paramref name="code"/>, and the other rule's Task was written.</summary>
    private static void Left(RecalculationWriteResult result, W world, string code, RecalculationItemState state = RecalculationItemState.Refused)
    {
        Of(result, world, Member).Should().HaveCount(2).And.OnlyContain(i => i.State == state && i.Code == code);
        Of(result, world, "m1").Should().HaveCount(2).And.OnlyContain(i => i.State == RecalculationItemState.Written, "Tasks of other rules go on");
    }

    private static void Written(RecalculationWriteResult result, W world, string? note = null) =>
        Of(result, world, Member).Should().HaveCount(2).And.OnlyContain(i => i.State == RecalculationItemState.Written && i.Code == null && i.Note == note);

    // ── The change set ──

    [Fact(DisplayName = "405n: from an item of a stored change set a reader gets its Action, exactly the date it holds and what that date was made from; the set carries nothing for the other Task and no other period")]
    public async Task AnItem_LeadsToItsActionDateAndInputs()
    {
        var world = new W();
        await world.EvaluateAsync(Earlier(), Evaluation, W.Release1);
        var plan = Later() with { Intents = [.. Later().Intents, W.TaskIntent("period:5/due", 2, NewDue.PlusYears(1))] };
        var computed = await world.ComputeAsync(ApplyRun, plan, W.Release2);
        var task = world.TaskOf(Member).Id;

        var report = ChangeSetReport.Read(ChangeSetReport.Write(computed), ApplyRun)!;
        var set = new RecalculationChangeSet(ApplyRun, report.Items) { ReleaseId = report.ReleaseId, Origin = report.Origin, Renewals = report.Renewals };

        set.Origin.Should().Be(ChangeSetOrigin.Release);
        var item = set.Items.Single(i => i.TaskId == task && i.Column == DueDate);
        (item.Key.SourceActionId, item.After).Should().Be((W.Action, new DateOnly(2026, 6, 15)));
        var renewal = set.RenewalOf(item)!;
        (renewal.ActionId, renewal.FamilyId, renewal.ReleaseContentHash).Should().Be((W.Action, W.Family, W.Hash2));
        var period = renewal.Inputs.Periods.Should().ContainSingle("period 5 has no Task yet, so no date of the set was made from it").Subject;
        (period.RuleKey, period.Period, period.Fingerprint is null).Should().Be((W.RuleKey, 4, false));
        RenewalInputsReader.Compare(renewal.Inputs, period.RuleKey, 4, W.Right, null).Inputs.Should().Be(RenewalInputsAnswer.Changed);

        (await world.ComputeAsync(OtherRun, W.Plan(W.Release2, W.TaskIntent("m1", 2, NewDue, NewFinal)), W.Release2)).Renewals.Should().BeEmpty();
    }

    // ── Apply ──

    [Theory(DisplayName = "405n: apply takes the lease, reads each Task's version before the facts, compares, renews the lease and then writes, once per date; both dates of the renewal Task are written, and the other Task meets none of it")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Apply_GoesThroughTheGuard_ForEachDate(bool switchedOn)
    {
        var (world, set) = await ComputedAsync(switchedOn);
        var renewalFirst = set with { Items = set.Items.OrderBy(i => i.Key.MemberKey != Member).ToList() };

        var applied = await ApplyAsync(world, renewalFirst);

        Written(applied, world);
        Dates(world, Member, After);
        Dates(world, "m1", After);
        string[] each = ["version", "facts", "lease renewed", "write"];
        world.Steps.Where(s => each.Contains(s)).Should().Equal([.. each, .. each, "write", "write"], "one proof per date, and none for the other rule's Task");
        world.Lease.Calls.Count(c => c.StartsWith("acquire", StringComparison.Ordinal)).Should().Be(1, "one lease for the Task's dates");
        world.Lease.IsHeld(RenewalRightGuard.LeaseIdOf(W.Right)).Should().BeFalse("it is released");
        applied.Claims.Should().ContainSingle("the other rule's Task only (slice 2g)").Which.TaskId.Should().Be(world.TaskOf("m1").Id);
        applied.RetryCode.Should().BeNull();
    }

    [Theory(DisplayName = "405n must-fire: a fact changed since the change set was computed: with the renewal switch on no renewal date is applied; off, it is, and the answer is shown beside it")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Apply_AfterAFactChanged(bool switchedOn)
    {
        var (world, set) = await ComputedAsync(switchedOn);
        world.Grant = new LocalDate(2022, 9, 1);

        var applied = await ApplyAsync(world, set);

        if (switchedOn)
        {
            Left(applied, world, ExecutorCodes.RenewalSuperseded);
            Dates(world, Member, Before);
            applied.Claims.Should().ContainSingle("the renewal Task gets no claim of the new version");
        }
        else
        {
            Written(applied, world, note: ExecutorCodes.RenewalSuperseded);
            Dates(world, Member, After);
        }

        applied.RetryCode.Should().BeNull("another try would say the same");
    }

    [Theory(DisplayName = "Row 135: the renewal period's own row is cancelled when its change set is applied: no renewal date is applied, the items say that a person must look, and no claim is made, in both positions of the renewal switch")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Apply_AfterThePeriodWasCancelled(bool switchedOn)
    {
        var (world, set) = await ComputedAsync(switchedOn);
        End(world, "cancelled");

        var applied = await ApplyAsync(world, set);

        Left(applied, world, ExecutorCodes.PeriodOutcomeUnknown);
        Dates(world, Member, Before);
        applied.Claims.Should().ContainSingle("the renewal Task gets no claim of the new version");
        applied.RetryCode.Should().BeNull("another try would say the same");
    }

    [Fact(DisplayName = "Row 135 control: the period is paid when its change set is applied and the renewal switch is off: the dates are applied and the answer is shown beside them")]
    public async Task Apply_AfterThePeriodWasPaid_WithTheSwitchOff()
    {
        var (world, set) = await ComputedAsync(switchedOn: false);
        End(world, "paid");

        var applied = await ApplyAsync(world, set);

        Written(applied, world, note: ExecutorCodes.RenewalSuperseded);
        Dates(world, Member, After);
    }

    [Theory(DisplayName = "Row 135: an earlier period is cancelled when the change set is applied: no renewal date is applied, in both positions of the renewal switch")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Apply_AfterAnEarlierPeriodWasCancelled(bool switchedOn)
    {
        var (world, set) = await ComputedAsync(switchedOn);
        world.AddPeriod(3, (int)IpRenewalDecisionRules.OutcomeCancelled);

        var applied = await ApplyAsync(world, set);

        Left(applied, world, ExecutorCodes.NeighbourOutcomeUnknown);
        Dates(world, Member, Before);
    }

    [Theory(DisplayName = "Row 135: an earlier period is cancelled when the change set is rolled back: no renewal date is restored, in both positions of the renewal switch")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rollback_AfterAnEarlierPeriodWasCancelled(bool switchedOn)
    {
        var (world, set) = await AppliedAsync(switchedOn);
        world.AddPeriod(3, (int)IpRenewalDecisionRules.OutcomeCancelled);

        var rolledBack = await RollbackAsync(world, set);

        Left(rolledBack, world, ExecutorCodes.NeighbourOutcomeUnknown);
        Dates(world, Member, After);
    }

    [Theory(DisplayName = "405n must-fire: a change set that recorded no inputs (a report of an earlier build) is not the same as now: with the renewal switch on no renewal date is applied; off, it is")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Apply_OfASetWithoutInputs(bool switchedOn)
    {
        var (world, set) = await ComputedAsync(switchedOn);

        var applied = await ApplyAsync(world, set with { Origin = null, Renewals = [] });

        if (switchedOn)
            Left(applied, world, ExecutorCodes.RenewalSuperseded);
        else
            Written(applied, world, note: ExecutorCodes.RenewalInputsUnavailable);
        Dates(world, Member, switchedOn ? Before : After);
    }

    [Theory(DisplayName = "405n must-fire: the facts cannot be read: with the renewal switch on the renewal date waits, the rest is applied and the run is tried again, which completes it; off, nothing is refused or delayed")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Apply_WhenTheFactsCannotBeRead(bool switchedOn)
    {
        var (world, set) = await ComputedAsync(switchedOn);
        world.BeforeFacts = () => throw new TimeoutException("throttled");

        var first = await ApplyAsync(world, set);

        if (!switchedOn)
        {
            Written(first, world, note: ExecutorCodes.RenewalInputsUnavailable);
            first.RetryCode.Should().BeNull();
            return;
        }

        Left(first, world, ExecutorCodes.RenewalInputsUnavailable, RecalculationItemState.Unavailable);
        first.RetryCode.Should().Be(ExecutorCodes.RenewalInputsUnavailable);
        first.Claims.Should().ContainSingle();
        Dates(world, Member, Before);

        world.BeforeFacts = null;
        var second = await ApplyAsync(world, set);
        second.Items.Should().OnlyContain(i => i.State == RecalculationItemState.Written);
        second.RetryCode.Should().BeNull();
        Dates(world, Member, After);
    }

    [Theory(DisplayName = "405ag: the right's family cannot be read when an apply compares a renewal date: whichever way the renewal switch stands the date waits, the item and the retry carry the family's own code, and the run that reads it writes the date")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Apply_WhenTheFamilyCannotBeRead(bool switchedOn)
    {
        var (world, set) = await ComputedAsync(switchedOn);
        world.BeforeFacts = () => throw new IpFamilyUnreadException();

        var first = await ApplyAsync(world, set);

        Left(first, world, "rules.facts.family_unreadable", RecalculationItemState.Unavailable);
        first.RetryCode.Should().Be("rules.facts.family_unreadable");
        Dates(world, Member, Before);

        world.BeforeFacts = null;
        (await ApplyAsync(world, set)).RetryCode.Should().BeNull();
        Dates(world, Member, After);
    }

    [Theory(DisplayName = "405n must-fire: the right's lease is another run's, or ends before the write: no renewal date is written in either position of the switch, and the run is tried again")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Apply_WithoutTheLease(bool switchedOn, bool heldByAnother)
    {
        var (world, set) = await ComputedAsync(switchedOn);
        if (heldByAnother)
            await world.Lease.TryAcquireAsync(RenewalRightGuard.LeaseIdOf(W.Right), null, TimeSpan.FromMinutes(2), CancellationToken.None);
        else
            world.AfterFacts = () => world.Lease.Advance(TimeSpan.FromMinutes(3));

        var applied = await ApplyAsync(world, set);

        Left(applied, world, ExecutorCodes.RenewalLeaseUnavailable, RecalculationItemState.Unavailable);
        applied.RetryCode.Should().Be(ExecutorCodes.RenewalLeaseUnavailable);
        Dates(world, Member, Before);
    }

    [Theory(DisplayName = "405n must-fire: the Task changes between the guard's read and the write: nothing is written with that proof, and the next try passes the guard again")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Apply_ATaskThatChangesInBetween_GoesBackThroughTheGuard(bool switchedOn)
    {
        var (world, set) = await ComputedAsync(switchedOn);
        var task = world.TaskOf(Member).Id;
        var pending = true;
        world.AfterFacts = () =>
        {
            if (pending)
                world.Edit(task, "sprk_eventname", "renamed");
            pending = false;
        };

        var applied = await ApplyAsync(world, set);

        Written(applied, world);
        world.Steps.Count(s => s == "facts").Should().Be(3, "two passes for the date that conflicted, one for the other");
        world.Rows[task]["sprk_eventname"].Should().Be("renamed");
    }

    [Theory(DisplayName = "405n must-fire: the Task and a fact change between the guard's read and the write: the second pass sees the new fact, and with the renewal switch on the date is not written")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Apply_AFactThatChangesWithTheConflict_IsSeen(bool switchedOn)
    {
        var (world, set) = await ComputedAsync(switchedOn);
        var task = world.TaskOf(Member).Id;
        world.AfterFacts = () =>
        {
            world.AfterFacts = null;
            world.Edit(task, "sprk_eventname", "renamed");
            world.Grant = new LocalDate(2022, 9, 1);
        };

        var applied = await ApplyAsync(world, set);

        if (switchedOn)
            Left(applied, world, ExecutorCodes.RenewalSuperseded);
        else
            Written(applied, world, ExecutorCodes.RenewalSuperseded);
        Dates(world, Member, switchedOn ? Before : After);
    }

    [Fact(DisplayName = "405n must-fire: a Task that keeps changing under the write is a conflict after the last try; each try had its own pass")]
    public async Task Apply_ATaskThatKeepsChanging_IsAConflict()
    {
        var (world, set) = await ComputedAsync(switchedOn: true);
        var task = world.TaskOf(Member).Id;
        world.AfterFacts = () => world.Edit(task, "sprk_eventname", Guid.NewGuid().ToString());

        var applied = await ApplyAsync(world, set);

        Left(applied, world, RecalculationCodes.StillChanging, RecalculationItemState.Conflict);
        world.Steps.Count(s => s == "facts").Should().Be(6, "three tries for each of the two dates");
        Dates(world, Member, Before);
    }

    [Theory(DisplayName = "405n: a person's date on a renewal Task is held for a person's decision, as for every Task, in both positions of the switch")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Apply_APersonsDate_IsHeld(bool switchedOn)
    {
        var (world, set) = await ComputedAsync(switchedOn);
        world.PersonEdits(world.TaskOf(Member).Id, DueDate, new DateOnly(2026, 6, 20));

        var applied = await ApplyAsync(world, set);

        var held = Of(applied, world, Member).Single(i => i.Column == DueDate);
        held.State.Should().Be(RecalculationItemState.Held);
        HeldFieldChange.TryParseKey(world.Rows[held.HeldChangeId!.Value].GetAttributeValue<string>(EngineEventColumns.IntentKey))!.Column.Should().Be(DueDate);
        DatesOf(world, Member).Should().Equal(new DateOnly(2026, 6, 20), After[1]);
    }

    [Theory(DisplayName = "405n: a renewal Task closed since the change set was computed is found and shown as closed, active or inactive alike; an open one is written")]
    [InlineData(EventStatusCode.Open, EventStatusCode.StateActive, true)]
    [InlineData(EventStatusCode.Closed, EventStatusCode.StateActive, false)]
    [InlineData(EventStatusCode.Cancelled, EventStatusCode.StateInactive, false)]
    [InlineData(EventStatusCode.NoFurtherAction, EventStatusCode.StateInactive, false)]
    public async Task Apply_TheStatusSaysWhetherATaskIsOpen(int status, int state, bool written)
    {
        var (world, set) = await ComputedAsync(switchedOn: true);
        var task = world.TaskOf(Member).Id;
        world.Edit(task, EventStateColumns.StatusCode, new OptionSetValue(status));
        world.Edit(task, EventStateColumns.StateCode, new OptionSetValue(state));

        var applied = await ApplyAsync(world, set);

        if (written)
            Written(applied, world);
        else
            Of(applied, world, Member).Should().OnlyContain(i => i.State == RecalculationItemState.Refused && i.Code == EngineEventWriter.NotOpenWorkCode);
    }

    // ── A right with a reinstatement (task 405d) ──

    /// <summary>The set as another planner's build stored it, or one that does not say what its dates were made from.</summary>
    private static RecalculationChangeSet MadeBy(RecalculationChangeSet set, string planner) => planner switch
    {
        "this" => set,
        "none recorded" => set with { Renewals = [] },
        _ => set with { Renewals = set.Renewals.Select(r => r with { Inputs = r.Inputs with { PlannerNumber = planner switch { "planner 5" => 5, "planner 6" => 6, _ => r.Inputs.PlannerNumber + (planner == "a later one" ? 1 : -1) } } }).ToList() },
    };

    /// <summary>Gives the right a reinstatement that leaves the periods to <paramref name="limit"/> behind. The Task's own period is 4.</summary>
    private static void Reinstate(W world, bool trusted = true, int limit = 3)
    {
        var record = IpReinstatementSamples.Record(IpReinstatementSamples.Facts(W.Right, limit, "2026-12-01", "7"));
        if (!trusted)
            IpReinstatementSamples.ChangedForAPerson(record);
        world.Reinstatements.Add(record);
    }

    private static Task<RecalculationWriteResult> WriteAsync(W world, RecalculationChangeSet set, string kind) => kind switch
    {
        "apply" => ApplyAsync(world, set),
        "rollback" => RollbackAsync(world, set),
        _ => PreviewAsync(world, set),
    };

    private static async Task<(W World, RecalculationChangeSet Set)> ReadyAsync(string kind, bool switchedOn, Action<W>? first = null) =>
        kind == "apply" ? await ComputedAsync(switchedOn, first: first) : await AppliedAsync(switchedOn, first: first);

    public static TheoryData<string, string, bool, bool> OtherPlanners()
    {
        var data = new TheoryData<string, string, bool, bool>();
        foreach (var kind in new[] { "apply", "rollback", "preview" })
            foreach (var planner in new[] { "an earlier one", "a later one", "none recorded" })
                foreach (var on in new[] { true, false })
                    foreach (var trusted in new[] { true, false })
                    {
                        if (planner != "none recorded" || kind == "apply") // a rollback of a set with no inputs has limits of its own
                            data.Add(kind, planner, on, trusted);
                    }

        return data;
    }

    [Theory(DisplayName = "405d must-fire: the change set of another planner, or one that names none, writes no renewal date of a right with a reinstatement, trusted or not, in both positions of the switch; the other rule's Task is written")]
    [MemberData(nameof(OtherPlanners))]
    public async Task AnotherPlannersDates_OfAReinstatedRight_AreLeft(string kind, string planner, bool switchedOn, bool trusted)
    {
        var (world, set) = await ReadyAsync(kind, switchedOn);
        var now = DatesOf(world, Member);
        Reinstate(world, trusted);

        var result = await WriteAsync(world, MadeBy(set, planner), kind);

        // With the switch on, the guard's own answer about a reinstatement that is not trusted comes first.
        var code = switchedOn && !trusted ? ExecutorCodes.PeriodOutcomeUnknown : ExecutorCodes.RenewalSuperseded;
        Of(result, world, Member).Should().HaveCount(2).And.OnlyContain(i => i.State == RecalculationItemState.Refused && i.Code == code);
        Of(result, world, "m1").Should().HaveCount(2).And.OnlyContain(i => i.State == (kind == "preview" ? RecalculationItemState.WouldBeWritten : RecalculationItemState.Written));
        DatesOf(world, Member).Should().Equal(now);
        result.RetryCode.Should().BeNull("another try would say the same");
    }

    public static TheoryData<string, bool, bool, int> PlannedBefore()
    {
        var data = new TheoryData<string, bool, bool, int>();
        foreach (var kind in new[] { "apply", "rollback", "preview" })
            foreach (var on in new[] { true, false })
                foreach (var trusted in new[] { true, false })
                    foreach (var limit in new[] { 3, 4 }) // below the Task's period, and that period itself
                        data.Add(kind, on, trusted, limit);
        return data;
    }

    [Theory(DisplayName = "405d must-fire: dates this planner planned before the right was reinstated are left as they are, in both positions of the switch, whether the period is above the limit or at it, and whether or not the reinstatement is trusted; the other rule's Task is written")]
    [MemberData(nameof(PlannedBefore))]
    public async Task DatesPlannedBeforeTheReinstatement_AreLeft(string kind, bool switchedOn, bool trusted, int limit)
    {
        var (world, set) = await ReadyAsync(kind, switchedOn);
        var now = DatesOf(world, Member);
        Reinstate(world, trusted, limit);

        var result = await WriteAsync(world, set, kind);

        // With the switch on, the guard's own answer comes first: what the period's row says, where the comparison asks it.
        var code = switchedOn && !trusted ? ExecutorCodes.PeriodOutcomeUnknown
            : switchedOn && kind != "apply" && limit == 4 ? ExecutorCodes.PeriodSettled : ExecutorCodes.RenewalSuperseded;
        Of(result, world, Member).Should().HaveCount(2).And.OnlyContain(i => i.State == RecalculationItemState.Refused && i.Code == code);
        Of(result, world, "m1").Should().HaveCount(2).And.OnlyContain(i => i.State == (kind == "preview" ? RecalculationItemState.WouldBeWritten : RecalculationItemState.Written));
        DatesOf(world, Member).Should().Equal(now);
        result.RetryCode.Should().BeNull("another try would say the same");
    }

    [Fact(DisplayName = "405d must-fire: this planner's dates are not equal to the right of now, the switch is off and the reinstatements cannot be read: the dates wait and the run is tried again; with none recorded the next try writes them with the note, as before")]
    public async Task UnequalDates_AndUnreadReinstatements_AreRetried()
    {
        var (world, set) = await ComputedAsync(switchedOn: false);
        world.Grant = world.Grant.PlusDays(1);
        world.ReinstatementsFault = new TimeoutException("records");

        var first = await ApplyAsync(world, set);

        Left(first, world, ExecutorCodes.RenewalInputsUnavailable, RecalculationItemState.Unavailable);
        first.RetryCode.Should().Be(ExecutorCodes.RenewalInputsUnavailable);
        Dates(world, Member, Before);

        world.ReinstatementsFault = null;
        var second = await ApplyAsync(world, set);
        second.RetryCode.Should().BeNull();
        Written(second, world, ExecutorCodes.RenewalSuperseded);
    }

    [Theory(DisplayName = "405d must-not-fire: without a reinstatement another planner's dates, and dates that are not equal, are written as before while the switch is off; this planner's dates of a right that was reinstated before they were planned are, in both positions")]
    [InlineData("apply", "this", false, false)]
    [InlineData("apply", "an earlier one", false, false)]
    [InlineData("rollback", "an earlier one", false, false)]
    [InlineData("apply", "none recorded", false, false)]
    [InlineData("apply", "this", true, true)]
    [InlineData("apply", "this", false, true)]
    [InlineData("rollback", "this", true, true)]
    [InlineData("rollback", "this", false, true)]
    public async Task OtherDates_AreWritten(string kind, string planner, bool switchedOn, bool reinstated)
    {
        var (world, set) = await ReadyAsync(kind, switchedOn, reinstated ? w => Reinstate(w) : null);
        if (!reinstated)
            world.Grant = world.Grant.PlusDays(1);

        var result = await WriteAsync(world, MadeBy(set, planner), kind);

        Of(result, world, Member).Should().HaveCount(2).And.OnlyContain(i => i.State == RecalculationItemState.Written);
        Dates(world, Member, kind == "apply" ? After : Before);
    }

    [Theory(DisplayName = "405ah must-fire: a change set stored under planner 5 is another planner's: of a right that was reinstated before its dates were planned they are left, where this planner's are written, in both positions")]
    [InlineData("apply", true)]
    [InlineData("apply", false)]
    [InlineData("rollback", true)]
    [InlineData("rollback", false)]
    public Task DatesOfPlanner5_AreAnotherPlanners(string kind, bool switchedOn) => DatesOfPlanner_AreLeft("planner 5", kind, switchedOn);

    [Theory(DisplayName = "405am must-fire: a change set stored under planner 6 is another planner's: of a right that was reinstated before its dates were planned they are left, where this planner's are written, in both positions")]
    [InlineData("apply", true)]
    [InlineData("apply", false)]
    [InlineData("rollback", true)]
    [InlineData("rollback", false)]
    public Task DatesOfPlanner6_AreAnotherPlanners(string kind, bool switchedOn) => DatesOfPlanner_AreLeft("planner 6", kind, switchedOn);

    private async Task DatesOfPlanner_AreLeft(string planner, string kind, bool switchedOn)
    {
        var (world, set) = await ReadyAsync(kind, switchedOn, w => Reinstate(w));
        var now = DatesOf(world, Member);

        var result = await WriteAsync(world, MadeBy(set, planner), kind);

        Of(result, world, Member).Should().HaveCount(2).And.OnlyContain(i => i.State == RecalculationItemState.Refused && i.Code == ExecutorCodes.RenewalSuperseded);
        DatesOf(world, Member).Should().Equal(now);

        await OtherDates_AreWritten(kind, "this", switchedOn, reinstated: true); // the same set under this planner
    }

    [Theory(DisplayName = "405d must-fire: the reinstatements cannot be read: another planner's renewal dates wait and the run is tried again, in both positions of the switch; the next try decides, and never says none")]
    [InlineData("apply", true)]
    [InlineData("apply", false)]
    [InlineData("rollback", true)]
    [InlineData("rollback", false)]
    public async Task UnreadReinstatements_AreRetried(string kind, bool switchedOn)
    {
        var (world, set) = await ReadyAsync(kind, switchedOn, w => Reinstate(w));
        var now = DatesOf(world, Member);
        world.ReinstatementsFault = new TimeoutException("records");

        var first = await WriteAsync(world, MadeBy(set, "an earlier one"), kind);

        Left(first, world, ExecutorCodes.RenewalInputsUnavailable, RecalculationItemState.Unavailable);
        first.RetryCode.Should().Be(ExecutorCodes.RenewalInputsUnavailable);
        DatesOf(world, Member).Should().Equal(now);

        world.ReinstatementsFault = null;
        var second = await WriteAsync(world, MadeBy(set, "an earlier one"), kind);
        Of(second, world, Member).Should().OnlyContain(i => i.State == RecalculationItemState.Refused && i.Code == ExecutorCodes.RenewalSuperseded);
        second.RetryCode.Should().BeNull();
        DatesOf(world, Member).Should().Equal(now);
    }

    [Theory(DisplayName = "405d must-fire: a reinstatement recorded after the facts were read is seen at the write")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AReinstatementAfterTheFacts_IsSeen(bool switchedOn)
    {
        var (world, set) = await ComputedAsync(switchedOn);
        world.AfterFacts = () =>
        {
            if (world.Reinstatements.Count == 0)
                Reinstate(world);
        };

        Left(await ApplyAsync(world, MadeBy(set, "an earlier one")), world, ExecutorCodes.RenewalSuperseded);
        Dates(world, Member, Before);
    }

    public static TheoryData<string, string, bool> BetweenTheReads()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var kind in new[] { "apply", "rollback", "preview" })
            foreach (var change in new[] { "recorded", "recorded, limit 4", "recorded, not trusted", "another limit", "another day", "gone", "not trusted any more", "not readable", "the same" })
                foreach (var on in new[] { true, false })
                    data.Add(kind, change, on);
        return data;
    }

    [Theory(DisplayName = "405d must-fire: this planner's dates are equal to the facts, and the right's reinstatement is recorded, changed, gone or not readable after the facts were read: nothing is written, for an apply, a rollback and its preview, in both positions of the switch; the same reinstatement at both reads is written")]
    [MemberData(nameof(BetweenTheReads))]
    public async Task WhatChangesBetweenTheReads_IsSeen(string kind, string change, bool switchedOn)
    {
        var (world, set) = await ReadyAsync(kind, switchedOn, change.StartsWith("recorded", StringComparison.Ordinal) ? null : w => Reinstate(w));
        var now = DatesOf(world, Member);
        world.AfterFacts = () => Change(world, change);

        var result = await WriteAsync(world, set, kind);

        var expected = change switch
        {
            "the same" => (kind == "preview" ? RecalculationItemState.WouldBeWritten : RecalculationItemState.Written, null),
            "not readable" => (RecalculationItemState.Unavailable, ExecutorCodes.RenewalInputsUnavailable),
            _ => (RecalculationItemState.Refused, ExecutorCodes.RenewalSuperseded),
        };
        var dates = Of(result, world, Member);
        dates.Should().HaveCount(2);
        (dates[0].State, dates[0].Code).Should().Be(expected, "the first date's turn is the one the change comes into");
        if (change == "the same" && kind != "preview")
        {
            Dates(world, Member, kind == "apply" ? After : Before);
        }
        else
        {
            DatesOf(world, Member)[0].Should().Be(now[0]);
            if (change != "gone" || switchedOn) // with the switch off the second date's turn finds a right without one, from its first read on
                DatesOf(world, Member).Should().Equal(now);
        }

        result.RetryCode.Should().Be(change == "not readable" ? ExecutorCodes.RenewalInputsUnavailable : null);
    }

    [Theory(DisplayName = "405d must-fire: the reinstatement is the last read before the write: for a rollback, one that is recorded or changed while the period's row is read is still seen")]
    [InlineData("recorded", true)]
    [InlineData("recorded", false)]
    [InlineData("gone", true)]
    [InlineData("gone", false)]
    public async Task TheReinstatement_IsReadLast(string change, bool switchedOn)
    {
        var (world, set) = await AppliedAsync(switchedOn, first: change == "recorded" ? null : w => Reinstate(w));
        var factsRead = false;
        world.AfterFacts = () => factsRead = true;
        world.BeforeQuery = table =>
        {
            if (factsRead && table == IpRenewalPeriodWriter.Table)
                Change(world, change);
        };

        var first = Of(await RollbackAsync(world, set), world, Member)[0];

        (first.State, first.Code).Should().Be((RecalculationItemState.Refused, ExecutorCodes.RenewalSuperseded));
        DatesOf(world, Member)[0].Should().Be(After[0]);
    }

    /// <summary>What another writer does to the right's reinstatement.</summary>
    private static void Change(W world, string change)
    {
        if (change == "not readable")
            world.ReinstatementsFault = new TimeoutException("records");
        if (change is "not readable" or "the same")
            return;
        world.Reinstatements.Clear();
        if (change == "another day")
            world.Reinstatements.Add(IpReinstatementSamples.Record(IpReinstatementSamples.Facts(W.Right, 3, "2026-12-02", "7")));
        else if (change != "gone")
            Reinstate(world, trusted: !change.Contains("not trusted", StringComparison.Ordinal), limit: change switch { "another limit" => 2, "recorded, limit 4" => 4, _ => 3 });
    }

    [Theory(DisplayName = "405d must-fire: the reinstatements cannot be read: this planner's equal dates of a right without one wait too, in both positions of the switch; the next try writes them")]
    [InlineData("apply", true)]
    [InlineData("apply", false)]
    [InlineData("rollback", true)]
    [InlineData("rollback", false)]
    public async Task UnreadReinstatements_NeverMeanNone(string kind, bool switchedOn)
    {
        var (world, set) = await ReadyAsync(kind, switchedOn);
        world.ReinstatementsFault = new TimeoutException("records");

        var first = await WriteAsync(world, set, kind);

        Left(first, world, ExecutorCodes.RenewalInputsUnavailable, RecalculationItemState.Unavailable);
        first.RetryCode.Should().Be(ExecutorCodes.RenewalInputsUnavailable);

        world.ReinstatementsFault = null;
        Of(await WriteAsync(world, set, kind), world, Member).Should().OnlyContain(i => i.State == RecalculationItemState.Written && i.Note == null);
    }

    [Theory(DisplayName = "405d must-fire: the right's reinstatement cannot be read among the facts: the renewal dates of an apply, a rollback and its preview wait and the run is tried again, with and without a reinstatement, in both positions of the switch; the next try writes them")]
    [InlineData("apply", true, false)]
    [InlineData("apply", false, false)]
    [InlineData("apply", false, true)]
    [InlineData("rollback", true, false)]
    [InlineData("rollback", false, false)]
    [InlineData("rollback", false, true)]
    [InlineData("preview", true, false)]
    [InlineData("preview", false, false)]
    [InlineData("preview", false, true)]
    public async Task AReinstatementTheFactsCannotRead_IsRetried(string kind, bool switchedOn, bool reinstated)
    {
        var (world, set) = await ReadyAsync(kind, switchedOn, reinstated ? w => Reinstate(w) : null);
        var now = DatesOf(world, Member);
        world.BeforeFacts = () => throw new InvalidOperationException("facts", new IpReinstatementUnreadException());

        var first = await WriteAsync(world, set, kind);

        Of(first, world, Member).Should().HaveCount(2).And.OnlyContain(i => i.State == RecalculationItemState.Unavailable && i.Code == ExecutorCodes.RenewalInputsUnavailable);
        first.RetryCode.Should().Be(ExecutorCodes.RenewalInputsUnavailable);
        DatesOf(world, Member).Should().Equal(now);

        world.BeforeFacts = null;
        var second = await WriteAsync(world, set, kind);
        second.RetryCode.Should().BeNull();
        Of(second, world, Member).Should().HaveCount(2).And.OnlyContain(i =>
            i.State == (kind == "preview" ? RecalculationItemState.WouldBeWritten : RecalculationItemState.Written) && i.Note == null);
    }

    // ── Beside a check pass (slice 2f) ──

    private const string Grace = "period:4/grace";
    private static readonly Guid CheckRun = Guid.Parse("405e2b00-0000-4000-8000-0000000c0001");

    /// <summary>The later release's plan of the period: the Task the change set moves, and one that no run has made yet.</summary>
    private static OutcomePlan LaterPeriod() => W.Plan(W.Release2, W.TaskIntent(Member, 2, NewDue, NewFinal), W.TaskIntent(Grace, 2, NewFinal));

    /// <summary>The period has its two Tasks, once each, with the later release's dates, and nothing holds the lease.</summary>
    private static void OneSetOfTasks(W world)
    {
        world.Members().Should().BeEquivalentTo(Member, "m1", Grace);
        Dates(world, Member, After);
        W.DateOf(world.TaskOf(Grace), DueDate).Should().Be(new DateOnly(2026, 12, 15));
        world.Lease.IsHeld(RenewalRightGuard.LeaseIdOf(W.Right)).Should().BeFalse();
    }

    [Theory(DisplayName = "405n must-fire: a check pass runs while an apply is between its comparison and its write: with the lease held the pass is retried; when the lease has ended the apply writes no date with it and is run again. Either way there is one set of Tasks with the new dates")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACheckPassDuringAnApply(bool leaseEnds)
    {
        var (world, set) = await ComputedAsync(switchedOn: true);
        Task<PlanExecutionResult>? pass = null;
        world.AfterFacts = () =>
        {
            world.AfterFacts = null;
            if (leaseEnds)
                world.Lease.Advance(TimeSpan.FromMinutes(3));
            pass = world.CheckPassAsync(LaterPeriod(), CheckRun, 4);
            pass.IsCompleted.Should().BeTrue("it ran from start to end here");
        };

        var applied = await ApplyAsync(world, set);

        var checkedNow = await pass!;
        if (leaseEnds)
        {
            checkedNow.State.Should().Be(PlanExecutionState.Executed);
            Left(applied, world, ExecutorCodes.RenewalLeaseUnavailable, RecalculationItemState.Unavailable);
            Dates(world, Member, Before);
            applied.RetryCode.Should().Be(ExecutorCodes.RenewalLeaseUnavailable);
            (await ApplyAsync(world, set)).RetryCode.Should().BeNull();
        }
        else
        {
            (checkedNow.State, checkedNow.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalLeaseUnavailable));
            Written(applied, world);
            world.Members().Should().NotContain(Grace);
            (await world.CheckPassAsync(LaterPeriod(), CheckRun, 4)).State.Should().Be(PlanExecutionState.Executed);
        }

        OneSetOfTasks(world);
    }

    [Theory(DisplayName = "405n must-fire: an apply runs while a check pass is between its comparison and its create: with the lease held the apply leaves the dates and is run again; when the lease has ended the pass creates nothing with it and is retried. Either way there is one set of Tasks with the new dates")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnApplyDuringACheckPass(bool leaseEnds)
    {
        var (world, set) = await ComputedAsync(switchedOn: true);
        Task<RecalculationWriteResult>? apply = null;
        world.AfterFacts = () =>
        {
            world.AfterFacts = null;
            if (leaseEnds)
                world.Lease.Advance(TimeSpan.FromMinutes(3));
            apply = ApplyAsync(world, set);
            apply.IsCompleted.Should().BeTrue("it ran from start to end here");
        };
        var plan = LaterPeriod() with { Intents = LaterPeriod().Intents.Skip(1).ToList() };

        var pass = await world.CheckPassAsync(plan, CheckRun, 4);

        var applied = await apply!;
        if (leaseEnds)
        {
            Written(applied, world);
            (pass.State, pass.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalLeaseUnavailable));
            world.Members().Should().NotContain(Grace);
            (await world.CheckPassAsync(plan, CheckRun, 4)).State.Should().Be(PlanExecutionState.Executed);
        }
        else
        {
            pass.State.Should().Be(PlanExecutionState.Executed);
            applied.RetryCode.Should().Be(ExecutorCodes.RenewalLeaseUnavailable);
            Dates(world, Member, Before);
            (await ApplyAsync(world, set)).RetryCode.Should().BeNull();
        }

        OneSetOfTasks(world);
    }

    // ── No claim for a renewal period's Task, and what the next evaluation of the new version makes (slice 2g) ──

    private static readonly Guid Later1 = Guid.Parse("405e2b00-0000-4000-8000-0000000e0011");
    private static readonly Guid Later2 = Guid.Parse("405e2b00-0000-4000-8000-0000000e0012");
    private static readonly Guid Later3 = Guid.Parse("405e2b00-0000-4000-8000-0000000e0013");

    /// <summary>The renewal Task and the other rule's, each as the earlier release made it and brought to <paramref name="state"/>, and the later release's change
    /// set of them. Only "moved" moves a date.</summary>
    private static async Task<(W World, RecalculationChangeSet Set, OutcomePlan Plan)> StandingAsync(bool switchedOn, string state)
    {
        var world = new W { SwitchedOn = switchedOn };
        world.AddPeriod(4);
        (await world.EvaluateAsync(Earlier(), Evaluation, W.Release1)).State.Should().Be(PlanExecutionState.Executed);
        foreach (var task in new[] { world.TaskOf(Member), world.TaskOf("m1") })
        {
            if (state is "completed" or "closed" or "inactive")
                world.Edit(task.Id, EventStateColumns.StatusCode, new OptionSetValue(state == "closed" ? EventStatusCode.Closed : EventStatusCode.Completed));
            if (state == "inactive")
                world.Edit(task.Id, EventStateColumns.StateCode, new OptionSetValue(EventStatusCode.StateInactive));
        }

        var plan = state == "open" ? W.Plan(W.Release2, W.TaskIntent(Member, 2, Due, Final), W.TaskIntent("m1", 2, Due, Final)) : Later();
        return (world, await world.ComputeAsync(ApplyRun, plan, W.Release2), plan);
    }

    private static void HasOneTaskEach(W world) => world.Members().Should().BeEquivalentTo([Member, "m1"], "one Task per member");

    [Theory(DisplayName = "405n must-fire: a recalculation lists and writes no claim-only row for a renewal period's Task, whether its dates move, stand, or may not move; the next evaluation of the new version finds the Task itself and makes no second one, and the other rule's Task keeps its claim")]
    [InlineData(true, "open")]
    [InlineData(true, "moved")]
    [InlineData(true, "completed")]
    [InlineData(true, "closed")]
    [InlineData(true, "inactive")]
    [InlineData(false, "open")]
    [InlineData(false, "moved")]
    [InlineData(false, "completed")]
    [InlineData(false, "closed")]
    [InlineData(false, "inactive")]
    public async Task ARenewalTask_GetsNoClaim_AndNoSecondTask(bool switchedOn, string state)
    {
        var (world, set, plan) = await StandingAsync(switchedOn, state);
        var (task, other) = (world.TaskOf(Member).Id, world.TaskOf("m1").Id);
        set.Items.Where(i => i.Kind == ChangeSetItemKind.ClaimOnly).Select(i => i.TaskId).Should().Equal(state == "moved" ? Array.Empty<Guid?>() : [other]);
        (set.UnchangedCount, set.ErrorCount).Should().Be((state == "moved" ? 0 : 1, 0), "the renewal Task is unchanged, never an error and never lost");

        var applied = await ApplyAsync(world, set);

        applied.Claims.Should().ContainSingle("the other rule's Task only").Which.TaskId.Should().Be(other);
        (await world.Creator.FindClaimAsync(plan.Intents[0].IntentId, CancellationToken.None)).Should().BeNull("nothing holds the renewal Task's new key");
        Dates(world, Member, state == "moved" ? After : Before);

        var next = await world.RunAsync(plan, Later1);

        next.State.Should().Be(PlanExecutionState.Executed);
        next.Intents![0].Should().Match<IntentOutcome>(i =>
            i.State == nameof(IntentState.AlreadyApplied) && i.Code == ExecutorCodes.PeriodTaskExists && i.EventId == task);
        next.Intents![1].State.Should().Be(nameof(IntentState.AlreadyApplied), "its claim answers, as before");
        HasOneTaskEach(world);
    }

    [Theory(DisplayName = "405n must-fire: a Task that stopped being open work, or got a person's date, after the change set was computed is not moved and gets no claim either; the next evaluation makes no second one")]
    [InlineData("completed")]
    [InlineData("held")]
    public async Task ATaskNotMovedAtTheWrite_GetsNoClaim(string what)
    {
        var (world, set) = await ComputedAsync(switchedOn: true);
        if (what == "completed")
            world.Edit(world.TaskOf(Member).Id, EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Completed));
        else
            world.PersonEdits(world.TaskOf(Member).Id, DueDate, new DateOnly(2026, 6, 20));

        var applied = await ApplyAsync(world, set);

        var first = Of(applied, world, Member)[0];
        (first.State, first.Code).Should().Be(what == "completed" ? (RecalculationItemState.Refused, EngineEventWriter.NotOpenWorkCode) : (RecalculationItemState.Held, first.Code));
        applied.Claims.Should().ContainSingle().Which.TaskId.Should().Be(world.TaskOf("m1").Id);
        (await world.RunAsync(Later(), Later1)).Intents![0].Code.Should().Be(ExecutorCodes.PeriodTaskExists);
        HasOneTaskEach(world);
    }

    [Theory(DisplayName = "405n must-fire: the renewal Task is deleted after the recalculation: the next ordinary run, or check pass, of the new version makes it again, with the new dates; nothing stands for a Task that is gone")]
    [InlineData(true, "open", false)]
    [InlineData(true, "open", true)]
    [InlineData(true, "moved", false)]
    [InlineData(true, "moved", true)]
    [InlineData(true, "completed", false)]
    [InlineData(true, "completed", true)]
    [InlineData(false, "moved", false)]
    [InlineData(false, "moved", true)]
    [InlineData(false, "completed", false)]
    [InlineData(false, "completed", true)]
    public async Task ADeletedTask_IsPlannedAgain(bool switchedOn, string state, bool check)
    {
        var (world, set, plan) = await StandingAsync(switchedOn, state);
        await ApplyAsync(world, set);
        world.Rows.Remove(world.TaskOf(Member).Id);

        var next = check ? await world.CheckPassAsync(plan, Later1, 4) : await world.RunAsync(plan, Later1);

        next.State.Should().Be(PlanExecutionState.Executed);
        (next.Intents![0].State, next.Intents![0].Code).Should().Be((nameof(IntentState.Applied), null));
        Dates(world, Member, state == "open" ? Before : After);
        HasOneTaskEach(world);
        var again = check ? await world.CheckPassAsync(plan, Later1, 4) : await world.RunAsync(plan, Later1);
        again.State.Should().Be(PlanExecutionState.Executed);
        HasOneTaskEach(world);
    }

    [Theory(DisplayName = "405n must-fire: the period's Task still waits for a person when the change set is made: no claim is written for it, and after the waiting item was deleted a check pass makes it again")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADeletedWaitingItem_IsPlannedAgain(bool switchedOn)
    {
        var world = new W { SwitchedOn = switchedOn };
        world.AddPeriod(4);
        await world.EvaluateAsync(W.Plan(W.Release1, W.TaskIntent(Member, 1, Due, Final) with { Gate = ContentGate.Confirm }), Evaluation, W.Release1);
        var waiting = world.EngineRows.Should().ContainSingle().Subject;
        waiting.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState).Value.Should().Be((int)EngineConfirmationState.Pending, "the test's premise");
        var plan = W.Plan(W.Release2, W.TaskIntent(Member, 2, NewDue, NewFinal) with { Gate = ContentGate.Confirm });
        var set = await world.ComputeAsync(ApplyRun, plan, W.Release2);
        set.Items.Should().ContainSingle("a waiting item is not a Task yet, so the plan's Task is listed as one to come").Which.Kind.Should().Be(ChangeSetItemKind.Created);

        var applied = await ApplyAsync(world, set);

        (applied.Items.Count, applied.Claims.Count).Should().Be((0, 0));
        world.EngineRows.Should().ContainSingle();
        world.Rows.Remove(waiting.Id);

        var next = await world.CheckPassAsync(plan, Later1, 4);

        next.State.Should().Be(PlanExecutionState.Executed);
        next.Intents![0].State.Should().Be(nameof(IntentState.AwaitingConfirmation));
        world.EngineRows.Should().ContainSingle().Which.GetAttributeValue<string>(EngineEventColumns.IntentKey).Should().Be(plan.Intents[0].IntentId);
    }

    [Theory(DisplayName = "405n must-fire: the period's Tasks cannot be read when the new version is evaluated after a recalculation: nothing is created and the run is tried again, which finds the Task")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheLookUpFaults_NothingIsCreated(bool switchedOn)
    {
        var (world, set, plan) = await StandingAsync(switchedOn, "moved");
        await ApplyAsync(world, set);
        world.BeforeQuery = table =>
        {
            if (table == EngineEventColumns.Table)
                throw new TimeoutException("throttled");
        };

        var first = await world.RunAsync(plan, Later1);

        (first.State, first.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.PeriodTasksUnread));
        HasOneTaskEach(world);

        world.BeforeQuery = null;
        var second = await world.RunAsync(plan, Later1);
        (second.State, second.Intents![0].Code).Should().Be((PlanExecutionState.Executed, ExecutorCodes.PeriodTaskExists));
        HasOneTaskEach(world);
    }

    [Theory(DisplayName = "405n must-fire: a renewal Task that names no engine right is reported as an error for a person, never as unchanged, moved or to come; the look-up reads by right and does not find it, so the next evaluation makes the period's Task beside it (a known limit)")]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task ATaskWithNoRight_IsAnError(bool sealed_, bool moves)
    {
        var world = new W();
        world.AddPeriod(4);
        await world.EvaluateAsync(Earlier(), Evaluation, W.Release1);
        var task = world.TaskOf(Member);
        world.Edit(task.Id, EngineEventColumns.EngineRight, null!);
        if (sealed_)
            task.Sealed();
        var plan = moves ? Later() : W.Plan(W.Release2, W.TaskIntent(Member, 2, Due, Final), W.TaskIntent("m1", 2, Due, Final));

        var set = await world.ComputeAsync(ApplyRun, plan, W.Release2);

        (set.ErrorCount, set.UnchangedCount).Should().Be((1, 0));
        set.NotSelectedCount.Should().Be(sealed_ ? 0 : 1, "a row that is not verified is counted as before");
        set.Items.Should().OnlyContain(i => i.Key.MemberKey == "m1");
        (await ApplyAsync(world, set)).Claims.Should().ContainSingle().Which.TaskId.Should().Be(world.TaskOf("m1").Id);

        var next = await world.RunAsync(plan, Later1);

        next.Intents![0].State.Should().Be(nameof(IntentState.Applied));
        world.Members().Should().BeEquivalentTo([Member, "m1", Member], "the limit the build note names");
    }

    [Theory(DisplayName = "405n must-fire: the rule's Task type was changed: the recalculation reports the Task as an error for a person, never as unchanged or moved, and the next evaluation creates nothing, names the Task and asks for a review; nothing blocks the plan's other Tasks")]
    [InlineData(true, "open")]
    [InlineData(true, "moved")]
    [InlineData(true, "completed")]
    [InlineData(false, "moved")]
    public async Task AChangedTaskType_IsShown_AndMakesNoSecondTask(bool switchedOn, string state)
    {
        var (world, _, old) = await StandingAsync(switchedOn, state);
        var task = world.TaskOf(Member);
        var plan = old with { Intents = [((CreateTaskIntent)old.Intents[0]) with { TypeCode = "PAT.RESP.NEW" }, old.Intents[1]] };

        var set = await world.ComputeAsync(ApplyRun, plan, W.Release2);

        (set.ErrorCount, set.UnchangedCount).Should().Be((1, 0));
        set.Items.Should().NotBeEmpty().And.OnlyContain(i => i.Key.MemberKey == "m1");
        await ApplyAsync(world, set);
        Dates(world, Member, Before);

        foreach (var check in new[] { false, true })
        {
            var next = check ? await world.CheckPassAsync(plan, Later2, 4) : await world.RunAsync(plan, Later1);
            next.State.Should().Be(PlanExecutionState.Executed, "another read would say the same");
            next.Intents![0].Should().Match<IntentOutcome>(i =>
                i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodTaskOtherType && i.LookalikeEventId == task.Id && i.EventId == null);
            var shown = RunDiagnostics.WithExecution([], next.Intents, null, next.Reviews, out _);
            shown.Should().ContainSingle().Which.Kind.Should().Be(RunDiagnostics.RenewalPeriodReviewKind);
        }

        HasOneTaskEach(world);
        world.EngineRows.Should().NotContain(r => r.GetAttributeValue<string>("sprk_eventtypecode") == "PAT.RESP.NEW");

        world.Rows.Remove(task.Id);
        (await world.RunAsync(plan, Later3)).Intents![0].State.Should().Be(nameof(IntentState.Applied), "the way out the code's text names");
    }

    // ── A Task of a later version (slices 2h and 2i) ──

    [Theory(DisplayName = "405n must-fire: a Task a later version of the rule made than the plan's is an error for a person, renewal or not, open or completed: not unchanged, not to come, and never written. An ordinary Task the plan holds gets the claim only, no date, still an error; a renewal period's Task has no item. The next ordinary evaluation of the plan's version makes no second Task of either; the other Task is as before")]
    [InlineData(Member, "one date", true)]
    [InlineData(Member, "one date", false)]
    [InlineData(Member, "two dates", true)]
    [InlineData(Member, "two dates", false)]
    [InlineData(Member, "no date", true)]
    [InlineData(Member, "completed", true)]
    [InlineData(Member, "not planned", true)]
    [InlineData("m1", "one date", true)]
    [InlineData("m1", "one date", false)]
    [InlineData("m1", "two dates", true)]
    [InlineData("m1", "two dates", false)]
    [InlineData("m1", "no date", false)]
    [InlineData("m1", "completed", false)]
    [InlineData("m1", "not planned", false)]
    public async Task ATaskOfALaterVersion_IsAnError(string member, string kind, bool switchedOn)
    {
        var world = new W { SwitchedOn = switchedOn, InForce = W.Release1 };
        world.AddPeriod(4);
        var other = member == Member ? "m1" : Member;
        (await world.EvaluateAsync(W.Plan(W.Release2, W.TaskIntent(member, 2, NewDue, NewFinal)), Evaluation, W.Release2)).State.Should().Be(PlanExecutionState.Executed);
        (await world.EvaluateAsync(W.Plan(W.Release1, W.TaskIntent(other, 1, NewDue, NewFinal)), OtherRun, W.Release1)).State.Should().Be(PlanExecutionState.Executed);
        world.Members().Should().BeEquivalentTo([Member, "m1"], "the test's premise");
        var task = world.TaskOf(member);
        if (kind == "completed")
            world.Edit(task.Id, EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Completed));
        var (due, final) = kind == "no date" ? (NewDue, NewFinal) : (Due, kind == "one date" ? NewFinal : Final);
        var plan = W.Plan(W.Release1, [.. kind == "not planned" ? Array.Empty<PlanIntent>() : [W.TaskIntent(member, 1, due, final)], W.TaskIntent(other, 1, Due, NewFinal)]);
        var rows = world.EngineRows.Count;
        var claimed = member != Member && kind != "not planned" ? 1 : 0;

        var set = await world.ComputeAsync(ApplyRun, plan, W.Release1);

        (set.ErrorCount, set.UnchangedCount, set.NotSelectedCount).Should().Be((1, 0, 0));
        set.Items.Should().ContainSingle(i => i.Key.MemberKey == other).Which.Kind.Should().Be(ChangeSetItemKind.Changed);
        set.Items.Where(i => i.Key.MemberKey == member).Should().HaveCount(claimed);
        if (claimed == 1)
        {
            set.Items.Single(i => i.Key.MemberKey == member).Should().Match<ChangeSetItem>(i => i.Kind == ChangeSetItemKind.ClaimOnly && i.TaskId == task.Id
                && i.NewIntentId == plan.Intents[0].IntentId && i.NewRuleVersion == "1" && i.Column == null && i.Before == null && i.After == null);
        }

        world.Log.Text.Should().Contain(RecalculationCodes.TaskOfLaterVersion).And.Contain(task.Id.ToString("D"));

        var applied = await ApplyAsync(world, set);

        applied.Items.Should().ContainSingle().Which.State.Should().Be(RecalculationItemState.Written);
        applied.Claims.Where(c => c.TaskId == task.Id).Select(c => c.Outcome).Should().Equal(Enumerable.Repeat(EngineEventCreateOutcome.Created, claimed));
        Dates(world, member, After);
        world.Updates.Should().NotContain(u => u.Id == task.Id, "nothing is written on the Task");
        world.EngineRows.Should().HaveCount(rows + claimed, "no Task and no held change is made, and no claim but the ordinary Task's");

        var next = await world.RunAsync(plan, Later1);

        next.State.Should().Be(PlanExecutionState.Executed);
        next.Intents!.Select(i => i.State).Should().OnlyContain(s => s == nameof(IntentState.AlreadyApplied));
        HasOneTaskEach(world);
        var again = await world.ComputeAsync(Later2, plan, W.Release1);
        again.ErrorCount.Should().Be(1, "a person still looks");
        again.Items.Should().NotContain(i => i.Key.MemberKey == member, "its claim is held now");
    }

    /// <summary>The ordinary Task m1 made by version 2, with the later dates, and version 1's plan of it, which is in force again.</summary>
    private static async Task<(W World, Entity Task, CreateTaskIntent Intent)> LaterVersionsTaskAsync(bool datesMove)
    {
        var world = new W { InForce = W.Release1 };
        await world.EvaluateAsync(W.Plan(W.Release2, W.TaskIntent("m1", 2, NewDue, NewFinal)), Evaluation, W.Release2);
        return (world, world.TaskOf("m1"), datesMove ? W.TaskIntent("m1", 1, Due, Final) : W.TaskIntent("m1", 1, NewDue, NewFinal));
    }

    [Theory(DisplayName = "405n: a rollback of a set with the claim of a later version's Task restores the other Task's dates and leaves the claim as it is; the next evaluation, of the earlier version or of the later one, makes no second Task")]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task ARollback_KeepsTheClaimOfALaterVersionsTask(bool datesMove, bool completed)
    {
        var (world, task, intent) = await LaterVersionsTaskAsync(datesMove);
        if (completed)
            world.Edit(task.Id, EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Completed));
        await world.EvaluateAsync(W.Plan(W.Release1, W.TaskIntent("m2", 1, Due, Final)), OtherRun, W.Release1);
        var plan = W.Plan(W.Release1, intent, W.TaskIntent("m2", 1, NewDue, NewFinal));
        var set = await world.ComputeAsync(ApplyRun, plan, W.Release1);
        var claim = (await ApplyAsync(world, set)).Claims.Single(c => c.TaskId == task.Id).ClaimEventId!.Value;
        var before = world.Rows[claim].Attributes.ToList();

        var preview = await PreviewAsync(world, set);
        var result = await RollbackAsync(world, set);

        foreach (var answer in new[] { preview, result })
        {
            answer.Items.Should().HaveCount(2).And.OnlyContain(i => i.TaskId == world.TaskOf("m2").Id, "the claim is no item of a rollback");
            answer.Claims.Should().BeEmpty();
        }

        Dates(world, "m2", Before);
        Dates(world, "m1", After);
        world.Rows[claim].Attributes.Should().Equal(before);
        ClaimOnlyRow.Is(world.Rows[claim].Verified(W.App)).Should().BeTrue();

        (await world.RunAsync(plan, Later1)).Intents!.Should().OnlyContain(i => i.State == nameof(IntentState.AlreadyApplied));
        world.InForce = W.Release2;
        (await world.RunAsync(W.Plan(W.Release2, W.TaskIntent("m1", 2, NewDue, NewFinal)), Later3)).Intents!.Should().OnlyContain(i => i.State == nameof(IntentState.AlreadyApplied));
        world.Members().Should().BeEquivalentTo(["m1", "m2"], "one Task per member");
    }

    [Fact(DisplayName = "405n must-not-fire: the plan's stamps cannot be carried in a claim: the later version's Task is one error, not two, and has no item")]
    public async Task ALaterVersionsTask_WhoseClaimCannotBeCarried_IsOneError()
    {
        var (world, _, intent) = await LaterVersionsTaskAsync(datesMove: true);

        var set = await world.ComputeAsync(ApplyRun, W.Plan(W.Release1, intent with { Trace = intent.Trace with { Rule = intent.Rule with { ContentHash = "not a hash" } } }), W.Release1);

        set.ErrorCount.Should().Be(1);
        set.Items.Should().BeEmpty();
        world.Log.Text.Should().Contain(RecalculationCodes.TaskOfLaterVersion).And.NotContain(RecalculationCodes.TaskStampsUnusable);
    }

    [Theory(DisplayName = "405n must-fire: a later version's ordinary Task that is secure, or filed under a secure Action, is counted once as waiting, and nothing else: no error, no item and no claim in the set, its report, the apply, the rollback or its preview, and no id or code in the log")]
    [InlineData("the Task", true)]
    [InlineData("the Task", false)]
    [InlineData("the Action", true)]
    [InlineData("the Action", false)]
    public async Task ASecureTaskOfALaterVersion_IsCountedOnce_AsWaiting(string secure, bool datesMove)
    {
        var (world, task, intent) = await LaterVersionsTaskAsync(datesMove);
        world.Rows[secure == "the Task" ? task.Id : W.Action]["owningteam"] = new EntityReference("team", W.SecureTeam);
        var rows = world.EngineRows.Count;

        var set = await world.ComputeAsync(ApplyRun, W.Plan(W.Release1, intent), W.Release1);

        set.SecureWaiting.Should().Be(new SecureWaiting(1, 1), "one Task, once");
        (set.ErrorCount, set.UnchangedCount, set.NotSelectedCount, set.ClaimOnlyCount).Should().Be((0, 0, 0, 0));
        set.Items.Should().BeEmpty();
        System.Text.Encoding.UTF8.GetString(ChangeSetReport.Write(set)).Should().NotContainAny(task.Id.ToString("D"), intent.IntentId, RecalculationCodes.TaskOfLaterVersion);
        foreach (var answer in new[] { await ApplyAsync(world, set), await PreviewAsync(world, set), await RollbackAsync(world, set) })
            (answer.RefusedCode, answer.Items.Count, answer.Claims.Count).Should().Be((null, 0, 0));
        world.EngineRows.Should().HaveCount(rows);
        world.Log.Text.Should().NotContainAny(task.Id.ToString("D"), intent.IntentId, RecalculationCodes.TaskOfLaterVersion);
    }

    [Theory(DisplayName = "405n must-not-fire: a Task made at the plan's version, or before it, is judged as before; so is one an earlier version made and a later one recalculated, whose stamp is above the plan's version: its key says who made it")]
    [InlineData(1, 1, false)]
    [InlineData(1, 2, false)]
    [InlineData(1, 1, true)]
    public async Task ATaskOfThePlansVersionOrEarlier_IsAsBefore(int made, int planned, bool stampedLater)
    {
        var world = new W();
        world.AddPeriod(4);
        var release = planned == 1 ? W.Release1 : W.Release2;
        await world.EvaluateAsync(W.Plan(W.Release1, W.TaskIntent(Member, made, Due, Final), W.TaskIntent("m1", made, Due, Final)), Evaluation, W.Release1);
        foreach (var task in stampedLater ? new[] { world.TaskOf(Member), world.TaskOf("m1") } : [])
        {
            world.Edit(task.Id, EngineEventColumns.RuleVersion, "2");
            task.Sealed();
        }

        var set = await world.ComputeAsync(ApplyRun, W.Plan(release, W.TaskIntent(Member, planned, NewDue, NewFinal), W.TaskIntent("m1", planned, NewDue, NewFinal)), release);

        set.ErrorCount.Should().Be(0);
        set.Items.Should().HaveCount(4).And.OnlyContain(i => i.Kind == ChangeSetItemKind.Changed);
        world.Log.Text.Should().NotContain(RecalculationCodes.TaskOfLaterVersion);
    }

    // ── Error Tasks in the log (slice 2h) ──

    [Theory(DisplayName = "405n must-fire: each kind of error about a Task has its code, and the log names the code and the Task; a secure Task, or one filed under a secure Action, is only counted as waiting, and the log names neither its id nor the code")]
    [InlineData("two Tasks", RecalculationCodes.DuplicateTasks, "")]
    [InlineData("two Tasks", RecalculationCodes.DuplicateTasks, "the Task")]
    [InlineData("two Tasks", RecalculationCodes.DuplicateTasks, "the Action")]
    [InlineData("no right", RecalculationCodes.TaskEngineRightUntrusted, "")]
    [InlineData("no right", RecalculationCodes.TaskEngineRightUntrusted, "the Task")]
    [InlineData("no right", RecalculationCodes.TaskEngineRightUntrusted, "the Action")]
    [InlineData("a later version", RecalculationCodes.TaskOfLaterVersion, "")]
    [InlineData("a later version", RecalculationCodes.TaskOfLaterVersion, "the Task")]
    [InlineData("a later version", RecalculationCodes.TaskOfLaterVersion, "the Action")]
    [InlineData("another type", RecalculationCodes.TaskOtherType, "")]
    [InlineData("another type", RecalculationCodes.TaskOtherType, "the Task")]
    [InlineData("another type", RecalculationCodes.TaskOtherType, "the Action")]
    [InlineData("stamps of a moved Task", RecalculationCodes.TaskStampsUnusable, "")]
    [InlineData("stamps of a moved Task", RecalculationCodes.TaskStampsUnusable, "the Task")]
    [InlineData("stamps of a claim", RecalculationCodes.TaskStampsUnusable, "")]
    [InlineData("stamps of a claim", RecalculationCodes.TaskStampsUnusable, "the Action")]
    public async Task AnErrorTask_IsNamedInTheLog_UnlessSecure(string kind, string code, string secure)
    {
        var world = new W();
        world.AddPeriod(4);
        await world.EvaluateAsync(kind == "a later version" ? W.Plan(W.Release2, W.TaskIntent(Member, 2, Due, Final)) : Earlier(), Evaluation, W.Release1);
        var plan = kind == "a later version" ? W.Plan(W.Release1, W.TaskIntent(Member, 1, NewDue, NewFinal)) : Later();
        var member = kind == "stamps of a claim" ? "m1" : Member;
        var task = world.TaskOf(member);
        List<Guid> ids = [task.Id];
        switch (kind)
        {
            case "two Tasks":
                var second = new Entity(task.LogicalName, Guid.NewGuid());
                foreach (var (column, value) in task.Attributes)
                    second[column] = value;
                second.Sealed();
                world.Rows[second.Id] = second;
                ids.Add(second.Id);
                break;
            case "a later version":
                break;
            case "no right":
                world.Edit(task.Id, EngineEventColumns.EngineRight, null!);
                task.Sealed();
                break;
            case "another type":
                plan = plan with { Intents = [((CreateTaskIntent)plan.Intents[0]) with { TypeCode = "PAT.RESP.NEW" }, plan.Intents[1]] };
                break;
            default:
                var (due, final) = kind == "stamps of a claim" ? (Due, Final) : (NewDue, NewFinal);
                var intent = W.TaskIntent(member, 2, due, final);
                plan = W.Plan(W.Release2, intent with { Trace = intent.Trace with { Rule = intent.Rule with { ContentHash = "not a hash" } } }, plan.Intents[member == "m1" ? 0 : 1]);
                break;
        }

        if (secure == "the Task")
            world.Rows[ids[^1]]["owningteam"] = new EntityReference("team", W.SecureTeam);
        else if (secure == "the Action")
            world.Rows[W.Action]["owningteam"] = new EntityReference("team", W.SecureTeam);

        var set = await world.ComputeAsync(ApplyRun, plan, W.Release2);

        set.Items.Should().NotContain(i => i.Key.MemberKey == member);
        set.ErrorCount.Should().Be(secure.Length == 0 ? 1 : 0);
        if (secure.Length == 0)
        {
            world.Log.Text.Split('\n').Should().ContainSingle(l => l.Contains(code, StringComparison.Ordinal))
                .Which.Should().ContainAll(ids.Select(i => i.ToString("D")));
            return;
        }

        set.SecureWaiting!.Items.Should().BeGreaterThan(0);
        world.Log.Text.Should().NotContain(code).And.NotContainAny(ids.Select(i => i.ToString("D")));
    }

    // ── One reading of "the executor looks for this Task" (slice 2g) ──

    private const string Marked = "period:4~4051ee00aaaa4000800000000000c105";

    public static TheoryData<string, bool> MemberKeys()
    {
        var data = new TheoryData<string, bool>();
        foreach (var key in new[]
                 {
                     "period:4/instruction", "period:4/due", "period:4/grace", "period:4/do-not-pay", // the four the executor looks for
                     "period:4", "period:4/other", "period:04/due", "period:0/due", "period:4/due/x", "Period:4/due", "m1", "response",
                     Marked + "/instruction", Marked + "/due", Marked + "/grace", Marked + "/do-not-pay", // task 405ah: the same four of a period with a mark
                     Marked, Marked + "/other", "period:4~4051EE00AAAA4000800000000000C105/due",
                 })
        {
            data.Add(key, true);
            data.Add(key, false);
        }

        return data;
    }

    [Theory(DisplayName = "405n must-fire: a recalculation leaves the claim-only row out exactly for the Tasks the executor looks for before a create, by member and event kind: compute, apply and a stored item all agree with what the executor does")]
    [MemberData(nameof(MemberKeys))]
    public async Task TheClaimIsLeftOut_ExactlyWhereTheExecutorLooks(string member, bool isTask)
    {
        CreateTaskIntent Of(int version, LocalDate date) => isTask
            ? W.TaskIntent(member, version, date)
            : W.TaskIntent(member, version, null) with { EventKind = PlanEventKind.SystemAction, BaseDate = date };

        // The executor's side: does it read the right's Tasks before it creates this one?
        var empty = new W { InForce = W.Release1 };
        empty.AddPeriod(4);
        var looked = false;
        empty.BeforeQuery = table => looked |= table == EngineEventColumns.Table;
        (await empty.RunAsync(W.Plan(W.Release1, Of(1, Due)), Later1)).Intents!.Single().State.Should().Be(nameof(IntentState.Applied));
        var guarded = member is "period:4/instruction" or "period:4/due" or "period:4/grace" or "period:4/do-not-pay"
            or Marked + "/instruction" or Marked + "/due" or Marked + "/grace" or Marked + "/do-not-pay";
        looked.Should().Be(isTask && guarded, "the executor's own side");

        // Compute, for dates that stand.
        var world = new W();
        world.AddPeriod(4);
        await world.EvaluateAsync(W.Plan(W.Release1, Of(1, Due)), Evaluation, W.Release1);
        var standing = await world.ComputeAsync(ApplyRun, W.Plan(W.Release2, Of(2, Due)), W.Release2);
        var row = world.EngineRows.Single();
        if (looked)
            (standing.ClaimOnlyCount, standing.UnchangedCount, standing.ErrorCount).Should().Be((0, 1, 0));
        else if (guarded)
            (standing.ClaimOnlyCount, standing.UnchangedCount, standing.ErrorCount).Should().Be((0, 0, 1), "no rule plans a system Action with such a key; if one did, it is shown, never left out silently");
        else
            (standing.ClaimOnlyCount, standing.UnchangedCount, standing.ErrorCount).Should().Be((1, 0, 0));

        // A stored item, which has no event kind: refused whenever the executor looks.
        var item = ChangeSetItem.ClaimOnly(row.Id, new ChangeSetMatchKey(W.Action, W.RuleKey, member), Of(2, Due).IntentId, "2", W.Hash2, null, null, W.Right);
        (item.Problem() is not null).Should().Be(guarded);

        // Apply, for a date that moves. The do-not-pay record is never moved, so no item of it reaches the apply. The switch is off, because this right has no
        // recorded inputs for a member no renewal rule plans.
        world.SwitchedOn = false;
        var moving = await world.ComputeAsync(ApplyRun, W.Plan(W.Release2, Of(2, NewDue)), W.Release2);
        moving.ChangedTaskCount.Should().Be(member is "period:4/do-not-pay" or Marked + "/do-not-pay" ? 0 : 1);
        var applied = await ApplyAsync(world, moving);
        applied.Items.Select(i => i.State).Should().Equal(moving.Items.Select(_ => RecalculationItemState.Written));
        applied.Claims.Should().HaveCount(looked || moving.ChangedTaskCount == 0 ? 0 : 1);
    }

    [Fact(DisplayName = "405n must-fire: a change set that holds a claim-only item for a renewal Task is refused whole by the apply, the rollback and its preview, and as a stored one, with the code and text that say to calculate it again; nothing of it is written, the other rule's dates neither")]
    public async Task ASetWithARenewalClaim_IsRefusedWhole()
    {
        var (world, set) = await ComputedAsync(switchedOn: true);
        var task = world.TaskOf(Member).Id;
        var claim = ChangeSetItem.ClaimOnly(task, new ChangeSetMatchKey(W.Action, W.RuleKey, Member), Later().Intents[0].IntentId, "2", W.Hash2, null, null, W.Right);
        var stale = set with { Items = [.. set.Items.Where(i => i.TaskId != task), claim] };
        var rows = world.EngineRows.Count;

        foreach (var refused in new[] { await ApplyAsync(world, stale), await RollbackAsync(world, stale), await PreviewAsync(world, stale) })
        {
            refused.RefusedCode.Should().Be("rules.recalc.calculate_again");
            refused.RefusedText.Should().Be("This recalculation cannot be used any more, so nothing was changed. Calculate it again.");
            (refused.Items.Count, refused.Claims.Count).Should().Be((0, 0));
        }

        world.Updates.Should().BeEmpty();
        world.EngineRows.Should().HaveCount(rows);
        Dates(world, "m1", Before);

        // As an earlier build stored it: the report reads as nothing at all, and without that line it reads.
        ChangeSetReport.Read(ChangeSetReport.Write(stale), ApplyRun).Should().BeNull();
        ChangeSetReport.Read(ChangeSetReport.Write(set), ApplyRun).Should().NotBeNull();
        new ChangeSetLoadResult(ChangeSetLoadOutcome.Invalid).RefusedCode.Should().Be("rules.recalc.calculate_again");
        new ChangeSetLoadResult(ChangeSetLoadOutcome.ReportPending).RefusedCode.Should().BeNull();
    }

    [Theory(DisplayName = "405n: apply and rollback of a renewal Task create no Task and no renewal row, and log no date")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NoTaskAndNoRenewalRowIsCreated(bool switchedOn)
    {
        var (world, set) = await ComputedAsync(switchedOn);
        var tasks = world.Members();
        var row = world.Renewals.Values.Single();

        await ApplyAsync(world, set);
        world.InForce = W.Release1;
        await RollbackAsync(world, set);

        world.Members().Should().Equal(tasks);
        world.Renewals.Values.Should().ContainSingle().Which.RowVersion.Should().Be(row.RowVersion);
        world.Log.Text.Should().NotContain("2026-").And.NotContain("2022-");
    }

    // ── Rollback ──

    [Theory(DisplayName = "405n: with the earlier release in force a rollback restores both dates of the renewal Task, one pass each; the facts are compared under the release the apply ran under")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rollback_RestoresTheDates(bool switchedOn)
    {
        var (world, set) = await AppliedAsync(switchedOn);

        var rolledBack = await RollbackAsync(world, set with { Items = set.Items.OrderBy(i => i.Key.MemberKey != Member).ToList() });

        Written(rolledBack, world);
        Dates(world, Member, Before);
        Dates(world, "m1", Before);
        string[] each = ["release in force", "version", "facts", "lease renewed", "period row", "write"];
        string[] guarded = switchedOn ? ["release in force", "period row", .. each[1..]] : each; // on, the guard reads the period's row before the facts too
        world.Steps.Where(s => each.Contains(s)).Should().Equal([.. guarded, .. guarded, "write", "write"]);

        // What a later run finds under the earlier release: nothing to change.
        var next = await world.ComputeAsync(OtherRun, Earlier(), W.Release1);
        next.Items.Should().BeEmpty();
    }

    [Theory(DisplayName = "405n must-fire: a fact changed since the apply: with the renewal switch on the renewal dates are left; off, they are restored and the answer is shown")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rollback_AfterAFactChanged(bool switchedOn)
    {
        var (world, set) = await AppliedAsync(switchedOn);
        world.Grant = new LocalDate(2022, 9, 1);

        var rolledBack = await RollbackAsync(world, set);

        if (switchedOn)
            Left(rolledBack, world, ExecutorCodes.RenewalSuperseded);
        else
            Written(rolledBack, world, note: ExecutorCodes.RenewalSuperseded);
        Dates(world, Member, switchedOn ? After : Before);
    }

    [Theory(DisplayName = "405n must-fire: the facts cannot be read at a rollback: with the renewal switch on the renewal dates wait and the rest is restored; off, nothing is refused or delayed")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rollback_WhenTheFactsCannotBeRead(bool switchedOn)
    {
        var (world, set) = await AppliedAsync(switchedOn);
        world.BeforeFacts = () => throw new TimeoutException("throttled");

        var rolledBack = await RollbackAsync(world, set);

        if (switchedOn)
            Left(rolledBack, world, ExecutorCodes.RenewalInputsUnavailable, RecalculationItemState.Unavailable);
        else
            Written(rolledBack, world, note: ExecutorCodes.RenewalInputsUnavailable);
        rolledBack.RetryCode.Should().Be(switchedOn ? ExecutorCodes.RenewalInputsUnavailable : null);
        Dates(world, Member, switchedOn ? After : Before);
    }

    [Theory(DisplayName = "405n must-fire: a person changed the applied date: it is left and shown, and no held change is raised for a renewal Task; the switch does not matter")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rollback_APersonsDate_IsLeft(bool switchedOn)
    {
        var (world, set) = await AppliedAsync(switchedOn);
        foreach (var member in new[] { Member, "m1" })
            world.PersonEdits(world.TaskOf(member).Id, DueDate, new DateOnly(2026, 6, 20));
        var rows = world.EngineRows.Count;

        var rolledBack = await RollbackAsync(world, set);

        Of(rolledBack, world, Member).Single(i => i.Column == DueDate).Should().BeEquivalentTo(
            new { State = RecalculationItemState.Refused, Code = EngineEventWriter.ChangedSinceCode, HeldChangeId = (Guid?)null });
        DatesOf(world, Member).Should().Equal(new DateOnly(2026, 6, 20), Before[1]);
        Of(rolledBack, world, "m1").Single(i => i.Column == DueDate).State.Should().Be(RecalculationItemState.Held, "a Task of another rule goes on as before");
        world.EngineRows.Should().HaveCount(rows + 1);
    }

    [Theory(DisplayName = "405n must-fire: another run wrote the renewal Task since the apply: it is left and shown; the switch does not matter")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rollback_AfterAnotherRun_IsLeft(bool switchedOn)
    {
        var (world, set) = await AppliedAsync(switchedOn);
        await AnotherRunMovesTheRenewalTaskAsync(world);

        var rolledBack = await RollbackAsync(world, set);

        Left(rolledBack, world, RecalculationCodes.RollbackSuperseded);
        DatesOf(world, Member).Should().Equal(new DateOnly(2026, 7, 1), After[1]);
    }

    private static async Task AnotherRunMovesTheRenewalTaskAsync(W world)
    {
        var next = W.Plan(W.Release1, W.TaskIntent(Member, 1, new LocalDate(2026, 7, 1), NewFinal));
        (await ApplyAsync(world, await world.ComputeAsync(OtherRun, next, W.Release1))).Items.Should().OnlyContain(i => i.State == RecalculationItemState.Written);
    }

    public static TheoryData<bool, string, string> EndedPeriods()
    {
        var data = new TheoryData<bool, string, string>();
        foreach (var switchedOn in new[] { true, false })
        {
            data.Add(switchedOn, "paid", ExecutorCodes.PeriodSettled);
            data.Add(switchedOn, "abandoned", ExecutorCodes.PeriodSettled);
            data.Add(switchedOn, "not paid", ExecutorCodes.PeriodSettled);
            data.Add(switchedOn, "standing", ExecutorCodes.PeriodStandingAbandoned);
            data.Add(switchedOn, "unknown", ExecutorCodes.PeriodOutcomeUnknown);
            data.Add(switchedOn, "cancelled", ExecutorCodes.PeriodOutcomeUnknown);
            data.Add(switchedOn, "untrusted", ExecutorCodes.PeriodRowUntrusted);
        }

        return data;
    }

    private static void End(W world, string how)
    {
        var row = world.Renewals.Values.Single();
        switch (how)
        {
            case "paid": row[IpRenewalDecisionRules.OutcomeColumn] = new OptionSetValue((int)IpFactCodes.OutcomePaid); break;
            case "abandoned": row[IpRenewalDecisionRules.OutcomeColumn] = new OptionSetValue((int)IpFactCodes.OutcomeAbandoned); break;
            case "cancelled": row[IpRenewalDecisionRules.OutcomeColumn] = new OptionSetValue((int)IpRenewalDecisionRules.OutcomeCancelled); break;
            case "not paid": row[IpRenewalDecisionRules.OutcomeColumn] = new OptionSetValue((int)IpFactCodes.OutcomeNotPaid); break;
            case "standing":
                row[IpRenewalDecisionRules.OutcomeColumn] = new OptionSetValue((int)IpFactCodes.OutcomeAbandoned);
                row[IpRenewalDecisionRules.DecisionColumn] = new OptionSetValue((int)IpRenewalDecisionRules.DecisionAbandon);
                row[IpRenewalDecisionRules.DecisionActorColumn] = new OptionSetValue((int)IpRenewalDecisionRules.ActorStanding);
                break;
            case "unknown": row[IpRenewalDecisionRules.OutcomeColumn] = new OptionSetValue(659499999); break;
            default: row[IpRenewalPeriodWriter.CreatedByColumn] = new EntityReference("systemuser", W.Person); break;
        }
    }

    [Theory(DisplayName = "405n must-fire: a period with an outcome is never restored, nor one whose row is not the engine's or cannot be understood, in both positions of the switch")]
    [MemberData(nameof(EndedPeriods))]
    public async Task Rollback_OfAnEndedPeriod_IsLeft(bool switchedOn, string how, string code)
    {
        var (world, set) = await AppliedAsync(switchedOn);
        End(world, how);

        var rolledBack = await RollbackAsync(world, set);

        Left(rolledBack, world, code);
        Dates(world, Member, After);
    }

    [Theory(DisplayName = "405n must-fire: an outcome that arrives after the facts were read is seen before the write, under the lease")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rollback_AnOutcomeThatArrivesLate_IsSeen(bool switchedOn)
    {
        var (world, set) = await AppliedAsync(switchedOn);
        world.AfterFacts = () => End(world, "paid");

        var rolledBack = await RollbackAsync(world, set);

        Left(rolledBack, world, ExecutorCodes.PeriodSettled);
        Dates(world, Member, After);
    }

    [Theory(DisplayName = "405n must-fire: the period's row cannot be read at a rollback: whether it has an outcome is not known, so its dates wait, in both positions of the switch")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rollback_WhenThePeriodsRowCannotBeRead(bool switchedOn)
    {
        var (world, set) = await AppliedAsync(switchedOn);
        world.BeforeQuery = table =>
        {
            if (table == IpRenewalPeriodWriter.Table && world.Steps.LastOrDefault() == "lease renewed")
                throw new TimeoutException("throttled");
        };

        var rolledBack = await RollbackAsync(world, set);

        Left(rolledBack, world, ExecutorCodes.RenewalInputsUnavailable, RecalculationItemState.Unavailable);
        Dates(world, Member, After);
    }

    [Theory(DisplayName = "405n must-fire: a release other than the one the earlier dates came from is in force: no renewal date is restored, each is shown with the code, and Tasks of other rules are restored; the switch does not matter")]
    [InlineData(true, W.Release2)]
    [InlineData(false, W.Release2)]
    [InlineData(true, null)]
    [InlineData(false, null)]
    public async Task Rollback_WhileAnotherReleaseIsInForce(bool switchedOn, string? inForce)
    {
        var (world, set) = await AppliedAsync(switchedOn);
        world.InForce = inForce;

        var rolledBack = await RollbackAsync(world, set);

        Left(rolledBack, world, RecalculationCodes.RollbackReleaseInForce);
        Dates(world, Member, After);
        Dates(world, "m1", Before);
        world.Steps.Should().NotContain("facts");

        world.InForce = W.Release1;
        Written(await RollbackAsync(world, set), world);
        Dates(world, Member, Before);
    }

    [Theory(DisplayName = "405n must-fire: which release is in force cannot be read: the renewal dates wait and the rest is restored, in both positions of the switch")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rollback_WhenTheReleaseInForceCannotBeRead(bool switchedOn)
    {
        var (world, set) = await AppliedAsync(switchedOn);
        world.BeforeQuery = table =>
        {
            if (table == "sprk_ruleset")
                throw new TimeoutException("throttled");
        };

        var rolledBack = await RollbackAsync(world, set);

        Left(rolledBack, world, RecalculationJobHandler.ReleaseUnavailableCode, RecalculationItemState.Unavailable);
        Dates(world, Member, After);
    }

    [Theory(DisplayName = "405n must-fire: a change set made for a corrected date, or one that does not say why it was made, restores no renewal date and tells the person to correct the date again; Tasks of other rules are restored; the switch does not matter")]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task Rollback_OfACorrectedDate(bool switchedOn, bool says)
    {
        var (world, set) = await AppliedAsync(switchedOn, ChangeSetOrigin.CorrectedDate);

        var rolledBack = await RollbackAsync(world, says ? set : set with { Origin = null });

        Left(rolledBack, world, RecalculationCodes.RollbackCorrectedDate);
        Of(rolledBack, world, Member).Should().OnlyContain(i => i.Text == "This renewal date follows a corrected date. To change it back, correct that date again.");
        Of(rolledBack, world, "m1").Should().OnlyContain(i => i.Text == null);
        Dates(world, Member, After);
    }

    [Theory(DisplayName = "405n must-fire: the renewal Task changes between the guard's read and a rollback's write: nothing is written with that proof, and the next try passes the guard again")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rollback_ATaskThatChangesInBetween_GoesBackThroughTheGuard(bool switchedOn)
    {
        var (world, set) = await AppliedAsync(switchedOn);
        var task = world.TaskOf(Member).Id;
        world.AfterFacts = () =>
        {
            world.AfterFacts = null;
            world.Edit(task, "sprk_eventname", "renamed");
        };

        var rolledBack = await RollbackAsync(world, set);

        Written(rolledBack, world);
        world.Steps.Count(s => s == "facts").Should().Be(3);
        Dates(world, Member, Before);
    }

    // ── Preview ──

    public static TheoryData<string, bool, string?> Previews()
    {
        var data = new TheoryData<string, bool, string?>();
        foreach (var switchedOn in new[] { true, false })
        {
            data.Add("nothing changed", switchedOn, null);
            data.Add("fact changed", switchedOn, switchedOn ? ExecutorCodes.RenewalSuperseded : null);
            data.Add("facts unreadable", switchedOn, switchedOn ? ExecutorCodes.RenewalInputsUnavailable : null);
            data.Add("person", switchedOn, EngineEventWriter.ChangedSinceCode);
            data.Add("another run", switchedOn, RecalculationCodes.RollbackSuperseded);
            data.Add("paid", switchedOn, ExecutorCodes.PeriodSettled);
            data.Add("unknown outcome", switchedOn, ExecutorCodes.PeriodOutcomeUnknown);
            data.Add("cancelled", switchedOn, ExecutorCodes.PeriodOutcomeUnknown);
            data.Add("earlier period cancelled", switchedOn, ExecutorCodes.NeighbourOutcomeUnknown);
            data.Add("later release in force", switchedOn, RecalculationCodes.RollbackReleaseInForce);
            data.Add("corrected date", switchedOn, RecalculationCodes.RollbackCorrectedDate);
            data.Add("empty before", switchedOn, RecalculationCodes.RollbackEmptyBefore);
            data.Add("closed", switchedOn, EngineEventWriter.NotOpenWorkCode);
        }

        return data;
    }

    [Theory(DisplayName = "405n: the preview lists every item with the answer the rollback then gives, reason and note included, for each reason; it writes nothing, takes no lease and raises no held change")]
    [MemberData(nameof(Previews))]
    public async Task ThePreview_SaysWhatTheRollbackDoes(string reason, bool switchedOn, string? code)
    {
        var (world, set) = await AppliedAsync(switchedOn, reason == "corrected date" ? ChangeSetOrigin.CorrectedDate : ChangeSetOrigin.Release);
        var task = world.TaskOf(Member).Id;
        switch (reason)
        {
            case "fact changed": world.Grant = new LocalDate(2022, 9, 1); break;
            case "facts unreadable": world.BeforeFacts = () => throw new TimeoutException("throttled"); break;
            case "person":
                foreach (var member in new[] { Member, "m1" })
                    world.PersonEdits(world.TaskOf(member).Id, DueDate, new DateOnly(2026, 6, 20));
                break;
            case "another run": await AnotherRunMovesTheRenewalTaskAsync(world); break;
            case "paid": End(world, "paid"); break;
            case "unknown outcome": End(world, "unknown"); break;
            case "cancelled": End(world, "cancelled"); break;
            case "earlier period cancelled": world.AddPeriod(3, (int)IpRenewalDecisionRules.OutcomeCancelled); break;
            case "later release in force": world.InForce = W.Release2; break;
            case "empty before": set = set with { Items = set.Items.Select(i => i.TaskId == task ? WithoutBefore(i) : i).ToList() }; break;
            case "closed": world.Edit(task, EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Closed)); break;
        }

        var (updates, rows, lease) = (world.Updates.Count, world.EngineRows.Count, world.Lease.Calls.Count);

        var preview = await PreviewAsync(world, set);

        (world.Updates.Count, world.EngineRows.Count, world.Lease.Calls.Count).Should().Be((updates, rows, lease), "a preview writes nothing");
        preview.Items.Should().HaveCount(4).And.NotContain(i => i.State == RecalculationItemState.Written);
        Of(preview, world, Member).Should().Contain(i => i.Code == code);

        var rolledBack = await RollbackAsync(world, set);
        preview.Items.Select(i => (i.TaskId, i.Column, i.State == RecalculationItemState.WouldBeWritten ? RecalculationItemState.Written : i.State, i.Code, i.Note, i.Text))
            .Should().Equal(rolledBack.Items.Select(i => (i.TaskId, i.Column, i.State, i.Code, i.Note, i.Text)));
    }

    private static ChangeSetItem WithoutBefore(ChangeSetItem i) =>
        ChangeSetItem.Changed(i.TaskId!.Value, i.Column!, null, i.After!.Value, i.Key, i.NewIntentId!, i.NewRuleVersion!, i.NewContentHash!, i.BeforeStamp!,
            actionRightId: i.ActionRightId);

    [Fact(DisplayName = "405n: a row that is gone is shown by the preview as by the rollback")]
    public async Task ThePreview_ShowsARowThatIsGone()
    {
        var (world, set) = await AppliedAsync(switchedOn: true);
        var task = world.TaskOf(Member).Id;
        world.Rows.Remove(task);

        var preview = await PreviewAsync(world, set);

        preview.Items.Where(i => i.TaskId == task).Should().HaveCount(2).And.OnlyContain(i => i.State != RecalculationItemState.WouldBeWritten && i.Code != null);
        (await RollbackAsync(world, set)).Items.Where(i => i.TaskId == task).Should().Equal(preview.Items.Where(i => i.TaskId == task));
    }

    [Fact(DisplayName = "405n must-fire: an item whose answer changed since the preview is left by the rollback and shown")]
    public async Task TheRollback_DecidesAgain_AfterThePreview()
    {
        var (world, set) = await AppliedAsync(switchedOn: true);
        (await PreviewAsync(world, set)).Items.Should().OnlyContain(i => i.State == RecalculationItemState.WouldBeWritten);
        world.Grant = new LocalDate(2022, 9, 1);

        Left(await RollbackAsync(world, set), world, ExecutorCodes.RenewalSuperseded);
        Dates(world, Member, After);
    }

    [Theory(DisplayName = "405n must-fire: whether a held change of the apply is still open is what its status says, never whether its row is active")]
    [InlineData(EventStatusCode.Open, EventStatusCode.StateActive, true)]
    [InlineData(EventStatusCode.Completed, EventStatusCode.StateActive, false)]
    [InlineData(EventStatusCode.Cancelled, EventStatusCode.StateInactive, false)]
    public async Task Rollback_ListsAHeldChange_ByItsStatus(int status, int state, bool listed)
    {
        var (world, set) = await ComputedAsync(switchedOn: true);
        world.PersonEdits(world.TaskOf(Member).Id, DueDate, new DateOnly(2026, 6, 20));
        var held = (await ApplyAsync(world, set)).Items.Single(i => i.State == RecalculationItemState.Held).HeldChangeId!.Value;
        world.InForce = W.Release1;
        world.Edit(held, EventStateColumns.StatusCode, new OptionSetValue(status));
        world.Edit(held, EventStateColumns.StateCode, new OptionSetValue(state));

        (await RollbackAsync(world, set)).OpenHeldChangeIds.Should().Equal(listed ? [held] : Array.Empty<Guid>());
    }
}
