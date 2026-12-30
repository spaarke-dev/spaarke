/** The texts and the one timing of the sign-in screen (`SignInPrompt`). */
import type { InteractiveSignInFailure } from '@spaarke/auth';

/** The popup was blocked, closed, or failed. The hint matches the Office add-ins' sign-in message. */
export const SIGN_IN_FAILED_MESSAGE =
  'Sign-in did not complete. If a pop-up was blocked, allow pop-ups for this site and try again.';
/** The user signed in as someone other than the signed-in Dynamics user (#1656). */
export const SIGN_IN_MISMATCH_MESSAGE =
  'That account is not the one signed in to Dynamics. Sign in with the same account.';
/** The signed-in Dynamics user could not be read, so no account can be checked (#1656). */
export const SIGN_IN_UNVERIFIED_MESSAGE = "We couldn't confirm your Dynamics 365 user. Reload the page and try again.";
/** A sign-in window this prompt did not open is in the way, e.g. the one a page load may open by itself. */
export const SIGN_IN_BUSY_MESSAGE =
  'Sign-in is busy: a Microsoft sign-in window is already open. Finish signing in there, or close it and try again.';

/** How long after a click the button stays disabled: enough to stop a double click opening two windows. */
export const SIGN_IN_AGAIN_AFTER_MS = 5000;

/** Status text, first seconds of a sign-in. */
export const SIGNING_IN_STATUS = 'Signing in. Complete sign-in in the Microsoft window.';
/** Shown with a Reload button when the page has no auth provider. */
export const SIGN_IN_NOT_READY_MESSAGE =
  'Spaarke could not reach the sign-in service. Check your connection, then select Reload to try again.';
/** Status text once another click is allowed and would open a new window. */
export const SIGN_IN_WAITING_STATUS =
  'Waiting for you to finish in the Microsoft window. If you closed it or cannot find it, select Sign in to open a new one.';
/** Status text while the first window is certainly still open, so another click opens none (msal-browser 3/4). */
export const SIGN_IN_WINDOW_OPEN_STATUS =
  'The Microsoft sign-in window is still open. Finish signing in there, or close it and select Sign in.';

/** Shown with "Continue without signing in". */
export const CONTINUE_DETAIL = 'You can also continue without signing in, but parts of the page may not work.';

/** The text for a failed sign-in; `unsupported` and anything unexpected read as a plain failure. */
export function signInFailureMessage(failure: InteractiveSignInFailure | undefined): string {
  switch (failure) {
    case 'account_mismatch':
      return SIGN_IN_MISMATCH_MESSAGE;
    case 'user_unverified':
      return SIGN_IN_UNVERIFIED_MESSAGE;
    case 'busy':
      return SIGN_IN_BUSY_MESSAGE;
    default:
      return SIGN_IN_FAILED_MESSAGE;
  }
}
