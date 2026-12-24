# Current Task State — ebilling-r1

> **Last Updated:** 2026-12-24 (context-handoff)
> Everything older, verbatim: `notes/handoff-history/current-task-2026-12-22a.md`. Standing rules: project `CLAUDE.md` sections 3, 5 and 6.

## ACTIVE NOW (2026-12-24): PR for #4489 + #4351 + #4484

- **Where:** worktree `C:\wt083`, branch `fix/ebilling-4489-fault-not-missing-right`, from master 3e7d9158e6. A question Dataverse did not answer is `system_failure`, never a missing right.
- **Agreed with uac-r2:** 403 `system_failure` for both questions (it replaces its 503 of 2026-12-15 on #4351; note that on the issue). It reviews the exact head once CI is clean.
- **Done:** code, tests, one independent Opus review (findings 1 to 5 fixed). An earlier run: 22,340 passed, 2 failed, both fixed since.
- **NEXT, in order:** read the last server run and the two page runs (Invoice Review, Procedures); run ArchTests in turn; measure publish size against a fresh master build; merge master in; push; open the PR (list the clients that change their text; name the create catch in `StoredFileService` left as is on purpose); bind it; send uac-r2 the head when CI is clean; after the merge close the three issues, note on #4351 that `RecordRouteAccessAuthorizationFilter`, `PlaybookAuthorizationFilter` and our `SubmissionOverrideService` / `EbillingOverridePrivilege` still ask the yes/no question; remove `C:\wt083` with the safe script; give the coordinator a deploy request (BFF, `sprk_invoicereview`, `sprk_procedurespage`).
- **Commits in `C:\wt083`** need the formatter on PATH: `PATH=/c/code_files/spaarke-wt-ebilling-r1/node_modules/.bin:$PATH git commit`.
- **For the owner to run (the app blocks it):** delete the leftover folders `C:\sz83`, `C:\wt196f`, `C:\wt207` (checked: repo files only).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Task** | 196 — Procedures page (FULL). Page, sitemap entry and form button are live on dev; the fixes found by the owner's test are in review |
| **Step** | Step 6 (read-only forms, PR #4562) is LIVE on dev and checked in the browser 2026-12-23: both forms locked, version Assign gone, the Procedure form's button works. Two faults found: the version button never shows (display rule false on a read-only form) and "+ New" opens a blank locked form. Fix is PR #4570, MERGED as febf5ce7b1001bebd682029efc4e08f57f81ad01; both ribbons imported on dev and the coordinator's verify passes 8 of 8 (07:37Z 2026-12-24), but the APP still used the old ribbon in the test browser at 07:40Z (Command checker, `&ribbondebug=true`: FormExisting rule InvertResult=false; New still on the Procedure form and grid). Cause (coordinator, 07:49Z): the server's app ribbon feed (GetClientMetadata) is still old; `-Verify` reads RetrieveEntityRibbon, a separate copy. The coordinator asked the owner to run Command checker > Regenerate ribbon metadata; nobody re-imports or publishes the ribbons. The owner answered "later" (2026-12-24): do not ask again; the feed was still old at 13:08Z. NEXT, on the coordinator's message: recheck both forms, grid and subgrid in a browser with cleared site data (the metadata version may not move, so saved copies stay old). `-Verify` reads the app feed too since PR #4616 (3ebc5a3fdb); at 16:12Z both tables still fail on the app feed only. When live, check in the browser: the version button shows for a reader and not on a blank form; New is gone on the Procedure's form, home grid and subgrid; the version's three Assign hides still hold. Send uac-r2 the result, then close 196 (POML, TASK-INDEX, checklist, portfolio sync). It is a form lock, not protection |
| **Status** | Build 100 (437893234b) and `sprk_procedurespage` (437893234b) are LIVE on dev. Checked in the browser and passed: #4506 (rate cards; #4465 and #4466 closed 2026-12-24), #4583 (form messages), #4567, #4573 (with and without a Draft version). #4584 has automated tests only. PR #4570's ribbons are imported but the app still serves the old ones |
| **Next Action** | The page check of #4604 and #4606 on dev PASSED 2026-12-24 14:16-14:20Z and is reported to the coordinator; nothing was published. The #4602 reminder was shown with a read answer changed in the browser only; Retry is covered by automated tests only. Left on "TEST AT Rate card 2026-12-23": draft version 2 (7d19337a-3813-4a8c-9506-5121290846d7) with draft card 69aac8fc-54fb-4496-b28c-cd34f3bd195c. The owner confirmed 2026-12-24: publish, retire and delete of our own marked test records on dev need no ask; check environment and ownership first. NEXT: on the coordinator's message that the app ribbon feed is right: the #4570 checks in the Step row, then close 196 |

**Uncommitted:** see ACTIVE NOW.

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

- Being removed 2026-12-24 with `Remove-WorktreeSafe.ps1` (all clean and merged): `C:\wt196`, `wt196b`, `wt196c`, `wt196r`, `wt201`, `wt201b`, `wt207`, `wt080`, `wt082`, `wt084`, `wt4531`; then `wt203`, `wt205`, `wt208`, `wt083`. Check with `git worktree list`. `C:\wt160e` stays while PR #3805 is open.
- Owner asked 2026-12-24 whether to delete `C:\wt196f` (half-made checkout, not registered, repo files only) and `C:\sz83` (size measurement). Do not delete without the answer.
