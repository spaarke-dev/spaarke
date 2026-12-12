# Task 012 - Canonical thin scrollbars (notes)

Status: implemented, uncommitted. Rework: none task 012

## What changed (ten files, spreads only)

| File | Slot | Spread |
|---|---|---|
| UIC `Wizard/WizardShell.tsx` | `embeddedRoot` | `thinScrollbarDescendantStyle` |
| UIC `Wizard/WizardShell.tsx` | `contentArea` | `thinScrollbarStyle` |
| UIC `SprkModal/SprkModal.tsx` | `body` | `thinScrollbarStyle` replaces the hand-rolled 10 px rules; `scrollbarGutter: 'stable'` kept |
| UIC `SummarizeFilesWizard/SummaryResultsStep.tsx` | `container` | `thinScrollbarStyle` |
| UIC `EmailComposer/subcomponents/RecipientField.tsx` | `resultsList` | `thinScrollbarStyle` |
| UIC `SprkModal/presets/PreviewModal.tsx` | `previewMeta` | `thinScrollbarStyle` |
| UIC `DataGrid/columnHeader/ColumnFilterHeader.tsx` | `optionsList` | `thinScrollbarStyle` |
| UIC `DataGrid/columnHeader/ColumnHeaderMenu.tsx` | `optionsList` | `thinScrollbarStyle` |
| UIC `DataGrid/HeaderCellContent.tsx` | `oobOptionList` | `thinScrollbarStyle` |
| DocumentUploadWizard `AddFilesStep.tsx` | `fileListContainer` | `thinScrollbarStyle` (deep import `@spaarke/ui-components/theme/scrollbar`) |
| DocumentUploadWizard `SummaryStep.tsx` | `root` | `thinScrollbarStyle` (deep import) |

Grep of the ten files for `scrollbarWidth|scrollbarColor|::-webkit-scrollbar`: no matches.

## Snapshot (AP-9)

`Wizard/__tests__/__snapshots__/WizardShell.characterization.test.tsx.snap` (2 snapshots) updated: the diff is
class-name hashes only (the generated `___...` hash plus extra atomic classes from the spread). No markup, text or
attribute changed. Outside the ten-file list, but allowed by the acceptance criteria as a hash-only snapshot.

## Visible change in SprkModal

The body thumb goes from 10 px circular inset to the canonical 8 px / `borderRadiusMedium` thumb (intended; gutter unchanged).

## Verification environment

This worktree has no `node_modules` and `npm install` was off limits in the wave. Jest and tsc were run through a
temporary config in the session scratchpad that points at another checkout's `node_modules`. The main session should
re-run the real `npm run build` + `npx jest` in UIC and `npm run build` in DocumentUploadWizard.

## Bundling consumers for the task 045 rebuild list

- `SprkModal.tsx`: every modal built on SprkModal, every wizard (via WizardShell modal mode), and
  CommunicationConversationPanel (SprkModal is exported from `pcf-safe.ts`).
- `WizardShell.tsx`: every wizard Code Page and the Console bundle (LegalWorkspace ships inside it).
- `DataGrid/*` header files: every DataGrid host (grid Code Pages, Console, Matter Management grids).
- `RecipientField.tsx`: EmailComposer consumers (Email widget / composer pages).
- `SummaryResultsStep.tsx`: Summarize Files wizard host.
- `PreviewModal.tsx`: PreviewModal / BrowseModal consumers.
- DocumentUploadWizard `AddFilesStep` / `SummaryStep`: DocumentUploadWizard Code Page only.

## Out-of-scope observations

- Other UIC `overflow: auto|scroll` slots not in FR-07 remain without the spread; task 050's baseline lists them.
