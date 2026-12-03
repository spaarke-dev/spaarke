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
