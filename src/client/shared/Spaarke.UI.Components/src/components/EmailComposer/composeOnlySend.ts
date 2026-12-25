/**
 * composeOnlySend.ts - the email a compose-only composer collected, and its send once the host's record exists
 * (spaarke-ontology-platform-r1 task 182, owner D-219).
 *
 * A create wizard's Send Email step mounts `EmailComposer` compose-only: the record the email is filed under does not exist
 * while the step is shown, and the wizard shell unmounts the step on Next. The step therefore lifts the composer's fields into
 * the wizard as an {@link IComposedEmail}, and the wizard's Finish sends it with {@link sendComposedEmail}.
 *
 * {@link sendComposedEmail} is the composer's own request path, not a second one: it runs the same steps as
 * `EmailComposer`'s `send()` — `resolveAttachmentShareLinks` + `findUnresolvedLinks`, then `mapStateToSendRequest` over
 * composer state, then `sendCommunication()` (`POST /api/communications/send`) — so From (`sendMode`), To, Cc, Bcc,
 * attachments, body format and `archiveToSpe` reach the BFF exactly as the Send Email dialog sends them. The only difference
 * is `associations`, which the host supplies once the record exists.
 *
 * No Xrm (ADR-012); `authenticatedFetch` is injected (ADR-028).
 */
import type { AuthenticatedFetchFn } from '../../services/EntityCreationService';
import { SEND_OUTCOME_UNKNOWN, sendCommunication } from '../../services/communicationApi';
import type { CommunicationSendMode, ICommunicationAssociation } from '../../services/communicationApi';
import { EMAIL_RE, initialState, mapStateToSendRequest } from './EmailComposer.reducer';
import { findUnresolvedLinks, resolveAttachmentShareLinks } from './EmailComposer';
import { toPlainText } from './composeOnlyText';
import {
  SEND_FAILURE_NETWORK_CODE,
  SEND_FAILURE_UNCONFIRMED_CODE,
  mayHaveBeenSent,
  meaningfulDetail,
  toSendCommunicationError,
  toSendRequestError,
} from './describeSendFailure';
import { discardUpload, holdUploads, keepUploads } from './uploadDiscard';
import type {
  EmailComposerBodyFormat,
  EmailComposerState,
  IAttachmentItem,
  IEmailComposerProps,
  IRecipient,
} from './EmailComposer.types';

/** The fields a compose-only composer collected (its state, minus the send/UI flags). */
export interface IComposedEmail {
  to: IRecipient[];
  cc: IRecipient[];
  bcc: IRecipient[];
  subject: string;
  body: string;
  bodyFormat: EmailComposerBodyFormat;
  attachments: IAttachmentItem[];
  /** The From choice: the user's mailbox or the Spaarke shared mailbox. */
  sendMode: CommunicationSendMode;
  fromMailbox?: string;
  /**
   * Ids (`IWizardEmailFile.id`) of the wizard's own files the user took OUT of the email. Unset or empty: every wizard
   * file is attached (the default). The composer never sees this field; the step carries it through its lifts.
   */
  excludedWizardFileIds?: string[];
}

/**
 * A file the user added in the create wizard's files step. It is uploaded and filed only at Finish, so the Send Email step
 * lists it from the wizard's pending files and the Finish send attaches the chosen ones as the documents created from them
 * ({@link attachWizardFilesToEmail}).
 */
export interface IWizardEmailFile {
  /** `IUploadedFile.id`: the key that ties the file to its document at Finish. */
  id: string;
  name: string;
  sizeBytes?: number;
}

/** True when the wizard file is attached to the email (the default; only an explicit exclusion removes it). */
export function isWizardFileIncluded(email: IComposedEmail, fileId: string): boolean {
  return !(email.excludedWizardFileIds ?? []).includes(fileId);
}

/** The email with one wizard file included in or excluded from the attachments. */
export function setWizardFileIncluded(email: IComposedEmail, fileId: string, included: boolean): IComposedEmail {
  const others = (email.excludedWizardFileIds ?? []).filter(id => id !== fileId);
  return { ...email, excludedWizardFileIds: included ? others : [...others, fileId] };
}

/**
 * True when the Finish send of `email` would attach at least one of the wizard's files: it has a To (no To, nothing is
 * sent) and the user kept at least one wizard file in it. Such a send must wait for those files' documents
 * ({@link attachWizardFilesToEmail}); any other send can start as soon as the record exists (bff-performance-r1 FR-03).
 *
 * Package-internal (not in the barrel): the Create wizards' Finish sequences use it to decide when their send may start.
 */
export function emailAttachesWizardFiles(email: IComposedEmail, files: readonly IWizardEmailFile[]): boolean {
  return email.to.length > 0 && files.some(f => isWizardFileIncluded(email, f.id));
}

/** What {@link attachWizardFilesToEmail} produced. */
export interface IAttachWizardFilesResult {
  /** The email to send: the composed email plus the chosen wizard files' documents. */
  email: IComposedEmail;
  /** Set when a chosen file could not be attached (its upload or document create failed): name them for the user. */
  warning?: string;
}

/**
 * The email with the wizard's chosen files attached as the `sprk_document` rows created from them, for the Finish send.
 *
 * `documentIdByFileId` is keyed by `IUploadedFile.id` (`IDocumentLinkResult.documentIdByClientFileId`), never by position:
 * a failed upload or document create drops its file from the result lists, so an index lines up with the wrong file. A
 * chosen file with no entry is left out of the email and named in `warning`. An excluded file is never attached. The
 * attachments go through the composer's own path (`attachmentDocumentIds`, `POST /api/communications/send`), so the server
 * keeps its read check on each document. Wizard documents carry no `discard`: closing the step never deletes them.
 */
export function attachWizardFilesToEmail(
  email: IComposedEmail,
  files: readonly IWizardEmailFile[],
  documentIdByFileId: Readonly<Record<string, string>> | undefined
): IAttachWizardFilesResult {
  // No To: nothing is sent (`sendComposedEmail`), so nothing is attached and nothing is reported.
  if (email.to.length === 0) return { email };
  const chosen = files.filter(f => isWizardFileIncluded(email, f.id));
  const attached: IAttachmentItem[] = [];
  const left: string[] = [];
  const have = new Set(email.attachments.map(a => a.documentId).filter(Boolean));
  for (const f of chosen) {
    const documentId = documentIdByFileId?.[f.id];
    if (!documentId) {
      left.push(f.name);
    } else if (!have.has(documentId)) {
      have.add(documentId);
      attached.push({
        id: `wizard-file:${f.id}`,
        source: 'wizard',
        fileName: f.name,
        sizeBytes: f.sizeBytes ?? 0,
        documentId,
        selected: true,
        linkSelected: false,
      });
    }
  }
  return {
    email: attached.length > 0 ? { ...email, attachments: [...email.attachments, ...attached] } : email,
    warning:
      left.length > 0
        ? `Not attached to the email: ${left.join(', ')}. ${left.length === 1 ? 'The file was' : 'The files were'} not uploaded or filed as ${left.length === 1 ? 'a document' : 'documents'}.`
        : undefined,
  };
}

/**
 * Nothing composed yet. Plain text and the shared mailbox: what the wizards' Finish sent before task 182, so a wizard whose
 * user never touches From sends as before.
 */
export const EMPTY_COMPOSED_EMAIL: IComposedEmail = {
  to: [],
  cc: [],
  bcc: [],
  subject: '',
  body: '',
  bodyFormat: 'PlainText',
  attachments: [],
  sendMode: 'sharedMailbox',
};

/**
 * The host-built composer handlers a compose-only step can use: the recipient side pane, record lookup, local file upload,
 * the template picker and AI drafting (`createXrmEmailComposeHandlers` builds them in a Dataverse host). Each one that is
 * missing hides its feature, as in every composer host.
 */
export type IEmailComposeHandlers = Pick<
  IEmailComposerProps,
  | 'onLookupRecipients'
  | 'recordLookupCatalog'
  | 'onLookupRecord'
  | 'onUploadLocalAttachment'
  | 'onResolveShareLink'
  | 'onListEmailTemplates'
  | 'onRenderEmailTemplate'
  | 'onDraftWithAi'
>;

/** The composed email in composer state, as the step lifts it on every change. */
export function composedEmailFromState(state: EmailComposerState): IComposedEmail {
  return {
    to: state.to,
    cc: state.cc,
    bcc: state.bcc,
    subject: state.subject,
    body: state.body,
    bodyFormat: state.bodyFormat,
    attachments: state.attachments,
    sendMode: state.sendMode,
    fromMailbox: state.fromMailbox,
  };
}

/** Kept attachments with no `sprk_document` yet (an upload still running, or a pick this host cannot upload). */
export function pendingAttachments(email: IComposedEmail): IAttachmentItem[] {
  return email.attachments.filter(a => a.selected !== false && !a.documentId);
}

/** Recipients (To, Cc or Bcc) whose address is not one. */
export function invalidRecipients(email: IComposedEmail): IRecipient[] {
  return [...email.to, ...email.cc, ...email.bcc].filter(r => !EMAIL_RE.test(r.email.trim()));
}

/** Options for {@link isComposedEmailReady}. */
export interface IComposedEmailReadyOptions {
  /**
   * The subject and body may be left empty, because the server fills an empty one at send (field-mapping-server-write-path-r1
   * task 028, FR-17: an email filed under an analysis gets them from the analysis mapping). The send still refuses one that
   * nothing filled. Default `false`: both are required.
   */
  allowEmptySubjectAndBody?: boolean;
}

/**
 * True when the email can be sent at Finish: at least one To, every address valid, a subject and a body (unless
 * `allowEmptySubjectAndBody`), and every kept attachment uploaded (otherwise the send would leave it out without saying so).
 */
export function isComposedEmailReady(email: IComposedEmail, options?: IComposedEmailReadyOptions): boolean {
  const allowEmpty = options?.allowEmptySubjectAndBody === true;
  return (
    email.to.length > 0 &&
    invalidRecipients(email).length === 0 &&
    (allowEmpty || email.subject.trim() !== '') &&
    (allowEmpty || toPlainText(email.body, email.bodyFormat).trim() !== '') &&
    pendingAttachments(email).length === 0
  );
}

/**
 * The email will not be sent from here (the wizard closed, with or without Finish): remove every document this email's
 * composer uploaded (task 220, #2813). Picked and host-passed documents have no `discard` and are untouched; a document a
 * Finish send carried that went out, or may have, was kept by {@link sendComposedEmail} and is untouched; each delete
 * runs at most once. Call it when the wizard closes — not when it reopens. Never throws.
 */
export function discardComposedEmailUploads(email: IComposedEmail): void {
  for (const a of email.attachments) discardUpload(a.discard);
}

/** Addresses joined with "; " (the shape the wizards' older string fields used). */
export function joinRecipientAddresses(recipients: readonly IRecipient[]): string {
  return recipients
    .map(r => r.email.trim())
    .filter(Boolean)
    .join('; ');
}

/**
 * The Finish warning when the host gave the wizard no way to reach the BFF (no authenticated fetch or BFF URL): the
 * composed email cannot be sent, and the user must be told rather than see a clean success screen.
 */
export const EMAIL_NOT_SENT_NO_SERVER =
  'The email was not sent: this page has no connection to the Spaarke email service. Send it from the new record.';

export interface ISendComposedEmailOptions {
  /** The record(s) the email is filed under: the record the wizard just created. */
  associations: ICommunicationAssociation[];
  authenticatedFetch: AuthenticatedFetchFn;
  /** Host only, no `/api`. */
  bffBaseUrl?: string;
  /** The host's record-link resolver for documents the user chose to link (same handler the composer uses). */
  onResolveShareLink?: (documentId: string) => Promise<string | null>;
  /**
   * Ask the BFF to archive the .eml even when the email is filed to no record. Defaults to the composer's own default (on);
   * a send filed to a record is archived either way. Summarize Files passes `false`: its email has no record.
   */
  archiveToSpe?: boolean;
  /**
   * Set when the composer is still open after a failed send: the wizard shows the warning and the user can fix the
   * problem and send again. The value is the label of the button that sends it ("Finish", "Send"), so a sign-in failure
   * can say what to select. Leave unset when the wizard closes after Finish (the create wizards, Summarize Files): the
   * composer is gone and the user has to send it again from the record, or compose it again when there is no record.
   * Whether there is a record follows `associations` (none: the email is filed under no record).
   */
  retryLabel?: string;
  /**
   * The subject and body may be empty: the server fills an empty one (task 028, FR-17: an email filed under one analysis
   * gets them from the analysis mapping) and refuses the send when nothing filled it, which comes back as the usual
   * warning. Pair with `isComposedEmailReady(email, { allowEmptySubjectAndBody: true })`. Default `false`.
   */
  allowEmptySubjectAndBody?: boolean;
}

export interface ISendComposedEmailResult {
  /** True when the email was sent, or when there was nothing to send (no To). */
  success: boolean;
  communicationId?: string;
  /** Why it was not sent, in the user's words. Set when `success` is false. */
  warning?: string;
}

/** Where the user is when a Finish send fails: decides which next step the warning can truthfully name. */
interface IFailureContext {
  /** The email is filed under a record, so the record's Messages and "send it from the record" exist. */
  hasRecord: boolean;
  /** Label of the button that sends again while the composer is still open; unset once the wizard has closed. */
  retryLabel?: string;
}

/**
 * Why a Finish send failed, for the warning the wizard shows. Normalised the way the composer's own send failure is
 * (`toSendCommunicationError`, `meaningfulDetail`), so "HTTP 500" and developer strings never show. A send the server
 * accepted without confirming it may have gone out: say so, so the user checks before sending it again. The next step
 * named depends on where the user is: with the composer still open (`retryLabel`) they select that button again; once
 * the wizard has closed the email can only be sent again from the record, and "the record's Messages" is named only
 * when the email is filed under one.
 */
function failureWarning(err: unknown, context: IFailureContext): string {
  const e = toSendCommunicationError(err);
  const reference = e.correlationId && e.correlationId.trim() ? ` (reference ${e.correlationId.trim()})` : '';
  const checkFirst = context.hasRecord
    ? "Check your Sent Items or the record's Messages before sending it again."
    : 'Check your Sent Items before sending it again.';
  if (e.code === SEND_FAILURE_UNCONFIRMED_CODE) {
    const onRecord = context.hasRecord ? ', so it may not appear on the record' : '';
    return `The email may have been sent: Spaarke accepted it but did not confirm it${onRecord}. ${checkFirst}${reference}`;
  }
  if (e.sendOutcome === SEND_OUTCOME_UNKNOWN) {
    return `The email may have been sent: the mail service did not confirm it. ${checkFirst}${reference}`;
  }
  if (e.code === SEND_FAILURE_NETWORK_CODE) {
    return `The email may not have been sent: no response came from the Spaarke server. ${checkFirst}${reference}`;
  }
  if (e.status === 401) {
    const next = context.retryLabel
      ? `select ${context.retryLabel} to send it`
      : context.hasRecord
        ? 'send it from the record'
        : 'send the email again';
    return `The email was not sent. Your sign-in had expired. Sign in again, then ${next}.${reference}`;
  }
  const detail = e.status === 0 ? undefined : meaningfulDetail(e.detail);
  const reason =
    detail ??
    (e.status === 0
      ? 'Something went wrong on this page.'
      : e.status >= 500
        ? "The email service couldn't send it right now."
        : 'The email service refused it.');
  return `The email was not sent. ${reason}${reference}`;
}

/**
 * Send the composed email through the composer's request path, filed under `associations`. Never throws: a failure is
 * returned as a warning, so the caller reports it and keeps the record it created. No To: nothing is sent (`success`).
 */
export async function sendComposedEmail(
  email: IComposedEmail,
  options: ISendComposedEmailOptions
): Promise<ISendComposedEmailResult> {
  if (email.to.length === 0) return { success: true };

  // An attachment with no document would be left out of the request without a word: refuse instead.
  const pending = pendingAttachments(email);
  if (pending.length > 0) {
    return {
      success: false,
      warning: `The email was not sent: ${pending.map(a => a.fileName).join(', ')} did not finish uploading.`,
    };
  }

  const state: EmailComposerState = {
    ...initialState({
      mode: 'compose',
      mount: 'inline',
      authenticatedFetch: options.authenticatedFetch,
      associations: options.associations,
      archiveToSpe: options.archiveToSpe,
    }),
    to: email.to,
    cc: email.cc,
    bcc: email.bcc,
    subject: email.subject,
    body: email.body,
    bodyFormat: email.bodyFormat,
    attachments: email.attachments,
    sendMode: email.sendMode,
    fromMailbox: email.fromMailbox,
  };

  // Task 220: every document this email names is held from cleanup until the outcome is known — attached or only linked
  // (`buildBodyWithAttachmentLinks` links every `linkSelected` item to its row, whether or not it is attached) — and kept
  // for good when the send went out or may have (no response, 5xx, success without an id). A send that provably sent
  // nothing only ends its hold; it never undoes what an earlier attempt kept.
  const carried = email.attachments.filter(a => !!a.documentId).map(a => a.discard);
  const hold = holdUploads(carried);
  let requestSent = false;
  try {
    // Same order as EmailComposer.send(): resolve linked documents' record links, refuse a link that cannot be built.
    const attachments = await resolveAttachmentShareLinks(state.attachments, options.onResolveShareLink);
    const unresolved = findUnresolvedLinks(attachments);
    if (unresolved.length > 0) {
      return {
        success: false,
        warning: `The email was not sent: the Spaarke record link for ${unresolved.map(a => a.fileName).join(', ')} could not be built here.`,
      };
    }
    const request = mapStateToSendRequest({ ...state, attachments });
    requestSent = true;
    let result: Awaited<ReturnType<typeof sendCommunication>>;
    try {
      result = await sendCommunication(
        options.allowEmptySubjectAndBody === true ? { ...request, serverFillsEmptySubject: true } : request,
        {
          authenticatedFetch: options.authenticatedFetch,
          bffBaseUrl: options.bffBaseUrl,
        }
      );
    } catch (requestErr) {
      // What the request itself threw without a response is a connection failure, whatever the browser called it.
      throw toSendRequestError(requestErr);
    }
    keepUploads(carried);
    return { success: true, communicationId: result.communicationId };
  } catch (err) {
    if (requestSent && mayHaveBeenSent(toSendCommunicationError(err))) keepUploads(carried);
    return {
      success: false,
      warning: failureWarning(err, {
        // eslint-disable-next-line @typescript-eslint/no-unnecessary-condition -- typed as an array, but a JS host or an older caller can pass none; the send must never throw
        hasRecord: (options.associations?.length ?? 0) > 0,
        retryLabel: options.retryLabel,
      }),
    };
  } finally {
    hold.release();
  }
}
