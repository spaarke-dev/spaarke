# Regression inventory: today's theme capabilities (2026-11-29)

**Rule** (owner, 2026-11-29, `decisions.md#regression`):
- Replace an existing capability when r3's approach is better.
- Reuse it when it fits r3's design.
- Never lose one without a verdict. We do not keep code just because it is built.

**Source:** an independent read-only inventory of the live code and the r1/r2 records. A `code-mapper` agent (Sonnet) built it without reading this project's plan.
- "Live" means referenced by repo XML or a bundle; nothing was read from dev.
- Paths are abbreviated: UIC = `src/client/shared/Spaarke.UI.Components/src/`.

**Verdicts:** **Keep** = unchanged. **Reuse** = r3 builds on it. **Replace** = a named, better mechanism takes over. **Remove** = gone, owner-approved.

Task 046 checks every row marked ✔ on dev, in both themes.

| ID | Capability today | Where | Verdict | r3 task | Dev check |
|---|---|---|---|---|---|
| C01 | Stored choice `spaarke-theme` (`light`/`dark`/`auto`) and the `spaarke-theme-change` event | `UIC/utils/themeStorage.ts:36-76`, plus copies in `sprk_ThemeMenu.js`, ThemeEnforcer and SpeDocumentViewer | **Reuse** the key and event. **Remove** `auto` (D2): stored `auto` reads as light. The copies fold into the module | 020, 023, 031, 032 | ✔ stored `auto` → light |
| C02 | Dark MDA shell via the URL flag, set by the Theme menu with a reload | `sprk_ThemeMenu.js:31-72`, `themeStorage.ts:271-304`, ThemeEnforcer | **Reuse**: one URL routine plus a parity-tested ribbon copy, MDA-only | 022 | ✔ shell dark/light after a switch |
| C03 | Ribbon Theme flyout (Auto / Light / Dark) on 11 tables; Matter and Document grid only | `RibbonDiff.xml` × 11, plus duplicates in `spaarke_insights` and `EventCommands` | **Replace** with one definition: Light/Dark, view + main form on every table; duplicates removed. **Reuse** the existing icons, labels, commands and enable rule | 040, 041 | ✔ switch on views and forms; none on subgrids |
| C04 | Enforcement on load: the ribbon enable rule runs `init()`, which reloads if storage and the URL disagree; ThemeEnforcer PCF in one sitemap entry | `sprk_ThemeMenu.js:92-132`, `ThemeEnforcer/index.ts`, `AppModuleSiteMap.xml:189` | **Reuse** the enable rule: the single definition carries it everywhere. **ThemeEnforcer**: kept unless 022's placement check shows the ribbon covers its role (spec assumption) | 022, 040 | ✔ open a page with the URL and storage disagreeing |
| C05 | Header logo swap (light logo in Light, white in Dark) | `sprk_ThemeMenu.js:138-243`; logo web resources | **Keep**, as ADR-006 revision 2.2 item (d). **Reuse** the existing black logo `sprk_SpaarkeBlackFullLogoSVG` for Light | 024, 025 | ✔ black/white after a switch and a fresh load (SC-11) |
| C06 | Theme saved to Dataverse by the Theme menu and standalone LegalWorkspace (type 100000003) | `sprk_ThemeMenu.js:249-298`, `themeStorage.ts:544-574` | **Reuse**, corrected: save completes before the reload. Correction 2026-11-30: the code queried a table name that does not exist (`sprk_userpreference`); the real table is `sprk_userpreferences`, and 100000003 is in the exported solution. The save never worked; 021 fixes the names (`decisions.md#pref-table`) | 021 | ✔ two-profile check (SC-5) |
| C07 | Theme read from Dataverse on load (standalone LegalWorkspace only) | `themeStorage.ts:510-531` | **Reuse** through `useTheme({ webApi, userId })`; extended to the Console. A newer local choice wins | 021 | ✔ SC-5 |
| C08 | Live listeners: cross-tab `storage` event and same-tab event; the Display-size setting shares them | `themeStorage.ts:383-475`, `UIC/hooks/useUiScale.ts` | **Keep**, with guarded storage. Display size must keep working | 023 | ✔ change the theme in tab A; tab B follows. Display size still changes |
| C09 | Code-page cascade: storage, then URL flag, then navbar colour, then light | `themeStorage.ts:338-359` | **Replace** with the FR-10 rule (stored choice only, default light). All writers set storage, so nothing that works today depends on the fallbacks | 020 | ✔ covered by SC-2/SC-3 |
| C10 | PCF cascade: storage, URL flag, `isDarkTheme`, navbar | `themeStorage.ts:234-265` | **Replace** with the FR-10 rule through `usePcfTheme` | 020, 032 | ✔ SC-3 on forms |
| C11 | `useTheme` + `ThemeToggle` (LegalWorkspace header, external SPA) | `UIC/hooks/useTheme.ts`, `ThemeToggle.tsx` | **Reuse**: Light/Dark labels, sync, no URL rewrite outside MDA; placed on every full-page code page | 020, 021, 022, 042 | ✔ external SPA toggle switches in place |
| C12 | Shared shells theme live: DataGridPageShell, SprkSidePaneHost, wizard bootstrap, SprkModal | UIC files | **Reuse** unchanged, plus `color-scheme` and scrollbars | 011, 012 | ✔ SC-3 |
| C13 | Extra detectors `detectThemeFromHost`, `themeDetection.ts` (no callers outside tests) | `xrmContext.ts:597`, `utils/themeDetection.ts` | **Remove**: unused, and they contradict FR-10 | 023 | — |
| C14 | ~21 code pages resolve and listen live (Console, LegalWorkspace, EventsPage, SmartTodo, …) | `src/solutions/*/src/` | **Keep**; they inherit the FR-10 rule. The Console gains sync | 020, 021 | ✔ Console, Events page, one grid page |
| C15 | DocumentUploadWizard pre-mount detection (URL, Xrm, parent luminance; ignores the stored choice) | `DocumentUploadWizard/index.html:15-70` | **Replace** with the shared bootstrap (it ignores the user's choice today) | 030 | ✔ wizard follows Dark |
| C16 | PCFs that resolve once, with no listener: 7 Communication* hosts and RegardingResolver; also UpdateRelatedButton and DocumentRelationshipViewer | each host | **Replace** with `usePcfTheme` in the 8. The other two re-resolve on every `updateView` and the theme switch reloads the page: **keep** unless their host is a React function component, then adopt | 032 | ✔ Communication form follows a change |
| C17 | PCFs with live listeners: MatterHeader, RecordHeader, TrackingFieldTrio, VisualHost, SemanticSearch, RelatedDocumentCount, ScopeConfigEditor | each host / ThemeService | **Keep**. Guards must not flag them | 050 | ✔ Matter form header follows Dark |
| C18 | High-contrast support (`teamsHighContrastTheme`, `forced-colors` listeners) | C17 files | **Keep**: intentional OS dependence. The FR-24 guards allow-list it | 050 | ✔ Windows high contrast still applies to Matter header |
| C19 | PCFs with no theme code (EmailProcessingMonitor, SpaarkeGridCustomizer) | — | **Keep** | — | — |
| C20 | SpeDocumentViewer's own copy, with an OS fallback | `SpeDocumentViewerHost.tsx:36-70` | **Replace** with the shared resolver and listener | 031 | ✔ Document form viewer follows Light with OS dark |
| C21 | To Do form dialogs: frame recoloured dark and a scrollbar stylesheet injected, by DOM, when the app is dark | `sprk_todo_hide_tabnav.js:106-136, 251-354` | **Remove** (owner, 2026-11-29: consistent approach). No supported API themes a record-form dialog frame. To Do becomes like every other record dialog: dark form content from the platform, platform frame. Visible change: the To Do frame is no longer dark in Dark. #3378 | 031 | ✔ To Do dialog opens and saves; content dark in Dark; frame matches other record dialogs |
| C22 | EventCommands dialogs follow the OS theme | `EventCommands/dialogs/*.html` | **Replace** with the stored choice (minimal fix) | 031 | ✔ dialog light with Spaarke Light and OS dark |
| C23 | External SPA: its own cascade and toggle; the Teams host writes its theme into `spaarke-theme` | `external-spa/src/App.tsx:216-241`, `TeamsHostAdapter.ts:309` | **Keep**; Teams writes `light`/`dark`, so Auto removal is safe. `applyMdaTheme` no longer touches its URL | 022 | ✔ SPA toggle; Teams tab follows the Teams theme |
| C24 | Office add-ins: own key, OS-driven | `src/client/office-addins/**` | **Keep** (out of scope) | — | — |
| C25 | Copilot decisions widget follows its MCP host theme | `src/client/widgets/spaarke-decisions/` | **Keep** (out of scope) | — | — |
| C26 | Display-size (UI scale) setting, sharing the theme listener | `themeStorage.ts:90-123`, `useUiScale.ts` | **Keep**; guarded with theme storage | 023 | ✔ under C08 |

## Corrections made from this inventory

1. **Task 025: reuse, don't recolour.** The repo already ships `sprk_SpaarkeBlackFullLogoSVG`, all black. Task 025 uses it for Light instead of recolouring the grey `sprk_spaarkefulllogoSVG`.
   - Its selectors must match it case-insensitively: today's `img[src*="sprk_spaarke"]` misses the capital S.
   - Task 025 first reads which logo the app header uses on dev.
2. **Task 040: reuse ribbon assets.** It must reuse the existing Theme menu icons (`sprk_ThemeMenu16/32`, `sprk_ThemeLight16`, `sprk_ThemeDark16`) and label resources, and carry the `Spaarke.Theme.isEnabled` enable rule on every placement, because that rule runs C04 and C05.
3. **Task 021: confirm the option value first.** It confirms read-only that `sprk_preferencetype` value 100000003 exists on dev before relying on it, and escalates if it doesn't.
4. **Task 032: two more PCFs.** It covers UpdateRelatedButton and DocumentRelationshipViewer, as C16 says.
5. **Task 050: high contrast stays allowed.** Its guards allow-list the high-contrast code (C18).
6. **Task 046: regression checklist.** It walks every ✔ row of this table.

## r1/r2 claims that the code does not meet (no regression; r3 delivers or corrects them)

- r1 "Auto follows the system": in fact Auto meant light. Removed (D2).
- r1 "no page refresh on change": the Theme menu reloads. Kept, because the platform's dark mode requires the reload.
- r2 "no `prefers-color-scheme` in production": four places remain (C20–C22, plus `sprk_sidepanespike.html`). Task 031.
- r2 "Theme menu on all forms and grids": 11 tables; Matter and Document lack form placements. Tasks 040/041.
- r2 "cross-device persistence": the write exists, but the read runs only in standalone LegalWorkspace. Task 021.

## Raised to the owner

- **C21, the To Do dialog chrome.** Decided 2026-11-29: retired for consistency (task 031, `decisions.md#todo-chrome`).
