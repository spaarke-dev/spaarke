# Current Task State

> **Last Updated**: 2026-11-29 (task 058 done; nothing committed yet)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target ≤ 10 KB.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Active** | None. Task 058 (P4 deploy + E2E) is done (2026-11-29): TASK-INDEX ✅, POML completed, drift check clean. Evidence `notes/task-058-e2e-record.md`, notes `notes/task-058-notes.md`. |
| **Branch** | `work/spaarke-SPA-external-access-platform-r4-058`, cut from master on 2026-11-30 (the `-048` branch's PR #3333 merged 2026-11-28). It carries the 058 notes; the owner approved the commit and PR on 2026-11-30. |
| **D-49/D-50 fix** | The owner said "Yes fix here" on 2026-11-30. Branch `work/spaarke-SPA-external-access-platform-r4-050` (cut from `-058`, PR #3395). D-49: `phoneLayout.ts` gains `CUSTOM_BUTTON_SELECTOR`, plus phone alignment in `RecordDetailFields.tsx` and `InvoicesSection.tsx`. D-50: `createAction.tsx` `currentFocusTarget`. Tests are in `MobileLayout.test.tsx` and `RecordTemplateChildDialogs.test.tsx`; all fail on the old code. One adversarial review is done: findings 1, 3 and 5 are fixed; finding 2 (an invoice row centres instead of baseline-aligning) is accepted as cosmetic. |
| **Next action** | Open the D-49/D-50 PR. An SPA dev deploy of the fix needs the owner's approval and a stated rollback. Then 080, 090. 016 stays wip. |

## Task 058 result
- Pass on dev: FR-24 partner and ungranted workforce, FR-30 (D-47 #3315 confirmed live, owner uac-r2), FR-31 (0 acme faults in 13+ h), FR-32 layout and real record sections at 375px.
- Covered by tests (owner choice "Record rest as tests", no such accounts on dev): FR-24 granted (no workforce grants exist on dev), FR-25, FR-26, FR-27, FR-28 (503 and not-invited).
- Deferred to the owner: Teams dark theme, high-contrast and the Teams mobile client.
- Filed: D-49 #3370 (section open buttons 36–40px at phone width), D-50 #3371 (focus lost after a More actions dialog closes; `createAction.tsx` `currentFocusTarget`).

## Live on dev
- BFF `5d7286a9bb` (uac-r2 LIVE 2026-11-29; GATE PASS for the 30 minutes from 03:53Z, 0 5xx; rollback `5fb5cfb389`). Intake (another session) is applying two app settings next, with one restart. Carries every P4 squash. One transient CORS failure on `/notifications` right after LIVE; the next load was clean (uac-r2 told).
- SPA `b5caaae5c3` (run 46281195427; rollback tag `external-spa-dev-c438119bca`). Dispatch from tag `external-spa-dev-<sha>`; check the run's headSha.
- Teams package 1.2.0 (unchanged since R3).

## Next tasks
- D-49/D-50 fix (if the owner says go), then 080, 090. 016 stays wip.
- Board: Tasks Completed was 40/46 before 058 (item `PVTI_lAHODW0Pv84BEgWuzhHt-CE`, field `PVTF_lAHODW0Pv84BEgWuzhWPlLY`, project `PVT_kwHODW0Pv84BEgWu`); sync after the commit.

## Owner questions open
- Fix D-49 and D-50 in R4 before 090?
- Track the raw filing-reference footer seen in an older PRJ-000046 system email?
- Track the residual export-hardening gaps privately?
- Docx preview as an Idea?
- "The client is reviewing this invoice." beyond the Information field?
- `useHostRowSource` row in `.claude/patterns/CAPABILITY-INDEX.md` row 31 (`.claude` edit, owner approval)?

## Filed
- D-24 #2939 … D-42 #3201; D-43 #3264; D-44 #3265; D-47 #3315; D-48 #3331; D-49 #3370; D-50 #3371.

## Merge trap
Master holds older squashes of this project's notes. On a master merge, keep the branch's `projects/spaarke-SPA-external-access-platform-r4/**` (`git checkout --ours`), after checking that the squash is master's only commit to those files.
