/**
 * DocketReviewQueueWidgetService - the client of the docket review queue routes (spaarke-rules-engine-r1 tasks 501 and 600):
 *
 *   GET  /api/rules/review-queue                      GET  /api/rules/review-queue/{id}
 *   GET  /api/rules/review-queue/attention            POST /api/rules/review-queue/{id}/confirm | correct | reassign | dismiss
 *                                                     POST /api/rules/review-queue/{id}/preview (writes nothing)
 *
 * and of the two notification routes the screen's notices use, both of which act on the caller's own rows only:
 *
 *   GET  /api/notifications/pending?kind=rules-notice  POST /api/notifications/{id}/dismiss
 *
 * `@spaarke/notifications` is not used for these two: it pushes each pending row once per client to registered handlers, with no read on
 * demand, no kind filter and no dismiss. This package does not depend on it, and its one client belongs to the host.
 *
 * It decides no access: the BFF reads and writes everything as the caller. It never throws: a call answers `{ ok: true, value }` or a
 * failure with the status, the stable code (`errorCode`, else `reasonCode`), the server's `detail` and, for `action_exists`, the ids.
 * The sentences a person reads are chosen in `DocketReviewQueueWidgetModel.ts`.
 *
 * This client sends a decision once and never repeats it by itself.
 *
 * ADR-028: the fetch is injected (`@spaarke/auth`'s `authenticatedFetch`, which throws; a fetch that returns failures is read too).
 * ADR-015: the log carries ids, the status and the codes only. The reasons for Tasks left out are in the request's body and nowhere else.
 */

import { isDocketTaskPreview, type DocketLeaveOut, type DocketTaskPreview } from '@spaarke/ui-components';
import { kindHasSuggestion } from './DocketReviewQueueWidgetModel';
import type {
  AttentionPage,
  CorrectionRequest,
  PendingNotices,
  PreviewAsk,
  ReviewCall,
  ReviewCard,
  ReviewDisposition,
  ReviewFailure,
  ReviewFilters,
  ReviewQueuePage,
} from './DocketReviewQueueWidgetModel';

/** A fetch that throws its failures (`authenticatedFetch`) or returns them. */
export type ReviewFetchFn = (url: string, init?: RequestInit) => Promise<Response>;

/** The injected client. */
export interface ReviewQueueService {
  list(
    filters: ReviewFilters,
    currentUserId: string | null,
    continuation: string | null
  ): Promise<ReviewCall<ReviewQueuePage>>;
  attention(continuation: string | null): Promise<ReviewCall<AttentionPage>>;
  card(candidateId: string): Promise<ReviewCall<ReviewCard>>;
  /** What confirming would bring, or correcting to the type and date asked for. */
  preview(candidateId: string, ask: PreviewAsk): Promise<ReviewCall<DocketTaskPreview>>;
  /**
   * `version` is that of the card the person saw, on every decision. Another version answers 409 `rules.candidate.conflict`.
   * `leaveOut` names the Tasks that are not created; without any, the request does not mention them.
   */
  confirm(
    candidateId: string,
    version: string,
    knownActionEventIds: string[] | null,
    leaveOut?: DocketLeaveOut[]
  ): Promise<ReviewCall<ReviewDisposition>>;
  correct(
    candidateId: string,
    version: string,
    correction: CorrectionRequest,
    leaveOut?: DocketLeaveOut[]
  ): Promise<ReviewCall<ReviewDisposition>>;
  reassign(candidateId: string, version: string, ownerId: string): Promise<ReviewCall<ReviewDisposition>>;
  dismiss(candidateId: string, version: string): Promise<ReviewCall<ReviewDisposition>>;
  /** The caller's own pending rules notices, of every outcome kind. */
  notices(): Promise<ReviewCall<PendingNotices>>;
  /** Ends one of the caller's notices. 404: it is not pending for the caller any more. */
  dismissNotice(outboxRowId: string): Promise<ReviewCall<unknown>>;
}

const isRecord = (value: unknown): value is Record<string, unknown> => typeof value === 'object' && value !== null;
const asString = (value: unknown): string | null => (typeof value === 'string' && value.length > 0 ? value : null);
const named = (error: unknown, name: string): boolean => isRecord(error) && error.name === name;

function failureOf(label: string, status: number | null, body: unknown): ReviewFailure {
  const problem = isRecord(body) ? body : null;
  const code = asString(problem?.errorCode) ?? asString(problem?.reasonCode);
  const ids = problem?.actionEventIds;
  console.warn(`[reviewQueue.${label}] refused`, { status, code });
  return {
    ok: false,
    status,
    code,
    detail: asString(problem?.detail),
    actionEventIds: Array.isArray(ids) ? (ids as unknown[]).filter((id): id is string => typeof id === 'string') : null,
  };
}

/** A thrown `ApiError` carries the status and the problem; an `AuthError` is a sign-in that did not work. */
function thrownFailure(label: string, error: unknown): ReviewFailure {
  if (named(error, 'ApiError')) {
    const api = error as { status?: unknown; problemDetails?: unknown };
    return failureOf(label, typeof api.status === 'number' ? api.status : null, api.problemDetails);
  }
  const signIn = named(error, 'AuthError') && (error as { code?: unknown }).code !== 'not_initialized';
  return failureOf(label, signIn ? 401 : null, null);
}

async function call<T>(
  fetchFn: ReviewFetchFn,
  label: string,
  address: string,
  init: RequestInit,
  accept: (json: unknown) => boolean
): Promise<ReviewCall<T>> {
  let response: Response;
  try {
    response = await fetchFn(address, init);
  } catch (error) {
    return thrownFailure(label, error);
  }

  let json: unknown = null;
  try {
    json = await response.json();
  } catch {
    json = null;
  }

  if (!response.ok) return failureOf(label, response.status, json);
  // A 200 that is not the contract's shape is never shown as an answer.
  return accept(json) ? { ok: true, value: json as T } : failureOf(label, null, null);
}

const isList = (value: unknown): value is unknown[] => Array.isArray(value);
const isItem = (value: unknown): boolean =>
  isRecord(value) && typeof value.candidateId === 'string' && isList(value.bandReasons) && isList(value.channels);

const isPage = (json: unknown): boolean => isRecord(json) && isList(json.items) && json.items.every(isItem);
const isCase = (value: unknown): boolean =>
  isRecord(value) &&
  (typeof value.candidateId === 'string' ||
    (value.candidateId === null && typeof value.kind === 'string' && !kindHasSuggestion(value.kind)));
const isAttention = (json: unknown): boolean => isRecord(json) && isList(json.cases) && json.cases.every(isCase);
const isCard = (json: unknown): boolean =>
  isRecord(json) && isItem(json.candidate) && isList(json.sources) && isList(json.facts) && isList(json.evidence);
const isNotices = (json: unknown): boolean => isRecord(json) && isList(json.items) && json.items.every(isRecord);
const isDisposition = (json: unknown): boolean =>
  isRecord(json) && typeof json.outcome === 'string' && typeof json.status === 'string';

export function createReviewQueueService(options: {
  fetch: ReviewFetchFn;
  /** The BFF base URL, with or without a trailing slash. */
  baseUrl: string;
}): ReviewQueueService {
  const { fetch: fetchFn, baseUrl } = options;
  const api = `${baseUrl.replace(/\/+$/, '')}/api`;
  const base = `${api}/rules/review-queue`;
  const one = (candidateId: string) => `${base}/${encodeURIComponent(candidateId)}`;
  const withQuery = (address: string, query: URLSearchParams) => {
    const text = query.toString();
    return text ? `${address}?${text}` : address;
  };
  const get = <T>(label: string, address: string, accept: (json: unknown) => boolean) =>
    call<T>(fetchFn, label, address, { method: 'GET', headers: { Accept: 'application/json' } }, accept);

  const send = <T>(
    label: string,
    address: string,
    body: Record<string, unknown>,
    accept: (json: unknown) => boolean
  ) => {
    const init: RequestInit = {
      method: 'POST',
      headers: { Accept: 'application/json', 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    };
    return call<T>(fetchFn, label, address, init, accept);
  };
  const post = (label: string, address: string, body: Record<string, unknown>) =>
    send<ReviewDisposition>(label, address, body, isDisposition);
  const without = (leaveOut?: DocketLeaveOut[]) => (leaveOut && leaveOut.length > 0 ? { leaveOut } : {});

  return {
    list: (filters, currentUserId, continuation) => {
      const query = new URLSearchParams();
      if (filters.band !== 'all') query.set('band', filters.band);
      if (filters.reviewer === 'me' && currentUserId) query.set('ownerId', currentUserId);
      if (filters.office) query.set('office', filters.office);
      if (filters.minAgeDays) query.set('minAgeDays', filters.minAgeDays);
      if (continuation) query.set('continuation', continuation);
      return get<ReviewQueuePage>('list', withQuery(base, query), isPage);
    },
    attention: continuation => {
      const query = new URLSearchParams();
      if (continuation) query.set('continuation', continuation);
      return get<AttentionPage>('attention', withQuery(`${base}/attention`, query), isAttention);
    },
    card: candidateId => get<ReviewCard>('card', one(candidateId), isCard),
    preview: (candidateId, { version, actionTypeCode, officeDate }) =>
      send<DocketTaskPreview>(
        'preview',
        `${one(candidateId)}/preview`,
        { version, ...(actionTypeCode ? { actionTypeCode } : {}), ...(officeDate ? { officeDate } : {}) },
        isDocketTaskPreview
      ),
    confirm: (candidateId, version, knownActionEventIds, leaveOut) =>
      post('confirm', `${one(candidateId)}/confirm`, {
        version,
        ...(knownActionEventIds ? { knownActionEventIds } : {}),
        ...without(leaveOut),
      }),
    correct: (candidateId, version, correction, leaveOut) =>
      post('correct', `${one(candidateId)}/correct`, { ...correction, version, ...without(leaveOut) }),
    reassign: (candidateId, version, ownerId) => post('reassign', `${one(candidateId)}/reassign`, { ownerId, version }),
    dismiss: (candidateId, version) => post('dismiss', `${one(candidateId)}/dismiss`, { version }),
    notices: () => get<PendingNotices>('notices', `${api}/notifications/pending?kind=rules-notice`, isNotices),
    dismissNotice: outboxRowId =>
      // Answers 204: there is no body to check.
      call<unknown>(
        fetchFn,
        'dismissNotice',
        `${api}/notifications/${encodeURIComponent(outboxRowId)}/dismiss`,
        { method: 'POST', headers: { Accept: 'application/json' } },
        () => true
      ),
  };
}
