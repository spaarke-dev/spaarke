using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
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
/// <para><b>Secure and Restricted rights are left out.</b> A right's number leaves the environment, so a right is returned only when its whole
/// chain of parents is ordinary. The chain is the right, every parent right up to the top and every family one of them is filed under. Each of
/// them has an <c>sprk_issecure</c> of "No" (an empty one is not "No"), is not owned by the Secure Record owner team and does not rank as
/// Restricted (<c>UpdateFieldHandler.RestrictedReasonAsync</c>), and <see cref="SecureChildShareSynchronizer"/> finds no secure root above the
/// right. The flag and the Restricted rule hold in an environment with no Secure Record business unit too. An answer that cannot be told leaves
/// the right out (<see cref="OrdinaryRightCheck"/>): a parent that does not come back, a loop, more than <see cref="MaxParentRights"/> parent rights, a fault. Asked again on
/// every read; nothing is kept and no setting turns it off.</para>
/// </remarks>
internal sealed class WatchedRightReader
{
    private const string RightTable = IpRightParents.RightTable;
    private const string IdColumn = "sprk_iprightid";
    private const string NumberColumn = "sprk_applicationnumbernorm";
    private const string FilingAlias = "filing";
    internal const int PageSize = 1000;
    private const int MaxPages = 500;

    /// <summary>Parent rights followed above a right (<see cref="IpRightParents"/>).</summary>
    internal const int MaxParentRights = IpRightParents.MaxParentRights;

    private readonly IGenericEntityService _entities;
    private readonly OrdinaryRightCheck _ordinary;
    private readonly ILogger<WatchedRightReader> _logger;

    public WatchedRightReader(IGenericEntityService entities, SecureChildShareSynchronizer shares, ILogger<WatchedRightReader> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        ArgumentNullException.ThrowIfNull(shares);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _ordinary = new OrdinaryRightCheck(entities, shares, logger);
    }

    /// <summary>The watched rights of <paramref name="officeSt3Code"/> whose IP type is a key of <paramref name="ipTypes"/> (option value to model type).</summary>
    internal async Task<WatchedRights> ReadAsync(
        string officeSt3Code, IReadOnlyDictionary<int, ContentIpType> ipTypes, CancellationToken ct)
    {
        var watched = await ReadAsync(BuildQuery(officeSt3Code, ipTypes.Keys), ipTypes, ct).ConfigureAwait(false);
        // Healthy when the data says so of every right, but a column that cannot be read looks the same: say it once.
        if (watched is { Assets.Count: 0, LeftOut: > 0, CheckFailed: false })
            _logger.LogWarning("[RULES-CONNECTOR] every watched right was left out ({Count}).", watched.LeftOut);
        return watched;
    }

    /// <summary>
    /// The same read and the same decision for <paramref name="rightIds"/> only: what a run asks shortly before it names them. A right that is
    /// no longer watched does not come back. <see cref="WatchedAsset.SharedNumber"/> is told within these rights only.
    /// </summary>
    internal async Task<WatchedRights> ReadAsync(
        string officeSt3Code, IReadOnlyDictionary<int, ContentIpType> ipTypes, IReadOnlyCollection<Guid> rightIds, CancellationToken ct)
    {
        if (rightIds.Count == 0)
            return new WatchedRights([], 0, false);

        var query = BuildQuery(officeSt3Code, ipTypes.Keys);
        query.Criteria.AddCondition(IdColumn, ConditionOperator.In, rightIds.Cast<object>().ToArray());
        return await ReadAsync(query, ipTypes, ct).ConfigureAwait(false);
    }

    private async Task<WatchedRights> ReadAsync(QueryExpression query, IReadOnlyDictionary<int, ContentIpType> ipTypes, CancellationToken ct)
    {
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

            var (cleared, failed) = await _ordinary.ClearedAsync(candidates, ct).ConfigureAwait(false);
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

        return new WatchedRights(assets, leftOut.Count, checkFailed);
    }

    private static QueryExpression BuildQuery(string officeSt3Code, IEnumerable<int> ipTypeValues)
    {
        var query = new QueryExpression(RightTable)
        {
            ColumnSet = new ColumnSet([NumberColumn, "sprk_iptype", .. OrdinaryRightCheck.Columns]),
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

        query.AddOrder(IdColumn, OrderType.Ascending);
        return query;
    }
}
