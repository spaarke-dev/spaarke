using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.Ip.Reading;

/// <summary>
/// The records above IP rights: every parent right up to the top and every family one of them is filed under, read level by level as the application, and the one
/// bounded walk over them. It says what is above a right, not who may see it; <see cref="OrdinaryIpRightChain"/> judges the chain.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md section 11).</b> (1) Existing: this was the BFF's own read and walk, for its check of ordinary rights, the reviewer check of a
/// candidate and the change of a right's parent. (2) Extension: it is that code, moved, because the rules job may not reference the BFF. (3) Cost of doing nothing: a second
/// copy of the walk, with its own bound. It stands apart from <c>Spaarke.Dataverse.Ip</c> because it reads: that namespace holds rules that read nothing
/// (<c>IpRuleCoreGuardTests</c>). It is the only class in this namespace; a second one is for unified-access-control-r2 to review first (held by a BFF test).
/// </remarks>
public sealed class IpRightParents
{
    /// <summary>The table of the rights.</summary>
    public const string RightTable = "sprk_ipright";

    /// <summary>The Secure Record flag of a right and of a family.</summary>
    public const string SecureColumn = "sprk_issecure";

    /// <summary>The team that owns a row; empty when a user does.</summary>
    public const string OwningTeamColumn = "owningteam";

    /// <summary>The user who owns a row; empty when a team does.</summary>
    public const string OwningUserColumn = "owninguser";

    private const string FamilyTable = "sprk_ipfamily";

    /// <summary>Parent rights followed above a right. Chains of continuations are long; a longer one than this cannot be told.</summary>
    public const int MaxParentRights = 20;

    /// <summary>Ids in one read of parents.</summary>
    public const int ParentsPerQuery = 200;

    private IpRightParents(Dictionary<(string Table, Guid Id), Entity?> read) => Read = read;

    /// <summary>
    /// What a right is filed under, in declaration order: the lookups to its families and its parent right, each with the table it names. The one definition: the BFF's
    /// <c>SecureChildLineage</c> builds its entry for the right from it. Not an entry of <see cref="RecordFilingLookups.ByTable"/>, whose readers do not ask about rights.
    /// Every table named here carries <see cref="RecordColumnSets.AccessPermissionColumn"/> (held by a BFF test).
    /// </summary>
    public static IReadOnlyList<(string Column, string Target)> FilingLookups { get; } =
        [("sprk_familyid", FamilyTable), ("sprk_regardingipfamily", FamilyTable), ("sprk_parentrightid", RightTable)];

    /// <summary>What is read of a parent right: its flag, its owner, its Access Permission and what it is filed under.</summary>
    internal static IReadOnlyList<string> RightColumns { get; } =
        [SecureColumn, OwningTeamColumn, OwningUserColumn, RecordColumnSets.AccessPermissionColumn, .. FilingLookups.Select(l => l.Column)];

    /// <summary>What is read of a family: its flag, its owner and its Access Permission.</summary>
    internal static IReadOnlyList<string> FamilyColumns { get; } =
        [SecureColumn, OwningTeamColumn, OwningUserColumn, RecordColumnSets.AccessPermissionColumn];

    /// <summary>The records read; null for one that did not come back.</summary>
    public IDictionary<(string Table, Guid Id), Entity?> Read { get; }

    /// <summary>The record as it was read; null when it did not come back or was not asked for.</summary>
    public Entity? Find(string table, Guid id) => Read.TryGetValue((table, id), out var row) ? row : null;

    /// <summary>
    /// What the rows are filed under and, level by level, what their parent rights are filed under. Every parent named by a row at most
    /// <see cref="MaxParentRights"/> parent rights up is in the answer, with <see cref="RightColumns"/> or <see cref="FamilyColumns"/>.
    /// </summary>
    public static async Task<IpRightParents> ReadAsync(IGenericEntityService entities, IReadOnlyList<Entity> rows, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(rows);
        var read = new Dictionary<(string Table, Guid Id), Entity?>();
        var level = rows;
        for (var depth = 0; depth <= MaxParentRights && level.Count > 0; depth++)
        {
            var wanted = level
                .SelectMany(row => FilingLookups.Select(l => (Table: l.Target, Id: row.GetAttributeValue<EntityReference>(l.Column)?.Id ?? Guid.Empty)))
                .Where(p => p.Id != Guid.Empty && !read.ContainsKey(p))
                .Distinct()
                .ToList();

            var next = new List<Entity>();
            foreach (var table in wanted.GroupBy(p => p.Table, p => p.Id, StringComparer.Ordinal))
            {
                foreach (var ids in table.Chunk(ParentsPerQuery))
                {
                    var query = new QueryExpression(table.Key)
                    {
                        ColumnSet = new ColumnSet([.. table.Key == RightTable ? RightColumns : FamilyColumns]),
                        NoLock = false,
                    };
                    query.Criteria.AddCondition(table.Key + "id", ConditionOperator.In, ids.Cast<object>().ToArray());
                    var found = (await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.ToDictionary(e => e.Id);
                    foreach (var id in ids)
                        read[(table.Key, id)] = found.GetValueOrDefault(id);
                    if (table.Key == RightTable)
                        next.AddRange(found.Values);
                }
            }

            level = next;
        }

        return new IpRightParents(read);
    }

    /// <summary>The walk from <paramref name="right"/> up its parent rights.</summary>
    public Walk From(Entity right) => new(this, right);

    /// <summary>One walk up the parent rights of a right.</summary>
    public sealed class Walk
    {
        private static readonly string ParentRightColumn = FilingLookups.Single(l => l.Target == RightTable).Column;

        private readonly IpRightParents _parents;
        private readonly HashSet<Guid> _passed;

        internal Walk(IpRightParents parents, Entity right)
        {
            _parents = parents;
            Current = right;
            _passed = [right.Id];
        }

        /// <summary>The right the walk stands on; first the one it started from.</summary>
        public Entity Current { get; private set; }

        /// <summary>
        /// Moves to the parent right. True: moved. False: there is none, the walk is whole. Null: it cannot be told, for a parent that did not come back, a loop
        /// and more than <see cref="MaxParentRights"/> parent rights.
        /// </summary>
        public bool? Up()
        {
            if (Current.GetAttributeValue<EntityReference>(ParentRightColumn) is not { } above || above.Id == Guid.Empty)
                return false;
            if (!_passed.Add(above.Id) || _passed.Count > MaxParentRights + 1 || _parents.Find(RightTable, above.Id) is not { } parent)
                return null;
            Current = parent;
            return true;
        }
    }
}
