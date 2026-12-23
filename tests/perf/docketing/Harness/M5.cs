// =====================================================================================
//  Docketing perf harness, task 017. m5: an interference probe (prototype, DEV, provisional). Loops a representative interactive-style call at a fixed
//  rate (open loop: a call is started on schedule whether or not the previous one finished) and records p50, p95, p99 and the 429s. Run it once alone
//  (--label baseline) and once while m4 runs in another process (--label with-m4); each run writes its own CSV with a timestamp per call. Pass the
//  baseline CSV to the second run with --baseline-csv <file> to print the p95 change against the baseline (the task's +10 percent escalation line).
//
//  The call is the stand-in for the EventDueAssigneeWrite path (Api/Events/EventDueAssigneeWrite.cs, the interactive reschedule write; task 408 is not
//  built): a single-row UPDATE of sprk_duedate and sprk_rescheduleddate on ONE tagged synthetic event, then a single-row RETRIEVE of it. The assignee
//  columns are not written (they are a lookup to a real contact, which the synthetic rows must not reference). The event is created on the first run
//  (name PERF-DK-{run}-M5-PROBE, name-based id, the Task shape of the other synthetic rows) and cleanup removes it with the tag.
//
//  Identity: the harness runs as an interactive operator account through the Dataverse SDK, NOT as the BFF application user. So this measures interference on the
//  same Dataverse organization and the same user's service-protection budget as m4, not on the BFF's own identity. A 429 here is a 429 for that account
//  user; the BFF identity's budget is separate and is not exercised.
// =====================================================================================

using System.Diagnostics;
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace Spaarke.Docketing.PerfHarness;

internal static class M5
{
    private static readonly string[] CsvHeader =
    {
        "row_type", "label", "op", "seq", "t_s", "latency_ms", "ok", "http429", "retry_after_s", "error", "n", "n_ok", "p50_ms", "p95_ms", "p99_ms", "max_ms", "n429", "n_error", "n_skipped", "rate_per_s", "duration_s", "note",
    };

    public static int Iterations(int duration, double rate) => (int)Math.Ceiling(duration * rate);

    /// <summary>The p95 change of this run against a baseline summary row, in percent. Null when either is missing.</summary>
    public static double? P95ChangePercent(double? baselineP95, double? p95) =>
        baselineP95 is { } b && b > 0 && p95 is { } p ? 100.0 * (p - b) / b : null;

    public static async Task<int> RunAsync(Args args)
    {
        var envUrl = HarnessContext.RequireEnv(args);
        var run = Tag.Validate(args.Require("run"));
        var duration = args.GetInt("duration", 0);
        var rate = double.Parse(args.Require("rate"), CultureInfo.InvariantCulture);
        if (duration < 1 || rate <= 0) throw new ArgumentException("--duration (seconds, at least 1) and --rate (iterations per second, above 0) are required.");
        var label = args.Get("label", "run");
        var total = Iterations(duration, rate);
        var maxInflight = args.GetInt("max-inflight", 64);
        var plannedWrites = 1 + total;
        Console.WriteLine($"m5 plan ({M4.Label}): env {envUrl}; run {run}; label '{label}'; {duration}s at {rate.ToString("0.##", CultureInfo.InvariantCulture)} iterations/s = {total:N0} iterations, each one UPDATE (sprk_duedate, sprk_rescheduleddate) and one RETRIEVE of the one probe event PERF-DK-{run}-M5-PROBE");
        Console.WriteLine($"  writes: up to {plannedWrites:N0} requests (1 create of the probe if it does not exist yet, {total:N0} updates); reads: {total:N0} retrieves (+ 1 existence check); at most {maxInflight} calls in flight");
        Console.WriteLine("  identity: an interactive operator account, not the BFF application user (interference on the same org and user, not on the BFF's identity)");
        if (args.Has("plan-only")) { Console.WriteLine("  plan-only: no environment contact."); return 0; }
        if (!ConfirmGate.Check(args, plannedWrites, "m5")) return 2;

        using var ctx = HarnessContext.Connect(args);
        await ctx.LoadFactsAsync();
        Console.WriteLine($"Connected. org {ctx.OrgId} version {ctx.OrgVersion}; label '{ctx.EnvLabel}'; sdk-recommended-dop {ctx.SdkHint}.");

        var id = GuidV5.For(run, "M5:probe");
        await EnsureProbeAsync(ctx, run, id);

        var asOf = DateTime.UtcNow.Date;
        var interval = TimeSpan.FromSeconds(1.0 / rate);
        using var csv = new CsvOut(ctx, $"m5-{label}", CsvHeader);
        var calls = new List<Call>(total * 2);
        var gate = new object();
        var skipped = 0;
        var inflight = new SemaphoreSlim(maxInflight, maxInflight);
        var tasks = new List<Task>(total);
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < total; i++)
        {
            var delay = interval * i - clock.Elapsed;
            if (delay > TimeSpan.Zero) await Task.Delay(delay);
            if (!inflight.Wait(0))
            {
                lock (gate) skipped++;
                csv.Row("call", label, "skipped", i, clock.Elapsed.TotalSeconds, null, false, false, null, "max in flight reached", null, null, null, null, null, null, null, null, null, null, null, "");
                continue;
            }
            var seq = i;
            tasks.Add(Task.Run(async () =>
            {
                try
                {
                    var update = await TimedAsync("update", seq, clock, () => ctx.UpdateProbeAsync(id, asOf.AddDays(seq % 700), DateTime.UtcNow));
                    var read = await TimedAsync("retrieve", seq, clock, () => ctx.RetrieveProbeAsync(id));
                    lock (gate) { calls.Add(update); calls.Add(read); }
                    csv.Row("call", label, update.Op, seq, update.StartS, update.LatencyMs, update.Ok, update.Throttled, update.RetryAfterS, update.Error, null, null, null, null, null, null, null, null, null, null, null, "");
                    csv.Row("call", label, read.Op, seq, read.StartS, read.LatencyMs, read.Ok, read.Throttled, read.RetryAfterS, read.Error, null, null, null, null, null, null, null, null, null, null, null, "");
                }
                finally { inflight.Release(); }
            }));
        }
        await Task.WhenAll(tasks);
        var wall = clock.Elapsed.TotalSeconds;

        var baseline = args.Get("baseline-csv") is { } bp ? ReadBaseline(bp) : new Dictionary<string, double>();
        Console.WriteLine();
        Console.WriteLine($"m5 result ({M4.Label}), label '{label}': {total:N0} iterations scheduled in {wall:0.0}s, {skipped:N0} skipped (in-flight cap)");
        foreach (var op in new[] { "update", "retrieve" })
        {
            var mine = calls.Where(c => c.Op == op).ToList();
            var ok = mine.Where(c => c.Ok).Select(c => c.LatencyMs).ToList();
            var p95 = Stat.Percentile(ok, 95);
            var n429 = mine.Count(c => c.Throttled);
            var errs = mine.Count(c => !c.Ok && !c.Throttled);
            var change = P95ChangePercent(baseline.TryGetValue(op + ":p95", out var b) ? b : (double?)null, double.IsNaN(p95) ? null : p95);
            Console.WriteLine($"  {op,-8}: n={mine.Count:N0} ok={ok.Count:N0} p50={Stat.Percentile(ok, 50):0.0} ms p95={p95:0.0} ms p99={Stat.Percentile(ok, 99):0.0} ms max={(ok.Count > 0 ? ok.Max() : double.NaN):0.0} ms; 429s={n429:N0}; other errors={errs:N0}"
                              + (change is { } c ? $"; p95 vs baseline {c:+0.0;-0.0}%{(c > 10 ? "  ** ABOVE the +10% line: stop and escalate (task 017) **" : "")}" : ""));
            csv.Row("summary", label, op, null, null, null, null, null, null, null, mine.Count, ok.Count, Stat.Percentile(ok, 50), p95, Stat.Percentile(ok, 99), ok.Count > 0 ? ok.Max() : null, n429, errs, skipped, rate, wall,
                $"{M4.Label}; identity=interactive operator account");
        }
        Console.WriteLine($"Wrote {csv.Path}");
        return 0;
    }

    private sealed record Call(string Op, int Seq, double StartS, double LatencyMs, bool Ok, bool Throttled, double RetryAfterS, string Error);

    private static async Task<Call> TimedAsync(string op, int seq, Stopwatch clock, Func<Task> action)
    {
        var start = clock.Elapsed.TotalSeconds;
        var sw = Stopwatch.StartNew();
        try
        {
            await action();
            return new Call(op, seq, start, sw.Elapsed.TotalMilliseconds, true, false, 0, "");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // An interactive call that is throttled is a user-facing 429: counted, never retried here (NFR-04: no 429 may reach a user-facing call).
            var o = SdkTransport.Classify(ex, sw.Elapsed.TotalMilliseconds);
            return new Call(op, seq, start, sw.Elapsed.TotalMilliseconds, false, o.Throttled is not null, o.Throttled is { RetryAfterMissing: false } t ? t.RetryAfter.TotalSeconds : 0, o.ErrorText ?? o.ErrorCode ?? "");
        }
    }

    private static async Task EnsureProbeAsync(HarnessContext ctx, string run, Guid id)
    {
        try
        {
            await ctx.Service.RetrieveAsync(Names.Event, id, new ColumnSet(Names.EventName));
            Console.WriteLine($"  probe event exists ({id}).");
            return;
        }
        catch (Exception ex) when (ex.Message.Contains("does not exist", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("Not Found", StringComparison.OrdinalIgnoreCase) || ex.InnerException?.Message.Contains("does not exist", StringComparison.OrdinalIgnoreCase) == true)
        {
        }
        var e = Rows.M3Task(run, "m5", 0, DateTime.UtcNow.Date);
        e.Id = id;
        e[Names.EventName] = $"{Tag.Prefix(run)}M5-PROBE";
        ctx.Audit.Write("m5 create probe event");
        await ctx.Service.CreateAsync(e);
        Console.WriteLine($"  created the tagged probe event ({id}).");
    }

    internal static Dictionary<string, double> ReadBaseline(string path)
    {
        var result = new Dictionary<string, double>();
        var lines = File.ReadAllLines(path);
        if (lines.Length < 2) return result;
        var header = CsvLine.Parse(lines[0]);
        int Idx(string n) => header.IndexOf(n);
        int iType = Idx("row_type"), iOp = Idx("op"), iP95 = Idx("p95_ms");
        if (iType < 0 || iOp < 0 || iP95 < 0) return result;
        foreach (var line in lines.Skip(1))
        {
            var cells = CsvLine.Parse(line);
            if (cells.Count <= iP95 || cells[iType] != "summary") continue;
            if (double.TryParse(cells[iP95], NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) result[cells[iOp] + ":p95"] = v;
        }
        return result;
    }
}

internal static class ProbeCalls
{
    /// <summary>The interactive reschedule stand-in: one row, the due date and the rescheduled date, nothing else.</summary>
    public static Task UpdateProbeAsync(this HarnessContext ctx, Guid id, DateTime due, DateTime rescheduledOn)
    {
        ctx.Audit.Write("m5 update probe event");
        var e = new Entity(Names.Event, id);
        e["sprk_duedate"] = DateTime.SpecifyKind(due.Date, DateTimeKind.Utc);
        e["sprk_rescheduleddate"] = DateTime.SpecifyKind(rescheduledOn, DateTimeKind.Utc);
        return ctx.Service.UpdateAsync(e);
    }

    public static Task RetrieveProbeAsync(this HarnessContext ctx, Guid id) =>
        ctx.Service.RetrieveAsync(Names.Event, id, new ColumnSet(Names.EventName, "sprk_duedate", "sprk_eventstatus", "statuscode", "sprk_rescheduleddate"));
}
