# Current Task State — ebilling-r1

> **Last Updated:** 2026-12-30 21:50Z (three of four defects merged and in dev build 117; #4300 at its final head in CI; #5004 billing part ready)
> Everything older, verbatim: `notes/handoff-history/current-task-2026-12-22a.md`. Standing rules: project `CLAUDE.md` sections 3, 5 and 6.

## ACTIVE NOW (2026-12-30): the four defects #4351, #4003, #3859, #4300

- **Owner, 2026-12-30: "Fix the four defects"**. One PR per defect, worktrees from origin/master 3e1fbeae9e. The browser pane is signed in as the OWNER now: only look.
- **#4351** PR #5006 MERGED, issue closed, LIVE on dev in build 117 (21:06Z). Looked 21:10Z, reading only: Invoice Review opens, INV-0112-1 and Tennant INV-2025-78232 fine; INV-0015 has no approvers because its matter is gone (404), old test data. Not checked: a blocked submission (dev has none), the Console invoice card date (would open saved tabs of the owner). Coordinator and uac-r2 told. ISS row for #4351 in `notes/defer-issues.md` still to update.
- **#5004** (unanswered rights read before closing Signals): ontology-r1 does the decision-route part now (branch `fix/ontology-5004-unanswered-rights`); do NOT change DecisionCallerRights.cs, DecisionActionExecutors.cs or DecisionCommitService.cs meanwhile. We check its one line in HumanDecisionSignalClose.cs before it merges. OURS after that merge: approve, reject/return, line decisions, override and assign firm (check its mapping) each answer `DecisionCallerRefusal.Unavailable` with a nothing-was-written code the page does not read as "saved in part" (also not FailedStep "signal-rights"), then the token form `DecisionCallerRights.CallerHoldsAsync` returns null for not answered; a missing token stays a refusal. Use the probe's `GetCallerRightsForAuthorizationGateOrUnknownAsync`, NOT `GetCallerRightsForRecordsOrUnknownAsync` (it reads a 404 as "not answered": try again for ever; uac-r2). uac-r2 reviews (full SHA).
- **For the owner to delete:** `C:\wt5004` (half-made by us, nothing in it but repo files; NOT `C:\code_files\wt5004`, which is ontology-r1's), `C:\wt4003` (half removed, everything on master; command given), besides sz83, wt196f, wt207.
- **#4003** DONE: merged, form live on dev 2026-12-30 18:20Z and checked in the open form (only looked), issue closed, ISS-070 updated.
- **#3859** PR #5017 MERGED (0e568ee74c). Coordinator has the SHA and the steps: dry run done 19:47Z, exit 0: 18 invoices + 180 billing events at 00:00Z, one form entry at 05:00Z (INV-0112-1, 2026-12-11, midnight Eastern: right as it is), so NO corrections file; answered. It runs -Apply and -Verify after Console build 117 is live (dry run again just before). Doc `docs/data-model/sprk_invoice-date-columns.md` section 3.1; the owner's "Yes, change both" is dev only. Then fill its section 5, close #3859 / ISS-065. The SpaarkeMaster Entity.xml change waits on branch `fix/ebilling-3859-package-source` (0024f63db3; merge master in first): PR only when the coordinator says the ACME commit is named. Every other environment needs the owner's own go, before a package import too. Worktree `C:\wt3859` is being removed.
- **#5004, billing part** (branch `fix/ebilling-5004-billing-rights`, `C:\wt5004b`, on top of #5022's head e78a9578a9; not pushed): BUILT (0e5fceb0aa server, cb7f46c375 page tests). An unanswered rights check is 503 with a `...check_unavailable` code per service; 403 stays for a missing right or token; paths where an earlier attempt may have saved something say so or keep `...incomplete`/`ebilling.blocked.unavailable`. 3147 tests of the touched classes pass (40 failed on the old files), 192 page tests. Adversarial review done: no fail-open; its two findings fixed (3c61d89294), and the same wording at the invoice lock (next commit); 554 SubmissionOverride tests pass. The identity question is split to #5028 (uac-r2 reviews; not started). Then: after #5022 merged take master in, push, PR (Closes #5004), uac-r2 full SHA + ontology-r1. PR text: a real refusal now takes about 1.6 s longer (the gate asks again); publish size not measured.
- **#4300 + #984** PR #5022 (`C:\wt4300`), head baea687b26e3517942b1c9edf3a034b2221e5782, pushed 21:45Z, in CI. Since e78a9578a9: `ProcessingLockHeartbeat` (extracted from DocumentContainerRelocator) renews the lock in six handlers (75e0b2b58f, 688f5d690b; Codex comment answered and resolved), jobs.md + ADR-004 (825a1affde), master merged. NEXT: CI green -> read the logs for "Failed!" -> send uac-r2 the full SHA (mention: the relocator now uses the extracted heartbeat; a duplicate of a job longer than about 3 minutes can end Failed with MaxAttempts 3) -> merge. ontology-r1 AGREES at e78a9578a9, a clean merge of master keeps it (Services/Signals unchanged since); messaging-r4 agrees (its files unchanged) and does its own handler in #5037. After the merge send the landed SHA to ontology-r1, messaging-r4, uac-r2, the coordinator (old and new builds do not see each other's locks) and IP module design review (PR #5024 also changes CoreAncestorStampReconciliationJob.cs); close ISS-075; remove the worktree in the background. #5035 filed (second processed check under the lock), not started.
- **#4482 (ISS-085) is CLOSED**: PR #4841 (5c23b8f816) live on dev in build 112, five actions checked 2026-12-30. PR #4939 merged (771bf933dc). The Procedures page and forms do not show the person yet; the owner has been told.
- **#3763, damaged AI instructions:** our five dev rows were restored 2026-12-29 19:31Z on the owner's go and read back equal to the repo files. Not tested: a real action run since. Dev line codes, firm notices and drafted rules from November until then were made without constraints; the 054 evaluation stands. 161 S1/S2 and 162 can use dev again.
- Upload in the Procedures page from the browser pane: the page is in a frame, so set the file on a temporary input in the top page and hand it to the frame's own file input.
- Browser check 2026-12-28 (read only): the Billing tab on PRJ-000055 is right in light mode; dark mode not checked.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Task** | Task 196 (Procedures page) is open for the ribbon only |
| **Status** | PR #4642 merged and LIVE on dev (build 101, 2026-12-25). Browser check passed 2026-12-27: Procedures page, Invoice Review, Financials and Accruals sections on a matter (light mode) |
| **Task 196** | #4570: both forms now show "Manage in Procedures page"; New, Deactivate and Delete are still offered on them. The coordinator knows. The owner said "later" about Regenerate ribbon metadata: do not ask again. Recheck forms, grid and subgrid with cleared site data on the coordinator's message; send uac-r2 the result; then close 196 (POML, TASK-INDEX, checklist, portfolio sync) |
| **Next Action** | "Next action" in the section above |

- **#4351 stays open.** Ours there: `SubmissionOverrideService` and `EbillingOverridePrivilege`. When `FinanceAuthorizationFilter` is next touched, add a test for the caller's cancellation at step 0 (uac-r2).
- Test records on dev, ours: "TEST AT Guideline 2026-12-23", "TEST AT Rate card 2026-12-23" (Procedure Retired 2026-12-30; a new publish test needs a new marked Procedure).

## Open work

- **#4531 (ISS-090) is MERGED**: PR #4567, merge commit 1d7c008fdf23980a0c3b759240c9327139d16937, both reviewers AGREE, CI clean. LIVE on dev and checked 2026-12-23. The test Procedure "TEST AT Guideline 2026-12-23" now has a Draft version 2 with one edited rule. Known limit: a list row whose Procedure link was not returned (created between two reads, or not readable in Dataverse) shows the older scope.
- **Ribbon check:** done in PR #4616. `-Verify` does not compare the stored rows; the dry run (no switch) does.
- **PR #4460 (ISS-082, #4452)** MERGED as 603949dc896408e9b42c3c72fe55aa2b076eb0b8 on the owner's go; LIVE in build 97. #4452 closed 2026-12-23, checked on DEV.
- **PR #4470 (ISS-084, #4466)** MERGED as ca078b4984db2016b05ecf451d63fc56c8705fd5 by ontology-r1, on the owner's go given in its session; LIVE in build 97. #4466 closed 2026-12-24.
  - Then the live role step in uac-r2's session (`-WhatIf`, a plain run on the owner's go there, `-Verify`), once build 97 runs on dev. Customer order: control plane with #4470, then the SpaarkeMaster release with the role, then the BFF.
- **ISS-083 (#4465) and ISS-084 (#4466)** CLOSED 2026-12-24 after the dev check. Known limits: a delete keeps the version's file and the Pending timekeepers; who deleted is only in the log; the template download and a new version of a Rate card Procedure with a published card were not checked in the browser. Other environments: the customer order in the #4470 line.
- **ISS-095 (#4602):** OWNER CHOICE 2026-12-24: warn before publish (it concerns only the master rate card version, no other record). PR #4606.
- **ISS-080 (#4432)** PR #4443 merged as 6dac9a3139, NOT live. uac-r2 runs the owner-team script and the build on the owner's gos in its session. Do not test Procedure create before its LIVE notice. #4432 stays open for the page title shown on a definite failure.
- **Filed 2026-12-22:** ISS-085 (#4482, closed 2026-12-30), ISS-086 (#4483, Read on the version for dates, publish and retire), and the same timeout filter in `StoredFileService.TryReadRowAsync` (issue number in `notes/defer-issues.md`, ISS-087). ISS-088 (#4489): a no-answer on the first rights question reads as a missing right; own PR, with #4351. ISS-089 (#4496): wrong text on a refused rate card publish.

## After uac-r2's LIVE notice

1. Checklist AT passed on dev 2026-12-23 (create, version, upload, draft, review, publish, form button, Rate card Procedure).
2. Then the temporary dev test access is removed, on the owner's word, through uac-r2. Details are only in the shared session notes, file `ebilling-r1-temp-dev-access.md`; never write them in the repo.
3. PR #4570 live and checked on dev, then close 196: POML, TASK-INDEX, checklist, portfolio sync.

## Open owner questions

- (Settled 2026-12-30) The owner chose the four defects; tidying the backlog (about 50 open issues) comes after.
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
