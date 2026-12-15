# Current Task State — `spaarkeai-word-add-in-r1`

> **Last Updated**: 2026-12-15 (by context-handoff). CURRENT state only, rewritten each checkpoint. Standing directives: project `CLAUDE.md`. History: git log and `notes/handoff-history/2026-12.md` (do not load on recovery).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 157 — Outlook Change / Clear filing dialog, C-only status, filed-to notice, attachment skip, File to record (`tasks/157-outlook-change-clear-filing-dialog.poml`). FULL, opus @ high, directional |
| **Step** | Step 9.5: fix round 1 implementer (opus) running in `C:\wt157` (branch `task/wai-157-outlook-refile-dialog`, from master 098dd79cd6, 12+ local commits, NOT pushed) |
| **Status** | in-progress (owner: "Task 157 next", 2026-12-15) |
| **Next Action** | On the fix-round-1 report: verify commits by `git diff`, then launch ONE implementer (opus) for rule 5 with `C:\wt157\projects\spaarkeai-word-add-in-r1\notes\157-rule5-brief.md`. Then: scoped re-check of the fix diffs, BFF publish-size delta vs a fresh master build (separate worktree), push, PR, send the diff to uac-r2 (two passes) and field-mapping-r1 (planner owner), owner merge go |

### Critical context
- All task 157 decisions live in `C:\wt157\projects\spaarkeai-word-add-in-r1\notes\`: `157-brief.md` (incl. Split + decision sections), `157-notes.md` (157a/b/c + fix sections), `157-fix-round-1.md` (D-R1 Change/Clear act on C's own filing via `communicationRecord`; D-R2 Clear = confirm then clear; D-R3 attachment skip by content length), `157-rule5-brief.md`.
- One build agent per worktree at a time. Agents never edit TASK-INDEX, current-task, project CLAUDE.md. The main session's `ci-gated-suites.txt` edit (9 suites) is committed by the fix-round-1 agent in its first commit.
- In this main worktree leave `.claude/agent-memory/researcher/*` alone; the untracked `src/.../DocumentPutEmailRefile.cs` and `tests/Spaarke.ArchTests/EmailDocumentLookupWriteGuardTests.cs` here are stray copies (real ones on master via #4328): never commit, delete before merging master into this branch.

## Task 157 status
- 157a server (bd31f2a9e1..013be9eed4): identity answer gains `communicationId`, `communicationRecord` (C-only), `savedAttachmentFiles` [{name,size}]; refusals byte-identical not_saved; added a Restricted veto on C for non-internal callers (flag to uac-r2).
- 157b dialog (21462e6bfa..55c4006b6c): `refileDialog.ts` (`canChangeFilingInDialog`, `openRefileDialog` → `RefileOutcome`), page `shared/commands/refile-dialog/`, `communicationFilingService.ts`; pane runs searches and PATCH; no sign-in in the dialog.
- 157c pane (1de6dd336c..08d6e82718): Change confirms (status-only PATCH Resolved 100000000), same-type picker, notices, size skip, File to record. Full office-addins jest 2564/2564.
- Adversarial review (opus, the one full pass): 7 F findings, all in fix round 1.
- Known limits so far: DialogApi 1.2 missing → no Change; older .eml without a communication link → no Change; newest communication only; ADR-008 note (handler-side optional field, task 132 precedent).

## Cross-type Change (rule 5)
- Owner 2026-12-15: "Server fills the type". uac-r2 AGREED with conditions (a)–(e); field-mapping-r1 (owner of `OwnedChildWrite.PlanRegardingPairAsync`) AGREED with placement/reader/push/early-return points and reviews the diff. Condition (e)'s narrowing assertion waits for uac-r2's #4311.

## Other state
- Task 156 done (merged #4328 → 098dd79cd6). #3880 merged (#4320 → 474d385fb0); housekeeping owed: POML 163 + TASK-INDEX row.
- Dev BFF build 89 (884d3aa147, merge on work/specialist-legal-agents-contracts-r2 = 88 + master 098dd79cd6, contains 156 + #3880): LIVE 2026-12-15 16:51Z, uac-r2 GATE PASS. Our signed-in probe of 156 NOT run — asked the owner, no answer yet.
- uac-r2 has #4311 (hand-narrowed communication keeps Restricted) and folds in #4331 with our failing-tests patch.
- Worktrees to remove later (Remove-WorktreeSafe.ps1 only): `C:\wt156`, `C:\wt3880`, `C:\wt4331` (after uac-r2 confirms the patch).

## Open items (owner's pick, later)
- D4: delete `DataverseUpdateHandler` as its own task. Tasks 125, 126, 128, 135, 090 wrap-up; #3879 follow-up.
- Live checks: 162/162b in Word on dev; DEV `permanentDelete` check (needs go).
- Deploys pending owner: PCFs CommunicationConnections 1.8.0, RegardingResolver 1.6.12; code pages; dev backfill; ACME 1.3.8.0. WritesEnabled stays OFF.
