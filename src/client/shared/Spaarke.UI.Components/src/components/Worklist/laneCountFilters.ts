/**
 * laneCountFilters — the per-lane count filters of the worklist, as data for the EXISTING
 * `WorkspaceShell/MetricCardRow` + `WorkspaceShell/MetricCard` (D-24; never `StatTiles`, never a new card component).
 *
 * A lane's cards split the lane BY WORK TYPE so the counts add up (W-8): every item has exactly one work type, so the
 * type cards sum to the lane total. An item whose work type is missing or does not belong to its lane is counted in a
 * trailing "Other" card instead of being dropped, so the sum holds on bad data too (Missing-never-blank).
 *
 * The Decide lane also has an "Invoice decisions" card right after All (task 175, D-207): the billing items (those with
 * `invoiceReview`), which are decided in the Invoice Review page, not by work type. The work-type cards and Other EXCLUDE them,
 * so the non-All cards still partition the lane. Like Other it is shown only while it holds an item. The Do lane is unchanged.
 *
 * Task 019: the Decide lane also has a "Review intake requests" card (work type `reviewIntake`: intake approval and triage items),
 * right after Invoice decisions and, like it, shown only while it holds an item, so a lane with no intake item has exactly the cards it
 * had. Its items leave Other; the non-All cards still partition the lane. In the Do lane the work type is not one of its types (Other).
 *
 * The cards are LENSES ON MEMBERSHIP, not queues (FR-34): choosing one narrows the list the host already shows
 * (`filterLaneItems`); it never opens another list. Choosing the selected card again returns to All. A type whose count
 * falls to 0 is disabled by the card, and a selection that points at it resolves back to All (`resolveLaneFilterKey`),
 * so a user can never be left on an empty lens.
 *
 * Pure: no React state, no fetching, no sorting, no membership. The host owns `selectedKey`.
 *
 * Task: spaarke-ontology-platform-r1, task 052.
 */

import { daysBetweenLocalMidnight, parseDueDate } from '../../utils/dateLocal';
import type { MetricCardConfig } from '../WorkspaceShell/types';
import { formatDueDay } from './composeIssueLine';
import { hasInvoiceReview } from './types';
import type { WorkType, WorklistItem, WorklistLane } from './types';

/**
 * `all` (the whole lane), `invoiceDecisions` (Decide only: billing items, which are decided in Invoice Review - D-207), a work
 * type, or `other` (items with no valid work type for the lane).
 */
export type LaneFilterKey = 'all' | 'invoiceDecisions' | 'other' | WorkType;

/** The work types of each lane and their labels, in display order (`sprk_policy.sprk_worktype`, task 007). */
export const LANE_WORK_TYPES: Readonly<Record<WorklistLane, ReadonlyArray<{ key: WorkType; label: string }>>> = {
  Decide: [
    { key: 'askOutsideCounsel', label: 'Ask outside counsel' },
    { key: 'approveOrRebudget', label: 'Approve or rebudget' },
    { key: 'chaseReply', label: 'Chase a reply' },
  ],
  Do: [
    { key: 'finishOrReschedule', label: 'Finish or reschedule' },
    { key: 'comingDue', label: 'Coming due' },
    { key: 'chaseResponse', label: 'Chase a response' },
  ],
};

/**
 * The Decide lane's intake card (task 019): a card of its own, shown only while it holds an item (like Invoice decisions), so that a
 * lane with no intake item is unchanged. Mirrored by `DecideLaneCategories.IntakeRequests` on the server (the shared parity corpus).
 */
export const INTAKE_WORK_TYPE: { key: WorkType; label: string } = {
  key: 'reviewIntake',
  label: 'Review intake requests',
};

/** One filter and the items it holds. */
export interface LaneCountBucket {
  key: LaneFilterKey;
  label: string;
  items: WorklistItem[];
}

function laneItems(items: readonly WorklistItem[], lane: WorklistLane): WorklistItem[] {
  return items.filter(i => i.lane === lane);
}

/**
 * The lane's filters: `all` first, then (Decide only) `invoiceDecisions` when something is in it, then one per work type of the
 * lane, then `other` only when something is in it. The non-`all` buckets partition the lane, so their counts sum to the `all` count.
 */
export function bucketLaneItems(items: readonly WorklistItem[], lane: WorklistLane): LaneCountBucket[] {
  const inLane = laneItems(items, lane);
  const types = LANE_WORK_TYPES[lane];
  const typeKeys = new Set<string>(types.map(t => t.key));
  const buckets: LaneCountBucket[] = [{ key: 'all', label: 'All', items: inLane }];
  // Billing items (D-207) leave the work-type cards and Other for their own card, in the Decide lane only.
  const billing = lane === 'Decide' ? inLane.filter(hasInvoiceReview) : [];
  const rest = lane === 'Decide' ? inLane.filter(i => !hasInvoiceReview(i)) : inLane;
  if (billing.length > 0) buckets.push({ key: 'invoiceDecisions', label: 'Invoice decisions', items: billing });
  // Intake items (Decide only) have their own card, while it holds an item; they leave Other.
  const intake = lane === 'Decide' ? rest.filter(i => i.workType === INTAKE_WORK_TYPE.key) : [];
  if (intake.length > 0) buckets.push({ key: INTAKE_WORK_TYPE.key, label: INTAKE_WORK_TYPE.label, items: intake });
  for (const t of types) {
    buckets.push({ key: t.key, label: t.label, items: rest.filter(i => i.workType === t.key) });
  }
  const other = rest.filter(
    i => !i.workType || (!typeKeys.has(i.workType) && !(lane === 'Decide' && i.workType === INTAKE_WORK_TYPE.key))
  );
  if (other.length > 0) buckets.push({ key: 'other', label: 'Other', items: other });
  return buckets;
}

/** The key in force: `key` when that filter still holds an item, else `all`. */
export function resolveLaneFilterKey(
  items: readonly WorklistItem[],
  lane: WorklistLane,
  key: LaneFilterKey
): LaneFilterKey {
  if (key === 'all') return 'all';
  const bucket = bucketLaneItems(items, lane).find(b => b.key === key);
  return bucket && bucket.items.length > 0 ? key : 'all';
}

/** The items the lane shows under a filter: a subset of the list the host already has, in the order it was given. */
export function filterLaneItems(
  items: readonly WorklistItem[],
  lane: WorklistLane,
  key: LaneFilterKey
): WorklistItem[] {
  const resolved = resolveLaneFilterKey(items, lane, key);
  const bucket = bucketLaneItems(items, lane).find(b => b.key === resolved);
  return bucket ? bucket.items : [];
}

/** How many of the items are past their due date (calendar days from the viewer's `today`). Items with no due date are not. */
function countPastDue(items: readonly WorklistItem[], today: Date): number {
  let pastDue = 0;
  for (const item of items) {
    const due = parseDueDate(item.dueDate);
    if (due && daysBetweenLocalMidnight(today, due) < 0) pastDue += 1;
  }
  return pastDue;
}

/**
 * The card's one-line note, as the approved prototype words it (HANDOFF @ ae1cc9f, W-7):
 *  - Decide: "2 overdue" when any item is past its due date, else "oldest 4 days" (calendar days since the oldest `raisedOn`).
 *  - Do, Coming due: "next due 2 Oct" (the earliest due date of the card's items that is today or later; "N past due" when every
 *    dated item is already past due, as such an item awaits the nightly re-evaluation; "next due —" when none carries a date).
 *  - Do, other cards: "3 past due", or no note.
 * An empty card has no note.
 */
function noteFor(bucket: LaneCountBucket, lane: WorklistLane, today: Date): string | undefined {
  if (bucket.items.length === 0) return undefined;
  if (lane === 'Decide') {
    const overdue = countPastDue(bucket.items, today);
    if (overdue > 0) return `${overdue} overdue`;
    let oldest: number | null = null;
    for (const item of bucket.items) {
      const raised = parseDueDate(item.raisedOn);
      if (!raised) continue;
      const days = Math.max(0, daysBetweenLocalMidnight(raised, today));
      if (oldest === null || days > oldest) oldest = days;
    }
    if (oldest === null) return undefined;
    if (oldest === 0) return 'oldest today';
    return oldest === 1 ? 'oldest 1 day' : `oldest ${oldest} days`;
  }
  if (bucket.key === 'comingDue') {
    // An item stays here until the nightly re-evaluation moves it, so one may already be past due: "next" is the earliest date
    // that is today or later, never a date that has gone (the row says "1d overdue"; the card must not say "next due" for it).
    let next: Date | null = null;
    let dated = 0;
    for (const item of bucket.items) {
      const due = parseDueDate(item.dueDate);
      if (!due) continue;
      dated += 1;
      if (daysBetweenLocalMidnight(today, due) >= 0 && (next === null || due.getTime() < next.getTime())) next = due;
    }
    if (next) return `next due ${formatDueDay(next)}`;
    if (dated === 0) return 'next due —';
    return `${countPastDue(bucket.items, today)} past due`;
  }
  const pastDue = countPastDue(bucket.items, today);
  return pastDue > 0 ? `${pastDue} past due` : undefined;
}

export interface BuildLaneCountCardsOptions {
  lane: WorklistLane;
  /** The lane's full list (items of the other lane are ignored). */
  items: readonly WorklistItem[];
  /** The host's current filter; resolved to `all` when that filter is empty. */
  selectedKey: LaneFilterKey;
  /** Called with the NEW filter: the chosen key, or `all` when the selected card is chosen again. */
  onSelectKey: (key: LaneFilterKey) => void;
  /**
   * Items finished today in this lane (they are no longer in `items`). When given, the All card shows
   * "n of m done today" with m = done + still open.
   */
  doneToday?: number;
  /** Viewer-local "today"; defaults to now. Injected by tests. */
  today?: Date;
}

/** `MetricCardConfig[]` for `<MetricCardRow layout="wide" cards={...} />`. */
export function buildLaneCountCards(options: BuildLaneCountCardsOptions): MetricCardConfig[] {
  const { lane, items, selectedKey, onSelectKey, doneToday, today = new Date() } = options;
  const buckets = bucketLaneItems(items, lane);
  const resolved = resolveLaneFilterKey(items, lane, selectedKey);
  return buckets.map(bucket => {
    const count = bucket.items.length;
    const note = noteFor(bucket, lane, today);
    const progress =
      bucket.key === 'all' && doneToday !== undefined ? { done: doneToday, total: doneToday + count } : undefined;
    const card: MetricCardConfig = {
      id: `${lane}-${bucket.key}`,
      label: bucket.label,
      // The card draws "n of m done today" as text beside the bar; the label says it too, or a screen reader never hears it.
      ariaLabel:
        `${bucket.label}, ${count} ${lane} ${count === 1 ? 'item' : 'items'}${note ? `, ${note}` : ''}` +
        (progress && progress.total > 0 ? `, ${progress.done} of ${progress.total} done today` : ''),
      value: count,
      selected: bucket.key === resolved,
      note,
      // `all` stays enabled so there is always a way back; a type with nothing in it is disabled.
      disableWhenEmpty: bucket.key !== 'all',
      onClick: () => onSelectKey(bucket.key === resolved && bucket.key !== 'all' ? 'all' : bucket.key),
    };
    if (progress) card.progress = progress;
    return card;
  });
}
