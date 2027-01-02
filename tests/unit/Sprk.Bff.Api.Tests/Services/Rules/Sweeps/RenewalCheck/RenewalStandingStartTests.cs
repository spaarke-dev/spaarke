using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckStarterTests;
using static Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalStandingReadTests;
using static Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalStartFindingTests;
using Column = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckColumns;
using Kind = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalStartKind;
using Rights = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckReaderWorld;
using Start = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalStartCodes;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// spaarke-rules-engine-r1 task 405o: what the daily check does when a period's row, or the last plan that was applied to it, holds another decision than today's instruction makes, and when a
/// period stands abandoned under an instruction without its record. Days of the real job; what a check pass leaves is put in place.
/// </summary>
public sealed partial class RenewalStandingStartTests
{
    private const long Pay = IpRenewalDecisionRules.DecisionPay, Abandon = IpRenewalDecisionRules.DecisionAbandon;
    private const long User = IpRenewalDecisionRules.ActorUser, Standing = IpRenewalDecisionRules.ActorStanding;
    private const long ToPay = IpRenewalDecisionRules.PipelineInstructedToPay, Awaiting = IpRenewalDecisionRules.PipelinePaidAwaitingReceipt;
    private const long Unknown = 100000099;
    private const string Ask = "ASK", PayAuto = "PAY_AUTO", DoNotRenew = "DO_NOT_RENEW";

    // ── Another decision than today's ──

    [Theory(DisplayName = "405o: the instruction alone changed: one check pass for the period; after it nothing is found, and nothing is started on the days after")]
    [InlineData("none", PayAuto)]
    [InlineData("none", DoNotRenew)]
    [InlineData("pay", Ask)]
    [InlineData("pay", DoNotRenew)]
    [InlineData("pay", "from a later period")]
    [InlineData("pay", "of another level")]
    [InlineData("pay", "removed")]
    [InlineData("abandon", Ask)]
    [InlineData("abandon", PayAuto)]
    [InlineData("abandon", "from a later period")]
    [InlineData("abandon", "removed")]
    public async Task TheInstructionAloneChanged(string holds, string today)
    {
        var period = await Period.CreateAsync(holds, today);

        await DayAsync(period.World, 0);

        period.Started().Should().Equal(period.Pass(1));
        (await FoundAsync(period.World)).Should().BeEmpty();
        period.Left();

        for (var day = 1; day < 3; day++)
        {
            await DayAsync(period.World, day);
            (await FoundAsync(period.World)).Should().BeEmpty($"it is day {day} " + period.Said());
        }

        period.World.Submitted.Should().ContainSingle();
        (await KeptAsync(period.World)).Kind.Should().Be(null);
    }

    [Theory(DisplayName = "405o: a decision that is today's starts nothing, on no day")]
    [InlineData("none", Ask)]
    [InlineData("none", "removed")]
    [InlineData("none", "an unknown code")]
    [InlineData("pay", PayAuto)]
    [InlineData("abandon", DoNotRenew)]
    public async Task ADecisionThatAgrees(string holds, string today)
    {
        var period = await Period.CreateAsync(holds, today);

        await NothingAsync(period);
    }

    [Theory(DisplayName = "405o: what decides nothing of a period is no other decision: Pay automatically before its service start, and a right that is only monitored")]
    [InlineData("before the service start")]
    [InlineData("monitor only")]
    public async Task WhatDecidesNothing(string what)
    {
        var period = await Period.CreateAsync("none", what);

        await NothingAsync(period);
    }

    [Theory(DisplayName = "405o: another release or planner alone starts nothing for a period whose decision is today's")]
    [InlineData("none", Ask, "NONE")]
    [InlineData("pay", PayAuto, PayAuto)]
    [InlineData("abandon", DoNotRenew, DoNotRenew)]
    public async Task AnotherPlannerAlone(string holds, string today, string planned)
    {
        var period = await Period.CreateAsync(holds, today, ranWith: "another planner", planned);
        await NothingAsync(period);
        foreach (var slot in period.World.Table.Rows.Where(r => r.Contains(RenewalCheckColumns.FingerprintPlanner)))
            slot[RenewalCheckColumns.FingerprintPlanner] = RenewalInputsFingerprint.PlannerNumber - 1;

        await NothingAsync(period, from: 2);
    }

    [Theory(DisplayName = "405o: the inputs change and the row agrees with today's instruction: one check pass when the last plan that was applied says another decision, and none when it says the same or nothing")]
    [InlineData(DoNotRenew, true)]
    [InlineData("NONE", false)]
    [InlineData(null, false)]
    public async Task TheLastPlanAppliedDiffers(string? planned, bool isStarted)
    {
        var period = await Period.CreateAsync("none", Ask, planned: planned);
        if (!isStarted)
        {
            await NothingAsync(period);
            var before = period.Pass(1);
            await period.InstructAsync("an unknown code");
            period.Pass(1).Should().NotBe(before, "the test's premise");
            await NothingAsync(period, from: 2);
            return;
        }

        await DayAsync(period.World, 0);
        period.Started().Should().Equal(period.Pass(1));
        period.Left();
        await DayAsync(period.World, 1);

        period.World.Submitted.Should().ContainSingle();
        (await FoundAsync(period.World)).Should().BeEmpty();
    }

    [Theory(DisplayName = "405o: the row agrees and the last plan that was applied says another decision: a start that left no run is made again under its key on the next day, with the same inputs")]
    [InlineData("an unknown code")]
    [InlineData("from a later period")]
    [InlineData("before the service start")]
    public async Task TheLastPlanAppliedDiffers_AndTheStartLeftNoRun(string today)
    {
        var period = await Period.CreateAsync("none", today, planned: DoNotRenew);

        await DayAsync(period.World, 0);
        await DayAsync(period.World, 1);

        period.Started().Should().Equal(period.Pass(1), period.Pass(1));
    }

    [Theory(DisplayName = "405o: a check pass that leaves the decision as it is: one finding, with the pass's own code when it left the period for a person, and no start on the same inputs")]
    [InlineData(null)]
    [InlineData(ExecutorCodes.PeriodAbandonmentKept)]
    public async Task ThePassChangesNothing(string? review)
    {
        var period = await Period.CreateAsync("pay", Ask);
        await DayAsync(period.World, 0);
        period.Left(changes: false, review);

        for (var day = 1; day < 4; day++)
        {
            await DayAsync(period.World, day);
            (await FoundAsync(period.World)).Should().Equal((1, review ?? Start.RunCompleted));
        }

        period.World.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "405o: a finding that a pass left has the due date of its period and stays; the instruction is then another one of the same right: one check pass with a key of its own takes the decision back, and the finding goes")]
    public async Task AFindingUntilTheInstructionChanges()
    {
        var period = await Period.CreateAsync("pay", Ask);
        await DayAsync(period.World, 0);
        period.Left(changes: false);
        var first = period.Started().Should().ContainSingle().Subject;
        for (var day = 1; day < 3; day++)
        {
            await DayAsync(period.World, day);
            (await period.World.World.RowsAsync()).Findings(RenewalCheckServiceWorld.Key(null)).Should().ContainSingle()
                .Which.Should().Match<RenewalFindingRow>(f => f.Code == RenewalOwnCodes.StartNeedsPerson && f.Period == 1 && f.DueDate == RenewalCheckServiceWorld.DueDate);
        }

        await period.InstructAsync("of another level");
        await DayAsync(period.World, 3);

        period.Started().Should().Equal(first, period.Pass(1));
        period.Pass(1).Should().NotBe(first);
        period.Left(day: 3);
        for (var day = 4; day < 6; day++)
        {
            await DayAsync(period.World, day);
            (await FoundAsync(period.World)).Should().BeEmpty();
        }

        period.World.Submitted.Should().HaveCount(2);
    }

    [Fact(DisplayName = "405o: what a pass left for a person is no finding any more once the period has today's decision")]
    public async Task APassWithAReview_ThatSettledIt()
    {
        var period = await Period.CreateAsync("pay", Ask);
        await DayAsync(period.World, 0);
        period.Left(changes: true, ExecutorCodes.PeriodAbandonmentKept);

        await DayAsync(period.World, 1);

        (await FoundAsync(period.World)).Should().BeEmpty();
        period.World.Submitted.Should().ContainSingle();
    }

    // ── What is for a person ──

    [Theory(DisplayName = "405o: a decision that IP keeps and that is not today's is one finding on every day and never a start; once a person decides it is none")]
    [InlineData("pay", Ask)]
    [InlineData("pay", DoNotRenew)]
    [InlineData("abandon", Ask)]
    [InlineData("abandon", PayAuto)]
    public async Task AKeptDecision(string holds, string today)
    {
        var period = await Period.CreateAsync(holds, today);
        period.Keep();

        for (var day = 0; day < 2; day++)
        {
            await DayAsync(period.World, day);
            (await FoundAsync(period.World)).Should().Equal((1, Start.StandingKept));
        }

        period.Row[IpRenewalDecisionRules.DecisionActorColumn] = new OptionSetValue((int)User);
        await DayAsync(period.World, 2);

        (await FoundAsync(period.World)).Should().BeEmpty();
        period.World.Submitted.Should().BeEmpty();
    }

    [Theory(DisplayName = "405o: an abandonment that nobody can change any more, because a later period stands or a reinstatement left it behind, starts nothing and is no finding: it is counted with its right. As long as what came after can't be told, it is one")]
    [InlineData("later, paid", true)]
    [InlineData("later, not payable", true)]
    [InlineData("later, open", false)]
    [InlineData("later, beside an unknown outcome", false)]
    [InlineData("later, not placed", false)]
    [InlineData("later, not trusted", false)]
    [InlineData("later, unknown outcome", false)]
    [InlineData("later, abandoned", true)]
    [InlineData("later, cancelled", false)]
    [InlineData("later, lapsed", false)]
    [InlineData("later, not paid", false)]
    [InlineData("later, paid, the right is closed", false)]
    [InlineData("later, not payable, the right is closed", false)]
    [InlineData("later, abandoned, the right is closed", true)]
    [InlineData("left behind", true)]
    [InlineData("left behind, not trusted", false)]
    public async Task AnAbandonmentNobodyCanChange(string what, bool isLeftOut)
    {
        foreach (var today in new[] { DoNotRenew, Ask })
        {
            var period = await Period.CreateAsync("abandon", today, ranWith: "today's");
            period.CloseTheTasks();
            period.Keep();
            await DayAsync(period.World, 0);
            (await period.World.World.FindingsAsync()).Should().Contain((RenewalOwnCodes.AbandonedWithoutRecord, 1), "the last day to pay has passed");
            period.Follow(what);

            await DayAsync(period.World, 1);

            (await period.World.World.FindingsAsync()).Any(f => f.Period == 1).Should().Be(!isLeftOut, today);
            period.Started().Should().BeEmpty();
            var said = $"{Rights.RightA:D} ({(what.StartsWith("left", StringComparison.Ordinal) ? "left_behind" : "later_period")}, period 1)";
            period.World.Log.Of(RenewalCheckEvents.LeftOut).Count(l => l.Contains(said) && l.Contains(RenewalCheckSweep.PassIdOf(RenewalCheckServiceWorld.Day1.AddDays(1)))).Should().Be(isLeftOut ? 1 : 0, today);
        }
    }

    [Fact(DisplayName = "405o: beside an abandonment without its record that nobody can settle, another period of the right is compared, started and settled as ever, and the right counts as checked")]
    public async Task AnotherPeriodBesideAnAbandonmentNobodyCanSettle()
    {
        var period = await Period.CreateAsync("abandon", DoNotRenew, ranWith: "today's");
        var stored = period.World.Stored;
        await period.InstructAsync(Ask);
        period.CloseTheTasks();
        period.Keep();
        period.Follow("later, not placed");
        stored.AddClaim(2);
        var action = stored.AddCompletion(2).Id;
        async Task<IReadOnlyList<(string, int?)>> DayOfAsync(int day)
        {
            await DayAsync(period.World, day);
            (await period.World.World.RowsAsync()).Slot(RenewalCheckServiceWorld.Key(null))?.State.Should().NotBe(RenewalOwnCodes.CouldNotCheck);
            (await ListedAsync(period)).Should().BeTrue($"nothing settled it until day {day}");
            return [.. (await OthersAsync(period)).Where(f => f.Item2 == 3)];
        }

        // Period 3 is not there: it is started, and a person is told from the first repeat on.
        (await DayOfAsync(0)).Should().BeEmpty();
        period.Started().Should().HaveCount(1);
        (await DayOfAsync(1)).Should().Equal((RenewalOwnCodes.StartNeedsPerson, 3));
        period.Started().Should().HaveCount(2);

        // It is made: what was found of it is gone. Its Task is deleted: that is found.
        var due = await period.MakeAsync(3, action);
        (await DayOfAsync(2)).Should().BeEmpty();
        stored.Events.Remove(due);
        (await DayOfAsync(3)).Should().Equal((RenewalCheckCodes.Deleted, 3));
        period.Started().Should().HaveCount(2);
    }

    [Theory(DisplayName = "405o: an abandonment without its record over six weeks: one finding at a time and one row of it, and one line of one Task, also when a person completes the Task or cancels it; once the starts are used, that is the finding")]
    [InlineData(true, 0)]
    [InlineData(false, 3)]
    public async Task AnAbandonmentWithoutItsRecord_OverWeeks(bool isKept, int starts)
    {
        var period = await Period.CreateAsync("abandon", DoNotRenew, ranWith: "today's");
        var world = period.World;
        period.CloseTheTasks();
        if (isKept)
            period.Keep();
        var ids = new HashSet<Guid>();
        for (var day = 0; day < 42; day++)
        {
            if (day == 5)
                world.Finding.Close(EventStatusCode.Completed);
            if (day == 9)
                world.Finding.Close(EventStatusCode.Cancelled);

            await DayAsync(world, day);

            var code = isKept || day < starts ? RenewalOwnCodes.AbandonedWithoutRecord : RenewalOwnCodes.StartNeedsPerson;
            (await world.World.FindingsAsync()).Should().Equal([(code, 1)], $"it is day {day}");
            (await FoundAsync(world)).Should().Equal(code == RenewalOwnCodes.StartNeedsPerson ? [(1, Start.AttemptsUsed)] : []);
            ids.Add(world.Table.Rows.Single(r => r.GetAttributeValue<string>(Column.FindingCode) == code && r.GetAttributeValue<string>(Column.RightId) == Rights.RightA.ToString("D")).Id);
            period.Started().Should().HaveCount(Math.Min(day + 1, starts));
            if (day == 0)
                continue; // a person is told from the second pass on

            // The cancel of day 9 is respected for two weeks.
            var isQuiet = day is >= 9 and < 23;
            (await world.Finding.LinesAsync()).Should().ContainSingle().Which.Item3.HasValue.Should().Be(isQuiet);
            world.Finding.Status.Should().Be(isQuiet ? EventStatusCode.Cancelled : EventStatusCode.Open);
            world.Finding.Task(generation: 2).Should().BeNull();
        }

        ids.Should().HaveCount(isKept ? 1 : 2, "each of them keeps its row");
    }

    [Theory(DisplayName = "405o: a payment under way that is not today's decision starts nothing; once a later period has ended or a reinstatement left the period behind it is no finding and is counted with its right. As long as what came after can't be told, it is one")]
    [InlineData("later, paid", "later_period")]
    [InlineData("later, paid, and another due date", "later_period")]
    [InlineData("left behind", "left_behind")]
    [InlineData("later, open", null)]
    [InlineData("later, not trusted", null)]
    [InlineData("later, cancelled", null)]
    [InlineData("later, lapsed", null)]
    [InlineData("later, not paid", null)]
    public async Task APaymentNobodyCanChange(string what, string? leftOutAs)
    {
        foreach (var today in new[] { DoNotRenew, Ask })
        {
            var period = await Period.CreateAsync("pay", today);
            period.Keep();
            await DayAsync(period.World, 0);
            (await FoundAsync(period.World)).Should().Equal((1, Start.StandingKept));
            period.Follow(what);

            await DayAsync(period.World, 1);

            // After a period that was not paid the plan asks about none, so today's decision for this one isn't known.
            (await FoundAsync(period.World)).Should().Equal(leftOutAs is null ? [(1, what == "later, not paid" ? Start.StandingNotTold : Start.StandingKept)] : []);
            period.Started().Should().BeEmpty();
            period.World.Log.Of(RenewalCheckEvents.LeftOut).Count(l => l.Contains($"{Rights.RightA:D} ({leftOutAs ?? "later_period"}, period 1)")).Should().Be(leftOutAs is null ? 0 : 1, today);
        }
    }

    [Fact(DisplayName = "405o: before a period that was not paid, a period without a decision is no finding, nor is a payment under way once the right is closed")]
    public async Task NothingIsUnderWay_BeforeAPeriodThatWasNotPaid()
    {
        foreach (var what in new[] { "later, not paid", "later, not paid, the right is closed" })
        {
            var period = await Period.CreateAsync(what == "later, not paid" ? "none" : "pay", Ask);
            if (what != "later, not paid")
                period.Keep();
            period.Follow(what);

            await DayAsync(period.World, 0);

            (await FoundAsync(period.World)).Should().BeEmpty(what);
        }
    }

    [Theory(DisplayName = "405o: an abandonment without its record whose last day to pay has passed, or that has lapsed, is one finding on every day, whatever the instruction is today, and never a start")]
    [InlineData("passed", DoNotRenew)]
    [InlineData("passed", Ask)]
    [InlineData("passed", PayAuto)]
    [InlineData("lapsed", DoNotRenew)]
    [InlineData("lapsed", Ask)]
    public async Task AnAbandonmentThatIsOver(string what, string today)
    {
        var period = await Period.CreateAsync("abandon", today, ranWith: "today's");
        period.CloseTheTasks();
        if (what == "passed")
            period.Keep();
        else
            period.Hold(IpFactCodes.OutcomeAbandoned, Abandon, Standing, IpRenewalDecisionRules.PipelineLapsed);

        for (var day = 0; day < 3; day++)
        {
            await DayAsync(period.World, day);
            (await period.World.World.FindingsAsync()).Should().Equal((RenewalOwnCodes.AbandonedWithoutRecord, 1));
        }

        period.World.Submitted.Should().BeEmpty();
        period.World.Log.Of(RenewalCheckEvents.LeftOut).Should().BeEmpty();
    }

    [Theory(DisplayName = "405o: the finding Task about a kept decision is assigned to the right's paralegal only when that person can read the right")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhoIsToldOfAKeptDecision(bool mayRead)
    {
        var period = await Period.CreateAsync("pay", Ask);
        period.Keep();
        if (!mayRead)
            period.World.Finding.People.AccessOf[MissWorld.UserP] = NotificationRecipientDecision.Refused;

        for (var day = 0; day < 2; day++)
            await DayAsync(period.World, day);

        (await FoundAsync(period.World)).Should().Equal((1, Start.StandingKept));
        period.World.Finding.Task().Should().NotBeNull();
        period.World.Finding.AssignedTo.Should().Be(mayRead ? MissWorld.ParalegalContact : null);
    }

    [Fact(DisplayName = "405o: the rows of a right's design items, whatever decision they hold, start nothing, are no finding and are not in the log")]
    public async Task RowsOfDesignItems()
    {
        var period = await Period.CreateAsync("pay", PayAuto);
        foreach (var (number, holding) in new[]
                 {
                     (1, Holding(IpFactCodes.OutcomeAbandoned, Abandon, Standing, null, isDated: true)), (2, Holding(null, Pay, Unknown, ToPay, isDated: true)), (3, Holding(null, Pay, Standing, Awaiting, isDated: true)),
                 })
            period.World.Stored.AddRow(number, designItem: Guid.NewGuid(), change: holding);

        await NothingAsync(period);

        (await period.World.World.FindingsAsync()).Should().BeEmpty();
        period.World.Log.Of(RenewalCheckEvents.LeftOut).Should().BeEmpty();
    }

    [Theory(DisplayName = "405o: in the mode Raise with the switch of the renewals off nothing is started, shown or raised as an alert: a changed instruction, a kept decision and an abandonment without its record")]
    [InlineData("pay", Ask, false)]
    [InlineData("pay", Ask, true)]
    [InlineData("abandon", DoNotRenew, false)]
    public async Task TheSwitchIsOff(string holds, string today, bool isKept)
    {
        var period = await Period.CreateAsync(holds, today);
        period.World.Finding.Renewals.Enabled = false;
        if (holds == "abandon")
            period.CloseTheTasks();
        if (isKept)
            period.Keep();

        for (var day = 0; day < 4; day++)
            await DayAsync(period.World, day);

        period.World.Submitted.Should().BeEmpty();
        period.World.Finding.Task().Should().BeNull();
        period.World.Alerts.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "405o: a kept decision is not compared while the right's family, which an instruction may come from, is not known")]
    public async Task AKeptDecision_AndNoFamily()
    {
        var period = await Period.CreateAsync("pay", Ask);
        period.Keep();
        period.World.Stored.WithoutFamily.Add(Rights.RightA);

        await NothingAsync(period);
    }

    [Theory(DisplayName = "405o: a kept decision that is today's is nothing")]
    [InlineData("pay", PayAuto)]
    [InlineData("abandon", DoNotRenew)]
    public async Task AKeptDecisionThatAgrees(string holds, string today)
    {
        var period = await Period.CreateAsync(holds, today);
        period.Keep();

        await NothingAsync(period);
    }

    [Theory(DisplayName = "405o: a decision of which it can't be told whose it is, or what it is, is one finding and never a start: without an actor, with an actor, a decision or a pipeline step that is not known, open or abandoned, and an instruction's Pay of an abandoned period")]
    [InlineData(null, Pay, null)]
    [InlineData(null, Pay, Unknown)]
    [InlineData(null, Unknown, Standing)]
    [InlineData(IpFactCodes.OutcomeAbandoned, Abandon, Unknown)]
    [InlineData(IpFactCodes.OutcomeAbandoned, Unknown, Standing)]
    [InlineData(null, Pay, Standing, Unknown)]
    [InlineData(IpFactCodes.OutcomeAbandoned, Abandon, Standing, Unknown)]
    [InlineData(IpFactCodes.OutcomeAbandoned, Pay, Standing)]
    [InlineData(null, Pay, User, Unknown)]
    [InlineData(IpFactCodes.OutcomeOnHold, IpRenewalDecisionRules.DecisionHold, User, Unknown)]
    [InlineData(IpFactCodes.OutcomeAbandoned, Abandon, User, Unknown)]
    public async Task ADecisionThatIsNotTold(long? outcome, long? decision, long? actor, long pipeline = ToPay)
    {
        var period = await Period.CreateAsync("none", DoNotRenew);
        period.Hold(outcome, decision, actor, pipeline);

        for (var day = 0; day < 2; day++)
        {
            await DayAsync(period.World, day);
            (await FoundAsync(period.World)).Should().Equal((1, Start.StandingNotTold));
        }

        period.World.Submitted.Should().BeEmpty();
    }

    [Theory(DisplayName = "405o: a row without a decision whose pipeline has a step that comes after one, or whose actor is not known, is one finding and never a start, whatever the instruction is")]
    [InlineData(null, Awaiting)]
    [InlineData(null, ToPay)]
    [InlineData(null, IpRenewalDecisionRules.PipelineAbandoned)]
    [InlineData(null, Unknown)]
    [InlineData(Unknown, null)]
    public async Task ARowWithoutADecision_ThatIsNotUndecided(long? actor, long? pipeline)
    {
        foreach (var today in new[] { Ask, PayAuto, DoNotRenew })
        {
            var period = await Period.CreateAsync("none", today);
            period.Hold(null, null, actor, pipeline);

            for (var day = 0; day < 2; day++)
            {
                await DayAsync(period.World, day);
                (await FoundAsync(period.World)).Should().Equal([(1, Start.StandingNotTold)], today);
            }

            period.World.Submitted.Should().BeEmpty();
        }
    }

    [Theory(DisplayName = "405o: a row without a decision that is unprocessed, or of which a reminder was sent, is undecided: today's instruction starts its one check pass")]
    [InlineData(null)]
    [InlineData(IpRenewalDecisionRules.PipelineUnprocessed)]
    [InlineData(IpRenewalDecisionRules.PipelineReminderSent)]
    public async Task AnUndecidedRow(long? pipeline)
    {
        var period = await Period.CreateAsync("none", PayAuto);
        period.Hold(null, null, null, pipeline);

        await DayAsync(period.World, 0);

        period.Started().Should().Equal(period.Pass(1));
    }

    [Theory(DisplayName = "405o: a decision of which it can't be told whose it is, is no finding of a period that a later period stands after, or that a recorded block covers")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NotToldOfAPeriodThatIsOver(bool isInABlock)
    {
        var period = await Period.CreateAsync("none", Ask, ranWith: "today's");
        if (isInABlock)
        {
            period.World.Stored.AddRow(2, change: Holding(IpFactCodes.OutcomeAbandoned, Abandon, Unknown, null, isDated: true));
            period.World.World.StateItsRows();
            await DayAsync(period.World, 0);
            (await FoundAsync(period.World)).Should().Contain((2, Start.StandingNotTold), "the test's premise");
            period.Hold(IpFactCodes.OutcomePaid, Pay, User, Awaiting);
            period.Row[IpRenewalPeriodWriter.PeriodsCoveredColumn] = 2;
            period.World.World.StateItsRows();
        }
        else
        {
            period.Hold(IpFactCodes.OutcomeAbandoned, Abandon, Unknown, null);
            await DayAsync(period.World, 0);
            (await FoundAsync(period.World)).Should().Contain((1, Start.StandingNotTold), "the test's premise");
            period.World.Stored.AddRow(2);
            period.World.World.StateItsRows();
        }

        await DayAsync(period.World, 1);

        (await FoundAsync(period.World)).Should().NotContain(f => f.Item2 == Start.StandingNotTold);
    }

    [Theory(DisplayName = "405o: a period that a person decided, that is paid, not payable or lapsed starts nothing and is no finding about a start, whatever the instruction is")]
    [InlineData(null, Pay, User, ToPay)]
    [InlineData(IpFactCodes.OutcomeAbandoned, Abandon, User, null)]
    [InlineData(IpFactCodes.OutcomePaid, Pay, Standing, Awaiting)]
    [InlineData(IpFactCodes.OutcomePaid, Pay, User, Awaiting)]
    [InlineData(IpRenewalDecisionRules.OutcomeNotPayable, null, null, null)]
    [InlineData(null, Pay, Standing, IpRenewalDecisionRules.PipelineLapsed)]
    public async Task AnotherEnd(long? outcome, long? decision, long? actor, long? pipeline)
    {
        foreach (var today in new[] { Ask, PayAuto, DoNotRenew })
        {
            var period = await Period.CreateAsync("none", today, ranWith: "today's");
            period.Hold(outcome, decision, actor, pipeline);

            await DayAsync(period.World, 0);

            period.Started().Should().BeEmpty();
            (await FoundAsync(period.World)).Where(f => f.Item1 == 1).Should().BeEmpty();
        }
    }

    [Theory(DisplayName = "405o: a right that is closed, or whose history can't be relied on, starts nothing for another decision and has no finding of it")]
    [InlineData("closed", Standing)]
    [InlineData("closed", null)]
    [InlineData("history", Standing)]
    [InlineData("history", null)]
    public async Task ARightThatIsNotJudged(string why, long? actor)
    {
        var period = await Period.CreateAsync("pay", Ask);
        period.Hold(null, Pay, actor, ToPay);
        if (why == "closed")
            period.World.Stored.Facts[Rights.RightA]["asset.status.lifecycle"] = FactValue.OfText("CLOSED");
        else
            period.World.Stored.Unavailable("renewal");

        await NothingAsync(period);
    }

    [Fact(DisplayName = "405o: a person decides after the check found another decision and before its start is made: nothing is started")]
    public async Task APersonDecidesBeforeTheStart()
    {
        var period = await Period.CreateAsync("pay", Ask);
        BeforeTheStarts(period.World, () => period.Row[IpRenewalDecisionRules.DecisionActorColumn] = new OptionSetValue((int)User));

        await DayAsync(period.World, 0);

        period.World.Submitted.Should().BeEmpty();
    }

    // ── Abandoned under an instruction, without its record ──

    [Theory(DisplayName = "405o: a period that stands abandoned under an instruction with no open work and no record: one check pass, also when the last run had today's inputs; nothing once the record is there")]
    [InlineData("other inputs", DoNotRenew)]
    [InlineData("today's", DoNotRenew)]
    [InlineData("today's", Ask)]
    public async Task AbandonedWithoutRecord(string ranWith, string today)
    {
        var period = await Period.CreateAsync("abandon", today, ranWith);
        period.CloseTheTasks();

        await DayAsync(period.World, 0);

        period.Started().Should().Equal(period.Pass(1));
        (await period.World.World.FindingsAsync()).Should().ContainSingle().Which.Should().Be((RenewalOwnCodes.AbandonedWithoutRecord, 1));
        period.Left();
        if (today == DoNotRenew)
            period.World.Stored.AddTask("period:1/" + RenewalMembers.DoNotPay, run: period.LastRun, change: r => RenewalCheckServiceWorld.Close(r, null, EventStatusCode.Closed));

        await DayAsync(period.World, 1);

        (await period.World.World.FindingsAsync()).Should().NotContain(f => f.Code == RenewalOwnCodes.AbandonedWithoutRecord || f.Code == RenewalOwnCodes.StartNeedsPerson);
        period.World.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "405o: an abandoned period without its record is taken by the due date its own row has")]
    public async Task AbandonedWithoutRecord_IsTakenByItsDueDate()
    {
        var period = await Period.CreateAsync("abandon", DoNotRenew);
        period.CloseTheTasks();
        var due = RenewalCheckServiceWorld.DueDate.PlusDays(-40);
        period.Row[IpRenewalPeriodWriter.DueDateColumn] = due.ToDateTimeUnspecified();

        await DayAsync(period.World, 0);

        period.Started().Should().ContainSingle();
        var key = RenewalCheckServiceWorld.Key(period.World.Stored.Slot);
        (await period.World.World.RowsAsync()).Slot(key).Should().Match<RenewalSlotRow>(s => s.AskedDueDate == due && s.DueDate == null, "nothing is expected of the slot, and every other reader of its date is told that");
        (await period.World.Table.Store.ReadStartsAsync(RenewalCheckJobWorld.App, default)).Should().ContainSingle(s => s.Key == key).Which.DueDate.Should().Be(due);

        period.World.Stored.Resolves[Rights.RightA] = () => throw new TimeoutException();
        for (var day = 1; day < 3; day++)
            await DayAsync(period.World, day);
        (await period.World.World.RowsAsync()).Findings(RenewalCheckServiceWorld.Key(null)).Should().ContainSingle(f => f.Code == RenewalOwnCodes.CouldNotCheck).Which.DueDate.Should().BeNull();
    }

    [Fact(DisplayName = "405o: a check pass that leaves an abandoned period without its record: one finding of the period, no second one beside it, and no second start on the same inputs")]
    public async Task AbandonedWithoutRecord_AfterThePass()
    {
        var period = await Period.CreateAsync("abandon", DoNotRenew);
        period.CloseTheTasks();
        await DayAsync(period.World, 0);
        period.Left(changes: false, ExecutorCodes.PeriodNotAsked);

        for (var day = 1; day < 3; day++)
        {
            await DayAsync(period.World, day);
            (await period.World.World.FindingsAsync()).Should().Equal((RenewalOwnCodes.AbandonedWithoutRecord, 1));
        }

        period.World.Submitted.Should().ContainSingle();
    }

    [Theory(DisplayName = "405o: an abandoned period without its record starts nothing while it has open work: an open Task or an item that waits for a person")]
    [InlineData("an open Task")]
    [InlineData("a held item")]
    public async Task AbandonedWithOpenWork(string what)
    {
        var period = await Period.CreateAsync("abandon", DoNotRenew);
        if (what == "a held item")
        {
            period.CloseTheTasks();
            period.World.Stored.AddTask("period:1/" + RenewalMembers.Due, change: r => r.Attributes.Remove(EngineEventRegardingLock.TypeCodeColumn));
        }

        await DayAsync(period.World, 0);

        (await period.World.World.FindingsAsync()).Should().NotContain(f => f.Code == RenewalOwnCodes.AbandonedWithoutRecord);
        period.World.Submitted.Should().BeEmpty();
    }

    [Theory(DisplayName = "405o: an abandoned period whose open work can't be told is one finding for a person and no start, as long as the instruction decides what the row holds")]
    [InlineData("changed", DoNotRenew)]
    [InlineData("no seal", DoNotRenew)]
    [InlineData("an unknown status", DoNotRenew)]
    [InlineData("not placed", DoNotRenew)]
    public async Task OpenWorkNotTold(string what, string today)
    {
        var period = await Period.CreateAsync("abandon", today);
        period.ItsOpenWorkIsNotTold(what);

        for (var day = 0; day < 2; day++)
        {
            await DayAsync(period.World, day);
            (await FoundAsync(period.World)).Should().Equal((1, Start.OpenWorkNotTold));
            period.World.Table.Rows.Should().NotContain(r => r.GetAttributeValue<string>(RenewalCheckColumns.CheckState) == RenewalCheckCodes.StandingDiffers);
        }

        period.World.Submitted.Should().BeEmpty();
        (await period.World.World.FindingsAsync()).Should().NotContain(f => f.Code == RenewalOwnCodes.AbandonedWithoutRecord);
    }

    [Theory(DisplayName = "405o: whether an abandoned period has open work can't be told, and today's instruction decides otherwise: one check pass takes the abandonment back, and no second one is started on the same inputs")]
    [InlineData("changed")]
    [InlineData("no seal")]
    [InlineData("an unknown status")]
    [InlineData("not placed")]
    public async Task OpenWorkNotTold_AndAnotherDecision(string what)
    {
        foreach (var isTakenBack in new[] { true, false })
        {
            var period = await Period.CreateAsync("abandon", "from a later period");
            period.ItsOpenWorkIsNotTold(what);

            await DayAsync(period.World, 0);

            period.Started().Should().Equal(period.Pass(1));
            (await FoundAsync(period.World)).Should().NotContain((1, Start.OpenWorkNotTold));
            period.Left(isTakenBack);
            for (var day = 1; day < 3; day++)
                await DayAsync(period.World, day);

            period.World.Submitted.Should().ContainSingle();
            if (!isTakenBack)
                (await FoundAsync(period.World)).Should().Equal((1, Start.RunCompleted));
        }
    }

    // ── The count of the attempts ──

    [Theory(DisplayName = "405o: a pass of inputs that were tried before they changed and came back has three attempts of its own, whether its starts leave a run that failed or none; after them nothing is started")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheInputsCameBack_AndThePassesFail(bool leavesARun)
    {
        var period = await Period.CreateAsync("none", DoNotRenew);
        await DayAsync(period.World, 0);
        for (var of = 0; of < 2; of++)
        {
            period.Failed(IpRenewalPeriodRules.BusyCode, of);
            await DayAsync(period.World, of + 1);
        }

        var first = period.Pass(1);
        period.Started().Should().Equal(first, first, first);
        period.Failed(IpRenewalPeriodRules.BusyCode, 2);
        await period.InstructAsync(PayAuto);
        await DayAsync(period.World, 3);
        period.Left(day: 3);
        await DayAsync(period.World, 4);
        period.World.Submitted.Should().HaveCount(4, "the test's premise");

        await period.InstructAsync(DoNotRenew);
        for (var day = 5; day < 10; day++)
        {
            await DayAsync(period.World, day);
            (await CountAsync()).Should().Be(Math.Min(day - 5, 2), $"it is day {day}");
            if (leavesARun && day < 8)
                period.Failed(IpRenewalPeriodRules.BusyCode, day, attempt: 2);
        }

        period.Started().Skip(4).Should().Equal(period.Pass(2), period.Pass(2), period.Pass(2));
        (await FoundAsync(period.World)).Should().Equal((1, Start.AttemptsUsed));

        async Task<int> CountAsync() => (await period.World.World.RowsAsync()).Slot(RenewalCheckServiceWorld.Key(period.World.Stored.Slot))!.Attempts;
    }

    // ── A payment while the instruction is to pay no more ──

    [Theory(DisplayName = "405o: an instruction's Pay stays while the instruction is now not to renew: a person is told, by an open finding and a line of the finding Task, from the row alone with no evaluation ever run, and nothing is started: with a payment under way that the decision is kept, with a payment step that is missing or not known that it can't be told")]
    [InlineData(Awaiting, Start.StandingKept)]
    [InlineData(Unknown, Start.StandingNotTold)]
    [InlineData(null, Start.StandingNotTold)]
    public async Task APayThatStays_FromTheRowAlone(long? step, string reason)
    {
        var period = await Period.CreateAsync("pay", DoNotRenew, ranWith: null);
        period.Hold(null, Pay, Standing, step);
        var row = period.Row.Attributes.ToList();

        for (var day = 0; day < 3; day++)
        {
            await DayAsync(period.World, day);
            (await FoundAsync(period.World)).Should().Equal((1, reason));
            (await period.World.Finding.LinesAsync()).Where(l => l.Item1 == 1).Should().HaveCount(day == 0 ? 0 : 1, $"it is day {day}");
        }

        EngineTaskRow.IsOpenWork(period.World.Finding.TheTask).Should().BeTrue();
        period.World.Submitted.Should().BeEmpty();
        period.World.Stored.Table(RunRecorder.RunEntity).Should().BeEmpty("no evaluation has run");
        period.Row.Attributes.Should().BeEquivalentTo(row);
    }

    [Fact(DisplayName = "405o: an instruction's Pay without a payment step is nothing while the instruction is still to pay")]
    public async Task APayWithoutAStep_ThatAgrees()
    {
        var period = await Period.CreateAsync("pay", PayAuto);
        period.Hold(null, Pay, Standing, null);

        await NothingAsync(period);
    }

    // ── A period that a person abandoned ──

    private static readonly Guid Decider = Guid.Parse("405e0000-0000-4000-8000-0000000000d1"), Another = Guid.Parse("405e0000-0000-4000-8000-0000000000d2");
    private static readonly DateTime DecidedAt = new(2026, 12, 1, 9, 30, 0, DateTimeKind.Utc);

    [Theory(DisplayName = "405o: a period that a person abandoned is without its record unless a Decision Record that IP trusts belongs to this very decision: the same row, an abandonment, the same person and the same moment. Nothing else of the right is found or started otherwise")]
    [InlineData("a change", false)]
    [InlineData("no record", true)]
    [InlineData("a record that is not trusted", true)]
    [InlineData("another moment", true)]
    [InlineData("another person", true)]
    [InlineData("a person who did not confirm it", true)]
    [InlineData("an earlier row", true)]
    [InlineData("another decision", true)]
    [InlineData("no actor", true)]
    [InlineData("an actor that is not known", true)]
    [InlineData("nobody decided it", true)]
    [InlineData("the true outcome of a period closed by mistake", true)]
    public async Task AbandonedByAPerson(string what, bool isListed)
    {
        var period = await Period.CreateAsync("abandon", DoNotRenew);
        period.CloseTheTasks();
        var (records, row) = (period.World.Stored.Mistakes, period.Row);
        var record = records.Abandon(row, Decider, DecidedAt);
        switch (what)
        {
            case "the true outcome of a period closed by mistake":
                records.Remove(record);
                record = records.Settle(row, records.State(row), IpRenewalDecisionKey.OutcomeAbandoned, at: "2026-12-02T10:00:00Z");
                row[IpRenewalDecisionRules.DecidedByColumn] = new EntityReference("systemuser", IpPeriodCloseSamples.Person);
                (await records.Reader().ReadAsync([Rights.RightA], default)).Settled.Should().ContainSingle(s => s.TrueOutcome == IpRenewalDecisionKey.OutcomeAbandoned && s.NotTrustedCode == null, "IP trusts it");
                break;
            case "no record": records.Remove(record); break;
            case "a record that is not trusted": records.Untrust(record); break;
            case "another moment": row[IpRenewalDecisionRules.DecidedOnColumn] = DecidedAt.AddSeconds(1); break;
            case "another person": row[IpRenewalDecisionRules.DecidedByColumn] = new EntityReference("systemuser", Another); break;
            case "a person who did not confirm it": records.Of(record)["sprk_confirmedby"] = new EntityReference("systemuser", Another); break;
            case "an earlier row": row["createdon"] = row.GetAttributeValue<DateTime>("createdon").AddDays(1); break;
            case "another decision": row[IpRenewalDecisionRules.DecisionColumn] = new OptionSetValue((int)Pay); break;
            case "no actor": row.Attributes.Remove(IpRenewalDecisionRules.DecisionActorColumn); break;
            case "an actor that is not known": row[IpRenewalDecisionRules.DecisionActorColumn] = new OptionSetValue((int)Unknown); break;
            case "nobody decided it": row.Attributes.Remove(IpRenewalDecisionRules.DecidedByColumn); break;
        }

        period.World.World.StateItsRows();

        await DayAsync(period.World, 0);

        (await ListedAsync(period)).Should().Be(isListed);
        period.World.Submitted.Should().BeEmpty();
        var others = await OthersAsync(period);
        records.Remove(record = what == "no record" ? records.Abandon(row, Decider, DecidedAt) : record);
        await DayAsync(period.World, 1);
        (await ListedAsync(period)).Should().BeTrue("the record is gone");
        if (!isListed)
            (await OthersAsync(period)).Should().Equal(others);
    }

    [Fact(DisplayName = "405o: an instruction abandoned the period and its last day to pay has passed: it is without its record until a person takes the abandonment over, whose Decision Record is then the record; under an instruction again, or decided by a person without a record, it is without it again")]
    public async Task APersonTakesTheAbandonmentOver()
    {
        var period = await Period.CreateAsync("abandon", DoNotRenew, ranWith: "today's");
        period.CloseTheTasks();
        period.Keep();
        await DayAsync(period.World, 0);
        (await ListedAsync(period)).Should().BeTrue();

        period.World.Stored.Mistakes.Abandon(period.Row, Decider, DecidedAt);
        await DayAsync(period.World, 1);
        (await ListedAsync(period)).Should().BeFalse();

        period.Hold(IpFactCodes.OutcomeAbandoned, Abandon, Standing, null);
        await DayAsync(period.World, 2);
        (await ListedAsync(period)).Should().BeTrue();

        period.World.Stored.Mistakes.Abandon(period.Row, Decider, DecidedAt.AddDays(1));
        await DayAsync(period.World, 3);
        (await ListedAsync(period)).Should().BeFalse();

        period.Row[IpRenewalDecisionRules.DecidedOnColumn] = DecidedAt.AddDays(2);
        await DayAsync(period.World, 4);
        (await ListedAsync(period)).Should().BeTrue();
        period.World.Submitted.Should().BeEmpty();
    }

    [Theory(DisplayName = "405o: while the Decision Records, or who wrote or changed them, can't be read, a period that a person abandoned keeps what was found of it, and the right counts as not checked")]
    [InlineData("the records", true)]
    [InlineData("the records", false)]
    [InlineData("all of them", true)]
    [InlineData("all of them", false)]
    [InlineData("who writes them", true)]
    [InlineData("who writes them", false)]
    [InlineData("who changed it", true)]
    [InlineData("who changed it", false)]
    public async Task TheRecordsCannotBeRead(string what, bool wasListed)
    {
        var period = await Period.CreateAsync("abandon", DoNotRenew);
        period.CloseTheTasks();
        var records = period.World.Stored.Mistakes;
        var id = records.Abandon(period.Row, Decider, DecidedAt);
        var record = records.Of(id);
        var writer = record["modifiedby"];
        var putBack = records.Remove(id);
        if (!wasListed)
            putBack();
        await DayAsync(period.World, 0);
        (await ListedAsync(period)).Should().Be(wasListed, "the test's premise");
        if (wasListed)
            putBack();
        Hide(isHidden: true);

        for (var day = 1; day < 3; day++)
        {
            await DayAsync(period.World, day);
            (await ListedAsync(period)).Should().Be(wasListed);
            (await period.World.World.RowsAsync()).Slot(RenewalCheckServiceWorld.Key(null)).Should().Match<RenewalSlotRow>(s => s.State == RenewalOwnCodes.CouldNotCheck && s.Reason == RenewalReadCodes.CompletionsUnavailable);
        }

        (await period.World.World.FindingsAsync()).Should().Contain((RenewalOwnCodes.CouldNotCheck, null));
        Hide(isHidden: false);
        await DayAsync(period.World, 3);
        (await ListedAsync(period)).Should().BeFalse();
        (await period.World.World.FindingsAsync()).Should().NotContain((RenewalOwnCodes.CouldNotCheck, null));

        void Hide(bool isHidden)
        {
            switch (what)
            {
                case "the records": period.World.Stored.Fault = query => isHidden && query.EntityName == Rights.DecisionRecords ? new TimeoutException() : null; break;
                case "all of them": period.World.Stored.AlwaysMore = isHidden ? Rights.DecisionRecords : null; break;
                case "who writes them": records.NoWriter = isHidden; break;
                default: record["modifiedby"] = isHidden ? new EntityReference("systemuser", Another) : writer; break;
            }
        }
    }

    [Theory(DisplayName = "405o: the Decision Records of a right are read once in a pass, and only when a person abandoned a period of which the engine has no record")]
    [InlineData("a person, without the engine's record", 1)]
    [InlineData("a person, with the engine's record", 0)]
    [InlineData("a person, with open work", 0)]
    [InlineData("an instruction", 0)]
    [InlineData("nobody is named", 0)]
    public async Task HowOftenTheRecordsAreRead(string who, int reads)
    {
        var period = await Period.CreateAsync("abandon", DoNotRenew, ranWith: "today's");
        if (who != "a person, with open work")
            period.CloseTheTasks();
        if (who == "a person, with the engine's record")
            period.World.Stored.AddTask("period:1/" + RenewalMembers.DoNotPay, run: period.LastRun, change: r => RenewalCheckServiceWorld.Close(r, null, EventStatusCode.Closed));
        period.World.Stored.Mistakes.Abandon(period.Row, Decider, DecidedAt);
        if (who == "an instruction")
            period.Row[IpRenewalDecisionRules.DecisionActorColumn] = new OptionSetValue((int)Standing);
        if (who == "nobody is named")
            period.Row.Attributes.Remove(IpRenewalDecisionRules.DecidedByColumn);
        period.World.Stored.Queries.Clear();

        await DayAsync(period.World, 0);

        period.World.Stored.Queries.Count(q => q.EntityName == Rights.DecisionRecords).Should().Be(reads);
    }

    private static async Task<bool> ListedAsync(Period period) => (await period.World.World.FindingsAsync()).Contains((RenewalOwnCodes.AbandonedWithoutRecord, 1));

    private static async Task<IReadOnlyList<(string, int?)>> OthersAsync(Period period) =>
        [.. (await period.World.World.FindingsAsync()).Where(f => f.Code != RenewalOwnCodes.AbandonedWithoutRecord).Order()];

    [Fact(DisplayName = "405o: an abandoned period that the engine never raised, or that a person abandoned, starts nothing without its record")]
    public async Task AnAbandonedPeriodOfOthers()
    {
        var never = await Period.CreateAsync("abandon", DoNotRenew, ranWith: null);
        never.RemoveTheTasks();
        never.Row.Attributes.Remove(IpRenewalPeriodWriter.RuleRefColumn);
        await DayAsync(never.World, 0);
        never.World.Submitted.Should().BeEmpty();
        (await never.World.World.FindingsAsync()).Should().BeEmpty();

        var person = await Period.CreateAsync("abandon", DoNotRenew);
        person.CloseTheTasks();
        person.Row[IpRenewalDecisionRules.DecisionActorColumn] = new OptionSetValue((int)User);
        await DayAsync(person.World, 0);
        person.World.Submitted.Should().BeEmpty();
        (await person.World.World.FindingsAsync()).Should().Contain((RenewalOwnCodes.AbandonedWithoutRecord, 1)).And.NotContain(f => f.Code == RenewalOwnCodes.StartNeedsPerson);
    }

    [Fact(DisplayName = "405o: an abandoned period is without its record only when the right's Tasks were read to the end: else the right could not be checked and nothing is started")]
    public async Task TasksThatWereNotReadToTheEnd()
    {
        var period = await Period.CreateAsync("abandon", DoNotRenew);
        period.CloseTheTasks();
        (period.World.Stored.RowsPerPage, period.World.Stored.GivesCookie) = (1, false);

        for (var day = 0; day < 2; day++)
        {
            period.World.Clock.SetUtcNow(RenewalCheckServiceWorld.Day1.AddDays(day));
            await period.World.TickAsync();
        }

        period.World.Submitted.Should().BeEmpty();
        (await period.World.World.FindingsAsync()).Should().Equal((RenewalOwnCodes.CouldNotCheck, null));
    }

    // ── The right's family ──

    [Theory(DisplayName = "405o: a pass that ended for the right's family is taken up again under its own key once the family is known, one start a day and not counted; while it is unknown the right has its one finding")]
    [InlineData(IpRenewalPeriodRules.FamilyUnknownCode)]
    [InlineData(EvaluateActionJobHandler.FamilyUnreadableCode)]
    public async Task APassThatEndedForTheFamily(string code)
    {
        var period = await Period.CreateAsync("none", DoNotRenew);
        await DayAsync(period.World, 0);
        for (var day = 1; day < 14; day++)
        {
            period.Failed(code, day - 1);
            await DayAsync(period.World, day);
            (await FoundAsync(period.World)).Should().BeEmpty($"it is day {day}");
        }

        period.Started().Should().HaveCount(14).And.OnlyContain(k => k == period.Pass(1));
    }

    // ── Helpers ──

    private static async Task NothingAsync(Period period, int from = 0)
    {
        for (var day = from; day < from + 2; day++)
        {
            await DayAsync(period.World, day);
            (await FoundAsync(period.World)).Should().BeEmpty();
        }

        period.World.Submitted.Should().BeEmpty();
    }

    /// <summary>Period 1 of right A, raised with its Tasks while nobody had decided; its row then holds a decision, and the instruction is today's.</summary>
    private sealed partial class Period
    {
        private static readonly (string Name, FactValue Value)[] FromThree =
        [
            ("asset.renewalInstruction.fromPeriod", FactValue.OfInteger(3)), ("asset.renewalInstruction.belowFromPeriod.code", FactValue.OfText("ASK")),
            ("asset.renewalInstruction.belowFromPeriod.source", FactValue.OfText("DEFAULT")),
        ];

        private Guid _action;
        private int _passes;
        private string _today = null!;

        public RenewalCheckJobWorld World { get; private init; } = null!;

        public RenewalCheckServiceWorld.PeriodTasks Tasks { get; private set; } = null!;

        public Guid LastRun { get; private set; }

        public Entity Row => World.Stored.Table(IpRenewalPeriodWriter.Table)[IpRenewalRowId.RowIdOf(Rights.RightA, null, 1)];

        /// <param name="holds">What the row holds: "none", "pay" or "abandon", by an instruction.</param>
        /// <param name="today">The instruction as it is now.</param>
        /// <param name="ranWith">The inputs of the one run there is; null: there is none.</param>
        /// <param name="planned">What the plan of that run says of the decision.</param>
        public static async Task<Period> CreateAsync(string holds, string today, string? ranWith = "other inputs", string? planned = null)
        {
            var world = await RaisingAsync();
            AddGranted(world, Granted, Rights.RightA);
            var period = new Period { World = world, _action = world.Stored.Events.Values.Single(r => r.GetAttributeValue<string>(EngineEventRegardingLock.TypeCodeColumn) == Rights.GrantCode).Id };
            period.Tasks = await world.World.AddPeriodAsync();

            if (holds != "none")
                Instruct(world.Stored, holds == "pay" ? PayAuto : DoNotRenew);
            var before = await period.FingerprintAsync();
            await period.InstructAsync(today);
            if (ranWith is not null)
            {
                period.LastRun = world.Stored.AddRun(
                    action: period._action, standing: planned,
                    inputs: period.Inputs(ranWith == "other inputs" && before == period._today ? new string('b', 32) : ranWith == "other inputs" ? before : period._today,
                        RenewalInputsFingerprint.PlannerNumber - (ranWith == "another planner" ? 1 : 0)),
                    intents: [("row", "Applied", null, null), .. period.Tasks.ByMember.Select(t => (t.Key, "Applied", (string?)null, (Guid?)t.Value.Id))]);
            }

            switch (holds)
            {
                case "pay": period.Hold(null, Pay, Standing, ToPay); break;
                case "abandon": period.Hold(IpFactCodes.OutcomeAbandoned, Abandon, Standing, null); break;
                default: period.Hold(null, null, null, null); break;
            }

            return period;
        }

        /// <summary>The instruction is another one from now on.</summary>
        public async Task InstructAsync(string today)
        {
            var facts = World.Stored.Facts[Rights.RightA];
            switch (today)
            {
                case "from a later period":
                    foreach (var (name, value) in FromThree)
                        facts[name] = value;
                    break;
                case "of another level":
                    facts["asset.renewalInstruction.code"] = FactValue.OfText(DoNotRenew);
                    facts["asset.renewalInstruction.source"] = FactValue.OfText("PARENT");
                    break;
                case "removed":
                    facts["asset.renewalInstruction.code"] = FactValue.OfText("ASK");
                    facts["asset.renewalInstruction.source"] = FactValue.OfText("DEFAULT");
                    break;
                case "before the service start":
                    Instruct(World.Stored, PayAuto);
                    facts["asset.renewalInstruction.serviceStartDate"] = FactValue.OfDate(new NodaTime.LocalDate(2030, 1, 1));
                    break;
                case "monitor only":
                    Instruct(World.Stored, PayAuto);
                    facts["asset.renewalScope.code"] = FactValue.OfText("MONITOR_ONLY");
                    break;
                default:
                    Instruct(World.Stored, today == "an unknown code" ? "SOMETHING" : today);
                    break;
            }

            _today = await FingerprintAsync();
        }

        /// <summary>The key of the check pass of today's inputs.</summary>
        public string Pass(int attempt) => RenewalCheckPassKey.Of(RenewalInputsFingerprint.PlannerNumber, 1, _today, attempt)!.ToString();

        public IReadOnlyList<string?> Started() => [.. World.Submitted.Select(RenewalReleaseTestData.PayloadOf).Select(p => p.PassKey)];

        public void Hold(long? outcome, long? decision, long? actor, long? pipeline)
        {
            foreach (var column in new[] { IpRenewalDecisionRules.OutcomeColumn, IpRenewalDecisionRules.DecisionColumn, IpRenewalDecisionRules.DecisionActorColumn, IpRenewalDecisionRules.PipelineColumn, IpRenewalDecisionRules.DecidedOnColumn })
                Row.Attributes.Remove(column);
            Holding(outcome, decision, actor, pipeline, isDated: decision is not null)(Row);
            World.World.StateItsRows();
        }

        /// <summary>The decision stands as IP's rules keep it: a Pay whose payment was made, an Abandon that could be paid until yesterday.</summary>
        public void Keep()
        {
            if (Row.Contains(IpRenewalDecisionRules.OutcomeColumn))
                Row[IpRenewalPeriodWriter.GraceEndColumn] = World.Clock.GetUtcNow().UtcDateTime.Date.AddDays(-1);
            else
                Row[IpRenewalDecisionRules.PipelineColumn] = new OptionSetValue((int)Awaiting);
        }

        /// <summary>What came after period 1.</summary>
        public void Follow(string what)
        {
            const string Closed = ", the right is closed";
            if (what.EndsWith(Closed, StringComparison.Ordinal))
            {
                World.Stored.Facts[Rights.RightA]["asset.status.lifecycle"] = FactValue.OfText("CLOSED");
                what = what[..^Closed.Length];
            }

            switch (what)
            {
                case "later, paid": World.Stored.AddRow(2, (int)IpFactCodes.OutcomePaid); break;
                case "later, paid, and another due date":
                    World.Stored.AddRow(2, (int)IpFactCodes.OutcomePaid);
                    Row[IpRenewalPeriodWriter.DueDateColumn] = RenewalCheckServiceWorld.DueDate.PlusDays(-3).ToDateTimeUnspecified();
                    break;
                case "later, not payable": World.Stored.AddRow(2, (int)IpRenewalDecisionRules.OutcomeNotPayable); break;
                case "later, open": World.Stored.AddRow(2); break;
                case "later, abandoned": World.Stored.AddRow(2, (int)IpFactCodes.OutcomeAbandoned); break;
                case "later, cancelled": World.Stored.AddRow(2, (int)IpFactCodes.OutcomeCancelled); break;
                case "later, not paid": World.Stored.AddRow(2, (int)IpFactCodes.OutcomeNotPaid); break;
                case "later, lapsed": World.Stored.AddRow(2, change: Holding(null, Pay, Standing, IpRenewalDecisionRules.PipelineLapsed, isDated: true)); break;
                case "later, not placed":
                    World.Stored.AddRow(2, (int)IpFactCodes.OutcomePaid);
                    World.Stored.AddTask("period:2/" + RenewalMembers.Due)[EngineEventColumns.RuleVersion] = "2";
                    break;
                case "later, beside an unknown outcome":
                    World.Stored.AddRow(2, (int)IpFactCodes.OutcomePaid);
                    World.Stored.AddRow(3, (int)Unknown);
                    break;
                case "later, not trusted": World.Stored.AddRow(2, (int)IpFactCodes.OutcomePaid, by: Rights.Person); break;
                case "later, unknown outcome": World.Stored.AddRow(2, (int)Unknown); break;
                case "left behind": World.Stored.Facts[Rights.RightA]["asset.renewal.reinstatement.skippedThroughPeriod"] = FactValue.OfInteger(1); break;
                default: World.Stored.Unavailable("renewal.reinstatement"); return;
            }

            World.World.StateItsRows();
            if (what == "left behind")
                World.Stored.Facts[Rights.RightA]["asset.renewal.openPeriodNumber"] = Rights.Whole(null); // no open period is at or below the limit
        }

        public string Said() => string.Join(" ", World.Table.Rows.Select(r => string.Join(",", new[] { "sprk_checkstate", "sprk_reasoncode", "sprk_findingcode", "sprk_period", "sprk_startkind", "sprk_startcode" }.Select(c => r.Contains(c) ? r[c]?.ToString() : "-")))) + Row.GetAttributeValue<OptionSetValue>(IpRenewalDecisionRules.DecisionColumn)?.Value + "/" + World.Stored.Facts[Rights.RightA]["asset.renewalInstruction.code"].Text;

        /// <summary>The expected period is made as the engine leaves it, with its run. The id of its Task for the payment.</summary>
        public async Task<Guid> MakeAsync(int number, Guid action)
        {
            var expected = (await World.Stored.RightAsync()).Slots.Single(s => s.Plan.Expected.Slot == World.Stored.Slot).Plan.Expected;
            expected.Period.Should().Be(number, "the test's premise");
            World.Stored.AddRow(number, due: expected.DueDate!.Value.ToDateTimeUnspecified());
            World.Stored.AddClaim(number);
            World.World.StateItsRows();
            var tasks = expected.Tasks.ToDictionary(t => t.MemberKey.Split('/')[1], t => World.Stored.AddTask(t.MemberKey, change: r => r[EventStateColumns.DueDate] = t.DueDate.ToDateTimeUnspecified()).Id);
            World.Stored.AddRun(period: number, action: action, intents: [("row", "Applied", null, null), .. tasks.Select(t => (t.Key, "Applied", (string?)null, (Guid?)t.Value))]);
            return tasks[RenewalMembers.Due];
        }

        public void CloseTheTasks()
        {
            foreach (var task in Tasks.All)
                RenewalCheckServiceWorld.Close(task, null, EventStatusCode.Cancelled);
        }

        /// <summary>Nothing of the period but its row is there: no Task and no claim.</summary>
        public void RemoveTheTasks()
        {
            foreach (var id in World.Stored.Events.Keys.Where(id => id != _action).ToList())
                World.Stored.Events.Remove(id);
        }

        /// <summary>The check pass that was started ended well: with <paramref name="changes"/> the row holds what today's instruction decides.</summary>
        public void Left(bool changes = true, string? review = null, int day = 0)
        {
            var facts = World.Stored.Facts[Rights.RightA];
            var code = facts.TryGetValue("asset.renewalInstruction.fromPeriod", out var from) && from.Integer is not null ? Ask : facts["asset.renewalInstruction.code"].Text;
            if (changes)
            {
                switch (code)
                {
                    case PayAuto: Hold(null, Pay, Standing, ToPay); break;
                    case DoNotRenew: Hold(IpFactCodes.OutcomeAbandoned, Abandon, Standing, null); break;
                    default: Hold(null, null, null, null); break;
                }
            }

            AddPass(RulesRunStatus.Completed, null, code is PayAuto or DoNotRenew ? code : "NONE", day, review);
        }

        public void Failed(string code, int day, int attempt = 1) => AddPass(RulesRunStatus.Failed, code, null, day, null, attempt);

        /// <summary>The Tasks are closed but one, of which it can't be told whether it is open work.</summary>
        public void ItsOpenWorkIsNotTold(string what)
        {
            CloseTheTasks();
            var task = Tasks.Due;
            switch (what)
            {
                case "changed":
                    task[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Open);
                    task[EngineEventColumns.BaseDate] = new DateTime(2020, 1, 1);
                    break;
                case "no seal":
                    task[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Open);
                    task.Attributes.Remove(EngineEventColumns.EngineSeal);
                    break;
                case "not placed":
                    World.Stored.AddTask("period:1/" + RenewalMembers.Due)[EngineEventColumns.RuleVersion] = "2";
                    break;
                default:
                    task[EventStateColumns.StatusCode] = new OptionSetValue(99);
                    break;
            }
        }

        private void AddPass(RulesRunStatus status, string? error, string? standing, int day, string? review, int attempt = 1)
        {
            _passes++;
            LastRun = World.Stored.AddRun(
                action: _action, pass: Pass(attempt), status: status, error: error, inputs: Inputs(_today, RenewalInputsFingerprint.PlannerNumber), standing: standing,
                evaluatedAt: $"2026-12-20T09:00:{_passes:00}Z", modifiedOn: RenewalCheckServiceWorld.Day1.AddDays(day).UtcDateTime,
                diagnostic: review is null ? null : new RunDiagnostic(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, Rights.FeeRule, "period:1", Code: review),
                intents: status == RulesRunStatus.Failed
                    ? [("row", "Failed", error, null)]
                    : [("row", "AlreadyApplied", null, null), .. Tasks.ByMember.Select(t => (t.Key, "AlreadyApplied", (string?)null, (Guid?)t.Value.Id))]);
        }

        private RenewalInputs Inputs(string fingerprint, int planner) => new(RenewalInputsFingerprint.TextFormat, planner, Rights.GrantCode, "2023-08-15", Rights.RightA, null,
            [new RenewalPeriodInput(Rights.FeeRule, World.Stored.Slot, 1, fingerprint)]);

        private async Task<string> FingerprintAsync() => World.Stored.FeeOf(await World.Stored.RightAsync()).Plan.Fingerprint!;
    }
}
