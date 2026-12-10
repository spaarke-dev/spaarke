# Verification — phases 1–4 on dev (task 046)

Environment: `spaarkedev1`, Spaarke Matter Management app. Browser: the Claude desktop browser pane (one profile), 1440 × 900 unless stated. OS mode is emulated per tab with `prefers-color-scheme` (light / dark). Dark is set the way the app sets it: `localStorage['spaarke-theme']='dark'` + change stamp, and the URL flag `flags=themeOption%3Ddarkmode` for the shell.

Known limits recorded, not failed (spec, project CLAUDE.md §6): the `navigateTo` dialog frame, MDA shell chrome, the SPE preview iframe, Office add-ins.

## Matrix

Cells: PASS / FAIL / KL (known limit) / n/a. Light-OS and Dark-OS are the emulated OS mode.

| Check | Light · OS light | Light · OS dark | Dark · OS light | Dark · OS dark |
|---|---|---|---|---|
| SC-1 switch placement | (theme-independent) | | | |
| SC-2 stored `auto` → light | | | n/a | n/a |
| SC-3 surfaces follow Spaarke, not OS | | | | |
| SC-4 step headers | | | | |
| SC-5 sync | (theme-independent) | | | |
| SC-8 guards | (static) | | | |
| SC-11 logo | | | | |

## SC-1 — switch placement

041's `-Verify -BeforeList` (2026-12-06 03:15–03:17Z, after the ribbon metadata regenerate, log `C:\tmp\ts8-verify3.log`): 108 PASS (107 tables + application), "VERIFY PASSED", exit 0; every table "one switch on the HomepageGrid and Form bars, none on a SubGrid"; application ribbon "no theme node".

Live, 2026-12-10 (count of "Dark Mode" entries on the page's main command bar, visible plus overflow):

| Table | View | Main form |
|---|---|---|
| sprk_matter | 1 | 1 |
| sprk_document | 1 | 1 |
| sprk_budget | 1 | 1 |
| sprk_organization | 1 | 1 |
| contact | 1 | 1 |

No table shows two. (A first pass counted a second bar on the Budget view; on a clean load that view has one command bar — the extra bar was the previous page still in memory during in-app navigation.)

## SC-8 — guards

`npx jest src/__tests__/themeGuards.test.ts` in `Spaarke.UI.Components`, 2026-12-10: 191 / 191 pass (1 suite). The ratchet fails on any new `prefers-color-scheme` outside `src/client/office-addins/**`, any `spaarke_theme`, or any local theme-detection function, and on any baseline entry that no longer violates; so a pass means no violation beyond the baseline. PASS.

Subgrids (negative), 2026-12-10: every visible tab of the Matter main form (7 tabs, 9 subgrids) and the Organization main form (3 subgrids) was opened; each subgrid command bar and every subgrid "More commands" menu (9 opened) was searched for "Dark Mode": 0 found. PASS.

Full-page code pages (toggle = a button labelled "Current theme: … Click to switch to …"):

| Page | Full page (no launch data) | Embedded / dialog (launch data) |
|---|---|---|
| Console `sprk_spaarkeai` (sitemap "Console") | 1 toggle | 0 (`data=entityLogicalName=sprk_matter&entityId=…`) |
| Events `sprk_eventspage.html` (grid page, DataGridPageShell) | 1 toggle | 0 (`data=mode=dialog&parentId=…`) |
| Email `sprk_emailpage` (sitemap "Email & Messages") | 1 toggle | not run |

The Events custom page (`pagetype=custom&name=sprk_eventspage`) is not part of the Matter Management app on dev ("Page not found"); the full-page run used the web resource directly, which is the same page with no launch data. Seen in passing: the Events grid shows logical column names (already filed, #3486).

SC-1: PASS.

## SC-2 — no "Auto"; stored `auto` renders light

2026-12-10, `localStorage['spaarke-theme']='auto'` (plus a fresh change stamp), URL without the theme flag, OS emulated **dark** (the case where the old Auto followed the system). Light/dark measured by background luminance of every visible element over 40 × 20 px.

| Surface | Result |
|---|---|
| PCF form: Matter main form (RecordHeader, TrackingFieldTrio, SemanticSearch, FormWizardHost …) | 89 light backgrounds, 0 dark; FormWizardHost provider `color-scheme: light`. Light. Same with OS light (91 / 0) |
| Code page: Email (`sprk_emailpage`) | 14 light, 0 dark; document `color-scheme: light`; its toggle reads "Current theme: Light theme" |
| Wizard: Create New Event, in-app SprkModal from the Matter form | dialog background rgb(255,255,255); no toggle inside the wizard |
| Text "Auto" | not found on the form, the Email page or the wizard |
| Command bar "Dark Mode" flyout (Matter form) | two options only: Light, Dark |

SC-2: PASS.

## SC-3 — surfaces follow the Spaarke choice, never the OS

2026-12-10. Each cell: count of visible elements (> 40 × 20 px) with a dark / light background, the root `color-scheme`, and the `color-scheme` of native inputs and scrollers. Light elements that belong to the platform (`shell-container` behind the page, the hidden account menu `mectrl_*`, `menu32`, the Copilot "Row summary" banner, platform field controls `PowerApps.CoreControls.*` / `MscrmControls.*`) are MDA shell chrome: known limit, not counted as a fail.

| Surface | Dark · OS dark | Dark · OS light | Light · OS dark |
|---|---|---|---|
| Matter main form (RecordHeader, TrackingFieldTrio, CommunicationConversationPanel, SemanticSearch, VisualHost, FormWizardHost) | 86 dark / 4 light (platform only) | dark (smoke pass 2, 2026-12-03; FormWizardHost provider `color-scheme: dark`) | light (89 / 0, SC-2 run) |
| Document main form (SpeDocumentViewer, RelatedDocumentCount) | 38 / 3 (platform only) | viewer toolbar 3 dark / 0 light; the SPE preview iframe is the known limit | 0 dark / 41 light |
| Communication main form (Communication* PCFs, RegardingResolver) | 59 / 4 (platform + Copilot banner); Spaarke PCF inputs `color-scheme: dark` (5) | — | 0 / 62; Spaarke PCF inputs `light` (5) |
| Console `sprk_spaarkeai` | — | 35 / 0, root `dark`, scroller `dark` | 0 / 33, root `light` |
| Email `sprk_emailpage` | — | 14 / 0, root `dark` | (SC-2 run: 0 / 14, root `light`) |
| In-app wizard (Create New Event, SprkModal from the Matter form) | 4 / 0 backgrounds — **but `color-scheme: normal` on the dialog and its inputs (D-046-1)** | same (D-046-1) | 0 / 3, light |
| DocumentUploadWizard (navigateTo dialog) | — | 10 / 0, root `dark`; platform frame rgb(41,41,41) with the shell flag | 0 / 9, root `light` |
| EventCommands dialogs (FR-15) | n/a: held, not present on dev (rebuild-list §10 item 5) | | |

**D-046-1 (defect, F-class: FR-06 / SC-3 not met in PCF portals).** In a PCF, `color-scheme` is set inline on the host's `FluentProvider` (`style={{ colorScheme }}`: the 8 `usePcfTheme` hosts, DocumentRelationshipViewer, FormWizardHost). Fluent renders dialogs, popovers and listboxes into a portal under `<body>`; the portal node copies the provider's class names (`applyStylesToPortals`, `@fluentui/react-provider` `useFluentProviderContextValues.js:31`, `@fluentui/react-portal` `usePortalMountNode.js:201`) but not its inline style. On a platform form the document root is the platform's (`normal`), so every Spaarke portal on a form computes `color-scheme: normal`. Seen: the in-app Create New Event wizard in Spaarke Dark — the dialog surface and its native `<input type="date">` (Due Date) compute `normal`, so the date control's calendar icon and picker draw with light-scheme colours on a dark field. Code pages are not affected (their page root carries the scheme; portals inherit). In Light the effect is nil (`normal` renders light). Fix: carry the scheme in a class on the provider (which Fluent copies to portals), in the shared hook, adopted by the 10 hosts.
