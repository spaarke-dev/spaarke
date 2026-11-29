# MDA Dark Mode Theme R3 — Theme system review follow-on

> **Project**: spaarke-mda-darkmode-theme-r3
> **Status**: PROPOSED — the owner approves the decisions below before `/design-to-spec`. No code has been changed.
> **Prerequisites**: `spaarke-mda-darkmode-theme-r2` (deployed to dev 2026-03-31, though its status files say otherwise), `spaarke-modal-system` (ADR-050, complete)
> **Evidence**: [`notes/theme-review-findings-2026-11-29.md`](notes/theme-review-findings-2026-11-29.md) (findings 1–15, each with file:line evidence) and [`notes/evidence/`](notes/evidence/) (the four review reports)
> **Last Updated**: 2026-11-29

---

## Why

On 2026-11-29 the owner checked the create wizards on dev in dark mode. The wizard content follows the theme. The review found three kinds of gap:

- **Reach:** the Theme command sits on 11 tables, and the Console has no theme control.
- **Look:**
  - the light platform frame on record launches;
  - step headers without a line break;
  - light scrollbars and native controls;
  - four surfaces that ignore Spaarke's theme.
- **Correctness:**
  - cross-device sync does not run where users are;
  - three copies of the URL-flag logic;
  - rule documents that contradict each other.

r2 has wrapped up and its spec is met only in part, so the work is a new release rather than more r2 tasks.

## Decisions the owner makes first

| # | Decision | Options | Recommendation |
|---|---|---|---|
| D1 | The light platform title bar on record-launched wizards (finding 3) | (a) Accept and document it as a platform limit · (b) CLAUDE.md §6.5 exception to recolour the frame from the page, as `sprk_todo_hide_tabnav.js` does today (unsupported; it can break on a platform update) · (c) `target: 1` full page for the context-free "New" launches only | **(a).** Microsoft has no supported dark mode and no option to theme or hide the header (re-verified 2026-11-29). The Console path is already fully dark. Revisit if Microsoft ships dark mode |
| D2 | What "Auto" means (finding 11) | (a) Remove it: offer Light and Dark, and read a stored `auto` as light · (b) Keep it and define it as the platform's dark flag on the top URL, with no luminance guess | **(a).** The platform has no supported signal for Auto to follow, and today Auto already behaves as light |
| D3 | Theme command on subgrids | Include or leave out | **Leave out.** Form and home grid give the reach without adding an item to every subgrid |
| D4 | Brand theme or stock Fluent theme | Use the unused `spaarkeLight`/`spaarkeDark` from `UIC/theme/brand.ts` · keep stock `webLightTheme`/`webDarkTheme` and retire the brand table in ADR-021 | **Keep stock and fix the docs.** Switching the palette is a visual redesign; it is out of scope for a defect release |
| D5 | Delivery | New project r3 (this document) · or split phase 1 out as a standalone fix PR first | **Project r3, with phase 1 shippable on its own**, because #3358 and the scrollbar defects are user-visible today |

## Out of scope (owned elsewhere)

- **Invoice wizard (ebilling-r1, PR #3369):** the double header, its firm list, and #3359 (partial-records warning).
- **Invoice Review correction wizard:** it opens through `navigateTo` from a React page (finding 13). Report it to ebilling-r1.
- **`sprk_eventtodo` on dev:** cleanup of the table and its ribbon (smart-todo-r3).
- **Form-level React host:** building one so record launches open in-app. Do not build it now (finding 3).

---

## Plan

Every phase follows ADR-021, ADR-050 and ADR-051. Any Dataverse write (ribbon import, web resource upload) or deployment needs the owner's go each time and goes through the current dev gates: uac-r2 for BFF and ribbon merges, and the code-page deploy procedure.

### Phase 0 — Evidence (read-only, before code)
1. Capture the Event wizard palette in both hosts on dev with the `getComputedStyle` check in finding 10, and record each web resource's modified date. The result decides whether phase 1 includes a Fluent version pin.
2. Export the `ApplicationRibbon` solution from dev into source (read-only export) so the unsourced global flyout is in the repo (finding 15).
3. Confirm with the owner which button opened the invoice screenshot. That settles finding 13's title fallback.

### Phase 1 — Shared library visual fixes (one PR; shippable alone)
Owner: `@spaarke/ui-components`. Starts after ebilling-r1's PR #3369 merges, because it touches the same wizard area.

| Task | Findings | Files |
|---|---|---|
| Add `WizardStepHeader` (block-level title and subtitle) plus a render test. Replace the 5 broken sites; migrate the other 19 if the diff stays mechanical | 4 (#3358) | `UIC/components/Wizard/` (new), `CreateRecordWizard.tsx`, `CreateEventStep.tsx`, `CreateReportCardStep.tsx`, `CreateTodoStep.tsx`, `CreateEventFollowOnStep.tsx` |
| Set `color-scheme` from the resolved theme in the shared bootstrap and provider wrappers | 5 | `UIC/utils/useWizardPageBootstrap.ts`, the shared provider/theme hook used by code pages |
| Thin scrollbar on the `WizardShell` roots (`thinScrollbarDescendantStyle`) and `contentArea`; the other listed scrollers; converge `SprkModal.body` on the canonical style | 5 | `WizardShell.tsx` (check the "locked" class-name note at `:71-73`), `SprkModal.tsx` (coordinate with draft PR #1293), `SummaryResultsStep.tsx`, `RecipientField.tsx`, `PreviewModal.tsx`, DataGrid header menus |
| Tokens instead of hex | 9 | `UIC/theme/regardingRowStyles.ts` |
| Fluent version pin for the wizard pages, only if phase 0 shows drift | 10 | wizard page `package.json` files |

### Phase 2 — Theme module correctness
Owner: `@spaarke/ui-components`, the SpaarkeAi code page, `sprk_ThemeMenu.js`.
- **Sync:** `useThemeDataverseSync` (sync on load, persist on change, no echo, the newer value wins), called from the Console `App.tsx` and standalone LegalWorkspace. Persist before navigating, in `sprk_ThemeMenu.js` and in `useTheme` (finding 6).
- **External SPA:** `applyMdaTheme` does nothing unless the host is a model-driven app (finding 12).
- **URL flag:** one implementation that parses with `URL` and `URLSearchParams` and is fragment-safe. The web resource gets a hand-synced copy with a parity test, or a small built bundle. Decide whether ThemeEnforcer is retired (finding 14).
- **Auto:** apply decision D2 in the module, the ribbon labels and `useTheme`'s display state (finding 11).
- **Robustness:** guarded `localStorage`, GUID validation of `userId`, one `warn` log on a sync failure, and tests for sync, persist and `applyMdaTheme`. Fold `xrmContext.detectThemeFromHost` and `utils/themeDetection.ts` into the module or delete them (finding 14).

### Phase 3 — Surfaces that bypass the module
| Task | Finding | Owner |
|---|---|---|
| DocumentUploadWizard → `useWizardPageBootstrap`; delete `getTheme()` and `theme=` from `sprk_wizard_commands.js` | 7 | DocumentUploadWizard code page, web resource |
| SpeDocumentViewer PCF → shared resolver and listener; token overlay | 8 | SpeDocumentViewer PCF |
| EventCommands dialogs read `spaarke-theme` (or are rebuilt on `SprkModal`); remove the OS fallback in `sprk_todo_hide_tabnav.js` | 8 | EventCommands, web resource |
| `usePcfTheme(context)` in `pcf-safe`; adopt it in the 7 Communication* hosts and RegardingResolver; tokens in the two PCF section titles | 9, 14 | shared library, PCFs (sequence after the open `fix/3337-review` CommunicationActions branch) |
| VisualHost "+" passes the same titles as the ribbon scripts | 13 | VisualHost PCF |

### Phase 4 — Theme command reach
Owner: Theme r3. The Console part is a SpaarkeAi hot path.
1. **Spike on one test table on dev** (needs the owner's go): an Application Ribbon command with `{!EntityLogicalName}` Form and HomepageGrid locations. Confirm it renders, then roll it out.
2. **One definition in source** with dry-run, `-Apply` and `-Verify` (the `Set-CreatePrivilegeRibbon.ps1` shape). Remove the 11 per-entity copies and the global action in the same import; `-Verify` checks that no per-entity `sprk.ThemeMenu.*` rows remain. Fix the labels (D2).
3. **Console:** add `ThemeToggle` next to `DisplaySizeMenu` in `src/solutions/SpaarkeAi/src/App.tsx`.
4. **Clean up the sources:** correct or delete the `ThemeMenuRibbons` folder (wrong `sprk_eventtype`), the `WorkAssignmentRibbons` duplicate and the stale copies in `spaarke_insights` and `EventCommands/solution export`.

### Phase 5 — Rules, guards and status
The main session applies the `.claude/` edits (CLAUDE.md §3).
- **One statement of the rules:** make `.claude/constraints/theme-consistency.md` the single statement, with the current priority chain and D2. Point `patterns/pcf/theme-management.md` and `patterns/ui/fluent-v9-theming.md` at it and remove their contradictions. Update ADR-021's theme table (D4).
- **Platform-limit docs:** mark the URL flag undocumented and unsupported in `docs/architecture/ui-dialog-shell-architecture.md:132`, and record D1 in `MODAL-DESIGN-SYSTEM.md`.
- **Guards (enforcement ladder), each with must-fire and must-not-fire controls and a ratchet baseline where violations exist:**
  - no `prefers-color-scheme` outside `src/client/office-addins/**`;
  - no `spaarke_theme` key and no local `getEffectiveDarkMode` or `getUserThemePreference`;
  - an embedded wizard under a platform-hosted page passes `hideTitle`;
  - no UIC `overflow: auto|scroll` slot without a thin-scrollbar spread;
  - no `stepSubtitle` style outside `WizardStepHeader`;
  - no hex colours in UIC style code.
- **r2 status:** correct `projects/spaarke-mda-darkmode-theme-r2` `README.md`, `TASK-INDEX.md` and `current-task.md` to the deployed state, with the open gaps pointing here.

### Rebuild and redeploy
Phases 1–3 change `@spaarke/ui-components`, so every code page that bundles the changed components needs a rebuild and redeploy:

- **Wizard pages:** CreateMatterWizard, CreateProjectWizard, CreateEventWizard, CreateTodoWizard, CreateReportCardWizard, CreateWorkAssignmentWizard, CreateInvoiceWizard, SummarizeFilesWizard, DocumentUploadWizard, WorkspaceLayoutWizard.
- **The Console and the pages around it:** SpaarkeAi, LegalWorkspace, NavigatorPane.
- **The pages using the shared page shell or bootstrap:** the e-billing pages, sprk_invoicespage, sprk_kpiassessmentspage, sprk_communicationspage, sprk_communicationconversationpage, AllDocuments, EmailPage, SmartTodo, DailyBriefing, Notepad, CommunicationReconciliation, FindSimilarCodePage, PlaybookLibrary, RecordFamily, EventsPage, Reporting, CalendarSidePane, EventDetailSidePane, SpeAdminApp.
- **The PCFs:** those changed in phase 3.

The spec builds the exact list from the import graph at the time. The Console deploys itself from the master push; every other deploy needs the owner's go.

---

## Placement justification (CLAUDE.md §10–11)

- **BFF:** none. This is a client-only project with no publish-size impact.
- **New surface:**
  - `WizardStepHeader`:
    - Existing: 24 hand-copied header pairs.
    - Extension: putting the header in `WizardShell` step config would change every `renderContent`.
    - Cost of doing nothing: the next step file copies the bare-`<div>` variant again (#3358).
  - `useThemeDataverseSync`:
    - Existing: two functions called from one place.
    - Extension: this is that extension, a hook around them.
    - Cost of doing nothing: cross-device sync stays dead in the Console (r2 FR-13).
  - `usePcfTheme`:
    - Existing: the listener pattern inlined in MatterHeader and RecordHeader.
    - Extension: moves that pattern into `pcf-safe`.
    - Cost of doing nothing: eight PCFs stay stale after a theme change.
  - The Application Ribbon command:
    - Existing: replaces 11 per-entity copies and one unsourced global action.
    - Cost of doing nothing: every new table misses the Theme command.

## Hot-path declaration

```xml
<hot-path-declaration>
  <bff>N</bff>
  <spaarkeai>Y — src/solutions/SpaarkeAi/src/App.tsx (ThemeToggle, theme sync hook); narrow</spaarkeai>
  <shared-ui>Y — Spaarke.UI.Components: Wizard/, SprkModal/, theme/, utils/themeStorage.ts, utils/useWizardPageBootstrap.ts, hooks/useTheme.ts, step files listed in phase 1</shared-ui>
  <ci>N</ci>
  <root-claude-md>N</root-claude-md>
</hot-path-declaration>
```

## Conflict check (2026-11-29)

- **Hard overlap: PR #3369 (ebilling-r1).** It changes `CreateInvoiceWizard.tsx` and `InvoiceSubmissionWizard.tsx` and already fixes finding 2. Phase 1 starts after it merges and does not touch those files.
- **Soft overlaps:**
  - Draft PR #1293 (unchanged since 2026-10-05) changes `SprkModal.tsx`.
  - The local branch `fix/3337-review` (no PR) changes `CommunicationActionsApp.tsx`.
- **No overlap:** the other worktree branches that touch these paths are already merged (#3043, #3337, #2932, #3058).
- **Re-run `/conflict-check`** at spec time and before each PR. `Spaarke.UI.Components` and SpaarkeAi are shared by many active worktrees.
