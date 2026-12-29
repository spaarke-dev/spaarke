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
let mockVersion: string | undefined;
jest.mock('@azure/msal-browser', () => ({
  PublicClientApplication: jest.fn().mockImplementation(() => mockMsal),
  get version() {
    return mockVersion; // undefined (unreadable) counts as msal-browser 3/4
  },
}));

const config: Required<IAuthConfig> = {
  clientId: 'client',
  authority: `https://login.microsoftonline.com/${TENANT}`,
  tenantId: TENANT,
  redirectUri: 'http://localhost/',
  bffApiScope: 'api://bff/user_impersonation',
  bffBaseUrl: 'https://bff.test',
  proactiveRefresh: false,
  requireXrm: false,
  requireSilentOnly: true, // a silent-only host (form scripts, silent code pages): the click must still get its popup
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
  mockVersion = undefined;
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

  it('acquire() passes the account as loginHint but never writes the sign-in name to the console', async () => {
    mockMsal.getAllAccounts.mockReturnValue([B]);
    mockMsal.acquireTokenSilent.mockRejectedValue(new Error('expired'));
    mockMsal.ssoSilent.mockResolvedValue(ok(jwt(OID_B), B));

    await load().acquire();

    expect(mockMsal.ssoSilent).toHaveBeenCalledWith(expect.objectContaining({ loginHint: 'userb@spaarke.test' }));
    const logged = [console.info, console.warn, console.error].flatMap(fn => (fn as jest.Mock).mock.calls);
    expect(JSON.stringify(logged)).toContain('(hint)');
    expect(JSON.stringify(logged)).not.toContain('userb@spaarke.test');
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

    describe('the signed-in user cannot be read: fails closed (ADR-028 A7, #1656)', () => {
      function unreadable(): void {
        (global as any).fetch = jest.fn(async () => ({ ok: false, status: 403, json: async () => ({}) }));
        win.Xrm = {
          Utility: {
            getGlobalContext: () => ({
              getClientUrl: () => ORG,
              userSettings: { userId: `{${SYSTEMUSER_ID}}`, userPrincipalName: 'stale@spaarke.test' },
            }),
          },
        };
      }

      it("opens NO popup and reports 'user_unverified' (accepting any account would be fail-open, and would loop)", async () => {
        unreadable();
        mockMsal.getAllAccounts.mockReturnValue([B]);
        mockMsal.acquireTokenPopup.mockResolvedValue(ok(jwt(OID_B), B));

        const result = await load().acquireInteractive();

        expect(result).toEqual({ accessToken: '', expiresOn: 0, failure: 'user_unverified' });
        expect(mockMsal.acquireTokenPopup).not.toHaveBeenCalled();
      });

      it('a later page load that can read the user signs in as normal (the reload the prompt asks for)', async () => {
        unreadable();
        await load().acquireInteractive();
        inDataverseAs(OID_B);
        mockMsal.acquireTokenPopup.mockResolvedValue(ok(jwt(OID_B), B));

        const result = await load().acquireInteractive();

        expect(result.accessToken).toBe(jwt(OID_B));
      });

      it('a lookup that has not answered within about 300 ms counts as unverified: no popup, user activation kept', async () => {
        jest.useFakeTimers();
        try {
          (global as any).fetch = jest.fn(() => new Promise(() => undefined)); // a hung Dataverse lookup
          win.Xrm = {
            Utility: {
              getGlobalContext: () => ({
                getClientUrl: () => ORG,
                userSettings: { userId: `{${SYSTEMUSER_ID.toUpperCase()}}` },
              }),
            },
          };
          const click = load().acquireInteractive();

          await jest.advanceTimersByTimeAsync(350);

          expect(await click).toEqual({ accessToken: '', expiresOn: 0, failure: 'user_unverified' });
          expect(mockMsal.acquireTokenPopup).not.toHaveBeenCalled();
        } finally {
          jest.useRealTimers();
        }
      });
    });

    it('with the Dataverse user already read, the popup opens through microtasks only (no timer, no lookup): the click keeps its user activation', async () => {
      inDataverseAs(OID_B);
      mockMsal.acquireTokenSilent.mockRejectedValue(new Error('no account'));
      mockMsal.ssoSilent.mockRejectedValue(new Error('no session'));
      mockMsal.acquireTokenPopup.mockResolvedValue(ok(jwt(OID_B), B));
      const strategy = load();
      await strategy.acquire(); // the page-load probe: initialises MSAL and reads the Dataverse user once
      (global as any).fetch.mockClear();

      jest.useFakeTimers();
      try {
        const click = strategy.acquireInteractive();
        for (let i = 0; i < 20; i++) await Promise.resolve(); // microtasks only: the fake clock never advances

        expect(mockMsal.acquireTokenPopup).toHaveBeenCalledTimes(1);
        expect(jest.getTimerCount()).toBe(0);
        expect((global as any).fetch).not.toHaveBeenCalled();
        expect((await click).accessToken).toBe(jwt(OID_B));
      } finally {
        jest.useRealTimers();
      }
    });

    describe("on 'account_mismatch'", () => {
      it('removes the wrong account from the MSAL cache and asks Entra for the account picker next time', async () => {
        inDataverseAs(OID_B);
        const strategy = load();
        mockMsal.acquireTokenPopup.mockResolvedValueOnce(ok(jwt(OID_A), A));

        const first = await strategy.acquireInteractive();

        expect(first.failure).toBe('account_mismatch');
        expect(mockMsal.clearCache).toHaveBeenCalledWith({ account: A });
        expect(mockMsal.acquireTokenPopup.mock.calls[0][0]).not.toHaveProperty('prompt');

        mockMsal.acquireTokenPopup.mockResolvedValueOnce(ok(jwt(OID_B), B));
        const second = await strategy.acquireInteractive();

        expect(mockMsal.acquireTokenPopup.mock.calls[1][0]).toEqual(
          expect.objectContaining({ prompt: 'select_account' })
        );
        expect(second.accessToken).toBe(jwt(OID_B));

        // Signed in properly: the picker is not forced again.
        mockMsal.acquireTokenPopup.mockResolvedValueOnce(ok(jwt(OID_B), B));
        await strategy.acquireInteractive();
        expect(mockMsal.acquireTokenPopup.mock.calls[2][0]).not.toHaveProperty('prompt');
      });

      it("never removes the right user's account when only the token is unreadable (no oid in it)", async () => {
        inDataverseAs(OID_B);
        const strategy = load();
        mockMsal.acquireTokenPopup.mockResolvedValueOnce(ok('opaque-token-without-claims', B));

        const result = await strategy.acquireInteractive();

        expect(result.accessToken).toBe('');
        expect(mockMsal.clearCache).not.toHaveBeenCalled();
      });
    });

    describe('after the user-initiated sign-in the reloaded page is silent', () => {
      it('a NEW strategy instance (the page after the reload) gets the token with acquireTokenSilent on account B; no ssoSilent, no popup', async () => {
        inDataverseAs(OID_B);
        mockMsal.acquireTokenPopup.mockResolvedValue(ok(jwt(OID_B), B));
        const beforeReload = load();
        await beforeReload.acquireInteractive();
        // MSAL's localStorage cache now holds B; the popup has been used once.
        mockMsal.getAllAccounts.mockReturnValue([B]);
        mockMsal.acquireTokenSilent.mockImplementation(async (req: { account: { localAccountId: string } }) =>
          ok(jwt(req.account.localAccountId), req.account)
        );
        mockMsal.acquireTokenPopup.mockClear();

        const afterReload = load();
        const result = await afterReload.acquire();

        expect(result.accessToken).toBe(jwt(OID_B));
        expect(mockMsal.acquireTokenSilent).toHaveBeenCalledTimes(1);
        expect(mockMsal.acquireTokenSilent).toHaveBeenCalledWith(expect.objectContaining({ account: B }));
        expect(mockMsal.ssoSilent).not.toHaveBeenCalled();
        expect(mockMsal.acquireTokenPopup).not.toHaveBeenCalled();
      });
    });
  });

  describe('a failing handleRedirectPromise does not kill MSAL for the page load (leftover interaction lock)', () => {
    it('acquire() and acquireInteractive() still run on the initialised instance', async () => {
      mockMsal.handleRedirectPromise.mockRejectedValueOnce(new Error('no_token_request_cache_error'));
      mockMsal.acquireTokenSilent.mockRejectedValue(new Error('no account'));
      mockMsal.ssoSilent.mockRejectedValue(new Error('no session'));
      mockMsal.acquireTokenPopup.mockResolvedValue(ok(jwt(OID_B), B));
      const strategy = load();

      expect((await strategy.acquire()).accessToken).toBe(''); // silent-only: no popup, but MSAL was reached
      expect(mockMsal.acquireTokenSilent).not.toHaveBeenCalled(); // no cached account
      expect(mockMsal.ssoSilent).toHaveBeenCalledTimes(1);

      const click = await strategy.acquireInteractive();

      expect(click.accessToken).toBe(jwt(OID_B));
      expect(mockMsal.acquireTokenPopup).toHaveBeenCalledTimes(1);
    });

    it('an initialisation that failed is retried by a later call instead of failing for the whole page load', async () => {
      mockMsal.initialize.mockRejectedValueOnce(new Error('storage unavailable'));
      mockMsal.acquireTokenPopup.mockResolvedValue(ok(jwt(OID_B), B));
      const strategy = load();

      expect((await strategy.acquireInteractive()).failure).toBe('failed');
      expect(mockMsal.acquireTokenPopup).not.toHaveBeenCalled();

      expect((await strategy.acquireInteractive()).accessToken).toBe(jwt(OID_B));
    });
  });
});

describe('holdAutomaticPopups()', () => {
  /** Failed background requests, each with a popup the user closes; returns how many popups opened in all. */
  async function popupsAfter(strategy: any, requests: number): Promise<number> {
    for (let i = 0; i < requests; i++) {
      // eslint-disable-next-line no-await-in-loop
      expect(await strategy.acquire()).toEqual({ accessToken: '', expiresOn: 0 });
    }
    return mockMsal.acquireTokenPopup.mock.calls.length;
  }

  beforeEach(() => {
    config.requireSilentOnly = false;
    mockMsal.ssoSilent.mockRejectedValue(new Error('no session'));
    mockMsal.acquireTokenPopup.mockRejectedValue(new Error('user_cancelled'));
  });
  afterEach(() => {
    config.requireSilentOnly = true;
  });

  it('no hold: every failed request may open its popup, as before', async () => {
    expect(await popupsAfter(load(), 3)).toBe(3);
  });

  it('allowFirst: one popup per strategy instance; without holds they open again', async () => {
    const strategy = load();
    const release = strategy.holdAutomaticPopups({ allowFirst: true });
    expect(await popupsAfter(strategy, 3)).toBe(1);

    release();
    release();
    expect(await popupsAfter(strategy, 1)).toBe(2);
    const other = load(); // another page load
    other.holdAutomaticPopups({ allowFirst: true });
    expect(await popupsAfter(other, 2)).toBe(3);
  });

  it('the full hold wins over allowFirst, and does not use the first popup up', async () => {
    const strategy = load();
    strategy.holdAutomaticPopups({ allowFirst: true });
    const releaseFull = strategy.holdAutomaticPopups();
    expect(await popupsAfter(strategy, 2)).toBe(0);

    releaseFull();
    expect(await popupsAfter(strategy, 2)).toBe(1);
  });

  it('a second request while the first popup is still pending opens none, and none opens after it', async () => {
    let close!: (e: Error) => void;
    mockMsal.acquireTokenPopup.mockReturnValueOnce(new Promise((_resolve, reject) => (close = reject)));
    const strategy = load();
    strategy.holdAutomaticPopups({ allowFirst: true });
    const first = strategy.acquire();
    expect(await popupsAfter(strategy, 1)).toBe(1);

    close(new Error('user_cancelled'));
    await first;
    expect(await popupsAfter(strategy, 1)).toBe(1);
  });

  it('allowFirst: a click that fails uses the first popup up; without holds they open again', async () => {
    const strategy = load();
    const release = strategy.holdAutomaticPopups({ allowFirst: true });
    expect((await strategy.acquireInteractive()).failure).toBe('failed');
    expect(await popupsAfter(strategy, 2)).toBe(1); // the click's

    release();
    expect(await popupsAfter(strategy, 1)).toBe(2);
  });

  it('requireSilentOnly opens none, allowFirst or not', async () => {
    config.requireSilentOnly = true;
    const strategy = load();
    strategy.holdAutomaticPopups({ allowFirst: true });

    expect(await popupsAfter(strategy, 2)).toBe(0);
  });
});

describe('replacing a sign-in popup (#3891)', () => {
  /** acquireTokenPopup calls that stay open until settled, in order. */
  function heldPopups() {
    const calls: { resolve: (r: unknown) => void; reject: (e: unknown) => void }[] = [];
    mockMsal.acquireTokenPopup.mockImplementation(
      () => new Promise((resolve, reject) => calls.push({ resolve, reject }))
    );
    return calls;
  }
  const flush = async () => {
    for (let i = 0; i < 30; i++) await Promise.resolve();
  };

  it.each(['3.30.0', '4.28.2', undefined])(
    'msal-browser %s: no override option is passed, and an open popup is "blocking"',
    async version => {
      mockVersion = version;
      const popups = heldPopups();
      const strategy = load();
      expect(strategy.popupInProgress()).toBeNull();

      const click = strategy.acquireInteractive();
      await flush();

      expect(mockMsal.acquireTokenPopup.mock.calls[0][0]).not.toHaveProperty('overrideInteractionInProgress');
      expect(strategy.popupInProgress()).toBe('blocking');
      popups[0].reject(new Error('user_cancelled'));
      await click;
      expect(strategy.popupInProgress()).toBeNull();
    }
  );

  it('msal-browser 5: a click overrides, acquire()\'s own popup does not; both are "replaceable" while open', async () => {
    mockVersion = '5.6.2';
    mockMsal.ssoSilent.mockRejectedValue(new Error('no session'));
    const popups = heldPopups();
    config.requireSilentOnly = false;
    try {
      const strategy = load();
      const pageLoad = strategy.acquire();
      await flush();
      expect(mockMsal.acquireTokenPopup.mock.calls[0][0]).not.toHaveProperty('overrideInteractionInProgress');
      expect(strategy.popupInProgress()).toBe('replaceable');

      const click = strategy.acquireInteractive();
      await flush();
      expect(mockMsal.acquireTokenPopup.mock.calls[1][0]).toEqual(
        expect.objectContaining({ overrideInteractionInProgress: true })
      );

      // The replaced page-load popup ends first, with a token: it is not used, and the click's popup is still the open one.
      popups[0].resolve(ok(jwt(OID_A), A));
      expect(await pageLoad).toEqual({ accessToken: '', expiresOn: 0 });
      expect(strategy.popupInProgress()).toBe('replaceable');
      popups[1].resolve(ok(jwt(OID_B), B));
      expect((await click).accessToken).toBe(jwt(OID_B));
      expect(strategy.popupInProgress()).toBeNull();
    } finally {
      config.requireSilentOnly = true;
    }
  });

  it.each<[string, () => void]>([
    ['fails', () => mockMsal.ssoSilent.mockRejectedValue(new Error('timed out'))],
    ['succeeds late as another account', () => mockMsal.ssoSilent.mockResolvedValue(ok(jwt(OID_A), A))],
  ])(
    'a click during silent sign-in, which then %s: one popup, and the click decides the account (#4627)',
    async (_n, arrange) => {
      const popups = heldPopups();
      arrange();
      const silentAnswer = mockMsal.ssoSilent.getMockImplementation()!;
      let release!: () => void;
      const held = new Promise<void>(resolve => (release = resolve));
      mockMsal.ssoSilent.mockImplementation(async () => {
        await held;
        return silentAnswer();
      });
      config.requireSilentOnly = false;
      try {
        const strategy = load();
        const background = strategy.acquire();
        await flush();
        expect(strategy.popupInProgress()).toBeNull();
        const click = strategy.acquireInteractive();
        await flush();

        release();
        expect(await background).toEqual({ accessToken: '', expiresOn: 0 });
        popups[0].resolve(ok(jwt(OID_B), B));
        expect((await click).accessToken).toBe(jwt(OID_B));

        expect(mockMsal.acquireTokenPopup).toHaveBeenCalledTimes(1);
        // The page's account is the one the user signed in with, not the late silent one.
        mockMsal.getAllAccounts.mockReturnValue([A, B]);
        mockMsal.acquireTokenSilent.mockResolvedValue(ok(jwt(OID_B), B));
        await strategy.acquire();
        expect(mockMsal.acquireTokenSilent).toHaveBeenCalledWith(expect.objectContaining({ account: B }));
      } finally {
        config.requireSilentOnly = true;
      }
    }
  );

  it('a click during initialisation: the background run opens no popup and does not take the sign-in away', async () => {
    let initialised!: () => void;
    mockMsal.initialize.mockReturnValueOnce(new Promise<void>(resolve => (initialised = resolve)));
    mockMsal.ssoSilent.mockRejectedValue(new Error('no session'));
    const popups = heldPopups();
    config.requireSilentOnly = false;
    try {
      const strategy = load();
      const background = strategy.acquire();
      const click = strategy.acquireInteractive();
      await flush();
      initialised();
      await flush();

      expect(await background).toEqual({ accessToken: '', expiresOn: 0 });
      expect(mockMsal.acquireTokenPopup).toHaveBeenCalledTimes(1);
      popups[0].resolve(ok(jwt(OID_B), B));
      expect((await click).accessToken).toBe(jwt(OID_B));
    } finally {
      config.requireSilentOnly = true;
    }
  });

  it('a popup MSAL refuses leaves the one that is open on record (msal-browser 3/4: still "blocking")', async () => {
    mockVersion = '4.28.2';
    const popups = heldPopups();
    const strategy = load();
    const first = strategy.acquireInteractive();
    await flush();
    const second = strategy.acquireInteractive();
    await flush();
    popups[1].reject(new Error('interaction_in_progress'));
    await second;

    expect(strategy.popupInProgress()).toBe('blocking');
    popups[0].reject(new Error('user_cancelled'));
    await first;
    expect(strategy.popupInProgress()).toBeNull();
  });

  it('a replaced click that ends late as another user: account dropped, but the newer sign-in and its account stay', async () => {
    mockVersion = '5.6.2';
    inDataverseAs(OID_B);
    const popups = heldPopups();
    const strategy = load();
    const first = strategy.acquireInteractive();
    await flush();
    const second = strategy.acquireInteractive();
    await flush();
    popups[1].resolve(ok(jwt(OID_B), B));
    expect((await second).accessToken).toBe(jwt(OID_B));

    popups[0].resolve(ok(jwt(OID_A), A));

    expect((await first).accessToken).toBe('');
    expect(mockMsal.clearCache).toHaveBeenCalledTimes(1);
    expect(mockMsal.clearCache).toHaveBeenCalledWith({ account: A });
    // The late mismatch belongs to a sign-in the user gave up on: the next click must not show the account picker.
    const third = strategy.acquireInteractive();
    await flush();
    expect(mockMsal.acquireTokenPopup.mock.calls[2][0]).not.toHaveProperty('prompt');
    popups[2].reject(new Error('user_cancelled'));
    await third;
  });
});
