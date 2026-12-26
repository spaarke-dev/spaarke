using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using IpNumberNormalizer = Sprk.Bff.Api.Services.Ip.IpNumberNormalizer;

namespace Sprk.Bff.Api.Services.Rules.Connectors;

/// <summary>
/// The rights to ask an office about; how many watched rights were left out as secure, Restricted or not determined; and whether the check
/// could not be made for some of them (<paramref name="CheckFailed"/>: a fault, or a Secure Record owner team that cannot be told).
/// </summary>
internal sealed record WatchedRights(IReadOnlyList<WatchedAsset> Assets, int LeftOut, bool CheckFailed);

/// <summary>
/// spaarke-rules-engine-r1 task 502: the rights an office connector watches: the active, not-closed <c>sprk_ipright</c> rows of one office and
/// of the IP types asked for that hold a digits-only application number. Read as the application (a background job has no caller), in pages.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>IpRightNumberMatcher</c> finds the rights of ONE printed number;
/// <c>IpFactSource</c> reads one right's facts. (2) Extension: neither lists rights. (3) Cost of doing nothing: no connector knows what to ask
/// the office about.
/// <para><b>Secure and Restricted rights are left out.</b> A right's number leaves the environment, so a right is returned only when its own
/// <c>sprk_issecure</c> reads "No", no secure root is above it, the Secure Record owner team does not own it, and neither it, nor any parent
/// right above it, nor what one of them is filed under ranks as Restricted: the decision <c>UpdateFieldHandler.HeldSecureAsync</c> makes, over
/// the same <c>RestrictedReasonAsync</c> and <see cref="SecureChildShareSynchronizer"/>, with the parent rights followed to the top. An answer
/// that cannot be told, a fault included, leaves the right out. Asked again on every read; nothing is kept and no setting turns it off.</para>
/// </remarks>
internal sealed class WatchedRightReader
{
    private const string RightTable = "sprk_ipright";
    private const string NumberColumn = "sprk_applicationnumbernorm";
    private const string FilingAlias = "filing";
    private const string SecureColumn = "sprk_issecure";
    private const string OwningTeamColumn = "owningteam";
    private const string OwningUserColumn = "owninguser";
    internal const int PageSize = 1000;
    private const int MaxPages = 500;

    /// <summary>Parent rights followed above a right. Chains of continuations are long; a longer one than this cannot be told.</summary>
    internal const int MaxParentRights = 20;

    /// <summary>Ids in one read of parents.</summary>
    internal const int ParentsPerQuery = 200;

    private readonly IGenericEntityService _entities;
    private readonly SecureChildShareSynchronizer _shares;
    private readonly ILogger<WatchedRightReader> _logger;

    public WatchedRightReader(IGenericEntityService entities, SecureChildShareSynchronizer shares, ILogger<WatchedRightReader> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _shares = shares ?? throw new ArgumentNullException(nameof(shares));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The watched rights of <paramref name="officeSt3Code"/> whose IP type is a key of <paramref name="ipTypes"/> (option value to model type).</summary>
    internal async Task<WatchedRights> ReadAsync(
        string officeSt3Code, IReadOnlyDictionary<int, ContentIpType> ipTypes, CancellationToken ct)
    {
        var query = BuildQuery(officeSt3Code, ipTypes.Keys);
        var rows = new List<(Guid Id, string Number, ContentIpType? IpType, string? FilingType)>();
        var leftOut = new HashSet<Guid>();
        var checkFailed = false;
        for (var page = 1; ; page++)
        {
            // Past the ceiling the run throws rather than silently watch only part of the portfolio.
            if (page > MaxPages)
                throw new InvalidOperationException($"More than {MaxPages * PageSize} watched rights.");

            var result = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            var candidates = new List<Entity>();
            foreach (var row in result.Entities)
            {
                // A US application number is digits only; anything else is another office's form and is not sent.
                if (IpNumberNormalizer.Normalise(row.GetAttributeValue<string>(NumberColumn)) is not { } number || !number.All(char.IsAsciiDigit))
                    continue;

                var type = row.GetAttributeValue<OptionSetValue>("sprk_iptype")?.Value is { } value && ipTypes.TryGetValue(value, out var mapped)
                    ? mapped
                    : (ContentIpType?)null;
                var filing = row.GetAttributeValue<AliasedValue>(FilingAlias + ".sprk_code")?.Value as string;
                rows.Add((row.Id, number, type, filing));
                candidates.Add(row);
            }

            var (cleared, failed) = await ClearedAsync(candidates, ct).ConfigureAwait(false);
            checkFailed |= failed;
            leftOut.UnionWith(candidates.Select(r => r.Id).Where(id => !cleared.Contains(id)));

            if (!result.MoreRecords)
                break;
            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = result.PagingCookie;
        }

        var shared = rows.GroupBy(r => r.Number, StringComparer.Ordinal)
            .Where(g => g.Select(r => r.Id).Distinct().Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.Ordinal);

        var assets = rows.Where(r => !leftOut.Contains(r.Id))
            .DistinctBy(r => r.Id)
            .Select(r => new WatchedAsset(r.Id, r.Number, r.IpType, r.FilingType, shared.Contains(r.Number)))
            .ToList();
        // Healthy when the data says so of every right, but a column that cannot be read looks the same: say it once.
        if (assets.Count == 0 && leftOut.Count > 0 && !checkFailed)
            _logger.LogWarning("[RULES-CONNECTOR] every watched right was left out ({Count}).", leftOut.Count);

        return new WatchedRights(assets, leftOut.Count, checkFailed);
    }

    /// <summary>
    /// The ids of one page's rows that may be named to an office (see the class remarks), and whether the check could not be made: then none
    /// that needed it is named. Parents are read in batches and the walk is asked once for the page.
    /// </summary>
    private async Task<(HashSet<Guid> Cleared, bool Failed)> ClearedAsync(IReadOnlyList<Entity> rows, CancellationToken ct)
    {
        // An empty flag is not "No" (the ownership walk reads a root's the same way); a row with no owner column cannot be told.
        var open = rows.Where(r => r.GetAttributeValue<bool?>(SecureColumn) == false
                && (r.Contains(OwningTeamColumn) || r.Contains(OwningUserColumn)))
            .ToList();
        if (open.Count == 0)
            return ([], false);

        try
        {
            var lineage = SecureChildLineage.Children[RightTable];
            var parents = await ReadParentsAsync(lineage, open, ct).ConfigureAwait(false);
            var unrestricted = new List<Entity>();
            foreach (var row in open)
            {
                if (await UnrestrictedAsync(lineage, row, parents, ct).ConfigureAwait(false))
                    unrestricted.Add(row);
            }

            open = unrestricted;
            if (open.Count == 0)
                return ([], false);

            var secureTeam = await _shares.SecureOwnerTeamAsync(ct).ConfigureAwait(false);
            if (secureTeam.Refusal is not null)
            {
                _logger.LogWarning("[RULES-CONNECTOR] the Secure Record owner team cannot be told; a page of rights is left out.");
                return ([], true);
            }

            // No Secure Record business unit in this environment: nothing is secure by what it is filed under or who owns it.
            if (secureTeam.TeamId is not { } teamId)
                return (open.Select(r => r.Id).ToHashSet(), false);

            var groups = open.Select(r => (IReadOnlyCollection<Entity>)new[] { r }).ToList();
            var above = await _shares.SecureRootsAboveEachAsync(groups, teamId, ct).ConfigureAwait(false);
            if (above.Count != open.Count)
                throw new InvalidOperationException("The secure-root walk did not answer every right.");

            var secureOwners = new HashSet<Guid>();
            foreach (var owner in open.Select(TeamOf).OfType<Guid>().Distinct())
            {
                if (await _shares.IsSecureOwnerTeamAsync(owner, ct).ConfigureAwait(false))
                    secureOwners.Add(owner);
            }

            var cleared = open.Where((row, i) =>
                    above[i] is { Status: SecureChildShareSyncStatus.Completed, Roots.Count: 0, Undetermined.Count: 0, UndeterminedRowRefs.Count: 0 }
                    && !(TeamOf(row) is { } team && secureOwners.Contains(team)))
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
    /// What the rows are filed under and, level by level, what their parent rights are filed under; null for a parent that does not come back.
    /// Every parent named by a row at most <see cref="MaxParentRights"/> parent rights up is in the answer.
    /// </summary>
    private async Task<Dictionary<(string Table, Guid Id), Entity?>> ReadParentsAsync(
        SecureChildLineage.Table lineage, IReadOnlyList<Entity> rows, CancellationToken ct)
    {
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
                            ? new ColumnSet([.. UpdateFieldHandler.RestrictedColumns(lineage)])
                            : new ColumnSet(InheritedAccessPermission.Column),
                        NoLock = false,
                    };
                    query.Criteria.AddCondition(table.Key + "id", ConditionOperator.In, ids.Cast<object>().ToArray());
                    var found = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.ToDictionary(e => e.Id);
                    foreach (var id in ids)
                        read[(table.Key, id)] = found.GetValueOrDefault(id);
                    if (table.Key == RightTable)
                        next.AddRange(found.Values);
                }
            }

            level = next;
        }

        return read;
    }

    /// <summary>
    /// Whether neither the right nor any parent right above it is Restricted or filed under something Restricted. A parent that does not come
    /// back, a loop and more than <see cref="MaxParentRights"/> parent rights cannot be told, which is no.
    /// </summary>
    private async Task<bool> UnrestrictedAsync(
        SecureChildLineage.Table lineage, Entity row, Dictionary<(string Table, Guid Id), Entity?> parents, CancellationToken ct)
    {
        var parentRight = lineage.Lookups.Single(l => l.Value == RightTable).Key;
        var passed = new HashSet<Guid> { row.Id };
        for (var current = row; ;)
        {
            if (await UpdateFieldHandler.RestrictedReasonAsync(_entities, lineage, current, ct, parents).ConfigureAwait(false) is not null)
                return false;
            if (current.GetAttributeValue<EntityReference>(parentRight) is not { } above || above.Id == Guid.Empty)
                return true;
            if (!passed.Add(above.Id) || passed.Count > MaxParentRights + 1 || parents.GetValueOrDefault((RightTable, above.Id)) is not { } parent)
                return false;
            current = parent;
        }
    }

    private static Guid? TeamOf(Entity row) => row.GetAttributeValue<EntityReference>(OwningTeamColumn)?.Id;

    private static QueryExpression BuildQuery(string officeSt3Code, IEnumerable<int> ipTypeValues)
    {
        var lineage = SecureChildLineage.Children[RightTable];
        var query = new QueryExpression(RightTable)
        {
            // With the columns the secure check reads: the flag, the owner, what the Restricted step reads and what the right is filed under.
            ColumnSet = new ColumnSet(
            [
                NumberColumn, "sprk_iptype", SecureColumn, OwningTeamColumn, OwningUserColumn,
                .. UpdateFieldHandler.RestrictedColumns(lineage).Union(lineage.LineageColumns),
            ]),
            PageInfo = new PagingInfo { Count = PageSize, PageNumber = 1 },
        };
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.Criteria.AddCondition(NumberColumn, ConditionOperator.NotNull);
        query.Criteria.AddCondition("sprk_iptype", ConditionOperator.In, ipTypeValues.Cast<object>().ToArray());

        // Not closed. A right with no stage has no lifecycle and is watched: an imported right must not go unwatched.
        var open = new FilterExpression(LogicalOperator.Or);
        open.AddCondition(IpStatus.LifecycleColumn, ConditionOperator.Null);
        open.AddCondition(IpStatus.LifecycleColumn, ConditionOperator.NotEqual, (int)IpStatus.ClosedLifecycle);
        query.Criteria.AddFilter(open);

        var office = query.AddLink("sprk_countryregion_ref", "sprk_officeid", "sprk_countryregion_refid", JoinOperator.Inner);
        office.LinkCriteria.AddCondition("sprk_st3code", ConditionOperator.Equal, officeSt3Code);

        var filing = query.AddLink("sprk_ipfilingtype_ref", "sprk_filingtypeid", "sprk_ipfilingtype_refid", JoinOperator.LeftOuter);
        filing.Columns = new ColumnSet("sprk_code");
        filing.EntityAlias = FilingAlias;

        query.AddOrder("sprk_iprightid", OrderType.Ascending);
        return query;
    }
}
