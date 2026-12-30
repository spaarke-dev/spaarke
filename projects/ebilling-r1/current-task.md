# Current Task State — ebilling-r1

> **Last Updated:** 2026-12-30 (started on the four defects)
> Everything older, verbatim: `notes/handoff-history/current-task-2026-12-22a.md`. Standing rules: project `CLAUDE.md` sections 3, 5 and 6.

## ACTIVE NOW (2026-12-30): the four defects #4351, #4003, #3859, #4300

- **Owner, 2026-12-30: "Fix the four defects"**. One PR per defect, worktrees from origin/master 3e1fbeae9e. The browser pane is signed in as the OWNER now: only look.
- **#4351** PR #5006 (`C:\wt4351`): was all green and agreed by uac-r2 and ontology-r1 at 6a29554e3a; clean merge of master pushed as 4aa8bb37dd so that CI runs the route guard (locally the ArchTests turn never came; a background loop there still waits for one). uac-r2: a clean merge keeps its AGREE; ontology-r1 told. NEXT: merge when green (--match-head-commit), send uac-r2 and the coordinator the SHA (needs a BFF build plus the Invoice Review page), remove the worktree. Remove worktrees in the BACKGROUND without a time limit.
- **#5004** (unanswered rights read before closing Signals): ontology-r1 does the decision-route part now (branch `fix/ontology-5004-unanswered-rights`); do NOT change DecisionCallerRights.cs, DecisionActionExecutors.cs or DecisionCommitService.cs meanwhile. We check its one line in HumanDecisionSignalClose.cs before it merges. OURS after that merge: approve, reject/return, line decisions, override and assign firm (check its mapping) each answer `DecisionCallerRefusal.Unavailable` with a nothing-was-written code the page does not read as "saved in part" (also not FailedStep "signal-rights"), then the token form `DecisionCallerRights.CallerHoldsAsync` returns null for not answered; a missing token stays a refusal. Use the probe's `GetCallerRightsForAuthorizationGateOrUnknownAsync`, NOT `GetCallerRightsForRecordsOrUnknownAsync` (it reads a 404 as "not answered": try again for ever; uac-r2). uac-r2 reviews (full SHA).
- **For the owner to delete:** `C:\wt4003` (half removed, everything on master; command given), besides sz83, wt196f, wt207.
- **#4003** PR #5002 MERGED (d6ae7de4bf). Dev form run (`Deploy-EbillingFormsViews.ps1`, sprk_invoice only) accepted by the coordinator: dry run clean (exactly the three controls), applied after 18:17Z 2026-12-30 with `-FormsOnly -Tables sprk_invoice` (`-Tables` alone also does views and both sitemaps; the script has NO `-Apply`: without `-WhatIf` it writes at once). NEXT: on its result close #4003 (explain EB-D-231) and ISS-070.
- **#3859** `C:\wt3859` (empty): `sprk_invoice.sprk_invoicedate` AND `sprk_billingevent.sprk_eventdate` are User Local; the server writes midnight UTC. On dev 18 of 19 invoices show the previous day to a US user. Right fix: change both columns to Date Only (one-way), then `ConvertDateAndTimeBehavior` once per environment; precedent and steps in `docs/data-model/sprk_event-date-columns.md` and `sprk_todo-date-columns.md`; the neighbour date columns are Date Only already; readers need no code change. **OWNER 2026-12-30: "Yes, change both"** (asked as: Date Only, one-way, dev first; every other environment later, each with its own go). Written in `C:\wt3859` (4 commits to 5823f01176, not pushed; dev columns still UserLocal, checked); adversarial review done, 5 fix-now findings; an implementer agent fixes them there now (13:05). The coordinator needs: merge SHA live first, a dry run listing every value it cannot place, a backup of both columns' values, exact steps; it checks the owner's yes here. NEXT: read its report, check the fix diff, merge master, PR, uac-r2/ontology-r1 as owned paths ask. Code must be live BEFORE the column changes (a timestamp write is HTTP 400 afterwards).
- **#4300** `C:\wt4300` (empty), same defect as uac-r2's #984: uac-r2 AGREED with conditions, all in `notes/4300-job-lock-design.md`. messaging-r4 and word-add-in-r1 agreed 2026-12-30. An implementer agent is building it in `C:\wt4300` (started 11:30; commits there, no push). NEXT: read its report, one Opus review, full tests, ArchTests in turn, PR, uac-r2 (full SHA), send messaging-r4 the diff of InboundRun.cs and CommunicationPostSendJobHandler.cs. State 13:07: two commits there (c69e5ef220, 8bca570cc7), agent still running.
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
