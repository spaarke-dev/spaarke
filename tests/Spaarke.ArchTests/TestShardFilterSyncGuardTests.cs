using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// On a PR or master push each test namespace runs in exactly one CI job; the nightly runs every namespace
/// (quality-alert #2934 / #2067; ci-self-hosting-r1 task 012).
/// </summary>
/// <remarks>
/// <para><c>ci-tier2-advisory.yml</c> (<c>full-unit-tests-shard</c>) and <c>nightly-health.yml</c> (<c>flake-hunt-run</c>,
/// <c>coverage-shard</c>) each split the unit tests into namespace shards. On 2026-11-11 the PR run split
/// <c>api-ai-finance-external</c> out of <c>api-seam</c>; the nightly matrices were not updated, so the nightly api-seam
/// leg hit its caps every night from 2026-11-19.</para>
/// <para>The seam namespaces run blocking in <c>ci-tier1-blocking.yml</c> <c>bff-seam-tests</c>, so the PR shards exclude
/// them (<see cref="SeamExclusions"/>). The nightly has no Tier 1 job and runs them in its shards.</para>
/// <para><b>MAINTENANCE PROCEDURE</b>: a failure names the shard or namespace. Rebalance in all three matrices in one
/// PR (and <c>EXPECTED_SHARDS</c> in the flake-hunt analysis). If the seam job's filter changes, change
/// <see cref="SeamExclusions"/> and the two PR shard filters with it. A path added to the router's <c>dotnet_tests</c>
/// filter goes into Tier 1's <c>bff_seam</c> filter too. <c>other-projects</c> is coverage-only (the other test
/// projects of Spaarke.sln) and is not compared.</para>
/// <para>Per <c>tests/CLAUDE.md</c> "Structural fitness functions" this file is MAINTAIN-class.</para>
/// </remarks>
public class TestShardFilterSyncGuardTests
{
    private const string PrWorkflow = ".github/workflows/ci-tier2-advisory.yml";
    private const string NightlyWorkflow = ".github/workflows/nightly-health.yml";
    private const string Tier1Workflow = ".github/workflows/ci-tier1-blocking.yml";
    private const string RouterWorkflow = ".github/workflows/ci-router.yml";

    private const string SeamJobName = "bff-seam-tests";
    private const string SeamJobCondition =
        "${{ github.event_name == 'workflow_dispatch' || needs.classify-tier1.outputs.bff_seam != 'false' }}";

    /// <summary>Shards that exist only in the nightly coverage matrix, by design.</summary>
    private static readonly IReadOnlySet<string> CoverageOnlyShards = new HashSet<string>(StringComparer.Ordinal) { "other-projects" };

    /// <summary>What a PR shard filter adds to the nightly filter of the same shard. The only allowed difference.</summary>
    private static readonly IReadOnlyDictionary<string, string> SeamExclusions = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["api-insights-integration"] = "&FullyQualifiedName!~Sprk.Bff.Api.Tests.Integration.Seam.",
        ["api-seam"] = "&FullyQualifiedName!~Sprk.Bff.Api.Tests.Seam.",
    };

    [Fact(DisplayName = "CI shards: each test namespace runs in exactly one PR job (the Tier 1 seam job or one Tier 2 shard)")]
    public void EveryTestNamespace_RunsInExactlyOnePrJob()
    {
        var (seamFilter, seamProject) = SeamJob(Read(Tier1Workflow));
        var namespaces = TestNamespaces(seamProject);
        Assert.Contains(namespaces, n => n.InSeamProject && Matches(seamFilter, Probe(n.Name)));

        var problems = PartitionProblems(namespaces, seamFilter, ShardFilters(Read(PrWorkflow), "full-unit-tests-shard"));

        Assert.True(problems.Count == 0,
            $"Every test namespace must run in exactly one job of a PR run ({Tier1Workflow} + {PrWorkflow}): "
            + string.Join("; ", problems));
    }

    [Fact(DisplayName = "CI shards: the nightly matrices run every namespace and differ from the PR run only by the seam exclusions")]
    public void NightlyShardFilters_DifferFromThePrRunOnlyByTheSeamExclusions()
    {
        var pr = ShardFilters(Read(PrWorkflow), "full-unit-tests-shard");
        var nightly = Read(NightlyWorkflow);
        var namespaces = TestNamespaces(SeamJob(Read(Tier1Workflow)).Project);

        var problems = new List<string>();
        foreach (var job in new[] { "flake-hunt-run", "coverage-shard" })
        {
            var shards = ShardFilters(nightly, job);
            problems.AddRange(Differences(pr, shards, job));
            var run = shards.Where(s => !CoverageOnlyShards.Contains(s.Key)).ToDictionary(s => s.Key, s => s.Value);
            problems.AddRange(PartitionProblems(namespaces, seamFilter: null, run).Select(p => $"{job}: {p}"));
        }

        Assert.True(problems.Count == 0,
            $"{NightlyWorkflow} no longer runs the shards of {PrWorkflow} (KEEP IN SYNC): " + string.Join("; ", problems));
    }

    [Fact(DisplayName = "CI shards: the seam job cannot be skipped by path when the unit-test shards run")]
    public void SeamJob_CannotBeSkippedByPathWhenTheShardsRun()
    {
        var router = Read(RouterWorkflow);
        // The shards run on this router filter; if the wiring changes, compare against the new one.
        Assert.Contains("run-unit-tests: ${{ needs.classify.outputs.dotnet_tests == 'true'", router, StringComparison.Ordinal);

        var problems = TriggerProblems(PathFilter(router, "dotnet_tests"), Read(Tier1Workflow));

        Assert.True(problems.Count == 0,
            $"{Tier1Workflow} {SeamJobName} can be skipped on a diff that runs the shards, which no longer run the seam "
            + "tests: " + string.Join("; ", problems));
    }

    [Fact(DisplayName = "CI shards: the flake-hunt analysis expects as many shards as flake-hunt-run runs")]
    public void FlakeHuntExpectedShards_MatchesTheMatrix()
    {
        var nightly = Read(NightlyWorkflow);
        var match = Regex.Match(nightly, @"EXPECTED_SHARDS\s*=\s*(\d+)");
        Assert.True(match.Success, $"{NightlyWorkflow} no longer declares EXPECTED_SHARDS; update this test.");

        Assert.Equal(ShardFilters(nightly, "flake-hunt-run").Count, int.Parse(match.Groups[1].Value));
    }

    [Fact(DisplayName = "CI shards: negative control — a nightly matrix missing a shard or with another filter is flagged")]
    public void ShardSync_NegativeControl_FlagsAMissingShardAndAChangedFilter()
    {
        var pr = ShardFilters(Job("full-unit-tests-shard", ("a", "F~A."), ("b", "F~B."), ("rest", "F!~A.&F!~B.")), "full-unit-tests-shard");
        var nightly = ShardFilters(Job("flake-hunt-run", ("a", "F~A."), ("rest", "F!~A.")), "flake-hunt-run");

        var problems = Differences(pr, nightly, "flake-hunt-run");

        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, p => p.Contains("'b' is missing", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("'rest' has another filter", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "CI shards: positive control — identical matrices, plus a coverage-only shard, pass")]
    public void ShardSync_PositiveControl_IdenticalMatricesPass()
    {
        var pr = ShardFilters(Job("full-unit-tests-shard", ("a", "F~A."), ("rest", "F!~A.")), "full-unit-tests-shard");
        var coverage = ShardFilters(Job("coverage-shard", ("a", "F~A."), ("rest", "F!~A."), ("other-projects", "")), "coverage-shard");

        Assert.Equal(2, pr.Count);
        Assert.Empty(Differences(pr, coverage, "coverage-shard"));
    }

    [Fact(DisplayName = "CI shards: negative control — a PR shard without its seam exclusion, or with another difference, is flagged")]
    public void ShardSync_NegativeControl_FlagsAnyDifferenceButTheSeamExclusion()
    {
        var nightly = new Dictionary<string, string> { ["api-seam"] = "F~A.", ["rest"] = "F!~A." };
        var pr = new Dictionary<string, string> { ["api-seam"] = "F~A.", ["rest"] = "F!~A." + SeamExclusions["api-seam"] };

        var problems = Differences(pr, nightly, "flake-hunt-run");

        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, p => p.Contains("'api-seam' has another filter", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("'rest' has another filter", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "CI shards: positive control — PR shards that add exactly their seam exclusion pass")]
    public void ShardSync_PositiveControl_SeamExclusionsAreAllowed()
    {
        var nightly = SeamExclusions.Keys.ToDictionary(shard => shard, _ => "F~A.");
        var pr = SeamExclusions.ToDictionary(e => e.Key, e => "F~A." + e.Value);

        Assert.Empty(Differences(pr, nightly, "flake-hunt-run"));
    }

    [Fact(DisplayName = "CI shards: negative control — a namespace in two PR jobs or in none is flagged")]
    public void Partition_NegativeControl_FlagsADoubleRunAndALostNamespace()
    {
        // "a" still lists a namespace the seam job runs (a missing exclusion); "rest" forgot to exclude Twice.
        var shards = new Dictionary<string, string>
        {
            ["a"] = "FullyQualifiedName~T.A.|FullyQualifiedName~T.Twice.|FullyQualifiedName~T.SeamKept.",
            ["rest"] = "FullyQualifiedName!~T.A.&FullyQualifiedName!~T.Lost.&FullyQualifiedName!~T.Seam"
                + "&FullyQualifiedName!~T.SeamKept.",
        };

        var problems = PartitionProblems(
            [("T.A", true), ("T.Twice", true), ("T.SeamKept", true), ("T.Lost", true), ("T.Seam.Elsewhere", false)],
            "FullyQualifiedName~T.Seam|FullyQualifiedName~T.SeamKept.",
            shards);

        Assert.Equal(4, problems.Count);
        Assert.Contains("T.Twice runs in 2 PR jobs (a, rest)", problems);
        Assert.Contains("T.SeamKept runs in 2 PR jobs (a, bff-seam-tests)", problems);
        Assert.Contains("T.Lost runs in 0 PR jobs ()", problems);
        // The seam job runs one project: a seam-named namespace elsewhere is not covered by it.
        Assert.Contains("T.Seam.Elsewhere runs in 0 PR jobs ()", problems);
    }

    [Fact(DisplayName = "CI shards: positive control — a partition with the seam namespaces in the seam job passes")]
    public void Partition_PositiveControl_OneJobPerNamespacePasses()
    {
        var shards = new Dictionary<string, string>
        {
            ["a"] = "(FullyQualifiedName~T.A.|FullyQualifiedName~T.Seam.)&FullyQualifiedName!~T.Seam.",
            ["rest"] = "FullyQualifiedName!~T.A.&FullyQualifiedName!~T.Seam.",
        };

        Assert.Empty(PartitionProblems([("T.A", true), ("T.Other", false), ("T.Seam", true)], "FullyQualifiedName~T.Seam.", shards));
    }

    [Fact(DisplayName = "CI shards: negative control — a bff_seam filter missing a dotnet_tests path, or another job condition, is flagged")]
    public void Triggers_NegativeControl_FlagsAMissingPathAndAnotherCondition()
    {
        var unitTestPaths = PathFilter(Filter("dotnet_tests", "src/server/**", "tests/Insights/**", "global.json"), "dotnet_tests");
        var tier1 = Filter("bff_seam", "src/server/api/**", "global.json") + Job(SeamJobName, "${{ inputs.bff_changed == 'true' }}");

        var problems = TriggerProblems(unitTestPaths, tier1);

        Assert.Equal(3, problems.Count);
        Assert.Contains("bff_seam does not cover 'src/server/**'", problems);
        Assert.Contains("bff_seam does not cover 'tests/Insights/**'", problems);
        Assert.Contains(problems, p => p.Contains("'if:' changed", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "CI shards: positive control — every dotnet_tests path listed or under a listed folder passes")]
    public void Triggers_PositiveControl_CoveredPathsPass()
    {
        string[] unitTestPaths = ["src/server/**", ".github/workflows/ci-router.yml"];
        var tier1 = Filter("bff_seam", "src/server/**", ".github/workflows/**", "extra/**") + Job(SeamJobName, SeamJobCondition);

        Assert.Empty(TriggerProblems(unitTestPaths, tier1));
    }

    private static string Read(string path) => File.ReadAllText(Path.Combine(SourceScan.RepoRoot, path)).Replace("\r\n", "\n");

    /// <summary>The text of one top-level job (a 2-space-indented key under <c>jobs:</c>).</summary>
    private static string JobBlock(string workflow, string job)
    {
        var start = Regex.Match(workflow, $@"^  {Regex.Escape(job)}:\s*$", RegexOptions.Multiline);
        Assert.True(start.Success, $"Job '{job}' not found; update this test.");
        var next = Regex.Match(workflow[(start.Index + start.Length)..], @"^  [A-Za-z0-9_-]+:\s*$", RegexOptions.Multiline);
        return next.Success
            ? workflow.Substring(start.Index, start.Length + next.Index)
            : workflow[start.Index..];
    }

    /// <summary>The <c>- shard: x</c> / <c>filter: '…'</c> pairs of one job.</summary>
    internal static Dictionary<string, string> ShardFilters(string workflow, string job)
    {
        var pairs = Regex.Matches(JobBlock(workflow, job), @"-\s*shard:\s*([A-Za-z0-9_-]+)\s*\n\s*filter:\s*'([^']*)'")
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.Ordinal);
        Assert.True(pairs.Count > 0, $"Job '{job}' lists no shard filters; update this test.");
        return pairs;
    }

    /// <summary>The seam job's test filter and the one project it runs.</summary>
    private static (string Filter, string Project) SeamJob(string tier1)
    {
        var block = JobBlock(tier1, SeamJobName);
        var filter = Regex.Match(block, @"SEAM_FILTER:\s*'([^']+)'");
        var project = Regex.Match(block, @"SEAM_PROJECT:\s*(\S+)");
        Assert.True(filter.Success && project.Success && block.Contains("--filter $env:SEAM_FILTER", StringComparison.Ordinal),
            $"{SeamJobName} no longer declares and uses SEAM_FILTER and SEAM_PROJECT; update this test.");
        return (filter.Groups[1].Value, project.Groups[1].Value);
    }

    /// <summary>
    /// The namespaces declared in test source, and whether the file compiles into <paramref name="seamProject"/>
    /// (its own folder and its <c>Compile Include</c> folders).
    /// </summary>
    private static IReadOnlyList<(string Name, bool InSeamProject)> TestNamespaces(string seamProject)
    {
        var projectPath = Path.Combine(SourceScan.RepoRoot, seamProject);
        var projectDir = Path.GetDirectoryName(Path.GetFullPath(projectPath))!;
        var compiled = Regex.Matches(File.ReadAllText(projectPath), @"<Compile\s+Include=""([^""*]+)")
            .Select(m => Path.GetFullPath(Path.Combine(projectDir, m.Groups[1].Value.Replace('\\', Path.DirectorySeparatorChar))))
            .Append(projectDir + Path.DirectorySeparatorChar)
            .ToList();

        var testProjectsUnderSrc = SourceScan.ServerSourceFiles()
            .Where(f => f.Contains($".Tests{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

        return SourceScan.TestSourceFiles().Concat(testProjectsUnderSrc)
            .SelectMany(file =>
            {
                var inProject = compiled.Any(root => Path.GetFullPath(file).StartsWith(root, StringComparison.OrdinalIgnoreCase));
                return Regex.Matches(SourceScan.ReadText(file), @"^\s*namespace\s+([A-Za-z_][A-Za-z0-9_.]*)", RegexOptions.Multiline)
                    .Select(m => (Name: m.Groups[1].Value, InSeamProject: inProject));
            })
            .Distinct()
            .ToList();
    }

    /// <summary>A test name in a namespace; the filters select by namespace prefix.</summary>
    private static string Probe(string ns) => ns + ".SomeTests.Some_Case";

    /// <summary>
    /// The namespaces that do not run in exactly one job. A null <paramref name="seamFilter"/> means a run with no seam job.
    /// </summary>
    private static List<string> PartitionProblems(
        IEnumerable<(string Name, bool InSeamProject)> namespaces,
        string? seamFilter,
        IReadOnlyDictionary<string, string> shards)
    {
        var problems = new List<string>();
        foreach (var (name, inSeamProject) in namespaces)
        {
            var jobs = shards.Where(s => Matches(s.Value, Probe(name))).Select(s => s.Key).ToList();
            if (seamFilter is not null && inSeamProject && Matches(seamFilter, Probe(name)))
                jobs.Add(SeamJobName);
            if (jobs.Count != 1)
                problems.Add($"{name} runs in {jobs.Count} PR jobs ({string.Join(", ", jobs)})");
        }

        return problems;
    }

    /// <summary>
    /// Evaluates the VSTest filter subset the workflows use: <c>FullyQualifiedName~x</c> / <c>!~x</c>, <c>&amp;</c>,
    /// <c>|</c> (binding weaker than <c>&amp;</c>) and parentheses. Anything else fails the test.
    /// </summary>
    private static bool Matches(string filter, string fullyQualifiedName)
    {
        var tokens = Regex.Matches(filter, @"\(|\)|&|\||FullyQualifiedName!?~[A-Za-z0-9_.]+").Select(m => m.Value).ToList();
        Assert.True(string.Concat(tokens) == filter, $"Unsupported test filter syntax; update this test: {filter}");
        var position = 0;

        bool Any()
        {
            var result = All();
            while (position < tokens.Count && tokens[position] == "|")
            {
                position++;
                result |= All();
            }

            return result;
        }

        bool All()
        {
            var result = Atom();
            while (position < tokens.Count && tokens[position] == "&")
            {
                position++;
                result &= Atom();
            }

            return result;
        }

        bool Atom()
        {
            var token = tokens[position++];
            if (token == "(")
            {
                var inner = Any();
                position++; // ")"
                return inner;
            }

            var value = token[(token.IndexOf('~') + 1)..];
            return fullyQualifiedName.Contains(value, StringComparison.OrdinalIgnoreCase) != token.Contains("!~", StringComparison.Ordinal);
        }

        return Any();
    }

    /// <summary>The quoted entries of one <c>dorny/paths-filter</c> filter.</summary>
    private static List<string> PathFilter(string workflow, string name)
    {
        var lines = workflow.Split('\n');
        var key = Array.FindIndex(lines, l => Regex.IsMatch(l, $@"^ +{Regex.Escape(name)}:\s*$"));
        Assert.True(key >= 0, $"Path filter '{name}' not found; update this test.");
        var indent = lines[key].Length - lines[key].TrimStart().Length;

        var entries = new List<string>();
        foreach (var line in lines.Skip(key + 1))
        {
            var text = line.TrimStart();
            if (text.Length == 0 || text.StartsWith('#'))
                continue;
            if (line.Length - text.Length <= indent)
                break;
            var entry = Regex.Match(text, @"^-\s*'([^']+)'\s*(#.*)?$");
            Assert.True(entry.Success, $"Path filter '{name}' has a line this test cannot read; update this test: {text}");
            entries.Add(entry.Groups[1].Value);
        }

        Assert.True(entries.Count > 0, $"Path filter '{name}' lists no paths; update this test.");
        return entries;
    }

    private static List<string> TriggerProblems(IReadOnlyList<string> unitTestPaths, string tier1)
    {
        var seamPaths = PathFilter(tier1, "bff_seam");
        var problems = unitTestPaths
            .Where(path => !seamPaths.Any(seam => seam == path
                || (seam.EndsWith("/**", StringComparison.Ordinal) && path.StartsWith(seam[..^2], StringComparison.Ordinal))))
            .Select(path => $"bff_seam does not cover '{path}'")
            .ToList();

        var condition = Regex.Match(JobBlock(tier1, SeamJobName), @"^    if:\s*(.+?)\s*$", RegexOptions.Multiline);
        if (!condition.Success || condition.Groups[1].Value != SeamJobCondition)
            problems.Add($"the {SeamJobName} 'if:' changed; it may depend on nothing but the bff_seam output");
        return problems;
    }

    private static List<string> Differences(IReadOnlyDictionary<string, string> pr, IReadOnlyDictionary<string, string> nightly, string job)
    {
        var problems = new List<string>();
        foreach (var (shard, filter) in pr)
        {
            if (!nightly.TryGetValue(shard, out var other))
                problems.Add($"{job}: shard '{shard}' is missing");
            else if (filter != other + SeamExclusions.GetValueOrDefault(shard, string.Empty))
                problems.Add($"{job}: shard '{shard}' has another filter");
        }
        problems.AddRange(nightly.Keys
            .Where(shard => !pr.ContainsKey(shard) && !CoverageOnlyShards.Contains(shard))
            .Select(shard => $"{job}: shard '{shard}' is not in the PR run"));
        return problems;
    }

    private static string Job(string name, params (string Shard, string Filter)[] shards) =>
        $"jobs:\n  {name}:\n    strategy:\n      matrix:\n        include:\n" +
        string.Concat(shards.Select(s => $"          - shard: {s.Shard}\n            filter: '{s.Filter}'\n")) +
        "  next-job:\n    runs-on: ubuntu-latest\n";

    private static string Job(string name, string condition) =>
        $"jobs:\n  {name}:\n    if: {condition}\n  next-job:\n    runs-on: ubuntu-latest\n";

    private static string Filter(string name, params string[] paths) =>
        $"          filters: |\n            {name}:\n" +
        string.Concat(paths.Select(p => $"              # comment\n              - '{p}'\n")) +
        "      - name: next\n";
}
