using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;
using Xunit;
using Codes = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckCodes;
using Own = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalOwnCodes;
using Reasons = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCompletionReasons;
using Rights = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckReaderWorld;
using RowTable = Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalPeriodWriter;
using World = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckJobWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// spaarke-rules-engine-r1 task 405l: what the renewal check says of ended periods, completion Actions, failed runs and office zones. Every test goes through the real job, service,
/// reader, comparison and store on the in-memory Dataverse, and each finding has a case beside it that must not give it.
/// </summary>
public sealed class RenewalCheckEndedPeriodTests
{
    private const int Paid = (int)IpFactCodes.OutcomePaid, PaidElsewhere = (int)IpFactCodes.OutcomePaidOtherChannel, NotPayable = (int)IpRenewalDecisionRules.OutcomeNotPayable,
        Abandoned = (int)IpFactCodes.OutcomeAbandoned, OnHold = (int)IpFactCodes.OutcomeOnHold;

    private const string Zone = "America/New_York";

    private static readonly string[] New =
    [
        Own.NoPeriodClaim, Own.PeriodNotRecorded, Own.CompletionActionWithoutRun, Own.NoCompletionAction, Own.RenewalRunFailed, Own.PeriodWithoutOfficeZone, Own.PeriodOfficeZoneInvalid,
    ];

    private static readonly Guid Other = Guid.Parse("405a0000-0000-4000-8000-00000000ac02");

    // ── What is there, and what was found ──

    /// <summary>A period's row as the engine raised it: with its rule and its zone.</summary>
    private static Entity AddRow(
        World world, int period, int? outcome = null, string? zone = Zone, string? rule = Rights.FeeRule, string version = "1", int year = 2027, Guid? by = null, int? covered = null)
    {
        var row = world.Stored.AddRow(period, outcome, by: by, due: new DateTime(year, 2, 16), covered: covered, change: r =>
        {
            r[RowTable.RuleRefColumn] = rule;
            r[RowTable.RuleVersionColumn] = rule is null ? null : version;
            r[RowTable.OfficeZoneColumn] = zone;
        });
        world.World.StateItsRows();
        return row;
    }

    private static async Task<World> WithAsync(params (int Period, int? Outcome)[] rows)
    {
        var world = await World.CreateAsync();
        foreach (var (period, outcome) in rows)
            AddRow(world, period, outcome, year: 2026 + period);
        return world;
    }

    private static void Close(World world) => world.Stored.Facts[Rights.RightA]["asset.status.lifecycle"] = FactValue.OfText("CLOSED");

    /// <summary>One whole pass, on the day <paramref name="day"/> after the first.</summary>
    private static async Task PassAsync(World world, int day = 0)
    {
        world.Clock.SetUtcNow(RenewalCheckServiceWorld.Day1.AddDays(day));
        await world.PassAsync();
    }

    private static async Task<IReadOnlyList<RenewalFindingRow>> AllAsync(World world) =>
        [.. (await world.World.RowsAsync()).Findings(RenewalCheckServiceWorld.Key(null)).OrderBy(f => f.Code, StringComparer.Ordinal).ThenBy(f => f.Period)];

    /// <summary>The findings of this file's codes after a pass, as code, period and reason.</summary>
    private static async Task<IReadOnlyList<(string Code, int? Period, string? Reason)>> SaidAsync(World world, int day = 0)
    {
        await PassAsync(world, day);
        return [.. (await AllAsync(world)).Where(f => New.Contains(f.Code)).Select(f => (f.Code, f.Period, f.Reason))];
    }

    private static (string, int?, string?)[] Of(string code, int? period, string? reason = null) => [(code, period, reason)];

    private static string TypeOf(int outcome) => outcome switch { NotPayable => Rights.NotPayableAction, Abandoned => Rights.LapseAction, _ => Rights.PaidAction };

    private static LocalDate Today(World world) => LocalDate.FromDateTime(world.Clock.GetUtcNow().UtcDateTime);

    /// <summary>The Task of the next period, made by a run of <paramref name="action"/>.</summary>
    private static Entity AddNextTask(World world, Guid action, int period = 2, string member = "due", Action<Entity>? change = null) => world.Stored.AddTask($"period:{period}/{member}", change: r =>
    {
        r[EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, action);
        r[EngineEventColumns.IntentKey] = Rights.KeyOf(action, $"period:{period}/{member}");
        change?.Invoke(r);
    });

    // ── A quiet right ──

    /// <summary>A right that agrees with its plan: period 1 paid, period 2 open, each with all that the engine stores of it.</summary>
    private static async Task<World> QuietAsync()
    {
        var world = await WithAsync((1, Paid));
        world.Stored.AddClaim(1);
        var paid = world.Stored.AddCompletion(1).Id;
        world.Stored.AddRun(period: 2, action: paid);
        var expected = (await world.Stored.RightAsync()).Slots.Single(s => s.Plan.Expected.Slot == world.Stored.Slot).Plan.Expected;
        expected.Period.Should().Be(2);
        AddRow(world, 2)[RowTable.DueDateColumn] = expected.DueDate!.Value.ToDateTimeUnspecified();
        world.Stored.AddClaim(2, action: paid);
        foreach (var task in expected.Tasks)
            AddNextTask(world, paid, 2, task.MemberKey.Split('/')[1], r => r[EventStateColumns.DueDate] = task.DueDate.ToDateTimeUnspecified());
        return world;
    }

    [Fact(DisplayName = "405l: a right whose periods have their claims, completion Actions, runs and zones has no finding at all, and no run of it is read")]
    public async Task AQuietRight_StaysQuiet()
    {
        var world = await QuietAsync();

        for (var day = 0; day < 2; day++)
        {
            await PassAsync(world, day);
            (await AllAsync(world)).Should().BeEmpty();
        }

        world.Stored.RunReads.Should().BeEmpty();
        world.Stored.Mistakes.Asked.Should().Be(0);
    }

    [Fact(DisplayName = "405l: a second pass over the same finds the same, keeps when each was first seen, and a third writes nothing")]
    public async Task TwoPasses_AnswerTheSame()
    {
        var world = await WithAsync((1, Paid), (2, null));
        world.Stored.AddClaim(1);
        world.Stored.AddAction();
        world.Stored.AddRun(period: 3, status: RulesRunStatus.Failed, error: "facts.unavailable");
        AddRow(world, 2, zone: null, year: 2028);
        world.Stored.AddCompletion(2);

        var first = await SaidAsync(world);
        var seen = (await AllAsync(world)).Select(f => (f.Id, f.FirstSeenOn)).ToList();
        var second = await SaidAsync(world, 1);
        var again = (await AllAsync(world)).Select(f => (f.Id, f.FirstSeenOn)).ToList();
        var third = await SaidAsync(world, 2);

        first.Select(f => f.Code).Should().Equal(Own.CompletionActionWithoutRun, Own.NoCompletionAction, Own.PeriodNotRecorded, Own.PeriodWithoutOfficeZone, Own.RenewalRunFailed);
        second.Should().Equal(first);
        third.Should().Equal(first);
        again.Should().Equal(seen);
        (await AllAsync(world)).Should().OnlyContain(f => f.PassesSeen == 2);
    }

    // ── 1 and 5: no claim ──

    [Theory(DisplayName = "405l must-fire: a period the engine raised, with an outcome and no claim row, is listed, whichever outcome it is; it is gone once the claim is there")]
    [InlineData(Paid)]
    [InlineData(PaidElsewhere)]
    [InlineData(NotPayable)]
    [InlineData(Abandoned)]
    public async Task NoClaim_Fires(int outcome)
    {
        var world = await WithAsync((1, outcome));

        (await SaidAsync(world)).Should().Equal(Of(Own.NoPeriodClaim, 1));

        world.Stored.AddClaim(1);
        world.Stored.AddRun(action: world.Stored.AddCompletion(1, TypeOf(outcome)).Id, period: 2);
        (await SaidAsync(world, 1)).Should().BeEmpty();
    }

    [Theory(DisplayName = "405l must-not-fire: a period the engine never raised is no finding, whatever its outcome")]
    [InlineData(Paid)]
    [InlineData(PaidElsewhere)]
    [InlineData(NotPayable)]
    [InlineData(Abandoned)]
    public async Task NeverRaised_IsNoFinding(int outcome)
    {
        var world = await World.CreateAsync();
        AddRow(world, 1, outcome, zone: null, rule: null);

        await PassAsync(world);
        (await AllAsync(world)).Should().BeEmpty("no code at all, whatever the outcome");

        world.Stored.AddTask("period:1/due", change: r => r[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Completed));
        (await SaidAsync(world, 1)).Should().Equal(Of(Own.NoPeriodClaim, 1), "an engine Task of the period shows that it was raised");
    }

    [Theory(DisplayName = "405l must-not-fire: once a later period stands by a trusted row, a verified claim or a Task that counts, a missing claim is not said")]
    [InlineData("row", false)]
    [InlineData("claim", false)]
    [InlineData("task", false)]
    [InlineData("a person's row", true)]
    [InlineData("an unverified claim", true)]
    [InlineData("nothing but the plan", true)]
    public async Task NoClaim_ALaterPeriodStands(string what, bool fires)
    {
        var world = await WithAsync((1, Paid));
        switch (what)
        {
            case "row": AddRow(world, 2, year: 2031); break;
            case "claim": world.Stored.AddClaim(2); break;
            case "task": world.Stored.AddTask("period:2/due"); break;
            case "a person's row": AddRow(world, 2, year: 2031, by: Rights.Person); break;
            case "an unverified claim": world.Stored.AddClaim(2, isSealed: false); break;
        }

        (await SaidAsync(world)).Any(f => f is { Code: Own.NoPeriodClaim, Period: 1 }).Should().Be(fires);
        if (what == "nothing but the plan")
            (await world.Stored.RightAsync()).Slots.Should().Contain(s => s.Plan.Expected.Period == 2);
    }

    [Theory(DisplayName = "405l: the paid or not payable last period of a series that is complete is not listed; an abandoned one is, and so is each when it cannot be told that the series is complete")]
    [InlineData(Paid, true, false)]
    [InlineData(NotPayable, true, false)]
    [InlineData(Abandoned, true, true)]
    [InlineData(Paid, false, true)]
    [InlineData(NotPayable, false, true)]
    public async Task NoClaim_OfTheLastPeriod(int outcome, bool canBeTold, bool fires)
    {
        var world = await WithAsync((1, Paid), (2, Paid), (3, outcome));
        if (canBeTold && !fires)
            (await world.Stored.RightAsync()).SeriesIsComplete.Should().BeTrue();
        if (!canBeTold)
            world.Stored.Unavailable("dates.grant");

        (await SaidAsync(world)).Should().Equal(fires ? Of(Own.NoPeriodClaim, 3) : []);
    }

    [Fact(DisplayName = "405l: the reason says that a person deleted the period's Action, or that the claim row is there and not verified")]
    public async Task NoClaim_Reasons()
    {
        var deleted = await WithAsync((1, Paid));
        deleted.Stored.AddMark(1);
        (await SaidAsync(deleted)).Should().Equal(Of(Own.NoPeriodClaim, 1, Reasons.DeletedByPerson));

        var unverified = await WithAsync((1, Paid));
        unverified.Stored.AddClaim(1, isSealed: false);
        (await SaidAsync(unverified)).Should().Equal(Of(Own.NoPeriodClaim, 1, Reasons.ClaimNotVerified));
    }

    [Theory(DisplayName = "405l must-not-fire: a period with another outcome, an open one, one the right's reinstatement leaves behind and a person's row are not asked")]
    [InlineData((int)IpFactCodes.OutcomeCancelled)]
    [InlineData((int)IpFactCodes.OutcomeNotPaid)]
    [InlineData(OnHold)]
    [InlineData(null)]
    public async Task NoClaim_OtherOutcomes(int? outcome)
    {
        var world = await WithAsync((1, outcome));

        (await SaidAsync(world)).Should().BeEmpty();
    }

    [Fact(DisplayName = "405l: a closed right is asked for its abandoned periods only")]
    public async Task ClosedRight_AbandonedOnly()
    {
        foreach (var (outcome, isClosed, fires) in new[] { (Paid, true, false), (NotPayable, true, false), (PaidElsewhere, true, false), (Abandoned, true, true), (Paid, false, true) })
        {
            var noClaim = await WithAsync((1, outcome));
            var noAction = await WithAsync((1, outcome));
            noAction.Stored.AddClaim(1);
            if (isClosed)
            {
                Close(noClaim);
                Close(noAction);
            }

            (await SaidAsync(noClaim)).Should().Equal(fires ? Of(Own.NoPeriodClaim, 1) : [], "outcome {0}, closed {1}", outcome, isClosed);
            (await SaidAsync(noAction)).Should().Equal(fires ? Of(Own.NoCompletionAction, 1) : [], "outcome {0}, closed {1}", outcome, isClosed);
        }
    }

    [Fact(DisplayName = "405l: a right whose renewals the engine does not manage has none of these findings")]
    public async Task NotManaged_IsNotJudged()
    {
        var world = await WithAsync((1, Paid), (2, null));
        AddRow(world, 2, zone: "Nowhere/None");
        world.Stored.AddCompletion(2);
        (await SaidAsync(world)).Should().NotBeEmpty();

        world.Stored.Facts[Rights.RightA]["asset.renewalScope.code"] = FactValue.OfText("OFF");
        var right = await world.Stored.RightAsync();

        right.IsJudged.Should().BeFalse();
        (await SaidAsync(world, 1)).Should().BeEmpty();
    }

    // ── 4: no completion Action ──

    [Theory(DisplayName = "405l must-fire: a period with its claim and an outcome, and no completion Action of that outcome, is listed after two passes; it is gone once the Action is there")]
    [InlineData(Paid)]
    [InlineData(PaidElsewhere)]
    [InlineData(NotPayable)]
    [InlineData(Abandoned)]
    public async Task NoCompletionAction_Fires(int outcome)
    {
        var world = await World.CreateAsync();
        AddRow(world, 1, outcome, year: 2026);
        world.Stored.AddClaim(1);
        world.Stored.AddCompletion(1, outcome == Paid ? Rights.LapseAction : Rights.PaidAction, change: outcome == PaidElsewhere ? r => r[EngineEventColumns.IntentKey] = "of no period" : null);

        (await SaidAsync(world)).Should().Contain(Of(Own.NoCompletionAction, 1));
        var finding = (await AllAsync(world)).Single(f => f.Code == Own.NoCompletionAction);
        (finding.DueDate, finding.IsReadyToShow(Today(world))).Should().Be((null, false));
        await PassAsync(world, 1);
        (await AllAsync(world)).Single(f => f.Code == Own.NoCompletionAction).IsReadyToShow(Today(world)).Should().BeTrue();

        world.Stored.AddCompletion(1, TypeOf(outcome));
        (await SaidAsync(world, 2)).Should().NotContain(f => f.Code == Own.NoCompletionAction);
    }

    [Fact(DisplayName = "405l must-not-fire: a period abandoned under the client's standing instruction has no completion Action, and none is missed")]
    public async Task StandingInstruction_IsNotMissed()
    {
        var world = await WithAsync((1, Abandoned));
        world.Stored.AddClaim(1);
        (await SaidAsync(world)).Should().Equal(Of(Own.NoCompletionAction, 1));

        var row = world.Stored.Table(RowTable.Table).Values.Single();
        row[IpRenewalDecisionRules.DecisionColumn] = new OptionSetValue((int)IpRenewalDecisionRules.DecisionAbandon);
        row[IpRenewalDecisionRules.DecisionActorColumn] = new OptionSetValue((int)IpRenewalDecisionRules.ActorStanding);
        (await world.Stored.RightAsync()).EndedPeriods.Select(RenewalCheckRight.EndOf).Should().Equal(RenewalPeriodEnd.AbandonedByInstruction);

        (await SaidAsync(world, 1)).Should().BeEmpty();
    }

    [Fact(DisplayName = "405l: with no Action declared for the outcome, a paid or not payable period is listed as not resolved, and an abandoned one is no finding")]
    public async Task NoActionDeclared()
    {
        var committed = RenewalReleaseTestData.Holding(Rights.FeeRule, 1);
        var none = RenewalReleaseTestData.Holding(Rights.FeeRule, 1, dueTaskType: "PAT.NO.SUCH.TYPE");
        var abandonedIsNotDeclared = RenewalReleaseTestData.Holding(Rights.FeeRule, 1, WithoutAbandoned());
        foreach (var (outcome, release, fires) in new[] { (NotPayable, committed, true), (Paid, none, true), (Abandoned, none, true), (Abandoned, abandonedIsNotDeclared, false) })
        {
            var world = await WithAsync((1, outcome));
            world.Stored.AddClaim(1);
            world.Stored.ReleaseRead = _ => release;

            (await SaidAsync(world)).Should().Equal(fires ? Of(Own.NoCompletionAction, 1, Reasons.ActionUnresolved) : [], "outcome {0}", outcome);
        }
    }

    private static CatalogSet WithoutAbandoned()
    {
        var documents = RenewalReleaseTestData.CatalogWithNotPayable().Documents.Select(d => new KeyValuePair<string, CatalogDocument>(d.CatalogId, d with
        {
            TaskTypes = [.. d.TaskTypes.Select(t => t with { CompletionOutcomes = [.. t.CompletionOutcomes.Select(o => o.CompletionActionCode == Rights.LapseAction ? o with { CompletionActionCode = null } : o)] })],
        })).ToList();
        return CatalogSet.Create(documents).Value ?? throw new InvalidOperationException("The test catalog did not load.");
    }

    [Fact(DisplayName = "405l: the reasons: a later period stands before all others; then a row that holds the key and is not verified, or is about another right; then a deletion by a person")]
    public async Task NoCompletionAction_Reasons()
    {
        async Task<World> WithClaim()
        {
            var world = await WithAsync((1, Paid));
            world.Stored.AddClaim(1);
            return world;
        }

        var unverified = await WithClaim();
        unverified.Stored.AddCompletion(1, isSealed: false);
        (await SaidAsync(unverified)).Should().Equal(Of(Own.NoCompletionAction, 1, Reasons.ActionNotVerified));

        var ofAnotherRight = await WithClaim();
        ofAnotherRight.Stored.AddCompletion(1, right: Rights.RightB, change: r => r[EngineEventColumns.IntentKey] = CompletionActionKey.For(Rights.RightA, Rights.PaidAction, 1));
        (await SaidAsync(ofAnotherRight)).Should().Equal(Of(Own.NoCompletionAction, 1, Reasons.ActionNotVerified));

        var deleted = await WithClaim();
        deleted.Stored.AddMark(1, CompletionActionKey.For(Rights.RightA, Rights.PaidAction, 1));
        (await SaidAsync(deleted)).Should().Equal(Of(Own.NoCompletionAction, 1, Reasons.DeletedByPerson));

        foreach (var world in new[] { unverified, deleted })
        {
            world.Stored.AddClaim(2);
            (await SaidAsync(world, 1)).Should().Equal(Of(Own.NoCompletionAction, 1, Reasons.LaterPeriodStands));
        }
    }

    [Theory(DisplayName = "405l must-not-fire: a completion Action that was kept when its source Action was deleted is the period's Action, with and without the claim; one that does not name its source is not")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AKeptCompletionAction_Counts(bool hasClaim)
    {
        foreach (var isKept in new[] { true, false })
        {
            var world = await WithAsync((1, Paid));
            if (hasClaim)
                world.Stored.AddClaim(1);
            else
                world.Stored.AddMark(1);
            world.Stored.AddCompletion(1, change: isKept ? null : r => r[EngineEventColumns.FieldProvenance] = null)[EngineEventColumns.SourceAction] = null; // emptied with the delete, after its seal

            (await SaidAsync(world)).Should().Equal(isKept ? [] : hasClaim ? Of(Own.NoCompletionAction, 1, Reasons.ActionNotVerified) : Of(Own.NoPeriodClaim, 1, Reasons.DeletedByPerson));
        }
    }

    [Fact(DisplayName = "405l must-not-fire: a period stated as closed by mistake waits for its true outcome, and no Action of the stated one is missed")]
    public async Task StatedAsAMistake_IsNotMissed()
    {
        var world = await WithAsync((1, PaidElsewhere));
        world.Stored.AddClaim(1);
        (await SaidAsync(world)).Should().Equal(Of(Own.NoCompletionAction, 1));

        world.Stored.Mistakes.State(world.Stored.Table(RowTable.Table).Values.Single());
        (await SaidAsync(world, 1)).Should().BeEmpty();
    }

    // ── 2: a period that is not recorded ──

    [Theory(DisplayName = "405l must-fire: a completion Action that says paid or not payable beside an open or held row is listed; it is gone once the row has the outcome")]
    [InlineData(null, false)]
    [InlineData(OnHold, false)]
    [InlineData(null, true)]
    public async Task PeriodNotRecorded_Fires(int? outcome, bool isNotPayable)
    {
        var world = await WithAsync((1, outcome));
        var type = isNotPayable ? Rights.NotPayableAction : Rights.PaidAction;
        world.Stored.AddClaim(1);
        world.Stored.AddRun(period: 2, action: world.Stored.AddCompletion(1, type).Id);

        (await SaidAsync(world)).Should().Equal(Of(Own.PeriodNotRecorded, 1));

        AddRow(world, 1, isNotPayable ? NotPayable : Paid);
        (await SaidAsync(world, 1)).Should().BeEmpty();
    }

    [Fact(DisplayName = "405l must-not-fire: the Action of an abandonment beside an open row, and any beside a closed right's, say nothing")]
    public async Task PeriodNotRecorded_AnotherActionOrAClosedRight()
    {
        var abandoned = await WithAsync((1, null));
        abandoned.Stored.AddRun(period: 2, action: abandoned.Stored.AddCompletion(1, Rights.LapseAction).Id);
        (await SaidAsync(abandoned)).Should().BeEmpty();

        var closed = await WithAsync((1, null));
        closed.Stored.AddRun(period: 2, action: closed.Stored.AddCompletion(1).Id);
        Close(closed);
        (await SaidAsync(closed)).Should().BeEmpty();
    }

    [Theory(DisplayName = "405l must-not-fire: a period whose Task was closed, through the engine or natively, keeps the comparison's code and gets no second one")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PeriodNotRecorded_TheComparisonSaysIt(bool throughTheEngine)
    {
        var world = await World.CreateAsync();
        RenewalCheckServiceWorld.Close((await world.World.AddPeriodAsync()).Due, throughTheEngine ? ContentCompletionOutcome.Completed : null);
        AddRow(world, 1);
        world.Stored.AddRun(period: 2, action: world.Stored.AddCompletion(1).Id);

        (await SaidAsync(world)).Should().BeEmpty();
        (await AllAsync(world)).Should().Contain(f => f.Code == Codes.NeedsConfirming && f.Period == 1);
    }

    [Fact(DisplayName = "405l: when the release of the completion Action does not say what the Action records, the period is listed with that reason")]
    public async Task PeriodNotRecorded_NotResolved()
    {
        var world = await WithAsync((1, null));
        world.Stored.AddRun(period: 2, action: world.Stored.AddCompletion(1).Id);
        world.Stored.ReleaseRead = _ => RenewalReleaseTestData.Holding(Rights.FeeRule, 2);

        (await SaidAsync(world)).Should().Equal(Of(Own.PeriodNotRecorded, 1, Reasons.ActionUnresolved));
    }

    // ── 3: a completion Action without a run ──

    [Fact(DisplayName = "405l must-fire: a completion Action with no run is listed by its id and shown only after a second pass, though its period's date is past; it is gone once a run is there")]
    public async Task WithoutRun_Fires()
    {
        var world = await World.CreateAsync();
        AddRow(world, 1, Paid, year: 2026);
        world.Stored.AddClaim(1);
        var action = world.Stored.AddCompletion(1).Id;

        (await SaidAsync(world)).Should().Equal(Of(Own.CompletionActionWithoutRun, 1));
        var first = (await AllAsync(world)).Single(f => f.Code == Own.CompletionActionWithoutRun);
        (first.RowId, first.DueDate, first.IsReadyToShow(Today(world))).Should().Be((action, null, false));
        await PassAsync(world, 1);
        (await AllAsync(world)).Single(f => f.Code == Own.CompletionActionWithoutRun).IsReadyToShow(Today(world)).Should().BeTrue();

        world.Stored.AddRun(period: 2, action: action);
        (await SaidAsync(world, 2)).Should().BeEmpty();
    }

    [Theory(DisplayName = "405l: any trusted run is a run, one in progress and one that failed too; a run a person wrote is none")]
    [InlineData(RulesRunStatus.Completed, false, false)]
    [InlineData(RulesRunStatus.InProgress, false, false)]
    [InlineData(RulesRunStatus.Failed, false, false)]
    [InlineData(RulesRunStatus.Completed, true, true)]
    public async Task WithoutRun_WhatIsARun(RulesRunStatus status, bool byAPerson, bool fires)
    {
        foreach (var outcome in new[] { Paid, NotPayable }) // a renewal rule answers the Action of a paid period, and none that of a not payable one
        {
            var world = await WithAsync((1, outcome));
            world.Stored.AddClaim(1);
            var action = world.Stored.AddCompletion(1, TypeOf(outcome)).Id;
            world.Stored.AddRun(period: 2, action: action, status: status, error: status == RulesRunStatus.Failed ? "x" : null, by: byAPerson ? Rights.Person : null);

            (await SaidAsync(world)).Any(f => f.Code == Own.CompletionActionWithoutRun).Should().Be(fires, "{0}", outcome);
        }
    }

    [Theory(DisplayName = "408b-2 must-fire: what a person left out of a completion Action is stored beside it and is no evaluation: with nothing else the Action is listed, and it is gone once a run is there")]
    [InlineData(Paid)]
    [InlineData(NotPayable)]
    public async Task WithoutRun_ATaskChoiceIsNoRun(int outcome)
    {
        var world = await WithAsync((1, outcome));
        world.Stored.AddClaim(1);
        var action = world.Stored.AddCompletion(1, TypeOf(outcome)).Id;
        world.Stored.AddTaskChoice(action, period: 2);

        (await SaidAsync(world)).Should().Equal(Of(Own.CompletionActionWithoutRun, 1));

        world.Stored.AddRun(period: 2, action: action);
        (await SaidAsync(world, 1)).Should().BeEmpty();
    }

    [Theory(DisplayName = "408b-2 must-not-fire: a stored choice of Tasks beside the Actions of a renewal period gives no finding of its own")]
    [InlineData(Paid)]
    [InlineData(NotPayable)]
    [InlineData(Abandoned)]
    public async Task ATaskChoice_BesideAPeriod_SaysNothing(int outcome)
    {
        var world = await WithAsync((1, outcome));
        world.Stored.AddAction();
        world.Stored.AddRun(period: 1);
        world.Stored.AddTaskChoice(Rights.Action, period: 1);
        world.Stored.AddClaim(1);
        var action = world.Stored.AddCompletion(1, TypeOf(outcome)).Id;
        world.Stored.AddRun(period: 2, action: action);
        world.Stored.AddTaskChoice(action, period: 2);

        (await SaidAsync(world)).Should().BeEmpty();
        (await world.Stored.RunsAsync(await world.Stored.RightAsync())).Known.Should().NotBeEmpty().And.OnlyHaveUniqueItems(r => r.ActionId);
    }

    [Fact(DisplayName = "408b-2 must-fire: beside a stored choice, a missing claim, a missing completion Action and a period that is not recorded are said as without it")]
    public async Task ATaskChoice_HidesNoFinding()
    {
        foreach (var (outcome, claim, completion, code) in new (int?, bool, bool, string)[]
                 { (Paid, false, true, Own.NoPeriodClaim), (Paid, true, false, Own.NoCompletionAction), (null, true, true, Own.PeriodNotRecorded) })
        {
            var world = await WithAsync((1, outcome));
            world.Stored.AddAction();
            world.Stored.AddRun(period: 1);
            world.Stored.AddTaskChoice(Rights.Action, period: 1);
            if (claim)
                world.Stored.AddClaim(1);
            if (completion)
            {
                var action = world.Stored.AddCompletion(1).Id;
                world.Stored.AddRun(period: 2, action: action);
                world.Stored.AddTaskChoice(action, period: 2);
            }

            (await SaidAsync(world)).Select(f => f.Code).Should().Equal([code], "outcome {0}, claim {1}, completion Action {2}", outcome, claim, completion);
        }
    }

    [Fact(DisplayName = "405l must-not-fire: a verified row that a run made from the Action proves the run, an unverified one does not; and a closed right is not asked")]
    public async Task WithoutRun_ProvedByARow()
    {
        foreach (var (isSealed, isClosed, fires) in new[] { (true, false, false), (false, false, true), (false, true, false) })
        {
            var world = await WithAsync((1, Paid));
            world.Stored.AddClaim(1);
            var action = world.Stored.AddCompletion(1).Id;
            world.Stored.AddClaim(2, action: action, isSealed: isSealed);
            if (isClosed)
                Close(world);

            (await SaidAsync(world)).Any(f => f.Code == Own.CompletionActionWithoutRun).Should().Be(fires, "sealed {0}, closed {1}", isSealed, isClosed);
        }
    }

    // ── 6: a failed run ──

    [Fact(DisplayName = "405l must-fire: the failed run of a period that is not the expected one, or that has no row, is listed with the run's code; a later run that applied the period clears it")]
    public async Task FailedRun_OfAPeriod()
    {
        var world = await WithAsync((1, null));
        world.Stored.AddClaim(1);
        world.Stored.AddAction();
        world.Stored.AddRun(period: 2, status: RulesRunStatus.Failed, error: "facts.unavailable");

        (await SaidAsync(world)).Should().Equal(Of(Own.RenewalRunFailed, 2, "facts.unavailable"));

        world.Stored.AddRun(period: 2, pass: "again", evaluatedAt: "2026-12-02T09:00:00Z");
        (await SaidAsync(world, 1)).Should().BeEmpty();
    }

    [Fact(DisplayName = "405l must-fire: the failed run of a right that otherwise agrees with its plan is found")]
    public async Task FailedRun_OfARightThatAgrees()
    {
        var world = await QuietAsync();
        world.Stored.AddAction(Other);
        world.Stored.AddRun(period: 3, action: Other, status: RulesRunStatus.Failed, error: "x");

        (await SaidAsync(world)).Should().Equal(Of(Own.RenewalRunFailed, 3, "x"));
        (await AllAsync(world)).Should().ContainSingle();
    }

    [Fact(DisplayName = "405l: an earlier run that applied the period does not clear a later one that failed")]
    public async Task FailedRun_AfterOneThatApplied()
    {
        var world = await WithAsync((1, null));
        world.Stored.AddClaim(1);
        world.Stored.AddAction();
        world.Stored.AddRun(period: 2);
        world.Stored.AddRun(period: 2, pass: "again", status: RulesRunStatus.Failed, error: "x", evaluatedAt: "2026-12-02T09:00:00Z");

        (await SaidAsync(world)).Should().Equal(Of(Own.RenewalRunFailed, 2, "x"));
    }

    [Theory(DisplayName = "405o: a check pass that was not current leaves the earlier failed run of its Action standing; a pass that ended well settles it")]
    [InlineData(EvaluateActionJobHandler.CheckPassNotCurrentCode, true)]
    [InlineData(null, false)]
    public async Task FailedRun_BeforeACheckPassThatAppliedNothing(string? code, bool isListed)
    {
        var world = await WithAsync((1, NotPayable));
        world.Stored.AddClaim(1);
        var action = world.Stored.AddCompletion(1, Rights.NotPayableAction).Id;
        world.Stored.AddRun(action: action, status: RulesRunStatus.Failed, error: "x", planned: false);
        world.Stored.AddRun(action: action, planned: false, pass: RenewalCheckPassKey.Of(1, 3, new string('0', 32), 1)!.ToString(), status: RulesRunStatus.CompletedWithDiagnostics,
            execution: new RunExecution(EvaluateActionJobHandler.NothingToExecute, code), evaluatedAt: "2026-12-02T09:00:00Z");

        (await SaidAsync(world)).Any(f => f.Code == Own.RenewalRunFailed && f.Reason == "x").Should().Be(isListed);
    }

    [Fact(DisplayName = "405l: the outcome of the period the run was for settles its failure; the outcome of the period whose completion Action started it does not")]
    public async Task FailedRun_WhoseOutcomeSettlesIt()
    {
        var world = await WithAsync((1, Paid));
        world.Stored.AddClaim(1);
        world.Stored.AddRun(period: 2, action: world.Stored.AddCompletion(1).Id, status: RulesRunStatus.Failed, error: "x", keepsPlan: true);
        await PassAsync(world);
        (await AllAsync(world)).Should().Contain(f => f.Period == 2 && f.Reason == "x", "period 1 is paid, and the run was for period 2");

        AddRow(world, 2, Paid, year: 2031);
        (await SaidAsync(world, 1)).Should().NotContain(f => f.Code == Own.RenewalRunFailed);
    }

    [Fact(DisplayName = "405l must-not-fire: the failed run of the expected period keeps the comparison's code and gets no second one")]
    public async Task FailedRun_TheComparisonSaysIt()
    {
        var world = await WithAsync((1, null));
        world.Stored.AddAction();
        world.Stored.AddRun(status: RulesRunStatus.Failed, error: "x");

        (await SaidAsync(world)).Should().BeEmpty();
        (await AllAsync(world)).Should().Contain(f => f.Code == Codes.RunNotApplied && f.Period == 1 && f.Reason == "x");
    }

    [Fact(DisplayName = "405l must-not-fire: the failed run of a completion Action that the comparison tells of the expected period gets no second code")]
    public async Task FailedRun_TheComparisonTellsOfTheAction()
    {
        var world = await WithAsync((1, Paid));
        world.Stored.AddClaim(1);
        world.Stored.AddRun(action: world.Stored.AddCompletion(1).Id, status: RulesRunStatus.Failed, error: "x", planned: false);

        (await SaidAsync(world)).Should().BeEmpty();
        (await AllAsync(world)).Should().ContainSingle(f => f.Code == Codes.RunNotApplied && f.Period == 2 && f.Reason == "x");
    }

    [Fact(DisplayName = "405l must-fire: a failed run whose period is not known is listed by its Action; only a later run of the same Action, or a later period that stands, clears it")]
    public async Task FailedRun_OfNoKnownPeriod()
    {
        async Task<(World World, Guid Action)> Failed()
        {
            var world = await WithAsync((1, NotPayable));
            world.Stored.AddClaim(1);
            var action = world.Stored.AddCompletion(1, Rights.NotPayableAction).Id;
            world.Stored.AddRun(action: action, status: RulesRunStatus.Failed, error: "x", planned: false);
            (await SaidAsync(world)).Should().Equal(Of(Own.RenewalRunFailed, null, "x"));
            (await AllAsync(world)).Single(f => f.Code == Own.RenewalRunFailed).Should().Match<RenewalFindingRow>(f => f.RowId == action && f.DueDate == null);
            return (world, action);
        }

        var (byOtherAction, _) = await Failed();
        byOtherAction.Stored.AddAction();
        byOtherAction.Stored.AddRun(period: 1, evaluatedAt: "2026-12-02T09:00:00Z");
        (await SaidAsync(byOtherAction, 1)).Should().Equal(Of(Own.RenewalRunFailed, null, "x"), "a run of another Action does not clear it");

        var (byItsOwn, own) = await Failed();
        byItsOwn.Stored.AddRun(action: own, planned: false, pass: "again", evaluatedAt: "2026-12-02T09:00:00Z");
        (await SaidAsync(byItsOwn, 1)).Should().BeEmpty();

        var (byALaterPeriod, _) = await Failed();
        byALaterPeriod.Stored.AddClaim(2);
        (await SaidAsync(byALaterPeriod, 1)).Should().BeEmpty();
    }

    [Fact(DisplayName = "405l must-not-fire: a failed run whose known plan has no renewal, one a person wrote, and any of a closed right say nothing")]
    public async Task FailedRun_NotOfARenewal()
    {
        var known = await WithAsync(); // no period of it stands
        known.Stored.AddAction(Other);
        known.Stored.AddRun(action: Other, status: RulesRunStatus.Failed, error: "x", renewals: false);
        (await known.Stored.RunsAsync(await known.Stored.RightAsync())).Known.Should().ContainSingle().Which.Should().Match<RenewalKnownRun>(r => r.HasPlan && r.Periods.Count == 0);
        (await SaidAsync(known)).Should().BeEmpty();

        foreach (var (byAPerson, isClosed) in new[] { (true, false), (false, true) })
        {
            var world = await WithAsync((1, null));
            world.Stored.AddAction();
            world.Stored.AddRun(period: 2, status: RulesRunStatus.Failed, error: "x", by: byAPerson ? Rights.Person : null);
            if (isClosed)
                Close(world);
            (await SaidAsync(world)).Should().BeEmpty();
        }
    }

    // ── 7: the office zone ──

    [Theory(DisplayName = "405l: an open, held or abandoned period without an office zone, or with one that is none, is listed; one with a zone, and one that is paid, is not")]
    [InlineData(null, null, Own.PeriodWithoutOfficeZone)]
    [InlineData(OnHold, null, Own.PeriodWithoutOfficeZone)]
    [InlineData(Abandoned, null, Own.PeriodWithoutOfficeZone)]
    [InlineData(null, "Nowhere/None", Own.PeriodOfficeZoneInvalid)]
    [InlineData(Abandoned, "Nowhere/None", Own.PeriodOfficeZoneInvalid)]
    [InlineData(null, Zone, null)]
    [InlineData(null, "Etc/GMT+12", null)]
    [InlineData(Paid, null, null)]
    [InlineData(Paid, "Nowhere/None", null)]
    public async Task OfficeZone(int? outcome, string? zone, string? code)
    {
        var world = await World.CreateAsync();
        AddRow(world, 1, outcome, zone);

        (await SaidAsync(world)).Where(f => f.Code is Own.PeriodWithoutOfficeZone or Own.PeriodOfficeZoneInvalid).Should().Equal(code is null ? [] : Of(code, 1));

        AddRow(world, 1, outcome);
        (await SaidAsync(world, 1)).Should().NotContain(f => f.Code == code);
    }

    [Fact(DisplayName = "405l must-not-fire: a rule that names no calendar, a row that names no rule and a closed right need no zone; a rule that is not running and has no claim says nothing")]
    public async Task OfficeZone_WhenNoneIsNeeded()
    {
        var world = await World.CreateAsync();
        var fee = world.Stored.Release.Content.Rules.First(r => r.Document.RuleKey == Rights.FeeRule).Document;
        var without = fee with { RuleKey = "TEST-NO-CALENDAR", Slot = "TEST-NO-CALENDAR", Scope = fee.Scope with { Offices = ["JP"] }, Cycle = fee.Cycle! with { Roll = new ParametersCycleRoll(ParametersCycleRollMode.None, null) } };
        var running = world.Stored.Release.Content;
        world.Release = CompiledRuleIndex.Build(world.Stored.Release.Key with { ContentHash = "sha256:" + new string('e', 64) }, new ReleaseBundleContent
        {
            ReleaseId = running.ReleaseId,
            VersionLabel = running.VersionLabel,
            Rules = [.. running.Rules, CompiledRule.Compile(without)],
            Calendars = running.Calendars,
            Parameters = running.Parameters,
            Catalog = running.Catalog,
            SignalMaps = running.SignalMaps,
        });
        AddRow(world, 1, zone: null, rule: without.RuleKey);
        (await SaidAsync(world)).Should().BeEmpty();

        AddRow(world, 1, zone: null, rule: null);
        (await SaidAsync(world, 1)).Should().BeEmpty();

        AddRow(world, 1, zone: null, version: "999");
        (await SaidAsync(world, 2)).Should().BeEmpty("no claim names a release that could say whether a zone is needed");

        AddRow(world, 1, zone: null);
        (await SaidAsync(world, 3)).Should().Equal(Of(Own.PeriodWithoutOfficeZone, 1));

        Close(world);
        (await SaidAsync(world, 4)).Should().BeEmpty();
    }

    /// <summary>A release that holds the fee rule in <paramref name="version"/>, with a calendar to roll by or with none.</summary>
    private static ReleaseContentRead Stamped(int version, bool namesACalendar)
    {
        var held = RenewalReleaseTestData.Holding(Rights.FeeRule, version);
        var document = held.Content!.Rules.Single().Document;
        if (!namesACalendar)
            document = document with { Cycle = document.Cycle! with { Roll = new ParametersCycleRoll(ParametersCycleRollMode.None, null) } };
        RenewalInputsReader.NamesACalendar(CompiledRule.Compile(document)).Should().Be(namesACalendar);
        return held with
        {
            Content = new ReleaseBundleContent
            {
                ReleaseId = held.Content.ReleaseId,
                VersionLabel = held.Content.VersionLabel,
                Rules = [CompiledRule.Compile(document)],
                Calendars = held.Content.Calendars,
                Parameters = held.Content.Parameters,
                Catalog = held.Content.Catalog,
                SignalMaps = held.Content.SignalMaps,
            },
        };
    }

    private static bool IsOfTheZone((string Code, int? Period, string? Reason) finding) => finding.Code is Own.PeriodWithoutOfficeZone or Own.PeriodOfficeZoneInvalid;

    [Theory(DisplayName = "405l: of a rule that the running release does not hold, the release the period's verified claim is stamped with says whether a zone is needed; with no such claim or rule nothing is said")]
    [InlineData(null, "names a calendar", true)]
    [InlineData(OnHold, "names a calendar", true)]
    [InlineData(Abandoned, "names a calendar", true)]
    [InlineData(null, "names none", false)]
    [InlineData(Abandoned, "names none", false)]
    [InlineData(null, "another version", false)]
    [InlineData(null, "no release", false)]
    [InlineData(null, "no claim", false)]
    [InlineData(Abandoned, "no claim", false)]
    [InlineData(null, "unverified claim", false)]
    public async Task OfficeZone_OfARuleThatIsNotRunning(int? outcome, string there, bool fires)
    {
        var world = await World.CreateAsync();
        AddRow(world, 1, outcome, zone: null, version: "7");
        if (there != "no claim")
            world.Stored.AddClaim(1, isSealed: there != "unverified claim");
        var stamped = there switch
        {
            "names none" => Stamped(7, namesACalendar: false),
            "another version" => Stamped(8, namesACalendar: true),
            "no release" => new ReleaseContentRead(ReleaseContentState.NotFound),
            _ => Stamped(7, namesACalendar: true),
        };
        var asked = new List<string>();
        world.Stored.ReleaseRead = id =>
        {
            asked.Add(id);
            return stamped;
        };

        (await SaidAsync(world)).Where(IsOfTheZone).Should().Equal(fires ? Of(Own.PeriodWithoutOfficeZone, 1) : []);
        if (fires)
            asked.Should().Equal(["2027.Q1-full-draft"], "the release of the claim, read once");
    }

    [Fact(DisplayName = "405l: the release of a claim is not read for a zone when the running release holds the row's rule")]
    public async Task OfficeZone_OfARunningRule_ReadsNoRelease()
    {
        var world = await World.CreateAsync();
        AddRow(world, 1, zone: null);
        world.Stored.AddClaim(1);
        world.Stored.ReleaseRead = _ => throw new InvalidOperationException("The release of the claim is not asked here.");

        (await SaidAsync(world)).Where(IsOfTheZone).Should().Equal(Of(Own.PeriodWithoutOfficeZone, 1));
    }

    [Fact(DisplayName = "405l: a release of a claim that is not ready yet is \"could not check\" for the zone too")]
    public async Task OfficeZone_APendingRelease_IsCouldNotCheck()
    {
        var world = await World.CreateAsync();
        AddRow(world, 1, zone: null, version: "7");
        world.Stored.AddClaim(1);
        world.Stored.ReleaseRead = _ => new ReleaseContentRead(ReleaseContentState.Pending);

        await world.TickAsync();

        var row = (await world.World.RowsAsync()).Slot(RenewalCheckServiceWorld.Key(null))!;
        (row?.State, row?.Reason).Should().Be((Own.CouldNotCheck, RenewalReadCodes.CompletionsUnavailable));
    }

    // ── A row that covers several periods ──

    [Fact(DisplayName = "405l: a paid block settles every period it covers: no failed run is said of one, and the period after it is still said")]
    public async Task ABlock_SettlesTheRunsOfItsPeriods()
    {
        var world = await World.CreateAsync();
        AddRow(world, 1);
        AddRow(world, 2, Paid, year: 2028, covered: 2);
        world.Stored.AddAction();
        foreach (var period in new[] { 2, 3, 4 })
            world.Stored.AddRun(period: period, pass: $"of-{period}", status: RulesRunStatus.Failed, error: "x");

        (await SaidAsync(world)).Where(f => f.Code == Own.RenewalRunFailed).Should().Equal(Of(Own.RenewalRunFailed, 4, "x"));
    }

    [Theory(DisplayName = "405l: a block stands after a period inside it, so a failed run of no known period that the period's completion Action started is not said; after its last period nothing stands")]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public async Task ABlock_StandsAfterAPeriodInsideIt(int completed, bool fires)
    {
        var world = await World.CreateAsync();
        AddRow(world, 1, Paid, covered: 3);
        var action = world.Stored.AddCompletion(completed, Rights.NotPayableAction).Id;
        world.Stored.AddRun(action: action, status: RulesRunStatus.Failed, error: "x", planned: false);

        (await SaidAsync(world)).Where(f => f.Code == Own.RenewalRunFailed).Should().Equal(fires ? Of(Own.RenewalRunFailed, null, "x") : []);
    }

    /// <summary>Periods 1 and 2 paid as one block, recorded at period 1 with its claim and completion Action.</summary>
    private static async Task<World> WithBlockAsync(int? outcome = Paid)
    {
        var world = await World.CreateAsync();
        AddRow(world, 1, outcome, covered: 2);
        world.Stored.AddClaim(1);
        if (outcome == Paid)
            world.Stored.AddRun(period: 3, action: world.Stored.AddCompletion(1).Id);
        return world;
    }

    [Theory(DisplayName = "405l: a row of a period inside a paid block misses neither a claim nor a completion Action; the period after the block does")]
    [InlineData(false, Own.NoPeriodClaim)]
    [InlineData(true, Own.NoCompletionAction)]
    public async Task ABlock_ItsPeriodsMissNothing(bool hasClaim, string code)
    {
        var world = await WithBlockAsync();
        AddRow(world, 2, Paid, year: 2028);
        if (hasClaim)
            world.Stored.AddClaim(2);

        (await SaidAsync(world)).Should().BeEmpty();

        AddRow(world, 3, Abandoned, year: 2029);
        if (hasClaim)
            world.Stored.AddClaim(3);
        (await SaidAsync(world, 1)).Should().Equal(Of(code, 3));
    }

    [Theory(DisplayName = "405l: an open row of a period inside a paid block is neither unrecorded nor without its zone; the period after the block is, and so is one inside a block that has not ended")]
    [InlineData(Paid, null, false)]
    [InlineData(Paid, "Nowhere/None", false)]
    [InlineData(null, null, true)]
    public async Task ABlock_SettlesItsOpenRows(int? outcomeOfTheBlock, string? zone, bool isSaid)
    {
        var world = await WithBlockAsync(outcomeOfTheBlock);
        AddRow(world, 2, zone: zone, year: 2028);
        world.Stored.AddRun(period: 3, action: world.Stored.AddCompletion(2).Id);
        string[] asked = [Own.PeriodNotRecorded, Own.PeriodWithoutOfficeZone, Own.PeriodOfficeZoneInvalid];

        (await SaidAsync(world)).Where(f => asked.Contains(f.Code) && f.Period == 2).Should().HaveCount(isSaid ? 2 : 0);

        AddRow(world, 3, zone: null, year: 2029);
        world.Stored.AddRun(period: 4, action: world.Stored.AddCompletion(3).Id);
        (await SaidAsync(world, 1)).Where(f => asked.Contains(f.Code) && f.Period == 3).Select(f => f.Code).Should().Equal(Own.PeriodNotRecorded, Own.PeriodWithoutOfficeZone);
    }

    // ── What cannot be read ──

    [Theory(DisplayName = "405l: a fault of any read of these is \"could not check\" with its code, never \"nothing found\", and the next pass finds what there is")]
    [InlineData("the Actions of the page", RenewalReadCodes.ActionsUnavailable)]
    [InlineData("the failed runs of the page", RenewalReadCodes.RunsUnavailable)]
    [InlineData("the runs of the right", RenewalReadCodes.RunsUnavailable)]
    [InlineData("the rows of a period", RenewalReadCodes.CompletionsUnavailable)]
    [InlineData("the mark of a period", RenewalReadCodes.CompletionsUnavailable)]
    [InlineData("the mark of an outcome", RenewalReadCodes.CompletionsUnavailable)]
    [InlineData("the holders of a key", RenewalReadCodes.CompletionsUnavailable)]
    [InlineData("the statements of a mistake", RenewalReadCodes.CompletionsUnavailable)]
    [InlineData("the release", RenewalReadCodes.CompletionsUnavailable)]
    [InlineData("the runs of an Action", RenewalReadCodes.CompletionsUnavailable)]
    public async Task AFault_IsCouldNotCheck(string of, string code)
    {
        // The last period of the series: nothing differs there, so only what is asked of its completion Action reads a run.
        var ofAnAction = of == "the runs of an Action";
        var world = ofAnAction ? await WithAsync((1, Paid), (2, Paid), (3, Paid)) : await WithAsync((1, Paid));
        if (of is not ("the rows of a period" or "the mark of a period"))
            world.Stored.AddClaim(ofAnAction ? 3 : 1);
        if (ofAnAction)
            world.Stored.AddCompletion(3);
        if (of is "the failed runs of the page" or "the runs of the right")
            world.Stored.AddRun(period: 2, action: world.Stored.AddCompletion(1).Id, status: RulesRunStatus.Failed, error: "x");
        var (rows, release, met) = (0, world.Stored.ReleaseRead, 0);
        world.Stored.Fault = q => Hits(q) && ++met > 0 ? new TimeoutException() : null;
        world.Stored.RowFault = (table, _) => of is "the mark of a period" or "the mark of an outcome" && table == RunRecorder.RunEntity && ++met > 0 ? new TimeoutException() : null;
        world.Stored.Mistakes.Fail = of == "the statements of a mistake";
        if (of == "the release")
            world.Stored.ReleaseRead = _ => new ReleaseContentRead(ReleaseContentState.Pending, null);

        await world.TickAsync();

        var row = (await world.World.RowsAsync()).Slot(RenewalCheckServiceWorld.Key(null))!;
        (row.State, row.Reason).Should().Be((Own.CouldNotCheck, code));
        (met > 0 || of is "the statements of a mistake" or "the release").Should().BeTrue();

        (world.Stored.Fault, world.Stored.RowFault, world.Stored.Mistakes.Fail, world.Stored.ReleaseRead) = (null, null, false, release);
        await PassAsync(world, 1);
        (await AllAsync(world)).Should().NotBeEmpty();

        bool Hits(QueryExpression query) => of switch
        {
            "the Actions of the page" => query.EntityName == EngineEventColumns.Table && query.Criteria.FilterOperator == LogicalOperator.Or,
            "the failed runs of the page" => Rights.AsksForFailedRuns(query),
            "the runs of the right" or "the runs of an Action" => Rights.ReadsRuns(query),
            "the rows of a period" => query.EntityName == EngineEventColumns.Table && Names(query, EngineEventColumns.MemberKey) && ++rows > 1,
            "the holders of a key" => query.EntityName == EngineEventColumns.Table && query.Criteria.Conditions.Any(c => c.AttributeName == EngineEventColumns.IntentKey && c.Operator == ConditionOperator.In),
            _ => false,
        };

        static bool Names(QueryExpression query, string column) =>
            query.Criteria.FilterOperator == LogicalOperator.And && (query.Criteria.Conditions.Any(c => c.AttributeName == column) || query.Criteria.Filters.Any(f => f.Conditions.Any(c => c.AttributeName == column)));
    }

    [Fact(DisplayName = "405l: a finding names codes, periods and ids only")]
    public async Task AFinding_HoldsNoText()
    {
        var world = await WithAsync((1, Paid), (2, null));
        AddRow(world, 2, zone: "secret-zone");
        world.Stored.AddCompletion(2, change: r => r["sprk_eventname"] = "secret-name");
        await PassAsync(world);

        (await AllAsync(world)).Should().NotBeEmpty();
        world.Table.Snapshot().Should().NotContain("secret");
        world.Log.Entries.Should().NotContain(e => e.Text.Contains("secret"));
    }
}
