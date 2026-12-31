/**
 * The widget shell (ui://spaarke/record-create.html; spaarkeai-mcp-bff-api-r3 task 029, FR-04, FR-05, FR-06, FR-16, NFR-01, NFR-09): a
 * FluentProvider whose theme is the host's (ADR-021) around the Console's own `CreateMatterWizard` / `CreateProjectWizard`, used
 * UNCHANGED from `@spaarke/ui-components` (ADR-012), opened on the draft `spaarke_create_record` staged.
 *
 * Flow:
 *  1. The opening result is `{ draftId }`. The widget reads the draft once (`spaarke_get_record_draft`): record type, the user's hints,
 *     the staged files' names and sizes, the pre-fill stage.
 *  2. The hints seed `initialFormValues` (title, description; type and practice area once a lookup search found the row, with the
 *     wizard's own fuzzy match). The staged files are `hostStagedFiles` (task 030): listed read-only as added, used for the pre-fill,
 *     never uploaded by the wizard. `hideNextSteps` is always set (FR-16; the Next Steps services still use the global fetch).
 *  3. `usePrefillProgress` polls the draft (~2 s, bounded) and shows "Reading your file → Finding details → Filling the form → Done";
 *     the wizard's pre-fill request is answered from that poll (`recordCreateFetch`), so the wizard's own merge decides hints against
 *     AI values (FR-04e: a non-empty AI value replaces a hint).
 *  4. Create: the wizard's child-records POST becomes `spaarke_commit_record_create { draftId, action: "commit", payload }` (task 026).
 *     The wizard's success screen shows the name and the warnings; the widget adds the number, title and Open in Spaarke above it.
 *  5. Cancel (before a create): ONE `spaarke_commit_record_create { draftId, action: "discard" }`, then a cancelled line. The wizard
 *     itself holds Cancel back while Create runs (WizardShell `guardedClose`); the widget checks again. An `isError` discard (for
 *     example an unknown create outcome) is shown as a warning, never as "cancelled".
 *
 * Every lookup, read and write is a tool call through the host over the shared widget transport; the widget holds no token, opens no
 * connection (empty CSP) and never touches Xrm (FR-04g). The adapters are memoized so the wizards' config is stable across renders.
 */
import * as React from 'react';
import {
  Button,
  FluentProvider,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  MessageBarTitle,
  Spinner,
  Text,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { CreateMatterWizard } from '@spaarke/ui-components/components/CreateMatterWizard/CreateMatterWizard';
import { CreateProjectWizard } from '@spaarke/ui-components/components/CreateProjectWizard/CreateProjectWizard';
import type { ICreateMatterFormState } from '@spaarke/ui-components/components/CreateMatterWizard/formTypes';
import type { ICreateProjectFormState } from '@spaarke/ui-components/components/CreateProjectWizard/projectFormTypes';
import type { IHostStagedFile } from '@spaarke/ui-components/components/FileUpload/fileUploadTypes';
import type { AuthenticatedFetchFn } from '@spaarke/ui-components/utils/fetchTypes';
import { findBestLookupMatch } from '@spaarke/ui-components/utils/lookupMatching';
import { useMcpHost } from '../../shared/mcp/mcpHostContext';
import { hostThemeName, themeFromHostContext } from '../../shared/mcp/hostTheme';
import {
  useWidgetMcpTransport,
  type WidgetMcpTransport,
  type WidgetToolResult,
} from '../../shared/mcp/widgetMcpTransport';
import {
  hintFormValues,
  parseDraft,
  parseOpening,
  type CommitResult,
  type RecordDraft,
  type RecordType,
  type ResolvedLookup,
} from './draft/draft';
import { createMcpDataService, searchLookup } from './adapters/mcpDataService';
import { createMcpUploadService } from './adapters/mcpUploadService';
import { BFF_BASE_URL, COMMIT_TOOL, createNavPropFetch, createRecordCreateFetch } from './adapters/recordCreateFetch';
import { DRAFT_TOOL, usePrefillProgress } from './progress/usePrefillProgress';
import type { PollOptions } from '../../shared/mcp/boundedPoll';
import { PrefillProgress } from './progress/PrefillProgress';

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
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
  // The embedded wizard fills its container (WizardShell `height: 100%`), so the container sets the height.
  wizard: {
    display: 'flex',
    flexDirection: 'column',
    height: '640px',
    minWidth: 0,
  },
  warnings: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXS,
  },
});

/** How long the widget waits for the result that opened it before it says none came (the tool answers within 30 s). */
export const RESULT_WAIT_MS = 45_000;

/**
 * How long one tool call may wait for the host. The commit saves up to five files after the create (task 026), so it may take
 * longer than a lookup; the SDK's own 60 s request timeout normally answers first. No answer is an unknown outcome: pressing Finish
 * again replays the same create (the commit is once per draft), never a second record.
 */
export const CALL_TIMEOUT_MS = 90_000;

export const MESSAGES = {
  noDraft: 'No draft arrived. Ask Copilot to start the create again.',
  notConnected: 'The host connection failed, so the create window cannot open. Reload the conversation and try again.',
  draftUnreadable: 'The draft could not be read. Ask Copilot to start the create again.',
  cancelled: 'The create was cancelled. Nothing was created.',
  cancelUnknown: 'Spaarke did not confirm the cancel. Check in Spaarke whether a record was created.',
  linkNotOpened: 'The link could not be opened. Open the record from Spaarke.',
} as const;

const RECORD_LABEL: Readonly<Record<RecordType, string>> = { matter: 'Matter', project: 'Project' };

/** The text a failed tool call carries: the tool's message, else its text, else the fallback. */
function failureText(result: WidgetToolResult, fallback: string): string {
  const message = result.structuredContent?.message;
  if (typeof message === 'string' && message) return message;
  return result.content?.find(c => c.type === 'text' && c.text)?.text ?? fallback;
}

/** An http(s) link the host may open; anything else is not offered. */
function safeLink(value: string | null): string | null {
  if (!value) return null;
  try {
    const url = new URL(value);
    return url.protocol === 'https:' || url.protocol === 'http:' ? url.toString() : null;
  } catch {
    return null;
  }
}

function SuccessSummary({
  recordType,
  result,
  showWarnings,
}: {
  recordType: RecordType;
  result: CommitResult;
  showWarnings: boolean;
}) {
  const styles = useStyles();
  const { openLink } = useMcpHost();
  const [linkFailed, setLinkFailed] = React.useState(false);
  const link = safeLink(result.consoleLink);
  const heading = [result.number, result.title].filter(Boolean).join(' · ');
  return (
    <>
      <MessageBar intent="success" role="status" layout="multiline">
        <MessageBarBody>
          <MessageBarTitle>{RECORD_LABEL[recordType]} created</MessageBarTitle>
          {heading}
        </MessageBarBody>
        {link && (
          <MessageBarActions>
            <Button
              appearance="primary"
              size="small"
              onClick={() => {
                setLinkFailed(false);
                void openLink(link).then(
                  opened => setLinkFailed(!opened),
                  () => setLinkFailed(true)
                );
              }}
            >
              Open in Spaarke
            </Button>
          </MessageBarActions>
        )}
      </MessageBar>
      {linkFailed && <Text role="alert">{MESSAGES.linkNotOpened}</Text>}
      {showWarnings && result.warnings.length > 0 && (
        <div className={styles.warnings}>
          {result.warnings.map((warning, i) => (
            <MessageBar key={i} intent="warning">
              <MessageBarBody>{warning}</MessageBarBody>
            </MessageBar>
          ))}
        </div>
      )}
    </>
  );
}

type Phase = 'open' | 'cancelling' | 'cancelled' | 'closed';

interface CreateSurfaceProps {
  draft: RecordDraft;
  initialFormValues: Record<string, string>;
  transport: WidgetMcpTransport;
  pollOptions?: PollOptions;
}

function CreateSurface({ draft, initialFormValues, transport, pollOptions }: CreateSurfaceProps) {
  const styles = useStyles();
  const { updateModelContext } = useMcpHost();
  const progress = usePrefillProgress(draft, transport, pollOptions);
  const [phase, setPhase] = React.useState<Phase>('open');
  const [committed, setCommitted] = React.useState<CommitResult | null>(null);
  const [cancelOutcome, setCancelOutcome] = React.useState<{ intent: 'info' | 'warning'; text: string } | null>(null);
  const committedRef = React.useRef(false);
  const commitRunningRef = React.useRef(false);
  const phaseRef = React.useRef<Phase>('open');
  phaseRef.current = phase;
  // The model cannot see this form (#4850): tell it how the create ended, or it goes on saying that the draft is waiting. Through a ref, so a new host
  // connection object never rebuilds the memoized fetch below.
  const tellModelRef = React.useRef(updateModelContext);
  tellModelRef.current = updateModelContext;

  const { awaitAnswer } = progress;
  const { recordType, draftId } = draft;
  const draftTitle = draft.hints.title;

  // Memoized adapters: a new identity each render would rebuild the wizard's config every render (task 030 review).
  const dataService = React.useMemo(() => createMcpDataService(transport, recordType), [transport, recordType]);
  const uploadService = React.useMemo(() => createMcpUploadService(), []);
  const navPropFetch = React.useMemo(() => createNavPropFetch(), []);
  const hostStagedFiles = React.useMemo<IHostStagedFile[]>(
    () =>
      draft.files.map(f => ({
        hostFileId: f.fileId,
        name: f.name,
        sizeBytes: f.sizeBytes,
        ...(f.contentType ? { contentType: f.contentType } : {}),
      })),
    [draft.files]
  );
  const authenticatedFetch = React.useMemo(
    () =>
      createRecordCreateFetch({
        callTool: transport.callTool,
        draftId,
        recordType,
        prefill: { awaitAnswer },
        onCommitStart: () => {
          commitRunningRef.current = true;
        },
        onCommitted: result => {
          committedRef.current = true;
          setCommitted(result);
          const name = [result.number, result.title].filter(Boolean).join(' ');
          void tellModelRef.current?.(
            [
              `The user pressed Finish and the ${recordType} is created in Spaarke${name ? `: ${name}` : ''} (record id ${result.id}).`,
              ...result.warnings,
              'That draft is finished; do not start it again.',
              'Spaarke confirmed this, so it needs no check. Spaarke search may not list the new record for a while; spaarke_show_record opens it.',
            ].join(' ')
          );
        },
        onCommitEnd: () => {
          commitRunningRef.current = false;
          // Refused, or no answer: the form says which; the model is only told not to claim either. Search lags behind a create, so an empty search must
          // never read as "not created" (it would start a second one).
          if (!committedRef.current)
            void tellModelRef.current?.(
              `The user pressed Finish, but Spaarke did not confirm that the ${recordType} was created. Do not say that it was or was not created, and do not start another create until the user has checked. Spaarke search may not list a new record for a while, so an empty search proves nothing; spaarke_show_record opens it by its exact title if it exists.`
            );
        },
      }),
    [transport, draftId, recordType, awaitAnswer]
  );
  const projectFetch = React.useMemo(
    () => ((input: RequestInfo | URL, init?: RequestInit) => authenticatedFetch(String(input), init)) as typeof fetch,
    [authenticatedFetch]
  );

  // Cancel or close. After a create it only closes; while a create runs it does nothing; otherwise ONE discard.
  const handleClose = React.useCallback(() => {
    if (commitRunningRef.current) return;
    if (committedRef.current) {
      setPhase('closed');
      return;
    }
    if (phaseRef.current !== 'open') return;
    phaseRef.current = 'cancelling';
    setPhase('cancelling');
    void transport.callTool(COMMIT_TOOL, { draftId, action: 'discard' }).then(result => {
      // No tool answer at all (the host did not answer): the outcome is unknown, so say that rather than the transport's own line.
      const text = !result.isError
        ? MESSAGES.cancelled
        : result.structuredContent
          ? failureText(result, MESSAGES.cancelUnknown)
          : MESSAGES.cancelUnknown;
      setCancelOutcome({ intent: result.isError ? 'warning' : 'info', text });
      void tellModelRef.current?.(
        `The user pressed Cancel on the form to create the ${recordType}${draftTitle ? ` "${draftTitle}"` : ''}. ${text}`
      );
      setPhase('cancelled');
    });
  }, [transport, draftId, recordType, draftTitle]);

  const handleComplete = React.useCallback(() => setPhase('closed'), []);

  const open = phase === 'open';
  const wizardProps = {
    open,
    onClose: handleClose,
    onComplete: handleComplete,
    dataService,
    bffBaseUrl: BFF_BASE_URL,
    embedded: true,
    hideNextSteps: true,
    hostStagedFiles,
    navPropFetch,
  };

  return (
    <>
      {committed && <SuccessSummary recordType={recordType} result={committed} showWarnings={phase === 'closed'} />}
      {open && <PrefillProgress view={progress.view} />}
      {open && (
        <div className={styles.wizard}>
          {recordType === 'matter' ? (
            <CreateMatterWizard
              {...wizardProps}
              // The shim RETURNS failed responses (it never throws one); every wizard path that reads it checks `ok`.
              authenticatedFetch={authenticatedFetch as unknown as AuthenticatedFetchFn}
              initialFormValues={initialFormValues as Partial<ICreateMatterFormState>}
            />
          ) : (
            <CreateProjectWizard
              {...wizardProps}
              uploadService={uploadService}
              authenticatedFetch={projectFetch}
              initialFormValues={initialFormValues as Partial<ICreateProjectFormState>}
            />
          )}
        </div>
      )}
      {phase === 'cancelling' && <Spinner size="small" label="Cancelling the create" labelPosition="after" />}
      {phase === 'cancelled' && cancelOutcome && (
        <MessageBar intent={cancelOutcome.intent} role="status">
          <MessageBarBody>{cancelOutcome.text}</MessageBarBody>
        </MessageBar>
      )}
    </>
  );
}

/** Resolves a type or practice area hint to a row with the wizard's own fuzzy match; null when none matches or the search fails. */
async function resolveHint(
  transport: WidgetMcpTransport,
  recordType: RecordType,
  field: string,
  hint: string | undefined
): Promise<ResolvedLookup | null> {
  if (!hint) return null;
  try {
    const { candidates } = await searchLookup(transport, recordType, field, hint);
    return findBestLookupMatch(hint, candidates);
  } catch {
    return null;
  }
}

type Loaded =
  | { kind: 'loading' }
  | { kind: 'failed'; text: string }
  | { kind: 'ready'; draft: RecordDraft; values: Record<string, string> };

function DraftLoader({
  draftId,
  callTimeoutMs,
  pollOptions,
}: {
  draftId: string;
  callTimeoutMs: number;
  pollOptions?: PollOptions;
}) {
  const styles = useStyles();
  const transport = useWidgetMcpTransport({ timeoutMs: callTimeoutMs });
  const [loaded, setLoaded] = React.useState<Loaded>({ kind: 'loading' });

  React.useEffect(() => {
    let live = true;
    void (async () => {
      const result = await transport.callTool(DRAFT_TOOL, { draftId });
      const draft = result.isError ? null : parseDraft(result.structuredContent);
      if (!draft) {
        if (live)
          setLoaded({
            kind: 'failed',
            text: result.isError ? failureText(result, MESSAGES.draftUnreadable) : MESSAGES.draftUnreadable,
          });
        return;
      }
      const typeLabel = draft.recordType === 'matter' ? 'Matter Type' : 'Project Type';
      const [type, practiceArea] = await Promise.all([
        resolveHint(transport, draft.recordType, typeLabel, draft.hints.type),
        resolveHint(transport, draft.recordType, 'Practice Area', draft.hints.practiceArea),
      ]);
      if (live)
        setLoaded({
          kind: 'ready',
          draft,
          values: hintFormValues(draft.recordType, draft.hints, { type, practiceArea }),
        });
    })();
    return () => {
      live = false;
    };
  }, [transport, draftId]);

  if (loaded.kind === 'ready') {
    return (
      <CreateSurface
        draft={loaded.draft}
        initialFormValues={loaded.values}
        transport={transport}
        pollOptions={pollOptions}
      />
    );
  }
  return (
    <div className={styles.status}>
      {loaded.kind === 'failed' ? (
        <MessageBar intent="error" role="alert">
          <MessageBarBody>{loaded.text}</MessageBarBody>
        </MessageBar>
      ) : (
        <Spinner size="small" label="Opening the create window" labelPosition="after" />
      )}
    </div>
  );
}

export interface AppProps {
  resultWaitMs?: number;
  callTimeoutMs?: number;
  pollOptions?: PollOptions;
}

function Shell({ resultWaitMs = RESULT_WAIT_MS, callTimeoutMs = CALL_TIMEOUT_MS, pollOptions }: AppProps) {
  const styles = useStyles();
  const { isConnected, error, toolResult } = useMcpHost();
  const [gaveUp, setGaveUp] = React.useState(false);
  const draftId = React.useMemo(() => parseOpening(toolResult), [toolResult]);
  const refusal =
    !draftId &&
    typeof toolResult === 'object' &&
    toolResult !== null &&
    typeof (toolResult as { message?: unknown }).message === 'string'
      ? (toolResult as { message: string }).message
      : null;

  React.useEffect(() => {
    if (!isConnected || draftId || refusal) return undefined;
    const timer = setTimeout(() => setGaveUp(true), resultWaitMs);
    return () => clearTimeout(timer);
  }, [isConnected, draftId, refusal, resultWaitMs]);

  let body: React.ReactNode;
  if (draftId) {
    // A new draft is a new create: everything below remounts on it.
    return (
      <main className={styles.root} aria-label="Spaarke create">
        <DraftLoader key={draftId} draftId={draftId} callTimeoutMs={callTimeoutMs} pollOptions={pollOptions} />
      </main>
    );
  } else if (refusal) {
    body = (
      <MessageBar intent="error" role="alert">
        <MessageBarBody>{refusal}</MessageBarBody>
      </MessageBar>
    );
  } else if (error) {
    body = (
      <MessageBar intent="error" role="alert">
        <MessageBarBody>{MESSAGES.notConnected}</MessageBarBody>
      </MessageBar>
    );
  } else if (gaveUp) {
    body = (
      <MessageBar intent="warning" role="alert">
        <MessageBarBody>{MESSAGES.noDraft}</MessageBarBody>
      </MessageBar>
    );
  } else {
    body = <Spinner size="small" label="Opening the create window" labelPosition="after" />;
  }

  return (
    <main className={styles.root} aria-label="Spaarke create">
      <div className={styles.status}>{body}</div>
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
