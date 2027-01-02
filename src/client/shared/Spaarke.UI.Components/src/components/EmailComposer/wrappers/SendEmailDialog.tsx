/**
 * SendEmailDialog.tsx — semantic wrapper for the popup caller (task 021, FR-12).
 *
 * #713 re-base (spaarke-modal-system follow-up, 2026-08-03): the wrapper now
 * composes the canonical `SprkModal` shell instead of a bespoke Fluent
 * `Dialog`/`DialogSurface` envelope. The shell owns ALL window chrome — title,
 * maximize/restore (`size='md'` ↔ `full`), close ×, `alert` dismiss — and the
 * engine mounts with `hostOwnsChrome` so it suppresses its own header (the
 * pre-seam source of double chrome). The `ComposerActionBar` stays in the body
 * (Messages-shape: smart body, dumb frame). Callback mapping unchanged:
 *   - engine `onSent(result)` → `props.onSent?.(communicationId)` then `onClose()`
 *   - engine `onCancel` / shell × → `onClose` (the × through the engine's `requestCancel`, so a typed draft
 *     asks "Discard this email?" first and the session's uploads are cleaned up — task 220)
 *   - `alert` dismiss: no Esc/backdrop close (owner UAT 2026-07-30 item 12)
 *
 * This is THE canonical dialog wrapper (design §5.1.1) — it supersedes the legacy
 * single-caller `components/SendEmailDialog`; the W6 FilePreviewDialog migration
 * (task 060) consumes it. Thin by contract (ADR-045): no business logic.
 *
 * No `@spaarke/auth` import (ADR-028) — `authenticatedFetch` is injected via props.
 */
import * as React from 'react';
import { MessageBar, MessageBarBody, makeStyles, tokens } from '@fluentui/react-components';
import { SprkModal } from '../../SprkModal';

import { EmailComposer } from '../EmailComposer';
import type {
  EmailComposerMode,
  EmailComposerBodyFormat,
  IComposerAttachmentSource,
  IComposerRecordLink,
  ISourceCommunicationRecord,
  IAttachmentItem,
  IRecordLookupTarget,
  IPickedRecord,
  IRecipient,
  IEmailTemplateSummary,
  IEmailTemplateRenderResult,
  IEmailAiDraftAction,
  IEmailAiDraftRequest,
  IEmailAiDraftResult,
  IEmailComposerHandle,
  IUploadedLocalAttachment,
} from '../EmailComposer.types';
import type { AuthenticatedFetchFn } from '../../../services/EntityCreationService';
import type {
  ICommunicationAssociation,
  SendCommunicationError,
  CommunicationSendMode,
} from '../../../services/communicationApi';
import type { ILookupItem } from '../../../types/LookupTypes';

/** Regarding record to auto-associate the sent email with (R3 task 020, FR-07). */
export interface ISendEmailDialogRegarding {
  /** Dataverse logical name, one of the ADR-024 regarding family (e.g. `sprk_matter`). */
  entityType: string;
  /** Regarding record GUID. */
  id: string;
  /** Optional display name for the association chip. */
  name?: string;
}

// Surface geometry now comes ENTIRELY from the SprkModal size scale: `md` is
// `min(1040px·scale, 92vw) × min(72vh, 720px·scale)` — numerically identical to
// the rectangle this wrapper used to hand-roll (owner UAT 2026-07-22 + the P3
// FR-14 alignment) — and maximize/full is the shell's own true-takeover state
// (100vw × 100vh, radius 0), which supersedes the hand-patched surfaceMaximized
// variant from UAT 2026-08-03. No local surface styles remain by design.

export interface ISendEmailDialogProps {
  open: boolean;
  onClose: () => void;
  /** Defaults to `'compose'`. */
  mode?: EmailComposerMode;
  initialTo?: string[];
  initialSubject?: string;
  /** Pre-fill the composer body (e.g. a document summary). Forwarded to the engine. */
  initialBody?: string;
  /** Body format for the pre-filled body. Defaults to `'HTML'` in the engine — pass `'PlainText'` for `\n`-delimited plain-text templates. */
  initialBodyFormat?: EmailComposerBodyFormat;
  /**
   * D-5 fix (spaarkeai-assistant-enhancements-r3 task 025): the quoted-thread
   * block for a reply/forward opened WITHOUT `sourceRecord` (e.g.
   * `useEmailComposeActions`), so the engine's `state.quotedThread` is seeded and
   * the in-dialog AI sparkle keeps the quote in the body. Forwarded to the engine
   * unchanged via `...composerProps`. See `IEmailComposerProps.initialQuotedThread`.
   */
  initialQuotedThread?: string;
  associations?: ICommunicationAssociation[];
  attachmentSources?: IComposerAttachmentSource[];
  /**
   * Source-communication attachments offered for inclusion on reply/replyAll/
   * forward. Forwarded verbatim to the engine (which applies the per-mode
   * attach-file default). Additive/optional — behaviorally identical to the
   * rich `SendEmailPage` wrapper's prop of the same name; omitted → no carried
   * attachments (today's dialog behavior).
   */
  initialAttachments?: IAttachmentItem[];
  /** Recipient directory lookup, forwarded to the engine's `RecipientField`. */
  onSearchRecipients?: (query: string) => Promise<ILookupItem[]>;
  /**
   * Advanced OOB recipient lookup — clicking a To/Cc/Bcc label box opens the
   * host people picker and appends resolved recipients. Additive/optional
   * (mirrors `ISendEmailPageProps.onLookupRecipients`); omitted → the fields
   * stay free-text/typeahead only.
   */
  onLookupRecipients?: (field: 'to' | 'cc' | 'bcc') => Promise<IRecipient[] | null>;
  /**
   * Record-lookup targets + host lookup for the body-toolbar "link a document" /
   * "insert a link to a record" tools. Additive/optional (mirror
   * `ISendEmailPageProps`); omitted → those toolbar tools are not shown.
   */
  recordLookupCatalog?: IRecordLookupTarget[];
  onLookupRecord?: (entityType: string) => Promise<IPickedRecord | null>;
  /**
   * Add-a-relationship (connector toolbar icon). Additive/optional (mirrors
   * `ISendEmailPageProps.onAddRelationship`); omitted → the connector tool is
   * not shown.
   */
  onAddRelationship?: () => Promise<IPickedRecord | null>;
  /**
   * Compose template picker (Wave E). `onListEmailTemplates` lists selectable OOB
   * `template` records; `onRenderEmailTemplate` renders the chosen one (merging field
   * codes from the primary regarding). Both forwarded to the engine via `...composerProps`;
   * omit either → the toolbar template button is hidden.
   */
  onListEmailTemplates?: () => Promise<IEmailTemplateSummary[]>;
  onRenderEmailTemplate?: (args: {
    templateId: string;
    regardingEntityType?: string;
    regardingRecordId?: string;
  }) => Promise<IEmailTemplateRenderResult>;
  /**
   * AI "sparkle" draft (Wave E). `onDraftWithAi` generates/refines the body via the BFF; optional
   * `aiDraftActions` overrides the preset quick-actions. Both forwarded to the engine via
   * `...composerProps`; omit `onDraftWithAi` → the sparkle button is hidden.
   */
  onDraftWithAi?: (req: IEmailAiDraftRequest) => Promise<IEmailAiDraftResult>;
  aiDraftActions?: IEmailAiDraftAction[];
  /**
   * Resolve a locally-picked file to a governed `sprk_document` (item 9b) so it
   * flows into the send payload. Forwarded verbatim to the engine via the
   * `...composerProps` spread; omitted → local picks stay display-only. A
   * `discard` on the result lets the composer remove that document again when
   * the email is not sent (task 220; see `IUploadedLocalAttachment`).
   */
  onUploadLocalAttachment?: (file: File) => Promise<IUploadedLocalAttachment>;
  /**
   * Resolve a recipient-openable SPE sharing link for a linked document (R2 item 12). Forwarded to
   * the engine via `...composerProps`; omitted → links keep their original internal URL.
   */
  onResolveShareLink?: (documentId: string) => Promise<string | null>;
  /**
   * Seeds the initial From/send mode while keeping the switcher interactive (item 3).
   * The email surface passes `'user'`. Forwarded to the engine via `...composerProps`.
   */
  defaultSendMode?: CommunicationSendMode;
  /**
   * The signed-in user's mailbox address, shown as the "From: <user>" label when the
   * user option is selected (item 3). Host-resolved (context-agnostic engine).
   */
  fromMailbox?: string;
  /**
   * Optional header-title override forwarded to the engine (e.g.
   * `Reply: <subject>`). Additive/optional; omitted → the engine's mode-derived
   * title ('Reply'/'Forward'/'New Email'/…) is used, unchanged.
   */
  titleOverride?: string;
  authenticatedFetch: AuthenticatedFetchFn;
  bffBaseUrl: string;
  onSent?: (communicationId: string) => void;
  /** Notified of every failed send — see the engine's `onError`. Does not, by itself, silence the failure dialog. */
  onError?: (err: SendCommunicationError) => void;
  /**
   * Forwarded to the engine. `'host'` turns off the composer's "Email not sent" dialog because the host shows
   * the failure itself (e.g. an error toast from `onError`). Default `'dialog'`.
   */
  sendFailureDisplay?: 'dialog' | 'host';

  // — Conversation context (R3 task 020, FR-07/FR-19) — all optional/additive —
  /**
   * Active conversation thread id. Forwarded to the engine and carried into the
   * send payload so the backend pins the sent email to this thread (FR-19).
   */
  threadId?: string;
  /**
   * Regarding record to AUTO-ASSOCIATE the email with. Folded into the engine's
   * EXISTING `associations` mechanism (ADR-024) — NOT a second association path:
   * it becomes one more `ICommunicationAssociation` that renders as an
   * `AssociationChips` tag and rides the send payload unchanged. Captured when
   * the composer mounts (i.e. on open); changing it on an already-open dialog is
   * not re-seeded — open the dialog with the intended record.
   */
  regarding?: ISendEmailDialogRegarding;
  /** Optional record-link chip rendered in the composer (FR-07). Forwarded to the engine. */
  recordLink?: IComposerRecordLink;

  // — Source-record prefill (view/reply/forward/draft; R3 task 022, FR-08) — additive/optional —
  /**
   * The existing `sprk_communication` record backing `view`/`reply`/`forward`/
   * `draft` modes. When the host opens the dialog with `mode="forward"` and a
   * `sourceRecord`, the engine derives the forward prefill (`Fwd:` subject,
   * quoted body, source attachments) via its EXISTING `deriveForwardState`
   * (`EmailComposer.reducer.ts`) — NO new forward send path (ADR-045). Reaches
   * `<EmailComposer/>` unchanged via the `...composerProps` spread below.
   * Existing callers that pass no `sourceRecord` are unaffected (compose mode).
   *
   * ⚠️ In `forward` mode the composer derives `associations` from
   * `sourceRecord.associations` and does NOT merge the dialog's `regarding`
   * prop. To keep a forwarded email associated with the active record, the host
   * MUST include the regarding record as an entry in `sourceRecord.associations`
   * (dedup on entityType+entityId); the `regarding` prop alone is ignored in
   * forward mode. (`threadId` DOES survive forward mode — it's a top-level
   * send() prop.)
   */
  sourceRecord?: ISourceCommunicationRecord;
  /**
   * The source communication's id (`sprk_communication` GUID), forwarded to the
   * engine. Optional/additive — the engine also reads it from
   * `sourceRecord.communicationId` when omitted (`EmailComposer.reducer.ts`
   * `initialState`).
   */
  communicationId?: string;
  /**
   * UAT 2026-08-02: render at the maximized geometry (100% of the host
   * viewport) from the start, with the maximize toggle hidden. Used by hosts
   * that open the composer while ANOTHER modal is already on screen (e.g.
   * Reply/Forward from the OOB email-record modal) so the composer fully
   * covers the underlying modal instead of floating inside it. Additive;
   * omitted → the default mid-size rectangle + toggle, unchanged.
   * (#713 re-base: implemented as the shell's `full` size with the maximize
   * toggle disabled — same visual contract as before.)
   */
  fullBleed?: boolean;
  /**
   * #713 re-base: the `--sprk-ui-scale` factor forwarded to the shell so the
   * composer surface scales in lock-step with app-shell "Display size"
   * (SpaarkeAi `useUiScale()` hosts). Omitted → 1 (unchanged for all callers).
   */
  uiScale?: number;
  /**
   * Render the composer as a NON-BLOCKING (Fluent non-modal) surface — no backdrop
   * scrim and no focus trap — so a host-level native lookup pane opened over it
   * (the To/Cc people picker via `onLookupRecipients`, or the "link a record" /
   * "add a relationship" advanced lookup via `onLookupRecord`/`onAddRelationship`,
   * both `Xrm.Utility.lookupObjects`) stays interactive instead of being covered
   * by the modal backdrop. Default `false` (standard blocking `alert` modal —
   * unchanged for all existing callers). When `true`, dismiss is `explicit` (still
   * no ESC/backdrop discard of an in-progress draft) rather than `alert`. Use for
   * MDA/PCF hosts that wire the native lookup callbacks. (owner UAT 2026-08-12.)
   */
  nonBlocking?: boolean;
  /**
   * A short host note shown as a warning bar above the composer (unified-access-control-r2 task 196): e.g. the
   * TrackingFieldTrio "Email members" host says when some recipients could not be loaded, so a pre-filled To line that
   * is narrower than the record's people never reads as complete. Omitted → the dialog renders exactly as before.
   */
  notice?: string;
}

const useStyles = makeStyles({
  // Only when a notice is shown: the bar on top, the composer filling the rest of the body.
  withNotice: { display: 'flex', flexDirection: 'column', height: '100%', minHeight: 0 },
  notice: { flexShrink: 0, margin: tokens.spacingHorizontalM },
  composerArea: { flex: 1, minHeight: 0 },
});

export function SendEmailDialog(props: ISendEmailDialogProps) {
  const {
    open,
    onClose,
    mode,
    onSent,
    onError,
    regarding,
    associations,
    fullBleed,
    uiScale,
    nonBlocking,
    notice,
    ...composerProps
  } = props;
  const styles = useStyles();

  // Shell title: mirrors the engine's mode-derived header word (which the seam
  // suppresses), honoring the same `titleOverride` hosts already pass (e.g.
  // `Reply All: <subject>` from useEmailComposeActions — reply-all arrives as
  // engine mode 'reply' + an override, so no reply-all branch exists here).
  const effectiveMode = mode ?? 'compose';
  const title =
    props.titleOverride ??
    (effectiveMode === 'view'
      ? 'Email'
      : effectiveMode === 'reply'
        ? 'Reply'
        : effectiveMode === 'forward'
          ? 'Forward'
          : effectiveMode === 'draft'
            ? 'Edit Draft'
            : 'New Email');

  // Fold `regarding` into the EXISTING association mechanism (ADR-024) — one
  // more `ICommunicationAssociation`, deduped against any explicit associations.
  // No second association path is introduced.
  const mergedAssociations = React.useMemo<ICommunicationAssociation[] | undefined>(() => {
    const base = associations ?? [];
    if (!regarding) return base.length > 0 ? base : undefined;
    // Dedup on (entityType, entityId) with a case-insensitive GUID compare —
    // Dataverse ids can arrive in differing case from different sources.
    const already = base.some(
      a => a.entityType === regarding.entityType && a.entityId.toLowerCase() === regarding.id.toLowerCase()
    );
    if (already) return base;
    return [{ entityType: regarding.entityType, entityId: regarding.id, entityName: regarding.name }, ...base];
  }, [associations, regarding]);

  // While a native lookup pane (To/Cc people picker, "link a record"/"add a
  // relationship" advanced lookup) is open, the surface YIELDS to it (SprkModal
  // `yieldToSidePane`): dimmed and inert, with the pane on top of it — or docked
  // left of the pane where it cannot be layered above (owner #1371, 2026-10-07:
  // hiding the composer read as it closing; was `hidden` since owner UAT
  // 2026-08-12 #2A/#2B). The modal stays mounted; the draft is preserved. Only
  // applies when `nonBlocking` (an MDA/PCF host that wired the native lookups).
  const [lookupHidden, setLookupHidden] = React.useState(false);
  const wrapLookup = React.useCallback(
    function <A extends unknown[], R>(fn?: (...args: A) => Promise<R>): ((...args: A) => Promise<R>) | undefined {
      if (!fn || !nonBlocking) return fn;
      return async (...args: A): Promise<R> => {
        setLookupHidden(true);
        try {
          return await fn(...args);
        } finally {
          setLookupHidden(false);
        }
      };
    },
    [nonBlocking]
  );

  // The shell's × goes through the composer (task 220, #2946): a typed draft asks "Discard this email?" first, and on
  // discard the documents the composer uploaded are cleaned up before `onClose` runs — the same path as its Cancel.
  const composerRef = React.useRef<IEmailComposerHandle>(null);
  const requestClose = React.useCallback(() => {
    if (composerRef.current) composerRef.current.requestCancel();
    else onClose();
  }, [onClose]);

  const composer = (
    <EmailComposer
      ref={composerRef}
      {...composerProps}
      // Wrap the native-lookup callbacks so the modal auto-hides while the
      // Xrm lookup pane is open (#2A/#2B). No-op when not nonBlocking.
      onLookupRecipients={wrapLookup(composerProps.onLookupRecipients)}
      onLookupRecord={wrapLookup(composerProps.onLookupRecord)}
      onAddRelationship={wrapLookup(composerProps.onAddRelationship)}
      associations={mergedAssociations}
      mount="dialog"
      mode={effectiveMode}
      // The shell draws title + window controls — suppress the engine's header.
      hostOwnsChrome
      onSent={result => {
        onSent?.(result.communicationId);
        onClose();
      }}
      onCancel={onClose}
      onError={onError}
    />
  );

  return (
    <SprkModal
      open={open}
      onClose={requestClose}
      yieldToSidePane={lookupHidden}
      title={title}
      // fullBleed hosts (record-modal reply, dedicated compose window) start —
      // and stay — at the shell's true-takeover `full` size; everyone else gets
      // the standard `md` rectangle with the shell's own maximize toggle.
      size={fullBleed ? 'full' : 'md'}
      maximizable={!fullBleed}
      // `alert`: no Esc/backdrop dismiss — an accidental click outside can't
      // discard an in-progress draft (owner UAT 2026-07-30, item 12). Close is
      // the shell × or the ComposerActionBar Cancel, both routed to onClose.
      // When `nonBlocking`, use `explicit` instead (same no-ESC/backdrop-discard
      // protection) so the SprkModal non-modal mapping actually applies — `alert`
      // is intentionally always blocking (owner UAT 2026-08-12).
      dismiss={nonBlocking ? 'explicit' : 'alert'}
      nonBlocking={nonBlocking}
      // The composer owns its internal padding + single scroll region.
      padded={false}
      uiScale={uiScale}
    >
      {notice ? (
        <div className={styles.withNotice}>
          <MessageBar intent="warning" layout="multiline" className={styles.notice} data-testid="send-email-notice">
            <MessageBarBody>{notice}</MessageBarBody>
          </MessageBar>
          <div className={styles.composerArea}>{composer}</div>
        </div>
      ) : (
        composer
      )}
    </SprkModal>
  );
}
