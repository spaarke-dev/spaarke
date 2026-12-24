# CI self-hosting (r1) — design

> **Status**: Draft for owner review · **Date**: 2026-12-23
> **Owner decision (2026-12-23)**: get off GitHub-hosted runners, make the repository private, cut CI turnaround; priority project; include the deploy-coordinator implications.
> **Inputs**: `projects/claude-code-autonomy-r1/notes/ci-self-hosting-research-2026-12.md` (pricing, options, security rules; lands with PR 4537) · `notes/ci-minutes-measurement-2026-12-23.md` (this project's job-level measurement) · `notes/reuse-scan.md`.
> **Nothing in this document has been done.** No Azure resource, repository setting, purchase or runner registration exists. Each is an owner decision (§8).

```xml
<hot-path-declaration>
  <bff>N</bff>
  <spaarkeai>N</spaarkeai>
  <ci-workflows>Y</ci-workflows>
  <skill-directives>Y</skill-directives>
  <root-claude-md>Y</root-claude-md>
</hot-path-declaration>
```

`ci-workflows` = Y: most files under `.github/workflows/` change (`runs-on`, caches, triggers). `skill-directives` = Y: the `ci-cd` skill, `.claude/settings.json` permission rules and the coordinator's runbook change. `root-claude-md` = Y: one row in §17 and one line in §16.

## 0. Summary

| | Today | After this project |
|---|---|---|
| Repository | Public (made public to stop a bill) | Private, on GitHub Pro |
| Linux CI | GitHub-hosted, 4 vCPU per job | Self-hosted runners on Azure VMs in the owner's subscription |
| Windows CI (6 jobs) | GitHub-hosted | GitHub-hosted until ported to Linux (§5) |
| Deploy and publish workflows | GitHub-hosted, OIDC | Unchanged: GitHub-hosted, OIDC, never on a CI runner |
| Production approval | Environment required reviewer + 5-minute timer | An Azure-side deploy window the owner opens (§4.2) |
| Secret scanning | GitHub's free scanning and push protection | gitleaks: pre-commit, blocking CI job, nightly history scan (§4.3) |
| PR turnaround (ready PR, .NET change) | About 26 minutes plus queue (5.5 min start delay + the 20-minute `rest` shard) | Target: 15 minutes or less at the median |
| Rollback | — | One repository variable returns every migrated job to `ubuntu-latest` |

Three findings from the measurement change the starting assumptions:

1. **The load is bursty, not flat.** The week averaged 4,260 runner-minutes a day, but 2026-12-23 alone used 12,500 by 17:40 UTC, and the busiest hour averaged about 24 jobs (first estimate 28 to 31; corrected by `notes/baseline-2026-12.md`) running at once. One ready PR starts about 25 jobs together. A fixed pool of four runners would cut cost and lengthen turnaround. Sizing is therefore decided by a benchmark (§2.6), and the design includes a burst path.
2. **At the measured load, hosted runners on a private repo would cost about $820 a month, not $3,500.** The $3,500 estimate came from the 23,000-minute day in early December, before the draft-PR skip and the move of the test shards to Linux. Self-hosting still wins on a busy month (12,500 minutes a day is about $2,400 a month hosted) and on turnaround, but the owner should know that the saving at today's average is a few hundred dollars a month, not thousands.
3. **About a quarter of the minutes are work done twice or not at all**: sleeping jobs (5.5%), namespaces tested in two jobs of the same run (5 to 10%), and every shard rebuilding the solution. These cuts are worth making first because they also shrink the VM that has to be bought.

## 1. Run less first

### 1.1 Where the minutes go

Measured 2026-12-16 to 2026-12-23 from the Actions API: all 1,447 runs listed, the jobs of every third run read (483 runs, 3,437 jobs), totals scaled by three. Expect about ±15% on the large rows and more on the small ones. Method and full tables: `notes/ci-minutes-measurement-2026-12-23.md`.

| Workflow | Minutes, 7 days | Share |
|---|---|---|
| `ci-router.yml` (Tier 1 + Tier 2) on pull requests | 10,300 | 35% |
| `ci-router.yml` on push to master | 4,760 | 16% |
| `office-addins-tests.yml` | 4,090 | 14% |
| `ci-standalone-checks.yml` | 4,090 | 14% |
| `nightly-health.yml` | 2,350 (corrected; first estimate 3,990) | 7.5% |
| `client-tests.yml`, `mutation-nightly.yml`, `pcf-build-prod-nightly.yml` | 1,720 | 6% |
| All 20 other workflows | 850 | 3% |
| **Total** | **29,800** (4,260 a day) | |

> **Correction, 2026-12-23 (task 002).** The table above is the first estimate, from one run in three. The unsampled measurement in `notes/baseline-2026-12.md` gives 31,276 minutes for the week; `nightly-health.yml` is 2,350 minutes, not 3,990; and with each job placed in the hour it ran, the busiest hour averages 23.5 concurrent jobs. Instantaneous peaks were not measured. The baseline also settles two cuts: the identical-tree hit rate on master is 24.0%, below the 30% bar, so cut C6 is not built (task 015 cancelled, D7's second half moot); and C7 would cover 2 of 95 PR runs that ran shards, so it stays out.

By trigger: pull requests 56%, push to master 24%, schedules 19%. By system: Linux 90%, Windows 10% (2,900 minutes in six job definitions). Deploy workflows were under 0.1%.

The largest single jobs:

| Job | Minutes, 7 days | Average |
|---|---|---|
| Full Unit Tests, six shards (Tier 2; a `fail` verdict blocks since 2026-12-23) | 7,780 | 6 to 20 min each |
| Office server tests, five legs (`office-addins-tests.yml`) | 3,020 | 5 to 7 min each |
| Flake hunt (3 runs × 6 shards) and coverage shards, nightly | 3,930 | 6 to 25 min each |
| BFF Seam Tests (Tier 1, blocking) | 1,390 | 9.9 min |
| Arch Tests (Tier 1, blocking) | 1,270 | 9.0 min |
| Sleeping jobs: `Classify Diff` start delay and two `Start delay` jobs | 1,650 | 3 to 5 min |
| Compose Fidelity, Eval Gate, Tenant Isolation (Windows, Tier 1) | 2,280 | 4 to 7 min |

Cuts already in place since 2026-12-09 and kept: draft PRs skip Tier 1, Tier 2 and the heavy standalone jobs; a 300-second start delay lets a newer push cancel a run cheaply; test shards run on Linux; master pushes run only unit tests from Tier 2; superseded PR runs are cancelled by concurrency group.

### 1.2 Proposed cuts

A cut is accepted only if every required check (`Router`, `Client lint`) still decides on the same evidence it decides on today. Root `CLAUDE.md` §6 forbids weakening a test or a CI check; none of these removes a test from the commit it guards.

| # | Cut | Why no gate is weakened | Estimated effect |
|---|---|---|---|
| C1 | **Build once per run.** One job restores and builds the solution and uploads the output; the six shards, Arch Tests, Seam Tests and the Office legs download it and run `--no-build`. On a self-hosted VM the hand-off is a local directory, not an artifact upload. | Same binaries, same tests. Today each of about 14 jobs builds the same commit again. | To be measured from step timings (task 002). The shard comment in `ci-tier2-advisory.yml` puts setup at about 4.5 minutes per shard: of the order of 3,000 to 5,000 minutes a week, and 3 to 4 minutes off every test job. |
| C2 | **Stop testing the seam namespaces twice in one run.** `bff-seam-tests` (Tier 1, blocking) and the `api-seam` shard (Tier 2) both run them on every PR and master push. Remove them from the PR and push shard; keep them in the nightly matrix. | The blocking job is the stronger gate and stays. `TestShardFilterSyncGuardTests` is updated to assert the new rule: every namespace runs in exactly one PR job and in the nightly. | Up to 1,650 minutes a week. |
| C3 | **Stop testing the Office namespaces twice.** When `office-addins-tests.yml` runs its five server legs on a commit, the router's `api-office` and `office-version-save` shards cover the same namespaces. Run them in one place per commit. | Each test still runs once on each commit that today runs it. A guard test asserts the union of the two filters is the whole namespace. | Up to 1,500 minutes a week. |
| C4 | **Take sleeping jobs off the heavy runners and shorten the delay.** The start delay exists to save billed minutes. On self-hosted runners it costs a runner slot, not money, so it runs on a pool of light slots (§2.2), and drops from 300 seconds to 90. | The delay is not a check. | 5.5% of minutes leave the heavy pool; 3.5 minutes off every PR run. |
| C5 | **Move the nightlies out of the peak.** `nightly-health` starts at 06:00 UTC, the busiest hour of the week (9.8 jobs on average, against 0 to 1 at 10:00 to 11:00 UTC). Start nightlies at 09:30 UTC. | Same jobs, same day. | Lowers the peak the VM is sized for by about a third. No minutes saved. |
| C6 | **Reuse a verdict for an identical tree on master.** When a PR merges and master had not moved since its last green run, the merge commit's tree equals the tree that run tested. The master run then records that verdict instead of repeating Tier 1 and the shards. | Identical tree, identical inputs: the tests would produce the same result. If the tree differs at all, everything runs as today. | Master pushes are 24% of all minutes. The hit rate is unknown with about 30 sessions merging; task 002 measures it over the last 200 merges, and the cut is built only if it is above 30%. |
| C7 | **Affected shards only.** Run a shard only when the diff can reach its tests. | **Not proposed as a general rule.** The trigger `dotnet_tests` is broad on purpose (tests read `scripts/**`, `config/**`, Bicep), and a wrong map would let a failure through to master. In scope only for diffs that touch no file under `src/server/**`, `tests/**` or the build props, and only with a guard test that proves the read-set of each shard. Task 002 measures how many runs that is; below 10% the cut is dropped. | Unknown; possibly small. |

Not proposed: skipping Tier 1 on master, making any blocking job advisory, or lowering the three-run flake hunt. On self-hosted runners the nightlies run in idle hours on a VM that is already paid for.

"Full unit suite only when a PR is ready" is already true (drafts skip it). "Cancelled superseded runs" is already true; cancelled runs were 9% of minutes this week, down from half on 2026-12-08.

### 1.3 Order

C4 and C5 are one-line changes and go first. C2 and C3 need guard-test changes. C1 is the largest and is designed with the runner layout (§2.4), because the hand-off differs between hosted and self-hosted. All of §1 has value even if the migration stops: on hosted runners it lowers the bill.

## 2. Runner architecture on Azure

### 2.1 Constraints

- The repository belongs to a personal account. Runners register at repository level; there are no runner groups and no organization-level autoscaling features.
- GitHub Actions stays the engine. No workflow is rewritten for another CI system.
- Infrastructure is Bicep under `infrastructure/bicep/`, deployed with the repo's existing what-if pattern (`scripts/Deploy-RedisCache.ps1`).
- CI machines hold no Azure identity and no deploy secret (§3).

### 2.2 Shape

One resource group, `rg-spaarke-ci-runners`, in the development subscription, East US:

| Part | Choice | Reason |
|---|---|---|
| Base VM | One `Standard_D16ads_v5` (16 vCPU, 64 GiB, 600 GiB local temp disk, presented as SCSI), Ubuntu 24.04 LTS, 1-year reservation once the benchmark confirms the size | The research note's recommendation. The local disk is where builds and caches live. Ubuntu 24.04 is what `ubuntu-latest` runs, so tool drift is smallest. |
| Heavy slots | Runner services labelled `spaarke-ci`, each its own Unix user and work directory. Count set by the benchmark; start at 6. | Test shards are CPU-bound. A hosted runner gives 4 vCPU; 6 slots on 16 vCPU overcommit by half, which the benchmark must show is faster than hosted, not slower. |
| Light slots | 8 runner services labelled `spaarke-ci-light` on the same VM | For jobs that sleep, classify, lint a few files or aggregate results. They use almost no CPU, and a PR starts about ten of them. Without this pool they would hold heavy slots. |
| Burst | A second VM of the same image, registered in advance, deallocated when idle and started when jobs queue. Decided after the benchmark: see §2.6. | The busiest hour averages about 24 concurrent hosted jobs. |
| Network | Own VNet and subnet; NSG denies all inbound; outbound through a Standard public IP on the NIC | A NAT gateway (about $33 a month plus data) buys nothing for one or two VMs. No inbound port is open; administration is `az vm run-command` and Bastion Developer (free tier). |
| Disk | 128 GiB Premium SSD for the OS; work directories, NuGet and npm caches on the local temp disk | The local disk is free with the VM and fast. It is wiped on deallocation, which is acceptable: caches refill in one run. |
| Windows | None in r1 | §5. |

New module `infrastructure/bicep/modules/ci-runner-vm.bicep` and stack `infrastructure/bicep/stacks/ci-runners.bicep`. The existing `modules/vnet.bicep` is built for the app's Redis and private-endpoint subnets and is not reused; the runner network is a separate, smaller VNet so that CI machines have no route to application resources.

### 2.3 Persistent or ephemeral

GitHub's guidance prefers ephemeral, just-in-time runners on fresh machines, because a persistent runner lets one job leave state for the next. This design chooses **persistent runners with enforced hygiene**, and says so plainly because it departs from that preference:

| | Persistent (chosen) | Ephemeral VM per job |
|---|---|---|
| Warm NuGet, npm and build caches | Yes: the main source of speed-up | No, unless a custom image is rebuilt often |
| Start latency | None | 1 to 3 minutes per job; a PR starts 25 jobs |
| Autoscaling machinery | None for the base VM | A scaler holding a credential that can register runners |
| Job-to-job contamination | Possible; mitigated below | None |

Why the trade is acceptable here: the repository will be private with one owner, no forks and no outside contributors, so every job runs code the owner's sessions wrote. The realistic failure is an accident (a leftover process, a dirty workspace, a full disk), not an attacker. The mitigations are mechanical, not prose (root `CLAUDE.md` §16):

- Each slot runs as its own non-root user without sudo. A job-started hook (`ACTIONS_RUNNER_HOOK_JOB_STARTED`) kills every process of that user, deletes the workspace and temp directory, and fails the job if less than 15% of the disk is free. A job-completed hook does the same cleanup.
- `MSBUILDDISABLENODEREUSE=1`, `DOTNET_CLI_USE_MSBUILD_SERVER=0` and `UseSharedCompilation=false` are set machine-wide, so no build server outlives a job.
- The VM is rebuilt from Bicep and cloud-init every week in the 10:00 to 11:00 UTC trough. Nothing on it is hand-configured, so re-imaging is the standard cure for anything odd (§6).
- No secret reaches a CI job (§3), so there is nothing on the machine worth leaving a trap for. The one exception would be a build that is later deployed, so no deployable artifact comes from a run with a self-hosted job (task 024).

Revisit this choice, and move to ephemeral runners, on the day anyone other than the owner can push a branch.

### 2.4 Toolchain, caches and "build once"

- **Toolchain** comes from the repo's own pins, read by the bootstrap script: `global.json` (SDK 10.0.100, roll-forward latest feature), `.nvmrc` (Node 20, plus 22 for the one job that asks for it), PowerShell 7 with the Pester versions the workflows install, Python 3. `DOTNET_INSTALL_DIR` and `RUNNER_TOOL_CACHE` point at a shared read-only directory, so `setup-dotnet` and `setup-node` find the version and return in a second. A weekly drift check compares the VM's tool versions with the current `ubuntu-latest` image manifest and with the repo pins, and opens a `quality-alert` issue on a difference.
- **Package caches**: one shared NuGet global-packages folder (NuGet supports concurrent use) and one npm cache per slot. The 18 `actions/cache` steps are skipped on self-hosted runners by the same variable that selects the runner, because uploading a cache to GitHub from a machine that already has it is slower than not caching, and the repository's 10 GB cache allowance is full today (10.85 GB in 15 caches).
- **Build once (C1)**: the build job writes the build output to `/mnt/ci-build/<run-id>-<attempt>/`; test jobs of the same run copy it. A job on the burst VM, or on a hosted runner after rollback, finds no directory and falls back to the artifact the build job also uploads. The job-started hook deletes build directories older than six hours.
- **Docker** is installed for the two image-build workflows' pull-request legs, which may move later; their push legs sign in to Azure and stay hosted (§3).

### 2.5 Patching, images and disk

Security updates install daily with unattended-upgrades; the runner application does not update itself, because it is owned by root so that a job cannot change it; the weekly rebuild installs the current version, and the health check warns when it falls behind (task 034). The weekly rebuild picks up everything else. There is no custom image gallery in r1: cloud-init builds a VM in about ten minutes, which is fine for a weekly rebuild and for a burst VM that is deallocated, not deleted. A gallery image is added only if the burst VM's start time proves too slow.

### 2.6 Benchmark, then size

The benchmark needs no runner registration, so it can run while the repository is still public: deploy one PAYG D16ads_v5, clone the repository, and time the real commands (restore, build, each of the six shard filters, Arch Tests, the Office legs, client lint) alone and at 4, 6 and 8 in parallel. It answers three questions:

1. How much faster than a hosted 4-vCPU runner is one job? (The research note measured no speed-up factor.)
2. How many heavy slots can 16 vCPU carry before a shard is slower than hosted?
3. What does one ready PR's full fan-out take, wall-clock, with the §1 cuts applied?

Sizing rule: over the measured week's hourly load, the 90th-percentile hour must queue for no more than two minutes at the median and the Router must finish no later than it does today. From the benchmark the owner picks one of:

| Option | Monthly cost (list, East US; the research note's figures) | When it fits |
|---|---|---|
| A. One reserved D16ads_v5 | About $355 + $38 disk + $4 IP ≈ **$400** | The benchmark shows a 2× or better speed-up and the §1 cuts land |
| B. A + a second D16ads_v5, PAYG, started on queue and deallocated when idle | A + about $0.82 an hour while running; at 150 hours a month ≈ **$520** | Expected case: the base VM carries the day, the burst VM carries the two or three peak hours |
| C. One reserved D32ads_v5 | About **$750** | Bursts prove too frequent for start-on-queue to keep up |
| D. A + Spot scale set of ephemeral runners | About $400 + Spot | Rejected for r1: an eviction fails the running job, and the scaler must hold a credential that can register runners |

Add the hosted remainder while the repository is private: Windows jobs and deploys, about 12,500 Windows minutes a month ≈ $125 less the $18 included with Pro, until the Windows jobs are ported (§5). Add GitHub Pro at $4. **Expected total for option B: about $650 a month**, against about $820 hosted at this week's average and about $2,400 at the rate of this week's busiest day.

Starting the burst VM needs something that can call `az vm start` and `deallocate`. It must not run on a CI machine (§3). The design is a timer-triggered Azure Function in the same resource group with a managed identity whose only rights are start and deallocate on the burst VM, reading the queue length from the GitHub API with a read-only fine-grained token kept in Key Vault. This is the one new always-on component; it is built only if the owner picks option B.

## 3. Security

| Rule | How it is enforced |
|---|---|
| A self-hosted runner never serves a public repository. | Order of operations (§5): the runner is registered only after the repository is private. The health check (§6.5) reads the repository's visibility every 15 minutes; if it is ever `public` while a runner is registered, it opens a `quality-alert` issue, and the runbook's first step is to remove the runners. A guard cannot block the visibility switch itself: that is a repository setting only the owner changes. |
| CI runners hold no Azure identity. | The Bicep module declares `identity: none`; an ArchTest in the existing Bicep guard family fails if `ci-runner-vm.bicep` gains an identity or a role assignment. As defence in depth, a firewall rule on the VM blocks the instance metadata endpoint for the runner users. |
| Deploy and publish jobs never run on a CI runner. | They keep `runs-on: ubuntu-latest` (or `windows-latest`) as a literal. A source-scan guard over `.github/workflows/*.yml` fails if a job that has `id-token: write`, an `environment:` key or an `azure/login` step uses the runner variable. Hosted deploy minutes are negligible (under 0.1% of this week's load). |
| No deploy secret reaches a CI job. | Today eleven repository-level secrets exist and `ci-router.yml` passes them all to both tiers with `secrets: inherit`. Before the first runner is attached: move the deploy secrets (`AZURE_*`, both Static Web Apps tokens, `*_APP_NAME`, `GH_TOKEN_PROJECT`) to the environments that use them (environment secrets remain available on Pro for a private repository), and replace `secrets: inherit` with an explicit, empty or minimal list. The same guard fails on `secrets: inherit` in a workflow that uses the runner variable. |
| Only expected Azure sign-ins are trusted. | The trusted OIDC subjects today are `ref:refs/heads/master` and three `environment:*` subjects, on one app that holds Contributor on the subscription. Going private does not change subject claims. §4.2 narrows the production subject. No `pull_request` subject is ever added (already a rule in `docs/guides/GITHUB-ACTIONS-AZURE-OIDC-SETUP.md`). |
| Fork pull requests cannot run workflows with secrets or write tokens. | Already the default; a private repository on a personal account has no forks unless the owner invites a collaborator. Recorded as a setting the coordinator verifies monthly. |
| Third-party actions cannot change under us. | Every action used by a job that runs on a self-hosted runner is pinned to a commit SHA, checked by the same guard with a ratchet baseline. Today all are pinned to tags only. |
| No secret is committed. | Runner registration tokens are typed by the owner into `az vm run-command` at registration time; they expire after an hour and are never written to a file in the repository or a Bicep parameter. |

The guard is one source-scan test class (working name `WorkflowRunnerPolicyGuardTests`) beside the existing workflow-scanning ArchTests, with must-fire and must-not-fire cases and a ratchet baseline for SHA pinning.

## 4. Going private

### 4.1 What changes, checked against GitHub's documentation on 2026-12-23

| Feature | Private repository on GitHub Pro | Consequence |
|---|---|---|
| Rulesets (`master: require CI Router`: required checks `Router` and `Client lint (type-aware ratchet)`) | Kept on Pro; lost on Free | **Buy Pro before the switch.** The documentation page read on 2026-12-23 did not state the Pro case in one sentence, so the first step after the switch is to confirm the ruleset is still `active` and that a PR with a failing Router cannot merge. If it can, switch back to public at once. |
| Environment required reviewers and wait timer (`production`: 1 reviewer + 5 minutes; `external-spa-prod`: 1 reviewer) | **Not available** below Enterprise | §4.2 |
| Environment deployment-branch rules and environment secrets | Kept on Pro | The `production`, `external-spa-prod` and `staging` branch rules stay. |
| Secret scanning and push protection (both on today) | **Not available**, and cannot be bought on a personal account | §4.3 |
| Code scanning (SARIF upload) | Not available | Three Trivy steps call `github/codeql-action/upload-sarif` and will fail. Replace with a run artifact plus a failing exit code on HIGH findings, which is what blocks today. |
| Hosted runner size | 2 vCPU / 8 GB instead of 4 / 16 | Jobs left hosted get slower; another reason to port the Windows jobs. |
| Actions storage (artifacts, caches) | Counted against the plan's allowance | 23 artifact uploads already set a retention; task 022 measures the stored size and shortens retention where needed. |
| Self-hosted runner minutes | No charge today. A charge announced for 2026-03-01 was postponed with no date (research note). | Budget risk R6. |

History does not become private retroactively: the repository has been public since early December, has no forks and no stars, but any clone taken in that time keeps what it has. A full-history secret scan before the switch (§4.3) tells the owner whether anything needs rotating regardless of visibility.

### 4.2 Replacing the production approval gate

What is lost: before a job with `environment: production` starts, GitHub waits for the owner to click Approve and then five minutes more. After the switch, any workflow dispatch on master that names the environment would start at once and sign in to Azure with the `environment:production` subject.

Requirement: a production deploy cannot change production unless the owner has taken a deliberate action, outside the workflow, for that deploy. A check inside the workflow file is not enough, because a workflow file can be edited.

| Option | How it works | Strength | Cost |
|---|---|---|---|
| **A. Azure-side deploy window (recommended)** | A separate app registration, trusted only for `environment:production` (and one for `external-spa-prod`), holds **no standing role** on production. The owner runs `scripts/deploy/Open-ProdDeployWindow.ps1`, which shows the commit and workflow to be deployed, waits five minutes, grants the role on the production resource group, holds it while the deploy runs and removes it when the script ends or after 60 minutes. Without an open window the workflow signs in and is refused by Azure. | Enforced by Azure RBAC, outside GitHub and outside the workflow file. Independent of the GitHub plan. | One script, two app registrations, one permission rule; a daily check that no window was left open. |
| B. Approval by issue comment (an approval action in the first job) | The workflow opens an issue and waits for an `approve` comment. | Weak: it lives in the workflow file, and every session acts as the owner's GitHub account, so a session can approve itself. | Low |
| C. Move the repository to an organization on GitHub Enterprise Cloud | Required reviewers, wait timers, purchasable secret scanning, merge queue and runner groups all return as native features. | Strongest, and removes three things this project otherwise builds (this gate, §4.3's scanner, C6). | About $21 a user a month, plus Secret Protection at about $19. Changes the repository's owner: URLs, every OIDC subject, the project board and the sessions' remotes change unless the personal account can be converted in place. Not researched in depth; contradicts the stated constraint (personal account). |

Recommendation: **A**, built and proven on a non-production target before the repository goes private. Option C is put to the owner as a decision (§8, D4) because it is a product-level choice only the owner can make; if the owner wants it, a short research task settles the conversion path before the rest of step 1 in §5.2.

With option A the session-side controls stay as they are: `.claude/settings.json` already makes a human confirm `Deploy-Release.ps1` and `Provision-Customer.ps1`; the window script is added to that `ask` list, so a session cannot open a window without the owner's click in the app.

The Static Web Apps production token (`AZURE_STATIC_WEB_APPS_API_TOKEN`) is a long-lived secret, not OIDC. It moves out of GitHub into Key Vault, readable only by the `external-spa-prod` deploy identity, so the same window governs it.

### 4.3 Replacing secret scanning

| Layer | Mechanism | Replaces |
|---|---|---|
| Before commit | gitleaks on staged changes in the existing `.husky/pre-commit`; on the pushed range in `.husky/pre-push` | Push protection, partly: it runs on the developer's machine and can be skipped with `--no-verify`, which repo rules already forbid without the owner's request |
| On every PR | A blocking Tier 1 job, part of `Router`: gitleaks over the PR's commit range, with a reviewed allow-list file | Secret scanning alerts on new commits |
| Nightly | gitleaks over the full history, reporting through the existing `quality-alert` action | Historical scanning |
| Once, before the switch | Full-history scan; export of GitHub's current secret-scanning alerts (they are not readable after the switch); every true finding rotated | — |

What is not replaced: GitHub's partner program, which revokes some providers' tokens automatically, and server-side blocking of a push. In a private repository a pushed secret is exposed to the owner's own sessions only, so detection on the PR plus rotation is the accepted level. The repository has no secret scanner of its own today (reuse scan: none found in `.husky/`, `scripts/`, workflows or hooks).

### 4.4 Other effects to check before the switch

- Anything that reads the repository anonymously (raw file URLs, release downloads, badges). A first search found none in source; task 020 repeats it over docs, manifests and deployed configuration.
- The `devops-*` skills and the project board use the owner's token and are unaffected.
- Dependabot security updates are already off.

## 5. Migration order and rollback

### 5.1 One variable

Every migrated job reads its runner from one repository variable:

```yaml
runs-on: ${{ vars.CI_SELF_HOSTED == 'true' && 'spaarke-ci' || 'ubuntu-latest' }}        # heavy
runs-on: ${{ vars.CI_SELF_HOSTED == 'true' && 'spaarke-ci-light' || 'ubuntu-latest' }}  # light
```

Unset or any value but `true` means hosted. Setting `CI_SELF_HOSTED` to `false` returns every migrated workflow to `ubuntu-latest` for all new runs, with no commit. Jobs already queued for a self-hosted label stay queued; the runbook cancels and re-runs them (§6.3). The same variable switches the cache steps (§2.4). The guard in §3 fails on any `runs-on` in a CI workflow that is neither this expression nor on an allow-list of literal hosted labels (deploy, publish, Windows).

The expression can be merged while the repository is public and hosted: with the variable unset it changes nothing. That lets the mechanical edit land early and separately from the cutover.

### 5.2 Order

| Step | What | Gate to pass before the next step |
|---|---|---|
| 0 | Owner decisions D1 to D6 (§8). Run-less cuts C4, C5, C2, C3 (hosted, independent). | Router green on master for a day |
| 1 | Private-readiness on the public repo: gitleaks layers, SARIF replacement, secrets moved to environments, `secrets: inherit` removed, runner expression and guard merged (variable unset), production window built and proven on a non-production target. | Full-history secret scan clean or rotated; a production-window dry run refused without a window and accepted with one |
| 2 | Bicep, bootstrap, hooks. Benchmark VM (owner approves the spend). Sizing decision. | Benchmark report; owner picks A, B or C |
| 3 | **Cutover day** (owner): buy Pro → make the repository private → confirm the ruleset blocks a red PR → narrow the production OIDC trust to the new identities → register the runners → run the canary workflow (a manual workflow that runs one job on each label and prints tool versions). | Canary green; ruleset verified |
| 4 | Wave 1: set `CI_SELF_HOSTED=true`. Because every migrated workflow reads the same variable, waves are controlled by which workflows carry the expression: `ci-router.yml` and both tiers first. | Three days: no runner-caused Router failure; median PR Router time no worse than hosted |
| 5 | Wave 2: `ci-standalone-checks.yml`, `office-addins-tests.yml`, `client-lint.yml` and the small PR workflows. Build-once (C1) switches to the local hand-off. | Three days as above |
| 6 | Wave 3: `nightly-health`, `client-tests`, `mutation-nightly`, `pcf-build-prod-nightly`, the remaining scheduled workflows. Reserve the VM. | One week of nightlies |
| 7 | Windows: port the six Windows job definitions that have no Windows-only dependency to Linux (the unit-test shards made the same move on 2026-12-09). Whatever truly needs Windows stays hosted; a Windows runner VM costs more than the roughly $107 a month those minutes cost. | — |
| Never | Deploy and publish workflows stay GitHub-hosted. | |

The nine Windows job definitions: four Tier 1 gates (Eval Gate, Tenant Isolation, Naming Conformance, Compose Fidelity), Plugin Size, Agent guard tests, `adr-audit`, and two deploy jobs in `deploy-spaarke-ai.yml`, of which one documents a hard-coded Windows `az.cmd` path. The two deploy jobs and `adr-audit` (weekly, small) stay as they are.

### 5.3 Rollback levels

| Level | Action | Who | Effect |
|---|---|---|---|
| 1 | Set `CI_SELF_HOSTED=false`; cancel and re-run queued runs | Coordinator, on its own decision | All CI on hosted 2-vCPU runners within a minute; billed minutes return (about $28 a day at the week's average) |
| 2 | Level 1, then deallocate the VMs | Coordinator; tells the owner | Azure compute cost stops; nothing is deleted |
| 3 | Make the repository public again | Owner only | Restores free hosted minutes, native reviewers and secret scanning. **Runners must be removed first** (§3). |

## 6. Deploy coordinator: what it owns once CI is self-hosted

Written to be taken over by `docs/procedures/release-coordination.md` as a section, and by `projects/release-coordinator/CLAUDE.md` as standing rules. The coordinator already owns CI oversight (item 3 of "What it owns"); this adds the machines.

### 6.1 Ownership

| Area | The coordinator owns | The owner keeps |
|---|---|---|
| Runner health | Knowing, at any time, whether each runner is online, idle or stuck, and acting on it | — |
| Capacity | The weekly numbers (§6.5) and the recommendation to add, shrink or reserve | Any change that alters monthly spend: VM size, a reservation, a second VM |
| Fallback | Flipping `CI_SELF_HOSTED` either way | — |
| Machines | Restart, clean, and re-image from Bicep (§6.3) | Creating or deleting the resource group; anything in Bicep that adds an identity, a role or an inbound rule |
| Registration | Removing a runner registration | Adding one (it needs a token from repository settings) until a narrower mechanism exists |
| Deploy separation | Refusing to run or approve any deploy from a CI runner; keeping the guard green | The production deploy window (§4.2): only the owner opens it |
| Repository settings | Monthly read-back of visibility, ruleset, environment branch rules, secrets list, fork settings | Every change to them |

Other sessions do none of this. A session that sees a stuck or failing runner tells the coordinator; it does not restart, re-run on a different label or edit `runs-on`.

### 6.2 Deploys and CI stay apart

- Deploy and publish workflows run on GitHub-hosted runners. The coordinator never moves one to a self-hosted label, and the guard (§3) fails a PR that tries.
- The coordinator deploys to dev on its own decision, as its runbook says today. For production it prepares the deploy (commit, workflow, inputs), then asks the owner to open the window; it cannot open one itself (`permissions.ask`).
- No Azure credential is ever placed on a CI machine "to make a job work". A CI job that needs Azure is a design question for the owner.

### 6.3 Runbook: stuck or dirty runner

| Symptom | First action | If that fails |
|---|---|---|
| Jobs queued more than 10 minutes while runners show idle or offline | `systemctl restart` the runner services through `az vm run-command` | Level 1 fallback (§5.3), then re-image |
| A job fails in checkout, SDK setup or restore, or with "no space left", "address already in use", or a leftover-process error | Re-run the job once. If it passes, record the slot and symptom in `lessons.md`. | Run the cleanup script on that slot (kills its user's processes, clears its work directory and caches). A second occurrence on the same slot in a day: re-image. |
| Tests fail on the runner and pass on a hosted re-run of the same commit | Treat as a runner defect, not a flaky test: Level 1 fallback for that workflow's next run, open an issue with both run links | Re-image; if it recurs after a clean image, it is a tool-drift defect to fix in the bootstrap script |
| Disk above 85% | Cleanup script, all slots | Re-image |
| Runner online but the repository is public | Remove every runner registration immediately, then tell the owner | — |
| Burst VM does not start, or does not stop | Start or deallocate it by hand | Disable the scaler function; tell the owner (spend) |

Re-imaging is `scripts/ci-runners/Redeploy-CiRunner.ps1` (Bicep what-if, then deploy, then bootstrap); the runner keeps its registration only if the credentials directory is preserved, so the script backs it up to the OS disk and restores it. A re-image during working hours is preceded by Level 1 fallback so no PR waits.

Who may do what: the coordinator may restart, clean and re-image without asking, and may flip the variable. It asks the owner before anything that changes spend, deletes a resource, changes the network or identity of a machine, or touches a repository setting. No other session may do any of it.

### 6.4 Changes to the runner image

A change to the bootstrap script or the Bicep is a normal PR. The coordinator applies it at the next weekly rebuild, or sooner by re-imaging the burst VM first as a canary. Tool versions follow the repo pins; a session that bumps `global.json` or `.nvmrc` tells the coordinator in the PR, and the drift check (§2.4) catches it if not.

### 6.5 What it monitors

| Signal | Source | Threshold | Action |
|---|---|---|---|
| Runner online and busy state | GitHub API, every 15 minutes, by a small scheduled workflow on a hosted runner (about 50 hosted minutes a day) | A runner offline for two checks | `quality-alert` issue; runbook |
| Repository visibility with a runner registered | Same workflow | `public` | Alert; remove runners |
| Queue time | Same workflow | Median above 2 minutes or p90 above 10 over a day | Capacity note to the owner |
| VM heartbeat | Azure Monitor alert in the runner Bicep (pattern: `infrastructure/bicep/alerts.bicep`) | No heartbeat for 10 minutes | Runbook |
| Disk | `runner-disk.yml`, an hourly job on the runner; `runner-health.yml` reads its result (no VM identity needed) | Above 85% on `/` or `/mnt`, or no fresh result in 3 hours | Runbook |
| Runner-minutes by workflow and job, hosted and self-hosted | The measurement script from this project, run weekly inside `report-workflow-health.yml` | Hosted minutes above the included allowance; any job's average up 50% week on week | Report in the weekly CI health issue |
| Router duration on ready PRs | Same report | Median above the target (15 minutes) | Investigate before adding capacity |
| Production deploy window left open | Daily read of role assignments on the production resource group | Any assignment to a deploy identity older than 2 hours | Tell the owner at once |
| Azure cost of `rg-spaarke-ci-runners` | Cost Management budget with an alert at the agreed monthly figure | 80% and 100% | Tell the owner |
| Tool drift | Weekly drift check (§2.4) | Any difference | PR to the bootstrap script |

## 7. Risks

| # | Risk | Mitigation |
|---|---|---|
| R1 | Tests that pass on hosted runners fail on a shared machine (ports, temp paths, timing under load, tests that assume a clean home directory) | The benchmark runs every shard in parallel before cutover; per-slot users and directories; Level 1 fallback; three-day gate per wave |
| R2 | One VM is a single point of failure for all CI | The variable returns CI to hosted in a minute; the burst VM is a second machine of the same image |
| R3 | The ruleset is not enforced on Pro after the switch | Verified as the first step after the switch; switch back if not |
| R4 | The peak outruns the pool and turnaround gets worse, not better | Sizing rule in §2.6; C5 moves nightlies out of the peak; the weekly report watches queue time |
| R5 | A session works around a red or slow runner by editing `runs-on` | The guard fails the PR; the coordinator rule in §6.1 |
| R6 | GitHub starts charging for self-hosted minutes ($0.002 a minute was announced, then postponed) | At 130,000 minutes a month that is about $260. Still below hosted; the run-less cuts reduce it. |
| R7 | The production window script is the only thing between a dispatch and production, and it is new | Proven on a non-production resource group first; the daily open-window check; the existing `ask` rules |
| R8 | Many active projects edit `.github/workflows/**` (most rows in `projects/INDEX.md` declare it) | The `runs-on` edit is mechanical and lands in one PR early; the coordinator sequences it; the guard keeps later PRs consistent |

## 8. Decisions only the owner can make

| # | Decision | Recommendation | Blocks |
|---|---|---|---|
| D1 | Buy GitHub Pro for the `spaarke-dev` account ($4 a month) | Yes, on cutover day | Cutover |
| D2 | The date the repository goes private | After the gates of step 1 in §5.2 pass; a weekday morning with the coordinator present | Cutover |
| D3 | Azure spend: a benchmark VM for about a week (about $150), then option A, B or C in §2.6 (about $400 to $750 a month) | B, confirmed by the benchmark | Steps 2 and 3 of §5.2 |
| D4 | Production approval replacement: A (Azure-side window), or C (organization on Enterprise Cloud, which also changes D1 and §4.3) | A | Step 1 of §5.2 |
| D5 | Persistent runners with weekly re-image (§2.3), against GitHub's preference for ephemeral | Accept for a single-owner private repository | Step 2 of §5.2 |
| D6 | Epic for the project's GitHub registration (`/project-pipeline` Step 4.2 needs one; #429 "DEVOPS & CODE QUALITY" is the likely one) | #429 | Registration, and therefore task execution |
| D7 | Whether the 90-second start delay (C4) and the verdict reuse on master (C6) are acceptable changes to rules the owner set on 2026-12-09 and 2026-08-27 | Yes to C4; C6 only if the measured hit rate is above 30% | Tasks 011 and 015 |
