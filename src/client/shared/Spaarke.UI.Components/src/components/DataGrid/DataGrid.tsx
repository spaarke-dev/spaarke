/**
 * `<DataGrid configId={...} />` — the core component of the Spaarke DataGrid framework.
 *
 * Configuration-driven Dataverse grid built on Fluent v9 native `DataGrid` primitives:
 * - Three-tier config resolution (explicit `overrides` → `sprk_configjson` → metadata + layoutXml → framework defaults)
 * - Native selection (`selectionMode="multiselect"`) — NO hand-rolled checkbox column
 * - Native sort (`sortable` + `createTableColumn({ compare })`); the grid holds the sort column/direction and hands it to
 *   Fluent (`sortState`), so a header-cell click and the column menu's "A to Z" / "Z to A" set the same sort
 * - Native column resize (`resizableColumns` + `columnSizingOptions`) — NO drag handles
 * - Native keyboard nav (`focusMode="composite"`) — NO `onKeyDown` switch
 * - Lazy infinite-scroll paging (FetchXML paging-cookie chain via {@link useLazyLoad})
 * - `DataGridContextProvider` mounted internally so extensions can call {@link useDataGridContext}
 *
 * **Spec source**: projects/spaarke-datagrid-framework-r1/design.md §6, §11.5.1
 * **FR**: FR-DG-01 (component contract), FR-DG-04 (three-tier resolution),
 *         FR-DG-11 (Fluent native exploitation), FR-DG-12 (lazy paging),
 *         FR-DG-15 (useDataGridContext hook)
 * **ADR**: ADR-021 (Fluent v9 + dark mode), ADR-022 (React-16-safe)
 *
 * **NO @fluentui/react v8 imports. NO raw hex. NO useId / useSyncExternalStore / createRoot.**
 *
 * @see SearchResultsGrid.tsx — closest existing Fluent v9 native DataGrid usage
 */

import * as React from 'react';
import {
  DataGrid as FluentDataGrid,
  DataGridHeader,
  DataGridRow,
  DataGridHeaderCell,
  DataGridBody,
  DataGridCell,
  createTableColumn,
  MessageBar,
  MessageBarBody,
  Button,
  Spinner,
  Text,
  Link,
  makeStyles,
  mergeClasses,
  shorthands,
  tokens,
  webLightTheme,
  type Theme,
  type TableColumnDefinition,
  type DataGridProps as FluentDataGridProps,
  type TableRowId,
  type TableColumnSizingOptions,
} from '@fluentui/react-components';

import type { IDataverseClient, EntityMetadata, SavedQueryResult } from '../../services/IDataverseClient';
import { XrmDataverseClient } from '../../services/XrmDataverseClient';
import { OOB_MODAL_SIZES } from '../../utils/adapters/oobModalSizes';
import { cleanGuid } from '../../utils/guid';
import { odataFormattedValueOf } from '../../utils/formattedValue';
import { getXrm } from '../../utils/xrmContext';
import type { CommandBarAction, DataGridConfiguration, MembershipFilter } from '../../types/DataGridConfiguration';
import { fetchConfigRecord, resolveSource } from './resolveGridSource';
import {
  DataGridContextProvider,
  type DataGridContextValue,
  type DataGridParentContext,
} from '../../hooks/useDataGridContext';
import { dataGridTokens } from './tokens';
import { dataGridCellStyle, dataGridHeaderCellStyle } from './cellStyles';
import {
  collectRequestedAttributeNames,
  resolveConfig,
  resolveEffectiveAvailableViews,
  resolveEffectivePageSize,
  type DataGridOverrides,
  type ResolvedConfig,
  type ResolvedColumn,
} from './configResolution';
import { useLazyLoad } from './useLazyLoad';
import { useHostRowSource, type DataGridRowSource, type DataGridRowNoun } from './useHostRowSource';
import { RowActionsCell, ROW_ACTIONS_COLUMN_ID, rowActionsColumnWidth, type DataGridRowAction } from './RowActionsCell';
import { TruncatedCellText } from './TruncatedCellText';
import {
  overlayParentContextFilter,
  overlayHostFilters,
  overlayMembershipFilter,
  type HostFilterCondition,
} from './fetchXmlOverlay';
import type { MembershipResolver } from '../../services/membership';
import {
  CommandBar as DataGridCommandBar,
  commandBarHasItems,
  type DataGridHostCommand,
} from './commandBar/CommandBar';
import type { ExportCellText } from './commandBar/csvExport';
import { objectCellText } from './objectCellText';
import { discoverChips, augmentFetchXmlWithChips, type ChipDescriptor, type ChipState } from './filterChips';
import { HeaderCellContent } from './HeaderCellContent';
import { ViewSelector, type SavedView } from './ViewSelector';
import { useDataGridExternalHost } from './DataGridExternalHost';
import type { SavedQuerySummary } from '../../services/IDataverseClient';
import { thinScrollbarStyle } from '../../theme/scrollbar';
import { isDateOnlyString, parseDueDate } from '../../utils/dateLocal';

// ─────────────────────────────────────────────────────────────────────────────
// Props
// ─────────────────────────────────────────────────────────────────────────────

/** Host-side context object passed to event handlers. */
export interface DataGridHostContext {
  configId: string;
  entityName: string;
  parentContext?: DataGridParentContext;
  selectedIds: string[];
}

/** A column sort: the column's name (its logical name, as in the grid configuration) and the direction. */
export interface DataGridSortSetting {
  columnId: string;
  direction: 'ascending' | 'descending';
}

/**
 * The part of a grid's look a user can change and a host may want to keep: the widths of columns the user dragged and the
 * column the user sorted by. Plain data, so the host decides where and whether it is stored (ADR-012: no storage in the
 * shared lib). Used both ways: `initialSettings` hands it to the grid, `onSettingsChange` reports it back.
 */
export interface DataGridSettings {
  /** Column name → width in px, for the columns the user resized. A column not listed keeps the grid's own fit. */
  widths?: Readonly<Record<string, number>>;
  /** The sorted column. Absent: not sorted by the user (the configured order). */
  sort?: DataGridSortSetting;
}

/**
 * Props for {@link DataGrid}.
 *
 * `dataverseClient` is OPTIONAL — defaults to `new XrmDataverseClient()` per spec FR-DG-01.
 * Non-MDA hosts (Code Pages outside Dataverse, workspace widgets, Storybook stories) MUST
 * pass an explicit client (`BffDataverseClient` from task 015 once it lands, or a mock).
 * The `XrmDataverseClient` default itself throws a clear error if `Xrm` is unavailable at
 * runtime — see `XrmDataverseClient.ts`.
 */
export interface DataGridProps {
  /** REQUIRED — GUID of the `sprk_gridconfiguration` record to render. */
  configId: string;

  /**
   * OPTIONAL — Dataverse access implementation.
   * Defaults to `new XrmDataverseClient()` (MDA hosts). Non-MDA hosts MUST pass an
   * explicit client (Storybook: mock; Code Pages outside MDA: BffDataverseClient).
   */
  dataverseClient?: IDataverseClient;

  /** OPTIONAL — drill-through context (e.g., current Matter on form embed). */
  parentContext?: DataGridParentContext;

  /**
   * OPTIONAL — host-injected FetchXML conditions overlaid onto the resolved query.
   *
   * Permanent third composition layer (after savedquery base + parent-context overlay,
   * before chip augmentation). Designed for hosts that own their own filter UI (e.g.
   * the SpaarkeAi Calendar workspace widget's filter row) and need to translate that
   * state into FetchXML at runtime without writing it to a savedquery.
   *
   * For stability across re-renders, pass a memoized array (e.g. `useMemo`); the
   * framework re-runs the composition pipeline when this prop's identity changes.
   *
   * See {@link HostFilterCondition} for the value shape + supported operators.
   */
  hostFilters?: ReadonlyArray<HostFilterCondition>;

  /**
   * OPTIONAL — resolver for the `behavior.membershipFilter` feature. When the
   * resolved config declares `behavior.membershipFilter` AND this prop is
   * supplied, the framework resolves the caller's membership record ids (via the
   * shared membership service) and overlays an `IN(ids)` condition — scoping the
   * grid to "records the user is on", broader than `ownerid eq-userid`.
   *
   * The shared lib is context-agnostic (ADR-012), so the host injects the
   * resolver — typically `createMembershipResolver(authFetch)` from
   * `@spaarke/ui-components/services/membership`, built from the host's
   * `authenticatedFetch`. When ABSENT, `membershipFilter` degrades gracefully:
   * no overlay is applied and the base savedquery runs (the correct behavior for
   * pure MDA form-subgrids that have no BFF token).
   *
   * Pass a referentially-stable resolver (`useMemo`/`useCallback`) so the resolve
   * effect does not re-run every render.
   */
  membershipResolver?: MembershipResolver;

  /**
   * OPTIONAL — fires every time `useLazyLoad` resolves a fresh records page.
   *
   * Receives the full accumulated records array (page 1 ∪ page 2 ∪ ...), allowing
   * the host to derive aggregate state (e.g. the Calendar widget's per-date event
   * counts for its calendar strip dot indicators). Fires after every page fetch,
   * including the initial load and any lazy "load more" page.
   *
   * Mirrors the legacy `GridSection.onRecordsLoaded` contract — host code that
   * previously consumed `GridSection` can pass the same handler in.
   */
  onRecordsLoaded?: (records: ReadonlyArray<Record<string, unknown>>) => void;

  /** OPTIONAL — fires when the user clicks the primary-name link on a row. */
  onRecordOpen?: (recordId: string, record: Record<string, unknown>, ctx: DataGridHostContext) => void;

  /** OPTIONAL — fires when the user invokes a per-row action (see `rowActions`). */
  onRecordAction?: (
    actionId: string,
    recordId: string,
    record: Record<string, unknown>,
    ctx: DataGridHostContext
  ) => void;

  /** OPTIONAL — fires when the user invokes a command bar action. */
  onCommandInvoke?: (commandId: string, selectedIds: string[], ctx: DataGridHostContext) => void;

  /**
   * OPTIONAL — override for the built-in `create-form` (`+ New`) command. When
   * supplied, clicking New calls this INSTEAD of the default OOB create form
   * (`Xrm.Navigation.openForm`) — the OOB form is fully suppressed, not opened
   * in addition. Hosts use this to route New to a custom surface (e.g. the
   * Analysis grid opens the tabbed Quick Start modal). Absent = default OOB
   * create form (unchanged for every other grid). `onCommandInvoke` still fires
   * first as an observer.
   */
  onCreateNew?: () => void;

  /**
   * OPTIONAL — a counter the HOST bumps to make the grid re-fetch (the same re-fetch as the command bar's Refresh), for a
   * change the grid cannot see: a record a host-opened wizard just created (`onCreateNew`). The first value is the
   * starting point, not a refresh; every later, different value refreshes. Absent = unchanged for every other grid.
   * (spaarke-ip-module-r1 task 042.)
   */
  refreshSignal?: number;

  /**
   * OPTIONAL — commands the HOST adds to the grid's command bar, beyond what the
   * `sprk_gridconfiguration` record and the built-ins give (for example a "Submit"
   * action that opens a host-owned dialog). Generic: the host owns the behaviour
   * (`onInvoke`); the grid only places and renders the button. Placement: first
   * in the bar, in the order supplied, then the normal inline limit / overflow
   * rules; an `id` equal to a configured or built-in item is skipped (a host command never replaces one; a console.warn names it).
   * Absent or empty = the command bar is unchanged for every other grid.
   * `onCommandInvoke` still fires first as an observer. Pass a stable array
   * (`useMemo`).
   *
   * See {@link DataGridHostCommand}.
   */
  hostCommands?: ReadonlyArray<DataGridHostCommand>;

  /**
   * OPTIONAL — the HOST supplies the rows (spaarke-SPA-external-access-platform-r4 task 023a). A page loader:
   * `rowSource({ page, pageSize, signal }) → Promise<{ rows, hasMore, truncated? }>`.
   *
   * When given, the grid still loads the configuration and entity metadata (`configId`) and takes its columns,
   * labels and renderers from them, but it runs NO FetchXML query (no `retrieveMultipleRecords`), no filter chips,
   * no host-filter / parent-context / membership overlay. Paging stays the grid's lazy scroll (ADR-051): page N+1 is
   * requested while `hasMore` is true. A rejected page shows the grid's error banner; `truncated: true` shows a
   * notice that the list is incomplete. The in-flight request's `signal` is aborted on unmount and on reload.
   * Sorting stays inside the grid (over the loaded rows). Data fetching stays with the host (ADR-012).
   *
   * The latest callback is read on every request, so an inline function does not reload the grid; change
   * `rowSourceKey` to reload page 1. Absent = the FetchXML path, unchanged.
   */
  rowSource?: DataGridRowSource;

  /** OPTIONAL — with `rowSource`: change it to reload page 1 (e.g. after the host uploads or deletes a row). */
  rowSourceKey?: string;

  /**
   * OPTIONAL — with `rowSource`: the noun for the rows in the incomplete-list notice, singular and plural (for
   * example `{ one: 'document', other: 'documents' }`). Default `row` / `rows`.
   */
  rowNoun?: DataGridRowNoun;

  /**
   * OPTIONAL — what an empty list shows below the column headers, in place of the configuration's
   * `display.emptyStateMessage` (for example the shared `EmptyState` with a hint that names an action only the host
   * knows the caller is offered). Shown only when the list is truly empty: never while loading, after a failed
   * load, or when the host's row source says the list is incomplete. Absent = the configuration's message, unchanged.
   */
  emptyState?: React.ReactNode;

  /**
   * OPTIONAL — per-row actions the HOST adds as the grid's LAST column (fixed width, not resizable, not sortable).
   * Each is an icon button whose tooltip equals its aria-label; activating it calls
   * `onRecordAction(action.id, recordId, record, ctx)`. An action whose `isVisible(record)` returns false is NOT
   * rendered for that row (hide, don't disable). Past an inline limit (3) the rest fold into a "More actions" menu.
   * Absent or empty = no actions column. Pass a stable array (`useMemo`).
   *
   * See {@link DataGridRowAction}.
   */
  rowActions?: ReadonlyArray<DataGridRowAction>;

  /**
   * OPTIONAL — ellipsis + tooltip on truncated text cells (see `DisplayConfig.truncateWithTooltip`). When set, wins
   * over the configuration's `display.truncateWithTooltip`; when absent, the configuration decides (default off).
   */
  truncateWithTooltip?: boolean;

  /**
   * OPTIONAL — the column widths and sort to START with (spaarke-SPA-external-access-platform-r4 task 032, FR-19).
   * Read once, when the grid mounts; a later change to it is ignored (use `settingsResetKey` to return to the defaults).
   * A width is a width the user dragged: it is kept (never below the column's minimum) and the grid stops fitting
   * columns to the container once any is present, exactly as after a drag. A column name the configuration does not
   * have, a width that is not a positive finite number of at most 2000 px and a sort on an unknown column are dropped. Absent = the
   * configured widths and order, unchanged. See {@link DataGridSettings}.
   */
  initialSettings?: DataGridSettings;

  /**
   * OPTIONAL — reports the user's current {@link DataGridSettings} every time they change: the user resizes a column or
   * sorts, or a `settingsResetKey` reset clears something (then with empty widths and no sort), so the host can store
   * them. Never called with settings equal to the last ones reported or handed in, so it is not called just because
   * the grid mounted with `initialSettings`; but a stored width for a column the configuration does not have is pruned
   * once the columns load, and that prune IS reported (the settings then differ from the ones handed in). While a
   * column is being dragged it can fire on every pointer step: a host that stores them should be cheap or debounce.
   * Absent = nothing is reported (the user can still sort and resize; it is just not remembered). The grid never stores
   * anything itself.
   */
  onSettingsChange?: (settings: DataGridSettings) => void;

  /**
   * OPTIONAL — "Clear all": when this value CHANGES (not on mount), the grid returns to its configured widths
   * (the container fit comes back) and its configured order (no user sort), clears every column filter (the filter
   * chip state, so the header filter indicators go and the query runs unfiltered), and reports the empty settings
   * through `onSettingsChange` (the filters are not part of the settings: the host stores widths and sort only).
   * The host owns the command that triggers it (see `hostCommands`) and clears its own store.
   * Absent = no reset signal.
   */
  settingsResetKey?: number | string;

  /**
   * OPTIONAL — built-in actions this HOST does not offer, whatever the configuration says (e.g. `['create-form']`
   * when the host adds its own create commands through `hostCommands`). Forwarded to the command bar; see
   * `CommandBarProps.hiddenBuiltInCommands`. Pass a stable array. Absent = unchanged.
   */
  hiddenBuiltInCommands?: ReadonlyArray<CommandBarAction>;

  /** OPTIONAL — escape-hatch overrides for column renderers, badge map, filter chip allowlist. */
  overrides?: DataGridOverrides;

  /**
   * OPTIONAL — spaarke-dataset-grid-framework-r2 FR-03 (DEF-005c, 2026-07-02).
   *
   * Per-instance `pageSize` override supplied by the host (typically a
   * LegalWorkspace section factory forwarding
   * `SectionInstance.overrides.pageSize`). Participates in the three-tier
   * precedence chain via `configResolution.resolveEffectivePageSize`:
   *
   *   1. this prop (highest — per-placement)
   *   2. resolved config record's `behavior.pageSize`
   *   3. framework default (25, per FR-07)
   *
   * A value of 0 / negative / non-finite is treated as "unset" and falls
   * through to the next tier. Omit or pass `undefined` for the standard
   * config-driven behavior.
   */
  pageSize?: number;

  /**
   * OPTIONAL — spaarke-dataset-grid-framework-r2 FR-03 (DEF-005c, 2026-07-02).
   *
   * Per-instance savedquery allowlist override supplied by the host (typically
   * a LegalWorkspace section factory forwarding
   * `SectionInstance.overrides.availableViews`). When set (non-empty), REPLACES
   * (does not intersect with) the config-level
   * `SourceSavedQuery.availableViews` (FR-05) via
   * `configResolution.resolveEffectiveAvailableViews`.
   *
   * Empty array is treated as "no filter" (falls through to config-level
   * allowlist) — mirrors `filterAvailableViews` empty-array semantics and
   * avoids the empty-picker footgun.
   */
  availableViewsAllowlist?: string[];

  /**
   * OPTIONAL — active Fluent v9 theme. Passed to inner CommandBar so dialog portals
   * resolve dark/light correctly (NFR-03). Defaults to `webLightTheme`. Hosts that
   * render the grid inside a themed `<FluentProvider>` SHOULD pass the same theme.
   */
  theme?: Theme;

  /**
   * OPTIONAL — fires when the user clicks the back arrow next to the view picker.
   * When undefined, the back arrow is HIDDEN. Custom Pages should pass a handler
   * that closes the dialog (typically `() => window.close()`).
   */
  onBack?: () => void;

  /**
   * OPTIONAL — show the header's built-in saved-view selector. Defaults to `true`
   * (every existing host keeps its view picker unchanged). Set `false` when the host
   * owns its OWN view switcher above the grid and the built-in one would duplicate it
   * (e.g. the reconciliation workspace's dedicated "Email Review views" selector —
   * email-communication-intelligence-r2 item 1, owner UAT 2026-08-19). Suppresses only
   * the header-left picker; the command bar, filters, and grid are unaffected. With the picker off, the grid
   * does not fetch the entity's sibling saved-query list either (unified-access-control-r2 task 157, F1).
   *
   * IGNORED inside the external SPA (`DataGridExternalHost`): there the picker is always off, whatever this
   * prop says, and the saved-query list is never requested.
   */
  showViewSelector?: boolean;

  /**
   * OPTIONAL — replace the header's saved-view selector with a HOST-OWNED view list
   * rendered in the SAME native toolbar position (header-left). When supplied, the
   * built-in saved-query selector is bypassed and these views render instead —
   * selecting one calls `onViewChange` (the host swaps the grid's `configId`). Use
   * this when the host's views are separate grid CONFIGURATIONS rather than sibling
   * saved queries (e.g. the reconciliation "Email Review views" — each a distinct
   * `sprk_gridconfiguration`). Gives a native dataset-grid look with one selector,
   * IN the toolbar (email-communication-intelligence-r2 item 2, owner UAT 2026-08-19).
   * Ignored when `showViewSelector` is `false`.
   */
  externalViews?: {
    views: ReadonlyArray<SavedView>;
    activeViewId: string;
    onViewChange: (viewId: string) => void;
  };

  /** OPTIONAL — additional class merged AFTER component classes (per Spaarke convention). */
  className?: string;
}

// ─────────────────────────────────────────────────────────────────────────────
// Styles — `makeStyles` at MODULE SCOPE (NEVER inside component) per ADR-021
// ─────────────────────────────────────────────────────────────────────────────

const useStyles = makeStyles({
  root: {
    // Outer wrapper is purely structural — the visual depth lives on the two
    // nested cards (`headerCard` + `innerCard`) so they read as separate
    // sections in the Power Apps OOB style. Outer surface stays flush with the
    // host modal background.
    //
    // Generous outer padding so the two cards have visible breathing room
    // from the modal frame — matches the Power Apps OOB layout dimensions
    // (see notes/testing-screenshots/oob-layout-dimensions.jpg) and gives the
    // two cards the polished depth that the sprk_invoicespage drill-through
    // ships. **CRITICAL host requirement**: the Code Page shell `index.html`
    // MUST set `*, *::before, *::after { box-sizing: border-box; }` — otherwise
    // this padding adds to the 100%-of-viewport size and the grid overflows.
    // See sprk_invoicespage/index.html for the canonical reset.
    //
    // **Task 035-fix-iteration-3 (2026-06-03)**: paddings restored to L/M after
    // iteration 2 shrunk them to S/S and killed the visual card chrome. The
    // actual root cause of the iteration 1 overflow was a missing `box-sizing`
    // reset in EventsPage's index.html (since added) — NOT the padding values.
    // `minHeight: 0` retained as the canonical flex-overflow fix; without it,
    // the natural content height of the inner card defeats `flex: 1` shrinkage.
    display: 'flex',
    flexDirection: 'column',
    width: '100%',
    height: '100%',
    // min-width: 0 is required on EVERY ancestor of an overflow:auto element
    // so the flex chain can shrink below its content's intrinsic width. Without
    // this, a wide FluentDataGrid inside gridScroll forces every ancestor to
    // grow to fit the columns (operator round 5 feedback: grid is 1548px wide
    // and the section card grew to 1548px instead of constraining to its tab
    // width). Same fix applied to innerCard + gridScroll below.
    minWidth: 0,
    minHeight: 0,
    position: 'relative',
    backgroundColor: tokens.colorNeutralBackground2,
    overflow: 'hidden',
    rowGap: tokens.spacingVerticalM,
    paddingTop: tokens.spacingVerticalM,
    paddingLeft: tokens.spacingHorizontalL,
    paddingRight: tokens.spacingHorizontalL,
    paddingBottom: tokens.spacingVerticalM,
  },
  gridScroll: {
    flex: 1,
    minHeight: 0,
    minWidth: 0,
    overflow: 'auto',
    position: 'relative',
    // Inset the rows away from the inner-card border so per-row bottom borders
    // stop short of the outer card edge (Power Apps OOB pattern — the grid
    // sits inside its container with breathing room on the left/right).
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
    // Canonical thin, theme-aware scrollbar (the "modern grey scrollbar"). Replaces
    // this file's former inline copy that drifted to `colorNeutralStroke2` / 4px —
    // see `.claude/patterns/ui/thin-scrollbar.md` (it called out this exact drift).
    ...thinScrollbarStyle,
  },
  loadingOverlay: {
    position: 'absolute',
    top: 0,
    left: 0,
    right: 0,
    bottom: 0,
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    backgroundColor: dataGridTokens.container.background,
    opacity: 0.85,
    zIndex: 10,
  },
  loadMoreContainer: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    ...shorthands.padding(tokens.spacingVerticalM),
  },
  // ai-spaarke-ai-workspace-UI-r1 iter 2 round 8 (2026-06-09):
  // Override FluentDataGrid's hardcoded `min-width: fit-content` inline style.
  // The Fluent v9 DataGrid sets that inline on its <div role="grid"> root —
  // confirmed via DOM inspector — which forces the table to expand to its
  // column-sum width regardless of parent constraints. Without overriding it,
  // every min-width:0 fix in the ancestor chain (rounds 6+7) was undone at
  // the table itself. CSS class with `!important` beats inline style; we use
  // Griffel's child-selector escape so the class targets the FluentDataGrid
  // inside our scroll container precisely.
  gridTableOverride: {
    '& > [role="grid"]': {
      minWidth: '0 !important',
      maxWidth: '100% !important',
    },
  },
  emptyState: {
    // Sits inside gridScroll BELOW the (always-rendered) FluentDataGrid header
    // row so the column-header chevron menus (Filter by / Sort) stay reachable
    // when a filter returns 0 rows. Power Apps OOB pattern.
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    justifyContent: 'center',
    columnGap: tokens.spacingVerticalS,
    rowGap: tokens.spacingVerticalS,
    color: tokens.colorNeutralForeground3,
    minHeight: '120px',
    ...shorthands.padding(tokens.spacingVerticalXXL),
  },
  sentinel: {
    height: '1px',
    width: '100%',
  },
  // Shared with SearchResultsGrid (SemanticSearch) via ./cellStyles (#2866).
  cell: dataGridCellStyle,
  headerCell: dataGridHeaderCellStyle,
  primaryNameLink: {
    color: dataGridTokens.primaryNameLink.color,
    fontWeight: dataGridTokens.primaryNameLink.fontWeight,
    textDecorationLine: 'none',
    cursor: 'pointer',
    ':hover': {
      textDecorationLine: 'underline',
    },
  },
  /** Primary-name link inside a truncate-with-tooltip cell (task 023a): clamp to the cell and ellipsise. */
  primaryNameLinkTruncate: {
    display: 'inline-block',
    maxWidth: '100%',
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
    verticalAlign: 'bottom',
  },
  /** Screen-reader-only header label of the row-actions column (task 023a). */
  visuallyHidden: {
    position: 'absolute',
    width: '1px',
    height: '1px',
    overflow: 'hidden',
    clip: 'rect(0 0 0 0)',
    whiteSpace: 'nowrap',
  },
  /** Host row-source banners (error / truncated notice) above the rows (task 023a). */
  hostRowsBanner: {
    flexShrink: 0,
  },
  /**
   * Header CARD — own card with border + matching depth. Holds:
   *   [← | ViewSelector ⌄]            [Refresh] [Delete] [⌄] [⋯]
   * Matches the grid card visual so the modal reads as two equal sections,
   * per `projects/spaarke-datagrid-framework-r1/notes/testing-screenshots/oob-view-modal.jpg`.
   *
   * `minWidth: 0` + `overflow: hidden` are critical — without them the right-
   * side CommandBar (with subtle buttons + overflow menu) can extend past the
   * dialog viewport when many commands are configured.
   */
  headerCard: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    columnGap: tokens.spacingHorizontalM,
    paddingTop: tokens.spacingVerticalXS,
    paddingBottom: tokens.spacingVerticalXS,
    paddingLeft: tokens.spacingHorizontalS,
    paddingRight: tokens.spacingHorizontalXS,
    backgroundColor: tokens.colorNeutralBackground1,
    ...shorthands.border('1px', 'solid', tokens.colorNeutralStroke3),
    borderRadius: tokens.borderRadiusMedium,
    boxShadow: tokens.shadow4,
    flexShrink: 0,
    minWidth: 0,
    overflow: 'hidden',
  },
  /**
   * Inner grid CARD — wraps the FilterChipBar + grid header/body + footer. Same
   * border + depth as `headerCard` so the two sections read as equals.
   */
  innerCard: {
    display: 'flex',
    flexDirection: 'column',
    flex: 1,
    minHeight: 0,
    minWidth: 0,
    backgroundColor: tokens.colorNeutralBackground1,
    ...shorthands.border('1px', 'solid', tokens.colorNeutralStroke3),
    borderRadius: tokens.borderRadiusMedium,
    boxShadow: tokens.shadow4,
    overflow: 'hidden',
  },
  /** Vertical divider between the back arrow and the view selector label. */
  backDivider: {
    width: '1px',
    height: '24px',
    backgroundColor: tokens.colorNeutralStroke2,
    marginLeft: tokens.spacingHorizontalXS,
    marginRight: tokens.spacingHorizontalXS,
    flexShrink: 0,
  },
  headerLeft: {
    display: 'flex',
    alignItems: 'center',
    minWidth: 0,
  },
  title: {
    color: tokens.colorNeutralForeground1,
    fontWeight: tokens.fontWeightSemibold,
    // Power Apps "Active Invoices" title is ~fontSizeBase500 (20px).
    fontSize: tokens.fontSizeBase500,
    lineHeight: tokens.lineHeightBase500,
  },
  footer: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'flex-start',
    // Footer is taller than a single row so the "Rows: N" text reads as a
    // distinct status band rather than a cell remnant.
    paddingTop: tokens.spacingVerticalM,
    paddingBottom: tokens.spacingVerticalM,
    paddingLeft: tokens.spacingHorizontalL,
    paddingRight: tokens.spacingHorizontalL,
    backgroundColor: tokens.colorNeutralBackground1,
    ...shorthands.borderTop('1px', 'solid', tokens.colorNeutralStroke2),
    color: tokens.colorNeutralForeground3,
    fontSize: tokens.fontSizeBase200,
    flexShrink: 0,
    minHeight: '40px',
  },
  errorBanner: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    ...shorthands.padding(tokens.spacingVerticalL),
    color: tokens.colorPaletteRedForeground1,
    backgroundColor: tokens.colorPaletteRedBackground1,
  },
  // The configuration-load banner: the sentence and its Try again button side by side.
  errorBannerWithAction: {
    columnGap: tokens.spacingHorizontalM,
  },
});

/** What the grid says when its configuration could not be loaded (the detail goes to the console, not the page). */
const CONFIG_LOAD_FAILED_TEXT = 'This list could not be loaded. Try again later.';

/** What the grid says when a FetchXML page of rows could not be loaded (the detail goes to the console, not the page). */
const FETCHXML_LOAD_FAILED_TEXT = 'The rows could not be loaded. Try again.';

// ─────────────────────────────────────────────────────────────────────────────
// Helper — pretty-print arbitrary cell value into a string
// ─────────────────────────────────────────────────────────────────────────────

/**
 * Layout 1 modal size — binding standard per ai-spaarke-ai-workspace-UI-r2 FR-20.
 * Every row-open from a Spaarke DataGrid uses this exact geometry regardless of
 * entity or `rowOpen.type`. See `projects/ai-spaarke-ai-workspace-UI-r2/spec.md`.
 *
 * Sourced from `oobModalSizes.ts`'s `record` size (spec FR-11/FR-18, task 090) —
 * this constant previously duplicated the 85%×85% literal independently; it now
 * defers to the single OOB size-constants module so the two can never drift.
 */
const LAYOUT_1_NAV_OPTIONS = Object.freeze({
  target: 2,
  position: 1,
  width: OOB_MODAL_SIZES.record.width,
  height: OOB_MODAL_SIZES.record.height,
});

/**
 * Pure helper — computes the `pageInput` + `navOptions` payload for
 * `Xrm.Navigation.navigateTo` when the DataGrid's default `onRecordOpen`
 * handler is invoked.
 *
 * Extracted from `defaultRecordOpen` so it can be unit-tested in isolation
 * (per ai-spaarke-ai-workspace-UI-r2 task 002 acceptance criterion "New test
 * verifies `formId` is passed through").
 *
 * R2 unification (FR-02, FR-03, FR-20):
 *   - `formId` from `rowOpen.formId` is forwarded on the pageInput when set.
 *   - Nav options are ALWAYS the Layout 1 standard (85% × 85%, position 1,
 *     target 2). No per-entity or per-record variation.
 *   - This function does NOT dispatch on `rowOpen.type` — all row-clicks now
 *     route through `Xrm.Navigation.navigateTo`.
 */
export function buildRecordOpenNavArgs(
  entityName: string,
  recordId: string,
  rowOpen: { formId?: string } | undefined | null
): {
  pageInput: {
    pageType: 'entityrecord';
    entityName: string;
    entityId: string;
    formId?: string;
  };
  navOptions: typeof LAYOUT_1_NAV_OPTIONS;
} {
  const cleanId = cleanGuid(recordId);
  const pageInput: {
    pageType: 'entityrecord';
    entityName: string;
    entityId: string;
    formId?: string;
  } = {
    pageType: 'entityrecord',
    entityName,
    entityId: cleanId,
  };
  if (rowOpen?.formId) {
    pageInput.formId = rowOpen.formId;
  }
  return { pageInput, navOptions: LAYOUT_1_NAV_OPTIONS };
}

/**
 * The server display label for one column of a row, from either shape a host can hand the grid (task 061; D-36, #3050):
 *  1. `row['@formattedValues'][column]` - the map the BFF fetch seam attaches;
 *  2. the Dataverse annotations a row read through `Xrm.WebApi` carries: `{column}@OData.Community.Display.V1.FormattedValue`,
 *     and `_{column}_value@OData.Community.Display.V1.FormattedValue` for a lookup (see {@link odataFormattedValueOf}).
 * The map wins when both are present. Undefined when there is no label or it is not a non-blank string.
 */
export function formattedLabelOf(row: Record<string, unknown>, column: string): string | undefined {
  const map = row['@formattedValues'];
  if (map && typeof map === 'object') {
    const label = (map as Record<string, unknown>)[column];
    if (typeof label === 'string' && label.trim()) return label;
  }
  return odataFormattedValueOf(row, column);
}

/**
 * The value a cell shows, sorts and exports for `column`: `row[column]`, except for a lookup read through `Xrm.WebApi`,
 * whose row has no `{column}` key (the raw id sits under `_{column}_value`, its display name in that key's annotation).
 * There the display name stands in for the value, so the cell, the sort and the export show the name, and never the id.
 * A lookup with no name is undefined (an empty cell), as before.
 */
function cellValueOf(row: Record<string, unknown>, column: string): unknown {
  const value = row[column];
  if (value !== undefined) return value;
  return row[`_${column}_value`] !== undefined ? formattedLabelOf(row, column) : undefined;
}

/** A well-formed ISO 4217 currency code. */
const ISO_CURRENCY_CODE = /^[A-Za-z]{3}$/;

/**
 * The ISO currency code a row carries for its Money amounts, or undefined (D-35, #3046). Reads `isocurrencycode`, or
 * the `{alias}.isocurrencycode` a view's linked `transactioncurrency` returns. The grid fetches nothing to find it:
 * a row that does not already hold a code has none. A value that is not three letters is no code.
 */
function isoCurrencyCodeOf(row: Record<string, unknown>): string | undefined {
  const direct = row['isocurrencycode'];
  if (typeof direct === 'string' && ISO_CURRENCY_CODE.test(direct)) return direct;
  for (const key of Object.keys(row)) {
    if (key.toLowerCase().endsWith('.isocurrencycode')) {
      const linked = row[key];
      if (typeof linked === 'string' && ISO_CURRENCY_CODE.test(linked)) return linked;
    }
  }
  return undefined;
}

/** The code to format a cell's Money amount in: the row's, for a 'currency' cell only (other renderers ignore it). */
function currencyCodeFor(row: Record<string, unknown>, renderer: string): string | undefined {
  return renderer === 'currency' ? isoCurrencyCodeOf(row) : undefined;
}

/** Renderers whose client formatting wins over a server label: dates (task 098 calendar-day rule) and percentages. */
const CLIENT_FORMATTED_RENDERERS = new Set(['date', 'dateonly', 'datetime', 'percentage']);

/** The date renderers: the export writes the date these draw (cellExportText). */
const DATE_RENDERERS = new Set(['date', 'dateonly', 'datetime']);

/**
 * Whether a server label replaces the client rendering of a cell (task 061). Not for the client-formatted renderers.
 * It does for 'currency', plain number or Money object alike: the server label carries the row's own currency symbol,
 * and a plain number is the shape `Xrm.WebApi` returns for a Money column, so rejecting it there lost the symbol
 * (#3046). The order for a Money cell is server label, then the row's ISO code, then the plain number.
 */
function usesFormattedLabel(renderer: string): boolean {
  return !CLIENT_FORMATTED_RENDERERS.has(renderer);
}

/**
 * Formats one cell for display. Exported for tests (tasks 098, 061).
 *
 * `formattedLabel` is the server-side display string for the cell (see {@link formattedLabelOf}). It takes
 * precedence over the raw value so an option set / lookup / money value shows its label instead of JSON. The date and
 * percentage renderers ignore it (a server-formatted date carries the server's culture and zone and would undo the
 * calendar-day handling below, task 098). 'currency' takes the label, plain number or Money object (see usesFormattedLabel).
 *
 * An object with no label is never drawn as JSON or "[object Object]": a lookup shows its name (or label), a Money
 * object its amount, anything else nothing (see {@link objectCellText}).
 *
 * A Money amount with no server label is formatted in `currencyCode` (the row's ISO code, see {@link isoCurrencyCodeOf})
 * when the row has one. With no code it is the plain number (locale grouping, two decimals), with no currency symbol:
 * the grid never guesses a currency (D-35, #3046).
 */
export function renderCellValue(
  value: unknown,
  renderer: string,
  formattedLabel?: string,
  currencyCode?: string
): string {
  if (value === null || value === undefined || value === '') return '';
  if (formattedLabel && usesFormattedLabel(renderer)) {
    return formattedLabel;
  }
  // An object (not a Date; not Money, which the currency branch reads) has no label here: show its name or nothing.
  if (typeof value === 'object' && !(value instanceof Date) && renderer !== 'currency') {
    return objectCellText(value);
  }
  switch (renderer) {
    case 'currency': {
      // A Money value with no server label is the SDK object `{ value, extensionData }` (task 033): read its amount.
      const num =
        typeof value === 'object'
          ? (moneyAmountOf(value) ?? Number.NaN)
          : typeof value === 'number'
            ? value
            : Number(value);
      if (Number.isNaN(num)) return typeof value === 'object' ? objectCellText(value) : String(value);
      if (currencyCode && ISO_CURRENCY_CODE.test(currencyCode)) {
        try {
          return new Intl.NumberFormat(undefined, { style: 'currency', currency: currencyCode.toUpperCase() }).format(
            num
          );
          // eslint-disable-next-line no-restricted-syntax -- Intl throws RangeError for a code it does not know; the amount then shows as a plain number
        } catch {
          /* a code the runtime rejects: show the plain number below, never a guessed currency */
        }
      }
      return new Intl.NumberFormat(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(num);
    }
    case 'percentage': {
      const num = typeof value === 'number' ? value : Number(value);
      if (Number.isNaN(num)) return String(value);
      return `${Math.round(num * 100)}%`;
    }
    case 'dateonly': {
      // Task 098: metadata says Date Only BEHAVIOUR — the value is a calendar date ("YYYY-MM-DD"). new Date() would
      // read it as UTC midnight and show the previous day anywhere west of UTC.
      if (value instanceof Date) return Number.isNaN(value.getTime()) ? '' : value.toLocaleDateString();
      const day = parseDueDate(typeof value === 'string' ? value : null);
      return day ? day.toLocaleDateString() : String(value);
    }
    case 'date': {
      // Format DateOnly. A bare "YYYY-MM-DD" is what Dataverse returns ONLY for a Date Only BEHAVIOUR column (UserLocal
      // and TimeZoneIndependent values always carry a time and "Z"), so it is read as that calendar day even when the
      // host's metadata did not say so; an instant keeps its local-day rendering.
      if (isDateOnlyString(value)) {
        const day = parseDueDate(value);
        return day ? day.toLocaleDateString() : String(value);
      }
      try {
        return new Date(value as string | number).toLocaleDateString();
      } catch {
        return String(value);
      }
    }
    case 'datetime': {
      try {
        return new Date(value as string | number).toLocaleString();
      } catch {
        return String(value);
      }
    }
    default:
      return String(value);
  }
}

/** A plain decimal number as text (optional sign, optional exponent); keeps `Number()` from reading `'0x10'` as 16. */
const NUMERIC_TEXT = /^[+-]?(\d+\.?\d*|\.\d+)(e[+-]?\d+)?$/i;

/** A finite number from a number or a numeric string; otherwise null. */
function finiteNumberOf(raw: unknown): number | null {
  if (typeof raw === 'number') return Number.isFinite(raw) ? raw : null;
  if (typeof raw === 'string') {
    const text = raw.trim();
    if (!NUMERIC_TEXT.test(text)) return null;
    const n = Number(text);
    // An overflowing string ("1e400") is Infinity, not an amount; the comparator must never see Infinity - Infinity.
    return Number.isFinite(n) ? n : null;
  }
  return null;
}

/**
 * The amount in a raw Money cell value, or null when it has none (spaarke-SPA-external-access-platform-r4 task 033).
 *
 * The BFF module fetch returns a Money column as the SDK object `{ value: 100, extensionData: null }` (System.Text.Json
 * writes the SDK type through its public properties; `FetchService.ProjectEntity`), with the display text under
 * `@formattedValues`. The grid also meets a plain number (other hosts' clients) and a numeric string. Accepts all three;
 * `{ Value: n }` is read too. A display label such as "$1,200.00", any other object, an array, `null`, `undefined` and
 * `''` have no amount.
 */
export function moneyAmountOf(raw: unknown): number | null {
  if (raw !== null && typeof raw === 'object' && !Array.isArray(raw)) {
    const wrapped = raw as { value?: unknown; Value?: unknown };
    return finiteNumberOf(wrapped.value ?? wrapped.Value);
  }
  return finiteNumberOf(raw);
}

const MIN_COLUMN_WIDTH = 80;
const HEADER_CHAR_WIDTH = 8;
/** Cell padding (24) plus the sort chevron (about 20) plus slack. */
const HEADER_CHROME_WIDTH = 56;
/** How far a short heading may push its column past the configured width: 13 characters ("Last Activity"). */
const SHORT_HEADING_MAX_WIDTH = 13 * HEADER_CHAR_WIDTH + HEADER_CHROME_WIDTH;

/**
 * The narrowest a column may be squeezed to (D-31, #3008). The old rule, `max(80, 0.5 x width)`, left about 30px for a
 * header label once padding and the sort chevron were taken off, so short labels were cut ("Ty...") whenever the grid was
 * squeezed. Now the minimum fits the label (about 8px a character plus 56px of padding and chevron), with 80px as the
 * floor. A wide free-text column gives way instead: 0.35 of its configured width, so width flows from it to the
 * short-label columns.
 *
 * A short heading (one that fits in {@link SHORT_HEADING_MAX_WIDTH}) may push its column past the configured width: a
 * date column configured at 100px still shows "Created" in full (measured on DEV 2026-12-03: it needs about 103px). A
 * longer heading would truncate anyway, so it claims no more than the configured width, as before; only short headings
 * add width, at most 160px a column.
 *
 * This is the minimum for the container fit only. A width the user dragged or the host saved clamps to
 * {@link MIN_COLUMN_WIDTH} alone (see `columnSizingOptions`), so it can be narrower than this.
 */
function columnMinWidth(label: string, configuredWidth: number): number {
  const labelWidth = label.length * HEADER_CHAR_WIDTH + HEADER_CHROME_WIDTH;
  const labelMin = labelWidth <= SHORT_HEADING_MAX_WIDTH ? labelWidth : Math.min(labelWidth, configuredWidth);
  return Math.max(MIN_COLUMN_WIDTH, Math.round(configuredWidth * 0.35), labelMin);
}

/**
 * The comparator behind every sortable column (task 061 display-string key; task 033 Money). Returns the ascending
 * order; Fluent multiplies it by -1 for a descending sort, so both Fluent's own sort state and the host-controlled one
 * (`initialSettings.sort`, task 032) reach it the same way.
 *
 * - A Money column (renderer 'currency') compares the amount from {@link moneyAmountOf}, never the text, so $9 < $10 <
 *   $100. A row with no amount (null, undefined, '', or text with no number) sorts LOWEST: first ascending and last
 *   descending, the same place an empty cell already took when the grid compared display strings. Two empty rows tie.
 * - A column whose cell shows a server label (either row has one, not a date or percentage column) compares those
 *   labels, so an option set sorts as it reads, not by its integer (#3050). Two numbers whose labels have no letters
 *   (a labelled Whole Number or Decimal) stay numeric.
 * - Two numbers compare numerically (any renderer).
 * - Date renderers compare the raw ISO text (the display string is locale order, not time order).
 * - Everything else compares what the cell shows (an option set or lookup is an object, which would otherwise compare as
 *   "[object Object]" and never move).
 */
export function compareColumnValues(
  a: Record<string, unknown>,
  b: Record<string, unknown>,
  column: { name: string; renderer: string }
): number {
  const aVal = cellValueOf(a, column.name);
  const bVal = cellValueOf(b, column.name);
  if (column.renderer === 'currency') {
    const aAmount = moneyAmountOf(aVal);
    const bAmount = moneyAmountOf(bVal);
    if (aAmount === null || bAmount === null) {
      return aAmount === bAmount ? 0 : aAmount === null ? -1 : 1;
    }
    return aAmount - bAmount;
  }
  // A cell that shows a server label (an option set or badge read through Xrm.WebApi is an integer with a label beside
  // it) sorts on that label, before the numbers shortcut below: Draft (1) comes after Active (2) under "A to Z" (#3050).
  // The client-formatted renderers (dates, percentages) never show the label, so they skip this. Dataverse also labels
  // plain numbers ("1,200" beside 1200): two numbers whose labels hold no letters stay numeric, so 900 sorts before 1,200.
  const aLabel = formattedLabelOf(a, column.name);
  const bLabel = formattedLabelOf(b, column.name);
  const bothNumbers = typeof aVal === 'number' && typeof bVal === 'number';
  const wordy = (label: string | undefined): boolean => label !== undefined && /\p{L}/u.test(label);
  if (
    !CLIENT_FORMATTED_RENDERERS.has(column.renderer) &&
    (aLabel !== undefined || bLabel !== undefined) &&
    (!bothNumbers || wordy(aLabel) || wordy(bLabel))
  ) {
    return renderCellValue(aVal, column.renderer, aLabel).localeCompare(renderCellValue(bVal, column.renderer, bLabel));
  }
  if (typeof aVal === 'number' && typeof bVal === 'number') {
    return aVal - bVal;
  }
  // Dates sort on the raw ISO value (their display string is locale order, not time order).
  if (column.renderer === 'date' || column.renderer === 'dateonly' || column.renderer === 'datetime') {
    return String(aVal ?? '').localeCompare(String(bVal ?? ''));
  }
  // Everything else sorts on what the cell shows (task 061).
  return renderCellValue(aVal, column.renderer, formattedLabelOf(a, column.name)).localeCompare(
    renderCellValue(bVal, column.renderer, formattedLabelOf(b, column.name))
  );
}

/**
 * The CSV text for one cell: the text the grid draws for it (task 033 Money; D-34 #3045 every column). Goes through the
 * same {@link renderCellValue} + {@link formattedLabelOf} path as the cell, so an option set exports its label
 * ("Draft"), a lookup its name, a Money cell "$1,200.00", and an object with no label nothing, never
 * `{"value":1,"extensionData":null}`. The primary-name column is drawn with the 'default' renderer, so it exports as that.
 *
 * A date column exports the date the grid draws (owner decision 2026-11-24: dates are exported as shown, not as the
 * raw UTC timestamp), so a Date Only value keeps its calendar day and a date-time shows the viewer's local time. An
 * invalid date is an empty field, never "Invalid Date".
 *
 * Returns undefined (the export keeps `exportCsv`'s own formatting of the raw value) for a plain value in a percentage
 * column (a spreadsheet wants the 0-1 fraction) and for a `Date` instance in a column that is not a date column. A
 * plain string, number or boolean with no label yields the text the default formatting would write, so those are
 * byte-identical to the old export.
 */
export function cellExportText(
  record: Record<string, unknown>,
  column: { name: string; renderer: string; isPrimaryName?: boolean }
): string | undefined {
  const value = cellValueOf(record, column.name);
  const renderer = column.isPrimaryName ? 'default' : column.renderer;
  if (DATE_RENDERERS.has(renderer)) {
    const shown = renderCellValue(value, renderer, formattedLabelOf(record, column.name));
    return shown === 'Invalid Date' ? '' : shown;
  }
  if (value instanceof Date) return undefined;
  const isObject = typeof value === 'object' && value !== null;
  if (!isObject && CLIENT_FORMATTED_RENDERERS.has(renderer)) return undefined;
  return renderCellValue(value, renderer, formattedLabelOf(record, column.name), currencyCodeFor(record, renderer));
}

// ─────────────────────────────────────────────────────────────────────────────
// Phase A: load + parse the sprk_gridconfiguration record (best-effort)
// ─────────────────────────────────────────────────────────────────────────────

interface ConfigLoadState {
  configRecord: DataGridConfiguration | null;
  savedQuery: SavedQueryResult | null;
  entityMetadata: EntityMetadata | null;
  /**
   * Sibling saved queries for the active entity (drives the ViewSelector menu).
   * Populated best-effort after entity resolution; failure is non-fatal.
   */
  availableViews: ReadonlyArray<SavedQuerySummary>;
  isLoading: boolean;
  error: Error | null;
}

const INITIAL_LOAD_STATE: ConfigLoadState = {
  configRecord: null,
  savedQuery: null,
  entityMetadata: null,
  availableViews: [],
  isLoading: true,
  error: null,
};

// ─────────────────────────────────────────────────────────────────────────────
// The component
// ─────────────────────────────────────────────────────────────────────────────

/**
 * Configuration-driven Fluent v9 DataGrid.
 *
 * See module-level JSDoc for the full feature list and ADR references.
 */
/** Task 032 (review fix round 1): the widest column a stored width may ask for, in px; wider is dropped as tampered. */
const MAX_INITIAL_COLUMN_WIDTH_PX = 2000;

/**
 * Whether the cells of the grid at `container` are `box-sizing: border-box`, read from the DOM (D-60, #4185).
 * The reset (`*, *::before, *::after { box-sizing: border-box }`) is the host's, so the answer is the computed value on
 * a rendered header cell, falling back to the scroll container when no header has rendered yet. Anything but an
 * explicit `border-box` (including a missing value, as in an environment without computed styles) is `false`.
 */
function measureBorderBoxCells(container: HTMLElement): boolean {
  const view = container.ownerDocument.defaultView;
  if (!view || typeof view.getComputedStyle !== 'function') return false;
  const cell = container.querySelector<HTMLElement>('[role="columnheader"]') ?? container;
  return view.getComputedStyle(cell).boxSizing === 'border-box';
}
/**
 * Task 032: keeps only usable widths (positive, finite, at most {@link MAX_INITIAL_COLUMN_WIDTH_PX}) from a host's
 * `initialSettings.widths`.
 */
function sanitizeInitialWidths(widths: DataGridSettings['widths']): Partial<Record<string, number>> {
  const out: Partial<Record<string, number>> = {};
  if (!widths || typeof widths !== 'object') return out;
  for (const [id, w] of Object.entries(widths)) {
    if (typeof w === 'number' && Number.isFinite(w) && w > 0 && w <= MAX_INITIAL_COLUMN_WIDTH_PX) {
      out[id] = Math.round(w);
    }
  }
  return out;
}

/** Task 032: the settings the user's current widths and sort add up to, in the shape the host stores. */
function settingsOf(
  widths: Readonly<Partial<Record<string, number>>>,
  sort: DataGridSortSetting | undefined
): DataGridSettings {
  const w: Record<string, number> = {};
  for (const [id, v] of Object.entries(widths)) if (v !== undefined) w[id] = v;
  return sort ? { widths: w, sort: { ...sort } } : { widths: w };
}

/** Task 032: a stable string for {@link settingsOf}, so "did anything change" is a comparison, not an object identity. */
function settingsKeyOf(
  widths: Readonly<Partial<Record<string, number>>>,
  sort: DataGridSortSetting | undefined
): string {
  const entries = Object.entries(widths).sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0));
  return JSON.stringify([entries, sort ? [sort.columnId, sort.direction] : null]);
}

export const DataGrid: React.FC<DataGridProps> = props => {
  const {
    configId,
    dataverseClient: dataverseClientProp,
    parentContext,
    hostFilters,
    membershipResolver,
    onRecordsLoaded,
    onRecordOpen,
    onRecordAction,
    onCommandInvoke,
    onCreateNew,
    refreshSignal,
    hostCommands,
    rowSource,
    rowSourceKey,
    rowNoun,
    emptyState: hostEmptyState,
    rowActions,
    truncateWithTooltip: truncateWithTooltipProp,
    initialSettings,
    onSettingsChange,
    settingsResetKey,
    hiddenBuiltInCommands,
    overrides,
    pageSize: pageSizeOverride,
    availableViewsAllowlist: availableViewsAllowlistOverride,
    theme = webLightTheme,
    onBack,
    showViewSelector: showViewSelectorProp = true,
    externalViews,
    className,
  } = props;

  // unified-access-control-r2 task 157 (owner round 4 item 7): inside the external SPA the picker is OFF and the
  // saved-query list is never fetched, whatever the props say. The rule is enforced here, in the grid itself,
  // so no prop, wrapper, clone, spread or import that reaches the grid can turn it back on. See
  // DataGridExternalHost.tsx. Everywhere else `externalHost` is false and the prop behaves as before.
  const externalHost = useDataGridExternalHost();
  const showViewSelector = !externalHost && showViewSelectorProp;

  // Task 023a: a host row source replaces the FetchXML row path (no query, no chips, no overlays). Absent: false,
  // and every branch below that reads it behaves exactly as before.
  const hostRowsActive = typeof rowSource === 'function';
  const hasRowActions = Boolean(rowActions && rowActions.length > 0);

  // Stable default: instantiate XrmDataverseClient once if no client passed.
  // XrmDataverseClient throws at first method call if Xrm context is unavailable
  // (Storybook / non-MDA hosts) — callers in those contexts MUST pass an explicit client.
  const defaultClientRef = React.useRef<IDataverseClient | undefined>(undefined);
  if (!dataverseClientProp && !defaultClientRef.current) {
    defaultClientRef.current = new XrmDataverseClient();
  }
  const dataverseClient: IDataverseClient = dataverseClientProp ?? (defaultClientRef.current as IDataverseClient);

  const styles = useStyles();

  // Phase 1: load configRecord + savedQuery + metadata
  const [loadState, setLoadState] = React.useState<ConfigLoadState>(INITIAL_LOAD_STATE);
  const isMountedRef = React.useRef<boolean>(true);
  const [refreshCounter, setRefreshCounter] = React.useState<number>(0);
  /**
   * Active saved query id — `undefined` means "use the configRecord default
   * (configRecord.source.savedQueryId or the default of the savedquery-set)".
   * Set by the ViewSelector when the user picks a different view.
   * Reset to `undefined` whenever `configId` changes (different grid surface).
   */
  const [activeSavedQueryId, setActiveSavedQueryId] = React.useState<string | undefined>(undefined);
  React.useEffect(() => {
    setActiveSavedQueryId(undefined);
  }, [configId]);

  React.useEffect(() => {
    isMountedRef.current = true;
    return () => {
      isMountedRef.current = false;
    };
  }, []);

  React.useEffect(() => {
    let cancelled = false;
    setLoadState(prev => ({ ...prev, isLoading: true, error: null }));

    (async () => {
      try {
        const configRecord = await fetchConfigRecord(dataverseClient, configId);
        // Task 157: a savedquery-set source resolves its view by LISTING the entity's saved queries, which the
        // external host never does. Refused (fail closed), not silently rendered empty.
        if (externalHost && configRecord?.source?.type === 'savedquery-set') {
          if (cancelled || !isMountedRef.current) return;
          setLoadState({
            configRecord,
            savedQuery: null,
            entityMetadata: null,
            availableViews: [],
            isLoading: false,
            error: new Error(
              `[DataGrid] configId=${configId} uses a savedquery-set source, which lists the entity's saved ` +
                'queries. That is not available in the external SPA; use an inline or savedquery source.'
            ),
          });
          return;
        }
        // If the user has switched views via the ViewSelector, that id takes
        // precedence over the configRecord's default savedQueryId. The external
        // host has no ViewSelector, so it never honours a picked view.
        const pickedViewId = externalHost ? undefined : activeSavedQueryId;
        const savedQuery: SavedQueryResult | null = pickedViewId
          ? await dataverseClient.retrieveSavedQuery(pickedViewId).catch(() => null)
          : await resolveSource(dataverseClient, configRecord, undefined, externalHost ? 'external' : 'internal');
        const entityName =
          savedQuery?.entityName ??
          (configRecord?.source?.type === 'savedquery-set' ? configRecord.source.entityLogicalName : undefined);

        if (!entityName) {
          // Cannot fetch metadata without an entity name. Surface a graceful empty state.
          if (cancelled || !isMountedRef.current) return;
          setLoadState({
            configRecord,
            savedQuery,
            entityMetadata: null,
            availableViews: [],
            isLoading: false,
            error: new Error(
              `[DataGrid] Cannot resolve entityName from configId=${configId}. ` +
                'No savedquery, inline fetchXml, or savedquery-set entityLogicalName was available.'
            ),
          });
          return;
        }
        // Fetch metadata + sibling saved views in parallel. View list is best-effort;
        // on failure we fall back to a single-view ViewSelector (just the active view).
        // Task 157 (F1): the sibling list only feeds the ViewSelector, so it is NOT
        // requested when the picker is off (always the case on the external host).
        // ISS-067: name the attributes the grid renders. `Xrm.Utility.getEntityMetadata` returns an EMPTY
        // Attributes collection when called without a list, so every column would fall back to the default
        // renderer (raw status codes / ISO dates). No declared columns → argument-less call, as before.
        const requestedAttributes = collectRequestedAttributeNames(savedQuery?.layoutXml, configRecord);
        const [entityMetadata, siblingViews] = await Promise.all([
          requestedAttributes
            ? dataverseClient.retrieveEntityMetadata(entityName, requestedAttributes)
            : dataverseClient.retrieveEntityMetadata(entityName),
          showViewSelector
            ? dataverseClient.retrieveSavedQueriesForEntity(entityName).catch(() => [] as SavedQuerySummary[])
            : Promise.resolve([] as SavedQuerySummary[]),
        ]);
        if (cancelled || !isMountedRef.current) return;
        // FR-05 (spaarke-dataset-grid-framework-r2): if the config record uses
        // a `savedquery` source with a non-empty `availableViews` allowlist,
        // restrict the picker to those sibling views. Absent / empty array
        // preserves current behavior (all siblings show).
        //
        // FR-03 (DEF-005c, 2026-07-02): the per-instance
        // `availableViewsAllowlist` prop (typically forwarded by a
        // LegalWorkspace section factory from
        // `SectionInstance.overrides.availableViews`) REPLACES the config-level
        // allowlist when set — see `resolveEffectiveAvailableViews`.
        const configLevelAllowlist =
          configRecord?.source?.type === 'savedquery' ? configRecord.source.availableViews : undefined;
        const availableViews = resolveEffectiveAvailableViews(
          siblingViews,
          configLevelAllowlist,
          availableViewsAllowlistOverride
        );
        setLoadState({
          configRecord,
          savedQuery,
          entityMetadata,
          availableViews,
          isLoading: false,
          error: null,
        });
      } catch (err) {
        if (cancelled || !isMountedRef.current) return;
        setLoadState({
          configRecord: null,
          savedQuery: null,
          entityMetadata: null,
          availableViews: [],
          isLoading: false,
          error: err instanceof Error ? err : new Error(String(err)),
        });
      }
    })();

    return () => {
      cancelled = true;
    };
  }, [
    dataverseClient,
    configId,
    refreshCounter,
    activeSavedQueryId,
    // DEF-005c: re-run allowlist filter when the per-instance override changes
    // (rare — factories typically compute this once — but keeps the closure
    // referentially correct).
    availableViewsAllowlistOverride,
    // Task 157: the picker switch gates the sibling fetch, and the external host
    // gates the picked view and the savedquery-set source.
    showViewSelector,
    externalHost,
  ]);

  // The technical reason the configuration did not load goes to the console, once per failure (the banner says only
  // CONFIG_LOAD_FAILED_TEXT).
  React.useEffect(() => {
    if (!loadState.error) return;
    // eslint-disable-next-line no-console
    console.error(`[DataGrid] configuration did not load (configId=${configId}):`, loadState.error);
  }, [loadState.error, configId]);

  // Once we have metadata, resolve the full configuration.
  const resolved: ResolvedConfig | null = React.useMemo(() => {
    if (!loadState.entityMetadata) return null;
    return resolveConfig(
      overrides,
      loadState.configRecord,
      loadState.entityMetadata,
      loadState.savedQuery?.layoutXml,
      loadState.savedQuery?.entityName
    );
  }, [loadState.entityMetadata, loadState.configRecord, loadState.savedQuery, overrides]);

  // ─── Membership filter (behavior.membershipFilter) — gated async resolve ───
  // When the resolved config declares `behavior.membershipFilter` AND the host
  // supplied a `membershipResolver`, resolve the caller's membership record ids
  // (via the shared membership service) and overlay `IN(ids)` in the fetchXml memo
  // below — scoping the grid to "records the user is on", broader than
  // `ownerid eq-userid`. When no resolver is present the feature degrades to the
  // base query (correct for MDA form-subgrids with no BFF token).
  const membershipFilterCfg = resolved?.behavior?.membershipFilter;
  const membershipEntityName = resolved?.entityName ?? '';
  // Task 023a: with a host row source there is no query to scope, so the resolver is never called.
  const membershipActive =
    !hostRowsActive && Boolean(membershipFilterCfg && membershipResolver && membershipEntityName);
  // `undefined` = pending resolution OR feature inactive; `null` = resolved-but-
  // failed (fail-soft → base query); `string[]` = resolved ids (empty ⇒
  // impossible-match → empty grid, never everyone's records).
  const [membershipIds, setMembershipIds] = React.useState<string[] | null | undefined>(undefined);
  // Stable key so the resolve effect only re-runs on genuine config changes
  // (roles/identityTypes/attribute), not on every `resolved` object identity churn.
  const membershipFilterKey = React.useMemo(
    () => (membershipFilterCfg ? JSON.stringify(membershipFilterCfg) : ''),
    [membershipFilterCfg]
  );
  React.useEffect(() => {
    if (!membershipActive || !membershipResolver) {
      setMembershipIds(undefined);
      return;
    }
    let cancelled = false;
    setMembershipIds(undefined); // re-gate while (re)resolving
    const cfg: MembershipFilter = membershipFilterCfg === true ? {} : (membershipFilterCfg ?? {});
    membershipResolver(membershipEntityName, { roles: cfg.roles, identityTypes: cfg.identityTypes })
      .then(ids => {
        if (!cancelled) setMembershipIds(ids);
      })
      .catch(() => {
        if (!cancelled) setMembershipIds(null);
      });
    return () => {
      cancelled = true;
    };
    // membershipFilterKey captures roles/identityTypes; membershipEntityName +
    // refreshCounter re-resolve on entity change / manual refresh.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [membershipActive, membershipEntityName, membershipFilterKey, membershipResolver, refreshCounter]);

  // Filter chip state (controlled inside DataGrid). Reset on configId or
  // activeSavedQueryId change (different grid / different view).
  const [chipState, setChipState] = React.useState<ChipState>({});
  React.useEffect(() => {
    setChipState({});
  }, [configId, activeSavedQueryId]);

  // Discover chip descriptors from the resolved filterChips config + metadata.
  // FALLBACK: when metadata is too thin to classify any column (older Xrm
  // clients return a slimmed-down attribute payload), synthesize a `text`
  // chip for each visible non-primary-id column so every header still gets
  // a working "Filter by" affordance. The OOB Power Apps grid always offers
  // Filter by, so the user's mental model expects it on every column.
  const chipDescriptors = React.useMemo(() => {
    // Task 023a: chips filter the FetchXML query; a host row source has none, so no chip is offered.
    if (hostRowsActive) return [];
    if (!resolved || !loadState.entityMetadata) return [];
    const discovered = discoverChips(resolved.filterChips, resolved.columns, loadState.entityMetadata);
    if (discovered.length > 0) return discovered;
    return resolved.columns
      .filter(c => !c.hidden && c.name !== resolved.primaryIdAttribute)
      .map(c => ({
        kind: 'text' as const,
        attribute: c.name,
        label: c.label,
      }));
  }, [resolved, loadState.entityMetadata, hostRowsActive]);

  // Lazy load — only kicks off once we have entityName + fetchXml.
  // FetchXML composition order: base savedQuery → parent-context overlay →
  // host-filters overlay → chip augmentation. Each step is a pure string transform;
  // identical inputs ⇒ identical output (lazy-load reset detector relies on
  // referential stability).
  const fetchXml = React.useMemo(() => {
    // Task 023a: a host row source runs no FetchXML query (empty fetchXml ⇒ useLazyLoad no-op).
    if (hostRowsActive) return '';
    let xml = loadState.savedQuery?.fetchXml ?? '';
    const parentFilter = resolved?.behavior?.parentContextFilter;
    if (xml && parentFilter) {
      xml = overlayParentContextFilter(xml, parentFilter, parentContext);
    }
    if (xml && hostFilters && hostFilters.length > 0) {
      xml = overlayHostFilters(xml, hostFilters);
    }
    // Membership overlay (behavior.membershipFilter). Gate while a resolver-backed
    // resolution is pending so we never flash unfiltered records; degrade to the
    // base query when the feature is inactive or the resolver failed (ids === null).
    if (xml && membershipActive) {
      if (membershipIds === undefined) {
        // Pending — hold the query (empty fetchXml ⇒ useLazyLoad no-op) so the
        // grid does not briefly render every record before the scope is applied.
        return '';
      }
      if (membershipIds !== null) {
        const attr =
          (membershipFilterCfg !== true && membershipFilterCfg?.attribute) || resolved?.primaryIdAttribute || '';
        if (attr) xml = overlayMembershipFilter(xml, attr, membershipIds);
      }
      // membershipIds === null → fail-soft: no overlay, base query runs.
    }
    if (xml && chipDescriptors.length > 0) {
      xml = augmentFetchXmlWithChips(xml, chipDescriptors, chipState);
    }
    // eslint-disable-next-line no-console
    console.info('[DataGrid] fetchXml composition', {
      parentContext,
      parentFilter,
      hasParentFilterMatch: Boolean(parentFilter && parentContext?.[parentFilter.parentContextKey]),
      hostFilterCount: hostFilters?.length ?? 0,
      membershipActive,
      membershipIdCount: membershipIds === undefined || membershipIds === null ? membershipIds : membershipIds.length,
      chipStateKeys: Object.keys(chipState),
      fetchXml: xml,
    });
    return xml;
  }, [
    loadState.savedQuery,
    resolved?.behavior?.parentContextFilter,
    resolved?.primaryIdAttribute,
    parentContext,
    hostFilters,
    membershipActive,
    membershipIds,
    membershipFilterCfg,
    chipDescriptors,
    chipState,
    hostRowsActive,
  ]);
  const entityNameForLoad = resolved?.entityName ?? '';
  // FR-07 (spaarke-dataset-grid-framework-r2, task 003): framework default 25.
  // Workspace-embedded widgets are the dominant use case; drill-through /
  // full-page consumers explicitly override to 50 or 100 via
  // `sprk_configjson.behavior.pageSize`. The authoritative default lives in
  // `configResolution.ts` (`FRAMEWORK_DEFAULT_BEHAVIOR.pageSize`).
  //
  // FR-03 (DEF-005c, 2026-07-02): the per-instance `pageSize` prop (typically
  // forwarded by a LegalWorkspace section factory from
  // `SectionInstance.overrides.pageSize`) takes highest precedence via
  // `resolveEffectivePageSize`. Note: `resolveEffectivePageSize` returns the
  // framework default (25) internally, so the `?? 25` guard is redundant here —
  // preserved as belt-and-suspenders against the pre-resolution render path.
  const pageSize = resolveEffectivePageSize(pageSizeOverride, resolved?.behavior.pageSize) ?? 25;

  const lazy = useLazyLoad<Record<string, unknown>>({
    dataverseClient,
    entityName: entityNameForLoad,
    fetchXml,
    pageSize,
  });

  // Task 023a: host row source. Starts once the configuration has resolved (columns + effective page size known),
  // like the FetchXML path waits for its entity name. Disabled (and inert) without `rowSource`.
  const hostRows = useHostRowSource({
    rowSource,
    rowSourceKey,
    pageSize,
    enabled: hostRowsActive && Boolean(entityNameForLoad),
  });

  const records = hostRowsActive ? hostRows.records : lazy.records;
  const isLoadingRows = hostRowsActive ? hostRows.isLoading : lazy.isLoading;
  const hasMore = hostRowsActive ? hostRows.hasMore : lazy.hasMore;
  const fetchNextPage = hostRowsActive ? hostRows.fetchNextPage : lazy.fetchNextPage;
  const resetLazyLoad = hostRowsActive ? hostRows.reset : lazy.reset;
  const effectiveTruncateWithTooltip = truncateWithTooltipProp ?? resolved?.display.truncateWithTooltip ?? false;

  // D-24 (#2939): a failed FetchXML page's technical reason (a server detail, a token error, a principal id) goes to the
  // console, once per failure; the banner says only FETCHXML_LOAD_FAILED_TEXT. A host row source's own error text is the
  // host's to word, so it is not logged or replaced here.
  const fetchXmlError = hostRowsActive ? null : lazy.error;
  React.useEffect(() => {
    if (!fetchXmlError) return;
    // eslint-disable-next-line no-console
    console.error(`[DataGrid] rows did not load (configId=${configId}):`, fetchXmlError);
  }, [fetchXmlError, configId]);

  // Selection — preserved across pages per FR-DG-12.
  const [selectedRowIds, setSelectedRowIds] = React.useState<Set<TableRowId>>(new Set());

  // Sentinel + IntersectionObserver for lazy paging.
  const sentinelRef = React.useRef<HTMLDivElement>(null);
  const scrollContainerRef = React.useRef<HTMLDivElement | null>(null);
  // The scroll container only exists once the configuration has loaded (the loading and error states return early,
  // below), so the width measurement keys on the element itself, not on the first mount (R4 task 028 fix round).
  const [scrollContainerEl, setScrollContainerEl] = React.useState<HTMLDivElement | null>(null);
  const setScrollContainer = React.useCallback((el: HTMLDivElement | null) => {
    scrollContainerRef.current = el;
    setScrollContainerEl(el);
  }, []);

  React.useEffect(() => {
    const sentinel = sentinelRef.current;
    if (!sentinel || !hasMore || isLoadingRows) return;
    const observer = new IntersectionObserver(
      entries => {
        if (entries[0]?.isIntersecting) {
          fetchNextPage();
        }
      },
      { root: scrollContainerRef.current, rootMargin: '200px', threshold: 0 }
    );
    observer.observe(sentinel);
    return () => observer.disconnect();
  }, [hasMore, isLoadingRows, fetchNextPage]);

  // ───────────────────────────────────────────────────────────────────────────
  // Host hook: notify when the records page resolves (task 033a — used by the
  // SpaarkeAi Calendar widget to derive per-date event counts for its calendar
  // strip dot indicators). Fires every time `records` identity changes (initial
  // load + each subsequent "load more" page). Intentionally does not gate on
  // `isLoadingRows` — host code typically wants the latest accumulated array
  // even mid-pagination.
  // ───────────────────────────────────────────────────────────────────────────
  React.useEffect(() => {
    if (typeof onRecordsLoaded === 'function') {
      onRecordsLoaded(records);
    }
  }, [records, onRecordsLoaded]);

  // ───────────────────────────────────────────────────────────────────────────
  // Build Fluent v9 table columns + sizing options from ResolvedConfig.columns
  // ───────────────────────────────────────────────────────────────────────────
  type GridItem = Record<string, unknown> & { _rowId: string };

  const visibleColumns: ReadonlyArray<ResolvedColumn> = React.useMemo(
    () => (resolved?.columns ?? []).filter(c => !c.hidden),
    [resolved]
  );

  // Quick lookup: attribute logical name → chip descriptor (for inline column filter).
  const chipDescriptorByAttribute: ReadonlyMap<string, ChipDescriptor> = React.useMemo(() => {
    const map = new Map<string, ChipDescriptor>();
    for (const d of chipDescriptors) map.set(d.attribute, d);
    return map;
  }, [chipDescriptors]);

  /**
   * Default record-open handler — R2 unified Layout 1 (see ai-spaarke-ai-workspace-UI-r2 FR-03).
   *
   * Every row-click routes through `Xrm.Navigation.navigateTo` with the Layout 1
   * standard size (`LAYOUT_1_NAV_OPTIONS`: 85% × 85%, position 1, target 2)
   * regardless of `rowOpen.type`. Prior branches (`formDialog` per-record size
   * overrides + `window.open('_blank')` fallback) were retired per R2 FR-20
   * ("One size for every entity — do not vary per-entity").
   *
   * Optional `rowOpen.formId` (R2 FR-01, FR-02) selects a specific form variant;
   * absence uses the user's default main form.
   *
   * Used only when the host did NOT pass `onRecordOpen`. Hosts can still pass
   * `onRecordOpen` to override entirely (escape hatch for surfaces that need
   * custom side panes, registered React dialogs, etc.).
   */
  const defaultRecordOpen = React.useCallback(
    (recordId: string, _record: Record<string, unknown>, ctx: DataGridHostContext) => {
      // Shared cross-frame walker (task 081 / C-8), nearest frame that can
      // navigateTo — was a parent-first `parent ?? window` read with no top
      // fallback (see `getXrm` for the window-first order rule).
      const xrm = getXrm('navigation');
      if (!ctx.entityName || !recordId) return;
      if (!xrm?.Navigation?.navigateTo) {
        // eslint-disable-next-line no-console
        console.warn('[DataGrid] Xrm.Navigation.navigateTo unavailable; row-open aborted.');
        return;
      }

      const { pageInput, navOptions } = buildRecordOpenNavArgs(ctx.entityName, recordId, resolved?.rowOpen);

      void Promise.resolve(xrm.Navigation.navigateTo(pageInput, navOptions)).catch((err: unknown) => {
        // eslint-disable-next-line no-console
        console.error('[DataGrid] navigateTo failed:', err);
      });
    },
    [resolved]
  );
  const effectiveRecordOpen = onRecordOpen ?? defaultRecordOpen;

  // Export to Excel writes each cell as the grid draws it (cellExportText). A column the host draws with its own
  // `overrides.columnRenderers` entry is exported as that entry's text: it is called with the arguments the cell
  // render uses, and a string it returns IS the cell text. When it returns something else (a React node has no text to
  // read), an object value (an option set, a lookup), a cell with a server label, a Money column and a date column still
  // export the text the grid would draw, never JSON; any other value keeps the raw-value export (task 033 K2).
  const hostColumnRenderers = resolved?.overrides.columnRenderers;
  const exportCellText = React.useCallback<ExportCellText>(
    (record, column) => {
      const hostRenderer = column.isPrimaryName ? undefined : hostColumnRenderers?.[column.name];
      if (!hostRenderer) return cellExportText(record, column);
      let drawn: unknown;
      try {
        drawn = hostRenderer(record[column.name], record);
      } catch {
        drawn = undefined; // a renderer that throws on an export call is treated as drawing no text
      }
      if (typeof drawn === 'string') return drawn;
      const value = record[column.name];
      const isObject = typeof value === 'object' && value !== null && !(value instanceof Date);
      // A column whose cell has a server label (an Xrm option set is an integer beside its label, an Xrm lookup has no
      // `{column}` key at all) exports that label, as the grid shows it (#3050).
      const hasLabel = formattedLabelOf(record, column.name) !== undefined;
      return isObject || hasLabel || column.renderer === 'currency' || DATE_RENDERERS.has(column.renderer)
        ? cellExportText(record, column)
        : undefined;
    },
    [hostColumnRenderers]
  );

  // ─────────────────────────────────────────────────────────────────────────
  // Sort. The grid always holds the sort in state and hands it to Fluent (`sortState` + `onSortChange`), so both ways a
  // user sorts land in one place: a click on the header cell (Fluent's own toggle) and the column menu's "A to Z" /
  // "Z to A". In a browser the column name IS the menu trigger and stops the click, so the menu is the way most users
  // sort (task 038 E2E, 2026-11-25: the menu items used to be no-ops and sorting was reachable only from the cell edge).
  //
  // Task 032 (FR-19, #2489): opt-in persisted settings. The grid stores nothing: `onSettingsChange` hands the host the
  // widths + sort, `initialSettings` takes them back, `settingsResetKey` clears them. A host that sets none of the three
  // gets the same sort behaviour, just not remembered.
  // ─────────────────────────────────────────────────────────────────────────
  const [userSort, setUserSort] = React.useState<DataGridSortSetting | undefined>(() =>
    initialSettings?.sort && initialSettings.sort.columnId ? { ...initialSettings.sort } : undefined
  );
  const handleSortChange = React.useCallback<NonNullable<FluentDataGridProps['onSortChange']>>((_ev, data) => {
    setUserSort(
      data.sortColumn === undefined ? undefined : { columnId: String(data.sortColumn), direction: data.sortDirection }
    );
  }, []);
  // A sort on a column the configuration does not have (or on a grid with sorting off) is not applied or reported.
  const enableSorting = resolved?.behavior.enableSorting ?? false;
  const effectiveSort = React.useMemo<DataGridSortSetting | undefined>(() => {
    if (!userSort) return undefined;
    if (visibleColumns.length === 0) return userSort; // columns still loading: keep it until they are known
    return enableSorting && visibleColumns.some(c => c.name === userSort.columnId) ? userSort : undefined;
  }, [userSort, visibleColumns, enableSorting]);
  const fluentSortState = React.useMemo(
    () => ({ sortColumn: effectiveSort?.columnId, sortDirection: effectiveSort?.direction ?? ('ascending' as const) }),
    [effectiveSort]
  );

  // The rows in the order the user sees them, for Export to Excel (D-37, #3129). Fluent sorts its own copy of the items
  // for display, so the command bar was handed the LOAD order and the file did not match the screen. This applies the
  // same comparator and direction Fluent applies (`compare(a, b) * direction`, a stable sort). No sort: load order.
  const sortedRecords = React.useMemo(() => {
    if (!effectiveSort) return records;
    const column = visibleColumns.find(c => c.name === effectiveSort.columnId);
    if (!column) return records;
    const direction = effectiveSort.direction === 'descending' ? -1 : 1;
    return [...records].sort((a, b) => compareColumnValues(a, b, column) * direction);
  }, [records, effectiveSort, visibleColumns]);

  const tableColumns: TableColumnDefinition<GridItem>[] = React.useMemo(() => {
    if (!resolved) return [];
    const columns = visibleColumns.map(col =>
      createTableColumn<GridItem>({
        columnId: col.name,
        compare: (a, b) => compareColumnValues(a, b, col),
        renderHeaderCell: () => (
          <HeaderCellContent
            label={col.label}
            descriptor={chipDescriptorByAttribute.get(col.name)}
            state={chipState}
            onStateChange={setChipState}
            theme={theme}
            // "A to Z" / "Z to A" set the grid's sort (see the Sort block above). With sorting off there are no sort
            // items, and a column with no filter either shows a plain label. No `sortDirection`: Fluent's header cell
            // already draws the sort arrow.
            onSortChange={
              enableSorting
                ? next =>
                    setUserSort(
                      next === null
                        ? undefined
                        : { columnId: col.name, direction: next === 'asc' ? 'ascending' : 'descending' }
                    )
                : undefined
            }
          />
        ),
        renderCell: item => {
          const value = item[col.name];
          // What the cell shows: the value, or for an Xrm-read lookup its display name (cellValueOf).
          const shownValue = cellValueOf(item, col.name);

          if (col.isPrimaryName && resolved) {
            const idValue = String(item[resolved.primaryIdAttribute] ?? item._rowId ?? '');
            const label = renderCellValue(shownValue, 'default', formattedLabelOf(item, col.name)) || '(no name)';
            const link = React.createElement(
              Link,
              {
                as: 'button',
                className: effectiveTruncateWithTooltip
                  ? mergeClasses(styles.primaryNameLink, styles.primaryNameLinkTruncate)
                  : styles.primaryNameLink,
                onClick: () => {
                  effectiveRecordOpen(idValue, item, {
                    configId,
                    entityName: resolved.entityName,
                    parentContext,
                    selectedIds: Array.from(selectedRowIds).map(String),
                  });
                },
              },
              label
            );
            return effectiveTruncateWithTooltip ? <TruncatedCellText text={label}>{link}</TruncatedCellText> : link;
          }

          // Host-supplied custom renderer wins over derived renderer.
          const customRenderer = resolved?.overrides.columnRenderers?.[col.name];
          if (customRenderer) {
            return customRenderer(value, item) as React.ReactNode;
          }
          const text = renderCellValue(
            shownValue,
            col.renderer,
            formattedLabelOf(item, col.name),
            currencyCodeFor(item, col.renderer)
          );
          return effectiveTruncateWithTooltip ? <TruncatedCellText text={text} /> : text;
        },
      })
    );
    // Task 023a: host row actions — a final column, no `compare` (so Fluent never sorts it).
    if (rowActions && rowActions.length > 0) {
      columns.push(
        createTableColumn<GridItem>({
          columnId: ROW_ACTIONS_COLUMN_ID,
          renderHeaderCell: () => <span className={styles.visuallyHidden}>Actions</span>,
          renderCell: item => {
            // A row may lack the primary-id column at runtime (index access is not checked), so fall back to _rowId.
            const primaryId: unknown = item[resolved.primaryIdAttribute];
            const recordId = String(primaryId ?? item._rowId);
            return (
              <RowActionsCell
                actions={rowActions}
                record={item}
                onInvoke={actionId =>
                  onRecordAction?.(actionId, recordId, item, {
                    configId,
                    entityName: resolved.entityName,
                    parentContext,
                    selectedIds: Array.from(selectedRowIds).map(String),
                  })
                }
              />
            );
          },
        })
      );
    }
    return columns;
  }, [
    resolved,
    visibleColumns,
    effectiveRecordOpen,
    configId,
    parentContext,
    selectedRowIds,
    styles.primaryNameLink,
    chipDescriptorByAttribute,
    chipState,
    theme,
    effectiveTruncateWithTooltip,
    styles.primaryNameLinkTruncate,
    styles.visuallyHidden,
    rowActions,
    onRecordAction,
    enableSorting,
  ]);

  // ─────────────────────────────────────────────────────────────────────────
  // Responsive column sizing (ai-spaarke-ai-workspace-UI-r1 iteration 2,
  // 2026-06-09; refined 2026-06-09 round 2). Operator feedback round 1:
  // horizontal scrollbar always visible because columns rendered at the
  // fixed sum-of-widths regardless of container width. Round 1 fix scaled
  // UP only. Round 2 feedback (this round): the grid still overflows
  // because sum-of-widths > container width, so the grid renders wider
  // than its container with a permanent scrollbar. Fix: scale columns to
  // FIT the container in BOTH directions — up when container > baseSum
  // (fill dead space) and down when container < baseSum (avoid scroll),
  // bounded by a per-column minimum so columns don't collapse to nothing.
  // If even the minimums sum to more than the container, horizontal
  // scroll appears as a last resort (correct).
  // ─────────────────────────────────────────────────────────────────────────
  const [containerWidth, setContainerWidth] = React.useState<number>(0);
  // D-60 (#4185): whether the host's cells are border-box (see `perColPaddingReserve` below). `false` until measured,
  // so an unmeasured grid, and every content-box host, keep the per-column padding reserve.
  const [borderBoxCells, setBorderBoxCells] = React.useState<boolean>(false);
  // Synchronous initial measurement before the first paint, so the columns
  // are fitted on the very first visible frame. Later measurements (the
  // ResizeObserver) re-fit the columns live: Fluent re-reads changed
  // `columnSizingOptions` (`COLUMN_SIZING_OPTIONS_UPDATED` in
  // @fluentui/react-table's useTableColumnResizeState), so no remount is
  // needed (review F1-1).
  // R4 task 028 fix round: both effects key on `scrollContainerEl`. With `[]` they ran at mount, while the grid still
  // showed its loading placeholder, found no container, and never measured or observed it, so `containerWidth` stayed 0
  // and none of the fitting above ever applied. Both read `clientWidth` (padding included), which is the width the
  // sizing math below assumes (it subtracts gridScroll's padding itself); `contentRect.width` would subtract it twice.
  React.useLayoutEffect(() => {
    if (scrollContainerEl) {
      setContainerWidth(scrollContainerEl.clientWidth);
      setBorderBoxCells(measureBorderBoxCells(scrollContainerEl));
    }
    // The header cells render with the columns, so read again when the column count settles.
  }, [scrollContainerEl, visibleColumns.length]);
  React.useEffect(() => {
    const el = scrollContainerEl;
    if (!el || typeof ResizeObserver === 'undefined') return;
    const ro = new ResizeObserver(() => {
      setContainerWidth(el.clientWidth);
      setBorderBoxCells(measureBorderBoxCells(el));
    });
    ro.observe(el);
    return () => ro.disconnect();
  }, [scrollContainerEl]);

  // R4 task 028 fix round (review F1-2): a width the user drags is theirs for the grid's lifetime. Fluent resets a
  // column to `columnSizingOptions[col].idealWidth` whenever that differs from its own state (`columnDefinitionsToState`),
  // and it re-reads the options on every change to them or to the column definitions — a 1px container change, a row
  // selection, chip state, a host's inline callbacks. So the dragged width is recorded here and fed back as that
  // column's ideal width below; the columns the user has not dragged keep the proportional fit. Ids of columns that no
  // longer exist are dropped; the host's `settingsResetKey` (task 032, "Clear all") is the only other thing that clears it.
  // Task 032: the widths a host hands over (`initialSettings`) are dragged widths that were kept, so they seed this map.
  const [userColumnWidths, setUserColumnWidths] = React.useState<Readonly<Partial<Record<string, number>>>>(() =>
    sanitizeInitialWidths(initialSettings?.widths)
  );
  const handleColumnResize = React.useCallback<NonNullable<FluentDataGridProps['onColumnResize']>>((_ev, data) => {
    const id = String(data.columnId);
    // The row-actions column has a fixed width and no resize handle.
    if (id === ROW_ACTIONS_COLUMN_ID) return;
    setUserColumnWidths(prev => (prev[id] === data.width ? prev : { ...prev, [id]: data.width }));
  }, []);
  React.useEffect(() => {
    // An empty column set is a reload in progress, not a column set without the dragged columns.
    if (visibleColumns.length === 0) return;
    const present = new Set(visibleColumns.map(c => c.name));
    setUserColumnWidths(prev => {
      const stale = Object.keys(prev).filter(id => !present.has(id));
      if (stale.length === 0) return prev;
      const next = { ...prev };
      for (const id of stale) delete next[id];
      return next;
    });
  }, [visibleColumns]);
  // Fluent's auto-fit keeps the columns inside the container on every resize step and container change, so a column
  // grows only by taking width from columns above their minimum, and when the grid is squeezed (every column at its
  // minimum) it undoes the drag. Auto-fit stays on for the fit-to-container sizing until the user resizes a column;
  // from then on the dragged column follows the pointer and the grid scrolls sideways if it has to.
  const hasUserColumnWidths = Object.keys(userColumnWidths).length > 0;
  const resizableColumnsOptions = React.useMemo(
    () => ({ autoFitColumns: !hasUserColumnWidths }),
    [hasUserColumnWidths]
  );

  // Task 032 (FR-19, #2489): report a change of widths or sort (the sort state is declared above `tableColumns`, which
  // the column menu sets). Compared with what was last reported (or handed in), so nothing is reported on mount, in
  // StrictMode, or when a state update produced the same settings. The latest callback is read from a ref (an inline
  // one is fine).
  const onSettingsChangeRef = React.useRef(onSettingsChange);
  React.useEffect(() => {
    onSettingsChangeRef.current = onSettingsChange;
  }, [onSettingsChange]);
  const lastReportedRef = React.useRef<string>(settingsKeyOf(userColumnWidths, effectiveSort));
  React.useEffect(() => {
    const key = settingsKeyOf(userColumnWidths, effectiveSort);
    if (key === lastReportedRef.current) return;
    lastReportedRef.current = key;
    onSettingsChangeRef.current?.(settingsOf(userColumnWidths, effectiveSort));
  }, [userColumnWidths, effectiveSort]);

  // "Clear all" (owner 2026-11-23): a CHANGED key returns to the configured widths (auto-fit comes back) and order,
  // and clears the column filters too (the chip state; it is not part of the persisted settings).
  const lastResetKeyRef = React.useRef(settingsResetKey);
  React.useEffect(() => {
    if (lastResetKeyRef.current === settingsResetKey) return;
    lastResetKeyRef.current = settingsResetKey;
    setUserColumnWidths(prev => (Object.keys(prev).length === 0 ? prev : {}));
    setUserSort(undefined);
    setChipState(prev => (Object.keys(prev).length === 0 ? prev : {}));
  }, [settingsResetKey]);

  const columnSizingOptions: TableColumnSizingOptions = React.useMemo(() => {
    const options: TableColumnSizingOptions = {};
    if (visibleColumns.length === 0) return options;
    const baseSum = visibleColumns.reduce((s, c) => s + c.width, 0);
    // The grid fits the columns to the container until the user (or a saved setting) sets a width; see the loop below.
    const fitsToContainer = Object.keys(userColumnWidths).length === 0;
    // Reserve space for selection cell (~44px when multiselect), gridScroll
    // horizontal padding (24px = 12+12), and a small scrollbar safety
    // buffer (10px). Anything left over is shared across the columns.
    const selectionWidth = resolved && resolved.behavior.selectionMode === 'multi' ? 44 : 0;
    // ai-spaarke-ai-workspace-UI-r1 iter 2 round 11 (2026-06-09), narrowed by D-60 (#4185, 2026-12-11):
    // Subtract per-cell horizontal padding (~24px = 12+12 spacingHorizontalM)
    // from each column's available width, but ONLY where the cells are
    // content-box. A host that hasn't declared
    // `*, *::before, *::after { box-sizing: border-box }` renders every cell
    // `+24px` wider than its declared width (content-box adds padding on top
    // of width), so without the reserve the columns sum past `available`.
    // Operator round 10 diagnostic confirmed exactly this for an unreset
    // surface (col[1] declared 150px → rendered 174px). On a border-box host
    // (the external SPA, the Console) the declared width already includes the
    // padding, so the reserve was lost space (~24px a column; ~190px on eight
    // columns) and squeezed columns toward their `columnMinWidth` floors, which
    // cut dates such as "Dec 12, 2026". The rule now follows what the host
    // really renders: `borderBoxCells` is read from the computed `box-sizing`
    // of a rendered header cell (`measureBorderBoxCells`), and the reserve is
    // taken unless that says `border-box`. Until it is measured it is `false`,
    // so an unmeasured grid and every content-box host keep the reserve.
    const perColPaddingReserve = borderBoxCells ? 0 : visibleColumns.length * 24;
    // Task 023a: the fixed-width row-actions column (when present) is taken off the shared space first.
    const actionsWidth = hasRowActions && rowActions ? rowActionsColumnWidth(rowActions) : 0;
    const available = Math.max(0, containerWidth - selectionWidth - 24 - 10 - perColPaddingReserve - actionsWidth);
    // Bidirectional scale: when `available` < `baseSum`, scale < 1 shrinks
    // the columns to fit (down to each column's minimum); when `available`
    // > `baseSum`, scale > 1 expands them to fill. Skip the no-op when the
    // ResizeObserver hasn't fired yet (containerWidth === 0).
    const scale = available > 0 && baseSum > 0 ? available / baseSum : 1;
    // ai-spaarke-ai-workspace-UI-r1 iter 2 round 10 (2026-06-09):
    // Pass 1 — initial per-column scale + minWidth floor. Some columns will
    // hit their minWidth floor and stop shrinking; others stay scaled. The
    // total may overshoot `available` because of that asymmetry.
    const targets: number[] = [];
    const mins: number[] = [];
    let sum = 0;
    for (const col of visibleColumns) {
      const minW = columnMinWidth(col.label, col.width);
      const target = Math.max(minW, Math.round(col.width * scale));
      targets.push(target);
      mins.push(minW);
      sum += target;
    }
    // Pass 2 — if pass 1's sum exceeds `available` (caused by minWidth floors
    // refusing to shrink some columns while others were free to), redistribute
    // the overflow by proportionally shrinking columns that are STILL above
    // their minimum. The columns at minWidth stay put. This is the exact
    // step that prevents the operator round 8 symptom (table scrollWidth >
    // gridScroll clientWidth → horizontal scrollbar appears even though
    // column-by-column math looked fine).
    if (sum > available && available > 0) {
      const overflow = sum - available;
      const slackPerCol: number[] = targets.map((t, i) => t - mins[i]);
      const totalSlack = slackPerCol.reduce((s, x) => s + x, 0);
      if (totalSlack > 0) {
        const shrinkFactor = Math.min(1, overflow / totalSlack);
        for (let i = 0; i < targets.length; i++) {
          const shrink = Math.round(slackPerCol[i] * shrinkFactor);
          targets[i] = targets[i] - shrink;
        }
      }
    }
    for (let i = 0; i < visibleColumns.length; i++) {
      // A column the user dragged keeps the dragged width (F1-2 above); the others take the fit.
      const userWidth = userColumnWidths[visibleColumns[i].name];
      // The label-derived minimum is for the container fit only. Once the user has set a width (dragged, or saved by the
      // host), Fluent's auto-fit is off, and a user or persisted width and the drag floor clamp to the fixed floor, so a
      // saved 100px stays 100px and a long-label column can be narrowed again (#3008).
      const minWidth = fitsToContainer ? mins[i] : MIN_COLUMN_WIDTH;
      const width = userWidth !== undefined ? Math.max(MIN_COLUMN_WIDTH, userWidth) : targets[i];
      options[visibleColumns[i].name] = {
        defaultWidth: width,
        minWidth,
        idealWidth: width,
      };
    }
    if (actionsWidth > 0) {
      options[ROW_ACTIONS_COLUMN_ID] = { defaultWidth: actionsWidth, minWidth: actionsWidth, idealWidth: actionsWidth };
    }
    return options;
  }, [visibleColumns, containerWidth, borderBoxCells, resolved, hasRowActions, rowActions, userColumnWidths]);

  // Task 023a: the actions column keeps its width whatever Fluent's sizing state does (no resize, no auto-fit).
  const rowActionsCellStyle: React.CSSProperties | undefined = React.useMemo(() => {
    if (!hasRowActions || !rowActions) return undefined;
    const w = `${rowActionsColumnWidth(rowActions)}px`;
    return { width: w, minWidth: w, maxWidth: w, flexGrow: 0, flexShrink: 0, flexBasis: w };
  }, [hasRowActions, rowActions]);

  // Items with stable row ids (primaryId-derived, so selection survives reorder).
  const items: GridItem[] = React.useMemo(() => {
    if (!resolved) return [];
    return records.map((r, i) => ({
      ...r,
      _rowId: String(r[resolved.primaryIdAttribute] ?? `__row_${i}`),
    }));
  }, [records, resolved]);

  const handleSelectionChange = React.useCallback<NonNullable<FluentDataGridProps['onSelectionChange']>>(
    (_ev, data) => {
      setSelectedRowIds(data.selectedItems);
    },
    []
  );

  const refresh = React.useCallback(() => {
    // Re-fetch from config (in case the underlying record changed) AND reset lazy load.
    setRefreshCounter(n => n + 1);
    resetLazyLoad();
  }, [resetLazyLoad]);

  // `refreshSignal` (host-bumped): refresh on a change, never on the first value.
  const lastRefreshSignalRef = React.useRef(refreshSignal);
  React.useEffect(() => {
    if (refreshSignal === lastRefreshSignalRef.current) return;
    lastRefreshSignalRef.current = refreshSignal;
    refresh();
  }, [refreshSignal, refresh]);

  // Command-bar dispatcher. `useCallback` MUST run unconditionally — declared
  // here BEFORE the loading/error early-returns so hook order stays stable
  // across renders (React error #310 otherwise).
  const handleCommandInvoke = React.useCallback(
    (commandId: string, ids: ReadonlyArray<string>) => {
      onCommandInvoke?.(commandId, Array.from(ids), {
        configId,
        entityName: resolved?.entityName ?? '',
        parentContext,
        selectedIds: Array.from(ids),
      });
    },
    [onCommandInvoke, configId, resolved?.entityName, parentContext]
  );

  // Selection ids as strings — passed into context for extensions.
  const selectedIds = React.useMemo(() => new Set<string>(Array.from(selectedRowIds).map(String)), [selectedRowIds]);

  // Density derives from configjson; consumer may toggle via a later command-bar primitive.
  const density: 'medium' | 'small' = resolved?.display.densityDefault === 'compact' ? 'small' : 'medium';

  // ───────────────────────────────────────────────────────────────────────────
  // Loading / error / empty states
  // ───────────────────────────────────────────────────────────────────────────
  if (loadState.isLoading) {
    return (
      <div className={mergeClasses(styles.root, className)} aria-busy="true">
        <div className={styles.loadingOverlay}>
          <Spinner size="medium" label="Loading grid configuration..." />
        </div>
      </div>
    );
  }

  if (loadState.error || !loadState.entityMetadata || !resolved) {
    // End users get one sentence they can act on; the technical detail (a missing source, a server message from a metadata
    // read) stays in the console (logged once per failure by the effect above), never in the page.
    return (
      <div className={mergeClasses(styles.root, className)} role="alert">
        <div className={mergeClasses(styles.errorBanner, styles.errorBannerWithAction)}>
          <Text size={300}>{CONFIG_LOAD_FAILED_TEXT}</Text>
          <Button size="small" appearance="secondary" onClick={refresh}>
            Try again
          </Button>
        </div>
      </div>
    );
  }

  const contextValue: DataGridContextValue = {
    selectedIds,
    refresh,
    currentView: resolved.display.title ?? loadState.savedQuery?.name ?? 'View',
    parentContext,
    dataverseClient,
    entityMetadata: loadState.entityMetadata,
  };

  // Task 023a: host row-source states. D-57 review F1: on the FetchXML path the notice follows the client's `truncated` flag
  // (the external module seam's "records you may read can be missing"); a client that never sets it shows no notice.
  const hostRowsError = hostRowsActive ? hostRows.error : null;
  const hostRowsTruncated = hostRowsActive ? hostRows.truncated : lazy.truncated;
  const rowNounOne = rowNoun?.one || 'row';
  const rowNounOther = rowNoun?.other || 'rows';
  // An incomplete list with no rows, or a failed load, is not "no records": the notice / banner says so instead.
  // (loadState.isLoading is always false here: the configuration-loading state returned above.)
  const isEmpty = !isLoadingRows && records.length === 0 && !hostRowsError && !fetchXmlError && !hostRowsTruncated;
  const rowsSelectable = resolved.behavior.selectionMode !== 'none';
  const selectedCount = selectedRowIds.size;
  const totalCount = records.length;
  const visibleTitle = resolved.display.title ?? loadState.savedQuery?.name ?? '';

  // ViewSelector data — sibling savedqueries surfaced as `SavedView[]`. Falls
  // back to a single-entry list (the active view) when sibling fetch failed.
  const selectorViews: ReadonlyArray<SavedView> =
    loadState.availableViews.length > 0
      ? loadState.availableViews.map(v => ({ id: v.id, name: v.name, isDefault: v.isDefault }))
      : loadState.savedQuery
        ? [{ id: '__active__', name: loadState.savedQuery.name || visibleTitle || 'View' }]
        : [];
  const currentViewId =
    activeSavedQueryId ??
    // R2 UAT §5.1 (2026-07-03): when availableViews is restricted to a single
    // view (via SectionInstance.overrides.availableViews or config-level
    // allowlist), force currentViewId to that view's id. Otherwise the
    // name-match against the initially-loaded default savedQuery may fail
    // (default may not be in the allowlist) → currentViewId falls back to
    // '__active__' → ViewSelector's `views.find(id === '__active__')` returns
    // undefined → activeLabel is '' → blank view picker in the toolbar.
    (loadState.availableViews.length === 1
      ? loadState.availableViews[0].id
      : loadState.savedQuery
        ? // Match the active savedQuery against availableViews by name; the savedQuery
          // result doesn't carry its own id field.
          (loadState.availableViews.find(v => v.name === loadState.savedQuery?.name)?.id ?? '__active__')
        : '');

  // D-32 (#3009): the header card holds the view selector and the command bar. A host that shows no selector and
  // whose command bar has no items (every default off, no host commands) would otherwise get an empty rounded band.
  const hasViewSelector =
    showViewSelector && ((externalViews !== undefined && externalViews.views.length > 0) || selectorViews.length > 0);
  const showHeaderCard =
    hasViewSelector || commandBarHasItems(resolved.commandBar, hostCommands, hiddenBuiltInCommands);

  return (
    <DataGridContextProvider value={contextValue}>
      <div className={mergeClasses(styles.root, className)} aria-label={contextValue.currentView}>
        {showHeaderCard && (
          <div className={styles.headerCard}>
            <div className={styles.headerLeft}>
              {showViewSelector && externalViews && externalViews.views.length > 0 ? (
                // Host-owned views (e.g. reconciliation grid configs) rendered in the
                // native toolbar position, bypassing the saved-query selector (item 2).
                <ViewSelector
                  views={externalViews.views}
                  activeViewId={externalViews.activeViewId}
                  onViewChange={externalViews.onViewChange}
                  onBack={onBack}
                  theme={theme}
                />
              ) : showViewSelector && selectorViews.length > 0 ? (
                <ViewSelector
                  views={selectorViews}
                  activeViewId={currentViewId}
                  onViewChange={setActiveSavedQueryId}
                  onBack={onBack}
                  theme={theme}
                />
              ) : (
                <span aria-hidden="true" />
              )}
            </div>
            <DataGridCommandBar
              config={resolved.commandBar}
              entityName={resolved.entityName}
              selectedIds={Array.from(selectedRowIds).map(String)}
              records={sortedRecords}
              columns={visibleColumns}
              exportCellText={exportCellText}
              currentView={contextValue.currentView}
              refresh={refresh}
              theme={theme}
              // OOB pattern: top 3 actions (Refresh, Delete, View Switcher caret)
              // stay inline; the rest live in the `⋯` overflow menu. The header
              // card has `overflow: hidden` to clip safely if the dialog is too
              // narrow to fit all 3.
              inlineLimit={3}
              onCommandInvoke={handleCommandInvoke}
              onCreateNew={onCreateNew}
              hostCommands={hostCommands}
              hiddenBuiltInCommands={hiddenBuiltInCommands}
            />
          </div>
        )}

        <div className={styles.innerCard}>
          {/*
           * The horizontal FilterChipBar primitive is INTENTIONALLY not mounted
           * here. Filter UI lives inside the column-header chevron menu
           * (`HeaderCellContent` → `Filter by` → popover) — the Power Apps OOB
           * pattern. The FilterChipBar primitive remains exported from
           * `@spaarke/ui-components` for hosts that want a strip-style filter
           * row instead.
           */}

          {/* Task 023a: host row source — a rejected page (error banner) or an incomplete list (notice). */}
          {hostRowsError && (
            <div className={mergeClasses(styles.errorBanner, styles.hostRowsBanner)} role="alert">
              <Text size={300}>{hostRowsError.message || 'The rows could not be loaded.'}</Text>
            </div>
          )}
          {/* D-24 (#2939): a failed FetchXML page: one fixed sentence and Try again (the lazy loader's reset: page 1, error
              cleared), the same shape as the configuration-error banner. Try again also restarts a list a failed
              mid-list page stopped. */}
          {fetchXmlError && (
            <div
              className={mergeClasses(styles.errorBanner, styles.errorBannerWithAction, styles.hostRowsBanner)}
              role="alert"
            >
              <Text size={300}>{FETCHXML_LOAD_FAILED_TEXT}</Text>
              <Button size="small" appearance="secondary" onClick={resetLazyLoad}>
                Try again
              </Button>
            </div>
          )}
          {hostRowsTruncated && (
            <MessageBar intent="warning" className={styles.hostRowsBanner} data-testid="datagrid-truncated-notice">
              <MessageBarBody>
                {totalCount === 0
                  ? `The ${rowNounOther} could not be loaded just now, so none are shown. This does not mean there are none — please try again.`
                  : `This list is incomplete: only ${totalCount} ${totalCount === 1 ? rowNounOne : rowNounOther} could be shown. Some ${rowNounOther} are not listed here.`}
              </MessageBarBody>
            </MessageBar>
          )}

          <div className={mergeClasses(styles.gridScroll, styles.gridTableOverride)} ref={setScrollContainer}>
            {/*
             * The FluentDataGrid is ALWAYS rendered (even when there are zero
             * rows) so the column-header row — which hosts the chevron menus
             * for Sort / Filter by / Column width — stays visible. If we
             * unmounted it on the empty path, a filter that yielded 0 rows
             * would leave the user with no way back to clear the filter.
             * Power Apps OOB pattern: header always visible, body empty,
             * empty-state message sits below the (empty) body.
             *
             * Responsive sizing: FluentDataGrid re-reads `columnSizingOptions`
             * when they change (@fluentui/react-table 9.19.x handles
             * `COLUMN_SIZING_OPTIONS_UPDATED` live), so a container-width
             * change re-fits the columns in place. The grid is NOT keyed on
             * the width (an earlier 50px-bucket key remounted it on every
             * width change and lost the sort and focus — R4 task 028 review
             * F1-1). We do NOT gate the mount on a non-zero width — that
             * would collapse gridScroll's flex:1 layout (no children) and
             * prevent the initial width measurement, leaving an empty pane.
             */}
            <FluentDataGrid
              items={items}
              columns={tableColumns}
              selectionMode={
                resolved.behavior.selectionMode === 'none'
                  ? undefined
                  : resolved.behavior.selectionMode === 'single'
                    ? 'single'
                    : 'multiselect'
              }
              selectedItems={selectedRowIds}
              onSelectionChange={handleSelectionChange}
              sortable={resolved.behavior.enableSorting}
              // Always controlled, so the column menu and a header-cell click share one sort (see the Sort block).
              sortState={fluentSortState}
              onSortChange={handleSortChange}
              resizableColumns={resolved.behavior.enableColumnResize}
              columnSizingOptions={columnSizingOptions}
              resizableColumnsOptions={resizableColumnsOptions}
              onColumnResize={handleColumnResize}
              focusMode="composite"
              size={density}
              getRowId={(item: GridItem) => item._rowId}
              // CSS belt-and-suspenders: maxWidth caps the FluentDataGrid at
              // the container width even if `columnSizingOptions` failed to
              // apply. Without this, when
              // sum-of-column-widths > container width, the grid renders past
              // the container's right edge with a permanent horizontal scroll
              // (round 2 testing feedback).
              style={{
                width: '100%',
                maxWidth: containerWidth > 0 ? `${containerWidth}px` : undefined,
              }}
              aria-label={contextValue.currentView}
            >
              <DataGridHeader>
                <DataGridRow
                  // Fluent renders an explicitly passed selection cell even when the grid is not selectable, so a
                  // `selectionMode: 'none'` grid would show dead checkboxes. Pass the slot only when rows can be selected.
                  selectionCell={
                    rowsSelectable ? { checkboxIndicator: { 'aria-label': 'Select all rows' } } : undefined
                  }
                >
                  {({ renderHeaderCell, columnId }) =>
                    columnId === ROW_ACTIONS_COLUMN_ID ? (
                      // Task 023a: fixed width, no resize handle (`aside`), no sort (no `compare`).
                      <DataGridHeaderCell className={styles.headerCell} style={rowActionsCellStyle} aside={null}>
                        {renderHeaderCell()}
                      </DataGridHeaderCell>
                    ) : (
                      <DataGridHeaderCell className={styles.headerCell}>{renderHeaderCell()}</DataGridHeaderCell>
                    )
                  }
                </DataGridRow>
              </DataGridHeader>
              <DataGridBody<GridItem>>
                {({ item, rowId }) => (
                  <DataGridRow<GridItem>
                    key={rowId}
                    selectionCell={rowsSelectable ? { checkboxIndicator: { 'aria-label': 'Select row' } } : undefined}
                  >
                    {({ renderCell, columnId }) =>
                      columnId === ROW_ACTIONS_COLUMN_ID ? (
                        <DataGridCell className={styles.cell} style={rowActionsCellStyle}>
                          {renderCell(item)}
                        </DataGridCell>
                      ) : (
                        <DataGridCell className={styles.cell}>{renderCell(item)}</DataGridCell>
                      )
                    }
                  </DataGridRow>
                )}
              </DataGridBody>
            </FluentDataGrid>

            {isEmpty && (
              <div className={styles.emptyState}>
                {hostEmptyState ?? (
                  <Text size={400} weight="semibold">
                    {resolved.display.emptyStateMessage ?? 'No records to display'}
                  </Text>
                )}
              </div>
            )}

            {isLoadingRows && (
              <div className={styles.loadMoreContainer}>
                <Spinner size="small" label="Loading more..." />
              </div>
            )}

            {/* Infinite-scroll sentinel — IntersectionObserver wired above in useEffect. */}
            <div ref={sentinelRef} className={styles.sentinel} aria-hidden="true" />
          </div>

          <div className={styles.footer} role="status" aria-live="polite">
            <Text size={200}>
              Rows: {totalCount}
              {hasMore ? '+' : ''}
              {selectedCount > 0 ? ` • ${selectedCount} selected` : ''}
            </Text>
          </div>
        </div>
      </div>
    </DataGridContextProvider>
  );
};

export default DataGrid;
