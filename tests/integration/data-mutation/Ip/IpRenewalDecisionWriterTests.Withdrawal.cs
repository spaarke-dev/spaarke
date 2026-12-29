using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064c-4 (fact contract 1.13.0): the standing entry takes an earlier standing decision back when the look-up now ends for the period, with
/// a keyed record of its own kind, and says how the period stands when it leaves the decision. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed partial class IpRenewalDecisionWriterTests
{
    private const long PipelineAfterInstructed = IpRenewalDecisionRules.PipelineInstructedToPay + 1;

    /// <summary>The period decided by an un-numbered parent's <paramref name="instruction"/>.</summary>
    private async Task DecidedByTheParent(long instruction)
    {
        if (!_rights.ContainsKey(Parent))
            ParentRow();
        Instruct(_rights[Parent], instruction);
        (await Standing()).Should().Match<IpRenewalWriteResult>(r => r.Outcome == IpRenewalWriteOutcome.Written && r.Code == IpRenewalDecisionRules.WrittenCode);
        _log.Entries.Clear();
    }

    /// <summary>The same, and the parent's instruction then gets a from-period, which ends the look-up.</summary>
    private async Task DecidedThenEnded(long instruction, int fromPeriod = 3)
    {
        await DecidedByTheParent(instruction);
        Instruct(_rights[Parent], instruction, fromPeriod);
    }

    private Guid WithdrawalRecordNow() =>
        IpRenewalDecisionKey.WithdrawalRecordIdOf(Renewal, Option(Row, "sprk_decision"), Row.GetAttributeValue<DateTime?>("sprk_decidedon"));

    private static readonly IpRenewalWriteResult Withdrawn =
        new(IpRenewalWriteOutcome.Written, Renewal, IpRenewalDecisionRules.StandingWithdrawnCode, IpRenewalPeriodStanding.Open);

    private static IpRenewalWriteResult Undecided(IpRenewalPeriodStanding standing) =>
        new(IpRenewalWriteOutcome.NotDecided, Renewal, IpRenewalDecisionRules.NoStandingDecisionCode, standing);

    private (int Transactions, int Records) Writes => (_transactions.Count, _standingRecords.Requests.Count);

    [Theory]
    [InlineData(PayAuto, 3)]
    [InlineData(DoNotRenew, 3)]
    [InlineData(PayAuto, 0)] // below 1
    [InlineData(DoNotRenew, 6)] // the period is before the number
    public async Task AnEarlierStandingDecision_IsTakenBack_ByItsOwnRecordFirst_ThenTheRow_AndASecondHandOffWritesNothing(long instruction, int fromPeriod)
    {
        await DecidedThenEnded(instruction, fromPeriod);
        var (prior, priorOn) = (Option(Row, "sprk_decision"), Row.GetAttributeValue<DateTime>("sprk_decidedon"));
        var id = WithdrawalRecordNow();
        _standingRecords.Order.Clear();

        (await Standing()).Should().Be(Withdrawn);

        _standingRecords.Order.Should().Equal("record", "row");
        var request = _standingRecords.Requests.Last();
        (request.StandingDecision, request.EndedBy, request.PriorDecision, request.PriorDecidedOn).Should().Be((null, "PARENT", prior, priorOn));
        _records[id].GetAttributeValue<string>("sprk_actioncode").Should().Be("ip-renewal-standing-withdrawn");
        foreach (var cleared in new[] { "sprk_decision", "sprk_decisionactor", "sprk_decidedbyid", "sprk_decisionreason", "sprk_pipeline", "sprk_outcome" })
            Row.Contains(cleared).Should().BeFalse(cleared);
        Row.GetAttributeValue<DateTime>("sprk_decidedon").Should().Be(_records[id].GetAttributeValue<DateTime>("sprk_decidedon")).And.BeAfter(priorOn);

        var update = _transactions.Last().Should().ContainSingle("nothing is sent, moved or deleted with it").Which.Should().BeOfType<UpdateRequest>().Subject;
        update.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
        update.Target.Attributes.Where(a => a.Value is null).Select(a => a.Key).Should().BeEquivalentTo(
            new[] { "sprk_decision", "sprk_decisionactor", "sprk_decidedbyid", "sprk_decisionreason", "sprk_pipeline" }
                .Concat(instruction == DoNotRenew ? ["sprk_outcome"] : []), "each cleared column is named");
        _log.Entries.Should().NotContain(e => e.Message.Contains(Parent.ToString()), "ids of the right and the period only");

        var writes = Writes;
        (await Standing()).Should().Be(Undecided(IpRenewalPeriodStanding.Open));
        Writes.Should().Be(writes);
        Parts(await ReadStanding()).Should().Be((IpRenewalPeriodStanding.Open, null, null));
    }

    // What stays: one case each, with the answer of the standing entry, which the read gives too.
    public static TheoryData<string, long, string> Kept => new()
    {
        { "a person's pay", PayAuto, "Open" },
        { "a person's abandon", DoNotRenew, "Settled" },
        { "a pay with no actor", PayAuto, "Open" },
        { "paid", PayAuto, "Settled" },
        { "cancelled", PayAuto, "Settled" },
        { "a pay that somebody acted on", PayAuto, "Open" },
        { "a pay with no pipeline", PayAuto, "Open" },
        { "an abandon whose lapse date has passed", DoNotRenew, "Settled" },
        { "an abandon with a later period", DoNotRenew, "Settled" },
        { "an abandon that a reinstatement left behind", DoNotRenew, "Settled" },
        { "an abandon of a right closed as lapsed", DoNotRenew, "Settled" },
        { "a pay of a right closed as lapsed", PayAuto, "Settled" },
        { "plain ASK, pay", PayAuto, "Open" },
        { "plain ASK, abandon", DoNotRenew, "Open" },
        { "paid by another channel", PayAuto, "Open" },
        { "an unknown instruction", PayAuto, "Open" },
        { "no instruction", DoNotRenew, "Open" },
        { "the service starts later", PayAuto, "Open" },
        { "Monitor only", DoNotRenew, "Open" },
        { "the reading did not end", DoNotRenew, "StandingAbandoned" },
    };

    [Theory]
    [MemberData(nameof(Kept))]
    public async Task WhatIsNotTakenBack_Stays_AndBothPathsGiveOneStanding(string kind, long instruction, string expected)
    {
        await DecidedThenEnded(instruction);
        switch (kind)
        {
            case "a person's pay" or "a person's abandon": Row["sprk_decisionactor"] = new OptionSetValue((int)IpRenewalDecisionRules.ActorUser); break;
            case "a pay with no actor": Row.Attributes.Remove("sprk_decisionactor"); break;
            case "paid": Row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomePaid); break;
            case "cancelled": Row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomeCancelled); break;
            case "a pay that somebody acted on": Row["sprk_pipeline"] = new OptionSetValue((int)PipelineAfterInstructed); break;
            case "a pay with no pipeline": Row.Attributes.Remove("sprk_pipeline"); break;
            case "an abandon whose lapse date has passed":
                Row["sprk_officetimezone"] = "Europe/Berlin";
                _time.SetUtcNow(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero));
                break;
            case "an abandon with a later period": LaterPeriod(); break;
            case "an abandon that a reinstatement left behind": Reinstated(4); break;
            case "an abandon of a right closed as lapsed" or "a pay of a right closed as lapsed": CloseRight("LAPSED"); break;
            case "plain ASK, pay" or "plain ASK, abandon": Instruct(_rights[Parent], Ask); break;
            case "paid by another channel": Instruct(_rights[Parent], PaidOtherChannel); break;
            case "an unknown instruction": Instruct(_rights[Parent], 1); break;
            case "no instruction": Instruct(_rights[Parent], null); break;
            case "the service starts later":
                Instruct(_rights[Parent], instruction);
                _rights[Parent][ServiceStartColumn] = new DateTime(2026, 6, 2);
                break;
            case "Monitor only": _rights[Right]["sprk_renewalscope"] = new OptionSetValue((int)IpFactCodes.RenewalScopeMonitorOnly); break;
            case "the reading did not end": Instruct(_rights[Parent], instruction, 1); break;
        }

        var (writes, version) = (Writes, Row.RowVersion);
        var standing = Enum.Parse<IpRenewalPeriodStanding>(expected);

        (await Standing()).PeriodStanding.Should().Be(standing);
        Parts(await ReadStanding()).Should().Be((standing, null, null));

        Writes.Should().Be(writes);
        Row.RowVersion.Should().Be(version);
        var said = kind.Contains("acted on") || kind.Contains("no pipeline") ? IpRenewalDecisionRules.StandingPayKeptCode
            : kind.Contains("lapse date") || kind.Contains("later period") || kind.Contains("left behind") ? IpRenewalDecisionRules.StandingAbandonKeptCode
            : null;
        _log.Entries.Count(e => e.Message.Contains("_kept")).Should().Be(said is null ? 0 : 1, "one line, of the standing entry only");
        if (said is not null)
            _log.Entries.Should().Contain(e => e.Level == LogLevel.Information && e.Message.Contains(said));
    }

    private void LaterPeriod()
    {
        var id = IpRenewalRowId.RowIdOf(Right, null, 5);
        _renewals[id] = RowAt(id, Right, Me);
        _renewals[id]["sprk_periodnumber"] = 5;
        _renewals[id]["sprk_duedate"] = new DateTime(2027, 6, 1);
    }

    public static TheoryData<string, string, bool> NotToBeTold => new()
    {
        { "no date", IpRenewalDecisionRules.LapseDateMissingCode, true },
        { "the history cannot be judged", IpRenewalPeriodRules.HistoryUnreadableCode, true },
        { "the reinstatement is not trusted", IpRenewalPeriodRules.ReinstatementNotTrustedCode, true },
        { "the reinstatement cannot be read", IpRenewalPeriodRules.ReinstatementUnavailableCode, false },
        { "the history cannot be read", IpRenewalDecisionRules.UnavailableCode, false },
        { "the parent cannot be read", IpRenewalDecisionRules.UnavailableCode, false },
    };

    [Theory]
    [MemberData(nameof(NotToBeTold))]
    public async Task WhereItCannotBeTold_AnAbandonIsNeitherTakenBackNorSettled_InBothPaths(string kind, string code, bool final)
    {
        await DecidedThenEnded(DoNotRenew);
        switch (kind)
        {
            case "no date":
                Row.Attributes.Remove("sprk_duedate");
                Row.Attributes.Remove("sprk_graceperiodend");
                break;
            case "the history cannot be judged":
                var third = IpRenewalRowId.RowIdOf(Right, null, 3);
                _renewals[third] = RowAt(third, Right, Me);
                _renewals[third]["sprk_periodnumber"] = 9; // not the period its id says
                break;
            case "the reinstatement is not trusted": IpReinstatementSamples.ChangedForAPerson(Reinstated(4)); break;
            case "the reinstatement cannot be read": _reinstatementFault = new TimeoutException("scripted"); break;
            case "the history cannot be read": _historyFault = new TimeoutException("scripted"); break;
            case "the parent cannot be read":
                Instruct(FamilyRow(), PayAuto, 3); // the look-up ends at the family, and nobody knows what the parent holds
                _rights.Remove(Parent);
                break;
        }

        var writes = Writes;

        (await Standing()).Should().Be(new IpRenewalWriteResult(
            final ? IpRenewalWriteOutcome.Refused : IpRenewalWriteOutcome.Unavailable, Renewal, code, IpRenewalPeriodStanding.Open)
        { LeavesEndedAbandon = final });
        Parts(await ReadStanding()).Should().Be((null, final ? code : null, final ? null : code));

        Writes.Should().Be(writes);
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionAbandon);
    }

    [Fact]
    public async Task AStandingPay_IsNotTakenBack_WhileTheParentCannotBeRead()
    {
        await DecidedThenEnded(PayAuto);
        Instruct(FamilyRow(), PayAuto, 3);
        _rights.Remove(Parent);

        (await Standing()).Outcome.Should().Be(IpRenewalWriteOutcome.Unavailable);
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionPay);
    }

    public static TheoryData<string, bool> LevelsNotFound => new()
    {
        { "the parent, in front of the family that decides", false },
        { "the family, whose scope applies", false },
        { "the parent, behind the right that decides", true },
        { "the family, behind the right that decides with its own scope", true },
        { "the parent, behind the right, with the family's scope read", true },
    };

    /// <summary>An unread level counts only where the answer rests on it, for a new decision and for one the row already holds.</summary>
    [Theory]
    [MemberData(nameof(LevelsNotFound))]
    public async Task ALevelThatIsNotFound_DecidesNothing_WhereTheAnswerRestsOnIt(string kind, bool decided)
    {
        ParentRow();
        FamilyRow();
        switch (kind)
        {
            case "the parent, in front of the family that decides": Instruct(FamilyRow(), DoNotRenew); break;
            case "the family, behind the right that decides with its own scope": Instruct(_rights[Right], DoNotRenew, scope: IpFactCodes.RenewalScopeEngineManaged); break;
            default: Instruct(_rights[Right], DoNotRenew); break;
        }

        var (parent, family) = (_rights[Parent], _families[Family]);
        void Lose()
        {
            if (kind.StartsWith("the parent", StringComparison.Ordinal))
                _rights.Remove(Parent);
            else
                _families.Remove(Family);
        }

        var unavailable = new IpRenewalWriteResult(
            IpRenewalWriteOutcome.Unavailable, Renewal, IpRenewalDecisionRules.UnavailableCode, IpRenewalPeriodStanding.Open);
        Lose();

        // Nothing on the row yet.
        var first = await Standing();
        if (decided)
        {
            first.Outcome.Should().Be(IpRenewalWriteOutcome.Written);
            return;
        }

        first.Should().Be(unavailable);
        Writes.Should().Be((0, 0));

        // The row holds the decision already: it is not confirmed either.
        (_rights[Parent], _families[Family]) = (parent, family);
        (await Standing()).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        Lose();
        var writes = Writes;

        (await Standing()).Should().Be(unavailable);
        Parts(await ReadStanding()).Should().Be((null, null, IpRenewalDecisionRules.UnavailableCode));
        Writes.Should().Be(writes);

        // A person's own decision does not rest on a level.
        Row["sprk_decisionactor"] = new OptionSetValue((int)IpRenewalDecisionRules.ActorUser);
        (await Standing()).Outcome.Should().Be(IpRenewalWriteOutcome.NotDecided);
    }

    [Fact]
    public async Task TheNumberRemovedBetweenTheRecordAndTheRow_TheDecisionStays_AndTheUnusedRecordIsLoggedAndCounted()
    {
        await DecidedThenEnded(DoNotRenew);
        var record = WithdrawalRecordNow();
        _beforeApply = () =>
        {
            Row.RowVersion = IpRenewalPeriodWriterTests.NextVersion(Row.RowVersion);
            Instruct(_rights[Parent], DoNotRenew);
            _beforeApply = null;
        };
        var counted = new List<string>();
        using var listener = Listen(counted);

        (await Standing()).Should().Be(new IpRenewalWriteResult(
            IpRenewalWriteOutcome.AlreadyWritten, Renewal, IpRenewalDecisionRules.AlreadyWrittenCode, IpRenewalPeriodStanding.StandingAbandoned,
            DecidedOnOfTheRecordIn(_records)));

        _records.Should().ContainKey(record);
        _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning
                                                 && e.Message.Contains(IpRenewalDecisionRules.StandingRecordUnappliedCode)
                                                 && e.Message.Contains(record.ToString()));
        counted.Should().Equal(IpRenewalDecisionRules.AlreadyWrittenCode);
    }

    // A row with one of its two dates can be told by it, as everywhere else.
    [Theory]
    [InlineData("sprk_duedate")]
    [InlineData("sprk_graceperiodend")]
    public async Task OneDateIsEnough(string missing)
    {
        await DecidedThenEnded(DoNotRenew);
        Row.Attributes.Remove(missing);

        (await Standing()).Should().Be(Withdrawn);
    }

    [Fact]
    public async Task WithNoOfficeZone_NoLapseDateHasPassed_AsForEveryChangeOfAnAbandon_AndItIsLogged()
    {
        await DecidedThenEnded(DoNotRenew);
        _time.SetUtcNow(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero));

        (await Standing()).Should().Be(Withdrawn);

        _log.Entries.Should().Contain(e => e.Message.Contains(IpRenewalDecisionRules.LapseDateNoZoneCode));
    }

    [Fact]
    public async Task ACrashAfterTheRecord_IsFinishedByTheNextHandOff_WithTheRecordsInstant_AndNoSecondRecord()
    {
        await DecidedThenEnded(DoNotRenew);
        var id = WithdrawalRecordNow();
        _beforeApply = () => throw new TimeoutException("the process went away after the record");

        (await Standing()).Should().Match<IpRenewalWriteResult>(r => r.Outcome == IpRenewalWriteOutcome.Unavailable && r.PeriodStanding == IpRenewalPeriodStanding.Open);
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionAbandon);

        _beforeApply = null;
        _time.Advance(TimeSpan.FromHours(1));
        (await Standing()).Should().Be(Withdrawn);

        _standingRecords.Creates.Should().Be(2, "the decision's record and one withdrawal");
        Row.GetAttributeValue<DateTime>("sprk_decidedon").Should().Be(_records[id].GetAttributeValue<DateTime>("sprk_decidedon"), "the record's instant, not the resume's");
    }

    [Fact]
    public async Task TheRecordWritten_AndTheNumberRemovedBeforeTheResume_TheDecisionStays_AndTheInstructionStillHolds()
    {
        await DecidedThenEnded(DoNotRenew);
        _beforeApply = () => throw new TimeoutException("the process went away after the record");
        await Standing();
        _beforeApply = null;
        Instruct(_rights[Parent], DoNotRenew);
        var writes = Writes;

        (await Standing()).Should().Be(new IpRenewalWriteResult(
            IpRenewalWriteOutcome.AlreadyWritten, Renewal, IpRenewalDecisionRules.AlreadyWrittenCode, IpRenewalPeriodStanding.StandingAbandoned,
            DecidedOnOfTheRecordIn(_records)));

        Writes.Should().Be(writes, "a record alone says nothing of the period");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheRowChangesBetweenTheRecordAndTheUpdate_APersonsDecisionStays_AndAnotherChangeIsJudgedAgain(bool person)
    {
        await DecidedThenEnded(PayAuto);
        _beforeApply = () =>
        {
            Row.RowVersion = IpRenewalPeriodWriterTests.NextVersion(Row.RowVersion);
            if (person)
                Row["sprk_decisionactor"] = new OptionSetValue((int)IpRenewalDecisionRules.ActorUser);
            _beforeApply = null;
        };

        var result = await Standing();

        result.Should().Be(person ? Undecided(IpRenewalPeriodStanding.Open) : Withdrawn);
        Option(Row, "sprk_decision").Should().Be(person ? IpRenewalDecisionRules.DecisionPay : null);
        _standingRecords.Creates.Should().Be(2);
    }

    [Fact]
    public async Task TheRowChangesEachTime_IsUnavailable()
    {
        await DecidedThenEnded(PayAuto);
        _beforeApply = () => Row.RowVersion = IpRenewalPeriodWriterTests.NextVersion(Row.RowVersion);

        (await Standing()).Should().Match<IpRenewalWriteResult>(r => r.Outcome == IpRenewalWriteOutcome.Unavailable && r.Code == IpRenewalDecisionRules.ChangedCode);
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionPay);
    }

    [Theory]
    [InlineData(1, 0)] // lost right before the record
    [InlineData(2, 1)] // lost right before the row
    public async Task TheLeaseIsLost_NothingMoreIsWritten(int renewal, int records)
    {
        await DecidedThenEnded(DoNotRenew);
        var transactions = _transactions.Count;
        _lease.LoseOnRenew = _lease.Renewals + renewal;

        (await Standing()).Should().Match<IpRenewalWriteResult>(r => r.Outcome == IpRenewalWriteOutcome.Unavailable && r.Code == IpRenewalDecisionRules.LeaseLostCode);

        _transactions.Should().HaveCount(transactions);
        _standingRecords.Creates.Should().Be(1 + records);
    }

    [Fact]
    public async Task AbandonedAndTakenBackTwice_AreFourRecordsWithFourIds_AndTheLastStateIsReadByItsOwnRecord()
    {
        for (var i = 0; i < 2; i++)
        {
            await DecidedThenEnded(DoNotRenew);
            (await Standing()).Should().Be(Withdrawn);
        }

        _records.Should().HaveCount(4);
        _standingRecords.Creates.Should().Be(4);
        _records.Values.Select(r => r.GetAttributeValue<DateTime>("sprk_decidedon")).Should().OnlyHaveUniqueItems();

        await DecidedByTheParent(DoNotRenew);
        (await Standing()).PeriodStanding.Should().Be(IpRenewalPeriodStanding.StandingAbandoned, "a new decision's own record proves it");
        _records.Should().HaveCount(5);
    }

    // =====================================================================================
    // The record is checked in full, and no record of one kind passes for the other
    // =====================================================================================

    [Theory]
    [InlineData("created by a person")]
    [InlineData("changed by a person")]
    [InlineData("regarding another right")]
    [InlineData("the code of a do not renew")]
    [InlineData("names a person")]
    [InlineData("not after the row's decided-on")]
    public async Task ARecordAtTheWithdrawalsIdThatIsNotOne_IsRefused_AndTheRowStays(string bad)
    {
        await DecidedThenEnded(DoNotRenew);
        var id = WithdrawalRecordNow();
        var record = StandingRecords.WithdrawalRecordFor(id, Right, RecordWriter);
        record["sprk_decidedon"] = Row.GetAttributeValue<DateTime>("sprk_decidedon").AddHours(1);
        switch (bad)
        {
            case "created by a person": record["createdby"] = new EntityReference("systemuser", Person); break;
            case "changed by a person": record["modifiedby"] = new EntityReference("systemuser", Person); break;
            case "regarding another right": record[IpRenewalDecisionWriter.RecordRightColumn] = new EntityReference("sprk_ipright", OtherRight); break;
            case "the code of a do not renew": record["sprk_actioncode"] = "ip-renewal-do-not-renew"; break;
            case "names a person": record["sprk_confirmedby"] = new EntityReference("systemuser", Decider); break;
            case "not after the row's decided-on": record["sprk_decidedon"] = Row.GetAttributeValue<DateTime>("sprk_decidedon"); break;
        }

        _records[id] = record;
        var transactions = _transactions.Count;

        (await Standing()).Outcome.Should().Be(IpRenewalWriteOutcome.Refused);

        _transactions.Should().HaveCount(transactions);
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionAbandon);
    }

    [Fact]
    public async Task AWithdrawalRecord_NeverProvesAnAbandon_OfTheSameInstant()
    {
        await DecidedThenEnded(DoNotRenew);
        await Standing();
        var withdrawal = _records.Values.Single(r => r.GetAttributeValue<string>("sprk_actioncode") == "ip-renewal-standing-withdrawn");

        // The row says Abandoned at the withdrawal's own instant, and its only record of that instant is the withdrawal's.
        Stored(IpFactCodes.OutcomeAbandoned, IpRenewalDecisionRules.DecisionAbandon, IpRenewalDecisionRules.ActorStanding);
        Instruct(_rights[Parent], DoNotRenew);
        Row.GetAttributeValue<DateTime>("sprk_decidedon").Should().Be(withdrawal.GetAttributeValue<DateTime>("sprk_decidedon"), "the test's premise");

        Parts(await ReadStanding()).Should().Be((IpRenewalPeriodStanding.Open, null, null));
        IpRenewalDecisionRules.StandingRecordProblem(
            Renewal, null, null, IpRenewalDecisionKey.DoNotRenew, Facts(withdrawal) with { Id = StandingRecordOf(IpRenewalDecisionKey.DoNotRenew) }, Right)
            .Should().NotBeNull("its code is not the decision's, even at the decision's id");
    }

    [Fact]
    public async Task AnAbandonsRecord_NeverProvesAWithdrawal()
    {
        await DecidedThenEnded(DoNotRenew);
        var abandon = Facts(_records.Values.Single());
        var (decision, on) = (Option(Row, "sprk_decision"), Row.GetAttributeValue<DateTime?>("sprk_decidedon"));

        IpRenewalDecisionRules.WithdrawalRecordProblem(Renewal, decision, on, abandon, Right).Should().NotBeNull("its id is not the withdrawal's");
        IpRenewalDecisionRules.WithdrawalRecordProblem(Renewal, decision, on, abandon with { Id = WithdrawalRecordNow() }, Right).Should().NotBeNull("nor is its code");
        IpRenewalDecisionRules.WithdrawalRecordProblem(
            Renewal, decision, on, abandon with { Id = WithdrawalRecordNow(), ActionCode = "ip-renewal-standing-withdrawn" }, Right).Should().BeNull("the control");
    }
}
