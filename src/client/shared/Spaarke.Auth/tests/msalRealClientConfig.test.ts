/**
 * Proves, against the REAL installed msal-browser (whichever major the matrix leg loads), that the options the strategies
 * pass actually reach the client MSAL builds. MSAL ignores an unknown or misplaced option without a word, so a renamed
 * `system.popupBridgeTimeout` would silently bring back the 60 s popup limit (#4088), and a dropped
 * `storeAuthStateInCookie` would silently break INV-2 on msal-browser 3/4. Nothing from msal-browser is mocked here.
 *
 * Reads the client's own resolved configuration, which MSAL keeps private: `controller.config`.
 */
import { POPUP_BRIDGE_TIMEOUT_MS } from '../src/msalCompat';
import { BrowserMsalStrategy } from '../src/strategies/BrowserMsalStrategy';
import { OfficeNaaStrategy } from '../src/strategies/OfficeNaaStrategy';
import type { IAuthConfig } from '../src/types';

const { version } = jest.requireActual<{ version: string }>('@azure/msal-browser');
const V5 = Number(version.split('.')[0]) >= 5;

const TENANT = '11111111-1111-1111-1111-111111111111';
const config: Required<IAuthConfig> = {
  clientId: 'test-client-id',
  authority: `https://login.microsoftonline.com/${TENANT}`,
  tenantId: TENANT,
  redirectUri: 'http://localhost/',
  bffApiScope: 'api://bff-app-id/user_impersonation',
  bffBaseUrl: 'http://localhost/api',
  proactiveRefresh: false,
  requireXrm: false,
  requireSilentOnly: true,
  requireTenantAuthority: true,
};

interface ResolvedConfig {
  cache: { cacheLocation: string; storeAuthStateInCookie?: boolean };
  system: { popupBridgeTimeout?: number; iframeBridgeTimeout?: number };
}

const resolved = (client: unknown): ResolvedConfig =>
  (client as { controller: { config: ResolvedConfig } }).controller.config;

describe(`options reach the real msal-browser ${version} client`, () => {
  beforeEach(() => {
    // jsdom has no Web Crypto, which MSAL needs at construction.
    Object.defineProperty(window, 'crypto', {
      value: (jest.requireActual('crypto') as typeof import('crypto')).webcrypto,
      configurable: true,
    });
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
  });

  afterEach(() => {
    jest.restoreAllMocks();
    localStorage.clear();
    sessionStorage.clear();
  });

  it('BrowserMsalStrategy: popup wait on 5 only, silent wait untouched, INV-1 and INV-2 kept', async () => {
    const strategy = new BrowserMsalStrategy(config);
    // Private: initialises without starting a token request (which would need the network).
    await (strategy as unknown as { _ensureInitialized(): Promise<unknown> })._ensureInitialized();

    const actual = resolved(strategy.getMsalInstance());
    expect(actual.cache.cacheLocation).toBe('localStorage');
    if (V5) {
      expect(actual.system.popupBridgeTimeout).toBe(POPUP_BRIDGE_TIMEOUT_MS);
      expect(actual.system.iframeBridgeTimeout).toBeLessThanOrEqual(10_000);
    } else {
      expect(actual.system).not.toHaveProperty('popupBridgeTimeout');
      expect(actual.cache.storeAuthStateInCookie).toBe(true);
    }
  });

  it('OfficeNaaStrategy standard client: popup wait on 5 only', async () => {
    const strategy = new OfficeNaaStrategy(config, {
      forceFallback: true,
      fallbackRedirectUri: 'https://addin.example.com/auth-callback.html',
    });
    await strategy.acquire();

    const actual = resolved(strategy.getMsalInstance());
    if (V5) expect(actual.system.popupBridgeTimeout).toBe(POPUP_BRIDGE_TIMEOUT_MS);
    else expect(actual.system).not.toHaveProperty('popupBridgeTimeout');
  });
});
