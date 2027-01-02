using System.Globalization;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Events;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using Kind = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalStartKind;
using Rights = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckReaderWorld;
using World = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckServiceWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>Task 405o: the Action the renewal check may run, the attempts it finds, and the decision in the answer of the check.</summary>
public class RenewalStartActionsTests
{
    private static readonly DateTime Granted = new(2023, 8, 15);

    /// <summary>Period 1 is paid and period 2 is expected, with nothing of it stored.</summary>
    private static async Task<World> PaidAsync()
    {
        var world = await World.CreateAsync();
        world.Decides = true;
        world.Stored.AddRow(1, (int)IpFactCodes.OutcomePaid, due: World.DueDate.ToDateTimeUnspecified());
        world.StateItsRows();
        return world;
    }

    private static async Task<RenewalStartDecision?> DecisionAsync(World world) => (await world.RightAsync()).Slots.Single(s => s.Slot == world.Slot).Start;

    private static async Task<string> FingerprintAsync(World world) => world.Stored.FeeOf(await world.Stored.RightAsync()).Plan.Fingerprint!;

    /// <summary>An Action the engine recorded with a grant's type, of no period: no rule of the release makes one, but the seal says whose it is.</summary>
    private static Guid AddGrant(World world, DateTime date) => world.Stored.AddCompletion(1, Rights.GrantCode, change: r =>
    {
        r[EngineEventColumns.IntentKey] = Rights.KeyOf(Guid.NewGuid(), "none");
        r[EngineEventColumns.BaseDate] = date;
    }).Id;

    /// <summary>IP's own Action at its computed id. The slot's rule answers it, and the right's filing type names it.</summary>
    private static Entity IpAction(Guid right, string type, DateTime date, Guid? id = null) => new(EngineEventColumns.Table, id ?? IpCreatingActionWriter.ActionIdOf(right, IpCreatingTrigger.Created, type))
    {
        [EngineEventRegardingLock.TypeCodeColumn] = type,
        [EngineEventRegardingLock.RightColumn] = new EntityReference(IpRenewalPeriodWriter.RightTable, right),
        [EngineEventColumns.BaseDate] = date,
        [EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Completed),
    };

    private static void NameFilingType(World world, string creatingCode, DateTime filed)
    {
        var type = Guid.NewGuid();
        world.Stored.Table("sprk_ipfilingtype_ref")[type] = new Entity("sprk_ipfilingtype_ref", type) { ["sprk_creatingactioncode"] = creatingCode };
        var right = world.Stored.Table(IpRenewalPeriodWriter.RightTable)[Rights.RightA];
        right["sprk_filingtypeid"] = new EntityReference("sprk_ipfilingtype_ref", type);
        right["sprk_filingdate"] = filed;
    }

    /// <summary>The release with the renewal rule started by <paramref name="type"/>.</summary>
    private static CompiledRuleIndex Answering(CompiledRuleIndex release, string type)
    {
        var rule = release.Content.Rules.First(r => r.Document.RuleKey == Rights.FeeRule).Document;
        return CompiledRuleIndex.Build(release.Key, new ReleaseBundleContent
        {
            ReleaseId = release.Content.ReleaseId,
            VersionLabel = release.Content.VersionLabel,
            Calendars = release.Content.Calendars,
            Parameters = release.Content.Parameters,
            Catalog = release.Content.Catalog,
            SignalMaps = release.Content.SignalMaps,
            Rules = [CompiledRule.Compile(rule with { Match = rule.Match with { Trigger = new ActionTypeTrigger(type) } })],
        });
    }

    // ── The usable Action ──

    [Fact(DisplayName = "405o: a sealed completion Action of the right with no run is evaluated")]
    public async Task ACompletionAction()
    {
        var world = await PaidAsync();
        var action = world.Stored.AddCompletion(1).Id;

        (await DecisionAsync(world)).Should().Be(new RenewalStartDecision(Kind.Evaluate) { ActionId = action, PassKey = "evaluate" });
    }

    [Theory(DisplayName = "405o: an Action is usable only when this application made it, its seal is verified, it is about this right and a rule of the slot answers it")]
    [InlineData("none")]
    [InlineData("by a person")]
    [InlineData("no seal")]
    [InlineData("changed")]
    [InlineData("another right")]
    [InlineData("another type")]
    [InlineData("right inactive")]
    public async Task NoUsableAction(string what)
    {
        var world = await PaidAsync();
        switch (what)
        {
            case "by a person":
                world.Stored.AddAction();
                break;
            case "no seal":
                world.Stored.AddCompletion(1, isSealed: false);
                break;
            case "changed":
                world.Stored.AddCompletion(1)[EngineEventColumns.BaseDate] = new DateTime(2027, 1, 16);
                break;
            case "another right":
                world.Stored.AddCompletion(1, right: Rights.RightB);
                break;
            case "another type":
                world.Stored.AddCompletion(1, "COMPLETION.SOMETHING_ELSE");
                break;
            case "right inactive":
                world.Stored.AddCompletion(1);
                world.Stored.AddRight(Rights.RightA, state: 1);
                break;
        }

        (await DecisionAsync(world)).Should().Be(new RenewalStartDecision(Kind.Show, RenewalStartCodes.NoUsableAction));
    }

    [Theory(DisplayName = "405o: an inactive Action with an inactive run is an Action with a run")]
    [InlineData(true, Kind.CheckPass)]
    [InlineData(false, Kind.Evaluate)]
    internal async Task InactiveRows(bool withRun, RenewalStartKind expected)
    {
        var world = await PaidAsync();
        var action = world.Stored.AddCompletion(1, change: r => r[EventStateColumns.StateCode] = new OptionSetValue(1)).Id;
        if (withRun)
            world.Stored.Table(RunRecorder.RunEntity)[world.Stored.AddRun(action: action, renewals: false)]["statecode"] = new OptionSetValue(1);

        (await DecisionAsync(world))!.Should().Match<RenewalStartDecision>(d => d.Kind == expected && d.ActionId == action);
    }

    [Theory(DisplayName = "405o: an Action that records a milestone is usable only while its date is the stored one")]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task AMilestone(int daysOff, bool usable)
    {
        var world = await PaidAsync();
        var action = AddGrant(world, Granted.AddDays(daysOff));

        (await DecisionAsync(world)).Should().Be(usable
            ? new RenewalStartDecision(Kind.Evaluate) { ActionId = action, PassKey = "evaluate" }
            : new RenewalStartDecision(Kind.Show, RenewalStartCodes.NoUsableAction));
    }

    [Fact(DisplayName = "405o: of two Actions that record the milestone nobody can say which one is meant, and a person is shown")]
    public async Task TwoMilestones()
    {
        var world = await PaidAsync();
        var first = AddGrant(world, Granted);
        (await DecisionAsync(world))!.ActionId.Should().Be(first);

        AddGrant(world, Granted);
        (await DecisionAsync(world)).Should().Be(new RenewalStartDecision(Kind.Show, RenewalStartCodes.SeveralActions));
    }

    // ── The sealed right ──

    /// <summary>What is found when the rows of the right's Actions are as <paramref name="change"/> leaves them: for a completion Action, and for one that records the milestone.</summary>
    private static async Task<RenewalUsableAction[]> WithRowsAsync(Action<Entity>? change)
    {
        var (completed, _, _) = await SeriesAsync(1);
        var (begun, _, _) = await SeriesAsync(0);
        return [await FoundAsync(completed, 2, rows: change), await FoundAsync(begun, 1, rows: change)];
    }

    private static async Task GivesNoActionAsync(Action<Entity> change)
    {
        (await WithRowsAsync(null)).Should().OnlyContain(f => f.ActionId != null, "the same Actions are used when their sealed right is the right that is checked");
        (await WithRowsAsync(change)).Should().OnlyContain(f => f == new RenewalUsableAction(null, null, null, RenewalStartCodes.NoUsableAction, false));
    }

    [Fact(DisplayName = "405o: an Action whose sealed right is another right is not given back, though its other link names the right that is checked")]
    public Task TheSealedRightDiffers() => GivesNoActionAsync(row =>
    {
        row[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, Rights.RightB);
        row[EngineEventRegardingLock.RightColumn] = new EntityReference(EngineEventColumns.EngineRightTable, Rights.RightA);
        row.Sealed();
    });

    [Fact(DisplayName = "405o: an Action whose seal holds no right is not given back, though its other link names the right that is checked")]
    public Task TheSealedRightIsMissing() => GivesNoActionAsync(row =>
    {
        row.Attributes.Remove(EngineEventColumns.EngineRight);
        row[EngineEventRegardingLock.RightColumn] = new EntityReference(EngineEventColumns.EngineRightTable, Rights.RightA);
        row.Sealed();
    });

    [Theory(DisplayName = "405o: an Action whose sealed right cannot be read is not given back, though its other link names the right that is checked, or its id is one of IP's own for that right")]
    [InlineData(false)]
    [InlineData(true)]
    public Task TheSealedRightCannotBeRead(bool atAnIdOfIp) => GivesNoActionAsync(row =>
    {
        if (atAnIdOfIp)
        {
            row.Attributes.Remove(EngineEventColumns.Table + "id");
            row.Id = IpCreatingActionWriter.ActionIdOf(Rights.RightA, IpCreatingTrigger.Created, IpCreatingActionBaseDate.FilingCode);
        }

        row[EngineEventRegardingLock.RightColumn] = new EntityReference(EngineEventColumns.EngineRightTable, Rights.RightA);
        row.Sealed();
        row[EngineEventColumns.EngineRight] = Rights.RightA.ToString("D");
    });

    // ── A period that ended before the expected one ──

    /// <summary>A series that a grant started, of which <paramref name="ended"/> periods are paid: each with its claim and its completion Action, made as the engine makes them.</summary>
    private static async Task<(World World, Guid Grant, Guid[] Completions)> SeriesAsync(int ended)
    {
        var world = await World.CreateAsync();
        world.Decides = true;
        var grant = AddGrant(world, Granted);
        var actions = new List<Guid> { grant };
        for (var period = 1; period <= ended; period++)
        {
            AddEnded(world, period);
            world.Stored.AddClaim(period, action: actions[^1]);
            actions.Add(world.Stored.AddCompletion(period, source: actions[^1]).Id);
        }

        world.StateItsRows();
        return (world, grant, [.. actions.Skip(1)]);
    }

    /// <summary>A paid period's row; with a rule it is one the engine raised.</summary>
    private static Entity AddEnded(World world, int period, string? rule = Rights.FeeRule, int? covered = null) => world.Stored.AddRow(
        period, (int)IpFactCodes.OutcomePaid, due: World.DueDate.PlusYears(4 * (period - 1)).ToDateTimeUnspecified(), covered: covered, change: r =>
        {
            r[IpRenewalPeriodWriter.RuleRefColumn] = rule;
            r[IpRenewalPeriodWriter.RuleVersionColumn] = rule is null ? null : "1";
        });

    private static Entity RowOf(World world, int period) =>
        world.Stored.Table(IpRenewalPeriodWriter.Table).Values.Single(r => r.GetAttributeValue<int>(IpRenewalPeriodWriter.PeriodColumn) == period);

    /// <summary>The usable Action for <paramref name="period"/>, whatever the plan expects, from the reads the check makes.</summary>
    private static async Task<RenewalUsableAction> FoundAsync(World world, int period, Func<RenewalCheckRight, RenewalCheckRight>? change = null, Action<Entity>? rows = null)
    {
        var right = await world.Stored.RightAsync();
        right = change?.Invoke(right) ?? right;
        var runs = await world.Stored.RunsAsync(right);
        var completions = await world.Stored.CompletionsAsync(right, runs);
        foreach (var row in runs.ActionRows)
            rows?.Invoke(row);
        var expected = new ExpectedRenewalResult
        {
            Slot = world.Slot,
            Status = ExpectedRenewalStatus.Planned,
            Code = ExpectedRenewalCodes.Planned,
            Period = period,
            RuleKey = Rights.FeeRule,
            BaseDate = LocalDate.FromDateTime(Granted),
        };
        return await world.Stored.StartActions().FindAsync(right, expected, completions, runs.ActionRows, world.Stored.Release, await world.Stored.SealAsync(), default);
    }

    private static string KeyOf(int period, string type = Rights.PaidAction) => CompletionActionKey.For(Rights.RightA, type, period);

    [Theory(DisplayName = "405o: with every completion Action there, the one of the latest ended period is evaluated, never an earlier one or the milestone's")]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task TheLatestCompletionAction(int expected)
    {
        var (world, _, completions) = await SeriesAsync(expected - 1);

        (await FoundAsync(world, expected)).ActionId.Should().Be(completions[^1]);

        // The rule of this release has three periods.
        if (expected <= 3)
            (await DecisionAsync(world)).Should().Be(new RenewalStartDecision(Kind.Evaluate) { ActionId = completions[^1], PassKey = "evaluate" });
    }

    [Fact(DisplayName = "405o: the failed run of the latest completion Action is sent again when its inputs are today's")]
    public async Task ItsFailedRun()
    {
        var (world, _, completions) = await SeriesAsync(2);
        var fee = world.Stored.FeeOf(await world.Stored.RightAsync()).Plan;
        fee.Expected.Period.Should().Be(3);
        world.Stored.AddRun(period: 3, action: completions[1], status: RulesRunStatus.Failed, error: EvaluateActionJobHandler.RunFaultCode, inputs: new RenewalInputs(
            RenewalInputsFingerprint.TextFormat, RenewalInputsFingerprint.PlannerNumber, Rights.PaidAction, "2027-01-15", Rights.RightA, null,
            [new RenewalPeriodInput(fee.Expected.RuleKey!, world.Slot, 3, fee.Fingerprint!)]));

        (await DecisionAsync(world)).Should().Be(new RenewalStartDecision(Kind.Resend) { ActionId = completions[1], PassKey = "evaluate", Resent = 1 });
    }

    [Theory(DisplayName = "405o: when the latest ended period has no completion Action that can be used, a person is shown and no other Action of the right takes its place")]
    [InlineData("deleted by a person", RenewalOwnCodes.NoCompletionAction)]
    [InlineData("not recorded", RenewalOwnCodes.NoCompletionAction)]
    [InlineData("changed after the seal", RenewalOwnCodes.NoCompletionAction)]
    [InlineData("the outcome is another one now", RenewalOwnCodes.NoCompletionAction)]
    [InlineData("no claim", RenewalOwnCodes.NoPeriodClaim)]
    [InlineData("stated as a mistake", RenewalStartCodes.NoUsableAction)]
    [InlineData("a type no rule answers", RenewalStartCodes.NoUsableAction)]
    [InlineData("without a date", RenewalStartCodes.NoUsableAction)]
    public async Task NoOtherActionTakesItsPlace(string what, string code)
    {
        var (world, _, completions) = await SeriesAsync(2);
        var row = RowOf(world, 2);
        if (what == "changed after the seal")
            world.Stored.Events[completions[1]][EngineEventColumns.BaseDate] = new DateTime(2027, 1, 16);
        else if (what == "no claim")
            world.Stored.Events.Remove(world.Stored.Events.Values.Single(r => r.GetAttributeValue<string>(EngineEventColumns.MemberKey) == CycleMemberKeys.Of(2)).Id);
        else if (what != "the outcome is another one now")
            world.Stored.Events.Remove(completions[1]);

        switch (what)
        {
            case "deleted by a person":
                world.Stored.AddMark(2, KeyOf(2), completions[0]);
                break;
            case "stated as a mistake":
                row[IpRenewalPeriodWriter.OutcomeColumn] = new OptionSetValue((int)IpFactCodes.OutcomePaidOtherChannel);
                world.Stored.Mistakes.State(row);
                break;
            case "the outcome is another one now":
            case "a type no rule answers":
                row[IpRenewalPeriodWriter.OutcomeColumn] = new OptionSetValue((int)IpRenewalDecisionRules.OutcomeNotPayable);
                world.StateItsRows();
                if (what == "a type no rule answers")
                    world.Stored.AddCompletion(2, Rights.NotPayableAction, source: completions[0]);
                break;
            case "without a date":
                world.Stored.AddCompletion(2, source: completions[0], change: r => r.Attributes.Remove(EngineEventColumns.BaseDate));
                break;
        }

        (await DecisionAsync(world)).Should().Be(new RenewalStartDecision(Kind.Show, code));
    }

    [Theory(DisplayName = "405o: periods that were recorded with the right and that the engine never raised leave the Action that records the milestone")]
    [InlineData(1)]
    [InlineData(2)]
    public async Task RecordedPeriods(int recorded)
    {
        var world = await World.CreateAsync();
        world.Decides = true;
        var grant = AddGrant(world, Granted);
        for (var period = 1; period <= recorded; period++)
            AddEnded(world, period, rule: null);
        world.StateItsRows();

        (await DecisionAsync(world)).Should().Be(new RenewalStartDecision(Kind.Evaluate) { ActionId = grant, PassKey = "evaluate" });

        // The engine raised the last one, and what it has of it is not there.
        AddEnded(world, recorded);
        (await DecisionAsync(world)).Should().Be(new RenewalStartDecision(Kind.Show, RenewalOwnCodes.NoPeriodClaim));
    }

    [Theory(DisplayName = "405o: a completion Action of the expected period or of a later one is not used for it, and neither is one whose period is not known")]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(null)]
    public async Task OfNoEarlierPeriod(int? period)
    {
        void Add(World to) => to.Stored.AddCompletion(period ?? 1, change: r => r[EngineEventColumns.IntentKey] = period is { } known ? KeyOf(known) : Rights.KeyOf(Guid.NewGuid(), "none"));
        var (world, _, completions) = await SeriesAsync(1);
        Add(world);
        (await FoundAsync(world, 2)).ActionId.Should().Be(completions[0]);

        var recorded = await PaidAsync();
        Add(recorded);
        (await FoundAsync(recorded, 2)).Should().Be(new RenewalUsableAction(null, Code: RenewalStartCodes.NoUsableAction));
        var grant = AddGrant(recorded, Granted);
        (await FoundAsync(recorded, 2)).ActionId.Should().Be(grant);
    }

    [Fact(DisplayName = "405o: an Action of the milestone's rule that records no milestone is not used where no period has ended")]
    public async Task NoMilestone()
    {
        var world = await World.CreateAsync();
        world.Stored.AddCompletion(1, change: r => r[EngineEventColumns.IntentKey] = Rights.KeyOf(Guid.NewGuid(), "none"));
        var right = await world.Stored.RightAsync();

        var found = await world.Stored.StartActions().FindAsync(
            right,
            new ExpectedRenewalResult { Slot = world.Slot, Status = ExpectedRenewalStatus.Planned, Code = ExpectedRenewalCodes.Planned, Period = 1, RuleKey = Rights.FeeRule },
            new RenewalCheckCompletions(), (await world.Stored.RunsAsync(right)).ActionRows, Answering(world.Stored.Release, Rights.PaidAction), await world.Stored.SealAsync(), default);

        found.Should().Be(new RenewalUsableAction(null, Code: RenewalStartCodes.NoUsableAction));
    }

    [Theory(DisplayName = "405o: a period that the engine raised decides by its row alone or by its claim alone, and without its completion Action a person is shown")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RaisedByOneOfTheTwo(bool byItsRow)
    {
        var (world, _, completions) = await SeriesAsync(2);
        world.Stored.Events.Remove(completions[1]);
        if (byItsRow)
        {
            // The next period stands, so nothing is found of this one.
            world.Stored.Events.Remove(world.Stored.Events.Values.Single(r => r.GetAttributeValue<string>(EngineEventColumns.MemberKey) == CycleMemberKeys.Of(2)).Id);
            world.Stored.AddClaim(3);
        }
        else
        {
            world.Stored.Table(IpRenewalPeriodWriter.Table).Remove(RowOf(world, 2).Id);
            world.StateItsRows();
        }

        (await FoundAsync(world, 3)).Should().Be(new RenewalUsableAction(null, Code: RenewalStartCodes.NoUsableAction));
    }

    [Theory(DisplayName = "405o: only the periods of the slot are looked at; one whose rule the release does not place in a slot is looked at too")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task TwoSlots(bool ofAnotherSlot, bool withClaim)
    {
        var (world, _, completions) = await SeriesAsync(1);
        var rule = ofAnotherSlot
            ? world.Stored.Release.Content.Rules.First(r => r.Document.RuleType == RuleType.CycleSchedule && r.Document.Slot != world.Slot).Document.RuleKey
            : "A-RULE-OF-NO-RELEASE";
        void Stamped(Entity row) => row[EngineEventColumns.RuleKey] = rule;
        AddEnded(world, 2, rule);
        if (withClaim)
        {
            world.Stored.AddClaim(2, change: r =>
            {
                Stamped(r);
                r[EngineEventColumns.IntentKey] = IntentId.Compute(Rights.Action.ToString("D"), RenewalWorld.RuleOf(rule, 1), IntentKind.RaiseRenewal, CycleMemberKeys.Of(2));
            });
        }

        world.Stored.AddCompletion(2, change: Stamped);
        world.StateItsRows();

        // What is found of the period is about the other slot as well.
        var found = await FoundAsync(world, 3);
        (found.ActionId, found.Code).Should().Be(ofAnotherSlot ? (completions[0], null) : (null, RenewalOwnCodes.NoCompletionAction));
    }

    [Theory(DisplayName = "405o: of two completion Actions of the period the one that was not corrected is used; when the records do not tell, a person is shown, and when they cannot be read it waits")]
    [InlineData("settled", null)]
    [InlineData("not settled", RenewalStartCodes.SeveralActions)]
    [InlineData("not trusted", RenewalStartCodes.SeveralActions)]
    [InlineData("settled, and one Action has a rule no release holds", RenewalStartCodes.SeveralActions)]
    [InlineData("not read", RenewalStartCodes.ReadUnavailable)]
    public async Task ACorrectedOne(string records, string? code)
    {
        var (world, _, completions) = await SeriesAsync(2);
        world.Stored.AddCompletion(2, Rights.NotPayableAction, source: completions[0], change: r =>
        {
            if (records.StartsWith("settled,", StringComparison.Ordinal))
                r[EngineEventColumns.RuleKey] = "A-RULE-OF-NO-RELEASE";
        });
        if (records != "not settled")
        {
            var row = RowOf(world, 2);
            var record = world.Stored.Mistakes.Settle(row, world.Stored.Mistakes.State(row, IpRenewalDecisionKey.OutcomeNotPayable), IpRenewalDecisionKey.OutcomePaid);
            if (records == "not trusted")
                world.Stored.Mistakes.Untrust(record);
        }

        world.Stored.Mistakes.Fail = records == "not read";

        var found = await FoundAsync(world, 3);
        found.ActionId.Should().Be(code is null ? completions[1] : null);
        (found.Code, found.IsFault).Should().Be((code, records == "not read"));
    }

    [Fact(DisplayName = "405o: a completion Action that was corrected is not used, though it is the only one of its period")]
    public async Task TheOnlyOneIsCorrected()
    {
        var (world, _, _) = await SeriesAsync(2);
        var row = RowOf(world, 2);
        world.Stored.Mistakes.Settle(row, world.Stored.Mistakes.State(row), IpRenewalDecisionKey.OutcomeNotPayable);
        row[IpRenewalPeriodWriter.OutcomeColumn] = new OptionSetValue((int)IpFactCodes.OutcomePaid);

        (await FoundAsync(world, 3)).Should().Be(new RenewalUsableAction(null, Code: RenewalStartCodes.NoUsableAction));
    }

    [Fact(DisplayName = "405o: a period inside a payment for several periods is not looked at, a raised one that has not ended stops the start, and one a reinstatement left behind does not count")]
    public async Task PeriodsThatAreNotTheLatestEnded()
    {
        var (world, grant, completions) = await SeriesAsync(2);
        AddEnded(world, 1, covered: 2);
        world.StateItsRows();
        (await FoundAsync(world, 3)).ActionId.Should().Be(completions[0]);

        AddEnded(world, 1);
        AddEnded(world, 2).Attributes.Remove(IpRenewalPeriodWriter.OutcomeColumn);
        world.StateItsRows();
        (await FoundAsync(world, 3)).Should().Be(new RenewalUsableAction(null, Code: RenewalStartCodes.NoUsableAction));

        (await FoundAsync(world, 3, right => right with { SkippedThroughPeriod = 2 })).ActionId.Should().Be(grant);
    }

    [Theory(DisplayName = "405o: IP's creating Action is usable at an id computed from the right, on the right's date and with its filing type's code")]
    [InlineData("own", true)]
    [InlineData("other id", false)]
    [InlineData("other date", false)]
    [InlineData("other code", false)]
    [InlineData("by a person", false)]
    public async Task IpsOwnAction(string what, bool usable)
    {
        var filed = new DateTime(2021, 3, 9);
        var world = await World.CreateAsync();
        NameFilingType(world, what == "other code" ? IpCreatingActionBaseDate.NationalPhaseEntryCode : IpCreatingActionBaseDate.FilingCode, what == "other date" ? filed.AddDays(1) : filed);
        var row = world.Stored.Put(IpAction(Rights.RightA, IpCreatingActionBaseDate.FilingCode, filed, what == "other id" ? Guid.NewGuid() : null), what == "by a person" ? Rights.Person : null);
        var found = await FoundOfFilingAsync(world, row);

        (found.ActionId, found.Code).Should().Be(usable ? (row.Id, null) : (null, RenewalStartCodes.NoUsableAction));
    }

    /// <summary>What is found for period 1 among <paramref name="rows"/> when the renewal rule starts from the filing.</summary>
    private static async Task<RenewalUsableAction> FoundOfFilingAsync(World world, params Entity[] rows) => await world.Stored.StartActions().FindAsync(
        await world.Stored.RightAsync(),
        new ExpectedRenewalResult { Slot = world.Slot, Status = ExpectedRenewalStatus.Planned, Code = ExpectedRenewalCodes.Planned, Period = 1, RuleKey = Rights.FeeRule },
        new RenewalCheckCompletions(), rows, Answering(world.Stored.Release, IpCreatingActionBaseDate.FilingCode), await world.Stored.SealAsync(), default);

    // ── The status of the Action ──

    private static void SetStatus(Entity row, int status) => row[EventStateColumns.StatusCode] = new OptionSetValue(status);

    /// <summary>The one Action of <paramref name="kind"/> that could be run, as <paramref name="change"/> leaves its row, and what the check finds.</summary>
    private static async Task<(Guid Action, RenewalUsableAction Found)> OfKindAsync(string kind, Action<Entity> change)
    {
        if (kind == "IP's own")
        {
            var filed = new DateTime(2021, 3, 9);
            var world = await World.CreateAsync();
            NameFilingType(world, IpCreatingActionBaseDate.FilingCode, filed);
            var row = IpAction(Rights.RightA, IpCreatingActionBaseDate.FilingCode, filed);
            change(row);
            world.Stored.Put(row);
            return (row.Id, await FoundOfFilingAsync(world, row));
        }

        var ended = kind == "completion" ? 1 : 0;
        var (series, grant, completions) = await SeriesAsync(ended);
        var action = ended == 1 ? completions[0] : grant;
        change(series.Stored.Events[action]);
        return (action, await FoundAsync(series, ended + 1));
    }

    [Theory(DisplayName = "405o: a cancelled or transferred Action, or one with a status that is not listed, is not usable")]
    [InlineData("completion", EventStatusCode.Cancelled)]
    [InlineData("completion", EventStatusCode.Transferred)]
    [InlineData("completion", 7)]
    [InlineData("completion", 659490099)]
    [InlineData("milestone", EventStatusCode.Cancelled)]
    [InlineData("milestone", EventStatusCode.Transferred)]
    [InlineData("milestone", 7)]
    [InlineData("milestone", 659490099)]
    [InlineData("IP's own", EventStatusCode.Cancelled)]
    [InlineData("IP's own", EventStatusCode.Transferred)]
    [InlineData("IP's own", 7)]
    [InlineData("IP's own", 659490099)]
    public async Task AStatusThatIsNotUsed(string kind, int status)
    {
        var (_, found) = await OfKindAsync(kind, row => SetStatus(row, status));

        found.Should().Be(new RenewalUsableAction(null, Code: RenewalStartCodes.NoUsableAction));
    }

    [Theory(DisplayName = "405o: a completed Action is used, active or inactive, and so is one with any other listed status but Cancelled and Transferred")]
    [InlineData("completion")]
    [InlineData("milestone")]
    [InlineData("IP's own")]
    public async Task AStatusThatIsUsed(string kind)
    {
        (int Status, int State)[] stored =
        [
            (EventStatusCode.Completed, EventStatusCode.StateInactive),
            .. EventStatusCode.All.Where(s => s.Value is not (EventStatusCode.Cancelled or EventStatusCode.Transferred)).Select(s => (s.Value, s.State)),
        ];
        foreach (var (status, state) in stored)
        {
            var (action, found) = await OfKindAsync(kind, row =>
            {
                SetStatus(row, status);
                row[EventStateColumns.StateCode] = new OptionSetValue(state);
            });

            found.ActionId.Should().Be(action, "status {0} with state {1}", status, state);
        }
    }

    [Fact(DisplayName = "405o: every listed status is one an Action may be run with, or is named here as refused")]
    public void EveryStatusIsDecided() => EventStatusCode.All.Select(s => s.Value).Should().BeEquivalentTo(
        [.. RenewalStartActions.StatusesThatMayBeRun, EventStatusCode.Cancelled, EventStatusCode.Transferred],
        "a new status is refused until somebody decides about it");

    [Theory(DisplayName = "405o: an Action read without its status is a read that is not whole")]
    [InlineData("completion")]
    [InlineData("milestone")]
    [InlineData("IP's own")]
    public async Task AStatusThatIsNotRead(string kind)
    {
        var (_, found) = await OfKindAsync(kind, row => row.Attributes.Remove(EventStateColumns.StatusCode));

        found.Should().Be(new RenewalUsableAction(null, Code: RenewalStartCodes.ReadUnavailable, IsFault: true));
    }

    [Theory(DisplayName = "405o: when the deciding period's completion Action is cancelled or transferred a person is shown, and no older Action takes its place")]
    [InlineData(EventStatusCode.Cancelled)]
    [InlineData(EventStatusCode.Transferred)]
    public async Task TheDecidingOneIsNotUsed(int status)
    {
        var (world, _, completions) = await SeriesAsync(2);
        SetStatus(world.Stored.Events[completions[1]], status);

        (await DecisionAsync(world)).Should().Be(new RenewalStartDecision(Kind.Show, RenewalStartCodes.NoUsableAction));
    }

    /// <summary>A second completion Action of period 2, with nothing recorded that says which of the two stands.</summary>
    private static async Task<(World World, Guid First, Guid Second)> TwoOfThePeriodAsync(string type)
    {
        var (world, _, completions) = await SeriesAsync(2);
        var second = world.Stored.AddCompletion(2, type, source: completions[0]).Id;
        return (world, completions[1], second);
    }

    [Theory(DisplayName = "405o: beside a cancelled Action of the same period the usable one is used")]
    [InlineData(Rights.PaidAction, false)]
    [InlineData(Rights.PaidAction, true)]
    [InlineData(Rights.NotPayableAction, false)]
    public async Task ACancelledOneOfThePeriod(string type, bool isFirstCancelled)
    {
        var (world, first, second) = await TwoOfThePeriodAsync(type);
        (await FoundAsync(world, 3)).Code.Should().Be(RenewalStartCodes.SeveralActions);

        SetStatus(world.Stored.Events[isFirstCancelled ? first : second], EventStatusCode.Cancelled);

        (await FoundAsync(world, 3)).ActionId.Should().Be(isFirstCancelled ? second : first);
    }

    [Theory(DisplayName = "405o: cancelled Actions of the period are not counted as several, and one whose type no rule answers does not stand in for them")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task NoUsableOneOfThePeriod(bool isFirstCancelled, bool isSecondCancelled)
    {
        var (world, first, second) = await TwoOfThePeriodAsync(Rights.NotPayableAction);
        if (isFirstCancelled)
            SetStatus(world.Stored.Events[first], EventStatusCode.Cancelled);
        if (isSecondCancelled)
            SetStatus(world.Stored.Events[second], EventStatusCode.Cancelled);

        (await FoundAsync(world, 3)).Should().Be(new RenewalUsableAction(null, Code: RenewalStartCodes.NoUsableAction));
    }

    [Fact(DisplayName = "405o: another Action of the period read without its status makes the read not whole")]
    public async Task AnotherOfThePeriodWithoutItsStatus()
    {
        var (world, _, second) = await TwoOfThePeriodAsync(Rights.NotPayableAction);
        world.Stored.Events[second].Attributes.Remove(EventStateColumns.StatusCode);

        (await FoundAsync(world, 3)).Should().Be(new RenewalUsableAction(null, Code: RenewalStartCodes.ReadUnavailable, IsFault: true));
    }

    [Theory(DisplayName = "405o: beside a cancelled Action of the same milestone the usable one is used, and several counts the usable ones")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACancelledOneOfTheMilestone(bool isFirstCancelled)
    {
        var world = await PaidAsync();
        var first = AddGrant(world, Granted);
        var second = AddGrant(world, Granted);
        SetStatus(world.Stored.Events[isFirstCancelled ? first : second], EventStatusCode.Cancelled);

        (await DecisionAsync(world))!.ActionId.Should().Be(isFirstCancelled ? second : first);

        AddGrant(world, Granted);
        (await DecisionAsync(world)).Should().Be(new RenewalStartDecision(Kind.Show, RenewalStartCodes.SeveralActions));
    }

    // ── The attempts ──

    [Fact(DisplayName = "405o: a passing refusal gets the next number after the runs found at the computed ids of attempts 1 to 9, read once")]
    public async Task TheNextAttempt()
    {
        var world = await PaidAsync();
        var action = world.Stored.AddCompletion(1).Id;
        var fingerprint = await FingerprintAsync(world);
        string Pass(int attempt) => RenewalCheckPassKey.Of(RenewalInputsFingerprint.PlannerNumber, 2, fingerprint, attempt)!.ToString();
        world.Stored.AddRun(period: 2, action: action, intents: ("row", "Refused", IpRenewalPeriodRules.BusyCode, null));
        (await DecisionAsync(world)).Should().Be(new RenewalStartDecision(Kind.CheckPass) { ActionId = action, PassKey = Pass(1) });

        world.Stored.AddRun(action: action, pass: Pass(1), planned: false, status: RulesRunStatus.CompletedWithDiagnostics, evaluatedAt: "2026-12-02T09:00:00Z",
            execution: new RunExecution(EvaluateActionJobHandler.NothingToExecute, EvaluateActionJobHandler.CheckPassNotCurrentCode));
        world.Stored.Queries.Clear();
        (await DecisionAsync(world))!.PassKey.Should().Be(Pass(2));
        world.Stored.RunReads.Count(q => q.Criteria.Conditions.Any(c => c.AttributeName == RunRecorder.RunEntity + "id")).Should().Be(1);
    }

    [Theory(DisplayName = "405o: a check pass that failed because the right's family was not known is no real attempt; one that a person changed, or that failed for another reason, is one")]
    [InlineData(IpRenewalPeriodRules.FamilyUnknownCode, false, true)]
    [InlineData(EvaluateActionJobHandler.FamilyUnreadableCode, false, true)]
    [InlineData(IpRenewalPeriodRules.FamilyUnknownCode, true, false)]
    [InlineData(IpRenewalPeriodRules.UnavailableCode, false, false)]
    public async Task APassThatEndedForTheFamily(string code, bool byAPerson, bool isNotReal)
    {
        var world = await PaidAsync();
        var action = world.Stored.AddCompletion(1).Id;
        var fingerprint = await FingerprintAsync(world);
        world.Stored.AddRun(action: action, pass: RenewalCheckPassKey.Of(RenewalInputsFingerprint.PlannerNumber, 2, fingerprint, 2)!.ToString(), planned: false,
            status: RulesRunStatus.Failed, error: code, by: byAPerson ? Rights.Person : null);

        (await world.Stored.StartActions().ReadAttemptsAsync(action, Rights.RightA, 2, fingerprint, default))
            .Should().ContainSingle().Which.Should().Be(new RenewalAttemptRun(2, IsTrusted: !byAPerson, isNotReal));
    }

    [Theory(DisplayName = "405o: a run at an attempt's id without the code, or one that is not trusted, is not taken for one that applied nothing")]
    [InlineData(false, false, 1)]
    [InlineData(true, false, 0)]
    [InlineData(true, true, 1)]
    public async Task AttemptsAsTheyAreStored(bool withCode, bool byAPerson, int real)
    {
        var world = await PaidAsync();
        var action = world.Stored.AddCompletion(1).Id;
        var fingerprint = await FingerprintAsync(world);
        world.Stored.AddRun(action: action, pass: RenewalCheckPassKey.Of(RenewalInputsFingerprint.PlannerNumber, 2, fingerprint, 3)!.ToString(), planned: false,
            status: RulesRunStatus.CompletedWithDiagnostics, by: byAPerson ? Rights.Person : null,
            execution: new RunExecution(EvaluateActionJobHandler.NothingToExecute, withCode ? EvaluateActionJobHandler.CheckPassNotCurrentCode : null));

        var found = await world.Stored.StartActions().ReadAttemptsAsync(action, Rights.RightA, 2, fingerprint, default);

        found.Should().ContainSingle().Which.Should().Be(new RenewalAttemptRun(3, IsTrusted: !byAPerson, IsNotReal: real == 0));
        if (byAPerson)
            (await DecisionAsync(world)).Should().Be(new RenewalStartDecision(Kind.Show, RunRecorder.TamperedCode));
    }

    // ── What the reads say ──

    [Theory(DisplayName = "405o: a read that does not answer makes the slot wait with its code, and what was recorded of the right stands")]
    [InlineData("right")]
    [InlineData("attempts")]
    public async Task AReadThatFaults(string which)
    {
        var world = await PaidAsync();
        world.Stored.AddCompletion(1);
        if (which == "right")
            world.Stored.RowFault = (table, _) => table == IpRenewalPeriodWriter.RightTable ? new TimeoutException() : null;
        else
            world.Stored.Fault = q => q.EntityName == RunRecorder.RunEntity && q.Criteria.Conditions.Any(c => c.AttributeName == RunRecorder.RunEntity + "id") ? new TimeoutException() : null;

        var right = await world.RightAsync();

        right.Code.Should().BeNull();
        right.Slots.Single(s => s.Slot == world.Slot).Should().Match<RenewalSlotResult>(s => s.ToStart && s.Start == new RenewalStartDecision(Kind.Wait, RenewalStartCodes.ReadUnavailable));
    }

    [Theory(DisplayName = "405o: an open item of a settled period is shown as not needed; a closed one is not")]
    [InlineData(EventStatusCode.Open, true)]
    [InlineData(EventStatusCode.Completed, false)]
    public async Task AHeldItemOfASettledPeriod(int status, bool isShown)
    {
        var world = await PaidAsync();
        world.Stored.AddCompletion(1);
        world.Stored.AddTask("period:1/due", change: r =>
        {
            r.Attributes.Remove(EngineEventRegardingLock.TypeCodeColumn);
            r[EventStateColumns.StatusCode] = new OptionSetValue(status);
        });

        (await DecisionAsync(world))!.Beside.Should().Be(isShown ? RenewalItemCodes.NotNeeded : null);
    }

    [Fact(DisplayName = "405o: an item of a slot that nothing is expected of is shown as not needed only when the answer about the right as a whole could be made")]
    public async Task AHeldItemOfASlotNothingIsExpectedOf()
    {
        async Task<RenewalStartDecision?> OfOffice(FactValue office, ExpectedRenewalStatus status)
        {
            var world = await World.CreateAsync();
            world.Decides = true;
            world.Stored.AddTask("period:1/due", change: r => r.Attributes.Remove(EngineEventRegardingLock.TypeCodeColumn));
            await world.RightAsync();

            world.Stored.Facts[Rights.RightA]["asset.office.st3Code"] = office;
            var whole = (await world.Stored.RightAsync()).Slots.Should().ContainSingle().Which.Plan.Expected;
            (whole.Slot, whole.Status).Should().Be((null, status));
            return (await world.RightAsync(TimeSpan.FromDays(1))).Slots.Single(s => s.Slot == world.Slot).Start;
        }

        (await OfOffice(FactValue.Null, ExpectedRenewalStatus.CouldNotPlan)).Should().Be(RenewalStartDecision.None);
        (await OfOffice(FactValue.OfText("ZZ"), ExpectedRenewalStatus.NothingDue)).Should().Be(new RenewalStartDecision(Kind.Show, RenewalItemCodes.NotNeeded));
    }

    // ── A stored choice of Tasks beside the runs ──

    [Theory(DisplayName = "405o: a stored choice of the Tasks a person left out is this application's own: beside it the decision is the one without it")]
    [InlineData(true, Kind.CheckPass)]
    [InlineData(false, Kind.Evaluate)]
    internal async Task ATaskChoiceBesideAnAction(bool withRun, RenewalStartKind expected)
    {
        var world = await PaidAsync();
        var action = world.Stored.AddCompletion(1).Id;
        if (withRun)
            world.Stored.AddRun(period: 2, action: action, intents: ("row", "Refused", IpRenewalPeriodRules.BusyCode, null));
        var without = await DecisionAsync(world);
        without!.Kind.Should().Be(expected);

        await world.Stored.AddWrittenTaskChoiceAsync(action);

        (await DecisionAsync(world)).Should().Be(without);
        var runs = await world.Stored.RunsAsync(await world.Stored.RightAsync());
        runs.OfActions[action].Should().Be(new RenewalActionRuns(withRun ? 2 : 1, HasUntrusted: false), "the choice row is among the rows that were read");
        runs.Known.Should().HaveCount(withRun ? 1 : 0, "a choice is no evaluation");
    }

    [Theory(DisplayName = "405o: a stored choice that somebody else changed, that is marked or that is at another id is not this application's own, and a person is shown")]
    [InlineData("changed by a person")]
    [InlineData("marked")]
    [InlineData("another id")]
    public async Task ATaskChoiceThatIsNotTrusted(string what)
    {
        var world = await PaidAsync();
        var action = world.Stored.AddCompletion(1).Id;
        world.Stored.AddRun(period: 2, action: action, intents: ("row", "Refused", IpRenewalPeriodRules.BusyCode, null));
        var row = await world.Stored.AddWrittenTaskChoiceAsync(action);
        switch (what)
        {
            case "changed by a person":
                row["modifiedby"] = new EntityReference("systemuser", Rights.Person);
                break;
            case "marked":
                var state = RulesRunState.TryParse(row.GetAttributeValue<string>(RunRecorder.ResultColumn))!;
                (state.Status, state.ErrorCode) = (RulesRunStatus.Failed, RunRecorder.TamperedCode);
                row[RunRecorder.ResultColumn] = state.Serialize();
                break;
            case "another id":
                world.Stored.Table(RunRecorder.RunEntity).Remove(row.Id);
                row.Id = Guid.NewGuid();
                world.Stored.Table(RunRecorder.RunEntity)[row.Id] = row;
                break;
        }

        (await DecisionAsync(world)).Should().Be(new RenewalStartDecision(Kind.Show, RunRecorder.TamperedCode));
    }

    // ── An item of a slot that is not expected ──

    private static readonly RenewalStartDecision ItemNotNeeded = new(Kind.Show, RenewalItemCodes.NotNeeded);

    /// <summary>The pending item of a period: the row of a due Task that has no type yet.</summary>
    private static Entity AddHeldItem(World world, int period, string? rule = null, Guid? id = null) => world.Stored.AddTask($"period:{period}/due", change: r =>
    {
        r.Attributes.Remove(EngineEventRegardingLock.TypeCodeColumn);
        r[EngineEventColumns.RuleKey] = rule ?? Rights.FeeRule;
        r.Id = id ?? r.Id;
    });

    private static async Task<World> DecidingAsync()
    {
        var world = await World.CreateAsync();
        world.Decides = true;
        return world;
    }

    [Theory(DisplayName = "405o: an item of a slot that is no longer expected is shown as not needed on the first check; its slot is asked once, with a row that says nothing is due")]
    [InlineData("asset.office.st3Code", "ZZ", ExpectedRenewalCodes.NoRule)]
    [InlineData("asset.ipType", "TRADEMARK", RenewalServiceReasons.SlotNotExpected)]
    public async Task AHeldItemOnTheFirstCheck(string fact, string value, string reason)
    {
        var world = await DecidingAsync();
        AddHeldItem(world, 1);
        AddHeldItem(world, 2);
        world.Stored.Facts[Rights.RightA][fact] = FactValue.OfText(value);

        foreach (var day in new[] { 0, 1 })
        {
            var right = await world.RightAsync(TimeSpan.FromDays(day));

            right.Slots.Where(s => s.Slot == world.Slot).Should().ContainSingle().Which.Should().Match<RenewalSlotResult>(s =>
                s.State == RenewalCheckCodes.NothingDue && s.Reason == reason && s.Period == null && !s.ToStart && s.Start == ItemNotNeeded);
            right.Findings.Select(f => (f.Row.Code, f.Row.Period, f.Row.Reason)).Should()
                .BeEquivalentTo([(RenewalOwnCodes.StartNeedsPerson, (int?)1, RenewalItemCodes.NotNeeded), (RenewalOwnCodes.StartNeedsPerson, 2, RenewalItemCodes.NotNeeded)]);
        }

        (await world.RowsAsync()).Slot(World.Key(world.Slot)).Should().Match<RenewalSlotRow>(r =>
            r.State == RenewalCheckCodes.NothingDue && r.Reason == reason && r.ExpectedPeriod == null && r.DueDate == null && r.LastTaskId == null && r.Fingerprint == null);
    }

    [Fact(DisplayName = "405o: the slots that only items are held for are asked after today's and the remembered ones, in ordinal order")]
    public async Task TheSlotsOfHeldItems_AreInOrder()
    {
        const string Reissue = "US-PAT-MAINT-FEE-REISSUE";
        var world = await DecidingAsync();
        AddHeldItem(world, 1, Reissue, Guid.Parse("405a0000-0000-4000-8000-000000000001"));
        AddHeldItem(world, 2, id: Guid.Parse("405a0000-0000-4000-8000-000000000002"));
        world.Stored.Facts[Rights.RightA]["asset.office.st3Code"] = FactValue.OfText("ZZ");

        var right = await world.RightAsync();

        right.Slots.Select(s => s.Slot).Should().Equal(world.Slot, world.Stored.SlotOf(Reissue), null);
        right.Slots.Take(2).Should().OnlyContain(s => s.Start == ItemNotNeeded);
    }

    [Fact(DisplayName = "405o: an item of a slot that is remembered and no longer expected gives one record of the slot")]
    public async Task AHeldItemOfARememberedSlot()
    {
        var world = await DecidingAsync();
        AddHeldItem(world, 1);
        (await world.RightAsync()).Code.Should().BeNull();
        (await world.RowsAsync()).Slot(World.Key(world.Slot)).Should().NotBeNull("the slot is to be a remembered one on the next check");
        world.Stored.Facts[Rights.RightA]["asset.office.st3Code"] = FactValue.OfText("ZZ");

        var right = await world.RightAsync(TimeSpan.FromDays(1));

        right.Slots.Where(s => s.Slot == world.Slot).Should().ContainSingle().Which.Start.Should().Be(ItemNotNeeded);
    }

    [Fact(DisplayName = "405o: an item of a slot that is expected gives no further record of it")]
    public async Task AHeldItemOfAnExpectedSlot()
    {
        var without = (await (await DecidingAsync()).RightAsync()).Slots.Select(s => s.Slot).ToList();
        var world = await DecidingAsync();
        AddHeldItem(world, 1);

        var right = await world.RightAsync();

        right.Slots.Select(s => s.Slot).Should().Equal(without).And.Contain(world.Slot).And.OnlyHaveUniqueItems();
    }

    [Fact(DisplayName = "405o: for a right that could not be planned a held item changes no decision, finding or count")]
    public async Task AHeldItemOfARightThatCouldNotBePlanned()
    {
        async Task<RenewalPageResult> OfAsync(bool held)
        {
            var world = await DecidingAsync();
            if (held)
                AddHeldItem(world, 1);
            world.Stored.Facts[Rights.RightA]["asset.office.st3Code"] = FactValue.Null;
            return await world.PassAsync();
        }

        var without = await OfAsync(held: false);
        var with = await OfAsync(held: true);

        with.Rights.Single().Slots.Should().OnlyContain(s => s.Start == RenewalStartDecision.None);
        with.Counts.Should().Be(without.Counts);
        with.Rights.Single().Findings.Select(f => (f.Row.Code, f.Row.Key.Slot, f.Row.Period))
            .Should().Equal(without.Rights.Single().Findings.Select(f => (f.Row.Code, f.Row.Key.Slot, f.Row.Period))).And.NotBeEmpty();
    }

    [Theory(DisplayName = "405o: a Task in the slot of a held item is compared in that slot: the findings and counts are those without the item, with one more that the item is not needed, and the slot has its own row")]
    [InlineData("asset.office.st3Code", "ZZ")]
    [InlineData("asset.ipType", "TRADEMARK")]
    public async Task AHeldItemBesideATask(string fact, string value)
    {
        async Task<(RenewalPageResult Page, RenewalCheckRows Rows, string Slot)> OfAsync(bool held)
        {
            var world = await DecidingAsync();
            world.Stored.AddTask("period:1/grace", change: r => r.Id = Guid.Parse("405a0000-0000-4000-8000-000000000003"));
            if (held)
                AddHeldItem(world, 1);
            world.Stored.Facts[Rights.RightA][fact] = FactValue.OfText(value);
            var page = await world.PassAsync();
            return (page, await world.RowsAsync(), world.Slot);
        }

        var without = await OfAsync(held: false);
        var with = await OfAsync(held: true);

        (string, string?, int?) item = (RenewalOwnCodes.StartNeedsPerson, with.Slot, 1);
        with.Page.Counts.Should().Be(without.Page.Counts with { ToShow = without.Page.Counts.ToShow + 1 });
        without.Page.Rights.Single().Findings.Should().NotBeEmpty();
        with.Page.Rights.Single().Findings.Select(f => (f.Row.Code, f.Row.Key.Slot, f.Row.Period))
            .Should().BeEquivalentTo([.. without.Page.Rights.Single().Findings.Select(f => (f.Row.Code, f.Row.Key.Slot, f.Row.Period)), item]);
        without.Rows.Slot(World.Key(without.Slot)).Should().BeNull();
        with.Rows.Slot(World.Key(with.Slot)).Should().NotBeNull();
        (with.Rows.Slot(World.Key(null)) is not null).Should().Be(value == "ZZ", "with no answer about the right as a whole, no Task is left for a record of it");
        without.Rows.Slot(World.Key(null)).Should().NotBeNull();
    }

    // ── What the stored runs say ──

    [Theory(DisplayName = "405o: why a raise was left alone reaches the decision and changes nothing of what the comparison is told; a part of another period, or a Task, says nothing")]
    [InlineData("row", ExecutorCodes.RenewalSuperseded, true)]
    [InlineData("row", ExecutorCodes.PeriodOutcomeUnknown, true)]
    [InlineData("row", ExecutorCodes.NotInThisPass, false)]
    [InlineData("row", null, false)]
    [InlineData("due", ExecutorCodes.RenewalSuperseded, false)]
    public async Task ARaiseThatWasLeftAlone(string part, string? code, bool isTold)
    {
        var world = await PaidAsync();
        var action = world.Stored.AddCompletion(1).Id;
        world.Stored.AddRun(period: 2, action: action, intents: (part, nameof(IntentState.NotChosen), code, null));

        var runs = await world.Stored.RunsAsync(await world.Stored.RightAsync());
        runs.Runs.Should().ContainSingle().Which.Periods[(world.Slot, 2)].Should().Match<RenewalRunPeriod>(p => p.NotRaised == (isTold ? code : null) && p.RefusalCode == null);
        runs.RunOf(world.Slot, 2)!.RefusalCode.Should().BeNull();
        runs.Known.Should().ContainSingle().Which.Periods[(world.Slot, 2)].Should().BeTrue();

        var slot = (await world.RightAsync()).Slots.Single(s => s.Slot == world.Slot);
        slot.State.Should().Be(RenewalCheckCodes.Start);
        if (code == ExecutorCodes.RenewalSuperseded && isTold)
            slot.Start!.Should().Match<RenewalStartDecision>(d => d.Kind == Kind.CheckPass && d.ActionId == action);
        else
            slot.Start.Should().Be(new RenewalStartDecision(Kind.Show, isTold ? code : RenewalStartCodes.RunCompleted));
    }

    [Fact(DisplayName = "405o: a period whose Task was never made gets a check pass when its run had other inputs than today's; one whose Task was made and is gone is shown")]
    public async Task ATaskIsNotThere()
    {
        var world = await World.CreateAsync();
        world.Decides = true;
        var grant = AddGrant(world, Granted);
        var run = world.AddRunOf(await world.AddPeriodAsync(without: RenewalMembers.Due), action: grant);

        (await DecisionAsync(world)).Should().Be(new RenewalStartDecision(Kind.CheckPass)
        {
            ActionId = grant,
            PassKey = RenewalCheckPassKey.Of(RenewalInputsFingerprint.PlannerNumber, 1, await FingerprintAsync(world), 1)!.ToString(),
            Mark = RenewalStartDecision.MarkOf(run),
        });

        world.Stored.AddRun(action: grant, intents: [("row", "Applied", null, null), ("due", "Applied", null, Guid.NewGuid())]);
        (await DecisionAsync(world)).Should().Be(new RenewalStartDecision(Kind.Show, RenewalCheckCodes.Deleted));
    }

    [Fact(DisplayName = "405o: an open row with another due date does not stop the check pass after a failed run with other inputs")]
    public async Task TheOpenRowHasAnotherDate()
    {
        var world = await World.CreateAsync();
        world.Decides = true;
        var grant = AddGrant(world, Granted);
        world.AddOpenRow();
        world.Stored.AddRow(1, due: World.DueDate.PlusDays(7).ToDateTimeUnspecified());
        world.Stored.AddRun(action: grant, status: RulesRunStatus.Failed, error: IpRenewalPeriodRules.BusyCode);

        (await DecisionAsync(world))!.Should().Match<RenewalStartDecision>(d => d.Kind == Kind.CheckPass && d.ActionId == grant);
    }

    [Theory(DisplayName = "405o: what was refused of a period reaches the decision beside an item that waits, and the comparison is told what it was told")]
    [InlineData(nameof(IntentState.AwaitingConfirmation), null, nameof(IntentState.AwaitingConfirmation))]
    [InlineData(nameof(IntentState.ReviewItem), ExecutorCodes.HeldItemUpdated, ExecutorCodes.HeldItemUpdated)]
    public async Task APartWasRefusedBesideAnItem(string state, string? code, string told)
    {
        async Task<(RenewalRunPeriod Period, RenewalStartDecision? Start)> Of(params (string, string, string?, Guid?)[] parts)
        {
            var world = await PaidAsync();
            var action = world.Stored.AddCompletion(1).Id;
            world.Stored.AddTask("period:2/instruction", change: r => r.Attributes.Remove(EngineEventRegardingLock.TypeCodeColumn));
            var fee = world.Stored.FeeOf(await world.Stored.RightAsync()).Plan;
            world.Stored.AddRun(period: 2, action: action, intents: parts, inputs: new RenewalInputs(
                RenewalInputsFingerprint.TextFormat, RenewalInputsFingerprint.PlannerNumber, Rights.PaidAction, "2027-01-15", Rights.RightA, null,
                [new RenewalPeriodInput(fee.Expected.RuleKey!, world.Slot, 2, fee.Fingerprint!)]));
            var runs = await world.Stored.RunsAsync(await world.Stored.RightAsync());
            return (runs.Runs.Single().Periods[(world.Slot, 2)], await DecisionAsync(world));
        }

        var waits = await Of(("instruction", state, code, null));
        (waits.Period.RefusalCode, waits.Period.Refused).Should().Be((told, null));
        waits.Start.Should().Be(RenewalStartDecision.None);

        var refused = await Of(("instruction", state, code, null), ("due", nameof(IntentState.Refused), ExecutorCodes.SealRefused, null));
        (refused.Period.RefusalCode, refused.Period.Refused).Should().Be((told, ExecutorCodes.SealRefused));
        refused.Start.Should().Be(new RenewalStartDecision(Kind.Show, ExecutorCodes.SealRefused));
    }

    // ── Where it is decided ──

    [Fact(DisplayName = "405o: a tick that decides nothing has no decision in its answer and reads nothing more; a right where nothing is missing needs no read either")]
    public async Task NothingIsReadForIt()
    {
        async Task<(RenewalStartDecision? Decision, int Reads)> Passed(World world)
        {
            var reads = 0;
            world.Stored.RowFault = (table, _) =>
            {
                reads += table == IpRenewalPeriodWriter.RightTable ? 1 : 0;
                return null;
            };
            world.Stored.Queries.Clear();
            var decision = await DecisionAsync(world);
            return (decision, reads + world.Stored.RunReads.Count(q => q.Criteria.Conditions.Any(c => c.AttributeName == RunRecorder.RunEntity + "id")));
        }

        var off = await PaidAsync();
        off.Stored.AddCompletion(1);
        off.Decides = false;
        (await Passed(off)).Should().Be(((RenewalStartDecision?)null, 0));
        off.Decides = true;
        (await Passed(off)).Reads.Should().Be(2);

        var quiet = await World.CreateAsync();
        quiet.AddRunOf(await quiet.AddPeriodAsync());
        quiet.Decides = true;
        (await Passed(quiet)).Should().Be((RenewalStartDecision.None, 0));
    }

    [Theory(DisplayName = "405o: only a tick that raises, with the switch of the renewals on, decides, and starts what it decided; it logs the counts by kind")]
    [InlineData("Off", true, null)]
    [InlineData("ReportOnly", true, false)]
    [InlineData("Raise", false, false)]
    [InlineData("Raise", true, true)]
    public async Task TheTickDecides(string mode, bool switchIsOn, bool? decides)
    {
        var world = await RenewalCheckJobWorld.CreateAsync();
        world.Options.Mode = mode;
        world.Finding.Renewals.Enabled = switchIsOn;
        var grant = AddGrant(world.World, Granted);

        if (decides is null)
            (await world.TickAsync()).Code.Should().Be(RenewalTickCodes.Off);
        else
            await world.PassAsync();

        var lines = world.Log.Entries.Select(e => e.Text).Where(t => t.Contains("slots by decision", StringComparison.Ordinal)).ToList();
        if (decides is { } decided)
            lines[0].Should().Contain(decided ? "Evaluate=1, Resend=0, CheckPass=0, Wait=0, Show=1, Started=0, evaluations started: Evaluate=1," : "slots by decision: not decided");
        else
            (lines.Count, world.Calls).Should().Be((0, 0), "a tick that is off reads nothing");
        lines.Should().NotContain(t => t.Contains(grant.ToString("D", CultureInfo.InvariantCulture)));

        // An evaluation is started by a job on the queue, and by nothing else.
        world.Submitted.Should().HaveCount(decides == true ? 1 : 0);
    }
}
