/**
 * The Decide lane in the widget (spaarkeai-mcp-bff-api-r1 task 031, FR-12, FR-05; EB-D-194, D-208).
 *
 * It reuses the Console's lane, not a copy: `WorklistLanePanel` (header, count, category cards, Start review),
 * `buildLaneView` (the cards' counts and the visible list) and `createWorklistService` (the read), the last over the MCP fetch shim
 * (`decideLaneFetch.ts`). The panel is not in the Worklist barrel, so it is imported by deep path (ADR-012).
 *
 * CARDS ONLY (ISS-013, owner decision 2026-11-30): the widget's frame is sized from its content, so a list of every row made the frame
 * as tall as the lane and the maximized wizard then filled all of it. The lane passes `hideItemList` to the panel: header, count, count
 * cards and Start review, with no Show / Hide items toggle and no rows. A card only filters; Start review walks the filtered view.
 *
 *  - Counts: the lane is read to the end before it is shown, so the heading count and the cards describe the whole lane, as the Console's
 *    do. "Done today" is the optional `doneToday` prop: the shell passes `closedToday.all` of `spaarke_show_decisions` (DEF-001, FR-13), the
 *    count the Console's closed-today set gives, and the All card then says "n of m done today". Absent (an older server, or a read that
 *    did not answer), the card carries no progress line, as the Console's does not.
 *  - A billing Work Item (its item carries `invoiceReview`) is decided only in Invoice Review (EB-D-194): it has no decide action, never
 *    raises `onOpenWizard`, and is left out of the wizard's browse set.
 *  - Start review walks the non-billing items of the view, whole lane across every page, with a "n of N" label and Previous / Next; each
 *    step raises `onOpenWizard` for that item (the Decision wizard, task 032, consumes it).
 *  - A view that holds ONLY billing items (the "Invoice decisions" card) has no wizard walk, so Start review walks the INVOICES instead
 *    (ISS-013, as the Console does: `WorklistWidget.startLane`; one stop per invoice, `buildInvoiceBrowseSet`): it opens each invoice's
 *    Invoice Review page through the host (`openLink`, `billingLinkOut.ts`), one invoice at a time, with the same review bar's Previous /
 *    Next. Two findings on one invoice are one stop. This walk never raises `onOpenWizard` and needs no free wizard slot.
 *  - A view with any non-billing item keeps the wizard walk (the billing items of it are not visited).
 *  - Nothing here opens a network connection, reads a token, or calls `openLookup`, `openRecord` or Xrm. Nothing is stored in the browser:
 *    the lane has no list to open or close.
 */
import * as React from 'react';
import {
  Button,
  Caption1,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  Spinner,
  Text,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { WorklistLanePanel } from '@spaarke/ui-components/components/Worklist/WorklistLanePanel';
import { buildLaneView } from '@spaarke/ui-components/components/Worklist/worklistView';
import { buildInvoiceBrowseSet } from '@spaarke/ui-components/components/Worklist/invoiceReviewBrowse';
import { INVOICE_REVIEW_FAILED } from '@spaarke/ui-components/components/Worklist/openInvoiceReview';
import { hasInvoiceReview } from '@spaarke/ui-components/components/Worklist/types';
import type { LaneFilterKey } from '@spaarke/ui-components/components/Worklist/laneCountFilters';
import { cleanGuid } from '@spaarke/ui-components/utils/guid';
import type { InvoiceReviewTarget } from '@spaarke/ui-components/components/Worklist/types';
import {
  WorklistRequestError,
  type WorklistData,
  type WorklistService,
} from '@spaarke/ui-components/components/Worklist/worklistService';
import { buildBillingLinkOut } from './billingLinkOut';

/** What the lane raises when Start review or a review step reaches a non-billing item: the Decision wizard (task 032) consumes it. */
export interface OpenWizardEvent {
  /** The Work Item's Signal id. */
  signalId: string;
  /**
   * The row's core record id; `null` for a Not filed card. No record type: the paged read carries none (the widget's `CORE_RECORD_TYPE`
   * is an internal placeholder, not a Dataverse logical name), so the event claims none until the page carries the real one.
   */
  core: { recordId: string } | null;
  /** The non-billing Work Items of the view, in the order shown, whole lane across every page: the wizard's browse set. */
  visibleList: readonly string[];
  /** 1-based place of `signalId` in `visibleList`. */
  position: number;
  /** `visibleList.length`. */
  total: number;
}

export interface DecideLaneProps {
  /** The worklist service over the MCP shim (`createWorklistService({ fetch: createDecideLaneFetch(callTool), baseUrl: '' })`). */
  service: WorklistService;
  /** `consoleBaseUrl` of `spaarke_show_decisions`; without a usable one an invoice has no link. */
  consoleBaseUrl?: string | null;
  /** Asks the host to open a link in the user's browser. Resolves false when it did not open. */
  openLink: (url: string) => Promise<boolean>;
  /** Start review (or a review step) reached a non-billing item. Task 032 opens the wizard; absent, nothing opens. */
  onOpenWizard?: (event: OpenWizardEvent) => void;
  /** Items finished today, for the All card's progress line (`closedToday.all` of `spaarke_show_decisions`); absent shows none. */
  doneToday?: number;
  /** "Now" for ages; tests inject a fixed date. Defaults to the time the lane was read. */
  today?: Date;
  /**
   * Read the lane again, in place (task 032). A change of this number (the wizard recorded a decision, so the item has left the lane) makes
   * a new read WITHOUT the loading state: the lane stays as it is until the answer replaces it, the filter and the notice are kept,
   * and a review under way is trimmed to what is still in the lane. Absent or unchanged: nothing is read again.
   */
  reloadToken?: number;
  /** The lane as last read (`null` while it loads or after a failed read), so the wizard can open on the lane as the user saw it. */
  onData?: (data: WorklistData | null) => void;
  /**
   * Asked before a wizard step is taken (task 032): false when a decision is already open (one at a time, and the
   * open one is never replaced). The lane then says so and leaves the review where it was, so its "n of N" never names an item that
   * is not the one in front of the user. Absent: always allowed.
   */
  canOpenWizard?: () => boolean;
}

/** What the lane says when a review step would open a decision while one is already open. */
export const WIZARD_OPEN_NOTICE = 'Finish or close the open decision before opening another.';

/** A notice and its number: the same words twice are two announcements (`key={id}` makes the second a new alert). */
interface Notice {
  text: string;
  id: number;
}

type LoadState =
  | { status: 'loading' }
  | { status: 'ready'; data: WorklistData }
  | { status: 'error'; message: string; httpStatus: number | null };

/** What the lane says when the invoice walk reaches an invoice that has no usable link (no console base, or no invoice id). */
export const INVOICE_LINK_UNAVAILABLE = 'Invoice Review link unavailable';

/**
 * The review under way. A `wizard` walk steps through Work Item ids and raises `onOpenWizard`; an `invoice` walk (a view of billing items
 * only) steps through one target per invoice and opens its Invoice Review link through the host.
 */
type Review =
  | { kind: 'wizard'; ids: readonly string[]; index: number }
  | { kind: 'invoice'; targets: readonly InvoiceReviewTarget[]; index: number };

const reviewSize = (review: Review): number => (review.kind === 'wizard' ? review.ids.length : review.targets.length);

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM, minWidth: 0 },
  center: { display: 'flex', justifyContent: 'center', padding: tokens.spacingVerticalXXL },
  heading: { display: 'flex', flexDirection: 'column' },
  muted: { color: tokens.colorNeutralForeground3 },
  belowHeader: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalS },
  reviewBar: {
    display: 'flex',
    alignItems: 'center',
    flexWrap: 'wrap',
    columnGap: tokens.spacingHorizontalM,
    rowGap: tokens.spacingVerticalXS,
    backgroundColor: tokens.colorNeutralBackground2,
    borderRadius: tokens.borderRadiusMedium,
    paddingTop: tokens.spacingVerticalS,
    paddingBottom: tokens.spacingVerticalS,
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
  },
  spacer: { flexGrow: 1 },
});

/** The panel's `onOpenItem`, required by its props: with `hideItemList` it renders no row, so nothing can raise it. */
const noRows = (): void => undefined;

const messageOf = (err: unknown): string =>
  err instanceof Error && err.message ? err.message : 'The decisions could not be read.';

export const DecideLane: React.FC<DecideLaneProps> = ({
  service,
  consoleBaseUrl,
  openLink,
  onOpenWizard,
  doneToday,
  today: todayProp,
  reloadToken,
  onData,
  canOpenWizard,
}) => {
  const styles = useStyles();
  const [load, setLoad] = React.useState<LoadState>({ status: 'loading' });
  const [attempt, setAttempt] = React.useState(0);
  const [filter, setFilter] = React.useState<LaneFilterKey>('all');
  const [review, setReview] = React.useState<Review | null>(null);
  const [notice, setNotice] = React.useState<Notice | null>(null);
  const noticeSeq = React.useRef(0);
  /** Shows a notice. Each call is a new alert, so the same words again are announced again (`setNotice(null)` then the same text batches into one render). */
  const showNotice = React.useCallback((text: string) => {
    noticeSeq.current += 1;
    setNotice({ text, id: noticeSeq.current });
  }, []);

  const latestOnData = React.useRef(onData);
  latestOnData.current = onData;

  // What the previous read was for: a changed `reloadToken` on the same service is an in-place re-read; anything else is a new read.
  const lastRead = React.useRef<{ service: WorklistService; reloadToken: number } | null>(null);
  // Counts the reads that are NEW (a new service, Try again): work started under an older count (a billing link still opening) must not
  // act on the lane of a newer one.
  const readEpoch = React.useRef(0);

  // The whole lane is read before it is shown, so the counts are the lane's. A newer read (Try again, a new service, a reload) ignores an
  // older answer.
  const token = reloadToken ?? 0; // absent and 0 are the same token: leaving it out is not a change
  React.useEffect(() => {
    let current = true;
    const previous = lastRead.current;
    const inPlace = previous !== null && previous.service === service && previous.reloadToken !== token;
    lastRead.current = { service, reloadToken: token };

    if (!inPlace) {
      readEpoch.current += 1;
      setLoad({ status: 'loading' });
      latestOnData.current?.(null);
      // A new service (or Try again) is a new read of the lane: a walk, a notice or a filter from the old one may name ids or cards that
      // are not in it.
      setReview(null);
      setNotice(null);
      setFilter('all');
    }
    service.read('lanes').then(
      data => {
        if (!current) return;
        setLoad({ status: 'ready', data });
        latestOnData.current?.(data);
        if (inPlace) {
          // A review under way keeps its place among the items that are still in the lane (the one just decided has left it); an
          // invoice walk keeps the invoices that still have an item in the lane.
          const items = data.Decide.flatMap(group => group.items);
          const present = new Set(items.map(item => item.signalId));
          const presentInvoices = new Set(items.map(item => cleanGuid(item.invoiceReview?.invoiceId)).filter(Boolean));
          setReview(walk => {
            if (!walk) return walk;
            if (walk.kind === 'wizard') {
              const ids = walk.ids.filter(id => present.has(id));
              if (ids.length === 0) return null;
              const at = ids.indexOf(walk.ids[walk.index]);
              return { kind: 'wizard', ids, index: at >= 0 ? at : Math.min(walk.index, ids.length - 1) };
            }
            const targets = walk.targets.filter(t => presentInvoices.has(cleanGuid(t.invoiceId)));
            if (targets.length === 0) return null;
            const current = cleanGuid(walk.targets[walk.index]?.invoiceId);
            const at = targets.findIndex(t => cleanGuid(t.invoiceId) === current);
            return { kind: 'invoice', targets, index: at >= 0 ? at : Math.min(walk.index, targets.length - 1) };
          });
        }
      },
      (err: unknown) => {
        if (!current) return;
        // A lane that cannot be read again after a decision cannot be trusted to show what is left, so it is not left on screen.
        setLoad({
          status: 'error',
          message: messageOf(err),
          httpStatus: err instanceof WorklistRequestError ? err.httpStatus : null,
        });
        latestOnData.current?.(null);
      }
    );
    return () => {
      current = false;
    };
  }, [service, attempt, token]);

  const data = load.status === 'ready' ? load.data : null;
  const today = React.useMemo(() => todayProp ?? new Date(), [todayProp, data]); // eslint-disable-line react-hooks/exhaustive-deps
  const view = React.useMemo(() => buildLaneView(data?.Decide ?? [], 'Decide', filter), [data, filter]);
  const billingIds = React.useMemo(
    () => new Set(view.allItems.filter(hasInvoiceReview).map(item => item.signalId)),
    [view.allItems]
  );
  /** The non-billing items of the view, in the order shown: what Start review walks and what the wizard browses. */
  const reviewable = React.useMemo(
    () => view.visibleIds.filter(id => !billingIds.has(id)),
    [view.visibleIds, billingIds]
  );

  /**
   * One target per invoice among the billing items of the view, in the order shown (two findings on one invoice are one stop): what
   * Start review walks when the view holds nothing the wizard can decide. The first invoice's own line is the one its page focuses.
   */
  const invoiceWalk = React.useMemo(() => {
    const targets = view.groups.flatMap(g => g.items.map(item => item.invoiceReview ?? null));
    // An invoice with no usable id is no stop (and no link): the walk starts on the first one that has one.
    const first = targets.find((t): t is InvoiceReviewTarget => t !== null && cleanGuid(t.invoiceId) !== '');
    return first ? buildInvoiceBrowseSet(targets, first).targets : [];
  }, [view.groups]);

  const raise = React.useCallback(
    (ids: readonly string[], index: number, core: OpenWizardEvent['core']) => {
      onOpenWizard?.({ signalId: ids[index], core, visibleList: ids, position: index + 1, total: ids.length });
    },
    [onOpenWizard]
  );

  const coreOf = React.useCallback(
    (signalId: string): OpenWizardEvent['core'] => {
      const group = view.groups.find(g => g.items.some(i => i.signalId === signalId));
      return group?.group.core ? { recordId: group.group.core.recordId } : null;
    },
    [view.groups]
  );

  const selectKey = (key: LaneFilterKey) => {
    setFilter(key);
    setReview(null); // the walked list was the old view's
    setNotice(null);
  };

  /** True when a decision may be opened now. When one is already open the lane says so and moves nothing (not the review either). */
  const mayOpenWizard = (): boolean => {
    if (!canOpenWizard || canOpenWizard()) return true;
    showNotice(WIZARD_OPEN_NOTICE);
    return false;
  };

  /** Opens one invoice of an invoice walk: the Invoice Review link through the host, or a notice when the invoice has no usable link. */
  const openInvoiceAt = (targets: readonly InvoiceReviewTarget[], index: number) => {
    const href = buildBillingLinkOut(targets[index], consoleBaseUrl);
    if (!href) {
      showNotice(INVOICE_LINK_UNAVAILABLE);
      return;
    }
    void openBillingLink(href);
  };

  const startReview = () => {
    if (reviewable.length > 0) {
      if (!mayOpenWizard()) return;
      setNotice(null);
      setReview({ kind: 'wizard', ids: reviewable, index: 0 });
      raise(reviewable, 0, coreOf(reviewable[0]));
      return;
    }
    if (invoiceWalk.length > 0) {
      // Only billing items in this view: walk the invoices. No wizard opens, so a decision that is open does not matter here.
      setNotice(null);
      setReview({ kind: 'invoice', targets: invoiceWalk, index: 0 });
      openInvoiceAt(invoiceWalk, 0);
      return;
    }
    setReview(null);
    showNotice('Nothing in this view can be reviewed here. Invoice decisions are decided in Invoice Review.');
  };

  const stepReview = (delta: 1 | -1) => {
    if (!review) return;
    const index = Math.min(reviewSize(review) - 1, Math.max(0, review.index + delta));
    if (index === review.index) return;
    if (review.kind === 'invoice') {
      setReview({ kind: 'invoice', targets: review.targets, index });
      openInvoiceAt(review.targets, index);
      return;
    }
    if (!mayOpenWizard()) return;
    setReview({ kind: 'wizard', ids: review.ids, index });
    raise(review.ids, index, coreOf(review.ids[index]));
  };

  const openBillingLink = async (url: string) => {
    // The lane this link was opened in: if a newer read has replaced it (a new service), a late failure is not about this lane.
    const epoch = readEpoch.current;
    setNotice(null);
    let opened = false;
    try {
      opened = await openLink(url);
    } catch {
      opened = false;
    }
    if (!opened && readEpoch.current === epoch) showNotice(INVOICE_REVIEW_FAILED);
  };

  if (load.status === 'loading') {
    return (
      <div className={styles.center} data-testid="decide-lane-loading">
        <Spinner label="Loading the Decide lane" />
      </div>
    );
  }

  if (load.status === 'error') {
    // A 403 is the caller's access, not a fault: another try gives the same answer, so there is no button.
    const forbidden = load.httpStatus === 403;
    return (
      <div className={styles.root}>
        <div className={styles.heading}>
          <Text as="h2" size={500} weight="semibold">
            Decide
          </Text>
          <Caption1 className={styles.muted}>Items that need your decision</Caption1>
        </div>
        <MessageBar intent="error" data-testid="decide-lane-error">
          <MessageBarBody>
            {forbidden ? "Your decisions aren't available for your account. Contact your administrator." : load.message}
          </MessageBarBody>
          {!forbidden && (
            <MessageBarActions>
              <Button size="small" onClick={() => setAttempt(n => n + 1)}>
                Try again
              </Button>
            </MessageBarActions>
          )}
        </MessageBar>
      </div>
    );
  }

  // Directly under the lane header, so the walk's controls and the failure notice are in reach however tall the
  // frame is. The notice is an alert (announced when it appears); the live region of the review bar is
  // the position label alone, so stepping announces "n of N" and the buttons are not re-read.
  const belowHeader =
    notice || review ? (
      <div className={styles.belowHeader}>
        {notice && (
          // `key`: the same words again are a new alert, so a repeat is announced again.
          <div role="alert" key={notice.id} data-testid="decide-lane-notice">
            <MessageBar intent="warning">
              <MessageBarBody>{notice.text}</MessageBarBody>
            </MessageBar>
          </div>
        )}
        {review && (
          <div className={styles.reviewBar} role="group" aria-label="Review" data-testid="decide-review-bar">
            <Text weight="semibold">Reviewing</Text>
            <Text
              role="status"
              aria-live="polite"
              data-testid="decide-review-position"
            >{`${review.index + 1} of ${reviewSize(review)}`}</Text>
            <span className={styles.spacer} />
            <Button
              size="small"
              disabled={review.index === 0}
              onClick={() => stepReview(-1)}
              data-testid="decide-review-previous"
            >
              Previous
            </Button>
            <Button
              size="small"
              appearance="primary"
              disabled={review.index >= reviewSize(review) - 1}
              onClick={() => stepReview(1)}
              data-testid="decide-review-next"
            >
              Next
            </Button>
            <Button size="small" appearance="subtle" onClick={() => setReview(null)} data-testid="decide-review-stop">
              Stop review
            </Button>
          </div>
        )}
      </div>
    ) : undefined;

  return (
    <div className={styles.root} data-testid="decide-lane">
      <WorklistLanePanel
        lane="Decide"
        view={view}
        doneToday={doneToday}
        today={today}
        onSelectKey={selectKey}
        onOpenItem={noRows}
        onStart={startReview}
        hideItemList
        belowHeader={belowHeader}
      />
    </div>
  );
};

DecideLane.displayName = 'DecideLane';
