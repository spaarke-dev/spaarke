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
    public async Task ARecordNotStampedAfterTheRow_IsUnavailableChanged_AndNothingIsWritten()
    {
        await Decide(IpRenewalDecisionKey.Pay);
        // Keyed on the row as it stands (prior PAY at At), but stamped At: not strictly later. Made from another row state.
        var id = EngineRecord(IpRenewalDecisionKey.Hold, change: r => r["sprk_decidedon"] = At.UtcDateTime);

        var result = await Decide(IpRenewalDecisionKey.Hold, recordId: id);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, Renewal, IpRenewalDecisionRules.ChangedCode, IpRenewalPeriodStanding.Open));
        _transactions.Should().ContainSingle("only the Pay");
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionPay);
    }

    // uac-r2 review 2 of 064g-1, F4 (must fire): the row write failed, so the record keeps its first stamp (At + 1 s). The engine resumes with
    // a later OccurredAt; NextDecidedOn of that is another value, and the old equality check answered changed every time (on 410: the final
    // decision_stale). The record is keyed on this row and strictly after it: the resume lands, on the record's decided-on.
    [Theory]
    [InlineData(5)]
    [InlineData(60)]
    public async Task AClosureResumedWithALaterOccurredAt_Lands_OnTheRecordsFirstStamp(int laterBySeconds)
    {
        await Decide(IpRenewalDecisionKey.Pay);
        var hold = EngineRecord(IpRenewalDecisionKey.Hold); // stamped At + 1 s
        _beforeApply = () =>
        {
            _beforeApply = null;
            Row.RowVersion = IpRenewalPeriodWriterTests.NextVersion(Row.RowVersion); // the row write fails; the record stands
        };
        (await Decide(IpRenewalDecisionKey.Hold, recordId: hold)).Code.Should().Be(IpRenewalDecisionRules.ChangedCode);

        var resumed = await Decide(IpRenewalDecisionKey.Hold, recordId: hold, at: At.AddSeconds(laterBySeconds));

        resumed.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Written, Renewal, IpRenewalDecisionRules.WrittenCode, IpRenewalPeriodStanding.Open));
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionHold);
        DecidedOn.Should().Be(At.UtcDateTime.AddSeconds(1), "the row takes the record's decided-on, which 064f pairs on");
        (await Decide(IpRenewalDecisionKey.Hold, recordId: hold, at: At.AddSeconds(laterBySeconds + 1))).Outcome
            .Should().Be(IpRenewalWriteOutcome.AlreadyWritten);
    }

    // uac-r2 review 1 of 064g-1, F1 (must fire): A decides Pay, then B's genuine Pay arrives. It is B's own change, never "already written".
    [Fact]
    public async Task AnotherPersonsSameDecision_IsWrittenAsItsOwnChange_TheRowNamesThem_AndTheirRecordIsPaired()
    {
        await Decide(IpRenewalDecisionKey.Pay);
        var payOn = DecidedOn;
        var other = Guid.Parse("b0b0b0b0-0000-0000-0000-00000000000b");
        var theirs = EngineRecord(IpRenewalDecisionKey.Pay, change: r => r["sprk_confirmedby"] = new EntityReference("systemuser", other),
            at: At.AddMinutes(1));

        var result = await Decide(IpRenewalDecisionKey.Pay, recordId: theirs, at: At.AddMinutes(1));

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Written, Renewal, IpRenewalDecisionRules.WrittenCode, IpRenewalPeriodStanding.Open));
        Row.GetAttributeValue<EntityReference>(IpRenewalDecisionRules.DecidedByColumn).Id.Should().Be(other, "the row names the person whose decision it holds");
        DecidedOn.Should().Be(At.UtcDateTime.AddMinutes(1), "paired with their record's decided-on");
        theirs.Should().Be(IpRenewalDecisionKey.EngineRecordIdOf(Renewal, IpRenewalDecisionRules.DecisionPay, payOn, IpRenewalDecisionKey.Pay),
            "keyed on the prior decided-on, so unique");
        _transactions.Should().HaveCount(2);

        // Their own repeat is a no-op.
        (await Decide(IpRenewalDecisionKey.Pay, recordId: theirs, at: At.AddMinutes(2))).Outcome.Should().Be(IpRenewalWriteOutcome.AlreadyWritten);
    }

    [Fact]
    public async Task ARetriedClosure_WhoseInstantWasBumped_IsAlreadyWritten_ByTheRecordsDecidedOn()
    {
        await Decide(IpRenewalDecisionKey.Pay);
        var hold = EngineRecord(IpRenewalDecisionKey.Hold); // stamped At + 1 s: the row's Pay is at At
        (await Decide(IpRenewalDecisionKey.Hold, recordId: hold)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        DecidedOn.Should().Be(At.UtcDateTime.AddSeconds(1));

        var retry = await Decide(IpRenewalDecisionKey.Hold, recordId: hold);

        retry.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.AlreadyWritten, Renewal, IpRenewalDecisionRules.AlreadyWrittenCode, IpRenewalPeriodStanding.Open),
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
        "outcome Paid", "outcome Paid by another channel", "outcome Cancelled", "outcome Not paid", "pipeline Lapsed", "right Closed, reason LAPSED",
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
            case "outcome Not paid": Row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomeNotPaid); break;
            case "pipeline Lapsed": Row["sprk_pipeline"] = new OptionSetValue((int)IpRenewalDecisionRules.PipelineLapsed); break;
            case "right Closed, reason LAPSED": CloseRight(LapsedReason, IpRenewalDecisionWriter.LapsedClosedReasonCode); break;
            case "right Closed, reason unreadable": CloseRight(Guid.NewGuid(), code: null); break;
            case "right Closed, no reason": CloseRight(null, code: null); break;
        }

        foreach (var decision in IpRenewalDecisionKey.UserDecisions)
        {
            (await Decide(decision, decision == IpRenewalDecisionKey.Abandon ? SecretReason : null)).Should()
                .Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, Renewal, IpRenewalDecisionRules.DecisionClosedCode, IpRenewalPeriodStanding.Open), decision);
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
    // A move away from Abandon closes at the office-local lapse date; with no zone it never does (uac-r2 final ruling)
    // =====================================================================================

    [Fact]
    public async Task LeavingAbandon_WithNoOfficeZone_NeverClosesOnTheLapseDate_AndIsCodedAndCounted()
    {
        // The row holds no zone (task 064h: the release had no calendar for the office, or the row predates the column): the lapse date never
        // closes the decision.
        await Decide(IpRenewalDecisionKey.Abandon, SecretReason);
        _time.SetUtcNow(new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero)); // half a year after the grace end, 2026-12-01
        var counted = new List<string>();
        using var listener = ListenTo("ip.renewal.lapse_date_no_zone", counted);

        var pay = await Decide(IpRenewalDecisionKey.Pay, at: At.AddDays(1));

        pay.Outcome.Should().Be(IpRenewalWriteOutcome.Written, "the fail-safe side: a user can still pay");
        counted.Should().ContainSingle().Which.Should().Be(IpRenewalDecisionRules.LapseDateNoZoneCode);
        _log.Entries.Should().Contain(e => e.Message.Contains(IpRenewalDecisionRules.LapseDateNoZoneCode) && e.Message.Contains(Renewal.ToString()));

        // A decision that does not leave Abandon is not judged against the lapse date: nothing counted.
        await Decide(IpRenewalDecisionKey.Hold, at: At.AddDays(2));
        counted.Should().ContainSingle();

        // Paid and Lapsed still close.
        Row["sprk_pipeline"] = new OptionSetValue((int)IpRenewalDecisionRules.PipelineLapsed);
        (await Decide(IpRenewalDecisionKey.Pay, at: At.AddDays(3))).Code.Should().Be(IpRenewalDecisionRules.DecisionClosedCode);
    }

    // Task 064h: the zone comes from the stored row (sprk_officetimezone, written by W3 from the engine's trusted release data), end to end
    // through W5's row reader. uac-r2's New York pair (064g): grace end 2026-12-20, UTC-5 in December.
    [Theory]
    [InlineData("2026-12-21T04:30:00Z", false)] // 23:30 EST on 2026-12-20: the date has not ended locally (a UTC reading would close it)
    [InlineData("2026-12-21T05:00:30Z", true)]  // 00:00:30 EST on 2026-12-21: the date has ended
    public async Task LeavingAbandon_ClosesAtTheOfficesLocalMidnight_WithTheZoneReadFromTheRow(string now, bool closed)
    {
        await Decide(IpRenewalDecisionKey.Abandon, SecretReason);
        Row["sprk_graceperiodend"] = new DateTime(2026, 12, 20);
        Row[IpRenewalPeriodWriter.OfficeZoneColumn] = "America/New_York";
        _time.SetUtcNow(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture));
        var counted = new List<string>();
        using var listener = ListenTo("ip.renewal.lapse_date_no_zone", counted);
        _transactions.Clear();

        var pay = await Decide(IpRenewalDecisionKey.Pay, at: At.AddDays(1));

        if (closed)
        {
            pay.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, Renewal, IpRenewalDecisionRules.DecisionClosedCode, IpRenewalPeriodStanding.Open));
            _transactions.Should().BeEmpty();
            Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionAbandon);
        }
        else
        {
            pay.Outcome.Should().Be(IpRenewalWriteOutcome.Written);
            Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionPay);
        }

        counted.Should().BeEmpty("the zone is known: the no-zone path is not taken");
    }

    [Fact]
    public async Task LeavingAbandon_WithANullZoneOnTheRow_KeepsTheNeverClosePath_AndStillCountsIt()
    {
        // The same row and clock as the closed New York case, with no zone on the row: well past local midnight, the lapse date does not close.
        await Decide(IpRenewalDecisionKey.Abandon, SecretReason);
        Row["sprk_graceperiodend"] = new DateTime(2026, 12, 20);
        Row.Attributes.Should().NotContainKey(IpRenewalPeriodWriter.OfficeZoneColumn);
        _time.SetUtcNow(new DateTimeOffset(2026, 12, 21, 5, 0, 30, TimeSpan.Zero));
        var counted = new List<string>();
        using var listener = ListenTo("ip.renewal.lapse_date_no_zone", counted);

        var pay = await Decide(IpRenewalDecisionKey.Pay, at: At.AddDays(1));

        pay.Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        counted.Should().ContainSingle().Which.Should().Be(IpRenewalDecisionRules.LapseDateNoZoneCode);
    }

    [Fact]
    public async Task TheNoZoneCount_IsTakenOnlyOnceTheWriteLands_NotForARefusedOrRetriedAttempt()
    {
        // uac-r2 review 2 of 064g-1, K: counted after the write, so retries do not inflate it.
        await Decide(IpRenewalDecisionKey.Abandon, SecretReason);
        _time.SetUtcNow(new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero));
        var counted = new List<string>();
        using var listener = ListenTo("ip.renewal.lapse_date_no_zone", counted);

        // Refused: a record not after the row (made from another row state).
        var stale = EngineRecord(IpRenewalDecisionKey.Pay, change: r => r["sprk_decidedon"] = At.UtcDateTime);
        (await Decide(IpRenewalDecisionKey.Pay, recordId: stale)).Code.Should().Be(IpRenewalDecisionRules.ChangedCode);
        // Retried: the row write meets another version.
        var pay = EngineRecord(IpRenewalDecisionKey.Pay, at: At.AddDays(1));
        _beforeApply = () =>
        {
            _beforeApply = null;
            Row.RowVersion = IpRenewalPeriodWriterTests.NextVersion(Row.RowVersion);
        };
        (await Decide(IpRenewalDecisionKey.Pay, recordId: pay, at: At.AddDays(1))).Code.Should().Be(IpRenewalDecisionRules.ChangedCode);
        counted.Should().BeEmpty("nothing has been written yet");

        (await Decide(IpRenewalDecisionKey.Pay, recordId: pay, at: At.AddDays(1))).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        counted.Should().ContainSingle().Which.Should().Be(IpRenewalDecisionRules.LapseDateNoZoneCode);

        // A repeat of the landed decision is AlreadyWritten: not counted again.
        (await Decide(IpRenewalDecisionKey.Pay, recordId: pay, at: At.AddDays(1))).Outcome.Should().Be(IpRenewalWriteOutcome.AlreadyWritten);
        counted.Should().ContainSingle();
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
        _transactions.SelectMany(t => t).Should().NotContain(r => TargetTable(r) == IpRenewalPeriodWriter.RightTable,
            "no operation in an Abandon's or a reversal's transaction targets sprk_ipright");
        _transactions.Should().AllSatisfy(t => t.Should().ContainSingle().Which.Should().BeOfType<UpdateRequest>()
            .Which.Target.LogicalName.Should().Be(IpRenewalPeriodWriter.Table, "only the renewal row; the right is never written"));
    }

    private static string? TargetTable(OrganizationRequest request) =>
        request.Parameters.TryGetValue("Target", out var target)
            ? target switch { Entity e => e.LogicalName, EntityReference r => r.LogicalName, _ => null }
            : null;

    [Fact]
    public void TheStagePin_Fires_WhenTheSeamReturnsAnOperation_OrTheTransactionTargetsTheRight()
    {
        // Must-fire controls for the pin above (uac-r2): (a) the seam returning any operation; (b) any operation on sprk_ipright.
        var onRight = new UpdateRequest { Target = new Entity(IpRenewalPeriodWriter.RightTable, Right) };
        TargetTable(onRight).Should().Be(IpRenewalPeriodWriter.RightTable, "(b) is detected");
        TargetTable(new Microsoft.Xrm.Sdk.Messages.CreateRequest { Target = new Entity(IpRenewalPeriodWriter.RightTable) })
            .Should().Be(IpRenewalPeriodWriter.RightTable);
        TargetTable(new UpdateRequest { Target = new Entity(IpRenewalPeriodWriter.Table, Renewal) })
            .Should().Be(IpRenewalPeriodWriter.Table, "must not fire: the renewal row");
        IReadOnlyList<OrganizationRequest> seam = [onRight];
        seam.Should().NotBeEmpty("(a) a non-empty seam fails the pin's BeEmpty");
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
        var history = IpRenewalSamples.Judge([stored], Right, Me).Should().BeOfType<IpRenewalJudgedHistory<IpRenewalRow>.Readable>().Subject;
        IpRenewalHistory.OpenPeriod(history, null).Should().Be(4, "the reopened period is open");
        IpRenewalHistory.LastRecordedPeriod(history, null).Should().BeNull("a reopened period is not recorded history");

        var next = IpRenewalSamples.Decide(IpRenewalSamples.Period(5), Me, null, [stored]);
        next.Code.Should().Be(IpRenewalPeriodRules.PeriodNotOpenCode, "one open period: period 5 waits for period 4, and is not after_abandon");

        // Paid on evidence, the next period is written.
        var paid = stored with { Outcome = IpFactCodes.OutcomePaid };
        IpRenewalSamples.Decide(IpRenewalSamples.Period(5), Me, null, [paid]).Kind.Should().Be(IpRenewalDecisionKind.Create);
    }

    [Fact]
    public void W3sAfterAbandon_JudgesThePriorPeriodsCurrentState_EitherSignal_NotAPastReversedAbandon()
    {
        var prior = new IpRenewalRow { Id = Renewal, CreatedBy = Me, RightId = Right, PeriodNumber = 4 };
        IpRenewalDecision Next(IpRenewalRow row) => IpRenewalSamples.Decide(IpRenewalSamples.Period(5), Me, null, [row]);

        Next(prior with { Decision = IpRenewalDecisionRules.DecisionAbandon, Outcome = IpFactCodes.OutcomeAbandoned }).Code
            .Should().Be(IpRenewalPeriodRules.AfterAbandonCode, "the current decision is an Abandon");
        Next(prior with { Decision = IpRenewalDecisionRules.DecisionAbandon, Outcome = null }).Code
            .Should().Be(IpRenewalPeriodRules.AfterAbandonCode, "the decision governs, whatever the outcome");
        Next(prior with { Decision = IpRenewalDecisionRules.DecisionPay, Outcome = IpFactCodes.OutcomeAbandoned }).Code
            .Should().Be(IpRenewalPeriodRules.AfterAbandonCode, "either signal (uac-r2 K2): an edited row, decision Pay with outcome Abandoned, fails closed");
        Next(prior with { Decision = IpRenewalDecisionRules.DecisionPay, Outcome = null }).Code
            .Should().NotBe(IpRenewalPeriodRules.AfterAbandonCode, "a reversed Abandon (now Pay, outcome cleared by W5) is not judged by a past Abandon");
        Next(prior with { Decision = null, Outcome = IpFactCodes.OutcomeAbandoned }).Code
            .Should().Be(IpRenewalPeriodRules.AfterAbandonCode, "no decision: the outcome, fail closed");
    }

    // =====================================================================================
    // A payment under way
    // =====================================================================================

    /// <summary>The period holds a Pay that a standing instruction made, and its pipeline is at <paramref name="step"/>.</summary>
    private async Task APayAt(long? step)
    {
        Instruct(_rights[Right], PayAuto);
        (await Standing()).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        Row["sprk_pipeline"] = step is { } value ? new OptionSetValue((int)value) : null;
        _transactions.Clear();
        _log.Entries.Clear();
    }

    [Theory]
    [InlineData(IpRenewalDecisionRules.PipelineReminderSent, null)]
    [InlineData(IpRenewalDecisionRules.PipelinePaidAwaitingReceipt, null)]
    [InlineData(IpRenewalDecisionRules.PipelineReceiptReceived, IpFactCodes.OutcomeOnHold)]
    [InlineData(null, null)]
    public async Task APaymentUnderWay_RefusesAHoldAndAnAbandon_AndAPayNamesThePersonAndLeavesThePipeline(long? step, long? outcome)
    {
        await APayAt(step);
        Row["sprk_outcome"] = outcome is { } held ? new OptionSetValue((int)held) : null;
        var before = Copy(Row);

        foreach (var decision in new[] { IpRenewalDecisionKey.Hold, IpRenewalDecisionKey.Abandon })
        {
            (await Decide(decision, SecretReason, at: At.AddDays(3))).Should().Be(
                new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, Renewal, IpRenewalDecisionRules.PaymentUnderWayCode, IpRenewalPeriodStanding.Open), decision);
        }

        _transactions.Should().BeEmpty();
        Row.Attributes.Should().BeEquivalentTo(before.Attributes);

        (await Decide(IpRenewalDecisionKey.Pay, at: At.AddDays(3))).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionPay);
        Option(Row, "sprk_decisionactor").Should().Be(IpRenewalDecisionRules.ActorUser);
        Row.GetAttributeValue<EntityReference>("sprk_decidedbyid").Id.Should().Be(Decider);
        DecidedOn.Should().Be(At.UtcDateTime.AddDays(3));
        Option(Row, "sprk_outcome").Should().BeNull();
        Option(Row, "sprk_pipeline").Should().Be(step);
        _transactions.Should().ContainSingle().Which.Should().ContainSingle().Which.Should().BeOfType<UpdateRequest>()
            .Which.Target.Attributes.Keys.Should().NotContain("sprk_pipeline");
        _log.Entries.Count(e => e.Message.Contains(IpRenewalDecisionRules.PaymentStepMissingCode) && e.Message.Contains(Renewal.ToString()))
            .Should().Be(step is null ? 3 : 0, "an empty pipeline is logged, once for each request");
        _log.Messages.Should().NotContain(m => m.Contains(SecretReason));
    }

    [Theory]
    [InlineData(IpRenewalDecisionKey.Pay, IpRenewalDecisionRules.PipelineInstructedToPay)]
    [InlineData(IpRenewalDecisionKey.Hold, null)]
    [InlineData(IpRenewalDecisionKey.Abandon, IpRenewalDecisionRules.PipelineAbandoned)]
    public async Task APayThatIsStillInstructed_TakesEveryDecision(string decision, long? pipeline)
    {
        await APayAt(IpRenewalDecisionRules.PipelineInstructedToPay);

        (await Decide(decision, SecretReason, at: At.AddDays(3))).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        Option(Row, "sprk_pipeline").Should().Be(pipeline);
        _transactions.Should().ContainSingle().Which.OfType<UpdateRequest>().Single().Target.Attributes.Keys.Should().Contain("sprk_pipeline");
        _log.Messages.Should().NotContain(m => m.Contains(IpRenewalDecisionRules.PaymentStepMissingCode));
    }

    [Fact]
    public async Task APaidPeriod_IsNotOpen_BeforeItsPaymentIsUnderWay()
    {
        await APayAt(IpRenewalDecisionRules.PipelinePaidAwaitingReceipt);
        Row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomePaid);
        IpRenewalDecisionRules.IsPaymentUnderWay(IpRenewalDecisionWriter.RowOf(Row)).Should().BeTrue();

        foreach (var decision in IpRenewalDecisionKey.UserDecisions)
            (await Decide(decision, SecretReason, at: At.AddDays(3))).Code.Should().Be(IpRenewalDecisionRules.DecisionClosedCode, decision);

        _transactions.Should().BeEmpty();
    }

    [Theory]
    [InlineData(IpRenewalDecisionRules.DecisionPay, null, IpRenewalDecisionRules.PipelineInstructedToPay, false, null)]
    [InlineData(IpRenewalDecisionRules.DecisionPay, IpFactCodes.OutcomeOnHold, IpRenewalDecisionRules.PipelineInstructedToPay, false, null)]
    [InlineData(IpRenewalDecisionRules.DecisionPay, null, IpRenewalDecisionRules.PipelineReminderSent, true, "REMINDER_SENT")]
    [InlineData(IpRenewalDecisionRules.DecisionPay, IpFactCodes.OutcomeOnHold, IpRenewalDecisionRules.PipelinePaidAwaitingReceipt, true, "PAID_AWAITING_RECEIPT")]
    [InlineData(IpRenewalDecisionRules.DecisionPay, null, 100000042L, true, "OPT100000042")]
    [InlineData(IpRenewalDecisionRules.DecisionPay, null, null, true, "NOT_STATED")]
    [InlineData(IpRenewalDecisionRules.DecisionPay, null, IpRenewalDecisionRules.PipelineLapsed, true, null)]
    [InlineData(IpRenewalDecisionRules.DecisionPay, IpFactCodes.OutcomePaid, IpRenewalDecisionRules.PipelineInstructedToPay, true, null)]
    [InlineData(IpRenewalDecisionRules.DecisionPay, IpFactCodes.OutcomeAbandoned, IpRenewalDecisionRules.PipelineAbandoned, true, null)]
    [InlineData(IpRenewalDecisionRules.DecisionHold, IpFactCodes.OutcomeOnHold, IpRenewalDecisionRules.PipelineReminderSent, false, null)]
    [InlineData(IpRenewalDecisionRules.DecisionAbandon, IpFactCodes.OutcomeAbandoned, IpRenewalDecisionRules.PipelineAbandoned, false, null)]
    [InlineData(null, null, null, false, null)]
    public void WhetherAPaymentIsUnderWay_FollowsFromTheRowAsRead_AndItsStepIsNamedOnlyForAnOpenPeriod(
        long? decision, long? outcome, long? pipeline, bool underWay, string? step)
    {
        var row = new IpRenewalDecisionRow { Id = Renewal, Decision = decision, Outcome = outcome, Pipeline = pipeline };

        IpRenewalDecisionRules.IsPaymentUnderWay(row).Should().Be(underWay);
        IpRenewalDecisionRules.PaymentStepOf(row).Should().Be(step);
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

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, Renewal, IpRenewalDecisionRules.ChangedCode, IpRenewalPeriodStanding.Open));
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
