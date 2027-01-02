using System.Globalization;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405c: a do-not-renew plan of the committed release (US-PAT-MAINT-FEE, which declares no instruction Task type)
/// from the real evaluator, through the real <see cref="PlanExecutor"/>, the real create body, IP's own W3 writer and its W5 standing hand-off.
/// Only the Dataverse service, the rows and the owner resolver are doubles. Rulings of uac-r2 pinned here: the record Task is stored closed with
/// the full engine stamps; a person reopening it natively brings nothing back; and (2026-12-22) which of the period's two alternatives is created
/// follows what IP answers at the delivery, never the plan.
/// <para>The standing is W5's own, computed over these rows (<see cref="Confirming"/> only counts the calls); "the switch is off" is the real handler
/// with its option off. <see cref="AnsweringRenewal"/> replaces the standing in the real answer where a test walks every answer over one stored
/// state (<see cref="TheAlternativesTable"/>) or seeds a period with no Task; the same answers from IP's stored state are in the RealStanding part.
/// The committed rule plans no grace Task, so <see cref="WithGrace"/> adds one as a rule with a grace Task type would.</para>
/// </summary>
public sealed partial class DoNotRenewExecutionTests
{
    private const string RuleKey = "US-PAT-MAINT-FEE";
    private const string RecordMember = "period:1/do-not-pay";
    private const string DueMember = "period:1/due";
    private const string GraceMember = "period:1/grace";

    private static readonly Guid Action = Guid.Parse("405c0000-0000-4000-8000-000000000001");
    private static readonly Guid Run = Guid.Parse("405c0000-0000-4000-8000-0000000000a1");
    private static readonly Guid LaterRun = Guid.Parse("405c0000-0000-4000-8000-0000000000a2");
    private static readonly Guid Right = Guid.Parse("405c0000-0000-4000-8000-0000000000b1");
    private static readonly Guid Parent = Guid.Parse("405c0000-0000-4000-8000-0000000000b0");
    private static readonly Guid Family = Guid.Parse("405c0000-0000-4000-8000-0000000000f1");
    private static readonly Guid App = Guid.Parse("405c0000-0000-4000-8000-0000000000ee");
    private static readonly Guid Person = Guid.Parse("405c0000-0000-4000-8000-0000000000cc");
    private static readonly Guid RecordWriter = Guid.Parse("405c0000-0000-4000-8000-0000000000ab");
    private static readonly LocalDate Grant = new(2023, 6, 13);

    // The client's standing instruction (sprk_renewalinstruction).
    private const int Ask = 659490001;
    private const int DoNotRenew = 659490002;

    private readonly World _world = new();

    [Fact(DisplayName = "405c must-fire: a do-not-renew run whose period IP confirms abandoned writes the period and one Task stored closed as Abandoned, closed by the application, with every engine stamp; nothing is open and nobody is assigned")]
    public async Task ADoNotRenewRun_StoresOneClosedRecord()
    {
        var plan = Plan(await ContentAsync());
        plan.Intents.Select(i => (i.Kind, i.MemberKey)).Should().Equal(
            (IntentKind.RaiseRenewal, "period:1"), (IntentKind.CreateTask, RecordMember), (IntentKind.CreateTask, DueMember));

        var result = await ExecuteAsync(plan, Run, Confirming());

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Select(i => (i.State, i.Code)).Should().Equal(
            ("Applied", null), ("Applied", null), ("NotChosen", ExecutorCodes.PeriodAbandoned));
        Members().Should().Equal(RecordMember);
        _world.Transactions.Should().NotBeEmpty("W3 wrote the period");
        _world.Standing.Creates.Should().Be(1, "W5 recorded the standing instruction's abandon on it");

        var intent = plan.Intents.OfType<CreateTaskIntent>().Single(i => i.MemberKey == RecordMember);
        var record = _world.Record();
        Choice(record, EventStateColumns.StatusCode).Should().Be(EventStatusCode.Closed);
        Choice(record, EventStateColumns.StateCode).Should().Be(0);
        Choice(record, EngineEventColumns.CompletionOutcome).Should().Be(CompletionOutcomeChoice.Of(ContentCompletionOutcome.Abandoned));
        record.Contains(EventStateColumns.CompletedDate).Should().BeFalse("nobody completed it");
        EngineTaskRow.IsOpenWork(record).Should().BeFalse("no open-work query returns it");

        // uac-r2 condition 1: an engine row like any other, bound by its intent key.
        EngineTaskRow.IsAppCreated(record, App).Should().BeTrue();
        record.GetAttributeValue<string>(EngineEventColumns.IntentKey).Should().Be(intent.IntentId);
        record.GetAttributeValue<string>(EngineEventColumns.RuleKey).Should().Be(RuleKey);
        record.GetAttributeValue<string>(EngineEventColumns.RuleVersion).Should().Be(intent.Rule.Version.ToString(CultureInfo.InvariantCulture));
        record.GetAttributeValue<string>(EngineEventColumns.ContentHash).Should().Be(intent.Rule.ContentHash);
        record.GetAttributeValue<string>(EngineEventColumns.ReleaseId).Should().Be(plan.Release);
        record.GetAttributeValue<string>(EngineEventColumns.RunId).Should().Be(Run.ToString("D"));
        record.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction).Id.Should().Be(Action);
        record.GetAttributeValue<EntityReference>(EngineEventColumns.EngineRight).Id.Should().Be(Right);
        EngineTaskRow.CreatingVersionOf(record.Verified(App), Action).Should().Be(intent.Rule.Version);
        EngineTaskRow.IsDoNotPayRecord(record.Verified(App), Action).Should().BeTrue();
    }

    /// <summary>
    /// uac-r2's precise must-not-fire: the record Task reopened natively is no decision. Redelivered to the same run, and evaluated again by a
    /// later one, the plan is the same bytes, and no Task, W3 write or W5 write follows.
    /// </summary>
    [Fact(DisplayName = "405c must-not-fire (uac-r2): a natively reopened do-not-pay record changes no plan, creates no Task and causes no W3 or W5 write")]
    public async Task AReopenedRecord_BringsNothingBack()
    {
        var content = await ContentAsync();
        var plan = Plan(content, await OpenBlocksAsync());
        await ExecuteAsync(plan, Run, Confirming());
        var rows = _world.Rows.Keys.ToList();
        var (transactions, standing, records) = (_world.Transactions.Count, _world.Standing.Creates, _world.Records.Count);

        _world.PersonReopens(_world.Record());
        EngineTaskRow.IsOpenWork(_world.Record()).Should().BeTrue("the person's reopen took");

        // The engine's only read of Task state into a plan is the open blocks: read again over the reopened row.
        var again = Plan(content, await OpenBlocksAsync());
        PlanJson.Canonical(again).Should().Equal(PlanJson.Canonical(plan), "planning follows IP's facts, never the Task's state");
        again.Intents.Select(i => i.MemberKey).Should().Equal("period:1", RecordMember, DueMember);

        // Once IP reports the period recorded, nothing is planned for it, whatever the Task's state is.
        var recorded = Plan(content, [], lastRecordedPeriod: 1);
        recorded.Intents.Should().BeEmpty("the period is recorded, and there is nothing after a period the client does not renew");
        recorded.Diagnostics.Should().NotContain(d => d.Kind == PlanDiagnosticKind.MissingFact);
        PlanJson.Canonical(Plan(content, await OpenBlocksAsync(), lastRecordedPeriod: 1)).Should().Equal(PlanJson.Canonical(recorded));

        foreach (var run in new[] { Run, LaterRun })
        {
            var result = await ExecuteAsync(again, run, Confirming());

            result.State.Should().Be(PlanExecutionState.Executed);
            result.Intents![1].State.Should().Be(nameof(IntentState.AlreadyApplied), "the claim is held by the person's row, which is left as it is");
        }

        _world.Rows.Keys.Should().BeEquivalentTo(rows, "no new row");
        _world.Rows.Values.Select(r => r.GetAttributeValue<string>(EngineEventColumns.MemberKey)).Where(m => m is not null)
            .Should().NotContain(m => m!.EndsWith("/instruction") || m.EndsWith("/due") || m.EndsWith("/grace"));
        _world.Transactions.Should().HaveCount(transactions, "no W3 write, and none by W5 on the period");
        _world.Standing.Creates.Should().Be(standing, "no W5 record");
        _world.Records.Should().HaveCount(records);
        Choice(_world.Record(), EventStateColumns.StatusCode).Should().Be(EventStatusCode.Open, "the person's edit is not undone either");
    }

    [Fact(DisplayName = "405c: a second delivery, and a later run of the same Action, create nothing")]
    public async Task ASecondDelivery_CreatesNothing()
    {
        var plan = Plan(await ContentAsync());
        await ExecuteAsync(plan, Run, Confirming());
        var transactions = _world.Transactions.Count;

        (await ExecuteAsync(plan, Run, Confirming())).State.Should().Be(PlanExecutionState.Executed);
        (await ExecuteAsync(plan, LaterRun, Confirming())).State.Should().Be(PlanExecutionState.Executed);

        _world.Rows.Should().HaveCount(2, "the period's claim and the record Task");
        _world.Creates.Should().Be(2);
        _world.Transactions.Should().HaveCount(transactions);
        Choice(_world.Record(), EventStateColumns.StatusCode).Should().Be(EventStatusCode.Closed);
    }

    // ── uac-r2 2026-12-22: which alternative is created ──

    /// <summary>uac-r2's table, every cell, by the same run (a retry) and by a later one: what exists, what IP answers now, what exists after.</summary>
    [Theory(DisplayName = "405c must-fire (uac-r2's table): the side created follows IP's answer at this delivery, the open side wins once it exists, and Settled creates nothing")]
    [MemberData(nameof(Table))]
    public async Task TheAlternativesTable(string exists, string answer, string expected, string code, bool sameRun)
    {
        var plan = WithGrace(Plan(await ContentAsync()));
        await SeedAsync(plan, exists);
        Members().Should().Equal(Split(exists), "the test's premise");
        var before = _world.Rows.Keys.ToList();
        var log = new ChoiceLog();

        var result = await ExecuteAsync(plan, sameRun ? Run : LaterRun, answer == "SwitchedOff" ? null : new AnsweringRenewal(_world, StandingOf(answer)), log, switchedOn: answer != "SwitchedOff");

        result.State.Should().Be(PlanExecutionState.Executed);
        Members().Should().Equal(Split(expected));
        before.Except(_world.Rows.Keys).Should().BeEmpty("what exists is left as it is");
        _world.Rows.Values.Where(r => MemberOf(r) is DueMember or GraceMember && !EngineTaskRow.IsOpenWork(r)).Should().BeEmpty("the open side is open work");

        // Every alternative is answered: the side not created says NotChosen, with the reason.
        var record = result.Intents![1];
        var open = result.Intents.Skip(2).ToList();
        var side = code is ExecutorCodes.PeriodSettled ? null : code == ExecutorCodes.PeriodAbandoned ? "record" : "open";
        (record.State == nameof(IntentState.NotChosen)).Should().Be(side != "record");
        open.Should().OnlyContain(i => (i.State == nameof(IntentState.NotChosen)) == (side != "open"));
        result.Intents.Where(i => i.State == nameof(IntentState.NotChosen)).Should().OnlyContain(i => i.Code == code && i.EventId == null);

        // One counted event per period and delivery, with the reason; a warning unless IP confirmed.
        log.Entries.Should().ContainSingle().Which.Should().Be((RulesExecutionEvents.RenewalPeriodAlternative.Id, code, answer == "StandingAbandoned" ? LogLevel.Information : LogLevel.Warning));
    }

    [Fact(DisplayName = "405h must-fire: an open Task that is not verified, under the plan's own key, gives neither side of the period: it is shown to a person and left as it is (405ap)")]
    public async Task AnOpenTaskThatIsNotVerified_GivesNeitherSide()
    {
        var plan = WithGrace(Plan(await ContentAsync()));
        await SeedAsync(plan, DueMember);
        var task = _world.Rows.Values.Single(r => MemberOf(r) == DueMember);
        task[EngineEventColumns.BlockId] = "another-block";
        var before = task.Attributes.ToList();

        var result = await ExecuteAsync(plan, LaterRun, new AnsweringRenewal(_world, IpRenewalPeriodStanding.StandingAbandoned));

        result.State.Should().Be(PlanExecutionState.Executed);
        Members().Should().Equal(DueMember);
        result.Intents!.Skip(1).Should().HaveCount(3).And.OnlyContain(i =>
            i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodTaskUnproven && i.EventId == null && i.LookalikeEventId == task.Id);
        result.Reviews!.Select(r => (r.Code, r.RowIds!.Single())).Should().Equal((ExecutorCodes.PeriodTaskUnproven, task.Id));
        task.Attributes.Should().BeEquivalentTo(before);
    }

    [Theory(DisplayName = "405ap must-fire: an open row under the key of the plan's due Task that names another right, or none, and is not verified is never taken for the period's Task: neither side, and it is shown")]
    [InlineData("another right")]
    [InlineData("no right")]
    public async Task AnUnverifiedRowFoundByItsKeyAlone_GivesNeitherSide(string names)
    {
        var plan = WithGrace(Plan(await ContentAsync()));
        await SeedAsync(plan, DueMember);
        var task = _world.Row(DueMember);
        task[EngineEventColumns.EngineRight] = names == "no right" ? null : new EntityReference(EngineEventColumns.EngineRightTable, Guid.NewGuid());
        EngineRowSeal.Verify(task, App).Verified.Should().BeNull("the test's premise");

        var result = await ExecuteAsync(plan, LaterRun, Confirming());

        Members().Should().Equal(DueMember);
        result.Intents!.Skip(1).Should().HaveCount(3).And.OnlyContain(i =>
            i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodTaskUnproven && i.LookalikeEventId == task.Id);
        result.Reviews!.Select(r => (r.Code, r.RowIds!.Single())).Should().Equal((ExecutorCodes.PeriodTaskUnproven, task.Id));
    }

    [Fact(DisplayName = "405ap: a do-not-pay record under the plan's own key that is open and not verified gives neither side, and is shown")]
    public async Task AnOpenRecordThatIsNotVerified_GivesNeitherSide()
    {
        var plan = Plan(await ContentAsync());
        await SeedAsync(plan, RecordMember);
        var record = _world.Record();
        _world.PersonReopens(record);
        record[EngineEventColumns.BlockId] = "another-block";

        var result = await ExecuteAsync(plan, LaterRun, Confirming());

        Members().Should().Equal(RecordMember);
        result.Intents!.Skip(1).Should().HaveCount(2).And.OnlyContain(i =>
            i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodTaskUnproven && i.LookalikeEventId == record.Id);
        result.Reviews!.Select(r => (r.Code, r.RowIds!.Single())).Should().Equal((ExecutorCodes.PeriodTaskUnproven, record.Id));
    }

    [Theory(DisplayName = "405ag must-fire: the open side's Tasks were made by the same Action for another right, and the Action is about the run's right now: IP confirms, the do-not-pay record is made for the run's right, and the other right's Tasks are as they were")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOpenSideOfAnotherRight_DoesNotKeepTheOpenSide(bool withGrace)
    {
        var plan = Plan(await ContentAsync());
        plan = withGrace ? WithGrace(plan) : plan;
        var tasks = await OpenSideOfAnotherRightAsync(plan);
        Members().Should().BeEquivalentTo(withGrace ? new[] { DueMember, GraceMember } : [DueMember], "the test's premise");
        var before = tasks.Select(t => t.Attributes.ToList()).ToList();
        var (asked, log) = (Confirming(), new ChoiceLog());

        var result = await ExecuteAsync(plan, LaterRun, asked, log);

        result.State.Should().Be(PlanExecutionState.Executed);
        asked.Calls.Should().Be(1);
        log.Entries.Where(e => e.Event == RulesExecutionEvents.RenewalPeriodAlternative.Id).Should().ContainSingle().Which.Code.Should().Be(ExecutorCodes.PeriodAbandoned);
        result.Intents![1].Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.Applied) && i.Code == null && i.EventId == _world.Record().Id);
        result.Intents.Skip(2).Should().HaveCount(tasks.Count).And.OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodAbandoned && i.EventId == null);
        result.Reviews.Should().BeNull("the open side is not chosen, so the key of the other right's Task is not asked for");
        var record = _world.Record();
        record.GetAttributeValue<EntityReference>(EngineEventColumns.EngineRight).Id.Should().Be(Right);
        EngineTaskRow.IsDoNotPayRecord(record.Verified(App), Action).Should().BeTrue();
        Members().Should().BeEquivalentTo(tasks.Select(MemberOf).Append(RecordMember));
        tasks.Select(t => t.Attributes.ToList()).Should().BeEquivalentTo(before);
    }

    [Fact(DisplayName = "405ag must-not-fire: one Task of the open side is the run's right's own and one is another right's: the open side stays, the other right's Task is shown, and no record is made")]
    public async Task AnOpenSideWithATaskOfTheRunsRight_Stays()
    {
        var plan = WithGrace(Plan(await ContentAsync()));
        var others = await OpenSideOfAnotherRightAsync(plan, DueMember);
        var log = new ChoiceLog();

        var result = await ExecuteAsync(plan, LaterRun, Confirming(), log);

        log.Entries.Where(e => e.Event == RulesExecutionEvents.RenewalPeriodAlternative.Id).Should().ContainSingle().Which.Code.Should().Be(ExecutorCodes.PeriodOpenSideKept);
        result.Intents!.Skip(1).Select(i => (i.State, i.Code, i.EventId)).Should().Equal(
            (nameof(IntentState.NotChosen), ExecutorCodes.PeriodOpenSideKept, null),
            (nameof(IntentState.NotChosen), ExecutorCodes.ClaimOfAnotherRight, others.Single().Id),
            (nameof(IntentState.AlreadyApplied), null, _world.Row(GraceMember).Id));
        result.Reviews!.Select(r => (r.Code, r.MemberKey, r.RowIds!.Single())).Should().Equal((ExecutorCodes.ClaimOfAnotherRight, DueMember, others.Single().Id));
        Members().Should().BeEquivalentTo([DueMember, GraceMember]);
    }

    /// <summary>
    /// The open side's Tasks as a run of the same Action left them, with the period not raised; then all of them, or <paramref name="only"/> one, sealed to another right:
    /// the Action was about that right when they were made.
    /// </summary>
    private async Task<List<Entity>> OpenSideOfAnotherRightAsync(OutcomePlan plan, string? only = null)
    {
        await ExecuteAsync(plan, Run, switchedOn: false);
        var tasks = _world.Rows.Values.Where(t => only is null || MemberOf(t) == only).ToList();
        foreach (var task in tasks)
        {
            task[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, Guid.NewGuid());
            task.Sealed();
        }

        return tasks;
    }

    public static TheoryData<string, string, string, string, bool> Table()
    {
        const string both = DueMember + "," + GraceMember, all = RecordMember + "," + both;
        var data = new TheoryData<string, string, string, string, bool>();
        foreach (var sameRun in new[] { true, false })
        {
            // Nothing created yet.
            data.Add("", "StandingAbandoned", RecordMember, ExecutorCodes.PeriodAbandoned, sameRun);
            data.Add("", "Open", both, ExecutorCodes.PeriodNotConfirmed, sameRun);
            data.Add("", "SwitchedOff", both, ExecutorCodes.PeriodHeldBySwitch, sameRun);
            data.Add("", "Settled", "", ExecutorCodes.PeriodSettled, sameRun);

            // Any open-side Task exists: finish the open side, never the record. Settled creates no more.
            data.Add(DueMember, "StandingAbandoned", both, ExecutorCodes.PeriodOpenSideKept, sameRun);
            data.Add(DueMember, "Open", both, ExecutorCodes.PeriodNotConfirmed, sameRun);
            data.Add(DueMember, "SwitchedOff", both, ExecutorCodes.PeriodHeldBySwitch, sameRun);
            data.Add(DueMember, "Settled", DueMember, ExecutorCodes.PeriodSettled, sameRun);
            data.Add(both, "StandingAbandoned", both, ExecutorCodes.PeriodOpenSideKept, sameRun);
            data.Add(both, "Open", both, ExecutorCodes.PeriodNotConfirmed, sameRun);
            data.Add(both, "SwitchedOff", both, ExecutorCodes.PeriodHeldBySwitch, sameRun);
            data.Add(both, "Settled", both, ExecutorCodes.PeriodSettled, sameRun);

            // Only the record exists: confirmed or settled adds nothing; otherwise the open Tasks are created and the record stays as history.
            data.Add(RecordMember, "StandingAbandoned", RecordMember, ExecutorCodes.PeriodAbandoned, sameRun);
            data.Add(RecordMember, "Open", all, ExecutorCodes.PeriodNotConfirmed, sameRun);
            data.Add(RecordMember, "SwitchedOff", all, ExecutorCodes.PeriodHeldBySwitch, sameRun);
            data.Add(RecordMember, "Settled", RecordMember, ExecutorCodes.PeriodSettled, sameRun);

            // The record and the open Tasks exist (the row above, then a later delivery): every answer leaves all of them, and creates nothing.
            data.Add(all, "StandingAbandoned", all, ExecutorCodes.PeriodOpenSideKept, sameRun);
            data.Add(all, "Open", all, ExecutorCodes.PeriodNotConfirmed, sameRun);
            data.Add(all, "SwitchedOff", all, ExecutorCodes.PeriodHeldBySwitch, sameRun);
            data.Add(all, "Settled", all, ExecutorCodes.PeriodSettled, sameRun);
        }

        return data;
    }

    [Fact(DisplayName = "405c must-fire (A): the client's instruction changes before a retry of the stored plan: W5 decides nothing, and the open Task is created, not the record")]
    public async Task AnInstructionChangedBeforeARetry_CreatesTheOpenTask()
    {
        var plan = Plan(await ContentAsync());
        _world.Standing.FaultBeforeCreate = true;
        (await ExecuteAsync(plan, Run)).State.Should().Be(PlanExecutionState.Failed, "the first delivery did not finish");
        Members().Should().BeEmpty();

        _world.Standing.FaultBeforeCreate = false;
        _world.SetInstruction(Ask);
        var result = await ExecuteAsync(PlanJson.Parse(System.Text.Encoding.UTF8.GetString(PlanJson.Canonical(plan))), Run);

        result.State.Should().Be(PlanExecutionState.Executed);
        _world.Standing.Creates.Should().Be(0, "the test's premise: IP recorded no abandonment");
        Members().Should().Equal(DueMember);
        EngineTaskRow.IsOpenWork(_world.Row(DueMember)).Should().BeTrue();
    }

    [Fact(DisplayName = "405c must-fire (B): W5 refuses the standing decision for good: the open Task is created, not the record")]
    public async Task AStandingRefusal_CreatesTheOpenTask()
    {
        _world.RecordWriterIs = Person; // W5 reads its record back, finds another writer's, and refuses.

        var result = await ExecuteAsync(Plan(await ContentAsync()), Run);

        result.State.Should().Be(PlanExecutionState.Executed);
        _world.RenewalOutcome().Should().BeNull("the test's premise: the period does not stand abandoned");
        Members().Should().Equal(DueMember);
        result.Intents![1].Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodNotConfirmed);
    }

    [Theory(DisplayName = "405c must-fire (C): the switch is off: IP's writer is never called, the period is held and the open Task is created; also over a claim another run holds")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheSwitchOff_CreatesTheOpenTask_AndNeverCallsIp(bool raisedBefore)
    {
        var plan = Plan(await ContentAsync());
        if (raisedBefore)
            await ExecuteAsync(plan, Run, new AnsweringRenewal(_world, IpRenewalPeriodStanding.Settled));
        var (transactions, records, reads) = (_world.Transactions.Count, _world.Records.Count, _world.RightReads);
        var outcome = raisedBefore ? _world.RenewalOutcome() : null;

        var result = await ExecuteAsync(plan, LaterRun, switchedOn: false);

        result.Intents![0].State.Should().Be(nameof(IntentState.HeldNoHandler));
        Members().Should().Equal(DueMember);
        _world.RightReads.Should().Be(reads, "IP's writers are never asked");
        _world.Transactions.Should().HaveCount(transactions, "no W3 or W5 write");
        _world.Records.Should().HaveCount(records);
        _world.Renewals.Should().Be(raisedBefore ? 1 : 0);
        if (raisedBefore)
            _world.RenewalOutcome().Should().Be(outcome);
    }

    [Theory(DisplayName = "405c (uac-r2): switch off, then on: the held period is raised and W5 confirms it; the open Task stays and no record is added")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheSwitchOffThenOn_KeepsTheOpenTask(bool sameRun)
    {
        var plan = Plan(await ContentAsync());
        await ExecuteAsync(plan, Run, switchedOn: false);
        Members().Should().Equal(DueMember);

        var result = await ExecuteAsync(plan, sameRun ? Run : LaterRun, Confirming());

        result.Intents![0].State.Should().Be(nameof(IntentState.Applied), "the held intent is released");
        _world.Standing.Creates.Should().Be(1, "W5 records the abandonment");
        result.Intents[1].Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodOpenSideKept);
        Members().Should().Equal(DueMember);
        EngineTaskRow.IsOpenWork(_world.Row(DueMember)).Should().BeTrue();
    }

    [Fact(DisplayName = "405c must-fire: a crash between the due and the grace Task, then a redelivery IP confirms: the grace Task is created, never the record")]
    public async Task ACrashBetweenDueAndGrace_FinishesTheOpenSide()
    {
        var plan = WithGrace(Plan(await ContentAsync()));
        _world.SetInstruction(Ask);
        _world.FaultCreateOf = GraceMember;
        (await ExecuteAsync(plan, Run)).State.Should().Be(PlanExecutionState.Failed);
        Members().Should().Equal(DueMember);

        _world.FaultCreateOf = null;
        _world.SetInstruction(DoNotRenew);
        var result = await ExecuteAsync(plan, Run, Confirming());

        result.State.Should().Be(PlanExecutionState.Executed);
        Members().Should().Equal(DueMember, GraceMember);
    }

    [Fact(DisplayName = "405c must-fire: W5 unavailable creates neither side and the run is retried; the retry then creates the side IP's answer gives, the record")]
    public async Task W5Unavailable_CreatesNeitherSide()
    {
        var plan = Plan(await ContentAsync());
        _world.Standing.FaultBeforeCreate = true;

        var result = await ExecuteAsync(plan, Run);

        result.State.Should().Be(PlanExecutionState.Failed, "the delivery is retried");
        result.Intents!.Skip(1).Should().OnlyContain(i => i.State == nameof(IntentState.NotReached));
        Members().Should().BeEmpty();

        _world.Standing.FaultBeforeCreate = false;
        (await ExecuteAsync(plan, Run)).State.Should().Be(PlanExecutionState.Executed);
        Members().Should().Equal(RecordMember);
    }

    [Fact(DisplayName = "405c must-fire: another run raised the period and IP is unavailable when asked again: neither side is created and the run is retried")]
    public async Task IpUnavailable_OverAnotherRunsClaim_CreatesNeitherSide()
    {
        var plan = Plan(await ContentAsync());
        await ExecuteAsync(plan, Run, new AnsweringRenewal(_world, IpRenewalPeriodStanding.Settled));

        var result = await ExecuteAsync(plan, LaterRun, new AnsweringRenewal(_world, IpRenewalPeriodStanding.StandingAbandoned) { Unavailable = true });

        result.State.Should().Be(PlanExecutionState.Failed);
        Members().Should().BeEmpty();
        _world.Rows.Values.Should().ContainSingle("the other run's claim is not released");
    }

    [Fact(DisplayName = "405c must-fire: W3 answers AlreadyWritten and the abandonment was reversed since: the open Task is created and the record stays as history")]
    public async Task AReversedAbandonment_CreatesTheOpenTask()
    {
        var plan = Plan(await ContentAsync());
        await ExecuteAsync(plan, Run, Confirming());
        Members().Should().Equal(RecordMember);
        var transactions = _world.Transactions.Count;

        // The client's instruction is Ask now: W3 writes nothing over its row, and W5 no longer confirms the abandonment.
        _world.SetInstruction(Ask);
        var result = await ExecuteAsync(plan, Run);

        _world.Transactions.Should().HaveCount(transactions, "AlreadyWritten");
        result.State.Should().Be(PlanExecutionState.Executed);
        Members().Should().Equal(RecordMember, DueMember);
        Choice(_world.Record(), EventStateColumns.StatusCode).Should().Be(EventStatusCode.Closed);
    }

    [Fact(DisplayName = "405c must-fire: the open Tasks cannot be read when IP confirms: neither side is created and the run is retried")]
    public async Task AnUnreadableOpenSide_CreatesNeitherSide()
    {
        var plan = WithGrace(Plan(await ContentAsync()));
        _world.FaultFindOf = plan.Intents.Single(i => i.MemberKey == GraceMember).IntentId;

        var result = await ExecuteAsync(plan, Run, Confirming());

        result.State.Should().Be(PlanExecutionState.Failed);
        result.Code.Should().Be(ExecutorCodes.ClaimFault);
        Members().Should().BeEmpty();
    }

    [Fact(DisplayName = "405c must-fire (405a rules): a row a person created under the open Task's key is not an open Task: a confirmed period still gets its record")]
    public async Task APersonsRow_IsNotTheOpenSide()
    {
        var plan = Plan(await ContentAsync());
        _world.PersonCreates(plan.Intents.Single(i => i.MemberKey == DueMember).IntentId);

        await ExecuteAsync(plan, Run, Confirming());

        Members().Should().Contain(RecordMember);
    }

    [Theory(DisplayName = "405c: another run's RaiseRenewal claim a person changed is never resumed: IP is not asked, so the period is not confirmed and the open Task is created")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APersonChangedRenewalClaim_IsNotAskedAgain(bool changed)
    {
        var plan = Plan(await ContentAsync());
        await ExecuteAsync(plan, Run, new AnsweringRenewal(_world, IpRenewalPeriodStanding.Settled));
        if (changed)
            _world.Rows.Values.Single()["modifiedby"] = new EntityReference("systemuser", Person);
        var asked = Confirming();

        var result = await ExecuteAsync(plan, LaterRun, asked);

        asked.Calls.Should().Be(changed ? 0 : 1);
        result.Intents![0].State.Should().Be(nameof(IntentState.AlreadyApplied));
        Members().Should().Equal(changed ? DueMember : RecordMember);
    }

    [Theory(DisplayName = "405c must-fire (uac-r2 2026-12-22): IP is asked again under another run's claim only when the claim is about this run's right; a claim about another right, or about none, is no confirmation, and one about another right is not this run's (task 405ag)")]
    [InlineData("same")]
    [InlineData("other")]
    [InlineData("none")]
    public async Task AClaimAboutAnotherRight_IsNotAskedAgain(string claimed)
    {
        var plan = Plan(await ContentAsync());
        await ExecuteAsync(plan, Run, new AnsweringRenewal(_world, IpRenewalPeriodStanding.Settled));
        _world.Rows.Values.Single()[EngineEventColumns.EngineRight] = claimed switch
        {
            "same" => new EntityReference(EngineEventColumns.EngineRightTable, Right),
            "other" => new EntityReference(EngineEventColumns.EngineRightTable, Guid.NewGuid()),
            _ => null,
        };
        _world.Rows.Values.Single().Sealed();
        var asked = Confirming();

        var result = await ExecuteAsync(plan, LaterRun, asked);

        asked.Calls.Should().Be(claimed == "same" ? 1 : 0);
        (result.Intents![0].State, result.Intents[0].Code).Should().Be(claimed == "other"
            ? (nameof(IntentState.NotChosen), ExecutorCodes.ClaimOfAnotherRight)
            : (nameof(IntentState.AlreadyApplied), null));
        Members().Should().Equal(claimed == "same" ? RecordMember : DueMember);
    }

    [Theory(DisplayName = "405n must-fire: IP is asked again under another run's claim only while the plan's inputs are unchanged; with changed facts it is not asked, the row keeps its dates, and neither side is created")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASecondAsk_NeedsUnchangedFacts(bool changed)
    {
        var plan = Plan(await ContentAsync());
        _world.SetInstruction(Ask); // W5 decides nothing, so the row stays open and takes new dates
        await ExecuteAsync(plan, Run, new AnsweringRenewal(_world, IpRenewalPeriodStanding.Settled));
        var due = _world.Renewal[IpRenewalPeriodWriter.DueDateColumn];
        var later = Moved(plan);
        var asked = Confirming();
        var inputs = new RenewalInputsDouble(_world.Entities.Object);
        if (changed)
            inputs.With = n => n with { ReleaseContentHash = "sha256:" + new string('7', 64) };

        var result = await RenewalGuards.Executor(new OutcomeHandlerRegistry([asked, new CreateTaskHandler()]), _world, entities: _world.Entities.Object, inputs: inputs,
                tasks: _world.Entities.Object)
            .ExecuteAsync(new PlanExecutionRequest(LaterRun, Action, Right, Family, later.Release!, "settings-1", "corr-405n", later, OfficeZones: RenewalGuards.Zones,
                RenewalInputs: RenewalInputsDouble.InputsOf(later, Right), Caller: Sprk.Bff.Api.Services.Rules.Facts.FactCaller.ForBackgroundRun()), CancellationToken.None);

        asked.Calls.Should().Be(changed ? 0 : 1);
        _world.Renewal[IpRenewalPeriodWriter.DueDateColumn].Equals(due).Should().Be(changed, "the later plan's dates reach the row only when IP is asked");
        if (changed)
        {
            result.Intents!.Should().OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.RenewalSuperseded);
            Members().Should().BeEmpty();
        }

        // The same period and keys with a later due date, so that a write would show.
        static OutcomePlan Moved(OutcomePlan plan) => plan with
        {
            Intents = [.. plan.Intents.Select(i => i is RaiseRenewalIntent raise ? raise with { DueDate = raise.DueDate.PlusDays(1) } : i)],
        };
    }

    [Fact(DisplayName = "405c must-not-fire: another run's RaiseRenewal claim that still awaits a person is no raised period: IP is not asked under it, and the open Task is created")]
    public async Task AHeldRenewalClaimOfAnotherRun_IsNotAskedAgain()
    {
        var plan = Plan(await ContentAsync());
        await ExecuteAsync(RaiseGated(plan with { Intents = [plan.Intents[0]] }, ContentGate.Confirm), Run);
        Choice(_world.Rows.Values.Single(), EngineEventColumns.ConfirmationState).Should().Be((int)EngineConfirmationState.Pending, "the test's premise");
        var asked = Confirming();

        var result = await ExecuteAsync(plan, LaterRun, asked);

        asked.Calls.Should().Be(0);
        _world.Renewals.Should().Be(0, "W3 is not called");
        result.Intents![0].State.Should().Be(nameof(IntentState.AlreadyApplied));
        Members().Should().Equal(DueMember);
    }

    [Theory(DisplayName = "405c must-not-fire: a RaiseRenewal whose own gate holds it for a person does not ask IP, also over a claim another run applied; the open Task is created")]
    [InlineData(ContentGate.Draft)]
    [InlineData(ContentGate.Confirm)]
    [InlineData(ContentGate.Manual)]
    public async Task ARenewalHeldByItsOwnGate_IsNotAskedAgain(ContentGate gate)
    {
        var plan = Plan(await ContentAsync());
        await ExecuteAsync(plan, Run, new AnsweringRenewal(_world, IpRenewalPeriodStanding.Settled));
        Choice(_world.Rows.Values.Single(), EngineEventColumns.ConfirmationState).Should().Be((int)EngineConfirmationState.AutoCreated, "the test's premise");
        var reads = _world.RightReads;
        var asked = Confirming();

        var result = await ExecuteAsync(RaiseGated(plan, gate), LaterRun, asked);

        asked.Calls.Should().Be(0);
        _world.RightReads.Should().Be(reads, "W3 is not called");
        result.Intents![0].State.Should().Be(nameof(IntentState.AlreadyApplied));
        Members().Should().Equal(DueMember);
    }

    [Fact(DisplayName = "405c must-fire: a period another run raised, refused by IP when asked again, takes both sides along")]
    public async Task ARefusalOverAnotherRunsClaim_CreatesNeitherSide()
    {
        var plan = Plan(await ContentAsync());
        await ExecuteAsync(plan, Run, new AnsweringRenewal(_world, IpRenewalPeriodStanding.Settled));

        var result = await ExecuteAsync(plan, LaterRun, new RefusingRenewal(IpRenewalPeriodRules.AfterAbandonCode));

        result.Intents!.Should().OnlyContain(i => i.State == nameof(IntentState.Refused) && i.Code == IpRenewalPeriodRules.AfterAbandonCode);
        Members().Should().BeEmpty();
    }

    [Fact(DisplayName = "405c must-not-fire: a period of an ordinary plan raised by another run is not asked about again")]
    public async Task AnOrdinaryPlan_IsNotAskedAgain()
    {
        _world.SetInstruction(Ask); // the period stays open: an abandoned one gives an ordinary plan no Task (task 405n)
        var plan = Ordinary(Plan(await ContentAsync()));
        await ExecuteAsync(plan, Run);
        var asked = Confirming();

        await ExecuteAsync(plan, LaterRun, asked);

        asked.Calls.Should().Be(0);
        Members().Should().Equal(DueMember);
    }

    [Fact(DisplayName = "405c must-not-fire: a period IP refuses (an earlier period abandoned) takes both its alternatives along; no Task is written")]
    public async Task ARefusedPeriod_CreatesNoRecord()
    {
        var plan = Plan(await ContentAsync());

        var result = await ExecuteAsync(plan, Run, new RefusingRenewal(IpRenewalPeriodRules.AfterAbandonCode));

        result.Intents!.Select(i => i.State).Should().OnlyContain(s => s == nameof(IntentState.Refused));
        result.Intents![1].Code.Should().Be(IpRenewalPeriodRules.AfterAbandonCode, "the refusal of its period (task 405a)");
        Members().Should().BeEmpty();
    }

    // ── Helpers ──

    /// <summary>The same period without its two alternatives: what the planner gives when no do-not-renew instruction stands.</summary>
    private static OutcomePlan Ordinary(OutcomePlan plan) => plan with
    {
        Intents = plan.Intents.Where(i => i.MemberKey != RecordMember)
            .Select(i => i is CreateTaskIntent task ? task with { Alternative = null } : i).ToList(),
    };

    private static string? MemberOf(Entity row) => row.GetAttributeValue<string>(EngineEventColumns.MemberKey);

    /// <summary>The Tasks that exist, in the plan's order (the renewal's own claim row is no Task).</summary>
    private IEnumerable<string> Members() =>
        new[] { RecordMember, DueMember, GraceMember }.SelectMany(m => _world.Rows.Values.Where(r => MemberOf(r) == m).Select(_ => m));

    private static string[] Split(string members) => members.Split(',', StringSplitOptions.RemoveEmptyEntries);

    private static IpRenewalPeriodStanding StandingOf(string name) => Enum.Parse<IpRenewalPeriodStanding>(name);

    /// <summary>The real handler over the real W3 and W5, with its calls counted. The client's instruction is do not renew, so W5 confirms the period.</summary>
    private AnsweringRenewal Confirming() => new(_world, standing: null);

    /// <summary>The real handler; the switch (<c>Rules:IpRenewals:Enabled</c>) is on unless the test says otherwise.</summary>
    private static RaiseRenewalHandler Handler(World world, bool switchedOn = true, ILogger<RaiseRenewalHandler>? log = null) =>
        new(world.Entities.Object, world.Writer(), Actions(world), MistakeRecords.None(), Microsoft.Extensions.Options.Options.Create(new IpRenewalsOptions { Enabled = switchedOn }),
            log ?? NullLogger<RaiseRenewalHandler>.Instance);

    /// <summary>The completion Actions of a period paid by another channel; no plan here has one, so every collaborator is unused.</summary>
    private static CompletionActionEnqueuer Actions(World world) =>
        new(world.Entities.Object, world, RenewalReleaseTestData.Jobs([], () => false), new ReleaseRulesReader(null!, null!, NullLogger<ReleaseRulesReader>.Instance),
            Tests.Services.Rules.Evaluation.TrustedRightTestSupport.Over(world.Entities.Object),
            new Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder(world.Entities.Object, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder>.Instance), NullLogger<CompletionActionEnqueuer>.Instance);

    /// <summary>Brings the period to the state <paramref name="exists"/> names, by running the plan as run <see cref="Run"/>.</summary>
    private async Task SeedAsync(OutcomePlan plan, string exists)
    {
        if (exists.Length == 0)
            return;
        if (Split(exists)[0] == RecordMember)
            await ExecuteAsync(plan, Run, Confirming());
        if (exists == RecordMember)
            return;
        _world.FaultCreateOf = exists == DueMember ? GraceMember : null;
        await ExecuteAsync(plan, Run, new AnsweringRenewal(_world, IpRenewalPeriodStanding.Open));
        _world.FaultCreateOf = null;
    }

    /// <summary>The plan of a rule that also declares a grace Task type: the due Task's twin under <c>period:1/grace</c>, on its side.</summary>
    private static OutcomePlan WithGrace(OutcomePlan plan)
    {
        var due = plan.Intents.OfType<CreateTaskIntent>().Single(i => i.MemberKey == DueMember);
        return plan with
        {
            Intents = [.. plan.Intents, due with { MemberKey = GraceMember, IntentId = IntentId.Compute(Action.ToString("D"), due.Rule, IntentKind.CreateTask, GraceMember) }],
        };
    }

    /// <summary>The plan with its RaiseRenewal intent alone at <paramref name="gate"/>.</summary>
    private static OutcomePlan RaiseGated(OutcomePlan plan, ContentGate gate) =>
        plan with { Intents = plan.Intents.Select(i => i is RaiseRenewalIntent raise ? raise with { Gate = gate } : i).ToList() };

    private static int? Choice(Entity row, string column) => row.GetAttributeValue<OptionSetValue>(column)?.Value;

    private static async Task<ReleaseBundleContent> ContentAsync()
    {
        var rig = new RulesStoreRig();
        (await rig.ImportAsync()).Outcome.Should().Be(ReleaseImportOutcome.Applied);
        var load = await rig.Store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, CancellationToken.None);
        return load.Index!.Content;
    }

    /// <summary>The grant Action's plan for a large-entity US patent the client does not renew (the golden case <c>do-not-renew</c>'s facts), with <paramref name="instead"/>'s facts in
    /// place of its own.</summary>
    private static OutcomePlan Plan(
        ReleaseBundleContent content, IReadOnlyList<OpenBlock>? openBlocks = null, int? lastRecordedPeriod = null, params (string Name, FactValue Value)[] instead)
    {
        var facts = new List<KeyValuePair<string, FactValue>>
        {
            new("asset.ipType", FactValue.OfText("PATENT")),
            new("asset.office.st3Code", FactValue.OfText("US")),
            new("asset.filingType.code", FactValue.OfText("US-PAT-UTIL")),
            new("asset.status.stageCode", FactValue.OfText("GRANTED")),
            new("asset.entitySize", FactValue.OfText("LARGE")),
            new("asset.dates.grant", FactValue.OfDate(Grant)),
            new("asset.renewalScope.code", FactValue.OfText("ENGINE_MANAGED")),
            new("asset.renewalInstruction.code", FactValue.OfText("DO_NOT_RENEW")),
            new("asset.renewalInstruction.fromPeriod", FactValue.Null),
            new("asset.renewalInstruction.source", FactValue.OfText("RIGHT")),
        };
        facts.AddRange(lastRecordedPeriod is { } recorded
            ?
            [
                new("asset.renewal.lastRecordedPeriod", FactValue.OfInteger(recorded)),
                new("asset.renewal.lastPaidPeriod", FactValue.Null),
                new("asset.renewal.openPeriodNumber", FactValue.Null),
            ]
            : [new("asset.renewal", FactValue.Null)]);

        return Evaluator.Evaluate(new EvaluationContext
        {
            Action = new EvaluationAction { ActionId = Action.ToString("D"), TypeCode = "US.PAT.GRANTED", BaseDate = Grant },
            Facts = FactSnapshot.Create(facts.Where(f => instead.All(i => i.Name != f.Key)).Concat(instead.Select(i => KeyValuePair.Create(i.Name, i.Value)))),
            Rules = content.Rules.Where(r => r.Document.RuleKey == RuleKey).ToList(),
            Calendars = content.Calendars,
            Parameters = content.Parameters,
            Catalog = content.Catalog,
            Settings = new EvaluationSettings { EngineVersion = "test", Release = content.ReleaseId },
            AsOf = new LocalDate(2023, 6, 20),
            CalendarKnownAt = Instant.FromUtc(2026, 12, 9, 0, 0),
            OpenBlocks = openBlocks ?? [],
        });
    }

    private async Task<IReadOnlyList<OpenBlock>> OpenBlocksAsync()
    {
        var read = await new EngineOpenBlockReader(_world.Entities.Object, NullLogger<EngineOpenBlockReader>.Instance)
            .ReadAsync([Right], Action, createdBefore: null, CancellationToken.None);
        read.Outcome.Should().Be(EngineOpenBlocksOutcome.Ok);
        return read.Blocks;
    }

    /// <param name="plan">The plan.</param>
    /// <param name="run">The run.</param>
    /// <param name="renewal">The RaiseRenewal handler; by default the real one, over the real W3.</param>
    /// <param name="log">The executor's log.</param>
    /// <param name="switchedOn">False: the switch is off, so the registry does not give the real handler (<c>HeldNoHandler</c>).</param>
    /// <param name="finalDelivery">The job's last delivery.</param>
    /// <param name="plannedNow">True: the plan was made from the renewal rows as they are now (task 405n), not before any row.</param>
    /// <param name="check">The run is a check pass for this period.</param>
    /// <param name="lease">The lease of the right that another run at the same time asks for too; by default the run has its own.</param>
    private Task<PlanExecutionResult> ExecuteAsync(
        OutcomePlan plan, Guid run, IOutcomeHandler? renewal = null, ILogger<PlanExecutor>? log = null, bool switchedOn = true, bool finalDelivery = false,
        bool plannedNow = false, RenewalCheckPeriod? check = null, IScheduledJobLease? lease = null) =>
        RenewalGuards.Executor(
                new OutcomeHandlerRegistry([renewal ?? Handler(_world, switchedOn), new CreateTaskHandler()]),
                _world, GateSettings.None, log, _world.Entities.Object, new RenewalInputsDouble(_world.Entities.Object, switchedOn), lease, tasks: _world.Entities.Object)
            .ExecuteAsync(new PlanExecutionRequest(run, Action, Right, Family, plan.Release!, "settings-1", "corr-405c", plan, FinalDelivery: finalDelivery, OfficeZones: RenewalGuards.Zones,
                RenewalInputs: RenewalInputsDouble.InputsOf(plan, Right, n => plannedNow ? n with { Rows = _world.TrustedRenewals() } : n), Caller: Sprk.Bff.Api.Services.Rules.Facts.FactCaller.ForBackgroundRun())
            { CheckPeriod = check }, CancellationToken.None);

    /// <summary>
    /// The real RaiseRenewal handler over the real W3 and W5, counted. A <paramref name="standing"/> replaces the one in its answer; null leaves
    /// IP's own.
    /// </summary>
    private sealed class AnsweringRenewal(World world, IpRenewalPeriodStanding? standing, List<IpRenewalWriteOutcome> outcomes) : IRenewalOutcomeHandler
    {
        public AnsweringRenewal(World world, IpRenewalPeriodStanding? standing)
            : this(world, standing, [])
        {
        }
        private readonly RaiseRenewalHandler _real = Handler(world, log: new WriteOutcomes(outcomes));

        public int Calls { get; private set; }

        /// <summary>What W3 answered, by call, as the real handler logs it.</summary>
        public IReadOnlyList<IpRenewalWriteOutcome> Outcomes => outcomes;

        /// <summary>The last answer given; null when none was.</summary>
        public OutcomeApplyResult? Last { get; private set; }

        /// <summary>IP cannot answer, as the real handler reports it: the apply throws.</summary>
        public bool Unavailable { get; init; }

        /// <summary>What happens to the period between IP's writes and the executor's next step.</summary>
        public Action? AfterRaise { get; init; }

        public IntentKind Kind => _real.Kind;

        public bool CanDraft => _real.CanDraft;

        public IReadOnlyDictionary<string, object?> ClaimColumns(OutcomeContext context) => _real.ClaimColumns(context);

        public Task<OutcomeApplyResult> ApplyAsync(OutcomeContext context, OutcomeApplyMode mode, CancellationToken ct) => _real.ApplyAsync(context, mode, ct);

        public async Task<OutcomeApplyResult> RaiseAsync(OutcomeContext context, RenewalWriteProof proof, CancellationToken ct)
        {
            Calls++;
            if (Unavailable)
                throw new TimeoutException("ip");
            var result = await _real.RaiseAsync(context, proof, ct);
            AfterRaise?.Invoke();
            (result.Applied || result.FailsRun).Should().BeTrue("the stand-in replaces the standing of an answer, never a refusal");
            return Last = result.Applied && standing is { } replaced
                ? result with { PeriodStanding = replaced, DecidedOn = replaced == IpRenewalPeriodStanding.StandingAbandoned ? result.DecidedOn ?? BeforeTheLapse.UtcDateTime : null }
                : result;
        }

        public Task CompensateAsync(OutcomeContext context, CancellationToken ct) => _real.CompensateAsync(context, ct);
    }

    /// <summary>Collects W3's outcome from the handler's log.</summary>
    private sealed class WriteOutcomes(List<IpRenewalWriteOutcome> outcomes) : ILogger<RaiseRenewalHandler>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (state is IReadOnlyList<KeyValuePair<string, object?>> values && values.FirstOrDefault(v => v.Key == "Outcome").Value is IpRenewalWriteOutcome outcome)
                outcomes.Add(outcome);
        }
    }

    /// <summary>The executor's alternative events: the event id, the code and the level.</summary>
    private sealed class ChoiceLog : ILogger<PlanExecutor>
    {
        public List<(int Event, string? Code, LogLevel Level)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (eventId.Id == RulesExecutionEvents.RenewalPeriodAlternative.Id && state is IReadOnlyList<KeyValuePair<string, object?>> values)
                Entries.Add((eventId.Id, values.Single(v => v.Key == "Code").Value as string, logLevel));
        }
    }

    /// <summary>A RaiseRenewal stand-in that refuses the period with a W3 code, as the real handler reports one.</summary>
    private sealed class RefusingRenewal(string code) : IOutcomeHandler
    {
        public IntentKind Kind => IntentKind.RaiseRenewal;

        public bool CanDraft => false;

        public IReadOnlyDictionary<string, object?> ClaimColumns(OutcomeContext context) =>
            new Dictionary<string, object?>(StringComparer.Ordinal) { [PlanExecutor.NameColumn] = "Renewal" };

        public Task<OutcomeApplyResult> ApplyAsync(OutcomeContext context, OutcomeApplyMode mode, CancellationToken ct) =>
            Task.FromResult(OutcomeApplyResult.Refused(code));

        public Task CompensateAsync(OutcomeContext context, CancellationToken ct) => Task.CompletedTask;
    }

    /// <summary>
    /// The application's Dataverse as state: the engine's <c>sprk_event</c> rows behind the intent-key alternate key (each row built from the
    /// real create body), and the right with its renewal rows as W3 and W5 read them. A transaction applies all of its requests.
    /// </summary>
    private sealed class World : IEngineEventCreator
    {
        private static readonly HashSet<string> Choices =
            [EngineEventColumns.Source, EngineEventColumns.ConfirmationState, EngineEventColumns.ConfidenceBand, EngineEventColumns.CompletionOutcome,
             EventStateColumns.StatusCode, EventStateColumns.StateCode];

        private readonly ProcessLocalScheduledJobLease _lease = new();
        private readonly Dictionary<Guid, Entity> _renewals = [];
        private readonly Entity _right;
        private Entity? _parent;
        private Entity? _family;
        private readonly Entity _lapsed = new(IpStatusRules.ClosedReasonTable, Guid.NewGuid()) { ["sprk_code"] = IpRenewalDecisionWriter.LapsedClosedReasonCode };

        public World()
        {
            _right = new Entity(IpRenewalPeriodWriter.RightTable, Right)
            {
                [IpRenewalPeriodWriter.RightStateColumn] = new OptionSetValue(0),
                [IpRenewalPeriodWriter.RightFamilyColumn] = new EntityReference("sprk_ipfamily", Family),
                [IpRenewalDecisionWriter.InstructionColumn] = new OptionSetValue(DoNotRenew),
            };
            Entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
            Entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression q, CancellationToken _) =>
                {
                    if (q.EntityName == IpRenewalPeriodWriter.RightTable)
                        RightReads++;
                    if (q.EntityName == IpRenewalPeriodWriter.Table)
                        BeforeRenewalRowsRead?.Invoke();
                    if (RecordReadsFault && q.EntityName == IpRenewalDecisionWriter.RecordTable)
                        throw new TimeoutException("dataverse");
                    var answer = Shared.Ip.QueriedColumns.Of(q, new EntityCollection(Table(q.EntityName).Where(r => Matches(r, q.Criteria)).Select(Copy).Select(Versioned).ToList()));
                    if (q.EntityName == EngineEventColumns.Table && AfterEngineRowsRead is { } happens)
                    {
                        AfterEngineRowsRead = null;
                        happens();
                    }

                    return answer;
                });
            Entities.Setup(e => e.RetrieveAsync(EngineEventColumns.Table, It.Is<Guid>(id => Rows.ContainsKey(id)), It.Is<string[]>(c => c.SequenceEqual(new[] { "versionnumber" })), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string table, Guid id, string[] _, CancellationToken _) => Versioned(new Entity(table, id) { RowVersion = Rows[id].RowVersion }));
            Entities.Setup(e => e.UpdateIfRowVersionMatchesAsync(EngineEventColumns.Table, It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
                {
                    var row = Rows[id];
                    if (row.RowVersion != version)
                        return Task.FromException(new System.Data.DBConcurrencyException("version mismatch"));
                    foreach (var (column, value) in fields)
                        row[column] = value is DBNull ? null : value;
                    row.RowVersion = (int.Parse(version, System.Globalization.CultureInfo.InvariantCulture) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    return Task.CompletedTask;
                });
            Entities.Setup(e => e.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
                .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) =>
                {
                    if (WritesFault)
                        throw new TimeoutException("dataverse");
                    foreach (var request in requests)
                        Apply(request);
                    Transactions.Add(requests);
                    if (RightLapsesAfterAWrite)
                    {
                        _right[IpStatusRules.LifecycleColumn] = new OptionSetValue((int)IpStatusRules.ClosedLifecycle);
                        _right[IpStatusRules.ClosedReasonColumn] = new EntityReference(IpStatusRules.ClosedReasonTable, _lapsed.Id);
                    }

                    return Task.CompletedTask;
                });
            Standing = new Integration.DataMutation.Ip.IpRenewalDecisionWriterTests.StandingRecords(Records, RecordWriter);
        }

        public Mock<IGenericEntityService> Entities { get; } = new(MockBehavior.Strict);

        /// <summary>The engine's rows by id (the claims, the Tasks among them).</summary>
        public Dictionary<Guid, Entity> Rows { get; } = [];

        public int Creates { get; private set; }

        /// <summary>IP's writes fault, so W3 answers Unavailable.</summary>
        public bool WritesFault { get; set; }

        /// <summary>Reads of the Decision Records fault, so W5 cannot find the record of an abandonment it already wrote.</summary>
        public bool RecordReadsFault { get; set; }

        /// <summary>The right is closed as lapsed right after a committed write: between W3's own read of it and W5's.</summary>
        public bool RightLapsesAfterAWrite { get; set; }

        /// <summary>How often IP's writers read the right: they do on every call, and the renewal guard never does (task 405n).</summary>
        public int RightReads { get; private set; }

        /// <summary>The one renewal row, as stored.</summary>
        public Entity Renewal => _renewals.Values.Single();

        /// <summary>The stored renewal row of <paramref name="period"/>.</summary>
        public Entity RenewalOf(int period) => _renewals.Values.Single(r => r.GetAttributeValue<int>("sprk_periodnumber") == period);

        /// <summary>The right's renewal rows as the engine reads them (task 405n).</summary>
        public IReadOnlyList<(int Period, IpRenewalDecisionRow Row)> TrustedRenewals() =>
            IpRenewalRowReader.ReadRightAsync(Entities.Object, Right, CancellationToken.None).GetAwaiter().GetResult();

        /// <summary>A renewal row of another period with an outcome that nothing of this build writes.</summary>
        public void AddRenewal(int period, int outcome)
        {
            var second = Copy(Renewal);
            second.Id = Spaarke.Dataverse.Ip.IpRenewalRowId.RowIdOf(Right, designItemId: null, period);
            second["sprk_periodnumber"] = period;
            second["sprk_outcome"] = new OptionSetValue(outcome);
            _renewals[second.Id] = second;
        }

        /// <summary>The number of IP renewal rows.</summary>
        public int Renewals => _renewals.Count;

        /// <summary>IP's scope for the right is off: W3 refuses every period for good.</summary>
        public void ScopeOff() => SetScope(IpFactCodes.RenewalScopeOff);

        public void SetScope(long choice) => _right[IpRenewalDecisionWriter.ScopeColumn] = new OptionSetValue((int)choice);

        /// <summary>Every committed W3 and W5 transaction.</summary>
        public List<IReadOnlyList<OrganizationRequest>> Transactions { get; } = [];

        /// <summary>W5's keyed Decision Records.</summary>
        public Dictionary<Guid, Entity> Records { get; } = [];

        public Integration.DataMutation.Ip.IpRenewalDecisionWriterTests.StandingRecords Standing { get; }

        public Entity Record() => Row(RecordMember);

        public Entity Row(string member) => Rows.Values.Single(r => MemberOf(r) == member);

        /// <summary>The member key whose create faults (a crash before that Task).</summary>
        public string? FaultCreateOf { get; set; }

        /// <summary>What happens while the row of this member key is created, once.</summary>
        public (string Member, Action Happens)? WhileCreating { get; set; }

        /// <summary>What happens before each read of the right's renewal rows.</summary>
        public Action? BeforeRenewalRowsRead { get; set; }

        /// <summary>What happens after the next read of the right's engine rows, once.</summary>
        public Action? AfterEngineRowsRead { get; set; }

        /// <summary>The intent key whose claim lookup faults.</summary>
        public string? FaultFindOf { get; set; }

        /// <summary>The identity W5 expects its records to be written by; another one makes it refuse them.</summary>
        public Guid RecordWriterIs { get; set; } = RecordWriter;

        public void SetInstruction(int choice) => _right[IpRenewalDecisionWriter.InstructionColumn] = new OptionSetValue(choice);

        /// <summary>The right has no instruction of its own, and its parent's is <paramref name="choice"/>, from <paramref name="fromPeriod"/> on (null: no number).</summary>
        public void SetParentInstruction(int choice, int? fromPeriod)
        {
            _right.Attributes.Remove(IpRenewalDecisionWriter.InstructionColumn);
            _right[IpRenewalDecisionWriter.ParentColumn] = new EntityReference(IpRenewalPeriodWriter.RightTable, Parent);
            _parent = new Entity(IpRenewalPeriodWriter.RightTable, Parent)
            {
                [IpRenewalPeriodWriter.RightStateColumn] = new OptionSetValue(0),
                [IpRenewalDecisionWriter.InstructionColumn] = new OptionSetValue(choice),
                [IpRenewalDecisionWriter.FromPeriodColumn] = fromPeriod,
            };
        }

        /// <summary>The same with the family in the parent's place.</summary>
        public void SetFamilyInstruction(int choice, int? fromPeriod)
        {
            _right.Attributes.Remove(IpRenewalDecisionWriter.InstructionColumn);
            _family = new Entity("sprk_ipfamily", Family)
            {
                [IpRenewalDecisionWriter.InstructionColumn] = new OptionSetValue(choice),
                [IpRenewalDecisionWriter.FromPeriodColumn] = fromPeriod,
            };
        }

        /// <summary>The row of the family is there.</summary>
        public bool FamilyIsThere { get; set; } = true;

        /// <summary>Whether the right names its family.</summary>
        public void NameFamily(bool named) => _right[IpRenewalPeriodWriter.RightFamilyColumn] = named ? new EntityReference("sprk_ipfamily", Family) : null;

        /// <summary>Neither the right nor its parent or family has an instruction.</summary>
        public void RemoveInstructions()
        {
            foreach (var row in InstructionRows)
                row.Attributes.Remove(IpRenewalDecisionWriter.InstructionColumn);
        }

        /// <summary>The rows whose instruction IP's writers read: the right, its parent and its family.</summary>
        public IEnumerable<Entity> InstructionRows => new[] { _right, _parent, _family }.OfType<Entity>();

        /// <summary>IP's clock.</summary>
        public TimeProvider Clock { get; set; } = TimeProvider.System;

        /// <summary>The period row's outcome, as W5 left it.</summary>
        public int? RenewalOutcome() => _renewals.Values.Single().GetAttributeValue<OptionSetValue>("sprk_outcome")?.Value;

        /// <summary>A person's own row under an intent key: not created by the application, so never the engine's (task 405a).</summary>
        public void PersonCreates(string intentKey)
        {
            var id = Guid.NewGuid();
            Rows[id] = new Entity(EngineEventColumns.Table, id)
            {
                [EngineEventColumns.IntentKey] = intentKey,
                [EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue),
                ["createdby"] = new EntityReference("systemuser", Person),
                ["modifiedby"] = new EntityReference("systemuser", Person),
            };
        }

        /// <summary>A person sets the row back to Open in the app: the status, the outcome cleared, the row now modified by them.</summary>
        public void PersonReopens(Entity row)
        {
            row[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Open);
            row[EventStateColumns.StateCode] = new OptionSetValue(0);
            row[EngineEventColumns.CompletionOutcome] = null;
            row["modifiedby"] = new EntityReference("systemuser", Person);
        }

        public IpRenewalPeriodWriter Writer() => new(
            Entities.Object, new RecordOwnershipResolverDouble(), _lease,
            new IpRenewalDecisionWriter(Entities.Object, _lease, new NoEngineRenewalTaskConfirmation(), _ => Task.FromResult(RecordWriterIs),
                Standing.WriteAsync, Shared.Ip.IpPeriodCloseSamples.NoDecisionChange, Clock, Shared.Ip.IpReinstatementSamples.NoneReader(), Shared.Ip.IpPeriodCloseSamples.NoStatements(), NullLogger<IpRenewalDecisionWriter>.Instance),
            Shared.Ip.IpReinstatementSamples.NoneReader(), new Integration.DataMutation.CoreAncestorStamping.StampWorld().Restamper,
            NullLogger<IpRenewalPeriodWriter>.Instance);

        public Task<EngineEventCreateResult> CreateAsync(EngineRunRoute route, EngineEventCreate create, string? correlationId, CancellationToken ct)
        {
            var body = EngineEventCreator.BodyOf(route, create, App);
            if (FaultCreateOf is { } fault && body.TryGetValue(EngineEventColumns.MemberKey, out var member) && Equals(member, fault))
                throw new TimeoutException("dataverse");
            if (WhileCreating is { } during && body.TryGetValue(EngineEventColumns.MemberKey, out var created) && Equals(created, during.Member))
            {
                WhileCreating = null;
                during.Happens();
            }

            if (Rows.Values.FirstOrDefault(r => r.GetAttributeValue<string>(EngineEventColumns.IntentKey) == create.IntentKey) is { } holder)
                return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, holder.Id));

            var row = new Entity(EngineEventColumns.Table, Guid.NewGuid())
            {
                // The platform's defaults; a body that names a status replaces them.
                [EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Draft),
                [EventStateColumns.StateCode] = new OptionSetValue(0),
                ["createdby"] = new EntityReference("systemuser", App),
                ["modifiedby"] = new EntityReference("systemuser", App),
                [EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, create.SourceActionId),
                [EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, create.EngineRightId),
            };
            foreach (var (column, value) in body.Where(b => !b.Key.Contains('@', StringComparison.Ordinal)))
                row[column] = Choices.Contains(column) && value is int choice ? new OptionSetValue(choice) : value;
            if (row.GetAttributeValue<object>(EngineEventColumns.BaseDate) is string day) // Dataverse gives a date back, whatever form it was sent in
                row[EngineEventColumns.BaseDate] = DateTime.ParseExact(day, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            row.RowVersion = "1";
            Rows[row.Id] = row.Sealed();
            Creates++;
            return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.Created, row.Id));
        }

        public Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct)
        {
            if (intentKey == FaultFindOf)
                throw new TimeoutException("dataverse");
            var row = Rows.Values.FirstOrDefault(r => r.GetAttributeValue<string>(EngineEventColumns.IntentKey) == intentKey);
            return Task.FromResult(row is null ? null : EngineEventCreator.HolderOf(row, App));
        }

        public Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct) =>
            Task.FromResult(Rows.Remove(eventId));

        private IEnumerable<Entity> Table(string name) => name switch
        {
            EngineEventColumns.Table => Rows.Values,
            IpRenewalPeriodWriter.RightTable => _parent is null ? [_right] : [_right, _parent],
            IpRenewalPeriodWriter.Table => _renewals.Values,
            IpRenewalDecisionWriter.RecordTable => Records.Values,
            IpStatusRules.ClosedReasonTable => [_lapsed],
            "sprk_ipfamily" => FamilyIsThere ? [_family ?? new Entity("sprk_ipfamily", Family)] : [],
            _ => throw new InvalidOperationException($"Unexpected query of {name}"),
        };

        private static bool Matches(Entity row, FilterExpression filter)
        {
            var parts = filter.Conditions.Select(c => Matches(row, c)).Concat(filter.Filters.Select(f => Matches(row, f))).ToList();
            return parts.Count == 0 || (filter.FilterOperator == LogicalOperator.Or ? parts.Any(p => p) : parts.All(p => p));
        }

        private static bool Matches(Entity row, ConditionExpression condition)
        {
            var stored = row.Contains(condition.AttributeName) ? row[condition.AttributeName] : condition.AttributeName == row.LogicalName + "id" ? row.Id : null;
            var plain = stored is EntityReference reference ? reference.Id : stored;
            return condition.Operator switch
            {
                ConditionOperator.NotNull => plain is not null,
                ConditionOperator.Equal or ConditionOperator.In => condition.Values.Any(v => Equals(v, plain)),
                _ => throw new InvalidOperationException($"Unexpected operator {condition.Operator} on {condition.AttributeName}"),
            };
        }

        private void Apply(OrganizationRequest request)
        {
            switch (request)
            {
                case CreateRequest { Target: var row } when row.LogicalName == IpRenewalPeriodWriter.Table:
                    var created = Copy(row);
                    created["createdby"] = new EntityReference("systemuser", App);
                    created["modifiedby"] = new EntityReference("systemuser", App);
                    created.RowVersion = "1";
                    _renewals.Add(row.Id, created);
                    break;
                case UpdateRequest { Target: var row }:
                    var stored = row.LogicalName == IpRenewalPeriodWriter.Table ? _renewals[row.Id] : _right;
                    foreach (var (column, value) in row.Attributes)
                        stored[column] = value;
                    stored["modifiedby"] = new EntityReference("systemuser", App);
                    break;
                default:
                    throw new InvalidOperationException($"Unexpected request {request.GetType().Name}.");
            }
        }

        /// <summary>An engine row as a read gives it: with its version, when it has one.</summary>
        private static Entity Versioned(Entity copy)
        {
            if (copy.LogicalName == EngineEventColumns.Table && copy.RowVersion is { } version)
                copy["versionnumber"] = long.Parse(version, System.Globalization.CultureInfo.InvariantCulture);
            return copy;
        }

        private static Entity Copy(Entity source)
        {
            var copy = new Entity(source.LogicalName, source.Id) { RowVersion = source.RowVersion };
            foreach (var (column, value) in source.Attributes)
                copy[column] = value;
            return copy;
        }
    }
}
