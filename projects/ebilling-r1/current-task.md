# Current Task State

> **Last Updated:** 2026-11-28 ~23:30Z (DEF-072 built on work at f2bb94b961, adversarial review running; PR #3345 open)
> History: `notes/handoff-history/current-task-2026-11-28a.md` (the previous state, verbatim), plus `-2026-11-26a`, `-24a`, `-20a`, `-16a`, `-15a` and `-13a`.

## Owner mode

- "Continue with open work items that are available." Keep `notes/owner-testing-checklist.md` current.
- The owner works over Remote Control. The closing message says what was done and what failed, plus the decisions needed, as questions with reply choices.

## Now — read first

- **DEF-072 #3336 (owner option b) — BUILT, in review.**
  - uac-r2 APPROVED the design 2026-11-28 with four conditions (recorded in `notes/def072-wizard-add-firm.md` section 7): add only for a record with zero firms; the access statement with "This happens now and stays even if you don't finish the invoice."; after the add only the server's `notice` (pending → 095g sentence + Retry, still continues; `firms` null → re-read); one text for every 404 ("You can't add this firm to this record. Ask someone who can edit the record.").
  - Commit **f2bb94b961** on work (not pushed): `InvoiceSubmissionWizard` optional `recordFirms` seam + gate on the File step; new `InvoiceSubmission/RecordFirmAddPanel.tsx`; `internalInvoiceSubmission.ts` `recordFirms` on the 095g routes (body exactly `{add}`, cache dropped after add); `CreateInvoiceWizard` passes it; types in `InvoiceSubmission/types.ts`. Tests: 16 wizard (`InvoiceSubmissionWizard.recordFirms.test.tsx`) + 26 adapter (`internalInvoiceSubmission.recordFirms.test.ts`); two older CreateInvoiceWizard tests now wait for the firm check. InvoiceSubmission + CreateInvoiceWizard suites 329/329, tsc 0, eslint 0. Mutation check: removing the upload gate fails 5 tests.
  - **One adversarial (Opus) review is RUNNING** on 7a78c1ea8c..f2bb94b961. NEXT: fix its F-class findings (scoped re-check only), push, add the commits to PR #3345 (or a new PR), then SEND uac-r2 the PR head for its client-only check (seam, body, texts, external host not passing the seam). Merge needs uac-r2's check AND the owner's go.
  - Checklist **AC** added (not on dev yet; Console gets it on master push; the form launch needs the `sprk_createinvoicewizard` page deploy).
  - Known placement note: the panel parallels the add-in's `AddFirmPanel` (add-in package, not importable here, ADR-012; wizard text differs by uac-r2's condition). Mentioned to the owner; no consolidation planned.
- **PR #3345** (master ← work at 7a78c1ea8c; bound): ISS-058 FormModal/ConfirmModal focus after a busy submit (e461793a12, ed726c0d3e), ISS-036 outcome, DEF-072 design. CI was pending at 22:40Z. Merge needs the owner's go (asked; not answered yet).
- **#3339 MERGED** 2026-11-28 22:00Z at c767c2a663. Console auto-deploy run 46194474779 succeeded: DEF-071 and ISS-055 (Console modals) are live. **Not deployed yet, owner go asked (no answer yet):** pages `sprk_createinvoicewizard` (ISS-057) and `sprk_rulereviewpage` + web resource `sprk_/scripts/apexport_ribbon.js` (DEF-069), via uac-r2, from c767c2a663; the `sprk_ruleset` ribbon-only import (pattern `scripts/ebilling/Deploy-EbillingBillingExportRibbon.ps1`). After those: close ISS-055, ISS-057, DEF-069, DEF-071 and update checklist AB.
- ISS-059 #3344 open (SprkModal return-to-opener lacks the `!doc.hasFocus()` guard; 1-2 h). ISS-036 #2891 closed.
- DEF-070 #3124 closes when checklist AA passes.
- Dev BFF b84fa5f061 (since ~04:15Z 2026-11-28, uac-r2). Page `sprk_invoicereviewpage` from c55b9812d8. SpaarkeMaster 1.3.3.0; before the NEXT export remove `sprk_DocumentDelete.js` from the dev solution.
- Dev reader-role finding: sent to uac-r2 privately; owner: leave it.

## Tasks left (10)

- In progress: **079** (step 10/11 data go, step 9 signed-in half and step 12 UI tests need the owner), **161** (live runs S1/S2 need the owner's OK).
- Not started: **112** (Deploy WP4, including the first `sprk_recordprocedures` rollout), **136**, **153**, **160**, **162**, **163** (UAT), **190** (wrap-up); **121** waits for uac-r2 191.

## Owner-gated, waiting

- Checklists W, X, Y, Z, AA (dev ready); T (iss051 backfill `-Apply`, typed OK + uac-r2 notices); U (waits for spa-r4's SPA deploy); AB part; AC (after merge + page deploy).
- MAT-000113 resubmission; 117 Apply; ISS-042 dev apply; a live full run of `Deploy-EbillingFormsViews.ps1` (DEF-046).
- Stays off: `Ebilling:StoredFileReconcileEnabled` false; 117 Apply off.

## Housekeeping (not urgent)

- Drift check lists 25 index sub-rows without a POML (pre-existing) and 028, 040, 050a, 084d, 093, 113 for evidence review.
- Locked agent worktrees (all pushed) listed in the history file; remove with `scripts/worktree/Remove-WorktreeSafe.ps1` once unlocked. Also `C:\code_files\spaarke\.claude\worktrees\agent-a15b3dc87b2a84c85`. A human should delete C:\wt131a and C:\wt131b.
- Found and left: RuleReview `assignmentPanelFirmPicker.test.ts` fails to load = ISS-033 #2885 (ontology-r1).
- An empty untracked `current-task.md` sits at the worktree root (not ours to delete without looking; it is 0 bytes).

## Standing reminders

- **Live Dataverse writes or role changes:** the owner's OK typed in THIS session; uac-r2 notice before and after; private access findings to uac-r2 by message only, never into the public repo.
- **Deploys:** dev BFF only on the owner's exact-SHA go in uac-r2's session; dev SPA via spa-r4; pages via uac-r2; the Console deploys itself on a master push; solution imports only via `scripts/Import-SolutionScoped.ps1`, never into ACME.
- **Commands:** never `python`, `python3` or `python -`; no `git stash`, no `--no-verify`; master PRs merge as merge commits; auto-merge only on the owner's ask; never run the whole `Sprk.Bff.Api.Tests` or ArchTests (filter, `-- xUnit.MaxParallelThreads=4`); Pester on each file's declared version (5.7.1 / 3.4.0); `MSYS_NO_PATHCONV=1` for `git show ref:.github/...`; .NET `[IO.File]` calls need full paths; `R` is the PowerShell alias for Invoke-History; grep over `src` with `--include` walks node_modules and times out: use the Grep tool.
- **Agents:** at most 4, each with a named model; worktree agents get a named base sha; reviewer briefs forbid checkout/switch/reset/merge/stash in this worktree; remove worktrees only with `Remove-WorktreeSafe.ps1`.
