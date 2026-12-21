using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064g-1 (owner D-21a, 2026-12-21; uac-r2 ruling on 064g's shape and its confirmation of the split): a period's
/// decision changes between Pay, Hold and Abandon in any direction until the outcome is Paid or the right has lapsed, each change with its own
/// Decision Record at a strictly increasing decided-on. No stage moves in 064g-1. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed partial class IpRenewalDecisionWriterTests
{
    private static readonly Guid LapsedReason = Guid.Parse("92738fec-36f3-f111-a5ed-7ced8dda31f8");
    private static readonly Guid OtherReason = Guid.Parse("06400000-0000-4000-8000-0000000000c9");

    private DateTime DecidedOn => Row.GetAttributeValue<DateTime>("sprk_decidedon");

    // =====================================================================================
    // The strictly increasing stamp (uac-r2 must-fire)
    // =====================================================================================

    [Fact]
    public async Task PayHoldPayHold_WithinOneSecond_GivesADistinctRecordForEachChange_AtStrictlyLaterInstants()
    {
        var times = new[] { At, At.AddMilliseconds(100), At.AddMilliseconds(200), At.AddMilliseconds(300) };
        var decisions = new[] { IpRenewalDecisionKey.Pay, IpRenewalDecisionKey.Hold, IpRenewalDecisionKey.Pay, IpRenewalDecisionKey.Hold };
        var ids = new List<Guid>();
        var stamps = new List<DateTime>();

        for (var i = 0; i < decisions.Length; i++)
        {
            var id = EngineRecord(decisions[i], at: times[i]);
            (await Decide(decisions[i], recordId: id, at: times[i])).Outcome.Should().Be(IpRenewalWriteOutcome.Written, $"change {i + 1}");
            ids.Add(id);
            stamps.Add(DecidedOn);
            _records[id].GetAttributeValue<DateTime>("sprk_decidedon").Should().Be(DecidedOn, "the record and the row share one instant");
        }

        ids.Should().OnlyHaveUniqueItems("each change is keyed on the row's prior decision AND its stamp, so the 4th Hold is not the 2nd's record");
        stamps.Should().Equal(At.UtcDateTime, At.UtcDateTime.AddSeconds(1), At.UtcDateTime.AddSeconds(2), At.UtcDateTime.AddSeconds(3));
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionHold);
        _transactions.Should().HaveCount(4);
    }

    [Fact]
    public void NextDecidedOn_IsNowToTheSecond_OrThePriorPlusOneSecond()
    {
        var now = new DateTime(2026, 5, 2, 9, 30, 0, 400, DateTimeKind.Utc);
        var second = new DateTime(2026, 5, 2, 9, 30, 0, DateTimeKind.Utc);

        IpRenewalDecisionKey.NextDecidedOn(now, null).Should().Be(second);
        IpRenewalDecisionKey.NextDecidedOn(now, second.AddSeconds(-1)).Should().Be(second, "now is later");
        IpRenewalDecisionKey.NextDecidedOn(now, second).Should().Be(second.AddSeconds(1), "equal is not later");
        IpRenewalDecisionKey.NextDecidedOn(now, second.AddMinutes(5)).Should().Be(second.AddMinutes(5).AddSeconds(1), "a prior in the future");
        IpRenewalDecisionKey.NextDecidedOn(now, second.AddMilliseconds(900)).Should().Be(second.AddSeconds(1), "the prior as stored, to the second");
        IpRenewalDecisionKey.NextDecidedOn(now, null).Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public async Task ARecordNotStampedAtTheInstantW5Recomputes_IsUnavailableChanged_AndNothingIsWritten()
    {
        await Decide(IpRenewalDecisionKey.Pay);
        // Keyed on the row as it stands (prior PAY at At), but stamped At: not strictly later. Made from another row state.
        var id = EngineRecord(IpRenewalDecisionKey.Hold, change: r => r["sprk_decidedon"] = At.UtcDateTime);

        var result = await Decide(IpRenewalDecisionKey.Hold, recordId: id);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, Renewal, IpRenewalDecisionRules.ChangedCode));
        _transactions.Should().ContainSingle("only the Pay");
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionPay);
    }

    [Fact]
    public async Task ARetriedClosure_WhoseInstantWasBumped_IsAlreadyWritten_ByTheRecordsDecidedOn()
    {
        await Decide(IpRenewalDecisionKey.Pay);
        var hold = EngineRecord(IpRenewalDecisionKey.Hold); // stamped At + 1 s: the row's Pay is at At
        (await Decide(IpRenewalDecisionKey.Hold, recordId: hold)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        DecidedOn.Should().Be(At.UtcDateTime.AddSeconds(1));

        var retry = await Decide(IpRenewalDecisionKey.Hold, recordId: hold);

        retry.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.AlreadyWritten, Renewal, IpRenewalDecisionRules.AlreadyWrittenCode),
            "the repeat compares the row with the record's decided-on, not the payload's time");
        _transactions.Should().HaveCount(2);
    }

    [Fact]
    public async Task TheStandingPath_StampsStrictlyAfterTheRow_SoAChangedInstructionInTheSameSecondHasItsOwnRecord()
    {
        Instruct(_rights[Right], PayAuto);
        (await Standing()).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        var payOn = DecidedOn;

        Instruct(_rights[Right], DoNotRenew); // the clock has not moved
        (await Standing()).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        DecidedOn.Should().Be(payOn.AddSeconds(1));
        _records.Should().ContainKey(IpRenewalDecisionKey.StandingRecordIdOf(Renewal, IpRenewalDecisionRules.DecisionPay, payOn, IpRenewalDecisionKey.DoNotRenew));
        _standingRecords.Creates.Should().Be(2);
    }

    // =====================================================================================
    // D-21a: any direction, until Paid or Lapsed
    // =====================================================================================

    public static TheoryData<string, string> Changes => new()
    {
        { IpRenewalDecisionKey.Pay, IpRenewalDecisionKey.Hold },
        { IpRenewalDecisionKey.Pay, IpRenewalDecisionKey.Abandon },
        { IpRenewalDecisionKey.Hold, IpRenewalDecisionKey.Pay },
        { IpRenewalDecisionKey.Hold, IpRenewalDecisionKey.Abandon },
        { IpRenewalDecisionKey.Abandon, IpRenewalDecisionKey.Pay },
        { IpRenewalDecisionKey.Abandon, IpRenewalDecisionKey.Hold },
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task EveryChange_IsWritten_WithItsOwnRecord(string from, string to)
    {
        await Decide(from, from == IpRenewalDecisionKey.Abandon ? SecretReason : null);

        var result = await Decide(to, to == IpRenewalDecisionKey.Abandon ? SecretReason : null, at: At.AddHours(1));

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        Option(Row, "sprk_decision").Should().Be(to switch
        {
            IpRenewalDecisionKey.Pay => IpRenewalDecisionRules.DecisionPay,
            IpRenewalDecisionKey.Hold => IpRenewalDecisionRules.DecisionHold,
            _ => IpRenewalDecisionRules.DecisionAbandon,
        });
        _records.Should().HaveCount(2);
        long? expectedOutcome = to switch
        {
            IpRenewalDecisionKey.Pay => null,
            IpRenewalDecisionKey.Hold => IpFactCodes.OutcomeOnHold,
            _ => IpFactCodes.OutcomeAbandoned,
        };
        Option(Row, "sprk_outcome").Should().Be(expectedOutcome);
        long? expectedPipeline = to switch
        {
            IpRenewalDecisionKey.Pay => IpRenewalDecisionRules.PipelineInstructedToPay,
            IpRenewalDecisionKey.Hold => null, // leaving Pay or Abandon: the undecided open period's pipeline, which is none
            _ => IpRenewalDecisionRules.PipelineAbandoned,
        };
        Option(Row, "sprk_pipeline").Should().Be(expectedPipeline);
    }

    [Fact]
    public async Task AHoldFromUndecided_LeavesThePipelineUntouched()
    {
        Row["sprk_pipeline"] = new OptionSetValue(100000001); // Reminder sent

        await Decide(IpRenewalDecisionKey.Hold);

        Option(Row, "sprk_pipeline").Should().Be(100000001);
    }

    public static TheoryData<string> ClosedRows => new()
    {
        "outcome Paid", "outcome Paid by another channel", "outcome Cancelled", "pipeline Lapsed", "right Closed, reason LAPSED",
        "right Closed, reason unreadable", "right Closed, no reason",
    };

    [Theory]
    [MemberData(nameof(ClosedRows))]
    public async Task APaidOrLapsedPeriod_IsDecisionClosed_ForEveryDecision_AndNothingIsWritten(string closed)
    {
        switch (closed)
        {
            case "outcome Paid": Row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomePaid); break;
            case "outcome Paid by another channel": Row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomePaidOtherChannel); break;
            case "outcome Cancelled": Row["sprk_outcome"] = new OptionSetValue(100000004); break;
            case "pipeline Lapsed": Row["sprk_pipeline"] = new OptionSetValue((int)IpRenewalDecisionRules.PipelineLapsed); break;
            case "right Closed, reason LAPSED": CloseRight(LapsedReason, IpRenewalDecisionWriter.LapsedClosedReasonCode); break;
            case "right Closed, reason unreadable": CloseRight(Guid.NewGuid(), code: null); break;
            case "right Closed, no reason": CloseRight(null, code: null); break;
        }

        foreach (var decision in IpRenewalDecisionKey.UserDecisions)
        {
            (await Decide(decision, decision == IpRenewalDecisionKey.Abandon ? SecretReason : null)).Should()
                .Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, Renewal, IpRenewalDecisionRules.DecisionClosedCode), decision);
        }

        _transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task ARightClosedForAnotherReason_DoesNotCloseTheDecision()
    {
        CloseRight(OtherReason, "ABANDONED");

        (await Decide(IpRenewalDecisionKey.Pay)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
    }

    [Fact]
    public async Task LeavingAbandon_NeverClearsPaid_APaidRowIsDecisionClosedBeforeAnyOutcomeWrite()
    {
        // uac-r2 (064g-1 split) pin: a row whose decision is still Abandon but whose outcome is Paid (paid on evidence) is never reopened.
        await Decide(IpRenewalDecisionKey.Abandon, SecretReason);
        Row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomePaid);
        _transactions.Clear();

        foreach (var decision in new[] { IpRenewalDecisionKey.Pay, IpRenewalDecisionKey.Hold })
            (await Decide(decision, at: At.AddHours(1))).Code.Should().Be(IpRenewalDecisionRules.DecisionClosedCode, decision);

        _transactions.Should().BeEmpty("no outcome write is attempted");
        Option(Row, "sprk_outcome").Should().Be(IpFactCodes.OutcomePaid);
    }

    // =====================================================================================
    // A move away from Abandon closes at the lapse date (uac-r2)
    // =====================================================================================

    [Theory]
    [InlineData("2026-12-01", false)] // the grace end itself: not yet passed
    [InlineData("2026-12-02", true)]
    public async Task LeavingAbandon_AfterTheGraceEnd_IsDecisionClosed(string today, bool closed)
    {
        await Decide(IpRenewalDecisionKey.Abandon, SecretReason);
        _time.SetUtcNow(new DateTimeOffset(DateTime.Parse(today, System.Globalization.CultureInfo.InvariantCulture), TimeSpan.Zero).AddHours(23));

        var pay = await Decide(IpRenewalDecisionKey.Pay, at: At.AddDays(1));

        if (closed)
        {
            pay.Code.Should().Be(IpRenewalDecisionRules.DecisionClosedCode);
            Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionAbandon);
            (await Decide(IpRenewalDecisionKey.Hold, at: At.AddDays(1))).Code.Should().Be(IpRenewalDecisionRules.DecisionClosedCode);
        }
        else
        {
            pay.Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        }
    }

    [Fact]
    public async Task WithNoGraceEnd_TheDueDateIsTheLapseDate_AndOnlyAMoveAwayFromAbandonCloses()
    {
        Row.Attributes.Remove("sprk_graceperiodend");
        await Decide(IpRenewalDecisionKey.Pay);
        _time.SetUtcNow(new DateTimeOffset(2026, 6, 2, 0, 0, 0, TimeSpan.Zero)); // the due date, 2026-06-01, has passed

        (await Decide(IpRenewalDecisionKey.Hold, at: At.AddDays(1))).Outcome.Should().Be(IpRenewalWriteOutcome.Written,
            "the lapse-date close is for a move away from Abandon only");
        (await Decide(IpRenewalDecisionKey.Abandon, SecretReason, at: At.AddDays(2))).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        (await Decide(IpRenewalDecisionKey.Pay, at: At.AddDays(3))).Code.Should().Be(IpRenewalDecisionRules.DecisionClosedCode);
    }

    // =====================================================================================
    // No stage moves in 064g-1 (uac-r2 pin; 064g-2 lands the Will-lapse move and its restore together, with 064f)
    // =====================================================================================

    [Fact]
    public async Task NoStageMoves_TheWillLapseSeamAddsNothing_OnAnAbandonOrOnLeavingIt()
    {
        IpRenewalDecisionWriter.WillLapseStageMove(Right).Should().BeEmpty("the 064a seam: changing it is 064g-2's, with its restore");

        await Decide(IpRenewalDecisionKey.Abandon, SecretReason);
        await Decide(IpRenewalDecisionKey.Pay, at: At.AddDays(1));
        await Decide(IpRenewalDecisionKey.Abandon, SecretReason, at: At.AddDays(2));
        await Decide(IpRenewalDecisionKey.Hold, at: At.AddDays(3));

        _transactions.Should().HaveCount(4);
        _transactions.Should().AllSatisfy(t => t.Should().ContainSingle().Which.Should().BeOfType<UpdateRequest>()
            .Which.Target.LogicalName.Should().Be(IpRenewalPeriodWriter.Table, "only the renewal row; the right is never written"));
    }

    // =====================================================================================
    // Knock-ons of a reopened period (coordinator): W3's one-open-period rule and the shared history judgement
    // =====================================================================================

    [Fact]
    public async Task AReopenedPeriod_IsOpenToW3AndTheHistory_SoTheNextPeriodWaitsForIt_AndIsNotAfterAbandon()
    {
        await Decide(IpRenewalDecisionKey.Abandon, SecretReason);
        await Decide(IpRenewalDecisionKey.Pay, at: At.AddDays(1));

        var stored = W3Row(Row);
        var trusted = IpRenewalHistory.Trusted([stored], Right, null, Me);
        IpRenewalHistory.OpenPeriod(trusted).Should().Be(4, "the reopened period is open");
        IpRenewalHistory.LastRecordedPeriod(trusted).Should().BeNull("a reopened period is not recorded history");

        var next = IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(5), Me, null, [stored]);
        next.Code.Should().Be(IpRenewalPeriodRules.PeriodNotOpenCode, "one open period: period 5 waits for period 4, and is not after_abandon");

        // Paid on evidence, the next period is written.
        var paid = stored with { Outcome = IpFactCodes.OutcomePaid };
        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(5), Me, null, [paid]).Kind.Should().Be(IpRenewalDecisionKind.Create);
    }

    [Fact]
    public void W3sAfterAbandon_JudgesThePriorPeriodsCurrentDecision_NotAnyPastAbandon()
    {
        var prior = new IpRenewalRow { Id = Renewal, CreatedBy = Me, RightId = Right, PeriodNumber = 4 };
        IpRenewalDecision Next(IpRenewalRow row) => IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(5), Me, null, [row]);

        Next(prior with { Decision = IpRenewalDecisionRules.DecisionAbandon, Outcome = IpFactCodes.OutcomeAbandoned }).Code
            .Should().Be(IpRenewalPeriodRules.AfterAbandonCode, "the current decision is an Abandon");
        Next(prior with { Decision = IpRenewalDecisionRules.DecisionAbandon, Outcome = null }).Code
            .Should().Be(IpRenewalPeriodRules.AfterAbandonCode, "the decision governs, whatever the outcome");
        Next(prior with { Decision = IpRenewalDecisionRules.DecisionPay, Outcome = IpFactCodes.OutcomeAbandoned }).Code
            .Should().NotBe(IpRenewalPeriodRules.AfterAbandonCode, "a reversed Abandon (now Pay) is not judged by a past Abandon");
        Next(prior with { Decision = null, Outcome = IpFactCodes.OutcomeAbandoned }).Code
            .Should().Be(IpRenewalPeriodRules.AfterAbandonCode, "no decision: the outcome, fail closed");
    }

    private static IpRenewalRow W3Row(Entity e) => new()
    {
        Id = e.Id,
        CreatedBy = e.GetAttributeValue<EntityReference>("createdby")?.Id,
        RightId = e.GetAttributeValue<EntityReference>("sprk_rightid")?.Id,
        PeriodNumber = e.GetAttributeValue<int?>("sprk_periodnumber"),
        Outcome = e.GetAttributeValue<OptionSetValue>("sprk_outcome")?.Value,
        Decision = e.GetAttributeValue<OptionSetValue>("sprk_decision")?.Value,
    };

    // =====================================================================================
    // The standing path: retries capped
    // =====================================================================================

    [Fact]
    public async Task TheStandingRetries_AreCapped_AtTwoAttempts_ThenUnavailableChanged()
    {
        Instruct(_rights[Right], PayAuto);
        _beforeApply = () => Row.RowVersion = IpRenewalPeriodWriterTests.NextVersion(Row.RowVersion); // every write meets another version

        var result = await Standing();

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, Renewal, IpRenewalDecisionRules.ChangedCode));
        IpRenewalDecisionRules.StandingMaxAttempts.Should().Be(2);
        _transactions.Should().HaveCount(2, "one write and one retry, never more");
    }

    private void CloseRight(Guid? reason, string? code)
    {
        _rights[Right][IpStatusRules.LifecycleColumn] = new OptionSetValue((int)IpStatusRules.ClosedLifecycle);
        if (reason is { } id)
        {
            _rights[Right][IpStatusRules.ClosedReasonColumn] = new EntityReference(IpStatusRules.ClosedReasonTable, id);
            if (code is not null)
                _closedReasons[id] = new Entity(IpStatusRules.ClosedReasonTable, id) { ["sprk_code"] = code };
        }
    }
}
