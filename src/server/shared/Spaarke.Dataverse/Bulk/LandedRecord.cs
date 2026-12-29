using System.Globalization;
using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse.Bulk;

/// <summary>What a stored record says of the load that wrote it: whether it is a batch's own for a source key, and its row version.</summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: the two rules were private to <see cref="BulkRecordWriter"/>, which now
/// uses this. Extension: the validation of a batch has no writer. Cost of doing nothing: a report counts a row as an update that the writer
/// refuses.</remarks>
public static class LandedRecord
{
    /// <summary>
    /// Whether <paramref name="stored"/> is the record the batch wrote for the source key: its <c>sprk_importbatch</c> is the batch, and its
    /// <c>sprk_sourcesystem</c> and <c>sprk_sourceid</c> are the key.
    /// </summary>
    public static bool IsOfBatch(Entity stored, Guid batchId, string sourceSystem, string sourceId)
    {
        ArgumentNullException.ThrowIfNull(stored);
        return stored.GetAttributeValue<EntityReference>(LandingColumns.ImportBatch) is { } batch
            && batch.Id == batchId
            && string.Equals(stored.GetAttributeValue<string>(LandingColumns.SourceSystem), sourceSystem, StringComparison.Ordinal)
            && SourceKey.Comparer.Equals(stored.GetAttributeValue<string>(LandingColumns.SourceId) ?? string.Empty, sourceId);
    }

    /// <summary>The row version the record was read with, or null when the read gave none.</summary>
    public static string? RowVersionOf(Entity stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        var version = stored.RowVersion
            ?? (stored.Attributes.TryGetValue("versionnumber", out var number) && number is not null
                ? Convert.ToString(number, CultureInfo.InvariantCulture)
                : null);
        return string.IsNullOrWhiteSpace(version) ? null : version;
    }
}
