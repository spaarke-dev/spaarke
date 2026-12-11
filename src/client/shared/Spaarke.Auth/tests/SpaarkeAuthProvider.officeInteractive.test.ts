/**
 * #4110 — `signInInteractive()` on a REAL OfficeNaaStrategy (MSAL and the Office global mocked).
 *
 * OfficeNaaStrategy has its own `acquireInteractive()` with different semantics from
 * BrowserMsalStrategy's: it asks silently first (`forceRefresh`) and opens the popup only when
 * that gives no token. The provider must reach it, cache its token, and report a failure as
 * `failed` (the strategy returns a plain TokenResult).
 */
import type { IAuthConfig } from '../src/types';

const TENANT = '22222222-2222-2222-2222-222222222222';

function jwt(): string {
  const enc = (o: unknown) => Buffer.from(JSON.stringify(o)).toString('base64');
  return `${enc({ alg: 'none' })}.${enc({ exp: Math.floor(Date.now() / 1000) + 3600 })}.sig`;
}
const account = {
  homeAccountId: 'h',
  tenantId: TENANT,
  username: 'user@spaarke',
  localAccountId: 'l',
  environment: 'e',
};

function makeInstance() {
  return {
    initialize: jest.fn(() => Promise.resolve()),
    handleRedirectPromise: jest.fn(() => Promise.resolve(null)),
    getAllAccounts: jest.fn((): unknown[] => []),
    acquireTokenSilent: jest.fn(),
    acquireTokenPopup: jest.fn(),
    clearCache: jest.fn(() => Promise.resolve()),
    logoutPopup: jest.fn(() => Promise.resolve()),
  };
}
let pcaInstance = makeInstance();
jest.mock('@azure/msal-browser', () => ({
  createNestablePublicClientApplication: jest.fn(),
  PublicClientApplication: function () {
    return pcaInstance;
  },
}));

import { OfficeNaaStrategy } from '../src/strategies/OfficeNaaStrategy';
import { SpaarkeAuthProvider } from '../src/SpaarkeAuthProvider';

const config = {
  clientId: 'test-client-id',
  authority: `https://login.microsoftonline.com/${TENANT}`,
  tenantId: TENANT,
  redirectUri: 'http://localhost/',
  bffApiScope: 'api://bff-app-id/user_impersonation',
  bffBaseUrl: 'http://localhost/api',
  proactiveRefresh: false,
  requireXrm: false,
  requireSilentOnly: true, // the add-ins' setting: acquire() never prompts, the Sign in click does
  requireTenantAuthority: false,
} as Required<IAuthConfig>;

function installWordOnTheWeb(): void {
  (globalThis as unknown as { Office: unknown }).Office = {
    onReady: (cb: () => void) => cb(),
    PlatformType: { PC: 'PC', Mac: 'Mac', OfficeOnline: 'OfficeOnline' },
    HostType: { Outlook: 'Outlook', Word: 'Word' },
    context: {
      host: 'Word',
      diagnostics: { platform: 'OfficeOnline', version: '16.0.19328.20000', host: 'Word' },
      requirements: { isSetSupported: () => false },
    },
  };
}

describe('SpaarkeAuthProvider.signInInteractive over a real OfficeNaaStrategy (#4110)', () => {
  let saved: Pick<Console, 'warn' | 'info' | 'error'>;

  beforeEach(() => {
    pcaInstance = makeInstance();
    installWordOnTheWeb();
    saved = { warn: console.warn, info: console.info, error: console.error };
    console.warn = jest.fn();
    console.info = jest.fn();
    console.error = jest.fn();
  });

  afterEach(() => {
    Object.assign(console, saved);
    delete (globalThis as unknown as { Office?: unknown }).Office;
    sessionStorage.clear();
  });

  function provider(): SpaarkeAuthProvider {
    return new SpaarkeAuthProvider(
      config,
      new OfficeNaaStrategy(config, { fallbackRedirectUri: 'https://a.example/cb.html' })
    );
  }

  it('the silent acquire gets no token, the click reaches the strategy popup, and the token is cached', async () => {
    const p = provider();
    expect(await p.getAccessToken()).toBe(''); // silent only: nothing cached, no popup
    expect(pcaInstance.acquireTokenPopup).not.toHaveBeenCalled();
    const token = jwt();
    pcaInstance.acquireTokenPopup.mockResolvedValue({ accessToken: token, expiresOn: null, account });

    expect(await p.signInInteractive()).toEqual({ ok: true });

    expect(pcaInstance.acquireTokenPopup).toHaveBeenCalledTimes(1);
    expect(p.isAuthenticated()).toBe(true);
    expect(await p.getAccessToken()).toBe(token);
  });

  it("reports 'failed' when the strategy returns no token (popup closed)", async () => {
    pcaInstance.acquireTokenPopup.mockRejectedValue(new Error('user_cancelled'));

    expect(await provider().signInInteractive()).toEqual({ ok: false, failure: 'failed' });
  });
});
