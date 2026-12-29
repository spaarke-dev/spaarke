/**
 * SignInPrompt — the Console's "Sign in to Spaarke" screen (#4110).
 *
 * Shown by `AppWithAuth` when the mount-time auth probe has no token after a few seconds, or has
 * exhausted its retries (#4627). Silent sign-in can fail for good (incognito, third-party cookies blocked, no cached
 * MSAL account, no device SSO), and the library's own popup fallback runs from that probe, not
 * from a click, so the browser blocks it unless pop-ups are allowed for the site. A sign-in the user can
 * rely on starts with a user action (spaarke-sso-binding INV-10); this button is that action.
 *
 * The click handler calls `getAuthProvider().signInInteractive()` DIRECTLY, with nothing awaited
 * before it, so the click's user activation is still valid when the popup opens.
 *
 * What happens after a successful sign-in is the caller's `onSignedIn` (App.tsx): one reload, so
 * the once-per-load bootstrap in `main.tsx` starts from the signed-in state, or an in-place
 * re-probe when that reload already happened. The button stays disabled once sign-in succeeded.
 *
 * While a sign-in is pending the button is disabled for SIGN_IN_AGAIN_AFTER_MS, then usable again: a
 * user who closed or lost the Microsoft window must be able to open another (#3891). What a second
 * click does is up to `@spaarke/auth`: on msal-browser 5, which cannot see a closed window, the new
 * attempt replaces the old one; on msal-browser 3/4, which report a closed window at once, the
 * window is still open, so the answer is 'busy' and the first attempt carries on. The status text says
 * which of the two applies.
 *
 * While the prompt shows, background requests may sign in silently, and at most one sign-in window per page
 * load may open by itself (`holdAutomaticPopups`): where the browser allows it, that saves the user the
 * click. If the user signs in there, the probe gets the token and the shell replaces this prompt; if not,
 * the prompt says nothing about it. Further windows would be in the way of the click, and none opens by
 * itself once the user has clicked Sign in, whatever came of that click.
 *
 * Without an auth provider (`ready` false: initialisation failed, or is still running after all this
 * time) there is nothing to sign in with, so the button reloads the page instead. It turns into Sign in
 * by itself when the provider appears.
 *
 * Fluent v9, semantic tokens only (ADR-021), so it follows light and dark themes.
 *
 * @see hooks/useAuthProbe.ts — supplies `signInDue` and `retry`
 * @see App.tsx — AppWithAuth renders this in place of the shell
 */
import * as React from "react";
import { Button, MessageBar, MessageBarBody, Spinner, Text, makeStyles, tokens } from "@fluentui/react-components";
import { getAuthProvider } from "@spaarke/auth";
import type { InteractiveSignInFailure } from "@spaarke/auth";
import { reloadPage } from "../../utils/reloadPage";

const useStyles = makeStyles({
  root: {
    display: "flex",
    flexDirection: "column",
    alignItems: "center",
    justifyContent: "center",
    gap: tokens.spacingVerticalM,
    width: "100%",
    height: "100%",
    paddingTop: tokens.spacingVerticalXXL,
    paddingBottom: tokens.spacingVerticalXXL,
    paddingLeft: tokens.spacingHorizontalXXL,
    paddingRight: tokens.spacingHorizontalXXL,
    boxSizing: "border-box",
    textAlign: "center",
    backgroundColor: tokens.colorNeutralBackground1,
    color: tokens.colorNeutralForeground1,
  },
  intro: {
    display: "flex",
    flexDirection: "column",
    alignItems: "center",
    gap: tokens.spacingVerticalM,
  },
  detail: {
    maxWidth: "420px",
    color: tokens.colorNeutralForeground2,
  },
  message: {
    maxWidth: "420px",
    textAlign: "left",
  },
});

/** The popup was blocked, closed, or failed. The hint matches the Office add-ins' sign-in message. */
export const SIGN_IN_FAILED_MESSAGE =
  "Sign-in did not complete. If a pop-up was blocked, allow pop-ups for this site and try again.";
/** The user signed in as someone other than the signed-in Dynamics user (#1656). */
export const SIGN_IN_MISMATCH_MESSAGE =
  "That account is not the one signed in to Dynamics. Sign in with the same account.";
/** The signed-in Dynamics user could not be read, so no account can be checked (#1656). */
export const SIGN_IN_UNVERIFIED_MESSAGE = "We couldn't confirm your Dynamics 365 user. Reload the page and try again.";
/** A sign-in window this prompt did not open is in the way, e.g. the one a page load may open by itself. */
export const SIGN_IN_BUSY_MESSAGE =
  "Sign-in is busy: a Microsoft sign-in window is already open. Finish signing in there, or close it and try again.";

/** How long after a click the button stays disabled: enough to stop a double click opening two windows. */
export const SIGN_IN_AGAIN_AFTER_MS = 5000;

/** Status text, first seconds of a sign-in. */
export const SIGNING_IN_STATUS = "Signing in. Complete sign-in in the Microsoft window.";
/** Shown with a Reload button when the page has no auth provider. */
export const SIGN_IN_NOT_READY_MESSAGE =
  "Spaarke could not reach the sign-in service. Check your connection, then select Reload to try again.";
/** Status text once another click is allowed and would open a new window. */
export const SIGN_IN_WAITING_STATUS =
  "Waiting for you to finish in the Microsoft window. If you closed it or cannot find it, select Sign in to open a new one.";
/** Status text while the first window is certainly still open, so another click opens none (msal-browser 3/4). */
export const SIGN_IN_WINDOW_OPEN_STATUS =
  "The Microsoft sign-in window is still open. Finish signing in there, or close it and select Sign in.";

/** The text for a failed sign-in; `unsupported` and anything unexpected read as a plain failure. */
export function signInFailureMessage(failure: InteractiveSignInFailure | undefined): string {
  switch (failure) {
    case "account_mismatch":
      return SIGN_IN_MISMATCH_MESSAGE;
    case "user_unverified":
      return SIGN_IN_UNVERIFIED_MESSAGE;
    case "busy":
      return SIGN_IN_BUSY_MESSAGE;
    default:
      return SIGN_IN_FAILED_MESSAGE;
  }
}

export interface SignInPromptProps {
  /** The auth provider exists, so a click can sign in (see the file header). */
  ready: boolean;
  /** Runs after a successful sign-in (see the file header). */
  onSignedIn: () => void;
}

export function SignInPrompt({ ready, onSignedIn }: SignInPromptProps): React.JSX.Element {
  const styles = useStyles();
  const [signingIn, setSigningIn] = React.useState(false);
  const [signedIn, setSignedIn] = React.useState(false);
  /** A sign-in is pending, but long enough that the user may start another. */
  const [canSignInAgain, setCanSignInAgain] = React.useState(false);
  const [windowStillOpen, setWindowStillOpen] = React.useState(false);
  const [error, setError] = React.useState<string | null>(null);
  const buttonRef = React.useRef<HTMLButtonElement>(null);
  const lastAttempt = React.useRef(0);
  /** Attempts that have not answered yet, by number. */
  const openAttempts = React.useRef(new Set<number>());
  const succeeded = React.useRef(false);
  const againTimer = React.useRef<ReturnType<typeof setTimeout> | undefined>(undefined);

  // The prompt replaces the whole Console: put keyboard focus on its one action.
  React.useEffect(() => {
    buttonRef.current?.focus();
    return () => clearTimeout(againTimer.current);
  }, []);

  React.useEffect(() => (ready ? getAuthProvider().holdAutomaticPopups({ allowFirst: true }) : undefined), [ready]);

  const handleSignIn = async (): Promise<void> => {
    // Call the provider FIRST: any await before it can let the click's user activation lapse.
    let pending: ReturnType<ReturnType<typeof getAuthProvider>["signInInteractive"]>;
    try {
      pending = getAuthProvider().signInInteractive();
    } catch (err) {
      console.warn("[SpaarkeAi] Sign-in could not start:", err);
      setError(SIGN_IN_FAILED_MESSAGE);
      return;
    }
    const attempt = ++lastAttempt.current;
    openAttempts.current.add(attempt);
    setSigningIn(true);
    setError(null);
    setWindowStillOpen(false);
    setCanSignInAgain(false);
    clearTimeout(againTimer.current);
    againTimer.current = setTimeout(() => {
      setWindowStillOpen(getAuthProvider().popupInProgress() === "blocking");
      setCanSignInAgain(true);
    }, SIGN_IN_AGAIN_AFTER_MS);
    let result: Awaited<typeof pending>;
    try {
      result = await pending;
    } catch (err) {
      // signInInteractive() never rejects; guard anyway so the button can never stay disabled.
      console.warn("[SpaarkeAi] Sign-in failed:", err);
      result = { ok: false, failure: "failed" };
    }
    openAttempts.current.delete(attempt);
    if (succeeded.current) return; // another attempt already signed the user in
    if (result.ok) {
      succeeded.current = true;
      clearTimeout(againTimer.current);
      setSigningIn(false);
      setSignedIn(true); // stays disabled until the caller's reload / re-probe replaces this screen
      setError(null);
      onSignedIn();
      return;
    }
    const others = [...openAttempts.current];
    if (result.failure === "busy" && others.length > 0) {
      // An earlier attempt still has its window open: that one decides, and this click opened nothing.
      setWindowStillOpen(true);
      setCanSignInAgain(true);
      return;
    }
    if (others.some(other => other > attempt)) return; // replaced: the newer attempt reports the outcome
    clearTimeout(againTimer.current);
    setSigningIn(false);
    setError(signInFailureMessage(result.failure));
  };

  const waiting = signingIn && !canSignInAgain;
  let status = "";
  if (signedIn) status = "Signed in. Loading the Console.";
  else if (waiting) status = SIGNING_IN_STATUS;
  else if (signingIn) status = windowStillOpen ? SIGN_IN_WINDOW_OPEN_STATUS : SIGN_IN_WAITING_STATUS;

  return (
    <div className={styles.root} data-testid="sign-in-prompt">
      <div className={styles.intro}>
        <Text as="h1" size={600} weight="semibold">
          Sign in to Spaarke to use the Console
        </Text>
        <Text className={styles.detail}>
          {ready
            ? "Spaarke could not sign you in automatically. Select Sign in to open the Microsoft sign-in window."
            : SIGN_IN_NOT_READY_MESSAGE}
        </Text>
      </div>
      <div role="status" aria-live="polite" className={styles.detail} data-testid="sign-in-status">
        {status}
      </div>
      {error && (
        <MessageBar intent="error" className={styles.message} role="alert">
          <MessageBarBody>{error}</MessageBarBody>
        </MessageBar>
      )}
      <Button
        ref={buttonRef}
        appearance="primary"
        size="large"
        disabledFocusable={waiting || signedIn}
        icon={waiting ? <Spinner size="tiny" /> : undefined}
        onClick={ready ? () => void handleSignIn() : reloadPage}
      >
        {!ready ? "Reload" : waiting ? "Signing in..." : "Sign in"}
      </Button>
    </div>
  );
}
