using Spaarke.Dataverse.Bulk;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Bulk;

internal static class FirstPassLedger
{
    /// <summary>The chunks of the first pass at level 0 in round 0, which is where a test writes that is not about passes or levels.</summary>
    public static Task<IReadOnlyList<BulkWriteLedgerEntry>> ReadAsync(this IBulkWriteLedger ledger, Guid batchId, string table) =>
        ledger.ReadAsync(batchId, table, BulkWritePass.First, 0, 0);
}
