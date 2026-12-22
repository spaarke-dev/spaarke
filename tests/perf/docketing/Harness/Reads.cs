// =====================================================================================
//  Docketing perf harness. Read-side helpers: FetchXML builders, the paged chain reader (5,000-row pages, Retry-After waited),
//  row counting, and the tag filters that every delete goes through.
// =====================================================================================

using System.Diagnostics;
using System.Globalization;
using System.Security;
using System.Text;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace Spaarke.Docketing.PerfHarness;

internal static class Fx
{
    public static string Esc(string s) => SecurityElement.Escape(s) ?? "";

    /// <summary>One FetchXML page. The paging cookie is XML-escaped as an attribute value, as the platform requires.</summary>
    public static string Page(string table, int pageSize, int page, string? cookie, IEnumerable<string> attributes, string orderAttribute, string filterXml)
    {
        var sb = new StringBuilder();
        sb.Append("<fetch count=\"").Append(pageSize.ToString(CultureInfo.InvariantCulture)).Append("\" page=\"").Append(page.ToString(CultureInfo.InvariantCulture)).Append('"');
        if (!string.IsNullOrEmpty(cookie)) sb.Append(" paging-cookie=\"").Append(Esc(cookie)).Append('"');
        sb.Append("><entity name=\"").Append(Esc(table)).Append("\">");
        foreach (var a in attributes) sb.Append("<attribute name=\"").Append(Esc(a)).Append("\"/>");
        sb.Append("<order attribute=\"").Append(Esc(orderAttribute)).Append("\"/>");
        if (filterXml.Length > 0) sb.Append("<filter type=\"and\">").Append(filterXml).Append("</filter>");
        sb.Append("</entity></fetch>");
        return sb.ToString();
    }

    public static string Cond(string attribute, string op, string? value = null) =>
        value is null
            ? $"<condition attribute=\"{Esc(attribute)}\" operator=\"{op}\"/>"
            : $"<condition attribute=\"{Esc(attribute)}\" operator=\"{op}\" value=\"{Esc(value)}\"/>";
}

internal sealed record ChainStats(int Rows, int Pages, List<double> LatenciesMs, int Throttles, double RetryAfterTotalS, int ThrottleAborted);

internal static class PagedReader
{
    /// <summary>
    /// Reads one FetchXML chain to the end, a page at a time. A throttle is counted and its Retry-After waited; more than
    /// <paramref name="maxThrottles"/> throttles stops the chain (ThrottleAborted = 1).
    /// </summary>
    public static async Task<ChainStats> ReadChainAsync(HarnessContext ctx, Func<int, string?, string> pageXml, Action<EntityCollection>? onPage, int maxThrottles = 10, CancellationToken ct = default)
    {
        var rows = 0;
        var pages = 0;
        var throttles = 0;
        var retryTotal = 0.0;
        var lat = new List<double>();
        var page = 1;
        string? cookie = null;
        while (true)
        {
            EntityCollection? result = null;
            for (var attempt = 0; attempt <= 8 && result is null; attempt++)
            {
                var sw = Stopwatch.StartNew();
                try
                {
                    ctx.Audit.Read();
                    result = await ctx.Service.RetrieveMultipleAsync(new FetchExpression(pageXml(page, cookie)), ct);
                    lat.Add(sw.Elapsed.TotalMilliseconds);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    var o = SdkTransport.Classify(ex, sw.Elapsed.TotalMilliseconds);
                    if (o.Throttled is not { } t) throw new InvalidOperationException($"Read failed: {o.ErrorCode} {o.ErrorText}", ex);
                    throttles++;
                    if (!t.RetryAfterMissing) retryTotal += t.RetryAfter.TotalSeconds;
                    if (throttles >= maxThrottles) return new ChainStats(rows, pages, lat, throttles, retryTotal, 1);
                    await Task.Delay(Backoff.Wait(t, attempt), ct);
                }
            }
            if (result is null) throw new InvalidOperationException("Read still throttled after 8 attempts.");
            pages++;
            rows += result.Entities.Count;
            onPage?.Invoke(result);
            if (!result.MoreRecords) break;
            cookie = result.PagingCookie;
            page++;
        }
        return new ChainStats(rows, pages, lat, throttles, retryTotal, 0);
    }

    /// <summary>Counts the rows of a query by paging with no columns. Slow for millions of rows, but exact (aggregate queries stop at 50,000).</summary>
    public static async Task<int> CountAsync(HarnessContext ctx, QueryExpression query, CancellationToken ct = default)
    {
        var total = 0;
        query.ColumnSet = new ColumnSet(false);
        query.PageInfo = new PagingInfo { Count = 5000, PageNumber = 1 };
        while (true)
        {
            EntityCollection page;
            for (var attempt = 0; ; attempt++)
            {
                try { page = await ctx.Service.RetrieveMultipleAsync(query, ct); break; }
                catch (Exception ex) when (ex is not OperationCanceledException && attempt < 8 && SdkTransport.Classify(ex, 0).Throttled is { } t)
                {
                    await Task.Delay(Backoff.Wait(t, attempt), ct);
                }
            }
            total += page.Entities.Count;
            if (!page.MoreRecords) return total;
            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = page.PagingCookie;
        }
    }
}

/// <summary>
/// The only place a delete query is built. Every query it returns is filtered by the run tag, and <see cref="AssertTagged"/> refuses any
/// query that is not (cleanup calls it before every delete).
/// </summary>
internal static class TagFilter
{
    public static string NameColumn(string table) => table == Names.Event ? Names.EventName : Names.RightName;

    public static QueryExpression ForTable(string table, string run)
    {
        var prefix = Tag.Prefix(run);
        var q = new QueryExpression(table) { ColumnSet = new ColumnSet(false) };
        q.Criteria.AddCondition(NameColumn(table), ConditionOperator.Like, prefix + "%");
        if (table is Names.Right or Names.Family)
            q.Criteria.AddCondition(Names.SourceSystem, ConditionOperator.Equal, Tag.SourceSystem(run)); // stricter than the name alone
        AssertTagged(q, table, run);
        return q;
    }

    /// <summary>Throws unless the query's own criteria hold the tag condition (name like "PERF-DK-{run}-%"), and for rights and families the source system too.</summary>
    public static void AssertTagged(QueryExpression q, string table, string run)
    {
        var prefix = Tag.Prefix(run) + "%";
        var like = q.Criteria.Conditions.Any(c => c.AttributeName == NameColumn(table) && c.Operator == ConditionOperator.Like
                                                  && c.Values.Count == 1 && Equals(c.Values[0], prefix));
        var system = table is not (Names.Right or Names.Family)
                     || q.Criteria.Conditions.Any(c => c.AttributeName == Names.SourceSystem && c.Operator == ConditionOperator.Equal
                                                       && c.Values.Count == 1 && Equals(c.Values[0], Tag.SourceSystem(run)));
        if (q.EntityName != table || q.Criteria.FilterOperator != LogicalOperator.And || !like || !system)
            throw new InvalidOperationException($"Refusing to delete: the query on {q.EntityName} is not filtered by the run tag '{Tag.Prefix(run)}'.");
    }
}
