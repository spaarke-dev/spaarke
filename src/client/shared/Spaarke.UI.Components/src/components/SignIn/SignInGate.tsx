/**
 * SignInGate — signs the user in before a page mounts its content (#4113, owner decision 2026-12-30).
 *
 * Silent sign-in is the normal case: the page opens as soon as there is a token, and the user sees only the
 * "Initializing..." text these pages always showed. When an attempt gives no token, or none has answered after a
 * few seconds, the sign-in screen appears. Nothing has been typed yet, so signing in opens the page in place, without a reload.
 * "Continue without signing in" opens the page as it opened before this screen existed.
 *
 * Needed for msal-browser 5: it cannot see a closed or slow sign-in window, so a page needs a button the user can click again.
 *
 * Once open, the gate stays open: an expired session later is the page's own concern.
 */
import * as React from 'react';
import { FluentProvider } from '@fluentui/react-components';
import { ensureAuthFromRuntimeConfig, getAuthProvider } from '@spaarke/auth';
import { resolveCodePageTheme, setupCodePageThemeListener } from '../../utils/themeStorage';
import { mountWizardPage, WizardPageInitializing } from '../../utils/mountWizardPage';
import { SignInPrompt } from './SignInPrompt';
import { useAuthProbe } from './useAuthProbe';

export interface SignInGateProps {
  /** Tag for console diagnostics, e.g. "CreateMatterWizard". */
  label: string;
  /** What the user signs in to use, inside a sentence: "Reporting". Without it the screen names no page. */
  pageName?: string;
  /** Starts `@spaarke/auth`, or joins a start that is running. Default: from the environment's runtime config. */
  initialise?: () => Promise<unknown>;
  /** Runs once, before the content mounts, whether or not the user signed in. A failure is logged; the page still opens. */
  beforeOpen?: () => void | Promise<void>;
  children: React.ReactNode;
}

const initialiseFromRuntimeConfig = (): Promise<unknown> => ensureAuthFromRuntimeConfig();

/** Longer than a click lets a page open a window (about 5 s in the browsers we support). */
export const DECLINED_POPUP_HOLD_MS = 6000;

/**
 * The user goes on without signing in. The page's first requests must not wait for a sign-in window the user left, and
 * must not open one either: this click would let it through the pop-up blocker. After the hold, requests behave as on any page.
 */
function declineSignIn(ready: boolean): void {
  if (!ready) return; // no auth provider, so there is no window and nothing that could open one
  const provider = getAuthProvider();
  provider.stopWaitingForPopup();
  setTimeout(provider.holdAutomaticPopups(), DECLINED_POPUP_HOLD_MS);
}

/** Everything before the content; unmounting it ends the probe. */
function SignInWait({
  label,
  pageName,
  initialise,
  onDone,
}: Pick<SignInGateProps, 'label' | 'pageName'> & {
  initialise: () => Promise<unknown>;
  onDone: () => void;
}): React.ReactElement {
  const [theme, setTheme] = React.useState(resolveCodePageTheme);
  React.useEffect(() => setupCodePageThemeListener(() => setTheme(resolveCodePageTheme())), []);
  const { providerReady, isAuthenticated, signInDue, retry } = useAuthProbe({
    initialise,
    label,
    promptAfterFirstFailure: true,
  });

  React.useEffect(() => {
    if (isAuthenticated) onDone();
  }, [isAuthenticated, onDone]);

  const handleContinue = (): void => {
    declineSignIn(providerReady);
    onDone();
  };

  if (isAuthenticated || !signInDue) return <WizardPageInitializing theme={theme} />;
  return (
    <FluentProvider theme={theme} style={{ height: '100%' }}>
      <SignInPrompt
        ready={providerReady}
        onSignedIn={retry}
        pageName={pageName}
        onContinue={handleContinue}
        label={label}
      />
    </FluentProvider>
  );
}

export function SignInGate({
  label,
  pageName,
  initialise = initialiseFromRuntimeConfig,
  beforeOpen,
  children,
}: SignInGateProps): React.ReactElement {
  const [open, setOpen] = React.useState(false);
  const started = React.useRef(false);
  const beforeOpenRef = React.useRef(beforeOpen);
  beforeOpenRef.current = beforeOpen;

  const handleDone = React.useCallback(() => {
    if (started.current) return;
    started.current = true;
    void (async () => {
      try {
        await beforeOpenRef.current?.();
      } catch (err) {
        console.warn(`[${label}] A step before opening the page failed:`, err);
      }
      setOpen(true);
    })();
  }, [label]);

  if (open) return <>{children}</>;
  return <SignInWait label={label} pageName={pageName} initialise={initialise} onDone={handleDone} />;
}

/** `mountWizardPage` with a {@link SignInGate} around the page. */
export function mountPageWithSignIn(label: string, App: React.ComponentType, pageName?: string): void {
  mountWizardPage(label, () => (
    <SignInGate label={label} pageName={pageName}>
      <App />
    </SignInGate>
  ));
}
