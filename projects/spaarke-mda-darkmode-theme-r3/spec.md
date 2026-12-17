# MDA Dark Mode Theme R3 - AI Implementation Specification

> **Status**: Ready for Implementation
> **Created**: 2026-11-29
> **Source**: design.md (owner decisions D1–D5 of 2026-11-29); evidence in `notes/theme-review-findings-2026-11-29.md` (findings F1–F15) and `notes/evidence/`

## Executive Summary

Users can't find the Theme switch on most pages. Record-launched wizards sit in a light platform frame. Several Spaarke surfaces render the wrong theme or light native chrome in dark mode.

R3 does five things:
- puts a Light/Dark switch (no Auto) on every entity view, main form and full-page custom page;
- fixes the visible dark-mode defects in the shared library and in the surfaces that bypass it;
- makes the stored choice follow the user across devices;
- opens record-launched wizards in Spaarke's own themable `SprkModal`, once a spike proves a form-level host works;
- locks the rules in with guards.

## Scope

### In Scope
- **Shared library visual fixes:**
  - block-level wizard step headers (#3358);
  - CSS `color-scheme` that follows the resolved theme;
  - canonical thin scrollbars on every wizard and modal scroller;
  - tokens instead of hard-coded colours.
- **Theme module:**
  - remove "Auto";
  - simplify resolution to the stored choice, defaulting to light;
  - working Dataverse sync where users are (Console, standalone LegalWorkspace, ribbon menu);
  - one URL-flag routine, with the MDA-shell switch limited to model-driven hosts;
  - robustness and tests.
- **Surfaces that bypass the module:** DocumentUploadWizard, SpeDocumentViewer PCF, the EventCommands dialogs, `sprk_todo_hide_tabnav.js`, and the 8 PCFs with no theme listener.
- **Theme switch reach:**
  - one ribbon definition covering HomepageGrid and Form on every table;
  - `ThemeToggle` in the header of every full-page code page;
  - cleanup of the stale ribbon sources and an export of the unsourced Application Ribbon.
- **Record launches in `SprkModal`:**
  - spike A (form-level host);
  - spike B (template-location ribbon);
  - if spike A passes, rollout to the create wizards launched from main forms and their subgrids, and from the VisualHost "+";
  - the ADR-006 amendment that makes it legal.
- **Rules and records:** a single theme rule statement, ADR-021 theme table, docs, source-scan guards, and a correction of r2's status files.
- **Evidence for the Event wizard palette difference (#3360):** capture it; pin one Fluent version only if it shows drift.

### Out of Scope
- **Theming the MDA shell, header or navigation**, and the `navigateTo` dialog frame. There is no CSS or DOM injection into platform chrome (ADR-050), with one named exception: the header logo swap (FR-26). The frame stays a documented platform limit wherever `navigateTo` remains.
- **Brand themes** (`spaarkeLight`/`spaarkeDark`), new high-contrast work, and the SharePoint Embedded preview iframe (D4; r1 and r2 exclusions). Existing `teamsHighContrastTheme` use is left as it is.
- **Office add-ins**, which keep their own theme isolation (r2 exclusion).
- **ebilling-r1 items:** #3359, and Invoice Review opening the correction wizard through `navigateTo` (F13). The invoice double header and the firm list were fixed by PR #3369, merged 2026-11-29.
- **smart-todo-r3:** the `sprk_eventtodo` table and ribbon cleanup on dev.
- **The Theme switch inside** wizards, modals, side panes, subgrids or any embedded component (D3).
- **Data migration** of stored `auto` values (assumption 1).
- **Deployment to test or production**, which goes through the normal release (assumption 6).

### Affected Areas
- `src/client/shared/Spaarke.UI.Components/src/utils/themeStorage.ts`, `utils/useWizardPageBootstrap.ts`, `utils/xrmContext.ts` (`detectThemeFromHost`), `utils/themeDetection.ts`: the theme module and its stray helpers.
- `src/client/shared/Spaarke.UI.Components/src/hooks/useTheme.ts`, `components/ThemeToggle/`: the toggle hook and control.
- `src/client/shared/Spaarke.UI.Components/src/components/Wizard/` (`WizardShell.tsx`, `InAppWizardHost.tsx`, the new `WizardStepHeader`), `components/WorkspaceShell/wizardLaunchers.ts`: wizard chrome and the in-app launch seam.
- `src/client/shared/Spaarke.UI.Components/src/components/{CreateRecordWizard,CreateEventWizard,CreateReportCardWizard,CreateTodoWizard,WizardFollowOns}/`: the five broken step headers.
- `src/client/shared/Spaarke.UI.Components/src/components/{SprkModal,SummarizeFilesWizard,EmailComposer,DataGrid}/`, `theme/regardingRowStyles.ts`, `theme/scrollbar.ts`: scrollbars and colours.
- `src/client/shared/Spaarke.UI.Components/src/pcf-safe.ts`: the new `usePcfTheme` export.
- `src/client/shared/Spaarke.UI.Components/src/components/DataGrid/DataGridPageShell.tsx`: `ThemeToggle` for full-page grid pages.
- `src/solutions/SpaarkeAi/src/App.tsx`: the Console `ThemeToggle` and Dataverse sync (hot path).
- `src/solutions/LegalWorkspace/src/LegalWorkspaceApp.tsx`: move to the shared sync.
- `src/solutions/DocumentUploadWizard/` (`index.html`, `src/main.tsx`, components): move to the shared bootstrap.
- `src/solutions/EventCommands/dialogs/sprk_event_{complete,reschedule,reassign}_dialog.html`: read the stored theme.
- Every full-page code page in the sitemaps: `ThemeToggle` in its header.
- `src/client/webresources/js/sprk_ThemeMenu.js`, `sprk_wizard_commands.js`, `sprk_secure_child_ribbon.js`, `sprk_todo_hide_tabnav.js`, plus their `src/dataverse/solutions/SpaarkeMaster/WebResources/` copies.
- `src/client/pcf/SpeDocumentViewer/`, `VisualHost/`, `ThemeEnforcer/` (retire?), `Communication{Actions,Attachments,Connections,ConversationPanel,MessageActions,Timeline,TimelineRegarding}/`, `RegardingResolver/`.
- A form-level wizard host for phase 6: a new PCF, or RecordHeader/MatterHeader.
- `infrastructure/dataverse/ribbon/`: the new single theme definition and its script; removal of `ThemeMenuRibbons/`, the `WorkAssignmentRibbons` duplicate and stale copies; `src/dataverse/solutions/SpaarkeMaster/Entities/*/RibbonDiff.xml` re-exported after import.
- `.claude/constraints/theme-consistency.md`, `.claude/patterns/pcf/theme-management.md`, `.claude/patterns/ui/fluent-v9-theming.md`, `.claude/patterns/ui/record-modal-selection.md`, `.claude/adr/ADR-021-fluent-design-system.md`, `.claude/adr/ADR-006-pcf-over-webresources.md` (amendment), `docs/adr/` (full ADR-006), `docs/architecture/ui-dialog-shell-architecture.md`, `docs/standards/MODAL-DESIGN-SYSTEM.md`.
- `projects/spaarke-mda-darkmode-theme-r2/{README.md,current-task.md,tasks/TASK-INDEX.md}`: status correction.

## Requirements

### Functional Requirements

**Phase 0 — evidence and spikes**

1. **FR-01: Event wizard palette evidence** (F10, #3360).
   - Record, in `notes/`, the computed `--colorNeutralBackground1` and `--colorBrandBackground` of the Event wizard in dark mode. Capture both hosts: the Console Quick Start, and the Matter command bar.
   - Record the deployed `sprk_createeventwizard` modified date.
   - Acceptance:
     - the note states equal or different values, with a cause;
     - FR-22's pin is in scope only if the values differ for a bundle or version reason.

2. **FR-02: Application Ribbon export** (F15).
   - The dev `ApplicationRibbon` solution, including the `sprk.Global.ThemeMenu.*` action, is exported read-only into source.
   - Acceptance: a repo file contains `sprk.Global.ThemeMenu.FlyoutAnchor.CustomAction` matching dev.

3. **FR-03: Spike A, form-level wizard host** (D1).
   - One wizard (Create Event) opens from a Matter main form's command bar in `SprkModal` rendered by a host on the form, on dev, behind the owner's go.
   - Acceptance: a note in `notes/` answers each of these with evidence:
     - (1) whether the ribbon script reaches the host through a supported, same-origin path;
     - (2) whether the wizard runs under platform React 16/17 and the platform Fluent version;
     - (3) the host PCF bundle size against the 5 MB limit;
     - (4) whether BFF calls authenticate through `@spaarke/auth`;
     - (5) whether the side-pane lookup and the email compose behave inside the wizard;
     - (6) whether a home-grid host is possible (this input feeds FR-21).
   - The note ends with a pass or fail verdict. A fail stops FR-19 and returns D1 to the owner.

4. **FR-04: Spike B, template-location ribbon** (D3).
   - One Application Ribbon command with `{!EntityLogicalName}` HomepageGrid and Form locations is imported on one test table on dev, behind the owner's go.
   - Acceptance: the note records whether it renders on that table's view and main form, and whether it is absent from subgrids.

**Phase 1 — shared library visual fixes**

5. **FR-05: `WizardStepHeader`** (F4, #3358).
   - A shared component renders a step's title and subtitle on separate lines.
   - It replaces the headers in `CreateRecordWizard.tsx:707-713`, `CreateEventStep.tsx:209-213`, `CreateReportCardStep.tsx:224-228`, `CreateTodoStep.tsx:178-182` and `CreateEventFollowOnStep.tsx:84-88`. The other 19 step files migrate when the diff is mechanical.
   - Acceptance:
     - a render test asserts that title and subtitle are block-level;
     - the five steps show the subtitle on its own line in light and dark;
     - **negative:** none of the 19 already-correct steps changes its layout;
     - no file outside `WizardStepHeader` declares a `stepSubtitle` style for a migrated step.

6. **FR-06: `color-scheme` follows the theme** (F5).
   - Every code page and PCF host that resolves the theme through the shared module sets CSS `color-scheme` to `dark` or `light` on the root it controls.
   - It updates on a theme change.
   - Acceptance:
     - in dark mode the computed `color-scheme` of the page root is `dark`, and native scrollbars and form controls render dark;
     - **negative:** in light mode it is `light`.

7. **FR-07: Thin scrollbars** (F5).
   - Scrollers use the canonical styles:
     - `WizardShell` roots use `thinScrollbarDescendantStyle`, and `contentArea` uses `thinScrollbarStyle`;
     - `SummaryResultsStep`, `RecipientField`, `PreviewModal`, the DataGrid header menus, and DocumentUploadWizard `AddFilesStep` and `SummaryStep` use the canonical style;
     - `SprkModal.body` uses the canonical object instead of its hand-rolled rules.
   - Acceptance:
     - each listed scroller shows the 8 px token thumb in both themes;
     - the guard in FR-24 passes, with a baseline listing any remaining known violations.

8. **FR-08: Tokens instead of hard-coded colours** (F9, F8).
   - Replace the hard-coded colours with tokens in:
     - `theme/regardingRowStyles.ts:46,57`;
     - `CommunicationConnectionsApp.tsx:129`;
     - `RegardingResolverApp.tsx:385`;
     - the error fallbacks in `sprk_communicationconversationpage/src/main.tsx:88` and `FindSimilarCodePage/src/main.tsx:102`;
     - the SpeDocumentViewer overlay (`css/SpeDocumentViewer.css:198`).
   - Acceptance: these sites have no hex, rgb or named colour, and the text is readable in dark mode.

**Phase 2 — theme module**

9. **FR-09: Remove "Auto"** (D2, F11).
   - The preference type is `'light' | 'dark'`.
   - A stored `auto`, missing or unknown value resolves to light.
   - The ribbon menu offers Light and Dark only.
   - `ThemeToggle` shows the mode actually in effect.
   - Acceptance:
     - no UI label or tooltip contains "Auto", "follows system" or "follows app";
     - **negative:** a stored `auto` renders light on every surface and does not throw.

10. **FR-10: One resolution rule** (F11).
    - The theme resolves from the stored choice, and defaults to light when none is stored.
    - The navbar-luminance guess and the URL flag stop being inputs to resolution. The URL flag stays only as the shell switch (FR-12).
    - PCF and code page resolution give the same answer for the same stored value.
    - Acceptance:
      - with the stored value `dark`, every surface renders dark;
      - with `light` or none, every surface renders light, whatever the navbar colour or URL.

11. **FR-11: Dataverse sync where users are** (F6, r2 FR-12–14).
    - **Where it lives** (owner, 2026-11-29): `useTheme` gains optional `{ webApi, userId }`. With them it runs the sync below; without them it behaves exactly as today. No new hook.
    - **On load:**
      - the Console and standalone LegalWorkspace read the user's `sprk_userpreference` theme row;
      - the newer of the Dataverse value and the local value wins, compared by `modifiedon` against a local change stamp;
      - a sync that changes the value re-renders and applies the choice to the MDA shell.
    - **On change:**
      - the Console, LegalWorkspace and the ribbon menu persist the new value, and the write completes (or times out after 2 s) before any shell reload;
      - reading a value during sync does not write it back.
    - Acceptance:
      - setting Dark on one device shows Dark on a second device after its first load;
      - **negative:** a Dataverse value older than the local change stamp does not override the local choice;
      - a sync makes no echo write.

12. **FR-12: One URL-flag routine** (F12, F14).
    - `applyMdaTheme` is the single implementation:
      - it parses with `URL`/`URLSearchParams`, merges into an existing `flags` value and is safe with a fragment;
      - it does nothing unless the top window is a model-driven app.
    - `sprk_ThemeMenu.js` holds a hand-synced copy guarded by a parity test.
    - ThemeEnforcer is retired if FR-15 covers it (assumption 4).
    - Acceptance:
      - toggling the theme in the external SPA does not change its URL or reload it;
      - a URL with a `#fragment` or an existing `flags=` value gets one correct flag;
      - the parity test fails if the two copies diverge.

13. **FR-13: Module robustness** (F14, r2 NFR-03).
    - Storage access is guarded: a blocked `localStorage` yields light and never throws.
    - `userId` is validated as a GUID before any query.
    - A failed sync or persist logs one `warn`.
    - `xrmContext.detectThemeFromHost` and `utils/themeDetection.ts` are folded into the module or deleted.
    - Acceptance:
      - tests cover sync, persist, `applyMdaTheme`, blocked storage and an invalid `userId`;
      - no exported theme-detection function exists outside `themeStorage.ts`.

**Phase 3 — surfaces that bypass the module**

14. **FR-14: DocumentUploadWizard on the shared bootstrap** (F7).
    - The page resolves and listens through `useWizardPageBootstrap`.
    - `getTheme()` and the `theme=` parameter are removed from `sprk_wizard_commands.js`.
    - Acceptance:
      - the wizard matches the stored theme at open and follows a change while open;
      - `spaarke_theme` (underscore) appears nowhere in source.

15. **FR-15: No OS theme anywhere** (F8).
    - Move these off the OS theme:
      - SpeDocumentViewer PCF: use the shared resolver and listener;
      - the three EventCommands dialogs: read `spaarke-theme`, minimal change (assumption 5);
      - `sprk_todo_hide_tabnav.js`: retire its theme code (dialog-frame recolour and modal scrollbar injection), which is where its OS fallback lives. The To Do dialog then has the platform frame, like every other record-form dialog (owner, 2026-11-29).
    - Acceptance:
      - `prefers-color-scheme` appears in no production file outside `src/client/office-addins/**`;
      - **negative:** with the OS dark and Spaarke set to Light, these surfaces render light.

16. **FR-16: Every PCF follows a change live** (F14).
    - A `usePcfTheme(context)` hook is exported from `pcf-safe`.
    - The 7 Communication* hosts and RegardingResolver adopt it.
    - Acceptance: changing the theme in another tab re-renders these controls without a reload.

17. **FR-17: VisualHost "+" titles** (F13).
    - On its `navigateTo` fallback path, the VisualHost "+" passes the same dialog titles as the ribbon scripts.
    - Acceptance: the frame title is the same whichever button opened the wizard.

**Phase 4 — Theme switch on main surfaces (D3)**

18. **FR-18: One ribbon definition** (F1, F15).
    - A single source definition, deployed by a script with dry-run, `-Apply` and `-Verify`, puts the Light/Dark switch on the HomepageGrid and main Form command bar of every table in the Spaarke apps.
    - The same import removes the 11 per-entity copies and the global action.
    - Acceptance:
      - the switch appears on the view and the main form of `sprk_matter`, `sprk_document`, `sprk_budget`, `sprk_organization` and one platform table (e.g. `contact`);
      - **negative:** the switch does not appear on subgrids, and no table shows two;
      - `-Verify` reports no per-entity `sprk.ThemeMenu.*` rows and no SubGrid location;
      - the `ThemeMenuRibbons` folder (with its wrong `sprk_eventtype`), the `WorkAssignmentRibbons` duplicate and the stale copies are gone from source.

19. **FR-19: `ThemeToggle` on custom pages** (D3, F1).
    - Every full-page code page reachable from the app sitemaps shows `ThemeToggle` in its header when it runs full-page. The Console places it next to `DisplaySizeMenu`. `DataGridPageShell` pages get it from the shell.
    - Acceptance:
      - each listed page shows the toggle at full page;
      - **negative:** no toggle appears when the page is embedded (Console tabs, side panes, dialogs, wizards).

**Phase 6 — record launches in `SprkModal` (conditional on FR-03 passing)**

20. **FR-20: Form-level wizard host.**
    - A host on main forms mounts the existing `InAppWizardHost` through the `wizardLaunchers` seam. It is either a dedicated PCF or RecordHeader/MatterHeader, whichever spike A chooses.
    - The ribbon scripts (`sprk_wizard_commands.js`, `sprk_secure_child_ribbon.js`) and the VisualHost "+" open these wizards in-app in `SprkModal` when the host is present: Create Matter, Project, Event, To Do, Report Card, Invoice and Work Assignment, Document Upload, and Summarize Files. They fall back to `navigateTo` otherwise.
    - Acceptance, for each wizard launched from a main form or its subgrids:
      - one header and one close control;
      - fully themed in dark mode, with no platform frame;
      - `dismiss="explicit"` and `uiScale`;
      - on completion the form refreshes as it does today.
    - **Negative:** with the host absent (for example on a form without it), the launch still opens through `navigateTo`.

21. **FR-21: Home-grid "New" launches.**
    - Behaviour is decided after spike A (Unresolved Question 1).
    - Acceptance: the decision is recorded in `notes/` and implemented, or deliberately left on `navigateTo`.

**Conditional and closing**

22. **FR-22: Fluent version pin** (F10).
    - Only if FR-01 finds version drift, the wizard pages pin one Fluent v9 version.
    - Acceptance: the Event wizard shows equal computed palette values in both hosts.

23. **FR-23: Rules and docs** (F15, D1–D4).
    - `.claude/constraints/theme-consistency.md` is the single rule statement: Light/Dark only, the FR-10 resolution rule, the D3 placement rule.
    - The two pattern files point to it, with their contradictions removed.
    - ADR-021's theme table shows the stock Fluent themes.
    - ADR-006 is amended in two revisions (Path B; owner chose the split 2026-11-29):
      - revision 2.2, the named theme-menu allowance for `sprk_ThemeMenu.js` (ADR Tensions row 2), merges in the same PR as FR-09's first `sprk_ThemeMenu.js` change;
      - revision 2.3, the form-level wizard host (ADR Tensions row 1), merges with FR-20's code, only if spike A passes.
    - `docs/architecture/ui-dialog-shell-architecture.md` gets two changes:
      - it marks the URL flag as undocumented and unsupported;
      - it replaces its "every main entity needs the Theme menu ribbon" prose with the FR-18 procedure.
    - `MODAL-DESIGN-SYSTEM.md` and `record-modal-selection.md` record the record-launch outcome.
    - Acceptance: no two of these documents state conflicting theme rules.

24. **FR-24: Guards** (enforcement ladder).
    - Source-scan tests, each with must-fire and must-not-fire controls and a ratchet baseline where violations exist, fail on:
      - `prefers-color-scheme` outside `src/client/office-addins/**`;
      - the `spaarke_theme` key;
      - a local `getEffectiveDarkMode` or `getUserThemePreference`;
      - an embedded `WizardShell` or `InvoiceSubmissionWizard` under a platform-hosted page without `hideTitle`;
      - a UIC `overflow: auto|scroll` slot without a thin-scrollbar spread;
      - a `stepSubtitle` style outside `WizardStepHeader`;
      - hex colours in UIC style code;
      - an `'auto'` theme value;
      - a PCF `FluentProvider` without the color-scheme class, or with an inline `colorScheme` (added by task 046, D-046-1/D-046-3: rule 9 `pcf-color-scheme`).
    - Acceptance: CI runs each guard, and each guard has a test proving it fires.

25. **FR-25: r2 status correction** (F15).
    - Update r2's `README.md`, `TASK-INDEX.md` and `current-task.md` to show the ribbon deployed 2026-03-31, with the open gaps pointing to r3.
    - Acceptance: no r2 file says "pending deployment" or shows 042 as blocked.

26. **FR-26: Header logo follows the theme** (owner, 2026-11-29).
    - The app header shows the black Spaarke logo in Light and the white one in Dark.
    - `sprk_ThemeMenu.js` keeps its logo swap (`updateLogo`/`initLogo`). It changes only the `src` of the Spaarke logo image in the app header, between the two Spaarke logo web resources, and does nothing else to header DOM.
    - Light uses the existing black logo `sprk_SpaarkeBlackFullLogoSVG`. The script's current light logo, `sprk_spaarkefulllogoSVG`, is grey (`#9C9C9C`) in source. No logo asset is created or edited.
    - The dark check reads the parsed theme flag (FR-12), not a substring match.
    - If the logo image is not found, the swap stops quietly after its retries and never throws.
    - Why not the app theme's logo setting: a modern theme takes one `logoWebResource` and has no Light/Dark variant, so it cannot switch.
    - Acceptance: on dev, the header logo is black in Light and white in Dark after a switch and after a fresh load.

### Non-Functional Requirements
- **NFR-01, no flash of the wrong theme:** the first render uses the synchronously read stored choice. A Dataverse result that differs causes at most one re-render.
- **NFR-02, change latency:** Spaarke surfaces re-render within one React render cycle of a change (under 100 ms perceived). The MDA shell reload waits at most 2 s for the Dataverse write.
- **NFR-03, never throw:** theme resolution, sync and the ribbon enable rule never throw. Failures fall back to light, or to the local value, and log once.
- **NFR-04, PCF limits:** any PCF changed or added stays under 5 MB, uses platform React 16/17 and Fluent (ADR-022), and imports the shared library through `dist/` or `pcf-safe` paths only.
- **NFR-05, accessibility:** both themes meet WCAG 2.1 AA text contrast on every changed surface. The in-app wizard keeps focus trap, Escape behaviour per `dismiss="explicit"`, and keyboard reach of its close control.
- **NFR-06, no hard-coded colour:** every changed surface uses tokens only (ADR-021 / ADR-050).
- **NFR-07, deploy safety:** every dev write needs the owner's go each time: ribbon import, web resource upload, form change, PCF or code-page deploy. Each goes through the current gates (uac-r2 ribbon merge, `/code-page-deploy`, `/pcf-deploy`). Every code page and PCF that bundles a changed shared component is rebuilt, from the import graph at the time.

## Technical Constraints

### Applicable ADRs
- **ADR-021**: Fluent v9 design system, tokens only, dark mode; Spaarke controls theme, not the OS.
- **ADR-012**: shared components live in `@spaarke/ui-components`. React 19-compatible, with React 16/17 verified for PCF consumers.
- **ADR-022**: PCF platform libraries, React 16/17, no bundled React, under 5 MB.
- **ADR-006**: Code Pages for wizards; ribbon scripts are invocation only. **Amended by this project (Path B)** for the form-level wizard host.
- **ADR-050**: one modal shell (`SprkModal`/`WizardShell`); in-app launch rule; `hideTitle` under platform chrome; no injection into platform chrome; `dismiss="explicit"`, `uiScale`.
- **ADR-051**: canonical thin scrollbar; no hand-rolled `::-webkit-scrollbar`.
- **ADR-028**: auth via `@spaarke/auth` for the BFF calls the wizards make from a PCF host.
- **ADR-038**: testing strategy; guard tests and behaviour tests, no coverage targets.

### MUST Rules (from ADRs)
- ✅ MUST use Fluent v9 and semantic tokens only. Zero hex, rgb or named colours in changed UI (ADR-021, ADR-050).
- ✅ MUST resolve the theme only through `@spaarke/ui-components` `themeStorage`. Key `spaarke-theme` only (theme-consistency.md, ADR-012).
- ❌ MUST NOT consult OS `prefers-color-scheme` (ADR-021; Office add-ins excepted).
- ✅ MUST apply `thinScrollbarStyle` / `thinScrollbarDescendantStyle` to scrollers (ADR-051).
- ❌ MUST NOT hand-roll `::-webkit-scrollbar` rules (ADR-051).
- ✅ MUST build every modal and wizard on `SprkModal` / `WizardShell`, with `dismiss="explicit"` and `uiScale` (ADR-050).
- ✅ MUST render `WizardShell` embedded with `hideTitle` under platform chrome (ADR-050).
- ❌ MUST NOT inject CSS into, or manipulate the DOM of, platform dialog chrome (ADR-050).
- ✅ MUST use React 16 APIs and platform libraries in PCFs. MUST NOT bundle React; stay under 5 MB (ADR-022).
- ✅ MUST import the shared library in PCFs through `dist/` deep paths or `dist/pcf-safe` (`src/client/pcf/CLAUDE.md`).
- ❌ MUST NOT reference `ComponentFramework.*` in shared components (ADR-012).
- ✅ MUST keep ribbon scripts minimal, as amended for the host hand-off (ADR-006 Path B).

### Existing Patterns to Follow
- `src/client/shared/Spaarke.UI.Components/src/components/Wizard/InAppWizardHost.tsx` and `components/WorkspaceShell/wizardLaunchers.ts`: the in-app launch seam to mount on forms (FR-20).
- `src/client/pcf/CommunicationConversationPanel/CommunicationConversationPanel/ConversationModal.tsx`: `SprkModal` inside a PCF.
- `src/client/pcf/MatterHeader/control/MatterHeaderHost.tsx:73-102`: PCF theme state with listener and cleanup (`usePcfTheme` source).
- `src/client/shared/Spaarke.UI.Components/src/utils/useWizardPageBootstrap.ts`: code-page wizard bootstrap (FR-06, FR-14).
- `infrastructure/dataverse/ribbon/CreatePrivilegeRibbons/Set-CreatePrivilegeRibbon.ps1`: dry-run / `-Apply` / `-Verify` shape. `infrastructure/dataverse/ribbon/AccessRibbons/Merge-AccessRibbon.ps1`: merge from live (FR-18).
- `src/client/shared/Spaarke.UI.Components/src/__tests__/wizardLookupPatternGuard.test.ts`: Jest source-scan guard pattern (FR-24). `scripts/quality/client-lint/`: cross-package lint.
- `UIC/components/CreateRecordWizard/CreateRecordWizard.tsx:874`: `hideTitle={embedded}` reference.
- `.claude/patterns/ui/thin-scrollbar.md`, `.claude/patterns/ui/modal-shell.md`, `.claude/patterns/ui/record-modal-selection.md`, `.claude/patterns/ui/wizard-side-pane-lookup-and-email-compose.md`.

## Placement & New Components (per CLAUDE.md §10 / §11)

### Hot-Path Declaration

Canonical copy: `design.md` § Hot-path declaration.

```xml
<hot-path-declaration>
  <bff>N</bff>
  <spaarkeai>Y</spaarkeai>  <!-- src/solutions/SpaarkeAi/src/App.tsx: ThemeToggle + theme sync; narrow -->
  <ci-workflows>N</ci-workflows>  <!-- guards run in existing jest / client-lint jobs -->
  <skill-directives>N</skill-directives>  <!-- .claude/constraints/theme-consistency.md and patterns are edited (main session), no skill files -->
  <root-claude-md>N</root-claude-md>
</hot-path-declaration>
```

There is no BFF work and no background work, so no placement justification is needed.

### New Components (§11 three-question gate)

| New component | Existing overlap (`notes/reuse-scan.md`) | Can extend instead? | Cost-of-doing-nothing (concrete failure) |
|---|---|---|---|
| `WizardStepHeader` (UIC `components/Wizard/`) | None found (searched `WizardStepHeader`, `StepHeader`, `stepTitle/subtitle` in `components/Wizard`); 24 hand-copied header pairs | No: `WizardShell` step config would change every `renderContent` signature | Five wizards show "TitleSubtitle" on one line (#3358), and the next step file copies the broken variant |
| `usePcfTheme(context)` (UIC `pcf-safe`) | `themeStorage.ts:263,383` primitives; per-PCF `ThemeService` wrappers; inline in `MatterHeaderHost.tsx:79-99` | Yes: composed of the existing primitives, no new logic | 8 PCFs keep a stale theme after a change in another tab |
| Theme sync (extension of `useTheme`, not a new hook) | `themeStorage.ts:510,544`; `hooks/useTheme.ts:38` | **Yes** (owner, 2026-11-29): `useTheme` gains optional `{ webApi, userId }` and calls the existing `syncThemeFromDataverse`/`persistThemeToDataverse`. Modify-only; no new export | Cross-device sync stays dead in the Console (r2 FR-13/14 unmet) |
| Single theme ribbon definition + script | `Set-CreatePrivilegeRibbon.ps1`, `Merge-AccessRibbon.ps1`, `Export-ThemeRibbon.ps1`; replaces 11 per-entity copies and one unsourced global action | Yes: copies the existing script shape. It is a new definition, but it removes 12 | Every table added since March, and every future table, lacks the Theme switch |
| Form-level wizard host (phase 6) | `InAppWizardHost.tsx:177`, `wizardLaunchers.ts` (Console only); `SprkModal` in PCFs via `pcf-safe` | Yes: mounts the existing host. If RecordHeader/MatterHeader can carry it, there is no new control | Record-launched wizards keep a light platform frame and stay inconsistent with the Console (D1) |

Everything else modifies existing surface: `applyMdaTheme`, `ThemeToggle`, `DataGridPageShell`, `useWizardPageBootstrap`, the ribbon scripts and the PCF hosts.

## ADR Tensions (per CLAUDE.md §6.5)

| ADR | Rule challenged | Conflict | Path | Rationale |
|---|---|---|---|---|
| ADR-006 | "MUST keep ribbon/command bar scripts minimal (invocation only — call `navigateTo`, nothing else)"; "MUST use Code Page for all new standalone dialogs, wizards"; "MUST NOT embed complex dialog UI inline in a PCF when it should be a standalone Code Page"; "MUST use PCF only for form-embedded controls requiring bound properties" | FR-20 has the ribbon scripts hand the launch to a form-level PCF host. That host renders the shared wizards in `SprkModal`. This is the only route to a themed, single-header record launch, because the `navigateTo` frame cannot be themed. ADR-050's launch rule already names "PCFs with the component in their bundle" as in-app callers, so the two ADRs disagree | **B — amendment** (owner chose 2026-11-29) | The conflict is general, not specific to this project: any record-launched Spaarke modal meets it. The amendment allows exactly one pattern: a form-level host that mounts the shared `InAppWizardHost`, with ribbon scripts calling it and falling back to `navigateTo`. The code pages stay for the fallback and other hosts. Drafted after spike A passes; merges with FR-20's code. Alternatives rejected: A (the tension is not specific to r3); C (keeps the light frame the owner asked to avoid) |
| ADR-006 | "MUST NOT add business logic to ribbon scripts" | `sprk_ThemeMenu.js` already persists the theme to Dataverse and redirects the shell (r2). FR-11/FR-12 keep that behaviour, corrected, as a parity-tested copy, because a plain web resource cannot import the shared module. FR-26 keeps its header logo swap, the one change it makes to header DOM, which Microsoft lists as unsupported | **B — amendment** (owner chose 2026-11-29): an explicit, named allowance for the theme menu only, as its own ADR-006 revision (2.2). It merges first, in the same PR as FR-09's `sprk_ThemeMenu.js` change, so it does not wait on spike A | Moving the logic out would need a built bundle for one ribbon script. The allowance covers the preference save and the shell reload in `sprk_ThemeMenu.js`, nothing else; other ribbon scripts stay invocation-only. 2026-12-11 (task 090, owner chose Path C for the save): the theme switch no longer saves a record. While a form has unsaved edits it reads the form's dirty state, tells the user to save first and changes nothing, so it stays inside revisions 2.2 and 2.3 |
| ADR-006 | "MUST keep ribbon/command bar scripts minimal (invocation only)"; "MUST NOT add business logic to ribbon scripts"; "MUST use Code Page for all new standalone dialogs" | The Event form commands Complete, Reschedule and Reassign (`src/solutions/EventCommands/sprk_event_ribbon_commands.js`) call the BFF and check the event's status before acting, and open three hand-built HTML dialogs. The dialogs predate r3 (February 2026); r3 moved the writes to the BFF, styled the dialogs for dark mode and added them to SpaarkeMaster | **A — project exception** (owner chose 2026-12-11, task 090 review) | The commands are live and tested (86 jest tests, including a dark-contrast guard). Rebuilding them as a Code Page is new UI work outside r3's theme scope; it is filed as #4188 (DI-009). Alternatives rejected: C now (a rebuild late in the project); B (the rule is right; this code is what lags) |

All other listed ADRs apply without exception.

## Success Criteria
1. [ ] **Every entity view and main form, and every full-page code page, has the Light/Dark switch. Subgrids, wizards, modals and embedded surfaces have none.** Verify by: `-Verify` output; a browser check on Matter, Document, Budget, Organization and Contact (view and form); the Console, the Events page and one grid page (full page and embedded).
2. [ ] **No surface offers or labels "Auto", and a stored `auto` renders light.** Verify by: guard test; manual check with `spaarke-theme=auto`.
3. [ ] **With Spaarke set to Dark, every Spaarke surface renders dark, including native scrollbars and form controls. With Light, everything is light, even with the OS dark.** Verify by: manual pass on dev over the FR-05–FR-16 surfaces in both OS modes.
4. [ ] **Wizard step titles and subtitles sit on separate lines in all 24 step files.** Verify by: render test; visual check of the five fixed steps.
5. [ ] **A Dark choice on one device appears on another after one load, and a stale Dataverse value never overrides a newer local choice.** Verify by: unit tests for sync and persist; a two-browser-profile check on dev.
6. [ ] **Record-launched create wizards open in `SprkModal`, fully dark, with one header and one close, and fall back to `navigateTo` without the host** (if spike A passed). Verify by: per-wizard check on dev from a main form and its subgrid; one fallback check.
7. [ ] **The guards in FR-24 run in CI and each fires on its control.** Verify by: CI run; must-fire tests.
8. [ ] **No `prefers-color-scheme` or `spaarke_theme` outside the allowed scope, and no local theme-detection function.** Verify by: guard output.
9. [ ] **The rule documents agree. The ADR-006 amendment and the ADR-021 table are merged.** Verify by: review of the FR-23 file set.
10. [ ] **r2's status files reflect the deployed state.** Verify by: reading the three files.
11. [ ] **The header logo is black in Light and white in Dark.** Verify by: jsdom test of the swap; a check on dev after a switch and after a fresh load (FR-26).

## Dependencies

### Prerequisites
- PR #3369 (ebilling-r1) merged 2026-11-29. Done; it unblocks phase 1.
- Owner go for each dev write (spikes A and B, ribbon import, form change, deploys).
- The dev ribbon gate: uac-r2 owns the entity-ribbon merge tooling and sequencing.

### External Dependencies
- Dataverse dev environment access for read-only exports and the gated imports.
- Platform behaviour verified on Microsoft Learn on 2026-11-29 (evidence D):
  - the `navigateTo` frame cannot be themed or removed;
  - model-driven dark mode is unsupported;
  - the URL flag is undocumented.

  A platform change would reopen D1.

## Owner Clarifications

| Topic | Question | Answer | Impact |
|-------|----------|--------|--------|
| D1 dialog frame | Accept the light `navigateTo` frame? | Yes, it is a known limit. But why use the platform modal rather than our own themable modal? | Spike A and phase 6 target in-app `SprkModal` for record launches; the frame stays only on the fallback |
| D2 Auto | Keep "Auto"? | Remove it | FR-09, FR-10: Light/Dark only; stored `auto` reads as light |
| D3 placement | Where should the Theme switch appear? | Entity views, entity main forms and custom pages, wherever a user is on a main page. Not in wizards, modals, subgrids or embedded components | FR-18 (HomepageGrid + Form, no SubGrid), FR-19 (full-page code pages only) |
| D4 palette | Brand theme or stock Fluent? | Stock Fluent | No palette change; ADR-021 table updated (FR-23) |
| D5 delivery | New project or more r2 tasks? | A separate project, worktree from master, named `spaarke-mda-darkmode-theme-r3`, aligned with r1 and r2 | This project; alignment table in design.md |
| ADR-006 conflict | How to resolve the form-host conflict with ADR-006? | Amend ADR-006 (Path B) | ADR Tensions row 1; amendment merges with FR-20 |
| Phase 6 scope | Spike only, or spike and rollout? | Spike and rollout in r3 | FR-20 covers the listed create wizards if spike A passes |
| Home-grid "New" | Behaviour with no form host? | Decide after the spike | FR-21; Unresolved 1 |
| Defaults | Accept the six default assumptions? | Accept all | Listed under Assumptions |
| Reuse: theme sync | Extend `useTheme` or add `useThemeDataverseSync`? | Extend `useTheme` | FR-11; §11 row is modify-only; `notes/reuse-scan.md` capability 2 |
| ADR-006 theme menu | Fold the `sprk_ThemeMenu.js` save-and-reload allowance into the same ADR-006 amendment? | Yes | ADR Tensions row 2 is Path B |
| Theme-menu logo swap | Keep the header logo swap, remove it, or use the app theme's logo setting? | The logo must be black in Light and white in Dark; choose whichever option supports that | Kept as a named part of revision 2.2 (FR-26): the theme's logo setting has one logo and no Light/Dark variant |
| To Do dialog frame | The To Do form script recolours the platform dialog frame. Keep it, or make To Do consistent? | Use the right technical approach, consistent with the project goal | Retired (FR-15). No supported way exists to theme a record-form dialog frame; To Do joins every other record dialog. Wizards get fully dark frames through `SprkModal` (FR-20) |
| ADR-006 timing | Merge the theme-menu allowance first, or keep one amendment and wait for spike A? | Split: the theme-menu part first | Revision 2.2 merges with FR-09's PR; revision 2.3 (form host) merges with FR-20 after spike A (FR-23) |

## Assumptions

- **Stored `auto` values**: read as light; rewritten on the user's next change; no data migration. Affects FR-09, FR-11.
- **Shell follows custom pages**: a theme switch on a custom page still reloads the MDA shell with the flag, so the shell matches. Affects FR-12, FR-19.
- **Custom-page list**: `ThemeToggle` goes on every full-page code page reachable from the app sitemaps, never on embedded ones. The task plan builds the list from the sitemaps. Affects FR-19.
- **ThemeEnforcer**: retired if FR-18's ribbon command covers its role. Its deployment on forms is checked first. Affects FR-12.
- **EventCommands dialogs**: minimal fix (read the stored theme and set `data-theme`) rather than a rebuild on `SprkModal`. Affects FR-15.
- **Environments**: deploy to dev only; test and production follow through the normal release. Affects NFR-07.
- **Resolution inputs**: with Auto gone, the URL flag and navbar colour are no longer resolution inputs (FR-10). The URL flag remains only the shell switch. Affects FR-10, FR-12.
- **Fluent pin**: in scope only if FR-01 shows version drift. Affects FR-22.

## Unresolved Questions

- [x] ~~**Home-grid "New" launches (no form host)**~~: resolved 2026-12-09, keep `navigateTo` (owner, option a; task 063, notes/decisions.md#home-grid-new).
- [x] ~~Reuse: theme sync hook~~: resolved 2026-11-29, extend `useTheme` (Owner Clarifications).
- [x] ~~ADR-006 and `sprk_ThemeMenu.js`~~: resolved 2026-11-29, Path B as its own revision (2.2), merging first (Owner Clarifications).
- [x] ~~**Host choice**~~: resolved 2026-12-08, a dedicated PCF `Spaarke.Wizards.FormWizardHost` (spike A verdict PASS, 1.32 MB; task 060 notes).
- [x] ~~Theme-menu logo swap~~: resolved 2026-11-29, kept as a named part of revision 2.2 (FR-26, Owner Clarifications).

---

*AI-optimized specification. Original design: design.md*
