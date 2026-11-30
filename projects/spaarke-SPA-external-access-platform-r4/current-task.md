# Current Task State

> **Last Updated**: 2026-11-30 (task 080 done; standards edits applied)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target ≤ 10 KB.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Active** | None. Task 058 (P4 deploy + E2E) is done: #3395 merged (`ddb69061fb`). D-49 #3370 and D-50 #3371 are fixed: #3397 merged (`8f73e70678`), deployed to dev, and checked there at 375px. |
| **Branch** | `work/spaarke-SPA-external-access-platform-r4-task-080`, cut from `-notes-1130` (#3407, still open) on 2026-11-30. |
| **Task 080** | Done 2026-11-30. The owner chose "Approve all three". (a) icon map row in `docs/standards/MODAL-DESIGN-SYSTEM.md` §9; (b) child-dialog paragraph in §5; (c) no-Xrm bullet in `.claude/patterns/ui/record-modal-selection.md` Key Rules. Record: `notes/task-080-standards-proposals.md`, `notes/task-080-notes.md`. |
| **Next action** | Task 090 (wrap-up, including `/test-diet`), through task-execute, after the owner's go. 016 stays wip. |

## Task 058 result
- Pass on dev: FR-24 partner and ungranted workforce; FR-30 (D-47 #3315 confirmed live, owner uac-r2); FR-31 (0 acme faults in 13+ h); FR-32 layout and real record sections at 375px.
- Covered by tests (owner choice "Record rest as tests"; dev has no such accounts): FR-24 granted (no workforce grants exist on dev), FR-25, FR-26, FR-27, FR-28 (503 and not-invited).
- Deferred to the owner: Teams dark theme, high contrast and the Teams mobile client.
- D-49 and D-50, found in the E2E, are now done (see `notes/defer-issues.md`).

## D-49/D-50 fix (done 2026-11-30)
- D-49: `phoneLayout.ts` `CUSTOM_BUTTON_SELECTOR`, which gives every native button without a `fui-` class 44 × 44px at phone width. At phone width, `RecordDetailFields.tsx` rows align on the first baseline and `InvoicesSection.tsx` rows centre their content.
- D-50: `createAction.tsx` `currentFocusTarget`, where an item of a portalled menu resolves to its open menu button (never a submenu item), else to the topmost dialog.
- Tests in `MobileLayout.test.tsx` and `RecordTemplateChildDialogs.test.tsx`; the must-fire tests fail on the old code. One adversarial review: findings 1, 3 and 5 fixed; finding 2 (an invoice row centres instead of baseline-aligning) accepted as cosmetic.
- Full suite on `8f73e70678`: the run under load had 13 timeouts (~136 s each). All 10 affected files pass when rerun on their own, so these were load, not defects.
- Dev check at 375px (partner test session, built-in browser):
  - invoice row 44px; event titles 44–60px;
  - event record → More actions → Change status → Cancel leaves focus on More actions inside the event record;
  - Esc closes only the event record;
  - no console errors.

## Live on dev
- SPA `8f73e70678` (run 46445536278, tag `external-spa-dev-8f73e70678`, headSha checked). Rollback: SPA `b5caaae5c3` (tag `external-spa-dev-b5caaae5c3`). This build also carries ebilling-r1's shared SprkModal/FormModal/ConfirmModal focus changes (#3394 and earlier), which the owner accepted with the go.
- BFF `fe9df633b4` (uac-r2; LIVE ~14:35Z; GATE PASS 15:10Z: external 9 of 9 OK, no new faults, 0 exceptions, `/healthz` 200; rollback `7efc3135dc`). Before it, `7efc3135dc` had a GATE PASS at 14:12Z.
- Teams package 1.2.0 (unchanged since R3).
- Deploy rule: dispatch from tag `external-spa-dev-<sha>` and check the run's headSha. Tell the owner first when the build carries more than the approved change.

## Next tasks
- 090. 016 stays wip.
- Board: Tasks Completed is 42/46 (item `PVTI_lAHODW0Pv84BEgWuzhHt-CE`, field `PVTF_lAHODW0Pv84BEgWuzhWPlLY`, project `PVT_kwHODW0Pv84BEgWu`).

## Owner questions open
- Track the raw filing-reference footer seen in an older PRJ-000046 system email?
- Track the residual export-hardening gaps privately?
- Docx preview as an Idea?
- "The client is reviewing this invoice." beyond the Information field?
- `useHostRowSource` row in `.claude/patterns/CAPABILITY-INDEX.md` row 31 (`.claude` edit, owner approval)?

## Filed
- D-24 #2939 … D-42 #3201; D-43 #3264; D-44 #3265; D-47 #3315; D-48 #3331; D-49 #3370 (done); D-50 #3371 (done).

## Merge trap
Master holds older squashes of this project's notes. On a master merge, keep the branch's `projects/spaarke-SPA-external-access-platform-r4/**` (`git checkout --ours`), after checking that the squash is master's only commit to those files.
