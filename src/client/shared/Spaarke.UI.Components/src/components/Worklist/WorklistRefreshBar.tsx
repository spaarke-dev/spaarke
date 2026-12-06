/**
 * WorklistRefreshBar - the Worklist's "Check for new items" row: when items were last checked, the button that asks for a check
 * now, and the progress while one runs. A part of WorklistWidget (not exported); the state is `useWorklistRefresh`'s.
 *
 * Fluent v9 tokens only (ADR-021). No React 18-only API (shared with PCF hosts).
 */

import * as React from 'react';
import { Button, Caption1, Spinner, makeStyles, tokens } from '@fluentui/react-components';
import { ArrowSyncRegular } from '@fluentui/react-icons';
import { formatCheckedAt } from './useWorklistRefresh';
import type { UseWorklistRefresh } from './useWorklistRefresh';

export interface WorklistRefreshBarProps {
  refresh: UseWorklistRefresh;
  /** "Now" for "today at" / "yesterday at". */
  now: Date;
}

const useStyles = makeStyles({
  root: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'flex-end',
    flexWrap: 'wrap',
    columnGap: tokens.spacingHorizontalS,
    rowGap: tokens.spacingVerticalXS,
    minWidth: 0,
  },
  status: {
    display: 'flex',
    alignItems: 'center',
    columnGap: tokens.spacingHorizontalXS,
    color: tokens.colorNeutralForeground3,
  },
});

export const WorklistRefreshBar: React.FC<WorklistRefreshBarProps> = ({ refresh, now }) => {
  const styles = useStyles();
  const { status, checking, start } = refresh;
  const checkedAt = status?.lastEvaluatedOn ? formatCheckedAt(status.lastEvaluatedOn, now) : null;

  return (
    <div className={styles.root} data-testid="worklist-refresh">
      <span className={styles.status} role="status" aria-live="polite" data-testid="worklist-refresh-status">
        {checking ? (
          <>
            <Spinner size="extra-tiny" aria-hidden />
            <Caption1>Checking for new items…</Caption1>
          </>
        ) : status ? (
          <Caption1>{checkedAt ? `Last checked ${checkedAt}` : 'Not checked yet'}</Caption1>
        ) : null}
      </span>
      <Button
        size="small"
        appearance="subtle"
        icon={<ArrowSyncRegular />}
        disabled={checking}
        onClick={start}
        data-testid="worklist-refresh-button"
      >
        Check for new items
      </Button>
    </div>
  );
};

WorklistRefreshBar.displayName = 'WorklistRefreshBar';
