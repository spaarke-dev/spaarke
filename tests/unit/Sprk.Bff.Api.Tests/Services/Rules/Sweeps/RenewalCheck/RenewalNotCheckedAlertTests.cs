using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Rules.Bundles;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Services.SystemAlerts;
using Xunit;
using Column = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckColumns;
using Rights = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckReaderWorld;
using Tick = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalTickCodes;
using World = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckJobWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// spaarke-rules-engine-r1 task 405o: a right that the check can't check for three days, or has no readable and writable memory of, is a case of the alert
/// <see cref="SystemAlertCode.RulesRenewalCheckLook"/> and is named in the log. Through the real job, pass by pass.
/// </summary>
public sealed class RenewalNotCheckedAlertTests
{
    private static readonly SystemAlertCode Look = SystemAlertCode.RulesRenewalCheckLook;

    [Fact(DisplayName = "405o: a right that can't be checked is no case of the alert for two days; from the third day after the first on every complete pass raises it, and the log names the right with why")]
    public async Task ThreeDays()
    {
        var world = await RaisingAsync();
        Fails(world, Rights.RightA);

        for (var day = 0; day < 3; day++)
            await NothingAsync(world, day);

        for (var day = 3; day < 5; day++)
        {
            await DayAsync(world, day);
            SeenOf(world).Should().Be(day - 2);
            Said(world)[^1].Should().Contain("could not check 1 rights").And.Contain($"{Rights.RightA:D} ({RenewalReadCodes.FactsUnavailable})").And.NotContain(Rights.RightB.ToString("D"))
                .And.Contain(RenewalCheckSweep.PassIdOf((await world.StateAsync()).PassStartedOn));
            world.Log.Of(RenewalCheckEvents.PassAlerts)[^1].Should().Contain("Rights not checked: True (1)");
        }

        Said(world).Should().HaveCount(2);
    }

    [Fact(DisplayName = "405o: one complete check of the right sets the days back: two days, one good check and two days are no case of the alert, and the third day after that is")]
    public async Task OneGoodCheck()
    {
        var world = await RaisingAsync();
        Fails(world, Rights.RightA);
        for (var day = 0; day < 3; day++)
            await NothingAsync(world, day);
        world.Stored.Resolves.Clear();
        await NothingAsync(world, 3);

        Fails(world, Rights.RightA);
        for (var day = 4; day < 7; day++)
            await NothingAsync(world, day);

        await DayAsync(world, 7);
        SeenOf(world).Should().Be(1);
    }

    [Fact(DisplayName = "405o: another reason and another release set nothing back")]
    public async Task NothingElseSetsItBack()
    {
        var world = await RaisingAsync();
        Fails(world, Rights.RightA);
        await NothingAsync(world, 0);

        var key = world.Stored.Release.Key;
        world.Release = CompiledRuleIndex.Build(key with { ReleaseId = "docketing/us/2027.Q9" }, world.Stored.Release.Content);
        world.Stored.Resolves.Clear();
        world.Stored.Fault = q => q.EntityName == IpRenewalPeriodWriter.Table ? new TimeoutException() : null;
        await NothingAsync(world, 1);
        world.Stored.Fault = null;
        Fails(world, Rights.RightA);
        await NothingAsync(world, 2);

        await DayAsync(world, 3);

        SeenOf(world).Should().Be(1);
        Said(world).Should().ContainSingle().Which.Should().Contain(Rights.RightA.ToString("D"));
    }

    [Theory(DisplayName = "405o: what the check remembers of a right can't be read or written: a case of the alert at once, also when the right could be read; once it can be, no case any more")]
    [InlineData("written", true, 1)]
    [InlineData("written", false, 1)]
    [InlineData("read", true, 2)] // the rows of a page's rights are read together
    public async Task NoMemory(string what, bool rightIsRead, int rights)
    {
        var world = await RaisingAsync();
        if (!rightIsRead)
            Fails(world, Rights.RightA);
        MemoryFails(world, what, id => id == Rights.RightA);

        await DayAsync(world, 0);

        SeenOf(world).Should().Be(1);
        (await world.StateAsync()).RightsNotKept.Should().Be(rights);
        Said(world).Should().HaveCount(2);
        Said(world)[0].Should().Contain($"what it remembers of {rights} rights").And.Contain(Rights.RightA.ToString("D"));
        Said(world)[1].Should().Contain($"could not check {rights} rights").And.Contain($"({rights} are in no row)").And.Contain(RenewalCheckSweep.PassIdOf((await world.StateAsync()).PassStartedOn));

        (world.Table.WriteFaultOf, world.Table.ReadFaultOf) = (null, null);
        world.Stored.Resolves.Clear();
        await DayAsync(world, 1);

        (SeenOf(world), Said(world).Count, (await world.StateAsync()).RightsNotKept).Should().Be((1, 2, 0));
    }

    [Fact(DisplayName = "405o: a right that can't be checked is kept so on the first try and no finding of it can be written on the second: a case of the alert at once")]
    public async Task NoFindingCanBeWritten()
    {
        var world = await RaisingAsync();
        Fails(world, Rights.RightA);
        await world.TickAsync();
        MemoryFails(world, "written", id => id == Rights.RightA);

        (await world.NextTickAsync()).Code.Should().Be(Tick.Completed);

        SeenOf(world).Should().Be(1);
        Said(world).Should().ContainSingle().Which.Should().Contain($"{Rights.RightA:D} ({RenewalServiceReasons.NotRecorded})").And.Contain("(0 are in no row)");
    }

    [Fact(DisplayName = "405o: what the check found about a right can't be recorded and only that is kept: a case of the alert at once")]
    public async Task NotRecordedAndThatIsKept()
    {
        var world = await RaisingAsync();
        world.Table.WriteFaultOf = requests => Names(world, requests, Rights.RightA) && requests.Select(r => r is UpdateRequest update ? update.Target : ((CreateRequest)r).Target)
            .Any(t => t.GetAttributeValue<string>(Column.CheckState) is { } state && state != RenewalOwnCodes.CouldNotCheck) ? new TimeoutException() : null;

        await DayAsync(world, 0);

        SeenOf(world).Should().Be(1);
        Said(world).Should().ContainSingle().Which.Should().Contain("could not check 1 rights").And.Contain($"{Rights.RightA:D} ({RenewalServiceReasons.NotRecorded})").And.Contain("(0 are in no row)");
    }

    [Fact(DisplayName = "405o: a right of which nothing could be kept is counted in the pass also when another tick ends the pass")]
    public async Task AnotherTickEndsThePass()
    {
        var world = await RaisingAsync();
        for (var i = 0; i < RenewalCheckSweep.RightsPerPage; i++)
            world.Stored.AddPatent();
        var first = world.Stored.Table(IpRenewalPeriodWriter.RightTable).Keys.Order().First();
        MemoryFails(world, "written", id => id == first);
        world.EveryPageTakes(TimeSpan.FromMinutes(11));
        (await world.TickAsync()).Code.Should().Be(Tick.InProgress);
        (await world.StateAsync()).RightsNotKept.Should().Be(1);
        world.Stored.Fault = null;
        world.Table.WriteFaultOf = null;

        await world.PassAsync();

        SeenOf(world).Should().Be(1);
        Said(world)[^1].Should().Contain("could not check 1 rights");
    }

    [Fact(DisplayName = "405o: a right of which nothing could be kept on the first try and that is checked on the second is no case of the alert")]
    public async Task KeptOnTheSecondTry()
    {
        var world = await RaisingAsync();
        var faults = 2;
        world.Table.WriteFaultOf = requests => Names(world, requests, Rights.RightA) && faults-- > 0 ? new TimeoutException() : null;

        await NothingAsync(world, 0);

        faults.Should().BeNegative("the test's premise");
        (await world.StateAsync()).RightsNotKept.Should().Be(0);
    }

    [Fact(DisplayName = "405o: another tick wrote another number of the rights in no row meanwhile: the tick ends there")]
    public async Task AnotherTickCounted()
    {
        var world = await RaisingAsync();
        world.Table.Seen = _ =>
        {
            if (!world.Table.Has(Column.RunStateId))
                return;
            world.Table.Seen = null;
            world.Table.Change(Column.RunStateId, Rights.App, (Column.ReasonCode, RenewalServiceReasons.MemoryUnavailable + ":7"));
        };

        (await world.TickAsync()).Code.Should().Be(Tick.StateConflict);

        (await world.StateAsync()).RightsNotKept.Should().Be(7);
    }

    [Theory(DisplayName = "405o: one cause for all rights is one alert: the log has their number and names the first 50")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManyRights(bool noMemory)
    {
        var world = await RaisingAsync();
        while (world.Stored.Facts.Count < 60)
            world.Stored.AddPatent();
        var all = world.Stored.Facts.Keys.ToList();
        if (noMemory)
            MemoryFails(world, "written", all.Contains);
        else
            Fails(world, [.. all]);

        for (var day = 0; day < (noMemory ? 1 : 4); day++)
            await DayAsync(world, day);

        SeenOf(world).Should().Be(1);
        world.Alerts.Writes.Should().ContainSingle();
        Said(world)[^1].Should().Contain("could not check 60 rights");
        all.Count(id => Said(world)[0].Contains(id.ToString("D"))).Should().Be(RenewalCheckSweep.RightsNamed);
        if (noMemory)
            Said(world)[0].Should().Contain("of 60 rights");
    }

    [Fact(DisplayName = "405o: days on which the right's family is not known are not counted: after four of them one other failure is no case of the alert, and the third day after it is")]
    public async Task DaysWithoutTheFamily_AreNotCounted()
    {
        var world = await WithAPeriodAsync();
        world.Stored.FamilyUnread();
        for (var day = 0; day < 4; day++)
            await NothingAsync(world, day);
        Fails(world, Rights.RightA);

        for (var day = 4; day < 7; day++)
            await NothingAsync(world, day);
        await DayAsync(world, 7);

        SeenOf(world).Should().Be(1);
    }

    [Fact(DisplayName = "405o: days on which the right's family is not known set nothing back either: the other days before and after them count together")]
    public async Task DaysWithoutTheFamily_InBetween()
    {
        var world = await WithAPeriodAsync();
        for (var day = 0; day < 6; day++)
        {
            if (day is 1 or 2)
                world.Stored.FamilyUnread();
            else
                Fails(world, Rights.RightA);
            if (day < 5)
                await NothingAsync(world, day);
            else
                await DayAsync(world, day);
        }

        SeenOf(world).Should().Be(1);
    }

    [Fact(DisplayName = "405o: a right whose family is not known and of which that can't be written is a case of the alert at once")]
    public async Task OfTheFamily_AndNothingCanBeWritten()
    {
        var world = await WithAPeriodAsync();
        world.Stored.FamilyUnread();
        MemoryFails(world, "written", id => id == Rights.RightA);

        await DayAsync(world, 0);

        SeenOf(world).Should().Be(1);
        Said(world)[^1].Should().Contain("could not check 1 rights").And.Contain("(1 are in no row)");
    }

    [Fact(DisplayName = "405o: a period that is left out because a Task of it can't be placed is no case of the alert, however long: each pass has it in the log with its right, and a person is told by the Task")]
    public async Task APeriodThatIsLeftOut()
    {
        var world = await WithAPeriodAsync();
        var task = NotPlaced(world);

        for (var day = 0; day < 5; day++)
        {
            await NothingAsync(world, day);
            world.Log.Of(RenewalCheckEvents.LeftOut)[^1].Should().Contain(RenewalCheckSweep.PassIdOf((await world.StateAsync()).PassStartedOn))
                .And.Contain("left out 1 periods (" + RenewalServiceReasons.TaskNotPlaced + "=1)").And.Contain($"{Rights.RightA:D} ({RenewalServiceReasons.TaskNotPlaced}, period 1)");
        }

        world.Log.Of(RenewalCheckEvents.LeftOut).Should().HaveCount(5);
        (await world.TaskFindingsAsync(task.Id)).Should().ContainSingle();
    }

    [Fact(DisplayName = "405o: a pass that checks the right but for one period sets the days back for nothing: the days count from the first pass that could not check the right, over the passes after it")]
    public async Task APartialCheckInBetween()
    {
        var world = await WithAPeriodAsync();
        Fails(world, Rights.RightA);
        await NothingAsync(world, 0);
        world.Stored.Resolves.Clear();
        NotPlaced(world);
        await NothingAsync(world, 1);
        world.Log.Of(RenewalCheckEvents.LeftOut).Should().ContainSingle("the test's premise");
        Fails(world, Rights.RightA);
        await NothingAsync(world, 2);

        await DayAsync(world, 3);

        SeenOf(world).Should().Be(1);
    }

    [Theory(DisplayName = "405o: a pass that reads the right and can compare nothing, as its history or its plan can't be relied on, sets nothing back either")]
    [InlineData(RenewalCheckCodes.HistoryUnreadable)]
    [InlineData(RenewalCheckCodes.CouldNotPlan)]
    public async Task NothingComparedInBetween(string state)
    {
        var world = await WithAPeriodAsync();
        Fails(world, Rights.RightA);
        await NothingAsync(world, 0);
        world.Stored.Resolves.Clear();
        if (state == RenewalCheckCodes.HistoryUnreadable)
        {
            world.Stored.Unavailable("renewal");
        }
        else
        {
            world.Stored.Table(IpRenewalPeriodWriter.Table).Values.Single()[IpRenewalPeriodWriter.OutcomeColumn] = new OptionSetValue(100000099); // an outcome this build does not know
            world.World.StateItsRows();
        }

        await NothingAsync(world, 1);
        world.Table.Rows.Where(r => r.GetAttributeValue<string>(Column.RightId) == Rights.RightA.ToString("D")).Select(r => r.GetAttributeValue<string>(Column.CheckState))
            .Should().Contain(state, "the test's premise");
        Fails(world, Rights.RightA);
        await NothingAsync(world, 2);

        await DayAsync(world, 3);

        SeenOf(world).Should().Be(1);
    }

    [Theory(DisplayName = "405o: what stands in the place of the number of rights in no row and is no such number is a case of the alert, in this pass and in the next; it is never read as none, never overwritten and never given as why")]
    [InlineData("renewal_check.another_reason")]
    [InlineData(RenewalServiceReasons.MemoryUnavailable)]
    [InlineData(RenewalServiceReasons.MemoryUnavailable + ":")]
    [InlineData(RenewalServiceReasons.MemoryUnavailable + ":0")]
    [InlineData(RenewalServiceReasons.MemoryUnavailable + ":07")]
    [InlineData(RenewalServiceReasons.MemoryUnavailable + ":-1")]
    [InlineData("renewal_check.another_reason:3")]
    public async Task AnotherReasonInItsPlace(string text)
    {
        var world = await RaisingAsync();
        await NothingAsync(world, 0);
        world.Table.Change(Column.RunStateId, Rights.App, (Column.ReasonCode, text));

        for (var day = 1; day < 3; day++)
        {
            await DayAsync(world, day);

            SeenOf(world).Should().Be(day);
            (await world.StateAsync()).Should().Match<RenewalPassState>(s => s.RightsNotKept == null && s.OtherReason == text && s.IsComplete);
            world.Table.Row(Column.RunStateId).GetAttributeValue<string>(Column.ReasonCode).Should().Be(text);
            world.Log.Of(RenewalCheckEvents.TickEnded).Should().BeEmpty();
            Said(world).Should().HaveCount(day);
            Said(world)[^1].Should().Contain("an unknown number are in no row").And.NotContain("another_reason");
        }
    }

    [Theory(DisplayName = "405o: a mode that raises no alert has the same line in the log and no alert")]
    [InlineData("ReportOnly", true)]
    [InlineData("Raise", false)]
    public async Task NoAlertInThisMode(string mode, bool renewals)
    {
        var (world, raising) = (await RaisingAsync(), await RaisingAsync());
        (world.Options.Mode, world.Finding.Renewals.Enabled) = (mode, renewals);
        foreach (var one in new[] { world, raising })
        {
            Fails(one, Rights.RightA);
            for (var day = 0; day < 4; day++)
                await DayAsync(one, day);
        }

        Said(world).Should().Equal(Said(raising)).And.ContainSingle();
        world.Alerts.Mock.Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "405o: a check that is off says nothing")]
    public async Task Off()
    {
        var world = await RaisingAsync();
        Fails(world, Rights.RightA);
        for (var day = 0; day < 3; day++)
            await NothingAsync(world, day);
        world.Options.Mode = nameof(RenewalCheckMode.Off);
        world.Clock.SetUtcNow(RenewalCheckServiceWorld.Day1.AddDays(3));

        (await world.TickAsync()).Code.Should().Be(Tick.Off);

        Said(world).Should().BeEmpty();
        world.Alerts.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "405o: a right whose family is not known has its own finding and is no case of the alert")]
    public async Task OfTheFamily()
    {
        var world = await RaisingAsync();
        world.ExpectRenewals(Rights.RightA, true);
        world.World.AddRunOf(await world.World.AddPeriodAsync());
        world.Stored.FamilyUnread();

        for (var day = 0; day < 5; day++)
            await NothingAsync(world, day);

        (await world.World.FindingsAsync()).Should().Contain((RenewalOwnCodes.RightFamilyUnknown, null));
    }

    // ── What is there ──

    /// <summary>Right A with period 1 and its Tasks as their run made them.</summary>
    private static async Task<World> WithAPeriodAsync()
    {
        var world = await RaisingAsync();
        world.ExpectRenewals(Rights.RightA, true);
        world.World.AddRunOf(await world.World.AddPeriodAsync());
        return world;
    }

    /// <summary>A Task of period 1 that was changed outside the engine and that no run places.</summary>
    private static Entity NotPlaced(World world)
    {
        foreach (var task in world.Stored.Events.Values.Where(r => r.Contains(EngineEventColumns.EngineSeal)).ToList())
            world.Stored.Events.Remove(task.Id);
        world.Stored.Table(RunRecorder.RunEntity).Clear();
        var changed = world.Stored.AddTask("period:1/due", run: null);
        changed[EngineEventColumns.RuleVersion] = "2";
        return changed;
    }

    private static async Task<World> RaisingAsync()
    {
        var world = await World.CreateAsync();
        world.Options.Mode = "Raise";
        world.ExpectRenewals(Rights.RightA, false);
        world.ExpectRenewals(Rights.RightB, false);
        return world;
    }

    private static void Fails(World world, params Guid[] rights)
    {
        foreach (var right in rights)
            world.Stored.Resolves[right] = () => throw new TimeoutException();
    }

    /// <summary>No read, or no write, of the check's rows of these rights goes through.</summary>
    private static void MemoryFails(World world, string what, Func<Guid, bool> rights)
    {
        if (what == "written")
        {
            world.Table.WriteFaultOf = requests => world.Stored.Facts.Keys.Any(id => rights(id) && Names(world, requests, id)) ? new TimeoutException() : null;
            return;
        }

        QueryExpression? last = null;
        world.Table.Seen = q => last = q;
        world.Table.ReadFaultOf = () => world.Stored.Facts.Keys.Any(id => rights(id) && IsAbout(last!.Criteria, id.ToString("D"))) ? new TimeoutException() : null;
    }

    private static bool IsAbout(FilterExpression filter, string id) =>
        filter.Conditions.Any(c => c.AttributeName == Column.RightId && c.Values.Any(v => Equals(v, id))) || filter.Filters.Any(f => IsAbout(f, id));

    private static bool Names(World world, IReadOnlyList<OrganizationRequest> requests, Guid right) => requests
        .Select(r => r is CreateRequest create ? create.Target : r is UpdateRequest update && world.Table.Has(update.Target.Id) ? world.Table.Row(update.Target.Id) : null)
        .Any(row => row?.GetAttributeValue<string>(Column.RightId) == right.ToString("D"));

    /// <summary>The pass of the day: 0 is the first.</summary>
    private static async Task DayAsync(World world, int day)
    {
        world.Clock.SetUtcNow(RenewalCheckServiceWorld.Day1.AddDays(day));
        await world.PassAsync();
    }

    private static async Task NothingAsync(World world, int day)
    {
        await DayAsync(world, day);
        Said(world).Should().BeEmpty($"it is day {day}");
        world.Alerts.Writes.Should().BeEmpty($"it is day {day}");
    }

    private static int? SeenOf(World world) => world.Alert(Look)?.GetAttributeValue<int>(SystemAlertColumns.TimesSeen);

    private static IReadOnlyList<string> Said(World world)
    {
        world.Log.Entries.Where(e => e.Event == RenewalCheckEvents.RightsNotChecked).Should().NotContain(e => e.Level != LogLevel.Error);
        return world.Log.Of(RenewalCheckEvents.RightsNotChecked);
    }
}
