/**
 * <CommandBar /> — the DataGrid framework's command bar primitive.
 *
 * Renders a Power Apps OOB-style grid command bar: a small number of
 * `inlineLimit` subtle icon+text buttons followed by a `…` overflow menu that
 * holds the remainder. Built-in actions resolved from `CommandBarConfig` are
 * `refresh`, `delete-selected`, `create-form`, `export-excel`, `edit-columns`,
 * `edit-filters`, plus host-registered `custom` actions.
 *
 * **Layout (matches Power Apps OOB grid header)**:
 *   [↻ Refresh] [🗑 Delete]  │  [⋯]
 *                            │   └─ MenuPopover with remaining items
 *                            │
 *                            └─ thin vertical Divider
 *
 * All inline triggers AND menu items use `appearance="subtle"` — no primary
 * blue, no background fill. `+New` no longer gets prominent CTA styling; it
 * lives in the overflow menu by default (callers can raise `inlineLimit` if
 * they need it inline).
 *
 * **Lifted from**: `src/solutions/EventsPage/src/App.tsx` (`openNewEventForm`,
 * `deleteSelectedEvents`, `executeBulkStatusUpdate`). All three are now generic
 * over `entityName` (see `defaults.ts`).
 *
 * **Key behavior preserved from the lifted code**:
 *  - Confirmation for `delete-selected` uses a Fluent v9 `<Dialog>` (NOT `window.confirm`).
 *  - Bulk operations use `Promise.all` + a `<Spinner>` overlay for >10 records.
 *  - The Dialog surface is re-wrapped in `<FluentProvider applyStylesToPortals theme={…} />`
 *    so dark mode renders correctly inside the portal (NFR-03).
 *  - `onCommandInvoke?(commandId, selectedIds)` fires for every invocation.
 *  - `requiresSelection` ('single' | 'multi') drives the disabled state in both
 *    inline buttons AND menu items.
 *  - Custom handler registry (`getCommandHandler`) is consulted for `custom` actions.
 *
 * **ADR**: ADR-021 (Fluent v9 + dark mode, tokens-only), ADR-022 (React-16-safe),
 *          NFR-03 (`applyStylesToPortals` on Dialog).
 * **FR**: FR-DG-08, FR-DG-14, FR-DG-17.
 *
 * @see CommandBarConfig
 * @see registerCommandHandler
 */

import * as React from 'react';
import {
  Button,
  Divider,
  Menu,
  MenuTrigger,
  MenuPopover,
  MenuList,
  MenuItem,
  Dialog,
  DialogSurface,
  DialogTitle,
  DialogBody,
  DialogContent,
  DialogActions,
  FluentProvider,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  Spinner,
  Text,
  Tooltip,
  makeStyles,
  mergeClasses,
  shorthands,
  tokens,
  webLightTheme,
  type Theme,
} from '@fluentui/react-components';
import {
  Add20Regular,
  Delete20Regular,
  ArrowSync20Regular,
  ArrowDownload20Regular,
  Column20Regular,
  Filter20Regular,
  MoreHorizontal20Regular,
  Dismiss16Regular,
} from '@fluentui/react-icons';

import { dataGridTokens } from '../tokens';
import type { CommandBarConfig, CommandBarItem, CommandBarAction } from '../../../types/DataGridConfiguration';
import type { ResolvedColumn } from '../configResolution';
import {
  DEFAULT_ACTION_META,
  DEFAULT_ACTION_HANDLERS,
  type DefaultHandler,
  type DefaultHandlerContext,
} from './defaults';
import { getCommandHandler } from './registry';
import type { ExportCellText } from './csvExport';

// ─────────────────────────────────────────────────────────────────────────────
// Constants
// ─────────────────────────────────────────────────────────────────────────────

/** Threshold above which bulk delete shows a progress spinner. */
const BULK_PROGRESS_THRESHOLD = 10;

/**
 * Default number of inline subtle buttons before the overflow `…` menu.
 * Matches Power Apps OOB: `Refresh + Delete` inline, everything else in the menu.
 */
const DEFAULT_INLINE_LIMIT = 2;

// ─────────────────────────────────────────────────────────────────────────────
// Props
// ─────────────────────────────────────────────────────────────────────────────

/**
 * A command supplied by the HOST of the grid (not by the `sprk_gridconfiguration` record). The host
 * owns what the command does; the grid only places and renders it. Generic by design: no entity
 * names, no Xrm, no data access.
 *
 * Placement (fixed rule): host commands come FIRST in the effective item list, in the order
 * supplied, ahead of the configured and built-in items. They then follow the ordinary `inlineLimit`
 * rule: the first `inlineLimit` items are inline buttons, the rest are in the `...` overflow menu.
 * So a host command is inline unless the host supplies more of them than the limit.
 *
 * Collisions: a host command NEVER replaces a configured or built-in item (a built-in such as
 * `delete-selected` carries its own confirmation and selection gating, which a host must not bypass).
 * A host command whose `id` equals the `id` of a configured item, or of ANY built-in action
 * (`refresh`, `delete-selected`, `create-form`, `export-excel`, `edit-columns`, `edit-filters`, whether
 * or not it is shown), is SKIPPED (not rendered) and a `console.warn` names the id. Choose an id of
 * your own. Among host commands with the same `id`, the first wins.
 *
 * Appearance: like every item in this bar, a host command is a subtle button; there is no primary
 * call-to-action here (see `renderInlineButton`).
 */
export interface DataGridHostCommand {
  /** Stable, unique command id. Passed to `onCommandInvoke` and used as the React key. */
  id: string;
  /** Visible label (also the accessible name and tooltip). */
  label: string;
  /** Optional icon element (for example a Fluent icon). Absent: text only. */
  icon?: React.ReactElement;
  /** Invoked when the user activates the command. An error it throws is logged, not rethrown. */
  onInvoke: () => void | Promise<void>;
  /** Render the command disabled. Default false. */
  disabled?: boolean;
}

/**
 * Props for {@link CommandBar}.
 *
 * The grid passes `entityName`, `selectedIds`, `records`, `columns`, `currentView`,
 * `parentContext`, and `refresh` directly so the command bar remains usable
 * standalone (e.g., in a Storybook story) without requiring the full
 * `DataGridContext`.
 */
export interface CommandBarProps {
  /** Resolved `commandBar` slice from the grid configuration. */
  config: CommandBarConfig;
  /**
   * Optional commands the HOST adds to the bar (see {@link DataGridHostCommand} for placement and
   * collision rules). Absent or empty: the bar is exactly what the configuration and built-ins give.
   * Pass a referentially stable array (`useMemo`) so the item list is not rebuilt every render.
   */
  hostCommands?: ReadonlyArray<DataGridHostCommand>;
  /** Logical name of the entity (`'sprk_event'`, `'account'`). */
  entityName: string;
  /** Currently-selected primary id values. */
  selectedIds: ReadonlyArray<string>;
  /** Currently-loaded records — used by `export-excel`. */
  records: ReadonlyArray<Record<string, unknown>>;
  /** Visible columns — used by `export-excel`. */
  columns: ReadonlyArray<ResolvedColumn>;
  /**
   * Optional: the text `export-excel` writes for a cell, or `undefined` to keep the default formatting of the raw
   * value. The grid passes one so a Money cell exports what it displays. Pass a stable function. Absent = unchanged.
   */
  exportCellText?: ExportCellText;
  /** Display name of the active savedquery / configjson title. */
  currentView: string;
  /** Trigger a hard refresh of the grid. */
  refresh: () => void;
  /** Optional drill-through parent context. */
  parentContext?: { entityType: string; id: string; name: string };
  /**
   * Active Fluent v9 theme — used to re-wrap the Dialog's portal surface so dark
   * mode resolves correctly (NFR-03). Defaults to `webLightTheme`.
   */
  theme?: Theme;
  /** Fires when the user invokes ANY command (default or custom). */
  onCommandInvoke?: (commandId: string, selectedIds: ReadonlyArray<string>) => void;
  /**
   * Optional override for the built-in `create-form` (`+ New`) command. When
   * supplied, clicking New calls this INSTEAD of `defaultCreateFormHandler`
   * (which opens the OOB create form via `Xrm.Navigation.openForm`) — the OOB
   * form is fully SUPPRESSED, not run in addition. Hosts use this to route New
   * to a custom surface (e.g. the Analysis grid opens the tabbed Quick Start
   * modal instead). Absent = the OOB create form (unchanged for every other
   * grid). `onCommandInvoke` still fires first as an observer.
   */
  onCreateNew?: () => void;
  /**
   * Built-in actions this HOST does not offer, whatever the configuration says. Each one is removed from the bar
   * (configured or auto-added). Use it when a host supplies its own replacement through `hostCommands`, e.g. the
   * communications grid hides `create-form` (the OOB form) and adds "New Email" and "New Message" (#2908). The ids
   * stay reserved: a host command still cannot take a built-in id. Absent or empty: no change.
   */
  hiddenBuiltInCommands?: ReadonlyArray<CommandBarAction>;
  /**
   * Number of items rendered as inline subtle buttons before the overflow `…` menu.
   * Defaults to 2 to match Power Apps OOB (Refresh + Delete inline; rest in overflow).
   * Set to 0 to push EVERYTHING into the overflow menu.
   */
  inlineLimit?: number;
  /** Optional className appended after component classes (Spaarke convention). */
  className?: string;
}

// ─────────────────────────────────────────────────────────────────────────────
// Styles — `makeStyles` at MODULE SCOPE per ADR-021
// ─────────────────────────────────────────────────────────────────────────────

const useStyles = makeStyles({
  // The toolbar plus, when a command fails, its error banner underneath. With no error it holds only the toolbar.
  // It must not shrink in a narrow header (in the header flex band only the view name gives way, with an ellipsis, so
  // the toolbar is never drawn over it), and `flex-end` keeps the toolbar at its own width when the error bar is wider.
  wrapper: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'flex-end',
    rowGap: tokens.spacingVerticalXS,
    flexShrink: 0,
  },
  // The error bar is capped; a longer message wraps inside it rather than widening the wrapper (and so the header).
  errorBar: {
    maxWidth: '28rem',
  },
  root: {
    display: 'flex',
    alignItems: 'center',
    // Right-align items by default — matches Power Apps OOB grid header chrome.
    // The outer DataGrid composition puts the title on the left and the command
    // bar on the right of a single flex band.
    justifyContent: 'flex-end',
    columnGap: tokens.spacingHorizontalXS,
    // Width auto so the bar shrinks to its content; the parent flex container
    // owns the left/right layout.
    width: 'auto',
    backgroundColor: dataGridTokens.commandBar.background,
    ...shorthands.border('1px', 'solid', dataGridTokens.commandBar.border),
    borderRadius: dataGridTokens.commandBar.borderRadius,
    boxShadow: dataGridTokens.commandBar.shadow,
    paddingLeft: tokens.spacingHorizontalS,
    paddingRight: tokens.spacingHorizontalS,
  },
  inlineButton: {
    // Icon + label, subtle appearance. Fluent v9's `Button` places the icon
    // slot on the LEFT of the children by default — exactly what OOB shows.
    // No extra rules needed; we rely on tokens via `appearance="subtle"`.
    minWidth: 'auto',
  },
  divider: {
    // Fluent v9 vertical Divider needs an explicit height to render inside a
    // flex row. We target the OOB ~20px tall thin separator.
    height: '20px',
    flexGrow: 0,
  },
  dialogStatus: {
    display: 'flex',
    alignItems: 'center',
    columnGap: tokens.spacingHorizontalS,
    color: tokens.colorNeutralForeground2,
  },
});

// ─────────────────────────────────────────────────────────────────────────────
// Icon registry — string → component. The CommandBarItem schema stores the
// icon as a *string* (matches the configjson hand-authoring contract) so the
// runtime resolves it through this table.
// ─────────────────────────────────────────────────────────────────────────────

const ICON_REGISTRY: Record<string, React.ReactElement> = {
  Add20Regular: <Add20Regular />,
  Delete20Regular: <Delete20Regular />,
  ArrowSync20Regular: <ArrowSync20Regular />,
  ArrowDownload20Regular: <ArrowDownload20Regular />,
  Column20Regular: <Column20Regular />,
  Filter20Regular: <Filter20Regular />,
  MoreHorizontal20Regular: <MoreHorizontal20Regular />,
};

function resolveIcon(name: string | undefined): React.ReactElement | undefined {
  if (!name) return undefined;
  return ICON_REGISTRY[name];
}

// ─────────────────────────────────────────────────────────────────────────────
// Build the effective item list — merges configjson `primary` + `secondary`
// with `showDefaultCommands` toggles.
//
// Auto-injection order is intentionally [refresh, delete-selected, create-form,
// export-excel, edit-columns, edit-filters] so the OOB inlineLimit=2 default
// renders `Refresh + Delete` inline (matches reference screenshot). Hosts that
// author explicit `primary`/`secondary` keep their authored ordering.
// ─────────────────────────────────────────────────────────────────────────────

const ALL_DEFAULT_ACTIONS: CommandBarAction[] = [
  'refresh',
  'delete-selected',
  'create-form',
  'export-excel',
  'edit-columns',
  'edit-filters',
];

/**
 * Map a default `CommandBarAction` id to the boolean key inside
 * `showDefaultCommands` so we can honor host opt-outs.
 */
const SHOW_DEFAULT_KEY: Record<string, keyof NonNullable<CommandBarConfig['showDefaultCommands']>> = {
  'create-form': 'newRecord',
  'delete-selected': 'delete',
  refresh: 'refresh',
  'export-excel': 'exportExcel',
  'edit-columns': 'editColumns',
  'edit-filters': 'editFilters',
};

/**
 * Synthesize a {@link CommandBarItem} for a default action when configjson
 * does not author it explicitly. R1 special case: `edit-columns` is hidden by
 * default per design.md §11.5 — callers must opt in via `showDefaultCommands.editColumns = true`.
 */
function makeDefaultItem(action: CommandBarAction): CommandBarItem {
  const meta = DEFAULT_ACTION_META[action];
  return {
    id: action,
    label: meta?.label ?? action,
    icon: meta?.icon ?? '',
    action,
    appearance: meta?.appearance ?? 'subtle',
    requiresSelection: action === 'delete-selected' ? 'multi' : false,
  };
}

/** A bar item: a configured/built-in item, or a host command carried alongside its schema-shaped item. */
type EffectiveItem = CommandBarItem & { hostCommand?: DataGridHostCommand };

function buildEffectiveItems(
  config: CommandBarConfig,
  hostCommands?: ReadonlyArray<DataGridHostCommand>,
  hiddenBuiltInCommands?: ReadonlyArray<CommandBarAction>
): EffectiveItem[] {
  // Only built-in actions can be hidden; a configured `custom` item is never removed by this list.
  const hidden = new Set<string>((hiddenBuiltInCommands ?? []).filter(a => ALL_DEFAULT_ACTIONS.includes(a)));
  const configured = buildConfiguredItems(config).filter(it => !hidden.has(it.action));
  if (!hostCommands || hostCommands.length === 0) return configured;

  // Host commands first, de-duplicated by id (first wins). A host id that collides with a configured item or any
  // built-in id is skipped, never allowed to replace it (built-ins carry their own confirmation + selection gating).
  const reserved = new Set<string>([...ALL_DEFAULT_ACTIONS, ...configured.map(it => it.id)]);
  const hostItems: EffectiveItem[] = [];
  const hostIds = new Set<string>();
  for (const hc of hostCommands) {
    if (reserved.has(hc.id)) {
      // eslint-disable-next-line no-console
      console.warn(
        `[CommandBar] Host command "${hc.id}" skipped: its id is already a configured or built-in command id. ` +
          'Use an id of your own; a host command never replaces an existing command.'
      );
      continue;
    }
    if (hostIds.has(hc.id)) continue;
    hostIds.add(hc.id);
    hostItems.push({
      id: hc.id,
      label: hc.label,
      icon: '',
      action: 'custom',
      appearance: 'subtle',
      requiresSelection: false,
      hostCommand: hc,
    });
  }
  return [...hostItems, ...configured];
}

/**
 * Whether the bar would draw anything: at least one configured / built-in / host command survives the same rules the
 * bar applies. A grid whose host turns every default command off and supplies none has an empty bar; the grid then
 * omits its header card instead of drawing an empty rounded band (D-32, #3009).
 */
export function commandBarHasItems(
  config: CommandBarConfig,
  hostCommands?: ReadonlyArray<DataGridHostCommand>,
  hiddenBuiltInCommands?: ReadonlyArray<CommandBarAction>
): boolean {
  return buildEffectiveItems(config, hostCommands, hiddenBuiltInCommands).length > 0;
}

function buildConfiguredItems(config: CommandBarConfig): CommandBarItem[] {
  const explicitItems: CommandBarItem[] = [...(config.primary ?? []), ...(config.secondary ?? [])];

  // Determine which built-ins to add — by default ON, except `edit-columns` (off in R1).
  const showDefault = config.showDefaultCommands ?? {};
  const explicitActions = new Set(explicitItems.map(it => it.action));

  for (const action of ALL_DEFAULT_ACTIONS) {
    if (explicitActions.has(action)) continue; // already authored explicitly

    const key = SHOW_DEFAULT_KEY[action];
    const explicitFlag = key !== undefined ? showDefault[key] : undefined;

    // edit-columns: R1 default OFF unless explicitly true
    if (action === 'edit-columns') {
      if (explicitFlag !== true) continue;
    } else {
      // Every other default is ON unless explicitly false
      if (explicitFlag === false) continue;
    }

    explicitItems.push(makeDefaultItem(action));
  }

  return explicitItems;
}

// ─────────────────────────────────────────────────────────────────────────────
// Component
// ─────────────────────────────────────────────────────────────────────────────

/**
 * Renders the grid's command bar in the Power Apps OOB pattern — the first
 * `inlineLimit` items as subtle icon+text buttons, then a `…` overflow menu
 * containing everything else.
 *
 * See module JSDoc for the visual mental model.
 */
export const CommandBar: React.FC<CommandBarProps> = props => {
  const {
    config,
    hostCommands,
    entityName,
    selectedIds,
    records,
    columns,
    exportCellText,
    currentView,
    refresh,
    parentContext,
    theme = webLightTheme,
    onCommandInvoke,
    onCreateNew,
    hiddenBuiltInCommands,
    inlineLimit = DEFAULT_INLINE_LIMIT,
    className,
  } = props;

  const styles = useStyles();

  // ── Dialog state for bulk-delete confirmation ────────────────────────────
  const [deleteDialogOpen, setDeleteDialogOpen] = React.useState<boolean>(false);
  const [isDeleting, setIsDeleting] = React.useState<boolean>(false);
  // D-16 (#2823): what the user is told when a command handler or the bulk delete fails. One fixed sentence (the
  // detail goes to the console, like the grid's other banners); null = nothing to show.
  const [commandError, setCommandError] = React.useState<string | null>(null);

  // ── Build effective item list (defaults + configjson + showDefaultCommands) ─
  const effectiveItems = React.useMemo(
    () => buildEffectiveItems(config, hostCommands, hiddenBuiltInCommands),
    [config, hostCommands, hiddenBuiltInCommands]
  );

  // ── Partition: first inlineLimit go inline, rest go in the overflow menu ─
  // Clamp the limit so 0 / negative / too-large all behave intuitively.
  const normalizedLimit = Math.max(0, Math.min(inlineLimit, effectiveItems.length));
  const inlineItems = React.useMemo(() => effectiveItems.slice(0, normalizedLimit), [effectiveItems, normalizedLimit]);
  const overflowItems = React.useMemo(() => effectiveItems.slice(normalizedLimit), [effectiveItems, normalizedLimit]);

  // Shared context passed to default + custom handlers.
  const handlerContext: DefaultHandlerContext = React.useMemo(
    () => ({
      entityName,
      selectedIds,
      records,
      columns,
      exportCellText,
      currentView,
      refresh,
      parentContext,
    }),
    [entityName, selectedIds, records, columns, exportCellText, currentView, refresh, parentContext]
  );

  // ── Resolve a handler for a given item ──────────────────────────────────
  const resolveHandler = React.useCallback((item: CommandBarItem): DefaultHandler | undefined => {
    if (item.action === 'custom') {
      if (!item.customHandlerId) {
        // eslint-disable-next-line no-console
        console.warn(`[CommandBar] custom action "${item.id}" missing customHandlerId.`);
        return undefined;
      }
      const handler = getCommandHandler(item.customHandlerId);
      if (!handler) {
        // eslint-disable-next-line no-console
        console.warn(
          `[CommandBar] No registered handler for "${item.customHandlerId}". ` +
            `Register one with registerCommandHandler() before rendering.`
        );
      }
      return handler;
    }
    return DEFAULT_ACTION_HANDLERS[item.action];
  }, []);

  // ── Invocation flow — bulk delete short-circuits to Dialog ─────────────
  const invokeItem = React.useCallback(
    async (item: EffectiveItem) => {
      // Fire the host hook FIRST so observers see every click, including ones the
      // Dialog will then intercept.
      onCommandInvoke?.(item.id, selectedIds);

      // A new command starts clean: the previous failure's banner no longer applies.
      setCommandError(null);

      // Host-supplied command: the host owns the behaviour; nothing else runs.
      if (item.hostCommand) {
        try {
          await item.hostCommand.onInvoke();
        } catch (err) {
          // eslint-disable-next-line no-console, no-restricted-syntax -- documented DataGridHostCommand contract: the host owns its command's errors and their UI; the grid only logs so one bad command cannot break the toolbar
          console.error(`[CommandBar] Host command "${item.id}" threw:`, err);
        }
        return;
      }

      // `create-form` override: when the host supplies `onCreateNew`, route New
      // there and SUPPRESS the default OOB create-form handler entirely (the
      // Analysis grid opens the tabbed Quick Start modal instead of the OOB
      // form). Every other grid (no override) falls through to the default.
      if (item.action === 'create-form' && onCreateNew) {
        onCreateNew();
        return;
      }

      if (item.action === 'delete-selected') {
        if (selectedIds.length === 0) return;
        setDeleteDialogOpen(true);
        return;
      }

      const handler = resolveHandler(item);
      if (!handler) return;
      try {
        await handler(handlerContext);
      } catch (err) {
        // eslint-disable-next-line no-console
        console.error(`[CommandBar] Handler for "${item.id}" threw:`, err);
        setCommandError(`"${item.label}" could not be completed. Try again.`);
      }
    },
    [onCommandInvoke, onCreateNew, selectedIds, resolveHandler, handlerContext]
  );

  // ── Bulk delete confirmation handler — only runs after Dialog confirm ──
  const performBulkDelete = React.useCallback(async () => {
    const handler = DEFAULT_ACTION_HANDLERS['delete-selected'];
    setIsDeleting(true);
    setCommandError(null);
    try {
      await handler(handlerContext);
    } catch (err) {
      // eslint-disable-next-line no-console
      console.error('[CommandBar] Bulk delete failed:', err);
      // Some of the selected records may already be gone (the deletes run together), so say so and point at Refresh.
      setCommandError(
        'The selected records could not be deleted, or only some of them were. Refresh to see the current list.'
      );
    } finally {
      setIsDeleting(false);
      setDeleteDialogOpen(false);
    }
  }, [handlerContext]);

  // ── Compute whether a given item is disabled based on selection requirement ─
  const isDisabled = React.useCallback(
    (item: EffectiveItem): boolean => {
      if (item.hostCommand?.disabled) return true;
      if (item.requiresSelection === 'single') {
        return selectedIds.length !== 1;
      }
      if (item.requiresSelection === 'multi') {
        return selectedIds.length === 0;
      }
      return false;
    },
    [selectedIds]
  );

  // ── Render a single inline subtle button (icon + Text label) ───────────
  const renderInlineButton = (item: EffectiveItem): React.ReactNode => {
    const icon = item.hostCommand ? item.hostCommand.icon : resolveIcon(item.icon);
    const disabled = isDisabled(item);
    // OOB pattern: every inline button is subtle. We intentionally ignore
    // `item.appearance` here — primary blue CTA buttons are NOT part of the
    // Power Apps grid pattern. Hosts that need a primary CTA should render it
    // outside the CommandBar.
    const button = (
      <Button
        key={item.id}
        appearance="subtle"
        icon={icon}
        disabled={disabled}
        onClick={() => {
          void invokeItem(item);
        }}
        aria-label={item.label}
        className={styles.inlineButton}
      >
        <Text>{item.label}</Text>
      </Button>
    );
    // Tooltip on enabled items only — disabled buttons swallow pointer events
    // in some browsers, which breaks Fluent's Tooltip relationship="label".
    return disabled ? (
      button
    ) : (
      <Tooltip key={`tip-${item.id}`} content={item.label} relationship="label" withArrow>
        {button}
      </Tooltip>
    );
  };

  // ── Render the overflow `…` menu containing everything past inlineLimit ─
  const renderOverflowMenu = (): React.ReactNode => {
    if (overflowItems.length === 0) return null;
    return (
      <Menu>
        <MenuTrigger disableButtonEnhancement>
          <Button appearance="subtle" icon={<MoreHorizontal20Regular />} aria-label="More commands" />
        </MenuTrigger>
        <MenuPopover>
          {/*
           * NFR-03 belt-and-suspenders: re-wrap the popover surface so dark
           * mode applies inside the portal. `MenuList` already inherits from
           * the page-level FluentProvider when `applyStylesToPortals` is set,
           * but the inner provider guarantees correct rendering even when
           * a host forgets to opt in at the root.
           */}
          <FluentProvider applyStylesToPortals theme={theme}>
            <MenuList>
              {overflowItems.map(item => (
                <MenuItem
                  key={item.id}
                  icon={item.hostCommand ? item.hostCommand.icon : resolveIcon(item.icon)}
                  disabled={isDisabled(item)}
                  onClick={() => {
                    void invokeItem(item);
                  }}
                >
                  {item.label}
                </MenuItem>
              ))}
            </MenuList>
          </FluentProvider>
        </MenuPopover>
      </Menu>
    );
  };

  // The divider between inline buttons and the overflow trigger only appears
  // when BOTH sides have content — otherwise it's visual noise.
  const showDivider = inlineItems.length > 0 && overflowItems.length > 0;

  return (
    <div className={styles.wrapper}>
      <div className={mergeClasses(styles.root, className)} role="toolbar" aria-label="Grid actions">
        {inlineItems.map(item => renderInlineButton(item))}
        {showDivider ? <Divider vertical className={styles.divider} /> : null}
        {renderOverflowMenu()}
      </div>

      {/* ── Command failure banner (D-16, #2823): under the toolbar, dismissible ─────────────── */}
      {commandError && (
        <MessageBar intent="error" role="alert" className={styles.errorBar} data-testid="commandbar-error">
          <MessageBarBody>{commandError}</MessageBarBody>
          <MessageBarActions
            containerAction={
              <Button
                appearance="transparent"
                size="small"
                aria-label="Dismiss"
                icon={<Dismiss16Regular />}
                onClick={() => setCommandError(null)}
              />
            }
          />
        </MessageBar>
      )}

      {/* ── Bulk-delete confirmation Dialog ─────────────────────────────── */}
      <Dialog
        open={deleteDialogOpen}
        onOpenChange={(_ev, data) => {
          // Disallow dismissing the dialog mid-delete (would orphan the spinner).
          if (isDeleting) return;
          setDeleteDialogOpen(data.open);
        }}
        modalType="modal"
      >
        {/*
         * NFR-03: re-wrap portal surface in FluentProvider so dark mode resolves.
         * `applyStylesToPortals` on the OUTER provider already handles the common
         * case, but we belt-and-suspenders this surface because the Dialog is the
         * most user-visible popover in the framework.
         */}
        <DialogSurface>
          <FluentProvider applyStylesToPortals theme={theme}>
            <DialogBody>
              <DialogTitle>
                Delete {selectedIds.length} record{selectedIds.length === 1 ? '' : 's'}?
              </DialogTitle>
              <DialogContent>
                {isDeleting ? (
                  <div className={styles.dialogStatus}>
                    <Spinner size="tiny" />
                    <Text>
                      Deleting {selectedIds.length} record{selectedIds.length === 1 ? '' : 's'}…
                    </Text>
                  </div>
                ) : (
                  <Text>
                    {selectedIds.length > BULK_PROGRESS_THRESHOLD
                      ? `You are about to delete ${selectedIds.length} ${entityName} records. ` +
                        'This action cannot be undone.'
                      : `Are you sure you want to delete the selected ${entityName} record${selectedIds.length === 1 ? '' : 's'}? ` +
                        'This action cannot be undone.'}
                  </Text>
                )}
              </DialogContent>
              <DialogActions>
                <Button appearance="secondary" disabled={isDeleting} onClick={() => setDeleteDialogOpen(false)}>
                  Cancel
                </Button>
                <Button
                  appearance="primary"
                  disabled={isDeleting}
                  onClick={() => {
                    void performBulkDelete();
                  }}
                >
                  {isDeleting ? 'Deleting…' : 'Delete'}
                </Button>
              </DialogActions>
            </DialogBody>
          </FluentProvider>
        </DialogSurface>
      </Dialog>
    </div>
  );
};

export default CommandBar;
