/**
 * R4 D-15 (#2810): the dashboard header draws no button that does nothing ("hide, don't disable"). The dashboard's Tasks
 * icon had no handler; R4 removed To Do from the SPA, so there is no Tasks destination. (The project page's half of this
 * test went with the page, D-53 #3469; the record view's header carries none of those controls.)
 *
 * Must-fire (fails on the old code): the page offers no button named Tasks.
 * Must-not-fire: the dashboard's working Notifications bell stays.
 *
 * Rendered for real: the page. Substituted: the network seams (`/me` hook, project / event / document reads).
 */
import { describe, it, expect, vi, afterEach } from 'vitest';
import { cleanup, render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

vi.mock('../src/api/web-api-client', async () => {
  const actual = await vi.importActual<typeof import('../src/api/web-api-client')>('../src/api/web-api-client');
  return {
    ...actual,
    getProjects: vi.fn().mockResolvedValue({ items: [], truncated: false }),
    getEvents: vi.fn().mockResolvedValue({ items: [], truncated: false }),
    getDocuments: vi.fn().mockResolvedValue({ items: [], truncated: false }),
  };
});

// ONE stable context object, as the real hook returns (its `context` is React state). The page's fetch effects depend on
// `[context]`, so a mock that built a fresh object per render re-ran them on every render (5 fetches instead of 1),
// cancelling the load in flight (D-56, #3719).
const { externalContext } = vi.hoisted(() => ({
  externalContext: {
    context: {
      contactId: 'c-hdr',
      email: 'partner@firm.example',
      projects: [{ projectId: 'p-hdr', accessLevel: 'ViewOnly' }],
    },
    isLoading: false,
    error: null,
    refresh: () => undefined,
  },
}));

vi.mock('../src/hooks/useExternalContext', () => ({
  useExternalContext: () => externalContext,
}));

vi.mock('../src/services/gridDataverseClient', async () => (await import('./documentsGridHarness')).gridClientModule());

import { OutsideCounselDashboard } from '../src/pages/OutsideCounselDashboard';
import { getDocuments, getEvents } from '../src/api/web-api-client';

afterEach(cleanup);

describe('OutsideCounselDashboard header', () => {
  it('draws no Tasks button, and keeps the working Notifications bell', async () => {
    render(
      <FluentProvider theme={webLightTheme}>
        <MemoryRouter>
          <OutsideCounselDashboard />
        </MemoryRouter>
      </FluentProvider>
    );
    expect(await screen.findByRole('heading', { level: 1, name: 'My Workspace' })).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Tasks' })).toBeNull();
    // Must-not-fire: the bell opens a popover of the user's notifications, so it stays.
    expect(screen.getByRole('button', { name: /Notifications/ })).toBeTruthy();
    // One load per list, once the page has settled: a re-render loop that re-ran the fetch effects (see `externalContext`
    // above) shows up here.
    await screen.findByText(/No documents found across your projects/, undefined, { timeout: 12000 });
    expect(getDocuments).toHaveBeenCalledTimes(1);
    expect(getEvents).toHaveBeenCalledTimes(1);
  });
});
