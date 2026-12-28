# Deferred work and issues found — ci-self-hosting-r1

Each row has a GitHub issue. Add rows with `/project-defer-issue-tracking`.

| Date | Found by | Issue | What | Failure scenario |
|---|---|---|---|---|
| 2026-12-23 | task 022 | spaarke-dev/spaarke#4552 | The provisioning sidecar's Trivy gate fails on a fixable finding of any severity: with SARIF output, trivy-action v0.36.0 drops the severity filter unless `limit-severities-for-sarif` is set | A fixable LOW CVE in the base image blocks the sidecar image publish |
| 2026-12-23 | task 002 | spaarke-dev/spaarke#4553 | `report-workflow-health.yml` success table: `--limit 200` truncates busy workflows; `\|\| echo '[]'` shows an API failure as zero runs | The weekly report shows a wrong success rate for `ci-router`, or zero runs after a failed call |
| 2026-12-23 | PR 4545 CI | spaarke-dev/spaarke#4557 | The sidecar image scan is red: fixable HIGH CVEs in base-image `pcre2` and `zstd-libs`, and a MEDIUM in PowerShell's bundled `System.Net.Http.WinHttpHandler` (blocking only because of #4552) | The sidecar image cannot be built green or published; `Build, Trivy scan, push` is red on any PR that touches the sidecar paths, including this project's |
## Reported to the owner, not filed

- 2026-12-23, task 010: the desktop scheduled task `quality-alert-triage` runs at about 05:00 local, which is now before the nightlies report (09:40 to 11:00 UTC), so a red nightly waits about a day for triage. The owner moves that task to 08:00 Eastern or later; it is not in the repository.
- 2026-12-23, task 020: findings that concern credentials and configuration are in the owner's private note, not in this file.
