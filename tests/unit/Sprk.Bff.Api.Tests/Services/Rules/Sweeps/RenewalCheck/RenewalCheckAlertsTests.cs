using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Services.SystemAlerts;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;
using Xunit;
using Column = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckColumns;
using Tick = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalTickCodes;
using World = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckJobWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// spaarke-rules-engine-r1 task 405m: the system alerts a complete pass raises, through the real job and the real <see cref="SystemAlertService"/>. A person who opens the list sees the
/// rows these tests read.
/// </summary>
public sealed class RenewalCheckAlertsTests
{
    private const int Open = 100000000;
    private const int Closed = 100000002;

    private static readonly SystemAlertCode Look = SystemAlertCode.RulesRenewalCheckLook;
    private static readonly SystemAlertCode Unassigned = SystemAlertCode.RulesRenewalFindingsUnassigned;

    // ── Needs a look ──

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public async Task ACompletePass_RaisesLookOnce_WhenAnyCaseIsThere_AndWithoutANumber(bool seals, bool replaced, bool raised)
    {
        var world = await RaisingAsync();
        await world.PassAsync();
        world.Alerts.Writes.Should().BeEmpty();
        if (seals)
            AddSealCase(world);
        if (replaced)
            AddReplacedCase(world);
        world.Clock.Advance(TimeSpan.FromDays(1));

        await world.PassAsync();

        world.Alerts.Writes.Should().HaveCount(raised ? 1 : 0);
        if (!raised)
            return;
        var row = world.Alert(Look)!;
        StatusOf(row).Should().Be(Open);
        row.GetAttributeValue<int>(SystemAlertColumns.TimesSeen).Should().Be(1);
        row.GetAttributeValue<int?>(SystemAlertColumns.Affected).Should().BeNull();
        row.GetAttributeValue<string>(SystemAlertColumns.ReasonCode).Should().BeNull();
    }

    /// <summary>A finding Task that no owner was given for is a case of the alert; every pass asks again, and makes the Task once there is an owner.</summary>
    [Fact]
    public async Task ATaskWithoutAnOwner_RaisesLook_AndTheNextPassAsksAgain()
    {
        var world = await RaisingAsync();
        await AddFindingAsync(world);
        world.Finding.Ownership.TeamId = null;
        await world.PassAsync();
        world.Alerts.Writes.Should().BeEmpty("nothing is shown before the second pass");

        for (var seen = 1; seen <= 2; seen++)
        {
            world.Clock.Advance(TimeSpan.FromDays(1));
            await world.PassAsync();
            (StatusOf(world.Alert(Look)!), world.Alert(Look)!.GetAttributeValue<int>(SystemAlertColumns.TimesSeen)).Should().Be((Open, seen));
            (await world.StateAsync()).Counts.FindingTasksWithoutOwner.Should().Be(1);
            world.Log.Of(RenewalCheckEvents.PassAlerts)[^1].Should().Contain("without an owner: True (1)");
            world.Finding.Sent.Should().BeEmpty();
        }

        world.Finding.Ownership.Requests.Should().HaveCount(2).And.OnlyContain(r => r.RequestedBy == null);
        world.Finding.Ownership.TeamId = Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble.DefaultTeamId;
        world.Clock.Advance(TimeSpan.FromDays(1));
        await world.PassAsync();

        world.Finding.Sent.Should().ContainSingle();
        (await world.StateAsync()).Counts.FindingTasksWithoutOwner.Should().Be(0);
        world.Alert(Look)!.GetAttributeValue<int>(SystemAlertColumns.TimesSeen).Should().Be(2, "with an owner it is no case any more");
    }

    /// <summary>At the threshold a missing seal is a finding of its own.</summary>
    [Fact]
    public async Task AtTheThreshold_NothingIsRaised()
    {
        var world = await RaisingAsync();
        AddSealCase(world);
        world.Options.MissingSealAlertThreshold = 1;

        await world.PassAsync();

        world.Alerts.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Look_StaysOpen_WhenALaterPassFindsNothing_AndCountsOneMoreWhenItDoes()
    {
        var world = await RaisingAsync();
        await world.PassAsync();
        AddReplacedCase(world);
        world.Clock.Advance(TimeSpan.FromDays(1));
        await world.PassAsync();

        world.Clock.Advance(TimeSpan.FromDays(1));
        await world.PassAsync();
        (StatusOf(world.Alert(Look)!), world.Alert(Look)!.GetAttributeValue<int>(SystemAlertColumns.TimesSeen)).Should().Be((Open, 1));

        AddReplacedCase(world);
        world.Clock.Advance(TimeSpan.FromDays(1));
        await world.PassAsync();
        (StatusOf(world.Alert(Look)!), world.Alert(Look)!.GetAttributeValue<int>(SystemAlertColumns.TimesSeen)).Should().Be((Open, 2));
    }

    /// <summary>A row of the lines of a finding Task that was replaced counts like every other one.</summary>
    [Fact]
    public async Task ALineOfAFindingTaskThatWasReplaced_RaisesLook()
    {
        var world = await RaisingAsync();
        await AddFindingAsync(world);
        await world.PassAsync();
        world.Clock.Advance(TimeSpan.FromDays(1));
        await world.PassAsync();
        world.Alert(Look).Should().BeNull();
        world.Table.Change(world.Table.Rows.Single(r => r.GetAttributeValue<OptionSetValue>(Column.Kind)?.Value == (int)RenewalCheckRowKind.FindingLine).Id, RenewalCheckWorld.Person);
        world.Clock.Advance(TimeSpan.FromDays(1));

        await world.PassAsync();

        (await world.StateAsync()).Counts.RowsReplaced.Should().Be(1);
        StatusOf(world.Alert(Look)!).Should().Be(Open);
    }

    /// <summary>The one id of an alert is that of its pass, and the log line with it has the cases and the counts.</summary>
    [Fact]
    public async Task TheAlerts_CarryThePassAndNoOtherId_AndTheLogSaysWhatWasFound()
    {
        var world = await RaisingAsync();
        await AddFindingAsync(world);
        world.Finding.NameParalegal(null);
        await world.PassAsync();
        AddSealCase(world);
        AddReplacedCase(world);
        world.Clock.Advance(TimeSpan.FromDays(1));

        await world.PassAsync();

        var pass = RenewalCheckSweep.PassIdOf((await world.StateAsync()).PassStartedOn);
        foreach (var code in new[] { Look, Unassigned })
        {
            var row = world.Alert(code)!;
            row.GetAttributeValue<string>(SystemAlertColumns.CorrelationId).Should().Be(pass);
            row.Attributes.Values.Select(v => RenewalCheckWorld.Text(v) ?? string.Empty).Should().OnlyContain(text => !HoldsAnId(text));
        }

        var line = world.Log.Of(RenewalCheckEvents.PassAlerts).Should().ContainSingle().Subject;
        line.Should().Contain(pass).And.Contain("over the threshold: True (0 made before the seal, 1 without one)").And.Contain("Rows replaced: True (1)")
            .And.Contain("assigned to nobody: 1 (in this pass 1 had nobody to name, 0 were refused, 0 had no answer)");
        HoldsAnId(line).Should().BeFalse();
        HoldsAnId($"x {Guid.NewGuid():N}").Should().BeTrue("the control");
    }

    // ── Assigned to nobody ──

    [Fact]
    public async Task Unassigned_IsRaisedWithTheTotal_ChangesWithIt_AndIsClosedAtNone()
    {
        var world = await RaisingAsync();
        await AddFindingAsync(world);
        world.Finding.NameParalegal(null);
        await world.PassAsync();
        world.Clock.Advance(TimeSpan.FromDays(1));
        await world.PassAsync();
        (StatusOf(world.Alert(Unassigned)!), AffectedOf(world.Alert(Unassigned)!)).Should().Be((Open, 1));

        world.Clock.Advance(TimeSpan.FromDays(1));
        await world.PassAsync();
        (StatusOf(world.Alert(Unassigned)!), world.Alert(Unassigned)!.GetAttributeValue<int>(SystemAlertColumns.TimesSeen)).Should().Be((Open, 2), "nothing was written on the Task, and it is still so");

        world.ExpectRenewals(RenewalCheckReaderWorld.RightB, true);
        world.Stored.AddTask("period:1/due", right: RenewalCheckReaderWorld.RightB, change: r => r[EventStateColumns.DueDate] = new DateTime(2027, 2, 10));
        world.Clock.Advance(TimeSpan.FromDays(1));
        await world.PassAsync();
        world.Clock.Advance(TimeSpan.FromDays(1));
        await world.PassAsync();
        (StatusOf(world.Alert(Unassigned)!), AffectedOf(world.Alert(Unassigned)!)).Should().Be((Open, 2), "right B has a finding Task too, and no matter that names anybody");

        foreach (var task in world.Finding.Sent.Select(sent => world.Stored.Events[sent.Id]).DistinctBy(task => task.Id))
            task["sprk_assignedto"] = new EntityReference("contact", MissWorld.ContactB);
        world.Clock.Advance(TimeSpan.FromDays(1));
        await world.PassAsync();
        StatusOf(world.Alert(Unassigned)!).Should().Be(Closed);
    }

    /// <summary>A pass that did not check every right, or did not keep the Task of each, does not say "none". Each case has its own count, and only that one.</summary>
    [Theory]
    [InlineData("right", 1, 0, 0, 0)]
    [InlineData("not-done", 0, 1, 0, 0)]
    [InlineData("not-own", 0, 0, 1, 0)]
    [InlineData("no-owner", 0, 0, 0, 1)]
    public async Task Unassigned_IsNotClosed_ByAPassThatCannotSayNone(string what, int notChecked, int notDone, int notOwn, int withoutOwner)
    {
        var world = await RaisingAsync();
        await AddFindingAsync(world);
        world.Finding.NameParalegal(null);
        await world.PassAsync();
        world.Clock.Advance(TimeSpan.FromDays(1));
        await world.PassAsync();
        world.Clock.Advance(TimeSpan.FromDays(1));
        switch (what)
        {
            case "right":
                world.Stored.Resolves[RenewalCheckReaderWorld.RightA] = () => throw new TimeoutException();
                break;
            case "not-done":
                world.Finding.NameParalegal(MissWorld.ParalegalContact);
                world.Finding.WriteFault = new TimeoutException();
                break;
            case "not-own":
                world.Finding.Change("sprk_closuregroup", null);
                break;
            default:
                world.Stored.Events.Remove(world.Finding.TheTask.Id);
                world.Finding.Ownership.TeamId = null;
                break;
        }

        await world.PassAsync();

        var counts = (await world.StateAsync()).Counts;
        counts.FindingTasksUnassigned.Should().Be(0);
        (counts.CouldNotCheck, counts.FindingTasksNotDone, counts.FindingTasksNotOwn, counts.FindingTasksWithoutOwner).Should().Be((notChecked, notDone, notOwn, withoutOwner));
        (StatusOf(world.Alert(Unassigned)!), AffectedOf(world.Alert(Unassigned)!)).Should().Be((Open, 1));
    }

    // ── When ──

    [Theory]
    [InlineData("ReportOnly", true)]
    [InlineData("Raise", false)]
    [InlineData("Off", true)]
    public async Task WithoutRaiseAndTheRenewals_NothingIsRaisedOrClosed(string mode, bool renewals)
    {
        var world = await RaisingAsync();
        await AddFindingAsync(world);
        world.Finding.NameParalegal(null);
        await world.PassAsync();
        world.Clock.Advance(TimeSpan.FromDays(1));
        await world.PassAsync();
        var before = world.Alerts.Writes.Count;
        before.Should().Be(1);
        AddSealCase(world);
        AddReplacedCase(world);
        world.Finding.Change("sprk_assignedto", new EntityReference("contact", MissWorld.ContactB));
        world.Options.Mode = mode;
        world.Finding.Renewals.Enabled = renewals;
        world.Clock.Advance(TimeSpan.FromDays(1));

        await world.TickAsync();

        world.Alerts.Writes.Should().HaveCount(before);
        world.Log.Of(RenewalCheckEvents.PassAlerts).Should().ContainSingle("it is of the pass before");
    }

    [Fact]
    public async Task APassThatIsNotComplete_RaisesNothing()
    {
        var world = await RaisingAsync();
        AddSealCase(world);
        world.Stored.Fault = q => q.EntityName == EngineEventColumns.Table && q.TopCount == RenewalCheckSweep.TasksPerPage ? new TimeoutException() : null;

        (await world.TickAsync()).Code.Should().Be(Tick.Faulted);
        world.Alerts.Mock.Invocations.Should().BeEmpty();

        world.Stored.Fault = null;
        await world.NextTickAsync();
        world.Alert(Look).Should().NotBeNull();
    }

    /// <summary>The pass is kept and no later tick goes on with it, so its alerts do not wait for the read after the write.</summary>
    [Fact]
    public async Task AFaultOfTheReadAfterThePassIsKept_DoesNotLoseTheAlerts()
    {
        var world = await RaisingAsync();
        AddSealCase(world);
        var faults = 0;
        world.Table.ReadFaultOf = () => world.Table.Has(Column.RunStateId) && world.Table.Row(Column.RunStateId).Contains(Column.PassEndedOn) && faults++ == 0 ? new TimeoutException() : null;

        (await world.TickAsync()).Code.Should().Be(Tick.Faulted);

        faults.Should().Be(1);
        world.Alert(Look)!.GetAttributeValue<string>(SystemAlertColumns.CorrelationId).Should().Be(RenewalCheckSweep.PassIdOf((await world.StateAsync()).PassStartedOn));
        (await world.NextTickAsync()).Code.Should().Be(Tick.NothingDue);
        world.Alert(Look)!.GetAttributeValue<int>(SystemAlertColumns.TimesSeen).Should().Be(1);
    }

    /// <summary>The alerts are said after the pass is kept, and a fault of them is theirs alone.</summary>
    [Fact]
    public async Task AFaultOfTheAlerts_LeavesThePassAndItsResultAsTheyAre()
    {
        var (sound, faulty) = (await RaisingAsync(), await RaisingAsync());
        var keptAtTheCall = false;
        faulty.Alerts.Mock.Setup(s => s.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                keptAtTheCall = (await faulty.StateAsync()).PassEndedOn is not null;
                throw new TimeoutException();
            });
        foreach (var world in new[] { sound, faulty })
            AddSealCase(world);

        var (expected, tick) = (await sound.PassAsync(), await faulty.PassAsync());

        keptAtTheCall.Should().BeTrue();
        (tick.Code, tick.Result.Success, tick.Result.ErrorMessage).Should().Be((Tick.Completed, true, null));
        tick.Report.GetRawText().Should().Be(expected.Report.GetRawText());
        (await faulty.StateAsync() with { Tasks = default }).Should().BeEquivalentTo(await sound.StateAsync() with { Tasks = default }, "only the ids of the Tasks differ");
        (faulty.Alerts.Writes.Count, sound.Alerts.Writes.Count).Should().Be((0, 1));
    }

    // ── What is there ──

    private static async Task<World> RaisingAsync()
    {
        var world = await World.CreateAsync();
        world.Options.Mode = "Raise";
        world.Options.MissingSealAlertThreshold = 0;
        world.ExpectRenewals(RenewalCheckReaderWorld.RightA, false);
        world.ExpectRenewals(RenewalCheckReaderWorld.RightB, false);
        return world;
    }

    /// <summary>One more engine Task with no seal than the threshold allows.</summary>
    private static void AddSealCase(World world) =>
        world.Stored.AddTask("response", isSealed: false, rule: "US-PAT-OA-RESPONSE", change: r => r[EventStateColumns.DueDate] = new DateTime(2027, 2, 1));

    /// <summary>A row of the check's table that the next pass replaces: one of the slots of right B.</summary>
    private static void AddReplacedCase(World world) =>
        world.Table.Change(
            world.Table.Rows.Where(r => r.GetAttributeValue<OptionSetValue>(Column.Kind)?.Value == (int)RenewalCheckRowKind.Slot && r.GetAttributeValue<string>(Column.RightId) == RenewalCheckReaderWorld.RightB.ToString("D"))
                .OrderBy(r => r.Id).First().Id,
            RenewalCheckWorld.Person);

    /// <summary>Right A has a payment Task with another date than the rule gives, which is a line of its finding Task from the second pass on.</summary>
    private static Task AddFindingAsync(World world)
    {
        world.ExpectRenewals(RenewalCheckReaderWorld.RightA, true);
        return world.World.AddPeriodAsync((member, row) =>
        {
            if (member == RenewalMembers.Due)
                row[EventStateColumns.DueDate] = new DateTime(2027, 2, 10);
        });
    }

    private static int? StatusOf(Entity row) => row.GetAttributeValue<OptionSetValue>(SystemAlertColumns.Status)?.Value;

    private static int? AffectedOf(Entity row) => row.GetAttributeValue<int?>(SystemAlertColumns.Affected);

    private static bool HoldsAnId(string text) =>
        System.Text.RegularExpressions.Regex.IsMatch(text, "[0-9a-f]{8}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{12}", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
}
