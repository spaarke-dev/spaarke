# DEF-074 (#3367): Invoice Review layout — command bar, record header, grid, indicator column

Status: design only (2026-11-29, Opus design pass from owner feedback on checklist AA). Nothing built, deployed or browser-checked. Owner decisions D1-D3 at the end.

## A. Command bar and header

### Command bar: what exists

| Component | Text labels | Primary | Disabled | Fit |
|---|---|---|---|---|
| `RecordCommandBar` (`RecordCommandBar/RecordCommandBar.tsx:74`) | No: bar buttons are icon-only `HeaderToolbar` slots (:162-167, :186); `label` only in overflow (`types.ts:26-31`) | No | No, on purpose ("hide, don't disable", owner 2026-11-08, `types.ts:5-8`) | Right model, wrong look |
| `HeaderToolbar` (`HeaderToolbar.tsx:134`) | No (:181-190), right-aligned by a spacer (:149-151) | No | Yes | Building block |
| `DataGridCommandBar` (`DataGrid/commandBar/CommandBar.tsx:404`) | Yes (:554-575) | No (:557-560) | Yes | Tied to the grid (`config`, `entityName`, `records`, … :149-175), fixed `aria-label="Grid actions"` (:629) |
| PageChrome / PaneHeader / ConsoleKit | — | — | — | Its CommandBar was deleted (`PageChrome/index.ts:7-10`); the others are pane/status bars |

**Recommendation: extend `RecordCommandBar` (root §11), additive only** (the external SPA's icon bar is unchanged):
- `variant?: 'icon' | 'labelled'` (default `'icon'`). Labelled = a Fluent v9 `Toolbar` of `ToolbarButton`s with icon + text, left-aligned like the MDA form command bar; same overflow menu and focus code (:84-160).
- `disabled?: boolean` per action, for passing states only (save in flight, firm not yet set), never for access (access still hides). **Reverses the 2026-11-08 "no disabled" note → owner decision D1.**
- `testId?: string` per action, so the ~125 test references (`decide-invoice`, `accept-clean`, `bulk-accept`, …) are kept.
- No primary button (the MDA form bar has none; `DataGridCommandBar` takes the same line). "Decide invoice…" goes first. A blue primary is owner decision D2 (`appearance?: 'primary'`, labelled variant only).
- New `RECORD_ACTION_ICONS` entries (`recordActionIcons.ts:35`, reviewed change): `decide`, `accept`, `disallow`, `add`, `clearSelection`; reuse `edit`, `submitInvoice`, `refresh`.

### Header: what exists
No shared component draws the MDA *form* header (title left, value-over-label fields right). `RecordHeaderShell` (`RecordHeader/RecordHeaderShell.tsx:192-226`) is a form-section card: 14px `h2` title (`HeaderToolbar.tsx:51-69`), `FieldGrid` (`FieldGrid.tsx:93-101`) of label-above-value fields (`fields/TextField.tsx:9-12`). It takes in-memory values (ADR-012-clean) but does not match the requested look.

**Recommendation: add `RecordFormHeader`** in `components/RecordHeader/` (RecordHeader barrel). Props: `title`, `titleTestId`, `status?: {label, tone}` (via `StatusBadge`), `subtitle?`, `fields: {id, label, value: ReactNode}[]` as value-over-label pairs with dividers, `children` (rows under the title). Fields wrap under the title when narrow. Props only, Fluent tokens only, React 16/17-safe.
- §11 *Existing:* `RecordHeaderShell` (section card for the PCF header / R2 configurable header); a second layout inside it would make it two components. *Cost of doing nothing:* the page keeps a local header (`InvoiceReviewPage.tsx:968-1012`) that drifts from the MDA look.

### Invoice header content
- Left: `{firm} · Invoice {n}` (keeps `review-title`), status badge, tracking number as subtitle; `SetFirmField` and Awaiting approvers under the title; `firmFault` moves to the banners.
- Right: Matter/Project link (keeps `core-link`), Period, Invoice date.
- Totals strip unchanged.

**Page order:** command bar → record header → banners → totals → main area. The footer (:1134-1160) goes; the "Saving…" spinner moves to the end of the command bar; the progress caption is dropped (the count cards show it; `submitCorrectedInvoice.test.tsx` checks `progress`, so it changes).

**Commands, in order:** Decide invoice… / View decision · Accept all clean lines (n) · Correct an invoice value… · Add line… · Submit corrected invoice…. With ticked lines: Accept selected (n)… · Disallow selected (n)… · Clear selection (today's swap at :1135). All visible by default; some may go to overflow after a width check.

**Slot change (hooks stay legal):** the page builds `pageActions`; the `invoiceActions` slot becomes `commandBar?: (ctx & { pageActions }) => ReactNode`; without it the page draws `<RecordCommandBar variant="labelled" actions={pageActions}/>`. `InvoiceReviewWithDecisions` fills the slot with a `DecisionCommandBar` calling new hooks `useDecideInvoiceCommand(review, canWrite, reload)` and `useSubmitCorrectedInvoiceCommand(…)` (each `{action, dialog}`; bodies of today's `DecideInvoiceAction.tsx:74-131` and `SubmitCorrectedInvoiceAction.tsx`, keeping `useApprovalSync` and `useReportDirty`, so the task 195 dirty check is unchanged), rendering the dialogs plus one bar of `[...decisionActions, ...pageActions]`.

## B. Grid: can the shared DataGrid host the lines?

It needs a `sprk_gridconfiguration` (`configId` required, `DataGrid.tsx:136`; even with `rowSource` it loads config + entity metadata via `IDataverseClient`, :240-241, :1086-1119, error banner without them :1906); columns are logical names (`configResolution.ts:57-74`), so the nested BFF read model would be flattened and the indicator column would be an invented attribute. Custom cells work (`overrides.columnRenderers`, `configResolution.ts:43-45`, `DataGrid.tsx:1603-1606`).

It lacks: controlled/readable selection, a decidable-rows rule, clearing ticks after a bulk action (:1392, :1859-1863); a row-click callback and a controlled highlighted row (only the primary-name link to `onRecordOpen`, :1578-1599); filters with `rowSource` (:1280, :240-245; sort works :1527-1545); and it brings its own header card and "Rows: n" footer (:1971-2015, :2158-2164) that would duplicate the new command bar.

**Verdict: not feasible now** (four or five grid extensions plus a Dataverse config record). **Plan:** keep the local Fluent `DataGrid` and add sort + filter with the shared, exported `HeaderCellContent` (`DataGrid/index.ts:86-87`, barrel `components/index.ts:179`; no Dataverse context; standard column menu A→Z, Z→A, Filter by text/option set/date range/yes-no, `ChipState`, `HeaderCellContent.tsx:121-155`). Local work: comparators, the filter predicate (`reviewModel.ts`), a controlled `sortState` copying `DataGrid.tsx:1527-1545` / :2075-2078. **Follow-up to file:** "DataGrid `rowSource` with inline column definitions (no configId)" against the DataGrid framework.

Filters: Date (range); Timekeeper, Narrative (text); Indicators (option set: Low confidence, Not on roster, AI observation, Added by reviewer); Findings (Critical, Warning, Info, None); Hours, Amount, Approved, Status (sort only; the count cards filter status and combine with column filters).

## C. One indicator column

New pure `lineIndicators(line): LineIndicator[]` in `reviewModel.ts`, priority order:

| # | Source | Icon (16Regular) | Tooltip |
|---|---|---|---|
| 1 | `lowConfidenceFields(line)` (`reviewModel.ts:213`), names via `fieldLabel` | `ScanText`, warning | "Low confidence, compare with the invoice: Date, Hours" |
| 2 | `!line.timekeeper && type==='Fee'` (`LinesGrid.tsx:222`) | `PersonWarning`, warning | "Timekeeper not on the firm's roster" |
| 3 | `hasAiObservation(line)` (`reviewModel.ts:208`) | `Sparkle`, brand | "AI observation on the narrative" |
| 4 | `line.reviewerAdded` (badge today, `LinesGrid.tsx:162-168`) | `PersonAdd`, informative | `REVIEWER_ADDED_MEANING` — **owner decision D3** |

The Findings column stays its own column (`LinesGrid.tsx:137-151`): it drives the decision and gets sort/filter.

Cell: right after the tick column, ~44px; empty with none; one icon; top-priority icon + a small count when 2+. Accessibility: focusable `span` (`tabIndex 0`, `role="img"`) in a Tooltip with `relationship="label"`, one "; "-joined string (visible text = accessible name); header has visually hidden "Indicators". `Value` buttons keep ", check this value" in their aria-label (`LinesGrid.tsx:121`) but lose the icon (:128-132); roster (:222-226) and sparkle (:236-240) go. Clicking the indicator selects the line and, for low confidence, its first low-confidence field (the PDF boxes it). Per-value detail stays in `LineReviewPane` (:443-464, :543, roster sentence :560).

## D. Tasks

1. Shared: `RecordCommandBar` labelled variant (`variant`, `disabled`, `testId`, icons). Files `RecordCommandBar/{RecordCommandBar.tsx,types.ts,recordActionIcons.ts}`; tests in `RecordCommandBar/__tests__`, icon variant unchanged, external-spa `RecordTemplate*` suites; package 3.2.0 → 3.3.0 and consumer lock files (as task 195). D1 decided: grey out (EB-D-269).
2. Shared: `RecordFormHeader` (`RecordHeader/RecordFormHeader.tsx`, `RecordHeader/index.ts`; tests: props values, wrapping, dark theme). Same PR and bump as 1.
3. InvoiceReview: command bar + header, footer removed, slot replaced (`InvoiceReviewPage.tsx`, `InvoiceReviewWithDecisions.tsx`, `decision/DecideInvoiceAction.tsx`, `decision/SubmitCorrectedInvoiceAction.tsx`; suites InvoiceReviewPage, InvoiceDecisions, submitCorrectedInvoice, finishIncompleteDecision, firmGatePoll, dirtyCheckResponder, setFirm, noteReviewRound1*, noteBoxes*; test ids kept).
4. Indicator column (`reviewModel.ts` `lineIndicators`, `LinesGrid.tsx`; `reviewModel.test.ts`; `InvoiceReviewPage.test.tsx` ids `lowconf-`/`unmatched-`/`aiobs-`/`reviewer-added-` → `indicator-{id}`).
5. Sort and filter (`HeaderCellContent`, local comparators + predicate, theme passed from `main.tsx` through page to grid, `thinScrollbarStyle` on the grid scroller; `LinesGrid.tsx`, `reviewModel.ts`, `InvoiceReviewPage.tsx`, `main.tsx`; tests: sort order, indicator filter, select-all ticks only shown decidable lines).
6. Deploy + browser check: `sprk_invoicereviewpage` via uac-r2 (a master push does not deploy it); check inside the 195 modal (N of M, discard prompt, light/dark, width at the xl modal size).

**Risks:** dark mode (`HeaderCellContent` pop-ups fall back to `webLightTheme`, :643, :789, :886 — pass the theme down); width (8 labelled buttons in the xl modal; fixed overflow only — let the bar wrap or move less-used commands to overflow, which changes tests); height (keep header fields on one row); ticks behind filters (ticks survive filtering, `InvoiceReviewPage.tsx:498` — bulk labels show the ticked count); "Next to decide" keeps invoice order (`reviewModel.ts:376`), not sort order — intended, documented; new main-barrel exports reach nine PCFs via the webpack stub (no new dependencies); ADR-051 not affected (≤150 lines loaded once, F-5).

## Owner decisions

- **D1 — DECIDED 2026-11-30 (EB-D-269, owner: "Grey them out"):** `disabled` is allowed on command-bar actions for passing states (save in flight, firm not set); access still hides. Reverses the 2026-11-08 "hide, don't disable" note for this purpose only. Task 1 is no longer blocked.
- **D2 — DECIDED 2026-11-30 (EB-D-270, owner: "Plain"):** "Decide invoice…" is a plain button, like the MDA form bar; no primary variant on the bar.
- **D3 — DECIDED 2026-11-30 (EB-D-271, owner: "Move it"):** "Added by reviewer" moves from the Status cell into the indicator column.
