# Deferred issues — spaarke-mda-darkmode-theme-r3

Written by `/project-defer-issue-tracking` (each entry also has a GitHub issue).

## DI-001 — To Do form script restyles platform dialog chrome (2026-11-29)
- **GitHub**: #3378
- **Found by**: the regression inventory, row C21.
- **What**: `sprk_todo_hide_tabnav.js` `isAppDark` recolours the platform form-dialog frame. ADR-050 forbids changing platform dialog chrome.
- **r3 handling**: owner decided 2026-11-29: retired for consistency in task 031 (`decisions.md#todo-chrome`). Close #3378 when 031 merges.

## DI-002 — Global SprkChat ribbon button targets an absent location (2026-11-29)
- **GitHub**: #3393
- **Found by**: task 002 (read-only `RetrieveApplicationRibbon()` on dev).
- **What**: `sprk.Global.SprkChat.OpenButton.CustomAction` sits at `Mscrm.GlobalTab.MainTab.Actions.Controls._children`, which the merged application ribbon does not have, so the button probably renders nowhere.
- **r3 handling**: out of scope (SprkChat owns it). Tasks 004 and 040 keep the action unchanged when they edit the application ribbon (criteria added 2026-11-29).

## DI-003 — Spike side-pane page still follows the OS colour scheme (2026-11-30)
- **GitHub**: #3401
- **Found by**: task 031 (executable `prefers-color-scheme` sweep).
- **What**: `sprk_sidepanespike.html` exists only in the SpaarkeMaster mirror (no source) and keeps an executable `@media (prefers-color-scheme: dark)` block.
- **r3 handling**: out of scope (no source to fix). Task 050's guard lists it as a known remainder until #3401 is resolved.

## DI-004 — Retire ThemeEnforcer after the Theme switch ribbon is live (2026-11-30)
- **GitHub**: #3418
- **Found by**: task 022 (read-only placement check; `notes/themeenforcer-placement.md`).
- **What**: ThemeEnforcer is on no form on dev; its only placement is the Matter Management sitemap subarea `subarea_79794859`. It holds the third, unfixed copy of the URL-flag routine.
- **r3 handling**: keep until task 041 is imported and task 046 passes row C04; then retire (owner go for each dev change).

## DI-005 — Thin-scrollbar burn-down of the guard baseline (2026-11-30)
- **GitHub**: #3455
- **Found by**: task 050 (the `thin-scrollbar` rule's baseline holds 33 entries, over the POML's 25-per-rule trigger).
- **What**: 33 shared-library scrollers outside FR-07's wizard and modal scope keep the native scrollbar. They are dark in dark mode (task 011) but not thin.
- **r3 handling**: planned remainder (task 012 notes). The guard caps the rule at 33, so the list can only shrink; the burn-down is #3455.
- **Resolved (2026-12-02, branch `fix/3455-thin-scrollbar-burndown`)**: by then other merges had cut the list to 24. Twenty slots now spread `thinScrollbarStyle`. Four hide their scrollbar on purpose (`QuickActionChips` chip row, `ModalScrollArea` with its own arrows, the `WorkspaceShell` outer scroller, the `RichFilePreview` thumbnail strip). The guard now accepts `scrollbarWidth: 'none'` as a pass, with controls. Baseline empty, cap 0.

## DI-006 — Scoped import reads have no timeout (2026-12-06)
- **GitHub**: #3837
- **Found by**: task 041 (ts8 import on dev, second run).
- **What**: the pre-flight, plan and read-back GETs in `scripts/lib/Publish-SolutionComponents.ps1` have no timeout; only `PublishXml` is bounded. A 107-table import stopped in the pre-flight for 28 minutes with no CPU and one open connection; it was stopped by hand before anything was imported.
- **r3 handling**: fixed in scope the two defects that misled the first run (2913bec2ad: fresh token after pac and per publish request; a failure after pac imported always says "IS imported" and prints the `-PublishOnly` resume). The read timeouts are a shared-library change filed as #3837.

## DI-007 — Required-field labels show two asterisks (2026-12-10)
- **GitHub**: #4053
- **Found by**: task 046 (Create New Project wizard on dev, Enter Info step).
- **What**: `Field` with `required` adds Fluent's marker and the label adds a hand-written `' *'`: CreateProjectStep (Project Name), CreateRecordStep `renderLabel` (Matter Name), LookupField `renderLabel` (every required lookup). Pre-existing since 2026-03-19.
- **r3 handling**: not a theme defect; filed, not fixed here.

## DI-008 — TrackingFieldTrio reads `sprk_issecure` on To Do (2026-12-10)
- **GitHub**: #4059
- **Found by**: task 046 (C21 To Do save on dev).
- **What**: `ensureSecureFlag` and the owner/BU read in `src/client/pcf/TrackingFieldTrio/index.ts` select `sprk_issecure` on any host table; `sprk_todo` has no such column, so each To Do open returns 400 and logs an error. Fails closed to named grants (the right outcome). Pre-existing since uac-r2 task 138.
- **r3 handling**: not a theme defect; filed for uac-r2, not fixed here.

## DI-009 — Event command dialogs are HTML web resources, not a Code Page (2026-12-11)
- **GitHub**: #4188
- **Found by**: task 090 final review (finding 2).
- **What**: the Event Complete, Reschedule and Reassign commands call the BFF and check the status from the ribbon script, and open three hand-built HTML dialogs. ADR-006 rule 1 wants invocation-only scripts and Code Page dialogs.
- **r3 handling**: owner chose Path A (project exception, spec ADR Tensions row 3); the rebuild is filed, not done here.
