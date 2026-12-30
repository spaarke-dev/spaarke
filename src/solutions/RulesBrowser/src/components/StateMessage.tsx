/** A centred title and sentence with an optional button: the no-access, no-release, failure and empty states of the rules browser. */

import * as React from 'react';
import { Button, Text, makeStyles, tokens } from '@fluentui/react-components';

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    justifyContent: 'center',
    textAlign: 'center',
    height: '100%',
    width: '100%',
    gap: tokens.spacingVerticalM,
    padding: tokens.spacingHorizontalXXL,
    boxSizing: 'border-box',
    backgroundColor: tokens.colorNeutralBackground1,
    color: tokens.colorNeutralForeground1,
  },
  body: { maxWidth: '480px', color: tokens.colorNeutralForeground2 },
});

export interface StateMessageProps {
  testId: string;
  title: string;
  body: string;
  /** The button's label (with `onAction`). */
  actionLabel?: string;
  onAction?: () => void;
}

export const StateMessage: React.FC<StateMessageProps> = ({ testId, title, body, actionLabel, onAction }) => {
  const s = useStyles();
  return (
    <div className={s.root} data-testid={testId} role="status">
      <Text weight="semibold" size={500}>
        {title}
      </Text>
      <Text className={s.body}>{body}</Text>
      {onAction && actionLabel && (
        <Button appearance="primary" onClick={onAction}>
          {actionLabel}
        </Button>
      )}
    </div>
  );
};
