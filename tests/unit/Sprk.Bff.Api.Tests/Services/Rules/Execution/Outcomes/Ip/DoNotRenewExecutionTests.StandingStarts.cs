using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation.Cycles;
using Sprk.Bff.Api.Services.Events;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Xunit;
using Checked = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckReaderWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405o: the standing decision of a period and its "do not pay" record, from end to end: the ticks of the real daily check, the job it starts, the planner, the
/// fact source, and IP's writers of the period and of its decision, over the same rows.
/// </summary>
public sealed partial class DoNotRenewExecutionTests
{
    [Theory(DisplayName = "405o: the instruction alone changes: the next day's check starts one pass, the period's row follows with one Task or more of today's plan, and the days after start nothing and show nobody the period")]
    [InlineData(Ask, null, DoNotRenew, null)]
    [InlineData(Ask, null, PayAuto, null)]
    [InlineData(PayAuto, null, DoNotRenew, null)]
    [InlineData(PayAuto, null, PayAuto, 3)]
    [InlineData(DoNotRenew, null, DoNotRenew, 3)]
    [InlineData(DoNotRenew, 3, DoNotRenew, null)]
    public async Task TheInstructionAlone(int first, int? firstFrom, int then, int? thenFrom)
    {
        var days = await EvaluatedAsync(first, firstFrom);
        await days.CheckAsync(0);
        days.Check.Submitted.Should().BeEmpty("the test's premise");
        Instruct(days.Facts, then, thenFrom);

        await days.CheckAsync(1);
        await days.SendTheOneAsync();

        (Outcome(), Decision()).Should().Be(thenFrom is not null ? (null, null) : then == PayAuto
            ? (null, (int?)IpRenewalDecisionRules.DecisionPay)
            : ((int?)IpFactCodes.OutcomeAbandoned, (int?)IpRenewalDecisionRules.DecisionAbandon));
        Members().Should().Contain(DueMember).And.OnlyHaveUniqueItems();
        EngineTaskRow.IsOpenWork(_world.Row(DueMember)).Should().BeTrue();
        await NothingOnTheDaysAfterAsync(days, from: 2);
    }

    /// <summary>IP takes a decision back only when the walk through the instructions ends at a level. Another code leaves it, and a person is asked.</summary>
    [Theory(DisplayName = "405o: the instruction alone changes and IP keeps the period's decision: one pass, which changes nothing, and from the next day on one finding with what the pass said, and no start")]
    [InlineData(PayAuto, Ask, null)]
    [InlineData(DoNotRenew, Ask, ExecutorCodes.PeriodAbandonmentKept)]
    [InlineData(DoNotRenew, PayAuto, ExecutorCodes.PeriodAbandonmentKept)]
    public async Task IpKeepsTheDecision(int first, int then, string? said)
    {
        var days = await EvaluatedAsync(first);
        Instruct(days.Facts, then);
        await days.CheckAsync(1);
        var decided = (Outcome(), Decision(), Members().ToList());

        await days.SendTheOneAsync(said is null ? RulesRunStatus.Completed : RulesRunStatus.CompletedWithDiagnostics);

        (Outcome(), Decision()).Should().Be((decided.Item1, decided.Item2));
        Members().Should().Equal(decided.Item3);
        for (var day = 2; day < 5; day++)
        {
            await days.CheckAsync(day);
            days.Check.Submitted.Should().BeEmpty($"it is day {day}");
            (await days.StartFindingsAsync()).Should().Equal((1, said ?? RenewalStartCodes.RunCompleted));
        }
    }

    [Theory(DisplayName = "405o: a period is abandoned while an open Task of it exists: the check starts nothing; the Task is closed: the next day's check starts one pass, the closed record is there, and the days after start nothing")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AbandonedWithoutItsRecord(bool ofAnotherVersion)
    {
        var days = await EvaluatedAsync(Ask);
        var work = _world.Row(DueMember);
        if (ofAnotherVersion)
            Rekey(work, anotherAction: false);
        Instruct(days.Facts, DoNotRenew);
        await days.CheckAsync(1);
        await days.SendTheOneAsync(ofAnotherVersion ? RulesRunStatus.CompletedWithDiagnostics : RulesRunStatus.Completed);
        (Outcome(), Members().Single()).Should().Be(((int?)IpFactCodes.OutcomeAbandoned, DueMember), "the test's premise");

        await days.CheckAsync(2);
        days.Check.Submitted.Should().BeEmpty();
        work[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Cancelled);
        await days.CheckAsync(3);
        (await days.FindingsAsync()).Should().Contain((RenewalOwnCodes.AbandonedWithoutRecord, 1));
        await days.SendTheOneAsync();

        _world.Rows.Values.Count(r => MemberOf(r) == RecordMember).Should().Be(1);
        EngineTaskRow.IsOpenWork(_world.Record()).Should().BeFalse();
        await NothingOnTheDaysAfterAsync(days, from: 4);
    }

    [Theory(DisplayName = "405o: the instruction changes and changes back, again and again: one pass for each change, each with a key of its own, and the period follows; the message of an earlier pass sent once more makes no run and writes nothing")]
    [InlineData(PayAuto)]
    [InlineData(DoNotRenew)]
    public async Task TheInstructionChangesBack(int instruction)
    {
        var days = await EvaluatedAsync(instruction, 1);
        var (held, none) = ((Outcome(), Decision()), ((int?)null, (int?)null));
        held.Should().NotBe(none, "the test's premise");
        var keys = new List<string>();
        JobContract? first = null;
        var day = 1;
        foreach (var from in new[] { 3, 1, 3, 1 })
        {
            Instruct(days.Facts, instruction, from);
            await days.CheckAsync(day++);
            var pass = days.Check.Submitted.Should().ContainSingle($"the instruction is from period {from} on, for time {keys.Count}").Subject;
            first ??= pass;
            keys.Add(RenewalReleaseTestData.PayloadOf(pass).PassKey!);
            await days.SendTheOneAsync(ended: null);
            (Outcome(), Decision()).Should().Be(from == 1 ? held : none);
        }

        keys.Should().OnlyHaveUniqueItems();
        keys.Select(k => RenewalCheckPassKey.TryParse(k)!).Select(k => (k.Fingerprint, k.Attempt))
            .Should().Equal((RenewalCheckPassKey.TryParse(keys[0])!.Fingerprint, 1), (RenewalCheckPassKey.TryParse(keys[1])!.Fingerprint, 1), (RenewalCheckPassKey.TryParse(keys[0])!.Fingerprint, 2), (RenewalCheckPassKey.TryParse(keys[1])!.Fingerprint, 2));

        var (rows, renewal, runs) = (_world.Rows.Values.Select(r => (r.Id, r.Attributes.ToList())).ToList(), _world.Renewal.Attributes.ToList(), days.RunCount);
        await days.SendAgainAsync(first!);

        days.RunCount.Should().Be(runs);
        _world.Renewal.Attributes.Should().BeEquivalentTo(renewal);
        _world.Rows.Should().HaveCount(rows.Count);
        foreach (var (id, attributes) in rows)
            _world.Rows[id].Attributes.Should().BeEquivalentTo(attributes);
        await NothingOnTheDaysAfterAsync(days, from: day);
    }

    [Fact(DisplayName = "405o: a closed item keeps the place of an abandoned period's record: nothing is started and no attempt is used, and a person is shown why on every day; the item is deleted, and the next day's pass makes the record")]
    public async Task AClosedItemKeepsThePlaceOfTheRecord()
    {
        var days = await EvaluatedAsync(Ask);
        Instruct(days.Facts, DoNotRenew);
        await days.CheckAsync(1);
        await days.SendTheOneAsync();
        var work = _world.Row(DueMember);
        ClosedItem(work);

        for (var day = 2; day < 6; day++)
        {
            await days.CheckAsync(day);
            days.Check.Submitted.Should().BeEmpty($"it is day {day}");
            (await days.WithoutRecordAsync()).Should().Equal(ExecutorCodes.HeldItemKeepsKey);
            (await days.FindingsAsync()).Should().NotContain(f => f.Code == RenewalOwnCodes.StartNeedsPerson);
        }

        _world.Rows.Remove(work.Id);
        days.Check.Stored.Table(EngineEventColumns.Table).Remove(work.Id);
        await days.CheckAsync(6);
        RenewalCheckPassKey.TryParse(RenewalReleaseTestData.PayloadOf(days.Check.Submitted.Should().ContainSingle().Subject).PassKey)!.Attempt.Should().Be(2);
        await days.SendTheOneAsync();

        Members().Should().Equal(RecordMember);
        await NothingOnTheDaysAfterAsync(days, from: 7);
    }

    /// <summary>The day after the abandonment what keeps the period's record from being made is there; then the instruction counts from a later period on, or not.</summary>
    [Theory(DisplayName = "405o: a row keeps an abandoned period's record from being made, or it can't be told whether one does: once the instruction takes the decision back one pass does so, and the days after start nothing; while the instruction stays nothing is started")]
    [InlineData("a closed item", true)]
    [InlineData("a closed item", false)]
    [InlineData("an open Task that was changed", true)]
    [InlineData("an open Task that was changed", false)]
    [InlineData("an open Task of another version", true)]
    [InlineData("an open Task of another version", false)]
    [InlineData("a Task with no status", true)]
    [InlineData("a Task with no status", false)]
    [InlineData("a changed Task that is closed", true)]
    [InlineData("a changed Task that is closed", false)]
    public async Task WhatKeepsTheRecordFromBeingMade_AndTheInstruction(string what, bool isTakenBack)
    {
        var days = await EvaluatedAsync(Ask);
        var work = _world.Row(DueMember);
        if (what != "a closed item")
            Rekey(work, anotherAction: false);
        Instruct(days.Facts, DoNotRenew);
        await days.CheckAsync(1);
        await days.SendTheOneAsync(what == "a closed item" ? RulesRunStatus.Completed : RulesRunStatus.CompletedWithDiagnostics);
        switch (what)
        {
            case "a closed item":
                ClosedItem(work);
                break;
            case "a Task with no status":
                work[EventStateColumns.StatusCode] = new OptionSetValue(99);
                break;
            case "an open Task that was changed":
                work[EngineEventColumns.BaseDate] = new DateTime(2020, 1, 1);
                break;
            case "a changed Task that is closed":
                work[EngineEventColumns.BaseDate] = new DateTime(2020, 1, 1);
                work[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Cancelled);
                break;
        }

        await days.CheckAsync(2);
        days.Check.Submitted.Should().BeEmpty();
        if (isTakenBack)
        {
            Instruct(days.Facts, DoNotRenew, 3);
            await days.CheckAsync(3);
            await days.SendTheOneAsync(ended: null);
        }

        (Outcome(), Decision()).Should().Be(isTakenBack ? (null, null) : ((int?)IpFactCodes.OutcomeAbandoned, (int?)IpRenewalDecisionRules.DecisionAbandon));
        for (var day = 4; day < 7; day++)
        {
            await days.CheckAsync(day);
            days.Check.Submitted.Should().BeEmpty($"it is day {day}");
        }
    }

    [Theory(DisplayName = "405o: the open work that kept an abandoned period's record from being made can't be told of any more: one finding for a person that says so, and no start")]
    [InlineData("no status")]
    [InlineData("changed and closed")]
    public async Task TheOpenWorkCannotBeTold(string what)
    {
        var days = await EvaluatedAsync(Ask);
        var work = _world.Row(DueMember);
        Rekey(work, anotherAction: false);
        Instruct(days.Facts, DoNotRenew);
        await days.CheckAsync(1);
        await days.SendTheOneAsync(RulesRunStatus.CompletedWithDiagnostics);
        if (what == "no status")
        {
            work[EventStateColumns.StatusCode] = new OptionSetValue(99);
        }
        else
        {
            work[EngineEventColumns.BaseDate] = new DateTime(2020, 1, 1);
            work[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Cancelled);
        }

        for (var day = 2; day < 4; day++)
        {
            await days.CheckAsync(day);
            days.Check.Submitted.Should().BeEmpty($"it is day {day}");
            (await days.StartFindingsAsync()).Should().Equal((1, RenewalStartCodes.OpenWorkNotTold));
            (await days.WithoutRecordAsync()).Should().BeEmpty("the period has one finding");
        }
    }

    [Fact(DisplayName = "405o: a payment under way while the instruction changes: one finding on two days, no start, and the row and its Tasks stay")]
    public async Task APaymentUnderWay()
    {
        var days = await EvaluatedAsync(PayAuto);
        _world.Renewal[IpRenewalDecisionRules.PipelineColumn] = new OptionSetValue((int)IpRenewalDecisionRules.PipelinePaidAwaitingReceipt);
        Instruct(days.Facts, DoNotRenew);
        var (rows, renewal) = (_world.Rows.Values.Select(r => (r.Id, r.Attributes.ToList())).ToList(), Held(_world.Renewal));
        static Dictionary<string, object> Held(Entity row) => row.Attributes.Where(a => a.Value is not null).ToDictionary(a => a.Key, a => a.Value);

        for (var day = 1; day < 3; day++)
        {
            await days.CheckAsync(day);
            (await days.StartFindingsAsync()).Should().Equal((1, RenewalStartCodes.StandingKept));
        }

        days.Check.Submitted.Should().BeEmpty();
        Held(_world.Renewal).Should().BeEquivalentTo(renewal);
        foreach (var (id, attributes) in rows)
            _world.Rows[id].Attributes.Should().BeEquivalentTo(attributes);
        _world.Rows.Should().HaveCount(rows.Count);

        var key = (await days.KeysAsync(1)).Single();
        await days.SendAsync(EvaluateActionJobHandler.CreateCheckPassJob(days.Action, Right, null, key, "corr-405o"), refusedWith: null, ended: null);

        _world.Rows.Keys.Should().BeEquivalentTo(rows.Select(r => r.Id), "the next plan, made under another instruction, has the same Tasks");
        foreach (var (id, attributes) in rows)
            _world.Rows[id].Attributes.Should().BeEquivalentTo(attributes);
    }

    [Theory(DisplayName = "405o: an abandonment that IP keeps because its last day to pay has passed, without its record, while the instruction says something else: one finding on each of two days, no start, and the row stays")]
    [InlineData(Ask)]
    [InlineData(PayAuto)]
    public async Task AKeptAbandonmentWithoutItsRecord(int then)
    {
        var days = await EvaluatedAsync(Ask);
        Instruct(days.Facts, DoNotRenew);
        await days.CheckAsync(1);
        await days.SendTheOneAsync();
        ClosedByAPerson(_world.Row(DueMember), EventStatusCode.Cancelled);
        _world.Renewal[IpRenewalPeriodWriter.GraceEndColumn] = days.Check.Clock.GetUtcNow().UtcDateTime.Date.AddDays(-10);
        Instruct(days.Facts, then);
        var renewal = _world.Renewal.Attributes.ToList();

        for (var day = 2; day < 4; day++)
        {
            await days.CheckAsync(day);
            (await days.FindingsAsync()).Should().Equal((RenewalOwnCodes.AbandonedWithoutRecord, 1));
            days.Check.Submitted.Should().BeEmpty();
        }

        _world.Renewal.Attributes.Should().BeEquivalentTo(renewal);
    }

    [Theory(DisplayName = "405o: the instruction changes while the check can start nothing, or together with the check's planner: the next pass that can start something finds that the last plan that was applied says another decision, and starts one pass")]
    [InlineData("no inputs stored, ReportOnly")]
    [InlineData("ReportOnly")]
    [InlineData("another planner")]
    [InlineData("nothing else")]
    public async Task AChangeSeenBeforeItCanBeStarted(string what)
    {
        var days = await EvaluatedAsync(PayAuto);
        if (what != "no inputs stored, ReportOnly")
            await days.CheckAsync(0);
        Store(null, null, null);
        _world.Renewal[IpRenewalDecisionRules.PipelineColumn] = null;
        Instruct(days.Facts, Ask);
        if (what == "another planner")
        {
            foreach (var row in days.Check.Table.Rows.Where(r => r.Contains(RenewalCheckColumns.FingerprintPlanner) && r[RenewalCheckColumns.FingerprintPlanner] is not null).ToList())
                days.Check.Table.Change(row.Id, Checked.App, (RenewalCheckColumns.FingerprintPlanner, RenewalInputsFingerprint.PlannerNumber - 1));
        }

        if (what.EndsWith("ReportOnly", StringComparison.Ordinal))
        {
            days.Check.Options.Mode = nameof(RenewalCheckMode.ReportOnly);
            for (var day = 1; day < 3; day++)
                await days.CheckAsync(day);
            days.Check.Submitted.Should().BeEmpty();
            days.Check.Options.Mode = nameof(RenewalCheckMode.Raise);
        }

        await days.CheckAsync(3);
        await days.SendTheOneAsync(ended: null);

        for (var day = 4; day < 6; day++)
        {
            await days.CheckAsync(day);
            days.Check.Submitted.Should().BeEmpty($"it is day {day}");
            (await days.StartFindingsAsync()).Should().BeEmpty();
        }
    }

    [Fact(DisplayName = "405o: a person decides between the day's check and its pass: the pass leaves the decision, and the days after start nothing")]
    public async Task APersonDecidesBeforeThePass()
    {
        var days = await EvaluatedAsync(Ask);
        Instruct(days.Facts, DoNotRenew);
        await days.CheckAsync(1);
        Store(outcome: null, IpRenewalDecisionRules.DecisionPay, IpRenewalDecisionRules.ActorUser);
        _world.Renewal[IpRenewalDecisionRules.DecidedOnColumn] = new DateTime(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc);

        await days.SendTheOneAsync();

        (Outcome(), Decision(), Choice(_world.Renewal, IpRenewalDecisionRules.DecisionActorColumn))
            .Should().Be((null, (int?)IpRenewalDecisionRules.DecisionPay, (int?)IpRenewalDecisionRules.ActorUser));
        Members().Should().Equal(DueMember);
        for (var day = 2; day < 4; day++)
        {
            await days.CheckAsync(day);
            days.Check.Submitted.Should().BeEmpty($"it is day {day}");
        }
    }

    [Fact(DisplayName = "405o: a Task of an abandoned period is opened again between the day's check and its pass: the pass makes no record beside it, and the days after start nothing; the Task is closed: the next day's pass makes the record")]
    public async Task OpenWorkComesBeforeThePass()
    {
        var days = await EvaluatedAsync(Ask);
        var work = _world.Row(DueMember);
        Instruct(days.Facts, DoNotRenew);
        await days.CheckAsync(1);
        await days.SendTheOneAsync();
        work[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Cancelled);
        await days.CheckAsync(2);
        days.Check.Submitted.Should().ContainSingle("the test's premise");
        work[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Open);

        await days.SendTheOneAsync();

        Members().Should().Equal(DueMember);
        for (var day = 3; day < 5; day++)
        {
            await days.CheckAsync(day);
            days.Check.Submitted.Should().BeEmpty($"it is day {day}");
        }

        work[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Cancelled);
        await days.CheckAsync(5);
        await days.SendTheOneAsync();
        _world.Rows.Values.Count(r => MemberOf(r) == RecordMember).Should().Be(1);
        await NothingOnTheDaysAfterAsync(days, from: 6);
    }

    [Theory(DisplayName = "405o: the decision of an instruction is withheld while the right's family is not known, with the period and its Tasks there: one finding about the family and no start; once the family is known one pass writes the decision")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FromTheWithheldDecisionToTheWrittenOne(bool named)
    {
        var days = await EvaluatedAsync(Ask);
        Instruct(days.Facts, DoNotRenew);
        await days.CheckAsync(1);
        var pass = days.Check.Submitted.Should().ContainSingle().Subject;
        days.Check.Submitted.Clear();
        days.SetFamily(named, found: !named);
        await days.SendAsync(pass, named ? EvaluateActionJobHandler.FamilyUnreadableCode : IpRenewalPeriodRules.FamilyUnknownCode);
        (Outcome(), Decision(), Members().Single()).Should().Be((null, null, DueMember), "the decision is withheld");

        for (var day = 2; day < 4; day++)
        {
            await days.CheckAsync(day);
            (await days.FindingsAsync()).Should().ContainSingle(f => f.Code == RenewalOwnCodes.RightFamilyUnknown).And.NotContain(f => f.Code == RenewalOwnCodes.StartNeedsPerson);
            days.Check.Submitted.Should().BeEmpty($"it is day {day}");
        }

        days.SetFamily(named: true, found: true);
        await days.CheckAsync(4);
        RenewalReleaseTestData.PayloadOf(days.Check.Submitted.Should().ContainSingle().Subject).PassKey.Should().Be(RenewalReleaseTestData.PayloadOf(pass).PassKey, "it is not counted");
        await days.SendTheOneAsync();

        (Outcome(), Decision()).Should().Be(((int?)IpFactCodes.OutcomeAbandoned, (int?)IpRenewalDecisionRules.DecisionAbandon));
        await NothingOnTheDaysAfterAsync(days, from: 5);
    }

    /// <summary>The grant's own evaluation has run under <paramref name="instruction"/>.</summary>
    private async Task<FamilyDays> EvaluatedAsync(int instruction, int? from = null)
    {
        var days = await FamilyDays.CreateAsync(this, doNotRenew: false);
        Instruct(days.Facts, instruction, from);
        await days.SendAsync(EvaluateActionJobHandler.CreateJob(new EvaluateActionPayload(days.Action, Right), "corr-405o"), refusedWith: null);
        _world.Renewals.Should().Be(1, "the test's premise");
        return days;
    }

    /// <summary>The right's own instruction, or, with <paramref name="from"/>, its parent's from that period on.</summary>
    private void Instruct(IpFacts facts, int instruction, int? from)
    {
        if (from is null)
        {
            Instruct(facts, instruction);
            return;
        }

        _world.SetParentInstruction(instruction, from);
        facts.Follow(_world);
    }

    private async Task NothingOnTheDaysAfterAsync(FamilyDays days, int from)
    {
        var rows = _world.Rows.Values.Select(r => (r.Id, r.Attributes.ToList())).ToList();
        for (var day = from; day < from + 2; day++)
        {
            await days.CheckAsync(day);
            days.Check.Submitted.Should().BeEmpty($"it is day {day}");
            (await days.FindingsAsync()).Should().NotContain(f => f.Code == RenewalOwnCodes.StartNeedsPerson || f.Code == RenewalOwnCodes.AbandonedWithoutRecord);
        }

        _world.Rows.Should().HaveCount(rows.Count);
        foreach (var (id, attributes) in rows)
            _world.Rows[id].Attributes.Should().BeEquivalentTo(attributes);
    }
}
