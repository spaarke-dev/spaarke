/**
 * D-57 (#3734) — the workspace Documents grid also lists the documents of the caller's OWN service requests (BFF: the documents
 * module's per-request scope dimension, which returns `sprk_relatedservicerequest` only for such a row). Such a row names no
 * project, matter or work assignment, so the module's record read is not how it opens: it opens as it does from the request's
 * own Documents section (#3713), read through the request's document list, with no Copy link, and Download / Preview through
 * the request's route.
 *
 * What runs for real: `createGridWidgetBody` (the row-open handler), `RecordTemplateModal` and the document template's
 * sections and actions. What is substituted: the shared grid wrapper (`ExternalDataGrid`, a stand-in that reports the rows and
 * opens one, the pattern of GridWidgetBody.hostCommands.test.tsx), the network seam (`bffApiCall`, `bffApiBlob`) and jsdom's
 * missing layout.
 *
 * Must-fire: a request-only row opens through the request's list (never the module record read), offers no Copy link, and
 * downloads through the request's route; paging onto it from another row does the same. Must-not-fire: a matter row (even one
 * that also names the caller's request) keeps the module read, the Copy link and the matter's route.
 */
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

const h = vi.hoisted(() => ({ bffApiCall: vi.fn(), bffApiBlob: vi.fn() }));

vi.mock('@spaarke/ui-components/utils/themeStorage', () => ({
  resolveCodePageTheme: () => null,
  setupCodePageThemeListener: () => () => undefined,
}));
vi.mock('../src/services/gridDataverseClient', () => ({ gridDataverseClient: {} }));

vi.mock('../src/auth/bff-client', async () => {
  const actual = await vi.importActual<typeof import('../src/auth/bff-client')>('../src/auth/bff-client');
  return {
    ...actual,
    bffApiCall: h.bffApiCall,
    bffApiBlob: h.bffApiBlob,
    getExternalUserContext: () => h.bffApiCall('/api/v1/external/me'),
  };
});

interface FakeGridProps {
  onRecordsLoaded?: (records: ReadonlyArray<Record<string, unknown>>) => void;
  onRecordOpen?: (id: string, record: Record<string, unknown>, ctx: Record<string, unknown>) => void;
}

const grid = vi.hoisted(() => ({ rows: [] as Array<Record<string, unknown>> }));

vi.mock('../src/widgets/ExternalDataGrid', async () => {
  const R = await import('react');
  return {
    ExternalDataGrid: ({ onRecordsLoaded, onRecordOpen }: FakeGridProps) => {
      R.useEffect(() => onRecordsLoaded?.(grid.rows), [onRecordsLoaded]);
      return R.createElement(
        'div',
        { 'data-testid': 'fake-grid' },
        grid.rows.map(row =>
          R.createElement(
            'button',
            {
              key: String(row.sprk_documentid),
              type: 'button',
              onClick: () =>
                onRecordOpen?.(String(row.sprk_documentid), row, {
                  configId: 'documents',
                  entityName: 'sprk_document',
                  selectedIds: [],
                }),
            },
            `open ${String(row.sprk_documentname)}`
          )
        )
      );
    },
  };
});

import { createGridWidgetBody } from '../src/widgets/GridWidgetBody';
import { installLayout, uninstallLayout } from './jsdomLayout';

// ---------------------------------------------------------------------------
// Fixtures
// ---------------------------------------------------------------------------

const guid = (n: number): string => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
const ME = guid(7);
const REQUEST = guid(301);
const MATTER = guid(201);
const REQUEST_DOC = guid(901);
const MATTER_DOC = guid(902);
const SLOW = { timeout: 60000 };
const WAIT = { timeout: 12000 };

const requestRef = { id: REQUEST, logicalName: 'sprk_servicerequest', name: 'Request name' };
const matterRef = { id: MATTER, logicalName: 'sprk_matter', name: 'Matter name' };

/** The grid's rows as the module fetch returns them (lookups as entity references). */
const MATTER_ROW = {
  sprk_documentid: MATTER_DOC,
  sprk_documentname: 'Matter.pdf',
  sprk_matter: matterRef,
  // Also on the caller's own request: a typed parent still decides how it opens.
  sprk_relatedservicerequest: requestRef,
};
const REQUEST_ROW = {
  sprk_documentid: REQUEST_DOC,
  sprk_documentname: 'Request.pdf',
  sprk_project: null,
  sprk_matter: null,
  sprk_workassignment: null,
  sprk_relatedservicerequest: requestRef,
};

const requestContent = `/api/v1/external/servicerequests/${REQUEST}/documents/${REQUEST_DOC}/content`;
const matterContent = `/api/v1/external/matters/${MATTER}/documents/${MATTER_DOC}/content`;

const moduleReadsOf = (entity: string): number =>
  h.bffApiCall.mock.calls.filter(c => {
    if (!String(c[0]).endsWith('/api/dataverse/fetch')) return false;
    const body = JSON.parse(String((c[1] as RequestInit | undefined)?.body ?? '{}')) as { entityName?: string };
    return body.entityName === entity;
  }).length;

const listReadsOf = (root: string, id: string): number =>
  h.bffApiCall.mock.calls.filter(c => new RegExp(`/${root}/${id}/documents(\\?|$)`).test(String(c[0]))).length;

function installNet(): void {
  h.bffApiCall.mockReset();
  h.bffApiBlob.mockReset();
  h.bffApiBlob.mockResolvedValue(new Blob(['%PDF-1.4'], { type: 'application/pdf' }));
  h.bffApiCall.mockImplementation(async (path: string, options?: RequestInit) => {
    if (path === '/api/v1/external/me') return { contactId: ME, email: 'me@example.test', projects: [] };
    if (path.endsWith('/api/dataverse/fetch')) {
      const body = JSON.parse(String(options?.body)) as { entityName: string; fetchXml: string };
      const id = /operator="eq" value="([^"]+)"/.exec(body.fetchXml)?.[1] ?? '';
      // The module record read: the matter's document, with its matter link. Anything else: no row.
      return body.entityName === 'sprk_document' && id === MATTER_DOC
        ? {
            entities: [
              {
                sprk_documentid: id,
                sprk_documentname: 'Matter.pdf',
                sprk_filetype: 'PDF',
                hasFile: true,
                sprk_matter: matterRef,
              },
            ],
            moreRecords: false,
          }
        : { entities: [], moreRecords: false };
    }
    if (new RegExp(`/servicerequests/${REQUEST}/documents(\\?|$)`).test(path))
      return {
        value: [
          {
            sprk_documentid: REQUEST_DOC,
            sprk_name: 'Request.pdf',
            sprk_documenttype: 'Agreement',
            createdon: '2026-03-01T10:00:00Z',
            hasFile: true,
          },
        ],
        canCreate: true,
      };
    return { value: [], canCreate: false };
  });
}

const settle = (ms = 60): Promise<void> =>
  act(async () => void (await new Promise(resolve => setTimeout(resolve, ms))));

beforeEach(() => {
  installLayout();
  localStorage.clear();
  installNet();
  grid.rows = [MATTER_ROW, REQUEST_ROW];
  Object.assign(window.URL, { createObjectURL: vi.fn(() => 'blob:test'), revokeObjectURL: vi.fn() });
  vi.spyOn(console, 'error').mockImplementation(() => undefined);
});

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  uninstallLayout();
});

const Body = createGridWidgetBody('3af4102c-1092-f111-b8dc-7ced8ddc4a05');

async function openRow(name: string): Promise<HTMLElement> {
  render(
    <FluentProvider theme={webLightTheme}>
      <Body title="Documents" />
    </FluentProvider>
  );
  await settle();
  fireEvent.click(screen.getByRole('button', { name: `open ${name}` }));
  const dialog = await screen.findByRole('dialog', { name: `Document ${name}` }, WAIT);
  await within(dialog).findByTestId('record-template-columns', undefined, WAIT);
  await settle(350);
  return dialog;
}

const downloads = (): string[] => h.bffApiBlob.mock.calls.filter(c => c[1] === undefined).map(c => String(c[0]));

// ---------------------------------------------------------------------------
// Must-fire: a row listed only through the caller's own request
// ---------------------------------------------------------------------------

describe("Documents grid: a row listed only through the caller's own service request (D-57)", () => {
  it(
    "opens through the request's document list (no module record read), offers no Copy link, and downloads through the request's route",
    async () => {
      const dialog = await openRow('Request.pdf');
      expect(within(dialog).queryByText(/don.t have access/i)).toBeNull();
      expect(within(dialog).getAllByText('Agreement').length).toBeGreaterThan(0);
      expect(moduleReadsOf('sprk_document')).toBe(0);
      expect(listReadsOf('servicerequests', REQUEST)).toBeGreaterThanOrEqual(1);
      expect(within(dialog).queryByTestId('record-action-copyLink')).toBeNull();

      const bar = within(dialog).getByTestId('record-command-bar');
      fireEvent.click(await within(bar).findByRole('button', { name: 'Download' }, WAIT));
      await waitFor(() => expect(downloads()).toEqual([requestContent]), WAIT);
      expect(h.bffApiBlob.mock.calls.every(c => String(c[0]) === requestContent)).toBe(true);
    },
    SLOW
  );

  it(
    'paging onto it from a matter row reads it through the request list and hides Copy link',
    async () => {
      const dialog = await openRow('Matter.pdf');
      expect(within(dialog).getByTestId('record-action-copyLink')).toBeTruthy();
      fireEvent.click(within(dialog).getByRole('button', { name: 'Next record' }));
      await waitFor(() => expect(within(dialog).getAllByText('Agreement').length).toBeGreaterThan(0), WAIT);
      await settle(200);
      expect(listReadsOf('servicerequests', REQUEST)).toBeGreaterThanOrEqual(1);
      expect(moduleReadsOf('sprk_document')).toBe(1); // the matter row's read only
      expect(within(dialog).queryByTestId('record-action-copyLink')).toBeNull();
    },
    SLOW
  );
});

// ---------------------------------------------------------------------------
// D-57 gate check: no Delete is derived from the request path
// ---------------------------------------------------------------------------

describe("Documents grid: the caller's own upload on their own request (D-57 gate)", () => {
  it(
    'offers no Delete, even though the caller created it and the request list says canDelete',
    async () => {
      // The caller's own upload: the creator stamp is theirs on the grid row and on the request list's row, and the request
      // route answers canDelete: true. The workspace grid and the document record offer no Delete for any row (no row action,
      // no delete host for a document), so no Delete can come from the request path (uac-r2 ruling: read-only).
      grid.rows = [{ ...REQUEST_ROW, sprk_createdbycontact: { id: ME, logicalName: 'contact', name: null } }];
      h.bffApiCall.mockImplementation(async (path: string) => {
        if (path === '/api/v1/external/me') return { contactId: ME, email: 'me@example.test', projects: [] };
        if (new RegExp(`/servicerequests/${REQUEST}/documents(\\?|$)`).test(path))
          return {
            value: [
              {
                sprk_documentid: REQUEST_DOC,
                sprk_name: 'Request.pdf',
                sprk_documenttype: 'Agreement',
                createdon: '2026-03-01T10:00:00Z',
                _sprk_createdbycontact_value: ME,
                hasFile: true,
              },
            ],
            canCreate: true,
            canDelete: true,
          };
        return { value: [], canCreate: false };
      });

      const dialog = await openRow('Request.pdf');
      await waitFor(() => expect(within(dialog).getAllByText('Agreement').length).toBeGreaterThan(0), WAIT);
      expect(within(dialog).queryByTestId('record-action-delete')).toBeNull();
      expect(within(dialog).queryByRole('button', { name: /delete/i })).toBeNull();
      expect(h.bffApiCall.mock.calls.some(c => (c[1] as RequestInit | undefined)?.method === 'DELETE')).toBe(false);
    },
    SLOW
  );
});

// ---------------------------------------------------------------------------
// Must-not-fire: a row with a typed parent is unchanged
// ---------------------------------------------------------------------------

describe('control: a matter row keeps its own read', () => {
  it(
    "reads through the module, offers Copy link, downloads through the matter's route and never reads the request list",
    async () => {
      const dialog = await openRow('Matter.pdf');
      expect(moduleReadsOf('sprk_document')).toBeGreaterThanOrEqual(1);
      expect(listReadsOf('servicerequests', REQUEST)).toBe(0);
      expect(within(dialog).getByTestId('record-action-copyLink')).toBeTruthy();

      const bar = within(dialog).getByTestId('record-command-bar');
      fireEvent.click(await within(bar).findByRole('button', { name: 'Download' }, WAIT));
      await waitFor(() => expect(downloads()).toEqual([matterContent]), WAIT);
    },
    SLOW
  );
});
