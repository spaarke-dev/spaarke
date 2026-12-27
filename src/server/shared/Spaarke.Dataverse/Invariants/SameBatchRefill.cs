namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Proof that an Update may fill an EMPTY access-conferring column of a stored row (uac-r2 ruling 0a.9, 2026-12-24;
/// spaarke-data-onboarding-r1 task 015 slice 4d-4): the batch that created the row is loading it again, before its release.
/// </summary>
/// <remarks>
/// <para><b>All of it holds, or there is no proof.</b></para>
/// <list type="number">
/// <item>This batch created the row (<see cref="InvariantRow.CreatedByBatchId"/>).</item>
/// <item>The batch is not released (<see cref="InvariantWriteContext.BatchReleased"/>).</item>
/// <item>The row is unchanged since the load: <see cref="UnchangedSinceLoadCheck"/> accepts it.</item>
/// <item>The column was read and is empty (<see cref="Allows"/>, column by column).</item>
/// <item>The update is conditional on the version that was judged (<see cref="InvariantRow.ConditionalRowVersion"/>).</item>
/// </list>
/// <para><b>What is not said is a no.</b> Each input is null until a writer states it.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="UnchangedSinceLoadCheck"/>, one of the five conditions,
/// which this calls. Extension: that check judges every Update and knows no batch. Cost of doing nothing: a second pass of one batch
/// could never complete the people of a row whose parent was loaded late.</para>
/// </remarks>
public sealed class SameBatchRefill
{
    private static readonly UnchangedSinceLoadCheck Unchanged = new();

    private readonly InvariantOperation _operation;

    private SameBatchRefill(InvariantOperation operation) => _operation = operation;

    /// <summary>Whether <paramref name="column"/> of the stored row was read and is empty.</summary>
    public bool Allows(string column) => _operation.ReadStored(column).State == StoredValueState.KnownEmpty;

    /// <summary>The proof for <paramref name="row"/>; null when a condition does not hold or was not stated.</summary>
    internal static SameBatchRefill? Of(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(context);
        return row.Operation.Kind == InvariantOperationKind.Update
               && context.Principal is InvariantPrincipal.Migration { BatchId: var batch }
               && row.CreatedByBatchId == batch
               && context.BatchReleased == false
               && Unchanged.Check(row, context, refs).IsAccepted
               && RaisedAccessPermission.RowVersionOf(row.Operation.StoredRow) is { } judged
               && string.Equals(row.ConditionalRowVersion, judged, StringComparison.Ordinal)
            ? new SameBatchRefill(row.Operation)
            : null;
    }
}
