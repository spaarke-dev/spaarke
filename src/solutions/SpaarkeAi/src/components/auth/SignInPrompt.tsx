/**
 * SignInPrompt — the Console's "Sign in to Spaarke" screen (#4110).
 *
 * Shown by `AppWithAuth` once the mount-time auth probe has exhausted its retries without a
 * token. Silent sign-in can fail for good (incognito, third-party cookies blocked, no cached
 * MSAL account, no device SSO), and the library's own popup fallback runs from that probe, not
 * from a click, so the browser blocks it. A popup may open only on a user action
 * (spaarke-sso-binding INV-10); this button is that action.
 *
 * The click handler calls `getAuthProvider().signInInteractive()` DIRECTLY, with nothing awaited
 * before it, so the click's user activation is still valid when the popup opens.
 *
 * What happens after a successful sign-in is the caller's `onSignedIn` (App.tsx): one reload, so
 * the once-per-load bootstrap in `main.tsx` starts from the signed-in state, or an in-place
 * re-probe when that reload already happened. The button stays disabled once sign-in succeeded.
 *
 * Fluent v9, semantic tokens only (ADR-021), so it follows light and dark themes.
 *
 * @see hooks/useAuthProbe.ts — supplies `exhausted` and `retry`
 * @see App.tsx — AppWithAuth renders this in place of the shell
 */
import * as React from "react";
import { Button, MessageBar, MessageBarBody, Spinner, Text, makeStyles, tokens } from "@fluentui/react-components";
import { getAuthProvider } from "@spaarke/auth";
import type { InteractiveSignInFailure } from "@spaarke/auth";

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
/** Another sign-in step was still running. */
export const SIGN_IN_BUSY_MESSAGE = "Sign-in is busy. Try again.";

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
  /** Runs after a successful sign-in (see the file header). */
  onSignedIn: () => void;
}

export function SignInPrompt({ onSignedIn }: SignInPromptProps): React.JSX.Element {
  const styles = useStyles();
  const [signingIn, setSigningIn] = React.useState(false);
  const [signedIn, setSignedIn] = React.useState(false);
  const [error, setError] = React.useState<string | null>(null);
  const buttonRef = React.useRef<HTMLButtonElement>(null);

  // The prompt replaces the whole Console: put keyboard focus on its one action.
  React.useEffect(() => {
    buttonRef.current?.focus();
  }, []);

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
    setSigningIn(true);
    setError(null);
    let result: Awaited<typeof pending>;
    try {
      result = await pending;
    } catch (err) {
      // signInInteractive() never rejects; guard anyway so the button can never stay disabled.
      console.warn("[SpaarkeAi] Sign-in failed:", err);
      result = { ok: false, failure: "failed" };
    }
    setSigningIn(false);
    if (result.ok) {
      setSignedIn(true); // stays disabled until the caller's reload / re-probe replaces this screen
      onSignedIn();
      return;
    }
    setError(signInFailureMessage(result.failure));
  };

  return (
    <div className={styles.root} data-testid="sign-in-prompt">
      <div className={styles.intro}>
        <Text as="h1" size={600} weight="semibold">
          Sign in to Spaarke to use the Console
        </Text>
        <Text className={styles.detail}>
          Spaarke could not sign you in automatically. Select Sign in to open the Microsoft sign-in window.
        </Text>
      </div>
      <div role="status" aria-live="polite" className={styles.detail} data-testid="sign-in-status">
        {signingIn
          ? "Signing in. Complete sign-in in the Microsoft window."
          : signedIn
            ? "Signed in. Loading the Console."
            : ""}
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
        disabledFocusable={signingIn || signedIn}
        icon={signingIn ? <Spinner size="tiny" /> : undefined}
        onClick={() => void handleSignIn()}
      >
        {signingIn ? "Signing in..." : "Sign in"}
      </Button>
    </div>
  );
}
