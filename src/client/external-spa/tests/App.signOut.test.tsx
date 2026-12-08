// Sign-out clears the tab's active customer key along with the realm (spaarke-SPA-external-access-platform-r3 task 041,
// review-fix round). The real App and AppHeader run; MSAL's useMsal is a fake whose logoutRedirect is recorded, and the
// route pages / auth gate are stubs (nothing here reaches the BFF).
import * as React from 'react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';

const h = vi.hoisted(() => ({ logoutRedirect: vi.fn() }));

vi.mock('@azure/msal-react', () => ({
  useMsal: () => ({
    accounts: [{ homeAccountId: 'a', username: 'jane@partner.test', name: 'Jane Partner', tenantId: 'partner' }],
    instance: { logoutRedirect: h.logoutRedirect },
    inProgress: 'none',
  }),
}));
vi.mock('../src/components/AuthGuard', () => ({
  AuthGuard: ({ children }: { children: React.ReactNode }) => children,
}));
vi.mock('../src/pages/WorkspaceHomePage', () => ({ WorkspaceHomePage: () => null }));
vi.mock('../src/pages/DocumentUploadPage', () => ({ DocumentUploadPage: () => null }));
vi.mock('../src/pages/SettingsPage', () => ({ SettingsPage: () => null }));

const CONTOSO = {
  customerKey: 'contoso',
  displayName: 'Contoso',
  bffBaseUrl: 'https://contoso-bff.test',
  bffAppId: 'aaaaaaaa-0000-0000-0000-00000000000a',
};

beforeEach(() => {
  h.logoutRedirect.mockReset();
  localStorage.clear();
  sessionStorage.clear();
});

describe('App sign-out', () => {
  it(
    'clears the stored realm AND the active customer (memory + the tab key), then logs out',
    { timeout: 60000 },
    async () => {
      const selection = await import('../src/auth/backend-selection');
      const realm = await import('../src/auth/realm');
      const { App } = await import('../src/App');

      realm.setStoredRealm('ciam');
      selection.activateBackend('ciam', { ...CONTOSO });
      expect(sessionStorage.getItem('spaarke.ext.activeCustomer')).toBe('contoso');

      render(React.createElement(App, { teamsHost: false }));
      fireEvent.click(await screen.findByRole('button', { name: /Jane Partner/ }));
      fireEvent.click(await screen.findByRole('menuitem', { name: /Sign out/ }));

      expect(h.logoutRedirect).toHaveBeenCalledTimes(1);
      expect(realm.getStoredRealm()).toBeNull();
      expect(() => selection.getActiveBackend()).toThrow(/No backend is active/);
      expect(sessionStorage.getItem('spaarke.ext.activeCustomer')).toBeNull();
      // The remembered customer keys (the picker's list) are deliberately kept.
      expect(JSON.parse(localStorage.getItem('spaarke.ext.knownCustomers') as string)).toEqual(['contoso']);
    }
  );

  // D-59 (#3813): the grid's configuration / metadata cache ends with the session.
  it('clears a primed grid cache: the next read after sign-out fetches again', { timeout: 60000 }, async () => {
    const selection = await import('../src/auth/backend-selection');
    const realm = await import('../src/auth/realm');
    const msalAuth = await import('../src/auth/msal-auth');
    const { gridDataverseClient } = await import('../src/services/gridDataverseClient');
    const { App } = await import('../src/App');

    const metadataFetches: string[] = [];
    vi.stubGlobal(
      'fetch',
      vi.fn(async (url: string) => {
        // Only the grid's metadata reads: the rendered App makes its own calls through the same fetch.
        if (String(url).includes('/api/dataverse/metadata/')) metadataFetches.push(String(url));
        return new Response(JSON.stringify({ primaryIdAttribute: 'id', primaryNameAttribute: 'n', attributes: {} }), {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        });
      })
    );
    msalAuth.setActiveBffTokenAcquirer(async () => 'test-token');
    try {
      realm.setStoredRealm('ciam');
      selection.activateBackend('ciam', { ...CONTOSO });

      // Primed: a second read is a cache hit.
      await gridDataverseClient.retrieveEntityMetadata('sprk_matter');
      await gridDataverseClient.retrieveEntityMetadata('sprk_matter');
      expect(metadataFetches).toHaveLength(1);

      render(React.createElement(App, { teamsHost: false }));
      fireEvent.click(await screen.findByRole('button', { name: /Jane Partner/ }));
      fireEvent.click(await screen.findByRole('menuitem', { name: /Sign out/ }));
      expect(h.logoutRedirect).toHaveBeenCalledTimes(1);

      // The same customer signs in again (the page would have reloaded; here the module state is still alive).
      selection.activateBackend('ciam', { ...CONTOSO });
      await gridDataverseClient.retrieveEntityMetadata('sprk_matter');
      expect(metadataFetches).toHaveLength(2);
    } finally {
      vi.unstubAllGlobals();
    }
  });
});
