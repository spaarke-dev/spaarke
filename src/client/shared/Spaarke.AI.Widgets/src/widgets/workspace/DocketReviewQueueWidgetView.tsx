/**
 * DocketReviewQueueWidgetView - the docket review queue (spaarke-rules-engine-r1 task 600, FR-36, NFR-13): the waiting suggestions with
 * their filters, the review card of the one picked, and the docket administrators' list of what needs attention.
 *
 * Access is the server's. The queue lists only what the person may see; the administrators' view does not appear when its route refuses
 * the person, and says any other failure of its read; a user who is not internal is told that and sees nothing else. The screen counts
 * nothing and guesses nothing about what is not listed. A list that says something may be missing from it does not also say that no
 * suggestion is waiting, or that nothing needs attention.
 *
 * Above the queue stand the person's notices about suggestions (`DocketReviewQueueWidgetNotices`). They are read on their own: the queue
 * does not wait for them and does not depend on them.
 *
 * While a decision is being sent there is no way out of the card from here (Back, Escape); should the view go anyway, a decision that
 * was not taken is said above the list and above an open card. A typed correction is not dropped without asking, and its card
 * is open again when the view comes back.
 *
 * A row whose reviewer no longer matches the reviewer filter is not listed. Where the open card cannot tell whether "Me" still matches, the
 * queue is read again on the way back.
 *
 * The list reads on by continuation as its end comes into view (ADR-051: no pager). ADR-021: Fluent v9 and tokens only. ADR-012:
 * everything outside comes through `ReviewHost`. React 19, NOT PCF-safe.
 */
import * as React from 'react';
import {
  Badge,
  Button,
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  Select,
  Spinner,
  Tab,
  TabList,
  Text,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { ConfirmModal, thinScrollbarStyle } from '@spaarke/ui-components';
import {
  CODE_INTERNAL_ONLY,
  CODE_INVALID_CONTINUATION,
  CODE_UNAVAILABLE,
  EMPTY_ATTENTION_TEXT,
  EMPTY_QUEUE_TEXT,
  INCOMPLETE_TEXT,
  LIST_EXPIRED_TEXT,
  NEEDS_REVIEWER_TEXT,
  NOT_ALL_SHOWN_TEXT,
  NO_FILTERS,
  REVIEWER_ASSIGNED_TEXT,
  ageLabel,
  bandLabel,
  caseHasCard,
  caseReason,
  caseText,
  channelLabel,
  isDecided,
  readFailureText,
  statusLabel,
  type AttentionCase,
  type ReviewBandFilter,
  type ReviewCard,
  type ReviewDisposition,
  type ReviewFailure,
  type ReviewFilters,
  type ReviewQueueItem,
  type ReviewReviewerFilter,
} from './DocketReviewQueueWidgetModel';
import { useName, type ReviewNames } from './DocketReviewQueueWidgetNames';
import { usePagedList, type PagedList } from './DocketReviewQueueWidgetPaging';
import { DocketReviewCard, OPEN_RIGHT_LABEL, type NotSavedDecision, type ReviewHost } from './DocketReviewCard';
import { forgetDraft, suggestionToResume } from './DocketReviewQueueWidgetDrafts';
import { forgetNotSaved, keepNotSaved, useNotSaved } from './DocketReviewQueueWidgetNotSaved';
import { NoticeList, useReviewNotices } from './DocketReviewQueueWidgetNotices';
import { announceNoticesChanged } from './noticesChanged';

export const QUEUE_TAB_LABEL = 'Queue';
export const ATTENTION_TAB_LABEL = 'Needs attention';
export const BACK_LABEL = 'Back to the list';
export const REFRESH_LABEL = 'Refresh';
export const NO_MATCH_TEXT = 'No suggestions match these filters.';
export const OPEN_SUGGESTION_LABEL = 'Open the suggestion';
export const OPEN_TASK_LABEL = 'Open task';
export const CLOSE_MESSAGE_LABEL = 'Close message';
export const READ_FROM_START_LABEL = 'Read again from the start';
export const LEAVE_LABEL = 'Leave without saving';
export const KEEP_TYPING_LABEL = 'Keep typing';
export const RECORD_NOT_OPENED_TEXT = 'The record could not be opened.';

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    width: '100%',
    height: '100%',
    minWidth: 0,
    minHeight: 0,
    backgroundColor: tokens.colorNeutralBackground1,
    color: tokens.colorNeutralForeground1,
  },
  toolbar: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    justifyContent: 'space-between',
    columnGap: tokens.spacingHorizontalM,
    paddingTop: tokens.spacingVerticalS,
    paddingLeft: tokens.spacingHorizontalL,
    paddingRight: tokens.spacingHorizontalL,
  },
  body: {
    flex: '1 1 auto',
    minWidth: 0,
    minHeight: 0,
    overflowY: 'auto',
    overflowX: 'hidden',
    boxSizing: 'border-box',
    paddingTop: tokens.spacingVerticalM,
    paddingLeft: tokens.spacingHorizontalL,
    paddingRight: tokens.spacingHorizontalL,
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalM,
    ...thinScrollbarStyle,
  },
  /** Children keep their own height, so that the body scrolls instead of squeezing them. */
  keep: { flexShrink: 0, minWidth: 0 },
  filters: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'flex-end',
    columnGap: tokens.spacingHorizontalM,
    rowGap: tokens.spacingVerticalS,
    flexShrink: 0,
  },
  narrow: { width: '120px', minWidth: 0 },
  list: {
    listStyleType: 'none',
    margin: 0,
    padding: 0,
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalS,
    flexShrink: 0,
  },
  row: {
    width: '100%',
    minWidth: 0,
    justifyContent: 'flex-start',
    textAlign: 'left',
    fontWeight: tokens.fontWeightRegular,
  },
  rowBody: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'flex-start',
    rowGap: tokens.spacingVerticalXXS,
    minWidth: 0,
    overflowWrap: 'anywhere',
  },
  line: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    columnGap: tokens.spacingHorizontalS,
    rowGap: tokens.spacingVerticalXXS,
  },
  caseItem: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalXS,
    paddingTop: tokens.spacingVerticalS,
    paddingBottom: tokens.spacingVerticalS,
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
    borderRadius: tokens.borderRadiusMedium,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    overflowWrap: 'anywhere',
  },
  meta: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
});

const QueueRow: React.FC<{ item: ReviewQueueItem; names: ReviewNames; onOpen: (id: string) => void }> = ({
  item,
  names,
  onOpen,
}) => {
  const styles = useStyles();
  const typeName = useName(item.actionTypeCode, () => names.type(item.actionTypeCode));
  const rightName = useName(item.rightId, () => names.right(item.rightId));
  const ownerName = useName(item.ownerId, () => names.user(item.ownerId as string));
  const status = statusLabel(item.status);
  const reviewer = item.needsOwner
    ? NEEDS_REVIEWER_TEXT
    : ownerName
      ? `Reviewer: ${ownerName}`
      : item.ownerId
        ? REVIEWER_ASSIGNED_TEXT
        : null;

  return (
    <li data-testid="docket-review-row">
      <Button
        appearance="outline"
        className={styles.row}
        data-candidate={item.candidateId}
        onClick={() => onOpen(item.candidateId)}
      >
        <span className={styles.rowBody}>
          <span className={styles.line}>
            <Text weight="semibold">{typeName ?? item.actionTypeCode}</Text>
            <Badge appearance="filled" color={item.band === 'red' ? 'danger' : 'warning'} shape="rounded">
              {bandLabel(item.band)}
            </Badge>
            {status ? (
              <Badge appearance="outline" color="informative" shape="rounded">
                {status}
              </Badge>
            ) : null}
          </span>
          <Text>{rightName ?? 'IP right'}</Text>
          <Text className={styles.meta}>
            {[`Office date ${item.officeDate}`, ageLabel(item.ageDays), item.channels.map(channelLabel).join(', ')]
              .filter(Boolean)
              .join(' · ')}
          </Text>
          {reviewer ? <Text weight={item.needsOwner ? 'semibold' : 'regular'}>{reviewer}</Text> : null}
        </span>
      </Button>
    </li>
  );
};

const CaseRow: React.FC<{ item: AttentionCase; host: ReviewHost; onOpen: (id: string) => void }> = ({
  item,
  host,
  onOpen,
}) => {
  const styles = useStyles();
  const rightName = useName(item.rightId, () => host.names.right(item.rightId));
  const reason = caseReason(item);
  const candidateId = caseHasCard(item.kind) ? item.candidateId : null;
  const { taskId } = item;
  return (
    <li className={styles.caseItem} data-testid="docket-attention-case">
      <Text weight="semibold">{rightName ?? 'IP right'}</Text>
      <Text>{caseText(item.kind, item.reason)}</Text>
      {reason ? <Text className={reason.support ? styles.meta : undefined}>{reason.text}</Text> : null}
      <div className={styles.line}>
        {host.openRecord && taskId ? (
          <Button size="small" onClick={() => host.openRecord?.('sprk_event', taskId)}>
            {OPEN_TASK_LABEL}
          </Button>
        ) : null}
        {host.openRecord ? (
          <Button size="small" onClick={() => host.openRecord?.('sprk_ipright', item.rightId)}>
            {OPEN_RIGHT_LABEL}
          </Button>
        ) : null}
        {candidateId !== null ? (
          <Button size="small" data-candidate={candidateId} onClick={() => onOpen(candidateId)}>
            {OPEN_SUGGESTION_LABEL}
          </Button>
        ) : null}
      </div>
    </li>
  );
};

/** The end of a list: the next page, its failure, or nothing more. */
function ListEnd<I>({ list }: { list: PagedList<I> }): React.ReactElement | null {
  const styles = useStyles();
  if (list.phase !== 'ready') return null;
  if (list.failure) {
    // Expired a second time: the list is read from the start only when the person asks.
    const expired = list.failure.code === CODE_INVALID_CONTINUATION;
    return (
      <MessageBar intent={expired ? 'info' : 'error'} className={styles.keep}>
        <MessageBarBody>{readFailureText(list.failure)}</MessageBarBody>
        <Button size="small" onClick={expired ? list.refresh : list.retryMore}>
          {expired ? READ_FROM_START_LABEL : 'Try again'}
        </Button>
      </MessageBar>
    );
  }
  if (list.continuation === null) return null;
  return (
    <div ref={list.sentinelRef} className={styles.keep} data-testid="docket-review-more">
      <Spinner size="tiny" aria-label="Reading more" />
    </div>
  );
}

/** A first page that could not be read. A feature that is off is said, not shown as an error. */
const ReadFailed: React.FC<{ failure: ReviewFailure; retry: () => void }> = ({ failure, retry }) => {
  const styles = useStyles();
  const off = failure.code === CODE_UNAVAILABLE;
  return (
    <MessageBar intent={off ? 'info' : 'error'} className={styles.keep}>
      <MessageBarBody>{readFailureText(failure)}</MessageBarBody>
      {off ? null : (
        <Button size="small" onClick={retry}>
          Try again
        </Button>
      )}
    </MessageBar>
  );
};

/** A decision that was not taken and was answered after its card had gone. */
const NotSavedMessage: React.FC<{
  notSaved: NotSavedDecision;
  names: ReviewNames;
  /** None while a card is open: the way to another suggestion is the list. */
  onOpen?: (id: string) => void;
}> = ({ notSaved, names, onOpen }) => {
  const styles = useStyles();
  const typeName = useName(notSaved.actionTypeCode, () => names.type(notSaved.actionTypeCode));
  const rightName = useName(notSaved.rightId, () => names.right(notSaved.rightId));
  return (
    <div className={styles.caseItem} role="alert" data-testid="docket-review-not-saved">
      <Text weight="semibold">
        {typeName ?? notSaved.actionTypeCode}, {rightName ?? 'IP right'}
      </Text>
      <Text>{notSaved.text}</Text>
      <div className={styles.line}>
        {onOpen ? (
          <Button size="small" onClick={() => onOpen(notSaved.candidateId)}>
            {OPEN_SUGGESTION_LABEL}
          </Button>
        ) : null}
        <Button size="small" onClick={() => forgetNotSaved(notSaved.candidateId)}>
          {CLOSE_MESSAGE_LABEL}
        </Button>
      </div>
    </div>
  );
};

const OFFICE = /^[A-Za-z]{2}$/;
const AGE = /^\d{1,5}$/;

const Filters: React.FC<{
  formRef: React.Ref<HTMLFormElement>;
  filters: ReviewFilters;
  canFilterMine: boolean;
  onChange: (filters: ReviewFilters) => void;
}> = ({ formRef, filters, canFilterMine, onChange }) => {
  const styles = useStyles();
  const [office, setOffice] = React.useState(filters.office);
  const [age, setAge] = React.useState(filters.minAgeDays);
  const officeValid = office === '' || OFFICE.test(office);
  const ageValid = age === '' || (AGE.test(age) && Number(age) <= 36500);

  return (
    <form
      ref={formRef}
      className={styles.filters}
      aria-label="Filters"
      onSubmit={event => {
        event.preventDefault();
        if (officeValid && ageValid) onChange({ ...filters, office: office.toUpperCase(), minAgeDays: age });
      }}
    >
      <Field label="Band">
        <Select value={filters.band} onChange={(_, d) => onChange({ ...filters, band: d.value as ReviewBandFilter })}>
          <option value="all">All</option>
          <option value="yellow">Yellow</option>
          <option value="red">Red</option>
        </Select>
      </Field>
      <Field label="Reviewer">
        <Select
          value={filters.reviewer}
          onChange={(_, d) => onChange({ ...filters, reviewer: d.value as ReviewReviewerFilter })}
        >
          <option value="anyone">Anyone</option>
          {canFilterMine ? <option value="me">Me</option> : null}
          <option value="none">Needs a reviewer</option>
        </Select>
      </Field>
      <Field label="Office" validationMessage={officeValid ? undefined : 'Enter two letters.'}>
        <Input className={styles.narrow} maxLength={2} value={office} onChange={(_, d) => setOffice(d.value)} />
      </Field>
      <Field label="Minimum age in days" validationMessage={ageValid ? undefined : 'Enter 0 to 36500.'}>
        <Input className={styles.narrow} inputMode="numeric" value={age} onChange={(_, d) => setAge(d.value)} />
      </Field>
      <Button type="submit" disabledFocusable={!officeValid || !ageValid}>
        Apply
      </Button>
    </form>
  );
};

export interface DocketReviewQueueWidgetViewProps {
  host: ReviewHost;
}

export const DocketReviewQueueWidgetView: React.FC<DocketReviewQueueWidgetViewProps> = ({ host }) => {
  const styles = useStyles();
  const { service, names, currentUserId } = host;
  const [filters, setFilters] = React.useState<ReviewFilters>(NO_FILTERS);
  const [tab, setTab] = React.useState<'queue' | 'attention'>('queue');
  const [selected, setSelected] = React.useState<string | null>(suggestionToResume);
  const [attentionAllowed, setAttentionAllowed] = React.useState(false);
  /** True while the open card's decision is being sent. */
  const [sending, setSending] = React.useState(false);
  /** True while the open card holds a typed correction. */
  const [typed, setTyped] = React.useState(false);
  const [askLeave, setAskLeave] = React.useState(false);
  /** The dialog is mounted from the first question on. */
  const leaveAsked = React.useRef(false);
  if (askLeave) leaveAsked.current = true;
  const [openFailed, setOpenFailed] = React.useState(false);
  const notSaved = useNotSaved();

  const list = usePagedList<ReviewQueueItem>(
    async continuation => {
      const result = await service.list(filters, currentUserId, continuation);
      if (!result.ok) return result;
      const { items, continuation: next, incomplete } = result.value;
      return { ok: true, value: { items, continuation: next, flag: incomplete } };
    },
    // 'none' narrows what was read, so it reads nothing again.
    [filters.band, filters.reviewer === 'me', filters.office, filters.minAgeDays].join('|')
  );
  const attention = usePagedList<AttentionCase>(async continuation => {
    const result = await service.attention(continuation);
    if (!result.ok) return result;
    const { cases, continuation: next, notAllShown } = result.value;
    return { ok: true, value: { items: cases, continuation: next, flag: notAllShown } };
  }, 'attention');
  const notices = useReviewNotices(service);
  const filtersForm = React.useRef<HTMLFormElement>(null);
  const focusFilters = React.useCallback(() => filtersForm.current?.querySelector('select')?.focus(), []);

  // The administrators' view exists for who the server lets in; a refusal is not an error. Any other failure is no refusal: the tab
  // is there and says it.
  React.useEffect(() => {
    if (attention.phase === 'ready') setAttentionAllowed(true);
    else if (attention.failure) setAttentionAllowed(attention.failure.status !== 403);
  }, [attention.phase, attention.failure]);

  const shownTab = attentionAllowed ? tab : 'queue';

  // A record that cannot be opened is said, not only logged.
  const cardHost = React.useMemo<ReviewHost>(() => {
    const openRecord = host.openRecord;
    if (!openRecord) return host;
    return {
      ...host,
      openRecord: (entityName, id) => {
        setOpenFailed(false);
        const failed = () => {
          console.warn('[reviewQueue.openRecord] the record could not be opened', { entityName, id });
          setOpenFailed(true);
        };
        try {
          return Promise.resolve(openRecord(entityName, id)).catch(failed);
        } catch {
          failed();
          return undefined;
        }
      },
    };
  }, [host]);

  /** The card that is open again by itself: it takes no focus from where the person is. */
  const resumed = React.useRef(selected);
  const openSuggestion = (candidateId: string) => {
    resumed.current = null;
    forgetNotSaved(candidateId);
    setSending(false);
    setTyped(false);
    setOpenFailed(false);
    setSelected(candidateId);
  };
  /** True when the open card could not tell whether its row still matches the reviewer filter. */
  const recheck = React.useRef(false);
  const closeSuggestion = () => {
    if (selected) forgetDraft(selected);
    resumed.current = null;
    if (recheck.current) list.reload();
    recheck.current = false;
    setAskLeave(false);
    setTyped(false);
    setOpenFailed(false);
    setSelected(null);
  };
  const goBack = () => {
    if (sending) return;
    if (typed) setAskLeave(true);
    else closeSuggestion();
  };

  // Keyboard focus follows: into the card, and back to the row it was opened from, once a read of the queue has answered.
  const reading = list.phase === 'loading';
  const root = React.useRef<HTMLDivElement>(null);
  const back = React.useRef<HTMLButtonElement>(null);
  const opened = React.useRef<string | null>(null);
  React.useEffect(() => {
    if (!selected) return;
    opened.current = selected;
    if (selected !== resumed.current) back.current?.focus();
  }, [selected]);
  React.useEffect(() => {
    if (selected || !opened.current || reading) return;
    const rows = Array.from(root.current?.querySelectorAll<HTMLElement>('[data-candidate]') ?? []);
    const row = rows.find(r => r.getAttribute('data-candidate') === opened.current);
    (row ?? root.current)?.focus();
    opened.current = null;
  }, [selected, reading]);

  const { update } = list;
  const drop = React.useCallback(
    (candidateId: string) => update(items => items.filter(i => i.candidateId !== candidateId)),
    [update]
  );
  const onCardLoaded = React.useCallback(
    ({ candidate, reviewerState }: ReviewCard) => {
      if (candidate.status === 'open' || candidate.status === 'finishing') {
        // A reviewer that could not be checked is not a reviewer that is needed.
        const row = reviewerState === 'unknown' ? { ...candidate, needsOwner: false } : candidate;
        update(items => items.map(i => (i.candidateId === row.candidateId ? row : i)));
        recheck.current = filters.reviewer === 'me' && reviewerState === 'unknown';
      } else {
        drop(candidate.candidateId);
      }
    },
    [update, drop, filters.reviewer]
  );
  const onDecided = React.useCallback(
    (disposition: ReviewDisposition) => {
      const { candidateId, status, ownerId } = disposition;
      if (isDecided(status)) drop(candidateId);
      // The answer names the reviewer as stored, also when the card cannot be read afterwards.
      else if (ownerId) {
        update(items => items.map(i => (i.candidateId === candidateId ? { ...i, ownerId, needsOwner: false } : i)));
      }
    },
    [update, drop]
  );
  // A decision the server has answered, taken or not, may change what needs attention.
  const onSendingChange = (now: boolean) => {
    setSending(now);
    // A new decision on the open suggestion takes the place of what was said about an earlier one.
    if (now && selected) forgetNotSaved(selected);
    if (!now && attentionAllowed) attention.reload();
  };

  const refresh = () => {
    if (shownTab === 'attention') {
      attention.refresh();
      return;
    }
    list.refresh();
    // Read again here and wherever else notices are counted.
    announceNoticesChanged();
    if (attention.failure && attention.failure.status !== 403) attention.refresh();
  };

  if (list.failure?.code === CODE_INTERNAL_ONLY) {
    return (
      <div className={styles.root}>
        <div className={styles.body}>
          <MessageBar intent="info" className={styles.keep}>
            <MessageBarBody>{readFailureText(list.failure)}</MessageBarBody>
          </MessageBar>
        </div>
      </div>
    );
  }

  // A card read may have changed a row's reviewer since the server listed it.
  const rows = list.items.filter(i => {
    if (filters.reviewer === 'none') return i.needsOwner;
    if (filters.reviewer === 'me') return i.ownerId?.toLowerCase() === currentUserId?.toLowerCase();
    return true;
  });
  const filtered =
    filters.band !== 'all' || filters.reviewer !== 'anyone' || filters.office !== '' || filters.minAgeDays !== '';

  return (
    <div
      ref={root}
      className={styles.root}
      tabIndex={-1}
      onKeyDown={event => {
        // Escape reaches nobody around the widget while a decision is being sent.
        if (sending && event.key === 'Escape') {
          event.preventDefault();
          event.stopPropagation();
        }
      }}
    >
      <div className={styles.toolbar}>
        {selected ? (
          <Button ref={back} appearance="subtle" disabledFocusable={sending} onClick={goBack}>
            {BACK_LABEL}
          </Button>
        ) : (
          <>
            {attentionAllowed ? (
              <TabList selectedValue={shownTab} onTabSelect={(_, d) => setTab(d.value as 'queue' | 'attention')}>
                <Tab value="queue">{QUEUE_TAB_LABEL}</Tab>
                <Tab value="attention">{ATTENTION_TAB_LABEL}</Tab>
              </TabList>
            ) : (
              <Text weight="semibold">Docket review queue</Text>
            )}
            <Button size="small" onClick={refresh}>
              {REFRESH_LABEL}
            </Button>
          </>
        )}
      </div>

      {openFailed ? (
        <MessageBar intent="error">
          <MessageBarBody>{RECORD_NOT_OPENED_TEXT}</MessageBarBody>
        </MessageBar>
      ) : null}

      <div className={styles.body}>
        {notSaved.map(one => (
          <NotSavedMessage
            key={one.candidateId}
            notSaved={one}
            names={names}
            onOpen={selected ? undefined : openSuggestion}
          />
        ))}
        {selected ? (
          <div className={styles.keep}>
            <DocketReviewCard
              key={selected}
              candidateId={selected}
              host={cardHost}
              onCardLoaded={onCardLoaded}
              onDecided={onDecided}
              onGone={drop}
              onSendingChange={onSendingChange}
              onTypedChange={setTyped}
              onNotSaved={keepNotSaved}
            />
          </div>
        ) : shownTab === 'queue' ? (
          <>
            <NoticeList notices={notices} host={cardHost} onLastGone={focusFilters} />
            <Filters
              formRef={filtersForm}
              filters={filters}
              canFilterMine={currentUserId !== null}
              onChange={setFilters}
            />
            {list.expired && list.failure?.code !== CODE_INVALID_CONTINUATION ? (
              <MessageBar intent="info" className={styles.keep}>
                <MessageBarBody>{LIST_EXPIRED_TEXT}</MessageBarBody>
              </MessageBar>
            ) : null}
            {list.flag ? (
              <MessageBar intent="warning" className={styles.keep}>
                <MessageBarBody>{INCOMPLETE_TEXT}</MessageBarBody>
              </MessageBar>
            ) : null}
            {list.phase === 'loading' ? <Spinner size="small" label="Reading the queue..." /> : null}
            {list.phase === 'failed' && list.failure ? (
              <ReadFailed failure={list.failure} retry={list.refresh} />
            ) : null}
            {list.phase === 'ready' && rows.length === 0 && list.continuation === null && !list.flag ? (
              <Text className={styles.keep}>{filtered ? NO_MATCH_TEXT : EMPTY_QUEUE_TEXT}</Text>
            ) : null}
            {rows.length > 0 ? (
              <ul className={styles.list} aria-label="Suggestions">
                {rows.map(item => (
                  <QueueRow key={item.candidateId} item={item} names={names} onOpen={openSuggestion} />
                ))}
              </ul>
            ) : null}
            <ListEnd list={list} />
          </>
        ) : (
          <>
            {attention.phase === 'loading' ? <Spinner size="small" label="Reading..." /> : null}
            {attention.phase === 'failed' && attention.failure ? (
              <ReadFailed failure={attention.failure} retry={attention.refresh} />
            ) : null}
            {attention.expired ? (
              <MessageBar intent="info" className={styles.keep}>
                <MessageBarBody>{LIST_EXPIRED_TEXT}</MessageBarBody>
              </MessageBar>
            ) : null}
            {attention.phase === 'ready' &&
            attention.items.length === 0 &&
            attention.continuation === null &&
            !attention.flag ? (
              <Text className={styles.keep}>{EMPTY_ATTENTION_TEXT}</Text>
            ) : null}
            {attention.items.length > 0 ? (
              <ul className={styles.list} aria-label="Cases that need attention">
                {attention.items.map((item, index) => (
                  <CaseRow
                    // One Task can have several closes in the list.
                    key={`${item.kind}:${item.candidateId ?? (item.taskId ? `${item.taskId}:${index}` : item.rightId)}`}
                    item={item}
                    host={cardHost}
                    onOpen={openSuggestion}
                  />
                ))}
              </ul>
            ) : null}
            <ListEnd list={attention} />
            {attention.flag ? (
              <MessageBar intent="warning" className={styles.keep}>
                <MessageBarBody>{NOT_ALL_SHOWN_TEXT}</MessageBarBody>
              </MessageBar>
            ) : null}
          </>
        )}
      </div>

      {leaveAsked.current ? (
        <ConfirmModal
          open={askLeave}
          onClose={() => setAskLeave(false)}
          onConfirm={closeSuggestion}
          title="Drop what you typed?"
          message="The values you typed are not saved and will be lost."
          confirmLabel={LEAVE_LABEL}
          cancelLabel={KEEP_TYPING_LABEL}
        />
      ) : null}
    </div>
  );
};
