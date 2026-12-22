/**
 * BulkQuickClose - close several rules-engine Tasks with one outcome and read each Task's own answer (spaarke-rules-engine-r1 task 602,
 * FR-19, NFR-13).
 *
 *   POST /api/rules/tasks/close-bulk   (task 409; no all-or-nothing: each Task is authorized and written on its own)
 *
 * The outcome picker lists only the outcomes EVERY selected Task's type allows (the intersection of the lists the host passes per Task,
 * each from the server; the catalog always allows Completed). The server still checks each Task alone, so a Task it refuses comes back
 * as that Task's own failure. The answer is a list: one row per Task in the order sent, a Badge that says Closed or Not closed (words,
 * never colour alone) and, for a Task not closed, the plain reason for its stable code. The summary counts come from the rows. A call
 * that fails as a whole (no sign-in, the cap, the server down) shows its reason once and no rows, and nothing is shown as closed.
 *
 * It has no envelope; the host's frame is the modal if there is one (ADR-050). The fetch is injected (ADR-012, ADR-028). Fluent v9
 * tokens only (ADR-021). No React 18-only API; not exported from the PCF-safe barrel.
 */

import * as React from 'react';
import { Badge, Button, MessageBar, MessageBarBody, Spinner, Text, makeStyles, mergeClasses, tokens } from '@fluentui/react-components';
import { DocketOutcomePicker, NO_OUTCOMES_MESSAGE } from './DocketOutcomePicker';
import { closeNotes, messageForBulkItem, outcomeLabel } from './docketClosingService';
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
  /** Called with the server's answer when the call succeeded as a whole (some or all items may still have failed). */
  onDone?: (result: DocketBulkResult) => void;
  className?: string;
}

export const NO_SELECTION_MESSAGE = 'Select one or more Tasks to close.';
export const NO_COMMON_OUTCOME_MESSAGE = 'The selected Tasks have no outcome in common. Select Tasks of one kind and try again.';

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
  | { kind: 'done'; outcome: string; rows: DocketBulkItemResult[] };

export const BulkQuickClose: React.FC<BulkQuickCloseProps> = ({ service, tasks, onDone, className }) => {
  const styles = useStyles();
  const available = React.useMemo(() => commonOutcomes(tasks), [tasks]);
  const [outcome, setOutcome] = React.useState<string | null>(null);
  const [state, setState] = React.useState<BulkState>({ kind: 'idle' });
  const chosen = outcome !== null && available.indexOf(outcome) >= 0 ? outcome : null;
  // A different selection starts clean: results belong to the Tasks they answered.
  const selectionKey = tasks.map(task => task.taskId).join('|');
  React.useEffect(() => {
    setOutcome(null);
    setState({ kind: 'idle' });
  }, [selectionKey]);
  const busy = state.kind === 'busy';
  const done = state.kind === 'done';

  const submit = React.useCallback(async () => {
    if (chosen === null || tasks.length === 0) return;
    setState({ kind: 'busy' });
    const answer = await service.closeBulk(tasks.map(task => ({ taskId: task.taskId, outcome: chosen, rightId: task.rightId })));
    if (!answer.ok) {
      setState({ kind: 'failed', message: answer.message });
      return;
    }
    setState({ kind: 'done', outcome: chosen, rows: answer.value.items });
    if (onDone) onDone(answer.value);
  }, [service, tasks, chosen, onDone]);

  const labelOf = (taskId: string | null): string => {
    const task = tasks.find(t => t.taskId === taskId);
    return task ? task.label : 'A Task';
  };

  const closedCount = state.kind === 'done' ? state.rows.filter(r => r.result === 'succeeded').length : 0;
  const notClosedCount = state.kind === 'done' ? state.rows.length - closedCount : 0;

  let hint: string | null = null;
  if (tasks.length === 0) hint = NO_SELECTION_MESSAGE;
  else if (available.length === 0) hint = tasks.some(t => (t.outcomes ?? []).length === 0) ? NO_OUTCOMES_MESSAGE : NO_COMMON_OUTCOME_MESSAGE;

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
              {`${closedCount} closed as ${outcomeLabel(state.outcome)}, ${notClosedCount} not closed`}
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
                      <Badge appearance="tint" color="danger">
                        Not closed
                      </Badge>
                      <Text className={styles.reason}>{messageForBulkItem(row)}</Text>
                    </>
                  )}
                </li>
              ))}
            </ul>
          </>
        ) : null}
      </div>
    </div>
  );
};
