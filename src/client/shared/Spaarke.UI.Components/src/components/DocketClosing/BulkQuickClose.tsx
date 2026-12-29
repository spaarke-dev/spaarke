/**
 * BulkQuickClose - close several rules-engine Tasks with one outcome and read each Task's own answer (spaarke-rules-engine-r1 task 602,
 * FR-19, NFR-13).
 *
 *   POST /api/rules/tasks/close-bulk   (task 409; no all-or-nothing: each Task is authorized and written on its own)
 *
 * The outcome picker lists only the outcomes EVERY selected Task's type allows (the intersection of the lists the host passes per Task,
 * each from the server; the catalog always allows Completed). The server still checks each Task alone, so a Task it refuses comes back
 * as that Task's own failure. The answer is a list: one row per Task in the order sent, a Badge that says Closed, Closed, not finished,
 * Already closed, Not confirmed or Not closed (words, never colour alone) and, for a Task not closed or not finished, the plain reason for its stable code. The summary
 * counts come from the rows. A call that fails as a whole (no sign-in, the cap, the server down) shows its reason once and no rows, and
 * nothing is shown as closed.
 *
 * Closed, not finished: the Task is closed and a step after it is not done (the renewal is not recorded as paid yet, the next Action did not
 * start). Retry sends those Tasks again, with the outcome and the date they were sent with, and only when that can finish them. A renewal
 * Task closed as Completed needs the date it was paid: the Tasks that answer so get one date field, and are sent again with that date.
 *
 * Already closed: the Task was closed before with another completion date or outcome; nothing changed and there is nothing to retry. Not
 * confirmed: the Task may be closed, so the row does not say that it is or is not; Retry sends it again, and it is never closed twice.
 *
 * It has no envelope; the host's frame is the modal if there is one (ADR-050). The fetch is injected (ADR-012, ADR-028). Fluent v9
 * tokens only (ADR-021). No React 18-only API; not exported from the PCF-safe barrel.
 */

import * as React from 'react';
import {
  Badge,
  Button,
  Input,
  MessageBar,
  MessageBarBody,
  Spinner,
  Text,
  makeStyles,
  mergeClasses,
  tokens,
} from '@fluentui/react-components';
import { DocketOutcomePicker, NO_OUTCOMES_MESSAGE } from './DocketOutcomePicker';
import {
  browserToday,
  bulkItemState,
  closeNotes,
  messageForBulkItem,
  needsCompletionDate,
  outcomeLabel,
} from './docketClosingService';
import type { DocketBulkItemResult, DocketBulkResult, DocketClosingService } from './docketClosingService';

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalM,
    color: tokens.colorNeutralForeground1,
  },
  bar: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    columnGap: tokens.spacingHorizontalS,
    rowGap: tokens.spacingVerticalXS,
  },
  list: {
    listStyleType: 'none',
    margin: 0,
    padding: 0,
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalXS,
  },
  row: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'baseline',
    columnGap: tokens.spacingHorizontalS,
    paddingTop: tokens.spacingVerticalXS,
    paddingBottom: tokens.spacingVerticalXS,
    borderBottomWidth: tokens.strokeWidthThin,
    borderBottomStyle: 'solid',
    borderBottomColor: tokens.colorNeutralStroke2,
  },
  name: {
    flexGrow: 1,
    minWidth: 0,
    overflowWrap: 'anywhere',
  },
  reason: {
    color: tokens.colorNeutralForeground2,
  },
  date: {
    minWidth: '150px',
  },
});

/** One selected Task. */
export interface BulkCloseTask {
  taskId: string;
  /** The right the Task is about. */
  rightId: string;
  /** The Task's name, shown in the result rows. */
  label: string;
  /** The outcomes valid for this Task's type, from the server. Absent or empty: the Task cannot be offered an outcome. */
  outcomes: readonly string[] | null | undefined;
}

export interface BulkQuickCloseProps {
  /** The closing client (`createDocketClosingService`); only `closeBulk` is used. */
  service: Pick<DocketClosingService, 'closeBulk'>;
  tasks: readonly BulkCloseTask[];
  /**
   * Called with the server's answer when the call succeeded as a whole (some or all items may still have failed), and again after each retry
   * with the answer for the Tasks that were sent again.
   */
  onDone?: (result: DocketBulkResult) => void;
  /** Today as `yyyy-MM-dd`, the completion date's upper bound. Defaults to the browser's today. */
  today?: string;
  className?: string;
}

/** The Badge of a row that did not succeed. */
const FAILED_BADGES = {
  unfinished: { color: 'warning', text: 'Closed, not finished' },
  alreadyClosed: { color: 'informative', text: 'Already closed' },
  unconfirmed: { color: 'warning', text: 'Not confirmed' },
  notClosed: { color: 'danger', text: 'Not closed' },
} as const;

/** The words of a row that did not succeed. */
const FailedBadge: React.FC<{ row: DocketBulkItemResult }> = ({ row }) => {
  const { state } = bulkItemState(row);
  const { color, text } = FAILED_BADGES[state === 'closed' ? 'notClosed' : state];
  return (
    <Badge appearance="tint" color={color}>
      {text}
    </Badge>
  );
};

export const NO_SELECTION_MESSAGE = 'Select one or more Tasks to close.';
export const NO_COMMON_OUTCOME_MESSAGE =
  'The selected Tasks have no outcome in common. Select Tasks of one kind and try again.';

/** The outcomes every Task allows, in the first Task's order; empty when any Task has none to offer. */
export function commonOutcomes(tasks: readonly BulkCloseTask[]): string[] {
  if (tasks.length === 0) return [];
  let common: string[] = (tasks[0].outcomes ?? []).slice();
  for (let i = 1; i < tasks.length; i++) {
    const next = tasks[i].outcomes ?? [];
    common = common.filter(outcome => next.indexOf(outcome) >= 0);
  }
  return common;
}

type BulkState =
  | { kind: 'idle' }
  | { kind: 'busy' }
  | { kind: 'failed'; message: string }
  | { kind: 'done'; outcome: string; rows: DocketBulkItemResult[]; resending: boolean; resendFailed: string | null };

export const BulkQuickClose: React.FC<BulkQuickCloseProps> = ({ service, tasks, onDone, today, className }) => {
  const styles = useStyles();
  const available = React.useMemo(() => commonOutcomes(tasks), [tasks]);
  const [outcome, setOutcome] = React.useState<string | null>(null);
  const [state, setState] = React.useState<BulkState>({ kind: 'idle' });
  const [date, setDate] = React.useState('');
  /** The completion date each Task was last sent with; a retry sends the same one. */
  const [sentDates, setSentDates] = React.useState<Readonly<Record<string, string>>>({});
  const chosen = outcome !== null && available.indexOf(outcome) >= 0 ? outcome : null;
  // A different selection starts clean: results belong to the Tasks they answered.
  const selectionKey = tasks.map(task => task.taskId).join('|');
  React.useEffect(() => {
    setOutcome(null);
    setState({ kind: 'idle' });
    setDate('');
    setSentDates({});
  }, [selectionKey]);
  const busy = state.kind === 'busy';
  const done = state.kind === 'done';

  const submit = React.useCallback(async () => {
    if (chosen === null || tasks.length === 0) return;
    setState({ kind: 'busy' });
    const answer = await service.closeBulk(
      tasks.map(task => ({ taskId: task.taskId, outcome: chosen, rightId: task.rightId }))
    );
    if (!answer.ok) {
      setState({ kind: 'failed', message: answer.message });
      return;
    }
    setState({ kind: 'done', outcome: chosen, rows: answer.value.items, resending: false, resendFailed: null });
    if (onDone) onDone(answer.value);
  }, [service, tasks, chosen, onDone]);

  /** Sends the Tasks of `rows` again with the outcome they were sent with, and puts each new answer in its row. */
  const resend = async (sentOutcome: string, rows: readonly DocketBulkItemResult[], newDate?: string) => {
    const again = tasks.filter(task => rows.some(row => row.taskId === task.taskId));
    if (again.length === 0) return;
    const dates: Record<string, string> = { ...sentDates };
    if (newDate) for (const task of again) dates[task.taskId] = newDate;
    setSentDates(dates);
    setState(prev => (prev.kind === 'done' ? { ...prev, resending: true, resendFailed: null } : prev));
    const answer = await service.closeBulk(
      again.map(task => {
        const item = { taskId: task.taskId, outcome: sentOutcome, rightId: task.rightId };
        return dates[task.taskId] ? { ...item, completedDate: dates[task.taskId] } : item;
      })
    );
    setState(prev => {
      if (prev.kind !== 'done') return prev;
      if (!answer.ok) return { ...prev, resending: false, resendFailed: answer.message };
      // A retry refused before the server looks at the Task's state says nothing about a Task that is, or may be, closed: it must not turn the row
      // into "Not closed".
      // The row keeps its state, and the new reason is shown above the list.
      let kept: string | null = null;
      const updated = prev.rows.map(row => {
        const next = answer.value.items.find(item => item.taskId === row.taskId);
        if (!next) return row;
        const before = bulkItemState(row).state;
        const mayBeClosed = before === 'unfinished' || before === 'unconfirmed';
        if (!mayBeClosed || bulkItemState(next).state !== 'notClosed') return next;
        kept = messageForBulkItem(next);
        return row;
      });
      return { ...prev, resending: false, rows: updated, resendFailed: kept };
    });
    if (answer.ok && onDone) onDone(answer.value);
  };

  const labelOf = (taskId: string | null): string => {
    const task = tasks.find(t => t.taskId === taskId);
    return task ? task.label : 'A Task';
  };

  const rows = state.kind === 'done' ? state.rows : [];
  const countOf = (wanted: ReturnType<typeof bulkItemState>['state']): number =>
    rows.filter(row => bulkItemState(row).state === wanted).length;
  const unfinishedCount = countOf('unfinished');
  const alreadyClosedCount = countOf('alreadyClosed');
  const unconfirmedCount = countOf('unconfirmed');
  const toRetry = rows.filter(row => bulkItemState(row).retry);
  const retryNoun = toRetry.every(row => bulkItemState(row).state === 'unfinished') ? 'unfinished task' : 'task';
  const toDate = rows.filter(row => needsCompletionDate(row.errorCode));

  let hint: string | null = null;
  if (tasks.length === 0) hint = NO_SELECTION_MESSAGE;
  else if (available.length === 0)
    hint = tasks.some(t => (t.outcomes ?? []).length === 0) ? NO_OUTCOMES_MESSAGE : NO_COMMON_OUTCOME_MESSAGE;

  return (
    <div className={mergeClasses(styles.root, className)}>
      <div className={styles.bar}>
        <DocketOutcomePicker
          outcomes={available}
          value={chosen}
          onChange={setOutcome}
          disabled={busy || done || tasks.length === 0}
          aria-label="Outcome for the selected tasks"
        />
        <Button
          appearance="primary"
          disabled={chosen === null || busy || done || tasks.length === 0}
          onClick={submit}
          icon={busy ? <Spinner size="tiny" /> : undefined}
        >
          {busy ? 'Closing' : tasks.length === 1 ? 'Close 1 task' : `Close ${tasks.length} tasks`}
        </Button>
      </div>
      {hint !== null ? (
        <MessageBar intent="info">
          <MessageBarBody>{hint}</MessageBarBody>
        </MessageBar>
      ) : null}
      {state.kind === 'failed' ? (
        <MessageBar intent="error" role="alert">
          <MessageBarBody>{state.message}</MessageBarBody>
        </MessageBar>
      ) : null}
      <div role="status" aria-live="polite">
        {state.kind === 'done' ? (
          <>
            <Text weight="semibold" block>
              {[
                `${countOf('closed')} closed as ${outcomeLabel(state.outcome)}`,
                ...(unfinishedCount > 0 ? [`${unfinishedCount} closed, not finished`] : []),
                ...(alreadyClosedCount > 0 ? [`${alreadyClosedCount} already closed`] : []),
                ...(unconfirmedCount > 0 ? [`${unconfirmedCount} not confirmed`] : []),
                `${countOf('notClosed')} not closed`,
              ].join(', ')}
            </Text>
            <ul className={styles.list} aria-label="Results for each task">
              {state.rows.map((row, index) => (
                <li key={`${row.taskId ?? 'item'}-${index}`} className={styles.row}>
                  <Text className={styles.name}>{labelOf(row.taskId)}</Text>
                  {row.result === 'succeeded' ? (
                    <>
                      <Badge appearance="tint" color="success">
                        Closed
                      </Badge>
                      {row.close ? <Text className={styles.reason}>{closeNotes(row.close).join(' ')}</Text> : null}
                    </>
                  ) : (
                    <>
                      <FailedBadge row={row} />
                      <Text className={styles.reason}>{messageForBulkItem(row)}</Text>
                    </>
                  )}
                </li>
              ))}
            </ul>
          </>
        ) : null}
      </div>
      {state.kind === 'done' && toDate.length > 0 ? (
        <div className={styles.bar}>
          <Input
            className={styles.date}
            type="date"
            aria-label="Completion date"
            value={date}
            max={today ?? browserToday()}
            disabled={state.resending}
            onChange={(_, data) => setDate(data.value)}
          />
          <Button disabled={date === '' || state.resending} onClick={() => resend(state.outcome, toDate, date)}>
            {toDate.length === 1 ? 'Close 1 task with this date' : `Close ${toDate.length} tasks with this date`}
          </Button>
        </div>
      ) : null}
      {state.kind === 'done' && toRetry.length > 0 ? (
        <div className={styles.bar}>
          <Button disabled={state.resending} onClick={() => resend(state.outcome, toRetry)}>
            {toRetry.length === 1 ? `Retry 1 ${retryNoun}` : `Retry ${toRetry.length} ${retryNoun}s`}
          </Button>
        </div>
      ) : null}
      {state.kind === 'done' && state.resendFailed !== null ? (
        <MessageBar intent="error" role="alert">
          <MessageBarBody>{state.resendFailed}</MessageBarBody>
        </MessageBar>
      ) : null}
    </div>
  );
};
