using FluentAssertions;
using Spaarke.Rules.Bundles;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Xunit;
using Column = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckColumns;
using Tick = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalTickCodes;
using World = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckJobWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// spaarke-rules-engine-r1 task 405m: when the daily check is late, asked after ticks of the real job. The alert that stands for it has its own tests
/// (<c>RulesDailyCheckAlertTests</c>).
/// </summary>
public sealed class RenewalCheckLatenessTests
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static readonly RenewalCheckStanding InTime = new(IsLate: false, RaisesFindings: true);
    private static readonly RenewalCheckStanding NotKnownYet = new(IsLate: null, RaisesFindings: true);
    private static readonly RenewalCheckStanding Late = new(IsLate: true, RaisesFindings: true);

    [Fact]
    public async Task RenewalsOff_IsNotLate_AndReadsNothing()
    {
        var world = await RaisingAsync();
        world.Finding.Renewals.Enabled = false;
        world.Table.IdentityFault = new TimeoutException("not to be asked");
        var reads = world.Table.Reads;

        (await AskAsync(world, runningFor: 100 * Hour)).Should().Be(new RenewalCheckStanding(IsLate: false, RaisesFindings: false));

        world.Table.Reads.Should().Be(reads);
    }

    /// <summary>The mode is asked before the table, so no pass can stand for one in mode Raise.</summary>
    [Theory]
    [InlineData("ReportOnly")]
    [InlineData("Off")]
    [InlineData("reportonly")]
    public async Task AnotherMode_IsLate_WhateverPassEnded(string mode)
    {
        var world = await RaisingAsync();
        world.Options.Mode = "ReportOnly";
        await world.PassAsync();
        world.Clock.Advance(Hour);
        world.Options.Mode = mode;
        var reads = world.Table.Reads;

        (await AskAsync(world, runningFor: Minute)).Should().Be(new RenewalCheckStanding(IsLate: true, RaisesFindings: false));

        world.Table.Reads.Should().Be(reads);
    }

    [Fact]
    public async Task AfterTheSwitchToRaise_APassInReportOnly_CountsForItsTime()
    {
        var world = await RaisingAsync();
        world.Options.Mode = "ReportOnly";
        await world.PassAsync();
        world.Options.Mode = "Raise";
        world.Clock.Advance(25 * Hour);

        (await AskAsync(world, runningFor: 24 * Hour)).Should().Be(InTime);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public async Task ACompletePass_CountsForTwentySixHours(int minutesMore, bool late)
    {
        var world = await RaisingAsync();
        await world.PassAsync();
        world.Clock.Advance((26 * Hour) + (minutesMore * Minute));

        (await AskAsync(world, runningFor: 48 * Hour)).IsLate.Should().Be(late);
    }

    /// <summary>The check was off for days, or both switches were, and the setting starts the application again.</summary>
    [Fact]
    public async Task SwitchedOnAfterDays_IsNotKnownYet_UntilTheFirstTryIsOverdue()
    {
        var world = await RaisingAsync();
        await world.PassAsync();
        world.Clock.Advance(TimeSpan.FromDays(9));

        (await AskAsync(world, runningFor: 10 * Minute)).Should().Be(NotKnownYet);
        (await AskAsync(world, runningFor: Hour)).Should().Be(NotKnownYet);
        (await AskAsync(world, runningFor: Hour + (16 * Minute))).Should().Be(Late, "no try was started within an hour of the first tick");

        world.Stored.Fault = Stop;
        (await world.TickAsync()).Code.Should().Be(Tick.Faulted);
        (await AskAsync(world, runningFor: 5 * Hour)).Should().Be(NotKnownYet, "a try is there now, and it has its time");
        world.Clock.Advance(27 * Hour);
        (await AskAsync(world, runningFor: 32 * Hour)).Should().Be(Late);
    }

    [Theory]
    [InlineData(60, null)]
    [InlineData(76, true)]
    public async Task WithNoRow_ItIsLate_OnceTheApplicationRunsForAnHour(int minutes, bool? late)
    {
        var world = await RaisingAsync();

        (await AskAsync(world, runningFor: minutes * Minute)).IsLate.Should().Be(late);
    }

    /// <summary>
    /// A try begins at a tick, and not before the daily start of that tick's day, so the hour begins there. It does not begin again on the next day. As in the scheduler, an application
    /// that starts at the time of a tick has its first one a quarter of an hour later.
    /// </summary>
    [Theory]
    [InlineData("00:30", 0, "01:45", null)]
    [InlineData("00:30", 0, "02:59", null)]
    [InlineData("00:30", 0, "03:00", null)]
    [InlineData("00:30", 0, "03:01", true)]
    [InlineData("01:50", 0, "03:00", null)]
    [InlineData("01:50", 0, "03:01", true)]
    [InlineData("02:00", 0, "03:15", null)]
    [InlineData("02:00", 0, "03:16", true)]
    [InlineData("10:00", 0, "11:15", null)]
    [InlineData("10:00", 0, "11:16", true)]
    [InlineData("10:07", 0, "11:15", null)]
    [InlineData("10:07", 0, "11:16", true)]
    [InlineData("00:30", 1, "01:45", true)]
    [InlineData("00:30", 1, "02:30", true)]
    [InlineData("23:30", 1, "00:45", null)]
    [InlineData("23:30", 1, "00:46", true)]
    [InlineData("23:45", 1, "00:46", null)]
    [InlineData("23:45", 1, "03:00", null)]
    [InlineData("23:45", 1, "03:01", true)]
    [InlineData("23:50", 1, "01:00", null)]
    [InlineData("23:50", 1, "03:00", null)]
    [InlineData("23:50", 1, "03:01", true)]
    public async Task WithNoTry_TheHourBeginsWhenATryCanBegin(string started, int daysBefore, string asked, bool? late)
    {
        var world = await RaisingAsync();
        world.Options.DailyStartUtc = "02:00";
        var day = DateOnly.FromDateTime(world.Clock.GetUtcNow().UtcDateTime).AddDays(2);
        DateTimeOffset At(DateOnly on, string time) => new(on.ToDateTime(TimeOnly.Parse(time, System.Globalization.CultureInfo.InvariantCulture)), TimeSpan.Zero);
        world.Clock.SetUtcNow(At(day, asked));

        (await world.Lateness(At(day.AddDays(-daysBefore), started)).AskAsync(default)).Should().Be(new RenewalCheckStanding(late, RaisesFindings: true));
    }

    /// <summary>What a complete pass or an old first try says does not wait for the application.</summary>
    [Fact]
    public async Task InTheFirstHour_ACompletePassAndAnOldTryAreStillAnAnswer()
    {
        var world = await RaisingAsync();
        await world.PassAsync();
        (await AskAsync(world, runningFor: Minute)).Should().Be(InTime);

        world.Stored.Fault = Stop;
        world.Clock.Advance(TimeSpan.FromDays(1));
        await world.TickAsync();
        world.Clock.Advance(26 * Hour);
        (await AskAsync(world, runningFor: Minute)).Should().Be(NotKnownYet);
        world.Clock.Advance(Minute);
        (await AskAsync(world, runningFor: Minute)).Should().Be(Late);
    }

    /// <summary>Each day another release is in force and the application was started again, and no pass ends: it is the first try that counts.</summary>
    [Fact]
    public async Task StartedAgainEveryDay_AndNeverEnded_IsLate()
    {
        var world = await RaisingAsync();
        await world.PassAsync();
        world.Stored.Fault = Stop;
        world.Clock.Advance(TimeSpan.FromDays(1));
        var firstTry = Column.ToSecond(world.Clock.GetUtcNow());

        for (var day = 1; day <= 3; day++)
        {
            world.Release = CompiledRuleIndex.Build(world.Stored.Release.Key with { ReleaseId = $"docketing/us/day-{day}" }, world.Stored.Release.Content);
            (await world.TickAsync()).Code.Should().Be(Tick.Faulted);
            var state = await world.StateAsync();
            (state.PassStartedOn, state.FirstTryOn).Should().Be((Column.ToSecond(world.Clock.GetUtcNow()), firstTry));
            (await AskAsync(world, runningFor: 5 * Minute)).IsLate.Should().Be(day > 2 ? true : null, "day {0}", day);
            world.Clock.Advance(TimeSpan.FromDays(1));
        }

        world.Stored.Fault = null;
        await world.PassAsync();
        (await world.StateAsync()).FirstTryOn.Should().BeNull();
        (await AskAsync(world, runningFor: 5 * Hour)).Should().Be(InTime);
    }

    /// <summary>A first pass that never ended has no pass before it.</summary>
    [Fact]
    public async Task AFirstPassThatDoesNotEnd_IsLate()
    {
        var world = await RaisingAsync();
        world.Stored.Fault = Stop;
        await world.TickAsync();

        world.Clock.Advance(26 * Hour);
        (await AskAsync(world, runningFor: 26 * Hour)).Should().Be(NotKnownYet);
        world.Clock.Advance(Minute);
        (await AskAsync(world, runningFor: 26 * Hour)).Should().Be(Late);
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("made")]
    [InlineData("on-behalf")]
    [InlineData("other-app")]
    public async Task ARunStateThatIsNotItsOwn_IsLate(string how)
    {
        var world = await RaisingAsync();
        await world.PassAsync();
        var row = world.Table.Row(Column.RunStateId);
        if (how == "changed")
            world.Table.Change(row.Id, RenewalCheckWorld.Person);
        else if (how == "made")
            world.Table.Put(row, RenewalCheckWorld.Person);
        else if (how == "on-behalf")
            world.Table.Put(row, RenewalCheckWorld.App, RenewalCheckWorld.Person);
        else
            world.Table.Identity = RenewalCheckWorld.FormerApp;

        (await AskAsync(world, runningFor: Minute)).Should().Be(Late);
    }

    /// <summary>No answer is no answer: neither late nor in time.</summary>
    [Theory]
    [InlineData("row", typeof(TimeoutException))]
    [InlineData("identity", typeof(TimeoutException))]
    [InlineData("no-identity", typeof(InvalidOperationException))]
    public async Task AReadThatFails_Throws(string what, Type expected)
    {
        var world = await RaisingAsync();
        await world.PassAsync();
        if (what == "row")
            world.Table.ReadFaultOf = () => new TimeoutException();
        else if (what == "identity")
            world.Table.IdentityFault = new TimeoutException();
        else
            world.Table.Identity = Guid.Empty;

        (await Record.ExceptionAsync(() => AskAsync(world, runningFor: Hour))).Should().BeOfType(expected);
    }

    /// <summary>One read of one row, of three dates and who wrote it.</summary>
    [Fact]
    public async Task ItReadsTheRunStateOnce_ByNamedColumns()
    {
        var world = await RaisingAsync();
        await world.PassAsync();
        var asked = new List<Microsoft.Xrm.Sdk.Query.QueryExpression>();
        world.Table.Seen = asked.Add;

        await AskAsync(world, runningFor: Hour);

        var query = asked.Should().ContainSingle().Subject;
        query.EntityName.Should().Be(Column.Table);
        query.ColumnSet.AllColumns.Should().BeFalse();
        query.ColumnSet.Columns.Should().BeEquivalentTo(
            Column.PassStartedOn, Column.PassEndedOn, Column.FirstTryOn, "createdby", "modifiedby", "createdonbehalfby", "modifiedonbehalfby");
        query.Criteria.Conditions.Should().ContainSingle().Which.Values.Should().Equal(Column.RunStateId);
    }

    private static async Task<World> RaisingAsync()
    {
        var world = await World.CreateAsync();
        world.Options.Mode = "Raise";
        return world;
    }

    /// <summary>The walk over the Tasks cannot be read, so no pass ends.</summary>
    private static Exception? Stop(Microsoft.Xrm.Sdk.Query.QueryExpression query) =>
        query.EntityName == EngineEventColumns.Table && query.TopCount == RenewalCheckSweep.TasksPerPage ? new TimeoutException() : null;

    private static Task<RenewalCheckStanding> AskAsync(World world, TimeSpan runningFor) => world.Lateness(world.Clock.GetUtcNow() - runningFor).AskAsync(default);
}
