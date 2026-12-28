/**
 * Shows one failed call: the plain message for its `errorCode`, any ratchet violations by topic id and kind, and a Reload action when the
 * layer changed under the edit. Nothing here decides anything; the text comes from `services/refusals.ts` and the violations are the
 * server's list, unchanged.
 */

import * as React from 'react';
import { Button, MessageBar, MessageBarActions, MessageBarBody, MessageBarTitle, makeStyles, tokens } from '@fluentui/react-components';
import type { ApiFailure, LayerKind } from '../services/profileApi';
import { describeFailure, isConflict, violationMessage } from '../services/refusals';
import { label } from '../services/profileModel';

const useStyles = makeStyles({
  list: {
    marginTop: tokens.spacingVerticalXS,
    marginBottom: 0,
    paddingLeft: tokens.spacingHorizontalL,
  },
  meta: {
    display: 'block',
    marginTop: tokens.spacingVerticalXS,
    color: tokens.colorNeutralForeground3,
    fontSize: tokens.fontSizeBase200,
  },
});

export interface RefusalBannerProps {
  failure: ApiFailure;
  onReload: () => void;
  onDismiss: () => void;
  /** Always offer Reload (a failed read), not only for a conflict. */
  alwaysReload?: boolean;
}

export const RefusalBanner: React.FC<RefusalBannerProps> = ({ failure, onReload, onDismiss, alwaysReload = false }) => {
  const s = useStyles();
  const message = describeFailure(failure);
  const offerReload = alwaysReload || isConflict(failure) || failure.errorCode === 'PROFILE_WRITE_UNKNOWN';
  const intent = message.kind === 'conflict' ? 'warning' : 'error';

  return (
    <div data-testid="refusal-banner" data-error-code={failure.errorCode ?? ''}>
      <MessageBar intent={intent} layout="multiline" politeness="assertive">
        <MessageBarBody>
          <MessageBarTitle>{message.title}</MessageBarTitle>
          {message.body}
          {failure.violations.length > 0 && (
            <ul className={s.list} aria-label="Refused items">
              {failure.violations.map((v, i) => (
                <li key={`${v.kind}-${v.subject}-${i}`}>
                  <strong>{v.subject}</strong>: {violationMessage(v.kind)} ({label(v.layer as LayerKind)} layer)
                </li>
              ))}
            </ul>
          )}
          {failure.correlationId && <span className={s.meta}>Reference: {failure.correlationId}</span>}
        </MessageBarBody>
        <MessageBarActions>
          {offerReload && (
            <Button size="small" appearance="primary" onClick={onReload}>
              Reload
            </Button>
          )}
          <Button size="small" onClick={onDismiss}>
            Dismiss
          </Button>
        </MessageBarActions>
      </MessageBar>
    </div>
  );
};
