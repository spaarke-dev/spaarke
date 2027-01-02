using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand (slice S3): the entry for a person's close. The record is written first, as
/// <c>DecisionRecordWriter</c> writes it, and the entry judges it with the row under the right's lease.
/// </summary>
public sealed partial class IpRenewalDecisionWriterTests
{
    private static readonly Guid Ann = IpPeriodCloseSamples.Person;
    private static readonly Guid Ben = IpPeriodCloseSamples.OtherPerson;
    private const string Why = "the annuity service paid it, secret-qwop";
    private const string OtherChannel = IpRenewalDecisionKey.OutcomePaidOtherChannel;
    private const string NotPayable = IpRenewalDecisionKey.OutcomeNotPayable;

    /// <summary>The facts of a close of the row as it stands, with the decided-on the record writer states.</summary>
    private IpPeriodCloseFacts CloseFacts(string outcome = OtherChannel, Guid? by = null, string reason = Why)
    {
        var row = IpRenewalDecisionWriter.RowOf(Row);
        var (actor, decidedBy) = IpRenewalDecisionRules.DecidedBefore(row);
        return new IpPeriodCloseFacts(
            Renewal, Right, null, 4, row.CreatedOn!.Value, IpRenewalDecisionKey.OutcomeText(row.Outcome), IpRenewalDecisionKey.PriorText(row.Decision),
            row.DecidedOn, row.DueDate!.Value, row.GraceEnd ?? row.DueDate.Value, outcome, by ?? Ann, IpPeriodCloseRecords.HashOf(reason))
        {
            DecidedOnToWrite = IpRenewalDecisionKey.NextDecidedOn(_time.GetUtcNow().UtcDateTime, row.DecidedOn),
            PriorPaymentStep = IpRenewalDecisionRules.PaymentStepOf(row),
            PriorActor = actor,
            PriorDecidedBy = decidedBy,
        };
    }

    /// <summary>Stores the record of <paramref name="facts"/> as the record writer would.</summary>
    private Entity Recorded(IpPeriodRecordFacts facts, Guid? person = null)
    {
        var record = IpPeriodCloseSamples.Record(facts, person);
        return _records[record.Id] = record;
    }

    private Task<IpRenewalWriteResult> SendClose(IpPeriodCloseFacts facts, string? seen = null) => Writer().RecordPersonCloseAsync(
        IpRenewalDecisionInput.ForPersonClose(Renewal, facts.Outcome, facts.RecordId, seen ?? Row.RowVersion), MayWrite, CancellationToken.None);

    private Task<IpRenewalWriteResult> ClosePeriod(string outcome = OtherChannel, Guid? by = null)
    {
        var facts = CloseFacts(outcome, by);
        Recorded(facts);
        return SendClose(facts);
    }

    private static void Is(IpRenewalWriteResult result, IpRenewalWriteOutcome outcome, string code) =>
        result.Should().Be(new IpRenewalWriteResult(outcome, Renewal, code, IpRenewalPeriodStanding.Open));

    /// <summary>Runs <paramref name="call"/> and expects this answer and an untouched row.</summary>
    private async Task WritesNothing(Func<Task<IpRenewalWriteResult>> call, IpRenewalWriteOutcome outcome, string code)
    {
        var (before, sent) = (_renewals.TryGetValue(Renewal, out var row) ? Copy(row) : null, _transactions.Count);

        Is(await call(), outcome, code);

        _transactions.Should().HaveCount(sent);
        if (before is not null)
            (Row.RowVersion, Row.Attributes).Should().BeEquivalentTo((before.RowVersion, before.Attributes));
    }

    private Task IsRefused(Func<Task<IpRenewalWriteResult>> call, string code) => WritesNothing(call, IpRenewalWriteOutcome.Refused, code);

    private Task IsRetryable(Func<Task<IpRenewalWriteResult>> call, string code) => WritesNothing(call, IpRenewalWriteOutcome.Unavailable, code);

    public static TheoryData<string, string?, long> OpenPeriods
    {
        get
        {
            var data = new TheoryData<string, string?, long>();
            foreach (var (outcome, stored) in new[] { (OtherChannel, IpFactCodes.OutcomePaidOtherChannel), (NotPayable, IpFactCodes.OutcomeNotPayable) })
            {
                foreach (var decision in new[] { null, IpRenewalDecisionKey.Pay, IpRenewalDecisionKey.Hold })
                    data.Add(outcome, decision, stored);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(OpenPeriods))]
    public async Task APersonsClose_WritesTheOutcomeAndWhoAndWhen_AndLeavesAnEarlierDecisionAsItWas(string outcome, string? decision, long stored)
    {
        if (decision is not null)
            await Decide(decision, SecretReason);
        var before = Copy(Row);
        var facts = CloseFacts(outcome);
        Recorded(facts);

        Is(await SendClose(facts), IpRenewalWriteOutcome.Written, IpRenewalDecisionRules.WrittenCode);

        Option(Row, "sprk_outcome").Should().Be(stored);
        Row.GetAttributeValue<EntityReference>("sprk_decidedbyid").Id.Should().Be(Ann);
        Row.GetAttributeValue<DateTime>("sprk_decidedon").Should().Be(facts.DecidedOnToWrite);
        Row.Contains("sprk_pipeline").Should().BeFalse("a closed period waits for nothing");
        foreach (var column in new[] { "sprk_decision", "sprk_decisionactor", "sprk_decisionreason", "sprk_paidon" })
            Row.GetAttributeValue<object>(column).Should().BeEquivalentTo(before.GetAttributeValue<object>(column), column);
        var update = _transactions[^1].Should().ContainSingle().Which.Should().BeOfType<UpdateRequest>().Subject;
        update.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
        update.Target.Attributes.Keys.Should().BeEquivalentTo("sprk_outcome", "sprk_decidedbyid", "sprk_decidedon", "sprk_pipeline");
        _log.Messages.Should().NotContain(m => m.Contains("secret-qwop") || m.Contains(SecretReason));
    }

    [Theory]
    [InlineData("paid", IpRenewalDecisionRules.DecisionClosedCode)]
    [InlineData("paid by another channel", IpRenewalDecisionRules.DecisionClosedCode)]
    [InlineData("not payable", IpRenewalDecisionRules.DecisionClosedCode)]
    [InlineData("cancelled", IpRenewalDecisionRules.DecisionClosedCode)]
    [InlineData("abandoned", IpRenewalDecisionRules.DecisionClosedCode)]
    [InlineData("the current decision is an Abandon", IpRenewalDecisionRules.DecisionClosedCode)]
    [InlineData("the pipeline is lapsed", IpRenewalDecisionRules.DecisionClosedCode)]
    [InlineData("a reinstatement leaves it behind", IpRenewalDecisionRules.DecisionClosedCode)]
    [InlineData("the right is inactive", IpRenewalDecisionRules.NotFoundCode)]
    [InlineData("the right is closed", IpRenewalDecisionRules.NotFoundCode)]
    [InlineData("a person created the row", IpRenewalDecisionRules.NotFoundCode)]
    [InlineData("there is no row", IpRenewalDecisionRules.NotFoundCode)]
    [InlineData("the row does not count", IpRenewalPeriodRules.HistoryUnreadableCode)]
    [InlineData("the reinstatement is not trusted", IpRenewalPeriodRules.ReinstatementNotTrustedCode)]
    public async Task APeriodThatIsNotOpen_TakesNoClose(string why, string code)
    {
        var facts = CloseFacts();
        Recorded(facts);
        void Outcome(long value) => Row["sprk_outcome"] = new OptionSetValue((int)value);
        switch (why)
        {
            case "paid": Outcome(IpFactCodes.OutcomePaid); break;
            case "paid by another channel": Outcome(IpFactCodes.OutcomePaidOtherChannel); break;
            case "not payable": Outcome(IpFactCodes.OutcomeNotPayable); break;
            case "cancelled": Outcome(IpFactCodes.OutcomeCancelled); break;
            case "abandoned": Outcome(IpFactCodes.OutcomeAbandoned); break;
            case "the current decision is an Abandon": Row["sprk_decision"] = new OptionSetValue((int)IpRenewalDecisionRules.DecisionAbandon); break;
            case "the pipeline is lapsed": Row["sprk_pipeline"] = new OptionSetValue((int)IpRenewalDecisionRules.PipelineLapsed); break;
            case "a reinstatement leaves it behind": Reinstated(4); break;
            case "the reinstatement is not trusted": IpReinstatementSamples.ChangedForAPerson(Reinstated(4)); break;
            case "the right is inactive": _rights[Right]["statecode"] = new OptionSetValue(1); break;
            case "the right is closed": CloseRight("SOLD"); break;
            case "a person created the row": Row["createdby"] = new EntityReference("systemuser", Person); break;
            case "there is no row": _renewals.Clear(); break;
            case "the row does not count": Row["createdonbehalfby"] = new EntityReference("systemuser", Person); break;
        }

        await IsRefused(() => SendClose(facts, "1"), code);
    }

    [Fact]
    public async Task AReinstatementThatDoesNotReachThePeriod_LeavesItOpenForAClose_AndOneThatCannotBeReadIsARetry()
    {
        Reinstated(3);
        var facts = CloseFacts();
        Recorded(facts);
        _reinstatementFault = new TimeoutException("scripted");

        await IsRetryable(() => SendClose(facts), IpRenewalPeriodRules.ReinstatementUnavailableCode);

        _reinstatementFault = null;
        (await SendClose(facts)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
    }

    [Fact]
    public async Task ARowOfAnotherVersionThanThePersonSaw_TakesNoClose()
    {
        var facts = CloseFacts();
        Recorded(facts);
        Row["sprk_officetimezone"] = "Europe/Berlin"; // nothing the rules look at
        Row.RowVersion = "2";

        await IsRetryable(() => SendClose(facts, "1"), IpRenewalDecisionRules.ChangedCode);
        (await SendClose(facts, "2")).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
    }

    [Theory]
    [InlineData("the outcome")]
    [InlineData("the decision")]
    [InlineData("the decided-on")]
    [InlineData("the due date")]
    [InlineData("the last payable date")]
    [InlineData("a payment under way")]
    [InlineData("no payment under way")]
    [InlineData("another step of the payment")]
    [InlineData("a decided-on that is not later")]
    [InlineData("who decided")]
    [InlineData("the person who decided")]
    public async Task ARecordMadeFromAnotherStateOfTheRow_IsARetry(string differs)
    {
        await Decide(IpRenewalDecisionKey.Pay);
        if (differs is "no payment under way" or "another step of the payment")
            Row["sprk_pipeline"] = new OptionSetValue((int)IpRenewalDecisionRules.PipelineReminderSent);
        var facts = CloseFacts();
        facts = differs switch
        {
            "the outcome" => facts with { PriorOutcome = "ON_HOLD" },
            "the decision" => facts with { PriorDecision = IpRenewalDecisionKey.Hold },
            "the decided-on" => facts with { PriorDecidedOn = facts.PriorDecidedOn!.Value.AddSeconds(-1) },
            "the due date" => facts with { DueDate = facts.DueDate.AddDays(1) },
            "the last payable date" => facts with { LastPayableDate = facts.LastPayableDate.AddDays(1) },
            "a payment under way" or "another step of the payment" => facts with { PriorPaymentStep = "PAID_AWAITING_RECEIPT" },
            "no payment under way" => facts with { PriorPaymentStep = null },
            "who decided" => facts with { PriorActor = IpRenewalDecisionKey.ActorInstruction, PriorDecidedBy = null },
            "the person who decided" => facts with { PriorDecidedBy = Ben.ToString("D") },
            _ => facts with { PriorDecidedOn = null, DecidedOnToWrite = facts.PriorDecidedOn },
        };
        Recorded(facts);

        await IsRetryable(() => SendClose(facts), IpRenewalDecisionRules.ChangedCode);
    }

    [Theory]
    [InlineData("there is none")]
    [InlineData("another period's")]
    [InlineData("another right's")]
    [InlineData("another outcome's")]
    [InlineData("a statement's")]
    [InlineData("a changed decision's")]
    [InlineData("it names another person")]
    [InlineData("a person changed it")]
    [InlineData("another identity wrote it")]
    public async Task ARecordThatIsNotThisCloses_WritesNothing(string what)
    {
        var facts = CloseFacts();
        IpPeriodRecordFacts stored = what switch
        {
            "another period's" => facts with { RenewalId = IpRenewalRowId.RowIdOf(Right, null, 5), PeriodNumber = 5 },
            "another right's" => facts with { RenewalId = IpRenewalRowId.RowIdOf(OtherRight, null, 4), RightId = OtherRight },
            "another outcome's" => facts with { Outcome = NotPayable },
            "a statement's" => IpPeriodCloseSamples.Mistake(Right),
            "a changed decision's" => IpPeriodCloseSamples.Change(right: Right, toWrite: facts.DecidedOnToWrite),
            _ => facts,
        };
        if (what != "there is none")
        {
            var record = Recorded(stored);
            switch (what)
            {
                case "it names another person": record["sprk_confirmedby"] = new EntityReference("systemuser", Ben); break;
                case "a person changed it": IpReinstatementSamples.ChangedForAPerson(record); break;
                case "another identity wrote it": record["createdby"] = new EntityReference("systemuser", Me); break;
            }
        }

        await IsRefused(
            () => Writer().RecordPersonCloseAsync(IpRenewalDecisionInput.ForPersonClose(Renewal, OtherChannel, stored.RecordId, Row.RowVersion), MayWrite, CancellationToken.None),
            IpRenewalDecisionRules.DecisionRecordInvalidCode);
    }

    [Fact]
    public async Task ARecordThatCannotBeCheckedNow_IsARetry_AndTheServersConfigurationIsLoggedAsAnError()
    {
        var facts = CloseFacts();
        // Another identity than the writer changed it last, and this server knows no identity of its own.
        Recorded(facts)["modifiedby"] = new EntityReference("systemuser", Me);

        await IsRetryable(() => SendClose(facts), IpRenewalDecisionRules.UnavailableCode);

        _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error && e.Message.Contains("application_decision_record.no_bff_identity")
                                                 && e.Message.Contains(facts.RecordId.ToString("D")));
    }

    /// <summary>The period's row, deleted and created again with the same data.</summary>
    private void CreateTheRowAgain() => _renewals[Renewal] = RowAt(Renewal, Right, Me, IpPeriodCloseSamples.RowCreatedAt.AddSeconds(1));

    [Theory]
    [InlineData("written", "nothing")]
    [InlineData("written", "the row was closed again")]
    [InlineData("written", "the row was closed again at the same second")]
    [InlineData("written", "the right was closed")]
    [InlineData("not written", "nothing")]
    [InlineData("not written", "a decision was made")]
    public async Task ARecordOfAnEarlierRow_IsRefusedForGood(string close, string since)
    {
        var facts = CloseFacts();
        Recorded(facts);
        if (close == "written")
            (await SendClose(facts, "1")).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        CreateTheRowAgain();
        switch (since)
        {
            case "the row was closed again": (await ClosePeriod()).Outcome.Should().Be(IpRenewalWriteOutcome.Written); break;
            case "the row was closed again at the same second":
                (await ClosePeriod()).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
                Row["sprk_decidedon"] = facts.DecidedOnToWrite; // the row then holds all that the old record names
                break;
            case "the right was closed": CloseRight("SOLD"); break;
            case "a decision was made": await Decide(IpRenewalDecisionKey.Pay); break;
        }

        foreach (var seen in new[] { "1", Row.RowVersion, "another" })
            await IsRefused(() => SendClose(facts, seen), IpRenewalDecisionRules.RecordOfEarlierRowCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheSameCloseOfARowCreatedAgain_IsAnotherRecord_AndClosesThePeriod(bool stated)
    {
        var earlier = CloseFacts();
        Recorded(earlier);
        await SendClose(earlier);
        if (stated)
        {
            Stated();
            (await InForce()).Should().ContainSingle();
        }

        CreateTheRowAgain();
        var again = CloseFacts() with { DecidedOnToWrite = earlier.DecidedOnToWrite!.Value.AddSeconds(1) }; // as the record writer states it
        (again with { RowCreatedOn = earlier.RowCreatedOn }).RecordId.Should().Be(earlier.RecordId, "the person, the reason, the dates and the outcome are the same");
        again.RecordId.Should().NotBe(earlier.RecordId);
        Recorded(again);

        Is(await SendClose(again), IpRenewalWriteOutcome.Written, IpRenewalDecisionRules.WrittenCode);

        Option(Row, "sprk_outcome").Should().Be(IpFactCodes.OutcomePaidOtherChannel);
        (await InForce()).Should().BeEmpty("nobody stated a mistake about this row");
        await WritesNothing(() => SendClose(again), IpRenewalWriteOutcome.AlreadyWritten, IpRenewalDecisionRules.AlreadyWrittenCode);
    }

    [Fact]
    public async Task TheSameCloseAgain_IsAlreadyWritten_WhateverVersionItNames()
    {
        var facts = CloseFacts();
        Recorded(facts);
        (await SendClose(facts, "1")).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        foreach (var seen in new[] { "1", Row.RowVersion })
        {
            await WritesNothing(() => SendClose(facts, seen), IpRenewalWriteOutcome.AlreadyWritten, IpRenewalDecisionRules.AlreadyWrittenCode);
        }

        CloseRight("SOLD"); // the answer about a write that happened stays the same
        await WritesNothing(() => SendClose(facts, "1"), IpRenewalWriteOutcome.AlreadyWritten, IpRenewalDecisionRules.AlreadyWrittenCode);
    }

    [Theory]
    [InlineData(OtherChannel)] // the same answer
    [InlineData(NotPayable)]
    public async Task TwoPeopleWhoCloseThePeriodAtTheSameMoment_OneIsWritten_AndTheOtherIsNeverToldAlreadyWritten(string second)
    {
        var (ann, ben) = (CloseFacts(), CloseFacts(second, Ben));
        ann.DecidedOnToWrite.Should().Be(ben.DecidedOnToWrite, "both records are made before either row write");
        Recorded(ann);
        Recorded(ben);

        (await SendClose(ann, "1")).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        await IsRetryable(() => SendClose(ben, "1"), IpRenewalDecisionRules.ChangedCode);
        await IsRefused(() => SendClose(ben), IpRenewalDecisionRules.DecisionClosedCode);

        Row.GetAttributeValue<EntityReference>("sprk_decidedbyid").Id.Should().Be(Ann);
    }

    [Fact]
    public async Task OnePersonWithTwoAnswersAtTheSameMoment_IsToldThatOnlyTheFirstWasWritten()
    {
        var (first, second) = (CloseFacts(), CloseFacts(NotPayable));
        first.DecidedOnToWrite.Should().Be(second.DecidedOnToWrite);
        Recorded(first);
        Recorded(second);

        (await SendClose(first, "1")).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        await IsRetryable(() => SendClose(second, "1"), IpRenewalDecisionRules.ChangedCode);
    }

    [Fact]
    public async Task ACloseSentAgain_AfterTheSamePersonRecordedTheSameOutcomeAsTheTrueOne_IsNotAlreadyWritten()
    {
        var close = CloseFacts();
        Recorded(close);
        await SendClose(close, "1");
        (await Settle(Answer(Stated(), OtherChannel, Ann))).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        await IsRefused(() => SendClose(close), IpRenewalDecisionRules.DecisionClosedCode);
    }

    [Fact]
    public async Task ARecordThatStatesNoTimeForTheRow_WritesNothing()
    {
        var facts = CloseFacts() with { DecidedOnToWrite = null };
        Recorded(facts);

        await IsRefused(() => SendClose(facts), IpRenewalDecisionRules.DecisionRecordInvalidCode);

        var verdict = IpRenewalDecisionRules.Decide(
            IpRenewalDecisionInput.ForPersonClose(Renewal, OtherChannel, facts.RecordId, "1"), IpRenewalDecisionWriter.RowOf(Row), Ann, At.UtcDateTime, record: facts);
        (verdict.Kind, verdict.Code).Should().Be((IpRenewalDecisionVerdictKind.Refuse, IpRenewalDecisionRules.ChangedCode));
    }

    [Fact]
    public async Task AnotherWriteBetweenTheReadAndTheUpdate_IsNeverOverwritten_AndTheLeaseIsNeeded()
    {
        var facts = CloseFacts();
        Recorded(facts);
        _beforeApply = () =>
        {
            _beforeApply = null;
            Row.RowVersion = "7";
        };

        Is(await SendClose(facts, "1"), IpRenewalWriteOutcome.Unavailable, IpRenewalDecisionRules.ChangedCode);
        Row.Contains("sprk_outcome").Should().BeFalse();

        _lease.LoseOnRenew = _lease.Renewals + 1;
        await IsRetryable(() => SendClose(facts), IpRenewalDecisionRules.LeaseLostCode);
    }

    [Fact]
    public async Task EachEntryByHand_TakesOnlyItsOwnInput()
    {
        var close = IpRenewalDecisionInput.ForPersonClose(Renewal, OtherChannel, Guid.NewGuid(), "1");
        var correction = IpRenewalDecisionInput.ForCorrection(Renewal, OtherChannel, Guid.NewGuid(), Guid.NewGuid(), Why, "1");

        await IsRefused(() => Writer().RecordPersonCloseAsync(correction, MayWrite, CancellationToken.None), IpRenewalDecisionRules.PayloadInvalidCode);
        await IsRefused(() => Writer().RecordCorrectedOutcomeAsync(close, MayWrite, CancellationToken.None), IpRenewalDecisionRules.PayloadInvalidCode);
        foreach (var input in new[] { close, correction })
        {
            await IsRefused(() => Writer().RecordOutcomeAsync(input, CancellationToken.None), IpRenewalDecisionRules.PayloadInvalidCode);
            await IsRefused(() => Writer().RecordClosureDecisionAsync(input, CancellationToken.None), IpRenewalDecisionRules.PayloadInvalidCode);
            await IsRefused(() => Writer().RecordStandingDecisionAsync(input, CancellationToken.None), IpRenewalDecisionRules.PayloadInvalidCode);
        }
    }

    [Fact]
    public void AnInputByHand_NamesARenewalARecordAnOutcomeItsEntryTakes_AndTheVersionSeen()
    {
        var id = Guid.NewGuid();
        Action[] wrong =
        [
            () => IpRenewalDecisionInput.ForPersonClose(Guid.Empty, OtherChannel, id, "1"),
            () => IpRenewalDecisionInput.ForPersonClose(id, OtherChannel, Guid.Empty, "1"),
            () => IpRenewalDecisionInput.ForPersonClose(id, OtherChannel, id, " "),
            () => IpRenewalDecisionInput.ForPersonClose(id, IpRenewalDecisionKey.OutcomePaid, id, "1"),
            () => IpRenewalDecisionInput.ForPersonClose(id, IpRenewalDecisionKey.OutcomeAbandoned, id, "1"),
            () => IpRenewalDecisionInput.ForCorrection(id, "CANCELLED", id, id, Why, "1"),
            () => IpRenewalDecisionInput.ForCorrection(id, OtherChannel, Guid.Empty, id, Why, "1"),
            () => IpRenewalDecisionInput.ForCorrection(id, OtherChannel, id, id, Why, ""),
        ];

        wrong.Should().AllSatisfy(make => make.Should().Throw<ArgumentException>());
        IpRenewalDecisionKey.TrueOutcomes.Should().AllSatisfy(o => IpRenewalDecisionInput.ForCorrection(id, o, id, id, null, "1").Outcome.Should().Be(o));
    }
}
