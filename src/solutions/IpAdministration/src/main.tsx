/**
 * IP Administration Code Page entry point (spaarke-ip-module-r1 task 044, FR-27). Opened from the Spaarke Administration app's site map
 * (web resource `sprk_ipadministration`, no launch parameters). IP administrators rename, hide or re-suffix filing types, set the family
 * numbering pattern and scope, and renumber a family or right with the old number kept as an alias.
 *
 * Every call to the BFF goes through `authenticatedFetch` and a route under `/api/ip/admin` (ADR-028); the BFF refuses a caller without the
 * IP Administrator role (403) and the page then shows only that refusal. The page writes nothing through `Xrm.WebApi` (ADR-002): the one use
 * of it is the read-only lists in `services/ipAdminReads.ts`.
 *
 * Page scaffolding is the e-billing pages' shared one (`src/solutions/_ebilling-shared/`): the theme, the async auth bootstrap
 * (`resolveRuntimeConfig` -> `setRuntimeConfig` -> `ensureAuthInitialized`, ADR-028), a retry state when sign-in fails (fail closed), and the
 * themed surface with its error boundary.
 *
 * Web resource: sprk_ipadministration (see the build rename in package.json).
 */

import * as React from 'react';
import { getXrm, useCodePageBootstrap } from '@spaarke/ui-components';
import { CodePageMessage, CodePageSpinner, CodePageSurface } from '../../_ebilling-shared/codePageChrome';
import { mountWizardPage } from '@spaarke/ui-components/utils/mountWizardPage';
import { IpAdministrationPage } from './components/IpAdministrationPage';
import { setRuntimeConfig, getBffBaseUrl } from './config/runtimeConfig';
import { ensureAuthInitialized, authenticatedFetch } from './services/authInit';
import { createIpAdminApi } from './services/ipAdminApi';
import { createIpAdminReads, type WebApiLike } from './services/ipAdminReads';

/** `Xrm.WebApi` as the signed-in user, resolved at call time; the read method only. Undefined outside a Dataverse-hosted page. */
function hostWebApi(): WebApiLike | undefined {
  const api = getXrm()?.WebApi;
  if (!api) return undefined;
  return {
    retrieveMultipleRecords: async (entity, options) => {
      const result = await api.retrieveMultipleRecords(entity, options);
      return { entities: result.entities as Record<string, unknown>[], nextLink: result['@odata.nextLink'] };
    },
  };
}

const reads = createIpAdminReads(hostWebApi);

function Root() {
  const { theme, ready, bootstrapError, retry } = useCodePageBootstrap({
    label: 'IpAdministration',
    enabled: true,
    setRuntimeConfig,
    ensureAuthInitialized,
  });

  // Built once the runtime config is set (getBffBaseUrl throws before that).
  const api = React.useMemo(() => (ready ? createIpAdminApi(authenticatedFetch, getBffBaseUrl()) : null), [ready]);

  let body: React.ReactNode;
  if (bootstrapError) {
    body = (
      <CodePageMessage
        testId="ipadmin-auth-error"
        title="Unable to load"
        body="Sign-in could not be verified for this session. Retry, or reload the page."
        onRetry={retry}
        density="roomy"
      />
    );
  } else if (!api) {
    body = <CodePageSpinner testId="ipadmin-bootstrapping" label="Loading IP administration…" density="roomy" />;
  } else {
    body = <IpAdministrationPage api={api} reads={reads} />;
  }

  return (
    <CodePageSurface theme={theme} surfaceName="IP administration">
      {body}
    </CodePageSurface>
  );
}

mountWizardPage('IpAdministration', Root);
