/**
 * QuickCloseButton - close one rules-engine Task with an outcome (spaarke-rules-engine-r1 task 602, FR-19, NFR-13).
 *
 *   POST /api/rules/tasks/{taskId}/close           (task 409; see `docketClosingService.ts`)
 *   POST /api/rules/tasks/{taskId}/close/preview   (task 408b-2; writes nothing)
 *
 * A compact action bar: an outcome Dropdown limited to the outcomes the host passes for the Task's type (a server read, never a list
 * in this file), an optional completion date, and a Close button. Nothing is chosen for the person: Close stays off until an outcome
 * is picked. The component decides no access and no rule: the BFF answers every question (the caller's Write on the Task, the Task
 * type's outcomes, a decision or mandatory Task, a group that also closes). Each documented error code has one plain sentence; a failed
 * call never shows as a success.
 *
 * Once an outcome is chosen, the Tasks that this close would create are shown, and the person may leave some out (`DocketTaskChoice`):
 * - A close that leaves nothing out never waits for that preview and never depends on it.
 * - Tasks are left out only against the preview of the outcome and date on screen, each with a valid reason. A refused preview takes the
 *   Tasks and the choices away; one that could not be read now keeps the choices, and closing waits for the next read or for none.
 * - After an answer that says the Task IS closed, nothing can be left out any more and closing again sends no list: the server refuses a
 *   list for a closed Task and does not run its next steps. "Already closed" may be about another Task of the group, so the Tasks are read
 *   again, which tells. After any other failure the choices stay, so that closing again sends the same.
 * - The choices and their reasons are in state only: they are gone with the Task, the close and the component.
 *
 * It has no envelope: it sits in a row, a panel or a menu, and the host's frame is the modal if there is one (ADR-050). The fetch is
 * injected (ADR-012, ADR-028), so a code page and a PCF host mount the same component. Fluent v9 tokens only (ADR-021). No React
 * 18-only API; not exported from the PCF-safe barrel (the Dropdown uses a portal).
 */

import * as React from 'react';
import {
  Button,
  Input,
  MessageBar,
  MessageBarBody,
  Spinner,
  makeStyles,
  mergeClasses,
  tokens,
  useId,
} from '@fluentui/react-components';
import { CANNOT_LEAVE_OUT, DOOR_WORDS, DocketTaskChoice } from '../DocketTaskChoice/DocketTaskChoice';
import {
  NO_TASK_CHOICES,
  leaveOutOf,
  leftOutExtent,
  reasonProblems,
  type DocketLeaveOut,
  type DocketTaskChoices,
} from '../DocketTaskChoice/taskChoiceModel';
import { useTaskPreview, type TaskPreviewAsk } from '../DocketTaskChoice/useTaskPreview';
import { DocketOutcomePicker, NO_OUTCOMES_MESSAGE } from './DocketOutcomePicker';
import {
  CLOSE_TASKS_UNAVAILABLE_MESSAGE,
  TASK_CLOSED_MESSAGE,
  TRY_AGAIN_MESSAGE,
  browserToday,
  closeNotes,
  closePreviewFailure,
  mayBeClosed,
  needsCompletionDate,
  outcomeLabel,
  readsTasksAgain,
  saysAlreadyClosed,
  saysTaskIsClosed,
} from './docketClosingService';
import type { DocketCloseResult, DocketClosingService, DocketFailure } from './docketClosingService';

/** After a close that left Tasks out, while others are created. */
export const CLOSED_WITHOUT_MESSAGE = 'Closed. The next Tasks appear in a few moments, without the ones you left out.';

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalS,
    color: tokens.colorNeutralForeground1,
  },
  bar: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    columnGap: tokens.spacingHorizontalS,
    rowGap: tokens.spacingVerticalXS,
  },
  date: {
    minWidth: '150px',
  },
});

export interface QuickCloseButtonProps {
  /** The closing client (`createDocketClosingService`); only `close` and `previewClose` are used. */
  service: Pick<DocketClosingService, 'close' | 'previewClose'>;
  taskId: string;
  /** The right the Task is about (the server confirms it is the Task's own). */
  rightId: string;
  /** The Task's name, for the screen reader and the result line. */
  taskLabel?: string;
  /** The outcomes valid for the Task's type, from the server. Absent or empty: nothing can be chosen and the bar says why. */
  outcomes: readonly string[] | null | undefined;
  /**
   * Offer a completion date (never after today; the server also refuses it). Absent: the server uses today in the caller's time zone, and the
   * field is shown when the server answers that this Task needs a date (a renewal Task closed as Completed).
   */
  allowCompletedDate?: boolean;
  /** Today as `yyyy-MM-dd`, the date input's upper bound. Defaults to the browser's today. */
  today?: string;
  disabled?: boolean;
  onClosed?: (result: DocketCloseResult) => void;
  className?: string;
}

type LeftOut = ReturnType<typeof leftOutExtent>;

type CloseState =
  | { kind: 'idle' }
  | { kind: 'busy' }
  /** `notSure`: it was said that the Task is closed, which the next read of its Tasks shows. */
  | { kind: 'failed'; message: string; notSure?: boolean }
  | { kind: 'closed'; result: DocketCloseResult; leftOut: LeftOut };

interface CloseAsk extends TaskPreviewAsk {
  outcome: string;
  completedDate: string | undefined;
}

function closedText(result: DocketCloseResult, leftOut: LeftOut): string {
  const closedAs = `Closed as ${outcomeLabel(result.outcome)}.`;
  const first =
    leftOut === 'some'
      ? [CLOSED_WITHOUT_MESSAGE]
      : leftOut === 'all'
        ? [closedAs, DOOR_WORDS.closing.none]
        : [closedAs];
  return first.concat(closeNotes(result)).join(' ');
}

/** The sentence for a preview that could not be read, and whether reading it again may help. */
function previewFailureText(failure: DocketFailure, maybeClosed: boolean): { text: string; retry: boolean } {
  // The preview does not say with which outcome it was closed.
  if (saysAlreadyClosed(failure)) return { text: TASK_CLOSED_MESSAGE, retry: false };
  switch (closePreviewFailure(failure)) {
    case 'cannotLeaveOut':
      return { text: CANNOT_LEAVE_OUT, retry: false };
    case 'unavailable':
      return { text: maybeClosed ? TRY_AGAIN_MESSAGE : CLOSE_TASKS_UNAVAILABLE_MESSAGE, retry: true };
    case 'later':
      return { text: failure.message, retry: true };
    default:
      return { text: failure.message, retry: false };
  }
}

/** What the person cleared outlives a read that may go well the next time, or with another date. */
const previewIsGone = (failure: DocketFailure, choices: DocketTaskChoices): boolean =>
  choices.size === 0 || ['unavailable', 'later', 'date'].indexOf(closePreviewFailure(failure)) < 0;

/** A year that is typed digit by digit passes through the first centuries. */
const isDateBeingTyped = (date: string): boolean => date !== '' && date < '1000';

// Another Task is another instance: what was chosen, typed or answered belongs to the Task it was for.
export const QuickCloseButton: React.FC<QuickCloseButtonProps> = props => <QuickClose key={props.taskId} {...props} />;

const QuickClose: React.FC<QuickCloseButtonProps> = ({
  service,
  taskId,
  rightId,
  taskLabel,
  outcomes,
  allowCompletedDate,
  today,
  disabled,
  onClosed,
  className,
}) => {
  const styles = useStyles();
  const previewStateId = useId('docket-close-preview');
  const list = outcomes ?? [];
  const [outcome, setOutcome] = React.useState<string | null>(null);
  const [date, setDate] = React.useState('');
  const [dateAsked, setDateAsked] = React.useState(false);
  const [state, setState] = React.useState<CloseState>({ kind: 'idle' });
  /** True once an answer said that the Task is closed, though this close did not go through. */
  const [knownClosed, setKnownClosed] = React.useState(false);
  /** True once a close was sent and nobody could say whether it went through. */
  const [maybeClosed, setMaybeClosed] = React.useState(false);
  /** The Tasks at which a missing reason is said, since the person last pressed Close. */
  const [missingAt, setMissingAt] = React.useState<readonly string[]>([]);
  const [reasonFocus, setReasonFocus] = React.useState<{ taskId: string; count: number } | null>(null);
  const chosen = outcome !== null && list.indexOf(outcome) >= 0 ? outcome : null;
  const showDate = allowCompletedDate || dateAsked;
  const completedDate = showDate && date ? date : undefined;
  const typingDate = showDate === true && isDateBeingTyped(date);
  const busy = state.kind === 'busy';
  const closed = state.kind === 'closed';
  const name = taskLabel ? ` ${taskLabel}` : '';

  const mounted = React.useRef(true);
  React.useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  // The client of the latest render: a host that makes a new one does not make the preview read again.
  const client = React.useRef(service);
  client.current = service;
  const readPreview = React.useCallback(
    (ask: CloseAsk) =>
      client.current.previewClose({
        taskId,
        outcome: ask.outcome,
        rightId,
        completedDate: ask.completedDate,
      }),
    [taskId, rightId]
  );
  const asked: CloseAsk | null =
    chosen === null || closed || knownClosed
      ? null
      : {
          subject: taskId,
          action: JSON.stringify([chosen, completedDate]),
          incomplete: typingDate,
          outcome: chosen,
          completedDate,
        };
  const tasks = useTaskPreview(readPreview, asked, previewIsGone);
  const choices = tasks.preview ? tasks.choices : NO_TASK_CHOICES;
  /** The Tasks on screen are those of this outcome and date. */
  const current = tasks.upToDate && !typingDate;
  /** Cleared Tasks can only be sent against the preview of what is on screen. Without one, the preview decides nothing. */
  const tasksOff = choices.size > 0 && !current;

  const previewFailure = tasks.failure ? previewFailureText(tasks.failure, maybeClosed) : null;
  /** A close that was refused for the same reason has said it. */
  const previewSaid =
    previewFailure &&
    (previewFailure.retry ||
      state.kind !== 'failed' ||
      (state.message !== previewFailure.text && !(tasks.failure && saysAlreadyClosed(tasks.failure))))
      ? previewFailure
      : null;
  const previewNeedsDate = needsCompletionDate(tasks.failure?.errorCode);
  React.useEffect(() => {
    if (previewNeedsDate) setDateAsked(true);
  }, [previewNeedsDate]);

  // The Tasks were read after "already closed", so this Task is open, and stays so whatever is read later.
  const isOpenAfterAll = state.kind === 'failed' && state.notSure === true && tasks.upToDate;
  React.useEffect(() => {
    if (isOpenAfterAll) setState({ kind: 'failed', message: DOOR_WORDS.closing.changed });
  }, [isOpenAfterAll]);

  // What had keyboard focus may go away with an answer, or be off for good: focus then stays here.
  const root = React.useRef<HTMLDivElement>(null);
  const inside = React.useRef(false);
  React.useLayoutEffect(() => {
    const bar = root.current;
    if (!bar || !inside.current) return;
    const active = bar.ownerDocument.activeElement;
    const off = active !== null && bar.contains(active) && (active as HTMLButtonElement).disabled === true;
    if (off || active === null || active === bar.ownerDocument.body) bar.focus();
  });

  /** The Tasks to leave out, or null when they can't be sent as they are: the first reason to correct then has focus. */
  const leftOut = (): DocketLeaveOut[] | null => {
    if (choices.size === 0) return [];
    if (tasksOff || !tasks.preview) return null;
    const problems = reasonProblems(choices, tasks.preview);
    setMissingAt(problems.map(one => one.taskId));
    if (problems.length === 0) return leaveOutOf(choices, tasks.preview);
    setReasonFocus(last => ({ taskId: problems[0].taskId, count: (last?.count ?? 0) + 1 }));
    return null;
  };

  const submit = async () => {
    const without = leftOut();
    if (chosen === null || without === null) return;
    const left: LeftOut = tasks.preview ? leftOutExtent(choices, tasks.preview) : 'nothing';
    setState({ kind: 'busy' });
    const answer = await service.close({
      taskId,
      outcome: chosen,
      rightId,
      completedDate,
      ...(without.length > 0 ? { leaveOut: without } : {}),
    });
    if (answer.ok) {
      if (mounted.current) setState({ kind: 'closed', result: answer.value, leftOut: left });
      // The host learns of it also when this Task is no longer shown.
      if (onClosed) onClosed(answer.value);
      return;
    }
    if (!mounted.current) return;
    if (needsCompletionDate(answer.errorCode)) setDateAsked(true);
    if (mayBeClosed(answer)) setMaybeClosed(true);
    if (saysTaskIsClosed(answer)) setKnownClosed(true);
    else if (readsTasksAgain(answer)) tasks.readAgain(true);
    setState({ kind: 'failed', message: answer.message, notSure: saysAlreadyClosed(answer) });
  };

  const off = disabled || chosen === null || closed;
  return (
    <div
      ref={root}
      tabIndex={-1}
      className={mergeClasses(styles.root, className)}
      onFocus={() => (inside.current = true)}
      onBlur={() => (inside.current = false)}
    >
      <div className={styles.bar}>
        <DocketOutcomePicker
          outcomes={list}
          value={chosen}
          onChange={next => {
            setOutcome(next);
            if (state.kind === 'failed') setState({ kind: 'idle' });
          }}
          disabled={disabled || busy || closed}
          aria-label={`Outcome for${name || ' this task'}`}
        />
        {showDate ? (
          <Input
            className={styles.date}
            type="date"
            aria-label="Completion date"
            value={date}
            max={today ?? browserToday()}
            disabled={disabled || busy || closed}
            onChange={(_, data) => setDate(data.value)}
          />
        ) : null}
        <Button
          appearance="primary"
          disabled={off}
          // Focus stays on it while it is off for a moment.
          disabledFocusable={!off && (busy || tasksOff)}
          aria-describedby={tasksOff ? previewStateId : undefined}
          onClick={() => void submit()}
          icon={busy ? <Spinner size="tiny" /> : undefined}
        >
          {busy ? 'Closing' : 'Close task'}
        </Button>
      </div>
      {list.length === 0 ? (
        <MessageBar intent="info">
          <MessageBarBody>{NO_OUTCOMES_MESSAGE}</MessageBarBody>
        </MessageBar>
      ) : null}
      {/* Always in the page, so that a new sentence is announced. */}
      <div id={previewStateId} role="status" data-testid="docket-close-preview-state">
        {tasks.loading ? <Spinner size="tiny" label="Reading..." /> : null}
        {previewSaid ? (
          <MessageBar intent="warning">
            <MessageBarBody>{previewSaid.text}</MessageBarBody>
          </MessageBar>
        ) : null}
      </div>
      {previewSaid?.retry ? (
        <div>
          <Button size="small" disabledFocusable={disabled || busy} onClick={() => tasks.readAgain()}>
            Try again
          </Button>
        </div>
      ) : null}
      {tasks.preview ? (
        <DocketTaskChoice
          door="closing"
          preview={tasks.preview}
          choices={choices}
          onChange={tasks.setChoices}
          changed={tasks.dropped}
          outdated={!current}
          disabled={disabled || busy}
          missingAt={missingAt}
          focusOn={reasonFocus}
          today={today ?? browserToday()}
        />
      ) : null}
      <div role="status" aria-live="polite">
        {state.kind === 'closed' ? (
          <MessageBar intent="success">
            <MessageBarBody>{closedText(state.result, state.leftOut)}</MessageBarBody>
          </MessageBar>
        ) : null}
      </div>
      {state.kind === 'failed' ? (
        <MessageBar intent="error" role="alert">
          <MessageBarBody>{state.message}</MessageBarBody>
        </MessageBar>
      ) : null}
    </div>
  );
};
