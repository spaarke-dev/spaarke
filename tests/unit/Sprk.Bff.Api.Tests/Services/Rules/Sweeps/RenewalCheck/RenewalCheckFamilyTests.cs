using FluentAssertions;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Data;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Services.SystemAlerts;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckStarterTests;
using Column = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckColumns;
using Kind = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalStartKind;
using Rights = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckReaderWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// spaarke-rules-engine-r1 task 405o: a renewal decision needs the right's family. What the daily check shows and starts while it is not known, through passes of the real job.
/// </summary>
public sealed class RenewalCheckFamilyTests
{
    private const string NotNamed = "the right names none";
    private const string NotFound = "its row is not found";

    private static readonly (string, int?) Unknown = (RenewalOwnCodes.RightFamilyUnknown, null);

    private static void Lose(RenewalCheckJobWorld world, string how)
    {
        if (how == NotFound)
        {
            world.Stored.FamilyUnread();
            return;
        }

        world.Stored.WithoutFamily.Add(Rights.RightA);
        world.Finding.Right.Attributes.Remove("sprk_familyid");
    }

    private static void Know(RenewalCheckJobWorld world)
    {
        world.Stored.Resolves.Remove(Rights.RightA);
        world.Stored.WithoutFamily.Remove(Rights.RightA);
        world.Finding.Right["sprk_familyid"] = new EntityReference("sprk_ipfamily", Rights.Family);
    }

    /// <summary>Period 1 with its row, its Tasks and the run that made them.</summary>
    private static async Task<RenewalCheckJobWorld> WholeAsync()
    {
        var world = await RaisingAsync();
        world.World.AddRunOf(await world.World.AddPeriodAsync());
        return world;
    }

    private static async Task<IReadOnlyList<(int?, string?)>> LinesAsync(RenewalCheckJobWorld world) => [.. (await world.Finding.LinesAsync()).Select(l => (l.Item1, l.Item2))];

    private static int FindingRows(RenewalCheckJobWorld world) =>
        world.Table.Rows.Count(r => r.GetAttributeValue<string>(Column.FindingCode) == RenewalOwnCodes.RightFamilyUnknown && r.GetAttributeValue<string>(Column.RightId) == Rights.RightA.ToString("D"));

    // ── The finding ──

    [Theory(DisplayName = "405o: a renewal decision needs the right's family: with an open period one finding about the whole right, also when its row and Tasks are there, a line from the second day, and both go once the family is known")]
    [InlineData(NotNamed)]
    [InlineData(NotFound)]
    public async Task OneFindingAboutTheRight(string how)
    {
        var world = await WholeAsync();
        Lose(world, how);

        for (var day = 0; day < 3; day++)
        {
            await DayAsync(world, day);
            (await world.World.FindingsAsync()).Should().Equal(Unknown);
            (await LinesAsync(world)).Should().Equal(day == 0 ? [] : [(null, null)], $"it is day {day}");
        }

        FindingRows(world).Should().Be(1);
        world.Finding.Text.Should().NotContain(RenewalOwnCodes.RightFamilyUnknown).And.NotContain("2027");
        Know(world);
        await DayAsync(world, 3);

        (await world.World.FindingsAsync()).Should().BeEmpty();
        (await LinesAsync(world)).Should().BeEmpty();
        world.Submitted.Should().BeEmpty();
    }

    [Theory(DisplayName = "405o: with a period that is due within thirty days the finding has its line on the first day")]
    [InlineData(NotNamed)]
    [InlineData(NotFound)]
    public async Task ADueDateThatIsNear(string how)
    {
        var world = await RaisingAsync();
        if (how == NotNamed)
            AddGranted(world, new DateTime(2023, 7, 3), Rights.RightA);
        else
            world.Stored.AddRow(1, due: new DateTime(2027, 1, 4));
        Lose(world, how);

        await DayAsync(world, 0);

        (await world.World.FindingsAsync()).Should().Equal(Unknown);
        (await LinesAsync(world)).Should().Equal((null, null));
    }

    [Theory(DisplayName = "405o: a right that is closed, whose scope is off, of which no period is expected, or whose periods are all settled has no such finding")]
    [InlineData(NotNamed, "closed")]
    [InlineData(NotNamed, "scope off")]
    [InlineData(NotNamed, "nothing expected")]
    [InlineData(NotNamed, "settled")]
    [InlineData(NotFound, "closed")]
    [InlineData(NotFound, "scope off")]
    [InlineData(NotFound, "nothing expected")]
    [InlineData(NotFound, "settled")]
    public async Task NoFinding(string how, string what)
    {
        var world = await RaisingAsync();
        switch (what)
        {
            case "closed":
                world.Stored.AddRow(1, due: RenewalCheckServiceWorld.DueDate.ToDateTimeUnspecified());
                world.World.StateItsRows();
                world.Stored.Facts[Rights.RightA]["asset.status.lifecycle"] = FactValue.OfText("CLOSED");
                world.Finding.Right[IpStatusRules.LifecycleColumn] = new OptionSetValue((int)IpStatusRules.ClosedLifecycle);
                break;
            case "scope off":
                world.World.AddOpenRow();
                world.Stored.Facts[Rights.RightA]["asset.renewalScope.code"] = FactValue.OfText("OFF");
                world.Finding.Right[IpRenewalDecisionWriter.ScopeColumn] = new OptionSetValue((int)IpFactCodes.RenewalScopeOff);
                break;
            case "nothing expected":
                world.ExpectRenewals(Rights.RightA, false);
                break;
            case "settled":
                foreach (var period in new[] { 1, 2, 3 })
                    world.Stored.AddRow(period, (int)IpFactCodes.OutcomePaid, due: RenewalCheckServiceWorld.DueDate.ToDateTimeUnspecified());
                world.World.StateItsRows();
                break;
        }

        Lose(world, how);
        for (var day = 0; day < 2; day++)
            await DayAsync(world, day);

        (await world.World.FindingsAsync()).Should().NotContain(Unknown);
        FindingRows(world).Should().Be(0);
        (await LinesAsync(world)).Should().NotContain((null, null));
    }

    [Theory(DisplayName = "405o: without the family's row each of these alone says that a period is not settled: a verified open Task, a trusted row with no outcome or on hold, and a last run that ended for the family")]
    [InlineData("an open Task", true)]
    [InlineData("a closed Task", false)]
    [InlineData("an open Task whose seal does not match", false)]
    [InlineData("a row with no outcome", true)]
    [InlineData("a row on hold", true)]
    [InlineData("a paid row", false)]
    [InlineData("a row whose outcome is not known", false)]
    [InlineData("a row that is not trusted", false)]
    [InlineData("a run that ended for the family", true)]
    [InlineData("a run that ended for another reason", false)]
    [InlineData("a run that ended for the family, and a later one that did not", false)]
    [InlineData("nothing", false)]
    public void EachSignAlone(string what, bool isUnsettled)
    {
        static RenewalKnownRun Run(string? failedWith) => new(Rights.RightB, "2026-12-01T09:00:00Z", null, failedWith, failedWith is null, false, new Dictionary<(string, int), bool>());
        static RenewalRowState Row(RenewalPeriodOutcome? outcome, bool trusted = true) => new()
        {
            Id = Guid.NewGuid(),
            Period = 1,
            PeriodsCovered = null,
            Trusted = trusted,
            Outcome = outcome,
            DueDate = RenewalCheckServiceWorld.DueDate,
        };
        static RenewalCheckTask Task(RenewalTaskState state, RenewalTaskSeal seal = RenewalTaskSeal.Verified) => new(
            new RenewalTaskRow
            {
                Id = Guid.NewGuid(),
                Slot = "slot",
                Period = 1,
                Member = RenewalMembers.Due,
                AppCreated = true,
                Seal = seal,
                State = state,
                Outcome = null,
                DueDate = RenewalCheckServiceWorld.DueDate,
                DueDateSetByPerson = false,
            },
            Rights.RightA, null, null, null);
        var right = new RenewalCheckRight
        {
            RightId = Rights.RightA,
            Closed = false,
            FamilyIsUnknown = true,
            Slots = [],
            Tasks = what switch
            {
                "an open Task" => [Task(RenewalTaskState.Open)],
                "a closed Task" => [Task(RenewalTaskState.Closed)],
                "an open Task whose seal does not match" => [Task(RenewalTaskState.Open, RenewalTaskSeal.Mismatch)],
                _ => [],
            },
            Rows = what switch
            {
                "a row with no outcome" => [Row(RenewalPeriodOutcome.NoOutcome)],
                "a row on hold" => [Row(RenewalPeriodOutcome.OnHold)],
                "a paid row" => [Row(RenewalPeriodOutcome.Paid)],
                "a row whose outcome is not known" => [Row(null)],
                "a row that is not trusted" => [Row(RenewalPeriodOutcome.NoOutcome, trusted: false)],
                _ => [],
            },
            DesignItemRowsNotCompared = 0,
            HistoryUnreadable = false,
            ParentHistoryUnreadable = false,
            LastRecordedPeriod = null,
            ParentLastPaidPeriod = null,
            SkippedThroughPeriod = null,
        };
        var runs = new RenewalCheckRuns
        {
            Known = what switch
            {
                "a run that ended for the family" => [Run(null), Run(IpRenewalPeriodRules.FamilyUnknownCode)],
                "a run that ended for another reason" => [Run("facts_unavailable")],
                "a run that ended for the family, and a later one that did not" => [Run(IpRenewalPeriodRules.FamilyUnknownCode), Run(null)],
                _ => [],
            },
        };

        new RenewalRightWithoutFamily(right, IsManaged: true).Unsettled(new RenewalCheckRows([]), runs).Should().HaveCount(isUnsettled ? 1 : 0);
        new RenewalRightWithoutFamily(right, IsManaged: false).Unsettled(new RenewalCheckRows([]), runs).Should().BeEmpty();
    }

    [Fact(DisplayName = "405o: a read of the family that faults is no such finding: the right could not be checked, as with any other fault, and a finding that was there stays")]
    public async Task AFault()
    {
        var world = await WholeAsync();
        world.Stored.FamilyUnread(cause: new TimeoutException());
        await DayAsync(world, 0);
        (await world.World.FindingsAsync()).Should().Equal((RenewalOwnCodes.CouldNotCheck, null));

        Lose(world, NotFound);
        await DayAsync(world, 1);
        (await world.World.FindingsAsync()).Should().Equal([Unknown], "one of the two is said");

        world.Stored.FamilyUnread(cause: new TimeoutException());
        await DayAsync(world, 2);
        (await world.World.FindingsAsync()).Should().Equal((RenewalOwnCodes.CouldNotCheck, null), Unknown);
    }

    // ── Once in a pass ──

    /// <summary>A period that is due soon and no family row, so that the finding is for the right's Task from the first pass on. The other right has nothing to show.</summary>
    private static async Task<RenewalCheckJobWorld> DueSoonAsync()
    {
        var world = await RaisingAsync();
        world.ExpectRenewals(Rights.RightB, false);
        world.Stored.AddRow(1, due: new DateTime(2027, 1, 4));
        Lose(world, NotFound);
        return world;
    }

    [Fact(DisplayName = "405o: a right whose family's row is not found is asked once in each pass, and its finding Task without an owner is counted once and named in the log once")]
    public async Task AskedOnce_WithoutAnOwner()
    {
        var world = await DueSoonAsync();
        world.Finding.Ownership.TeamId = null;

        for (var day = 0; day < 3; day++)
        {
            await DayAsync(world, day);

            var counts = (await world.StateAsync()).Counts;
            (world.AskedOf[Rights.RightA], counts.CouldNotCheck, counts.FindingTasksWithoutOwner).Should().Be((day + 1, 1, 1), $"it is day {day}");
            world.Stored.Log.Text.Split('\n').Count(l => l.Contains($"the finding Task of right {Rights.RightA} was not made")).Should().Be(day + 1);
            world.Log.Of(RenewalCheckEvents.PassAlerts)[^1].Should().Contain("without an owner: True (1)");
            (await world.StateAsync()).OldestUncheckedRight.Should().Be(Rights.RightA);
        }

        world.Finding.Sent.Should().BeEmpty();
    }

    [Fact(DisplayName = "405o: a right whose family's row is not found is asked once in each pass, and its finding Task that nobody is assigned to is counted once")]
    public async Task AskedOnce_AssignedToNobody()
    {
        var world = await DueSoonAsync();
        world.Finding.NameParalegal(null);

        for (var day = 0; day < 3; day++)
        {
            await DayAsync(world, day);

            var counts = (await world.StateAsync()).Counts;
            (world.AskedOf[Rights.RightA], counts.CouldNotCheck, counts.FindingTasksUnassigned).Should().Be((day + 1, 1, 1), $"it is day {day}");
            counts.FindingTasksMade.Should().Be(day == 0 ? 1 : 0);
            world.Alert(SystemAlertCode.RulesRenewalFindingsUnassigned)!.GetAttributeValue<int?>(SystemAlertColumns.Affected).Should().Be(1);
        }
    }

    [Theory(DisplayName = "405o: of the rights that could not be checked the one that is a finding for longest is named, whether its family's row is not found or its read faults")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheOldest(bool isOfTheFamily)
    {
        var world = await WholeAsync();
        void Fail(bool family)
        {
            if (family)
                Lose(world, NotFound);
            else
                world.Stored.Resolves[Rights.RightB] = () => throw new TimeoutException();
        }

        Fail(isOfTheFamily);
        await DayAsync(world, 0);
        Fail(!isOfTheFamily);
        await DayAsync(world, 1);

        (await world.StateAsync()).Counts.CouldNotCheck.Should().Be(2);
        (await world.StateAsync()).OldestUncheckedRight.Should().Be(isOfTheFamily ? Rights.RightA : Rights.RightB);
    }

    [Fact(DisplayName = "405o: a right that has the finding because it names no family, and whose read faults, is asked again in the same pass")]
    public async Task AFaultIsAskedAgain()
    {
        var world = await WholeAsync();
        Lose(world, NotNamed);
        await DayAsync(world, 0);
        FindingRows(world).Should().Be(1);
        var asked = world.AskedOf[Rights.RightA];
        world.Stored.FamilyUnread(cause: new TimeoutException());
        world.Clock.SetUtcNow(RenewalCheckServiceWorld.Day1.AddDays(1));

        (await world.TickAsync()).Count("couldNotCheck").Should().Be(1);
        world.Stored.Resolves.Clear();
        var second = await world.NextTickAsync();

        (second.Code, second.Count("couldNotCheck"), world.AskedOf[Rights.RightA] - asked).Should().Be((RenewalTickCodes.Completed, 0, 2));
        (await world.World.FindingsAsync()).Should().Equal(Unknown);
    }

    [Fact(DisplayName = "405o: a right whose family's row is not found and of which no open period is known is asked again once, and is a finding then")]
    public async Task WithNothingKnown()
    {
        var world = await RaisingAsync();
        Lose(world, NotFound);

        await DayAsync(world, 0);
        world.AskedOf[Rights.RightA].Should().Be(2);
        await DayAsync(world, 1);

        world.AskedOf[Rights.RightA].Should().Be(3);
        (await world.World.FindingsAsync()).Should().Equal((RenewalOwnCodes.CouldNotCheck, null));
        (await world.StateAsync()).Counts.CouldNotCheck.Should().Be(1);
    }

    // ── The starts ──

    [Theory(DisplayName = "405o: while the family is not known nothing is started and nobody is told that a start needs a person; once it is known the next pass starts the period")]
    [InlineData(NotNamed)]
    [InlineData(NotFound)]
    public async Task NoStart(string how)
    {
        var (world, _) = await PaidAsync();
        world.Options.Mode = nameof(RenewalCheckMode.ReportOnly);
        await DayAsync(world, 0);
        world.Options.Mode = nameof(RenewalCheckMode.Raise);
        Lose(world, how);

        for (var day = 1; day < 3; day++)
        {
            (Counts(await DayAsync(world, day)) ?? "").Should().Be("");
            (Counts(await world.NextTickAsync()) ?? "").Should().Be("", "it is not asked again in the same pass");
            (await world.World.FindingsAsync()).Should().Contain(Unknown).And.NotContain(f => f.Code == RenewalOwnCodes.StartNeedsPerson);
            (await KeptAsync(world)).Should().Be(how == NotNamed ? (Kind.Wait, RenewalStartCodes.FamilyUnknown) : (null, null));
        }

        world.Submitted.Should().BeEmpty();
        Know(world);

        Counts(await DayAsync(world, 3)).Should().Be("evaluate=1");
        world.Submitted.Should().ContainSingle();
        (await world.World.FindingsAsync()).Should().NotContain(Unknown);
    }

    [Theory(DisplayName = "405o: a start that was still to be made when the family was lost is not made, and is decided again with the next pass once the family is known")]
    [InlineData(NotNamed)]
    [InlineData(NotFound)]
    public async Task AStartThatIsHeld(string how)
    {
        var world = await RaisingAsync();
        world.Options.MaxStartsPerTick = 1;
        AddGranted(world, Granted.AddDays(-30));
        AddGranted(world, Granted, Rights.RightA);
        Counts(await DayAsync(world, 0)).Should().Be("evaluate=1 waiting=1", "the test's premise");
        Lose(world, how);

        (Counts(await world.NextTickAsync()) ?? "").Should().NotContain("evaluate").And.NotContain("notReadable");

        world.Submitted.Should().ContainSingle();
        (await KeptAsync(world)).Should().Be((Kind.Wait, RenewalStartCodes.FamilyUnknown));
        Know(world);
        world.Options.MaxStartsPerTick = 2;
        await DayAsync(world, 1);
        world.Submitted.Select(job => RenewalReleaseTestData.PayloadOf(job).RightId).Should().Contain(Rights.RightA);
    }

    [Theory(DisplayName = "405o: what was started before the family was lost stays started until its run has ended, and is not started again then")]
    [InlineData(NotNamed)]
    [InlineData(NotFound)]
    public async Task ARunThatIsOut(string how)
    {
        var (world, action) = await PaidAsync();
        Counts(await DayAsync(world, 0)).Should().Be("evaluate=1");
        Lose(world, how);
        Counts(await world.NextTickAsync()).Should().Be("running=1");

        world.Clock.Advance(TimeSpan.FromMinutes(5));
        world.Stored.AddRun(action: action, planned: false, status: RulesRunStatus.Failed, modifiedOn: world.Clock.GetUtcNow().UtcDateTime,
            error: how == NotNamed ? IpRenewalPeriodRules.FamilyUnknownCode : EvaluateActionJobHandler.FamilyUnreadableCode);
        await world.NextTickAsync();

        (await KeptAsync(world)).Should().Be((Kind.Wait, RenewalStartCodes.FamilyUnknown));
        world.Submitted.Should().ContainSingle();
    }

    [Theory(DisplayName = "405o: in the modes ReportOnly and Off the check starts nothing and makes no Task for such a right; ReportOnly records the finding")]
    [InlineData(nameof(RenewalCheckMode.ReportOnly), NotNamed, 1)]
    [InlineData(nameof(RenewalCheckMode.ReportOnly), NotFound, 1)]
    [InlineData(nameof(RenewalCheckMode.Off), NotNamed, 0)]
    [InlineData(nameof(RenewalCheckMode.Off), NotFound, 0)]
    public async Task TheOtherModes(string mode, string how, int rows)
    {
        var world = await WholeAsync();
        world.Options.Mode = mode;
        Lose(world, how);

        for (var day = 0; day < 2; day++)
        {
            world.Clock.SetUtcNow(RenewalCheckServiceWorld.Day1.AddDays(day));
            await world.TickAsync();
        }

        FindingRows(world).Should().Be(rows);
        world.Submitted.Should().BeEmpty();
        world.Finding.Task().Should().BeNull();
        world.Finding.Sent.Should().BeEmpty();
    }

    // ── What does not change ──

    [Fact(DisplayName = "405o: whether the family is known is no input of the plan: the fingerprint of the period and the number of the planner stay the same")]
    public async Task TheFingerprint()
    {
        var world = await RenewalCheckReaderWorld.CreateAsync();
        async Task<(string?, int?)> Of()
        {
            var fee = world.FeeOf(await world.RightAsync()).Plan;
            return (fee.Fingerprint, fee.Expected.Period);
        }

        var known = await Of();
        world.WithoutFamily.Add(Rights.RightA);

        (await world.RightAsync()).FamilyIsUnknown.Should().BeTrue("the test's premise");
        (await Of()).Should().Be(known);
        known.Item1.Should().NotBeNull();
        RenewalInputsFingerprint.PlannerNumber.Should().Be(9);
    }

    [Fact(DisplayName = "405o: only a family whose row is not found costs a read more: one of the right's own row")]
    public async Task OneReadMore()
    {
        var read = new List<(string, Guid)>();
        var world = await RenewalCheckReaderWorld.CreateAsync();
        world.RowFault = (table, id) =>
        {
            read.Add((table, id));
            return null;
        };
        await world.ReadAsync(Rights.RightA);
        var (queries, rows) = (world.Queries.Count, read.Count);
        world.WithoutFamily.Add(Rights.RightA);
        await world.ReadAsync(Rights.RightA);
        (world.Queries.Count, read.Count).Should().Be((queries * 2, rows * 2), "a right that names none costs nothing more");

        world.FamilyUnread();
        read.Clear();
        await world.ReadAsync(Rights.RightA);

        read.Skip(rows).Should().Equal((IpRenewalPeriodWriter.RightTable, Rights.RightA));
        world.Queries.Count.Should().BeLessThanOrEqualTo(queries * 3);
    }
}
