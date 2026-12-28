using System.Reflection;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// The Tier 1 job <c>arch-tests</c> runs this project in parallel parts (<c>ci-tier1-blocking.yml</c>, one filter per part).
/// Every test class here must run in exactly one of them: a class in none is a guard that no longer blocks anything.
/// This class runs in every part, so that a part cannot be deleted together with the test that would notice it.
/// </summary>
/// <remarks>
/// The classes come from the compiled assembly, not from a list. To rebalance, move a first letter from one named part to
/// another and change <c>rest</c> with it. Added with the split (#3991); per <c>tests/CLAUDE.md</c> "Structural fitness
/// functions" this file is MAINTAIN-class.
/// </remarks>
public class ArchTestPartitionGuardTests
{
    private const string Workflow = ".github/workflows/ci-tier1-blocking.yml";
    private const string JobName = "arch-tests";
    private static readonly string Self = typeof(ArchTestPartitionGuardTests).FullName!;

    /// <summary>What makes the job run the part it names, and block: the lines without their indent.</summary>
    private static readonly string[] RequiredLines =
    [
        "ARCH_FILTER: ${{ matrix.filter }}",
        "dotnet test tests/Spaarke.ArchTests/Spaarke.ArchTests.csproj \\",
        "--filter \"$ARCH_FILTER\" \\",
        "fail-fast: false",
    ];

    [Fact(DisplayName = "Arch test parts: every test class runs in exactly one part (this guard in every part), and no part is empty")]
    public void EveryTestClass_RunsInExactlyOnePart()
    {
        var classes = TestClasses();
        Assert.Contains(Self, classes);

        var problems = PartitionProblems(classes, Parts(TestShardFilterSyncGuardTests.Read(Workflow)));

        Assert.True(problems.Count == 0, $"{Workflow} job {JobName}: " + string.Join("; ", problems));
    }

    [Fact(DisplayName = "Arch test parts: the job runs the filter of its part and can fail the build")]
    public void TheJob_UsesItsFilter_AndBlocks()
    {
        var problems = JobProblems(TestShardFilterSyncGuardTests.Read(Workflow));

        Assert.True(problems.Count == 0, $"{Workflow} job {JobName}: " + string.Join("; ", problems));
    }

    [Fact(DisplayName = "Arch test parts control: a class in no part, a class in two parts and an empty part are reported (must fire); a clean split is not (must not fire)")]
    public void PartitionProblems_MustFireAndMustNotFire()
    {
        string[] classes = ["Spaarke.ArchTests.IpTests", "Spaarke.ArchTests.EngineTests", "Spaarke.ArchTests.Tenant.I1_Tests"];
        const string i = "FullyQualifiedName~Spaarke.ArchTests.I";
        const string e = "FullyQualifiedName~Spaarke.ArchTests.E";

        Assert.Empty(PartitionProblems(classes, new() { ["i"] = i, ["rest"] = "FullyQualifiedName!~Spaarke.ArchTests.I" }));

        Assert.Equal("Spaarke.ArchTests.Tenant.I1_Tests runs in 0 parts ()",
            Assert.Single(PartitionProblems(classes, new() { ["i"] = i, ["e"] = e })));
        Assert.Equal("Spaarke.ArchTests.EngineTests runs in 2 parts (e, rest)",
            Assert.Single(PartitionProblems(classes, new() { ["e"] = e, ["rest"] = "FullyQualifiedName~Spaarke.ArchTests." })));
        Assert.Equal("part z selects no test class",
            Assert.Single(PartitionProblems(classes, new() { ["z"] = "FullyQualifiedName~Spaarke.ArchTests.Z", ["rest"] = "FullyQualifiedName!~Spaarke.ArchTests.Z" })));

        // This guard: in every part, not in only one.
        Assert.Empty(PartitionProblems([.. classes, Self], new() { ["i"] = $"{i}|FullyQualifiedName~{Self}", ["rest"] = "FullyQualifiedName!~Spaarke.ArchTests.I" }));
        Assert.Equal("part i does not run ArchTestPartitionGuardTests",
            Assert.Single(PartitionProblems([.. classes, Self], new() { ["i"] = i, ["rest"] = "FullyQualifiedName!~Spaarke.ArchTests.I" })));
    }

    [Fact(DisplayName = "Arch test parts control: the workflow's own parts with any one part deleted, or one listed twice, are reported (must fire)")]
    public void TheRealParts_WithOneMissingOrDoubled_AreReported()
    {
        var classes = TestClasses();
        var parts = Parts(TestShardFilterSyncGuardTests.Read(Workflow));
        foreach (var part in parts.Keys)
        {
            var missing = parts.Where(p => p.Key != part).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            Assert.Contains(PartitionProblems(classes, missing), p => p.EndsWith("runs in 0 parts ()", StringComparison.Ordinal));

            var doubled = new Dictionary<string, string>(parts, StringComparer.Ordinal) { ["copy"] = parts[part] };
            Assert.Contains(PartitionProblems(classes, doubled), p => p.EndsWith($"runs in 2 parts ({part}, copy)", StringComparison.Ordinal));
        }
    }

    [Fact(DisplayName = "Arch test parts control: a job that ignores its filter, or cannot fail the build, is reported (must fire)")]
    public void JobProblems_MustFire()
    {
        var workflow = TestShardFilterSyncGuardTests.Read(Workflow);
        foreach (var line in RequiredLines)
        {
            Assert.Contains(JobProblems(workflow.Replace(line, "removed", StringComparison.Ordinal)), p => p.Contains(line, StringComparison.Ordinal));
        }

        var advisory = workflow.Replace("ARCH_FILTER: ${{ matrix.filter }}\n", "ARCH_FILTER: ${{ matrix.filter }}\n        continue-on-error: true\n", StringComparison.Ordinal);
        Assert.Contains(JobProblems(advisory), p => p.Contains("continue-on-error", StringComparison.Ordinal));
    }

    private static Dictionary<string, string> Parts(string workflow) => TestShardFilterSyncGuardTests.ShardFilters(workflow, JobName);

    /// <summary>The full names of the classes in this assembly that hold a test (a <c>[Theory]</c> is a <c>[Fact]</c>).</summary>
    private static List<string> TestClasses() =>
        typeof(ArchTestPartitionGuardTests).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false }
                        && t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public)
                            .Any(m => m.IsDefined(typeof(FactAttribute), inherit: true)))
            .Select(t => t.FullName!)
            .ToList();

    private static List<string> PartitionProblems(IReadOnlyList<string> classes, Dictionary<string, string> parts)
    {
        var problems = new List<string>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in classes)
        {
            // A method name cannot decide the part: the filters name the namespace and the start of the class.
            var hits = parts.Where(p => TestShardFilterSyncGuardTests.Matches(p.Value, name + ".Some_Case")).Select(p => p.Key).ToList();
            if (name == Self)
            {
                problems.AddRange(parts.Keys.Except(hits).Select(p => $"part {p} does not run {nameof(ArchTestPartitionGuardTests)}"));
                continue;
            }

            used.UnionWith(hits);
            if (hits.Count != 1)
            {
                problems.Add($"{name} runs in {hits.Count} parts ({string.Join(", ", hits)})");
            }
        }

        problems.AddRange(parts.Keys.Where(p => !used.Contains(p)).Select(p => $"part {p} selects no test class"));
        return problems;
    }

    private static List<string> JobProblems(string workflow)
    {
        var lines = TestShardFilterSyncGuardTests.JobBlock(workflow, JobName).Split('\n').Select(l => l.Trim()).ToList();
        var problems = RequiredLines.Where(l => !lines.Contains(l)).Select(l => $"missing line: {l}").ToList();

        // The NuGet cache step may fail without failing the job; a cache is not a test.
        var advisory = lines.Count(l => l.StartsWith("continue-on-error:", StringComparison.Ordinal));
        if (advisory > 1)
        {
            problems.Add($"{advisory} continue-on-error lines; only the NuGet cache step may have one");
        }

        return problems;
    }
}
