---
name: pcf-ribbon-handoff-q1-q6-2026-12-03
description: Ribbon script to PCF hand-off paths in UCI (no documented direct call; custom events + callback payload is the documented handle), realm question UNDOCUMENTED, home-grid host options
metadata:
  type: reference
---

## 2026-12-03: Ribbon-to-PCF hand-off + home-grid host (darkmode-theme-r3 spike A, Q1/Q6)
**Question**: Which supported paths let a ribbon command script call an opener inside a PCF on the same form; can a React host exist on an entity home grid?
**Findings**: No Learn page documents a ribbon-to-PCF call. Documented PCF<->script channels: bound column + OnChange/updateView (FAQ "workaround"), and PCF custom events (`context.events.x(payload)` + `formContext.getControl().addEventHandler`; page still titled "preview", payload may carry a callback "allowing the script handling to call back to the component"). getOutputs/addOnOutputChange are read-only PCF->script. PCF FAQ: "accessing Window object from the control is not supported"; PCF best practice: host DOM access unsupported. Same-window/realm of ribbon vs PCF is UNDOCUMENTED (only "code components render as part of the same context"); no Learn page mentions ClientApiWrapper/form-script isolation. Home grid: dataset PCF can replace the grid (documented) but formContext-based paths do not exist there (grid context: getControl unsupported); side pane is a bounded frame, not an app-level modal. navigateTo navigationOptions still exactly target/width/height/position/title (ms.date 2026-10-09).
**Sources**:
- https://learn.microsoft.com/en-us/power-apps/developer/component-framework/events
- https://learn.microsoft.com/en-us/power-apps/developer/component-framework/faq
- https://learn.microsoft.com/en-us/power-apps/developer/component-framework/code-components-best-practices
- https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/clientapi/clientapi-grid-context
- https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/clientapi/create-app-side-panes
- Full note: projects/spaarke-mda-darkmode-theme-r3/notes/spikes/spike-a/research-q1-q6.md
**Open questions**: live probe of shared window/module state ribbon vs form script vs PCF; whether addEventHandler survives PCF re-init; virtual dataset PCF on a main grid.
