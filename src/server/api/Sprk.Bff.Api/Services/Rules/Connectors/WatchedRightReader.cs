using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Reading;
using Spaarke.Rules.Model;
using IpNumberNormalizer = Sprk.Bff.Api.Services.Ip.IpNumberNormalizer;

namespace Sprk.Bff.Api.Services.Rules.Connectors;

/// <summary>
/// spaarke-rules-engine-r1 task 502: the rights an office connector watches: the active, not-closed <c>sprk_ipright</c> rows of one office and
/// of the IP types asked for that hold a digits-only application number. Read as the application (a background job has no caller), in pages.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>IpRightNumberMatcher</c> finds the rights of ONE printed number;
/// <c>IpFactSource</c> reads one right's facts. (2) Extension: neither lists rights. (3) Cost of doing nothing: no connector knows what to ask
/// the office about.
/// <para><b>Every active right.</b> The USPTO pollers may ask about every active right. <see cref="ConnectorPollService"/>
/// is the one caller (<c>WatchedRightReaderCallerGuardTests</c>). An answer is written only when the row's Access Permission can be told
/// (<see cref="ConnectorPoller"/>). A consumer that needs ordinary rights only is to ask <see cref="OrdinaryRightCheck"/>.</para>
/// </remarks>
internal sealed class WatchedRightReader
{
    private const string RightTable = IpRightParents.RightTable;
    private const string IdColumn = "sprk_iprightid";
    private const string NumberColumn = "sprk_applicationnumbernorm";
    private const string FilingAlias = "filing";
    internal const int PageSize = 1000;
    private const int MaxPages = 500;

    private readonly IGenericEntityService _entities;

    public WatchedRightReader(IGenericEntityService entities) => _entities = entities ?? throw new ArgumentNullException(nameof(entities));

    /// <summary>The watched rights of <paramref name="officeSt3Code"/> whose IP type is a key of <paramref name="ipTypes"/> (option value to model type).</summary>
    internal async Task<IReadOnlyList<WatchedAsset>> ReadAsync(
        string officeSt3Code, IReadOnlyDictionary<int, ContentIpType> ipTypes, CancellationToken ct)
    {
        var query = BuildQuery(officeSt3Code, ipTypes.Keys);
        var rows = new List<(Guid Id, string Number, ContentIpType? IpType, string? FilingType)>();
        for (var page = 1; ; page++)
        {
            // Past the ceiling the run throws rather than silently watch only part of the portfolio.
            if (page > MaxPages)
                throw new InvalidOperationException($"More than {MaxPages * PageSize} watched rights.");

            var result = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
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
            }

            if (!result.MoreRecords)
                break;
            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = result.PagingCookie;
        }

        var shared = rows.GroupBy(r => r.Number, StringComparer.Ordinal)
            .Where(g => g.Select(r => r.Id).Distinct().Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.Ordinal);

        return [.. rows.DistinctBy(r => r.Id).Select(r => new WatchedAsset(r.Id, r.Number, r.IpType, r.FilingType, shared.Contains(r.Number)))];
    }

    private static QueryExpression BuildQuery(string officeSt3Code, IEnumerable<int> ipTypeValues)
    {
        var query = new QueryExpression(RightTable)
        {
            ColumnSet = new ColumnSet(NumberColumn, "sprk_iptype"),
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
