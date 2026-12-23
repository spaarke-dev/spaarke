# Current Task State — ebilling-r1

> **Last Updated:** 2026-12-23, late (context-handoff)
> Everything older, verbatim: `notes/handoff-history/current-task-2026-12-22a.md`. Standing rules: project `CLAUDE.md` sections 3, 5 and 6.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Task** | 196 — Procedures page (FULL). Page, sitemap entry and form button are live on dev; the fixes found by the owner's test are in review |
| **Step** | Step 6 (read-only forms) is PR #4562, open, head 18dce51fcf39c333bdf584628848c2a99237b8cc, worktree `C:/wt196r`: reviews asked of ontology-r1 and uac-r2 2026-12-23; CI not read yet. After the merge send the release coordinator the three dev steps in the PR body (web resource, version ribbon, form lock), check both forms on dev, then close 196 (POML, TASK-INDEX, checklist, portfolio sync) |
| **Status** | Build 97 (edd015abb0, holds #4460 and #4470) LIVE on dev, gate passed 2026-12-23. Rate card role step DONE on dev 2026-12-23 (uac-r2, owner's go; -Verify PASS). ISS-083 (#4465) is PR #4506: ontology-r1 AGREE at 15fdecd24c; uac-r2 CHANGES (F1 a card reachable during its import, F2 a refusal for other cards' conflict): both fixed and pushed at 2ebfab18fc3ea151eced7390401d9ec357d77538 (master merged); CI not read yet |
| **Next Action** | (0) HOLD the merge of #4506 until #4397 (contracts-r2) is on master (release coordinator, 2026-12-23; shared files: `DATAVERSE-WRITE-PATH-ARCHITECTURE.md`, `ExternalDocumentNarrowingGuardTests.cs`, `RouteAuthorizationGuardTests.Ledger.cs`). On its notice: merge master into `C:/wt083`, run the tests, push, read CI, ask uac-r2 and ontology-r1 to look at the new head, then merge pinned to it. Deploy requests and CI questions go to the release coordinator (session `local_3e41986c-c4c9-45e5-8384-395a824ad1c3`, `docs/procedures/release-coordination.md`), which replaces uac-r2 for builds and deploys. (1) PR #4506, head 2ebfab18fc3ea151eced7390401d9ec357d77538: CI job logs read, 0 'Failed!'; ontology-r1 AGREE at that head (2026-12-23); uac-r2 AGREE at that head too. Squash is not required for this branch; after the merge send the release coordinator the merge commit, the surfaces (BFF, Procedures page) and the checks to run after the deploy. (2) Checklist AT PASSED 2026-12-23; #4452 closed. 196 step 6 is PR #4562 (see Step). (3) After #4506 is live: check import, publish and delete of rates on dev as the test user |

**Uncommitted:** nothing. ISS-083 is pushed (`C:/wt083`), PR #4506 open, reviews asked. `C:/sz83` (two worktrees and two zips from the size measurement) is left for the owner to remove.

## Open work

- **#4531 (ISS-090), in work 2026-12-23** (owner: "continue with next tasks while 4506 waits"). Own branch from master, worktree `C:/wt4531`, `src/solutions/RuleReview` ONLY (no server change: #4506 edits `RuleSetService.cs`, and the summary's `ProcedureId` is internal on purpose):
  - New read-only service: one `Xrm.WebApi` read of `sprk_ruleset` with its Procedure expanded (name, `sprk_appliesto`, firm), as the signed-in user, through the page's `createReadOnlyDataService` (the way `firmLookup.ts` reads).
  - `AssignmentPanel`: a Procedure's set shows the Procedure's name and its own "Applies to" as text; no list, no Save assignment, the "Visible to firms" switch disabled (the server refuses both with `ruleset.procedure_owned`). A failed read says so and offers no assignment. A set with no Procedure is unchanged.
  - `RuleSetListView` "Applies to" column: the same text for a Procedure's set (`describeScope`).
  - Tests: jest (service, panel, list, detail view), one deliberate break per rule. Then PR, reviews (ontology-r1; uac-r2 told: a new read as the user), page deploy through the release coordinator.
- **After #4531:** #4533 (server, after #4506 merges), #4532 (Procedures page, after #4506 merges).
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
3. Step 6 (PR #4562) live and checked on dev, then close 196: POML, TASK-INDEX, checklist, portfolio sync.

## Open owner questions

- (Settled 2026-12-23) Merging own finished PRs needs no owner go: root `CLAUDE.md` section 6 on master. Conditions: every check green, unit-test verdict pass, reviews done at the head commit. Tell the owner afterwards.
- Auto-fix for PR #4506: off unless the owner says so.
- ISS-081 (#4433): who may open the Spaarke Administration app. Can wait.
- Owner checks on dev: ISS-076 (#4301, Rule Review) and task 201 (Copilot matter finance alerts); close both once accepted.
- 079 step 10 and 161 (live runs); billing firm K1 and K2; #3805; #3925 (provisioning-r1).

## Tasks left

- In progress: 079, 161, 196, 201 (owner check). Not started: 112, 136, 153, 162, 163, 190. `TASK-INDEX.md` is the source.
- Later: #4351 (503 on a probe fault, uac-r2's two passes); ISS-079 (#4362) at the next reseed; ISS-067 (#3934) after data-onboarding's PR; task 200's UI test (AM) and close.

## Housekeeping

- `C:\wt196f` is a half-made checkout from 2026-12-23 (cut off by a time limit; not a registered worktree, holds only checked-out repo files): remove it.
- Worktrees to remove with `scripts/worktree/Remove-WorktreeSafe.ps1`: `C:\wt080` (after #4460), `wt196`, `wt196c`, `wt201`, `wt201b`, `wt207`; later `wt196r` (after #4562), `wt082`, `wt083`, `wt084`.
