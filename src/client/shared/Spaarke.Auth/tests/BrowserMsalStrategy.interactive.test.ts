/**
 * #4110 — BrowserMsalStrategy.acquireInteractive(): the user-initiated sign-in (a popup opened
 * from a click). Same MSAL instance, scope, account choice, loginHint rule and #1656 account
 * check as acquire(); skips the silent steps; ignores requireSilentOnly.
 *
 * MSAL, Xrm and fetch are mocked.
 */
import type { IAuthConfig } from '../src/types';

const TENANT = '11111111-2222-3333-4444-555555555555';
const ORG = 'https://org.crm.dynamics.test';
const SYSTEMUSER_ID = '5c6b1d2e-0000-0000-0000-000000000001';
const OID_A = 'a0000000-0000-0000-0000-00000000000a';
const OID_B = 'b0000000-0000-0000-0000-00000000000b';
const EXP = Math.floor(Date.now() / 1000) + 3600;

const enc = (o: unknown) => Buffer.from(JSON.stringify(o)).toString('base64url');
const jwt = (oid: string): string => `${enc({ alg: 'none' })}.${enc({ tid: TENANT, exp: EXP, oid })}.sig`;
const account = (oid: string, username: string) => ({
  homeAccountId: `${oid}.${TENANT}`,
  tenantId: TENANT,
  localAccountId: oid,
  idTokenClaims: { oid },
  username,
});
const A = account(OID_A, 'usera@spaarke.test');
const B = account(OID_B, 'userb@spaarke.test');
const ok = (accessToken: string, acct: unknown) => ({
  accessToken,
  account: acct,
  expiresOn: new Date(Date.now() + 3600_000),
});

const mockMsal = {
  initialize: jest.fn(() => Promise.resolve()),
  handleRedirectPromise: jest.fn(() => Promise.resolve(null)),
  getAllAccounts: jest.fn((): unknown[] => []),
  acquireTokenSilent: jest.fn(),
  ssoSilent: jest.fn(),
  acquireTokenPopup: jest.fn(),
  clearCache: jest.fn(() => Promise.resolve()),
  logoutPopup: jest.fn(() => Promise.resolve()),
};
jest.mock('@azure/msal-browser', () => ({ PublicClientApplication: jest.fn().mockImplementation(() => mockMsal) }));

const config: Required<IAuthConfig> = {
  clientId: 'client',
  authority: `https://login.microsoftonline.com/${TENANT}`,
  tenantId: TENANT,
  redirectUri: 'http://localhost/',
  bffApiScope: 'api://bff/user_impersonation',
  bffBaseUrl: 'https://bff.test',
  proactiveRefresh: false,
  requireXrm: false,
  requireSilentOnly: true, // the Console-like popup-suppressing setting: the click must still get its popup
  requireTenantAuthority: true,
};

type Win = typeof window & { Xrm?: unknown };
const win = window as Win;

function load() {
  let Strategy: any;
  jest.isolateModules(() => {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    Strategy = require('../src/strategies/BrowserMsalStrategy').BrowserMsalStrategy;
  });
  return new Strategy(config);
}

function inDataverseAs(oid: string): void {
  (global as any).fetch = jest.fn(async (url: string) => {
    if (url === `${ORG}/api/data/v9.2/systemusers(${SYSTEMUSER_ID})?$select=azureactivedirectoryobjectid`) {
      return { ok: true, status: 200, json: async () => ({ azureactivedirectoryobjectid: oid }) };
    }
    throw new Error(`unexpected fetch ${url}`);
  });
  win.Xrm = {
    Utility: {
      getGlobalContext: () => ({
        getClientUrl: () => ORG,
        userSettings: { userId: `{${SYSTEMUSER_ID.toUpperCase()}}` },
      }),
    },
  };
}

beforeEach(() => {
  Object.values(mockMsal).forEach(fn => (fn as jest.Mock).mockClear());
  mockMsal.getAllAccounts.mockReturnValue([]);
  mockMsal.acquireTokenSilent.mockReset();
  mockMsal.ssoSilent.mockReset();
  mockMsal.acquireTokenPopup.mockReset();
  sessionStorage.clear();
  jest.spyOn(console, 'info').mockImplementation(() => {});
  jest.spyOn(console, 'warn').mockImplementation(() => {});
  jest.spyOn(console, 'error').mockImplementation(() => {});
});

afterEach(() => {
  delete win.Xrm;
  jest.restoreAllMocks();
});

describe('BrowserMsalStrategy.acquireInteractive (#4110)', () => {
  it('opens the popup straight away — no silent attempt, whatever requireSilentOnly says — and returns the token', async () => {
    mockMsal.acquireTokenPopup.mockResolvedValue(ok(jwt(OID_B), B));

    const result = await load().acquireInteractive();

    expect(result.accessToken).toBe(jwt(OID_B));
    expect(result.failure).toBeUndefined();
    expect(mockMsal.acquireTokenSilent).not.toHaveBeenCalled();
    expect(mockMsal.ssoSilent).not.toHaveBeenCalled();
    expect(mockMsal.acquireTokenPopup).toHaveBeenCalledTimes(1);
    expect(mockMsal.acquireTokenPopup).toHaveBeenCalledWith({
      scopes: ['api://bff/user_impersonation'],
      loginHint: undefined,
    });
  });

  it('acquire() with requireSilentOnly still never opens a popup (unchanged)', async () => {
    mockMsal.acquireTokenSilent.mockRejectedValue(new Error('no account'));
    mockMsal.ssoSilent.mockRejectedValue(new Error('no session'));

    const result = await load().acquire();

    expect(result).toEqual({ accessToken: '', expiresOn: 0 });
    expect(mockMsal.acquireTokenPopup).not.toHaveBeenCalled();
  });

  it('uses the chosen cached account as the loginHint (the acquire() rule)', async () => {
    mockMsal.getAllAccounts.mockReturnValue([B]);
    mockMsal.acquireTokenPopup.mockResolvedValue(ok(jwt(OID_B), B));

    await load().acquireInteractive();

    expect(mockMsal.acquireTokenPopup).toHaveBeenCalledWith(
      expect.objectContaining({ loginHint: 'userb@spaarke.test' })
    );
  });

  it('reports failure "failed" when the popup is blocked or closed', async () => {
    mockMsal.acquireTokenPopup.mockRejectedValue(new Error('popup_window_error'));

    const result = await load().acquireInteractive();

    expect(result).toEqual({ accessToken: '', expiresOn: 0, failure: 'failed' });
  });

  it('rejects a token already inside the expiry buffer', async () => {
    const soon = `${enc({ alg: 'none' })}.${enc({ exp: Math.floor(Date.now() / 1000) + 120 })}.sig`;
    mockMsal.acquireTokenPopup.mockResolvedValue(ok(soon, B));

    const result = await load().acquireInteractive();

    expect(result.accessToken).toBe('');
    expect(result.failure).toBe('failed');
  });

  describe('inside a Dataverse host (#1656)', () => {
    it('the signed-in Dataverse user signs in: token accepted; a cached account of ANOTHER user is not the hint', async () => {
      inDataverseAs(OID_B);
      mockMsal.getAllAccounts.mockReturnValue([A]); // A is cached, Dataverse user is B
      mockMsal.acquireTokenPopup.mockResolvedValue(ok(jwt(OID_B), B));

      const result = await load().acquireInteractive();

      expect(result.accessToken).toBe(jwt(OID_B));
      expect(mockMsal.acquireTokenPopup).toHaveBeenCalledWith(expect.objectContaining({ loginHint: undefined }));
    });

    it("the user signs in as someone else: the token is discarded and the failure is 'account_mismatch' (fails closed)", async () => {
      inDataverseAs(OID_B);
      mockMsal.acquireTokenPopup.mockResolvedValue(ok(jwt(OID_A), A));

      const result = await load().acquireInteractive();

      expect(result).toEqual({ accessToken: '', expiresOn: 0, failure: 'account_mismatch' });
    });

    it('the signed-in user cannot be read: no loginHint is used (ADR-028 A7), as in acquire()', async () => {
      (global as any).fetch = jest.fn(async () => ({ ok: false, status: 403, json: async () => ({}) }));
      win.Xrm = {
        Utility: {
          getGlobalContext: () => ({
            getClientUrl: () => ORG,
            userSettings: { userId: `{${SYSTEMUSER_ID}}`, userPrincipalName: 'stale@spaarke.test' },
          }),
        },
      };
      mockMsal.getAllAccounts.mockReturnValue([B]);
      mockMsal.acquireTokenPopup.mockResolvedValue(ok(jwt(OID_B), B));

      await load().acquireInteractive();

      expect(mockMsal.acquireTokenPopup).toHaveBeenCalledWith(expect.objectContaining({ loginHint: undefined }));
    });
  });
});
