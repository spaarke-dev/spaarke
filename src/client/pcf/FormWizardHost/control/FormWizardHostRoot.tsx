/**
 * FormWizardHostRoot — the React host of the FormWizardHost PCF (spaarke-mda-darkmode-theme-r3 task 060, FR-20).
 *
 * 1. Claims the window: `publishInAppWizardOpener(window)` publishes the opener ribbon scripts and VisualHost read from
 *    `window.top` (this PCF runs in the top window, spike A answer 1). When another host instance on the page already
 *    published one, this instance renders nothing: a second `InAppWizardHost` in the same bundle would replace the
 *    first one's registration (task 060 step 4).
 * 2. Bootstraps `@spaarke/auth` exactly as the wizard code pages do (`ensureAuthFromRuntimeConfig`, the runtime-config
 *    bootstrap of `useWizardPageBootstrap`). Until it is ready, or if it fails, no host is registered, so the opener
 *    reports `not-handled` and the script opens the code page with `navigateTo`, as today.
 * 3. Mounts the shared `InAppWizardHost` (unchanged; it registers itself with the `wizardLaunchers` seam) inside a
 *    `FluentProvider` themed from the stored choice (`usePcfTheme`, T2/T4), with the user's `uiScale`.
 *
 * Renders an empty provider element until a launch: no visible UI, no layout. The wizard portals into the document.
 */
import * as React from 'react';
import { FluentProvider } from '@fluentui/react-components';
import { authenticatedFetch, ensureAuthFromRuntimeConfig, resolveRuntimeConfig } from '@spaarke/auth';
import { usePcfTheme } from '@spaarke/ui-components/dist/pcf-safe';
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

export const FormWizardHostRoot: React.FC<IFormWizardHostRootProps> = ({ context, version }) => {
  const { theme, isDark } = usePcfTheme(context);
  const { uiScale } = useUiScale();
  const [ownsWindow, setOwnsWindow] = React.useState(false);
  const [auth, setAuth] = React.useState<IHostAuth | null>(null);

  // (1) One opener per window; released on unmount (the control's destroy).
  React.useEffect(() => {
    const unpublish = publishInAppWizardOpener(window);
    if (!unpublish) {
      console.warn('[FormWizardHost] another wizard host already serves this page; this instance stays idle.');
      return undefined;
    }
    setOwnsWindow(true);
    return () => {
      unpublish();
      setOwnsWindow(false);
    };
  }, []);

  // (2) Auth, only for the instance that owns the window. No token is read or kept here (ADR-028).
  React.useEffect(() => {
    if (!ownsWindow) return undefined;
    let cancelled = false;
    const bootstrap = async (): Promise<void> => {
      const bffBaseUrl = await ensureAuthFromRuntimeConfig();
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
      style={{ colorScheme: isDark ? 'dark' : 'light' }}
      data-sprk-control-version={version}
    >
      {ownsWindow && auth ? (
        <InAppWizardHost
          authenticatedFetch={authenticatedFetch as unknown as AuthenticatedFetchFn}
          bffBaseUrl={auth.bffBaseUrl}
          tenantId={auth.tenantId || undefined}
          uiScale={uiScale}
        />
      ) : null}
    </FluentProvider>
  );
};
