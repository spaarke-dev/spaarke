/**
 * intake-client - the Legal Front Door submit over the external plane
 * (spaarke-SPA-external-access-platform-r3 task 052, FR-05).
 *
 *   POST /api/v1/external/servicerequests   one sprk_servicerequest per wizard submission
 *
 * Goes through `bffApiCall` (active backend + active token acquirer), so no BFF URL or scope ever comes from a link.
 *
 * CONTRACT (read from `ExternalIntakeEndpoints.cs` / `ExternalIntakeDtos.cs`, not from docs):
 *   - Body: `{ requestType, title, answers }`. `requestType` is a `sprk_requesttype` option value; `title` is required and
 *     at most 850 characters (it becomes `sprk_name`, which is NOT field-secured); `answers` is a JSON OBJECT of at most
 *     100 KB (UTF-8), stored as `sprk_intakedata`. The DTO is closed: a requester, owner or creator in the body never binds.
 *   - The requester is the caller's contact; `requesterDepartment` is a SYSTEM key the server writes into the stored
 *     answers (owner decision 2026-10-12) and drops from a client body, so this client never sends it.
 *   - 201 `{ sprk_servicerequestid }`. Errors are ProblemDetails: 403 module / type / no contact (`reasonCode`, and
 *     `errorCode` for the type deny), 400 validation (`errorCode`), 413 body > 256 KB, 429 throttle, 500
 *     `EXT_INTAKE_OWNER_UNRESOLVED`, 503 `EXT_INTAKE_DATAVERSE_UNAVAILABLE` / `EXT_INTAKE_CONTACT_UNREADABLE` (nothing was
 *     submitted, so a retry is safe).
 */
import { bffApiCall } from '../auth/bff-client';
import { accessFailureOf } from '../components/auth/BffAccessState';
import { messageProblemOf } from './messages-client';

/** The `sprk_requesttype` option values (`ExternalDataService.ServiceRequestTypes`). */
export const INTAKE_REQUEST_TYPE = {
  ndaAssessment: 100000000,
  inventionSubmission: 100000001,
  policyQuestion: 100000002,
  trademarkSearch: 100000003,
} as const;

/** The `schemaVersion` system key every wizard writes into `answers` (design note section 5.3). */
export const INTAKE_SCHEMA_VERSION = 1;

/** `ExternalIntakeEndpoints.MaxTitleLength` (`sprk_name` is NVARCHAR(850)). */
export const MAX_INTAKE_TITLE_LENGTH = 850;

/** `ExternalIntakeEndpoints.MaxAnswersBytes`: 100 KB of UTF-8 JSON. */
export const MAX_INTAKE_ANSWERS_BYTES = 100 * 1024;

/** One wizard submission. */
export interface SubmitServiceRequestInput {
  requestType: number;
  /** Becomes the unsecured `sprk_name`: only what the design note allows (never a free-text answer). */
  title: string;
  /** A flat JSON object: `schemaVersion`, codes not labels, no keys for empty or hidden fields. */
  answers: Record<string, unknown>;
}

/** The 201 body. */
export interface ServiceRequestCreated {
  sprk_servicerequestid: string;
}

/** A submission refused locally, before any request: its message is already user-facing. */
export class IntakeInputError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'IntakeInputError';
  }
}

/**
 * POST the submission. Refuses locally (no request sent) a title or answers the server would answer 400 to, so the
 * wizard's own caps are the only thing a requester meets.
 */
export function submitServiceRequest(input: SubmitServiceRequestInput): Promise<ServiceRequestCreated> {
  const title = input.title.trim();
  if (title.length === 0 || title.length > MAX_INTAKE_TITLE_LENGTH) {
    return Promise.reject(
      new IntakeInputError(`The request title must be 1 to ${MAX_INTAKE_TITLE_LENGTH} characters.`)
    );
  }
  const body = JSON.stringify({ requestType: input.requestType, title, answers: input.answers });
  if (new TextEncoder().encode(JSON.stringify(input.answers)).length > MAX_INTAKE_ANSWERS_BYTES) {
    return Promise.reject(new IntakeInputError('The answers are too long to submit. Shorten them and try again.'));
  }
  return bffApiCall<ServiceRequestCreated>('/api/v1/external/servicerequests', { method: 'POST', body });
}

/** Shown when the submit is refused for want of a valid session (review 052 K3); the answers stay in the wizard. */
export const SESSION_EXPIRED_MESSAGE =
  'Your session has expired. Sign in again, then submit. Your answers have been kept.';

/** `ExternalIntakeEndpoints.DenyInventionNotAvailable` (also sent as `errorCode`). */
export const DENY_TYPE_NOT_AVAILABLE = 'sdap.external.intake.invention_not_available';

/**
 * The message to show for a failed submit. The server's ProblemDetails `detail` is user-facing text written for exactly
 * the refusal (never exception text), so it is shown when present; otherwise a message per status. Never throws.
 */
export function intakeErrorMessage(err: unknown): string {
  if (err instanceof IntakeInputError) return err.message;
  // A 401 (after bff-client's one forced-refresh retry), a failed Teams token or a sign-in that cannot be started: the
  // session, not the request, is the problem. The wizard keeps the answers, so signing in again loses nothing.
  if (accessFailureOf(err) === 'signin') return SESSION_EXPIRED_MESSAGE;
  const problem = messageProblemOf(err);
  switch (problem.status) {
    case 403:
      if (problem.reasonCode === DENY_TYPE_NOT_AVAILABLE || problem.errorCode === DENY_TYPE_NOT_AVAILABLE) {
        return 'This kind of request is not available to you.';
      }
      return problem.detail ?? 'You are not allowed to submit this request.';
    case 400:
      return problem.detail ?? 'Some of your answers were not accepted. Check them and try again.';
    case 413:
      return 'The request is too large to submit. Shorten your answers and try again.';
    case 429:
      return 'You are submitting too quickly. Wait a moment and try again.';
    case 503:
      return 'Nothing was submitted. The service is busy right now; try again shortly.';
    default:
      if (problem.status !== null && problem.detail) return problem.detail;
      return 'The request could not be submitted. Please try again.';
  }
}

// ---------------------------------------------------------------------------
// Review path: upload, classify, submit (spaarke-intake-pipeline-r1 task 021c-6; contract: notes/021c-design.md section 8)
// ---------------------------------------------------------------------------

const GUID_PATTERN = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

function assertGuid(value: string, what: string): void {
  if (!GUID_PATTERN.test(value)) throw new IntakeInputError(`Invalid ${what}.`);
}

/** A file the request now holds: the existing upload route answers 201 with the new `sprk_document` row. */
export interface RequestDocumentUploaded {
  sprk_documentid: string;
}

/**
 * Upload one file to a service request through the EXISTING record document route
 * (`POST /api/v1/external/servicerequests/{id}/documents`, the route `DocumentUploadPage` uses) and return the new document's id.
 * Rejects with the ApiError of a refusal (its message is the raw ProblemDetails body: see {@link intakeErrorMessage}).
 */
export async function uploadRequestDocument(requestId: string, file: File): Promise<RequestDocumentUploaded> {
  assertGuid(requestId, 'request id');
  const formData = new FormData();
  formData.append('file', file);
  // Omit Content-Type: the browser sets multipart/form-data with its boundary (bff-client drops the JSON default).
  return bffApiCall<RequestDocumentUploaded>(`/api/v1/external/servicerequests/${requestId}/documents`, {
    method: 'POST',
    body: formData,
    headers: {},
  });
}

/** The classification route's `status`. */
export type DocumentClassificationStatus = 'classified' | 'unreadable' | 'unavailable';

/**
 * 200 body of `POST .../servicerequests/{id}/documents/{documentId}/classification`.
 * `source` `classifier`: `matchesRequestType` says the document is the request type and `suggested` follows it.
 * `source` `profile` (a request type with no classifier): `typeLabel` is the generic type, `matchesRequestType` and `suggested`
 * are false and `confidence` is null.
 */
export interface DocumentClassification {
  documentId: string;
  status: DocumentClassificationStatus;
  typeKey: string | null;
  typeLabel: string | null;
  confidence: number | null;
  matchesRequestType: boolean;
  suggested: boolean;
  source: 'classifier' | 'profile';
  /**
   * The request type's review can read the file's format (NDA: .docx only; a type with no file rule: always true). A file that is
   * not reviewable is never suggested, and submit refuses it (400 `EXT_INTAKE_SUBJECTS_INVALID`).
   */
  reviewable: boolean;
}

/** Classify one uploaded file (synchronous on the server, 60 s budget; the caller runs at most 3 at a time). */
export async function classifyDocument(requestId: string, documentId: string): Promise<DocumentClassification> {
  assertGuid(requestId, 'request id');
  assertGuid(documentId, 'document id');
  return bffApiCall<DocumentClassification>(
    `/api/v1/external/servicerequests/${requestId}/documents/${documentId}/classification`,
    { method: 'POST' }
  );
}

/**
 * `ExternalIntakeEndpoints` limits: at most this many files are the subject of one run, and one reason is this long (the length the
 * server stores, `FrontDoorIntake.MaxAssertionReasonLength`; the picker's `MAX_REASON_LENGTH` is the same).
 */
export const MAX_SUBJECT_DOCUMENTS = 3;
export const MAX_ASSERTION_REASON_LENGTH = 150;

/**
 * A note's length as the server stores and limits it (`IntakeRunState.StoredReasonLength`): the trimmed text's JSON string form
 * without the quotes. An apostrophe, `&` or non-ASCII letter counts 1; a quote, a backslash or a line break counts 2; a character
 * outside the Basic Multilingual Plane (an emoji) counts 12, as the server writes it (two six-character escapes). The same count as
 * the picker's `storedReasonLength`. The server is the authority and refuses an over-long note with the usual 400.
 */
export function storedReasonLength(text: string): number {
  const trimmed = text.trim();
  // A character outside the BMP is two UTF-16 units but one code point, so the difference counts those characters.
  const astral = trimmed.length - Array.from(trimmed).length;
  return JSON.stringify(trimmed).length - 2 + 10 * astral;
}

/** The requester's note on a ticked file the classifier did not rate as the request type. Optional text, never shown to another user. */
export interface SubjectAssertion {
  documentId: string;
  reason?: string;
}

export interface SubmitForReviewInput {
  /** 1 to {@link MAX_SUBJECT_DOCUMENTS} distinct ids of files uploaded to this request. */
  subjectDocumentIds: string[];
  /** At most one per ticked file. Omitted entries and empty reasons are not sent. */
  assertions?: SubjectAssertion[];
}

/** 202 body of `POST .../servicerequests/{id}/submit`. */
export interface SubmitForReviewAccepted {
  runId: string;
}

/**
 * Submit the ticked files for Legal's review. Refuses locally (no request sent) a selection the server would answer 400 to, a note
 * longer than the server stores included (it is never cut here: the picker keeps a note within the limit as it is typed).
 * A 409 `EXT_INTAKE_DOOR_OFF` means the intake pipeline is off: the request and files are filed and Legal picks them up by hand
 * (see {@link isIntakeDoorOff}).
 */
export async function submitForReview(
  requestId: string,
  input: SubmitForReviewInput
): Promise<SubmitForReviewAccepted> {
  assertGuid(requestId, 'request id');
  const ids = input.subjectDocumentIds;
  if (ids.length < 1 || ids.length > MAX_SUBJECT_DOCUMENTS || new Set(ids).size !== ids.length) {
    return Promise.reject(
      new IntakeInputError(`Choose between 1 and ${MAX_SUBJECT_DOCUMENTS} different documents for Legal to review.`)
    );
  }
  for (const id of ids) assertGuid(id, 'document id');
  const assertions = (input.assertions ?? [])
    .filter(a => ids.includes(a.documentId) && (a.reason ?? '').trim().length > 0)
    .map(a => ({ documentId: a.documentId, reason: (a.reason ?? '').trim() }));
  if (assertions.some(a => storedReasonLength(a.reason) > MAX_ASSERTION_REASON_LENGTH)) {
    return Promise.reject(
      new IntakeInputError(`Keep each note to ${MAX_ASSERTION_REASON_LENGTH} characters (a quote counts as two).`)
    );
  }
  const body = JSON.stringify({ subjectDocumentIds: ids, ...(assertions.length > 0 ? { assertions } : {}) });
  return bffApiCall<SubmitForReviewAccepted>(`/api/v1/external/servicerequests/${requestId}/submit`, {
    method: 'POST',
    body,
  });
}

/** `errorCode` of the 409 a route answers while `IntakePipeline:Doors:FrontDoor` is off. */
export const INTAKE_DOOR_OFF = 'EXT_INTAKE_DOOR_OFF';
/** `errorCode` of the 400 for a bad document selection. */
export const INTAKE_SUBJECTS_INVALID = 'EXT_INTAKE_SUBJECTS_INVALID';
/** `errorCode` of the 409 for a request that already has a run (a different selection is refused). */
export const INTAKE_ALREADY_SUBMITTED = 'EXT_INTAKE_ALREADY_SUBMITTED';

/** True for the 409 `EXT_INTAKE_DOOR_OFF` ProblemDetails (read from `errorCode` or `reasonCode`). */
export function isIntakeDoorOff(err: unknown): boolean {
  const p = messageProblemOf(err);
  return p.status === 409 && (p.errorCode === INTAKE_DOOR_OFF || p.reasonCode === INTAKE_DOOR_OFF);
}

/**
 * The message for a failed upload, classify or submit on the review path: the server's user-facing `detail` when it wrote one,
 * otherwise a message per `errorCode` or status. Falls through to {@link intakeErrorMessage} for the shared cases. Never throws.
 */
export function reviewErrorMessage(err: unknown): string {
  if (err instanceof IntakeInputError) return err.message;
  const p = messageProblemOf(err);
  const code = p.errorCode ?? p.reasonCode;
  if (p.status === 400 && code === INTAKE_SUBJECTS_INVALID) {
    return p.detail ?? `Choose between 1 and ${MAX_SUBJECT_DOCUMENTS} different documents for Legal to review.`;
  }
  if (p.status === 409 && code === INTAKE_ALREADY_SUBMITTED) {
    return p.detail ?? 'This request was already sent to Legal with a different choice of documents.';
  }
  if (p.status === 409) return p.detail ?? 'A file with that name already exists on this request.';
  if (p.status === 413) return 'This file is too large to upload.';
  if (p.status === 422) return p.detail ?? 'This request has no document storage configured yet.';
  if (p.status === 404) return 'This request or document could not be found.';
  return intakeErrorMessage(err);
}
