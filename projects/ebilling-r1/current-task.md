# Current Task State

> **Last Updated:** 2026-11-29 ~19:00Z (PR #3369 merged at 673a698312 with the DEF-073/ISS-060/ISS-061/DEF-075 batch; earlier: #3348 merged at e14c0dab84)
> History: `notes/handoff-history/current-task-2026-11-28a.md` (the state before today's evening), plus `-2026-11-26a`, `-24a`, `-20a`, `-16a`, `-15a` and `-13a`.

## Owner mode

- "Continue with open work items that are available." Keep `notes/owner-testing-checklist.md` current.
- The owner works over Remote Control. The closing message says what was done and what failed, plus the decisions needed, as questions with reply choices.

## Now — read first

- **2026-11-29 owner test round (AA/AB/AC feedback + go-aheads):**
  - DONE: T (ISS-051 backfill) applied on dev: 80 lines / 139 slots, 0 conflict; 17 invoices re-indexed (correlation ebilling-iss022-sweep-20261129T165124Z); uac-r2 BEFORE/AFTER sent. Checklist results: Y W S V D M A Q X R pass; Z untestable; L I not tested; MAT-000113 pass.
  - Filed from the feedback: ISS-060 #3363 (project list uses non-existent columns `sprk_name`/`sprk_referencenumber`; real: `sprk_projectname`/`sprk_projectnumber` — cause of "some records could not be loaded"), DEF-073 #3364 (lookup-only record step, side-pane firm lookup, added firm also = Billing firm), ISS-061 #3365 (double title bar on form launch), ISS-062 #3366 (~2 min wait after submit), DEF-074 #3367 (Invoice Review: command bar + record header, shared grid, one indicator column), DEF-075 #3368 (retire PB-013 FinanceExtraction: dev rows + AI content package).
  - **PR #3369 MERGED 2026-11-29 18:54:53Z at 673a698312** (owner "Yes merge" + "Yes auto-merge"; head e36dabe040). Merge SHA sent to uac-r2 (page deploy, owner's go in its session) and provisioning-r1. Console auto-deploy run 46297897446 SUCCEEDED (dev deploy done 18:59:05Z; ISS-060, DEF-073 a+b, ISS-061 live in the Console). Billing-firm write (DEF-073 c) reaches dev only with the next BFF deploy.
  - (Was: master PR #3369, head 841f6a64ec.) Carries 7513b3eb46 ISS-060, 41458f55ab DEF-073 a+b, 05ca46f71d ISS-061, 211fa94470 DEF-073 c (billing firm when empty; also on replace), 841f6a64ec review fixes (lookup `disableMru`, corrected-invoice header test), dacfce0d3b DEF-075 seed set, docs. Opus adversarial review: no F-class. uac-r2 PASSED 211fa94470 and was told the head. jest 27 suites / 373 pass; tsc clean; CoreRecordFirm 161 pass. Open K items for the owner: K1 billing firm also set by a slot-2 add (not only "no firm before"); K2 no backfill of Billing firm for existing records. Known limit left: missing/duplicate LAWFIRM type row shows the general lookup error with Retry. AFTER MERGE: merge SHA to uac-r2 (page `sprk_createinvoicewizard` deploy, owner's go in its session) and provisioning-r1 (ACME PB-013 delete + L2 redeploy); check the Console auto-deploy run; owner hand check, then close ISS-060/ISS-061/DEF-073 and DEF-072 #3336. The fix/ebilling-def073 agent worktree can be removed with Remove-WorktreeSafe.ps1 (merged).
  - **DEF-074 BUILT on work (2026-11-30): 5c7acdcb9b shared labelled `RecordCommandBar` + `RecordFormHeader` (package 3.3.0), 061447e28a Invoice Review page (command bar, header, footer gone, one indicator column with reviewer-added per D3, sort/filter via `HeaderCellContent`), 617cf2a29f review fixes (disabledFocusable keeps focus = F1; label is the name; indicator role=button).** Opus adversarial review: one F1 (fixed), the rest K. InvoiceReview jest 24 suites / 755 pass, typecheck surface 0; shared RecordCommandBar+RecordHeader 15 suites / 531 pass, tsc + build clean. NOT browser-checked (width of up to 7 labelled buttons in the xl modal; grid height; dark colours). Known limits: Next to decide can pick a line a column filter hides (as count cards); Status sorts alphabetically; hidden "Indicators" header relies on HeaderCellContent's `title`; LinesGrid does not spread the shared cell styles. Follow-up DEF-076 #3392 (DataGrid rowSource with inline columns). **MERGED 2026-11-30: PR #3394 at 8945615fc6** (owner "Yes merge"; auto-merge as merge commit; one CI fix 0afd25116d = seven stale lock files to 3.3.0). Console `deploy-spaarke-ai.yml` ran on it: success. spa-r4 and uac-r2 reviewed the shared command bar: no change. Pages `sprk_invoicereviewpage` (sha256 35a511d4…d18f) and `sprk_createinvoicewizard` (fe341f93…7a11) LIVE from 8945615fc6 (uac-r2, 14:25Z, read back by hash). NEXT: the owner's checklist AD/AC/AB browser checks (the Claude browser pane cannot get a Spaarke sign-in token, so Claude could not check), then close #3367 and the #3369 batch issues. Dev BFF now fe9df633b4 (uac-r2 LIVE ~14:35Z; GATE ~15:07Z; contains #3369; eBilling code = #3394 merge).
  - **ISS-062 FIX BUILT AND REVIEWED, ON THE WORK BRANCH (owner 2026-11-30: "Close early + notify"):** tests pass (shared jest 27 suites / 376, tsc 0, SPA InvoiceSubmitPage 73/73); Sonnet review found no F-class, known limits K1-K5 recorded under ISS-062 in `notes/defer-issues.md`. NEXT: PR #3408 OPEN (owner go 2026-11-30; spa-r4 told: SPA unchanged); merge on the owner's go → Console auto-deploys → send the merge sha to uac-r2 for the `sprk_createinvoicewizard` redeploy → owner checks AE → close #3366. Detail: client-only. The bell notification already exists (task 095b `SubmissionOutcomeNotifier`; it fired for the owner's test, "Invoice INV-12345 accepted"). Edited: `InvoiceSubmission/InvoiceSubmissionOutcome.tsx` (prop `processingNote`, exported `DEFAULT_PROCESSING_NOTE`, testid `invoice-submission-processing-note`), `InvoiceSubmissionResultHeading.tsx` (new `InvoiceResultCloseButton`, label follows the status store: `processingLabel` until terminal), `InvoiceSubmissionWizard.tsx` (props `processingCloseLabel`, `processingNote`), `CreateInvoiceWizard/CreateInvoiceWizard.tsx` (both usages pass exported `INTERNAL_PROCESSING_NOTE` + "Close"). Tests: new `InvoiceSubmission/__tests__/InvoiceSubmissionWizard.closeEarly.test.tsx`; 2 added in `CreateInvoiceWizard/__tests__/CreateInvoiceWizard.test.tsx`. No package version bump (additive). NEXT: run jest on InvoiceSubmission + CreateInvoiceWizard + external-spa InvoiceSubmitPage, tsc, then one Sonnet review, commit, PR (owner's go), Console auto-deploys; the form launch page `sprk_createinvoicewizard` needs a uac-r2 redeploy. Add a checklist item (AE).
  - ISS-062 MEASURED 2026-11-30 (defer-issues ISS-062 table; comment on #3366): ~72 s submit → terminal; Content Understanding ~36 s (incl. a ~22 s service Retry-After), coding ~10 s (2 chunks serial), after-commit ~9 s. Owner to pick (a) close-on-Received + notify, (b) parallel chunks, (c) cap Retry-After, (d) after-commit move.
  - The DEF-073 agent worktree is deregistered from git; its folder `C:\code_files\spaarke\.claude\worktrees\agent-a874f5ad26b700087` could not be deleted (Permission denied, a locked file) — a human deletes it.
  - DEF-074 design SAVED: `notes/def074-invoice-review-layout.md` (b82bc411fa). Verdict: keep the local grid + shared `HeaderCellContent` for sort/filter (shared DataGrid needs 4-5 extensions + a config record; file a DataGrid follow-up); extend `RecordCommandBar` with a labelled variant; new shared `RecordFormHeader`. D1 DECIDED 2026-11-30: grey out (EB-D-269). D2 DECIDED 2026-11-30: plain button (EB-D-270). D3 DECIDED 2026-11-30: "Added by reviewer" moves into the indicator column (EB-D-271). All three decided: the build is unblocked.
  - DEF-075: seed set merged (673a698312). provisioning-r1 (owner's OK in its session, 2026-11-29): ACME PB-013 deleted (read-back 404, node cascaded, shared actions/skill kept); dev L2 redeployed from d9df7b56e6, all checks pass, new stamps no longer get PB-013. Dev: owner "delete if not needed"; reference check clean; playbook deleted 2026-11-30 01:06:33Z (204), node cascaded, read-back 404 for both; uac-r2 BEFORE/AFTER sent. **DEF-075 DONE, #3368 closed.**
  - 2026-11-30: **dev BFF 5d7286a9bb LIVE** (uac-r2, owner's go in its session; contains 673a698312 → DEF-073 c billing-firm write is on dev). `RecordRuleSetRetireSweep__Apply=true` set 03:52:47Z (117 Apply DONE). Rollback BFF 5fb5cfb389 + remove the setting. Confirmed to uac-r2: dev has 0 rule sets and 0 assignments, so a run changes nothing; the job is registered disabled (runs only on the admin trigger or an enabled cron). uac-r2 GATE PASS (30 min from 03:53Z: 0 5xx, healthz 200); its two job findings #3390/#3391 are uac-r2's, not this build's.
  - 117 Apply: dev has 0 rule sets and 0 assignments (no effect today). **Owner gave uac-r2 the go in its session ("Yes, at next deploy").** uac-r2 sets `RecordRuleSetRetireSweep__Apply=true` right after the next verified dev BFF deploy (exact SHA still the owner's to name there) and tells us; rollback = remove the setting (report-only).
  - ISS-042: nothing to apply (on the dev BFF since 2026-11-24; firm labels show after spa-r4's portal deploy).
  - 079 step 10: no UI creates a Procedure / version / file / draft (BFF routes only, `ProcedureEndpoints.cs`); needs a signed-in billing admin → owner choice (script with the owner's own device-code sign-in, or wait for an admin UI).
  - 161: data scripts are PowerShell, but scoring/rendering is Python (never run here) → owner choice. Run after 079 step 10.
  - Deploy-EbillingFormsViews full run: owner OK, holding until the feedback fixes settle.

- **DEF-072 #3336 (owner option b): MERGED 2026-11-29 00:41Z, PR #3348, merge commit e14c0dab84** (head c8833e03da; owner "Yes merge"; uac-r2 passed the head and accepted the re-read/POST race as a known limit, recorded in the PR).
  - uac-r2 confirmed the merged source matches the reviewed head (same patch ids, 20 files identical) and its page-redeploy pre-check is clean; it is asking the owner for the page go in its session. Console auto-deploy run 46207638756 from the push: succeeded (DEF-072 live in the Console on dev).
  - Page `sprk_createinvoicewizard` LIVE on dev from e14c0dab84 (uac-r2, owner's go in its session; published 01:40:28Z, sha256 2ac5e003…c2f5, 1,027,743 B). Rollback = the 486146eb53 build kept by uac-r2 in C:\wtpg35.
  - NEXT: the owner's hand check, checklist AC; close #3336 when it passes.
  - The DEF-069 ribbon script (5393a37335) went in with this PR; the ribbon itself was already applied on dev.
- **#3339 + #3345 (master 486146eb53): ALL LIVE on dev 2026-11-28.**
  - Console: run 46198671270.
  - Pages `sprk_createinvoicewizard` and `sprk_rulereviewpage` and web resource `sprk_/scripts/apexport_ribbon.js`: deployed by uac-r2 at 23:11Z, read back by hash. Rollback hashes are in uac-r2's message.
  - Rule Set ribbon-only import applied and verified ~23:14Z by `scripts/ebilling/Deploy-EbillingRuleSetRibbon.ps1`. The script is new at 5393a37335 (on work, goes with the next PR). uac-r2 was notified before and after.
  - Closed: ISS-055 #3262, ISS-057 #3334, DEF-071 #3335, ISS-058 #3343, DEF-069 #3112. Checklist AB is ready for the owner's hand check.
- ontology-r1 fixed master's `IRecipient` tsc break in #3347 (auto-merge).
- ISS-059 #3344 open (SprkModal return-to-opener lacks the `!doc.hasFocus()` guard; 1-2 h). DEF-070 #3124 closes when checklist AA passes.
- Dev BFF 5fb5cfb389 (uac-r2, live 2026-11-29 03:34Z; contains the 095g firm routes AC needs). SpaarkeMaster 1.3.3.0; before the NEXT export remove `sprk_DocumentDelete.js` from the dev solution.
- Dev reader-role finding: sent to uac-r2 privately; owner: leave it.

## Tasks left (10)

- In progress: **079** (step 10/11 data go, step 9 signed-in half and step 12 UI tests need the owner), **161** (live runs S1/S2 need the owner's OK).
- Not started: **112** (Deploy WP4, including the first `sprk_recordprocedures` rollout), **136**, **153**, **160**, **162**, **163** (UAT), **190** (wrap-up); **121** waits for uac-r2 191.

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
