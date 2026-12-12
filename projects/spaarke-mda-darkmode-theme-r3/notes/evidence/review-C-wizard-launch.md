# Review C — Wizard launch paths: record command bar vs Console Quick Start

Date: 2026-11-29. Read-only review of worktree `C:\code_files\spaarke-worktrees\confident-yonath-8d87df` (branch `claude/confident-yonath-8d87df`, HEAD `8cea34ef4a`). Issues: #3360, #3358.
Paths are relative to the repo root. `UIC` = `src/client/shared/Spaarke.UI.Components/src`.
VERIFIED = read in code at the cited line. SUSPECTED = inferred; needs a dev check or platform research.

## 0. Answer in brief

1. The light title bar is the platform's `navigateTo` dialog frame. ADR-050 (amended 2026-10-07) already records that it cannot be themed and that ribbon launches keep it. Nothing in the repo changes that, and no `navigationOptions` field hides it (per the 2026-10-05 research note; re-verify, see §6).
2. The invoice double header is a Spaarke bug with a one-line cause: `CreateInvoiceWizard` forwards `embedded` but never `hideTitle`. Every other wizard passes `hideTitle={embedded}`. VERIFIED.
3. The Console and the code pages mount the **same** shared wizard components and resolve the **same** theme object (`webDarkTheme` via `resolveCodePageTheme`). I found no code that explains two dark palettes for the Event wizard. It needs a 5-minute computed-style capture on dev (§6 Q5).
4. The light scrollbar is a missing `thinScrollbarStyle` on the invoice list **and** on `WizardShell`'s own content scroller, so every embedded wizard has it. VERIFIED.
5. #3358 is real in 6 of the 24 step files (the ones whose header wrapper is a bare `<div>`); the other 18 are saved by a flex-column wrapper. One shared `WizardStepHeader` fixes all.

## 1. Inventory — record-launched wizard commands (hostless ribbon scripts)

All calls are `Xrm.Navigation.navigateTo({ pageType: "webresource", webresourceName, data }, options)`. None uses `pageType: "custom"`, `openForm` or a side pane for a wizard. `position` is unset (platform default = centre) unless stated.

### 1a. `src/client/webresources/js/sprk_wizard_commands.js` (namespace `Spaarke.Commands.Wizards`)

One call site: `openWizardDialog` `:153-175` (`navigateTo` at `:165`), options `DIALOG_OPTIONS` `:15-19` = `target 2, 60% x 70%`, plus `title`.

| Command (function:line) | Entities / ribbons that call it | Web resource -> code page | Title | Size |
|---|---|---|---|---|
| `openCreateMatterWizard` :269 | (no ribbon reference found in `RibbonDiff.xml`; exported) | `sprk_creatematterwizard` -> `src/solutions/CreateMatterWizard` | Create New Matter | 60x70 |
| `openCreateMatterStandalone` :358 | sprk_Matter (grid + form New) | same | Create New Matter | 60x70 |
| `openCreateProjectWizard` :278 | sprk_Matter form | `sprk_createprojectwizard` -> `CreateProjectWizard` | Create New Project | 60x70 |
| `openCreateProjectStandalone` :362 | sprk_Project (grid + form New) | same | Create New Project | 60x70 |
| `openLinkedWizardFromSubGrid` :247 | sprk_Matter / sprk_Project N:N subgrid | matter or project wizard | Create New Matter / Project | 60x70 |
| `openCreateEventWizard` :287 | sprk_Matter form | `sprk_createeventwizard` -> `CreateEventWizard` | Create New Event | 60x70 |
| `openCreateEventStandalone` :366 | sprk_Event (grid + form New) | same | Create New Event | 60x70 |
| `openCreateTodoWizard` :293 | Matter, Project, Event, Invoice, Document, Communication, Contact, Organization, Budget, Analysis, WorkAssignment (`infrastructure/dataverse/ribbon/*/createtodo-button.xml`) | `sprk_createtodowizard` -> `CreateTodoWizard` | Create New To Do | 60x70 |
| `openCreateTodoStandalone` :377 | sprk_Todo New | same | Create New To Do | 60x70 |
| `openCreateWorkAssignmentStandalone` :370 | sprk_WorkAssignment New | `sprk_createworkassignmentwizard` -> `CreateWorkAssignmentWizard` | Assign Work | 60x70 |
| `openCreateReportCardFromForm` :394 | sprk_ReportCard form | `sprk_createreportcardwizard` -> `CreateReportCardWizard` | Create New Report Card | 60x70 |
| `openDocumentUploadWizard` :299 | Matter, Project, Event | `sprk_documentuploadwizard` -> `DocumentUploadWizard` (adds `theme=` param, `:321`) | Upload Documents | 60x70 |
| `openSummarizeFilesWizard` :328 | Matter, Project, Event | `sprk_summarizefileswizard` -> `SummarizeFilesWizard` | Summarize Files | 60x70 |
| `openFindSimilarDialog` :334 | Matter, Project, Event | `sprk_findsimilar` -> `FindSimilarCodePage` | Find Similar Documents | 60x70 |
| `openPlaybookLibrary` / `openPlaybookWithIntent` :340/:347 | Matter, Project, Event | `sprk_playbooklibrary` -> `PlaybookLibrary` | Playbook Library | 60x70 |
| `openNewEmailStandalone` :382 | sprk_Communication New | `sprk_emailpage` -> `EmailPage` | New Email | 70x80 |

### 1b. `src/client/webresources/js/sprk_secure_child_ribbon.js` (`Spaarke.SecureChild.Ribbon.newChild`, subgrid "New <thing>")

`openPage` `:232-238` (`navigateTo` at `:233`), `DIALOG_OPTIONS` `:127` = `target 2, 60x70`; `COMPOSE_OPTIONS` `:129` = 70x80. Deployed copy: `src/dataverse/solutions/SpaarkeMaster/WebResources/sprk_/scripts/secure_child_ribbon.js` (same lines).

| Child table | Web resource | Title (`:103-108`) |
|---|---|---|
| sprk_todo | `sprk_createtodowizard` | Create New To Do |
| sprk_event | `sprk_createeventwizard` | Create New Event |
| **sprk_invoice** | **`sprk_createinvoicewizard`** -> `src/solutions/CreateInvoiceWizard` | **Create New Invoice** |
| sprk_reportcard | `sprk_createreportcardwizard` | Create New Report Card |
| sprk_document | `sprk_documentuploadwizard` (`:399-404`) | Upload Documents |
| sprk_communication | `sprk_emailpage` (`:405-414`) | New Email (70x80) |
| sprk_budget, sprk_kpiassessment | none: BFF create then `openForm` (`:361-367`) | platform form |

### 1c. Other ribbon scripts that open a Spaarke page in the platform dialog (not create wizards, same frame)

| Script:line | Page | Options |
|---|---|---|
| `sprk_analysis_commands.js:179-190` | `sprk_spaarkeai` (the Console as a modal) | target 2, 80x80, no title |
| `sprk_analysis_commands.js:412-428` | `sprk_playbooklibrary` | target 2, position 1, 60x70, no title |
| `sprk_playbook_commands.js:161-177` | Playbook Builder | target 2, position 1, 95x95, no title |
| `sprk_apexport_ribbon.js:225,314` | `sprk_apexport` | `:62` target 2, position 1, 60x70 + title |
| `sprk_apexport_ribbon.js:348` | `sprk_rulereviewpage` | `:67` 90x90 + title |
| `sprk_fieldmapping_push.js:247` | RecordFamily page | `:112` target 2, 70x80 |
| `src/solutions/DocumentUploadWizard/sprk_subgrid_commands.js:~376,524` | `sprk_documentuploadwizard` | target 2, 60x70 |

### 1d. Record-form launches that are NOT ribbon scripts but still use the platform dialog

| Launcher | Page | Options | Note |
|---|---|---|---|
| VisualHost PCF "+" — `src/client/pcf/VisualHost/control/components/VisualHostRoot.tsx:86-90` (key map), `:428-438` | `sprk_createeventwizard`, **`sprk_createinvoicewizard`**, `sprk_createreportcardwizard` | target 2, position 1, 60x70, **no `title`** | See finding F1/F6: this is the likely source of the frame text "Create Invoice" |
| Invoice Review code page — `src/solutions/InvoiceReview/src/main.tsx:40-46` | `sprk_createinvoicewizard` (correction mode) | 60x70, title "Submit corrected invoice" | A code page (React host) launching `navigateTo` |

## 2. How each target page renders inside the platform dialog

The "dialog mode" switch is two props on the shared shell, not a query parameter: `embedded` (no modal envelope) and `hideTitle` (drop the shell's own title bar and close button). `UIC/components/Wizard/WizardShell.tsx:591-606`: when `embedded`, it renders `embeddedRoot` and, at `:596`, `{!hideTitle && (<title bar + close>)}`. Doc: `UIC/components/Wizard/wizardShellTypes.ts:296-303`. There is no URL flag that sets either; each code page hardcodes `embedded={true}` in `main.tsx`.

| Code page (`src/solutions/…/src/main.tsx`) | `embedded` | Inner header suppressed? | Evidence |
|---|---|---|---|
| CreateMatterWizard `:56`, CreateProjectWizard `:41`, CreateEventWizard `:35`, CreateReportCardWizard `:20` | true | Yes | `UIC/components/CreateRecordWizard/CreateRecordWizard.tsx:874` `hideTitle={embedded}` |
| CreateTodoWizard `:76` | true | Yes (via CreateRecordWizard) | `TodoWizardDialog.tsx:345` |
| CreateWorkAssignmentWizard `:45` | true | Yes | `WorkAssignmentWizardDialog.tsx:713` |
| SummarizeFilesWizard `:111` | true | Yes | `SummarizeFilesDialog.tsx:775` |
| DocumentUploadWizard | true | Yes | `src/solutions/DocumentUploadWizard/src/DocumentUploadWizardDialog.tsx:720` |
| WorkspaceLayoutWizard | `!inApp` | Yes | `src/solutions/WorkspaceLayoutWizard/src/App.tsx:961-962` |
| **CreateInvoiceWizard `:17`** | true | **NO — double header** | see below |

### The invoice double header (VERIFIED)

1. `src/solutions/CreateInvoiceWizard/src/main.tsx:14-17` mounts `<CreateInvoiceWizard embedded={true} …>`.
2. `UIC/components/CreateInvoiceWizard/CreateInvoiceWizard.tsx:285-289` renders `<InvoiceSubmissionWizard open embedded={embedded} uiScale title="Create New Invoice" …>` — **no `hideTitle`**. The correction path does the same at `:188-191` (`title="Submit corrected invoice"`).
3. `UIC/components/InvoiceSubmission/InvoiceSubmissionWizard.tsx:280` defaults `hideTitle = false` and passes it through at `:979-984`.
4. `WizardShell.tsx:596` therefore renders its own title bar ("Create New Invoice") and close button under the platform frame's title and close.

`hideTitle` exists on `InvoiceSubmissionWizard` (`:162-166`) and its only user is the external SPA (`src/client/external-spa/src/components/record/actions/SubmitInvoiceAction.tsx:314`). The Dataverse host was never wired.

Rule broken: ADR-050 MUST "render `WizardShell` embedded with `hideTitle` on a page shown under platform chrome (no double header)"; `docs/standards/MODAL-DESIGN-SYSTEM.md:65` single-title-source rule.

Why the frame says "Create Invoice" while the ribbon title is "Create New Invoice": SUSPECTED. The secure-child ribbon passes `title: "Create New Invoice"` (`sprk_secure_child_ribbon.js:106`). The VisualHost "+" passes no title (`VisualHostRoot.tsx:428-433`), and the web resource's display name is "Create Invoice" (`src/dataverse/solutions/SpaarkeMaster/WebResources/sprk_createinvoicewizard.data.xml:5`; `src/solutions/CreateInvoiceWizard/index.html:6`). If the platform falls back to the web resource display name when `title` is absent, the screenshot came from the VisualHost "+" on the record form, not from the subgrid command. Confirm which button was used (§6 Q4).

## 3. Console Quick Start path

- Quick Start dispatch: `src/solutions/SpaarkeAi/src/components/conversation/QuickStartModal.tsx:298-361`; invoice at `:331-335` calls `launchCreateInvoiceWizard({ bffBaseUrl })`.
- Routing seam: `UIC/components/WorkspaceShell/wizardLaunchers.ts:100-117` (`IN_APP_WIZARD_NAMES`), `:160` `registerInAppWizardHost`. With a host mounted the launch goes in-app; without one it falls back to `navigateTo`.
- Host mount: `src/solutions/SpaarkeAi/src/components/shell/ThreePaneShell.tsx:965-971` `<InAppWizardHost … uiScale renderers>`.
- Host render: `UIC/components/Wizard/InAppWizardHost.tsx:312` `common = { open: true, embedded: false, uiScale, … }`; invoice case `:382-390`. Non-embedded `WizardShell` renders inside `SprkModal` (`WizardShell.tsx:624-641`), which owns the single header and close.

Same component in both paths: yes. `InAppWizardHost` imports the same `CreateMatterWizard`, `CreateProjectWizard`, `CreateEventWizard`, `TodoWizardDialog`, `WorkAssignmentWizardDialog`, `SummarizeFilesDialog`, `CreateInvoiceWizard` (`InAppWizardHost.tsx:50-58`) that the code pages import. The only prop difference is `embedded` (false vs true) and `uiScale`.

### Where the hosts diverge

| Aspect | Console (in-app) | Code page (platform dialog) |
|---|---|---|
| Theme source | `src/solutions/SpaarkeAi/src/App.tsx:279` `useState(resolveCodePageTheme)`, listener `:282-285` | `UIC/utils/useWizardPageBootstrap.ts:102,108-110` — same function, same listener |
| Theme object | `webDarkTheme`, passed through `scaleTheme` (`App.tsx:295`, colours untouched: `UIC/components/SprkModal/scaledTheme.ts:17-31`) | `webDarkTheme` (`UIC/utils/themeStorage.ts:338-359`) |
| Provider | one `FluentProvider` (`App.tsx:314`); `SprkModal` adds none | one `FluentProvider` per page (`main.tsx`) |
| Envelope / background | Fluent `DialogSurface` (Fluent paints it) | `embeddedRoot` `colorNeutralBackground1` (`WizardShell.tsx:83`) |
| Header | `SprkModal` header (themed) | platform frame (light) |
| Body scrollbar | `SprkModal` body has inline thin-scrollbar rules (`SprkModal.tsx:169-184`) | none (`WizardShell.tsx:133`) |
| Fluent version in the bundle | 9.73.8 (SpaarkeAi lock) | 9.73.4 (Event, Matter), 9.74.3 (Invoice, Report Card) |
| Exception | — | `DocumentUploadWizard` has its own theme cascade (`src/solutions/DocumentUploadWizard/src/main.tsx`, takes `theme=` from the ribbon's body-luminance check, `sprk_wizard_commands.js:136-148`) |

### Two dark palettes for the Event wizard — NOT explained by code (SUSPECTED causes only)

I searched for brand themes, token overrides and nested providers: `spaarkeDark` (`UIC/theme/brand.ts:39`) has no consumer outside `themeDetection.ts` (light only); no `--color*` CSS-variable overrides exist under `src/solutions` or `src/client/shared`; no nested `FluentProvider` in `Wizard/`, `CreateRecordWizard/`, `CreateEventWizard/` or `SprkModal/`. Both hosts should compute identical `colorNeutralBackground1` and `colorBrandBackground`. Candidates, in the order I would test them:

1. A stale deployed `sprk_createeventwizard` bundle built before a theme change. Check the deployed web resource's modified date against the last build.
2. The two "hosts" seen were not Console vs code page. Event has four launchers (matter form command, Event grid New, secure-child subgrid, VisualHost "+"), all to the same page; the VisualHost "+" adds `themeOption=dark|light` from the PCF's own detection (`VisualHostRoot.tsx:421-426`), which ranks below localStorage in `resolveCodePageTheme`, so it should not differ either.
3. The platform's dark flag altering the iframe content or its backdrop (platform research).
4. Perception: the in-app modal sits on Fluent's dimmed backdrop over a dark Console; the code page sits inside a light frame.

This needs evidence from dev before any change (§6 Q5).

## 4. Decision per launch path

Platform options evaluated (source: `projects/spaarke-ontology-platform-r1/notes/modal-wizard-canonical-approach.md` §2.2, Microsoft Learn fetched 2026-10-05; I did not re-fetch — treat as needing re-verification):

| Option | What it does to the frame | Verdict |
|---|---|---|
| `title: ""` or omitted | Removes the text only; bar, expand and close stay (and an omitted title may fall back to the web resource display name — SUSPECTED) | No |
| `position: 2` (side dialog) | Same bar | No |
| `pageType: "custom"` | Same frame; custom page body ignores the modern theme | No |
| Another `navigationOptions` field | None documented beyond target, width, height, position, title | No |
| `target: 1` (inline full page) | No dialog frame; replaces the main area, loses the record behind it | Possible for standalone "New" from a grid; poor for a create-under-record |
| `Xrm.App.sidePanes.createPane({ hideHeader: true })` | The only documented header switch; a side pane, not a centred modal | Possible; a wizard with a 220px stepper does not fit a pane without a layout change |
| CSS/DOM recolour of the frame from the page (as `sprk_todo_hide_tabnav.js` v1.7.0 does for the To Do form) | Works today; unsupported | ADR-050 MUST NOT. Needs explicit CLAUDE.md §6.5 sign-off; note the repo already carries one precedent |
| In-app `SprkModal` from a React host on the form | No platform frame | Only where a Spaarke React host with the wizard in its bundle exists |

| Launch path | Today | Decision | Why |
|---|---|---|---|
| Console Quick Start, Assistant hand-off, LegalWorkspace inside the Console | In-app `SprkModal` | **Keep** | Already correct; fully themed, one header |
| Ribbon / command-bar and subgrid "New" on a record form (1a, 1b) | `navigateTo` webresource dialog | **Keep `navigateTo`; fix the page side** (F1, F2, F3) and accept the light frame as a documented platform limit, unless the platform research finds the dark flag now reaches dialog chrome | ADR-050 launch rule: hostless scripts keep `navigateTo`; no supported chromeless option |
| Entity grid "New" with no record context (`open…Standalone`) | `navigateTo` dialog | **Keep now.** Candidate for `target: 1` full page only if the owner prefers "no light bar" over "modal over the grid" — owner call | Nothing behind the dialog needs to stay visible, so full page loses little |
| VisualHost PCF "+" (1d) | `navigateTo` dialog, no title | **Keep `navigateTo`, add `title`** (F6). Do not move in-app: the PCF runs platform React 16 and the wizards are React 19 code-page components (`src/client/pcf/CLAUDE.md`) | ADR-050's "PCFs with the component in their bundle" does not apply; VisualHost does not bundle the wizards |
| Invoice Review code page -> correction wizard (1d) | `navigateTo` from a React code page | **Switch to in-app** (`CreateInvoiceWizard embedded={false}` inside the page, or mount `InAppWizardHost`) — when Invoice Review is itself a full page. If Invoice Review is itself inside a platform dialog, keep `navigateTo` (no dialog-in-dialog) and rely on F1 | ADR-050 launch rule (a): a Spaarke React surface opens wizards in-app |
| Console opened as a modal from a record (`sprk_analysis_commands.js:179`), Playbook Library / Builder | `navigateTo` dialog, no title | **Keep**; out of scope here, same light frame | Listed so the theme review counts them |
| Hybrid idea: a small React host on the record form that opens wizards in-app | Not built | **Do not build now.** Record it as the only route to a fully dark record launch; it needs a form-level host (a PCF cannot, React 16) and would be a new surface under CLAUDE.md §11 | Cost of doing nothing = a light title bar, which is cosmetic |

## 5. Findings, ranked by user visibility

**F1 — Invoice wizard shows two headers and two close buttons under the platform frame. VERIFIED.**
- User sees: frame title + close, then "Create New Invoice" + a second close. Same for "Submit corrected invoice" from Invoice Review.
- Evidence: `UIC/components/CreateInvoiceWizard/CreateInvoiceWizard.tsx:285-289` and `:188-191` (no `hideTitle`); `InvoiceSubmissionWizard.tsx:280,982`; `WizardShell.tsx:596`.
- Rule: ADR-050 MUST (embedded + `hideTitle` under platform chrome); `MODAL-DESIGN-SYSTEM.md:65`.
- Fix: pass `hideTitle={embedded}` on both `InvoiceSubmissionWizard` mounts in `CreateInvoiceWizard.tsx` (the pattern at `CreateRecordWizard.tsx:874`). Check the three non-shell states the wizard renders when embedded (the loading spinner `InvoiceSubmissionWizard.tsx:953-958`, the correction error `MessageBar` with its own Close button `CreateInvoiceWizard.tsx:~170-185`) still have a close path: the platform close remains. Add a test beside `InAppWizardHost.invoice.test.tsx` asserting no title bar when `embedded`. Rebuild and redeploy `sprk_createinvoicewizard`.
- Guard (enforcement ladder): make the mistake unrepresentable — have `WizardShell` consumers under `src/solutions/*/src/main.tsx` go through one helper, or add a source-scan test that every `<WizardShell`/`<InvoiceSubmissionWizard` with `embedded={embedded}` also passes `hideTitle`.
- Owner: `@spaarke/ui-components` (CreateInvoiceWizard); ebilling-r1 introduced it.

**F2 — Step title and subtitle run together (#3358). VERIFIED, narrower than the issue says.**
- User sees: "Add file(s)Upload documents…", "Report Card DetailsEnter…".
- Cause confirmed: Fluent `Text` is inline; `as="h2"` does not change `display`. It only shows where the wrapper is a bare `<div>`. Broken (6 files):
  - `UIC/components/CreateRecordWizard/CreateRecordWizard.tsx:707-713` (shared "Add file(s)" step — reaches Matter, Project, Event, To Do, Report Card)
  - `UIC/components/CreateEventWizard/CreateEventStep.tsx:209-213`
  - `UIC/components/CreateReportCardWizard/CreateReportCardStep.tsx:224-228`
  - `UIC/components/CreateTodoWizard/CreateTodoStep.tsx:178-182`
  - `UIC/components/SummarizeFilesWizard/SummarizeFilesDialog.tsx:666-670`
  - `UIC/components/WizardFollowOns/steps/CreateEventFollowOnStep.tsx:84-88`
- Not broken (wrapper is `display:flex; flexDirection:column`, or the subtitle has `block`): `CreateMatterWizard/CreateRecordStep.tsx:568`, `CreateProjectWizard/CreateProjectStep.tsx:451`, `CreateWorkAssignmentWizard/{AddFilesStep,AssignWorkStep,CreateFollowOnEventStep,EnterInfoStep,SelectWorkStep}.tsx`, `DocumentEmailWizard/DocumentEmailWizard.tsx:736,949`, `SummarizeFilesWizard/{SummarizeAnalysisStep,SummaryResultsStep}.tsx`, `WizardFollowOns/FollowOnGrid.tsx`, `WizardFollowOns/steps/{AssignWorkFollowOnStep,SendEmailFollowOnStep}.tsx`, `src/solutions/DocumentUploadWizard/src/components/{AddFilesStep,AssociateToStep,NextStepsStep,SummaryStep}.tsx`, `src/client/shared/Spaarke.AI.Widgets/src/widgets/workspace/CreateAnalysisWizardWidget.tsx:644-648`.
- One shared fix point (feasible): add `WizardStepHeader` (`title`, `subtitle`, optional `titleId`) to `UIC/components/Wizard/`, exported from `Wizard/index.ts`. It renders `<Text as="h2" block size={500} weight="semibold">` + `<Text block size={200}>` with the two token colours, and owns the `stepTitle`/`stepSubtitle` styles that are copied into all 24 files today. Replace the 6 broken sites now (they are the defect); migrate the other 18 in the same PR only if the diff stays mechanical, otherwise leave them and add a lint/source-scan rule: no `styles.stepSubtitle` outside `WizardStepHeader`. One render test: title and subtitle are block-level. Component justification (CLAUDE.md §11): overlaps 24 hand-copied headers; extending `WizardShell` to take the header as step config is the alternative but changes every `renderContent`; cost of doing nothing = the next step file copies the bare-`<div>` variant again.
- Redeploy: every code page that bundles the 6 files (Matter, Project, Event, To Do, Report Card, Work Assignment, Summarize Files wizards; SpaarkeAi; LegalWorkspace).
- Owner: `@spaarke/ui-components`.

**F3 — Light default scrollbar inside dark wizards. VERIFIED.**
- User sees: a light, wide browser scrollbar on the invoice firm/record list and on any wizard step that overflows.
- Evidence (scroll containers with no `thinScrollbarStyle`):
  - `UIC/components/InvoiceSubmission/InvoiceSubmissionWizard.tsx:131-135` `recordList` (`maxHeight 260px; overflowY auto`), used for the firm list `:643` and the record list `:741`
  - `UIC/components/Wizard/WizardShell.tsx:128-138` `contentArea` (`overflowY: auto`) — the step body of **every** wizard in embedded mode
  - `UIC/components/SummarizeFilesWizard/SummaryResultsStep.tsx:45-51` `container`
  - `UIC/components/EmailComposer/subcomponents/RecipientField.tsx:~196-202` (suggestion list; used by the Send Email step)
  - `src/solutions/DocumentUploadWizard/src/components/AddFilesStep.tsx:126-130` `fileListContainer`, `SummaryStep.tsx:96`
  - `src/solutions/WorkspaceLayoutWizard/src/steps/ArrangeStep.tsx:313,333`
  - Also in wizard-adjacent shared code: `UIC/components/OntologyAdmin/RuleWizard/steps/TestStep.tsx:51`, `UIC/components/Playbook/ScopeConfigurator.tsx:73`, `UIC/components/PlaybookLibraryShell/PlaybookLibraryShell.tsx:128`
- Rule: ADR-051 / `.claude/patterns/ui/thin-scrollbar.md` / `src/client/shared/CLAUDE.md` "Scrollable Lists".
- Fix: spread `thinScrollbarDescendantStyle` once into `WizardShell`'s `embeddedRoot` (`WizardShell.tsx:77-84`) and the modal-mode main area — this covers every nested scroller in every wizard, including ones added later — plus `thinScrollbarStyle` on `contentArea` itself. Then the per-file spreads become optional. Note the comment at `WizardShell.tsx:71-73` says the embedded slot class names are "locked"; adding a style changes the generated class, so check what depends on that before editing.
- Drift to fold in: `SprkModal.tsx:169-184` re-declares the scrollbar rules inline instead of spreading `thinScrollbarStyle` (pattern "Do NOT re-declare"). Same values, so no visible defect.
- Also: the wizard pages' `index.html` hides the `#root` scrollbar (`src/solutions/CreateEventWizard/index.html:24-31`), which is fine, but sets no `color-scheme`, so any unstyled scroller uses the light UA scrollbar in dark mode — consistent with what was seen.
- Owner: `@spaarke/ui-components` (Wizard); DocumentUploadWizard and WorkspaceLayoutWizard solutions for their own files.

**F4 — Light platform title bar on every record-launched wizard in dark mode. VERIFIED as platform chrome; no in-repo fix.**
- User sees: white/grey bar with title, expand and close above a dark wizard.
- Evidence: all launches in §1 use `navigateTo(webresource, { target: 2 })`; ADR-050 MUST (launch rule) states the chrome is "light-only and not themeable"; root-cause evidence table in `modal-wizard-canonical-approach.md` §2.1.
- Rule: none broken. ADR-050 forbids CSS/DOM injection into the frame.
- Fix: none supported today (§4). Decide with the platform research result: (a) accept and document; (b) owner signs a §6.5 exception to recolour the frame the way `sprk_todo_hide_tabnav.js` already does for the To Do form — one shared helper called by the wizard pages, theme-gated, bounded passes; (c) `target: 1` for the context-free "New" launches.
- Owner: theme-system review (`spaarke-mda-darkmode-theme-r2` follow-on).

**F5 — Event wizard dark palette differs between two hosts. SUSPECTED; cause not found in code.**
- Evidence: §3 — both hosts resolve `webDarkTheme` through the same function; no overrides found.
- Fix: none until §6 Q5 is answered. If it turns out to be a stale bundle, the fix is a redeploy; if Fluent lock drift (9.73.4 / 9.73.8 / 9.74.3 across pages), pin one version in the wizard pages.
- Owner: theme-system review.

**F6 — VisualHost "+" opens the wizard dialog with no `title`. VERIFIED (code); effect on the frame text SUSPECTED.**
- Evidence: `src/client/pcf/VisualHost/control/components/VisualHostRoot.tsx:428-433`; display name "Create Invoice" in `sprk_createinvoicewizard.data.xml:5`.
- User sees: a frame title that differs from the same wizard opened from the subgrid command ("Create Invoice" vs "Create New Invoice").
- Fix: pass the same titles the ribbon scripts use (one map next to `WIZARD_KEY_TO_PAGE`, `:86-90`). Align the web resource display names with those titles too.
- Owner: VisualHost PCF.

**F7 — Invoice Review opens the correction wizard through `navigateTo` although it is a React code page. VERIFIED.**
- Evidence: `src/solutions/InvoiceReview/src/main.tsx:40-46`.
- Rule: ADR-050 launch rule (in-app from a Spaarke React surface).
- Fix: see §4 row; depends on how Invoice Review itself is hosted.
- Owner: ebilling-r1.

**F8 — Three copies of dialog options and titles in unbundled ribbon JS. VERIFIED; low visibility.**
- Evidence: `sprk_wizard_commands.js:15-25` (`SMALL_DIALOG_OPTIONS` is identical to `DIALOG_OPTIONS`), `sprk_secure_child_ribbon.js:127`, `sprk_apexport_ribbon.js:62`; titles duplicated at `sprk_wizard_commands.js:214-215,275-406` and `sprk_secure_child_ribbon.js:103-108`. `position` is set in some (`sprk_apexport_ribbon.js:62`, VisualHost) and not others.
- Fix: none required for #3360; note for the theme review so any frame-level change lands in one place (a shared `Spaarke.Dialog.open(page, data, title, size)` web resource loaded by all three).

## 6. Open questions for platform research (do not rely on my memory for these)

1. Does `Xrm.Navigation.navigateTo` have any current option, documented or preview, that hides or themes the dialog title bar for `pageType: "webresource"` or `"custom"`? The 2026-10-05 fetch said five fields only (target, width, height, position, title). Re-check the reference page date.
2. Does the model-driven dark mode (`flags=themeOption=darkmode`, or any GA dark mode since 2026-09) now reach the `navigateTo` web-resource dialog chrome? The 2026-10 note says no; its own open item says main-form dialogs and alert dialogs were never checked.
3. When `title` is omitted, what does the frame show — the web resource display name, the page `<title>`, or nothing? (F6 depends on it.)
4. Which button produced the invoice screenshot: the subgrid "New Invoice" (title "Create New Invoice") or the VisualHost "+" (no title)? Owner or DevTools.
5. Event wizard palettes: on dev in dark mode, open the Event wizard from (a) the Console and (b) a matter's command bar, and in each run `getComputedStyle(document.querySelector('.fui-FluentProvider')).getPropertyValue('--colorNeutralBackground1')` and `'--colorBrandBackground'` (in (b) select the dialog iframe's context first). Equal values = perception or backdrop; different = a stale bundle or a provider difference. Also record each web resource's modified date.
6. Is `Xrm.App.sidePanes.createPane({ hideHeader: true })` still the only documented chromeless host, and can a side pane be wide enough (`width` max) for a stepper wizard?
7. Is `navigateTo` `target: 1` to a web resource from a ribbon command a supported way to return to the originating record afterwards (`history.back` / `navigateTo` the record), for the context-free "New" launches?
8. Does Escape close a `navigateTo` web-resource dialog regardless of the page (bypassing the wizard's explicit-dismiss rule)? Carried over from the 2026-10 note, still open.

## 7. Things I did not check

- The deployed dev web resources (versions, dates); nothing here was run against Dataverse.
- Every entity's `RibbonDiff.xml` button label; the entity column in §1a comes from a `FunctionName` grep over `src/dataverse/solutions/SpaarkeMaster/Entities/*/RibbonDiff.xml` and `infrastructure/dataverse/ribbon/`.
- `EmailPage`, `PlaybookLibrary`, `FindSimilarCodePage`, `ApExport`, `RuleReview`, `RecordFamily` for inner headers beyond a grep (no `WizardShell` title bar found; `RecordFamily` is explicitly `embedded`).
- Microsoft Learn was not re-fetched; platform statements are from the repo's 2026-10-05 note and ADR-050.
