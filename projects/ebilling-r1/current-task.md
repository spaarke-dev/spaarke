# Current Task State

> **Last Updated:** 2026-12-07 later (121 done on dev; 197 merged; 198 PR #3886 open)
> History: `notes/handoff-history/current-task-2026-12-07a.md` (done items through 2026-12-07), `notes/handoff-history/current-task-2026-12-02a.md` (state through 2026-12-01), plus `-2026-11-28a`, `-26a`, `-24a`, `-20a`, `-16a`, `-15a` and `-13a`.

## Owner mode

- "Continue with open work items that are available." Keep `notes/owner-testing-checklist.md` current.
- The owner works over Remote Control. The closing message says what was done and what failed, plus the decisions needed, as questions with reply choices.

## Now — read first

- **2026-12-07 data-onboarding-r1 (#3911) asked to extend `sprk_storedfile` (new parent `sprk_importbatch`, purpose Import report) and `ebilling-file-store.bicep` (container `onboarding-reports`).** Replied: acceptable with constraints (one parent lookup named after the table; register in StoredFileParentKind/ParentLookups/ContainerOf AND the reconciler or rule A deletes the rows; writes only via StoredFileService; parent Read gate; Consistency Strong; merge any lifecycle rule into the existing intake policy). They send us the PR for review. Owner informed in the closing message.
- **ACTIVE 2026-12-06: Phase 3 of `notes/status-report-2026-12-06.md` §11 (owner "Yes, start Phase 3").**
  - 3.2 DONE: `notes/issue-triage-2026-12-06.md` (083e5c8f55, cedafe2f8b). **Owner approved the classes 2026-12-06 ("Yes, as proposed"); applied the same day** (triage note "Owner decision" section): closed #1968 #1975 #1829; #2454 #1929 #2375 → next-round; #2901 commented as a release item; defer-issues.md flipped. STILL TO DO: **FIX-R1 PR (#1957 ribbon hide, #2641 retire SpendSnapshot job + close #1923, #2274 firm-visibility columns in the app-only refusal set)**, one PR after 121's PR, via task-execute (needs a task POML or an ad-hoc fix PR; FULL; ArchTests incl. InvoiceFamilyCoreLookupWriterGuard). #1973 waits on owner yes in uac-r2 + uac-r2 confirm. ISS-009 = owner Azure check.
  - 3.4 DONE: `notes/deploy-readiness-112-136-153.md` (06ffb6aa29).
  - 3.1 task 160 DONE: tests on work 1699a77f26 + 4ad2855c1f (TASK-INDEX ✅, POML completed); **PR #3805** (branch test/ebilling-160-coverage, worktree C:\wt160e, cherry-picked onto master f17c580edf; 744 filtered pass there) — CI pending; merge is the owner's. Do not push to that branch while it waits. NOTE C:\wt160 is ANOTHER project's worktree (task/wai-160-...), never touch it. Remove C:\wt160e with Remove-WorktreeSafe.ps1 after merge.
  - 3.3 = task 163 first half (`notes/uat-script.md`) via task-execute — NOT started.
  - When done: progress note on the status report §11 and tell the owner.
- **NEXT ACTIONS (checkpoint 2026-12-07 late;):**
  1. **Task 197: DONE.** #3848 merged 83275cbe7e (2026-12-07 06:33Z); POML/index/defer entries done; C:\wtfix1 removed. Reaches dev with uac-r2's next BFF candidate (checklist AJ).
  2. **Task 121: DONE 2026-12-07** (#3818 1998176b89; dev live run done on the owner's "Yes, run on dev"; uac-r2 accepted the AFTER; record in notes/121 §5).
  3. **Task 198: DONE.** PR #3886 merged 935a483025 (2026-12-07 15:39Z, owner "Yes, merge when green"); ontology-r1 PASS; #3832 closed; C:\wtfix2 removed. Reaches dev with uac-r2's next BFF candidate (checklist AK). **Next: task 199** (deps 198 + 165b met), worktree from origin/master.
  3b. **TASK 199: PR #3906 AUTO-MERGE SET (owner "Yes, merge when green" 2026-12-07; merge commit; tip 9061901dc1).** Worktree C:\wtfix3, branch `fix/ebilling-rollup-refresh`. ontology-r1 PASS (incl. N1 re-check). Record: notes/199-rollup-refresh.md. Do NOT push to that branch. AFTER MERGE: POML 199 status completed + `<completion>` in metadata; TASK-INDEX row 199 ✅ with merge SHA (now "🔄 [PR #3906]"); checklist AL heading → MERGED (SHA); remove C:\wtfix3 via scripts/worktree/Remove-WorktreeSafe.ps1 -Path C:\wtfix3 -Force; portfolio #1850 Tasks Completed 196→197; tell uac-r2 the SHA for its next BFF candidate.
  3c. **TASK 200 IN PROGRESS (owner "Yes, start 200" 2026-12-07; FULL, opus/high, directional).** Record-section PCF (Financials on Matter/Project). Worktree **C:\wt200**, branch `feat/ebilling-record-section-pcf` from master 3c611e76a2 (local commits only, not pushed).
     - DONE: design note `notes/200-record-section-pcf.md` (ba8f595270): decision (a) extend RecordHeader with opt-in section properties (collapse, refresh, slot toggles), renderers 'percent' + 'timeline' (@spaarke/visuals BarChart), §11 table, risks. record-header-and-notepad-r2 has no live session (ListAgents 2026-12-07), so no hand-off wait. No open PR edits Matter/Project form XML.
     - **PR #3915 OPEN** (feat/ebilling-record-section-pcf, tip 5aee49119f, pushed). Separate control `Spaarke.Records.RecordSection` 1.0.0 per the owner ruling 2026-12-07 ("Yes, separate control. The record header is just an example, nothing should be changed in it."). RecordHeader PCF byte-identical to master; shared lib additive only (HeaderToolbar collapse + disabledFocusable, Shell collapse, NumberField suffix, timelineSeries). Tests: RecordSection 108/108, shared 584/584, RecordHeader PCF 99/99; build:prod 868 KB (own 1 MB budget in pack.ps1). Opus adversarial review done, all F-findings fixed (valueKind removed; 404 also means no access; subgrid baseline at attach time). Checklist section AM; TASK-INDEX 200 = PR #3915.
     - **STATE 2026-12-08 ~02:50Z:** owner said "Yes, merge when green", but CI failed on client-lint (6 no-deprecated Griffel `shorthands.*` errors in shared HeaderToolbar.tsx), and the owner asked whether chart dark mode was addressed (it was not). I DISABLED auto-merge on #3915. Local commit b9aae1cb6f (lint fix: raw gap/padding/border/borderRadius; raw `gap:` already ships in RecordHeader fields on the platform runtime). IN FLIGHT: implementer (opus) adds an opt-in v8 theme bridge in @spaarke/visuals (createTheme mapped to v9 token CSS vars, through whatever react-charting reads) and wraps the chart in TimelineFieldCell; VisualHost untouched (file an ISS for VisualHost adoption). NEXT: review its report, run RecordSection jest + the touched shared/visuals tests, check the rebuilt bundle, push, then ASK THE OWNER TO RE-CONFIRM the merge (re-enable `gh pr merge 3915 --merge --auto` only on that go). Also: #3906 is BLOCKED with auto-merge set and "no checks reported" (investigate: missing required checks? branch out of date?). uac-r2 candidate 66 = 5e9f2c610c (live b841ac0897 + master 84a331bb24; carries #3848 and #3886) DEPLOY BEFORE at ~02:48Z 2026-12-08; on its LIVE notice, write the SHA into checklist AJ and AK and tell the owner those checks are ready.
     - Key rules: shared lib changes additive (existing hosts byte-identical render tests); Fluent tokens only; PCF imports deep dist paths; Refresh via @spaarke/auth authenticatedFetch to POST /api/finance/{matters|projects}/{id}/recalculate (no new endpoint); 403 → "You can't refresh these figures"; timeline renderer via @spaarke/visuals or shared renderers ("No timeline" when malformed); collapse state in localStorage per user/table/instance; form XML placement only if no other open task/PR edits the Matter/Project forms (else record XML for task 153); deploy via pcf-deploy (build:prod, version bump everywhere) — dev deploy needs the owner's go.
  4. **New tasks (all 🔲, POMLs pushed):**
     - 199 (EB-D-274): roll-up refresh after approve/cancel, plus remaining budget 0 when there is no budget row.
     - 200 (EB-D-276): record-section PCF on the RecordHeader layout (toolbar with AI summary, Notepad, Refresh; layoutJson; title collapses the body; any table). It replaces the SubgridRollup scripts.
     - 201 (EB-D-277): spend alerts read as the user via SignalReadService. ontology-r1's shape and conditions are in notes/201-finance-alerts.md; send it the design note before code.
  5. **Filed:** ISS-065 #3859 (month buckets use UTC of a user-local date). ontology-r1: not affecting Signals; ours to own; a Date Only conversion needs the owner's OK. A narrator-prompt line about velocity was not needed (velocityBasis).
  6. **Then:** task 163 first half (notes/uat-script.md); status report §11 progress note.
- **ACME "eBilling on" (owner 2026-12-01, relayed to provisioning-r1):** order sent (1.3.4.0 → file store + settings → CU resource/defaults/analyzers/role/endpoint → BFF → `Set-BffDecisionRecordReaderRole.ps1` → `Ebilling__Enabled=true` last → W5 `-Billing -WhatIf` then real). provisioning-r1 asked its owner: wire file store + CU into provisioning (closes #2232, #1915) or do them by hand on ACME. Each live step needs the owner's OK in provisioning-r1's session.
- **Dev:** BFF 849ad73a4c live 2026-12-01 ~23:03Z (uac-r2; rollback f796f0f763). Theme work #3516 merged (e767345bdc, hide-until-hover scrollbar); uac-r2 rebuilds the listed pages/PCFs from it on the owner's go in its session. Not ebilling work.
- **Delivered, close after owner checks:** ISS-060 #3363, DEF-073 #3364 (checklist AC); ISS-061 #3365, ISS-062 #3366 (AE, from a record form); DEF-074 #3367 (AD); DEF-070 #3124 (AA); AF and AG (right pane, firm step wording).
- 079 step 10: no UI creates a Procedure / version / file / draft (BFF routes only); needs a signed-in billing admin → owner choice (script with the owner's own device-code sign-in, or wait for an admin UI).
- 161: data scripts are PowerShell, scoring/rendering is Python (never run here) → owner choice. Run after 079 step 10.
- Open owner questions on the billing firm: K1 (second law-firm slot also makes it the Billing firm?) and K2 (backfill the Billing firm on records with none?). Not blocking.
- Test data: invoice f77002ac-eda1-ee67-6b60-85b66e79d2b2 (INV-2025-79967.1, LITG-153116, In Review) is Claude's AE test; owner: keep it.
- Deploy-EbillingFormsViews full run: owner OK, holding until the feedback fixes settle.
- `Ebilling:StoredFileReconcileEnabled` stays false everywhere.

## Tasks left (10)

- In progress: **079** (step 10/11 data go, step 9 signed-in half and step 12 UI tests need the owner), **161** (live runs S1/S2 need the owner's OK).
- Not started: **112** (Deploy WP4, including the first `sprk_recordprocedures` rollout), **136**, **153**, **160**, **162**, **163** (UAT), **190** (wrap-up), **199**, **200**, **201**. (121 done 2026-12-07.)
- **Pages pre-created on dev 2026-12-04 (uac-r2, owner's go there; scrollbar rollout #3634):** web resources ONLY in SpaarkeMaster, from 568eeefc19 builds, published, no form or sitemap reference: `sprk_invoicefiles` {e4bd6ade-2589-4f64-a6dc-1cf3cc7c0813} "Invoice Files" (source id) and `sprk_recordprocedures` {7029759d-f9ef-f111-a5ed-00224829aef9} "Record Procedures" (Dataverse-assigned; 112 step 6's export brings this id into source). 112 and 153 keep form placement, privileges, the access check and their own-SHA deploys.

## Owner-gated, waiting

- Checklists W, X, Y, Z, AA, AB (dev ready); T (iss051 backfill `-Apply`, typed OK + uac-r2 notices); U (waits for spa-r4's SPA deploy); AC (after merge + page deploy).
- MAT-000113 resubmission; 117 Apply; ISS-042 dev apply; a live full run of `Deploy-EbillingFormsViews.ps1` (DEF-046).
- Stays off: `Ebilling:StoredFileReconcileEnabled` false; 117 Apply off.

## Housekeeping (not urgent)

- Drift check lists 25 index sub-rows without a POML (pre-existing) and 028, 040, 050a, 084d, 093, 113 for evidence review.
- Locked agent worktrees (all pushed) are listed in the history file; remove them with `scripts/worktree/Remove-WorktreeSafe.ps1` once unlocked. Also `C:\code_files\spaarke\.claude\worktrees\agent-a15b3dc87b2a84c85`. A human should delete C:\wt131a and C:\wt131b.
- Found and left: RuleReview `assignmentPanelFirmPicker.test.ts` fails to load = ISS-033 #2885 (ontology-r1).
- An empty untracked `current-task.md` sits at the worktree root (0 bytes; not ours to delete without looking).

## Standing reminders

- **Live Dataverse writes or role changes:** the owner's OK typed in THIS session; uac-r2 notice before and after; private access findings to uac-r2 by message only, never into the public repo.
- **Deploys:** dev BFF only on the owner's exact-SHA go in uac-r2's session; dev SPA via spa-r4; pages via uac-r2 (it asks the owner itself); the Console deploys itself on a master push; solution imports only via `scripts/Import-SolutionScoped.ps1`, never into ACME.
- **Commands:**
  - Never `python`, `python3` or `python -`. No `git stash`, no `--no-verify`.
  - Master PRs merge as merge commits; auto-merge only on the owner's ask.
  - Never run the whole `Sprk.Bff.Api.Tests` or ArchTests: filter, with `-- xUnit.MaxParallelThreads=4`. Pester runs on each file's declared version (5.7.1 / 3.4.0).
  - Paths: `MSYS_NO_PATHCONV=1` for `git show ref:.github/...`; .NET `[IO.File]` calls need full paths; `R` is the PowerShell alias for Invoke-History.
  - Search: grep over `src` with `--include` walks node_modules and times out, so use the Grep tool.
  - Bash heredocs with apostrophes can truncate a file: write files with the Write tool.
- **Agents:** at most 4, each with a named model; worktree agents get a named base sha; reviewer briefs forbid checkout/switch/reset/merge/stash in this worktree; remove worktrees only with `Remove-WorktreeSafe.ps1`.
