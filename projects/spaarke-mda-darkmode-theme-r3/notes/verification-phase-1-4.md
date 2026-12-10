# Verification — phases 1–4 on dev (task 046)

Environment: `spaarkedev1`, Spaarke Matter Management app. Browser: the Claude desktop browser pane (one profile), 1440 × 900 unless stated. OS mode is emulated per tab with `prefers-color-scheme` (light / dark). Dark is set the way the app sets it: `localStorage['spaarke-theme']='dark'` + change stamp, and the URL flag `flags=themeOption%3Ddarkmode` for the shell.

Known limits recorded, not failed (spec, project CLAUDE.md §6): the `navigateTo` dialog frame, MDA shell chrome, the SPE preview iframe, Office add-ins.

## Matrix

Cells: PASS / FAIL / KL (known limit) / n/a. Light-OS and Dark-OS are the emulated OS mode.

| Check | Light · OS light | Light · OS dark | Dark · OS light | Dark · OS dark |
|---|---|---|---|---|
| SC-1 switch placement | PASS (theme-independent) | | | |
| SC-2 stored `auto` → light | PASS | PASS | n/a | n/a |
| SC-3 surfaces follow Spaarke, not OS | PASS (SC-2 run) | PASS | PASS (D-046-1 fixed, rechecked live 2026-12-10) | PASS (D-046-1 fixed, rechecked live 2026-12-10) |
| SC-4 step headers | PASS (OS dark) | | PASS (OS dark) | |
| SC-5 sync | PASS (theme-independent; one-profile simulation) | | | |
| SC-8 guards | PASS (static) | | | |
| SC-11 logo | PASS (OS dark) | | PASS (OS dark) | |

Cells left blank were not run separately: SC-3 shows that nothing Spaarke draws reads the OS mode, so SC-4 and SC-11 (which depend only on the Spaarke choice) were run once per Spaarke theme.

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

Subgrids (negative), 2026-12-10: every visible tab of the Matter main form (7 tabs, 9 subgrids) and the Organization main form (3 subgrids) was opened; each subgrid command bar and every subgrid "More commands" menu (9 opened) was searched for "Dark Mode": 0 found. PASS.

Full-page code pages (toggle = a button labelled "Current theme: … Click to switch to …"):

| Page | Full page (no launch data) | Embedded / dialog (launch data) |
|---|---|---|
| Console `sprk_spaarkeai` (sitemap "Console") | 1 toggle | 0 (`data=entityLogicalName=sprk_matter&entityId=…`) |
| Events `sprk_eventspage.html` (grid page, DataGridPageShell) | 1 toggle | 0 (`data=mode=dialog&parentId=…`) |
| Email `sprk_emailpage` (sitemap "Email & Messages") | 1 toggle | not run |

The Events custom page (`pagetype=custom&name=sprk_eventspage`) is not part of the Matter Management app on dev ("Page not found"); the full-page run used the web resource directly, which is the same page with no launch data. Seen in passing: the Events grid shows logical column names (already filed, #3486).

SC-1: PASS.

## SC-8 — guards

`npx jest src/__tests__/themeGuards.test.ts` in `Spaarke.UI.Components`, 2026-12-10: 191 / 191 pass (1 suite). The ratchet fails on any new `prefers-color-scheme` outside `src/client/office-addins/**`, any `spaarke_theme`, or any local theme-detection function, and on any baseline entry that no longer violates; so a pass means no violation beyond the baseline. PASS.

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
| In-app wizard (Create New Event, SprkModal from the Matter form) | 4 / 0 backgrounds; first run `color-scheme: normal` on the dialog and its inputs (D-046-1). **Recheck after the deploy: portal carries `sprk-color-scheme-dark`; dialog surface and the text, date, combobox and textarea inputs all `dark`** | same | 0 / 3, light |
| DocumentUploadWizard (navigateTo dialog) | — | 10 / 0, root `dark`; platform frame rgb(41,41,41) with the shell flag | 0 / 9, root `light` |
| EventCommands dialogs (FR-15) | n/a: held, not present on dev (rebuild-list §10 item 5) | | |

**D-046-1 (defect, F-class: FR-06 / SC-3 not met in PCF portals).** In a PCF, `color-scheme` is set inline on the host's `FluentProvider` (`style={{ colorScheme }}`: the 8 `usePcfTheme` hosts, DocumentRelationshipViewer, FormWizardHost). Fluent renders dialogs, popovers and listboxes into a portal under `<body>`; the portal node copies the provider's class names (`applyStylesToPortals`, `@fluentui/react-provider` `useFluentProviderContextValues.js:31`, `@fluentui/react-portal` `usePortalMountNode.js:201`) but not its inline style. On a platform form the document root is the platform's (`normal`), so every Spaarke portal on a form computes `color-scheme: normal`. Seen: the in-app Create New Event wizard in Spaarke Dark — the dialog surface and its native `<input type="date">` (Due Date) compute `normal`, so the date control's calendar icon and picker draw with light-scheme colours on a dark field. Code pages are not affected (their page root carries the scheme; portals inherit). In Light the effect is nil (`normal` renders light). Fix: carry the scheme in a class on the provider (which Fluent copies to portals), in the shared hook, adopted by the 10 hosts.

## SC-4 — step headers on two lines

Render test `src/components/Wizard/__tests__/WizardStepHeader.test.tsx`, 2026-12-10: 4 / 4 pass (title is an `h2`, subtitle a `p`, neither inline).

Live, 2026-12-10, wizards opened in-app from the Matter form (`__sprkInAppWizardOpener`), OS emulated dark. For every visible header: `h2` and `p` both `display: block`, and the subtitle's top is at or below the title's bottom.

| Step header (component) | Wizard | Light | Dark |
|---|---|---|---|
| Add file(s) (CreateRecordWizard) | Create Event, To Do, Project | separate lines | separate lines |
| Event Details (CreateEventStep) | Create Event | separate lines | separate lines (follow-on run) |
| Report Card Details (CreateReportCardStep) | Create Report Card | separate lines | — |
| To Do Details (CreateTodoStep) | Create To Do | — | separate lines; dialog rgb(41,41,41) |
| Create Event (CreateEventFollowOnStep) | Create Project → Next Steps → Create Event | — | separate lines |

SC-4: PASS. Each header was seen in at least one theme and the rule is theme-independent CSS; Report Card was not reopened in Dark.

Seen in passing: in the follow-on step, "Create Event" and the embedded CreateEventStep's own "Event Details" header both show (two headers, one under the other). Not a theme defect; noted, not filed (the follow-on reuses the step as designed).

## SC-11 — header logo

| When | Theme | Logo |
|---|---|---|
| Fresh load (page reloaded by the enable rule, C04) | Dark | `sprk_spaarkelogoallwhite` |
| After switching Dark → Light in the menu | Light | `sprk_SpaarkeBlackFullLogoSVG` |
| After switching Light → Dark in the menu | Dark | `sprk_spaarkelogoallwhite` |
| Fresh load | Light | `sprk_SpaarkeBlackFullLogoSVG` |

SC-11: PASS.

## SC-5 — sync (one-profile simulation)

Deviation (recorded per the task): one browser profile, so "profile B" is the same profile with its local keys removed.

1. Profile A: menu → Dark at 11:03:19Z. `sprk_userpreferences` theme row (type 100000003) = `dark`, `modifiedon` 11:03:19Z, written before the reload (C06). Earlier menu → Light was written at 11:02:45Z, one second after the click.
2. Profile B: `spaarke-theme` and `spaarke-theme-changed-at` removed; Console opened. Result: the stored value became `dark` with stamp = the row's `modifiedon` (1796900599000), the shell reloaded with the dark flag, the Console rendered `color-scheme: dark` and its toggle read "Current theme: Dark theme". PASS.
3. FR-11 reverse: local `light` stamped now (newer than the row) and a fresh load. The page stayed Light (no flag, black logo); the row stayed `dark` — the spec says a value read during sync is not written back. PASS.

The table's entity set is `sprk_userpreferenceses` (logical name `sprk_userpreferences`).

## Regression rows (`notes/regression-inventory.md`, every ✔)

| Row | Check | Result |
|---|---|---|
| C02 | shell dark/light after a switch | PASS: flag added on Dark, removed on Light, shell follows (SC-11 runs) |
| C03 | switch on views and forms; none on subgrids | PASS (SC-1) |
| C04 | page with URL and storage disagreeing | PASS: storage `dark`, URL without flag → reload with the flag |
| C05 | logo black/white after a switch and a fresh load | PASS (SC-11) |
| C06 | two-profile check | PASS (SC-5) |
| C07 | read from Dataverse on load; newer local wins | PASS (SC-5 steps 2–3) |
| C08 | tab A change → tab B follows; display size still changes | PASS: two tabs on the Console; Console toggle in tab A → tab B's Console went Light live (rgb(255,255,255), toggle relabelled, no reload). `spaarke-display-size=large` in tab A → tab B `--sprk-ui-scale` 1 → 1.25; key removed → 1 (original state: no key) |
| C09 | code-page rule | PASS (SC-2, SC-3) |
| C10 | PCF rule | PASS (SC-3 on forms) |
| C11 | external SPA toggle | n/a on dev: external SPA held (045 rebuild list) |
| C12 | shared shells | PASS (SC-3); the in-app wizard's portal is `dark` since the D-046 deploy |
| C14 | Console, Events page, one grid page | PASS: Console (SC-3, C08); Events page (SC-1); Communications grid page `sprk_communicationspage.html` light in Light (0 dark / 9 light, root `light`) and live to Dark on a change event (9 / 0, root `dark`) |
| C15 | DocumentUploadWizard follows Dark | PASS (SC-3: 10 / 0, root `dark`) |
| C16 | Communication form follows a change | PASS: menu → Dark on the Communication form; after the reload 59 dark / 4 light (shell + account menu only); Spaarke PCF inputs `color-scheme: dark` |
| C17 | Matter form header follows Dark | PASS (SC-3: 86 / 4 platform) |
| C18 | Windows high contrast applies to Matter header | Not runnable live: the browser pane cannot emulate `forced-colors`. Covered by `utils/__tests__/pcfThemeHost.test.ts` (high-contrast branch) and the FR-24 guard allow-list |
| C20 | Document form viewer follows Light with OS dark | PASS (SC-3: 0 dark / 41 light) |
| C21 | To Do dialog opens and saves; dark content; frame like other dialogs | Opens: PASS (record dialog via `navigateTo`, frame rgb(41,41,41), 24 dark / 2 light — the two are a platform control and the Tracking chip; no injected stylesheet). **Save: PASS** (owner go 2026-12-10) — a new To Do "TEST 046 C21 To Do save (dark-mode verification)" saved from the dialog in Dark; title shows Saved, content stays dark; kept on dev as a TEST record. Console: a 400 from TrackingFieldTrio reading `sprk_issecure` on `sprk_todo` (found in passing, #4059) |
| C22 | EventCommands dialog light with Spaarke Light and OS dark | n/a on dev: EventCommands dialogs held (045 rebuild list) |
| C23 | SPA toggle; Teams tab | n/a on dev: external SPA held |
| C26 | display size | PASS (under C08) |

## Found in passing

**#4059 (pre-existing, unified-access-control-r2 code).** TrackingFieldTrio reads `sprk_issecure` on the To Do form; `sprk_todo` has no such column, so every To Do open makes a 400 call and logs a console error. It fails closed to named grants, which is right for a non-securable table; the cost is noise. Filed: DI-008, #4059.

**D-046-2 (pre-existing, outside this project).** Required-field labels show two asterisks ("Project Name * *"). Fluent's `Field` with `required` adds its own marker, and these labels add a hand-written `' *'` too: `CreateProjectWizard/CreateProjectStep.tsx:526` (Project Name), `CreateMatterWizard/CreateRecordStep.tsx` `renderLabel` (Matter Name, line 630), and `LookupField/LookupField.tsx:624` (every required lookup, `<Field label={renderLabel()} required={required}>` at line 647). Introduced 2026-03-19 (d474e46df6). Seen in the Create New Project wizard on dev. Filed: DI-007, #4053.

## D-046-1 — fix

`usePcfTheme` now returns `colorSchemeClassName` (a `makeStyles` class: `color-scheme: dark` / `light`). The ten hosts that set the scheme inline put the class on their `FluentProvider` instead: the seven Communication* hosts, RegardingResolver, DocumentRelationshipViewer, FormWizardHost. Fluent copies the class to every portal (checked in jsdom: the portal node carries the provider's atomic `color-scheme` class, and its merge hash differs). Tests (`hooks/__tests__/usePcfTheme.test.tsx`): the class sets the scheme for each theme; a portal inside the provider carries it and swaps on a theme change; negative — an inline style does not reach the portal. Pattern and constraint docs updated (`.claude/patterns/pcf/theme-management.md`, `.claude/constraints/theme-consistency.md`). Owner go 2026-12-10 to deploy. Superseded in the same day by the static class below (D-046-3), which the ten hosts now use too.

## D-046-3 — PCF hosts that set no `color-scheme` (FR-06 coverage)

Matter form, Spaarke Dark, 2026-12-10: Spaarke providers that compute `color-scheme: normal` — the header field control (`sprk_matternumber`), TrackingFieldTrio (`cc_1774031976947`: a text input and three checkboxes `normal`), the Monitor field, and three VisualHost charts. These hosts resolve the theme but never set a scheme (the class-based `PcfThemeHost` hosts, SemanticSearchControl and RelatedDocumentCount, use `PCF_HOST_PROVIDER_STYLE`, which has none; MatterHeader, RecordHeader, TrackingFieldTrio, VisualHost and ScopeConfigEditor were kept unchanged, regression row C17). Visible effect is small (Fluent checkboxes and inputs draw their own surfaces), but FR-06 says every PCF host that resolves the theme through the shared module sets the scheme on the roots it controls. Disposition: extended (owner go 2026-12-10), commit f63b5f7a5c. `getColorSchemeClassName()` in UIC `utils/themeStorage.ts` returns a static class (`sprk-color-scheme-dark` / `-light`) backed by one injected style element, so class hosts need no hook; `usePcfTheme` returns the same class. Applied to RecordHeader, RecordSection, VisualHost, SpeDocumentViewer (viewer and host), ScopeConfigEditor (index and shell), SemanticSearchControl, RelatedDocumentCount, UpdateRelatedButton, TrackingFieldTrio and `PcfThemeHost`. MatterHeader was retired on master (#3095). Guard: theme rule 9 `pcf-color-scheme` (`src/__tests__/themeGuards.test.ts`) fails the build for a PCF `FluentProvider` without the class or with an inline `colorScheme`; 7 must-fire and 9 must-not-fire controls; it found one host the sweep missed (SpeDocumentViewerHost), fixed before commit. Tests: themeGuards, usePcfTheme, themeStorage, 323 pass.

**Deploy (2026-12-10).** Master merged first (2c72bfa2f9; 167 commits, incl. bff-performance-r1). 18 PCFs rebuilt and imported; versions and results in the deploy table below. **Held: CommunicationConversationPanel** — dev runs 1.18.14 built from messaging-communication-app-r4 (tasks 011-013 and a config-read retry, not on master); a build from this branch would remove that work from dev. It gets the class when that branch reaches master and is redeployed. CommunicationTimeline and CommunicationTimelineRegarding were deployed by bff-performance-r1 today at 1.0.12 / 1.0.10 with code equal to this branch after the merge; they go out above those versions.

| Solution | Version on dev | Import |
|---|---|---|
| CommunicationActionsSolution | 1.3.34 | PASS (retry: first run hit "another solution installing") |
| CommunicationAttachmentsSolution | 1.3.10 | PASS |
| CommunicationConnectionsSolution | 1.8.1 | PASS |
| CommunicationMessageActionsSolution | 1.0.13 | PASS (retry) |
| CommunicationTimelineSolution | 1.0.13 | PASS (retry) |
| CommunicationTimelineRegardingSolution | 1.0.11 | PASS (retry) |
| RegardingResolverSolution | 1.6.13 | PASS |
| SpaarkeDocumentRelationshipViewer | 1.0.43 | PASS |
| SpaarkeFormWizardHost | 1.0.1 | PASS |
| RecordHeaderPcf | 1.1.17.0 | PASS |
| RecordSectionPcf | 1.0.1.0 | PASS |
| VisualHostSolution | 1.4.45 | PASS |
| SpaarkeSpeDocumentViewer | 1.0.34 | PASS |
| ScopeConfigEditorSolution | 1.3.3 | PASS |
| SpaarkeSemanticSearch | 1.1.101 | PASS |
| SpaarkeRelatedDocumentCount | 1.21.13 | PASS |
| UpdateRelatedButtonSolution | 1.0.3 | PASS |
| TrackingFieldTrioSolution | 1.0.74 | PASS |

Each confirmed from Dataverse (solution version equals the ZIP, newest importjob progress 100). Build: commit 11b6c78312, all 18 `build:prod` PASS, no bundled React.

**Live recheck (Matter form, 2026-12-10).** Dark: every Spaarke provider carries `sprk-color-scheme-dark` and computes `dark` — header (`sprk_matternumber`), FormWizardHost, TrackingFieldTrio, Monitor, the three VisualHost charts. The two providers without the class: the Power Apps application shell (Microsoft's, outside any Spaarke host) and the held CommunicationConversationPanel on `sprk_mattername` (root `dark` by its inline style). Light: the same providers carry `sprk-color-scheme-light` and compute `light`. In-app wizard: see SC-3.

**CommunicationConversationPanel 1.18.16 (2026-12-10, owner go).** It was held earlier because dev ran another project's build. After messaging-communication-app-r4 merged see #4010 (1.18.15: attach/open tasks 011–013 and the config-flag retry), this branch merged master and built 1.18.16, which is that code plus the class (284ee8c530). It is imported on dev and confirmed (solution 1.18.16, importjob 100). Live on Matter PAT-792345 Overview: in Dark the panel footer shows v1.18.16, the provider carries `sprk-color-scheme-dark` and computes `dark`, and the "Message preview" dialog portal carries the same class and computes `dark` (D-046-1 now fixed for this host too). In Light the provider shows `sprk-color-scheme-light` and computes `light`. The browser was left in Light. messaging-r4 task 030 reuses this build.

**Review (one adversarial pass on 1c0d82b623 + f63b5f7a5c, 2026-12-10).** Fixed in scope:
- F1: RelatedDocumentCount's theme-wiring suite failed (`Cannot use import statement outside a module`): the new deep `dist/utils/themeStorage` import had no Jest mapper. Added the SemanticSearchControl mapper; both wiring tests now assert the provider's `className` for the stored choice (light and dark).
- F4 (pre-existing, FR-06 "updates on a theme change"): ScopeConfigEditor and UpdateRelatedButton had no theme listener, so a switch in another tab did not reach them; `_cleanupThemeListener` was never set. Both now use `PcfThemeHost` (init / refresh / dispose) and take the class from the resolved theme. Redeployed: ScopeConfigEditor 1.3.4, UpdateRelatedButton 1.0.4.
- Dead file `ScopeConfigEditor/components/ScopeEditorShell.tsx` (imported nowhere) deleted.
- F2 doc drift: the `themeStorage.ts` exports table gains the two new exports; usePcfTheme test comments no longer describe Griffel atomic classes; spec FR-24 lists the ninth guard; pattern header bumped.

Known limits recorded, not fixed:
- K2: RecordHeader, RecordSection, VisualHost, RelatedDocumentCount and SemanticSearchControl take the class from the stored choice while the theme can be `teamsHighContrastTheme` (Teams high-contrast token). Then the provider says `color-scheme: light` with a high-contrast theme; under OS forced-colors the browser overrides the scheme. Before this change these hosts set no scheme.
- K1: guard rule 9 does not see an aliased or namespaced `FluentProvider`, a `const P = FluentProvider`, `jsx()`/`h()`, or a class cached in `init`; no PCF uses any of these today. It reports `mergeClasses(…, colorSchemeClassName)` (safe direction).
- K1: rule 9 scans `src/client/pcf/**` only. Providers inside shared components (UIC DataGrid header and menus, `SprkSidePaneHost`, `PdfHighlightViewer`, AI widgets' `InsightSummaryCard`) are not scanned; no PCF imports any of them today.
- K2: the class rules are injected into the global `document` once per id; a provider with another `targetDocument` would get the class without the rule (none exists). Changing the rule text later needs a new style id.
