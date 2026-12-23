// =====================================================================================
//  Docketing perf harness, task 017. dry-eval: runs the m4 and m7 evaluate paths OFFLINE over synthetic rights built in memory (the rows load-assets
//  would write; no environment, no login, no Dataverse request of any kind). It proves the fact mapping works, times the compute, and shows what the
//  evaluator yields from the synthetic rights. Prototype, provisional: compute only, on this machine, not DEV.
//
//    dry-eval [--profile small|mid] [--scenario base|stress] [--count 1000] [--chunk-size 250] [--us-share 100] [--asof yyyy-MM-dd]
//             [--tasks-per-right base|stress] [--all-path-sample 100] [--mode shift|disable|both]
//  The sample is spread evenly over the Active and In-force rights of the profile (trademarks, patents and designs, Active and In-force).
// =====================================================================================

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using NodaTime;
using Spaarke.Rules.Bundles;

namespace Spaarke.Docketing.PerfHarness;

internal static class DryEval
{
    public static int Run(Args args)
    {
        var run = Tag.Validate(args.Get("run", "dry"));
        var asOfDate = args.Get("asof") is { } s ? DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal) : DateTime.UtcNow.Date;
        var load = new LoadPlan(run, Profile.Get(args.Get("profile", "small")), Scenario.Get(args.Get("scenario", "base")), null, Groups.Rights, asOfDate);
        var count = args.GetInt("count", 1000);
        var chunkSize = args.GetInt("chunk-size", 250);
        var tprName = args.Get("tasks-per-right");
        var (evaluator, release, root) = DocketArgs.Build(args, new LocalDate(asOfDate.Year, asOfDate.Month, asOfDate.Day));
        var plan = DocketPlan.Create(load, chunkSize, tprName ?? "base");
        Console.WriteLine($"dry-eval (OFFLINE, no Dataverse; {M4.Label}): release {DocketContent.ReleaseFolder} ({release.Content.Rules.Count:N0} rule versions), profile {load.Profile.Name}, as-of {asOfDate:yyyy-MM-dd}, US share {evaluator.Mapper.UsSharePercent}%, sample {count:N0} of {plan.EligibleCount:N0} Active and In-force rights");

        var sample = Enumerable.Range(0, Math.Min(count, plan.EligibleCount)).Select(k => plan.Eligible[(int)((long)k * plan.EligibleCount / Math.Min(count, plan.EligibleCount))]).ToArray();
        var rights = sample.Select(r => RightRow.From(Rows.Right(load, r))).ToArray();
        var chunks = new List<ChunkPlan>();
        for (var i = 0; i < sample.Length; i += chunkSize)
        {
            var last = Math.Min(i + chunkSize, sample.Length) - 1;
            chunks.Add(new ChunkPlan(chunks.Count, sample[i], sample[last] + 1, last - i + 1));
        }
        IEnumerable<RightRow> InChunk(ChunkPlan c) => rights.Where(r => r.Index >= c.Lo && r.Index < c.Hi);

        // ---- fact mapping proof ----
        var mapper = evaluator.Mapper;
        var shape = new List<string>();
        foreach (var r in new[] { rights.First(x => x.IpTypeCode == 659490000 && !x.InForce), rights.First(x => x.IpTypeCode == 659490000 && x.InForce), rights.First(x => x.IpTypeCode == 659490003 && x.InForce), rights.First(x => x.IpTypeCode == 659490002) })
        {
            var m = mapper.Map(r, evaluator.AsOf);
            m.Facts.TryGet("asset.filingType.code", out var ft);
            m.Facts.TryGet("asset.office.st3Code", out var office);
            m.Facts.TryGet("asset.status.lifecycle", out var life);
            m.Facts.TryGet("asset.dates.grant", out var grant);
            shape.Add($"{r.IpTypeName}/{r.State}: {ft.Text}, office {office.Text}, {life.Text}, grant {grant.ToTraceText() ?? "null"}, {m.Facts.Names.Count()} facts");
        }
        Console.WriteLine("  fact mapping (sprk_ipright row -> IP fact contract 1.3.0 document -> IpFactDocument.Read): " + string.Join(" | ", shape));

        // ---- m4 path, index ----
        var counters = new EvalCounters();
        var sw = Stopwatch.StartNew();
        var built = chunks.Select(c => plan.BuildRows(c, InChunk(c), evaluator, counters)).ToList();
        var m4S = sw.Elapsed.TotalSeconds;
        var evaluatedTasks = built.Sum(b => (long)b.Evaluated);
        var names1 = built.SelectMany(b => b.Tasks).Select(t => DocketRows.NameOf(run, "dry", t)).ToList();
        var counters2 = new EvalCounters();
        var names2 = chunks.Select(c => plan.BuildRows(c, InChunk(c), evaluator, counters2)).SelectMany(b => b.Tasks).Select(t => DocketRows.NameOf(run, "dry", t)).ToList();
        Console.WriteLine();
        Console.WriteLine($"m4 evaluate path, INDEX (CompiledRuleIndex.RulesForAction), {rights.Length:N0} rights, {chunks.Count} chunk(s):");
        Console.WriteLine($"  wall {m4S:0.000}s = {m4S / rights.Length * 1e6:0.0} us per right (map + evaluate, single thread, includes JIT warm-up); Evaluator.Evaluate {counters.EvaluateSeconds:0.000}s over {counters.Evaluations:N0} calls ({counters.EvaluateSeconds / Math.Max(1, counters.Evaluations) * 1e6:0.0} us per call); fact mapping {counters.MapSeconds:0.000}s ({counters.MapSeconds / rights.Length * 1e6:0.0} us per right)");
        Console.WriteLine($"  evaluate calls per right {(double)counters.Evaluations / rights.Length:0.00}; rules passed to Evaluate {counters.RulesPassed:N0} (mean {(double)counters.RulesPassed / Math.Max(1, counters.Evaluations):0.0} per call); calls with no rules for the trigger {counters.EmptyRuleSets:N0}; errors {counters.Errors:N0}");
        Console.WriteLine($"  intents {counters.Intents:N0}; open Tasks (CreateTask, Task, with due date) {evaluatedTasks:N0} = {(double)evaluatedTasks / rights.Length:0.000} per right; plans with diagnostics {counters.PlansWithDiagnostics:N0} ({string.Join(", ", counters.DiagnosticKinds.OrderByDescending(k => k.Value).Select(k => $"{k.Key} {k.Value:N0}"))})");
        Console.WriteLine($"  open Tasks by class: {string.Join("; ", counters.TasksByClass.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{k.Key} {k.Value:N0}"))}");
        Console.WriteLine($"  rows written under --tasks-per-right {plan.TasksPerRight!.Name}: {built.Sum(b => (long)b.Tasks.Count):N0} ({built.Sum(b => (long)b.Padded):N0} padded to the model, {built.Sum(b => (long)b.Truncated):N0} evaluated Tasks beyond the model count dropped); evaluated-only mode would write {evaluatedTasks:N0}");
        Console.WriteLine($"  deterministic names: {(names1.SequenceEqual(names2) ? "identical on a second build" : "DIFFER")}; {names1.Distinct(StringComparer.Ordinal).Count():N0} distinct of {names1.Count:N0}; first {names1.FirstOrDefault()}");
        if (counters.Errors > 0) Console.WriteLine("  error samples: " + string.Join(" | ", counters.ErrorSamples));
        if (rights.Length > 0)
        {
            var perSecond = rights.Length / Math.Max(1e-9, m4S);
            Console.WriteLine($"  single-core compute rate {perSecond:0} rights/s; Mid (95,000 rights) = {95000 / perSecond:0.0}s on one core (formula 95,000 / rights per s; compute only)");
        }

        // ---- all-rules path, for contrast (what the BFF did before issue #4435 was fixed) ----
        var allN = Math.Min(args.GetInt("all-path-sample", 100), rights.Length);
        if (allN > 0)
        {
            var step = Math.Max(1, rights.Length / allN);
            var subset = Enumerable.Range(0, allN).Select(i => rights[i * step]).ToArray();
            var allEv = new DocketEvaluator { Release = evaluator.Release, Mapper = evaluator.Mapper, AsOf = evaluator.AsOf, EvalPath = DocketContent.EvalPathAll, OutstandingActive = evaluator.OutstandingActive, OutstandingInForce = evaluator.OutstandingInForce };
            var idxEv = new DocketEvaluator { Release = evaluator.Release, Mapper = evaluator.Mapper, AsOf = evaluator.AsOf, EvalPath = DocketContent.EvalPathIndex, OutstandingActive = evaluator.OutstandingActive, OutstandingInForce = evaluator.OutstandingInForce };
            var ca = new EvalCounters(); var ci = new EvalCounters();
            foreach (var r in subset) idxEv.Evaluate(r, ci); // warm both paths
            ci = new EvalCounters();
            foreach (var r in subset) idxEv.Evaluate(r, ci);
            foreach (var r in subset) allEv.Evaluate(r, ca);
            Console.WriteLine($"  path contrast on {allN} rights (warm): INDEX {ci.EvaluateSeconds / Math.Max(1, ci.Evaluations) * 1e6:0.0} us per Evaluate call, {ci.TaskIntents:N0} open Tasks; ALL-RULES {ca.EvaluateSeconds / Math.Max(1, ca.Evaluations) * 1e6:0.0} us per call, {ca.TaskIntents:N0} open Tasks ({(ci.EvaluateSeconds > 0 ? ca.EvaluateSeconds / ci.EvaluateSeconds : 0):0.0}x slower)");
        }

        // ---- m7 path ----
        var bytes = File.ReadAllBytes(args.Get("bundle") ?? DocketContent.BundlePath(root));
        var modes = args.Get("mode", "both") switch { "shift" => new[] { ChangeMode.Shift }, "disable" => new[] { ChangeMode.Disable }, _ => new[] { ChangeMode.Shift, ChangeMode.Disable } };
        var newEvs = new Dictionary<ChangeMode, DocketEvaluator>();
        var notes = new Dictionary<string, string>();
        foreach (var m in modes)
        {
            var (changed, nRules, nSteps) = BundleChange.Apply(bytes, m);
            newEvs[m] = new DocketEvaluator { Release = ReleaseSet.Load(DocketContent.ReleaseFolder + "+" + m, changed), TriggerSource = evaluator.Release, Mapper = evaluator.Mapper, AsOf = evaluator.AsOf, OutstandingActive = evaluator.OutstandingActive, OutstandingInForce = evaluator.OutstandingInForce };
            notes[m.ToString().ToLowerInvariant()] = M7.ChangeNote(m, nRules, nSteps);
        }
        var engine = new M7Engine { Old = evaluator, New = newEvs, NewCounters = modes.ToDictionary(m => m, _ => new EvalCounters()) };
        var dir = Path.Combine(Path.GetTempPath(), "dry-eval-m7-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var wall = Stopwatch.StartNew();
            double partialS = 0;
            foreach (var c in chunks)
            {
                var partials = engine.ProcessChunk(c, InChunk(c));
                var pw = Stopwatch.StartNew();
                foreach (var (mode, p) in partials) File.WriteAllText(Path.Combine(dir, PartialDiff.FileName(mode.ToString().ToLowerInvariant(), c.Id)), JsonSerializer.Serialize(p));
                partialS += pw.Elapsed.TotalSeconds;
            }
            var mw = Stopwatch.StartNew();
            var merged = modes.Select(m => M7Merge.Run(dir, m.ToString().ToLowerInvariant())).ToList();
            var mergeS = mw.Elapsed.TotalSeconds;
            wall.Stop();
            var t = new M7Timings(0, (double)engine.EvaluateAndDiffTicks / Stopwatch.Frequency, (double)engine.DiffTicks / Stopwatch.Frequency, partialS, mergeS, chunks.Count, rights.Length, wall.Elapsed.TotalSeconds);
            Console.WriteLine();
            Console.WriteLine("m7 path (OLD bundle vs NEW bundles with every US patent rule changed), in memory, partial files in a temp folder:");
            M7Report.Print(Console.Out, M4.Label, t, merged, notes, 0, 0, 0, live: false);
            foreach (var m in modes) Console.WriteLine($"  NEW '{m.ToString().ToLowerInvariant()}' evaluate: {engine.NewCounters[m].Evaluations:N0} calls, errors {engine.NewCounters[m].Errors:N0}, open Tasks {engine.NewCounters[m].TaskIntents:N0}");
        }
        finally { Directory.Delete(dir, true); }
        return counters.Errors == 0 ? 0 : 2;
    }
}
