/**
 * ensureAuthFromRuntimeConfig({ requireSilentOnly: true }) through the real initAuth, provider, cache and
 * BrowserMsalStrategy: no interactive MSAL call on the bootstrap, on a later token request or on the 401 retries of
 * authenticatedFetch (spaarke-sso-binding INV-10). A caller without the option keeps the popup as its last step.
 *
 * MSAL, the runtime config and fetch are mocked.
 */
import type { IRuntimeConfig } from '../src/resolveRuntimeConfig';

const TENANT = '11111111-2222-3333-4444-555555555555';
const EXP = Math.floor(Date.now() / 1000) + 3600;
const enc = (o: unknown) => Buffer.from(JSON.stringify(o)).toString('base64url');
const TOKEN = `${enc({ alg: 'none' })}.${enc({ tid: TENANT, exp: EXP, oid: 'a' })}.sig`;
const signedIn = () => ({ accessToken: TOKEN, account: null, expiresOn: new Date(Date.now() + 3600_000) });

const mockMsal = {
  initialize: jest.fn(() => Promise.resolve()),
  handleRedirectPromise: jest.fn(() => Promise.resolve(null)),
  getAllAccounts: jest.fn((): unknown[] => []),
  acquireTokenSilent: jest.fn(),
  ssoSilent: jest.fn(),
  acquireTokenPopup: jest.fn(),
  acquireTokenRedirect: jest.fn(),
  loginPopup: jest.fn(),
  loginRedirect: jest.fn(),
  clearCache: jest.fn(() => Promise.resolve()),
};
jest.mock('@azure/msal-browser', () => ({ PublicClientApplication: jest.fn().mockImplementation(() => mockMsal) }));

const mockRuntimeConfig: IRuntimeConfig = {
  bffBaseUrl: 'https://bff.test',
  bffOAuthScope: 'api://bff-app/user_impersonation',
  msalClientId: 'client-id',
  tenantId: TENANT,
};
jest.mock('../src/resolveRuntimeConfig', () => ({
  ...jest.requireActual('../src/resolveRuntimeConfig'),
  resolveRuntimeConfig: () => Promise.resolve(mockRuntimeConfig),
}));

function load(): typeof import('../src/index') {
  let barrel!: typeof import('../src/index');
  jest.isolateModules(() => {
    barrel = require('../src/index') as typeof import('../src/index');
  });
  return barrel;
}

let loaded: typeof import('../src/index') | null = null;

function expectNoInteractiveCall(): void {
  for (const call of ['acquireTokenPopup', 'acquireTokenRedirect', 'loginPopup', 'loginRedirect'] as const) {
    expect(mockMsal[call]).not.toHaveBeenCalled();
  }
}

beforeEach(() => {
  Object.values(mockMsal).forEach(fn => (fn as jest.Mock).mockClear());
  mockMsal.ssoSilent.mockReset();
  mockMsal.acquireTokenPopup.mockReset();
  sessionStorage.clear();
  for (const level of ['info', 'warn', 'error'] as const) jest.spyOn(console, level).mockImplementation(() => {});
  loaded = load();
});

afterEach(() => {
  try {
    loaded?.getAuthProvider().dispose(); // stops the proactive-refresh interval
  } catch {
    // no provider was created
  }
  jest.restoreAllMocks();
});

describe('ensureAuthFromRuntimeConfig with requireSilentOnly, end to end', () => {
  it('rejects without any interactive call when there is no session', async () => {
    mockMsal.ssoSilent.mockRejectedValue(new Error('no session'));

    await expect(loaded!.ensureAuthFromRuntimeConfig({ requireSilentOnly: true })).rejects.toMatchObject({
      code: 'silent_sign_in_failed',
    });

    expect(mockMsal.ssoSilent).toHaveBeenCalled();
    expectNoInteractiveCall();
  });

  it('stays silent when the session is lost later: a 401 and its retry end in an error, not a popup', async () => {
    mockMsal.ssoSilent.mockResolvedValueOnce(signedIn());
    await loaded!.ensureAuthFromRuntimeConfig({ requireSilentOnly: true });
    mockMsal.ssoSilent.mockRejectedValue(new Error('session ended'));
    (global as unknown as { fetch: unknown }).fetch = jest.fn().mockResolvedValue({ ok: false, status: 401 });

    await expect(loaded!.authenticatedFetch('/api/x')).rejects.toMatchObject({ code: 'no_token' });

    expectNoInteractiveCall();
  });

  it('a caller without the option still ends in the popup, as before', async () => {
    mockMsal.ssoSilent.mockRejectedValue(new Error('no session'));
    mockMsal.acquireTokenPopup.mockResolvedValue(signedIn());

    await expect(loaded!.ensureAuthFromRuntimeConfig()).resolves.toBe('https://bff.test');

    expect(mockMsal.acquireTokenPopup).toHaveBeenCalledTimes(1);
  });
});
