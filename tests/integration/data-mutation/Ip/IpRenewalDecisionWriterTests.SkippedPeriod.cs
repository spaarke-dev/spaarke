using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// Rules-engine task 405d: the outcome entry takes a payment on a period that lapsed when the right's latest reinstatement is trusted and covers it, and the
/// right is not closed as lapsed now. The closure and the standing entry refuse the period as before.
/// </summary>
public sealed partial class IpRenewalDecisionWriterTests
{
    private static readonly Guid GraceTask4 = Guid.Parse("06400000-0000-4000-8000-0000000000e5");
    private static readonly DateOnly PaidOn = new(2026, 5, 20);

    private readonly List<Entity> _reinstatements = [];
    private readonly List<QueryExpression> _reinstatementSearches = [];
    private Exception? _reinstatementFault;

    private EntityCollection Reinstatements(QueryExpression query)
    {
        _reinstatementSearches.Add(query);
        // The search is by right and creator, so it answers the records of a period closed by hand as well.
        return _reinstatementFault is { } fault
            ? throw fault
            : new EntityCollection(_reinstatements.Concat(_records.Values.Where(r => InMemoryEntityWorld.Matches(r, query.Criteria))).Select(Copy).ToList());
    }

    private Entity Reinstated(int? lapsedPeriod)
    {
        var record = IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Right, lapsedPeriod));
        _reinstatements.Add(record);
        return record;
    }

    private void TheRowLapsed()
    {
        Row["sprk_pipeline"] = new OptionSetValue((int)IpRenewalDecisionRules.PipelineLapsed);
        _confirmation.Known.Add((Task4, Right, 4));
        _confirmation.Known.Add((GraceTask4, Right, 4));
    }

    private Task<IpRenewalWriteResult> Pay(DateOnly? on = null, Guid? task = null) =>
        Writer().RecordOutcomeAsync(IpRenewalDecisionInput.ForOutcome(Renewal, on ?? PaidOn, task ?? Task4, At), CancellationToken.None);

    private async Task PayIsRefused(string code)
    {
        var before = Copy(Row);

        (await Pay()).Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, Renewal, code, IpRenewalPeriodStanding.Open));

        _transactions.Should().BeEmpty();
        Row.Attributes.Should().BeEquivalentTo(before.Attributes);
    }

    [Theory]
    [InlineData(4)] // the period itself
    [InlineData(6)] // a later one
    public async Task APaymentOnASkippedPeriod_IsWritten_LikeAnyPayment_AndNothingElseChanges(int limit)
    {
        TheRowLapsed();
        Reinstated(limit);
        _rights[Right][IpRenewalPeriodWriter.NextRenewalDateColumn] = new DateTime(2028, 6, 1);
        var later = Spaarke.Dataverse.Ip.IpRenewalRowId.RowIdOf(Right, null, 7);
        _renewals[later] = RowAt(later, Right, Me);
        var (rightBefore, laterBefore) = (Copy(_rights[Right]), Copy(_renewals[later]));

        (await Pay()).Should().Be(new IpRenewalWriteResult(
            IpRenewalWriteOutcome.Written, Renewal, IpRenewalDecisionRules.WrittenCode, IpRenewalPeriodStanding.Open));

        Option(Row, "sprk_outcome").Should().Be(IpFactCodes.OutcomePaid);
        Option(Row, "sprk_pipeline").Should().Be(IpRenewalDecisionRules.PipelinePaidAwaitingReceipt);
        Row.GetAttributeValue<DateTime>("sprk_paidon").Should().Be(new DateTime(2026, 5, 20));
        _transactions.Should().ContainSingle().Which.Should().ContainSingle().Which.Should().BeOfType<Microsoft.Xrm.Sdk.Messages.UpdateRequest>()
            .Which.Target.Attributes.Keys.Should().BeEquivalentTo("sprk_outcome", "sprk_pipeline", "sprk_paidon");
        _rights[Right].Attributes.Should().BeEquivalentTo(rightBefore.Attributes);
        _renewals[later].Attributes.Should().BeEquivalentTo(laterBefore.Attributes);
    }

    [Fact]
    public async Task APaymentOnAnOpenPeriodThatDidNotLapse_ReadsNoReinstatement()
    {
        _confirmation.Known.Add((Task4, Right, 4));
        _reinstatementFault = new TimeoutException("scripted");

        (await Pay()).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        _reinstatementSearches.Should().BeEmpty();
    }

    public static TheoryData<string> LapsedPeriodsThatTakeNoPayment => new()
    {
        "no reinstatement", "the period is above the limit", "the reinstatement found no lapsed period", "its block ends above the limit",
        "the right is closed as lapsed", "the right is closed and its reason cannot be read",
    };

    [Theory]
    [MemberData(nameof(LapsedPeriodsThatTakeNoPayment))]
    public async Task APaymentOnALapsedPeriod_OutsideTheReinstatement_IsDecisionClosed(string why)
    {
        TheRowLapsed();
        switch (why)
        {
            case "the period is above the limit": Reinstated(3); break;
            case "the reinstatement found no lapsed period": Reinstated(null); break;
            case "its block ends above the limit":
                Row["sprk_periodscovered"] = 2; // periods 4 and 5
                Reinstated(4);
                break;
            case "the right is closed as lapsed":
                Reinstated(4);
                CloseRight(LapsedReason, IpRenewalDecisionWriter.LapsedClosedReasonCode);
                break;
            case "the right is closed and its reason cannot be read":
                Reinstated(4);
                CloseRight(Guid.NewGuid(), code: null);
                break;
        }

        await PayIsRefused(IpRenewalDecisionRules.DecisionClosedCode);
    }

    [Fact]
    public async Task ARightClosedForAnotherReason_TakesThePaymentOnItsSkippedPeriod()
    {
        TheRowLapsed();
        Reinstated(4);
        CloseRight(OtherReason, "ABANDONED");

        (await Pay()).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
    }

    [Fact]
    public async Task AReinstatementThatIsNotTrusted_RefusesThePayment_WithItsOwnCode()
    {
        TheRowLapsed();
        IpReinstatementSamples.ChangedForAPerson(Reinstated(4));

        await PayIsRefused(IpRenewalPeriodRules.ReinstatementNotTrustedCode);

        _log.Entries.Should().Contain(e => e.Level >= LogLevel.Warning && e.Message.Contains(IpReinstatementRecord.ChangedCode)
                                           && e.Message.Contains(Right.ToString("D")), "the reason is logged");
    }

    [Fact]
    public async Task AReinstatementThatCannotBeRead_IsUnavailable_AndTheRetryWrites()
    {
        TheRowLapsed();
        Reinstated(4);
        _reinstatementFault = new TimeoutException("scripted");

        (await Pay()).Should().Be(new IpRenewalWriteResult(
            IpRenewalWriteOutcome.Unavailable, Renewal, IpRenewalPeriodRules.ReinstatementUnavailableCode, IpRenewalPeriodStanding.Open));
        _transactions.Should().BeEmpty();

        _reinstatementFault = null;
        (await Pay()).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
    }

    [Theory]
    [InlineData(IpFactCodes.OutcomeAbandoned)]
    [InlineData(IpFactCodes.OutcomePaidOtherChannel)]
    [InlineData(100000004L)] // Cancelled
    public async Task ASkippedPeriodWithAnotherOutcome_IsDecisionClosed_AndKeepsIt(long outcome)
    {
        TheRowLapsed();
        Row["sprk_outcome"] = new OptionSetValue((int)outcome);
        Reinstated(4);

        await PayIsRefused(IpRenewalDecisionRules.DecisionClosedCode);
    }

    [Fact]
    public async Task ASecondPaymentByThePeriodsOtherTask_SameDateIsAlreadyWritten_AnotherDateIsRefused()
    {
        TheRowLapsed();
        Reinstated(4);
        (await Pay()).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        (await Pay(task: GraceTask4)).Outcome.Should().Be(IpRenewalWriteOutcome.AlreadyWritten);
        var other = await Pay(PaidOn.AddDays(1), GraceTask4);

        (other.Outcome, other.Code).Should().Be((IpRenewalWriteOutcome.Refused, IpRenewalDecisionRules.DecisionClosedCode));
        _transactions.Should().ContainSingle();
        Row.GetAttributeValue<DateTime>("sprk_paidon").Should().Be(new DateTime(2026, 5, 20));
    }

    /// <summary>A lapsed row that is paid already on this date is already written, before any reinstatement is read.</summary>
    [Fact]
    public async Task ALapsedRowThatHoldsThisPayment_IsAlreadyWritten()
    {
        TheRowLapsed();
        Row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomePaid);
        Row["sprk_paidon"] = new DateTime(2026, 5, 20);

        (await Pay()).Outcome.Should().Be(IpRenewalWriteOutcome.AlreadyWritten);

        _reinstatementSearches.Should().BeEmpty();
        _transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task ALeaseLostBeforeTheWrite_WritesNoPaymentOnASkippedPeriod()
    {
        TheRowLapsed();
        Reinstated(4);
        _lease.LoseOnRenew = 1;

        (await Pay()).Code.Should().Be(IpRenewalDecisionRules.LeaseLostCode);

        _transactions.Should().BeEmpty();
        Row.Contains("sprk_outcome").Should().BeFalse();
    }

    [Fact]
    public async Task TheReinstatement_IsReadUnderTheRightsLease_AndNotForAnUnconfirmedTask()
    {
        TheRowLapsed();
        Reinstated(4);
        _lease.OnAcquire = _ => _reinstatementSearches.Should().BeEmpty();

        (await Pay(task: Guid.NewGuid())).Code.Should().Be(IpRenewalDecisionRules.TaskUnconfirmedCode);
        _reinstatementSearches.Should().BeEmpty();

        (await Pay()).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        _reinstatementSearches.Should().ContainSingle();
    }

    /// <summary>The covered, lapsed period stays closed for a decision: a person's and the standing instruction's.</summary>
    [Fact]
    public async Task ASkippedPeriod_StaysClosedForTheClosureAndTheStandingEntry()
    {
        TheRowLapsed();
        Reinstated(4);
        Instruct(_rights[Right], PayAuto);

        foreach (var decision in IpRenewalDecisionKey.UserDecisions)
        {
            (await Decide(decision, decision == IpRenewalDecisionKey.Abandon ? SecretReason : null)).Should().Be(new IpRenewalWriteResult(
                IpRenewalWriteOutcome.Refused, Renewal, IpRenewalDecisionRules.DecisionClosedCode, IpRenewalPeriodStanding.Open), decision);
        }

        var standing = await Standing();
        (standing.Outcome, standing.Code).Should().Be((IpRenewalWriteOutcome.NotDecided, IpRenewalDecisionRules.DecisionClosedCode));
        _transactions.Should().BeEmpty();
        _standingRecords.Requests.Should().BeEmpty();
        _reinstatementSearches.Should().BeEmpty();
    }
}
