# Review A — Spaarke light/dark theme system

Read-only review of worktree `C:\code_files\spaarke-worktrees\confident-yonath-8d87df` (branch `claude/confident-yonath-8d87df`, 2026-11-29). Nothing was edited, built or deployed. Paths are relative to the repo root. "UI lib" = `src/client/shared/Spaarke.UI.Components/src`.

VERIFIED = I read the code that produces the behaviour. SUSPECTED = the code path is read, but the visible outcome depends on runtime or environment I did not run.

Rules used: `.claude/adr/ADR-021-fluent-design-system.md`, `.claude/constraints/theme-consistency.md`, `.claude/patterns/pcf/theme-management.md`, `.claude/patterns/ui/fluent-v9-theming.md`, `.claude/patterns/ui/thin-scrollbar.md`, `src/client/shared/CLAUDE.md`, `projects/spaarke-mda-darkmode-theme-r2/spec.md`.

---

## 1. How the system works today (as coded)

- One module: `UI lib/utils/themeStorage.ts`. Key `spaarke-theme` (`:36`), event `spaarke-theme-change` (`:37`), values `light | dark | auto`, missing value = `auto` (`:56-62`).
- Resolution, both PCF (`getEffectiveDarkMode`, `:234-256`) and code page (`resolveCodePageTheme`, `:338-359`): stored `dark`/`light` wins; in `auto`: URL (`flags=themeOption=dark|darkmode|light`, or `theme=dark|light`, `:137-163`) → PCF `context.fluentDesignLanguage.isDarkTheme` (PCF only) → navbar background of this document or `window.parent` (`:174-209`) → light. No OS query.
- Output is always stock `webDarkTheme` / `webLightTheme` (`:264`, `:342-354`). `theme/brand.ts` defines `spaarkeLight`/`spaarkeDark` (`:34`, `:39`) but no host uses them (only `utils/themeDetection.ts:26,47`, which no surface imports).
- Change propagation: `storage` event (other tabs and other same-origin frames) plus the custom event on the dispatching window only (`:383-403`, `:450-475`). No `postMessage`, no `BroadcastChannel`.
- The MDA shell is switched by adding or removing `flags=themeOption%3Ddarkmode` on the top URL and reloading. Three copies of that logic: `themeStorage.ts:285-304` (`applyMdaTheme`), `src/client/webresources/js/sprk_ThemeMenu.js:48-71` and `:102-132`, `src/client/pcf/ThemeEnforcer/index.ts:42-90`.
- Dataverse: `sprk_userpreference`, `sprk_preferencetype = 100000003` (`themeStorage.ts:44`, `sprk_ThemeMenu.js:249`). Read: `syncThemeFromDataverse` (`:510-531`). Write: `persistThemeToDataverse` (`:544-574`) and the web resource's own `persistToDataverse` (`sprk_ThemeMenu.js:257-298`).
- What "auto" means in practice: the ribbon enable rule `Spaarke.Theme.isEnabled` runs `init()` on every ribbon load (`sprk_ThemeMenu.js:92-96`), and `init()` strips the dark flag whenever the stored value is `auto` or missing (`:120-128`). So on any page with the Theme menu, `auto` = light. "Auto (follows app)" has no app state left to follow, because Spaarke owns the only app switch.

---

## 2. Inventory of theme consumers

Verdict key: OK = shared module, listener, cleanup. OK- = shared module, small gap noted. DUP = own copy of logic. BAD = breaks a rule with visible effect.

### 2.1 Code pages — `src/solutions/*`

| Surface | File | Approach | Verdict |
|---|---|---|---|
| SpaarkeAi (Console) | `SpaarkeAi/src/App.tsx:279-314` | `resolveCodePageTheme` + listener + `scaleTheme` | OK- (no Dataverse sync or persist — finding 1) |
| LegalWorkspace (standalone) | `LegalWorkspace/src/App.tsx:91-134`, `LegalWorkspaceApp.tsx:106-152` | wrapper `providers/ThemeProvider.ts` + shared `useTheme`; only caller of Dataverse sync/persist, and only when not embedded | OK- (findings 1, 2) |
| CreateEventWizard, CreateMatterWizard, CreateProjectWizard, CreateTodoWizard, CreateWorkAssignmentWizard, CreateInvoiceWizard, CreateReportCardWizard | `*/src/main.tsx` (`b.theme`) | `useWizardPageBootstrap` (`UI lib/utils/useWizardPageBootstrap.ts:102-109`) | OK |
| PlaybookLibrary, RecordFamily | `PlaybookLibrary/src/main.tsx:76,239`; `RecordFamily/src/FamilyPage.tsx:75-94` | `useWizardPageBootstrap` | OK |
| SummarizeFilesWizard | `SummarizeFilesWizard/src/main.tsx:31-37` | direct shared calls | OK |
| ApExport, InvoiceFiles, InvoiceReview, RuleReview, RecordProcedures | `*/src/main.tsx` → `_ebilling-shared/codePageBootstrap.ts:76-87`, `codePageChrome.tsx:69` | shared calls in one bootstrap | OK |
| sprk_invoicespage, sprk_kpiassessmentspage, sprk_communicationspage | `*/src/main.tsx` | shared page shell from the UI lib | OK (shell not read line by line) |
| sprk_communicationconversationpage | `src/main.tsx:29-32` | shared `useTheme` | OK- (error fallback uses `color: #616161`, `:88`) |
| AllDocuments, CommunicationReconciliation, DailyBriefing, EmailPage, SmartTodo, Notepad | `AllDocuments/src/App.tsx:302-343`, `CommunicationReconciliation/src/main.tsx:181-187`, `DailyBriefing/src/main.tsx:48-64`, `EmailPage/src/main.tsx:232-238`, `SmartTodo/src/App.tsx:21-29`, `Notepad/src/App.tsx:24-32` | direct shared calls | OK |
| NavigatorPane | `NavigatorPane/src/App.tsx:44-55`, `NavigatorBody.tsx:186-240` | shared + `scaleTheme` | OK |
| CalendarSidePane, EventsPage, EventDetailSidePane, WorkspaceLayoutWizard, SpeAdminApp, Reporting | `*/src/providers/ThemeProvider.ts` (thin re-export) + `App.tsx` | wrapper over shared | OK (six identical wrapper files; harmless duplication) |
| FindSimilarCodePage | `FindSimilarCodePage/src/main.tsx:30-101` | shared, module-level re-render | OK- (`color: "red"` at `:102`) |
| **DocumentUploadWizard** | `DocumentUploadWizard/index.html:22-67`, `src/main.tsx:56-58,109` | own inline detection; never reads `spaarke-theme`; no listener | **BAD** (finding 3) |
| EventCommands dialogs | `EventCommands/dialogs/sprk_event_{complete,reschedule,reassign}_dialog.html` (`:22`, `:20`, `:19`) | raw HTML, `@media (prefers-color-scheme: dark)`, hex palette | **BAD** (finding 6) |
| DemoRegistration, SpaarkeCore, spaarke_insights, CopilotAgent, CopilotPlugins, webresources | — | no React UI in these folders | n/a |

### 2.2 `src/client/code-pages`, external SPA, widgets, add-ins

| Surface | File | Approach | Verdict |
|---|---|---|---|
| PlaybookBuilder | `code-pages/PlaybookBuilder/src/index.tsx:42-56` | shared | OK (header comment `:21` still says "System preference" — stale) |
| SemanticSearch | `code-pages/SemanticSearch/src/providers/ThemeProvider.ts:34-55`, `index.tsx:54-107` | wrapper over shared | OK (stale comment `index.tsx:22`) |
| DocumentRelationshipViewer (code page) | `code-pages/DocumentRelationshipViewer/src/index.tsx:54,100` | shared resolve, **no listener** | OK- (theme fixed at load) |
| External SPA | `external-spa/src/App.tsx:216-263`, `main.tsx:239-469`, `components/AppHeader.tsx:159` | shared resolve + listener; header uses shared `ThemeToggle` | OK- (finding 8) |
| Decisions widget (Copilot) | `widgets/spaarke-decisions/src/App.tsx:120`, `theme/hostTheme.ts` | follows host context, no storage | OK (correct for a sandboxed host frame) |
| Office add-ins | `office-addins/shared/taskpane/hooks/useTheme.ts:70,168`, `useOfficeTheme.ts:57,107` | Office theme + OS query, sessionStorage | OK (documented exception) |

### 2.3 PCF controls — `src/client/pcf/*`

| Control | File | Approach | Verdict |
|---|---|---|---|
| VisualHost | `VisualHost/control/providers/ThemeProvider.ts`, `VisualHostHost.tsx:28-44` | shared + listener; high-contrast via `forced-colors` | OK |
| SemanticSearchControl | `.../services/ThemeService.ts`, `index.ts:47-77` | shared + listener | OK |
| RelatedDocumentCount | `.../services/ThemeService.ts`, `index.ts:42-74` | shared + listener | OK |
| MatterHeader, RecordHeader | `MatterHeader/control/MatterHeaderHost.tsx:73-102`, `RecordHeader/control/RecordHeaderHost.tsx:80-93` | shared + listener | OK |
| TrackingFieldTrio | `TrackingFieldTrio/index.ts:693,1794` | shared + listener (no context, by design) | OK |
| DocumentRelationshipViewer (PCF) | `.../DocumentRelationshipViewer.tsx:144-175,356` | shared resolve on render, no listener | OK- |
| CommunicationActions, CommunicationAttachments, CommunicationConnections, CommunicationConversationPanel, CommunicationMessageActions, CommunicationTimeline, CommunicationTimelineRegarding, RegardingResolver | `*Host.tsx` (e.g. `CommunicationActionsHost.tsx:23-27`) | `useMemo(() => resolveThemeWithUserPreference(context), [context])`, **no listener** | OK- (finding 9) |
| ScopeConfigEditor, UpdateRelatedButton | `ScopeConfigEditor/ScopeConfigEditor/index.ts:23,61,77`; `UpdateRelatedButton/index.ts:16,47` | shared via the **main barrel**, no listener in the index | OK- (deep `dist/utils/themeStorage` import is the documented PCF form) |
| **SpeDocumentViewer** | `SpeDocumentViewer/control/SpeDocumentViewerHost.tsx:36-69,241-259` | own copy of `getUserThemePreference` / `getEffectiveDarkMode`; OS query and OS listener; no URL-flag step | **BAD** (finding 5) |
| ThemeEnforcer | `ThemeEnforcer/index.ts:42-90` | third copy of the URL-flag redirect | DUP (finding 10) |
| SpaarkeGridCustomizer | `SpaarkeGridCustomizer/styles.css:9-52` | CSS vars with hex fallbacks, no provider of its own | OK- |
| EmailProcessingMonitor | folder holds only `package-lock.json` | dead folder | n/a |

### 2.4 Web resources

| File | Approach | Verdict |
|---|---|---|
| `src/client/webresources/js/sprk_ThemeMenu.js` | own key constant, own flag logic, own Dataverse write | DUP by necessity (plain JS); defects in findings 1, 2, 10. **Identical** to `src/dataverse/solutions/SpaarkeMaster/WebResources/sprk_ThemeMenu.js` (`diff` clean) |
| `src/client/webresources/js/sprk_wizard_commands.js:136-148,321` | reads key **`spaarke_theme`** (underscore) | **BAD** (finding 3) |
| `src/client/webresources/js/sprk_todo_hide_tabnav.js:112-136` | shell luminance, then OS query as last fallback | OK- (finding 6) |

---

## 3. Findings, ranked by user visibility

### 1. Cross-device theme sync does not run in the Console path — VERIFIED
- **User sees:** sets Dark on device A, opens Spaarke on device B, gets light. The r2 goal (spec FR-13, FR-14) is not met for the normal entry point.
- **Evidence:** `syncThemeFromDataverse` and `persistThemeToDataverse` have exactly one caller each, `src/solutions/LegalWorkspace/src/LegalWorkspaceApp.tsx:142` and `:152`, both behind `if (embedded) return;` (`:140`, `:149`). The comment at `:137-139` says the embedding shell "owns its own theme lifecycle", but `src/solutions/SpaarkeAi/src/App.tsx:279-314` calls neither function. The Console is the home page and embeds LegalWorkspace, so the read never happens there. `sprk_ThemeMenu.js` only writes (`:46`, `:257-298`); it never reads Dataverse.
- **Second effect:** the Console's `ThemeToggle` (`UI lib/hooks/useTheme.ts:42-50`) writes localStorage only. A toggle made in the Console never reaches Dataverse.
- **Rule:** spec FR-13 "read localStorage first… then async-fetch Dataverse preference; if different, update localStorage and re-render."
- **Fix:** move sync-on-load and persist-on-change into one shared hook (for example inside `useTheme`, or a `useThemeDataverseSync(webApi, userId)`), call it from SpaarkeAi `App.tsx` and standalone LegalWorkspace, and add a Dataverse read to `sprk_ThemeMenu.js` `init()` (or drop the read there and let the Console own it). After a sync that changes the value, call `applyMdaTheme` so the shell follows without waiting for the next ribbon load.
- **Owner:** shared library package (hook) + SpaarkeAi code page + `sprk_ThemeMenu.js`.

### 2. Theme write to Dataverse is started and then the page navigates away; a stale Dataverse value later overrides the user's newer choice — code path VERIFIED, lost write SUSPECTED
- **User sees:** picks Dark, page reloads dark; a later load of standalone LegalWorkspace can flip it back to the old value, and the next ribbon load then reloads the page to match.
- **Evidence:** `sprk_ThemeMenu.js:46` calls `persistToDataverse(theme)` (a `retrieveMultipleRecords` followed by a chained `updateRecord`/`createRecord`, `:270-291`) and `:62` / `:70` set `topWindow.location.href` in the same tick. The chained second request cannot be issued once the document unloads. Same shape in the React path: `useTheme.ts:43` dispatches the event (handler at `LegalWorkspaceApp.tsx:151-153` starts the write) and `useTheme.ts:46` calls `applyMdaTheme`, which navigates. On the read side, `themeStorage.ts:521-525` says "Dataverse wins" with no timestamp or version, so a stale record beats a newer local value.
- **Also:** `syncThemeFromDataverse` calls `setUserThemePreference` (`:524`), whose event re-triggers the persist handler (`LegalWorkspaceApp.tsx:151-155`): two extra Dataverse calls writing back the value just read. `$top=1` with no `$orderby` (`:514`, `:553`) is non-deterministic if two tabs ever both create a record.
- **Rule:** spec NFR-01 "Dataverse write is async and does not block UI" is met, but FR-12's acceptance ("Theme change creates/updates `sprk_userpreference` record") is not guaranteed.
- **Fix:** await the write (with a short timeout) before navigating, or send it with `fetch(..., { keepalive: true })`; store a `modifiedon` comparison or write a local "changed at" stamp so the newer side wins; make sync skip the echo persist.
- **Owner:** shared library package + `sprk_ThemeMenu.js`.

### 3. Document Upload wizard ignores the stored preference; its ribbon launcher reads the wrong key — VERIFIED
- **User sees:** Upload Documents can open light while every other wizard is dark (or the reverse), and never follows a theme change while open.
- **Evidence:** `src/client/webresources/js/sprk_wizard_commands.js:138` reads `localStorage.getItem("spaarke_theme")` — the key is `spaarke-theme`. It always misses, falls back to the luminance of `document.body` (`:140-145`), and passes `&theme=` (`:321`). `src/solutions/DocumentUploadWizard/index.html:22-67` then resolves from that URL value, then `getCurrentTheme().name`, then the parent body's luminance, and `src/main.tsx:56-58,109` picks the Fluent theme once from `data-theme`. `spaarke-theme` is never read and there is no listener. The header comment (`index.html:20`) still lists `prefers-color-scheme`.
- **Rule:** theme-consistency.md "MUST use `@spaarke/ui-components` theme utilities — never implement local theme detection"; "MUST use localStorage key `spaarke-theme` exclusively".
- **Fix:** replace the inline script and `resolveTheme()` with `useWizardPageBootstrap` (or `resolveCodePageTheme` + `setupCodePageThemeListener`) like the other wizard pages; delete `getTheme()` from `sprk_wizard_commands.js` and stop passing `theme=`.
- **Owner:** DocumentUploadWizard code page + `sprk_wizard_commands.js`.

### 4. Native scrollbars and native controls stay light in dark mode; several scroll containers have no thin scrollbar — VERIFIED
- **User sees:** light scrollbar on a dark surface: the invoice wizard's record/firm list (issue #3360), the wizard content area when a step overflows, Fluent listbox popups, textareas.
- **Evidence (root cause):** no source file sets `color-scheme` for a Spaarke page (the only hit is `src/client/external-spa/public/auth-callback.html:11`). Without it the browser draws default scrollbars and form controls in light colours whatever the Fluent theme is.
- **Evidence (containers with no thin style):**
  - `UI lib/components/InvoiceSubmission/InvoiceSubmissionWizard.tsx:131-135` — `recordList`, `maxHeight: 260px; overflowY: auto`. This is the list named in #3360.
  - `UI lib/components/Wizard/WizardShell.tsx:128-138` — `contentArea`, the scroller of every wizard in both hosts.
  - `UI lib/components/SummarizeFilesWizard/SummaryResultsStep.tsx`, `UI lib/components/SprkModal/presets/PreviewModal.tsx`, `UI lib/components/DataGrid/columnHeader/ColumnFilterHeader.tsx`, `ColumnHeaderMenu.tsx`, `DataGrid/HeaderCellContent.tsx`, `src/solutions/DocumentUploadWizard/src/components/SummaryStep.tsx`, `AddFilesStep.tsx` — each has one `overflow: auto|scroll` and no `thinScrollbar` reference.
- **Evidence (hand-rolled copies):** `UI lib/components/SprkModal/SprkModal.tsx:166-185` re-declares the scrollbar at 10px with a circular inset thumb; the canonical is 8px (`UI lib/theme/scrollbar.ts:32-42`). `SprkModal/ModalScrollArea.tsx:35-39` hides the scrollbar entirely, though `thin-scrollbar.md` lists it as a `thinScrollbarStyle` consumer. About 40 files contain `::-webkit-scrollbar`; 20-odd `index.html` files hide the `#root` scrollbar (e.g. `src/solutions/CreateEventWizard/index.html:24-31`).
- **Rule:** thin-scrollbar.md "Do NOT re-declare `::-webkit-scrollbar` inline in a new `makeStyles` — spread the canonical object"; `src/client/shared/CLAUDE.md` "Any scroll container → spread `thinScrollbarStyle`".
- **Fix:** (a) set `color-scheme: dark|light` from the resolved theme in one place — the shared bootstrap/`FluentProvider` wrappers — so every native scrollbar and control follows; (b) spread `thinScrollbarStyle` on the containers above, `WizardShell.contentArea` first; (c) converge `SprkModal.body` onto the canonical object and correct the pattern doc about `ModalScrollArea`; (d) add a source-scan guard: an `overflow: auto|scroll` slot in the UI lib without `thinScrollbar` fails, with a ratchet baseline.
- **Owner:** shared library package.

### 5. SpeDocumentViewer PCF follows the OS theme — VERIFIED
- **User sees:** OS in dark mode, Spaarke on Auto: the document viewer renders dark on a light form. It also flips live when the OS theme changes.
- **Evidence:** `src/client/pcf/SpeDocumentViewer/control/SpeDocumentViewerHost.tsx:41-49` (local `getUserThemePreference`), `:51-70` (local `getEffectiveDarkMode`, ending in `window.matchMedia?.('(prefers-color-scheme: dark)')` at `:69`), `:247-254` (OS change listener). It also lacks the URL-flag step added to the shared function on 2026-10-07 (`themeStorage.ts:241-243`). `control/css/SpeDocumentViewer.css:198` hard-codes a white overlay `rgba(255, 255, 255, 0.9)`; `:206-214` use dark hex fallbacks.
- **Rule:** theme-consistency.md "MUST NOT consult OS `prefers-color-scheme`"; "MUST NOT define local `getUserThemePreference` or `getEffectiveDarkMode` functions". Spec FR-02 acceptance (zero production hits) fails on this file.
- **Fix:** import `getEffectiveDarkMode` and `setupThemeListener` from `@spaarke/ui-components/dist/utils/themeStorage`; delete the local copies; replace the overlay with a token.
- **Owner:** SpeDocumentViewer PCF.

### 6. Legacy raw-HTML surfaces follow the OS — VERIFIED
- **User sees:** Event complete / reschedule / reassign dialogs take the OS theme, with their own palette that matches neither Fluent theme.
- **Evidence:** `src/solutions/EventCommands/dialogs/sprk_event_complete_dialog.html:14-30`, `sprk_event_reschedule_dialog.html:20`, `sprk_event_reassign_dialog.html:19` (`@media (prefers-color-scheme: dark)` + hex variables). `src/client/webresources/js/sprk_todo_hide_tabnav.js:134` falls back to the OS query when shell luminance is unreadable.
- **Rule:** ADR-021 "MUST NOT hard-code colors"; theme-consistency.md OS rule.
- **Fix:** read `spaarke-theme` (then top-URL flag) in a few lines of inline script and set a `data-theme` attribute the CSS keys on; or rebuild the three dialogs on `SprkModal`.
- **Owner:** EventCommands solution; `sprk_todo_hide_tabnav.js`.

### 7. Wizard step title and subtitle on one line (issue #3358) — VERIFIED per file
`Text` has no `block`, and neither class sets `display`. Whether it shows depends on the wrapper: a flex-column wrapper makes both children block-level.

**Renders inline (broken) — wrapper is a plain `<div>`:**
| File | Lines |
|---|---|
| `UI lib/components/CreateRecordWizard/CreateRecordWizard.tsx` | `:708`, `:711` (shared "Add file(s)" step — this is what shows in the Matter and Project wizards) |
| `UI lib/components/CreateEventWizard/CreateEventStep.tsx` | `:210`, `:213` |
| `UI lib/components/CreateReportCardWizard/CreateReportCardStep.tsx` | `:225`, `:228` |
| `UI lib/components/CreateTodoWizard/CreateTodoStep.tsx` | `:179`, `:182` |
| `UI lib/components/WizardFollowOns/steps/CreateEventFollowOnStep.tsx` | `:85`, `:88` |

**Already OK — flex-column wrapper (`headerText` / `header` / `stepHeader`):** `CreateProjectWizard/CreateProjectStep.tsx:452,455`; `CreateMatterWizard/CreateRecordStep.tsx:569,572`; `WizardFollowOns/steps/SendEmailFollowOnStep.tsx:274,277`; `WizardFollowOns/steps/AssignWorkFollowOnStep.tsx:223,226`; `WizardFollowOns/FollowOnGrid.tsx:298,301`; `SummarizeFilesWizard/SummarizeAnalysisStep.tsx:286,289`; `DocumentEmailWizard/DocumentEmailWizard.tsx:737,740` and `:950,953`; `CreateWorkAssignmentWizard/SelectWorkStep.tsx:137,140`, `EnterInfoStep.tsx:314,317`, `CreateFollowOnEventStep.tsx:151,154`, `AssignWorkStep.tsx:231,234`, `AddFilesStep.tsx:74,77`; `src/solutions/DocumentUploadWizard/src/components/SummaryStep.tsx:544,547` and `:645,648`, `NextStepsStep.tsx:983,986`, `AssociateToStep.tsx:351,354`, `AddFilesStep.tsx:205,208`.

**Already OK — class sets `display: 'block'`:** `SummarizeFilesWizard/SummarizeFilesDialog.tsx:667,670` (class `:170-179`); `SummarizeFilesWizard/SummaryResultsStep.tsx:153,165,182` (class `:122-130`).

**Already OK — subtitle has `block`:** `src/client/shared/Spaarke.AI.Widgets/src/widgets/workspace/CreateAnalysisWizardWidget.tsx:645,648`.

- **Fix:** one shared `WizardStepHeader` (title + subtitle, flex column) in the UI lib used by all 24 files, plus one render test; the five files above are the minimum. Then rebuild every code page that bundles the library.
- **Owner:** shared library package.

### 8. `ThemeToggle` runs the MDA URL switch on every host — VERIFIED
- **User sees (external SPA):** clicking the theme toggle appends `?flags=themeOption%3Ddarkmode` to the portal URL and reloads the whole SPA.
- **Evidence:** `UI lib/hooks/useTheme.ts:42-50` always calls `applyMdaTheme(mode)`; `themeStorage.ts:287-299` rewrites `window.top.location.href` with no check that the host is a model-driven app. `src/client/external-spa/src/components/AppHeader.tsx:159` renders `<ThemeToggle />`; the SPA uses `BrowserRouter` (`external-spa/src/App.tsx:6`). The SPA's own handler (`App.tsx:240-245`) correctly sets the preference without navigating.
- **Related:** `useTheme.ts:18-20,40` maps `auto` to `light` for display, so in `auto` with the app dark the toggle shows "Light" and the first click changes nothing visible.
- **Fix:** `applyMdaTheme` returns early unless `Xrm` is present on the top window (or the toggle takes an `applyToShell` prop, default off outside MDA); derive `themeMode` from the resolved theme.
- **Owner:** shared library package.

### 9. Eight PCFs never re-render on a theme change — VERIFIED (low impact today)
- **User sees:** a second tab left open keeps the old theme in the communication controls and RegardingResolver until reload. In the tab where the change is made the page reloads, which hides it.
- **Evidence:** e.g. `src/client/pcf/CommunicationActions/CommunicationActions/CommunicationActionsHost.tsx:23`, `RegardingResolver/RegardingResolver/RegardingResolverHost.tsx:51` — `useMemo(..., [context])`, no `setupThemeListener`. Same in the other six hosts listed in 2.3.
- **Rule:** theme-consistency.md "MUST listen for theme changes via `setupThemeListener` (PCF)".
- **Fix:** a shared `usePcfTheme(context)` hook in `pcf-safe` (state + listener + cleanup) used by all PCF hosts; MatterHeader/RecordHeader already contain the pattern (`MatterHeaderHost.tsx:79-99`).
- **Owner:** shared library package + the eight PCFs.

### 10. The URL-flag switch: three copies, brittle string handling — VERIFIED code, effects latent
- **Evidence:** copies at `themeStorage.ts:285-304`, `sprk_ThemeMenu.js:48-71` and `:102-132`, `ThemeEnforcer/index.ts:42-90`.
  - Flag appended after any `#fragment` (`currentUrl + separator + FLAG`, e.g. `sprk_ThemeMenu.js:59-60`): the flag lands in the fragment, has no effect, and `indexOf` then reports it present.
  - Detection is an exact substring (`flags=themeOption%3Ddarkmode`). A URL carrying `flags=themeOption=darkmode`, or a combined `flags=` value, is not recognised: with stored `light` the shell stays dark while Spaarke surfaces render light. A second `flags=` parameter is appended when one already exists.
  - `sprk_ThemeMenu.js:50-51` and `:103-104` read `window.top.location.href` with no `try/catch`, inside the ribbon **enable rule** (`:92-96`). A cross-origin top window throws there. The shared copy has the `try` (`themeStorage.ts:286,301`).
  - A redirect as a side effect of an enable rule (`:92-96`) means a full reload can fire from any ribbon evaluation.
  - `sprk_ThemeMenu.js` logs the full URL on every call (`:54`, `:61`, `:69`, `:108`).
- **Fix:** one implementation that parses with `URL`/`URLSearchParams`, merges into an existing `flags` value, and is the only code that navigates; the web resource and ThemeEnforcer call it (the web resource through a small built bundle, or keep one hand-synced copy with a parity test). Decide whether ThemeEnforcer is still deployed; if the ribbon rule covers it, retire it.
- **Owner:** shared library package + `sprk_ThemeMenu.js` + ThemeEnforcer PCF.

### 11. "Auto" resolves from the navbar colour for code pages — VERIFIED code, wrong-theme outcome SUSPECTED
- **User could see:** on Auto, code pages dark while the app and PCFs are light, in an environment whose navbar is a dark brand colour.
- **Evidence:** a code page's own URL has no `flags` (it is `/WebResources/…?data=…`), so `detectDarkModeFromUrl` (`themeStorage.ts:139-158`) reads nothing there unless the launcher passes `theme=`; resolution drops to `detectDarkModeFromNavbar`, which treats any navbar with luminance < 128 as dark (`:194-203`). PCFs run in the page that has the flag and stop at step 2, so the two families can disagree. It only looks at `window.parent`, not `window.top` (`:180-186`).
- **Why it matters now:** #3360 discusses Microsoft's modern theme XML, which changes exactly the navbar colour.
- **Fix:** in `auto`, read the dark flag from `window.top.location.search` (same-origin, in `try`) before the navbar; keep the navbar check only for the two known colours, or drop the luminance guess.
- **Owner:** shared library package.

### 12. Hard-coded text colours that do not flip — VERIFIED
- **User sees:** near-black titles and grey labels on a dark form.
- **Evidence:** `UI lib/theme/regardingRowStyles.ts:46` (`#616161`), `:57` (`#242424`); `src/client/pcf/CommunicationConnections/CommunicationConnections/CommunicationConnectionsApp.tsx:129` and `src/client/pcf/RegardingResolver/RegardingResolver/RegardingResolverApp.tsx:385` (`color: '#242424'` section titles, "OOB parity" styling).
- **Rule:** ADR-021 "MUST NOT hard-code colors (hex, rgb, named colors)".
- **Fix:** `tokens.colorNeutralForeground1` / `colorNeutralForeground3` (the light values are the same hex).
- **Owner:** shared library package; the two PCFs.
- **Note:** the rest of the sweep was clean. Outside these, the UI lib's Wizard, SprkModal, DataGrid, Worklist and create-wizard folders contain no hex/rgb/named colours in style code — the remaining hits were comments.

### 13. Issue #3360 "two hosts, two dark palettes" — source does not explain it; SUSPECTED causes only
- **What the code says:** both hosts of the Event wizard resolve to the same stock `webDarkTheme`. Record launch: `src/solutions/CreateEventWizard/src/main.tsx:8,28` → `useWizardPageBootstrap.ts:102`. Console launch: `UI lib/components/Wizard/InAppWizardHost.tsx:41` ("no FluentProvider of its own") under `src/solutions/SpaarkeAi/src/App.tsx:294,314`, where `scaleTheme` leaves colours untouched (`UI lib/components/SprkModal/scaledTheme.ts:18-31`). There is one brand ramp in the repo (`theme/brand.ts:12-29`) and no host uses it; no `createDarkTheme` call exists outside that file; no token overrides or nested providers were found. Body colour is `colorNeutralBackground1` in both modes (`WizardShell.tsx:83`; Fluent `DialogSurface` in the modal).
- **So the difference is not a second theme object in source.** Candidates, in the order I would check:
  1. Deployed bundles differ from source or from each other. Each code page bundles its own Fluent: lock files resolve 9.73.8 (SpaarkeAi), 9.73.4 (CreateEventWizard), 9.73.0 (LegalWorkspace); the UI lib pins 9.68.0. A stale deployed `sprk_createeventwizard` is the cheapest explanation.
  2. The two hosts resolved different modes at that moment (finding 11), so one was not `webDarkTheme` at all.
  3. Perception: the record-launched page sits inside the light platform frame and has no backdrop; the Console modal sits on a dimmed dark page. The disabled and enabled states of Next also differ in blue.
- **How to settle it:** in each host run `getComputedStyle(document.querySelector('.fui-FluentProvider')).getPropertyValue('--colorNeutralBackground1')` and `'--colorBrandBackground'`. Stock dark values are `#292929` and `#115ea3`. Equal values → perception/frame; different → bundle or resolution.
- **Related, VERIFIED:** the double header in #3360 is by construction — every wizard page passes `embedded={true}` (`CreateInvoiceWizard/src/main.tsx:17`, `CreateEventWizard/src/main.tsx:35`), and embedded mode draws its own title bar and close button (`WizardShell.tsx:85-95,591-601`) inside the platform dialog that already has both. Wizard `index.html` files set no `body` background (`CreateEventWizard/index.html:15-22`), so the frame is white until React mounts.
- **Owner:** whoever takes the r2 follow-on; the header decision is ADR-050's.

### 14. Module robustness — VERIFIED, latent
- `getUserThemePreference` (`themeStorage.ts:56-62`) and `setUserThemePreference` (`:68-76`) call `localStorage` with no `try`. `resolveCodePageTheme` wraps it (`:339,355`); `getEffectiveDarkMode` (`:234`) and both listeners' callbacks do not. Storage blocked or a sandboxed frame makes a PCF `init` throw. Spec NFR-03: "Never throw."
- `syncThemeFromDataverse` / `persistThemeToDataverse` swallow every error silently (`:528-530`, `:571-573`): a wrong option value, a missing privilege or a renamed column looks the same as "offline". Failing open is right for theming, but log once at `warn`.
- `userId` is interpolated into the OData filter unvalidated (`:513`, `:552`); callers clean it today (`LegalWorkspaceApp.tsx:129`). Validate as a GUID inside the function.
- **Tests:** `utils/__tests__/themeStorage.test.ts` has no case for `syncThemeFromDataverse`, `persistThemeToDataverse` or `applyMdaTheme` (spec FR-16 asked for "Dataverse sync stubs"). `xrmContext.ts:598-622` (`detectThemeFromHost`) and `utils/themeDetection.ts` are two more theme-detection helpers that survive beside the "single module" (spec FR-01).
- **Owner:** shared library package.

### 15. Rule documents contradict each other — VERIFIED
- `.claude/patterns/pcf/theme-management.md:19` says PCFs "MUST use `context.fluentDesignLanguage?.tokenTheme`"; `.claude/patterns/ui/fluent-v9-theming.md:31` says "NEVER use `webLightTheme` directly in PCFs". No PCF uses `tokenTheme`; the constraint file and every control use `webLightTheme`/`webDarkTheme` from the shared resolver.
- `fluent-v9-theming.md:34` allows "media query" dark-mode detection; theme-consistency.md forbids it.
- `fluent-v9-theming.md:32` says never use `teamsHighContrastTheme`; ADR-021's table lists it and five PCFs use it (e.g. `VisualHost/control/providers/ThemeProvider.ts:16`).
- `fluent-v9-theming.md:33` says the brand ramp is built and exported from one place — true, but unused; ADR-021's table still shows `spaarkeLight`/`spaarkeDark` as the themes.
- theme-consistency.md's priority chain (`:44-60`) predates the 2026-10-07 change that put the URL flag before the PCF context (`themeStorage.ts:218-225`). The r2 spec says option value `100000001`; the code and schema notes use `100000003`.
- **Fix:** make theme-consistency.md the one statement; point the two pattern files at it; decide brand theme vs stock theme once.
- **Owner:** `.claude/` (main session applies; sub-agents cannot write there).

---

## 4. What is in good shape

- Every React code page and PCF in the inventory resolves through the shared module except two: DocumentUploadWizard and SpeDocumentViewer (plus ThemeEnforcer, which only does the URL redirect).
- No variant storage key survives in TypeScript (`spaarke-workspace-theme` is gone); the one bad key is in `sprk_wizard_commands.js`.
- No OS query remains in the shared module or its tests' expectations.
- `sprk_ThemeMenu.js` source and the SpaarkeMaster copy are byte-identical.
- Style code in the shared Wizard / SprkModal / DataGrid / Worklist / create-wizard folders uses tokens throughout.
