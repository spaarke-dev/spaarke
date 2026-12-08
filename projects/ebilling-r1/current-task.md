# Current Task State

> **Last Updated:** 2026-12-08 (task 202 in progress in C:wt202; #3915 auto-merge waiting)
> History: `notes/handoff-history/current-task-2026-12-08a.md` (state before task 202), `notes/handoff-history/current-task-2026-12-07a.md` (done items through 2026-12-07), `notes/handoff-history/current-task-2026-12-02a.md` (state through 2026-12-01), plus `-2026-11-28a`, `-26a`, `-24a`, `-20a`, `-16a`, `-15a` and `-13a`.

## Owner mode

- "Continue with open work items that are available." Keep `notes/owner-testing-checklist.md` current.
- The owner works over Remote Control. The closing message says what was done and what failed, plus the decisions needed, as questions with reply choices.


## Now — read first

- **ACTIVE: TASK 202 (EB-D-278, ISS-068 #3935; FULL, sonnet/high, directional).** It fixes To Do Generation Rule 4. The owner chose "Keep and fix" on 2026-12-08. uac-r2 agreed the same day, with conditions, recorded in `notes/202-todo-rule4.md`; we build it and uac-r2's gate reviews the PR.
  - **PR #3942 is APPROVED by uac-r2's gate at head bd43ddd1e9** (https://github.com/spaarke-dev/spaarke/pull/3942).
    - Conditions: Router and Client lint green on that head. A new head means uac-r2 re-checks only that diff.
    - Nit: a double blank line after ProcessPendingInvoicesAsync; fix it only if Format flags it.
    - The owner said "Yes, merge when green" on 2026-12-08, and auto-merge (`--merge --auto`) is set at bd43ddd1e9. Do NOT push to the branch.
    - Once it merges, send the master SHA to uac-r2. It goes into candidate 67; the deploy needs the owner's go in uac-r2's session. After that, checklist AL (task 199) can run.
    - Branch `fix/ebilling-todo-rule4`, base b7d4725341. Worktrees C:\wt202 (branch) and C:\wt202m (detached master, used for the publish delta) are still present.
  - **Done:**
    - Code and tests: 127/127 filtered; ArchTests 124/124.
    - Publish delta: +3,210 bytes, file counts the same.
    - One Opus adversarial review: no runtime defect. Its 2 test findings are fixed, and the approver reads now fail closed instead of paging.
    - Known limits are in `notes/202-todo-rule4.md`.
    - uac-r2 has the PR number and was asked to OK the fallback dedup and the old to-dos left after deploy.
  - **NEXT:**
    1. uac-r2 gate review. Fix any finding on the branch; no auto-merge is set yet.
    2. The master merge needs the owner's go (`gh pr merge 3942 --merge --auto`).
    3. After the merge:
       - TASK-INDEX 202 ✅ with the SHA, POML completed, portfolio sync;
       - close #3935 and set ISS-068 Done;
       - remove C:\wt202 and C:\wt202m via Remove-WorktreeSafe (PowerShell);
       - dev arrives with uac-r2's next BFF candidate.
  - **Item 4 is OPEN with the owner:** should an approver's Rule 4 to-do be closed once the invoice leaves In Review? It was asked in the last wrap-up. uac-r2 supports it, scoped: only Rule 4-generated open to-dos, state only, system work through the owned-child path. If the owner says yes, add it to 202, or as 202b if the PR is already open.
- **PR #3915 (task 200):** auto-merge set at tip 2cd0c4f4a9 on the owner's renewed go. Do NOT push to it.
  - After merge: TASK-INDEX 200 ✅ with the SHA, checklist AM with the SHA.
  - Ask the owner for the dev deploy go (pcf-deploy, own solution, Import-SolutionScoped).
  - Form placement on Matter and Project: the control is the only content of `tab_billing_section_financials` with showlabel false, and the two Matter SubgridRollup handlers are removed in the same change. Otherwise the form XML goes to task 153.
  - UI test including dark mode; remove C:\wt200 via Remove-WorktreeSafe; POML 200 completed; portfolio +1; tell uac-r2.
- **Filed today:**
  - ISS-067 #3934: the invoice create builder is invisible to the owner census. Fix after data-onboarding-r1's master PR merges: const table name, ownerid refusal with a seeded proof, OwnerSeam entry, test callers, delete the baseline entry. Their baseline reason cites #3934.
  - ISS-068 #3935: task 202.
- **Peers:**
  - data-onboarding-r1 sends its master PR number when it opens (it waits on their owner). We review the stored-file and census parts.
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
  - AL testing after a uac-r2 candidate carrying 3b22ef8c0d.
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
