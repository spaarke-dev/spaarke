/**
 * AccessNoticeBar -- tells the user the server could not confirm which results they may open (#3528).
 *
 * - `unavailable`: the page is empty because the check did not run, not because nothing matched. Warning bar with a
 *   Retry action that runs the same search again.
 * - `partial`: results are shown, but a check did not run, so some may be missing. A small warning bar above them.
 * - `withheld`: results are shown and some were withheld by access (PARTIAL_RESULTS alone). An info bar, no Retry.
 *
 * The text never names a timeout or any other cause, and is never "no results" or a permission error. All colors come
 * from the Fluent v9 MessageBar's own tokens (ADR-021).
 */

import React from 'react';
import { MessageBar, MessageBarActions, MessageBarBody, Button, makeStyles, tokens } from '@fluentui/react-components';
import {
  ACCESS_PARTIAL_MESSAGE,
  ACCESS_WITHHELD_MESSAGE,
  accessUnavailableMessage,
  type AccessNotice,
  type AccessNoticeNoun,
} from '../utils/accessNotice';

const useStyles = makeStyles({
  bar: {
    paddingTop: tokens.spacingVerticalS,
    paddingBottom: tokens.spacingVerticalS,
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
  },
});

export interface AccessNoticeBarProps {
  notice: AccessNotice;
  /** What the search returns, for the empty-page text. */
  noun: AccessNoticeNoun;
  /** Runs the same search again (the empty-page Retry). */
  onRetry: () => void;
}

export const AccessNoticeBar: React.FC<AccessNoticeBarProps> = ({ notice, noun, onRetry }) => {
  const styles = useStyles();

  if (notice === 'unavailable') {
    return (
      <div className={styles.bar}>
        <MessageBar intent="warning" layout="multiline" data-testid="access-notice-unavailable">
          <MessageBarBody>{accessUnavailableMessage(noun)}</MessageBarBody>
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
