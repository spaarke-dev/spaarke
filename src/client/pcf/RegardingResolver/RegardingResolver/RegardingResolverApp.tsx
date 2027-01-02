/**
 * RegardingResolverApp — v1.4.0 polymorphic parent picker for any child entity
 * following the N:1 polymorphic pattern.
 *
 * # v1.5.0 (unified-access-control-r2 task 051 — FR-26 core-ancestor re-stamp)
 *
 * A CHILD record inherits its parent's access through a DENORMALIZED core-record
 * ancestor lookup that the child row itself carries — that stamp IS the access
 * boundary, evaluated as a one-hop set-membership test. So every regarding
 * transition this control drives has to maintain it:
 *
 *   - **set**      — stamp the selected target's ultimate core ancestor.
 *   - **reparent** — write the new ancestor and null the old one in the SAME
 *                    payload. A stale stamp is an over-grant (the old parent's
 *                    principals still reach the row) AND an under-grant (the new
 *                    parent's do not).
 *   - **clear**    — null the ancestor stamps alongside the regarding fields.
 *
 * All derivation + ordering lives in the shared service (ADR-024). What lands
 * HERE is the CREATE-mode half: the `__sprk_regarding_pending__` bridge now
 * carries `ancestorStamps` + `clearLookups` so `sprk_todo_regarding_presave.js`
 * stages them onto form attributes and they ride the ONE insert. Never a
 * follow-up update — a crash between create and stamp leaves an unscoped child.
 *
 * The subgrid auto-detect path (below) needed the same treatment: Dataverse's
 * relationship mapping populates one `sprk_regarding{X}` lookup, but when X is a
 * CHILD record that lookup is a relationship, not an access edge. Phase 2d
 * derives and stages the real ancestor.
 *
 * # v1.4.9 (UAT 2026-08-17 — Row-2 "Regarding Name" blank-display fix)
 *
 * Operator UAT (sprk_todo form, RELATED RECORD panel): the "Regarding Number"
 * value rendered but "Regarding Name" was BLANK even though the row's
 * `sprk_regardingrecordname` WAS populated (Web API verified) — the regarding
 * had been set via the subgrid "+ New Task" auto-associate
 * (detectPrePopulatedParent) path.
 *
 * Root cause: the Name cell single-sourced from the bound pass-through property
 * `context.parameters.regardingRecordNameField.raw`. On the auto-detect path
 * the denormalized name is committed to the row out-of-band (Xrm.WebApi
 * .updateRecord in UPDATE mode; setFormTextValue in CREATE mode) rather than
 * through the PCF's own bound-output channel, so the framework does not reliably
 * re-materialize that bound prop into the control on the render where the name
 * should appear — it is empty/stale, and the cell hides (`hasRecordName` false).
 * The Number cell reads its value identically and shares the same fragility; it
 * happened to be present in the operator's repro. There was no fallback to the
 * name the resolver already resolved (`selectedTarget`) or that lives on the row.
 *
 * Fix (mirrors the SRFR-043 URL fix — read the field off the row via webAPI when
 * the form-bound read is unreliable): the Name display now resolves through a
 * precedence chain — bound `regardingRecordNameField.raw` → in-session
 * `selectedTarget.recordName` (set by BOTH manual-pick and auto-detect) →
 * `resolvedName` read directly from the host row via `context.webAPI`
 * (`?$select=sprk_regardingrecordname`). VIEW-only read, safe under read-only.
 * The manual-pick and clear flows are unchanged (bound value still wins when
 * present; nothing writes the name). Number cell left as-is.
 *
 * # v1.4.0 (SRFR-045 consolidation with AssociationResolver — subgrid auto-detect)
 *
 * Owner clarified use case: the resolver goes on the CHILD form (e.g. sprk_todo,
 * sprk_event, sprk_invoice, sprk_communication, sprk_kpiassessment) so the
 * child associates to a polymorphic parent AND the parent's subgrids show
 * the child via the entity-specific `sprk_regarding{Entity}` lookup. When
 * the user clicks "+ new" from a parent's subgrid, Dataverse auto-populates
 * the `sprk_regarding{Entity}` lookup via relationship mapping. This resolver
 * must detect that pre-populated lookup at mount time and auto-write the 5
 * denormalized fields without requiring the user to click the picker.
 *
 * The one AssociationResolver feature worth keeping — auto-detect from
 * subgrid — is ported here. AssociationResolver is retired in this same
 * task; both PCFs did essentially the same job. Key differences that
 * disqualified AssociationResolver: field-mapping cascade is now driven
 * from the parent side (SRFR-062 push ribbon), so the former write-time
 * FieldMappingHandler (deleted in field-mapping-server-write-path-r1 task 035) was redundant.
 *
 * Behavior on mount (React useEffect):
 *   - Iterate `sprk_regarding{entityName}` field names derived from the
 *     bound catalog (via ResolverWriteHandler.resolveAllowedCatalog).
 *   - For each, ask `Xrm.Page.getAttribute(...).getValue()` if the lookup
 *     has a value.
 *   - First hit → auto-detect the parent → apply resolver fields:
 *     * CREATE mode (no host record id): use `Xrm.Page.getAttribute(...).setValue()`
 *       to write the 5 denormalized fields to form attributes so they save
 *       with the record on first save. Also populate
 *       `window.__sprk_regarding_pending__` for the SRFR-040 presave webresource fallback.
 *     * A SAVED host (host record id): nothing is written (v1.6.15, #5080 —
 *       opening a record's form changes nothing on the record). A saved record
 *       is filed by a pick only.
 *   - Populate `selectedTarget` React state so the Row 2 hyperlink works immediately.
 *
 * All existing v1.3.x features preserved: refresh button, auto-refresh,
 * showVersionFooter, PolymorphicPicker consumption, Row 2 grid + labels,
 * name cell, title semi-bold + reduced top padding, click-time WebAPI-based
 * hyperlink target resolution.
 *
 * # v1.3.6 (SRFR-043 Row 2 hyperlink WebAPI-based fix)
 *
 * Follow-up bug fix (owner post-v1.3.5 deploy): SRFR-042's URL-parse path
 * silently failed. Owner + MCP data query confirmed that Dataverse HAS the
 * `sprk_regardingrecordurl` populated correctly on host records, BUT the field
 * is NOT on the sprk_todo form (SRFR-036 added only `sprk_regardingrecordnumber`;
 * the URL field was never added, even hidden). Consequence: `Xrm.Page.getAttribute`
 * returns `null` for fields not present on the form → v1.3.5 Priority 2 was
 * never reachable → click fell through to inert Priority 3 → silent no-op
 * (same failure mode as v1.3.4).
 *
 * Fix (SRFR-043 v1.3.6): replace the Xrm.Page-based URL read with a
 * WebAPI-based host-record retrieve at click time. `context.webAPI` can read
 * ANY field on the host record regardless of form presence, so the URL is
 * available even though the field isn't on the form. Priority order:
 *   1. `selectedTarget` — fresh picker selection wins (unchanged, synchronous).
 *   2. `webApi.retrieveRecord(hostEntity, hostRecordId, '?$select=sprk_regardingrecordurl')`
 *      → parse `etn` + `id` from the returned URL. Async — click handler is
 *      wrapped to await this via `void resolveClickTarget(...).then(...)`.
 *
 * Removed from v1.3.5: (a) Xrm.Page `sprk_regardingrecordurl` attribute read
 * (never reachable in production), (b) `sprk_regardingrecordtype.entityType`
 * hint fallback (was inert per prior docstring warning — the lookup targets
 * `sprk_recordtype_ref`, not the parent entity).
 *
 * All defensive: WebAPI rejection (record deleted, no privilege, network error)
 * → warn + no-op. URL parse errors → warn + no-op. Never throws to the host
 * form. Shared library + manifest properties UNCHANGED.
 *
 * All prior SRFR-034/035/037/039 features preserved: refresh button,
 * auto-refresh, showVersionFooter, PolymorphicPicker consumption, Row 2 grid
 * with labels, Name cell, title semi-bold + reduced top padding.
 *
 * # v1.3.4 (SRFR-039 restore Name cell + top-aligned OOB-parity labels)
 *
 * Owner clarification post-v1.3.3: SRFR-034 §6 over-eagerly removed the Row 2
 * record-name cell. Owner wants the Name displayed INSIDE the PCF, next to
 * the record-number, in a proportional 1/3 : 2/3 grid layout (Number 1/3
 * left, Name 2/3 right). Additionally, both cells now carry OOB-parity
 * top-aligned labels: "Regarding Number" and "Regarding Name" (small font
 * 12px, weight 400, color #616161 — matches Dataverse OOB field-label
 * styling). Empty cells hide entirely (no em-dash placeholder).
 *
 * The `regardingRecordNameField` bound manifest property (preserved for
 * backward-compat since v1.3.1 SRFR-034 §6) is now RE-CONSUMED in Row 2's
 * right cell as plain-text (Fluent v9 `<Text>` — NOT a Link; hyperlink is
 * only on the number).
 *
 * All other SRFR-034/035/037 features preserved: refresh button,
 * auto-refresh, showVersionFooter, PolymorphicPicker consumption, title
 * font-weight 600 + reduced top padding.
 *
 * # v1.3.3 (SRFR-037 title-styling fix)
 *
 * Two OOB-parity corrections after owner DevTools inspection of the OOB
 * "TRACKING" section header on the sprk_todo form:
 *   1. Title font-weight was 400 (per SRFR-034 briefing) but OOB actually uses
 *      600 (semi-bold) — `.pa-hw { font-weight: 600 }`. Corrected to 600.
 *      All other title style values (Segoe UI stack, 14px, #242424,
 *      padding 4px 0px) already matched OOB and remain unchanged.
 *   2. Root container top padding reduced to 0 (was ~8px via
 *      `tokens.spacingHorizontalS`). The extra top gap made the RELATED
 *      RECORD title sit visibly below other OOB section headers on the same
 *      form. Right/bottom/left padding preserved at `spacingHorizontalS`.
 *
 * Refresh button (SRFR-034), auto-refresh after picker selection (SRFR-035),
 * `showVersionFooter` (SRFR-034), and PolymorphicPicker consumption
 * (SRFR-030/034) all preserved.
 *
 * # v1.3.2 (SRFR-035 owner post-UAT polish)
 *
 * After a successful picker selection in UPDATE mode, the form auto-refreshes
 * so any bound fields (e.g. `sprk_regardingrecordnumber`,
 * `sprk_regardingrecordname` displayed elsewhere on the form) update
 * immediately without the user clicking Save or Refresh. CREATE mode
 * (formType === 1) is DELIBERATELY skipped — the SRFR-032 presave bridge
 * (`__sprk_regarding_pending__` window seam) owns that path, and auto-refresh
 * would clobber the buffered attributes. The manual refresh button added in
 * SRFR-034 remains as an escape hatch. See `autoRefreshForm` helper below.
 *
 * # v1.3.1 layout (SRFR-034 owner polish pass)
 *
 *   ┌────────────────────────────────────────────────────────────────────────┐
 *   │  RELATED RECORD                                          [⟳] [🔎]      │  ← Row 1: OOB-styled title + refresh + lookup
 *   ├────────────────────┬───────────────────────────────────────────────────┤
 *   │  Regarding Number  │  Regarding Name                                    │  ← v1.3.4: top-aligned labels
 *   │  MTR-2025-0142     │  Smith v. Jones                                    │  ← Row 2: number link (1/3) + name text (2/3)
 *   └────────────────────┴───────────────────────────────────────────────────┘
 *
 * Row 1: OOB-styled uppercase title (Segoe UI 14px / #242424 / weight 600 /
 *        padding 4px 0px per SRFR-037 correction of SRFR-034 §4 — documented
 *        Path A exception to ADR-021 for OOB parity). Title text is derived from the `title`
 *        manifest input (default "RELATED RECORD") and rendered UPPERCASED
 *        regardless of maker input case (SRFR-034 §1). Right side of Row 1
 *        contains the refresh ToolbarButton (SRFR-034 §5 — save + refresh
 *        handler) LEFT of the shared `PolymorphicPicker` lookup icon. The
 *        picker's search icon is CSS-flipped horizontally (`scaleX(-1)`) to
 *        match OOB Dataverse lookup direction (SRFR-034 §3, consumer-side
 *        transform — shared lib unchanged per ADR-012). Clicking the lookup
 *        opens `Xrm.Utility.lookupObjects`; the picked record flows through
 *        `onSelect(entityType, recordId, recordName)` back into this
 *        component's `applyRegardingSelection` handler which delegates to
 *        `PolymorphicResolverService.applyResolverFields` per FR-A4-01.
 *
 * Row 2: v1.3.4 (SRFR-039) — 2-column CSS grid (`1fr 2fr`) with top-aligned
 *        OOB-parity labels above each value. LEFT (1/3 width): "Regarding
 *        Number" label + record-number Link (SRFR-031 modal-open handler
 *        preserved). RIGHT (2/3 width): "Regarding Name" label + record-name
 *        plain-text (Fluent v9 `<Text>` — NOT a Link; hyperlink is only on
 *        the number). Empty cells hide entirely (no em-dash placeholder).
 *        Field names for both cells are resolved from bound manifest
 *        properties (`regardingRecordNumberField` default
 *        `sprk_regardingrecordnumber`; `regardingRecordNameField` default
 *        `sprk_regardingrecordname`) so makers can rebind on a new host
 *        entity without code change (FR-A1-02).
 *
 * Footer: Version footer (v1.3.4 • Built {YYYY-MM-DD}) — conditionally rendered
 *         based on the new `showVersionFooter` input property (SRFR-034 §2,
 *         default true).
 *
 * # Child-form binding (v1.4.0 SRFR-045)
 *
 * Bind this PCF to CHILD entities in an N:1 polymorphic relationship — those
 * hosting the polymorphic regarding fields (`sprk_regardingrecordtype` lookup +
 * `sprk_regardingrecordid` / `name` / `url` + `sprk_regardingrecordnumber` text
 * fields + the 11 `sprk_Regarding<X>` entity-specific lookups). Designed for
 * child entities: `sprk_todo`, `sprk_event`, `sprk_invoice`, `sprk_communication`,
 * `sprk_kpiassessment` (plus any future entity following the resolver pattern).
 * When placed on a child form, the PCF associates the child to its polymorphic
 * parent AND exposes the child in the parent's subgrids via the entity-specific
 * `sprk_regarding{Entity}` lookup.
 *
 * # Read-only mode (FR-A5-01 / NFR-04) — preserved by SRFR-033 + SRFR-034
 *
 * When read-only (either `context.parameters.readOnly.raw === true` OR
 * `context.mode.isControlDisabled === true`, resolved by RegardingResolverHost),
 * Row 1 hides BOTH the refresh ToolbarButton (SRFR-034 §5) AND the
 * PolymorphicPicker lookup trigger (gated on `!readOnly` internally); the
 * OOB-styled title text still renders. Row 2 continues to render BOTH the
 * number Link and the plain-text Name (v1.3.4 SRFR-039 restored the Name
 * cell). The number-hyperlink click handler stays active because opening the
 * related record in a modal is a VIEW action — safe under read-only per
 * FR-A5-01. handlePickerSelect has a defensive write-gate that refuses to
 * write if a race reaches it while readOnly is true.
 *
 * # CREATE-mode presave bridge (FR-A5-02)
 *
 * On CREATE forms (no host record id), the selection payload is published on
 * `window.__sprk_regarding_pending__` so the companion OnSave handler
 * (`sprk_todo_regarding_presave.js`) can stage the fields into the form's
 * pending-attribute buffer for the INSERT transaction. SRFR-032 owns the
 * `recordNumber` extension of that bridge payload; this task keeps the shape
 * consistent (recordId / recordName / recordUrl / entityType).
 */

import * as React from 'react';
import {
  Link,
  MessageBar,
  MessageBarBody,
  Text,
  Toolbar,
  ToolbarButton,
  Tooltip,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { regardingRowStyles } from '@spaarke/ui-components/dist/theme/regardingRowStyles';
import { ArrowClockwiseRegular } from '@fluentui/react-icons';
// Deep (per-module) imports — NOT the root '@spaarke/ui-components' barrel.
// The barrel maps to dist/index (tsconfig paths), which re-exports SprkChat →
// pdfjs-dist/pdf.mjs; the PCF's webpack/babel can't transform that ESM module,
// so a barrel import fails the build. Every other PCF uses deep dist imports
// (ADR-012 PCF Import Pattern) — RegardingResolver now conforms.
import {
  PolymorphicPicker as PolymorphicPickerRaw,
  type IPolymorphicPickerWebApi,
  type PolymorphicPickerProps,
  type RecordTypeCatalogEntry,
} from '@spaarke/ui-components/dist/components/PolymorphicPicker/PolymorphicPicker';
import {
  buildRecordUrl,
  cleanGuid,
  deriveCoreAncestorStamps,
  resolveRecordType,
  resolveRecordDisplayNameFieldName,
  resolveRecordNumberFieldName,
  type ICoreAncestorStamp,
} from '@spaarke/ui-components/dist/services/PolymorphicResolverService';
import type { ITodoRegardingTargetCatalogEntry } from '@spaarke/ui-components/dist/services/TodoRegardingUpdateBuilder';
import { OOB_MODAL_SIZES } from '@spaarke/ui-components/dist/utils/adapters/oobModalSizes';
import { getXrm } from '@spaarke/ui-components/dist/utils/xrmContext';
import {
  readSameOriginRecordTarget,
  resolveRegardingPairTable,
  resolveRegardingRecordTarget,
} from '@spaarke/ui-components/dist/utils/safeRegardingRecordUrl';

/**
 * The shared library's `.d.ts` bundle exposes `PolymorphicPicker` as
 * `React.FC<PolymorphicPickerProps>`, but that `React.FC` is emitted against
 * the shared lib's own `@types/react` (React 19-family), whose FC return type
 * (`ReactNode | Promise<ReactNode>`) is incompatible with React 16's JSX
 * element type. PCFs pin `@types/react` to 16.x per ADR-022. Cast to the React
 * 16 `React.ComponentType` shape at the seam so the JSX use-site typechecks
 * against the local React 16 types. Runtime is unaffected — the compiled JS
 * module is the same regardless of which type version emitted the `.d.ts`.
 */
const PolymorphicPicker = PolymorphicPickerRaw as unknown as React.ComponentType<PolymorphicPickerProps>;
import { IInputs } from './generated/ManifestTypes';
import {
  applyRegardingSelection,
  regardingCatalogForHost,
  resolveAllowedCatalog,
  type IRegardingSelection,
  type IResolverWriteContext,
} from './handlers/ResolverWriteHandler';
import { refileThroughBff, isSecureRootReader } from './handlers/bffWrites';
import type { ISecureFlagReader } from './handlers/bffWrites';

// ---------------------------------------------------------------------------
// Build date embedded in the version footer per src/client/pcf/CLAUDE.md
// "Version Footer Requirement (MANDATORY)". Bump alongside the CONTROL_VERSION
// in index.ts and the manifest attributes on every release (SRFR-033).
// ---------------------------------------------------------------------------

const BUILD_DATE = '2027-01-02';

/**
 * spaarkeai-word-add-in-r1 task 158 fix round 3 (item 4): the warning shown when the BFF saved a re-file with some of the
 * email's documents still being filed (its 409 `refile_unfinished`). The same words as `STILL_FILING_WARNING` in
 * `@spaarke/communication-components`, which this control does not depend on.
 */
export const STILL_FILING_WARNING = 'Some documents from this email are still being filed.';

// ---------------------------------------------------------------------------
// Styles
//
// Note (v1.3.3): The `title` style intentionally uses hardcoded typography
// (Segoe UI stack, 14px, weight 600 (semi-bold), padding 4px 0px; colour is a token)
// to match the Dataverse OOB section-header EXACTLY, as observed via owner
// DevTools inspection of the OOB "TRACKING" section header:
//   .pa-nn { padding: 4px 0px; }
//   .pa-nl { font-size: 14px; }
//   .pa-hw { font-weight: 600; }   ← corrected from 400 in SRFR-037
//   .pa-de { font-family: "Segoe UI", "Segoe UI Web (West European)", ... }
//   .pa-s  { color: rgb(36, 36, 36); }
// This is a documented Path A exception to ADR-021 (semantic tokens
// preferred): OOB parity is the visual target, not Fluent v9 theming.
// Owner-approved (SRFR-034 spec §4, corrected by SRFR-037, extended by
// SRFR-039 for Row 2 field labels).
//
// Note (v1.3.4 SRFR-039): The `fieldLabel` style uses hardcoded OOB field-
// label typography (12px, weight 400, Segoe UI stack; colour is a token). This is
// the Path A extension covering Row 2 top-aligned labels. `row2Grid` uses
// CSS grid `1fr 2fr` for the 1/3 : 2/3 Number/Name proportional layout.
//
// The `container` block uses directional padding (top: 0) rather than
// uniform `padding: tokens.spacingHorizontalS`; this removes the ~8px extra
// gap above the title so the RELATED RECORD title aligns with OOB section
// headers on the same form (SRFR-037).
//
// All other styles remain on Fluent v9 semantic tokens per ADR-021.
// ---------------------------------------------------------------------------

const useStyles = makeStyles({
  container: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXS,
    // SRFR-037: reduce top padding to 0 so the OOB-styled title aligns with
    // other section headers on the host form (OOB `.pa-nn` uses `padding: 4px 0px`
    // — the title Griffel block already carries that vertical padding, so the
    // root container needs zero additional top gap). Right/bottom/left padding
    // preserved at `tokens.spacingHorizontalS` (8px) for the surrounding layout.
    paddingTop: 0,
    paddingRight: tokens.spacingHorizontalS,
    paddingBottom: tokens.spacingHorizontalS,
    paddingLeft: tokens.spacingHorizontalS,
    height: '100%',
    boxSizing: 'border-box',
  },
  row1: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    minHeight: '32px',
  },
  // Row-1 title — Dataverse OOB section-header parity (SRFR-034 §4, corrected
  // by SRFR-037 to font-weight 600 per actual OOB DevTools inspection).
  // SRFR-051 (v1.4.3): top padding reduced from 4px → 2px per owner screenshot
  // comparison with adjacent OOB "New Section" header — the OOB baseline sits
  // 2px higher than v1.4.2.
  title: {
    fontFamily:
      '"Segoe UI", "Segoe UI Web (West European)", -apple-system, BlinkMacSystemFont, Roboto, "Helvetica Neue", sans-serif',
    fontSize: '14px',
    fontWeight: 600,
    color: tokens.colorNeutralForeground1,
    padding: '2px 0px 4px',
    letterSpacing: 0,
    textTransform: 'uppercase',
  },
  // Row-1 actions area — refresh (left) + PolymorphicPicker (right).
  row1Actions: {
    display: 'flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalXXS,
  },
  refreshToolbar: {
    paddingLeft: 0,
    paddingRight: 0,
    minHeight: 'auto',
  },
  // Flip the shared PolymorphicPicker's trigger icon horizontally so the
  // magnifier handle points toward the top-left, matching the OOB Dataverse
  // lookup icon direction (SRFR-034 §3). Consumer-side CSS transform —
  // shared component is unchanged (ADR-012).
  //
  // Also visually suppress the picker's internal title span: our own OOB-styled
  // title (rendered above) is the visible label; the picker's title is kept
  // in the DOM for accessibility (aria-label + tooltip content wiring) but
  // hidden with `display: none` on its span. The picker's title text is still
  // used for the tooltip / aria-label wiring inside the shared component.
  pickerContainer: {
    '& [data-testid="polymorphic-picker-title"]': {
      display: 'none',
    },
    '& [data-testid="polymorphic-picker-trigger"] svg': {
      transform: 'scaleX(-1)',
    },
  },
  // Row-2 — v1.3.4 (SRFR-039): two-column grid. Number cell = 1/3 width
  // (left), Name cell = 2/3 width (right). Empty cells hide entirely.
  // Row-2 grid + OOB-parity label/value text: shared with the sibling control (#2967).
  row2: { ...regardingRowStyles.row2 },
  numberCell: { ...regardingRowStyles.numberCell },
  nameCell: { ...regardingRowStyles.nameCell },
  fieldLabel: { ...regardingRowStyles.fieldLabel },
  recordNumber: { ...regardingRowStyles.recordNumber },
  recordName: { ...regardingRowStyles.recordName },
  footer: {
    marginTop: 'auto',
    paddingTop: tokens.spacingVerticalS,
    display: 'flex',
    justifyContent: 'flex-end',
    alignItems: 'center',
  },
  versionText: {
    fontSize: tokens.fontSizeBase100,
    color: tokens.colorNeutralForeground3,
  },
});

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

/**
 * Typed local view of the host `Xrm` members this control reads. The shared
 * `getXrm()` walker (task 081 / C-8) returns the narrower `XrmContext`, which
 * does not declare `Page` as `Xrm.Page` or this `navigateTo` signature.
 */
interface HostXrm {
  Utility?: {
    getGlobalContext?: () => unknown;
  };
  Page?: Xrm.Page;
  Navigation?: {
    navigateTo?: (
      pageInput: { pageType: 'entityrecord'; entityName: string; entityId: string },
      navigationOptions: {
        target: 1 | 2;
        width: { value: number; unit: '%' | 'px' };
        height: { value: number; unit: '%' | 'px' };
      }
    ) => Promise<unknown>;
  };
}

/**
 * v1.3.2 — Auto-refresh helper (SRFR-035).
 *
 * Called after a successful picker selection so the form updates
 * transparently for the user. `applyResolverFields` already committed the
 * writes via `webApi.updateRecord`, so this helper's job is to (a) flush any
 * pending form-side bound-property writes with `data.entity.save()` and then
 * (b) pull server-side updated values with `data.refresh(true)`.
 *
 * CREATE mode gate (formType === 1): CREATE mode is DELIBERATELY skipped
 * because the SRFR-032 presave bridge (`__sprk_regarding_pending__` window
 * seam) owns that path. On CREATE the host record does not yet exist —
 * calling save() would fire the OnSave chain (including the presave webresource
 * that stages the resolver payload into the form buffer for INSERT), which we
 * do NOT want as a side effect of picker selection; refresh(true) would then
 * clobber the buffered attributes and break the INSERT transaction.
 *
 * Xrm-unavailable path: silent-continue with a warn. Test harness and canvas
 * app both lack Xrm; rejecting here would surface as unhandled promise
 * rejection breaking test infra.
 *
 * Any exception thrown by save/refresh is caught and warned — the manual
 * refresh button added in SRFR-034 remains as an escape hatch for the user.
 */
async function autoRefreshForm(formType: number): Promise<void> {
  // Skip auto-refresh on CREATE (formType === 1) — presave bridge handles that path.
  if (formType === 1) return;

  // Shared cross-frame walker (task 081 / C-8).
  const xrm = getXrm('page') as unknown as HostXrm | undefined;
  if (!xrm) {
    console.warn('[RegardingResolver] Auto-refresh skipped: Xrm unavailable (test harness or canvas app).');
    return;
  }

  try {
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    const data = (xrm.Page as any)?.data;
    if (!data) return;

    // Flush any pending form-side bound-property writes before refresh.
    const save = data.entity?.save;
    if (typeof save === 'function') {
      const saveResult = save.call(data.entity);
      if (saveResult && typeof (saveResult as Promise<unknown>).then === 'function') {
        await saveResult;
      }
    }

    // Refresh to pull updated field values from the server.
    const refresh = data.refresh;
    if (typeof refresh === 'function') {
      const refreshResult = refresh.call(data, true);
      if (refreshResult && typeof (refreshResult as Promise<unknown>).then === 'function') {
        await refreshResult;
      }
    }
  } catch (err) {
    // Silent — user still has the manual refresh button (SRFR-034) as escape hatch.
    console.warn('[RegardingResolver] Auto-refresh after selection failed:', err);
  }
}

/**
 * Resolve the current form type via `Xrm.Page.ui.getFormType()`.
 * Return values: 1 = CREATE, 2 = UPDATE, 3 = READONLY, 4 = DISABLED, 6 = BULKEDIT.
 * Defaults to UPDATE (2) when Xrm.Page.ui or getFormType is unavailable
 * (test harness), so the auto-refresh gate opens rather than closes — the
 * inner Xrm-unavailable check in autoRefreshForm covers the actual no-op.
 */
function getFormType(): number {
  // Shared cross-frame walker (task 081 / C-8).
  const xrm = getXrm('page') as unknown as HostXrm | undefined;
  try {
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    const ui = (xrm?.Page as any)?.ui;
    const ft = ui?.getFormType?.();
    if (typeof ft === 'number') return ft;
  } catch {
    /* ignore */
  }
  return 2; // Default UPDATE
}

/**
 * v1.3.1 — Refresh handler wired to a new toolbar button (SRFR-034 §5).
 *
 * Behavior:
 *   1. Saves the current form (`Xrm.Page.data.entity.save()`) so any dirty
 *      buffered attributes commit before refreshing.
 *   2. Refreshes the form (`Xrm.Page.data.refresh(true)`) — the `true` arg
 *      re-fetches from the server (parity with the OOB "Refresh" ribbon
 *      command).
 *   3. If Xrm is unavailable (test harness / canvas app), falls back to
 *      `window.location.reload()` so the user still gets a refresh.
 *   4. Any failure is caught and warned — the form host must NEVER crash
 *      because a save error propagated (parity with the existing modal-open
 *      handler's defensive posture).
 */
async function handleRefreshInternal(): Promise<void> {
  // Shared cross-frame walker (task 081 / C-8).
  const xrm = getXrm('page') as unknown as HostXrm | undefined;
  try {
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    const data = (xrm?.Page as any)?.data;
    const save = data?.entity?.save;
    if (typeof save === 'function') {
      // save() returns a promise in modern MDA; older forms return void.
      const saveResult = save.call(data.entity);
      if (saveResult && typeof (saveResult as Promise<unknown>).then === 'function') {
        await saveResult;
      }
    }
    const refresh = data?.refresh;
    if (typeof refresh === 'function') {
      const refreshResult = refresh.call(data, true);
      if (refreshResult && typeof (refreshResult as Promise<unknown>).then === 'function') {
        await refreshResult;
      }
      return;
    }
    // Fallback — no MDA refresh API available.
    if (typeof window !== 'undefined' && typeof window.location?.reload === 'function') {
      window.location.reload();
    }
  } catch (err) {
    // Defensive: never crash the host form.
    console.warn('[RegardingResolver] Refresh failed:', err);
  }
}

/** The host row's stored regarding URL and the pair it is derived from, in one read. */
const REGARDING_CLICK_SELECT =
  '?$select=sprk_regardingrecordurl,sprk_regardingrecordid,_sprk_regardingrecordtype_value';

/**
 * v1.3.6 (SRFR-043) — Click-time click-target resolution helper.
 *
 * Returns the `entityName` + `entityId` the Row 2 record-number hyperlink should
 * open. Fixes the pre-loaded-record no-op bug (originally observed in v1.3.4;
 * v1.3.5's URL-parse-via-Xrm.Page path never fired in production because the
 * `sprk_regardingrecordurl` field is not on the sprk_todo form, so
 * `Xrm.Page.getAttribute` returned null — see file docstring for full history).
 *
 * Priority (fresh selection wins over pre-loaded state):
 *   1. `selectedTarget` — populated by the PolymorphicPicker onSelect callback.
 *      Synchronous, no WebAPI call.
 *   2. `webApi.retrieveRecord(hostEntity, hostRecordId, '?$select=sprk_regardingrecordurl')`
 *      → parse `etn` + `id` from the returned URL. Async. Works regardless of
 *      whether the URL field is on the form because `context.webAPI` reads
 *      DIRECTLY from the record row, not from form attributes.
 *
 * Returns `null` when the target cannot be resolved. Defensive throughout:
 * WebAPI rejection (record deleted, no privilege, network error) → return null.
 * Malformed URL → return null. Never throws to the host form.
 *
 * @param selectedTarget - Fresh picker selection state (populated by onSelect).
 * @param webApi - The PCF's context.webAPI (Xrm.WebApi-compatible).
 * @param hostEntity - Host entity logical name (from context.parameters.entity.raw).
 * @param hostRecordId - Host record GUID (from getHostRecordId()).
 */
async function resolveClickTarget(
  selectedTarget: IRegardingSelection | null,
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  webApi: any,
  hostEntity: string,
  hostRecordId: string | undefined
): Promise<{ entityName: string; entityId: string } | null> {
  // Priority 1 — fresh picker selection wins. Synchronous, no WebAPI call.
  if (selectedTarget?.entityType && selectedTarget?.recordId) {
    const cleanId = cleanGuid(String(selectedTarget.recordId));
    if (cleanId.length > 0) {
      return { entityName: selectedTarget.entityType, entityId: cleanId };
    }
  }

  // Priority 2 — WebAPI retrieve of sprk_regardingrecordurl on the host record.
  // Requires hostEntity + hostRecordId (pre-loaded UPDATE-mode form). CREATE
  // mode has no host record id so this path opens for UPDATE only.
  if (!hostEntity || !hostRecordId) return null;
  if (!webApi || typeof webApi.retrieveRecord !== 'function') return null;

  try {
    const result = await webApi.retrieveRecord(hostEntity, hostRecordId, REGARDING_CLICK_SELECT);
    const urlValue = typeof result?.sprk_regardingrecordurl === 'string' ? result.sprk_regardingrecordurl : null;
    const pairId = cleanGuid(String(result?.sprk_regardingrecordid ?? ''));

    // The stored URL is read only when it is a same-origin record URL, and it is used as is when it names the
    // row's pair (or no pair is known). Any other stored value is never opened.
    const fromUrl = readSameOriginRecordTarget(urlValue);
    if (fromUrl && (!pairId || fromUrl.entityId === pairId)) return fromUrl;

    // Otherwise the row's PAIR wins: the record id and the table of its record type. When the table cannot be read, an
    // accepted same-origin URL is still used; with neither, nothing opens.
    const pairTable = pairId ? await resolveRegardingPairTable(webApi, result?._sprk_regardingrecordtype_value) : null;
    return resolveRegardingRecordTarget(urlValue, pairTable, pairId);
  } catch (err) {
    // Record deleted, no privilege, or network error. Warn (developer-visible)
    // but do not throw — the host form must never crash from a click.
    console.warn('[RegardingResolver] webApi.retrieveRecord(sprk_regardingrecordurl) rejected:', err);
  }

  return null;
}

/** Try to resolve the host record's GUID from `Xrm.Page`. */
function getHostRecordId(): string | undefined {
  // Shared cross-frame walker (task 081 / C-8).
  const xrm = getXrm('page') as unknown as HostXrm | undefined;
  try {
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    const data = (xrm?.Page as any)?.data?.entity;
    const id = data?.getId?.();
    if (typeof id === 'string' && id.length > 0) {
      return cleanGuid(id);
    }
  } catch {
    /* ignore */
  }
  return undefined;
}

/**
 * v1.4.0 (SRFR-045) — Detect a pre-populated `sprk_regarding{Entity}` lookup on
 * the child form (subgrid-driven "+ new" flow).
 *
 * When a user clicks "+ new" from a parent's subgrid (e.g. Matter subgrid of
 * Todos), Dataverse auto-populates the entity-specific `sprk_regarding{Entity}`
 * lookup via relationship mapping. This helper iterates the catalog's
 * lookupAttribute fields, checks `Xrm.Page.getAttribute(...).getValue()`, and
 * returns the first hit as a synthesized selection payload.
 *
 * Returns `null` when Xrm.Page is unavailable OR no lookup is populated. All
 * paths defensive — never throws to the host form.
 *
 * @param catalog - The allowed catalog subset (from resolveAllowedCatalog).
 */
function detectPrePopulatedParent(
  catalog: readonly ITodoRegardingTargetCatalogEntry[]
): { entityType: string; recordId: string; recordName: string; lookupAttribute: string } | null {
  // Shared cross-frame walker (task 081 / C-8).
  const xrm = getXrm('page') as unknown as HostXrm | undefined;
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const page = xrm?.Page as any;
  if (!page || typeof page.getAttribute !== 'function') {
    return null;
  }

  for (const entry of catalog) {
    try {
      const attr = page.getAttribute(entry.lookupAttribute);
      if (!attr) continue;
      const value = attr.getValue?.();
      if (value && Array.isArray(value) && value.length > 0) {
        const lookupValue = value[0];
        if (lookupValue && typeof lookupValue.id === 'string' && lookupValue.id.length > 0) {
          return {
            entityType: entry.entityType,
            recordId: cleanGuid(String(lookupValue.id)),
            recordName: typeof lookupValue.name === 'string' ? lookupValue.name : '',
            lookupAttribute: entry.lookupAttribute,
          };
        }
      }
    } catch (err) {
      console.warn(`[RegardingResolver] Error probing ${entry.lookupAttribute} for auto-detect:`, err);
    }
  }
  return null;
}

/**
 * v1.6.15 (#5080) — Whether the form that is open NOW is still the one the auto-detect started on.
 *
 * `Xrm.Page` is the form on screen, so after an await it can be another record's form. The late steps
 * write only while that form still holds the detected parent, in the lookup and in `sprk_regardingrecordid`
 * (which the first step filled). A record id alone is no reason to stop: a new record saved quickly still
 * gets its record type and number.
 */
function isDetectedFormStillOpen(detected: { recordId: string; lookupAttribute: string }): boolean {
  const xrm = getXrm('page') as unknown as HostXrm | undefined;
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const page = xrm?.Page as any;
  try {
    const same = (id: unknown): boolean =>
      typeof id === 'string' && cleanGuid(id).toLowerCase() === detected.recordId.toLowerCase();

    if (!same(page?.getAttribute?.(detected.lookupAttribute)?.getValue?.()?.[0]?.id)) return false;

    const recordIdAttr = page.getAttribute('sprk_regardingrecordid');
    if (!recordIdAttr) return true;
    const stored = recordIdAttr.getValue?.();
    return stored ? same(stored) : !getHostRecordId();
  } catch {
    return false;
  }
}

/**
 * v1.4.0 (SRFR-045) — Xrm.Page setValue helpers for CREATE-mode auto-detect.
 *
 * When a child form is in CREATE mode (no host record id yet), the write
 * pathway is DIFFERENT from UPDATE mode: instead of calling
 * `webApi.updateRecord`, we mutate the form's pending-attribute buffer via
 * `Xrm.Page.getAttribute(...).setValue()` so the fields ride the INSERT
 * transaction. This mirrors the AssociationResolver setLookupValue /
 * setTextValue helpers (see AssociationResolver/handlers/RecordSelectionHandler.ts
 * lines 204-287, from which this is adapted per SRFR-045).
 *
 * Defensive throughout: field not on form → warn + return false. Xrm
 * unavailable → warn + return false. Never throws to the host form.
 */
function setFormLookupValue(fieldName: string, entityType: string, id: string, name: string): boolean {
  // Shared cross-frame walker (task 081 / C-8).
  const xrm = getXrm('page') as unknown as HostXrm | undefined;
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const page = xrm?.Page as any;
  if (!page || typeof page.getAttribute !== 'function') return false;
  try {
    const attr = page.getAttribute(fieldName);
    if (!attr) return false;
    // ADR-044: use the canonical normalizer, not a local `replace(/[{}]/g, '')`.
    // This function now also stages FR-26 ancestor stamps, so a GUID it mangles
    // is a mis-scoped access edge rather than a cosmetic glitch.
    const cleanId = cleanGuid(id);
    attr.setValue([{ id: cleanId, name, entityType }]);
    return true;
  } catch (err) {
    console.warn(`[RegardingResolver] setFormLookupValue(${fieldName}) failed:`, err);
    return false;
  }
}

function setFormTextValue(fieldName: string, value: string | null): boolean {
  // Shared cross-frame walker (task 081 / C-8).
  const xrm = getXrm('page') as unknown as HostXrm | undefined;
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const page = xrm?.Page as any;
  if (!page || typeof page.getAttribute !== 'function') return false;
  try {
    const attr = page.getAttribute(fieldName);
    if (!attr) return false;
    attr.setValue(value);
    return true;
  } catch (err) {
    console.warn(`[RegardingResolver] setFormTextValue(${fieldName}) failed:`, err);
    return false;
  }
}

/** What the control hands to the pre-save script for a new record's first save (the two writers below add more keys). */
interface IPendingRegarding {
  hostEntity: string;
  entityType: string;
  lookupAttribute?: string;
  recordId: string;
  recordName: string;
  recordUrl: string;
  recordNumber: string | null;
  ancestorStamps: ICoreAncestorStamp[];
  clearLookups: string[];
}

/**
 * v1.6.16 (#5193) — Puts a pick on the NEW form at once, in the pre-save script's order: clears, fields, lookup, stamps.
 * The form then holds its own choice, which is how the pre-save script and a redrawn control know it is this form's.
 */
function stagePickOnNewForm(pending: IPendingRegarding): void {
  for (const column of pending.clearLookups) setFormTextValue(column, null);
  setFormTextValue('sprk_regardingrecordid', pending.recordId);
  setFormTextValue('sprk_regardingrecordname', pending.recordName);
  setFormTextValue('sprk_regardingrecordurl', pending.recordUrl);
  setFormTextValue('sprk_regardingrecordnumber', pending.recordNumber);
  if (pending.lookupAttribute) {
    setFormLookupValue(pending.lookupAttribute, pending.entityType, pending.recordId, pending.recordName);
  }
  for (const stamp of pending.ancestorStamps) {
    if (stamp.lookupAttribute === pending.lookupAttribute) continue;
    setFormLookupValue(stamp.lookupAttribute, stamp.entityType, stamp.recordId, '');
  }
}

/**
 * v1.6.16 (#5193) — The choice already made on this new form, when the form redraws the control: `null` when
 * `sprk_regardingrecordid` is empty. Only this control fills that column on a new form, so a fresh form never takes
 * over another form's choice. The lookup alone is not enough (a fresh form under the same parent holds it too).
 * v1.6.17 (#5200): the record id alone says that a choice was made here. `selection` comes from the pending value, or,
 * when another open form replaced that, from the lookup that holds the record; `null` when neither names it.
 */
function readOwnChoice(
  hostEntity: string,
  catalog: readonly ITodoRegardingTargetCatalogEntry[]
): { selection: IRegardingSelection | null } | null {
  const pending = (window as unknown as { __sprk_regarding_pending__?: Partial<IPendingRegarding> })
    .__sprk_regarding_pending__;
  const xrm = getXrm('page') as unknown as HostXrm | undefined;
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const page = xrm?.Page as any;
  try {
    const held = page?.getAttribute?.('sprk_regardingrecordid')?.getValue?.();
    if (typeof held !== 'string' || !held) return null;
    const isHeld = (id: unknown): boolean =>
      cleanGuid(String(id ?? '')).toLowerCase() === cleanGuid(held).toLowerCase();
    if (pending?.entityType && pending.hostEntity === hostEntity && isHeld(pending.recordId)) {
      return { selection: { entityType: pending.entityType, recordId: held, recordName: pending.recordName ?? '' } };
    }
    const entry = catalog.find(e => isHeld(page.getAttribute(e.lookupAttribute)?.getValue?.()?.[0]?.id));
    const name = page.getAttribute('sprk_regardingrecordname')?.getValue?.();
    return {
      selection: entry ? { entityType: entry.entityType, recordId: held, recordName: String(name ?? '') } : null,
    };
  } catch {
    return null;
  }
}

/**
 * Adapt the internal `TODO_REGARDING_CATALOG` shape (used by the write path
 * per ADR-024) to the shared `RecordTypeCatalogEntry` shape consumed by
 * `PolymorphicPicker`. The shared picker only needs a stable key, display
 * label, and logical name; the recordTypeRefId is derived from `entityType`
 * (a stable string) since the picker doesn't touch the actual
 * `sprk_recordtype_ref` GUID.
 */
function adaptCatalogForPicker(catalog: readonly ITodoRegardingTargetCatalogEntry[]): RecordTypeCatalogEntry[] {
  return catalog.map(entry => ({
    recordTypeRefId: entry.entityType,
    displayName: entry.entityType,
    logicalName: entry.entityType,
    regardingField: entry.lookupAttribute,
    // regardingRecordNumberField intentionally omitted at the adapter layer —
    // the write path (applyResolverFields) resolves this from
    // sprk_recordtype_ref.sprk_regardingrecordnumberfield per FR-A4-01.
  }));
}

// ---------------------------------------------------------------------------
// Component
// ---------------------------------------------------------------------------

export interface IRegardingResolverAppProps {
  context: ComponentFramework.Context<IInputs>;
  readOnly: boolean;
  onRecordTypeChanged: (value: ComponentFramework.LookupValue | null) => void;
  version: string;
}

export const RegardingResolverApp: React.FC<IRegardingResolverAppProps> = ({
  context,
  readOnly,
  onRecordTypeChanged,
  version,
}) => {
  const styles = useStyles();

  // Host entity (FR-22 lever — single config point, no code branching).
  const hostEntity = (context.parameters.entity?.raw ?? '').trim();

  // Row-1 title from manifest input property (FR-A1-01). Falls back to the
  // default "RELATED RECORD" if the maker omits the property or clears it.
  // v1.3.1 (SRFR-034 §1 + §4): Uppercase unconditionally in the app to match
  // Dataverse OOB section-header convention, regardless of maker input
  // case. Belt-and-suspenders with the manifest default "RELATED RECORD".
  const titleRaw = context.parameters.title?.raw ?? null;
  const titleInput = titleRaw && titleRaw.trim().length > 0 ? titleRaw.trim() : 'RELATED RECORD';
  const title = titleInput.toUpperCase();

  // v1.3.1 (SRFR-034 §2): version-footer visibility toggle. Defaults to true
  // when the maker omits the property or sets it to null; only an explicit
  // `false` hides the footer.
  const showVersionFooterRaw = context.parameters.showVersionFooter?.raw;
  const showVersionFooter = showVersionFooterRaw !== false;

  // Row-2 record-number — read from bound manifest property (FR-A1-02).
  // Value comes straight from the host record's column value as the framework
  // passes them. When the maker binds to a different column (default
  // `sprk_regardingrecordnumber`), the raw already reflects that column's
  // value; we render as-is.
  //
  // v1.3.4 (SRFR-039): The `regardingRecordNameField` bound property is now
  // RE-CONSUMED in Row 2's right cell as plain-text (Fluent v9 `<Text>` —
  // NOT a Link; hyperlink is only on the number). This restores the Name
  // display SRFR-034 §6 removed, per owner clarification.
  const boundRecordNumber = context.parameters.regardingRecordNumberField?.raw ?? null;
  const boundRecordName = context.parameters.regardingRecordNameField?.raw ?? null;

  // Allowed regarding targets (subset of TODO_REGARDING_CATALOG).
  const catalog = React.useMemo<readonly ITodoRegardingTargetCatalogEntry[]>(
    () => regardingCatalogForHost(hostEntity, resolveAllowedCatalog(context.parameters.regardingTargets?.raw)),
    [hostEntity, context.parameters.regardingTargets?.raw]
  );

  const pickerCatalog = React.useMemo<RecordTypeCatalogEntry[]>(() => adaptCatalogForPicker(catalog), [catalog]);

  // Local transient state — errors + write-in-flight indicator.
  const [error, setError] = React.useState<string | null>(null);
  // spaarkeai-word-add-in-r1 task 158 fix round 3 (item 4): a write the BFF SAVED with some of the email's documents still
  // being filed (its 409 `refile_unfinished`, which is no refusal) — shown as a warning, never as an error.
  const [warning, setWarning] = React.useState<string | null>(null);
  const [isWriting, setIsWriting] = React.useState(false);
  const [selectedTarget, setSelectedTarget] = React.useState<IRegardingSelection | null>(null);

  // v1.4.9 (UAT 2026-08-17) — WebAPI-resolved fallback for the Row-2 "Regarding
  // Name" cell. Mirrors the SRFR-043 URL fix: when the bound pass-through
  // property `regardingRecordNameField.raw` is empty/stale at render — which
  // happens on the subgrid "+ New" / detectPrePopulatedParent path where
  // `sprk_regardingrecordname` is written to the row out-of-band (updateRecord /
  // setFormTextValue) rather than through the PCF's own bound-output channel —
  // read the value DIRECTLY from the host row via `context.webAPI`, so the Name
  // cell is not blank while the DB column IS populated. See the render-time
  // `displayName` precedence below (bound → in-session selection → row read).
  const [resolvedName, setResolvedName] = React.useState<string | null>(null);

  // v1.4.0 (SRFR-045) — guard against double-firing auto-detect if React
  // re-renders during the effect. `useRef` persists across renders without
  // triggering re-renders itself.
  const autoDetectFiredRef = React.useRef<boolean>(false);

  // S1 (2026-06-25 code review, R4-112) — increments on every
  // `handlePickerSelect` invocation; used below to detect and ignore a
  // stale `resolveRecordType` resolution from a superseded selection.
  // Currently unreachable in production because the picker dialog is
  // modal (only one selection can be in flight at a time); defensive-only
  // for a future non-modal picker.
  const pickerSelectGenerationRef = React.useRef<number>(0);

  // v1.6.16 (#5193) — false once the form has closed this control: a pick still waiting for its reads stops there.
  const mountedRef = React.useRef<boolean>(true);
  React.useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  // ---------------- Write context ----------------
  const writeCtx = React.useMemo<IResolverWriteContext>(
    () => ({
      // context.webAPI is IPolymorphicWebApi-compatible AND has updateRecord.
      webApi: context.webAPI as unknown as IResolverWriteContext['webApi'],
      hostEntity,
      hostRecordId: getHostRecordId(),
      // v1.6.0 (UAC-r2 task 147 r1, owner round 28): a saved host is re-filed through the BFF (the owner follows the
      // record it is filed under); a new host is never filed under a secure record before it is saved.
      refileThroughBff,
      isSecureRoot: isSecureRootReader(context.webAPI as unknown as ISecureFlagReader),
    }),
    [context.webAPI, hostEntity]
  );

  // ---------------- v1.4.0 (SRFR-045) Auto-detect from subgrid ----------------
  //
  // On mount, detect if any bound `sprk_regarding{Entity}` lookup is
  // pre-populated (subgrid-driven "+ new" flow). First hit → resolve the
  // Record Type + record-number via shared primitives → write the 5
  // denormalized fields with setValue on form attributes, so they ride the
  // INSERT.
  //
  // A NEW host only (v1.6.15, #5080): opening a saved record's form changes
  // nothing on the record, whatever its lookups and related-record fields hold.
  // A saved record is filed by handlePickerSelect only.
  //
  // The effect runs once per mount (autoDetectFiredRef guard). Read-only
  // mode SKIPS auto-detect — the resolver fields shouldn't be mutated on
  // a read-only form. Errors are swallowed with warn only — never crash
  // the host form.
  React.useEffect(() => {
    if (autoDetectFiredRef.current) return;
    if (readOnly) {
      autoDetectFiredRef.current = true;
      return;
    }
    if (!hostEntity) {
      autoDetectFiredRef.current = true;
      return;
    }
    if (getHostRecordId()) {
      autoDetectFiredRef.current = true;
      return;
    }

    // #5193 — the form redrew the control: the choice made on it stands, and is not detected anew from its lookups.
    const ownChoice = readOwnChoice(hostEntity, catalog);
    if (ownChoice) {
      autoDetectFiredRef.current = true;
      if (ownChoice.selection) setSelectedTarget(ownChoice.selection);
      return;
    }

    const detected = detectPrePopulatedParent(catalog);
    if (!detected) {
      autoDetectFiredRef.current = true;
      return;
    }
    autoDetectFiredRef.current = true;

    const runAutoDetect = async (): Promise<void> => {
      console.log('[RegardingResolver auto-detect] fired', {
        hostEntity,
        detected: {
          entityType: detected.entityType,
          recordId: detected.recordId,
          recordName: detected.recordName,
          lookupAttribute: detected.lookupAttribute,
        },
      });

      try {
        // ============================================================
        // v1.4.6 (SRFR-057) — Two-phase CREATE-mode auto-detect writes
        // ============================================================
        //
        // Root cause of v1.4.5 UAT bug: the previous implementation
        // gated ALL setValue calls behind three sequential `await`
        // calls (resolveRecordType, resolveRecordDisplayNameFieldName,
        // retrieveMultipleRecords). If the user hit Save before all
        // awaits resolved (or if any await threw), NONE of the fields
        // fired. Screenshot from 2026-07-08 UAT confirmed: subgrid
        // "+ New" created an Event where `_sprk_regardingproject_value`
        // was populated (by Dataverse relationship mapping) but all 5
        // resolver fields were NULL.
        //
        // Two-phase fix:
        //
        //   Phase 1 (immediate / synchronous): write the 3 always-known
        //   fields — `sprk_regardingrecordid`, `sprk_regardingrecordname`
        //   (using detected.recordName as the baseline; may be the
        //   parent's Primary Name which for sprk_matter/sprk_project is
        //   the number, but it's SOMETHING — better than blank), and
        //   `sprk_regardingrecordurl` (buildRecordUrl is synchronous).
        //   Populate `selectedTarget` React state + the SRFR-040
        //   presave bridge. This runs BEFORE any await so a fast-save
        //   still captures 3-of-5 fields with reasonable defaults.
        //
        //   Phase 2 (async catch-up): resolve `sprk_regardingrecordtype`
        //   (as soon as resolveRecordType returns — writes as its own
        //   micro-step), then in parallel resolve display-name AND
        //   record-number. When those come back, RE-write recordname
        //   if it differs (polish) and write recordnumber if resolved.
        //   Also update the presave bridge with the polished values.
        //
        // Key invariant: users who save quickly get all 5 fields with
        // reasonable defaults; the display-name refinement is a
        // "polish" that happens if the user is still on the form.
        // ============================================================

        // --- Phase 1: immediate, synchronous writes ---
        const recordUrl = buildRecordUrl(detected.entityType, detected.recordId);

        console.log('[RegardingResolver auto-detect] Phase 1 begin', {
          field: 'sprk_regardingrecordid',
          value: detected.recordId,
        });
        setFormTextValue('sprk_regardingrecordid', detected.recordId);

        console.log('[RegardingResolver auto-detect] Phase 1', {
          field: 'sprk_regardingrecordname',
          value: detected.recordName,
          note: 'baseline value — may be refined in Phase 2',
        });
        setFormTextValue('sprk_regardingrecordname', detected.recordName);

        console.log('[RegardingResolver auto-detect] Phase 1', {
          field: 'sprk_regardingrecordurl',
          value: recordUrl,
        });
        setFormTextValue('sprk_regardingrecordurl', recordUrl);

        // Populate selectedTarget so Row 2 hyperlink works immediately
        // (even before Phase 2 completes).
        setSelectedTarget({
          entityType: detected.entityType,
          recordId: detected.recordId,
          recordName: detected.recordName,
        });

        // Populate SRFR-040 presave bridge with baseline values. Phase 2
        // will re-write this global with polished values if resolution
        // completes before the user saves.
        (
          window as unknown as {
            __sprk_regarding_pending__?: Record<string, unknown>;
          }
        ).__sprk_regarding_pending__ = {
          hostEntity,
          entityType: detected.entityType,
          entitySet: undefined,
          lookupAttribute: detected.lookupAttribute,
          recordId: detected.recordId,
          recordName: detected.recordName,
          recordUrl,
          recordNumber: null,
          // Baseline: no stamp derived yet. Phase 2d overwrites this. If the
          // user saves before 2d resolves, the record is created WITHOUT an
          // inherited-access stamp — an under-grant, never an over-grant, and
          // the honest state given we do not yet know the ancestor.
          ancestorStamps: [],
          clearLookups: [],
        };

        console.log('[RegardingResolver auto-detect] Phase 1 complete', {
          wrote: ['sprk_regardingrecordid', 'sprk_regardingrecordname', 'sprk_regardingrecordurl'],
          selectedTarget: 'populated',
          __sprk_regarding_pending__: 'populated with baseline values',
        });

        // --- Phase 2a: resolveRecordType + write recordtype lookup ---
        // Run this on its own so it fires as soon as resolveRecordType
        // returns — independent of display-name / record-number
        // resolution latency.
        try {
          const recordType = await resolveRecordType(writeCtx.webApi, detected.entityType);
          // #5080 — another form is open by now: nothing of this one is written there.
          if (!isDetectedFormStillOpen(detected)) return;
          if (recordType) {
            console.log('[RegardingResolver auto-detect] Phase 2a', {
              field: 'sprk_regardingrecordtype',
              recordType,
            });
            setFormLookupValue('sprk_regardingrecordtype', 'sprk_recordtype_ref', recordType.id, recordType.name);
            // Notify PCF class so the bound lookup output tracks
            onRecordTypeChanged({
              id: recordType.id,
              name: recordType.name,
              entityType: 'sprk_recordtype_ref',
            });
          } else {
            console.warn(
              '[RegardingResolver auto-detect] Phase 2a: resolveRecordType returned null — sprk_regardingrecordtype left blank (NFR-06 graceful-blank)'
            );
          }
        } catch (rtErr) {
          console.warn('[RegardingResolver auto-detect] Phase 2a: resolveRecordType failed:', rtErr);
        }

        // --- Phase 2b: async display-name resolution (polish) ---
        // Fire in parallel with record-number resolution below. If this
        // completes and yields a different value than detected.recordName,
        // RE-write sprk_regardingrecordname AND update the bridge.
        const displayNamePromise = (async (): Promise<string | null> => {
          try {
            const displayField = await resolveRecordDisplayNameFieldName(writeCtx.webApi, detected.entityType);
            if (!displayField) return null;
            const primaryIdAttr = `${detected.entityType}id`;
            const query = `?$filter=${primaryIdAttr} eq ${detected.recordId}` + `&$select=${displayField}&$top=1`;
            const result = await writeCtx.webApi.retrieveMultipleRecords(detected.entityType, query, 1);
            const raw = result.entities?.[0]?.[displayField];
            if (typeof raw === 'string' && raw.trim().length > 0) {
              return raw.trim();
            }
            return null;
          } catch (err) {
            console.warn(
              '[RegardingResolver auto-detect] Phase 2b: display-name resolution failed; keeping baseline (NFR-06 graceful-blank):',
              err
            );
            return null;
          }
        })();

        // --- Phase 2c: async record-number resolution (polish) ---
        // If the target entity's catalog nominates a record-number field
        // AND that field has a value, write it to
        // `sprk_regardingrecordnumber` AND update the bridge so the
        // presave webresource still writes it on save.
        const recordNumberPromise = (async (): Promise<string | null> => {
          try {
            const numberField = await resolveRecordNumberFieldName(writeCtx.webApi, detected.entityType);
            if (!numberField) return null;
            const primaryIdAttr = `${detected.entityType}id`;
            const query = `?$filter=${primaryIdAttr} eq ${detected.recordId}` + `&$select=${numberField}&$top=1`;
            const result = await writeCtx.webApi.retrieveMultipleRecords(detected.entityType, query, 1);
            const raw = result.entities?.[0]?.[numberField];
            if (typeof raw === 'string' && raw.trim().length > 0) {
              return raw.trim();
            }
            if (typeof raw === 'number') {
              return String(raw);
            }
            return null;
          } catch (err) {
            console.warn(
              '[RegardingResolver auto-detect] Phase 2c: record-number resolution failed; keeping baseline null (NFR-06 graceful-blank):',
              err
            );
            return null;
          }
        })();

        // --- Phase 2d: FR-26 core-ancestor derivation + stamp (task 051) ---
        //
        // The subgrid "+ New" path is a genuine SET transition: Dataverse's
        // relationship mapping populated ONE `sprk_regarding{X}` lookup, but if
        // X is a CHILD record (a Communication, a Document…) that lookup is a
        // relationship, NOT an access edge. The child being created inherits
        // nothing until X's ultimate CORE ancestor is denormalized onto it.
        //
        // Derivation is delegated to the shared service (ADR-024) — the same
        // one-hop, fail-closed function the manual-pick path uses. Where a CORE
        // parent was detected, it returns the parent itself, and the stamp is
        // the very lookup Dataverse already set; staging it again is a no-op.
        //
        // Runs in parallel with 2b/2c: independent read, no ordering coupling.
        const ancestorPromise = (async (): Promise<ICoreAncestorStamp[]> => {
          try {
            const derivation = await deriveCoreAncestorStamps(writeCtx.webApi, detected.entityType, detected.recordId);
            if (derivation.status === 'error') {
              // Fail-closed on the WRITE, not on the form: we must never block
              // or crash the host save (FR-24). We simply refuse to invent a
              // stamp we could not verify, and say so loudly — a silently
              // unstamped child is invisible to everyone who should see it.
              console.error(
                '[RegardingResolver auto-detect] Phase 2d: FR-26 core-ancestor derivation FAILED for ' +
                  `${detected.entityType}(${detected.recordId}). The record will be created WITHOUT an ` +
                  "inherited-access stamp and will not be visible to the parent's principals. " +
                  'Re-open the record and re-pick the regarding target to re-stamp it. ' +
                  `Cause: ${derivation.error ?? 'unknown'}`
              );
              return [];
            }
            return derivation.stamps;
          } catch (err) {
            console.error('[RegardingResolver auto-detect] Phase 2d: core-ancestor derivation threw:', err);
            return [];
          }
        })();

        const [resolvedDisplayName, resolvedRecordNumber, ancestorStamps] = await Promise.all([
          displayNamePromise,
          recordNumberPromise,
          ancestorPromise,
        ]);

        // ⚠️ SUPERSESSION GUARD — FR-26 access correctness (task 051 code-review C-1).
        //
        // Everything below writes the ACCESS BOUNDARY: it stages ancestor lookups straight onto the
        // form and then republishes `__sprk_regarding_pending__` WHOLESALE with `clearLookups: []`.
        // Both awaits above are network round-trips, and a user can pick a different target inside
        // that window. `handlePickerSelect` will already have published its own bridge carrying the
        // correct stamps AND clear-list; without this guard we clobber it and the INSERT lands under
        // the AUTO-DETECTED ancestor instead of the chosen one — the old ancestor's principals gain
        // access, the intended ones do not, and nothing surfaces an error.
        //
        // `autoDetectFiredRef` does NOT cover this: it guards re-entry of the effect, not supersession
        // by a pick. `pickerSelectGenerationRef` is the file's established mechanism for exactly this
        // (see handlePickerSelect, which checks it after each of its own awaits); it starts at 0 and
        // increments on every pick, so any non-zero value means a pick has taken ownership.
        if (pickerSelectGenerationRef.current !== 0) {
          console.log(
            '[RegardingResolver auto-detect] Phase 2 superseded by a user selection — abandoning the ' +
              "auto-detected stamps rather than overwriting the picked target's bridge (FR-26)."
          );
          return;
        }

        // #5080 — the same check as after Phase 2a: the reads above took time as well.
        if (!isDetectedFormStillOpen(detected)) return;

        console.log('[RegardingResolver auto-detect] Phase 2 async catch-up complete', {
          resolvedDisplayName: resolvedDisplayName ?? '(none — kept baseline)',
          resolvedRecordNumber: resolvedRecordNumber ?? '(none — kept null)',
          ancestorStamps: ancestorStamps.map(s => `${s.lookupAttribute}=${s.recordId}`),
        });

        // Stage each stamp onto the form so it rides the INSERT. A stamp whose
        // column is not on the form cannot be staged — `setFormLookupValue`
        // returns false — and that is an FR-26 inheritance hole worth an error,
        // not a warn: the row saves fine and looks correct, but nobody who
        // should inherit access to it can see it.
        for (const stamp of ancestorStamps) {
          // Label the lookup with the parent's name where the stamp IS the
          // detected parent (a CORE target); a derived grandparent's name is
          // not known here and the column is typically hidden anyway.
          const label = stamp.entityType === detected.entityType ? (resolvedDisplayName ?? detected.recordName) : '';
          const staged = setFormLookupValue(stamp.lookupAttribute, stamp.entityType, stamp.recordId, label);
          if (!staged) {
            console.error(
              `[RegardingResolver auto-detect] FR-26: could not stage ancestor stamp "${stamp.lookupAttribute}" ` +
                `(${stamp.entityType} ${stamp.recordId}) — the column is not an attribute on this form, so it ` +
                'cannot ride the INSERT. Add the column to the form (it may be hidden). This child will NOT ' +
                "inherit that ancestor's access."
            );
          }
        }

        // Refine recordname if resolved to a different value.
        if (
          typeof resolvedDisplayName === 'string' &&
          resolvedDisplayName.length > 0 &&
          resolvedDisplayName !== detected.recordName
        ) {
          console.log('[RegardingResolver auto-detect] Phase 2 re-write', {
            field: 'sprk_regardingrecordname',
            from: detected.recordName,
            to: resolvedDisplayName,
            note: 'display-name polish over baseline',
          });
          setFormTextValue('sprk_regardingrecordname', resolvedDisplayName);
          // Also refine selectedTarget so Row 2 label reflects the polish.
          setSelectedTarget({
            entityType: detected.entityType,
            recordId: detected.recordId,
            recordName: resolvedDisplayName,
          });
        }

        // Write record-number if resolved.
        if (typeof resolvedRecordNumber === 'string' && resolvedRecordNumber.length > 0) {
          console.log('[RegardingResolver auto-detect] Phase 2 write', {
            field: 'sprk_regardingrecordnumber',
            value: resolvedRecordNumber,
          });
          setFormTextValue('sprk_regardingrecordnumber', resolvedRecordNumber);
        }

        // The bridge is for a record's first save only. Once the record is saved, nothing is left for it to carry.
        if (getHostRecordId()) return;

        // Refresh the presave bridge with the polished values (in case
        // the user is still on the form). Idempotent — safe to overwrite.
        (
          window as unknown as {
            __sprk_regarding_pending__?: Record<string, unknown>;
          }
        ).__sprk_regarding_pending__ = {
          hostEntity,
          entityType: detected.entityType,
          entitySet: undefined,
          lookupAttribute: detected.lookupAttribute,
          recordId: detected.recordId,
          recordName: resolvedDisplayName ?? detected.recordName,
          recordUrl,
          recordNumber: resolvedRecordNumber,
          // FR-26: republish the stamps on the bridge so the presave handler
          // re-stages them at OnSave — belt-and-braces with the setValue calls
          // above, which a later form re-render could in principle discard.
          // A fresh CREATE form has nothing to clear.
          ancestorStamps,
          clearLookups: [],
        };
      } catch (err) {
        // Defensive: never crash the host form.
        console.warn('[RegardingResolver] Auto-detect from subgrid failed:', err);
      }
    };

    void runAutoDetect();
  }, [catalog, hostEntity, readOnly, writeCtx, onRecordTypeChanged]);

  // ---------------- v1.4.9 (UAT 2026-08-17) Row-2 Name fallback ----------------
  //
  // Root cause of the "Regarding Name blank while sprk_regardingrecordname IS
  // populated" UAT defect: the Name cell single-sources from the bound
  // pass-through property `regardingRecordNameField.raw`. On the subgrid
  // "+ New" / detectPrePopulatedParent path the denormalized name is committed
  // to the row as an out-of-band side effect (Xrm.WebApi.updateRecord in UPDATE
  // mode; setFormTextValue in CREATE mode) — NOT through the PCF's bound-output
  // channel — so the framework does not reliably re-materialize
  // `regardingRecordNameField.raw` into the control on the render where the name
  // should appear. The Number cell shares this exact fragility; it happened to
  // render in the operator repro. The display had NO fallback to the value the
  // resolver already knows (selectedTarget) or that is authoritatively on the
  // row.
  //
  // Fix (mirrors SRFR-043's URL fix): when the bound value is empty at render
  // AND we have a host record id, read `sprk_regardingrecordname` DIRECTLY from
  // the row via `context.webAPI` — this reads the row, not a form attribute, so
  // it is correct even when the bound prop is empty/stale. VIEW-only read; safe
  // under read-only (parity with the click-handler retrieveRecord).
  //
  // Keyed on `selectedTarget` too so the read re-fires after auto-detect /
  // manual-pick commits the row (covers the write-then-read race). When the
  // bound value IS present it wins and any stale fallback is cleared.
  React.useEffect(() => {
    // Bound value present → it is authoritative; drop any prior fallback.
    if (typeof boundRecordName === 'string' && boundRecordName.trim().length > 0) {
      setResolvedName(null);
      return;
    }

    // In-session resolved name present (fresh manual-pick OR auto-detect) →
    // it is current and authoritative; no server round-trip needed. This also
    // keeps the fresh-selection path free of any WebAPI call.
    const inSessionName = selectedTarget?.recordName;
    if (typeof inSessionName === 'string' && inSessionName.trim().length > 0) return;

    const hostRecordId = getHostRecordId();
    // CREATE mode (no host row) has nothing to read; the in-session
    // `selectedTarget?.recordName` covers the display there.
    if (!hostEntity || !hostRecordId) return;

    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    const webApi = context.webAPI as any;
    if (!webApi || typeof webApi.retrieveRecord !== 'function') return;

    let cancelled = false;
    void (async (): Promise<void> => {
      try {
        const result = await webApi.retrieveRecord(hostEntity, hostRecordId, '?$select=sprk_regardingrecordname');
        const value = result?.sprk_regardingrecordname;
        if (!cancelled && typeof value === 'string' && value.trim().length > 0) {
          setResolvedName(value);
        }
      } catch (err) {
        // Record deleted, no privilege, or network error — leave the fallback
        // unset (graceful blank, NFR-06). Never throws to the host form.
        console.warn('[RegardingResolver] Name fallback retrieveRecord(sprk_regardingrecordname) failed:', err);
      }
    })();

    return () => {
      cancelled = true;
    };
  }, [boundRecordName, hostEntity, context.webAPI, selectedTarget]);

  // ---------------- PolymorphicPicker onSelect ----------------

  const handlePickerSelect = React.useCallback(
    async (entityType: string, recordId: string, recordName: string): Promise<void> => {
      // S1 (2026-06-25 code review, R4-112) — capture this invocation's
      // generation so the resolveRecordType-await branch below can detect a
      // stale resolution superseded by a newer selection.
      pickerSelectGenerationRef.current += 1;
      const myGeneration = pickerSelectGenerationRef.current;

      // FR-24 — Defensive write-gate: read-only mode hides the picker trigger,
      // but if a race reaches this handler, refuse to write.
      if (readOnly) {
        console.warn('[RegardingResolver] handlePickerSelect invoked in read-only mode — write skipped (FR-A5-01).');
        return;
      }
      if (!hostEntity) {
        setError("Host entity is not configured (manifest 'entity' input property is empty).");
        return;
      }

      const selection: IRegardingSelection = {
        entityType,
        recordId,
        recordName,
      };

      // #5193 — the record the pick is for. `Xrm.Page` is the form on screen, so after an await it can be another one.
      // Read now, not from `writeCtx`: that still says "new" after a first save without a redraw.
      const pickedFor = getHostRecordId();
      const isSameRecord = (): boolean => mountedRef.current && getHostRecordId() === pickedFor;

      setError(null);
      setWarning(null);
      setIsWriting(true);
      try {
        // Delegate to the shared write path — nav-prop discovery + 15-field
        // clear-and-set + applyResolverFields for the SET group. This is the
        // ONLY write logic (FR-A4-01 / ADR-024).
        const result = await applyRegardingSelection({ ...writeCtx, hostRecordId: pickedFor }, selection);
        if (!isSameRecord()) {
          // A saved record is already filed by now; a new one has nothing written. Either way the form on screen is
          // not the one the pick was for, unless the new record was just saved on it: then say so.
          if (mountedRef.current && !pickedFor) {
            setError('The record was saved before the related record was set. Select the related record again.');
          }
          return;
        }
        if (!result.success) {
          setError(result.error ?? 'Failed to apply regarding fields.');
          return;
        }
        // Task 158 fix round 3 (item 4): the BFF's 409 refile_unfinished is no refusal — the selection was saved; the
        // email's documents still moving are the server's to finish. The refresh below still runs.
        if (result.documentsStillFiling) setWarning(STILL_FILING_WARNING);

        setSelectedTarget(selection);

        // CREATE-mode bridge: populate the well-known window global so the
        // presave OnSave handler can stage the resolver payload into the form
        // buffer for the INSERT transaction. UPDATE-mode already persisted via
        // webApi.updateRecord inside applyRegardingSelection.
        //
        // SRFR-032 (FR-A5-04 client half): propagates the resolved
        // `recordNumber` from the shared applyResolverFields result so the
        // v1.2.0+ presave webresource can stage `sprk_regardingrecordnumber`
        // onto the form. Backward compat: presave < v1.2.0 ignores the extra
        // key (its TEXT_FIELDS array explicitly enumerates the 3 legacy
        // fields; unrecognized keys are simply not consumed).
        if (!pickedFor) {
          const pending = {
            hostEntity: writeCtx.hostEntity,
            entityType: selection.entityType,
            entitySet: result.catalogEntry?.entitySet,
            lookupAttribute: result.catalogEntry?.lookupAttribute,
            recordId: selection.recordId,
            // v1.4.5 (SRFR-054): use the resolved display-name from
            // applyResolverFields (SRFR-052 shared-lib fix). The presave
            // webresource reads pending.recordName and writes it as
            // sprk_regardingrecordname. Without this the presave staged the
            // picker's returned Primary Name (which for sprk_matter is the
            // number), producing "Regarding Name = number" on CREATE.
            recordName: result.displayName ?? selection.recordName,
            recordUrl: buildRecordUrl(selection.entityType, selection.recordId),
            // 045c: a target with no number clears the previous parent's number, on the form too.
            recordNumber: result.recordNumber || null,
            // v1.5.0 (FR-26 / task 051) — the ancestor stamp IS the access edge
            // for this child, so it MUST ride the same INSERT as the regarding
            // fields. Never a follow-up update: a crash between create and stamp
            // would leave an unscoped child.
            //
            // `clearLookups` is the reparent half. On a CREATE form a user can
            // pick A, then pick B before ever saving; without staging A's clear,
            // the INSERT would carry BOTH lookups (FR-13 violation) AND both
            // ancestor stamps (the stale-stamp over-grant).
            ancestorStamps: result.ancestorStamps ?? [],
            clearLookups: result.clearLookups ?? [],
          };
          (window as unknown as { __sprk_regarding_pending__?: IPendingRegarding }).__sprk_regarding_pending__ =
            pending;
          stagePickOnNewForm(pending);
        }

        // Notify the PCF class so the bound `sprk_regardingrecordtype` lookup
        // output tracks the picked entity's record-type-ref (per Bug-1 fix
        // 2026-06-24: the bound lookup targets `sprk_recordtype_ref`, NOT the
        // parent entity itself).
        try {
          const recordType = await resolveRecordType(writeCtx.webApi, selection.entityType);
          // S1 — bail on a stale resolution: a newer handlePickerSelect
          // invocation has superseded this one while the await was in
          // flight. Skip the notify call and return without further side
          // effects (see 2026-06-25 code review, R4-112).
          if (pickerSelectGenerationRef.current !== myGeneration || !isSameRecord()) {
            return;
          }
          if (recordType) {
            onRecordTypeChanged({
              id: recordType.id,
              name: recordType.name,
              entityType: 'sprk_recordtype_ref',
            });
          } else {
            onRecordTypeChanged(null);
          }
        } catch (rtErr) {
          // S1 — same stale-generation guard applied to the failure branch.
          if (pickerSelectGenerationRef.current !== myGeneration || !isSameRecord()) {
            return;
          }
          // N1 — console.error (not console.warn) for symmetry with the
          // adjacent outer console.error in this function's catch block
          // below (2026-06-25 code review, R4-112).
          console.error('[RegardingResolver] resolveRecordType for output notify failed:', rtErr);
          onRecordTypeChanged(null);
        }

        // v1.3.2 (SRFR-035) — After successful selection, auto-refresh the
        // form so bound fields (record-number etc.) display fresh values
        // without the user clicking Save/Refresh. CREATE mode (formType === 1)
        // is deliberately skipped inside autoRefreshForm (presave bridge owns
        // that path). Manual refresh button from SRFR-034 remains as escape
        // hatch. Errors are swallowed inside autoRefreshForm (warn only).
        if (!isSameRecord()) return;
        const formType = getFormType();
        void autoRefreshForm(formType);
      } catch (err) {
        console.error('[RegardingResolver] handlePickerSelect error:', err);
        setError(err instanceof Error ? err.message : 'Selection failed.');
      } finally {
        if (mountedRef.current) setIsWriting(false);
      }
    },
    [readOnly, hostEntity, writeCtx, onRecordTypeChanged]
  );

  // Row-2 record-number click handler (SRFR-031 / FR-A2-01) — opens the related
  // record in a Dataverse MODAL via `Xrm.Navigation.navigateTo`.
  //
  // Design contract (verbatim per spec FR-A2-01):
  //   Xrm.Navigation.navigateTo(
  //     { pageType: 'entityrecord', entityName, entityId },
  //     { target: 2, width: { value: 80, unit: '%' }, height: { value: 80, unit: '%' } }
  //   )
  //
  // `target: 2` = modal (per docs/guides/BUILD-A-NEW-WORKSPACE-WIDGET.md#L513
  // and MS Learn PageInput type). `target: 1` would REPLACE main content —
  // do NOT confuse the two.
  //
  // v1.3.6 (SRFR-043): entity name + id come from `resolveClickTarget()` which
  // is now ASYNC. For fresh picker selections the resolution is synchronous
  // (Priority 1 returns immediately). For pre-loaded records the helper calls
  // `context.webAPI.retrieveRecord` to fetch `sprk_regardingrecordurl` directly
  // from the row (works even though the URL field is not on the form; that was
  // the v1.3.5 failure mode). The click handler wraps the async work in a
  // fire-and-forget promise via `void .then(...)` so the React event handler
  // itself stays synchronous.
  //
  // Xrm-unavailable path (test harness / missing SDK) logs warn and no-ops
  // without throwing so the host form is never broken by a click on an inert
  // link.
  const handleRecordNumberClick = React.useCallback(
    (e: React.MouseEvent) => {
      e.preventDefault();

      // v1.3.6 SRFR-043 — click-time target resolution is now async because
      // pre-loaded records go through webApi.retrieveRecord. Fire-and-forget
      // via .then; errors are logged inside resolveClickTarget.
      void resolveClickTarget(selectedTarget, context.webAPI, hostEntity, getHostRecordId()).then(clickTarget => {
        const entityName = clickTarget?.entityName;
        const entityId = clickTarget?.entityId;

        // Empty-state guard — no picker selection AND no bound URL/id to derive
        // a target from. Silent no-op is intentional to keep the host form
        // safe under partially-populated states (e.g., mid-load, cleared, or
        // brand-new blank form).
        if (!entityName || !entityId) {
          console.warn(
            '[RegardingResolver] Cannot open modal — entityName or entityId not resolved from selection or bound fields.'
          );
          return;
        }

        // Shared cross-frame walker (task 081 / C-8).
        const xrm = getXrm('navigation') as unknown as HostXrm | undefined;
        if (typeof xrm?.Navigation?.navigateTo !== 'function') {
          // Xrm unavailable — test harness, canvas app, or missing SDK. Warn
          // (developer-visible), do not throw (host-safe).
          console.warn(
            '[RegardingResolver] Xrm.Navigation.navigateTo unavailable; cannot open regarding record modal.'
          );
          return;
        }

        // Promise handling: navigateTo returns a Promise per MS docs. Rejection
        // (record deleted, no privilege, user cancelled) must NOT surface as an
        // unhandled rejection or crash the host form.
        //
        // v1.3.7 (SRFR-044): call as `xrm.Navigation.navigateTo(...)` — NOT
        // via an extracted `const navigateTo = xrm.Navigation.navigateTo`
        // reference. The extracted reference loses `this`; the platform impl
        // accesses `this.Navigation._clientApiExecutor` internally and throws
        // `TypeError: Cannot read properties of undefined (reading '_clientApiExecutor')`
        // when unbound. Method-call form preserves `this`.
        try {
          // `record` OOB size (85%×85%) — record-modal-selection.md invariant
          // (spec FR-11/FR-18, task 090); was an ad-hoc 80%×80% literal.
          const result = xrm.Navigation.navigateTo(
            { pageType: 'entityrecord', entityName, entityId },
            {
              target: 2,
              width: OOB_MODAL_SIZES.record.width,
              height: OOB_MODAL_SIZES.record.height,
            }
          );
          if (result && typeof (result as Promise<unknown>).catch === 'function') {
            (result as Promise<unknown>).catch((err: unknown) => {
              console.warn('[RegardingResolver] Xrm.Navigation.navigateTo rejected:', err);
            });
          }
        } catch (err) {
          // Defensive: synchronous throw from a stubbed / non-conformant Xrm.
          console.warn('[RegardingResolver] Xrm.Navigation.navigateTo threw:', err);
        }
      });
    },
    [selectedTarget, context.webAPI, hostEntity]
  );

  const hasRecordNumber = typeof boundRecordNumber === 'string' && boundRecordNumber.trim().length > 0;

  // v1.4.9 (UAT 2026-08-17) — resolve the Name cell's display value with a
  // precedence chain instead of single-sourcing the (fragile on the
  // auto-detect path) bound pass-through prop:
  //   1. boundRecordName — the bound `regardingRecordNameField.raw`. The normal
  //      working path; symmetric with how the Number cell reads its value.
  //   2. selectedTarget?.recordName — the name the resolver just resolved
  //      in-session (populated by BOTH the manual-pick handler AND the
  //      auto-detect Phase 1/2b writes). Covers CREATE mode (no row to read).
  //   3. resolvedName — read straight off the host row via context.webAPI when
  //      the bound value is empty at render (UPDATE mode / read-only / fresh
  //      load where selectedTarget is null). Mirrors the SRFR-043 URL fix.
  const boundName = typeof boundRecordName === 'string' && boundRecordName.trim().length > 0 ? boundRecordName : null;
  const selectedName =
    typeof selectedTarget?.recordName === 'string' && selectedTarget.recordName.trim().length > 0
      ? selectedTarget.recordName
      : null;
  const displayName = boundName ?? selectedName ?? resolvedName;
  const hasRecordName = typeof displayName === 'string' && displayName.trim().length > 0;

  // v1.3.1 (SRFR-034 §5) — refresh handler wraps the module-level internal
  // helper as a stable useCallback so the onClick reference is stable across
  // re-renders.
  const handleRefreshClick = React.useCallback(() => {
    void handleRefreshInternal();
  }, []);

  // ---------------- Render ----------------
  //
  // v1.3.4 layout (SRFR-039):
  //   - Row 1 title uppercased + styled to match OOB section-header (SRFR-034 §1 + §4, weight 600 per SRFR-037).
  //   - Row 1 "actions" area holds refresh (LEFT) + PolymorphicPicker (RIGHT) (SRFR-034 §5).
  //   - PolymorphicPicker trigger icon flipped horizontally via CSS transform (SRFR-034 §3).
  //   - Row 2 = 1/3:2/3 CSS grid: LEFT record-number Link (SRFR-031 modal-open), RIGHT record-name plain-text Text.
  //   - Row 2 top-aligned OOB-parity labels above each cell ("Regarding Number" / "Regarding Name").
  //   - Empty cells hide entirely (no em-dash placeholder).
  //   - Version footer gated on `showVersionFooter` (SRFR-034 §2).

  return (
    <div className={styles.container} data-testid="regarding-resolver-root">
      {error && (
        <MessageBar intent="error" data-testid="regarding-resolver-error">
          <MessageBarBody>{error}</MessageBarBody>
        </MessageBar>
      )}
      {warning && (
        <MessageBar intent="warning" data-testid="regarding-resolver-still-filing-warning">
          <MessageBarBody>{warning}</MessageBarBody>
        </MessageBar>
      )}

      {/* Row 1 — OOB-styled title (left) + refresh + PolymorphicPicker (right) */}
      <div className={styles.row1} data-testid="regarding-resolver-row-1">
        <Text className={styles.title} data-testid="regarding-resolver-title">
          {title}
        </Text>
        <div className={styles.row1Actions}>
          {!readOnly && (
            <Toolbar className={styles.refreshToolbar} size="small" aria-label="Refresh actions">
              <Tooltip content="Refresh form" relationship="label" withArrow>
                <ToolbarButton
                  icon={<ArrowClockwiseRegular />}
                  aria-label="Refresh form"
                  data-testid="regarding-resolver-refresh"
                  onClick={handleRefreshClick}
                />
              </Tooltip>
            </Toolbar>
          )}
          <div className={styles.pickerContainer}>
            <PolymorphicPicker
              catalog={pickerCatalog}
              webApi={context.webAPI as unknown as IPolymorphicPickerWebApi}
              // Pass the resolved title so the picker's aria/tooltip surface
              // remain accessible ("Select related record"). The visible
              // duplicate is suppressed via the pickerContainer style below
              // (which also targets the picker's own title span).
              title={title}
              onSelect={handlePickerSelect}
              readOnly={readOnly}
              disabled={isWriting}
              onError={setError}
            />
          </div>
        </div>
      </div>

      {/* Row 2 — v1.3.4 (SRFR-039): 1/3 : 2/3 grid layout with top-aligned
          OOB-parity labels. Left cell = number hyperlink (SRFR-031 modal-open
          preserved). Right cell = plain-text name (NOT a Link). Empty cells
          hide entirely. */}
      <div className={styles.row2} data-testid="regarding-resolver-row-2">
        {hasRecordNumber && (
          <div className={styles.numberCell} data-testid="regarding-resolver-number-cell">
            <Text className={styles.fieldLabel} data-testid="regarding-resolver-number-label">
              Regarding Number
            </Text>
            <Link
              className={styles.recordNumber}
              role="link"
              data-testid="regarding-resolver-record-number"
              onClick={handleRecordNumberClick}
            >
              {boundRecordNumber}
            </Link>
          </div>
        )}
        {hasRecordName && (
          <div className={styles.nameCell} data-testid="regarding-resolver-name-cell">
            <Text className={styles.fieldLabel} data-testid="regarding-resolver-name-label">
              Regarding Name
            </Text>
            <Text className={styles.recordName} data-testid="regarding-resolver-record-name">
              {displayName}
            </Text>
          </div>
        )}
      </div>

      {showVersionFooter && (
        <div className={styles.footer} data-testid="regarding-resolver-footer">
          <Text className={styles.versionText} data-testid="regarding-resolver-version">
            v{version} • Built {BUILD_DATE}
          </Text>
        </div>
      )}
    </div>
  );
};
