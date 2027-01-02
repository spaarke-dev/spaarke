/**
 * The widget shell (ui://spaarke/email-compose.html; spaarkeai-mcp-bff-api-r2 task 040, FR-12, FR-16, NFR-06, NFR-09): a FluentProvider whose
 * theme is the host's (ADR-021) around the Console's `EmailComposer`, opened on the draft of `spaarke_compose_email`.
 *
 * What the user sees (v1, owner 2026-11-25): To and Cc, subject, the rich body, the regarding matter as a fixed "Related to" chip, and
 * attachments chosen from that matter's documents (the suggested ones are already attached; Attach > "Link documents" lists the rest).
 * Not drawn: Bcc, the From switcher, Internal Only, templates, AI draft, local files and recipient lookups. The composer hides each
 * control whose host callback is missing, and `useMcpEmailHostProps` sets the engine's own switches (`sendMode`, `showBcc`,
 * `showInternalOnly`, `associationsRemovable`) for the three controls that have no callback to leave out.
 *
 * Send is the user's: the composer sends through the host's `authenticatedFetch` adapter, which calls the app-only `spaarke_send_email`
 * over the shared widget MCP transport (a model cannot call it). The idempotency key is the host's live getter: it is NOT passed to the
 * composer, which has no such prop. The widget holds no token and opens no connection (empty CSP): every read and write is a tool call
 * through the host. Fluent v9 semantic tokens only; no colour is written here.
 *
 * A tool call that gets no answer (the host never replies within `callTimeoutMs`, or its bridge fails) is an unknown outcome: the transport
 * returns no `structuredContent`, the email host reads it as status 0 / `NETWORK`, and the composer says the email may not have been sent
 * and keeps the draft and its key, so pressing Send again replays the same request (never a second email). Nothing retries by itself.
 */
import * as React from 'react';
import {
  FluentProvider,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  Spinner,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { EmailComposer } from '@spaarke/ui-components/components/EmailComposer/EmailComposer';
import { useMcpEmailHostProps } from '@spaarke/ui-components/components/EmailComposer/useMcpEmailHostProps';
import type {
  McpDocumentListOutcome,
  McpMatterDocument,
} from '@spaarke/ui-components/components/EmailComposer/createMcpEmailComposeHandlers';
import type { IAttachmentItem } from '@spaarke/ui-components/components/EmailComposer/EmailComposer.types';
import { useMcpHost } from '../../shared/mcp/mcpHostContext';
import { hostThemeName, themeFromHostContext } from '../../shared/mcp/hostTheme';
import { useWidgetMcpTransport } from '../../shared/mcp/widgetMcpTransport';
import { parseComposeResult, type ComposeDraft } from './compose/draft';
import { DocumentPicker, type PickerRequest } from './compose/DocumentPicker';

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
  composer: {
    minHeight: '480px',
  },
});

/** How long the widget waits for the result that opened it before it says none came (the tool answers within 30 s, FR-14). */
export const RESULT_WAIT_MS = 45_000;

/**
 * How long one tool call (the send, or the matter's document list) may wait for the host before the widget gives up on an answer.
 * A send is expected within 15 s (NFR-01); the host's own request timeout is 60 s, so this answers first. The give-up is an UNKNOWN
 * outcome, never a refusal and never a retry (see the file header).
 */
export const CALL_TIMEOUT_MS = 45_000;

const NO_DRAFT = 'No email draft arrived. Ask for the draft again in the chat.';
const NOT_CONNECTED =
  'The host connection failed, so the email draft cannot open. Reload the conversation and try again.';
export const SENT_TITLE = 'Email sent';
export const SENT_FILED = 'It was filed under the matter in Spaarke.';
export const SENT_NOT_FILED =
  'Its copy or its attachments were not fully saved under the matter in Spaarke. Do not send it again. If something you need is missing from the matter, ask your administrator.';
/** The composer's attachment row for a document the draft suggested: attached from the start, as `Link documents` would attach it. */
function suggestedAttachments(draft: ComposeDraft): IAttachmentItem[] {
  return draft.suggestedDocuments.map(doc => ({
    id: `doc:${doc.id}`,
    source: 'related',
    fileName: doc.name,
    sizeBytes: doc.sizeBytes ?? 0,
    documentId: doc.id,
    selected: true,
    linkSelected: false,
  }));
}

function ComposeSurface({ draft, callTimeoutMs }: { draft: ComposeDraft; callTimeoutMs: number }) {
  const styles = useStyles();
  const transport = useWidgetMcpTransport({ timeoutMs: callTimeoutMs });
  const [sent, setSent] = React.useState(false);
  const [filingIncomplete, setFilingIncomplete] = React.useState(false);
  const [picker, setPicker] = React.useState<{ request: PickerRequest | null; open: boolean }>({
    request: null,
    open: false,
  });
  const pending = React.useRef<PickerRequest | null>(null);

  // The composer's "Link documents" asks for one document. A second ask while one is open closes the first with "none chosen".
  const pickDocument = React.useCallback(
    (outcome: McpDocumentListOutcome) =>
      new Promise<McpMatterDocument | null>(resolve => {
        pending.current?.resolve(null);
        const request: PickerRequest = {
          outcome,
          resolve: chosen => {
            if (pending.current === request) {
              pending.current = null;
              setPicker({ request, open: false });
            }
            resolve(chosen);
          },
        };
        pending.current = request;
        setPicker({ request, open: true });
      }),
    []
  );

  React.useEffect(() => () => pending.current?.resolve(null), []);

  const host = useMcpEmailHostProps({
    caller: transport,
    regarding: { id: draft.regarding.id, name: draft.regarding.name },
    pickDocument,
    onSendOutcome: outcome => setFilingIncomplete(outcome.filingIncomplete),
  });

  const attachments = React.useMemo(() => suggestedAttachments(draft), [draft]);

  if (sent) {
    return (
      <MessageBar intent={filingIncomplete ? 'warning' : 'success'} role="status">
        <MessageBarBody>
          <MessageBarTitle>{SENT_TITLE}</MessageBarTitle>
          {filingIncomplete ? SENT_NOT_FILED : SENT_FILED}
        </MessageBarBody>
      </MessageBar>
    );
  }

  // The host's `idempotencyKey` is a live getter the send adapter reads itself: it is not an EmailComposer prop, so it is not passed.
  return (
    <>
      <EmailComposer
        mode="compose"
        mount="inline"
        className={styles.composer}
        authenticatedFetch={host.authenticatedFetch}
        associations={host.associations}
        associationsRemovable={host.associationsRemovable}
        attachmentSources={host.attachmentSources}
        recordLookupCatalog={host.recordLookupCatalog}
        onLookupRecord={host.onLookupRecord}
        sendMode={host.sendMode}
        showBcc={host.showBcc}
        showInternalOnly={host.showInternalOnly}
        initialTo={draft.to}
        initialCc={draft.cc}
        initialSubject={draft.subject}
        initialBody={draft.body}
        initialBodyFormat="HTML"
        initialAttachments={attachments}
        onSent={() => setSent(true)}
      />
      <DocumentPicker request={picker.request} open={picker.open} />
    </>
  );
}

function Shell({
  resultWaitMs = RESULT_WAIT_MS,
  callTimeoutMs = CALL_TIMEOUT_MS,
}: {
  resultWaitMs?: number;
  callTimeoutMs?: number;
}) {
  const styles = useStyles();
  const { isConnected, error, toolResult } = useMcpHost();
  const [gaveUp, setGaveUp] = React.useState(false);

  const parsed = React.useMemo(
    () => (toolResult === null || toolResult === undefined ? null : parseComposeResult(toolResult)),
    [toolResult]
  );

  // A new opening result is a new draft: the composer remounts on it (it takes its fields at mount only).
  const version = React.useRef<{ source: unknown; count: number }>({ source: undefined, count: 0 });
  if (version.current.source !== toolResult) {
    version.current = { source: toolResult, count: version.current.count + 1 };
  }

  React.useEffect(() => {
    if (!isConnected || parsed) return undefined;
    const timer = setTimeout(() => setGaveUp(true), resultWaitMs);
    return () => clearTimeout(timer);
  }, [isConnected, parsed, resultWaitMs]);

  let body: React.ReactNode;
  if (parsed?.status === 'draft') {
    body = <ComposeSurface key={version.current.count} draft={parsed.draft} callTimeoutMs={callTimeoutMs} />;
  } else if (parsed) {
    body = (
      <MessageBar intent="error" role="alert">
        <MessageBarBody>{parsed.message}</MessageBarBody>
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
        <MessageBarBody>{NO_DRAFT}</MessageBarBody>
      </MessageBar>
    );
  } else {
    body = <Spinner size="small" label="Opening the email draft" labelPosition="after" />;
  }

  return (
    <main className={styles.root} aria-label="Spaarke email compose">
      {parsed?.status === 'draft' ? body : <div className={styles.status}>{body}</div>}
    </main>
  );
}

export function App({ resultWaitMs, callTimeoutMs }: { resultWaitMs?: number; callTimeoutMs?: number } = {}) {
  const { hostContext } = useMcpHost();
  return (
    <FluentProvider theme={themeFromHostContext(hostContext)} data-theme={hostThemeName(hostContext)}>
      <Shell resultWaitMs={resultWaitMs} callTimeoutMs={callTimeoutMs} />
    </FluentProvider>
  );
}
