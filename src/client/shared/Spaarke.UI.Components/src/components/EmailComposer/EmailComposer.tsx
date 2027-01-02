/**
 * EmailComposer.tsx
 *
 * THE canonical email-composer engine (task 020, FR-12). The only React
 * component in Spaarke that knows email-send mechanics — every other
 * email-send UI (task 021 wrappers, and downstream W6 caller migrations)
 * mounts this engine, directly or via a thin wrapper. See ADR-045 and
 * `reference/r3-send-side-design.md` §5.
 *
 * Architecture:
 *   - `forwardRef<IEmailComposerHandle, IEmailComposerProps>` — hosts (wizards,
 *     dialogs, Code Pages) drive `validate()`/`send()`/`saveDraft()`/`getState()`
 *     via a `composerRef`, mirroring the `CreateRecordWizard`/`WizardShell`
 *     `useImperativeHandle` idiom already established in this shared lib.
 *   - Single `useReducer(emailComposerReducer, props, initialState)` — the
 *     ONLY engine-state store (task 020 constraint: no scattered `useState`
 *     for engine state; refs/transient UI state are the sanctioned exception).
 *   - Three `makeStyles` layout objects keyed on `mount` (page/dialog/inline) —
 *     variants differ in density/chrome only, not color/typography tokens
 *     (design §5.10).
 *   - No `@spaarke/auth` import (ADR-028) — `authenticatedFetch` is injected
 *     via props and forwarded into `sendCommunication()`.
 */
import * as React from 'react';
import { forwardRef, useImperativeHandle } from 'react';
import {
  Button,
  Dialog,
  DialogSurface,
  DialogTitle,
  DialogBody,
  DialogContent,
  DialogActions,
  Input,
  Textarea,
  Spinner,
  Link,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  Text,
  Tooltip,
  ToolbarButton,
  Menu,
  MenuButton,
  MenuTrigger,
  MenuPopover,
  MenuList,
  MenuItem,
  MenuItemRadio,
  MenuDivider,
  Popover,
  PopoverTrigger,
  PopoverSurface,
  makeStyles,
  shorthands,
  tokens,
  mergeClasses,
} from '@fluentui/react-components';
import {
  Attach20Regular,
  SearchRegular,
  Search20Regular,
  ChevronDown20Regular,
  ChevronUp20Regular,
  DocumentText20Regular,
  Sparkle20Regular,
  Add20Regular,
  ArrowMinimize16Regular,
  Dismiss16Regular,
  Briefcase16Regular,
  Emoji16Regular,
  TextGrammarWand16Regular,
} from '@fluentui/react-icons';
import type { CommunicationSendMode } from '../../services/communicationApi';
import { ModalWindowControls } from '../ModalWindowControls';

import { sendCommunication } from '../../services/communicationApi';
import { ConfirmModal, SprkModal } from '../SprkModal';
import {
  describeDraftSaveFailure,
  describeSendFailure,
  mayHaveBeenSent,
  toSendCommunicationError,
  toSendRequestError,
  type ISendFailureDescription,
} from './describeSendFailure';
import { EMAIL_BODY_TEXT, EmailBodyReviewError, describeOwnVersionKept } from './emailBodyReview';
import {
  DOCUMENT_LOGICAL_NAME,
  pickedDocumentToAttachmentItem,
  useComposerAttachments,
} from './useComposerAttachments';

import {
  BODY_REQUIRED_MESSAGE,
  emailComposerReducer,
  initialState,
  validateState,
  mapStateToSendRequest,
} from './EmailComposer.reducer';
import type {
  EmailComposerState,
  IAttachmentItem,
  IEmailComposerHandle,
  IEmailComposerProps,
  IComposerAttachmentSource,
  IPickedRecord,
  IUploadedLocalAttachment,
  IRecipient,
  IRecipientLookupResult,
  IRecipientLookupSkip,
  IEmailTemplateSummary,
  IEmailTemplateList,
  IEmailAiDraftAction,
  IValidationResult,
} from './EmailComposer.types';
import type { RichTextEditorRef } from '../RichTextEditor';
import type { InlineAiAction } from '../InlineAiToolbar';

import { useFocusReturn } from '../../utils/focusReturn';
import { isSafeHref, plainTextToHtml, toPlainText } from './composeOnlyText';
import { splitAtQuotedThread } from './quotedThread';
import { RecipientField } from './subcomponents/RecipientField';
import { BodyEditor } from './subcomponents/BodyEditor';
import { AttachmentList } from './subcomponents/AttachmentList';
import { AssociationChips } from './subcomponents/AssociationChips';
import { InternalOnlySwitch } from './subcomponents/InternalOnlySwitch';
import { ComposerActionBar } from './subcomponents/ComposerActionBar';
import { ComposerSendButton } from './subcomponents/ComposerSendButton';

// DOCUMENT_LOGICAL_NAME (a governed Document) now lives in useComposerAttachments.ts: the Attach menu's "Link
// documents" picks this type and ATTACHES it, so it's intentionally excluded from the record-search catalog (which
// inserts a body LINK for every other type). Owner UAT 2026-07-24.

// "From:" sender option labels (owner UAT 2026-07-30, item 3). The engine has NO current-user
// identity data source (context-agnostic, ADR-012), so the "user" option falls back to the
// host-supplied `fromMailbox` address when present, else a generic "My mailbox" label — see the
// report note on this gap. The Spaarke shared mailbox is a fixed, named destination.
const SHARED_MAILBOX_LABEL = 'Spaarke shared mailbox';
function userMailboxLabel(fromMailbox: string | undefined): string {
  return fromMailbox && fromMailbox.trim() ? fromMailbox : 'My mailbox';
}

// A host's template list in one shape (ontology task 189, #3806): a plain array is a complete list (the Xrm hosts);
// `{ templates, truncated }` comes from the BFF list, which stops at 500 templates.
function toTemplateList(result: IEmailTemplateSummary[] | IEmailTemplateList | null | undefined): IEmailTemplateList {
  if (Array.isArray(result)) return { templates: result, truncated: false };
  return { templates: result?.templates ?? [], truncated: result?.truncated === true };
}

// Whether the compose body has any real content (Wave E template picker) — HTML tags,
// &nbsp;, and whitespace don't count, so an "empty" editor (which serializes to <p><br></p>)
// reads as empty and a template applies without an overwrite prompt.
function isComposeBodyEmpty(body: string): boolean {
  return (
    (body || '')
      .replace(/<[^>]*>/g, '')
      .replace(/&nbsp;/g, '')
      .trim().length === 0
  );
}

// The words of a body, for "did the user change it": tags, &nbsp; and spacing are ignored, so the editor
// re-serializing a seeded body (or an empty one as <p><br></p>) never reads as a change.
// Style and script blocks are not words, and an entity is the character it stands for: the editor drops a quoted reply's
// <style> and writes `&quot;` back as `"`, which is not an edit (task 220 K3).
function bodyWords(body: string): string {
  return (body || '')
    .replace(/<(style|script)\b[^>]*>[\s\S]*?<\/\1\s*>/gi, ' ')
    .replace(/<[^>]*>/g, ' ')
    .replace(/&(nbsp|quot|apos|lt|gt|#\d+|#x[0-9a-f]+);/gi, (_m, name: string) => {
      const n = name.toLowerCase();
      if (n === 'nbsp') return ' ';
      if (n === 'quot') return '"';
      if (n === 'apos') return "'";
      if (n === 'lt') return '<';
      if (n === 'gt') return '>';
      const code = n.startsWith('#x') ? parseInt(n.slice(2), 16) : parseInt(n.slice(1), 10);
      return Number.isFinite(code) && code >= 0 && code <= 0x10ffff ? String.fromCodePoint(code) : ' ';
    })
    .replace(/&amp;/gi, '&')
    .replace(/\s+/g, ' ')
    .trim();
}

function recipientKeys(list: ReadonlyArray<{ email: string }>): string {
  return list.map(r => r.email.trim().toLowerCase()).join('\n');
}

// Whether closing now would lose something the user wrote (task 220, #2946): a recipient, the subject, the message
// text or the attachments differ from what the composer opened with. A host's pre-fill is not the user's work, so an
// untouched reply or seeded draft closes without asking. Mirrors RuleWizard's `hasWork(draft, initial)`.
function hasTypedWork(state: EmailComposerState, initial: EmailComposerState): boolean {
  if (state.readOnly) return false;
  return (
    recipientKeys(state.to) !== recipientKeys(initial.to) ||
    recipientKeys(state.cc) !== recipientKeys(initial.cc) ||
    recipientKeys(state.bcc) !== recipientKeys(initial.bcc) ||
    state.subject.trim() !== initial.subject.trim() ||
    bodyWords(state.body) !== bodyWords(initial.body) ||
    state.attachments.map(a => a.id).join('\n') !== initial.attachments.map(a => a.id).join('\n')
  );
}

// Default AI "sparkle" quick-actions (Wave E). Intent keys are stable + map to a server-side prompt
// (the label is UI-only). A host may override via `props.aiDraftActions`; the free-text "Enter prompt"
// action is always appended by the composer.
const DEFAULT_AI_DRAFT_ACTIONS: IEmailAiDraftAction[] = [
  { intent: 'reply', label: 'Draft a reply' },
  { intent: 'summarize', label: 'Summarize the thread' },
  { intent: 'concise', label: 'Make it concise' },
  { intent: 'formal', label: 'Formal tone' },
  { intent: 'friendly', label: 'Friendly tone' },
  { intent: 'grammar', label: 'Fix grammar & tone' },
];

// The intents that rewrite the person's own text. Any other can be about the quoted email: the AI gets the whole body.
const AI_REWRITE_INTENTS: ReadonlySet<string> = new Set(['concise', 'formal', 'friendly', 'grammar']);

const NO_DRAFT_MESSAGE = 'No draft was produced. Please try again.';

// Floating "select text → AI" toolbar actions (owner UAT item 5). These transform ONLY the
// highlighted text (the shared `InlineAiToolbar` appears above the selection; the result
// replaces the selection in place). Each `id` is the stable AI intent — the same server-side
// prompts as the whole-draft quick-actions above, applied to the selection instead of the body.
const EMAIL_INLINE_AI_ACTIONS: InlineAiAction[] = [
  { id: 'concise', label: 'Concise', icon: <ArrowMinimize16Regular />, description: 'Make the selection more concise' },
  {
    id: 'formal',
    label: 'Formal',
    icon: <Briefcase16Regular />,
    description: 'Rewrite the selection in a formal tone',
  },
  {
    id: 'friendly',
    label: 'Friendly',
    icon: <Emoji16Regular />,
    description: 'Rewrite the selection in a friendly tone',
  },
  {
    id: 'grammar',
    label: 'Fix grammar',
    icon: <TextGrammarWand16Regular />,
    description: 'Fix grammar & spelling in the selection',
  },
];

/**
 * Resolve the body link for the attachments the author toggled **Link** on. Runs at SEND: for each
 * `linkSelected` attachment that has a `documentId`, calls the host `onResolveShareLink(documentId)` and
 * overrides `linkUrl` with the returned URL — the Spaarke RECORD link (task 098, owner decision
 * 2026-10-05; never a file sharing link). When the host cannot produce one (null / throw) the link is
 * OMITTED (`linkUrl` cleared) rather than left at the prior internal SPE/Dataverse URL — the caller
 * reports it with {@link findUnresolvedLinks} so the author sees why. No handler → attachments
 * returned unchanged. Exported for unit tests. This lives here (not the pure reducer) because it
 * performs host I/O.
 */
export async function resolveAttachmentShareLinks(
  attachments: readonly IAttachmentItem[],
  onResolveShareLink: ((documentId: string) => Promise<string | null>) | undefined
): Promise<IAttachmentItem[]> {
  if (!onResolveShareLink) return attachments.slice();
  return Promise.all(
    attachments.map(async a => {
      if (a.linkSelected === true && a.documentId) {
        try {
          const url = await onResolveShareLink(a.documentId);
          if (url) return { ...a, linkUrl: url };
        } catch {
          /* fall through — omitted below, reported to the author by the caller */
        }
        return { ...a, linkUrl: undefined };
      }
      return a;
    })
  );
}

/**
 * The attachments the author toggled **Link** on whose link could not be produced (still `linkSelected`
 * but no `linkUrl` after {@link resolveAttachmentShareLinks}). Empty when every requested link resolved.
 */
export function findUnresolvedLinks(resolved: readonly IAttachmentItem[]): IAttachmentItem[] {
  return resolved.filter(a => a.linkSelected === true && !!a.documentId && !a.linkUrl);
}

// ---------------------------------------------------------------------------
// Attachment source defaults
// ---------------------------------------------------------------------------

// NOTE: `mapStateToSendRequest` now lives in `EmailComposer.reducer.ts` (moved
// there by email-r4 task 104); it is imported above. R3 task 020's `threadId`
// argument was re-applied to that reducer copy during the origin/master merge.
function defaultAttachmentSources(
  attachmentSources: IComposerAttachmentSource[] | undefined,
  wizardContext: IEmailComposerProps['wizardContext']
): IComposerAttachmentSource[] {
  if (attachmentSources) return attachmentSources;
  return wizardContext
    ? [{ kind: 'wizard' }, { kind: 'related' }, { kind: 'local' }, { kind: 'spe' }]
    : [{ kind: 'local' }, { kind: 'related' }, { kind: 'spe' }];
}

/** Escape a plain string for safe interpolation into HTML (record-link label/href). */
function escapeHtml(value: string): string {
  return value.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
}

// ---------------------------------------------------------------------------
// Styles — three mount variants (design §5.10). Layout density/chrome only;
// all share the same Fluent semantic tokens (dark mode passes through the
// host FluentProvider — no hardcoded colors anywhere in this file).
// ---------------------------------------------------------------------------

const useStyles = makeStyles({
  // Shared across all mounts.
  base: {
    // border-box so `width:100%` + padding fits the host container (the PCF/Dataverse
    // host has no global border-box reset; without this the padded page mount overflowed
    // its modal and got clipped on the left — owner UAT round 5).
    boxSizing: 'border-box',
    width: '100%',
    maxWidth: '100%',
    overflowX: 'hidden',
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalM,
    color: tokens.colorNeutralForeground1,
    backgroundColor: tokens.colorNeutralBackground1,
    // Programmatic focus target on mode transitions (NFR-03) — visible ring
    // via token, invisible otherwise (root is not in the normal tab order).
    ':focus-visible': {
      outlineStyle: 'solid',
      outlineWidth: tokens.strokeWidthThick,
      outlineColor: tokens.colorBrandStroke1,
    },
  },
  section: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
  },
  // Window controls (maximize + close) cluster on the LEFT, title beside them (owner UAT
  // 2026-07-30, item 11 — "upper-left, next to the X close").
  header: {
    display: 'flex',
    flexDirection: 'row',
    alignItems: 'center',
    // Title on the left, window-controls cluster pushed to the upper-RIGHT
    // (owner UAT 2026-07-30 R2 item 8 — corrected 2026-07-31: the maximize
    // button belongs in the upper-right corner, Outlook-style, not the left).
    justifyContent: 'space-between',
    gap: tokens.spacingHorizontalS,
  },
  headerActions: {
    display: 'flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalXXS,
  },
  // Dialog/page header title (owner UAT 2026-07-30, item 10): 18px. No token lands exactly on
  // 18px (base ramp is 16/20/24), so an explicit px is used per ADR-021's "explicit px only
  // when no token matches" carve-out; color/weight stay token-driven.
  headerTitle: {
    fontSize: '18px',
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1,
  },
  // "From:" row (owner UAT 2026-07-30, item 3): an Outlook-style sender line ABOVE To/Cc.
  fromRow: {
    display: 'flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalS,
  },
  // Label box — visually matches the To/Cc label boxes (RecipientField `labelBox`).
  labelBox: {
    display: 'inline-flex',
    alignItems: 'center',
    justifyContent: 'center',
    flexShrink: 0,
    minWidth: '44px',
    paddingTop: tokens.spacingVerticalXS,
    paddingBottom: tokens.spacingVerticalXS,
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
    ...shorthands.border(tokens.strokeWidthThin, 'solid', tokens.colorNeutralStroke1),
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground1,
    color: tokens.colorNeutralForeground2,
    fontSize: tokens.fontSizeBase300,
  },
  // The sender value cell — a subtle menu button (choice) or plain text (fixed sender).
  fromValue: {
    flexGrow: 1,
    minWidth: 0,
    display: 'flex',
    alignItems: 'center',
  },
  fromStaticText: {
    color: tokens.colorNeutralForeground1,
    fontSize: tokens.fontSizeBase300,
  },
  // "From:" label — plain inline text (NOT a boxed button), Segoe UI 14px semibold, to match the
  // reading-pane "From:" line (owner UAT 2026-07-30 R2 item 9). Token-only so both themes resolve
  // (ADR-021). No `fontFamily` — Segoe UI is Fluent's default family.
  fromLabel: {
    flexShrink: 0,
    fontSize: tokens.fontSizeBase300,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1,
  },
  bccToggleRow: {
    display: 'flex',
    justifyContent: 'flex-end',
  },
  // Section label — standard Segoe UI 14px semibold, neutral foreground 1 (UI-DESIGN-STANDARDS
  // section-header spec; owner UAT 2026-07-24). Token-only so both themes resolve (ADR-021).
  sectionLabel: {
    fontSize: tokens.fontSizeBase300,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1,
  },
  // "Related to" body — owner UAT 2026-07-30 (item 8): the label, chips, AND the "Link another
  // record" affordance flow on ONE wrapping row (not stacked in a column), so the link reads as a
  // sibling of the chips inline with the label.
  relatedRow: {
    display: 'flex',
    flexDirection: 'row',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: tokens.spacingHorizontalS,
  },
  // The label + chevron collapse toggle — a clickable cluster that sits at the head of the
  // wrapping row.
  relatedToggle: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalXS,
    cursor: 'pointer',
    paddingTop: tokens.spacingVerticalXS,
    paddingBottom: tokens.spacingVerticalXS,
  },
  // "Link another record" tile — the ONLY way to relate an email now that the connector
  // toolbar icon is gone (item 11). Non-bold label + leading search icon; bordered box that
  // matches the reading-pane resolver's link tile. Font normalized to Segoe UI 12px
  // (`fontSizeBase200`) with `fontFamily: 'inherit'` so it reads as a SIBLING of the chips —
  // a native <button> otherwise falls back to the UA font (Arial) at a larger size (owner UAT
  // 2026-07-30, item 8). Token-only so both themes resolve (ADR-021).
  linkTile: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalXS,
    paddingTop: tokens.spacingVerticalXS,
    paddingBottom: tokens.spacingVerticalXS,
    paddingLeft: tokens.spacingHorizontalS,
    paddingRight: tokens.spacingHorizontalS,
    borderRadius: tokens.borderRadiusMedium,
    border: `${tokens.strokeWidthThin} dashed ${tokens.colorNeutralStroke1}`,
    backgroundColor: 'transparent',
    color: tokens.colorNeutralForeground2,
    fontFamily: 'inherit',
    fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightRegular,
    cursor: 'pointer',
    ':hover': {
      backgroundColor: tokens.colorNeutralBackground1Hover,
      color: tokens.colorNeutralForeground1,
    },
  },
  // Trailing controls placed into the RichTextEditor toolbar slot (record search / template / AI).
  // Kept visually grouped at the toolbar's trailing end.
  toolbarSlot: {
    display: 'flex',
    alignItems: 'center',
    gap: '2px',
  },
  // Vertical "|" separator between the attach/record-link group and the template/AI group
  // (owner UAT 2026-08-03 R5 item 3). `alignSelf: stretch` sizes it to the toolbar row height.
  toolbarDivider: {
    flexShrink: 0,
    width: '1px',
    alignSelf: 'stretch',
    marginTop: tokens.spacingVerticalXS,
    marginBottom: tokens.spacingVerticalXS,
    marginLeft: tokens.spacingHorizontalXS,
    marginRight: tokens.spacingHorizontalXS,
    backgroundColor: tokens.colorNeutralStroke2,
  },
  // AI "Draft with AI" inline Popover (owner UAT 2026-08-03 R5 item 5): a titled
  // free-text prompt over an actions row ("+" quick responses on the left, Generate/
  // Cancel on the right). Fluent v9 semantic tokens only (ADR-021).
  aiPopover: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    minWidth: '320px',
    maxWidth: '420px',
  },
  aiPromptInput: {
    width: '100%',
  },
  aiPopoverActions: {
    display: 'flex',
    flexDirection: 'row',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: tokens.spacingHorizontalS,
  },
  aiPopoverButtons: {
    display: 'flex',
    flexDirection: 'row',
    alignItems: 'center',
    gap: tokens.spacingHorizontalS,
  },
  liveRegion: {
    position: 'absolute',
    width: '1px',
    height: '1px',
    overflow: 'hidden',
    clip: 'rect(0 0 0 0)',
  },

  // Extra breathing room between the recipients block (Bcc line) and Subject (#1).
  subjectSpacer: {
    marginTop: tokens.spacingVerticalS,
  },

  // `page` — fills the full host container (owner UAT round 4: the composer must fill
  // the modal, not shrink-to-content and center). `height: 100%` + the flex layout
  // gives pinned header / fields / flex-grow message editor (its own shared scroll) /
  // pinned footer. NO margin:auto / maxWidth — those made the composer collapse to
  // content width inside the flex dialog body.
  page: {
    height: '100%',
    minHeight: 0,
    width: '100%',
    paddingTop: tokens.spacingVerticalL,
    paddingBottom: tokens.spacingVerticalL,
    paddingLeft: tokens.spacingHorizontalXXL,
    paddingRight: tokens.spacingHorizontalXXL,
  },

  // `dialog` — fills the host dialog width + height for the pinned layout.
  dialog: {
    height: '100%',
    minHeight: 0,
    width: '100%',
    paddingTop: tokens.spacingVerticalM,
    paddingBottom: tokens.spacingVerticalM,
    paddingLeft: tokens.spacingHorizontalL,
    paddingRight: tokens.spacingHorizontalL,
  },

  // `inline` — no chrome; fills the wizard step container; wizard owns
  // heading + navigation, so no header/action-bar padding here.
  inline: {
    width: '100%',
  },

  // Failed send / Save Draft dialog body: the message, then the support reference.
  failureBody: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalM,
  },
  failureLinks: {
    margin: 0,
    paddingLeft: tokens.spacingHorizontalXL,
    overflowWrap: 'anywhere',
  },
  failureReference: {
    color: tokens.colorNeutralForeground3,
    userSelect: 'text',
  },
});

// ---------------------------------------------------------------------------
// EmailComposer (exported — forwardRef)
// ---------------------------------------------------------------------------

export const EmailComposer = forwardRef<IEmailComposerHandle, IEmailComposerProps>((props, ref) => {
  const styles = useStyles();
  const [state, dispatch] = React.useReducer(emailComposerReducer, props, initialState);

  // Ref mirror so the imperative handle always reads current state without
  // recreating validate/send/saveDraft/getState on every keystroke.
  const stateRef = React.useRef(state);
  stateRef.current = state;
  // What the composer opened with (the host's pre-fill), for "would closing lose the user's work" (task 220).
  const openedWithRef = React.useRef(state);

  const showAssociations = props.showAssociations ?? true;
  const associationsRemovable = props.associationsRemovable ?? true;
  const showBcc = props.showBcc ?? true;
  const showInternalOnly = props.showInternalOnly ?? true;
  const attachmentSources = React.useMemo(
    () => defaultAttachmentSources(props.attachmentSources, props.wizardContext),
    [props.attachmentSources, props.wizardContext]
  );
  const showSendModeRadio = props.sendMode === undefined;
  // The top "From:" row offers the sender choice whenever the host hasn't fixed `sendMode`
  // and the composer is editable (owner UAT 2026-07-30, item 3).
  const showSenderChoice = showSendModeRadio && !state.readOnly;

  // Bcc is hidden by default (owner UAT mockup 2026-07-22 shows To/Cc only); a small
  // "Bcc" toggle reveals it, and it auto-reveals when the field already carries values.
  const [showBccToggle, setShowBccToggle] = React.useState(false);
  const bccVisible = showBcc && (showBccToggle || state.bcc.length > 0);

  // Imperative handle to the HTML body editor — used to insert a record link AT THE CURSOR
  // (owner UAT 2026-07-24) rather than appending to the end. Null in plain-text mode.
  const bodyEditorRef = React.useRef<RichTextEditorRef>(null);
  // The local-file picker input, its pick-time rejections and the upload/discard pipeline come from the shared
  // `useComposerAttachments` hook (called below, once `sentOrMaybeSentRef` exists); the conversation compose bar runs
  // the same hook. The trigger lives in the Attach menu beside the Attachments heading (owner UAT 2026-07-24, task 197).
  // Related-to section defaults expanded (shows what the email is associated to); Attachments
  // defaults collapsed (owner UAT 2026-07-24 — the latter is owned by AttachmentList).
  const [relatedCollapsed, setRelatedCollapsed] = React.useState(false);
  // Single-primary "Related to" model (owner UAT 2026-07-30, item 8): a freshly-picked record is
  // NOT appended silently — it is held here pending a "set as primary regarding?" confirmation.
  // Non-null → the replace-confirm Dialog is open. Confirming promotes it to associations[0].

  // Compose template picker (Wave E, owner UAT 2026-07-30). Templates load lazily when the
  // menu opens; picking one whose apply would overwrite existing subject/body prompts a confirm.
  const [templates, setTemplates] = React.useState<IEmailTemplateSummary[] | null>(null);
  // True when the host's list stopped at its limit (the BFF list caps at 500, task 189): the picker says so.
  const [templatesTruncated, setTemplatesTruncated] = React.useState(false);
  const [templatesLoading, setTemplatesLoading] = React.useState(false);
  // A LIST failure stays inside the (open) menu; a failed APPLY (render) is shown outside it, in a dismissible bar, because
  // the menu has closed by then and the next open clears the list error. Cleared by the next successful apply or by dismiss.
  const [templateError, setTemplateError] = React.useState<string | null>(null);
  const [templateApplyError, setTemplateApplyError] = React.useState<string | null>(null);
  const [pendingTemplateId, setPendingTemplateId] = React.useState<string | null>(null);

  // AI "sparkle" draft (Wave E). `aiDrafting` disables the sparkle while a completion is in
  // flight. The sparkle is an inline Popover: a free-text prompt (type directly + Generate)
  // plus a "+" quick-responses menu — all WHOLE-DRAFT. Selection transforms live in the
  // separate floating `InlineAiToolbar` that appears over a text highlight (owner UAT item 5).
  const [aiDrafting, setAiDrafting] = React.useState(false);
  const [aiNotice, setAiNotice] = React.useState<string | null>(null);
  const [aiMenuOpen, setAiMenuOpen] = React.useState(false);
  const [aiPromptText, setAiPromptText] = React.useState('');
  const aiPromptInputRef = React.useRef<HTMLTextAreaElement>(null);

  // Record lookup (owner UAT round 5, RegardingResolver pattern): a document pick attaches
  // (Attach/Link per row); any other record type is inserted as a link in the message body
  // AT THE CURSOR (owner UAT 2026-07-24 — HTML mode via the editor's insertAtCursor; plain
  // text appends since the textarea has no cursor handle here).
  const handleRecordPicked = React.useCallback((picked: IPickedRecord) => {
    if (picked.entityType === DOCUMENT_LOGICAL_NAME) {
      dispatch({ type: 'ADD_ATTACHMENT', item: pickedDocumentToAttachmentItem(picked) });
      return;
    }
    if (!picked.url || !isSafeHref(picked.url)) return;
    const cur = stateRef.current;
    const label = picked.name || 'record';
    if (cur.bodyFormat === 'HTML' && bodyEditorRef.current) {
      // Insert at the caret; the editor's onChange propagates the new HTML into state.body.
      bodyEditorRef.current.insertAtCursor(`<a href="${escapeHtml(picked.url)}">${escapeHtml(label)}</a>`, 'html');
      return;
    }
    const nextBody =
      cur.bodyFormat === 'HTML'
        ? `${cur.body}<p><a href="${escapeHtml(picked.url)}">${escapeHtml(label)}</a></p>`
        : `${cur.body}${cur.body ? '\n' : ''}${label}: ${picked.url}`;
    dispatch({ type: 'SET_FIELD', field: 'body', value: nextBody });
  }, []);

  const mountedRef = React.useRef(true);
  React.useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  // Focus return after a host lookup (task 199; the shared helper is in utils/focusReturn.ts since task 200). The
  // platform lookup pane hands focus back to whatever opened the surrounding dialog (a grid link behind the wizard)
  // when it closes, so a keyboard user is lost. Once the lookup settles (pick, cancel or failure) take focus back to
  // the button that started it; skip when the composer unmounted or focus is already inside it (a host or the user put
  // it there on purpose); fall back to the composer root when the trigger is gone or disabled. The document comes from
  // the composer's own ownerDocument, so an iframe-hosted composer (Find Similar -> Document Relationship Viewer ->
  // Email) uses its own frame. ONE wrapper for every lookup path (recipients, Link a record, Link documents, record search).
  const returnFocus = useFocusReturn({
    getRoot: () => rootRef.current,
    getFallback: () => rootRef.current,
  });
  const withLookupFocusReturn = React.useCallback(
    <T,>(trigger: HTMLElement | null | undefined, run: () => Promise<T>): Promise<T> =>
      run().then(
        value => {
          returnFocus(trigger);
          return value;
        },
        err => {
          returnFocus(trigger);
          throw err;
        }
      ),
    [returnFocus]
  );

  // Recipient picks the host could not turn into an address (a deleted or inaccessible record, a record with no email
  // address): the host reports them on the lookup result's `skipped` list and the composer shows each as one warning
  // line, instead of dropping the pick silently. A settled pick replaces the notice (an empty list clears it); a
  // cancel leaves it; any later edit of To/Cc/Bcc clears it. The pick's own `onChange` runs in microtasks right after
  // the lookup settles, so `recipientPickRef` holds the "this change is the pick" flag until the next macrotask.
  // A lookup that itself failed (the platform pane did not open, the host threw) shows one line of its own; the
  // RecipientField still logs the error. It clears the same way the skipped-pick lines do.
  const [recipientNotice, setRecipientNotice] = React.useState<IRecipientLookupSkip[]>([]);
  const [recipientLookupFailed, setRecipientLookupFailed] = React.useState(false);
  const recipientPickRef = React.useRef(false);
  const onLookupRecipients = props.onLookupRecipients;
  const lookupRecipients = React.useCallback(
    (field: 'to' | 'cc' | 'bcc') => async (): Promise<IRecipient[] | null> => {
      let result: IRecipient[] | null;
      try {
        result = await onLookupRecipients!(field);
      } catch (err) {
        if (mountedRef.current) {
          setRecipientNotice([]);
          setRecipientLookupFailed(true);
        }
        throw err;
      }
      if (result && mountedRef.current) {
        setRecipientLookupFailed(false);
        setRecipientNotice((result as IRecipientLookupResult).skipped ?? []);
        recipientPickRef.current = true;
        window.setTimeout(() => {
          recipientPickRef.current = false;
        }, 0);
      }
      return result;
    },
    [onLookupRecipients]
  );
  const changeRecipients = React.useCallback((field: 'to' | 'cc' | 'bcc', value: IRecipient[]) => {
    if (!recipientPickRef.current) {
      setRecipientNotice(prev => (prev.length > 0 ? [] : prev));
      setRecipientLookupFailed(false);
    }
    dispatch({ type: 'SET_RECIPIENTS', field, value });
  }, []);

  // "Link another record" → pick a record via the host polymorphic picker and APPEND it to the
  // in-memory "Related to" list (owner UAT 2026-07-31). No record exists yet in compose/reply/
  // forward, so associations are held in reducer state and ride the send payload; the user can add
  // SEVERAL and remove any (the chip ×). `ADD_ASSOCIATION` dedups on entityType+entityId. The BFF
  // maps associations[0] as the primary regarding at send time (CLIENT-ONLY ordering). No
  // replace-confirm — adding is additive, not a single-primary swap.
  const onAddRelationship = props.onAddRelationship;
  const handleAddRelationship = React.useCallback(
    (e: React.MouseEvent<HTMLButtonElement>) => {
      if (!onAddRelationship) return;
      const trigger = e.currentTarget;
      setRelatedCollapsed(false);
      void withLookupFocusReturn(trigger, onAddRelationship)
        .then(picked => {
          if (!picked) return;
          dispatch({
            type: 'ADD_ASSOCIATION',
            association: {
              entityType: picked.entityType,
              entityId: picked.id,
              entityName: picked.name,
              entityUrl: picked.url,
            },
          });
        })
        .catch(err => console.warn('[EmailComposer] add relationship failed:', err));
    },
    [onAddRelationship, withLookupFocusReturn]
  );

  // ── Attach-on-compose: local-file → Document resolution (task 042 / FR-20) ──
  // A picked local file (already passed the CHAT-ATTACHMENT-POLICY 25 MB + MIME
  // gate in AttachmentList) is uploaded to a governed sprk_document via the
  // host-injected `onUploadLocalAttachment`, then patched with its `documentId`
  // so it flows into the EXISTING send path (ADR-045 — no new send/upload path).
  // Absent resolver → local picks stay display-only (pre-task-042 behavior). The pipeline is the shared
  // `useComposerAttachments` hook, called below.
  // The "Email not sent" / "Draft not saved" dialog (owner decision 2026-10-09: a failed send is
  // never silent). Transient UI state, not engine state. Non-null → the dialog is open.
  const [failureNotice, setFailureNotice] = React.useState<ISendFailureDescription | null>(null);
  // The last notice shown, so the dialog keeps its text while it animates closed.
  const lastFailureNoticeRef = React.useRef<ISendFailureDescription | null>(null);
  if (failureNotice) lastFailureNoticeRef.current = failureNotice;
  const shownFailureNotice = failureNotice ?? lastFailureNoticeRef.current;
  const closeFailureNotice = React.useCallback(() => {
    setFailureNotice(null);
    // Back to the composer (the draft is still there). Fluent restores focus to the element that had
    // it when the dialog opened when it can; fall back to the composer root when that element is gone.
    window.setTimeout(() => {
      const root = rootRef.current;
      if (root && !root.contains(document.activeElement)) root.focus();
    }, 0);
  }, []);

  // ── Session uploads (task 220, #2813) ──────────────────────────────────────
  // A document this composer uploaded carries the delete the upload handed back on its item (`discard`, also kept when
  // a compose-only step restores the item). Only those are ever deleted: a document picked from existing records (or
  // passed in by the host) has no delete. Every delete goes through `uploadDiscard.ts` (at most once; never one a
  // Finish send kept).
  // Documents a send attempt carried while its outcome was unknown or may have delivered the email: never deleted
  // (a sent email's `sprk_communicationattachment` row is RemoveLink on document delete — it would be silently
  // unlinked, not refused). An attempt that provably sent nothing releases its documents again. A draft save keeps
  // what it carried here too: the saved draft may name them.
  const sentOrMaybeSentRef = React.useRef(new Set<string>());
  // Set once a send succeeded: closing afterwards neither asks "Discard this email?" nor deletes anything.
  const deliveredRef = React.useRef(false);
  // Set once an attempt may have sent the email: the discard prompt then no longer says it "will not be sent".
  const maybeSentRef = React.useRef(false);
  // The picker, file gate, upload and discard pipeline is the shared `useComposerAttachments` hook (the conversation
  // compose bar runs the same one); the list itself stays in this composer's reducer. A local file whose upload was
  // still running when the user removed it or abandoned the draft has its document deleted when the upload arrives.
  const {
    fileInputRef,
    openFilePicker,
    resolvingIds,
    uploadError,
    pickErrors,
    handleFilesPicked: handleLocalFilesPicked,
    removeAttachment: handleRemoveAttachment,
    discardAttachmentUpload: runDiscard,
    abandonPendingUpload,
  } = useComposerAttachments({
    items: state.attachments,
    addItem: React.useCallback((item: IAttachmentItem) => dispatch({ type: 'ADD_ATTACHMENT', item }), []),
    removeItem: React.useCallback((id: string) => dispatch({ type: 'REMOVE_ATTACHMENT', id }), []),
    resolveItem: React.useCallback(
      (id: string, res: IUploadedLocalAttachment) =>
        dispatch({
          type: 'RESOLVE_ATTACHMENT_DOCUMENT',
          id,
          documentId: res.documentId,
          driveItemId: res.driveItemId,
          linkUrl: res.linkUrl,
          discard: res.discard,
        }),
      []
    ),
    onUploadLocalAttachment: props.onUploadLocalAttachment,
    isKept: React.useCallback((documentId: string) => sentOrMaybeSentRef.current.has(documentId), []),
  });

  // ── RTF toolbar slot (owner UAT 2026-07-24) ────────────────────────────────
  // The attachment / record-lookup / connector actions live INLINE in the RichTextEditor
  // toolbar (a divider precedes them; see ToolbarPlugin). Built here so they have access to
  // dispatch, the file input, the editor ref (insert-at-cursor), and the host callbacks.
  const canAddLocal = !state.readOnly && attachmentSources.some(s => s.kind === 'local');
  const canLinkDocument = !state.readOnly && !!props.onLookupRecord;
  // Record search excludes Document (owner UAT 2026-07-24): documents are attached via the
  // the Attach menu's "Link documents"; every other catalog type inserts a body link.
  const recordSearchCatalog = React.useMemo(
    () => (props.recordLookupCatalog ?? []).filter(t => t.logicalName !== DOCUMENT_LOGICAL_NAME),
    [props.recordLookupCatalog]
  );
  const showRecordSearch = !state.readOnly && recordSearchCatalog.length > 0 && !!props.onLookupRecord;
  // Owner UAT 2026-07-30 (item 11): the connector toolbar icon is REMOVED. Relating an email to
  // a record now happens via the "Link another record" tile inside the "Related to" section (item 10).
  const canLinkRecord = !state.readOnly && !!props.onAddRelationship;

  // The buttons whose menus start a record lookup; the menu item itself unmounts on close, so focus
  // returns to the menu's trigger button (task 199).
  const attachButtonRef = React.useRef<HTMLButtonElement>(null);
  const recordSearchButtonRef = React.useRef<HTMLButtonElement>(null);

  const runDocumentLink = React.useCallback(() => {
    const onLookupRecord = props.onLookupRecord;
    if (!onLookupRecord) return;
    void withLookupFocusReturn(attachButtonRef.current, () => onLookupRecord(DOCUMENT_LOGICAL_NAME))
      .then(picked => {
        if (picked) handleRecordPicked(picked);
      })
      .catch(err => console.warn('[EmailComposer] record lookup failed:', err));
  }, [props.onLookupRecord, handleRecordPicked, withLookupFocusReturn]);

  const runRecordSearch = React.useCallback(
    (logicalName: string) => {
      const onLookupRecord = props.onLookupRecord;
      if (!onLookupRecord) return;
      void withLookupFocusReturn(recordSearchButtonRef.current, () => onLookupRecord(logicalName))
        .then(picked => {
          if (picked) handleRecordPicked(picked);
        })
        .catch(err => console.warn('[EmailComposer] record lookup failed:', err));
    },
    [props.onLookupRecord, handleRecordPicked, withLookupFocusReturn]
  );

  // ── Template picker (Wave E) ───────────────────────────────────────────────
  // The toolbar template button renders only when the host supplies BOTH the list + render
  // callbacks and the composer is editable. Applying a template REPLACES subject + body
  // (mirrors Outlook "Apply template"); the field codes are merged server-side against the
  // confirmed primary regarding (`associations[0]`).
  const showTemplatePicker = !state.readOnly && !!props.onListEmailTemplates && !!props.onRenderEmailTemplate;

  const loadTemplates = React.useCallback(() => {
    const list = props.onListEmailTemplates;
    if (!list) return;
    setTemplatesLoading(true);
    setTemplateError(null);
    void list()
      .then(result => {
        const { templates: items, truncated } = toTemplateList(result);
        setTemplates(items);
        setTemplatesTruncated(truncated);
      })
      .catch(() => setTemplateError('Could not load templates.'))
      .finally(() => setTemplatesLoading(false));
  }, [props.onListEmailTemplates]);

  const applyTemplate = React.useCallback(
    (templateId: string) => {
      const render = props.onRenderEmailTemplate;
      if (!render) return;
      const primary = stateRef.current.associations[0];
      void render({
        templateId,
        regardingEntityType: primary?.entityType,
        regardingRecordId: primary?.entityId,
      })
        .then(result => {
          if (!result) return;
          dispatch({ type: 'SET_BODY_FORMAT', value: result.isHtml ? 'HTML' : 'PlainText' });
          dispatch({ type: 'SET_FIELD', field: 'subject', value: result.subject ?? '' });
          dispatch({ type: 'SET_FIELD', field: 'body', value: result.body ?? '' });
          setTemplateApplyError(null);
        })
        .catch(() => setTemplateApplyError('Could not apply the template.'));
    },
    [props.onRenderEmailTemplate]
  );

  const handleTemplatePick = React.useCallback(
    (templateId: string) => {
      const hasContent = stateRef.current.subject.trim().length > 0 || !isComposeBodyEmpty(stateRef.current.body);
      if (hasContent) {
        setPendingTemplateId(templateId);
      } else {
        applyTemplate(templateId);
      }
    },
    [applyTemplate]
  );

  const confirmTemplate = React.useCallback(() => {
    if (pendingTemplateId) applyTemplate(pendingTemplateId);
    setPendingTemplateId(null);
  }, [pendingTemplateId, applyTemplate]);
  const cancelTemplate = React.useCallback(() => setPendingTemplateId(null), []);

  // ── AI "sparkle" draft (Wave E) ────────────────────────────────────────────
  // Rendered only when the host wires `onDraftWithAi` and the composer is editable. The engine passes
  // the CURRENT body/subject; the host builds the prompt + calls the BFF; the returned text REPLACES the
  // body (the user explicitly invoked a draft). A short in-flight guard prevents double-submits.
  // On a reply/forward the quoted email stays below the returned text, as it stands in the editor. A rewrite works on the
  // text above it. Every other action sends it along, and the returned text ends where the quote starts in it, if it does.
  // When the quote's first block is not in the body (taken out, changed, or the body came from a template), the whole body
  // goes out and is replaced.
  const showSparkle = !state.readOnly && !!props.onDraftWithAi;
  const aiDraftActions = props.aiDraftActions ?? DEFAULT_AI_DRAFT_ACTIONS;

  const runAiDraft = React.useCallback(
    (intent: string, opts?: { userInstruction?: string; selectionText?: string }) => {
      const draft = props.onDraftWithAi;
      if (!draft) return;
      const selectionText = opts?.selectionText?.trim();
      // Only scope to the selection in HTML mode — that's where Lexical retains the range
      // we can replace via insertAtCursor (the plain textarea exposes no selection here).
      const scopeToSelection = !!selectionText && stateRef.current.bodyFormat === 'HTML' && !!bodyEditorRef.current;
      const splitBody = () => {
        const { body, bodyFormat, quotedThread } = stateRef.current;
        return scopeToSelection ? null : splitAtQuotedThread(body, bodyFormat, quotedThread);
      };
      const parts = splitBody();
      const ownText = parts && AI_REWRITE_INTENTS.has(intent) ? parts.above : null;
      const sendsQuote = parts !== null && ownText === null;
      setAiMenuOpen(false);
      if (ownText === '') {
        // Nothing to rewrite.
        setAiNotice(BODY_REQUIRED_MESSAGE);
        return;
      }
      setAiDrafting(true);
      setAiNotice(null);
      const isHtml = stateRef.current.bodyFormat === 'HTML';
      void draft({
        intent,
        userInstruction: opts?.userInstruction,
        // Selection-scoped actions transform ONLY the selected text.
        currentBody: scopeToSelection ? (selectionText as string) : (ownText ?? stateRef.current.body),
        isHtml,
        subject: stateRef.current.subject,
      })
        .then(result => {
          if (!result || !result.text) {
            setAiNotice(NO_DRAFT_MESSAGE);
            return;
          }
          const resultIsHtml = result.isHtml ?? isHtml;
          const answer = sendsQuote
            ? splitAtQuotedThread(result.text, resultIsHtml ? 'HTML' : 'PlainText', stateRef.current.quotedThread)
            : null;
          const text = answer ? answer.above : result.text;
          if (!text) {
            // Only the quote came back: the body stays as it is.
            setAiNotice(NO_DRAFT_MESSAGE);
            return;
          }
          if (scopeToSelection) {
            // Replace the retained editor selection with the transformed text (leaves the
            // rest of the draft untouched). The editor's onChange propagates the new body.
            bodyEditorRef.current?.insertAtCursor(text, resultIsHtml ? 'html' : 'text');
          } else {
            // The quote is read again: it can have been edited or taken out while the AI was writing.
            const bodyIsHtml = stateRef.current.bodyFormat === 'HTML';
            let quoted = parts ? splitBody()?.quoted : undefined;
            if (quoted && resultIsHtml !== bodyIsHtml) {
              quoted = resultIsHtml ? plainTextToHtml(quoted) : toPlainText(quoted, 'HTML');
            }
            const nextBody = quoted ? `${text}${resultIsHtml ? '<p></p>' : '\n\n'}${quoted}` : text;
            dispatch({ type: 'SET_BODY_FORMAT', value: resultIsHtml ? 'HTML' : 'PlainText' });
            dispatch({ type: 'SET_FIELD', field: 'body', value: nextBody });
          }
          if (result.formattingLeftOut) setAiNotice('Some formatting was left out of the draft.');
        })
        .catch(() => setAiNotice('AI drafting is unavailable right now.'))
        .finally(() => setAiDrafting(false));
    },
    [props.onDraftWithAi]
  );

  const submitAiPrompt = React.useCallback(() => {
    const instruction = aiPromptText.trim();
    if (!instruction) return;
    setAiPromptText('');
    runAiDraft('custom', { userInstruction: instruction });
  }, [aiPromptText, runAiDraft]);

  // Floating "select text → AI" toolbar (owner UAT item 5): transform ONLY the highlighted
  // text via runAiDraft's selection-scoped path (replaces the selection in place). The shared
  // `InlineAiToolbar` + `useInlineAiToolbar` (BodyEditor) drive show/position; this only runs.
  const handleInlineAiAction = React.useCallback(
    (action: InlineAiAction, selectedText: string) => {
      const text = selectedText.trim();
      if (!text) return;
      runAiDraft(action.id, { selectionText: text });
    },
    [runAiDraft]
  );

  // Sparkle Popover open/close: clear any prior error and focus the prompt on open. Selection
  // transforms now live in the floating InlineAiToolbar above the selection, so the popover's
  // quick actions always apply to the WHOLE draft.
  const handleAiMenuOpenChange = React.useCallback((open: boolean) => {
    if (open) setAiNotice(null);
    setAiMenuOpen(open);
  }, []);

  React.useEffect(() => {
    if (!aiMenuOpen) return;
    const t = window.setTimeout(() => aiPromptInputRef.current?.focus(), 0);
    return () => window.clearTimeout(t);
  }, [aiMenuOpen]);

  // Attach menu (owner dev recheck 2026-11-18, task 197): the trigger sits beside the
  // "Attachments" heading — styled like the "Link a record" tile — in BOTH rich and plain-text
  // modes (it used to be the RTF toolbar paperclip, so plain text could not attach). Same menu
  // items and handlers as before; absent when the host can neither add local files nor link
  // documents.
  const attachMenu =
    canAddLocal || canLinkDocument ? (
      <Menu positioning="below-start">
        <MenuTrigger disableButtonEnhancement>
          <button type="button" className={styles.linkTile} ref={attachButtonRef}>
            <Attach20Regular />
            <span>Attach</span>
          </button>
        </MenuTrigger>
        <MenuPopover>
          <MenuList>
            {canAddLocal && <MenuItem onClick={openFilePicker}>Add files</MenuItem>}
            {canLinkDocument && <MenuItem onClick={runDocumentLink}>Link documents</MenuItem>}
          </MenuList>
        </MenuPopover>
      </Menu>
    ) : undefined;

  const toolbarSlot =
    showRecordSearch || showTemplatePicker || showSparkle ? (
      <div className={styles.toolbarSlot}>
        {showRecordSearch && (
          // Leads the trailing toolbar group. The section-leading divider is supplied once by
          // ToolbarPlugin, separating this whole group from the editor controls. (The attach
          // paperclip moved beside the Attachments heading — task 197.)
          <Menu positioning="below-end">
            <MenuTrigger disableButtonEnhancement>
              <Tooltip content="Insert a link to a record" relationship="label">
                <ToolbarButton ref={recordSearchButtonRef} icon={<SearchRegular />} aria-label="Insert record link" />
              </Tooltip>
            </MenuTrigger>
            <MenuPopover>
              <MenuList>
                {recordSearchCatalog.map(t => (
                  <MenuItem key={t.logicalName} onClick={() => runRecordSearch(t.logicalName)}>
                    {t.displayName}
                  </MenuItem>
                ))}
              </MenuList>
            </MenuPopover>
          </Menu>
        )}
        {/* "|" separator between the record-link group and the template/AI group
            (owner UAT 2026-08-03 R5 item 3) — only when both groups have at least one tool. */}
        {(showTemplatePicker || showSparkle) && showRecordSearch && (
          <span className={styles.toolbarDivider} role="separator" aria-orientation="vertical" />
        )}
        {showTemplatePicker && (
          // Apply an email template (Wave E). Grouped with the record search in the same
          // toolbar section. Templates load on menu open; picking one fills subject + body.
          <Menu
            positioning="below-end"
            onOpenChange={(_e, data) => {
              if (data.open) loadTemplates();
            }}
          >
            <MenuTrigger disableButtonEnhancement>
              <Tooltip content="Apply an email template" relationship="label">
                <ToolbarButton icon={<DocumentText20Regular />} aria-label="Apply template" />
              </Tooltip>
            </MenuTrigger>
            <MenuPopover>
              <MenuList>
                {templatesLoading && <MenuItem disabled>Loading…</MenuItem>}
                {!templatesLoading && templateError && <MenuItem disabled>{templateError}</MenuItem>}
                {!templatesLoading && !templateError && (templates?.length ?? 0) === 0 && (
                  <MenuItem disabled>No templates available</MenuItem>
                )}
                {!templatesLoading &&
                  !templateError &&
                  templates?.map(t => (
                    <MenuItem key={t.id} onClick={() => handleTemplatePick(t.id)}>
                      {t.name}
                    </MenuItem>
                  ))}
                {!templatesLoading && !templateError && templatesTruncated && (templates?.length ?? 0) > 0 && (
                  // Never cut the list silently (task 189, NFR-03): the user learns it is not complete.
                  <>
                    <MenuDivider />
                    <MenuItem disabled>Only the first {templates?.length} templates are listed</MenuItem>
                  </>
                )}
              </MenuList>
            </MenuPopover>
          </Menu>
        )}
        {showSparkle && (
          // AI draft "sparkle" (Wave E; redesigned owner UAT 2026-08-03 R5 item 5): an
          // inline Popover with a free-text prompt (type + Generate) and a "+" quick-
          // responses menu. Selection-scoped actions (concise / formal / friendly) appear
          // only when the author has text selected. Spinner + disabled while in flight.
          <Popover
            open={aiMenuOpen}
            onOpenChange={(_e, data) => handleAiMenuOpenChange(data.open)}
            positioning="above-end"
            trapFocus
          >
            <PopoverTrigger disableButtonEnhancement>
              <Tooltip content="Draft or refine with AI" relationship="label">
                <ToolbarButton
                  icon={aiDrafting ? <Spinner size="tiny" /> : <Sparkle20Regular />}
                  aria-label="Draft with AI"
                  disabled={aiDrafting}
                />
              </Tooltip>
            </PopoverTrigger>
            <PopoverSurface>
              <div className={styles.aiPopover} role="group" aria-label="Draft with AI">
                <Text weight="semibold">Draft with AI</Text>
                <Textarea
                  ref={aiPromptInputRef}
                  className={styles.aiPromptInput}
                  value={aiPromptText}
                  onChange={(_e, data) => setAiPromptText(data.value)}
                  onKeyDown={e => {
                    // Ctrl/Cmd+Enter submits (a bare Enter keeps newlines for multi-line prompts).
                    if (e.key === 'Enter' && (e.metaKey || e.ctrlKey)) {
                      e.preventDefault();
                      submitAiPrompt();
                    }
                  }}
                  placeholder="e.g. Draft a polite reply asking for the signed contract by Friday."
                  aria-label="AI prompt"
                  resize="vertical"
                />
                <div className={styles.aiPopoverActions}>
                  <Menu positioning="above-start">
                    <MenuTrigger disableButtonEnhancement>
                      <Tooltip content="Quick responses" relationship="label">
                        <Button appearance="subtle" icon={<Add20Regular />} aria-label="Quick responses" />
                      </Tooltip>
                    </MenuTrigger>
                    <MenuPopover>
                      <MenuList>
                        {aiDraftActions.map(a => (
                          <MenuItem key={a.intent} onClick={() => runAiDraft(a.intent)}>
                            {a.label}
                          </MenuItem>
                        ))}
                      </MenuList>
                    </MenuPopover>
                  </Menu>
                  <div className={styles.aiPopoverButtons}>
                    <Button appearance="primary" onClick={submitAiPrompt} disabled={!aiPromptText.trim() || aiDrafting}>
                      Generate
                    </Button>
                    <Button appearance="secondary" onClick={() => setAiMenuOpen(false)}>
                      Cancel
                    </Button>
                  </div>
                </div>
              </div>
            </PopoverSurface>
          </Popover>
        )}
      </div>
    ) : undefined;

  // ── Re-derive state when mode/sourceRecord/communicationId change on an
  //    already-mounted instance (host swaps props rather than remounting) ──
  // Also moves focus to the section heading on transition (NFR-03 "focus
  // management on mode transitions") — screen-reader + keyboard users get an
  // announcement + a sane focus target instead of losing their place when the
  // host flips e.g. view → reply on the same mounted instance.
  const rootRef = React.useRef<HTMLDivElement>(null);
  const initKeyRef = React.useRef(`${props.mode}:${props.communicationId ?? ''}`);
  React.useEffect(() => {
    const key = `${props.mode}:${props.communicationId ?? ''}`;
    if (key !== initKeyRef.current) {
      initKeyRef.current = key;
      const reset = initialState(props);
      openedWithRef.current = reset;
      deliveredRef.current = false;
      maybeSentRef.current = false;
      dispatch({ type: 'RESET', state: reset });
      rootRef.current?.focus();
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [props.mode, props.communicationId, props.sourceRecord]);

  // ── onStateChange (inline mount — wizard polls this for Next/Send gating) ──
  React.useEffect(() => {
    props.onStateChange?.(state);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [state]);

  // ── Autofocus the body at the top on open (owner UAT 2026-08-03 R5 item 4) ──
  // When the composer opens editable (new / reply / reply-all / forward), drop the
  // caret at the TOP of the drafting field so the user types immediately without a
  // click. Mount-only, so mode transitions on an already-mounted instance still get
  // the a11y heading-focus above (the reset effect). A microtask defer lets the
  // Lexical editor mount before we focus. Read-only (view mode) never grabs focus.
  React.useEffect(() => {
    if (stateRef.current.readOnly) return;
    const t = window.setTimeout(() => bodyEditorRef.current?.focus('start'), 0);
    return () => window.clearTimeout(t);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  // ── Imperative handle ──────────────────────────────────────────────────
  const validate = React.useCallback((): IValidationResult => {
    const result = validateState(stateRef.current, {
      forSend: true,
      allowEmptyBody: props.allowEmptyBody,
      maxRecipients: props.maxRecipients,
    });
    dispatch({ type: 'SET_VALIDATION_ERRORS', result });
    return result;
  }, [props.allowEmptyBody, props.maxRecipients]);

  const send = React.useCallback(async (): Promise<{ communicationId: string }> => {
    // Task 160 (D-179): a compose-only host sends the email itself; the engine never does.
    if (props.composeOnly) {
      throw new Error('EmailComposer.send(): this composer is compose-only; the host sends the email.');
    }
    const result = validateState(stateRef.current, {
      forSend: true,
      allowEmptyBody: props.allowEmptyBody,
      maxRecipients: props.maxRecipients,
    });
    dispatch({ type: 'SET_VALIDATION_ERRORS', result });
    if (!result.ok) {
      throw new Error(
        'EmailComposer.send(): validation failed — call validate() first and surface the errors before sending.'
      );
    }

    dispatch({ type: 'BEGIN_SEND' });
    // Task 220: from here until the outcome is known, nothing this attempt carries may be deleted (a Close while the
    // send is in flight must not pull a document out from under it). Released below only when nothing was sent.
    // Every document the email names, attached or only linked (a body link to the row is written for every
    // `linkSelected` item, attached or not — buildBodyWithAttachmentLinks).
    const carried = stateRef.current.attachments
      .filter(a => !!a.documentId)
      .map(a => a.documentId as string)
      .filter(id => !sentOrMaybeSentRef.current.has(id));
    carried.forEach(id => sentOrMaybeSentRef.current.add(id));
    const releaseCarried = () => carried.forEach(id => sentOrMaybeSentRef.current.delete(id));
    // An unresolved record link is refused with an inline message (below) — it is already on screen,
    // so it is not reported again through onError or the failure dialog.
    let refusedInline = false;
    // What this attempt sends, to tell on a refusal whether the person has typed since.
    const attempted = stateRef.current;
    let linkedInBody: string[] = [];
    let response: { communicationId: string };
    try {
      // Task 098: swap linked document attachments' URL for the Spaarke record link. A link the host
      // cannot produce is omitted AND the send is refused with a message the author can act on —
      // never an email that silently lacks (or carries a dead) link.
      const resolvedAttachments = await resolveAttachmentShareLinks(
        stateRef.current.attachments,
        props.onResolveShareLink
      );
      const unresolved = findUnresolvedLinks(resolvedAttachments);
      if (unresolved.length > 0) {
        const message =
          `Can't link to the Spaarke record for ${unresolved.map(a => a.fileName).join(', ')}: ` +
          `the Spaarke address isn't available here. Untick "Link to Spaarke record" to send without it.`;
        dispatch({
          type: 'SET_VALIDATION_ERRORS',
          result: { ok: false, errors: [{ field: 'attachments', code: 'ATTACHMENT_LINK_UNAVAILABLE', message }] },
        });
        refusedInline = true;
        throw new Error(message);
      }
      linkedInBody = resolvedAttachments.filter(a => a.linkSelected === true && !!a.linkUrl).map(a => a.id);
      const request = mapStateToSendRequest(
        { ...stateRef.current, attachments: resolvedAttachments },
        props.threadId,
        props.threadIsPrivate
      );
      try {
        response = await sendCommunication(request, {
          authenticatedFetch: props.authenticatedFetch,
          bffBaseUrl: props.bffBaseUrl,
        });
      } catch (requestErr) {
        // What the request itself threw without a response is a connection failure, whatever the browser called it
        // (task 220, #2946) — never "something went wrong on this page".
        throw toSendRequestError(requestErr);
      }
      dispatch({ type: 'END_SEND' });
    } catch (err) {
      dispatch({ type: 'END_SEND' });
      if (refusedInline) {
        releaseCarried();
        throw err;
      }
      // Every other failure — a server refusal, an expired sign-in, a request that never reached the
      // server — is normalized so the host's onError hears about it, and the user is told (owner
      // decision 2026-10-09: a failed send is never silent). See `sendFailureDisplay`.
      const failure = toSendCommunicationError(err);
      // A send that provably sent nothing frees its documents for cleanup again; one that may have gone out
      // (no response, 5xx, 2xx without an id) keeps them for good.
      if (!mayHaveBeenSent(failure)) releaseCarried();
      else maybeSentRef.current = true;
      // The server gave back the body as it can be sent: it goes into the editor for the person to check. Only the person
      // sends it. Text typed while the send ran is kept instead (and the message says so), and the next Send judges that.
      const current = stateRef.current;
      const reduced =
        failure instanceof EmailBodyReviewError && failure.reducedBody !== undefined ? failure.reducedBody : undefined;
      const changedSince = current.body !== attempted.body || current.bodyFormat !== attempted.bodyFormat;
      if (reduced !== undefined && !changedSince) {
        dispatch({ type: 'SET_FIELD', field: 'body', value: reduced });
        // It already holds the "Linked documents" lines this attempt added, so the next Send must not add them again.
        current.attachments
          .filter(a => a.linkSelected === true && linkedInBody.includes(a.id))
          .forEach(a => dispatch({ type: 'TOGGLE_ATTACHMENT_LINK', id: a.id }));
      }
      props.onError?.(failure);
      if (props.sendFailureDisplay !== 'host' && mountedRef.current) {
        const notice = describeSendFailure(failure);
        setFailureNotice(
          reduced !== undefined && changedSince ? { ...notice, ...describeOwnVersionKept(notice.links ?? []) } : notice
        );
      }
      throw failure;
    }
    deliveredRef.current = true;
    // The email is delivered. A host `onSent` that throws is the host's bug, not a failed send: it must never
    // reach the "Email not sent" path (or reject send()), so it is only logged.
    try {
      props.onSent?.(response);
    } catch (hostErr) {
      console.error('[EmailComposer] onSent handler threw after a successful send:', hostErr);
    }
    return response;
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [
    props.authenticatedFetch,
    props.bffBaseUrl,
    props.allowEmptyBody,
    props.maxRecipients,
    props.threadId,
    props.threadIsPrivate,
    props.composeOnly,
  ]);

  const saveDraft = React.useCallback(async (): Promise<{ communicationId: string }> => {
    // Task 160 (D-179): a compose-only composer never persists anything itself.
    if (props.composeOnly) {
      throw new Error('EmailComposer.saveDraft(): this composer is compose-only; nothing is saved.');
    }
    if (!props.onSaveDraftRequest) {
      // No BFF draft-persistence endpoint exists yet (CommunicationEndpoints.cs
      // has /send, /send-bulk, /{id}/status only) — see EmailComposer.reducer.ts
      // `mapStateToDraftUpdate` doc comment + task 020 Decisions Made.
      throw new Error(
        'EmailComposer.saveDraft(): no onSaveDraftRequest handler was provided by the host. ' +
          'No BFF draft-persistence endpoint exists yet — wire onSaveDraftRequest once one ships.'
      );
    }
    // Task 220: a saved draft may name its documents (and a failed save may still have stored them), so none of them
    // is ever deleted by this composer afterwards.
    for (const a of stateRef.current.attachments) {
      if (a.documentId) sentOrMaybeSentRef.current.add(a.documentId);
    }
    dispatch({ type: 'BEGIN_SAVE_DRAFT' });
    try {
      const response = await props.onSaveDraftRequest(stateRef.current);
      dispatch({ type: 'END_SAVE_DRAFT' });
      props.onSaveDraft?.(response);
      return response;
    } catch (err) {
      dispatch({ type: 'END_SAVE_DRAFT' });
      throw err;
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [props.onSaveDraftRequest, props.onSaveDraft, props.composeOnly]);

  const getState = React.useCallback((): EmailComposerState => stateRef.current, []);

  // ── Closing (task 220): ask before a typed draft is lost; clean up this session's uploads ──
  // "Discard this email?" is RuleWizard's "Discard this rule?" pattern (ConfirmModal, Discard / Keep editing).
  const [discardAsk, setDiscardAsk] = React.useState(false);
  const onCancel = props.onCancel;
  const abandon = React.useCallback(() => {
    // The email will not be sent: every document this composer uploaded and no attempt may have sent goes, and an
    // upload still running is deleted when it arrives.
    for (const a of stateRef.current.attachments) {
      if (a.source === 'local' && !a.documentId) abandonPendingUpload(a.id);
    }
    for (const a of stateRef.current.attachments) runDiscard(a.documentId, a.discard);
    onCancel?.();
  }, [onCancel, runDiscard, abandonPendingUpload]);
  const requestCancel = React.useCallback(() => {
    // No host close wired: Cancel does nothing, as before.
    if (!onCancel) return;
    // After a successful send there is nothing to discard: close as before.
    if (deliveredRef.current) onCancel();
    else if (hasTypedWork(stateRef.current, openedWithRef.current)) setDiscardAsk(true);
    else abandon();
  }, [onCancel, abandon]);

  useImperativeHandle(ref, () => ({ validate, send, saveDraft, getState, requestCancel }), [
    validate,
    send,
    saveDraft,
    getState,
    requestCancel,
  ]);

  // ── Field handlers ──────────────────────────────────────────────────────
  const fieldErrors = React.useMemo(() => {
    const map: Partial<Record<'to' | 'subject' | 'body' | 'attachments' | 'from', string>> = {};
    for (const e of state.validation.errors) {
      map[e.field] = map[e.field] ? `${map[e.field]}; ${e.message}` : e.message;
    }
    return map;
  }, [state.validation.errors]);

  const canSend = state.to.length > 0 && !!state.subject.trim() && !state.isSending;
  // Whether the host wired draft persistence (no BFF draft endpoint exists yet) — see the Save Draft handler.
  const draftSaveAvailable = !!props.onSaveDraftRequest;

  // ── Render ──────────────────────────────────────────────────────────────
  const mountClass = props.mount === 'page' ? styles.page : props.mount === 'dialog' ? styles.dialog : styles.inline;
  // #713 chrome seam: a shell host (SprkModal via the SendEmailDialog wrapper)
  // that draws its own title + window controls sets `hostOwnsChrome` to suppress
  // the engine's header — one chrome owner per window.
  const isChromed = props.mount !== 'inline' && !props.hostOwnsChrome;

  const middle = (
    <>
      {/* R3 task 020 (FR-07): optional record-link affordance when opened from a
          conversation. Presentational only — semantic tokens, no hardcoded color.
          Unsafe-scheme urls degrade to a non-clickable label (isSafeHref). */}
      {props.recordLink && (
        <div className={styles.section} role="region" aria-label="Related record">
          {isSafeHref(props.recordLink.url) ? (
            <Link href={props.recordLink.url} target="_blank" rel="noopener noreferrer">
              {props.recordLink.label}
            </Link>
          ) : (
            <Text>{props.recordLink.label}</Text>
          )}
        </div>
      )}

      {/* Live region — announces validation errors to assistive tech (NFR-03). */}
      <div aria-live="polite" className={styles.liveRegion}>
        {!state.validation.ok &&
          `${state.validation.errors.length} validation error(s): ${state.validation.errors.map(e => e.message).join('; ')}`}
      </div>

      {!state.validation.ok && state.validation.errors.length > 0 && (
        <MessageBar intent="error" role="alert">
          <MessageBarBody>{state.validation.errors.map(e => e.message).join(' ')}</MessageBarBody>
        </MessageBar>
      )}

      {/* From: — Outlook-style sender line ABOVE To/Cc (owner UAT 2026-07-30, item 3). Shows the
          current sender; a dropdown switches between the user's mailbox and the Spaarke shared
          mailbox. Wired to the engine's existing `sendMode` state. Hidden in read-only (view)
          mode — there is nothing to send. The primary Send control lives HERE, left of "From:"
          (owner UAT 2026-08-03 item 1 — Outlook-style Send in the address section, not a bottom bar). */}
      {/* Task 160 (D-179): compose-only hides the whole row: Send, "From:" and the sender (switcher or static text).
          Task 182 (D-219 Q2): a compose-only host that sets `composeOnlyShowsFrom` gets the row back WITHOUT Send — the
          host sends later, from the mailbox chosen here. */}
      {!state.readOnly && (!props.composeOnly || props.composeOnlyShowsFrom === true) && (
        <div className={styles.fromRow} role="group" aria-label="From">
          {!props.composeOnly && (
            <ComposerSendButton
              isSending={state.isSending}
              canSend={canSend}
              sendMode={state.sendMode}
              showSendModeChoice={showSendModeRadio && !state.readOnly}
              onSendModeChange={value => dispatch({ type: 'SET_SEND_MODE', value })}
              onSend={() => {
                send().catch(() => {
                  /* send() already told the user (failure dialog / host via onError) — swallow so the
                     click doesn't leave an unhandled rejection. */
                });
              }}
            />
          )}
          {/* "From:" as plain semibold text, not a boxed label (owner UAT 2026-07-30 R2 item 9);
              the mailbox value beside it stays a subtle switcher (user ↔ Spaarke shared mailbox). */}
          <span className={styles.fromLabel} aria-hidden="true">
            From:
          </span>
          <div className={styles.fromValue}>
            {showSenderChoice ? (
              <Menu
                positioning="below-start"
                checkedValues={{ sendFrom: [state.sendMode] }}
                onCheckedValueChange={(_e, data) => {
                  const next = data.checkedItems[0] as CommunicationSendMode | undefined;
                  if (next) dispatch({ type: 'SET_SEND_MODE', value: next });
                }}
              >
                <MenuTrigger disableButtonEnhancement>
                  <MenuButton appearance="subtle" size="small" aria-label="From mailbox">
                    {state.sendMode === 'user' ? userMailboxLabel(state.fromMailbox) : SHARED_MAILBOX_LABEL}
                  </MenuButton>
                </MenuTrigger>
                <MenuPopover>
                  <MenuList>
                    <MenuItemRadio name="sendFrom" value="user">
                      {userMailboxLabel(state.fromMailbox)}
                    </MenuItemRadio>
                    <MenuItemRadio name="sendFrom" value="sharedMailbox">
                      {SHARED_MAILBOX_LABEL}
                    </MenuItemRadio>
                  </MenuList>
                </MenuPopover>
              </Menu>
            ) : (
              <Text className={styles.fromStaticText}>
                {state.sendMode === 'user' ? userMailboxLabel(state.fromMailbox) : SHARED_MAILBOX_LABEL}
              </Text>
            )}
          </div>
        </div>
      )}

      {/* "External" | "Internal Only" tags (task 068; owner 2026-10-14) — External by default; Internal Only for a
          reply/forward of an internal source, and Internal Only locked when the host knows the target thread is
          Private. Hidden in read-only (view) mode — there is nothing to send. */}
      {!state.readOnly && !props.composeOnly && showInternalOnly && (
        <InternalOnlySwitch
          variant="tags"
          checked={state.isInternalOnly}
          locked={props.threadIsPrivate === true}
          disabled={state.isSending}
          onChange={value => dispatch({ type: 'SET_INTERNAL_ONLY', value })}
        />
      )}

      <div className={styles.section} role="region" aria-label="Recipients">
        <RecipientField
          label="To"
          required
          disabled={state.readOnly}
          value={state.to}
          onChange={recipients => changeRecipients('to', recipients)}
          onSearch={props.onSearchRecipients}
          onLookup={
            props.onLookupRecipients ? trigger => withLookupFocusReturn(trigger, lookupRecipients('to')) : undefined
          }
          errorMessage={fieldErrors.to}
        />
        <RecipientField
          label="Cc"
          disabled={state.readOnly}
          value={state.cc}
          onChange={recipients => changeRecipients('cc', recipients)}
          onSearch={props.onSearchRecipients}
          onLookup={
            props.onLookupRecipients ? trigger => withLookupFocusReturn(trigger, lookupRecipients('cc')) : undefined
          }
        />
        {bccVisible ? (
          <RecipientField
            label="Bcc"
            disabled={state.readOnly}
            value={state.bcc}
            onChange={recipients => changeRecipients('bcc', recipients)}
            onSearch={props.onSearchRecipients}
            onLookup={
              props.onLookupRecipients ? trigger => withLookupFocusReturn(trigger, lookupRecipients('bcc')) : undefined
            }
          />
        ) : (
          !state.readOnly &&
          showBcc && (
            <div className={styles.bccToggleRow}>
              <Button appearance="subtle" size="small" onClick={() => setShowBccToggle(true)}>
                Bcc
              </Button>
            </div>
          )
        )}
      </div>

      {(recipientNotice.length > 0 || recipientLookupFailed) && (
        <MessageBar intent="warning" role="status" data-testid="recipient-lookup-notice">
          <MessageBarBody>
            {recipientLookupFailed && <div>The lookup could not be opened. Try again.</div>}
            {recipientNotice.map((skip, i) => (
              <div key={`${skip.name}-${i}`}>
                Could not add {skip.name}: {skip.reason}
              </div>
            ))}
          </MessageBarBody>
        </MessageBar>
      )}

      <div className={mergeClasses(styles.section, styles.subjectSpacer)} role="region" aria-label="Subject">
        <Input
          value={state.subject}
          onChange={e => dispatch({ type: 'SET_FIELD', field: 'subject', value: e.target.value })}
          placeholder="Add a subject"
          aria-label="Subject"
          disabled={state.readOnly}
          appearance="underline"
        />
        {fieldErrors.subject && (
          <Text size={200} role="alert" style={{ color: tokens.colorPaletteRedForeground1 }}>
            {fieldErrors.subject}
          </Text>
        )}
      </div>

      {/* Hidden local-file input — triggered by the Attach menu's "Add files" beside the
          Attachments heading (owner UAT 2026-07-24; moved from the RTF toolbar, task 197). */}
      <input
        ref={fileInputRef}
        type="file"
        multiple
        hidden
        onChange={handleLocalFilesPicked}
        aria-label="Choose files from your computer"
      />

      {/* Attachments — collapsible list, DEFAULT COLLAPSED (owner UAT 2026-07-24); the add/link
          menu is the button beside the heading (task 197). */}
      <div className={styles.section} role="region" aria-label="Attachments">
        <AttachmentList
          items={state.attachments}
          onRemove={handleRemoveAttachment}
          onToggleSelected={id => dispatch({ type: 'TOGGLE_ATTACHMENT_SELECTED', id })}
          onToggleLink={id => dispatch({ type: 'TOGGLE_ATTACHMENT_LINK', id })}
          headerAction={attachMenu}
          resolvingIds={resolvingIds}
          readOnly={state.readOnly}
          errorMessage={[fieldErrors.attachments, uploadError, ...pickErrors].filter(Boolean).join(' ') || undefined}
        />
      </div>

      {/* Related to — what this email is associated to. In compose/reply/forward NO record exists
          yet, so associations are held IN MEMORY (reducer state) and ride the send payload (owner
          UAT 2026-07-31). The user can ADD several via "Link another record" (each pick is appended,
          deduped) and REMOVE any via the chip ×. Index 0 is the GREEN primary regarding (the BFF
          maps associations[0] onto sprk_regardingrecord* at send). The label, chips, and the "Link
          another record" tile flow on ONE wrapping row; the tile renders whenever the host can add a
          relationship (`canLinkRecord`) — even with ZERO associations, so the first can be added. */}
      {(showAssociations || canLinkRecord) && (
        <div className={styles.section} role="region" aria-label="Related to">
          <div className={styles.relatedRow}>
            <div
              className={styles.relatedToggle}
              role="button"
              tabIndex={0}
              aria-expanded={!relatedCollapsed}
              onClick={() => setRelatedCollapsed(c => !c)}
              onKeyDown={e => {
                if (e.key === 'Enter' || e.key === ' ') {
                  e.preventDefault();
                  setRelatedCollapsed(c => !c);
                }
              }}
            >
              <Text className={styles.sectionLabel}>
                Related to{state.associations.length > 0 ? ` (${state.associations.length})` : ''}
              </Text>
              {relatedCollapsed ? <ChevronDown20Regular /> : <ChevronUp20Regular />}
            </div>
            {!relatedCollapsed && state.associations.length > 0 && (
              <AssociationChips
                associations={state.associations}
                primaryIndex={0}
                onRemove={
                  state.readOnly || !associationsRemovable
                    ? undefined
                    : a =>
                        dispatch({
                          type: 'REMOVE_ASSOCIATION',
                          entityType: a.entityType,
                          entityId: a.entityId,
                        })
                }
              />
            )}
            {!relatedCollapsed &&
              (canLinkRecord ? (
                <button type="button" className={styles.linkTile} onClick={handleAddRelationship}>
                  <Search20Regular />
                  <span>{state.associations.length > 0 ? 'Link another record' : 'Link a record'}</span>
                </button>
              ) : state.associations.length === 0 ? (
                <Text size={200} style={{ color: tokens.colorNeutralForeground3 }}>
                  Not related to any record yet.
                </Text>
              ) : null)}
          </div>
        </div>
      )}

      {/* Template overwrite confirm (Wave E) — only shown when applying would replace
          existing subject/body. modalType="alert" disables light-dismiss so a stray click
          can't discard the in-progress draft. */}
      <Dialog
        open={pendingTemplateId !== null}
        modalType="alert"
        onOpenChange={(_e, data) => {
          if (!data.open) cancelTemplate();
        }}
      >
        <DialogSurface>
          <DialogBody>
            <DialogTitle>Apply template?</DialogTitle>
            <DialogContent>
              <Text>This will replace the current subject and message body.</Text>
            </DialogContent>
            <DialogActions>
              <Button appearance="primary" onClick={confirmTemplate}>
                Apply
              </Button>
              <Button appearance="secondary" onClick={cancelTemplate}>
                Cancel
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>

      {aiNotice && (
        <MessageBar intent="warning">
          <MessageBarBody>{aiNotice}</MessageBarBody>
        </MessageBar>
      )}

      {templateApplyError && (
        <MessageBar intent="warning">
          <MessageBarBody>{templateApplyError}</MessageBarBody>
          <MessageBarActions
            containerAction={
              <Button
                appearance="transparent"
                size="small"
                aria-label="Dismiss"
                icon={<Dismiss16Regular />}
                onClick={() => setTemplateApplyError(null)}
              />
            }
          />
        </MessageBar>
      )}

      <BodyEditor
        ref={bodyEditorRef}
        value={state.body}
        format={state.bodyFormat}
        onChange={value => dispatch({ type: 'SET_FIELD', field: 'body', value })}
        onFormatChange={value => dispatch({ type: 'SET_BODY_FORMAT', value })}
        readOnly={state.readOnly}
        required={!props.allowEmptyBody}
        errorMessage={fieldErrors.body}
        minHeight={props.mount === 'dialog' ? 200 : 220}
        toolbarSlot={toolbarSlot}
        inlineAiActions={showSparkle ? EMAIL_INLINE_AI_ACTIONS : undefined}
        onInlineAiAction={handleInlineAiAction}
      />
    </>
  );

  return (
    <div
      ref={rootRef}
      tabIndex={-1}
      className={mergeClasses(styles.base, mountClass, props.className)}
      role="region"
      aria-label="Email composer"
    >
      {isChromed && (
        <div className={styles.header}>
          <Text as="h2" weight="semibold" className={styles.headerTitle}>
            {props.titleOverride ??
              (state.mode === 'view'
                ? 'Email'
                : state.mode === 'reply'
                  ? 'Reply'
                  : state.mode === 'forward'
                    ? 'Forward'
                    : state.mode === 'draft'
                      ? 'Edit Draft'
                      : 'New Email')}
          </Text>
          {/* Standard Spaarke modal window controls (maximize/restore + close ×) in the
              upper-RIGHT — the shared `ModalWindowControls` so every modal matches (owner
              UAT 2026-07-31 item 4). Close routes to the SAME `props.onCancel` the
              ComposerActionBar Cancel button uses. Maximize shows only when the host wires
              `onToggleMaximize` (e.g. SendEmailDialog, which owns the surface sizing). */}
          <ModalWindowControls
            isMaximized={props.isMaximized}
            onToggleMaximize={props.onToggleMaximize}
            onClose={requestCancel}
          />
        </div>
      )}

      {/* Fields + message flow directly in the flex column: the message editor
          (BodyEditor, flex-grow) fills the remaining space and owns the single scroll
          region via the shared RichTextEditor (owner UAT round 4). */}
      {middle}

      <ComposerActionBar
        mount={props.mount}
        mode={state.mode}
        isSending={state.isSending}
        isSavingDraft={state.isSavingDraft}
        isDraftRecord={props.isDraftRecord}
        canSaveDraft={draftSaveAvailable && !props.composeOnly}
        onSaveDraft={() => {
          // A failed Save Draft ALWAYS tells the user — `sendFailureDisplay` governs send only, and there is
          // no draft onError a host could show it from (callers awaiting composerRef.current.saveDraft()
          // directly still get the rejection). The button is only rendered when `draftSaveAvailable` (owner
          // decision 2026-10-09), so this runs for real save failures.
          saveDraft().catch((err: unknown) => {
            if (mountedRef.current) setFailureNotice(describeDraftSaveFailure(err, !draftSaveAvailable));
          });
        }}
        onCancel={requestCancel}
        onEdit={props.onEdit}
        onReply={props.onReply}
        onForward={props.onForward}
      />

      {/* Closing a draft with typed content (task 220, #2946): the same question RuleWizard asks. Nested over the
          composer (and over SendEmailDialog's SprkModal) like the failure dialog below; Keep editing returns to the
          draft untouched. */}
      <ConfirmModal
        open={discardAsk}
        onClose={() => setDiscardAsk(false)}
        onConfirm={() => {
          setDiscardAsk(false);
          abandon();
        }}
        title="Discard this email?"
        message={
          maybeSentRef.current
            ? 'What you have written will be lost.'
            : 'What you have written will be lost. The email will not be sent.'
        }
        confirmLabel="Discard"
        cancelLabel="Keep editing"
        destructive
      />

      {/* Failed send / Save Draft (owner decision 2026-10-09). The canonical shell (ADR-050) as a
          one-button alert: `xs`, `alert` (role="alertdialog" — announced at once; no ESC/backdrop
          dismiss), not maximizable. It opens OVER the composer (and over SendEmailDialog's own
          SprkModal — a nested Fluent dialog), which stays mounted underneath with the draft intact. */}
      <SprkModal
        open={failureNotice !== null}
        onClose={closeFailureNotice}
        title={shownFailureNotice?.title ?? ''}
        size="xs"
        dismiss="alert"
        maximizable={false}
        footer={
          <Button appearance="primary" onClick={closeFailureNotice}>
            OK
          </Button>
        }
      >
        <div className={styles.failureBody}>
          <Text>{shownFailureNotice?.message}</Text>
          {shownFailureNotice?.links && (
            <ul className={styles.failureLinks}>
              {shownFailureNotice.links.map((link, index) => (
                <li key={index}>
                  <Text block weight="semibold">
                    {link.text || EMAIL_BODY_TEXT.linkWithoutWords}
                  </Text>
                  <Text block dir="ltr">
                    {link.target}
                  </Text>
                </li>
              ))}
            </ul>
          )}
          {shownFailureNotice?.reference && (
            <Text size={200} className={styles.failureReference}>
              Reference: {shownFailureNotice.reference}
            </Text>
          )}
        </div>
      </SprkModal>
    </div>
  );
});

EmailComposer.displayName = 'EmailComposer';
