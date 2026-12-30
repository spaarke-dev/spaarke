using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>spaarke-rules-engine-r1 task 405ap: what a check pass of an abandoned period always leaves, over the states that the other files of this class test one by one.</summary>
public sealed partial class DoNotRenewExecutionTests
{
    [Theory(DisplayName = "405ap: whatever became of an abandoned period, after a check pass that is finished there is its do-not-pay record, or an open Task of it, or something for a person to look at")]
    [InlineData("nothing is there")]
    [InlineData("the own Task is completed")]
    [InlineData("the own Task is cancelled")]
    [InlineData("the own due Task is completed and the grace Task is open")]
    [InlineData("the own Task is open")]
    [InlineData("the own Task is open beside a closed held item")]
    [InlineData("the own Task has an unknown status")]
    [InlineData("the own Task is not verified")]
    [InlineData("the own Task is opened again before the create")]
    [InlineData("the own item was closed without being confirmed")]
    [InlineData("changed by a person")]
    [InlineData("held and confirmed")]
    [InlineData("changed by a person, with a completed Task")]
    [InlineData("changed by a person, and the row is not trusted")]
    [InlineData("IP reads it as open")]
    [InlineData("IP reads it as open, with a completed Task")]
    [InlineData("the handler is off")]
    [InlineData("the handler is off, with a completed Task")]
    [InlineData("the instruction is to pay")]
    [InlineData("there is no instruction")]
    [InlineData("the scope is Monitor only")]
    [InlineData("there is no instruction, with a completed Task")]
    public async Task ACheckPassOfAnAbandonedPeriod_LeavesSomething(string state)
    {
        string[] own = state switch
        {
            "nothing is there" or "changed by a person" or "held and confirmed" or "changed by a person, and the row is not trusted" or "the instruction is to pay" or "there is no instruction" or "the scope is Monitor only"
                or "IP reads it as open" or "the handler is off" => [],
            "the own due Task is completed and the grace Task is open" or "the own Task is open beside a closed held item" => [DueMember, GraceMember],
            _ => [DueMember],
        };
        var plan = await OwnTasksOfAnAbandonedPeriodAsync(own);
        var due = own.Length > 0 ? _world.Row(DueMember) : null;
        if (state.Contains("completed", StringComparison.Ordinal) || state == "the own Task is opened again before the create")
            ClosedByAPerson(due!, EventStatusCode.Completed);
        switch (state)
        {
            case "the own Task is cancelled": ClosedByAPerson(due!, EventStatusCode.Cancelled); break;
            case "the own Task is open beside a closed held item": ClosedItem(_world.Row(GraceMember)); break;
            case "the own item was closed without being confirmed": ClosedItem(due!); break;
            case "the own Task has an unknown status": CannotBeTold(due!, "an unknown status"); break;
            case "the own Task is not verified": CannotBeTold(due!, "completed and not verified"); break;
            case "the own Task is opened again before the create": _world.AfterEngineRowsRead = () => _world.PersonReopens(due!); break;
            case "changed by a person" or "held and confirmed": NoAnswer(state); break;
            case "changed by a person, with a completed Task": NoAnswer("changed by a person"); break;
            case "changed by a person, and the row is not trusted": NoAnswer("changed by a person"); _world.Renewal["createdby"] = new EntityReference("systemuser", Person); break;
            case "IP reads it as open" or "IP reads it as open, with a completed Task": _world.Records.Clear(); break;
            case "the instruction is to pay": SetLevel(PayAuto, null); plan = PlanOf("PAY_AUTO", null); break;
            case "there is no instruction" or "there is no instruction, with a completed Task":
                _world.RemoveInstructions();
                plan = Plan(WithThreeTasks(), instead: Instruction("ASK", "DEFAULT", null));
                break;
            case "the scope is Monitor only":
                _world.SetScope(IpFactCodes.RenewalScopeMonitorOnly);
                plan = Plan(WithThreeTasks(), instead: Instruction("DO_NOT_RENEW", "PARENT", null, scope: "MONITOR_ONLY"));
                break;
        }

        var result = await ExecuteAsync(plan, ThirdRun, switchedOn: !state.StartsWith("the handler is off", StringComparison.Ordinal), plannedNow: true, check: First);

        result.State.Should().Be(PlanExecutionState.Executed, result.Code);
        Outcome().Should().Be((int)IpFactCodes.OutcomeAbandoned, "the test's premise");
        (PeriodTasks().Contains(RecordMember)
         || _world.Rows.Values.Any(r => MemberOf(r)!.StartsWith("period:1/", StringComparison.Ordinal) && EngineTaskRow.IsOpenWork(r))
         || result.Reviews is { Count: > 0 }).Should().BeTrue();
    }

    [Theory(DisplayName = "405ap must-fire: a check pass finds the period's own Task completed and its row standing abandoned, and IP reads the period as open or the handler is off: nothing is made, and the period is shown once")]
    [InlineData(true, ExecutorCodes.PeriodNotConfirmed)]
    [InlineData(false, ExecutorCodes.PeriodHeldBySwitch)]
    public async Task TheOpenSideOfAnAbandonedPeriod_ThatIsClosedAlready_IsShown(bool switchedOn, string code)
    {
        var plan = await OwnTasksOfAnAbandonedPeriodAsync([DueMember, GraceMember]);
        ClosedByAPerson(_world.Row(DueMember), EventStatusCode.Completed);
        ClosedByAPerson(_world.Row(GraceMember), EventStatusCode.Cancelled);
        if (switchedOn)
            _world.Records.Clear();

        await NothingMoreAsync(async () =>
        {
            var result = await ExecuteAsync(plan, ThirdRun, switchedOn: switchedOn, plannedNow: true, check: First);
            result.Reviews.Should().BeEquivalentTo([NotAskedItem with { Code = code }]);
            return result;
        });
        (await ExecuteAsync(plan, Guid.NewGuid(), switchedOn: switchedOn, plannedNow: true)).Reviews.Should().BeNull("an ordinary run shows nothing, as before");
    }

    /// <summary>The row is an item that was held for a person and that a person closed without confirming it.</summary>
    private static void ClosedItem(Entity row)
    {
        row.Attributes.Remove(EngineEventRegardingLock.TypeCodeColumn);
        row[EngineEventColumns.ConfirmationState] = new OptionSetValue((int)EngineConfirmationState.Pending);
        row.Sealed();
        ClosedByAPerson(row, EventStatusCode.Closed);
    }
}
