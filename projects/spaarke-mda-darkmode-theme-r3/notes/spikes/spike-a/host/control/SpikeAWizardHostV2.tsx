/**
 * Spike A (task 003) — V2 size-baseline variant. THROWAWAY, built only to measure bundle size (Q3).
 *
 * Imports `CreateEventWizard` alone (it renders WizardShell inside SprkModal when `embedded={false}`,
 * so SprkModal comes in through it) plus the same Xrm adapters InAppWizardHost builds for the event
 * branch — instead of InAppWizardHost, which imports every in-app wizard. It does NOT use
 * registerInAppWizardHost/wizardLaunchers; it keeps its own one-wizard opener. To build it, point
 * index.ts at this file (see ../README.md).
 */

import * as React from 'react';
import { FluentProvider, Text, teamsHighContrastTheme, tokens, type Theme } from '@fluentui/react-components';
import { authenticatedFetch } from '@spaarke/auth';
import { CreateEventWizard } from '@spaarke/ui-components/dist/components/CreateEventWizard/CreateEventWizard';
import { createXrmDataService } from '@spaarke/ui-components/dist/utils/adapters/xrmDataServiceAdapter';
import { createXrmNavigationService } from '@spaarke/ui-components/dist/utils/adapters/xrmNavigationServiceAdapter';
import { createXrmEmailComposeHandlers } from '@spaarke/ui-components/dist/components/EmailComposer/createXrmEmailComposeHandlers';
import { EntityCreationService } from '@spaarke/ui-components/dist/services/EntityCreationService';
import { getXrm } from '@spaarke/ui-components/dist/utils/xrmContext';
import { cleanGuid } from '@spaarke/ui-components/dist/utils/guid';
import { resolveThemeWithUserPreference, setupThemeListener } from '@spaarke/ui-components/dist/utils/themeStorage';
import { useUiScale } from '@spaarke/ui-components/dist/hooks/useUiScale';
import type { AuthenticatedFetchFn } from '@spaarke/ui-components/dist/utils/fetchTypes';
import { initializeAuth } from './authInit';
import {
  getApiBaseUrl,
  resolveSignInIdentity,
} from '../../../../../../../src/client/pcf/shared/utils/environmentVariables';

export const SPIKE_VARIANT = 'V2 (CreateEventWizard only)';
export const SPIKE_VERSION = '0.0.1';

const EVENT_WIZARD = 'sprk_createeventwizard';

/** Set by the mounted V2 host; null until auth is ready. */
let openEvent: (() => Promise<void>) | null = null;

export function spikeOpen(name: string, _data: string): false | Promise<void> {
  if (name !== EVENT_WIZARD || openEvent === null) {
    console.info(`[SpikeA] V2 host cannot open "${name}" in-app`);
    return false;
  }
  return openEvent();
}

async function resolveSpeContainerId(): Promise<string> {
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const xrm: any = getXrm(['webApi', 'utility']);
  if (!xrm?.WebApi?.retrieveRecord) throw new Error('Xrm.WebApi not available');
  const userId = cleanGuid(xrm.Utility.getGlobalContext().userSettings.userId);
  return (await EntityCreationService.resolveUserBuDefaults(xrm.WebApi, userId)).containerId ?? '';
}

function resolveTheme(context?: unknown): Theme {
  try {
    if (window.matchMedia?.('(forced-colors: active)').matches) return teamsHighContrastTheme;
  } catch {
    // matchMedia unavailable
  }
  return resolveThemeWithUserPreference(context);
}

export interface ISpikeAWizardHostProps {
  context: ComponentFramework.Context<unknown>;
}

export const SpikeAWizardHostRoot: React.FC<ISpikeAWizardHostProps> = ({ context }) => {
  const [theme, setTheme] = React.useState<Theme>(() => resolveTheme(context));
  const { uiScale } = useUiScale();
  const [auth, setAuth] = React.useState<{ bffBaseUrl: string; tenantId: string } | null>(null);
  const [open, setOpen] = React.useState<{ settle: () => void } | null>(null);

  React.useEffect(() => setupThemeListener(() => setTheme(resolveTheme(context)), context), [context]);

  React.useEffect(() => {
    let cancelled = false;
    const webApi = context.webAPI;
    const dataverseUrl =
      typeof Xrm !== 'undefined' && Xrm.Utility?.getGlobalContext
        ? Xrm.Utility.getGlobalContext().getClientUrl()
        : window.location.origin;
    const doAuth = async (): Promise<void> => {
      const bffBaseUrl = await getApiBaseUrl(webApi);
      const { tenantId, clientAppId, bffAppId } = await resolveSignInIdentity(webApi, {});
      await initializeAuth(tenantId, clientAppId, bffAppId, bffBaseUrl, dataverseUrl);
      if (!cancelled) setAuth({ bffBaseUrl, tenantId });
    };
    doAuth().catch(err => console.error('[SpikeA] auth initialization failed:', err));
    return () => {
      cancelled = true;
    };
  }, []);

  React.useEffect(() => {
    if (!auth) return undefined;
    openEvent = () => new Promise<void>(resolve => setOpen({ settle: resolve }));
    return () => {
      openEvent = null;
    };
  }, [auth]);

  const fetchFn = authenticatedFetch as unknown as AuthenticatedFetchFn;
  const dataService = React.useMemo(() => createXrmDataService(), []);
  const navigationService = React.useMemo(() => createXrmNavigationService(), []);
  const emailComposeHandlers = React.useMemo(
    () => createXrmEmailComposeHandlers({ authenticatedFetch: fetchFn, bffBaseUrl: auth?.bffBaseUrl || undefined }),
    [fetchFn, auth]
  );
  const close = React.useCallback(() => {
    open?.settle();
    setOpen(null);
  }, [open]);

  return (
    <FluentProvider theme={theme} style={{ width: '100%' }}>
      <Text size={100} style={{ color: tokens.colorNeutralForeground3 }}>
        {`Spike A host v${SPIKE_VERSION} • ${SPIKE_VARIANT} • ${auth ? 'ready' : 'auth pending'}`}
      </Text>
      {auth && open ? (
        <CreateEventWizard
          open
          embedded={false}
          uiScale={uiScale}
          onClose={close}
          dataService={dataService}
          navigationService={navigationService}
          emailComposeHandlers={emailComposeHandlers}
          authenticatedFetch={fetchFn as unknown as typeof fetch}
          bffBaseUrl={auth.bffBaseUrl}
          tenantId={auth.tenantId || undefined}
          resolveSpeContainerId={resolveSpeContainerId}
        />
      ) : null}
    </FluentProvider>
  );
};
