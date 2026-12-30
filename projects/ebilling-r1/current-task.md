# Current Task State — ebilling-r1

> **Last Updated:** 2026-12-29 (#4841 merged; #4482 waits for a dev build that contains it)
> Everything older, verbatim: `notes/handoff-history/current-task-2026-12-22a.md`. Standing rules: project `CLAUDE.md` sections 3, 5 and 6.

## ACTIVE NOW (2026-12-29): #4482, who published / re-dated / retired is not recorded

- **Owner, 2026-12-28: "Yes, fix it first"** (before the ACME release). provisioning-r1 holds the ACME cut until it has the dev check below; it has the merge commit.
- **PR #4841 is MERGED**: 5c23b8f816a6f68bf5a329bcf06571a756d86d80, 2026-12-30T03:48Z, at the reviewed head 1dc539da5a (uac-r2 and ontology-r1 AGREE). The landed SHA is sent to uac-r2, provisioning-r1 and the release coordinator.
- **The publish test before the merge PASSED** on dev, build 111, as Test User 1: rates published, version 2 of "TEST AT Rate card 2026-12-23" published 2026-12-30T03:40:58Z, "Published On" written and readable with the lock in place, version 1 superseded. The person columns are empty, because build 111 does not write them. `-Verify` for ProcedurePeople with the merged script: exit 0.
- Dev has the nine columns and the lock. DEV only; other environments follow the #4482 row in `SPAARKE-SOLUTION-RELEASE-PROCESS.md`.
- **NEXT: the coordinator's LIVE notice of the first dev build that contains 5c23b8f816.** Then, as Test User 1 (check the user in the pane first; the owner signs in), with own marked records: publish rates, publish a version, change its dates, retire a version, retire a Procedure. Each must show the person and the time. Send START and DONE to the coordinator; result to uac-r2, provisioning-r1 and the coordinator; then close #4482 (reopened after the merge closed it) and update ISS-085 in `notes/defer-issues.md`. Tell the owner that the Procedures page and forms do not show the person yet.
- **Follow-up PR #4939 is MERGED** (771bf933dce696608d9613c3d671b9700dc27bfa, ontology-r1 AGREE, CI clean); #4913 is closed. Both worktrees (`C:\wt4482`, `C:\wt4482m`) are done and removed with the safe script.
- **Build 112 (5c23b8f816) is the next dev build**, not live yet. Told the coordinator, from the code: stepping back to 111 is possible; 111 records no person, a date change on 111 keeps the earlier name, and 111 lacks the three membership exclusions.
- **#3763, damaged AI instructions:** our five dev rows were restored 2026-12-29 19:31Z on the owner's go and read back equal to the repo files. Not tested: a real action run since. Dev line codes, firm notices and drafted rules from November until then were made without constraints; the 054 evaluation stands. 161 S1/S2 and 162 can use dev again.
- Upload in the Procedures page from the browser pane: the page is in a frame, so set the file on a temporary input in the top page and hand it to the frame's own file input.
- Browser check 2026-12-28 (read only): the Billing tab on PRJ-000055 is right in light mode; dark mode not checked.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Task** | #4482 above; task 196 (Procedures page) is open for the ribbon only |
| **Status** | PR #4642 merged and LIVE on dev (build 101, 2026-12-25). Browser check passed 2026-12-27: Procedures page, Invoice Review, Financials and Accruals sections on a matter (light mode) |
| **Task 196** | #4570: both forms now show "Manage in Procedures page"; New, Deactivate and Delete are still offered on them. The coordinator knows. The owner said "later" about Regenerate ribbon metadata: do not ask again. Recheck forms, grid and subgrid with cleared site data on the coordinator's message; send uac-r2 the result; then close 196 (POML, TASK-INDEX, checklist, portfolio sync) |
| **Next Action** | The NEXT line above |

- **#4351 stays open.** Ours there: `SubmissionOverrideService` and `EbillingOverridePrivilege`. When `FinanceAuthorizationFilter` is next touched, add a test for the caller's cancellation at step 0 (uac-r2).
- Test records on dev, ours: "TEST AT Guideline 2026-12-23", "TEST AT Rate card 2026-12-23" (version 2 7d19337a-3813-4a8c-9506-5121290846d7 Active from 2026-12-30, its card 69aac8fc-54fb-4496-b28c-cd34f3bd195c Published; version 1 Superseded; no assignments).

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
