using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using Codes = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckCodes;
using Column = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckColumns;
using Own = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalOwnCodes;
using Rights = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckReaderWorld;
using World = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckServiceWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// spaarke-rules-engine-r1 task 405l: <see cref="RenewalCheckService"/> through the real reader, planner, comparison and store. What a finding is comes from
/// <see cref="RenewalComparisonTests"/>; here it is what a whole pass gives, keeps and counts. <see cref="World"/> has no write but the check's own table.
/// </summary>
public sealed class RenewalCheckServiceTests
{
    private const string Due = "period:1/due";
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    /// <summary>What a finding's row is about, without the times.</summary>
    private static (string Code, int? Period, string? Reason)[] Said(RenewalRightResult right) =>
        [.. right.Findings.Select(f => (f.Row.Code, f.Row.Period, f.Row.Reason)).OrderBy(f => f.Code, StringComparer.Ordinal).ThenBy(f => f.Period)];

    private static (string Code, int? Period, string? Reason) Of(string code, int? period, string? reason = null) => (code, period, reason);

    private static RenewalSlotResult Fee(World world, RenewalRightResult right) => right.Slots.Single(s => s.Slot == world.Slot);

    // ── What is recorded ──

    [Fact(DisplayName = "405l: a period that agrees is recorded with its period, date and Task, and without its fingerprint while nothing is decided; a second pass over the same writes nothing and answers the same")]
    public async Task APeriodThatAgrees_IsRecordedOnce()
    {
        var world = await World.CreateAsync();
        var tasks = await world.AddPeriodAsync();

        var first = await world.PassAsync();

        var right = first.Rights.Single();
        right.Code.Should().BeNull();
        Fee(world, right).Should().Be(new RenewalSlotResult(world.Slot, Codes.Equal, null, 1, RenewalStoredInputs.NoneStored, ToStart: false));
        right.Findings.Should().BeEmpty();
        first.Counts.Should().Be(new RenewalPassCounts { Planned = 1, Equal = 1 });
        world.Stored.RunReads.Should().BeEmpty("nothing differs");
        var row = (await world.RowsAsync()).Slot(World.Key(world.Slot))!;
        (row.State, row.ExpectedPeriod, row.DueDate, row.LastTaskId).Should().Be((Codes.Equal, 1, World.DueDate, tasks.Due.Id));
        row.Fingerprint.Should().BeNull();

        var (before, writes) = (world.Table.Snapshot(), world.Table.Writes);
        var second = await world.PassAsync(Day);

        (world.Table.Snapshot(), world.Table.Writes).Should().Be((before, writes));
        second.Counts.Should().Be(first.Counts);
        Fee(world, second.Rights.Single()).Should().Be(Fee(world, right));
    }

    [Fact(DisplayName = "405l: a second pass over a period with a finding writes the finding's second sight and no more; the third writes nothing")]
    public async Task AFindingThatStays_IsQuietAfterTheSecondPass()
    {
        var world = await World.CreateAsync();
        await world.AddPeriodAsync(change: (_, r) => r[EventStateColumns.DueDate] = new DateTime(2027, 3, 1));
        await world.PassAsync();
        await world.PassAsync(Day);
        var writes = world.Table.Writes;

        var third = await world.PassAsync(Day * 2);

        writes.Should().Be(2);
        world.Table.Writes.Should().Be(writes);
        Said(third.Rights.Single()).Should().Equal(Of(Codes.OtherDueDate, 1));
    }

    [Fact(DisplayName = "405l: a period with neither its row nor its Tasks is to be started: a state of its slot, counted, and no finding")]
    public async Task APeriodToStart_IsNoFinding()
    {
        var world = await World.CreateAsync();

        var page = await world.PassAsync();

        Fee(world, page.Rights.Single()).Should().Be(new RenewalSlotResult(world.Slot, Codes.Start, null, 1, RenewalStoredInputs.NoneStored, ToStart: true));
        page.Rights.Single().Findings.Should().BeEmpty();
        page.Counts.Should().Be(new RenewalPassCounts { Planned = 1, ToStart = 1 });
        (await world.RowsAsync()).Slot(World.Key(world.Slot))!.State.Should().Be(Codes.Start);
    }

    [Fact(DisplayName = "405l: a finding that is gone is settled in the row, and one that comes back is new")]
    public async Task AFindingThatIsGone_IsSettled()
    {
        var world = await World.CreateAsync();
        var task = (await world.AddPeriodAsync()).Due;
        task[EventStateColumns.DueDate] = new DateTime(2027, 3, 1);
        task.Sealed();
        await world.PassAsync();
        await world.PassAsync(Day);
        (await world.FindingsAsync()).Should().Equal((Codes.OtherDueDate, (int?)1));

        task[EventStateColumns.DueDate] = World.DueDate.ToDateTimeUnspecified();
        task.Sealed();
        (await world.RightAsync(Day * 2)).Findings.Should().BeEmpty();
        (await world.FindingsAsync()).Should().BeEmpty();

        task[EventStateColumns.DueDate] = new DateTime(2027, 3, 1);
        task.Sealed();
        (await world.RightAsync(Day * 3)).Findings.Single().Row.PassesSeen.Should().Be(1);
    }

    // ── Shown at once, or after two passes ──

    [Theory(DisplayName = "405l: a difference may be shown once a second pass that started at least an hour later has it; under an hour it may not")]
    [InlineData(59, false)]
    [InlineData(60, true)]
    public async Task ReadyAfterTwoPasses(int minutes, bool ready)
    {
        var world = await World.CreateAsync();
        await world.AddPeriodAsync(change: (_, r) => r[EventStateColumns.DueDate] = new DateTime(2027, 3, 1));
        var today = LocalDate.FromDateTime(World.Day1.UtcDateTime);

        (await world.RightAsync()).Findings.Single().Row.IsReadyToShow(today).Should().BeFalse();
        (await world.RightAsync(TimeSpan.FromMinutes(minutes))).Findings.Single().Row.IsReadyToShow(today).Should().Be(ready);
    }

    [Theory(DisplayName = "405l: a difference of a period that is due within 30 days, or is past due, may be shown on its first pass")]
    [InlineData(31, false)]
    [InlineData(30, true)]
    [InlineData(-3, true)]
    public async Task ReadyWhenDueSoon(int daysBefore, bool ready)
    {
        var world = await World.CreateAsync();
        await world.AddPeriodAsync(change: (_, r) => r[EventStateColumns.DueDate] = new DateTime(2027, 6, 1));
        var today = World.DueDate.PlusDays(-daysBefore);

        var found = (await world.RightAsync(today.AtMidnight().InUtc().ToDateTimeOffset() - World.Day1)).Findings.Single(f => f.Row.Code == Codes.OtherDueDate).Row;

        (found.DueDate, found.PassesSeen).Should().Be((World.DueDate, 1));
        found.IsReadyToShow(today).Should().Be(ready);
    }

    // ── The runs ──

    [Fact(DisplayName = "405l: the runs are read once for a right that differs, and only the answer with them is recorded")]
    public async Task TheRuns_AreReadOnceAndDecide()
    {
        var world = await World.CreateAsync();
        world.AddOpenRow();
        world.Stored.AddAction();
        world.Stored.AddRun(status: RulesRunStatus.Failed, error: "ip_renewal.changed");

        var page = await world.PassAsync();

        Said(page.Rights.Single()).Should().Equal(Of(Codes.RunNotApplied, 1, "ip_renewal.changed"));
        page.Counts.ToStart.Should().Be(0);
        (await world.FindingsAsync()).Should().Equal((Codes.RunNotApplied, (int?)1));
        world.Table.Writes.Should().Be(1);
        world.Stored.RunReads.Should().ContainSingle();
    }

    [Fact(DisplayName = "405l: when the runs cannot be read the right could not be checked, and what was found without them is not recorded")]
    public async Task RunsThatCannotBeRead_RecordNothingOfTheFirstAnswer()
    {
        var world = await World.CreateAsync();
        world.AddOpenRow();
        world.Stored.AddAction();
        world.Stored.Fault = q => q.EntityName == RunRecorder.RunEntity ? new TimeoutException() : null;

        var page = await world.PassAsync();

        page.Rights.Single().Code.Should().Be(RenewalReadCodes.RunsUnavailable);
        page.Counts.Should().Be(new RenewalPassCounts { CouldNotCheck = 1 });
        (await world.FindingsAsync()).Should().BeEmpty();
        var rows = await world.RowsAsync();
        rows.Slot(World.Key(world.Slot)).Should().BeNull();
        rows.Slot(World.Key(null))!.State.Should().Be(Own.CouldNotCheck);
    }

    [Fact(DisplayName = "405l: a Task the run created and that is not there is deleted, not to be started")]
    public async Task ADeletedTask_IsSaid()
    {
        var world = await World.CreateAsync();
        var tasks = await world.AddPeriodAsync();
        world.Stored.AddAction();
        world.AddRunOf(tasks);
        world.Stored.Events.Remove(tasks.Due.Id);

        var page = await world.PassAsync();

        Said(page.Rights.Single()).Should().Equal(Of(Codes.Deleted, 1));
        page.Counts.ToStart.Should().Be(0);
    }

    // ── The period's Tasks ──

    [Theory(DisplayName = "405l: an inactive engine Task is the period's Task as an active one is: nothing is to be started and nothing is deleted")]
    [InlineData(EventStatusCode.StateInactive)]
    [InlineData(EventStatusCode.StateActive)]
    public async Task AnInactiveTask_IsThePeriodsTask(int state)
    {
        var world = await World.CreateAsync();
        await world.AddPeriodAsync(change: (_, r) => r[EventStateColumns.StateCode] = new OptionSetValue(state));

        var page = await world.PassAsync();

        Fee(world, page.Rights.Single()).State.Should().Be(Codes.Equal);
        (page.Counts.ToStart, page.Counts.ToShow).Should().Be((0, 0));
    }

    [Fact(DisplayName = "405l: a person's row with the engine's stamps, with no Task of the engine: the period is to be started and the row is a look-alike; the engine's own row starts nothing")]
    public async Task ALookAlike_DoesNotCount()
    {
        var persons = await World.CreateAsync();
        var copy = persons.Stored.AddTask(Due, isSealed: false);
        copy["createdby"] = new EntityReference("systemuser", Rights.Person);
        var page = await persons.PassAsync();
        Fee(persons, page.Rights.Single()).ToStart.Should().BeTrue();
        page.Rights.Single().Findings.Single().Should().Match<RenewalRecordedFinding>(f => f.Row.Code == Codes.LookAlikeTask && f.RowIds.Single() == copy.Id);
        (await persons.RowsAsync()).Slot(World.Key(persons.Slot))!.LastTaskId.Should().BeNull();

        var engines = await World.CreateAsync();
        engines.Stored.AddTask(Due, isSealed: false);
        var own = await engines.PassAsync();
        own.Counts.ToStart.Should().Be(0);
        Said(own.Rights.Single()).Should().NotContain(f => f.Code == Codes.LookAlikeTask);
    }

    [Fact(DisplayName = "405l: a Task completed natively is listed; one closed through the engine is not listed as that; one whose period has an outcome is only counted")]
    public async Task CompletedNatively()
    {
        async Task<(string[] Said, int Counted)> With(ContentCompletionOutcome? outcome, bool paid)
        {
            var world = await World.CreateAsync();
            World.Close((await world.AddPeriodAsync()).Due, outcome);
            if (paid)
            {
                world.Stored.AddRow(1, IpFactCodesPaid, due: World.DueDate.ToDateTimeUnspecified());
                world.Stored.States(recorded: 1, paid: 1, open: null);
                world.AddCompletion(1);
            }

            var page = await world.PassAsync();
            return ([.. page.Rights.Single().Findings.Select(f => f.Row.Code).Order(StringComparer.Ordinal)], page.Counts.CompletedNatively);
        }

        (await With(null, paid: false)).Should().BeEquivalentTo((new[] { Codes.CompletedNatively, Codes.NeedsConfirming }, 1));
        (await With(ContentCompletionOutcome.Completed, paid: false)).Should().BeEquivalentTo((new[] { Codes.NeedsConfirming }, 0));
        (await With(null, paid: true)).Should().BeEquivalentTo((Array.Empty<string>(), 1));
    }

    private const int IpFactCodesPaid = (int)IpFactCodes.OutcomePaid;

    [Theory(DisplayName = "405l: a Task closed as not applicable, extended or waived while IP has no usable row is a finding on two passes, and clears once the row has an outcome; a paid one changes it to the contradiction")]
    [InlineData(ContentCompletionOutcome.NotApplicable, false)]
    [InlineData(ContentCompletionOutcome.NotApplicable, true)]
    [InlineData(ContentCompletionOutcome.Extended, false)]
    [InlineData(ContentCompletionOutcome.Extended, true)]
    [InlineData(ContentCompletionOutcome.Waived, false)]
    [InlineData(ContentCompletionOutcome.Waived, true)]
    public async Task ClosedWithoutARow_OverThreePasses(ContentCompletionOutcome outcome, bool untrustedRow)
    {
        foreach (var paid in new[] { false, true })
        {
            var world = await World.CreateAsync();
            var tasks = await world.AddPeriodAsync(row: false);
            World.Close(tasks.Due, outcome);
            if (untrustedRow)
                world.Stored.AddRow(1, by: Rights.Person);

            Said(await world.RightAsync()).Should().Equal(untrustedRow ? [Of(Codes.NeedsConfirming, 1), Of(Codes.RowIdTaken, 1)] : [Of(Codes.NeedsConfirming, 1)]);

            world.AddOpenRow();
            var second = await world.RightAsync(Day);
            Said(second).Should().Equal(Of(Codes.NeedsConfirming, 1));
            second.Findings.Single().Row.PassesSeen.Should().Be(2, "it is the same finding");

            world.Stored.AddRow(1, paid ? IpFactCodesPaid : (int)IpRenewalDecisionRules.OutcomeNotPayable, due: World.DueDate.ToDateTimeUnspecified());
            world.StateItsRows();
            world.AddCompletion(1, paid ? Rights.PaidAction : Rights.NotPayableAction);
            var third = await world.RightAsync(Day * 2);
            third.Code.Should().BeNull();
            Said(third).Should().Equal(paid ? [Of(Codes.ContradictsPayment, 1)] : []);
            (await world.FindingsAsync()).Should().Equal(paid ? [(Codes.ContradictsPayment, (int?)1)] : []);
        }
    }

    [Fact(DisplayName = "405l: an open renewal Task whose source Action is empty is shown with a code of its own beside its seal's answer; a closed one, and one that has its Action, are not")]
    public async Task ATaskWithoutItsAction_IsShown()
    {
        var world = await World.CreateAsync();
        var task = (await world.AddPeriodAsync()).Due;
        world.Stored.AddAction();
        world.AddRunOf(new World.PeriodTasks(new Dictionary<string, Entity> { [RenewalMembers.Due] = task }));
        (await world.RightAsync()).Findings.Should().BeEmpty();

        task[EngineEventColumns.SourceAction] = null; // after its create, so after its seal
        var found = (await world.RightAsync(Day)).Findings;

        found.Select(f => f.Row.Code).Should().BeEquivalentTo(Own.SourceActionEmpty, Codes.TaskChangedOutside);
        found.Should().OnlyContain(f => f.Row.RowId == task.Id && f.RowIds.Single() == task.Id && f.Row.Period == 1 && f.Row.Member == RenewalMembers.Due && f.Row.Key.Slot == world.Slot);

        World.Close(task, ContentCompletionOutcome.Completed);
        (await world.RightAsync(Day * 2)).Findings.Select(f => f.Row.Code).Should().NotContain(Own.SourceActionEmpty).And.Contain(Codes.TaskChangedOutside);
    }

    [Fact(DisplayName = "405l: a period decided to be paid whose Tasks were closed as abandoned is shown; the same period with its open Task is not")]
    public async Task ADecisionToPay_WithoutAnOpenTask()
    {
        async Task<RenewalRightResult> With(bool open)
        {
            var world = await World.CreateAsync();
            var tasks = await world.AddPeriodAsync();
            var row = world.Stored.Table(IpRenewalPeriodWriter.Table).Values.Single();
            (row[IpRenewalDecisionRules.DecisionColumn], row[IpRenewalDecisionRules.DecisionActorColumn]) =
                (new OptionSetValue((int)IpRenewalDecisionRules.DecisionPay), new OptionSetValue((int)IpRenewalDecisionRules.ActorUser));
            if (!open)
                World.Close(tasks.Due, ContentCompletionOutcome.Abandoned, EventStatusCode.Closed);
            return await world.RightAsync();
        }

        Said(await With(open: false)).Should().Equal(Of(Codes.NeedsConfirming, 1));
        (await With(open: true)).Findings.Should().BeEmpty();
    }

    [Fact(DisplayName = "405l: a period stored with an older and one with a newer planner number are not comparable; the other date of a Task of the same right is still a finding, and today's number is stored")]
    public async Task AnotherPlannerNumber_IsNotComparable()
    {
        foreach (var number in new[] { RenewalInputsFingerprint.PlannerNumber - 1, RenewalInputsFingerprint.PlannerNumber + 1 })
        {
            var world = await World.CreateAsync();
            world.Decides = true;
            await world.AddPeriodAsync(change: (_, r) => r[EventStateColumns.DueDate] = new DateTime(2027, 3, 1));
            await world.PassAsync();
            var id = Column.IdOf(RenewalCheckRowKind.Slot, RenewalCheckStore.KeyValues(World.Key(world.Slot)));
            world.Table.Change(id, Rights.App, (Column.FingerprintPlanner, number));

            var right = await world.RightAsync(Day);

            Fee(world, right).Inputs.Should().Be(RenewalStoredInputs.NotComparable);
            Said(right).Should().Contain(Of(Codes.OtherDueDate, 1));
            (await world.RowsAsync()).Slot(World.Key(world.Slot))!.Fingerprint!.PlannerNumber.Should().Be(RenewalInputsFingerprint.PlannerNumber);
            Fee(world, await world.RightAsync(Day * 2)).Inputs.Should().Be(RenewalStoredInputs.Equal);
        }
    }

    [Fact(DisplayName = "405o: inputs that changed are told from the ones that were decided about last: they stay changed while nothing is decided, and a pass that decides stores the new fingerprint")]
    public async Task ChangedInputs_AreTold()
    {
        var world = await World.CreateAsync();
        world.Decides = true;
        await world.AddPeriodAsync();
        await world.PassAsync();
        world.Stored.Facts[Rights.RightA]["asset.entitySize"] = FactValue.OfText("SMALL");

        world.Decides = false;
        Fee(world, await world.RightAsync(Day)).Inputs.Should().Be(RenewalStoredInputs.Changed);
        Fee(world, await world.RightAsync(Day * 2)).Inputs.Should().Be(RenewalStoredInputs.Changed);
        world.Decides = true;
        Fee(world, await world.RightAsync(Day * 3)).Inputs.Should().Be(RenewalStoredInputs.Changed);
        Fee(world, await world.RightAsync(Day * 4)).Inputs.Should().Be(RenewalStoredInputs.Equal);
    }

    // ── A date a person set, once it is accepted ──

    /// <summary>Period 1 with its due Task on a date a person set, a week before the engine's.</summary>
    private static async Task<(World World, Entity Due)> WithAPersonsDateAsync()
    {
        var world = await World.CreateAsync();
        var engines = World.DueDate.ToDateTimeUnspecified();
        var tasks = await world.AddPeriodAsync(change: (member, r) =>
        {
            if (member != "due")
                return;
            r[EngineEventColumns.FieldProvenance] = FieldProvenance.With(null, [(EventStateColumns.DueDate, FieldProvenanceEntry.For(FieldValueSource.Engine, engines, Guid.NewGuid()))]);
            r[EventStateColumns.DueDate] = engines.AddDays(-7);
        });
        return (world, tasks.Due);
    }

    /// <summary>The accepted-date rows that hold a date: an emptied one stays and holds none.</summary>
    private static IReadOnlyList<Entity> AcceptedDateRows(World world) =>
    [
        .. world.Table.Rows.Where(r => r.GetAttributeValue<OptionSetValue>(Column.Kind)?.Value == (int)RenewalCheckRowKind.AcceptedDate && r.GetAttributeValue<object>(Column.DueDate) is not null),
    ];

    [Fact(DisplayName = "405l: an accepted date is kept once when the right also has a row with no slot, so a history that becomes unreadable is said, pass after pass, with its one date row")]
    public async Task AnAcceptedDate_IsKeptOnce_BesideARowWithNoSlot()
    {
        var (world, _) = await WithAPersonsDateAsync();
        Said(await world.RightAsync()).Should().Equal(Of(Codes.OtherDueDate, 1));
        world.Stored.Resolves[Rights.RightA] = () => throw new TimeoutException();
        (await world.RightAsync(Day)).Code.Should().Be(RenewalReadCodes.FactsUnavailable);
        world.Stored.Resolves.Clear();
        world.Stored.AddRow(2, by: Rights.Person);
        world.Stored.Unavailable("renewal");

        foreach (var (day, passes) in new[] { (2, 1), (3, 2), (4, 2) })
        {
            var right = await world.RightAsync(Day * day);

            right.Code.Should().BeNull("day {0}", day);
            right.Slots.Should().OnlyContain(s => s.State == Codes.HistoryUnreadable);
            right.Findings.Should().ContainSingle().Which.Row.Should().Match<RenewalFindingRow>(f => f.Code == Codes.HistoryUnreadable && f.PassesSeen == passes);
            AcceptedDateRows(world).Should().ContainSingle("day {0}", day);
        }
    }

    [Fact(DisplayName = "405l: an accepted date that is stored twice is given once, and the next pass empties the spare row")]
    public async Task AnAcceptedDate_StoredTwice_Heals()
    {
        var (world, _) = await WithAPersonsDateAsync();
        await world.PassAsync();
        var shown = (await world.RowsAsync()).Memory(World.Key(world.Slot)).ShownDates.Single();
        var spare = new RenewalCheckRecord(World.Key(null), new RenewalComparisonOutcome([new RenewalCheckResult(Codes.Equal)], new RenewalMemory { ShownDates = [shown] }))
        {
            PassStartedOn = World.Day1,
        };
        await world.Table.Store.RecordAsync([spare], new RenewalCheckRows([]), world.Identity, default);
        AcceptedDateRows(world).Should().HaveCount(2);
        world.Stored.AddRow(2, by: Rights.Person);
        world.Stored.Unavailable("renewal");

        var right = await world.RightAsync(Day);

        right.Code.Should().BeNull();
        Said(right).Should().Equal(Of(Codes.HistoryUnreadable, null));
        AcceptedDateRows(world).Should().ContainSingle().Which.GetAttributeValue<string>(Column.Slot).Should().Be(world.Slot);
        (await world.RowsAsync()).Memory(World.Key(world.Slot)).ShownDates.Should().Equal(shown);
    }

    [Fact(DisplayName = "405l: an accepted date is remembered pass after pass, is forgotten once the date is the engine's again, and is shown when the person sets it once more")]
    public async Task AnAcceptedDate_IsRemembered_AndCleared()
    {
        var (world, due) = await WithAPersonsDateAsync();
        var persons = due.GetAttributeValue<DateTime>(EventStateColumns.DueDate);
        Said(await world.RightAsync()).Should().Equal(Of(Codes.OtherDueDate, 1));
        foreach (var day in new[] { 1, 2 })
        {
            (await world.RightAsync(Day * day)).Findings.Should().BeEmpty();
            AcceptedDateRows(world).Should().ContainSingle();
        }

        due[EventStateColumns.DueDate] = World.DueDate.ToDateTimeUnspecified();
        due.Sealed();
        (await world.RightAsync(Day * 3)).Findings.Should().BeEmpty();
        AcceptedDateRows(world).Should().BeEmpty();

        due[EventStateColumns.DueDate] = persons;
        due.Sealed();
        Said(await world.RightAsync(Day * 4)).Should().Equal(Of(Codes.OtherDueDate, 1));
        AcceptedDateRows(world).Should().ContainSingle();
    }

    // ── What the facts and IP's rows say ──

    [Fact(DisplayName = "405l: an instruction code the engine does not know, stored on IP's own right, is a finding of the planned period; a known one is none")]
    public async Task AnUnknownInstruction_IsAFindingOfThePeriod()
    {
        async Task<RenewalRightResult> With(string code)
        {
            var world = await World.CreateAsync();
            var ip = new IpFactsScenario();
            var (type, stage) = (Guid.NewGuid(), Guid.NewGuid());
            ip.World.Add("sprk_ipfilingtype_ref", type, ("sprk_code", "US-PAT-UTIL"), ("sprk_route", InMemoryEntityWorld.Opt(659490000)),
                ("sprk_filingkind", InMemoryEntityWorld.Opt(659490000)), ("sprk_subtype", InMemoryEntityWorld.Opt(659490000)),
                ("sprk_iptype", InMemoryEntityWorld.Opt(659490000)), ("sprk_contentversion", "ip-ref-test.1"));
            ip.World.Add("sprk_ipstage_ref", stage, ("sprk_code", "GRANTED"), ("sprk_lifecycle", InMemoryEntityWorld.Opt(659490002)),
                ("sprk_st27state", InMemoryEntityWorld.Opt(659490000)), ("sprk_contentversion", "ip-ref-test.1"));
            var right = ip.AddRight(Rights.RightA, IpFactsScenario.OtherFamilyId, "2021-01-15",
                ("sprk_filingtypeid", InMemoryEntityWorld.Ref("sprk_ipfilingtype_ref", type)), ("sprk_stageid", InMemoryEntityWorld.Ref("sprk_ipstage_ref", stage)),
                ("sprk_lifecycle", InMemoryEntityWorld.Opt(659490002)), ("sprk_grantdate", new DateTime(2023, 8, 15)));
            IpRenewalInstructionLevelCases.Store(right, new IpRenewalInstructionLevelCases.Level(code, null, null));
            var facts = new IpFactResolver(IpFactHarness.SourceFor(ip, s => s.Insider()).Source, NullLogger<IpFactResolver>.Instance);
            var served = await facts.ResolveAsync(new FactRequest { RightId = Rights.RightA, AsOf = Instant.FromDateTimeOffset(World.Day1), Caller = FactCaller.ForBackgroundRun() }, default);
            world.Stored.Resolves[Rights.RightA] = () => served;
            return await world.RightAsync();
        }

        var right = await With("UNKNOWN");
        right.Slots.Single(s => s.Period is not null).ToStart.Should().BeTrue("the period is planned");
        Said(right).Should().Equal(Of(Own.PlanForReview, 1, ExpectedRenewalCodes.ContentDefect));
        right.Findings.Single().Row.DueDate.Should().Be(World.DueDate);

        (await With("ASK")).Findings.Should().BeEmpty();
    }

    [Fact(DisplayName = "405l: a history that cannot be relied on is the one result of the right, with the rows that are why, and what was remembered stays; the next readable pass compares as usual")]
    public async Task AnUnreadableHistory_IsTheOnlyResult()
    {
        var world = await World.CreateAsync();
        await world.AddPeriodAsync();
        await world.PassAsync();
        var readable = world.Stored.Facts[Rights.RightA].ToDictionary();
        var foreign = world.Stored.AddRow(2, by: Rights.Person);
        world.Stored.AddTask("period:3/due");
        world.Stored.Unavailable("renewal");

        var page = await world.PassAsync(Day);

        page.Rights.Single().Findings.Should().ContainSingle().Which.Should().Match<RenewalRecordedFinding>(f =>
            f.Row.Code == Codes.HistoryUnreadable && f.Row.Key.Slot == null && f.RowIds.Single() == foreign.Id);
        page.Counts.Should().Be(new RenewalPassCounts { ToShow = 1 }, "nothing is compared, planned or started");
        page.Rights.Single().Slots.Should().OnlyContain(s => s.State == Codes.HistoryUnreadable && !s.ToStart);
        (await world.RowsAsync()).Slot(World.Key(world.Slot))!.ExpectedPeriod.Should().Be(1);

        world.Stored.Table(IpRenewalPeriodWriter.Table).Remove(foreign.Id);
        world.Stored.Facts[Rights.RightA] = readable;
        var next = await world.RightAsync(Day * 2);
        Said(next).Should().Equal(Of(Codes.OpenTasksLeft, 3));
        Fee(world, next).State.Should().NotBe(Codes.HistoryUnreadable);
    }

    [Fact(DisplayName = "405l: links that are not settled yet are \"could not check\", not an unreadable history")]
    public async Task PendingLinks_AreNotChecked()
    {
        var world = await World.CreateAsync();
        world.Stored.Unavailable("links", "dates.earliestPriority");

        var page = await world.PassAsync();

        page.Rights.Single().Should().Match<RenewalRightResult>(r => r.Code == RenewalReadCodes.LinksPending && r.Findings.Count == 0 && r.Slots.Count == 0);
    }

    [Fact(DisplayName = "405l: a period with an outcome this build does not know is \"could not plan\" once, with the reason and the row, whatever the inputs are against the stored ones")]
    public async Task AnUnknownOutcome_CouldNotBePlanned()
    {
        var world = await World.CreateAsync();
        await world.AddPeriodAsync();
        await world.PassAsync();
        var row = world.Stored.Table(IpRenewalPeriodWriter.Table).Values.Single();
        row[IpRenewalPeriodWriter.OutcomeColumn] = new OptionSetValue(100000099);
        world.StateItsRows();

        var page = await world.PassAsync(Day);

        page.Rights.Single().Code.Should().BeNull();
        page.Rights.Single().Findings.Should().ContainSingle().Which.Should().Match<RenewalRecordedFinding>(f =>
            f.Row.Code == Codes.CouldNotPlan && (f.Row.Reason == ExecutorCodes.PeriodOutcomeUnknown || f.Row.Reason == ExecutorCodes.NeighbourOutcomeUnknown) && f.RowIds.Single() == row.Id);
        (page.Counts.CouldNotPlan, page.Counts.Planned, page.Counts.Equal).Should().Be((1, 0, 0));
    }

    [Fact(DisplayName = "405l: two open periods of a right are one finding with both rows, beside the right's other results")]
    public async Task TwoOpenPeriods_AreOneFinding()
    {
        var world = await World.CreateAsync();
        await world.AddPeriodAsync(change: (_, r) => r[EventStateColumns.DueDate] = new DateTime(2027, 3, 1));
        var first = world.Stored.Table(IpRenewalPeriodWriter.Table).Values.Single();
        Said(await world.RightAsync()).Should().Equal(Of(Codes.OtherDueDate, 1));

        var second = world.Stored.AddRow(2);
        world.StateItsRows();
        var right = await world.RightAsync(Day);

        Said(right).Should().Equal(Of(Codes.OtherDueDate, 1), Of(Codes.TwoOpenPeriods, 1));
        right.Findings.Single(f => f.Row.Code == Codes.TwoOpenPeriods).Should().Match<RenewalRecordedFinding>(f =>
            f.Row.Key.Slot == null && f.RowIds.SequenceEqual(new[] { first.Id, second.Id }));
    }

    [Fact(DisplayName = "405l: the rows of design items are counted as not compared: they give no two open periods, and settle no period of the right")]
    public async Task RowsOfDesignItems_AreCounted()
    {
        var world = await World.CreateAsync();
        await world.AddPeriodAsync();
        world.Stored.AddRow(1, IpFactCodesPaid, designItem: Guid.NewGuid());
        world.Stored.AddRow(2, designItem: Guid.NewGuid());

        var page = await world.PassAsync();

        page.DesignItemRowsNotCompared.Should().Be(2);
        page.Rights.Single().Findings.Should().BeEmpty();
        Fee(world, page.Rights.Single()).State.Should().Be(Codes.Equal);
    }

    /// <summary>What a row holds for each value of <see cref="RenewalPeriodOutcome"/>: outcome, decision, who decided and pipeline.</summary>
    public static TheoryData<string, long?, long?, long?, long?, bool> Outcomes() => new()
    {
        { nameof(RenewalPeriodOutcome.Abandoned), IpFactCodes.OutcomeAbandoned, null, null, null, true },
        { nameof(RenewalPeriodOutcome.Abandoned), null, IpRenewalDecisionRules.DecisionAbandon, IpRenewalDecisionRules.ActorUser, null, true },
        { nameof(RenewalPeriodOutcome.StandingAbandoned), IpFactCodes.OutcomeAbandoned, IpRenewalDecisionRules.DecisionAbandon, IpRenewalDecisionRules.ActorStanding, null, true },
        { nameof(RenewalPeriodOutcome.NoOutcome), null, null, null, null, false },
        { nameof(RenewalPeriodOutcome.OnHold), IpFactCodes.OutcomeOnHold, null, null, null, false },
        { nameof(RenewalPeriodOutcome.Paid), IpFactCodes.OutcomePaid, null, null, null, false },
        { nameof(RenewalPeriodOutcome.PaidOtherChannel), IpFactCodes.OutcomePaidOtherChannel, IpRenewalDecisionRules.DecisionPay, IpRenewalDecisionRules.ActorUser, null, false },
        { nameof(RenewalPeriodOutcome.PaidOtherChannelAtCreation), IpFactCodes.OutcomePaidOtherChannel, null, null, null, false },
        { nameof(RenewalPeriodOutcome.NotPayable), IpRenewalDecisionRules.OutcomeNotPayable, null, null, null, false },
        { nameof(RenewalPeriodOutcome.Cancelled), IpRenewalDecisionRules.OutcomeCancelled, null, null, null, false },
        { nameof(RenewalPeriodOutcome.NotPaid), IpFactCodes.OutcomeNotPaid, null, null, null, false },
        { nameof(RenewalPeriodOutcome.Lapsed), null, null, null, IpRenewalDecisionRules.PipelineLapsed, false },
    };

    [Fact(DisplayName = "405l: the outcomes below are every one there is")]
    public void EveryOutcome_IsAsked() => Outcomes().Select(o => (string)o[0]).Distinct().Should().BeEquivalentTo(Enum.GetNames<RenewalPeriodOutcome>());

    [Theory(DisplayName = "405l: an abandoned period with neither an open Task nor a closed record has its own code; one with any other outcome has not")]
    [MemberData(nameof(Outcomes))]
    public async Task AnAbandonedPeriodWithoutARecord(string name, long? outcome, long? decision, long? actor, long? pipeline, bool expected)
    {
        var world = await World.CreateAsync();
        var row = world.Stored.AddRow(1, due: World.DueDate.ToDateTimeUnspecified(), change: Raised);
        foreach (var (column, value) in new[]
                 {
                     (IpRenewalPeriodWriter.OutcomeColumn, outcome), (IpRenewalDecisionRules.DecisionColumn, decision),
                     (IpRenewalDecisionRules.DecisionActorColumn, actor), (IpRenewalDecisionRules.PipelineColumn, pipeline),
                 })
        {
            if (value is { } choice)
                row[column] = new OptionSetValue((int)choice);
        }

        world.StateItsRows();
        (await world.Stored.RightAsync()).Rows.Single().Outcome.ToString().Should().Be(name, "the row holds what the case is about");

        var right = await world.RightAsync();

        right.Code.Should().BeNull();
        var found = right.Findings.Where(f => f.Row.Code == Own.AbandonedWithoutRecord).ToList();
        found.Should().HaveCount(expected ? 1 : 0);
        if (expected)
            found[0].Should().Match<RenewalRecordedFinding>(f => f.Row.Period == 1 && f.Row.Key.Slot == null && f.RowIds.Single() == row.Id && f.Row.DueDate == World.DueDate);
    }

    [Theory(DisplayName = "405l: what stands for an abandoned period: an open Task, a do-not-pay record, or a Task that was closed with an answer; one closed as missed does not. A closed right is asked too; one the engine does not manage, and a period a reinstatement leaves behind, are not")]
    [InlineData("open", false)]
    [InlineData("record", false)]
    [InlineData("answered", false)]
    [InlineData("missed", true)]
    [InlineData("closed right", true)]
    [InlineData("not managed", false)]
    [InlineData("left behind by a reinstatement", false)]
    public async Task WhatStandsForAnAbandonedPeriod(string there, bool expected)
    {
        var world = await World.CreateAsync();
        world.Stored.AddRow(1, (int)IpFactCodes.OutcomeAbandoned, due: World.DueDate.ToDateTimeUnspecified(), change: Raised);
        world.StateItsRows();
        switch (there)
        {
            case "open": world.Stored.AddTask(Due); break;
            case "record": World.Close(world.Stored.AddTask("period:1/" + RenewalMembers.DoNotPay), null, EventStatusCode.Closed); break;
            case "answered": World.Close(world.Stored.AddTask(Due), ContentCompletionOutcome.Abandoned, EventStatusCode.Closed); break;
            case "missed": World.Close(world.Stored.AddTask(Due), ContentCompletionOutcome.Missed, EventStatusCode.Closed); break;
            case "closed right": world.Stored.Facts[Rights.RightA]["asset.status.lifecycle"] = FactValue.OfText("CLOSED"); break;
            case "left behind by a reinstatement": world.Stored.Facts[Rights.RightA]["asset.renewal.reinstatement.skippedThroughPeriod"] = Rights.Whole(1); break;
            default: world.Stored.Facts[Rights.RightA]["asset.renewalScope.code"] = FactValue.OfText("OFF"); break;
        }

        var right = await world.RightAsync();

        right.Code.Should().BeNull();
        right.Findings.Any(f => f.Row.Code == Own.AbandonedWithoutRecord).Should().Be(expected);
    }

    /// <summary>IP's row of a period that the engine raised names the rule.</summary>
    private static void Raised(Entity row) => row[IpRenewalPeriodWriter.RuleRefColumn] = Rights.FeeRule;

    /// <summary>An abandoned period 1 whose row names no rule.</summary>
    private static async Task<World> WithAbandonedWithoutARuleAsync()
    {
        var world = await World.CreateAsync();
        world.Stored.AddRow(1, (int)IpFactCodes.OutcomeAbandoned, due: World.DueDate.ToDateTimeUnspecified());
        world.StateItsRows();
        return world;
    }

    private static bool SaysAbandonedWithoutRecord(RenewalRightResult right) => right.Findings.Any(f => f.Row.Code == Own.AbandonedWithoutRecord);

    /// <summary>The read of a right's period rows.</summary>
    private static bool ReadsPeriodRows(QueryExpression query) => query.EntityName == EngineEventColumns.Table
        && query.Criteria.Conditions.Any(c => c.AttributeName == EngineEventColumns.EngineRight && c.Operator == ConditionOperator.Equal)
        && query.Criteria.Conditions.Any(c => c.AttributeName == EngineEventColumns.MemberKey && c.Operator == ConditionOperator.Like);

    [Theory(DisplayName = "405l: an abandoned period whose row names no rule was raised when an engine row of the right names it, and is then said as any other")]
    [InlineData("claim")]
    [InlineData("unverified claim")]
    [InlineData("missed task")]
    public async Task AbandonedWithoutARule_ButNamedByAnEngineRow_IsSaid(string there)
    {
        var world = await WithAbandonedWithoutARuleAsync();
        switch (there)
        {
            case "claim": world.Stored.AddClaim(1); break;
            case "unverified claim": world.Stored.AddClaim(1, isSealed: false); break;
            default: World.Close(world.Stored.AddTask(Due), ContentCompletionOutcome.Missed, EventStatusCode.Closed); break;
        }

        SaysAbandonedWithoutRecord(await world.RightAsync()).Should().BeTrue();
    }

    [Theory(DisplayName = "405l: the period rows are read once for a right, only when an abandoned period with no rule would be said or an ended one has no claim; a fault of them is \"could not check\"")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThePeriodRows_OfAnAbandonedPeriod(bool aLaterPeriodStands)
    {
        var world = await WithAbandonedWithoutARuleAsync();
        if (aLaterPeriodStands)
            world.Stored.AddClaim(2); // then nothing is asked of period 1's claim

        SaysAbandonedWithoutRecord(await world.RightAsync()).Should().BeFalse("the engine never raised it");
        world.Stored.Queries.Count(ReadsPeriodRows).Should().Be(1);

        world.Stored.Fault = q => ReadsPeriodRows(q) ? new TimeoutException() : null;
        (await world.RightAsync(Day)).Code.Should().Be(RenewalReadCodes.CompletionsUnavailable);
    }

    [Fact(DisplayName = "405l: an abandoned period whose row names its rule costs no read of the period rows")]
    public async Task ARaisedAbandonedPeriod_CostsNoReadOfThePeriodRows()
    {
        var world = await World.CreateAsync();
        world.Stored.AddRow(1, (int)IpFactCodes.OutcomeAbandoned, due: World.DueDate.ToDateTimeUnspecified(), change: Raised);
        world.StateItsRows();
        world.Stored.AddClaim(1);

        SaysAbandonedWithoutRecord(await world.RightAsync()).Should().BeTrue();

        world.Stored.Queries.Count(ReadsPeriodRows).Should().Be(0);
    }

    // ── Rights with no slot, and slots that go ──

    [Fact(DisplayName = "405l: rights no rule covers are counted for their office and give no finding; a type with no renewal fee is not counted")]
    public async Task RightsWithoutARule_AreCountedPerOffice()
    {
        var world = await World.CreateAsync();
        world.Stored.Facts[Rights.RightA]["asset.office.st3Code"] = FactValue.OfText("ZZ");
        world.Stored.Facts[Rights.RightB]["asset.filingType.code"] = FactValue.OfText("US-PAT-PROV");

        var page = await world.PassAsync(rights: [Rights.RightA, Rights.RightB]);

        page.NoRuleByOffice.Should().BeEquivalentTo(new Dictionary<string, int> { ["ZZ"] = 1 });
        page.Counts.Should().Be(new RenewalPassCounts { NoRule = 1 });
        page.Rights.Should().OnlyContain(r => r.Code == null && r.Findings.Count == 0);
        (await world.RowsAsync()).Slot(World.Key(null))!.State.Should().Be(Codes.NoRenewalRule);
    }

    [Theory(DisplayName = "405l: when no rule covers the right any more, or those of another slot do, what was remembered of the earlier slot is said with that slot until it is settled; its row then says nothing is due")]
    [InlineData("asset.office.st3Code", "ZZ", ExpectedRenewalCodes.NoRule)]
    [InlineData("asset.ipType", "TRADEMARK", RenewalServiceReasons.SlotNotExpected)]
    public async Task ASlotThatIsNotExpectedAnyMore_IsSettled(string fact, string value, string reason)
    {
        var world = await World.CreateAsync();
        var tasks = await world.AddPeriodAsync();
        await world.PassAsync();
        world.Stored.Facts[Rights.RightA][fact] = FactValue.OfText(value);

        foreach (var pass in new[] { 1, 2 })
        {
            var right = await world.RightAsync(Day * pass);
            var of = right.Findings.Where(f => f.Row.Key.Slot == world.Slot).Should().ContainSingle().Subject;
            (of.Row.Code, of.Row.Period, of.Row.Reason, of.Row.PassesSeen).Should().Be((Codes.PeriodMoved, 1, reason, pass));
            of.RowIds.Should().Equal(tasks.Due.Id);
            Fee(world, right).Inputs.Should().Be(RenewalStoredInputs.NotComputed);
        }

        World.Close(tasks.Due, ContentCompletionOutcome.NotApplicable);
        world.Stored.AddRow(1, (int)IpRenewalDecisionRules.OutcomeNotPayable);
        world.StateItsRows();
        var last = await world.RightAsync(Day * 3);

        last.Code.Should().BeNull();
        last.Findings.Should().NotContain(f => f.Row.Key.Slot == world.Slot);
        Fee(world, last).Should().Match<RenewalSlotResult>(s => s.State == Codes.NothingDue && s.Reason == reason && s.Period == null);
    }

    [Fact(DisplayName = "405l: a period that another slot expects now is compared there and is not said as moved; the open Task of the earlier slot is said with that slot")]
    public async Task APeriodThatAnotherSlotExpects_IsNotMoved()
    {
        var world = await World.CreateAsync();
        var tasks = await world.AddPeriodAsync();
        await world.PassAsync();
        var facts = world.Stored.Facts[Rights.RightA];
        facts["asset.filingType.code"] = FactValue.OfText("US-PAT-RE");
        facts["asset.parent.filingTypeCode"] = FactValue.OfText("US-PAT-UTIL");
        facts["asset.parent.dates.grant"] = facts["asset.dates.grant"];

        var right = await world.RightAsync(Day);

        right.Slots.Where(s => s.Period is not null).Select(s => (s.Slot, s.Period)).Should().Equal([("US-PAT-MAINT-FEE-REISSUE", 1)],
            "that is the case's premise; the slots are " + string.Join("; ", right.Slots));
        right.Findings.Where(f => f.Row.Key.Slot == world.Slot).Should().ContainSingle().Which.Should().Match<RenewalRecordedFinding>(f =>
            f.Row.Code == Codes.OpenTasksLeft && f.Row.Period == 1 && f.RowIds.Single() == tasks.Due.Id);
        (await world.RowsAsync()).Slot(World.Key(world.Slot))!.ExpectedPeriod.Should().BeNull();
    }

    [Theory(DisplayName = "405l: a right that is closed, or that the engine does not manage any more, is said once with the period and its open Tasks, then only its open Tasks, then nothing")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARightThatIsNotPlannedAnyMore(bool closed)
    {
        var world = await World.CreateAsync();
        var tasks = await world.AddPeriodAsync();
        await world.PassAsync();
        var facts = world.Stored.Facts[Rights.RightA];
        facts[closed ? "asset.status.lifecycle" : "asset.renewalScope.code"] = FactValue.OfText(closed ? "CLOSED" : "OFF");

        var first = await world.RightAsync(Day);
        first.Findings.Should().ContainSingle().Which.Should().Match<RenewalRecordedFinding>(f => f.Row.Code == Codes.RightNotPlanned && f.Row.Period == 1 && f.RowIds.Single() == tasks.Due.Id);
        Said(await world.RightAsync(Day * 2)).Should().Equal(Of(Codes.OpenTasksLeft, 1));
        World.Close(tasks.Due, ContentCompletionOutcome.NotApplicable);
        var last = await world.PassAsync(Day * 3);

        last.Rights.Single().Findings.Should().BeEmpty();
        Fee(world, last.Rights.Single()).State.Should().Be(Codes.NothingDue);
        last.Counts.Planned.Should().Be(0);
    }

    [Fact(DisplayName = "405l: a Task of a rule the release does not have is compared with the right as a whole, once")]
    public async Task ATaskWithNoSlot_IsOfTheWholeRight()
    {
        var world = await World.CreateAsync();
        await world.AddPeriodAsync();
        var other = world.Stored.AddTask("period:4/due", rule: "RULE-THAT-IS-GONE");

        var page = await world.PassAsync();

        page.Rights.Single().Findings.Should().ContainSingle().Which.Should().Match<RenewalRecordedFinding>(f =>
            f.Row.Code == Codes.OpenTasksLeft && f.Row.Period == 4 && f.Row.Key.Slot == null && f.RowIds.Single() == other.Id);
        Fee(world, page.Rights.Single()).State.Should().Be(Codes.Equal);
    }

    // ── The seal ──

    [Theory(DisplayName = "405l: a Task that is not verified has its own finding and count by its kind, may be shown at once when its seal is missing, and does not count as the period's Task")]
    [InlineData(RenewalTaskSeal.Mismatch, Codes.TaskChangedOutside)]
    [InlineData(RenewalTaskSeal.MadeBeforeSeal, Codes.TaskMadeBeforeSeal)]
    [InlineData(RenewalTaskSeal.HasNoSeal, Codes.TaskHasNoSeal)]
    public async Task ATaskThatIsNotVerified(object seal, string code)
    {
        var world = await World.CreateAsync();
        var tasks = await world.AddPeriodAsync(isSealed: (RenewalTaskSeal)seal == RenewalTaskSeal.Mismatch, change: (_, r) =>
        {
            if ((RenewalTaskSeal)seal == RenewalTaskSeal.MadeBeforeSeal)
                r["createdon"] = Rights.SealStart.AddDays(-1);
        });
        world.Stored.AddAction();
        world.AddRunOf(tasks);
        if ((RenewalTaskSeal)seal == RenewalTaskSeal.Mismatch)
            tasks.Due[EngineEventColumns.RuleVersion] = "2";

        var page = await world.PassAsync();

        var found = page.Rights.Single().Findings.Should().ContainSingle().Subject;
        (found.Row.Code, found.Row.RowId, found.Row.DueDate).Should().Be((code, tasks.Due.Id, World.DueDate));
        found.Row.IsReadyToShow(LocalDate.FromDateTime(World.Day1.UtcDateTime)).Should().Be(code != Codes.TaskChangedOutside);
        (page.Counts.SealMismatch, page.Counts.MadeBeforeSeal, page.Counts.HasNoSeal).Should().Be(
            (code == Codes.TaskChangedOutside ? 1 : 0, code == Codes.TaskMadeBeforeSeal ? 1 : 0, code == Codes.TaskHasNoSeal ? 1 : 0));
        page.MissingSealEarliestDue.Should().Be(code == Codes.TaskChangedOutside ? null : World.DueDate);
        page.Counts.MissingSealDueSoon.Should().Be(0);
        (await world.RowsAsync()).Slot(World.Key(world.Slot))!.LastTaskId.Should().BeNull();
        page.UnplacedTasks.Should().BeEmpty();

        var soon = await world.PassAsync(World.DueDate.PlusDays(-30).AtMidnight().InUtc().ToDateTimeOffset() - World.Day1);
        soon.Counts.MissingSealDueSoon.Should().Be(code == Codes.TaskChangedOutside ? 0 : 1);
    }

    [Fact(DisplayName = "405l: a changed Task whose row names right B is reported under right A, whose trusted run created it, and not under B")]
    public async Task AChangedTask_IsOfTheRightItsRunNames()
    {
        var world = await World.CreateAsync();
        var tasks = await world.AddPeriodAsync();
        world.Stored.AddAction();
        world.AddRunOf(tasks);
        foreach (var column in new[] { EngineEventColumns.EngineRight, EngineEventRegardingLock.RightColumn })
            tasks.Due[column] = new EntityReference(EngineEventColumns.EngineRightTable, Rights.RightB);

        var page = await world.PassAsync(rights: [Rights.RightA, Rights.RightB]);

        var (a, b) = (page.Rights.Single(r => r.RightId == Rights.RightA), page.Rights.Single(r => r.RightId == Rights.RightB));
        a.Findings.Should().ContainSingle().Which.Should().Match<RenewalRecordedFinding>(f => f.Row.Code == Codes.TaskChangedOutside && f.RowIds.Single() == tasks.Due.Id);
        b.Findings.Should().BeEmpty();
        Fee(world, b).State.Should().Be(Codes.Start, "the Task is another right's");
        page.UnplacedTasks.Should().Equal(new RenewalUnplacedTask(tasks.Due.Id, Codes.TaskChangedOutside, Rights.RightA));
        page.Counts.SealMismatch.Should().Be(1);
    }

    [Theory(DisplayName = "405l: a changed Task that names another period, member or rule now is the one its trusted run planned: it is reported as changed there, and not as deleted")]
    [InlineData(EngineEventColumns.MemberKey, "period:2/due")]
    [InlineData(EngineEventColumns.MemberKey, "period:1/grace")]
    [InlineData(EngineEventColumns.RuleKey, "RULE-THAT-IS-GONE")]
    public async Task AChangedTaskThatNamesAnother_IsTheOneItsRunPlanned(string column, string now)
    {
        var world = await World.CreateAsync();
        var tasks = await world.AddPeriodAsync();
        world.Stored.AddAction();
        world.AddRunOf(tasks);
        tasks.Due[column] = now;

        var page = await world.PassAsync();

        var right = page.Rights.Single();
        right.Findings.Should().ContainSingle().Which.Should().Match<RenewalRecordedFinding>(f =>
            f.Row.Code == Codes.TaskChangedOutside && f.Row.Period == 1 && f.Row.Key.Slot == world.Slot && f.RowIds.Single() == tasks.Due.Id);
        page.UnplacedTasks.Should().BeEmpty();
        page.Counts.SealMismatch.Should().Be(1);
    }

    [Fact(DisplayName = "405o (uac-r2): a verified Task that a trusted run names with another period is the Task its own stamps say: it stays with its own period and member, and the run's period is not given a Task")]
    public async Task AVerifiedTaskThatARunNamesElsewhere_StaysWhereItIs()
    {
        var world = await World.CreateAsync();
        var tasks = await world.AddPeriodAsync(change: (member, r) =>
        {
            if (member == RenewalMembers.Due)
                r[EventStateColumns.DueDate] = World.DueDate.PlusDays(-7).ToDateTimeUnspecified(); // a difference, so that the runs are read
        });
        world.Stored.AddAction();
        world.Stored.AddRun(period: 2, intents: [(RenewalMembers.Due, nameof(IntentState.Applied), null, tasks.Due.Id)]);

        var page = await world.PassAsync();

        world.Stored.RunReads.Should().NotBeEmpty("the test's premise");
        var right = page.Rights.Single();
        Said(right).Should().Equal(Of(Codes.OtherDueDate, 1));
        right.Findings.Single().RowIds.Should().Equal(tasks.Due.Id);
        (Fee(world, right).ToStart, page.UnplacedTasks.Count).Should().Be((false, 0));
        (await world.RowsAsync()).Slot(World.Key(world.Slot))!.LastTaskId.Should().Be(tasks.Due.Id);
    }

    [Theory(DisplayName = "405o (uac-r2): what a trusted run planned a Task as replaces the period, member and rule of a Task that is not verified, and none of them of a verified one")]
    [InlineData(true)]
    [InlineData(false)]
    public void WhatARunPlanned_NeverReplacesAVerifiedTasksOwn(bool verified)
    {
        var row = new RenewalTaskRow
        {
            Id = Guid.NewGuid(),
            Slot = "slot",
            Period = 1,
            Member = RenewalMembers.Due,
            RuleKey = "RULE-A",
            AppCreated = true,
            Seal = verified ? RenewalTaskSeal.Verified : RenewalTaskSeal.Mismatch,
            State = RenewalTaskState.Open,
            Outcome = null,
            DueDate = World.DueDate,
            DueDateSetByPerson = false,
        };
        var runs = new RenewalCheckRuns { PlannedAs = new Dictionary<Guid, RenewalPlannedTask> { [row.Id] = new("another slot", 2, RenewalMembers.Grace, "RULE-B") } };

        var told = runs.WithPlan([new RenewalCheckTask(row, Rights.RightA, null, null, null)]).Single().Row;

        told.Should().Be(verified ? row : row with { Slot = "another slot", Period = 2, Member = RenewalMembers.Grace, RuleKey = "RULE-B" });
    }

    [Theory(DisplayName = "405l: a changed Task that no trusted run places is given by its id with no right, and its period is not said to be absent")]
    [InlineData("no run")]
    [InlineData("a run that does not name it")]
    [InlineData("a run a person made")]
    public async Task AChangedTaskThatNothingPlaces(string run)
    {
        var world = await World.CreateAsync();
        world.Stored.AddAction();
        var runId = run switch
        {
            "no run" => (Guid?)null,
            "a run a person made" => world.Stored.AddRun(by: Rights.Person),
            _ => world.Stored.AddRun(planned: false),
        };
        var task = world.Stored.AddTask(Due, run: runId);
        task[EngineEventColumns.RuleVersion] = "2";

        var page = await world.PassAsync();

        page.UnplacedTasks.Should().Equal(new RenewalUnplacedTask(task.Id, Codes.TaskChangedOutside, null));
        page.Counts.SealMismatch.Should().Be(0);
        var right = page.Rights.Single();
        right.Code.Should().BeNull();
        Fee(world, right).Should().Match<RenewalSlotResult>(s => s.State == Own.CouldNotCheck && s.Reason == RenewalServiceReasons.TaskNotPlaced && !s.ToStart);
        right.Findings.Should().BeEmpty();
        page.Counts.CouldNotCheck.Should().Be(1);
    }

    // ── Planned again ──

    [Fact(DisplayName = "405l: a period that was planned again is judged by its newest attempt; a fault of that source is \"could not check\"")]
    public async Task TheNewestAttempt_JudgesThePeriod()
    {
        async Task<RenewalPageResult> With(RenewalAttemptSource? attempts)
        {
            var world = await World.CreateAsync();
            var old = await world.AddPeriodAsync();
            World.Close(old.Due, ContentCompletionOutcome.NotApplicable);
            world.Stored.AddAction();
            world.AddRunOf(old);
            var task = world.Stored.AddTask(Due);
            world.Stored.Attempts = attempts ?? new RenewalAttemptSource((_, slot, _) => Task.FromResult<IReadOnlyDictionary<int, RenewalAttempt>>(slot == world.Slot
                ? new Dictionary<int, RenewalAttempt> { [1] = new() { TaskIds = [task.Id], Run = null, CloseRefusedNoRow = false } }
                : new Dictionary<int, RenewalAttempt>()));
            return await world.PassAsync();
        }

        (await With(null)).Rights.Single().Findings.Should().BeEmpty();
        Said((await With(new RenewalAttemptSource())).Rights.Single()).Should().Equal(Of(Codes.NeedsConfirming, 1));
        (await With(new RenewalAttemptSource((_, _, _) => throw new TimeoutException()))).Rights.Single().Code.Should().Be(RenewalReadCodes.AttemptsUnavailable);
    }

    // ── What goes wrong with one right, or with a write ──

    [Fact(DisplayName = "405l: a right that faults does not stop the page and keeps what is known of it; a second failure is a finding; a pass that can read it again clears it")]
    public async Task ARightThatFaults()
    {
        var world = await World.CreateAsync();
        await world.AddPeriodAsync(change: (_, r) => r[EventStateColumns.DueDate] = new DateTime(2027, 3, 1));
        await world.PassAsync();
        world.Stored.Resolves[Rights.RightA] = () => throw new TimeoutException();

        var first = await world.PassAsync(Day, rights: [Rights.RightA, Rights.RightB]);

        first.Rights.Select(r => (r.RightId, r.Code)).Should().Equal((Rights.RightA, RenewalReadCodes.FactsUnavailable), (Rights.RightB, null));
        Fee(world, first.Rights[1]).State.Should().Be(Codes.Start);
        first.Rights[0].Findings.Should().BeEmpty();
        first.Counts.Should().Be(new RenewalPassCounts { Planned = 1, ToStart = 1, CouldNotCheck = 1 });
        (await world.FindingsAsync()).Should().Equal((Codes.OtherDueDate, (int?)1));
        (await world.RowsAsync()).Slot(World.Key(world.Slot))!.Should().Match<RenewalSlotRow>(r => r.ExpectedPeriod == 1 && r.DueDate == World.DueDate);

        var second = await world.RightAsync(Day + TimeSpan.FromMinutes(10));
        Said(second).Should().Equal(Of(Own.CouldNotCheck, null, RenewalReadCodes.FactsUnavailable));
        second.Findings.Single().Row.DueDate.Should().Be(World.DueDate);
        (await world.FindingsAsync()).Select(f => f.Code).Should().Equal(Own.CouldNotCheck, Codes.OtherDueDate);

        world.Stored.Resolves.Clear();
        var third = await world.RightAsync(Day * 2);
        third.Code.Should().BeNull();
        Said(third).Should().Equal(Of(Codes.OtherDueDate, 1));
        third.Findings.Single().Row.PassesSeen.Should().Be(2, "it was known before");
        (await world.FindingsAsync()).Should().Equal((Codes.OtherDueDate, (int?)1));

        world.Stored.Resolves[Rights.RightA] = () => throw new TimeoutException();
        (await world.RightAsync(Day * 3)).Findings.Should().BeEmpty("the failures are not in a row");
    }

    [Fact(DisplayName = "405l: Tasks that cannot be read never give \"equal\", \"nothing due\" or a start")]
    public async Task TasksThatCannotBeRead()
    {
        var world = await World.CreateAsync();
        await world.AddPeriodAsync();
        world.Stored.Fault = q => q.EntityName == EngineEventColumns.Table ? new TimeoutException() : null;

        var page = await world.PassAsync();

        page.Rights.Single().Should().Match<RenewalRightResult>(r => r.Code == RenewalReadCodes.TasksUnavailable && r.Slots.Count == 0);
        page.Counts.Should().Be(new RenewalPassCounts { CouldNotCheck = 1 });
    }

    [Fact(DisplayName = "405l: what could not be recorded is \"could not check\" with that code on the right's row, and the page goes on")]
    public async Task AWriteThatFaults()
    {
        var world = await World.CreateAsync();
        await world.AddPeriodAsync();
        var faults = 1;
        world.Table.WriteFaultOf = _ => faults-- > 0 ? new TimeoutException() : null;

        var page = await world.PassAsync(rights: [Rights.RightA, Rights.RightB]);

        page.Rights.Select(r => r.Code).Should().Equal(RenewalServiceReasons.NotRecorded, null);
        page.Counts.Should().Be(new RenewalPassCounts { Planned = 1, ToStart = 1, CouldNotCheck = 1 });
        var rows = await world.RowsAsync();
        rows.Slot(World.Key(world.Slot)).Should().BeNull("one write: all or nothing");
        rows.Slot(World.Key(null))!.Should().Match<RenewalSlotRow>(r => r.State == Own.CouldNotCheck && r.Reason == RenewalServiceReasons.NotRecorded);

        (await world.RightAsync(Day)).Code.Should().BeNull();
    }

    [Fact(DisplayName = "405l: a row that another writer changed after it was read is not written over; the next pass records")]
    public async Task ARowThatChangedMeanwhile()
    {
        var world = await World.CreateAsync();
        var tasks = await world.AddPeriodAsync();
        await world.PassAsync();
        tasks.Due[EventStateColumns.DueDate] = new DateTime(2027, 3, 1);
        var id = Column.IdOf(RenewalCheckRowKind.Slot, RenewalCheckStore.KeyValues(World.Key(world.Slot)));
        world.Table.BeforeTransaction = () =>
        {
            world.Table.BeforeTransaction = null;
            world.Table.Change(id, Rights.App, (Column.Attempts, 3));
        };
        // The slot row is written only when something on it differs.
        world.Stored.Facts[Rights.RightA]["asset.entitySize"] = FactValue.OfText("SMALL");

        (await world.RightAsync(Day)).Code.Should().Be(RenewalServiceReasons.NotRecorded);
        (await world.RowsAsync()).Slot(World.Key(world.Slot))!.Attempts.Should().Be(3);
        (await world.FindingsAsync()).Should().BeEmpty();

        Said(await world.RightAsync(Day * 2)).Should().Equal(Of(Codes.OtherDueDate, 1));
    }

    [Fact(DisplayName = "405l: when what is remembered cannot be read, nothing is recorded and no right is compared; the code is in the answer")]
    public async Task AMemoryThatCannotBeRead()
    {
        var world = await World.CreateAsync();
        world.Table.ReadFault = (Column.Table, 0, new TimeoutException());

        var page = await world.PassAsync(rights: [Rights.RightA, Rights.RightB]);

        page.Rights.Should().HaveCount(2).And.OnlyContain(r => r.Code == RenewalServiceReasons.MemoryUnavailable);
        page.Counts.Should().Be(new RenewalPassCounts { CouldNotCheck = 2 });
        world.Table.Writes.Should().Be(0);
        world.Stored.Asked.Should().BeEmpty();
        world.Stored.Log.Text.Should().Contain(RenewalServiceReasons.MemoryUnavailable);
    }

    [Fact(DisplayName = "405l: a right with more rows than one read gives is the only one of its page whose memory is not known")]
    public async Task ARightWithTooManyRows()
    {
        var world = await World.CreateAsync();
        for (var i = 0; i < RenewalCheckStore.MaxRows; i++)
            world.Table.Put(new Entity(Column.Table, Guid.NewGuid()) { [Column.RightId] = Rights.RightA.ToString("D") }, Rights.App);

        var page = await world.PassAsync(rights: [Rights.RightA, Rights.RightB]);

        page.Rights.Select(r => (r.RightId, r.Code)).Should().Equal((Rights.RightA, RenewalServiceReasons.MemoryUnavailable), (Rights.RightB, null));
        world.Stored.Asked.Select(a => a.RightId).Distinct().Should().Equal(Rights.RightB);
    }

    [Fact(DisplayName = "405l: a row a person changed is not used, is counted, and is replaced once with what it held")]
    public async Task ARowAPersonChanged()
    {
        var world = await World.CreateAsync();
        await world.AddPeriodAsync();
        await world.PassAsync();
        var id = Column.IdOf(RenewalCheckRowKind.Slot, RenewalCheckStore.KeyValues(World.Key(world.Slot)));
        world.Table.Change(id, Rights.Person, (Column.Period, 9));

        var page = await world.PassAsync(Day);

        page.RowsNotUsed.Should().Equal(new RenewalRowNotUsed(id, RunIntegrity.ForeignModified));
        page.Rights.Single().Replaced.Should().Equal(id);
        page.Rights.Single().Findings.Should().BeEmpty("the period it named was not believed");
        (page.Counts.RowsIgnored, page.Counts.RowsReplaced).Should().Be((1, 1));
        (await world.RowsAsync()).Slot(World.Key(world.Slot))!.ExpectedPeriod.Should().Be(1);

        var next = await world.PassAsync(Day * 2);
        (next.Counts.RowsIgnored, next.Counts.RowsReplaced).Should().Be((0, 0));
    }

    // ── The call ──

    [Fact(DisplayName = "405l: nothing is read while the application's identity is not confirmed")]
    public async Task AnIdentityThatIsNotConfirmed()
    {
        var world = await World.CreateAsync();
        world.Identity = default!;

        await FluentActions.Awaiting(() => world.PassAsync()).Should().ThrowAsync<Exception>();

        world.Table.Reads.Should().Be(0);
        world.Stored.Asked.Should().BeEmpty();
    }

    [Theory(DisplayName = "405l: the caller's cancellation is thrown wherever it comes, and is recorded as nothing; the same fault without it is \"could not check\"")]
    [InlineData("memory", RenewalServiceReasons.MemoryUnavailable)]
    [InlineData("facts", RenewalReadCodes.FactsUnavailable)]
    [InlineData("runs", RenewalReadCodes.RunsUnavailable)]
    [InlineData("write", RenewalServiceReasons.NotRecorded)]
    public async Task ACancellation_IsThrown(string at, string code)
    {
        foreach (var cancelled in new[] { true, false })
        {
            var world = await World.CreateAsync();
            world.Stored.AddAction();
            using var source = new CancellationTokenSource();
            var done = false;
            Exception Fault()
            {
                done = true;
                if (cancelled)
                    source.Cancel();
                return new OperationCanceledException();
            }

            switch (at)
            {
                case "memory": world.Table.ReadFaultOf = () => done ? null : Fault(); break;
                case "facts": world.Stored.Resolves[Rights.RightA] = () => throw Fault(); break;
                case "runs": world.Stored.Fault = q => q.EntityName == RunRecorder.RunEntity ? Fault() : null; break;
                default: world.Table.BeforeTransaction = () => { if (!done) throw Fault(); }; break;
            }

            if (cancelled)
            {
                await FluentActions.Awaiting(() => world.PassAsync(ct: source.Token)).Should().ThrowAsync<OperationCanceledException>();
                world.Table.Writes.Should().Be(0);
            }
            else
            {
                (await world.PassAsync(ct: source.Token)).Rights.Single().Code.Should().Be(code);
            }
        }
    }

    [Fact(DisplayName = "405l: a right that is named twice is checked once; more rights than a page holds is refused")]
    public async Task ThePageItself()
    {
        var world = await World.CreateAsync();

        (await world.PassAsync(rights: [Rights.RightA, Rights.RightA])).Rights.Should().ContainSingle();

        var many = Enumerable.Range(0, RenewalCheckReader.MaxRights + 1).Select(_ => Guid.NewGuid()).ToArray();
        await FluentActions.Awaiting(() => world.PassAsync(rights: many)).Should().ThrowAsync<ArgumentOutOfRangeException>();
    }
}
