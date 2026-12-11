/**
 * SignInPrompt — the Console's "Sign in to Spaarke" screen (#4110).
 *
 * Shown by `AppWithAuth` once the mount-time auth probe has exhausted its retries without a
 * token. Silent sign-in can fail for good (incognito, third-party cookies blocked, no cached
 * MSAL account, no device SSO), and the library's own popup fallback runs from that probe, not
 * from a click, so the browser blocks it. A popup may open only on an explicit user action
 * (ADR-028 INV-5); this button is that action.
 *
 * The click handler calls `getAuthProvider().signInInteractive()` DIRECTLY, with nothing awaited
 * before it, so the click's user activation is still valid when the popup opens.
 *
 * After a successful sign-in the page is reloaded (`onSignedIn`, which the Console sets to `reloadPage`).
 * The token is already cached, but `main.tsx` ran its once-per-load bootstrap — the notifications
 * connection, the Ontology admin gate — before there was a token, and nothing re-runs them. The
 * reload makes every part of the Console start from the signed-in state; silent acquisition then
 * finds the account MSAL just cached.
 *
 * Fluent v9, semantic tokens only (ADR-021), so it follows light and dark themes.
 *
 * @see hooks/useAuthProbe.ts — supplies `exhausted`
 * @see App.tsx — AppWithAuth renders this in place of the shell
 */
import * as React from "react";
import { Button, MessageBar, MessageBarBody, Spinner, Text, makeStyles, tokens } from "@fluentui/react-components";
import { getAuthProvider } from "@spaarke/auth";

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
  detail: {
    maxWidth: "420px",
    color: tokens.colorNeutralForeground2,
  },
  message: {
    maxWidth: "420px",
    textAlign: "left",
  },
});

/** Shown when the popup was blocked, closed, or failed. */
export const SIGN_IN_FAILED_MESSAGE = "Sign-in did not complete. Try again.";
/** Shown when the user signed in as someone other than the signed-in Dynamics user (#1656). */
export const SIGN_IN_MISMATCH_MESSAGE = "That account is not the one signed in to Dynamics. Sign in with the same account.";

export interface SignInPromptProps {
  /** Runs after a successful sign-in; the Console passes `reloadPage` (see the file header). */
  onSignedIn: () => void;
}

export function SignInPrompt({ onSignedIn }: SignInPromptProps): React.JSX.Element {
  const styles = useStyles();
  const [signingIn, setSigningIn] = React.useState(false);
  const [error, setError] = React.useState<string | null>(null);

  const handleSignIn = async (): Promise<void> => {
    // Call the provider FIRST: any await before it can let the click's user activation lapse.
    let pending: Promise<boolean>;
    let provider: ReturnType<typeof getAuthProvider>;
    try {
      provider = getAuthProvider();
      pending = provider.signInInteractive();
    } catch (err) {
      console.warn("[SpaarkeAi] Sign-in could not start:", err);
      setError(SIGN_IN_FAILED_MESSAGE);
      return;
    }
    setSigningIn(true);
    setError(null);
    let signedIn = false;
    try {
      signedIn = await pending;
    } catch (err) {
      // signInInteractive() never rejects; guard anyway so the button can never stay disabled.
      console.warn("[SpaarkeAi] Sign-in failed:", err);
    }
    setSigningIn(false);
    if (signedIn) {
      onSignedIn();
      return;
    }
    setError(provider.getLastSignInFailure() === "account_mismatch" ? SIGN_IN_MISMATCH_MESSAGE : SIGN_IN_FAILED_MESSAGE);
  };

  return (
    <div className={styles.root} data-testid="sign-in-prompt">
      <Text as="h1" size={600} weight="semibold">
        Sign in to Spaarke to use the Console
      </Text>
      <Text className={styles.detail}>
        Spaarke could not sign you in automatically. Select Sign in to open the Microsoft sign-in window.
      </Text>
      {error && (
        <MessageBar intent="error" className={styles.message} role="alert">
          <MessageBarBody>{error}</MessageBarBody>
        </MessageBar>
      )}
      <Button
        appearance="primary"
        size="large"
        disabled={signingIn}
        icon={signingIn ? <Spinner size="tiny" /> : undefined}
        onClick={() => void handleSignIn()}
      >
        {signingIn ? "Signing in..." : "Sign in"}
      </Button>
    </div>
  );
}
