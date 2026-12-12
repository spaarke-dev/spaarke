/**
 * #3691 (ISS-066) — inside a Dataverse host the MSAL redirectUri is the redirect web resource for the bundled
 * msal-browser major version, never the org root (Dynamics navigates the root to /main.aspx and drops the response).
 * Outside Dataverse, and for an explicit page, the configured value is kept.
 */
import type { IAuthConfig } from '../src/types';

const TENANT = '11111111-2222-3333-4444-555555555555';
const ORIGIN = window.location.origin; // jsdom: http://localhost

const mockMsal = {
  initialize: jest.fn(() => Promise.resolve()),
  handleRedirectPromise: jest.fn(() => Promise.resolve(null)),
  getAllAccounts: jest.fn((): unknown[] => []),
};
let mockVersion: string | undefined;
const mockPca = jest.fn().mockImplementation(() => mockMsal);
jest.mock('@azure/msal-browser', () => ({
  get PublicClientApplication() {
    return mockPca;
  },
  get version() {
    return mockVersion;
  },
}));

const baseConfig: Required<IAuthConfig> = {
  clientId: 'client',
  authority: `https://login.microsoftonline.com/${TENANT}`,
  tenantId: TENANT,
  redirectUri: ORIGIN,
  bffApiScope: 'api://bff/user_impersonation',
  bffBaseUrl: 'https://bff.test',
  proactiveRefresh: false,
  requireXrm: false,
  requireSilentOnly: true,
  requireTenantAuthority: true,
};

type Win = typeof window & { Xrm?: unknown };
const win = window as Win;

async function redirectUriUsed(config: Required<IAuthConfig>): Promise<string> {
  let Strategy: any;
  jest.isolateModules(() => {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    Strategy = require('../src/strategies/BrowserMsalStrategy').BrowserMsalStrategy;
  });
  const strategy = new Strategy(config);
  await strategy.getMsalInstance(); // no-op; initialisation happens on first use
  await (strategy as any)._ensureInitialized();
  const msalConfig = mockPca.mock.calls[mockPca.mock.calls.length - 1][0];
  return msalConfig.auth.redirectUri;
}

describe('BrowserMsalStrategy redirect page (#3691)', () => {
  beforeEach(() => {
    mockPca.mockClear();
    delete win.Xrm;
  });
  afterAll(() => {
    delete win.Xrm;
  });

  const inDataverse = () => {
    win.Xrm = { Utility: { getGlobalContext: () => ({ getClientUrl: () => ORIGIN, userSettings: {} }) } };
  };

  it('uses the passive page for msal-browser 4.x inside Dataverse', async () => {
    inDataverse();
    mockVersion = '4.30.0';
    expect(await redirectUriUsed(baseConfig)).toBe(`${ORIGIN}/WebResources/sprk_authredirect.html`);
  });

  it('uses the bridge page for msal-browser 5.x inside Dataverse (also when the origin has a trailing slash)', async () => {
    inDataverse();
    mockVersion = '5.12.0';
    expect(await redirectUriUsed({ ...baseConfig, redirectUri: `${ORIGIN}/` })).toBe(
      `${ORIGIN}/WebResources/sprk_authbridge.html`
    );
  });

  it('keeps the configured origin outside Dataverse', async () => {
    mockVersion = '5.12.0';
    expect(await redirectUriUsed(baseConfig)).toBe(ORIGIN);
  });

  it('keeps an explicit page inside Dataverse', async () => {
    inDataverse();
    mockVersion = '4.30.0';
    const page = `${ORIGIN}/WebResources/custom_redirect.html`;
    expect(await redirectUriUsed({ ...baseConfig, redirectUri: page })).toBe(page);
  });
});
