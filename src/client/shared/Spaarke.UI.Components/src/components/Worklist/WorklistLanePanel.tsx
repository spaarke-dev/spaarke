/**
 * WorklistLanePanel - one lane of the worklist: heading with its count and its start button, the lane's count filters, the
 * "Showing n of m" line, and one MatterCard per core record in the route's order.
 *
 * Task 169 (D-195, as amended by the owner 2026-11-30, ISS-013): each lane shows a subtitle under its title; the "Showing n of m" line,
 * the aggregate row and the card list sit behind a Show items / Hide items toggle. The list starts COLLAPSED on every load and the open
 * state is not remembered (component state only, nothing stored). The title, count, start button and count cards are always visible;
 * choosing a count card only filters (it no longer opens the list): only "Show items" opens it. A host that has no room for a list
 * (the Copilot widget, whose frame is sized from its content) passes `hideItemList`: no toggle and no list at all, cards only.
 *
 * Not exported from the barrel: it is part of `WorklistWidget`, like `IssueLine` is part of `MatterCard`.
 *
 * - The heading count and the count cards always describe the lane's FULL list; a filter only hides cards (HANDOFF section 1.4 L121).
 * - The start button walks the lane's visible (filtered) list (W-2).
 * - The aggregate row is passed in by the host; it is shown only at the top of the Do lane, outside both counts, and only while
 *   the Do lane has no filter on (W-11).
 *
 * Task: spaarke-ontology-platform-r1, task 059.
 */

import * as React from 'react';
import { Button, Caption1, CounterBadge, Link, Text, makeStyles, tokens } from '@fluentui/react-components';
import { ChevronDownRegular, ChevronRightRegular, PlayRegular } from '@fluentui/react-icons';
import { MetricCardRow } from '../WorkspaceShell/MetricCardRow';
import { MatterCard } from './MatterCard';
import { bucketLaneItems, buildLaneCountCards } from './laneCountFilters';
import type { LaneFilterKey } from './laneCountFilters';
import type { OpenItemEvent, WorklistCore, WorklistItem, WorklistLane } from './types';
import { hiddenItemsNote } from './worklistView';
import type { LaneView } from './worklistView';

export interface WorklistLanePanelProps {
  lane: WorklistLane;
  view: LaneView;
  /** Items finished today in this lane; undefined while that set is not available (no progress line then). */
  doneToday?: number;
  today: Date;
  onSelectKey: (key: LaneFilterKey) => void;
  onOpenItem: (event: OpenItemEvent) => void;
  onStart: () => void;
  /** The email aggregate row; rendered at the top of the lane when no filter is on. */
  aggregateRow?: React.ReactNode;
  /** Optional per-item seam, passed to each `MatterCard` (see `MatterCardProps.renderItem`); absent keeps every item a standard line. */
  renderItem?: (item: WorklistItem) => React.ReactNode;
  /** Optional per-item action seam, passed to each `MatterCard` (see `MatterCardProps.renderItemAction`); absent adds nothing to any row. */
  renderItemAction?: (item: WorklistItem, core: WorklistCore | null) => React.ReactNode;
  /** Optional content rendered directly under the lane header, before the cards and the list; absent renders nothing. */
  belowHeader?: React.ReactNode;
  /**
   * Cards only (ISS-013): renders no Show / Hide items toggle and no list region, so the lane is its header, the count cards and the
   * empty text. The start button still walks the visible (filtered) list. Default false: the Console shows the toggle and the list.
   */
  hideItemList?: boolean;
}

const LANE_COPY: Record<WorklistLane, { heading: string; subtitle: string; start: string; empty: string }> = {
  Decide: {
    heading: 'Decide',
    subtitle: 'Items that need your decision',
    start: 'Start review',
    empty: 'Nothing to decide.',
  },
  Do: {
    heading: 'Do',
    subtitle: 'Your work that is due soon or overdue',
    start: 'Work through these',
    empty: 'Nothing to do.',
  },
};

const useStyles = makeStyles({
  lane: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM },
  head: { display: 'flex', alignItems: 'center', columnGap: tokens.spacingHorizontalS, flexWrap: 'wrap' },
  titles: { display: 'flex', flexDirection: 'column' },
  toggle: { alignSelf: 'flex-start' },
  region: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM },
  spacer: { flexGrow: 1 },
  showing: { display: 'flex', alignItems: 'baseline', columnGap: tokens.spacingHorizontalS },
  muted: { color: tokens.colorNeutralForeground3 },
  list: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalS },
});

export const WorklistLanePanel: React.FC<WorklistLanePanelProps> = ({
  lane,
  view,
  doneToday,
  today,
  onSelectKey,
  onOpenItem,
  onStart,
  aggregateRow,
  renderItem,
  renderItemAction,
  belowHeader,
  hideItemList = false,
}) => {
  const styles = useStyles();
  // Collapsed on every mount and never stored (ISS-013): a reload, or the lane coming back, starts closed.
  const [open, setOpen] = React.useState(false);
  const subtitleId = React.useId();
  const regionId = React.useId();
  const copy = LANE_COPY[lane];
  const total = view.allItems.length;
  const shown = view.visibleIds.length;
  const filtered = view.filterKey !== 'all';
  const filterLabel = filtered
    ? (bucketLaneItems(view.allItems, lane).find(b => b.key === view.filterKey)?.label ?? '')
    : '';

  const cards = buildLaneCountCards({
    lane,
    items: view.allItems,
    selectedKey: view.filterKey,
    // A metric card only filters; it does not open the list (ISS-013). Only "Show items" opens it.
    onSelectKey,
    doneToday,
    today,
  });

  return (
    <section
      className={styles.lane}
      aria-label={`${copy.heading} lane`}
      aria-describedby={subtitleId}
      data-testid={`worklist-lane-${lane}`}
    >
      <div className={styles.head}>
        <div className={styles.titles}>
          <Text as="h2" size={500} weight="semibold">
            {copy.heading}
          </Text>
          <Caption1 id={subtitleId} className={styles.muted} data-testid={`lane-subtitle-${lane}`}>
            {copy.subtitle}
          </Caption1>
        </div>
        <CounterBadge
          count={total}
          showZero
          appearance="filled"
          color="informative"
          aria-label={`${total} ${lane} ${total === 1 ? 'item' : 'items'}`}
          data-testid={`lane-count-${lane}`}
        />
        <span className={styles.spacer} />
        <Button
          appearance="primary"
          icon={<PlayRegular />}
          disabled={shown === 0}
          onClick={onStart}
          data-testid={`lane-start-${lane}`}
        >
          {copy.start}
        </Button>
      </div>

      {belowHeader}

      {total > 0 && <MetricCardRow layout="wide" ariaLabel={`${copy.heading} filters`} cards={cards} />}

      {!hideItemList && (total > 0 || aggregateRow) && (
        <Button
          appearance="subtle"
          size="small"
          className={styles.toggle}
          icon={open ? <ChevronDownRegular /> : <ChevronRightRegular />}
          aria-expanded={open}
          aria-controls={regionId}
          onClick={() => setOpen(!open)}
          data-testid={`lane-toggle-${lane}`}
        >
          {open ? 'Hide items' : 'Show items'}
        </Button>
      )}

      {/* Kept mounted while collapsed (`hidden`): the view model and the start button's list never depend on the DOM.
          The flex class applies only while open: author `display: flex` would override the hidden attribute. */}
      {!hideItemList && (
        <div
          id={regionId}
          className={open ? styles.region : undefined}
          hidden={!open}
          data-testid={`lane-region-${lane}`}
        >
          {filtered && (
            <div className={styles.showing} role="status" data-testid={`lane-showing-${lane}`}>
              <Text size={200} className={styles.muted}>
                Showing {shown} of {total} - {filterLabel}.
              </Text>
              <Link as="button" onClick={() => onSelectKey('all')}>
                Show all
              </Link>
            </div>
          )}

          {aggregateRow && !filtered && <div data-testid="worklist-aggregate-row">{aggregateRow}</div>}

          <div className={styles.list}>
            {view.groups.map(g => (
              <MatterCard
                key={g.key}
                core={g.group.core}
                items={g.items}
                visibleList={view.visibleIds}
                onOpenItem={onOpenItem}
                note={hiddenItemsNote(g.hiddenCount, g.group.core?.typeLabel, g.group.core === null)}
                today={today}
                renderItem={renderItem}
                renderItemAction={renderItemAction}
              />
            ))}
          </div>
        </div>
      )}

      {total === 0 && (
        <Text className={styles.muted} data-testid={`lane-empty-${lane}`}>
          {/* The aggregate row is not a Do item, so a bare "Nothing to do." would contradict it. */}
          {lane === 'Do' && aggregateRow && !filtered ? 'No other items to do.' : copy.empty}
        </Text>
      )}
    </section>
  );
};

WorklistLanePanel.displayName = 'WorklistLanePanel';
