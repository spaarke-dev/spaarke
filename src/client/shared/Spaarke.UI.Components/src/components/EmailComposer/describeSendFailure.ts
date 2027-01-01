/**
 * describeSendFailure.ts
 *
 * Turns a failed email send into the words the user sees (owner decision 2026-10-09: a failed send
 * shows a DESCRIPTIVE dialog — never nothing, never a bare "HTTP 500" or raw JSON).
 *
 * Two pure helpers, exported for unit tests and for hosts that render their own failure UI:
 *   - {@link toSendCommunicationError} — normalizes ANY thrown value from the send path into a
 *     `SendCommunicationError` (a fetch `TypeError` → status 0 / code `NETWORK`), so a host's
 *     `onError` fires for every failure, not only for server refusals.
 *   - {@link describeSendFailure} — `{ title, message, reference? }` for the dialog. The message is
 *     built from `status`/`code` plus the server's ProblemDetails `detail` (ADR-019) when that detail
 *     is a real sentence. `reference` is the correlation id, shown as "Reference: …" for support.
 *   - {@link toSendRequestError} — the same, for what the `sendCommunication()` call itself threw: anything its fetch
 *     threw without a response is `NETWORK` (task 220). {@link mayHaveBeenSent} — whether a failure may still have
 *     delivered the email (the composer then deletes nothing the attempt carried).
 */
import { SEND_OUTCOME_UNKNOWN, SendCommunicationError } from '../../services/communicationApi';
import { isApiError, isAuthFailure, problemOf } from '../../utils/thrownFetchError';
import { describeBodyRefusal, type IEmailReviewLink } from './emailBodyReview';

/** What the failure dialog shows. */
export interface ISendFailureDescription {
  /** Dialog title. */
  title: string;
  /** One or more sentences: what happened, what to do, and that the draft is still there. */
  message: string;
  /** Correlation id for support (rendered as "Reference: …"). Absent when the server sent none. */
  reference?: string;
  /** Links to show with the message, each with the address it goes to. */
  links?: readonly IEmailReviewLink[];
}

/** Code for a send that never reached the server (offline, DNS, CORS, blocked request). */
export const SEND_FAILURE_NETWORK_CODE = 'NETWORK';
/** Code for a client-side failure that is neither a server refusal nor a network failure. */
export const SEND_FAILURE_CLIENT_CODE = 'CLIENT_ERROR';
/**
 * Code for a send the server ACCEPTED (2xx) without returning the record id — the email most likely went
 * out but Spaarke did not confirm/record it. Resending would duplicate it.
 */
export const SEND_FAILURE_UNCONFIRMED_CODE = 'SENT_UNCONFIRMED';

/**
 * Reason codes `spaarke_send_email` returns for its idempotency / unknown-outcome answers (McpIdempotency.cs,
 * SendEmailTool.cs). Only the MCP host path produces them; the REST host never does, so its 409 / 5xx wording is
 * unchanged. Each has its own wording because the generic 409 ("changed elsewhere, close and reopen") and 5xx
 * ("try again shortly") text would mislead: reopening gives a new key and a second email, and a replayed unknown outcome
 * must never read as "not sent".
 */
export const MCP_SEND_OUTCOME_UNKNOWN_CODE = 'mcp.email_outcome_unknown';
export const MCP_SEND_IN_PROGRESS_CODE = 'mcp.idempotency_in_progress';
export const MCP_SEND_KEY_REUSED_CODE = 'mcp.idempotency_key_reused';
export const MCP_SEND_IDEMPOTENCY_UNAVAILABLE_CODE = 'mcp.idempotency_unavailable';
export const MCP_SEND_NOT_SENT_CODE = 'mcp.email_not_sent';

/** The sentence `sendCommunication` already uses for an expired sign-in (kept identical). */
const SIGN_IN_EXPIRED = 'Your sign-in has expired. Refresh the page and sign in again, then resend.';

const DRAFT_KEPT = 'Your draft is still here — nothing was lost.';

// `sendCommunication` (communicationApi.ts) throws these plain Errors only AFTER a 2xx response, when the body
// carries no `communicationId` — the server accepted the send. Kept in step with that module's messages.
const UNCONFIRMED_SEND_MESSAGE =
  /^sendCommunication: response (did not include communicationId|body was not valid JSON)/;

// Browser wording for a fetch that never got a response: Chromium, Firefox, Safari, React Native/polyfills, and the
// WebKit (NSURLError) sentences Safari surfaces as the TypeError's message when offline or when the connection drops.
const NETWORK_MESSAGE =
  /failed to fetch|networkerror|load failed|network request failed|network error|internet connection appears to be offline|network connection was lost|could not connect to the server/i;

/** A `TypeError` by name: one thrown by another frame's `fetch` fails `instanceof TypeError` here. */
function isTypeErrorByName(err: unknown): boolean {
  return (
    err instanceof TypeError ||
    (typeof err === 'object' && err !== null && (err as { name?: unknown }).name === 'TypeError')
  );
}

// Generic status titles and framework boilerplate that say nothing the status does not already say.
const GENERIC_DETAILS = new Set(
  [
    'bad request',
    'unauthorized',
    'forbidden',
    'not found',
    'conflict',
    'precondition failed',
    'payload too large',
    'request entity too large',
    'unprocessable entity',
    'too many requests',
    'internal server error',
    'bad gateway',
    'service unavailable',
    'gateway timeout',
    'an error occurred while processing your request.',
    'one or more validation errors occurred.',
    'an unexpected error occurred.',
    'an unexpected error occurred',
  ].map(s => s.toLowerCase())
);

const MAX_DETAIL_LENGTH = 300;

/**
 * Normalize anything the send path can throw into a {@link SendCommunicationError}.
 *
 * - `SendCommunicationError` → itself.
 * - `@spaarke/auth` `ApiError` / `AuthError` (defensive — `sendCommunication` already converts them).
 * - A fetch `TypeError` ("Failed to fetch") or a `TimeoutError` → status 0, code `NETWORK`.
 * - `sendCommunication`'s "2xx without a record id" errors → status 0, code `SENT_UNCONFIRMED`.
 * - Any other `Error` (an argument guard, an unreadable 2xx body) → status 0, code `CLIENT_ERROR`,
 *   `detail` = its message (a developer string — {@link describeSendFailure} does not show it).
 */
export function toSendCommunicationError(err: unknown): SendCommunicationError {
  if (err instanceof SendCommunicationError) return err;
  if (isApiError(err)) {
    if (err.status === 401) return new SendCommunicationError(401, 'HTTP_401', SIGN_IN_EXPIRED);
    return SendCommunicationError.fromProblem(err.status, problemOf(err), err.message);
  }
  if (isAuthFailure(err)) return new SendCommunicationError(401, 'HTTP_401', SIGN_IN_EXPIRED);

  const name = typeof err === 'object' && err !== null ? (err as { name?: unknown }).name : undefined;
  const message = messageOf(err);
  if (UNCONFIRMED_SEND_MESSAGE.test(message)) {
    return new SendCommunicationError(0, SEND_FAILURE_UNCONFIRMED_CODE, message);
  }
  if ((isTypeErrorByName(err) && NETWORK_MESSAGE.test(message)) || name === 'TimeoutError') {
    return new SendCommunicationError(0, SEND_FAILURE_NETWORK_CODE, message || 'Network request failed');
  }
  return new SendCommunicationError(0, SEND_FAILURE_CLIENT_CODE, message || 'Unknown error');
}

function messageOf(err: unknown): string {
  if (err instanceof Error) return err.message;
  if (typeof err === 'string') return err;
  const message = typeof err === 'object' && err !== null ? (err as { message?: unknown }).message : undefined;
  return typeof message === 'string' ? message : '';
}

/**
 * Normalize what the `sendCommunication()` CALL itself threw (task 220, #2946). `sendCommunication` converts every HTTP
 * outcome into a `SendCommunicationError` and throws its own plain `Error`s only for an argument guard (before the
 * request) or a 2xx body without an id ("sendCommunication: …"); it rethrows anything the injected fetch threw
 * unchanged. So what reaches the caller from that call and is neither of those came out of a fetch that never got a
 * response (a `TypeError` with any browser's wording, from any frame, or a host fetch's own error): `NETWORK`. Use it
 * only around that one call, so a programming error elsewhere in the send path still reads as `CLIENT_ERROR`.
 */
export function toSendRequestError(err: unknown): SendCommunicationError {
  if (err instanceof SendCommunicationError || isApiError(err) || isAuthFailure(err)) {
    return toSendCommunicationError(err);
  }
  const message = messageOf(err);
  if (/^sendCommunication: /.test(message)) return toSendCommunicationError(err);
  return new SendCommunicationError(0, SEND_FAILURE_NETWORK_CODE, message || 'Network request failed');
}

/**
 * Whether a failed send may still have delivered the email, so nothing it carried may be deleted: no response
 * (`NETWORK` — a connection that drops after the send looks the same), a 2xx without an id (`SENT_UNCONFIRMED`), a
 * 5xx (the BFF turns any failure after the Graph send into a 500), or an outcome the server calls unknown (a mail-service
 * 408). Every other 4xx is refused before the send, and
 * `CLIENT_ERROR` never left the client.
 */
export function mayHaveBeenSent(err: SendCommunicationError): boolean {
  return (
    err.code === SEND_FAILURE_NETWORK_CODE ||
    err.code === SEND_FAILURE_UNCONFIRMED_CODE ||
    // A 409 that says the same send is running, or was already attempted: the first email may well have gone out.
    err.code === MCP_SEND_IN_PROGRESS_CODE ||
    err.code === MCP_SEND_KEY_REUSED_CODE ||
    err.sendOutcome === SEND_OUTCOME_UNKNOWN ||
    err.status >= 500
  );
}

/**
 * The server's `detail` as a sentence the user can read, or `undefined` when it carries nothing
 * useful: empty, "HTTP 500", a bare status title, raw JSON/HTML, or one of our own developer strings.
 */
export function meaningfulDetail(detail: string | undefined): string | undefined {
  const text = (detail ?? '').replace(/\s+/g, ' ').trim();
  if (!text) return undefined;
  if (/^HTTP[ _]?\d{3}\b/i.test(text)) return undefined;
  if (/^[[{<]/.test(text)) return undefined; // raw JSON / HTML error page
  if (/^(sendCommunication|EmailComposer)\b/.test(text)) return undefined; // developer strings
  if (NETWORK_MESSAGE.test(text) && text.length < 80) return undefined; // browser wording, not the server's
  if (GENERIC_DETAILS.has(text.toLowerCase())) return undefined;
  const clipped = text.length > MAX_DETAIL_LENGTH ? `${text.slice(0, MAX_DETAIL_LENGTH - 1).trimEnd()}…` : text;
  return /[.!?…]$/.test(clipped) ? clipped : `${clipped}.`;
}

function join(...parts: Array<string | undefined>): string {
  return parts.filter((p): p is string => !!p).join(' ');
}

/**
 * Describe a failed send for the user. Accepts anything (it normalizes via
 * {@link toSendCommunicationError}); the composer is still open with the draft intact when this is
 * shown, so every message says so — except where the suggested next step (refresh, reopen) would
 * itself clear the draft, where it says to copy the text first.
 */
export function describeSendFailure(err: unknown): ISendFailureDescription {
  const e = toSendCommunicationError(err);
  const detail = meaningfulDetail(e.detail);
  const reference = e.correlationId && e.correlationId.trim() ? e.correlationId.trim() : undefined;
  const bodyRefusal = describeBodyRefusal(e);
  if (bodyRefusal) return reference ? { ...bodyRefusal, reference } : bodyRefusal;
  let title = 'Email not sent';
  let message: string;

  // The MCP send tool's own answers, keyed strictly on its `mcp.*` reason codes and checked before any status branch.
  // The server's developer text (it names `idempotencyKey`) is never shown for these.
  if (e.code === MCP_SEND_OUTCOME_UNKNOWN_CODE) {
    // A replay of a send whose outcome was never confirmed. The email goes from the firm's shared mailbox, so the
    // user's own Sent Items proves nothing.
    title = 'Email may have been sent';
    message = join(
      "Spaarke couldn't confirm whether this email went out.",
      "Before you send it again, check the matter's sent email record for it.",
      'Your draft is still here.'
    );
  } else if (e.code === MCP_SEND_IN_PROGRESS_CODE) {
    title = 'Email is still sending';
    message = join(
      'Still sending. Wait a moment, then press Send again. It will not send twice.',
      'Your draft is still here.'
    );
  } else if (e.code === MCP_SEND_KEY_REUSED_CODE) {
    title = 'Email may have been sent';
    message = join(
      'This email was already sent or attempted before you changed it.',
      'Check whether it went out before you send a changed copy.',
      'If it did not, start a new email to send the changed copy.',
      'Your draft is still here.'
    );
  } else if (e.code === MCP_SEND_NOT_SENT_CODE) {
    // The server proved the email never left (it failed before the send), and kept nothing under the key.
    message = join(
      "The email service couldn't send this email, so nothing was sent. Try sending again.",
      'Your draft is still here.'
    );
  } else if (e.code === MCP_SEND_IDEMPOTENCY_UNAVAILABLE_CODE) {
    // Only THIS attempt is known not to have sent: an earlier press of Send for the same email may have gone out and its
    // answer been lost, and the server could not check (PR #3537 review). Never claim the email was not sent.
    title = "Couldn't send right now";
    message = join(
      "Spaarke couldn't check or reserve this send just now, so this attempt didn't send anything.",
      "If you already pressed Send for this email, check the matter's sent email record before you try again.",
      'Your draft is still here.'
    );
  } else if (e.code === SEND_FAILURE_UNCONFIRMED_CODE) {
    // The server accepted it: say so, and warn against a duplicate.
    title = 'Email may have been sent';
    message = join(
      "Spaarke accepted the email but didn't confirm it, so it may not appear on the record.",
      'Check your Sent Items before sending it again.',
      'Your draft is still here.'
    );
  } else if (e.sendOutcome === SEND_OUTCOME_UNKNOWN) {
    // The mail service never confirmed or refused it: never "not sent" or "try again", which sends it twice.
    title = 'Email may have been sent';
    message = join(
      'The mail service did not confirm that the email was sent.',
      'Check your Sent Items before sending it again.',
      'Your draft is still here.'
    );
  } else if (e.status === 0 && e.code === SEND_FAILURE_NETWORK_CODE) {
    // No response at all: usually the request never left, but a connection dropped after the send looks the
    // same — so never claim it definitely did not go out (resending would duplicate it). Say what failed: the
    // connection (#2946), never "something went wrong on this page".
    title = 'Email may not have been sent';
    message = join(
      'The connection to the Spaarke server failed before it answered. Check your network connection.',
      "If you're not sure whether it went out, check your Sent Items before sending again.",
      DRAFT_KEPT
    );
  } else if (e.status === 0) {
    message = join(
      'Something went wrong on this page and the email was not sent. Try sending again; if it keeps happening, contact support.',
      DRAFT_KEPT
    );
  } else if (e.status === 400 || e.status === 422) {
    message = detail
      ? join(detail, 'Correct it and send again.', DRAFT_KEPT)
      : join(
          "The email couldn't be accepted as written. Check the recipients, subject and attachments, then send again.",
          DRAFT_KEPT
        );
  } else if (e.status === 401) {
    message = join(
      SIGN_IN_EXPIRED,
      'Your draft is still here, but refreshing clears it — copy anything you want to keep first.'
    );
  } else if (e.status === 403 && /^FROM_/.test(e.code)) {
    // The sender mailbox was refused (`FROM_NOT_APPROVED` / `FROM_REQUIRED` — EmailComposer.types.ts).
    message = join(
      "You don't have permission to send this email from the selected mailbox.",
      detail,
      'Choose a different From mailbox or ask your administrator for access.',
      DRAFT_KEPT
    );
  } else if (e.status === 403) {
    // Any other refusal (a document or record the sender cannot use, a missing role) — don't guess the mailbox.
    message = join(
      "You don't have permission to send this email.",
      detail,
      'If you should have access, ask your administrator.',
      DRAFT_KEPT
    );
  } else if (e.status === 404) {
    message = join(
      "The record or mailbox this email depends on couldn't be found. It may have been deleted or moved.",
      detail,
      DRAFT_KEPT
    );
  } else if (e.status === 409 || e.status === 412) {
    message = join(
      'This email or its record was changed elsewhere while you were working. Close it, reopen it and try again.',
      detail,
      'Your draft is still here — copy anything you want to keep before you close it.'
    );
  } else if (e.status === 413) {
    message = join('The attachments are too large to send. Remove some attachments, then send again.', DRAFT_KEPT);
  } else if (e.status === 429) {
    message = join('Too many emails are being sent right now. Wait a moment, then send again.', DRAFT_KEPT);
  } else if (e.status >= 500) {
    message = join("The email service couldn't send this right now. Try again shortly.", detail, DRAFT_KEPT);
  } else {
    message = join("The email couldn't be sent.", detail, 'Try sending again.', DRAFT_KEPT);
  }

  return reference ? { title, message, reference } : { title, message };
}

/**
 * Describe a failed Save Draft for the user. `unavailable` = the host wired no draft persistence
 * (there is no BFF draft endpoint yet), so the button cannot work here.
 */
export function describeDraftSaveFailure(err: unknown, unavailable: boolean): ISendFailureDescription {
  const title = 'Draft not saved';
  if (unavailable) {
    return {
      title,
      message:
        "Saving a draft isn't available here yet. Your message is still open — send it when it's ready, or copy anything you want to keep before you close it.",
    };
  }
  const e = toSendCommunicationError(err);
  const detail = e.status === 0 ? undefined : meaningfulDetail(e.detail);
  const reference = e.correlationId && e.correlationId.trim() ? e.correlationId.trim() : undefined;
  const message = join(
    e.code === SEND_FAILURE_NETWORK_CODE
      ? "Couldn't reach the Spaarke server, so the draft wasn't saved. Check your network connection, then try again."
      : "The draft couldn't be saved.",
    detail,
    'Your message is still here — nothing was lost.'
  );
  return reference ? { title, message, reference } : { title, message };
}
