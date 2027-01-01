using FluentAssertions;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.Findings;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using Codes = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckCodes;
using States = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalFindingTaskStates;
using World = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalFindingWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>Task 405m: the one Task a right has that lists what to check about its renewals.</summary>
public sealed class RenewalFindingTasksTests
{
    private static readonly Guid RightA = RenewalCheckReaderWorld.RightA;
    private static readonly LocalDate Today = World.Today;

    /// <summary>Lines whose dates are far, soon and past on the first day.</summary>
    private static readonly RenewalFindingLine Far = new(1, RenewalMembers.Due, Today.PlusDays(100));
    private static readonly RenewalFindingLine FarGrace = new(1, RenewalMembers.Grace, Today.PlusDays(280));
    private static readonly RenewalFindingLine Second = new(2, RenewalMembers.Due, Today.PlusDays(1500));

    // ── When ──

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task WithoutRaiseOrTheSwitch_NothingIsWritten(bool raise, bool on)
    {
        var (world, _) = await FoundAsync();
        world.Renewals.Enabled = on;

        await world.PassAsync(0, raise);
        var second = await world.PassAsync(1, raise);

        (await world.World.FindingsAsync()).Should().Contain((Codes.OtherDueDate, (int?)1));
        world.Sent.Should().BeEmpty();
        (await world.World.RowsAsync()).HasRowOf(RenewalCheckRowKind.FindingTask, RightA).Should().BeFalse();
        (await world.LinesAsync()).Should().BeEmpty();
        second.Counts.Should().Match<RenewalPassCounts>(c => c.FindingTasksMade == 0 && c.FindingTasksNotDone == 0);
    }

    /// <summary>Through the job: the same findings, and an event only in Raise with the switch on.</summary>
    [Theory]
    [InlineData(nameof(RenewalCheckMode.ReportOnly), true, false)]
    [InlineData(nameof(RenewalCheckMode.Raise), false, false)]
    [InlineData(nameof(RenewalCheckMode.Raise), true, true)]
    public async Task TheJob_KeepsATask_OnlyInRaiseWithTheSwitchOn(string mode, bool on, bool made)
    {
        var job = await RenewalCheckJobWorld.CreateAsync();
        job.ExpectRenewals(RenewalCheckReaderWorld.RightB, false);
        await AddOtherDateAsync(job.World);
        job.Options.Mode = mode;
        job.Finding.Renewals.Enabled = on;

        await job.PassAsync();
        job.Clock.Advance(TimeSpan.FromDays(1));
        await job.PassAsync();

        job.Finding.Sent.Should().HaveCount(made ? 1 : 0);
        (await job.StateAsync()).Counts.FindingTasksMade.Should().Be(made ? 1 : 0);
        (await job.World.RowsAsync()).HasRowOf(RenewalCheckRowKind.FindingTask, RightA).Should().Be(made);
    }

    [Fact]
    public async Task NoLines_MakesNothing()
    {
        var world = await World.CreateAsync();

        (await world.KeepAsync(0)).Should().Be(new RenewalPassCounts());

        world.Sent.Should().BeEmpty();
        (await world.KeptAsync()).Should().BeNull();
    }

    // ── The create ──

    [Fact]
    public async Task TheFirstLines_MakeOneTask_WithAFixedBody()
    {
        var world = await World.CreateAsync();

        var counts = await world.KeepAsync(0, Far, FarGrace);

        counts.Should().Be(new RenewalPassCounts { FindingTasksMade = 1 });
        var sent = world.Sent.Should().ContainSingle().Subject;
        sent.Id.Should().Be(RenewalFindingTasks.TaskIdOf(RightA, 1));
        sent.Attributes.Keys.Should().BeEquivalentTo(
            ["sprk_eventname", "sprk_description", "sprk_eventtype_ref", "sprk_regardingipright", "sprk_closuregroup", "statuscode", "statecode", "sprk_duedate", "ownerid", "sprk_assignedto"]);
        sent.GetAttributeValue<string>("sprk_eventname").Should().Be(RenewalFindingText.Title);
        world.Text.Should().Be(RenewalFindingText.Of([Far, FarGrace]));
        sent.GetAttributeValue<EntityReference>("sprk_eventtype_ref").Id.Should().Be(EventTypeRef.Task);
        sent.GetAttributeValue<EntityReference>("sprk_regardingipright").Should().Be(new EntityReference("sprk_ipright", RightA));
        sent.GetAttributeValue<string>("sprk_closuregroup").Should().Be(RenewalFindingTasks.MarkOf(RightA, 1));
        world.Status.Should().Be(EventStatusCode.Open);
        Due(world).Should().Be(Today);
        (await world.KeptAsync()).Should().Be(new RenewalFindingTaskRow(sent.Id, 1, States.Made)
        {
            TextHash = RenewalFindingText.HashOf(world.Text),
            Assigned = MissWorld.ParalegalContact,
            Asked = MissWorld.ParalegalContact,
        });
        (await world.LinesAsync()).Should().Equal((1, RenewalMembers.Due, null), (1, RenewalMembers.Grace, null));
    }

    [Fact]
    public void TheId_IsFixed_AndIsNotOfVersion8()
    {
        var id = RenewalFindingTasks.TaskIdOf(RightA, 1);

        id.ToString("D")[14].Should().Be('5');
        id.Should().NotBe(RenewalFindingTasks.TaskIdOf(RightA, 2)).And.NotBe(RenewalFindingTasks.TaskIdOf(RenewalCheckReaderWorld.RightB, 1));
        RenewalFindingTasks.MarkOf(RightA, 1).Length.Should().BeLessThanOrEqualTo(100);
    }

    /// <summary>The next pass finds the same Task, and nothing is written when nothing changed.</summary>
    [Fact]
    public async Task TheSameLines_WriteNothingMore()
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        var rows = world.World.Table.Snapshot();

        (await world.KeepAsync(1, Far)).Should().Be(new RenewalPassCounts());

        world.Sent.Should().ContainSingle();
        world.World.Table.Snapshot().Should().Be(rows);
    }

    [Theory]
    [InlineData("before-the-create")]
    [InlineData("after-the-create")]
    public async Task AStopAroundTheCreate_EndsInTheSameTask(string at)
    {
        var world = await World.CreateAsync();
        if (at == "before-the-create")
            world.WriteFault = new TimeoutException("the create");
        else
            world.World.Table.WriteFaultOf = _ => world.Sent.Count > 0 ? new TimeoutException("the store") : null;

        (await world.KeepAsync(0, Far)).FindingTasksNotDone.Should().Be(1);
        (await world.KeptAsync())!.State.Should().Be(States.Making);
        world.WriteFault = null;
        world.World.Table.WriteFaultOf = null;
        await world.KeepAsync(1, Far);

        world.Stored.Events.Should().ContainSingle();
        world.TheTask.Id.Should().Be(RenewalFindingTasks.TaskIdOf(RightA, 1));
        world.AssignedTo.Should().Be(MissWorld.ParalegalContact);
        (await world.KeptAsync()).Should().Match<RenewalFindingTaskRow>(k => k.State == States.Made && k.Generation == 1 && k.Assigned == MissWorld.ParalegalContact);
    }

    [Fact]
    public async Task ADeletedTask_IsMadeOnceMore_WithTheNextGeneration()
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        world.Stored.Events.Clear();

        await world.KeepAsync(1, Far);
        await world.KeepAsync(2, Far);

        world.Task(1).Should().BeNull();
        world.Task(2)!.GetAttributeValue<string>("sprk_closuregroup").Should().Be(RenewalFindingTasks.MarkOf(RightA, 2));
        world.Sent.Should().HaveCount(2);
        (await world.KeptAsync())!.Generation.Should().Be(2);
    }

    [Fact]
    public async Task ADeletedTask_WithNothingLeft_StaysGone()
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        world.Stored.Events.Clear();

        await world.KeepAsync(1);

        world.Stored.Events.Should().BeEmpty();
        (await world.LinesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task WithoutAnOwner_NothingIsMade()
    {
        var world = await World.CreateAsync();
        world.Ownership.TeamId = null;

        (await world.KeepAsync(0, Far)).Should().Be(new RenewalPassCounts { FindingTasksWithoutOwner = 1 });

        world.Sent.Should().BeEmpty();
        (await world.KeptAsync()).Should().BeNull();
    }

    /// <summary>The line has the pass, the right and the code of the answer, and no other id.</summary>
    [Fact]
    public async Task WithoutAnOwner_TheLineSaysWhichPassWhichRightAndWhy()
    {
        var world = await World.CreateAsync();
        world.Ownership.AnswerFor = _ => RecordOwnerResolution.Refused(RecordOwnerRefusal.ParentUnresolved, $"the parent sprk_ipright {Guid.NewGuid():D} A name");

        await world.KeepAsync(0, Far);

        var line = world.Stored.Log.Text.Split('\n').Where(l => l.Contains("was not made", StringComparison.Ordinal)).Should().ContainSingle().Subject;
        line.Should().Contain(RenewalCheckSweep.PassIdOf((await world.TickAsync()).PassStartedOn)).And.Contain(RightA.ToString("D")).And.Contain("record_owner_parent_unresolved").And.NotContain("A name");
        System.Text.RegularExpressions.Regex.Count(line, "[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}").Should().Be(1);
    }

    /// <summary>A Task that is there stays as it is when no owner is given: nothing asks for one.</summary>
    [Fact]
    public async Task WithoutAnOwner_ATaskThatIsThereStays()
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        world.Ownership.TeamId = null;
        var before = World.Bytes(world.TheTask);

        (await world.KeepAsync(1, Far)).FindingTasksWithoutOwner.Should().Be(0);

        World.Bytes(world.TheTask).Should().Be(before);
    }

    /// <summary>The owner is asked for as for every Task of the right: as a child of the right, with nobody named as the one who asks.</summary>
    [Fact]
    public async Task ATaskOfASecureRight_IsOwnedAsItsOtherTasks()
    {
        var team = Guid.NewGuid();
        var world = await World.CreateAsync();
        world.Ownership.AnswerFor = c =>
            c.Parents.Any(p => p.EntityLogicalName == "sprk_ipright" && p.RecordId == RightA) ? RecordOwnerResolution.Owned(team) with { IsSecureOwner = true } : null;

        await world.KeepAsync(0, Far);

        world.TheTask.GetAttributeValue<EntityReference>("ownerid").Should().Be(new EntityReference("team", team));
        world.Ownership.Requests.Should().OnlyContain(r => r.RequestedBy == null);
    }

    /// <summary>The after-create step gives it the family of the right; the matter and the project of the right are never on it.</summary>
    [Fact]
    public async Task TheMatterAndTheProject_AreNeverFilled()
    {
        var world = await World.CreateAsync();
        world.Right["sprk_projectid"] = new EntityReference("sprk_project", World.Project);

        await world.KeepAsync(0, Far);
        NoMatterOrProject(world);
        world.TheTask.GetAttributeValue<EntityReference>("sprk_regardingipfamily").Id.Should().Be(World.Family, "the step after the create ran");
        await world.KeepAsync(1, Far, FarGrace);
        NoMatterOrProject(world);
        world.Close(EventStatusCode.Completed);
        await world.KeepAsync(2, Far);
        NoMatterOrProject(world);
        world.Status.Should().Be(EventStatusCode.Open);

        static void NoMatterOrProject(World world)
        {
            world.TheTask.Attributes.Should().NotContain(a => a.Value is EntityReference && (((EntityReference)a.Value).Id == World.Matter || ((EntityReference)a.Value).Id == World.Project));
            world.TheTask.Attributes.Keys.Should().NotContain(["sprk_regardingmatter", "sprk_regardingproject", "sprk_regardingrecordid"]);
        }
    }

    // ── The text ──

    [Fact]
    public async Task OtherLines_ChangeTheTextOnly()
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        world.Change("sprk_priority", new OptionSetValue(3));
        world.Change("sprk_duedate", new DateTime(2027, 1, 20));

        await world.KeepAsync(1, Far, Second);

        world.Sent[^1].Attributes.Keys.Should().Equal("sprk_description");
        world.Text.Should().Be(RenewalFindingText.Of([Far, Second]));
        world.TheTask.GetAttributeValue<OptionSetValue>("sprk_priority").Value.Should().Be(3);
        Due(world).Should().Be(new LocalDate(2027, 1, 20));
    }

    [Fact]
    public async Task APersonsText_IsNotRead_AndStaysUntilTheLinesChange()
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        world.Change("sprk_description", "a note");

        await world.KeepAsync(1, Far);
        world.Text.Should().Be("a note");
        await world.KeepAsync(2, Far, Second);
        world.Text.Should().Be(RenewalFindingText.Of([Far, Second]));

        world.Stored.Queries.Where(q => q.EntityName == "sprk_event").Should().OnlyContain(q => !q.ColumnSet.Columns.Contains("sprk_description"));
    }

    // ── The end, and again ──

    [Fact]
    public async Task NothingLeft_CompletesTheTask()
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);

        (await world.KeepAsync(1)).Should().Be(new RenewalPassCounts { FindingTasksClosed = 1 });

        world.Status.Should().Be(EventStatusCode.Completed);
        world.Sent[^1].Attributes.Keys.Should().BeEquivalentTo(["statuscode", "statecode"]);
        (await world.LinesAsync()).Should().BeEmpty();
        (await world.KeepAsync(2)).Should().Be(new RenewalPassCounts());
        world.Sent.Should().HaveCount(2);
    }

    [Theory]
    [InlineData(EventStatusCode.Completed)]
    [InlineData(EventStatusCode.Closed)]
    [InlineData(EventStatusCode.Transferred)]
    public async Task ATaskClosedTooEarly_IsOpenedAgain_WithTodayAsItsDate(int status)
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        world.Change("sprk_rescheduledby", new EntityReference("contact", MissWorld.ContactA));
        world.Close(status);

        (await world.KeepAsync(3, Far)).Should().Be(new RenewalPassCounts { FindingTasksReopened = 1 });

        world.Status.Should().Be(EventStatusCode.Open);
        world.TheTask.GetAttributeValue<OptionSetValue>("statecode").Value.Should().Be(EventStatusCode.StateActive);
        world.TheTask["sprk_completeddate"].Should().BeNull();
        world.TheTask["sprk_rescheduledby"].Should().BeNull("the check moved the date, and no person");
        Due(world).Should().Be(Today.PlusDays(3));
        world.Text.Should().Be(RenewalFindingText.Of([Far]));
        world.Stored.Events.Should().ContainSingle();
        world.Sent.Should().HaveCount(2, "it is one write");
    }

    [Theory]
    [InlineData(EventStatusCode.OnHold)]
    [InlineData(EventStatusCode.Reassigned)]
    public async Task ATaskThatIsStillWork_KeepsItsStatus(int status)
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        world.Close(status);

        await world.KeepAsync(1, Far, Second);

        world.Status.Should().Be(status);
        world.Text.Should().Be(RenewalFindingText.Of([Far, Second]));
    }

    // ── A cancel ──

    /// <summary>A line that was on the cancelled Task comes back on its own day.</summary>
    [Theory]
    [InlineData(-5, 7)]
    [InlineData(30, 7)]
    [InlineData(31, 1)]
    [InlineData(40, 10)]
    [InlineData(44, 14)]
    [InlineData(100, 14)]
    [InlineData(null, 14)]
    [InlineData(100, 14, EventStatusCode.NoFurtherAction)]
    [InlineData(30, 7, EventStatusCode.NoFurtherAction)]
    public async Task ACancel_IsRespectedUntilTheDay(int? dateAfter, int days, int status = EventStatusCode.Cancelled)
    {
        var line = new RenewalFindingLine(1, RenewalMembers.Due, dateAfter is { } d ? Today.PlusDays(d + 1) : null);
        var world = await World.CreateAsync();
        await world.KeepAsync(0, line);
        world.Close(status);

        for (var day = 1; day < 1 + days; day++)
        {
            (await world.KeepAsync(day, line)).Should().Be(new RenewalPassCounts { FindingLinesQuiet = 1 });
            world.Status.Should().Be(status);
        }

        world.Sent.Should().ContainSingle();
        (await world.KeptAsync())!.State.Should().Be(States.Quieted);
        (await world.KeepAsync(1 + days, line)).Should().Be(new RenewalPassCounts { FindingTasksReopened = 1 });
        world.Status.Should().Be(EventStatusCode.Open);
        Due(world).Should().Be(Today.PlusDays(1 + days));
        (await world.KeptAsync())!.State.Should().Be(States.Made);
        (await world.LinesAsync()).Should().Equal((1, RenewalMembers.Due, null));
    }

    [Fact]
    public async Task WhileQuiet_ANewLineOpensTheTask_WithThatLineOnly()
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        world.Close(EventStatusCode.Cancelled);

        (await world.KeepAsync(1, Far, Second)).Should().Be(new RenewalPassCounts { FindingTasksReopened = 1, FindingLinesQuiet = 1 });

        world.Text.Should().Be(RenewalFindingText.Of([Second]));
        (await world.LinesAsync()).Should().Equal((1, RenewalMembers.Due, Today.PlusDays(15)), (2, RenewalMembers.Due, null));
        await world.KeepAsync(2, Far, Second);
        world.Text.Should().Be(RenewalFindingText.Of([Second]));
        await world.KeepAsync(15, Far, Second);
        world.Text.Should().Be(RenewalFindingText.Of([Far, Second]));
    }

    [Fact]
    public async Task WhileQuiet_AnotherShownDate_BringsTheLineBack()
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far, FarGrace);
        world.Close(EventStatusCode.Cancelled);
        await world.KeepAsync(1, Far, FarGrace);
        var moved = Far with { ShownDate = Far.ShownDate!.Value.PlusDays(1) };

        await world.KeepAsync(2, moved, FarGrace);

        world.Status.Should().Be(EventStatusCode.Open);
        world.Text.Should().Be(RenewalFindingText.Of([moved]));
    }

    /// <summary>A line that is not found for a day and then again is as quiet as before.</summary>
    [Fact]
    public async Task AQuietLine_StaysQuietWhenItWasGoneForADay()
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        world.Close(EventStatusCode.Cancelled);
        await world.KeepAsync(1, Far);

        await world.KeepAsync(2);
        await world.KeepAsync(3, Far);

        world.Status.Should().Be(EventStatusCode.Cancelled);
        world.Sent.Should().ContainSingle();
    }

    [Fact]
    public async Task ACancelledTask_WithNothingLeft_IsLeftAlone()
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        world.Close(EventStatusCode.Cancelled);

        (await world.KeepAsync(1)).Should().Be(new RenewalPassCounts());

        world.Status.Should().Be(EventStatusCode.Cancelled);
        world.Sent.Should().ContainSingle();
    }

    [Fact]
    public async Task ASecondCancel_QuietsTheLinesOfThatTime()
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        world.Close(EventStatusCode.Cancelled);
        await world.KeepAsync(1, Far, Second);
        world.Close(EventStatusCode.Cancelled);

        (await world.KeepAsync(5, Far, Second)).FindingLinesQuiet.Should().Be(2);

        (await world.LinesAsync()).Should().Equal((1, RenewalMembers.Due, Today.PlusDays(15)), (2, RenewalMembers.Due, Today.PlusDays(19)));
        world.Status.Should().Be(EventStatusCode.Cancelled);
    }

    /// <summary>The cancel is stored before the Task is opened again, so a stop in between does not lose it.</summary>
    [Fact]
    public async Task ACancel_IsNotLost_WhenTheNextWriteFails()
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        world.Close(EventStatusCode.Cancelled);
        world.WriteFault = new TimeoutException("the update");

        (await world.KeepAsync(1, Far, Second)).FindingTasksNotDone.Should().Be(1);
        world.WriteFault = null;
        await world.KeepAsync(2, Far, Second);

        world.Text.Should().Be(RenewalFindingText.Of([Second]));
        (await world.LinesAsync()).Should().Contain((1, RenewalMembers.Due, Today.PlusDays(15)), "the quiet time counts from the pass that saw the cancel");
    }

    /// <summary>The state that is stored before the Task is opened again makes a cancel after it a new one, also when the store after the write failed.</summary>
    [Fact]
    public async Task ACancelOfATaskOpenedAgain_IsNotLost_WhenTheStoreFails()
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        world.Close(EventStatusCode.Cancelled);
        await world.KeepAsync(1, Far);
        world.World.Table.WriteFaultOf = _ => world.Sent.Count > 1 ? new TimeoutException("the store") : null;
        (await world.KeepAsync(15, Far, Second)).FindingTasksNotDone.Should().Be(1);
        world.Status.Should().Be(EventStatusCode.Open);
        world.World.Table.WriteFaultOf = null;
        world.Close(EventStatusCode.Cancelled);

        await world.KeepAsync(16, Far, Second);

        world.Status.Should().Be(EventStatusCode.Cancelled);
        (await world.LinesAsync()).Should().Equal((1, RenewalMembers.Due, Today.PlusDays(30)), (2, RenewalMembers.Due, Today.PlusDays(30)));
    }

    /// <summary>The same for a line that was added to an open Task, also when a person had opened that Task again after a cancel.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACancelAfterALineWasAdded_IsNotLost_WhenTheStoreFails(bool openedByAPerson)
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        if (openedByAPerson)
        {
            world.Close(EventStatusCode.Cancelled);
            await world.KeepAsync(1, Far);
            world.Close(EventStatusCode.Open);
        }

        var sent = world.Sent.Count;
        world.World.Table.WriteFaultOf = _ => world.Sent.Count > sent ? new TimeoutException("the store") : null;
        (await world.KeepAsync(2, Far, Second)).FindingTasksNotDone.Should().Be(1);
        world.Text.Should().Be(RenewalFindingText.Of([Far, Second]));
        world.World.Table.WriteFaultOf = null;
        world.Close(EventStatusCode.Cancelled);

        await world.KeepAsync(3, Far, Second);

        world.Status.Should().Be(EventStatusCode.Cancelled);
        (await world.LinesAsync()).Should().Equal((1, RenewalMembers.Due, Today.PlusDays(17)), (2, RenewalMembers.Due, Today.PlusDays(17)));
    }

    /// <summary>A line that could not be added to an open Task was seen by nobody, so a cancel is not about it.</summary>
    [Fact]
    public async Task ALineThatWasNotAdded_ComesBackAfterACancel()
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        var (kept, lines) = (await world.KeptAsync(), await world.LinesAsync());
        world.BeforeWrite = () =>
        {
            world.BeforeWrite = null;
            throw new TimeoutException("the update");
        };
        (await world.KeepAsync(1, Far, Second)).FindingTasksNotDone.Should().Be(1);
        (await world.KeptAsync()).Should().Be(kept);
        (await world.LinesAsync()).Should().Equal(lines);
        world.Close(EventStatusCode.Cancelled);

        await world.KeepAsync(2, Far, Second);

        world.Status.Should().Be(EventStatusCode.Open);
        world.Text.Should().Be(RenewalFindingText.Of([Second]));
    }

    /// <summary>When the Task could not be opened again, a line that nobody saw is not taken for a cancelled one, also when the pass is being stopped.</summary>
    [Theory]
    [InlineData("version")]
    [InlineData("fault")]
    [InlineData("stop")]
    public async Task ALineThatNobodySaw_IsNotQuiet_WhenTheTaskWasNotOpened(string why)
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        world.Close(EventStatusCode.Cancelled);
        await world.KeepAsync(1, Far);
        var (kept, lines) = (await world.KeptAsync(), await world.LinesAsync());
        using var stop = new CancellationTokenSource();
        world.BeforeWrite = () =>
        {
            world.BeforeWrite = null;
            if (why == "version")
                world.Change("sprk_priority", new OptionSetValue(3));
            else if (why == "fault")
                throw new TimeoutException("the update");
            else
                stop.Cancel();
            stop.Token.ThrowIfCancellationRequested();
        };

        var work = new RenewalFindingWork(RightA, () => [Far, Second], await world.World.RowsAsync(), Today.PlusDays(2));
        var tick = await world.TickAsync();
        try
        {
            await world.Tasks().KeepAsync(work, tick, stop.Token);
        }
        catch (OperationCanceledException) when (why == "stop")
        {
        }

        (await world.KeptAsync()).Should().Be(kept);
        (await world.LinesAsync()).Should().Equal(lines);
        await world.KeepAsync(3, Far, Second);
        world.Text.Should().Be(RenewalFindingText.Of([Second]));
    }

    /// <summary>A person who opens the Task again ends the quiet time of its lines.</summary>
    [Fact]
    public async Task ATaskAPersonOpensAgain_ShowsItsLines_AndStaysOpen()
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        world.Close(EventStatusCode.Cancelled);
        await world.KeepAsync(1, Far);
        world.Close(EventStatusCode.Open);

        (await world.KeepAsync(2, Far)).Should().Be(new RenewalPassCounts());

        world.Status.Should().Be(EventStatusCode.Open);
        world.Text.Should().Be(RenewalFindingText.Of([Far]));
        (await world.LinesAsync()).Should().Equal((1, RenewalMembers.Due, null));
        await world.KeepAsync(3, Far, Second);
        world.Text.Should().Be(RenewalFindingText.Of([Far, Second]));
        (await world.KeepAsync(4)).FindingTasksClosed.Should().Be(1);
    }

    // ── A right that was not checked ──

    /// <summary>The Task is not completed while a part of the right was not checked, and a quiet line stays quiet after its day until a pass can say whether it is left.</summary>
    [Fact]
    public async Task WhileTheRightIsNotChecked_NothingIsCompleted_AndNoQuietLineGoes()
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);

        await world.KeepAsync(1, notChecked: true);
        world.Status.Should().Be(EventStatusCode.Open);
        (await world.LinesAsync()).Should().Equal((1, RenewalMembers.Due, null));

        world.Close(EventStatusCode.Cancelled);
        await world.KeepAsync(2, Far);
        await world.KeepAsync(16, notChecked: true);
        (await world.LinesAsync()).Should().Equal((1, RenewalMembers.Due, Today.PlusDays(16)));
        world.Status.Should().Be(EventStatusCode.Cancelled);

        world.Close(EventStatusCode.Open);
        await world.KeepAsync(17, notChecked: true);
        world.Status.Should().Be(EventStatusCode.Open);
        (await world.LinesAsync()).Should().HaveCount(1);
        (await world.KeepAsync(18)).FindingTasksClosed.Should().Be(1);
    }

    /// <summary>
    /// A person opens the Task again while the right is not checked: the lines it had are shown again, a new one comes beside them, and a cancel after that is a new one.
    /// </summary>
    [Fact]
    public async Task OpenedAgainByAPerson_WhileNotChecked_ShowsTheOldLinesAndANewOne()
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Second);
        world.Close(EventStatusCode.Cancelled);
        await world.KeepAsync(1, Second);
        world.Close(EventStatusCode.Open);

        await world.KeepAsync(2, notChecked: true, Far);

        world.Status.Should().Be(EventStatusCode.Open);
        world.Text.Should().Be(RenewalFindingText.Of([Far, Second]));
        (await world.LinesAsync()).Should().OnlyContain(l => l.Item3 == null).And.HaveCount(2);
        world.Close(EventStatusCode.Cancelled);
        await world.KeepAsync(30, notChecked: true, Far);
        world.Status.Should().Be(EventStatusCode.Cancelled);
        (await world.LinesAsync()).Should().OnlyContain(l => l.Item3 != null).And.HaveCount(2);
    }

    /// <summary>With the real comparison: while the history of the right cannot be read nothing is compared, so what was found stays on the Task and the Task stays open.</summary>
    [Fact]
    public async Task AHistoryThatCannotBeRead_TakesNoLineAway()
    {
        const string Line = "Renewal period 1, payment task, due 16 February 2027.";
        var world = await World.CreateAsync();
        await AddDeletedPaymentAsync(world);
        await world.PassAsync();
        await world.PassAsync(1);
        world.Text.Should().Contain(Line);
        world.Stored.Unavailable("renewal");

        for (var day = 2; day < 6; day++)
        {
            var counts = (await world.PassAsync(day)).Counts;

            counts.FindingTasksClosed.Should().Be(0, "day {0}", day);
            counts.FindingTasksReopened.Should().Be(0, "day {0}", day);
            world.Status.Should().Be(EventStatusCode.Open, "day {0}", day);
            world.Text.Should().Contain(Line, "day {0}", day);
        }
    }

    /// <summary>With the real comparison: what was found stays on the Task while a Task that nothing places keeps the period from being checked.</summary>
    [Fact]
    public async Task ATaskThatNothingPlaces_TakesNoLineAway()
    {
        var world = await World.CreateAsync();
        await AddDeletedPaymentAsync(world);
        await world.PassAsync();
        await world.PassAsync(1);
        var before = world.Text;
        before.Should().Contain("Renewal period 1, payment task, due 16 February 2027.");
        var unplaced = world.Stored.AddTask("period:1/due", change: r => r["sprk_intentkey"] = "a key of no run");
        unplaced["sprk_ruleversion"] = "2";

        (await world.PassAsync(2)).Counts.CouldNotCheck.Should().Be(1);

        (await world.World.FindingsAsync()).Should().BeEmpty();
        world.Status.Should().Be(EventStatusCode.Open);
        world.Text.Should().Contain("Renewal period 1, payment task, due 16 February 2027.");
        world.Stored.Events.Remove(unplaced.Id);
        await world.PassAsync(3);
        await world.PassAsync(4);
        world.Text.Should().Be(before);
        world.Stored.Events.Values.Count(r => r.GetAttributeValue<string>("sprk_eventname") == RenewalFindingText.Title).Should().Be(1);
    }

    // ── One kind after another ──

    /// <summary>With the real comparison, over three passes: another kind about the same Task, seen for the first time, neither completes the Task nor opens it again.</summary>
    [Fact]
    public async Task AnotherKind_LeavesTheTaskAsItIs()
    {
        var world = await World.CreateAsync();
        await world.World.AddPeriodAsync();
        var row = world.Stored.Table(IpRenewalPeriodWriter.Table).Values.Single();
        row[IpRenewalPeriodWriter.DueDateColumn] = new DateTime(2027, 5, 5);
        await world.PassAsync();
        await world.PassAsync(1);
        (await world.World.FindingsAsync()).Should().Equal((Codes.OtherDueDate, (int?)1));
        var before = World.Bytes(world.TheTask);

        row[IpRenewalPeriodWriter.DueDateColumn] = new DateTime(2027, 2, 16);
        world.Stored.AddTask("period:1/due");
        for (var day = 2; day < 5; day++)
        {
            await world.PassAsync(day);
            (await world.World.FindingsAsync()).Should().Equal((Codes.DuplicateTask, (int?)1));
            World.Bytes(world.TheTask).Should().Be(before);
        }

        world.Sent.Should().ContainSingle();
    }

    /// <summary>With the real comparison: an outcome that is recorded, and with it the next period as the expected one, changes no byte of a Task that shows the line, and ends no quiet time.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOutcomeThatIsRecorded_ChangesNothing(bool quiet)
    {
        var world = await World.CreateAsync();
        await world.World.AddPeriodAsync(without: RenewalMembers.Due);
        var row = world.Stored.Table(IpRenewalPeriodWriter.Table).Values.Single();
        row[IpRenewalPeriodWriter.DueDateColumn] = new DateTime(2027, 5, 5);
        await world.PassAsync();
        await world.PassAsync(1);
        world.Text.Should().Contain("Renewal period 1, payment task, due 16 February 2027.").And.NotContain("May");
        if (quiet)
        {
            world.Close(EventStatusCode.Cancelled);
            await world.PassAsync(2);
        }

        var before = World.Bytes(world.TheTask);
        var lines = await world.LinesAsync();
        row[IpRenewalPeriodWriter.OutcomeColumn] = new OptionSetValue((int)IpFactCodes.OutcomePaid);
        world.World.StateItsRows();
        for (var day = 3; day < 7; day++)
        {
            await world.PassAsync(day);
            (await world.World.FindingsAsync()).Should().Contain(f => f.Period == 1);
            (await world.World.RowsAsync()).Slot(RenewalCheckServiceWorld.Key(world.World.Slot))!.ExpectedPeriod.Should().Be(2);
            World.Bytes(world.TheTask).Should().Be(before);
            (await world.LinesAsync()).Should().Equal(lines);
        }
    }

    // ── No kind of finding can be told from the Task ──

    /// <summary>Two findings of other kinds, reasons and dates about one Task: the same Task in every column, before and after a cancel, and the same day it comes back.</summary>
    [Theory]
    [InlineData(Codes.ContradictsPayment, RenewalMembers.Row, Codes.OtherDueDate, RenewalMembers.Due)]
    [InlineData(Codes.Deleted, RenewalMembers.Row, Codes.OtherDueDate, RenewalMembers.Due)]
    [InlineData(Codes.Deleted, RenewalMembers.Due, Codes.TaskChangedOutside, RenewalMembers.Due)]
    public async Task TwoKinds_GiveTheSameTask_InEveryColumn(string one, string itsMember, string other, string otherMember)
    {
        var first = await HistoryAsync(one, itsMember, "paid", new(2027, 5, 5));
        var second = await HistoryAsync(other, otherMember, null, new(2028, 1, 1));

        first.Should().Equal(second);
        first[^1].Should().Contain($"statuscode={EventStatusCode.Open}");
        first.Should().HaveCount(17).And.OnlyHaveUniqueItems(because: "each state is of its own day");

        static async Task<List<string>> HistoryAsync(string code, string member, string? reason, LocalDate rowDate)
        {
            var world = await World.CreateAsync();
            var task = world.Stored.AddTask("period:1/due").Id;
            var states = new List<string>();
            for (var day = 0; day < 17; day++)
            {
                if (day == 1)
                    world.Close(EventStatusCode.Cancelled);
                await KeepFindingAsync(world, day, code, member, reason, rowDate, task);
                states.Add($"{day}\n" + World.Bytes(world.TheTask));
            }

            return states;
        }
    }

    /// <summary>The quiet time belongs to the period and the member: another state of the Task's own seal does not end it.</summary>
    [Fact]
    public async Task WhileQuiet_AnotherStateOfTheSeal_BringsNothingBack()
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        world.Close(EventStatusCode.Cancelled);
        await world.KeepAsync(1, Far);

        foreach (var (day, code) in new[] { (2, Codes.TaskChangedOutside), (3, Codes.TaskHasNoSeal), (4, Codes.TaskMadeBeforeSeal) })
        {
            (await world.KeepAsync(day, Far with { SealCode = code })).Should().Be(new RenewalPassCounts { FindingLinesQuiet = 1 });
            world.Status.Should().Be(EventStatusCode.Cancelled);
        }

        await world.KeepAsync(15, Far with { SealCode = Codes.TaskChangedOutside });
        world.Text.Should().Be(RenewalFindingText.Of([Far with { SealCode = Codes.TaskChangedOutside }]));
    }

    /// <summary>A date that is not known now ends no quiet time.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhileQuiet_ADateThatIsNotKnown_BringsNothingBack(bool now)
    {
        var world = await World.CreateAsync();
        var unknown = Far with { ShownDate = null };
        await world.KeepAsync(0, now ? Far : unknown);
        world.Close(EventStatusCode.Cancelled);
        await world.KeepAsync(1, now ? Far : unknown);

        await world.KeepAsync(2, now ? unknown : Far);

        world.Status.Should().Be(EventStatusCode.Cancelled);
        world.Sent.Should().ContainSingle();
    }

    /// <summary>What the renewal row says now, and which kind is found, do not end the quiet time; another date of the Task does.</summary>
    [Fact]
    public async Task WhileQuiet_OnlyTheDateOfTheTaskCounts()
    {
        var world = await World.CreateAsync();
        var task = world.Stored.AddTask("period:1/due");
        await KeepFindingAsync(world, 0, Codes.NeedsConfirming, RenewalMembers.Due, null, new(2027, 2, 16));
        world.Close(EventStatusCode.Cancelled);

        await KeepFindingAsync(world, 1, Codes.ContradictsPayment, RenewalMembers.Row, "paid", new(2027, 6, 1));
        await KeepFindingAsync(world, 2, Codes.DuplicateTask, RenewalMembers.Due, "another", new(2028, 6, 1));
        world.Status.Should().Be(EventStatusCode.Cancelled);

        task[EventStateColumns.DueDate] = new DateTime(2027, 2, 17);
        await KeepFindingAsync(world, 3, Codes.NeedsConfirming, RenewalMembers.Due, null, new(2027, 2, 16));
        world.Status.Should().Be(EventStatusCode.Open);
        world.Text.Should().Contain("due 17 February 2027");
    }

    // ── Whose Task it is ──

    [Theory]
    [InlineData("mark")]
    [InlineData("no-mark")]
    [InlineData("creator")]
    [InlineData("on-behalf")]
    [InlineData("right")]
    [InlineData("no-right")]
    public async Task ATaskThatIsNotTheChecksOwn_IsLeftAlone(string how)
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        var (column, value) = how switch
        {
            "mark" => ("sprk_closuregroup", (object?)RenewalFindingTasks.MarkOf(RightA, 2)),
            "no-mark" => ("sprk_closuregroup", null),
            "creator" => ("createdby", new EntityReference("systemuser", RenewalCheckReaderWorld.Person)),
            "on-behalf" => ("createdonbehalfby", new EntityReference("systemuser", RenewalCheckReaderWorld.Person)),
            "right" => ("sprk_regardingipright", new EntityReference("sprk_ipright", RenewalCheckReaderWorld.RightB)),
            _ => ("sprk_regardingipright", null),
        };
        world.Change(column, value);
        var before = World.Bytes(world.TheTask);
        var rows = world.World.Table.Snapshot();

        (await world.KeepAsync(1, Far, Second)).Should().Be(new RenewalPassCounts { FindingTasksNotOwn = 1 });
        (await world.KeepAsync(2)).Should().Be(new RenewalPassCounts { FindingTasksNotOwn = 1 });

        World.Bytes(world.TheTask).Should().Be(before);
        world.World.Table.Snapshot().Should().Be(rows);
        world.Stored.Events.Should().ContainSingle();
    }

    [Theory]
    [InlineData("another-id")]
    [InlineData("a-persons-row")]
    public async Task AStoredRowThatDoesNotAgree_IsHandsOff(string how)
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        var row = world.World.Table.Rows.Single(r => ((OptionSetValue)r["sprk_kind"]).Value == (int)RenewalCheckRowKind.FindingTask);
        if (how == "another-id")
            world.World.Table.Change(row.Id, RenewalCheckReaderWorld.App, ("sprk_findingtaskid", Guid.NewGuid().ToString("D")));
        else
            world.World.Table.Change(row.Id, RenewalCheckReaderWorld.Person);

        (await world.KeepAsync(1, Far, Second)).Should().Be(new RenewalPassCounts { FindingTasksNotOwn = 1 });

        world.Sent.Should().ContainSingle();
    }

    /// <summary>A Task a person made with the same title, and the right's renewal Tasks, are never written.</summary>
    [Fact]
    public async Task OtherTasksOfTheRight_AreNeverWritten()
    {
        var (world, tasks) = await FoundAsync();
        var persons = world.Stored.Put(new Entity("sprk_event", Guid.NewGuid())
        {
            ["sprk_eventname"] = RenewalFindingText.Title,
            ["sprk_regardingipright"] = new EntityReference("sprk_ipright", RightA),
            ["sprk_eventtype_ref"] = new EntityReference("sprk_eventtype_ref", EventTypeRef.Task),
            ["statuscode"] = new OptionSetValue(EventStatusCode.Open),
        }, RenewalCheckReaderWorld.Person);
        var before = tasks.All.Append(persons).Select(World.Bytes).ToList();

        await world.PassAsync();
        await world.PassAsync(1);
        world.Close(EventStatusCode.Cancelled);
        await world.PassAsync(2);

        tasks.All.Append(persons).Select(World.Bytes).Should().Equal(before);
        world.Sent.Should().OnlyContain(r => r.Id == world.TheTask.Id);
    }

    // ── Faults ──

    [Theory]
    [InlineData("at the write")]
    [InlineData("between the read and the write")]
    public async Task AChangeMeanwhile_WritesNothing_AndTheNextPassTriesAgain(string when)
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        void Change()
        {
            (world.BeforeWrite, world.BeforeMatterRead) = (null, null);
            world.Change("sprk_priority", new OptionSetValue(3));
        }

        if (when == "at the write")
            world.BeforeWrite = Change;
        else
            world.BeforeMatterRead = Change;

        (await world.KeepAsync(1, Far, Second)).FindingTasksNotDone.Should().Be(1);
        world.Text.Should().Be(RenewalFindingText.Of([Far]));

        await world.KeepAsync(2, Far, Second);
        world.Text.Should().Be(RenewalFindingText.Of([Far, Second]));
    }

    /// <summary>A fault of this step changes neither what the pass recorded nor its answer about the right.</summary>
    [Fact]
    public async Task AFault_LeavesTheRecord()
    {
        var (world, _) = await FoundAsync();
        await world.PassAsync();
        world.WriteFault = new TimeoutException("the create");

        var page = await world.PassAsync(1);

        page.Rights.Single().Code.Should().BeNull();
        page.Counts.FindingTasksNotDone.Should().Be(1);
        (await world.World.FindingsAsync()).Should().Contain((Codes.OtherDueDate, (int?)1));
        world.WriteFault = null;
        (await world.PassAsync(2)).Counts.FindingTasksMade.Should().Be(1);
    }

    [Fact]
    public async Task ACancellation_IsThrown()
    {
        var world = await World.CreateAsync();
        using var stop = new CancellationTokenSource();
        world.BeforeWrite = () =>
        {
            stop.Cancel();
            stop.Token.ThrowIfCancellationRequested();
        };
        var work = new RenewalFindingWork(RightA, () => [Far], await world.World.RowsAsync(), Today);
        var tick = await world.TickAsync();

        await world.Tasks().Invoking(t => t.KeepAsync(work, tick, stop.Token)).Should().ThrowAsync<OperationCanceledException>();
    }

    // ── The assignee ──

    [Fact]
    public async Task TheParalegalWhoReadsTheRight_IsAskedAboutTheRight()
    {
        var world = await World.CreateAsync();

        await world.KeepAsync(0, Far);
        await world.KeepAsync(1, Far);

        world.AssignedTo.Should().Be(MissWorld.ParalegalContact);
        world.People.AccessAsked.Should().Equal((MissWorld.UserP, "sprk_ipright", RightA));
        world.People.Journal.Should().Equal("external", "access");
        await world.KeepAsync(2, Far, Second);
        world.People.AccessAsked.Should().HaveCount(2, "every write of the Task asks again");
    }

    /// <summary>Being named on the matter proves nothing: a paralegal who cannot read the right is not assigned.</summary>
    [Theory]
    [InlineData("refused")]
    [InlineData("external")]
    [InlineData("no-user")]
    [InlineData("two-users")]
    public async Task APersonWhoMayNot_IsNotAssigned(string why)
    {
        var world = await World.CreateAsync();
        Refuse(world, why);

        (await world.KeepAsync(0, Far)).Should().Be(new RenewalPassCounts { FindingTasksMade = 1, FindingAssigneesRefused = 1, FindingTasksUnassigned = 1 });

        world.TheTask.Contains("sprk_assignedto").Should().BeFalse();
        world.Text.Should().Be(RenewalFindingText.Of([Far]));
    }

    [Theory]
    [InlineData("no-matter")]
    [InlineData("no-paralegal")]
    [InlineData("no-matter-row")]
    public async Task Nobody_IsUnassigned_AndCountedApart(string why)
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        if (why == "no-matter")
            world.Right.Attributes.Remove("sprk_matterid");
        else if (why == "no-paralegal")
            world.NameParalegal(null);
        else
            world.Stored.Table("sprk_matter").Clear();

        (await world.KeepAsync(1, Far)).Should().Be(new RenewalPassCounts { FindingAssigneesNone = 1, FindingTasksUnassigned = 1 });

        world.AssignedTo.Should().BeNull();
        world.Sent[^1].Attributes.Keys.Should().Equal("sprk_assignedto");
    }

    /// <summary>No answer changes nothing on the Task and is asked again.</summary>
    [Theory]
    [InlineData("right")]
    [InlineData("matter")]
    [InlineData("user")]
    [InlineData("external")]
    [InlineData("access")]
    public async Task NoAnswer_ChangesNothing_AndIsAskedAgain(string what)
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        NoAnswer(world, what);

        (await world.KeepAsync(1, Far, Second)).Should().Be(new RenewalPassCounts { FindingAssigneesNotAnswered = 1 });
        world.AssignedTo.Should().Be(MissWorld.ParalegalContact);
        world.Text.Should().Be(RenewalFindingText.Of([Far, Second]));
        Answer(world);
        world.People.AccessOf[MissWorld.UserP] = NotificationRecipientDecision.Refused;

        (await world.KeepAsync(2, Far, Second)).Should().Be(new RenewalPassCounts { FindingAssigneesRefused = 1, FindingTasksUnassigned = 1 });
        world.AssignedTo.Should().BeNull();
    }

    /// <summary>A person is named for a right that names its family.</summary>
    [Theory]
    [InlineData("none")]
    [InlineData("stamp")]
    [InlineData("fault")]
    public async Task ARightWithNoFamilyOfItsOwn_IsNoAnswer(string what)
    {
        var world = await World.CreateAsync();
        WithoutFamily(world, what);

        (await world.KeepAsync(0, Far)).Should().Be(new RenewalPassCounts { FindingTasksMade = 1, FindingAssigneesNotAnswered = 1, FindingTasksUnassigned = 1 });
        world.AssignedTo.Should().BeNull();

        world.FamilyFault = null;
        world.Right["sprk_familyid"] = new EntityReference("sprk_ipfamily", World.Family);
        await world.KeepAsync(1, Far);
        world.AssignedTo.Should().Be(MissWorld.ParalegalContact);
    }

    /// <summary>The Task keeps the person it has while there is no answer, and loses them at a definite no.</summary>
    [Theory]
    [InlineData("none")]
    [InlineData("stamp")]
    [InlineData("fault")]
    public async Task ARightWithNoFamilyOfItsOwn_ADefiniteNoWins(string what)
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        WithoutFamily(world, what);

        (await world.KeepAsync(1, Far, Second)).Should().Be(new RenewalPassCounts { FindingAssigneesNotAnswered = 1 });
        world.AssignedTo.Should().Be(MissWorld.ParalegalContact);

        Refuse(world, "refused");
        (await world.KeepAsync(2, Far, Second)).Should().Be(new RenewalPassCounts { FindingAssigneesRefused = 1, FindingTasksUnassigned = 1 });
        world.AssignedTo.Should().BeNull();
    }

    private static void WithoutFamily(World world, string what)
    {
        if (what == "fault")
        {
            world.FamilyFault = new TimeoutException("read");
            return;
        }

        world.Right.Attributes.Remove("sprk_familyid");
        if (what == "stamp")
            world.Right["sprk_regardingipfamily"] = new EntityReference("sprk_ipfamily", World.Family);
        else
            world.Right.Attributes.Remove("sprk_regardingipfamily");
    }

    [Fact]
    public async Task ANewTaskWithNoAnswer_IsUnassigned_AndAssignedByTheNextPass()
    {
        var world = await World.CreateAsync();
        NoAnswer(world, "matter");

        (await world.KeepAsync(0, Far)).Should().Be(new RenewalPassCounts { FindingTasksMade = 1, FindingAssigneesNotAnswered = 1, FindingTasksUnassigned = 1 });
        world.AssignedTo.Should().BeNull();
        Answer(world);
        await world.KeepAsync(1, Far);

        world.AssignedTo.Should().Be(MissWorld.ParalegalContact);
    }

    /// <summary>Another paralegal of the matter, and another matter of the right, are both a change.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnotherParalegal_IsAssigned(bool otherMatter)
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        world.NameParalegal(MissWorld.ContactA, otherMatter ? World.OtherMatter : World.Matter);

        await world.KeepAsync(1, Far);

        world.AssignedTo.Should().Be(MissWorld.ContactA);
        world.Sent[^1].Attributes.Keys.Should().Equal("sprk_assignedto");
        (await world.KeptAsync())!.Assigned.Should().Be(MissWorld.ContactA);
    }

    [Theory]
    [InlineData("refused")]
    [InlineData("nobody")]
    [InlineData("another")]
    public async Task AnAssigneeAPersonSet_Stays(string then)
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        world.Change("sprk_assignedto", new EntityReference("contact", MissWorld.ContactB));
        if (then == "refused")
            Refuse(world, "refused");
        else
            world.NameParalegal(then == "nobody" ? null : MissWorld.ContactA);

        await world.KeepAsync(1, Far, Second);
        await world.KeepAsync(2, Far);

        world.AssignedTo.Should().Be(MissWorld.ContactB);
    }

    /// <summary>The count says how the open Task stands after the pass, whoever left it so: not why the check itself named nobody.</summary>
    [Fact]
    public async Task TheUnassignedTasks_AreCountedAsTheyStand_InEveryPass()
    {
        var world = await World.CreateAsync();
        world.NameParalegal(null);
        (await world.KeepAsync(0, Far)).FindingTasksUnassigned.Should().Be(1);
        (await world.KeepAsync(1, Far)).Should().Be(new RenewalPassCounts { FindingAssigneesNone = 1, FindingTasksUnassigned = 1 }, "nothing was written, and it is still so");
        (await world.KeepAsync(2, notChecked: true)).FindingTasksUnassigned.Should().Be(1);

        world.Change("sprk_assignedto", new EntityReference("contact", MissWorld.ContactB));
        (await world.KeepAsync(3, Far)).Should().Be(new RenewalPassCounts { FindingAssigneesNone = 1 }, "a person assigned somebody");
        (await world.KeepAsync(4, notChecked: true)).FindingTasksUnassigned.Should().Be(0);

        world.NameParalegal(MissWorld.ParalegalContact);
        world.Change("sprk_assignedto", null);
        (await world.KeepAsync(5, Far)).Should().Be(new RenewalPassCounts(), "the check assigned it");
        world.Change("sprk_assignedto", null);
        (await world.KeepAsync(6, Far)).Should().Be(new RenewalPassCounts { FindingTasksUnassigned = 1 }, "a person cleared the assignee, and the check leaves it so");
        (await world.KeepAsync(7)).Should().Be(new RenewalPassCounts { FindingTasksClosed = 1 });
        (await world.KeepAsync(8)).FindingTasksUnassigned.Should().Be(0);
    }

    /// <summary>The rows of the lines that a kept write replaced are counted once, also when the lines are stored again because the Task changed meanwhile.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheRowsAKeptWriteReplaced_AreCountedOnce(bool taskChangesMeanwhile)
    {
        var world = await World.CreateAsync();
        var third = new RenewalFindingLine(3, RenewalMembers.Due, Today.PlusDays(2900));
        await world.KeepAsync(0, Far, Second);
        foreach (var line in world.World.Table.Rows.Where(r => ((OptionSetValue)r["sprk_kind"]).Value == (int)RenewalCheckRowKind.FindingLine).ToList())
            world.World.Table.Change(line.Id, RenewalCheckReaderWorld.Person);
        if (taskChangesMeanwhile)
            world.BeforeWrite = () => world.Change("sprk_name", "x");

        var counts = await world.KeepAsync(1, Far, Second, third);

        (counts.RowsReplaced, counts.FindingTasksNotDone).Should().Be((2, taskChangesMeanwhile ? 1 : 0));
        world.BeforeWrite = null;
        (await world.KeepAsync(2, Far, Second, third)).RowsReplaced.Should().Be(0);
    }

    /// <summary>What a write that was not kept would have replaced is counted by the pass that keeps it.</summary>
    [Fact]
    public async Task AWriteThatIsNotKept_CountsNoRow()
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        world.World.Table.Change(world.World.Table.Rows.Single(r => ((OptionSetValue)r["sprk_kind"]).Value == (int)RenewalCheckRowKind.FindingLine).Id, RenewalCheckReaderWorld.Person);
        world.World.Table.WriteFaultOf = _ => RenewalCheckWorld.Fault(RenewalCheckWorld.VersionMismatch);

        (await world.KeepAsync(1, Far)).Should().Be(new RenewalPassCounts { FindingTasksNotDone = 1 });

        world.World.Table.WriteFaultOf = null;
        (await world.KeepAsync(2, Far)).Should().Be(new RenewalPassCounts { RowsReplaced = 1 });
    }

    /// <summary>A stop between the write of the assignee and the store does not make the check's own assignee look like a person's.</summary>
    [Fact]
    public async Task AStopAfterTheAssigneeWasWritten_IsMadeGood()
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        world.NameParalegal(MissWorld.ContactA);
        world.World.Table.WriteFaultOf = _ => world.Sent.Count > 1 ? new TimeoutException("the store") : null;
        await world.KeepAsync(1, Far);
        world.AssignedTo.Should().Be(MissWorld.ContactA);
        world.World.Table.WriteFaultOf = null;
        world.NameParalegal(null);

        await world.KeepAsync(2, Far);
        await world.KeepAsync(3, Far);

        world.AssignedTo.Should().BeNull();
    }

    /// <summary>Nothing of the matter is kept or logged.</summary>
    [Fact]
    public async Task TheMatter_IsNowhere()
    {
        var world = await World.CreateAsync();
        await world.KeepAsync(0, Far);
        NoAnswer(world, "matter");
        await world.KeepAsync(1, Far, Second);
        Answer(world);
        Refuse(world, "refused");
        await world.KeepAsync(2, Far);

        var id = World.Matter.ToString("D");
        world.World.Table.Snapshot().Should().NotContain(id);
        World.Bytes(world.TheTask).Should().NotContain(id);
        world.Stored.Log.Text.Should().Contain(RightA.ToString("D")).And.NotContainEquivalentOf(id).And.NotContainEquivalentOf("matter");
    }

    // ── What is there ──

    /// <summary>A right whose period 1 has a payment Task with another date than the rule gives.</summary>
    private static async Task<(World World, RenewalCheckServiceWorld.PeriodTasks Tasks)> FoundAsync()
    {
        var world = await World.CreateAsync();
        return (world, await AddOtherDateAsync(world.World));
    }

    private static Task<RenewalCheckServiceWorld.PeriodTasks> AddOtherDateAsync(RenewalCheckServiceWorld world) => world.AddPeriodAsync((member, row) =>
    {
        if (member == RenewalMembers.Due)
            row[EventStateColumns.DueDate] = new DateTime(2027, 2, 10);
    });

    /// <summary>Period 1 as a trusted run made it, whose payment Task is gone.</summary>
    private static async Task AddDeletedPaymentAsync(World world)
    {
        var tasks = await world.World.AddPeriodAsync();
        world.Stored.AddAction();
        world.World.AddRunOf(tasks);
        world.Stored.Events.Remove(tasks.Due.Id);
    }

    private static async Task KeepFindingAsync(World world, int day, string code, string member, string? reason, LocalDate rowDate, Guid? row = null)
    {
        world.World.Clock.SetUtcNow(RenewalCheckServiceWorld.Day1.AddDays(day));
        var right = await world.Stored.RightAsync();
        var finding = new RenewalFindingRow(Guid.NewGuid(), RenewalCheckServiceWorld.Key("AU"), code)
        {
            Period = 1,
            Member = member,
            Reason = reason,
            RowId = row,
            DueDate = rowDate,
            StoredDate = rowDate,
            FirstSeenOn = RenewalCheckServiceWorld.Day1,
            PassesSeen = 2,
        };
        var rows = await world.World.RowsAsync();
        await world.Tasks().KeepAsync(
            new RenewalFindingWork(
                RightA,
                () => RenewalFindingLines.Of(right, null, right.TasksWith(null), [new RenewalRecordedFinding(finding, [])], rows.FindingLines(RightA), Today.PlusDays(day), false, false),
                rows, Today.PlusDays(day)),
            await world.TickAsync(), default);
    }

    private static LocalDate Due(World world) => LocalDate.FromDateTime(world.TheTask.GetAttributeValue<DateTime>("sprk_duedate"));

    private static void Refuse(World world, string why)
    {
        switch (why)
        {
            case "refused": world.People.AccessOf[MissWorld.UserP] = NotificationRecipientDecision.Refused; break;
            case "external": world.People.ExternalUsers.Add(MissWorld.UserP); break;
            case "no-user": world.People.Links.UsersByLink[MissWorld.ParalegalContact] = []; break;
            default: world.People.Links.UsersByLink[MissWorld.ParalegalContact] = [.. world.People.Links.UsersByLink[MissWorld.ParalegalContact].SelectMany(u => new[] { u, u with { SystemUserId = MissWorld.UserA } })]; break;
        }
    }

    private static void NoAnswer(World world, string what)
    {
        switch (what)
        {
            case "right": world.Stored.RowFault = (table, _) => table == IpRenewalPeriodWriter.RightTable ? new TimeoutException("read") : null; break;
            case "matter": world.Stored.RowFault = (table, _) => table == "sprk_matter" ? new TimeoutException("read") : null; break;
            case "user": world.People.Links.FailLinkRead = true; break;
            case "external": world.People.ExternalReadFaults.Add(MissWorld.UserP); break;
            default: world.People.AccessOf[MissWorld.UserP] = NotificationRecipientDecision.Unverified; break;
        }
    }

    private static void Answer(World world)
    {
        world.Stored.RowFault = null;
        world.People.Links.FailLinkRead = false;
        world.People.ExternalReadFaults.Clear();
        world.People.AccessOf.Clear();
    }
}
