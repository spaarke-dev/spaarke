// =====================================================================================
//  Docketing perf harness. load-assets: loads synthetic sprk_ipfamily, sprk_ipright and sprk_event rows (Actions, closed Tasks, open Tasks,
//  optionally old-docket rows) with CreateMultiple and the Retry-After loop, from the volume-model profiles generated in process.
//  Task 017 (M4, M7) reuses this loader. Every row carries the run tag; see Plan.cs for the row-shape rules.
// =====================================================================================

using System.Globalization;
using Microsoft.Xrm.Sdk;

namespace Spaarke.Docketing.PerfHarness;

internal static class PlanArgs
{
    public static LoadPlan Parse(Args args, string run)
    {
        var groups = Groups.None;
        foreach (var g in args.GetList("groups", "default"))
            groups |= g.ToLowerInvariant() switch
            {
                "default" => Groups.Default,
                "all" => Groups.All,
                "rights" => Groups.Rights,
                "actions" => Groups.Actions,
                "closedtasks" => Groups.ClosedTasks,
                "opentasks" => Groups.OpenTasks,
                "olddocket" => Groups.OldDocket,
                _ => throw new ArgumentException($"Unknown group '{g}': default, all, rights, actions, closedtasks, opentasks, olddocket."),
            };
        var asOf = args.Get("asof") is { } s ? DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal) : DateTime.UtcNow.Date;
        return new LoadPlan(Tag.Validate(run), Profile.Get(args.Require("profile")), Scenario.Get(args.Get("scenario", "base")), args.GetIntOrNull("limit"), groups, asOf);
    }
}

internal static class ConfirmGate
{
    /// <summary>
    /// A write command refuses to start unless --confirm-rows equals the exact planned row count it printed. The count the owner or reviewer
    /// was told is therefore the count that is written.
    /// </summary>
    public static bool Check(Args args, long planned, string what, string verb = "write")
    {
        var confirmed = args.Get("confirm-rows");
        if (confirmed is not null && long.TryParse(confirmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n == planned) return true;
        Console.Error.WriteLine($"REFUSED: {what} would {verb} {planned:N0} rows. Run with --plan-only to see the plan, then pass --confirm-rows {planned} to {verb} exactly that many.");
        return false;
    }
}

internal static class LoadAssets
{
    private static readonly string[] CsvHeader =
    {
        "phase", "table", "path", "size", "dop", "profile", "scenario", "rows_planned", "rows_ok", "rows_failed", "requests", "wall_s", "rows_per_s",
        "p50_ms", "p95_ms", "throttles", "retry_after_total_s", "retry_after_max_s", "dop_hint_start", "dop_hint_end", "failure_summary",
    };

    public static async Task<int> RunAsync(Args args)
    {
        var envUrl = HarnessContext.RequireEnv(args);
        var run = Tag.Validate(args.Require("run"));
        if (args.Get("source") is { } source && !args.Has("synthetic"))
        {
            Console.Error.WriteLine($"--source '{source}': the task 015 generator CSV format is not wired in yet. Use --synthetic (the in-process generator with the volume-model counts).");
            return 2;
        }
        var plan = PlanArgs.Parse(args, run);
        Console.WriteLine($"env: {envUrl}");
        plan.Print(Console.Out);
        if (args.Has("plan-only")) return 0;
        if (!ConfirmGate.Check(args, plan.TotalRows, "load-assets")) return 2;

        using var ctx = HarnessContext.Connect(args);
        await ctx.LoadFactsAsync();
        var size = args.GetInt("size", 500);
        var dop = args.GetInt("dop", 8);
        var maxThrottles = args.GetInt("max-throttles", 50);
        var maxFailures = args.GetInt("max-failures", 3);
        Console.WriteLine($"Connected. org {ctx.OrgId} version {ctx.OrgVersion}; label '{ctx.EnvLabel}'; path createmultiple size {size} dop {dop}; sdk-recommended-dop {ctx.SdkHint}.");

        using var csv = new CsvOut(ctx, "load-assets", CsvHeader);
        var phases = new (string Name, string Table, int Count, Func<int, Entity> Build)[]
        {
            ("families", Names.Family, plan.FamilyCount, f => Rows.Family(plan, f)),
            ("rights", Names.Right, plan.RightCount, r => Rows.Right(plan, r)),
            ("actions", Names.Event, plan.ActionCount, i => Rows.Event(plan, 'A', i)),
            ("closedtasks", Names.Event, plan.ClosedTaskCount, i => Rows.Event(plan, 'C', i)),
            ("opentasks", Names.Event, plan.OpenTaskCount, i => Rows.Event(plan, 'T', i)),
            ("olddocket", Names.Event, plan.OldDocketCount, i => Rows.Event(plan, 'D', i)),
        };
        foreach (var (name, table, count, build) in phases)
        {
            if (count == 0) continue;
            Console.WriteLine($"phase {name}: {count:N0} rows into {table}");
            var spec = new WriteSpec($"{name}", table, WritePath.CreateMultiple, dop, maxThrottles, maxFailures);
            var result = await Writer.RunAsync(ctx, spec, Rows.Batches(count, size, build), (count + size - 1) / size);
            var s = result.Stats;
            csv.Row(name, table, "createmultiple", size, dop, plan.Profile.Name, plan.Scenario.Name, count, s.RowsOk, s.RowsFailed, s.Requests, result.WallS, result.RowsPerS,
                Stat.Percentile(s.Latencies, 50), Stat.Percentile(s.Latencies, 95), s.ThrottleTotal, s.RetryAfterTotalS, s.RetryAfterMaxS, result.DopHintStart, result.DopHintEnd, s.FailureSummary);
            Console.WriteLine($"  {name}: {s.RowsOk:N0}/{count:N0} rows in {result.WallS:0.0}s ({result.RowsPerS:0.0} rows/s), throttles={s.ThrottleTotal}, failed requests={s.FailedRequests}");
            if (result.ExitCode != 0) { Console.WriteLine($"Stopped in phase {name}. Wrote {csv.Path}. Run 'cleanup --run {run}' to remove what was written."); return result.ExitCode; }
            if (s.RowsOk != count) { Console.WriteLine($"Phase {name} wrote {s.RowsOk} of {count}: stopping."); return 2; }
        }
        Console.WriteLine($"Wrote {csv.Path}");
        return 0;
    }
}
