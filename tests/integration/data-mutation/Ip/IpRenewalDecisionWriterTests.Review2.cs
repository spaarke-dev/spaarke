using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064a, uac-r2 review 2 (concurrent writes, resuming, data): F1 (a record of an attempt that never reached the
/// row is never reused for a later transition), F4 (a retried closure is AlreadyWritten against the value Dataverse stored, to the second),
/// the lease renewed before each write (lease_lost), a fault after the record counted, and the one version-mismatch detector.
/// KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed partial class IpRenewalDecisionWriterTests
{
    // =====================================================================================
    // F1: the key names the transition (uac-r2's probe, must fire)
    // =====================================================================================

    [Fact]
    public async Task F1_AnAbortedDoNotRenewRecord_IsNotReused_WhenDoNotRenewComesBackAfterAPay_TheNewRecordCarriesTheCurrentDates()
    {
        // 1. DO_NOT_RENEW: the record is written, the row write faults.
        Instruct(_rights[Right], DoNotRenew);
        _beforeApply = () => throw new TimeoutException("the row write faulted after the record");
        (await Standing()).Outcome.Should().Be(IpRenewalWriteOutcome.Unavailable);
        var aborted = StandingRecordOf(IpRenewalDecisionKey.DoNotRenew);
        _records.Should().ContainKey(aborted);
        _beforeApply = null;

        // 2. The instruction becomes PAY_AUTO; the retry writes Pay.
        Instruct(_rights[Right], PayAuto);
        _time.Advance(TimeSpan.FromDays(1));
        (await Standing()).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionPay);
        var payOn = Row.GetAttributeValue<DateTime>("sprk_decidedon");

        // 3. W3 moves the dates; the instruction goes back to DO_NOT_RENEW. Pay -> Abandon is forward, so it is written: with a NEW record.
        Row["sprk_duedate"] = new DateTime(2026, 7, 1);
        Row["sprk_graceperiodend"] = new DateTime(2027, 1, 1);
        Instruct(_rights[Right], DoNotRenew);
        _time.Advance(TimeSpan.FromDays(1));
        var expected = IpRenewalDecisionKey.StandingRecordIdOf(Renewal, IpRenewalDecisionRules.DecisionPay, payOn, IpRenewalDecisionKey.DoNotRenew);

        (await Standing()).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        expected.Should().NotBe(aborted);
        _records.Should().ContainKey(expected);
        _standingRecords.Creates.Should().Be(3, "the aborted DO_NOT_RENEW, the Pay, and a fresh DO_NOT_RENEW: the aborted one is not reused");
        var last = _standingRecords.Requests[^1];
        last.DueDate.Should().Be(new DateOnly(2026, 7, 1), "the record states the dates as decided now");
        last.GraceEnd.Should().Be(new DateOnly(2027, 1, 1));
        last.PriorDecision.Should().Be(IpRenewalDecisionRules.DecisionPay);
        last.PriorDecidedOn.Should().Be(payOn);
        Option(Row, "sprk_outcome").Should().Be(IpFactCodes.OutcomeAbandoned);
    }

    [Fact]
    public async Task F4_AClosureRace_AGenuineRecordKeyedBeforeTheRowMoved_IsUnavailableChanged_SoTheEngineReKeys()
    {
        var staleId = EngineRecord(IpRenewalDecisionKey.Pay); // the engine read the row undecided and keyed its record
        await Decide(IpRenewalDecisionKey.Hold);               // the row moves on before W5 takes the lease

        var result = await Decide(IpRenewalDecisionKey.Pay, recordId: staleId, at: At.AddDays(1));

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, Renewal, IpRenewalDecisionRules.ChangedCode, IpRenewalPeriodStanding.Open),
            "retryable: the engine re-reads the row and keys the Pay on the Hold it follows");
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionHold);

        // Re-keyed on the row as it now stands, the same Pay is written.
        (await Decide(IpRenewalDecisionKey.Pay, at: At.AddDays(1))).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
    }

    [Theory]
    [InlineData("no transition facts")]
    [InlineData("facts naming another transition")]
    [InlineData("another renewal's record")]
    [InlineData("created by a person")]
    public async Task F4_ARecordAtAStaleIdThatFailsTheFactsCheck_StaysDecisionRecordInvalid(string variant)
    {
        var other = IpRenewalRowId.RowIdOf(Right, null, 3);
        var staleId = variant switch
        {
            "no transition facts" => EngineRecord(IpRenewalDecisionKey.Pay, change: r => r.Attributes.Remove("sprk_factsnapshot")),
            "facts naming another transition" => EngineRecord(IpRenewalDecisionKey.Pay,
                change: r => r["sprk_factsnapshot"] = FactsSnapshot(Renewal, IpRenewalDecisionRules.DecisionHold, At.UtcDateTime)),
            "another renewal's record" => EngineRecord(IpRenewalDecisionKey.Pay, other),
            _ => EngineRecord(IpRenewalDecisionKey.Pay, change: r => r["createdby"] = new EntityReference("systemuser", Person)),
        };
        await Decide(IpRenewalDecisionKey.Hold);

        var result = await Decide(IpRenewalDecisionKey.Pay, recordId: staleId, at: At.AddDays(1));

        result.Code.Should().Be(IpRenewalDecisionRules.DecisionRecordInvalidCode);
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionHold);
    }

    [Fact]
    public async Task ARepeat_FromAnotherRenewalsRecord_IsNotAlreadyWritten()
    {
        // uac-r2's probe: the row holds this Pay at this second, and the payload names a genuine Pay record of ANOTHER renewal of the right.
        var other = IpRenewalRowId.RowIdOf(Right, null, 3);
        var othersRecord = EngineRecord(IpRenewalDecisionKey.Pay, other);
        Row["sprk_decision"] = new OptionSetValue((int)IpRenewalDecisionRules.DecisionPay);
        Row["sprk_decisionactor"] = new OptionSetValue((int)IpRenewalDecisionRules.ActorUser);
        Row["sprk_decidedbyid"] = new EntityReference("systemuser", Decider);
        Row["sprk_decidedon"] = IpRenewalDecisionKey.ToStoredSecond(At.UtcDateTime);

        var result = await Decide(IpRenewalDecisionKey.Pay, recordId: othersRecord);

        result.Code.Should().Be(IpRenewalDecisionRules.DecisionRecordInvalidCode, "its facts rebuild another renewal's id");
        _transactions.Should().BeEmpty();
    }

    // =====================================================================================
    // K: one instant for the record and the row (uac-r2 check of 5785d7d1fd)
    // =====================================================================================

    [Fact]
    public async Task OneInstant_TheRowsDecidedOn_IsTheRecords()
    {
        Instruct(_rights[Right], DoNotRenew);
        _time.Advance(TimeSpan.FromMilliseconds(700));

        (await Standing()).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        var recordOn = _records[StandingRecordOf(IpRenewalDecisionKey.DoNotRenew)].GetAttributeValue<DateTime>("sprk_decidedon");
        Row.GetAttributeValue<DateTime>("sprk_decidedon").Should().Be(recordOn);
        _standingRecords.Requests[0].DecidedOn.UtcDateTime.Should().Be(recordOn, "the record is asked for the same, already stored, instant");
    }

    [Fact]
    public async Task OneInstant_OnAResume_TheRowTakesTheExistingRecordsDecidedOn_NotTheClockOfTheResume()
    {
        Instruct(_rights[Right], DoNotRenew);
        _beforeApply = () => throw new TimeoutException("the row write faulted after the record");
        (await Standing()).Outcome.Should().Be(IpRenewalWriteOutcome.Unavailable);
        var recordOn = _records[StandingRecordOf(IpRenewalDecisionKey.DoNotRenew)].GetAttributeValue<DateTime>("sprk_decidedon");
        _beforeApply = null;
        _time.Advance(TimeSpan.FromHours(5));

        (await Standing()).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        _standingRecords.Creates.Should().Be(1);
        Row.GetAttributeValue<DateTime>("sprk_decidedon").Should().Be(recordOn, "064f pairs the record and the row on equal decided-on");
    }

    [Fact]
    public async Task AStandingRecordWithNoDecidedOn_IsRefused_AndCounted()
    {
        Instruct(_rights[Right], DoNotRenew);
        var id = StandingRecordOf(IpRenewalDecisionKey.DoNotRenew);
        _records[id] = StandingRecords.RecordFor(id, Right, IpRenewalDecisionKey.DoNotRenew, RecordWriter); // no sprk_decidedon

        (await Standing()).Code.Should().Be(IpRenewalDecisionRules.DecisionRecordInvalidCode);
        _transactions.Should().BeEmpty();
        _log.Entries.Should().Contain(e => e.Message.Contains(IpRenewalDecisionRules.StandingRecordUnappliedCode));
    }

    // =====================================================================================
    // F4: decided-on to the second
    // =====================================================================================

    [Fact]
    public async Task F4_ARetriedClosure_WithASubSecondTime_IsAlreadyWritten_NotDecisionOrder()
    {
        var at = At.AddMilliseconds(250);
        var id = EngineRecord(IpRenewalDecisionKey.Pay);

        (await Decide(IpRenewalDecisionKey.Pay, recordId: id, at: at)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        Row.GetAttributeValue<DateTime>("sprk_decidedon").Should().Be(IpRenewalDecisionKey.ToStoredSecond(at.UtcDateTime));
        _transactions[0][0].As<Microsoft.Xrm.Sdk.Messages.UpdateRequest>().Target.GetAttributeValue<DateTime>("sprk_decidedon")
            .Should().Be(IpRenewalDecisionKey.ToStoredSecond(at.UtcDateTime), "W5 writes the value Dataverse will keep");

        var retry = await Decide(IpRenewalDecisionKey.Pay, recordId: id, at: at);

        retry.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.AlreadyWritten, Renewal, IpRenewalDecisionRules.AlreadyWrittenCode, IpRenewalPeriodStanding.Open));
        _transactions.Should().ContainSingle();
    }

    [Fact]
    public async Task F4_AStoredTruncatedValue_MatchesTheEnginesSubSecondTime()
    {
        var at = At.AddMilliseconds(999);
        var id = EngineRecord(IpRenewalDecisionKey.Pay); // keyed on the undecided row the engine read
        Row["sprk_decision"] = new OptionSetValue((int)IpRenewalDecisionRules.DecisionPay);
        Row["sprk_decisionactor"] = new OptionSetValue((int)IpRenewalDecisionRules.ActorUser);
        Row["sprk_decidedbyid"] = new EntityReference("systemuser", Decider);
        Row["sprk_decidedon"] = DateTime.SpecifyKind(IpRenewalDecisionKey.ToStoredSecond(at.UtcDateTime), DateTimeKind.Utc);

        var result = await Writer().RecordClosureDecisionAsync(
            IpRenewalDecisionInput.ForClosure(Renewal, IpRenewalDecisionKey.Pay, id, null, at), CancellationToken.None);

        result.Code.Should().Be(IpRenewalDecisionRules.AlreadyWrittenCode);
        _transactions.Should().BeEmpty();
    }

    [Theory]
    [InlineData("no record at the payload's id", IpRenewalDecisionRules.DecisionRecordInvalidCode)]
    [InlineData("a record naming another person", IpRenewalDecisionRules.ChangedCode)] // genuine, keyed before the row moved: re-key (F4 race)
    [InlineData("a record of another right", IpRenewalDecisionRules.DecisionRecordInvalidCode)]
    public async Task F4_ARepeatIsAlreadyWritten_OnlyWithItsOwnRecord(string variant, string expected)
    {
        var id = variant switch
        {
            "no record at the payload's id" => Guid.NewGuid(),
            "a record naming another person" => EngineRecord(IpRenewalDecisionKey.Pay,
                change: r => r["sprk_confirmedby"] = new EntityReference("systemuser", Person)),
            _ => EngineRecord(IpRenewalDecisionKey.Pay,
                change: r => r[IpRenewalDecisionWriter.RecordRightColumn] = new EntityReference("sprk_ipright", Guid.NewGuid())),
        };
        Row["sprk_decision"] = new OptionSetValue((int)IpRenewalDecisionRules.DecisionPay);
        Row["sprk_decisionactor"] = new OptionSetValue((int)IpRenewalDecisionRules.ActorUser);
        Row["sprk_decidedbyid"] = new EntityReference("systemuser", Decider);
        Row["sprk_decidedon"] = IpRenewalDecisionKey.ToStoredSecond(At.UtcDateTime);

        var result = await Decide(IpRenewalDecisionKey.Pay, recordId: id);

        result.Code.Should().Be(expected);
        _transactions.Should().BeEmpty();
    }

    // =====================================================================================
    // K: the lease is renewed before each write
    // =====================================================================================

    [Fact]
    public async Task TheLeaseLostBeforeTheRecord_IsLeaseLost_NoRecord_NoRow()
    {
        Instruct(_rights[Right], DoNotRenew);
        _lease.LoseOnRenew = 1;

        (await Standing()).Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, Renewal, IpRenewalDecisionRules.LeaseLostCode, IpRenewalPeriodStanding.Open));
        _standingRecords.Requests.Should().BeEmpty();
        _transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task TheLeaseLostBeforeTheRow_IsLeaseLost_TheRecordIsCounted_AndTheNextTriggerFinishes()
    {
        Instruct(_rights[Right], DoNotRenew);
        _lease.LoseOnRenew = 2;

        (await Standing()).Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, Renewal, IpRenewalDecisionRules.LeaseLostCode, IpRenewalPeriodStanding.Open));
        _records.Should().ContainKey(StandingRecordOf(IpRenewalDecisionKey.DoNotRenew));
        _transactions.Should().BeEmpty();
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains(IpRenewalDecisionRules.StandingRecordUnappliedCode)
                                           && e.Message.Contains(IpRenewalDecisionRules.LeaseLostCode));

        _lease.LoseOnRenew = null;
        (await Standing()).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        _standingRecords.Creates.Should().Be(1);
    }

    [Fact]
    public async Task TheLeaseLostBeforeAClosureWrite_IsLeaseLost_AndNothingIsWritten()
    {
        _lease.LoseOnRenew = 1;

        (await Decide(IpRenewalDecisionKey.Pay)).Code.Should().Be(IpRenewalDecisionRules.LeaseLostCode);
        _transactions.Should().BeEmpty();
    }

    // =====================================================================================
    // K: a fault after the record write is counted
    // =====================================================================================

    [Fact]
    public async Task AFaultReadingBackTheRecord_IsUnavailable_AndTheRecordIsCounted()
    {
        Instruct(_rights[Right], DoNotRenew);
        _identityFault = new TimeoutException("the identity lookup timed out");
        var counted = new List<string>();
        using var listener = Listen(counted);

        var result = await Standing();

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, Renewal, IpRenewalDecisionRules.UnavailableCode, IpRenewalPeriodStanding.Open));
        var recordId = StandingRecordOf(IpRenewalDecisionKey.DoNotRenew);
        _records.Should().ContainKey(recordId);
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains(IpRenewalDecisionRules.StandingRecordUnappliedCode)
                                           && e.Message.Contains(recordId.ToString()));
        counted.Should().Contain(IpRenewalDecisionRules.UnavailableCode);
    }

    // =====================================================================================
    // K: one version-mismatch detector, over the production failure shape
    // =====================================================================================

    [Fact]
    public void TheMismatch_IsDetectedInTheProductionTransactionShape_IncludingAnInnerFaultOnly()
    {
        var requests = new List<OrganizationRequest> { new Microsoft.Xrm.Sdk.Messages.UpdateRequest { Target = new Entity("x", Guid.NewGuid()) } };

        var mapped = IpRenewalPeriodWriterTests.VersionMismatch(requests, 0);

        mapped.Should().BeOfType<Spaarke.Dataverse.DataverseTransactionException>();
        mapped.Message.Should().NotContain("0x80060882", "the code is only in the inner fault");
        DataverseConcurrencyFault.IsVersionMismatch(mapped).Should().BeTrue();
        DataverseConcurrencyFault.IsVersionMismatch(new TimeoutException("x")).Should().BeFalse();
    }
}
