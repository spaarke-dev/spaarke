/**
 * The widget shell (ui://spaarke/record-card.html; spaarkeai-mcp-bff-api-r3 task 013, FR-09, NFR-06, NFR-09): a FluentProvider whose theme is
 * the host's (ADR-021) around the record card of the record the opening tool result names.
 *
 * It opens from the `structuredContent` of `spaarke_show_record` (`{ recordType, recordId, mode }`), then reads the card itself through the
 * app-only `spaarke_get_record_card` over the shared widget transport. `mode` is the card's mode (FR-09): `summary` is drawn here;
 * `confirm` (the update tool's proposal, task 044) is a placeholder until that task adds it, and is the only place 044 changes in this file.
 * The `mode` PROP overrides the mode in the opening result (a host or test that already knows it); with none, the result decides.
 *
 * The widget holds no token and opens no connection (empty CSP): every read is a tool call through the host and Open in Spaarke goes through
 * the host's `openLink`. Fluent v9 semantic tokens only; no colour is written here.
 */
import * as React from 'react';
import {
  FluentProvider,
  MessageBar,
  MessageBarBody,
  Skeleton,
  SkeletonItem,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useMcpHost } from '../../shared/mcp/mcpHostContext';
import { hostThemeName, themeFromHostContext } from '../../shared/mcp/hostTheme';
import { MESSAGES, parseOpening, type CardMode, type OpeningRecord } from './card/cardData';
import { FailureBar, SummaryCard } from './card/SummaryCard';

const useStyles = makeStyles({
  root: {
    backgroundColor: tokens.colorNeutralBackground1,
    color: tokens.colorNeutralForeground1,
    padding: tokens.spacingHorizontalM,
  },
  status: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalM,
    padding: tokens.spacingHorizontalL,
  },
});

/** How long the widget waits for the result that opened it before it says none came (the tool answers within 30 s, FR-14). */
export const RESULT_WAIT_MS = 45_000;

const NO_RECORD = 'No record arrived. Ask Copilot to show the record again.';
const NOT_CONNECTED =
  'The host connection failed, so the record card cannot open. Reload the conversation and try again.';
/** Shown for confirm mode until task 044 draws it. */
export const CONFIRM_PENDING = 'Reviewing a change to this record is not available here yet.';

export interface AppProps {
  /** The card mode, when the caller already knows it; otherwise the opening result's `mode` decides. */
  mode?: CardMode;
  resultWaitMs?: number;
  callTimeoutMs?: number;
}

/** The card for one record in one mode. Task 044 replaces the confirm placeholder with the confirm card. */
function CardBody({ record, callTimeoutMs }: { record: OpeningRecord; callTimeoutMs?: number }) {
  if (record.mode === 'confirm') {
    return (
      <MessageBar intent="info" role="status">
        <MessageBarBody>{CONFIRM_PENDING}</MessageBarBody>
      </MessageBar>
    );
  }
  return <SummaryCard record={record} callTimeoutMs={callTimeoutMs} />;
}

function Shell({ mode, resultWaitMs = RESULT_WAIT_MS, callTimeoutMs }: AppProps) {
  const styles = useStyles();
  const { isConnected, error, toolResult } = useMcpHost();
  const [gaveUp, setGaveUp] = React.useState(false);

  const opening = React.useMemo(
    () => (toolResult === null || toolResult === undefined ? null : parseOpening(toolResult)),
    [toolResult]
  );

  React.useEffect(() => {
    if (!isConnected || opening) return undefined;
    const timer = setTimeout(() => setGaveUp(true), resultWaitMs);
    return () => clearTimeout(timer);
  }, [isConnected, opening, resultWaitMs]);

  let body: React.ReactNode;
  if (opening?.status === 'opening') {
    body = <CardBody record={{ ...opening.opening, mode: mode ?? opening.opening.mode }} callTimeoutMs={callTimeoutMs} />;
  } else if (opening?.status === 'failed') {
    body = <FailureBar failure={opening} />;
  } else if (opening) {
    body = (
      <MessageBar intent="error" role="alert">
        <MessageBarBody>{MESSAGES.malformed}</MessageBarBody>
      </MessageBar>
    );
  } else if (error) {
    body = (
      <MessageBar intent="error" role="alert">
        <MessageBarBody>{NOT_CONNECTED}</MessageBarBody>
      </MessageBar>
    );
  } else if (gaveUp) {
    body = (
      <MessageBar intent="warning" role="alert">
        <MessageBarBody>{NO_RECORD}</MessageBarBody>
      </MessageBar>
    );
  } else {
    body = (
      <div role="status" aria-busy="true" aria-label="Opening the record card">
        <Skeleton aria-hidden="true">
          <SkeletonItem size={24} />
          <SkeletonItem size={16} />
        </Skeleton>
      </div>
    );
  }

  return (
    <main className={styles.root} aria-label="Spaarke record card">
      {opening?.status === 'opening' ? body : <div className={styles.status}>{body}</div>}
    </main>
  );
}

export function App({ mode, resultWaitMs, callTimeoutMs }: AppProps = {}) {
  const { hostContext } = useMcpHost();
  return (
    <FluentProvider theme={themeFromHostContext(hostContext)} data-theme={hostThemeName(hostContext)}>
      <Shell mode={mode} resultWaitMs={resultWaitMs} callTimeoutMs={callTimeoutMs} />
    </FluentProvider>
  );
}
