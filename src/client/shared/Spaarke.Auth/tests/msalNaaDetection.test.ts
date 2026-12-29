/**
 * Proves, against the REAL installed msal-browser (whichever major the matrix leg loads), that OfficeNaaStrategy knows
 * whether MSAL's Office NAA bridge came up. Nothing from msal-browser is mocked: a fake `window.nestedAppAuthBridge`
 * answers MSAL's `GetInitContext` handshake the way the Office host does, and `isNaaActive()` must follow.
 *
 * Why it exists: MSAL has no public "is this the NAA controller?" API. msal-browser 3 and 4 log "Nested App Auth Bridge
 * available: …" (read from a logger callback); msal-browser 5 logs hashed codes, so there the `pcaFactory` argument of
 * `createNestablePublicClientApplication` (called only when the bridge is up) reports it. If a release changes either
 * mechanism, `isNaaActive()` would turn false everywhere with no other failure, and sign-out and cache clearing would
 * take the standard-client path that throws under NAA. This replaces the former source-text check of the log line.
 */

import { OfficeNaaStrategy } from '../src/strategies/OfficeNaaStrategy';
import type { IAuthConfig } from '../src/types';

type BridgeListener = (message: { data: string }) => void;

const config: Required<IAuthConfig> = {
  clientId: 'test-client-id',
  authority: 'https://login.microsoftonline.com/11111111-1111-1111-1111-111111111111',
  redirectUri: 'http://localhost/',
  bffApiScope: 'api://bff-app-id/user_impersonation',
  bffBaseUrl: 'http://localhost/api',
  proactiveRefresh: false,
  requireXrm: false,
};

/** Installs a bridge that answers the init handshake; returns the methods MSAL has sent through it. */
function installBridge(): string[] {
  const sent: string[] = [];
  const listeners: BridgeListener[] = [];
  (window as unknown as { nestedAppAuthBridge: unknown }).nestedAppAuthBridge = {
    addEventListener: (_type: string, listener: BridgeListener) => {
      listeners.push(listener);
    },
    removeEventListener: () => undefined,
    postMessage: (json: string) => {
      const request = JSON.parse(json) as { method: string; requestId: string };
      sent.push(request.method);
      const reply =
        request.method === 'GetInitContext'
          ? { initContext: { sdkName: 'test-host', sdkVersion: '1.0', capabilities: {} } }
          : { error: { status: 'TRANSIENT_ERROR', code: 'test', description: 'not under test' } };
      setTimeout(() => {
        const envelope = JSON.stringify({
          messageType: 'NestedAppAuthResponse',
          requestId: request.requestId,
          success: request.method === 'GetInitContext',
          ...reply,
        });
        listeners.forEach(listener => listener({ data: envelope }));
      }, 0);
    },
  };
  return sent;
}

function installOffice(): void {
  (globalThis as unknown as { Office: unknown }).Office = {
    onReady: (cb: () => void) => cb(),
    PlatformType: { PC: 'PC', OfficeOnline: 'OfficeOnline' },
    HostType: { Outlook: 'Outlook', Word: 'Word' },
    context: {
      host: 'Outlook',
      diagnostics: { platform: 'PC', version: '16.0.19328.20000', host: 'Outlook' },
      requirements: {
        isSetSupported: (name: string, version: string) => name === 'NestedAppAuth' && version === '1.1',
      },
    },
  };
}

describe('OfficeNaaStrategy NAA detection against the installed msal-browser', () => {
  const saved = { warn: console.warn, info: console.info, error: console.error };

  beforeEach(() => {
    installOffice();
    // jsdom has no Web Crypto, which the standard (non-NAA) client needs at construction.
    Object.defineProperty(window, 'crypto', {
      value: (jest.requireActual('crypto') as typeof import('crypto')).webcrypto,
      configurable: true,
    });
    console.warn = jest.fn();
    console.info = jest.fn();
    console.error = jest.fn();
  });

  afterEach(() => {
    Object.assign(console, saved);
    delete (globalThis as unknown as { Office?: unknown }).Office;
    delete (window as unknown as { nestedAppAuthBridge?: unknown }).nestedAppAuthBridge;
    sessionStorage.clear();
  });

  it('reports NAA active when the Office bridge answers the handshake', async () => {
    const sent = installBridge();
    const strategy = new OfficeNaaStrategy(config, {
      fallbackRedirectUri: 'https://addin.example.com/auth-callback.html',
    });

    await strategy.acquire();

    expect(sent).toContain('GetInitContext');
    expect(strategy.getMsalInstance()).not.toBeNull();
    expect(strategy.isNaaActive()).toBe(true);
  });

  it('reports the standard client when there is no bridge', async () => {
    const strategy = new OfficeNaaStrategy(config, {
      fallbackRedirectUri: 'https://addin.example.com/auth-callback.html',
    });

    await strategy.acquire();

    expect(strategy.getMsalInstance()).not.toBeNull();
    expect(strategy.isNaaActive()).toBe(false);
  });
});
