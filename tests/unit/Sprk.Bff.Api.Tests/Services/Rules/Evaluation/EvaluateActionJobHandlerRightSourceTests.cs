using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>
/// spaarke-rules-engine-r1 task 411c R3, uac-r2 ruling A (2026-12-15) and condition 5: the rules.evaluate job takes the right from the Action
/// itself, never from the queue. An engine Action: its own <c>sprk_engineright</c>, trusted only on an engine-stamped row this application
/// created for nobody (K3). A person's Action: its <c>sprk_regardingipright</c>. Neither, a failed K3, or a payload naming another right:
/// Poisoned with a stable code, no run row, nothing evaluated. The job is called directly (not <see cref="EvaluationRig.RunAsync"/>), so the
/// rig's person-link convenience never touches these rows.
/// </summary>
public class EvaluateActionJobHandlerRightSourceTests
{
    private const string UnknownTrigger = "ZZ.NO.SUCH.TRIGGER";
    private static readonly DateTime BaseDate = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Right = RulesFactTestSupport.RightIdOf("patent-us-continuation");
    private static readonly Guid OtherRight = Guid.Parse("e411c000-0000-4000-8000-0000000000b2");
    private static readonly Guid Person = Guid.Parse("e411c000-0000-4000-8000-0000000005e1");

    private static EvaluateActionPayload Payload(Guid right) => new(EvaluationRig.ActionId, right);

    private static Task<JobOutcome> RunDirectAsync(EvaluationRig rig, EvaluateActionPayload payload) =>
        rig.Handler().ProcessAsync(EvaluationRig.Job(payload), CancellationToken.None);

    private static EntityReference IpRight(Guid id) => new("sprk_ipright", id);

    /// <summary>An Action the engine created: origin Engine, the four stamps, created by <paramref name="creator"/>.</summary>
    private static Entity EngineAction(EvaluationRig rig, Guid creator)
    {
        var row = rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        row[EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue);
        row[EngineEventColumns.RuleKey] = "US-TM-RENEWAL";
        row[EngineEventColumns.RuleVersion] = "3";
        row[EngineEventColumns.ReleaseId] = "2027.Q1-full-draft";
        row[EngineEventColumns.ContentHash] = "sha256:" + new string('a', 64);
        row["createdby"] = new EntityReference("systemuser", creator);
        return row;
    }

    private static void RefusedWith(EvaluationRig rig, JobOutcome outcome, string code)
    {
        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(code);
        rig.Rows.Runs.Should().BeEmpty("a refused payload leaves no run row naming its right");
        rig.Executor.Requests.Should().BeEmpty();
    }

    // ── A person's Action ──

    [Fact(DisplayName = "411c ruling A must-not-fire: a person's Action about the payload's right is evaluated, and the run records that right")]
    public async Task APersonsAction_AboutThePayloadsRight_IsEvaluated()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate)[EngineEventRegardingLock.RightColumn] = IpRight(Right);

        var outcome = await RunDirectAsync(rig, Payload(Right));

        outcome.Status.Should().Be(JobStatus.Completed, outcome.ErrorMessage);
        rig.StoredState(EvaluationRig.RunId(Payload(Right))).RightId.Should().Be(Right);
    }

    [Fact(DisplayName = "411c condition 5 must-fire: a payload naming another right than the person's Action's is refused right_mismatch, no run row")]
    public async Task APayloadNamingAnotherRight_IsRefused()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate)[EngineEventRegardingLock.RightColumn] = IpRight(Right);

        RefusedWith(rig, await RunDirectAsync(rig, Payload(OtherRight)), EvaluateActionJobHandler.RightMismatchCode);
    }

    [Fact(DisplayName = "411c condition 5 must-fire: an Action with neither right is refused right_absent, no run row")]
    public async Task AnActionWithNeitherRight_IsRefused()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);

        RefusedWith(rig, await RunDirectAsync(rig, Payload(Right)), EvaluateActionJobHandler.RightAbsentCode);
    }

    // ── An engine Action ──

    [Fact(DisplayName = "411c ruling A must-not-fire: an engine Action the app created for nobody is evaluated under its own engine right")]
    public async Task AnEngineAction_IsEvaluated_UnderItsOwnEngineRight()
    {
        var rig = await EvaluationRig.CreateAsync();
        var action = EngineAction(rig, RunRowsFake.AppIdentity);
        action[EngineEventColumns.EngineRight] = IpRight(Right);
        action.Sealed();

        var outcome = await RunDirectAsync(rig, Payload(Right));

        outcome.Status.Should().Be(JobStatus.Completed, outcome.ErrorMessage);
        rig.StoredState(EvaluationRig.RunId(Payload(Right))).RightId.Should().Be(Right);
    }

    [Fact(DisplayName = "411c condition 5 must-fire: an engine Action whose engine right is not the payload's is refused right_mismatch")]
    public async Task AnEngineAction_AboutAnotherRight_IsRefused()
    {
        var rig = await EvaluationRig.CreateAsync();
        var action = EngineAction(rig, RunRowsFake.AppIdentity);
        action[EngineEventColumns.EngineRight] = IpRight(Right);
        action.Sealed();

        RefusedWith(rig, await RunDirectAsync(rig, Payload(OtherRight)), EvaluateActionJobHandler.RightMismatchCode);
    }

    [Theory(DisplayName = "411c condition 5 must-fire: an engine Action failing K3 is refused engine_action_untrusted, even with both rights naming the payload's (no fallback)")]
    [InlineData("a person created it")]
    [InlineData("created on someone's behalf")]
    [InlineData("created for a person")]
    [InlineData("a stamp is missing")]
    [InlineData("origin only")]
    [InlineData("engine right only")]
    public async Task AnEngineActionFailingK3_IsRefused_WithNoFallback(string how)
    {
        var rig = await EvaluationRig.CreateAsync();
        Entity row;
        switch (how)
        {
            case "a person created it":
                row = EngineAction(rig, Person);
                break;
            case "created on someone's behalf":
                row = EngineAction(rig, RunRowsFake.AppIdentity);
                row["createdonbehalfby"] = new EntityReference("systemuser", Person);
                break;
            case "created for a person":
                row = EngineAction(rig, RunRowsFake.AppIdentity);
                row[Spaarke.Dataverse.RecordCreatorPersonColumn.LogicalName] = new EntityReference("systemuser", Person);
                break;
            case "a stamp is missing":
                row = EngineAction(rig, RunRowsFake.AppIdentity);
                row.Attributes.Remove(EngineEventColumns.ContentHash);
                break;
            case "origin only":
                row = rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
                row[EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue);
                break;
            default:
                row = rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
                break;
        }

        row[EngineEventColumns.EngineRight] = IpRight(Right);
        row[EngineEventRegardingLock.RightColumn] = IpRight(Right);

        RefusedWith(rig, await RunDirectAsync(rig, Payload(Right)), EvaluateActionJobHandler.EngineActionUntrustedCode);
    }

    [Theory(DisplayName = "405h must-fire: an engine Action that does not match its seal, or has none, is refused seal_refused; no run row")]
    [InlineData("changed")]
    [InlineData("no seal")]
    public async Task AnEngineActionThatIsNotVerified_IsRefused(string how)
    {
        var rig = await EvaluationRig.CreateAsync();
        var action = EngineAction(rig, RunRowsFake.AppIdentity);
        action[EngineEventColumns.EngineRight] = IpRight(OtherRight);
        if (how == "changed")
            action.Sealed();
        action[EngineEventColumns.EngineRight] = IpRight(Right);

        RefusedWith(rig, await RunDirectAsync(rig, Payload(Right)), Sprk.Bff.Api.Services.Rules.Execution.Core.ExecutorCodes.SealRefused);
    }

    [Fact(DisplayName = "405h must-fire: a row that has a seal and none of the engine's stamps is refused, never run as a person's Action")]
    public async Task ARowWithOnlyItsSealLeft_IsRefused()
    {
        var rig = await EvaluationRig.CreateAsync();
        var action = EngineAction(rig, RunRowsFake.AppIdentity);
        action[EngineEventColumns.EngineRight] = IpRight(Right);
        action.Sealed();
        foreach (var column in EngineEventColumns.RequiredStamps.Append(EngineEventColumns.Source).Append(EngineEventColumns.EngineRight))
            action.Attributes.Remove(column);
        action[EngineEventRegardingLock.RightColumn] = IpRight(Right);

        RefusedWith(rig, await RunDirectAsync(rig, Payload(Right)), EvaluateActionJobHandler.EngineActionUntrustedCode);

        // Without the seal it is a person's Action (created by this application, as IP's own are): it runs.
        action.Attributes.Remove(EngineEventColumns.EngineSeal);
        (await RunDirectAsync(rig, Payload(Right))).ErrorMessage.Should().NotBe(EvaluateActionJobHandler.EngineActionUntrustedCode);
    }

    /// <summary>A renewal period's completion Action has an answer of its own: <c>EvaluateActionJobHandlerSourceDeletedTests</c>.</summary>
    [Fact(DisplayName = "405h must-fire: an engine Action that is no renewal period's and whose source Action link was emptied no longer matches its seal and is refused seal_refused; it is never resealed")]
    public async Task AnEngineActionOfNoPeriod_WhoseSourceActionIsGone_IsRefused()
    {
        var rig = await EvaluationRig.CreateAsync();
        var action = EngineAction(rig, RunRowsFake.AppIdentity);
        action[EngineEventColumns.EngineRight] = IpRight(Right);
        action[EngineEventColumns.SourceAction] = new EntityReference("sprk_event", Guid.NewGuid());
        var seal = action.Sealed()[EngineEventColumns.EngineSeal];
        action.Attributes.Remove(EngineEventColumns.SourceAction);

        RefusedWith(rig, await RunDirectAsync(rig, Payload(Right)), Sprk.Bff.Api.Services.Rules.Execution.Core.ExecutorCodes.SealRefused);
        action[EngineEventColumns.EngineSeal].Should().Be(seal);
    }

    [Fact(DisplayName = "411c condition 5 must-fire: a trusted engine Action with no engine right is refused engine_right_missing, never read through its regarding right")]
    public async Task ATrustedEngineAction_WithNoEngineRight_IsRefused_WithNoFallback()
    {
        var rig = await EvaluationRig.CreateAsync();
        var action = EngineAction(rig, RunRowsFake.AppIdentity);
        action[EngineEventRegardingLock.RightColumn] = IpRight(Right);
        action.Sealed();

        RefusedWith(rig, await RunDirectAsync(rig, Payload(Right)), EvaluateActionJobHandler.EngineRightMissingCode);
    }

    [Fact(DisplayName = "411c condition 5: the Action read selects every column the right source decides on (the rig returns whole rows, so this pins the read itself)")]
    public async Task TheActionRead_SelectsTheRightSourceColumns()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate)[EngineEventRegardingLock.RightColumn] = IpRight(Right);

        await RunDirectAsync(rig, Payload(Right));

        var columns = rig.Rows.Mock.Invocations
            .Where(i => i.Method.Name == "RetrieveAsync" && (string)i.Arguments[0] == "sprk_event" && (Guid)i.Arguments[1] == EvaluationRig.ActionId)
            .Select(i => (string[])i.Arguments[2])
            .Should().ContainSingle().Subject;
        columns.Should().Contain([EngineEventRegardingLock.RightColumn, .. EngineEventColumns.EngineRightReadColumns]);
        columns.Should().Contain([EngineEventColumns.EngineRight, EngineEventColumns.Source, .. EngineEventColumns.RequiredStamps, .. EngineTaskRow.CreatorColumns]);
    }

    [Fact(DisplayName = "411c: every right-source code fits sprk_errorcode (50)")]
    public void TheRightCodes_FitTheErrorCodeColumn() =>
        EvaluateActionJobHandler.RightCodes.Should().OnlyContain(c => c.Length <= 50).And.OnlyHaveUniqueItems();
}
