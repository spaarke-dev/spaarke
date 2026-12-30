using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;
using Workflows = System.Collections.Generic.IReadOnlyDictionary<string, Spaarke.ArchTests.WorkflowRunnerPolicyGuardTests.Yaml>;

namespace Spaarke.ArchTests;

/// <summary>
/// Which GitHub Actions runner a job may use (ci-self-hosting-r1 task 024, spec FR-07 and FR-08).
/// </summary>
/// <remarks>
/// <para>The repository variable <c>CI_SELF_HOSTED</c> moves CI to the project's own runners and back without a commit.
/// That works only when every CI job selects its runner with the same expression, and it is safe only when no job that
/// deploys, publishes or signs in to Azure can follow the variable.</para>
/// <list type="bullet">
/// <item>(a) A CI job runs on <see cref="Heavy"/>, <see cref="Light"/> or <c>windows-latest</c>. <c>ubuntu-latest</c> needs an
/// entry in <see cref="HostedJobs"/> or <see cref="HostedWorkflows"/>, or the workflow is in the baseline. A hosted workflow calls
/// no workflow that can use our runners. A job that can use them has no <c>container:</c> or <c>services:</c> (they have no Docker).</item>
/// <item>(b) A job with <c>id-token: write</c>, an <c>environment:</c> or an <c>azure/login</c> step has a literal hosted runner.</item>
/// <item>(c) A workflow that can use our runners has no <c>secrets: inherit</c>, and a job that can use them reads no secret but
/// <c>secrets.GITHUB_TOKEN</c>, in any key.</item>
/// <item>(d) An action used by a job that can use our runners is pinned to a commit SHA, or is in the baseline.</item>
/// <item>(artifact) A workflow whose artifact a <see cref="HostedWorkflows"/> workflow, a job with a credential or a local composite
/// action downloads runs on hosted runners only. The same holds for a run in which such a job downloads the run's own artifact.</item>
/// <item>(cache) Our runners neither read nor write GitHub's cache, which the deploy workflows also restore from: a job that can use
/// them switches its cache off with the variable. A job on a hosted runner keeps its cache whatever the variable says.</item>
/// </list>
/// <para><b>MAINTENANCE PROCEDURE</b>: a new CI job copies <see cref="Heavy"/> or <see cref="Light"/> (light: under 1 minute) and
/// pins its actions; <c>docs/procedures/ci-cd-workflow.md</c>, "Which runner a job uses", has the steps. A job that cannot run on
/// our runners stays on <c>ubuntu-latest</c> with its reason in <see cref="HostedJobs"/>. The baseline
/// (<c>Baselines/workflow-runner-policy-baseline.json</c>) only shrinks: delete an entry when its violation is fixed, never add one.</para>
/// <para>Limit: the artifact rule reads the workflow files and the composite actions, not the scripts they call.</para>
/// </remarks>
public class WorkflowRunnerPolicyGuardTests
{
    private const string Heavy = "${{ vars.CI_SELF_HOSTED == 'true' && 'spaarke-ci' || 'ubuntu-latest' }}";
    private const string Light = "${{ vars.CI_SELF_HOSTED == 'true' && 'spaarke-ci-light' || 'ubuntu-latest' }}";
    private const string HostedOnly = "vars.CI_SELF_HOSTED != 'true'";
    private const string BaselinePath = "tests/Spaarke.ArchTests/Baselines/workflow-runner-policy-baseline.json";

    /// <summary>Workflows that never leave GitHub-hosted runners. A trailing <c>*</c> is a file-name prefix.</summary>
    private static readonly IReadOnlyDictionary<string, string> HostedWorkflows = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["deploy-*"] = "Changes an environment: no credential or output of a deploy touches a CI runner (ADR-027, ADR-028).",
        ["publish-*"] = "Publishes what a deploy installs (ADR-027, ADR-028).",
        ["build-intake-engine-image.yml"] = "Builds and publishes an image: Docker and an Azure sign-in (ADR-028).",
        ["build-onboarding-job-image.yml"] = "Builds and publishes an image: Docker and an Azure sign-in (ADR-028).",
        ["build-provisioning-sidecar.yml"] = "Builds and publishes an image: Docker and an Azure sign-in (ADR-028).",
        ["build-rules-job-image.yml"] = "Builds and runs an image, which needs Docker; it will publish it later (ADR-028).",
        ["runner-health.yml"] = "Watches our runners, so it must work when they do not (spec FR-17, ADR-052).",
        ["master-ci-alert.yml"] = "Reports a red master, also when our runners are down (ADR-038).",
        ["issues-dashboard.yml"] = "Reports open alerts, also when our runners are down (ADR-038).",
        ["report-workflow-health.yml"] = "Reports CI health, also when our runners are down (ADR-038).",
    };

    /// <summary>Jobs that stay on a hosted runner inside a workflow that follows the variable.</summary>
    private static readonly IReadOnlyDictionary<string, string> HostedJobs = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ci-master-full-tests.yml:pending"] = "Its token can write commit statuses, the evidence a deploy needs; no such token goes to our runners.",
        ["ci-master-full-tests.yml:result"] = "Its token can write commit statuses, the evidence a deploy needs; no such token goes to our runners.",
        ["client-tests.yml:alert"] = "Reports the nightly result, also when our runners are down (ADR-038).",
        ["mutation-nightly.yml:alert"] = "Reports the nightly result, also when our runners are down (ADR-038).",
        ["nightly-health.yml:alerts"] = "Reports the nightly result, also when our runners are down (ADR-038).",
        ["nightly-health.yml:report"] = "Reports the nightly result, also when our runners are down (ADR-038).",
        ["nightly-health.yml:bundle-size"] = "Its token can write to the repository (the baseline commit); no such token goes to our runners.",
        ["nightly-health.yml:graph-app-role-parity"] = "Signs in to Azure (id-token: write; ADR-028).",
        ["rules-content-ci.yml:stryker"] = "dotnet-stryker 4.14.2 needs the .NET 8 runtime; our runners have .NET 10 only (ADR-038).",
    };

    /// <summary>The two workflows that test our runners themselves, and so name their labels (spec FR-13, FR-17; ADR-052).</summary>
    private static readonly IReadOnlySet<string> RunnerTestWorkflows =
        new HashSet<string>(StringComparer.Ordinal) { "runner-canary.yml", "runner-disk.yml" };

    // ---- The repository's own files ------------------------------------------------------------------------------------

    [Fact(DisplayName = "Runner policy (a): every CI job selects its runner with the CI_SELF_HOSTED expression")]
    public void EveryCiJob_UsesTheRunnerExpression() =>
        AssertNone(RunnerProblems(Live(), ReadBaseline().NotYetMigrated));

    [Fact(DisplayName = "Runner policy (b): a job that signs in to Azure or names an environment runs on a hosted runner")]
    public void NoAzureOrEnvironmentJob_FollowsTheVariable() => AssertNone(SignInProblems(Live()));

    [Fact(DisplayName = "Runner policy (c): no secret but GITHUB_TOKEN reaches our runners")]
    public void NoSecret_ReachesOurRunners() => AssertNone(SecretProblems(Live()));

    [Fact(DisplayName = "Runner policy (d): an action on our runners is pinned to a commit SHA or is in the baseline")]
    public void EveryActionOnOurRunners_IsPinned() =>
        AssertNone(UnpinnedActions(Live(), LiveCompositeActions()).Except(ReadBaseline().UnpinnedActions, StringComparer.Ordinal)
            .Select(use => $"{use} is not pinned to a commit SHA; write `<action>@<40-hex SHA> # <tag>`"));

    [Fact(DisplayName = "Runner policy (artifact): what a deploy downloads was built on hosted runners only")]
    public void NoDeployedArtifact_ComesFromOurRunners()
    {
        var workflows = Live();
        // The one cross-run download today. If it goes, this test needs another proof that the scan still reads something.
        Assert.Contains("ci-standalone-checks.yml", DownloadedFrom(workflows["deploy-promote.yml"]["jobs"]!.Map.Values.SelectMany(Steps)));

        AssertNone(ArtifactProblems(workflows, LiveCompositeActions()));
    }

    [Fact(DisplayName = "Runner policy (cache): our runners do not use GitHub's cache, hosted jobs keep it")]
    public void OnlyHostedJobs_UseTheGitHubCache() => AssertNone(CacheProblems(Live()));

    [Fact(DisplayName = "Runner policy: the baseline and the hosted lists hold no entry that is no longer needed")]
    public void BaselineAndLists_OnlyShrink() =>
        AssertNone(StaleEntries(Live(), LiveCompositeActions(), ReadBaseline(), HostedJobs.Keys, HostedWorkflows.Keys.Concat(RunnerTestWorkflows)));

    // ---- Controls ------------------------------------------------------------------------------------------------------

    [Theory(DisplayName = "Runner policy (a): negative control — a wrong runs-on is flagged")]
    [InlineData("ci-x.yml", "ubuntu-latest")]
    [InlineData("ci-x.yml", "ubuntu-24.04")]
    [InlineData("ci-x.yml", "spaarke-ci")]
    [InlineData("ci-x.yml", "[self-hosted, linux]")]
    [InlineData("ci-x.yml", "${{ matrix.os }}")]
    [InlineData("ci-x.yml", "${{ vars.CI_SELF_HOSTED == 'true' && 'spaarke-ci' || 'spaarke-ci-light' }}")]
    [InlineData("ci-x.yml", "${{ vars.CI_SELF_HOSTED=='true' && 'spaarke-ci' || 'ubuntu-latest' }}")]
    [InlineData("deploy-x.yml", Heavy)]
    [InlineData("deploy-x.yml", "spaarke-ci")]
    [InlineData("runner-health.yml", Light)]
    [InlineData("nightly-health.yml", Light, "alerts")]
    [InlineData("runner-canary.yml", "self-hosted")]
    public void Runner_NegativeControl(string file, string runsOn, string job = "one") =>
        Assert.Single(RunnerProblems(Files((file, Job(runsOn, job: job))), []));

    [Theory(DisplayName = "Runner policy (a): positive control — the expression, the Windows literal and the listed exceptions pass")]
    [InlineData("ci-x.yml", Heavy)]
    [InlineData("ci-x.yml", Light)]
    [InlineData("ci-x.yml", "windows-latest")]
    [InlineData("ci-x.yml", "'windows-latest' # needs .NET Framework")]
    [InlineData("old.yml", "ubuntu-latest")]
    [InlineData("deploy-x.yml", "ubuntu-latest")]
    [InlineData("publish-x.yml", "windows-latest")]
    [InlineData("nightly-health.yml", "ubuntu-latest", "alerts")]
    [InlineData("runner-canary.yml", "spaarke-ci")]
    [InlineData("runner-disk.yml", "spaarke-ci-light")]
    public void Runner_PositiveControl(string file, string runsOn, string job = "one") =>
        Assert.Empty(RunnerProblems(Files((file, Job(runsOn, job: job))), ["old.yml"]));

    [Fact(DisplayName = "Runner policy (a): negative control — a runner or steps the guard cannot read are flagged")]
    public void Runner_NegativeControl_Unreadable()
    {
        Assert.Single(RunnerProblems(Files(("ci-x.yml", "jobs:\n  one:\n    runs-on:\n      - spaarke-ci\n    steps:\n      - run: a\n")), []));
        Assert.Single(RunnerProblems(Files(("ci-x.yml", $"jobs:\n  one:\n    runs-on: {Heavy}\n    steps: [a]\n")), []));
        Assert.Single(RunnerProblems(Files(("ci-x.yml", "jobs:\n  one:\n    uses: other/repo/.github/workflows/x.yml@v1\n")), []));
        Assert.Throws<FormatException>(() => Yaml.Parse("jobs:\n  one: &job\n    runs-on: ubuntu-latest\n  two:\n    <<: *job\n"));
    }

    [Fact(DisplayName = "Runner policy (a): a hosted workflow that calls a workflow on our runners is flagged; a hosted-only call and a CI call pass")]
    public void Runner_HostedWorkflowCalls()
    {
        const string caller = "jobs:\n  call:\n    uses: ./.github/workflows/ci-x.yml\n";
        Assert.Contains("calls ./.github/workflows/ci-x.yml",
            Assert.Single(RunnerProblems(Files(("deploy-x.yml", caller), ("ci-x.yml", Job(Heavy))), [])), StringComparison.Ordinal);
        Assert.Single(RunnerProblems(Files(("deploy-x.yml", caller)), []));

        Assert.Empty(RunnerProblems(Files(("deploy-x.yml", caller), ("ci-x.yml", Job("windows-latest"))), []));
        Assert.Empty(RunnerProblems(Files(("ci-y.yml", caller), ("ci-x.yml", Job(Heavy))), []));
    }

    [Theory(DisplayName = "Runner policy (a): a container or services on a job that can use our runners is flagged; on a hosted job it passes")]
    [InlineData("    container: node:22\n")]
    [InlineData("    container:\n      image: node:22\n")]
    [InlineData("    services:\n      redis:\n        image: redis:7\n")]
    public void Runner_Containers(string jobKeys)
    {
        Assert.Single(RunnerProblems(Files(("ci-x.yml", Job(Light, jobKeys))), []));
        Assert.Single(RunnerProblems(Files(("runner-canary.yml", Job("spaarke-ci", jobKeys))), []));
        Assert.Empty(RunnerProblems(Files(("deploy-x.yml", Job("ubuntu-latest", jobKeys))), []));
    }

    [Theory(DisplayName = "Runner policy (b): negative control — each Azure or environment marker on the expression is flagged")]
    [InlineData("", "    permissions:\n      id-token: write\n")]
    [InlineData("", "    permissions: { contents: read, id-token: write }\n")]
    [InlineData("", "    permissions: write-all\n")]
    [InlineData("permissions:\n  id-token: write\n", "")]
    [InlineData("", "    environment: production\n")]
    [InlineData("", "    environment:\n      name: dev\n")]
    [InlineData("", "", "Azure/login@v2")]
    public void SignIn_NegativeControl(string workflowKeys, string jobKeys, string action = "actions/checkout@v6")
    {
        Assert.Single(SignInProblems(Files(("ci-x.yml", workflowKeys + Job(Heavy, jobKeys, action)))));
        // The same job is allowed on a hosted runner.
        Assert.Empty(SignInProblems(Files(("deploy-x.yml", workflowKeys + Job("ubuntu-latest", jobKeys, action)))));
    }

    [Fact(DisplayName = "Runner policy (b): a called workflow's jobs count; a job that narrows the workflow's permissions passes")]
    public void SignIn_CalledWorkflowAndNarrowedPermissions()
    {
        const string caller = "jobs:\n  call:\n    uses: ./.github/workflows/ci-x.yml\n    permissions:\n      id-token: write\n";
        Assert.Single(SignInProblems(Files(("main.yml", caller), ("ci-x.yml", Job(Heavy)))));
        Assert.Empty(SignInProblems(Files(("main.yml", caller), ("ci-x.yml", Job("ubuntu-latest")))));

        Assert.Empty(SignInProblems(Files(("ci-x.yml",
            "permissions:\n  id-token: write\n" + Job(Heavy, "    permissions:\n      contents: read\n")))));
    }

    [Fact(DisplayName = "Runner policy (c): negative control — secrets: inherit next to or above the expression is flagged")]
    public void Secrets_NegativeControl()
    {
        const string call = "  call:\n    uses: ./.github/workflows/ci-x.yml\n    secrets: inherit\n";
        Assert.Single(SecretProblems(Files(("main.yml", Job(Light) + call), ("ci-x.yml", Job("windows-latest")))));
        Assert.Single(SecretProblems(Files(("main.yml", "jobs:\n" + call), ("ci-x.yml", Job(Heavy)))));
    }

    [Fact(DisplayName = "Runner policy (c): positive control — a comment or a hosted-only call passes")]
    public void Secrets_PositiveControl()
    {
        const string call = "  call:\n    uses: ./.github/workflows/ci-x.yml\n";
        Assert.Empty(SecretProblems(Files(
            ("main.yml", Job(Light) + "    # secrets: inherit\n" + call), ("ci-x.yml", Job(Heavy)))));
        Assert.Empty(SecretProblems(Files(("main.yml", "jobs:\n" + call + "    secrets: inherit\n"), ("ci-x.yml", Job("ubuntu-latest")))));
    }

    [Theory(DisplayName = "Runner policy (c): a secret in any key of a job that can use our runners is flagged; on a hosted job it passes")]
    [InlineData("    env:\n      A: ${{ secrets.ONE }}\n")]
    [InlineData("    env: { A: \"${{ secrets.ONE }}\" }\n")]
    [InlineData("", "      - uses: a/b@v1\n        with:\n          token: ${{ secrets.ONE || github.token }}\n")]
    [InlineData("", "      - run: |\n          echo a\n          curl -H \"${{ SECRETS['ONE'] }}\" x\n")]
    [InlineData("", "      - run: echo '${{ toJSON(secrets) }}'\n")]
    [InlineData("", "      - run: echo '${{ format('{0}}}', secrets.ONE) }}'\n")]
    [InlineData("", "      - run: echo '${{ secrets.GITHUB_TOKEN_2 }}'\n")]
    [InlineData("", "", "env:\n  A: ${{ secrets.ONE }}\n")]
    public void Secrets_NamedSecret(string jobKeys, string steps = "", string workflowKeys = "")
    {
        Assert.Contains("job 'one'", Assert.Single(SecretProblems(Files(("ci-x.yml", workflowKeys + Job(Heavy, jobKeys) + steps)))), StringComparison.Ordinal);
        Assert.Empty(SecretProblems(Files(("ci-x.yml", workflowKeys + Job("ubuntu-latest", jobKeys) + steps))));
    }

    [Fact(DisplayName = "Runner policy (c): a secret passed to a workflow on our runners is flagged; GITHUB_TOKEN and the plain word pass")]
    public void Secrets_NamedSecret_CallsAndExceptions()
    {
        const string call = "jobs:\n  call:\n    uses: ./.github/workflows/ci-x.yml\n    secrets:\n      ONE: ${{ secrets.ONE }}\n";
        Assert.Contains("secrets.ONE", Assert.Single(SecretProblems(Files(("main.yml", call), ("ci-x.yml", Job(Heavy))))), StringComparison.Ordinal);
        Assert.Empty(SecretProblems(Files(("main.yml", call), ("ci-x.yml", Job("ubuntu-latest")))));

        Assert.Empty(SecretProblems(Files(("ci-x.yml", Job(Heavy, "    env:\n      GH_TOKEN: ${{ secrets.GITHUB_TOKEN }}\n")
            + "      - run: echo secrets.ONE ${{ needs.a.outputs.secrets }} ${{ github.token }}\n"))));
    }

    [Fact(DisplayName = "Runner policy (d): negative control — a tag, a branch, a short SHA and a composite action's tag are flagged")]
    public void Pins_NegativeControl()
    {
        foreach (var action in new[] { "actions/checkout@v6", "a/b/c@main", "a/b@0123456", "docker://alpine:3" })
            Assert.Equal([$"ci-x.yml: {action}"], UnpinnedActions(Files(("ci-x.yml", Job(Heavy, "", action))), Files()));

        Assert.Equal(["local/action.yml: a/b@v1"], UnpinnedActions(Files(), Files(("local/action.yml", "runs:\n  steps:\n    - uses: a/b@v1\n"))));
    }

    [Fact(DisplayName = "Runner policy (d): positive control — a full SHA, a local action and a hosted job pass")]
    public void Pins_PositiveControl() =>
        Assert.Empty(UnpinnedActions(
            Files(
                ("ci-x.yml", Job(Heavy, "", $"actions/checkout@{new string('a', 40)} # v6")),
                ("ci-y.yml", Job(Light, "", "./.github/actions/quality-alert")),
                ("ci-z.yml", Job("windows-latest", "", "actions/checkout@v6"))),
            Files()));

    [Theory(DisplayName = "Runner policy (artifact): negative control — a self-hosted source, or a source the guard cannot name, is flagged")]
    [InlineData("      - uses: dawidd6/action-download-artifact@v14\n        with:\n          workflow: ci-x.yml\n")]
    [InlineData("      - uses: dawidd6/action-download-artifact@v14\n        with:\n          workflow: caller.yml\n")]
    [InlineData("      - uses: dawidd6/action-download-artifact@v14\n        with:\n          workflow: gone.yml\n")]
    [InlineData("      - uses: dawidd6/action-download-artifact@v14\n")]
    [InlineData("      - uses: actions/download-artifact@v7\n        with:\n          run-id: ${{ inputs.run }}\n")]
    [InlineData("      - run: |\n          gh run download \"$RUN\" --name package\n")]
    [InlineData("      - run: gh api \"repos/$GITHUB_REPOSITORY/actions/runs/$RUN/artifacts\"\n")]
    [InlineData("      - uses: actions/github-script@v9\n        with:\n          script: |\n            await github.rest.actions.downloadArtifact(a)\n")]
    public void Artifact_NegativeControl(string step)
    {
        // A deploy workflow, a hosted workflow of another name, a job with a credential in a CI workflow, and a composite action.
        foreach (var file in new[] { "deploy-x.yml", "build-rules-job-image.yml", "runner-health.yml" })
            Assert.StartsWith(file, Assert.Single(ArtifactProblems(ArtifactFiles(step, file), Files())), StringComparison.Ordinal);
        Assert.StartsWith("ci-y.yml",
            Assert.Single(ArtifactProblems(ArtifactFiles(step, "ci-y.yml", "    environment: dev\n"), Files())), StringComparison.Ordinal);
        Assert.StartsWith("local/action.yml",
            Assert.Single(ArtifactProblems(ArtifactFiles("      - run: a\n"), Files(("local/action.yml", "runs:\n  steps:\n" + step)))), StringComparison.Ordinal);
    }

    [Theory(DisplayName = "Runner policy (artifact): positive control — a hosted source and a download within the run pass")]
    [InlineData("      - uses: dawidd6/action-download-artifact@v14\n        with:\n          workflow: hosted.yml  # builds the package\n")]
    [InlineData("      - uses: actions/download-artifact@v7\n        with:\n          name: package\n")]
    [InlineData("      - run: echo \"$GITHUB_SERVER_URL/$GITHUB_REPOSITORY/actions/runs/$GITHUB_RUN_ID\"\n")]
    public void Artifact_PositiveControl(string step)
    {
        Assert.Empty(ArtifactProblems(ArtifactFiles(step), Files(("local/action.yml", "runs:\n  steps:\n" + step))));
        // A CI job without a credential may read another run's artifact: what it reports is not deployed.
        Assert.Empty(ArtifactProblems(ArtifactFiles("      - run: gh run download \"$RUN\"\n", "ci-y.yml"), Files()));
    }

    [Theory(DisplayName = "Runner policy (artifact): a job with a credential that downloads its own run's artifact is flagged when the run can use our runners")]
    [InlineData("    environment: production\n")]
    [InlineData("    permissions:\n      id-token: write\n")]
    [InlineData("    env:\n      TOKEN: ${{ secrets.DEPLOY_TOKEN }}\n")]
    [InlineData("", "      - uses: azure/login@v2\n")]
    public void Artifact_SameRun(string jobKeys, string step = "")
    {
        const string download = "      - uses: actions/download-artifact@v7\n        with:\n          name: package\n";
        string Ship(string steps) => $"  ship:\n    runs-on: ubuntu-latest\n{jobKeys}    steps:\n{step}{steps}";
        List<string> Problems(params (string, string)[] files) =>
            ArtifactProblems(Files(files), Files(("local/action.yml", "runs:\n  steps:\n" + download)));

        // In one file, through a local composite action, and with the build in a called workflow.
        const string call = "jobs:\n  build:\n    uses: ./.github/workflows/ci-x.yml\n";
        Assert.StartsWith("ci-x.yml: job 'ship'", Assert.Single(Problems(("ci-x.yml", Job(Heavy) + Ship(download)))), StringComparison.Ordinal);
        Assert.Single(Problems(("ci-x.yml", Job(Heavy) + Ship("      - uses: ./.github/actions/local\n"))));
        Assert.Single(Problems(("main.yml", call + Ship(download)), ("ci-x.yml", Job(Heavy))));

        // A run on hosted runners only, no download, and a download by a job without a credential.
        Assert.Empty(Problems(("ci-x.yml", Job("windows-latest") + Ship(download))));
        Assert.Empty(Problems(("main.yml", call + Ship(download)), ("ci-x.yml", Job("ubuntu-latest"))));
        Assert.Empty(Problems(("ci-x.yml", Job(Heavy) + Ship("      - run: a\n"))));
        Assert.Empty(Problems(("ci-x.yml", Job(Heavy) + "  report:\n    runs-on: ubuntu-latest\n    steps:\n" + download)));
    }

    [Fact(DisplayName = "Runner policy (artifact): a hosted workflow called from a run that can use our runners does not download that run's artifact")]
    public void Artifact_SameRun_CalledHostedWorkflow()
    {
        const string publish = "  publish:\n    uses: ./.github/workflows/publish-x.yml\n";
        var called = ("publish-x.yml", Steps("ubuntu-latest", "      - uses: actions/download-artifact@v7\n"));

        Assert.StartsWith("publish-x.yml: job 'one'",
            Assert.Single(ArtifactProblems(Files(("main.yml", Job(Heavy) + publish), called), Files())), StringComparison.Ordinal);
        Assert.Empty(ArtifactProblems(Files(("main.yml", Job("ubuntu-latest") + publish), called), Files()));
    }

    [Theory(DisplayName = "Runner policy (cache): negative control — a cache step or input that still runs on our runners is flagged")]
    [InlineData("      - uses: actions/cache@v6\n        with:\n          path: x\n")]
    [InlineData("      - uses: actions/cache@v6\n        if: steps.gate.outputs.run == 'true'\n")]
    [InlineData("      - uses: actions/cache/save@v6\n        if: vars.CI_SELF_HOSTED != 'true' && steps.a.outcome == 'success' || always()\n")]
    [InlineData("      - uses: actions/setup-node@v6\n        with:\n          cache: 'npm'\n")]
    [InlineData("      - uses: actions/setup-dotnet@v6\n        with:\n          cache: true\n")]
    [InlineData("      - uses: aquasecurity/trivy-action@v0.36.0\n        with:\n          scan-type: 'fs'\n")]
    public void Cache_NegativeControl(string step) => Assert.Single(CacheProblems(Files(("ci-x.yml", Steps(Heavy, step)))));

    [Theory(DisplayName = "Runner policy (cache): positive control — a switched cache on our runners and a plain cache on a hosted runner pass")]
    [InlineData(Heavy, "      - uses: actions/cache@v6\n        if: vars.CI_SELF_HOSTED != 'true'\n")]
    [InlineData(Heavy, "      - uses: actions/cache@v6\n        if: ${{ vars.CI_SELF_HOSTED != 'true' && (a == 'b' || c == 'd') }}\n")]
    [InlineData(Light, "      - uses: actions/setup-node@v6\n        with:\n          cache: ${{ vars.CI_SELF_HOSTED != 'true' && 'npm' || '' }}\n")]
    [InlineData(Light, "      - uses: aquasecurity/trivy-action@v0.36.0\n        with:\n          cache: ${{ vars.CI_SELF_HOSTED != 'true' }}\n")]
    [InlineData("ubuntu-latest", "      - uses: actions/cache@v6\n")]
    [InlineData("windows-latest", "      - uses: actions/setup-node@v6\n        with:\n          cache: npm\n")]
    public void Cache_PositiveControl(string runsOn, string step)
    {
        Assert.Empty(CacheProblems(Files(("ci-x.yml", Steps(runsOn, step)))));
        // Another job of the workflow that can use our runners changes nothing.
        Assert.Empty(CacheProblems(Files(("ci-x.yml", Steps(runsOn, step) + "  two:\n    runs-on: " + Light + "\n"))));
    }

    [Theory(DisplayName = "Runner policy (cache): negative control — a hosted job that loses its cache with the variable is flagged")]
    [InlineData("      - uses: actions/cache@v6\n        if: vars.CI_SELF_HOSTED != 'true'\n")]
    [InlineData("      - uses: actions/cache@v6\n        if: ${{ steps.a.outputs.run == 'true' && vars.CI_SELF_HOSTED != 'true' }}\n")]
    [InlineData("      - uses: actions/setup-node@v6\n        with:\n          cache: ${{ vars.CI_SELF_HOSTED != 'true' && 'npm' || '' }}\n")]
    public void Cache_NegativeControl_HostedJob(string step)
    {
        foreach (var runsOn in new[] { "windows-latest", "ubuntu-latest" })
            Assert.Contains("keeps its cache", Assert.Single(CacheProblems(Files(("ci-x.yml", Steps(runsOn, step))))), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Runner policy: negative control — a baseline or list entry without a violation is flagged; a needed one is not")]
    public void Stale_Controls()
    {
        var workflows = Files(
            ("old.yml", Job("ubuntu-latest")),
            ("done.yml", Job(Heavy)),
            ("ci-x.yml", Job("ubuntu-latest", job: "kept") + "  moved:\n    runs-on: windows-latest\n"));
        var baseline = new Baseline(
            ["old.yml", "done.yml", "gone.yml"],
            ["done.yml: actions/checkout@v6", "done.yml: actions/cache@v6"]);

        var stale = StaleEntries(workflows, Files(), baseline, ["ci-x.yml:kept", "ci-x.yml:moved", "ci-x.yml:gone"], ["old*", "deploy-*"]);

        Assert.Equal(
            ["done.yml", "gone.yml", "done.yml: actions/cache@v6", "ci-x.yml:moved", "ci-x.yml:gone", "deploy-*"],
            stale.Select(problem => problem.Split('\'')[1]));
    }

    [Fact(DisplayName = "Runner policy: the YAML reader ignores comments and block text, and reads quotes, flow maps and lists")]
    public void YamlReader_ReadsTheSubsetWorkflowsUse()
    {
        var job = Yaml.Parse("""
            on: push
            jobs:
              # runs-on: comment
              one:
                "runs-on": 'ubuntu-latest'   # why
                permissions: { contents: read, id-token: write }
                steps:
                - name: same indent as steps
                  run: |
                    secrets: inherit
                    # kept
                  if: >-
                    a
                    && b
                - uses: a/b@v1
                  with:
                    text: one
                      two
            """)["jobs"]!["one"]!;

        Assert.Equal("ubuntu-latest", job["runs-on"]!.Text);
        Assert.Equal("write", job["permissions"]!["id-token"]!.Text);
        Assert.Null(job["secrets"]);
        Assert.Equal(2, job["steps"]!.Items.Count);
        Assert.Contains("# kept", job["steps"]!.Items[0]["run"]!.Text, StringComparison.Ordinal);
        Assert.Equal("a && b", Regex.Replace(job["steps"]!.Items[0]["if"]!.Text!, @"\s+", " ").Trim());
        Assert.Equal("one two", job["steps"]!.Items[1]["with"]!["text"]!.Text);
    }

    // ---- Rules ---------------------------------------------------------------------------------------------------------

    private static List<string> RunnerProblems(Workflows workflows, IReadOnlyCollection<string> notYetMigrated)
    {
        var problems = new List<string>();
        foreach (var (file, name, job) in Jobs(workflows))
        {
            if (job["uses"]?.Text is { } called)
            {
                if (!called.StartsWith("./", StringComparison.Ordinal))
                    problems.Add($"{file}: job '{name}' calls {called}; the guard cannot see where its jobs run");
                else if (HostedReason(file, name) is { } why && CanUseOurRunners(job, workflows))
                    problems.Add($"{file}: job '{name}' calls {called}, which can run a job on our runners; this workflow stays on hosted runners: {why}");
                continue;
            }

            var runsOn = job["runs-on"]?.Text;
            var hosted = HostedReason(file, name);
            var allowed = runsOn switch
            {
                "windows-latest" => true,
                "ubuntu-latest" => hosted is not null || notYetMigrated.Contains(file) || RunnerTestWorkflows.Contains(file),
                "spaarke-ci" or "spaarke-ci-light" => RunnerTestWorkflows.Contains(file),
                Heavy or Light => hosted is null,
                _ => false,
            };

            if (!allowed)
                problems.Add($"{file}: job '{name}' has runs-on '{runsOn ?? "(not a plain value)"}'; " + (hosted is null
                    ? $"use {Heavy}, or {Light} for a job under 1 minute"
                    : $"it stays on a literal hosted runner: {hosted}"));
            else if (Steps(job).Count == 0 || Steps(job).Any(step => step["uses"] is null && step["run"] is null))
                problems.Add($"{file}: job '{name}' has steps the guard cannot read");

            if (CanUseOurRunners(job, workflows) && (job["container"] ?? job["services"]) is not null)
                problems.Add($"{file}: job '{name}' has a container or services, and our runners have no Docker; "
                    + "keep it on ubuntu-latest with a line in HostedJobs");
        }

        return problems;
    }

    private static List<string> SignInProblems(Workflows workflows)
    {
        var problems = new List<string>();
        foreach (var (file, name, job) in Jobs(workflows).Where(j => CanUseOurRunners(j.Job, workflows)))
        {
            if (SignInReason(job, workflows[file]) is { } reason)
                problems.Add($"{file}: job '{name}' has {reason}, so it needs a literal hosted runs-on (and a line in HostedJobs)");
        }

        return problems;
    }

    private static string? SignInReason(Yaml job, Yaml workflow)
    {
        // Job permissions replace the workflow's; they do not add to them.
        var permissions = job["permissions"] ?? workflow["permissions"];
        if (permissions?.Text == "write-all" || permissions?["id-token"]?.Text == "write")
            return "id-token: write";
        if (job["environment"] is not null)
            return "an environment";
        return Steps(job).Any(step => ActionName(step).Equals("azure/login", StringComparison.OrdinalIgnoreCase)) ? "an azure/login step" : null;
    }

    private static List<string> SecretProblems(Workflows workflows) =>
        Jobs(workflows)
            .Where(j => j.Job["secrets"]?.Text == "inherit" && CanUseOurRunners(j.File, workflows))
            .Select(j => $"{j.File}: job '{j.Name}' has secrets: inherit; pass none, or call the workflow from one that runs on hosted runners only")
            .Concat(Jobs(workflows)
                .Where(j => CanUseOurRunners(j.Job, workflows))
                .Select(j => (j.File, j.Name, Secrets: SecretReferences(j.Job).Concat(SecretReferences(workflows[j.File]["env"])).Distinct().ToList()))
                .Where(j => j.Secrets.Count > 0)
                .Select(j => $"{j.File}: job '{j.Name}' can run on our runners and reads {string.Join(", ", j.Secrets)}; "
                    + "only secrets.GITHUB_TOKEN may reach them, so move what needs the secret to a job on a hosted runner"))
            .ToList();

    /// <summary>Every use of the <c>secrets</c> context in an expression below a node, except <c>secrets.GITHUB_TOKEN</c>.</summary>
    private static IEnumerable<string> SecretReferences(Yaml? node)
    {
        if (node is null)
            return [];

        // An expression ends at the first }} outside a string literal.
        return Regex.Matches(node.Text ?? "", @"\$\{\{(?:'(?:[^']|'')*'|(?!\}\}).)*", RegexOptions.Singleline)
            .SelectMany(expression => Regex.Matches(expression.Value,
                @"(?<![\w.-])secrets(?![\w-])(?!\s*\.\s*GITHUB_TOKEN(?![\w-]))(?:\s*\.\s*[\w-]+|\s*\[[^\]]*\])?", RegexOptions.IgnoreCase))
            .Select(match => match.Value)
            .Concat(node.Map.Values.Concat(node.Items).SelectMany(SecretReferences));
    }

    /// <summary>
    /// <c>file: action@ref</c> for each action without a commit SHA in a job that can use our runners. Every job can use a
    /// local composite action, so its steps count too.
    /// </summary>
    private static List<string> UnpinnedActions(Workflows workflows, Workflows compositeActions) =>
        Jobs(workflows)
            .Where(j => CanUseOurRunners(j.Job, workflows))
            .SelectMany(j => Steps(j.Job).Select(step => (j.File, Uses: step["uses"]?.Text)))
            .Concat(compositeActions.SelectMany(a => CompositeSteps(a.Value).Select(step => (File: a.Key, Uses: step["uses"]?.Text))))
            .Where(u => u.Uses is not null && !u.Uses.StartsWith("./", StringComparison.Ordinal) && !Regex.IsMatch(u.Uses, "@[0-9a-f]{40}$"))
            .Select(u => $"{u.File}: {u.Uses}")
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

    private static List<string> ArtifactProblems(Workflows workflows, Workflows compositeActions)
    {
        var problems = new List<string>();

        // Artifacts of another run. Every job can use a local composite action, so each one counts.
        var downloads = Jobs(workflows).Where(j => HoldsCredential(j.File, j.Job, workflows)).GroupBy(j => j.File, j => Steps(j.Job))
            .Select(file => (File: file.Key, Sources: DownloadedFrom(file.SelectMany(steps => steps))))
            .Concat(compositeActions.Select(action => (File: action.Key, Sources: DownloadedFrom(CompositeSteps(action.Value)))));
        foreach (var (file, sources) in downloads)
        {
            foreach (var source in sources)
            {
                if (source is null || !workflows.ContainsKey(source))
                    problems.Add($"{file} downloads an artifact of another run, and the guard cannot tell of which workflow ('{source}'); "
                        + "use dawidd6/action-download-artifact with a literal `workflow: <file>.yml`");
                else if (CanUseOurRunners(source, workflows))
                    problems.Add($"{file} downloads an artifact of {source}, which can run a job on our runners; "
                        + "build what is deployed in a workflow that runs on hosted runners only");
            }
        }

        // Artifacts of the same run, which any job of the run can replace. A called workflow's jobs belong to the caller's run.
        foreach (var run in workflows.Keys.Where(file => CanUseOurRunners(file, workflows)))
            problems.AddRange(RunJobs(run, workflows)
                .Where(j => j.HoldsCredential && StepsWithActions(j.Job, compositeActions).Any(DownloadsFromItsOwnRun))
                .Select(j => $"{j.File}: job '{j.Name}' deploys, publishes or holds a credential and downloads an artifact of its own run, "
                    + "in which another job can run on our runners; build what it uses in a run on hosted runners only"));

        return problems.Distinct().ToList();
    }

    /// <summary>A job of a workflow that stays hosted, or one that signs in, names an environment or reads a secret.</summary>
    private static bool HoldsCredential(string file, Yaml job, Workflows workflows) =>
        HostedWorkflowReason(file) is not null || SignInReason(job, workflows[file]) is not null || SecretReferences(job).Any();

    /// <summary>The jobs of a run of the workflow, those of the workflows it calls included. A called job has its caller's credentials.</summary>
    private static IEnumerable<(string File, string Name, Yaml Job, bool HoldsCredential)> RunJobs(string file, Workflows workflows, bool caller = false) =>
        !workflows.ContainsKey(file) ? [] : Jobs(workflows).Where(j => j.File == file).SelectMany(j =>
        {
            var credential = caller || HoldsCredential(file, j.Job, workflows);
            return j.Job["uses"]?.Text is { } called ? RunJobs(Path.GetFileName(called), workflows, credential) : [(file, j.Name, j.Job, credential)];
        });

    private static bool DownloadsFromItsOwnRun(Yaml step) => ActionName(step) == "actions/download-artifact" && step["with"]?["run-id"] is null;

    /// <summary>A job's steps, with the steps of the local composite actions it uses.</summary>
    private static IEnumerable<Yaml> StepsWithActions(Yaml job, Workflows compositeActions)
    {
        return Steps(job).SelectMany(Expand);

        IEnumerable<Yaml> Expand(Yaml step)
        {
            var name = Regex.Match(step["uses"]?.Text ?? "", @"^\./\.github/actions/(.+?)/?$").Groups[1].Value;
            var action = compositeActions.GetValueOrDefault($"{name}/action.yml") ?? compositeActions.GetValueOrDefault($"{name}/action.yaml");
            return action is null ? [step] : CompositeSteps(action).SelectMany(Expand);
        }
    }

    /// <summary>The workflow files whose artifacts these steps download from another run; null for one they do not name.</summary>
    private static List<string?> DownloadedFrom(IEnumerable<Yaml> steps)
    {
        const string api = @"gh\s+run\s+download|actions/(runs/\S+/)?artifacts|downloadArtifact|listArtifactsForRepo|listWorkflowRunArtifacts";
        var sources = new List<string?>();
        foreach (var step in steps)
        {
            var action = ActionName(step);
            if (action == "actions/download-artifact")
            {
                if (!DownloadsFromItsOwnRun(step))
                    sources.Add(null);
            }
            else if (action.Contains("download-artifact", StringComparison.OrdinalIgnoreCase))
                sources.Add(Path.GetFileName(step["with"]?["workflow"]?.Text));
            else if (Regex.IsMatch(step["run"]?.Text + step["with"]?["script"]?.Text, api))
                sources.Add(null);
        }

        return sources.Distinct().ToList();
    }

    private static List<string> CacheProblems(Workflows workflows)
    {
        var problems = new List<string>();
        foreach (var (file, name, job) in Jobs(workflows))
        {
            var ours = CanUseOurRunners(job, workflows);
            foreach (var step in Steps(job))
            {
                var action = ActionName(step);
                var isCache = Regex.IsMatch(action, "^actions/cache(/|$)");
                if (!ours)
                {
                    if ((isCache ? step["if"] : step["with"]?["cache"])?.Text?.Contains("CI_SELF_HOSTED", StringComparison.Ordinal) == true)
                        problems.Add($"{file}: job '{name}' stays on a hosted runner, so it keeps its cache; take CI_SELF_HOSTED out of the {action} step");
                    continue;
                }

                if (isCache)
                {
                    if (!SkippedOnOurRunners(step["if"]?.Text))
                        problems.Add($"{file}: job '{name}' has an {action} step without `if: {HostedOnly}` (add `&& ...` for another condition)");
                    continue;
                }

                // The setup actions cache when asked to; trivy-action does so by default.
                var input = step["with"]?["cache"]?.Text ?? (action == "aquasecurity/trivy-action" ? "true" : "false");
                if (input != "false"
                    && !Regex.IsMatch(input, $@"^\$\{{\{{ {Regex.Escape(HostedOnly)}( && '\w+' \|\| '')? \}}\}}$"))
                    problems.Add($"{file}: job '{name}' lets {action} use the cache; "
                        + $"set `cache: ${{{{ {HostedOnly} && '<value>' || '' }}}}`, or `cache: ${{{{ {HostedOnly} }}}}` for a true/false input");
            }
        }

        return problems;
    }

    /// <summary>The condition is <see cref="HostedOnly"/>, alone or joined to the rest by <c>&amp;&amp;</c>.</summary>
    private static bool SkippedOnOurRunners(string? condition)
    {
        var text = Regex.Replace(condition ?? "", @"^\$\{\{\s*(.*?)\s*\}\}$", "$1");
        var outer = Regex.Replace(text, @"\((?>[^()]+|\((?<d>)|\)(?<-d>))*(?(d)(?!))\)", "");
        return text == HostedOnly
            || (text.StartsWith(HostedOnly + " && ", StringComparison.Ordinal) && !outer.Contains("||", StringComparison.Ordinal));
    }

    private static List<string> StaleEntries(
        Workflows workflows, Workflows compositeActions, Baseline baseline, IEnumerable<string> hostedJobs, IEnumerable<string> hostedWorkflows)
    {
        var jobs = Jobs(workflows).ToDictionary(j => $"{j.File}:{j.Name}", j => j.Job["runs-on"]?.Text, StringComparer.Ordinal);
        var unpinned = UnpinnedActions(workflows, compositeActions);

        return baseline.NotYetMigrated
            .Where(file => !Jobs(workflows).Any(j => j.File == file && j.Job["runs-on"]?.Text == "ubuntu-latest"))
            .Select(file => $"'{file}' has no job left on ubuntu-latest; delete it from notYetMigrated in {BaselinePath}")
            .Concat(baseline.UnpinnedActions.Except(unpinned, StringComparer.Ordinal)
                .Select(use => $"'{use}' is no longer used unpinned; delete it from unpinnedActions in {BaselinePath}"))
            .Concat(hostedJobs.Where(job => jobs.GetValueOrDefault(job) != "ubuntu-latest")
                .Select(job => $"'{job}' is not a job on ubuntu-latest; if its reason no longer holds, delete it from HostedJobs, else put the job back"))
            .Concat(hostedWorkflows.Where(pattern => !workflows.Keys.Any(file => MatchesPattern(pattern, file)))
                .Select(pattern => $"'{pattern}' matches no workflow; delete it from its list"))
            .ToList();
    }

    // ---- Reading the workflows -----------------------------------------------------------------------------------------

    private static string? HostedReason(string file, string job) =>
        HostedJobs.GetValueOrDefault($"{file}:{job}") ?? HostedWorkflowReason(file);

    private static string? HostedWorkflowReason(string file) =>
        HostedWorkflows.Where(entry => MatchesPattern(entry.Key, file)).Select(entry => entry.Value).FirstOrDefault();

    private static bool MatchesPattern(string pattern, string file) =>
        pattern.EndsWith('*') ? file.StartsWith(pattern[..^1], StringComparison.Ordinal) : file == pattern;

    private static bool CanUseOurRunners(string file, Workflows workflows) =>
        !workflows.TryGetValue(file, out var workflow)
        || (workflow["jobs"]?.Map.Values ?? Enumerable.Empty<Yaml>()).Any(job => CanUseOurRunners(job, workflows));

    /// <summary>Anything but a hosted literal, here or in the workflow the job calls. What cannot be read counts as "can".</summary>
    private static bool CanUseOurRunners(Yaml job, Workflows workflows) =>
        job["uses"]?.Text is { } called
            ? CanUseOurRunners(called.StartsWith("./", StringComparison.Ordinal) ? Path.GetFileName(called) : called, workflows)
            : job["runs-on"]?.Text is not ("ubuntu-latest" or "windows-latest");

    private static IEnumerable<(string File, string Name, Yaml Job)> Jobs(Workflows workflows) =>
        workflows.SelectMany(w => (w.Value["jobs"] ?? new Yaml()).Map.Select(job => (w.Key, job.Key, job.Value)));

    private static IReadOnlyList<Yaml> Steps(Yaml job) => job["steps"]?.Items ?? [];

    private static IReadOnlyList<Yaml> CompositeSteps(Yaml action) => action["runs"]?["steps"]?.Items ?? [];

    private static string ActionName(Yaml step) => (step["uses"]?.Text ?? "").Split('@')[0];

    private static Workflows Live()
    {
        var workflows = ReadFiles(Path.Combine(SourceScan.RepoRoot, ".github", "workflows"), SearchOption.TopDirectoryOnly);
        Assert.All(workflows, w => Assert.True(w.Value["jobs"]?.Map.Count > 0, $"{w.Key}: the guard reads no jobs"));
        Assert.Contains("ci-router.yml", workflows.Keys);
        return workflows;
    }

    private static Workflows LiveCompositeActions() =>
        ReadFiles(Path.Combine(SourceScan.RepoRoot, ".github", "actions"), SearchOption.AllDirectories);

    /// <summary>Every .yml and .yaml file (GitHub runs both), by its path under <paramref name="folder"/>.</summary>
    private static Workflows ReadFiles(string folder, SearchOption depth) =>
        Directory.EnumerateFiles(folder, "*", depth)
            .Where(path => Path.GetExtension(path) is ".yml" or ".yaml")
            .ToDictionary(path => Path.GetRelativePath(folder, path).Replace('\\', '/'), path => Yaml.Parse(File.ReadAllText(path), path), StringComparer.Ordinal);

    private sealed record Baseline(IReadOnlyList<string> NotYetMigrated, IReadOnlyList<string> UnpinnedActions);

    private static Baseline ReadBaseline()
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(SourceScan.RepoRoot, BaselinePath)));
        return new Baseline(
            json.RootElement.GetProperty("notYetMigrated").EnumerateObject().Select(p => p.Name).ToList(),
            json.RootElement.GetProperty("unpinnedActions").EnumerateArray().Select(e => e.GetString()!).ToList());
    }

    private static void AssertNone(IEnumerable<string> problems)
    {
        var list = problems.ToList();
        Assert.True(list.Count == 0,
            "Runner policy (see the class summary for the rules and what to do):\n  " + string.Join("\n  ", list));
    }

    // ---- Control fixtures ----------------------------------------------------------------------------------------------

    private static Workflows Files(params (string File, string Text)[] files) =>
        files.ToDictionary(f => f.File, f => Yaml.Parse(f.Text, f.File), StringComparer.Ordinal);

    private static string Job(string runsOn, string jobKeys = "", string action = "actions/checkout@v6", string job = "one") =>
        $"jobs:\n  {job}:\n    runs-on: {runsOn}\n{jobKeys}    steps:\n      - uses: {action}\n";

    private static string Steps(string runsOn, string steps) => $"jobs:\n  one:\n    runs-on: {runsOn}\n    steps:\n{steps}";

    private static Workflows ArtifactFiles(string step, string file = "deploy-x.yml", string jobKeys = "") => Files(
        (file, $"jobs:\n  one:\n    runs-on: ubuntu-latest\n{jobKeys}    steps:\n{step}"),
        ("ci-x.yml", Job("ubuntu-latest") + "  two:\n    runs-on: " + Light + "\n"),
        ("caller.yml", "jobs:\n  call:\n    uses: ./.github/workflows/ci-x.yml\n"),
        ("hosted.yml", Job("ubuntu-latest")));

    /// <summary>
    /// The part of YAML our workflows use: block maps and lists, plain, quoted and block text, one-line flow maps, comments. The
    /// project references no YAML library. Anchors, merges and anything else it cannot read throw, so nothing passes unread.
    /// </summary>
    internal sealed class Yaml
    {
        public string? Text { get; private init; }

        public Dictionary<string, Yaml> Map { get; } = new(StringComparer.Ordinal);

        public List<Yaml> Items { get; } = [];

        public Yaml? this[string key] => Map.GetValueOrDefault(key);

        public static Yaml Parse(string text, string source = "workflow")
        {
            var lines = text.TrimStart('\uFEFF').Replace("\r\n", "\n").Split('\n');
            var at = 0;
            var root = Node(0);
            return Next() < 0 ? root : throw Unreadable();

            // The indent of the next line that is not blank or a comment; -1 at the end.
            int Next()
            {
                while (at < lines.Length && (lines[at].Trim().Length == 0 || lines[at].TrimStart().StartsWith('#')))
                    at++;
                return at < lines.Length ? Indent(lines[at]) : -1;
            }

            Yaml Node(int minimum)
            {
                var node = new Yaml();
                var indent = Next();
                if (indent < minimum)
                    return node;

                if (IsItem(lines[at]))
                {
                    while (Next() == indent && IsItem(lines[at]))
                    {
                        lines[at] = new string(' ', indent + 1) + lines[at][(indent + 1)..];
                        node.Items.Add(Node(indent + 1));
                    }
                }
                else if (Key(lines[at]) is null)
                {
                    node = Value(lines[at++].Trim(), indent - 1);
                }
                else
                {
                    while (Next() == indent && !IsItem(lines[at]))
                    {
                        var (key, value) = Key(lines[at]) ?? throw Unreadable();
                        at++;
                        if (key == "<<" || !node.Map.TryAdd(key, Value(value, indent)))
                            throw Unreadable();
                    }
                }

                return Next() <= indent ? node : throw Unreadable();
            }

            // The value that starts on a line of the given indent, already past that line.
            Yaml Value(string value, int indent)
            {
                if (value.Length == 0 || value.StartsWith('#'))
                    return Next() == indent && IsItem(lines[at]) ? Node(indent) : Node(indent + 1);

                if (Regex.IsMatch(value, @"^[|>][-+0-9]*\s*(#.*)?$"))
                {
                    var start = at;
                    while (at < lines.Length && (lines[at].Trim().Length == 0 || Indent(lines[at]) > indent))
                        at++;
                    return new Yaml { Text = string.Join('\n', lines[start..at]) };
                }

                if (value[0] is '&' or '*' or '!')
                    throw Unreadable();

                if (value[0] is '\'' or '"')
                {
                    var quoted = Regex.Match(value, @"^(?:'((?:[^']|'')*)'|""((?:[^""\\]|\\.)*)"")\s*(?:#.*)?$");
                    return quoted.Success
                        ? new Yaml { Text = quoted.Groups[1].Success ? quoted.Groups[1].Value.Replace("''", "'") : quoted.Groups[2].Value }
                        : throw Unreadable();
                }

                value = Regex.Replace(value, @"\s+#.*$", "");
                while (Next() > indent)
                    value += " " + Regex.Replace(lines[at++].Trim(), @"\s+#.*$", "");
                if (value[0] != '{')
                    return new Yaml { Text = value };

                var map = new Yaml();
                if (!value.EndsWith('}'))
                    throw Unreadable();
                foreach (var pair in value[1..^1].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    var (key, inner) = Key(pair) ?? throw Unreadable();
                    if (inner.Length == 0 || inner[0] is '{' or '[' || !map.Map.TryAdd(key, new Yaml { Text = inner.Trim('\'', '"') }))
                        throw Unreadable();
                }

                return map;
            }

            FormatException Unreadable() =>
                new($"{source}, line {Math.Min(at + 1, lines.Length)}: YAML this guard cannot read; write it as a plain block, or extend the reader");
        }

        private static int Indent(string line) => line.Length - line.TrimStart(' ').Length;

        private static bool IsItem(string line) => Regex.IsMatch(line, @"^ *-(\s|$)");

        private static (string Key, string Value)? Key(string line)
        {
            var match = Regex.Match(line, @"^\s*(?:'([^']+)'|""([^""]+)""|([^\s'""{\[#&*!|>][^#]*?))\s*:(?:\s+(.*?))?\s*$");
            return match.Success
                ? (match.Groups[1].Value + match.Groups[2].Value + match.Groups[3].Value, match.Groups[4].Value)
                : null;
        }
    }
}
