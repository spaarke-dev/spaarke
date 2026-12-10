/**
 * AccessNoticeBar component
 *
 * Tells the user the server could not confirm which documents they may open (#3528).
 *
 * - `unavailable`: the list is empty because the check did not run, not because nothing matched. Warning bar with a
 *   Retry action that runs the same search again.
 * - `partial`: results are shown, but a check did not run, so some may be missing. A small warning bar above them.
 * - `withheld`: results are shown and some were withheld by access (PARTIAL_RESULTS alone). An info bar, no Retry.
 *
 * The text never names a timeout or any other cause, and is never "no results" or a permission error. Colors come
 * from the Fluent v9 MessageBar's own tokens (ADR-021).
 */

import * as React from 'react';
import { makeStyles, tokens, Button, MessageBar, MessageBarBody, MessageBarActions } from '@fluentui/react-components';
import {
  ACCESS_PARTIAL_MESSAGE,
  ACCESS_UNAVAILABLE_MESSAGE,
  ACCESS_WITHHELD_MESSAGE,
  type AccessNotice,
} from '../services/accessNotice';

const useStyles = makeStyles({
  bar: {
    width: '100%',
    boxSizing: 'border-box',
    paddingTop: tokens.spacingVerticalS,
    paddingBottom: tokens.spacingVerticalS,
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
  },
});

export interface IAccessNoticeBarProps {
  notice: AccessNotice;
  /** Runs the same search again (the empty-list Retry). */
  onRetry: () => void;
}

export const AccessNoticeBar: React.FC<IAccessNoticeBarProps> = ({ notice, onRetry }) => {
  const styles = useStyles();

  if (notice === 'unavailable') {
    return (
      <div className={styles.bar}>
        <MessageBar intent="warning" layout="multiline" data-testid="access-notice-unavailable">
          <MessageBarBody>{ACCESS_UNAVAILABLE_MESSAGE}</MessageBarBody>
          <MessageBarActions>
            <Button size="small" onClick={onRetry} data-testid="access-notice-retry">
              Retry
            </Button>
          </MessageBarActions>
        </MessageBar>
      </div>
    );
  }

  if (notice === 'withheld') {
    return (
      <div className={styles.bar}>
        <MessageBar intent="info" layout="multiline" data-testid="access-notice-withheld">
          <MessageBarBody>{ACCESS_WITHHELD_MESSAGE}</MessageBarBody>
        </MessageBar>
      </div>
    );
  }

  return (
    <div className={styles.bar}>
      <MessageBar intent="warning" layout="multiline" data-testid="access-notice-partial">
        <MessageBarBody>{ACCESS_PARTIAL_MESSAGE}</MessageBarBody>
      </MessageBar>
    </div>
  );
};

export default AccessNoticeBar;
