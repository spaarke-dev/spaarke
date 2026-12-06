# MDA Dark Mode Theme R3 — Theme system review follow-on

> **Project**: spaarke-mda-darkmode-theme-r3
> **Status**: Design. The owner set decisions D1–D5 on 2026-11-29. Next step: `/design-to-spec`.
> **Worktree / branch**: `C:\code_files\spaarke-wt-spaarke-mda-darkmode-theme-r3` · `work/spaarke-mda-darkmode-theme-r3` (from master `673a698312`)
> **Prerequisites**: `mda-darkmode-theme` (r1, 2025-12), `spaarke-mda-darkmode-theme-r2` (deployed to dev 2026-03-31, though its status files say otherwise), `spaarke-modal-system` (ADR-050)
> **Evidence**: [`notes/theme-review-findings-2026-11-29.md`](notes/theme-review-findings-2026-11-29.md) (findings 1–15 with file:line) and [`notes/evidence/`](notes/evidence/) (the four review reports)
> **Last Updated**: 2026-11-29

---

## Why

The owner checked the create wizards on dev in dark mode on 2026-11-29. The wizard content follows the theme, but the review found gaps of three kinds:

- **Reach.** The Theme command is on 11 tables, and the Console has no theme control.
- **Look.**
  - A light platform frame around wizards launched from a record.
  - Step headers with no line break.
  - Light scrollbars and native controls.
  - Four surfaces that ignore Spaarke's theme.
- **Correctness.**
  - Cross-device sync does not run where users are.
  - The URL-flag logic exists in three copies.
  - The rule documents contradict each other.

r2 is wrapped up and its spec was met only in part, so this is a new release.

## Owner decisions (2026-11-29)

| # | Decision | What it means for this project |
|---|---|---|
| D1 | The light `navigateTo` frame is a known platform limit. **The real question is why a record launch uses the platform modal at all instead of our own themable `SprkModal`.** | Keep the limit documented. Make **record launches open in-app in `SprkModal`** the target, and prove it with a spike in phase 0. Keep `navigateTo` only as the fallback where no in-app host is present. See "Record launches in `SprkModal`" below |
| D2 | **Remove "Auto."** | Offer Light and Dark only. A stored `auto` or a missing value reads as light. Drop the navbar-luminance guess and the "follows app/system" labels |
| D3 | The Theme switch goes on **main surfaces only: entity views (home grids), entity main forms, and our custom pages** (full-page code pages). It does not go in wizards, modals, subgrids or other embedded components. | Use one ribbon definition for HomepageGrid and Form on every table, with no SubGrid location. Put `ThemeToggle` in the header of each full-page code page, shown only when the page runs full-page, never when it is embedded |
| D4 | **Stock Fluent** themes | Keep `webLightTheme`/`webDarkTheme`. Retire the unused `spaarkeLight`/`spaarkeDark` brand table from ADR-021 and its pattern files |
| D5 | **Separate project**, this worktree | `spaarke-mda-darkmode-theme-r3`, aligned with r1 and r2 (section below) |

## Why record launches use the platform modal today, and how they can stop (D1)

**Why today.** A record's command-bar button runs a plain ribbon script (`sprk_wizard_commands.js`, `sprk_secure_child_ribbon.js`). That script has no Spaarke React surface on the page to render into. The wizards were built as React 19 code-page components. So the script opens the wizard's code page with `Xrm.Navigation.navigateTo(..., { target: 2 })`, and the platform wraps it in its own dialog frame: light-only, cannot be themed or removed (verified on Microsoft Learn 2026-11-29; ADR-050 D-26). ADR-050 encodes this: in-app `SprkModal` from Spaarke React surfaces, `navigateTo` only from "hostless" ribbon scripts. The Console has a host (`InAppWizardHost` in `ThreePaneShell.tsx`), so the same wizards open there in `SprkModal` and are fully dark.

**Why that can change.** The review found the main blocker is weaker than recorded.

- **`SprkModal` already runs on model-driven forms.** It is exported from the React 16/17-safe `dist/pcf-safe` barrel (`UIC/pcf-safe.ts:20-40`). The CommunicationConversationPanel PCF renders it as `ConversationModal`, and CommunicationActions, UpdateRelatedButton and others render Fluent dialogs. A PCF renders inline in the form's own document, so its dialog overlays the whole app and follows the Spaarke theme.
- **The wizards use no React 18-only APIs.** A grep of the wizard, create-wizard, invoice, follow-on and SprkModal folders finds no `useId`, `useTransition`, `useSyncExternalStore` or `createRoot` (`SprkModal` avoids `useId` on purpose, `SprkModal.tsx:42`).
- **The launch seam exists.** `UIC/components/WorkspaceShell/wizardLaunchers.ts` routes launches to a registered in-app host (`registerInAppWizardHost`, `:160`) and falls back to `navigateTo` when none is mounted.

**Target design.** A form-level **wizard host** renders the wizards in `SprkModal` over the record form:

- **Where the host lives.** It is mounted once per main form: a small dedicated PCF, or the RecordHeader/MatterHeader PCF that is already on main forms.
- **How it is reached.** The ribbon script calls the host when one is present (for example a function the host publishes on the top window), and otherwise falls back to today's `navigateTo`.
- **The VisualHost PCF "+"** goes through the same host.
- **Existing launch paths stay intact.** The code pages stay deployable for the fallback and for grids. A home-grid "New" has no form host, so it keeps `navigateTo`, unless the spike shows a grid-level host works too.

**Unknowns the phase 0 spike must settle before rollout:**

1. Does a ribbon command's script run in the same window as the form's PCFs? It must at least be able to reach that window, same-origin and supported.
2. Do the wizard components run correctly under the platform React 16/17 and the platform Fluent version, beyond the absence of React 18-only APIs? That covers types, the `pcf-safe` imports and the file upload.
3. Does the PCF bundle stay within the ADR-022 limit (< 5 MB) with the wizards in it? The ones that pull in `pdfjs`/`mammoth` may need the existing webpack stubs, or must stay on the fallback.
4. Does auth work for the wizard's BFF calls from a PCF (`@spaarke/auth` is already used by PCFs)?
5. Is the side-pane lookup and the email compose inside wizards still correct when the host is a form, not a code page (`.claude/patterns/ui/wizard-side-pane-lookup-and-email-compose.md`)?

**ADR position.** This complies with ADR-050 as written (CLAUDE.md §6.5 path C). Its launch rule already names "PCFs with the component in their bundle" as an in-app caller. The review agent's "a PCF cannot, React 16" note (evidence C §4) is superseded by the findings above. If the spike shows the wizards must stay out of PCF bundles, the fallback is a §6.5 decision between accepting the frame (D1 as a known limit) and an unsupported frame recolour. That decision would come back to the owner.

---

## Alignment with r1 and r2

| Topic | r1 `mda-darkmode-theme` (2025-12) | r2 (2026-03) | r3 |
|---|---|---|---|
| Choices | Auto (follows system), Light, Dark | Auto (follows app), Light, Dark | **Light, Dark** (D2). A stored `auto` reads as light. This supersedes both labels |
| OS preference | Auto followed the OS | Removed everywhere (FR-02) | Keep r2. Finish the job in the three surfaces that still follow the OS (finding 8) |
| Storage | localStorage `spaarke-theme` | Same, plus `sprk_userpreference` sync (FR-12 to FR-14) | Same key. Make the sync actually run in the Console, persist before reload, newer value wins (finding 6). Fix the option-value record: the r2 spec says `100000001`, the code and schema use `100000003` |
| Where the command is | Ribbon flyout on 5 tables ("More Commands" in r1's spec) | Owner chose **per-entity** over a global button. Flyout added to 6 tables plus 3 Form locations | Same intent, a command on each table's main surfaces. Delivered by **one definition with entity-template locations** (HomepageGrid + Form) instead of hand-copied per-entity XML, which missed every table added since March. No subgrid location (D3). Plus `ThemeToggle` on custom pages (D3) |
| Live change | "Applied immediately … without page refresh" | The reload with the URL flag re-themes the MDA shell | Keep the reload for the shell. Spaarke surfaces must still re-render live: the 8 PCFs without a listener (finding 14) |
| Single module | `themeStorage.ts` created | Three helpers consolidated (FR-01); protocol doc `.claude/constraints/theme-consistency.md` (FR-15) | Keep the module as the only one. Retire the two detection helpers that survived (finding 14). Make the protocol the single rule statement (phase 5) |
| `sprk_ThemeMenu.js` | Invocation-only (ADR-006) | Also writes to Dataverse | Keep it thin, with a parity-tested copy of the one URL-flag routine (finding 14) |
| Dialog chrome | Recorded as a platform limit (`mda-darkmode-theme/notes/DIALOG-CHROME-LIMITATION.md`); unsupported DOM/CSS workarounds were rejected | Out of scope | Still a platform limit, still no DOM/CSS injection (ADR-050). **New:** avoid the frame by opening record launches in-app (D1) |
| SharePoint preview iframe | Out of scope (cross-origin) | Out of scope | Out of scope. SpeDocumentViewer's own chrome is in scope (finding 8) |
| MDA shell | Out of scope | Out of scope (shell follows the URL flag only) | Out of scope. The flag is undocumented and unsupported (evidence D), so shell dark mode stays best-effort. Spaarke surfaces honour the stored choice whatever the shell does |
| Brand / high-contrast themes | "Phase 2" | Out of scope | Out of scope (D4, stock Fluent). Leave the existing `teamsHighContrastTheme` use in five PCFs unchanged and document it |
| Office add-ins | — | Excluded (sessionStorage + Office theme) | Still excluded |
| r2 status files | — | `README.md`, `TASK-INDEX.md` 042, `current-task.md` say not deployed | Corrected in phase 5 to "deployed 2026-03-31", with the gaps that remain pointing here |

## Out of scope (owned elsewhere)

- **ebilling-r1:** #3359 (partial-records warning), and the Invoice Review page opening the correction wizard through `navigateTo` from a React page (finding 13). The invoice double header and firm list were fixed by PR #3369, merged 2026-11-29.
- **smart-todo-r3:** `sprk_eventtodo` cleanup on dev.
- **Excluded:** recolouring the platform frame by DOM/CSS (ADR-050 MUST NOT).

---

## Plan

Every phase follows ADR-021, ADR-022, ADR-050 and ADR-051. Any Dataverse write (ribbon import, web resource upload, form change) and any deployment needs the owner's go each time. Each goes through the current dev gates: uac-r2 for ribbon merges, and the code-page and PCF deploy procedures.

### Phase 0 — Evidence and spikes
1. **Event palette.** Capture the Event wizard's computed palette in both hosts on dev (read-only, finding 10), with each web resource's modified date. The result decides whether phase 1 includes a Fluent version pin.
2. **Application Ribbon export.** Export the `ApplicationRibbon` solution from dev into source (read-only), so the unsourced global flyout is in the repo (finding 15).
3. **Spike A, in-app record launch (D1).** Answer the five unknowns above with one wizard (Create Event, from a Matter main form). Build a throwaway host PCF and deploy it to dev only with the owner's go. The outcome sets phase 6 scope.
4. **Spike B, ribbon command.** Try one Application Ribbon command with `{!EntityLogicalName}` HomepageGrid and Form locations on one test table on dev (owner's go). Confirm it renders on views and main forms and not on subgrids.

### Phase 1 — Shared library visual fixes (one PR; can ship alone)
Owner: `@spaarke/ui-components`. PR #3369 has merged, so this can start now.

| Task | Findings | Files |
|---|---|---|
| Add a `WizardStepHeader` (block-level title and subtitle) and a render test. Replace the 5 broken sites; migrate the other 19 if the diff stays mechanical | 4 (#3358) | `UIC/components/Wizard/` (new), `CreateRecordWizard.tsx`, `CreateEventStep.tsx`, `CreateReportCardStep.tsx`, `CreateTodoStep.tsx`, `CreateEventFollowOnStep.tsx` |
| Set `color-scheme` from the resolved theme in the shared bootstrap and provider wrappers | 5 | `UIC/utils/useWizardPageBootstrap.ts`, the shared code-page theme hook |
| Add the thin scrollbar to the `WizardShell` roots (`thinScrollbarDescendantStyle`) and `contentArea`, and to the other listed scrollers. Move `SprkModal.body` onto the canonical style | 5 | `WizardShell.tsx` (check the "locked" class-name note at `:71-73`), `SprkModal.tsx` (coordinate with draft PR #1293), `SummaryResultsStep.tsx`, `RecipientField.tsx`, `PreviewModal.tsx`, DataGrid header menus |
| Replace hex colours with tokens | 9 | `UIC/theme/regardingRowStyles.ts` |
| Pin one Fluent version for the wizard pages, only if phase 0 shows drift | 10 | wizard page `package.json` files |
| Add a guard: an embedded wizard under platform chrome passes `hideTitle` | 2, 14 | source-scan test |

### Phase 2 — Theme module correctness
Owner: `@spaarke/ui-components`, the SpaarkeAi code page, `sprk_ThemeMenu.js`.
- **Remove Auto (D2)** from the module types, `useTheme`, `ThemeToggle`, the ribbon menu and the labels. Read a stored `auto` as `light`. Remove `detectDarkModeFromNavbar`'s luminance guess from resolution (finding 11).
- **Sync (finding 6).** Add `useThemeDataverseSync`: sync on load, persist on change, no echo, the newer value wins. Call it from the Console `App.tsx` and standalone LegalWorkspace. Persist before the reload, in `sprk_ThemeMenu.js` and in `useTheme`.
- **MDA guard (finding 12).** `applyMdaTheme` does nothing unless the host is a model-driven app.
- **One URL-flag routine (finding 14).** Parse with `URL`/`URLSearchParams`, fragment-safe. The web resource gets a parity-tested copy. Retire ThemeEnforcer if the ribbon command covers it.
- **Robustness (finding 14).** Guard `localStorage` access, validate the user id as a GUID, log a single `warn` when sync fails, and add tests for sync, persist and `applyMdaTheme`. Fold in or delete `xrmContext.detectThemeFromHost` and `utils/themeDetection.ts`.

### Phase 3 — Surfaces that bypass the module
| Task | Finding | Owner |
|---|---|---|
| Move DocumentUploadWizard to `useWizardPageBootstrap`; delete `getTheme()` and `theme=` from `sprk_wizard_commands.js` | 7 | DocumentUploadWizard code page, web resource |
| Move the SpeDocumentViewer PCF to the shared resolver and listener; use a token overlay | 8 | SpeDocumentViewer PCF |
| Make the EventCommands dialogs read `spaarke-theme` (or rebuild them on `SprkModal`); remove the OS fallback in `sprk_todo_hide_tabnav.js` | 8 | EventCommands, web resource |
| Add `usePcfTheme(context)` to `pcf-safe` and adopt it in the 7 Communication* hosts and RegardingResolver; use tokens for the two PCF section titles | 9, 14 | shared library, PCFs (after the open `fix/3337-review` CommunicationActions branch) |
| Make the VisualHost "+" pass the same titles as the ribbon scripts (fallback path) | 13 | VisualHost PCF |

### Phase 4 — Theme switch on main surfaces (D3)
1. **Ribbon.** Use one definition in source with dry-run, `-Apply` and `-Verify` (the `Set-CreatePrivilegeRibbon.ps1` shape), covering HomepageGrid and Form on every table (the Spike B result). Remove the 11 per-entity copies and the global action in the same import. `-Verify` checks that no per-entity `sprk.ThemeMenu.*` rows remain and that no SubGrid location exists. Use the Light/Dark items only (D2).
2. **Custom pages.**
   - Put `ThemeToggle` in the header of every full-page code page, shown only when the page runs full-page (`embedded` false). The Console: next to `DisplaySizeMenu` in `src/solutions/SpaarkeAi/src/App.tsx`.
   - The other full pages: through their shared page header or shell where one exists (for example `DataGridPageShell`, the e-billing `codePageChrome`), otherwise per page.
   - The spec lists the pages from the sitemaps.
   - Never in wizards, modals, side panes or embedded sections.
3. **Ribbon sources.** Correct or delete the `ThemeMenuRibbons` folder (wrong `sprk_eventtype`), the `WorkAssignmentRibbons` duplicate, and the stale copies in `spaarke_insights` and `EventCommands/solution export`.

### Phase 5 — Rules, guards and status
The main session applies the `.claude/` edits (CLAUDE.md §3).
- **One rule statement.** Make `.claude/constraints/theme-consistency.md` the single rule statement, with Light/Dark only, the current priority chain and D3's placement rule. Point `patterns/pcf/theme-management.md` and `patterns/ui/fluent-v9-theming.md` at it and remove their contradictions. Update ADR-021's theme table (D4).
- **Docs.** Mark the URL flag as undocumented and unsupported in `docs/architecture/ui-dialog-shell-architecture.md:132`, and replace its "every main entity needs the Theme menu ribbon" prose (`:146-148`) with the single-definition procedure. Record D1's outcome in `MODAL-DESIGN-SYSTEM.md` and `record-modal-selection.md`.
- **Guards** (enforcement ladder). Each needs must-fire and must-not-fire controls, and a ratchet baseline where violations already exist:
  - no `prefers-color-scheme` outside `src/client/office-addins/**`;
  - no `spaarke_theme` key, and no local `getEffectiveDarkMode`/`getUserThemePreference`;
  - an embedded wizard under platform chrome passes `hideTitle`;
  - no `overflow: auto|scroll` slot in UIC without a thin-scrollbar spread;
  - no `stepSubtitle` style outside `WizardStepHeader`;
  - no hex colours in UIC style code;
  - no `'auto'` theme value in source (D2).
- **r2 status.** Correct r2's `README.md`, `TASK-INDEX.md` and `current-task.md`, and close the stale 042 and 090 entries with a pointer here.

### Phase 6 — Record launches in `SprkModal` (D1; scope set by Spike A)
If Spike A succeeds:
- Add a form-level wizard host (a dedicated PCF, or the existing header PCF) that registers with the `wizardLaunchers` seam.
- Make the ribbon scripts and the VisualHost "+" open the wizard in-app when the host is present, and fall back to `navigateTo` otherwise.
- Roll out wizard by wizard. Each wizard gets one header and one close (ADR-050), the dark theme, `dismiss="explicit"`, and `uiScale`.
- Main forms gain the host control. That is a form change in Dataverse and needs the owner's go.

If Spike A fails, bring D1 back to the owner with the spike evidence. The choice is then between accepting the frame and a §6.5 exception.

### Rebuild and redeploy
Phases 1–3 and 6 change `@spaarke/ui-components`. Every code page and PCF that bundles a changed component is rebuilt and redeployed:

- **Wizard pages:** CreateMatterWizard, CreateProjectWizard, CreateEventWizard, CreateTodoWizard, CreateReportCardWizard, CreateWorkAssignmentWizard, CreateInvoiceWizard, SummarizeFilesWizard, DocumentUploadWizard, WorkspaceLayoutWizard.
- **Main apps:** SpaarkeAi, LegalWorkspace, NavigatorPane.
- **Pages on the shared page shell or bootstrap:** the e-billing pages, sprk_invoicespage, sprk_kpiassessmentspage, sprk_communicationspage, sprk_communicationconversationpage, AllDocuments, EmailPage, SmartTodo, DailyBriefing, Notepad, CommunicationReconciliation, FindSimilarCodePage, PlaybookLibrary, RecordFamily, EventsPage, Reporting, CalendarSidePane, EventDetailSidePane, SpeAdminApp.
- **PCFs:** the PCFs changed in phases 3 and 6.

The spec builds the exact list from the import graph. The Console deploys itself from the master push; every other deploy needs the owner's go.

---

## Placement justification (CLAUDE.md §10–11)

- **BFF:** none. This is client-only, with no publish-size impact.
- **`WizardStepHeader`**
  - Existing: 24 hand-copied header pairs.
  - Extension: putting the header in `WizardShell` step config would change every `renderContent`.
  - Cost of doing nothing: the next step file copies the bare-`<div>` variant (#3358).
- **`useThemeDataverseSync`**
  - Existing: two functions called from one place.
  - Extension: this hook is that extension.
  - Cost of doing nothing: cross-device sync stays dead in the Console (r2 FR-13).
- **`usePcfTheme`**
  - Existing: the listener pattern inlined in MatterHeader and RecordHeader.
  - Extension: moves it into `pcf-safe`.
  - Cost of doing nothing: eight PCFs stay stale after a change.
- **Single ribbon definition**
  - Existing: replaces 11 per-entity copies and one unsourced global action.
  - Cost of doing nothing: every new table misses the Theme switch.
- **Form-level wizard host (phase 6)**
  - Existing: `InAppWizardHost` and the `wizardLaunchers` seam (Console only).
  - Extension: mount the same host on main forms. If RecordHeader/MatterHeader can carry it, there is no new control.
  - Cost of doing nothing: record-launched wizards keep a light frame and stay inconsistent with the Console.

## Hot-path declaration

```xml
<hot-path-declaration>
  <bff>N</bff>
  <spaarkeai>Y — src/solutions/SpaarkeAi/src/App.tsx (ThemeToggle, theme sync hook); narrow</spaarkeai>
  <shared-ui>Y — Spaarke.UI.Components: Wizard/, WorkspaceShell/wizardLaunchers.ts, SprkModal/, theme/, utils/themeStorage.ts, utils/useWizardPageBootstrap.ts, hooks/useTheme.ts, components/ThemeToggle/, pcf-safe.ts, step files listed in phase 1</shared-ui>
  <pcf>Y — SpeDocumentViewer, VisualHost, Communication* hosts, RegardingResolver, ThemeEnforcer (retire?), RecordHeader/MatterHeader or a new wizard-host PCF (phase 6)</pcf>
  <ribbon>Y — one Application Ribbon theme definition; removal of 11 per-entity copies</ribbon>
  <ci>N</ci>
  <root-claude-md>N</root-claude-md>
</hot-path-declaration>
```

## Conflict check (2026-11-29)

- **PR #3369 (ebilling-r1)** was the hard overlap. It merged 2026-11-29 and fixed finding 2, so phase 1 is clear.
- **Soft overlaps:**
  - draft PR #1293 (no change since 2026-10-05) on `SprkModal.tsx`;
  - local branch `fix/3337-review` (no PR) on `CommunicationActionsApp.tsx`.
- **Other worktree branches** touching these paths are already merged (#3043, #3337, #2932, #3058).
- **Re-run `/conflict-check`** at spec time and before each PR. `Spaarke.UI.Components`, SpaarkeAi and the entity ribbons are shared by many active worktrees.
