/**
 * ConfirmClose - confirm a held, Confirm-gated item into its Task and show the Task that was created (spaarke-rules-engine-r1 task 602,
 * FR-19, NFR-13).
 *
 *   POST /api/rules/tasks/{itemId}/confirm   { rightId }   (task 409b; the values come from the run's stored plan, never from this request)
 *
 * One Confirm button. A confirmation creates the Task the rules run planned, so success shows that Task (its name, and an Open task
 * action when the host gives `onOpenTask`) and nothing else changes on the page. Confirming again is a server no-op, and the answer says so
 * ("already confirmed"): the sentence never claims a second Task. A Task confirmed without its assignees filled shows one constant
 * caveat (the code is a server fault detail and is not shown). A failed call shows its plain reason and never a created Task.
 *
 * Whether the person may confirm is the server's answer (their Write on the item); there is no client check. It has no envelope; the
 * host's frame is the modal if there is one (ADR-050). The fetch is injected (ADR-012, ADR-028). Fluent v9 tokens only (ADR-021). No
 * React 18-only API; not exported from the PCF-safe barrel.
 */

import * as React from 'react';
import { Button, Link, MessageBar, MessageBarBody, Spinner, Text, makeStyles, mergeClasses, tokens } from '@fluentui/react-components';
import type { DocketClosingService, DocketConfirmResult } from './docketClosingService';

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
  hint: {
    color: tokens.colorNeutralForeground2,
  },
});

export const CONFIRM_HINT = 'Confirming creates this Task.';
export const ASSIGNEES_NOT_FILLED_MESSAGE = "The Task was created, but its assignees weren't filled in. Set them on the Task.";

export interface ConfirmCloseProps {
  /** The closing client (`createDocketClosingService`); only `confirm` is used. */
  service: Pick<DocketClosingService, 'confirm'>;
  /** The held item's id; on a confirmation it becomes the Task. */
  itemId: string;
  /** The right the item is about (the server confirms it is the item's own). */
  rightId: string;
  /** The item's (and so the created Task's) name. */
  itemLabel?: string;
  disabled?: boolean;
  /** Opens the created Task (the host decides how: ADR-050). Absent: the Task is shown by name only. */
  onOpenTask?: (taskId: string) => void;
  onConfirmed?: (result: DocketConfirmResult) => void;
  className?: string;
}

type ConfirmState =
  | { kind: 'idle' }
  | { kind: 'busy' }
  | { kind: 'failed'; message: string }
  | { kind: 'confirmed'; result: DocketConfirmResult };

export const ConfirmClose: React.FC<ConfirmCloseProps> = ({ service, itemId, rightId, itemLabel, disabled, onOpenTask, onConfirmed, className }) => {
  const styles = useStyles();
  const [state, setState] = React.useState<ConfirmState>({ kind: 'idle' });
  // One instance shown for another item starts clean: a confirmed or failed state belongs to the item it answered.
  React.useEffect(() => {
    setState({ kind: 'idle' });
  }, [itemId]);
  const busy = state.kind === 'busy';
  const confirmed = state.kind === 'confirmed';
  const name = itemLabel ? ` ${itemLabel}` : '';

  const submit = React.useCallback(async () => {
    setState({ kind: 'busy' });
    const answer = await service.confirm({ itemId, rightId });
    if (!answer.ok) {
      setState({ kind: 'failed', message: answer.message });
      return;
    }
    setState({ kind: 'confirmed', result: answer.value });
    if (onConfirmed) onConfirmed(answer.value);
  }, [service, itemId, rightId, onConfirmed]);

  return (
    <div className={mergeClasses(styles.root, className)}>
      <div className={styles.bar}>
        <Button
          appearance="primary"
          aria-label={`Confirm${name || ' this item'}`}
          disabled={disabled || busy || confirmed}
          onClick={submit}
          icon={busy ? <Spinner size="tiny" /> : undefined}
        >
          {busy ? 'Confirming' : 'Confirm'}
        </Button>
        {!confirmed ? <Text className={styles.hint}>{CONFIRM_HINT}</Text> : null}
      </div>
      {state.kind === 'failed' ? (
        <MessageBar intent="error" role="alert">
          <MessageBarBody>{state.message}</MessageBarBody>
        </MessageBar>
      ) : null}
      <div role="status" aria-live="polite">
        {state.kind === 'confirmed' ? (
          <MessageBar intent="success">
            <MessageBarBody>
              {state.result.repeated ? 'This item was already confirmed; no second Task was created. ' : 'Task created: '}
              {onOpenTask ? (
                <Link as="button" onClick={() => onOpenTask(state.result.taskId)}>
                  {itemLabel ? `Open ${itemLabel}` : 'Open task'}
                </Link>
              ) : (
                <strong>{itemLabel ?? 'The Task'}</strong>
              )}
            </MessageBarBody>
          </MessageBar>
        ) : null}
        {state.kind === 'confirmed' && state.result.assigneesNotFilled ? (
          <MessageBar intent="warning">
            <MessageBarBody>{ASSIGNEES_NOT_FILLED_MESSAGE}</MessageBarBody>
          </MessageBar>
        ) : null}
      </div>
    </div>
  );
};
