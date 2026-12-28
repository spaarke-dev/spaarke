/**
 * The JSON request helper of a code page's BFF API client (#2866). One copy for Rule Review (ebilling-r1 task 077) and Agent Profile
 * (specialist-legal-agents-contracts-r2 task 031), which had identical copies of it.
 *
 * `authenticatedFetch` THROWS on any non-2xx (`ApiError`) and on an exhausted 401 (`AuthError`), so `call` decides every outcome in its
 * `catch`, through the `toFailure` the page gives it: the two pages show different facts of a failure, so each keeps its own shape.
 *
 * The only import is a type, so a page that uses this file and nothing else of the folder needs no extra module mapping.
 */

import type { AuthenticatedFetchFn } from '@spaarke/auth';

export type CallResult<T, F> = { ok: true; value: T } | { ok: false; failure: F };

export interface JsonCaller<F> {
  /** One call whose 2xx body is JSON. Never rejects: a refusal, a network error and an unreadable body all come back as a failure. */
  call<T>(url: string, init?: RequestInit): Promise<CallResult<T, F>>;
  /** The `init` of a request that carries a JSON body. */
  json(method: string, body: unknown): RequestInit;
}

export function createJsonCaller<F>(fetchFn: AuthenticatedFetchFn, toFailure: (err: unknown) => F): JsonCaller<F> {
  return {
    async call<T>(url: string, init?: RequestInit): Promise<CallResult<T, F>> {
      try {
        const res = await fetchFn(url, init);
        return { ok: true, value: (await res.json()) as T };
      } catch (err) {
        return { ok: false, failure: toFailure(err) };
      }
    },
    json: (method, body) => ({
      method,
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    }),
  };
}
