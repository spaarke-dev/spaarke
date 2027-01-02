using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064 (PeriodStanding; uac-r2 ruling): what W5's standing entry says about the period, over the scripted Dataverse,
/// on a first write and on a re-send, and the re-send's one-record check. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed partial class IpRenewalDecisionWriterTests
{
    private readonly List<QueryExpression> _recordSearches = [];
    private Exception? _recordSearchFault;

    /// <summary>The rows meeting every equality condition of a many-condition query, up to its page.</summary>
    internal static EntityCollection Matching(IEnumerable<Entity> rows, QueryExpression q)
    {
        static object? Value(Entity e, string column) => e.Attributes.TryGetValue(column, out var v)
            ? v switch { EntityReference r => r.Id, OptionSetValue o => o.Value, _ => v }
            : null;

        var found = rows.Where(e => q.Criteria.Conditions.All(c => c.Operator == ConditionOperator.Equal && Equals(Value(e, c.AttributeName), c.Values.Single())))
            .Take(q.TopCount ?? int.MaxValue)
            .ToList();
        return new EntityCollection(found);
    }

    /// <summary>Calls the standing entry twice: the first call, then the engine's re-send.</summary>
    private async Task<(IpRenewalWriteResult First, IpRenewalWriteResult ReSend)> StandingTwice() => (await Standing(), await Standing());

    private void CloseRight(string? reasonCode)
    {
        _rights[Right]["sprk_lifecycle"] = new OptionSetValue((int)IpStatusRules.ClosedLifecycle);
        if (reasonCode is null)
            return;
        var reason = new Entity("sprk_ipclosedreason_ref", Guid.NewGuid()) { ["sprk_code"] = reasonCode };
        _closedReasons[reason.Id] = reason;
        _rights[Right]["sprk_closedreasonid"] = new EntityReference("sprk_ipclosedreason_ref", reason.Id);
    }

    private void Stored(long? outcome = null, long? decision = null, long? actor = null, long? pipeline = null)
    {
        Set("sprk_outcome", outcome);
        Set("sprk_decision", decision);
        Set("sprk_decisionactor", actor);
        Set("sprk_pipeline", pipeline);

        void Set(string column, long? value)
        {
            if (value is { } v)
                Row[column] = new OptionSetValue((int)v);
        }
    }

    [Fact]
    public async Task APayAutoPeriod_IsOpen_OnTheFirstWriteAndTheReSend()
    {
        Instruct(_rights[Right], PayAuto);

        var (first, again) = await StandingTwice();

        (first.Outcome, first.PeriodStanding).Should().Be((IpRenewalWriteOutcome.Written, IpRenewalPeriodStanding.Open));
        (again.Outcome, again.PeriodStanding).Should().Be((IpRenewalWriteOutcome.AlreadyWritten, IpRenewalPeriodStanding.Open));
        _recordSearches.Should().BeEmpty("the record matters only for a standing do-not-renew");
    }

    [Fact]
    public async Task ADoNotRenewPeriod_IsStandingAbandoned_OnTheWrittenState_AndOnTheReSendFromItsOneRecord()
    {
        Instruct(_rights[Right], DoNotRenew);

        var first = await Standing();

        (first.Outcome, first.PeriodStanding).Should().Be((IpRenewalWriteOutcome.Written, IpRenewalPeriodStanding.StandingAbandoned));
        _recordSearches.Should().BeEmpty("the record was read back at its recomputed id");

        var again = await Standing();

        (again.Outcome, again.PeriodStanding).Should().Be((IpRenewalWriteOutcome.AlreadyWritten, IpRenewalPeriodStanding.StandingAbandoned));
        var search = _recordSearches.Should().ContainSingle().Subject;
        search.TopCount.Should().Be(IpRenewalDecisionWriter.StandingRecordPageSize);
        search.Criteria.Conditions.Select(c => c.AttributeName).Should().BeEquivalentTo(
            "sprk_regardingipright", "sprk_actioncode", "sprk_decidedon", "createdby");
    }

    /// <summary>When the one standing do-not-renew record among <paramref name="records"/> says it was decided.</summary>
    internal static DateTime DecidedOnOfTheRecordIn(Dictionary<Guid, Entity> records) => records.Values
        .Single(r => r.GetAttributeValue<string>("sprk_actioncode") == IpRenewalDecisionKey.StandingActionCodeOf(IpRenewalDecisionKey.DoNotRenew))
        .GetAttributeValue<DateTime>("sprk_decidedon");

    [Fact]
    public async Task ADoNotRenewPeriod_SaysWhenItWasDecided_AlikeWhenWritten_WhenReSentLater_AndWhenRead_AndNeverInTheLog()
    {
        Instruct(_rights[Right], DoNotRenew);
        _time.SetUtcNow(new DateTimeOffset(2026, 5, 3, 21, 14, 37, 640, TimeSpan.Zero));

        var written = await Standing();
        _time.Advance(TimeSpan.FromDays(3));
        var found = await Standing();
        var read = await ReadStanding();

        var moment = new DateTime(2026, 5, 3, 21, 14, 37, DateTimeKind.Utc);
        DecidedOnOfTheRecordIn(_records).Should().Be(moment, "the test's premise: the record is stored to the second");
        (written.Outcome, found.Outcome).Should().Be((IpRenewalWriteOutcome.Written, IpRenewalWriteOutcome.AlreadyWritten));
        foreach (var decidedOn in new[] { written.DecidedOn, found.DecidedOn, read.DecidedOn })
        {
            decidedOn.Should().Be(moment);
            decidedOn!.Value.Kind.Should().Be(DateTimeKind.Utc);
        }

        _log.Messages.Should().NotBeEmpty().And.NotContain(m => m.Contains("14:37"));
    }

    [Fact]
    public async Task ADecisionFinishedLater_SaysWhenItsRecordWasMade_NotWhenItsRowWasWritten()
    {
        Instruct(_rights[Right], DoNotRenew);
        _beforeApply = () => throw new TimeoutException("the process went away after the record");
        (await Standing()).DecidedOn.Should().BeNull("the period is not abandoned yet");
        var decided = DecidedOnOfTheRecordIn(_records);
        _beforeApply = null;
        _time.Advance(TimeSpan.FromDays(1));

        var resumed = await Standing();

        (resumed.Outcome, resumed.DecidedOn).Should().Be((IpRenewalWriteOutcome.Written, decided));
        _records.Should().ContainSingle();
    }

    [Fact]
    public async Task AStandingPayThatBecomesDoNotRenew_InTheSameSecond_SaysTheLaterMoment()
    {
        Instruct(_rights[Right], PayAuto);
        (await Standing()).DecidedOn.Should().BeNull("a decision to pay is not a period that stands abandoned");
        var paid = Row.GetAttributeValue<DateTime>("sprk_decidedon");
        Instruct(_rights[Right], DoNotRenew);

        var (first, again) = await StandingTwice();

        first.DecidedOn.Should().Be(paid.AddSeconds(1)).And.Be(DecidedOnOfTheRecordIn(_records));
        again.DecidedOn.Should().Be(first.DecidedOn);
    }

    [Fact]
    public async Task AStandingPayThatBecomesDoNotRenew_IsStandingAbandoned_AndItsReSendRebuildsTheIdFromTheRecordsPrior()
    {
        Instruct(_rights[Right], PayAuto);
        await Standing();
        Instruct(_rights[Right], DoNotRenew);

        var (first, again) = await StandingTwice();

        (first.Outcome, first.PeriodStanding).Should().Be((IpRenewalWriteOutcome.Written, IpRenewalPeriodStanding.StandingAbandoned));
        (again.Outcome, again.PeriodStanding).Should().Be((IpRenewalWriteOutcome.AlreadyWritten, IpRenewalPeriodStanding.StandingAbandoned));
    }

    /// <summary>A standing Pay whose payment is under way stays when the instruction becomes "do not renew": nothing is written, and the period stays open.</summary>
    [Theory]
    [InlineData(IpRenewalDecisionRules.PipelineReminderSent)]
    [InlineData(IpRenewalDecisionRules.PipelinePaidAwaitingReceipt)]
    [InlineData(987654321L)]
    [InlineData(null)]
    public async Task AStandingPayUnderWay_StaysWhenTheInstructionBecomesDoNotRenew(long? pipeline)
    {
        Instruct(_rights[Right], PayAuto);
        await Standing();
        if (pipeline is { } step)
            Row["sprk_pipeline"] = new OptionSetValue((int)step);
        else
            Row.Attributes.Remove("sprk_pipeline");
        Instruct(_rights[Right], DoNotRenew);
        var (writes, before, records) = (Writes, Copy(Row), _records.Count);

        var (first, again) = await StandingTwice();

        foreach (var answer in new[] { first, again })
        {
            (answer.Outcome, answer.Code, answer.PeriodStanding, answer.DecidedOn).Should()
                .Be((IpRenewalWriteOutcome.NotDecided, IpRenewalDecisionRules.StandingPayKeptCode, IpRenewalPeriodStanding.Open, null));
        }

        Parts(await ReadStanding()).Should().Be((IpRenewalPeriodStanding.Open, null, null));
        (Writes, _records.Count).Should().Be((writes, records));
        (Row.RowVersion, Row.Attributes).Should().BeEquivalentTo((before.RowVersion, before.Attributes));
        _log.Entries.Count(e => e.Level == LogLevel.Information && e.Message.Contains(IpRenewalDecisionRules.StandingPayKeptCode)).Should().Be(2, "one line for each message");
    }

    public static TheoryData<string> FinishedRows => new()
    {
        "paid", "paid by another channel", "not payable", "cancelled", "a person's Abandon", "pipeline Lapsed", "right Closed LAPSED",
    };

    [Theory]
    [MemberData(nameof(FinishedRows))]
    public async Task AFinishedPeriod_IsSettled_UnderEveryInstructionAndScope(string kind)
    {
        switch (kind)
        {
            case "paid": Stored(outcome: IpFactCodes.OutcomePaid); break;
            case "paid by another channel": Stored(outcome: IpFactCodes.OutcomePaidOtherChannel); break;
            case "not payable": Stored(outcome: IpRenewalDecisionRules.OutcomeNotPayable); break;
            case "cancelled": Stored(outcome: IpRenewalDecisionRules.OutcomeCancelled); break;
            case "a person's Abandon":
                Stored(IpFactCodes.OutcomeAbandoned, IpRenewalDecisionRules.DecisionAbandon, IpRenewalDecisionRules.ActorUser);
                break;
            case "pipeline Lapsed": Stored(pipeline: IpRenewalDecisionRules.PipelineLapsed); break;
            case "right Closed LAPSED": CloseRight("LAPSED"); break;
        }

        foreach (var (instruction, scope) in new (long?, long?)[]
                 {
                     (null, null), (PayAuto, null), (DoNotRenew, null), (Ask, null),
                     (PayAuto, IpFactCodes.RenewalScopeMonitorOnly), (DoNotRenew, IpFactCodes.RenewalScopeOff),
                 })
        {
            Instruct(_rights[Right], instruction, scope: scope);

            var (first, again) = await StandingTwice();

            first.PeriodStanding.Should().Be(IpRenewalPeriodStanding.Settled, "instruction {0}, scope {1}", instruction, scope);
            again.PeriodStanding.Should().Be(IpRenewalPeriodStanding.Settled);
        }

        _transactions.Should().BeEmpty();
    }

    public static TheoryData<string> OpenCases => new()
    {
        "no instruction", "ASK", "monitor only", "scope Off", "a person's Pay", "a person's Hold", "an Abandon with no actor",
        "inactive right", "a person-created row", "no row",
    };

    [Theory]
    [MemberData(nameof(OpenCases))]
    public async Task APeriodThatIsNeitherFinishedNorStandingAbandoned_IsOpen(string kind)
    {
        Instruct(_rights[Right], DoNotRenew);
        switch (kind)
        {
            case "no instruction": Instruct(_rights[Right], null); break;
            case "ASK": Instruct(_rights[Right], Ask); break;
            case "monitor only": Instruct(_rights[Right], DoNotRenew, scope: IpFactCodes.RenewalScopeMonitorOnly); break;
            case "scope Off": Instruct(_rights[Right], DoNotRenew, scope: IpFactCodes.RenewalScopeOff); break;
            case "a person's Pay": Stored(decision: IpRenewalDecisionRules.DecisionPay, actor: IpRenewalDecisionRules.ActorUser); break;
            case "a person's Hold":
                Stored(IpFactCodes.OutcomeOnHold, IpRenewalDecisionRules.DecisionHold, IpRenewalDecisionRules.ActorUser);
                break;
            case "an Abandon with no actor": Stored(IpFactCodes.OutcomeAbandoned, IpRenewalDecisionRules.DecisionAbandon); break;
            case "inactive right":
                Stored(outcome: IpFactCodes.OutcomePaid);
                _rights[Right]["statecode"] = new OptionSetValue(1);
                break;
            case "a person-created row":
                Stored(outcome: IpFactCodes.OutcomePaid);
                Row["createdby"] = new EntityReference("systemuser", Person);
                break;
            case "no row":
                _renewals.Clear();
                break;
        }

        var (first, again) = await StandingTwice();

        first.PeriodStanding.Should().Be(IpRenewalPeriodStanding.Open);
        again.PeriodStanding.Should().Be(IpRenewalPeriodStanding.Open);
    }

    [Theory]
    [InlineData("ASK")]
    [InlineData("PAY_AUTO")]
    [InlineData("monitor only")]
    [InlineData("scope Off")]
    public async Task AStandingAbandonWhoseInstructionChanged_IsOpen(string now)
    {
        Instruct(_rights[Right], DoNotRenew);
        await Standing();
        Instruct(_rights[Right], now == "ASK" ? Ask : now == "PAY_AUTO" ? PayAuto : DoNotRenew,
            scope: now == "monitor only" ? IpFactCodes.RenewalScopeMonitorOnly : now == "scope Off" ? IpFactCodes.RenewalScopeOff : null);

        (await Standing()).PeriodStanding.Should().Be(IpRenewalPeriodStanding.Open);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AClosedRightWhoseReasonCannotBeRead_IsOpen_AndStillBlocksTheDecision(bool namesAReasonThatIsNotThere)
    {
        CloseRight(null);
        if (namesAReasonThatIsNotThere)
            _rights[Right]["sprk_closedreasonid"] = new EntityReference("sprk_ipclosedreason_ref", Guid.NewGuid());
        Instruct(_rights[Right], DoNotRenew);

        var (first, again) = await StandingTwice();

        (first.Outcome, first.Code).Should().Be((IpRenewalWriteOutcome.NotDecided, IpRenewalDecisionRules.DecisionClosedCode));
        first.PeriodStanding.Should().Be(IpRenewalPeriodStanding.Open);
        again.PeriodStanding.Should().Be(IpRenewalPeriodStanding.Open);
        _transactions.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null, IpRenewalPeriodStanding.Open)]
    [InlineData("LAPSED", IpRenewalPeriodStanding.Settled)]
    [InlineData("EXPIRED", IpRenewalPeriodStanding.StandingAbandoned)]
    public async Task AStandingAbandonOnARightThatThenClosed_FollowsTheReasonRead(string? reason, object expected)
    {
        Instruct(_rights[Right], DoNotRenew);
        await Standing();
        CloseRight(reason);

        var again = await Standing();

        again.Outcome.Should().Be(IpRenewalWriteOutcome.AlreadyWritten);
        again.PeriodStanding.Should().Be((IpRenewalPeriodStanding)expected);
    }

    // =====================================================================================
    // The re-send's record check: exactly one intact record, written by the record writer
    // =====================================================================================

    private async Task<Entity> WrittenStandingAbandon()
    {
        Instruct(_rights[Right], DoNotRenew);
        await Standing();
        return _records.Values.Single();
    }

    /// <summary>A second record of the same decision and instant, keyed on another prior state of <paramref name="renewal"/>.</summary>
    private void AnotherRecord(Entity like, Guid renewal)
    {
        var id = IpRenewalDecisionKey.StandingRecordIdOf(renewal, IpRenewalDecisionRules.DecisionHold, null, IpRenewalDecisionKey.DoNotRenew);
        var other = Copy(like);
        other.Id = id;
        other["sprk_factsnapshot"] = FactsSnapshot(renewal, IpRenewalDecisionRules.DecisionHold, null);
        _records[id] = other;
    }

    [Fact]
    public async Task TwoIntactRecords_AreOpen()
    {
        var record = await WrittenStandingAbandon();
        AnotherRecord(record, Renewal);

        (await Standing()).PeriodStanding.Should().Be(IpRenewalPeriodStanding.Open);
    }

    [Fact]
    public async Task AnotherRenewalsRecordOfTheSameRightAndInstant_IsNotCounted()
    {
        var record = await WrittenStandingAbandon();
        AnotherRecord(record, IpRenewalRowId.RowIdOf(Right, null, 5));

        (await Standing()).PeriodStanding.Should().Be(IpRenewalPeriodStanding.StandingAbandoned);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("not written by the application")]
    [InlineData("written on behalf of a person")]
    [InlineData("changed by a person")]
    [InlineData("names a person")]
    [InlineData("another right")]
    [InlineData("another action code")]
    [InlineData("another instant")]
    [InlineData("facts that do not rebuild its id")]
    [InlineData("row without a decided-on")]
    public async Task NoIntactRecord_IsOpen(string broken)
    {
        var record = await WrittenStandingAbandon();
        switch (broken)
        {
            case "none": _records.Clear(); break;
            case "not written by the application": record["createdby"] = new EntityReference("systemuser", Person); break;
            case "written on behalf of a person": record["createdonbehalfby"] = new EntityReference("systemuser", Person); break;
            case "changed by a person": record["modifiedby"] = new EntityReference("systemuser", Person); break;
            case "names a person": record["sprk_confirmedby"] = new EntityReference("systemuser", Person); break;
            case "another right": record["sprk_regardingipright"] = new EntityReference("sprk_ipright", OtherRight); break;
            case "another action code": record["sprk_actioncode"] = IpRenewalDecisionKey.EngineActionCodeOf(IpRenewalDecisionKey.Abandon); break;
            case "another instant": record["sprk_decidedon"] = record.GetAttributeValue<DateTime>("sprk_decidedon").AddSeconds(1); break;
            case "facts that do not rebuild its id":
                record["sprk_factsnapshot"] = FactsSnapshot(Renewal, IpRenewalDecisionRules.DecisionPay, null);
                break;
            case "row without a decided-on": Row.Attributes.Remove("sprk_decidedon"); break;
        }

        var again = await Standing();

        (again.Outcome, again.PeriodStanding).Should().Be((IpRenewalWriteOutcome.AlreadyWritten, IpRenewalPeriodStanding.Open));
    }

    [Fact]
    public async Task AFullPageOfRecords_IsNotJudged_Open()
    {
        var record = await WrittenStandingAbandon();
        for (var period = 5; period < 4 + IpRenewalDecisionWriter.StandingRecordPageSize; period++)
            AnotherRecord(record, IpRenewalRowId.RowIdOf(Right, null, period));
        _records.Should().HaveCount(IpRenewalDecisionWriter.StandingRecordPageSize);

        (await Standing()).PeriodStanding.Should().Be(IpRenewalPeriodStanding.Open);
    }

    [Fact]
    public async Task ARecordTheBffChangedLast_StillCounts_AndIsUnavailableWhileTheBffCannotBeLookedUp()
    {
        var record = await WrittenStandingAbandon();
        record["modifiedby"] = new EntityReference("systemuser", Me);

        (await Standing()).PeriodStanding.Should().Be(IpRenewalPeriodStanding.StandingAbandoned);

        _bffLookUpFault = new TimeoutException("scripted");
        (await Standing()).Should().Be(new IpRenewalWriteResult(
            IpRenewalWriteOutcome.Unavailable, Renewal, IpRenewalDecisionRules.UnavailableCode, IpRenewalPeriodStanding.Open));
    }

    /// <summary>Who wrote a record is asked only of one that is about this decision.</summary>
    [Fact]
    public async Task AnotherRenewalsRecord_ThatCannotBeChecked_DoesNotMakeTheAnswerUnavailable()
    {
        var record = await WrittenStandingAbandon();
        AnotherRecord(record, IpRenewalRowId.RowIdOf(Right, null, 5));
        _records.Values.Single(r => r.Id != record.Id)["modifiedby"] = new EntityReference("systemuser", Me);
        _bffLookUpFault = new TimeoutException("scripted");

        (await Standing()).PeriodStanding.Should().Be(IpRenewalPeriodStanding.StandingAbandoned);
    }

    [Fact]
    public async Task AFaultInTheRecordQuery_IsUnavailable_Open()
    {
        await WrittenStandingAbandon();
        _recordSearchFault = new TimeoutException();

        var again = await Standing();

        again.Should().Be(new IpRenewalWriteResult(
            IpRenewalWriteOutcome.Unavailable, Renewal, IpRenewalDecisionRules.UnavailableCode, IpRenewalPeriodStanding.Open));
    }

    [Fact]
    public async Task APersonDecidingBetweenTheReadAndTheStandingWrite_IsJudgedOnTheRowReadAgain()
    {
        Instruct(_rights[Right], PayAuto);
        _beforeApply = () =>
        {
            _beforeApply = null;
            Stored(IpFactCodes.OutcomeAbandoned, IpRenewalDecisionRules.DecisionAbandon, IpRenewalDecisionRules.ActorUser);
            Row.RowVersion = IpRenewalPeriodWriterTests.NextVersion(Row.RowVersion);
        };

        var result = await Standing();

        (result.Outcome, result.PeriodStanding).Should().Be((IpRenewalWriteOutcome.NotDecided, IpRenewalPeriodStanding.Settled));
    }

    [Fact]
    public async Task TheClosureAndOutcomeEntries_AnswerOpen()
    {
        (await Decide(IpRenewalDecisionKey.Abandon, SecretReason)).PeriodStanding.Should().Be(IpRenewalPeriodStanding.Open);
    }
}
