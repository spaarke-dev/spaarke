/**
 * ConversationView.tsx
 *
 * Teams-style chat-bubble presentation of a single thread (task 011,
 * FR-02/03). Consumes the SAME conversation core `<CommunicationTimeline />`
 * uses — `communicationTimelineReducer` + `useThreadPoll` + `buildTimeline`
 * (task 060) — unchanged and unforked (NFR-06); this file is a new VIEW over
 * that state, not a second engine.
 *
 * Bubbles align mine-right / others-left keyed STRICTLY on sender identity
 * (`TimelineMessage.senderSystemUserId`, R3 task 002/FR-18's `SentBy`
 * systemuserid), NEVER on email-string matching (FR-02/FR-18). A message
 * whose sender has no resolvable `systemuserid` (e.g. an external
 * participant, or a legacy row predating task 002) can never resolve as
 * "mine" and always renders left.
 *
 * IN-CONVERSATION COMPOSE (task 013 / FR-06): a Teams-style single chat input
 * sits at the bottom of this view. It sends through the EXISTING send path
 * (`sendTimelineMessage` → `sendCommunication`, ADR-045) on the Spaarke-native Message
 * branch (`communicationType: 'message'`, ADR-046), stamped onto the active
 * `threadId` — NO new send implementation and no 6th send path. The full
 * `<TimelineComposeBox/>` (To/Cc/Bcc/Subject/attachments email composer) does
 * not fit the bubble UX, so the send WIRING is mirrored here as a minimal chat
 * input, not the whole component. On a successful send the view refreshes
 * immediately via the core's `pollNow` (the sender sees their message without
 * waiting for the ~5s tick); the ~5s interval polling is retained, and a
 * manual refresh control also forces a poll.
 *
 * Reads persisted records ONLY — no client-side chat SDK (NFR-04). All
 * network I/O flows through the injected `authenticatedFetch` prop via
 * `communicationTimelineApi.ts` (through the core's `useThreadPoll` for reads
 * and `sendTimelineMessage` for the send); this component never imports
 * `@spaarke/auth` (ADR-028). Fluent UI v9 only — `makeStyles` + `tokens`, dark
 * mode passes through the host `FluentProvider` (ADR-021).
 */
import * as React from 'react';
import {
  Button,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Input,
  Link,
  Menu,
  MenuItem,
  MenuList,
  MenuPopover,
  MenuTrigger,
  Popover,
  PopoverSurface,
  PopoverTrigger,
  Spinner,
  Text,
  Textarea,
  ToggleButton,
  Tooltip,
  makeStyles,
  mergeClasses,
  tokens,
} from '@fluentui/react-components';
import {
  ArrowCircleDownRegular,
  ArrowClockwiseRegular,
  ArrowForwardRegular,
  Attach20Regular,
  ChatRegular,
  DeleteRegular,
  EditRegular,
  MailRegular,
  SearchRegular,
  SendRegular,
} from '@fluentui/react-icons';
import { useThreadPoll } from '../CommunicationTimeline/hooks/useThreadPoll';
import { buildTimeline, type TimelineEntry } from '../CommunicationTimeline/CommunicationTimeline.buildTimeline';
import {
  communicationTimelineReducer,
  initialTimelineState,
} from '../CommunicationTimeline/CommunicationTimeline.reducer';
import type { TimelineMessage } from '../CommunicationTimeline/CommunicationTimeline.types';
import { deactivateMessage, sendTimelineMessage } from '../../services/communicationTimelineApi';
import { privateSendRefusalMessage, SendCommunicationError } from '../../services/communicationApi';
import { renameThread } from '../../services/communicationThreadListApi';
import type { AuthenticatedFetchFn } from '../../services/EntityCreationService';
import { InternalOnlySwitch } from '../EmailComposer/subcomponents/InternalOnlySwitch';
import { AttachmentList } from '../EmailComposer/subcomponents/AttachmentList';
import { ATTACHMENT_MAX_COUNT, ATTACHMENT_MAX_TOTAL_BYTES } from '../EmailComposer/EmailComposer.reducer';
import { DOCUMENT_LOGICAL_NAME, useComposerAttachments } from '../EmailComposer/useComposerAttachments';
import type { IAttachmentItem, IUploadedLocalAttachment } from '../EmailComposer/EmailComposer.types';
import { holdUploads, keepUploads } from '../EmailComposer/uploadDiscard';
import { useFocusReturn } from '../../utils/focusReturn';
import { cleanGuid } from '../../utils/guid';
import { MessageBubble } from './subcomponents/MessageBubble';
import { EmailInFlowBlock } from './subcomponents/EmailInFlowBlock';
import type { ConversationRenderItem, ConversationViewHandle, ConversationViewProps } from './ConversationView.types';
import { thinScrollbarStyle } from '../../theme/scrollbar';
import { daysBetweenLocalMidnight } from '../../utils/dateLocal';

// ---------------------------------------------------------------------------
// Styles (ADR-021 — semantic tokens only, no hardcoded colors)
// ---------------------------------------------------------------------------

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    height: '100%',
    minHeight: 0,
    // Full-width + min-width:0 so the pane's width is driven by its flex parent,
    // NOT by the widest message bubble (R3 UAT 2026-07-22 item 3).
    width: '100%',
    minWidth: 0,
    backgroundColor: tokens.colorNeutralBackground1,
  },
  // Conversation title header (task 025 / FR-12) — only rendered when a `title`
  // is supplied. Semantic tokens only (ADR-021).
  header: {
    display: 'flex',
    alignItems: 'center',
    paddingTop: tokens.spacingVerticalS,
    paddingBottom: tokens.spacingVerticalS,
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
    borderBottomWidth: tokens.strokeWidthThin,
    borderBottomStyle: 'solid',
    borderBottomColor: tokens.colorNeutralStroke2,
    backgroundColor: tokens.colorNeutralBackground1,
  },
  // Plain (record-less) title — non-interactive text. Explicit 20px (round-8.4 item 3b) so the Fluent
  // <Text> default size (14px) doesn't override the header size. Truncates within the flex title group.
  titleText: {
    minWidth: 0,
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
    fontSize: '18px', // round-8.4 UAT item 1 (operator spec: 18px; no exact Fluent token between base400=16 and base500=20)
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1,
  },
  // Record-linked title — a Fluent Link (rendered as a button) that delegates
  // the record open to the host's `onOpenRecord`. Weight/size match the plain
  // title so linking a title doesn't reflow the header.
  titleLink: {
    minWidth: 0,
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
    fontSize: '18px', // round-8.4 UAT item 1 (operator spec: 18px)
    fontWeight: tokens.fontWeightSemibold,
    textAlign: 'left',
  },
  // Round-8.4: header title + inline rename pencil laid out in a row; the pencil reveals on hover/focus.
  titleGroup: {
    display: 'flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalXXS,
    ':hover': {
      '& [data-title-edit]': { opacity: 1 },
    },
  },
  titleEditButton: {
    flexShrink: 0,
    opacity: 0,
    transitionProperty: 'opacity',
    transitionDuration: tokens.durationFaster,
    transitionTimingFunction: tokens.curveEasyEase,
    ':focus-visible': { opacity: 1 },
  },
  titleEditButtonVisible: {
    opacity: 1, // keep the pencil shown while the rename popover is open
  },
  renamePopover: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    minWidth: '260px',
  },
  renameActions: {
    display: 'flex',
    justifyContent: 'flex-end',
    gap: tokens.spacingHorizontalS,
  },
  list: {
    flex: 1,
    minHeight: 0,
    overflowY: 'auto',
    display: 'flex',
    flexDirection: 'column',
    paddingTop: tokens.spacingVerticalS,
    paddingBottom: tokens.spacingVerticalS,
    // Thin modern scrollbar (owner UAT 2026-08-04 item 1 — consistency with the Email
    // widget). The jump-to-latest circle-down button stays as an extra affordance; the
    // bar is now visible+thin instead of suppressed. Semantic tokens (ADR-021).
    // spaarkeai-assistant-enhancements-r2 Phase 0 FIX 2: this was the most complete of
    // several near-duplicate inline copies — hoisted to the shared `thinScrollbarStyle`
    // (theme/scrollbar.ts) so SprkChat and future consumers reuse the SAME definition.
    ...thinScrollbarStyle,
  },
  centerState: {
    flex: 1,
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    minHeight: '120px',
  },
  emptyState: {
    color: tokens.colorNeutralForeground3,
    textAlign: 'center',
  },
  errorCenterState: {
    color: tokens.colorPaletteRedForeground1,
    textAlign: 'center',
  },
  // fm task 056: the narrowing notice of a "Private · you and …" entry.
  aboutBar: {
    display: 'flex',
    alignItems: 'center',
    flexWrap: 'wrap',
    columnGap: tokens.spacingHorizontalS,
    paddingTop: tokens.spacingVerticalXS,
    paddingBottom: tokens.spacingVerticalXS,
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
    color: tokens.colorNeutralForeground2,
    backgroundColor: tokens.colorNeutralBackground2,
  },
  errorBar: {
    paddingTop: tokens.spacingVerticalXS,
    paddingBottom: tokens.spacingVerticalXS,
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
    color: tokens.colorPaletteRedForeground1,
    backgroundColor: tokens.colorPaletteRedBackground1,
  },
  divider: {
    display: 'flex',
    justifyContent: 'center',
    paddingTop: tokens.spacingVerticalS,
    paddingBottom: tokens.spacingVerticalS,
  },
  // Stable DOM anchor wrapping each MessageBubble so `scrollToMessage(id)` can
  // find + flash it (task 023 / FR-05). MessageBubble itself is untouched.
  messageAnchor: {
    display: 'flex',
    flexDirection: 'column',
    borderRadius: tokens.borderRadiusMedium,
    transitionProperty: 'background-color, outline-color',
    transitionDuration: tokens.durationSlow,
    transitionTimingFunction: tokens.curveEasyEase,
    outlineWidth: tokens.strokeWidthThick,
    outlineStyle: 'solid',
    outlineColor: 'transparent',
    // Pointer users: hovering anywhere on the message row reveals its trailing
    // Forward action (task 022 / FR-08). Keyboard reveal is handled by the
    // action row's own `:focus-within` (see `messageActions`).
    ':hover': {
      '& [data-message-actions]': {
        opacity: 1,
      },
    },
  },
  // Transient open→pin highlight — semantic tokens only (ADR-021), adapts to
  // light/dark via the host FluentProvider. Auto-cleared after ~1.5s.
  messageAnchorHighlight: {
    backgroundColor: tokens.colorNeutralBackground3Selected,
    outlineColor: tokens.colorBrandStroke1,
  },
  dividerLabel: {
    color: tokens.colorNeutralForeground3,
    fontWeight: tokens.fontWeightSemibold,
  },
  // Per-message action row inside the anchor wrapper (task 022 / FR-08). Holds
  // the Forward affordance and applies to BOTH the chat bubble and the
  // email-in-flow block (the child swaps; this row + the anchor do not). Kept
  // subtle — the action stays out of the way by default and is revealed on
  // hover/keyboard focus of the message row, but is ALWAYS present in the DOM
  // and keyboard-reachable (NFR-05). Right-aligned so it sits at the trailing
  // edge for both mine-right and others-left messages.
  messageActions: {
    display: 'flex',
    // Round-8 UAT: actions sit on the message's OWN side (near the bubble), not
    // pinned to the far pane edge — see messageActionsOwn / messageActionsOther.
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
    // Unobtrusive by default; the reveal is opacity-only so the button keeps
    // its layout box + focusability (never `display:none`/`visibility:hidden`,
    // which would drop it from the tab order and the accessibility tree).
    opacity: 0,
    transitionProperty: 'opacity',
    transitionDuration: tokens.durationFaster,
    transitionTimingFunction: tokens.curveEasyEase,
    // Keyboard users: revealing when the button itself gains focus keeps it
    // fully operable without a pointer.
    ':focus-within': {
      opacity: 1,
    },
  },
  // Own (right-aligned bubble) → actions hug the right, under the bubble.
  messageActionsOwn: {
    justifyContent: 'flex-end',
  },
  // Others (left-aligned bubble) → actions hug the left, next to the message —
  // NOT floated to the far right of the pane (round-8 UAT feedback).
  messageActionsOther: {
    justifyContent: 'flex-start',
  },
  visuallyHidden: {
    position: 'absolute',
    width: '1px',
    height: '1px',
    padding: 0,
    margin: '-1px',
    overflow: 'hidden',
    clipPath: 'inset(50%)',
    whiteSpace: 'nowrap',
    border: 'none',
  },
});

const useComposeStyles = makeStyles({
  wrapper: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXS,
    paddingTop: tokens.spacingVerticalS,
    paddingBottom: tokens.spacingVerticalS,
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
    borderTopWidth: tokens.strokeWidthThin,
    borderTopStyle: 'solid',
    borderTopColor: tokens.colorNeutralStroke2,
    backgroundColor: tokens.colorNeutralBackground1,
  },
  visibilityRow: {
    display: 'flex',
    alignItems: 'center',
  },
  inputRow: {
    display: 'flex',
    alignItems: 'flex-end',
    gap: tokens.spacingHorizontalS,
  },
  input: {
    flex: 1,
    minWidth: 0,
  },
  feedbackRow: {
    minHeight: '16px',
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: tokens.spacingHorizontalS,
  },
  feedbackText: {
    display: 'flex',
    alignItems: 'center',
    flexGrow: 1,
  },
  sentText: {
    color: tokens.colorNeutralForeground3,
  },
  failedText: {
    color: tokens.colorPaletteRedForeground1,
  },
});

// Chat-area icon toolbar (task 062 / §B7): icon-only Email/Message/Unread
// filters + a search icon that reveals a message text filter. Replaces the
// former Email/Message text ToggleButtons + "All messages" word dropdown. The
// additive filter SEMANTICS are unchanged (see `messagePassesFilters`); only
// the controls became icon-only + a revealed search box. Semantic tokens only
// (ADR-021).
const useFilterStyles = makeStyles({
  // Message toolbar (R3 UAT 2026-07-22 item 4): the tools right-align at the
  // trailing edge with roomier spacing. Refresh (item 7) + Mark-as-read (item
  // 5c) live here now alongside the icon filters.
  bar: {
    display: 'flex',
    // round-8.4 UAT item 2: keep the tools on ONE line — the (shrinkable, ellipsized) title yields space instead of
    // the trailing tools wrapping to a second row.
    flexWrap: 'nowrap',
    alignItems: 'center',
    justifyContent: 'flex-end',
    gap: tokens.spacingHorizontalS,
    paddingTop: tokens.spacingVerticalXS,
    paddingBottom: tokens.spacingVerticalXS,
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
    borderBottomWidth: tokens.strokeWidthThin,
    borderBottomStyle: 'solid',
    borderBottomColor: tokens.colorNeutralStroke2,
    backgroundColor: tokens.colorNeutralBackground1,
  },
  spacer: {
    flex: 1,
    minWidth: 0,
  },
  // Thread name, left-aligned in the tools row (round 7 item 9 / round 8 update 2 / round-8.4 item 3b).
  // `marginInlineEnd: auto` pushes the trailing tools to the right edge; ellipsis
  // keeps a long name from crowding the tools. Typography per operator spec:
  // 20px (fontSizeBase500) · 600 (fontWeightSemibold) · Segoe UI (fontFamilyBase) · #242424
  // (colorNeutralForeground1 in light; semantic token adapts in dark — ADR-021).
  // NOTE: operator wrote "128px" in round-8.4 UAT — interpreted as a typo; 20px matches the header in the screenshot.
  title: {
    flexShrink: 1,
    minWidth: 0,
    marginInlineEnd: 'auto',
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
    fontFamily: tokens.fontFamilyBase,
    fontSize: tokens.fontSizeBase500,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1,
  },
  search: {
    minWidth: '180px',
  },
  // Active/ON filter state (R3 UAT 2026-07-22 item 4): dark-blue brand fill when
  // the facet is on, transparent (subtle) when off — mirrors the Calendar
  // brand-active pattern. Semantic tokens only (ADR-021), so it adapts in dark
  // mode. Applied over an `appearance="subtle"` ToggleButton whose default
  // checked fill would otherwise be a low-contrast neutral.
  // Inactive/OFF filter state (round 3 items 7/8/9): a BLUE icon on transparent
  // (vs the default neutral-gray), so the pair reads blue-icon-off →
  // white-on-blue-on. Semantic tokens only (ADR-021).
  toggleInactive: {
    color: tokens.colorBrandForeground1,
    ':hover': {
      color: tokens.colorBrandForeground1,
    },
  },
});

// Jump-to-latest affordance (task 062 / §B8): a circular down-arrow button
// floating at the bottom of the message list, shown while the user is scrolled
// up. Replaces reliance on a visible scrollbar; the auto-scroll behavior is
// unchanged. Semantic tokens only (ADR-021).
const useListStyles = makeStyles({
  wrapper: {
    position: 'relative',
    flex: 1,
    minHeight: 0,
    display: 'flex',
    flexDirection: 'column',
  },
  jumpButton: {
    position: 'absolute',
    right: tokens.spacingHorizontalL,
    bottom: tokens.spacingVerticalL,
    zIndex: 1,
    boxShadow: tokens.shadow8,
    borderRadius: tokens.borderRadiusCircular,
    backgroundColor: tokens.colorNeutralBackground1,
  },
});

// ---------------------------------------------------------------------------
// Compose bar (task 013 / FR-06)
// ---------------------------------------------------------------------------

// 'partial': the message was sent but the server reported some files as not attached (FR-07).
type ComposeStatus = 'idle' | 'sending' | 'sent' | 'partial' | 'failed';

/** How many not-attached file names the notice spells out before it says "and N more". */
const MAX_NAMES_IN_NOT_ATTACHED_NOTICE = 5;

/** The BFF's code for a Message whose record could not be created: nothing was sent (503). */
const MESSAGE_NOT_SAVED_CODE = 'sdap.communication.message_not_saved';

/**
 * The sentence for a failed send. A refusal the server makes about an attachment BEFORE anything is sent (any
 * `ATTACHMENT_*` code, `document_storage_unverified`, and codes this client does not know yet, such as
 * `ATTACHMENT_SOURCE_PROTECTED`) shows its own detail, and every file stays on the bar. Any other failure keeps the
 * bar's earlier wording.
 */
function describeSendError(err: unknown, privateContext: { entityType: string; id: string } | undefined): string {
  if (
    err instanceof SendCommunicationError &&
    (/^ATTACHMENT_/i.test(err.code) || err.code === 'document_storage_unverified')
  ) {
    return `${err.detail.replace(/[.\s]+$/, '')}. Nothing was sent.`;
  }
  // The record create failed, so nothing was sent (503 `sdap.communication.message_not_saved`, r4 task 022): the server's own
  // wording is the answer, and the draft and every file stay on the bar (the catch below keeps them) so one more Send retries.
  if (err instanceof SendCommunicationError && err.code === MESSAGE_NOT_SAVED_CODE) return err.detail;
  if (privateContext) return privateSendRefusalMessage(err);
  return err instanceof Error ? err.message : 'Failed to send message.';
}

interface ConversationComposeBarProps {
  threadId: string;
  authenticatedFetch: AuthenticatedFetchFn;
  bffBaseUrl?: string;
  /** Attach "From this computer" (see `ConversationViewProps.onUploadLocalAttachment`). Absent: the option is not shown. */
  onUploadLocalAttachment?: (file: File) => Promise<IUploadedLocalAttachment>;
  /** Attach a "Spaarke document" (see `ConversationViewProps.onLookupRecord`). Absent: the option is not shown. */
  onLookupRecord?: ConversationViewProps['onLookupRecord'];
  /**
   * fm task 056: set in a "Private · you and …" entry. A message typed there is sent privately about the same record (so it
   * stays in the entry), with the server's refusals shown in their owner-approved wording. Its "Internal Only" tags are
   * hidden: a private message is always internal.
   */
  privateContext?: { entityType: string; id: string };
  /**
   * Forces an immediate out-of-band poll — invoked right after a successful
   * send (so the sender's message appears without waiting for the ~5s tick)
   * and by the manual refresh control. This is the core's `useThreadPoll`
   * `pollNow`; the ~5s interval keeps running independently.
   */
  onRefresh: () => void;
}

/**
 * Minimal Teams-style chat input. Sends via the EXISTING send path
 * (`sendTimelineMessage` → `sendCommunication`, ADR-045) on the Spaarke-native Message
 * branch (`communicationType: 'message'`, ADR-046), stamped onto `threadId`.
 * Message sends need only a body — a Message addresses by thread, so no
 * recipient/subject fields are surfaced here (see `SendCommunicationOptions`).
 * Local `useState` (a small single-purpose form, not the multi-mode
 * `<EmailComposer/>` reducer — root CLAUDE.md §11).
 */
const ConversationComposeBar: React.FC<ConversationComposeBarProps> = ({
  threadId,
  authenticatedFetch,
  bffBaseUrl,
  privateContext,
  onUploadLocalAttachment,
  onLookupRecord,
  onRefresh,
}) => {
  const styles = useComposeStyles();
  const [draft, setDraft] = React.useState('');
  const [status, setStatus] = React.useState<ComposeStatus>('idle');
  const [errorMessage, setErrorMessage] = React.useState<string | undefined>();
  // "Internal Only" (task 068; owner 2026-10-14): off for every new message, sent as an explicit boolean. This
  // bar does not know the thread's privacy, so it never locks - the BFF floor (task 065) raises a Private
  // thread's message to internal-only whatever this says.
  const [internalOnly, setInternalOnly] = React.useState(false);

  // Attachments (messaging-communication-app-r4 task 010). The list is local state here (the email composer keeps its
  // own in a reducer); the picker, file gate, upload and discard pipeline is the SAME `useComposerAttachments` hook
  // the email composer runs. "Not attached" marks the items a send reported as not attached: they stay on the bar,
  // with their uploads, so the user can send them again.
  const [attachments, setAttachments] = React.useState<IAttachmentItem[]>([]);
  const [notAttachedIds, setNotAttachedIds] = React.useState<ReadonlySet<string>>(() => new Set());
  const [notAttachedNames, setNotAttachedNames] = React.useState<string[]>([]);
  const attachmentsRef = React.useRef(attachments);
  attachmentsRef.current = attachments;

  const addItem = React.useCallback(
    // The same item twice (the same document picked again) is one attachment.
    (item: IAttachmentItem) => setAttachments(prev => (prev.some(a => a.id === item.id) ? prev : [...prev, item])),
    []
  );
  const removeItem = React.useCallback((id: string) => {
    setAttachments(prev => prev.filter(a => a.id !== id));
    setNotAttachedIds(prev => {
      if (!prev.has(id)) return prev;
      const next = new Set(prev);
      next.delete(id);
      return next;
    });
  }, []);
  const resolveItem = React.useCallback(
    (id: string, res: IUploadedLocalAttachment) =>
      setAttachments(prev =>
        prev.map(a =>
          a.id === id
            ? {
                ...a,
                documentId: res.documentId,
                driveItemId: res.driveItemId ?? a.driveItemId,
                linkUrl: res.linkUrl ?? a.linkUrl,
                discard: res.discard ?? a.discard,
              }
            : a
        )
      ),
    []
  );
  const {
    fileInputRef,
    resolvingIds,
    uploadError,
    pickErrors,
    handleFilesPicked,
    openFilePicker,
    addPickedDocument,
    removeAttachment,
    discardAttachmentUpload,
  } = useComposerAttachments({
    items: attachments,
    addItem,
    removeItem,
    resolveItem,
    onUploadLocalAttachment,
    limits: { maxCount: ATTACHMENT_MAX_COUNT, maxTotalBytes: ATTACHMENT_MAX_TOTAL_BYTES },
  });

  // The attach control exists only for what the host wired: no handler, no option; neither, no control (FR-11 gate).
  const canAttachLocal = !!onUploadLocalAttachment;
  const canAttachDocument = !!onLookupRecord;
  const canAttach = canAttachLocal || canAttachDocument;

  // Focus return after the host's document picker (the platform lookup pane hands focus elsewhere when it closes):
  // the same helper the email composer uses.
  const rootRef = React.useRef<HTMLDivElement>(null);
  const attachButtonRef = React.useRef<HTMLButtonElement>(null);
  const returnFocus = useFocusReturn({ getRoot: () => rootRef.current, getFallback: () => rootRef.current });

  // Concurrency guard, independent of the DISPLAY `status`. The textarea stays
  // enabled during a send (Teams-style — the user can start their next line),
  // so `status` can be reset to 'idle' by typing; that must NOT open a second
  // send. `inFlightRef` is the real single-flight lock. `mountedRef` prevents
  // setState-after-unmount from the async continuation on the React-16.14 PCF
  // target (ADR-022).
  const inFlightRef = React.useRef(false);
  // The text in the box now, for a send that settles after the user typed on (its closure holds the text it sent).
  const draftRef = React.useRef(draft);
  draftRef.current = draft;
  const mountedRef = React.useRef(true);
  React.useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  // Leaving the conversation with files still on the bar: their temporary uploads will never be sent, so remove them
  // (an existing Spaarke document has no `discard` and is never touched). Each upload is discarded at most once.
  React.useEffect(
    () => () => {
      for (const a of attachmentsRef.current) discardAttachmentUpload(a.documentId, a.discard);
    },
    [discardAttachmentUpload]
  );

  const runDocumentPick = React.useCallback(() => {
    if (!onLookupRecord) return;
    onLookupRecord(DOCUMENT_LOGICAL_NAME).then(
      picked => {
        returnFocus(attachButtonRef.current);
        if (picked && picked.entityType === DOCUMENT_LOGICAL_NAME && picked.id && mountedRef.current) {
          addPickedDocument(picked);
        }
      },
      (err: unknown) => {
        returnFocus(attachButtonRef.current);
        console.warn('[ConversationView] document lookup failed:', err);
      }
    );
  }, [onLookupRecord, returnFocus, addPickedDocument]);

  const readyAttachments = attachments.filter(a => !!a.documentId);
  const uploading = resolvingIds.size > 0;
  // Text or at least one ready attachment; never while an upload is in flight.
  const canSend =
    (draft.trim().length > 0 || readyAttachments.length > 0) && status !== 'sending' && !uploading && !!threadId;

  const submit = React.useCallback(async () => {
    const text = draft.trim();
    const sending = attachmentsRef.current.filter(a => !!a.documentId);
    if ((!text && sending.length === 0) || uploading || inFlightRef.current || !threadId) return;
    inFlightRef.current = true;
    setStatus('sending');
    setErrorMessage(undefined);
    // Hold the uploads this send carries until it settles: the server is reading them. If the bar unmounts meanwhile
    // (the user left the thread), its cleanup asks for them to be discarded; the hold defers that until the outcome is
    // known (`uploadDiscard`: a deferred delete runs at release unless the uploads were kept).
    const hold = holdUploads(sending.map(a => a.discard));
    try {
      const result = await sendTimelineMessage(
        {
          communicationType: 'message',
          threadId,
          body: text,
          bodyFormat: 'text',
          // A private message is always internal-only server-side; the tags are hidden there, so send no flag.
          isInternalOnly: privateContext ? undefined : internalOnly,
          privateContext,
          attachmentDocumentIds: sending.length > 0 ? sending.map(a => a.documentId as string) : undefined,
        },
        { authenticatedFetch, bffBaseUrl }
      );
      // The files the server attached are now its own copies: a temporary local upload is discarded (FR-08). A file it
      // reported as not attached keeps its upload so the user can send it again. A document the user picked from
      // Spaarke has no `discard` and is never touched. This runs even if the bar unmounted meanwhile.
      const notAttached = result.attachmentsNotAttached ?? [];
      const notAttachedKeys = new Set(notAttached.map(n => cleanGuid(n.documentId)));
      const isNotAttached = (a: IAttachmentItem) => notAttachedKeys.has(cleanGuid(a.documentId));
      for (const a of sending) if (!isNotAttached(a)) discardAttachmentUpload(a.documentId, a.discard);
      if (!mountedRef.current) return;
      const attachedIds = new Set(sending.filter(a => !isNotAttached(a)).map(a => a.id));
      setAttachments(prev => prev.filter(a => !attachedIds.has(a.id)));
      setNotAttachedIds(new Set(sending.filter(isNotAttached).map(a => a.id)));
      setNotAttachedNames(
        notAttached.map(
          n =>
            n.fileName || sending.find(a => cleanGuid(a.documentId) === cleanGuid(n.documentId))?.fileName || 'A file'
        )
      );
      // The box stays editable during a send: remove only the text that was sent and keep what was typed since. The
      // visibility tag was locked during the send, so text typed under "Internal Only" must keep it (never flip it to
      // External under an unsent draft).
      const current = draftRef.current;
      const remainder = current.startsWith(draft) ? current.slice(draft.length).trimStart() : current;
      setDraft(remainder);
      if (!remainder.trim()) setInternalOnly(false);
      setStatus(notAttached.length > 0 ? 'partial' : 'sent');
      onRefresh(); // optimistic refresh — see onRefresh doc
    } catch (err) {
      if (!mountedRef.current) {
        // The bar is gone, so nobody can resend these files. When the send provably did not go out (the server refused
        // it: a 4xx) the deferred discard may run at release; when it may have (no response, 5xx), the server may have
        // attached them, so they are kept (an attached document must not be deleted from under its message).
        const refused = err instanceof SendCommunicationError && err.status >= 400 && err.status < 500;
        if (!refused) keepUploads(sending.map(a => a.discard));
        return;
      }
      setStatus('failed');
      setErrorMessage(describeSendError(err, privateContext));
      // draft and every file intentionally retained so the user can retry with one more Send.
    } finally {
      inFlightRef.current = false;
      hold.release();
    }
  }, [
    draft,
    internalOnly,
    threadId,
    privateContext,
    uploading,
    authenticatedFetch,
    bffBaseUrl,
    onRefresh,
    discardAttachmentUpload,
  ]);

  const handleKeyDown = React.useCallback(
    (e: React.KeyboardEvent<HTMLTextAreaElement>) => {
      // Enter sends; Shift+Enter inserts a newline; ignore IME composition.
      if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing) {
        e.preventDefault();
        void submit();
      }
    },
    [submit]
  );

  const notAttachedSummary =
    notAttachedNames.length > MAX_NAMES_IN_NOT_ATTACHED_NOTICE
      ? `${notAttachedNames.slice(0, MAX_NAMES_IN_NOT_ATTACHED_NOTICE).join(', ')} and ${
          notAttachedNames.length - MAX_NAMES_IN_NOT_ATTACHED_NOTICE
        } more`
      : notAttachedNames.join(', ');

  return (
    <div className={styles.wrapper} role="region" aria-label="Compose message" ref={rootRef} tabIndex={-1}>
      {/* Who can see the message (owner 2026-10-14): "External" | "Internal Only" tags above the input, so the
          choice is in view before typing. */}
      {!privateContext && (
        <div className={styles.visibilityRow}>
          <InternalOnlySwitch
            variant="tags"
            checked={internalOnly}
            onChange={setInternalOnly}
            disabled={status === 'sending'}
          />
        </div>
      )}
      {/* Attachments (task 010): the email composer's AttachmentList, fed by the shared attach hook. Rendered only when
          the host wired an attach handler. Errors (a refused file, a failed upload) render as one role="alert". */}
      {canAttach && (
        <>
          {canAttachLocal && (
            <input
              ref={fileInputRef}
              type="file"
              multiple
              hidden
              onChange={handleFilesPicked}
              aria-label="Choose files from your computer"
            />
          )}
          <AttachmentList
            items={attachments}
            onRemove={removeAttachment}
            onToggleSelected={() => undefined}
            resolvingIds={resolvingIds}
            notAttachedIds={notAttachedIds}
            hideIncludeToggles
            defaultExpanded
            readOnly={status === 'sending'}
            errorMessage={[uploadError, ...pickErrors].filter(Boolean).join(' ') || undefined}
            headerAction={
              <Menu positioning="above-start">
                <MenuTrigger disableButtonEnhancement>
                  <Button
                    ref={attachButtonRef}
                    appearance="subtle"
                    size="small"
                    icon={<Attach20Regular />}
                    disabled={status === 'sending'}
                  >
                    Attach
                  </Button>
                </MenuTrigger>
                <MenuPopover>
                  <MenuList>
                    {canAttachLocal && <MenuItem onClick={openFilePicker}>From this computer</MenuItem>}
                    {canAttachDocument && <MenuItem onClick={runDocumentPick}>Spaarke document</MenuItem>}
                  </MenuList>
                </MenuPopover>
              </Menu>
            }
          />
        </>
      )}
      <div className={styles.inputRow}>
        <Textarea
          className={styles.input}
          value={draft}
          onChange={(_, data) => {
            setDraft(data.value);
            // Clear only TERMINAL feedback (sent/partial/failed) once the user starts a
            // new message — NEVER collapse an in-flight 'sending' (that would
            // hide the spinner and re-enable Send mid-flight → double send).
            // 'partial' too: its "Not attached" notice belongs to the send just made, not to the next message.
            setStatus(prev => (prev === 'sent' || prev === 'partial' || prev === 'failed' ? 'idle' : prev));
          }}
          onKeyDown={handleKeyDown}
          placeholder="Type a message"
          aria-label="Message"
          resize="vertical"
        />
        {/* Send is icon-only (R3 UAT 2026-07-22 item 6) — no "Send" text label.
            Refresh moved OUT of this row into the message toolbar (item 7). */}
        <Tooltip content="Send message" relationship="label">
          <Button
            appearance="primary"
            icon={<SendRegular />}
            aria-label="Send message"
            disabled={!canSend}
            onClick={() => void submit()}
          />
        </Tooltip>
      </div>
      {/* No wrapper live region — each transient child is its own live region
          (role=status → polite, role=alert → assertive) to avoid nested-live-
          region double announcements (NFR-05). */}
      <div className={styles.feedbackRow}>
        <div className={styles.feedbackText}>
          {status === 'sending' && (
            <div role="status">
              <Spinner size="tiny" label="Sending…" />
            </div>
          )}
          {status === 'sent' && (
            <Text role="status" size={200} className={styles.sentText}>
              Sent
            </Text>
          )}
          {status === 'partial' && (
            <Text role="alert" size={200} className={styles.failedText}>
              Sent, but not attached: {notAttachedSummary}. The files are kept so you can send them again.
            </Text>
          )}
          {status === 'failed' && (
            <Text role="alert" size={200} className={styles.failedText}>
              {errorMessage ?? 'Failed to send message.'}
            </Text>
          )}
        </div>
      </div>
    </div>
  );
};

ConversationComposeBar.displayName = 'ConversationComposeBar';

// ---------------------------------------------------------------------------
// Pure helpers (no I/O — see ADR-012)
// ---------------------------------------------------------------------------

/** Distance-from-bottom (px) within which the list is still considered "at bottom" for auto-scroll purposes. */
const AUTO_SCROLL_THRESHOLD_PX = 48;

/** How long the open→pin highlight stays lit before it clears (task 023 / FR-05). */
const PIN_HIGHLIGHT_MS = 1500;

/**
 * Mine/others alignment — STRICTLY sender-identity (`senderSystemUserId`),
 * never email-string matching (FR-02/FR-18). A message with no resolvable
 * `senderSystemUserId` can never be "mine".
 */
export function isOwnMessage(message: TimelineMessage, currentUserSystemUserId: string): boolean {
  return !!message.senderSystemUserId && message.senderSystemUserId === currentUserSystemUserId;
}

/**
 * Contextual accessible name for a message's Forward affordance (NFR-05). A
 * bare "Forward message" repeated N times is indistinguishable to a screen
 * reader, so we fold in the message's subject → sender name → sender address,
 * degrading to a generic label only when none is present.
 */
export function forwardLabel(message: TimelineMessage): string {
  const context = message.subject?.trim() || message.senderName?.trim() || message.sender?.trim();
  return context ? `Forward ${context}` : 'Forward message';
}

function dayKey(date: Date): string {
  return `${date.getFullYear()}-${date.getMonth()}-${date.getDate()}`;
}

function formatDayLabel(date: Date): string {
  // Calendar days between local midnights — the shared U5 helper (task 081).
  const diffDays = daysBetweenLocalMidnight(date, new Date());
  if (diffDays === 0) return 'Today';
  if (diffDays === 1) return 'Yesterday';
  return date.toLocaleDateString(undefined, { year: 'numeric', month: 'long', day: 'numeric' });
}

/**
 * Inserts a day-boundary divider row whenever the calendar day changes across
 * the (already chronologically-ordered, per `buildTimeline`) entries. Pure
 * VIEW-layer grouping — `buildTimeline` itself stays flat/unmodified (task
 * 010 characterized it that way; see `notes/task-010-notes.md`).
 */
export function buildConversationRenderItems(entries: TimelineEntry[]): ConversationRenderItem[] {
  const items: ConversationRenderItem[] = [];
  let lastKey: string | null = null;

  for (const entry of entries) {
    const raw = entry.message.sentOn ?? entry.message.createdOn;
    const date = raw ? new Date(raw) : null;
    const validDate = date && !Number.isNaN(date.getTime()) ? date : null;
    const key = validDate ? dayKey(validDate) : null;

    if (key !== null && key !== lastKey) {
      items.push({ kind: 'divider', key: `divider-${key}`, label: formatDayLabel(validDate as Date) });
      lastKey = key;
    }

    items.push({ kind: 'message', key: entry.message.id, entry });
  }

  return items;
}

// ---------------------------------------------------------------------------
// In-conversation filters (task 014 / FR-09) — purely presentational over the
// already-polled timeline; NEVER touches the reducer/poll/`buildTimeline`/send.
// ---------------------------------------------------------------------------

export interface ConversationFilters {
  /** Show `channelType==='email'` bubbles (incl. teams/sms/notification/null, which fold to 'email'). Default true. */
  emailEnabled: boolean;
  /** Show `channelType==='message'` bubbles. Default true. */
  messageEnabled: boolean;
  /** Case-insensitive substring; empty string = no word facet. */
  word: string;
}

/** Visible plain-text body — strips HTML tags from html bodies so matching/options see words, not markup. */
function messagePlainBody(message: TimelineMessage): string {
  const rawBody = message.body ?? '';
  return message.bodyFormat === 'html' ? rawBody.replace(/<[^>]*>/g, ' ') : rawBody;
}

/**
 * Plain-text projection of a message for word-filter MATCHING: folds in the
 * visible body + `subject` + `sender` + `to` recipients + `senderName`,
 * lowercased. Subject + recipients are included (task 021/FR-04) so an email
 * rendered as a compact subject/from/to block is still findable by its
 * headline + recipient — otherwise a filter would hide a word the block shows.
 * (Address strings — `sender`/`to` — are included for MATCHING but deliberately
 * excluded from the dropdown OPTIONS — see `extractWordOptions` — so fragments
 * like "com" don't pollute the picker.)
 */
export function messageSearchText(message: TimelineMessage): string {
  return [
    messagePlainBody(message),
    message.subject ?? '',
    message.sender ?? '',
    ...(message.to ?? []),
    message.senderName ?? '',
  ]
    .join(' ')
    .toLowerCase();
}

/**
 * Additive AND-of-facets (FR-09): a message renders iff its channel type is
 * enabled AND (no word filter OR its search text contains the word). Non-
 * Message channel types all fold to `channelType==='email'` per
 * `TimelineChannelType`, so they follow the Email toggle. Type strings
 * unchanged (`COMMUNICATION_TYPE_EMAIL` / `COMMUNICATION_TYPE_MESSAGE`).
 */
export function messagePassesFilters(message: TimelineMessage, filters: ConversationFilters): boolean {
  const typeEnabled = message.channelType === 'message' ? filters.messageEnabled : filters.emailEnabled;
  if (!typeEnabled) return false;
  const word = filters.word.trim().toLowerCase();
  if (!word) return true;
  return messageSearchText(message).includes(word);
}

/**
 * Distinct ≥3-char alphanumeric word options for the filter dropdown, drawn
 * from the WHOLE (unfiltered) timeline so the option list stays stable as the
 * user narrows. Sorted + capped so a long thread can't produce an unbounded
 * dropdown.
 */
export function extractWordOptions(messages: TimelineMessage[], cap = 40): string[] {
  const seen = new Set<string>();
  for (const m of messages) {
    // Options come from visible body + subject + display name only — NOT the
    // email addresses (sender/to), whose domain fragments like "com" would
    // match nearly every row.
    const optionText = [messagePlainBody(m), m.subject ?? '', m.senderName ?? ''].join(' ').toLowerCase();
    for (const token of optionText.split(/[^a-z0-9]+/i)) {
      if (token.length >= 3) seen.add(token);
    }
  }
  return Array.from(seen).sort().slice(0, cap);
}

// ---------------------------------------------------------------------------
// Component
// ---------------------------------------------------------------------------

export const ConversationView = React.forwardRef<ConversationViewHandle, ConversationViewProps>((props, ref) => {
  const {
    threadId,
    title,
    onThreadRenamed,
    regarding,
    onOpenRecord,
    about,
    onOpenFullConversation,
    currentUserSystemUserId,
    authenticatedFetch,
    bffBaseUrl,
    pollIntervalMs,
    onError,
    onOpenEmail,
    onForwardMessage,
    onOpenAttachment,
    onUploadLocalAttachment,
    onLookupRecord,
    className,
  } = props;

  const styles = useStyles();
  const filterStyles = useFilterStyles();
  const listStyles = useListStyles();
  const [state, dispatch] = React.useReducer(communicationTimelineReducer, initialTimelineState);

  // In-conversation channel filter (R3 UAT 2026-07-23 item 10). Single-select,
  // Teams-style: default `'all'` shows everything; clicking the Email icon SOLOS
  // emails (`'email'`), clicking Message SOLOS chats (`'message'`); clicking the
  // active one returns to `'all'`. The pure predicate `messagePassesFilters`
  // (and its exhaustive unit tests) keep their `emailEnabled`/`messageEnabled`
  // shape — we DERIVE those two booleans from `channelFilter` so the helper is
  // unchanged. The former additive both-on-by-default toggles + the Unread facet
  // are removed (item 11). Purely presentational — never re-fetches the core.
  const [channelFilter, setChannelFilter] = React.useState<'all' | 'email' | 'message'>('all');
  const emailEnabled = channelFilter !== 'message';
  const messageEnabled = channelFilter !== 'email';
  const [word, setWord] = React.useState('');
  // Search reveal (task 062 / §B7): the word facet's text box is hidden behind
  // a search icon and revealed on demand, Teams-style.
  const [searchOpen, setSearchOpen] = React.useState(false);
  // Jump-to-latest visibility (task 062 / §B8): true while the user is scrolled
  // up away from the newest message.
  const [showJumpToLatest, setShowJumpToLatest] = React.useState(false);

  // Refs so the poll hook always reads the freshest cursor without re-subscribing its effect
  // (same pattern as `CommunicationTimeline.tsx`'s thread-id mode).
  const sinceCursorRef = React.useRef<string | undefined>(undefined);
  const unreadSinceRef = React.useRef<string | undefined>(undefined);
  const liveRegionRef = React.useRef<HTMLDivElement | null>(null);
  const prevMessageCountRef = React.useRef(0);

  React.useEffect(() => {
    let newest: string | undefined;
    for (const m of state.messages) {
      if (m.createdOn && (!newest || m.createdOn > newest)) newest = m.createdOn;
    }
    sinceCursorRef.current = newest;
  }, [state.messages]);

  const handleMessages = React.useCallback((incoming: TimelineMessage[], isInitialLoad: boolean) => {
    // Initial load (mount OR threadId change) REPLACES — the batch is the full,
    // authoritative message set for this thread. Merging it instead would union
    // the new thread's messages into the previous thread's when switching threads
    // (RB R3 UAT 2026-07-28: a fresh thread showed every message on the record).
    dispatch(isInitialLoad ? { type: 'SET_THREAD', messages: incoming } : { type: 'MERGE_POLL', messages: incoming });
  }, []);

  // ConversationView renders no unread badge of its own — that affordance belongs to the
  // thread-list host (task 012's `ConversationWorkspace`/`ThreadList`), which polls the
  // unread-count endpoint independently. So no `onUnread` is passed to `useThreadPoll`, and it
  // does not call that endpoint for this view (#1906).

  const handlePollError = React.useCallback(
    (err: unknown) => {
      const message = err instanceof Error ? err.message : 'Failed to load conversation.';
      dispatch({ type: 'SET_ERROR', error: message });
      if (err instanceof Error) onError?.(err);
    },
    [onError]
  );

  const { pollNow, refresh } = useThreadPoll({
    threadId,
    authenticatedFetch,
    bffBaseUrl,
    pollIntervalMs,
    about,
    sinceCursorRef,
    unreadSinceRef,
    onMessages: handleMessages,
    onError: handlePollError,
  });

  // Delete-message (round 7 item 8): soft-delete a message-type row (NOT email —
  // email deletion is owned by the email surface). ConversationView already makes
  // BFF calls (send + poll) via `authenticatedFetch`, so it owns the deactivate
  // call directly (ADR-028 — no Xrm, no host wiring) and forces a poll to refresh.
  // `pendingDeleteMessage` drives the confirmation dialog; null = closed.
  const [pendingDeleteMessage, setPendingDeleteMessage] = React.useState<{ id: string; label: string } | null>(null);

  const confirmDeleteMessage = React.useCallback(() => {
    const target = pendingDeleteMessage;
    setPendingDeleteMessage(null);
    if (!target) return;
    deactivateMessage(target.id, { authenticatedFetch, bffBaseUrl })
      .then(() => refresh()) // FULL reload — a delta pollNow can't drop the now-deactivated row (round-8.4 items 1/10)
      .catch(err => {
        if (err instanceof Error) onError?.(err);
      });
  }, [pendingDeleteMessage, authenticatedFetch, bffBaseUrl, refresh, onError]);

  // Inline thread-name edit (round-8.4): a pencil in the header title opens a small popover with a text input.
  // ConversationView owns the rename call (like deactivateMessage), optimistically overrides its own displayed title,
  // and notifies the host (onThreadRenamed) to refresh the thread-list row. Enabled only when the host wires
  // onThreadRenamed. `titleOverride` wins over the `title` prop until the host's refresh flows the new name back.
  const [titleOverride, setTitleOverride] = React.useState<string | null>(null);
  const [renameOpen, setRenameOpen] = React.useState(false);
  const [renameDraft, setRenameDraft] = React.useState('');
  const [renameBusy, setRenameBusy] = React.useState(false);
  const effectiveTitle = titleOverride ?? title;
  // round-8.4 UAT item 2: hard-cap the VISIBLE title at 50 chars with an ellipsis so a very long thread name can't
  // crowd the trailing tools onto a second line. The full name stays in the aria-label + a native tooltip.
  const displayTitle =
    effectiveTitle && effectiveTitle.length > 50 ? `${effectiveTitle.slice(0, 50).trimEnd()}…` : effectiveTitle;
  const canRename = Boolean(onThreadRenamed && threadId);

  // Reset any local override when the selected thread changes (the incoming title prop is authoritative again).
  React.useEffect(() => {
    setTitleOverride(null);
    setRenameOpen(false);
  }, [threadId]);

  const openRename = React.useCallback(() => {
    setRenameDraft(effectiveTitle ?? '');
    setRenameOpen(true);
  }, [effectiveTitle]);

  const submitRename = React.useCallback(() => {
    const next = renameDraft.trim();
    if (!next || next === (effectiveTitle ?? '')) {
      setRenameOpen(false);
      return;
    }
    setRenameBusy(true);
    renameThread(threadId, next, { authenticatedFetch, bffBaseUrl })
      .then(persisted => {
        setTitleOverride(persisted);
        setRenameOpen(false);
        onThreadRenamed?.(persisted);
      })
      .catch(err => {
        if (err instanceof Error) onError?.(err);
      })
      .finally(() => setRenameBusy(false));
  }, [renameDraft, effectiveTitle, threadId, authenticatedFetch, bffBaseUrl, onThreadRenamed, onError]);

  const timeline = React.useMemo(() => buildTimeline(state.messages), [state.messages]);

  // Additive filters (FR-09 + task 062 Unread facet) applied to the ALREADY-
  // built timeline before day-divider grouping, so dividers recompute for the
  // filtered set (no empty-day headers). The word facet is now driven by the
  // revealed search box (task 062 / §B7) rather than a dropdown.
  const filters = React.useMemo<ConversationFilters>(
    () => ({ emailEnabled, messageEnabled, word }),
    [emailEnabled, messageEnabled, word]
  );
  const filteredTimeline = React.useMemo(
    () => timeline.filter(entry => messagePassesFilters(entry.message, filters)),
    [timeline, filters]
  );
  const renderItems = React.useMemo(() => buildConversationRenderItems(filteredTimeline), [filteredTimeline]);

  // Live-region announcement for newly-arrived messages (screen-reader affordance, NFR-05).
  React.useEffect(() => {
    const count = state.messages.length;
    if (prevMessageCountRef.current > 0 && count > prevMessageCountRef.current && liveRegionRef.current) {
      const added = count - prevMessageCountRef.current;
      liveRegionRef.current.textContent = `${added} new message${added === 1 ? '' : 's'}.`;
    }
    prevMessageCountRef.current = count;
  }, [state.messages.length]);

  // Auto-scroll to newest on mount and on new messages — but ONLY while the user is
  // already at (or near) the bottom, so scrolling up to read history is never yanked away.
  const listRef = React.useRef<HTMLDivElement | null>(null);
  const isAtBottomRef = React.useRef(true);
  const hasScrolledInitiallyRef = React.useRef(false);

  const handleScroll = React.useCallback(() => {
    const el = listRef.current;
    if (!el) return;
    const atBottom = el.scrollHeight - el.scrollTop - el.clientHeight < AUTO_SCROLL_THRESHOLD_PX;
    isAtBottomRef.current = atBottom;
    // Show the circle down-arrow affordance (task 062 / §B8) whenever the user
    // is scrolled up away from the newest message.
    setShowJumpToLatest(!atBottom);
  }, []);

  // Imperatively jump to the newest message (task 062 / §B8). Keyboard-operable
  // (the affordance is a native <Button>); re-arms auto-scroll by marking the
  // list as at-bottom.
  const jumpToLatest = React.useCallback(() => {
    const el = listRef.current;
    if (!el) return;
    el.scrollTop = el.scrollHeight;
    isAtBottomRef.current = true;
    setShowJumpToLatest(false);
  }, []);

  React.useEffect(() => {
    const el = listRef.current;
    if (!el) return;
    if (!hasScrolledInitiallyRef.current) {
      // Round-8.4 item 12: don't claim the initial scroll until the FIRST non-empty render — otherwise we "scroll"
      // an empty list (length 0 on mount, before the async load) and the real messages later go through the
      // at-bottom path, which can land mid-list when the surface (e.g. a modal animating open) hadn't settled its
      // height yet. Scroll now, then once more after layout settles so the newest message is reliably in view.
      if (renderItems.length === 0) return;
      el.scrollTop = el.scrollHeight;
      if (typeof requestAnimationFrame === 'function') {
        requestAnimationFrame(() => {
          const node = listRef.current;
          if (node) node.scrollTop = node.scrollHeight;
        });
      }
      hasScrolledInitiallyRef.current = true;
      isAtBottomRef.current = true;
      setShowJumpToLatest(false);
      return;
    }
    if (isAtBottomRef.current) {
      el.scrollTop = el.scrollHeight;
      setShowJumpToLatest(false);
    } else {
      // New content arrived while the user is reading history — surface the
      // jump-to-latest affordance instead of yanking the scroll position.
      setShowJumpToLatest(true);
    }
  }, [renderItems.length]);

  // ── open→pin scroll-to-message (task 023 / FR-05) ──────────────────────────
  // A per-message DOM anchor map + a transient-highlight id. Minimal + additive:
  // the auto-scroll model above is untouched; this only lets a host jump to and
  // flash one already-rendered bubble via the imperative handle below.
  const anchorRefs = React.useRef<Map<string, HTMLDivElement>>(new Map());
  const [highlightedId, setHighlightedId] = React.useState<string | null>(null);
  const highlightTimerRef = React.useRef<ReturnType<typeof setTimeout> | null>(null);

  const setAnchorRef = React.useCallback(
    (messageId: string) => (el: HTMLDivElement | null) => {
      if (el) anchorRefs.current.set(messageId, el);
      else anchorRefs.current.delete(messageId);
    },
    []
  );

  React.useEffect(
    () => () => {
      if (highlightTimerRef.current) clearTimeout(highlightTimerRef.current);
    },
    []
  );

  React.useImperativeHandle(
    ref,
    (): ConversationViewHandle => ({
      scrollToMessage: (messageId: string) => {
        const el = anchorRefs.current.get(messageId);
        if (!el) return; // not rendered (filtered out / different thread) — never throw
        // Guard: jsdom (and any host that hasn't polyfilled it) may not implement
        // scrollIntoView — the highlight still applies regardless.
        if (typeof el.scrollIntoView === 'function') {
          el.scrollIntoView({ block: 'center', behavior: 'smooth' });
        }
        setHighlightedId(messageId);
        if (highlightTimerRef.current) clearTimeout(highlightTimerRef.current);
        highlightTimerRef.current = setTimeout(() => setHighlightedId(null), PIN_HIGHLIGHT_MS);
      },
    }),
    []
  );

  const isLoading = state.status === 'idle';
  const isErrorState = state.status === 'error';
  // Thread genuinely has no messages vs. the current filters hid them all — distinct states (NFR-05).
  const isThreadEmpty = state.status === 'ready' && timeline.length === 0;
  const isFilteredEmpty = state.status === 'ready' && timeline.length > 0 && renderItems.length === 0;

  return (
    <div className={mergeClasses(styles.root, className)} role="region" aria-label="Conversation">
      <div ref={liveRegionRef} aria-live="polite" className={styles.visuallyHidden} />

      {/* fm task 056: this is a record's "Private · you and …" entry, so only the messages about the record are shown. */}
      {about && (
        <div className={styles.aboutBar} role="note">
          <Text size={200}>Showing only the private messages about this record.</Text>
          {onOpenFullConversation && (
            <Link as="button" type="button" onClick={onOpenFullConversation}>
              Open full conversation
            </Link>
          )}
        </div>
      )}

      {/* Transient poll error while messages are already loaded — inline banner, list stays visible. */}
      {state.error && state.status === 'ready' && (
        <Text role="alert" className={styles.errorBar}>
          {state.error}
        </Text>
      )}

      {/* Chat-area toolbar (R3 UAT 2026-07-23 items 10/11 + round 7 item 9). The
          thread NAME is now left-aligned in this same row (round 7 item 9 — no
          separate title header). It links to the associated record ONLY when the
          thread has a `regarding` AND the host wired `onOpenRecord` (delegated to
          the sanctioned OOB record-scoped modal — ConversationView imports no
          `Xrm`, ADR-012); otherwise plain text. The trailing tools are SOLO
          channel filters + search + Refresh, right-aligned. Every control keeps a
          resolvable accessible name (NFR-05). */}
      {(effectiveTitle || state.status === 'ready') && (
        <div className={filterStyles.bar} role="group" aria-label="Message tools">
          {effectiveTitle && (
            // role=heading (aria-level 2) on the WRAPPER so a screen-reader user
            // can jump to the conversation title by heading nav; the interactive
            // link/plain text sits INSIDE and keeps its own role (a button, not a
            // heading — the wrapper carries the heading semantics). `marginInlineEnd:
            // auto` (filterStyles.title) pushes the trailing tools to the right.
            <div className={mergeClasses(filterStyles.title, styles.titleGroup)} role="heading" aria-level={2}>
              {regarding && onOpenRecord ? (
                <Link
                  as="button"
                  // Native <button> defaults to type="submit" — force "button" so
                  // activating the title link never submits a host <form>.
                  type="button"
                  className={styles.titleLink}
                  aria-label={`${effectiveTitle}, open associated record`}
                  title={effectiveTitle ?? undefined}
                  onClick={() => onOpenRecord(regarding.entityType, regarding.id)}
                >
                  {displayTitle}
                </Link>
              ) : (
                <Text className={styles.titleText} title={effectiveTitle ?? undefined}>
                  {displayTitle}
                </Text>
              )}
              {/* Inline rename (round-8.4): pencil on hover → small popover with a name input. */}
              {canRename && (
                <Popover open={renameOpen} onOpenChange={(_, d) => setRenameOpen(d.open)} trapFocus>
                  <PopoverTrigger disableButtonEnhancement>
                    <Tooltip content="Rename thread" relationship="label">
                      <Button
                        appearance="subtle"
                        size="small"
                        data-title-edit
                        className={mergeClasses(styles.titleEditButton, renameOpen && styles.titleEditButtonVisible)}
                        icon={<EditRegular />}
                        aria-label="Rename thread"
                        onClick={openRename}
                      />
                    </Tooltip>
                  </PopoverTrigger>
                  <PopoverSurface aria-label="Rename thread">
                    <div className={styles.renamePopover}>
                      <Input
                        value={renameDraft}
                        onChange={(_, d) => setRenameDraft(d.value)}
                        aria-label="Thread name"
                        placeholder="Thread name"
                        disabled={renameBusy}
                        autoFocus
                        onKeyDown={e => {
                          if (e.key === 'Enter') {
                            e.preventDefault();
                            submitRename();
                          } else if (e.key === 'Escape') {
                            setRenameOpen(false);
                          }
                        }}
                      />
                      <div className={styles.renameActions}>
                        <Button
                          size="small"
                          appearance="subtle"
                          onClick={() => setRenameOpen(false)}
                          disabled={renameBusy}
                        >
                          Cancel
                        </Button>
                        <Button
                          size="small"
                          appearance="primary"
                          onClick={submitRename}
                          disabled={renameBusy || !renameDraft.trim()}
                        >
                          {renameBusy ? 'Saving…' : 'Save'}
                        </Button>
                      </div>
                    </div>
                  </PopoverSurface>
                </Popover>
              )}
            </div>
          )}
          {/* round-8.4 UAT item 3: opening the associated record is offered by the title hyperlink itself (which uses the
              same regarding + onOpenRecord wiring); a separate toolbar icon would be redundant, so it was removed. */}
          {timeline.length > 0 && (
            <>
              <ToggleButton
                size="small"
                appearance={channelFilter === 'email' ? 'primary' : 'subtle'}
                className={channelFilter === 'email' ? undefined : filterStyles.toggleInactive}
                icon={<MailRegular />}
                checked={channelFilter === 'email'}
                aria-pressed={channelFilter === 'email'}
                aria-label="Show only emails"
                title="Show only emails"
                onClick={() => setChannelFilter(prev => (prev === 'email' ? 'all' : 'email'))}
              />
              <ToggleButton
                size="small"
                appearance={channelFilter === 'message' ? 'primary' : 'subtle'}
                className={channelFilter === 'message' ? undefined : filterStyles.toggleInactive}
                icon={<ChatRegular />}
                checked={channelFilter === 'message'}
                aria-pressed={channelFilter === 'message'}
                aria-label="Show only messages"
                title="Show only messages"
                onClick={() => setChannelFilter(prev => (prev === 'message' ? 'all' : 'message'))}
              />
              <ToggleButton
                size="small"
                appearance={searchOpen ? 'primary' : 'subtle'}
                className={searchOpen ? undefined : filterStyles.toggleInactive}
                icon={<SearchRegular />}
                checked={searchOpen}
                aria-pressed={searchOpen}
                aria-expanded={searchOpen}
                aria-label="Search messages"
                title="Search messages"
                onClick={() =>
                  setSearchOpen(prev => {
                    const next = !prev;
                    // Closing the search clears the active word facet so a hidden
                    // filter never keeps silently narrowing the list.
                    if (!next) setWord('');
                    return next;
                  })
                }
              />
              {searchOpen && (
                <Input
                  className={filterStyles.search}
                  size="small"
                  contentBefore={<SearchRegular />}
                  value={word}
                  placeholder="Filter messages"
                  aria-label="Filter messages by text"
                  onChange={(_e, data) => setWord(data.value)}
                />
              )}
            </>
          )}
          {/* Refresh — full reload (not delta) so soft-deleted messages actually drop out (round-8.4 item 4). */}
          <Tooltip content="Refresh conversation" relationship="label">
            <Button
              appearance="subtle"
              size="small"
              icon={<ArrowClockwiseRegular />}
              aria-label="Refresh conversation"
              onClick={refresh}
            />
          </Tooltip>
        </div>
      )}

      <div className={listStyles.wrapper}>
        <div
          ref={listRef}
          className={styles.list}
          role="log"
          aria-label="Conversation messages"
          onScroll={handleScroll}
        >
          {isLoading && (
            <div className={styles.centerState}>
              <Spinner size="small" label="Loading conversation…" />
            </div>
          )}

          {isErrorState && (
            <div className={styles.centerState}>
              <Text role="alert" className={styles.errorCenterState}>
                {state.error ?? 'Failed to load conversation.'}
              </Text>
            </div>
          )}

          {!isLoading && !isErrorState && isThreadEmpty && (
            <div className={styles.centerState}>
              <Text className={styles.emptyState}>No messages yet.</Text>
            </div>
          )}

          {!isLoading && !isErrorState && isFilteredEmpty && (
            <div className={styles.centerState}>
              {/* No own live region — this sits inside the role="log" list, which
                already announces content changes (avoid nested live regions). */}
              <Text className={styles.emptyState}>No messages match the current filters.</Text>
            </div>
          )}

          {!isLoading &&
            !isErrorState &&
            renderItems.map(item =>
              item.kind === 'divider' ? (
                <div key={item.key} role="separator" aria-orientation="horizontal" className={styles.divider}>
                  <Text size={200} className={styles.dividerLabel}>
                    {item.label}
                  </Text>
                </div>
              ) : (
                (() => {
                  const isOwn = isOwnMessage(item.entry.message, currentUserSystemUserId);
                  const isEmail = item.entry.message.channelType === 'email';
                  return (
                    <div
                      key={item.key}
                      ref={setAnchorRef(item.entry.message.id)}
                      data-message-id={item.entry.message.id}
                      data-highlighted={highlightedId === item.entry.message.id ? 'true' : undefined}
                      className={mergeClasses(
                        styles.messageAnchor,
                        highlightedId === item.entry.message.id && styles.messageAnchorHighlight
                      )}
                    >
                      {/* Email-type communications render as a compact in-flow block
                    (subject/from/to + single "Email" indicator + open-icon,
                    task 021 / FR-04); message-type keep the chat bubble. Only
                    the child swaps — the anchor wrapper (scrollToMessage) +
                    filters are untouched. */}
                      {isEmail ? (
                        <EmailInFlowBlock message={item.entry.message} isOwn={isOwn} onOpen={onOpenEmail} />
                      ) : (
                        <MessageBubble
                          message={item.entry.message}
                          isOwn={isOwn}
                          status={isOwn ? 'sent' : undefined}
                          onOpenAttachment={onOpenAttachment}
                          /* Round-8.4 items 3a/9: per-message actions live INLINE in the bubble
                             header (right of sender/time), not in a separate row under the message. */
                          headerAction={
                            <>
                              {onForwardMessage && (
                                <Tooltip content={forwardLabel(item.entry.message)} relationship="label">
                                  <Button
                                    appearance="subtle"
                                    size="small"
                                    icon={<ArrowForwardRegular />}
                                    aria-label={forwardLabel(item.entry.message)}
                                    onClick={() => onForwardMessage(item.entry.message)}
                                  />
                                </Tooltip>
                              )}
                              <Tooltip content="Delete message" relationship="label">
                                <Button
                                  appearance="subtle"
                                  size="small"
                                  icon={<DeleteRegular />}
                                  aria-label="Delete message"
                                  onClick={() =>
                                    setPendingDeleteMessage({
                                      id: item.entry.message.id,
                                      label: item.entry.message.body?.slice(0, 60) ?? 'this message',
                                    })
                                  }
                                />
                              </Tooltip>
                            </>
                          }
                        />
                      )}

                      {/* Forward affordance (task 022 / FR-08) — rendered in the anchor
                    wrapper so it applies uniformly to BOTH the chat bubble and
                    the email-in-flow block WITHOUT editing either subcomponent.
                    It only hands the message back to the host via
                    `onForwardMessage`; the HOST opens `<SendEmailDialog/>` in
                    forward mode and owns the draft — ConversationView persists
                    nothing on forward (FR-08 / ADR-012). Keyboard-reachable
                    (NFR-05); revealed on hover/focus. Rendered ONLY when a
                    handler is wired — a keyboard user never reaches a Forward
                    button that does nothing. The accessible name is
                    contextualized per message so N Forward buttons are
                    distinguishable to a screen reader. */}
                      {/* Trailing per-message actions (Forward + Delete). Delete
                      (round 7 item 8) is offered for MESSAGE-type rows only — email
                      deletion is owned by the email surface (not here). Both are
                      revealed on row hover/focus (NFR-05) and kept in the DOM/tab
                      order. Rendered when at least one action applies. */}
                      {/* Email-in-flow blocks have no header slot, so their Forward action stays in a
                          trailing row here. Message-type actions moved INTO the bubble header (above). */}
                      {isEmail && onForwardMessage && (
                        <div
                          className={mergeClasses(styles.messageActions, styles.messageActionsOther)}
                          data-message-actions
                        >
                          <Tooltip content={forwardLabel(item.entry.message)} relationship="label">
                            <Button
                              appearance="subtle"
                              size="small"
                              icon={<ArrowForwardRegular />}
                              aria-label={forwardLabel(item.entry.message)}
                              onClick={() => onForwardMessage(item.entry.message)}
                            />
                          </Tooltip>
                        </div>
                      )}
                    </div>
                  );
                })()
              )
            )}
        </div>

        {/* Circle down-arrow jump-to-latest (task 062 / §B8) — shown only while
            scrolled up; a native <Button> so it's keyboard-operable + labeled
            (NFR-05). Auto-scroll behavior is unchanged. */}
        {showJumpToLatest && (
          <Tooltip content="Jump to latest messages" relationship="label">
            <Button
              className={listStyles.jumpButton}
              shape="circular"
              appearance="subtle"
              icon={<ArrowCircleDownRegular />}
              aria-label="Jump to latest messages"
              onClick={jumpToLatest}
            />
          </Tooltip>
        )}
      </div>

      {/* Keyed by the thread (and the record a private entry is about): switching threads remounts the bar, so the text,
          the chips and their uploads of one thread never carry over to another (the unmount cleanup discards them). */}
      <ConversationComposeBar
        key={`${threadId}|${about ? `${about.entityType}:${about.id}` : ''}`}
        threadId={threadId}
        authenticatedFetch={authenticatedFetch}
        bffBaseUrl={bffBaseUrl}
        privateContext={about}
        onUploadLocalAttachment={onUploadLocalAttachment}
        onLookupRecord={onLookupRecord}
        onRefresh={pollNow}
      />

      {/* Delete-message confirmation (round 7 item 8). Soft-delete (deactivate) is
          reversible, but a mis-click still hides the message, so we gate it behind
          an explicit confirm. */}
      <Dialog
        open={pendingDeleteMessage !== null}
        onOpenChange={(_e, data) => {
          if (!data.open) setPendingDeleteMessage(null);
        }}
      >
        <DialogSurface>
          <DialogBody>
            <DialogTitle>Delete message?</DialogTitle>
            <DialogContent>
              This message will be removed from the conversation. This deactivates the message; it can be restored by an
              administrator.
            </DialogContent>
            <DialogActions>
              <Button appearance="secondary" onClick={() => setPendingDeleteMessage(null)}>
                Cancel
              </Button>
              <Button appearance="primary" onClick={confirmDeleteMessage}>
                Delete
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>
    </div>
  );
});

ConversationView.displayName = 'ConversationView';
