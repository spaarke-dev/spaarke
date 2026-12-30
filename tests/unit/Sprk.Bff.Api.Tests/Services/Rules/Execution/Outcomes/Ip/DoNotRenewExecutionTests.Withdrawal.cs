using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405ap with IP task 064c-4 (fact contract 1.13.0): a period that was decided under a parent's instruction, when that instruction gets a
/// from-period later on. The planner, the executor, W3 and W5 are the real ones; the run after the change is a check pass, as the daily check starts one.
/// </summary>
public sealed partial class DoNotRenewExecutionTests
{
    private static readonly Guid ThirdRun = Guid.Parse("405c0000-0000-4000-8000-0000000000a3");
    private static readonly RenewalCheckPeriod First = new("period:1", [RuleKey]);

    // Period 1 of these plans is due on 13 December 2026, and its grace period ends on 13 June 2027.
    private static readonly DateTimeOffset BeforeTheLapse = new(2026, 7, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset AfterTheLapse = new(2028, 1, 10, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _clock = new(BeforeTheLapse);

    [Theory(DisplayName = "405ap must-fire: a period abandoned under a parent's or a family's instruction, which then gets a number: a check pass opens the period and makes its ordinary Tasks, each once; an earlier 'do not pay' record stays as it is; a second pass makes nothing")]
    [InlineData(true, "PARENT")]
    [InlineData(false, "PARENT")]
    [InlineData(true, "FAMILY")]
    public async Task AnAbandonmentTakenBack_GivesTheOrdinaryTasks(bool hasRecord, string level)
    {
        _level = level;
        await DecidedAsync(DoNotRenew, tasks: hasRecord);
        _world.RenewalOutcome().Should().Be((int)IpFactCodes.OutcomeAbandoned, "the test's premise");
        Members().Should().Equal(hasRecord ? [RecordMember] : []);
        var record = hasRecord ? _world.Record().Attributes.ToList() : null;
        SetLevel(DoNotRenew, 3);

        var result = await CheckAsync(DoNotRenew, 3, LaterRun);

        result.State.Should().Be(PlanExecutionState.Executed);
        (Outcome(), Decision()).Should().Be((null, null));
        PeriodTasks().Should().BeEquivalentTo([InstructionMember, DueMember, GraceMember, .. hasRecord ? [RecordMember] : Array.Empty<string>()]);
        foreach (var member in new[] { InstructionMember, DueMember, GraceMember })
        {
            EventStatusCode.IsOpenWork(Choice(_world.Row(member), EventStateColumns.StatusCode)!.Value).Should().BeTrue();
            DescriptionOf(member).Should().Contain(NotApplied);
        }

        if (record is not null)
            _world.Record().Attributes.Should().BeEquivalentTo(record);

        await NothingMoreAsync(() => CheckAsync(DoNotRenew, 3, ThirdRun));
    }

    [Fact(DisplayName = "405ap must-fire: a period decided to be paid under a parent's instruction, which then gets a number: the decision is taken back, its open Tasks stay and say that the instruction was not applied, and the instruction Task is made once")]
    public async Task APaymentTakenBack_KeepsTheTasks_AndAsksForAnInstruction()
    {
        await DecidedAsync(PayAuto, tasks: true);
        Decision().Should().Be((int)IpRenewalDecisionRules.DecisionPay, "the test's premise");
        PeriodTasks().Should().BeEquivalentTo(DueMember, GraceMember);
        var ids = (_world.Row(DueMember).Id, _world.Row(GraceMember).Id);
        SetLevel(PayAuto, 3);

        (await CheckAsync(PayAuto, 3, LaterRun)).State.Should().Be(PlanExecutionState.Executed);

        (Outcome(), Decision()).Should().Be((null, null));
        PeriodTasks().Should().BeEquivalentTo(InstructionMember, DueMember, GraceMember);
        (_world.Row(DueMember).Id, _world.Row(GraceMember).Id).Should().Be(ids);
        foreach (var member in PeriodTasks())
            DescriptionOf(member).Split(NotApplied).Should().HaveCount(2, "each says it once");
        await NothingMoreAsync(() => CheckAsync(PayAuto, 3, ThirdRun));
    }

    /// <summary>Switch-on row "S2-11, second half: the earlier record is shown to a person with its own code"; <see cref="ARecordOfAnEarlierDecision_IsShown"/> has the rest of it.</summary>
    [Theory(DisplayName = "405ap must-fire: a period that is abandoned again after its abandonment was taken back: with open Tasks these are kept; without open work there is no second 'do not pay' record, no Task, and the first record stays as it is and is shown as one of an earlier decision")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALaterAbandonment_GivesNoSecondRecord(bool openTasks)
    {
        await DecidedAsync(DoNotRenew, tasks: true);
        SetLevel(DoNotRenew, 3);
        await CheckAsync(DoNotRenew, 3, LaterRun);
        if (!openTasks)
        {
            foreach (var member in new[] { InstructionMember, DueMember, GraceMember })
                _world.Row(member)[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Cancelled);
        }

        var before = _world.Rows.Values.Select(r => (r.Id, r.Attributes.ToList())).ToList();
        SetLevel(DoNotRenew, null);

        var result = await CheckAsync(DoNotRenew, null, ThirdRun);

        result.State.Should().Be(PlanExecutionState.Executed);
        Outcome().Should().Be((int)IpFactCodes.OutcomeAbandoned, "the new instruction decides the period again");
        PeriodTasks().Should().BeEquivalentTo(RecordMember, InstructionMember, DueMember, GraceMember);
        foreach (var (id, attributes) in before)
            _world.Rows[id].Attributes.Should().BeEquivalentTo(attributes);
        result.Intents!.Single(i => i.IntentId == PlanOf("DO_NOT_RENEW", null).Intents.Single(p => p.MemberKey == RecordMember).IntentId).Should().Match<IntentOutcome>(i => openTasks
            ? i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodOpenSideKept
            : i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodRecordEarlier && i.EventId == null && i.LookalikeEventId == _world.Record().Id);
        result.Reviews.Should().ContainSingle(r => r.Code == ExecutorCodes.PeriodRecordEarlier).Which.Should().BeEquivalentTo(Shown(_world.Record(), ExecutorCodes.PeriodRecordEarlier));
    }

    [Theory(DisplayName = "405ap must-fire: an abandonment that stays because its lapse date has passed: the period is settled, no Task and no record is made, and what is there stays unchanged, on two days in a row")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAbandonmentThatStays_GivesNoTask(bool openTask)
    {
        if (openTask)
        {
            // The due Task was made while nobody had decided.
            _world.Clock = _clock;
            SetLevel(Ask, null);
            await ExecuteAsync(PlanOf("ASK", null) is var asked ? asked with { Intents = [.. asked.Intents.Where(i => i.MemberKey is "period:1" or DueMember)] } : null!, Run);
        }

        await DecidedAsync(DoNotRenew, tasks: false, openTask ? ThirdRun : Run);
        Outcome().Should().Be((int)IpFactCodes.OutcomeAbandoned, "the test's premise");
        SetLevel(DoNotRenew, 3);
        _clock.SetUtcNow(AfterTheLapse);

        for (var day = 0; day < 2; day++)
        {
            await NothingMoreAsync(async () =>
            {
                var result = await CheckAsync(DoNotRenew, 3, Guid.NewGuid());
                result.State.Should().Be(PlanExecutionState.Executed);
                result.Intents!.Skip(1).Should().HaveCount(3).And.OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodSettled);
                return result;
            });
        }

        Outcome().Should().Be((int)IpFactCodes.OutcomeAbandoned);
        PeriodTasks().Should().Equal(openTask ? [DueMember] : []);
        if (openTask)
            EventStatusCode.IsOpenWork(Choice(_world.Row(DueMember), EventStateColumns.StatusCode)!.Value).Should().BeTrue();
    }

    [Fact(DisplayName = "405ap: a payment that is under way stays, the period is open, and its Tasks stay as they are but for the sentence of an instruction that was not applied, which is true also after a person has decided; the instruction Task of a period without a standing instruction is added once")]
    public async Task APaymentUnderWay_KeepsItsTasks()
    {
        await DecidedAsync(PayAuto, tasks: true);
        _world.Renewal[IpRenewalDecisionRules.PipelineColumn] = new OptionSetValue((int)IpRenewalDecisionRules.PipelinePaidAwaitingReceipt);
        var (due, grace) = (_world.Row(DueMember), _world.Row(GraceMember));
        var before = (due.Attributes.ToList(), grace.Attributes.ToList());
        SetLevel(PayAuto, 3);

        (await CheckAsync(PayAuto, 3, LaterRun)).State.Should().Be(PlanExecutionState.Executed);

        Decision().Should().Be((int)IpRenewalDecisionRules.DecisionPay);
        PeriodTasks().Should().BeEquivalentTo(InstructionMember, DueMember, GraceMember);
        foreach (var (task, attributes) in new[] { (due, before.Item1), (grace, before.Item2) })
        {
            var said = attributes.Single(a => a.Key == PlanExecutor.DescriptionColumn);
            task[PlanExecutor.DescriptionColumn].Should().Be(NotApplied + Environment.NewLine + said.Value);
            task.Attributes.Where(a => a.Key != PlanExecutor.DescriptionColumn).Should().BeEquivalentTo(attributes.Where(a => a.Key != PlanExecutor.DescriptionColumn));
        }

        await NothingMoreAsync(() => CheckAsync(PayAuto, 3, ThirdRun));

        // Another number, a completed instruction Task, and a grace period that is over: still no second Task, no decision and no lapse.
        SetLevel(PayAuto, 5);
        await NothingMoreAsync(() => CheckAsync(PayAuto, 5, Guid.NewGuid()));
        _world.Row(InstructionMember)[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Completed);
        _clock.SetUtcNow(AfterTheLapse);
        await NothingMoreAsync(() => CheckAsync(PayAuto, 5, Guid.NewGuid()));
        (Outcome(), Decision()).Should().Be((null, (int)IpRenewalDecisionRules.DecisionPay));
    }

    [Theory(DisplayName = "405ap must-fire: an abandoned period is sent with other values: taken back, it is asked for once more and the open row then takes them; a row without an office zone never counts as past its lapse date")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAbandonmentTakenBack_WithOtherValues_IsAskedForOnce(bool withoutZone)
    {
        await DecidedAsync(DoNotRenew, tasks: false);
        var due = _world.Renewal[IpRenewalPeriodWriter.DueDateColumn];
        if (withoutZone)
        {
            _world.Renewal[IpRenewalPeriodWriter.OfficeZoneColumn] = null;
            _clock.SetUtcNow(AfterTheLapse);
        }
        else
        {
            _world.Renewal[IpRenewalPeriodWriter.DueDateColumn] = ((DateTime)due).AddDays(-1);
        }

        SetLevel(DoNotRenew, 3);

        var first = await CheckAsync(DoNotRenew, 3, LaterRun);

        first.State.Should().Be(PlanExecutionState.Failed);
        Outcome().Should().BeNull("the abandonment is taken back");
        PeriodTasks().Should().BeEmpty();

        var second = await CheckAsync(DoNotRenew, 3, LaterRun, plannedNow: false);

        second.State.Should().Be(PlanExecutionState.Executed);
        _world.Renewal[IpRenewalPeriodWriter.DueDateColumn].Should().Be(due);
        _world.Renewal[IpRenewalPeriodWriter.OfficeZoneColumn].Should().Be("America/New_York");
        PeriodTasks().Should().BeEquivalentTo(InstructionMember, DueMember, GraceMember);
        await NothingMoreAsync(() => CheckAsync(DoNotRenew, 3, ThirdRun));
    }

    [Theory(DisplayName = "405ap must-fire: an abandoned period that IP neither takes back nor calls settled is refused with IP's code, shown to a person, and no Task or record is made")]
    [InlineData("it stays, with other values", IpRenewalPeriodRules.PeriodRecordedCode)]
    [InlineData("the row has no dates", IpRenewalDecisionRules.LapseDateMissingCode)]
    public async Task AnAbandonmentThatIpRefuses_GivesNoTask(string kind, string code)
    {
        await DecidedAsync(DoNotRenew, tasks: false);
        if (kind == "the row has no dates")
        {
            _world.Renewal[IpRenewalPeriodWriter.DueDateColumn] = null;
            _world.Renewal[IpRenewalPeriodWriter.GraceEndColumn] = null;
        }
        else
        {
            _world.Renewal[IpRenewalPeriodWriter.DueDateColumn] = ((DateTime)_world.Renewal[IpRenewalPeriodWriter.DueDateColumn]).AddDays(-1);
            _clock.SetUtcNow(AfterTheLapse);
        }

        SetLevel(DoNotRenew, 3);

        await NothingMoreAsync(async () =>
        {
            var result = await CheckAsync(DoNotRenew, 3, LaterRun);
            result.State.Should().Be(PlanExecutionState.Executed);
            result.Intents!.Should().HaveCount(4).And.OnlyContain(i => i.State == nameof(IntentState.Refused) && i.Code == code);
            result.Reviews.Should().ContainSingle().Which.Should().BeEquivalentTo(
                new RunDiagnostic(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, RuleKey, "period:1", Code: code));
            return result;
        });

        Outcome().Should().Be((int)IpFactCodes.OutcomeAbandoned);
        PeriodTasks().Should().BeEmpty();
    }

    [Theory(DisplayName = "405ap must-fire: a check pass that cannot ask IP again, because somebody changed the row that holds the period's raise, shows the period; another run does not")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACheckPassThatCannotAsk_ShowsThePeriod(bool check)
    {
        await DecidedAsync(PayAuto, tasks: true);
        _world.Row("period:1")["modifiedby"] = new EntityReference("systemuser", Person);
        SetLevel(PayAuto, 3);

        var result = await ExecuteAsync(PlanOf("PAY_AUTO", 3), LaterRun, plannedNow: true, check: check ? First : null);

        Decision().Should().Be((int)IpRenewalDecisionRules.DecisionPay, "IP was not asked");
        (result.Reviews ?? []).Where(r => r.Code == ExecutorCodes.PeriodNotAsked).Should().BeEquivalentTo(check
            ? [new RunDiagnostic(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, RuleKey, "period:1", Code: ExecutorCodes.PeriodNotAsked)]
            : Array.Empty<RunDiagnostic>());
    }

    // ── Helpers ──

    private int? Outcome() => _world.RenewalOutcome();

    private int? Decision() => Choice(_world.Renewal, IpRenewalDecisionRules.DecisionColumn);

    /// <summary>The related level that holds the instruction, in the facts and in IP's rows alike.</summary>
    private string _level = "PARENT";

    private void SetLevel(int choice, int? from)
    {
        if (_level == "FAMILY")
            _world.SetFamilyInstruction(choice, from);
        else
            _world.SetParentInstruction(choice, from);
    }

    private OutcomePlan PlanOf(string code, long? from) => Plan(WithThreeTasks(), instead: Instruction(code, _level, from));

    private static string CodeOf(int instruction) => instruction == PayAuto ? "PAY_AUTO" : "DO_NOT_RENEW";

    /// <summary>The period is raised and decided under the parent's un-numbered <paramref name="instruction"/>; without <paramref name="tasks"/>, the run stopped after that.</summary>
    private async Task DecidedAsync(int instruction, bool tasks, Guid? run = null)
    {
        _world.Clock = _clock;
        SetLevel(instruction, null);
        var plan = PlanOf(CodeOf(instruction), null);
        var result = await ExecuteAsync(tasks ? plan : plan with { Intents = [plan.Intents[0]] }, run ?? Run, plannedNow: run is not null, check: run is null ? null : First);
        result.State.Should().Be(PlanExecutionState.Executed, "the test's premise");
    }

    /// <summary>A check pass for period 1, planned from the parent's instruction as given and from the rows as they are now.</summary>
    private Task<PlanExecutionResult> CheckAsync(int instruction, long? from, Guid run, bool plannedNow = true) =>
        ExecuteAsync(PlanOf(CodeOf(instruction), from), run, plannedNow: plannedNow, check: First);

    /// <summary>What <paramref name="pass"/> leaves as it was: every engine row, the renewal row and IP's records.</summary>
    private async Task NothingMoreAsync(Func<Task<PlanExecutionResult>> pass)
    {
        var rows = _world.Rows.Values.Select(r => (r.Id, r.Attributes.ToList())).ToList();
        var (renewal, records) = (_world.Renewal.Attributes.ToList(), _world.Records.Count);

        (await pass()).State.Should().Be(PlanExecutionState.Executed);

        _world.Rows.Keys.Should().BeEquivalentTo(rows.Select(r => r.Id));
        foreach (var (id, attributes) in rows)
            _world.Rows[id].Attributes.Should().BeEquivalentTo(attributes);
        _world.Renewal.Attributes.Should().BeEquivalentTo(renewal);
        _world.Records.Should().HaveCount(records);
    }
}
