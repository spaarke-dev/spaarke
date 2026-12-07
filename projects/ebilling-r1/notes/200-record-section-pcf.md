# Task 200: record section control (the Financials section): design

> Status: design decided 2026-12-07 (Step 1 of task 200). Worktree `C:\wt200`, branch `feat/ebilling-record-section-pcf` from master 3c611e76a2.
> Owner's description (2026-12-07): a form section for the financial fields. It shows the stored figures read only, with the timeline as a chart. A toolbar holds AI summary, Notepad and Refresh, and the title collapses the body. Any table can configure it.

## 1. What is on the forms today

| Form | Section | Content |
|---|---|---|
| Matter main `{4fa382f2-…}` | `tab_billing_section_financials` ("FINANCIALS") | Nine plain controls: `sprk_totalspendtodate`, `sprk_invoicecount`, `sprk_monthlyspendcurrent`, `sprk_totalbudget`, `sprk_monthovermonthvelocity`, `sprk_remainingbudget`, `sprk_monthlyspendtimeline` (raw JSON in a text box), `sprk_budgetutilizationpercent`, `sprk_averageinvoiceamount` |
| Matter main | form `onLoad` | Two `Spaarke.SubgridRollup.onLoad` handlers (`sprk_subgrid_parent_rollup.js`) for `subgrid_invoice` and `subgrid_budgets`. Each POSTs `/api/finance/{entityPath}/{entityId}/recalculate` when the subgrid's row count changes, then calls `formContext.data.refresh(false)` |
| Project main `{5aa00242-…}` | `tab_billing_section_financials` | The same fields. The form has no SubgridRollup handler |

Stored shapes, from `FinanceRollupService` and `FinanceBaseValues`:
- Utilization and velocity are percents on a 0–100 scale (`spend / budget * 100`, `(current - prior) / prior * 100`).
- The timeline is `[{"month":"2026-10","spend":12500.00}, …]`.
- `docs/data-model/json-field-schemas.md` still says `{period, amount}`. Task 200 corrects it.

## 2. Reuse decision: (a) extend the RecordHeader PCF

**Chosen: (a).** Add opt-in section options to `Spaarke.Records.RecordHeader`, all off by default, and add new renderers to the shared RecordHeader family.

**Why not (b), a sibling PCF on the shared components:**
- The parts a section needs are PCF-local in RecordHeader: `HeaderFieldCell` (the renderer switch) and `useHeaderFormMetadata` (606 lines: labels, types, precision and currency from form metadata).
- A sibling control would have to copy them, which the task forbids, or first hoist both into `@spaarke/ui-components`. Hoisting is a larger change to another project's shared surface, made only so that a second PCF can exist.
- RecordHeader already gives the configurable `layoutJson`, the field grid, read-only cells, the AI summary (`sprk_recordsummary`), the Notepad and to-do slots, the theme and the version footer.
- The only things missing are collapse, refresh, a percent renderer and a timeline renderer. Each is additive.

**Rule that keeps existing hosts unchanged:** every new manifest property defaults to today's behaviour. A RecordHeader with no section properties renders exactly as it does today, and render tests pin this (acceptance criterion 6).

## 3. Configuration contract

### 3.1 New manifest properties (RecordHeader, all optional)

| Property | Type | Default | Meaning |
|---|---|---|---|
| `collapsible` | TwoOptions | false | Turns the toolbar title into a collapse button |
| `initiallyCollapsed` | TwoOptions | false | Starting state when the user has no stored choice |
| `sectionKey` | SingleLine.Text | (title) | Instance part of the stored collapse key |
| `refreshApiPath` | SingleLine.Text | (none) | For example `/api/finance/{entityPath}/{entityId}/recalculate`. With no value there is no Refresh button and no auth bootstrap |
| `refreshEntityPathMap` | Multiple | (none) | JSON, for example `{"sprk_matter":"matters","sprk_project":"projects"}`. An unmapped table uses its logical name, as the form script does |
| `refreshOnSubgrids` | SingleLine.Text | (none) | Comma-separated subgrid control names. When a subgrid's row count changes, refresh runs, debounced 2 s. This replaces the SubgridRollup form handlers |
| `showAiSummary`, `showTodos`, `showNotepad` | TwoOptions | true | Toolbar slot toggles. They map to `useRecordHeaderToolbarActions({ enabled })` |

### 3.2 `layoutJson` additions (validator still passes; `_version` stays `'1.0'`)

- **`renderer: 'percent'`**: `NumberField` read-only with a `%` suffix. The value is shown as stored (0–100 scale), with the column's precision.
- **`renderer: 'timeline'`**: parses a JSON array and draws a bar chart. Optional `timeline: { labelKey, valueKey, valueKind }`, default `month` / `spend` / `money`.
  - The chart is `BarChart` from `@spaarke/visuals` (ADR-012). The PCF's `HeaderFieldCell` maps the rows to `IAggregatedDataPoint`.
  - A value that is empty, not an array, or has rows without a string label and a finite number shows "No timeline". It never throws.
  - The parser is a pure shared helper (`utils/timelineSeries.ts`) and is unit-tested. It names no table or field.
- `RecordHeaderFieldRenderer` gains `'percent' | 'timeline'`.
- `isValidRecordHeaderConfiguration` is unchanged: it does not check renderer names, so old hosts still validate.

### 3.3 Matter and Project `layoutJson`, for task 200 or 153

```json
{ "_version": "1.0", "title": "Financials", "columns": 3,
  "fields": [
    { "name": "sprk_totalspendtodate", "renderer": "currency", "readOnly": true },
    { "name": "sprk_monthlyspendcurrent", "renderer": "currency", "readOnly": true },
    { "name": "sprk_invoicecount", "renderer": "number", "readOnly": true },
    { "name": "sprk_totalbudget", "renderer": "currency", "readOnly": true },
    { "name": "sprk_remainingbudget", "renderer": "currency", "readOnly": true },
    { "name": "sprk_budgetutilizationpercent", "renderer": "percent", "readOnly": true },
    { "name": "sprk_averageinvoiceamount", "renderer": "currency", "readOnly": true },
    { "name": "sprk_monthovermonthvelocity", "renderer": "percent", "readOnly": true },
    { "name": "sprk_monthlyspendtimeline", "renderer": "timeline", "span": 3, "readOnly": true }
  ] }
```

The labels come from form metadata, as they do today. Table names appear only in configuration, never in code (acceptance criterion 5).

## 4. Collapse

- When `collapsible` is set, the toolbar title becomes a `button` with `aria-expanded` and `aria-controls` pointing at the body. Click, Enter and Space toggle it. The toolbar icons stay visible when collapsed.
- The change is additive: `IHeaderToolbarProps` gains an optional `collapse?: { collapsed, onToggle, controlsId }`, and `RecordHeaderShell` hides its children when collapsed. Without `collapse`, the markup is unchanged.
- The stored choice is in `localStorage` under `spaarke.recordSection.collapsed.{userId}.{entity}.{sectionKey}`. Storage errors (private mode, quota) fall back to `initiallyCollapsed`.
- **A native section cannot collapse.** The control is placed as the only content of a section with `showlabel="false"`, so its own title bar is the section header and collapsing shrinks the section to that bar (constraint: collapse only the control's own body).

## 5. Refresh

- **Bootstrap:** `@spaarke/auth` `initAuth` runs lazily on the first refresh, never at load. The configuration copies `SemanticSearchControl/authInit.ts`. The BFF host comes from `getApiBaseUrl` (host only), and the call is `authenticatedFetch(relativePath, { method: 'POST' })` (ADR-028). There is no new BFF endpoint: the route is the existing `RecalculateMatterFinance` / project route.
- **Path:** `{entityPath}` comes from the map, `{entityId}` is the record id without braces.
- **Outcomes:**

  | Response | What the user sees |
  |---|---|
  | 2xx | The control re-reads its values (re-key of the field view). If the form is not dirty, `formContext.data.refresh(false)` runs, so the rest of the form matches |
  | 403 | "You can't refresh these figures." |
  | Anything else, or a network or auth failure | "The figures could not be refreshed. Try again later." No status code or internal reason appears in the UI |

- **Dirty form:** the Refresh button is disabled, with the tooltip "Save your changes, then refresh". This stops a re-read from showing stored values over staged edits.
- **Subgrid auto-refresh:** this ports the form script's behaviour: the row-count watch, the debounce and the stop on unmount. While the form is dirty it POSTs but does not re-read.
- **Removing the form handlers:** the Matter SubgridRollup handlers are removed only together with placing the control, in the same form change (acceptance criterion 7).

## 6. Component justification (root CLAUDE.md §11)

| New surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| RecordHeader manifest properties (collapse, refresh, slot toggles) | RecordHeader PCF (CAPABILITY-INDEX record-header row) | Is the extension | The Financials section stays plain controls with raw JSON, no collapse and no Refresh. The owner asked for a configurable section |
| `'percent'` and `'timeline'` renderers, `NumberField` suffix | `NumberField`, `@spaarke/visuals` `BarChart` | Extends both: `percent` is `NumberField` plus a suffix; `timeline` reuses `BarChart` | Utilization and velocity read as bare decimals ("12.5"), and the timeline shows as a JSON string |
| `utils/timelineSeries.ts` (pure parser) | None for `[{label, value}]` JSON memo fields (Grep `timeline` in `src/utils`) | Too small to fold into `BarChart`, which is data-agnostic by design | Without it the parse is inline in the PCF, where it cannot be unit-tested for malformed input |
| `collapse` prop on `HeaderToolbar` / `RecordHeaderShell` | `HeaderToolbar` (FR-01, "one shared toolbar") | Is the extension | A hand-rolled title bar, which the HeaderToolbar invariants forbid |
| `@spaarke/auth` and `@spaarke/visuals` dependencies in RecordHeader | Used by the Communication* PCFs and VisualHost | — | Refresh cannot call the BFF; no chart |

## 7. Risks and checks

1. **Bundle size.** RecordHeader is 122 KB today. `@spaarke/visuals` brings `@fluentui/react-charting` (VisualHost is 770 KB), and `@spaarke/auth` brings MSAL. Every RecordHeader instance pays this, because a PCF has one chunk.
   - Measure after `build:prod`. The cap is 5 MB (ADR-021).
   - If the increase is more than about 1 MB, stop and offer the owner a lighter token-only column chart in `@spaarke/visuals` as the alternative.
2. **Shared files are another project's.** record-header-and-notepad-r2 had no live session on 2026-12-07 (ListAgents), so no hand-off wait. Open PR #1293 (stale jest repair) touches the shared lib but not these files.
3. **Existing hosts.** Render tests for the default path: no collapse button and no Refresh slot without configuration. The current 14 RecordHeader test files must pass unchanged.
4. **React 16/17.** No React 18 APIs. RTL 12 in the PCF; the shared lib's own test setup.
5. **Form placement.** No open PR edits the Matter or Project form XML (checked 2026-12-07). Placement is a live Dataverse change: it needs the owner's go and solution import via `scripts/Import-SolutionScoped.ps1`. Without the go, the form XML goes to task 153 (acceptance criterion 7).
