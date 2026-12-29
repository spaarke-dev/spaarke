/**
 * ContentStateMessage.tsx
 *
 * What a surface shows in place of content the server returned with a state: `unavailable` (no longer available to the person)
 * or `try-again` (it could not be loaded just now). Names nothing: the server sends no title with either.
 *
 * Built on {@link EmptyState}, which announces the message to assistive technology. Shared because a workspace tab and the
 * Compose editor show the same two messages.
 */

import * as React from 'react';
import { Button, Spinner, makeStyles, tokens } from '@fluentui/react-components';
import { ArrowClockwiseRegular, LockClosedRegular } from '@fluentui/react-icons';
import { EmptyState } from './EmptyState';

export type ContentState = 'unavailable' | 'try-again';

/** The message of each state. */
export const CONTENT_STATE_MESSAGES: Readonly<Record<ContentState, string>> = {
  unavailable: 'This content is no longer available to you',
  'try-again': 'This content could not be loaded just now',
};

const useStyles = makeStyles({
  icon: { color: tokens.colorNeutralForeground3 },
});

export interface ContentStateMessageProps {
  state: ContentState;
  /** Asks the server again. The button is shown for `try-again` only. */
  onTryAgain?: () => void;
  /** A new attempt is under way: the button is disabled and shows a spinner. */
  isTrying?: boolean;
  className?: string;
}

export const ContentStateMessage: React.FC<ContentStateMessageProps> = ({ state, onTryAgain, isTrying, className }) => {
  const styles = useStyles();
  return (
    <EmptyState
      size="compact"
      className={className}
      icon={
        state === 'unavailable' ? (
          <LockClosedRegular className={styles.icon} />
        ) : (
          <ArrowClockwiseRegular className={styles.icon} />
        )
      }
      heading={CONTENT_STATE_MESSAGES[state]}
      footer={
        state === 'try-again' && onTryAgain ? (
          <Button
            appearance="primary"
            onClick={onTryAgain}
            disabled={isTrying}
            icon={isTrying ? <Spinner size="extra-tiny" /> : undefined}
          >
            Try again
          </Button>
        ) : undefined
      }
    />
  );
};
