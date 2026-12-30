using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405ap, slice S3: what a period's closed do-not-pay record says (the day of the decision, under a standing instruction), that there is one of it, and what
/// becomes of the record of an earlier decision. The planner, the executor, W3 and W5 are the real ones, and the moment is the one W5 stored.
/// </summary>
public sealed partial class DoNotRenewExecutionTests
{
    [Theory(DisplayName = "405ap must-fire: the 'do not pay' record is closed on the UTC day of the decision IP stored, for a period that was written, updated or already written, also when the plan's day and today are other days; the last second of a day and the first of the next give their own days")]
    [InlineData("written", "2026-06-28T23:59:59Z", "2026-06-28")]
    [InlineData("written", "2026-06-29T00:00:00Z", "2026-06-29")]
    [InlineData("updated", "2026-06-28T23:59:59Z", "2026-06-28")]
    [InlineData("updated", "2026-06-29T00:00:00Z", "2026-06-29")]
    [InlineData("already written", "2026-06-28T23:59:59Z", "2026-06-28")]
    [InlineData("already written", "2026-06-29T00:00:00Z", "2026-06-29")]
    public async Task TheRecord_IsClosedOnTheDayOfTheDecision(string row, string moment, string day)
    {
        var plan = Plan(await ContentAsync());
        var decided = DateTimeOffset.Parse(moment, System.Globalization.CultureInfo.InvariantCulture);
        var clock = new FakeTimeProvider(row == "updated" ? decided.AddDays(-3) : decided);
        _world.Clock = clock;
        if (row != "written")
        {
            _world.SetInstruction(row == "updated" ? Ask : DoNotRenew);
            await RaiseOnlyAsync(plan);
            _world.SetInstruction(DoNotRenew);
        }

        if (row == "updated") // an open row with another due date, which W3 updates and W5 then decides
            _world.Renewal[IpRenewalPeriodWriter.DueDateColumn] = ((DateTime)_world.Renewal[IpRenewalPeriodWriter.DueDateColumn]).AddDays(-1);
        clock.SetUtcNow(row == "already written" ? decided.AddDays(9) : decided);
        var asked = Confirming();

        (await ExecuteAsync(plan, LaterRun, asked)).State.Should().Be(PlanExecutionState.Executed);

        (asked.Last!.PeriodStanding, asked.Last.DecidedOn).Should().Be((IpRenewalPeriodStanding.StandingAbandoned, decided.UtcDateTime), "the test's premise");
        asked.Outcomes.Should().EndWith(row switch
        {
            "written" => IpRenewalWriteOutcome.Written,
            "updated" => IpRenewalWriteOutcome.Updated,
            _ => IpRenewalWriteOutcome.AlreadyWritten,
        }, "the test's premise: W3's own answer");
        Members().Should().Equal(RecordMember);
        var close = CloseOf(_world.Record());
        (close.ClosedOn, close.DecidedOn).Should().Be((day, moment));
        close.ClosedOn.Should().NotBe(plan.AsOf.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), "the test's premise");
        DescriptionOf(RecordMember).Should().Contain(HeldItemDates.Text(DateOnly.FromDateTime(decided.UtcDateTime)));
    }

    private const string DecidedText = "'Do not pay' was decided for this renewal period on 1 July 2026 under a standing instruction.";

    [Theory(DisplayName = "405ap must-fire: the 'do not pay' record says below the rule's warning that the period was decided under a standing instruction, and on which day; the same for the right's own instruction, its parent's and its family's")]
    [InlineData("RIGHT")]
    [InlineData("PARENT")]
    [InlineData("FAMILY")]
    public async Task TheRecord_SaysWhatWasDecided(string level)
    {
        var plan = await DecidedUnderAsync(level);

        DescriptionOf(RecordMember).Should().Be(AssuranceText.For(plan.Intents[0].Rule.Assurance!.Value) + Environment.NewLine + DecidedText);
    }

    [Theory(DisplayName = "405ap must-fire: the instruction is on another level when the record is made than on the day of the decision: the record has the same text and the day of the decision")]
    [InlineData("PARENT", "RIGHT")]
    [InlineData("FAMILY", "RIGHT")]
    [InlineData("PARENT", "FAMILY")]
    public async Task TheLevelChangesBeforeTheRecord_TheTextIsTheSame(string decidedUnder, string now)
    {
        _level = decidedUnder;
        await DecidedAsync(DoNotRenew, tasks: false);
        _clock.Advance(TimeSpan.FromDays(4));
        if (now == "RIGHT")
        {
            _world.SetInstruction(DoNotRenew);
        }
        else
        {
            _world.SetParentInstruction(Ask, null);
            _world.InstructionRows.Single(r => r.Id == Parent).Attributes.Remove(IpRenewalDecisionWriter.InstructionColumn);
            _world.SetFamilyInstruction(DoNotRenew, null);
        }

        var plan = Plan(WithThreeTasks(), instead: Instruction("DO_NOT_RENEW", now, null));

        (await ExecuteAsync(plan, LaterRun, plannedNow: true, check: First)).State.Should().Be(PlanExecutionState.Executed);

        PeriodTasks().Should().Equal(RecordMember);
        DescriptionOf(RecordMember).Should().Be(AssuranceText.For(plan.Intents[0].Rule.Assurance!.Value) + Environment.NewLine + DecidedText);
    }

    [Theory(DisplayName = "405ap must-fire: a period that stands abandoned with no Task and no record gets one record, and it stays the only one after the same delivery again, a later run and a check pass; making it leaves the renewal row and the number of IP's records and of IP's transactions as they were")]
    [InlineData("the same delivery")]
    [InlineData("a later run")]
    [InlineData("a check pass")]
    public async Task TheRecord_IsMadeOnce(string again)
    {
        await DecidedAsync(DoNotRenew, tasks: false);
        _clock.Advance(TimeSpan.FromDays(4));
        var plan = PlanOf("DO_NOT_RENEW", null);
        var (renewal, transactions, records) = (_world.Renewal.Attributes.ToList(), _world.Transactions.Count, _world.Records.Count);

        await ExecuteAsync(plan, LaterRun, plannedNow: true);

        PeriodTasks().Should().Equal(RecordMember);
        CloseOf(_world.Record()).ClosedOn.Should().Be("2026-07-01", "the day of the decision, four days before");
        _world.Renewal.Attributes.Should().BeEquivalentTo(renewal);
        (_world.Transactions.Count, _world.Records.Count).Should().Be((transactions, records));
        await NothingMoreAsync(async () =>
        {
            var result = await ExecuteAsync(plan, again == "the same delivery" ? LaterRun : ThirdRun, plannedNow: true, check: again == "a check pass" ? First : null);
            result.Reviews.Should().BeNull("must not fire: the record is of this decision");
            return result;
        });
    }

    [Theory(DisplayName = "405ap must-fire: two deliveries at once make one record: the second one waits for the right, and when it does not have to wait, because the first has lost its lease, the record's key decides")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoDeliveriesAtOnce_MakeOneRecord(bool waits)
    {
        await DecidedAsync(DoNotRenew, tasks: false);
        var plan = PlanOf("DO_NOT_RENEW", null);
        PlanExecutionResult? second = null;
        var lease = new ProcessLocalScheduledJobLease();
        _world.WhileCreating = (RecordMember, () => second = ExecuteAsync(plan, ThirdRun, plannedNow: true, lease: waits ? lease : null).GetAwaiter().GetResult());

        var first = await ExecuteAsync(plan, LaterRun, plannedNow: true, lease: lease);

        first.State.Should().Be(PlanExecutionState.Executed);
        (second!.State, second.Code).Should().Be(waits ? (PlanExecutionState.Failed, ExecutorCodes.RenewalLeaseUnavailable) : (PlanExecutionState.Executed, null));
        PeriodTasks().Should().Equal(RecordMember);
        await NothingMoreAsync(() => ExecuteAsync(plan, ThirdRun, plannedNow: true));
    }

    [Theory(DisplayName = "405ap must-not-fire: an open Task of the period keeps every column when IP confirms the abandonment, whatever its key is, stays open work at the same row version, and no other row of the period is made")]
    [InlineData("the plan's own key")]
    [InlineData("an older rule version")]
    [InlineData("another Action")]
    public async Task AnOpenTask_KeepsEveryColumn(string made)
    {
        var older = Plan(await ContentAsync());
        var row = await OpenWorkAsync(older, made);
        var (before, version) = (row.Attributes.ToList(), row.RowVersion);
        var plan = made == "the plan's own key" ? older : AtVersion(older, 1);

        var result = await ExecuteAsync(plan, LaterRun, Confirming());

        result.State.Should().Be(PlanExecutionState.Executed);
        _world.RenewalOutcome().Should().Be((int)IpFactCodes.OutcomeAbandoned, "the test's premise");
        Members().Should().Equal(DueMember);
        row.Attributes.Should().BeEquivalentTo(before);
        row.RowVersion.Should().Be(version);
        EngineTaskRow.IsOpenWork(row).Should().BeTrue();
    }

    // ── The record of an earlier decision ──

    [Theory(DisplayName = "405ap must-fire: a period is abandoned again and has the 'do not pay' record of the earlier decision: no second record, whatever the gate; the earlier one stays as it is and is shown with a code of its own in every run; two decisions of one day are told apart by their moments; beside open Tasks, which are kept, it is shown too")]
    [InlineData("the same day", ContentGate.Auto, false)]
    [InlineData("days later", ContentGate.Auto, false)]
    [InlineData("days later", ContentGate.Confirm, false)]
    [InlineData("days later", ContentGate.Auto, true)]
    public async Task ARecordOfAnEarlierDecision_IsShown(string again, ContentGate gate, bool openTasks)
    {
        await DecidedAgainAsync(again == "days later", openTasks);
        var record = _world.Record();
        var (first, now) = (CloseOf(record), (DateTime)_world.Renewal[IpRenewalDecisionRules.DecidedOnColumn]);
        first.DecidedOn.Should().NotBe(FieldProvenance.MomentText(now), "the test's premise");
        (first.ClosedOn == DateOnly.FromDateTime(now).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).Should().Be(again == "the same day", "the test's premise");
        var plan = Gated(PlanOf("DO_NOT_RENEW", null), gate);

        foreach (var check in new[] { First, null })
        {
            await NothingMoreAsync(async () =>
            {
                var result = await ExecuteAsync(plan, Guid.NewGuid(), plannedNow: true, check: check);
                result.Reviews!.Where(r => r.RowIds?.Contains(record.Id) == true).Should().BeEquivalentTo([Shown(record, ExecutorCodes.PeriodRecordEarlier)]);
                result.Reviews!.Should().NotContain(r => r.Code == ExecutorCodes.ClosedRecordHeld, "the period has a record");
                result.Intents!.Single(i => i.IntentId == IntentOf(plan, RecordMember)).Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen)
                    && i.EventId == null && i.Code == (openTasks ? ExecutorCodes.PeriodOpenSideKept : ExecutorCodes.PeriodRecordEarlier)
                    && (openTasks || i.LookalikeEventId == record.Id));
                return result;
            });
        }
    }

    [Theory(DisplayName = "405ap must-fire: a record that does not say when it was decided, or says a later moment than the period, is never taken for the current one and never left out: it is shown with a code of its own, and no second record is made")]
    [InlineData("no moment")]
    [InlineData("no provenance at all")]
    [InlineData("a moment that cannot be read")]
    [InlineData("a later moment")]
    public async Task ARecordWhoseDecisionCannotBeTold_IsShown(string kind)
    {
        await DecidedAsync(DoNotRenew, tasks: true);
        var record = _world.Record();
        var stored = record.GetAttributeValue<string>(EngineEventColumns.FieldProvenance);
        const string Moment = "2026-07-01T09:00:00Z";
        stored.Should().Contain(Moment, "the test's premise");
        record[EngineEventColumns.FieldProvenance] = kind switch
        {
            "no moment" => FieldProvenance.With(stored, [(EngineEventColumns.CompletionOutcome, CloseOf(record) with { DecidedOn = null })]),
            "no provenance at all" => null,
            "a moment that cannot be read" => stored.Replace(Moment, "2026-07-01", StringComparison.Ordinal),
            _ => stored.Replace(Moment, "2026-07-01T09:00:01Z", StringComparison.Ordinal),
        };
        var plan = PlanOf("DO_NOT_RENEW", null);

        await NothingMoreAsync(async () =>
        {
            var result = await ExecuteAsync(plan, LaterRun, plannedNow: true, check: First);
            result.Reviews.Should().BeEquivalentTo([Shown(record, ExecutorCodes.PeriodRecordUndated)]);
            result.Intents!.Single(i => i.IntentId == IntentOf(plan, RecordMember)).Should().Match<IntentOutcome>(i =>
                i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodRecordUndated && i.LookalikeEventId == record.Id);
            return result;
        });
    }

    [Theory(DisplayName = "405ap must-fire: the record of an earlier decision was made under another rule version or by another Action: it is found and shown the same way")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnEarlierRecordUnderAnotherKey_IsShown(bool anotherAction)
    {
        await DecidedAgainAsync(daysLater: true, openTasks: false);
        var record = _world.Record();
        Rekey(record, anotherAction);

        var result = await ExecuteAsync(PlanOf("DO_NOT_RENEW", null), Guid.NewGuid(), plannedNow: true, check: First);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Reviews.Should().ContainSingle(r => r.Code == ExecutorCodes.PeriodRecordEarlier).Which.RowIds.Should().Equal(record.Id);
        PeriodTasks().Count(m => m == RecordMember).Should().Be(1);
    }

    [Fact(DisplayName = "405ap: a period stands abandoned without its record and a new rule version plans it: IP refuses the period, so the pass makes neither side and shows the period with IP's code")]
    public async Task AMissingRecordUnderANewRuleVersion_IsShown()
    {
        await DecidedAsync(DoNotRenew, tasks: false);
        var plan = AtVersion(PlanOf("DO_NOT_RENEW", null), 1);

        var result = await ExecuteAsync(plan, LaterRun, plannedNow: true, check: First);

        result.State.Should().Be(PlanExecutionState.Executed);
        PeriodTasks().Should().BeEmpty();
        result.Reviews.Should().ContainSingle(r => r.MemberKey == "period:1").Which.Code.Should().Be(IpRenewalPeriodRules.PeriodRecordedCode);
    }

    [Fact(DisplayName = "405ap must-not-fire: an item that was held while the abandonment was taken back is never one to delete after the period is abandoned again: the period has a record, so the item is not needed; the record is shown as one of an earlier decision, and both stay as they are")]
    public async Task AHeldItemBesideAnEarlierRecord_IsNotNeeded()
    {
        await DecidedAsync(DoNotRenew, tasks: true);
        SetLevel(DoNotRenew, 3);
        await ExecuteAsync(Gated(PlanOf("DO_NOT_RENEW", 3), ContentGate.Confirm), LaterRun, plannedNow: true, check: First);
        var items = _world.Rows.Values.Where(r => MemberOf(r) is InstructionMember or DueMember or GraceMember).Select(r => r.Id).ToList();
        items.Should().NotBeEmpty("the test's premise");
        _clock.Advance(TimeSpan.FromDays(1));
        SetLevel(DoNotRenew, null);
        await CheckAsync(DoNotRenew, null, ThirdRun);
        Outcome().Should().Be((int)IpFactCodes.OutcomeAbandoned, "the test's premise");

        await NothingMoreAsync(async () =>
        {
            var result = await CheckAsync(DoNotRenew, null, Guid.NewGuid());
            result.Reviews!.Where(r => r.RowIds!.Intersect(items).Any()).Should().HaveCount(items.Count).And.OnlyContain(r => r.Code == RenewalItemCodes.NotNeeded);
            result.Reviews.Should().ContainSingle(r => r.Code == ExecutorCodes.PeriodRecordEarlier).Which.RowIds.Should().Equal(_world.Record().Id);
            return result;
        });
    }

    [Theory(DisplayName = "405ap must-fire: do not pay, then pay, then do not pay again: one record, of the first decision; it is shown when IP took the first decision back and decided again, and not when the first decision stood all the time")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PayBetweenTwoAbandonments_KeepsTheFirstRecord(bool takenBack)
    {
        await DecidedAsync(DoNotRenew, tasks: true);
        var record = _world.Record();
        var before = record.Attributes.ToList();
        foreach (var (instruction, from) in takenBack ? new (int, int?)[] { (DoNotRenew, 3), (PayAuto, null), (PayAuto, 3), (DoNotRenew, null) } : [(PayAuto, null), (DoNotRenew, null)])
        {
            _clock.Advance(TimeSpan.FromDays(2));
            SetLevel(instruction, from);
            (await CheckAsync(instruction, from, Guid.NewGuid())).State.Should().Be(PlanExecutionState.Executed);
            if (instruction == PayAuto)
                Decision().Should().Be(!takenBack ? (int)IpRenewalDecisionRules.DecisionAbandon : from is null ? (int)IpRenewalDecisionRules.DecisionPay : null, "the test's premise");
            CloseOpenTasks();
        }

        var result = await CheckAsync(DoNotRenew, null, Guid.NewGuid());

        Outcome().Should().Be((int)IpFactCodes.OutcomeAbandoned, "the test's premise");
        PeriodTasks().Count(m => m == RecordMember).Should().Be(1);
        record.Attributes.Should().BeEquivalentTo(before);
        (result.Reviews ?? []).Where(r => r.RowIds?.Contains(record.Id) == true).Should().BeEquivalentTo(
            takenBack ? [Shown(record, ExecutorCodes.PeriodRecordEarlier)] : Array.Empty<RunDiagnostic>());
    }

    [Fact(DisplayName = "405ap: the texts beside a do-not-pay record that is not of this decision, or not known to be, say what a person can do, and name no level, record or date")]
    public void TheTexts_OfAnotherRecord()
    {
        ExecutorCodes.PeriodRecordEarlierText.Should().Be(
            "This 'do not pay' record is of an earlier decision. That decision was taken back, and 'do not pay' was decided again later. No second record is made. Open the renewal period to see the decision that applies now. If it is not right, tell an IP administrator.");
        ExecutorCodes.PeriodRecordUndatedText.Should().Be(
            "It can't be told which decision this 'do not pay' record is of. No second record is made. Open the renewal period to see the decision that applies now. If it is not right, tell an IP administrator.");
        ExecutorCodes.PeriodAbandonmentKeptText.Should().Be(
            "This renewal period is still set to 'do not pay', but by the instructions and settings that apply now it would not be. No new Task was made. If the period is to be paid, tell an IP administrator.");
    }

    // ── A decision that is taken back ──

    [Theory(DisplayName = "405ap must-fire: an abandonment that was taken back gives the ordinary Tasks once each, also when the same delivery comes again, with an earlier 'do not pay' record and without")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAbandonmentTakenBack_AndTheSameDeliveryAgain(bool hasRecord)
    {
        await DecidedAsync(DoNotRenew, tasks: hasRecord);
        SetLevel(DoNotRenew, 3);

        (await CheckAsync(DoNotRenew, 3, LaterRun)).State.Should().Be(PlanExecutionState.Executed);
        await NothingMoreAsync(() => CheckAsync(DoNotRenew, 3, LaterRun));

        Outcome().Should().BeNull();
        PeriodTasks().Should().BeEquivalentTo([InstructionMember, DueMember, GraceMember, .. hasRecord ? [RecordMember] : Array.Empty<string>()]);
    }

    [Theory(DisplayName = "405ap must-not-fire: a payment that a person decided, and a period that is settled, keep their decision and row when the related instruction gets a number; the settled one gets no Task")]
    [InlineData("a person's Pay", true)]
    [InlineData("a person's Abandon", false)]
    [InlineData("paid", false)]
    public async Task ADecisionThatIsNotTheInstructions_Stays(string kind, bool tasks)
    {
        await DecidedAsync(PayAuto, tasks: false);
        if (kind == "a person's Pay")
            Store(outcome: null, IpRenewalDecisionRules.DecisionPay, IpRenewalDecisionRules.ActorUser);
        else
            Finish(kind);
        var decided = (Outcome(), Decision(), Choice(_world.Renewal, IpRenewalDecisionRules.DecisionActorColumn), _world.Renewal[IpRenewalDecisionRules.DecidedOnColumn]);
        SetLevel(PayAuto, 3);

        (await CheckAsync(PayAuto, 3, LaterRun)).State.Should().Be(PlanExecutionState.Executed);

        (Outcome(), Decision(), Choice(_world.Renewal, IpRenewalDecisionRules.DecisionActorColumn), _world.Renewal[IpRenewalDecisionRules.DecidedOnColumn]).Should().Be(decided);
        PeriodTasks().Should().BeEquivalentTo(tasks ? [InstructionMember, DueMember, GraceMember] : Array.Empty<string>());
    }

    // ── Helpers ──



    /// <summary>The close as the row's provenance has it.</summary>
    private static FieldProvenanceEntry CloseOf(Entity row) =>
        FieldProvenance.Read(row.GetAttributeValue<string>(EngineEventColumns.FieldProvenance))![EngineEventColumns.CompletionOutcome];

    private static string IntentOf(OutcomePlan plan, string member) => plan.Intents.Single(i => i.MemberKey == member).IntentId;

    private static RunDiagnostic Shown(Entity row, string code) =>
        new(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, RuleKey, MemberOf(row), Code: code, RowIds: [row.Id]);

    private static OutcomePlan Gated(OutcomePlan plan, ContentGate gate) =>
        plan with { Intents = plan.Intents.Select(i => i is CreateTaskIntent ? i with { Gate = gate } : i).ToList() };

    /// <summary>The period is raised and abandoned under the instruction of <paramref name="level"/>, and has its record.</summary>
    private async Task<OutcomePlan> DecidedUnderAsync(string level)
    {
        if (level != "RIGHT")
        {
            _level = level;
            await DecidedAsync(DoNotRenew, tasks: true);
            return PlanOf("DO_NOT_RENEW", null);
        }

        _world.Clock = _clock;
        var plan = Plan(WithThreeTasks());
        (await ExecuteAsync(plan, Run)).State.Should().Be(PlanExecutionState.Executed);
        return plan;
    }

    /// <summary>The period is abandoned and has its record; the abandonment is taken back, and then decided again.</summary>
    private async Task DecidedAgainAsync(bool daysLater, bool openTasks)
    {
        await DecidedAsync(DoNotRenew, tasks: true);
        SetLevel(DoNotRenew, 3);
        await CheckAsync(DoNotRenew, 3, LaterRun);
        if (!openTasks)
            CloseOpenTasks();
        if (daysLater)
            _clock.Advance(TimeSpan.FromDays(3));
        SetLevel(DoNotRenew, null);
        await CheckAsync(DoNotRenew, null, ThirdRun);
        Outcome().Should().Be((int)IpFactCodes.OutcomeAbandoned, "the test's premise");
    }

    private void CloseOpenTasks()
    {
        foreach (var row in _world.Rows.Values.Where(r => MemberOf(r) is InstructionMember or DueMember or GraceMember))
            row[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Cancelled);
    }
}
