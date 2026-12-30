/**
 * The auth + theme bootstrap the non-wizard code pages share (#3052, first extracted as `_ebilling-shared/codePageBootstrap` in #2965):
 * the SEQUENCE (ADR-028: the page's own `ensureAuthInitialized` runs after its `setRuntimeConfig`, before the page renders), the tenant
 * fallback, and the hook's ready / error / retry states.
 *
 * `@spaarke/auth` entry points, Application Insights and the Navigator side pane are mocked: what is asserted is the order and the states.
 */

import { renderHook, waitFor, act } from '@testing-library/react';

const mockEnsureNavigator = jest.fn();
const mockInitAppInsights = jest.fn();
jest.mock('../ensureNavigatorSidePane', () => ({
  ensureNavigatorSidePane: () => mockEnsureNavigator(),
}));
jest.mock('../../services/AppInsightsService', () => ({
  AppInsightsService: { initializeFromRuntime: (...a: unknown[]) => mockInitAppInsights(...a) },
}));

const mockResolveRuntimeConfig = jest.fn();
const mockGetTenantId = jest.fn();
jest.mock('@spaarke/auth', () => ({
  resolveRuntimeConfig: () => mockResolveRuntimeConfig(),
  getAuthProvider: () => ({ getTenantId: () => mockGetTenantId() }),
  getTelemetryConnectionString: jest.fn(),
}));

import { bootstrapCodePageAuth, useCodePageBootstrap } from '../codePageBootstrap';

const config = { bffBaseUrl: 'https://bff.example', tenantId: 'tenant-1' } as never;

beforeEach(() => {
  jest.clearAllMocks();
  jest.spyOn(console, 'warn').mockImplementation(() => undefined);
});

afterEach(() => {
  jest.restoreAllMocks();
});

describe('bootstrapCodePageAuth', () => {
  it('sets the runtime config BEFORE it initialises auth, and starts Application Insights', async () => {
    mockResolveRuntimeConfig.mockResolvedValue(config);
    const order: string[] = [];
    const setRuntimeConfig = jest.fn(() => void order.push('setRuntimeConfig'));
    const ensureAuthInitialized = jest.fn(async () => void order.push('ensureAuthInitialized'));

    await bootstrapCodePageAuth({ setRuntimeConfig, ensureAuthInitialized });

    expect(order).toEqual(['setRuntimeConfig', 'ensureAuthInitialized']);
    expect(mockInitAppInsights).toHaveBeenCalledTimes(1);
    expect(mockGetTenantId).not.toHaveBeenCalled(); // the config already names the tenant
  });

  it("falls back to the signed-in user's tenant when the config has none", async () => {
    mockResolveRuntimeConfig.mockResolvedValue({ bffBaseUrl: 'https://bff.example', tenantId: '' });
    mockGetTenantId.mockResolvedValue('tenant-from-token');
    const setRuntimeConfig = jest.fn();

    await bootstrapCodePageAuth({ setRuntimeConfig, ensureAuthInitialized: async () => undefined });

    expect(setRuntimeConfig).toHaveBeenCalledTimes(2);
    expect(setRuntimeConfig).toHaveBeenLastCalledWith({
      bffBaseUrl: 'https://bff.example',
      tenantId: 'tenant-from-token',
    });
  });

  it('keeps the config as it was when no tenant can be resolved', async () => {
    mockResolveRuntimeConfig.mockResolvedValue({ bffBaseUrl: 'https://bff.example', tenantId: '' });
    mockGetTenantId.mockResolvedValue('');
    const setRuntimeConfig = jest.fn();

    await bootstrapCodePageAuth({ setRuntimeConfig, ensureAuthInitialized: async () => undefined });

    expect(setRuntimeConfig).toHaveBeenCalledTimes(1);
  });

  it('rejects when auth cannot be initialised (the page fails closed)', async () => {
    mockResolveRuntimeConfig.mockResolvedValue(config);
    await expect(
      bootstrapCodePageAuth({
        setRuntimeConfig: jest.fn(),
        ensureAuthInitialized: async () => Promise.reject(new Error('no sso')),
      })
    ).rejects.toThrow('no sso');
  });

  it('rejects when the runtime config cannot be resolved, before it touches the page config or auth', async () => {
    mockResolveRuntimeConfig.mockRejectedValue(new Error('no config'));
    const setRuntimeConfig = jest.fn();
    const ensureAuthInitialized = jest.fn(async () => undefined);

    await expect(bootstrapCodePageAuth({ setRuntimeConfig, ensureAuthInitialized })).rejects.toThrow('no config');
    expect(setRuntimeConfig).not.toHaveBeenCalled();
    expect(ensureAuthInitialized).not.toHaveBeenCalled();
  });
});

describe('useCodePageBootstrap', () => {
  const deps = () => ({ setRuntimeConfig: jest.fn(), ensureAuthInitialized: jest.fn(async () => undefined) });

  it('becomes ready once auth is initialised', async () => {
    mockResolveRuntimeConfig.mockResolvedValue(config);
    const d = deps();
    const { result } = renderHook(() => useCodePageBootstrap({ label: 'Test', ...d }));
    expect(result.current.ready).toBe(false);
    await waitFor(() => expect(result.current.ready).toBe(true));
    expect(result.current.bootstrapError).toBeNull();
    expect(d.ensureAuthInitialized).toHaveBeenCalledTimes(1);
  });

  it('shows the failure and retries on request, never becoming ready while auth fails', async () => {
    mockResolveRuntimeConfig.mockResolvedValue(config);
    const d = deps();
    d.ensureAuthInitialized.mockRejectedValueOnce(new Error('no sso'));
    const { result } = renderHook(() => useCodePageBootstrap({ label: 'Test', ...d }));
    await waitFor(() => expect(result.current.bootstrapError).toBeInstanceOf(Error));
    expect(result.current.ready).toBe(false);
    expect(console.warn).toHaveBeenCalledWith('[Test] Auth bootstrap failed - page unavailable:', expect.any(Error));

    act(() => result.current.retry());
    await waitFor(() => expect(result.current.ready).toBe(true));
    expect(result.current.bootstrapError).toBeNull();
    expect(d.ensureAuthInitialized).toHaveBeenCalledTimes(2);
  });

  it('does not re-run the bootstrap when the caller passes inline lambdas that change identity on every render', async () => {
    mockResolveRuntimeConfig.mockResolvedValue(config);
    const ensure = jest.fn(async () => undefined);
    const { result, rerender } = renderHook(() =>
      useCodePageBootstrap({ label: 'Test', setRuntimeConfig: () => undefined, ensureAuthInitialized: () => ensure() })
    );
    await waitFor(() => expect(result.current.ready).toBe(true));
    rerender();
    rerender();
    await act(async () => undefined);
    expect(ensure).toHaveBeenCalledTimes(1);
    expect(mockResolveRuntimeConfig).toHaveBeenCalledTimes(1);
    expect(result.current.ready).toBe(true);
  });

  it('does not start auth when the page is not enabled (an unsaved or foreign record)', async () => {
    const d = deps();
    const { result } = renderHook(() => useCodePageBootstrap({ label: 'Test', enabled: false, ...d }));
    await act(async () => undefined);
    expect(result.current.ready).toBe(false);
    expect(mockResolveRuntimeConfig).not.toHaveBeenCalled();
    expect(d.ensureAuthInitialized).not.toHaveBeenCalled();
  });

  it('does not register the Navigator side pane unless the page asks for it', async () => {
    mockResolveRuntimeConfig.mockResolvedValue(config);
    const { result } = renderHook(() => useCodePageBootstrap({ label: 'Test', ...deps() }));
    await waitFor(() => expect(result.current.ready).toBe(true));
    expect(mockEnsureNavigator).not.toHaveBeenCalled();
  });

  it('registers the Navigator side pane when the page asks for it', async () => {
    mockResolveRuntimeConfig.mockResolvedValue(config);
    const { result } = renderHook(() => useCodePageBootstrap({ label: 'Test', registerNavigator: true, ...deps() }));
    await waitFor(() => expect(result.current.ready).toBe(true));
    expect(mockEnsureNavigator).toHaveBeenCalledTimes(1);
  });
});
