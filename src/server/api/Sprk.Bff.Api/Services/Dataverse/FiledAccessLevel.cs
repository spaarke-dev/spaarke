using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Access;
using ChildAncestorLinks = Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.ChildAncestorLinks;

namespace Sprk.Bff.Api.Services.Dataverse;

/// <summary>
/// The strictest Access Permission stored on a record and on the records it is filed under, at any depth, through a service request and beyond.
/// </summary>
/// <remarks>
/// <para><b>The level only.</b> Whether the record is under a secure record is a separate question that this class does not ask: the container
/// rules answer it (<see cref="RecordContainerResolver"/>), or <c>SecureChildShareSynchronizer.SecureRootsAboveEachAsync</c>. Read as the app;
/// every call reads again.</para>
/// <para><b>Complete or not.</b> The answer says when a record that a row names was not read (<see cref="Answer.Told.IsComplete"/>). A citation is
/// no filing: the matter an IP right cites is neither read nor reported. A table without an Access Permission counts as Standard.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="InheritedAccessPermission.ResolveAsync"/> answers what a row takes
/// from its parents, and its filing map ends at a service request; <see cref="SourceDocumentAccessPermission"/> reads one document only; the
/// container rules' own walk (<c>RecordContainerResolver.LevelOfEmailAsync</c>) answers for an email only, and only whether it is stricter
/// than Standard. Extension: none can change its answer without changing what is written or where files go. This walk was the email
/// door's own. Cost of doing nothing: the docketing intake steps would need another copy of it.</para>
/// </remarks>
internal static class FiledAccessLevel
{
    private const string RequestTable = "sprk_servicerequest";

    /// <summary>More levels than the walk follows.</summary>
    internal const string TooDeep = "too_deep";

    /// <summary>The record or one above it does not exist.</summary>
    internal const string RecordMissing = "record_missing";

    /// <summary>A regarding pair that does not say which record it names.</summary>
    internal const string PairUnknown = "pair_unknown";

    /// <summary>The filing of a record of this table is not known to the walk.</summary>
    internal const string TableUnknown = "table_unknown";

    /// <summary>What the walk found. Only <see cref="Told"/> carries a level.</summary>
    internal abstract record Answer
    {
        private Answer() { }

        /// <summary>It cannot be told, for this reason.</summary>
        internal sealed record NotTold(string Reason) : Answer;

        /// <summary>The record or one above it is Restricted, or stores a level that is not known. The walk ended there, so it names no records.</summary>
        internal sealed record Restricted : Answer;

        /// <summary>Every record the walk followed was read and none is Restricted.</summary>
        /// <param name="Level">The strictest level any of them stores, Standard or Limited; an empty one is Standard. Unless
        /// <see cref="IsComplete"/>, a record that was not read may store a stricter one.</param>
        /// <param name="Above">Every record above the row that the walk followed.</param>
        /// <param name="RequestsNotRead">The service requests that a lookup of a record of the walk names and the walk did not follow. Each can be
        /// asked about in turn, and can name further ones.</param>
        /// <param name="NamesUnreadRecord">A record of the walk names yet another record that was not read: in a link that is not followed, or in a
        /// regarding pair that no lookup of the row repeats.</param>
        internal sealed record Told(
            int Level, IReadOnlyList<(string Table, Guid Id)> Above, IReadOnlyList<Guid> RequestsNotRead, bool NamesUnreadRecord) : Answer
        {
            /// <summary>No record of the walk names a record that was not read, so <see cref="Level"/> is the whole answer.</summary>
            internal bool IsComplete => RequestsNotRead.Count == 0 && !NamesUnreadRecord;
        }
    }

    /// <summary>
    /// Which lookups file a record under another: the one lineage map, and the two kinds of record it leaves out, a request (the links the
    /// container rules follow) and a project or work assignment (their own filing lookups).
    /// </summary>
    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Filing =
        new Dictionary<string, IReadOnlyDictionary<string, string>>(ParentLineage.ChildFiling, StringComparer.OrdinalIgnoreCase)
        {
            [RequestTable] = ChildAncestorLinks.For(RequestTable)!.FollowedLinks
                .ToDictionary(l => l.LinkColumn, l => l.Target, StringComparer.OrdinalIgnoreCase),
            [SecureRootInheritance.WorkAssignment] = SecureRootInheritance.TypedLookupsOf(SecureRootInheritance.WorkAssignment)
                .ToDictionary(l => l.Column, l => l.Table, StringComparer.OrdinalIgnoreCase),
        };

    /// <summary>The lookups that name a service request, per table: the family map's rows that <see cref="Filing"/> leaves out.</summary>
    private static readonly ILookup<string, string> RequestLookups = RecordFamilyEdges.All
        .Where(e => e.ParentTable == RequestTable && !(Filing.TryGetValue(e.ChildTable, out var followed) && followed.ContainsKey(e.LookupColumn)))
        .ToLookup(e => e.ChildTable, e => e.LookupColumn, StringComparer.OrdinalIgnoreCase);

    /// <summary>The links of the container rules that <see cref="Filing"/> does not follow, per table; <see cref="RequestLookups"/> are apart.</summary>
    private static readonly ILookup<string, string> OtherLinks = Filing
        .SelectMany(table => (ChildAncestorLinks.For(table.Key)?.LinkColumns ?? [])
            .Where(column => !table.Value.ContainsKey(column) && !RequestLookups[table.Key].Contains(column, StringComparer.OrdinalIgnoreCase))
            .Select(column => (Table: table.Key, Column: column)))
        .ToLookup(link => link.Table, link => link.Column, StringComparer.OrdinalIgnoreCase);

    private static readonly IReadOnlyList<string> Columns =
    [
        InheritedAccessPermission.Column, CoreAncestorResolver.RegardingRecordIdColumn, CoreAncestorResolver.RegardingRecordTypeColumn,
        .. RequestLookups.SelectMany(columns => columns)
            .Concat(OtherLinks.SelectMany(columns => columns))
            .Concat(Filing.Keys.SelectMany(table => ChildAncestorLinks.For(table)?.PartyRegardingColumns ?? []))
            .Distinct(StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>The answer for <paramref name="self"/>. The stored level of every record on the way is ranked, an inherited one too. A read fault propagates.</summary>
    internal static async Task<Answer> ReadAsync(
        IGenericEntityService dataverse, CoreAncestorResolver.EntityColumnProbe columns, (string Table, Guid Id) self, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(columns);
        self.Table = self.Table.ToLowerInvariant();
        if (!IsKnown(self.Table))
            return new Answer.NotTold(TableUnknown);

        var walk = new ParentLineageWalk(dataverse, columns, Columns, Filing);
        var strictest = InheritedAccessPermission.Standard;
        var namesUnread = false;
        var requests = new HashSet<Guid>();
        var seen = new HashSet<(string Table, Guid Id)> { self };
        IReadOnlyList<(string Table, Guid Id)> level = [self];
        for (var depth = 0; level.Count > 0; depth++)
        {
            if (depth > ParentLineageWalk.MaxDepth)
                return new Answer.NotTold(TooDeep);

            var next = new List<(string Table, Guid Id)>();
            foreach (var (table, id) in level)
            {
                if ((await walk.RowsAsync(table, [id], ct).ConfigureAwait(false)).FirstOrDefault() is not { } row)
                    return new Answer.NotTold(RecordMissing);

                var stored = row.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value;
                if (InheritedAccessPermission.RanksAsRestricted(stored))
                    return new Answer.Restricted();
                if (stored == InheritedAccessPermission.Limited)
                    strictest = InheritedAccessPermission.Limited;

                requests.UnionWith(RequestLookups[table]
                    .Select(column => row.GetAttributeValue<EntityReference>(column)?.Id ?? Guid.Empty).Where(request => request != Guid.Empty));
                var parents = await walk.ParentsOfAsync(row, ct).ConfigureAwait(false);
                next.AddRange(parents.Where(seen.Add));
                var (paired, isUnknown) = await PairParentOfAsync(dataverse, row, parents, ct).ConfigureAwait(false);
                if (isUnknown)
                    return new Answer.NotTold(PairUnknown);
                if (paired is { } parent && seen.Add(parent))
                    next.Add(parent);
                namesUnread |= !IsKnown(table) || NamesRecordNotRead(row, parents, paired?.Id);
            }

            level = next;
        }

        requests.RemoveWhere(request => seen.Contains((RequestTable, request)));
        seen.Remove(self);
        return new Answer.Told(strictest, [.. seen], [.. requests], namesUnread);
    }

    private static bool IsKnown(string table) =>
        Filing.ContainsKey(table) || ChildAncestorLinks.KindOf(table) == ChildAncestorLinks.RecordKind.Root;

    /// <summary>Whether a link or the regarding pair of the row names a record that is neither followed nor one of its requests or parties.</summary>
    private static bool NamesRecordNotRead(Entity row, IReadOnlyList<(string Table, Guid Id)> parents, Guid? paired)
    {
        bool IsFollowed(Guid id) => id == paired || parents.Any(parent => parent.Id == id);
        var hasPair = Filing.ContainsKey(row.LogicalName)
            || !string.IsNullOrWhiteSpace(row.GetAttributeValue<string>(CoreAncestorResolver.RegardingRecordIdColumn));
        return OtherLinks[row.LogicalName].Any(column => row.GetAttributeValue<EntityReference>(column) is { } named && !IsFollowed(named.Id))
            || (hasPair && RecordContainerResolver.NamesARecordOnlyInItsPair(
                row, id => IsFollowed(id) || row.Attributes.Values.OfType<EntityReference>().Any(named => named.Id == id)));
    }

    /// <summary>
    /// The record a request's or a project's regarding pair names when no lookup repeats it, the two tables whose pair files a record on its
    /// own. A request's pair without a type is not followed.
    /// </summary>
    private static async Task<((string Table, Guid Id)? Parent, bool IsUnknown)> PairParentOfAsync(
        IGenericEntityService dataverse, Entity row, IReadOnlyList<(string Table, Guid Id)> typed, CancellationToken ct)
    {
        var text = row.GetAttributeValue<string>(CoreAncestorResolver.RegardingRecordIdColumn);
        var type = row.GetAttributeValue<EntityReference>(CoreAncestorResolver.RegardingRecordTypeColumn)?.Id;
        if (row.LogicalName != RequestTable)
        {
            var (parent, undetermined) = await SecureRootInheritance.PairParentAsync(dataverse, row.LogicalName, text, type, ct).ConfigureAwait(false);
            return (parent is null ? null : (parent.EntityLogicalName, parent.RecordId), undetermined is not null);
        }

        if (string.IsNullOrWhiteSpace(text) || type is not { } typeId)
            return (null, false);
        if (!Guid.TryParse(text.Trim(), out var id))
            return (null, true);
        if (typed.Any(p => p.Id == id))
            return (null, false);

        var named = (await dataverse.RetrieveAsync(SecureRootInheritance.RecordTypeRefEntity, typeId, ["sprk_recordlogicalname"], ct).ConfigureAwait(false))
            .GetAttributeValue<string>("sprk_recordlogicalname")?.Trim().ToLowerInvariant();
        return string.IsNullOrEmpty(named) || ChildAncestorLinks.KindOf(named) is not { } kind
            ? (null, true)
            : (kind == ChildAncestorLinks.RecordKind.Party ? null : (named, id), false);
    }
}
