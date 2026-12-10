/**
 * #3331 - local mock mode (`VITE_DEV_MOCK=true`) must not start a CIAM sign-in once a grid widget loads.
 *
 * The shared grids read Dataverse through `gridDataverseClient`, whose token came from `acquireActiveBffToken()` with no
 * check of `isDevMockEnabled()`: in mock mode (no MSAL account) that call redirects to the sign-in page. In mock mode a
 * grid read is now answered by the mock responder and never acquires a token, reaches the network or needs an active
 * backend; outside mock mode it acquires exactly as before. The real `BffDataverseClient`, the real mock responder and
 * the real active-backend seam run; the token acquirer and `fetch` are recording fakes.
 */
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

const h = vi.hoisted(() => ({ acquire: vi.fn() }));

vi.mock('../src/auth/msal-auth', async () => {
  const actual = await vi.importActual<typeof import('../src/auth/msal-auth')>('../src/auth/msal-auth');
  return { ...actual, acquireActiveBffToken: h.acquire };
});

import { activateBackend, clearActiveBackend } from '../src/auth/backend-selection';
import { gridDataverseClient } from '../src/services/gridDataverseClient';
import { BffNotFoundError } from '@spaarke/ui-components/services/BffDataverseClient';

const BACKEND = {
  customerKey: 'acme',
  displayName: 'Acme',
  bffBaseUrl: 'https://bff-acme.example.test',
  bffAppId: 'aaaaaaaa-0000-0000-0000-00000000000a',
};

const fetchSpy = vi.fn();

beforeEach(() => {
  h.acquire.mockReset();
  h.acquire.mockResolvedValue('token-for-acme');
  fetchSpy.mockReset();
  fetchSpy.mockImplementation(
    async () => new Response(JSON.stringify({ entities: [], moreRecords: false }), { status: 200 })
  );
  vi.stubGlobal('fetch', fetchSpy);
  sessionStorage.clear();
  localStorage.clear();
  clearActiveBackend();
});
afterEach(() => {
  clearActiveBackend();
  vi.unstubAllEnvs();
  vi.unstubAllGlobals();
});

describe('grid reads in local mock mode (#3331)', () => {
  beforeEach(() => {
    vi.stubEnv('DEV', true);
    vi.stubEnv('VITE_DEV_MOCK', 'true');
  });

  it('must-fire: a grid read acquires no token and makes no network call, with or without an active backend', async () => {
    // no active backend (mock mode may have none configured) ...
    await expect(
      gridDataverseClient.retrieveMultipleRecords('sprk_gridconfiguration', '<fetch><entity name="x"/></fetch>')
    ).resolves.toEqual({ entities: [], moreRecords: false });
    // ... and with one
    activateBackend('ciam', BACKEND);
    await expect(gridDataverseClient.retrieveSavedQueriesForEntity('sprk_matter')).resolves.toEqual([]);
    expect(h.acquire).not.toHaveBeenCalled();
    expect(fetchSpy).not.toHaveBeenCalled();
  });

  it('must-fire: every read of the contract is answered (single reads reject as not-found, never a sign-in)', async () => {
    activateBackend('ciam', BACKEND);
    const id = '3f2c9a10-5b6d-4e7f-8a9b-0c1d2e3f4a5b';
    await expect(gridDataverseClient.retrieveSavedQuery(id)).rejects.toBeInstanceOf(BffNotFoundError);
    await expect(gridDataverseClient.retrieveEntityMetadata('sprk_matter')).rejects.toBeInstanceOf(BffNotFoundError);
    await expect(gridDataverseClient.retrieveRecord('sprk_matter', id)).rejects.toBeInstanceOf(BffNotFoundError);
    expect(h.acquire).not.toHaveBeenCalled();
    expect(fetchSpy).not.toHaveBeenCalled();
  });
});

describe('grid reads outside mock mode', () => {
  it.each([
    ['VITE_DEV_MOCK unset', ''],
    ['VITE_DEV_MOCK=false', 'false'],
    ['a non-exact value', 'TRUE'],
  ])('must-not-fire: %s still acquires the token for the active backend and calls its BFF', async (_label, value) => {
    vi.stubEnv('DEV', true);
    vi.stubEnv('VITE_DEV_MOCK', value);
    activateBackend('ciam', BACKEND);

    await gridDataverseClient.retrieveMultipleRecords('sprk_matter', '<fetch><entity name="sprk_matter"/></fetch>');

    expect(h.acquire).toHaveBeenCalledTimes(1);
    expect(h.acquire.mock.calls[0][0]).toMatchObject({
      plane: 'ciam',
      bffScope: `api://${BACKEND.bffAppId}/user_impersonation`,
    });
    expect(fetchSpy).toHaveBeenCalledTimes(1);
    expect(fetchSpy.mock.calls[0][0]).toBe('https://bff-acme.example.test/api/v1/external/api/dataverse/fetch');
    expect((fetchSpy.mock.calls[0][1] as RequestInit).headers).toMatchObject({
      Authorization: 'Bearer token-for-acme',
    });
  });

  it('must-not-fire: a built bundle given the mock flag (DEV false) still acquires the token', async () => {
    vi.stubEnv('DEV', false);
    vi.stubEnv('VITE_DEV_MOCK', 'true');
    activateBackend('ciam', BACKEND);

    await gridDataverseClient.retrieveMultipleRecords('sprk_matter', '<fetch><entity name="sprk_matter"/></fetch>');

    expect(h.acquire).toHaveBeenCalledTimes(1);
    expect(fetchSpy).toHaveBeenCalledTimes(1);
  });

  it('must-not-fire: with no active backend a real read still fails closed, with no token and no network call', async () => {
    vi.stubEnv('DEV', true);
    vi.stubEnv('VITE_DEV_MOCK', 'false');

    await expect(gridDataverseClient.retrieveSavedQueriesForEntity('sprk_matter')).rejects.toThrow(
      /No backend is active/
    );
    expect(h.acquire).not.toHaveBeenCalled();
    expect(fetchSpy).not.toHaveBeenCalled();
  });
});
