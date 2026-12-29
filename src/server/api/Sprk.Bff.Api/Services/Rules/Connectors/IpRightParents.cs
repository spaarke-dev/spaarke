using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;

namespace Sprk.Bff.Api.Services.Rules.Connectors;

/// <summary>
/// The records above IP rights: every parent right up to the top and every family one of them is filed under, read level by level as the application, and the one
/// bounded walk over them. Used by the office connectors (<see cref="WatchedRightReader"/>) and the reviewer check of a candidate.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md section 11).</b> (1) Existing: this was <see cref="WatchedRightReader"/>'s own read and walk. (2) Extension: it is that
/// code, moved; that class decides what may be sent to an office, which the reviewer check does not ask. (3) Cost of doing nothing: a second copy of the walk, with
/// its own bound.
/// </remarks>
internal sealed class IpRightParents
{
    internal const string RightTable = "sprk_ipright";
    internal const string SecureColumn = "sprk_issecure";
    internal const string OwningTeamColumn = "owningteam";

    /// <summary>Parent rights followed above a right. Chains of continuations are long; a longer one than this cannot be told.</summary>
    internal const int MaxParentRights = 20;

    /// <summary>Ids in one read of parents.</summary>
    internal const int ParentsPerQuery = 200;

    private IpRightParents(Dictionary<(string Table, Guid Id), Entity?> read) => Read = read;

    /// <summary>What a right is filed under: the lookups to its families and its parent right.</summary>
    internal static SecureChildLineage.Table Lineage => SecureChildLineage.Children[RightTable];

    /// <summary>The records read; null for one that did not come back.</summary>
    internal IDictionary<(string Table, Guid Id), Entity?> Read { get; }

    internal Entity? Find(string table, Guid id) => Read.TryGetValue((table, id), out var row) ? row : null;

    /// <summary>
    /// What the rows are filed under and, level by level, what their parent rights are filed under. Every parent named by a row at most
    /// <see cref="MaxParentRights"/> parent rights up is in the answer, with its flag, its owner team and what the Restricted step reads.
    /// </summary>
    internal static async Task<IpRightParents> ReadAsync(IGenericEntityService entities, IReadOnlyList<Entity> rows, CancellationToken ct)
    {
        var lineage = Lineage;
        var read = new Dictionary<(string Table, Guid Id), Entity?>();
        var level = rows;
        for (var depth = 0; depth <= MaxParentRights && level.Count > 0; depth++)
        {
            var wanted = level
                .SelectMany(row => lineage.Lookups.Select(l => (Table: l.Value, Id: row.GetAttributeValue<EntityReference>(l.Key)?.Id ?? Guid.Empty)))
                .Where(p => p.Id != Guid.Empty && InheritedAccessPermission.SourceCarriesColumn(p.Table) && !read.ContainsKey(p))
                .Distinct()
                .ToList();

            var next = new List<Entity>();
            foreach (var table in wanted.GroupBy(p => p.Table, p => p.Id, StringComparer.Ordinal))
            {
                foreach (var ids in table.Chunk(ParentsPerQuery))
                {
                    var query = new QueryExpression(table.Key)
                    {
                        ColumnSet = table.Key == RightTable
                            ? new ColumnSet([SecureColumn, OwningTeamColumn, .. UpdateFieldHandler.RestrictedColumns(lineage)])
                            : new ColumnSet(SecureColumn, OwningTeamColumn, InheritedAccessPermission.Column),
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
    internal Walk From(Entity right) => new(this, right);

    /// <summary>One walk up the parent rights of a right.</summary>
    internal sealed class Walk
    {
        private static readonly string ParentRightColumn = Lineage.Lookups.Single(l => l.Value == RightTable).Key;

        private readonly IpRightParents _parents;
        private readonly HashSet<Guid> _passed;

        internal Walk(IpRightParents parents, Entity right)
        {
            _parents = parents;
            Current = right;
            _passed = [right.Id];
        }

        /// <summary>The right the walk stands on; first the one it started from.</summary>
        internal Entity Current { get; private set; }

        /// <summary>
        /// Moves to the parent right. True: moved. False: there is none, the walk is whole. Null: it cannot be told, for a parent that did not come back, a loop
        /// and more than <see cref="MaxParentRights"/> parent rights.
        /// </summary>
        internal bool? Up()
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
