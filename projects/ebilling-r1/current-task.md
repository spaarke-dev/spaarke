# Current Task State

> **Last Updated:** 2026-12-16 (196 entry points live on dev, awaiting owner check; ISS-076 PR #4354 in uac-r2 review; task 201 fix round done)
> History: `notes/handoff-history/current-task-2026-12-08a.md` (state before task 202), `notes/handoff-history/current-task-2026-12-07a.md` (done items through 2026-12-07), `notes/handoff-history/current-task-2026-12-02a.md` (state through 2026-12-01), plus `-2026-11-28a`, `-26a`, `-24a`, `-20a`, `-16a`, `-15a` and `-13a`.

## Owner mode

- "Continue with open work items that are available." Keep `notes/owner-testing-checklist.md` current.
- The owner works over Remote Control. The closing message says what was done and what failed, plus the decisions needed, as questions with reply choices.


## Now — read first

- **task 207** ✅ closed 2026-12-13: merged 7df77d8378 (#4204); live on dev (BFF candidate 81 e919ae9070 and later; RecordSectionPcf 1.0.4.0 imported 2026-12-13 04:12Z; layout applied from master 19:18Z after a stale-script apply, see CLAUDE.md gotcha 2026-12-13). Owner check AS passed 2026-12-13. ontology-r1 post-merge review AGREE; owner accepted note 2; owner decided pending stays bucketed by invoice date. ISS-073 #4169 recurred (stored customcontrols row 1.0.1). C:\wt207 (detached at origin/master) can be removed with scripts/worktree/Remove-WorktreeSafe.ps1.
- **ACTIVE: task 196** (FULL). Page PR #4306 merged 02cf5ef66a; build 90 LIVE on dev 2026-12-16T04:21Z with sprk_procedurespage + sprk_rulereviewpage (gate result pending). Build 90 GATE PASS. Entry points: **PR #4370 MERGED** 2026-12-16 as 3b8c91e527 (head aac7e848c4, uac-r2 AGREE; ontology-r1: not theirs; C:\wt196c): Deploy-EbillingFormsViews -SiteMapOnly adds subarea_eb_procedures; Deploy-EbillingProcedureRibbon.ps1 + sprk_procedure RibbonDiff; apexport_ribbon.js v1.3.0 openProceduresPage. Sitemap XML in SpaarkeMaster NOT changed (SpaarkePackageScope guard: page not packaged; lands with the release that packages it). DEV 2026-12-16: uac-r2 deployed apexport_ribbon.js v1.3.0 (owner go there); on owner go here, from master ef1057e236 (C:\wt207) with uac-r2 BEFORE/AFTER notices: -SiteMapOnly applied (sprk_SpaarkeAdministration b3e6c66f; WhatIf re-run changed 0) and ProcedureRibbons -Apply + -Verify PASS (scoped publish, 1 entity). NEXT: owner checks the Procedures nav entry + "Manage in Procedures page" button on DEV; step 6 read-only forms; close 196.
- **ISS-076 #4301: PR #4354 MERGED** 2026-12-16 as c8ef7329f4 (head ee3c596f92, uac-r2 AGREE). NEXT: dev via uac-r2 (BFF + sprk_rulereviewpage, owner go in uac-r2), owner check on dev, then close ISS-076 / #4301. Follow-up render test noted on #4342. #4351 (503 on probe fault): owner 'next round'.
- **Task 201: PR #4357 MERGED** 2026-12-16 as bbf2671ca0 (head 6bedb414de, ontology-r1 AGREE, EB-D-281: matter summary carries no alerts). C:\wt201 can go via Remove-WorktreeSafe.ps1. NEXT: dev via uac-r2's next BFF candidate (owner go in uac-r2), owner check of Copilot 'matter finance' alerts on dev, then close 201 (POML, TASK-INDEX, checklist, portfolio sync). Follow-up ISS-079 #4362 (drop activeSignals from sum-matter-narrate-v1 inputShape at next reseed). Merged by ontology-r1 on owner go in its session.
- **Task 201 follow-up: PR #4366 MERGED** 2026-12-16 as b8a4d868f9 (head 2f311c0d57, uac-r2 + ontology-r1 AGREE). Build 91 (60a033bfa1) LIVE on dev 2026-12-16T16:08:56Z, healthz 200 (GATE PASS over 30 min: no 5xx, exceptions or job failures; 91 was baseline; build 92 80ad7015c0 LIVE 2026-12-17T02:34:42Z, GATE PASS; build 93 a985d19539 LIVE 2026-12-19T15:01:13Z, GATE PASS; build 94 68a98ce725 LIVE 2026-12-21T20:16:47Z, GATE PASS, now the dev baseline, rollback 93); owner Copilot matter-finance check pending. #4367 (SignalClosureService full-exception logs) is ontology's. C:\wt201b can go via Remove-WorktreeSafe.ps1.
- **task 206** ✅ closed 2026-12-12: merged cdd276e1bd (#4122), live on dev 2026-12-11 22:30Z, owner check AR passed (Total Incurred Spend updates after an accrual save without Refresh). Portfolio Tasks Completed 204. On dev the stored customcontrol row for RecordSection still says 1.0.1 although the 1.0.3 bundle loads (ISS-073 #4169); a later PCF import may hit the same thing.
- Task 205: owner decided 2026-12-12 NOT to run Recalculate for the ~100 dev matters/projects with an empty pending count; they fill in at their next roll-up.
- Branch work/ebilling-r1 was last merged with master 2026-12-11 (00a3854656); on 2026-12-13 it is 332 commits behind origin/master (task PRs merge to master from their own worktrees). Run live scripts from master.

- **task 205** ✅ closed 2026-12-11: live on dev (candidate 76), verified on PAT-792345 (count 1 = 1 In Review). There is NO nightly roll-up (SignalReevaluationJob recalculates only a subject whose Signal it raises): the other 64 matters and 36 projects keep an empty count until an invoice change or POST .../recalculate. Owner decided 2026-12-12: no bulk Recalculate.
- **Columns on dev (owner's go 2026-12-10, uac-r2 BEFORE/AFTER sent, types confirmed to uac-r2):** `sprk_pendinginvoicecount` Integer on sprk_matter + sprk_project (script; in SpaarkeMaster source via PR #4045). `sprk_totalincurredspend` Decimal formula (SourceType 3) on both, created in the maker portal inside SpaarkeMaster on dev = `Decimal('Total Spend to Date') + Decimal('Pending Spend') + Decimal('Accrued Spend')`; MAT-000113 reads 48450.83. Task 206 must bring the formula column into SpaarkeMaster source (export from dev; includes `Formulas/*-FormulaDefinitions.yaml`). The BFF never writes it.
- **task 208** ✅ closed 2026-12-10: merged 014ee43a2f, live on dev in candidate 77 (95f9c76302). Its first runs come with intake-r1 042 (go given; starts after intake Phase 1). When 042 ships: check the first runs in App Insights (traces with "Invoice attachment classification job") and one sprk_document in the Invoice Review Queue.
- **Was owner-to-confirm (now decided as EB-D-281), asked by intake-r1 2026-12-10, #1920:** the attachment classification producer. Recommended to intake-r1: option 1 = a fresh finance job in Services/Finance after UAT (IDocumentTextSource -> IInvoiceAi.ClassifyAsync; writes sprk_classification, confidence, the four separate hint columns, and ToReview only when the review status is empty; idempotent; low confidence -> ToReview per DEF-018); intake enqueues only. The matter-suggestion pair is not needed (matching is out of R1, D-62/D-65), so RecordMatchService deletion (#3970) can proceed for us. The only consumer is the "Invoice Review Queue" view on sprk_document. AGREED with intake-r1 the same day: intake enqueues from IncomingCommunicationProcessor (intake mailboxes only; .pdf/.png/.jpg/.jpeg/.tif/.tiff; only when our job type is in the dispatcher handler set), payload {DocumentId} only, CorrelationId = communication id, IdempotencyKey InvoiceClassification:{documentId}, our constant InvoiceAttachmentClassificationJobHandler.JobTypeName; intake 042 lands after our job is on master; tell intake-r1 the SHA. Needs a new ebilling task after UAT (no POML yet); FinanceOptions.ClassificationConfidenceThreshold was deleted in #3653, so use the eBilling settings threshold (D-59).
- The ebilling worktree still has an untracked copy of the schema script (identical to the PR's); delete it after #4045 merges and master is merged in.
- **Browser test 2026-12-10 (done):** AP passed; AO approve on MAT-000113 and PRJ-000046 passed (job ran ~57 s after each). AO adjustment / new submission / reject-return remain for the owner. Task 204 complete.
- **Task 204 DONE on dev** (PR #4029 merged ba5b671fe1; applied 01:59Z; owner saw Pending Spend). TASK-INDEX row still 🔄 until AP fully checked. Task 203 PR #4004 merged 9ad51dddfe, live since candidate 71; dev BFF now candidate 74 (7fc6201c40). No one-time recalculation (owner: Refresh per record; LITG-153116, MAT-000113, COM-2026-0137 refreshed by owner OK).
- ISS-071 #4006 DONE (PR #4028 Identity.Web 4.16.1, in candidate 74). ISS-070 #4003 (re-file roll-ups) open.
- **ACTIVE: task 200, form placement DONE on dev 2026-12-09 (owner's go "Yes, place it").** `Set-EbillingFinancialsSection.ps1 -Apply` placed the RecordSection control on the Matter and Project main forms, removed the Matter SubgridRollup handlers and library, published both tables once, and verified by read-back. uac-r2 BEFORE and AFTER notices sent. The pre-change formxml backups are in the session scratchpad `placement-backup` folder; master's form source is the rollback shape too.
  - PR #3983 (branch `feat/ebilling-financials-placement` in C:wt200d, head 979cd636fe; owner said "Yes, merge it"; auto-merge ON (--merge). Billing fixed by the owner 2026-12-09; the first CI run timed out (Arch Tests 20m, Tier 2 rest 40m, during runner starvation; master passes in 10-15m), failed jobs re-run as run 48304755611 attempt 2. Do not poll; on merge record the SHA): the script plus 40 Pester 5.7.1 tests, all passing; ArchTest Strong guard 2/2. The adversarial review is fixed: F1 the SpaarkeMaster source edit was reverted and -UpdateSource removed, F2/F4/K1 refusals added, K3 the cell classid is now {F9A8A302-…}. Re-applied on dev 2026-12-09 ~04:55Z under the same owner go, uac-r2 BEFORE/AFTER sent, -Verify passes; backups in scratchpad placement-backup-2. Task 153 carries the obligation to bring the RecordSection control and the placed forms into SpaarkeMaster together. ISS-069 #3985 filed (no publish check for custom-control references). Owner said "Yes, merge it" 2026-12-09. The Codex review thread (read-back baseline) is fixed in 979cd636fe (42/42 Pester) and resolved, and auto-merge (--merge) is ON. CI cannot start: GitHub Actions refuses jobs because of a failed account payment or the spending limit, so the merge waits for the owner to fix billing. After the merge, record the SHA; the POML/TASK-INDEX close still waits for the owner's UI test (AM).
  - Open: owner UI test (checklist AM, including dark mode; the built-in browser cannot sign in to dev). Then: POML 200 completed, TASK-INDEX row ✅, portfolio +1, tell uac-r2, remove C:\wt200d with Remove-WorktreeSafe after #3983 merges.
- **Task 202b DONE:** PR #3958 merged b67ce2a17a (2026-12-08 21:55Z) after uac-r2's gate approved f4e7bd4ee4; closing status Completed (owner). TASK-INDEX ✅, POML completed, checklist AN has the 202b checks, C:\wt202b removed. uac-r2 has the SHA: it is NOT in candidate 68 (4db44d0870, live ~22:02Z, gate passed) and goes in candidate 69, which needs the owner's go in uac-r2's session.
- **Task 202 DONE:** PR #3942 merged 20dc923205, live on dev with candidate 67 (875882bc14) and kept in candidate 68. Checklist AN and AL are ready to test.
- **Task 200: PR #3915 MERGED 2026-12-09 00:31Z (e5c2fe84e9)** after the stale-suppression prune (6f9a5911df). C:\wt200 removed. uac-r2 candidate 69 (87838be08e = 4db44d0870 + master e5c2fe84e9, LIVE on dev with gate passed, rollback 4db44d0870) carries #3958 (202b) and #3915; #3915 has no BFF code, so the control itself needs its own PCF deploy. ISS-066 #3921 (VisualHost dark mode) is unblocked.
  - Done: TASK-INDEX 200 row and checklist AM carry the merge SHA (row stays 🔄 until deploy, placement and UI test).
  - Done 2026-12-09 on the owner's go: RecordSectionPcf 1.0.0.0 imported on dev from master e5c2fe84e9 (import job 100, served bundle byte-identical, 875,322 bytes; scoped publish; uac-r2 BEFORE/AFTER sent). C:\wt200d now holds the placement branch: keep it until #3983 merges.
  - Form placement: done 2026-12-09 (see ACTIVE).
- **Filed today:**
  - ISS-067 #3934: the invoice create builder is invisible to the owner census. Fix after data-onboarding-r1's master PR merges: const table name, ownerid refusal with a seeded proof, OwnerSeam entry, test callers, delete the baseline entry. Their baseline reason cites #3934.
  - ISS-068 #3935: task 202.
- **Peers:**
  - 2026-12-09 reviews sent (no open action here): data-onboarding-r1 036c stored-file use OK (their ImportReport download refusal 048276d7aa also OK); rules-engine-r1 302/303 (541233783d, eabe25620b) AGREE with notes: task 700 must run their -IncludeStoredFile before any re-run/-Verify of Deploy-EbillingStoredFileSchema on DEV (exact-match F1), and their BFF task must extend StoredFileSchema for purposes 100000005/6 (and refuse them on the content route) before the reconcile job is enabled; they send that change to us for review.
  - data-onboarding-r1 sends its master PR number when it opens (it waits on their owner). We review the stored-file and census parts. Task 011 is live on DEV (8f62f084d0, 2026-12-08): purpose 100000004 "Import report" and the sprk_importbatch lookup on sprk_storedfile. Until their PR merges, our master Deploy-EbillingStoredFileSchema.ps1 stops at F1 on DEV (its four-label list); do not run it there. Their branch updates the list to five. rules-engine-r1 was told to add 5 and 6 on top.
  - **Don't Monitor (D-ON-23), answered 2026-12-08:**
    - No flag on sprk_billingevent, and no filter in BillingFactLoader: Duplicate priors are history, not monitored subjects.
    - No objection to the column on sprk_invoice, provided no lifecycle, review, spend or priors path reads it and it stays out of the external projection.
    - Flagged to them and the owner: imported invoices with no submission row are not Duplicate priors at all.
  - rules-engine-r1 sends 302/303/304 PRs touching Services/Finance/Files, scripts/ebilling or the bicep module. Our review asked for purposes 100000005/6, two parent lookups registered in the contracts and the reconciler, the container on dev first, and the procedure-schema verify accepting 100000004.
  - #3925 provisioning-r1 merge needs the owner's OK.
- **Later:**
  - Task 201: design note to ontology-r1 first.
  - ISS-065 #3859; PR #3805 (owner's call).
  - Task 163 first half; status report §11 note.
  - Checklists AL and AN (task 202 part) are live on dev for the owner; AN 202b part live since candidate 69.
  - Checklists AJ and AK are live on dev for the owner.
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
