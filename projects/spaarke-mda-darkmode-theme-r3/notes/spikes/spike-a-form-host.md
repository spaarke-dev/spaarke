# Spike A: form-level wizard host (task 003)

Status 2026-12-03: two live runs on spaarkedev1, both reverted and verified. All six questions answered. **Verdict: PASS** (owner scoped the Q5 fix into task 060, see below).

Evidence files: `spike-a/desk-q2-react16.md` (Q2 desk), `spike-a/research-q1-q6.md` (Q1/Q6 desk, Learn citations), `spike-a/host/README.md` (build and sizes), `spike-a/live-run.md` (both live runs in detail).

## Answers

| Q | Answer | Evidence |
|---|---|---|
| Q1 ribbon script reaches the host through a supported, same-origin path | **Yes, through `window.top`; not through the form OnLoad script.** Design e3 (PCF custom event `sprkOpenerReady` → form OnLoad stores the opener → the command calls it) worked once in run 1 and failed 4 of 4 times in run 2: the form OnLoad and the Create Event command ran `sprk_wizard_commands` in separate script instances, so the command had no opener. Variant B: the host PCF (which runs in the top window) also sets `window.__sprkSpikeAOpener = { open }`, and the command uses its own opener first, else `window.top.__sprkSpikeAOpener`. That opened the wizard in the in-app host every time (`openerSource: window.top`). Both paths are same-origin and **UNDOCUMENTED, observed working on spaarkedev1, 2026-12-03**; the documented pieces are PCF events and `addEventHandler`, neither of which survives the separate instances. | `live-run.md` (run 2 finding and results). Learn: PCF events (preview) https://learn.microsoft.com/en-us/power-apps/developer/component-framework/events ; `research-q1-q6.md` section 2.2. |
| Q2 runs under platform React and Fluent | **Yes for what ran:** file step, Event Details, the Dataverse lookup pane round trip, Next Steps, the Send Email step (EmailComposer with its Lexical editor), the template menu and its confirm dialog, Cancel and focus return. No wizard or React error. Top-window `React.version` = **17.0.2** (the manifest names 16.14.0): record for tasks 040/041. | `live-run.md`; `desk-q2-react16.md` |
| Q3 size | V1 host (InAppWizardHost) 1,321,621 B; variant B 1,321,657 B; V2 (CreateEventWizard only) 1,009,285 B; MatterHeader variant ≤ 1,390,811 B. All under 5 MB. | `host/README.md`, `live-run.md` |
| Q4 BFF calls authenticate through `@spaarke/auth` | **Yes.** Applying an email template in the wizard sent `POST https://spaarke-bff-dev.azurewebsites.net/api/communications/template/render` with an `Authorization` header (presence only), response 200, through the host's `authenticatedFetch` (`@spaarke/auth`, `authInit.ts`). | `live-run.md` (run 2 results) |
| Q5 side-pane lookup and email compose inside the wizard | **Email compose: yes.** It renders and works (From, To/Cc/Bcc, subject, attachments, editor, Apply template, Draft with AI); nothing sent. **Side-pane lookup: opens but cannot be used as shipped.** Assigned To and the email To button open the Dataverse "Lookup Records" pane beside the wizard, but the Fluent dialog backdrop (`fui-DialogSurface__backdrop`, same top document) covers it: clicks land on the backdrop. With the backdrop's `pointer-events` off (browser only, no dev change), search, pick and Add worked and the value came back to the wizard; the focus trap did not interfere. The Console avoids this because its wizard is inside the code page iframe. **Fix needs a `src` change** (owner decision below). Also found: the Matter is not pre-linked in Event Details (`InAppWizardHost` ignores `entityType`/`entityId`; run 1), and the template menu opens partly above the viewport. | `live-run.md` |
| Q6 home-grid host (FR-21 input, not part of the verdict) | Possible with caveats: only a dataset PCF that becomes the grid, with an undocumented window-level hand-off; otherwise a side pane or another page. | `research-q1-q6.md` section 4 |
| Negative: without the host, Create Event still uses `navigateTo` | **Yes, observed** (run 1 on the normal Matter form; run 2 whenever no opener was found). | `live-run.md` |

## Host recommendation for task 060 (provisional)

A dedicated host control on the form, or folded into MatterHeader (one control per form, ≤ 1.33 MiB). The hand-off is the host publishing its opener on its own window (the top window) and the command script reading `window.top`; no form OnLoad registration (it does not reach the command's script instance). Task 060 also needs: the backdrop fix for platform side panes (Q5), and passing the record (`entityType`/`entityId`) so the Matter is pre-linked.

## Owner decision (task escalation trigger), 2026-12-03

Owner, in the session: "Yes, scope into 060". Task 060 now carries the side-pane backdrop fix and the record pre-link (steps 4.1, 4.2, an ADR-050 constraint, acceptance criteria and a UI test), and its step 4 publishes the opener on the top window.

The Q5 side-pane fix is a change under `src/`. As proposed: in `src/client/shared/Spaarke.UI.Components/src/components/Wizard/InAppWizardHost.tsx` (or the `SprkModal` it renders through), when the wizard is hosted in the model-driven top document, let pointer events through the dialog backdrop while a platform lookup pane is open (or render non-modal for that time), so the pane above the wizard is usable as ADR-050 requires. Scope it into task 060 → the step-11 rule gives PASS. Keep it out of scope → FAIL (phase 6 stops, D1 returns to the owner).

## Dev-write log (each with its own owner go in the session; all reverted)

| Run | Go | Write | Reverted |
|---|---|---|---|
| 1 | GO 1 "Go, import it" | Solution `SpaarkeSpikeAWizardHost` 0.0.1.0 imported (16:12:58Z), bundle published | Deleted in GO 4 |
| 1 | GO 2 "Go, use a copy" | Form copy `4e939b06-…`, `sprk_matter` published | Deleted |
| 1 | GO 2b "Go, add it" | Copy added to Matter Management, app published | Removed, app published |
| 1 | GO 3 "Go, upload it" | `sprk_wizard_commands` → spike (605d0f2d…) | Restored, SHA b47c44d1… |
| 1 | GO 2c "Go, move it" | Host row moved to the visible section | (form deleted) |
| 1 | GO 4 "Go, revert" | Revert of run 1 | Verified clean |
| 2 | GO 1 "Go, second run" | Solution 0.0.1.0 imported (20:53:37Z) | Deleted in GO 4 |
| 2 | GO 2 "Go, use a copy" | Form copy `b132b039-5cef-f111-a5ed-002248359bb2` (host in the visible section), `sprk_matter` published (20:58:22Z) | Deleted |
| 2 | GO 2b "Go, add it" | Copy added to Matter Management, app published (21:34:09Z) | Removed, app published |
| 2 | GO 3 "Go, upload it" | `sprk_wizard_commands` → spike (605d0f2d…) (21:56:49Z) | Restored |
| 2 | GO 1b "Go, re-import it" | Solution 0.0.2.0, variant B (22:12:31Z) | Deleted |
| 2 | GO 3b "Go, upload it" | `sprk_wizard_commands` → variant B (8a6c3aa0…) (22:17:48Z) | Restored, SHA b47c44d1… |
| 2 | GO 4 "Go, revert" | Revert of run 2 (22:53:15Z) | Verified: no spike form, control, web resource or solution; script SHA b47c44d1… |

Nothing stays on dev. No change under `src/` or `infrastructure/`.

## Verdict

Q1, Q2 and Q4 are yes; the recommended host is under 5 MB (1.32 MB); Q5 is yes for email compose and has its side-pane fix scoped for task 060 (owner, 2026-12-03). By the step-11 rule:

Verdict: PASS
