/**
 * CommunicationsWorkspaceWidget — upgraded IN PLACE (messaging-communication-app-r3
 * task 031, FR-14a) to mount the shared two-pane conversation shell
 * (`<ConversationWorkspace/>` + `<ConversationView/>`, tasks 011/012) instead
 * of the prior Pattern D filter-chip toolbar + card strip + embedded
 * `<DataGrid>` body (messaging-communication-app-r2 task 030).
 *
 * The registered widget type string `communications-list` and section id
 * `communications` are UNCHANGED (NFR-06) — this is an upgrade, not a second
 * registration:
 *   @see src/client/shared/Spaarke.AI.Widgets/src/widgets/workspace/register-workspace-widgets.ts
 *        (Direct-wrapper registration, type `communications-list`)
 *   @see src/solutions/LegalWorkspace/src/sections/communications.registration.ts
 *        (Dashboard-wrapper section shim, `id: "communications"` — Pattern D
 *        dual-use; also reuses THIS component unchanged)
 *
 * Record-less / workspace mode: mounts `<ConversationWorkspace>` WITHOUT a
 * `regarding` prop, so the all-mode thread list (FR-16
 * `GET /api/communications/threads`) includes every thread the caller may
 * see, including record-less Direct threads (Success Criterion 5). This is
 * the workspace (not record-scoped) mount site — the record-scoped
 * right-pane PCF (task 030) is a separate surface that supplies `regarding`.
 *
 * Auth (ADR-028): `authenticatedFetch` is imported directly from
 * `@spaarke/auth` — this widget only ever mounts inside a host (SpaarkeAi /
 * LegalWorkspace Vite Code Page) that has already bootstrapped
 * `@spaarke/auth` via `initAuth()` at its app root before any workspace
 * widget renders, mirroring the established pattern used by
 * `CommunicationTimelineApp`/`CommunicationTimelineRegardingApp` and every
 * `Create*Wizard` `main.tsx`. `ConversationWorkspace`/`ConversationView`
 * themselves stay context-agnostic (ADR-012) — they accept
 * `authenticatedFetch` as an injected prop and never import `@spaarke/auth`
 * directly; this widget is the host-layer seam that performs the import.
 *
 * `currentUserSystemUserId` (required by `<ConversationView>` for FR-02/FR-18
 * mine/others bubble alignment) is resolved via `getCurrentUserId()` from
 * `@spaarke/ui-components` — the SAME current-user identity mechanism already
 * used by `userLookup.ts`/`matterService.ts` (no second identity mechanism
 * introduced, per root CLAUDE.md §11).
 *
 * `configId` remains an accepted (but no longer used) prop purely for
 * backward compatibility with `communications.registration.ts`'s existing
 * `React.createElement(CommunicationsWorkspaceWidget, { configId })` call
 * site — the DataGrid that GUID configured no longer backs this widget's
 * body. See the task 031 coordination note in
 * `projects/messaging-communication-app-r3/notes/task-031-notes.md`.
 *
 * Reuse (root CLAUDE.md §11 / task constraint): thread list + conversation
 * bubbles are MOUNTED from the shared components, never re-implemented here.
 *
 * ADR-021 (Fluent v9 semantic tokens only — dark mode passes through the host
 * `FluentProvider`), ADR-012 (shared component library, context-agnostic),
 * ADR-022 (React 19 functional component), ADR-028 (injected
 * `authenticatedFetch`, no token snapshots).
 *
 * @see src/client/shared/Spaarke.UI.Components/src/components/ConversationWorkspace/ConversationWorkspace.tsx
 * @see src/client/shared/Spaarke.UI.Components/src/components/ConversationView/ConversationView.tsx
 * @see projects/messaging-communication-app-r3/tasks/031-spaarkeai-workspace-widget.poml
 */

import * as React from 'react';
import {
  makeStyles,
  tokens,
  Button,
  MessageBar,
  MessageBarBody,
  MessageBarActions,
  Toast,
  ToastTitle,
  ToastBody,
  Toaster,
  useId,
  useToastController,
} from '@fluentui/react-components';
import { authenticatedFetch, getAuthProvider } from '@spaarke/auth';
import {
  ConversationWorkspace,
  ConversationView,
  RichFilePreviewDialog,
  getCurrentUserId,
  createXrmNavigationService,
  createXrmEmailComposeHandlers,
  openEmailRecord,
  openInDesktopApp,
  OPEN_IN_DESKTOP_FAILED_MESSAGE,
  usePublicFeatureFlag,
  MESSAGE_ATTACHMENTS_FEATURE_FLAG,
} from '@spaarke/ui-components';
import type { IConversationRendererProps } from '@spaarke/ui-components';
import { AttachmentApiService } from '../../logic/attachments';
import { useConversationAttachmentOpen } from '../../components/AttachmentPreview';
import { useCommunicationArrivals, type ArrivalEvent } from './useCommunicationArrivals';
import { getCommunicationArrivalsSubscribe } from './communicationArrivalsSeam';

/**
 * The host BFF base URL (host only) the already-initialised `@spaarke/auth` provider resolves relative URLs against.
 * The shell is mounted without a `bffBaseUrl` prop (see the note at the `<ConversationWorkspace>` mount), so the
 * widget reads it from the provider it already uses for `authenticatedFetch`. '' when auth is not initialised: the
 * attach gate then stays off and Open uses relative URLs, which `authenticatedFetch` resolves.
 */
function resolveHostBffBaseUrl(): string {
  try {
    return getAuthProvider().getConfig().bffBaseUrl ?? '';
  } catch {
    return '';
  }
}

// ─────────────────────────────────────────────────────────────────────────────
// Styles — `makeStyles` at module scope (ADR-021: Fluent v9 semantic tokens
// only; no hardcoded colors; dark mode passes through the host FluentProvider).
// ─────────────────────────────────────────────────────────────────────────────

const useStyles = makeStyles({
  // Height/width chain (BUILD-A-NEW-WORKSPACE-WIDGET.md §7.1/§7.2): anchor to
  // the parent tab's box; ConversationWorkspace itself owns the two-pane flex
  // layout beneath this single wrapper.
  root: {
    display: 'flex',
    flexDirection: 'column',
    height: '100%',
    width: '100%',
    minWidth: 0,
    // Fill the workspace container (round 3 item 1 / round 4). The SectionPanel
    // card + WorkspaceShell row are content-driven (deliberately NOT height:100%
    // — see WorkspaceShell.styles.ts), so a widget must declare its own height
    // floor to claim the tab. This mirrors the established full-height widget
    // pattern (SmartTodo's `calc(100vh - 200px)`): a floor that reaches the
    // bottom of the tab (app header + tab bar + section header ≈ 200px chrome).
    // `height:100%` still wins when the host DOES constrain height (bounded tile).
    minHeight: 'calc(100vh - 200px)',
    // Round-8.4 items 5/6: the parent tab is content-driven, so height:100% collapses to auto and the widget grows to
    // fit ALL content — the inner message list's `overflowY:auto` never engages and the whole page scrolls the two
    // panes together (and the composer scrolls out of view). A matching height CAP bounds the widget so each pane
    // scrolls INTERNALLY and the composer stays pinned. Together with minHeight this pins the widget to a definite box.
    maxHeight: 'calc(100vh - 200px)',
    overflow: 'hidden',
    backgroundColor: tokens.colorNeutralBackground1,
  },
  // FR-22 awareness count (round 3 item 3) — rendered as the ThreadList header
  // accessory instead of a separate bar; clickable to mark-as-seen (reset).
  awarenessAccessory: {
    minWidth: 0,
    color: tokens.colorBrandForeground1,
    fontSize: tokens.fontSizeBase200,
  },
  // Body wrapper so the two-pane conversation shell fills the whole widget.
  body: {
    display: 'flex',
    flexGrow: 1,
    minWidth: 0,
    minHeight: 0,
    overflow: 'hidden',
  },
});

// ─────────────────────────────────────────────────────────────────────────────
// Props
// ─────────────────────────────────────────────────────────────────────────────

export interface CommunicationsWorkspaceWidgetProps {
  /**
   * @deprecated No longer used by this widget's body. Retained ONLY so
   * `communications.registration.ts`'s existing dual-use call site
   * (`React.createElement(CommunicationsWorkspaceWidget, { configId })`)
   * keeps compiling unchanged (NFR-06 — same registered identity, upgraded
   * body). The `sprk_gridconfiguration` GUID it carried configured the prior
   * DataGrid-based body, replaced by the shared two-pane conversation shell.
   * Safe to omit on any new call site.
   */
  configId?: string;
}

// ─────────────────────────────────────────────────────────────────────────────
// Component
// ─────────────────────────────────────────────────────────────────────────────

export const CommunicationsWorkspaceWidget: React.FC<CommunicationsWorkspaceWidgetProps> = () => {
  const styles = useStyles();

  // ── FR-22 new-communication awareness (task 045) — AWARENESS ONLY (NFR-03) ──
  // Consume the notification-spine `communication-arrived` kind → unread badge + toast. Content is
  // NOT fetched from the signal; the two-pane shell below keeps loading messages via its own ~5s
  // `ConversationView` poll (unchanged). The toaster surfaces each arrival; the badge counts unseen ones.
  const toasterId = useId('communications-awareness-toaster');
  const { dispatchToast } = useToastController(toasterId);

  const handleArrival = React.useCallback(
    (event: ArrivalEvent) => {
      // Toast ONLY for genuine real-time (live SignalR) arrivals — one at a time. The poll-fallback
      // path re-delivers the whole backlog of undismissed outbox rows on load / widget remount (each a
      // distinct outboxRowId), which flooded the user with non-actionable "New communication" toasts
      // (RB R3 UAT 2026-07-28). The unread BADGE (threadsHeaderAccessory "N new communications") still
      // counts every arrival via useCommunicationArrivals, so poll-fallback awareness is preserved
      // without the popup spam. Signal-only: we never read `event.envelope` for content (NFR-03).
      if (event.source !== 'live') return;
      dispatchToast(
        <Toast>
          <ToastTitle>New communication</ToastTitle>
          <ToastBody>A new message arrived. It will appear in your conversations shortly.</ToastBody>
        </Toast>,
        { intent: 'info' }
      );
    },
    [dispatchToast]
  );

  // Register-only injection: the host wires `setCommunicationArrivalsSubscribe(...)` once at bootstrap, bound
  // to its ONE shared @spaarke/notifications client. If it never did, `subscribe` is undefined and awareness
  // is simply off — this widget never constructs its own client (one-connection invariant, ADR-047).
  const { unreadCount, reset } = useCommunicationArrivals({
    subscribe: getCommunicationArrivalsSubscribe(),
    onArrival: handleArrival,
  });

  // Current-user identity (FR-02/FR-18 mine/others bubble alignment) — the
  // established Xrm-host-context mechanism (root CLAUDE.md §11: no second
  // identity mechanism). Falls back to '' when no Xrm host context is
  // reachable (e.g. a non-Xrm test harness); ConversationView then simply
  // never resolves a message as "mine" (every bubble renders left), which is
  // a safe degrade, never a crash.
  const currentUserSystemUserId = React.useMemo(() => getCurrentUserId() ?? '', []);

  // Record-lookup service for the shell's built-in New-conversation modal (item
  // 9 — name + associate-to-record picker). Reuses the shared Xrm-backed
  // navigation adapter (`createXrmNavigationService` → `Xrm.Utility.lookupObjects`,
  // the SAME wizard-associate record picker used across Spaarke; NO second
  // mechanism, root CLAUDE.md §11).
  const navigationService = React.useMemo(() => createXrmNavigationService(), []);

  // ── Message attachments (messaging-communication-app-r4 FR-10/FR-11, task 011) ──
  // Host BFF base URL: read once from the initialised `@spaarke/auth` provider (see `resolveHostBffBaseUrl`).
  const hostBffBaseUrl = React.useMemo(resolveHostBffBaseUrl, []);

  // Open (FR-10): ALWAYS wired, never gated — a recipient can open a received attachment whatever the BFF flag says.
  // `useConversationAttachmentOpen` wraps the shared `useAttachmentPreview`; the dialog is rendered below exactly as
  // `EmailReadingAttachments` renders it (same inputs, same `closeOnOpenDesktopError`).
  const attachmentApiService = React.useMemo(() => new AttachmentApiService(hostBffBaseUrl), [hostBffBaseUrl]);
  const [openError, setOpenError] = React.useState<string | null>(null);
  const { onOpenAttachment: openAttachment, dialogProps: attachmentDialogProps } = useConversationAttachmentOpen({
    apiService: attachmentApiService,
    apiBaseUrl: hostBffBaseUrl,
    openInDesktopApp,
    openInDesktopFailedMessage: OPEN_IN_DESKTOP_FAILED_MESSAGE,
    logTag: 'CommunicationsWorkspaceWidget',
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

  // Attach (FR-11): the SAME upload and document-picker handlers the email composer gets in this environment
  // (`createXrmEmailComposeHandlers`), passed to ConversationView ONLY once the BFF reports `messageAttachments: true`
  // on its anonymous `GET /api/config`. Absent / failed / not yet loaded = false = no attach control at all.
  const composeHandlers = React.useMemo(
    () => createXrmEmailComposeHandlers({ authenticatedFetch, bffBaseUrl: hostBffBaseUrl }),
    [hostBffBaseUrl]
  );
  const attachmentsEnabled = usePublicFeatureFlag(hostBffBaseUrl, MESSAGE_ATTACHMENTS_FEATURE_FLAG);

  // Right-pane renderer seam (see ConversationWorkspace.tsx module header
  // "Renderer seam") — wires the REAL `<ConversationView>` in, mounted (not
  // re-implemented) per root CLAUDE.md §11. Forwards the shell's
  // `onMarkThreadRead` (item 5c) so the message-toolbar tool clears the list badge.
  const renderConversation = React.useCallback(
    ({
      threadId,
      threadName,
      authenticatedFetch: fetchFn,
      bffBaseUrl,
      onMarkThreadRead,
      onThreadRenamed,
      regarding,
    }: IConversationRendererProps) => (
      <ConversationView
        threadId={threadId}
        authenticatedFetch={fetchFn}
        bffBaseUrl={bffBaseUrl}
        currentUserSystemUserId={currentUserSystemUserId}
        onMarkThreadRead={onMarkThreadRead}
        // Thread name in the message-pane header (round-8.4 item 3b) — the shell resolves it from the thread list.
        title={threadName}
        // Inline rename (round-8.4): pencil in the header → renames the thread; shell refreshes the list.
        onThreadRenamed={onThreadRenamed}
        // Open associated record (round-8.4 item 3): the selected thread's regarding record + a handler that opens it
        // as an OOB Layout-1 modal (stays on the workspace); falls back to openForm where the modal isn't available.
        regarding={regarding}
        onOpenRecord={(entityType, id) => {
          void (navigationService.openRecordModal?.(entityType, id) ?? navigationService.openRecord(entityType, id));
        }}
        // An email is a sprk_communication row (TimelineMessage.id IS the
        // sprk_communication GUID) — open it in the NEW Spaarke Email surface
        // (Pattern B: the `sprk_emailpage` code page as a centred modal, single-
        // record "form" mode) rather than the OOB communication main form. Uses
        // the shared `openEmailRecord` launcher (Xrm-coupled, best-effort) — the
        // same shared Email reading pane both mounts render (Wave E, owner UAT
        // 2026-07-30; supersedes the OOB openRecordModal here).
        onOpenEmail={msg => {
          void openEmailRecord(msg.id, { single: true });
        }}
        // Open a received attachment in RichFilePreviewDialog (FR-10) — never gated by the attach flag.
        onOpenAttachment={onOpenAttachment}
        // Attach menu (FR-11): both handlers only when the BFF flag is on; with neither, no attach control renders.
        onUploadLocalAttachment={attachmentsEnabled ? composeHandlers.onUploadLocalAttachment : undefined}
        onLookupRecord={attachmentsEnabled ? composeHandlers.onLookupRecord : undefined}
      />
    ),
    [currentUserSystemUserId, navigationService, onOpenAttachment, attachmentsEnabled, composeHandlers]
  );

  // FR-22 awareness count as the ThreadList header accessory (round 3 item 3) —
  // replaces the separate awareness bar + duplicative circle badge. Clickable to
  // mark-as-seen (reset). Only present when there are unseen arrivals.
  const threadsHeaderAccessory =
    unreadCount > 0 ? (
      <Button
        appearance="transparent"
        size="small"
        className={styles.awarenessAccessory}
        onClick={reset}
        title="Mark as seen"
      >
        {unreadCount} new communication{unreadCount === 1 ? '' : 's'}
      </Button>
    ) : undefined;

  return (
    <div className={styles.root}>
      {/* Awareness toaster — raises an info toast per consumed `communication-arrived` (signal-only). */}
      <Toaster toasterId={toasterId} position="top-end" />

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
        {/* Record-less / workspace mode: no `regarding` prop — the all-mode
            thread list (FR-16) includes every thread the caller may see,
            including record-less Direct threads. `bffBaseUrl` is intentionally
            omitted: the free-function `authenticatedFetch` (imported above)
            already resolves relative URLs against the host's configured BFF
            base URL internally (see `@spaarke/auth`'s `authenticatedFetch.ts`
            `resolveUrl` — the same behavior every other production
            `authenticatedFetch`-importing surface in this codebase relies on). */}
        <ConversationWorkspace
          authenticatedFetch={authenticatedFetch}
          renderConversation={renderConversation}
          navigationService={navigationService}
          threadsHeaderAccessory={threadsHeaderAccessory}
        />
      </div>

      {attachmentDialogProps && <RichFilePreviewDialog {...attachmentDialogProps} />}
    </div>
  );
};

CommunicationsWorkspaceWidget.displayName = 'CommunicationsWorkspaceWidget';

export default CommunicationsWorkspaceWidget;
