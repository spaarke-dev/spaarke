using Spaarke.Rules.Model;

namespace Docketing.Benchmarks;

/// <summary>The datasets and scenarios shared by the BenchmarkDotNet classes and the custom modes. Built once per process.</summary>
internal static class PerfData
{
    /// <summary>The volume model's busiest key (design M1): candidate sets of this many rules.</summary>
    internal const int TargetMaxCandidates = 573;

    /// <summary>The volume model's mean candidate set.</summary>
    internal const int TargetMeanCandidates = 65;

    internal const int TargetRules = 5_000;

    internal const int TargetInstances = 71_720;

    private static readonly Lazy<byte[]> RealBytes = new(RepoContent.BundleBytes);
    private static readonly Lazy<Fixture> RealFixture = new(() => Fixture.Load("Real", RealBytes.Value));

    private static readonly Lazy<(KeyScenario Busiest, KeyScenario Mean, Stats Stats)> Keys = new(() =>
    {
        var real = RealFixture.Value;
        var byKey = real.CandidatesByKey();
        var counts = byKey.Select(k => (Key: k.Key, Count: k.Value.Count)).ToList();
        var busiestKey = counts.OrderByDescending(c => c.Count).ThenBy(c => c.Key.Office, StringComparer.Ordinal).ThenBy(c => c.Key.IpType).First();
        var mean = counts.Average(c => c.Count);
        var meanKey = counts.OrderBy(c => Math.Abs(c.Count - mean)).ThenBy(c => c.Key.Office, StringComparer.Ordinal).ThenBy(c => c.Key.IpType).First();
        var sorted = counts.Select(c => c.Count).Order().ToList();
        var stats = new Stats(counts.Count, sorted[^1], mean, sorted[sorted.Count / 2], sorted[(int)Math.Ceiling(sorted.Count * 0.95) - 1]);
        return (
            real.Scenario(busiestKey.Key.Office, busiestKey.Key.IpType, byKey[busiestKey.Key]),
            real.Scenario(meanKey.Key.Office, meanKey.Key.IpType, byKey[meanKey.Key]),
            stats);
    });

    private static readonly Lazy<(Fixture Fixture, KeyScenario Key)> Max = new(() =>
    {
        var busiest = Keys.Value.Busiest;
        var bytes = BundleScaler.ToKeyCandidates(RealBytes.Value, busiest.Office, busiest.IpTypeName, TargetMaxCandidates);
        var fixture = Fixture.Load("Key573", bytes);
        var scenario = fixture.Scenario(busiest.Office, busiest.IpType);
        return (fixture, scenario);
    });

    internal readonly record struct Stats(int KeysWithRules, int MaxCandidates, double MeanCandidates, int MedianCandidates, int P95Candidates);

    internal static byte[] Bytes => RealBytes.Value;

    internal static Fixture Real => RealFixture.Value;

    internal static KeyScenario Busiest => Keys.Value.Busiest;

    internal static KeyScenario MeanKey => Keys.Value.Mean;

    internal static Stats CandidateStats => Keys.Value.Stats;

    /// <summary>The real release plus clones of the busiest key's rules, so that key has exactly <see cref="TargetMaxCandidates"/> candidates (scaled, labelled as such).</summary>
    internal static (Fixture Fixture, KeyScenario Key) ScaledMaxKey => Max.Value;

    /// <summary>Bundle bytes of a named dataset: Real, Rules5000 or Entries71720 (the last two are scaled by cloning real rules).</summary>
    internal static byte[] DatasetBytes(string dataset) => dataset switch
    {
        "Real" => RealBytes.Value,
        "Rules5000" => BundleScaler.ToRuleCount(RealBytes.Value, TargetRules),
        "Entries71720" => BundleScaler.ToIndexEntries(RealBytes.Value, TargetInstances),
        _ => throw new ArgumentException("Unknown dataset " + dataset),
    };

    internal static readonly string[] Datasets = ["Real", "Rules5000", "Entries71720"];
}
