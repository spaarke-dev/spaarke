# Task 024: runner switch and runner policy guard

## Deviations from the POML

- **Wider scope.** All 14 CI workflows that run Linux jobs use the switch, not only the router and its two tiers. Not `ci-standalone-checks.yml`: it builds what `deploy-promote.yml` deploys, so it stays hosted and in the baseline until that build has a workflow of its own.
- **Task 014 waived.** The task ran before 014 (build once per run) was done. 014 changes what the jobs build, not where they run.
- **Cache condition.** The task puts it on each `actions/cache` step. A job that stays on a hosted runner has none (three Windows jobs in `ci-tier1-blocking.yml`): switching its cache off protects nothing and costs paid minutes. The guard enforces both halves.
- **`mcp-conformance` moved to our runners.** It listened on two fixed ports. `run-conformance.sh` now takes port 0: it chooses two free ports when the host starts, and chooses again (at most 5 times) if another process takes one first.
- **Rules beyond (a) to (d):** artifact, cache, containers, and no secret but `GITHUB_TOKEN`.

## Seeding proofs

Each seed was made in a copy of the live files; without a seed all 88 tests pass. Test names start with "Runner policy".

| Rule | Seed | Failing test | Message |
|---|---|---|---|
| (a) | `css-reset-gate.yml` on the literal `spaarke-ci` | `(a)` | `job 'check-reset' has runs-on 'spaarke-ci'; use ...` |
| (a) | a new CI workflow on `ubuntu-latest` | `(a)` | `job 'one' has runs-on 'ubuntu-latest'; use ...` |
| (a) call | a new `deploy-*` workflow calls `ci-tier1-blocking.yml` | `(a)` | `job 'call' calls ..., which can run a job on our runners` |
| (a) container | `container:` on `client-lint` | `(a)` | `has a container or services, and our runners have no Docker` |
| (b) | the expression on `graph-app-role-parity` | `(b)`, also (a), (c), (d) and shrink-only | `has id-token: write, so it needs a literal hosted runs-on` |
| (c) | `secrets: inherit` in `ci-router.yml` | `(c)` | `job 'tier1' has secrets: inherit` |
| (c) named | `env:` with a secret on `client-tests.yml:test` | `(c)` | `job 'test' can run on our runners and reads secrets.SEED` |
| (c) mapping | `secrets:` mapping on the router's `tier2` call | `(c)`, also artifact | `job 'tier2' can run on our runners and reads secrets.SEED` |
| (d) | `actions/checkout@v1` in `client-tests.yml` | `(d)` | `actions/checkout@v1 is not pinned to a commit SHA` |
| artifact, other run | the expression in `ci-standalone-checks.yml` | `(artifact)` | `deploy-promote.yml downloads an artifact of ci-standalone-checks.yml, which can run a job on our runners` |
| artifact, any hosted workflow | `gh run download` in `build-rules-job-image.yml` | `(artifact)` | `the guard cannot tell of which workflow` |
| artifact, composite action | a download of `client-tests.yml` in `quality-alert` | `(artifact)` | `quality-alert/action.yml downloads an artifact of client-tests.yml` |
| artifact, same run | `download-artifact` in `graph-app-role-parity` | `(artifact)` | `downloads an artifact of its own run, in which another job can run on our runners` |
| cache | the condition removed in `client-lint.yml` | `(cache)` | ``has an actions/cache step without `if: vars.CI_SELF_HOSTED != 'true'` `` |
| cache, hosted | the condition on `eval-gate` | `(cache)` | `stays on a hosted runner, so it keeps its cache` |
| shrink-only | `gone.yml: a/b@v1` in the baseline | the baseline and the hosted lists | `is no longer used unpinned; delete it` |

## With the variable unset

Parsed YAML against `4ba4dee2f7`, with `runs-on` and the cache conditions normalised. What differs: the two port settings of `mcp-conformance`, the permissions and the `dep-audit` temp file in `nightly-health.yml`, the pinned actionlint, and master's own later changes. Against the merged master `437893234b` only the first four differ.

## Accepted limits

- The guard reads workflow files and composite actions, not the scripts they call.
- "Holds a credential" means: a hosted workflow, `id-token: write`, an `environment:`, an `azure/login` step or a named secret. A job that only has another write permission does not count.
- `bundle-size` in `nightly-health.yml` stays hosted: its token can write to the repository. `mcp-conformance` got a cap of 30 minutes instead of 15, for hosted runners with 2 vCPU.
- A hosted job without a credential (the alert and report jobs) may download results made on our runners. It reports them and deploys nothing.
- Artifact and secret rules do not follow a value through job outputs.
- A real runner has not run these jobs yet (tasks 032 and 040).
