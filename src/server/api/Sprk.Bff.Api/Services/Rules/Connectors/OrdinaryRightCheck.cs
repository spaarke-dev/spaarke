using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;

namespace Sprk.Bff.Api.Services.Rules.Connectors;

/// <summary>
/// spaarke-rules-engine-r1 tasks 502 and 511: which rights are ordinary in their whole chain of parents. The docketing intake harness is to ask it
/// (task 511). It is not the office connectors' check: they may ask about every active right (<see cref="WatchedRightReader"/>).
/// </summary>
/// <remarks>
/// <para><b>The rule.</b> The chain is the right, every parent right up to the top and every family one of them is filed under. Each of
/// them has an <c>sprk_issecure</c> of "No" (an empty one is not "No"), is not owned by the Secure Record owner team and does not rank as
/// Restricted (<c>UpdateFieldHandler.RestrictedReasonAsync</c>), and <see cref="SecureChildShareSynchronizer"/> finds no secure root above the
/// right. The flag and the Restricted rule hold in an environment with no Secure Record business unit too. A right whose answer cannot be told is not
/// ordinary: a parent that does not come back, a loop, more than <see cref="IpRightParents.MaxParentRights"/> parent rights, a fault.</para>
/// <para>Nothing is kept: every call reads again, and no setting turns it off.</para>
/// </remarks>
internal sealed class OrdinaryRightCheck
{
    private const string RightTable = IpRightParents.RightTable;
    private const string SecureColumn = IpRightParents.SecureColumn;
    private const string OwningTeamColumn = IpRightParents.OwningTeamColumn;
    private const string OwningUserColumn = "owninguser";
    private const int MaxParentRights = IpRightParents.MaxParentRights;

    /// <summary>The columns of a right <see cref="ClearedAsync"/> needs: the flag, the owner, what the Restricted step reads and what it is filed under.</summary>
    internal static readonly string[] Columns =
    [
        SecureColumn, OwningTeamColumn, OwningUserColumn,
        .. UpdateFieldHandler.RestrictedColumns(IpRightParents.Lineage).Union(IpRightParents.Lineage.LineageColumns),
    ];

    private readonly IGenericEntityService _entities;
    private readonly SecureChildShareSynchronizer _shares;
    private readonly ILogger _logger;

    public OrdinaryRightCheck(IGenericEntityService entities, SecureChildShareSynchronizer shares, ILogger logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _shares = shares ?? throw new ArgumentNullException(nameof(shares));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Those of <paramref name="rightIds"/> that are ordinary, inactive and closed rights included. A right that does not come back is not
    /// among them. Throws when the check could not be made.
    /// </summary>
    internal async Task<IReadOnlySet<Guid>> OrdinaryAsync(IReadOnlyCollection<Guid> rightIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rightIds);
        var ids = rightIds.Distinct().ToArray();
        if (ids.Length == 0)
            return new HashSet<Guid>();

        var query = new QueryExpression(RightTable) { ColumnSet = new ColumnSet(Columns), TopCount = ids.Length };
        query.Criteria.AddCondition(RightTable + "id", ConditionOperator.In, ids.Cast<object>().ToArray());
        var rows = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;
        var (cleared, failed) = await ClearedAsync([.. rows], ct).ConfigureAwait(false);
        return failed ? throw new InvalidOperationException("Whether the rights are ordinary could not be checked.") : cleared;
    }

    /// <summary>
    /// The ids of one page's rows that are ordinary (see the class remarks), and whether the check could not be made: then none
    /// that needed it is named. Parents are read in batches and the walk is asked once for the page.
    /// </summary>
    internal async Task<(HashSet<Guid> Cleared, bool Failed)> ClearedAsync(IReadOnlyList<Entity> rows, CancellationToken ct)
    {
        // A row with no owner column cannot be told.
        var open = rows.Where(r => FlaggedOrdinary(r)
                && (r.Contains(OwningTeamColumn) || r.Contains(OwningUserColumn)))
            .ToList();
        if (open.Count == 0)
            return ([], false);

        try
        {
            var lineage = IpRightParents.Lineage;
            var parents = await IpRightParents.ReadAsync(_entities, open, ct).ConfigureAwait(false);
            var ordinary = new List<Entity>();
            var parentTeams = new Dictionary<Guid, IReadOnlySet<Guid>>();
            foreach (var row in open)
            {
                if (await OrdinaryParentsAsync(lineage, row, parents, ct).ConfigureAwait(false) is not { } teams)
                    continue;
                ordinary.Add(row);
                parentTeams[row.Id] = teams;
            }

            open = ordinary;
            if (open.Count == 0)
                return ([], false);

            var (secureTeam, isUnknown) = await SecureTeamAsync(ct).ConfigureAwait(false);
            if (isUnknown)
            {
                _logger.LogWarning("[RULES-CONNECTOR] the Secure Record owner team cannot be told; a page of rights is left out.");
                return ([], true);
            }

            // No Secure Record business unit in this environment: no owner makes a record secure, and the flags were read above.
            if (secureTeam is not { } teamId)
                return (open.Select(r => r.Id).ToHashSet(), false);

            var groups = open.Select(r => (IReadOnlyCollection<Entity>)new[] { r }).ToList();
            var above = await _shares.SecureRootsAboveEachAsync(groups, teamId, ct).ConfigureAwait(false);
            if (above.Count != open.Count)
                throw new InvalidOperationException("The secure-root walk did not answer every right.");

            var cleared = open.Where((row, i) =>
                    above[i] is { Status: SecureChildShareSyncStatus.Completed, Roots.Count: 0, Undetermined.Count: 0, UndeterminedRowRefs.Count: 0 }
                    && TeamOf(row) != teamId
                    && !parentTeams[row.Id].Contains(teamId))
                .Select(r => r.Id)
                .ToHashSet();
            return (cleared, false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-CONNECTOR] the secure check faulted ({ExceptionType}); a page of rights is left out.", ex.GetType().Name);
            return ([], true);
        }
    }

    /// <summary>
    /// The Secure Record owner team; null when this environment has none. Unknown when it cannot be told: also when the settings name a unit or
    /// team that is not there.
    /// </summary>
    internal async Task<(Guid? TeamId, bool IsUnknown)> SecureTeamAsync(CancellationToken ct)
    {
        var (team, refusal) = await _shares.SecureOwnerTeamAsync(ct).ConfigureAwait(false);
        return (team, refusal is not null || (team is null && _shares.HasSecureSettings));
    }

    /// <summary>
    /// The teams that own the parents above the right, when no parent is flagged secure and neither the right nor a parent is Restricted;
    /// otherwise null. A parent that does not come back, one with an empty flag, a loop and more than <see cref="MaxParentRights"/> parent
    /// rights cannot be told, which is null too.
    /// </summary>
    private async Task<IReadOnlySet<Guid>?> OrdinaryParentsAsync(
        SecureChildLineage.Table lineage, Entity row, IpRightParents parents, CancellationToken ct)
    {
        var teams = new HashSet<Guid>();
        for (var walk = parents.From(row); ;)
        {
            var current = walk.Current;
            if (await UpdateFieldHandler.RestrictedReasonAsync(_entities, lineage, current, ct, parents.Read).ConfigureAwait(false) is not null)
                return null;
            foreach (var (column, table) in lineage.Lookups)
            {
                if (current.GetAttributeValue<EntityReference>(column) is not { } named || named.Id == Guid.Empty)
                    continue;
                if (parents.Find(table, named.Id) is not { } parentRow || !FlaggedOrdinary(parentRow))
                    return null;
                if (TeamOf(parentRow) is { } team)
                    teams.Add(team);
            }

            if (walk.Up() is not { } moved)
                return null;
            if (!moved)
                return teams;
        }
    }

    /// <summary>Whether the row's secure flag reads "No". An empty one does not: every row holds a value, so it could not be read.</summary>
    private static bool FlaggedOrdinary(Entity row) => row.GetAttributeValue<bool?>(SecureColumn) == false;

    private static Guid? TeamOf(Entity row) => row.GetAttributeValue<EntityReference>(OwningTeamColumn)?.Id;
}
