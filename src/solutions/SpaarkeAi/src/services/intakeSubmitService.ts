/**
 * intakeSubmitService.ts
 *
 * spaarke-intake-pipeline-r1 task 022 (FR-14): the Console's call to `POST /api/intake/requests`, which turns
 * ONE file the user uploaded into their chat session into one `sprk_servicerequest` and one intake run, once
 * per `X-Idempotency-Key`.
 *
 * - One key per click. The caller (`SubmitAsRequestAction`) mints it with {@link newIdempotencyKey} when the user
 *   presses Submit and passes the SAME key again when it retries that click after a transient failure
 *   ({@link IntakeSubmitFailure.retryable}); the server returns the same ids for a repeat and creates nothing new.
 * - The body names the session and its file by id only: no file name, no content, no caller id travels
 *   (the BFF reads the bytes from the session's own upload cache and the caller from the token — ADR-015).
 * - `authenticatedFetch` THROWS for every non-2xx (an `ApiError` carrying the ProblemDetails), so the stable
 *   `errorCode` (ADR-019) is read off the error, never off a returned response.
 *
 * Component Justification (CLAUDE.md §11): (1) Existing — `documentAssociationWrite.ts` is the sibling BFF write
 * helper; the BFF route is new (IntakeSubmitEndpoints). (2) Extension — no existing helper calls this route.
 * (3) Cost of doing nothing — the Console action has no way to submit and map the BFF's refusals to messages.
 */

import { buildBffApiUrl, isApiError, problemOf, type AuthenticatedFetchFn } from '@spaarke/auth';

/** The BFF route (host-only base + this path; `buildBffApiUrl` keeps exactly one `/api/`). */
export const INTAKE_SUBMIT_PATH = '/api/intake/requests';

/** The header that names one click. */
export const IDEMPOTENCY_HEADER = 'X-Idempotency-Key';

/** `sprk_servicerequest.sprk_requesttype` value of NDA review — the only type the Console door accepts besides "none". */
export const NDA_REQUEST_TYPE = 100000000;

/** The stable error codes of the route (the BFF's `IntakeSubmitEndpoints`). */
export const INTAKE_ERROR = {
  disabled: 'INTAKE_DISABLED',
  keyRequired: 'INTAKE_IDEMPOTENCY_KEY_REQUIRED',
  keyReused: 'INTAKE_IDEMPOTENCY_KEY_REUSED',
  requestTypeUnsupported: 'INTAKE_REQUEST_TYPE_UNSUPPORTED',
  documentNotFound: 'INTAKE_DOCUMENT_NOT_FOUND',
  forbidden: 'INTAKE_FORBIDDEN',
  containerRefused: 'INTAKE_CONTAINER_REFUSED',
  ownerUnresolved: 'INTAKE_OWNER_UNRESOLVED',
  unavailable: 'INTAKE_UNAVAILABLE',
  /** 400: the chosen request type cannot review the file's format (NDA review: Word .docx only). Nothing was created. */
  notReviewable: 'INTAKE_NOT_REVIEWABLE',
} as const;

/** True when the file can be submitted for NDA review: the NDA harness reviews Word (.docx) files only (the BFF's same rule). */
export function isNdaReviewableFileName(fileName: string): boolean {
  return /\.docx$/i.test(fileName);
}

export interface IntakeSubmitArgs {
  readonly authenticatedFetch: AuthenticatedFetchFn;
  /** BFF host only (no `/api`). */
  readonly bffBaseUrl: string;
  /** The chat session the file was uploaded into. */
  readonly sessionId: string;
  /** The file's id in the session's upload manifest. */
  readonly sessionFileId: string;
  /** `NDA_REQUEST_TYPE`, or null/undefined to let the run classify the document. */
  readonly requestType?: number | null;
  /** One per click; reused when that click is retried. */
  readonly idempotencyKey: string;
}

export interface IntakeSubmitSuccess {
  readonly ok: true;
  /** True for the first submit of the key (201); false for a repeat of it (200, the same ids). */
  readonly created: boolean;
  readonly requestId: string;
  readonly documentId: string;
  readonly runId: string;
  /** The request number Dataverse assigned, when it had one at the time. */
  readonly requestNumber: string | null;
}

export interface IntakeSubmitFailure {
  readonly ok: false;
  /** HTTP status, or null when no response arrived (a network fault). */
  readonly status: number | null;
  /** The route's stable `errorCode`, or null when the response carried none. */
  readonly errorCode: string | null;
  /**
   * True when pressing Submit again for the SAME click can succeed (a transient fault: the BFF's 503
   * `INTAKE_UNAVAILABLE`, or no response at all). The caller then reuses the key. Every other failure is a
   * refusal that a retry would only repeat, so the next click mints a new key.
   */
  readonly retryable: boolean;
}

export type IntakeSubmitResult = IntakeSubmitSuccess | IntakeSubmitFailure;

/** A fresh idempotency key for one click. */
export function newIdempotencyKey(): string {
  return crypto.randomUUID();
}

function stringOrNull(value: unknown): string | null {
  return typeof value === 'string' && value.length > 0 ? value : null;
}

/**
 * Submits the session file as a request. Never throws: every failure is an {@link IntakeSubmitFailure}.
 */
export async function submitIntakeRequest(args: IntakeSubmitArgs): Promise<IntakeSubmitResult> {
  const body: Record<string, unknown> = { sessionId: args.sessionId, sessionFileId: args.sessionFileId };
  if (args.requestType != null) {
    body.requestType = args.requestType;
  }

  try {
    const response = await args.authenticatedFetch(buildBffApiUrl(args.bffBaseUrl, INTAKE_SUBMIT_PATH), {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', [IDEMPOTENCY_HEADER]: args.idempotencyKey },
      body: JSON.stringify(body),
    });
    const json = (await response.json()) as Record<string, unknown>;
    const requestId = stringOrNull(json.requestId);
    const documentId = stringOrNull(json.documentId);
    const runId = stringOrNull(json.runId);
    if (!requestId || !documentId || !runId) {
      // A 2xx that is not this route's body (a proxy page, a contract drift): not a submit we can show.
      return { ok: false, status: response.status, errorCode: null, retryable: false };
    }

    return {
      ok: true,
      created: response.status === 201,
      requestId,
      documentId,
      runId,
      requestNumber: stringOrNull(json.requestNumber),
    };
  } catch (err) {
    if (isApiError(err)) {
      const errorCode = stringOrNull(problemOf(err)?.errorCode);
      // The route's own transient code, or a gateway answer that carries no code at all (502/503/504 from in front of the BFF).
      const transient = errorCode === INTAKE_ERROR.unavailable || (errorCode === null && [502, 503, 504].includes(err.status));
      return { ok: false, status: err.status, errorCode, retryable: transient };
    }

    // No response (offline, a reset connection) or a sign-in failure: the click may not have reached the BFF,
    // and the same key is safe to send again.
    return { ok: false, status: null, errorCode: null, retryable: true };
  }
}
