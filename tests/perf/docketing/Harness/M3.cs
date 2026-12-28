// =====================================================================================
//  Docketing perf harness. m3: write throughput into sprk_event over four paths (single create, ExecuteMultiple, CreateMultiple,
//  UpsertMultiple) x batch size x parallelism. Counts 429s and Retry-After per cell. Rows are Task-shaped, tagged by name, with no
//  lookup, no sprk_source and no engine stamp (see Plan.cs). Target (volume model section 7): >= 150 rows/s on the best path, floor 115.
// =====================================================================================

using System.Globalization;

namespace Spaarke.Docketing.PerfHarness;

internal static class M3
{
    private static readonly string[] CsvHeader =
    {
        "cell", "path", "size", "dop", "effective_dop", "rows_planned", "rows_ok", "rows_failed", "requests", "requests_failed", "wall_s", "rows_per_s", "p50_ms", "p95_ms", "p99_ms",
        "throttle_0x80072322_requests", "throttle_0x80072321_exec_time", "throttle_0x80072326_concurrency", "http429_total", "retry_after_count", "retry_after_total_s",
        "retry_after_max_s", "retry_after_header_missing", "wait_share_pct", "dop_hint_sdk_start", "dop_hint_sdk_end", "sdk_throttle_log_hits", "meets_150", "meets_floor_115", "failure_summary",
    };

    public static (List<M3Cell> Cells, List<string> Skipped) PlanFrom(Args args)
    {
        var paths = args.GetList("paths", "single,executemultiple,createmultiple");
        var cells = M3Plan.Build(paths, args.GetIntList("sizes", "100,500,1000"), args.GetIntList("dops", "1,2,4,8,16,32"),
            args.GetInt("rows-per-cell", 1000), args.GetInt("max-cell-rows", 4000), out var skipped);
        return (cells, skipped);
    }

    public static async Task<int> RunAsync(Args args)
    {
        var envUrl = HarnessContext.RequireEnv(args);
        var run = Tag.Validate(args.Require("run"));
        var (cells, skipped) = PlanFrom(args);
        var total = cells.Sum(c => c.Rows);
        Console.WriteLine($"env: {envUrl}");
        Console.WriteLine($"m3 plan: run={run} {cells.Count} cells, {total:N0} sprk_event rows in total (rows-per-cell {args.GetInt("rows-per-cell", 1000)}, max-cell-rows {args.GetInt("max-cell-rows", 4000)}); {skipped.Count} cells skipped as needing more than the cap");
        foreach (var g in cells.GroupBy(c => c.Path)) Console.WriteLine($"  {g.Key,-16} {g.Count(),3} cells {g.Sum(c => c.Rows),8:N0} rows");
        foreach (var s in skipped) Console.WriteLine($"  skipped: {s}");
        if (args.Has("plan-only"))
        {
            foreach (var c in cells) Console.WriteLine($"  cell {c.Id}: {c.Path} size {c.Size} dop {c.Dop}: {c.Rows} rows in {c.Batches} request(s)");
            return 0;
        }
        if (!ConfirmGate.Check(args, total, "m3")) return 2;

        using var ctx = HarnessContext.Connect(args);
        await ctx.LoadFactsAsync();
        var asOf = DateTime.UtcNow.Date;
        Console.WriteLine($"Connected. org {ctx.OrgId} version {ctx.OrgVersion}; label '{ctx.EnvLabel}'; sdk-recommended-dop {ctx.SdkHint}; web api x-ms-dop-hint {await ctx.WebApiHintAsync()}.");
        using var csv = new CsvOut(ctx, "m3", CsvHeader);
        var summary = new List<(M3Cell Cell, double RowsPerS)>();
        foreach (var cell in cells)
        {
            var spec = new WriteSpec(cell.Id, Names.Event, WritePaths.Parse(cell.Path), cell.Dop, args.GetInt("max-throttles", 10), args.GetInt("max-failures", 3));
            var result = await Writer.RunAsync(ctx, spec, Rows.Batches(cell.Rows, cell.Size, i => Rows.M3Task(run, cell.Id, i, asOf)), cell.Batches);
            var s = result.Stats;
            var rate = result.RowsPerS;
            csv.Row(cell.Id, cell.Path, cell.Size, cell.Dop, result.EffectiveDop, cell.Rows, s.RowsOk, s.RowsFailed, s.Requests, s.FailedRequests, result.WallS, rate,
                Stat.Percentile(s.Latencies, 50), Stat.Percentile(s.Latencies, 95), Stat.Percentile(s.Latencies, 99),
                s.ThrottleByCode.GetValueOrDefault(ThrottleCodes.Requests), s.ThrottleByCode.GetValueOrDefault(ThrottleCodes.ExecutionTime), s.ThrottleByCode.GetValueOrDefault(ThrottleCodes.Concurrency),
                s.ThrottleTotal, s.RetryAfterCount, s.RetryAfterTotalS, s.RetryAfterMaxS, s.RetryAfterMissing,
                result.WallS > 0 ? 100.0 * s.RetryAfterTotalS / (result.WallS * Math.Max(1, result.EffectiveDop)) : 0,
                result.DopHintStart, result.DopHintEnd, ctx.SdkLog.ThrottleLogHits, rate >= 150, rate >= 115, s.FailureSummary);
            Console.WriteLine($"[{cell.Id}] {cell.Path} size={cell.Size} dop={cell.Dop}: {s.RowsOk}/{cell.Rows} rows in {result.WallS:0.0}s ({rate:0.0} rows/s), p50={Stat.Percentile(s.Latencies, 50):0} ms, 429s={s.ThrottleTotal}, failed requests={s.FailedRequests}");
            summary.Add((cell, rate));
            if (result.ExitCode != 0) { Console.WriteLine($"Stopped at cell {cell.Id}. Wrote {csv.Path}. Run 'cleanup --run {run}' to remove the rows."); return result.ExitCode; }
        }
        foreach (var g in summary.GroupBy(x => x.Cell.Path))
        {
            var best = g.MaxBy(x => x.RowsPerS);
            Console.WriteLine($"best {g.Key}: {best.RowsPerS:0.0} rows/s at size {best.Cell.Size}, dop {best.Cell.Dop} (target >= 150, floor 115)");
        }
        Console.WriteLine($"Wrote {csv.Path}");
        return 0;
    }
}
