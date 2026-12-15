import React, { useCallback, useState } from 'react';
import { Button, MessageBar, MessageBarBody, Spinner, Text, makeStyles, tokens } from '@fluentui/react-components';
import { RelatedToPicker } from '@shared/taskpane/components/RelatedToPicker';
import type { EntitySearchResult, EntityType } from '@shared/taskpane/hooks/useEntitySearch';
import {
  DOCUMENTS_LEFT_BEHIND_TEXT,
  REFILE_UNFINISHED_TEXT,
  clearConfirmText,
  recordLabel,
  refileTargetTypesFor,
  type RefileApplyResult,
  type RefileDialogInit,
} from '../refileDialogProtocol';
import type { RefileDialogBridge } from './refileDialogBridge';

/**
 * The Change / Clear filing dialog's page (task 157b). UI only: every search and the filing PATCH are the pane's,
 * through {@link RefileDialogBridge}.
 *
 * - The picker is the pane's own `RelatedToPicker`, no "+ New". Task 157c: it offers only the type the email is filed to
 *   now (`refileTargetTypesFor` — cross-type Change is an open owner question); with none to offer there is no picker
 *   and no Change, only Clear.
 * - **Change** is enabled once a record other than the current one is picked.
 * - **Clear** shows only when the email is filed; it asks "Remove this email and its saved files from {record}?" first.
 * - **Cancel** closes; nothing is sent.
 * - Outcomes: refused → the server's detail; unfinished → "The move did not finish; try again"; a change that left
 *   documents behind → success plus a line that some files could not be moved. A clean success is closed by the pane.
 * Fluent v9 semantic tokens only (ADR-021); the theme is the FluentProvider's (from the opener's `?theme=`).
 */

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalM,
    padding: `${tokens.spacingVerticalM} ${tokens.spacingHorizontalL}`,
    boxSizing: 'border-box',
    minHeight: '100vh',
    backgroundColor: tokens.colorNeutralBackground1,
    color: tokens.colorNeutralForeground1,
  },
  current: { color: tokens.colorNeutralForeground2 },
  actions: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: tokens.spacingHorizontalS,
  },
  push: { marginLeft: 'auto' },
});

type Phase =
  | { kind: 'pick' }
  | { kind: 'confirm-clear' }
  | { kind: 'working' }
  | { kind: 'done'; result: Extract<RefileApplyResult, { status: 'changed' | 'cleared' }> };

type Notice = { intent: 'error' | 'warning'; text: string } | null;

function entityTypeOf(logicalName: string | undefined): EntityType {
  return logicalName?.toLowerCase() === 'sprk_project' ? 'Project' : 'Matter';
}

function sameId(a: string, b: string): boolean {
  const norm = (id: string) => id.replace(/[{}]/g, '').toLowerCase();
  return norm(a) === norm(b);
}

export interface RefileDialogPageProps {
  init: RefileDialogInit;
  bridge: RefileDialogBridge;
}

export const RefileDialogPage: React.FC<RefileDialogPageProps> = ({ init, bridge }) => {
  const styles = useStyles();
  const current = init.currentRecord;
  const currentName = recordLabel(current);
  const targetTypes = refileTargetTypesFor(current);
  const [picked, setPicked] = useState<EntitySearchResult | null>(null);
  const [phase, setPhase] = useState<Phase>({ kind: 'pick' });
  const [notice, setNotice] = useState<Notice>(null);

  const isCurrent = (record: EntitySearchResult): boolean =>
    !!current && record.logicalName.toLowerCase() === current.entityType.toLowerCase() && sameId(record.id, current.id);

  const canChange = phase.kind === 'pick' && picked !== null && !isCurrent(picked);

  const onResult = useCallback((result: RefileApplyResult) => {
    switch (result.status) {
      case 'changed':
      case 'cleared':
        setNotice(null);
        setPhase({ kind: 'done', result });
        break;
      case 'refused':
        setNotice({ intent: 'error', text: result.detail });
        setPhase({ kind: 'pick' });
        break;
      case 'unfinished':
        setNotice({ intent: 'warning', text: REFILE_UNFINISHED_TEXT });
        setPhase({ kind: 'pick' });
        break;
      default:
        setNotice({ intent: 'error', text: result.message });
        setPhase({ kind: 'pick' });
        break;
    }
  }, []);

  const handleChange = async (): Promise<void> => {
    if (!picked || !canChange) return;
    setNotice(null);
    setPhase({ kind: 'working' });
    onResult(await bridge.change(picked));
  };

  const handleClearConfirmed = async (): Promise<void> => {
    setNotice(null);
    setPhase({ kind: 'working' });
    onResult(await bridge.clear());
  };

  if (phase.kind === 'done') {
    const { result } = phase;
    const text =
      result.status === 'changed'
        ? `This email is now filed to ${recordLabel(result.record)}.`
        : `This email is no longer filed to ${currentName}.`;
    return (
      <div className={styles.root}>
        <MessageBar intent={result.documentsLeftBehind > 0 ? 'warning' : 'success'}>
          <MessageBarBody>
            <div role="status">
              <Text block>{text}</Text>
              {result.documentsLeftBehind > 0 && <Text block>{DOCUMENTS_LEFT_BEHIND_TEXT}</Text>}
            </div>
          </MessageBarBody>
        </MessageBar>
        <div className={styles.actions}>
          <Button appearance="primary" className={styles.push} onClick={() => bridge.close()}>
            Close
          </Button>
        </div>
      </div>
    );
  }

  if (phase.kind === 'confirm-clear') {
    return (
      <div className={styles.root}>
        <Text weight="semibold" role="alertdialog" aria-live="assertive">
          {clearConfirmText(currentName)}
        </Text>
        <div className={styles.actions}>
          <Button appearance="primary" onClick={() => void handleClearConfirmed()}>
            Remove
          </Button>
          <Button onClick={() => setPhase({ kind: 'pick' })}>Back</Button>
        </div>
      </div>
    );
  }

  const working = phase.kind === 'working';
  return (
    <div className={styles.root}>
      <Text weight="semibold" size={400} as="h1">
        Change where this email is filed
      </Text>
      <Text className={styles.current}>{current ? `Filed to ${currentName}` : 'Not filed to a record'}</Text>
      {targetTypes.length > 0 && (
        <RelatedToPicker
          value={picked}
          onChange={record => {
            setPicked(record);
            setNotice(null);
          }}
          candidates={[]}
          onSearch={bridge.search}
          allowedTypes={[...targetTypes]}
          defaultType={entityTypeOf(current?.entityType)}
          disabled={working}
        />
      )}
      {notice && (
        <MessageBar intent={notice.intent}>
          <MessageBarBody>
            <span role="alert">{notice.text}</span>
          </MessageBarBody>
        </MessageBar>
      )}
      <div className={styles.actions}>
        {targetTypes.length > 0 && (
          <Button appearance="primary" disabled={!canChange} onClick={() => void handleChange()}>
            Change
          </Button>
        )}
        {current && (
          <Button
            disabled={working}
            onClick={() => {
              setNotice(null);
              setPhase({ kind: 'confirm-clear' });
            }}
          >
            Clear
          </Button>
        )}
        {working && <Spinner size="tiny" label="Saving…" />}
        <Button className={styles.push} disabled={working} onClick={() => bridge.close()}>
          Cancel
        </Button>
      </div>
    </div>
  );
};
