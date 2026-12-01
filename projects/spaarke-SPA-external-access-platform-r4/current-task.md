# Current Task State

> **Last Updated**: 2026-11-30 (closing fixes D-15/D-24/D-27/D-28/D-32 in PRs; housekeeping done)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target ≤ 10 KB.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Active** | R4 closing fixes (owner chose "Recommended set", 2026-11-30). Two PRs: (1) `work/spaarke-SPA-external-access-platform-r4-closing-fixes` = D-15, D-24 (+ paging stop, review F1), D-28 (+ review F2), D-32, guide §7.8, notes; (2) `fix/r4-d27-documents-candelete` = D-27 BFF `canDelete` + SPA (+ review F4), needs uac-r2 UAC review and a dev BFF deploy BEFORE the SPA deploy. One adversarial review done; F1, F2, F4 fixed. |
| **Housekeeping (done 2026-11-30)** | Closed delivered #2508 #2490 #2489 #2466 #2453 #2452 #2446 #2447 #2192 #1828; D-21 #2892 closed; D-10 #2717 closed (superseded by #2800); R4 label added to #2800 #2810 #2823; D-43/D-44/D-47 handed off to uac-r2 (accepted, labels swapped). Filed D-51 #3426 (provisioning seed, proposed owner provisioning project) and D-52 #3433 (per-row Delete). #2445 waits for the 016 retest. |
| **Task 080** | Done 2026-11-30 (#3411 merged). |
| **PR state (2026-11-30 ~21:50Z)** | Owner: "Yes, merge both" (auto-merge on). #3438 MERGED `c21023c9f7`; uac-r2 UAC PASS (comment on PR); dev BFF `78c2de884c` (includes #3438) LIVE 21:46Z, GATE pending. #3437 OPEN: Arch Tests failed: `tests/Spaarke.ArchTests/ExternalSpaGridViewSelectorGuardTests.cs:3000` control seed "third-picker" (`            ) : (\n              <span aria-hidden="true" />`) no longer found in `DataGrid.tsx` after the D-32 header-card change. Fix = update that seed to the new text (keep the control meaningful), push to `work/spaarke-SPA-external-access-platform-r4-closing-fixes`. |
| **Next action** | Fix the #3437 ArchTest seed, push, let auto-merge land it. Then propose the SPA dev deploy from tag `external-spa-dev-<master sha>` (tell the owner the SHA and what it carries; owner go), check run headSha, dev check (no Delete for no-delete role, grid Try again, no dead header buttons). Update defer-issues D-15/D-24/D-27/D-28/D-32 to deployed; close #2810 #2939 #2962 #2963 #3009. Owner retest 016 items 3–7. Then task 090. |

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
