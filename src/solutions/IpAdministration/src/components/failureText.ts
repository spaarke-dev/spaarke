import type { ApiFailure } from '../../../_ebilling-shared/apiFailure';

/** The sentence an administrator sees for a failed call: the BFF's own words when it sent any, else one fitted to the status. */
export function failureText(failure: ApiFailure, doing: string): string {
  if (failure.signInFailed) return 'Sign-in could not be verified for this session. Reload the page and try again.';
  if (failure.detail) return failure.detail;
  if (failure.status === 403) return `You are not allowed to ${doing}. Only an IP administrator can.`;
  if (failure.status === 409) return `The record changed or the value is taken, so nothing was changed while you tried to ${doing}. Reload and try again.`;
  return `Could not ${doing}. Nothing was changed. Try again in a few minutes.`;
}

/** The sentence for a failed read. A read changes nothing, so it says nothing about changes. */
export function readFailureText(failure: ApiFailure, doing: string): string {
  const told = failure.signInFailed || failure.detail || failure.status === 403;
  return told ? failureText(failure, doing) : `Could not ${doing}. Try again in a few minutes.`;
}
