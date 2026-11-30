/**
 * WorklistRowActionButton - the host's one action on one worklist row (the intake Claim), shown under the row's line.
 *
 * Part of `WorklistWidget`, like `IssueLine` is part of `MatterCard`: not exported from the barrel. It is a button beside the line,
 * never inside it (the line is itself one button, so a nested one would be invalid). One call per click: the button is disabled while
 * the host's `run` is out, and a second click in that window sends nothing. The host's `message` is shown as it comes; a success
 * calls `onDone` (the widget reads the lists again) and the button goes away, a refusal keeps the button so the person can try again.
 *
 * Task: spaarke-intake-pipeline-r1, task 019. Fluent v9 tokens only (ADR-021). No React 18-only API (shared with PCF hosts).
 */

import * as React from 'react';
import { Button, Caption1, Spinner, makeStyles, tokens } from '@fluentui/react-components';
import type { WorklistRowAction } from './types';

export interface WorklistRowActionButtonProps {
  action: WorklistRowAction;
  /** Called after the host answered `ok: true`. */
  onDone: () => void;
}

const useStyles = makeStyles({
  row: {
    display: 'flex',
    alignItems: 'center',
    flexWrap: 'wrap',
    columnGap: tokens.spacingHorizontalS,
    paddingLeft: tokens.spacingHorizontalS,
    paddingRight: tokens.spacingHorizontalS,
    paddingBottom: tokens.spacingVerticalXS,
  },
  ok: { color: tokens.colorNeutralForeground3 },
  failed: { color: tokens.colorPaletteRedForeground1 },
});

const FAILED = 'This step could not be completed. Try again.';

export const WorklistRowActionButton: React.FC<WorklistRowActionButtonProps> = ({ action, onDone }) => {
  const styles = useStyles();
  const [running, setRunning] = React.useState(false);
  const [done, setDone] = React.useState(false);
  const [result, setResult] = React.useState<{ ok: boolean; message: string } | null>(null);
  // A ref as well as state: two clicks in one tick both see the state as not running.
  const inFlight = React.useRef(false);
  const mounted = React.useRef(true);
  React.useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  const click = async () => {
    if (inFlight.current || done) return;
    inFlight.current = true;
    setRunning(true);
    setResult(null);
    let answer: { ok: boolean; message: string };
    try {
      answer = await action.run();
    } catch {
      // The host's error text is not shown (it may name a record); a rejection is a plain failure.
      answer = { ok: false, message: FAILED };
    }
    inFlight.current = false;
    if (!mounted.current) return;
    setRunning(false);
    setResult(answer);
    if (answer.ok) {
      setDone(true);
      onDone();
    }
  };

  return (
    <div className={styles.row} data-testid="row-action">
      {!done && (
        <Button
          size="small"
          appearance="subtle"
          disabled={running}
          icon={running ? <Spinner size="extra-tiny" /> : undefined}
          onClick={() => void click()}
          data-testid="row-action-button"
        >
          {action.label}
        </Button>
      )}
      {result && (
        <Caption1 className={result.ok ? styles.ok : styles.failed} role="status" data-testid="row-action-result">
          {result.message}
        </Caption1>
      )}
    </div>
  );
};

WorklistRowActionButton.displayName = 'WorklistRowActionButton';
