using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// Task 405c with IP task 064: the side of a do-not-renew period that is created, from the standing IP's own W3 and W5 compute over the stored
/// renewal row, right and Decision Record. Nothing in the answer is replaced here.
/// </summary>
public sealed partial class DoNotRenewExecutionTests
{
    [Theory(DisplayName = "405c with IP 064 must-fire: a period W5 reads as finished another way gives neither side, by the same run and by a later one")]
    [InlineData("paid", true)]
    [InlineData("paid", false)]
    [InlineData("not payable", true)]
    [InlineData("cancelled", true)]
    [InlineData("a person's Abandon", true)]
    [InlineData("a person's Abandon", false)]
    [InlineData("lapsed", true)]
    public async Task IpReadsSettled_CreatesNeitherSide(string finished, bool sameRun)
    {
        var plan = WithGrace(Plan(await ContentAsync()));
        await RaiseOnlyAsync(plan);
        Finish(finished);
        var (transactions, records) = (_world.Transactions.Count, _world.Records.Count);

        var result = await ExecuteAsync(plan, sameRun ? Run : LaterRun);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Skip(1).Should().HaveCount(3)
            .And.OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodSettled);
        Members().Should().BeEmpty();
        _world.Transactions.Should().HaveCount(transactions, "a finished period is not written again");
        _world.Records.Should().HaveCount(records);
    }

    [Fact(DisplayName = "405c with IP 064 must-fire: the right lapses between W3's write and W5's read of it: the period is finished, so neither side is created")]
    public async Task TheRightLapsesBeforeIpReadsIt_CreatesNeitherSide()
    {
        _world.RightLapsesAfterAWrite = true;

        var result = await ExecuteAsync(WithGrace(Plan(await ContentAsync())), Run);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents![0].State.Should().Be(nameof(IntentState.Applied), "the test's premise: W3 wrote the period");
        result.Intents.Skip(1).Should().OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodSettled);
        Members().Should().BeEmpty();
        _world.Standing.Creates.Should().Be(0, "a lapsed right has nothing to decide");
    }

    [Theory(DisplayName = "405c with IP 064 must-fire: a period W5 does not confirm gives the open Tasks, never the record")]
    [InlineData("instruction withdrawn")]
    [InlineData("monitor only")]
    [InlineData("a person's Pay")]
    [InlineData("no intact Decision Record")]
    [InlineData("a Decision Record made on a person's behalf")]
    [InlineData("a Decision Record that names a decider")]
    public async Task IpReadsOpen_CreatesTheOpenTasks(string kind)
    {
        var plan = WithGrace(Plan(await ContentAsync()));
        await RaiseOnlyAsync(plan);
        _world.RenewalOutcome().Should().Be((int)IpFactCodes.OutcomeAbandoned, "the test's premise: the period stood abandoned");
        switch (kind)
        {
            case "instruction withdrawn": _world.SetInstruction(Ask); break;
            case "monitor only": _world.SetScope(IpFactCodes.RenewalScopeMonitorOnly); break;
            case "a person's Pay": Store(outcome: null, IpRenewalDecisionRules.DecisionPay, IpRenewalDecisionRules.ActorUser); break;
            case "no intact Decision Record": _world.Records.Clear(); break;
            case "a Decision Record made on a person's behalf": _world.Records.Values.Single()["createdonbehalfby"] = new EntityReference("systemuser", Person); break;
            case "a Decision Record that names a decider": _world.Records.Values.Single()["sprk_confirmedby"] = new EntityReference("systemuser", Person); break;
        }

        var result = await ExecuteAsync(plan, Run);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents![1].Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodNotConfirmed);
        Members().Should().Equal(DueMember, GraceMember);
        _world.Rows.Values.Where(r => MemberOf(r) is DueMember or GraceMember).Should().OnlyContain(r => EngineTaskRow.IsOpenWork(r));
    }

    [Fact(DisplayName = "405c with IP 064 must-fire: W5 cannot read the record of an abandonment it already wrote: neither side is created and the run is retried; the retry gives the record")]
    public async Task IpCannotReadItsRecord_IsRetried()
    {
        var plan = WithGrace(Plan(await ContentAsync()));
        await RaiseOnlyAsync(plan);
        _world.RecordReadsFault = true;

        var result = await ExecuteAsync(plan, Run);

        result.State.Should().Be(PlanExecutionState.Failed);
        result.Intents!.Skip(1).Should().OnlyContain(i => i.State == nameof(IntentState.NotReached));
        Members().Should().BeEmpty();

        var last = await ExecuteAsync(plan, Run, finalDelivery: true);
        (last.State, last.Code).Should().Be((PlanExecutionState.Failed, IpRenewalPeriodRules.StandingPendingCode));
        last.Intents!.Skip(1).Should().OnlyContain(i => i.State == nameof(IntentState.NotReached) && i.Code == IpRenewalPeriodRules.StandingPendingCode);
        Members().Should().BeEmpty();

        _world.RecordReadsFault = false;
        (await ExecuteAsync(plan, Run)).State.Should().Be(PlanExecutionState.Executed);
        Members().Should().Equal(RecordMember);
        _world.Standing.Creates.Should().Be(1);
    }

    [Theory(DisplayName = "Pins today's behaviour (uac-r2 2026-12-22): an ordinary plan creates its Tasks although IP reads the period as finished; the daily check shows them (open_tasks_left)")]
    [InlineData("paid")]
    [InlineData("not payable")]
    [InlineData("cancelled")]
    [InlineData("lapsed")]
    public async Task AnOrdinaryPlan_StillCreatesItsTasks_WhenIpReadsSettled(string finished)
    {
        var plan = Ordinary(WithGrace(Plan(await ContentAsync())));
        await RaiseOnlyAsync(plan);
        Finish(finished);
        var asked = Confirming();

        var result = await ExecuteAsync(plan, Run, asked);

        result.State.Should().Be(PlanExecutionState.Executed);
        asked.Last!.PeriodStanding.Should().Be(IpRenewalPeriodStanding.Settled, "the test's premise: IP reads the period as finished");
        Members().Should().Equal(DueMember, GraceMember);
        _world.Rows.Values.Where(r => MemberOf(r) is DueMember or GraceMember).Should().OnlyContain(r => EngineTaskRow.IsOpenWork(r));
    }

    /// <summary>A delivery that stopped after the period: W3 and W5 wrote it, and none of its Tasks exists.</summary>
    private async Task RaiseOnlyAsync(OutcomePlan plan)
    {
        (await ExecuteAsync(plan with { Intents = [plan.Intents[0]] }, Run)).State.Should().Be(PlanExecutionState.Executed);
        _world.Renewals.Should().Be(1);
        Members().Should().BeEmpty();
    }

    private void Finish(string kind)
    {
        switch (kind)
        {
            case "paid": Store(IpFactCodes.OutcomePaid, IpRenewalDecisionRules.DecisionPay, IpRenewalDecisionRules.ActorUser); break;
            case "not payable": Store(IpRenewalDecisionRules.OutcomeNotPayable, null, null); break;
            case "cancelled": Store(IpRenewalDecisionRules.OutcomeCancelled, null, null); break;
            case "a person's Abandon": Store(IpFactCodes.OutcomeAbandoned, IpRenewalDecisionRules.DecisionAbandon, IpRenewalDecisionRules.ActorUser); break;
            case "lapsed": _world.Renewal[IpRenewalDecisionRules.PipelineColumn] = new OptionSetValue((int)IpRenewalDecisionRules.PipelineLapsed); break;
            default: throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }
    }

    /// <summary>The renewal row's outcome, decision and who decided, as stored now.</summary>
    private void Store(long? outcome, long? decision, long? actor)
    {
        _world.Renewal[IpRenewalDecisionRules.OutcomeColumn] = Option(outcome);
        _world.Renewal[IpRenewalDecisionRules.DecisionColumn] = Option(decision);
        _world.Renewal[IpRenewalDecisionRules.DecisionActorColumn] = Option(actor);

        static OptionSetValue? Option(long? value) => value is { } v ? new OptionSetValue((int)v) : null;
    }
}
