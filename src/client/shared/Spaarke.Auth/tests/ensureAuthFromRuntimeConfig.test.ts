/**
 * Tests for ensureAuthFromRuntimeConfig (#3097) — the lazy "resolve runtime config, initAuth once, cache, return the BFF
 * base URL" bootstrap that five hosts (two PCFs, three code pages) previously copied around their BFF writes.
 */

import type { IAuthConfig } from '../src/types';
import type { IRuntimeConfig } from '../src/resolveRuntimeConfig';

const mockInitAuth = jest.fn<Promise<unknown>, [IAuthConfig?]>();
const mockResolveRuntimeConfig = jest.fn<Promise<IRuntimeConfig>, []>();

jest.mock('../src/initAuth', () => ({
  initAuth: (config?: IAuthConfig) => mockInitAuth(config),
}));
jest.mock('../src/resolveRuntimeConfig', () => ({
  resolveRuntimeConfig: () => mockResolveRuntimeConfig(),
}));

const runtimeConfig = (overrides: Partial<IRuntimeConfig> = {}): IRuntimeConfig => ({
  bffBaseUrl: 'https://bff.test',
  bffOAuthScope: 'api://bff-app/user_impersonation',
  msalClientId: 'client-id',
  tenantId: 'tenant-id',
  ...overrides,
});

/** A fresh module per test: the cache is module state. */
type Ensure = (typeof import('../src/ensureAuthFromRuntimeConfig'))['ensureAuthFromRuntimeConfig'];
function load(): Ensure {
  let fn!: Ensure;
  jest.isolateModules(() => {
    fn = (require('../src/ensureAuthFromRuntimeConfig') as typeof import('../src/ensureAuthFromRuntimeConfig'))
      .ensureAuthFromRuntimeConfig;
  });
  return fn;
}

describe('ensureAuthFromRuntimeConfig', () => {
  beforeEach(() => {
    mockInitAuth.mockReset().mockResolvedValue({});
    mockResolveRuntimeConfig.mockReset().mockResolvedValue(runtimeConfig());
  });

  it('initialises auth from the runtime config and resolves to the BFF base URL', async () => {
    const ensure = load();

    await expect(ensure()).resolves.toBe('https://bff.test');

    expect(mockInitAuth).toHaveBeenCalledTimes(1);
    expect(mockInitAuth).toHaveBeenCalledWith({
      clientId: 'client-id',
      bffBaseUrl: 'https://bff.test',
      bffApiScope: 'api://bff-app/user_impersonation',
      tenantId: 'tenant-id',
      proactiveRefresh: true,
    });
  });

  it('passes no tenant when the runtime config has none (initAuth discovers it)', async () => {
    mockResolveRuntimeConfig.mockResolvedValue(runtimeConfig({ tenantId: '' }));
    const ensure = load();

    await ensure();

    expect(mockInitAuth.mock.calls[0][0]?.tenantId).toBeUndefined();
  });

  it('bootstraps once: later and concurrent calls share the first result', async () => {
    const ensure = load();

    const [a, b] = await Promise.all([ensure(), ensure()]);
    const c = await ensure();

    expect([a, b, c]).toEqual(['https://bff.test', 'https://bff.test', 'https://bff.test']);
    expect(mockResolveRuntimeConfig).toHaveBeenCalledTimes(1);
    expect(mockInitAuth).toHaveBeenCalledTimes(1);
  });

  it('does not cache a failed init: the call rejects and the next call tries again', async () => {
    mockInitAuth.mockRejectedValueOnce(new Error('init failed'));
    const ensure = load();

    await expect(ensure()).rejects.toThrow('init failed');
    await expect(ensure()).resolves.toBe('https://bff.test');

    expect(mockResolveRuntimeConfig).toHaveBeenCalledTimes(2);
    expect(mockInitAuth).toHaveBeenCalledTimes(2);
  });

  it('does not cache a failed config read, and does not call initAuth for it', async () => {
    mockResolveRuntimeConfig.mockRejectedValueOnce(new Error('config unavailable'));
    const ensure = load();

    await expect(ensure()).rejects.toThrow('config unavailable');
    expect(mockInitAuth).not.toHaveBeenCalled();

    await expect(ensure()).resolves.toBe('https://bff.test');
    expect(mockInitAuth).toHaveBeenCalledTimes(1);
  });

  describe('requireSilentOnly (a host that signs in while the page loads)', () => {
    const provider = (authenticated: boolean, token = '') => ({
      isAuthenticated: () => authenticated,
      getAccessToken: jest.fn().mockResolvedValue(token),
    });

    it('asks initAuth for silent steps only and resolves when there is a token', async () => {
      mockInitAuth.mockResolvedValue(provider(true));

      await expect(load()({ requireSilentOnly: true })).resolves.toBe('https://bff.test');

      expect(mockInitAuth.mock.calls[0][0]).toMatchObject({ requireSilentOnly: true });
    });

    it('rejects when no token could be had silently, and a later call succeeds once there is one', async () => {
      const ensure = load();
      mockInitAuth.mockResolvedValueOnce(provider(false));
      await expect(ensure({ requireSilentOnly: true })).rejects.toMatchObject({ code: 'silent_sign_in_failed' });

      mockInitAuth.mockResolvedValueOnce(provider(false, 'token'));
      await expect(ensure({ requireSilentOnly: true })).resolves.toBe('https://bff.test');
    });

    it('does not change a host that leaves it out: no token is no error there', async () => {
      mockInitAuth.mockResolvedValue(provider(false));

      await expect(load()()).resolves.toBe('https://bff.test');

      expect(mockInitAuth.mock.calls[0][0]).not.toHaveProperty('requireSilentOnly');
    });
  });

  it('is exported from the package barrel', () => {
    let barrel!: typeof import('../src/index');
    jest.isolateModules(() => {
      barrel = require('../src/index') as typeof import('../src/index');
    });
    expect(typeof barrel.ensureAuthFromRuntimeConfig).toBe('function');
  });
});
