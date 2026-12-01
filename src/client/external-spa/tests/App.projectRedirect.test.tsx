// R4 D-53 (#3469): the standalone Project page is retired; `/project/{id}` redirects to the R4 record view.
//
// The real App routes run (the home, upload and settings pages are stubs, MSAL is a fake, AuthGuard passes children).
// The shell's shared opener (`useOpenRecord`) is a spy: what is asserted is the address the route ends at and the target
// the real `RecordDeepLink` hands the opener - the same path a `?record=project:{id}` link takes.
//
//   must-fire:      a project link with a GUID ends at `/` with its other query kept and exactly one `record`
//                   parameter, and the opener receives `{ entityName: 'sprk_project', recordId }` (lowercase).
//   must-not-fire:  an id that is not a GUID shows the app's 404 view, opens nothing and reads nothing.
import * as React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen, waitFor } from '@testing-library/react';

vi.setConfig({ testTimeout: 60000 });

const h = vi.hoisted(() => ({ openRecord: vi.fn() }));

vi.mock('@azure/msal-react', () => ({
  useMsal: () => ({
    accounts: [{ homeAccountId: 'a', username: 'jane@partner.test', name: 'Jane Partner', tenantId: 'partner' }],
    instance: { logoutRedirect: vi.fn() },
    inProgress: 'none',
  }),
}));
vi.mock('../src/components/AuthGuard', () => ({
  AuthGuard: ({ children }: { children: React.ReactNode }) => children,
}));
vi.mock('../src/components/detail/RecordOpener', () => ({
  RecordOpenerProvider: ({ children }: { children: React.ReactNode }) => children,
  useOpenRecord: () => h.openRecord,
}));
vi.mock('../src/pages/WorkspaceHomePage', () => ({
  WorkspaceHomePage: () => React.createElement('p', null, 'HOME-STUB'),
}));
vi.mock('../src/pages/DocumentUploadPage', () => ({
  DocumentUploadPage: () => React.createElement('p', null, 'UPLOAD-STUB'),
}));
vi.mock('../src/pages/SettingsPage', () => ({ SettingsPage: () => React.createElement('p', null, 'SETTINGS-STUB') }));

const ID = '00000000-0000-4000-8000-0000000000AB';
let fetchSpy: ReturnType<typeof vi.fn<(url: unknown) => Promise<never>>>;

beforeEach(() => {
  localStorage.clear();
  sessionStorage.clear();
  h.openRecord.mockReset();
  fetchSpy = vi.fn(() => Promise.reject(new Error('unexpected fetch')));
  vi.stubGlobal('fetch', fetchSpy);
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  window.history.pushState({}, '', '/');
});

async function visit(url: string): Promise<void> {
  window.history.pushState({}, '', url);
  const { App } = await import('../src/App');
  render(React.createElement(App, { teamsHost: false }));
}

describe('/project/{id} redirects to the record view', () => {
  it('a GUID id: ends at `/` with customer kept and ONE record parameter; the opener gets the project', async () => {
    await visit(`/project/${ID}?customer=acme`);

    await waitFor(() => expect(h.openRecord).toHaveBeenCalledTimes(1));
    expect(h.openRecord.mock.calls[0][0]).toEqual({ entityName: 'sprk_project', recordId: ID.toLowerCase() });
    expect(window.location.pathname).toBe('/');
    const params = new URLSearchParams(window.location.search);
    expect(params.get('customer')).toBe('acme');
    expect(params.getAll('record')).toEqual([`project:${ID.toLowerCase()}`]);
    expect(await screen.findByText('HOME-STUB')).toBeTruthy();
    expect(screen.queryByText('Page not found')).toBeNull();
  });

  it('an existing `record` parameter is replaced, not added to', async () => {
    await visit(`/project/${ID}?record=matter:00000000-0000-4000-8000-000000000001&customer=acme`);

    // The deep link does nothing on `/project/{id}`: the stray matter is never opened, not even for a moment. The opener is
    // called exactly once, with the project the redirect names.
    await waitFor(() => expect(h.openRecord).toHaveBeenCalledTimes(1));
    await new Promise(resolve => setTimeout(resolve, 100));
    expect(h.openRecord).toHaveBeenCalledTimes(1);
    expect(h.openRecord.mock.calls[0][0]).toEqual({ entityName: 'sprk_project', recordId: ID.toLowerCase() });
    const params = new URLSearchParams(window.location.search);
    expect(params.getAll('record')).toEqual([`project:${ID.toLowerCase()}`]);
    expect(params.get('customer')).toBe('acme');
  });

  it('must-not-fire: `?record=` on `/` still opens that record (the deep link is unchanged off the project route)', async () => {
    const MATTER = '00000000-0000-4000-8000-000000000001';
    await visit(`/?record=matter:${MATTER}&customer=acme`);

    await waitFor(() => expect(h.openRecord).toHaveBeenCalledTimes(1));
    expect(h.openRecord.mock.calls[0][0]).toEqual({ entityName: 'sprk_matter', recordId: MATTER });
  });

  it('must-not-fire: an id that is not a GUID shows the 404 view, opens nothing and calls no API', async () => {
    await visit('/project/not-a-guid?customer=acme');

    expect(await screen.findByText('Page not found')).toBeTruthy();
    expect(screen.getByRole('button', { name: /Back to my workspace/ })).toBeTruthy();
    expect(screen.queryByText('HOME-STUB')).toBeNull();
    // Give an effect a chance to fire; nothing may.
    await new Promise(resolve => setTimeout(resolve, 100));
    expect(h.openRecord).not.toHaveBeenCalled();
    expect(window.location.pathname).toBe('/project/not-a-guid');
    expect(fetchSpy.mock.calls.map(([url]) => String(url)).filter(url => url.includes('/api/'))).toEqual([]);
  });
});
