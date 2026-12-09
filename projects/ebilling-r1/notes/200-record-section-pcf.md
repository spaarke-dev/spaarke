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

## 2. Reuse decision: (b) a separate RecordSection PCF on the shared components

**Chosen: (b)**, by the owner on 2026-12-07: "Yes, separate control. The record header is just an example, nothing should be changed in it." This replaces the first decision, (a) extend RecordHeader, which was built (0cc1c30407) and reverted (7c392a7b0e).

- **New control:** `Spaarke.Records.RecordSection` v1.0.0 in `src/client/pcf/RecordSection/`, virtual, with platform-library React 16.14.0 and Fluent 9.46.2. Solution `RecordSectionPcf`.
- **RecordHeader is unchanged.** `git diff 3c611e76a2 -- src/client/pcf/RecordHeader src/dataverse` is empty, and its `RecordHeaderConfiguration` contract is unchanged.
- **Why the copy problem from (a) does not arise:** a section is read-only, so it needs neither RecordHeader's form-buffer staging (`useRecordHeaderFields`) nor its form-metadata walk (`useHeaderFormMetadata`).
  - The control reads values with the shared `useRecordFieldValues`.
  - Labels and attribute types come from the shared `XrmDataverseClient` (page-session cache).
  - The cells are the shared renderers in read-only mode (no `onSave`).
  - Its code imports nothing from `src/client/pcf/RecordHeader/**`, and a source-guard test enforces this.
- **Shared additions kept** (all additive; the default markup is unchanged, and tests pin it):
  - the `HeaderToolbar` `collapse` prop and the collapsed body in `RecordHeaderShell`;
  - the `NumberField` `suffix` prop;
  - the optional `IHeaderToolbarSlot.disabledFocusable` flag (Fluent `disabledFocusable`; a slot without it renders as before);
  - `utils/timelineSeries.ts`.

## 3. Configuration contract

### 3.1 RecordSection manifest properties

| Property | Type | Default | Meaning |
|---|---|---|---|
| `boundField` | SingleLine.Text, bound, required | — | Any text column. Required only so the control appears in the form designer; its value is never read |
| `title` | SingleLine.Text | (layout title) | Section title in the toolbar |
| `layoutJson` | Multiple | (none) | The RecordSectionConfiguration v1.0 (section 3.2). Blank or invalid shows "This section is not configured correctly." |
| `collapsible` | TwoOptions | false | Turns the toolbar title into a collapse button |
| `initiallyCollapsed` | TwoOptions | false | Starting state when the user has no stored choice |
| `sectionKey` | SingleLine.Text | (title) | Instance part of the stored collapse key |
| `refreshApiPath` | SingleLine.Text | (none) | For example `/api/finance/{entityPath}/{entityId}/recalculate`. With no value there is no Refresh button and no auth bootstrap |
| `refreshEntityPathMap` | Multiple | (none) | JSON, for example `{"sprk_matter":"matters","sprk_project":"projects"}`. An unmapped table uses its logical name, as the form script does |
| `refreshOnSubgrids` | SingleLine.Text | (none) | Comma-separated subgrid control names. When a subgrid's row count changes, refresh runs, debounced 2 s. This replaces the SubgridRollup form handlers |
| `showAiSummary`, `showTodos`, `showNotepad` | TwoOptions | true | Toolbar slot toggles. They map to `useRecordHeaderToolbarActions({ enabled })` |

### 3.2 `layoutJson`: RecordSectionConfiguration v1.0 (the control's own contract)

```ts
{ _version: '1.0'; title?: string; columns?: 2 | 3;
  fields: { name: string; label?: string;
            renderer?: 'text'|'number'|'currency'|'percent'|'date'|'datetime'|'boolean'|'optionset'|'lookup'|'timeline';
            span?: number; timeline?: { labelKey?; valueKey? } }[] }
```

- **Read-only by design.** There is no `readOnly` or `required` key, and nothing is staged or written.
- **Invalid** (shows "This section is not configured correctly."; the details go to the console):
  - blank, or not JSON;
  - `_version` is not `'1.0'`;
  - `fields` is missing or empty;
  - a field has no non-blank `name`;
  - a non-string `label` or `title`.
- **Tolerated with a console warning:**
  - an unknown `renderer` falls back to the attribute type;
  - `columns` other than 2 or 3 becomes 3;
  - a bad `span` becomes 1, and `span` is clamped to `columns`.
- **Label:** the layout `label`, else the metadata display name, else the logical name.
- **Renderer when the layout names none:**
  - Money → currency;
  - Integer, BigInt, Decimal, Double → number;
  - DateTime → date (DateOnly) or datetime;
  - Boolean → boolean;
  - Picklist, State, Status → optionset;
  - Lookup, Customer, Owner → lookup;
  - anything else → text.
- **Currency:** the symbol comes from the record's formatted value.
- **`percent`:** `NumberField`, read-only, with a `%` suffix. The value is shown as stored (0–100 scale).
- **`timeline`:** parses a JSON array and draws `BarChart` from `@spaarke/visuals` (ADR-012). The optional `timeline: { labelKey, valueKey }` defaults to `month` / `spend`.
  - There is no value format. `BarChart` shows raw numbers in its axis and tooltip (it ignores per-point formats), and changing `@spaarke/visuals` is out of scope.
  - A value that is empty, not an array, or has rows without a string label and a finite number shows "No timeline". It never throws.
  - The parser is the pure shared helper `utils/timelineSeries.ts`, unit-tested. It names no table or field.

### 3.3 Matter and Project `layoutJson`, for task 200 or 153

```json
{ "_version": "1.0", "title": "Financials", "columns": 3,
  "fields": [
    { "name": "sprk_totalspendtodate", "renderer": "currency" },
    { "name": "sprk_monthlyspendcurrent", "renderer": "currency" },
    { "name": "sprk_invoicecount", "renderer": "number" },
    { "name": "sprk_totalbudget", "renderer": "currency" },
    { "name": "sprk_remainingbudget", "renderer": "currency" },
    { "name": "sprk_budgetutilizationpercent", "renderer": "percent" },
    { "name": "sprk_averageinvoiceamount", "renderer": "currency" },
    { "name": "sprk_monthovermonthvelocity", "renderer": "percent" },
    { "name": "sprk_monthlyspendtimeline", "renderer": "timeline", "span": 3 }
  ] }
```

This is the RecordSection `layoutJson`. Labels come from the attribute display names in entity metadata. Table names appear only in configuration, never in code (acceptance criterion 5).

## 4. Collapse

- When `collapsible` is set, the toolbar title becomes a `button` with `aria-expanded` and `aria-controls` pointing at the body. Click, Enter and Space toggle it. The toolbar icons stay visible when collapsed.
- The change is additive: `IHeaderToolbarProps` gains an optional `collapse?: { collapsed, onToggle, controlsId }`, and `RecordHeaderShell` hides its children when collapsed. Without `collapse`, the markup is unchanged.
- The stored choice is in `localStorage` under `spaarke.recordSection.collapsed.{userId}.{entity}.{sectionKey}`. Storage errors (private mode, quota) fall back to `initiallyCollapsed`.
- **A native section cannot collapse.** The control is placed as the only content of a section with `showlabel="false"`, so its own title bar is the section header and collapsing shrinks the section to that bar (constraint: collapse only the control's own body).

## 5. Refresh

- **Bootstrap:** `@spaarke/auth` `initAuth` runs lazily on the first refresh, never at load. The configuration copies `SemanticSearchControl/authInit.ts`. The BFF host comes from `getApiBaseUrl` (host only), and the call is `authenticatedFetch(relativePath, { method: 'POST' })` (ADR-028). There is no new BFF endpoint: the route is the existing `RecalculateMatterFinance` / project route.
- **Path:**
  - `{entityPath}` comes from the map, and `{entityId}` is the record id without braces. Both are URL-encoded.
  - `refreshApiPath` must start with exactly one "/". "//host", "/\host", "http:", "https:" and paths without a leading "/" count as not configured: there is no Refresh button and no auth, and a console warning is logged. The bearer token only ever goes to the BFF host.
- **Outcomes:**

  | Response | What the user sees |
  |---|---|
  | 2xx on a clean form | The control re-reads its values in place (`useRecordFieldValues` `refresh({ silent: true })`, with no remount and no skeleton), then `formContext.data.refresh(false)` runs so the rest of the form matches |
  | 2xx while the form is dirty | Nothing yet. The re-read and `data.refresh(false)` run once the dirty check sees the form clean (after a save) |
  | 403 or 404 | "You can't refresh these figures." The finance route denies with a uniform 404, so both mean no access. The status goes to the console only |
  | Anything else, or a network or auth failure | "The figures could not be refreshed. Try again later." No status code or internal reason appears in the UI |

- **Dirty form:** the Refresh button is unavailable but still focusable (`aria-disabled`, through the shared toolbar slot flag `disabledFocusable`), with the tooltip "Save your changes, then refresh", and it ignores clicks. The same applies while a refresh runs, so focus stays on the button. This stops a re-read from showing stored values over unsaved edits.
- **Overlapping requests:** a refresh asked for while one is in flight (for example a subgrid change) runs exactly once more when the first one ends.
- **Record change:** the busy state and the message are cleared, and the outcome of a call started for the previous record is ignored.
- **Subgrid auto-refresh:** this ports the form script's behaviour: the row-count watch, the debounce and the stop on unmount.
  - The baseline row count is the count when the watch attaches, as the replaced form script did. A lazily loaded subgrid reads 0 until it loads, so its first load with rows sends one recalculation, which is harmless because it writes the same figures. Taking the baseline from the first load event instead was tried and rejected: it would swallow the first invoice added to an empty matter.
  - While the form is dirty it POSTs, and the re-read waits as above.
- **Values read failure:** the body shows "The figures could not be loaded." instead of rows of dashes.
- **Removing the form handlers:** the Matter SubgridRollup handlers are removed only together with placing the control, in the same form change (acceptance criterion 7).

## 6. Component justification (root CLAUDE.md §11)

| New surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `Spaarke.Records.RecordSection` PCF (new control) | RecordHeader PCF (CAPABILITY-INDEX record-header row) | Extending RecordHeader was built and reverted: the owner ruled RecordHeader is an example and must not change (2026-12-07). The new control reuses RecordHeader's shared parts, not its PCF code | The Financials section stays plain controls with raw JSON, no collapse and no Refresh. The owner asked for a configurable section |
| RecordSectionConfiguration v1.0 (own `layoutJson` contract and validator) | `RecordHeaderConfiguration` | Extending it would change RecordHeader's contract, which the owner ruled out. A section is read-only, so it has no `readOnly` or `required` keys and adds `percent` / `timeline` | No layout contract for the section, and so no configurable section |
| `percent` and `timeline` cells, `NumberField` `suffix` | `NumberField`, `@spaarke/visuals` `BarChart` | Extends both: `percent` is `NumberField` plus a suffix; `timeline` reuses `BarChart` | Utilization and velocity read as bare decimals ("12.5"), and the timeline shows as a JSON string |
| `utils/timelineSeries.ts` (pure parser) | None for `[{label, value}]` JSON memo fields (Grep `timeline` in `src/utils`) | Too small to fold into `BarChart`, which is data-agnostic by design | Without it the parse is inline in the PCF, where it cannot be unit-tested for malformed input |
| `collapse` prop on `HeaderToolbar` / `RecordHeaderShell` | `HeaderToolbar` (FR-01, "one shared toolbar") | Is the extension | A hand-rolled title bar, which the HeaderToolbar invariants forbid |
| `disabledFocusable` flag on `IHeaderToolbarSlot` | `IHeaderToolbarSlot.disabled` | Is the extension: one optional flag passed to the Fluent `Button` | A `disabled` Refresh button drops keyboard focus to the page each time it runs or the form gets dirty |
| `@spaarke/auth` and `@spaarke/visuals` dependencies in RecordSection | Used by the Communication* PCFs and VisualHost | — | Refresh cannot call the BFF; no chart |

## 7. Risks and checks

1. **Bundle size.** RecordSection's `bundle.js` is 867,050 bytes (`build:prod`, 2026-12-07). The chart (`@fluentui/react-charting` through `@spaarke/visuals`) is about 350 KB of it, and `@spaarke/auth` brings MSAL. RecordHeader does not pay this: its bundle is unchanged.
   - This is well under the 5 MB cap (ADR-021).
   - `Solution/pack.ps1` uses RecordSection's own budget (87f79d040f): it warns above 1 MB and fails above the 5 MB ADR-021 cap. RecordHeader's 250 KB ceiling (its NFR-02) stays with RecordHeader. A lighter token-only column chart (about 350 KB less) remains an option if the owner wants it.
2. **Shared files are another project's.** record-header-and-notepad-r2 had no live session on 2026-12-07 (ListAgents), so no hand-off wait. Open PR #1293 (stale jest repair) touches the shared lib but not these files. Only additive shared changes remain (section 2).
3. **Existing hosts.**
   - RecordHeader's PCF folder is byte-identical to master 3c611e76a2, and its jest suite passes (99 tests).
   - The shared RecordHeader and HeaderToolbar suites pass (582 tests), including the tests that the default markup is unchanged without `collapse` or `suffix`.
4. **React 16/17.** No React 18 APIs. RTL 12 in the PCF; the shared lib's own test setup.
5. **Main forms only.** The control reaches the form through `Xrm.Page`: the dirty check, `data.refresh(false)` and the subgrid watch all use it. Place it on a main form, not in a dialog, quick-create form or side pane, where `Xrm.Page` is not that form. Values, labels and the toolbar do not depend on it.
6. **Dark mode chart.** `BarChart` is `@fluentui/react-charting` (Fluent v8 theming) under a Fluent v9 `FluentProvider`. Neither `@spaarke/visuals` nor VisualHost applies a v8 theme bridge, so the chart may keep light colours in dark mode. This is checked in the UI test; `@spaarke/visuals` is not changed here.
7. **Form placement.** No open PR edits the Matter or Project form XML (checked 2026-12-07). Placement is a live Dataverse change: it needs the owner's go and solution import via `scripts/Import-SolutionScoped.ps1`. Without the go, the form XML goes to task 153 (acceptance criterion 7).

## 8. Review triage (2026-12-07)

| Pass | Finding | Class | Outcome |
|---|---|---|---|
| Opus adversarial | Focus lost on Refresh (disabled button plus remount) | F1 | Fixed: in-place silent re-read; `disabledFocusable` slot flag (ffb7f2a7aa, 384c3a6c2f) |
| Opus | Subgrid change during an in-flight call dropped | F1 | Fixed: one pending re-run |
| Opus | Dirty-form auto-refresh left stale figures after save | F1 | Fixed: deferred re-read when the form is clean |
| Opus | Absolute `refreshApiPath` would send the token elsewhere | F4 | Fixed: only a single-slash relative path counts; values URL-encoded |
| Opus | Timeline `valueKind` had no effect | F4 | Removed (BarChart takes raw numbers) |
| Opus | Doc named RecordHeader for the timeline | F2 | Fixed (e7fe7cb29a) |
| Opus | 403 message unreachable: the finance route denies with 404 | K2 | Fixed: 403 and 404 both show the no-access text |
| Opus | Failed read looked like empty data | F1 | Fixed: "The figures could not be loaded." |
| Opus | Refresh state carried across a record change | K1 | Fixed: generation check |
| Opus | Footer overlap when collapsed; trailing currency symbol | cosmetic | Fixed |
| Opus | Dark-mode chart colours (react-charting v8 theming) | open | UI test (checklist AM) |
| Opus | Form reached through `Xrm.Page` | K1 | Documented (§7.5) |
| Implementer | Baseline from the first load event dropped the first invoice on an empty matter | F1 | Fixed: baseline at attach time (5aee49119f) |
| Sonnet re-check | Failure line stayed after a successful Refresh | F1 | Fixed: values win over the stale error (93ea526e9d) |
| Sonnet | A stalled refresh left the button busy | K | Fixed: 60 s timeout with abort (93ea526e9d) |
| Sonnet | A failed silent re-read is not shown | K2 | Known limit of the shared hook's silent mode |
| Sonnet | Possible auto-refresh loop if `data.refresh` remounted the PCF and the grid read 0 before loading | K (low confidence) | Not reproducible from code (`data.refresh` calls `updateView`); watch in the UI test |
| Sonnet | Spinner not announced inside the labelled button | K | Known limit; the busy state is exposed by `aria-disabled` |
| Sonnet | Currency parse ignores Arabic-Indic digits and bidi marks | K | Known limit |
| Sonnet | Narrow races (stale outcome vs effect; initial read vs silent re-read) | K | Harmless leftovers; known limit |

## Dev deploy (2026-12-09, owner's go)

- Source: master e5c2fe84e9 (PR #3915 merge), fresh detached worktree, shared libs built first (Spaarke.Auth, Spaarke.UI.Components; Spaarke.Visuals installed), `Invoke-PcfBuildProd.ps1` reported Succeeded.
- Bundle 875,322 bytes. Content equal to the committed `Solution/Controls/sprk_Spaarke.Records.RecordSection/bundle.js` apart from line endings, so no version bump (first deploy at 1.0.0 / 1.0.0.0).
- Imported with `scripts/Import-SolutionScoped.ps1` as the unmanaged solution `RecordSectionPcf`; scoped publish of its one web resource, no tenant-wide publish.
- Verified on spaarkedev1: solution version 1.0.0.0; import job progress 100 (completed 02:34:49Z); custom control `sprk_Spaarke.Records.RecordSection` 1.0.0; the served `cc_Spaarke.Records.RecordSection/bundle.js` is byte-identical to the build.
- uac-r2 BEFORE and AFTER notices sent; it reported no collision.
- Form placement: done separately (next section).

## Dev form placement (2026-12-09, owner's go: "Yes, place it")

- Script `scripts/ebilling/Set-EbillingFinancialsSection.ps1` (PR #3983, branch `feat/ebilling-financials-placement`). Modes: report, `-Apply`, `-Apply -WhatIf`, `-Verify`. Pester 5.7.1 suite of 40 tests; ArchTest `ScriptMetadataStrongConsistencyGuardTests` passes.
- Report and `-WhatIf` before the write: READY. No pending (unpublished) items on `sprk_matter` or `sprk_project`.
- `-Apply` changed the following on Matter main form `4fa382f2-…` and Project main form `5aa00242-…`:
  - section `tab_billing_section_financials` now holds only the RecordSection control (control id `{number}_financials`, bound to `sprk_matternumber` / `sprk_projectnumber`), with showlabel false and columns 1;
  - the nine finance field controls are off both forms;
  - Matter only: the two `Spaarke.SubgridRollup.onLoad` handlers and the `sprk_subgrid_parent_rollup.js` form library are off.
- `-Apply` then ran one entity-scoped PublishXml (both tables) and a read-back verify, which passed.
- The published formxml was backed up before the PATCH, to a local session folder. The pre-change source on master also serves as the rollback shape.
- uac-r2 was sent BEFORE and AFTER notices.
- **Review fixes, re-applied on dev the same day** (uac-r2 notices before and after; `-Verify` passes). The placed cell now uses classid `{F9A8A302-…}` like every other custom-control cell on these forms (it was `{4273EDBD-…}`, the text control). The script also refuses a removed field with a form-level event, a missing `controlDescriptions`, and the control outside the section. A resume tolerates a re-serialised pending text.
- **SpaarkeMaster source is NOT changed (review F1).** A form naming `sprk_Spaarke.Records.RecordSection` would fail to import anywhere the control is missing, and `SpaarkeMaster/Controls/` does not contain it yet. Obligation for task 153: the SpaarkeMaster sync from dev (assemble + export; the package-scope rule already takes unmanaged `sprk_` custom controls) must bring the control and both placed forms in the same change. The Pester T6 guard fails if the forms name the control without it. The general CI gap is ISS-069 (#3985).
- The built-in browser could not sign in, so there was no visual check here. The owner UI test (checklist AM, including dark mode) is open.
- Known limit (uac-r2 question, 2026-12-09): none of the nine finance columns is field-secured on sprk_matter or sprk_project (dev and source). If one ever is, the control (Web API, signed-in user) gets null for it and shows the cell empty / "No timeline", not the platform's masked value. No value leaks, but "no access" looks like "no data". Revisit only if the columns are secured.
