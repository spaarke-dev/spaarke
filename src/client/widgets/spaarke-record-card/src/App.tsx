/**
 * The widget shell (ui://spaarke/record-card.html; spaarkeai-mcp-bff-api-r3 task 013, FR-09, NFR-06, NFR-09): a FluentProvider whose theme is
 * the host's (ADR-021) around the record card of the record the opening tool result names.
 *
 * It opens from the `structuredContent` of `spaarke_show_record` (`{ recordType, recordId, mode }`), then reads the card itself through the
 * app-only `spaarke_get_record_card` over the shared widget transport. `mode` is the card's mode (FR-09): `summary` is drawn here;
 * `confirm` (task 044) opens from `spaarke_update_record`'s `{ draftId, mode: 'confirm' }`: the confirm card reads the proposal through the app-only
 * `spaarke_get_record_draft`, and on Save this shell switches to the summary card with the values the save returned.
 * The `mode` PROP overrides the mode in the opening result (a host or test that already knows it); with none, the result decides. A mode that
 * the opening result cannot serve (confirm without a draft id, summary without a record) is the one-line malformed error.
 *
 * The widget holds no token and opens no connection (empty CSP): every read is a tool call through the host and Open in Spaarke goes through
 * the host's `openLink`. Fluent v9 semantic tokens only; no colour is written here.
 */
import * as React from 'react';
import { FluentProvider, MessageBar, MessageBarBody, Skeleton, SkeletonItem, makeStyles, tokens } from '@fluentui/react-components';
import { useMcpHost } from '../../shared/mcp/mcpHostContext';
import { hostThemeName, themeFromHostContext } from '../../shared/mcp/hostTheme';
import { MESSAGES, parseOpening, type CardMode } from './card/cardData';
import { FailureBar, SummaryCard, SummaryCardView } from './card/SummaryCard';
import { ConfirmCard, type SavedChanges } from './confirm/ConfirmCard';
import { CONFIRM_MESSAGES } from './confirm/proposalTools';
import type { PollOptions } from './confirm/useProposal';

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
  flow: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalM,
  },
});

/** How long the widget waits for the result that opened it before it says none came (the tool answers within 30 s, FR-14). */
export const RESULT_WAIT_MS = 45_000;

const NO_RECORD = 'No record arrived. Ask Copilot to show the record again.';
const NOT_CONNECTED = 'The host connection failed, so the record card cannot open. Reload the conversation and try again.';

export interface AppProps {
  /** The card mode, when the caller already knows it; otherwise the opening result's `mode` decides. */
  mode?: CardMode;
  resultWaitMs?: number;
  callTimeoutMs?: number;
  /** How the confirm card follows the file job (a test shortens it). */
  polling?: PollOptions;
}

function Malformed({ text }: { text: string }) {
  return (
    <MessageBar intent="error" role="alert">
      <MessageBarBody>{text}</MessageBarBody>
    </MessageBar>
  );
}

/** Confirm mode, then (after Save) summary mode with the values the save returned. */
function ConfirmFlow({ draftId, callTimeoutMs, polling }: { draftId: string; callTimeoutMs?: number; polling?: PollOptions }) {
  const styles = useStyles();
  const [saved, setSaved] = React.useState<SavedChanges | null>(null);
  if (!saved) return <ConfirmCard draftId={draftId} callTimeoutMs={callTimeoutMs} polling={polling} onSaved={setSaved} />;
  // The server's own lines, as sent: a warning = a file was NOT saved; a notice = information only.
  return (
    <div className={styles.flow}>
      <MessageBar intent="success" role="status">
        <MessageBarBody>{saved.fileOnly ? CONFIRM_MESSAGES.savedFile : 'Saved.'}</MessageBarBody>
      </MessageBar>
      {saved.warnings.map((line, i) => (
        <MessageBar key={`w${i}`} intent="warning" role="status">
          <MessageBarBody>{line}</MessageBarBody>
        </MessageBar>
      ))}
      {saved.notices.map((line, i) => (
        <MessageBar key={`n${i}`} intent="info" role="status">
          <MessageBarBody>{line}</MessageBarBody>
        </MessageBar>
      ))}
      {saved.card ? (
        <SummaryCardView card={saved.card} />
      ) : (
        // The save worked but its card was not readable here: read the record's card the way summary mode does.
        <SummaryCard record={{ recordType: saved.recordType, recordId: saved.recordId, mode: 'summary' }} callTimeoutMs={callTimeoutMs} />
      )}
    </div>
  );
}

function Shell({ mode, resultWaitMs = RESULT_WAIT_MS, callTimeoutMs, polling }: AppProps) {
  const styles = useStyles();
  const { isConnected, error, toolResult } = useMcpHost();
  const [gaveUp, setGaveUp] = React.useState(false);

  const opening = React.useMemo(() => (toolResult === null || toolResult === undefined ? null : parseOpening(toolResult)), [toolResult]);

  React.useEffect(() => {
    if (!isConnected || opening) return undefined;
    const timer = setTimeout(() => setGaveUp(true), resultWaitMs);
    return () => clearTimeout(timer);
  }, [isConnected, opening, resultWaitMs]);

  let body: React.ReactNode;
  if (opening?.status === 'unchanged') {
    body = (
      <MessageBar intent="info" role="status">
        <MessageBarBody>{CONFIRM_MESSAGES.unchanged}</MessageBarBody>
      </MessageBar>
    );
  } else if (opening?.status === 'confirm') {
    body =
      mode === 'summary' ? (
        <Malformed text={MESSAGES.malformed} />
      ) : (
        <ConfirmFlow key={opening.draftId} draftId={opening.draftId} callTimeoutMs={callTimeoutMs} polling={polling} />
      );
  } else if (opening?.status === 'opening') {
    // Confirm mode needs a proposal (a draft id); an opening that names a record only can be shown as a summary, never as a confirm card.
    body =
      (mode ?? opening.opening.mode) === 'confirm' ? (
        <Malformed text={CONFIRM_MESSAGES.malformed} />
      ) : (
        <SummaryCard record={{ ...opening.opening, mode: 'summary' }} callTimeoutMs={callTimeoutMs} />
      );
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
      {opening?.status === 'confirm' || opening?.status === 'opening' ? body : <div className={styles.status}>{body}</div>}
    </main>
  );
}

export function App({ mode, resultWaitMs, callTimeoutMs, polling }: AppProps = {}) {
  const { hostContext } = useMcpHost();
  return (
    <FluentProvider theme={themeFromHostContext(hostContext)} data-theme={hostThemeName(hostContext)}>
      <Shell mode={mode} resultWaitMs={resultWaitMs} callTimeoutMs={callTimeoutMs} polling={polling} />
    </FluentProvider>
  );
}
