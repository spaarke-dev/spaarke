# Current Task State — ebilling-r1

> **Last Updated:** 2026-12-24 (context-handoff)
> Everything older, verbatim: `notes/handoff-history/current-task-2026-12-22a.md`. Standing rules: project `CLAUDE.md` sections 3, 5 and 6.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Task** | 196 — Procedures page (FULL). Page, sitemap entry and form button are live on dev; the fixes found by the owner's test are in review |
| **Step** | Step 6 (read-only forms, PR #4562) is LIVE on dev and checked in the browser 2026-12-23: both forms locked, version Assign gone, the Procedure form's button works. Two faults found: the version button never shows (display rule false on a read-only form) and "+ New" opens a blank locked form. Fix is PR #4570, MERGED as febf5ce7b1001bebd682029efc4e08f57f81ad01; both ribbons imported on dev and the coordinator's verify passes 8 of 8 (07:37Z 2026-12-24), but the APP still used the old ribbon in the test browser at 07:40Z (Command checker, `&ribbondebug=true`: FormExisting rule InvertResult=false; New still on the Procedure form and grid). Cause (coordinator, 07:49Z): the server's app ribbon feed (GetClientMetadata) is still old; `-Verify` reads RetrieveEntityRibbon, a separate copy. The coordinator asked the owner to run Command checker > Regenerate ribbon metadata; nobody re-imports. NEXT, on the coordinator's message: recheck both forms, grid and subgrid in a browser with cleared site data (the metadata version may not move, so saved copies stay old). Follow-up: `-Verify` should read the app feed too (coordinator's Test-RibbonAppFeed.ps1). When live, check in the browser: the version button shows for a reader and not on a blank form; New is gone on the Procedure's form, home grid and subgrid; the version's three Assign hides still hold. Send uac-r2 the result, then close 196 (POML, TASK-INDEX, checklist, portfolio sync). It is a form lock, not protection |
| **Status** | Build 97 (edd015abb0) LIVE on dev. PR #4506 (ISS-083) MERGED as d5723217e07c18bb3f13b03f203af71d70a9774b; build 99 (BFF) and `sprk_procedurespage` are LIVE on dev (page since 2026-12-24 04:28Z). PR #4583 (#4532, form messages) MERGED as 033884f14d9edafc4e5bf5d6779204de5e0fe6fe; its page deploy follows only after build 99 is checked. PR #4584 (#4533, import answer) MERGED as 437893234b25e123c3bb5c35b362aabf457c3c5d, for a later BFF build. PR #4567 (#4531) LIVE on dev and checked in the browser 2026-12-23 (display, a save on a draft version, the refusal on a published one); found #4571. PR #4570's two ribbons are imported on dev (stored rows correct), but some dev servers still serve the old ones: no browser check before the coordinator confirms (about 05:30Z on 2026-12-24), and never re-import, it restarts the wait. PR #4573 (#4571) LIVE on dev; checked with a Draft version (no Publish, the line shows, editable) |
| **Next Action** | (now) On the coordinator's LIVE notice for #4570: the browser checks in the Step row. PR #4573 (#4571) MERGED as 7252a4c725f8b4a485e0b63415730ec5a016ea42; LIVE on dev, half checked. Left: a Procedure with no Draft version (read-only, the pointer). It needs the test guideline's Draft version 2 retired, which cannot be undone: asked the owner. (0) Browser check of build 99 IN PROGRESS as Test User 1 (tab "seed") on "TEST AT Rate card 2026-12-23". Passed: Rates section; version Publish disabled with "Publish this version's rates first."; a wrong workbook refused with sheet, row and column, nothing saved; a valid one imported (card "TEST AT rates A" e1fdca79-53ff-f111-a2cf-002248359bb2, Partner 800/1000 and Paralegal 200/250, stored right). "TEST AT rates B" (9a4fdcba-53ff-f111-a2cf-002248359bb2, Partner 700/1000) imported as the second draft; the Publish rates and Delete draft dialogs word it right (cancelled). Left, each needs the OWNER'S YES first: delete B, publish A, publish version 1; compare the version's etag before and after publishing A (before: W/"36838474"). Import results sent. Build 100 (437893234b, #4584) and the page with #4583 are LIVE on dev since 2026-12-24 06:05Z; #4583 checked in the browser and passed (firm message clears for Type and Applies to; no record created), coordinator told. The steps left run on build 100; #4465 and #4466 can close. Three small display faults filed as #4590 (ISS-094); fix them next, ProceduresPage only. Then the page of #4583: the firm message clears for both Type and Applies to, the boxes say "Choose a firm". Deploy requests and CI questions go to the release coordinator (session `local_3e41986c-c4c9-45e5-8384-395a824ad1c3`, `docs/procedures/release-coordination.md`), which replaces uac-r2 for builds and deploys. (1) PR #4506, reviewed twice before the merge of master; its own change is unchanged since. Squash is not required for this branch; after the merge send the release coordinator the merge commit, the surfaces (BFF, Procedures page) and the checks to run after the deploy. (2) Checklist AT PASSED 2026-12-23; #4452 closed. 196 step 6 is PR #4562 (see Step). (3) After #4506 is live: check import, publish and delete of rates on dev as the test user |

**Uncommitted:** nothing. `C:/wt083` is on the merged #4584 branch; `C:/wt196` on the merged #4583 branch. `C:/sz83` (two worktrees and two zips from the size measurement) is left for the owner to remove.

## Open work

- **#4531 (ISS-090) is MERGED**: PR #4567, merge commit 1d7c008fdf23980a0c3b759240c9327139d16937, both reviewers AGREE, CI clean. LIVE on dev and checked 2026-12-23. The test Procedure "TEST AT Guideline 2026-12-23" now has a Draft version 2 with one edited rule. Known limit: a list row whose Procedure link was not returned (created between two reads, or not readable in Dataverse) shows the older scope. Worktree `C:/wt4531` can be removed.
- **Next small issues:** `Deploy-EbillingProcedureRibbon.ps1 -Verify` should read the effective ribbon several times and check the stored rows, so "servers catching up" differs from "import wrong" (coordinator, 2026-12-24); #4532's rest (letters typed after a click on the Firm box can land in Name; the shared `DataverseLookupField`, notes on the issue).
- **PR #4460 (ISS-082, #4452)** MERGED as 603949dc896408e9b42c3c72fe55aa2b076eb0b8 on the owner's go; LIVE in build 97. #4452 closed 2026-12-23, checked on DEV.
- **PR #4470 (ISS-084, #4466)** MERGED as ca078b4984db2016b05ecf451d63fc56c8705fd5 by ontology-r1, on the owner's go given in its session; LIVE in build 97. #4466 stays open until it is checked on DEV.
  - Then the live role step in uac-r2's session (`-WhatIf`, a plain run on the owner's go there, `-Verify`), once build 97 runs on dev. Customer order: control plane with #4470, then the SpaarkeMaster release with the role, then the BFF.
- **ISS-083 (#4465)** OWNER DECISION 2026-12-23: "leave and warn", plus a billing administrator can delete an unused Draft card; the publish refusal is to be fixed in this session. One PR, server and page:
  - Version publish (Rate card Procedure): 409 when no Published rate applies in the version's window, or when Published rates conflict. Conflict = `RateCardResolver` answers Ambiguous (same code as billing).
  - Card publish: refused when it would conflict with the version's other Published cards (a Published card cannot be withdrawn, so a conflict would be a dead end).
  - Delete a Draft card: new route, the same checks as card publish, the application deletes conditionally on the row version, rates cascade. No role change.
  - Page: NO screen imports or publishes rate cards today, so the refusal alone would block every rate card version. The page needs the card list, Import, Publish, Delete draft, and the leftover-draft warning.
  - Server written 2026-12-23: `RateCardResolver.CheckVersion` (new), `InvoiceResolutionService.ReadRatesAsync` (now static, shared), `ProcedureService.PublishVersionAsync` / `GetAsync`, `RateCardImportService.DeleteDraftAsync` / `FindConflictWithPublishedAsync` / `ReadCardsOfVersionsAsync`, `DELETE /api/finance/ratecards/{id}`, flags `canImportRateCards` and `canManageRateCards`. Codes: `procedure.rates_missing`, `procedure.rates_conflict`, `ratecard.conflict`, `ratecard.delete_failed`.
  - Tests written in ProcedureServiceTests, BillingAdministratorProcedureFlowTests, RateCardImportEndpointsTests, ProcedureWritePermissionsContractTests; the shared store in RuleSetServiceTests now joins cards.
  - uac-r2 agreed the design 2026-12-23 with conditions, all written: the card publish rewrites its version row in the same transaction (overlapping publishes: only the first is saved); rates that cannot be read give 503 `*.rates_unknown`; delete answers 404 for a missing card and one the caller may not read (card or Procedure); GET lists only readable cards and says `rateCardsHidden`; the refusal names the rate only to a caller who may read the cards; delete guard entry `TransactionDeletes` with a control; `OnlyTheRates_ReferToARateCard`.
  - To tell uac-r2 with the PR: the Assistant's delete tool does not list the three rate card tables in `RecordTableRules`; what stops it is that no role holds Delete on them (`RateCardRolePrivilegeGuardTests`). The version rewrite is a same-value touch (first live write to confirm, as I-22 says).
  - Page finished by the agent (jest 167 passed); reviewed by the main session. Never run in a browser. The PR closes #4465 and #4496.
  - Known limits: a delete keeps the version's file and the Pending timekeepers; who deleted is only in the log.
- **ISS-080 (#4432)** PR #4443 merged as 6dac9a3139, NOT live. uac-r2 runs the owner-team script and the build on the owner's gos in its session. Do not test Procedure create before its LIVE notice. #4432 stays open for the page title shown on a definite failure.
- **Filed 2026-12-22:** ISS-085 (#4482, who published is not recorded; before a customer), ISS-086 (#4483, Read on the version for dates, publish and retire), and the same timeout filter in `StoredFileService.TryReadRowAsync` (issue number in `notes/defer-issues.md`, ISS-087). ISS-088 (#4489): a no-answer on the first rights question reads as a missing right; own PR, with #4351. ISS-089 (#4496): wrong text on a refused rate card publish.

## After uac-r2's LIVE notice

1. Checklist AT passed on dev 2026-12-23 (create, version, upload, draft, review, publish, form button, Rate card Procedure).
2. Then the temporary dev test access is removed, on the owner's word, through uac-r2. Details are only in the shared session notes, file `ebilling-r1-temp-dev-access.md`; never write them in the repo.
3. PR #4570 live and checked on dev, then close 196: POML, TASK-INDEX, checklist, portfolio sync.

## Open owner questions

- Asked 2026-12-23: on dev, delete the test draft "TEST AT rates B", publish "TEST AT rates A" and publish version 1 of "TEST AT Rate card 2026-12-23"? Published cannot go back to Draft.
- Asked 2026-12-23: permanently retire Draft version 2 of the test Procedure "TEST AT Guideline 2026-12-23" on dev, to see Rule Review without a Draft? No answer yet; do not retire it without a yes.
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

- `C:\wt196f` is a half-made checkout from 2026-12-23 (cut off by a time limit; not a registered worktree, holds only checked-out repo files): remove it.
- Worktrees to remove with `scripts/worktree/Remove-WorktreeSafe.ps1`: `C:\wt080` (after #4460), `wt196`, `wt196c`, `wt201`, `wt201b`, `wt207`; `wt196r`, `wt4531`; `wt196b`, later `wt082`, `wt083`, `wt084`.
