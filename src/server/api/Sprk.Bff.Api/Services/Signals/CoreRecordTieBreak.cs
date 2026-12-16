using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Signals;

/// <summary>
/// D-37 as amended by D-243 (owner, 2026-12-12; #4111): which ONE of an item's core-ancestor stamps is its core record, when it
/// names more than one. In order: (1) the record the item is DIRECTLY filed under (its regarding pair id names exactly one
/// stamp); (2) matter over project; (3) a candidate core record whose OWN row names another remaining candidate through that
/// candidate's core lookup (<see cref="CoreAncestorResolver.CoreAncestorLookups"/>) yields to it, e.g. a budget-inquiry service
/// request filed under its matter yields to the matter. Anything still tied is undecided (<see langword="null"/>): the caller
/// refuses or files without a core pair, as before.
/// </summary>
/// <remarks>
/// <para>One rule for both writers (<see cref="SignalWriter"/> and the gate path of <see cref="DecisionRecordWriter"/>), so a
/// Signal and its Decision Record group under the same core record. No table is named in step (3): a core type added to the
/// resolver's taxonomy follows it with no change here (D-34, D-36).</para>
/// <para>Not grouping only. Secure-if-any is unchanged (ownership still asks every stamp, D-130), and the access model's "a core
/// record's own parents are not its ancestors" is untouched: step (3) reads a candidate's core lookups only to order the
/// candidates, and it picks only among the item's own stamps. But for an ordinary row the picked core, as the primary parent,
/// decides the owning business unit, and a Decision Record's core is frozen (D-34). uac-r2 access review of #4226: accepted, with
/// its known limits K1-K4 recorded in the ontology project notes.</para>
/// <para>Step (3) reads only columns the candidate's table has (<paramref name="probeColumns"/>, the resolver's cached probe), one
/// row per candidate that has any. A probe or read FAULT propagates: an unknown answer never picks a core record.</para>
/// <para>§11: <i>Existing</i> - the two writers each held a copy of steps (1) and (2). <i>Extension</i> - this replaces both
/// copies and adds step (3). <i>Cost of doing nothing</i> - an item filed under a matter and that matter's service request
/// (a reply to a budget inquiry, D-216) is refused every pass, and one refusal fails the nightly run (#4111).</para>
/// </remarks>
internal static class CoreRecordTieBreak
{
    /// <summary>The columns that exist on a table (<see cref="CoreAncestorResolver.ProbeColumnsAsync"/>); a fault propagates.</summary>
    internal delegate Task<IReadOnlySet<string>> ColumnProbe(string entityLogicalName, CancellationToken ct);

    /// <summary>One row with the given columns (<c>IGenericEntityService.RetrieveAsync</c>); a fault propagates.</summary>
    internal delegate Task<Entity> RowReader(string entityLogicalName, Guid id, string[] columns, CancellationToken ct);

    internal const string Matter = "sprk_matter";
    internal const string Project = "sprk_project";

    /// <summary>
    /// The core record among <paramref name="stamps"/>, or <see langword="null"/> when D-37 (as amended by D-243) cannot decide.
    /// One stamp is returned as it is, with no read.
    /// </summary>
    /// <param name="directFiledUnderId">The item's regarding pair id (the record it is directly filed under), or null.</param>
    internal static async Task<CoreAncestorStamp?> PickAsync(
        IReadOnlyList<CoreAncestorStamp> stamps, Guid? directFiledUnderId, ColumnProbe probeColumns, RowReader readRow, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stamps);
        ArgumentNullException.ThrowIfNull(probeColumns);
        ArgumentNullException.ThrowIfNull(readRow);
        if (stamps.Count == 0)
        {
            return null;
        }

        if (stamps.Count == 1)
        {
            return stamps[0];
        }

        // (1) The record the item is directly filed under.
        if (directFiledUnderId is { } direct && direct != Guid.Empty && stamps.Where(s => s.RecordId == direct).ToList() is [var filedUnder])
        {
            return filedUnder;
        }

        // (2) Matter over project.
        var remaining = stamps.ToList();
        if (remaining.Any(s => IsTable(s, Matter)))
        {
            remaining.RemoveAll(s => IsTable(s, Project));
        }

        if (remaining.Count == 1)
        {
            return remaining[0];
        }

        // (3) D-243: a candidate filed under another remaining candidate yields to it.
        // Two candidates that name each other decide nothing, and must not let an unrelated third win by elimination.
        var yieldsTo = await FiledUnderAnotherAsync(remaining, probeColumns, readRow, ct).ConfigureAwait(false);
        if (yieldsTo.Any(y => y.Value.Any(target => yieldsTo.TryGetValue(target, out var back) && back.Contains(y.Key))))
        {
            return null;
        }

        var kept = remaining.Where(s => !yieldsTo.ContainsKey(s)).ToList();
        return kept is [var only] ? only : null;
    }

    /// <summary>Each candidate whose own row names another candidate through that candidate's core lookup column, with the
    /// candidates it names.</summary>
    private static async Task<Dictionary<CoreAncestorStamp, HashSet<CoreAncestorStamp>>> FiledUnderAnotherAsync(
        IReadOnlyList<CoreAncestorStamp> candidates, ColumnProbe probeColumns, RowReader readRow, CancellationToken ct)
    {
        var yieldsTo = new Dictionary<CoreAncestorStamp, HashSet<CoreAncestorStamp>>();
        foreach (var candidate in candidates)
        {
            // The other candidates, each with the column that would name it on a row (its core lookup), when this candidate's table has it.
            var others = candidates.Where(o => !ReferenceEquals(o, candidate)).ToList();
            var present = await probeColumns(candidate.EntityType, ct).ConfigureAwait(false);
            var probes = others
                .Select(o => (Other: o, Column: CoreLookupOf(o.EntityType)))
                .Where(p => p.Column is not null && present.Contains(p.Column))
                .ToList();
            if (probes.Count == 0)
            {
                continue;
            }

            var row = await readRow(
                candidate.EntityType, candidate.RecordId, probes.Select(p => p.Column!).Distinct(StringComparer.Ordinal).ToArray(), ct)
                .ConfigureAwait(false);
            var named = probes
                .Where(p => row.GetAttributeValue<EntityReference>(p.Column!) is { } reference
                    && reference.Id == p.Other.RecordId
                    && (string.IsNullOrEmpty(reference.LogicalName)
                        || string.Equals(reference.LogicalName, p.Other.EntityType, StringComparison.OrdinalIgnoreCase)))
                .Select(p => p.Other)
                .ToHashSet();
            if (named.Count > 0)
            {
                yieldsTo[candidate] = named;
            }
        }

        return yieldsTo;
    }

    /// <summary>The column that names a record of <paramref name="coreTable"/> on a row (<see cref="CoreAncestorResolver.CoreAncestorLookups"/>).</summary>
    private static string? CoreLookupOf(string coreTable) =>
        CoreAncestorResolver.CoreAncestorLookups
            .Where(c => string.Equals(c.EntityType, coreTable, StringComparison.OrdinalIgnoreCase))
            .Select(c => c.LookupAttribute)
            .FirstOrDefault();

    private static bool IsTable(CoreAncestorStamp stamp, string table) =>
        string.Equals(stamp.EntityType, table, StringComparison.OrdinalIgnoreCase);
}
