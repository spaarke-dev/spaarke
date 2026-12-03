# Spike A — live run on spaarkedev1 (step 8), 2026-12-03

Each dev write had its own owner go in the session. Nothing was submitted in any wizard.

## Dev writes (all reverted at GO 4)

| Go | What | When (UTC) |
|---|---|---|
| GO 1 | Imported solution `SpaarkeSpikeAWizardHost` 0.0.1.0 (control `sprk_Spaarke.Spike.SpikeAWizardHost`) with `Import-SolutionScoped.ps1`; scoped publish of its bundle only | 16:12:58 |
| GO 2 | Created form "Matter main form (Spike A)" `4e939b06-38ef-f111-a5ed-00224829aef9`, a copy of "Matter main form" `4fa382f2-…` by Web API: host bound to `sprk_regardingrecordnumber`; OnLoad `Spaarke.Commands.Wizards.spikeRegisterHost('sprk_regardingrecordnumber')` from `sprk_wizard_commands`, last; published `sprk_matter` | 16:38:58 |
| GO 2b | Added the copy to Matter Management (app `729afe6d-…`, which lists its forms explicitly) with AddAppComponents; published that app only | ~16:50 |
| GO 3 | Uploaded `sprk_wizard_commands.spike.js` over `sprk_wizard_commands` (`e03039e0-…`); live SHA matched the revert copy first; published that web resource only; read-back SHA 605d0f2d… | 16:59:17 |
| GO 2c | Moved the host row from `tab_overview_section_9` (`visible="false"`, my placement error in GO 2) to `tab_overview_section_matterinformation`; published `sprk_matter` | 17:17:16 |

Before each Matter or app publish, nobody else had unpublished changes there.

## Results

| Question | Result |
|---|---|
| Q1 hand-off (PCF custom event → form OnLoad → ribbon script) | **Works.** Create Event on the copy form opened the wizard in the in-app host: a Fluent `fui-DialogSurface` in the top document, no iframe. On the normal Matter form the same button still opens `sprk_createeventwizard` through `navigateTo` (dialog with an iframe). |
| Where the pieces run | The PCF runs in the top window (`window.__sprkSpikeAMarker` set on top). Form and ribbon scripts run in same-origin `ClientApiFrame_*` iframes; `Spaarke.Commands.Wizards.spikeRegisterHost` was found in `ClientApiFrame_0` only. The opener crosses that boundary as a function reference from the event payload, so the ribbon script calls into the top-window host. |
| Q2 runtime on platform libraries | The wizard rendered and ran its step navigation under the platform libraries; no wizard or React error in the console (the console errors seen were UCI recent-items lookups of deleted records, unrelated). `window.React.version` in the top window reads 17.0.2, not the 16.14.0 the manifest names: record for task 040/041. |
| Close and focus | Cancel closed the dialog; focus returned to the Create Event command button. |
| Q5 record pre-link | **Gap confirmed.** Event Details shows no association: the Matter is not pre-linked (today's code page pre-selects and locks it). `InAppWizardHost` ignores `entityType`/`entityId`; a `src` change is needed (task 060). |
| Size (Q3) | V1 bundle 1,321,621 B (see `host/README.md`); loaded without a size problem. |

## Platform behaviour to remember

- After a publish, the first reload can still serve the old web resource or the old form layout from the client cache; the second full navigation picked up the change each time (three times today). Check the loaded form/section before reading a result.
- A form copy is not reachable by `&formid=` in an app that lists its forms explicitly until the form is added to the app.
- The console tool did not show the PCF's and iframe scripts' own `console.info` lines after a navigation; DOM and window probes were used instead.

## Second live run (Q4, Q5), 2026-12-03

### Dev writes so far

| Go | What | When (UTC) |
|---|---|---|
| Pre-check | `spikeA-go4.ps1` dry run: no spike form, control, web resource or solution; live script SHA b47c44d1… | 20:50 |
| GO 1 "Go, second run" | Re-imported `SpaarkeSpikeAWizardHost` 0.0.1.0 (scoped publish of its bundle only); served bundle 1,321,621 B = build | 20:53:37 |
| GO 2 "Go, use a copy" | Form copy "Matter main form (Spike A)" `b132b039-5cef-f111-a5ed-002248359bb2`, host directly in `tab_overview_section_matterinformation` (visible), OnLoad registration last; published `sprk_matter` | 20:58:22 |
| GO 2b "Go, add it" | Copy added to Matter Management (no other unpublished app changes first); app published; dependency read-back shows the app (type 80) depends on the copy | 21:34:09 |
| GO 3 "Go, upload it" | `sprk_wizard_commands` replaced by the spike copy (live SHA matched b47c44d1… first); read-back 605d0f2d… | 21:56:49 |
| GO 1b "Go, re-import it" | Re-imported `SpaarkeSpikeAWizardHost` 0.0.2.0, variant B (scoped publish of its bundle); served bundle 1,321,657 B contains the `window.top` opener (the customcontrols row still reads 0.0.1) | 22:12:31 |
| GO 3b "Go, upload it" | `sprk_wizard_commands` replaced by the variant B spike copy (live was the first spike copy 605d0f2d…); read-back 8a6c3aa0… | 22:17:48 |
| GO 4 "Go, revert" | Script restored (read-back b47c44d1…); copy removed from the app, app published; copy deleted; `sprk_matter` and the app published; control (its bundle went with it) and solution deleted. Re-read: no spike form, control, web resource or solution | 22:53:15 |

### Finding: the OnLoad-to-command hand-off is not reliable (Q1 revised)

On the copy form, Create Event opened the old `navigateTo` dialog (iframe `FullPageWebResource2`, no `fui-DialogSurface`) on 3 of 3 tries across two full page loads. Console each time:

- form OnLoad: `sprkOpenerReady handler attached`, then `opener stored from control "sprk_regardingrecordnumber"`;
- command: `path=navigateTo (no opener stored)`, with `topMarker` set (the command's script instance can read `window.top`).

So the form OnLoad and the command bar ran `sprk_wizard_commands` in separate script instances: an opener kept in the library's closure is not seen by the command. On one try `Spaarke.Commands.Wizards` in `ClientApiFrame_0` was replaced by the click (a probe set on it before the click was gone); on another it was kept, and the command still found no opener. In the first live run the same build took the in-app path, so whether the two share an instance is not stable. This is undocumented platform behaviour either way; the e3 design (custom event → OnLoad closure → command) cannot be relied on.

Variant B: the host PCF (top window) also publishes `window.__sprkSpikeAOpener = { open }`; the command script uses its own stored opener first, else `window.top.__sprkSpikeAOpener`. Host 0.0.2 (bundle 1,321,657 B, `host/Solution/bin/SpaarkeSpikeAWizardHost_v0.0.2.0.zip`); spike script SHA 8a6c3aa0…. Needs two more dev writes, each with its own go.

### Results with variant B (2026-12-03, ~22:20–22:35Z)

Nothing was submitted: after the test, `sprk_events` and `emails` show no record created in the last hour (none named "Spike A", none with the template subject).

| Question | Result |
|---|---|
| Q1 hand-off | **Works with the `window.top` opener.** After the second full navigation (the first served the cached 0.0.1 bundle), Create Event opened the wizard in the in-app host (`fui-DialogSurface`, no wizard iframe). Console: `path=in-app host {… openerSource: window.top}`, so the command's own instance again had no OnLoad-stored opener (4 of 4 this run). |
| Q2 runtime | Event Details, the Dataverse lookup pane round trip, Next Steps, the Send Email step (EmailComposer with the Lexical editor), the template menu and its confirm dialog all ran under the platform libraries (top-window React 17.0.2) with no console error. |
| Q4 BFF auth | **Yes.** Applying an email template in the wizard's Send Email step sent `POST https://spaarke-bff-dev.azurewebsites.net/api/communications/template/render` with an `Authorization` header (presence only; read by wrapping `window.fetch`), response 200. The template list itself is a Dataverse read (`templates`). Event Type search is Dataverse, no BFF call. |
| Q5 side-pane lookup | **Opens, not usable as shipped.** Assigned To and the email To button both open the Dataverse "Lookup Records" side pane to the right of the wizard, but the Fluent dialog backdrop (`fui-DialogSurface__backdrop`, full viewport, same top document) sits above it: a click on the pane's search box hits the backdrop and focus falls to `<body>`. With the backdrop's `pointer-events` set to `none` in the browser only (no dev change), the search box takes focus and text, a person can be chosen, and Add returns it to the wizard (chip "Ralph Dewey" under Assigned To); the dialog's focus trap did not pull focus back. In the Console this does not arise because the wizard sits inside the code page's iframe. Fix needs a `src` change (InAppWizardHost / SprkModal when hosted in the top document) — task 060. |
| Q5 email compose | **Renders and works** in the in-app host: From (Spaarke shared mailbox), To/Cc/Bcc, subject, attachments, editor toolbar, Apply template (with confirm dialog) and Draft with AI button present. Not sent. Recipient pick has the side-pane blocker above. Minor: the template menu opened partly above the viewport (top −36 px). |
| Size (Q3) | Variant B bundle 1,321,657 B. |
