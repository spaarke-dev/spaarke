# Task 045 rebuild list (client changes, phases 1-4)

Project: spaarke-mda-darkmode-theme-r3. Task: 045, steps 1 to 3 (list, build, versions). Date: 2026-11-30.
Status: the build phase is complete. **Nothing was deployed and nothing was written to any Dataverse environment.** The "Deploy result" column is empty on purpose: the owner approves each deploy batch separately (task 045 steps 4 to 7).

## 1. Diff base (step 1)

- Base: `git merge-base HEAD origin/master` = `37f1c49c71` (2026-11-29). `origin/master` was fetched and is current (`bfc8347957`). 42 commits on the branch since the base.
- `git diff --name-only 37f1c49c71...HEAD`: 265 files in total; 166 under `src/client/shared`, `src/client/webresources`, `src/client/pcf`, `src/client/code-pages`, `src/solutions` and `src/dataverse`.
- The changed shared libraries are `Spaarke.UI.Components` (the bulk), `Spaarke.Communication.Components` (014), `Spaarke.SmartTodo.Components` (021) and `Spaarke.DailyBriefing.Components` (021).
- UIC `src/utils/themeStorage.ts` changed in tasks 020, 021, 022 and 023, and `themeDetection.ts` was removed (023), so by the NFR-07 rule every bundle that imports `@spaarke/ui-components` is on the list, not only the importers of the other changed modules.

## 2. How the list was derived (step 2)

1. Import graph: grep of every `src/solutions/*`, `src/client/code-pages/*`, `src/client/pcf/*`, `src/client/external-spa`, `src/client/office-addins` and `src/client/widgets/*` source for `@spaarke/ui-components` (barrel, `dist/*` deep paths, `pcf-safe`, source aliases) and the other changed shared packages.
2. Built-bundle check: each rebuilt code page was grepped for the new `applyColorScheme` code (`colorScheme=<x>?"dark":"light"`, task 011). All 39 code page bundles carry it, so the changed `themeStorage` module is inside every one of them (nothing on the list was tree-shaken out).
3. Excluded after checking the graph (nothing to rebuild): PCFs `SpaarkeGridCustomizer` and `ThemeEnforcer` (no `@spaarke/ui-components` import); `src/client/pcf/EmailProcessingMonitor` (a stray `package-lock.json` only, no PCF); `src/client/widgets/spaarke-decisions` (deep imports only: DecisionWizard, `LookupField` and `WorklistLanePanel`; none of those files changed on this branch; it is embedded in the BFF, and r3 has no BFF change); solutions with no UIC import (`CopilotAgent`, `CopilotPlugins`, `DemoRegistration`, `SpaarkeCore`, `spaarke_insights`, `EventCommands` apart from its three dialogs).

## 3. Shared libraries (built first, dependency order)

| Component | Type | Reason (import path) | Build command | Deploy route | Build result | Deploy result |
|---|---|---|---|---|---|---|
| Spaarke.Auth | shared library | consumed by every UIC consumer (dist) | `pwsh scripts/Build-AllClientComponents.ps1 -Component SharedLibs` (npm install if needed, `npm run build`) | none (bundled by consumers) | PASS | n/a |
| Spaarke.Notifications | shared library | Console dependency (file: dep) | `pwsh scripts/Build-AllClientComponents.ps1 -Component SharedLibs` (npm install if needed, `npm run build`) | none (bundled by consumers) | PASS | n/a |
| Spaarke.UI.Components | shared library | the changed library (tasks 010-014, 020-025, 030-033, 042) | `pwsh scripts/Build-AllClientComponents.ps1 -Component SharedLibs` (npm install if needed, `npm run build`) | none (bundled by consumers) | PASS | n/a |
| Spaarke.Events.Components | shared library | imports UIC source by relative path | `pwsh scripts/Build-AllClientComponents.ps1 -Component SharedLibs` (npm install if needed, `npm run build`) | none (bundled by consumers) | PASS | n/a |
| Spaarke.SmartTodo.Components | shared library | changed in 021 (TodoDataverseService, useTodoKanbanPreferences, entities); imports UIC dist | `pwsh scripts/Build-AllClientComponents.ps1 -Component SharedLibs` (npm install if needed, `npm run build`) | none (bundled by consumers) | PASS | n/a |
| Spaarke.Communication.Components | shared library | changed in 014 (EmailBodyView); imports UIC dist | `pwsh scripts/Build-AllClientComponents.ps1 -Component SharedLibs` (npm install if needed, `npm run build`) | none (bundled by consumers) | PASS | n/a |
| Spaarke.Visuals | shared library | consumed from source by VisualHost | `pwsh scripts/Build-AllClientComponents.ps1 -Component SharedLibs` (npm install if needed, `npm run build`) | none (bundled by consumers) | PASS | n/a |
| Spaarke.AI.Widgets | shared library | imports UIC dist (workspace/email widgets bundled into the Console) | `pwsh scripts/Build-AllClientComponents.ps1 -Component SharedLibs` (npm install if needed, `npm run build`) | none (bundled by consumers) | PASS | n/a |
| Spaarke.DailyBriefing.Components | shared library | changed in 021 (preferencesService); imports UIC dist | `pwsh scripts/Build-AllClientComponents.ps1 -Component SharedLibs` (npm install if needed, `npm run build`) | none (bundled by consumers) | PASS | n/a |
| Spaarke.Compose.Components | shared library | imports UIC + AI.Widgets (Console) | `pwsh scripts/Build-AllClientComponents.ps1 -Component SharedLibs` (npm install if needed, `npm run build`) | none (bundled by consumers) | PASS | n/a |

Library build summary: 10 of 10 PASS (`Build-AllClientComponents.ps1 -Component SharedLibs`, 303.8 s). UIC `dist/` was confirmed fresh afterwards: `dist/utils/themeStorage.js` contains the task 021 code, and `dist/pcf-safe.js` exports `usePcfTheme`.

## 4. Code pages (Dataverse web resources)

Build: `npm run build` inside the folder; for the three webpack pages `npm run build` leaves `out/bundle.js` only, so `build-webresource.ps1` then inlines it into `out/sprk_*.html` (this is what the deploy scripts upload). Each build started with `dist/` or `out/` and the Vite cache deleted (code-page-deploy skill). 39 of 39 PASS. `src/solutions/CalendarSidePane` builds (root CLAUDE.md section 17).

Deploy-route prefixes: A1 = dedicated deploy script; A2 = `Deploy-WebResourceInline.ps1`; A3 = the wizard batch script (`Deploy-WizardCodePages.ps1`). Commands are in section 9.

| Component | Type | Reason (import path) | Build command | Web resource | Deploy route | Build result | Deploy result |
|---|---|---|---|---|---|---|---|
| SpaarkeAi | code page (Vite) | UIC barrel: `useTheme`, `ThemeToggle`, `WizardShell`, `SprkModal`, `EmailComposer`; carries LegalWorkspace, AI.Widgets, Communication widgets | `cd src/solutions/SpaarkeAi; npm run build` | sprk_spaarkeai | A1: `scripts/Deploy-SpaarkeAi.ps1` (uploads `dist/spaarkeai.html`, no rebuild) | PASS; dist/spaarkeai.html 6.22 MB; applyColorScheme (011) in bundle: yes | |
| LegalWorkspace | code page (Vite) | UIC barrel: `useTheme`, `ThemeToggle`, `DataGrid`, `EmailWorkspace`, `SprkModal`; changed 021/042 launchers | `cd src/solutions/LegalWorkspace; npm run build` | none (`sprk_corporateworkspace` retired 2026-05-26) | none: ships inside `sprk_spaarkeai`; no standalone upload | PASS; dist/corporateworkspace.html 5.73 MB; applyColorScheme (011) in bundle: yes | |
| SmartTodo | code page (Vite) | UIC barrel: `ThemeToggle`, `SprkModal`, `resolveCodePageTheme`; SmartTodo.Components (021) | `cd src/solutions/SmartTodo; npm run build` | sprk_smarttodo | A1: `scripts/Deploy-SmartTodo.ps1` (rebuilds, then uploads `dist/smarttodo.html`) | PASS; dist/smarttodo.html 1.62 MB; applyColorScheme (011) in bundle: yes | |
| DailyBriefing | code page (Vite) | UIC `resolveCodePageTheme`, `ThemeToggle`; DailyBriefing.Components (021); own `main.tsx` (042) | `cd src/solutions/DailyBriefing; npm run build` | sprk_dailyupdate | A1: `scripts/Deploy-DailyBriefing.ps1` (uploads `dist/sprk_dailyupdate.html`) | PASS; dist/sprk_dailyupdate.html 1.51 MB; applyColorScheme (011) in bundle: yes | |
| EmailPage | code page (Vite) | UIC/Communication: `EmailWorkspace` -> `EmailBodyView` (014), `EmailComposer` -> `RecipientField` (012), `ThemeToggle` (042) | `cd src/solutions/EmailPage; npm run build` | sprk_emailpage | A2: `scripts/Deploy-WebResourceInline.ps1` (`dist/sprk_emailpage.html`) | PASS; dist/sprk_emailpage.html 1.67 MB; applyColorScheme (011) in bundle: yes | |
| CommunicationReconciliation | code page (Vite) | Communication: `EmailWorkspace` -> `EmailBodyView` (014), `ThemeToggle` (042) | `cd src/solutions/CommunicationReconciliation; npm run build` | sprk_communicationreconciliation | A2: `scripts/Deploy-WebResourceInline.ps1` (`dist/sprk_communicationreconciliation.html`) | PASS; dist/sprk_communicationreconciliation.html 1.53 MB; applyColorScheme (011) in bundle: yes | |
| sprk_communicationconversationpage | code page (Vite) | UIC `ConversationView`/`ConversationWorkspace` -> `MessageBubble` (014), `useTheme` (020-022), `resolveCodePageTheme`; 013 token change | `cd src/solutions/sprk_communicationconversationpage; npm run build` | sprk_communicationconversationpage.html | A2: `scripts/Deploy-WebResourceInline.ps1` (`dist/index.html`) | PASS; dist/index.html 1.33 MB; applyColorScheme (011) in bundle: yes | |
| CalendarSidePane | code page (Vite) | UIC `themeStorage`, `resolveCodePageTheme`; own `ThemeProvider.ts` (023 comment). Root CLAUDE.md section 17: keep building | `cd src/solutions/CalendarSidePane; npm run build` | sprk_calendarsidepane.html | A1: `scripts/Deploy-CalendarSidePane.ps1` (`dist/index.html`) | PASS; dist/index.html 0.33 MB; applyColorScheme (011) in bundle: yes | |
| EventDetailSidePane | code page (Vite) | UIC `themeStorage`, `resolveCodePageTheme`; own `ThemeProvider.ts` (023 comment) | `cd src/solutions/EventDetailSidePane; npm run build` | sprk_eventdetailsidepane.html | A1: `scripts/Deploy-EventDetailSidePane.ps1` (`dist/index.html`) | PASS; dist/index.html 1.05 MB; applyColorScheme (011) in bundle: yes | |
| EventsPage | code page (Vite) | UIC `DataGridPageShell`, `DataGrid`, `themeStorage`; changed `App.tsx` (042) | `cd src/solutions/EventsPage; npm run build` | sprk_eventspage.html | A1: `scripts/Deploy-EventsPage.ps1` (`dist/index.html`) | PASS; dist/index.html 0.72 MB; applyColorScheme (011) in bundle: yes | |
| Reporting | code page (Vite) | UIC `ThemeToggle`, `themeStorage`; changed `App.tsx` (042) | `cd src/solutions/Reporting; npm run build` | sprk_reporting | A1: `scripts/Deploy-ReportingCodePage.ps1` (rebuilds; known stderr false-failure, fallback `node scripts/master-deploy/deploy-webresource-inline.mjs sprk_reporting src/solutions/Reporting/dist/index.html`) | PASS; dist/index.html 1.23 MB; applyColorScheme (011) in bundle: yes | |
| SpeAdminApp | code page (Vite) | UIC `ThemeToggle`, `WizardShell`, `DataGrid`; changed `AppShell.tsx` (042) | `cd src/solutions/SpeAdminApp; npm run build` | sprk_speadmin | A1: `scripts/Deploy-SpeAdminApp.ps1` (rebuilds, then uploads `dist/speadmin.html`) | PASS; dist/speadmin.html 1.45 MB; applyColorScheme (011) in bundle: yes | |
| FindSimilarCodePage | code page (Vite) | UIC `SprkModal`, `resolveCodePageTheme`; changed `main.tsx` (013) | `cd src/solutions/FindSimilarCodePage; npm run build` | sprk_findsimilar | A3: `scripts/Deploy-WizardCodePages.ps1` (wizard batch) | PASS; dist/index.html 0.79 MB; applyColorScheme (011) in bundle: yes | |
| DocumentUploadWizard | code page (Vite) | UIC `WizardShell`, `SprkModal`, `EmailComposer`, `useWizardPageBootstrap`; changed `main.tsx`, `AddFilesStep`, `SummaryStep` (012, 030) | `cd src/solutions/DocumentUploadWizard; npm run build` | sprk_documentuploadwizard | A3: `scripts/Deploy-WizardCodePages.ps1` (wizard batch) | PASS; dist/index.html 1.48 MB; applyColorScheme (011) in bundle: yes | |
| CreateEventWizard | code page (Vite) | UIC `useWizardPageBootstrap`; `CreateEventStep` (010) | `cd src/solutions/CreateEventWizard; npm run build` | sprk_createeventwizard | A3: wizard batch | PASS; dist/index.html 1.45 MB; applyColorScheme (011) in bundle: yes | |
| CreateInvoiceWizard | code page (Vite) | UIC `useWizardPageBootstrap`, `WizardShell` (010-012) | `cd src/solutions/CreateInvoiceWizard; npm run build` | sprk_createinvoicewizard | A3: wizard batch | PASS; dist/index.html 0.98 MB; applyColorScheme (011) in bundle: yes | |
| CreateMatterWizard | code page (Vite) | UIC `useWizardPageBootstrap`, `CreateRecordWizard` (010) | `cd src/solutions/CreateMatterWizard; npm run build` | sprk_creatematterwizard | A3: wizard batch | PASS; dist/index.html 1.52 MB; applyColorScheme (011) in bundle: yes | |
| CreateProjectWizard | code page (Vite) | UIC `useWizardPageBootstrap`, `CreateRecordWizard` (010) | `cd src/solutions/CreateProjectWizard; npm run build` | sprk_createprojectwizard | A3: wizard batch | PASS; dist/index.html 1.52 MB; applyColorScheme (011) in bundle: yes | |
| CreateReportCardWizard | code page (Vite) | UIC `useWizardPageBootstrap`; `CreateReportCardStep` (010) | `cd src/solutions/CreateReportCardWizard; npm run build` | sprk_createreportcardwizard | A3: wizard batch | PASS; dist/index.html 1.50 MB; applyColorScheme (011) in bundle: yes | |
| CreateTodoWizard | code page (Vite) | UIC `useWizardPageBootstrap`; `CreateTodoStep` (010) | `cd src/solutions/CreateTodoWizard; npm run build` | sprk_createtodowizard | A3: wizard batch | PASS; dist/index.html 1.46 MB; applyColorScheme (011) in bundle: yes | |
| CreateWorkAssignmentWizard | code page (Vite) | UIC `useWizardPageBootstrap`, `WizardShell` (010-012) | `cd src/solutions/CreateWorkAssignmentWizard; npm run build` | sprk_createworkassignmentwizard | A3: wizard batch | PASS; dist/index.html 1.44 MB; applyColorScheme (011) in bundle: yes | |
| SummarizeFilesWizard | code page (Vite) | UIC `SummaryResultsStep` (012), `EmailComposer`, `resolveCodePageTheme` | `cd src/solutions/SummarizeFilesWizard; npm run build` | sprk_summarizefileswizard | A3: wizard batch | PASS; dist/index.html 1.45 MB; applyColorScheme (011) in bundle: yes | |
| PlaybookLibrary | code page (Vite) | UIC `useWizardPageBootstrap` (011) | `cd src/solutions/PlaybookLibrary; npm run build` | sprk_playbooklibrary | A3: wizard batch | PASS; dist/index.html 0.95 MB; applyColorScheme (011) in bundle: yes | |
| RecordFamily | code page (Vite) | UIC `useWizardPageBootstrap` (011), `WizardShell` | `cd src/solutions/RecordFamily; npm run build` | sprk_recordfamily | A3: wizard batch | PASS; dist/index.html 0.91 MB; applyColorScheme (011) in bundle: yes | |
| WorkspaceLayoutWizard | code page (Vite) | UIC `WizardShell`, `SprkModal`, `themeStorage`; own `ThemeProvider.ts` (023 comment) | `cd src/solutions/WorkspaceLayoutWizard; npm run build` | sprk_workspacelayoutwizard | A3: wizard batch | PASS; dist/sprk_workspacelayoutwizard.html 1.41 MB; applyColorScheme (011) in bundle: yes | |
| AllDocuments | code page (Vite) | UIC `SprkModal`, `resolveCodePageTheme` | `cd src/solutions/AllDocuments; npm run build` | sprk_alldocuments | A3: wizard batch (`dist/alldocuments.html`) | PASS; dist/alldocuments.html 0.88 MB; applyColorScheme (011) in bundle: yes | |
| NavigatorPane | code page (Vite) | UIC `resolveCodePageTheme`, `EmailWorkspace` (014 via barrel) | `cd src/solutions/NavigatorPane; npm run build` | sprk_NavigatorPane.html | A2: `src/solutions/NavigatorPane/Deploy-NavigatorPane.ps1` (`dist/index.html`) | PASS; dist/index.html 0.52 MB; applyColorScheme (011) in bundle: yes | |
| Notepad | code page (Vite) | UIC `themeStorage`, `resolveCodePageTheme` | `cd src/solutions/Notepad; npm run build` | sprk_notepad | A2: `scripts/Deploy-WebResourceInline.ps1` (`dist/notepad.html`) | PASS; dist/notepad.html 0.76 MB; applyColorScheme (011) in bundle: yes | |
| InvoiceFiles | code page (Vite) | `_ebilling-shared/codePageBootstrap` -> `resolveCodePageTheme` (011/020) | `cd src/solutions/InvoiceFiles; npm run build` | sprk_invoicefiles | A2: `scripts/Deploy-WebResourceInline.ps1` (`dist/sprk_invoicefiles.html`) | PASS; dist/sprk_invoicefiles.html 0.93 MB; applyColorScheme (011) in bundle: yes | |
| RuleReview | code page (Vite) | UIC `DataGrid`, `ThemeToggle`; changed `main.tsx` (042); `_ebilling-shared/codePageBootstrap` | `cd src/solutions/RuleReview; npm run build` | sprk_rulereviewpage | A2: `scripts/Deploy-WebResourceInline.ps1` (`dist/sprk_rulereviewpage.html`) | PASS; dist/sprk_rulereviewpage.html 1.27 MB; applyColorScheme (011) in bundle: yes | |
| InvoiceReview | code page (Vite) | `_ebilling-shared/codePageBootstrap`, `WizardShell`, `SprkModal`, `DataGrid` | `cd src/solutions/InvoiceReview; npm run build` | sprk_invoicereviewpage (NOT in SpaarkeMaster; live state unknown) | HOLD: no deploy script and no mirror; owner decides (see Escalations) | PASS; dist/sprk_invoicereviewpage.html 1.92 MB; applyColorScheme (011) in bundle: yes | |
| ApExport | code page (Vite) | `_ebilling-shared/codePageBootstrap` (011/020) | `cd src/solutions/ApExport; npm run build` | sprk_apexport (NOT in SpaarkeMaster; live state unknown) | HOLD: no deploy script and no mirror; owner decides | PASS; dist/sprk_apexport.html 0.98 MB; applyColorScheme (011) in bundle: yes | |
| RecordProcedures | code page (Vite) | `_ebilling-shared/codePageBootstrap`, `WizardShell` | `cd src/solutions/RecordProcedures; npm run build` | sprk_recordprocedures (NOT in SpaarkeMaster; live state unknown) | HOLD: no deploy script and no mirror; owner decides | PASS; dist/sprk_recordprocedures.html 1.29 MB; applyColorScheme (011) in bundle: yes | |
| sprk_communicationspage | code page (Vite) | UIC `DataGridPageShell` (011/042) | `cd src/solutions/sprk_communicationspage; npm run build` | sprk_communicationspage.html | A1: `scripts/Deploy-AllDataGridConsumers.ps1 -SkipBuild -Only sprk_communicationspage` | PASS; dist/index.html 0.73 MB; applyColorScheme (011) in bundle: yes | |
| sprk_invoicespage | code page (Vite) | UIC `DataGridPageShell` (011/042) | `cd src/solutions/sprk_invoicespage; npm run build` | sprk_invoicespage.html | A1: `scripts/Deploy-AllDataGridConsumers.ps1 -SkipBuild -Only sprk_invoicespage` | PASS; dist/index.html 0.72 MB; applyColorScheme (011) in bundle: yes | |
| sprk_kpiassessmentspage | code page (Vite) | UIC `DataGridPageShell` (011/042) | `cd src/solutions/sprk_kpiassessmentspage; npm run build` | sprk_kpiassessmentspage.html | A1: `scripts/Deploy-AllDataGridConsumers.ps1 -SkipBuild -Only sprk_kpiassessmentspage` | PASS; dist/index.html 0.72 MB; applyColorScheme (011) in bundle: yes | |
| SemanticSearch | code page (webpack) | UIC `DataGrid`, `ThemeToggle`, `themeStorage`; own `ThemeProvider.ts`, `App.tsx`, `index.tsx` (042) | `cd src/client/code-pages/SemanticSearch; npm run build; pwsh -File build-webresource.ps1` | sprk_semanticsearch | A2: `scripts/Deploy-WebResourceInline.ps1` (`out/sprk_semanticsearch.html`) | PASS; out/sprk_semanticsearch.html 1.24 MB; applyColorScheme (011) in bundle: yes | |
| DocumentRelationshipViewer | code page (webpack) | UIC `DataGrid`, `EmailComposer`, `SprkModal`, `resolveCodePageTheme` | `cd src/client/code-pages/DocumentRelationshipViewer; npm run build; pwsh -File build-webresource.ps1` | sprk_documentrelationshipviewer | A2: `scripts/Deploy-WebResourceInline.ps1` (`out/sprk_documentrelationshipviewer.html`) | PASS; out/sprk_documentrelationshipviewer.html 1.57 MB; applyColorScheme (011) in bundle: yes | |
| PlaybookBuilder | code page (webpack) | UIC `resolveCodePageTheme`, `useTheme` | `cd src/client/code-pages/PlaybookBuilder; npm run build; pwsh -File build-webresource.ps1` | sprk_playbookbuilder | A2: `scripts/Deploy-PlaybookBuilder.ps1` (`out/sprk_playbookbuilder.html`) | PASS; out/sprk_playbookbuilder.html 0.86 MB; applyColorScheme (011) in bundle: yes | |

Notes on the page builds:
- `prefers-color-scheme` still appears in four bundles (`sprk_spaarkeai`, `corporateworkspace` (the Console's input), `sprk_invoicereviewpage` and `sprk_documentrelationshipviewer`). In each the match sits in third-party library code (a `window.matchMedia("(prefers-color-scheme: dark)")` helper), not in Spaarke source: a grep of `Spaarke.UI.Components/src` and `_ebilling-shared` finds it only in comments and tests. Task 050's guard owns the source scan.
- `LegalWorkspace` builds to `corporateworkspace.html`, but `sprk_corporateworkspace` was retired on 2026-05-26 (`Deploy-WizardCodePages.ps1` has the entry commented out; the master-deploy skill lists it as excluded). It ships inside `sprk_spaarkeai`. It is built to prove the Console's inputs, with no separate upload.

## 5. PCF controls (one at a time, `npm run build:prod`)

All 18 PASS under `Invoke-PcfBuildProd.ps1` (judged from output, not the exit code). Every bundle is well under 5 MB (largest: SemanticSearchControl 1.09 MB, TrackingFieldTrio 1.07 MB). "No bundled React": the count of React internals markers (`__SECRET_INTERNALS_DO_NOT_USE_OR_YOU_WILL_BE_FIRED`, `react-dom.production`, `scheduler.production`) in each new bundle equals the count in the committed bundle of the same control (0 or 1, the single hit being a string inside Fluent), so no React was added; all 18 manifests keep `React 16.14.0` / `Fluent 9.46.2` as platform libraries. Each new bundle and each `out/.../ControlManifest.xml` carries the version string of the manifest. `prefers-color-scheme` appears in no new PCF bundle (the committed SpeDocumentViewer bundle had 2).

| Component | Type | Reason (import path) | Build command | Deploy route | Build result | Version (master -> now; how) | Deploy result |
|---|---|---|---|---|---|---|---|
| CommunicationActions | PCF | barrel + `dist/pcf-safe` (`usePcfTheme`, 032); bundles `themeStorage` | `pwsh -File scripts/Invoke-PcfBuildProd.ps1 -PcfPath src/client/pcf/CommunicationActions` (runs `npm run build:prod`) | B: solution ZIP, `CommunicationActionsSolution` (see Batch B) | PASS; bundle 869 KB (committed 853 KB); < 5 MB; React markers 1(committed bundle 1) (no bundled React) | 1.3.28 -> 1.3.29; already bumped by task 032 | |
| CommunicationAttachments | PCF | `dist/pcf-safe`, `dist/components/FilePreview/RichFilePreviewDialog`, `dist/utils/xrmContext` | `pwsh -File scripts/Invoke-PcfBuildProd.ps1 -PcfPath src/client/pcf/CommunicationAttachments` (runs `npm run build:prod`) | B: solution ZIP, `CommunicationAttachmentsSolution` (see Batch B) | PASS; bundle 480 KB (committed 476 KB); < 5 MB; React markers 1(committed bundle 1) (no bundled React) | 1.3.6 -> 1.3.7; already bumped by task 032 | |
| CommunicationConnections | PCF | barrel + `dist/pcf-safe`, `dist/theme/regardingRowStyles` (013) | `pwsh -File scripts/Invoke-PcfBuildProd.ps1 -PcfPath src/client/pcf/CommunicationConnections` (runs `npm run build:prod`) | B: solution ZIP, `CommunicationConnectionsSolution` (see Batch B) | PASS; bundle 478 KB (committed 477 KB); < 5 MB; React markers 1(committed bundle 1) (no bundled React) | 1.7.5 -> 1.7.7; already bumped by tasks 013, 032 | |
| CommunicationConversationPanel | PCF | `dist/pcf-safe`, `dist/utils/themeStorage`, `ConversationView` -> `MessageBubble` (014), `SprkModal` (012) | `pwsh -File scripts/Invoke-PcfBuildProd.ps1 -PcfPath src/client/pcf/CommunicationConversationPanel` (runs `npm run build:prod`) | B: solution ZIP, `CommunicationConversationPanelSolution` (see Batch B) | PASS; bundle 630 KB (committed 618 KB); < 5 MB; React markers 1(committed bundle 1) (no bundled React) | 1.18.8 -> 1.18.9; already bumped by task 032 | |
| CommunicationMessageActions | PCF | barrel + `dist/pcf-safe` (032) | `pwsh -File scripts/Invoke-PcfBuildProd.ps1 -PcfPath src/client/pcf/CommunicationMessageActions` (runs `npm run build:prod`) | B: solution ZIP, `CommunicationMessageActionsSolution` (see Batch B) | PASS; bundle 690 KB (committed 682 KB); < 5 MB; React markers 1(committed bundle 1) (no bundled React) | 1.0.7 -> 1.0.8; already bumped by task 032 | |
| CommunicationTimeline | PCF | barrel + `dist/pcf-safe`; `MessageRow` (014) | `pwsh -File scripts/Invoke-PcfBuildProd.ps1 -PcfPath src/client/pcf/CommunicationTimeline` (runs `npm run build:prod`) | B: solution ZIP, `CommunicationTimelineSolution` (see Batch B) | PASS; bundle 754 KB (committed 737 KB); < 5 MB; React markers 1(committed bundle 1) (no bundled React) | 1.0.6 -> 1.0.7; already bumped by task 032 | |
| CommunicationTimelineRegarding | PCF | barrel + `dist/pcf-safe`; `MessageRow` (014) | `pwsh -File scripts/Invoke-PcfBuildProd.ps1 -PcfPath src/client/pcf/CommunicationTimelineRegarding` (runs `npm run build:prod`) | B: solution ZIP, `CommunicationTimelineRegardingSolution` (see Batch B) | PASS; bundle 752 KB (committed 732 KB); < 5 MB; React markers 1(committed bundle 1) (no bundled React) | 1.0.4 -> 1.0.5; already bumped by task 032 | |
| DocumentRelationshipViewer | PCF | `dist/pcf-safe`, `dist/components/DocumentRelationshipGraph`; compiles code page `src` (own change 032) | `pwsh -File scripts/Invoke-PcfBuildProd.ps1 -PcfPath src/client/pcf/DocumentRelationshipViewer` (runs `npm run build:prod`) | B: solution ZIP, `SpaarkeDocumentRelationshipViewer` (see Batch B) | PASS; bundle 605 KB (committed 589 KB); < 5 MB; React markers 0(committed bundle 0) (no bundled React) | 1.0.39 -> 1.0.40; already bumped by task 032 | |
| MatterHeader | PCF | `dist/utils/themeStorage`, `dist/components/RecordHeader`, `LookupField` | `pwsh -File scripts/Invoke-PcfBuildProd.ps1 -PcfPath src/client/pcf/MatterHeader` (runs `npm run build:prod`) | B: solution ZIP, `MatterHeaderPcf` (see Batch B) | PASS; bundle 65 KB (committed 66 KB); < 5 MB; React markers 0(committed bundle 0) (no bundled React) | 1.0.22 -> 1.0.23; bumped here | |
| RecordHeader | PCF | `dist/utils/themeStorage`, `dist/components/RecordHeader`, `LookupField` | `pwsh -File scripts/Invoke-PcfBuildProd.ps1 -PcfPath src/client/pcf/RecordHeader` (runs `npm run build:prod`) | B: solution ZIP, `RecordHeaderPcf` (see Batch B) | PASS; bundle 119 KB (committed 119 KB); < 5 MB; React markers 0(committed bundle 0) (no bundled React) | 1.1.13 -> 1.1.14; bumped here | |
| RegardingResolver | PCF | `dist/pcf-safe`, `dist/theme/regardingRowStyles` (013), `dist/utils/xrmContext` | `pwsh -File scripts/Invoke-PcfBuildProd.ps1 -PcfPath src/client/pcf/RegardingResolver` (runs `npm run build:prod`) | B: solution ZIP, `RegardingResolverSolution` (see Batch B) | PASS; bundle 475 KB (committed 473 KB); < 5 MB; React markers 1(committed bundle 1) (no bundled React) | 1.6.6 -> 1.6.8; already bumped by tasks 013, 032 | |
| RelatedDocumentCount | PCF | `dist/utils/themeStorage`, `FindSimilarViewer`, `MiniGraph` | `pwsh -File scripts/Invoke-PcfBuildProd.ps1 -PcfPath src/client/pcf/RelatedDocumentCount` (runs `npm run build:prod`) | B: solution ZIP, `SpaarkeRelatedDocumentCount` (see Batch B) | PASS; bundle 438 KB (committed 437 KB); < 5 MB; React markers 0(committed bundle 0) (no bundled React) | 1.21.8 -> 1.21.9; bumped here | |
| ScopeConfigEditor | PCF | `dist/utils/themeStorage` | `pwsh -File scripts/Invoke-PcfBuildProd.ps1 -PcfPath src/client/pcf/ScopeConfigEditor` (runs `npm run build:prod`) | B: solution ZIP, `ScopeConfigEditorSolution` (see Batch B) | PASS; bundle 330 KB; < 5 MB; React markers 0(committed bundle 0) (no bundled React) | 1.3.0 -> 1.3.1; bumped here | |
| SemanticSearchControl | PCF | `dist/utils/themeStorage`, `EmailComposer` -> `RecipientField` (012), `FilePreview`; own `NavigationService.ts` (030 follow-up) | `pwsh -File scripts/Invoke-PcfBuildProd.ps1 -PcfPath src/client/pcf/SemanticSearchControl` (runs `npm run build:prod`) | B: solution ZIP, `SpaarkeSemanticSearch` (see Batch B) | PASS; bundle 1115 KB (committed 1114 KB); < 5 MB; React markers 1(committed bundle 1) (no bundled React) | 1.1.94 -> 1.1.95; already bumped by task 030 follow-up | |
| SpeDocumentViewer | PCF | `dist/utils/themeStorage`; own host/CSS changes (013, 031) | `pwsh -File scripts/Invoke-PcfBuildProd.ps1 -PcfPath src/client/pcf/SpeDocumentViewer` (runs `npm run build:prod`) | B: solution ZIP, `SpaarkeSpeDocumentViewer` (see Batch B) | PASS; bundle 435 KB; < 5 MB; React markers 0(committed bundle 0) (no bundled React) | 1.0.29 -> 1.0.31; already bumped by tasks 013, 031 | |
| TrackingFieldTrio | PCF | `dist/utils/themeStorage`, `EmailComposer` -> `RecipientField` (012), `AccessGrantModal` | `pwsh -File scripts/Invoke-PcfBuildProd.ps1 -PcfPath src/client/pcf/TrackingFieldTrio` (runs `npm run build:prod`) | B: solution ZIP, `TrackingFieldTrioSolution` (see Batch B) | PASS; bundle 1098 KB (committed 1097 KB); < 5 MB; React markers 1(committed bundle 1) (no bundled React) | 1.0.69 -> 1.0.70; bumped here | |
| UpdateRelatedButton | PCF | barrel `@spaarke/ui-components` (import only) | `pwsh -File scripts/Invoke-PcfBuildProd.ps1 -PcfPath src/client/pcf/UpdateRelatedButton` (runs `npm run build:prod`) | B: solution ZIP, `UpdateRelatedButtonSolution` (see Batch B) | PASS; bundle 18 KB (committed 1082 KB); < 5 MB; React markers 0(committed bundle 0) (no bundled React) | 1.0.0 -> 1.0.2; bumped here | |
| VisualHost | PCF | `dist/utils/themeStorage`; own `ThemeProvider.ts`, `VisualHostRoot.tsx` (032/033) | `pwsh -File scripts/Invoke-PcfBuildProd.ps1 -PcfPath src/client/pcf/VisualHost` (runs `npm run build:prod`) | B: solution ZIP, `VisualHostSolution` (see Batch B) | PASS; bundle 770 KB (committed 771 KB); < 5 MB; React markers 1(committed bundle 1) (no bundled React) | 1.4.40 -> 1.4.41; already bumped by task 033 | |

Version rule applied: the manifest on this branch was compared with `origin/master`. A PCF already above master was left alone (it counts as bumped for this deploy). The six that were not above master were bumped once, in every location the guide names: `ControlManifest.Input.xml` (version and, where present, the description), the in-code version footer, `Solution/solution.xml`, and `Solution/pack.ps1`. The generated `Solution/Controls/.../ControlManifest.xml` is a build output and is not hand-edited (guide Step 5, copied at deploy time).

Version bumps made in this task (all CRLF kept):

| PCF | Master | Now | Files changed |
|---|---|---|---|
| MatterHeader | 1.0.22 | 1.0.23 | `control/ControlManifest.Input.xml`, `control/version.ts` (constant plus a changelog line), `Solution/solution.xml`, `Solution/pack.ps1` |
| RecordHeader | 1.1.13 | 1.1.14 | same four locations |
| RelatedDocumentCount | 1.21.8 | 1.21.9 | `RelatedDocumentCount/ControlManifest.Input.xml` (version and description), `RelatedDocumentCount/RelatedDocumentCount.tsx` (`data-pcf-version`), `Solution/solution.xml`, `Solution/pack.ps1` |
| ScopeConfigEditor | 1.3.0 | 1.3.1 | `ScopeConfigEditor/ControlManifest.Input.xml` (version and description), `components/ScopeConfigEditorApp.tsx` (footer and build date), `Solution/solution.xml`, `Solution/pack.ps1` |
| TrackingFieldTrio | 1.0.69 | 1.0.70 | `ControlManifest.Input.xml` (version and description), `index.ts` (footer and build date), `Solution/solution.xml`, `Solution/pack.ps1` |
| UpdateRelatedButton | 1.0.0 (solution 1.0.1) | 1.0.2 | `ControlManifest.Input.xml`, `UpdateRelatedButtonApp.tsx` (`CONTROL_VERSION`, `BUILD_DATE`), `Solution/solution.xml`. There is no `pack.ps1` (see section 10). Manifest and solution were already out of step (1.0.0 and 1.0.1); both now read 1.0.2. |

Not bumped (already above master on this branch): CommunicationActions 1.3.28 to 1.3.29, CommunicationAttachments 1.3.6 to 1.3.7, CommunicationConnections 1.7.5 to 1.7.7, CommunicationConversationPanel 1.18.8 to 1.18.9, CommunicationMessageActions 1.0.7 to 1.0.8, CommunicationTimeline 1.0.6 to 1.0.7, CommunicationTimelineRegarding 1.0.4 to 1.0.5, DocumentRelationshipViewer 1.0.39 to 1.0.40, RegardingResolver 1.6.6 to 1.6.8, SemanticSearchControl 1.1.94 to 1.1.95, SpeDocumentViewer 1.0.29 to 1.0.31, VisualHost 1.4.40 to 1.4.41. For each of these 12 and for the 6 above, the manifest version, `solution.xml`, `pack.ps1` (or its read of `solution.xml`) and a code footer string were checked and agree (UpdateRelatedButton has no `pack.ps1`, so three locations).

## 6. Plain web resources changed on this branch

Mirror check: `src/dataverse/solutions/SpaarkeMaster/WebResources/` copy compared with the source after normalising CRLF and a BOM (the same rule as `WebResourceMirrorParityGuardTests`).

| Web resource | Source | Type | Deploy script | SpaarkeMaster copy equals source? | Deploy result |
|---|---|---|---|---|---|
| `sprk_ThemeMenu.js` | `src/client/webresources/js/sprk_ThemeMenu.js` (tasks 020, 022, 023, 024, 025) | JScript | `scripts/Deploy-ThemeMenuJs.ps1` | yes, byte-equal (19,521 bytes both) | |
| `sprk_todo_hide_tabnav` (v1.8.0) | `src/client/webresources/js/sprk_todo_hide_tabnav.js` (031) | JScript | `scripts/Deploy-WebResourceInline.ps1 -WebResourceType 3` (no dedicated script) | yes, equal (11,685 bytes) | |
| `sprk_wizard_commands` | `src/client/webresources/js/sprk_wizard_commands.js` (030) | JScript | uploaded by the A3 wizard batch (`Deploy-WizardCodePages.ps1` includes it); standalone alternative `scripts/Deploy-WizardCommandsJs.ps1` | yes, equal (18,861 bytes) | |
| `sprk_subgrid_commands` | `src/solutions/DocumentUploadWizard/sprk_subgrid_commands.js` (030) | JScript | `scripts/Deploy-SubgridCommands.ps1` | yes, equal (23,054 bytes) | |
| `sprk_event_complete_dialog.html` | `src/solutions/EventCommands/dialogs/sprk_event_complete_dialog.html` (031) | HTML | `scripts/Deploy-WebResourceInline.ps1` (no dedicated script) | **no copy exists** in SpaarkeMaster | |
| `sprk_event_reassign_dialog.html` | `src/solutions/EventCommands/dialogs/sprk_event_reassign_dialog.html` (031) | HTML | `scripts/Deploy-WebResourceInline.ps1` | **no copy exists**; nothing in the repo references this name (see section 10) | |
| `sprk_event_reschedule_dialog.html` | `src/solutions/EventCommands/dialogs/sprk_event_reschedule_dialog.html` (031) | HTML | `scripts/Deploy-WebResourceInline.ps1` | **no copy exists**; nothing in the repo references this name (see section 10) | |

The four JScript sources already equal their SpaarkeMaster copies, so the "copy to SpaarkeMaster after upload" step 7 needs no file change for them; it should be re-checked after the owner-approved upload only if a source changes again. The ThemeMenu application-ribbon export added by task 002 (`infrastructure/dataverse/ribbon/ApplicationRibbon/`) is a read-only snapshot, not a deploy item here.

## 7. Bundlers outside the dev Dataverse deploy

| Component | Type | Reason (import path) | Build command | Deploy route | Build result | Deploy result |
|---|---|---|---|---|---|---|
| external-spa | Vite SPA (Azure Static Web App) | `@spaarke/ui-components/components/SprkModal`, `.../Wizard/WizardShell`, `.../DataGridPageShell` (via `GridWidgetBody`), `ThemeToggle` (`AppHeader`), `utils/themeStorage` | `cd src/client/external-spa; npm run build` | `.github/workflows/deploy-external-spa.yml` (not Dataverse; out of this task's dev-Dataverse remit, owner decides) | PASS (`dist/` 1.59 MB) | |
| office-addins (Outlook, Word) | webpack (Azure Static Web App) | alias `@spaarke/ui-components/send-email-pane` -> `SendEmailPane.tsx` -> `EmailComposer` -> `subcomponents/RecipientField.tsx` (task 012 scrollbar change) | `cd src/client/office-addins; npm run build` | `/office-addins-deploy` (not Dataverse; owner decides) | **NOT BUILT**: `webpack.config.js` stops with "Missing required environment variables: ADDIN_CLIENT_ID, TENANT_ID, BFF_API_CLIENT_ID, BFF_API_BASE_URL". Those values come from the CI/CD pipeline and are not in the repo. Not guessed. | |

## 8. Reconciliation with the code tasks' notes

Every mismatch found, and how it was resolved:

| # | Mismatch | Resolution |
|---|---|---|
| M1 | 010 lists `office-addins` (CreateTodoView and launcher). The graph shows no office-addins import of `WizardShell`, `WizardStepHeader`, any `Create*Step`, `SprkModal` or `themeStorage`. | 010's reason does not hold. office-addins is affected for a different reason: task 012 changed `RecipientField.tsx`, which the Outlook add-in bundles through `send-email-pane` -> `EmailComposer`. Kept on the list under that reason (section 7). Build blocked by missing env vars; reported. |
| M2 | 010, 011 and 012 list `Spaarke.AI.Widgets`, `Spaarke.Communication.Components` and `Spaarke.SmartTodo.Components` as "bundling consumers". | They are shared libraries, not deployables. Rebuilt with the library step (section 3); their deployable consumers (Console, LegalWorkspace, EmailPage, SmartTodo, DailyBriefing) are on the code page list. |
| M3 | 010 names 10 `src/solutions` entries; 011, 012 and 042 name different but overlapping sets; 020 and 021 name the full set; 023 splits "direct `themeStorage` importers" from "barrel-only importers (rebuild if the surface ships theme code)". | Union of all of them, then proved against the built bundles: every one of the 39 code page bundles contains the changed `applyColorScheme`, so none is a "barrel-only, tree-shaken out" case. All 39 are on the list. |
| M4 | 013 lists 5 consumers (CommunicationConnections, RegardingResolver, SpeDocumentViewer, `sprk_communicationconversationpage`, FindSimilarCodePage). | Subset of the final list; covered. `regardingRowStyles` is imported only by CommunicationConnections and RegardingResolver (graph). |
| M5 | 014 says other `@spaarke/ui-components` bundles "only pull in the new util or hook, no effect". | Agreed for behaviour, but NFR-07 wording puts them on the list anyway (they bundle changed `themeStorage`). The 014 list (EmailPage, CommunicationReconciliation, SpaarkeAi, LegalWorkspace, `sprk_communicationconversationpage`, CommunicationTimeline, CommunicationTimelineRegarding, CommunicationConversationPanel) is a subset. |
| M6 | 021 and 042 name `sprk_corporateworkspace` ("the LegalWorkspace page") as a deploy target. | The web resource was retired on 2026-05-26 and the deploy script entry is commented out. LegalWorkspace is built, and reaches users only inside `sprk_spaarkeai`. Row marked "no standalone upload". |
| M7 | 022 says the `DataGridPageShell` pages "have no `useTheme`/`ThemeToggle` import yet" and defers to 045. | Superseded by 042: EventsPage, Reporting, SpeAdminApp, SemanticSearch, EmailPage, CommunicationReconciliation, RuleReview, DailyBriefing, SmartTodo and the Console now import it. All on the list. `sprk_communicationspage`, `sprk_invoicespage` and `sprk_kpiassessmentspage` rebuild for the shell change only (042 notes). |
| M8 | 032 lists 9 PCFs. 020 and 021 list 18 PCFs (everything on `dist/utils/themeStorage` or the barrel). | Final list is 18. The extra 9 (MatterHeader, RecordHeader, RelatedDocumentCount, ScopeConfigEditor, SemanticSearchControl, SpeDocumentViewer, TrackingFieldTrio, UpdateRelatedButton, VisualHost) rebuild for the `themeStorage` change. SemanticSearchControl, SpeDocumentViewer and VisualHost were already bumped by 030, 031 and 033; the other six were bumped here. |
| M9 | 031 lists build artifacts `EventFormController`, `RegardingLink` and `sprk_analysisbuilder` among files to refresh. | No source for them exists in the repo (`pcf-orphan-cleanup-r1` removed the two PCFs; `sprk_analysisbuilder` has "no source on master" per the master-deploy skill). They are SpaarkeMaster mirrors only, so nothing can be rebuilt. Not listed. |
| M10 | 030 (and 021) list `sprk_documentuploadwizard`, `sprk_wizard_commands` and `sprk_subgrid_commands`, and the 030 follow-up lists SemanticSearchControl 1.1.95. | All present (sections 4, 5, 6). |
| M11 | 033 says VisualHost "has no shared-library change". | True for 033, but VisualHost bundles `dist/utils/themeStorage` (020 list), so it is rebuilt for NFR-07 too. Same single deploy. |
| M12 | 011 says office-addins has its own `useTheme` and is unaffected. | Consistent with M1: unaffected by 011, affected by 012 only. |
| M13 | 042 says "anything else importing `DataGridPageShell`: confirm from the graph". | Graph (grep for `DataGridPageShell` and `ThemeToggle` outside UIC) returns only components already on the list: CommunicationReconciliation, DailyBriefing, EmailPage, EventsPage, LegalWorkspace, Reporting, RuleReview, SmartTodo, SpaarkeAi, SpeAdminApp, sprk_communicationspage, sprk_invoicespage, sprk_kpiassessmentspage, SemanticSearch, external-spa. Nothing new. |
| M14 | 020 and 023 list `EmailProcessingMonitor` as a "barrel-only" PCF importer. | Not a PCF in this tree (no source, no `ControlManifest`; only a stray `package-lock.json`). Not built. |

No affected component was found that the code tasks had not noted anywhere, so the escalation trigger "affected component no code task noted" did not fire. Three components surfaced items for the owner (section 10).

## 9. Proposed deploy batches (for the owner's go, one batch at a time)

Environment: dev only, `https://spaarkedev1.crm.dynamics.com`. Every command below writes to dev, so each needs the owner's explicit go immediately before it. Run from the repository root of this worktree. Let `U=https://spaarkedev1.crm.dynamics.com`.

### Batch A: code pages

A1, dedicated scripts (each uploads the already built output and publishes):

```
pwsh -File scripts/Deploy-SpaarkeAi.ps1 -DataverseUrl U
pwsh -File scripts/Deploy-DailyBriefing.ps1 -DataverseUrl U
pwsh -File scripts/Deploy-CalendarSidePane.ps1 -DataverseUrl U
pwsh -File scripts/Deploy-EventDetailSidePane.ps1 -DataverseUrl U
pwsh -File scripts/Deploy-AllDataGridConsumers.ps1 -DataverseUrl U -SkipBuild -SkipInstall -Only EventsPage,sprk_invoicespage,sprk_kpiassessmentspage,sprk_communicationspage
# these three rebuild before upload (same source, same output):
pwsh -File scripts/Deploy-SmartTodo.ps1 -DataverseUrl U
pwsh -File scripts/Deploy-SpeAdminApp.ps1 -Environment dev -DataverseUrl U
pwsh -File scripts/Deploy-ReportingCodePage.ps1 -DataverseUrl U
#   fallback if Rollup stderr noise fails the wrapper (master-deploy F-4):
#   node scripts/master-deploy/deploy-webresource-inline.mjs sprk_reporting src/solutions/Reporting/dist/index.html
```

A2, single web resources through the inline helper (`-WebResourceType 1` is the default):

```
pwsh -File scripts/Deploy-WebResourceInline.ps1 -DataverseUrl U -WebResourceName sprk_emailpage -FilePath src/solutions/EmailPage/dist/sprk_emailpage.html
pwsh -File scripts/Deploy-WebResourceInline.ps1 -DataverseUrl U -WebResourceName sprk_communicationreconciliation -FilePath src/solutions/CommunicationReconciliation/dist/sprk_communicationreconciliation.html
pwsh -File scripts/Deploy-WebResourceInline.ps1 -DataverseUrl U -WebResourceName sprk_communicationconversationpage.html -FilePath src/solutions/sprk_communicationconversationpage/dist/index.html
pwsh -File scripts/Deploy-WebResourceInline.ps1 -DataverseUrl U -WebResourceName sprk_NavigatorPane.html -FilePath src/solutions/NavigatorPane/dist/index.html
pwsh -File scripts/Deploy-WebResourceInline.ps1 -DataverseUrl U -WebResourceName sprk_notepad -FilePath src/solutions/Notepad/dist/notepad.html
pwsh -File scripts/Deploy-WebResourceInline.ps1 -DataverseUrl U -WebResourceName sprk_invoicefiles -FilePath src/solutions/InvoiceFiles/dist/sprk_invoicefiles.html
pwsh -File scripts/Deploy-WebResourceInline.ps1 -DataverseUrl U -WebResourceName sprk_rulereviewpage -FilePath src/solutions/RuleReview/dist/sprk_rulereviewpage.html
pwsh -File scripts/Deploy-WebResourceInline.ps1 -DataverseUrl U -WebResourceName sprk_semanticsearch -FilePath src/client/code-pages/SemanticSearch/out/sprk_semanticsearch.html
pwsh -File scripts/Deploy-WebResourceInline.ps1 -DataverseUrl U -WebResourceName sprk_documentrelationshipviewer -FilePath src/client/code-pages/DocumentRelationshipViewer/out/sprk_documentrelationshipviewer.html
pwsh -File scripts/Deploy-PlaybookBuilder.ps1 -DataverseUrl U
```

A3, wizard batch (one script, one publish; uploads 14 code pages plus `sprk_wizard_commands`; the `sprk_wizard_commands` source is on the changed list and its mirror already equals it):

```
pwsh -File scripts/Deploy-WizardCodePages.ps1 -DataverseUrl U
```

It covers: `sprk_creatematterwizard`, `sprk_createprojectwizard`, `sprk_createeventwizard`, `sprk_createinvoicewizard`, `sprk_createreportcardwizard`, `sprk_createtodowizard`, `sprk_createworkassignmentwizard`, `sprk_summarizefileswizard`, `sprk_findsimilar`, `sprk_playbooklibrary`, `sprk_recordfamily`, `sprk_wizard_commands`, `sprk_documentuploadwizard`, `sprk_alldocuments`, `sprk_workspacelayoutwizard`.

On hold (no deploy route, owner decides; see section 10): `InvoiceReview` (`sprk_invoicereviewpage`), `ApExport` (`sprk_apexport`), `RecordProcedures` (`sprk_recordprocedures`).

### Batch B: PCF solution ZIPs (one PCF per go)

Per PCF: copy the fresh build output into the solution's `Controls/` folder where `pack.ps1` does not do it itself (guide Step 5), pack from inside the `Solution` folder, then import with the scoped importer (guide Steps 6 and 7; never `pac pcf push`). After each import, check that the installed solution version equals the ZIP's `<Version>` and the import job `progress` is 100 (guide Step 8; `pac solution import` exits 0 on a failed import). The `cp` lines modify tracked build-output files under `Solution/Controls/` (the guide's Step 5 copy); the main session decides when to commit them.

```
# --- CommunicationActions
cd src/client/pcf/CommunicationActions
cp out/controls/CommunicationActions/bundle.js out/controls/CommunicationActions/ControlManifest.xml out/controls/CommunicationActions/styles.css Solution/Controls/sprk_Spaarke.Controls.CommunicationActions/
(cd Solution && powershell -ExecutionPolicy Bypass -File pack.ps1)   # -> Solution/bin/CommunicationActionsSolution_v1.3.29.zip
cd ../../../..
pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -ZipPath src/client/pcf/CommunicationActions/Solution/bin/CommunicationActionsSolution_v1.3.29.zip -SolutionUniqueName CommunicationActionsSolution

# --- CommunicationAttachments
cd src/client/pcf/CommunicationAttachments
cp out/controls/CommunicationAttachments/bundle.js out/controls/CommunicationAttachments/ControlManifest.xml out/controls/CommunicationAttachments/styles.css Solution/Controls/sprk_Spaarke.Controls.CommunicationAttachments/
(cd Solution && powershell -ExecutionPolicy Bypass -File pack.ps1)   # -> Solution/bin/CommunicationAttachmentsSolution_v1.3.7.zip
cd ../../../..
pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -ZipPath src/client/pcf/CommunicationAttachments/Solution/bin/CommunicationAttachmentsSolution_v1.3.7.zip -SolutionUniqueName CommunicationAttachmentsSolution

# --- CommunicationConnections
cd src/client/pcf/CommunicationConnections
cp out/controls/CommunicationConnections/bundle.js out/controls/CommunicationConnections/ControlManifest.xml out/controls/CommunicationConnections/styles.css Solution/Controls/sprk_Spaarke.Controls.CommunicationConnections/
(cd Solution && powershell -ExecutionPolicy Bypass -File pack.ps1)   # -> Solution/bin/CommunicationConnectionsSolution_v1.7.7.zip
cd ../../../..
pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -ZipPath src/client/pcf/CommunicationConnections/Solution/bin/CommunicationConnectionsSolution_v1.7.7.zip -SolutionUniqueName CommunicationConnectionsSolution

# --- CommunicationConversationPanel
cd src/client/pcf/CommunicationConversationPanel
cp out/controls/CommunicationConversationPanel/bundle.js out/controls/CommunicationConversationPanel/ControlManifest.xml out/controls/CommunicationConversationPanel/styles.css Solution/Controls/sprk_Spaarke.Controls.CommunicationConversationPanel/
(cd Solution && powershell -ExecutionPolicy Bypass -File pack.ps1)   # -> Solution/bin/CommunicationConversationPanelSolution_v1.18.9.zip
cd ../../../..
pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -ZipPath src/client/pcf/CommunicationConversationPanel/Solution/bin/CommunicationConversationPanelSolution_v1.18.9.zip -SolutionUniqueName CommunicationConversationPanelSolution

# --- CommunicationMessageActions
cd src/client/pcf/CommunicationMessageActions
cp out/controls/CommunicationMessageActions/bundle.js out/controls/CommunicationMessageActions/ControlManifest.xml out/controls/CommunicationMessageActions/styles.css Solution/Controls/sprk_Spaarke.Controls.CommunicationMessageActions/
(cd Solution && powershell -ExecutionPolicy Bypass -File pack.ps1)   # -> Solution/bin/CommunicationMessageActionsSolution_v1.0.8.zip
cd ../../../..
pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -ZipPath src/client/pcf/CommunicationMessageActions/Solution/bin/CommunicationMessageActionsSolution_v1.0.8.zip -SolutionUniqueName CommunicationMessageActionsSolution

# --- CommunicationTimeline
cd src/client/pcf/CommunicationTimeline
cp out/controls/CommunicationTimeline/bundle.js out/controls/CommunicationTimeline/ControlManifest.xml out/controls/CommunicationTimeline/styles.css Solution/Controls/sprk_Spaarke.Controls.CommunicationTimeline/
(cd Solution && powershell -ExecutionPolicy Bypass -File pack.ps1)   # -> Solution/bin/CommunicationTimelineSolution_v1.0.7.zip
cd ../../../..
pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -ZipPath src/client/pcf/CommunicationTimeline/Solution/bin/CommunicationTimelineSolution_v1.0.7.zip -SolutionUniqueName CommunicationTimelineSolution

# --- CommunicationTimelineRegarding
cd src/client/pcf/CommunicationTimelineRegarding
cp out/controls/CommunicationTimelineRegarding/bundle.js out/controls/CommunicationTimelineRegarding/ControlManifest.xml out/controls/CommunicationTimelineRegarding/styles.css Solution/Controls/sprk_Spaarke.Controls.CommunicationTimelineRegarding/
(cd Solution && powershell -ExecutionPolicy Bypass -File pack.ps1)   # -> Solution/bin/CommunicationTimelineRegardingSolution_v1.0.5.zip
cd ../../../..
pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -ZipPath src/client/pcf/CommunicationTimelineRegarding/Solution/bin/CommunicationTimelineRegardingSolution_v1.0.5.zip -SolutionUniqueName CommunicationTimelineRegardingSolution

# --- DocumentRelationshipViewer
cd src/client/pcf/DocumentRelationshipViewer
cp out/controls/DocumentRelationshipViewer/bundle.js out/controls/DocumentRelationshipViewer/ControlManifest.xml Solution/Controls/sprk_Spaarke.Controls.DocumentRelationshipViewer/
(cd Solution && powershell -ExecutionPolicy Bypass -File pack.ps1)   # -> Solution/bin/SpaarkeDocumentRelationshipViewer_v1.0.40.zip
cd ../../../..
pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -ZipPath src/client/pcf/DocumentRelationshipViewer/Solution/bin/SpaarkeDocumentRelationshipViewer_v1.0.40.zip -SolutionUniqueName SpaarkeDocumentRelationshipViewer

# --- MatterHeader
cd src/client/pcf/MatterHeader
# pack.ps1 copies bundle.js/ControlManifest.xml/styles.css from out/ itself
(cd Solution && powershell -ExecutionPolicy Bypass -File pack.ps1)   # -> Solution/bin/MatterHeaderPcf_v1.0.23.0.zip
cd ../../../..
pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -ZipPath src/client/pcf/MatterHeader/Solution/bin/MatterHeaderPcf_v1.0.23.0.zip -SolutionUniqueName MatterHeaderPcf

# --- RecordHeader
cd src/client/pcf/RecordHeader
# pack.ps1 copies bundle.js/ControlManifest.xml/styles.css from out/ itself
(cd Solution && powershell -ExecutionPolicy Bypass -File pack.ps1)   # -> Solution/bin/RecordHeaderPcf_v1.1.14.0.zip
cd ../../../..
pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -ZipPath src/client/pcf/RecordHeader/Solution/bin/RecordHeaderPcf_v1.1.14.0.zip -SolutionUniqueName RecordHeaderPcf

# --- RegardingResolver
cd src/client/pcf/RegardingResolver
cp out/controls/RegardingResolver/bundle.js out/controls/RegardingResolver/ControlManifest.xml out/controls/RegardingResolver/styles.css Solution/Controls/sprk_Spaarke.Controls.RegardingResolver/
(cd Solution && powershell -ExecutionPolicy Bypass -File pack.ps1)   # -> Solution/bin/RegardingResolverSolution_v1.6.8.zip
cd ../../../..
pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -ZipPath src/client/pcf/RegardingResolver/Solution/bin/RegardingResolverSolution_v1.6.8.zip -SolutionUniqueName RegardingResolverSolution

# --- RelatedDocumentCount
cd src/client/pcf/RelatedDocumentCount
cp out/controls/RelatedDocumentCount/bundle.js out/controls/RelatedDocumentCount/ControlManifest.xml Solution/Controls/sprk_Spaarke.Pcf.RelatedDocumentCount.RelatedDocumentCount/
(cd Solution && powershell -ExecutionPolicy Bypass -File pack.ps1)   # -> Solution/bin/SpaarkeRelatedDocumentCount_v1.21.9.zip
cd ../../../..
pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -ZipPath src/client/pcf/RelatedDocumentCount/Solution/bin/SpaarkeRelatedDocumentCount_v1.21.9.zip -SolutionUniqueName SpaarkeRelatedDocumentCount

# --- ScopeConfigEditor
cd src/client/pcf/ScopeConfigEditor
# pack.ps1 copies bundle.js/ControlManifest.xml/styles.css from out/ itself
(cd Solution && powershell -ExecutionPolicy Bypass -File pack.ps1)   # -> Solution/bin/ScopeConfigEditorSolution_v1.3.1.zip
cd ../../../..
pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -ZipPath src/client/pcf/ScopeConfigEditor/Solution/bin/ScopeConfigEditorSolution_v1.3.1.zip -SolutionUniqueName ScopeConfigEditorSolution

# --- SemanticSearchControl
cd src/client/pcf/SemanticSearchControl
cp out/controls/SemanticSearchControl/bundle.js out/controls/SemanticSearchControl/ControlManifest.xml Solution/Controls/sprk_Sprk.SemanticSearchControl/
(cd Solution && powershell -ExecutionPolicy Bypass -File pack.ps1)   # -> Solution/bin/SpaarkeSemanticSearch_v1.1.95.zip
cd ../../../..
pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -ZipPath src/client/pcf/SemanticSearchControl/Solution/bin/SpaarkeSemanticSearch_v1.1.95.zip -SolutionUniqueName SpaarkeSemanticSearch

# --- SpeDocumentViewer
cd src/client/pcf/SpeDocumentViewer
cp out/controls/control/bundle.js out/controls/control/ControlManifest.xml Solution/Controls/sprk_Spaarke.SpeDocumentViewer/
(cd Solution && powershell -ExecutionPolicy Bypass -File pack.ps1)   # -> Solution/bin/SpaarkeSpeDocumentViewer_v1.0.31.zip
cd ../../../..
pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -ZipPath src/client/pcf/SpeDocumentViewer/Solution/bin/SpaarkeSpeDocumentViewer_v1.0.31.zip -SolutionUniqueName SpaarkeSpeDocumentViewer

# --- TrackingFieldTrio
cd src/client/pcf/TrackingFieldTrio
cp out/controls/bundle.js out/controls/ControlManifest.xml out/controls/styles.css Solution/Controls/sprk_Spaarke.Controls.TrackingFieldTrio/
(cd Solution && powershell -ExecutionPolicy Bypass -File pack.ps1)   # -> Solution/bin/TrackingFieldTrioSolution_v1.0.70.zip
cd ../../../..
pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -ZipPath src/client/pcf/TrackingFieldTrio/Solution/bin/TrackingFieldTrioSolution_v1.0.70.zip -SolutionUniqueName TrackingFieldTrioSolution

# --- UpdateRelatedButton
# HOLD: UpdateRelatedButton has no pack.ps1 (see Escalations); not packable by the standard route

# --- VisualHost
cd src/client/pcf/VisualHost
cp out/controls/control/bundle.js out/controls/control/ControlManifest.xml out/controls/control/styles.css Solution/Controls/sprk_Spaarke.Visuals.VisualHost/
(cd Solution && powershell -ExecutionPolicy Bypass -File pack.ps1)   # -> Solution/bin/VisualHostSolution_v1.4.41.zip
cd ../../../..
pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -ZipPath src/client/pcf/VisualHost/Solution/bin/VisualHostSolution_v1.4.41.zip -SolutionUniqueName VisualHostSolution
```

### Batch C: plain web resources

```
pwsh -File scripts/Deploy-ThemeMenuJs.ps1 -DataverseUrl U
pwsh -File scripts/Deploy-SubgridCommands.ps1 -DataverseUrl U
pwsh -File scripts/Deploy-WebResourceInline.ps1 -DataverseUrl U -WebResourceName sprk_todo_hide_tabnav -FilePath src/client/webresources/js/sprk_todo_hide_tabnav.js -WebResourceType 3
pwsh -File scripts/Deploy-WebResourceInline.ps1 -DataverseUrl U -WebResourceName sprk_event_complete_dialog.html -FilePath src/solutions/EventCommands/dialogs/sprk_event_complete_dialog.html
# sprk_wizard_commands: uploaded by A3; standalone alternative: pwsh -File scripts/Deploy-WizardCommandsJs.ps1 -DataverseUrl U
```

Held: `sprk_event_reassign_dialog.html` and `sprk_event_reschedule_dialog.html` (see section 10).

Suggested order (owner's call): C (small, low risk) -> A3 -> A1 -> A2 -> B. The PCF imports can be taken in any order; each is independent.

### Deploy log (main session fills this in)

| Batch / item | Owner go (quote, time) | Result | Post-deploy check |
|---|---|---|---|
| | | | |

## 10. Escalations and observations

No hard escalation trigger fired: no PCF is over 5 MB, no bundled React, no `build:prod` failure, and no affected component was missing from the code tasks' notes. The items below need the owner or the main session.

1. **office-addins not built** (section 7): the build needs `ADDIN_CLIENT_ID`, `TENANT_ID`, `BFF_API_CLIENT_ID`, `BFF_API_BASE_URL`, supplied by the pipeline. The Outlook add-in bundles the changed `RecipientField` through `send-email-pane`. Decide whether to build and deploy it (Azure SWA, `/office-addins-deploy`) in this release.
2. **external-spa** bundles changed modules and builds, but deploys through a GitHub workflow to Azure Static Web Apps, not to dev Dataverse. Owner decides.
3. **Three eBilling code pages with no deploy route**: `InvoiceReview`, `ApExport` and `RecordProcedures` build, but no deploy script names them and `SpaarkeMaster` has no `sprk_invoicereviewpage`, `sprk_apexport` or `sprk_recordprocedures` web resource (it does have `sprk_invoicefiles`, `sprk_rulereviewpage`, `sprk_emailpage`). Whether they exist on dev is unknown from the repo. A read-only check on dev would settle it; if they exist, use A2 with the dist path from section 4.
4. **UpdateRelatedButton has no `pack.ps1`** (its `Solution/` holds only `solution.xml`, `customizations.xml`, `Content_Types.xml` and `Controls/`; `create-solution.ps1` does not generate one). It builds and the sources are bumped to 1.0.2, but the standard pack step cannot run. Options: pack with the same `ZipFile` logic as another control's `pack.ps1`, or skip this control (its committed `bundle.js` is a 1.1 MB dev-mode build; the production build is 18 KB). Held in Batch B.
5. **EventCommands dialogs**: only `sprk_event_complete_dialog.html` is referenced (by `sprk_event_ribbon_commands.js`). `sprk_event_reassign_dialog.html` and `sprk_event_reschedule_dialog.html` are referenced nowhere in the repo, and none of the three has a SpaarkeMaster copy. Step 7's "copy to SpaarkeMaster" cannot apply to them as written (the folder is an export from dev). Confirm on dev whether the two unreferenced names exist before uploading them.
6. **Stale committed build outputs**: `Solution/Controls/*/bundle.js` and `ControlManifest.xml` in each PCF still hold the previous build (and `SpaarkeMaster/Controls/...` mirrors the same). `VisualHost`'s `pack.ps1` guard refuses to pack until the fresh `out/` files are copied in (expected).
7. **Stale file in UIC `dist/`**: `dist/utils/themeDetection.js` still exists although its source was deleted in task 023 (incremental `tsc` does not remove it). Nothing imports it; `dist/` is not committed. Harmless, but a clean `rm -rf dist` before the final rebuild would remove it.
8. **SpeDocumentViewer `package.json`** still says 1.0.28 (manifest 1.0.31); the deployment guide does not list it as a version location. Left unchanged, as 013 also noted.
9. **SemanticSearchControl** bundle is 1.09 MB (the committed one is 1.09 MB too). The pcf-deploy skill's size table still says about 770 KB. Under the limit; the table is out of date.
10. `package-lock.json` files rewritten by the installs (21 of them across the PCFs, solutions, code pages and `Spaarke.Notifications`) were restored with `git restore`; no lock file is changed.
11. Folders that had no `node_modules` were installed with `npm install --legacy-peer-deps --no-audit --no-fund` (logs next to the build logs in the session scratch folder); no installed files are tracked.

## 11. Build record

| Group | Result |
|---|---|
| Shared libraries | 10 of 10 PASS |
| Code pages (Vite 36, webpack 3) | 39 of 39 PASS |
| PCFs (`build:prod`) | 18 of 18 PASS |
| external-spa | PASS |
| office-addins | NOT BUILT (environment variables) |
| Web resources | 4 JScript mirrors verified equal; 3 dialogs have no mirror |
| Dev writes | none |
