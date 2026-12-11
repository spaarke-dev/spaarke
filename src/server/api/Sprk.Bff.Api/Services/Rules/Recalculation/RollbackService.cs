using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;

namespace Sprk.Bff.Api.Services.Rules.Recalculation;

/// <summary>
/// Rollback of an applied recalculation change set (spaarke-rules-engine-r1 task 413a-3; FR-24; design 13.4;
/// <c>notes/task-413-design-escalation.md</c>, 413a decision 3, D8): restores each Changed item's before-value and the Task's earlier stamp,
/// only where the field still holds the after-value.
/// </summary>
/// <remarks>
/// <para><b>Expected-current.</b> Each item is written through <see cref="UpdateFieldHandler.WriteFieldAsync"/> expecting the after-value: a
/// field changed since the apply is HELD (<c>engine_write.changed_since</c>), never overwritten, through the same hold path (the K3 secure
/// check, then a held change filed under the Task's own source Action). A field that still holds its before-value (the apply held it) is a
/// repeat and is written unchanged.</para>
/// <para><b>Empty before-value.</b> The writer cannot clear a date, so such an item is not rolled back: it is reported per item as
/// <see cref="RecalculationCodes.RollbackEmptyBefore"/> and counted, never cleared and never skipped silently.</para>
/// <para><b>Stamp.</b> The Task's earlier stamp (<see cref="ChangeSetItem.BeforeStamp"/>) is written back with the before-value (FR-14), under
/// the rollback's own run id. <b>Claims.</b> The new-version claim-only rows apply wrote are kept (D7), so a re-evaluation stays AlreadyApplied
/// and creates no duplicate; a ClaimOnly item (D10) is left alone for the same reason.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="UpdateFieldHandler.WriteFieldAsync"/> (reused as-is),
/// the undo of a completion (<c>UndoService</c>, which decides what to cancel, not what to restore). (2) Extension: undo cancels rows and
/// restores no field, so it cannot hold rollback's per-field expected value. (3) Cost of doing nothing: an approved recalculation could not be
/// undone (FR-24). No DI registration here (413a-4).</para>
/// </remarks>
internal sealed class RollbackService
{
    private readonly UpdateFieldHandler _fields;
    private readonly ILogger<RollbackService> _logger;

    public RollbackService(UpdateFieldHandler fields, ILogger<RollbackService> logger)
    {
        _fields = fields ?? throw new ArgumentNullException(nameof(fields));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Rolls <paramref name="changeSet"/> back under the run <paramref name="rollbackRunId"/> (see the class remarks).</summary>
    internal async Task<RecalculationWriteResult> RollbackAsync(
        RecalculationChangeSet changeSet, Guid rollbackRunId, string? correlationId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(changeSet);
        if (rollbackRunId == Guid.Empty)
            return RecalculationWriteResult.Refused(EngineEventWriter.RouteUnknownCode);
        if (changeSet.Problem() is not null)
            return RecalculationWriteResult.Refused(ChangeSetStoreCodes.Invalid);
        if (changeSet.IsTooLarge)
            return RecalculationWriteResult.Refused(ChangeSetStoreCodes.TooLarge);

        var route = new EngineRunRoute(EngineRunKind.Recalculation, rollbackRunId);
        var derivation = $"Rollback of recalculation run {changeSet.RunId:D}";
        var outcomes = new List<RecalculationItemOutcome>();
        foreach (var item in changeSet.Items.Where(i => i.Kind == ChangeSetItemKind.Changed))
        {
            if (item.Before is not { } before)
            {
                _logger.LogInformation("[RULES-RECALC] rollback {RunId}: Task {TaskId} is not rolled back: its before-value was empty ({Code}).",
                    rollbackRunId, item.TaskId, RecalculationCodes.RollbackEmptyBefore);
                outcomes.Add(new RecalculationItemOutcome(item.TaskId!.Value, item.Column!, RecalculationItemState.EmptyBefore,
                    RecalculationCodes.RollbackEmptyBefore));
                continue;
            }

            outcomes.Add(await RecalculationService.WriteAsync(_fields, route, item, value: before, expected: item.After, item.EarlierStamp(),
                derivation, correlationId, ct).ConfigureAwait(false));
        }

        var result = new RecalculationWriteResult(null, outcomes, []);
        _logger.LogInformation(
            "[RULES-RECALC] rollback {RunId} of run {ChangeSetRun}: {Written} restored, {Held} held, {Waiting} held secure, {Empty} empty before-value, {Other} not written.",
            rollbackRunId, changeSet.RunId, result.Count(RecalculationItemState.Written), result.Count(RecalculationItemState.Held),
            result.Count(RecalculationItemState.HeldSecureWaiting), result.Count(RecalculationItemState.EmptyBefore),
            result.Count(RecalculationItemState.NotFound) + result.Count(RecalculationItemState.Refused) + result.Count(RecalculationItemState.Conflict));
        return result;
    }
}
