/**
 * GridWidgetBody — the thin shared-grid (`configId=…`) wrapper factory every outside-counsel
 * workspace widget resolves to (task 016). Per constraints ("a widget = a sprk_gridconfiguration
 * record + a thin wrapper + a registry entry"), each of the five widget files under this directory
 * is a one-line call to `createGridWidgetBody(CONFIG_ID)` — this file is the ONE shared
 * implementation, not five hand-rolled grids (§11).
 *
 * Deliberately mounts the shared grid (through `<ExternalDataGrid>`) rather than `<DataGridPageShell>` — the shell injects a
 * GLOBAL `html/body { overflow:hidden; height:100% }` CSS reset intended for a standalone Custom
 * Page's own document (see DataGridPageShell.tsx file header: "the shell's canonical Custom Page
 * mount"). This SPA embeds the grid as ONE TAB inside the larger workspace shell (tab strip +
 * pinned Quick Start + assistant dock) — injecting that reset globally would fight the shell's own
 * scroll/layout chrome. Theme resolution mirrors what the shell does internally
 * (`resolveCodePageTheme` + `setupCodePageThemeListener`, the SAME utility `main.tsx` already uses
 * for the app's ambient theme) so the grid's own popover/menu PORTALS (which render outside the
 * React tree, via `applyStylesToPortals`) still resolve dark/light/Teams correctly (ADR-021).
 *
 * Read-only (NFR-01): no `onCreateNew` / write-path override is wired — the framework's default
 * command-bar `+ New` action opens `Xrm.Navigation.openForm`, which no-ops on this Xrm-free host
 * (there is no `window.Xrm`); each grid config also sets `commandBar.showDefaultCommands` behavior
 * via its `sprk_configjson` where relevant. See notes/task-016-deviations.md.
 *
 * ROW-OPEN (R3 task 050, FR-01). The grid's default row-open is `Xrm.Navigation.navigateTo`, which no-ops without
 * `Xrm` (R2 UAT 3E: "row click does nothing"). This wrapper passes `onRecordOpen` so the primary-name link opens the
 * in-app record view, `RecordTemplateModal` (SprkModal, ADR-050; R4 task 005), with the grid's loaded row ids for
 * "1 of N" browsing, and
 * `onRecordsLoaded` to keep those ids. The handler lives here and not in `<ExternalDataGrid>` because that wrapper's
 * text is pinned by ExternalSpaGridViewSelectorGuardTests (a security guard); it already forwards both props.
 * Browse order is the grid's loaded order (the server's query order, accumulated page by page); a column the user
 * sorts in the grid's own header is not reflected in it.
 * D-57 (#3734): a Documents-grid row listed only through one of the caller's own service requests is read, downloaded and
 * previewed through that request's routes and offers no Copy link (`gridDocumentSource`), decided per row while browsing.
 *
 * GRID SETTINGS (R4 task 032, FR-19). The user's column widths and sort are remembered per browser, per grid configuration id
 * (`useGridSettings` over `services/gridSettingsStore`), and a "Clear all" command is added to the grid's toolbar after the
 * host's own commands. The shared grid takes and reports plain settings through its opt-in props; the storage is the SPA's.
 *
 * NO VIEW SELECTOR (unified-access-control-r2 task 157, owner round 4 item 7). That is a SECURITY setting, not a
 * cosmetic one. The shared grid enforces it itself inside this SPA (DataGridExternalHost: the provider at the
 * app root and the constant this SPA's Vite build defines), whatever props reach it, and it then never requests
 * the saved-query list. As defence in depth the grid is also mounted through `<ExternalDataGrid>`, which forces
 * `showViewSelector={false}`. With the selector on, the grid offered the entity's INTERNAL MDA main views
 * (`/savedqueries/{entity}`), and the BFF had to admit every column those views project. With it off, the
 * grid only ever runs its own `sprk_gridconfiguration` FetchXML, so each external module's server column
 * allow-list (ExternalAccessModule.cs) is that config's columns plus the scope and /record default columns,
 * and nothing more. Turning the selector back on would make every sibling view error with
 * DV_FETCHXML_COLUMN_NOT_PERMITTED. The arch guard ExternalSpaGridViewSelectorGuardTests asserts the provider
 * mount and the build constant, and (defence in depth) refuses any import of the shared grid outside the
 * wrapper's own file and any use of `<ExternalDataGrid>` here other than as a JSX tag.
 */
import * as React from 'react';
import { makeStyles } from '@fluentui/react-components';
import { gridDataverseClient } from '../services/gridDataverseClient';
import { useAmbientTheme } from './useAmbientTheme';
import { ExternalDataGrid } from './ExternalDataGrid';
import { useGridSettings } from './useGridSettings';
import { getRecordDetailEntity } from '../components/detail/RecordDetailFields';
import { RecordTemplateModal } from '../components/record/RecordTemplateModal';
import { getRecordTemplate } from '../components/record/recordTemplates';
import { gridDocumentSource } from '../components/record/sections/DocumentsSection';
import type { ChildRecordSource } from '../components/record/childRecord';
import type { RecordTemplateConfig } from '../components/record/recordTemplate.types';
import type { WidgetBodyProps } from '../registry/PlaceholderWidgetBody';

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    height: '100%',
    minHeight: 0,
    width: '100%',
    minWidth: 0,
  },
});

/**
 * The grid's row-open callback type, read off the wrapper's props (`typeof` is the one non-JSX use of the wrapper
 * the grid guard allows) so this file never imports the shared grid's module.
 */
type RecordOpenHandler = NonNullable<React.ComponentProps<typeof ExternalDataGrid>['onRecordOpen']>;

/** The record the detail modal is showing, and the row set it pages through. */
interface DetailTarget {
  config: RecordTemplateConfig;
  ids: readonly string[];
  index: number;
  /**
   * D-57 (#3734): per id (same order as `ids`), how that row's record is read when not through the module; undefined = the
   * module read and a Copy link, as before. Only the Documents grid sets any (`gridDocumentSource`).
   */
  sources?: ReadonlyArray<ChildRecordSource | undefined>;
}

/** D-57: the per-row record source of an entity's grid rows, for the entities that have one. */
const ROW_SOURCES: Readonly<Record<string, (row: Record<string, unknown>) => ChildRecordSource | undefined>> = {
  sprk_document: gridDocumentSource,
};

/**
 * Commands the host of a grid body adds to the shared grid's command bar (the grid's generic `hostCommands` slot),
 * read off the wrapper's props so this file never imports the shared grid's module. Placement and id-collision rules
 * are on the shared `DataGridHostCommand` type. Absent: the grid's toolbar is exactly what its configuration gives.
 */
export type GridHostCommands = React.ComponentProps<typeof ExternalDataGrid>['hostCommands'];

/**
 * The shared grid's per-host overrides (custom cell renderers keyed by column), read off the wrapper's props like
 * {@link GridHostCommands}. R4 task 020: the Invoices grid passes a `sprk_reviewdetail` renderer through it.
 */
export type GridOverrides = React.ComponentProps<typeof ExternalDataGrid>['overrides'];

/** The props of a grid widget body: the registry's `WidgetBodyProps` plus the optional host commands. */
export type GridWidgetBodyProps = WidgetBodyProps & { hostCommands?: GridHostCommands };

/**
 * Builds a widget-body component bound to one `sprk_gridconfiguration` record id. The returned
 * component ignores the incoming `title`/`description` props (the shared grid framework renders its
 * OWN header from `sprk_configjson.display.title`) — matches `WidgetBodyComponent`'s contract so it
 * plugs into `widgetRegistry.ts`'s `lazyLoader` unchanged. The one extra, optional prop is `hostCommands`: commands
 * the host widget adds to the grid's toolbar (see {@link GridHostCommands}); the registry never passes it.
 *
 * The optional second argument is the grid's `overrides` (task 020, {@link GridOverrides}): a fixed value per widget,
 * handed to the grid as is. Omitted (every widget but Invoices), the grid gets none, exactly as before.
 */
export function createGridWidgetBody(
  configId: string,
  overrides?: GridOverrides
): React.ComponentType<GridWidgetBodyProps> {
  const GridWidgetBody: React.FC<GridWidgetBodyProps> = ({ hostCommands }) => {
    const s = useStyles();
    const theme = useAmbientTheme();
    // The grid's loaded rows, in grid order. A ref, not state: the grid re-fires `onRecordsLoaded` whenever its
    // handler identity changes, and nothing renders from the rows until a row is opened.
    const rowsRef = React.useRef<ReadonlyArray<Record<string, unknown>>>([]);
    // The last record shown, kept after the modal closes: the modal is closed with `open={false}`, never unmounted while
    // open, which would leave the page aria-hidden (#2658). `seq` keys each opening and changes only while closed.
    const [detail, setDetail] = React.useState<(DetailTarget & { open: boolean; seq: number }) | null>(null);
    // Remounts the grid so it re-reads after the user deleted a record in the detail modal (each opening is a fresh modal
    // that forgets what was deleted before, so the stale row would otherwise stay in the grid and reopen as "no access").
    const [gridKey, setGridKey] = React.useState(0);
    const deletedRef = React.useRef(false);

    // FR-19 (task 032): this grid's widths and sort are remembered per browser, and "Clear all" (which also clears the
    // column filters) is a command of its toolbar, after the host's own (e.g. Submit invoice). The shared grid only reports and accepts the settings.
    const { gridProps: settingsProps, resetCommand } = useGridSettings(configId);
    const toolbarCommands = React.useMemo(
      () => (hostCommands ? [...hostCommands, resetCommand] : [resetCommand]),
      [hostCommands, resetCommand]
    );

    const handleRecordsLoaded = React.useCallback((records: ReadonlyArray<Record<string, unknown>>) => {
      rowsRef.current = records;
    }, []);

    const handleRecordOpen = React.useCallback<RecordOpenHandler>((recordId, record, ctx) => {
      const cfg = getRecordDetailEntity(ctx.entityName);
      const template = getRecordTemplate(ctx.entityName);
      // An entity with no record view (no read description or no template): row-open stays a no-op (as before).
      if (!cfg || !template || !recordId) return;
      const wanted = recordId.toLowerCase();
      const rows = rowsRef.current.filter(r => String(r[cfg.idAttribute] ?? '').length > 0);
      const ids = rows.map(r => String(r[cfg.idAttribute]));
      const at = ids.findIndex(id => id.toLowerCase() === wanted);
      // D-57: each row's own source, decided from the row the grid listed (a request-only document reads through its request).
      const sourceOf = Object.prototype.hasOwnProperty.call(ROW_SOURCES, ctx.entityName)
        ? ROW_SOURCES[ctx.entityName]
        : undefined;
      // The opened row is always in the set; if the grid has not reported it, browse just that one record.
      const target: DetailTarget =
        at >= 0
          ? { config: template, ids, index: at, sources: sourceOf ? rows.map(sourceOf) : undefined }
          : {
              config: template,
              ids: [recordId],
              index: 0,
              sources: sourceOf ? [sourceOf(record)] : undefined,
            };
      setDetail(prev => (prev?.open ? { ...prev, ...target } : { ...target, open: true, seq: (prev?.seq ?? 0) + 1 }));
    }, []);

    const handleIndexChange = React.useCallback((index: number) => setDetail(d => (d ? { ...d, index } : d)), []);
    const handleRecordDeleted = React.useCallback(() => {
      deletedRef.current = true;
    }, []);
    const handleClose = React.useCallback(() => {
      setDetail(d => (d ? { ...d, open: false } : d));
      if (deletedRef.current) {
        deletedRef.current = false;
        rowsRef.current = [];
        setGridKey(k => k + 1);
      }
    }, []);

    // The shown row's source: read when the shown id changes (`useRecord` keeps the reader in a ref, so a new identity alone
    // re-reads nothing).
    const detailSource = detail?.sources?.[detail.index];

    return (
      <div className={s.root}>
        <ExternalDataGrid
          key={gridKey}
          configId={configId}
          dataverseClient={gridDataverseClient}
          theme={theme}
          onRecordsLoaded={handleRecordsLoaded}
          onRecordOpen={handleRecordOpen}
          hostCommands={toolbarCommands}
          overrides={overrides}
          {...settingsProps}
        />
        {detail && (
          <RecordTemplateModal
            key={detail.seq}
            open={detail.open}
            onClose={handleClose}
            config={detail.config}
            recordIds={detail.ids}
            index={detail.index}
            onIndexChange={handleIndexChange}
            onRecordDeleted={handleRecordDeleted}
            readRecord={detailSource?.read}
            linkable={detailSource?.linkable ?? true}
          />
        )}
      </div>
    );
  };
  GridWidgetBody.displayName = `GridWidgetBody(${configId})`;
  return GridWidgetBody;
}
