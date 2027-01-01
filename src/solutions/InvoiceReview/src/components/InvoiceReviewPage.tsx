/**
 * The Invoice Review workspace (ebilling-r1 task 110; FR-31, FR-32, D-58 layout A): the command bar, the record header and totals, count
 * filters, the lines grid (or By rule) on the left, and a resizable right pane with the Review tab (the selected line above the invoice PDF,
 * boxed at the line and value).
 *
 * DEF-074 (#3367): the page reads top to bottom as the model-driven form does: command bar (RecordCommandBar, labelled variant; Decide invoice,
 * Accept all clean lines or the ticked-rows actions, Correct an invoice value, Add line, Submit corrected invoice), record header
 * (RecordFormHeader), banners, totals, then the grid and pane. The footer action bar is gone; its "Saving…" spinner ends the command bar. The
 * grid's columns sort and filter (the shared header menu); the filters, like the count cards, only choose which lines are SHOWN: a tick on a
 * line a filter later hides stays ticked, and the bulk commands count every ticked line.
 *
 * Shared components only (ADR-012, task 110 reuse constraint): MetricCardRow fed MetricCardConfig[] (count filters), PanelSplitter +
 * useTwoPanelLayout (the pane), PdfHighlightViewer (108), StatusBar / StatusBadge (109 statusOverride), EvidenceLine, AiFieldTag,
 * FormModal, RecordCommandBar, RecordFormHeader, Fluent Accordion and RadioGroup. Nothing is copied from the prototype.
 *
 * Server truth (ADR-002, I-1): every write is one BFF call; after it succeeds the page re-reads the review and shows the server's totals and
 * statuses. A refused write shows the server's message and changes nothing on the page. A 403 on a write turns the page read-only.
 * While any line is Processing (stored Pending, F-1) the page re-reads the review on a timer and stops when none is.
 *
 * Add line (task 164, EB-D-188): a command-bar command, shown when the caller can decide and the invoice is In Review, opens AddLineModal. One
 * requestId is made when the form opens and is kept for every send from it, including Repeat after a 503 incomplete, so the server adds the
 * line once. The page checks none of what the server owns; a refusal shows in the form.
 *
 * Launch line (EB-D-194): an optional `initialLineId` selects that line once, when the first review has loaded, through the same `onSelect`
 * a click uses, and scrolls its row into view. An id that is not one of the invoice's lines does nothing (no error, default selection).
 *
 * Slots for task 111: `paneTabs` (Context, Related work, History), `headerExtras` (Awaiting approvers), `banners` (the blocked-submission
 * state) and `commandBar` (the whole command bar: it gets the page's own actions as `pageActions` and draws them with the decision actions;
 * without it the page draws a RecordCommandBar of `pageActions`).
 */

import * as React from 'react';
import {
  Button,
  Caption1,
  Link,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  Spinner,
  Tab,
  TabList,
  Text,
  makeStyles,
  tokens,
  type Theme,
} from '@fluentui/react-components';
import { PanelRightContract20Regular, PanelRightExpand20Regular } from '@fluentui/react-icons';
import { useStackedSplit } from './useStackedSplit';
import {
  MetricCardRow,
  PanelSplitter,
  PdfHighlightViewer,
  RECORD_ACTION_ICONS,
  RecordCommandBar,
  RecordFormHeader,
  thinScrollbarStyle,
  useTwoPanelLayout,
  type ChipState,
  type PdfBytes,
  type RecordCommandBarAction,
} from '@spaarke/ui-components';
import {
  addLineFailureMessage,
  isFirmFirst,
  isIncomplete,
  loadFailureMessage,
  newDecisionId,
  staysInAddLineForm,
  staysInNoteDialog,
  isRetryableRepeatFailure,
  isRightsUnanswered,
  repeatFailureMessage,
  setFirmFailureMessage,
  writeFailureMessage,
  type ApiFailure,
  type ApiResult,
  type Correction,
  type InvoiceReview,
  type InvoiceReviewApi,
  type ReviewLine,
} from '../services/invoiceReviewApi';
import {
  adjustmentMoney,
  CORE_ENTITY,
  CORE_KIND_LABEL,
  FIRM_FIRST_WORDS,
  applyColumnFilters,
  buildAddLineRequest,
  buildLineCountCards,
  canAddLine,
  fieldLabel,
  filterLines,
  hasColumnFilters,
  highlightFor,
  invoiceStatusView,
  isDecidable,
  money,
  nextToDecide,
  resolveFilterKey,
  reviewAccess,
  setFirmSuccessWords,
  shortDate,
  sortLines,
  type AddLineForm,
  type LineFilterKey,
  type LineSort,
  type RuleGroup,
  type SuggestionPlan,
} from '../services/reviewModel';
import { isNoteRefusal, noteMember, noteRefusalMessage } from '../services/noteModel';
import { useDirtyCheckResponder, useReportDirty } from './useDirtyCheck';
import { LinesGrid } from './LinesGrid';
import { LineReviewPane, type PaneDecision } from './LineReviewPane';
import { RuleGroups } from './RuleGroups';
import { ProcedureChangeNotice } from './ProcedureChangeNotice';
import { SetFirmField } from './SetFirmField';
import {
  AddLineModal,
  BulkDecisionModal,
  ConfirmValueModal,
  CorrectValueModal,
  HEADER_FIELDS,
  type BulkRequest,
  type CorrectTarget,
  type DialogDraft,
} from './Dialogs';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    height: '100%',
    minHeight: 0,
    backgroundColor: tokens.colorNeutralBackground2,
    color: tokens.colorNeutralForeground1,
  },
  // The command bar sits above the record header, like the model-driven form's.
  commandBar: {
    paddingTop: tokens.spacingVerticalXS,
    paddingBottom: tokens.spacingVerticalXS,
    paddingLeft: tokens.spacingHorizontalL,
    paddingRight: tokens.spacingHorizontalL,
    backgroundColor: tokens.colorNeutralBackground1,
    borderBottom: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    flexShrink: 0,
  },
  muted: { color: tokens.colorNeutralForeground3 },
  banners: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    paddingLeft: tokens.spacingHorizontalXL,
    paddingRight: tokens.spacingHorizontalXL,
    paddingTop: tokens.spacingVerticalS,
    flexShrink: 0,
  },
  strip: {
    display: 'flex',
    alignItems: 'flex-end',
    gap: tokens.spacingHorizontalXXL,
    flexWrap: 'wrap',
    paddingTop: tokens.spacingVerticalM,
    paddingBottom: tokens.spacingVerticalS,
    paddingLeft: tokens.spacingHorizontalXL,
    paddingRight: tokens.spacingHorizontalXL,
    flexShrink: 0,
  },
  stat: { display: 'flex', flexDirection: 'column' },
  statBig: { fontSize: tokens.fontSizeBase500, lineHeight: tokens.lineHeightBase500, fontWeight: tokens.fontWeightSemibold },
  main: {
    flex: 1,
    minHeight: 0,
    display: 'flex',
    paddingLeft: tokens.spacingHorizontalXL,
    paddingRight: tokens.spacingHorizontalXL,
    // The footer is gone: the card ends the page, so it keeps the gutter the footer's top margin used to give.
    paddingBottom: tokens.spacingVerticalM,
  },
  card: {
    display: 'flex',
    flexDirection: 'column',
    minHeight: 0,
    minWidth: 0,
    backgroundColor: tokens.colorNeutralBackground1,
    borderRadius: tokens.borderRadiusMedium,
    boxShadow: tokens.shadow2,
    overflow: 'hidden',
  },
  toolbar: {
    display: 'flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalM,
    paddingTop: tokens.spacingVerticalS,
    paddingBottom: tokens.spacingVerticalS,
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
    borderBottom: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    flexWrap: 'wrap',
  },
  // The count cards own the toolbar's first row: a 480px basis leaves them the whole row when the tabs and Add line do not fit beside
  // them (they drop to the next row), so five cards always have room for one row.
  cards: { flex: '1 1 480px', minWidth: 0 },
  // Task 195: the five count cards on ONE row as shorter rectangles. Page-local: it re-lays the shared row's grid and tightens each card
  // through descendant selectors (the row hands no class to its cards), so the shared MetricCard / MetricCardRow defaults every other
  // screen uses are unchanged. The count and the label share a line; "n of m done today" and its bar sit under them (the All card, about
  // 62px tall at 1280px and wider; the others fill the same height). Card colours, hover and selected states stay the shared card's.
  cardsRow: {
    gridTemplateColumns: 'repeat(5, minmax(0, 1fr))',
    gap: tokens.spacingHorizontalS,
    '& > [role="button"]': {
      flexDirection: 'row',
      flexWrap: 'wrap',
      alignItems: 'baseline',
      alignContent: 'center',
      columnGap: tokens.spacingHorizontalS,
      rowGap: tokens.spacingVerticalXXS,
      paddingTop: tokens.spacingVerticalXS,
      paddingBottom: tokens.spacingVerticalXS,
      paddingLeft: tokens.spacingHorizontalS,
      paddingRight: tokens.spacingHorizontalS,
    },
    '& > [role="button"] > span:first-of-type': {
      fontSize: tokens.fontSizeBase500,
      lineHeight: tokens.lineHeightBase500,
      marginBottom: 0,
    },
  },
  // The right pane's tab row; the hide button sits at its right end (owner 2026-11-30).
  paneHead: {
    display: 'flex',
    alignItems: 'center',
    borderBottom: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    flexShrink: 0,
    paddingLeft: tokens.spacingHorizontalS,
    paddingRight: tokens.spacingHorizontalXS,
  },
  paneTabs: { flex: 1, minWidth: 0 },
  // The show button when the pane is hidden: the right end of the grid card's toolbar.
  showPane: { marginLeft: 'auto' },
  paneBody: { flex: 1, minHeight: 0, display: 'flex', flexDirection: 'column' },
  // The top / bottom shares come from the divider (useStackedSplit) as flex-basis; both scroll with the shared thin scrollbar (ADR-051).
  paneTop: { flexGrow: 0, flexShrink: 1, minHeight: 0, overflowY: 'auto', ...thinScrollbarStyle },
  // The document keeps a 160 px floor (the divider's own minimum) when the window shrinks after a split was saved.
  paneDoc: { flexGrow: 1, flexShrink: 1, flexBasis: 0, minHeight: '160px', display: 'flex', flexDirection: 'column' },
  paneScroll: { flex: 1, minHeight: 0, overflowY: 'auto', ...thinScrollbarStyle },
  docMessage: { padding: tokens.spacingHorizontalL, color: tokens.colorNeutralForeground3 },
  centered: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    justifyContent: 'center',
    gap: tokens.spacingVerticalS,
    height: '100%',
    padding: tokens.spacingHorizontalL,
    backgroundColor: tokens.colorNeutralBackground1,
    color: tokens.colorNeutralForeground1,
  },
});

/** A tab task 111 adds to the pane (Context, Related work, History). */
export interface PaneTabSlot {
  value: string;
  label: string;
  render: (ctx: { review: InvoiceReview; line: ReviewLine | null }) => React.ReactNode;
}

/** What task 111's slots receive. */
export interface ReviewSlotContext {
  review: InvoiceReview;
  canWrite: boolean;
  /** Re-read the review (after an invoice decision or an adjustment); resolves with the review now shown, or null when the re-read failed. */
  reload: () => Promise<InvoiceReview | null>;
}

/**
 * What the `commandBar` slot receives (DEF-074): the slot context, the page's own commands in order (Accept all clean lines or the ticked-rows
 * commands, Correct an invoice value, Add line), and the content that ends the bar ("Saving…" while a write is out). The slot draws ONE bar,
 * so it puts its decision commands around `pageActions` and passes `trailing` on.
 */
export interface CommandBarSlotContext extends ReviewSlotContext {
  pageActions: RecordCommandBarAction[];
  trailing: React.ReactNode;
}

export interface InvoiceReviewPageProps {
  invoiceId: string;
  /** The line to preselect once the lines have loaded (the launch `lineId`, EB-D-194). Applied once; an unknown id is ignored. */
  initialLineId?: string;
  api: InvoiceReviewApi;
  /** Opens the core record (Xrm navigation in the host). */
  openRecord?: (entityName: string, id: string) => void;
  /** Re-read interval while any line is Processing. Default 5 s. */
  pollIntervalMs?: number;
  /**
   * The invoice needs its firm first (the approval state's `firmNeeded`; EB-D-185 / EB-D-197): Accept, Reduce, Disallow, Accept all clean, the
   * rule-group suggestions and the corrections are disabled and say why. The server refuses them (409) either way; this keeps the buttons it
   * would refuse off the screen. Default false (the page alone has no approval state).
   */
  firmNeeded?: boolean;
  /**
   * ISS-014: re-reads the approval state; resolves with what is shown after the read (null when there is nothing to show). While `firmNeeded` is
   * true the page calls it every `pollIntervalMs`, so a firm set elsewhere (another tab or user, the From-email firm step) opens the line actions
   * without a reload. Once the answer says the firm is no longer needed the poll stops and the review is re-read once. Absent: no poll.
   */
  refreshApproval?: () => Promise<{ firmNeeded?: boolean } | null>;
  paneTabs?: PaneTabSlot[];
  headerExtras?: (ctx: ReviewSlotContext) => React.ReactNode;
  banners?: (ctx: ReviewSlotContext) => React.ReactNode;
  /** The whole command bar (see {@link CommandBarSlotContext}). Absent: `<RecordCommandBar variant="labelled" actions={pageActions} />`. */
  commandBar?: (ctx: CommandBarSlotContext) => React.ReactNode;
  /** The active Fluent theme (from `main.tsx`): the grid's header menus are portals and re-wrap themselves in it, so dark mode reaches them. */
  theme?: Theme;
}

type View = 'lines' | 'rules';

interface Notice {
  intent: 'success' | 'warning' | 'error' | 'info';
  text: string;
  /** A failed re-read of the review: the next successful one clears it. */
  kind?: 'readfail';
  /**
   * Repeat: the same request again (503 incomplete: the change was saved, a later step did not finish; the same decision id records
   * nothing twice). Reload: re-read the review (409: the invoice or line changed under the user).
   */
  action?: { label: 'Repeat' | 'Reload'; run: () => void };
}

/** The field's editor value in the wire format 101 reads (invariant number, yyyy-mm-dd, text). */
function wireValue(line: ReviewLine, field: string): string {
  switch (field) {
    case 'Date':
      return line.date ?? '';
    case 'Hours':
      return line.quantity === null ? '' : String(line.quantity);
    case 'Rate':
      return line.rate === null ? '' : String(line.rate);
    case 'Amount':
      return String(line.amount);
    case 'Narrative':
      return line.narrative ?? '';
    case 'TaskCode':
      return line.codes.task.code ?? '';
    case 'ActivityCode':
      return line.codes.activity.code ?? '';
    case 'ExpenseCode':
      return line.codes.expense.code ?? '';
    default:
      return '';
  }
}

const CODE_LABEL: Readonly<Record<string, string>> = { TaskCode: 'Task code', ActivityCode: 'Activity code', ExpenseCode: 'Expense code' };

function decisionWords(d: PaneDecision, line: ReviewLine): string {
  if (d.action === 'accept') return `Line ${line.sequence} accepted`;
  if (d.action === 'disallow') return `Line ${line.sequence} disallowed`;
  return `Line ${line.sequence} reduced to ${money(d.approvedAmount)}`;
}

function Stat({ label, value, big, testId }: { label: string; value: string; big?: boolean; testId: string }) {
  const s = useStyles();
  return (
    <div className={s.stat}>
      <Caption1 className={s.muted}>{label}</Caption1>
      <Text className={big ? s.statBig : undefined} data-testid={testId}>
        {value}
      </Text>
    </div>
  );
}

export function InvoiceReviewPage(props: InvoiceReviewPageProps) {
  const { invoiceId, initialLineId, api, openRecord, pollIntervalMs = 5000, firmNeeded = false, refreshApproval, paneTabs = [], headerExtras, banners, commandBar, theme } = props;
  const s = useStyles();

  const [review, setReview] = React.useState<InvoiceReview | null>(null);
  const [loadFailure, setLoadFailure] = React.useState<ApiFailure | null>(null);
  const [corrections, setCorrections] = React.useState<Correction[]>([]);
  const [refused403, setRefused403] = React.useState(false);
  const [busy, setBusy] = React.useState(false);
  const [notice, setNotice] = React.useState<Notice | null>(null);
  /** Set firm (095d-3): the server's sentence for a refused Set firm, shown beside the Billing firm field. The field keeps the chosen firm. */
  const [firmFault, setFirmFault] = React.useState<string | null>(null);
  const [filter, setFilter] = React.useState<LineFilterKey>('all');
  /** The grid's column sort (null: invoice order) and column filters (the shared header menu's state); both only choose what is shown. */
  const [sort, setSort] = React.useState<LineSort | null>(null);
  const [columnFilters, setColumnFilters] = React.useState<ChipState>({});
  const [view, setView] = React.useState<View>('lines');
  const [tab, setTab] = React.useState('review');
  const [checked, setChecked] = React.useState<Set<string>>(new Set());
  const [selectedLineId, setSelectedLineId] = React.useState<string | null>(null);
  const [selectedField, setSelectedField] = React.useState<string | null>(null);
  const [correct, setCorrect] = React.useState<CorrectTarget | null>(null);
  const [bulk, setBulk] = React.useState<BulkRequest | null>(null);
  /** The Add line form, open when set. Its requestId is made once, when the form opens, and kept for every send from it (task 164, C1). */
  const [addLine, setAddLine] = React.useState<{ requestId: string } | null>(null);
  const [dialogError, setDialogError] = React.useState<string | null>(null);
  /** The Confirm-as-read form (task 095f-2ui: it carries an optional note), open when set. */
  const [confirming, setConfirming] = React.useState<{ line: ReviewLine; field: string } | null>(null);
  /**
   * Task 095f-2ui: the server refused a note (400 `ebilling.note_too_long` / `note_invalid_characters`). It is shown under the Note box of the
   * form the send came from (the pane's line decision, or the open dialog), never as a page notice, and cleared when the note is edited.
   */
  const [noteFault, setNoteFault] = React.useState<{ where: 'pane' | 'dialog'; message: string; lineId?: string } | null>(null);
  /**
   * Review round 1: what was typed in a bulk, correction or Confirm-as-read dialog, kept when a send that could not be resent closed the dialog
   * (a 409 saying the invoice or line changed, or a 503 / 403 whose outcome belongs to the page). The next opening of the same dialog for the
   * same target is prefilled from it. Dropped when the send is saved, and when the reviewer closes the dialog themselves. Plain memory: the
   * dialog reads it once, when it mounts.
   */
  const drafts = React.useRef(new Map<string, DialogDraft>());
  /**
   * Review round 2: the dialogs (by draft key) whose last send came back unsure (no answer, or a 503 `incomplete`; a header correction is kept per field). That send may have saved the row WITH its
   * note, so a later resend answered "already applied" is not a lost note: it gets the plain success text. Dropped with the draft, and when a
   * send is saved.
   */
  const unsureSends = React.useRef(new Set<string>());

  const panes = useTwoPanelLayout({ defaultDetailWidth: 560, minPrimaryWidth: 520, minDetailWidth: 420, storageKey: 'sprk-invoice-review-pane' });
  // Owner 2026-11-30: the row details / document divider in the right pane moves up and down.
  const stack = useStackedSplit({ storageKey: 'sprk-invoice-review-pane-split' });
  // The hide / show button the user pressed goes away with the click: focus moves to the one that replaces it (keyboard users keep their place).
  const hidePaneRef = React.useRef<HTMLButtonElement>(null);
  const showPaneRef = React.useRef<HTMLButtonElement>(null);
  const paneFocusPending = React.useRef(false);
  const togglePane = (show: boolean) => {
    paneFocusPending.current = true;
    if (show) panes.showDetail();
    else panes.hideDetail();
  };
  React.useEffect(() => {
    if (!paneFocusPending.current) return;
    paneFocusPending.current = false;
    (panes.isDetailVisible ? hidePaneRef : showPaneRef).current?.focus();
  }, [panes.isDetailVisible]);

  // Task 195: the Console opens this page in an iframe with browse between invoices and asks before it moves. Answer that check (once, for
  // the whole page: the decision wizard and the banners are children of this page) and report the page-level state here: a write is in
  // flight. The forms and the wizard report their own unsaved work (`useReportDirty` in the pane, the dialogs and the decision actions).
  useDirtyCheckResponder();
  useReportDirty(busy);

  const alive = React.useRef(true);
  /** A review has been shown: a later failed re-read keeps it (and says so) instead of replacing the page with an error. */
  const loaded = React.useRef(false);
  React.useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  /** Newest request issued / newest answer applied: an answer older than the last one applied is dropped. */
  const issued = React.useRef(0);
  const applied = React.useRef(0);
  /** The newest answer applied was a failed read: what is shown is then not known to be current. */
  const appliedFailed = React.useRef(false);
  const latest = React.useRef<InvoiceReview | null>(null);

  /**
   * Re-read the review (and the corrections). A failed re-read keeps what is shown and says so, with Reload; a failed first read is the
   * page's error. Returns the review now shown, or null when the re-read failed.
   */
  const reload = React.useCallback(async (): Promise<InvoiceReview | null> => {
    const seq = ++issued.current;
    const [r, c] = await Promise.all([api.getReview(invoiceId), api.listCorrections(invoiceId)]);
    if (!alive.current) return null;
    // A newer answer was already applied: this one is stale, whatever it says. What stays shown is the newer one. When that newer answer
    // was a failed read, the page is not known to be current and this caller must not report Saved over it: it gets null (the write path
    // then says "but the page could not refresh", with Reload).
    if (seq < applied.current) return appliedFailed.current ? null : latest.current;
    applied.current = seq;
    appliedFailed.current = !r.ok;
    // The corrections list feeds "Corrected from" notes only; its failure never blocks the page.
    if (c.ok) setCorrections(c.value);
    if (r.ok) {
      loaded.current = true;
      latest.current = r.value;
      setReview(r.value);
      setLoadFailure(null);
      setNotice(n => (n?.kind === 'readfail' ? null : n));
      return r.value;
    }
    if (loaded.current) {
      setNotice({ intent: 'error', text: loadFailureMessage(r.failure), kind: 'readfail', action: { label: 'Reload', run: () => void reload() } });
    } else {
      setLoadFailure(r.failure);
    }
    return null;
  }, [api, invoiceId]);

  React.useEffect(() => {
    void reload();
  }, [reload]);

  // F-1: re-read while any line is Processing; stop when none is. An interval, not a one-shot timer: a failed re-read leaves the review
  // unchanged, and the next tick must still come. A tick is skipped while the previous re-read is still out.
  const processing = review?.lines.some(l => l.status === 'Pending') ?? false;
  React.useEffect(() => {
    if (!processing) return undefined;
    let out = false;
    const t = setInterval(() => {
      if (out) return;
      out = true;
      void reload().finally(() => {
        out = false;
      });
    }, pollIntervalMs);
    return () => clearInterval(t);
  }, [processing, reload, pollIntervalMs]);

  // ISS-014: while the invoice needs its firm, re-read the approval state at the same interval (nothing else re-reads it when the firm is set
  // elsewhere). When the answer says the firm is no longer needed, the review is re-read once so the line actions enable on current data, and
  // the poll stops with the prop. A tick is skipped while the previous read is out; a failed read leaves the shown state (still firmNeeded), so
  // the next tick asks again and nothing is shown for it.
  React.useEffect(() => {
    if (!firmNeeded || !refreshApproval) return undefined;
    let out = false;
    const t = setInterval(() => {
      if (out) return;
      out = true;
      void refreshApproval()
        .then(state => {
          if (state && state.firmNeeded !== true) void reload();
        })
        .catch(() => undefined)
        .finally(() => {
          out = false;
        });
    }, pollIntervalMs);
    return () => clearInterval(t);
  }, [firmNeeded, refreshApproval, reload, pollIntervalMs]);

  const lines = React.useMemo(() => (review ? [...review.lines].sort((a, b) => a.sequence - b.sequence) : []), [review]);
  const access = review ? reviewAccess(review, refused403) : { canWrite: false, reason: null };
  const canWrite = access.canWrite;
  // 095d-3: the firm is a field only while the invoice has none, the approval state needs it and the caller can write. An invoice that has a
  // firm is never editable (the server refuses a change: ebilling.assign_firm.firm_already_set).
  const firmEditable = review !== null && canWrite && firmNeeded && review.header.firm == null;
  // A refusal shown beside the field goes when the field does (a 409 re-read that finds the firm set): no red bar beside a set firm.
  React.useEffect(() => {
    if (!firmEditable && firmFault !== null) setFirmFault(null);
  }, [firmEditable, firmFault]);
  const resolvedFilter = resolveFilterKey(lines, filter);
  const shown = React.useMemo(() => filterLines(lines, resolvedFilter), [lines, resolvedFilter]);
  // The grid draws the count-card lines through the column filters, in the column sort. By rule reads `shown` (the cards only).
  const gridLines = React.useMemo(() => sortLines(applyColumnFilters(shown, columnFilters), sort), [shown, columnFilters, sort]);
  const columnFiltersOn = hasColumnFilters(columnFilters);
  const selectedLine = lines.find(l => l.id === selectedLineId) ?? null;
  const cleanCount = lines.filter(l => l.status === 'Clean' && l.type !== 'Adjustment').length;
  const toDecideCount = lines.filter(l => l.status === 'Flagged').length;
  const checkedIds = [...checked].filter(id => lines.some(l => l.id === id && isDecidable(l)));

  const cards = React.useMemo(
    () => buildLineCountCards({ lines, selectedKey: resolvedFilter, onSelectKey: setFilter }),
    [lines, resolvedFilter]
  );

  const onCheck = React.useCallback(
    (ids: string[], on: boolean) =>
      setChecked(prev => {
        const n = new Set(prev);
        ids.forEach(id => (on ? n.add(id) : n.delete(id)));
        return n;
      }),
    []
  );

  const onSelect = React.useCallback((lineId: string, field: string | null) => {
    // A refused note belongs to the line decision it came from: moving to another line must not carry its message along.
    setNoteFault(prev => (prev?.where === 'pane' ? null : prev));
    setSelectedLineId(lineId);
    setSelectedField(field);
    setTab('review');
  }, []);

  // EB-D-194: preselect the launch line once, when the first review has loaded (later re-reads never move the selection). A line that is not
  // on the invoice is ignored. The row is scrolled into view by the effect below, once it is rendered.
  const launchLineHandled = React.useRef(false);
  const scrollToLineId = React.useRef<string | null>(null);
  React.useEffect(() => {
    if (launchLineHandled.current || !review) return;
    launchLineHandled.current = true;
    // Select by the server's own id, so the grid row and pane match whatever casing the read model uses.
    const match = initialLineId ? review.lines.find(l => l.id.toLowerCase() === initialLineId) : undefined;
    if (match) {
      scrollToLineId.current = match.id;
      onSelect(match.id, null);
    }
  }, [review, initialLineId, onSelect]);
  const gridRef = React.useRef<HTMLDivElement>(null);
  React.useEffect(() => {
    const id = scrollToLineId.current;
    if (!id || selectedLineId !== id) return;
    scrollToLineId.current = null;
    const el = gridRef.current?.querySelector(`[data-testid="line-row-${id}"]`);
    if (el && typeof el.scrollIntoView === 'function') el.scrollIntoView({ block: 'nearest' });
  }, [selectedLineId, review]);

  /**
   * One write: busy, the call, then the server's state. A refusal changes nothing on the page; a 403 turns it read-only; a 503 incomplete
   * offers Repeat with the SAME request (same decisionId), which finishes it without a second record.
   */
  const runWrite = React.useCallback(
    async <T,>(
      call: () => Promise<ApiResult<T>>,
      opts: {
        /** The success sentence; a function of the server's answer when the sentence carries what it returned (Set firm's tracking number). */
        success: string | ((value: T) => string);
        /** The write was sent from a dialog: an ordinary refusal stays in the dialog. */
        inDialog?: boolean;
        /** Closes that dialog: on a 403 or a 503 incomplete the outcome belongs to the page, not the form. */
        closeDialog?: () => void;
        /** The sentence for a refusal (default: the shared write-failure sentence). */
        failureText?: (f: ApiFailure) => string;
        /**
         * Set firm (095d-3): a refusal is shown beside its field, with this sentence, not as the page notice. A 409 or no answer re-reads the
         * review first. A 403 is shown there too and does NOT make the page read-only (it is about the chosen firm). A 503 incomplete and a
         * Repeat keep the page's own handling.
         */
        inField?: (text: string) => void;
        /** A refusal that also stays in the dialog (default: only the firm-first 409), for forms whose 409s are fixed by editing the form. */
        staysInDialog?: (f: ApiFailure) => boolean;
        /**
         * Runs after a saved write and its re-read. `isRepeat` is true for the page's own Repeat: the form of the original write was closed
         * by the first 503, so a Repeat must not close a form the reviewer has opened since (it would lose what they typed).
         */
        after?: (value: T, fresh: InvoiceReview | null, isRepeat: boolean) => void;
        /**
         * What Repeat sends after a 503 incomplete. Default: the same call. Accept all Clean cannot repeat itself (its lines left Clean), so
         * its repeat is the multi-line route with the committed line ids (InvoiceLineDecisionService).
         */
        repeatCall?: (failure: ApiFailure) => () => Promise<ApiResult<T>>;
        /**
         * Set by the page's own Repeat. The earlier send already saved the change, so a failure here (no answer, a 5xx, a 409 busy or changed)
         * keeps Repeat with the SAME closure (same id, same body), and no sentence claims that nothing was changed.
         */
        isRepeat?: boolean;
        /** Where this send's Note box is (the pane's decision form, or the open dialog): a refused note (400) is shown there, not as a notice. */
        noteField?: 'pane' | 'dialog';
        /** For a pane Note box: the line whose decision this send is, so the refusal is shown on that line only. */
        noteLine?: string;
        /**
         * Review round 1: a sentence that replaces the plain success text for a write the server answered 200 but did not do in full (a
         * correction or confirm that was already in place stores no note). Shown as a warning. Return null for the plain success. `isRepeat` is
         * true for the page's own Repeat (round 2: the first send saved the row WITH its note, so "already applied" is no loss of the note).
         */
        warnAfter?: (value: T, isRepeat: boolean) => string | null;
      }
    ): Promise<boolean> => {
      setBusy(true);
      setDialogError(null);
      setNoteFault(null);
      const result = await call();
      if (!alive.current) return false;
      if (result.ok) {
        const fresh = await reload();
        if (!alive.current) return false;
        setBusy(false);
        // The write is saved; if the re-read failed, what is on the page is NOT the server's state: say so instead of a plain "Saved".
        // A write the server found already in place (and so did not store the note) is a warning, never a plain "Saved".
        const warn = opts.warnAfter?.(result.value, opts.isRepeat === true) ?? null;
        const text = warn ?? (typeof opts.success === 'function' ? opts.success(result.value) : opts.success);
        setNotice(
          fresh
            ? { intent: warn ? 'warning' : 'success', text }
            : { intent: 'warning', text: `${text} — but the page could not refresh.`, action: { label: 'Reload', run: () => void reload() } }
        );
        opts.after?.(result.value, fresh, opts.isRepeat === true);
        return true;
      }
      const f = result.failure;
      // A refused note (400, before any read): nothing was written and the form still holds everything, so only the Note box says so.
      if (opts.noteField && isNoteRefusal(f)) {
        setBusy(false);
        setNoteFault({ where: opts.noteField, message: noteRefusalMessage(f), lineId: opts.noteLine });
        return false;
      }
      // A 403 turns the page read-only, except for a write that answers it in its field (Set firm: the 403 is about the CHOSEN firm, not the invoice).
      // A 403 whose rights check the server could not make says nothing about the reviewer's rights: the form stays, to be sent again.
      const refused = f.status === 403 && !isRightsUnanswered(f);
      if (refused && !opts.inField) setRefused403(true);
      const ordinaryText = (opts.failureText ?? writeFailureMessage)(f);
      const text = opts.isRepeat ? repeatFailureMessage(f, ordinaryText) : ordinaryText;
      const incomplete = isIncomplete(f);
      const repeatAgain = opts.isRepeat === true && isRetryableRepeatFailure(f);
      // 503 incomplete: part of the change was saved. Show the server's state (the page still shows the old one) before offering Repeat.
      const inField = opts.inField && !opts.isRepeat && !incomplete ? opts.inField : null;
      // A 409 (another user may have set the firm) and no answer at all (the write may have landed) re-read the review, so what is true shows.
      if (incomplete || (inField && (f.status === 409 || f.status === 0))) await reload();
      if (!alive.current) return false;
      setBusy(false);
      if (inField) {
        inField(text);
        return false;
      }
      // An ordinary refusal stays in its form so nothing is lost. A 409 (the invoice or line changed) cannot be fixed in the form: the page
      // notice offers Reload instead. EB-D-185: a 409 firm_missing is an ordinary refusal - nothing changed, so there is nothing to reload: the
      // dialog stays open with what the reviewer typed and shows the server's sentence, and the page notice (a decision made in the pane)
      // shows it with no Reload.
      const firmFirst = isFirmFirst(f) || (opts.staysInDialog?.(f) ?? false);
      if (opts.inDialog && !incomplete && !refused && (f.status !== 409 || firmFirst)) {
        setDialogError(text);
        return false;
      }
      // A Repeat has no form of its own (it was closed); do not close one the reviewer has opened since.
      if (!opts.isRepeat) opts.closeDialog?.();
      // A Repeat that failed without finishing (no answer, a 5xx, a 409 busy or changed) repeats the closure that just ran: the first Repeat
      // already chose the route, and such a failure carries no committed ids to choose it again from.
      const again = repeatAgain ? call : opts.repeatCall ? opts.repeatCall(f) : call;
      const action: Notice['action'] = incomplete || repeatAgain
        ? { label: 'Repeat', run: () => void runWrite(again, { ...opts, inDialog: false, isRepeat: true }) }
        : f.status === 409 && !firmFirst
          ? { label: 'Reload', run: () => void reload() }
          : undefined;
      setNotice({ intent: 'error', text, action });
      return false;
    },
    [reload]
  );

  // ── Writes ────────────────────────────────────────────────────────────────

  const decide = (line: ReviewLine, d: PaneDecision) => {
    const decisionId = newDecisionId();
    // A new submit is a new decision id, with the note as typed now. Repeat (after a 503) is this same closure, so it resends this id and this note.
    void runWrite(() => api.decideLine(invoiceId, line.id, { decisionId, ...d }), {
      success: `Saved · ${decisionWords(d, line)}`,
      noteField: 'pane',
      noteLine: line.id,
      after: (_, fresh) => {
        // Move on to the next line to decide, from the server's fresh state.
        const next = fresh ? nextToDecide(fresh.lines, line.id) : null;
        setSelectedLineId(next?.id ?? null);
        setSelectedField(null);
      },
    });
  };

  const acceptClean = () => {
    const decisionId = newDecisionId();
    void runWrite(() => api.acceptClean(invoiceId, decisionId), {
      success: 'Saved · Clean lines accepted',
      // The lines that were written are no longer Clean, so the same route would apply nothing and answer 200. Repeat through the
      // multi-line route with the same decision id and the committed ids (the server's recovery contract).
      repeatCall: f =>
        f.committedLineIds.length > 0
          ? () =>
              api.decideLines(invoiceId, {
                decisionId,
                action: 'accept',
                reason: null,
                lines: f.committedLineIds.map(id => ({ lineId: id, approvedAmount: null })),
              })
          : () => api.acceptClean(invoiceId, decisionId),
    });
  };

  /**
   * Set firm (095d-3): one write through `runWrite` (busy, the re-read, the 503 incomplete Repeat). The server gives the invoice the firm's next
   * tracking number and queues the rules re-run; the page then re-reads the approval state once, and the firm-gate poll (ISS-014) unlocks the
   * page when the re-run finishes. Nothing here checks the firm: an invoice that already has one is refused by the server (409).
   */
  const submitFirm = (firmId: string) => {
    setFirmFault(null);
    void runWrite(() => api.setFirm(invoiceId, firmId), {
      success: r => setFirmSuccessWords(r),
      failureText: setFirmFailureMessage,
      inField: text => setFirmFault(text),
      after: () => {
        void Promise.resolve(refreshApproval?.()).catch(() => undefined);
      },
    });
  };

  /** The keys of the dialog drafts: one per dialog and target, so a draft is only offered back to the same form for the same lines or value. */
  const bulkKey = (r: BulkRequest) => `bulk:${r.action}:${r.lines.map(l => l.lineId).sort().join(',')}`;
  const correctKey = (t: CorrectTarget) => (t.lineId ? `correct:${t.lineId}:${t.field}` : 'correct:header');
  const confirmKey = (t: { line: ReviewLine; field: string }) => `confirm:${t.line.id}:${t.field}`;
  /**
   * The reviewer cancels a dialog. A dialog that stayed open after a refusal (a sentence or a Note-box message is showing) still holds what
   * was sent, and the cancel keeps it for the next opening; a cancel with nothing refused drops any draft (review round 2).
   */
  const cancelDraft = (key: string) => {
    if (dialogError === null && noteFault?.where !== 'dialog') {
      drafts.current.delete(key);
      unsureSends.current.delete(key);
      // The header dialog's unsure sends are kept per field (`correct:header:<field>`): all of them go with its draft.
      for (const k of [...unsureSends.current]) if (k.startsWith(`${key}:`)) unsureSends.current.delete(k);
    }
  };
  /**
   * A send of the dialog `key`, noting when it comes back UNSURE so a later "already applied" is read correctly: no answer at all (status 0), or
   * a 503 `incomplete` (the row is committed WITH its note before the failing step). A plain 503 that saved nothing is not unsure (review round 3).
   */
  const trackUnsure =
    <T,>(key: string, call: () => Promise<ApiResult<T>>) =>
    async (): Promise<ApiResult<T>> => {
      const r = await call();
      if (!r.ok && (r.failure.status === 0 || (r.failure.status === 503 && isIncomplete(r.failure)))) unsureSends.current.add(key);
      return r;
    };

  const submitBulk = (request: BulkRequest, reason: string | null, note?: string) => {
    const decisionId = newDecisionId();
    const key = bulkKey(request);
    drafts.current.set(key, { reason: reason ?? '', note: note ?? '' });
    void runWrite(
      () =>
        api.decideLines(invoiceId, {
          decisionId,
          action: request.action,
          reason,
          lines: request.lines.map(l => ({ lineId: l.lineId, approvedAmount: request.action === 'reduce' ? l.approvedAmount : null })),
          ...noteMember(note),
        }),
      {
        success: `Saved · ${request.lines.length} ${request.lines.length === 1 ? 'line' : 'lines'} ${request.action === 'accept' ? 'accepted' : request.action === 'disallow' ? 'disallowed' : 'reduced'}`,
        inDialog: true,
        noteField: 'dialog',
        staysInDialog: staysInNoteDialog,
        closeDialog: () => setBulk(null),
        after: (_, __, isRepeat) => {
          drafts.current.delete(key);
          if (!isRepeat) setBulk(null);
          setChecked(prev => new Set([...prev].filter(id => !request.lines.some(l => l.lineId === id))));
        },
      }
    );
  };

  const submitCorrection = (target: CorrectTarget, field: string, value: string, note?: string) => {
    const request = { field, value, confirm: false, ...noteMember(note) };
    const label = target.lineId ? target.label : (HEADER_FIELDS.find(h => h.field === field)?.label ?? field);
    const key = correctKey(target);
    // The header dialog corrects one of several fields under ONE draft key: an unsure send is remembered for the field it sent.
    const unsureKey = target.lineId ? key : `${key}:${field}`;
    drafts.current.set(key, { field, value, note: note ?? '' });
    void runWrite(
      trackUnsure(unsureKey, () => (target.lineId ? api.correctLine(invoiceId, target.lineId, request) : api.correctHeader(invoiceId, request))),
      {
        success: `Saved · ${label} corrected${target.lineSequence ? ` on line ${target.lineSequence}` : ''}; the rules ran again`,
        inDialog: true,
        noteField: 'dialog',
        staysInDialog: staysInNoteDialog,
        // The server found the correction already in place (another reviewer's, or this one's earlier send) and stored no note: say so, on a
        // FIRST send only. After a Repeat or a resend that followed an unsure answer, the earlier send saved the row with its note.
        warnAfter: (v, isRepeat) =>
          note !== undefined && v.alreadyApplied && !isRepeat && !unsureSends.current.has(unsureKey)
            ? 'Already corrected to this value; the note was not saved.'
            : null,
        closeDialog: () => setCorrect(null),
        after: (_, __, isRepeat) => {
          drafts.current.delete(key);
          unsureSends.current.delete(unsureKey);
          if (!isRepeat) setCorrect(null);
        },
      }
    );
  };

  /** One requestId per opened form (C1). It stays with the form for every send, and with the Repeat closure after a 503 incomplete. */
  const openAddLine = () => {
    setDialogError(null);
    setAddLine({ requestId: newDecisionId() });
  };

  const submitAddLine = (requestId: string, form: AddLineForm) => {
    const built = buildAddLineRequest(form, requestId);
    if (!built.ok) {
      // A value that is not a number cannot be sent as one; every rule the server owns is the server's to refuse.
      setDialogError(built.message);
      return;
    }
    const request = built.request;
    void runWrite(() => api.addLine(invoiceId, request), {
      success: 'Saved · Line added for your decision; the rules ran again',
      inDialog: true,
      closeDialog: () => setAddLine(null),
      failureText: addLineFailureMessage,
      staysInDialog: staysInAddLineForm,
      after: (added, fresh, isRepeat) => {
        if (!isRepeat) setAddLine(null);
        // Show the new line (from the server's fresh state) so it can be decided next.
        if (fresh?.lines.some(l => l.id === added.lineId)) {
          setSelectedLineId(added.lineId);
          setSelectedField(null);
          setTab('review');
        }
      },
    });
  };

  /** Confirm as read: opens the small form that carries the optional note (task 095f-2ui); the send is `submitConfirm`. */
  const confirmValue = (line: ReviewLine, field: string) => {
    setDialogError(null);
    setNoteFault(null);
    setConfirming({ line, field });
  };

  const submitConfirm = (target: { line: ReviewLine; field: string }, note?: string) => {
    const { line, field } = target;
    const key = confirmKey(target);
    drafts.current.set(key, { note: note ?? '' });
    void runWrite(trackUnsure(key, () => api.correctLine(invoiceId, line.id, { field, value: null, confirm: true, ...noteMember(note) })), {
      success: `Saved · ${fieldLabel(field)} on line ${line.sequence} confirmed as read`,
      inDialog: true,
      noteField: 'dialog',
      staysInDialog: staysInNoteDialog,
      // The server found it already confirmed and stored no note: say so, on a FIRST send only (see the correction above).
      warnAfter: (v, isRepeat) =>
        note !== undefined && v.alreadyApplied && !isRepeat && !unsureSends.current.has(key) ? 'Already confirmed; the note was not saved.' : null,
      closeDialog: () => setConfirming(null),
      after: (_, __, isRepeat) => {
        drafts.current.delete(key);
        unsureSends.current.delete(key);
        if (!isRepeat) setConfirming(null);
      },
    });
  };

  const openCorrect = (line: ReviewLine, field: string) => {
    setDialogError(null);
    setNoteFault(null);
    const label = CODE_LABEL[field] ?? fieldLabel(field);
    setCorrect({
      lineId: line.id,
      lineSequence: line.sequence,
      field,
      label,
      asRead: wireValue(line, field) || null,
      initial: wireValue(line, field),
    });
    if (line.fields[field]?.box) setSelectedField(field);
  };

  const openHeaderCorrect = () => {
    setDialogError(null);
    setNoteFault(null);
    setCorrect({ lineId: null, lineSequence: null, field: HEADER_FIELDS[0].field, label: HEADER_FIELDS[0].label, asRead: null, initial: '' });
  };

  const openBulk = (action: 'accept' | 'disallow') => {
    setDialogError(null);
    setNoteFault(null);
    const picked = lines.filter(l => checkedIds.includes(l.id));
    setBulk({
      action,
      title: `${action === 'accept' ? 'Accept' : 'Disallow'} ${picked.length} selected ${picked.length === 1 ? 'line' : 'lines'}`,
      lines: picked.map(l => ({ lineId: l.id, sequence: l.sequence, billed: l.amount, approvedAmount: null })),
    });
  };

  const openApply = (group: RuleGroup, plan: SuggestionPlan) => {
    setDialogError(null);
    setNoteFault(null);
    setBulk({
      action: plan.action,
      title: `Apply the ${group.label} suggestion to ${plan.lines.length} ${plan.lines.length === 1 ? 'line' : 'lines'}`,
      lines: plan.lines.map(pl => {
        const l = lines.find(x => x.id === pl.lineId)!;
        return { lineId: pl.lineId, sequence: l.sequence, billed: l.amount, approvedAmount: pl.approvedAmount };
      }),
      skipped: plan.skipped,
    });
  };

  // ── The PDF ───────────────────────────────────────────────────────────────

  const pdfFileId = review?.invoicePdfFileId ?? null;
  const loadPdf = React.useCallback(async (): Promise<PdfBytes> => {
    if (!pdfFileId) throw new Error('No invoice PDF.');
    const r = await api.fetchFile(pdfFileId);
    if (!r.ok) throw new Error(writeFailureMessage(r.failure));
    return r.value;
  }, [api, pdfFileId]);
  const highlight = React.useMemo(() => highlightFor(selectedLine, selectedField), [selectedLine, selectedField]);

  // ── Command bar ───────────────────────────────────────────────────────────

  /**
   * The page's own commands, in the order the bar shows them. Access hides a command (`visible`), never disables it (owner D1, EB-D-269); a
   * passing state disables it: a write is out, or the invoice needs its firm first. With rows ticked, Accept all clean lines gives way to the
   * ticked-rows commands and Clear selection, each counting the ticked lines (including any a filter now hides).
   */
  function buildPageActions(r: InvoiceReview): RecordCommandBarAction[] {
    const ticked = checkedIds.length;
    const passing = busy || firmNeeded;
    const AcceptIcon = RECORD_ACTION_ICONS.accept;
    const DisallowIcon = RECORD_ACTION_ICONS.disallow;
    const ClearIcon = RECORD_ACTION_ICONS.clearSelection;
    const EditIcon = RECORD_ACTION_ICONS.edit;
    const AddIcon = RECORD_ACTION_ICONS.add;
    const acceptCleanLabel = `Accept all clean lines (${cleanCount})`;
    const acceptSelectedLabel = `Accept selected (${ticked})…`;
    const disallowSelectedLabel = `Disallow selected (${ticked})…`;
    return [
      {
        id: 'accept-clean',
        label: acceptCleanLabel,
        tooltip: acceptCleanLabel,
        icon: <AcceptIcon />,
        onClick: acceptClean,
        visible: canWrite && ticked === 0,
        disabled: passing || cleanCount === 0,
        testId: 'accept-clean',
      },
      {
        id: 'bulk-accept',
        label: acceptSelectedLabel,
        tooltip: acceptSelectedLabel,
        icon: <AcceptIcon />,
        onClick: () => openBulk('accept'),
        visible: canWrite && ticked > 0,
        disabled: passing,
        testId: 'bulk-accept',
      },
      {
        id: 'bulk-disallow',
        label: disallowSelectedLabel,
        tooltip: disallowSelectedLabel,
        icon: <DisallowIcon />,
        onClick: () => openBulk('disallow'),
        visible: canWrite && ticked > 0,
        disabled: passing,
        testId: 'bulk-disallow',
      },
      {
        id: 'clear-selection',
        label: 'Clear selection',
        tooltip: 'Clear selection',
        icon: <ClearIcon />,
        onClick: () => setChecked(new Set()),
        visible: canWrite && ticked > 0,
        testId: 'clear-selection',
      },
      {
        id: 'correct-header',
        label: 'Correct an invoice value…',
        tooltip: 'Correct an invoice value…',
        icon: <EditIcon />,
        onClick: openHeaderCorrect,
        visible: canWrite,
        disabled: passing,
        testId: 'correct-header',
      },
      {
        id: 'add-line',
        label: 'Add line…',
        tooltip: 'Add line…',
        icon: <AddIcon />,
        onClick: openAddLine,
        visible: canAddLine(r, refused403),
        disabled: passing,
        testId: 'add-line',
      },
    ];
  }

  // ── Render ────────────────────────────────────────────────────────────────

  if (!review) {
    if (loadFailure) {
      return (
        <div className={s.centered} data-testid="review-load-error">
          <Text weight="semibold">Unable to open the invoice</Text>
          <Text>{loadFailureMessage(loadFailure)}</Text>
          {loadFailure.errorCode !== 'ebilling.disabled' && (
            <Button appearance="primary" onClick={() => void reload()}>
              Retry
            </Button>
          )}
        </div>
      );
    }
    return (
      <div className={s.centered} data-testid="review-loading">
        <Spinner label="Loading the invoice…" />
      </div>
    );
  }

  const h = review.header;
  const status = invoiceStatusView(h);
  const slotCtx: ReviewSlotContext = { review, canWrite, reload };
  const core = h.coreRecord;
  const pageActions = buildPageActions(review);
  // The end of the command bar: the page's "Saving…" while a write is out (it used to sit in the footer).
  const trailing = busy ? <Spinner size="tiny" label="Saving…" /> : null;
  const totals = review.totals;
  const activeTab = tab === 'review' || paneTabs.some(t => t.value === tab) ? tab : 'review';

  const documentView = !pdfFileId ? (
    <div className={s.docMessage} data-testid="no-pdf">
      This invoice has no PDF that can be shown yet.
    </div>
  ) : (
    <PdfHighlightViewer
      loadData={loadPdf}
      documentName={h.firmInvoiceNumber ? `Invoice ${h.firmInvoiceNumber}` : 'Invoice'}
      highlight={highlight}
      ariaLabel="Invoice document"
    />
  );

  return (
    <div className={s.page} data-testid="invoice-review">
      <div className={s.commandBar} data-testid="command-bar">
        {commandBar ? (
          commandBar({ ...slotCtx, pageActions, trailing })
        ) : (
          <RecordCommandBar variant="labelled" ariaLabel="Invoice actions" actions={pageActions} trailing={trailing} />
        )}
      </div>

      <RecordFormHeader
        title={`${firmEditable ? '' : `${h.firm?.name ?? 'Unknown firm'} · `}Invoice ${h.firmInvoiceNumber ?? '—'}`}
        titleTestId="review-title"
        status={status}
        subtitle={h.trackingNumber ?? undefined}
        fields={[
          ...(core
            ? [
                {
                  id: 'core',
                  label: CORE_KIND_LABEL[core.type] ?? core.type,
                  value: (
                    <Link
                      onClick={() => openRecord?.(CORE_ENTITY[core.type] ?? core.type, core.id)}
                      disabled={!openRecord || !CORE_ENTITY[core.type]}
                      data-testid="core-link"
                    >
                      {core.name ?? core.id} ›
                    </Link>
                  ),
                },
              ]
            : []),
          { id: 'period', label: 'Period', value: `${shortDate(h.periodStart)} – ${shortDate(h.periodEnd)}` },
          { id: 'invoice-date', label: 'Invoice date', value: shortDate(h.invoiceDate) },
        ]}
      >
        {firmEditable && <SetFirmField api={api} core={core} busy={busy} onSet={submitFirm} onChoose={() => setFirmFault(null)} />}
        {headerExtras?.(slotCtx)}
      </RecordFormHeader>

      <div className={s.banners}>
        {firmFault && (
          <MessageBar intent="error" data-testid="set-firm-fault">
            <MessageBarBody>{firmFault}</MessageBarBody>
            <MessageBarActions
              containerAction={
                <Button appearance="transparent" size="small" aria-label="Dismiss" onClick={() => setFirmFault(null)}>
                  ×
                </Button>
              }
            />
          </MessageBar>
        )}
        {banners?.(slotCtx)}
        {canWrite && firmNeeded && (
          <MessageBar intent="warning" data-testid="firm-first-notice">
            <MessageBarBody>{FIRM_FIRST_WORDS}</MessageBarBody>
          </MessageBar>
        )}
        <ProcedureChangeNotice change={review.procedureChange} />
        {access.reason && (
          <MessageBar intent="info" data-testid="readonly-notice">
            <MessageBarBody>{access.reason}</MessageBarBody>
          </MessageBar>
        )}
        {notice && (
          <MessageBar intent={notice.intent} data-testid="notice" data-intent={notice.intent}>
            <MessageBarBody>{notice.text}</MessageBarBody>
            <MessageBarActions
              containerAction={
                <Button appearance="transparent" size="small" aria-label="Dismiss" onClick={() => setNotice(null)}>
                  ×
                </Button>
              }
            >
              {notice.action && (
                <Button size="small" onClick={notice.action.run} disabled={busy} data-testid={`notice-${notice.action.label.toLowerCase()}`}>
                  {notice.action.label}
                </Button>
              )}
            </MessageBarActions>
          </MessageBar>
        )}
      </div>

      <div className={s.strip} aria-label="Totals">
        <Stat label="Billed" value={money(totals.billed)} testId="total-billed" />
        <Stat label="Line adjustments" value={adjustmentMoney(totals.lineAdjustments)} testId="total-line-adj" />
        <Stat label="Invoice adjustments" value={adjustmentMoney(totals.invoiceAdjustments)} testId="total-invoice-adj" />
        <Stat label="Approved total" value={money(totals.approved)} big testId="total-approved" />
      </div>

      <div className={s.main} ref={panes.containerRef as React.RefObject<HTMLDivElement>}>
        <div style={{ width: panes.primaryWidth, display: 'flex', minWidth: 0 }}>
          <div className={s.card} style={{ flex: 1 }} ref={gridRef}>
            <div className={s.toolbar}>
              <div className={s.cards}>
                <MetricCardRow layout="wide" ariaLabel="Line filters" className={s.cardsRow} cards={cards} />
              </div>
              {(resolvedFilter !== 'all' || (columnFiltersOn && view === 'lines')) && (
                <Caption1 className={s.muted} data-testid="showing-count">
                  Showing {view === 'lines' ? gridLines.length : shown.length} of {lines.length} ·{' '}
                  <Link
                    onClick={() => {
                      setFilter('all');
                      setColumnFilters({});
                    }}
                  >
                    Show all
                  </Link>
                </Caption1>
              )}
              <TabList size="small" selectedValue={view} onTabSelect={(_, d) => setView(d.value as View)} aria-label="View">
                <Tab value="lines">Lines</Tab>
                <Tab value="rules" data-testid="tab-by-rule">
                  By rule
                </Tab>
              </TabList>
              {!panes.isDetailVisible && (
                <Button
                  className={s.showPane}
                  appearance="subtle"
                  icon={<PanelRightExpand20Regular />}
                  aria-label="Show row details"
                  title="Show row details"
                  data-testid="show-row-details"
                  ref={showPaneRef}
                  onClick={() => togglePane(true)}
                />
              )}
            </div>
            {view === 'lines' ? (
              <LinesGrid
                lines={gridLines}
                checked={checked}
                onCheck={onCheck}
                canTick={canWrite}
                selectedLineId={selectedLineId}
                selectedField={selectedField}
                onSelect={onSelect}
                sort={sort}
                onSortChange={setSort}
                filters={columnFilters}
                onFiltersChange={setColumnFilters}
                theme={theme}
              />
            ) : (
              <RuleGroups lines={shown} canWrite={canWrite} busy={busy || firmNeeded} onSelectLine={id => onSelect(id, null)} onApply={openApply} />
            )}
          </div>
        </div>
        {/* Hidden, the pane stays mounted (display none): an unsaved decision, its dirty report to the Console and the loaded PDF survive. */}
        {panes.isDetailVisible && <PanelSplitter {...panes.splitterHandlers} isDragging={panes.isDragging} currentRatio={panes.currentRatio} />}
        <div
          className={s.card}
          style={{ width: panes.detailWidth, display: panes.isDetailVisible ? undefined : 'none' }}
          data-testid="row-details-pane"
          aria-hidden={!panes.isDetailVisible || undefined}
        >
          <div className={s.paneHead}>
            <TabList className={s.paneTabs} size="small" selectedValue={activeTab} onTabSelect={(_, d) => setTab(String(d.value))}>
              <Tab value="review">Review</Tab>
              {paneTabs.map(t => (
                <Tab key={t.value} value={t.value}>
                  {t.label}
                </Tab>
              ))}
            </TabList>
            <Button
              appearance="subtle"
              icon={<PanelRightContract20Regular />}
              aria-label="Hide row details"
              title="Hide row details"
              data-testid="hide-row-details"
              ref={hidePaneRef}
              onClick={() => togglePane(false)}
            />
          </div>
          {activeTab === 'review' ? (
            <div className={s.paneBody} ref={stack.containerRef as React.RefObject<HTMLDivElement>}>
              <div className={s.paneTop} style={{ flexBasis: `${(stack.ratio * 100).toFixed(1)}%` }} data-testid="row-details-top">
                <LineReviewPane
                  line={selectedLine}
                  invoiceFindings={review.invoiceFindings}
                  canWrite={canWrite}
                  busy={busy}
                  firmNeeded={firmNeeded}
                  corrections={selectedLine ? corrections.filter(c => c.lineId === selectedLine.id) : []}
                  toDecideCount={toDecideCount}
                  noteError={noteFault?.where === 'pane' && noteFault.lineId === selectedLine?.id ? noteFault.message : null}
                  onNoteEdit={() => setNoteFault(null)}
                  onStart={() => {
                    const first = nextToDecide(lines, null);
                    if (first) onSelect(first.id, null);
                  }}
                  onDecide={d => selectedLine && decide(selectedLine, d)}
                  onCorrect={field => selectedLine && openCorrect(selectedLine, field)}
                  onConfirm={field => selectedLine && confirmValue(selectedLine, field)}
                  onShowField={field => setSelectedField(field)}
                />
              </div>
              <PanelSplitter
                {...stack.splitterHandlers}
                orientation="horizontal"
                ariaLabel="Resize row details and document"
                isDragging={stack.isDragging}
                currentRatio={stack.ratio}
              />
              <div className={s.paneDoc}>{documentView}</div>
            </div>
          ) : (
            <div className={s.paneScroll}>{paneTabs.find(t => t.value === activeTab)?.render({ review, line: selectedLine })}</div>
          )}
        </div>
      </div>

      {correct && (
        <CorrectValueModal
          target={correct}
          busy={busy}
          error={dialogError}
          noteError={noteFault?.where === 'dialog' ? noteFault.message : null}
          onNoteEdit={() => setNoteFault(null)}
          draft={drafts.current.get(correctKey(correct))}
          onClose={() => {
            cancelDraft(correctKey(correct));
            setCorrect(null);
          }}
          onSubmit={(field, value, note) => submitCorrection(correct, field, value, note)}
        />
      )}
      {confirming && (
        <ConfirmValueModal
          target={{ lineSequence: confirming.line.sequence, label: fieldLabel(confirming.field), asRead: wireValue(confirming.line, confirming.field) || null }}
          busy={busy}
          error={dialogError}
          noteError={noteFault?.where === 'dialog' ? noteFault.message : null}
          onNoteEdit={() => setNoteFault(null)}
          draft={drafts.current.get(confirmKey(confirming))}
          onClose={() => {
            cancelDraft(confirmKey(confirming));
            setConfirming(null);
          }}
          onSubmit={note => submitConfirm(confirming, note)}
        />
      )}
      {addLine && (
        <AddLineModal
          busy={busy}
          error={dialogError}
          onClose={() => setAddLine(null)}
          onSubmit={form => submitAddLine(addLine.requestId, form)}
        />
      )}
      {bulk && (
        <BulkDecisionModal
          request={bulk}
          busy={busy}
          error={dialogError}
          noteError={noteFault?.where === 'dialog' ? noteFault.message : null}
          onNoteEdit={() => setNoteFault(null)}
          draft={drafts.current.get(bulkKey(bulk))}
          onClose={() => {
            cancelDraft(bulkKey(bulk));
            setBulk(null);
          }}
          onSubmit={(reason, note) => submitBulk(bulk, reason, note)}
        />
      )}
    </div>
  );
}
