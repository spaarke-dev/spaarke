using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Model;

namespace Docketing.Benchmarks;

/// <summary>The measurements BenchmarkDotNet does not give: the data profile, retained size, per-call latency percentiles and multi-core scaling. Each writes a markdown and prints it.</summary>
internal static class Modes
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    internal static string Machine()
    {
        var cpu = "unknown";
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
                cpu = key?.GetValue("ProcessorNameString") as string ?? cpu;
            }
        }
        catch (Exception)
        {
        }

        var ramGb = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1024.0 / 1024 / 1024;
        return $"CPU {cpu.Trim()}; logical processors {Environment.ProcessorCount}; RAM {ramGb:F1} GB available to the process; {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture}); {RuntimeInformation.FrameworkDescription}; "
            + $"GC {(GCSettings.IsServerGC ? "server" : "workstation")}, concurrent off; latency mode {GCSettings.LatencyMode}; build {(IsOptimized() ? "Release" : "DEBUG")}";
    }

    private static bool IsOptimized() => !typeof(Modes).Assembly.GetCustomAttributes(typeof(DebuggableAttribute), false).OfType<DebuggableAttribute>().Any(d => d.IsJITOptimizerDisabled);

    private static void Save(string name, StringBuilder text)
    {
        Directory.CreateDirectory(RepoContent.ResultsFolder);
        File.WriteAllText(Path.Combine(RepoContent.ResultsFolder, name), text.ToString());
        Console.WriteLine(text.ToString());
    }

    // ── profile ──────────────────────────────────────────────────────────────────────────────────────────────────────
    internal static void Profile()
    {
        var real = PerfData.Real;
        var rules = real.Content.Rules;
        var sb = new StringBuilder();
        sb.AppendLine("# M1 data profile (real release " + RepoContent.ReleaseFolder + ")");
        sb.AppendLine();
        sb.AppendLine("Machine: " + Machine());
        sb.AppendLine();
        sb.AppendLine("## Rule set (content/docketing/releases/" + RepoContent.ReleaseFolder + "/bundle.json, read with the BFF's ReleaseBundleReader)");
        sb.AppendLine();
        sb.AppendLine("| Item | Count |");
        sb.AppendLine("|---|---|");
        sb.AppendLine("| Rule versions in the bundle | " + rules.Count.ToString("N0", Inv) + " |");
        foreach (var g in rules.GroupBy(r => r.Document.RuleType).OrderByDescending(g => g.Count()))
        {
            sb.AppendLine("| ... " + g.Key + " | " + g.Count().ToString("N0", Inv) + " |");
        }

        var entries = rules.Where(r => r.Document.Match.Trigger is ActionTypeTrigger).Sum(r => (long)r.Document.Scope.Offices.Count * r.Document.Scope.IpTypes.Count);
        sb.AppendLine("| Index entries = sum over action-triggered rules of offices x IP types (the 'expanded instances' of this content) | " + entries.ToString("N0", Inv) + " |");
        sb.AppendLine("| Rules the index does not cover (trigger is not an Action type code) | " + real.Content.Rules.Count(r => r.Document.Match.Trigger is not ActionTypeTrigger) + " |");
        sb.AppendLine("| Distinct trigger codes | " + rules.Select(r => r.Document.Match.Trigger).OfType<ActionTypeTrigger>().SelectMany(t => t.Codes).Distinct().Count() + " |");
        sb.AppendLine("| Rules scoped to office ANY | " + rules.Count(r => r.Document.Scope.Offices.Contains("ANY")) + " |");
        sb.AppendLine("| Bundle size (bytes) | " + PerfData.Bytes.Length.ToString("N0", Inv) + " |");
        sb.AppendLine();

        var s = PerfData.CandidateStats;
        sb.AppendLine("## Candidate sets (rules whose scope covers an (office, IP type) key; ANY rules counted under every office)");
        sb.AppendLine();
        sb.AppendLine("| Measure | Value |");
        sb.AppendLine("|---|---|");
        sb.AppendLine("| Keys with at least one rule | " + s.KeysWithRules + " |");
        sb.AppendLine("| Max candidates (busiest key: " + PerfData.Busiest.Office + " " + PerfData.Busiest.IpTypeName + ") | " + s.MaxCandidates + " |");
        sb.AppendLine("| Mean candidates over keys | " + s.MeanCandidates.ToString("F1", Inv) + " |");
        sb.AppendLine("| Median / p95 candidates over keys | " + s.MedianCandidates + " / " + s.P95Candidates + " |");
        sb.AppendLine("| Mean-size key used (" + PerfData.MeanKey.Office + " " + PerfData.MeanKey.IpTypeName + ") | " + PerfData.MeanKey.Candidates.Count + " |");
        sb.AppendLine("| Busiest key: distinct trigger codes | " + PerfData.Busiest.Triggers.Count + " (largest trigger has " + PerfData.Busiest.Triggers[0].Rules + " rules) |");
        sb.AppendLine("| Volume-model targets | max " + PerfData.TargetMaxCandidates + ", mean " + PerfData.TargetMeanCandidates + " |");
        var fixture = PerfData.ScaledMaxKey;
        sb.AppendLine("| Scaled 573 dataset: candidates of the busiest key / total rules | " + fixture.Key.Candidates.Count + " / " + fixture.Fixture.Content.Rules.Count + " |");
        sb.AppendLine();

        var perTrigger = new List<int>();
        foreach (var key in real.CandidatesByKey().Keys)
        {
            foreach (var group in real.CandidatesByKey()[key].SelectMany(r => ((ActionTypeTrigger)r.Document.Match.Trigger).Codes).GroupBy(code => code))
            {
                perTrigger.Add(group.Count());
            }
        }

        perTrigger.Sort();
        sb.AppendLine("Index keys (trigger, office, IP type): " + perTrigger.Count.ToString("N0", Inv) + "; candidates per index key: max " + perTrigger[^1] + ", mean " + perTrigger.Average().ToString("F2", Inv) + ", p95 " + perTrigger[(int)Math.Ceiling(perTrigger.Count * 0.95) - 1] + ".");
        sb.AppendLine();

        sb.AppendLine("## What one evaluation does on these inputs (88 variants: 11 golden fact fixtures x 8 base dates; fixture re-keyed to the key's office and IP type)");
        sb.AppendLine();
        sb.AppendLine("| Scenario | Evaluate calls | Mean intents / call | Mean diagnostics / call | Calls with intents | Calls with diagnostics |");
        sb.AppendLine("|---|---|---|---|---|---|");
        void Row(string name, OpCatalog op, bool all)
        {
            var o = op.Outcome(all);
            sb.AppendLine($"| {name} | {o.Evaluations} | {o.MeanIntents.ToString("F2", Inv)} | {o.MeanDiagnostics.ToString("F2", Inv)} | {o.WithIntents} | {o.WithDiagnostics} |");
        }

        Row("Busiest key, one Action vs candidate set", new OpCatalog(real, PerfData.Busiest), false);
        Row("Busiest key, every trigger once", new OpCatalog(real, PerfData.Busiest), true);
        Row("Mean key, one Action vs candidate set", new OpCatalog(real, PerfData.MeanKey), false);
        Row("Mean key, every trigger once", new OpCatalog(real, PerfData.MeanKey), true);
        Row("573-candidate key (scaled), one Action", new OpCatalog(fixture.Fixture, fixture.Key), false);
        Row("573-candidate key (scaled), every trigger once", new OpCatalog(fixture.Fixture, fixture.Key), true);
        Save("data-profile.md", sb);
    }

    // ── retained size ────────────────────────────────────────────────────────────────────────────────────────────────
    internal static void Retained()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# M1 retained size of the compiled index");
        sb.AppendLine();
        sb.AppendLine("Machine: " + Machine());
        sb.AppendLine();
        sb.AppendLine("Method: bundle bytes are loaded first and kept; the baseline is GC.GetTotalMemory(forceFullCollection) with the bytes live. Content = ReleaseBundleReader.Read result (every compiled rule, calendars, catalog, parameters, signal maps) kept alive; Index = CompiledRuleIndex.Build on top, kept alive. Reported figure is the heap growth after a forced full collection. 'Scaled' datasets clone real rules under new keys.");
        sb.AppendLine();
        sb.AppendLine("| Dataset | Rules | Index entries | Bundle bytes | Content heap (MB) | Index heap on top of content (MB) | Content + index (MB) | Per rule (KB) | vs 200 MB ceiling |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|---|");
        foreach (var dataset in PerfData.Datasets)
        {
            var bytes = PerfData.DatasetBytes(dataset);
            Collect();
            var baseline = GC.GetTotalMemory(true);
            var load = ReleaseBundleReader.Read(bytes);
            var content = load.Content ?? throw new InvalidOperationException("Did not load: " + string.Join("; ", load.Problems));
            Collect();
            var afterContent = GC.GetTotalMemory(true);
            var index = CompiledRuleIndex.Build(Fixture.IndexKey, content);
            Collect();
            var afterIndex = GC.GetTotalMemory(true);
            var contentMb = (afterContent - baseline) / 1048576.0;
            var indexMb = (afterIndex - afterContent) / 1048576.0;
            var entries = content.Rules.Where(r => r.Document.Match.Trigger is ActionTypeTrigger).Sum(r => (long)r.Document.Scope.Offices.Count * r.Document.Scope.IpTypes.Count);
            var total = contentMb + indexMb;
            sb.AppendLine($"| {dataset}{(dataset == "Real" ? "" : " (scaled)")} | {content.Rules.Count.ToString("N0", Inv)} | {entries.ToString("N0", Inv)} | {bytes.Length.ToString("N0", Inv)} | {contentMb.ToString("F1", Inv)} | {indexMb.ToString("F2", Inv)} | {total.ToString("F1", Inv)} | {(total * 1024 / content.Rules.Count).ToString("F1", Inv)} | {(total <= 200 ? "within" : "OVER")} |");
            GC.KeepAlive(index);
            GC.KeepAlive(content);
        }

        Save("retained-size.md", sb);
    }

    private static void Collect()
    {
        for (var i = 0; i < 3; i++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
            GC.WaitForPendingFinalizers();
        }
    }

    // ── latency ──────────────────────────────────────────────────────────────────────────────────────────────────────
    private static List<(string Name, Func<int, int> Run)> Operations()
    {
        var real = PerfData.Real;
        var busiest = new OpCatalog(real, PerfData.Busiest);
        var mean = new OpCatalog(real, PerfData.MeanKey);
        var scaled = PerfData.ScaledMaxKey;
        var max573 = new OpCatalog(scaled.Fixture, scaled.Key);
        var s5000 = Fixture.Load("Rules5000", PerfData.DatasetBytes("Rules5000"));
        var prod5000 = new OpCatalog(s5000, s5000.Scenario(PerfData.Busiest.Office, PerfData.Busiest.IpType));
        var s71720 = Fixture.Load("Entries71720", PerfData.DatasetBytes("Entries71720"));
        var prod71720 = new OpCatalog(s71720, s71720.Scenario(PerfData.Busiest.Office, PerfData.Busiest.IpType));
        return
        [
            ("All release rules, one Action (busiest key)", busiest.ProductionAllRules),
            ($"All release rules, one Action, scaled release of {s5000.Content.Rules.Count:N0} rules", prod5000.ProductionAllRules),
            ($"All release rules, one Action, scaled release of {s71720.Content.Rules.Count:N0} rules (71,720 index entries)", prod71720.ProductionAllRules),
            ("Index path, one Action (busiest key)", busiest.IndexOneAction),
            ($"Index path, one Action, scaled release of {s5000.Content.Rules.Count:N0} rules", prod5000.IndexOneAction),
            ($"Index path, one Action, scaled release of {s71720.Content.Rules.Count:N0} rules", prod71720.IndexOneAction),
            ("Busiest key (real max), one Action vs candidate set", busiest.CandidatesOneAction),
            ("Mean-size key (real), one Action vs candidate set", mean.CandidatesOneAction),
            ("573-candidate key (scaled), one Action vs candidate set", max573.CandidatesOneAction),
            ("Busiest key (real max), asset = every trigger once", busiest.AssetAllTriggers),
            ("Mean-size key (real), asset = every trigger once", mean.AssetAllTriggers),
            ("573-candidate key (scaled), asset = every trigger once", max573.AssetAllTriggers),
            ($"Index path, asset = every trigger once, scaled release of {s71720.Content.Rules.Count:N0} rules (busiest key)", prod71720.AssetAllTriggers),
        ];
    }

    internal static void Latency(double warmSeconds = 3, double measureSeconds = 8)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# M1 per-call latency, one thread");
        sb.AppendLine();
        sb.AppendLine("Machine: " + Machine());
        sb.AppendLine();
        sb.AppendLine($"Method: each call is timed with Stopwatch.GetTimestamp. {warmSeconds}s warm-up (tiered JIT settles), then {measureSeconds}s of timed calls (at most 2,000,000) cycling through 88 input variants; GC pauses are included. Percentiles are over individual calls. 'Asset' rows are one asset evaluation, so their ops/s is assets per second per core.");
        sb.AppendLine();
        sb.AppendLine("| Operation | Calls | Ops/s | p50 | p95 | p99 | p99.9 | max |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var (name, run) in Operations())
        {
            var sink = 0;
            var i = 0;
            var warmEnd = Stopwatch.GetTimestamp() + (long)(warmSeconds * Stopwatch.Frequency);
            while (Stopwatch.GetTimestamp() < warmEnd)
            {
                sink += run(i++);
            }

            Collect();
            var samples = new long[2_000_000];
            var n = 0;
            var start = Stopwatch.GetTimestamp();
            var end = start + (long)(measureSeconds * Stopwatch.Frequency);
            long t0;
            long t1 = start;
            while (n < samples.Length && t1 < end)
            {
                t0 = Stopwatch.GetTimestamp();
                sink += run(i++);
                t1 = Stopwatch.GetTimestamp();
                samples[n++] = t1 - t0;
            }

            var elapsed = (t1 - start) / (double)Stopwatch.Frequency;
            Array.Sort(samples, 0, n);
            double Us(double q) => samples[Math.Min(n - 1, (int)Math.Ceiling(q * n) - 1)] * 1e6 / Stopwatch.Frequency;
            string Fmt(double us) => us >= 1000 ? (us / 1000).ToString("F2", Inv) + " ms" : us.ToString("F1", Inv) + " us";
            sb.AppendLine($"| {name} | {n.ToString("N0", Inv)} | {(n / elapsed).ToString("N0", Inv)} | {Fmt(Us(0.5))} | {Fmt(Us(0.95))} | {Fmt(Us(0.99))} | {Fmt(Us(0.999))} | {Fmt(samples[n - 1] * 1e6 / Stopwatch.Frequency)} |");
            GC.KeepAlive(sink.ToString(Inv));
        }

        Save("latency-" + (GCSettings.IsServerGC ? "servergc" : "workstationgc") + ".md", sb);
    }

    // ── parallel ─────────────────────────────────────────────────────────────────────────────────────────────────────
    internal static void Parallel(double seconds = 4)
    {
        var real = PerfData.Real;
        var busiest = new OpCatalog(real, PerfData.Busiest);
        var scaled = PerfData.ScaledMaxKey;
        var max573 = new OpCatalog(scaled.Fixture, scaled.Key);
        var cores = Environment.ProcessorCount;
        var threadCounts = new SortedSet<int> { 1, 2, 4, 8, cores / 2, cores }.Where(t => t >= 1 && t <= cores).ToList();
        var ops = new List<(string, Func<int, int>)>
        {
            ("Busiest key (real max), one Action vs candidate set", busiest.CandidatesOneAction),
            ("Busiest key (real max), asset = every trigger once", busiest.AssetAllTriggers),
            ("573-candidate key (scaled), one Action vs candidate set", max573.CandidatesOneAction),
            ("573-candidate key (scaled), asset = every trigger once", max573.AssetAllTriggers),
        };

        var sb = new StringBuilder();
        sb.AppendLine("# M1 multi-core throughput (" + (GCSettings.IsServerGC ? "server GC" : "workstation GC") + ")");
        sb.AppendLine();
        sb.AppendLine("Machine: " + Machine());
        sb.AppendLine();
        sb.AppendLine($"Method: N dedicated threads, each looping the operation over the 88 variants (own counter, shared immutable release and index) for {seconds}s after a 1.5s warm-up; ops/s is total calls / wall time. 'Scaling' is total ops/s over the 1-thread figure; 'Efficiency' is scaling / threads. Logical processors include hyper-threads.");
        sb.AppendLine();
        sb.AppendLine("| Operation | Threads | Total ops/s | Ops/s per thread | Scaling vs 1 thread | Efficiency |");
        sb.AppendLine("|---|---|---|---|---|---|");
        foreach (var (name, run) in ops)
        {
            double one = 0;
            foreach (var threads in threadCounts)
            {
                var total = RunThreads(run, threads, seconds);
                if (threads == 1)
                {
                    one = total;
                }

                sb.AppendLine($"| {name} | {threads} | {total.ToString("N0", Inv)} | {(total / threads).ToString("N0", Inv)} | {(total / one).ToString("F2", Inv)}x | {(total / one / threads * 100).ToString("F0", Inv)}% |");
            }
        }

        Save("parallel-" + (GCSettings.IsServerGC ? "servergc" : "workstationgc") + ".md", sb);
    }

    private static double RunThreads(Func<int, int> run, int threads, double seconds)
    {
        var counts = new long[threads * 16];
        var go = new ManualResetEventSlim(false);
        var stop = false;
        var counting = false;
        var workers = Enumerable.Range(0, threads).Select(t => new Thread(() =>
        {
            var i = t * 7;
            var sink = 0;
            long n = 0;
            go.Wait();
            while (!Volatile.Read(ref stop))
            {
                sink += run(i++);
                if (Volatile.Read(ref counting))
                {
                    n++;
                }
            }

            counts[t * 16] = n;
            GC.KeepAlive(sink.ToString(Inv));
        })
        { IsBackground = true }).ToList();
        workers.ForEach(w => w.Start());
        Collect();
        go.Set();
        Thread.Sleep(TimeSpan.FromSeconds(1.5));
        var sw = Stopwatch.StartNew();
        Volatile.Write(ref counting, true);
        Thread.Sleep(TimeSpan.FromSeconds(seconds));
        Volatile.Write(ref counting, false);
        var elapsed = sw.Elapsed.TotalSeconds;
        Volatile.Write(ref stop, true);
        workers.ForEach(w => w.Join());
        long total = 0;
        for (var t = 0; t < threads; t++)
        {
            total += counts[t * 16];
        }

        return total / elapsed;
    }
}
