/**
 * RecordDecisionsPanel - one record's open Decide items, decided in the shared DecisionWizard without leaving the record
 * (spaarke-intake-pipeline-r1 task 018, FR-11; owner 2026-11-30: "decide in the same context without navigating to Console").
 *
 * What it does: reads the worklist (the ONE read of Signals; a browser cannot read `sprk_signal`, D-15), keeps the open Decide items whose
 * core record is THIS record, lists them, and opens the wizard (`embedded`) on the one the person picks. A recorded decision reloads the list.
 *
 * What it does not do: it knows nothing about any table or any kind of item. Whether an item needs a claim is the SERVER's answer in the
 * wizard's plan (`prerequisites`, task 025), and the claim itself is the wizard service's `claim`; this panel wires no claim and detects
 * no kind of item. The same panel on another table's form works unchanged. It has no envelope (no `SprkModal`, no `Dialog`): the host's
 * frame is the modal and its title is the only header (ADR-050), and it reads no route, token or `Xrm` (ADR-012): the worklist reader and
 * the wizard service are injected, so a later in-app host mounts the same component.
 *
 * Which forms: `itemsOfRecord` matches a group's CORE record only (the item's core, as the worklist groups it), so this panel suits forms of
 * core tables (a service request, a matter, a project, ...). On a child-table form (an invoice, an event) it shows "No open decisions on
 * this record" even when items concern that record. Read this before adding the button to a non-core form.
 *
 * Header: the wizard opens `embedded` with its own title bar hidden (`hideTitle`; the host's frame carries the title, ADR-050). A content-level
 * row stands in its place: "Back to decisions" (the wizard's own close, so unrecorded choices go through its discard check) and the item's
 * headline, handed over by the wizard (`contentHeader`), the same text its title bar would show.
 *
 * Items: each is built from the rows the list read already returned, with the Worklist's own `buildWizardItem`, and held for as long as
 * the wizard is open, so the list reloading behind a recorded decision never changes what the wizard is browsing (it offers "Next open
 * item" from the snapshot it was opened with). Items billed through Invoice Review (D-207) are never decided here: the wizard does not
 * offer them (see `buildWizardItem`), so they are not listed.
 *
 * Waiting (owner 2026-12-11): the server lists an item another person holds, or one the caller cannot claim, under the route's `waiting`
 * instead of the Decide lane. This record's waiting items are shown read-only below the list ("Claimed by ..."), never as a decision to
 * open, so the record never reads "No open decisions" while one is pending. The panel still detects no kind of item: it shows what the
 * server put in `waiting`, with its claim.
 *
 * Fluent v9 tokens only (ADR-021). No React 18-only API (shared with React 16/17 hosts); not exported from the PCF-safe barrel.
 */

import * as React from 'react';
import {
  Body1,
  Button,
  Caption1,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  Spinner,
  Subtitle2,
  Text,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { ArrowLeftRegular } from '@fluentui/react-icons';
import { thinScrollbarStyle } from '../../theme/scrollbar';
import { cleanGuid } from '../../utils/guid';
import { DecisionWizard } from '../DecisionWizard/DecisionWizard';
import type { DecisionContentHeaderContext } from '../DecisionWizard/DecisionItemWizard';
import { closesSignal } from '../DecisionWizard/decisionRecording';
import type {
  DecisionCommitResult,
  DecisionLookupSearch,
  DecisionOpenLookup,
  DecisionOpenRecord,
  DecisionWizardItem,
  DecisionWizardService,
} from '../DecisionWizard/decisionWizardTypes';
import { composeIssueLine } from '../Worklist/composeIssueLine';
import { hasInvoiceReview } from '../Worklist/types';
import type { WorklistData, WorklistGroupData, WorklistRouteItem, WorklistService } from '../Worklist/worklistService';
import { buildWizardItem } from '../Worklist/worklistWizardItem';

/** The record whose decisions are shown: its table's logical name and its id (braces and case are normalised here). */
export interface RecordDecisionsRecord {
  recordType: string;
  recordId: string;
}

export interface RecordDecisionsPanelProps {
  record: RecordDecisionsRecord;
  /** The worklist reader (`WorklistService.read`); only the lanes read is made. */
  worklist: Pick<WorklistService, 'read'>;
  /** The wizard's service: plan, suppression, commit and (when the host has the route) `claim`. */
  service: DecisionWizardService;
  /** Searches for Lookup / Person fields in the wizard. Absent: those fields say they cannot be searched. */
  lookup?: DecisionLookupSearch;
  /** The host's side-pane lookup for Person / Lookup fields. Absent: the inline type-ahead over `lookup`. */
  openLookup?: DecisionOpenLookup;
  /** The host's open-record-in-a-modal. Absent: the subject is plain text. */
  openRecord?: DecisionOpenRecord;
  /** The `--sprk-ui-scale` factor the host passes to `scaleTheme`. */
  uiScale?: number;
  /** "Now" for ages; tests inject a fixed date. */
  today?: Date;
}

/** One listed item and the group it came from (the group gives the wizard its core record and sibling items). */
interface ListedItem {
  item: WorklistRouteItem;
  group: WorklistGroupData;
}

/**
 * The open Decide items whose core record is this record, in the route's order. A "Not filed" group (no core), another record's group,
 * a Do-lane row and a billing item (decided only in Invoice Review) are never included.
 */
export function itemsOfRecord(data: WorklistData, record: RecordDecisionsRecord): ListedItem[] {
  return decideItemsOfRecord(data.Decide, record);
}

/**
 * Owner 2026-12-11: this record's open Decide items the caller cannot act on now (the route's `waiting`: someone else holds the claim,
 * or the caller cannot claim it), by the same rules as {@link itemsOfRecord}. Shown read-only, never opened.
 */
export function waitingOfRecord(data: WorklistData, record: RecordDecisionsRecord): ListedItem[] {
  return decideItemsOfRecord(data.waiting ?? [], record);
}

/** The read-only line under a waiting item: who holds it, or that it waits for a claim. */
export function waitingLine(item: WorklistRouteItem): string {
  const claim = item.claim;
  if (claim?.state === 'other')
    return claim.claimedByName ? `Claimed by ${claim.claimedByName}` : 'Claimed by someone else';
  return 'Waiting for the owning team to claim it';
}

function decideItemsOfRecord(groups: readonly WorklistGroupData[], record: RecordDecisionsRecord): ListedItem[] {
  const type = record.recordType.trim().toLowerCase();
  const id = cleanGuid(record.recordId);
  if (!type || !id) return [];
  const listed: ListedItem[] = [];
  for (const group of groups) {
    if (!group.core) continue;
    if (group.core.recordType.trim().toLowerCase() !== type || cleanGuid(group.core.recordId) !== id) continue;
    for (const item of group.items) {
      if (item.lane !== 'Decide' || hasInvoiceReview(item)) continue;
      listed.push({ item, group });
    }
  }
  return listed;
}

type ListState =
  | { status: 'loading' }
  | { status: 'error' }
  | { status: 'ready'; items: ListedItem[]; waiting: ListedItem[] };

/** What the wizard was opened with: held for as long as it is open (see the file comment). */
interface Opened {
  startItemId: string;
  itemIds: string[];
  items: ReadonlyMap<string, DecisionWizardItem>;
}

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    height: '100%',
    minHeight: 0,
    boxSizing: 'border-box',
    backgroundColor: tokens.colorNeutralBackground1,
    color: tokens.colorNeutralForeground1,
  },
  listView: {
    display: 'flex',
    flexDirection: 'column',
    flex: '1 1 auto',
    minHeight: 0,
    padding: tokens.spacingVerticalL,
    rowGap: tokens.spacingVerticalM,
    boxSizing: 'border-box',
  },
  centered: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    flex: '1 1 auto',
    minHeight: 0,
  },
  list: {
    listStyleType: 'none',
    margin: 0,
    padding: 0,
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalS,
    overflowY: 'auto',
    minHeight: 0,
    ...thinScrollbarStyle,
  },
  row: {
    // A row is one button: the whole line is the target.
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'flex-start',
    justifyContent: 'center',
    width: '100%',
    textAlign: 'left',
    rowGap: tokens.spacingVerticalXXS,
    paddingTop: tokens.spacingVerticalS,
    paddingBottom: tokens.spacingVerticalS,
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
    height: 'auto',
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
  },
  rowDetail: { color: tokens.colorNeutralForeground3 },
  // A waiting item: the row's frame without the button (nothing to open).
  waitingRow: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalXXS,
    paddingTop: tokens.spacingVerticalS,
    paddingBottom: tokens.spacingVerticalS,
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
  },
  wizardHost: { flex: '1 1 auto', minHeight: 0, display: 'flex', flexDirection: 'column' },
  // The way back and the item's headline: the content-level row that stands where the wizard's own title bar was (hidden under the platform frame).
  backRow: {
    display: 'flex',
    alignItems: 'center',
    columnGap: tokens.spacingHorizontalM,
    paddingBlock: tokens.spacingVerticalS,
    paddingInline: tokens.spacingHorizontalL,
    borderBottom: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    flexShrink: 0,
  },
  backTitle: {
    flex: '1 1 auto',
    minWidth: 0,
    margin: 0,
    color: tokens.colorNeutralForeground1,
    fontWeight: tokens.fontWeightSemibold,
    fontSize: tokens.fontSizeBase400,
    lineHeight: tokens.lineHeightBase400,
    whiteSpace: 'nowrap',
    overflow: 'hidden',
    textOverflow: 'ellipsis',
  },
});

const LOAD_FAILED = 'The decisions on this record could not be loaded.';

export const RecordDecisionsPanel: React.FC<RecordDecisionsPanelProps> = ({
  record,
  worklist,
  service,
  lookup,
  openLookup,
  openRecord,
  uiScale,
  today: todayProp,
}) => {
  const styles = useStyles();
  const today = React.useMemo(() => todayProp ?? new Date(), [todayProp]);
  const [state, setState] = React.useState<ListState>({ status: 'loading' });
  const [opened, setOpened] = React.useState<Opened | null>(null);

  // The newest request wins: a slower, older read never replaces a newer list. Unmounted: nothing is set.
  const readSeq = React.useRef(0);
  const mounted = React.useRef(true);
  React.useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  // The reader is held in a ref and the record by its two strings, so a host that rebuilds either object on each render never
  // re-reads the list (and never resets it to the spinner) behind the person.
  const worklistRef = React.useRef(worklist);
  worklistRef.current = worklist;
  const { recordType, recordId } = record;

  const load = React.useCallback(
    (showLoading: boolean): void => {
      readSeq.current += 1;
      const mine = readSeq.current;
      if (showLoading) setState({ status: 'loading' });
      worklistRef.current.read('lanes').then(
        data => {
          if (mounted.current && mine === readSeq.current)
            setState({
              status: 'ready',
              items: itemsOfRecord(data, { recordType, recordId }),
              waiting: waitingOfRecord(data, { recordType, recordId }),
            });
        },
        () => {
          // A fixed sentence: the read's own message is never shown. A quiet re-read (after a decision) that fails keeps the list
          // the person already has rather than replacing it with an error.
          if (mounted.current && mine === readSeq.current)
            setState(prev => (!showLoading && prev.status === 'ready' ? prev : { status: 'error' }));
        }
      );
    },
    [recordType, recordId]
  );

  React.useEffect(() => {
    load(true);
  }, [load]);

  // Focus: the keyboard user stays oriented across list -> wizard -> list. Opening moves focus into the wizard host (unless it is
  // already inside); closing returns it to the row that was opened, else the list heading, else the list view.
  const wizardHostRef = React.useRef<HTMLDivElement | null>(null);
  const listViewRef = React.useRef<HTMLDivElement | null>(null);
  const headingRef = React.useRef<HTMLDivElement | null>(null);
  const rowRefs = React.useRef(new Map<string, HTMLElement>());
  const returnFocusTo = React.useRef<string | null>(null);
  const isOpen = opened !== null;
  React.useEffect(() => {
    if (isOpen) {
      const host = wizardHostRef.current;
      if (host && !host.contains(document.activeElement)) host.focus();
      return;
    }
    if (returnFocusTo.current === null) return;
    const target = rowRefs.current.get(returnFocusTo.current) ?? headingRef.current ?? listViewRef.current;
    if (!target) return; // the list is still loading: try again when it has rendered
    returnFocusTo.current = null;
    target.focus();
  }, [isOpen, state]);

  const open = React.useCallback(
    (startItemId: string): void => {
      if (state.status !== 'ready') return;
      const items = new Map<string, DecisionWizardItem>();
      for (const { item, group } of state.items)
        items.set(item.signalId, buildWizardItem({ item, group, set: 'lanes', today }));
      returnFocusTo.current = startItemId;
      setOpened({ startItemId, itemIds: state.items.map(l => l.item.signalId), items });
    },
    [state, today]
  );

  const loadItem = React.useCallback(
    async (signalId: string): Promise<DecisionWizardItem> => {
      const found = opened?.items.get(signalId);
      if (!found) throw new Error('This item could not be read.');
      return found;
    },
    [opened]
  );

  const close = React.useCallback(() => setOpened(null), []);
  // A recorded decision: drop what the route says it closed from the list at once (so a failed or slow re-read never leaves a decided
  // item listed), then read the list again behind the wizard (no spinner; the wizard keeps its snapshot).
  const onRecorded = React.useCallback(
    (event: { signalId: string; alsoResolved: readonly string[]; result: DecisionCommitResult }) => {
      const closed = new Set<string>(event.alsoResolved);
      if (closesSignal(event.result, event.signalId)) closed.add(event.signalId);
      if (closed.size > 0)
        setState(prev =>
          prev.status === 'ready' ? { ...prev, items: prev.items.filter(l => !closed.has(l.item.signalId)) } : prev
        );
      load(false);
    },
    [load]
  );
  // The row above the wizard: Back to decisions (the wizard's own close, so unrecorded choices go through its discard check) and the
  // headline, the very text the wizard's title bar would show (the shell's title, handed over; never composed again here).
  const renderBackRow = ({ title, requestClose }: DecisionContentHeaderContext): React.ReactNode => (
    <div className={styles.backRow} data-testid="record-decisions-back-row">
      <Button appearance="subtle" icon={<ArrowLeftRegular />} onClick={requestClose}>
        Back to decisions
      </Button>
      <Text as="h1" className={styles.backTitle} title={title}>
        {title}
      </Text>
    </div>
  );

  if (opened) {
    return (
      <div className={styles.root}>
        <div className={styles.wizardHost} ref={wizardHostRef} tabIndex={-1} data-testid="record-decisions-wizard">
          <DecisionWizard
            itemIds={opened.itemIds}
            startItemId={opened.startItemId}
            service={service}
            loadItem={loadItem}
            lookup={lookup}
            openLookup={openLookup}
            openRecord={openRecord}
            onClose={close}
            onRecorded={onRecorded}
            uiScale={uiScale}
            today={today}
            embedded
            hideTitle
            contentHeader={renderBackRow}
          />
        </div>
      </div>
    );
  }

  return (
    <div className={styles.root}>
      <div className={styles.listView} ref={listViewRef} tabIndex={-1}>
        {state.status === 'loading' && (
          <div className={styles.centered}>
            <Spinner label="Loading decisions" />
          </div>
        )}
        {state.status === 'error' && (
          <MessageBar intent="error" role="alert">
            <MessageBarBody>{LOAD_FAILED}</MessageBarBody>
            <MessageBarActions>
              <Button onClick={() => load(true)}>Try again</Button>
            </MessageBarActions>
          </MessageBar>
        )}
        {state.status === 'ready' && state.items.length === 0 && state.waiting.length === 0 && (
          <div className={styles.centered}>
            <Body1 data-testid="no-open-decisions">No open decisions on this record</Body1>
          </div>
        )}
        {state.status === 'ready' && state.items.length > 0 && (
          <>
            <div ref={headingRef} tabIndex={-1}>
              <Subtitle2 data-testid="open-decisions-count">
                {state.items.length === 1 ? '1 open decision' : `${state.items.length} open decisions`}
              </Subtitle2>
            </div>
            <ul className={styles.list} aria-label="Open decisions">
              {state.items.map(({ item }) => {
                const line = composeIssueLine(item, today);
                const detail = [line.ruleShortName, line.timing.text].filter(Boolean).join(' · ');
                return (
                  <li key={item.signalId}>
                    <Button
                      appearance="subtle"
                      className={styles.row}
                      ref={(el: HTMLElement | null) => {
                        if (el) rowRefs.current.set(item.signalId, el);
                        else rowRefs.current.delete(item.signalId);
                      }}
                      onClick={() => open(item.signalId)}
                    >
                      <Body1>{line.headline}</Body1>
                      {detail && <Caption1 className={styles.rowDetail}>{detail}</Caption1>}
                    </Button>
                  </li>
                );
              })}
            </ul>
          </>
        )}
        {state.status === 'ready' && state.waiting.length > 0 && (
          // Read-only: someone else's item, or one the caller cannot claim. Listed so the record never reads "no decisions" while
          // one is pending, and never opened from here.
          <>
            <Subtitle2 data-testid="waiting-decisions-heading">
              {state.waiting.length === 1
                ? '1 decision waiting on someone else'
                : `${state.waiting.length} decisions waiting on someone else`}
            </Subtitle2>
            <ul className={styles.list} aria-label="Decisions waiting on someone else">
              {state.waiting.map(({ item }) => (
                <li key={item.signalId} className={styles.waitingRow} data-testid="waiting-decision">
                  <Body1>{composeIssueLine(item, today).headline}</Body1>
                  <Caption1 className={styles.rowDetail}>{waitingLine(item)}</Caption1>
                </li>
              ))}
            </ul>
          </>
        )}
      </div>
    </div>
  );
};

RecordDecisionsPanel.displayName = 'RecordDecisionsPanel';
