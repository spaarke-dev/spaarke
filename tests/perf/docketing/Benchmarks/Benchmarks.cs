using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Exporters;
using BenchmarkDotNet.Exporters.Csv;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Docketing.Benchmarks;

/// <summary>Evaluation benchmarks: 12 measured iterations after 4 warm-up, one process (a "short run" tuned for repeatable microsecond-to-millisecond operations).</summary>
internal sealed class EvalConfig : ManualConfig
{
    public EvalConfig()
    {
        AddJob(Job.Default.WithLaunchCount(1).WithWarmupCount(4).WithIterationCount(12).WithId("Short12"));
        AddColumn(StatisticColumn.Median, StatisticColumn.P95, StatisticColumn.StdDev, new OpsPerSecColumn());
        AddExporter(MarkdownExporter.GitHub, CsvExporter.Default);
        AddDiagnoser(BenchmarkDotNet.Diagnosers.MemoryDiagnoser.Default);
    }
}

/// <summary>Whole-bundle operations take hundreds of milliseconds to seconds: one invocation per iteration, five iterations.</summary>
internal sealed class HeavyConfig : ManualConfig
{
    public HeavyConfig()
    {
        AddJob(Job.Default.WithStrategy(BenchmarkDotNet.Engines.RunStrategy.Monitoring).WithLaunchCount(1).WithWarmupCount(1).WithIterationCount(5).WithId("Monitor5"));
        AddColumn(StatisticColumn.Median, StatisticColumn.P95, StatisticColumn.StdDev);
        AddExporter(MarkdownExporter.GitHub, CsvExporter.Default);
        AddDiagnoser(BenchmarkDotNet.Diagnosers.MemoryDiagnoser.Default);
    }
}

/// <summary>Throughput of one operation on one thread: 1e9 / mean ns. The mean is over iteration means; the per-call p95 comes from the latency mode.</summary>
internal sealed class OpsPerSecColumn : IColumn
{
    public string Id => nameof(OpsPerSecColumn);

    public string ColumnName => "Ops/s (1 thread)";

    public bool AlwaysShow => true;

    public ColumnCategory Category => ColumnCategory.Statistics;

    public int PriorityInCategory => 10;

    public bool IsNumeric => true;

    public UnitType UnitType => UnitType.Dimensionless;

    public string Legend => "Operations per second on one thread, 1e9 / Mean (ns)";

    public bool IsAvailable(Summary summary) => true;

    public bool IsDefault(Summary summary, BenchmarkCase benchmarkCase) => false;

    public string GetValue(Summary summary, BenchmarkCase benchmarkCase) =>
        summary[benchmarkCase]?.ResultStatistics is { } stats ? (1e9 / stats.Mean).ToString("N0", System.Globalization.CultureInfo.InvariantCulture) : "NA";

    public string GetValue(Summary summary, BenchmarkCase benchmarkCase, SummaryStyle style) => GetValue(summary, benchmarkCase);
}

/// <summary>Single-thread evaluation throughput. Real = the migrated release as it is; Key573 = the busiest key scaled to 573 candidates by cloning its real rules.</summary>
[Config(typeof(EvalConfig))]
public class EvaluationBenchmarks
{
    private OpCatalog _busiest = null!;
    private OpCatalog _mean = null!;
    private OpCatalog _max573 = null!;
    private int _i;

    [GlobalSetup]
    public void Setup()
    {
        _busiest = new OpCatalog(PerfData.Real, PerfData.Busiest);
        _mean = new OpCatalog(PerfData.Real, PerfData.MeanKey);
        var (fixture, key) = PerfData.ScaledMaxKey;
        _max573 = new OpCatalog(fixture, key);
    }

    // ── the production path: all rules of the release in the context ─────────────────────────────────────────────────
    [Benchmark(Description = "Production path: one Action, ALL release rules in the context (asset of the busiest key)")]
    public int Production_AllRules_OneAction() => _busiest.ProductionAllRules(_i++);

    // ── the index path ───────────────────────────────────────────────────────────────────────────────────────────────
    [Benchmark(Description = "Index path: one Action, RulesFor(trigger, office, ip) (busiest key)")]
    public int Index_OneAction_BusiestKey() => _busiest.IndexOneAction(_i++);

    // ── candidate set of a key, one Action ───────────────────────────────────────────────────────────────────────────
    [Benchmark(Description = "Busiest key (real max): one Action (type cycles over the key's triggers) vs the key's candidate set")]
    public int Candidates_OneAction_BusiestKey() => _busiest.CandidatesOneAction(_i++);

    [Benchmark(Description = "Mean-size key (real): one Action (type cycles over the key's triggers) vs the key's candidate set")]
    public int Candidates_OneAction_MeanKey() => _mean.CandidatesOneAction(_i++);

    [Benchmark(Description = "573-candidate key (scaled): one Action (type cycles over the key's triggers) vs the key's candidate set")]
    public int Candidates_OneAction_Key573() => _max573.CandidatesOneAction(_i++);

    // ── asset = every candidate rule once ───────────────────────────────────────────────────────────────────────────
    [Benchmark(Description = "Busiest key (real max): asset = every trigger once, rules from the index")]
    public int Asset_AllTriggers_BusiestKey() => _busiest.AssetAllTriggers(_i++);

    [Benchmark(Description = "Mean-size key (real): asset = every trigger once, rules from the index")]
    public int Asset_AllTriggers_MeanKey() => _mean.AssetAllTriggers(_i++);

    [Benchmark(Description = "573-candidate key (scaled): asset = every trigger once, rules from the index")]
    public int Asset_AllTriggers_Key573() => _max573.AssetAllTriggers(_i++);
}

/// <summary>Index build time and allocation per dataset (the parsed content is built in setup; this measures only <see cref="CompiledRuleIndex.Build"/>).</summary>
[Config(typeof(EvalConfig))]
public class IndexBuildBenchmarks
{
    private Sprk.Bff.Api.Services.Rules.Store.ReleaseBundleContent _content = null!;

    [Params("Real", "Rules5000", "Entries71720")]
    public string Dataset { get; set; } = "Real";

    [GlobalSetup]
    public void Setup() => _content = Fixture.Load(Dataset, PerfData.DatasetBytes(Dataset)).Content;

    [Benchmark(Description = "CompiledRuleIndex.Build over parsed content")]
    public CompiledRuleIndex Build() => CompiledRuleIndex.Build(Fixture.IndexKey, _content);
}

/// <summary>Loading a whole bundle: parse every artifact, compile every rule (canonical content hash). One invocation per iteration.</summary>
[Config(typeof(HeavyConfig))]
public class BundleLoadBenchmarks
{
    private byte[] _bytes = null!;

    [Params("Real", "Rules5000", "Entries71720")]
    public string Dataset { get; set; } = "Real";

    [GlobalSetup]
    public void Setup() => _bytes = PerfData.DatasetBytes(Dataset);

    [Benchmark(Description = "ReleaseBundleReader.Read (parse + compile + hash all artifacts)")]
    public ReleaseBundleLoad Read() => ReleaseBundleReader.Read(_bytes);
}
