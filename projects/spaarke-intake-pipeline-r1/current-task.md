# Current Task State — spaarke-intake-pipeline-r1

> **Last Updated**: 2026-12-02 (PR #3518 MERGED to master as `72de61b36f`, 02:59Z; not on dev)
> **Phase**: Phase 1. Done: 001–007, 009–017 (015 as 015a + 015b), 019, 020, 023, 024, 025. 018 🔄 (only claim/approve live check left). 008 🔄 (BFF steps after master merge). Next open: the doors 021/022 (after the owner questions).

## Quick Recovery
| Field | Value |
|---|---|
| **Active** | None running. PR #3518 merged: master `72de61b36f` (parents master `3e619c5ed0` + branch head `82f6e0d8ec`); master CI green on it. Last branch commits before merge: `f4692b4ea2` (ontology-r1 findings 1–4: server `canClaim` hint, "Not claimed", wizard → widget reload via `onClaimChanged`, FoundStep drops "Edit N"), `29998ec16e` (lint ratchet), `d5e26e3b96` (master merge), `82f6e0d8ec` (theme-guard baseline entry deleted). SHA sent to uac-r2 for its patch check. Run Pester locally with 5.7.1 (`Import-Module Pester -RequiredVersion 5.7.1`): the default 6.2 fails every test. |
| **Auto-merge rule (ontology-r1, 2026-12-02)** | Don't enable GitHub auto-merge on a PR ontology-r1 reviewed until you have told them. They must also have re-cleared that head, even if the owner said go here. Known limit from their review: a throwing `onClaimChanged` host callback skips the plan re-read. With the next change to that file, add JSDoc on the prop saying it must not throw. |
| **015 (015a)** | ✅ merged `9795b6cc60` + follow-up merge (re-check F3/K fixes `e52c516830`). Publish size +0.01 MB (41.96 → 41.97, 194 files). Filed #3498 (analysis routes refuse a service-request analysis; fix must keep it hidden from the requester until return; with uac-r2). Schema script `scripts/Add-IntakeSourceStandardColumns.ps1` RUN on dev 2026-12-02 on the owner's OK. Both columns were created in SpaarkeMaster and published, and `-Verify` passes. The solution export sync into the repo's SpaarkeMaster source files has not been done; it is a separate step. Agent worktree removed. |
| **024** | ✅ merged `296ee787ec` (pushed). AccessTableReaderScanTests lists sprk_processingjob as not access (runs read per request after the caller-scoped request check, both routes; uac-r2 accepts on that condition and verifies in the diff). PR must: send uac-r2 the access diff vs merge base, state the route depends on #2393 off dev (403 fail closed), and answer how the internal route is guarded (IntakeRunStatusAuthorizationFilter, caller OBO Read on the request). Worktree removed.
| **020** | ✅ merged `0f5fe458a7`, completion `c4808a1fa0`. Worktree removed.
| **PR #3518** | Opened 2026-12-01 on the owner's go (head `4a7d061e9c`; master `0478529063` merged in, merge `c517837624`; widget tests re-pointed to Start review `4a7d061e9c`). Local: ArchTests 2954 pass, scoped unit 9630 pass, widget jest 428 pass, Worklist 382 pass, RecordDecisions build ok; publish 41.71 → 41.80 MB (+0.09, 186 files), no vulnerable package. Client lint: our packages ok locally; others fail locally on master-identical files (stale install) → CI is authoritative. uac-r2 sent the access read (merge base 0478529063). ontology-r1 cleared it (f4692b4ea2). MERGED as `72de61b36f` 2026-12-02 on the owner's go. |
| **uac-r2 read** | CLEARED at `c844397b16` (fixes `838e849335`: status-email parent must involve the requester; processingjob reason names 4 gates; uniform 404 on a failed check recorded in the PR; #3519 filed for Truncated. `c844397b16` = engine checker only, re-read by uac-r2). Any later src/ push needs their re-read. |
| **Next action** | Dev steps, each only on its own owner OK, in this order: (1) ✅ `scripts/Add-IntakeSourceStandardColumns.ps1` on dev (2026-12-02, `-Verify` PASS); (2) ✅ LIVE on dev since 2026-12-02 05:56Z: BFF 32928f2e2d, from master 1d22ef7b7d, which includes #3518. /healthz/catalog returned 503 both before and after this deploy, so the 503 predates #3518; asked uac-r2 which rows it names. Deploys go via uac-r2 only: from a master SHA the owner names there, with the owner's go in that session. uac-r2's patch check PASSED: the 72de61b36f tree equals the merge of 3e619c5ed0 and 82f6e0d8ec. (3) AFTER that BFF is on dev: `scripts/ebilling/Ensure-ActionRow.ps1 -ActionCode agreement-edit-replan` (-DryRun first), then `scripts/dataverse/Seed-PlaybookConsumers.ps1` (-DiffOnly, then -DryRun, then live). Seed upserts EVERY mirror row and also covers the 008 agreement-edit-plan Binding; stop if -DiffOnly shows drift on other projects' rows. The order matters: a constant with no row is Degraded; a row with no constant is a 503 on /healthz/catalog. Exact steps were sent to uac-r2. (4) The 008 engine-image redeploy with the CI digest. Then the 018 claim/approve live check, then the doors 021/022 (after the open owner questions). |
| **018** | Ribbon "Decisions" button renders on dev (2026-12-01 07:20Z 8/8 `-Verify`; real click opens the dialog, close refreshes the form). App reads its ribbon from `GetClientMetadata` (separate cache; check it if the button vanishes). Claim/approve live check needs 025 merged + deployed. Details `notes/018-record-decisions.md`. |
| **Merge interaction** | mcp-r1 PR #3448 (`WizardDialog.tsx`): whichever merges second rebases, re-points `wizardClaim.test.tsx` `openItem`, keeps `claimElsewhere: true`. Theme guard: whichever merges second deletes the DecisionItemWizard line from `scripts/quality/theme-guards.baseline.txt`. Branch is ~340 commits behind master. |
| **Merge / deploy path (uac-r2)** | For each merge: master into branch, CI green, access diff vs merge base to uac-r2, their answer, master merge on the owner's go, SHA to uac-r2. Dev BFF deploys only from a master SHA the owner names in the uac-r2 session. |
| **Known CI stalls (not ours)** | advisory `api-insights-integration` (#3255), `Server tests (office scope)` 20-min cap (#1474, #2767). Required checks: `Router` + `Client lint`. |
| **After master deploy (008)** | `Seed-PlaybookConsumers.ps1` for the agreement-edit-plan Binding; redeploy `notes/spikes/dev-intake-engine.bicep` step 3 with the CI `latest.json` digest. |
| **Dev state** | Engine `mi-intake-engine-dev`, queues `intake-engine-requests`/`-completions`, `spaarke-intake-cae-dev` + `spaarke-intake-job-dev`, `intake-staging` (7-day rule). 010/011 columns live. 014 settings applied. `sprk_recorddecisions` page + launcher + ribbon on dev. |

## Open owner questions
1. Which NDA outputs return to the requester on approval: external + clean (as built in 015a) or external only?
2. ✅ Answered 2026-12-02: yes. The source-standard columns are live on dev.
3. Copilot-door default for send-email-updates (now OFF).
4. Read-only dev check that the claimer column is unsecured (025 guard).
7. Seed the new `agreement-edit-replan` Action row and Binding on dev (`Ensure-ActionRow.ps1` + `Seed-PlaybookConsumers.ps1`) right AFTER the BFF with 015b reaches dev. Until then the catalog health check reports Degraded; seeding before the BFF would cause a 503 drift.
8. Older: staging retention on stamps (7-day soft delete); 006 live threaded-reply test send.

## Decisions this session (2026-12-01, all in notes/decisions.md)
015 split (owner); 015b design and split (main session, last decisions row); sprk_sourcestandard on document + analysis (owner); 015 persist writer; 020 single-owner notify + cycle-aware marker. Notes added to 021/022/043 POMLs (Submitted stage at create, release only ReturnRoles at Return, pre-check draft container at submit).

## Standing directives
- Never `git stash`; never `python -` heredocs (PowerShell tool); every Agent launch names a model.
- Don't edit other projects' worktrees; coordinate by message (acclerator-r1, provisioning-r1, uac-r2, ontology-r1, ebilling-r1).
- Never put accelerator `answer-key/` or real NDAs where an agent can read them.
- No edits to `Services/Finance/Submission/` before eBilling UAT sign-off.
- Change accelerator engine code in `src/accelerators` when our requirements need it (never fork); tell acclerator-r1.
- New tests under KEEP paths. Sub-agents commit only their own files by path; the main session owns TASK-INDEX.md, current-task.md, POML status and `.claude/`.
- Merge to master only with the owner's go; live Azure/Dataverse/email actions need the owner's OK.
- Public repo: no vulnerability mechanics, environment/record/identity ids in commits, notes, issues or PRs.
- Commits: `$env:PATH="C:\code_files\spaarke\node_modules\.bin;$env:PATH"`; `git commit -F <file> -- <paths>`.
