/**
 * unified-access-control-r2 task 105 (verifier F3) — the dashboard's Recent Activity, Upcoming and My Documents
 * sections never claim "nothing" when the BFF flagged a list as cut short or unreadable; the document count is a lower
 * bound ("N+") when a list was cut. Rendered for real; only the network seam (web-api-client) and the context hook's
 * data source are substituted.
 */
import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

const { getEvents, getDocuments } = vi.hoisted(() => ({ getEvents: vi.fn(), getDocuments: vi.fn() }));

vi.mock('../src/api/web-api-client', async () => {
  const actual = await vi.importActual<typeof import('../src/api/web-api-client')>('../src/api/web-api-client');
  return {
    ...actual,
    getProjects: vi.fn().mockResolvedValue({
      items: [{ sprk_projectid: 'p-1', sprk_name: 'Alpha Merger', sprk_referencenumber: 'PRJ-1' }],
      truncated: false,
    }),
    getEvents,
    getDocuments,
  };
});

// The context object is ONE stable value, as the real hook returns (its `context` is React state, so its identity only
// changes when a fetch lands). The page's three data effects depend on `[context]`: a mock that built a fresh object on
// every render made every render re-run them (the dashboard fetched 5 times instead of once), cancelling the in-flight
// load each time, so a case settled only if the re-render loop happened to quiesce in time. Under a loaded runner it
// did not, and the case waited out its timeout (D-56, #3719).
const { externalContext } = vi.hoisted(() => ({
  externalContext: {
    context: {
      contactId: 'c-1',
      email: 'counsel@firm-a.example',
      projects: [{ projectId: 'p-1', accessLevel: 'ViewOnly' }],
    },
    isLoading: false,
    error: null,
    refresh: () => undefined,
  },
}));

vi.mock('../src/hooks/useExternalContext', () => ({
  useExternalContext: () => externalContext,
}));

import { OutsideCounselDashboard } from '../src/pages/OutsideCounselDashboard';

/** Load-tolerant waits: other suites and sessions share this runner (a 1 s default timed out under load). */
const WAIT = { timeout: 12000 };
const SLOW = 30000;

function renderDashboard(): void {
  render(
    <FluentProvider theme={webLightTheme}>
      <MemoryRouter>
        <OutsideCounselDashboard />
      </MemoryRouter>
    </FluentProvider>
  );
}

const EMPTY_STATES = /No recent activity found|No upcoming events or tasks|No documents found across your projects/;

beforeEach(() => {
  getEvents.mockReset();
  getDocuments.mockReset();
});

describe('OutsideCounselDashboard — cut-short and unreadable lists', { timeout: SLOW }, () => {
  it('an empty list the BFF flagged truncated says it could not be loaded — never "no activity / no documents"', async () => {
    getEvents.mockResolvedValue({ items: [], truncated: true });
    getDocuments.mockResolvedValue({ items: [], truncated: true });
    renderDashboard();

    // Recent Activity, Upcoming and My Documents each say so.
    await waitFor(() => expect(screen.getAllByText(/could not be loaded just now/)).toHaveLength(3), WAIT);
    expect(screen.queryByText(EMPTY_STATES)).toBeNull();
  });

  it('a read that throws is shown as could-not-be-loaded, not as an empty list', async () => {
    getEvents.mockRejectedValue(new Error('network'));
    getDocuments.mockRejectedValue(new Error('network'));
    renderDashboard();

    await waitFor(() => expect(screen.getAllByText(/could not be loaded just now/)).toHaveLength(3), WAIT);
    expect(screen.queryByText(EMPTY_STATES)).toBeNull();
  });

  it('a COMPLETE empty list keeps its empty states and shows no notice', async () => {
    getEvents.mockResolvedValue({ items: [], truncated: false });
    getDocuments.mockResolvedValue({ items: [], truncated: false });
    renderDashboard();

    expect(await screen.findByText(/No documents found across your projects/, undefined, WAIT)).toBeTruthy();
    expect(await screen.findByText(/No recent activity found/, undefined, WAIT)).toBeTruthy();
    expect(screen.queryByTestId('truncated-list-notice')).toBeNull();
    // One load per list: a re-render loop that re-ran the fetch effects (see `externalContext` above) shows up here.
    expect(getDocuments).toHaveBeenCalledTimes(1);
    expect(getEvents).toHaveBeenCalledTimes(1);
  });

  it('a cut-short document list shows its count as a lower bound ("N+")', async () => {
    getEvents.mockResolvedValue({ items: [], truncated: false });
    getDocuments.mockResolvedValue({
      items: Array.from({ length: 12 }, (_, i) => ({ sprk_documentid: `d-${i}`, sprk_name: `Doc ${i}` })),
      truncated: true,
    });
    renderDashboard();

    expect(await screen.findByText('My Documents (12+)', undefined, WAIT)).toBeTruthy();
    // findBy, not getBy (as in the complete-list case below): the heading's count can render while the section still
    // shows its spinner, so the "Showing" line may come a tick later.
    expect(await screen.findByText(/Showing 10 of more than 12 documents/, undefined, WAIT)).toBeTruthy();
  });

  it('a complete document list shows its exact count', async () => {
    getEvents.mockResolvedValue({ items: [], truncated: false });
    getDocuments.mockResolvedValue({
      items: Array.from({ length: 12 }, (_, i) => ({ sprk_documentid: `d-${i}`, sprk_name: `Doc ${i}` })),
      truncated: false,
    });
    renderDashboard();

    expect(await screen.findByText('My Documents (12)', undefined, WAIT)).toBeTruthy();
    // findBy, not getBy: under a loaded runner the "Showing" line can render a tick after the heading.
    expect(await screen.findByText(/Showing 10 of 12 documents/, undefined, WAIT)).toBeTruthy();
  });
});
