using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// On a PR each test namespace runs in exactly one CI job, and the hourly run on master runs the same shards; the nightly
/// runs every namespace (quality-alert #2934 / #2067; ci-self-hosting-r1 task 012 and cut 3).
/// </summary>
/// <remarks>
/// <para><c>ci-tier2-advisory.yml</c> (<c>full-unit-tests-shard</c>) and <c>nightly-health.yml</c> (<c>flake-hunt-run</c>,
/// <c>coverage-shard</c>) each split the unit tests into namespace shards. On 2026-11-11 the PR run split
/// <c>api-ai-finance-external</c> out of <c>api-seam</c>; the nightly matrices were not updated, so the nightly api-seam
/// leg hit its caps every night from 2026-11-19.</para>
/// <para>The seam namespaces run blocking in <c>ci-tier1-blocking.yml</c> <c>bff-seam-tests</c>, so the PR shards leave
/// them out (<see cref="SeamExclusions"/>). The nightly has no Tier 1 job and runs them in its shards.</para>
/// <para>One PR shard runs several nightly shards (<see cref="MergedShards"/>): a PR run pays every job's build, and
/// the nightly, which runs each shard three times and measures coverage, stays split.</para>
/// <para>On master the shards do not run on a push: <c>ci-master-full-tests.yml</c> calls the same shard job hourly and by
/// hand, and records the result as a commit status, the evidence a deploy needs. <see cref="MasterRunProblems"/> holds that
/// it calls every shard on the commit it reports on, keeps its schedule, cannot be cancelled by another run, and is watched
/// by <c>master-ci-alert.yml</c>.</para>
/// <para><c>office-addins-tests.yml</c> <c>server-tests</c> selects a subset of the same tests (task 013). Its legs run only
/// where the seam job and the shards do not run them: those run in the router on a PR, and on master in the push run (seam)
/// and the hourly run (shards). Its <c>start-delay</c> job decides that with a copy of the router's path lists. The rules
/// here hold the copy equal, every test the legs select inside one of those jobs, and the condition.</para>
/// <para><b>MAINTENANCE PROCEDURE</b>: a failure names the shard or namespace. Rebalance in all three matrices in one
/// PR (and <c>EXPECTED_SHARDS</c> in the flake-hunt analysis); a filter change in a nightly shard of
/// <see cref="MergedShards"/> goes into its PR shard too. If the seam job's filter changes, change
/// <see cref="SeamExclusions"/> and the PR shard filters with it. A path added to the router's <c>dotnet_tests</c>
/// filter goes into Tier 1's <c>bff_seam</c> filter and the Office workflow's copy too. A change to when the router runs
/// the unit tests (<c>tier2</c> <c>if:</c>, <c>unit_tests_due</c>, <c>docs_only</c>, the pull_request trigger) changes the
/// Office workflow's <c>start-delay</c> and the expected lines here with it. <c>other-projects</c> is coverage-only (the other test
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

    private const string MasterWorkflow = ".github/workflows/ci-master-full-tests.yml";
    private const string MasterAlertWorkflow = ".github/workflows/master-ci-alert.yml";
    private const string MasterScript = "scripts/ci/master-full-tests-lib.ps1";

    /// <summary>The files that tell people and sessions which commit status to read.</summary>
    private static readonly string[] StatusReaders =
        [RouterWorkflow, OfficeWorkflow, "docs/procedures/dev-bff-deploy-coordination.md", "docs/procedures/production-release.md"];

    private const string OfficeWorkflow = ".github/workflows/office-addins-tests.yml";
    private const string OfficeJobName = "server-tests";

    /// <summary>The router's path lists that the Office workflow copies.</summary>
    private static readonly string[] CopiedPathLists = ["dotnet_tests", "docs", "non_docs"];

    /// <summary>
    /// The lines that decide whether the Office legs run, and the router lines they mirror: workflow, job and the
    /// line without its indent.
    /// </summary>
    private static readonly (string Workflow, string Job, string Line)[] OfficeConditionLines =
    [
        (OfficeWorkflow, OfficeJobName,
            "if: ${{ !cancelled() && github.event.pull_request.draft != true && needs.start-delay.outputs.server_tests_run_elsewhere != 'true' }}"),
        (OfficeWorkflow, "start-delay", "server_tests_run_elsewhere: ${{ steps.elsewhere.outputs.run }}"),
        (OfficeWorkflow, "start-delay",
            "if: github.event_name == 'push' || (github.base_ref == 'master' && github.event.pull_request.draft != true)"),
        (OfficeWorkflow, "start-delay", "predicate-quantifier: 'every'"),
        (OfficeWorkflow, "start-delay",
            "if [[ \"$DOTNET_TESTS\" == \"true\" ]] && [[ \"$DOCS\" == \"false\" || \"$NON_DOCS\" == \"true\" || \"${CHANGED_FILES:-0}\" -gt 3000 ]]; then"),
        (RouterWorkflow, "classify", "predicate-quantifier: 'every'"),
        (RouterWorkflow, "classify", "if [[ \"${changed_files:-0}\" -gt 3000 ]]; then"),
        (RouterWorkflow, "classify", "elif [[ \"$docs\" == \"true\" && \"$non_docs\" == \"false\" ]]; then"),
        (RouterWorkflow, "tier2", "if: needs.classify.outputs.docs_only != 'true' && github.event.pull_request.draft != true"),
        (RouterWorkflow, "classify", UnitTestsDue),
        (RouterWorkflow, "tier2", "run-unit-tests: ${{ needs.classify.outputs.unit_tests_due }}"),
    ];

    /// <summary>When the router runs the shards: always on a PR or merge group, on a push only with the undo variable.</summary>
    private const string UnitTestsDue = "unit_tests_due: ${{ steps.filter.outputs.dotnet_tests == 'true' "
        + "&& (github.event_name != 'push' || vars.CI_MASTER_TESTS_EVERY_PUSH == 'true') && 'true' || 'false' }}";

    /// <summary>
    /// The lines that make the hourly and manual runs test every shard of the right commit and record the outcome:
    /// workflow, job and the line without its indent.
    /// </summary>
    private static readonly (string Workflow, string Job, string Line)[] MasterRunLines =
    [
        (MasterWorkflow, "tests", "uses: ./.github/workflows/ci-tier2-advisory.yml"),
        (MasterWorkflow, "tests", "if: ${{ !cancelled() && needs.decide.outputs.run == 'true' }}"),
        (MasterWorkflow, "tests", "checkout-sha: ${{ needs.decide.outputs.sha }}"),
        (MasterWorkflow, "tests", "run-unit-tests: ${{ 'true' }}"),
        (MasterWorkflow, "decide", "ref: master"),
        (MasterWorkflow, "decide", "TEST_SHA: ${{ inputs.sha }}"),
        (MasterWorkflow, "decide", "run: ./scripts/ci/master-full-tests.ps1 -Mode Decide"),
        (MasterWorkflow, "result", "needs: [decide, pending, tests]"),
        (MasterWorkflow, "result", "if: ${{ always() && needs.decide.outputs.run == 'true' }}"),
        (MasterWorkflow, "result", "TEST_SHA: ${{ needs.decide.outputs.sha }}"),
        (MasterWorkflow, "result", "VERDICT: ${{ needs.tests.outputs.unit-tests-result }}"),
        (MasterWorkflow, "result", "TESTS_RESULT: ${{ needs.tests.result }}"),
        (MasterWorkflow, "result", "RETRIED: ${{ needs.tests.outputs.unit-tests-retried }}"),
        (MasterWorkflow, "result", "run: ./scripts/ci/master-full-tests.ps1 -Mode Result"),
        (PrWorkflow, "full-unit-tests-shard", "if: ${{ inputs.run-unit-tests != 'false' }}"),
    ];

    /// <summary>Shards that exist only in the nightly coverage matrix, by design.</summary>
    private static readonly IReadOnlySet<string> CoverageOnlyShards = new HashSet<string>(StringComparer.Ordinal) { "other-projects" };

    /// <summary>The PR shards that run several nightly shards in one job, and which ones.</summary>
    private static readonly IReadOnlyDictionary<string, string[]> MergedShards = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["api-integration"] = ["api-office", "api-insights-integration", "office-version-save", "api-seam"],
        ["rest"] = ["access-data", "remainder"],
    };

    /// <summary>
    /// What a PR shard leaves out of what its nightly shard (or <see cref="MergedShards"/>) selects, because the seam job
    /// runs it. The only allowed difference.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> SeamExclusions = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["api-integration"] = "&FullyQualifiedName!~Sprk.Bff.Api.Tests.Seam.&FullyQualifiedName!~Sprk.Bff.Api.Tests.Integration.Seam.",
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

    [Fact(DisplayName = "CI shards: the nightly matrices run every namespace and differ from the PR run only by merged shards and seam exclusions")]
    public void NightlyShardFilters_DifferFromThePrRunOnlyByMergedShardsAndSeamExclusions()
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
        // The shards run on this router filter, in the router and in the hourly run (scripts/ci/master-full-tests-lib.ps1);
        // if the wiring changes, compare against the new one.
        Assert.Contains(UnitTestsDue, router, StringComparison.Ordinal);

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

    [Fact(DisplayName = "CI shards: the hourly and manual runs on master test every shard of the commit they report on, and are watched")]
    public void MasterRun_TestsEveryShardAndCannotStopUnnoticed()
    {
        var problems = MasterRunProblems(Read);

        Assert.True(problems.Count == 0,
            $"The unit tests do not run on a push to master, so {MasterWorkflow} is the only run that tests what was merged: "
            + string.Join("; ", problems));
    }

    [Fact(DisplayName = "CI shards: the Office workflow classifies a diff with the router's path lists")]
    public void OfficeWorkflow_CopiesTheRoutersPathLists()
    {
        var problems = PathListProblems(Read(OfficeWorkflow), Read(RouterWorkflow));

        Assert.True(problems.Count == 0,
            $"{OfficeWorkflow} must decide from the same paths as {RouterWorkflow}: " + string.Join("; ", problems));
    }

    [Fact(DisplayName = "CI shards: every test the Office legs select is selected by a router PR job")]
    public void OfficeLegs_SelectOnlyTestsARouterPrJobRuns()
    {
        var office = Read(OfficeWorkflow);
        var pr = Read(PrWorkflow);
        var (seamFilter, seamProject) = SeamJob(Read(Tier1Workflow));
        // The legs run the seam job's project, which the shards reach through the whole solution (no project argument).
        Assert.Matches($@"dotnet test {Regex.Escape(seamProject)} \\\n\s*-c Debug --filter ""\$TEST_FILTER""", office);
        Assert.Matches(@"dotnet test -c \$\{\{ matrix\.configuration \}\} --no-build `\n\s*--filter ""\$\{\{ matrix\.filter \}\}""", pr);

        var problems = OfficeCoverageProblems(
            TestClasses(seamProject), LegFilters(office), seamFilter, ShardFilters(pr, "full-unit-tests-shard"));

        Assert.True(problems.Count == 0,
            $"{OfficeWorkflow} {OfficeJobName} is skipped when the seam job and the shards run the same tests (in the router, "
            + "or the shards in the hourly run on master), so those must run everything it selects: " + string.Join("; ", problems));
    }

    [Fact(DisplayName = "CI shards: the Office server legs run unless the seam job and the shards run their tests")]
    public void OfficeServerTests_RunUnlessOtherJobsRunThem()
    {
        var problems = ConditionProblems(Read(OfficeWorkflow), Read(RouterWorkflow));

        Assert.True(problems.Count == 0,
            $"{OfficeWorkflow} and {RouterWorkflow} no longer agree on when the Office server tests run: "
            + string.Join("; ", problems));
    }

    [Theory(DisplayName = "CI shards: negative control — a path list that differs from the router's by one entry is flagged")]
    [InlineData("office", "- 'global.json'", "- 'other.json'", "dotnet_tests: 'global.json'")]
    [InlineData("router", "- 'tests/fixtures/**'", "- 'tests/new-area/**'", "dotnet_tests: 'tests/new-area/**'")]
    [InlineData("office", "- 'memory/**'", "- 'notes/**'", "docs: 'notes/**'")]
    [InlineData("router", "- '!knowledge/**'", "- '!research/**'", "non_docs: '!research/**'")]
    public void OfficePathLists_NegativeControl(string side, string from, string to, string expected)
    {
        var (office, router) = Mutated(side, from, to);

        Assert.Contains(PathListProblems(office, router), p => p.StartsWith(expected, StringComparison.Ordinal));
    }

    [Theory(DisplayName = "CI shards: negative control — another Office condition, or a change to when the router runs tests, is flagged")]
    [InlineData("office", "server_tests_run_elsewhere != 'true' }}", "server_tests_run_elsewhere == 'false' }}")]
    [InlineData("office", "steps.elsewhere.outputs.run }}", "steps.filter.outputs.dotnet_tests }}")]
    [InlineData("office", "github.base_ref == 'master' && ", "")]
    [InlineData("office", " || \"$NON_DOCS\" == \"true\"", "")]
    [InlineData("router", "run-unit-tests: ${{ needs.classify.outputs.unit_tests_due", "run-unit-tests: ${{ needs.classify.outputs.bff")]
    [InlineData("router", "unit_tests_due: ${{ steps.filter.outputs.dotnet_tests", "unit_tests_due: ${{ steps.filter.outputs.bff")]
    [InlineData("router", "github.event_name != 'push' || vars.CI_MASTER_TESTS_EVERY_PUSH", "github.event_name == 'merge_group' || vars.CI_MASTER_TESTS_EVERY_PUSH")]
    [InlineData("router", "name: Tier 2 (Advisory)\n    needs: classify\n    if: ", "name: Tier 2 (Advisory)\n    needs: classify\n    if: false && ")]
    [InlineData("router", "&& \"$non_docs\" == \"false\"", "")]
    [InlineData("router", "types: [opened, synchronize, reopened, ready_for_review]", "types: [opened, synchronize, reopened]")]
    [InlineData("router", "branches: [master]\n    # ready_for_review", "branches: [release]\n    # ready_for_review")]
    public void OfficeCondition_NegativeControl(string side, string from, string to)
    {
        var (office, router) = Mutated(side, from, to);

        Assert.NotEmpty(ConditionProblems(office, router));
    }

    [Theory(DisplayName = "CI shards: negative control — a change that loses a shard, the commit, the schedule, the evidence or the alert of the master run is flagged")]
    // The schedule: gone, on the full hour, or not hourly. The manual input.
    [InlineData(MasterWorkflow, "  schedule:\n    - cron: '23 * * * *'\n", "", "hourly")]
    [InlineData(MasterWorkflow, "'23 * * * *'", "'0 * * * *'", "hourly")]
    [InlineData(MasterWorkflow, "'23 * * * *'", "'23 */6 * * *'", "hourly")]
    [InlineData(MasterWorkflow, "        required: true\n", "", "sha")]
    // Runs that cancel each other: in this workflow, and in the called one.
    [InlineData(MasterWorkflow, "cancel-in-progress: false", "cancel-in-progress: true", "concurrency")]
    [InlineData(MasterWorkflow, "github.run_id) }}", "inputs.sha) }}", "concurrency")]
    [InlineData(PrWorkflow, "inputs.checkout-sha && github.run_id || github.sha", "github.sha", "concurrency")]
    // The commit: not passed on, or not checked out in one of the two attempts.
    [InlineData(MasterWorkflow, "checkout-sha: ${{ needs.decide.outputs.sha }}", "checkout-sha: ${{ inputs.sha }}", "checkout-sha")]
    [InlineData(PrWorkflow, "          ref: ${{ inputs.checkout-sha }}\n          fetch-depth: 0\n          lfs: true", "          fetch-depth: 0\n          lfs: true", "checks out")]
    // The shards: switched off, or lost from the matrix or from the list the verdicts are held against.
    [InlineData(MasterWorkflow, "run-unit-tests: ${{ 'true' }}", "run-unit-tests: ${{ 'false' }}", "run-unit-tests")]
    [InlineData(PrWorkflow, "shard: [api-integration, api-ai-finance-external, rest]", "shard: [api-integration, rest]", "matrix")]
    [InlineData(PrWorkflow, "-ExpectedShard api-integration, api-ai-finance-external, rest", "-ExpectedShard api-integration, rest", "ExpectedShard")]
    // The evidence: another verdict, a skipped record, the write permission next to the tests, another status name.
    [InlineData(MasterWorkflow, "needs.tests.outputs.unit-tests-result", "needs.tests.result", "VERDICT")]
    [InlineData(MasterWorkflow, "always() && needs.decide", "needs.decide", "always()")]
    [InlineData(MasterWorkflow, "      pull-requests: write #", "      statuses: write\n      pull-requests: write #", "statuses: write")]
    [InlineData(MasterScript, "'master-full-unit-tests'", "'full-tests'", "'full-tests'")]
    // The alert: another workflow name, or a listener that no longer names it.
    [InlineData(MasterWorkflow, "name: Master Full Tests\n", "name: Master Tests\n", "Master Tests")]
    [InlineData(MasterAlertWorkflow, "workflows: [\"CI\", \"Master Full Tests\"]", "workflows: [\"CI\"]", "Master Full Tests")]
    public void MasterRun_NegativeControl(string file, string from, string to, string expected)
    {
        Assert.Contains(from, Read(file), StringComparison.Ordinal);

        var problems = MasterRunProblems(path => path == file ? Read(path).Replace(from, to) : Read(path));

        Assert.Contains(problems, p => p.Contains(expected, StringComparison.Ordinal));
    }

    [Fact(DisplayName = "CI shards: negative control — an Office leg that selects a test no router job runs, or nothing, is flagged")]
    public void OfficeCoverage_NegativeControl_FlagsALostTestAndADeadTerm()
    {
        var legs = new Dictionary<string, string>
        {
            ["one"] = "FullyQualifiedName~T.Office.|FullyQualifiedName~T.Left.OfficeThing",
            ["two"] = "FullyQualifiedName~T.Renamed.",
        };

        var problems = OfficeCoverageProblems(
            [("T.Office", "ATests"), ("T.Left", "OfficeThingTests"), ("T.Left", "OtherTests")],
            legs, "FullyQualifiedName~T.Seam.", new Dictionary<string, string> { ["s"] = "FullyQualifiedName~T.Office." });

        Assert.Equal(2, problems.Count);
        Assert.Contains("leg 'one' selects T.Left.OfficeThingTests, which no router PR job runs", problems);
        Assert.Contains("leg 'two': 'T.Renamed.' selects no test class", problems);
    }

    [Fact(DisplayName = "CI shards: positive control — Office legs inside the seam job and the shards pass")]
    public void OfficeCoverage_PositiveControl_CoveredLegsPass()
    {
        var legs = LegFilters("jobs:\n  server-tests:\n    strategy:\n      matrix:\n        include:\n"
            + "          - leg: a\n            # floor\n            min_selected: '1'\n"
            + "            filter: 'FullyQualifiedName~T.Office.|FullyQualifiedName~T.Seam.Office.'\n");

        Assert.Empty(OfficeCoverageProblems(
            [("T.Office", "ATests"), ("T.Seam.Office", "BTests"), ("T.Elsewhere", "CTests")],
            legs, "FullyQualifiedName~T.Seam.", new Dictionary<string, string> { ["s"] = "FullyQualifiedName~T.Office." }));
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
        var nightly = new Dictionary<string, string> { ["api-integration"] = "F~A.", ["rest"] = "F!~A." };
        var pr = new Dictionary<string, string> { ["api-integration"] = "F~A.", ["rest"] = "F!~A." + SeamExclusions["api-integration"] };

        var problems = Differences(pr, nightly, "flake-hunt-run");

        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, p => p.Contains("'api-integration' has another filter", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("'rest' has another filter", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "CI shards: positive control — PR shards that add exactly their seam exclusion pass")]
    public void ShardSync_PositiveControl_SeamExclusionsAreAllowed()
    {
        var nightly = SeamExclusions.Keys.ToDictionary(shard => shard, _ => "F~A.");
        var pr = SeamExclusions.ToDictionary(e => e.Key, e => "F~A." + e.Value);

        Assert.Empty(Differences(pr, nightly, "flake-hunt-run"));
    }

    [Fact(DisplayName = "CI shards: positive control — a merged PR shard that runs its nightly shards minus the seam namespaces passes")]
    public void MergedShard_PositiveControl_TheUnionMinusTheSeamNamespacesPasses()
    {
        var (pr, nightly) = MergedMatrices();

        Assert.Empty(Differences(pr, nightly, "flake-hunt-run"));
    }

    [Theory(DisplayName = "CI shards: negative control — a merged PR shard that does not run exactly its nightly shards is flagged")]
    // A nightly part gains a namespace the PR shard does not have.
    [InlineData("nightly", "api-office", "~Api.Office.|~NewArea.", "does not run 'Sprk.Bff.Api.Tests.NewArea'")]
    [InlineData("nightly", "office-version-save", "~Integration.DataMutation.|~NewArea.", "does not run 'Sprk.Bff.Api.Tests.NewArea'")]
    // The PR shard loses a namespace of a part, or selects one that no part runs.
    [InlineData("pr", "api-integration", "(~Api.|~Integration.)&!~Api.Office.&!~Integration.Seam.", "does not run 'Sprk.Bff.Api.Tests.Api.Office'")]
    [InlineData("pr", "api-integration", "(~Api.|~Integration.|~Other.)&!~Integration.Seam.", "runs 'Sprk.Bff.Api.Tests.Other'")]
    // The PR shard runs a seam namespace.
    [InlineData("pr", "api-integration", "~Api.|~Integration.", "runs 'Sprk.Bff.Api.Tests.Integration.Seam'")]
    [InlineData("pr", "api-integration", "(~Api.|~Integration.|~Seam.)&!~Integration.Seam.", "runs 'Sprk.Bff.Api.Tests.Seam'")]
    public void MergedShard_NegativeControl_FlagsAnyDifferenceFromItsNightlyShards(string run, string shard, string filter, string expected)
    {
        var (pr, nightly) = MergedMatrices();
        (run == "pr" ? pr : nightly)[shard] = Short(filter);

        var problems = Differences(pr, nightly, "flake-hunt-run");

        Assert.Contains(problems, p => p.Contains($"merged shard 'api-integration' {expected}", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "CI shards: negative control — a missing part of a merged shard, or a nightly shard the PR run does not have, is flagged")]
    public void MergedShard_NegativeControl_FlagsAMissingPartAndAnUnmappedShard()
    {
        var (pr, nightly) = MergedMatrices();
        Assert.True(nightly.Remove("api-office"));
        nightly["new-shard"] = Short("~NewArea.");

        var problems = Differences(pr, nightly, "flake-hunt-run");

        Assert.Contains("flake-hunt-run: shard 'api-office', part of 'api-integration', is missing", problems);
        Assert.Contains("flake-hunt-run: shard 'new-shard' is not in the PR run", problems);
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

    internal static string Read(string path) => File.ReadAllText(Path.Combine(SourceScan.RepoRoot, path)).Replace("\r\n", "\n");

    /// <summary>The text of one top-level job (a 2-space-indented key under <c>jobs:</c>).</summary>
    internal static string JobBlock(string workflow, string job)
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
    /// The namespaces declared in test source, and whether the file compiles into <paramref name="seamProject"/>.
    /// </summary>
    private static IReadOnlyList<(string Name, bool InSeamProject)> TestNamespaces(string seamProject) =>
        TestSources(seamProject)
            .SelectMany(file => Regex.Matches(file.Text, @"^\s*namespace\s+([A-Za-z_][A-Za-z0-9_.]*)", RegexOptions.Multiline)
                .Select(m => (Name: m.Groups[1].Value, InSeamProject: file.InSeamProject)))
            .Distinct()
            .ToList();

    /// <summary>The classes compiled into <paramref name="seamProject"/>; an Office leg can select by class name.</summary>
    private static IReadOnlyList<(string Namespace, string Name)> TestClasses(string seamProject)
    {
        var declaration = new Regex(
            @"^[ \t]*(?:namespace[ \t]+(?<ns>[A-Za-z_][A-Za-z0-9_.]*)|(?:\[[^\]\n]*\][ \t]*)*"
            + @"(?:(?:public|internal|private|protected|sealed|abstract|partial|static|file)[ \t]+)*(?:class|record)[ \t]+(?<type>[A-Z_]\w*))",
            RegexOptions.Multiline);
        var classes = new HashSet<(string, string)>();
        foreach (var (text, _) in TestSources(seamProject).Where(file => file.InSeamProject))
        {
            var ns = string.Empty;
            foreach (Match match in declaration.Matches(text))
            {
                if (match.Groups["ns"].Success)
                    ns = match.Groups["ns"].Value;
                else
                    classes.Add((ns, match.Groups["type"].Value));
            }
        }

        return classes.ToList();
    }

    /// <summary>
    /// Every test source file, and whether it compiles into <paramref name="seamProject"/> (its own folder and its
    /// <c>Compile Include</c> folders).
    /// </summary>
    private static IEnumerable<(string Text, bool InSeamProject)> TestSources(string seamProject)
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
            .Select(file => (
                SourceScan.ReadText(file),
                compiled.Any(root => Path.GetFullPath(file).StartsWith(root, StringComparison.OrdinalIgnoreCase))));
    }

    /// <summary>The <c>- leg: x</c> / <c>filter: '…'</c> pairs of the Office server job.</summary>
    private static Dictionary<string, string> LegFilters(string office)
    {
        var block = JobBlock(office, OfficeJobName);
        var legs = Regex.Matches(block, @"-\s*leg:\s*([A-Za-z0-9_-]+)\s*\n(?:\s*(?:#|min_selected:)[^\n]*\n)*\s*filter:\s*'([^']*)'")
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.Ordinal);
        Assert.True(legs.Count > 0 && legs.Count == Regex.Matches(block, @"^\s*- leg:", RegexOptions.Multiline).Count,
            $"Job '{OfficeJobName}' has a leg whose filter this test cannot read; update this test.");
        return legs;
    }

    /// <summary>
    /// What could make the hourly and manual runs on master miss a shard, test another commit than the one they report on,
    /// stop, or go unwatched. Reads the files with <paramref name="read"/>.
    /// </summary>
    private static List<string> MasterRunProblems(Func<string, string> read)
    {
        var master = read(MasterWorkflow);
        var tier2 = read(PrWorkflow);
        var problems = MasterRunLines
            .Where(expected => !JobBlock(expected.Workflow == MasterWorkflow ? master : tier2, expected.Job)
                .Split('\n').Any(line => line.Trim() == expected.Line))
            .Select(expected => $"{expected.Workflow} {expected.Job} no longer has the line '{expected.Line}'")
            .ToList();

        if (!Regex.IsMatch(master, @"^  schedule:\n    - cron: '[1-5]?\d \* \* \* \*'$", RegexOptions.Multiline) || master.Contains("cron: '0 ", StringComparison.Ordinal))
            problems.Add($"{MasterWorkflow} no longer has an hourly schedule off the full hour");
        if (!Regex.IsMatch(master, @"^  workflow_dispatch:\n    inputs:\n      sha:\n(        .*\n)*?        required: true$", RegexOptions.Multiline))
            problems.Add($"{MasterWorkflow} no longer requires the sha input");

        const string ownGroup = "  group: ${{ github.event_name == 'schedule' && 'master-full-tests-hourly' || format('master-full-tests-{0}', github.run_id) }}\n  cancel-in-progress: false\n";
        const string calledGroup = "  group: ci-tier2-advisory-${{ github.ref }}-${{ inputs.checkout-sha && github.run_id || github.sha }}\n";
        if (!master.Contains(ownGroup, StringComparison.Ordinal) || !tier2.Contains(calledGroup, StringComparison.Ordinal))
            problems.Add($"concurrency: a run of {MasterWorkflow} can be cancelled or replaced by another run");

        var shardJob = JobBlock(tier2, "full-unit-tests-shard");
        var checkouts = Regex.Matches(shardJob, @"uses: actions/checkout@").Count;
        if (checkouts == 0 || Regex.Matches(shardJob, @"uses: actions/checkout@\S+\n        with:\n          ref: \$\{\{ inputs\.checkout-sha \}\}\n").Count != checkouts)
            problems.Add("a checkout step of full-unit-tests-shard checks out another commit than checkout-sha");

        var filters = ShardFilters(tier2, "full-unit-tests-shard").Keys.Order(StringComparer.Ordinal).ToList();
        foreach (var (name, text, pattern) in new[]
        {
            ("the matrix `shard:` list", shardJob, @"^        shard: \[([^\]]+)\]$"),
            ("-ExpectedShard", JobBlock(tier2, "full-unit-tests"), @"-ExpectedShard ([a-z0-9, -]+?) `$"),
        })
        {
            var list = Regex.Match(text, pattern, RegexOptions.Multiline).Groups[1].Value.Split(", ").Order(StringComparer.Ordinal);
            if (!list.SequenceEqual(filters))
                problems.Add($"{name} does not list the shards that have a filter ({string.Join(", ", filters)})");
        }

        // Only the two jobs that check out master's own scripts may write the evidence.
        var writers = Regex.Matches(master, @"^  ([a-z-]+):\n", RegexOptions.Multiline).Select(m => m.Groups[1].Value)
            .SkipWhile(name => name != "decide").Where(job => JobBlock(master, job).Contains("statuses: write", StringComparison.Ordinal));
        if (!writers.SequenceEqual(["pending", "result"]) || !master.Contains("\npermissions: {}\n", StringComparison.Ordinal))
            problems.Add("`statuses: write` belongs to the jobs pending and result only");

        var status = Regex.Match(read(MasterScript), @"^\$FullTestStatusContext = ('[a-z-]+')$", RegexOptions.Multiline).Groups[1].Value;
        problems.AddRange(StatusReaders
            .Where(path => status.Length == 0 || !Regex.IsMatch(read(path), $"[`\"]{status.Trim('\'')}[`\"\\\\]"))
            .Select(path => $"{path} does not name the commit status {status}"));

        var workflowName = Regex.Match(master, @"^name: (.+)$", RegexOptions.Multiline).Groups[1].Value;
        if (!read(MasterAlertWorkflow).Contains($"    workflows: [\"CI\", \"{workflowName}\"]\n", StringComparison.Ordinal))
            problems.Add($"{MasterAlertWorkflow} does not run after '{workflowName}'");
        return problems;
    }

    /// <summary>
    /// What an Office leg selects that the router does not run, and leg terms that no longer select any class (on a
    /// commit where the legs are skipped, their own count floor does not run).
    /// </summary>
    private static List<string> OfficeCoverageProblems(
        IReadOnlyList<(string Namespace, string Name)> classes,
        IReadOnlyDictionary<string, string> legs,
        string seamFilter,
        IReadOnlyDictionary<string, string> shards)
    {
        var tests = classes.Select(c => (Class: $"{c.Namespace}.{c.Name}", Probe: $"{c.Namespace}.{c.Name}.Some_Case")).ToList();
        var problems = new List<string>();
        foreach (var (leg, filter) in legs)
        {
            problems.AddRange(Regex.Matches(filter, @"FullyQualifiedName~([A-Za-z0-9_.]+)")
                .Select(m => m.Groups[1].Value)
                .Where(term => !tests.Any(t => t.Probe.Contains(term, StringComparison.OrdinalIgnoreCase)))
                .Select(term => $"leg '{leg}': '{term}' selects no test class"));
            problems.AddRange(tests
                .Where(t => Matches(filter, t.Probe) && !Matches(seamFilter, t.Probe) && !shards.Values.Any(s => Matches(s, t.Probe)))
                .Select(t => $"leg '{leg}' selects {t.Class}, which no router PR job runs"));
        }

        return problems;
    }

    /// <summary>The entries of the copied path lists that only one of the two workflows has.</summary>
    private static List<string> PathListProblems(string office, string router) =>
        CopiedPathLists.SelectMany(name =>
        {
            var copy = PathFilter(office, name);
            var source = PathFilter(router, name);
            return source.Except(copy).Select(p => $"{name}: '{p}' is in {RouterWorkflow} only")
                .Concat(copy.Except(source).Select(p => $"{name}: '{p}' is in {OfficeWorkflow} only"));
        }).ToList();

    private static List<string> ConditionProblems(string office, string router)
    {
        var problems = OfficeConditionLines
            .Where(expected =>
            {
                var workflow = expected.Workflow == OfficeWorkflow ? office : router;
                var block = JobBlock(workflow, expected.Job);
                return !block.Split('\n').Any(line => line.Trim() == expected.Line);
            })
            .Select(expected => $"{expected.Workflow} {expected.Job} no longer has the line '{expected.Line}'")
            .ToList();

        // The legs are skipped on a pull_request event only if the router runs for the same event. (The office
        // workflow also skips the classification for a PR that does not target master.)
        if (!Regex.IsMatch(router, @"^  pull_request:\n    branches: \[master\]$", RegexOptions.Multiline))
            problems.Add($"{RouterWorkflow} no longer runs on pull_request for master only");
        static string Types(string workflow) => Regex.Match(workflow, @"^    types:\s*(\[[^\]]*\])", RegexOptions.Multiline).Groups[1].Value;
        if (Types(office).Length == 0 || Types(office) != Types(router))
            problems.Add("the pull_request types of the two workflows differ");
        return problems;
    }

    /// <summary>The two real workflows with one text replaced in one of them.</summary>
    private static (string Office, string Router) Mutated(string side, string from, string to)
    {
        var office = Read(OfficeWorkflow);
        var router = Read(RouterWorkflow);
        var target = side == "office" ? office : router;
        Assert.Contains(from, target, StringComparison.Ordinal);
        var changed = target.Replace(from, to);
        return side == "office" ? (changed, router) : (office, changed);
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
    internal static bool Matches(string filter, string fullyQualifiedName)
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
        var merged = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (shard, filter) in pr)
        {
            if (nightly.TryGetValue(shard, out var other))
            {
                if (filter != other + SeamExclusions.GetValueOrDefault(shard, string.Empty))
                    problems.Add($"{job}: shard '{shard}' has another filter");
            }
            else if (MergedShards.TryGetValue(shard, out var parts))
            {
                merged.UnionWith(parts);
                problems.AddRange(MergedShardProblems(shard, filter, parts, nightly).Select(p => $"{job}: {p}"));
            }
            else
            {
                problems.Add($"{job}: shard '{shard}' is missing");
            }
        }

        problems.AddRange(nightly.Keys
            .Where(shard => !pr.ContainsKey(shard) && !merged.Contains(shard) && !CoverageOnlyShards.Contains(shard))
            .Select(shard => $"{job}: shard '{shard}' is not in the PR run"));
        return problems;
    }

    /// <summary>
    /// Where the merged PR filter selects something other than its nightly parts together, minus its seam exclusion.
    /// Compared on one probe per namespace any of these filters names, so a namespace with no test yet counts too.
    /// </summary>
    private static List<string> MergedShardProblems(
        string shard,
        string filter,
        IReadOnlyList<string> parts,
        IReadOnlyDictionary<string, string> nightly)
    {
        var problems = parts.Where(part => !nightly.ContainsKey(part))
            .Select(part => $"shard '{part}', part of '{shard}', is missing")
            .ToList();
        var partFilters = parts.Where(nightly.ContainsKey).Select(part => nightly[part]).ToList();
        var exclusion = SeamExclusions.GetValueOrDefault(shard, string.Empty).TrimStart('&');

        var namespaces = partFilters.Append(filter).Append(exclusion)
            .SelectMany(f => Regex.Matches(f, @"~([A-Za-z0-9_.]+)").Select(m => m.Groups[1].Value.TrimEnd('.')))
            .Append("Unnamed.Namespace")
            .Distinct(StringComparer.Ordinal);

        foreach (var ns in namespaces)
        {
            var probe = Probe(ns);
            var expected = partFilters.Any(f => Matches(f, probe)) && (exclusion.Length == 0 || Matches(exclusion, probe));
            if (Matches(filter, probe) != expected)
            {
                problems.Add($"merged shard '{shard}' {(expected ? "does not run" : "runs")} '{ns}', unlike "
                    + $"{string.Join(" + ", parts)} without the seam namespaces");
            }
        }

        return problems;
    }

    /// <summary><c>~Api.</c> / <c>!~Api.</c> written out as the workflows write them.</summary>
    private static string Short(string filter) => Regex.Replace(filter, "!?~", "FullyQualifiedName$0Sprk.Bff.Api.Tests.");

    /// <summary>A matching PR and nightly pair of the shape of the real ones: one merged shard and one plain shard.</summary>
    private static (Dictionary<string, string> Pr, Dictionary<string, string> Nightly) MergedMatrices() => (
        new Dictionary<string, string>
        {
            ["api-integration"] = Short("(~Api.|~Integration.)&!~Integration.Seam."),
            ["rest"] = Short("!~Api.&!~Integration.&!~Seam."),
        },
        new Dictionary<string, string>
        {
            ["api-office"] = Short("~Api.Office."),
            ["api-insights-integration"] = Short("(~Api.Insights.|~Integration.)&!~Integration.DataMutation."),
            ["office-version-save"] = Short("~Integration.DataMutation."),
            ["api-seam"] = Short("(~Api.|~Seam.)&!~Api.Office.&!~Api.Insights.&!~Integration."),
            ["rest"] = Short("!~Api.&!~Integration.&!~Seam."),
        });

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
