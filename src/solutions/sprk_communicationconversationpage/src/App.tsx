/**
 * App.tsx — sprk_communicationconversationpage (task 032, FR-14b).
 *
 * Mounts the shared two-pane conversation shell FULL-PAGE in record-less /
 * workspace ("all mode") — no `regarding` prop, so every thread the caller
 * may see (including record-less Direct threads, FR-16) is listed. Mounts the
 * shared components verbatim (NFR-06 reuse-first — no reimplementation):
 *
 *   <ConversationWorkspace />  — left-pane thread list + selection (task 012)
 *   <ConversationView />       — right-pane Teams-style bubbles (task 011),
 *                                wired through the `renderConversation` seam
 *
 * All BFF reads/writes flow through the injected `authenticatedFetch`
 * (ADR-028) — this component never imports `@spaarke/auth` directly; auth
 * bootstrap lives entirely in `main.tsx` / `services/authInit.ts`.
 *
 * Message attachments (messaging-communication-app-r4 task 013, FR-10/FR-11):
 * `onOpenAttachment` (shared `useConversationAttachmentOpen` + the shared
 * `RichFilePreviewDialog`) is always wired; the attach handlers
 * (`createXrmEmailComposeHandlers`, the email composer's factory) are passed
 * only when the BFF's public `messageAttachments` flag is on. Pattern copied
 * from `CommunicationsWorkspaceWidget`.
 */
import * as React from 'react';
import { makeStyles, tokens, Button, MessageBar, MessageBarBody, MessageBarActions } from '@fluentui/react-components';
import {
  ConversationView,
  ConversationWorkspace,
  RichFilePreviewDialog,
  createXrmNavigationService,
  createXrmEmailComposeHandlers,
  openInDesktopApp,
  OPEN_IN_DESKTOP_FAILED_MESSAGE,
  usePublicFeatureFlag,
  MESSAGE_ATTACHMENTS_FEATURE_FLAG,
} from '@spaarke/ui-components';
import { AttachmentApiService } from '@spaarke/communication-components/logic/attachments';
import { useConversationAttachmentOpen } from '@spaarke/communication-components/components/AttachmentPreview';
import { authenticatedFetch } from './services/authInit';
import { getBffBaseUrl } from './config/runtimeConfig';
import { getUserId } from '@spaarke/ui-components';

const useStyles = makeStyles({
  root: {
    height: '100%',
    width: '100%',
    minHeight: 0,
    minWidth: 0,
    backgroundColor: tokens.colorNeutralBackground1,
    display: 'flex',
    flexDirection: 'column',
  },
  // The shell fills the space below the (optional) error bar.
  body: {
    flexGrow: 1,
    minHeight: 0,
    minWidth: 0,
  },
});

export const App: React.FC = () => {
  const styles = useStyles();

  // Resolved once at mount — stable for the page's lifetime (a full reload,
  // not an in-place user switch, is how a Dataverse web resource changes
  // callers). Feeds `<ConversationView />`'s `currentUserSystemUserId` — the
  // STRICT identity comparison FR-02/FR-18 requires for mine/others bubble
  // alignment (never an email-string comparison).
  const currentUserSystemUserId = React.useMemo(() => getUserId(), []);

  const bffBaseUrl = getBffBaseUrl();

  // Record-lookup service for the shell's built-in New-conversation modal (item 9
  // — name + associate-to-record picker). Same shared Xrm-backed navigation
  // adapter the widget host uses (createXrmNavigationService → Xrm lookup).
  const navigationService = React.useMemo(() => createXrmNavigationService(), []);

  // ── Message attachments (messaging-communication-app-r4 FR-10/FR-11, task 013) ──
  // Open (FR-10): ALWAYS wired, never gated — a recipient can open a received attachment whatever the BFF flag says.
  // `useConversationAttachmentOpen` wraps the shared `useAttachmentPreview`; the dialog is rendered below.
  const attachmentApiService = React.useMemo(() => new AttachmentApiService(bffBaseUrl), [bffBaseUrl]);
  const [openError, setOpenError] = React.useState<string | null>(null);
  const { onOpenAttachment: openAttachment, dialogProps: attachmentDialogProps } = useConversationAttachmentOpen({
    apiService: attachmentApiService,
    apiBaseUrl: bffBaseUrl,
    openInDesktopApp,
    openInDesktopFailedMessage: OPEN_IN_DESKTOP_FAILED_MESSAGE,
    logTag: 'CommunicationConversationPage',
    onOpenRecord: id => {
      void (
        navigationService.openRecordModal?.('sprk_document', id) ?? navigationService.openRecord('sprk_document', id)
      );
    },
    onOpenDesktopError: setOpenError,
    onOpenError: setOpenError,
    // The error bar renders above the shell; close the modal preview so the message is not hidden behind it.
    closeOnOpenDesktopError: true,
  });
  // A new open starts clean: the previous failure's bar is cleared before the next attempt.
  const onOpenAttachment = React.useCallback(
    (...args: Parameters<typeof openAttachment>): void => {
      setOpenError(null);
      openAttachment(...args);
    },
    [openAttachment]
  );

  // Attach (FR-11): the SAME upload and document-picker handlers the email composer gets (`createXrmEmailComposeHandlers`),
  // passed to ConversationView ONLY once the BFF reports `messageAttachments: true` on its anonymous
  // `GET /api/config`. Absent / failed / not yet loaded = false = no attach control at all.
  const composeHandlers = React.useMemo(
    () => createXrmEmailComposeHandlers({ authenticatedFetch, bffBaseUrl }),
    [bffBaseUrl]
  );
  const attachmentsEnabled = usePublicFeatureFlag(bffBaseUrl, MESSAGE_ATTACHMENTS_FEATURE_FLAG);

  return (
    <div className={styles.root}>
      {openError && (
        <MessageBar intent="error" data-testid="attachment-open-error">
          <MessageBarBody>{openError}</MessageBarBody>
          <MessageBarActions>
            <Button size="small" appearance="transparent" aria-label="Dismiss" onClick={() => setOpenError(null)}>
              Dismiss
            </Button>
          </MessageBarActions>
        </MessageBar>
      )}
      <div className={styles.body}>
        <ConversationWorkspace
          authenticatedFetch={authenticatedFetch}
          bffBaseUrl={bffBaseUrl}
          navigationService={navigationService}
          renderConversation={({
            threadId,
            threadName,
            regarding,
            authenticatedFetch: threadFetch,
            bffBaseUrl: threadBffBaseUrl,
            onMarkThreadRead,
            onThreadRenamed,
          }) => (
            <ConversationView
              threadId={threadId}
              authenticatedFetch={threadFetch}
              bffBaseUrl={threadBffBaseUrl}
              currentUserSystemUserId={currentUserSystemUserId}
              onMarkThreadRead={onMarkThreadRead}
              // Thread name in the message-pane header (round-8.4 item 3b).
              title={threadName}
              // Inline rename (round-8.4): pencil in the header renames the thread.
              onThreadRenamed={onThreadRenamed}
              // Open associated record (round-8.4 item 3): the selected thread's regarding record, opened as an OOB modal.
              regarding={regarding}
              onOpenRecord={(entityType, id) => {
                void (
                  navigationService.openRecordModal?.(entityType, id) ?? navigationService.openRecord(entityType, id)
                );
              }}
              // Open a received attachment in RichFilePreviewDialog (FR-10) — never gated by the attach flag.
              onOpenAttachment={onOpenAttachment}
              // Attach menu (FR-11): both handlers only when the BFF flag is on; with neither, no attach control renders.
              onUploadLocalAttachment={attachmentsEnabled ? composeHandlers.onUploadLocalAttachment : undefined}
              onLookupRecord={attachmentsEnabled ? composeHandlers.onLookupRecord : undefined}
            />
          )}
        />
      </div>
      {attachmentDialogProps && <RichFilePreviewDialog {...attachmentDialogProps} />}
    </div>
  );
};

App.displayName = 'App';
