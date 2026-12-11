/**
 * Authentication initialization for the RecordSection PCF Refresh action.
 *
 * Copied from `SemanticSearchControl/authInit.ts` (the canonical PCF shape):
 * @spaarke/auth owns MSAL, the token cache and the bearer header (ADR-028).
 * This control never holds or passes a token.
 *
 * LAZY by design (ebilling-r1 task 200): nothing here runs at load. A
 * RecordSection without `refreshApiPath` never initialises auth, and one with
 * it initialises on the FIRST refresh only. Every value is resolved at
 * runtime: the BFF host from the `sprk_BffApiBaseUrl` environment variable
 * (host only), the sign-in identity from the environment variables.
 */

import { initAuth, isValidTenant } from '@spaarke/auth';
import type { IAuthConfig } from '@spaarke/auth';
import { getApiBaseUrl, resolveSignInIdentity } from '../../shared/utils/environmentVariables';
import { getXrm } from '@spaarke/ui-components/dist/utils/xrmContext';

/**
 * Initialize @spaarke/auth with PCF-specific configuration.
 *
 * @param tenantId Azure AD tenant ID (from the Dataverse environment variable)
 * @param clientAppId PCF Client Application ID for MSAL authentication
 * @param bffAppId BFF Application ID (for scope construction)
 * @param bffApiUrl BFF API base URL, host only
 * @param dataverseUrl Dataverse org URL for the redirect URI
 */
export async function initializeAuth(
  tenantId: string,
  clientAppId: string,
  bffAppId: string,
  bffApiUrl: string,
  dataverseUrl: string
): Promise<void> {
  const config: IAuthConfig = {
    clientId: clientAppId,
    ...(isValidTenant(tenantId) ? { tenantId: tenantId.trim() } : {}),
    // Static redirect URI matching the Azure AD app registration.
    redirectUri: dataverseUrl,
    bffApiScope: `api://${bffAppId}/user_impersonation`,
    bffBaseUrl: bffApiUrl,
    proactiveRefresh: true,
  };

  await initAuth(config);
}

let pending: Promise<void> | null = null;

/**
 * Initialise auth once per page session. A failed attempt is forgotten, so the
 * next Refresh click tries again instead of failing forever.
 */
export function ensureSectionAuth(webApi: ComponentFramework.WebApi): Promise<void> {
  if (!pending) {
    pending = (async () => {
      let dataverseUrl: string;
      try {
        const xrm = getXrm('clientUrl');
        dataverseUrl =
          typeof xrm?.Utility?.getGlobalContext === 'function'
            ? xrm.Utility.getGlobalContext().getClientUrl()
            : window.location.origin;
      } catch {
        dataverseUrl = window.location.origin;
      }
      const apiBaseUrl = await getApiBaseUrl(webApi);
      const { tenantId, clientAppId, bffAppId } = await resolveSignInIdentity(webApi);
      await initializeAuth(tenantId, clientAppId, bffAppId, apiBaseUrl, dataverseUrl);
    })().catch(err => {
      pending = null;
      throw err;
    });
  }
  return pending;
}

/** Test seam: forget the cached initialisation. */
export function resetSectionAuthForTests(): void {
  pending = null;
}
