/**
 * QuickCloseButton - close one rules-engine Task with an outcome (spaarke-rules-engine-r1 task 602, FR-19, NFR-13).
 *
 *   POST /api/rules/tasks/{taskId}/close   (task 409; see `docketClosingService.ts`)
 *
 * A compact action bar: an outcome Dropdown limited to the outcomes the host passes for the Task's type (a server read, never a list
 * in this file), an optional completion date, and a Close button. Nothing is chosen for the person: Close stays off until an outcome
 * is picked. The component decides no access and no rule: the BFF answers every question (the caller's Write on the Task, the Task
 * type's outcomes, a decision or mandatory Task, a group that also closes). Each documented error code has one plain sentence; a failed
 * call never shows as a success.
 *
 * It has no envelope: it sits in a row, a panel or a menu, and the host's frame is the modal if there is one (ADR-050). The fetch is
 * injected (ADR-012, ADR-028), so a code page and a PCF host mount the same component. Fluent v9 tokens only (ADR-021). No React
 * 18-only API; not exported from the PCF-safe barrel (the Dropdown uses a portal).
 */

import * as React from 'react';
import { Button, Input, MessageBar, MessageBarBody, Spinner, makeStyles, mergeClasses, tokens } from '@fluentui/react-components';
import { DocketOutcomePicker, NO_OUTCOMES_MESSAGE } from './DocketOutcomePicker';
import { browserToday, closeNotes, needsCompletionDate, outcomeLabel } from './docketClosingService';
import type { DocketCloseResult, DocketClosingService } from './docketClosingService';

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
  /** The closing client (`createDocketClosingService`); only `close` is used. */
  service: Pick<DocketClosingService, 'close'>;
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


type CloseState =
  | { kind: 'idle' }
  | { kind: 'busy' }
  | { kind: 'failed'; message: string }
  | { kind: 'closed'; result: DocketCloseResult };

export const QuickCloseButton: React.FC<QuickCloseButtonProps> = ({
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
  const list = outcomes ?? [];
  const [outcome, setOutcome] = React.useState<string | null>(null);
  const [date, setDate] = React.useState('');
  const [dateAsked, setDateAsked] = React.useState(false);
  const [state, setState] = React.useState<CloseState>({ kind: 'idle' });
  const chosen = outcome !== null && list.indexOf(outcome) >= 0 ? outcome : null;
  // One instance shown for another Task starts clean: a closed or failed state belongs to the Task it answered.
  React.useEffect(() => {
    setOutcome(null);
    setDate('');
    setDateAsked(false);
    setState({ kind: 'idle' });
  }, [taskId]);
  const showDate = allowCompletedDate || dateAsked;
  const busy = state.kind === 'busy';
  const closed = state.kind === 'closed';
  const name = taskLabel ? ` ${taskLabel}` : '';

  const submit = React.useCallback(async () => {
    if (chosen === null) return;
    setState({ kind: 'busy' });
    const answer = await service.close({ taskId, outcome: chosen, rightId, completedDate: showDate && date ? date : undefined });
    if (!answer.ok) {
      if (needsCompletionDate(answer.errorCode)) setDateAsked(true);
      setState({ kind: 'failed', message: answer.message });
      return;
    }
    setState({ kind: 'closed', result: answer.value });
    if (onClosed) onClosed(answer.value);
  }, [service, taskId, rightId, chosen, showDate, date, onClosed]);

  return (
    <div className={mergeClasses(styles.root, className)}>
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
          disabled={disabled || chosen === null || busy || closed}
          onClick={submit}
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
      <div role="status" aria-live="polite">
        {state.kind === 'closed' ? (
          <MessageBar intent="success">
            <MessageBarBody>
              {[`Closed as ${outcomeLabel(state.result.outcome)}.`].concat(closeNotes(state.result)).join(' ')}
            </MessageBarBody>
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
