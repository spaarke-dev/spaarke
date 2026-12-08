/**
 * Typed Result pattern for safe, exception-free error handling across the data service layer.
 *
 * Every Xrm.WebApi call returns IResult<T> instead of throwing.
 * Consumer checks result.success before accessing result.data or result.error.
 *
 * The implementation lives in `@spaarke/ui-components` (`utils/result`, exported from `pcf-safe`) — the
 * one client copy (#3100). This file re-exports it so existing `../types/result` imports keep working.
 */

export { ok, fail, tryCatch } from '@spaarke/ui-components/utils/result';
export type { IResult, IResultError, ISuccessResult, IFailureResult } from '@spaarke/ui-components/utils/result';
