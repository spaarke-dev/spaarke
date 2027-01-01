/**
 * SprkChat - Main reusable chat component
 *
 * Composes all SprkChat sub-components into a complete chat experience:
 * - Context selector (document + playbook)
 * - Predefined prompt suggestions
 * - Message list with streaming support
 * - Input area with Ctrl+Enter
 * - Highlight-and-refine on text selection
 *
 * Integrates with ChatEndpoints SSE API for real-time streaming responses.
 *
 * @see ADR-012 - Shared Component Library
 * @see ADR-021 - Fluent UI v9; makeStyles; design tokens; dark mode
 * @see ADR-022 - React 16 APIs only
 */

import * as React from 'react';
import { makeStyles, shorthands, tokens, Spinner, Text, Button, Tooltip } from '@fluentui/react-components';
import {
  SparkleRegular,
  SearchRegular,
  DocumentTextRegular,
  CheckmarkCircleRegular,
  LightbulbRegular,
  ArrowSyncRegular,
  StopRegular,
  AttachRegular,
  DismissCircle16Filled,
  PromptRegular,
  WarningRegular,
} from '@fluentui/react-icons';
import {
  ISprkChatProps,
  IChatMessage,
  IPlaybookOption,
  IDocumentInsertEvent,
  IDocumentStatusChatMessage,
  IDocumentStatusMessage,
  ISprkChatFollowup,
} from './types';
import { thinScrollbarStyle } from '../../theme/scrollbar';
import { SprkChatMessage, ISprkChatMessageExtendedProps } from './SprkChatMessage';
import { SprkChatInput } from './SprkChatInput';
import { SprkChatContextSelector } from './SprkChatContextSelector';
import { SprkChatPredefinedPrompts } from './SprkChatPredefinedPrompts';
import { SprkChatHighlightRefine } from './SprkChatHighlightRefine';
import { SprkChatSuggestions } from './SprkChatSuggestions';
import { QuickActionChips } from './QuickActionChips';
import { SprkChatTypingIndicator } from './SprkChatTypingIndicator';
import { SprkChatUploadZone } from './SprkChatUploadZone';
import type { UploadedDocument } from './SprkChatUploadZone';
import type { InlineAiAction, InlineActionBroadcastEvent } from '../InlineAiToolbar/inlineAiToolbar.types';
import {
  useSseStream,
  parseSseEvent,
  readSseStream,
  describeTooManyRequests,
  requestFailedMessage,
} from '../../hooks/useSseStream';
import { useChatSession } from './hooks/useChatSession';
import { useChatPlaybooks } from './hooks/useChatPlaybooks';
import { useSelectionListener } from './hooks/useSelectionListener';
import { useChatContextMapping } from './hooks/useChatContextMapping';
import type { IInlineActionInfo } from './hooks/useChatContextMapping';
import { useDynamicSlashCommands } from './hooks/useDynamicSlashCommands';
import { useChatFileAttachment } from './hooks/useChatFileAttachment';
import type { ISprkChatInputHandle } from './types';
import { Toaster, useToastController, useId, Toast, ToastTitle, ToastBody } from '@fluentui/react-components';
// spaarke-modal-system task 042 (spec FR-13): the hand-rolled position:absolute
// ActionConfirmationDialog overlay is retired; HITL action confirmations now
// render via the shared ConfirmModal preset (Fluent Dialog envelope).
import { ConfirmModal } from '../SprkModal/presets/ConfirmModal';
import { DISPATCH_TRY_AGAIN_CODE } from '../../services/dispatchConsumer';
import { actionOutcomeDataToCard } from './OutcomeCard';
import {
  openCodePageDialog,
  navigateToTarget,
  dispatchConfirmedAction,
  rejectPendingAction,
} from './hooks/useActionHandlers';
import type { IPendingAction, IChatSseEventData } from './types';

// ---------------------------------------------------------------------------
// Constants
// ---------------------------------------------------------------------------

/**
 * BroadcastChannel name for inline AI actions from the AnalysisWorkspace.
 *
 * Must match the channel name in useInlineAiToolbarState (AnalysisWorkspace)
 * and useInlineAiActions (shared library). Defined here as a local constant
 * to avoid a cross-module dependency (ADR-012: no Xrm/PCF imports in shared library).
 *
 * spec-FR-04: Inline actions MUST appear in SprkChat history.
 */
const INLINE_ACTION_CHANNEL = 'sprk-inline-action';

/**
 * BroadcastChannel name for document insert events.
 *
 * SprkChat dispatches `document_insert` events on this channel when the user
 * clicks the "Insert" button on an AI response message. The AnalysisWorkspace
 * Lexical editor subscribes to this channel in task 051 and handles insertion
 * at the current cursor position.
 *
 * Must match the channel name used by the task-051 Lexical handler in
 * AnalysisWorkspace (useLexicalInsertHandler.ts).
 *
 * @see IDocumentInsertEvent in types.ts
 * @see spec-2D - Insert-to-Editor phase requirements
 */
const DOCUMENT_INSERT_CHANNEL = 'sprk-document-insert';

// ---------------------------------------------------------------------------
// SSE HTTP-error helper (task 045 / FR-P3-06)
// ---------------------------------------------------------------------------

/**
 * HTTP-status-carrying error for the `readSseStream` `mapHttpError` seam.
 * The plan-approve stream needs per-status handling (409 already-approved,
 * 404 expired, generic non-OK) AFTER the canonical primitive throws — this
 * class carries the status + body text so the catch block can preserve the
 * exact pre-consolidation user-facing messages.
 *
 * (The former `extractTidFromToken` helper was deleted in task 045: both SSE
 * code paths now delegate token attachment + X-Tenant-Id derivation to the
 * canonical `readSseStream` in hooks/useSseStream.ts — NFR-08.)
 */
class SseHttpError extends Error {
  public readonly status: number;
  public readonly bodyText: string;

  constructor(status: number, bodyText: string) {
    super(`HTTP ${status}: ${bodyText}`);
    this.name = 'SseHttpError';
    this.status = status;
    this.bodyText = bodyText;
  }
}

// ---------------------------------------------------------------------------
// Styles
// ---------------------------------------------------------------------------

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    height: '100%',
    backgroundColor: tokens.colorNeutralBackground1,
    ...shorthands.overflow('hidden'),
  },
  messageList: {
    flexGrow: 1,
    // D9/QW2 (spaarkeai-assistant-enhancements-r3, 2026-08-13): explicit
    // `minHeight: 0` on the transcript scroll region. Flex items default to
    // `min-height: auto`, which — in some embedding hosts (notably the
    // "Open in Compose" Xrm dialog iframe, shorter than a full tab) —
    // refuses to shrink this item below its content height even though
    // `overflowY: 'auto'` is set, so the transcript falls back to
    // content-height instead of bounding itself to the pane and scrolling
    // internally (clipped rows + dead whitespace before the composer). See
    // projects/spaarkeai-assistant-enhancements-r4/notes/
    // assistant-viewport-clipping-open-in-compose-handoff.md.
    minHeight: 0,
    overflowY: 'auto',
    display: 'flex',
    flexDirection: 'column',
    ...shorthands.gap(tokens.spacingVerticalS),
    ...shorthands.padding(tokens.spacingVerticalM, tokens.spacingHorizontalM),
    // UAT 2026-08-26 (spaarkeai-compose-r8): content below the last proactive card was clipped and
    // UNREACHABLE BY SCROLLING. Cause: this scroll region is ITSELF a column flex container, so its
    // children are flex items defaulting to `flex-shrink: 1`. Per CSS Flexbox §4.5 an item whose
    // computed `overflow` is not `visible` has an automatic minimum size of ZERO — so the transcript's
    // excess height was absorbed by CRUSHING the footer items that set `overflow: hidden` (the
    // proactive-card panels, and Fluent's <Button> reset style) instead of by scrolling this container.
    // scrollHeight therefore never exceeded clientHeight and there was nothing to scroll TO.
    // NOTE: this is NOT the `minHeight: 0` problem fixed above — that one is real and still needed;
    // these are two independent flex failures on the same element.
    '& > *': { flexShrink: 0 },
    // Breathing room so the final footer row never sits flush against the composer. Must follow the
    // `shorthands.padding` spread above to win.
    paddingBottom: tokens.spacingVerticalXXL,
    position: 'relative',
    // FIX 2 (Phase 0, spaarkeai-assistant-enhancements-r2): thin, light-gray,
    // theme-aware scrollbar — the SAME canonical style ConversationView uses
    // (owner: "use the shared component we use throughout"). ADR-021 semantic
    // tokens; see theme/scrollbar.ts for the single definition.
    ...thinScrollbarStyle,
  },
  emptyState: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    justifyContent: 'center',
    flexGrow: 1,
    ...shorthands.gap(tokens.spacingVerticalS),
    color: tokens.colorNeutralForeground3,
  },
  loadingContainer: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    ...shorthands.padding(tokens.spacingVerticalL),
  },
  errorBanner: {
    ...shorthands.padding(tokens.spacingVerticalS, tokens.spacingHorizontalM),
    backgroundColor: tokens.colorPaletteRedBackground1,
    color: tokens.colorPaletteRedForeground1,
    fontSize: tokens.fontSizeBase200,
    textAlign: 'center',
  },
  playbookChips: {
    display: 'flex',
    flexWrap: 'wrap',
    ...shorthands.gap(tokens.spacingHorizontalS),
    ...shorthands.padding(tokens.spacingVerticalS, tokens.spacingHorizontalM),
  },
  stopGeneratingContainer: {
    display: 'flex',
    justifyContent: 'center',
    ...shorthands.padding(tokens.spacingVerticalXS, tokens.spacingHorizontalM),
  },
  // FR-08 + FR-09 (task 025): toolbar restructure — vertical stack containing
  // the optional chip strip, the controls strip ([Prompt] [+ Attach]), and the
  // input itself. The wrapper itself is a thin layout container; SprkChatInput
  // owns its own top border.
  inputZone: {
    display: 'flex',
    flexDirection: 'column',
    ...shorthands.gap(tokens.spacingVerticalXS),
  },
  // Chip strip — visible only when files.length > 0. R5-4: now an INLINE group inside the
  // controls row (no own padding/full-width), wrapping across up to MAX_ATTACHMENTS (5) chips.
  chipStrip: {
    display: 'inline-flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    ...shorthands.gap(tokens.spacingHorizontalXS),
  },
  // FR-09 + R5-4: one wrapping row holding [ Prompt ▾ ] [ + Attach ] AND the attached-file pills,
  // above the input box. `flexWrap` lets the pills flow onto additional lines on narrow panes.
  controlsStrip: {
    display: 'flex',
    alignItems: 'center',
    flexWrap: 'wrap',
    ...shorthands.gap(tokens.spacingHorizontalS),
    ...shorthands.padding(tokens.spacingVerticalXXS, tokens.spacingHorizontalM),
    ...shorthands.borderTop('1px', 'solid', tokens.colorNeutralStroke2),
  },
  // Individual chip — pill-shaped with filename, status icon, and × dismiss.
  // Uses Fluent v9 token-based colors only (ADR-021, NFR-06 dark-mode safe).
  attachmentChip: {
    display: 'inline-flex',
    alignItems: 'center',
    ...shorthands.gap(tokens.spacingHorizontalXS),
    ...shorthands.padding(tokens.spacingVerticalXXS, tokens.spacingHorizontalS),
    ...shorthands.borderRadius(tokens.borderRadiusCircular),
    ...shorthands.border('1px', 'solid', tokens.colorNeutralStroke2),
    backgroundColor: tokens.colorNeutralBackground3,
    color: tokens.colorNeutralForeground1,
    fontSize: tokens.fontSizeBase200,
    maxWidth: '240px',
  },
  attachmentChipError: {
    ...shorthands.border('1px', 'solid', tokens.colorPaletteRedBorder1),
    backgroundColor: tokens.colorPaletteRedBackground1,
    color: tokens.colorPaletteRedForeground1,
  },
  attachmentChipFilename: {
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
    maxWidth: '160px',
  },
  attachmentChipStatus: {
    display: 'inline-flex',
    alignItems: 'center',
  },
  // UAT 2026-07-21: compact dismiss (×) as a brand-blue filled circle glyph —
  // matches the workspace-tab close affordance. Small footprint so the pill
  // reads tight.
  attachmentChipDismiss: {
    minWidth: '16px',
    maxWidth: '16px',
    height: '16px',
    ...shorthands.padding('0'),
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorBrandForeground1,
    ':hover': {
      color: tokens.colorBrandForeground1,
    },
  },
  // Ported from the retired ActionConfirmationDialog overlay (spaarke-modal-system
  // task 042 — spec FR-13): the HITL action-confirmation parameters box, now
  // rendered inside ConfirmModal's `message` slot. Semantic tokens only (ADR-021) —
  // no hex, no '1px' literals, no inline color styles.
  actionConfirmParameters: {
    backgroundColor: tokens.colorNeutralBackground2,
    ...shorthands.borderRadius(tokens.borderRadiusMedium),
    ...shorthands.padding(tokens.spacingVerticalS, tokens.spacingHorizontalM),
    marginTop: tokens.spacingVerticalS,
    display: 'flex',
    flexDirection: 'column',
    ...shorthands.gap(tokens.spacingVerticalXS),
  },
  actionConfirmParameterRow: {
    display: 'flex',
    ...shorthands.gap(tokens.spacingHorizontalS),
    fontSize: tokens.fontSizeBase200,
  },
  actionConfirmParameterLabel: {
    color: tokens.colorNeutralForeground3,
    fontWeight: tokens.fontWeightSemibold,
    minWidth: '100px',
    flexShrink: 0,
  },
  actionConfirmParameterValue: {
    color: tokens.colorNeutralForeground1,
    wordBreak: 'break-word',
  },
});

// ---------------------------------------------------------------------------
// Component
// ---------------------------------------------------------------------------

/**
 * SprkChat - Full-featured chat component with SSE streaming.
 *
 * Auth v2 (D-AUTH-1, D-AUTH-7): SprkChat takes `authenticatedFetch` and
 * `getAccessToken` as function-based props — NOT a snapshotted `accessToken: string`.
 * `authenticatedFetch` is used for all JSON API calls (session lifecycle, playbooks,
 * context mapping, slash commands, action confirmation, Word export, document
 * persist). `getAccessToken` is used for code paths that cannot use the fetch
 * wrapper: SSE streams (`useSseStream`, plan-approve stream, editor-refine stream)
 * and XHR uploads (`SprkChatUploadZone`). The token is re-acquired on every
 * stream open and never snapshotted into component state.
 *
 * @example
 * ```tsx
 * import { useAuth } from '@spaarke/auth';
 * const { authenticatedFetch, getAccessToken } = useAuth();
 *
 * <SprkChat
 *   playbookId="abc-123"
 *   apiBaseUrl="https://spe-api-dev-67e2xz.azurewebsites.net"
 *   authenticatedFetch={authenticatedFetch}
 *   getAccessToken={getAccessToken}
 *   documentId={docId}
 *   onSessionCreated={(session) => console.log("Session:", session.sessionId)}
 * />
 * ```
 */
/**
 * Map an action ID or label to a Fluent v9 icon element for QuickActionChips.
 *
 * The API returns capability keys (e.g. "search", "selection_revise"); we assign
 * a semantically appropriate icon from the pre-imported icon set. Unknown IDs
 * fall back to SparkleRegular (generic AI action icon).
 */
function mapActionIdToIcon(id: string): React.ReactElement {
  switch (id) {
    case 'search':
      return React.createElement(SearchRegular);
    case 'selection_revise':
      return React.createElement(DocumentTextRegular);
    case 'fact_check':
      return React.createElement(CheckmarkCircleRegular);
    case 'suggest':
    case 'suggest_improvements':
      return React.createElement(LightbulbRegular);
    case 'summarize':
    case 'summary':
      return React.createElement(ArrowSyncRegular);
    default:
      return React.createElement(SparkleRegular);
  }
}

/**
 * Convert IInlineActionInfo[] from the API response to InlineAiAction[] for QuickActionChips.
 *
 * InlineAiAction requires a React element icon; IInlineActionInfo has none, so icons
 * are derived from the capability ID via mapActionIdToIcon().
 */
function mapInlineActionsToChipActions(actions: IInlineActionInfo[]): InlineAiAction[] {
  return actions.map(a => ({
    id: a.id,
    label: a.label,
    icon: mapActionIdToIcon(a.id),
    actionType: (a.actionType === 'diff' ? 'diff' : 'chat') as 'chat' | 'diff',
    description: a.description,
  }));
}

/**
 * Composes the `ConfirmModal` `message` node for a pending HITL action confirmation
 * (spaarke-modal-system task 042 — spec FR-13). Ported verbatim in substance from the
 * retired `ActionConfirmationDialog` overlay: the summary line, plus — when the action
 * carries extracted parameters (e.g. "Recipient: john@example.com") — a bordered
 * parameters box beneath it. This is body copy the user needs before confirming a
 * side-effecting action, so it is preserved rather than dropped in the re-route.
 */
function renderActionConfirmationMessage(
  action: IPendingAction,
  styles: {
    actionConfirmParameters: string;
    actionConfirmParameterRow: string;
    actionConfirmParameterLabel: string;
    actionConfirmParameterValue: string;
  }
): React.ReactNode {
  const paramEntries = Object.entries(action.parameters);
  if (paramEntries.length === 0) {
    return action.summary;
  }
  return (
    <>
      {action.summary}
      <div className={styles.actionConfirmParameters} data-testid="action-parameters">
        {paramEntries.map(([key, value]) => (
          <div key={key} className={styles.actionConfirmParameterRow}>
            <span className={styles.actionConfirmParameterLabel}>{key}:</span>
            <span className={styles.actionConfirmParameterValue}>{value}</span>
          </div>
        ))}
      </div>
    </>
  );
}

export const SprkChat: React.FC<ISprkChatProps> = ({
  sessionId: initialSessionId,
  documentId,
  playbookId,
  analysisId,
  apiBaseUrl,
  authenticatedFetch,
  getAccessToken,
  onSessionCreated,
  onSessionStale,
  onPlaybookChange,
  className,
  // ai-architecture-redesign-r1 G-P1 round-2 (2026-07-06) — host content slot
  // rendered above the input zone (e.g. the Click-path next-step chip strip).
  aboveInputSlot,
  // ai-architecture-redesign-r1 G-P2 round-1 finding 1 (2026-07-06) — host content
  // slot rendered at the END of the transcript, beneath the last assistant message
  // (the consumer chips moved here from aboveInputSlot).
  transcriptFooterSlot,
  // G-P2 round-1 finding 2 (2026-07-06) — Insert affordance is opt-in per host;
  // only hosts with an insert target (AnalysisWorkspace editor) enable it.
  enableInsertToEditor = false,
  onOpenInCompose,
  // spaarkeai-compose-r2 R4 — "Insert into document" (Assistant suggestion → tracked change).
  onInsertToCompose,
  // spaarkeai-compose-r2 FIX #7a — "Open preview" on a persistent "Saved to the DMS" message.
  onOpenSavedPreview,
  // spaarkeai-compose-r2 DEF-12 — per-message Compose-edit controls + the live-edit gate.
  onComposeEditAccept,
  onComposeEditReject,
  onComposeEditTryAnother,
  onComposeEditKeep,
  activeComposeEditLedgerRef,
  documents = [],
  playbooks = [],
  enablePlaybookDiscovery = false,
  predefinedPrompts = [],
  contentRef: externalContentRef,
  maxCharCount,
  hostContext,
  bridge,
  onDocumentStreamEvent: onDocumentStreamEventProp,
  initialMessages,
  onPaneEvent: onPaneEventProp,
  onAttachmentReady,
  // R5 task 020 / D2-11 chat-pane orchestration UX props (all optional;
  // existing consumers ignore — generic shared-lib hooks per ADR-012).
  onAttachmentsChanged,
  inputBusy,
  // CHAT-4/5/6 (UAT 2026-07-19) — host-tunable composer + empty-state chrome.
  hidePromptMenu,
  hideEmptyState,
  inputPlaceholder,
  inputMinRows,
  onAttachmentRemoved,
  injectLocalMessage,
  onLocalMessageInjected,
  // spaarkeai-assistant-enhancements-r2 task 042c-fr-c4 (FR-C4) — one-shot
  // host→send seam (mirrors injectLocalMessage/onLocalMessageInjected). Both
  // optional; existing consumers ignore.
  pendingOutboundMessage,
  onOutboundConsumed,
  // FR-05 (spaarkeai-compose-r7 task 061) — one-shot host→focus seam (mirrors pendingOutboundMessage).
  focusInputSignal,
  onBeforeSendMessage,
  // R6 Pillar 8 task 097b / TIER-C surface completion — fires whenever the
  // internal messages array changes. Optional; ADR-012 context-agnostic.
  onMessagesChange,
  // spaarkeai-compose-r2 task 072 (FR-35 Doc Q&A stretch) — fires with the full
  // ICitation[] (incl. excerpt) whenever a non-empty citations set arrives.
  // Optional observation callback; ADR-012 context-agnostic.
  onCitations,
  // R6 Pillar 8 (tasks 080+) outbound-body decoration hook (optional; ADR-012
  // context-agnostic). Existing consumers ignore.
  onDecorateOutboundBody,
  // chat-routing-redesign-r1 task 117a/117b — playbook-options forwarding +
  // inline link-button click handlers. All optional; ADR-012 generic seam.
  onPlaybookOptions: onPlaybookOptionsProp,
  onSelectPlaybook,
  onOpenLibraryModal,
  // spaarke-ai-architecture-redesign-r2 task 062 (FR-A1-06 / FR-B-13) — outcome_card
  // next-step chip click forwarding to host. Optional; ADR-012 generic seam (same
  // pattern as onSelectPlaybook/onOpenLibraryModal above).
  onNextStep,
  // spaarkeai-assistant-enhancements-r4 task 021b — capability suggestion chip →
  // host Click-path dispatch (dispatchConsumer). ADR-012 generic seam (same
  // pattern as onNextStep above).
  onSuggestionCapabilitySelect,
  // R6 Pillar 6c / task 095 — trace bridge: context_event SSE forwarding to host.
  onContextEvent: onContextEventProp,
  // FR-P2-03 task 032 — capture_mode: modal wizard escape forwarding to host.
  onElicitationModal: onElicitationModalProp,
  // spaarkeai-assistant-enhancements-r1 P0(b) — TEXT-path surface_launch forwarding to host.
  onSurfaceLaunch: onSurfaceLaunchProp,
}) => {
  const styles = useStyles();
  const messageListRef = React.useRef<HTMLDivElement>(null);
  const highlightContainerRef = externalContentRef || messageListRef;

  // P1-4 (UAT 2026-07-18): Copilot-style sticky-bottom auto-scroll. The viewport
  // pins to the newest entry, BUT only while the user is already at (near) the
  // bottom — if they scroll up to read history, new messages/streaming no longer
  // yank them back down. `isPinnedToBottomRef` tracks that intent; the onScroll
  // handler recomputes it on every user scroll; the auto-scroll effect honors it.
  const isPinnedToBottomRef = React.useRef(true);
  const handleMessageListScroll = React.useCallback(() => {
    const el = messageListRef.current;
    if (!el) return;
    // Pinned when within 80px of the bottom (tolerant of sub-pixel + fast streams).
    isPinnedToBottomRef.current = el.scrollHeight - el.scrollTop - el.clientHeight < 80;
  }, []);

  // spaarkeai-assistant-enhancements-r2 Phase 0 FIX 1 — "pin new user message to
  // top" scroll behavior (owner request, ChatGPT/Claude pattern). On send, the
  // NEW user message is scrolled to the top of the viewport (instead of the
  // legacy scroll-to-bottom) so the full streaming response is readable without
  // the user scrolling. `lastUserMessageElRef` targets the just-added user
  // message's wrapper node; `trailingSpacerRef` is sized to the container's
  // viewport height so a short assistant response can still land at the top
  // (there is always enough scroll room below); `pendingPinToTopRef` is a plain
  // ref (not state) armed synchronously inside handleSend and consumed by the
  // effect below once the new nodes exist in the DOM.
  const lastUserMessageElRef = React.useRef<HTMLDivElement | null>(null);
  // spaarkeai-compose-r8 UAT round 1 #7 (2026-09-02) — the pin-to-top anchor for an INJECTED turn.
  //
  // `lastUserMessageElRef` targets the last USER message, which is right for a typed send. Host-injected
  // turns (`injectLocalMessage`) are ASSISTANT-role — an inline Compose AI action produces a result with
  // no user message in front of it — so that anchor would pin some older question instead of the new
  // answer. The owner's report was exactly this: after an inline AI tool returns, "it is difficult to
  // know what in the Assistant pane applies to the latest change", because the new turn appended at the
  // bottom while a typed turn would have pinned to the top.
  const lastMessageElRef = React.useRef<HTMLDivElement | null>(null);
  /** True when the armed pin should target the LAST message (injection) rather than the last USER one. */
  const pinTargetIsLastMessageRef = React.useRef(false);
  const trailingSpacerRef = React.useRef<HTMLDivElement | null>(null);
  const pendingPinToTopRef = React.useRef(false);

  // Ref to the root container — passed to QuickActionChips for width-based visibility (NFR-04)
  const rootContainerRef = React.useRef<HTMLDivElement>(null);

  // Playbook discovery (fetches available playbooks for the selector + quick-action chips).
  // Opt-in (default off): the endpoint returns every playbook the user owns, uncurated — which
  // surfaced as a raw "Playbook:" dropdown + chip wall in the Assistant once the BFF owner filter
  // was corrected (uac-r2 #1312). The Assistant picks capabilities from the closed catalog instead.
  const { playbooks: discoveredPlaybooks } = useChatPlaybooks({
    apiBaseUrl,
    authenticatedFetch,
    enabled: enablePlaybookDiscovery,
  });

  // Analysis context mapping — only active when analysisId is provided (analysis mode)
  // Re-fetches when playbookId changes so chips reflect the active playbook's capabilities (FR-08)
  const { contextMapping } = useChatContextMapping({
    analysisId,
    playbookId,
    apiBaseUrl,
    authenticatedFetch,
  });

  // Convert API inline actions to InlineAiAction[] for QuickActionChips
  const quickChipActions = React.useMemo((): InlineAiAction[] => {
    if (!contextMapping || contextMapping.inlineActions.length === 0) return [];
    return mapInlineActionsToChipActions(contextMapping.inlineActions);
  }, [contextMapping]);

  // Merge passed-in playbooks with discovered ones (deduplicate by id)
  const allPlaybooks = React.useMemo((): IPlaybookOption[] => {
    const seen = new Set<string>(playbooks.map(p => p.id));
    const merged = [...playbooks];
    for (const pb of discoveredPlaybooks) {
      if (!seen.has(pb.id)) {
        seen.add(pb.id);
        merged.push(pb);
      }
    }
    return merged;
  }, [playbooks, discoveredPlaybooks]);

  // Session management
  const chatSession = useChatSession({ apiBaseUrl, authenticatedFetch, initialMessages });
  const {
    session,
    messages,
    isLoading: isSessionLoading,
    error: sessionError,
    createSession,
    resumeSession,
    loadHistory,
    switchContext,
    addMessage,
    updateLastMessage,
    insertMessageBeforeLast,
    updateLastMessageMetadata,
    updateMessageMetadataAt,
  } = chatSession;

  // Dynamic slash commands — fetches from BFF on session init, re-fetches on context change (FR-05, FR-17)
  // dynamicSlashCommands is the BFF-only portion; SprkChatInput merges with DEFAULT_SLASH_COMMANDS internally
  const { dynamicCommands: dynamicSlashCommands } = useDynamicSlashCommands({
    sessionId: session?.sessionId,
    apiBaseUrl,
    authenticatedFetch,
    playbookId,
    hostContext,
  });

  // SSE streaming
  const sseStream = useSseStream();
  const {
    content: streamedContent,
    isDone: streamDone,
    isStreaming,
    isTyping,
    error: streamError,
    suggestions,
    citations: streamCitations,
    plainLength: streamPlainLength,
    pendingPlanId,
    pendingPlanData,
    pendingActionEvent,
    startStream,
    cancelStream,
    clearSuggestions,
    clearPendingActionEvent,
    setOnDocumentStreamEvent,
    setOnPaneEvent,
    setOnPlaybookOptions,
    setOnContextEvent,
    setOnElicitationModal,
    setOnSurfaceLaunch,
  } = sseStream;

  // Track current streaming state
  const isStreamingRef = React.useRef<boolean>(false);

  // Editor-sourced refine state (separate from chat SSE stream)
  const [isEditorRefining, setIsEditorRefining] = React.useState(false);
  const [editorRefineError, setEditorRefineError] = React.useState<Error | null>(null);
  const editorRefineAbortRef = React.useRef<AbortController | null>(null);

  // Plan approval streaming state (Phase 2F — task 072)
  // Separate from the main sseStream so plan execution doesn't overwrite chat content.
  const [isPlanApproving, setIsPlanApproving] = React.useState(false);
  const planApproveAbortRef = React.useRef<AbortController | null>(null);

  // A reply is being written into the LAST message by one of three writers: the chat stream
  // (isStreamingRef — set from send until the stream ends), plan execution, or editor refine.
  // While one is active, sends are blocked and any other message is inserted BEFORE that last
  // message, because every writer targets the last position (updateLastMessage) (#1906).
  const isReplyBusy = isStreaming || isPlanApproving || isEditorRefining;
  const otherWriterActiveRef = React.useRef<boolean>(false);
  otherWriterActiveRef.current = isPlanApproving || isEditorRefining;
  const appendMessage = React.useCallback(
    (message: IChatMessage) => {
      if (isStreamingRef.current || otherWriterActiveRef.current) {
        insertMessageBeforeLast(message);
      } else {
        addMessage(message);
      }
    },
    [addMessage, insertMessageBeforeLast]
  );

  // "Stop generating" stops whichever writer is active (plan execution and editor refine have
  // their own streams; without this the composer stays locked until they end on their own).
  const handleStopGenerating = React.useCallback(() => {
    cancelStream();
    planApproveAbortRef.current?.abort();
    editorRefineAbortRef.current?.abort();
  }, [cancelStream]);

  // ── Document persistence state (FR-14: Save to matter files) ─────────────
  // Tracks persistence state per document ID, keyed by documentId.
  // Stored separately from message state to avoid adding mutation methods to useChatSession.
  const [documentPersistenceState, setDocumentPersistenceState] = React.useState<
    Map<string, { state: 'idle' | 'saving' | 'saved' | 'error'; savedFileUrl?: string }>
  >(new Map());

  // ── Document upload drag-and-drop state (FR-13: drag-and-drop to context injection) ──
  // Tracks whether the user is dragging a file over the chat area.
  // dragCounter handles nested enter/leave events from child elements.
  const [isDragging, setIsDragging] = React.useState(false);
  const dragCounterRef = React.useRef(0);

  // ── Action chip upload state (AIPU-058: programmatic upload trigger) ──
  // Hidden file input ref — clicked programmatically when user selects
  // the "[action:upload] Upload File" action chip from SprkChatSuggestions.
  // The input's onChange handler reuses the same SprkChatUploadZone flow.
  const fileInputRef = React.useRef<HTMLInputElement>(null);
  const [actionUploadFile, setActionUploadFile] = React.useState<File | null>(null);

  // ── FR-07 + FR-09 (tasks 024, 025, 026): Multi-file chat attachment state ─
  // The `+` button in the controls strip opens a native file picker; selected
  // files flow through `useChatFileAttachment.addFiles`. Task 026 wires the
  // hook's `attachments` (status === 'ready' chips only, NFR-04 caps already
  // enforced) into the outbound POST body in handleSend. `clearAll` empties the
  // chip state after a successful stream completion (see streamDone effect).
  //
  // Backend contract (per spike 001 + Phase E task 050): the
  // POST /api/ai/chat/sessions/{sessionId}/messages DTO will accept an optional
  // `attachments: ChatMessageAttachment[]` property where each entry has
  // `{ filename, contentType, textContent }` (camelCase via System.Text.Json
  // default policy). Until task 050 ships, the field is silently dropped by
  // the BFF — sending it unconditionally is safe and lands cleanly post-050.
  const attachmentInputRef = React.useRef<HTMLInputElement>(null);
  const {
    files: attachmentFiles,
    attachments: chatAttachments,
    addFiles: addAttachmentFiles,
    removeFile: removeAttachmentFile,
    clearAll: clearAttachments,
  } = useChatFileAttachment();

  // ── R4 task 042 (W-4): onAttachmentReady host callback ────────────────────
  //
  // Fires the host callback once per file that transitions to `ready` state.
  // Hosts (e.g. ConversationPane in SpaarkeAi) use this to dispatch
  // `widget_load` on the workspace PaneEventBus channel so the file mounts as
  // a workspace tab while the user composes their message.
  //
  // The ref tracks which attachment IDs have already been signalled — prevents
  // double-firing when the chip list re-renders for unrelated reasons (status
  // patches, removals, etc.). Cleared when chips are removed so re-adding the
  // same file re-fires the callback (operator-visible intent: re-uploading
  // should re-open the tab).
  const notifiedReadyRef = React.useRef<Set<string>>(new Set());
  React.useEffect(() => {
    if (!onAttachmentReady) return;

    const currentIds = new Set<string>();
    for (const chip of attachmentFiles) {
      currentIds.add(chip.id);
      if (chip.status !== 'ready') continue;
      if (notifiedReadyRef.current.has(chip.id)) continue;
      if (typeof chip.textContent !== 'string') continue;

      notifiedReadyRef.current.add(chip.id);
      try {
        onAttachmentReady({
          filename: chip.filename,
          contentType: chip.mimeType,
          textContent: chip.textContent,
          // R5 task 036: forward the original File reference so hosts can
          // post the binary to /documents instead of synthesizing a File
          // from extracted text (synthetic Files fail BFF Document
          // Intelligence for PDF/DOCX).
          file: chip.file,
        });
      } catch {
        // Host callback errors must not break SprkChat's attachment lifecycle.
        // Errors are swallowed; the host is responsible for its own telemetry.
      }
    }

    // Prune the notified set so re-adding a previously-removed file re-fires.
    for (const id of Array.from(notifiedReadyRef.current)) {
      if (!currentIds.has(id)) notifiedReadyRef.current.delete(id);
    }
  }, [attachmentFiles, onAttachmentReady]);

  // ── R5 task 020 / D2-11: onAttachmentsChanged host callback ──────────────
  //
  // Fires the host callback on every chip lifecycle mutation — add, remove,
  // status transition. Independent of `onAttachmentReady` (which fires only
  // on extracting→ready transitions). Hosts (ConversationPane) use this to
  // derive the "N files attached" indicator count + the `uploadedFileCount`
  // input for tri-mode `/summarize` routing (R5 FR-03).
  //
  // Generic chip shape only crosses the boundary — NO host-specific types,
  // preserving ADR-012 shared-lib context-agnosticism.
  React.useEffect(() => {
    if (!onAttachmentsChanged) return;
    try {
      onAttachmentsChanged(attachmentFiles);
    } catch {
      // Host callback errors must not break SprkChat's attachment lifecycle.
      // Errors are swallowed; the host is responsible for its own telemetry.
    }
  }, [attachmentFiles, onAttachmentsChanged]);

  // ── R5 task 020 / D2-11: injectLocalMessage one-shot injection ───────────
  //
  // When the host transitions `injectLocalMessage` from null → non-null, append
  // the message to the chat thread via `addMessage` (the same path streamed
  // turns use). The host is responsible for clearing the prop back to null via
  // `onLocalMessageInjected` so re-renders do not re-inject the same message.
  //
  // The `dispatchedRef` guards against double-injection during React Strict
  // Mode double-invocation of effects in development: we record the reference
  // identity of the message we last dispatched and skip if the prop has not
  // changed identity.
  const lastInjectedRef = React.useRef<IChatMessage | null>(null);
  React.useEffect(() => {
    if (!injectLocalMessage) {
      lastInjectedRef.current = null;
      return;
    }
    if (lastInjectedRef.current === injectLocalMessage) return;
    lastInjectedRef.current = injectLocalMessage;
    // While a reply is being written into the last message, insert BEFORE it (appendMessage):
    // an appended injection would be overwritten by the reply. The reply's turn is already
    // pinned, so the pin is not re-armed for it.
    if (isStreamingRef.current || otherWriterActiveRef.current) {
      appendMessage(injectLocalMessage);
    } else {
      addMessage(injectLocalMessage);
      // UAT round 1 #7 — give an injected turn the SAME pin-to-top treatment a typed turn gets, anchored
      // to the injected message itself. Releasing the bottom-pin matters as much as arming the top-pin:
      // without it the streaming auto-scroll below yanks the viewport back down (the same pairing
      // handleSend does).
      isPinnedToBottomRef.current = false;
      pinTargetIsLastMessageRef.current = true;
      pendingPinToTopRef.current = true;
    }
    if (onLocalMessageInjected) {
      try {
        onLocalMessageInjected();
      } catch {
        // Host callback errors must not break the injection lifecycle.
      }
    }
  }, [injectLocalMessage, onLocalMessageInjected, addMessage, appendMessage]);

  // Imperative handle for SprkChatInput so the [Prompt] button in our controls
  // strip can open the slash menu without re-implementing the wiring (FR-09).
  const inputHandleRef = React.useRef<ISprkChatInputHandle>(null);

  // Additional documents state for multi-document context
  const [additionalDocumentIds, setAdditionalDocumentIds] = React.useState<string[]>([]);
  const additionalDocsDebounceRef = React.useRef<ReturnType<typeof setTimeout> | null>(null);

  // Cross-pane selection listener (receives selection_changed from Analysis Workspace editor)
  const { selection: crossPaneSelection, clearSelection: clearCrossPaneSelection } = useSelectionListener({
    bridge: bridge ?? null,
    enabled: !!bridge,
  });

  // ── Task R2-039: HITL Action Confirmation + Autonomous Execution UX ──────
  // pendingAction: holds the action awaiting user confirmation (HITL path)
  // isConfirmingAction: true while the confirmed action is being dispatched
  const [pendingAction, setPendingAction] = React.useState<IPendingAction | null>(null);
  const [isConfirmingAction, setIsConfirmingAction] = React.useState(false);

  // Fluent v9 Toaster for autonomous action success/error feedback (ADR-021)
  const toasterId = useId('sprkchat-toaster');
  const { dispatchToast } = useToastController(toasterId);

  /**
   * Handle action_confirmation SSE event (requiresConfirmation=true).
   * Sets the pendingAction state to show the ActionConfirmationDialog.
   */
  const handleActionConfirmationEvent = React.useCallback(
    (data: IChatSseEventData) => {
      if (!data.actionId || !data.actionName || !session) return;

      const action: IPendingAction = {
        actionId: data.actionId,
        actionName: data.actionName,
        summary: data.summary || 'This action requires your confirmation before proceeding.',
        parameters: data.parameters || {},
        sessionId: session.sessionId,
      };
      setPendingAction(action);
    },
    [session]
  );

  /**
   * Handle action_success SSE event (requiresConfirmation=false — autonomous execution).
   * Shows a Fluent v9 success toast (ADR-021).
   */
  const handleActionSuccessEvent = React.useCallback(
    (data: IChatSseEventData) => {
      dispatchToast(
        React.createElement(
          Toast,
          null,
          React.createElement(ToastTitle, null, 'Action Completed'),
          React.createElement(ToastBody, null, data.message || 'Action executed successfully.')
        ),
        { intent: 'success', timeout: 5000 }
      );
    },
    [dispatchToast]
  );

  /**
   * Handle action_error SSE event (action execution failed).
   * Shows a Fluent v9 error toast (ADR-021).
   */
  const handleActionErrorEvent = React.useCallback(
    (data: IChatSseEventData) => {
      dispatchToast(
        React.createElement(
          Toast,
          null,
          React.createElement(ToastTitle, null, 'Action Failed'),
          React.createElement(ToastBody, null, data.message || 'The action could not be completed.')
        ),
        { intent: 'error', timeout: 8000 }
      );
    },
    [dispatchToast]
  );

  /**
   * Handle action_outcome SSE event (spaarke-ai-architecture-redesign-r2 task 044c).
   *
   * Emitted on the AUTO-EXECUTE (no-dialog) gate leg — a clear low-risk side effect
   * (e.g. "create a follow-up task…") that the Confirmation Policy v2 engine resolved
   * to Execute/ExecuteWithUndo WITHOUT a confirmation dialog. THE GAP this closes: the
   * server has always emitted this frame (task 044, SideEffectGateAIFunction.cs:490),
   * but no client consumed it, so the auto-executed action rendered ONLY grounded text
   * — never the ✅ OutcomeCard + record chip + Undo chip.
   *
   * Routes to the SAME `outcome_card` render path the gate-RESUME leg uses
   * (handleActionConfirm above, ~line 761) — no new card component, no second render
   * path. `actionOutcomeDataToCard` (OutcomeCard.tsx) adapts the frame's flattened
   * view-projection fields into the full IOutcomeCard shape that renderer expects.
   */
  const handleActionOutcomeEvent = React.useCallback(
    (data: IChatSseEventData) => {
      const card = actionOutcomeDataToCard(data);
      // Arrives mid-stream: keep the streaming reply in the last position.
      appendMessage({
        role: 'Assistant',
        content: `✅ ${card.summary.userFacing}`,
        timestamp: new Date().toISOString(),
        metadata: { responseType: 'outcome_card', data: card },
      });
    },
    [appendMessage]
  );

  /**
   * Handle dialog_open SSE event.
   * Opens a Code Page dialog via Xrm.Navigation.navigateTo with pre-populated fields.
   *
   * @see ADR-006 — MUST use Xrm.Navigation.navigateTo with pageType="webresource"
   */
  const handleDialogOpenEvent = React.useCallback((data: IChatSseEventData) => {
    if (!data.targetPage) {
      console.warn('[SprkChat] dialog_open event missing targetPage, ignoring.');
      return;
    }

    openCodePageDialog({
      targetPage: data.targetPage,
      prePopulateFields: data.prePopulateFields || {},
      width: data.width,
      height: data.height,
    });
  }, []);

  /**
   * Handle navigate SSE event (Task R2-052).
   * Navigates to a Dataverse record, external URL, or Code Page.
   *
   * @see ADR-006 — MUST use Xrm.Navigation for Code Page navigation
   */
  const handleNavigateEvent = React.useCallback((data: IChatSseEventData) => {
    if (!data.url && !data.targetPage) {
      console.warn('[SprkChat] navigate event missing both url and targetPage, ignoring.');
      return;
    }

    navigateToTarget({
      url: data.url,
      targetPage: data.targetPage,
      parameters: data.parameters || {},
      playbookId: data.playbookId,
    });
  }, []);

  /**
   * Confirm the pending action (user clicked Confirm in ActionConfirmationDialog).
   * Dispatches the action to the BFF; the confirmed result renders as an assistant
   * message IN THE TRANSCRIPT (FR-P3-03 / task 042 — the G-P2 UAT finding-6 lesson:
   * a transient toast reads as "nothing happened"; the completion message must live
   * where the conversation lives). The server executed the suspended invocation and
   * ledger-wrote the outcome BEFORE this response (ADR-040 render-follows-store).
   */
  const handleActionConfirm = React.useCallback(
    async (action: IPendingAction) => {
      setIsConfirmingAction(true);
      // True while the action keeps waiting, so that Confirm can be clicked again.
      let staysPending = false;
      try {
        const result = await dispatchConfirmedAction(action, apiBaseUrl, authenticatedFetch);

        if (result.success) {
          if (result.outcome) {
            // task 035 / FR-A1-06: the server emitted a structured OutcomeCard for this
            // confirmed side-effect. Render it via the OutcomeCard component (server-composed
            // link chip + next-step chips) instead of the ad-hoc markdown "[Open record]" link.
            // The plain-text content stays as an accessible fallback for the transcript.
            addMessage({
              role: 'Assistant',
              content: `✅ ${result.message}`,
              timestamp: new Date().toISOString(),
              metadata: { responseType: 'outcome_card', data: result.outcome },
            });
          } else {
            // G-P3 UAT round-4 R4-3 (2026-07-07): pre-035 fallback — confirmed executions carry
            // a server-composed MDA deep link to the created record; render it as a clickable
            // markdown link (the transcript renderer opens links in a new tab). Used when the
            // server did not emit a structured card (e.g. the Binding-dispatch leg).
            const recordLink = result.recordUrl ? ` [Open record](${result.recordUrl})` : '';
            addMessage({
              role: 'Assistant',
              content: `✅ ${result.message}${recordLink}`,
              timestamp: new Date().toISOString(),
            });
          }
        } else if (result.errorCode === 'gate.no-binding-target') {
          // G-P2 UAT round-1 finding 6 (2026-07-06), narrowed by FR-P3-03 (task 042):
          // typed-handler confirms now EXECUTE server-side; this branch remains only
          // for invocations with no resolvable execution target (tool row not
          // chat-available / handler missing / compound AI off) — the server records
          // the approval and closes the gate `confirmed-unexecutable`. Render an
          // HONEST assistant message in the transcript. No fabricated success.
          addMessage({
            role: 'Assistant',
            content:
              `Got it — "${action.actionName}" is recorded and approved, but this ` +
              'action cannot be executed from chat in this environment. Nothing was ' +
              'created or modified.',
            timestamp: new Date().toISOString(),
          });
        } else {
          // G-P3 UAT round-2 R2-A (2026-07-07): a failed confirm previously rendered
          // ONLY a transient error toast — the operator saw "nothing happened" while
          // the server had returned a 502 with the real failure reason (three
          // dataverse.create_record confirms failed silently this way). Apply the same
          // G-P2 finding-6 lesson as the success branch: the outcome must live where
          // the conversation lives. The server persists the matching transcript
          // message for the next turn's model; this local message covers the live view.
          staysPending = result.errorCode === DISPATCH_TRY_AGAIN_CODE;
          addMessage({
            role: 'Assistant',
            content: `❌ ${result.message} Nothing was created or modified by this confirmation.`,
            timestamp: new Date().toISOString(),
          });
        }
      } finally {
        setIsConfirmingAction(false);
        if (!staysPending) setPendingAction(null);
      }
    },
    [apiBaseUrl, authenticatedFetch, addMessage]
  );

  /**
   * Cancel the pending action (user clicked Cancel in ActionConfirmationDialog).
   * Rejects the gate server-side (FR-P2-03 / task 032: the `rejected` Gate marker
   * lands in the session ledger — ADR-040 append-only correlation) and clears the
   * dialog. Rejection failures are logged, never blocking the dialog close.
   */
  const handleActionCancel = React.useCallback(() => {
    const action = pendingAction;
    setPendingAction(null);
    if (!action) return;

    rejectPendingAction(action, apiBaseUrl, authenticatedFetch)
      .then(result => {
        if (!result.success) {
          console.warn('[SprkChat] gate reject failed:', result.message);
        }
      })
      .catch((err: unknown) => {
        console.warn('[SprkChat] gate reject failed:', err);
      });
  }, [pendingAction, apiBaseUrl, authenticatedFetch]);

  /**
   * ConfirmModal onClose/onConfirm wrappers (spaarke-modal-system task 042).
   *
   * The retired ActionConfirmationDialog overlay disabled BOTH its Cancel and
   * Confirm buttons for the duration of the async dispatch, preventing any
   * re-entrant confirm/cancel while a confirmation was in flight. The preset's
   * `busy` prop (added in the P2 consolidation) now restores that visual
   * disabled + spinner state; these thin wrappers remain as defense-in-depth so
   * the Cancel button AND the header × (ConfirmModal's onClose covers both)
   * stay no-ops while `isConfirmingAction` is true even if focus/keyboard
   * activation races the disabled state.
   */
  const handleConfirmModalClose = React.useCallback(() => {
    if (isConfirmingAction) return;
    handleActionCancel();
  }, [isConfirmingAction, handleActionCancel]);

  const handleConfirmModalConfirm = React.useCallback(() => {
    if (isConfirmingAction || !pendingAction) return;
    handleActionConfirm(pendingAction);
  }, [isConfirmingAction, pendingAction, handleActionConfirm]);

  // Initialize session on mount.
  //
  // R7 Wave 12.3 Phase 12.3a UAT fix (2026-07-03) — this effect PREVIOUSLY called
  // `createSession()` in BOTH branches, so a host-provided `initialSessionId` was
  // ignored and every mount created a fresh server session. That caused a
  // desynchronization with sibling widgets (uploads, playbook picker) that read the
  // host's persisted `chatSessionId`: files uploaded to session A were invisible to
  // the message send that hit newly-created session B.
  //
  // New behavior:
  //   1. If `initialSessionId` is provided, RESUME it (seed local state, no POST).
  //      Then `loadHistory()` — if the server returns 404, the session is stale
  //      (Redis TTL expired, cleaned up, etc.), so we call `onSessionStale` so the
  //      host can clear its persisted id, and then create fresh.
  //   2. If `initialSessionId` is null/undefined, create a new session (same as before).
  React.useEffect(() => {
    const initSession = async () => {
      if (initialSessionId) {
        resumeSession(initialSessionId);
        // Note: history load runs from the effect below once `session` is set.
      } else {
        const newSession = await createSession(documentId, playbookId, hostContext);
        if (newSession && onSessionCreated) {
          onSessionCreated(newSession);
        }
      }
    };

    initSession();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  // Load history + stale-session fallback for the resumed-session path.
  //
  // Fires once `session` becomes non-null AND `initialSessionId` was provided (i.e.,
  // we resumed rather than created). If the server returns 404 for the history endpoint,
  // the resumed session id is stale — notify the host (`onSessionStale`) so it can clear
  // its persisted id, then create a fresh session and emit `onSessionCreated` so parallel
  // widgets pick up the new id.
  React.useEffect(() => {
    if (!session || !initialSessionId) return;
    if (session.sessionId !== initialSessionId) return; // avoid firing again after a fresh create replaced the resumed session

    let cancelled = false;
    (async () => {
      const result = await loadHistory();
      if (cancelled) return;
      if (result.staleSession) {
        console.warn('[SprkChat] resumed session', initialSessionId, 'is stale on server — creating fresh');
        if (onSessionStale) onSessionStale(initialSessionId);
        const fresh = await createSession(documentId, playbookId, hostContext);
        if (!cancelled && fresh && onSessionCreated) {
          onSessionCreated(fresh);
        }
      }
    })();
    return () => {
      cancelled = true;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [session?.sessionId]);

  // Update streaming message content as tokens arrive.
  //
  // Gated on isStreamingRef, not `isStreaming` (#1906): when the final tokens and
  // the terminal event (done, error, or the stream closing) arrive in one network
  // read, React commits the last setContent together with setIsStreaming(false),
  // so no render sees `isStreaming` true with the final text — the reply rendered
  // truncated or empty and lost its citation markers. isStreamingRef stays true
  // until the completion effects below clear it, and they must stay declared
  // AFTER this one: effects run in declaration order within a commit, so the
  // final render is still treated as part of the stream. `isStreaming` is not a
  // dependency, so its flip at the end never writes on its own.
  React.useEffect(() => {
    if (streamedContent && isStreamingRef.current) {
      updateLastMessage(streamedContent);
    }
  }, [streamedContent, updateLastMessage]);

  // Store the reply's citations on its message so the [N] markers stay clickable after later
  // turns (the hook's `citations` state is cleared by the next stream). Same ordering rule.
  React.useEffect(() => {
    if (streamCitations.length > 0 && isStreamingRef.current) {
      updateLastMessageMetadata({ citations: streamCitations });
    }
  }, [streamCitations, updateLastMessageMetadata]);

  // The reply's plain-words lead is kept on its message too, for the finished rendering.
  React.useEffect(() => {
    if (streamPlainLength > 0 && isStreamingRef.current) {
      updateLastMessageMetadata({ plainLength: streamPlainLength });
    }
  }, [streamPlainLength, updateLastMessageMetadata]);

  // Handle stream completion. Keep this effect AFTER the two effects above (#1906).
  // The ref is cleared when the stream ends by ANY path (done, error, abort, or the
  // server closing without `done`) so the injection effect knows the last message
  // is no longer being written.
  const wasStreamingRef = React.useRef<boolean>(false);
  React.useEffect(() => {
    const ended = wasStreamingRef.current && !isStreaming;
    wasStreamingRef.current = isStreaming;
    if (ended && !streamDone) {
      isStreamingRef.current = false;
    }
  }, [isStreaming, streamDone]);
  React.useEffect(() => {
    if (streamDone && isStreamingRef.current) {
      isStreamingRef.current = false;
      // Final content was applied by the content effect above in this same commit.
      // FR-07 (task 026): clear in-memory attachment chips on successful send
      // completion. On error (streamError set, streamDone NOT set), chips remain
      // visible so the user can retry without re-attaching. clearAll is a no-op
      // when there are no attachments, so it's safe to call unconditionally.
      clearAttachments();
    }
  }, [streamDone, clearAttachments]);

  // Phase 2F: When a plan_preview SSE event arrives, update the last assistant message's metadata
  // so PlanPreviewCard renders correctly instead of the plain text bubble.
  // This runs whenever pendingPlanId becomes non-null (set by useSseStream on plan_preview event).
  React.useEffect(() => {
    if (!pendingPlanId || !pendingPlanData) {
      return;
    }
    // Map backend step shape to IChatMessagePlanStep format
    const planSteps = (pendingPlanData.steps ?? []).map(s => ({
      id: s.id,
      description: s.description,
      status: s.status as 'pending' | 'running' | 'completed' | 'failed',
    }));
    updateLastMessageMetadata({
      responseType: 'plan_preview',
      planTitle: pendingPlanData.planTitle,
      plan: planSteps,
      data: {
        planId: pendingPlanData.planId,
        analysisId: pendingPlanData.analysisId,
        writeBackTarget: pendingPlanData.writeBackTarget,
      },
    });
  }, [pendingPlanId, pendingPlanData, updateLastMessageMetadata]);

  // Task R2-039/R2-052/044c: Handle action/dialog/navigate/outcome SSE events from the stream.
  // Dispatches to the appropriate handler based on event type:
  // - action_confirmation → show ActionConfirmationDialog
  // - action_success → show success toast
  // - action_error → show error toast
  // - dialog_open → open Code Page via Xrm.Navigation.navigateTo
  // - navigate → navigate to record/URL via Xrm.Navigation (R2-052)
  // - action_outcome → render the auto-execute OutcomeCard (task 044c)
  React.useEffect(() => {
    if (!pendingActionEvent) return;

    const { type, data } = pendingActionEvent;

    switch (type) {
      case 'action_confirmation':
        handleActionConfirmationEvent(data);
        break;
      case 'action_success':
        handleActionSuccessEvent(data);
        break;
      case 'action_error':
        handleActionErrorEvent(data);
        break;
      case 'dialog_open':
        handleDialogOpenEvent(data);
        break;
      case 'navigate':
        handleNavigateEvent(data);
        break;
      case 'action_outcome':
        // task 044c: auto-execute (no-dialog) gate leg — render via outcome_card.
        handleActionOutcomeEvent(data);
        break;
    }

    // Clear the event so it's not processed again
    clearPendingActionEvent();
  }, [
    pendingActionEvent,
    handleActionConfirmationEvent,
    handleActionSuccessEvent,
    handleActionErrorEvent,
    handleDialogOpenEvent,
    handleNavigateEvent,
    handleActionOutcomeEvent,
    clearPendingActionEvent,
  ]);

  // ── Task R2-051 + Task 007: Forward BFF document_stream SSE events ──
  //
  // Registers a synchronous callback with useSseStream that fires for every
  // document_stream_start/token/end SSE event.
  //
  // Two forwarding paths (may both be active simultaneously):
  //   1. bridge.emit() → BroadcastChannel → useDocumentStreamConsumer (legacy)
  //   2. onDocumentStreamEventProp → direct callback → AnalysisAiContext (unified page)
  //
  // When bridge is null and onDocumentStreamEventProp is provided, events go
  // exclusively through the direct callback (zero-serialization path).
  //
  // Uses a callback (not React state) because document_stream_token events
  // arrive at high frequency (one per AI-generated token). React state batching
  // would coalesce multiple token events in a single render frame, causing
  // lost tokens. The synchronous callback ensures every token is forwarded.
  //
  // SECURITY (ADR-015): Only content tokens and structural metadata are forwarded.
  // Auth tokens, credentials, and user PII are NEVER included in bridge messages.
  React.useEffect(() => {
    const hasBridge = !!bridge;
    const hasDirectCallback = !!onDocumentStreamEventProp;

    if (!hasBridge && !hasDirectCallback) {
      setOnDocumentStreamEvent(null);
      return;
    }

    setOnDocumentStreamEvent(event => {
      try {
        // Path 1: BroadcastChannel bridge (legacy cross-pane path)
        if (bridge) {
          switch (event.type) {
            case 'document_stream_start':
              bridge.emit('document_stream_start', {
                operationId: event.operationId,
                targetPosition: event.targetPosition,
                operationType: event.operationType,
              });
              break;

            case 'document_stream_token':
              bridge.emit('document_stream_token', {
                operationId: event.operationId,
                token: event.token,
                index: event.index,
              });
              break;

            case 'document_stream_end':
              bridge.emit('document_stream_end', {
                operationId: event.operationId,
                cancelled: event.cancelled,
                totalTokens: event.totalTokens,
              });
              break;
          }
        }

        // Path 2: Direct callback (unified page, zero-serialization)
        if (onDocumentStreamEventProp) {
          onDocumentStreamEventProp(event);
        }
      } catch (err) {
        console.error('[SprkChat] Failed to forward document_stream event:', err);
      }
    });

    return () => {
      setOnDocumentStreamEvent(null);
    };
  }, [bridge, onDocumentStreamEventProp, setOnDocumentStreamEvent]);

  // ── Task 041: Register pane-routing SSE event callback ────────────────────
  //
  // Forwards output_pane / source_pane / source_highlight events from the BFF
  // stream to the onPaneEventProp callback provided by ChatPanel.tsx.
  // ChatPanel receives it from the host AI session context so OutputPanel and SourcePanel
  // can subscribe and render the correct widget type from the SSE payload.
  //
  // Uses the same synchronous callback ref pattern as the document stream handler
  // above — events are delivered without React state batching.
  React.useEffect(() => {
    if (!onPaneEventProp) {
      setOnPaneEvent(null);
      return;
    }

    setOnPaneEvent(event => {
      try {
        onPaneEventProp(event);
      } catch (err) {
        console.error('[SprkChat] Failed to forward pane SSE event:', err);
      }
    });

    return () => {
      setOnPaneEvent(null);
    };
  }, [onPaneEventProp, setOnPaneEvent]);

  // ── chat-routing-redesign-r1 task 117a/117b: register playbook_options callback ──
  //
  // Forwards the SSE `playbook_options` payload (top-N candidates +
  // libraryModalCta + sessionAttachmentIds) to the host (typically
  // ConversationPane). Synchronous callback-ref pattern — mirrors the
  // setOnPaneEvent useEffect above. The host appends a structured chat message
  // (responseType='playbook_options') so the candidates render as inline link
  // buttons within the SprkChat thread (FR-50 + FR-51).
  //
  // ADR-015: SprkChat MUST NOT log the payload here. The wrapper only forwards.
  React.useEffect(() => {
    if (!onPlaybookOptionsProp) {
      setOnPlaybookOptions(null);
      return;
    }

    setOnPlaybookOptions(payload => {
      try {
        onPlaybookOptionsProp(payload);
      } catch (err) {
        // Per ADR-015: do NOT include the payload in the log line — only the error.
        console.error('[SprkChat] Failed to forward playbook_options SSE event:', err);
      }
    });

    return () => {
      setOnPlaybookOptions(null);
    };
  }, [onPlaybookOptionsProp, setOnPlaybookOptions]);

  // ── FR-P2-03 task 032: register elicitation_modal callback ────────────────
  //
  // Forwards the SSE `elicitation_modal` payload (capture_mode: modal wizard
  // escape) to the host. The host opens its wizard for the missing declared
  // fields and completes via dispatchConsumer(bindingId, { slots }) — the
  // server resolves the pending elicitation gate at the dispatch seam.
  // Synchronous callback-ref pattern — mirrors setOnPlaybookOptions.
  React.useEffect(() => {
    if (!onElicitationModalProp) {
      setOnElicitationModal(null);
      return;
    }

    setOnElicitationModal(payload => {
      try {
        onElicitationModalProp(payload);
      } catch (err) {
        console.error('[SprkChat] Failed to forward elicitation_modal SSE event:', err);
      }
    });

    return () => {
      setOnElicitationModal(null);
    };
  }, [onElicitationModalProp, setOnElicitationModal]);

  // ── spaarkeai-assistant-enhancements-r1 P0(b): register surface_launch callback ──
  //
  // Forwards the SSE `surface_launch` payload (TEXT/agent-path create-flow launch)
  // to the host. The host opens the pre-seeded create surface via the shared
  // `launchSurface({ consumerType, draftValues, resolvedLookups, bffBaseUrl })` —
  // the SAME registry the chip/Click path uses. Synchronous callback-ref pattern —
  // mirrors setOnElicitationModal.
  React.useEffect(() => {
    if (!onSurfaceLaunchProp) {
      setOnSurfaceLaunch(null);
      return;
    }

    setOnSurfaceLaunch(payload => {
      try {
        onSurfaceLaunchProp(payload);
      } catch (err) {
        console.error('[SprkChat] Failed to forward surface_launch SSE event:', err);
      }
    });

    return () => {
      setOnSurfaceLaunch(null);
    };
  }, [onSurfaceLaunchProp, setOnSurfaceLaunch]);

  // R6 Pillar 6c / task 095 — wire `onContextEvent` prop into the SSE pipeline.
  // Synchronous callback-ref pattern — mirrors the setOnPlaybookOptions useEffect
  // above. The host (typically ConversationPane) forwards each context_event
  // payload to the `context` PaneEventBus channel so ExecutionTraceWidget can
  // render in real time.
  //
  // ADR-015: SprkChat MUST NOT log the payload here. Wrapper-only forwarding.
  React.useEffect(() => {
    if (!onContextEventProp) {
      setOnContextEvent(null);
      return;
    }

    setOnContextEvent((data: IChatSseEventData) => {
      try {
        onContextEventProp(data);
      } catch (err) {
        // Per ADR-015: do NOT include the payload — only the error.
        console.error('[SprkChat] Failed to forward context_event SSE:', err);
      }
    });

    return () => {
      setOnContextEvent(null);
    };
  }, [onContextEventProp, setOnContextEvent]);

  // Auto-scroll to bottom on new messages.
  // transcriptFooterSlot is a dependency (G-P2 finding 1): consumer chips arrive
  // AFTER the assistant message finalizes (chips SSE event → host state change), so
  // the scroll must re-anchor when the slot's node changes for the chips to land
  // visible. Hosts memoize the slot node so unrelated re-renders don't retrigger.
  React.useEffect(() => {
    const container = messageListRef.current;
    if (!container) return;
    // spaarkeai-assistant-enhancements-r4 040 UAT (2026-08-18): COLLAPSE the
    // pin-to-top trailing spacer once real content fills the viewport. The spacer
    // is sized to the viewport height on send (below) so a short just-sent turn
    // can reach the top; but it never shrank back, leaving a large dead region
    // after the transcript footer (Click-path chips + the "Refresh suggestions"
    // affordance) that clipped the last footer row at the fold in a long
    // conversation (the handoff's dead-whitespace hypothesis 2). Once the content
    // EXCLUDING the spacer already exceeds the viewport, the pin-to-top scroll
    // room is unnecessary — clear it so the footer sits directly beneath the
    // transcript with no dead space. Short responses (content < viewport) keep
    // the spacer, preserving the pin-to-top behavior.
    const spacer = trailingSpacerRef.current;
    if (spacer && spacer.offsetHeight > 0 && container.scrollHeight - spacer.offsetHeight >= container.clientHeight) {
      spacer.style.minHeight = '0px';
    }
    // P1-4: only re-anchor when the user is pinned to the bottom (Copilot-style).
    // If they've scrolled up to read history, don't fight them.
    if (isPinnedToBottomRef.current) {
      container.scrollTop = container.scrollHeight;
    }
  }, [messages, streamedContent, transcriptFooterSlot]);

  // FIX 1 (Phase 0, spaarkeai-assistant-enhancements-r2): pin the just-sent user
  // message to the TOP of the scroll container. Runs after `messages` re-renders
  // with the new user + placeholder-assistant turn (handleSend arms
  // `pendingPinToTopRef` synchronously). Sizes the trailing spacer to the
  // container's current viewport height first so the scroll has somewhere to
  // go even before the assistant response has streamed any content.
  React.useEffect(() => {
    if (!pendingPinToTopRef.current) return;
    const container = messageListRef.current;
    // An injected turn anchors on itself; a typed turn anchors on the user message just sent.
    const target = pinTargetIsLastMessageRef.current ? lastMessageElRef.current : lastUserMessageElRef.current;
    if (!container || !target) return;
    pendingPinToTopRef.current = false;
    pinTargetIsLastMessageRef.current = false;
    if (trailingSpacerRef.current) {
      trailingSpacerRef.current.style.minHeight = `${container.clientHeight}px`;
    }
    container.scrollTop = target.offsetTop;
  }, [messages]);

  // R6 task 097b / TIER-C — fire onMessagesChange whenever the messages array
  // changes so hosts (ConversationPane / future "summarize conversation"
  // affordances) can maintain a read-only ref of the current conversation.
  // ADR-015: snapshot is the same content already rendered to the chat surface;
  // host must apply its own ADR-015 boundary if logging.
  React.useEffect(() => {
    if (onMessagesChange) {
      onMessagesChange(messages);
    }
  }, [messages, onMessagesChange]);

  // spaarkeai-compose-r2 task 072 (FR-35 Doc Q&A stretch) — fire onCitations
  // whenever the SSE `citations` event populates a non-empty set (the SAME
  // `streamCitations` state already attached to the last assistant message's
  // render props above). Never fires on an empty array — an uncited answer
  // must not trigger any downstream "grounded answer" reaction (ADR-039).
  React.useEffect(() => {
    if (onCitations && streamCitations.length > 0) {
      onCitations(streamCitations);
    }
  }, [streamCitations, onCitations]);

  // Send a message and start streaming the response
  const handleSend = React.useCallback(
    async (messageText: string) => {
      // Plan execution and editor refine also write into the last message; a send during
      // either would interleave two replies in one bubble.
      if (!session || isReplyBusy) {
        return;
      }

      // R5 task 020 / D2-11: synchronous pre-send hook. The host MAY use this
      // to inject a deterministic interjection (e.g. R5 FR-03 multi-file
      // combined-summary interjection) via `injectLocalMessage` BEFORE the
      // user's message is appended below. Per the prop docstring this hook is
      // INFORMATIONAL — it cannot abort the send.
      if (onBeforeSendMessage) {
        try {
          onBeforeSendMessage(messageText);
        } catch {
          // Host failures must not break the send lifecycle.
        }
      }

      // Clear follow-up suggestions from previous response
      clearSuggestions();

      // Add user message
      const userMessage: IChatMessage = {
        role: 'User',
        content: messageText,
        timestamp: new Date().toISOString(),
      };
      addMessage(userMessage);

      // FIX 1: pin the new user message to the top of the viewport instead of
      // following to the bottom. Turning off the bottom-pin guard here also
      // means the streaming-token auto-scroll effect above won't yank the
      // viewport back down while the user reads the response from the top.
      isPinnedToBottomRef.current = false;
      pendingPinToTopRef.current = true;

      // Start SSE stream — useSseStream re-acquires a fresh token via getAccessToken()
      // at stream-open time (Auth v2 D-AUTH-7), so no token snapshot lives in this closure.
      //
      // FR-07 (task 026): include in-memory attachments (chips with status 'ready')
      // in the outbound payload when present. Field name + casing match the agreed
      // BFF DTO from spike 001 / task 050 (camelCase: attachments[], filename,
      // contentType, textContent). The field is omitted entirely when no ready
      // chips exist so the request body shape stays minimal for the common path.
      // NFR-04 caps (≤5 files, ≤10 MB each, allowed MIME) are enforced by the
      // hook (task 024) — this site does not re-validate.
      const baseUrl = apiBaseUrl.replace(/\/+$/, '');
      const body: Record<string, unknown> = { message: messageText, documentId };
      if (chatAttachments.length > 0) {
        body.attachments = chatAttachments.map(a => ({
          filename: a.filename,
          contentType: a.contentType,
          textContent: a.textContent,
        }));
      }

      // R6 Pillar 8 (task 080+) outbound-body decoration. Hosts wire CommandRouter
      // + HardSlashExecutor + SoftSlashRouter + ReferenceResolver via this single
      // seam. Returns null → cancel send (hard slash dispatched client-side).
      // Throwing/rejecting → fall back to base body; send proceeds.
      let finalBody: Record<string, unknown> = body;
      if (onDecorateOutboundBody) {
        try {
          const decorated = await onDecorateOutboundBody(body);
          if (decorated === null) {
            // Host cancelled the send (e.g. `/clear`, `/help`) and answers the turn itself
            // (an injected message) — no assistant placeholder was added for it.
            return;
          }
          if (decorated !== undefined) {
            finalBody = decorated;
          }
        } catch {
          // Host failures must not break the send lifecycle.
        }
      }

      // Add the placeholder the stream writes into only now that the send is going ahead, so a
      // host-cancelled turn leaves no empty bubble and its injected answer follows the user's message.
      const assistantMessage: IChatMessage = {
        role: 'Assistant',
        content: '',
        timestamp: new Date().toISOString(),
      };
      addMessage(assistantMessage);
      isStreamingRef.current = true;

      startStream(`${baseUrl}/api/ai/chat/sessions/${session.sessionId}/messages`, finalBody, getAccessToken);
    },
    [
      session,
      isReplyBusy,
      addMessage,
      startStream,
      clearSuggestions,
      apiBaseUrl,
      documentId,
      getAccessToken,
      chatAttachments,
      onBeforeSendMessage,
      onDecorateOutboundBody,
    ]
  );

  // Handle predefined prompt selection
  const handlePromptSelect = React.useCallback(
    (prompt: string) => {
      handleSend(prompt);
    },
    [handleSend]
  );

  // Handle follow-up suggestion selection (spaarkeai-assistant-enhancements-r4
  // task 021b — typed two-kind suggestions; design delta §5/§9a). Route by the
  // item's STRUCTURAL `kind` (never a keyword heuristic on the label):
  //   - capability → dispatch the carried `targetBindingId` via the host's Click
  //     path (`onSuggestionCapabilitySelect` → dispatchConsumer). SprkChat never
  //     calls dispatchConsumer itself (ADR-012 context-agnostic).
  //   - question   → send `label` as a new user message (re-enter the grounded
  //     loop; safe by construction — ADR-039 grounded outcomes).
  //   - action     → the deterministic missing-context shortcut keyed off
  //     `actionId` ∈ {upload, search, select} (the legacy "[action:*]" chips,
  //     now carried structurally instead of parsed from a string prefix).
  const handleSuggestionSelect = React.useCallback(
    (item: ISprkChatFollowup) => {
      if (item.kind === 'capability') {
        // Only dispatch a real Binding id — the parser guarantees a capability
        // item carries a non-null targetBindingId, but guard defensively so a
        // malformed item is inert rather than a dead-end.
        if (item.targetBindingId) {
          onSuggestionCapabilitySelect?.(item.targetBindingId);
        }
        return;
      }
      if (item.kind === 'action') {
        if (item.actionId === 'upload') {
          // Programmatically open the OS file picker — the hidden <input type="file">
          // onChange callback will receive the selected file and reuse the upload flow.
          fileInputRef.current?.click();
          return;
        }
        if (item.actionId === 'search') {
          handleSend('Browse and search my documents');
          return;
        }
        if (item.actionId === 'select') {
          handleSend('Help me select a matter to work with');
          return;
        }
        // Unknown actionId — inert (no dead-end).
        return;
      }
      // question → send the label as a new user message.
      handleSend(item.label);
    },
    [handleSend, onSuggestionCapabilitySelect]
  );

  // Handle file selected via the hidden file input triggered by "[action:upload]" chip.
  // Shows the upload overlay (isDragging=true) so SprkChatUploadZone renders and
  // immediately receives the file, reusing the drag-and-drop upload path.
  const handleFileInputChange = React.useCallback((e: React.ChangeEvent<HTMLInputElement>) => {
    const file = e.target.files?.[0];
    if (!file) return;
    // Reset input so the same file can be selected again if needed.
    e.target.value = '';
    // Store the file in state — SprkChatUploadZone will receive it via the
    // initialFile prop and begin uploading immediately on mount.
    setActionUploadFile(file);
    setIsDragging(true);
  }, []);

  // ── FR-07 + FR-09 (task 025): + Attach button handlers ───────────────────
  // Opens a native file picker (multi-select, MIME-filtered) and forwards the
  // resulting FileList to the useChatFileAttachment hook. Validation (count,
  // size, MIME, PDF page-cap) and client-side extraction (PDF / DOCX / text)
  // all happen inside the hook.
  const handleAttachButtonClick = React.useCallback(() => {
    attachmentInputRef.current?.click();
  }, []);

  const handleAttachInputChange = React.useCallback(
    (e: React.ChangeEvent<HTMLInputElement>) => {
      const list = e.target.files;
      if (!list || list.length === 0) {
        return;
      }
      // Snapshot to File[] BEFORE clearing — `input.files` is a live FileList
      // and `input.value = ''` empties it. Without this, `addAttachmentFiles`
      // receives a zero-length list.
      const fileSnapshot: File[] = Array.from(list);
      // Reset input so re-picking the same file works.
      e.target.value = '';
      // Fire-and-forget; the hook updates `files` optimistically and patches
      // status as extraction resolves. We intentionally do not await here so
      // the UI thread stays responsive.
      void addAttachmentFiles(fileSnapshot);
    },
    [addAttachmentFiles]
  );

  // FR-09: opens the slash command menu from the strip-mounted [Prompt] button.
  // Delegates to SprkChatInput's imperative handle so the wiring stays in one
  // place.
  const handlePromptMenuButtonClick = React.useCallback(() => {
    inputHandleRef.current?.triggerSlashMode();
  }, []);

  // ── Plan Preview callbacks (Phase 2F) ──────────────────────────────────────

  // Auth v2: extractTenantIdFromToken is gone — JSON calls go through
  // `authenticatedFetch` (which sets X-Tenant-Id internally), and SSE/XHR streams
  // re-derive `tid` from the fresh token after `getAccessToken()` resolves.

  /**
   * Called when the user clicks Proceed on a PlanPreviewCard.
   *
   * Phase 2F (task 072): Calls POST /api/ai/chat/sessions/{sessionId}/plan/approve and
   * processes the SSE stream to update plan step statuses in real time.
   *
   * Protocol:
   *   1. POST to /plan/approve with { planId } from the last plan_preview event.
   *   2. Stream SSE events:
   *        plan_step_start       → update step status to 'running' on the plan card
   *        token                 → show streaming content (appended to a temporary message)
   *        plan_step_complete    → update step status to 'completed' or 'failed'
   *        done / error          → finalize
   *   3. 409 Conflict → plan already approved (double-click); log and ignore.
   *   4. 404 Not Found → plan expired; show informational message.
   *
   * @param messageIndex - Index of the PlanPreviewCard message in the messages array.
   *   Used to update its step statuses via updateMessageMetadataAt.
   */
  const handlePlanProceed = React.useCallback(
    (messageIndex: number) => {
      if (!session || !pendingPlanId || isReplyBusy) {
        console.warn(
          '[SprkChat] handlePlanProceed: cannot proceed — session:',
          !!session,
          ', pendingPlanId:',
          pendingPlanId,
          ', isPlanApproving:',
          isPlanApproving
        );
        return;
      }

      // Cancel any existing plan approval stream
      if (planApproveAbortRef.current) {
        planApproveAbortRef.current.abort();
      }

      const controller = new AbortController();
      planApproveAbortRef.current = controller;
      setIsPlanApproving(true);

      // Diagnostic: log plan approval context
      console.log(
        '[SprkChat] handlePlanProceed: approving plan —',
        'planId:',
        pendingPlanId,
        ', pendingPlanData:',
        JSON.stringify(pendingPlanData),
        ', sessionId:',
        session.sessionId
      );

      const planIdToApprove = pendingPlanId;
      const baseUrl = apiBaseUrl.replace(/\/+$/, '');
      const approveUrl = `${baseUrl}/api/ai/chat/sessions/${session.sessionId}/plan/approve`;

      // Add an assistant message placeholder to receive step execution output
      const executionMessage: IChatMessage = {
        role: 'Assistant',
        content: '',
        timestamp: new Date().toISOString(),
      };
      addMessage(executionMessage);

      const runApprovalStream = async () => {
        let accumulated = '';
        try {
          // task 045 (FR-P3-06, NFR-08): the canonical readSseStream owns the
          // fetch + reader + buffer machinery (fresh token per open, X-Tenant-Id
          // derivation, remainder-buffer delivery). Per-event handling preserved
          // verbatim; HTTP-status branches preserved via SseHttpError below.
          await readSseStream({
            url: approveUrl,
            body: { planId: planIdToApprove },
            getAccessToken,
            signal: controller.signal,
            mapHttpError: async response => new SseHttpError(response.status, await response.text().catch(() => '')),
            onLine: (line: string) => {
              const event = parseSseEvent(line);
              if (!event) return;

              if (event.type === 'plan_step_start' && event.data?.stepId) {
                // Update the plan preview card to show this step as running.
                // Uses function updater to avoid stale closure on `messages`.
                const stepId = event.data.stepId;
                updateMessageMetadataAt(messageIndex, current => ({
                  ...current,
                  responseType: 'plan_preview',
                  plan:
                    current?.plan?.map(s => (s.id === stepId ? { ...s, status: 'running' as const } : s)) ??
                    current?.plan,
                }));
              } else if (event.type === 'token' && event.content) {
                accumulated += event.content;
                updateLastMessage(accumulated);
              } else if (event.type === 'plan_step_complete' && event.data?.stepId) {
                const stepId = event.data.stepId;
                const stepStatus = event.data.status === 'failed' ? 'failed' : 'completed';
                const stepResult = event.data.result ?? undefined;
                // Update the plan step status on the plan preview card.
                // Uses function updater to avoid stale closure on `messages`.
                updateMessageMetadataAt(messageIndex, current => ({
                  ...current,
                  responseType: 'plan_preview',
                  plan:
                    current?.plan?.map(s =>
                      s.id === stepId ? { ...s, status: stepStatus as 'completed' | 'failed', result: stepResult } : s
                    ) ?? current?.plan,
                }));
              } else if (event.type === 'done') {
                if (accumulated.length === 0) {
                  updateLastMessage('Plan executed successfully.');
                }
                console.debug('[SprkChat] Plan approval stream complete — planId:', planIdToApprove);
              } else if (event.type === 'error') {
                // Mark all non-completed steps as 'failed' (ErrorCircle icon)
                updateMessageMetadataAt(messageIndex, current => ({
                  ...current,
                  responseType: 'plan_preview',
                  plan:
                    current?.plan?.map(s => (s.status === 'completed' ? s : { ...s, status: 'failed' as const })) ??
                    current?.plan,
                }));
                updateLastMessage(`Plan execution error: ${event.content ?? 'Unknown error'}`);
              }
            },
          });
        } catch (err: unknown) {
          if (err instanceof DOMException && err.name === 'AbortError') {
            // Cancelled (component unmount or new plan approval started) — not an error
            return;
          }
          if (err instanceof SseHttpError) {
            // HTTP-status branches (pre-consolidation behavior: message only,
            // no step-failure marking).
            if (err.status === 409) {
              // Double-click or already approved — update message to reflect this
              updateLastMessage('This plan was already approved or has expired. Please send a new message.');
              return;
            }
            if (err.status === 404) {
              updateLastMessage('Plan not found. It may have expired (30-minute limit). Please resend your request.');
              return;
            }
            if (err.status === 429) {
              // Task 254: rate limiting or the stamp's monthly AI usage limit — each with its own message.
              updateLastMessage(describeTooManyRequests(err.bodyText));
              return;
            }
            updateLastMessage(`Plan approval failed (${err.status}): ${err.bodyText}`);
            return;
          }
          if (err instanceof Error && err.message === 'Response body is empty') {
            // readSseStream's empty-body throw — pre-consolidation early return.
            updateLastMessage('Plan approval response body is empty.');
            return;
          }
          const errorMsg = err instanceof Error ? err.message : 'Unknown plan approval error';
          console.error('[SprkChat] Plan approval stream failed:', errorMsg);
          // Mark all non-completed steps as 'failed' on network/stream error
          updateMessageMetadataAt(messageIndex, current => ({
            ...current,
            responseType: 'plan_preview',
            plan:
              current?.plan?.map(s => (s.status === 'completed' ? s : { ...s, status: 'failed' as const })) ??
              current?.plan,
          }));
          updateLastMessage(`Plan approval failed: ${errorMsg}`);
        } finally {
          setIsPlanApproving(false);
          planApproveAbortRef.current = null;
        }
      };

      runApprovalStream();
    },
    [
      session,
      pendingPlanId,
      isPlanApproving,
      isReplyBusy,
      apiBaseUrl,
      getAccessToken,
      addMessage,
      updateLastMessage,
      updateMessageMetadataAt,
    ]
  );

  /**
   * Called when the user clicks Cancel on a PlanPreviewCard.
   * Logs the cancellation; full dismissal logic added in task 072.
   */
  const handlePlanCancel = React.useCallback((_messageIndex: number) => {
    console.log('[SprkChat] Plan preview cancelled by user');
  }, []);

  /**
   * Called when the user submits an edit message from within PlanPreviewCard.
   * Routes the edit as a new user message so the BFF can regenerate the plan.
   */
  const handlePlanEditMessage = React.useCallback(
    (editMessage: string) => {
      handleSend(editMessage);
    },
    [handleSend]
  );

  /**
   * Called when the user clicks Cancel Execution on a PlanPreviewCard during
   * active plan execution. Aborts the SSE stream via AbortController.
   *
   * After abort, marks all non-completed steps as 'failed' so the UI reflects
   * that execution was interrupted.
   *
   * @param messageIndex - Index of the PlanPreviewCard message in the messages array.
   */
  const handleCancelExecution = React.useCallback(
    (messageIndex: number) => {
      console.log('[SprkChat] Plan execution cancelled by user');
      // Abort the plan approval SSE stream
      if (planApproveAbortRef.current) {
        planApproveAbortRef.current.abort();
        planApproveAbortRef.current = null;
      }
      setIsPlanApproving(false);

      // Mark all non-completed steps as 'failed' to reflect cancellation
      updateMessageMetadataAt(messageIndex, current => ({
        ...current,
        responseType: 'plan_preview',
        plan:
          current?.plan?.map(s => (s.status === 'completed' ? s : { ...s, status: 'failed' as const })) ??
          current?.plan,
      }));
    },
    [updateMessageMetadataAt]
  );

  // ── Phase 2D: Insert-to-Editor ─────────────────────────────────────────────

  /**
   * Handle "Insert" button click on an AI response message.
   *
   * Dispatches an `IDocumentInsertEvent` on the `sprk-document-insert`
   * BroadcastChannel so the AnalysisWorkspace Lexical editor can insert the
   * content at the current cursor position (task 051 adds the Lexical handler).
   *
   * ADR-012: MUST NOT call Xrm directly — uses BroadcastChannel as the bridge.
   * ADR-015: MUST NOT include auth tokens in BroadcastChannel messages.
   *
   * Falls back gracefully when BroadcastChannel is unavailable (e.g., unit tests,
   * JSDOM environments) — logs a warning but does not throw.
   *
   * @param content - Plain text content from the AI message to insert.
   */
  const handleInsert = React.useCallback(
    (content: string) => {
      if (!content) {
        return;
      }

      if (typeof BroadcastChannel === 'undefined') {
        console.warn('[SprkChat] BroadcastChannel unavailable — document_insert event not dispatched');
        return;
      }

      try {
        const event: IDocumentInsertEvent = {
          type: 'document_insert',
          content,
          contentType: 'text',
          insertAt: 'cursor',
          timestamp: Date.now(),
        };

        const channel = new BroadcastChannel(DOCUMENT_INSERT_CHANNEL);
        channel.postMessage(event);
        channel.close();

        console.debug('[SprkChat] document_insert dispatched — contentLength:', content.length);
      } catch (err) {
        console.warn('[SprkChat] Failed to dispatch document_insert event:', err);
      }
    },
    [] // no external dependencies — BroadcastChannel is a global; content comes from call site
  );

  // ── FR-14: Save to matter files ─────────────────────────────────────────────

  /**
   * Persist an uploaded document to the matter's SPE container.
   *
   * Calls POST /api/ai/chat/sessions/{sessionId}/documents/{documentId}/persist
   * with the containerId from hostContext. Updates the local persistence state
   * map which SprkChatDocumentStatus reads to show button / spinner / saved link.
   *
   * On success: persistenceState -> 'saved', savedFileUrl from response.
   * On failure: persistenceState -> 'error', button restored for retry.
   *
   * @param docId - The session document ID to persist.
   * @see spec-FR-14 -- Optional SPE persistence
   * @see spec-NFR-06 -- Creates a COPY in SPE, session document remains
   */
  const handleSaveToMatterFiles = React.useCallback(
    async (docId: string) => {
      if (!session || !hostContext?.entityId) {
        console.warn('[SprkChat] handleSaveToMatterFiles: no session or hostContext');
        return;
      }

      // Set saving state
      setDocumentPersistenceState(prev => {
        const next = new Map(prev);
        next.set(docId, { state: 'saving' });
        return next;
      });

      try {
        const normalizedBase = apiBaseUrl.replace(/\/+$/, '');
        const persistUrl = `${normalizedBase}/api/ai/chat/sessions/${session.sessionId}/documents/${encodeURIComponent(docId)}/persist`;

        // Auth v2 (D-AUTH-1): authenticatedFetch attaches fresh Bearer + X-Tenant-Id
        const response = await authenticatedFetch(persistUrl, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            containerId: hostContext.entityId,
          }),
        });

        // Parse response -- BFF returns SpeFilePersistResponse: { speFileId, filename, url, sizeBytes, uploadedAt }
        const result = (await response.json()) as {
          speFileId: string;
          filename: string;
          url: string;
          sizeBytes: number;
        };

        // Update persistence state to saved
        setDocumentPersistenceState(prev => {
          const next = new Map(prev);
          next.set(docId, { state: 'saved', savedFileUrl: result.url });
          return next;
        });

        console.debug('[SprkChat] Document persisted to SPE -- docId:', docId, ', url:', result.url);
      } catch (err: unknown) {
        const errorMsg = err instanceof Error ? err.message : 'Unknown error';
        console.error('[SprkChat] Save to matter files failed:', errorMsg);

        // Restore to idle (error state) so the user can retry
        setDocumentPersistenceState(prev => {
          const next = new Map(prev);
          next.set(docId, { state: 'error' });
          return next;
        });
      }
    },
    [session, hostContext, apiBaseUrl, authenticatedFetch]
  );

  /**
   * Derive whether the host context has a containerId for SPE persistence.
   * Used to conditionally show the "Save to matter files" button on
   * document_status messages (FR-14: hide when containerId is absent).
   */
  const hasContainerId = !!hostContext?.entityId;

  // ── FR-13: Drag-and-drop event handlers for document upload ──────────────

  const handleRootDragEnter = React.useCallback((e: React.DragEvent<HTMLDivElement>) => {
    e.preventDefault();
    dragCounterRef.current += 1;
    if (dragCounterRef.current === 1) {
      setIsDragging(true);
    }
  }, []);

  const handleRootDragOver = React.useCallback((e: React.DragEvent<HTMLDivElement>) => {
    e.preventDefault();
  }, []);

  const handleRootDragLeave = React.useCallback((e: React.DragEvent<HTMLDivElement>) => {
    e.preventDefault();
    dragCounterRef.current -= 1;
    if (dragCounterRef.current <= 0) {
      dragCounterRef.current = 0;
      setIsDragging(false);
    }
  }, []);

  const handleRootDrop = React.useCallback((e: React.DragEvent<HTMLDivElement>) => {
    e.preventDefault();
    dragCounterRef.current = 0;
    // Don't dismiss isDragging here — let SprkChatUploadZone handle the drop
    // and control the phase transition (success/error auto-dismiss overlay).
  }, []);

  /**
   * Handle successful document upload from SprkChatUploadZone.
   *
   * The BFF returns the document synchronously (status: "ready") after Document
   * Intelligence extraction. This handler:
   * 1. Inserts a document_status system message into chat (shows "Document added to context")
   * 2. Dismisses the upload overlay after a brief delay
   *
   * The document content is already stored in session-scoped Redis by the BFF;
   * the AI can now reference it in subsequent messages.
   *
   * @see spec-FR-13 -- Document upload via drag-and-drop
   * @see ChatDocumentEndpoints.cs -- BFF returns 202 with status: "ready"
   */
  const handleUploadComplete = React.useCallback(
    (doc: UploadedDocument) => {
      // Map BFF response status to document processing status
      const processingStatus = doc.status === 'ready' ? ('complete' as const) : ('processing' as const);

      // Build the document status metadata
      const docStatus: IDocumentStatusMessage = {
        documentId: doc.documentId,
        fileName: doc.fileName,
        status: processingStatus,
        pageCount: doc.pageCount,
        startedAt: Date.now(),
        persistenceState: 'idle',
      };

      // Create a system message carrying the document status
      const statusMessage: IDocumentStatusChatMessage = {
        role: 'System',
        content: '',
        timestamp: new Date().toISOString(),
        metadata: {
          responseType: 'document_status',
        },
        documentStatus: docStatus,
      };

      // Drag-drop is not gated on streaming — keep a streaming reply in the last position.
      appendMessage(statusMessage);

      // Dismiss the upload overlay after a short delay so the user sees the success state
      setTimeout(() => {
        setIsDragging(false);
        setActionUploadFile(null);
      }, 1200);

      console.debug(
        '[SprkChat] Document uploaded and added to context:',
        'docId:',
        doc.documentId,
        ', fileName:',
        doc.fileName,
        ', status:',
        doc.status
      );
    },
    [appendMessage]
  );

  /**
   * Handle document upload error from SprkChatUploadZone.
   * Shows an error toast via the Fluent v9 Toaster (ADR-021).
   */
  const handleUploadError = React.useCallback(
    (errorMsg: string) => {
      dispatchToast(
        React.createElement(
          Toast,
          null,
          React.createElement(ToastTitle, null, 'Upload Failed'),
          React.createElement(ToastBody, null, errorMsg)
        ),
        { intent: 'error', timeout: 8000 }
      );

      // Dismiss the upload overlay after showing the error briefly
      setTimeout(() => {
        setIsDragging(false);
        setActionUploadFile(null);
      }, 2000);
    },
    [dispatchToast]
  );

  // Handle context changes — clear cross-pane selection when document/record changes
  const handleDocumentChange = React.useCallback(
    (newDocId: string) => {
      clearCrossPaneSelection();
      switchContext(newDocId || undefined, playbookId);
    },
    [switchContext, playbookId, clearCrossPaneSelection]
  );

  const handlePlaybookChange = React.useCallback(
    (newPlaybookId: string) => {
      switchContext(documentId, newPlaybookId);
      if (onPlaybookChange) {
        onPlaybookChange(newPlaybookId);
      }
    },
    [switchContext, documentId, onPlaybookChange]
  );

  // Handle additional documents change with debounce (300ms)
  const handleAdditionalDocumentsChange = React.useCallback(
    (newIds: string[]) => {
      setAdditionalDocumentIds(newIds);

      // Debounce the API call to avoid rapid-fire PATCH requests
      if (additionalDocsDebounceRef.current) {
        clearTimeout(additionalDocsDebounceRef.current);
      }
      additionalDocsDebounceRef.current = setTimeout(() => {
        switchContext(documentId, playbookId, hostContext, newIds);
      }, 300);
    },
    [switchContext, documentId, playbookId, hostContext]
  );

  // Clean up debounce timer, editor refine, and plan approval abort controllers on unmount
  React.useEffect(() => {
    return () => {
      if (additionalDocsDebounceRef.current) {
        clearTimeout(additionalDocsDebounceRef.current);
      }
      if (editorRefineAbortRef.current) {
        editorRefineAbortRef.current.abort();
      }
      if (planApproveAbortRef.current) {
        planApproveAbortRef.current.abort();
      }
    };
  }, []);

  /**
   * Handle editor-sourced refine requests by streaming SSE response through the bridge.
   *
   * When the selection comes from the Analysis Workspace editor (source="editor"),
   * the revised text is routed through SprkChatBridge as document_stream_* events
   * so the Analysis Workspace can handle it via its diff review or streaming pipeline.
   *
   * The operationType is set to "diff" for selection-revision operations, which causes
   * the Analysis Workspace's useDiffReview hook to buffer tokens and show the
   * DiffReviewPanel for user review (Accept/Reject/Edit).
   */
  const handleEditorRefine = React.useCallback(
    (selectedText: string, instruction: string) => {
      if (!session || !bridge || isReplyBusy) {
        return;
      }

      // Cancel any existing editor refine
      if (editorRefineAbortRef.current) {
        editorRefineAbortRef.current.abort();
      }

      // Add a brief user message in the chat for awareness
      const refineMessage: IChatMessage = {
        role: 'User',
        content: `Refining editor selection: "${selectedText.substring(0, 100)}${selectedText.length > 100 ? '\u2026' : ''}"\n\nInstruction: ${instruction}`,
        timestamp: new Date().toISOString(),
      };
      addMessage(refineMessage);

      // Add a placeholder assistant message that will show status
      const statusMessage: IChatMessage = {
        role: 'Assistant',
        content: 'Generating revision\u2026',
        timestamp: new Date().toISOString(),
      };
      addMessage(statusMessage);

      setIsEditorRefining(true);
      setEditorRefineError(null);

      const controller = new AbortController();
      editorRefineAbortRef.current = controller;

      const operationId = `refine-${Date.now()}-${Math.random().toString(36).substring(2, 8)}`;
      let tokenIndex = 0;
      // The editor's diff review stays in its streaming state until it gets document_stream_end,
      // so emit it exactly once on every exit path — including a stream that closes without `done`.
      // An `error` after `done` therefore no longer re-ends the operation as cancelled; the server
      // ends a refine stream with exactly one of the two.
      let endEmitted = false;
      const emitEnd = (cancelled: boolean) => {
        if (endEmitted) return;
        endEmitted = true;
        bridge.emit('document_stream_end', { operationId, cancelled, totalTokens: tokenIndex });
      };

      const runRefineStream = async () => {
        try {
          // Emit document_stream_start through the bridge with operationType "diff"
          // so the Analysis Workspace's useDiffReview hook captures and buffers tokens.
          bridge.emit('document_stream_start', {
            operationId,
            targetPosition: 'selection',
            operationType: 'diff',
          });

          // task 045 (FR-P3-06, NFR-08): the canonical readSseStream owns the
          // fetch + reader + buffer machinery (Auth v2 fresh token per open +
          // X-Tenant-Id derivation). Per-event handling preserved verbatim.
          const baseUrl = apiBaseUrl.replace(/\/+$/, '');
          const refineUrl = `${baseUrl}/api/ai/chat/sessions/${session.sessionId}/refine`;

          await readSseStream({
            url: refineUrl,
            body: {
              selectedText,
              instruction,
              // TRACKED: GitHub #234 - PH-112-A: surroundingContext not yet available
              surroundingContext: null,
            },
            getAccessToken,
            signal: controller.signal,
            // Task 254: a 429 may be the stamp's monthly AI usage limit — requestFailedMessage shows its message.
            mapHttpError: async response =>
              new Error(requestFailedMessage('Refine request', response.status, await response.text())),
            onLine: (line: string) => {
              const event = parseSseEvent(line);
              if (!event) return;

              if (event.type === 'token' && event.content) {
                // Route token through bridge for Analysis Workspace consumption
                bridge.emit('document_stream_token', {
                  operationId,
                  token: event.content,
                  index: tokenIndex++,
                });
              } else if (event.type === 'done') {
                emitEnd(false);
              } else if (event.type === 'error') {
                throw new Error(event.content || 'Refinement stream error');
              }
            },
          });
          emitEnd(false);

          // Update the chat status message
          if (tokenIndex === 0) {
            updateLastMessage('No changes suggested.');
          } else {
            updateLastMessage('Revision sent to editor for review.');
          }

          // Clear cross-pane selection after successful submission
          clearCrossPaneSelection();
        } catch (err: unknown) {
          if (err instanceof DOMException && err.name === 'AbortError') {
            // Cancelled by user, not an error
            emitEnd(true);
            updateLastMessage('Refinement cancelled.');
            return;
          }

          const errorObj = err instanceof Error ? err : new Error('Unknown refine error');
          setEditorRefineError(errorObj);

          // Emit stream end with cancel to clean up Analysis Workspace state
          emitEnd(true);

          // Show error in the chat status message
          updateLastMessage(`Refinement error: ${errorObj.message}`);
        } finally {
          setIsEditorRefining(false);
          editorRefineAbortRef.current = null;
        }
      };

      runRefineStream();
    },
    [session, bridge, isReplyBusy, addMessage, updateLastMessage, apiBaseUrl, getAccessToken, clearCrossPaneSelection]
  );

  /**
   * Handle chat-sourced refine requests (local text selection in chat messages).
   * Uses the standard useSseStream hook to show the refined text as a chat response.
   */
  const handleChatRefine = React.useCallback(
    (selectedText: string, instruction: string) => {
      if (!session || isReplyBusy) {
        return;
      }

      // Add the refinement request as a user message
      const refineMessage: IChatMessage = {
        role: 'User',
        content: `Refine the following text: "${selectedText}"\n\nInstruction: ${instruction}`,
        timestamp: new Date().toISOString(),
      };
      addMessage(refineMessage);

      // Add placeholder for assistant response
      const assistantMessage: IChatMessage = {
        role: 'Assistant',
        content: '',
        timestamp: new Date().toISOString(),
      };
      addMessage(assistantMessage);
      isStreamingRef.current = true;

      // Start SSE stream to refine endpoint — useSseStream re-acquires a fresh
      // token via getAccessToken() at stream-open time (Auth v2 D-AUTH-7).
      const baseUrl = apiBaseUrl.replace(/\/+$/, '');
      startStream(
        `${baseUrl}/api/ai/chat/sessions/${session.sessionId}/refine`,
        { selectedText, instruction },
        getAccessToken
      );
    },
    [session, isReplyBusy, addMessage, startStream, apiBaseUrl, getAccessToken]
  );

  /**
   * Handle highlight-and-refine: routes to either editor-sourced or chat-sourced handler.
   *
   * Task 112: Selection-based revision flow
   * - Editor source (cross-pane): SSE tokens are routed through SprkChatBridge
   *   as document_stream_* events for diff review in the Analysis Workspace.
   * - Chat source (local DOM): SSE tokens are displayed as a chat response.
   */
  const handleRefine = React.useCallback(
    (selectedText: string, instruction: string) => {
      // Determine source from crossPaneSelection state
      const isEditorSource = !!crossPaneSelection && crossPaneSelection.text.length > 0;

      if (isEditorSource && bridge) {
        handleEditorRefine(selectedText, instruction);
      } else {
        handleChatRefine(selectedText, instruction);
      }
    },
    [crossPaneSelection, bridge, handleEditorRefine, handleChatRefine]
  );

  /**
   * Handle QuickActionChip click — send the chip's label as a user message.
   *
   * The chip carries an InlineAiAction whose label is used as the message text,
   * pre-prefixed with "[Quick Action]" so the AI agent can identify it as a
   * structured action request. When the session is not ready or a stream is
   * in progress the click is ignored.
   */
  const handleChipAction = React.useCallback(
    (action: InlineAiAction) => {
      if (!session || isReplyBusy) return;
      handleSend(`[Quick Action: ${action.label}]`);
    },
    [session, isReplyBusy, handleSend]
  );

  // ── Task 031: Subscribe to inline_action BroadcastChannel events ─────
  //
  // When the user selects text in the AnalysisWorkspace editor and clicks an
  // action button in InlineAiToolbar, an InlineActionBroadcastEvent is posted
  // to the 'sprk-inline-action' BroadcastChannel. This effect subscribes to
  // that channel and routes each event into the active SprkChat session as a
  // user message, which triggers the AI to respond (spec-FR-04).
  //
  // Message format: "[{actionLabel}] {selectedText}"
  //   - The bracketed prefix lets the BFF/AI agent identify the intent
  //     (e.g. [Summarize], [Simplify], [Ask]).
  //   - For diff-type actions (Simplify, Expand) the AnalysisWorkspace has
  //     ALREADY opened DiffReviewPanel; SprkChat receives the same event so
  //     the action appears in chat history.
  //
  // Constraints:
  //   - No auth tokens in BroadcastChannel messages (ADR-015)
  //   - No Xrm/PCF dependency in this shared library component (ADR-012)
  //   - BroadcastChannel is cleaned up on unmount (no memory leak)
  //   - If the session is not ready or streaming is in progress the event is
  //     silently dropped (handleSend guards both conditions internally).
  React.useEffect(() => {
    // Guard: BroadcastChannel may not be available in test environments.
    if (typeof BroadcastChannel === 'undefined') {
      return;
    }

    const channel = new BroadcastChannel(INLINE_ACTION_CHANNEL);

    const handleMessage = (event: MessageEvent<InlineActionBroadcastEvent>) => {
      const payload = event.data;

      // Validate event shape — guard against malformed messages from other origins.
      if (
        !payload ||
        payload.type !== 'inline_action' ||
        typeof payload.actionId !== 'string' ||
        typeof payload.selectedText !== 'string' ||
        typeof payload.label !== 'string'
      ) {
        console.warn('[SprkChat] Received malformed inline_action event, ignoring:', payload);
        return;
      }

      // Build a user message that carries the action intent and selected text.
      // Format: "[{Label}] {selectedText}"
      // Example: "[Summarize] The court held that reasonable doubt requires..."
      const messageText = `[${payload.label}] ${payload.selectedText}`;

      // Route to the active chat session. handleSend guards "session not ready"
      // and "streaming in progress" internally (returns early without side-effects).
      handleSend(messageText);

      console.debug(
        `[SprkChat] Inline action received — actionId: "${payload.actionId}", actionType: "${payload.actionType}", textLength: ${payload.selectedText.length}`
      );
    };

    channel.addEventListener('message', handleMessage);

    return () => {
      channel.removeEventListener('message', handleMessage);
      channel.close();
    };
    // handleSend is stable (useCallback on session, isStreaming, addMessage, startStream).
    // Re-subscribe only when handleSend changes (i.e. when the underlying session changes).
  }, [handleSend]);

  // ── task 042c-fr-c4 (FR-C4): one-shot host→send seam ─────────────────────
  //
  // When the host transitions `pendingOutboundMessage` from null → a non-null
  // string, invoke SprkChat's OWN `handleSend` exactly once (the SAME path a
  // composer click takes — so `onBeforeSendMessage` + `onDecorateOutboundBody`
  // still run and the turn is a real SendMessage turn), then ack via
  // `onOutboundConsumed` so the host clears the slot.
  //
  // Guards (mirror injectLocalMessage's one-shot + null-reset idiom):
  //   - `lastOutboundConsumedRef` records the value we last sent so re-renders
  //     with the same armed value never re-fire; the ref resets to null when
  //     the slot returns to null, so re-arming with the SAME string (after a
  //     null) sends again.
  //   - We do NOT consume (set the ref / call handleSend / ack) while there is
  //     no session or a stream is in flight — the slot stays pending and the
  //     effect re-runs when `isStreaming`/`session` change, so a busy component
  //     never drops the request (and a message is never lost by acking before
  //     an actual send). This matches handleSend's own `!session || isStreaming`
  //     early-return guard.
  const lastOutboundConsumedRef = React.useRef<string | null>(null);
  React.useEffect(() => {
    if (!pendingOutboundMessage) {
      lastOutboundConsumedRef.current = null;
      return;
    }
    if (lastOutboundConsumedRef.current === pendingOutboundMessage) return;
    // Wait for a ready, idle component — do NOT consume yet.
    if (!session || isStreaming) return;
    lastOutboundConsumedRef.current = pendingOutboundMessage;
    handleSend(pendingOutboundMessage);
    if (onOutboundConsumed) {
      try {
        onOutboundConsumed();
      } catch {
        // Host callback errors must not break the send lifecycle.
      }
    }
  }, [pendingOutboundMessage, session, isStreaming, handleSend, onOutboundConsumed]);

  // ── FR-05 (spaarkeai-compose-r7 task 061, UC-6): one-shot host→focus seam ─────────────────────────
  //
  // When the host bumps `focusInputSignal` to a NEW value (in response to a cross-pane
  // `conversation.focus_chat_input` PaneEventBus event — dispatched by the Compose editor's
  // Ctrl+Shift+Space hotkey), move keyboard focus into the chat composer via the SprkChatInput
  // `focusInput()` imperative handle. Mirrors the `pendingOutboundMessage` one-shot guard idiom
  // (`lastFocusSignalRef` records the value acted on so re-renders with the same nonce never re-fire).
  // Undefined ⇒ no-op (existing consumers unchanged). No session/stream gate — focusing the input is
  // always safe and is exactly what the user asked for (unlike a send).
  // Seed the ref with the MOUNT-TIME value (not `undefined`): a host that inits the nonce to a number
  // (e.g. ConversationPane's `useState(0)`) passes that value on first commit. Baselining it here means
  // the initial nonce is already-consumed, so only a LATER bump moves focus — otherwise focus would be
  // stolen into the composer on first mount (regression caught in the R7 wrap-up holistic review).
  const lastFocusSignalRef = React.useRef<number | undefined>(focusInputSignal);
  React.useEffect(() => {
    if (focusInputSignal === undefined) return;
    if (lastFocusSignalRef.current === focusInputSignal) return;
    lastFocusSignalRef.current = focusInputSignal;
    inputHandleRef.current?.focusInput();
  }, [focusInputSignal]);

  // Handle playbook chip selection — switches context to the selected playbook
  const handlePlaybookChipClick = React.useCallback(
    (pb: IPlaybookOption) => {
      switchContext(documentId, pb.id, hostContext);
      if (onPlaybookChange) {
        onPlaybookChange(pb.id);
      }
    },
    [switchContext, documentId, hostContext, onPlaybookChange]
  );

  // ── FR-08 (task 025): Word-export handlers removed ───────────────────────
  // The "Open in Word" affordance was removed from the input toolbar per FR-08.
  // No other code paths consumed handleExportWordError / handleExportWordSuccess.

  const displayError = sessionError || streamError || editorRefineError;
  const showPredefinedPrompts = messages.length === 0 && predefinedPrompts.length > 0 && !isSessionLoading;
  const showPlaybookChips = messages.length === 0 && allPlaybooks.length > 1 && !isSessionLoading;

  // FIX 1: index of the most recent User message — the pin-to-top target.
  const lastUserMessageIndex = React.useMemo(() => {
    for (let i = messages.length - 1; i >= 0; i--) {
      if (messages[i].role === 'User') return i;
    }
    return -1;
  }, [messages]);

  return (
    <div
      ref={rootContainerRef}
      className={className ? `${styles.root} ${className}` : styles.root}
      data-testid="sprkchat-root"
      onDragEnter={handleRootDragEnter}
      onDragOver={handleRootDragOver}
      onDragLeave={handleRootDragLeave}
      onDrop={handleRootDrop}
    >
      {/* Context selector bar */}
      {(documents.length > 0 || allPlaybooks.length > 0) && (
        <SprkChatContextSelector
          selectedDocumentId={documentId}
          selectedPlaybookId={playbookId}
          documents={documents}
          playbooks={allPlaybooks}
          onDocumentChange={handleDocumentChange}
          onPlaybookChange={handlePlaybookChange}
          disabled={isStreaming || isEditorRefining}
          additionalDocumentIds={additionalDocumentIds}
          onAdditionalDocumentsChange={handleAdditionalDocumentsChange}
        />
      )}

      {/* Error banner */}
      {displayError && (
        <div className={styles.errorBanner} role="alert" data-testid="chat-error-banner">
          {displayError.message}
        </div>
      )}

      {/* Message list */}
      <div
        className={styles.messageList}
        ref={messageListRef}
        onScroll={handleMessageListScroll}
        role="list"
        aria-label="Chat messages"
        data-testid="chat-message-list"
      >
        {isSessionLoading && messages.length === 0 && (
          <div className={styles.loadingContainer}>
            <Spinner label="Loading chat..." />
          </div>
        )}

        {showPlaybookChips && (
          <div className={styles.playbookChips} data-testid="playbook-chips">
            {allPlaybooks
              .filter(pb => pb.id !== playbookId)
              .map(pb => (
                <Button
                  key={pb.id}
                  appearance="outline"
                  size="small"
                  onClick={() => handlePlaybookChipClick(pb)}
                  disabled={isReplyBusy || !session}
                  title={pb.description || pb.name}
                >
                  {pb.name}
                </Button>
              ))}
          </div>
        )}

        {showPredefinedPrompts && (
          <SprkChatPredefinedPrompts
            prompts={predefinedPrompts}
            onSelect={handlePromptSelect}
            disabled={isReplyBusy || !session}
          />
        )}

        {!isSessionLoading && messages.length === 0 && !showPredefinedPrompts && !hideEmptyState && (
          <div className={styles.emptyState}>
            <Text size={300}>No messages yet</Text>
            <Text size={200}>Send a message to start the conversation</Text>
          </div>
        )}

        {messages.map((msg, index) => {
          // Citations apply to the last assistant message (the one that was just streamed).
          // They are cleared on each new startStream call, so they always correspond
          // to the most recent response.
          const isLastAssistant = index === messages.length - 1 && msg.role === 'Assistant';
          const messageCitations = msg.role === 'Assistant' ? msg.metadata?.citations : undefined;

          // Build plan preview callbacks — only meaningful for plan_preview messages.
          // Capture the index so each plan card targets the correct message position
          // (task 072 will use this index when updating step execution state).
          const isPlanPreview = msg.metadata?.responseType === 'plan_preview';
          const isDocumentStatus = msg.metadata?.responseType === 'document_status';
          // chat-routing-redesign-r1 task 117b — thread onSelectPlaybook +
          // onOpenLibraryModal callbacks down so the inline link buttons in
          // the playbook_options card can dispatch the right actions (FR-50 / 51).
          const isPlaybookOptions = msg.metadata?.responseType === 'playbook_options';
          // spaarke-ai-architecture-redesign-r2 task 062 (FR-A1-06 / FR-B-13) — thread
          // onNextStep down so the outcome_card's next-step chips can dispatch.
          const isOutcomeCard = msg.metadata?.responseType === 'outcome_card';

          // ── FR-14: Merge persistence state into document_status messages ────
          // The persistence state is tracked locally in documentPersistenceState map
          // (not in useChatSession messages) to avoid adding mutation methods.
          // Merge it into the message before passing to SprkChatMessage.
          let effectiveMessage = msg;
          if (isDocumentStatus) {
            const docMsg = msg as IDocumentStatusChatMessage;
            if (docMsg.documentStatus) {
              const persState = documentPersistenceState.get(docMsg.documentStatus.documentId);
              if (persState) {
                effectiveMessage = {
                  ...msg,
                  documentStatus: {
                    ...docMsg.documentStatus,
                    persistenceState: persState.state,
                    savedFileUrl: persState.savedFileUrl,
                  },
                } as IDocumentStatusChatMessage;
              }
            }
          }

          const msgProps: ISprkChatMessageExtendedProps = {
            message: effectiveMessage,
            isStreaming: isStreaming && isLastAssistant,
            citations: messageCitations,
            // Phase 2D: wire Insert button on completed assistant messages.
            // SprkChat dispatches document_insert BroadcastChannel event.
            // Only pass onInsert for assistant messages to prevent button showing on user messages.
            // G-P2 UAT round-1 finding 2 (2026-07-06): prop-gated — only hosts that
            // declare an insert target (enableInsertToEditor, e.g. AnalysisWorkspace's
            // Lexical editor) get the affordance; hosts without one (SpaarkeAi
            // conversation pane) must not render a button that does nothing.
            ...(enableInsertToEditor &&
              msg.role === 'Assistant' && {
                onInsert: handleInsert,
              }),
            // DEF-08 Part B: "Open in Compose" on completed assistant messages — prop-gated the
            // same way as onInsert. Only hosts that provide onOpenInCompose (SpaarkeAi's
            // ConversationPane) render the affordance; others don't.
            ...(onOpenInCompose &&
              msg.role === 'Assistant' && {
                onOpenInCompose,
              }),
            // R4 — "Insert into document": prop-gated the same way. Only hosts that register a live
            // Compose editor on the bridge (SpaarkeAi's ConversationPane) pass onInsertToCompose, so
            // the button renders exclusively on Assistant messages when the insert can land.
            ...(onInsertToCompose &&
              msg.role === 'Assistant' && {
                onInsertToCompose,
              }),
            // FIX #7a — "Open preview" on a persistent "Saved to the DMS" message. Prop-gated the same
            // way; the button renders only on an Assistant message carrying `metadata.savedPreview`.
            ...(onOpenSavedPreview &&
              msg.role === 'Assistant' && {
                onOpenSavedPreview,
              }),
            ...(isPlanPreview && {
              onProceed: () => handlePlanProceed(index),
              onCancel: () => handlePlanCancel(index),
              onEditPlan: handlePlanEditMessage,
              isPlanExecuting: isPlanApproving,
              onCancelExecution: () => handleCancelExecution(index),
            }),
            // FR-14: Wire save-to-matter-files action on document_status messages.
            // Button is only shown when hasContainerId is true (containerId available).
            ...(isDocumentStatus && {
              onSaveToMatterFiles: handleSaveToMatterFiles,
              hasContainerId,
            }),
            // chat-routing-redesign-r1 task 117b — wire link-button click handlers
            // for the playbook_options card. When a host doesn't supply the
            // callbacks, SprkChatMessageRenderer renders the buttons + link
            // disabled (defensive). FR-50 + FR-51.
            ...(isPlaybookOptions && {
              onSelectPlaybook,
              onOpenLibraryModal,
            }),
            // spaarke-ai-architecture-redesign-r2 task 062 — wire the next-step chip
            // click handler for the outcome_card card. When a host doesn't supply
            // onNextStep, SprkChatMessageRenderer/OutcomeCard render the chips
            // disabled (defensive UX, same pattern as playbook_options above).
            ...(isOutcomeCard && {
              onNextStep,
            }),
            // DEF-12: wire the per-message Compose-edit controls when this Assistant message carries
            // composeEdit metadata. `composeEditActive` gates the render to the LIVE pending edit only
            // (matching the host's `activeComposeEditLedgerRef`), so a superseded/accepted edit's old
            // confirmation shows no dead buttons. Handlers are opt-in per host (SpaarkeAi provides them).
            ...(msg.role === 'Assistant' &&
              msg.metadata?.composeEdit && {
                onComposeEditAccept,
                onComposeEditReject,
                onComposeEditTryAnother,
                onComposeEditKeep,
                composeEditActive: msg.metadata.composeEdit.ledgerRef === activeComposeEditLedgerRef,
              }),
          };

          // FIX 1: wrap in a thin ref-bearing div so the just-sent user message
          // can be targeted for the pin-to-top scroll (SprkChatMessage is a
          // plain function component, not ref-forwarding). No visual/layout
          // change — the wrapper is a plain block element inside the existing
          // flex column.
          const isPinTarget = msg.role === 'User' && index === lastUserMessageIndex;
          // UAT round 1 #7: the LAST message (whatever its role) is the anchor for an injected turn.
          const isLastMessage = index === messages.length - 1;
          return (
            <div
              key={`msg-${index}`}
              ref={node => {
                if (isPinTarget) lastUserMessageElRef.current = node;
                if (isLastMessage) lastMessageElRef.current = node;
              }}
            >
              <SprkChatMessage {...msgProps} />
            </div>
          );
        })}

        {/* Typing indicator — visible between typing_start and first token arrival */}
        {isTyping && !streamedContent && <SprkChatTypingIndicator />}

        {/* Host slot — content rendered at the END of the transcript, directly
            beneath the last assistant message and INSIDE the scrollable message
            list (e.g. the Click-path next-step consumer chips — G-P2 UAT round-1
            finding 1, 2026-07-06). Pure layout seam: no styling, no behavior.
            The auto-scroll effect below keys on this node so fresh chips land
            visible at the transcript's bottom edge. */}
        {transcriptFooterSlot}

        {/* Follow-up suggestions shown after the latest assistant response */}
        {suggestions.length > 0 && (
          <SprkChatSuggestions
            suggestions={suggestions}
            onSelect={handleSuggestionSelect}
            visible={!isReplyBusy && suggestions.length > 0}
          />
        )}

        {/* FIX 1 (Phase 0, spaarkeai-assistant-enhancements-r2): trailing spacer.
            Sized (imperatively, in the pin-to-top effect above) to the message
            list's viewport height so a short assistant response still leaves
            enough scroll room for the pinned user message to reach the top of
            the viewport. Zero height until the first send; purely presentational. */}
        {messages.length > 0 && <div ref={trailingSpacerRef} aria-hidden="true" data-testid="chat-trailing-spacer" />}

        {/* Highlight-and-refine floating toolbar (local DOM selection + cross-pane bridge selection) */}
        <SprkChatHighlightRefine
          contentRef={highlightContainerRef}
          onRefine={handleRefine}
          isRefining={isStreaming || isEditorRefining}
          crossPaneSelection={crossPaneSelection}
        />

        {/* FR-13: Document upload overlay — visible when dragging files over the chat area.
            SprkChatUploadZone handles its own drag validation, upload progress, and file drop.
            On success, handleUploadComplete inserts a document_status message into the chat.
            Disabled when no active session exists. */}
        {isDragging && session && (
          <SprkChatUploadZone
            sessionId={session.sessionId}
            apiBaseUrl={apiBaseUrl}
            getAccessToken={getAccessToken}
            onUploadComplete={handleUploadComplete}
            onUploadError={handleUploadError}
            disabled={!session}
            initialFile={actionUploadFile}
          />
        )}
      </div>

      {/* Quick-action chips — shown above input when analysisId context provides inline actions.
           Hidden automatically by QuickActionChips when pane is narrower than 350px (NFR-04).
           Chips only appear when at least one inlineAction is returned by the context mapping
           endpoint. Clicking a chip sends "[Quick Action: {label}]" as a user message. */}
      {quickChipActions.length > 0 && (
        <QuickActionChips
          actions={quickChipActions}
          onChipClick={handleChipAction}
          containerRef={rootContainerRef as React.RefObject<HTMLElement>}
          disabled={isReplyBusy || !session || isSessionLoading}
        />
      )}

      {/* Stop generating button — visible while any reply is being written */}
      {isReplyBusy && (
        <div className={styles.stopGeneratingContainer} data-testid="stop-generating-container">
          <Button
            appearance="subtle"
            size="small"
            icon={React.createElement(StopRegular)}
            onClick={handleStopGenerating}
            data-testid="stop-generating-button"
          >
            Stop generating
          </Button>
        </div>
      )}

      {/* Host slot — content the embedding host renders directly above the
          input zone (e.g. the Click-path next-step consumer chips, G-P1
          round-2 2026-07-06). Pure layout seam: no styling, no behavior. */}
      {aboveInputSlot}

      {/*
        FR-08 + FR-09 (task 025): Input zone restructure.

        Three vertical regions inside a single wrapper:
          1. (conditional) Chip strip — rendered when attachmentFiles.length > 0
             with one chip per attachment (status visual + dismiss).
          2. Controls strip — single horizontal row containing
             [ Prompt menu ▾ ] [ + Attach ], `spacingHorizontalS` between items.
          3. Input box — existing SprkChatInput (with its own internal slash
             button hidden via `hideSlashButton`; the strip-mounted button
             above triggers the slash menu via the imperative handle).

        The previous "Open in Word" export button has been removed entirely
        (FR-08). Consumer survey 2026-05-20 found no external consumer; the
        component file itself was deleted in Track-B batch 3
        (ai-architecture-redesign-r1).

        FR-06: Input remains editable on cold load (handleSend guards `!session`).
      */}
      <div className={styles.inputZone} data-testid="chat-input-zone">
        {/* R5-4 (UAT 2026-07-20): the attached-file pills share ONE wrapping row with the
            controls (paperclip / prompt) instead of taking a separate full-width strip above —
            "this row can be used by the uploaded file(s)". Controls first, then the pills. */}
        {/* UAT 2026-07-21: this strip now holds only the optional Prompt button
            + the attached-file pills. The Attach (paperclip) button MOVED to the
            composer bottom tray (SprkChatInput toolbarLeadingSlot). The strip is
            hidden entirely when it would be empty (no Prompt button, no pills). */}
        {(!hidePromptMenu || attachmentFiles.length > 0) && (
          <div
            className={styles.controlsStrip}
            role="toolbar"
            aria-label="Chat input actions"
            data-testid="chat-input-controls-strip"
          >
            {/* CHAT-6 (UAT 2026-07-19): the slash-command ("Prompt") button is
              suppressible per host — the slash menu is still reachable via `/`. */}
            {!hidePromptMenu && (
              <Button
                appearance="subtle"
                icon={<PromptRegular />}
                onClick={handlePromptMenuButtonClick}
                disabled={isStreaming}
                aria-label="Open slash commands"
                title="Open slash commands (/)"
                data-testid="strip-prompt-menu-button"
              />
            )}

            {attachmentFiles.length > 0 && (
              <span
                className={styles.chipStrip}
                role="list"
                aria-label="Attached files"
                data-testid="attachment-chip-strip"
              >
                {attachmentFiles.map((file, index) => {
                  const isError = file.status === 'error';
                  const chipClassName = isError
                    ? `${styles.attachmentChip} ${styles.attachmentChipError}`
                    : styles.attachmentChip;
                  // UAT 2026-07-21: the leading "ready" checkmark was removed —
                  // a ready pill shows just its filename (the pill's presence IS
                  // the "ready" signal). The in-progress spinner and error warning
                  // remain, since those states are not otherwise conveyed.
                  const statusNode =
                    file.status === 'extracting' ? (
                      <Spinner size="extra-tiny" data-testid={`attachment-chip-status-extracting-${index}`} />
                    ) : file.status === 'error' ? (
                      <WarningRegular
                        aria-label="Extraction failed"
                        data-testid={`attachment-chip-status-error-${index}`}
                      />
                    ) : null;

                  const chipBody = (
                    <div
                      key={file.id}
                      className={chipClassName}
                      role="listitem"
                      data-testid={`attachment-chip-${index}`}
                    >
                      {statusNode !== null && <span className={styles.attachmentChipStatus}>{statusNode}</span>}
                      <span className={styles.attachmentChipFilename} title={file.filename}>
                        {file.filename}
                      </span>
                      <Button
                        appearance="subtle"
                        size="small"
                        icon={<DismissCircle16Filled />}
                        onClick={() => {
                          // R5 task 020 / D2-11: notify host BEFORE local splice so
                          // it can capture the chip metadata for the manifest +
                          // session-files index cleanup cascade. Host failures do
                          // NOT block the local removal — orphaned manifest/index
                          // entries are bounded by the session-end cleanup
                          // HostedService (R5 task 007).
                          if (onAttachmentRemoved) {
                            try {
                              onAttachmentRemoved(file, index);
                            } catch {
                              // Host failures must not block the local chip removal.
                            }
                          }
                          removeAttachmentFile(index);
                        }}
                        aria-label={`Remove ${file.filename}`}
                        title={`Remove ${file.filename}`}
                        className={styles.attachmentChipDismiss}
                        data-testid={`attachment-chip-dismiss-${index}`}
                      />
                    </div>
                  );

                  // For error chips, wrap in a Tooltip exposing the parse error.
                  return isError && file.error ? (
                    <Tooltip key={file.id} content={file.error} relationship="description" withArrow>
                      {chipBody}
                    </Tooltip>
                  ) : (
                    chipBody
                  );
                })}
              </span>
            )}
          </div>
        )}

        {/* Region 3: input box. `hideSlashButton` removes the in-input [/]
            button to avoid duplicating the strip-mounted Prompt button.
            UAT 2026-07-21: the Attach (paperclip) button is passed as the
            composer tray's leading slot so it sits bottom-left, opposite Send. */}
        <SprkChatInput
          ref={inputHandleRef}
          onSend={handleSend}
          toolbarLeadingSlot={
            <Button
              appearance="subtle"
              icon={<AttachRegular />}
              onClick={handleAttachButtonClick}
              disabled={isStreaming || attachmentFiles.length >= 5}
              aria-label="Attach files"
              title="Attach files (text, markdown, PDF, DOCX)"
              data-testid="strip-attach-button"
            />
          }
          // Lock the composer for the WHOLE orchestration, not just the message
          // stream (UAT: a message typed while a file was uploading/classifying was
          // dropped). Busy = message streaming OR assistant typing OR a file still
          // `extracting` OR the host signalling `inputBusy` (its Event-path
          // classify/summarize). Re-enables when all clear.
          disabled={isReplyBusy || isTyping || !!inputBusy || attachmentFiles.some(f => f.status === 'extracting')}
          maxCharCount={maxCharCount}
          placeholder={inputPlaceholder}
          minRows={inputMinRows}
          dynamicSlashCommands={dynamicSlashCommands}
          hideSlashButton
        />
      </div>

      {/* FR-07 + FR-09 (task 025): hidden multi-select file picker.
          Triggered programmatically by the strip-mounted + Attach button. MIME
          accept list mirrors the hook's ALLOWED_MIME_TYPES so the OS picker
          itself filters out unsupported types. */}
      <input
        ref={attachmentInputRef}
        type="file"
        multiple
        accept="text/plain,text/markdown,application/pdf,application/vnd.openxmlformats-officedocument.wordprocessingml.document"
        style={{ display: 'none' }}
        onChange={handleAttachInputChange}
        aria-hidden="true"
        tabIndex={-1}
        data-testid="attachment-file-input"
      />

      {/* Task R2-039 / spaarke-modal-system task 042 (spec FR-13): HITL Action
          Confirmation — re-based onto the shared ConfirmModal preset (Fluent Dialog
          envelope via SprkModal). The hand-rolled position:absolute overlay is
          retired; a11y (focus trap, ESC, aria-modal/alertdialog) now comes from
          Fluent Dialog. `dismiss="alert"` (ConfirmModal's fixed contract) matches
          the overlay's actual behavior: no backdrop-click-cancel was ever wired up,
          and its ESC handling only fired incidentally when focus already sat inside
          the dialog — never a true light-dismiss gesture. */}
      <ConfirmModal
        open={!!pendingAction}
        onClose={handleConfirmModalClose}
        onConfirm={handleConfirmModalConfirm}
        title={pendingAction ? `Confirm Action: ${pendingAction.actionName}` : ''}
        message={pendingAction ? renderActionConfirmationMessage(pendingAction, styles) : ''}
        confirmLabel={isConfirmingAction ? 'Confirming…' : 'Confirm'}
        cancelLabel="Cancel"
        busy={isConfirmingAction}
      />

      {/* Task R2-039: Fluent v9 Toaster for autonomous action success/error feedback (ADR-021) */}
      <Toaster toasterId={toasterId} position="top-end" />

      {/* AIPU-058: Hidden file input for programmatic upload trigger from "[action:upload]" chip.
          Clicking fileInputRef.current.click() opens the OS file picker without drag-and-drop.
          The selected file is stored in actionUploadFile state and passed to SprkChatUploadZone
          as initialFile, which begins uploading immediately on mount. */}
      <input
        ref={fileInputRef}
        type="file"
        accept=".pdf,.docx,.txt,.md"
        style={{ display: 'none' }}
        onChange={handleFileInputChange}
        aria-hidden="true"
        tabIndex={-1}
      />
    </div>
  );
};

export default SprkChat;
