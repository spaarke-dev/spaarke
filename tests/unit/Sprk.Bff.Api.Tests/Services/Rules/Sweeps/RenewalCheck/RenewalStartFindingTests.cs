using System.Reflection;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Sprk.Bff.Api.Services.Events;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Services.SystemAlerts;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckStarterTests;
using Column = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckColumns;
using Kind = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalStartKind;
using Rights = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckReaderWorld;
using Start = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalStartCodes;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// spaarke-rules-engine-r1 task 405o: what a person has to decide about a start is a finding (<see cref="RenewalOwnCodes.StartNeedsPerson"/>) and a line on the right's finding Task, through
/// passes of the real job.
/// </summary>
public sealed class RenewalStartFindingTests
{
    /// <summary>The codes of a decision that a person is told of.</summary>
    private static readonly string[] Shown =
    [
        Start.NoUsableAction, Start.SeveralActions, Start.AttemptsUsed, Start.TooManyRuns, Start.RunCompleted, Start.PlannedAgain, Start.NoPassKey, Start.TaskChoiceNotTrusted,
        Start.RunLastWriteUnknown, Start.ReadUnavailable, Start.StandingKept, Start.StandingNotTold, Start.OpenWorkNotTold,
    ];

    /// <summary>The codes of what passes by itself, so that nobody is told.</summary>
    private static readonly string[] PassesByItself =
        [Start.RunInProgress, Start.PassInProgress, Start.TriedToday, Start.EarlierPeriodFirst, Start.TaskChoiceWaiting, Start.FamilyUnknown];

    [Fact(DisplayName = "405o: of each code of a decision it is known here whether a person is told of it, or it passes by itself")]
    public void EachCodeIsOneOfTheTwo()
    {
        var all = typeof(RenewalStartCodes).GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToList();

        all.Should().HaveCountGreaterThan(10).And.BeEquivalentTo([.. Shown, .. PassesByItself]);
    }

    public static TheoryData<string> OfEachShownCode => new([.. Shown, RunRecorder.TamperedCode, EvaluateActionJobHandler.PlanLostCode, ExecutorCodes.HeldItemNotUpdated]);

    [Theory(DisplayName = "405o: a decision that a person is told of is one finding about the expected period, with its code as the reason")]
    [MemberData(nameof(OfEachShownCode))]
    public void EachShownCode(string code)
    {
        var decision = new RenewalStartDecision(code == Start.ReadUnavailable ? Kind.Wait : Kind.Show, code);

        Of(decision).Should().Equal((2, code));
    }

    public static TheoryData<string> OfEachPassingCode => new([.. PassesByItself, ExecutorCodes.RenewalInputsUnavailable]);

    [Theory(DisplayName = "405o: a decision that waits for something that passes by itself is no finding")]
    [MemberData(nameof(OfEachPassingCode))]
    public void EachPassingCode(string code) => Of(new RenewalStartDecision(Kind.Wait, code)).Should().BeEmpty();

    [Fact(DisplayName = "405o: a start is no finding, and neither is what was started or a slot with nothing to start; a start that was made before and left no run is one")]
    public void AStart()
    {
        foreach (var kind in new[] { Kind.Evaluate, Kind.Resend, Kind.CheckPass, Kind.Started, Kind.None })
            Of(new RenewalStartDecision(kind)).Should().BeEmpty();

        Of(new RenewalStartDecision(Kind.CheckPass) { IsShown = true }).Should().Equal((2, null));
    }

    [Theory(DisplayName = "405o: what a finding of the period says already is not said once more")]
    [InlineData(RenewalCheckCodes.Deleted, null, true)]
    [InlineData(RenewalCheckCodes.RunNotApplied, "a.refusal", true)]
    [InlineData(RenewalCheckCodes.RunNotApplied, "another.refusal", false)]
    public void WhatIsSaidAlready(string found, string? reason, bool isSaid)
    {
        var decision = new RenewalStartDecision(Kind.Show, reason is null ? found : "a.refusal");

        Of(decision, results: new RenewalCheckResult(found) { Period = 2, Reason = reason }).Should().HaveCount(isSaid ? 0 : 1);

        // A repeated start says no code of its own: that the period was not applied says it.
        Of(new RenewalStartDecision(Kind.CheckPass) { IsShown = true }, results: new RenewalCheckResult(found) { Period = 2, Reason = reason })
            .Should().HaveCount(found == RenewalCheckCodes.RunNotApplied ? 0 : 1);
    }

    [Theory(DisplayName = "405o: what the check found itself of the period is not said once more either, and a failed run that planned no period is said once for the right")]
    [InlineData(RenewalOwnCodes.NoCompletionAction, null, 2, RenewalOwnCodes.NoCompletionAction, true)]
    [InlineData(RenewalOwnCodes.NoCompletionAction, null, 1, RenewalOwnCodes.NoCompletionAction, false)]
    [InlineData(RenewalOwnCodes.RenewalRunFailed, "a.refusal", 2, "a.refusal", true)]
    [InlineData(RenewalOwnCodes.RenewalRunFailed, "a.refusal", 1, "a.refusal", false)]
    [InlineData(RenewalOwnCodes.RenewalRunFailed, "a.refusal", null, "a.refusal", true)]
    [InlineData(RenewalOwnCodes.NoPeriodClaim, "a.refusal", 2, "a.refusal", false)]
    public void WhatTheCheckFoundItself(string found, string? reason, int? period, string code, bool isSaid) =>
        Of(new RenewalStartDecision(Kind.Show, code), own: new RenewalOwnFinding(found) { Period = period, Reason = reason }).Should().HaveCount(isSaid ? 0 : 1);

    [Fact(DisplayName = "405o: an item that is not needed is said once of each period it was made for, and never of the expected one or of another slot")]
    public void ItemsThatAreNotNeeded()
    {
        RenewalHeldItem Item(int period, string slot = "slot") => new(Guid.NewGuid(), slot, period);
        RenewalHeldItem[] items = [Item(4), Item(1), Item(1), Item(2), Item(3, "another")];
        (int?, string?)[] both = [(1, RenewalItemCodes.NotNeeded), (4, RenewalItemCodes.NotNeeded)];

        Of(new RenewalStartDecision(Kind.Show, RenewalItemCodes.NotNeeded), items).Should().Equal(both);
        Of(new RenewalStartDecision(Kind.Evaluate) { Beside = RenewalItemCodes.NotNeeded }, items).Should().Equal(both);
        Of(new RenewalStartDecision(Kind.Show, Start.NoUsableAction) { Beside = RenewalItemCodes.NotNeeded }, items).Should().Equal([(2, Start.NoUsableAction), .. both]);
        Of(new RenewalStartDecision(Kind.Evaluate), items).Should().BeEmpty();
    }

    private static List<(int?, string?)> Of(RenewalStartDecision decision, RenewalHeldItem[]? items = null, RenewalCheckResult? results = null, RenewalOwnFinding? own = null)
    {
        var record = new RenewalCheckRecord(new RenewalCheckKey(Rights.RightA, "slot"), new RenewalComparisonOutcome(results is null ? [] : [results], RenewalMemory.None))
        {
            PassStartedOn = RenewalCheckServiceWorld.Day1,
            Period = 2,
            Start = decision,
        };
        var ofTheRight = new RenewalCheckRecord(new RenewalCheckKey(Rights.RightA, null), new RenewalComparisonOutcome([], RenewalMemory.None))
        {
            PassStartedOn = RenewalCheckServiceWorld.Day1,
            Own = own is null ? [] : [own],
        };
        var found = RenewalCheckService.OfTheStart(record, [ofTheRight, record], items ?? []).ToList();
        found.Should().NotContain(f => f.Code != RenewalOwnCodes.StartNeedsPerson || f.Member != null || f.RowId != null || f.OfTheRight);
        return [.. found.Select(f => (f.Period, f.Reason))];
    }

    // ── Through the passes of the job ──

    /// <summary>The findings about starts that the last pass saw of right A, as period and reason.</summary>
    internal static async Task<IReadOnlyList<(int?, string?)>> FoundAsync(RenewalCheckJobWorld world, Guid? right = null) =>
        [.. (await world.World.RowsAsync(right ?? Rights.RightA)).Findings(RenewalCheckServiceWorld.Key(null, right)).Where(f => f.Code == RenewalOwnCodes.StartNeedsPerson).Select(f => (f.Period, f.Reason)).Order()];

    /// <summary>The lines of right A but, where its first period is paid, the one of that period: its completion Action has no run here.</summary>
    private static async Task<IReadOnlyList<(int?, string?)>> LinesAsync(RenewalCheckJobWorld world) =>
        [.. (await world.Finding.LinesAsync()).Select(l => (l.Item1, l.Item2)).Where(l => l.Item1 != 1 || world.Stored.Table(IpRenewalPeriodWriter.Table).Count == 0)];

    private static int RowsOf(RenewalCheckJobWorld world) =>
        world.Table.Rows.Count(r => r.GetAttributeValue<string>(Column.FindingCode) == RenewalOwnCodes.StartNeedsPerson && r.GetAttributeValue<string>(Column.RightId) == Rights.RightA.ToString("D"));

    /// <summary>The state of right A can't be read, as far as the decision needs it.</summary>
    private static void TheRightFaults(RenewalCheckJobWorld world) =>
        world.Stored.RowFault = (table, id) => table == IpRenewalPeriodWriter.RightTable && id == Rights.RightA ? new TimeoutException() : null;

    [Theory(DisplayName = "405o: a missing period that the check cannot start is one finding; its payment task has a line on the next day, and still one on the day after")]
    [InlineData("no Action", Start.NoUsableAction)]
    [InlineData("two Actions", Start.SeveralActions)]
    [InlineData("a close record", Start.TaskChoiceNotTrusted)]
    [InlineData("a run that is not trusted", RunRecorder.TamperedCode)]
    [InlineData("the right cannot be read for the start", Start.ReadUnavailable)]
    public async Task AMissingPeriod(string what, string code)
    {
        var (world, action) = await PaidAsync();
        switch (what)
        {
            case "no Action":
                Change(world, action, "the Action is cancelled");
                break;
            case "two Actions":
                world.Stored.AddCompletion(1);
                break;
            case "a close record":
                (await world.Stored.AddWrittenCloseChoiceAsync())["modifiedby"] = new EntityReference("systemuser", Rights.Person);
                break;
            case "a run that is not trusted":
                world.Stored.AddRun(period: 2, action: action, by: Rights.Person);
                break;
            case "the right cannot be read for the start":
                TheRightFaults(world);
                break;
        }

        for (var day = 0; day < 3; day++)
        {
            await DayAsync(world, day);

            (await FoundAsync(world)).Should().Equal((2, code));
            (await LinesAsync(world)).Should().Equal(day == 0 ? [] : [(2, RenewalMembers.Due)]);
        }

        world.Submitted.Should().BeEmpty();
        RowsOf(world).Should().Be(1);
        world.Finding.Text.Should().NotContain(code).And.NotContain(RenewalOwnCodes.StartNeedsPerson);
    }

    [Fact(DisplayName = "405o: a period that is due within thirty days has its line on the first day")]
    public async Task ADueDateThatIsNear()
    {
        var world = await RaisingAsync();
        AddGranted(world, new DateTime(2023, 7, 3), Rights.RightA);
        Change(world, world.Stored.Events.Values.Single(r => r.GetAttributeValue<string>(EngineEventRegardingLock.TypeCodeColumn) == Rights.GrantCode).Id, "the Action is cancelled");

        await DayAsync(world, 0);

        (await FoundAsync(world)).Should().Equal((1, Start.NoUsableAction));
        (await LinesAsync(world)).Should().Equal((1, RenewalMembers.Due));
    }

    [Fact(DisplayName = "405o: a start that left no run is made again and is a finding, until it is not made any more and that is the finding; it stays one row and one line")]
    public async Task AStartThatLeavesNoRun()
    {
        var world = await RaisingAsync();
        AddGranted(world, Granted, Rights.RightA);

        for (var day = 0; day < 6; day++)
        {
            await DayAsync(world, day);
            (await FoundAsync(world)).Should().Equal(day == 0 ? [] : [(1, day < 4 ? null : Start.AttemptsUsed)], $"it is day {day}");
            (await LinesAsync(world)).Should().Equal(day < 2 ? [] : [(1, RenewalMembers.Due)], $"it is day {day}");
        }

        world.Submitted.Should().HaveCount(4);
        world.Finding.Task(2).Should().BeNull();
        RowsOf(world).Should().Be(1);
    }

    [Fact(DisplayName = "405o: an item that is not needed beside a start has a line at its own period and none at the expected one")]
    public async Task AnItemBesideAStart()
    {
        var world = await RaisingAsync();
        AddGranted(world, Granted, Rights.RightA);
        AddHeldItem(world, 2);

        Counts(await DayAsync(world, 0)).Should().Be("evaluate=1");
        (await FoundAsync(world)).Should().Equal((2, RenewalItemCodes.NotNeeded));
        await DayAsync(world, 1);

        (await LinesAsync(world)).Should().Equal((2, RenewalMembers.Due));
    }

    [Fact(DisplayName = "405o: an item of a slot that nothing is expected of has a line at its own period")]
    public async Task AnItemAlone()
    {
        var world = await RaisingAsync();
        AddHeldItem(world, 1);
        world.Stored.Facts[Rights.RightA]["asset.office.st3Code"] = FactValue.OfText("ZZ");

        await DayAsync(world, 0);
        await DayAsync(world, 1);

        (await FoundAsync(world)).Should().Equal((1, RenewalItemCodes.NotNeeded));
        (await LinesAsync(world)).Should().Equal((1, RenewalMembers.Due));
    }

    private static void AddHeldItem(RenewalCheckJobWorld world, int period) => world.Stored.AddTask($"period:{period}/due", change: r => r.Attributes.Remove(EngineEventRegardingLock.TypeCodeColumn));

    [Theory(DisplayName = "405o: a missing period that waits for something that passes by itself is no finding and has no line")]
    [InlineData("a run in progress")]
    [InlineData("a choice of Tasks is to come")]
    public async Task APeriodThatWaits(string what)
    {
        var (world, action) = await PaidAsync();
        if (what == "a choice of Tasks is to come")
            await world.Stored.AddWrittenCloseChoiceAsync();

        for (var day = 0; day < 2; day++)
        {
            if (what == "a run in progress")
                world.Stored.AddRun(period: 2, action: action, status: RulesRunStatus.InProgress, modifiedOn: RenewalCheckServiceWorld.Day1.AddDays(day).UtcDateTime);
            await DayAsync(world, day);
            (await KeptAsync(world)).Kind.Should().Be(Kind.Wait, "the test's premise");
            (await FoundAsync(world)).Should().BeEmpty();
        }

        (await LinesAsync(world)).Should().BeEmpty();
    }

    // ── What could not be read ──

    [Fact(DisplayName = "405o: a read that faults for an hour gives no line: the next pass does not see it any more, and the period is started")]
    public async Task AFaultOfAnHour()
    {
        var (world, action) = await PaidAsync();
        TheRightFaults(world);
        await DayAsync(world, 0);
        (await FoundAsync(world)).Should().Equal((2, Start.ReadUnavailable));
        world.Stored.RowFault = null;
        await world.NextTickAsync();
        Counts(await world.NextTickAsync()).Should().Be("evaluate=1");
        world.Stored.AddRun(period: 2, action: action, status: RulesRunStatus.InProgress, modifiedOn: RenewalCheckServiceWorld.Day1.AddDays(1).UtcDateTime);

        await DayAsync(world, 1);

        (await FoundAsync(world)).Should().BeEmpty();
        (await LinesAsync(world)).Should().BeEmpty();
    }

    [Theory(DisplayName = "405o: close records that hold every right are the alert and the finding of no right, also when they hold it for days; an item beside it has its line")]
    [InlineData("one cannot be read")]
    [InlineData("there are more than are read")]
    public async Task CloseRecordsThatHoldEveryRight(string what)
    {
        var world = await RaisingAsync();
        AddGranted(world, Granted, Rights.RightA);
        var other = AddGranted(world, Granted);
        AddHeldItem(world, 2);
        if (what == "one cannot be read")
        {
            var record = await world.Stored.AddWrittenCloseChoiceAsync(right: Rights.RightB);
            (record["modifiedby"], record[RunRecorder.ResultColumn]) = (new EntityReference("systemuser", Rights.Person), "no document");
        }
        else
        {
            await AddCopiesAsync(world, RunRecorder.MaxListedCloses + 1, byAnother: true);
        }

        for (var day = 0; day < 2; day++)
        {
            await DayAsync(world, day);
            (await KeptAsync(world)).Should().Be((Kind.Wait, Start.ReadUnavailable), "the test's premise");
            (await FoundAsync(world)).Should().Equal((2, RenewalItemCodes.NotNeeded));
            (await FoundAsync(world, other)).Should().BeEmpty();
        }

        world.Submitted.Should().BeEmpty();
        (await LinesAsync(world)).Should().Equal((2, RenewalMembers.Due));
        world.Alert(SystemAlertCode.RulesRenewalCheckLook).Should().NotBeNull();
    }

    [Fact(DisplayName = "405o: a fault of the read of the close records is no finding of a right either")]
    public async Task AFaultOfTheCloseRecords()
    {
        var (world, _) = await PaidAsync();
        world.Stored.Fault = query => query.EntityName == RunRecorder.RunEntity && query.Criteria.Conditions.Any(c => c is { AttributeName: RunRecorder.NameColumn, Operator: ConditionOperator.BeginsWith })
            ? new TimeoutException() : null;

        await world.TickAsync();

        (await KeptAsync(world)).Should().Be((Kind.Wait, Start.ReadUnavailable), "the test's premise");
        (await FoundAsync(world)).Should().BeEmpty();
    }

    [Fact(DisplayName = "405o: a right that cannot be read as a whole has the finding that it could not be checked, and none about a start")]
    public async Task ARightThatCannotBeRead()
    {
        var (world, _) = await PaidAsync();
        world.Stored.Resolves[Rights.RightA] = () => throw new TimeoutException();

        await DayAsync(world, 0);
        await DayAsync(world, 1);

        (await world.World.FindingsAsync()).Should().Equal((RenewalOwnCodes.CouldNotCheck, null));
    }
}
