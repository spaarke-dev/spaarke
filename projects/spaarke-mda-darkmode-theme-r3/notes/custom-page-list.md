# Custom page list for the Light/Dark toggle (task 042, FR-19)

Built 2026-11-30 from the source sitemaps. The live read-only GET of the dev app sitemaps was **not run**: the task brief forbids Dataverse calls. Source/live drift is therefore unverified; task 046 (dev verification) should diff the live sitemap against this list.

Sources read:
- `src/dataverse/solutions/SpaarkeMaster/AppModuleSiteMaps/sprk_MatterManagement/AppModuleSiteMap.xml`
- `.../sprk_SpaarkeAdministration/AppModuleSiteMap.xml`
- `.../sprk_SpaarkeAISetup/AppModuleSiteMap.xml` and `.../sprk_SpaarkeDocumentManagement/AppModuleSiteMap.xml` (no `$webresource:` entries)
- `infrastructure/dataverse/solutions/EventsSitemap/` (README and deploy script: `/main.aspx?pagetype=custom&name=sprk_eventspage`)
- the `_managed.xml` copies repeat the same entries.

Every sitemap web-resource entry has `PassParams="false"`: a sitemap launch carries no launch data. That is the common signal. Every other run of these pages is a launch with data (a `data` envelope or query parameters) or a dialog, so a page treats "any launch data" as embedded and hides the toggle.

## Wired (8 pages; under the 15-page limit)

| # | Page (web resource) | Solution / entry file | Sitemap entry | Full-page vs embedded signal | Toggle placement |
|---|---|---|---|---|---|
| 1 | `sprk_spaarkeai` (Spaarke Console) | `src/solutions/SpaarkeAi/src/App.tsx` (`AppWithAuth`) | MatterManagement, "Workspace" (`subarea_d6c6c9e3`); also the Workspace ribbon opens it `target: 1` with no data | No launch props: `composeMode`, `entityLogicalName`, `entityId`, `matterId`, `sessionId`, `analysisMode`, `analysisId`, `worktype`, `subDomain` all unset. The compose modal, record and analysis launches and session restore each set at least one | The existing `scaleBar` strip above `ThreePaneShell`, at the slot `DisplaySizeMenu` used. Holds `ThemeToggle` only. `DisplaySizeMenu` stays removed |
| 2 | `sprk_eventspage` (Events) | `src/solutions/EventsPage/src/App.tsx` | EventsSitemap custom page `sprk_eventspage` | `DRILL_THROUGH_PARAMS.mode === null` and no `parentContext` (a VisualHost drill-through sets `mode=dialog`, an embedded host sets `mode=embedded`, both also carry a parent id) | `DataGridPageShell showThemeToggle` (strip above the grid) |
| 3 | `sprk_emailpage` (Email) | `src/solutions/EmailPage/src/main.tsx` (`Root`) | MatterManagement, "Email" (`subarea_603598ed`) | `resolveEmailLaunch` result: no `compose` request and no `initialSelectedId`. Compose windows, Navigator record opens and form tabs set one | A strip above the workspace, right-aligned (the workspace header lives in the shared `EmailWorkspace`) |
| 4 | `sprk_communicationreconciliation` | `src/solutions/CommunicationReconciliation/src/main.tsx` (`Root`) | MatterManagement, "Email Review" (`subarea_c7f89f93`) | None needed: no embedded run exists. The Console widget mounts the shared workspace component itself, not this web resource, and no `navigateTo` caller opens it (grep of `src/`) | A strip above the workspace, right-aligned |
| 5 | `sprk_reporting` (Reporting) | `src/solutions/Reporting/src/App.tsx` | MatterManagement, two entries: "Reports" (`subarea_3dfbf432`) and "Reporting" (`subarea_d5758f85`) | None needed: sitemap is the only launch path (grep of `src/` finds no caller) | In the page header, right of `ReportingToolbar` |
| 6 | `sprk_rulereviewpage` (Rule Review) | `src/solutions/RuleReview/src/main.tsx` (`Root`) | SpaarkeAdministration (`subarea_eb_rulereview`) | No `data` envelope and no resolved `ruleSetId`. The rule set form command (`apexport_ribbon.js`, `openRuleReview`) opens it in a dialog with `data=ruleSetId=...` | A strip above the page, right-aligned (headers live in the list and detail views) |
| 7 | `sprk_speadmin` (SPE Admin) | `src/solutions/SpeAdminApp/src/components/layout/AppShell.tsx` | MatterManagement, "SharePoint Embedded" (`subarea_8af09d1b`) | None needed: sitemap is the only launch path. A deep link (`?page=`) opens a new browser tab, not a dialog | In the app header, after the version text |
| 8 | `sprk_semanticsearch` (AI Search) | `src/client/code-pages/SemanticSearch/src/index.tsx` and `App.tsx` | MatterManagement, "AI Search" (`NewSubArea_e826c9f9`) | No `data` envelope and no parsed launch parameter. The Console search tool and the SemanticSearchControl PCF open it in a dialog with a `data` envelope | Right end of the command bar, after a separator |

## Not wired, escalated (2 pages): no reliable full-page signal (POML escalation trigger 2)

| Page | Why no reliable signal | Needed to proceed |
|---|---|---|
| `sprk_dailyupdate` (Daily Briefing), `src/solutions/DailyBriefing/src/main.tsx` | `useDailyDigestAutoPopup` (LegalWorkspace) and the Console open the same web resource with `navigateTo` `target: 2` and **no data**. A dialog and the sitemap launch are indistinguishable by parameter | Owner decision: (a) add a `mode=dialog` data parameter to the two dialog launchers, or (b) approve a page-local check of the top window URL (`pagetype=webresource&webresourceName=<this page>`), the one value that differs between a sitemap launch and a dialog |
| `sprk_smarttodo` (Smart To Do), `src/solutions/SmartTodo/src/App.tsx` | `useLaunchContext()` is `undefined` for a sitemap launch, but also for the LegalWorkspace "Open" with no to-do id, which opens the page in a `target: 2` dialog with no data (`useSmartToDoBridge.ts:onOpenTodo`). Also its header is the shared `Header` in `Spaarke.SmartTodo.Components` (a prop would be a shared-component change) | Same decision as above, plus where to put the toggle (a strip, or a header prop) |

## Not a sitemap code page, left unchanged

| Page | Why |
|---|---|
| `sprk_communicationspage`, `sprk_invoicespage`, `sprk_kpiassessmentspage` (named in the POML as `DataGridPageShell` consumers) | None has a sitemap entry (the page's own header says "NO permanent sitemap entry"). Each is opened as a VisualHost drill-through dialog, a form tab, or a deep link, so there is no sitemap full-page run to show the toggle on. They keep `showThemeToggle` unset. The `communicationspage` global mode has no launcher in `src/` |
| `sprk_Spaarke.ThemeEnforcer` (`pagetype=control` in MatterManagement, `subarea_79794859`) | A control, not a code page. Left to task 022's ThemeEnforcer check |
| Entity `SubArea` entries (`Entity="sprk_..."`) | Entity views: the ribbon switch (FR-18, tasks 040/041), not a code page |
