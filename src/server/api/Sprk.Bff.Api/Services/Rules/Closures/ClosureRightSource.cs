using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;

namespace Sprk.Bff.Api.Services.Rules.Closures;

/// <summary>What the server found about the right a close or a confirm is about (task 408b B1).</summary>
internal enum ClosureRightCheck
{
    /// <summary>No source, the Action is gone since the origin check, or whether its deleted source Action exists cannot be read: 503, and the same request
    /// again may get another answer.</summary>
    Unavailable,

    /// <summary>The row has no right of its own that can be trusted: 503 with its own code, because the same request again gets the same answer.</summary>
    NoTrustedRight,

    /// <summary>The source Action cannot be verified as being about the row's right, and nobody can say that it moved: 422, whatever right the request names.</summary>
    LinkMismatch,

    /// <summary>Task 405ag: the source Action is about another right now, and it is not one of IP's own: 422, whatever right the request names.</summary>
    ActionMoved,

    /// <summary>Task 405ag: the source Action is about another right now, and it is one of IP's own, or that cannot be told: the same 422, with its own words.</summary>
    ActionMovedMoveBackOnly,

    /// <summary>Task 405ag: the source Action has no right any more: 422, whatever right the request names.</summary>
    ActionWithoutRight,

    /// <summary>The source Action is not verified, names no source Action itself and does not say which one it had: 422, whatever right the request names.</summary>
    SourceActionUnproven,

    /// <summary>The row and its Action agree, and the request names another right: the uniform not-found.</summary>
    RequestMismatch,

    /// <summary>The row, its Action and the request name one right.</summary>
    Matches,
}

/// <summary>
/// Asks which right <paramref name="row"/> (the Task or held item, read with <see cref="EngineRowSeal.ReadColumns"/>) is about, against
/// its source Action and the right the request names. <paramref name="app"/> is this application's own identity. A read fault throws.
/// </summary>
internal delegate Task<ClosureRightCheck> ClosureRightSource(Entity row, Guid sourceAction, Guid requestedRight, Guid app, CancellationToken ct);

/// <summary>
/// The production <see cref="ClosureRightSource"/> (task 408b B1; uac-r2 rulings of 2026-12-22). The trusted right is the one stamped on the row itself,
/// read only through <see cref="EngineEventColumns.ReadEngineRight"/> (K3); the source Action's own right
/// (<see cref="EvaluateActionJobHandler.ActionRightOfAsync"/>) has to be the same one, and only then is the request's right compared, last, so the
/// link-mismatch answer never depends on what the request names.
/// </summary>
/// <remarks>
/// <para><b>Not the interactive commit's seam.</b> <c>ActionRightSource</c> takes only an Action and a right, and an Action's
/// <c>sprk_regardingipright</c> can be written by a person. A closable row always carries the engine's own stamp, so this one takes the row. The
/// Action's link never decides alone: it can only disagree. Reads app-only, after the caller's own checks; writes nothing and evaluates no facts.</para>
/// <para><b>What the Action says now</b> (task 405ag; uac-r2, 2026-12-25). Whether it moved or has no right any more is <see cref="SourceActionNow"/>'s to say, as in a run,
/// so the close, the confirmation and a run's review entry give one answer. An Action that cannot be read is a fault, and never one of the two.</para>
/// <para><b>A source Action whose own source Action was deleted</b> (task 405h; uac-r2, 2026-12-23). A completion Action, of any rule, or an Action that
/// records that a Task's date has passed (task 405af), is then refused by <see cref="EvaluateActionJobHandler.ActionRightOfAsync"/>, and only then is
/// <see cref="SourceDeletedAction.AskToCompareRightsAsync"/> asked, on each request (<see cref="SourceDeletedProblemAsync"/>). Its right is compared with the row's
/// own and never used in its place.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the two right reads named above. (2) Extension: neither compares a row
/// with its Action, and the interactive seam cannot be given the row; this composes them. (3) Cost of doing nothing: every close and confirm stays
/// 503 (FR-19, FR-28).</para>
/// </remarks>
internal static class ClosureRight
{
    /// <summary>What <see cref="EvaluateActionJobHandler.ActionRightOfAsync"/> reads (the engine's own columns, and a person's Action's link), and the
    /// provenance <see cref="SourceDeletedAction"/> reads.</summary>
    private static readonly string[] ActionColumns = EngineRowSeal.With(EngineEventRegardingLock.RightColumn, EngineEventColumns.FieldProvenance);

    /// <summary>No source: Unavailable. What a <see cref="ClosureService"/> built without one answers.</summary>
    internal static ClosureRightSource None { get; } = (_, _, _, _, _) => Task.FromResult(ClosureRightCheck.Unavailable);

    /// <summary>The production source over <paramref name="dataverse"/>; a source Action that is not verified is logged. Set in one place: <c>RulesModule.AddClosures</c>.</summary>
    internal static ClosureRightSource Over(IGenericEntityService dataverse, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(logger);
        return (row, sourceAction, requestedRight, app, ct) => CheckAsync(dataverse, logger, row, sourceAction, requestedRight, app, ct);
    }

    private static async Task<ClosureRightCheck> CheckAsync(
        IGenericEntityService dataverse, ILogger logger, Entity row, Guid sourceAction, Guid requestedRight, Guid app, CancellationToken ct)
    {
        if (EngineEventColumns.ReadEngineRight(row, app).RightId is not { } own)
            return ClosureRightCheck.NoTrustedRight;

        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(ActionColumns), TopCount = 1 };
        query.Criteria.AddCondition($"{EngineEventColumns.Table}id", ConditionOperator.Equal, sourceAction);
        var action = (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
        if (action is null)
            return ClosureRightCheck.Unavailable; // deleted since the origin check found it; the same request again gets that check's own answer

        var actionRight = await EvaluateActionJobHandler.ActionRightOfAsync(dataverse, action, ct).ConfigureAwait(false);
        var says = SourceActionNow.Of(action, actionRight, own);
        if (says == SourceActionRight.AnotherRight)
            return SourceActionNow.IsIpAction(action, app) is false ? ClosureRightCheck.ActionMoved : ClosureRightCheck.ActionMovedMoveBackOnly;
        if (says == SourceActionRight.NoRight)
            return ClosureRightCheck.ActionWithoutRight;

        if (actionRight.Code == ExecutorCodes.SealRefused)
        {
            if (await SourceDeletedProblemAsync(dataverse, action, own, ct).ConfigureAwait(false) is { } problem)
            {
                EngineRowSeal.LogRefused(logger, action.Id, actionRight.SealReason, "source Action of a close or confirm");
                return problem;
            }
        }
        else if (says != SourceActionRight.RowsRight)
        {
            return ClosureRightCheck.LinkMismatch;
        }

        return requestedRight == own ? ClosureRightCheck.Matches : ClosureRightCheck.RequestMismatch;
    }

    /// <summary>
    /// Task 405h: null when <paramref name="action"/>, which the check refused for its seal, is a completion Action, or an Action of a passed date, whose
    /// source Action was deleted and is about <paramref name="own"/>, the row's own right. Otherwise what the close answers. The Action is left as it is.
    /// </summary>
    private static async Task<ClosureRightCheck?> SourceDeletedProblemAsync(IGenericEntityService dataverse, Entity action, Guid own, CancellationToken ct)
    {
        var answer = await SourceDeletedAction.AskToCompareRightsAsync(dataverse, action, ct).ConfigureAwait(false);
        return answer.Reason switch
        {
            SourceDeletedAction.Unreadable => ClosureRightCheck.Unavailable,
            SourceDeletedAction.NoId => ClosureRightCheck.SourceActionUnproven,
            null when answer.Action?.RightId == own => null,
            _ => ClosureRightCheck.LinkMismatch,
        };
    }
}
