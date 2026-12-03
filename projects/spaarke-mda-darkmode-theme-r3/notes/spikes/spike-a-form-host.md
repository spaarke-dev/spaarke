# Spike A: form-level wizard host (task 003)

Status 2026-12-03: first live run done and reverted. **Q4 and Q5 were not tested before the revert**, so there is no verdict yet. A second, short live run is needed (same writes, scripts ready).

Evidence files: `spike-a/desk-q2-react16.md` (Q2 desk), `spike-a/research-q1-q6.md` (Q1/Q6 desk, Learn citations), `spike-a/host/README.md` (build and sizes), `spike-a/live-run.md` (live run detail).

## Answers

| Q | Answer | Evidence |
|---|---|---|
| Q1 ribbon script reaches the host through a supported, same-origin path | **Yes, observed.** The PCF raises its declared custom event `sprkOpenerReady` with `{ open }`; the form OnLoad subscribes with `formContext.getControl(name).addEventHandler(...)`; the Create Event command script calls the stored `open`. On the copy form the wizard opened in the in-app host (Fluent `DialogSurface` in the top document, no iframe). The PCF runs in the top window; form and command scripts run in same-origin `ClientApiFrame_*` iframes, and the opener is called across that boundary. | Live: `live-run.md`. Learn: PCF events (preview) https://learn.microsoft.com/en-us/power-apps/developer/component-framework/events and `addEventHandler` on a control https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/clientapi/reference/controls/addeventhandler. Calling a function across the script-frame boundary is not documented: record as "UNDOCUMENTED, observed working on spaarkedev1, 2026-12-03" (`research-q1-q6.md` section 2.2). |
| Q2 runs under platform React and Fluent | **Yes for what ran** (file step, Event Details, step navigation, Cancel, focus return): no wizard or React error. Top-window `React.version` = **17.0.2** (the manifest names 16.14.0). Fluent runtime version not read. Desk: no React 17+/18/19-only API on the path. | `live-run.md`; `desk-q2-react16.md` |
| Q3 size | V1 host (InAppWizardHost) 1,321,621 B; V2 (CreateEventWizard only) 1,009,285 B; MatterHeader variant ≤ 1,390,811 B. All under 5 MB. | `host/README.md` |
| Q4 BFF calls authenticate through `@spaarke/auth` | **Not tested.** No BFF call was triggered (no file added, no submit). | — |
| Q5 side-pane lookup and email compose inside the wizard | **Not tested.** Found instead: the Matter is not pre-linked in Event Details (`InAppWizardHost` ignores `entityType`/`entityId`; needs a `src` change in task 060). | `live-run.md` |
| Q6 home-grid host (FR-21 input, not part of the verdict) | Possible with caveats: only a dataset PCF that becomes the grid, with an undocumented window-level hand-off; otherwise a side pane or another page. | `research-q1-q6.md` section 4 |
| Negative: without the host, Create Event still uses `navigateTo` | **Yes, observed.** On the normal Matter form, Create Event opened `sprk_createeventwizard` in a dialog iframe. | `live-run.md` |

## Host recommendation for task 060 (provisional)

A dedicated host on the form is enough; it need not live in RecordHeader or MatterHeader. The hand-off only needs a control that raises `sprkOpenerReady` and an OnLoad line. Folding it into MatterHeader keeps one control per form (≤ 1.33 MiB); confirm after Q4/Q5.

## Dev-write log (each with its own owner go in the session; all reverted)

| Go | Write | Reverted |
|---|---|---|
| GO 1 "Go, import it" | Solution `SpaarkeSpikeAWizardHost` 0.0.1.0 imported (16:12:58Z), bundle published | Control, bundle and solution deleted |
| GO 2 "Go, use a copy" | Form "Matter main form (Spike A)" `4e939b06-…` created, `sprk_matter` published | Form deleted, `sprk_matter` published |
| GO 2b "Go, add it" | Copy added to Matter Management, app published | Removed from the app (needed before the form delete), app published |
| GO 3 "Go, upload it" | `sprk_wizard_commands` replaced by the spike version, published | Restored from `spike-a/revert/`; read-back SHA-256 `b47c44d1…` matches |
| GO 2c "Go, move it" | Host row moved to the visible section, `sprk_matter` published | (form deleted) |
| GO 4 "Go, revert" | Revert of all of the above | Verified: no spike form, control, web resource or solution; app components without the copy; script SHA matches the pre-spike copy |

No change under `src/` or `infrastructure/`.

## Verdict

**Not reached.** Q4 and Q5 are untested. Next: a second live run (re-apply GO 1–3 with the saved scripts, add a file and open the side-pane lookup and email compose inside the in-app wizard, read BFF requests for an `Authorization` header (presence only), revert), then PASS or FAIL by the step-11 rule.
