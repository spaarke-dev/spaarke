/**
 * R4 D-15 (#2810): the project page header and the dashboard header draw no button that does nothing ("hide, don't
 * disable"). The project header's Send email / Tasks / Notifications / AI Assistant icons and the dashboard's Tasks icon had
 * no handler; R4 removed To Do from the SPA, so there is no Tasks destination.
 *
 * Must-fire (fails on the old code): neither page offers a button named for one of the dead controls.
 * Must-not-fire: the working controls stay: the project page's tabs, and the dashboard's working Notifications bell.
 *
 * Rendered for real: the pages. Substituted: the network seams (project read, `/me` hook, event / document reads).
 */
import { describe, it, expect, vi, afterEach } from 'vitest';
import { cleanup, render, screen } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

vi.mock('../src/api/web-api-client', async () => {
  const actual = await vi.importActual<typeof import('../src/api/web-api-client')>('../src/api/web-api-client');
  return {
    ...actual,
    getProjectById: vi.fn().mockResolvedValue({
      sprk_projectid: 'p-hdr',
      sprk_name: 'Project Header',
      sprk_referencenumber: 'PRJ-HDR',
      sprk_status: 1,
      sprk_issecure: false,
    }),
    getProjects: vi.fn().mockResolvedValue({ items: [], truncated: false }),
    getEvents: vi.fn().mockResolvedValue({ items: [], truncated: false }),
    getDocuments: vi.fn().mockResolvedValue({ items: [], truncated: false }),
  };
});

vi.mock('../src/hooks/useExternalContext', () => ({
  useExternalContext: () => ({
    context: {
      contactId: 'c-hdr',
      email: 'partner@firm.example',
      projects: [{ projectId: 'p-hdr', accessLevel: 'ViewOnly' }],
    },
    isLoading: false,
    error: null,
    refresh: vi.fn(),
  }),
}));

vi.mock('../src/services/gridDataverseClient', async () => (await import('./documentsGridHarness')).gridClientModule());

import { ProjectPage } from '../src/pages/ProjectPage';
import { OutsideCounselDashboard } from '../src/pages/OutsideCounselDashboard';

const DEAD_CONTROLS = ['Send email', 'Tasks', 'Notifications', 'AI Assistant'];

afterEach(cleanup);

describe('ProjectPage header', () => {
  it('draws no Send email / Tasks / Notifications / AI Assistant button (they did nothing)', async () => {
    render(
      <FluentProvider theme={webLightTheme}>
        <MemoryRouter initialEntries={['/project/p-hdr']}>
          <Routes>
            <Route path="/project/:id" element={<ProjectPage />} />
          </Routes>
        </MemoryRouter>
      </FluentProvider>
    );
    // The page has loaded once the project's reference number is the title.
    expect(await screen.findByRole('heading', { level: 1, name: 'PRJ-HDR' })).toBeTruthy();
    for (const name of DEAD_CONTROLS) {
      expect(screen.queryByRole('button', { name })).toBeNull();
    }
    // Must-not-fire: the working controls are still there.
    expect(screen.getByRole('tab', { name: 'Overview' })).toBeTruthy();
    expect(screen.getByRole('tab', { name: 'Calendar' })).toBeTruthy();
  });
});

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
  });
});
