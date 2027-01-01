/**
 * EmailComposer.types.ts
 *
 * Canonical type contract for the `<EmailComposer />` engine (task 020, FR-12).
 * This is THE single source of truth for email-send composition state — see
 * `projects/email-communication-solution-r4/reference/r3-send-side-design.md`
 * §5.4 (props contract), §5.6 (sub-components), §5.8 (validation contract).
 *
 * Context-agnostic (ADR-012): no `Xrm`/`ComponentFramework` references. All
 * platform I/O is injected via props (`authenticatedFetch`, `onSearchRecipients`,
 * `sourceRecord`, `onSaveDraftRequest`).
 *
 * No `@spaarke/auth` import (ADR-028) — `authenticatedFetch` is injected and
 * forwarded into `sendCommunication()`.
 */
import type * as React from 'react';
import type { AuthenticatedFetchFn } from '../../services/EntityCreationService';
import type {
  ICommunicationAssociation,
  CommunicationSendMode,
  SendCommunicationError,
} from '../../services/communicationApi';
import type { ILookupItem } from '../../types/LookupTypes';

// ---------------------------------------------------------------------------
// Mode / mount / format
// ---------------------------------------------------------------------------

/** The five composer modes (design §5.2). */
export type EmailComposerMode = 'compose' | 'view' | 'reply' | 'forward' | 'draft';

/** The three mount shapes (design §5.3). */
export type EmailComposerMount = 'inline' | 'dialog' | 'page';

/** Body authoring format. Matches the BFF `BodyFormat` enum spelling. */
export type EmailComposerBodyFormat = 'HTML' | 'PlainText';

/** Where an attachment originated. Drives which `AttachmentList` section it renders in. */
export type EmailAttachmentSourceKind = 'local' | 'spe' | 'related' | 'wizard';

// ---------------------------------------------------------------------------
// Attachment source configuration + items
// ---------------------------------------------------------------------------

/**
 * Declares one attachment source section for `AttachmentList` to render.
 * `config` is source-specific (e.g. `{ relatedEntityType, relatedEntityId }`
 * for `'related'`); the engine passes it through unopened to the source's
 * picker UI — it does not interpret `config` itself.
 */
export interface IComposerAttachmentSource {
  kind: EmailAttachmentSourceKind;
  config?: Record<string, unknown>;
}

/**
 * What `onUploadLocalAttachment` returns: the `sprk_document` it created for a locally picked file.
 *
 * `discard` (optional) deletes THAT document again, through the host's existing document delete. The composer calls it
 * only for a document this composer instance uploaded and that no email can reference: the file was removed from the
 * draft, the user discarded the email (or cancelled after a send that provably sent nothing), or the upload finished
 * after the composer was gone, so its id never reached anyone. It is never called after a successful send, nor after a
 * failed send that may have gone out (no response, 5xx, 2xx without an id): a sent email's attachment row would be
 * silently unlinked, not refused. A document picked from existing records never has one. A host whose upload returns no
 * `discard` keeps today's behaviour (the document stays).
 */
export interface IUploadedLocalAttachment {
  documentId: string;
  driveItemId?: string;
  linkUrl?: string;
  discard?: () => Promise<void>;
}

/**
 * A single attachment tracked by engine state, regardless of source.
 *
 * `documentId` (a `sprk_document` GUID) is what `sendCommunication()`'s
 * `attachmentDocumentIds` field actually expects — email attachments are
 * always tracked Documents; the server resolves each to its backing SPE
 * File (see communicationApi.ts file-level note; R4 W0 owner decision,
 * 2026-07-14 — corrects the earlier R3 "these are raw driveItem ids"
 * misread). `driveItemId` is carried as supplementary SPE metadata (e.g.
 * useful for a future preview/download affordance) but is NOT what gets
 * sent. Items without a resolved `documentId` (e.g. a freshly-picked local
 * `File` awaiting upload-to-Document) are tracked for display/cap purposes
 * but excluded from the outbound send payload until resolved — see
 * `EmailComposer.tsx` `mapStateToSendRequest`.
 */
export interface IAttachmentItem {
  /** Stable client-side key (not necessarily a Dataverse id). */
  id: string;
  source: EmailAttachmentSourceKind;
  fileName: string;
  sizeBytes: number;
  mimeType?: string;
  /** `sprk_document` GUID — required for the item to be included in the send payload. */
  documentId?: string;
  /** Optional SPE driveItem id, when known (supplementary metadata only — not sent). */
  driveItemId?: string;
  /** Raw browser File — present only for freshly-picked 'local' items pre-upload. */
  file?: File;
  /**
   * Attach-file inclusion checkbox. `undefined`/`true` = included as an attached
   * FILE (its `documentId` flows into `SendCommunicationRequest.AttachmentDocumentIds`);
   * `false` = user deselected. Meaningful on `forward` AND `reply`/`replyAll`
   * (task 104): forward defaults these to `true`, replies default them to `false`.
   */
  selected?: boolean;
  /**
   * Body-link inclusion checkbox (task 104, D1/D2). `true` = insert a hyperlink to
   * this document into the outgoing message body at send time (see
   * `buildBodyWithAttachmentLinks`). Only offered when `linkUrl` is resolvable;
   * an item toggled on but missing `linkUrl` is skipped best-effort (never a hard
   * send failure).
   */
  linkSelected?: boolean;
  /**
   * Optional host-resolved URL to the document, used by the body-link path. The
   * engine is context-agnostic (ADR-012) and never builds this itself — the host
   * (e.g. the CommunicationActions PCF) supplies it (a Dataverse record deep-link
   * to the `sprk_document`). Absent → the "link" toggle is not offered for the item.
   */
  linkUrl?: string;
  /**
   * Set only on a local file THIS composer (or the compose-only step that restored it) uploaded: deletes that one
   * `sprk_document` row again (task 220, #2813; from `IUploadedLocalAttachment.discard`). Picked and host-passed
   * documents never have it. Called only through `uploadDiscard.ts` (never after a send that carried it may have gone
   * out). Not sent and not persisted.
   */
  discard?: () => Promise<void>;
}

/**
 * One entity target in the composer's record-lookup menu (owner UAT round 5) — the
 * RegardingResolver pattern: a search icon opens a menu of these, and choosing one runs
 * the host's `onLookupRecord`.
 */
export interface IRecordLookupTarget {
  /** Entity logical name, e.g. `sprk_matter`, `sprk_document`, `contact`. */
  logicalName: string;
  /** User-facing label shown in the lookup menu. */
  displayName: string;
}

/**
 * A record the user picked via the host's `onLookupRecord` (RegardingResolver-style
 * `Xrm.Utility.lookupObjects`). A `sprk_document` pick is added to the attachments
 * (Attach/Link per row); any OTHER record type is inserted as a link in the body.
 */
export interface IPickedRecord {
  entityType: string;
  id: string;
  name: string;
  /** Host-built record URL (deep-link) — used for the body link / the document Link option. */
  url?: string;
  /** File size in bytes when the pick is a document (optional). */
  sizeBytes?: number;
}

/**
 * A selectable email template (Wave E, owner UAT 2026-07-30). Minimal shape the compose
 * template picker needs to LIST OOB Dataverse `template` records — the host resolves these
 * via `Xrm.WebApi` (see `createXrmEmailComposeHandlers.onListEmailTemplates`).
 */
export interface IEmailTemplateSummary {
  /** Dataverse `template` row id (`templateid`). */
  id: string;
  /** Display title (`title`). */
  name: string;
}

/**
 * A template list that says whether it is complete (ontology task 189, #3806). The BFF's
 * `GET /api/communications/templates` stops at 500 templates and sets `truncated`; the composer then
 * tells the user the list is not complete instead of cutting it silently (NFR-03). A host may still
 * return a plain array (complete by definition), as the Xrm hosts do.
 */
export interface IEmailTemplateList {
  templates: IEmailTemplateSummary[];
  /** True when more templates exist than were listed. */
  truncated: boolean;
}

/**
 * The RENDERED template (Wave E). Returned by the host's render callback, which calls the
 * BFF `POST /api/communications/template/render` so `{!entity.field}` field codes merge from
 * the confirmed PRIMARY regarding record. `isHtml` drives the composer body format.
 */
export interface IEmailTemplateRenderResult {
  subject: string;
  body: string;
  isHtml: boolean;
}

/**
 * One AI-draft quick action offered by the compose "sparkle" menu (Wave E). `intent` is a stable
 * key the host maps to a server-side prompt (admin-editable — the label is UI-only). The engine
 * ships a default set; a host may override via {@link IEmailComposerProps.aiDraftActions}.
 */
export interface IEmailAiDraftAction {
  /** Stable intent key sent to the host (e.g. 'reply', 'concise', 'formal'). */
  intent: string;
  /** Menu label shown to the user. */
  label: string;
}

/**
 * Request the composer hands to the host's AI-draft callback (Wave E). The host builds the actual
 * prompt server-side from `intent` (+ `userInstruction` for the free-text "Enter prompt" action)
 * and the supplied body/subject context, calls the BFF, and returns the drafted text.
 */
export interface IEmailAiDraftRequest {
  /** The picked action's {@link IEmailAiDraftAction.intent}, or `'custom'` for the free-text prompt. */
  intent: string;
  /** Free-text instruction for the `'custom'` intent (the "Enter prompt" action). */
  userInstruction?: string;
  /** Current message body (HTML or plain per {@link isHtml}) — the text to refine or reply to. */
  currentBody: string;
  /** Whether {@link currentBody} is HTML (drives how the host frames the prompt + reads the result). */
  isHtml: boolean;
  /** Current subject, for context. */
  subject?: string;
}

/** The AI-drafted body (Wave E). `isHtml` drives the composer body format; defaults to the request's when omitted. */
export interface IEmailAiDraftResult {
  text: string;
  isHtml?: boolean;
  /** Whether some of the draft's formatting is not in {@link text}; the composer then says so. */
  formattingLeftOut?: boolean;
}

/** Files a hosting wizard has already uploaded, offered as a pre-checked attachment source. */
export interface IWizardContext {
  uploadedFiles: {
    documentId: string;
    driveItemId: string;
    fileName: string;
    mimeType: string;
    sizeBytes: number;
  }[];
}

// ---------------------------------------------------------------------------
// Recipients
// ---------------------------------------------------------------------------

/**
 * A single To/Cc/Bcc recipient. `resolved: true` means the entry came from
 * `onSearchRecipients` (directory match); `false`/`undefined` means free-text
 * (validated by regex on commit) — see `RecipientField` (§5.6.1).
 */
export interface IRecipient {
  email: string;
  displayName?: string;
  resolved?: boolean;
  /**
   * Originating `ILookupItem.id` when `resolved === true`. Together with
   * {@link entityType}, this identifies the resolved `contact`/`systemuser`
   * record (task 060, FR-10) — previously "audit/debug only"; now also
   * consumed by callers (e.g. `TimelineComposeBox`) that want to know a
   * recipient resolved to a typed Dataverse identity rather than free text.
   */
  sourceId?: string;
  /**
   * Dataverse logical name of the resolved record (`contact`/`systemuser`),
   * mirrored from `ILookupItem.entityType` when `resolved === true` (task 060,
   * FR-10). Undefined for free-text recipients. Additive/optional — existing
   * callers that never set it are unaffected.
   */
  entityType?: 'contact' | 'systemuser';
}

/**
 * One advanced-lookup pick that could not be turned into a recipient: the record's display name and a short,
 * user-facing reason ("the record could not be read ...", "it has no email address on file").
 */
export interface IRecipientLookupSkip {
  /** The picked record's display name (a generic label when the picker gave none). */
  name: string;
  /** Why it was not added, as a clause that follows "Could not add {name}: ". */
  reason: string;
}

/**
 * What `onLookupRecipients` may return: the recipients to append, optionally carrying `skipped` - the picks that
 * could not be resolved. It IS an `IRecipient[]`, so a host that declares the narrower `Promise<IRecipient[] | null>`
 * still compiles; only the composer reads `skipped` and shows it, instead of dropping a pick silently.
 */
export type IRecipientLookupResult = IRecipient[] & { skipped?: IRecipientLookupSkip[] };

// ---------------------------------------------------------------------------
// Validation contract (design §5.8)
// ---------------------------------------------------------------------------

/**
 * Canonical validation codes — the ONE set used everywhere. Never duplicate
 * these as ad-hoc strings per caller (constraint: "project" in task 020 POML).
 *
 * `FROM_REQUIRED` / `FROM_NOT_APPROVED` are BFF-authoritative: the client has
 * no reliable signal to raise them from `validate()` (sender identity /
 * approved-sender allow-list are server-side concepts), so these two codes
 * are reserved for mapping `SendCommunicationError.code` onto the same
 * canonical taxonomy rather than being raised locally. See `EmailComposer.reducer.ts`.
 */
export type ValidationErrorCode =
  | 'TO_REQUIRED'
  | 'TO_INVALID_EMAIL'
  | 'TO_TOO_MANY'
  | 'SUBJECT_REQUIRED'
  | 'BODY_REQUIRED'
  | 'ATTACHMENT_TOO_LARGE'
  | 'ATTACHMENTS_TOO_MANY'
  | 'ATTACHMENT_BLOCKED_TYPE'
  | 'ATTACHMENT_LINK_UNAVAILABLE'
  | 'FROM_REQUIRED'
  | 'FROM_NOT_APPROVED';

export interface IValidationError {
  field: 'to' | 'subject' | 'body' | 'attachments' | 'from';
  code: ValidationErrorCode;
  message: string;
}

export interface IValidationResult {
  ok: boolean;
  errors: IValidationError[];
}

// ---------------------------------------------------------------------------
// Source record (view / reply / forward / draft pre-fill)
// ---------------------------------------------------------------------------

/**
 * The existing `sprk_communication` record backing `view`/`reply`/`forward`/
 * `draft` modes. Context-agnostic per ADR-012: the ENGINE never fetches this
 * itself (no `Xrm.WebApi` / `IDataService` in its prop surface) — the host
 * (Code Page, task 041) reads the record and passes it in. `deriveReplyState`
 * / `deriveForwardState` / `deriveDraftState` (EmailComposer.reducer.ts) are
 * pure functions over this shape.
 */
export interface ISourceCommunicationRecord {
  communicationId: string;
  from: string;
  to: string[];
  cc?: string[];
  subject: string;
  body: string;
  bodyFormat: EmailComposerBodyFormat;
  sentAt?: string;
  attachments?: IAttachmentItem[];
  associations?: ICommunicationAssociation[];
}

// ---------------------------------------------------------------------------
// Engine state + actions
// ---------------------------------------------------------------------------

export interface EmailComposerState {
  mode: EmailComposerMode;
  mount: EmailComposerMount;
  communicationId?: string;
  to: IRecipient[];
  cc: IRecipient[];
  bcc: IRecipient[];
  subject: string;
  body: string;
  bodyFormat: EmailComposerBodyFormat;
  /**
   * The quoted previous-thread block (attribution header + original message body) for a
   * reply/forward as the composer was opened with it, WITHOUT the leading room above it. An AI
   * draft uses its first block to find the quote in the current body (`splitAtQuotedThread`) and
   * keeps what stands there: the previous thread must survive an AI draft and be included when the
   * reply/forward is sent (owner UAT 2026-08-03 R5 items 1/2). Absent for new/compose/draft/view.
   */
  quotedThread?: string;
  attachments: IAttachmentItem[];
  sendMode: CommunicationSendMode;
  fromMailbox?: string;
  archiveToSpe: boolean;
  associations: ICommunicationAssociation[];
  /**
   * "Internal Only" switch (task 068). Starts `false`; starts `true` for a reply/forward whose source is known
   * internal-only (`sourceIsInternalOnly`) or when the target thread is known Private (`threadIsPrivate`).
   * Sent as an explicit boolean, except for an untouched reply/forward whose source flag is unknown (see
   * `internalOnlyTouched`, `sourceIsInternalOnly`), where it is omitted so the BFF raises it.
   */
  isInternalOnly: boolean;
  /** True once the user has toggled the switch (`SET_INTERNAL_ONLY`); `RESET` clears it. */
  internalOnlyTouched: boolean;
  /** The host-supplied `sourceIsInternalOnly`; `undefined` = the host does not know the source's flag. */
  sourceIsInternalOnly?: boolean;
  isDirty: boolean;
  isSending: boolean;
  isSavingDraft: boolean;
  validation: IValidationResult;
  /** True for `mode === 'view'` — sub-components render read-only. */
  readOnly: boolean;
}

export type EmailComposerAction =
  | { type: 'SET_FIELD'; field: 'subject' | 'body' | 'fromMailbox'; value: string }
  | { type: 'SET_BODY_FORMAT'; value: EmailComposerBodyFormat }
  | { type: 'SET_RECIPIENTS'; field: 'to' | 'cc' | 'bcc'; value: IRecipient[] }
  | { type: 'SET_SEND_MODE'; value: CommunicationSendMode }
  | { type: 'SET_ARCHIVE_TO_SPE'; value: boolean }
  | { type: 'SET_INTERNAL_ONLY'; value: boolean }
  | { type: 'SET_MODE'; mode: EmailComposerMode; patch?: Partial<EmailComposerState> }
  | { type: 'ADD_ATTACHMENT'; item: IAttachmentItem }
  | { type: 'REMOVE_ATTACHMENT'; id: string }
  | {
      type: 'RESOLVE_ATTACHMENT_DOCUMENT';
      id: string;
      documentId: string;
      driveItemId?: string;
      linkUrl?: string;
      discard?: () => Promise<void>;
    }
  | { type: 'TOGGLE_ATTACHMENT_SELECTED'; id: string }
  | { type: 'TOGGLE_ATTACHMENT_LINK'; id: string }
  | { type: 'ADD_ASSOCIATION'; association: ICommunicationAssociation }
  | { type: 'SET_PRIMARY_ASSOCIATION'; association: ICommunicationAssociation }
  | { type: 'REMOVE_ASSOCIATION'; entityType: string; entityId: string }
  | { type: 'SET_VALIDATION_ERRORS'; result: IValidationResult }
  | { type: 'BEGIN_SEND' }
  | { type: 'END_SEND' }
  | { type: 'BEGIN_SAVE_DRAFT' }
  | { type: 'END_SAVE_DRAFT' }
  | { type: 'RESET'; state: EmailComposerState };

// ---------------------------------------------------------------------------
// Conversation context (R3 task 020, FR-07) — additive, optional
// ---------------------------------------------------------------------------

/** A lightweight, clickable record reference rendered in the composer (FR-07). */
export interface IComposerRecordLink {
  /** Absolute or app-relative URL to the record. */
  url: string;
  /** Human label (e.g. "Matter: Smith v. Jones"). */
  label: string;
}

// ---------------------------------------------------------------------------
// Props contract (design §5.4)
// ---------------------------------------------------------------------------

export interface IEmailComposerProps {
  // — Mode & mount —
  mode: EmailComposerMode;
  mount: EmailComposerMount;

  // — Auth (injected per shared-lib decoupling rule, ADR-028) —
  authenticatedFetch: AuthenticatedFetchFn;
  /** Host only, no `/api` — forwarded to `sendCommunication()`'s `bffBaseUrl`. */
  bffBaseUrl?: string;

  // — Source data (required for view/reply/forward/draft; see ISourceCommunicationRecord) —
  communicationId?: string;
  sourceRecord?: ISourceCommunicationRecord;

  // — Pre-fill (compose mode) —
  initialTo?: string[];
  initialCc?: string[];
  /** Task 190 (D-222): starting Bcc, so a host that commits Bcc (the decision wizard's inquiry step) restores it when the composer remounts. */
  initialBcc?: string[];
  initialSubject?: string;
  initialBody?: string;
  initialBodyFormat?: EmailComposerBodyFormat;
  /**
   * D-5 fix (spaarkeai-assistant-enhancements-r3 task 025, hand-off from task 024
   * Step 9.5): the quoted-thread block for a reply/forward opened via the
   * PROPS-ONLY path (no `sourceRecord` — e.g. `useEmailComposeActions.openComposer`,
   * which composes `initialBody` itself via the Layer-1 `deriveComposerFields` /
   * `buildQuotedThread`). Without this, `state.quotedThread` stays empty on that
   * path (only `deriveReplyState`/`deriveForwardState` — the `sourceRecord` path —
   * populate it), so the in-dialog AI sparkle (`runAiDraft`, which finds the quote in
   * the body by it) silently DROPS an already-seeded quoted thread on the
   * first re-draft. Seed it here so the props-only path reaches the SAME parity as
   * the `sourceRecord` path. Ignored when `sourceRecord` is present (the derived
   * `patch.quotedThread` from `deriveReplyState`/`deriveForwardState` wins, per
   * `initialState`'s `{...base, ...patch}` merge) — purely additive, no behavior
   * change for hosts that pass `sourceRecord`.
   */
  initialQuotedThread?: string;

  // — Associations —
  associations?: ICommunicationAssociation[];
  /** Default `true` — renders `associations[]` as read-only Fluent Tags via `AssociationChips`. */
  showAssociations?: boolean;
  /**
   * Default `true`. `false` keeps the "Related to" chips but makes them NOT removable (no ×): a host that files the email
   * under a record it fixed (the MCP host's regarding matter) must not let the user detach it.
   */
  associationsRemovable?: boolean;
  /**
   * Default `true`. `false` hides the "Bcc" toggle and field (the host's send route carries no Bcc). A host that hides it
   * must refuse a request that still carries `bcc`, rather than drop it.
   */
  showBcc?: boolean;
  /**
   * Default `true`. `false` hides the "External | Internal Only" control (the host's send route carries no
   * `isInternalOnly`); a compose send then carries `isInternalOnly: false`.
   */
  showInternalOnly?: boolean;

  // — "Internal Only" (task 068; owner 2026-10-14) — both optional/additive —
  /**
   * The source communication of a reply/forward is known to be internal-only (`sprk_isinternalonly`): the
   * "Internal Only" switch starts on. Ignored for compose/draft/view. Pass `false` when the source is known
   * NOT internal. Omitted = the host does not know: the switch starts off, and while the user leaves it
   * untouched the send OMITS `isInternalOnly` so the BFF raises an internal or unreadable source (task 065).
   * An explicit `false` wins over that raise, which is why the field is omitted rather than sent as `false`.
   */
  sourceIsInternalOnly?: boolean;
  /**
   * The target thread is KNOWN to be Private: the switch shows on and disabled and the send carries
   * `isInternalOnly: true`. Hosts pass it only when they already hold the thread's privacy — never read it
   * from Dataverse just for this; the BFF floor (task 065) covers a Private/unknown thread regardless.
   */
  threadIsPrivate?: boolean;

  // — Conversation context (R3 task 020, FR-07/FR-19) — all optional/additive —
  /**
   * Active conversation thread id. When set, it is carried into the send
   * payload (`SendCommunicationOptions.threadId`) so the backend pins the sent
   * email to this thread (FR-19) — via the EXISTING send path, NOT a new send
   * branch (ADR-045). Undefined = today's behavior (server find-or-create).
   */
  threadId?: string;
  /**
   * Optional record-link affordance rendered below the linked-record chips
   * (FR-07) — a lightweight "this email is about <record>" link. Purely
   * presentational; auto-association + thread pinning are handled by
   * `associations` (ADR-024 mechanism) + `threadId`, not by this link.
   * Unsafe-scheme urls (`javascript:`/`data:`/`vbscript:`) degrade to a
   * non-clickable label.
   */
  recordLink?: IComposerRecordLink;

  // — Attachment sources —
  /** Default `['wizard','related','local','spe']` when `wizardContext` present, else `['local','related','spe']`. */
  attachmentSources?: IComposerAttachmentSource[];
  wizardContext?: IWizardContext;
  /**
   * Source-communication attachments offered for inclusion on reply/replyAll/forward
   * (task 104, D1/D2). Used by hosts that seed via the `initial*` props rather than
   * `sourceRecord` (e.g. the CommunicationActions PCF, which derives Re:/Fwd: fields
   * itself). Each item's attach-file default is applied per mode when `selected` is
   * left `undefined`: forward → included, reply/replyAll → offered-but-off. Ignored
   * when `sourceRecord` is supplied (that path derives attachments from the record).
   */
  initialAttachments?: IAttachmentItem[];

  /**
   * Resolve a locally-picked file to a governed `sprk_document` (task 042 /
   * FR-20 attach-on-compose). The engine is context-agnostic (ADR-012) and
   * owns no upload transport — the HOST injects this, wired to its EXISTING
   * Document-upload surface (e.g. `POST /api/documents`); it is NOT a new send
   * or upload path in the send engine (ADR-045). When provided, a local pick
   * that passes the CHAT-ATTACHMENT-POLICY 25 MB + MIME gate is uploaded and
   * the returned `documentId` is patched onto the attachment so it flows into
   * the existing `sendCommunication()` `attachmentDocumentIds`. When OMITTED,
   * local picks remain display-only (the pre-task-042 behavior — back-compat)
   * and are excluded from the send payload until resolved. Rejection (throw)
   * removes the item and surfaces an inline error; it never blocks the send of
   * the already-resolved attachments.
   *
   * An optional `linkUrl` (the uploaded document's SPE web URL) is patched onto
   * the attachment too — it lights up the per-row **Link** toggle so the author
   * can opt into inserting a body link to the doc alongside (or instead of)
   * attaching the bytes (owner UAT 2026-07-30, item 9b). Omit it to offer
   * Attach only.
   *
   * An optional `discard` lets the composer remove the document again when the
   * email is not sent (see {@link IUploadedLocalAttachment}). Omit it and the
   * uploaded document is left in place, as before.
   */
  onUploadLocalAttachment?: (file: File) => Promise<IUploadedLocalAttachment>;
  /**
   * Resolve the body link for a governed `sprk_document` the author toggled **Link** on. Called AT SEND
   * for every such attachment that has a `documentId`; the returned URL REPLACES the attachment's
   * `linkUrl` in the body-link block.
   *
   * **Task 098 (owner decision 2026-10-05): the link is the Spaarke RECORD link, never a file sharing
   * link** — documents live in SharePoint Embedded, where Graph refuses sharing links; external recipients
   * open the file through the external access platform. Return `null` (or throw) when no record link can
   * be built: the engine then OMITS that link (never keeps an internal SPE URL) and refuses the send with
   * an `ATTACHMENT_LINK_UNAVAILABLE` message on the attachments field, so the author sees why and can
   * untick Link. Context-agnostic (ADR-012): the host builds the URL (`createXrmEmailComposeHandlers`).
   * Omitted → links keep their original `linkUrl`, unchanged. (The name is historical.)
   */
  onResolveShareLink?: (documentId: string) => Promise<string | null>;

  // — Recipient directory lookup (RecipientField) —
  /** Mirrors `searchUsersAndContacts(dataService, query)` shape, pre-bound by the host. */
  onSearchRecipients?: (query: string) => Promise<ILookupItem[]>;
  /**
   * Advanced recipient lookup (owner UAT 2026-07-24): clicking a field's To/Cc/Bcc label box
   * opens the host's OOB people picker (`Xrm.Utility.lookupObjects` over contact + systemuser)
   * and resolves the picked record(s) to email address(es). Additive to the typeahead — the
   * user can still type. Returns the recipients to append (or empty/null if cancelled).
   */
  onLookupRecipients?: (field: 'to' | 'cc' | 'bcc') => Promise<IRecipient[] | IRecipientLookupResult | null>;

  /**
   * Record-lookup targets for the attachments "look up a record" tool (owner UAT round 5).
   * When supplied with {@link onLookupRecord}, a search icon opens a menu of these entity
   * types (RegardingResolver pattern). A `sprk_document` pick attaches (Attach/Link); any
   * other type inserts a link to the record in the message body.
   */
  recordLookupCatalog?: IRecordLookupTarget[];
  /**
   * Runs the host lookup for the chosen entity type (RegardingResolver-style
   * `Xrm.Utility.lookupObjects`) and returns the picked record (or null if cancelled).
   * Context-agnostic (ADR-012): the host owns the Xrm bridge + the record URL.
   */
  onLookupRecord?: (entityType: string) => Promise<IPickedRecord | null>;
  /**
   * Add a relationship to the communication (owner UAT 2026-07-24, connector toolbar icon).
   * The host runs `Xrm.Utility.lookupObjects` across the regarding catalog and WRITES the
   * association (Option B: same `applyRegardingSelection` path the CommunicationConnections
   * "Link another" uses), then returns the picked record so the composer shows it in the
   * "Related to" section. Context-agnostic (ADR-012): the host owns the Xrm bridge + write.
   */
  onAddRelationship?: () => Promise<IPickedRecord | null>;

  // — Template picker (Wave E, owner UAT 2026-07-30) — additive/optional —
  /**
   * Lists selectable email templates (OOB Dataverse `template` records). Host-resolved via
   * `Xrm.WebApi`, or via the BFF `GET /api/communications/templates` for a host without Xrm
   * (`createBffEmailComposeHandlers`). Returns either the plain list, or `{ templates, truncated }`
   * — with `truncated: true` the picker says only the first templates are listed. The toolbar
   * template button renders ONLY when BOTH this and {@link onRenderEmailTemplate} are supplied AND
   * the composer is editable; omit either → hidden.
   */
  onListEmailTemplates?: () => Promise<IEmailTemplateSummary[] | IEmailTemplateList>;
  /**
   * Renders a chosen template — the host calls the BFF `POST /api/communications/template/render`,
   * passing the confirmed PRIMARY regarding (`associations[0]`) so `{!entity.field}` codes merge
   * from that record — and returns the subject/body to fill. Context-agnostic (ADR-012): the host
   * owns auth + the BFF URL.
   */
  onRenderEmailTemplate?: (args: {
    templateId: string;
    regardingEntityType?: string;
    regardingRecordId?: string;
  }) => Promise<IEmailTemplateRenderResult>;

  // — AI draft "sparkle" (Wave E, owner UAT 2026-07-30) — additive/optional —
  /**
   * Generates/refines the message body via AI. The toolbar sparkle button renders ONLY when this
   * is supplied AND the composer is editable; omit → hidden. The host owns the BFF call + prompt
   * text (the intents are stable keys, the prompts are server-side/admin-editable). Context-agnostic
   * (ADR-012): the engine passes the current body/subject and applies the returned text.
   */
  onDraftWithAi?: (req: IEmailAiDraftRequest) => Promise<IEmailAiDraftResult>;
  /**
   * Overrides the default sparkle quick-actions (Draft a reply / Summarize the thread / Make it
   * concise / Formal tone / Friendly tone / Fix grammar & tone). The free-text "Enter prompt" action
   * is always appended. Optional — omit to use the defaults.
   */
  aiDraftActions?: IEmailAiDraftAction[];

  // — Send-side behavior —
  /**
   * FIXES the send mode + hides the From switcher (host-locked). Use when the caller
   * mandates one mailbox. For a DEFAULT that the user can still change, use
   * {@link defaultSendMode} instead.
   */
  sendMode?: CommunicationSendMode;
  /**
   * Seeds the INITIAL send mode while leaving the From switcher interactive (owner UAT
   * 2026-07-30, item 3). The email surface passes `'user'` so a reply/new defaults to
   * sending from the signed-in user, switchable to the Spaarke shared mailbox. Ignored
   * when {@link sendMode} is set (that path locks the mode). Default `'sharedMailbox'`.
   */
  defaultSendMode?: CommunicationSendMode;
  fromMailbox?: string;
  /** Archive sent `.eml` to SPE. Default `true`. */
  archiveToSpe?: boolean;

  // — Validation & feature gates —
  allowEmptyBody?: boolean;
  /** Default 50 (matches BulkSend cap). */
  maxRecipients?: number;

  // — Draft persistence (no BFF draft endpoint exists yet — see EmailComposer.tsx `saveDraft`) —
  onSaveDraftRequest?: (state: EmailComposerState) => Promise<{ communicationId: string }>;

  // — Callbacks (inline mount) —
  onStateChange?: (state: EmailComposerState) => void;

  // — Callbacks (dialog/page mount) —
  onSent?: (result: { communicationId: string }) => void;
  onCancel?: () => void;
  /**
   * Notified of EVERY failed send — a server refusal, an expired sign-in, and a request that never
   * reached the server (normalized to status 0 / code `NETWORK`). It is a notification, not a
   * hand-off: the engine still shows its "Email not sent" dialog unless the host sets
   * {@link sendFailureDisplay} to `'host'`. Logging here is fine; it never silences the user.
   * Not called when the send is refused before the request with an inline message (an unresolved
   * Spaarke record link) — that message is already on screen.
   */
  onError?: (err: SendCommunicationError) => void;
  /**
   * Who tells the user that a send failed (owner decision 2026-10-09 — a failed send is never silent).
   * - `'dialog'` (default): the engine shows a descriptive "Email not sent" dialog over the composer
   *   (`describeSendFailure`); the composer stays open with the draft intact, and closing the dialog
   *   returns focus to the composer.
   * - `'host'`: the host shows the failure itself (a toast / MessageBar driven by `onError`, or the
   *   rejection of an imperative `send()`). Set it ONLY when the host really renders that message —
   *   an `onError` that just logs leaves the user with nothing.
   * Governs SEND only: a failed Save Draft always shows its own "Draft not saved" message (there is no
   * draft `onError` a host could show it from).
   */
  sendFailureDisplay?: 'dialog' | 'host';
  onSaveDraft?: (result: { communicationId: string }) => void;

  // — View-mode navigation callbacks (host handles the actual mode switch —
  //   e.g. Code Page re-navigates with `?mode=reply&id=...` per design §7.5;
  //   the engine only surfaces the button clicks) —
  onEdit?: () => void;
  onReply?: () => void;
  onForward?: () => void;
  /** View mode only: whether the underlying record's statuscode is Draft (enables the Edit button). */
  isDraftRecord?: boolean;

  /** Optional className applied to the root layout container. */
  className?: string;

  // — Dialog maximize/restore (owner UAT 2026-07-30, item 11) — additive/optional —
  /**
   * When supplied, the chromed header renders a maximize/restore button next to the
   * close (X) affordance. The host (e.g. `SendEmailDialog`) owns the actual surface
   * sizing — the engine only surfaces the toggle click. Omitted → no button (every
   * existing caller is unaffected). Context-agnostic (ADR-012): the engine never sizes
   * a host surface itself.
   */
  onToggleMaximize?: () => void;
  /** Current maximize state — drives the button's icon + label. Only meaningful with {@link onToggleMaximize}. */
  isMaximized?: boolean;

  /**
   * #713 chrome seam (spaarke-modal-system follow-up, 2026-08-03): the HOST owns
   * the window chrome. When true, the engine suppresses its own header (title +
   * `ModalWindowControls`) so a shell that already draws both — `SprkModal` in
   * the canonical `SendEmailDialog` wrapper — doesn't double-render chrome. The
   * body, fields, and `ComposerActionBar` are unchanged. Only meaningful for
   * chromed mounts (`dialog`/`page`); inline mount never draws chrome anyway.
   * Omitted (every pre-seam caller) → the engine draws its own header, as before.
   */
  hostOwnsChrome?: boolean;

  /**
   * Compose-only (spaarke-ontology-platform-r1 task 160, D-179): the host only COLLECTS the email and sends it itself later
   * (the decision wizard's budget inquiry is sent by the BFF when the decision is recorded). When true the engine hides the
   * Send button, the From row (switcher and static sender text) and the External / Internal Only tags, and its own
   * `send()` and `saveDraft()` reject with no network call and no host callback. The host reads the fields through
   * `onStateChange`. Independent of {@link hostOwnsChrome}. Omitted (every existing caller): unchanged.
   */
  composeOnly?: boolean;

  /**
   * Compose-only hosts only (spaarke-ontology-platform-r1 task 182, owner D-219 Q2): show the From row — "From:" and the
   * sender choice (My mailbox / Spaarke shared mailbox, or the fixed sender when {@link sendMode} is set) — WITHOUT the Send
   * button, so the user picks the mailbox the host will send from. The choice is `state.sendMode` in `onStateChange`.
   * Ignored without {@link composeOnly}. Omitted (every other compose-only host, e.g. the decision wizard): the row stays hidden.
   */
  composeOnlyShowsFrom?: boolean;

  /**
   * Optional override for the chromed (page/dialog mount) header title. When
   * supplied, it REPLACES the mode-derived word ('Reply'/'Forward'/'New
   * Email'/…) — e.g. a caller can show `Reply: <subject>`. Additive/optional:
   * omitted (the default for every existing caller) → the mode-derived title is
   * used, unchanged. Ignored for the `inline` (wizard) mount, which renders no
   * header.
   */
  titleOverride?: string;
}

// ---------------------------------------------------------------------------
// Imperative handle
// ---------------------------------------------------------------------------

export interface IEmailComposerHandle {
  /** Returns errors; does not throw. */
  validate(): IValidationResult;
  send(): Promise<{ communicationId: string }>;
  saveDraft(): Promise<{ communicationId: string }>;
  getState(): EmailComposerState;
  /**
   * The user asked to close (a host's own close control, e.g. `SendEmailDialog`'s ×). Same path as the composer's
   * Cancel: a draft with typed content asks "Discard this email?" first; on discard (or when there is nothing to lose)
   * the documents this composer uploaded are removed (see `IUploadedLocalAttachment.discard`) and `onCancel` runs.
   */
  requestCancel(): void;
}

/** Ref type alias used by wrapper components (task 021). */
export type EmailComposerRef = React.Ref<IEmailComposerHandle>;
