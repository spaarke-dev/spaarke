using System.Globalization;
using System.Reflection;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.Findings;
using Xunit;
using Codes = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckCodes;
using Text = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.Findings.RenewalFindingText;
using World = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckReaderWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>Task 405m: the lines the findings of a right give, and the text of the Task that shows them.</summary>
public sealed class RenewalFindingTextTests
{
    private const string Pay = "Check the renewal record before you pay, or ask someone who can open it.";
    private static readonly LocalDate Today = RenewalFindingWorld.Today;
    private static readonly LocalDate Date = new(2027, 3, 3);
    private static readonly LocalDate RowDate = new(2027, 5, 5);

    // ── The text ──

    [Fact]
    public void TheText_IsThis()
    {
        Text.Title.Should().Be("Check the renewals of this IP right");
        Text.Of([new(1, RenewalMembers.Due, Date), new(1, RenewalMembers.Grace, null), new(2, RenewalMembers.Instruction, new(2030, 11, 20)), new(null, null, null)]).Should().Be(
            "The daily renewal check found something to look at in the renewal tasks below.\n\n"
            + $"Renewal period 1, payment task, due 3 March 2027. {Pay}\n"
            + $"Renewal period 1, grace period task. {Pay}\n"
            + $"Renewal period 2, instruction task, due 20 November 2030. {Pay}\n"
            + $"The renewals of this right need checking. {Pay}\n\n"
            + "This task closes by itself when nothing is left to check. If you can't see what needs to be corrected, ask your administrator.");
    }

    [Theory]
    [InlineData(Codes.TaskChangedOutside, "This task was changed outside the system.")]
    [InlineData(Codes.TaskMadeBeforeSeal, "This task was made before the system began sealing its tasks, so it can't be checked. The rules engine leaves it alone.")]
    [InlineData(Codes.TaskHasNoSeal, "This task has no seal. The rules engine leaves it alone until this is looked into.")]
    public void ATaskWhoseSealIsNotVerified_HasOneSentenceAboutItself(string code, string sentence) =>
        Text.Of([new(1, RenewalMembers.Due, Date) { SealCode = code }]).Should().Contain($"\nRenewal period 1, payment task, due 3 March 2027. {sentence} Ask your administrator. {Pay}\n");

    [Fact]
    public void LinesThatDoNotFit_AreStoodForByTheGeneralOne()
    {
        var text = Text.Of([.. Enumerable.Range(1, 40).Select(p => new RenewalFindingLine(p, RenewalMembers.Due, Date))]);

        text.Length.Should().BeInRange(1700, Text.MaxLength);
        text.Should().Contain("Renewal period 1, ").And.EndWith($"\n{Text.General}\n\n{Text.Last}").And.NotContain("Renewal period 40, ");
    }

    [Fact]
    public void TheDate_IsTheSameInEveryCulture()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Text.Of([new(1, RenewalMembers.Due, Date)]).Should().Contain("due 3 March 2027.");
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    // ── The lines ──

    /// <summary>A renewal row that is gone is told like every other kind; a Task that is gone, like one that was changed.</summary>
    [Fact]
    public async Task SomethingThatIsGone_IsSaidOfATaskOnly()
    {
        var world = await WorldAsync();
        var date = (await LinesAsync(world, Finding(Codes.OtherDueDate, 1, RenewalMembers.Row))).Single().ShownDate;
        date.Should().Be(new LocalDate(2027, 2, 16));

        (await LinesAsync(world, Finding(Codes.Deleted, 1, RenewalMembers.Row))).Should().Equal(new RenewalFindingLine(1, RenewalMembers.Due, date));
        (await LinesAsync(world, Finding(Codes.Deleted, 1, null))).Should().Equal(new RenewalFindingLine(1, RenewalMembers.Due, date));
        (await LinesAsync(world, Finding(Codes.Deleted, 1, RenewalMembers.Due))).Should().Equal(new RenewalFindingLine(1, RenewalMembers.Due, date) { SealCode = Codes.TaskChangedOutside });
        (await LinesAsync(world, Finding(Codes.Deleted, 1, RenewalMembers.DoNotPay))).Should().Equal(new RenewalFindingLine(1, RenewalMembers.Due, date) { SealCode = Codes.TaskChangedOutside });
    }

    /// <summary>Every code but the four about a Task of the engine's own that was changed or is gone, or whose seal is missing.</summary>
    public static TheoryData<string> Kinds => new(new[] { typeof(Codes), typeof(RenewalOwnCodes) }
        .SelectMany(t => t.GetFields(BindingFlags.Static | BindingFlags.NonPublic).Where(f => f.IsLiteral && !f.Name.EndsWith("Reason", StringComparison.Ordinal)))
        .Select(f => (string)f.GetRawConstantValue()!)
        .Except([Codes.TaskChangedOutside, Codes.Deleted, Codes.TaskMadeBeforeSeal, Codes.TaskHasNoSeal]));

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task EveryKind_GivesTheSameLine(string code)
    {
        var world = await WorldAsync();
        var task = world.AddTask("period:1/due", change: r => r[EventStateColumns.DueDate] = Date.ToDateTimeUnspecified());

        (await LinesAsync(world, Finding(code, 1, RenewalMembers.Due, task.Id))).Should().Equal(new RenewalFindingLine(1, RenewalMembers.Due, Date));
        (await LinesAsync(world, Finding(code, 1, RenewalMembers.Row))).Should().Equal(new RenewalFindingLine(1, RenewalMembers.Due, Date));
    }

    [Theory]
    [InlineData(RenewalMembers.Row, RenewalMembers.Due)]
    [InlineData(RenewalMembers.DoNotPay, RenewalMembers.Due)]
    [InlineData(null, RenewalMembers.Due)]
    [InlineData(RenewalMembers.Due, RenewalMembers.Due)]
    [InlineData(RenewalMembers.Grace, RenewalMembers.Grace)]
    [InlineData(RenewalMembers.Instruction, RenewalMembers.Instruction)]
    public async Task WithNoTask_TheDateIsTheRules_AndNeverTheRows(string? member, string line)
    {
        var world = await WorldAsync();
        world.AddRow(1, due: RowDate.ToDateTimeUnspecified());
        world.States(recorded: null, paid: null, open: 1);
        var expected = (await world.RightAsync()).Slots.Single(s => s.Plan.Expected.Slot == world.Slot).Plan.Expected;
        var date = line switch { RenewalMembers.Due => expected.DueDate, RenewalMembers.Grace => expected.GraceEnd, _ => expected.InstructionDeadline };

        (await LinesAsync(world, Finding(Codes.OtherDueDate, 1, member) with { StoredDate = RowDate })).Should().Equal(new RenewalFindingLine(1, line, date));
        date.Should().NotBe(RowDate);
    }

    /// <summary>The rule is asked for the very period, so what is recorded about it, and whether it is the expected one, changes no date.</summary>
    [Theory]
    [InlineData(null, null, null, null)]
    [InlineData(null, null, 1, null)]
    [InlineData(1, 1, null, null)]
    [InlineData(1, null, null, null)]
    [InlineData(2, 2, 3, null)]
    [InlineData(null, null, 1, "DO_NOT_RENEW")]
    [InlineData(null, null, 1, "PAY_AUTO")]
    public async Task TheDateOfAPeriod_IsTheRulesForThatPeriod_WhateverIsRecorded(int? recorded, int? paid, int? open, string? instruction)
    {
        var world = await WorldAsync();
        void Row(int period, int? outcome = null) => world.AddRow(period, outcome, due: RowDate.ToDateTimeUnspecified());
        foreach (var period in Enumerable.Range(1, recorded ?? 0))
            Row(period, period <= (paid ?? 0) ? (int)IpFactCodes.OutcomePaid : (int)IpFactCodes.OutcomeAbandoned);
        if (open is { } now)
            Row(now);
        world.States(recorded, paid, open);
        if (instruction is not null)
        {
            world.Facts[World.RightA]["asset.renewalInstruction.code"] = Spaarke.Rules.Evaluation.FactValue.OfText(instruction);
            world.Facts[World.RightA]["asset.renewalInstruction.source"] = Spaarke.Rules.Evaluation.FactValue.OfText("RIGHT");
        }

        var lines = await LinesAsync(world, [.. new[] { 1, 2 }.SelectMany(p => new[] { RenewalMembers.Due, RenewalMembers.Grace }.Select(m => Of(Finding(Codes.NeedsConfirming, p, m))))]);

        lines.Select(l => (l.Period, l.Member, l.ShownDate)).Should().Equal(
            (1, RenewalMembers.Due, new LocalDate(2027, 2, 16)), (1, RenewalMembers.Grace, new LocalDate(2027, 8, 16)),
            (2, RenewalMembers.Due, new LocalDate(2031, 2, 18)), (2, RenewalMembers.Grace, new LocalDate(2031, 8, 15)));
    }

    /// <summary>With no date of a Task and none by the rule: the one a trusted run planned, then the one the line has shown, then none.</summary>
    [Fact]
    public async Task WithNoDateByTheRule_ItIsTheRuns_ThenTheOneShownSoFar()
    {
        var world = await WorldAsync();
        world.AddAction();
        world.AddRun();
        world.Facts[World.RightA]["asset.dates.grant"] = Spaarke.Rules.Evaluation.FactValue.Null;
        var runs = await world.RunsAsync(await world.RightAsync());
        var finding = Of(Finding(Codes.NeedsConfirming, 1, RenewalMembers.Row));
        var shown = new RenewalFindingLineRow(1, RenewalMembers.Due, Date);

        (await LinesAsync(world, [finding], runs: runs, stored: [shown])).Single().ShownDate.Should().Be(new LocalDate(2027, 2, 16));
        (await LinesAsync(world, [finding], stored: [shown])).Single().ShownDate.Should().Be(Date);
        (await LinesAsync(world, [finding])).Single().ShownDate.Should().BeNull();
    }

    [Fact]
    public async Task AFindingOfSeveralTasks_IsALineEach_AndTheSameLineIsThereOnce()
    {
        var world = await WorldAsync();
        var second = world.AddTask("period:2/due", change: r => r[EventStateColumns.DueDate] = Date.PlusYears(4).ToDateTimeUnspecified());
        var grace = world.AddTask("period:1/grace", change: r => r[EventStateColumns.DueDate] = Date.PlusMonths(6).ToDateTimeUnspecified());
        var due = world.AddTask("period:1/due", change: r => r[EventStateColumns.DueDate] = Date.ToDateTimeUnspecified());

        var lines = await LinesAsync(world, [Of(Finding(Codes.OpenTasksLeft, 1, null), second.Id, grace.Id, due.Id), Of(Finding(Codes.DuplicateTask, 1, RenewalMembers.Due, due.Id)), Of(Finding(Codes.CouldNotPlan, null, null))]);

        lines.Should().Equal(
            new RenewalFindingLine(1, RenewalMembers.Due, Date), new RenewalFindingLine(1, RenewalMembers.Grace, Date.PlusMonths(6)),
            new RenewalFindingLine(2, RenewalMembers.Due, Date.PlusYears(4)), new RenewalFindingLine(null, null, null));
    }

    [Fact]
    public async Task PeriodsThatWerePassedOver_AreALineEach()
    {
        var lines = await LinesAsync(await WorldAsync(), Finding(Codes.PeriodPassedOver, 2, null) with { ThroughPeriod = 4 });

        lines.Select(l => (l.Period, l.Member)).Should().Equal((2, RenewalMembers.Due), (3, RenewalMembers.Due), (4, RenewalMembers.Due));
    }

    [Theory]
    [InlineData(1, 60, 30, false, false)]
    [InlineData(2, 60, 30, false, true)]
    [InlineData(1, 30, 60, false, true)]
    [InlineData(2, 60, 30, true, true)]
    public async Task AFinding_IsALineWhenItIsReady_ByTheDateOfTheLine(int passes, int daysAway, int ownDaysAway, bool alertOpen, bool shown)
    {
        var world = await WorldAsync();
        world.AddTask("period:1/due", change: r => r[EventStateColumns.DueDate] = Today.PlusDays(daysAway).ToDateTimeUnspecified());
        var finding = Finding(Codes.OtherDueDate, 1, RenewalMembers.Due) with { PassesSeen = passes, DueDate = Today.PlusDays(ownDaysAway) };

        (await LinesAsync(world, [Of(finding)], alertOpen)).Should().HaveCount(shown ? 1 : 0);
    }

    [Theory]
    [InlineData(60, 30, false)]
    [InlineData(30, 60, true)]
    public async Task WhileTheAlertIsOpen_AMissingSealIsALineOnlyWhenTheLineIsDueSoon(int daysAway, int ownDaysAway, bool shown)
    {
        var world = await WorldAsync();
        var task = world.AddTask("period:1/due", change: r => r[EventStateColumns.DueDate] = Today.PlusDays(daysAway).ToDateTimeUnspecified());
        var finding = Finding(Codes.TaskHasNoSeal, 1, RenewalMembers.Due, task.Id) with { DueDate = Today.PlusDays(ownDaysAway) };

        (await LinesAsync(world, [Of(finding)], alertOpen: true)).Should().HaveCount(shown ? 1 : 0);
    }

    /// <summary>A line that is on the Task needs any finding about its period and member, not one that is ready. What the finding is about the seal is said once it is ready.</summary>
    [Fact]
    public async Task AStoredLine_StaysWhileAnyFindingIsThere()
    {
        var world = await WorldAsync();
        var line = new RenewalFindingLine(1, RenewalMembers.Due, new LocalDate(2027, 2, 16));
        var stored = new RenewalFindingLineRow(1, RenewalMembers.Due, line.ShownDate);
        var first = Of(Finding(Codes.TaskChangedOutside, 1, RenewalMembers.Due, world.AddTask("period:1/due").Id) with { PassesSeen = 1 });

        (await LinesAsync(world, [first])).Should().BeEmpty();
        (await LinesAsync(world, [first], stored: [stored])).Should().Equal(line);
        (await LinesAsync(world, [first], stored: [stored with { Member = RenewalMembers.Grace }])).Should().BeEmpty();
        (await LinesAsync(world, [], stored: [stored])).Should().BeEmpty();
    }

    [Fact]
    public async Task WhenNotAllWasChecked_AStoredLineStays_AndANewOneIsAdded()
    {
        var stored = new RenewalFindingLineRow(2, RenewalMembers.Due, Date);

        (await LinesAsync(await WorldAsync(), [Of(Finding(Codes.OtherDueDate, 1, RenewalMembers.Due))], stored: [stored, new(null, null, null), stored with { Period = 3, QuietUntil = Today }], notChecked: true))
            .Should().Equal(new RenewalFindingLine(1, RenewalMembers.Due, new(2027, 2, 16)), new RenewalFindingLine(2, RenewalMembers.Due, Date), new RenewalFindingLine(null, null, null));
    }

    /// <summary>The period and the member are those of the run that planned the Task, and its own date is not shown. The entry is the same whatever became of the row.</summary>
    [Theory]
    [InlineData("nothing")]
    [InlineData("other-right")]
    [InlineData("no-right")]
    [InlineData("gone")]
    public async Task AChangedTask_IsShownFromItsRunOnly(string now)
    {
        var world = await RenewalFindingWorld.CreateAsync();
        var tasks = await world.World.AddPeriodAsync();
        world.Stored.AddAction();
        world.World.AddRunOf(tasks);
        var due = tasks.Due;
        due[EventStateColumns.DueDate] = RowDate.ToDateTimeUnspecified();
        due["sprk_memberkey"] = "period:9/grace";
        if (now is "other-right" or "no-right")
        {
            var other = now == "other-right" ? new EntityReference(IpRenewalPeriodWriter.RightTable, World.RightB) : null;
            due["sprk_regardingipright"] = due["sprk_engineright"] = other;
        }

        if (now == "gone")
            world.Stored.Events.Remove(due.Id);

        await world.PassAsync();
        await world.PassAsync(1);

        world.Text.Should().Be(Text.Of([new(1, RenewalMembers.Due, new(2027, 2, 16)) { SealCode = Codes.TaskChangedOutside }]));
        world.Sent.Should().OnlyContain(r => r.Id == world.TheTask.Id, "nothing is written on the changed Task");
    }

    private static async Task<World> WorldAsync() => await World.CreateAsync();

    private static RenewalFindingRow Finding(string code, int? period, string? member, Guid? row = null) =>
        new(Guid.NewGuid(), RenewalCheckServiceWorld.Key("AU"), code)
        {
            Period = period,
            Member = member,
            RowId = row,
            DueDate = RowDate,
            Reason = "a.reason",
            FirstSeenOn = RenewalCheckServiceWorld.Day1,
            PassesSeen = 2,
        };

    private static RenewalRecordedFinding Of(RenewalFindingRow row, params Guid[] tasks) => new(row, tasks);

    private static Task<IReadOnlyList<RenewalFindingLine>> LinesAsync(World world, RenewalFindingRow finding) => LinesAsync(world, [Of(finding)]);

    private static async Task<IReadOnlyList<RenewalFindingLine>> LinesAsync(
        World world, IReadOnlyList<RenewalRecordedFinding> findings, bool alertOpen = false, IReadOnlyList<RenewalFindingLineRow>? stored = null, bool notChecked = false, RenewalCheckRuns? runs = null)
    {
        var right = await world.RightAsync();
        return RenewalFindingLines.Of(right, runs, right.TasksWith(runs), findings, stored ?? [], Today, alertOpen, notChecked);
    }
}
