using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Deletion;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Execution.Deletion.DeletionDocket;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Deletion;

/// <summary>
/// spaarke-rules-engine-r1 task 405an (uac-r2 2026-12-26): a kept Action whose source Action was deleted is filed under its own right. The proof takes that filing
/// for what it is: it must name the sealed right, and it proves nothing. Every other reader refuses the row as before.
/// </summary>
public sealed class KeptActionFiledUnderItsRightTests
{
    private readonly DeletionDocket _docket = new DeletionDocket().ThreePeriods();

    /// <summary>The first Action is deleted, the second kept and filed under <paramref name="right"/>.</summary>
    private Entity KeptAndFiled(Guid right)
    {
        _docket.Rows.Remove(First);
        var kept = _docket.Rows[Second];
        kept[EngineEventColumns.SourceAction] = null;
        kept[EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", right);
        return kept;
    }

    private async Task<(SourceDeletedAnswer Evaluation, SourceDeletedAnswer Close)> AskAsync(Entity kept) => (
        await SourceDeletedAction.AskOfPeriodActionAsync(_docket.Dataverse.Object, kept, CancellationToken.None),
        await SourceDeletedAction.AskToCompareRightsAsync(_docket.Dataverse.Object, kept, CancellationToken.None));

    private async Task BothRefuseAsync(Entity kept, string reason)
    {
        var (evaluation, close) = await AskAsync(kept);
        (evaluation.Action, evaluation.Reason).Should().Be((null, reason));
        (close.Action, close.Reason).Should().Be((null, reason));
    }

    [Fact(DisplayName = "405an must-fire: filed under its own right it is answered, with the sealed right; the seal check refuses it as before")]
    public async Task FiledUnderItsOwnRight_IsAnswered()
    {
        var kept = KeptAndFiled(Right);

        var (evaluation, close) = await AskAsync(kept);

        evaluation.Action!.RightId.Should().Be(Right);
        close.Action!.RightId.Should().Be(Right);
        EngineRowSeal.Verify(kept, App).Reason.Should().Be(EngineRowSeal.SealMismatch, "no other reader takes it");
    }

    [Fact(DisplayName = "405an must-not-fire: filed under another right is no match, and so is another sealed value beside the right filing")]
    public async Task AnotherRightOrAnotherChange_IsNoMatch()
    {
        await BothRefuseAsync(KeptAndFiled(Team), SourceDeletedAction.NoMatch);

        var changed = KeptAndFiled(Right);
        changed[EngineEventColumns.BaseDate] = new DateTime(2026, 1, 16);
        await BothRefuseAsync(changed, SourceDeletedAction.NoMatch);
    }

    [Fact(DisplayName = "405an must-not-fire: both the filing and the engine right name another right: the seal is not that right's")]
    public async Task BothRightsChanged_IsNoMatch()
    {
        var kept = KeptAndFiled(Team);
        kept[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, Team);

        await BothRefuseAsync(kept, SourceDeletedAction.NoMatch);
    }

    [Fact(DisplayName = "405an must-not-fire: while the source Action exists the filing changes nothing: with an empty link it exists, with its link the row is no match")]
    public async Task WhileTheSourceExists_ItIsNotAnswered()
    {
        var source = _docket.Rows[First];
        var kept = KeptAndFiled(Right);
        _docket.Rows[First] = source;

        await BothRefuseAsync(kept, SourceDeletedAction.SourceExists);

        kept[EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, First);
        await BothRefuseAsync(kept, SourceDeletedAction.NoMatch);
        EngineRowSeal.Verify(kept, App).Verified.Should().BeNull();
    }

    [Fact(DisplayName = "405an: a kept Action filed under its own right can be deleted later, with its rows and period")]
    public async Task ItCanBeDeletedLater()
    {
        KeptAndFiled(Right);

        var read = await _docket.ReadAsync(Second);

        (read.State, read.Chosen?.RightId, read.Chosen?.Period, read.Chosen?.Rows.Count).Should().Be((ActionDeletionReadState.Read, Right, 1, 3));
    }
}
