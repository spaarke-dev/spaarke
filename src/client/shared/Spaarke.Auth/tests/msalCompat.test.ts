/**
 * One source tree for msal-browser 3, 4 and 5 (#3891): options the loaded major removed are not passed to it, options
 * the older majors still honour are (INV-2 `storeAuthStateInCookie` must stay on 3/4), the popup wait is raised on 5
 * only (#4088), and NAA detection follows the major. msal-browser is mocked here so every version string can be exercised from one matrix leg; the real-MSAL proof
 * of NAA detection is `msalNaaDetection.test.ts`.
 */
import type { Configuration } from '@azure/msal-browser';
import type { IAuthConfig } from '../src/types';
import { POPUP_BRIDGE_TIMEOUT_MS, beforeMsal5, isMsal5OrLater, popupTimeoutOptions } from '../src/msalCompat';

const TENANT = '11111111-2222-3333-4444-555555555555';
const FALLBACK = 'https://addins.example.com/auth-callback.html';

describe('isMsal5OrLater / beforeMsal5', () => {
  it.each([
    ['3.30.0', false],
    ['4.28.2', false],
    ['4.30.0', false],
    ['5.0.0', true],
    ['5.6.2', true],
    ['5.31.1', true],
    ['6.0.0', true],
    [undefined, false],
    ['', false],
    ['next', false],
  ])('isMsal5OrLater(%p) is %p', (version, expected) => {
    expect(isMsal5OrLater(version)).toBe(expected);
  });

  it('passes the options to older majors and an unreadable version, and nothing to 5', () => {
    const opts = { storeAuthStateInCookie: true };
    expect(beforeMsal5('3.30.0', opts)).toEqual(opts);
    expect(beforeMsal5(undefined, opts)).toEqual(opts);
    expect(beforeMsal5('5.31.1', opts)).toEqual({});
  });

  it('raises the popup wait to several minutes on 5, and adds nothing for older majors', () => {
    expect(POPUP_BRIDGE_TIMEOUT_MS).toBeGreaterThanOrEqual(3 * 60 * 1000);
    expect(popupTimeoutOptions('5.31.1')).toEqual({ popupBridgeTimeout: POPUP_BRIDGE_TIMEOUT_MS });
    expect(popupTimeoutOptions('4.30.0')).toEqual({});
    expect(popupTimeoutOptions('3.30.0')).toEqual({});
    expect(popupTimeoutOptions(undefined)).toEqual({});
  });
});

// --- mocked msal-browser -------------------------------------------------------------------------------------------

let mockVersion: string | undefined;
let bridgeUp = true;

const makeClient = () => ({
  initialize: jest.fn(() => Promise.resolve()),
  handleRedirectPromise: jest.fn((_arg?: unknown) => Promise.resolve(null)),
  getAllAccounts: jest.fn((): unknown[] => [{ username: 'u@t', homeAccountId: 'h', tenantId: TENANT }]),
  acquireTokenSilent: jest.fn(),
  acquireTokenPopup: jest.fn(),
  clearCache: jest.fn(() => Promise.resolve()),
  logoutPopup: jest.fn(() => Promise.resolve()),
});
let client = makeClient();

const mockPca = jest.fn((_config: Configuration, _controller?: unknown) => client);
/** What the mocked factory does with its arguments: the 3/4 shape logs a line, the 5.x shape calls `pcaFactory`. */
const mockCreateNestable = jest.fn(
  async (
    config: Configuration,
    _correlationId?: string,
    pcaFactory?: (c: Configuration, controller: unknown) => unknown
  ) => {
    config.system?.loggerOptions?.loggerCallback?.(2, `Info - Nested App Auth Bridge available: ${bridgeUp}`, false);
    return bridgeUp && pcaFactory ? pcaFactory(config, { naaController: true }) : client;
  }
);

jest.mock('@azure/msal-browser', () => ({
  get version() {
    return mockVersion;
  },
  PublicClientApplication: function (config: Configuration, controller?: unknown) {
    return mockPca(config, controller);
  },
  createNestablePublicClientApplication: (...args: unknown[]) =>
    (mockCreateNestable as unknown as (...a: unknown[]) => unknown)(...args),
}));

type Win = typeof window & { Xrm?: unknown };
const win = window as Win;
const ORIGIN = window.location.origin;

const authConfig: Required<IAuthConfig> = {
  clientId: 'client',
  authority: `https://login.microsoftonline.com/${TENANT}`,
  tenantId: TENANT,
  redirectUri: 'https://app.example.com/',
  bffApiScope: 'api://bff/user_impersonation',
  bffBaseUrl: 'https://bff.test',
  proactiveRefresh: false,
  requireXrm: false,
  requireSilentOnly: true,
  requireTenantAuthority: true,
};

function load<T>(path: string, name: string): T {
  let ctor: unknown;
  jest.isolateModules(() => {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    ctor = require(path)[name];
  });
  return ctor as T;
}

const VERSIONS: Array<[string, boolean]> = [
  ['3.30.0', false],
  ['4.28.2', false],
  ['5.6.2', true],
  ['5.31.1', true],
];

describe('BrowserMsalStrategy by msal-browser major', () => {
  type Ctor = new (c: Required<IAuthConfig>) => {
    _ensureInitialized(): Promise<unknown>;
    logout(): Promise<void>;
  };

  beforeEach(() => {
    jest.clearAllMocks();
    client = makeClient();
    delete win.Xrm;
    sessionStorage.clear();
  });

  it.each(VERSIONS)(
    '%s: storeAuthStateInCookie (INV-2) is passed only to majors that honour it',
    async (version, v5) => {
      mockVersion = version;
      const Strategy = load<Ctor>('../src/strategies/BrowserMsalStrategy', 'BrowserMsalStrategy');
      await new Strategy(authConfig)._ensureInitialized();

      const config = mockPca.mock.calls[0]![0];
      expect(config.cache?.cacheLocation).toBe('localStorage');
      if (v5) expect(config.cache).toEqual({ cacheLocation: 'localStorage' });
      else expect(config.cache).toEqual({ cacheLocation: 'localStorage', storeAuthStateInCookie: true });
    }
  );

  it.each(VERSIONS)(
    '%s: the popup wait is set on 5.x only, next to the unchanged logger options',
    async (version, v5) => {
      mockVersion = version;
      const Strategy = load<Ctor>('../src/strategies/BrowserMsalStrategy', 'BrowserMsalStrategy');
      await new Strategy(authConfig)._ensureInitialized();

      const loggerOptions = { logLevel: 3, piiLoggingEnabled: false };
      expect(mockPca.mock.calls[0]![0].system).toEqual(
        v5 ? { loggerOptions, popupBridgeTimeout: POPUP_BRIDGE_TIMEOUT_MS } : { loggerOptions }
      );
    }
  );

  it('an unreadable version keeps INV-2 (the safe side)', async () => {
    mockVersion = undefined;
    const Strategy = load<Ctor>('../src/strategies/BrowserMsalStrategy', 'BrowserMsalStrategy');
    await new Strategy(authConfig)._ensureInitialized();
    expect(mockPca.mock.calls[0]![0].cache).toEqual({ cacheLocation: 'localStorage', storeAuthStateInCookie: true });
  });

  it.each(VERSIONS)('%s: logoutPopup names the redirect page as post-logout page only on 5.x', async (version, v5) => {
    mockVersion = version;
    const Strategy = load<Ctor>('../src/strategies/BrowserMsalStrategy', 'BrowserMsalStrategy');
    const s = new Strategy({ ...authConfig, redirectUri: `${ORIGIN}/page.html` });
    await s.logout();

    const arg = client.logoutPopup.mock.calls[0]![0] as Record<string, unknown>;
    if (v5) expect(arg.postLogoutRedirectUri).toBe(`${ORIGIN}/page.html`);
    else expect(arg).not.toHaveProperty('postLogoutRedirectUri');
  });
});

describe('OfficeNaaStrategy by msal-browser major', () => {
  type Ctor = new (
    c: Required<IAuthConfig>,
    o: { fallbackRedirectUri: string }
  ) => {
    acquire(): Promise<unknown>;
    logout(): Promise<void>;
    isNaaActive(): boolean;
  };

  beforeEach(() => {
    jest.clearAllMocks();
    client = makeClient();
    client.acquireTokenSilent.mockRejectedValue(new Error('not under test'));
    bridgeUp = true;
    (globalThis as unknown as { Office: unknown }).Office = {
      onReady: (cb: () => void) => cb(),
      PlatformType: {},
      HostType: {},
      context: {
        host: 'Outlook',
        diagnostics: { platform: 'PC', version: '16', host: 'Outlook' },
        requirements: { isSetSupported: () => true },
      },
    };
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
  });

  afterEach(() => {
    delete (globalThis as unknown as { Office?: unknown }).Office;
    jest.restoreAllMocks();
  });

  const start = async (): Promise<InstanceType<Ctor>> => {
    const Strategy = load<Ctor>('../src/strategies/OfficeNaaStrategy', 'OfficeNaaStrategy');
    const s = new Strategy(authConfig, { fallbackRedirectUri: FALLBACK });
    await s.acquire();
    return s;
  };

  it.each(VERSIONS)(
    '%s: the NAA config carries no removed option on 5, and is unchanged before 5',
    async (version, v5) => {
      mockVersion = version;
      await start();

      const config = mockCreateNestable.mock.calls[0]![0];
      const auth = { clientId: 'client', authority: authConfig.authority, redirectUri: FALLBACK };
      if (v5) {
        expect(config.auth).toEqual(auth);
        expect(config.cache).toEqual({ cacheLocation: 'sessionStorage' });
        // The same config builds the standard popup client when the bridge is not up, so the wait belongs here too.
        expect(config.system).toEqual({ allowRedirectInIframe: true, popupBridgeTimeout: POPUP_BRIDGE_TIMEOUT_MS });
      } else {
        // Exactly the config 3/4 got before MSAL 5 support.
        expect(config.auth).toEqual({ ...auth, supportsNestedAppAuth: true, navigateToLoginRequestUrl: false });
        expect(config.cache).toEqual({ cacheLocation: 'sessionStorage', storeAuthStateInCookie: false });
        expect(config.system).toEqual({
          allowRedirectInIframe: true,
          loggerOptions: { logLevel: 2, piiLoggingEnabled: false, loggerCallback: expect.any(Function) },
        });
      }
    }
  );

  it.each(VERSIONS)('%s: handleRedirectPromise gets the 5.x options object only on 5.x', async (version, v5) => {
    mockVersion = version;
    await start();

    expect(client.handleRedirectPromise).toHaveBeenCalledTimes(1);
    if (v5) expect(client.handleRedirectPromise).toHaveBeenCalledWith({ navigateToLoginRequestUrl: false });
    else expect(client.handleRedirectPromise).toHaveBeenCalledWith();
  });

  it.each(VERSIONS)('%s: the fallback client config drops removed options too', async (version, v5) => {
    mockVersion = version;
    const Strategy = load<Ctor>('../src/strategies/OfficeNaaStrategy', 'OfficeNaaStrategy');
    (globalThis as unknown as { Office?: unknown }).Office = undefined; // not an Office host: standard client
    const s = new Strategy(authConfig, { fallbackRedirectUri: FALLBACK });
    await s.acquire();

    const config = mockPca.mock.calls[0]![0];
    const system = { loggerOptions: { logLevel: 3, piiLoggingEnabled: false }, allowRedirectInIframe: true };
    if (v5) {
      expect(config.auth).not.toHaveProperty('navigateToLoginRequestUrl');
      expect(config.cache).toEqual({ cacheLocation: 'sessionStorage' });
      expect(config.system).toEqual({ ...system, popupBridgeTimeout: POPUP_BRIDGE_TIMEOUT_MS });
    } else {
      expect(config.auth.navigateToLoginRequestUrl).toBe(false);
      expect(config.cache).toEqual({ cacheLocation: 'sessionStorage', storeAuthStateInCookie: false });
      expect(config.system).toEqual(system);
    }
  });

  it.each([
    ['5.6.2', true],
    ['5.31.1', true],
    ['5.31.1', false],
    ['5.6.2', false],
  ] as const)('%s, bridge up=%s: 5.x asks pcaFactory, not the log line', async (version, up) => {
    mockVersion = version;
    bridgeUp = up;
    const s = await start();

    expect(s.isNaaActive()).toBe(up);
    // pcaFactory is passed on 5.x, and the config carries no logger callback to parse.
    expect(mockCreateNestable.mock.calls[0]![2]).toEqual(expect.any(Function));
    expect(mockCreateNestable.mock.calls[0]![0].system?.loggerOptions).toBeUndefined();
    if (up) expect(mockPca).toHaveBeenCalledWith(expect.anything(), { naaController: true });
  });

  it.each([
    ['3.30.0', true],
    ['4.28.2', true],
    ['4.28.2', false],
    [undefined, true],
  ] as const)('%s, bridge up=%s: 3/4 read the log line and pass no factory', async (version, up) => {
    mockVersion = version;
    bridgeUp = up;
    const s = await start();

    expect(s.isNaaActive()).toBe(up);
    expect(mockCreateNestable.mock.calls[0]![2]).toBeUndefined();
    expect(mockCreateNestable.mock.calls[0]![0].system?.loggerOptions?.loggerCallback).toEqual(expect.any(Function));
  });

  it.each(VERSIONS)(
    '%s: logoutPopup names the popup redirect page as post-logout page only on 5.x',
    async (version, v5) => {
      mockVersion = version;
      bridgeUp = false; // the standard client: only it has a logout popup
      const s = await start();
      client.getAllAccounts.mockReturnValue([{ username: 'u@t', homeAccountId: 'h', tenantId: TENANT }]);
      await s.logout();

      const arg = client.logoutPopup.mock.calls[0]![0] as Record<string, unknown>;
      if (v5) expect(arg.postLogoutRedirectUri).toBe(FALLBACK);
      else expect(arg).not.toHaveProperty('postLogoutRedirectUri');
    }
  );
});
