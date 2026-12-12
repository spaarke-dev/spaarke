/**
 * Spike A (spaarke-mda-darkmode-theme-r3 task 003) — V1 host. THROWAWAY, not shipped.
 *
 * Mounts the shared `InAppWizardHost` inside a `FluentProvider` themed the way PCFs resolve the
 * Spaarke theme (copied from src/client/pcf/MatterHeader/control/MatterHeaderHost.tsx). Mounting
 * `InAppWizardHost` registers it with `registerInAppWizardHost` exactly as the Console does
 * (src/solutions/SpaarkeAi/src/components/shell/ThreePaneShell.tsx mounts the same component;
 * the registration is inside InAppWizardHost's effect).
 *
 * `spikeOpen(name, data)` is the opener handed to the ribbon script through the `sprkOpenerReady`
 * custom event (index.ts). It returns `false` when this host cannot open `name` right now (not
 * mounted yet, auth pending, unsupported name), so the ribbon script falls back to `navigateTo`;
 * otherwise it returns the promise that settles when the in-app wizard closes.
 *
 * Shared library only through `dist/` deep paths (ADR-012, src/client/pcf/CLAUDE.md).
 * Auth only through @spaarke/auth (ADR-028; authInit.ts copied from SemanticSearchControl).
 */

import * as React from 'react';
import { FluentProvider, Text, teamsHighContrastTheme, tokens, type Theme } from '@fluentui/react-components';
import { authenticatedFetch } from '@spaarke/auth';
import { InAppWizardHost } from '@spaarke/ui-components/dist/components/Wizard/InAppWizardHost';
import {
  canOpenInApp,
  navigateToWebResourceSurfaceAsync,
  type NavigateToOutcome,
} from '@spaarke/ui-components/dist/components/WorkspaceShell/wizardLaunchers';
import { resolveThemeWithUserPreference, setupThemeListener } from '@spaarke/ui-components/dist/utils/themeStorage';
import { useUiScale } from '@spaarke/ui-components/dist/hooks/useUiScale';
import type { AuthenticatedFetchFn } from '@spaarke/ui-components/dist/utils/fetchTypes';
import { initializeAuth } from './authInit';
import {
  getApiBaseUrl,
  resolveSignInIdentity,
} from '../../../../../../../src/client/pcf/shared/utils/environmentVariables';

export const SPIKE_VARIANT = 'V1 (InAppWizardHost)';
export const SPIKE_VERSION = '0.0.1';

/** The opener the ribbon script receives. `false` → host cannot open it; use navigateTo. */
export function spikeOpen(name: string, data: string): false | Promise<NavigateToOutcome> {
  if (!canOpenInApp(name)) {
    console.info(`[SpikeA] host cannot open "${name}" in-app (not registered or unsupported)`);
    return false;
  }
  console.info(`[SpikeA] opening "${name}" in the in-app host`);
  // With a registered host this never reaches navigateTo (tryOpenInApp wins inside the launcher).
  return navigateToWebResourceSurfaceAsync({ webresourceName: name, data });
}

function isHighContrast(): boolean {
  if (typeof window === 'undefined' || !window.matchMedia) return false;
  try {
    if (window.matchMedia('(forced-colors: active)').matches) return true;
  } catch {
    // matchMedia unavailable
  }
  return false;
}

function resolveTheme(context?: unknown): Theme {
  if (isHighContrast()) return teamsHighContrastTheme;
  return resolveThemeWithUserPreference(context);
}

interface IAuthState {
  bffBaseUrl: string;
  tenantId: string;
}

export interface ISpikeAWizardHostProps {
  context: ComponentFramework.Context<unknown>;
}

export const SpikeAWizardHostRoot: React.FC<ISpikeAWizardHostProps> = ({ context }) => {
  const [theme, setTheme] = React.useState<Theme>(() => resolveTheme(context));
  const { uiScale } = useUiScale();
  const [auth, setAuth] = React.useState<IAuthState | null>(null);
  const [authError, setAuthError] = React.useState(false);

  // Theme: same resolution + listener as MatterHeaderHost.
  React.useEffect(() => {
    const cleanup = setupThemeListener(() => setTheme(resolveTheme(context)), context);
    return cleanup;
  }, [context]);

  // Auth: same bootstrap as SemanticSearchControl (env vars first; BFF base URL host only).
  React.useEffect(() => {
    let cancelled = false;
    const webApi = context.webAPI;
    let dataverseUrl: string;
    try {
      dataverseUrl =
        typeof Xrm !== 'undefined' && Xrm.Utility?.getGlobalContext
          ? Xrm.Utility.getGlobalContext().getClientUrl()
          : window.location.origin;
    } catch {
      dataverseUrl = window.location.origin;
    }
    const doAuth = async (): Promise<void> => {
      const bffBaseUrl = await getApiBaseUrl(webApi);
      const { tenantId, clientAppId, bffAppId } = await resolveSignInIdentity(webApi, {});
      await initializeAuth(tenantId, clientAppId, bffAppId, bffBaseUrl, dataverseUrl);
      if (!cancelled) setAuth({ bffBaseUrl, tenantId });
    };
    doAuth().catch(err => {
      if (!cancelled) {
        console.error('[SpikeA] auth initialization failed:', err);
        setAuthError(true);
      }
    });
    return () => {
      cancelled = true;
    };
  }, []);

  return (
    <FluentProvider theme={theme} style={{ width: '100%' }}>
      <Text size={100} style={{ color: tokens.colorNeutralForeground3 }}>
        {`Spike A host v${SPIKE_VERSION} • ${SPIKE_VARIANT} • ${auth ? 'ready' : authError ? 'auth failed' : 'auth pending'}`}
      </Text>
      {auth ? (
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
