# Current Task State — ebilling-r1

> **Last Updated:** 2026-12-29 (#4482 waits for the publish test)
> Everything older, verbatim: `notes/handoff-history/current-task-2026-12-22a.md`. Standing rules: project `CLAUDE.md` sections 3, 5 and 6.

## ACTIVE NOW (2026-12-28): #4482, who published / re-dated / retired is not recorded

- **Owner, 2026-12-28: "Yes, fix it first"** (before the ACME release). provisioning-r1 was told to hold the release cut until this is merged; it wants the exact tables and files, then the merge commit. PR #4798 (package source) is merged as 8819e50e06.
- Worktree `C:\wt4482`, branch `feat/ebilling-publish-actor` from master 286edf0c59. **Nothing committed yet.**
- **Design:** the person (systemuser, live, from `FinanceAuthorizationFilter.EvaluateStepZeroAsync` through `ProcedureEndpoints.CallerPersonAsync`) and the UTC time go into the same conditional update as the change. No person: 403, nothing written. The services take a required `Guid personId`. Columns: `sprk_procedureversion` publishedby, dateschangedby/on, retiredby/on (publishedon existed); `sprk_procedure` retiredby/on; `sprk_ratecard` publishedby/on. Optional, audited, not secured; no backfill. The columns must exist in an environment BEFORE the BFF build.
- **Written in C:\wt4482** (see `git log` / `git status` there): the server change; the package source with nine new columns, ten locked columns (the nine plus `sprk_procedureversion.sprk_publishedon`), profile rows and Assign hides on `sprk_procedure` and `sprk_ratecard`; the column script; the lock target `ProcedurePeople` in `scripts/Set-DocumentPointerFieldSecurity.ps1` with entry point `scripts/ebilling/Set-EbillingProcedurePeopleFieldSecurity.ps1`; three membership exclusions with ADR-034 text and both cache versions raised; docs; tests.
- **Independent review done (one Opus pass): four fix-now findings, all fixed** (owner census entry for RateCardImportService, registry pins, native-create-surfaces.json, chat refusal wording).
- **Test state 2026-12-28:** affected server tests 20018 passed, 3 failed: two expectations (rate card "publish again" seeding; ISS-084 wording for `sprk_ratecard`) being fixed, one timing test (`RecordCreationServiceMappingSeamTests...OverlapsTheMappingReads`) to rerun alone. Golden file regenerated: calls in both files unchanged; six old multi-key combinations replaced. Pester: ribbon 19, locks 21, columns 9 pass; surfaces rerun running. ApExport jest (`ribbonScript`) changed, not run yet (needs node_modules in the worktree).
- **OWNER GO FOR DEV, relayed by uac-r2 2026-12-28: "Yes, all three"** (to: columns and lock on dev, among three changes; the option to leave "published on" unlocked was offered and not taken). `sprk_publishedon` IS locked; this replaces the DEF-061 choice. DEV only. uac-r2 runs the column script and the lock itself, after its AGREE at the full SHA; I send the SHA.
- Live dry runs on dev, old and new lock script: "no difference" for DocumentPointers and InvoiceFamilyLinks. Reruns of the three failed tests: 836 passed. Committed in C:\wt4482 as c3330e69b3 + merge 160cd23057, not pushed. ArchTests waiting for their turn; publish size: master 42.10 MB, branch pending. PR text: scratchpad `pr4482.md` (fill ARCH_RESULT and SIZE_RESULT).
- **Order after a yes:** PR reviewed (uac-r2 AGREE and ontology-r1 at the full SHA) -> columns on dev -> the lock's real dry run must equal the list -> lock -> -Verify -> the BFF running on dev still publishes a marked test version -> the build that writes the new columns. All dev runs through the release coordinator.
- **provisioning-r1** has the planned list and the answer on the older ACME build (6dfc10772c writes only sprk_publishedon, same grant as sprk_status); owed: the final list and the merge commit.
- **PR #4841, head 1dc539da5ac1f2c049bb48404d14dfa7db1b550c** (merge of master 2a0efe2a6b; one conflict, the target list in `Set-DocumentPointerFieldSecurity.ps1`, both sides kept; otherwise our diff is unchanged). uac-r2 and ontology-r1 AGREE at this head, CI clean. The merge waits only for the publish test below. uac-r2: before the merged lock script is used outside dev, one `-Verify` for ProcedurePeople on dev must exit 0: DONE 2026-12-29, PASS, exit 0 (tell uac-r2 with the publish test). Local ArchTests at this head: 5,275 passed.
- **Dev, 2026-12-28:** nine columns and the lock (ten columns, 20 profile rows) applied by uac-r2, both -Verify passed 20:46Z. Build 109 (edbca08cb350) is live since 2026-12-29 02:19Z and does not write the new columns.
- **NEXT: my publish test on build 109**, only as Test User 1 in the browser pane (the pane is on the owner's account; asked for the sign-in). Publish version 2 (7d19337a-3813-4a8c-9506-5121290846d7, Draft, no effective-from; its card 69aac8fc-54fb-4496-b28c-cd34f3bd195c is a Draft with two rates) of "TEST AT Rate card 2026-12-23". Check: publishing works, Test User 1 can read "Published On", the new person columns stay empty. Result to uac-r2. Then merge (`--match-head-commit`, `--merge`), landed SHA to uac-r2, provisioning-r1 and the release coordinator.
- **After the first dev build with #4841:** check the four actions with own marked records, showing the person; result to uac-r2, provisioning-r1, coordinator.
- **Follow-up PR after the merge: WRITTEN, committed locally only, `C:\wt4482m`, branch `feat/ebilling-4482-followup`** (wording agreed with uac-r2; touches Services/Signals, so ontology-r1 reviews). Merge master in, push and open it once #4841 is on master. Content: (1) the #4482 row in `SPAARKE-SOLUTION-RELEASE-PROCESS.md` says solution first, BFF second, but `scripts/Deploy-Release.ps1` runs BFF (2), worklist row (2b), SpaarkeMaster (3), and that order is binding where the old worklist row still exists (D-185). BFF first is safe: the new columns are only written, so until the import finishes publish, re-date and retire fail and change nothing. Add that line. (2) the comment in `ProcedureResolver.ReadVersionsAsync` must say that the BFF's application user needs read on the secured `sprk_publishedon`, else it comes back empty without an error.
- **#3763, damaged AI instructions: our five dev rows RESTORED 2026-12-29 19:31Z** on the owner's go ("Yes, restore them"), with the script from 46a393baa1; read back equal to the repo files, 49 of 49 constraints. Not tested: a real action run since. Dev results from November until then (line codes, firm notices, drafted rules) were made without constraints; the 054 evaluation used the repo files and stands. 161 S1/S2 and 162 can use dev again.
- **#4913 (ours):** three Pester 3.4 suites ran in no CI job. Line 357 is fixed on master (35b1c51131, PR #4914). The CI step (Pester 4.10.1 on Linux, in `rules-script-tests`) is committed locally on `feat/ebilling-4482-followup`, because #4841 changes the line above it; 196 of 196 pass locally with 3.4, 4.10.1 on Linux is first tried by CI. That branch also has the help line ontology-r1 asked for, and has head 1dc539da5a and master merged in. Close #4913 when the follow-up PR lands.
- Afterwards remove `C:\wt4482` and `C:\wt4482m` with the safe script.
- Browser check 2026-12-28 (owner's account, read only): the Billing tab on PRJ-000055 is right in light mode; dark mode not checked.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Task** | #4482 above; task 196 (Procedures page) is open for the ribbon only |
| **Status** | PR #4642 merged and LIVE on dev (build 101, 2026-12-25). Browser check passed 2026-12-27: Procedures page, Invoice Review, Financials and Accruals sections on a matter (light mode) |
| **Task 196** | #4570: both forms now show "Manage in Procedures page"; New, Deactivate and Delete are still offered on them. The coordinator knows. The owner said "later" about Regenerate ribbon metadata: do not ask again. Recheck forms, grid and subgrid with cleared site data on the coordinator's message; send uac-r2 the result; then close 196 (POML, TASK-INDEX, checklist, portfolio sync) |
| **Next Action** | The NEXT line above |

- **#4351 stays open.** Ours there: `SubmissionOverrideService` and `EbillingOverridePrivilege`. When `FinanceAuthorizationFilter` is next touched, add a test for the caller's cancellation at step 0 (uac-r2).
- Test records on dev, ours: "TEST AT Guideline 2026-12-23", "TEST AT Rate card 2026-12-23" (draft version 2 7d19337a-3813-4a8c-9506-5121290846d7 with draft card 69aac8fc-54fb-4496-b28c-cd34f3bd195c).

## Open work

- **#4531 (ISS-090) is MERGED**: PR #4567, merge commit 1d7c008fdf23980a0c3b759240c9327139d16937, both reviewers AGREE, CI clean. LIVE on dev and checked 2026-12-23. The test Procedure "TEST AT Guideline 2026-12-23" now has a Draft version 2 with one edited rule. Known limit: a list row whose Procedure link was not returned (created between two reads, or not readable in Dataverse) shows the older scope.
- **Ribbon check:** done in PR #4616. `-Verify` does not compare the stored rows; the dry run (no switch) does.
- **PR #4460 (ISS-082, #4452)** MERGED as 603949dc896408e9b42c3c72fe55aa2b076eb0b8 on the owner's go; LIVE in build 97. #4452 closed 2026-12-23, checked on DEV.
- **PR #4470 (ISS-084, #4466)** MERGED as ca078b4984db2016b05ecf451d63fc56c8705fd5 by ontology-r1, on the owner's go given in its session; LIVE in build 97. #4466 closed 2026-12-24.
  - Then the live role step in uac-r2's session (`-WhatIf`, a plain run on the owner's go there, `-Verify`), once build 97 runs on dev. Customer order: control plane with #4470, then the SpaarkeMaster release with the role, then the BFF.
- **ISS-083 (#4465) and ISS-084 (#4466)** CLOSED 2026-12-24 after the dev check. Known limits: a delete keeps the version's file and the Pending timekeepers; who deleted is only in the log; the template download and a new version of a Rate card Procedure with a published card were not checked in the browser. Other environments: the customer order in the #4470 line.
- **ISS-095 (#4602):** OWNER CHOICE 2026-12-24: warn before publish (it concerns only the master rate card version, no other record). PR #4606.
- **ISS-080 (#4432)** PR #4443 merged as 6dac9a3139, NOT live. uac-r2 runs the owner-team script and the build on the owner's gos in its session. Do not test Procedure create before its LIVE notice. #4432 stays open for the page title shown on a definite failure.
- **Filed 2026-12-22:** ISS-085 (#4482, who published is not recorded; before a customer), ISS-086 (#4483, Read on the version for dates, publish and retire), and the same timeout filter in `StoredFileService.TryReadRowAsync` (issue number in `notes/defer-issues.md`, ISS-087). ISS-088 (#4489): a no-answer on the first rights question reads as a missing right; own PR, with #4351. ISS-089 (#4496): wrong text on a refused rate card publish.

## After uac-r2's LIVE notice

1. Checklist AT passed on dev 2026-12-23 (create, version, upload, draft, review, publish, form button, Rate card Procedure).
2. Then the temporary dev test access is removed, on the owner's word, through uac-r2. Details are only in the shared session notes, file `ebilling-r1-temp-dev-access.md`; never write them in the repo.
3. PR #4570 live and checked on dev, then close 196: POML, TASK-INDEX, checklist, portfolio sync.

## Open owner questions

- Asked 2026-12-26, open: start #4351, #4003, #3859, #4300, or first tidy the backlog.
- (Settled 2026-12-23) Merging own finished PRs needs no owner go: root `CLAUDE.md` section 6 on master. Conditions: every check green, unit-test verdict pass, reviews done at the head commit. Tell the owner afterwards.
- ISS-081 (#4433): who may open the Spaarke Administration app. Can wait.
- Owner checks on dev: ISS-076 (#4301, Rule Review) and task 201 (Copilot matter finance alerts); close both once accepted.
- 079 step 10 and 161 (live runs); billing firm K1 and K2; #3805; #3925 (provisioning-r1).

## Tasks left

- In progress: 079, 161, 196, 201 (owner check). Not started: 112, 136, 153, 162, 163, 190. `TASK-INDEX.md` is the source.
- Later: #4351 (503 on a probe fault, uac-r2's two passes); ISS-079 (#4362) at the next reseed; ISS-067 (#3934) after data-onboarding's PR; task 200's UI test (AM) and close.

## Local test runs

- Take turns with `Spaarke.ArchTests` on this PC (system monitor, owner's OK, 2026-12-23): start only when no other `testhost.exe` runs it; after about 30 minutes' wait, go ahead once 12 GB of RAM is free. Still run every test; never stop another session's run.

## Housekeeping

- `C:\wt160e` stays while PR #3805 is open. For the owner to delete (the app blocks it; commands given): `C:\sz83`, `C:\wt196f`, `C:\wt207` (repo files only).
