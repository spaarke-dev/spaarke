/**
 * useAuthProbe.ts — bounded retry-with-backoff auth-ready probe.
 *
 * Extracted from `App.tsx`'s `AppWithAuth` (spaarkeai-assistant-enhancements-r2
 * Phase 0 FIX 3, 2026-08-07) so the retry logic is independently unit-testable
 * without pulling in `AppWithAuth`'s heavy dependency tree (ThreePaneShell,
 * LegalWorkspaceApp, etc.).
 *
 * Root cause this fixes: "the Assistant sometimes fails to load on the FIRST
 * mount after a hard reset (browser cache/cookies cleared); works after a
 * reload." `SpaarkeAuthProvider.getAccessToken()` never throws — on a cold MSAL
 * cache its first silent attempt (`acquireTokenSilent` -> `ssoSilent`, the
 * latter round-trips a hidden iframe to Entra) can simply take longer than
 * usual, and the provider swallows that outcome and returns an EMPTY string
 * rather than rejecting. The previous one-shot probe then permanently set
 * `isAuthenticated=false` with no retry — `useAuth()`/`isAuthenticated` is a
 * sync, non-reactive getter by design (see `@spaarke/auth`'s `useAuth.ts`), so
 * nothing re-checked it later and the shell stayed on `AuthLoadingState`
 * ("Initializing AI Chat... / Connecting to Dataverse...") until the user
 * manually reloaded the page.
 *
 * (This is a DIFFERENT gate than the notifications SignalR connection — that
 * connection is separately fire-and-forget / non-blocking, see
 * services/notificationsBootstrap.ts; the two were previously conflated
 * because both can log auth-timing warnings around the same cold-start
 * window.)
 *
 * Shared since #4113: the Console uses it through its own `hooks/useAuthProbe.ts`, other pages through `SignInGate`.
 *
 * @see SignInGate.tsx
 * @see .claude/AUDIT-FINDINGS-AUTH-SYSTEM.md §H-5 — the snapshot bug this file's
 *      sibling logic already fixed (this hook does NOT reintroduce a token
 *      snapshot — it only retries the boolean gate check).
 */
import * as React from 'react';
import { getAuthProvider } from '@spaarke/auth';

/**
 * Bounded retry delays (ms) between the 5 attempts: 10 s in all. The attempts come on top: a silent
 * sign-in that gets no answer takes about 10 s to time out, so the whole probe can run for a minute.
 */
export const AUTH_PROBE_RETRY_DELAYS_MS = [500, 1500, 3000, 5000];

/** How long after mount the probe asks for a sign-in click while its attempts continue. */
export const SIGN_IN_PROMPT_AFTER_MS = 9000;

/**
 * Resolves when the user comes back to this page (the window gets focus, or the tab is shown again), e.g. from a sign-in
 * window that took longer than the attempts did. `onListen` receives the function that stops listening.
 */
function userReturns(onListen: (stop: () => void) => void): Promise<void> {
  return new Promise(resolve => {
    const stop = (): void => {
      window.removeEventListener('focus', back);
      document.removeEventListener('visibilitychange', shown);
    };
    const back = (): void => {
      stop();
      resolve();
    };
    const shown = (): void => {
      if (document.visibilityState === 'visible') back();
    };
    window.addEventListener('focus', back);
    document.addEventListener('visibilitychange', shown);
    onListen(stop);
  });
}

/** How often to look for the auth provider while initialisation is still creating it. */
const PROVIDER_POLL_MS = 100;

function hasAuthProvider(): boolean {
  try {
    getAuthProvider();
    return true;
    // eslint-disable-next-line no-restricted-syntax -- "not initialised" is the answer this function reports, not a failure
  } catch {
    return false;
  }
}

/**
 * Resolves once the auth provider exists; rejects when initialisation fails. It exists well before
 * initialisation ends (which includes a full silent sign-in), so this looks for it instead of
 * waiting for the end. `initialise` joins a running initialisation, or starts another after a failure.
 */
async function waitForAuthProvider(initialise: () => Promise<unknown>, isCancelled: () => boolean): Promise<void> {
  if (hasAuthProvider()) return;
  const init = { ended: false };
  const initialisation = (async () => initialise())();
  const end = (): void => {
    init.ended = true;
  };
  const settled = initialisation.then(end, end);
  while (!init.ended && !isCancelled() && !hasAuthProvider()) {
    await Promise.race([settled, new Promise<void>(resolve => setTimeout(resolve, PROVIDER_POLL_MS))]);
  }
  if (init.ended) await initialisation; // rejects with the reason when it failed
}

export interface AuthProbeOptions {
  /** Starts `@spaarke/auth`, or joins a start that is running. Called only while there is no provider. */
  initialise: () => Promise<unknown>;
  /** Tag for console diagnostics. */
  label: string;
  /** Ask for a sign-in click as soon as one attempt has failed, instead of after them all. */
  promptAfterFirstFailure?: boolean;
}

/** What the probe reports; see {@link useAuthProbe}. */
export interface AuthProbeState {
  /**
   * The auth provider exists. Until then nothing that uses `@spaarke/auth` may render: the shell's
   * providers call `useAuth()`, which throws without one.
   */
  providerReady: boolean;
  /** A token was acquired: the shell can render auth-aware UI. */
  isAuthenticated: boolean;
  /**
   * Offer the user a sign-in click: there is no token after {@link SIGN_IN_PROMPT_AFTER_MS}, or every
   * attempt has failed (one, with `promptAfterFirstFailure`). The remaining attempts continue, so `isAuthenticated` can still become true.
   */
  signInDue: boolean;
  /**
   * Check again, in place, after a user-initiated sign-in cached a token: one attempt, no backoff.
   * Flips `isAuthenticated` to true when the token is there; otherwise `signInDue` goes back to true.
   */
  retry: () => void;
}

/**
 * Probes `getAuthProvider().getAccessToken()` once at mount, retrying with
 * backoff (see {@link AUTH_PROBE_RETRY_DELAYS_MS}) while it returns an empty
 * token (or throws). `isAuthenticated` becomes `true` as soon as any attempt
 * yields a non-empty token.
 *
 * `signInDue` flips to `true` when the last attempt has failed (#4110) or after
 * SIGN_IN_PROMPT_AFTER_MS, whichever is first (#4627). Silent
 * sign-in can fail for good (incognito, third-party cookies blocked, no cached
 * account), and the library's own popup fallback runs from this mount-time
 * probe, not from a click, so the browser blocks it unless pop-ups are allowed
 * for the site. The caller then shows a sign-in button (`SignInPrompt`), whose
 * click can always open a popup. The attempts go on behind the button: they
 * rescue a slow first load, one of them may open the page load's one automatic
 * popup, and one that succeeds replaces the button. A click does not wait for them (`@spaarke/auth` lets it
 * take over).
 *
 * After the last attempt a new round starts each time the user comes back to the page: a sign-in window can take
 * longer than the attempts (slow MFA), and the sign-in completed there must open the page without another click (#4113).
 *
 * UI-gating flag only — NEVER the token itself. Downstream BFF calls MUST
 * continue to acquire fresh tokens per-request via `authenticatedFetch` /
 * `useAuth()` (Spaarke Auth v2); this hook exists solely to decide when the
 * shell is ready to render auth-aware UI.
 */
export function useAuthProbe({ initialise, label, promptAfterFirstFailure = false }: AuthProbeOptions): AuthProbeState {
  // The caller may pass a new function on every render; that must not restart the probe.
  const initialiseRef = React.useRef(initialise);
  initialiseRef.current = initialise;
  const [isAuthenticated, setIsAuthenticated] = React.useState<boolean>(false);
  const [signInDue, setSignInDue] = React.useState<boolean>(false);
  const [providerReady, setProviderReady] = React.useState<boolean>(hasAuthProvider);
  // 0 = the mount probe (full backoff); each retry() starts one more run with a single attempt.
  const [run, setRun] = React.useState<number>(0);

  const retry = React.useCallback(() => {
    setSignInDue(false);
    setRun(n => n + 1);
  }, []);

  React.useEffect(() => {
    let cancelled = false;
    const isCancelled = (): boolean => cancelled;
    const delays = run === 0 ? AUTH_PROBE_RETRY_DELAYS_MS : [];
    const promptTimer = setTimeout(() => setSignInDue(true), SIGN_IN_PROMPT_AFTER_MS);

    let stopListening: () => void = () => undefined;

    /** One round of attempts; true when one gave a token. */
    const attemptAll = async (): Promise<boolean> => {
      for (let attempt = 0; attempt <= delays.length; attempt++) {
        if (isCancelled()) return false;
        try {
          // Inside the try: a provider that failed to initialise throws here, and must still end
          // in `signInDue` (the sign-in prompt) rather than an unhandled rejection and a spinner.
          await waitForAuthProvider(() => initialiseRef.current(), isCancelled);
          if (isCancelled()) return false;
          setProviderReady(true);
          const accessToken = await getAuthProvider().getAccessToken();
          if (isCancelled()) return false;
          if (accessToken) {
            clearTimeout(promptTimer);
            setSignInDue(false);
            setIsAuthenticated(true);
            return true;
          }
        } catch (err) {
          if (isCancelled()) return false;
          console.warn(`[${label}] Auth probe attempt failed:`, err);
        }
        if (promptAfterFirstFailure) setSignInDue(true);

        if (attempt < delays.length) {
          await new Promise<void>(resolve => setTimeout(resolve, delays[attempt]));
        }
      }

      return false;
    };

    const probeAuth = async (): Promise<void> => {
      while (!(await attemptAll()) && !isCancelled()) {
        console.warn(`[${label}] Auth probe exhausted all retries — no token acquired. isAuthenticated remains false.`);
        setSignInDue(true);
        await userReturns(stop => (stopListening = stop));
      }
    };

    void probeAuth();

    return () => {
      cancelled = true;
      stopListening();
      clearTimeout(promptTimer);
    };
  }, [run, label, promptAfterFirstFailure]);

  return { providerReady, isAuthenticated, signInDue, retry };
}
