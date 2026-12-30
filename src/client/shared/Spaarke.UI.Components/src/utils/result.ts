/**
 * Typed Result pattern for safe, exception-free error handling across data-service layers.
 *
 * A service method returns `IResult<T>` instead of throwing. The caller checks `result.success`
 * before reading `result.data` or `result.error`.
 *
 * This module is the one client copy of the pattern (#3100). It was previously duplicated in
 * `src/solutions/LegalWorkspace/src/types/result.ts` and in `@spaarke/daily-briefing-components`;
 * both now re-export from here.
 *
 * PCF-safe (ADR-012, ADR-022): pure TypeScript with NO imports (no React, Fluent or Xrm). It is
 * re-exported from `pcf-safe.ts`; `__tests__/result.test.ts` guards both facts.
 */

/** Error detail attached to a failed IResult */
export interface IResultError {
  /** Short machine-readable error code (e.g. "NOT_FOUND", "NETWORK_ERROR") */
  code: string;
  /** Human-readable description suitable for display or logging */
  message: string;
  /** Optional raw error payload from the underlying Xrm.WebApi rejection */
  raw?: unknown;
}

/** Successful result — discriminated by success: true */
export interface ISuccessResult<T> {
  success: true;
  data: T;
}

/** Failed result — discriminated by success: false */
export interface IFailureResult {
  success: false;
  error: IResultError;
}

/**
 * IResult<T> is the union type returned by data-service methods.
 *
 * Usage pattern:
 *   const result = await service.getMattersByUser(userId);
 *   if (result.success) {
 *     // result.data is IMatter[]
 *   } else {
 *     // result.error.code / result.error.message
 *   }
 */
export type IResult<T> = ISuccessResult<T> | IFailureResult;

/** Factory helper: create a successful result */
export function ok<T>(data: T): ISuccessResult<T> {
  return { success: true, data };
}

/** Factory helper: create a failed result */
export function fail(code: string, message: string, raw?: unknown): IFailureResult {
  return { success: false, error: { code, message, raw } };
}

/**
 * Wraps an async call (typically an `Xrm.WebApi` call) and converts any rejection into an
 * IFailureResult. The message is the rejection's `message` string, or the rejection itself when it
 * is a string; anything else gets a generic message. The rejection is always kept in `error.raw`.
 */
export async function tryCatch<T>(fn: () => Promise<T>, errorCode: string = 'UNKNOWN_ERROR'): Promise<IResult<T>> {
  try {
    const data = await fn();
    return ok(data);
  } catch (e: unknown) {
    const raw = e;
    let message = 'An unexpected error occurred.';

    if (e && typeof e === 'object') {
      const err = e as Record<string, unknown>;
      if (typeof err['message'] === 'string') {
        message = err['message'];
      }
    } else if (typeof e === 'string') {
      message = e;
    }

    return fail(errorCode, message, raw);
  }
}
