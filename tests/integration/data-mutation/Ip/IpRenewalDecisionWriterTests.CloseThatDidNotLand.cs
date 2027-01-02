using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: a close by hand whose Decision Record was stored and whose row was not written, and what the next attempts do when a payment of the
/// period moved in between. Only the record that the row holds counts as a close.
/// </summary>
public sealed partial class IpRenewalDecisionWriterTests
{
    private const string PaymentWas = "A payment for this period was under way. Closing the period did not stop it.";

    /// <summary>A close whose record is stored and whose row write fails; a minute later.</summary>
    private async Task<IpPeriodCloseFacts> ACloseThatDoesNotLand()
    {
        _beforeApply = () => throw new TimeoutException("scripted");
        IsNotConfirmed(RefusalIn(await SendPeriodClose()));
        _beforeApply = null;
        _time.Advance(TimeSpan.FromMinutes(1));
        return CloseIn(_recordStore.Created[^1]);
    }

    private static IpPeriodCloseFacts CloseIn(Entity record) => IpPeriodCloseRecords.StatedFactsOf(record).Should().BeOfType<IpPeriodCloseFacts>().Subject;

    private void ThePaymentMovesTo(long step)
    {
        Row["sprk_pipeline"] = new OptionSetValue((int)step);
        Row.RowVersion = IpRenewalPeriodWriterTests.NextVersion(Row.RowVersion);
    }

    [Theory]
    [InlineData(IpRenewalDecisionRules.PipelineReminderSent, IpRenewalDecisionRules.PipelinePaidAwaitingReceipt, PaymentWas)]
    [InlineData(IpRenewalDecisionRules.PipelineInstructedToPay, IpRenewalDecisionRules.PipelineReminderSent, PaymentWas)]
    [InlineData(IpRenewalDecisionRules.PipelineReminderSent, IpRenewalDecisionRules.PipelineInstructedToPay, null)]
    public async Task ACloseThatDidNotLand_ThenAPaymentThatMoved_TheRowHoldsTheSecondRecord_AndARepeatSaysWhatThatOneSays(long first, long second, string? notice)
    {
        await APaymentAt(first);
        var lost = await ACloseThatDoesNotLand();
        ThePaymentMovesTo(second);
        var seen = Row.RowVersion;

        var closed = Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose(seen: seen));
        _time.Advance(TimeSpan.FromMinutes(1));
        var again = Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose(seen: seen));

        closed.Should().Be(new IpRenewalByHand.PeriodClosed(Renewal, OtherChannel, AlreadyRecorded: false, FollowUp: null, notice));
        again.Should().Be(closed with { AlreadyRecorded = true });
        _recordStore.Created.Should().HaveCount(2);
        var held = CloseIn(_recordStore.Created[1]);
        (held.RecordId == lost.RecordId, held.PriorPaymentStep == lost.PriorPaymentStep).Should().Be((false, false));
        DecidedOn.Should().Be(held.DecidedOnToWrite!.Value).And.BeAfter(lost.DecidedOnToWrite!.Value);
        _engine.Raises.Should().HaveCount(2).And.OnlyContain(r => ((IpPeriodClosedRaise)r).DecisionRecordId == held.RecordId, "the repeat raises the same close");
    }

    [Theory]
    [InlineData(IpRenewalDecisionRules.PipelineReminderSent, IpRenewalDecisionRules.PipelinePaidAwaitingReceipt, PaymentWas)]
    [InlineData(IpRenewalDecisionRules.PipelineInstructedToPay, IpRenewalDecisionRules.PipelineReminderSent, null)]
    public async Task APaymentThatMovesBack_BeforeTheThirdAttempt_TheCloseGoesThroughWithTheFirstRecord(long first, long second, string? notice)
    {
        await APaymentAt(first);
        var earliest = await ACloseThatDoesNotLand();
        ThePaymentMovesTo(second);
        await ACloseThatDoesNotLand();
        ThePaymentMovesTo(first);
        var seen = Row.RowVersion;

        var closed = Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose(seen: seen));

        (closed.PaymentNotice, closed.FollowUp).Should().Be((notice, null));
        _recordStore.Created.Should().HaveCount(2, "the first attempt's record is found");
        DecidedOn.Should().Be(earliest.DecidedOnToWrite!.Value);
        _engine.Raises.Should().ContainSingle().Which.Should().BeOfType<IpPeriodClosedRaise>().Which.DecisionRecordId.Should().Be(earliest.RecordId);
        Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose(seen: seen)).Should().Be(closed with { AlreadyRecorded = true });
    }

    /// <summary>A close that is only a record: the period is open, no mistake can be stated about it, the reader of statements finds nothing, and the engine, whose
    /// events the timeline shows, was told nothing. After the close that landed, a statement and its true outcome are about that one.</summary>
    [Fact]
    public async Task ACloseThatNeverReachedTheRow_IsShownNowhereAsAClose()
    {
        await APaymentAt(IpRenewalDecisionRules.PipelineReminderSent);
        var lost = await ACloseThatDoesNotLand();

        var open = Answered<IpRenewalByHand.PeriodClosePreview>(await Preview());
        (open.Outcome, open.Refusal).Should().Be(("NONE", null));
        Answered<IpRenewalByHand.PeriodDecisionPreview>(await ShowDecision()).Refusal.Should().BeNull();
        (await ShownNow()).StatementRefusal!.Code.Should().Be(IpErrorCodes.RenewalMistakeNotApplicable);
        await IsRefusedWithNothingWritten(() => SendStatement(), 409, IpErrorCodes.RenewalMistakeNotApplicable);
        await NothingIsStated();
        (await OverTheStoredRecords().Mistakes.RightsWithRecordsAsync(10, default)).Rights.Should().BeEmpty();
        _engine.Raises.Should().BeEmpty();

        ThePaymentMovesTo(IpRenewalDecisionRules.PipelinePaidAwaitingReceipt);
        Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose());
        var held = CloseIn(_recordStore.Created[^1]);
        await NothingIsStated();
        _time.Advance(TimeSpan.FromMinutes(1));
        var statement = Answered<IpRenewalByHand.MistakeStated>(await SendStatement()).StatementId;

        IpPeriodCloseRecords.StatedFactsOf(_records[statement]).Should().BeOfType<IpMistakeStatementFacts>().Which.MistakenDecidedOn
            .Should().Be(held.DecidedOnToWrite).And.NotBe(lost.DecidedOnToWrite);
        (await ShownNow()).Stated!.StatementId.Should().Be(statement);
        _time.Advance(TimeSpan.FromMinutes(1));
        Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendTrueOutcome(statement, NotPayable)).Outcome.Should().Be(NotPayable);
        var after = await StatementsNow();
        after.InForce.Should().BeEmpty();
        after.Settled.Should().ContainSingle().Which.StatementId.Should().Be(statement);
        _engine.Raises.OfType<IpPeriodClosedRaise>().Should().NotBeEmpty().And.NotContain(r => r.DecisionRecordId == lost.RecordId);

        // The tab of the Decision Records selects none of a period's records, landed or not.
        DecisionActionCatalog.IpPeriodCloseActions.Should().NotBeEmpty();
        SignalReadService.SignalLessKinds.SelectMany(k => k.Codes).Should().NotIntersectWith(DecisionActionCatalog.IpPeriodCloseActions.Select(a => a.Code));
    }

    /// <summary>What a close's record says of who made the decision that the row held, for each of the rows a close meets. None stops the close.</summary>
    [Theory]
    [InlineData("no decision", null, null)]
    [InlineData("undecided", null, null)]
    [InlineData("a person", "PERSON", "c105e000-0000-4000-8000-0000000000b2")]
    [InlineData("an instruction", "INSTRUCTION", null)]
    [InlineData("an instruction and a person", "INSTRUCTION", null)]
    [InlineData("a person who is not named", "PERSON", "NOT_STATED")]
    [InlineData("nobody", "NOT_STATED", "NOT_STATED")]
    [InlineData("an unknown actor", "NOT_STATED", "c105e000-0000-4000-8000-0000000000b2")]
    public async Task AClose_RecordsWhoDecidedBefore_AndShowsItNowhere(string held, string? actor, string? by)
    {
        TheRowSaysWhoDecided(held);
        var seen = Row.RowVersion;
        static string Said<T>(IResult answer) => JsonSerializer.Serialize(Answered<T>(answer));
        var shown = Said<IpRenewalByHand.PeriodClosePreview>(await Preview());
        var closed = await SendPeriodClose(seen: seen);
        _time.Advance(TimeSpan.FromMinutes(1));
        var again = await SendPeriodClose(seen: seen);

        Answered<IpRenewalByHand.PeriodClosed>(again).Should().Be(Answered<IpRenewalByHand.PeriodClosed>(closed) with { AlreadyRecorded = true });
        var record = _recordStore.Created.Should().ContainSingle().Subject;
        var facts = CloseIn(record);
        (facts.PriorActor, facts.PriorDecidedBy).Should().Be((actor, by));
        record.GetAttributeValue<string>("sprk_factsnapshot").Contains("\"priorActor\"", StringComparison.Ordinal).Should().Be(actor is not null);
        foreach (var said in new[] { shown, Said<IpRenewalByHand.PeriodClosed>(closed), Said<IpRenewalByHand.PeriodClosed>(again) }.Concat(_log.Messages).Concat(_handLog.Messages))
            said.Should().NotContainAny(Ben.ToString("D"), "priorDecidedBy", "NOT_STATED", "INSTRUCTION");
        _engine.Raises.Select(r => r.ToString()).Should().NotContain(r => r!.Contains(Ben.ToString("D")));
    }

    /// <summary>Puts a Hold on the row, or no decision, with what it says of who made it.</summary>
    private void TheRowSaysWhoDecided(string held)
    {
        if (held == "no decision")
            return;
        Row["sprk_decision"] = new OptionSetValue((int)(held == "undecided" ? IpRenewalDecisionRules.DecisionUndecided : IpRenewalDecisionRules.DecisionHold));
        Row["sprk_decidedon"] = At.UtcDateTime.AddDays(-1);
        Row["sprk_decidedbyid"] = held is "a person who is not named" or "nobody" or "an instruction" ? null : new EntityReference("systemuser", Ben);
        Row["sprk_decisionactor"] = held switch
        {
            "nobody" or "undecided" => null,
            "an unknown actor" => new OptionSetValue(7),
            "an instruction" or "an instruction and a person" => new OptionSetValue((int)IpRenewalDecisionRules.ActorStanding),
            _ => new OptionSetValue((int)IpRenewalDecisionRules.ActorUser),
        };
    }

    /// <summary>What a change's record says of who made the decision before it: the same as a close's. None stops the change, and a repeat after a write that did not
    /// land finds the record.</summary>
    [Theory]
    [InlineData("no decision", null, null)]
    [InlineData("undecided", null, null)]
    [InlineData("a person", "PERSON", "c105e000-0000-4000-8000-0000000000b2")]
    [InlineData("an instruction", "INSTRUCTION", null)]
    [InlineData("an instruction and a person", "INSTRUCTION", null)]
    [InlineData("a person who is not named", "PERSON", "NOT_STATED")]
    [InlineData("nobody", "NOT_STATED", "NOT_STATED")]
    [InlineData("an unknown actor", "NOT_STATED", "c105e000-0000-4000-8000-0000000000b2")]
    public async Task AChange_RecordsWhoDecidedBefore_AndShowsItNowhere(string held, string? actor, string? by)
    {
        TheRowSaysWhoDecided(held);
        var seen = Row.RowVersion;
        static string Said<T>(IResult answer) => JsonSerializer.Serialize(Answered<T>(answer));
        var shown = Said<IpRenewalByHand.PeriodDecisionPreview>(await ShowDecision());
        _beforeApply = () => throw new TimeoutException("scripted");
        RefusalIn(await SendDecision("PAY", seen: seen)).Code.Should().Be(IpErrorCodes.CheckFailed);
        _beforeApply = null;
        _time.Advance(TimeSpan.FromMinutes(1));

        var changed = await SendDecision("PAY", seen: seen);
        var again = await SendDecision("PAY", seen: seen);

        Answered<IpRenewalByHand.DecisionChanged>(changed).AlreadyRecorded.Should().BeFalse();
        Answered<IpRenewalByHand.DecisionChanged>(again).AlreadyRecorded.Should().BeTrue();
        var facts = ChangeIn(_recordStore.Created.Should().ContainSingle().Subject);
        (facts.PriorActor, facts.PriorDecidedBy).Should().Be((actor, by));
        foreach (var said in new[] { shown, Said<IpRenewalByHand.DecisionChanged>(changed), Said<IpRenewalByHand.DecisionChanged>(again) }.Concat(_log.Messages).Concat(_handLog.Messages))
            said.Should().NotContainAny(Ben.ToString("D"), "priorDecidedBy", "NOT_STATED");
    }

    /// <summary>The record of the first attempt does not say who decided before. The same close goes through with it.</summary>
    [Fact]
    public async Task ACloseThatDidNotLand_WhoseRecordDoesNotSayWhoDecidedBefore_GoesThroughWithThatRecord()
    {
        await APaymentAt(IpRenewalDecisionRules.PipelineInstructedToPay);
        var lost = await ACloseThatDoesNotLand();
        lost.PriorActor.Should().NotBeNull();
        _recordStore.Created[0]["sprk_factsnapshot"] = IpPeriodCloseSamples.SnapshotOf(lost with { PriorActor = null, PriorDecidedBy = null });
        var seen = Row.RowVersion;

        var closed = Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose(seen: seen));
        var again = Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose(seen: seen));

        again.Should().Be(closed with { AlreadyRecorded = true });
        CloseIn(_recordStore.Created.Should().ContainSingle().Subject).PriorActor.Should().BeNull();
        DecidedOn.Should().Be(lost.DecidedOnToWrite!.Value);
    }

    private async Task NothingIsStated()
    {
        var statements = await StatementsNow();
        statements.InForce.Should().BeEmpty();
        statements.Settled.Concat(statements.SettledNotTrusted).Should().BeEmpty();
    }
}
