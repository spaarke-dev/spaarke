// R4 D-53 (#3469): the standalone Project page is retired, so the upload page's way back to the project (the wizard's
// close and the breadcrumb's "Project" link) is the project's record view on the workspace: `/?record=project:{id}`, not
// `/project/{id}`. Must-fire: a project upload goes back to the record link, both ways. Must-not-fire: a matter or work
// assignment upload (no project) goes home with no `record` parameter, and no link ever names `/project/`.
import * as React from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

vi.mock('@microsoft/teams-js', () => ({
  app: {
    initialize: vi.fn(),
    getContext: vi.fn(),
    notifyAppLoaded: vi.fn(),
    notifySuccess: vi.fn(),
    notifyFailure: vi.fn(),
  },
  nestedAppAuth: { isNAAChannelRecommended: vi.fn(() => false) },
  authentication: { getAuthToken: vi.fn() },
}));
vi.mock('@azure/msal-react', () => ({
  useMsal: () => ({ instance: { loginRedirect: vi.fn() }, accounts: [], inProgress: 'none' }),
}));

import { DocumentUploadPage } from '../src/pages/DocumentUploadPage';

const ID = '3f2c9a10-5b6d-4e7f-8a9b-0c1d2e3f4a5b';
const SLOW = { timeout: 60000 };

const Where: React.FC = () => {
  const location = useLocation();
  return <p data-testid="where">{`${location.pathname}${location.search}`}</p>;
};

function renderUpload(search: string): void {
  render(
    <FluentProvider theme={webLightTheme}>
      <MemoryRouter initialEntries={[`/upload${search}`]}>
        <Routes>
          <Route path="/upload" element={<DocumentUploadPage />} />
          <Route path="*" element={<Where />} />
        </Routes>
      </MemoryRouter>
    </FluentProvider>
  );
}

afterEach(cleanup);

describe('upload page: back to the record view, not the retired project page', () => {
  it(
    'a project upload: the breadcrumb links to /?record=project:{id}',
    async () => {
      renderUpload(`?entityType=sprk_project&entityId=${ID.toUpperCase()}`);
      const link = await screen.findByRole('link', { name: 'Project' });
      expect(link.getAttribute('href')).toBe(`/?record=project:${ID}`);
      expect(document.querySelector('a[href^="/project/"]')).toBeNull();
    },
    SLOW
  );

  it(
    'a project upload: closing the wizard goes to /?record=project:{id}',
    async () => {
      renderUpload(`?entityType=sprk_project&entityId=${ID}`);
      fireEvent.click(await screen.findByRole('button', { name: 'Cancel' }));
      await waitFor(() => expect(screen.getByTestId('where').textContent).toBe(`/?record=project:${ID}`));
    },
    SLOW
  );

  it(
    'must-not-fire: a matter upload has no project link, and closing goes home with no record parameter',
    async () => {
      renderUpload(`?entityType=sprk_matter&entityId=${ID}`);
      await screen.findByRole('navigation', { name: 'Breadcrumb' });
      expect(screen.queryByRole('link', { name: 'Project' })).toBeNull();
      fireEvent.click(await screen.findByRole('button', { name: 'Cancel' }));
      await waitFor(() => expect(screen.getByTestId('where').textContent).toBe('/'));
    },
    SLOW
  );
});
