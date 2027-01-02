using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Xunit;
using World = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckReaderWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// spaarke-rules-engine-r1 task 405o: what the daily check reads of the decision about a period: the one its row holds, whether IP keeps it, and what the rules give the newest period that
/// stands abandoned under an instruction. The planner, the release and IP's rules are the real ones.
/// </summary>
public sealed class RenewalStandingReadTests
{
    private const long Pay = IpRenewalDecisionRules.DecisionPay, Abandon = IpRenewalDecisionRules.DecisionAbandon, Hold = IpRenewalDecisionRules.DecisionHold;
    private const long User = IpRenewalDecisionRules.ActorUser, Standing = IpRenewalDecisionRules.ActorStanding;
    private const long ToPay = IpRenewalDecisionRules.PipelineInstructedToPay, Awaiting = IpRenewalDecisionRules.PipelinePaidAwaitingReceipt;
    private const long Unknown = 100000099;

    /// <summary>The date of <see cref="World.PlannerClock"/>.</summary>
    private static DateTime Today(World world) => world.PlannerClock.GetUtcNow().UtcDateTime.Date;

    [Theory(DisplayName = "405o: a period's row says one thing of the decision: none, pay or abandon by an instruction, decided by a person, or that it can't be told whose it is; nothing is asked of a row whose decision is final")]
    [InlineData(null, null, null, null, false, IpRenewalRowDecision.None)]
    [InlineData(null, null, null, IpRenewalDecisionRules.PipelineUnprocessed, false, IpRenewalRowDecision.None)]
    [InlineData(null, null, null, IpRenewalDecisionRules.PipelineReminderSent, false, IpRenewalRowDecision.None)]
    [InlineData(null, null, null, ToPay, false, IpRenewalRowDecision.NotTold)]
    [InlineData(null, IpRenewalDecisionRules.DecisionUndecided, null, Unknown, false, IpRenewalRowDecision.NotTold)]
    [InlineData(null, null, Unknown, null, false, IpRenewalRowDecision.NotTold)]
    [InlineData(null, IpRenewalDecisionRules.DecisionUndecided, null, null, false, IpRenewalRowDecision.None)]
    [InlineData(IpFactCodes.OutcomeOnHold, null, null, null, false, IpRenewalRowDecision.None)]
    [InlineData(null, Pay, Standing, ToPay, true, IpRenewalRowDecision.Pay)]
    [InlineData(null, Pay, Standing, Awaiting, true, IpRenewalRowDecision.Pay)]
    [InlineData(IpFactCodes.OutcomeAbandoned, Abandon, Standing, null, true, IpRenewalRowDecision.Abandon)]
    [InlineData(null, Pay, User, ToPay, true, IpRenewalRowDecision.ByPerson)]
    [InlineData(null, Pay, User, null, true, IpRenewalRowDecision.ByPerson)]
    [InlineData(null, Pay, User, Unknown, true, IpRenewalRowDecision.NotTold)]
    [InlineData(IpFactCodes.OutcomeOnHold, Hold, User, Unknown, true, IpRenewalRowDecision.NotTold)]
    [InlineData(IpFactCodes.OutcomeAbandoned, Abandon, User, Unknown, true, IpRenewalRowDecision.NotTold)]
    [InlineData(IpFactCodes.OutcomeAbandoned, null, null, Unknown, false, IpRenewalRowDecision.NotTold)]
    [InlineData(IpFactCodes.OutcomeOnHold, Hold, User, null, true, IpRenewalRowDecision.ByPerson)]
    [InlineData(IpFactCodes.OutcomeAbandoned, Abandon, User, null, true, IpRenewalRowDecision.ByPerson)]
    [InlineData(IpFactCodes.OutcomeAbandoned, null, null, null, false, IpRenewalRowDecision.ByPerson)]
    [InlineData(null, Pay, null, ToPay, true, IpRenewalRowDecision.NotTold)]
    [InlineData(null, Pay, Standing, null, true, IpRenewalRowDecision.Pay)]
    [InlineData(IpFactCodes.OutcomeOnHold, Pay, Standing, ToPay, true, IpRenewalRowDecision.Pay)]
    [InlineData(null, Pay, Standing, Unknown, true, IpRenewalRowDecision.NotTold)]
    [InlineData(null, Pay, Standing, IpRenewalDecisionRules.PipelineLapsed + 1, true, IpRenewalRowDecision.NotTold)]
    [InlineData(null, Pay, Standing, IpRenewalDecisionRules.PipelineUnprocessed - 1, true, IpRenewalRowDecision.NotTold)]
    [InlineData(IpFactCodes.OutcomeAbandoned, Abandon, Standing, Unknown, true, IpRenewalRowDecision.NotTold)]
    [InlineData(IpFactCodes.OutcomeAbandoned, Pay, Standing, ToPay, true, IpRenewalRowDecision.NotTold)]
    [InlineData(null, Unknown, Standing, null, true, IpRenewalRowDecision.NotTold)]
    [InlineData(null, Pay, Unknown, ToPay, true, IpRenewalRowDecision.NotTold)]
    [InlineData(null, Pay, Standing, ToPay, false, IpRenewalRowDecision.NotTold)]
    [InlineData(IpFactCodes.OutcomePaid, Pay, Standing, Awaiting, true, null)]
    [InlineData(IpFactCodes.OutcomePaidOtherChannel, null, null, null, false, null)]
    [InlineData(IpRenewalDecisionRules.OutcomeNotPayable, null, null, null, false, null)]
    [InlineData(null, Pay, Standing, IpRenewalDecisionRules.PipelineLapsed, true, null)]
    [InlineData(Unknown, Pay, Standing, ToPay, true, null)]
    public async Task WhatTheRowSaysOfTheDecision(long? outcome, long? decision, long? actor, long? pipeline, bool isDated, object? expected)
    {
        var world = await World.CreateAsync();
        world.AddRow(1, change: Holding(outcome, decision, actor, pipeline, isDated));

        (await RowsAsync(world)).Single().Decision.Should().Be((IpRenewalRowDecision?)expected);
    }

    [Fact(DisplayName = "405o: nothing is asked of the decision of a row that is not this application's own")]
    public async Task ARowThatIsNotTrusted()
    {
        var world = await World.CreateAsync();
        world.AddRow(1, by: World.Person, change: Holding(null, Pay, Standing, ToPay, isDated: true));

        (await RowsAsync(world)).Single().Should().Match<IpRenewalPeriodRow>(r => !r.Trusted && r.Decision == null && !r.IsKept);
    }

    [Theory(DisplayName = "405o: IP keeps an instruction's Pay once its payment is under way: with any step but Instructed to pay; with none it can't be told whether anybody acted on it")]
    [InlineData(ToPay, null)]
    [InlineData(Awaiting, IpRenewalKept.PaymentUnderWay)]
    [InlineData(IpRenewalDecisionRules.PipelineUnprocessed, IpRenewalKept.PaymentUnderWay)]
    [InlineData(IpRenewalDecisionRules.PipelineReminderSent, IpRenewalKept.PaymentUnderWay)]
    [InlineData(IpRenewalDecisionRules.PipelineInstructedToAbandon, IpRenewalKept.PaymentUnderWay)]
    [InlineData(IpRenewalDecisionRules.PipelineReceiptReceived, IpRenewalKept.PaymentUnderWay)]
    [InlineData(IpRenewalDecisionRules.PipelineClosed, IpRenewalKept.PaymentUnderWay)]
    [InlineData(IpRenewalDecisionRules.PipelineAbandoned, IpRenewalKept.PaymentUnderWay)]
    [InlineData(Unknown, null)]
    [InlineData(null, IpRenewalKept.PaymentStepMissing)]
    public async Task APay_IsKept(long? pipeline, object? kept)
    {
        var world = await World.CreateAsync();
        world.AddRow(1, due: Today(world).AddDays(-400), change: Holding(null, Pay, Standing, pipeline, isDated: true));
        world.States(recorded: null, paid: null, open: 1);

        (await world.RightAsync()).PeriodRows.Single().Kept.Should().Be((IpRenewalKept?)kept, "no date keeps a Pay");
    }

    [Theory(DisplayName = "405o: a run made no record of an abandoned period because of a Task: as it is today, the Task keeps the record from being made, it is settled, or that can't be told")]
    [InlineData("open", ExecutorCodes.PeriodTaskOtherType, false)]
    [InlineData("changed, open", ExecutorCodes.PeriodTaskUnproven, false)]
    [InlineData("closed", null, false)]
    [InlineData("deleted", null, false)]
    [InlineData("of another right, open", null, false)]
    [InlineData("changed, closed", null, true)]
    [InlineData("no status", null, true)]
    public async Task ATaskThatKeptTheRecordFromBeingMade(string now, string? stands, bool isNotTold)
    {
        var world = await World.CreateAsync();
        world.AddRow(1, due: Today(world), change: Holding(IpFactCodes.OutcomeAbandoned, Abandon, Standing, null, isDated: true));
        world.States(recorded: 1, paid: null, open: null);
        world.Facts[World.RightA]["asset.renewalInstruction.code"] = FactValue.OfText("DO_NOT_RENEW");
        var task = world.AddTask("period:1/due", right: now.StartsWith("of another", StringComparison.Ordinal) ? World.RightB : null, change: r =>
        {
            r[EngineEventColumns.IntentKey] = "another version's";
            if (now.EndsWith("closed", StringComparison.Ordinal))
                r[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Cancelled);
            if (now == "no status")
                r[EventStateColumns.StatusCode] = new OptionSetValue(99);
        });
        world.AddTask("period:1/grace", change: r => r[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Cancelled)); // the right is this Action's, whatever became of the other Task
        world.AddRun(
            standing: "DO_NOT_RENEW",
            diagnostic: new RunDiagnostic(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, MemberKey: "period:1/due", Code: ExecutorCodes.PeriodTaskOtherType, RowIds: [task.Id]),
            intents: [("row", "Applied", null, null), (RenewalMembers.DoNotPay, nameof(IntentState.NotChosen), ExecutorCodes.PeriodTaskOtherType, null)]);
        if (now.StartsWith("changed", StringComparison.Ordinal))
            task[EngineEventColumns.RuleVersion] = "9";
        if (now == "deleted")
            world.Events.Remove(task.Id);

        var run = (await world.RunsAsync(await world.RightAsync())).Known.Should().ContainSingle().Subject;

        var why = run.Evidence!.Periods.Values.Single().NoRecord!;
        (why.Code, why.Stands, why.IsNotTold, why.IsSettled).Should().Be((ExecutorCodes.PeriodTaskOtherType, stands, isNotTold, stands is null && !isNotTold));
    }

    [Theory(DisplayName = "405o: IP keeps an instruction's Abandon once its last payable day has passed, which is the end of grace or else the due date, or while a later period has a row")]
    [InlineData(-200, 1, false, false)]
    [InlineData(-200, -2, false, true)]
    [InlineData(-2, null, false, true)]
    [InlineData(1, null, false, false)]
    [InlineData(null, null, false, true)]
    [InlineData(-200, 1, true, true)]
    public async Task AnAbandon_IsKept(int? due, int? grace, bool hasLater, bool isKept)
    {
        var world = await World.CreateAsync();
        world.AddRow(1, due: due is { } days ? Today(world).AddDays(days) : null, change: Holding(IpFactCodes.OutcomeAbandoned, Abandon, Standing, null, isDated: true) + (r =>
        {
            if (grace is { } more)
                r[IpRenewalPeriodWriter.GraceEndColumn] = Today(world).AddDays(more);
        }));
        world.States(recorded: 1, paid: null, open: null);
        if (hasLater)
        {
            world.AddRow(2, (int)IpFactCodes.OutcomePaid);
            world.States(recorded: 2, paid: 2, open: null);
        }

        (await world.RightAsync()).PeriodRows.Single(r => r.Period == 1).Kept.Should().Be(!isKept ? null : hasLater ? IpRenewalKept.LaterPeriod : IpRenewalKept.LapseDatePassed);
    }

    [Theory(DisplayName = "405o: nothing but an instruction's decision is kept")]
    [InlineData(null, null, null)]
    [InlineData(IpFactCodes.OutcomeAbandoned, Abandon, User)]
    public async Task OtherDecisions_AreNotKept(long? outcome, long? decision, long? actor)
    {
        var world = await World.CreateAsync();
        world.AddRow(1, due: Today(world).AddDays(-400), change: Holding(outcome, decision, actor, null, isDated: decision is not null));
        world.States(recorded: outcome is null ? null : 1, paid: null, open: outcome is null ? 1 : null);

        (await world.RightAsync()).PeriodRows.Single().IsKept.Should().BeFalse();
    }

    [Theory(DisplayName = "405o: the newest period that stands abandoned under an instruction has a plan of its own, as its check pass is planned, with the fingerprint the period had while it was open")]
    [InlineData("DO_NOT_RENEW")]
    [InlineData("PAY_AUTO")]
    [InlineData("ASK")]
    public async Task AnAbandonedPeriod_HasItsPlan(string instruction)
    {
        var world = await World.CreateAsync();
        Instruct(world, instruction);
        var open = world.FeeOf(await world.RightAsync()).Plan;
        world.AddRow(1, due: new DateTime(2027, 2, 16), change: Holding(IpFactCodes.OutcomeAbandoned, Abandon, Standing, null, isDated: true));
        world.States(recorded: 1, paid: null, open: null);
        var reads = world.Asked.Count;

        var right = await world.RightAsync();

        world.FeeOf(right).Plan.Expected.Should().Match<ExpectedRenewalResult>(e => e.Code == ExpectedRenewalCodes.Abandoned && e.Period == null);
        var plan = right.OfAbandoned.Should().ContainSingle().Subject;
        (plan.Expected.Slot, plan.Expected.Period, plan.Expected.DueDate, plan.Expected.InstructionDecides)
            .Should().Be((world.Slot, 1, open.Expected.DueDate, instruction == "ASK" ? "NONE" : instruction));
        plan.Fingerprint.Should().NotBeNull().And.Be(open.Fingerprint);
        (world.Asked.Count - reads).Should().Be(1, "the facts are read once");
    }

    [Theory(DisplayName = "405o: no plan for a period that a person abandoned, that is open or paid, or that a reinstatement left behind")]
    [InlineData("a person's")]
    [InlineData("open")]
    [InlineData("paid")]
    [InlineData("left behind")]
    public async Task NoPlanForAnotherPeriod(string what)
    {
        var world = await World.CreateAsync();
        Instruct(world, "DO_NOT_RENEW");
        var (outcome, actor) = what switch { "a person's" => (IpFactCodes.OutcomeAbandoned, User), "paid" => (IpFactCodes.OutcomePaid, Standing), "open" => ((long?)null, Standing), _ => (IpFactCodes.OutcomeAbandoned, Standing) };
        world.AddRow(1, due: new DateTime(2027, 2, 16), change: Holding(outcome, outcome == IpFactCodes.OutcomeAbandoned ? Abandon : Pay, actor, ToPay, isDated: true));
        world.States(recorded: outcome is null ? null : 1, paid: what == "paid" ? 1 : null, open: what == "open" ? 1 : null);
        if (what == "left behind")
        {
            world.Facts[World.RightA]["asset.renewal.reinstatement.skippedThroughPeriod"] = FactValue.OfInteger(1);
        }

        (await world.RightAsync()).OfAbandoned.Should().BeEmpty();
    }

    [Theory(DisplayName = "405o: of two abandoned periods only the newest one is asked: it has a plan when a reinstatement left the earlier one behind, and none while the earlier one stands")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheNewestOfTwo(bool isReinstated)
    {
        var world = await World.CreateAsync();
        Instruct(world, "DO_NOT_RENEW");
        foreach (var period in new[] { 1, 2 })
            world.AddRow(period, due: new DateTime(2023 + (4 * period), 2, 16), change: Holding(IpFactCodes.OutcomeAbandoned, Abandon, Standing, null, isDated: true));
        world.States(recorded: 2, paid: null, open: null);
        if (isReinstated)
        {
            world.Facts[World.RightA]["asset.renewal.reinstatement.skippedThroughPeriod"] = FactValue.OfInteger(1);
            world.Facts[World.RightA]["asset.renewal.reinstatement.reinstatedOn"] = FactValue.OfDate(new NodaTime.LocalDate(2026, 11, 2));
            world.Facts[World.RightA]["asset.renewal.reinstatement.hasDesignItemRows"] = FactValue.OfBoolean(false);
        }

        (await world.RightAsync()).OfAbandoned.Select(p => p.Expected.Period).Should().Equal(isReinstated ? [2] : Array.Empty<int?>());
    }

    internal static void Instruct(World world, string code)
    {
        world.Facts[World.RightA]["asset.renewalInstruction.code"] = FactValue.OfText(code);
        world.Facts[World.RightA]["asset.renewalInstruction.source"] = FactValue.OfText("RIGHT");
    }

    /// <summary>The columns of a decision as IP stores them, for the row of a period that the engine raised.</summary>
    internal static Action<Entity> Holding(long? outcome, long? decision, long? actor, long? pipeline, bool isDated) => row =>
    {
        foreach (var (column, value) in new[]
                 {
                     (IpRenewalDecisionRules.OutcomeColumn, outcome), (IpRenewalDecisionRules.DecisionColumn, decision), (IpRenewalDecisionRules.DecisionActorColumn, actor),
                     (IpRenewalDecisionRules.PipelineColumn, pipeline),
                 })
        {
            if (value is { } option)
                row[column] = new OptionSetValue((int)option);
        }

        if (isDated)
            row[IpRenewalDecisionRules.DecidedOnColumn] = new DateTime(2026, 11, 3, 9, 0, 0, DateTimeKind.Utc);
        row[IpRenewalPeriodWriter.RuleRefColumn] = World.FeeRule;
        row[IpRenewalPeriodWriter.RuleVersionColumn] = "1";
        row[IpRenewalPeriodWriter.OfficeZoneColumn] = "America/New_York";
    };

    private static async Task<IReadOnlyList<IpRenewalPeriodRow>> RowsAsync(World world) =>
        (await IpRenewalRowReader.ReadForCheckAsync(world.Dataverse, World.RightA, CancellationToken.None)).AtPeriods;
}
