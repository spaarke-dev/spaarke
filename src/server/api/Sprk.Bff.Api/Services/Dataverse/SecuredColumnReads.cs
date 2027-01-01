using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;

namespace Sprk.Bff.Api.Services.Dataverse;

/// <summary>Whether an empty value of a table's columns, read as the application, means "not set".</summary>
/// <remarks>
/// <para>A column that the table's metadata says is not field-secured needs no proof. Every other one, a column the metadata does not name too,
/// has to be proven by <see cref="SecuredColumnReadProof"/>. A yes, for either reason, holds for <see cref="SecuredColumnReadProof.ProofLifetime"/> and
/// for the connection it was asked of; any other answer is not kept.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="SecuredColumnReadProof"/>, for a set of columns fixed at start and
/// known to be secured. Extension: a walk learns its tables, and which of their columns are secured, as it goes, so it needs the metadata question
/// and one proof per table. <c>IpRenewalReadRights.MayReadColumnsAsync</c> asks the same about a named person, and keeps nothing.
/// Cost of doing nothing: an empty value would be decided on without the proof, or each reader would carry this rule.</para>
/// </remarks>
internal static class SecuredColumnReads
{
    private sealed record Held(IReadOnlySet<string> Columns, DateTimeOffset Until);

    private static readonly ConditionalWeakTable<IGenericEntityService, ConcurrentDictionary<string, Held>> Proven = [];

    /// <summary>Whether every one of <paramref name="columns"/> is not secured, or proven to be readable. A fault of a read it needs is thrown.</summary>
    /// <param name="dataverse">The connection whose reads are decided on.</param>
    /// <param name="table">The columns' table.</param>
    /// <param name="columns">The columns that were read.</param>
    /// <param name="logger">Takes the Warning that names the table and the columns without a proof.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <param name="time">For tests.</param>
    internal static async Task<bool> AreProvenAsync(
        IGenericEntityService dataverse, string table, IReadOnlyCollection<string> columns, ILogger logger, CancellationToken ct, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(logger);
        if (columns.Count == 0)
            return true;

        var now = (time ?? TimeProvider.System).GetUtcNow();
        var held = Proven.GetValue(dataverse, _ => new ConcurrentDictionary<string, Held>(StringComparer.OrdinalIgnoreCase));
        if (held.TryGetValue(table, out var known) && now < known.Until && columns.All(known.Columns.Contains))
            return true;

        var metadata = await dataverse.GetColumnMetadataAsync(table, ct).ConfigureAwait(false);
        var toProve = columns.Where(column => metadata?.GetValueOrDefault(column)?.IsSecured != false).ToList();
        if (toProve.Count > 0)
        {
            var outcome = await new SecuredColumnReadProof(new SdkColumnReadPermissionSource(dataverse), table, toProve, logger, time)
                .ProveAsync(ct).ConfigureAwait(false);
            if (outcome == ColumnReadProofOutcome.Faulted)
                throw new InvalidOperationException($"Whether the columns of {table} can be read could not be established.");
            if (outcome != ColumnReadProofOutcome.Proven)
                return false;
        }

        held[table] = new Held(columns.ToHashSet(StringComparer.OrdinalIgnoreCase), now + SecuredColumnReadProof.ProofLifetime);
        return true;
    }
}
