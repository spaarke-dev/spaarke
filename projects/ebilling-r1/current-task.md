# Current Task State

> **Last Updated:** 2026-12-06 (task 160 PR #3805; 121 unblocked)
> History: `notes/handoff-history/current-task-2026-12-02a.md` (state through 2026-12-01), plus `-2026-11-28a`, `-26a`, `-24a`, `-20a`, `-16a`, `-15a` and `-13a`.

## Owner mode

- "Continue with open work items that are available." Keep `notes/owner-testing-checklist.md` current.
- The owner works over Remote Control. The closing message says what was done and what failed, plus the decisions needed, as questions with reply choices.

## Now — read first

- **ACTIVE 2026-12-06: Phase 3 of `notes/status-report-2026-12-06.md` §11 (owner "Yes, start Phase 3").**
  - 3.2 DONE: `notes/issue-triage-2026-12-06.md` (083e5c8f55, cedafe2f8b). **OWNER QUESTION OPEN: approve the triage classes?** (FIX-R1 #1957, #2641+#1923, #2274; R2 #2454, #1929, #2375; CLOSE #1968, #1975, #1829; #1973 hand-off waits on the owner's yes in uac-r2 AND uac-r2's confirm; #2901 release item; ISS-009 Azure check.) Do nothing on the issues until the owner OKs.
  - 3.4 DONE: `notes/deploy-readiness-112-136-153.md` (06ffb6aa29).
  - 3.1 task 160 DONE: tests on work 1699a77f26 + 4ad2855c1f (TASK-INDEX ✅, POML completed); **PR #3805** (branch test/ebilling-160-coverage, worktree C:\wt160e, cherry-picked onto master f17c580edf; 744 filtered pass there) — CI pending; merge is the owner's. Do not push to that branch while it waits. NOTE C:\wt160 is ANOTHER project's worktree (task/wai-160-...), never touch it. Remove C:\wt160e with Remove-WorktreeSafe.ps1 after merge.
  - 3.3 = task 163 first half (`notes/uat-script.md`) via task-execute — NOT started.
  - When done: progress note on the status report §11 and tell the owner.
- **Task 121 UNBLOCKED for source work (uac-r2 written agreement 2026-12-06, uac-r2 decisions.md e876f5b6ff, conditions 1-6).** 191i steps 5-7 passed on dev. Source work now (POML steps 2-4: guard fact + must-fire that external roles hold nothing on the three Procedure tables and the Stored File table; no role privilege on the assignment table; remove the until-191 rule for the Procedure tables only, keep the Stored File rule renamed). Core User gets Read (Global) on the procedure and procedure-version tables (condition 1). PR to uac-r2 for the access gate. Dev live run ONLY after uac-r2 says candidate 65 (191e, #3786) is live AND the owner OKs in this session. Other envs: only where FlaggedUserPlacement writes are on and the secure census shows 0 Placement findings. PUBLIC REPO: notes/121 cites the agreement by commit and condition numbers only (told uac-r2), no role-by-table map. Run via task-execute; tags auth/security → two adversarial passes.

- **DEF-030 (#2145) + DEF-025 (#2108) DONE 2026-12-03:** PR #3581 merged as 323b3c7b85 (owner "Yes, merge", auto-merge after CI), both issues closed. Reviews: uac-r2 PASS, ontology-r1 PASS (closes its D-125 item). First CI run failed the full ArchTests on the DEF-064 guard (the extracted `StoreHumanDecisionSetAsync`); fixed with a Reviewed entry (67f6ed71f4; same on work 5aa5c9563d). LESSON: filtered ArchTests must include `InvoiceFamilyCoreLookupWriterGuard` when a Finance method that writes a family row is added or split. Dev BFF f4fb293635 (carries #3581) LIVE 2026-12-03 ~16:55Z (uac-r2, owner's go; also carries #3591), /healthz 200; GATE PASS (window 16:55-17:33Z, finance jobs clean); rollback c2bcac4773. The BFF change reaches dev with uac-r2's next candidate (owner go there). Optional, not taken: Return twin of the all-deleted test (ontology-r1); explicit shrunk-subjects check (uac-r2).
- **Dev BFF 8bd9d9aa4f LIVE 2026-12-03 ~23:00Z** (uac-r2, owner's go; master 15c1044b66, no eBilling changes since f4fb293635); GATE PASS 22:56-23:40Z (only 5xx: a webhook 500 during the restart).
- **Workforce invoice submission (#3159, owner decision relayed by spa-r4 2026-12-03):** spa-r4 builds it. ebilling-r1 told it no route change looks needed (role ceiling + firm membership + record rights decide); spa-r4 sends us the PR if it touches the submit routes or Services/Finance/Submission. 2026-12-03: spa-r4 plans a per-record `canSubmitInvoice` on GET /external/me (helper extracted from DecideSubmitAsync, plus AdmitsAsync(SubmitInvoiceTo)). We said no objection, with points: several firms = true; one firm read per /me, and a fault gives false, not 503; one ceiling check per table; gate Submit on firm-records being non-empty too (D-106); the filter stays byte-identical, plus a parity test; cc uac-r2. Review the PR when it arrives. spa-r4 found that the firm-records route ceiling needs Read on ALL three core tables, and the handler does not filter by kind per the ceiling. OWNER QUESTION (asked 2026-12-03): narrow the route ceiling to Create on the submission table, and have the handler list a kind only when the role admits SubmitInvoiceTo(table) plus Read(table)? Both use one shared gate member with spa-r4's flag; separate PR; uac-r2 reviews. Until the owner answers, spa-r4's flag also requires today's ceiling. spa-r4's PR #3630 (filter extraction `DecideSubmitCallerAsync` plus the /me flag): ebilling-r1 review PASS 2026-12-03, no F-class (nit InvoiceKindOf taken as `_ => null` plus an enum test); the merge is the owner's. **PR #3631** (fix/invoice-wizard-records-retry, worktree C:\wtrr, 7cb189cebe): the wizard's Record step gets Retry on a failed or partial list read (a gap spa-r4 found); jest 228/228; MERGED 2026-12-03 (master 1b79e1090a, owner "Yes merge"). Remove C:\wtrr with Remove-WorktreeSafe.ps1; spa-r4's next SPA build carries it.
- **Firm-records per-kind ceiling (owner "Yes change it" 2026-12-03): PR #3632 MERGED 2026-12-04 03:43Z as f70b0b2e9d** (owner "Yes, merge"). Not in dev BFF 29a17262f6 (carries #3631's master; LIVE 03:45:18Z, uac-r2 GATE PASS 03:45-04:29Z, no 5xx, jobs clean bar the two known failures); it rides uac-r2's next candidate. spa-r4 switched /me to the member in #3630 (59c429a2ca); my scoped re-check PASS, sent 2026-12-04; owner "Yes, merge": #3630 MERGED 2026-12-04 04:47Z as 608b7b7cb9. uac-r2's #3154 is PR #3638 on top of 608b7b7cb9 (no conflict in WorkforceRoleCeilingGate.cs; its tests 13729/0, ArchTests 2996/0). #3638 MERGED as 95d29b8643; uac-r2 building candidate 60 = 29a17262f6 + master 95d29b8643 (carries #3632, #3630, #3636, #3638, #3640); dev BFF ace5b6e053 (= candidate 60) LIVE 2026-12-04 ~14:08Z on the owner's go in uac-r2 (hash-verified, healthz 200); GATE PASS 14:08-14:44Z (0 exceptions, only known items, finance jobs clean). Later dev BFFs with no eBilling change, all GATE PASS: 2c7a4879e3 (master 7ef5d4f70d, 17:21-17:59Z) and 82100e5dfb (master 93627bc134, live 21:27:49Z, gate to 22:03:43Z; finance-eligible-approver-refresh clean). Then 4890f7f3fb (master 582fa06fa7: Signals ISS-064 unevaluable-policy handling, ontology-r1; external-access D-57 + #3705/#3707; no Finance change), live 22:01:39Z, GATE PASS (0 5xx, 0 exceptions); rollback 82100e5dfb. Then candidate 64 4ade5f9186 (master 1d8f6e0a59: #3730/#3732 access-read changes incl. AccessibleRecordSetService, #3731/#3767 AI; no Finance change), live 2026-12-06 14:01:26Z, GATE PASS (one transient Dataverse reset, #3792). Dev serves 4ade5f9186. Checklist AH ready on dev. Worktrees C:\wtfr, C:\wtfrm and C:\wtrr removed.
  - Change: `ListInvoiceFirmRecords` = Create on sprk_invoicesubmission only. New `WorkforceRoleCeilingGate.SubmitInvoiceFlowTo(table)` = SubmitInvoiceTo(table) + Read(table). `FirmRecordsAsync` leaves out a kind the role does not admit.
  - Tests: 10 new contract tests; BFF 653/0, ArchTests 142/0; seed proof 8 fail / 2 pass; publish +880 B.
  - uac-r2 ACCESS PASS @ ae317bc2b4. Its known limit, no change needed: an expired cached role read that fails in the same request drops the kind with no Partial flag; mapping it to Partial would make it visible if we touch this again. Merge order: #3154 (uac-r2) also edits WorkforceRoleCeilingGate.cs, so the second to land rebases and re-runs WorkforceCeilingRouteFamilyTests. spa-r4 was told about `SubmitInvoiceFlowTo`; #3630's /me set now names Read(table) explicitly, so it is correct in either merge order. The switch to the member is tidying only: the second of #3630 / #3632 to land does it (if #3630 lands first, I do it inside #3632 after a rebase). NEXT: owner merge go on #3632.

- **DEF-018 DONE 2026-12-02:** #3558 merged as 27fdbf5270, #1988 closed. Threshold live in code; nothing to deploy until intake-pipeline-r1 042 enqueues the job.
- **ISS-049 test flake (reported by word-add-in-r1, CI run 46931529416):** abandoned-upload test checked logs before the route wrote its 499 line. Fix on work 8456c0cf0c: `LogCapture.WaitForAsync` (waits on the log, no polling); regression + SPE admin tests wait before asserting. 5 runs x 668 tests green; Adr038 ArchTests 8/0. DONE: PR #3561 merged 2026-12-02 as 115c7e3bae (owner go). Test-only; nothing to deploy.
- **Dev BFF 2026-12-02 ~20:41Z:** uac-r2 deployed e0d810b019 (carries #3551 ISS-054); /healthz 200; GATE PASS (window 20:33-21:14Z, 0 5xx). #3558 rides the next candidate.
- **Dev BFF 2026-12-02 22:10Z:** uac-r2 deployed 37c0881fae (master a27d25104e, carries #3558 DEF-018); LIVE ~22:16Z, /healthz 200; GATE PASS (window 22:10-22:50Z, 0 unexpected 5xx, 0 exceptions; finance scheduled jobs clean).
- **Scrollbar (hide-until-hover session, PR #3531):** dev check passed in the Console; PCF lists not hover-tested.
- **ISS-059 DONE: #3530 merged 2026-12-02 (c43da8bf07), #3344 closed.** Fix on work 1e37e456c0: `focusReturn.ts` `topPageFocus` follows a focused iframe down (only our frame, or an ancestor whose document has nobody focused, is free). The issue's suggested `!doc.hasFocus()` would have been a no-op in frames. Opus review: no F-class; K1/K2 recorded in defer-issues. After merge the Console redeploys itself; nothing else to deploy for this. Close #3344 on merge.
- **DEF-057 DONE 2026-12-02:** #3543 merged as 41ccd8c97d (owner "Yes, merge", auto-merge after checks), #2631 closed. Reaches dev with uac-r2's next BFF deploy (owner said 2026-12-02 that uac-r2 is deploying; told uac-r2 msg a48b09ea that all eBilling work is in master). Nit for later: `PrivateMessageWriteGuard.UpdateRefused` is a near-twin of `UpdateNotWritten`.
- **ISS-054 DONE 2026-12-02:** #3551 merged as 5c3fc5ea35, #3143 closed. Reaches dev with the next BFF candidate (owner's go in uac-r2's session).
- **Dev BFF e95ba7d7a8 LIVE 2026-12-02** (uac-r2; gate 15:25–16:02Z, 0 5xx): includes #3543 (DEF-057 wording now on dev) and #3530. Not #3551.
- **ISS-018 DONE 2026-12-02:** SpaarkeMaster 1.3.4.0 published 2026-12-01 from 30c3880a96 (publish run 46670343203); #2777 closed.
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
- Not started: **112** (Deploy WP4, including the first `sprk_recordprocedures` rollout), **136**, **153**, **160**, **162**, **163** (UAT), **190** (wrap-up); **121** waits for uac-r2 191.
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
