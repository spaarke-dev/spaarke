# Current Task State

> **Last Updated**: 2026-12-02 (labelled record command bar merged and live on dev)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target ≤ 10 KB.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Active** | R4 closing fixes DONE (owner chose "Recommended set", 2026-11-30): #3437 (D-15, D-24, D-28, D-32, guide §7.8) merged `9340a84008`; #3438 (D-27) merged `c21023c9f7`. All live on dev; #2810 #2939 #2962 #2963 #3009 closed. D-53 done and live on dev (see below). |
| **Housekeeping (done 2026-11-30)** | Closed delivered #2508 #2490 #2489 #2466 #2453 #2452 #2446 #2447 #2192 #1828; D-21 #2892 closed; D-10 #2717 closed (superseded by #2800); R4 label added to #2800 #2810 #2823; D-43/D-44/D-47 handed off to uac-r2 (accepted, labels swapped). Filed D-51 #3426 (provisioning seed, proposed owner provisioning project) and D-52 #3433 (per-row Delete). #2445 waits for the 016 retest. |
| **Task 080** | Done 2026-11-30 (#3411 merged). |
| **D-53** | Owner chose the product fix (2026-12-01): `/project/{id}` → record view, ProjectPage retired, Contacts section + Invite user in the project record. Branch `work/spaarke-SPA-external-access-platform-r4-d53` (`4641111d80` + review fixes `beda207545`); one adversarial review done, all F findings fixed; full SPA suite 2235/2235. Merged #3484 (`690006cb04`), live on dev, #3469 closed. |
| **Task 016** | Done 2026-12-02: owner retest items 3–7 pass on dev SPA `690006cb04` / BFF `2fe93e583f`; #2445 closed. |
| **Command bar (owner 2026-12-02)** | "Make the command bar look the same [as the model-driven form]: icon with words, left aligned … all entities." `RecordTemplateModal` now uses the shared `RecordCommandBar` `variant="labelled"` (no shared-lib change); inline buttons carry `record-action-{id}`; order unchanged; section-header actions stay icons. Tests: new `tests/RecordTemplateCommandBar.test.tsx` (16 must-fire fail without the variant) + 7 files moved from aria-label names to visible text (longer wording asserted as the description). Merged #3565 (`b3968a45eb`), live on dev (see below). |
| **Next action** | Task 090 (wrap-up, /test-diet) on the owner's go. |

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
- SPA `b3968a45eb` (2026-12-02, owner "Yes deploy"; run 46966044814, tag `external-spa-dev-b3968a45eb`, headSha checked). Carries the labelled record command bar (#3565). It also carries other projects' shared-UI changes already on master: thin scrollbars and wizard tweaks (#3562, #3530, #3544, #3545). The theme rework (#3516) was already on dev, from `e767345bdc`, which another session deployed at 06:16Z. Dev check (partner session, 20:46–20:51Z, built-in browser): the project PRJ-000044 and document records show icon + text, left-aligned (Refresh, Download, Copy link). The dark theme renders the bar readably; switched back to light afterwards. No console errors. Rollback: SPA `e767345bdc` (tag `external-spa-dev-e767345bdc`).
- BFF on dev is `e0d810b019` (uac-r2, live ~20:41Z 2026-12-02; gate result pending from uac-r2).
- Earlier: SPA `690006cb04` (2026-12-01, owner "Yes deploy"; run 46625887389, tag `external-spa-dev-690006cb04`, headSha checked). Carries D-53 plus other projects' shared-UI changes (#3461 auto-hide scrollbar; #3466/#3467 upload file types). Dev check passed (partner session): `/project/{id}` opens the record view, Contacts + Invite user (Cancel only, no grant), non-GUID → 404, no console errors. Rollback: SPA `9340a84008` (tag `external-spa-dev-9340a84008`).
- Earlier BFF: `2fe93e583f`; before that `95a90cd362` (GATE PASS 2026-12-01, paired with SPA `690006cb04`).
- BFF: uac-r2 owns dev BFF deploys. `78c2de884c` (with #3438 canDelete) GATE PASS; later SHAs (`39f197151f`, then `a2ae130777` from master `66ffa8f3ef`) deployed by uac-r2 on the owner's go.
- Teams package 1.2.0 (unchanged since R3).
- Deploy rule: dispatch from tag `external-spa-dev-<sha>` and check the run's headSha. Tell the owner first when the build carries more than the approved change.

## Next tasks
- 090 (wrap-up), on the owner's go.
- Board: Tasks Completed is 42/46 (item `PVTI_lAHODW0Pv84BEgWuzhHt-CE`, field `PVTF_lAHODW0Pv84BEgWuzhWPlLY`, project `PVT_kwHODW0Pv84BEgWu`).

## Owner questions open
- Track the raw filing-reference footer seen in an older PRJ-000046 system email?
- Track the residual export-hardening gaps privately?
- Docx preview as an Idea?
- "The client is reviewing this invoice." beyond the Information field?
- `useHostRowSource` row in `.claude/patterns/CAPABILITY-INDEX.md` row 31 (`.claude` edit, owner approval)?

## Filed
- D-24 #2939 … D-42 #3201; D-43 #3264; D-44 #3265; D-47 #3315; D-48 #3331; D-49 #3370 (done); D-50 #3371 (done); D-51 #3426; D-52 #3433; D-53 #3469.

## Merge trap
Master holds older squashes of this project's notes. On a master merge, keep the branch's `projects/spaarke-SPA-external-access-platform-r4/**` (`git checkout --ours`), after checking that the squash is master's only commit to those files.
