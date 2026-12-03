/**
 * PortalWorkspaceShell — the module-host workspace chassis BODY (task 011 §3–§5).
 *
 * The SpaarkeAi-style workspace foundation for the external Legal Service Portal:
 * a tab host (pinned non-closable "Quick Start" home + closable widget tabs via
 * `TabStrip`) over a pane layout (tab strip → active-tab body), with a persistent,
 * collapsible AI Assistant that docks LEFT or RIGHT. The branded portal header is
 * owned by `AppHeader` (App-level chrome); this component is the body beneath it.
 *
 * Ported (Xrm-free, token-only) from the owner-approved P0 prototype
 * (`.../2026-08-external-access-module-host/src/components/WorkspaceShell.tsx`),
 * adapted from the prototype's mock `me`/widget-registry to production props: a
 * `WidgetTab[]` + a `renderWidget(id)` seam that task 012 fills with the real
 * entitlement-gated widget registry. Named `PortalWorkspaceShell` to avoid
 * collision with the shared config-driven `WorkspaceShell` in `@spaarke/ui-components`
 * (a dashboard renderer, not a tabbed/docked chassis).
 *
 * §11: no shared-library tabbed+docked shell exists (the shared `WorkspaceShell` is
 * a config dashboard; SpaarkeAi's `WorkspacePane` is Xrm/ai-widgets-coupled and not
 * exported). This chassis is built from Fluent v9 primitives + the bespoke `TabStrip`
 * (its own §11 justification). Semantic tokens only — zero hardcoded hex (ADR-021).
 */
import * as React from 'react';
import { makeStyles, tokens, mergeClasses, Text, Button, Tooltip } from '@fluentui/react-components';
import {
  AddRegular,
  AppsAddInRegular,
  SparkleRegular,
  HomeRegular,
  PanelLeftRegular,
  PanelRightRegular,
  PanelLeftContractRegular,
  PanelRightContractRegular,
  PanelLeftExpandRegular,
  PanelRightExpandRegular,
} from '@fluentui/react-icons';
import { EmptyState } from '@spaarke/ui-components/components/EmptyState';
import { TabStrip, type TabItem } from './TabStrip';
import { QUICK_START_TAB, type WidgetTab } from './useWorkspaceTabs';
import { PHONE_MEDIA } from '../phoneLayout';

// At phone width (task 048, FR-32) the shell is one column: the tab bar, then the tab body; the collapsed assistant is a
// bar across the full width, and the open assistant takes the whole body (the workspace comes back when it collapses).
const useStyles = makeStyles({
  bodyRow: {
    display: 'flex',
    flexGrow: 1,
    minHeight: 0,
    minWidth: 0,
    [PHONE_MEDIA]: { flexDirection: 'column' },
  },
  main: { display: 'flex', flexDirection: 'column', flexGrow: 1, minWidth: 0, minHeight: 0 },
  mainBehindAssistant: { [PHONE_MEDIA]: { display: 'none' } },
  tabBar: {
    display: 'flex',
    alignItems: 'flex-end',
    justifyContent: 'space-between',
    gap: tokens.spacingHorizontalM,
    paddingLeft: tokens.spacingHorizontalXL,
    paddingRight: tokens.spacingHorizontalXL,
    borderBottomWidth: tokens.strokeWidthThin,
    borderBottomStyle: 'solid',
    borderBottomColor: tokens.colorNeutralStroke2,
    flexWrap: 'wrap',
    [PHONE_MEDIA]: { paddingLeft: tokens.spacingHorizontalM, paddingRight: tokens.spacingHorizontalM },
  },
  tabActions: {
    display: 'flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalXS,
    flexShrink: 0,
    paddingBottom: tokens.spacingVerticalS,
  },
  widgetBody: {
    flexGrow: 1,
    minWidth: 0,
    minHeight: 0,
    overflowY: 'auto',
    paddingTop: tokens.spacingVerticalL,
    paddingBottom: tokens.spacingVerticalXXL,
    paddingLeft: tokens.spacingHorizontalXL,
    paddingRight: tokens.spacingHorizontalXL,
    [PHONE_MEDIA]: { paddingLeft: tokens.spacingHorizontalM, paddingRight: tokens.spacingHorizontalM },
  },
  // The shared EmptyState leaves the icon's colour to its caller (R4 task 024, FR-17); the band keeps its old height.
  empty: { minHeight: '300px' },
  emptyIcon: { color: tokens.colorNeutralForeground3 },
  // ── Assistant dock (left OR right) ─────────────────────────────────────────
  dock: {
    width: '400px',
    flexShrink: 0,
    display: 'flex',
    flexDirection: 'column',
    minHeight: 0,
    backgroundColor: tokens.colorNeutralBackground1,
    [PHONE_MEDIA]: { width: '100%', flexGrow: 1, flexShrink: 1 },
  },
  dockRight: {
    borderLeftWidth: tokens.strokeWidthThin,
    borderLeftStyle: 'solid',
    borderLeftColor: tokens.colorNeutralStroke2,
    [PHONE_MEDIA]: { borderLeftWidth: 0 },
  },
  dockLeft: {
    borderRightWidth: tokens.strokeWidthThin,
    borderRightStyle: 'solid',
    borderRightColor: tokens.colorNeutralStroke2,
    [PHONE_MEDIA]: { borderRightWidth: 0 },
  },
  // Left or right means nothing in one column.
  moveDock: { [PHONE_MEDIA]: { display: 'none' } },
  dockHead: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: tokens.spacingHorizontalS,
    paddingLeft: tokens.spacingHorizontalL,
    paddingRight: tokens.spacingHorizontalS,
    paddingTop: tokens.spacingVerticalS,
    paddingBottom: tokens.spacingVerticalS,
    borderBottomWidth: tokens.strokeWidthThin,
    borderBottomStyle: 'solid',
    borderBottomColor: tokens.colorNeutralStroke2,
    backgroundColor: tokens.colorNeutralBackground2,
  },
  dockTitle: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalXS },
  dockActions: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalXXS },
  dockBody: {
    flexGrow: 1,
    minHeight: 0,
    display: 'flex',
    flexDirection: 'column',
    paddingLeft: tokens.spacingHorizontalL,
    paddingRight: tokens.spacingHorizontalL,
    paddingBottom: tokens.spacingVerticalL,
    paddingTop: tokens.spacingVerticalM,
  },
  dockRail: {
    width: '44px',
    flexShrink: 0,
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    paddingTop: tokens.spacingVerticalM,
    gap: tokens.spacingVerticalS,
    backgroundColor: tokens.colorNeutralBackground2,
    [PHONE_MEDIA]: {
      width: '100%',
      flexDirection: 'row',
      paddingTop: 0,
      paddingLeft: tokens.spacingHorizontalM,
      paddingRight: tokens.spacingHorizontalM,
      gap: tokens.spacingHorizontalS,
    },
  },
  railRight: {
    borderLeftWidth: tokens.strokeWidthThin,
    borderLeftStyle: 'solid',
    borderLeftColor: tokens.colorNeutralStroke2,
    [PHONE_MEDIA]: {
      borderLeftWidth: 0,
      borderTopWidth: tokens.strokeWidthThin,
      borderTopStyle: 'solid',
      borderTopColor: tokens.colorNeutralStroke2,
    },
  },
  railLeft: {
    borderRightWidth: tokens.strokeWidthThin,
    borderRightStyle: 'solid',
    borderRightColor: tokens.colorNeutralStroke2,
    [PHONE_MEDIA]: {
      borderRightWidth: 0,
      borderBottomWidth: tokens.strokeWidthThin,
      borderBottomStyle: 'solid',
      borderBottomColor: tokens.colorNeutralStroke2,
    },
  },
});

export interface PortalWorkspaceShellProps {
  /** Closable widget tabs (the pinned Quick Start home is added internally). */
  widgetTabs: WidgetTab[];
  /** Active tab id — `QUICK_START_TAB` or a widget id. */
  activeTabId: string;
  onSelectTab: (id: string) => void;
  onCloseTab: (id: string) => void;
  /** Invoked by the "Add widget" affordance (task 012 opens the widget library). */
  onAddWidget: () => void;
  /**
   * Quick Start home node — rendered in the body when the pinned Quick Start tab is active. Omit it and there is NO Quick
   * Start tab (partners, owner 2026-11-17): the widget tabs stand alone and the first one shows when none is active.
   */
  quickStart?: React.ReactNode;
  /** Assistant pane body — omit when the persona has no assistant (FR-26 gating). */
  assistant?: React.ReactNode;
  /** Render the active widget's body (task 012 supplies real widgets). */
  renderWidget?: (widgetId: string) => React.ReactNode;
  assistantCollapsed: boolean;
  onToggleAssistant: () => void;
  /** Assistant dock placement — left OR right. */
  assistantDock: 'left' | 'right';
  /** Move the assistant dock to the other side. */
  onMoveAssistant: () => void;
}

export const PortalWorkspaceShell: React.FC<PortalWorkspaceShellProps> = ({
  widgetTabs,
  activeTabId,
  onSelectTab,
  onCloseTab,
  onAddWidget,
  quickStart,
  assistant,
  renderWidget,
  assistantCollapsed,
  onToggleAssistant,
  assistantDock,
  onMoveAssistant,
}) => {
  const s = useStyles();

  // With a Quick Start home, fall back to it when no valid widget tab is active; without one (partners), fall back to the
  // first widget tab, or to nothing (the empty state) when no widget tab is open.
  const hasQuickStart = quickStart != null;
  const active: string | null = widgetTabs.some(t => t.id === activeTabId)
    ? activeTabId
    : hasQuickStart
      ? QUICK_START_TAB
      : (widgetTabs[0]?.id ?? null);
  const isQuickStart = hasQuickStart && active === QUICK_START_TAB;

  // Pinned Quick Start (home) tab first, when there is one, + the open widget tabs (closable).
  const tabs: TabItem[] = [
    ...(hasQuickStart ? [{ id: QUICK_START_TAB, title: 'Quick Start', icon: HomeRegular, closable: false }] : []),
    ...widgetTabs.map(w => ({ id: w.id, title: w.title, icon: w.icon, closable: true })),
  ];

  // Assistant dock (expanded) node — side-aware border.
  const dockNode =
    assistant && !assistantCollapsed ? (
      <aside
        className={mergeClasses(s.dock, assistantDock === 'left' ? s.dockLeft : s.dockRight)}
        aria-label="AI Assistant"
      >
        <div className={s.dockHead}>
          <span className={s.dockTitle}>
            <SparkleRegular aria-hidden="true" />
            <Text weight="semibold">Ask Legal</Text>
          </span>
          <div className={s.dockActions}>
            <Tooltip
              content={assistantDock === 'left' ? 'Move assistant to the right' : 'Move assistant to the left'}
              relationship="label"
            >
              <Button
                className={s.moveDock}
                appearance="subtle"
                size="small"
                icon={assistantDock === 'left' ? <PanelRightRegular /> : <PanelLeftRegular />}
                aria-label={assistantDock === 'left' ? 'Move assistant to the right' : 'Move assistant to the left'}
                onClick={onMoveAssistant}
              />
            </Tooltip>
            <Tooltip content="Collapse assistant" relationship="label">
              <Button
                appearance="subtle"
                size="small"
                icon={assistantDock === 'left' ? <PanelLeftContractRegular /> : <PanelRightContractRegular />}
                aria-label="Collapse assistant"
                onClick={onToggleAssistant}
              />
            </Tooltip>
          </div>
        </div>
        <div className={s.dockBody}>{assistant}</div>
      </aside>
    ) : null;

  // Collapsed rail node — side-aware border + expand affordance.
  const railNode =
    assistant && assistantCollapsed ? (
      <div className={mergeClasses(s.dockRail, assistantDock === 'left' ? s.railLeft : s.railRight)}>
        <Tooltip content="Open assistant" relationship="label">
          <Button
            appearance="subtle"
            icon={assistantDock === 'left' ? <PanelLeftExpandRegular /> : <PanelRightExpandRegular />}
            aria-label="Open assistant"
            onClick={onToggleAssistant}
          />
        </Tooltip>
        <SparkleRegular aria-hidden="true" />
      </div>
    ) : null;

  const activeWidgetBody = !isQuickStart && active !== null ? renderWidget?.(active) : null;

  return (
    <div className={s.bodyRow}>
      {/* Assistant docked LEFT (expanded or collapsed rail). */}
      {assistantDock === 'left' && (dockNode ?? railNode)}

      <main className={mergeClasses(s.main, dockNode !== null && s.mainBehindAssistant)}>
        <div className={s.tabBar}>
          <TabStrip tabs={tabs} activeId={active} onSelect={onSelectTab} onClose={onCloseTab} />
          <div className={s.tabActions}>
            <Button appearance="primary" icon={<AddRegular />} onClick={onAddWidget}>
              Add widget
            </Button>
          </div>
        </div>

        <div className={s.widgetBody}>
          {isQuickStart ? (
            quickStart
          ) : activeWidgetBody ? (
            activeWidgetBody
          ) : (
            <EmptyState
              className={s.empty}
              icon={<AppsAddInRegular className={s.emptyIcon} />}
              heading="Nothing to show here"
              headingAs="h3"
              description={
                hasQuickStart ? 'Add a widget, or head back to Quick Start.' : 'Add a widget to get started.'
              }
              footer={
                <Button appearance="primary" icon={<AddRegular />} onClick={onAddWidget}>
                  Add widget
                </Button>
              }
            />
          )}
        </div>
      </main>

      {/* Assistant docked RIGHT (expanded or collapsed rail). */}
      {assistantDock === 'right' && (dockNode ?? railNode)}
    </div>
  );
};

export default PortalWorkspaceShell;
