/**
 * The widget shell (ui://spaarke/submit-request.html; spaarke-intake-pipeline-r1 task 044, FR-21): a FluentProvider whose theme is the host's
 * (ADR-021) around the submit card of the document that the opening tool result names.
 *
 * It opens from the `structuredContent` of `spaarke_submit_request`. It holds no token and opens no connection (empty CSP): Submit is one
 * app-only tool call through the host, and Open in Spaarke goes through the host's `openLink`.
 *
 * COMPONENT JUSTIFICATION (CLAUDE.md section 11).
 *   Existing: the record card widget (spaarke-record-card) and the shared widget MCP transport and host context.
 *   Extension: the transport, host context and theme are reused as they are; the record card draws a matter or project, not a submit.
 *   Cost of doing nothing: a Copilot user cannot submit a stored document (FR-21).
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
import { SubmitCard } from './submit/SubmitCard';
import { TEXT, parseOpening } from './submit/submitData';

const useStyles = makeStyles({
  root: {
    backgroundColor: tokens.colorNeutralBackground1,
    color: tokens.colorNeutralForeground1,
    padding: tokens.spacingHorizontalL,
  },
});

/** How long the widget waits for the result that opened it before it says none came (as the record card). */
export const RESULT_WAIT_MS = 45_000;

export const NO_RESULT = 'No document arrived. Ask Copilot to open the submit card again.';
export const NOT_CONNECTED =
  'The host connection failed, so the submit card cannot open. Reload the conversation and try again.';
export const OPENING = 'Opening the submit card';

export interface AppProps {
  resultWaitMs?: number;
  callTimeoutMs?: number;
}

function Line({ intent, text }: { intent: 'error' | 'warning'; text: string }) {
  return (
    <MessageBar intent={intent} role="alert">
      <MessageBarBody>{text}</MessageBarBody>
    </MessageBar>
  );
}

function Shell({ resultWaitMs = RESULT_WAIT_MS, callTimeoutMs }: AppProps) {
  const styles = useStyles();
  const { isConnected, error, toolResult } = useMcpHost();
  const [gaveUp, setGaveUp] = React.useState(false);

  const outcome = React.useMemo(
    () => (toolResult === null || toolResult === undefined ? null : parseOpening(toolResult)),
    [toolResult]
  );

  React.useEffect(() => {
    if (!isConnected || outcome) return undefined;
    const timer = setTimeout(() => setGaveUp(true), resultWaitMs);
    return () => clearTimeout(timer);
  }, [isConnected, outcome, resultWaitMs]);

  let body: React.ReactNode;
  if (outcome?.status === 'opening') {
    // A new card key is a new card: nothing of an earlier press carries over.
    body = <SubmitCard key={outcome.opening.cardKey} opening={outcome.opening} callTimeoutMs={callTimeoutMs} />;
  } else if (outcome) {
    body = <Line intent="error" text={outcome.status === 'failed' ? outcome.message : TEXT.malformed} />;
  } else if (error) {
    body = <Line intent="error" text={NOT_CONNECTED} />;
  } else if (gaveUp) {
    body = <Line intent="warning" text={NO_RESULT} />;
  } else {
    body = (
      <div role="status" aria-busy="true" aria-label={OPENING}>
        <Skeleton aria-hidden="true">
          <SkeletonItem size={24} />
          <SkeletonItem size={16} />
        </Skeleton>
      </div>
    );
  }

  return (
    <main className={styles.root} aria-label="Spaarke submit a request">
      {body}
    </main>
  );
}

export function App(props: AppProps = {}) {
  const { hostContext } = useMcpHost();
  return (
    <FluentProvider theme={themeFromHostContext(hostContext)} data-theme={hostThemeName(hostContext)}>
      <Shell {...props} />
    </FluentProvider>
  );
}
