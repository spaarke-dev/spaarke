# Task Index — ci-self-hosting-r1

> Generated 2026-12-23 by project-pipeline Step 3 (task-create decomposition). Status cells carry a bracketed ASCII token (task-create Step 5). After any status write, run `pwsh scripts/check-task-status-drift.ps1`.
> Spec: `../spec.md` · Design: `../design.md` · Plan: `../plan.md` · Project manual: `../CLAUDE.md`

Numbering: 001–002 Phase 1 decisions and baseline; 010–015 Phase 2 run less; 020–026 Phase 3 private-readiness; 030–034 Phase 4 runner infrastructure; 040–044 Phase 5 cutover and migration; 050–051 Phase 6 operate and hand over; 090 wrap-up.

28 tasks. Tasks 015 and 033 are conditional and may end as cancelled (their gate says when).

## Tasks

| ID | Title | Phase | Status | Dependencies | Group | P-safe | Tier / effort | Rigor | Gate |
|----|-------|-------|--------|--------------|-------|--------|---------------|-------|------|
| 001 | Record owner decisions D1 to D7 | 1 | 🔲 [open] | none | serial | false | sonnet / medium | MINIMAL | startable |
| 002 | Runner-minutes script and baseline | 1 | ✅ [done] | none | A | true | sonnet / high | STANDARD | startable |
| 010 | Move scheduled workflows out of the peak (C5) | 2 | ✅ [done] | none | A | true | sonnet / medium | STANDARD | startable |
| 011 | Start delay from one place, 90 seconds (C4) | 2 | 🔲 [open] | 001, 022 | B | true | sonnet / medium | STANDARD | blocked until D7 is answered in task 001 |
| 012 | Seam namespaces run once per PR run (C2) | 2 | 🔲 [open] | 002 | B | true | sonnet / high | FULL | blocked until 002 is complete |
| 013 | Office namespaces run once per commit (C3) | 2 | 🔲 [open] | 011, 012 | C | true | sonnet / high | FULL | blocked until 011 and 012 are complete |
| 014 | Build once per run (C1) | 2 | 🔲 [open] | 002, 013, 021 | serial | false | opus / high | FULL | blocked until 013 and 021 are complete |
| 015 | Reuse the verdict for an identical tree on master (C6, conditional) | 2 | 🚫 [cancelled] | 001, 002, 024 | D | true | opus / high | FULL | blocked until 002 shows a hit rate above 30% and D7 is answered yes; otherwise cancel this task |
| 020 | Private-readiness inventory and history scan | 3 | 🔄 [wip] | none | A | true | sonnet / high | STANDARD | startable |
| 021 | Secret scanning with gitleaks in three layers | 3 | 🔲 [open] | 010, 020 | B | true | sonnet / high | FULL | blocked until 010 and 020 are complete |
| 022 | Trivy without SARIF upload; artifact retention | 3 | ✅ [done] | none | A | true | sonnet / medium | STANDARD | startable |
| 023 | No deploy secret reaches a CI job | 3 | 🔲 [open] | 001, 011, 020 | C | true | opus / high | FULL | blocked until 001 and 011 are complete |
| 024 | Runner expression in the router tiers and the runner policy guard | 3 | 🔲 [open] | 014, 023 | serial | false | opus / high | FULL | blocked until 014 and 023 are complete |
| 025 | Pin actions by commit SHA in CI workflows | 3 | 🔲 [open] | 024 | D | true | sonnet / medium | STANDARD | blocked until 024 is complete |
| 026 | Production deploy window | 3 | 🔲 [open] | 001, 020 | serial | false | opus / high | FULL | blocked until D4 is answered "A" in task 001 |
| 030 | Runner Bicep module, stack and deploy script | 4 | 🔲 [open] | 001 | C | true | sonnet / high | FULL | blocked until D3 and D5 are answered in task 001 |
| 031 | Runner bootstrap, slot users, job hooks and cleanup | 4 | 🔲 [open] | 030 | D | true | sonnet / high | FULL | blocked until 030 is complete |
| 032 | Benchmark one VM and recommend a size | 4 | 🔲 [open] | 001, 002, 014, 031 | serial | false | sonnet / high | STANDARD | blocked until 031 and 014 are complete and the owner approves the benchmark spend (D3) |
| 033 | Burst VM scaler (conditional on sizing option B) | 4 | 🔲 [open] | 032, 034 | serial | false | opus / high | FULL | blocked until 032 is complete and the owner picks option B; otherwise cancel this task |
| 034 | Runner health check, canary workflow, alerts and budget | 4 | 🔲 [open] | 030 | D | true | sonnet / high | FULL | blocked until 030 is complete |
| 040 | Cutover day: Pro, private, verify, register, canary | 5 | 🔲 [open] | 001, 020, 021, 022, 023, 024, 025, 026, 032, 034 | serial | false | opus / high | FULL | blocked until 020-026 (except a cancelled 015), 032 and 034 are complete and the owner sets the date (D1, D2) |
| 041 | Wave 1: router and both tiers on self-hosted runners | 5 | 🔲 [open] | 040 | serial | false | sonnet / high | STANDARD | blocked until 040 is complete |
| 042 | Wave 2: remaining PR workflows, local build hand-off, rollback drill | 5 | 🔲 [open] | 041 | serial | false | sonnet / high | FULL | blocked until 041 is complete with a clean report |
| 043 | Wave 3: scheduled workflows; reservation recommendation | 5 | 🔲 [open] | 042 | E | true | sonnet / high | STANDARD | blocked until 042 is complete with a clean report |
| 044 | Port Windows CI jobs to Linux where nothing binds them | 5 | 🔲 [open] | 042 | E | true | sonnet / high | FULL | blocked until 042 is complete |
| 050 | Coordinator runbook section and CI documentation | 6 | 🔲 [open] | 034, 041 | serial | false | opus / high | STANDARD | blocked until 041 is complete |
| 051 | Weekly capacity report and tool-drift check | 6 | 🔲 [open] | 002, 034, 043 | serial | false | sonnet / high | STANDARD | blocked until 043 is complete |
| 090 | Project wrap-up | 7 | 🔲 [open] | 002, 010, 011, 012, 013, 014, 015, 020, 021, 022, 023, 024, 025, 026, 030, 031, 032, 033, 034, 040, 041, 042, 043, 044, 050, 051 | serial | false | opus / high | FULL | blocked until every other task is done, cancelled or deferred by the owner |

## Parallel Execution Groups

A group runs as one message with several task-execute invocations, once every dependency of each member is done. Members of a group touch disjoint files. `serial` tasks run alone in the main session.

| Group | Tasks | Prerequisite | Files (disjoint) | Notes |
|-------|-------|--------------|------------------|-------|
| A | 002, 010, 020, 022 | none | 002: `scripts/ci/**`, `report-workflow-health.yml`, one step of `ci-standalone-checks.yml` · 010: cron lines of the nightly workflows · 020: notes only · 022: Trivy jobs in three workflows | 002 and 022 both edit `ci-standalone-checks.yml` (different jobs): merge 022 first, rebase 002. Needs no owner decision |
| B | 011, 012, 021 | 001 (011), 002 (012), 010 + 020 (021), 022 (011) | 011: delay steps in router, standalone, office · 012: `api-seam` filter in Tier 2, shard guard test · 021: gitleaks files, hooks, `secret-scan` job in Tier 1, nightly | 011 and 021 both edit `ci-router.yml` (classify vs adjudication set): merge one, rebase the other |
| C | 013, 023, 030 | 011 + 012 (013), 001 + 011 + 020 (023), 001 (030) | 013: Office shards and legs, shard guard test · 023: `secrets:` blocks, notes, OIDC guide · 030: `infrastructure/bicep/**`, `scripts/ci-runners/Deploy-CiRunners.ps1`, Bicep guard test | 013 and 023 both edit `ci-router.yml` and Tier 2: merge one, rebase the other |
| D | 015, 025, 031, 034 | 024 (015, 025), 030 (031, 034) | 015: router lookup, new script · 025: `uses:` lines in router and tiers · 031: `scripts/ci-runners/**` · 034: new health and canary workflows, alerts Bicep | 025 runs after 015 when 015 is active (same files); 031 and 034 both add a step to `ci-standalone-checks.yml` |
| E | 043, 044 | 042 | 043: scheduled workflows · 044: six Windows job definitions in Tier 1, Tier 2, standalone | both edit the guard baseline file: merge one, rebase the other |

## Parallel Execution Plan

| Order | Tasks | Mode | Goal-eligible | Waits for |
|-------|-------|------|---------------|-----------|
| 1 | 001 | serial, owner in the conversation | no (owner answers) | — |
| 1 | Group A: 002, 010, 020, 022 | parallel | yes | — |
| 2 | Group B: 011, 012, 021 | parallel | yes (011 needs D7) | 001, 002, 010, 020, 022 |
| 3 | Group C: 013, 023, 030 | parallel | 013 and 030 yes; 023 stops at the owner's secret move | Group B, D3, D5 |
| 3 | 026 | serial, main session | no (owner steps, two reviews) | 001 (D4 = A), 020 |
| 4 | 014 | serial | yes | 013, 021 |
| 5 | 024 | serial | yes | 014, 023 |
| 6 | Group D: 015, 025, 031, 034 | parallel | yes (015 PR merge needs the owner) | 024, 030 |
| 7 | 032 | serial, owner approves the spend | no | 031, 014 |
| 8 | 033 | serial, only for option B | no (owner steps) | 032, 034 |
| 9 | 040 | serial, coordinator with the owner | no | 020–026, 032, 034 |
| 10 | 041 | serial, coordinator; three-day gate | no | 040 |
| 11 | 042 | serial; three-day gate | no | 041 |
| 11 | 050 | serial, main session | yes | 034, 041 |
| 12 | Group E: 043, 044 | parallel; seven-night gate for 043 | yes | 042 |
| 13 | 051 | serial | yes | 043 |
| 14 | 090 | serial, main session | no | all |

Critical path: 001 → 011 → 013 → 014 → 024 → 040 → 041 → 042 → 043 → 090. The owner decisions (001) and the elapsed gate periods of Phase 5 set the calendar, not task effort.

## Owner gates

| Decision (design §8) | Blocks |
|---|---|
| D1 GitHub Pro, D2 date private | 040 and everything after it |
| D3 Azure spend | 030 deploy, 032, 033, 040 |
| D4 production approval replacement | 026, 040 |
| D5 persistent runners | 030, 031 |
| D6 Epic for registration | board registration only (001 step 8) |
| D7 start delay 90 s; verdict reuse on master | 011 value, 015 |
