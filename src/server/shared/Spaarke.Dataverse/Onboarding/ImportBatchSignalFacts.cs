using System.Globalization;

namespace Spaarke.Dataverse.Onboarding;

/// <summary>
/// What a batch signal's sender needs from the batch row, as stored (spaarke-data-onboarding-r1 task 063, FR-18, ADR-017): its status
/// with the persons that make it count, and the three values the envelope carries. Ids, a status, a date and a hash only; no row data.
/// </summary>
/// <remarks>
/// <para>Component justification (CLAUDE.md §11): (1) Existing - <see cref="ImportBatchStore.ReadAsync"/> reads the batch; this is only the
/// signal senders' view of it. (2) Extension - both senders (the BFF's publisher and the job's sender) need the same read and the same
/// shape, and the job cannot reference the BFF, so the shared library is the one place; it adds no store method and no column.
/// (3) Cost of doing nothing - the two hosts would each re-read the columns and each decide their own "missing" and "not found".</para>
/// </remarks>
/// <param name="BatchId">The batch.</param>
/// <param name="Status">The stored status; null when the column names no known status.</param>
/// <param name="ReleasedById"><c>sprk_releasedby</c>; null when empty.</param>
/// <param name="RolledBackById"><c>sprk_rolledbackby</c>; null when empty.</param>
/// <param name="CustomerId"><c>sprk_customerid</c>; null when empty.</param>
/// <param name="CutoverDate"><c>sprk_cutoverdate</c> as a date; null when empty.</param>
/// <param name="TriggerPolicyHash"><c>sprk_triggerpolicyhash</c> (fixed at Approved); null when empty.</param>
public sealed record ImportBatchSignalFacts(
    Guid BatchId,
    ImportBatchStatus? Status,
    Guid? ReleasedById,
    Guid? RolledBackById,
    string? CustomerId,
    DateOnly? CutoverDate,
    string? TriggerPolicyHash)
{
    /// <summary>Whether the batch counts as released or rolled back (<see cref="ImportBatchStatuses.EndOf"/>).</summary>
    public ImportBatchEnd End => ImportBatchStatuses.EndOf(Status, ReleasedById, RolledBackById);

    /// <summary>The extra columns the read asks the store for.</summary>
    public static readonly IReadOnlyList<string> ExtraColumns = [ImportBatchStore.CustomerIdColumn, ImportBatchStore.CutoverDateColumn];

    /// <summary>
    /// Reads the batch's facts: one read, no write. Null when the batch does not exist; any other read fault propagates (the caller
    /// sends nothing and the fault goes to its caller).
    /// </summary>
    public static async Task<ImportBatchSignalFacts?> ReadAsync(ImportBatchStore store, Guid batchId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (batchId == Guid.Empty)
        {
            return null;
        }

        var snapshot = await store.ReadAsync(batchId, ExtraColumns, ct).ConfigureAwait(false);
        if (snapshot is null)
        {
            return null;
        }

        var customerId = snapshot.Extra.TryGetValue(ImportBatchStore.CustomerIdColumn, out var customer) ? customer as string : null;
        DateOnly? cutover = snapshot.Extra.TryGetValue(ImportBatchStore.CutoverDateColumn, out var date) && date is DateTime value
            ? DateOnly.FromDateTime(value)
            : null;

        return new ImportBatchSignalFacts(
            batchId,
            snapshot.Status,
            snapshot.ReleasedById,
            snapshot.RolledBackById,
            string.IsNullOrWhiteSpace(customerId) ? null : customerId.Trim(),
            cutover,
            string.IsNullOrWhiteSpace(snapshot.TriggerPolicyHash) ? null : snapshot.TriggerPolicyHash.Trim().ToLower(CultureInfo.InvariantCulture));
    }
}
