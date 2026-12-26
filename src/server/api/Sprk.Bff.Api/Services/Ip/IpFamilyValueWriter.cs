using System.Data;
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// The ONE reader and writer of a right's value record (<see cref="IpFamilyValues.Column"/>), always AS THE APPLICATION: a family push marks
/// the columns it is about to write (<see cref="MarkAsync"/>), and it and a create of a right record what the family gave
/// (<see cref="RecordAsync"/>) once the values themselves are written. What the record means is <see cref="IpFamilyValues"/>'s. (Repair writes its entries in the patch that fills the values, from <see cref="IpFamilyValues.Merge"/>.)
/// </summary>
/// <remarks>
/// <para><b>Order.</b> A push first sets the entries of the columns it writes to <see cref="IpFamilyValues.ChangedSince"/>, on the row version it
/// decided on; then the values are written as the person; then the entries are written. An entry never describes an older value once a new one
/// may have been written. A push that ends in between, also one whose values were refused, leaves the mark: nothing is put back. The next push
/// asks about the column, and Repair leaves it empty when it is empty.</para>
/// <para><b>Stated limits.</b> A create has no mark. When its last step fails (logged with the right and the columns) the right has no entries: a
/// push asks about a column that holds a value, and one that is emptied before the first push is filled again by a push (the preview lists it)
/// and by Repair. The same holds for a right made from another right, which has no entries. Two pushes of one column at the same time: when one
/// writes its entry between the other's mark and values, and the other's own entry then fails, the entry is the first one's until the next push
/// (#4600: the row version on the person's write).</para>
/// <para><b>Read back, on a row version.</b> An entry is written only for a column that holds what was given, on the version it was read on,
/// merged with the entries that are there. A row that changed since is read and decided again, at most <see cref="MaxTries"/> times.</para>
/// <para><b>Who may see it.</b> The callers of <see cref="ReadAsync"/> ask only for rights the person's own read returned. Nothing read here is
/// logged: ids, column names and codes only.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="IpFamilyValues"/> is pure and stays so. Extension: the
/// push's own write is the person's and cannot hold the column. Cost of doing nothing: nobody records what the family gave.</para>
/// </remarks>
internal static class IpFamilyValueWriter
{
    /// <summary>How often a write is decided again when the row changed under it.</summary>
    internal const int MaxTries = 3;

    /// <summary>Ids per query of <see cref="ReadAsync"/>.</summary>
    private const int IdsPerQuery = 50;

    /// <summary>A right as the application reads it: its entries, its row version and the values asked for (SDK types; an empty one is not there).</summary>
    internal sealed record Right(IReadOnlyDictionary<string, string> Entries, string? Stored, string? Version, IReadOnlyDictionary<string, object?> Values);

    /// <summary>
    /// Each right in <paramref name="rightIds"/> with <paramref name="columns"/>. A right the read did not return has no entry in the answer:
    /// the caller must not take that as "empty" or "nothing recorded". A fault is thrown.
    /// </summary>
    internal static async Task<IReadOnlyDictionary<Guid, Right>> ReadAsync(
        IGenericEntityService appOnly, IEnumerable<Guid> rightIds, IEnumerable<string> columns, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(appOnly);
        ArgumentNullException.ThrowIfNull(rightIds);
        string[] asked = [.. new[] { IpFamilyValues.Column, InvoiceFamilyLockedWrite.RowVersionColumn }
            .Concat(columns.Select(c => c.Trim().ToLowerInvariant())).Distinct(StringComparer.Ordinal)];
        var rights = new Dictionary<Guid, Right>();
        foreach (var chunk in rightIds.Distinct().Chunk(IdsPerQuery))
        {
            var query = new QueryExpression(IpFieldOwnership.RightTable) { ColumnSet = new ColumnSet(asked), TopCount = chunk.Length };
            query.Criteria.AddCondition($"{IpFieldOwnership.RightTable}id", ConditionOperator.In, chunk.Cast<object>().ToArray());
            var rows = await appOnly.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                       ?? throw new InvalidOperationException("The rights could not be read.");
            foreach (var row in rows.Entities)
                rights[row.Id] = RightOf(row);
        }

        return rights;
    }

    private static Right RightOf(Entity row)
    {
        var values = row.Attributes.ToDictionary(a => a.Key, a => (object?)a.Value, StringComparer.OrdinalIgnoreCase);
        var stored = values.GetValueOrDefault(IpFamilyValues.Column) as string;
        var version = values.GetValueOrDefault(InvoiceFamilyLockedWrite.RowVersionColumn) is { } number
            ? Convert.ToString(number, CultureInfo.InvariantCulture)
            : row.RowVersion;
        return new Right(IpFamilyValues.Parse(stored), stored, string.IsNullOrWhiteSpace(version) ? null : version, values);
    }

    /// <summary>
    /// Sets the entries of <paramref name="columns"/> to <see cref="IpFamilyValues.ChangedSince"/>, on the row version <paramref name="right"/> was
    /// read on. Every other entry stays. It is always written, also when the text does not change: the write is what proves that the right is
    /// still the one that was decided on. A right that changed since is a <see cref="DBConcurrencyException"/>; any other fault is thrown too, and
    /// the values must then not be written.
    /// </summary>
    internal static async Task MarkAsync(
        IGenericEntityService appOnly, Guid rightId, Right right, IEnumerable<string> columns, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(appOnly);
        ArgumentNullException.ThrowIfNull(right);
        // A column with no room for a mark has no entry at all afterwards, so none describes an older value.
        var (text, _) = IpFamilyValues.Merge(right.Stored, columns.ToDictionary(c => c, _ => IpFamilyValues.ChangedSince, StringComparer.Ordinal));
        if (right.Version is null || text is null)
            throw new InvalidOperationException("The right came back without what a conditional write needs.");

        await appOnly.UpdateIfRowVersionMatchesAsync(
                IpFieldOwnership.RightTable, rightId, right.Version, new Dictionary<string, object> { [IpFamilyValues.Column] = text }, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Records what the family gave one right, after the values were written: reads the right back and writes the entries
    /// <see cref="IpFamilyValues.EntriesFor"/> decides on. Never throws, never cancelled, and the values stand whatever happens: when it cannot be
    /// done there is one Warning, and a push's columns keep their mark (a create's have no entry).
    /// </summary>
    /// <param name="before">The entries a push decided on; <c>null</c> for a create.</param>
    /// <param name="origin">Which path records it, for the log.</param>
    internal static async Task RecordAsync(
        IGenericEntityService appOnly,
        Guid rightId,
        IReadOnlyCollection<IpFamilyValues.Candidate> candidates,
        IReadOnlyDictionary<string, string>? before,
        string origin,
        ILogger logger)
    {
        if (candidates.Count == 0)
            return;

        string fault;
        try
        {
            var attempt = 1;
            while (true)
            {
                var rights = await ReadAsync(appOnly, [rightId], candidates.Select(c => c.Column), CancellationToken.None).ConfigureAwait(false);
                if (!rights.TryGetValue(rightId, out var right) || right.Version is null)
                {
                    fault = right is null ? "not found" : "no row version";
                    break;
                }

                var entries = IpFamilyValues.EntriesFor(rightId, candidates, right.Values, right.Entries, before);
                var (text, leftOut) = IpFamilyValues.Merge(right.Stored, entries);
                try
                {
                    if (entries.Count > 0 && text is not null && !string.Equals(text, right.Stored, StringComparison.Ordinal))
                    {
                        await appOnly.UpdateIfRowVersionMatchesAsync(
                                IpFieldOwnership.RightTable, rightId, right.Version,
                                new Dictionary<string, object> { [IpFamilyValues.Column] = text }, CancellationToken.None)
                            .ConfigureAwait(false);
                    }
                }
                catch (DBConcurrencyException) when (attempt < MaxTries)
                {
                    // The right changed since it was read: decide again on what it holds now.
                    attempt++;
                    continue;
                }

                if (leftOut.Count > 0)
                {
                    logger.LogWarning(
                        "[IP-FAMILY-VALUES] {Origin}: {Table} {RecordId} has no room to record these columns; a push asks about them: {Columns}",
                        origin, IpFieldOwnership.RightTable, rightId, string.Join(',', leftOut));
                }

                return;
            }
        }
        catch (Exception ex)
        {
            fault = ex.GetType().Name;
        }

        logger.LogWarning(
            "[IP-FAMILY-VALUES] {Origin}: {Table} {RecordId} holds its values, but what the family gave could not be recorded ({Columns}): {Fault}. "
            + "{Consequence}",
            origin, IpFieldOwnership.RightTable, rightId, string.Join(',', candidates.Select(c => c.Column)), fault,
            before is null
                ? "The right has no entries for them: a push asks about one that holds a value, and one that is emptied is filled again"
                : "The next push asks about the ones it wrote");
    }
}
