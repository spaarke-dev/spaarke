// =====================================================================================
//  Docketing perf harness, task 017. m7: a PROTOTYPE impact preview with NO WRITES to Dataverse. Prototype, DEV, provisional: the real
//  impact preview (task 414) does not exist yet; this measures the shape.
//
//  What it does: pages through the tagged Active and In-force rights, evaluates each under the OLD release (the real bundle) and under a NEW
//  release (the bundle with every US patent rule changed: --mode shift adds one day to every plus step and raises the rule version by one;
//  --mode disable drops the rules; --mode both, the default, runs both), and diffs the per-right plans in memory into created, changed and
//  closed counts by rule and version.
//
//  Zero writes, asserted: the context's WriteAudit is set to Forbid before the first request, so any write funnel of the harness (bulk Writer,
//  bulk delete, a non-GET Web API call) throws, and the command exits 2 if the write-request count is not 0 at the end. The harness has no
//  other write path; m7 does not reference any of them. Writing the partial results and the report goes to LOCAL files only.
//
//  The ADR-052 shape question: does producing ONE preview report need a fan-in of chunk results? Here: yes. Each chunk writes a partial result
//  file; one final merge step reads them all and adds them up. The merge is timed apart, so the owner can see what the fan-in costs.
//  The harness runs as an interactive operator account, not the BFF application user.
// =====================================================================================

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Spaarke.Docketing.PerfHarness;

internal sealed record DiffRow(string Rule, int OldVersion, int NewVersion, string Kind, int Count);

/// <summary>One chunk's diff against one NEW release: what ends up in a partial result file.</summary>
internal sealed class PartialDiff
{
    public string Mode { get; set; } = "";
    public int Chunk { get; set; }
    public int Rights { get; set; }
    public long TasksOld { get; set; }
    public long TasksNew { get; set; }
    public long Created { get; set; }
    public long Changed { get; set; }
    public long Closed { get; set; }
    public long Unchanged { get; set; }
    public int RightsAffected { get; set; }
    public List<DiffRow> Rows { get; set; } = new();

    public static string FileName(string mode, int chunk) => $"{mode}-chunk{chunk:D5}.json";
}

internal static class Differ
{
    /// <summary>
    /// Diffs one right's open Tasks under the OLD and NEW release. A Task is identified by (trigger, rule key, member key) plus its occurrence number among equal keys.
    /// Created: only NEW has it. Closed: only OLD has it. Changed: both, with another rule version, due date or Task type. Counts are added into <paramref name="acc"/> by (rule, old version, new version, kind).
    /// </summary>
    public static (int Created, int Changed, int Closed, int Unchanged) DiffRight(IReadOnlyList<TaskItem> old, IReadOnlyList<TaskItem> neu, Dictionary<(string Rule, int Old, int New, string Kind), int> acc)
    {
        var oldMap = Keyed(old);
        var newMap = Keyed(neu);
        int created = 0, changed = 0, closed = 0, same = 0;
        void Add(string rule, int o, int n, string kind) { var k = (rule, o, n, kind); acc[k] = acc.GetValueOrDefault(k) + 1; }
        foreach (var (key, o) in oldMap)
        {
            if (!newMap.TryGetValue(key, out var n)) { closed++; Add(o.RuleKey, o.RuleVersion, 0, "closed"); continue; }
            if (o.RuleVersion != n.RuleVersion || o.Due != n.Due || o.TypeCode != n.TypeCode) { changed++; Add(o.RuleKey, o.RuleVersion, n.RuleVersion, "changed"); }
            else same++;
        }
        foreach (var (key, n) in newMap)
            if (!oldMap.ContainsKey(key)) { created++; Add(n.RuleKey, 0, n.RuleVersion, "created"); }
        return (created, changed, closed, same);
    }

    private static Dictionary<string, TaskItem> Keyed(IReadOnlyList<TaskItem> tasks)
    {
        var map = new Dictionary<string, TaskItem>(StringComparer.Ordinal);
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var t in tasks)
        {
            var baseKey = $"{t.Trigger}|{t.RuleKey}|{t.MemberKey}";
            var n = seen.GetValueOrDefault(baseKey);
            seen[baseKey] = n + 1;
            map[baseKey + "#" + n.ToString(CultureInfo.InvariantCulture)] = t;
        }
        return map;
    }
}

/// <summary>The m7 work of one chunk, shared by the live command and dry-eval: evaluate OLD once, each NEW once, diff, return one partial per mode.</summary>
internal sealed class M7Engine
{
    public required DocketEvaluator Old { get; init; }
    public required Dictionary<ChangeMode, DocketEvaluator> New { get; init; }
    public required Dictionary<ChangeMode, EvalCounters> NewCounters { get; init; }
    public EvalCounters OldCounters { get; } = new();
    public long DiffTicks;
    public long EvaluateAndDiffTicks;

    public Dictionary<ChangeMode, PartialDiff> ProcessChunk(ChunkPlan chunk, IEnumerable<RightRow> rights)
    {
        var t0 = Stopwatch.GetTimestamp();
        var accs = New.Keys.ToDictionary(m => m, _ => new Dictionary<(string, int, int, string), int>());
        var partials = New.Keys.ToDictionary(m => m, m => new PartialDiff { Mode = m.ToString().ToLowerInvariant(), Chunk = chunk.Id });
        foreach (var r in rights.OrderBy(x => x.Index))
        {
            if (r.Index < chunk.Lo || r.Index >= chunk.Hi) continue;
            var old = Old.Evaluate(r, OldCounters);
            foreach (var (mode, ev) in New)
            {
                var neu = ev.Evaluate(r, NewCounters[mode]);
                var d0 = Stopwatch.GetTimestamp();
                var p = partials[mode];
                var (created, changed, closed, same) = Differ.DiffRight(old.Tasks, neu.Tasks, accs[mode]);
                p.Rights++;
                p.TasksOld += old.Tasks.Count;
                p.TasksNew += neu.Tasks.Count;
                p.Created += created; p.Changed += changed; p.Closed += closed; p.Unchanged += same;
                if (created + changed + closed > 0) p.RightsAffected++;
                Interlocked.Add(ref DiffTicks, Stopwatch.GetTimestamp() - d0);
            }
        }
        foreach (var (mode, acc) in accs)
            partials[mode].Rows = acc.Select(kv => new DiffRow(kv.Key.Item1, kv.Key.Item2, kv.Key.Item3, kv.Key.Item4, kv.Value))
                .OrderBy(x => x.Rule, StringComparer.Ordinal).ThenBy(x => x.Kind, StringComparer.Ordinal).ThenBy(x => x.OldVersion).ThenBy(x => x.NewVersion).ToList();
        Interlocked.Add(ref EvaluateAndDiffTicks, Stopwatch.GetTimestamp() - t0);
        return partials;
    }
}

/// <summary>The fan-in: partial result files in, one report out. Timed apart by the caller.</summary>
internal static class M7Merge
{
    public sealed record Merged(string Mode, int Partials, int Rights, long TasksOld, long TasksNew, long Created, long Changed, long Closed, long Unchanged, int RightsAffected, List<DiffRow> ByRuleVersion);

    /// <summary>The merge reads every partial in the folder, so one left by an earlier run would be counted again: only an empty folder is accepted.</summary>
    public static void PrepareDir(string dir)
    {
        if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any())
            throw new InvalidOperationException($"--partials-dir '{dir}' is not empty. Use a new or empty folder.");
        Directory.CreateDirectory(dir);
    }

    public static Merged Run(string dir, string mode)
    {
        var files = Directory.GetFiles(dir, mode + "-chunk*.json").Order(StringComparer.Ordinal).ToList();
        var rows = new Dictionary<(string, int, int, string), int>();
        int rights = 0, affected = 0;
        long oldT = 0, newT = 0, created = 0, changed = 0, closed = 0, same = 0;
        foreach (var file in files)
        {
            var p = JsonSerializer.Deserialize<PartialDiff>(File.ReadAllText(file)) ?? throw new InvalidOperationException($"Partial {file} is empty.");
            rights += p.Rights; oldT += p.TasksOld; newT += p.TasksNew; created += p.Created; changed += p.Changed; closed += p.Closed; same += p.Unchanged; affected += p.RightsAffected;
            foreach (var r in p.Rows) { var k = (r.Rule, r.OldVersion, r.NewVersion, r.Kind); rows[k] = rows.GetValueOrDefault(k) + r.Count; }
        }
        var by = rows.Select(kv => new DiffRow(kv.Key.Item1, kv.Key.Item2, kv.Key.Item3, kv.Key.Item4, kv.Value)).OrderByDescending(x => x.Count).ThenBy(x => x.Rule, StringComparer.Ordinal).ToList();
        return new Merged(mode, files.Count, rights, oldT, newT, created, changed, closed, same, affected, by);
    }
}

internal sealed record M7Timings(double ReadS, double EvalDiffS, double DiffS, double PartialWriteS, double MergeS, int Chunks, int Rights, double WallS);

internal static class M7Report
{
    public const int MidRights = 95_000;

    public static void Print(TextWriter w, string label, M7Timings t, IReadOnlyList<M7Merge.Merged> merged, IReadOnlyDictionary<string, string> changeNotes, int pages, int readRequests, int writeRequests, bool live)
    {
        w.WriteLine();
        w.WriteLine($"m7 result ({label}): {t.Rights:N0} Active and In-force rights in {t.Chunks:N0} chunk(s); wall {t.WallS:0.00}s");
        w.WriteLine($"  time split: read {t.ReadS:0.00}s ({pages:N0} pages, {readRequests:N0} read requests), evaluate+diff {t.EvalDiffS:0.00}s (of which diff {t.DiffS:0.00}s), partial-result write {t.PartialWriteS:0.00}s, final merge {t.MergeS:0.000}s");
        var ts = t.ReadS + t.EvalDiffS + t.PartialWriteS + t.MergeS;
        w.WriteLine($"  rights/s: {(t.WallS > 0 ? t.Rights / t.WallS : 0):0.0} overall; {(t.EvalDiffS > 0 ? t.Rights / t.EvalDiffS : 0):0.0} evaluate+diff only (all releases: OLD and every NEW per right); {(t.ReadS > 0 ? t.Rights / t.ReadS : 0):0.0} read only");
        w.WriteLine($"  Dataverse write requests sent: {writeRequests} (asserted 0; harness write funnels forbidden for this command); read requests: {readRequests:N0}");
        foreach (var m in merged)
        {
            w.WriteLine($"  --- change '{m.Mode}': {changeNotes.GetValueOrDefault(m.Mode, "")}");
            w.WriteLine($"      open Tasks old {m.TasksOld:N0} new {m.TasksNew:N0}: created {m.Created:N0}, changed {m.Changed:N0}, closed {m.Closed:N0}, unchanged {m.Unchanged:N0}; rights affected {m.RightsAffected:N0} of {m.Rights:N0} ({(m.Rights > 0 ? 100.0 * m.RightsAffected / m.Rights : 0):0.0}%)");
            var ruleVersions = m.ByRuleVersion.Select(r => (r.Rule, r.OldVersion, r.NewVersion)).Distinct().Count();
            w.WriteLine($"      by rule and version: {m.ByRuleVersion.Count:N0} (rule, old version, new version, kind) rows over {m.ByRuleVersion.Select(r => r.Rule).Distinct().Count():N0} rules ({ruleVersions:N0} distinct version transitions); top 5:");
            foreach (var r in m.ByRuleVersion.Take(5)) w.WriteLine($"        {r.Kind,-8} {r.Rule} v{r.OldVersion}->v{r.NewVersion}: {r.Count:N0}");
        }
        if (t.Rights <= 0) return;
        double Mid(double seconds) => seconds * MidRights / t.Rights;
        var chunksMid = Math.Ceiling((double)MidRights / (t.Rights / Math.Max(1, t.Chunks)));
        w.WriteLine($"  extrapolation to Mid ({MidRights:N0} Active and In-force rights), linear in rights: t_mid = t_measured x {MidRights:N0} / {t.Rights:N0} = t_measured x {(double)MidRights / t.Rights:0.000}");
        w.WriteLine($"      read {Mid(t.ReadS):0.0}s + evaluate+diff {Mid(t.EvalDiffS):0.0}s + partial write {Mid(t.PartialWriteS):0.0}s + merge {t.MergeS * chunksMid / Math.Max(1, t.Chunks):0.000}s (merge scales with partial count: x {chunksMid / Math.Max(1, t.Chunks):0.00}) = {Mid(t.ReadS + t.EvalDiffS + t.PartialWriteS) + t.MergeS * chunksMid / Math.Max(1, t.Chunks):0.0}s ({(Mid(ts) / 60):0.0} min) against the Mid target of 15 min (NFR-03; volume-model M7)");
        if (!live) w.WriteLine("      (dry-eval: the read time is 0 here because the rights come from memory; the extrapolation covers compute only and is illustrative.)");
        w.WriteLine($"  ADR-052 shape: producing ONE preview report here REQUIRES a fan-in: {t.Chunks:N0} per-chunk partial result file(s) are merged by a final step ({t.MergeS:0.000}s for {merged.FirstOrDefault()?.Partials ?? 0} files per change). A BFF chunked-job design qualifies under ADR-052 only if that merge is not an orchestrator step (for example the report is an aggregate read over persisted partial rows); otherwise this is the fan-in that points to candidate (b). The ruling is the owner's.");
    }
}

internal static class M7
{
    private static readonly string[] CsvHeader = { "row_type", "mode", "chunk", "rights", "tasks_old", "tasks_new", "created", "changed", "closed", "unchanged", "rights_affected", "read_s", "evaluate_diff_s", "partial_write_s", "merge_s", "note" };

    public static string ChangeNote(ChangeMode m, int rules, int steps) => m == ChangeMode.Shift
        ? $"every US patent rule changed: {rules} rule versions shifted +1 day on {steps} plus steps and given version+1"
        : $"every US patent rule disabled: {rules} rule versions dropped from the bundle";

    public static async Task<int> RunAsync(Args args)
    {
        var envUrl = HarnessContext.RequireEnv(args);
        var run = Tag.Validate(args.Require("run"));
        if (args.Require("change") != "us-patent-rules") throw new ArgumentException("--change must be 'us-patent-rules' (the only change defined).");
        var load = PlanArgs.Parse(args, run);
        var plan = DocketPlan.Create(load, args.GetInt("chunk-size", 5000), null);
        var (oldEv, oldRelease, root) = DocketArgs.Build(args, plan.AsOf);
        var modes = args.Get("mode", "both") switch
        {
            "both" => new[] { ChangeMode.Shift, ChangeMode.Disable },
            "shift" => new[] { ChangeMode.Shift },
            "disable" => new[] { ChangeMode.Disable },
            _ => throw new ArgumentException("--mode is shift, disable or both."),
        };

        var bytes = File.ReadAllBytes(args.Get("bundle") ?? DocketContent.BundlePath(root));
        var newEvs = new Dictionary<ChangeMode, DocketEvaluator>();
        var notes = new Dictionary<string, string>();
        foreach (var m in modes)
        {
            var (changed, rules, steps) = BundleChange.Apply(bytes, m);
            var release = ReleaseSet.Load(DocketContent.ReleaseFolder + "+" + m, changed);
            newEvs[m] = new DocketEvaluator { Release = release, TriggerSource = oldRelease, Mapper = oldEv.Mapper, AsOf = oldEv.AsOf, EvalPath = oldEv.EvalPath, OutstandingActive = oldEv.OutstandingActive, OutstandingInForce = oldEv.OutstandingInForce };
            notes[m.ToString().ToLowerInvariant()] = ChangeNote(m, rules, steps);
        }

        Console.WriteLine($"m7 plan ({M4.Label}): env {envUrl}; run {run}; NO WRITES; change us-patent-rules, mode {string.Join('+', modes.Select(m => m.ToString().ToLowerInvariant()))}");
        foreach (var (mode, note) in notes) Console.WriteLine($"  {mode}: {note}");
        Console.WriteLine($"  rights read: {plan.EligibleCount:N0} Active and In-force (Active {plan.EligibleCount - plan.InForceCount:N0}, In-force {plan.InForceCount:N0}) in {plan.Chunks.Count:N0} chunk(s) of up to {plan.ChunkSize:N0}; US share {oldEv.Mapper.UsSharePercent}%; as-of {DocketArgs.AsOfText(load)}");
        Console.WriteLine("  per right: evaluate under OLD (the real bundle) and under each NEW release; diff in memory; partial result per chunk and mode to local files; final merge");
        Console.WriteLine("  Dataverse requests: reads only (paged FetchXML of sprk_ipright); 0 create, update or delete requests (asserted)");
        if (args.Has("plan-only")) { Console.WriteLine("  plan-only: no environment contact."); return 0; }

        var resultsDir = DocketContent.ResultsDir(args);
        var stamp = DateTime.UtcNow.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture);
        var partialsDir = args.Get("partials-dir") ?? Path.Combine(resultsDir, $"m7-partials-{run}-{stamp}");
        M7Merge.PrepareDir(partialsDir);

        using var ctx = HarnessContext.Connect(args);
        ctx.Audit.Forbid = true; // from here on any write funnel of the harness throws
        await ctx.LoadFactsAsync();
        Console.WriteLine($"Connected. org {ctx.OrgId} version {ctx.OrgVersion}; label '{ctx.EnvLabel}'; {M4.Label}; harness identity = an interactive operator account, not the BFF application user.");

        var engine = new M7Engine { Old = oldEv, New = newEvs, NewCounters = modes.ToDictionary(m => m, _ => new EvalCounters()) };
        double readS = 0, partialS = 0;
        int pages = 0, rightsDone = 0;
        var wall = Stopwatch.StartNew();
        var chunkDop = args.GetInt("chunk-dop", 1);
        var gate = new object();
        using var csv = new CsvOut(ctx, "m7", CsvHeader);
        await Parallel.ForEachAsync(plan.Chunks, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, chunkDop) }, async (chunk, ct) =>
        {
            var sw = Stopwatch.StartNew();
            var filter = plan.RightFilter(chunk);
            var rights = new List<RightRow>(chunk.Rights);
            var chain = await PagedReader.ReadChainAsync(ctx, (page, cookie) => Fx.Page(Names.Right, 5000, page, cookie, RightRow.Columns, Names.RightId, filter),
                page => rights.AddRange(page.Entities.Select(RightRow.From)), 10, ct);
            if (chain.ThrottleAborted != 0) throw new InvalidOperationException($"Reading chunk {chunk.Id} stopped on sustained throttling.");
            var read = sw.Elapsed.TotalSeconds;
            if (rights.Count != chunk.Rights) throw new InvalidOperationException($"chunk {chunk.Id}: read {rights.Count:N0} tagged Active/In-force rights, expected {chunk.Rights:N0}. The rights are not loaded as this plan assumes (same --profile, --scenario, --limit and --asof as load-assets).");
            sw.Restart();
            var partials = engine.ProcessChunk(chunk, rights);
            var evalDiff = sw.Elapsed.TotalSeconds;
            sw.Restart();
            foreach (var (mode, p) in partials) File.WriteAllText(Path.Combine(partialsDir, PartialDiff.FileName(mode.ToString().ToLowerInvariant(), chunk.Id)), JsonSerializer.Serialize(p));
            var pw = sw.Elapsed.TotalSeconds;
            lock (gate) { readS += read; partialS += pw; pages += chain.Pages; rightsDone += rights.Count; }
            foreach (var (mode, p) in partials)
                csv.Row("chunk", mode.ToString().ToLowerInvariant(), chunk.Id, p.Rights, p.TasksOld, p.TasksNew, p.Created, p.Changed, p.Closed, p.Unchanged, p.RightsAffected, read, evalDiff, pw, null, "");
        });
        var computeWall = wall.Elapsed.TotalSeconds;

        var mw = Stopwatch.StartNew();
        var merged = modes.Select(m => M7Merge.Run(partialsDir, m.ToString().ToLowerInvariant())).ToList();
        var mergeS = mw.Elapsed.TotalSeconds;
        wall.Stop();

        var timings = new M7Timings(readS, (double)engine.EvaluateAndDiffTicks / Stopwatch.Frequency, (double)engine.DiffTicks / Stopwatch.Frequency, partialS, mergeS, plan.Chunks.Count, rightsDone, wall.Elapsed.TotalSeconds);
        M7Report.Print(Console.Out, M4.Label, timings, merged, notes, pages, ctx.Audit.ReadRequests, ctx.Audit.WriteRequests, live: true);
        foreach (var m in merged)
            csv.Row("summary", m.Mode, null, m.Rights, m.TasksOld, m.TasksNew, m.Created, m.Changed, m.Closed, m.Unchanged, m.RightsAffected, timings.ReadS, timings.EvalDiffS, timings.PartialWriteS, timings.MergeS,
                $"wall_s={timings.WallS:0.###}; partials={m.Partials}; compute_wall_s={computeWall:0.###}; {M4.Label}");
        Console.WriteLine($"  evaluate OLD: {engine.OldCounters.Evaluations:N0} calls, {engine.OldCounters.EvaluateSeconds:0.00}s Evaluator.Evaluate, map {engine.OldCounters.MapSeconds:0.00}s, errors {engine.OldCounters.Errors:N0}");
        Console.WriteLine($"Wrote {csv.Path}; partial results in {partialsDir}");
        if (ctx.Audit.WriteRequests != 0)
        {
            Console.WriteLine($"ASSERTION FAILED: m7 sent {ctx.Audit.WriteRequests} write request(s). It must send 0.");
            return 2;
        }
        return 0;
    }
}
