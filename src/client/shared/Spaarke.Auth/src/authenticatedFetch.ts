import type { IProblemDetails, OkResponse } from './types';
import { ApiError, AuthError } from './errors';
import { getAuthProvider } from './initAuth';
import { buildBffApiUrl } from './buildBffApiUrl';

/** Exponential backoff base delay (ms). */
const RETRY_BASE_MS = 500;

/** Maximum number of 401 retry attempts. */
const MAX_RETRIES = 3;

/**
 * Performs a fetch request with BFF Bearer token authentication.
 *
 * Features:
 *   - Auto-attaches Bearer header from SpaarkeAuthProvider
 *   - Never sends a request without a token (#1453): if none can be acquired it
 *     throws instead. Sending it anyway only earned a 401, and each 401 retry
 *     re-ran the silent → popup chain, so a user could see repeated popups.
 *   - 401 retry with exponential backoff (up to 3 attempts)
 *   - RFC 7807 ProblemDetails error parsing
 *   - Returns Response on success, throws ApiError or AuthError on failure
 *
 * @param url Full or relative URL to fetch
 * @param init Standard fetch RequestInit options
 * @returns The successful Response (`ok: true`, a 2xx status) — typed {@link OkResponse},
 *   so a `res.status === 404` check after the call does not compile
 * @throws ApiError for every non-2xx response (`.status`, parsed ProblemDetails)
 * @throws AuthError `no_token` when no token can be acquired (the request is not sent),
 *   or `auth_exhausted` when the BFF still answers 401 after retries
 */
export async function authenticatedFetch(url: string, init?: RequestInit): Promise<OkResponse> {
  let provider: ReturnType<typeof getAuthProvider>;
  try {
    provider = getAuthProvider();
  } catch (err) {
    // #3491: a call before initAuth() is a start-up defect in the calling page. Nothing is sent
    // (fail closed); say so in the console, since the caller's UI may only show a generic failure.
    console.error(`[SpaarkeAuth] authenticatedFetch(${url}) was called before initAuth(); the request was not sent.`);
    throw err;
  }

  // Resolve relative URLs against the configured BFF base URL
  const resolvedUrl = resolveUrl(url, provider.getConfig().bffBaseUrl);

  let lastResponse: Response | null = null;

  for (let attempt = 0; attempt < MAX_RETRIES; attempt++) {
    const token = await provider.getAccessToken();
    if (!token) {
      throw new AuthError('No access token could be acquired; the request was not sent', 'no_token');
    }
    const headers = new Headers(init?.headers);
    headers.set('Authorization', `Bearer ${token}`);

    lastResponse = await fetch(resolvedUrl, { ...init, headers });

    // Success — return immediately. The one place an `OkResponse` is made: `ok` is true here, so the
    // status is 2xx (lib.dom types `ok` as boolean and `status` as number, so the narrowing is asserted).
    if (lastResponse.ok) {
      return lastResponse as OkResponse;
    }

    // 401 — clear cache and retry with backoff
    if (lastResponse.status === 401 && attempt < MAX_RETRIES - 1) {
      provider.clearCache();
      const delay = RETRY_BASE_MS * Math.pow(2, attempt);
      await sleep(delay);
      continue;
    }

    // Non-401 error — parse and throw immediately
    break;
  }

  // All retries exhausted or non-retryable error
  if (!lastResponse) {
    throw new AuthError('No response received', 'no_response');
  }

  if (lastResponse.status === 401) {
    throw new AuthError('Authentication failed after all retry attempts', 'auth_exhausted');
  }

  // Try to parse RFC 7807 ProblemDetails
  const problemDetails = await tryParseProblemDetails(lastResponse);
  throw new ApiError(
    problemDetails?.detail ?? problemDetails?.title ?? `HTTP ${lastResponse.status}`,
    lastResponse.status,
    problemDetails
  );
}

/**
 * Resolve a potentially relative URL against the BFF base URL.
 *
 * If the URL is absolute (http/https), it is used as-is.
 * If the URL is relative, it is routed through buildBffApiUrl() so the
 * final URL always has a correct `/api/` prefix — even if the caller
 * forgot to include it. This is a safety net for the recurring
 * `/api` missing / duplicated production bug.
 */
function resolveUrl(url: string, baseUrl: string): string {
  if (url.startsWith('http://') || url.startsWith('https://')) {
    return url;
  }
  if (!baseUrl) return url;
  return buildBffApiUrl(baseUrl, url);
}

/** Attempt to parse a response body as RFC 7807 ProblemDetails. */
async function tryParseProblemDetails(response: Response): Promise<IProblemDetails | null> {
  try {
    const contentType = response.headers.get('content-type') ?? '';
    if (contentType.includes('application/json') || contentType.includes('application/problem+json')) {
      const body = await response.json();
      if (body && typeof body === 'object' && ('title' in body || 'status' in body)) {
        return body as IProblemDetails;
      }
    }
  } catch {
    // Body parsing failed — return null
  }
  return null;
}

function sleep(ms: number): Promise<void> {
  return new Promise(resolve => setTimeout(resolve, ms));
}
