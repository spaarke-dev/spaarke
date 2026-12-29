using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// Task 405h (uac-r2, 2026-12-23): a raise for a period whose claim's Action is the completion Action of the period before, after that Action's own source
/// Action was deleted. Its right is compared with the claim's own and used for nothing else.
/// </summary>
public sealed partial class IpRenewalCompletionIntakeTests
{
    private Entity SourceDeletedClaim(Guid? right = null)
    {
        _ip.Paid(N, "2027-01-15");
        _world.TrustedRight = (_, _) => throw new InvalidOperationException("an evaluate run's right is asked for a person's Action only");
        SourceDeletedTestData.Answers(_world.Dataverse, SourceDeletedTestData.NotFound);
        return _world.Rows[MissWorld.SourceAction] = SourceDeletedTestData.CompletionAction(MissWorld.SourceAction, right ?? Right, MissWorld.App);
    }

    private int ReadsOfTheSource => SourceDeletedTestData.ReadsOfTheSource(_world.Dataverse);

    private static Dictionary<string, object> Copy(Entity row) => row.Attributes.ToDictionary(a => a.Key, a => a.Value);

    [Fact(DisplayName = "405h must-fire: a period is recorded after the source Action of its claim's Action was deleted: the claim's own right is used, and that Action is left exactly as it is")]
    public async Task ASourceDeletedClaimAction_IsRecorded()
    {
        var before = Copy(SourceDeletedClaim());
        var task = _world.AddTask(Due, member: $"period:{N}/due").Id;

        var result = await RaiseAsync(Raise());

        result.Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Enqueued, null, result.ActionEventId, 1));
        _world.Status(task).Should().Be(EventStatusCode.Completed);
        var action = _world.Rows[result.ActionEventId!.Value];
        action.GetAttributeValue<EntityReference>(EngineEventColumns.EngineRight).Id.Should().Be(Right);
        action.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction).Id.Should().Be(MissWorld.SourceAction);
        _world.Writes.SelectMany(w => w).Should().NotContain(w => w.Id == MissWorld.SourceAction);
        Copy(_world.Rows[MissWorld.SourceAction]).Should().BeEquivalentTo(before);
        ReadsOfTheSource.Should().Be(1);
        SealLines.Should().Be(0, "the claim's Action is verified");
    }

    [Fact(DisplayName = "405an must-fire: the claim's Action was filed under its own right since: recorded as before; under another right its own right is not confirmed")]
    public async Task ASourceDeletedClaimAction_FiledUnderItsOwnRight_IsRecorded()
    {
        var action = SourceDeletedClaim();
        action[EngineEventRegardingLock.RightColumn] = SourceDeletedTestData.RightReference(SourceDeletedTestData.OtherRight);
        (await RaiseAsync(Raise())).Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Unavailable, IpRenewalCompletionCodes.ClaimRightUnconfirmed));

        action[EngineEventRegardingLock.RightColumn] = SourceDeletedTestData.RightReference(Right);
        (await RaiseAsync(Raise())).State.Should().Be(IpRenewalCompletionState.Enqueued);
    }

    /// <summary>The refusals of the claim's Action the intake logged.</summary>
    private int SealLines => _log.Entries.Count(e => e.Text.StartsWith("[RULES-SEAL]", StringComparison.Ordinal) && e.Text.Contains(MissWorld.SourceAction.ToString()));

    public static TheoryData<string> RefusedClaimActions() => new(SourceDeletedTestData.Refused.Keys);

    [Theory(DisplayName = "405h must-fire: a claim's Action that is refused for another reason has no confirmed right, as before; nothing is written and no source Action is read")]
    [MemberData(nameof(RefusedClaimActions))]
    public async Task AnyOtherRefusedClaimAction_IsUnconfirmed(string why)
    {
        SourceDeletedTestData.Refused[why](SourceDeletedClaim());
        var task = _world.AddTask(Due, member: $"period:{N}/due").Id;

        (await RaiseAsync(Raise())).Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Unavailable, IpRenewalCompletionCodes.ClaimRightUnconfirmed));

        NothingWritten(task);
        ReadsOfTheSource.Should().Be(0);
        SealLines.Should().Be(EngineRowSeal.Verify(_world.Rows[MissWorld.SourceAction], MissWorld.App).IsSealReason ? 1 : 0);
    }

    [Fact(DisplayName = "405h must-fire: an empty link is refused while the source Action exists, also when that Action came back after it was deleted; whether it exists is read on each raise")]
    public async Task AnEmptyLink_WhileTheSourceExists_IsUnconfirmed_OnEachRaise()
    {
        SourceDeletedClaim();
        var task = _world.AddTask(Due, member: $"period:{N}/due").Id;
        var unconfirmed = new IpRenewalCompletionResult(IpRenewalCompletionState.Unavailable, IpRenewalCompletionCodes.ClaimRightUnconfirmed);

        SourceDeletedTestData.Answers(_world.Dataverse, SourceDeletedTestData.Exists);
        (await RaiseAsync(Raise())).Should().Be(unconfirmed);
        NothingWritten(task);

        SourceDeletedTestData.Answers(_world.Dataverse, SourceDeletedTestData.NotFound);
        (await RaiseAsync(Raise())).State.Should().Be(IpRenewalCompletionState.Enqueued);

        SourceDeletedTestData.Answers(_world.Dataverse, SourceDeletedTestData.Exists);
        (await RaiseAsync(Raise())).Should().Be(unconfirmed);
        ReadsOfTheSource.Should().Be(3);
    }

    [Fact(DisplayName = "405h: a source Action that came back with its link leaves the claim's Action verified as before: recorded, and no source Action is read")]
    public async Task ARestoredLink_IsRecordedAsBefore()
    {
        SourceDeletedTestData.LinkBack(SourceDeletedClaim());
        SourceDeletedTestData.Answers(_world.Dataverse, SourceDeletedTestData.Exists);

        (await RaiseAsync(Raise())).State.Should().Be(IpRenewalCompletionState.Enqueued);

        ReadsOfTheSource.Should().Be(0);
    }

    public static TheoryData<string> UnreadableSources() => new(SourceDeletedTestData.Unreadable.Keys);

    [Theory(DisplayName = "405h must-fire: a source Action that cannot be read is never taken for deleted or for there: Unavailable, nothing written, one line with ids and the fault's type; once it is read as deleted the same raise is recorded")]
    [MemberData(nameof(UnreadableSources))]
    public async Task ASourceThatCannotBeRead_IsUnavailable(string why)
    {
        SourceDeletedClaim();
        var task = _world.AddTask(Due, member: $"period:{N}/due").Id;
        SourceDeletedTestData.Answers(_world.Dataverse, SourceDeletedTestData.Unreadable[why]);

        (await RaiseAsync(Raise())).Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Unavailable, IpRenewalCompletionCodes.Unavailable));

        NothingWritten(task);
        var line = _log.Entries.Should().ContainSingle(e => e.Values.Any(v => v.Key == "ExceptionType")).Subject;
        line.Level.Should().Be(LogLevel.Warning);
        line.Values.Should().Contain(v => v.Key == "ActionEventId" && Equals(v.Value, MissWorld.SourceAction));
        _log.Text.Should().NotContain("prvRead").And.NotContain(SourceDeletedTestData.Source.ToString("D"));

        SourceDeletedTestData.Answers(_world.Dataverse, SourceDeletedTestData.NotFound);
        (await RaiseAsync(Raise())).State.Should().Be(IpRenewalCompletionState.Enqueued);
    }

    [Fact(DisplayName = "405h must-fire: a claim's Action about another right than the claim's own is refused; nothing is written")]
    public async Task ASourceDeletedClaimAction_AboutAnotherRight_IsRefused()
    {
        SourceDeletedClaim(SourceDeletedTestData.OtherRight);
        var task = _world.AddTask(Due, member: $"period:{N}/due").Id;

        (await RaiseAsync(Raise())).Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Refused, IpRenewalCompletionCodes.ClaimRightMismatch));

        NothingWritten(task);
    }

    [Fact(DisplayName = "405h must-fire: a claim with no right of its own is no claim of the period, whatever its Action is about: no source Action is read")]
    public async Task AClaimWithoutItsOwnRight_IsNoClaim()
    {
        SourceDeletedClaim();
        With(OnlyClaim(), EngineEventColumns.EngineRight, null).Sealed();

        (await RaiseAsync(Raise())).Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Refused, IpRenewalCompletionCodes.NoPeriodClaim));

        ReadsOfTheSource.Should().Be(0);
    }

    [Theory(DisplayName = "405h must-not-fire: a person's Action as the claim's is confirmed by its evaluate run alone: no source Action is read")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APersonsClaimAction_IsNeverAskedAbout(bool confirmed)
    {
        SourceDeletedClaim();
        _world.Rows[MissWorld.SourceAction] = new Entity(EngineEventColumns.Table, MissWorld.SourceAction);
        _world.TrustedRight = (_, _) => Task.FromResult(confirmed
            ? new Sprk.Bff.Api.Services.Rules.Evaluation.ActionTrustedRight(Right, null, null, "ASSET.GRANT.RECORDED", null)
            : Sprk.Bff.Api.Services.Rules.Evaluation.ActionTrustedRight.None(Sprk.Bff.Api.Services.Rules.Evaluation.ActionEvaluationCodes.RightRunUntrusted));

        var result = await RaiseAsync(Raise());

        (result.State, result.Code).Should().Be(confirmed
            ? (IpRenewalCompletionState.Enqueued, null)
            : (IpRenewalCompletionState.Unavailable, IpRenewalCompletionCodes.ClaimRightUnconfirmed));
        ReadsOfTheSource.Should().Be(0);
    }
}
