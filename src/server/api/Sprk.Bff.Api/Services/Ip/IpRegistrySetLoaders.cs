using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 029e (review F3; contract "one query per chunk, not per row"): the IP fact loaders whose keys grow with a
/// registry host's chunk (one per right or link target), each reading a whole chunk's keys in set queries (<see cref="BatchSize"/> ids
/// per <c>In</c> condition) through the host's query function. The BFF's own write paths never use these: they read one key, as before
/// (<see cref="IpRuleFactLoaders"/>).
/// </summary>
/// <remarks>
/// <para><b>Fails closed.</b> A query that throws, or answers more than one page (<see cref="EntityCollection.MoreRecords"/>), makes every
/// key of its batch unreadable, which the cores refuse as <c>ip_check_failed</c>; never "no links" or "no siblings".</para>
/// <para>A right the query does not return is not found (the core's not-found refusal); a right with no links, or a target with no
/// inventor links, is read with none (a new right in the batch has none stored).</para>
/// </remarks>
internal static class IpRegistrySetLoaders
{
    /// <summary>The ids in one <c>In</c> condition.</summary>
    internal const int BatchSize = 200;

    private const string RightIdColumn = "sprk_iprightid";
    private const string LinkTypeIdColumn = "sprk_iplinktype_refid";
    private const string InventorLinkIdColumn = "sprk_ipinventorlinkid";
    private const string OfficeIdColumn = "sprk_countryregion_refid";
    private const string CodeAlias = "linktype";

    internal static IReadOnlyList<IReferenceFactLoader> For(Func<QueryExpression, CancellationToken, Task<EntityCollection>> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return
        [
            new RightIpTypeLoader(query), new ExistingLinksLoader(query), new InventorOrdersLoader(query),
            new RightClassContextLoader(query), new ClassDesignRowsLoader(query),
        ];
    }

    /// <summary>Runs <paramref name="build"/>'s query for each batch of <paramref name="ids"/>; a batch that fails is <c>null</c>.</summary>
    private static async Task<IReadOnlyList<(IReadOnlyList<Guid> Ids, IReadOnlyList<Entity>? Rows)>> QueryInBatchesAsync(
        Func<QueryExpression, CancellationToken, Task<EntityCollection>> query,
        IEnumerable<Guid> ids,
        Func<Guid[], QueryExpression> build,
        CancellationToken ct)
    {
        var results = new List<(IReadOnlyList<Guid>, IReadOnlyList<Entity>?)>();
        foreach (var batch in ids.Distinct().Chunk(BatchSize))
        {
            IReadOnlyList<Entity>? rows;
            try
            {
                var answer = await query(build(batch), ct).ConfigureAwait(false);
                rows = answer is null || answer.MoreRecords ? null : answer.Entities;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                rows = null;
            }

            results.Add((batch, rows));
        }

        return results;
    }

    private static QueryExpression InQuery(string table, string column, Guid[] ids, params string[] columns)
    {
        var q = new QueryExpression(table) { ColumnSet = new ColumnSet(columns) };
        q.Criteria.AddCondition(column, ConditionOperator.In, [.. ids.Cast<object>()]);
        return q;
    }

    private static Guid? IdOf(Entity row, string column) =>
        row.GetAttributeValue<EntityReference>(column) is { Id: var id } && id != Guid.Empty ? id : null;

    private static long? NumberOf(object? value) => value switch
    {
        OptionSetValue option => option.Value,
        int i => i,
        long l => l,
        _ => null,
    };

    private sealed class RightIpTypeLoader(Func<QueryExpression, CancellationToken, Task<EntityCollection>> query)
        : ReferenceFactLoader<Guid, IpCallerRead<IpRightIpType>>
    {
        public override ReferenceFactKind<Guid, IpCallerRead<IpRightIpType>> Kind => IpRuleFacts.RightIpType;

        protected override async Task<IReadOnlyDictionary<Guid, IpCallerRead<IpRightIpType>>> LoadAsync(
            IReadOnlyCollection<Guid> keys, InvariantWriteContext context, CancellationToken ct)
        {
            var found = new Dictionary<Guid, IpCallerRead<IpRightIpType>>();
            foreach (var (ids, rows) in await QueryInBatchesAsync(query, keys,
                         batch => InQuery(IpNumbering.RightTable, RightIdColumn, batch, RightIdColumn, IpNumbering.IpTypeColumn), ct)
                         .ConfigureAwait(false))
            {
                if (rows is null)
                {
                    foreach (var id in ids)
                        found[id] = IpCallerRead<IpRightIpType>.Unreadable;
                    continue;
                }

                foreach (var row in rows)
                {
                    if (ids.Contains(row.Id))
                        found[row.Id] = IpCallerRead<IpRightIpType>.Of(new IpRightIpType(NumberOf(row.GetAttributeValue<object>(IpNumbering.IpTypeColumn))));
                }
            }

            return found;
        }
    }

    /// <summary>
    /// Task 051: the right a class row or design item sits on, with its office. Two set queries per batch: the rights (IP type and
    /// office lookup), then the offices they name (with the single-application flags). A batch whose rights cannot be listed makes every
    /// right of it unreadable; one whose offices cannot be listed makes the office of each right that names one unreadable.
    /// </summary>
    private sealed class RightClassContextLoader(Func<QueryExpression, CancellationToken, Task<EntityCollection>> query)
        : ReferenceFactLoader<Guid, IpCallerRead<IpRightClassFacts>>
    {
        public override ReferenceFactKind<Guid, IpCallerRead<IpRightClassFacts>> Kind => IpRuleFacts.RightClassContext;

        protected override async Task<IReadOnlyDictionary<Guid, IpCallerRead<IpRightClassFacts>>> LoadAsync(
            IReadOnlyCollection<Guid> keys, InvariantWriteContext context, CancellationToken ct)
        {
            var found = new Dictionary<Guid, IpCallerRead<IpRightClassFacts>>();
            var rights = new List<(Guid Id, long? IpType, Guid? OfficeId)>();
            foreach (var (ids, rows) in await QueryInBatchesAsync(query, keys,
                         batch => InQuery(IpNumbering.RightTable, RightIdColumn, batch, RightIdColumn, IpNumbering.IpTypeColumn, IpNumbering.OfficeColumn), ct)
                         .ConfigureAwait(false))
            {
                if (rows is null)
                {
                    foreach (var id in ids)
                        found[id] = IpCallerRead<IpRightClassFacts>.Unreadable;
                    continue;
                }

                rights.AddRange(rows.Where(r => ids.Contains(r.Id))
                    .Select(r => (r.Id, NumberOf(r.GetAttributeValue<object>(IpNumbering.IpTypeColumn)), IdOf(r, IpNumbering.OfficeColumn))));
            }

            var offices = new Dictionary<Guid, IpCallerRead<IpOffice>>();
            foreach (var (ids, rows) in await QueryInBatchesAsync(query, rights.Where(r => r.OfficeId is not null).Select(r => r.OfficeId!.Value),
                         batch => InQuery(IpFilingTypeReader.OfficeTable, OfficeIdColumn, batch, [OfficeIdColumn, .. IpFilingTypeReader.OfficeColumnsWithLimits]), ct)
                         .ConfigureAwait(false))
            {
                foreach (var id in ids)
                    offices[id] = rows is null ? IpCallerRead<IpOffice>.Unreadable : IpCallerRead<IpOffice>.Missing;
                foreach (var row in rows ?? [])
                {
                    if (ids.Contains(row.Id))
                        offices[row.Id] = IpCallerRead<IpOffice>.Of(IpFilingTypeReader.ParseOffice(row));
                }
            }

            foreach (var (id, ipType, officeId) in rights)
            {
                found[id] = IpCallerRead<IpRightClassFacts>.Of(new IpRightClassFacts(ipType,
                    officeId is { } office ? offices.GetValueOrDefault(office, IpCallerRead<IpOffice>.Unreadable) : null));
            }

            return found;
        }
    }

    /// <summary>Task 051: the ids of the class rows (design items) already stored on each right, one set query per table and batch.</summary>
    private sealed class ClassDesignRowsLoader(Func<QueryExpression, CancellationToken, Task<EntityCollection>> query)
        : ReferenceFactLoader<IpClassDesignKey, IpCallerRead<IpClassDesignRows>>
    {
        public override ReferenceFactKind<IpClassDesignKey, IpCallerRead<IpClassDesignRows>> Kind => IpRuleFacts.ClassDesignRows;

        protected override async Task<IReadOnlyDictionary<IpClassDesignKey, IpCallerRead<IpClassDesignRows>>> LoadAsync(
            IReadOnlyCollection<IpClassDesignKey> keys, InvariantWriteContext context, CancellationToken ct)
        {
            var found = new Dictionary<IpClassDesignKey, IpCallerRead<IpClassDesignRows>>();
            foreach (var table in keys.Select(k => k.Table).Distinct(StringComparer.Ordinal))
            {
                var ofTable = keys.Where(k => k.Table == table).ToList();
                if (!IpClassDesign.IsClassOrDesignTable(table))
                {
                    foreach (var key in ofTable)
                        found[key] = IpCallerRead<IpClassDesignRows>.Unreadable;
                    continue;
                }

                var idColumn = table == IpClassDesign.ClassTable ? "sprk_iptrademarkclassid" : "sprk_ipdesignitemid";
                foreach (var (ids, rows) in await QueryInBatchesAsync(query, ofTable.Select(k => k.RightId),
                             batch => InQuery(table, IpClassDesign.RightColumn, batch, idColumn, IpClassDesign.RightColumn), ct)
                             .ConfigureAwait(false))
                {
                    var byRight = ids.ToDictionary(id => id, _ => new List<Guid>());
                    foreach (var row in rows ?? [])
                    {
                        if (IdOf(row, IpClassDesign.RightColumn) is { } right && byRight.TryGetValue(right, out var list))
                            list.Add(row.Id);
                    }

                    foreach (var (right, list) in byRight)
                    {
                        found[new IpClassDesignKey(table, right)] = rows is null
                            ? IpCallerRead<IpClassDesignRows>.Unreadable
                            : IpCallerRead<IpClassDesignRows>.Of(new IpClassDesignRows(list));
                    }
                }
            }

            return found;
        }
    }
    private sealed class ExistingLinksLoader(Func<QueryExpression, CancellationToken, Task<EntityCollection>> query)
        : ReferenceFactLoader<Guid, IpCallerRead<IpLinkCodes>>
    {
        public override ReferenceFactKind<Guid, IpCallerRead<IpLinkCodes>> Kind => IpRuleFacts.ExistingLinkTypes;

        protected override async Task<IReadOnlyDictionary<Guid, IpCallerRead<IpLinkCodes>>> LoadAsync(
            IReadOnlyCollection<Guid> keys, InvariantWriteContext context, CancellationToken ct)
        {
            var found = new Dictionary<Guid, IpCallerRead<IpLinkCodes>>();
            foreach (var (ids, rows) in await QueryInBatchesAsync(query, keys, Build, ct).ConfigureAwait(false))
            {
                if (rows is null)
                {
                    foreach (var id in ids)
                        found[id] = IpCallerRead<IpLinkCodes>.Unreadable;
                    continue;
                }

                var codes = ids.ToDictionary(id => id, _ => new List<string>());
                foreach (var row in rows)
                {
                    if (IdOf(row, IpLinks.FromRightColumn) is { } from && codes.TryGetValue(from, out var list)
                        && row.GetAttributeValue<AliasedValue>($"{CodeAlias}.{IpLinks.LinkTypeCodeColumn}")?.Value is string code)
                    {
                        list.Add(code);
                    }
                }

                foreach (var (id, list) in codes)
                    found[id] = IpCallerRead<IpLinkCodes>.Of(new IpLinkCodes(list));
            }

            return found;
        }

        private static QueryExpression Build(Guid[] batch)
        {
            var q = InQuery(IpLinks.LinkTable, IpLinks.FromRightColumn, batch, IpLinks.FromRightColumn);
            var type = q.AddLink(IpLinks.LinkTypeTable, IpLinks.LinkTypeColumn, LinkTypeIdColumn, JoinOperator.LeftOuter);
            type.EntityAlias = CodeAlias;
            type.Columns = new ColumnSet(IpLinks.LinkTypeCodeColumn);
            return q;
        }
    }

    private sealed class InventorOrdersLoader(Func<QueryExpression, CancellationToken, Task<EntityCollection>> query)
        : ReferenceFactLoader<IpPartyTarget, IpCallerRead<IpInventorOrders>>
    {
        public override ReferenceFactKind<IpPartyTarget, IpCallerRead<IpInventorOrders>> Kind => IpRuleFacts.InventorOrders;

        protected override async Task<IReadOnlyDictionary<IpPartyTarget, IpCallerRead<IpInventorOrders>>> LoadAsync(
            IReadOnlyCollection<IpPartyTarget> keys, InvariantWriteContext context, CancellationToken ct)
        {
            var found = new Dictionary<IpPartyTarget, IpCallerRead<IpInventorOrders>>();

            // A target is a right or a family, never both or neither (the BFF reader's rule): any other is unreadable.
            foreach (var odd in keys.Where(k => (k.FamilyId is null) == (k.RightId is null)))
                found[odd] = IpCallerRead<IpInventorOrders>.Unreadable;

            await LoadSideAsync(keys.Where(k => k.RightId is { } && k.FamilyId is null).ToList(), t => t.RightId!.Value,
                IpParties.RightColumn, found, ct).ConfigureAwait(false);
            await LoadSideAsync(keys.Where(k => k.FamilyId is { } && k.RightId is null).ToList(), t => t.FamilyId!.Value,
                IpParties.FamilyColumn, found, ct).ConfigureAwait(false);
            return found;
        }

        private async Task LoadSideAsync(
            IReadOnlyList<IpPartyTarget> targets, Func<IpPartyTarget, Guid> idOf, string column,
            Dictionary<IpPartyTarget, IpCallerRead<IpInventorOrders>> found, CancellationToken ct)
        {
            if (targets.Count == 0)
                return;

            var byId = targets.ToDictionary(idOf);
            foreach (var (ids, rows) in await QueryInBatchesAsync(query, byId.Keys,
                         batch => InQuery(IpParties.InventorLinkTable, column, batch,
                             InventorLinkIdColumn, IpParties.FamilyColumn, IpParties.RightColumn, IpParties.OrderColumn), ct)
                         .ConfigureAwait(false))
            {
                if (rows is null)
                {
                    foreach (var id in ids)
                        found[byId[id]] = IpCallerRead<IpInventorOrders>.Unreadable;
                    continue;
                }

                var links = ids.ToDictionary(id => id, _ => new List<IpInventorOrder>());
                foreach (var row in rows)
                {
                    if (IdOf(row, column) is { } owner && links.TryGetValue(owner, out var list))
                    {
                        list.Add(new IpInventorOrder(row.Id, IdOf(row, IpParties.FamilyColumn), IdOf(row, IpParties.RightColumn),
                            (int?)NumberOf(row.GetAttributeValue<object>(IpParties.OrderColumn))));
                    }
                }

                foreach (var (id, list) in links)
                    found[byId[id]] = IpCallerRead<IpInventorOrders>.Of(new IpInventorOrders(list));
            }
        }
    }
}
