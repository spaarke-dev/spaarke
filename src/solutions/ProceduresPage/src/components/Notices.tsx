/**
 * Notices and badges of the Procedures page (ebilling-r1 task 196; RuleReview `components/Notices.tsx` shape). Fluent v9 semantic tokens
 * only (ADR-021): nothing here names a colour, so light, dark and high-contrast follow the host theme.
 *
 * A failure shows the server's message as returned, with its stable code (uac-r2 condition 6); the page adds its own sentence only to say
 * what it did (reloaded, hid the buttons) or what to do next.
 */

import * as React from 'react';
import {
  Button,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  MessageBarTitle,
  Text,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { StatusBadge, type StatusBadgeTone } from '@spaarke/ui-components';
import { describeFailure } from '../services/procedureApi';
import type { Notice } from '../services/procedureActions';

const useStyles = makeStyles({
  line: { display: 'block' },
  list: { margin: 0, marginTop: tokens.spacingVerticalXS, paddingLeft: tokens.spacingHorizontalL },
  code: { color: tokens.colorNeutralForeground3, fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200 },
});

export interface NoticeBarProps {
  notice: Notice;
  onDismiss?: () => void;
  onOpenRules?: () => void;
  onRetry?: () => void;
  /** Hide the per-field list (the dialog shows the errors next to its fields). */
  hideFieldErrors?: boolean;
}

export const NoticeBar: React.FC<NoticeBarProps> = ({ notice, onDismiss, onOpenRules, onRetry, hideFieldErrors }) => {
  const s = useStyles();
  const { failure } = notice;
  return (
    <MessageBar intent={notice.intent} layout="multiline" role={notice.intent === 'error' ? 'alert' : 'status'} data-testid="notice-bar">
      <MessageBarBody>
        {notice.title && <MessageBarTitle>{notice.title}</MessageBarTitle>}
        {notice.lines.map((line, i) => (
          <span key={i} className={s.line}>
            {line}
          </span>
        ))}
        {failure && <span className={s.line}>{describeFailure(failure)}</span>}
        {failure && !hideFieldErrors && failure.errors.length > 0 && (
          <ul className={s.list} data-testid="notice-errors">
            {failure.errors.map((e, i) => (
              <li key={`${e.policyId ?? 'x'}-${e.field}-${i}`}>
                {e.rule ? <strong>{e.rule}</strong> : null}
                {e.rule ? ' - ' : ''}
                {e.field ? `${e.field}: ` : ''}
                {e.message}
                {e.reason ? <span className={s.code}> ({e.reason})</span> : null}
              </li>
            ))}
          </ul>
        )}
      </MessageBarBody>
      {(onDismiss || (notice.openRules && onOpenRules) || (notice.retry && onRetry)) && (
        <MessageBarActions>
          {notice.retry && onRetry && (
            <Button appearance="primary" size="small" onClick={onRetry} data-testid="notice-retry">
              {notice.retryLabel ?? 'Retry'}
            </Button>
          )}
          {notice.openRules && onOpenRules && (
            <Button size="small" onClick={onOpenRules} data-testid="notice-open-rules">
              Open rules
            </Button>
          )}
          {onDismiss && (
            <Button appearance="transparent" size="small" onClick={onDismiss}>
              Dismiss
            </Button>
          )}
        </MessageBarActions>
      )}
    </MessageBar>
  );
};

const usePage = makeStyles({
  page: {
    display: 'flex', flexDirection: 'column', alignItems: 'center', justifyContent: 'center', height: '100%',
    gap: tokens.spacingVerticalM, padding: tokens.spacingHorizontalXXL, textAlign: 'center', boxSizing: 'border-box',
    backgroundColor: tokens.colorNeutralBackground1, color: tokens.colorNeutralForeground1,
  },
});

/** A full-page notice (eBilling switched off, a Procedure that is not available). */
export const PageNotice: React.FC<{ testId: string; title: string; children: React.ReactNode; actions?: React.ReactNode }> = ({
  testId, title, children, actions,
}) => {
  const s = usePage();
  return (
    <div className={s.page} data-testid={testId} role="status">
      <Text weight="semibold" size={500}>
        {title}
      </Text>
      <Text>{children}</Text>
      {actions}
    </div>
  );
};

const PROCEDURE_TONE: Record<string, StatusBadgeTone> = { Active: 'success', Retired: 'warning' };
const VERSION_TONE: Record<string, StatusBadgeTone> = { Draft: 'neutral', Active: 'success', Superseded: 'info', Retired: 'warning' };

export const ProcedureStatusBadge: React.FC<{ status: string }> = ({ status }) => (
  <StatusBadge label={status} tone={PROCEDURE_TONE[status] ?? 'neutral'} />
);

export const VersionStatusBadge: React.FC<{ status: string }> = ({ status }) => (
  <StatusBadge label={status} tone={VERSION_TONE[status] ?? 'neutral'} />
);
