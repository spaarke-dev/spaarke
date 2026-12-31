using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Reading;
using Sprk.Bff.Api.Services.Access;

namespace Sprk.Bff.Api.Services.Rules.Connectors;

/// <summary>
/// spaarke-rules-engine-r1 tasks 502 and 511: which rights are ordinary in their whole chain of parents. The docketing intake harness is to ask it
/// (task 511). It is not the office connectors' check: they may ask about every active right (<see cref="WatchedRightReader"/>).
/// </summary>
/// <remarks>
/// <para><b>The rule.</b> The right's chain is ordinary (<see cref="OrdinaryIpRightChain"/>: the right, every parent right and every family above it), and
/// <see cref="SecureChildShareSynchronizer"/> finds no secure root above the right. The flag and the Restricted rule hold in an environment with no Secure Record business unit too. A right whose answer cannot be told is not
/// ordinary: a parent that does not come back or shows no owner, a loop, more than <see cref="IpRightParents.MaxParentRights"/> parent rights, a fault.</para>
/// <para>Nothing is kept: every call reads again, and no setting turns it off.</para>
/// </remarks>
internal sealed class OrdinaryRightCheck
{
    private const string RightTable = IpRightParents.RightTable;

    /// <summary>The columns of a right <see cref="ClearedAsync"/> needs: those of its chain and what the secure-root walk reads.</summary>
    internal static readonly string[] Columns =
        [.. OrdinaryIpRightChain.Columns.Union(SecureChildLineage.Children[RightTable].LineageColumns)];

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
        // A row with no owner cannot be told.
        var open = rows.Where(OrdinaryIpRightChain.IsFlaggedOrdinaryWithOwner).ToList();
        if (open.Count == 0)
            return ([], false);

        try
        {
            var parents = await IpRightParents.ReadAsync(_entities, open, ct).ConfigureAwait(false);
            var chains = new Dictionary<Guid, OrdinaryIpRightChain>();
            foreach (var row in open)
            {
                if (OrdinaryIpRightChain.Of(row, parents) is { } chain)
                    chains[row.Id] = chain;
            }

            open = open.Where(r => chains.ContainsKey(r.Id)).ToList();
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
                    && chains[row.Id].IsOrdinary(teamId))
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
}
