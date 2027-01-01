using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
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
/// every call reads the records again.</para>
/// <para><b>Complete or not.</b> The answer says when a record that a row names was not read (<see cref="Answer.Told.IsComplete"/>). A citation is
/// no filing: the matter an IP right cites is neither read nor reported. Neither is a person: a regarding pair that names one is not
/// reported. A table without an Access Permission counts as Standard.</para>
/// <para><b>An empty value is decided on only when it is known to be empty.</b> The columns read from each table of the walk have to be not
/// field-secured, or proven to be readable for the application (<see cref="SecuredColumnReads"/>); otherwise the answer is
/// <see cref="ColumnsNotProven"/>, except that a Restricted level that was read stays the answer.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="InheritedAccessPermission.ResolveAsync"/> answers what a row takes
/// from its parents, and its filing map ends at a service request; <see cref="SourceDocumentAccessPermission"/> reads one document only; the
/// container rules' own walk (<c>RecordContainerResolver.LevelOfEmailAsync</c>) answers for an email only, and only whether it is stricter
/// than Standard. Extension: none can change its answer without changing what is written or where files go. This walk was the email
/// door's own. Cost of doing nothing: the docketing intake steps would need another copy of it.</para>
/// </remarks>
internal static class FiledAccessLevel
{
    private const string RequestTable = "sprk_servicerequest";
    private const string DocumentTable = "sprk_document";
    private const string ThreadTable = "sprk_communicationthread";
    private const string ProjectTable = "sprk_project";

    /// <summary>A person too, but not in the container rules' own list: a pair they cannot classify stays refused there.</summary>
    private const string UserTable = "systemuser";

    /// <summary>The type column of a communication thread's regarding pair; every other table has
    /// <see cref="CoreAncestorResolver.RegardingRecordTypeColumn"/>.</summary>
    private const string ThreadPairTypeColumn = "sprk_regardingrecordtype_ref";

    /// <summary>More levels than the walk follows.</summary>
    internal const string TooDeep = "too_deep";

    /// <summary>The record or one above it does not exist.</summary>
    internal const string RecordMissing = "record_missing";

    /// <summary>A regarding pair that does not say which record it names.</summary>
    internal const string PairUnknown = "pair_unknown";

    /// <summary>The filing of a record of this table is not known to the walk.</summary>
    internal const string TableUnknown = "table_unknown";

    /// <summary>A record of the walk is of a table whose columns may hold a value that the application cannot read. It lasts until the
    /// application's rights are corrected; the log names the table and the columns.</summary>
    internal const string ColumnsNotProven = "columns_not_proven";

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
        /// <param name="NamingUnread">The records of the walk that name yet another record that was not read: in a link that is not followed, or
        /// in a regarding pair that no lookup of the row repeats and that does not name a person.</param>
        /// <param name="PairsWithoutRecord">Those of <paramref name="NamingUnread"/> whose regarding pair holds a record type and no record id: reading
        /// them again changes nothing until the pair is completed or cleared.</param>
        internal sealed record Told(
            int Level, IReadOnlyList<(string Table, Guid Id)> Above, IReadOnlyList<Guid> RequestsNotRead,
            IReadOnlyList<(string Table, Guid Id)> NamingUnread, IReadOnlyList<(string Table, Guid Id)> PairsWithoutRecord) : Answer
        {
            internal bool NamesUnreadRecord => NamingUnread.Count > 0;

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
        InheritedAccessPermission.Column, CoreAncestorResolver.RegardingRecordIdColumn, CoreAncestorResolver.RegardingRecordTypeColumn, ThreadPairTypeColumn,
        .. RequestLookups.SelectMany(columns => columns)
            .Concat(OtherLinks.SelectMany(columns => columns))
            .Concat(Filing.Keys.SelectMany(table => ChildAncestorLinks.For(table)?.PartyRegardingColumns ?? []))
            .Distinct(StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>
    /// <see cref="ReadAsync"/> for <paramref name="self"/> and, in turn, for every service request the answers name: one answer over all of them, so
    /// it names no request that was not read. More requests than the walk has levels are not told.
    /// </summary>
    /// <param name="dataverse">Reads as the app.</param>
    /// <param name="columns">The columns a table has.</param>
    /// <param name="self">The record asked about.</param>
    /// <param name="logger">Takes the Warning that names a table and its columns without a proof.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <param name="documentLevels">The level a document counts with instead of the one it stores, by document id.</param>
    internal static async Task<Answer> ReadThroughRequestsAsync(
        IGenericEntityService dataverse, CoreAncestorResolver.EntityColumnProbe columns, (string Table, Guid Id) self, ILogger logger, CancellationToken ct,
        IReadOnlyDictionary<Guid, int>? documentLevels = null)
    {
        var strictest = InheritedAccessPermission.Standard;
        var read = new HashSet<(string Table, Guid Id)>();
        var naming = new List<Naming>();
        self.Table = self.Table.ToLowerInvariant();
        var asked = new HashSet<(string Table, Guid Id)> { self };
        var toAsk = new Queue<(string Table, Guid Id)>(asked);
        for (var requests = 0; toAsk.TryDequeue(out var record); requests++)
        {
            if (requests > ParentLineageWalk.MaxDepth)
                return new Answer.NotTold(TooDeep);

            var (ended, level, requestsNotRead) = await WalkAsync(dataverse, columns, record, read, naming, documentLevels, logger, ct).ConfigureAwait(false);
            if (ended is not null)
                return ended;
            if (level == InheritedAccessPermission.Limited)
                strictest = level;
            foreach (var request in requestsNotRead.Select(id => (RequestTable, id)).Where(asked.Add))
                toAsk.Enqueue(request);
        }

        return ToldOf(strictest, self, read, [], naming);
    }

    /// <summary>The answer for <paramref name="self"/>. The stored level of every record on the way is ranked, an inherited one too. A read fault propagates.</summary>
    internal static async Task<Answer> ReadAsync(
        IGenericEntityService dataverse, CoreAncestorResolver.EntityColumnProbe columns, (string Table, Guid Id) self, ILogger logger, CancellationToken ct)
    {
        self.Table = self.Table.ToLowerInvariant();
        var read = new HashSet<(string Table, Guid Id)>();
        var naming = new List<Naming>();
        var (ended, level, requests) = await WalkAsync(dataverse, columns, self, read, naming, documentLevels: null, logger, ct).ConfigureAwait(false);
        return ended ?? ToldOf(level, self, read, requests, naming);
    }

    /// <summary>A record of the walk that names one the walk does not follow. <paramref name="Named"/> is null when it does not say which.</summary>
    private readonly record struct Naming(string Table, Guid Id, Guid? Named, bool HasTypeOnly = false);

    /// <summary>A record that names one which was read after all names nothing unread: a work assignment made from an email names that email back.</summary>
    private static Answer.Told ToldOf(
        int level, (string Table, Guid Id) self, HashSet<(string Table, Guid Id)> read, IReadOnlyCollection<Guid> requests,
        IReadOnlyCollection<Naming> naming) =>
        new(level, [.. read.Where(record => record != self)], [.. requests],
            [.. naming.Where(row => !read.Any(record => record.Id == row.Named)).Select(row => (row.Table, row.Id)).Distinct()],
            [.. naming.Where(row => row.HasTypeOnly).Select(row => (row.Table, row.Id)).Distinct()]);

    /// <summary>One walk from <paramref name="self"/>: the answer that ended it, or its strictest level and the requests it names and did not read.
    /// It adds the records it read to <paramref name="read"/>, and those that name another record to <paramref name="naming"/>.</summary>
    private static async Task<(Answer? Ended, int Level, IReadOnlyCollection<Guid> RequestsNotRead)> WalkAsync(
        IGenericEntityService dataverse, CoreAncestorResolver.EntityColumnProbe columns, (string Table, Guid Id) self,
        HashSet<(string Table, Guid Id)> read, List<Naming> naming,
        IReadOnlyDictionary<Guid, int>? documentLevels, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(columns);
        if (!IsKnown(self.Table))
            return Ended(new Answer.NotTold(TableUnknown));

        var walk = new ParentLineageWalk(dataverse, columns, Columns, Filing);
        var strictest = InheritedAccessPermission.Standard;
        var requests = new HashSet<Guid>();
        var seen = new HashSet<(string Table, Guid Id)> { self };
        IReadOnlyList<(string Table, Guid Id)> level = [self];
        for (var depth = 0; level.Count > 0; depth++)
        {
            if (depth > ParentLineageWalk.MaxDepth)
                return Ended(new Answer.NotTold(TooDeep));

            var next = new List<(string Table, Guid Id)>();
            foreach (var (table, id) in level)
            {
                // Asked before the row is read, so that a right given in between proves nothing about it.
                var isReadable = await SecuredColumnReads.AreProvenAsync(
                    dataverse, table, await walk.ColumnsForAsync(table, ct).ConfigureAwait(false), logger, ct).ConfigureAwait(false);
                if ((await walk.RowsAsync(table, [id], ct).ConfigureAwait(false)).FirstOrDefault() is not { } row)
                    return Ended(new Answer.NotTold(RecordMissing));

                var stored = table == DocumentTable && documentLevels?.TryGetValue(id, out var counted) == true
                    ? counted
                    : row.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value;
                if (InheritedAccessPermission.RanksAsRestricted(stored))
                    return Ended(new Answer.Restricted());
                if (!isReadable)
                    return Ended(new Answer.NotTold(ColumnsNotProven));
                if (stored == InheritedAccessPermission.Limited)
                    strictest = InheritedAccessPermission.Limited;

                requests.UnionWith(RequestLookups[table]
                    .Select(column => row.GetAttributeValue<EntityReference>(column)?.Id ?? Guid.Empty).Where(request => request != Guid.Empty));
                var parents = await walk.ParentsOfAsync(row, ct).ConfigureAwait(false);
                next.AddRange(parents.Where(seen.Add));
                var (paired, isUnknown) = await PairParentOfAsync(dataverse, row, parents, ct).ConfigureAwait(false);
                if (isUnknown)
                    return Ended(new Answer.NotTold(PairUnknown));
                if (paired is { } parent && seen.Add(parent))
                    next.Add(parent);
                var isFollowed = (Guid named) => named == paired?.Id || parents.Any(above => above.Id == named);
                naming.AddRange(IsKnown(table) ? LinksNotRead(row, isFollowed).Select(named => new Naming(table, id, named)) : [new Naming(table, id, null)]);
                if (HasTypeWithoutRecord(row))
                    naming.Add(new Naming(table, id, null, HasTypeOnly: true));
                else if (IsKnown(table) && NamesUnreadInItsPair(row, isFollowed) && !await PairNamesAPersonAsync(dataverse, row, ct).ConfigureAwait(false))
                    naming.Add(new Naming(table, id, PairIdOf(row)));
            }

            level = next;
        }

        requests.RemoveWhere(request => seen.Contains((RequestTable, request)));
        read.UnionWith(seen);
        return (null, strictest, requests);

        static (Answer?, int, IReadOnlyCollection<Guid>) Ended(Answer answer) => (answer, InheritedAccessPermission.Standard, []);
    }

    private static bool IsKnown(string table) =>
        Filing.ContainsKey(table) || ChildAncestorLinks.KindOf(table) == ChildAncestorLinks.RecordKind.Root;

    /// <summary>What a link of the row names that is neither followed nor one of its requests.</summary>
    private static IEnumerable<Guid> LinksNotRead(Entity row, Func<Guid, bool> isFollowed) =>
        OtherLinks[row.LogicalName].Select(row.GetAttributeValue<EntityReference>).OfType<EntityReference>()
            .Select(named => named.Id).Where(id => !isFollowed(id));

    /// <summary>Whether the row's regarding pair names a record that is not followed and that no lookup of the row repeats.</summary>
    private static bool NamesUnreadInItsPair(Entity row, Func<Guid, bool> isFollowed) =>
        !string.IsNullOrWhiteSpace(row.GetAttributeValue<string>(CoreAncestorResolver.RegardingRecordIdColumn))
        && RecordContainerResolver.NamesARecordOnlyInItsPair(
            row, id => isFollowed(id) || row.Attributes.Values.OfType<EntityReference>().Any(named => named.Id == id));

    /// <summary>Whether the row's regarding pair holds a record type and no record id. A matter has a type column and no pair.</summary>
    private static bool HasTypeWithoutRecord(Entity row) =>
        (Filing.ContainsKey(row.LogicalName) || row.LogicalName == ProjectTable) && PairTypeOf(row) is not null
        && string.IsNullOrWhiteSpace(row.GetAttributeValue<string>(CoreAncestorResolver.RegardingRecordIdColumn));

    /// <summary>The type of the row's regarding pair, from whichever of the two columns holds one.</summary>
    private static EntityReference? PairTypeOf(Entity row) =>
        row.GetAttributeValue<EntityReference>(CoreAncestorResolver.RegardingRecordTypeColumn) ?? row.GetAttributeValue<EntityReference>(ThreadPairTypeColumn);

    /// <summary>The record id of the row's regarding pair; null: it holds none, or none that is one.</summary>
    private static Guid? PairIdOf(Entity row) =>
        Guid.TryParse(row.GetAttributeValue<string>(CoreAncestorResolver.RegardingRecordIdColumn), out var id) && id != Guid.Empty ? id : null;

    /// <summary>Whether the row's regarding pair names a person, so it names no filing: its type says so, or it is the pair of a thread that holds
    /// no type and a user has exactly its id.</summary>
    private static async Task<bool> PairNamesAPersonAsync(IGenericEntityService dataverse, Entity row, CancellationToken ct) =>
        PairIdOf(row) is { } id
        && (PairTypeOf(row) is null
            ? row.LogicalName == ThreadTable && await IsUserAsync(dataverse, id, ct).ConfigureAwait(false)
            : IsPerson(await PairTableAsync(dataverse, row, ct).ConfigureAwait(false)));

    /// <summary>Whether a user with this id exists, a disabled one too. A read fault propagates.</summary>
    private static async Task<bool> IsUserAsync(IGenericEntityService dataverse, Guid id, CancellationToken ct)
    {
        var query = new QueryExpression(UserTable) { ColumnSet = new ColumnSet(UserTable + "id"), TopCount = 1 };
        query.Criteria.AddCondition(UserTable + "id", ConditionOperator.Equal, id);
        return (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.Count > 0;
    }

    private static bool IsPerson(string? table) =>
        table == UserTable || (table is not null && ChildAncestorLinks.KindOf(table) == ChildAncestorLinks.RecordKind.Party);

    /// <summary>The table that the type of the row's regarding pair names, read from the type's own row; null: no type, no such row, or a row
    /// without a name. A read fault propagates.</summary>
    private static async Task<string?> PairTableAsync(IGenericEntityService dataverse, Entity row, CancellationToken ct)
    {
        if (PairTypeOf(row) is not { } type)
            return null;

        var query = new QueryExpression(SecureRootInheritance.RecordTypeRefEntity) { ColumnSet = new ColumnSet("sprk_recordlogicalname"), TopCount = 1 };
        query.Criteria.AddCondition(SecureRootInheritance.RecordTypeRefEntity + "id", ConditionOperator.Equal, type.Id);
        var named = (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault()
            ?.GetAttributeValue<string>("sprk_recordlogicalname")?.Trim().ToLowerInvariant();
        return string.IsNullOrEmpty(named) ? null : named;
    }

    /// <summary>
    /// The record a request's or a project's regarding pair names when no lookup repeats it, the two tables whose pair files a record on its
    /// own. A request's pair without a type, or whose type names a person, is not followed.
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

        if (string.IsNullOrWhiteSpace(text) || type is null)
            return (null, false);
        if (!Guid.TryParse(text.Trim(), out var id))
            return (null, true);
        if (typed.Any(p => p.Id == id))
            return (null, false);

        var named = await PairTableAsync(dataverse, row, ct).ConfigureAwait(false);
        return IsPerson(named) ? (null, false)
            : named is null || ChildAncestorLinks.KindOf(named) is null ? (null, true)
            : ((named, id), false);
    }
}
