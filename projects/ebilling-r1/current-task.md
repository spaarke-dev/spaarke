# Current Task State — ebilling-r1

> **Last Updated:** 2026-12-23 (context-handoff)
> Everything older, verbatim: `notes/handoff-history/current-task-2026-12-22a.md`. Standing rules: project `CLAUDE.md` sections 3, 5 and 6.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Task** | 196 — Procedures page (FULL). Page, sitemap entry and form button are live on dev; the fixes found by the owner's test are in review |
| **Step** | Fix round before the owner's retest (checklist section AT) |
| **Status** | Build 97 (edd015abb0, holds #4460 and #4470) LIVE on dev, gate passed 2026-12-23. Rate card role step DONE on dev 2026-12-23 (uac-r2, owner's go; -Verify PASS). ISS-083 (#4465) is PR #4506: ontology-r1 AGREE at 15fdecd24c; uac-r2 CHANGES (F1 a card reachable during its import, F2 a refusal for other cards' conflict): both fixed and pushed at 2ebfab18fc3ea151eced7390401d9ec357d77538 (master merged); CI not read yet |
| **Next Action** | (1) IN PROGRESS 2026-12-23: checklist AT run by Claude in the app's Browser pane, where the owner signed in as the test user (never sign out or enter passwords); record each result in the checklist. (2) PR #4506, head 2ebfab18fc3ea151eced7390401d9ec357d77538: read CI job logs for 'Failed!', then uac-r2 one scoped pass on the import's write order (the card names its version LAST), and tell ontology-r1 the commits after its AGREE (15fdecd24c) and `RateCardResolver.CheckVersion(ofCard)`; then the owner's go to merge |

**Uncommitted:** nothing. ISS-083 is pushed (`C:/wt083`), PR #4506 open, reviews asked. `C:/sz83` (two worktrees and two zips from the size measurement) is left for the owner to remove.

## Open work

- **PR #4460 (ISS-082, #4452)** MERGED as 603949dc896408e9b42c3c72fe55aa2b076eb0b8 on the owner's go; LIVE in build 97. #4452 stays open until it is checked on DEV.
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

1. The owner retests as Test User 1: create a Procedure, "Manage in Procedures page". Upload, draft and publish need #4460 live too; rate cards need #4470.
2. Then the temporary dev test access is removed, on the owner's word, through uac-r2. Details are only in the shared session notes, file `ebilling-r1-temp-dev-access.md`; never write them in the repo.
3. Step 6 (read-only forms), then close 196: POML, TASK-INDEX, checklist, portfolio sync.

## Open owner questions

- May Claude merge its own PRs without asking (uac-r2 relayed a yes; the owner has not confirmed it here)? Until then: ask per PR.
- Auto-fix for PR #4506: off unless the owner says so.
- ISS-081 (#4433): who may open the Spaarke Administration app. Can wait.
- Owner checks on dev: ISS-076 (#4301, Rule Review) and task 201 (Copilot matter finance alerts); close both once accepted.
- 079 step 10 and 161 (live runs); billing firm K1 and K2; #3805; #3925 (provisioning-r1).

## Tasks left

- In progress: 079, 161, 196, 201 (owner check). Not started: 112, 136, 153, 162, 163, 190. `TASK-INDEX.md` is the source.
- Later: #4351 (503 on a probe fault, uac-r2's two passes); ISS-079 (#4362) at the next reseed; ISS-067 (#3934) after data-onboarding's PR; task 200's UI test (AM) and close.

## Housekeeping

- Worktrees to remove with `scripts/worktree/Remove-WorktreeSafe.ps1`: `C:\wt080` (after #4460), `wt196`, `wt196c`, `wt201`, `wt201b`, `wt207`; later `wt082`, `wt083`, `wt084`.
