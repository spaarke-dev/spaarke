// =====================================================================================
//  Docketing perf harness. m2: fact-read throughput (assets and Actions, paged FetchXML, 5,000-row pages) per degree of parallelism.
//  m6: the miss-sweep and reminder-horizon queries (status + due date, paged) over the loaded event set, with linear extrapolation columns.
//  Both are read-only. They need the same --profile/--scenario/--limit as the load, because the read ranges and the expected row
//  counts come from the plan (a range is an index range of the tagged names).
// =====================================================================================

using System.Diagnostics;
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace Spaarke.Docketing.PerfHarness;

internal static class M2
{
    private static readonly string[] CsvHeader =
    {
        "set", "dop", "repeat", "partitions", "rows_expected", "rows_read", "rows_match", "pages", "page_size", "rows_per_request", "wall_s", "rows_per_s",
        "p50_ms", "p95_ms", "p99_ms", "throttles", "retry_after_total_s", "meets_3000", "meets_6000_stretch",
    };

    private static readonly string[] RightColumns = { "sprk_name", "sprk_iptype", "sprk_familyid", "sprk_filingdate", "sprk_expirydate", "sprk_nextrenewaldate", "sprk_officestatuscode", Names.SourceId };
    private static readonly string[] ActionColumns = { Names.EventName, "sprk_eventtypecode", "sprk_basedate", "sprk_eventstatus", "sprk_duedate" };

    /// <summary>Index ranges [lo, hi) that split n rows into <paramref name="parts"/> near-equal partitions, with no gap and no overlap.</summary>
    public static List<(int Lo, int Hi)> Partitions(int n, int parts)
    {
        parts = Math.Max(1, Math.Min(parts, Math.Max(1, n)));
        var list = new List<(int, int)>();
        for (var p = 0; p < parts; p++) list.Add(((int)((long)n * p / parts), (int)((long)n * (p + 1) / parts)));
        return list;
    }

    public static string RangeFilter(LoadPlan plan, string set, int lo, int hi) => set == "rights"
        ? Fx.Cond(Names.SourceSystem, "eq", Tag.SourceSystem(plan.Run)) + Fx.Cond(Names.SourceId, "ge", plan.RightRangeBound(lo)) + Fx.Cond(Names.SourceId, "lt", plan.RightRangeBound(hi))
        : Fx.Cond(Names.EventName, "ge", plan.EventRangeBound('A', lo)) + Fx.Cond(Names.EventName, "lt", plan.EventRangeBound('A', hi));

    public static async Task<int> RunAsync(Args args)
    {
        using var ctx = HarnessContext.Connect(args);
        await ctx.LoadFactsAsync();
        var plan = PlanArgs.Parse(args, ctx.Run);
        var sets = args.GetList("sets", "rights,actions");
        var dops = args.GetIntList("dops", "1,2,4,8,16");
        var pageSize = args.GetInt("page", 5000);
        var repeats = args.GetInt("repeat", 1);
        Console.WriteLine($"m2: env {ctx.EnvUrl} ({ctx.EnvLabel}) org {ctx.OrgId} version {ctx.OrgVersion}; sets {string.Join(',', sets)}; dops {string.Join(',', dops)}; page {pageSize}");
        using var csv = new CsvOut(ctx, "m2", CsvHeader);
        int aborted = 0, mismatches = 0;
        foreach (var set in sets)
        {
            // Expected counts come from the plan with every group switched on for the read: the read set is what was loaded under the same arguments.
            var n = set == "rights" ? Math.Min(plan.Profile.Assets, plan.Limit ?? int.MaxValue) : Math.Min(plan.Profile.Assets * plan.Scenario.ActionsPerAsset, plan.Limit ?? int.MaxValue);
            if (set is not ("rights" or "actions")) throw new ArgumentException($"Unknown set '{set}': rights, actions.");
            var table = set == "rights" ? Names.Right : Names.Event;
            var columns = set == "rights" ? RightColumns : ActionColumns;
            var pk = set == "rights" ? Names.RightId : Names.EventId;
            foreach (var dop in dops)
                for (var rep = 1; rep <= repeats; rep++)
                {
                    var parts = Partitions(n, dop);
                    var chains = new List<ChainStats>();
                    var wall = Stopwatch.StartNew();
                    await Parallel.ForEachAsync(parts, new ParallelOptions { MaxDegreeOfParallelism = dop }, async (range, ct) =>
                    {
                        var filter = RangeFilter(plan, set, range.Lo, range.Hi);
                        var chain = await PagedReader.ReadChainAsync(ctx, (page, cookie) => Fx.Page(table, pageSize, page, cookie, columns, pk, filter), null, 10, ct);
                        lock (chains) chains.Add(chain);
                    });
                    wall.Stop();
                    var rows = chains.Sum(c => c.Rows);
                    aborted += chains.Sum(c => c.ThrottleAborted);
                    if (rows != n) mismatches++;
                    var pages = chains.Sum(c => c.Pages);
                    var lat = chains.SelectMany(c => c.LatenciesMs).ToList();
                    var rate = rows / wall.Elapsed.TotalSeconds;
                    csv.Row(set, dop, rep, parts.Count, n, rows, rows == n, pages, pageSize, pages > 0 ? (double)rows / pages : 0, wall.Elapsed.TotalSeconds, rate,
                        Stat.Percentile(lat, 50), Stat.Percentile(lat, 95), Stat.Percentile(lat, 99), chains.Sum(c => c.Throttles), chains.Sum(c => c.RetryAfterTotalS), rate >= 3000, rate >= 6000);
                    Console.WriteLine($"  {set} dop={dop} rep={rep}: {rows:N0}/{n:N0} rows in {wall.Elapsed.TotalSeconds:0.0}s ({rate:0} rows/s), {pages} pages ({(pages > 0 ? (double)rows / pages : 0):0} rows/request), p50={Stat.Percentile(lat, 50):0} ms{(rows == n ? "" : "  ROW COUNT MISMATCH")}");
                }
        }
        Console.WriteLine($"Wrote {csv.Path}");
        return ReadOutcome.ExitCode(aborted, mismatches);
    }
}

/// <summary>What a read command may claim: a chain cut short by throttling is a failure, never a fast result.</summary>
internal static class ReadOutcome
{
    public static bool InBudget(double seconds, int throttleAborted) => throttleAborted == 0 && seconds <= 300;
    public static int ExitCode(int throttleAborted, int mismatches) => throttleAborted > 0 ? 3 : mismatches > 0 ? 2 : 0;
}

internal static class M6
{
    public sealed record Sweep(string Name, string Filter);

    /// <summary>The sweeps: all open Tasks (what the sweeps scan), the miss sweep (open and past due) and the reminder horizons (open and due within 30 or 90 days).</summary>
    public static List<Sweep> Sweeps(DateTime asOf)
    {
        string D(int days) => asOf.Date.AddDays(days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var open = Fx.Cond("sprk_eventstatus", "eq", Rows.StatusOpen.ToString(CultureInfo.InvariantCulture));
        return new List<Sweep>
        {
            new("open-all", open),
            new("miss-sweep", open + Fx.Cond("sprk_duedate", "lt", D(0))),
            new("reminder-horizon-30d", open + Fx.Cond("sprk_duedate", "ge", D(0)) + Fx.Cond("sprk_duedate", "le", D(30))),
            new("reminder-horizon-90d", open + Fx.Cond("sprk_duedate", "ge", D(0)) + Fx.Cond("sprk_duedate", "le", D(90))),
        };
    }

    public static async Task<int> RunAsync(Args args)
    {
        using var ctx = HarnessContext.Connect(args);
        await ctx.LoadFactsAsync();
        var asOf = args.Get("asof") is { } s ? DateTime.Parse(s, CultureInfo.InvariantCulture) : DateTime.UtcNow.Date;
        var extrapolate = args.GetIntList("extrapolate", "100000,221250,442500,500000,961957");
        var repeats = args.GetInt("repeat", 2);
        var pageSize = args.GetInt("page", 5000);
        var header = new List<string> { "query", "asof", "repeat", "rows_returned", "rows_tagged", "pages", "page_size", "wall_s", "rows_per_s", "throttles", "table_event_rows", "within_5_min" };
        header.AddRange(extrapolate.Select(e => $"extrapolated_s_at_{e}_rows"));
        using var csv = new CsvOut(ctx, "m6", header.ToArray());

        int? tableRows = null;
        if (!args.Has("no-count-table"))
        {
            var sw = Stopwatch.StartNew();
            tableRows = await PagedReader.CountAsync(ctx, new QueryExpression(Names.Event));
            Console.WriteLine($"m6: sprk_event holds {tableRows:N0} rows in total ({sw.Elapsed.TotalSeconds:0.0}s to count); tagged and untagged rows are both swept, as production would sweep them.");
        }
        var prefix = Tag.Prefix(ctx.Run);
        var aborted = 0;
        foreach (var sweep in Sweeps(asOf))
            for (var rep = 1; rep <= repeats; rep++)
            {
                var tagged = 0;
                var wall = Stopwatch.StartNew();
                var chain = await PagedReader.ReadChainAsync(ctx,
                    (page, cookie) => Fx.Page(Names.Event, pageSize, page, cookie, new[] { Names.EventName, "sprk_duedate", "sprk_eventstatus" }, Names.EventId, sweep.Filter),
                    pageResult => tagged += pageResult.Entities.Count(e => e.GetAttributeValue<string>(Names.EventName)?.StartsWith(prefix, StringComparison.Ordinal) == true));
                wall.Stop();
                var w = wall.Elapsed.TotalSeconds;
                aborted += chain.ThrottleAborted;
                var inBudget = ReadOutcome.InBudget(w, chain.ThrottleAborted);
                var values = new List<object?> { sweep.Name, asOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), rep, chain.Rows, tagged, chain.Pages, pageSize, w, chain.Rows / w, chain.Throttles, tableRows, inBudget };
                // Linear in rows returned: a rough planning figure, not a measurement at that size.
                values.AddRange(extrapolate.Select(e => chain.Rows > 0 ? (object?)(w * e / chain.Rows) : null));
                csv.Row(values.ToArray());
                Console.WriteLine($"  {sweep.Name} rep={rep}: {chain.Rows:N0} rows ({tagged:N0} tagged) in {w:0.0}s, {chain.Pages} pages, 5-min budget {(inBudget ? "met" : chain.ThrottleAborted > 0 ? "NOT MEASURED (stopped by throttling)" : "MISSED")}");
            }
        Console.WriteLine($"Wrote {csv.Path}");
        return ReadOutcome.ExitCode(aborted, 0);
    }
}
