# Theme system and record-launched wizards: review findings (2026-11-29)

> **Status**: Review complete. Nothing was changed in code, Dataverse or any environment.
> **Method**: four review agents at the top model tier (Fable): A theme module and consumers, B Theme command inventory, C wizard launch paths, D platform research. The main session then checked the load-bearing claims against the code. The full agent reports, with every file:line, are in [`evidence/`](evidence/). B ran read-only GETs against dev; nothing else touched an environment.
> **Scope**: the light/dark theme system built by `mda-darkmode-theme` (2025) and `spaarke-mda-darkmode-theme-r2` (2026-03), checked against ADR-021, ADR-050, ADR-051, `.claude/constraints/theme-consistency.md` (the r2 protocol, task 040), `docs/standards/MODAL-DESIGN-SYSTEM.md` and `src/client/shared/CLAUDE.md`. Filed issues folded in: #3358, #3360. Mentioned, not owned here: #3359.
> **Fix plan**: [`../design.md`](../design.md). The owner set decisions D1–D5 on 2026-11-29: an in-app record launch is the target, Auto is removed, the Theme switch goes on views, main forms and custom pages only, stock Fluent themes, and a separate project.

Paths are relative to the repo root. `UIC` = `src/client/shared/Spaarke.UI.Components/src`. **V** = verified by reading the code (or live on dev, for B). **S** = suspected: the code path was read, but the outcome depends on runtime state nobody has observed.

---

## Summary

- **The theme module is basically sound.** Almost every code page and PCF resolves through the one shared `themeStorage.ts`. The colour sweep of the shared Wizard, SprkModal, DataGrid, Worklist and create-wizard folders found tokens throughout.
- **Users can't reach the Theme command.** It is on 11 tables. Matter and Document have it on the home grid only. The Console, the app's landing page, has no control at all.
- **The platform dialog's light title bar can't be fixed in code.** The `navigateTo` frame is platform chrome that cannot be hidden or themed. Model-driven dark mode is still unsupported by Microsoft, and the shell's dark mode rests on an undocumented URL flag (D, re-verified against Microsoft Learn on 2026-11-29). ADR-050 D-26 already records this. What remains is an owner decision (design.md D1).
- **The visible defects sit in a few shared places:**
  - the invoice wizard's double header (already fixed in ebilling-r1's open PR #3369);
  - five step headers with no line break (#3358, five files, not 23);
  - no `color-scheme` on any page, so native scrollbars and controls stay light;
  - scroll containers without `thinScrollbarStyle`, `WizardShell` among them.
- **Cross-device sync, an r2 goal, does not work.** It runs only in standalone LegalWorkspace. The write races a page reload, and a stale Dataverse value overrides a newer local choice.
- **Four surfaces bypass the shared module:**
  - the Document Upload wizard (and its launcher reads the wrong storage key);
  - the SpeDocumentViewer PCF (follows the OS);
  - the three EventCommands HTML dialogs (follow the OS);
  - one OS fallback in `sprk_todo_hide_tabnav.js`.
- **The rule documents disagree with each other and with the code,** and r2's status files are stale: its ribbon work was deployed to dev on 2026-03-31.

---

## Findings, ranked by what users see

Each finding gives what the user sees, the evidence, the rule it breaks, the fix and the owner. "Theme r3" means the proposed follow-on project in `../design.md`.

### 1. The Theme command is missing from most of the app (V, live on dev)
- **User sees:** no way to change theme on Matter and Document forms, on about 80 other Matter Management tables (`sprk_servicerequest`, `sprk_organization`, `contact`, `sprk_budget`, `sprk_analysis`, every e-billing table, the reference tables), on `sprk_todo`, on child tables such as `sprk_kpiassessment` and `sprk_memo`, on every subgrid, and in the Console. To change theme, a user has to find one of the 11 tables that have it.
- **Evidence:**
  - Live `ribbondiffs` on dev have Theme rows for 11 tables only: project, invoice, event, workassignment, communication, analysisplaybook, analysisoutput, eventtype_ref, the retired eventtodo, and matter and document on the grid only. Source: `src/dataverse/solutions/SpaarkeMaster/Entities/*/RibbonDiff.xml`.
  - r2 `design.md` §L records matter and document as "HomepageGrid + Form ✅", so task 021 never added their form location.
  - The Console has no in-page toggle: `src/solutions/SpaarkeAi/src/App.tsx:79-83` hosts `DisplaySizeMenu` only. The only in-page toggles are in standalone LegalWorkspace (`PageHeader.tsx:251`) and the external SPA (`AppHeader.tsx:159`).
- **Rule:** r2 README graduation criterion "Theme flyout on ALL entity forms and grids"; `docs/architecture/ui-dialog-shell-architecture.md:146-148` "Every main entity needs the Theme menu ribbon". That rule is prose only, and every table added since March missed it.
- **Also (S):** the ribbon enable rule `Spaarke.Theme.isEnabled` re-applies the stored theme on load (`src/client/webresources/js/sprk_ThemeMenu.js:92-96`). Tables without it do not get that check.
- **Fix:**
  - One Application Ribbon command with `{!EntityLogicalName}` template locations for Form and HomepageGrid, which reaches every current and future table.
  - Remove the 11 per-entity copies in the same change, or those tables show two flyouts.
  - Bring the unsourced global action into source and replace it (finding 15).
  - Host the shared `ThemeToggle` next to `DisplaySizeMenu` in the Console.
  - Try the template location on one test table on dev first; that it renders everywhere is not yet proven.
- **Owner:** Theme r3. The Console part is a `src/solutions/SpaarkeAi/**` hot path. Ribbon imports go through the dev ribbon gate (uac-r2 owns the merge tooling) and need the owner's go.

### 2. Invoice wizard from a record: two headers and two close buttons (V) — owned by ebilling-r1, fix in flight
- **User sees:** the platform frame title and close, then "Create New Invoice" with a second close. The same happens for "Submit corrected invoice".
- **Evidence:** `UIC/components/CreateInvoiceWizard/CreateInvoiceWizard.tsx:285-289` and `:188-191` pass `embedded` but not `hideTitle`, so `UIC/components/Wizard/WizardShell.tsx:596` draws its own title bar. Every other wizard passes `hideTitle={embedded}` (e.g. `CreateRecordWizard.tsx:874`).
- **Rule:** ADR-050 MUST "render `WizardShell` embedded with `hideTitle` on a page shown under platform chrome (no double header)"; `MODAL-DESIGN-SYSTEM.md` single title source.
- **Status:** PR #3369 (ebilling-r1, ISS-061 / #3365; merged 2026-11-29) adds `hideTitle={embedded}` to both mounts, with header tests. That PR also replaces the firm radio list (the light scrollbar in #3360) with the side-pane lookup.
- **Left for Theme r3:** a guard so the next embedded wizard cannot repeat it (finding 14).

### 3. Light platform title bar over a dark wizard on every record launch (V as platform chrome; no in-repo fix)
- **User sees:** a white or grey bar with title, expand and close above a dark wizard, whenever a wizard opens from a record's command bar, a subgrid "New", or the VisualHost "+".
- **Evidence:**
  - Every record launch is `Xrm.Navigation.navigateTo({ pageType: "webresource" }, { target: 2 })`: `sprk_wizard_commands.js:153-175` (16 commands), `sprk_secure_child_ribbon.js:232-238` (subgrid "New"), `VisualHostRoot.tsx:428-438`. The full inventory is in evidence C §1.
  - D (Microsoft Learn, re-verified 2026-11-29): `navigationOptions` is still target, width, height, position and title. Nothing hides or themes the header.
  - Model-driven dark mode is "not supported at this time" (modern-look page dated 2026-10-21), and `themeOption=darkmode` appears on no Microsoft page.
- **Rule:** none is broken. ADR-050 D-26 already says this chrome is "light-only and not themeable" and forbids CSS or DOM injection into it.
- **Fix:** an owner decision (design.md D1). The options:
  - (a) Accept it and document it as a platform limit (recommended).
  - (b) Sign a CLAUDE.md §6.5 exception to recolour the frame from the page. `sprk_todo_hide_tabnav.js` v1.7.0 already does this for the To Do form; it is unsupported and can break on any platform update.
  - (c) Open the context-free "New" launches with `target: 1` (full page, no frame).

  Opening wizards in-app from the record form would need a form-level React host. **Correction (2026-11-29, after the owner's D1 question):** the earlier claim that "a PCF cannot be that host because it runs React 16" does not hold. `SprkModal` is exported from the React 16/17-safe `dist/pcf-safe` barrel and already runs in the CommunicationConversationPanel PCF. The wizard folders use no React 18-only APIs, and `wizardLaunchers.ts` already has the in-app host seam. A form-level wizard host is now the target (design.md D1, spike A, phase 6).
- **Owner:** Theme r3, for the decision and documentation.

### 4. Step title and subtitle run together (#3358) (V)
- **User sees:** "Add file(s)Upload documents…", "Report Card DetailsEnter the details…", in light and dark.
- **Cause:** Fluent v9 `Text` is `display: inline`, and `as="h2"` does not change that. It shows only where the wrapper is a plain `<div>` and the class sets no `display`.
- **Broken in five files:**
  - `UIC/components/CreateRecordWizard/CreateRecordWizard.tsx:707-713` (the shared "Add file(s)" step, so it reaches Matter, Project, Event, To Do and Report Card)
  - `UIC/components/CreateEventWizard/CreateEventStep.tsx:209-213`
  - `UIC/components/CreateReportCardWizard/CreateReportCardStep.tsx:224-228`
  - `UIC/components/CreateTodoWizard/CreateTodoStep.tsx:178-182`
  - `UIC/components/WizardFollowOns/steps/CreateEventFollowOnStep.tsx:84-88`
- **Not broken:** the other 19 files, saved by a flex-column wrapper, a `display: block` class or the `block` prop. Evidence A §7 lists each one. `SummarizeFilesDialog.tsx:666` has a bare `<div>`, but its classes set `display: 'block'` (`:170-179`), so it renders correctly. Evidence C counts it as broken, and that count is wrong.
- **Rule:** none written; it is a defect. The 24 hand-copied `stepTitle`/`stepSubtitle` style pairs are the root cause.
- **Fix:** one shared `WizardStepHeader` (title and subtitle, block-level) in `UIC/components/Wizard/`, used at the five broken sites, plus a render test. Migrate the other 19 if the diff stays mechanical. Add a source-scan rule: no `stepSubtitle` style outside `WizardStepHeader`.
- **Owner:** shared library. Every code page that bundles these wizards needs a rebuild and redeploy (design.md §Rebuild).

### 5. Light scrollbars and light native controls inside dark surfaces (V)
- **User sees:** wide light scrollbars when a wizard step overflows, in DocumentUpload file lists, in summary results and in recipient suggestion lists; light text areas and native popups.
- **Evidence:**
  - **Root cause:** no Spaarke page sets CSS `color-scheme`. The only hit is `src/client/external-spa/public/auth-callback.html:11`. Without it the browser draws scrollbars and form controls light, whatever the Fluent theme is.
  - **Scroll containers with no `thinScrollbarStyle`:**
    - `UIC/components/Wizard/WizardShell.tsx:128-138` (`contentArea`, the step scroller of every wizard)
    - `UIC/components/SummarizeFilesWizard/SummaryResultsStep.tsx:45-51`
    - `UIC/components/EmailComposer/subcomponents/RecipientField.tsx:~196-202`
    - `src/solutions/DocumentUploadWizard/src/components/AddFilesStep.tsx:126-130` and `SummaryStep.tsx:96`
    - `src/solutions/WorkspaceLayoutWizard/src/steps/ArrangeStep.tsx:313,333`
    - `UIC/components/SprkModal/presets/PreviewModal.tsx`
    - the DataGrid column header menus
    - The invoice `recordList` (`InvoiceSubmissionWizard.tsx:131-135`) is being removed by #3369.
  - **Drift:** `UIC/components/SprkModal/SprkModal.tsx:166-185` hand-rolls a 10px variant of the canonical 8px style (`UIC/theme/scrollbar.ts:32-42`).
- **Rule:** ADR-051 / `.claude/patterns/ui/thin-scrollbar.md` "spread the canonical object, do NOT re-declare"; `src/client/shared/CLAUDE.md` "Any scroll container → spread `thinScrollbarStyle`".
- **Fix:**
  - Set `color-scheme` from the resolved theme in one place: the shared bootstrap and the provider wrappers.
  - Spread `thinScrollbarDescendantStyle` on the `WizardShell` roots, which covers every nested wizard scroller, and `thinScrollbarStyle` on `contentArea`.
  - Converge `SprkModal.body` on the canonical style. Draft PR #1293 also touches `SprkModal.tsx`; coordinate with it.
  - Add a ratcheted source-scan guard: an `overflow: auto|scroll` slot in UIC with no thin-scrollbar spread fails.
- **Owner:** shared library, plus DocumentUploadWizard and WorkspaceLayoutWizard for their own files.

### 6. The theme choice doesn't follow the user across devices, and can flip back (V code path; the lost write is S)
- **User sees:** dark on one device, light on another. After a change, a later load of standalone LegalWorkspace can restore the old value.
- **Evidence:**
  - `syncThemeFromDataverse` and `persistThemeToDataverse` have one caller each, `src/solutions/LegalWorkspace/src/LegalWorkspaceApp.tsx:142,152`, and both are skipped when embedded (`:140,149`). The Console (`src/solutions/SpaarkeAi/src/App.tsx:279-314`) calls neither, and `sprk_ThemeMenu.js` only writes.
  - `sprk_ThemeMenu.js:46` starts a two-request write and then navigates in the same tick (`:62`, `:70`). `UIC/hooks/useTheme.ts:42-46` has the same shape: the event, then `applyMdaTheme`, which reloads.
  - The read side is "Dataverse wins" with no timestamp (`UIC/utils/themeStorage.ts:521-525`), and its `setUserThemePreference` echo re-triggers a persist.
- **Rule:** r2 spec FR-12, FR-13, FR-14.
- **Fix:**
  - One shared `useThemeDataverseSync` (sync on load, persist on change, no echo), called from the Console and standalone LegalWorkspace.
  - Persist before navigating (await with a short timeout, or `fetch` keepalive).
  - The newer value wins, using `modifiedon` or a local change stamp.
  - After a sync changes the value, apply it to the shell.
- **Owner:** shared library, the SpaarkeAi code page, `sprk_ThemeMenu.js`.

### 7. The Document Upload wizard ignores the stored preference (V)
- **User sees:** Upload Documents can open light while every other wizard is dark, and it never follows a change while open.
- **Evidence:**
  - `src/client/webresources/js/sprk_wizard_commands.js:138` reads `localStorage.getItem("spaarke_theme")`, with an underscore. The key is `spaarke-theme`, so the read always misses.
  - It then guesses from body luminance and passes `&theme=` (`:321`).
  - `src/solutions/DocumentUploadWizard/index.html:22-67` and `src/main.tsx:56-58,109` run their own cascade and have no listener.
- **Rule:** theme-consistency.md "MUST use `@spaarke/ui-components` theme utilities — never implement local theme detection"; "MUST use localStorage key `spaarke-theme` exclusively".
- **Fix:** move the page to `useWizardPageBootstrap` like the other wizard pages, delete `getTheme()` from the launcher, and stop passing `theme=`.
- **Owner:** the DocumentUploadWizard code page and `sprk_wizard_commands.js`.

### 8. Three surfaces follow the OS theme instead of Spaarke's (V)
- **User sees:** with the OS in dark mode and Spaarke not on dark, the document viewer and the Event complete, reschedule and reassign dialogs render dark on a light page. Their palette matches neither Fluent theme.
- **Evidence:**
  - `src/client/pcf/SpeDocumentViewer/control/SpeDocumentViewerHost.tsx:41-70` holds local copies of the resolver ending in `matchMedia('(prefers-color-scheme: dark)')` (`:69`), plus an OS listener (`:247-254`). Its CSS hard-codes a white overlay (`css/SpeDocumentViewer.css:198`).
  - `src/solutions/EventCommands/dialogs/sprk_event_{complete,reschedule,reassign}_dialog.html` use `@media (prefers-color-scheme: dark)` with hex variables.
  - `src/client/webresources/js/sprk_todo_hide_tabnav.js:134` falls back to the OS.
- **Rule:** theme-consistency.md "MUST NOT consult OS `prefers-color-scheme`", "MUST NOT define local `getEffectiveDarkMode`"; ADR-021 no hard-coded colours. r2 spec FR-02 (zero production hits) fails on these files.
- **Fix:**
  - The PCF imports the shared `getEffectiveDarkMode` and `setupThemeListener`, and its overlay uses a token.
  - The dialogs read `spaarke-theme` and set a `data-theme` attribute that their CSS keys on, or are rebuilt on `SprkModal`.
  - Remove the OS fallback in `sprk_todo_hide_tabnav.js`.
- **Owner:** SpeDocumentViewer PCF, the EventCommands solution, `sprk_todo_hide_tabnav.js`.

### 9. Text that stays dark on a dark background (V)
- **Evidence:**
  - `UIC/theme/regardingRowStyles.ts:46` (`#616161`), `:57` (`#242424`)
  - `src/client/pcf/CommunicationConnections/CommunicationConnections/CommunicationConnectionsApp.tsx:129`
  - `src/client/pcf/RegardingResolver/RegardingResolver/RegardingResolverApp.tsx:385`
  - Minor: `src/solutions/sprk_communicationconversationpage/src/main.tsx:88` and `src/solutions/FindSimilarCodePage/src/main.tsx:102` (error fallbacks).
- **Rule:** ADR-021 "MUST NOT hard-code colors".
- **Fix:** `tokens.colorNeutralForeground1` / `colorNeutralForeground3`, which have the same light values.
- **Owner:** shared library and the two PCFs.

### 10. The Event wizard shows a different dark palette in each host (#3360) (S; the code does not explain it)
- **Evidence:** both hosts mount the same shared component and resolve stock `webDarkTheme` through `resolveCodePageTheme`:
  - record launch: `src/solutions/CreateEventWizard/src/main.tsx` → `UIC/utils/useWizardPageBootstrap.ts:102`;
  - Console: `UIC/components/Wizard/InAppWizardHost.tsx` under `src/solutions/SpaarkeAi/src/App.tsx:294,314`, where `scaleTheme` leaves colours untouched.
  - The repo's one brand ramp (`UIC/theme/brand.ts`) has no consumer, and no token overrides or nested providers exist.
- **Candidates, cheapest first:**
  1. a stale deployed `sprk_createeventwizard` bundle;
  2. Fluent version drift between page bundles (9.73.4, 9.73.8 and 9.74.3 in the lock files);
  3. the two hosts resolving different modes on "auto" (finding 11);
  4. perception: a dimmed backdrop versus a light frame.
- **Fix:** first capture the evidence. In each host, run `getComputedStyle(document.querySelector('.fui-FluentProvider')).getPropertyValue('--colorNeutralBackground1')` and `'--colorBrandBackground'`, and record the web resource's modified date. If the values match, the difference is perception or the frame. If they differ, redeploy, or pin one Fluent version for the wizard pages.
- **Owner:** Theme r3 phase 0. The capture is a read-only check in the browser.

### 11. "Auto" means light, and the labels say otherwise (V code; the mismatch outcome is S)
- **Evidence:**
  - `sprk_ThemeMenu.js:120-128` removes the dark flag whenever the stored value is `auto` or missing, so "Auto (follows app)" has no app state left to follow.
  - On auto, code pages fall back to a navbar-luminance guess (`UIC/utils/themeStorage.ts:194-203`), while PCFs stop at the URL flag. Under a dark brand navbar (modern theme overrides) the two can disagree.
  - Live labels for Matter, Document and the global flyout still say "Auto (follows system)" (task 022 never reached them).
  - `useTheme.ts:18-20,40` shows "Light" while on auto.
- **Rule:** ADR-021 / theme-consistency.md (no OS preference, so "follows system" is false); 022 acceptance "No ribbon XML contains 'follows system'".
- **Fix:** an owner decision (design.md D2). The recommendation is to drop "Auto", since the platform gives it nothing supported to follow: read a stored `auto` as light, offer Light and Dark only, and remove the luminance guess.
- **Owner:** Theme r3.

### 12. The theme toggle in the external SPA rewrites the portal URL and reloads (V)
- **Evidence:** `UIC/hooks/useTheme.ts:42-50` always calls `applyMdaTheme`. `UIC/utils/themeStorage.ts:285-304` rewrites `window.top.location.href` without checking that the host is a model-driven app. The external SPA renders that toggle (`src/client/external-spa/src/components/AppHeader.tsx:159`).
- **Fix:** `applyMdaTheme` does nothing unless the top window is a model-driven app (`Xrm` present).
- **Owner:** shared library.

### 13. Smaller launch-path items (V)
- **VisualHost "+":** opens the wizard dialog with no `title` (`src/client/pcf/VisualHost/control/components/VisualHostRoot.tsx:428-433`), so the frame text probably falls back to the web resource display name ("Create Invoice" against "Create New Invoice"; the fallback itself is S). Fix: one title map beside `WIZARD_KEY_TO_PAGE` (`:86-90`). Owner: VisualHost PCF.
- **Invoice Review:** opens the correction wizard through `navigateTo` although it is a React code page (`src/solutions/InvoiceReview/src/main.tsx:40-46`), against the ADR-050 in-app launch rule. Owner: ebilling-r1. Report it to them; Theme r3 does not take it.
- **Dialog options:** three copies of the dialog options and titles in the ribbon scripts (`sprk_wizard_commands.js:15-25`, `sprk_secure_child_ribbon.js:127`, `sprk_apexport_ribbon.js:62`). Low visibility. Fold it into Theme r3 only if decision D1 lands on frame-level work.

### 14. Latent defects in the theme module (V; not visible today)
- **Eight PCFs never re-render on a theme change:** the seven Communication* hosts and RegardingResolver, e.g. `CommunicationActionsHost.tsx:23`. The reload hides this today. Fix: a shared `usePcfTheme(context)` in `pcf-safe`, using the pattern already in `MatterHeaderHost.tsx:79-99`.
- **The URL-flag switch exists in three copies:**
  - `UIC/utils/themeStorage.ts:285-304`
  - `sprk_ThemeMenu.js:48-71,102-132`
  - `src/client/pcf/ThemeEnforcer/index.ts:42-90`

  All three use exact-substring matching. They append the flag after any `#fragment`, add a second `flags=` parameter, and do not recognise `flags=themeOption=darkmode`. The web resource reads `window.top.location` with no `try` inside a ribbon enable rule. Fix: one implementation that parses with `URL` and `URLSearchParams`, and decide whether ThemeEnforcer is still needed.
- **Robustness:**
  - `localStorage` is unguarded in `getUserThemePreference` and `getEffectiveDarkMode` (`themeStorage.ts:56-76,234`). A blocked storage throws in PCF `init` (r2 spec NFR-03 says "never throw").
  - Sync and persist swallow every error silently (`:528-530`, `:571-573`). Log once at `warn`.
  - `userId` goes into the OData filter unvalidated (`:513`, `:552`). Validate it as a GUID inside the function.
  - There are no tests for sync, persist or `applyMdaTheme`.
  - Two more detection helpers survive beside the "single module": `UIC/utils/xrmContext.ts:598-622` and `UIC/utils/themeDetection.ts`.
- **No guard keeps a new embedded wizard from repeating finding 2.** Add a source-scan test: an embedded `WizardShell` or `InvoiceSubmissionWizard` under a platform-hosted page passes `hideTitle`.
- **Owner:** shared library and the eight PCFs.

### 15. Sources of truth have drifted (V)
- **r2 status is stale:**
  - Tasks 020/021/022 merged in `39458007b7`, and dev's `ThemeMenuRibbons` solution was modified 2026-03-31.
  - Even so, `TASK-INDEX.md` shows 042 as blocked, `current-task.md` says "not-started", and the README says "Code Complete (pending deployment)".
  - The "missing entity" that blocked 042 is `sprk_eventtype` (404 on dev; the table is `sprk_eventtype_ref`). Dev was fixed by hand, but `infrastructure/dataverse/ribbon/ThemeMenuRibbons/Other/Customizations.xml:362,370,385` and `Solution.xml:65` still carry the wrong name.
- **Unsourced global flyout on dev:** `sprk.Global.ThemeMenu.*` at `Mscrm.GlobalTab.ApplicationCommon.Controls._children` exists on dev with no copy in the repo. That it does not show on entity pages is S. The `ApplicationRibbon` solution should be exported into source before it is replaced. This breaks CLAUDE.md §2 (code is the source of truth).
- **Retired table still on dev:** `sprk_eventtodo` was removed from source by smart-todo-r3, but the table and its Theme ribbon are still on dev. Owner: smart-todo-r3.
- **Stale ribbon copies:** stale ribbon copies remain in `src/solutions/spaarke_insights` and `src/solutions/EventCommands/solution export`, and `WorkAssignmentRibbons` duplicates a block.
- **The rule documents contradict each other:**
  - `.claude/patterns/pcf/theme-management.md:19` (MUST use `tokenTheme`; no PCF does) against the constraint file.
  - `.claude/patterns/ui/fluent-v9-theming.md:31-34` (media-query detection allowed, `teamsHighContrastTheme` banned) against theme-consistency.md and five PCFs.
  - ADR-021's table names `spaarkeLight`/`spaarkeDark`, which nothing uses.
  - theme-consistency.md's priority chain predates the 2026-10-07 URL-flag-first change.
  - The r2 spec says option value `100000001`; the code uses `100000003`.
  - `docs/architecture/ui-dialog-shell-architecture.md:132` presents the URL flag without saying it is undocumented and unsupported (ADR-050 says so correctly).
- **Owner:** Theme r3. The `.claude/` edits are applied by the main session.

---

## Defects already filed

| Issue | Verdict | Where it goes |
|---|---|---|
| #3358 step title and subtitle | Confirmed in 5 files, not about 23 (finding 4) | Theme r3 phase 1 (shared library) |
| #3360 light frame, double header, light scrollbar, two palettes | Frame = platform limit (finding 3, decision D1). Double header + invoice firm-list scrollbar = fixed in ebilling-r1 PR #3369. Wizard-wide scrollbar = finding 5. Palettes = unexplained, needs evidence (finding 10) | Split as stated |
| #3359 Console invoice wizard partial-records warning | Functional, not a theme defect. Probably the same cause as ISS-060 (#3363, wrong project column names), which PR #3369 fixes; ebilling-r1 should confirm and close | ebilling-r1. Not reviewed here |

## What is in good shape

- Every React code page and PCF in the inventory resolves through `themeStorage.ts`, apart from the outliers in findings 7 and 8 and ThemeEnforcer's redirect.
- No variant storage key survives in TypeScript. The one bad key is in `sprk_wizard_commands.js`.
- The `sprk_ThemeMenu.js` source, its SpaarkeMaster copy and the dev content are identical.
- The style code in the shared Wizard, SprkModal, DataGrid, Worklist and create-wizard folders uses tokens.
- The Console Quick Start path (`QuickStartModal.tsx` → `wizardLaunchers.ts` → `InAppWizardHost` in `SprkModal`) already matches ADR-050: one header, fully themed.
