# Task 060 — form-level wizard host (FR-20)

Implemented 2026-12-08 on `work/spaarke-mda-darkmode-theme-r3`: f7b0a4de2e (shared library + tests), cf3e6a8636 (FormWizardHost PCF). Not deployed (PCF import and form placement are task 065, each behind the owner's go). Task not closed here; the main session closes it after review.

## Step 1 — spike A inputs

- Verdict: **PASS** (`notes/spikes/spike-a-form-host.md`, 2026-12-03).
- Host chosen: **a new dedicated PCF, `Spaarke.Wizards.FormWizardHost`** (`src/client/pcf/FormWizardHost/`). The spike left "dedicated control or folded into MatterHeader" open. MatterHeader was retired (#3095); its successor RecordHeader is bound by its own spec to "no BFF, no `@spaarke/auth`" (NFR-05/06 of that project, `RecordHeader/control/index.ts` header), and the in-app wizards need `@spaarke/auth`. A dedicated control also goes on any table's main form (FR-20 covers Matter, Project, Event and other forms), keeps the 1.3 MB wizard bundle out of the header, and versions/deploys on its own.
- Hand-off (answer 1): the host publishes its opener on its own window, the top window; the ribbon script reads `window.top.__sprkInAppWizardOpener`. No form OnLoad registration.
- Bundle baseline (answer 3): spike V1 host 1,321,621 B.

## Acceptance criteria and evidence

| # | Criterion | Result | Evidence |
|---|---|---|---|
| 1 | Published opener opens a supported wizard in SprkModal, `dismiss="explicit"`, host uiScale; promise resolves on close | Pass | `InAppWizardHost.formHost.test.tsx` "opens the real Report Card wizard in one SprkModal …": one `.fui-DialogSurface`, `wizard` size scaled by 1.5 (`min(74vh, 1140px)`), Escape keeps it open, Cancel → `closed`. `wizardLaunchers.handOff.test.ts` "resolves closed only when it closes". |
| 2 | `sprk_createreportcardwizard` opens in-app | Pass | Same Report Card test (real `CreateReportCardWizard`); hand-off test "opens sprk_createreportcardwizard". |
| 3 | Negative: no host / after unmount → opener absent, launchers use navigateTo | Pass | Hand-off tests "unpublish removes the opener", "not-handled while no host is registered"; formHost "after the host unmounts … not-handled". PCF unmount runs the unpublish cleanup (`FormWizardHostRoot.tsx` effect 1). Existing `InAppWizardHost.invoice.test.tsx` "with no host mounted the launcher keeps the navigateTo dialog" still passes. |
| 4 | Negative: unknown name, or supported name with no renderer → not-handled, not swallowed | Pass | Hand-off tests (outside `InAppWizardName`, empty name, `sprk_documentuploadwizard` with no renderer, non-string data). |
| 5 | Negative: second launch while open → opens nothing, reports busy | Pass | Hand-off test "reports busy"; formHost "a second launch … reports busy and keeps the open wizard". |
| 6 | Authorization | Pass (code + spike Q4) | Wizards get the `authenticatedFetch` prop from `@spaarke/auth` (`FormWizardHostRoot.tsx`); auth is the code pages' own bootstrap (`ensureAuthFromRuntimeConfig` = `resolveRuntimeConfig` → `initAuth`). The opener has only `version` and `open` (hand-off test pins `Object.keys`), the launch data carries no token. A failed BFF call rejects inside the wizard's own error handling (same path as the Console and the code pages); a failed auth bootstrap leaves no host registered, so the launch reports `not-handled` and the code page opens with `navigateTo` (no unhandled error: the bootstrap promise is caught). Live BFF auth through the host: spike Q4. Not unit-tested further (ADR-038 scope). |
| 7 | Lookup pane above the hosted wizard; values intact; Escape/backdrop do not close | Pass (unit); live check is task 065 | formHost tests: while a tracked lookup (`navigationService.openLookup`, `emailComposeHandlers.onLookupRecipients`) is pending, no backdrop takes pointer input and the surface is `inert` (the existing `yieldToSidePane` behaviour: non-modal, layered under the pane); after it settles (also on failure) the modal blocks again and a typed value is unchanged; Escape during the lookup does not close. Spike A showed backdrop pointer-events off is sufficient on dev. |
| 8 | Negative: Console unchanged | Pass | formHost "framed (the Console code page) … leaves the modal blocking"; `SidePaneYieldContext` default `false`; all existing SprkModal / InAppWizardHost / WizardShell suites pass (counts below). |
| 9 | Create Event from a Matter form → Matter pre-linked as the code page does | Pass (unit) | formHost "a Create Event launch from a Matter form passes that Matter, locked": `{ entityType: 'sprk_matter', recordId: <lower-case, no braces>, recordName }`, `lockAssociation: true` — the `useWizardPageBootstrap` rule. Negative: no record → nothing passed. |
| 10 | build:prod, no bundled React, < 5 MB, size recorded | Pass | See "Build and test results": 1,355,083 B; React, ReactDOM and Fluent resolve to the platform externals. |
| 11 | No hex/rgb/named colours; PCF imports shared library via `dist/` only | Pass | No colour literal in any changed file; `themeGuards.test.ts` passes. PCF imports: `@spaarke/ui-components/dist/pcf-safe`, `dist/components/Wizard/InAppWizardHost`, `dist/components/WorkspaceShell/wizardLaunchers`, `dist/hooks/useUiScale`, `dist/utils/fetchTypes`. |
| 12 | Tests cover the contract and named edge cases; all pass | Pass | 21 new tests (12 hand-off, 9 host); all 21 failed against the original sources (copied back, run, restored) and pass now. |

## Build and test results (2026-12-08)

- **`npm run build:prod`** (`src/client/pcf/FormWizardHost`, fresh `npm install --legacy-peer-deps`, UIC dist refreshed by `prebuild:prod`): Succeeded (pcf-scripts ESLint + webpack, 3 size-advisory warnings only).
  - `out/controls/control/bundle.js` = **1,355,083 B** (1.29 MiB), against spike V1 at 1,321,621 B (+33,462 B: the Report Card wizard, pre-link and the yield code) and the 5 MB limit.
  - React is not bundled: `Reactv16`, `ReactDOMv16` and `FluentUIReactv940` are the externals. The only React code in the bundle is the ~0.5 KB React 16 `jsx-runtime` shim, which reads the external React's `ReactCurrentOwner`. There is no `react.transitional.element` (React 19) and no `react-dom/client`. Both `createRoot` hits are tabster's. No pdfjs or mammoth.
- **PCF type-check**: `npx tsc --noEmit -p tsconfig.json` exit 0.
- **UIC type-check**: `npx tsc --noEmit` exit 0 (before commit f7b0a4de2e).
- **New tests**: 21, all failed against the original sources and all pass now.
  - Before: 21 failed in 2 suites, with the original `wizardLaunchers.ts`, `InAppWizardHost.tsx`, `SprkModal.tsx` and `sidePaneLayering.ts` copied back.
  - After: 21 passed.
- **UIC suites touched** (Wizard, SprkModal, WorkspaceShell, CreateReportCardWizard, CreateEventWizard, `__tests__/themeGuards.test.ts`): 66 suites / 848 tests, 847 passed, 1 failed.
  - The failure is in `SprkModal/__tests__/focusReturnGaps.test.tsx`. That suite took 201 s under the parallel run, and it passes on its own (17/17).
  - The first broad run also failed `InAppWizardHost.invoice` under load; it passed in isolation (22/22) and in this re-run.
  - I read these as timing failures under machine load, not a regression, but did not prove it with a baseline run under the same load. The main session should re-run `focusReturnGaps` in the gate.

## New surface — justification (root CLAUDE.md §11)

**`publishInAppWizardOpener` / `IN_APP_WIZARD_OPENER_GLOBAL` / `IPublishedInAppWizardOpener` / `InAppWizardOpenStatus` (wizardLaunchers.ts)**
1. Existing: `registerInAppWizardHost`, `tryOpenInApp`, `canOpenInApp` (module-level, same bundle only); reuse-scan capability 5: nothing publishes a function for ribbon scripts.
2. Extension: it is an extension of the seam — `open` routes through `tryOpenInApp` and adds no second registry or launcher list.
3. Cost of doing nothing: a ribbon script (another bundle, another script instance) cannot reach the host, so every record launch stays in the light `navigateTo` frame (D1, spike A Q1).

**`SidePaneYieldContext` (SprkModal/sidePaneLayering.ts)**
1. Existing: `SprkModal`'s `yieldToSidePane` prop and `useSidePaneLayering` (SendEmailDialog, AccessGrantModal, DocumentEmailWizard use it).
2. Extension: the context only feeds that same prop; the layering stays in one place. The alternative — a `yieldToSidePane` prop on every wizard (8 components) — widens nine files instead of one.
3. Cost of doing nothing: on a form the lookup pane opens under the dialog backdrop and cannot be used (spike A Q5); Assigned To and every email recipient pick fail.

**`uiScale` prop on `CreateReportCardWizard`** (pass-through to `CreateRecordWizard`, which already has it)
1. Existing: every other in-app wizard takes `uiScale`.
2. Extension: yes, a pass-through only.
3. Cost of doing nothing: the Report Card modal ignores the user's display size, failing ADR-050 "forwards uiScale" for this wizard.

**FormWizardHost PCF (new control)**
1. Existing: `InAppWizardHost` (mounted as is); RecordHeader (on Matter forms, but no auth by its spec); the spike host (throwaway).
2. Extension: RecordHeader cannot carry `@spaarke/auth` without breaking its spec; MatterHeader is retired. The control holds no wizard logic: theme, auth bootstrap, the opener claim, and the shared host.
3. Cost of doing nothing: no form-level host, so FR-20 has nothing for the ribbon scripts to hand launches to.

## Design notes

- **Single instance (step 4).** `publishInAppWizardOpener` is first-wins per window. The PCF mounts `InAppWizardHost` only when its publish succeeded, so a second instance of the control (or a second host bundle) on the page stays idle and never replaces the first registration. Limit: if the first instance is destroyed while a second stays, the second does not take over until the form reloads.
- **Auth bootstrap** is `ensureAuthFromRuntimeConfig` (`@spaarke/auth`), the same `resolveRuntimeConfig` → `initAuth` the wizard code pages run (`useWizardPageBootstrap`), instead of the spike's copied `authInit.ts` — one fewer copy, and the in-app wizards authenticate exactly as the code pages they replace.
- **Side-pane yield only in the top window** (`!isFramedWindow(window)`): in a framed host the pane opens in the parent page above the frame, so tracking there would only dim the Console's modal for nothing.
- **Pre-link parity:** the host parses the launch data as the code page does (`parseDataParams('?data=' + encodeURIComponent(data))`) and applies each page's own rule: Event, Report Card, Invoice (any record, locked); Matter (`sprk_project` only) and Project (`sprk_matter` only) through `launchAssociationFromParams`; To Do `initialRegarding` (not locked). Work Assignment and Summarize Files take none, as their pages.
- **Version footer:** the control renders no UI (UI test "Host renders nothing until a launch"), so the version is on the provider element as `data-sprk-control-version` instead of a visible footer (deviation from `src/client/pcf/CLAUDE.md` "Version footer (MANDATORY)").

## Deviations from the POML

- **ADR-038 constraint vs steps 4.1/4.2:** the constraint limits new tests to the hand-off and Report Card; steps 4.1 and 4.2 (owner-scoped later) each ask for a test. Both were added (side-pane yield: 4 cases incl. the Console negative; pre-link: 2 cases).
- **`CreateReportCardWizard.tsx` changed** (not in the POML's file list): a `uiScale` pass-through, needed for criterion 1/ADR-050 on the Report Card branch.
- **No Document Upload renderer.** The brief says spike A proved Document Upload fit; the spike note does not (Q2 ran Create Event's own file step, not `DocumentUploadWizard`, and the V1 host had no renderers). `DocumentUploadWizardDialog` lives in a code-page solution and imports `@spaarke/ui-components/components/...` source-style paths, which a PCF build cannot resolve without new webpack aliases and type paths — a design decision this task does not answer. Without a renderer, `sprk_documentuploadwizard` reports `not-handled` and keeps opening with `navigateTo` (unchanged behaviour, nothing dropped silently). **Open for the main session / owner:** add the renderer (alias `@spaarke/ui-components/components|utils/*` → `dist/*` in the PCF, then a React 16/17 check of the upload wizard) or keep Document Upload on `navigateTo` for FR-20.

## Proposed ADR-006 revision 2.4 text (for task 062)

> **2.4 — Form-level wizard host (spaarke-mda-darkmode-theme-r3, ADR Tensions row 1, Path B).** A model-driven main form may carry ONE form-level host PCF (`Spaarke.Wizards.FormWizardHost`) that mounts the shared `InAppWizardHost` and renders nothing until a launch. The host publishes one opener on its own window (the top window): `window.__sprkInAppWizardOpener = { version: 1, open(name, data) }` (`publishInAppWizardOpener`). Ribbon scripts and VisualHost may call `window.top.__sprkInAppWizardOpener.open(webresourceName, data)` before their `navigateTo` call, with the same `data` string; `open` resolves `'closed'` (refresh as after the dialog), `'busy'` (do nothing) or `'not-handled'` (call `navigateTo` exactly as before). This is the only addition to the "invocation only" rule: scripts pass no token, touch no DOM, and keep `navigateTo` as the fallback; the wizard code pages stay deployable for it. The hand-off is same-origin and undocumented platform behaviour (observed on spaarkedev1, 2026-12-03), hence the mandatory fallback. No other form UI, wizard logic or launcher list may live in the host.

## Rebuild list (import graph, step 6) — for task 065

Changed shared modules: `wizardLaunchers.ts`, `InAppWizardHost.tsx`, `SprkModal.tsx`, `sidePaneLayering.ts`, `CreateReportCardWizard.tsx`.

- **Behaviour change, must rebuild:**
  - `src/client/pcf/FormWizardHost` (new).
  - `src/solutions/SpaarkeAi` (mounts `InAppWizardHost`: Report Card is now a default in-app name — no Console caller launches it today — plus the pre-link and yield code, inert in the Console).
- **Bundle the changed modules, no behaviour change (rebuild when convenient, before the next release):**
  - Code pages importing `wizardLaunchers` / `InAppWizardHost`: `LegalWorkspace`, `SmartTodo`, `CreateTodoWizard`, `CreateInvoiceWizard`.
  - `CreateReportCardWizard` code page (new optional `uiScale` prop, unused there).
  - Everything that bundles `SprkModal` (new context read, default `false`): code pages `AllDocuments, ApExport, CalendarSidePane, CommunicationReconciliation, DailyBriefing, DocumentUploadWizard, EmailPage, EventDetailSidePane, EventsPage, FindSimilarCodePage, InvoiceFiles, InvoiceReview, NavigatorPane, RecordDecisions, RecordProcedures, Reporting, RuleReview, SpeAdminApp, SummarizeFilesWizard, WorkspaceLayoutWizard, sprk_communicationconversationpage, sprk_communicationspage, sprk_invoicespage, sprk_kpiassessmentspage`, the wizard code pages, `external-spa`, and the PCFs `CommunicationActions, CommunicationAttachments, CommunicationConnections, CommunicationConversationPanel, CommunicationMessageActions, CommunicationTimeline, CommunicationTimelineRegarding, DocumentRelationshipViewer, RegardingResolver, RelatedDocumentCount, ScopeConfigEditor, SemanticSearchControl, SpeDocumentViewer, TrackingFieldTrio, UpdateRelatedButton, VisualHost` (and RecordHeader if it bundles SprkModal). Re-derive at deploy time (NFR-07).

## Found in passing (for task 061 and follow-ups)

- **Invoice correction launch:** `CreateInvoiceWizard/main.tsx` passes `correctionInvoiceId` from the launch data; the in-app Invoice branch does not (out of this task's allowed changes). If task 061 ever routes a launch carrying `correctionInvoiceId` through the opener, it would open the new-invoice wizard instead of the correction. Failure scenario: "Submit corrected invoice" routed in-app → a second invoice instead of a corrected one. Today only Invoice Review launches it, with its own `navigateTo`, so nothing is wrong yet; 061 must keep that launch on `navigateTo` or extend the branch.
- **Ribbon-side work is task 061:** `sprk_wizard_commands.js` / `sprk_secure_child_ribbon.js` / VisualHost still call `navigateTo` only; they must read `window.top.__sprkInAppWizardOpener` and handle the three statuses (refresh the form/grid after `closed`).
- Spike A minor: the email template menu opened partly above the viewport (top −36 px) in the in-app host. Not addressed here.
