// unified-access-control-r2 task 173 (owner rounds 81 and 84; GitHub #1423).
//
// Component Justification (CLAUDE.md §11):
//   (1) Existing — SecureChildShareSynchronizer walks a row's lookups upward (LineageOfAsync), but only through
//       Secure-team-owned rows, inside a share run, and it answers "which secure roots" (with their sharees), not "which
//       records sit at the top of this row's filing, and what do they hold". CoreAncestorResolver reads ONE hop (an
//       intermediate's own root columns) and covers four of the ~23 lineage tables. RecordOwnershipResolver reads a row's
//       direct parents for an owner decision. None of them can say what a row's parents hold, whatever their owner.
//   (2) Extension — Not the synchronizer: its walk is scoped to isolated rows by design (an ordinary row ends it), and the
//       owner rule "a child follows its parent" (round 84) applies to every row. Not CoreAncestorResolver.ResolveStampsAsync:
//       a one-hop read cannot reach the top of a document → analysis → to-do chain. So the walk is one small class over
//       the ONE lineage map (SecureChildLineage), and CoreAncestorResolver (the shared stamp path) and
//       SecureChildReconciliationJob (the reconcile) both call it; tasks 174/175 pass their own parent map and columns.
//   (3) Cost of doing nothing — a To Do filed under a Restricted matter shows Standard (UAT 2026-10-08, PAT-176903), and
//       no path keeps a child's displayed Access Permission equal to its parent's (owner rounds 81 and 84).
//
// Placement (bff-extensions.md): Services/Dataverse beside CoreAncestorResolver, the shared child write path. No package,
// no endpoint, no DI registration (constructed per operation from services its callers already hold), no interface.

using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;

namespace Sprk.Bff.Api.Services.Dataverse;

/// <summary>
/// Which lookups FILE a row under another record, for the values a filed record takes from its parents (owner rounds 81
/// and 84: "a child's access always follows its parent").
/// </summary>
/// <remarks>
/// <para><b>One source.</b> <see cref="SecureChildLineage"/> is the map of which lookups make a row a child of what (task
/// 149). <see cref="ChildFiling"/> is that map minus <see cref="NotFiling"/>, nothing added. The form library
/// <c>sprk_accesspermission_inherited.js</c> carries the same map literally (it decides "has a parent" on the form), and
/// <c>ParentLineageTests.FormLibraryParentLookups_MatchTheServerMap</c> fails the build if the two drift.</para>
/// <para><b>Roots are terminal here.</b> A project, matter or work assignment has no entry, so a walk stops at it and reads
/// its own values. Tasks 174/175 (round 84: a work assignment or project filed under a parent takes the parent's flags)
/// pass a map that adds the roots' own filing lookups to <see cref="ParentLineageWalk"/>.</para>
/// </remarks>
internal static class ParentLineage
{
    /// <summary>
    /// Lineage lookups that never file a row under another record. <c>sprk_document.sprk_currentversionid</c> names the
    /// document's own current file version, whose <c>sprk_document</c> lookup names the document again: it is the record
    /// itself, not a parent. Kept in the lineage for share narrowing (task 149), excluded here so a document with a file
    /// but no filing is parentless (it keeps its own value and its field stays editable).
    /// </summary>
    internal static readonly IReadOnlySet<(string Table, string Column)> NotFiling = new HashSet<(string, string)>
    {
        ("sprk_document", "sprk_currentversionid"),
    };

    /// <summary>Every child table's filing lookups (column → target table): <see cref="SecureChildLineage"/> minus <see cref="NotFiling"/>.</summary>
    internal static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> ChildFiling =
        SecureChildLineage.Children.Values.ToDictionary(
            t => t.LogicalName,
            t => (IReadOnlyDictionary<string, string>)t.Lookups
                .Where(l => !NotFiling.Contains((t.LogicalName, l.Key)))
                .ToDictionary(l => l.Key, l => l.Value, StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The parents a payload names: every filing lookup of <paramref name="table"/> whose value <paramref name="read"/>
    /// returns, as (target table, id). Empty when the table has no filing lookups in <paramref name="filing"/>.
    /// </summary>
    internal static IReadOnlyList<(string Table, Guid Id)> ParentsIn(
        string table, Func<string, EntityReference?> read,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? filing = null)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (!(filing ?? ChildFiling).TryGetValue(table, out var lookups))
            return [];

        return lookups
            .Select(l => (Table: l.Value, Id: read(l.Key)?.Id ?? Guid.Empty))
            .Where(p => p.Id != Guid.Empty)
            .Distinct()
            .ToList();
    }

    /// <summary>True when <paramref name="table"/> can be filed under <paramref name="parentTable"/> (a lookup of it targets that table).</summary>
    internal static bool CanBeFiledUnder(
        string table, string parentTable, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? filing = null) =>
        (filing ?? ChildFiling).TryGetValue(table, out var lookups)
        && lookups.Values.Any(t => string.Equals(t, parentTable, StringComparison.OrdinalIgnoreCase));
}

/// <summary>How a walk to the top of a row's filing ended.</summary>
internal enum ParentTopsStatus
{
    /// <summary>The row names no parent: it has no parent-derived value, and its own value is its own.</summary>
    NoParent,

    /// <summary>Every top record was reached and read (<see cref="ParentTops.Tops"/>).</summary>
    Found,

    /// <summary>
    /// The top could not be decided: a record on the way could not be read or does not exist, the filing runs deeper than
    /// <see cref="ParentLineageWalk.MaxDepth"/>, or it loops without reaching a record that has no parent. A caller writes
    /// nothing from it.
    /// </summary>
    Undetermined,
}

/// <summary>One record a walk reached: at the top of a filing (<see cref="ParentTops.Tops"/>: it has no parent of its own), or on the way
/// there (<see cref="ParentTops.OnTheWay"/>). <paramref name="Row"/> carries the walk's value columns that its table has.</summary>
internal sealed record ParentTop(string Table, Guid Id, Entity Row);

/// <summary>The outcome of <see cref="ParentLineageWalk.TopsAsync"/>.</summary>
internal sealed record ParentTops(ParentTopsStatus Status, IReadOnlyList<ParentTop> Tops, string? Reason)
{
    /// <summary>Every record between the row and the tops (each has a parent of its own), never the row itself. Set only by
    /// <see cref="ParentLineageWalk.TopsAsync"/> with <see cref="ParentTopsStatus.Found"/>.</summary>
    internal IReadOnlyList<ParentTop> OnTheWay { get; init; } = [];

    /// <summary>A read faulted, so the filing was not seen. False for a filing that was read and names no top (a missing record, a loop, too many levels).
    /// Set only by <see cref="ParentLineageWalk.TopsAsync"/> with <see cref="ParentTopsStatus.Undetermined"/>.</summary>
    internal bool Faulted { get; init; }

    internal static readonly ParentTops NoParent = new(ParentTopsStatus.NoParent, [], null);

    internal static ParentTops Undetermined(string reason) => new(ParentTopsStatus.Undetermined, [], reason);
}

/// <summary>
/// One walk session UP a row's filing to the records at its top — the records that have no parent of their own — reading
/// the requested value columns from every record on the way too. Caches every row it reads, so many rows of one operation (a reconcile pass)
/// share their parents' reads. Not thread-safe; one per operation.
/// </summary>
/// <remarks>
/// <para><b>The walk.</b> Breadth first from the row's parents, one level per round: each level's unread records are read
/// in one query per table (<c>id IN (…)</c>, chunked), selecting the table's filing lookups and the value columns its
/// table has (live metadata, the 6h-cached probe). A record with no non-null filing lookup is a TOP. A record seen before is
/// not walked again, so a loop ends; one that never reaches a top is <see cref="ParentTopsStatus.Undetermined"/>.</para>
/// <para><b>Fail closed for a writer.</b> A read or metadata fault, a record that does not come back, or a filing deeper
/// than <see cref="MaxDepth"/> levels answers <see cref="ParentTopsStatus.Undetermined"/> with the reason. It never
/// throws (cancellation aside) and never guesses a top.</para>
/// <para><b>Lookup columns that do not exist</b> in this environment (a schema deployed after the BFF, #1378) are not
/// selected: a missing column cannot hold a parent.</para>
/// </remarks>
internal sealed class ParentLineageWalk
{
    /// <summary>The deepest filing a walk follows (the share synchronizer's own limit).</summary>
    internal const int MaxDepth = SecureChildShareSynchronizer.MaxLineageDepth;

    /// <summary>Ids per <c>IN</c> condition.</summary>
    private const int IdsPerQuery = SecureChildShareSynchronizer.DescendantConditionsPerQuery;

    private readonly IGenericEntityService _dataverse;
    private readonly CoreAncestorResolver.EntityColumnProbe _probe;
    private readonly IReadOnlyList<string> _valueColumns;
    private readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> _filing;
    private readonly Dictionary<(string Table, Guid Id), Entity?> _rows = new();
    private readonly Dictionary<string, (IReadOnlyList<string> Lookups, IReadOnlyList<string> Select)> _columns =
        new(StringComparer.OrdinalIgnoreCase);

    /// <param name="dataverse">Reads (app-only).</param>
    /// <param name="probe">Which columns a table has (CoreAncestorResolver's metadata probe).</param>
    /// <param name="valueColumns">The columns read from each record of the filing (e.g. <c>sprk_accesspermission</c>).</param>
    /// <param name="filing">Which lookups file a row under what; default <see cref="ParentLineage.ChildFiling"/>.</param>
    internal ParentLineageWalk(
        IGenericEntityService dataverse,
        CoreAncestorResolver.EntityColumnProbe probe,
        IReadOnlyList<string> valueColumns,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? filing = null)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _valueColumns = valueColumns ?? throw new ArgumentNullException(nameof(valueColumns));
        _filing = filing ?? ParentLineage.ChildFiling;
    }

    /// <summary>
    /// The walk <see cref="InheritedAccessPermission.ResolveAsync"/> takes: it reads each record's Access Permission and, where
    /// the table has it, the record of its own narrowing (<see cref="AccessInheritance.Column"/>).
    /// </summary>
    internal static ParentLineageWalk ForAccessPermission(
        IGenericEntityService dataverse, CoreAncestorResolver.EntityColumnProbe probe) =>
        new(dataverse, probe, [InheritedAccessPermission.Column, AccessInheritance.Column]);

    /// <summary>Whether this walk asks for <paramref name="column"/> on each record whose table has it.</summary>
    internal bool AsksFor(string column) => _valueColumns.Contains(column, StringComparer.OrdinalIgnoreCase);

    /// <summary>The filing map this walk follows.</summary>
    internal IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Filing => _filing;

    /// <summary>The filing queries this walk has sent (one per table and chunk of ids). Task 187 fix round 2, K1: logged.</summary>
    internal int QueriesSent { get; private set; }

    /// <summary>The records this walk has asked Dataverse for (found or not).</summary>
    internal int RecordsAsked { get; private set; }

    /// <summary>
    /// The columns to select for a row of <paramref name="table"/> so that <see cref="Remember"/> can take it: its filing
    /// lookups and the value columns, each only when the table has it. A metadata fault propagates.
    /// </summary>
    internal async Task<IReadOnlyList<string>> ColumnsForAsync(string table, CancellationToken ct) =>
        (await ColumnsAsync(table, ct).ConfigureAwait(false)).Select;

    /// <summary>
    /// The filing lookups of <paramref name="table"/> that exist in this environment. A metadata fault propagates.
    /// </summary>
    internal async Task<IReadOnlyList<string>> FilingLookupsOfAsync(string table, CancellationToken ct) =>
        (await ColumnsAsync(table, ct).ConfigureAwait(false)).Lookups;

    /// <summary>
    /// Records a row already read with <see cref="ColumnsForAsync"/>'s columns (a listing), so the walk does not read it
    /// again.
    /// </summary>
    internal void Remember(Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.Id != Guid.Empty && !string.IsNullOrWhiteSpace(row.LogicalName))
            _rows[(row.LogicalName.ToLowerInvariant(), row.Id)] = row;
    }

    /// <summary>
    /// Owner round 122: the rows of <paramref name="table"/> with <paramref name="ids"/>, as this walk holds them (its filing
    /// lookups and value columns). A row it already read or remembered is not read again; the rest are read in one query per
    /// chunk. A row that does not exist is left out. A read or metadata fault propagates.
    /// </summary>
    internal async Task<IReadOnlyList<Entity>> RowsAsync(string table, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentNullException.ThrowIfNull(ids);
        var nodes = ids.Where(id => id != Guid.Empty).Distinct().Select(id => (Table: table.ToLowerInvariant(), Id: id)).ToList();
        await LoadAsync(nodes, ct).ConfigureAwait(false);
        return nodes.Select(n => _rows[n]).OfType<Entity>().ToList();
    }

    /// <summary>The non-null filing parents of a row read with <see cref="ColumnsForAsync"/>'s columns.</summary>
    internal async Task<IReadOnlyList<(string Table, Guid Id)>> ParentsOfAsync(Entity row, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        var lookups = await FilingLookupsOfAsync(row.LogicalName, ct).ConfigureAwait(false);
        return ParentsOf(row.LogicalName, row, lookups);
    }

    /// <summary>
    /// The records at the top of a filing that starts at <paramref name="parents"/> (a row's own non-null filing parents).
    /// No parents → <see cref="ParentTopsStatus.NoParent"/>. <paramref name="self"/> is the row being decided, when it
    /// exists: a filing that leads back to it adds nothing (its STORED lookups may be the ones a write is replacing).
    /// </summary>
    internal async Task<ParentTops> TopsAsync(
        IReadOnlyCollection<(string Table, Guid Id)> parents, CancellationToken ct, (string Table, Guid Id)? self = null)
    {
        ArgumentNullException.ThrowIfNull(parents);
        var start = parents
            .Where(p => p.Id != Guid.Empty && !string.IsNullOrWhiteSpace(p.Table))
            .Select(p => (Table: p.Table.ToLowerInvariant(), p.Id))
            .Distinct()
            .ToList();
        if (start.Count == 0)
            return ParentTops.NoParent;

        try
        {
            var visited = new HashSet<(string, Guid)>(start);
            if (self is { } me && me.Id != Guid.Empty && !string.IsNullOrWhiteSpace(me.Table))
            {
                var key = (me.Table.ToLowerInvariant(), me.Id);
                visited.Add(key);
                start.Remove(key);
                if (start.Count == 0)
                    return ParentTops.Undetermined("it is filed only under itself");
            }

            var frontier = start;
            var tops = new List<ParentTop>();
            var onTheWay = new List<ParentTop>();
            for (var depth = 1; frontier.Count > 0; depth++)
            {
                if (depth > MaxDepth)
                    return ParentTops.Undetermined($"its filing runs deeper than {MaxDepth} levels");

                await LoadAsync(frontier, ct).ConfigureAwait(false);
                var next = new List<(string Table, Guid Id)>();
                foreach (var node in frontier)
                {
                    if (_rows[node] is not { } row)
                        return ParentTops.Undetermined($"{node.Table} {node.Id:D} on its filing does not exist");

                    var lookups = (await ColumnsAsync(node.Table, ct).ConfigureAwait(false)).Lookups;
                    var above = ParentsOf(node.Table, row, lookups);
                    if (above.Count == 0)
                    {
                        tops.Add(new ParentTop(node.Table, node.Id, row));
                        continue;
                    }

                    onTheWay.Add(new ParentTop(node.Table, node.Id, row));
                    foreach (var parent in above)
                    {
                        if (visited.Add(parent))
                            next.Add(parent);
                    }
                }

                frontier = next;
            }

            return tops.Count == 0
                ? ParentTops.Undetermined("its filing loops back on itself and reaches no record without a parent")
                : new ParentTops(ParentTopsStatus.Found, tops, null) { OnTheWay = onTheWay };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return ParentTops.Undetermined($"a record on its filing could not be read ({ex.GetType().Name}: {ex.Message})") with { Faulted = true };
        }
    }

    /// <summary>
    /// Task 187 (owner round 99, D-123): the BATCHED counterpart of <see cref="TopsAsync"/> for the parents of a whole page of
    /// rows: one breadth-first walk over the UNION of <paramref name="starts"/>, each level read in one query per table
    /// (<c>id IN (…)</c>, chunked), then each start's tops decided from what was read, with no further query.
    /// </summary>
    /// <remarks>
    /// <para><b>Terminal records are not read.</b> A record <paramref name="isTerminal"/> names (the external read path passes
    /// the three roots) is a top without a query: its existence and its secure state are the caller's next read to decide (the
    /// external secure-flag read counts a root it cannot read as secure).</para>
    /// <para><b>Bounded, fail closed.</b> At most <paramref name="maxReads"/> distinct non-terminal records are read and at most
    /// <see cref="MaxDepth"/> levels are followed; a level the bound cuts is read up to the bound, in frontier order. A start
    /// whose filing reaches a record that was not read (past either bound),
    /// a record that did not come back, or a read that faulted is <see cref="ParentTopsStatus.Undetermined"/>; it never
    /// guesses a top. A loop that reaches no top is Undetermined too. Never throws (cancellation aside): a fault is reported
    /// through <c>Faulted</c>.</para>
    /// </remarks>
    /// <param name="starts">The parents of every row (table, id). Empty ids are ignored.</param>
    /// <param name="isTerminal">Whether a table is a top that is never read.</param>
    /// <param name="maxReads">The most distinct non-terminal records the walk reads.</param>
    /// <param name="ct">Cancellation token.</param>
    internal async Task<(IReadOnlyDictionary<(string Table, Guid Id), ParentTops> Tops, bool Faulted)> TopsOfManyAsync(
        IReadOnlyCollection<(string Table, Guid Id)> starts, Func<string, bool> isTerminal, int maxReads, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(starts);
        ArgumentNullException.ThrowIfNull(isTerminal);
        var distinct = starts
            .Where(s => s.Id != Guid.Empty && !string.IsNullOrWhiteSpace(s.Table))
            .Select(s => (Table: s.Table.ToLowerInvariant(), s.Id))
            .Distinct()
            .ToList();

        // What each record read is filed under; a record absent here was not read (bound, fault) or did not come back.
        var above = new Dictionary<(string Table, Guid Id), IReadOnlyList<(string Table, Guid Id)>>();
        var faulted = false;
        try
        {
            var seen = new HashSet<(string, Guid)>(distinct);
            var frontier = distinct.Where(s => !isTerminal(s.Table)).ToList();
            var read = 0;
            for (var depth = 1; frontier.Count > 0 && depth <= MaxDepth; depth++)
            {
                // The bound (task 187 fix round 1, R1): the part of the level that fits is read; the rest is not, and only a
                // start whose filing reaches an unread record is Undetermined. (Stopping the WHOLE level emptied a normal list:
                // 251 to-dos, each under its own communication and thread, read 251 + 251 and listed none.)
                var remaining = maxReads - read;
                if (remaining <= 0)
                    break;
                if (frontier.Count > remaining)
                    frontier = frontier.Take(remaining).ToList();

                await LoadAsync(frontier, ct).ConfigureAwait(false);
                read += frontier.Count;
                var next = new List<(string Table, Guid Id)>();
                foreach (var node in frontier)
                {
                    if (_rows[node] is not { } row)
                        continue; // did not come back: Undetermined for every start that reaches it

                    var lookups = (await ColumnsAsync(node.Table, ct).ConfigureAwait(false)).Lookups;
                    var parents = ParentsOf(node.Table, row, lookups);
                    above[node] = parents;
                    foreach (var parent in parents)
                    {
                        if (seen.Add(parent) && !isTerminal(parent.Table))
                            next.Add(parent);
                    }
                }

                frontier = next;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            faulted = true; // every start whose filing reaches an unread record is Undetermined below
        }

        var tops = new Dictionary<(string Table, Guid Id), ParentTops>();
        foreach (var start in distinct)
            tops[start] = TopsFromRead(start, above, isTerminal, faulted);
        return (tops, faulted);
    }

    /// <summary>One start's tops from the records <see cref="TopsOfManyAsync"/> read (no query), with <see cref="TopsAsync"/>'s depth rule.</summary>
    private static ParentTops TopsFromRead(
        (string Table, Guid Id) start,
        IReadOnlyDictionary<(string Table, Guid Id), IReadOnlyList<(string Table, Guid Id)>> above,
        Func<string, bool> isTerminal,
        bool faulted)
    {
        var visited = new HashSet<(string, Guid)> { start };
        var frontier = new List<(string Table, Guid Id)> { start };
        var tops = new List<ParentTop>();
        for (var depth = 1; frontier.Count > 0; depth++)
        {
            if (depth > MaxDepth)
                return ParentTops.Undetermined($"its filing runs deeper than {MaxDepth} levels");

            var next = new List<(string Table, Guid Id)>();
            foreach (var node in frontier)
            {
                if (isTerminal(node.Table))
                {
                    tops.Add(new ParentTop(node.Table, node.Id, new Entity(node.Table, node.Id)));
                    continue;
                }

                if (!above.TryGetValue(node, out var parents))
                {
                    return ParentTops.Undetermined(faulted
                        ? $"{node.Table} {node.Id:D} on its filing could not be read"
                        : $"{node.Table} {node.Id:D} on its filing was not read or does not exist");
                }

                if (parents.Count == 0)
                {
                    tops.Add(new ParentTop(node.Table, node.Id, new Entity(node.Table, node.Id)));
                    continue;
                }

                foreach (var parent in parents)
                {
                    if (visited.Add(parent))
                        next.Add(parent);
                }
            }

            frontier = next;
        }

        return tops.Count == 0
            ? ParentTops.Undetermined("its filing loops back on itself and reaches no record without a parent")
            : new ParentTops(ParentTopsStatus.Found, tops, null);
    }

    private IReadOnlyList<(string Table, Guid Id)> ParentsOf(string table, Entity row, IReadOnlyList<string> lookups)
    {
        if (!_filing.TryGetValue(table, out var map))
            return [];

        return lookups
            .Select(column => (Table: map[column].ToLowerInvariant(), Id: row.GetAttributeValue<EntityReference>(column)?.Id ?? Guid.Empty))
            .Where(p => p.Id != Guid.Empty)
            .Distinct()
            .ToList();
    }

    private async Task<(IReadOnlyList<string> Lookups, IReadOnlyList<string> Select)> ColumnsAsync(string table, CancellationToken ct)
    {
        if (_columns.TryGetValue(table, out var known))
            return known;

        var present = await _probe(table, ct).ConfigureAwait(false);
        var lookups = _filing.TryGetValue(table, out var map)
            ? map.Keys.Where(present.Contains).OrderBy(c => c, StringComparer.Ordinal).ToList()
            : new List<string>();
        var values = _valueColumns.Where(present.Contains).ToList();
        var select = lookups.Concat(values).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return _columns[table] = (lookups, select);
    }

    private async Task LoadAsync(IReadOnlyList<(string Table, Guid Id)> nodes, CancellationToken ct)
    {
        foreach (var group in nodes.Where(n => !_rows.ContainsKey(n)).GroupBy(n => n.Table, StringComparer.OrdinalIgnoreCase))
        {
            var table = group.Key;
            var select = (await ColumnsAsync(table, ct).ConfigureAwait(false)).Select;
            foreach (var chunk in group.Select(n => n.Id).Distinct().Chunk(IdsPerQuery))
            {
                var query = new QueryExpression(table)
                {
                    ColumnSet = select.Count > 0 ? new ColumnSet(select.ToArray()) : new ColumnSet(table + "id"),
                    NoLock = true,
                };
                query.Criteria.AddCondition(table + "id", ConditionOperator.In, chunk.Cast<object>().ToArray());

                QueriesSent++;
                RecordsAsked += chunk.Length;
                var found = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;
                foreach (var id in chunk)
                    _rows[(table, id)] = found.FirstOrDefault(e => e.Id == id);
            }
        }
    }
}

/// <summary>
/// The Access Permission a To Do, Event, Communication or Document takes from the records it is filed under (owner round
/// 81, extended by round 84): the MOST RESTRICTIVE of the <c>sprk_accesspermission</c> of the records at the top of its filing
/// and the OWN narrowing of every communication and document on the way there.
/// </summary>
/// <remarks>
/// <para><b>Display only on To Do and Event; on Communication, two readers.</b> No access decision reads a To Do's or an
/// Event's value (round 2 Q6; round 81): enforcement keeps reading the roots. A COMMUNICATION's own value is read by exactly
/// two decisions: (1) <c>RestrictedFilingShareBar</c> (uac-r2
/// task 198) withholds a share from a user flagged external when the message's own value is Restricted or no known level, and
/// removes such shares on it only when the message is filed under nothing (#3707: a filed message's removal follows what it
/// inherits); (2) THE external document narrowing
/// (<c>ExternalDocumentNarrowing</c>, spaarkeai-word-add-in-r1 task 160, uac-r2 review M4) hides a document from a caller
/// who is not an internal systemuser when the first communication on its chain reads Restricted or unreadable (an absent
/// column, a non-integer or an unknown option). A parentless child's own value is recorded only (owner, 2026-10-08: "This is fine
/// (BUT in future we might need to revisit)"). A DOCUMENT may narrow: under D7 (#2126) its own Restricted hides it from
/// partners, so its stored value is max(own, inherited) and is never lowered below its own narrowing (task 189,
/// <see cref="DecideDocument"/>). Since #4311 (owner, 2026-12-15) a COMMUNICATION narrows the same way, by the same decision
/// (<see cref="RecordTables"/>); this replaces D7's "a filed communication's value equals its roots'".</para>
/// <para><b>The rule.</b> Restricted over Limited over Standard; a null value, or a top whose table has no such column,
/// counts as Standard. The own level of every record on the way counts: a communication or document between the row and the tops
/// (<see cref="RecordTables"/>) gives the narrowing set on it, never a level it only inherited (<see cref="OwnLevelOnTheWay"/>). Any
/// other table on the way records no own narrowing and gives nothing itself. A row with no
/// non-null filing lookup has no inherited value: its own value is the user's and is never overwritten. Written by the shared stamp path (<see cref="CoreAncestorResolver"/>) and kept in step by
/// <c>SecureChildReconciliationJob</c>, both through this one class.</para>
/// </remarks>
internal static class InheritedAccessPermission
{
    /// <summary>The column, on the roots and on the four child tables. Data-onboarding task 015 slice 4b: the shared
    /// <see cref="Spaarke.Dataverse.Invariants.RecordColumnSets.AccessPermissionColumn"/>, the one definition.</summary>
    internal const string Column = Spaarke.Dataverse.Invariants.RecordColumnSets.AccessPermissionColumn;

    // The levels and their ranking are the shared definition (data-onboarding task 015 slice 4d-3).
    internal const int Standard = Spaarke.Dataverse.Invariants.AccessPermissionLevels.Standard;
    internal const int Limited = Spaarke.Dataverse.Invariants.AccessPermissionLevels.Limited;
    internal const int Restricted = Spaarke.Dataverse.Invariants.AccessPermissionLevels.Restricted;

    /// <summary>
    /// #3705: whether an ENFORCEMENT reader treats <paramref name="value"/> as Restricted — Restricted, or a value that is no
    /// known level (fail closed: the most restrictive level). Null (Standard), Standard and Limited are not. A reader decides
    /// access by it; a writer never copies or rewrites a stored value because of it (an unknown value stays undetermined and
    /// reported there).
    /// </summary>
    /// <remarks>Component Justification (CLAUDE.md §11): <see cref="MostRestrictive"/> returns null for an unknown value and
    /// <c>FilingPermission.Rank</c> ranks a carried value; neither answers "is this own-row value Restricted for a reader",
    /// which six readers across Api, Infrastructure and Services ask, so one predicate keeps their answer identical.</remarks>
    internal static bool RanksAsRestricted(int? value) => value is { } v && v != Standard && v != Limited;

    /// <summary>The tables whose value is inherited (round 81). Work assignments and projects are tasks 174/175.</summary>
    internal static readonly IReadOnlySet<string> Tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "sprk_todo", "sprk_event", "sprk_communication", "sprk_document",
    };

    /// <summary>True when <paramref name="table"/> shows an inherited Access Permission.</summary>
    internal static bool AppliesTo(string? table) => table is not null && Tables.Contains(table);

    /// <summary>
    /// field-mapping-server-write-path-r1 task 022b: the tables that carry <see cref="Column"/> as a TARGET of a create, from
    /// the metadata this code already holds — the four inheriting tables (<see cref="Tables"/>) and every secure root whose
    /// server-owned columns name it (<see cref="SecureRootColumns"/>, from the table registry). No list of its own: a table
    /// added to either is here.
    /// </summary>
    internal static IEnumerable<string> TablesCarryingColumn() =>
        Tables.Concat(SecureRootColumns.Where(root => root.Value.Contains(Column)).Select(root => root.Key))
            .Select(table => table.ToLowerInvariant())
            .Distinct(StringComparer.Ordinal);

    /// <summary>Task 022b: true when rows of <paramref name="table"/> carry <see cref="Column"/> as a create's target
    /// (<see cref="TablesCarryingColumn"/>). Any other table's new row is never Restricted.</summary>
    internal static bool CarriesColumn(string? table) =>
        table is not null
        && (Tables.Contains(table) || (SecureRootColumns.TryGetValue(table, out var columns) && columns.Contains(Column)));

    /// <summary>
    /// Task 022b (UAC-r2, 2026-11-12): the tables whose <see cref="Column"/> is read ONLY as a mapping SOURCE — the
    /// Restricted-source check reads it there and fails closed on it. This adds no inheritance and no enforcement on these
    /// tables: they are not in <see cref="Tables"/> or <see cref="SecureRootColumns"/>, and a new row of one is never
    /// Restricted (<see cref="CarriesColumn"/>).
    /// </summary>
    internal static readonly IReadOnlySet<string> SourceOnlyTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "sprk_agreement",
        // spaarke-ip-module-r1 task 046 (uac-r2 approved, 2026-12-11): the right carries the family's access columns, is server-owned and
        // is read only as a mapping source, as the agreement is. It is a Child, not in SecureRootColumns.
        "sprk_ipright",
    };

    /// <summary>
    /// Task 022b: every table whose rows carry <see cref="Column"/> as a mapping source: <see cref="TablesCarryingColumn"/> and
    /// <see cref="SourceOnlyTables"/>. Held exactly equal to the solution's tables that define the column by
    /// <c>AccessPermissionTablesGuardTests</c>.
    /// </summary>
    internal static IEnumerable<string> SourceTablesCarryingColumn() =>
        TablesCarryingColumn().Concat(SourceOnlyTables.Select(table => table.ToLowerInvariant())).Distinct(StringComparer.Ordinal);

    /// <summary>Task 022b: true when a mapping source of <paramref name="table"/> carries <see cref="Column"/>
    /// (<see cref="SourceTablesCarryingColumn"/>). A source table without it is never read for it.</summary>
    internal static bool SourceCarriesColumn(string? table) =>
        table is not null && (CarriesColumn(table) || SourceOnlyTables.Contains(table));

    /// <summary>
    /// The most restrictive of <paramref name="values"/> (null counts as Standard), or <see langword="null"/> when one of
    /// them is not a known level — an unknown option is never ranked by guess.
    /// </summary>
    internal static int? MostRestrictive(IEnumerable<int?> values) =>
        Spaarke.Dataverse.Invariants.AccessPermissionLevels.MostRestrictive(values);

    /// <summary>What a row's parents give it.</summary>
    internal sealed record Answer(ParentTopsStatus Status, int? Value, IReadOnlyList<ParentTop> Tops, string? Reason)
    {
        /// <summary>
        /// #3705 (main-session round): every top AND every record on the way was READ, and at least one level that counts ranks as
        /// Restricted (<see cref="RanksAsRestricted"/>: Restricted, or a value that is no known level): a top's, or the own level
        /// of a communication or document on the way. Read-only for the share bar and the reconciler's bar: an answer that
        /// includes an unknown value stays <see cref="ParentTopsStatus.Undetermined"/>, so no writer copies anything from
        /// it. False for a read fault, a missing top, or a depth or loop limit (nothing was read to rank).
        /// </summary>
        internal bool AnyTopRanksAsRestricted { get; init; }

        /// <summary>The records on the way whose own narrowing decided <see cref="Value"/>: it is stricter than what the tops
        /// give. Empty when the tops decided it.</summary>
        internal IReadOnlyList<ParentTop> DecidedOnTheWay { get; init; } = [];

        /// <summary>The question itself could not be asked: a read faulted, or the row's table has no such column in this environment. It is
        /// <see cref="Unknown"/> too. False when everything was read and gives no level (a missing record, a loop, too many levels, a value that is no known
        /// level).</summary>
        internal bool Faulted { get; init; }

        /// <summary>Task 022b: the row has no parent, or every parent was read and what they give is a KNOWN level other than
        /// Restricted (Standard or Limited).</summary>
        internal bool NoRestrictedAncestor =>
            Status == ParentTopsStatus.NoParent || (Status == ParentTopsStatus.Found && Value is Standard or Limited);

        /// <summary>Task 022b: what the parents give cannot be told (a value that cannot be read, a record that did not come back,
        /// a fault, or a found value that is no known level). Never read as "no Restricted ancestor".</summary>
        internal bool Unknown =>
            Status == ParentTopsStatus.Undetermined
            || (Status == ParentTopsStatus.Found && Value is not (Standard or Limited or Restricted));

        /// <summary>Task 022b: <paramref name="reason"/> as an answer that cannot be told.</summary>
        internal static Answer Undetermined(string reason) => new(ParentTopsStatus.Undetermined, null, [], reason);

        /// <summary>Task 022b: the answer for a row that names no parent.</summary>
        internal static Answer NoParent { get; } = new(ParentTopsStatus.NoParent, null, [], null);
    }

    /// <summary>
    /// The inherited value for a row whose filing parents are <paramref name="parents"/>, through <paramref name="walk"/>
    /// (<see cref="ParentLineageWalk.ForAccessPermission"/>): the most restrictive of the tops' values and the own narrowing of
    /// every communication and document on the way. <see cref="ParentTopsStatus.Found"/> carries the value.
    /// </summary>
    /// <param name="walk">Reads <see cref="Column"/> and <see cref="AccessInheritance.Column"/>.</param>
    /// <param name="parents">The row's non-null filing parents.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <param name="self">The row being decided, when it exists: its own level never counts here.</param>
    /// <param name="holdsBeingLifted">The documents whose until-return hold (<see cref="AccessInheritance.OwnUntilReturn"/>) the
    /// caller lifts in the same transaction as this row's write (the Return release): that hold is not counted while it stands
    /// untouched. Any other narrowing of theirs counts.</param>
    /// <exception cref="ArgumentException"><paramref name="walk"/> does not ask for both columns.</exception>
    internal static async Task<Answer> ResolveAsync(
        ParentLineageWalk walk, IReadOnlyCollection<(string Table, Guid Id)> parents, CancellationToken ct,
        (string Table, Guid Id)? self = null, IReadOnlySet<Guid>? holdsBeingLifted = null)
    {
        ArgumentNullException.ThrowIfNull(walk);
        if (!walk.AsksFor(Column) || !walk.AsksFor(AccessInheritance.Column))
            throw new ArgumentException(
                $"The walk must ask for {Column} and {AccessInheritance.Column} (ParentLineageWalk.ForAccessPermission).", nameof(walk));

        var tops = await walk.TopsAsync(parents, ct, self).ConfigureAwait(false);
        if (tops.Status != ParentTopsStatus.Found)
            return new Answer(tops.Status, null, tops.Tops, tops.Reason) { Faulted = tops.Faulted };

        var ofTheTops = tops.Tops.Select(t => LiftedHoldOn(t, holdsBeingLifted) is { } lifted ? lifted.FloorPermission : StoredOn(t)).ToList();
        var topThreads = tops.Tops.Where(t => IsThread(t.Table)).Select(t => t.Id).ToHashSet();
        var onTheWay = new List<(ParentTop Record, int? Own)>();
        foreach (var record in tops.OnTheWay.Where(n => RecordsOwnNarrowing(n.Table)))
        {
            // #3707: a message with no parent but a thread with no regarding is filed under nothing, so its stored level is its own,
            // also while its record still says that the level came from a filing it has left.
            var filedUnderNothing = topThreads.Count > 0
                && string.Equals(record.Table, RestrictedFilingShareBar.CommunicationTable, StringComparison.OrdinalIgnoreCase)
                && (await walk.ParentsOfAsync(record.Row, ct).ConfigureAwait(false)).All(p => IsThread(p.Table) && topThreads.Contains(p.Id));
            onTheWay.Add((record, filedUnderNothing ? StoredOn(record) : OwnLevelOnTheWay(record, holdsBeingLifted)));
        }

        var topsGive = MostRestrictive(ofTheTops);
        // An unknown level on the way leaves the answer open, except below a Restricted top: nothing is stricter than that.
        var value = MostRestrictive(ofTheTops.Concat(onTheWay.Select(n => n.Own))) ?? (topsGive == Restricted ? Restricted : null);
        var anyRestricted = ofTheTops.Concat(onTheWay.Select(n => n.Own)).Any(RanksAsRestricted);
        if (value is null)
        {
            var unknownOnTheWay = onTheWay.Where(n => MostRestrictive([n.Own]) is null).Select(n => n.Record);
            return new Answer(ParentTopsStatus.Undetermined, null, tops.Tops, topsGive is null
                ? "a record at the top of its filing holds an Access Permission that is not Standard, Limited or Restricted"
                : $"a record on its filing ({Describe(unknownOnTheWay)}) holds an Access Permission that is not Standard, Limited or Restricted")
            { AnyTopRanksAsRestricted = anyRestricted };
        }

        return new Answer(ParentTopsStatus.Found, value, tops.Tops, null)
        {
            AnyTopRanksAsRestricted = anyRestricted,
            DecidedOnTheWay = value == topsGive ? [] : onTheWay.Where(n => n.Own == value).Select(n => n.Record).ToList(),
        };
    }

    /// <summary>
    /// What a communication or document on the way to the tops gives of its OWN (null: nothing), by the one classification
    /// (<see cref="AccessInheritance.OwnPermissionOf(int, int?, AccessInheritance?, int)"/>): a level its record says it only
    /// inherited does not count, so one kept from a record it has since left gives nothing. A provisional narrowing counts while the
    /// row holds it. With no record, the backfill rule. When its record cannot be read, its stored level counts; so does a stored
    /// level that is no known level, which leaves the answer undetermined.
    /// </summary>
    /// <remarks>
    /// <b>The floor.</b> The classification's floor is what the record's own parents give it. Standard is passed instead, with the same
    /// answer, because everything above the record counts in this answer too: a stored level above that floor is classified the same
    /// against either, and one at or below it adds nothing whichever way it is classified. So no level is worked out per record, and
    /// a loop in the filing needs no rule of its own. Held by
    /// <c>ParentLineageTests.OwnLevelOnTheWay_AgainstTheStandardFloor_GivesTheAnswerOfTheRecordsOwnFloor</c>.
    /// </remarks>
    private static int? OwnLevelOnTheWay(ParentTop record, IReadOnlySet<Guid>? holdsBeingLifted)
    {
        var stored = StoredOn(record);
        var storedRank = SecureRootInheritance.RankOf(stored);
        var (narrowing, unreadable) = AccessInheritance.Parse(record.Row.GetAttributeValue<string>(AccessInheritance.Column));
        if (storedRank < 0 || unreadable)
            return stored;
        return LiftedHoldOn(record, holdsBeingLifted) is not null
            ? null
            : AccessInheritance.OwnPermissionOf(storedRank, stored, narrowing, floorRank: 0);
    }

    /// <summary>The record of a document in <paramref name="holdsBeingLifted"/> whose until-return hold still stands untouched, or null.</summary>
    private static AccessInheritance? LiftedHoldOn(ParentTop record, IReadOnlySet<Guid>? holdsBeingLifted) =>
        holdsBeingLifted?.Contains(record.Id) == true
        && string.Equals(record.Table, "sprk_document", StringComparison.OrdinalIgnoreCase)
        && AccessInheritance.Parse(record.Row.GetAttributeValue<string>(AccessInheritance.Column)).Value is { OwnUntilReturn: true } held
        && held.IsUntouched(StoredOn(record))
            ? held
            : null;

    private static bool IsThread(string table) =>
        string.Equals(table, Spaarke.Dataverse.Invariants.RecordFilingLookups.ThreadTable, StringComparison.OrdinalIgnoreCase);

    private static int? StoredOn(ParentTop record) => record.Row.GetAttributeValue<OptionSetValue>(Column)?.Value;

    /// <summary>A short "table id" list of records of a filing, for logs and the job report.</summary>
    internal static string Describe(IEnumerable<ParentTop> tops) =>
        string.Join(", ", tops.Select(t => $"{t.Table} {t.Id:D}"));

    /// <summary>Where <paramref name="answer"/>'s level comes from, ids only: its tops and, when their own narrowing decided it, the
    /// records on the way.</summary>
    internal static string Describe(Answer answer) =>
        answer.DecidedOnTheWay.Count == 0
            ? Describe(answer.Tops)
            : $"{Describe(answer.Tops)}; decided on the way by {Describe(answer.DecidedOnTheWay)}";

    /// <summary>
    /// Task 189 (D7 T7a, #2126): the tables whose rows RECORD their own narrowing in <see cref="AccessInheritance.Column"/>.
    /// Documents (under D7 a document's own Restricted hides it from partners) and, since #4311 (owner, 2026-12-15),
    /// communications: a filed communication a user set stricter by hand keeps that level when it is re-filed under a looser
    /// parent, as a document does. On these tables the stored value is max(own, inherited) (<see cref="DecideDocument"/>), and
    /// the BFF never lowers it below the own narrowing. On To Do and Event it stays equal to the inherited value, as before.
    /// <para>Known limit (#4311, accepted 2026-12-15, as task 189's): a communication created before its record column existed
    /// has no record, so the first decision reads a stored value stricter than its parents as the communication's OWN
    /// (<see cref="AccessInheritance.OwnPermissionOf"/>), including one that was only inherited from a stricter parent it
    /// has since left. It then stays at that level until someone lowers it by hand, and so do the records filed below it. Fail closed: too strict, never too open.</para>
    /// <para>The record column is field-secured to the BFF's writer profile on communications (scripts/Set-AccessInheritanceSchema.ps1),
    /// so it is written only as the app: the app-only creates (RecordCreationService, CommunicationService, the inbound create
    /// fields of IncomingAssociationResolver) and the refresh and reconcile writers. A caller's payload naming it is refused
    /// (RecordTableRules, the sprk_communication entry).</para>
    /// <para>Data-onboarding task 015 slice 4b (uac-r2, 2026-12-20): the set lives in
    /// <see cref="Spaarke.Dataverse.Invariants.RecordColumnSets.NarrowingRecordTables"/>; this is that set, not a copy.</para>
    /// </summary>
    internal static readonly IReadOnlySet<string> RecordTables = Spaarke.Dataverse.Invariants.RecordColumnSets.NarrowingRecordTables;

    /// <summary>True when rows of <paramref name="table"/> record their own narrowing (<see cref="RecordTables"/>).</summary>
    internal static bool RecordsOwnNarrowing(string? table) => table is not null && RecordTables.Contains(table);

    /// <summary>
    /// Task 189 fix round C (K5): the reason code when an app-only generic writer names a document's Access Permission, its
    /// own-narrowing record, or (ebilling-r1 task 088) its invoice-submission marker <see cref="SubmissionMarkerColumn"/>
    /// (<see cref="RefuseAppOnlyWrite"/>). #4311: also a communication's Access Permission or own-narrowing record (every
    /// <see cref="RecordTables"/> table); the code is unchanged, so callers that map it keep working.
    /// </summary>
    internal const string AppOnlyDocumentWriteReasonCode = Spaarke.Dataverse.Invariants.AppOnlyColumnRule.Codes.Narrowing;

    /// <summary>
    /// ebilling-r1 task 088 (procedure-and-file-model.md 9.1): the submission marker on an .eml Document. The Outlook add-in
    /// invoice submission writes it, in the same create as the .eml's own Restricted narrowing and never in an update
    /// (task 095); the invoice's (a') predicate skips only a Restricted narrowing that carries it, so the firm still sees its own
    /// invoice (task 098). A payload that set it would un-hide an isolated invoice from external callers, so
    /// <see cref="RefuseAppOnlyWrite"/> refuses it on a document like the Access Permission and its record. Data-onboarding task
    /// 015 slice 4b: the shared <see cref="Spaarke.Dataverse.Invariants.RecordColumnSets.SubmissionMarkerColumn"/>.
    /// </summary>
    internal const string SubmissionMarkerColumn = Spaarke.Dataverse.Invariants.RecordColumnSets.SubmissionMarkerColumn;

    /// <summary>
    /// Task 188 round 4e: the reason code when an app-only generic writer names one of a document's D7 link columns
    /// (<see cref="DocumentLinkColumns"/>; <see cref="RefuseAppOnlyWrite"/>).
    /// </summary>
    internal const string AppOnlyDocumentLinkWriteReasonCode = Spaarke.Dataverse.Invariants.AppOnlyColumnRule.Codes.DocumentLink;

    /// <summary>
    /// Task 188 round 4e: the document columns THE external document narrowing walks (D7 rules 3 and 4): its parent document
    /// and the communication it comes from. They are visibility inputs, so re-pointing or clearing either one can show a
    /// hidden document to partners.
    /// <para>Data-onboarding task 015 slice 4b (uac-r2, 2026-12-20): the set lives in
    /// <see cref="Spaarke.Dataverse.Invariants.RecordColumnSets.DocumentLinkColumns"/>; this is that set, not a copy.
    /// <c>RecordColumnSetsTests</c> pins it equal to the constants the predicate reads
    /// (<c>ExternalDocumentNarrowing.ParentDocumentAttribute</c>, <c>RelatedCommunicationAttribute</c>), so the two cannot drift.</para>
    /// </summary>
    internal static readonly IReadOnlySet<string> DocumentLinkColumns = Spaarke.Dataverse.Invariants.RecordColumnSets.DocumentLinkColumns;

    /// <summary>
    /// #2240: the reason code when an app-only generic writer names one of a document's BFF-owned columns
    /// (<see cref="BffOwnedDocumentColumns"/>; <see cref="RefuseAppOnlyWrite"/>).
    /// </summary>
    internal const string AppOnlyDocumentBffColumnWriteReasonCode = Spaarke.Dataverse.Invariants.AppOnlyColumnRule.Codes.DocumentBffColumn;

    /// <summary>
    /// #2240: the document columns only the BFF's own typed writers write. The generic writers run AS the BFF, so field
    /// security does not stop them; this refusal does. None is a lookup, and the refusal's normalization covers every form
    /// anyway. <c>scripts/Set-DocumentPointerFieldSecurity.ps1</c> (target DocumentPointers) lists five of them and
    /// field-secures four: <c>sprk_graphdriveid</c>, <c>sprk_graphitemidbound</c>, <c>sprk_relocationpending</c> and
    /// <c>sprk_relocatedversions</c>. It lists <c>sprk_graphitemid</c> but skips it (an alternate key cannot be secured), and
    /// it does not list <c>sprk_driveitemid</c>, <c>sprk_filepath</c>, <c>sprk_emailmessageid</c> or
    /// <c>sprk_isemailarchive</c>; for those five this refusal is the only lock on these paths. Every column the script
    /// lists must be in this set (<c>DocumentBffOwnedColumnAppOnlyWriterTests</c> reads the script).
    /// <list type="bullet">
    /// <item><c>sprk_graphdriveid</c>, <c>sprk_graphitemid</c>: the SharePoint Embedded pointer the BFF follows as the
    /// application (task 166, owner round 21). <c>sprk_graphitemid</c> cannot be field-secured (alternate key).</item>
    /// <item><c>sprk_graphitemidbound</c>: the BFF-only copy of the item id the pointer check compares with
    /// (<see cref="DocumentPointerBinding"/>, task 171). Setting it alone makes every app-only read refuse the document;
    /// setting it with the item id forges a pointer that passes the check.</item>
    /// <item><c>sprk_driveitemid</c>: the legacy copy of the item id, and an access key. A caller passes the retrieval trim
    /// (<c>RetrievalRecordKey.DocumentByDriveItem</c>) and the AI filter's item check
    /// (<c>AiAuthorizationFilter.IsSpeItemShownToCallerAsync</c>) when they can read ANY document whose
    /// <c>sprk_driveitemid</c> equals the item, so setting it on a document a partner can read shows them another
    /// document's content. Its only writer is the relocator's re-key (<c>DocumentContainerRelocator.ReKeyedOwnColumns</c>,
    /// a typed app-only update that does not ask this refusal).</item>
    /// <item><c>sprk_relocationpending</c>: the relocator's ledger; it names a source the BFF may later delete (task 166
    /// f1-v1). <c>sprk_relocatedversions</c>: the relocation's version record (task 166 f1-v2).</item>
    /// <item><c>sprk_filepath</c>: the item's web URL, written with the pointer (a resource-naming field the document
    /// update endpoint refuses from a caller, <c>DataverseDocumentsEndpoints.ResourceNamingFieldsIn</c>).</item>
    /// <item><c>sprk_emailmessageid</c>, <c>sprk_isemailarchive</c>: the archive document's recorded key and its archive
    /// marker. The task 190 sweep (<c>EmailArchiveCommunicationLinkSweepJob</c>) turns them into a D7 link
    /// (<c>sprk_relatedcommunication</c>), so writing them can link a document to a communication of the writer's
    /// choosing.</item>
    /// </list>
    /// <para>Data-onboarding task 015 slice 4b (uac-r2, 2026-12-20): the members live in
    /// <see cref="Spaarke.Dataverse.Invariants.RecordColumnSets.BffOwnedDocumentColumns"/>; this is that set, not a copy.
    /// <c>RecordColumnSetsTests</c> pins it equal to the owners' public constants (<see cref="DocumentPointerBinding"/>,
    /// <c>DocumentContainerRelocator.RelocationLedgerColumn</c>, <c>RelocatedVersionHistory.Column</c>, <c>CrossPathLink</c>), so
    /// it cannot drift from them.</para>
    /// </summary>
    internal static readonly IReadOnlySet<string> BffOwnedDocumentColumns = Spaarke.Dataverse.Invariants.RecordColumnSets.BffOwnedDocumentColumns;

    /// <summary>
    /// fm task 054b: the reason code when a caller-, model- or configuration-supplied payload names one of the BFF-owned columns
    /// of a communication or its thread (<see cref="BffOwnedCommunicationColumns"/>; <see cref="RefuseBffOwnedCommunicationColumn"/>).
    /// </summary>
    internal const string BffOwnedCommunicationColumnReasonCode = Spaarke.Dataverse.Invariants.AppOnlyColumnRule.Codes.BffOwnedCommunication;

    /// <summary>
    /// fm task 054b: the columns of a communication and of its thread that only the BFF's own typed writers write, per table.
    /// <list type="bullet">
    /// <item><c>sprk_communicationthread</c>: <c>sprk_threadtype</c> (Direct or Record-Anchored) and <c>sprk_isdefaultthread</c>
    /// (the per-record default and the per-user master). Written at create by the thread creators, and on update only by the
    /// filing reconcile's whole-thread anchor (<c>ThreadResolver.AnchorThreadForFilingAsync</c>, owner decision 2026-11-11).</item>
    /// <item><c>sprk_communication</c>: <c>sprk_sentby</c> and <c>sprk_directrecipient</c> (a Direct message's two participants,
    /// the audience its participant grants read) and the thread lookup <c>sprk_communicationthread</c> (the unfile step derives
    /// the thread participants from it). Written by the create paths' typed stamps and the one thread filing write
    /// (<c>DirectMessageRecipient.WriteThreadFilingAsync</c>). Also the three private-context references
    /// (<c>PrivateContextColumns.All</c>, fm task 056): the core record a private message is about. They only decide where the
    /// message is shown to its two participants; the BFF writes them once, at create, and no mapping, playbook or caller sets them.
    /// And the retry marker <c>sprk_documentfilingpending</c> (spaarkeai-word-add-in-r1 task 154,
    /// <c>EmailDocumentFilingMirror.PendingMarkerColumn</c>): set by the email-document mirror when the communication's email
    /// documents could not all be re-filed with it, cleared only by task 158's alignment pass; no person, mapping or playbook
    /// clears it.</item>
    /// </list>
    /// <c>scripts/Set-ThreadFlagFieldSecurity.ps1</c> field-secures exactly these columns for the BFF's writer profile, so a
    /// person's own write of one fails at Dataverse; the BFF's generic writers run as the BFF or carry a payload a person,
    /// model or configuration chose, so this refusal is what stops them. The script's list and this set are equal
    /// (<c>CommunicationBffOwnedColumnRefusalTests</c> reads the script). Built from the owners' constants, so it cannot drift
    /// from them.
    /// <para>Data-onboarding task 015 step 3b (uac-r2, 2026-12-11): the sets live in
    /// <see cref="Spaarke.Dataverse.Invariants.RecordColumnSets.BffOwnedCommunicationColumns"/>, which the onboarding bulk checks
    /// read too; this is that dictionary, not a copy. <c>RecordColumnSetsTests</c> pins its tables and columns equal to the
    /// owners' constants (<see cref="DirectMessageParticipantShares"/>, <c>PrivateContextColumns</c>,
    /// <c>EmailDocumentFilingMirror.PendingMarkerColumn</c>), so it still cannot drift from them.</para>
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> BffOwnedCommunicationColumns =
        Spaarke.Dataverse.Invariants.RecordColumnSets.BffOwnedCommunicationColumns;

    /// <summary>
    /// fm task 054b: the first BFF-owned column of <paramref name="table"/> (<see cref="BffOwnedCommunicationColumns"/>) that
    /// <paramref name="keys"/> names, in any form a writer sends (any case, surrounding space, <c>{nav}@odata.bind</c>,
    /// <c>_{column}_value</c>), or <see langword="null"/>. The table is matched trimmed and in any case. Shape only: reads nothing.
    /// The rule lives in Spaarke.Dataverse ServerOwnedColumnRule (data-onboarding 015 step 4a).
    /// </summary>
    internal static string? BffOwnedCommunicationColumnIn(string? table, IEnumerable<string> keys) =>
        Spaarke.Dataverse.Invariants.ServerOwnedColumnRule.BffOwnedCommunicationColumnIn(table, keys);

    /// <summary>
    /// fm task 054b: the refusal when a payload names a BFF-owned column of a communication or its thread
    /// (<see cref="BffOwnedCommunicationColumnIn"/>), or <see langword="null"/>. Asked whatever identity the write runs as: by
    /// <see cref="RefuseAppOnlyWrite"/> (every app-only generic writer and the field-mapping push) and by the shared update-side
    /// column check <c>RecordTableRules.RefuseFixedAfterCreateColumns</c> (every generic update path, a confirmed proposal
    /// written as its user included). Nothing is written.
    /// </summary>
    internal static RecordOwnerResolution? RefuseBffOwnedCommunicationColumn(string? table, IEnumerable<string> keys) =>
        BffOwnedCommunicationColumnIn(table, keys) is { } named ? BffOwnedCommunicationColumnRefusal(table!, named) : null;

    /// <summary>The refusal for a BFF-owned communication column <paramref name="named"/> of <paramref name="table"/>; its one
    /// wording (<see cref="RefuseBffOwnedCommunicationColumn"/> and <see cref="RefuseAppOnlyWrite"/>).</summary>
    private static RecordOwnerResolution BffOwnedCommunicationColumnRefusal(string table, string named) =>
        RecordOwnerResolution.Refused(BffOwnedCommunicationColumnReasonCode,
            $"{named} of a {table.Trim().ToLowerInvariant()} is set by Spaarke (it decides who may read a message), so it was not written");

    /// <summary>
    /// #2247: the reason code when an app-only generic writer names a row's owner (<see cref="OwnerColumns"/>;
    /// <see cref="RefuseAppOnlyWrite"/>), on any table.
    /// </summary>
    internal const string AppOnlyOwnerWriteReasonCode = Spaarke.Dataverse.Invariants.AppOnlyColumnRule.Codes.Owner;

    /// <summary>
    /// #2247: the reason code when an app-only generic writer names a row's creator (<see cref="CreatorColumns"/>;
    /// <see cref="RefuseAppOnlyWrite"/>), on any table.
    /// </summary>
    internal const string AppOnlyCreatorWriteReasonCode = Spaarke.Dataverse.Invariants.AppOnlyColumnRule.Codes.Creator;

    /// <summary>
    /// Data-onboarding task 015 slice 4b commit 3 (uac-r2): the reason code when a payload names a key that is not a well-formed
    /// write key (whitespace, a non-ASCII character, an <c>@</c> suffix other than <c>@odata.bind</c>, the empty key, a bare
    /// <c>_value</c>; <see cref="RefuseAppOnlyWrite"/>), for every identity. Nothing is written.
    /// </summary>
    internal const string ColumnKeyMalformedReasonCode = Spaarke.Dataverse.Invariants.AppOnlyColumnRule.Codes.Malformed;

    /// <summary>
    /// Data-onboarding task 015 slice 4b commit 4 (uac-r2 condition i): the event code of the Warning
    /// <see cref="RefuseAppOnlyWrite"/> logs when the shared rule found a writer-only column and
    /// <c>RecordTableRules.RefuseWriterOnlyColumns</c> then answered null (the two disagree). The write is refused
    /// (<see cref="Spaarke.Dataverse.Invariants.AppOnlyColumnRule.Codes.Undecided"/>); the Warning names the table and the column,
    /// never a value.
    /// </summary>
    internal const string WriterOnlyMismatchEventCode = "sdap.access.writer_only_mismatch";

    /// <summary>
    /// Task 015 slice 4b commit 3 (field-mapping-r1): the words every field-mapping path uses when a rule is skipped because its
    /// target is refused with <see cref="ColumnKeyMalformedReasonCode"/> (the push's selection, its per-child loop and the
    /// create-time mapping). Only that rule is skipped; the code is kept in the message as the other skips keep theirs.
    /// </summary>
    internal static string MalformedMappingTargetSkipped(string target) =>
        $"The rule's target '{Spaarke.Dataverse.Invariants.ShownColumnName.Of(target)}' is not a valid column name, so the rule was skipped ({ColumnKeyMalformedReasonCode}).";

    /// <summary>
    /// #2247: a row's owner, in every column Dataverse names it by. The owner decides who may read the row, and the BFF app
    /// user is a System Administrator, so an app-only write of <c>ownerid</c> re-owns any row (permanently on a standard
    /// record; under a secure root the reconciler puts it back within minutes). Its writers are the BFF's typed ones (the
    /// create's owner step, the reparent, the reconciler, Repair's owner step), none of which asks this refusal over it. The
    /// other three are read-only in Dataverse; they are listed so a configuration naming them is refused, not sent.
    /// <para>Data-onboarding task 015 step 3b (uac-r2, 2026-12-11): the members live in
    /// <see cref="Spaarke.Dataverse.Invariants.RecordColumnSets.OwnerColumns"/>; this is that set, not a copy.</para>
    /// </summary>
    internal static readonly IReadOnlySet<string> OwnerColumns = Spaarke.Dataverse.Invariants.RecordColumnSets.OwnerColumns;

    /// <summary>
    /// #2247: a row's creator. <c>sprk_createdbyperson</c> (<see cref="RecordCreatorPerson.Column"/>, on 38 tables on dev) is read by
    /// the move-out-of-secure creator check (<c>RecordOwnershipResolver</c>), provisioning resume, event visibility and the
    /// document-pointer creator rule; <c>sprk_createdbycontact</c> (field-secured, the BFF its only writer) by the external
    /// delete-own check; <c>sprk_requestedby</c> (a service request's requester, a contact) by the external Service Requests
    /// module's scope, message and document access on a service request, and the requester-only hard delete
    /// (<c>ExternalProjectDataEndpoints</c>). Their writers are the create paths' typed stamps (for the requester, the
    /// intake create, <c>ExternalDataService.BuildServiceRequestCreatePayload</c>), none of which uses these paths. Every
    /// column of <c>ExternalDataService.CreatorColumns</c> is refused here or is a platform audit column
    /// (<c>OwnerCreatorColumnAppOnlyWriterTests</c>).
    /// <para>Data-onboarding task 015 step 3b (uac-r2, 2026-12-11): the members live in
    /// <see cref="Spaarke.Dataverse.Invariants.RecordColumnSets.CreatorColumns"/>; this is that set, not a copy.
    /// <c>RecordColumnSetsTests</c> pins it equal to <see cref="RecordCreatorPerson.Column"/>,
    /// <c>ExternalDataService.CreatedByContactColumn</c> and <c>sprk_requestedby</c>.</para>
    /// </summary>
    internal static readonly IReadOnlySet<string> CreatorColumns = Spaarke.Dataverse.Invariants.RecordColumnSets.CreatorColumns;

    /// <summary>
    /// #2251: the reason code when an app-only generic writer names a table whose rows are access
    /// (<see cref="AccessTables"/>; <see cref="RefuseAppOnlyWrite"/>), whatever its columns.
    /// </summary>
    internal const string AppOnlyAccessTableWriteReasonCode = "sdap.access.access_table_server_only";

    /// <summary>
    /// #2251: the reason code when an app-only generic writer names a secure root's secure flag, access columns or
    /// container (<see cref="SecureRootColumns"/>; <see cref="RefuseAppOnlyWrite"/>).
    /// </summary>
    internal const string AppOnlySecureRootWriteReasonCode = Spaarke.Dataverse.Invariants.AppOnlyColumnRule.Codes.SecureRoot;

    /// <summary>
    /// #2253 fix round 1 (F1-a): the reason code when a generic writer names a table that is not a bare Dataverse identifier
    /// (<see cref="Spaarke.Dataverse.DataverseIdentifier.IsTableName"/>), after trimming: null, blank, or anything with a
    /// quote, a parenthesis, a <c>?</c>, a <c>#</c>, a slash or whitespace inside it. Such a name is pasted into the
    /// metadata URL (<c>EntityDefinitions(LogicalName='{name}')</c>), where
    /// <c>sprk_externalrecordaccess')?$select=EntitySetName#</c> resolves to <c>sprk_externalrecordaccess</c> while every set
    /// here sees an unknown string. Refused first, for every writer identity (fail closed).
    /// </summary>
    internal const string AppOnlyTableNameInvalidReasonCode = "sdap.access.table_name_invalid";

    /// <summary>
    /// #2253 fix round 1 (F1-b): the reason code when an app-only generic writer names a column that decides access on a
    /// table that is not a secure root (<see cref="AccessColumns"/>; <see cref="RefuseAppOnlyWrite"/>).
    /// </summary>
    internal const string AppOnlyAccessColumnWriteReasonCode = Spaarke.Dataverse.Invariants.AppOnlyColumnRule.Codes.AccessColumn;

    /// <summary>
    /// #2253 fix round 1 (K2): who a generic write runs as, which decides which refusals <see cref="RefuseAppOnlyWrite"/>
    /// asks.
    /// </summary>
    internal enum WriteIdentity
    {
        /// <summary>
        /// The BFF's application user (a System Administrator), acting for no person: the Update Record node and the action
        /// seam without an impersonated user, a playbook's output mapping, Repair, the profile output mapper. Every refusal.
        /// Also every playbook write (the Update Record node, a playbook's output mapping) WHATEVER identity the run writes as
        /// (#2257): a person-started run writes AS that person, but its payload is built by configuration or a model, not by
        /// the runner, so it is asked every refusal too. Since #2250 those two playbook writers ask as <see cref="Playbook"/>:
        /// this identity's refusals plus a root's Assigned-To columns.
        /// </summary>
        AppOnly,

        /// <summary>
        /// A person, through their own Dataverse privileges and field security: the field-mapping push. Only the refusals
        /// the push asked before #2251 (a document's Access Permission and own narrowing, its D7 links, its BFF-owned columns;
        /// on every table, the owner and the creator) and the table-name check. Not <see cref="AccessTables"/>,
        /// <see cref="SecureRootColumns"/> or <see cref="AccessColumns"/>: what the person may write there is Dataverse's
        /// call (<c>sprk_accesspermission</c> on a matter stays editable by a Write holder;
        /// <c>scripts/Set-SecureFlagFieldSecurity.ps1</c>). Only the field-mapping push may pass it (#2257 fix round 3;
        /// enforced by ArchTest <c>RefuseAppOnlyWriteCallerIdentityGuardTests</c>).
        /// </summary>
        Caller,

        /// <summary>
        /// #2250 (owner decision, option 2): a playbook write — the Update Record node (a
        /// <c>UpdateRecordPayloadSource.Configuration</c> payload, and a <c>ConfirmedProposal</c> no person confirmed, which is
        /// written app-only and so is model-built) and a playbook's output mapping
        /// (<see cref="DataverseUpdateHandler"/>) — whatever identity the run writes as. Every <see cref="AppOnly"/> refusal,
        /// plus a grant root's Assigned-To columns (<see cref="IsAssignedToGrantColumn"/>): a playbook is configuration, so it
        /// never causes an Assigned-To access grant. The other app-only writers (the create-time mapping, Repair) keep
        /// <see cref="AppOnly"/>, so the live field-mapping rules that set Assigned To from the parent keep working.
        /// </summary>
        Playbook,
    }

    /// <summary>
    /// #2250: the reason code when a playbook write (<see cref="WriteIdentity.Playbook"/>) names an Assigned-To column of a
    /// project, matter or work assignment (<see cref="IsAssignedToGrantColumn"/>; <see cref="RefuseAppOnlyWrite"/>).
    /// </summary>
    internal const string PlaybookAssignedToWriteReasonCode = "sdap.access.assigned_to_playbook_refused";

    /// <summary>
    /// #2250: the prefix of the Assigned-To columns. Every column the Assigned-To registry names for a root
    /// (<c>MembershipOptionsDefaults.CanonicalAccessConferringRegistry</c>, which the materializer's bound registry is seeded
    /// from) carries it: the registry reproduces the retired <c>sprk_assigned</c> naming convention.
    /// </summary>
    internal const string AssignedToColumnPrefix = "sprk_assigned";

    /// <summary>
    /// #2250: whether <paramref name="column"/> (a normalized logical name, <see cref="SecureRootInheritance.NormalizeColumn"/>)
    /// of <paramref name="table"/> is an Assigned-To column that drives an access grant: an <see cref="AssignedToColumnPrefix"/>
    /// column of one of the three roots the materializer grants on
    /// (<see cref="Sprk.Bff.Api.Services.ExternalAccess.AssignedAccessMaterializer.TryParseRootLogicalName"/>). A child's
    /// Assigned To (an event, a to-do, an invoice, an analysis) confers no grant (owner answer A6), so it is not one.
    /// </summary>
    internal static bool IsAssignedToGrantColumn(string? table, string column) =>
        Sprk.Bff.Api.Services.ExternalAccess.AssignedAccessMaterializer.TryParseRootLogicalName(table, out _)
        && column.StartsWith(AssignedToColumnPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// #2253 fix round 2: the Dataverse platform tables whose rows grant or scope access, refused whole to an app-only generic
    /// writer as part of <see cref="AccessTables"/> (defence in depth: the BFF app user is a System Administrator, and no
    /// Spaarke configuration has a reason to write any of them). No Spaarke reader names them, so the source scan
    /// (<c>AccessTableReaderScanTests</c>) cannot find them; this list is kept by hand, each with its reason.
    /// <list type="bullet">
    /// <item><c>role</c>: a security role (its business unit, its inheritance from a parent role).</item>
    /// <item><c>roleprivileges</c>: which privileges, at which depth, a role holds.</item>
    /// <item><c>systemuserroles</c>, <c>teamroles</c>: which roles a user or a team holds.</item>
    /// <item><c>fieldsecurityprofile</c>: a field security profile (with <c>fieldpermission</c>, already refused, its grants).</item>
    /// <item><c>systemuserprofiles</c>, <c>teamprofiles</c>: who is in a field security profile.</item>
    /// <item><c>principalobjectaccess</c>: the record shares (Dataverse writes them through GrantAccess / ModifyAccess /
    /// RevokeAccess; the BFF's own share writer is <c>DataverseWebApiService.SendShareWriteAsync</c>).</item>
    /// <item><c>teamtemplate</c>: an access team template's access rights mask.</item>
    /// <item><c>hierarchysecurityconfiguration</c>: whether, and how deep, the manager or position hierarchy grants access.</item>
    /// <item><c>position</c>: the position hierarchy (<c>parentpositionid</c>) that hierarchy security walks.</item>
    /// </list>
    /// Considered and left out: <c>privilege</c> (platform-defined, read-only); <c>systemuserbusinessunitentitymap</c>
    /// (platform-maintained); <c>appmoduleroles</c> (which roles open an app, not data access); <c>queuemembership</c>
    /// (queue item visibility; no Spaarke record is a queue item); <c>businessunit</c> and <c>team</c> (refused per column,
    /// <see cref="AccessColumns"/>: their other columns are ordinary data).
    /// </summary>
    internal static readonly IReadOnlySet<string> PlatformSecurityTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "role",
        "roleprivileges",
        "systemuserroles",
        "teamroles",
        "fieldsecurityprofile",
        "systemuserprofiles",
        "teamprofiles",
        "principalobjectaccess",
        "teamtemplate",
        "hierarchysecurityconfiguration",
        "position",
    };

    /// <summary>
    /// #2251: the tables whose rows ARE access: a row grants it, denies it, or records the membership it is derived from.
    /// The BFF app user is a System Administrator, so a generic writer naming one of these, with any column, could point a
    /// grant at another contact or raise its level or reactivate it, move a contact into an organisation (and its grants),
    /// repoint an ethical wall, or rewrite the provenance the Assigned-To rule acts on. Each is written only by the BFF's own
    /// typed writers, none of which uses these paths: the grant endpoints and <c>ExternalGrantLifecycle</c> (revoke, expiry,
    /// closure), the No Access enforcement endpoint and store, <c>AssignedAccessStore</c> (the Assigned-To materializer),
    /// and the membership's own writers. The readers' constants, so the set cannot drift from them
    /// (<c>AccessTableAppOnlyWriterTests</c>).
    /// <list type="bullet">
    /// <item><c>sprk_externalrecordaccess</c>: the grants (<c>ExternalParticipationService</c>'s grant filters,
    /// <c>ExternalGrantLifecycle</c>).</item>
    /// <item><c>sprk_contactorganization</c>: organisation membership (<c>ExternalOrganizationMembership</c>; a member is
    /// covered by the organisation's grants and walls).</item>
    /// <item><c>sprk_noaccessentry</c>: the ethical walls (<c>NoAccessListReader</c>, <c>NoAccessEnforcementStore</c>).</item>
    /// <item><c>sprk_assignedaccess</c>: the Assigned-To provenance ledger (<c>AssignedAccessStore</c>): its state decides
    /// whether the materializer grants, keeps (Adopted, Declined) or revokes access.</item>
    /// <item><c>teammembership</c>: team membership (<c>NoAccessEnforcementStore</c>, the isolation census). Dataverse
    /// refuses an update of this intersect table anyway; listing it gives the same answer before any call.</item>
    /// <item><c>fieldpermission</c> (#2253 fix round 1, found by <c>AccessTableReaderScanTests</c>): a field security
    /// profile's Read / Update grant on a secured column (<c>SecureRootInheritance.PlatformReadableTablesAsync</c> reads it).
    /// A row decides who may read or write the field-secured binding, invite and access columns.</item>
    /// <item>#2253 fix round 2: every <see cref="PlatformSecurityTables"/> table (roles, privileges, field security profiles,
    /// shares, access team templates, hierarchy security).</item>
    /// <item><c>sprk_recordtype_ref</c> (#2253 fix round 3, F3): the record-type catalogue. Its
    /// <c>sprk_recordlogicalname</c> names the table a polymorphic regarding pair points at, and access decisions read it:
    /// which root a record is filed under (<c>SecureRootInheritance.ReadRecordTypeAsync</c>), container resolution
    /// (<c>RecordContainerResolver</c>), the No Access walls (<c>NoAccessEnforcementStore.ReadRecordTypeLogicalNameAsync</c>)
    /// and which tables a field-mapping profile pushes between. It is reference data: no Spaarke writer and no playbook,
    /// output mapping or field-mapping rule writes it (live dev, read-only, 2026-10-22), so the whole table is refused.</item>
    /// <item>#2253 fix round 3 (K, the wider reader scan). <c>sprk_communicationparticipant</c>: the message-grain audience
    /// index (ADR-048). Its rows are the candidate set a message fans out to (<c>CommunicationFanOutTargetingService</c>) and
    /// the thread's participant roll-up (<c>ThreadResolver</c>). <c>sprk_communicationchannelref</c>: the binding of a thread
    /// to its former ACS chat thread (<c>sprk_externalref</c>; kept as history, ADR-046 A1, no writer since r4 task 023). It was read by
    /// the membership reconcile that projected a thread onto the chat it names, so a re-pointed row could have added one thread's audience to another chat; it stays refused. <c>sprk_specontainertypeconfig</c>
    /// and <c>sprk_speenvironment</c>: which app registration, Key Vault secret and tenant act on a container type, and the
    /// unit a type serves (<c>SpeAdminGraphService</c>, <c>ConfigEndpoints</c>). Each is written only by its typed writer
    /// (the participant indexer, the SPE admin endpoints; the channel-ref table has no writer now); no playbook, output mapping or
    /// field-mapping rule writes them (live dev, read-only, 2026-10-22).</item>
    /// <item>#2253 fix round 4. <c>sprk_communicationaccount</c> (F-2): mailbox configuration. Receive-enabled accounts are
    /// read app-only (<c>IncomingCommunicationProcessor</c>, <c>GraphSubscriptionManager</c>,
    /// <c>InboundPollingBackupService</c>), and <c>sprk_emailaddress</c>, <c>sprk_receiveenabled</c> and
    /// <c>sprk_autocreaterecords</c> decide which mailbox the BFF subscribes to and ingests into Spaarke records.
    /// <c>sprk_aisearchindex</c> (K-4): the active rows' <c>sprk_searchindexname</c> is the allow-list a caller-supplied
    /// <c>searchIndexName</c> is checked against before the BFF binds a search client to it
    /// (<c>DataverseAllowedIndexesProvider</c>, <c>KnowledgeDeploymentService.ValidateAllowedIndexAsync</c>), so a written
    /// row widens which indexes every caller may query. <c>sprk_userentityassociation</c> (K-4): the membership junction;
    /// <c>ParticipantCorrelationRung</c> reads it to file an inbound email under the matters its participants belong to, and
    /// with <c>AutoFileOptions.Rung2And3AutoFileEnabled</c> on that filing is automatic, so a forged row puts a message in
    /// front of another matter's audience. <c>sprk_speauditlog</c> (K-2, the SPE admin scan): the append-only SPE admin
    /// audit trail; its <c>sprk_containertypeconfig</c> lookup decides which admins read a row (<c>AuditLogEndpoints</c>,
    /// behind <c>SpeAdminTenantScope</c>). The account and subscription services, <c>MembershipJunctionUpdater</c> and the
    /// reconciliation job, and <c>SpeAuditService</c> are their typed writers; the BFF has no writer of
    /// <c>sprk_aisearchindex</c>: its rows are reference data written outside the BFF (the operator's
    /// <c>scripts/phase-g-lookup-migration</c>, or a person in the app). No playbook node, output mapping or
    /// field-mapping rule writes them (live dev, read-only, 2026-10-22).</item>
    /// <item>#2253 fix round 5 (K1). <c>sprk_triagecategory</c>: the classifier's category taxonomy. The offered rows'
    /// <c>sprk_name</c> and <c>sprk_classifierguidance</c> are the choices and guidance the classifier is given
    /// (<c>LookupChoicesResolver</c>), and the category it picks drives <c>CategoryRoutingGate</c>, which assigns an
    /// unfiled communication's <c>ownerid</c> to the mapped team (<c>CommunicationEnrichmentService.AssignOwningTeamAsync</c>),
    /// so a re-worded row moves mail into another team's ownership: the <c>sprk_userentityassociation</c> rationale. The
    /// BFF only reads it; no playbook node, output mapping or field-mapping rule writes it (live dev, read-only,
    /// 2026-10-22).</item>
    /// <item>ebilling-r1 task 090 (uac-r2 F4). <c>sprk_storedfile</c>: the Stored File store. Its rows decide which bytes
    /// are served to whom: <c>sprk_blobpath</c> names the blob a download streams, and the parent lookups
    /// (<c>sprk_procedureversion</c>, <c>sprk_invoice</c>, <c>sprk_billingexport</c>, <c>sprk_importbatch</c>) and <c>sprk_sourcedocument</c> are the
    /// records whose Read the caller must hold (<c>StoredFileAccessFilter</c>); the reconcile job
    /// (<c>StoredFileReconcileJob</c>) deletes a blob and its row by them when the parent is gone. A re-pointed path or parent
    /// would serve one record's file under another record's access, or delete another file's bytes. Its typed writer is
    /// <c>StoredFileService</c>; no playbook node, output mapping or field-mapping rule writes it.
    /// <c>sprk_importbatch</c> (data-onboarding-r1 task 011) is a parent lookup but deliberately NOT a secure-child parent of
    /// <c>sprk_storedfile</c> (see <c>SecureChildLineage</c>), the same as <c>sprk_billingexport</c>.</item>
    /// </list>
    /// </summary>
    internal static readonly IReadOnlySet<string> AccessTables = new HashSet<string>(
    [
        Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalGrantLifecycle.EntityLogicalName,
        Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalOrganizationMembership.EntityLogicalName,
        Sprk.Bff.Api.Infrastructure.ExternalAccess.NoAccessListReader.EntityLogicalName,
        Sprk.Bff.Api.Services.ExternalAccess.AssignedAccessStore.EntityLogicalName,
        Sprk.Bff.Api.Services.Access.SecureRootInheritance.RecordTypeRefEntity,
        Sprk.Bff.Api.Services.Communication.CommunicationFanOutTargetingService.ParticipantEntity,
        "sprk_communicationchannelref", // history table (ADR-046 A1): no writer since r4 task 023; stays refused as a write target
        "sprk_specontainertypeconfig",
        "sprk_speenvironment",
        "sprk_communicationaccount",
        Sprk.Bff.Api.Services.Ai.DataverseAllowedIndexesProvider.CatalogEntity,
        Sprk.Bff.Api.Services.Ai.Membership.MembershipJunctionUpdater.JunctionEntityLogicalName,
        "sprk_speauditlog",
        "sprk_triagecategory",
        Sprk.Bff.Api.Services.Finance.Files.StoredFileSchema.Entity,
        "teammembership",
        "fieldpermission",
        .. PlatformSecurityTables,
    ],
    StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// #2251: per secure root, the columns only the BFF writes on it: the secure flag and access columns #2220 protects on
    /// a create (<see cref="Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.SecureRootAccessColumns"/>:
    /// <c>sprk_issecure</c>, <c>sprk_accesspermission</c>, <c>sprk_accessinheritance</c>, <c>sprk_securitybu</c>), and its
    /// SharePoint Embedded container
    /// (<see cref="Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.ContainerColumn"/>). The roots are the
    /// registry's (<see cref="Sprk.Bff.Api.Services.RecordCreation.RecordTableKind.Root"/>: matter, project, work
    /// assignment). An app-only write could un-secure a matter (<c>SecureRootFilingGate.CheckAsync</c> checks only a work
    /// assignment or a project), lower its Access Permission below what a person set, move it out of its secure business
    /// unit, or point it at another root's container. Their writers are the BFF's typed ones (Make Secure / Remove Secure,
    /// Secure Record setup and provisioning, the inheritance cascade, container provisioning), none of which uses these
    /// paths. Data, not branching: a table with no entry has no such column.
    /// <para>Data-onboarding task 015 slice 4b (uac-r2, 2026-12-20): every root's value is
    /// <see cref="Spaarke.Dataverse.Invariants.RecordColumnSets.SecureRootColumns"/>, the one definition, not a copy.
    /// <c>RecordColumnSetsTests</c> pins it equal to <c>RecordTableRules.SecureRootAccessColumns</c> plus the container.</para>
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> SecureRootColumns =
        Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.All
            .Where(rule => rule.Kind == Sprk.Bff.Api.Services.RecordCreation.RecordTableKind.Root)
            .ToDictionary(
                rule => rule.Table,
                IReadOnlySet<string> (_) => Spaarke.Dataverse.Invariants.RecordColumnSets.SecureRootColumns,
                StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// #2253 fix round 1 (F1-b): per table that is not a secure root, the columns an access decision reads, refused to an
    /// app-only generic writer with <see cref="AppOnlyAccessColumnWriteReasonCode"/> in every form (as
    /// <see cref="SecureRootColumns"/>). The BFF app user is a System Administrator, so field security does not stop it.
    /// Each entry is its reader's own constant; their writers are the BFF's typed ones (the identity binder and invite flow,
    /// the standing-grant endpoints, the task-141 link, container provisioning), none of which uses these paths.
    /// <list type="bullet">
    /// <item><c>contact</c>, the identity binding (<c>ContactBindingDecision</c>): <c>sprk_externalobjectid</c> (who a
    /// contact IS), its uniqueness mirror <c>sprk_externalobjectidkey</c> (a held mirror denies a bind),
    /// <c>sprk_identityplane</c>, <c>sprk_externaltenantid</c> (a WorkforceHome contact's directory), and the pending
    /// invite <c>sprk_externalinvitedon</c> / <c>sprk_externalinvitecodehash</c> (they open the email bind).</item>
    /// <item><c>contact</c>, the removal and invite stamp (<c>ContactBindingDecision</c>; ISS-005): the removed marker
    /// <c>sprk_externalaccessremovedon</c> (a removed contact neither binds nor is re-invited), and the latest invite's
    /// <c>sprk_externalinvitedemailhash</c> / <c>sprk_externalinvitedtenantid</c> (they decide which sign-in the invite
    /// binds). And the identity-collision record (<c>DataverseContactIdentityStore.CollisionColumns</c>,
    /// <c>sprk_identitycollisionon</c>, <c>…oid</c>, <c>…plane</c>, <c>…reason</c>, <c>…parties</c>): field-secured, written
    /// only by the binder's collision flagging, and trusted empty only after a proven read. Every contact column the typed
    /// identity writers send is classified here or as ordinary data (<c>ContactAccessColumnGuardTests</c>).</item>
    /// <item><c>contact</c> and <c>sprk_organization</c>, the standing grant (<c>SubjectStandingGrantReader</c>):
    /// <c>sprk_standinggrant</c> and <c>sprk_accesspermissiongrant</c>, the standing term of the accessible set.</item>
    /// <item><c>systemuser</c>: the A9 home link <c>sprk_hometenantid</c> / <c>sprk_homeobjectid</c> (which user a home
    /// sign-in becomes; <c>ContactBindingDecision</c>) and its uniqueness mirrors <c>sprk_hometenantidkey</c> /
    /// <c>sprk_homeobjectidkey</c> (<c>DataverseContactIdentityStore</c>; a held mirror blocks a link); the task-141 link
    /// <c>sprk_primarycontact</c> and <c>sprk_isexternal</c> (<c>AssignedAccessStore</c>'s link candidates, the container
    /// membership sync, the secure-child share sync, Office edit access). #2253 fix round 2: its business unit
    /// <c>businessunitid</c> (BU-depth privileges, the acting user's container: <c>RecordContainerResolver</c>'s
    /// eligibility read; the standing-writer sync, <c>SpeContainerMembershipSync</c>; the unit's user list,
    /// <c>SecureRecordOwnerTeam.BusinessUnitUsersFilter</c>); its identity and eligibility <c>azureactivedirectoryobjectid</c>
    /// (which user a sign-in is, <c>WorkforcePrincipalResolver</c>), <c>domainname</c> (the UPN the container is granted to),
    /// <c>internalemailaddress</c> (the A9 licensed-user email read), <c>isdisabled</c>, <c>accessmode</c> and
    /// <c>applicationid</c> (eligibility: the container sync, the Assigned-To link candidates, the No Access enforcement); and
    /// the platform hierarchy-security inputs <c>parentsystemuserid</c> (manager) and <c>positionid</c>.</item>
    /// <item><c>team</c> (#2253 fix round 2): <c>businessunitid</c>, <c>name</c>, <c>teamtype</c> and <c>isdefault</c>, the
    /// four predicates that find the Secure Record owner team (<c>SecureRecordOwnerTeam.NamedOwnerTeamFilter</c>,
    /// <c>SecureChildShareSynchronizer</c>) and a unit's default team (<c>ContactIdentityStore.BuildDefaultOwnerTeamPath</c>).</item>
    /// <item><c>businessunit</c>: <c>sprk_containerid</c>, the unit's default container
    /// (<see cref="Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.ContainerColumn"/>; its users' standing
    /// writer grants, <c>SpeContainerMembershipSync</c>); (#2253 fix round 2) <c>name</c>, by which the Secure Record
    /// business unit is found (<c>SecureRecordOwnerTeam.BusinessUnitFilter</c>); and (#2253 fix round 5, F4) its parent
    /// <c>parentbusinessunitid</c>, which a plain Update can change: an SPE admin's scope is their unit and its descendants
    /// (<c>SpeAdminTenantScope</c>), the business-unit walk picks a document's container
    /// (<c>RecordContainerResolver</c>'s hierarchy read), the isolation census reads it (<c>SecureRecordIsolationCensus</c>),
    /// and Dataverse's Parent:Child privilege depth follows it. Re-parented, the Secure Record unit would come under
    /// another unit's users and admins.</item>
    /// <item>#2253 fix round 3 (K, the wider reader scan). <c>sprk_communication</c>: <c>sprk_isinternalonly</c>, which hides
    /// a message from partners (<c>CommunicationAccessFilter.EvaluateMessage</c>, <c>CommunicationInternalOnlyFloor</c>).
    /// <c>sprk_communicationthread</c>: <c>sprk_privacystate</c> (the Open / Private gate on fan-out and the partner read,
    /// <c>CommunicationOpenThreadGate</c>) and <c>sprk_threadtype</c> (who reaches a Direct thread,
    /// <c>DirectThreadAccessService</c>; its filing, <c>RecordThreadFiling</c>). <c>sprk_analysis</c>: every anchor lookup
    /// (<c>AnalysisAuthorizationFilter.AnchorColumns</c>): the read rule requires Read on each populated anchor, and with none
    /// the analysis becomes its creator's personal one. <c>sprk_communicationattachment</c>: the file pointer
    /// <c>sprk_graphdriveid</c> / <c>sprk_graphitemid</c> and the links <c>sprk_communication</c> / <c>sprk_document</c>,
    /// which decide which bytes the row names and which container it belongs with (<c>DocumentContainerRelocator</c>,
    /// <c>RecordContainerResolver.CommunicationAttachmentItemRefusalAsync</c>).</item>
    /// <item>#2253 fix round 4 (F-1). <c>sprk_emailreviewlog</c>: <c>sprk_communication</c>, the message a proposal belongs
    /// to. A caller sees a proposal, and may apply it, only when they can see that message
    /// (<c>CommunicationRecordAuthorizationFilter.AuthorizeVisibleProposalAsync</c> and
    /// <c>AuthorizeProposalCreateTaskApplyAsync</c>), and the queue feed scopes the proposals it returns, with their quoted
    /// text, by it (<c>CommunicationQueueFeedService.LoadOpenProposalItemsAsync</c>). Re-pointed at a message the caller can
    /// see, a privileged message's proposal would be shown and applied. Its target columns are not listed: the apply checks
    /// the caller's own rights on the target.</item>
    /// <item>ebilling-r1 (the #2253 reader scan, after the master merge). <c>sprk_invoicesubmission</c>: its firm
    /// <c>sprk_vendororg</c> (<c>TrackingNumberAllocator.FirmColumn</c>) and its core-record lookups
    /// <c>sprk_regardingmatter</c> / <c>sprk_regardingproject</c> / <c>sprk_regardingworkassignment</c>
    /// (<see cref="InvoiceFamilyCoreRecordGuard.CoreRecordLookups"/>). The external submission routes read the row APP-ONLY
    /// and scope it by exactly these: the list is the firm's rows filed under a record the caller can read
    /// (<c>InvoiceSubmissionService.ListAsync</c>), and one row is shown only when its firm is one of the caller's and the
    /// caller can read its core record (<c>ExternalInvoiceSubmissionAuthorizationFilter.DecideReadOneAsync</c>). Re-pointed,
    /// a submission and its tracking number, status and document id would be shown to another firm, or under another
    /// record's partners. Their writer is the intake (<c>InvoiceSubmissionService</c>, <c>TrackingNumberAllocator</c>); no
    /// generic writer re-files a submission.
    /// <para>UAC review F4 (on e371dce6bf): also its invoice <c>sprk_invoice</c>
    /// (<c>InvoiceSubmissionPersister.SubmissionInvoice</c>) and its tracking number <c>sprk_trackingnumber</c>
    /// (<c>TrackingNumberAllocator.TrackingNumberColumn</c>). The submission's <c>sprk_invoice</c> decides which invoice a stored
    /// finding belongs to: the Invoice Review read finds the submission by it (<c>InvoiceReviewReadService</c>), and the blocked
    /// view judges a same-invoice repeat Duplicate by the caller's Read of it (<c>SubmissionOverrideService.GetAsync</c>,
    /// #2294 / DEF-043). Since #2294 no tracking number is looked up (a number-only Duplicate is withheld,
    /// <c>EarlierInvoiceReadability.ReferencesOf</c>), so the number decides no access today; it stays refused, as its only
    /// writer is typed. Their writers are typed: the persister links the invoice (<c>BuildSubmissionUpdate</c>) and the
    /// allocator assigns the number; no playbook output mapping, Update Record node, field-mapping rule or Repair writes either.</para>
    /// <para>ebilling-r1 task 095c: also its tracking scope <c>sprk_trackingscope</c> (<c>TrackingNumberAllocator.ScopeColumn</c>), the
    /// firm id or <c>none</c> that the scope key pairs with the tracking number. It decides no access (no external gate reads it:
    /// <c>SubmissionTrackingScopeNotAccessGuardTests</c>), but it decides which sequence a number belongs to, so re-pointed it would let a
    /// later submission take a number the row already holds in its real scope. Its only writer is typed: the allocator writes it at
    /// create, and the schema script backfills it once; no generic writer sets it.</para>
    /// <para>ebilling-r1 task 095d-1a: also its sequence <c>sprk_submissionsequence</c> (<c>TrackingNumberAllocator.SequenceColumn</c>) and the
    /// none-scope sequence a renumber gives up <c>sprk_previoussequence</c> (<c>TrackingNumberAllocator.PreviousSequenceColumn</c>). They decide
    /// no access; they decide which tracking numbers are taken, so a generic write could make a number be issued twice. Their only writer is the
    /// allocator (at create and at the renumber). Task 095d-1b (uac-r2, binding): also the firm invoice number <c>sprk_firminvoicenumber</c>
    /// (<c>TrackingNumberAllocator.FirmInvoiceNumberColumn</c>), the allocator's at create; it decides no access, but it is the stem of every
    /// tracking number of the row. Its only other writer is typed: <c>SubmissionCommitGate</c>'s undo clears it (095d-1a). The renumber of
    /// Set firm (<c>InvoiceAssignFirmService</c> through <c>TrackingNumberAllocator.RenumberSubmissionAsync</c>) is the second typed writer
    /// of the firm, the scope, the sequence, the previous sequence and the tracking number.</para>
    /// <para>ebilling-r1 task 095c-4 (uac-r2 2026-11-03): also its outcome reason <c>sprk_outcomereasoncode</c>
    /// (<c>InvoiceSubmissionPersister.SubmissionReasonCode</c>). It decides no access, but it stores the holds that keep an invoice from
    /// approval and AP export: <c>ebilling.submission.firm_missing</c> (<c>InvoiceFirmHold</c>) and the FR-20 Blocked hold. Cleared by a
    /// generic write, an invoice with no firm could be approved. Its writers are typed: the persister and the after-steps (the pipeline),
    /// the commit gate's undo, the job's failure writes and the blocked-submission decision (<c>SubmissionOverrideService</c>).</para>
    /// <para>No vendor org scopes a Duplicate any more (#2294 removed the number lookup), so neither
    /// <c>sprk_invoice.sprk_vendororg</c> nor the submission's decides a Duplicate's detail.</para></item>
    /// <item>ebilling-r1 task 095c-4 review fix and task 095c-5 (uac-r2 2026-11-04). <c>sprk_invoice</c>: its firm hold <c>sprk_firmhold</c>
    /// (<c>InvoiceFirmHold.InvoiceHoldColumn</c>, field-secured) and its firm <c>sprk_vendororg</c>
    /// (<c>InvoiceSubmissionPersister.InvoiceVendorOrg</c>). Both decide access: the firm decides which firm's contacts see the invoice
    /// (<c>ExternalInvoiceVisibility</c>), and the hold hides the invoice from its firm while it is set. Both also decide whether the
    /// invoice can be approved, returned, corrected and exported: cleared by a generic write, the hold would no longer keep a no-firm
    /// invoice from approval; a firm set by one would be a firm no pipeline resolved. Their writers are typed: the persister writes both in the invoice's create (the
    /// firm, or the hold when there is none), and Set firm (task 095d-1b, <c>InvoiceAssignFirmService</c>) sets the firm and replaces the hold with the rerun-pending marker (EB-D-185)
    /// in its one renumber transaction. No
    /// playbook output mapping, Update Record node, field-mapping rule or Repair writes either.</item>
    /// <item>ebilling-r1 082c-2 fix round 1 (uac-r2 review F4). <c>sprk_invoice.sprk_reviewdetail</c> (<c>InvoiceReviewDetail.Column</c>):
    /// the partner-readable label of which kind of review a held invoice is in, DERIVED from its open hold reasons (ontology D-205). It
    /// decides no access and no hold (approval reads the stored submission state), but a generic write would show a label no hold backs, or
    /// leave one on a closed invoice. Its writers are typed (<c>InvoiceReviewDetailWritersGuardTests</c>); the record-creation mapping
    /// refuses it as well (<c>RecordTableRules.MappingProtectedColumns</c>).</item>
    /// <item>ebilling-r1 task 166 fix round (EB-D-200, adversarial review F1). <c>sprk_invoice</c>: its billed total <c>sprk_totalamount</c>
    /// (<c>InvoiceReviewService.InvTotalAmount</c>) and its five derived totals, <c>sprk_feestotal</c>, <c>sprk_expensestotal</c>,
    /// <c>sprk_lineadjustmentstotal</c>, <c>sprk_invoiceadjustmentstotal</c> and <c>sprk_approvedtotal</c> (<c>InvoiceTotalsService</c>). They decide
    /// no access, but the approval, the AP export and the derived Threshold read them. They are field-secured so that only the BFF application
    /// user writes them; that user is a member of the Writers profile, so field security does not stop its generic writers, and this refusal does.
    /// Their writers are typed: <c>InvoiceTotalsService</c> (the derived totals), the submission persister (the create) and
    /// <c>InvoiceCorrectionService</c> (the header correction), none of which asks this refusal
    /// (<c>InvoiceMoneyColumnsAppOnlyWriteGuardTests</c>). The record-creation mapping refuses them as well
    /// (<c>RecordTableRules.MappingProtectedColumns</c>).</item>
    /// <para>Not listed: <c>sprk_billingevent.sprk_invoice</c>. A same-invoice repeat Duplicate about a line is judged by the
    /// line's current invoice, the event's invoice (read as the caller), so the column is read. It is not refused: a line's
    /// invoice is re-pointed only to another invoice of the line's own core record and is never cleared, and every BFF write of
    /// it is held to that rule (<see cref="InvoiceFamilyCoreRecordGuard.LineInvoiceCoreRecordMismatchCode"/>,
    /// <see cref="InvoiceFamilyCoreRecordGuard.LineInvoiceClearedCode"/>; task 045g). The read is bounded: the line's invoice
    /// counts only when it is filed under the Signal's frozen core record (below).
    /// Residual (DEF-043, #2294): a same-invoice repeat on a line re-pointed within the same core record is judged by the
    /// caller's Read of the invoice it now names; a number-only Duplicate is withheld whatever the line names.</para></item>
    /// <item>UAC review F4 / DEF-043. <c>sprk_signal</c>: its frozen core-record pair <c>sprk_corerecordtype</c> /
    /// <c>sprk_corerecordid</c> (<c>SignalCoreRecordAccess.CoreRecordTypeColumn</c>, <c>CoreRecordIdColumn</c>), by which
    /// <c>SignalCoreRecordAccess.AuthorizeAsync</c> decides who reads a Signal and <c>SignalReadService.DuplicatesShownAsync</c>
    /// bounds a line Duplicate's invoice; its regarding pair <c>sprk_regardingrecordtype</c> / <c>sprk_regardingrecordid</c>
    /// (<see cref="CoreAncestorResolver.RegardingRecordTypeColumn"/>, <see cref="CoreAncestorResolver.RegardingRecordIdColumn"/>),
    /// which names the Signal's subject: <c>SignalReadService</c> reads a Duplicate's subject (an invoice or an invoice line)
    /// from it, and <c>SignalCoreRecordAccess</c> a Do-lane subject; and its invoice and invoice-line subject lookups
    /// <c>sprk_regardinginvoice</c> / <c>sprk_regardinginvoiceline</c> (<c>SignalClosureService.RegardingInvoiceColumn</c>,
    /// <c>RegardingInvoiceLineColumn</c>), which the closure reads. Re-pointed by an app-only Update Record node or output
    /// mapping, a Duplicate would be judged against another invoice. All six are the Signal's typed-writer-only columns: they are
    /// written once, at create, by the Signal writer (<c>SignalWriter.WriteAsync</c>; the subject lookup and the pair through
    /// <c>TodoRegardingBuilder.ApplySubjectLookupAndPairAsync</c>) through the ontology writer's dedicated client
    /// (<c>OntologyWriterDataverseClient</c>), and never updated; the closure and commit updates write neither, and the core-ancestor
    /// restamper moves only the stamp lookups. Generic BFF update paths can write a Signal's other columns; the core record
    /// pair is fixed after create on them (<see cref="RecordCreation.RecordTableRules.RefuseFixedAfterCreateColumns"/>). A
    /// Signal is excluded from field mapping (<c>RecordTableRules</c>, <c>OntologyContentIsNotMapped</c>). Its lane and its
    /// other subject lookups are not listed yet (<c>AccessTableReaderScanTests</c>).</item>
    /// <item>ebilling-r1 task 095d-1c (uac-r2 final review F4-1). <c>sprk_invoicesubmission</c>: the stored findings
    /// (<c>sprk_findingsjson</c>, <see cref="Sprk.Bff.Api.Services.Finance.Submission.InvoiceSubmissionPersister.SubmissionFindingsJson"/>).
    /// They decide no access, but since 1c their <c>assignFirm</c> member decides the immutable Decision Record's decider, note and date
    /// (<c>InvoiceAssignFirmService.BuildDecision</c>), so only its typed writers may change it. The typed writers are the
    /// submission persister, <c>InvoiceCorrectionReevaluation</c>, <c>SubmissionOverrideService</c>, Set firm
    /// (<c>InvoiceAssignFirmService</c>) and the re-run after it (<c>InvoiceSubmissionRerun</c>, which changes only <c>assignFirm.rulesRerun</c>
    /// in that member) and Add line (<c>InvoiceLineAddService</c>, which adds the <c>addLine</c> member and patches the findings and plan); they go
    /// through <c>IGenericEntityService</c>, not these paths. Where the column is otherwise
    /// held: app-only generic writes (an Update Record node, an output mapping, Repair) are refused here. A person-run write is blocked by
    /// field security (only the "Spaarke BFF-Managed Field Writers" profile holds update on the column), except for System Administrators,
    /// a platform rule that holds for every secured column. A create-time or repair field-mapping rule is skipped by
    /// <c>RecordTableRule.MappingProtectedColumns</c>. A field-mapping PUSH to existing rows refuses such a rule at rule selection, by
    /// this refusal as <see cref="WriteIdentity.AppOnly"/> (DI-053, <c>PushRuleSelection.TypedWriterTargetRefusal</c>): a rule is
    /// configuration, so no field-mapping rule writes a column of this registry on any surface.</item>
    /// <item>ebilling-r1 task 197 (#2274). <c>sprk_ruleset</c>: its firm-visibility columns <c>sprk_visibletofirms</c>,
    /// <c>sprk_scope</c> (<see cref="Sprk.Bff.Api.Services.Finance.Procedures.RecordRuleSet.ScopeColumn"/>) and <c>sprk_firm</c> join
    /// the app-only access-column refusal set. Their writers are typed: <see cref="Sprk.Bff.Api.Services.Finance.RuleSetService"/>,
    /// <c>ProcedureService</c> and <c>ProcedureAssignmentService</c>, which write through <see cref="IGenericEntityService"/> and do
    /// not ask this refusal. A rule set's record lookups file it (<c>SecureChildLineage</c>); its other columns are ordinary data.</item>
    /// <item>Data-onboarding task 042. <c>sprk_importbatch</c>: the columns that name a person of the batch
    /// (<see cref="Spaarke.Dataverse.Onboarding.ImportBatchStore.PersonColumns"/>). Their writers are typed: the onboarding routes.</item>
    /// <item>Data-onboarding task 041. <c>sprk_dontmonitor</c> (<see cref="Spaarke.Dataverse.Invariants.RecordColumnSets.MonitoringFlagColumn"/>)
    /// on its ten tables, three secure roots among them. It decides no access. A create's payload is refused it by
    /// <c>RecordTableRule.TableServerOwnedColumns</c>; a person-run write is held by field security, as for every column here.</item>
    /// </list>
    /// Data, not branching: a table with no entry has no such column.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> AccessColumns =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase)
        {
            // Data-onboarding task 015 step 3b (uac-r2, 2026-12-11): a contact's and an organization's sets live in
            // Spaarke.Dataverse.Invariants.RecordColumnSets, which the onboarding bulk checks read too; these entries are those sets,
            // not copies. RecordColumnSetsTests pins them equal to the ContactBindingDecision, DataverseContactIdentityStore and
            // SubjectStandingGrantReader constants they were built from.
            [Sprk.Bff.Api.Infrastructure.ExternalAccess.SubjectStandingGrantReader.ContactEntity] =
                Spaarke.Dataverse.Invariants.RecordColumnSets.ContactAccessColumns,
            [Sprk.Bff.Api.Infrastructure.ExternalAccess.SubjectStandingGrantReader.OrganizationEntity] =
                Spaarke.Dataverse.Invariants.RecordColumnSets.OrganizationAccessColumns,
            // Data-onboarding task 015 slice 4d-4: a user's set lives there too, because the shared access-model list reads it.
            [Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.SystemUserEntity] =
                Spaarke.Dataverse.Invariants.RecordColumnSets.SystemUserAccessColumns,
            [Sprk.Bff.Api.Infrastructure.Dataverse.SecureRecordOwnerTeam.TeamEntity] = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                Sprk.Bff.Api.Infrastructure.Dataverse.SecureRecordOwnerTeam.BusinessUnitColumn,
                Sprk.Bff.Api.Infrastructure.Dataverse.SecureRecordOwnerTeam.NameColumn,
                Sprk.Bff.Api.Infrastructure.Dataverse.SecureRecordOwnerTeam.TeamTypeColumn,
                Sprk.Bff.Api.Infrastructure.Dataverse.SecureRecordOwnerTeam.IsDefaultColumn,
            },
            [Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.BusinessUnitEntity] = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase)
            {
                Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.ContainerColumn,
                Sprk.Bff.Api.Infrastructure.Dataverse.SecureRecordOwnerTeam.NameColumn,
                Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.ParentBusinessUnitColumn,
            },
            [RecordThreadFiling.CommunicationTable] = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                Sprk.Bff.Api.Services.Communication.CommunicationInternalOnlyFloor.InternalOnlyField,
                Spaarke.Dataverse.Invariants.RecordColumnSets.MonitoringFlagColumn,
            },
            // Data-onboarding task 041: the Don't Monitor flag, on ten tables: these eight, the communication above and the invoice below.
            // It decides no access. Refused only, never read from here: an environment may not hold the column.
            ["sprk_matter"] = Spaarke.Dataverse.Invariants.RecordColumnSets.MonitoringFlagOnly,
            ["sprk_project"] = Spaarke.Dataverse.Invariants.RecordColumnSets.MonitoringFlagOnly,
            ["sprk_workassignment"] = Spaarke.Dataverse.Invariants.RecordColumnSets.MonitoringFlagOnly,
            ["sprk_event"] = Spaarke.Dataverse.Invariants.RecordColumnSets.MonitoringFlagOnly,
            ["sprk_todo"] = Spaarke.Dataverse.Invariants.RecordColumnSets.MonitoringFlagOnly,
            ["sprk_servicerequest"] = Spaarke.Dataverse.Invariants.RecordColumnSets.MonitoringFlagOnly,
            ["sprk_budget"] = Spaarke.Dataverse.Invariants.RecordColumnSets.MonitoringFlagOnly,
            ["sprk_budgetrevision"] = Spaarke.Dataverse.Invariants.RecordColumnSets.MonitoringFlagOnly,
            [Sprk.Bff.Api.Services.Communication.CommunicationInternalOnlyFloor.ThreadEntity] = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase)
            {
                Sprk.Bff.Api.Services.Communication.CommunicationInternalOnlyFloor.ThreadPrivacyField,
                RecordThreadFiling.ThreadTypeColumn,
            },
            [Sprk.Bff.Api.Api.Filters.AnalysisAuthorizationFilter.AnalysisEntityLogicalName] = new HashSet<string>(
                Sprk.Bff.Api.Api.Filters.AnalysisAuthorizationFilter.AnchorColumns, StringComparer.OrdinalIgnoreCase),
            [Sprk.Bff.Api.Services.Documents.DocumentContainerRelocator.AttachmentEntity] = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase)
            {
                Sprk.Bff.Api.Services.Documents.DocumentContainerRelocator.DriveColumn,
                Sprk.Bff.Api.Services.Documents.DocumentContainerRelocator.ItemColumn,
                Sprk.Bff.Api.Services.Documents.DocumentContainerRelocator.AttachmentCommunicationColumn,
                Sprk.Bff.Api.Services.Documents.DocumentContainerRelocator.AttachmentDocumentColumn,
            },
            [Sprk.Bff.Api.Api.Filters.CommunicationRecordAuthorizationFilter.EmailReviewLogEntity] = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase)
            {
                Sprk.Bff.Api.Api.Filters.CommunicationRecordAuthorizationFilter.ProposalCommunicationColumn,
            },
            [Sprk.Bff.Api.Services.Finance.Submission.TrackingNumberAllocator.SubmissionEntity] = new HashSet<string>(
                InvoiceFamilyCoreRecordGuard.CoreRecordLookups[Sprk.Bff.Api.Services.Finance.Submission.TrackingNumberAllocator.SubmissionEntity]
                    .Select(l => l.Column)
                    .Append(Sprk.Bff.Api.Services.Finance.Submission.TrackingNumberAllocator.FirmColumn)
                    .Append(Sprk.Bff.Api.Services.Finance.Submission.InvoiceSubmissionPersister.SubmissionInvoice)
                    .Append(Sprk.Bff.Api.Services.Finance.Submission.TrackingNumberAllocator.TrackingNumberColumn)
                    .Append(Sprk.Bff.Api.Services.Finance.Submission.TrackingNumberAllocator.ScopeColumn)
                    // allocator-owned; SubmissionCommitGate undo clears it (095d-1a)
                    .Append(Sprk.Bff.Api.Services.Finance.Submission.TrackingNumberAllocator.FirmInvoiceNumberColumn)
                    .Append(Sprk.Bff.Api.Services.Finance.Submission.TrackingNumberAllocator.SequenceColumn)
                    .Append(Sprk.Bff.Api.Services.Finance.Submission.TrackingNumberAllocator.PreviousSequenceColumn)
                    .Append(Sprk.Bff.Api.Services.Finance.Submission.InvoiceSubmissionPersister.SubmissionReasonCode)
                    // 095d-1c F4-1: the stored findings hold the assignFirm member that BuildDecision turns into the immutable Decision Record.
                    .Append(Sprk.Bff.Api.Services.Finance.Submission.InvoiceSubmissionPersister.SubmissionFindingsJson),
                StringComparer.OrdinalIgnoreCase),
            [Sprk.Bff.Api.Services.Finance.FinanceBaseValues.InvoiceEntity] = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                Sprk.Bff.Api.Services.Finance.Submission.InvoiceFirmHold.InvoiceHoldColumn,
                Sprk.Bff.Api.Services.Finance.Submission.InvoiceSubmissionPersister.InvoiceVendorOrg,
                // ebilling-r1 082c-2 fix round 1 (uac-r2, F4): the review detail is DERIVED from the open hold reasons (D-205) by its typed writers.
                Sprk.Bff.Api.Services.Finance.Submission.InvoiceReviewDetail.Column,
                // ebilling-r1 task 166 fix round (EB-D-200, adversarial review F1): the billed total and the five derived totals are field-secured
                // so that only the BFF application user writes them, but that user is a Writers member, so field security does not stop its generic
                // writers (an output mapping, an Update Record node, Repair). This refusal does. Their writers are typed (InvoiceTotalsService,
                // InvoiceSubmissionPersister, InvoiceCorrectionService); see InvoiceMoneyColumnsAppOnlyWriteGuardTests.
                Sprk.Bff.Api.Services.Finance.InvoiceReviewService.InvTotalAmount,
                Sprk.Bff.Api.Services.Finance.InvoiceTotalsService.InvoiceFeesTotal,
                Sprk.Bff.Api.Services.Finance.InvoiceTotalsService.InvoiceExpensesTotal,
                Sprk.Bff.Api.Services.Finance.InvoiceTotalsService.InvoiceLineAdjustmentsTotal,
                Sprk.Bff.Api.Services.Finance.InvoiceTotalsService.InvoiceInvoiceAdjustmentsTotal,
                Sprk.Bff.Api.Services.Finance.InvoiceTotalsService.InvoiceApprovedTotal,
                Spaarke.Dataverse.Invariants.RecordColumnSets.MonitoringFlagColumn,
            },
            [Sprk.Bff.Api.Services.Signals.SignalCoreRecordAccess.SignalTable] = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                Sprk.Bff.Api.Services.Signals.SignalCoreRecordAccess.CoreRecordTypeColumn,
                Sprk.Bff.Api.Services.Signals.SignalCoreRecordAccess.CoreRecordIdColumn,
                Sprk.Bff.Api.Services.Signals.SignalClosureService.RegardingInvoiceColumn,
                Sprk.Bff.Api.Services.Signals.SignalClosureService.RegardingInvoiceLineColumn,
                CoreAncestorResolver.RegardingRecordTypeColumn,
                CoreAncestorResolver.RegardingRecordIdColumn,
                // Ontology pass 2 (F1): the lane is a typed-writer-only access input (the Do-lane "private to its assignee" rule in
                // SignalCoreRecordAccess, and the Decide-lane listing), and the policy and policy version decide which policy's
                // name, work type and severity a reader is shown app-only (D-185). SignalWriter sets all three at create on its own
                // client, and no update path writes them (SignalWriter's reconcile writes only sprk_lastevaluated and sprk_duedate).
                "sprk_lane",
                "sprk_policy",
                "sprk_policyversion",
            },
            // ebilling-r1 task 197 (#2274): the rule set firm-visibility columns join the app-only access-column refusal set. Typed writers
            // only (RuleSetService, ProcedureService, ProcedureAssignmentService, through IGenericEntityService, not these paths).
            [Sprk.Bff.Api.Services.Finance.RuleSetService.RuleSetEntity] = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "sprk_visibletofirms",
                Sprk.Bff.Api.Services.Finance.Procedures.RecordRuleSet.ScopeColumn,
                "sprk_firm",
            },
            // Data-onboarding task 042: the persons of an import batch. Their writers are the onboarding routes, through ImportBatchStore and
            // OnboardingBatchCreateService.
            [Spaarke.Dataverse.Onboarding.ImportBatchStore.EntityName] = new HashSet<string>(
                Spaarke.Dataverse.Onboarding.ImportBatchStore.PersonColumns, StringComparer.OrdinalIgnoreCase),
        };

    /// <summary>
    /// Task 189 fix round C (K5): an APP-ONLY generic writer never writes a document's or (#4311) a communication's
    /// <see cref="Column"/> or its own-narrowing record (<see cref="AccessInheritance.Column"/>), nor a document's submission marker
    /// (<see cref="SubmissionMarkerColumn"/>, ebilling-r1 task 088). These writers are the Update Record playbook node
    /// (<c>UpdateRecordActionCore</c>) and an AI output mapping (<c>DataverseUpdateHandler</c>) WHATEVER identity the run
    /// writes as (#2257 fix round 1: a person's run writes AS that person, and is still asked), and the action seam when it
    /// acts for no person. A model or a configuration builds their payload, not the person running it. Only
    /// <see cref="DecideDocument"/>'s writers keep the value at max(own, inherited). A payload that lowered it, or rewrote
    /// the record, would show a user's Restricted document to partners (D7, task 188). This is the same refusal
    /// the registry's <c>TableServerOwnedColumns</c> make for a work assignment. A user's own write is not refused: the
    /// form, the user-OBO chat tools, and the action seam's apply of a proposal its impersonated user confirmed
    /// (<c>UpdateRecordPayloadSource.ConfirmedProposal</c>) all run as that user. The field-mapping push also
    /// runs as its caller, but its rules are a configuration applied to every child it reaches, so it asks this too and
    /// skips such a rule on a document (the rest of the push applies; security pass 2).
    /// <para>Task 188 round 4e: the same writers never write a document's D7 link columns either
    /// (<see cref="DocumentLinkColumns"/>, refused with <see cref="AppOnlyDocumentLinkWriteReasonCode"/>), in any form: set,
    /// cleared (a null), <c>{nav}@odata.bind</c> or <c>_{column}_value</c>, any case. Legitimate link changes go through the
    /// re-file routes (<c>RecordOwnershipResolver.ReparentAsync</c>, caller-checked), the Office create (I-19, the link in the
    /// create) and the BFF's own typed writers, none of which uses these paths. Every caller of the generic update is held to
    /// this by <c>ExternalDocumentNarrowingGuardTests</c> (round 4e).</para>
    /// <para>#2240: nor a document's BFF-owned columns (<see cref="BffOwnedDocumentColumns"/>: its file pointer, binding and
    /// legacy item id, relocation record, file path and email-archive key), refused with
    /// <see cref="AppOnlyDocumentBffColumnWriteReasonCode"/> in the same forms. Their writers are the BFF's typed ones (the upload and Office persistence, the pointer binder, the
    /// relocator, the email archive), none of which uses these paths.</para>
    /// <para>#2247: on EVERY table, nor a row's owner (<see cref="OwnerColumns"/>, refused with
    /// <see cref="AppOnlyOwnerWriteReasonCode"/>) or its creator (<see cref="CreatorColumns"/>, refused with
    /// <see cref="AppOnlyCreatorWriteReasonCode"/>), in the same forms. A writer that decides one of these itself (Repair's owner
    /// step) asks this refusal only over the columns a configuration gave it, never over the one it decided.</para>
    /// <para>#2251: nor a table whose rows are access (<see cref="AccessTables"/>: grants, organisation membership, ethical
    /// walls, the Assigned-To ledger, team membership), refused whole with <see cref="AppOnlyAccessTableWriteReasonCode"/>
    /// whatever the payload names; nor a secure root's secure flag, access columns or container
    /// (<see cref="SecureRootColumns"/>), refused with <see cref="AppOnlySecureRootWriteReasonCode"/> in the same forms. The
    /// table is matched trimmed and in any case. Out of scope, as for every code above: a write that impersonates its user
    /// for a payload that user confirmed (the action seam's apply of a <c>UpdateRecordPayloadSource.ConfirmedProposal</c>,
    /// which skips this refusal) runs under that user's own privileges, and the chat create tool
    /// checks the caller's own privileges before it writes. The field-mapping push also runs as its caller: it asks per rule
    /// (above) as <see cref="WriteIdentity.Caller"/>, which does not ask these two (#2253 fix round 1, K2). A person-started
    /// playbook run that writes AS that person is not out of scope: its Update Record node and its output mapping ask as
    /// <see cref="WriteIdentity.AppOnly"/> (#2257).</para>
    /// <para>#2253 fix round 1: nor, on a table that is not a secure root, a column an access decision reads
    /// (<see cref="AccessColumns"/>: a contact's identity binding, removal and invite stamp, collision record and standing
    /// grant, an organisation's standing grant, a
    /// user's home link, task-141 link, external flag, business unit, identity and eligibility, a team's owner-team
    /// predicates, a business unit's container, name and parent), refused with
    /// <see cref="AppOnlyAccessColumnWriteReasonCode"/>. Whatever the identity, a table that is not a bare identifier after
    /// trimming is refused first (<see cref="AppOnlyTableNameInvalidReasonCode"/>): the write would paste it into a URL.</para>
    /// <para><b>Identity</b> (<paramref name="identity"/>, K2): <see cref="WriteIdentity.Caller"/> (the field-mapping push,
    /// which runs as its caller) asks the table-name check, the refusals it asked before #2251 (the document codes, the
    /// owner, the creator), the writer-only columns (task 165d) and the BFF-owned columns of a communication and its thread
    /// (fm task 054b); the three #2251-and-later sets are left to that person's own Dataverse privileges and field security. A
    /// push's RULES are configuration, so before this per-child check the push refuses, at rule selection, every rule whose target
    /// <see cref="WriteIdentity.AppOnly"/> is refused (DI-053, <c>PushRuleSelection.TypedWriterTargetRefusal</c>).
    /// <see cref="WriteIdentity.Playbook"/> (#2250: the Update Record node and a playbook's output mapping) asks every
    /// <see cref="WriteIdentity.AppOnly"/> refusal and, last, a grant root's Assigned-To columns
    /// (<see cref="IsAssignedToGrantColumn"/>, refused with <see cref="PlaybookAssignedToWriteReasonCode"/>).</para>
    /// <para><b>Precedence</b> (the first match decides the code): a table that is not an identifier; then an access table;
    /// then, on a document or a communication, its Access Permission or own-narrowing record, then a document's D7 links, then its BFF-owned columns;
    /// then a secure root's columns; then a non-root table's access columns; then, on every table and for every identity, a
    /// writer-only column (<c>RecordTableRule.WriterOnlyColumns</c>, task 165d); then, on a communication or its thread, its
    /// BFF-owned columns (fm task 054b, every identity); then, on every table, the owner, then the creator; then, for a
    /// playbook write, a root's Assigned-To columns; then, last and for every identity, a payload key that is not a well-formed
    /// write key (<see cref="ColumnKeyMalformedReasonCode"/>, task 015 slice 4b commit 3, proposal B').</para>
    /// </summary>
    /// <returns>The refusal (nothing is written), or <see langword="null"/> when the write may proceed.</returns>
    /// <param name="table">The table the write names (trimmed here).</param>
    /// <param name="keys">The payload's keys, in any form a writer sends.</param>
    /// <param name="identity">Who the write runs as; app-only unless the caller says otherwise.</param>
    /// <param name="logger">Where the writer-only mismatch Warning goes (<see cref="WriterOnlyMismatchEventCode"/>); none when
    /// null. It changes no answer.</param>
    /// <param name="refuseWriterOnlyColumns">The writer-only refusal that words the writer-only arm;
    /// <c>RecordTableRules.RefuseWriterOnlyColumns</c> when null. A test seam (task 015 slice 4b commit 4): whatever it answers,
    /// a writer-only hit is refused, because a null answer is refused as undecided.</param>
    internal static RecordOwnerResolution? RefuseAppOnlyWrite(
        string? table, IEnumerable<string> keys, WriteIdentity identity = WriteIdentity.AppOnly, ILogger? logger = null,
        Func<string, IReadOnlyList<string>, RecordOwnerResolution?>? refuseWriterOnlyColumns = null)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var trimmed = table?.Trim();

        // #2253 fix round 1 (F1-a): only a bare identifier is compared with the sets below; anything else would reach the
        // metadata URL as something other than what the sets saw. Every identity, first.
        if (!Spaarke.Dataverse.DataverseIdentifier.IsTableName(trimmed))
        {
            return RecordOwnerResolution.Refused(AppOnlyTableNameInvalidReasonCode,
                "the table named is not a Dataverse table name, so nothing was written");
        }

        // #2250: a playbook write is app-only for every set below, and is asked the Assigned-To columns too (last).
        var appOnly = identity != WriteIdentity.Caller;

        // #2251: a table whose rows are access (AccessTables) is refused whole, whatever the payload names.
        if (appOnly && AccessTables.Contains(trimmed))
        {
            return RecordOwnerResolution.Refused(AppOnlyAccessTableWriteReasonCode,
                $"{trimmed.ToLowerInvariant()} records are set by Spaarke (they decide who may see what), so nothing was written");
        }

        // Data-onboarding task 015 slice 4b (uac-r2, 2026-12-20): the column arms, in the order this summary states (a document's or
        // a communication's narrowing, a document's D7 links and BFF-owned columns, a secure root's columns, the table's access
        // columns, its writer-only columns, the BFF-owned communication columns, the owner, the creator), are ONE pure rule in
        // Spaarke.Dataverse, which the onboarding bulk checks read too. This method passes the per-table inputs only the BFF knows
        // and keeps every reason wording. The keys go as given: the rule normalises them itself, once, and refuses a malformed
        // one only when no arm did (task 015 slice 4b commit 3, proposal B').
        var given = keys as IReadOnlyList<string> ?? keys.ToList();
        // Proposal B' (task 015 slice 4b commit 3): the one normalisation the shared rule's arms use, so the Assigned-To arm below
        // sees the same column.
        var columns = given.Select(key => SecureRootInheritance.NormalizeColumn(key).Trim()).ToList();
        var hit = Spaarke.Dataverse.Invariants.AppOnlyColumnRule.FirstRefusal(
            trimmed,
            given,
            appOnly,
            isSecureRoot: SecureRootColumns.ContainsKey(trimmed),
            accessColumns: AccessColumns.TryGetValue(trimmed, out var accessColumns) ? accessColumns : NoColumns,
            writerOnlyColumns: Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.Find(trimmed)?.WriterOnlyColumns ?? NoColumns);
        var column = hit?.Column;
        switch (hit?.Arm)
        {
            case null:
                break;

            // Task 015 slice 4b commit 3 (proposal B'): no column arm refused, but a key is not a well-formed write key. Answered
            // after the Assigned-To arm below, so that arm's code wins too; every identity.
            case Spaarke.Dataverse.Invariants.AppOnlyColumnArm.Malformed:
                break;

            // #4311: a communication records its own narrowing too (RecordTables), so its value and record are refused the same way.
            // The submission marker exists on a document only.
            case Spaarke.Dataverse.Invariants.AppOnlyColumnArm.Narrowing:
                {
                    var noun = string.Equals(trimmed, Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalDocumentNarrowing.DocumentTable, StringComparison.OrdinalIgnoreCase)
                        ? "document"
                        : "communication";
                    return RecordOwnerResolution.Refused(AppOnlyDocumentWriteReasonCode, column == SubmissionMarkerColumn
                        ? $"{column} of a document is set by Spaarke (only the invoice submission writes it, with the narrowing), so it was not written"
                        : $"{column} of a {noun} is set by Spaarke (it keeps the {noun}'s own narrowing), so it was not written");
                }

            case Spaarke.Dataverse.Invariants.AppOnlyColumnArm.DocumentLink:
                return RecordOwnerResolution.Refused(AppOnlyDocumentLinkWriteReasonCode,
                    $"{column} of a document is set by Spaarke (it decides whether partners may see the document), so it was not written");

            // #2240: the document's pointer, relocation and email-archive columns are the BFF's own (BffOwnedDocumentColumns).
            case Spaarke.Dataverse.Invariants.AppOnlyColumnArm.DocumentBffColumn:
                return RecordOwnerResolution.Refused(AppOnlyDocumentBffColumnWriteReasonCode,
                    $"{column} of a document is set by Spaarke (it names the document's file or its email), so it was not written");

            // #2251: a secure root's secure flag, access columns and container are the BFF's typed writers' (SecureRootColumns).
            case Spaarke.Dataverse.Invariants.AppOnlyColumnArm.SecureRoot:
                return RecordOwnerResolution.Refused(AppOnlySecureRootWriteReasonCode,
                    $"{column} of a secure root is set by Spaarke (it decides whether the record is secure, who may see it and " +
                    "where its files are), so it was not written");

            // #2253 fix round 1 (F1-b): a non-root table's access columns are the BFF's typed writers' (AccessColumns).
            case Spaarke.Dataverse.Invariants.AppOnlyColumnArm.AccessColumn:
                {
                    var accessColumn = column!;
                    // ebilling-r1 task 095c: the tracking scope decides no access (it is listed because its only writer is typed); say so.
                    // Task 095c-4: the outcome reason holds the invoice (firm_missing, Blocked); it decides no access either.
                    // Task 095c-5: on an invoice, the firm decides which firm's contacts see it and the firm hold hides it from that firm; both hold it from approval and export.
                    var isInvoice = string.Equals(trimmed, Sprk.Bff.Api.Services.Finance.FinanceBaseValues.InvoiceEntity, StringComparison.OrdinalIgnoreCase);
                    // 095d-1a: the sequence and the previous sequence are the allocator's too, and decide no access.
                    // 095d-1b: so is the firm invoice number (set by the allocator; an undone submission clears it).
                    // 095d-1c F4-1: the stored findings decide a Decision Record's decider, note and date; they decide no access.
                    // Data-onboarding task 041: the Don't Monitor flag decides no access, on any of its tables, the invoice included.
                    var decides = string.Equals(accessColumn, Spaarke.Dataverse.Invariants.RecordColumnSets.MonitoringFlagColumn, StringComparison.OrdinalIgnoreCase)
                        ? "it decides no access; it says whether the record is monitored, and only its own writers write it"
                        : !isInvoice && string.Equals(accessColumn, Sprk.Bff.Api.Services.Finance.Submission.InvoiceSubmissionPersister.SubmissionFindingsJson, StringComparison.OrdinalIgnoreCase)
                        ? "it decides no access; only typed writers write it: the submission persister, InvoiceCorrectionReevaluation, SubmissionOverrideService, Set firm (InvoiceAssignFirmService), its re-run (InvoiceSubmissionRerun) and Add line (InvoiceLineAddService)"
                        : !isInvoice && string.Equals(accessColumn, Sprk.Bff.Api.Services.Finance.Submission.TrackingNumberAllocator.FirmInvoiceNumberColumn, StringComparison.OrdinalIgnoreCase)
                        ? "it decides no access; only the tracking number allocator sets it"
                        : !isInvoice && (string.Equals(accessColumn, Sprk.Bff.Api.Services.Finance.Submission.TrackingNumberAllocator.ScopeColumn, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(accessColumn, Sprk.Bff.Api.Services.Finance.Submission.TrackingNumberAllocator.SequenceColumn, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(accessColumn, Sprk.Bff.Api.Services.Finance.Submission.TrackingNumberAllocator.PreviousSequenceColumn, StringComparison.OrdinalIgnoreCase))
                        ? "it decides no access; only the tracking number allocator writes it"
                        : !isInvoice && string.Equals(accessColumn, Sprk.Bff.Api.Services.Finance.Submission.InvoiceSubmissionPersister.SubmissionReasonCode, StringComparison.OrdinalIgnoreCase)
                            ? "it decides no access, but it holds the invoice from approval and export; only the submission pipeline writes it"
                            : isInvoice && string.Equals(accessColumn, Sprk.Bff.Api.Services.Finance.Submission.InvoiceReviewDetail.Column, StringComparison.OrdinalIgnoreCase)
                                ? "it decides no access; it says why the invoice is held for review, and only its typed writers derive it"
                            : isInvoice && IsInvoiceMoneyColumn(accessColumn)
                                ? "it decides no access; it is an invoice amount, and only typed writers derive it"
                            : isInvoice
                                ? "it decides which firm's contacts see the invoice, and it decides whether the invoice can be approved and exported; only the submission pipeline writes it"
                                : "it decides who may see what";
                    return RecordOwnerResolution.Refused(AppOnlyAccessColumnWriteReasonCode,
                        $"{accessColumn} of a {trimmed.ToLowerInvariant()} is set by Spaarke ({decides}), so it was not written");
                }

            // ebilling-r1 task 165d (EB-D-207; uac-r2 U1-U2, approved 2026-11-07): a column only the table's typed writer sets
            // (RecordTableRule.WriterOnlyColumns: the invoice's AP export claim). Refused for EVERY identity, the field-mapping push included,
            // and not through AccessColumns (it decides no access). Declared in RecordTableRules, which owns its code and wording: it is
            // asked here over the same normalised keys as before, and answers the column the shared rule found. Fail closed if it does not,
            // and log the disagreement (uac-r2 condition i, task 015 slice 4b commit 4): the two read the same registry, so it is a defect.
            case Spaarke.Dataverse.Invariants.AppOnlyColumnArm.WriterOnly:
                {
                    if ((refuseWriterOnlyColumns ?? Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.RefuseWriterOnlyColumns)(trimmed, columns)
                        is { } writerOnlyRefusal)
                    {
                        return writerOnlyRefusal;
                    }

                    logger?.LogWarning(
                        "{EventCode}: the shared column rule found the writer-only column {Column} of {Table}, but the writer-only refusal "
                        + "did not; the write was refused as undecided",
                        WriterOnlyMismatchEventCode, column, trimmed.ToLowerInvariant());
                    return ColumnRuleUndecided();
                }

            // fm task 054b: a communication's participants and thread lookup, and its thread's type and default flag, are the BFF's
            // own (BffOwnedCommunicationColumns). Every identity; asked after the app-only access columns so a column in both
            // sets keeps its access-column code app-only, and is still refused as the caller.
            case Spaarke.Dataverse.Invariants.AppOnlyColumnArm.BffOwnedCommunication:
                return BffOwnedCommunicationColumnRefusal(trimmed, column!);

            // #2247: on every table, the row's owner and its creator are the BFF's typed writers' (OwnerColumns, CreatorColumns).
            case Spaarke.Dataverse.Invariants.AppOnlyColumnArm.Owner:
                return RecordOwnerResolution.Refused(AppOnlyOwnerWriteReasonCode,
                    $"{column} of a record is set by Spaarke (it decides who may see the record), so it was not written");

            case Spaarke.Dataverse.Invariants.AppOnlyColumnArm.Creator:
                return RecordOwnerResolution.Refused(AppOnlyCreatorWriteReasonCode,
                    $"{column} of a record is set by Spaarke (it records who created the record), so it was not written");

            // Fail closed: the rule could not decide (an input was missing; this method never passes one null), so nothing is written.
            default:
                return ColumnRuleUndecided();
        }

        // #2250 (owner decision, option 2): a playbook never writes a root's Assigned-To columns. The materializer would grant
        // the assignee access with no grantor anyone checked; a person's own Assigned-To write goes through the form, the
        // field-mapping push, the create or a confirmed proposal, none of which asks as WriteIdentity.Playbook.
        if (identity == WriteIdentity.Playbook && columns.FirstOrDefault(c => IsAssignedToGrantColumn(trimmed, c)) is { } assigned)
        {
            return RecordOwnerResolution.Refused(PlaybookAssignedToWriteReasonCode,
                $"{assigned} of a {trimmed.ToLowerInvariant()} gives the person it names access to the record, and a playbook " +
                "does not give access, so it was not written");
        }

        // Task 015 slice 4b commit 3 (proposal B'): last, for every identity, a key that is not a well-formed write key.
        if (hit?.Arm == Spaarke.Dataverse.Invariants.AppOnlyColumnArm.Malformed)
        {
            return RecordOwnerResolution.Refused(ColumnKeyMalformedReasonCode,
                $"the payload names a column key Spaarke does not accept ('{Spaarke.Dataverse.Invariants.ShownColumnName.Of(column!)}'), so nothing was written");
        }

        return null;
    }

    /// <summary>The empty column set, for a table with no access or writer-only columns (<see cref="RefuseAppOnlyWrite"/>).</summary>
    private static readonly IReadOnlySet<string> NoColumns = System.Collections.Frozen.FrozenSet<string>.Empty;

    /// <summary>
    /// Data-onboarding task 015 slice 4b (uac-r2 condition 2): the refusal when the shared column rule could not decide
    /// (<see cref="Spaarke.Dataverse.Invariants.AppOnlyColumnArm.Undecided"/>). Fail closed: nothing is written.
    /// </summary>
    private static RecordOwnerResolution ColumnRuleUndecided() =>
        RecordOwnerResolution.Refused(Spaarke.Dataverse.Invariants.AppOnlyColumnRule.Codes.Undecided,
            "Spaarke could not decide whether this write names a column only Spaarke sets, so nothing was written");

    /// <summary>Whether <paramref name="column"/> is one of the six <c>sprk_invoice</c> amount columns the typed finance writers own (task 166,
    /// EB-D-200): the billed total and the fees, expenses, line-adjustments, invoice-adjustments and approved totals.</summary>
    private static bool IsInvoiceMoneyColumn(string column) =>
        string.Equals(column, Sprk.Bff.Api.Services.Finance.InvoiceReviewService.InvTotalAmount, StringComparison.OrdinalIgnoreCase)
        || string.Equals(column, Sprk.Bff.Api.Services.Finance.InvoiceTotalsService.InvoiceFeesTotal, StringComparison.OrdinalIgnoreCase)
        || string.Equals(column, Sprk.Bff.Api.Services.Finance.InvoiceTotalsService.InvoiceExpensesTotal, StringComparison.OrdinalIgnoreCase)
        || string.Equals(column, Sprk.Bff.Api.Services.Finance.InvoiceTotalsService.InvoiceLineAdjustmentsTotal, StringComparison.OrdinalIgnoreCase)
        || string.Equals(column, Sprk.Bff.Api.Services.Finance.InvoiceTotalsService.InvoiceInvoiceAdjustmentsTotal, StringComparison.OrdinalIgnoreCase)
        || string.Equals(column, Sprk.Bff.Api.Services.Finance.InvoiceTotalsService.InvoiceApprovedTotal, StringComparison.OrdinalIgnoreCase);

    /// <summary>What to hold and what to write on one row of a <see cref="RecordTables"/> table (task 189).</summary>
    internal sealed record DocumentDecision
    {
        /// <summary>
        /// Not null: the row's own narrowing, or its stored level, cannot be decided (fail closed). Holds the reason, which
        /// names no person; callers log it and look at the row again. Causes: its record cannot be read, or its stored value is
        /// not a known level. Its record is never written, and its value only by a raise (<see cref="RaiseOnly"/>).
        /// </summary>
        public string? Undetermined { get; init; }

        /// <summary>
        /// Task 189 fix round C (K1+K2): the row's own narrowing is not known (its record cannot be read, or this environment
        /// has no record column), so its value is only RAISED to what its parents give, never lowered, and its record is
        /// never written (<see cref="Record"/> is null). <see cref="Own"/> is null: it is not known.
        /// </summary>
        public bool RaiseOnly { get; init; }

        /// <summary>The value the row holds after the decision: max(own, inherited), or its own value when it has no parent.</summary>
        public int Target { get; init; }

        /// <summary>The stored value differs from <see cref="Target"/>, so it is written. Never on a parentless row.</summary>
        public bool WriteValue { get; init; }

        /// <summary>The record to write in the same update, or <see langword="null"/> when the stored one is current.</summary>
        public AccessInheritance? Record { get; init; }

        /// <summary>The row's own narrowing after the decision (<see langword="null"/>: it follows its parents).</summary>
        public int? Own { get; init; }

        /// <summary>The own narrowing holds the value above what the parents give: the parents' value was NOT written over it.</summary>
        public bool OwnKept { get; init; }
    }

    /// <summary>
    /// Task 189 (D7 T7a): the ONE decision for a document's Access Permission, made by both of its BFF writers (the
    /// reconcile job and the child-records create refresh). #4311: the same decision, unchanged, for a communication (every
    /// <see cref="RecordTables"/> table); "document" below reads as either. The stored value is max(own, inherited): inherited values follow
    /// the parents both ways, and an own narrowing is never widened.
    /// </summary>
    /// <remarks>
    /// <para><b>Own vs inherited</b> is task 175's classification, one copy (<see cref="AccessInheritance.OwnPermissionOf"/>):
    /// a value set outside these writers (a user's edit, a BFF writer's narrowing) becomes the document's own when it is
    /// stricter than the last inherited value or the live one; an edit at or below both removes the own narrowing and is put
    /// back to the live inherited value. So a user's Limited set after a Restricted matter widened to Standard stays Limited
    /// (the task 189 fix round's "K1 variant"). Without a
    /// record (existing rows) a value stricter than the current inherited one is own, and one equal to it is inherited. That
    /// is sound because task 173 kept every parented row equal to its parents before this task.</para>
    /// <para><b>A re-file follows the new parents.</b> The task 173 contract is kept for every row without an own narrowing
    /// (unlike task 175's "a re-file never loosens", which is for work assignments and projects).</para>
    /// <para><b>A parentless row</b> keeps its own value, which is never written (round 81). When that value narrows, it is
    /// RECORDED as its own, so a later filing keeps it.</para>
    /// <para><b>Fail closed, never below the floor</b> (fix round C, K1+K2): an unreadable record decides no own narrowing
    /// (<see cref="DocumentDecision.Undetermined"/>), so its row is decided by <see cref="DecideDocumentRaiseOnly"/>: only
    /// raised to the live floor, and its record left as it is. A stored value that is not a known level decides
    /// nothing.</para>
    /// <para><b>Every parented row gets a record</b> (fix round C, F1). Without one, a user's narrowing made in the same window
    /// as its parent tightening to the same level reads as inherited, and the document follows the parent's later widening.
    /// With the record (the last inherited value) that edit is stricter than it, so it is the user's own. Each row without a
    /// record is written once (the sweep reaches the legacy rows), then not again while nothing changes.</para>
    /// <para><b>A provisional narrowing is released by a link</b> (owner round 122). The save-time Restricted of an email that
    /// could not be identified (<see cref="AccessInheritance.OwnProvisional"/>) counts as no own value once
    /// <paramref name="communicationLinked"/> is true (<see cref="AccessInheritance.OwnPermissionOf(int, int?, AccessInheritance?, int, bool, out bool)"/>,
    /// the one place). The decision then writes the inherited value and a record with no own value and no marker, in one
    /// update; the release is one way. While it stands untouched, every record written keeps the marker; any other change of
    /// the own value drops it.</para>
    /// </remarks>
    /// <param name="stored">The row's stored <see cref="Column"/>.</param>
    /// <param name="recordText">The row's stored <see cref="AccessInheritance.Column"/>.</param>
    /// <param name="parents">The row's non-null filing parents (<see cref="ParentLineageWalk.ParentsOfAsync"/>).</param>
    /// <param name="inherited">What its parents give it (<see cref="ResolveAsync"/>); ignored when it has none.</param>
    /// <param name="communicationLinked">Owner round 122: the communication walk found a link for this document
    /// (<c>ExternalDocumentNarrowing.FindCommunicationLinksAsync</c>). False when it found none, could not decide, or was not
    /// asked; then nothing is released.</param>
    internal static DocumentDecision DecideDocument(
        int? stored, string? recordText, IReadOnlyCollection<(string Table, Guid Id)> parents, int? inherited,
        bool communicationLinked = false)
    {
        ArgumentNullException.ThrowIfNull(parents);
        var (record, unreadable) = AccessInheritance.Parse(recordText);
        if (unreadable)
            return DecideDocumentRaiseOnly(stored, parents, inherited, $"its own narrowing ({AccessInheritance.Column}) cannot be read");

        var storedRank = SecureRootInheritance.RankOf(stored);
        if (storedRank < 0)
            return new DocumentDecision { Undetermined = UnknownStoredLevel };

        if (parents.Count == 0)
        {
            var ownValue = storedRank > 0 ? stored : null;
            var parentless = new AccessInheritance(Array.Empty<string>(), false, Standard, false, ownValue);
            // Round 122: a parentless row has no link, so a provisional narrowing is never released here. It stays
            // provisional while its value is untouched.
            if (record is { OwnProvisional: true } && record.OwnPermission == ownValue)
                parentless = record.KeepingProvisionalWith(parentless);
            // Task 021b: the until-return hold is a plain own narrowing here; its marker stays while the value is untouched.
            if (record is { OwnUntilReturn: true } && record.OwnPermission == ownValue)
                parentless = record.KeepingUntilReturnWith(parentless);
            var writeParentless = record is null ? ownValue is not null : !parentless.SameAs(record);
            return new DocumentDecision
            {
                Target = SecureRootInheritance.PermissionOf(storedRank),
                Record = writeParentless ? parentless : null,
                Own = ownValue,
            };
        }

        var floorRank = SecureRootInheritance.RankOf(inherited);
        if (inherited is null || floorRank < 0)
            return new DocumentDecision { Undetermined = "what its parents give it could not be decided" };

        var own = AccessInheritance.OwnPermissionOf(
            storedRank, stored, record, floorRank, communicationLinked, out var stillProvisional);
        var targetRank = Math.Max(SecureRootInheritance.RankOf(own), floorRank);
        var target = SecureRootInheritance.PermissionOf(targetRank);
        var next = new AccessInheritance(
            Spaarke.Dataverse.Invariants.AccessInheritanceText.ParentList(parents),
            false, SecureRootInheritance.PermissionOf(floorRank), false, own);
        if (stillProvisional && record is not null)
            next = record.KeepingProvisionalWith(next); // round 122: unreleased and untouched, so it stays provisional
        // Task 021b: the until-return hold is a plain own narrowing to this rule (own stands, max(own, inherited)); its marker
        // is kept while the stored value is untouched since the record was written, so the Return release can still find it.
        // Any other stored value is a person's edit (round 87), and the record written for it carries no marker.
        if (record is { OwnUntilReturn: true } && own == record.OwnPermission
            && storedRank == Math.Max(SecureRootInheritance.RankOf(record.OwnPermission), SecureRootInheritance.RankOf(record.FloorPermission)))
            next = record.KeepingUntilReturnWith(next);
        var writeRecord = record is null || !next.SameAs(record);
        return new DocumentDecision
        {
            Target = target,
            WriteValue = stored != target,
            Record = writeRecord ? next : null,
            Own = own,
            OwnKept = targetRank > floorRank,
        };
    }

    private const string UnknownStoredLevel = "it holds an Access Permission that is not Standard, Limited or Restricted";

    /// <summary>
    /// Task 189 fix round C (K1+K2): the decision for a document whose own narrowing cannot be known: its record cannot be
    /// read (not JSON, another version, or a level inside it that is not known), or this environment has no record column
    /// (the schema script has not run). Whatever its own narrowing is, max(own, inherited) is at least what its parents give,
    /// so a stored value BELOW a decided floor is raised to the floor. Nothing else is written: a value at or above the floor
    /// is kept (it may be the user's own narrowing), nothing is ever lowered, and the record is never written (an unreadable
    /// one is left for a person to look at).
    /// </summary>
    /// <param name="stored">The row's stored <see cref="Column"/>. A level that is not known decides nothing.</param>
    /// <param name="parents">The row's non-null filing parents. A parentless row has no floor: nothing is written.</param>
    /// <param name="inherited">What its parents give it (<see cref="ResolveAsync"/>).</param>
    /// <param name="undecided">Why the own narrowing is not known, reported as <see cref="DocumentDecision.Undetermined"/>
    /// (the row is looked at again). Null when the reason is the environment (no record column): that is reported once per
    /// run, not per row.</param>
    internal static DocumentDecision DecideDocumentRaiseOnly(
        int? stored, IReadOnlyCollection<(string Table, Guid Id)> parents, int? inherited, string? undecided)
    {
        ArgumentNullException.ThrowIfNull(parents);
        var storedRank = SecureRootInheritance.RankOf(stored);
        if (storedRank < 0)
            return new DocumentDecision
            {
                Undetermined = undecided is null ? UnknownStoredLevel : $"{undecided}, and {UnknownStoredLevel}",
                RaiseOnly = true,
            };

        var floorRank = SecureRootInheritance.RankOf(inherited);
        if (parents.Count > 0 && (inherited is null || floorRank < 0))
            return new DocumentDecision
            {
                Undetermined = undecided is null
                    ? "what its parents give it could not be decided"
                    : $"{undecided}, and what its parents give it could not be decided",
                Target = SecureRootInheritance.PermissionOf(storedRank),
                RaiseOnly = true,
            };

        var raise = parents.Count > 0 && storedRank < floorRank;
        return new DocumentDecision
        {
            Undetermined = undecided,
            Target = SecureRootInheritance.PermissionOf(raise ? floorRank : storedRank),
            WriteValue = raise,
            RaiseOnly = true,
        };
    }
}

/// <summary>Task 172 (word-add-in-r1): the Access Permission of a document whose content is copied into a new one.</summary>
internal static class SourceDocumentAccessPermission
{
    /// <summary>
    /// Task 172 (word-add-in-r1): the level ONE document carries itself, for a new document made from its content: Standard, Limited or
    /// Restricted. Read as the app. A document that cannot be read or does not exist, and an unknown level, are Restricted (fail
    /// closed). Never throws, cancellation aside.
    /// </summary>
    /// <remarks>Component Justification (CLAUDE.md §11): moved out of <c>CommunicationService</c>, so every path that copies a document's
    /// content asks the same question the same way. Not in <see cref="InheritedAccessPermission"/>, which decides and never reads
    /// Dataverse itself.</remarks>
    internal static async Task<int> ReadAsync(
        IGenericEntityService dataverse, Guid documentId, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        if (documentId == Guid.Empty)
            return InheritedAccessPermission.Restricted;

        try
        {
            var row = await dataverse.RetrieveAsync("sprk_document", documentId, [InheritedAccessPermission.Column], ct).ConfigureAwait(false);
            return row is null
                ? InheritedAccessPermission.Restricted
                : InheritedAccessPermission.MostRestrictive([row.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value])
                    ?? InheritedAccessPermission.Restricted;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex,
                "The Access Permission of source document {DocumentId} could not be read; what is made from it counts as Restricted "
                + "(fail closed).", documentId);
            return InheritedAccessPermission.Restricted;
        }
    }
}
