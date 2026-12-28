/**
 * FormWizardHostRoot — the React host of the FormWizardHost PCF (spaarke-mda-darkmode-theme-r3 task 060, FR-20).
 *
 * 1. Claims the window: `publishInAppWizardOpener(window, isAlive)` publishes the opener ribbon scripts and VisualHost
 *    read from `window.top` (this PCF runs in the top window, spike A answer 1). When another LIVE host instance on the
 *    page already published one, this instance renders nothing: a second `InAppWizardHost` in the same bundle would
 *    replace the first one's registration (task 060 step 4). An idle instance retries on every render (each
 *    `updateView`), so it takes over when the owner's provider element has left the document or the owner crashed.
 * 2. Bootstraps `@spaarke/auth` from the runtime config (`ensureAuthFromRuntimeConfig`), silent steps only: this runs on
 *    every form load, so it must never open a sign-in popup (spaarke-sso-binding INV-10). Until it is ready, or if it fails, no host is registered, so the opener
 *    reports `not-handled` and the script opens the code page with `navigateTo`, as today.
 * 3. Mounts the shared `InAppWizardHost` (unchanged; it registers itself with the `wizardLaunchers` seam) inside a
 *    `FluentProvider` themed from the stored choice (`usePcfTheme`, T2/T4), with the user's `uiScale`.
 *
 * 4. Wraps the host in the shared `WidgetErrorBoundary` (`.claude/patterns/pcf/error-handling.md`) with an empty fallback:
 *    a render throw is logged and reported, shows nothing and does not touch the form. The boundary unmounts the host,
 *    which unregisters it and resolves its open launch; this instance then reports itself not alive, so that launch
 *    ends `not-handled` (the script opens the code page with `navigateTo`), later launches are `not-handled`, and an idle
 *    instance may take the window over.
 *
 * Renders an empty provider element until a launch: no visible UI, no layout. The wizard portals into the document.
 */
import * as React from 'react';
import { FluentProvider } from '@fluentui/react-components';
import { authenticatedFetch, ensureAuthFromRuntimeConfig, resolveRuntimeConfig } from '@spaarke/auth';
import { usePcfTheme } from '@spaarke/ui-components/dist/pcf-safe';
import { WidgetErrorBoundary } from '@spaarke/ui-components/dist/components/WidgetErrorBoundary/WidgetErrorBoundary';
import { InAppWizardHost } from '@spaarke/ui-components/dist/components/Wizard/InAppWizardHost';
import { publishInAppWizardOpener } from '@spaarke/ui-components/dist/components/WorkspaceShell/wizardLaunchers';
import { useUiScale } from '@spaarke/ui-components/dist/hooks/useUiScale';
import type { AuthenticatedFetchFn } from '@spaarke/ui-components/dist/utils/fetchTypes';

export interface IFormWizardHostRootProps {
  context: ComponentFramework.Context<unknown>;
  version: string;
}

interface IHostAuth {
  bffBaseUrl: string;
  tenantId: string;
}

/** The boundary's fallback: nothing. A crashed host must not put anything on the form. */
const renderNothing = (): null => null;

export const FormWizardHostRoot: React.FC<IFormWizardHostRootProps> = ({ context, version }) => {
  const { theme, colorSchemeClassName } = usePcfTheme(context);
  const { uiScale } = useUiScale();
  const [ownsWindow, setOwnsWindow] = React.useState(false);
  const [auth, setAuth] = React.useState<IHostAuth | null>(null);
  const [crashed, setCrashed] = React.useState(false);
  const providerRef = React.useRef<HTMLDivElement | null>(null);
  const unpublishRef = React.useRef<(() => void) | null>(null);
  // Read by the published opener (any time, from any script): alive while the provider element is in the document and
  // the host has not crashed.
  const crashedRef = React.useRef(false);
  const isAlive = React.useCallback(() => !crashedRef.current && providerRef.current?.isConnected === true, []);

  // (1) One opener per window, claimed on the first render and retried on every later render until this instance
  // owns it (a stale or crashed owner's opener is replaced by publishInAppWizardOpener). No dependency list: each
  // updateView re-renders, which is the retry.
  React.useEffect(() => {
    if (unpublishRef.current || crashedRef.current) return;
    const unpublish = publishInAppWizardOpener(window, isAlive);
    if (!unpublish) {
      console.warn('[FormWizardHost] another wizard host already serves this page; this instance stays idle.');
      return;
    }
    unpublishRef.current = unpublish;
    setOwnsWindow(true);
  });

  // Released on unmount (the control's destroy).
  React.useEffect(
    () => () => {
      unpublishRef.current?.();
      unpublishRef.current = null;
    },
    []
  );

  const onHostCrashed = React.useCallback((error: Error) => {
    console.error('[FormWizardHost] the wizard host crashed; launches fall back to navigateTo.', error);
    crashedRef.current = true; // the opener reports not-alive from here, before the boundary unmounts the host
    setCrashed(true);
  }, []);

  // (2) Auth, only for the instance that owns the window. No token is read or kept here (ADR-028).
  React.useEffect(() => {
    if (!ownsWindow) return undefined;
    let cancelled = false;
    const bootstrap = async (): Promise<void> => {
      const bffBaseUrl = await ensureAuthFromRuntimeConfig({ requireSilentOnly: true });
      const config = await resolveRuntimeConfig(); // cached by the call above
      if (!cancelled) setAuth({ bffBaseUrl, tenantId: config.tenantId ?? '' });
    };
    bootstrap().catch((err: unknown) => {
      // No host is registered: launches report not-handled and open the code page with navigateTo.
      if (!cancelled)
        console.error('[FormWizardHost] auth initialization failed; wizards keep opening in dialogs.', err);
    });
    return () => {
      cancelled = true;
    };
  }, [ownsWindow]);

  return (
    <FluentProvider
      theme={theme}
      className={colorSchemeClassName}
      data-sprk-control-version={version}
      ref={providerRef}
    >
      {ownsWindow && auth && !crashed ? (
        <WidgetErrorBoundary
          widgetType="FormWizardHost"
          surface="ModelDrivenForm"
          onError={onHostCrashed}
          fallback={renderNothing}
        >
          <InAppWizardHost
            authenticatedFetch={authenticatedFetch as unknown as AuthenticatedFetchFn}
            bffBaseUrl={auth.bffBaseUrl}
            tenantId={auth.tenantId || undefined}
            uiScale={uiScale}
          />
        </WidgetErrorBoundary>
      ) : null}
    </FluentProvider>
  );
};
