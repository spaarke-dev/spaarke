/**
 * communicationApi.ts
 *
 * Typed client wrapper around `POST /api/communications/send`. The BFF
 * endpoint accepts the request shape defined in
 * `Sprk.Bff.Api/Services/Communication/Models/SendCommunicationRequest.cs`.
 *
 * IMPORTANT — `attachmentDocumentIds` semantics (CORRECTED 2026-07-14, R4 W0)
 * ----------------------------------------------------------------------------
 * `AttachmentDocumentIds` correctly carries Dataverse **`sprk_document`
 * GUIDs** — email attachments are always tracked Documents; the server
 * resolves each Document to its backing SPE File internally. The prior R3
 * assessment ("the BFF expects raw SPE driveItem IDs, not sprk_document
 * GUIDs") was a misread of `DownloadAndBuildAttachmentsAsync` and has been
 * retracted by the project owner (see `projects/email-communication-solution-r4/
 * current-task.md` "Key W0 decisions" + `[[email-r4-attachment-id-semantics]]`).
 * `DocumentEmailWizard` sending `sprk_document` GUIDs here is correct
 * behavior, not a bug — **do not "fix" it and do not rename this field.**
 *
 * This wrapper is intentionally a thin pass-through and does no translation.
 *
 * Constraints:
 *   - Does NOT import from `@spaarke/auth` directly — `authenticatedFetch`
 *     is injected so the shared library stays decoupled from a particular
 *     auth bootstrapping strategy (PCF vs. Code Page differ).
 *   - Handles BOTH fetch shapes hosts inject: `@spaarke/auth`'s, which THROWS
 *     `ApiError`/`AuthError` for a non-2xx, and the Outlook pane's / external
 *     SPA's, which RETURNS the non-2xx response. Either becomes the same
 *     {@link SendCommunicationError}.
 *   - Returns `{ communicationId }` extracted from the BFF's
 *     `SendCommunicationResponse` (which carries additional fields the UI
 *     does not currently consume).
 *
 * `SendCommunicationError` (task 020 boundary note)
 * --------------------------------------------------
 * Task 022 (FR-13, "sendCommunication() refinements") owns the full typed
 * error contract per design §5.9 / ADR-019. Task 020 (`<EmailComposer />`)
 * depends on `SendCommunicationError` existing here for its `send()` error
 * contract and landed first, so this file additively defines the minimal
 * ProblemDetails-parsing error class task 020 needs — per the task 020 POML's
 * own guidance ("if 022 has not landed when this task runs, import against
 * the interface and coordinate ... define the import boundary cleanly").
 * Task 022 should verify/extend this shape rather than redefining it.
 * NOTE: `attachmentDocumentIds` is NOT renamed here — R4 W0 (owner decision,
 * 2026-07-14) confirmed the existing field name is correct (it carries
 * Dataverse Document GUIDs, not raw driveItem ids as R3 assumed); task 022's
 * FR-13 rename premise is stale and should not be reintroduced.
 */

import type { AuthenticatedFetchFn } from './EntityCreationService';
import { isApiError, isAuthFailure, problemOf } from '../utils/thrownFetchError';

// ---------------------------------------------------------------------------
// Public types
// ---------------------------------------------------------------------------

/**
 * Whether the email is sent via the shared mailbox (app-only) or as the
 * caller (OBO). Matches BFF `SendMode` enum (string form via JsonStringEnumConverter).
 */
export type CommunicationSendMode = 'sharedMailbox' | 'user';

/** Body format options. Matches BFF `BodyFormat`. */
export type CommunicationBodyFormat = 'html' | 'text';

/**
 * Channel to send on. Matches BFF `CommunicationType` (string form via
 * JsonStringEnumConverter — see `Sprk.Bff.Api/Services/Communication/Models/CommunicationType.cs`).
 * Defaults to `'email'` when omitted (BFF default `CommunicationType.Email`).
 * `'message'` = the Spaarke-native Message channel (`CommunicationType.Message` = 100000004; task 062; no ACS transport since r4 task 023).
 */
export type CommunicationChannelType = 'email' | 'message';

/** Entity link to attach to the generated `sprk_communication` record. */
export interface ICommunicationAssociation {
  /** Dataverse logical name (e.g. "sprk_matter", "sprk_document"). */
  entityType: string;
  /** Dataverse record GUID (no braces). */
  entityId: string;
  /** Optional display name (for UI rendering / audit). */
  entityName?: string;
  /** Optional canonical URL to the record (for UI rendering / audit). */
  entityUrl?: string;
}

/**
 * The core records a private message can be "about" (fm task 056). The server accepts exactly these three; the client
 * offers "Send privately" only on them.
 */
export const PRIVATE_CONTEXT_ENTITY_TYPES = ['sprk_matter', 'sprk_project', 'sprk_workassignment'] as const;

export function isPrivateContextEntityType(entityType: string | undefined | null): boolean {
  return !!entityType && (PRIVATE_CONTEXT_ENTITY_TYPES as readonly string[]).includes(entityType);
}

/**
 * The record a private message is about (fm task 056). It decides where the message is SHOWN, never who reads it:
 * only the sender and the named recipient read a private message.
 */
export interface ICommunicationPrivateContext {
  /** One of {@link PRIVATE_CONTEXT_ENTITY_TYPES}. */
  entityType: string;
  /** Record GUID (no braces). */
  id: string;
}

/** Options accepted by {@link sendCommunication}. */
export interface SendCommunicationOptions {
  /**
   * Recipient email addresses. Required (≥ 1) when `communicationType` is
   * `'email'` (default). Not required for `'message'` — a Message addresses by
   * thread, not by recipient list (the BFF's `MessagingChannelSender` does
   * not read `to`); omit or pass `[]`.
   */
  to?: string[];
  /** Optional CC addresses. */
  cc?: string[];
  /** Optional BCC addresses. */
  bcc?: string[];
  /**
   * Subject line. Required when `communicationType` is `'email'` (default).
   * Optional for `'message'` (a Message has no subject concept — the BFF
   * defaults an internal topic when it creates a new thread).
   */
  subject?: string;
  /**
   * Client-only, never sent. An email may go with an empty subject because the server fills it: an email filed under one
   * analysis gets an empty subject and body from the analysis mapping (field-mapping-server-write-path-r1 task 028,
   * FR-17), and the server refuses one that nothing filled. Default `false`: an email needs a subject here.
   */
  serverFillsEmptySubject?: boolean;
  /** Body content (required). HTML by default. */
  body: string;
  /** Body content format. Default `'html'`. */
  bodyFormat?: CommunicationBodyFormat;
  /**
   * Channel to send on. Default `'email'`. Set to `'message'` to send a Spaarke
   * Message (task 062) — dispatches server-side by `sprk_communicationtype`,
   * NOT a second send contract.
   */
  communicationType?: CommunicationChannelType;
  /**
   * "Respond/compose into the current thread" target: the target
   * `sprk_communicationthread` record id (a **bare Dataverse record GUID** — the
   * BFF binds it to `Guid?`, so braces/composite keys are rejected at
   * deserialization with a 400). Honored on BOTH branches:
   *   - `'message'` (task 062, FR-12): stamps the sent message's thread lookup
   *     directly (Dataverse grouping only; NOT thread-session reuse — R2).
   *   - `'email'` (R3 task 005/020, **FR-19**): pins the sent email to this
   *     thread, bypassing the server find-or-create — the same send path
   *     (`AssignExplicitThreadAsync`), NOT a new branch (ADR-045).
   * Omit for the default find-or-create behavior.
   */
  threadId?: string;
  /**
   * Parent message id for reply/respond continuity. For `'email'` this is the
   * RFC-2822 `Internet-Message-Id`; for `'message'` this is the parent
   * `sprk_communication` id. Stamped onto `sprk_communication.sprk_inreplyto`.
   */
  inReplyToMessageId?: string;
  /**
   * `sprk_document` GUIDs for files to attach. See file-level note above —
   * despite historical confusion, this field correctly expects Dataverse
   * Document GUIDs (the server resolves each to its SPE File). Max 150
   * attachments, 35 MB total (enforced server-side).
   */
  attachmentDocumentIds?: string[];
  /**
   * Whether to archive the outbound email as a `.eml` in SPE. Default `false`. The BFF archives an email filed to a record
   * whatever this says (D-217); the flag opts a record-less send in.
   */
  archiveToSpe?: boolean;
  /** Entity associations to link onto the generated `sprk_communication`. */
  associations?: ICommunicationAssociation[];
  /**
   * Reply / Reply All / Forward regarding INHERITANCE (UAT R4 D12-1 / task 124): the SOURCE
   * (parent) `sprk_communication` GUID this draft is composed from. When set, the BFF copies ALL
   * populated `sprk_regarding*` typed lookups (+ denormalized regarding pointer) from that source
   * onto the new record at create time — a direct copy (true inheritance), never an engine
   * re-derivation. Only reply/forward set it; omit for `+ New`/draft/view.
   */
  inheritRegardingFromCommunicationId?: string;
  /**
   * "Internal Only" (owner 2026-10-14): `true` hides the sent communication from every non-systemuser caller
   * (CIAM partners and workforce contacts alike). The compose surfaces (TimelineComposeBox, ConversationView,
   * EmailComposer) send an explicit boolean, except an untouched reply/forward of a source whose flag the host
   * does not know, which omits it. Omitted = the BFF decides (task 065: `false`, or `true` when the source of a
   * reply/forward is internal or unreadable). An explicit `false` is the sender's choice and WINS over that
   * reply/forward raise; only a Private target thread still floors it to `true`.
   */
  isInternalOnly?: boolean;
  /**
   * Private message about a record (fm task 056). Valid only on a `'message'` send to a Direct thread (`threadId` = the
   * pair's thread, `to` empty, no associations). The server checks both people's access to the record and refuses with
   * the `sdap.communication.private.*` codes read by {@link privateSendRefusalMessage}.
   */
  privateContext?: ICommunicationPrivateContext;
  /** Send mode. Default `'sharedMailbox'`. */
  sendMode?: CommunicationSendMode;
  /** Caller-provided correlation ID for tracing. Optional. */
  correlationId?: string;
  /** Optional approved sender mailbox (otherwise the BFF default is used). */
  fromMailbox?: string;
}

/**
 * One named document a Message was sent WITHOUT (messaging-communication-app-r4 task 004, FR-07). The message itself was
 * sent; the composer shows the file as "not attached" and keeps it so the user can send it again.
 */
export interface IAttachmentNotAttached {
  /** The `sprk_document` id the request named in `attachmentDocumentIds`. */
  documentId: string;
  fileName: string;
  /**
   * Why: `ATTACHMENT_NOT_STORED`, `ATTACHMENT_DOWNLOAD_FAILED`, or a code the attachment store
   * refused with (for example `ATTACHMENT_UPLOAD_FAILED`, `ATTACHMENT_TOO_LARGE`). An unknown code still means "not attached".
   */
  reason: string;
}

/**
 * One recipient a Message did NOT reach (messaging-communication-app-r4 task 022, #4502). The message was saved and its sender can
 * read it; this person was given no access and was not notified. Only a Message sent without a `threadId` and filed under no
 * record can have one.
 */
export interface IRecipientNotReached {
  /** The address as the request named it. */
  address: string;
  /** A code such as `SEVERAL_RECIPIENTS` or `NOT_A_SPAARKE_USER`. An unknown code still means "not reached". */
  reason: string;
  /** The reason in words: the text to show. */
  detail: string;
}

/**
 * Successful result of a Message send. Other BFF fields are discarded.
 *
 * `communicationId` is absent only if a 2xx Message response carries none. The server no longer produces that: since r4
 * task 022 a failed record create fails the send with a 503 (`sdap.communication.message_not_saved`), nothing is sent and the
 * caller keeps the draft. The client still tolerates it (a sent message, not a failure) so it never invites a duplicate resend.
 */
export interface SendMessageResult {
  /** GUID of the created `sprk_communication` record; absent when the message was sent without a record. */
  communicationId?: string;
  /**
   * Message sends only: the named documents the message was sent without. Absent (not empty) when every file was
   * attached, for every email send, and for a send with no attachment.
   */
  attachmentsNotAttached?: IAttachmentNotAttached[];
  /** Message sends only: the recipients the message did not reach. Absent (not empty) when there are none. The caller must show them. */
  recipientsNotReached?: IRecipientNotReached[];
}

/** Successful send result (Email, or any send whose type is not known to be a Message). Other BFF fields are discarded. */
export interface SendCommunicationResult extends SendMessageResult {
  /** GUID of the created `sprk_communication` record. An Email send without one is an error, so it is always present. */
  communicationId: string;
}

/** Shape of a parsed ProblemDetails body (RFC 7807 + BFF `errorCode`/`correlationId` extensions). */
interface IProblemDetailsBody {
  /** RFC 7807 problem type URI. */
  type?: string;
  title?: string;
  detail?: string;
  status?: number;
  /** RFC 7807 instance URI (used as a correlation fallback). */
  instance?: string;
  errorCode?: string;
  code?: string;
  correlationId?: string;
  /** ASP.NET Core trace identifier (used as a correlation fallback). */
  traceId?: string;
  /** Email sends: `NotSent`, or `Unknown` when the mail service may have delivered it (EmailChannelSender.cs). */
  sendOutcome?: string;
}

/** The `sendOutcome` of an email the mail service did not confirm: it may have gone out. */
export const SEND_OUTCOME_UNKNOWN = 'Unknown';

/**
 * Typed error thrown by {@link sendCommunication} on any non-2xx response.
 * Parses the BFF's RFC 7807 ProblemDetails body (ADR-019) so callers can
 * branch on `status`/`code` instead of string-matching `message`.
 *
 * Canonical taxonomy note (task 020 / design §5.8-§5.9): `code` may also
 * carry one of the composer's own canonical validation codes
 * (`FROM_REQUIRED`, `FROM_NOT_APPROVED`) when the BFF rejects a send for a
 * sender-identity reason the client cannot pre-validate — see
 * `EmailComposer.types.ts` `ValidationErrorCode`.
 *
 * Construct instances from a failed {@link Response} via the async
 * {@link SendCommunicationError.fromResponse} factory (task 022 / FR-13),
 * which performs the ProblemDetails parse + non-JSON fallback.
 */
export class SendCommunicationError extends Error {
  readonly status: number;
  readonly code: string;
  readonly detail: string;
  readonly correlationId?: string;
  /** What the server knows about the email itself: {@link SEND_OUTCOME_UNKNOWN} when it may have gone out. */
  readonly sendOutcome?: string;

  constructor(status: number, code: string, detail: string, correlationId?: string, sendOutcome?: string) {
    super(`sendCommunication failed (${status}): ${detail}`);
    this.name = 'SendCommunicationError';
    this.status = status;
    this.code = code;
    this.detail = detail;
    this.correlationId = correlationId;
    this.sendOutcome = sendOutcome;
    // Restore the prototype chain (extending built-ins across ES5/ts-jest
    // transpilation targets can otherwise break `instanceof` checks).
    Object.setPrototypeOf(this, SendCommunicationError.prototype);
  }

  /**
   * Build a {@link SendCommunicationError} from a non-OK {@link Response}.
   *
   * Parses the BFF's RFC 7807 ProblemDetails body per ADR-019
   * (`{ type, title, status, detail, instance | traceId, correlationId? }`),
   * mapping `errorCode`/`code` → {@link SendCommunicationError.code},
   * `detail`/`title` → {@link SendCommunicationError.detail}, and
   * `correlationId`/`traceId`/`instance` → {@link SendCommunicationError.correlationId}.
   *
   * Falls back to a minimal error (status only, `HTTP_<status>` code) when the
   * body is absent, non-JSON, or unparseable — never throws while parsing.
   */
  static async fromResponse(response: Response): Promise<SendCommunicationError> {
    const status = response.status;
    try {
      const ct = response.headers.get('content-type') ?? '';
      if (ct.includes('application/problem+json') || ct.includes('application/json')) {
        const body = (await response.json()) as IProblemDetailsBody;
        return SendCommunicationError.fromProblem(status, body);
      }
      const text = await response.text();
      return new SendCommunicationError(status, `HTTP_${status}`, text || `HTTP ${status}`);
    } catch {
      return new SendCommunicationError(status, `HTTP_${status}`, `HTTP ${status}`);
    }
  }

  /**
   * Build a {@link SendCommunicationError} from an already-parsed ProblemDetails body — the same
   * mapping {@link SendCommunicationError.fromResponse} applies. Used for the failure
   * `@spaarke/auth`'s authenticatedFetch THROWS (an `ApiError` whose body it has already consumed).
   * `fallbackDetail` is used when there is no body (or it has neither `detail` nor `title`).
   */
  static fromProblem(
    status: number,
    body: IProblemDetailsBody | Record<string, unknown> | null,
    fallbackDetail?: string
  ): SendCommunicationError {
    const b = (body ?? {}) as IProblemDetailsBody;
    const code = b.errorCode ?? b.code ?? `HTTP_${status}`;
    const detail = b.detail ?? b.title ?? fallbackDetail ?? `HTTP ${status}`;
    const correlationId = b.correlationId ?? b.traceId ?? b.instance;
    return new SendCommunicationError(status, code, detail, correlationId, b.sendOutcome);
  }
}

// ---------------------------------------------------------------------------
// Private-send refusals (fm task 056)
// ---------------------------------------------------------------------------

export const PRIVATE_SEND_CODE_RECIPIENT_ACCESS = 'sdap.communication.private.recipient_access';
export const PRIVATE_SEND_CODE_SENDER_ACCESS = 'sdap.communication.private.sender_access';
export const PRIVATE_SEND_CODE_CHECK_UNAVAILABLE = 'sdap.communication.private.check_unavailable';
export const PRIVATE_SEND_CODE_COLUMNS_MISSING = 'sdap.communication.private.columns_missing';

export const PRIVATE_SEND_RECIPIENT_ACCESS_TEXT = 'Recipient does not have required record access';
export const PRIVATE_SEND_SENDER_ACCESS_TEXT = 'You do not have required record access';
export const PRIVATE_SEND_CHECK_UNAVAILABLE_TEXT =
  'Record access could not be checked right now, so nothing was sent. Please try again in a moment.';
export const PRIVATE_SEND_COLUMNS_MISSING_TEXT = 'Private messages are not available yet in this environment.';
export const PRIVATE_SEND_GENERIC_TEXT = 'The private message could not be sent.';

/**
 * The sentence to show for a failed private send, by the server's refusal code (fm task 056). The recipient and sender
 * texts are the owner's exact wording and say nothing about the cause (a missing right, a No Access entry or a
 * Restricted record all read the same). Any 400 gets the generic text; an unrecognised failure falls back to the
 * error's own detail.
 */
export function privateSendRefusalMessage(err: unknown): string {
  if (err instanceof SendCommunicationError) {
    switch (err.code) {
      case PRIVATE_SEND_CODE_RECIPIENT_ACCESS:
        return PRIVATE_SEND_RECIPIENT_ACCESS_TEXT;
      case PRIVATE_SEND_CODE_SENDER_ACCESS:
        return PRIVATE_SEND_SENDER_ACCESS_TEXT;
      case PRIVATE_SEND_CODE_CHECK_UNAVAILABLE:
        return PRIVATE_SEND_CHECK_UNAVAILABLE_TEXT;
      case PRIVATE_SEND_CODE_COLUMNS_MISSING:
        return PRIVATE_SEND_COLUMNS_MISSING_TEXT;
      default:
        return err.status === 400 ? PRIVATE_SEND_GENERIC_TEXT : err.detail;
    }
  }
  return err instanceof Error ? err.message : PRIVATE_SEND_GENERIC_TEXT;
}

/** True when the failed send was the recipient-side refusal (the one that offers "send as a direct message instead"). */
export function isPrivateRecipientRefusal(err: unknown): boolean {
  return err instanceof SendCommunicationError && err.code === PRIVATE_SEND_CODE_RECIPIENT_ACCESS;
}

/** Dependencies for the wrapper (kept explicit for testability). */
export interface ICommunicationApiClientOptions {
  /** Authenticated fetch (Bearer-attached). Required. */
  authenticatedFetch: AuthenticatedFetchFn;
  /**
   * Optional base URL. When omitted, the URL is sent as a relative path
   * (`/api/communications/send`) and the supplied fetch is expected to
   * resolve it (as `@spaarke/auth`'s `authenticatedFetch` does).
   */
  bffBaseUrl?: string;
}

// ---------------------------------------------------------------------------
// Internal helpers
// ---------------------------------------------------------------------------

/** Map our friendly send-mode string to the BFF enum value. */
function toBffSendMode(mode: CommunicationSendMode | undefined): 'SharedMailbox' | 'User' {
  return mode === 'user' ? 'User' : 'SharedMailbox';
}

/** Map our friendly body-format string to the BFF enum value. */
function toBffBodyFormat(format: CommunicationBodyFormat | undefined): 'HTML' | 'PlainText' {
  return format === 'text' ? 'PlainText' : 'HTML';
}

/** Map our friendly channel string to the BFF `CommunicationType` enum value. */
function toBffCommunicationType(channel: CommunicationChannelType | undefined): 'Email' | 'Message' {
  return channel === 'message' ? 'Message' : 'Email';
}

/** Resolve the request URL using the optional base. */
function resolveUrl(base: string | undefined): string {
  const path = '/api/communications/send';
  if (!base) return path;
  // Trim trailing slash on base, leading slash on path is already present.
  return base.replace(/\/+$/, '') + path;
}

// ---------------------------------------------------------------------------
// sendCommunication
// ---------------------------------------------------------------------------

/**
 * Send a communication via the BFF.
 *
 * Throws {@link SendCommunicationError} on any non-2xx response (including
 * validation errors) — parsed from the BFF's ProblemDetails body per ADR-019,
 * so callers can branch on `status`/`code` rather than string-matching the
 * message. Callers should wrap the call in a try/catch and surface failures to
 * the user. (Argument-shape guards before the request still throw a plain
 * `Error`; both are `instanceof Error`.)
 *
 * `attachmentDocumentIds` carries Dataverse `sprk_document` GUIDs — see the
 * file-level note; the field is NOT renamed and the server resolves each
 * Document to its backing SPE File.
 *
 * @example
 * ```ts
 * import { authenticatedFetch } from '@spaarke/auth';
 * const result = await sendCommunication(
 *   {
 *     to: ['alice@example.com'],
 *     subject: 'Documents for review',
 *     body: '<p>Please see attached.</p>',
 *     bodyFormat: 'html',
 *     attachmentDocumentIds: ['<sprk_document-guid-1>', '<sprk_document-guid-2>'],
 *     associations: [{ entityType: 'sprk_matter', entityId: matterId }],
 *     sendMode: 'sharedMailbox',
 *   },
 *   { authenticatedFetch }
 * );
 * console.log('Communication ID:', result.communicationId);
 * ```
 */
export function sendCommunication(
  opts: SendCommunicationOptions & { communicationType: 'message' },
  client: ICommunicationApiClientOptions
): Promise<SendMessageResult>;
export function sendCommunication(
  opts: SendCommunicationOptions,
  client: ICommunicationApiClientOptions
): Promise<SendCommunicationResult>;
export async function sendCommunication(
  opts: SendCommunicationOptions,
  client: ICommunicationApiClientOptions
): Promise<SendMessageResult> {
  const isMessage = opts.communicationType === 'message';

  // Email (default) keeps its original required-field contract exactly. Message only
  // requires a body — `to`/`subject` are email concepts the BFF's messaging send path does not
  // read (see SendCommunicationOptions.to/.subject docs; task 062).
  if (!isMessage) {
    if (!opts.to || opts.to.length === 0) {
      throw new Error('sendCommunication: at least one recipient is required.');
    }
    if ((!opts.subject || !opts.subject.trim()) && opts.serverFillsEmptySubject !== true) {
      throw new Error('sendCommunication: subject is required.');
    }
  }
  // A Message with attachments may have no text (FR-08: an attachment-only message); one with neither is refused.
  const hasAttachments = (opts.attachmentDocumentIds?.length ?? 0) > 0;
  if (typeof opts.body !== 'string' || (isMessage && !opts.body.trim() && !hasAttachments)) {
    throw new Error('sendCommunication: body is required.');
  }
  if (!client.authenticatedFetch) {
    throw new Error('sendCommunication: authenticatedFetch is required.');
  }

  const requestBody = {
    // `to`/`subject` are `required` members on the BFF DTO (System.Text.Json enforces PRESENCE at
    // deserialize time even though Message doesn't need them) — always send a value, never omit.
    to: opts.to ?? [],
    cc: opts.cc,
    bcc: opts.bcc,
    subject: opts.subject ?? '',
    body: opts.body,
    bodyFormat: toBffBodyFormat(opts.bodyFormat),
    communicationType: toBffCommunicationType(opts.communicationType),
    threadId: opts.threadId,
    inReplyToMessageId: opts.inReplyToMessageId,
    inheritRegardingFromCommunicationId: opts.inheritRegardingFromCommunicationId,
    fromMailbox: opts.fromMailbox,
    sendMode: toBffSendMode(opts.sendMode),
    archiveToSpe: opts.archiveToSpe ?? false,
    attachmentDocumentIds: opts.attachmentDocumentIds,
    isInternalOnly: opts.isInternalOnly,
    privateContext: opts.privateContext
      ? { entityType: opts.privateContext.entityType, id: opts.privateContext.id }
      : undefined,
    correlationId: opts.correlationId,
    associations: opts.associations?.map(a => ({
      entityType: a.entityType,
      entityId: a.entityId,
      entityName: a.entityName,
      entityUrl: a.entityUrl,
    })),
  };

  const url = resolveUrl(client.bffBaseUrl);
  let response: Response;
  try {
    response = await client.authenticatedFetch(url, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(requestBody),
    });
  } catch (err) {
    // `@spaarke/auth`'s authenticatedFetch (every Dataverse host) THROWS for a non-2xx instead of
    // returning it, so the `!response.ok` branch below never sees those failures. Give the thrown
    // shape the same typed error, or the composer's `onError` never fires and a failed send is silent.
    if (isApiError(err)) {
      throw SendCommunicationError.fromProblem(err.status, problemOf(err), err.message);
    }
    if (isAuthFailure(err)) {
      // Hosts render `.detail` verbatim, so this is the user's sentence, not the auth library's.
      throw new SendCommunicationError(
        401,
        'HTTP_401',
        'Your sign-in has expired. Refresh the page and sign in again, then resend.'
      );
    }
    throw err;
  }

  // A fetch that RETURNS failures (the Outlook pane, the external SPA) arrives here.
  if (!response.ok) {
    throw await SendCommunicationError.fromResponse(response);
  }

  // The BFF response (`SendCommunicationResponse`) carries multiple fields;
  // we extract communicationId (camelCase via STJ default) and tolerate
  // varying casing for robustness.
  let payload: Record<string, unknown> = {};
  try {
    payload = (await response.json()) as Record<string, unknown>;
  } catch {
    throw new Error('sendCommunication: response body was not valid JSON.');
  }

  const id = (payload['communicationId'] as string | undefined) ?? (payload['CommunicationId'] as string | undefined);

  // An Email without an id is an error (the caller cannot know whether it went out). A Message without one is a sent
  // message the server did not record (2xx, `communicationId: null`): return it, so the caller shows "sent" (and the
  // files as not attached) instead of a failure that invites a duplicate resend.
  if (!id && !isMessage) {
    throw new Error('sendCommunication: response did not include communicationId.');
  }

  const notAttached = parseNotAttached(payload['attachmentsNotAttached'] ?? payload['AttachmentsNotAttached']);
  const notReached = parseNotReached(payload['recipientsNotReached'] ?? payload['RecipientsNotReached']);
  return {
    ...(id ? { communicationId: id } : {}),
    ...(notAttached ? { attachmentsNotAttached: notAttached } : {}),
    ...(notReached ? { recipientsNotReached: notReached } : {}),
  };
}

/** The `recipientsNotReached` entries of a send response; anything malformed is skipped, an empty list is absent. */
function parseNotReached(raw: unknown): IRecipientNotReached[] | undefined {
  if (!Array.isArray(raw)) return undefined;
  const out: IRecipientNotReached[] = [];
  for (const entry of raw) {
    if (!entry || typeof entry !== 'object') continue;
    const e = entry as Record<string, unknown>;
    const address = e['address'] ?? e['Address'];
    if (typeof address !== 'string' || !address) continue;
    const reason = e['reason'] ?? e['Reason'];
    const detail = e['detail'] ?? e['Detail'];
    out.push({
      address,
      reason: typeof reason === 'string' ? reason : '',
      detail: typeof detail === 'string' ? detail : '',
    });
  }
  return out.length > 0 ? out : undefined;
}

/** The `attachmentsNotAttached` entries of a send response; anything malformed is skipped, an empty list is absent. */
function parseNotAttached(raw: unknown): IAttachmentNotAttached[] | undefined {
  if (!Array.isArray(raw)) return undefined;
  const out: IAttachmentNotAttached[] = [];
  for (const entry of raw) {
    if (!entry || typeof entry !== 'object') continue;
    const e = entry as Record<string, unknown>;
    const documentId = e['documentId'] ?? e['DocumentId'];
    if (typeof documentId !== 'string' || !documentId) continue;
    const fileName = e['fileName'] ?? e['FileName'];
    const reason = e['reason'] ?? e['Reason'];
    out.push({
      documentId,
      fileName: typeof fileName === 'string' ? fileName : '',
      reason: typeof reason === 'string' ? reason : '',
    });
  }
  return out.length > 0 ? out : undefined;
}
