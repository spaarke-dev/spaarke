using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405ap (uac-r2, 2026-12-29): a check pass that gets no answer from IP about a period whose own row stands abandoned. The planner, the executor, W3 and W5 are the
/// real ones.
/// </summary>
public sealed partial class DoNotRenewExecutionTests
{
    private static readonly RunDiagnostic NotAskedItem = new(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, RuleKey, "period:1", Code: ExecutorCodes.PeriodNotAsked);

    [Theory(DisplayName = "405ap must-fire: IP is not asked, because somebody changed the row of the period's raise or it was held and confirmed, and the period stands abandoned: a check pass makes neither side, and each pass shows the period once; an existing record stays as it is; the pass in which IP answers again makes the missing record, once")]
    [InlineData("changed by a person", false)]
    [InlineData("changed by a person", true)]
    [InlineData("held and confirmed", false)]
    [InlineData("held and confirmed", true)]
    public async Task NoAnswer_ForAnAbandonedPeriod_GivesNeitherSide(string claim, bool hasRecord)
    {
        await DecidedAsync(DoNotRenew, tasks: hasRecord);
        PeriodTasks().Should().Equal(hasRecord ? [RecordMember] : []);
        NoAnswer(claim);

        foreach (var run in new[] { LaterRun, ThirdRun })
        {
            await NothingMoreAsync(async () =>
            {
                var result = await CheckAsync(DoNotRenew, null, run);
                result.Reviews.Should().BeEquivalentTo([NotAskedItem]);
                result.Intents!.Skip(1).Should().HaveCount(3).And.OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodNotAsked && i.EventId == null);
                return result;
            });
        }

        AnswersAgain();
        var answered = await CheckAsync(DoNotRenew, null, Guid.NewGuid());

        answered.State.Should().Be(PlanExecutionState.Executed);
        answered.Reviews.Should().BeNull();
        PeriodTasks().Should().Equal(RecordMember);
        await NothingMoreAsync(() => CheckAsync(DoNotRenew, null, Guid.NewGuid()));
    }

    [Fact(DisplayName = "405ap must-fire: the raise of a check pass waits for a person, so IP is not asked, and the period stands abandoned: neither side, and the period is shown once")]
    public async Task ARaiseThatWaits_ForAnAbandonedPeriod_GivesNeitherSide()
    {
        await DecidedAsync(DoNotRenew, tasks: false);
        _world.Rows.Remove(_world.Row("period:1").Id);

        var result = await ExecuteAsync(RaiseGated(PlanOf("DO_NOT_RENEW", null), ContentGate.Confirm), LaterRun, plannedNow: true, check: First);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents![0].State.Should().Be(nameof(IntentState.AwaitingConfirmation), "the test's premise");
        result.Reviews.Should().BeEquivalentTo([NotAskedItem]);
        PeriodTasks().Should().BeEmpty();
    }

    [Theory(DisplayName = "405ap must-not-fire: IP is not asked: for a period whose row is open a check pass makes the open side, and so does an ordinary run for an abandoned one, as before")]
    [InlineData("changed by a person", true)]
    [InlineData("held and confirmed", true)]
    [InlineData("changed by a person", false)]
    [InlineData("held and confirmed", false)]
    public async Task NoAnswer_OtherwiseKeepsTheOpenSide(string claim, bool openRow)
    {
        await DecidedAsync(DoNotRenew, tasks: false);
        if (openRow)
            Store(outcome: null, null, null);
        NoAnswer(claim);

        var result = await ExecuteAsync(PlanOf("DO_NOT_RENEW", null), LaterRun, plannedNow: true, check: openRow ? First : null);

        result.State.Should().Be(PlanExecutionState.Executed);
        PeriodTasks().Should().BeEquivalentTo(DueMember, GraceMember);
        result.Reviews.Should().BeEquivalentTo(openRow ? [NotAskedItem] : (RunDiagnostic[]?)null);
    }

    [Fact(DisplayName = "405ap must-not-fire: IP is not asked, and the period's row is not IP's own: it says nothing, so nothing is made, and the check pass shows the period")]
    public async Task NoAnswer_ForARowThatIsNotTrusted_MakesNothing()
    {
        await DecidedAsync(DoNotRenew, tasks: false);
        NoAnswer("changed by a person");
        var plan = PlanOf("DO_NOT_RENEW", null);
        _world.Renewal["createdby"] = new EntityReference("systemuser", Person);

        await NothingMoreAsync(async () =>
        {
            var result = await ExecuteAsync(plan, LaterRun, plannedNow: true, check: First);
            result.Intents!.Skip(1).Should().OnlyContain(i => i.State == nameof(IntentState.NotChosen));
            result.Reviews.Should().Contain(r => r.MemberKey == "period:1");
            return result;
        });
        PeriodTasks().Should().BeEmpty();
    }

    [Fact(DisplayName = "405ap must-not-fire: IP is not asked, and the period's row cannot be read at one of the pass's reads: neither side is made at any of them, and the pass is tried again")]
    public async Task NoAnswer_ForARowThatCannotBeRead_IsTriedAgain()
    {
        await DecidedAsync(DoNotRenew, tasks: false);
        NoAnswer("changed by a person");
        var plan = PlanOf("DO_NOT_RENEW", null);
        var tried = 0;
        for (var fails = 2; ; fails++) // The first read is the test's own, of the rows the plan is made from.
        {
            var reads = 0;
            _world.BeforeRenewalRowsRead = () => _ = ++reads == fails ? throw new TimeoutException("dataverse") : 0;
            PlanExecutionResult? result = null;
            await NothingMoreAsync(async () =>
            {
                result = await ExecuteAsync(plan, Guid.NewGuid(), plannedNow: true, check: First);
                var state = reads < fails ? PlanExecutionState.Executed : PlanExecutionState.Failed;
                result.State.Should().Be(state, "read " + fails);
                return result with { State = PlanExecutionState.Executed };
            });
            if (reads < fails)
                break;
            tried++;
        }

        _world.BeforeRenewalRowsRead = null;

        tried.Should().BeGreaterThan(1, "the test's premise: the pass reads the row more than once");
    }

    /// <summary>From now on IP is not asked for the period: a person changed the row that holds its raise, or that row was held for a person and confirmed.</summary>
    private void NoAnswer(string claim)
    {
        var raise = _world.Row("period:1");
        if (claim == "changed by a person")
        {
            raise["modifiedby"] = new EntityReference("systemuser", Person);
            return;
        }

        raise[EngineEventColumns.ConfirmationState] = new OptionSetValue((int)EngineConfirmationState.Confirmed);
        raise.Sealed();
    }

    private void AnswersAgain()
    {
        var raise = _world.Row("period:1");
        raise["modifiedby"] = new EntityReference("systemuser", App);
        raise[EngineEventColumns.ConfirmationState] = new OptionSetValue((int)EngineConfirmationState.AutoCreated);
        raise.Sealed();
    }
}
