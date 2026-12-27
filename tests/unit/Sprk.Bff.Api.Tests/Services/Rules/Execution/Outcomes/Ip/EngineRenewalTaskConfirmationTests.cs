using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Services.Rules.Closures;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Closures.RenewalClosureTestRig;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405b: <see cref="EngineRenewalTaskConfirmation"/> says Known only of a Task the closure route closed as paid, for that right
/// and period. Each case starts from a genuine close and changes ONE thing, so only the check named can answer NotKnown.
/// </summary>
public sealed class EngineRenewalTaskConfirmationTests
{
    private readonly RenewalClosureTestRig _r = new();

    private async Task Closed() => (await _r.CloseAsync(DueTask)).Refusal.Should().BeNull();

    private Task<IpRenewalTaskConfirmationAnswer> Ask(Guid? task = null, Guid? right = null, int period = Period) =>
        _r.Confirmation().VerifyAsync(task ?? DueTask, right ?? ClosureTestRig.Right, period, CancellationToken.None);

    private Entity Row => _r.Rig.Rows[DueTask];

    private Entity Record => _r.Rig.ConfirmRuns[RecordId(DueTask)];

    [Fact(DisplayName = "405b confirmation must-not-fire: a genuine close is Known")]
    public async Task GenuineClose_IsKnown()
    {
        await Closed();

        (await Ask()).Should().Be(IpRenewalTaskConfirmationAnswer.Known);
    }

    [Theory(DisplayName = "405b confirmation must-fire: another right, another period, no such Task, or the switch off is NotKnown")]
    [InlineData("right")]
    [InlineData("period")]
    [InlineData("task")]
    [InlineData("no task id")]
    [InlineData("switch")]
    public async Task AnotherQuestion_IsNotKnown(string what)
    {
        await Closed();
        if (what == "switch")
            _r.Enabled = false;

        (await (what switch
        {
            "right" => Ask(right: Guid.NewGuid()),
            "period" => Ask(period: Period + 1),
            "task" => Ask(task: Guid.NewGuid()),
            "no task id" => Ask(task: Guid.Empty),
            _ => Ask(),
        })).Should().Be(IpRenewalTaskConfirmationAnswer.NotKnown);
    }

    [Theory(DisplayName = "405b switch must-fire: off, W5's outcome entry called directly for a genuine close is refused as unconfirmed and writes nothing; on, it writes")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task W5_CalledDirectly_NeedsTheSwitch(bool on)
    {
        _r.FailIpReads = true; // the genuine close, not yet recorded at IP
        (await _r.CloseAsync(DueTask)).Refusal!.ErrorCode.Should().Be(ClosureCodes.RenewalNotRecorded);
        _r.FailIpReads = false;
        _r.Enabled = on;

        var result = await _r.Writer().RecordOutcomeAsync(
            IpRenewalDecisionInput.ForOutcome(Renewal, new DateOnly(2027, 1, 20), DueTask, _r.Clock.GetUtcNow()), CancellationToken.None);

        (result.Outcome, _r.IpWrites).Should().Be(on ? (IpRenewalWriteOutcome.Written, 1) : (IpRenewalWriteOutcome.Refused, 0));
        if (!on)
            result.Code.Should().Be(IpRenewalDecisionRules.TaskUnconfirmedCode);
    }

    [Theory(DisplayName = "405b confirmation must-fire: a Task changed natively after a genuine close is NotKnown")]
    [InlineData("created by a person")]
    [InlineData("created for a person")]
    [InlineData("re-pointed right")]
    [InlineData("re-pointed Action")]
    [InlineData("member key of another period")]
    [InlineData("instruction member")]
    [InlineData("reopened")]
    [InlineData("another outcome")]
    public async Task AChangedTask_IsNotKnown(string change)
    {
        await Closed();
        switch (change)
        {
            case "created by a person": Row["createdby"] = new EntityReference("systemuser", OtherPerson); break;
            case "created for a person": Row["sprk_createdbyperson"] = new EntityReference("systemuser", OtherPerson); break;
            case "re-pointed right": Row[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, Guid.NewGuid()); break;
            case "re-pointed Action": Row[EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, ClosureTestRig.TaskA); break;
            case "member key of another period": Row[EngineEventColumns.MemberKey] = "period:4/due"; break;
            case "instruction member": Row[EngineEventColumns.MemberKey] = Instruction; break;
            case "reopened": Row[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Open); break;
            case "another outcome": Row[EngineEventColumns.CompletionOutcome] = new OptionSetValue(CompletionOutcomeChoice.Of(ContentCompletionOutcome.Abandoned)); break;
        }

        (await Ask()).Should().Be(IpRenewalTaskConfirmationAnswer.NotKnown);
        if (change == "member key of another period")
            (await Ask(period: 4)).Should().Be(IpRenewalTaskConfirmationAnswer.NotKnown, "the intent key binds period 3");
    }

    [Theory(DisplayName = "405b confirmation must-fire: no closure record, an open one, one a person touched, or one of another member key is NotKnown, though every Task column says closed as paid")]
    [InlineData("none")]
    [InlineData("open")]
    [InlineData("modified by a person")]
    [InlineData("created by a person")]
    [InlineData("another member key")]
    [InlineData("another Task")]
    [InlineData("not a closure record")]
    public async Task AnUntrustedRecord_IsNotKnown(string how)
    {
        await Closed();
        var state = _r.Record(DueTask)!;
        switch (how)
        {
            case "none": _r.Rig.ConfirmRuns.Clear(); break;
            case "open": Rewrite(() => state.Status = RulesRunStatus.InProgress); break;
            case "modified by a person": Record["modifiedby"] = new EntityReference("systemuser", OtherPerson); break;
            case "created by a person": Record["createdby"] = new EntityReference("systemuser", OtherPerson); break;
            case "another member key": state = Copy(state, state.Closure! with { MemberKey = Grace }); Rewrite(() => { }); break;
            case "another Task": state = Copy(state, state.Closure! with { TaskId = GraceTask }); Rewrite(() => { }); break;
            case "not a closure record": state = Copy(state, null); Rewrite(() => { }); break;
        }

        (await Ask()).Should().Be(IpRenewalTaskConfirmationAnswer.NotKnown);

        void Rewrite(Action change)
        {
            change();
            Record[RunRecorder.ResultColumn] = state.Serialize();
        }

        static RulesRunState Copy(RulesRunState s, RunClosure? closure) => new()
        {
            RunId = s.RunId,
            ActionEventId = s.ActionEventId,
            RightId = s.RightId,
            PassKey = s.PassKey,
            AsOf = s.AsOf,
            EvaluatedAt = s.EvaluatedAt,
            Status = s.Status,
            Closure = closure,
        };
    }

    [Fact(DisplayName = "405b confirmation must-fire: a Task set to Completed natively, never closed on the route, is NotKnown")]
    public async Task NativelyCompleted_IsNotKnown()
    {
        Row[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Completed);
        Row[EngineEventColumns.CompletionOutcome] = new OptionSetValue(CompletionOutcomeChoice.Of(ContentCompletionOutcome.Completed));

        (await Ask()).Should().Be(IpRenewalTaskConfirmationAnswer.NotKnown);
    }

    [Fact(DisplayName = "405b confirmation: a read fault is thrown (IP answers Unavailable and is asked again), never NotKnown")]
    public async Task AFault_IsThrown()
    {
        await Closed();
        _r.Rig.FaultingReads.Add(DueTask);

        await FluentActions.Awaiting(() => Ask()).Should().ThrowAsync<TimeoutException>();
    }

    [Fact(DisplayName = "405b registration: the rules module's answer replaces IP's stub, which IP's module registers first")]
    public void TheEngineAnswerReplacesTheStub()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IIpRenewalTaskConfirmation, NoEngineRenewalTaskConfirmation>();

        services.AddRulesModule();

        services.Should().ContainSingle(d => d.ServiceType == typeof(IIpRenewalTaskConfirmation))
            .Which.ImplementationType.Should().Be(typeof(EngineRenewalTaskConfirmation));
    }
}
