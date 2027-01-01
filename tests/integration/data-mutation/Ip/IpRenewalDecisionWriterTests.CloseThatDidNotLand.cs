using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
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

    private async Task NothingIsStated()
    {
        var statements = await StatementsNow();
        statements.InForce.Should().BeEmpty();
        statements.Settled.Concat(statements.SettledNotTrusted).Should().BeEmpty();
    }
}
