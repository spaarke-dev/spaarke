/**
 * #3713 (D-55) — a document filed only on a service request is listed in the request's Documents section but opened as "You
 * don't have access to this record".
 *
 * The document record read itself through the module fetch seam, and the documents module reaches a document only through a
 * project, matter or work assignment. The fix (SPA only, agreed with uac-r2; no access-rule change): a document opened from a
 * service request's Documents list is read again through that list (R4 task 015's per-opening reader), and its Download and
 * Preview go through that request's own documents route. A `?record=` link could not open it, so Copy link is not offered.
 *
 * What runs for real: `RecordTemplateModal` (the request, the matter and the child records), the Documents and Preview sections,
 * `DocumentLibrary`, the child-record host. What is substituted: the network seam (`bffApiCall`, `bffApiBlob`,
 * `getExternalUserContext`) and jsdom's missing layout. The module fetch answers a `sprk_document` read with no row, as the
 * real seam does for a request-only document.
 *
 * Must-fire: the request's document opens (no "no access"), never reads the module seam, and Download / Preview ask only the
 * request's route; Copy link is hidden. Must-not-fire: a matter's document still reads through the module seam, offers Copy
 * link and Download through the matter's route, and does not re-read the list.
 */
import * as React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

const h = vi.hoisted(() => ({ bffApiCall: vi.fn(), bffApiBlob: vi.fn() }));

vi.mock('../src/services/gridDataverseClient', async () => (await import('./documentsGridHarness')).gridClientModule());

vi.mock('../src/auth/bff-client', async () => {
  const actual = await vi.importActual<typeof import('../src/auth/bff-client')>('../src/auth/bff-client');
  return {
    ...actual,
    bffApiCall: h.bffApiCall,
    bffApiBlob: h.bffApiBlob,
    getExternalUserContext: () => h.bffApiCall('/api/v1/external/me'),
  };
});

import { RECORD_TEMPLATES } from '../src/components/record/recordTemplates';
import { RecordTemplateModal } from '../src/components/record/RecordTemplateModal';
import { RecordNotFoundError } from '../src/components/record/recordReads';
import { documentRecordFromListRow, readDocumentFromList } from '../src/components/record/sections/DocumentsSection';
import { DOCUMENT_LISTED_UNDER, documentParentCandidates } from '../src/components/detail/RecordDetailFields';
import { ApiError } from '../src/types';
import { isNonPreviewableFileName } from '../src/components/previewKind';
import { installLayout, uninstallLayout } from './jsdomLayout';

// ---------------------------------------------------------------------------
// Fixtures
// ---------------------------------------------------------------------------

const guid = (n: number): string => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
const ME = guid(7);
const REQUEST = guid(301);
const MATTER = guid(201);
const DOC = guid(901);
const SLOW = { timeout: 60000 };
const WAIT = { timeout: 12000 };

const DOCS = [
  {
    sprk_documentid: DOC,
    sprk_name: 'Contract.pdf',
    sprk_documenttype: 'Agreement',
    createdon: '2026-03-01T10:00:00Z',
    hasFile: true,
  },
];

const requestContent = `/api/v1/external/servicerequests/${REQUEST}/documents/${DOC}/content`;
const matterContent = `/api/v1/external/matters/${MATTER}/documents/${DOC}/content`;

/** Every module fetch for this entity (`/api/dataverse/fetch` with that entityName). */
const moduleReadsOf = (entity: string): number =>
  h.bffApiCall.mock.calls.filter(c => {
    if (!String(c[0]).endsWith('/api/dataverse/fetch')) return false;
    const body = JSON.parse(String((c[1] as RequestInit | undefined)?.body ?? '{}')) as { entityName?: string };
    return body.entityName === entity;
  }).length;

const listReadsOf = (root: string, id: string): number =>
  h.bffApiCall.mock.calls.filter(c => new RegExp(`/${root}/${id}/documents(\\?|$)`).test(String(c[0]))).length;

/** `documents` = what each record's documents route lists now (a test may empty it to make a document leave the list). */
function installNet(documents: { request: unknown[]; matter: unknown[] } = { request: DOCS, matter: DOCS }): void {
  h.bffApiCall.mockReset();
  h.bffApiBlob.mockReset();
  h.bffApiBlob.mockResolvedValue(new Blob(['%PDF-1.4'], { type: 'application/pdf' }));
  h.bffApiCall.mockImplementation(async (path: string, options?: RequestInit) => {
    if (path === '/api/v1/external/me') return { contactId: ME, email: 'me@example.test', projects: [] };
    if (path.endsWith('/api/dataverse/fetch')) {
      const body = JSON.parse(String(options?.body)) as { entityName: string; fetchXml: string };
      const id = /operator="eq" value="([^"]+)"/.exec(body.fetchXml)?.[1] ?? '';
      switch (body.entityName) {
        case 'sprk_servicerequest':
          return {
            entities: [
              {
                sprk_servicerequestid: id,
                sprk_name: 'Request name',
                sprk_servicerequestnumber: 'RQST-19',
                statecode: 0,
              },
            ],
            moreRecords: false,
          };
        case 'sprk_matter':
          return {
            entities: [{ sprk_matterid: id, sprk_mattername: 'Matter name', sprk_matternumber: 'MAT-1' }],
            moreRecords: false,
          };
        case 'sprk_document':
          // The real seam: a document the module reaches (a matter's) is returned; a request-only one is not in the set.
          return id === DOC && documents.matter.length > 0 && openedFrom === 'matter'
            ? {
                entities: [
                  {
                    sprk_documentid: id,
                    sprk_documentname: 'Contract.pdf',
                    sprk_filetype: 'PDF',
                    hasFile: true,
                    sprk_matter: { id: MATTER, logicalName: 'sprk_matter', name: 'Matter name' },
                  },
                ],
                moreRecords: false,
              }
            : { entities: [], moreRecords: false };
        default:
          return { entities: [], moreRecords: false };
      }
    }
    if (new RegExp(`/servicerequests/${REQUEST}/documents(\\?|$)`).test(path))
      return { value: documents.request, canCreate: true };
    if (new RegExp(`/matters/${MATTER}/documents(\\?|$)`).test(path))
      return { value: documents.matter, canCreate: false };
    return { value: [], canCreate: false };
  });
}

let openedFrom: 'request' | 'matter' = 'request';

const settle = (ms = 60): Promise<void> =>
  act(async () => void (await new Promise(resolve => setTimeout(resolve, ms))));

beforeEach(() => {
  installLayout();
  localStorage.clear();
  installNet();
  Object.assign(window.URL, { createObjectURL: vi.fn(() => 'blob:test'), revokeObjectURL: vi.fn() });
  vi.spyOn(console, 'error').mockImplementation(() => undefined);
});

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  uninstallLayout();
});

const Harness: React.FC<{ entity: 'sprk_servicerequest' | 'sprk_matter'; id: string }> = ({ entity, id }) => (
  <FluentProvider theme={webLightTheme}>
    <RecordTemplateModal
      open
      onClose={() => undefined}
      config={RECORD_TEMPLATES[entity]}
      recordIds={[id]}
      index={0}
      onIndexChange={() => undefined}
    />
  </FluentProvider>
);

async function openDocumentFrom(entity: 'sprk_servicerequest' | 'sprk_matter', id: string): Promise<HTMLElement> {
  openedFrom = entity === 'sprk_matter' ? 'matter' : 'request';
  render(<Harness entity={entity} id={id} />);
  const parent = await screen.findByRole('dialog');
  await within(parent).findByTestId('record-template-columns', undefined, WAIT);
  const name = await within(parent).findByRole('button', { name: 'Contract.pdf' }, WAIT);
  name.focus();
  fireEvent.click(name);
  const child = await screen.findByRole('dialog', { name: 'Document Contract.pdf' }, WAIT);
  await within(child).findByTestId('record-template-columns', undefined, WAIT);
  await settle(350);
  return child;
}

// ---------------------------------------------------------------------------
// Must-fire: a service request's document
// ---------------------------------------------------------------------------

describe("a service request's document opens from the request's Documents list (#3713)", () => {
  it(
    'opens with its fields, reads only the request list (never the module seam), and offers no Copy link',
    async () => {
      const child = await openDocumentFrom('sprk_servicerequest', REQUEST);
      expect(within(child).queryByText(/don.t have access/i)).toBeNull();
      expect(within(child).getAllByText('Agreement').length).toBeGreaterThan(0);
      expect(moduleReadsOf('sprk_document')).toBe(0);
      // The list was read for the section and again for the opening (no seed): never any other document read.
      expect(listReadsOf('servicerequests', REQUEST)).toBeGreaterThanOrEqual(2);
      // A `?record=` link would read the document on its own and fail: not offered.
      expect(within(child).queryByTestId('record-action-copyLink')).toBeNull();
      expect(within(child).getByTestId('record-action-refresh')).toBeTruthy();
    },
    SLOW
  );

  it(
    "Download and Preview ask only the request's own documents route",
    async () => {
      const child = await openDocumentFrom('sprk_servicerequest', REQUEST);
      // Preview: read on its own when the document opens (a read with options: the abort signal and the size cap), and drawn.
      expect(await within(child).findByTestId('record-preview-pdf', undefined, WAIT)).toBeTruthy();
      const previewReads = (): string[] =>
        h.bffApiBlob.mock.calls.filter(c => c[1] !== undefined).map(c => String(c[0]));
      const downloadReads = (): string[] =>
        h.bffApiBlob.mock.calls.filter(c => c[1] === undefined).map(c => String(c[0]));
      expect(previewReads()).toEqual([requestContent]);
      expect(downloadReads()).toEqual([]);

      // Download: the click's own read (no options), on the same route; the browser is handed the file.
      const bar = within(child).getByTestId('record-command-bar');
      fireEvent.click(await within(bar).findByRole('button', { name: 'Download' }, WAIT));
      await waitFor(() => expect(downloadReads()).toEqual([requestContent]), WAIT);
      await settle(200);
      expect(within(child).queryByTestId('record-detail-download-error')).toBeNull();
      expect(h.bffApiBlob.mock.calls.every(c => String(c[0]) === requestContent)).toBe(true);
    },
    SLOW
  );

  it(
    'Refresh after the document has left the list shows it as not found (not "no access")',
    async () => {
      const child = await openDocumentFrom('sprk_servicerequest', REQUEST);
      installNet({ request: [], matter: DOCS });
      fireEvent.click(within(child).getByTestId('record-action-refresh'));
      expect(await within(child).findByTestId('record-detail-notfound', undefined, WAIT)).toBeTruthy();
      expect(within(child).queryByText(/don.t have access/i)).toBeNull();
      expect(moduleReadsOf('sprk_document')).toBe(0);
    },
    SLOW
  );
});

// ---------------------------------------------------------------------------
// Must-not-fire: a matter's document is unchanged
// ---------------------------------------------------------------------------

describe("control: a matter's document still reads itself", () => {
  it(
    "reads through the module seam, offers Copy link, downloads through the matter's route and does not re-read the list",
    async () => {
      const child = await openDocumentFrom('sprk_matter', MATTER);
      expect(moduleReadsOf('sprk_document')).toBeGreaterThanOrEqual(1);
      expect(listReadsOf('matters', MATTER)).toBe(1);
      expect(within(child).getByTestId('record-action-copyLink')).toBeTruthy();
      const bar = within(child).getByTestId('record-command-bar');
      fireEvent.click(await within(bar).findByRole('button', { name: 'Download' }, WAIT));
      await waitFor(() => expect(h.bffApiBlob.mock.calls.length).toBeGreaterThanOrEqual(1), WAIT);
      await settle(200);
      expect(h.bffApiBlob.mock.calls.map(c => String(c[0])).every(p => p === matterContent)).toBe(true);
    },
    SLOW
  );
});

// ---------------------------------------------------------------------------
// The reader and the route order
// ---------------------------------------------------------------------------

describe('readDocumentFromList', () => {
  it('returns the listed row as a document record carrying the record it was listed under', async () => {
    const record = await readDocumentFromList('servicerequests', REQUEST)(DOC.toUpperCase());
    expect(record).toEqual(documentRecordFromListRow(DOCS[0], 'servicerequests', REQUEST));
    expect(record.sprk_documentname).toBe('Contract.pdf');
    expect(record.hasFile).toBe(true);
    expect(record[DOCUMENT_LISTED_UNDER]).toEqual({ root: 'servicerequests', id: REQUEST });
  });

  it('a document no longer listed is not found', async () => {
    await expect(readDocumentFromList('servicerequests', REQUEST)(guid(999))).rejects.toBeInstanceOf(
      RecordNotFoundError
    );
  });

  it('a truncated list without the row is a retryable failure, not "not found" (the document may still exist)', async () => {
    h.bffApiCall.mockResolvedValue({ value: [], truncated: true, canCreate: true });
    const read = readDocumentFromList('servicerequests', REQUEST)(DOC);
    await expect(read).rejects.toBeInstanceOf(Error);
    await expect(readDocumentFromList('servicerequests', REQUEST)(DOC)).rejects.not.toBeInstanceOf(RecordNotFoundError);
  });

  it('control: a truncated list that has the row still returns it', async () => {
    h.bffApiCall.mockResolvedValue({ value: DOCS, truncated: true, canCreate: true });
    const record = await readDocumentFromList('servicerequests', REQUEST)(DOC);
    expect(record.sprk_documentname).toBe('Contract.pdf');
  });

  it('a refused list is passed on (the record view shows "no access")', async () => {
    h.bffApiCall.mockRejectedValue(new ApiError(403, 'Forbidden'));
    await expect(readDocumentFromList('servicerequests', REQUEST)(DOC)).rejects.toMatchObject({ statusCode: 403 });
  });

  it('a row with no hasFile leaves it absent (an older BFF keeps Download)', () => {
    const { hasFile: _omit, ...row } = DOCS[0];
    expect('hasFile' in documentRecordFromListRow(row, 'servicerequests', REQUEST)).toBe(false);
  });
});

describe('documentParentCandidates with the record a document was listed under', () => {
  const matterLink = { sprk_matter: { id: MATTER } };

  it('puts the listed-under record first, then the typed links', () => {
    expect(
      documentParentCandidates({ ...matterLink, [DOCUMENT_LISTED_UNDER]: { root: 'servicerequests', id: REQUEST } })
    ).toEqual([
      { root: 'servicerequests', id: REQUEST },
      { root: 'matters', id: MATTER },
    ]);
  });

  it('does not repeat a typed link that is the listed-under record', () => {
    expect(
      documentParentCandidates({
        ...matterLink,
        [DOCUMENT_LISTED_UNDER]: { root: 'matters', id: MATTER.toUpperCase() },
      })
    ).toEqual([{ root: 'matters', id: MATTER.toUpperCase() }]);
  });

  it('ignores a malformed listed-under value (unknown root, bad or empty id) and keeps the typed links', () => {
    for (const bad of [
      { root: 'contacts', id: REQUEST },
      { root: 'servicerequests', id: 'not-a-guid' },
      { root: 'servicerequests', id: '00000000-0000-0000-0000-000000000000' },
      'servicerequests',
    ]) {
      expect(documentParentCandidates({ ...matterLink, [DOCUMENT_LISTED_UNDER]: bad })).toEqual([
        { root: 'matters', id: MATTER },
      ]);
    }
  });

  it('control: without it the candidates are the typed links only, as before', () => {
    expect(documentParentCandidates(matterLink)).toEqual([{ root: 'matters', id: MATTER }]);
    expect(documentParentCandidates({})).toEqual([]);
  });

  it("D-57: a module row admitted through the caller's own request tries that request LAST (after a 403 on its matter)", () => {
    expect(documentParentCandidates({ ...matterLink, sprk_relatedservicerequest: { id: REQUEST } })).toEqual([
      { root: 'matters', id: MATTER },
      { root: 'servicerequests', id: REQUEST },
    ]);
    expect(documentParentCandidates({ _sprk_relatedservicerequest_value: REQUEST })).toEqual([
      { root: 'servicerequests', id: REQUEST },
    ]);
    // Listed under that same request: asked once, first.
    expect(
      documentParentCandidates({
        sprk_relatedservicerequest: { id: REQUEST },
        [DOCUMENT_LISTED_UNDER]: { root: 'servicerequests', id: REQUEST },
      })
    ).toEqual([{ root: 'servicerequests', id: REQUEST }]);
  });
});

// ---------------------------------------------------------------------------
// Owner 2026-12-05: a file with no preview downloads on a name click
// ---------------------------------------------------------------------------

const DOCX = guid(911);
const DOCX_NOFILE = guid(912);
const NOEXT = guid(913);
const MORE_DOCS = [
  ...DOCS,
  { sprk_documentid: DOCX, sprk_name: 'Redline.docx', createdon: '2026-03-02T10:00:00Z', hasFile: true },
  { sprk_documentid: DOCX_NOFILE, sprk_name: 'Placeholder.docx', createdon: '2026-03-03T10:00:00Z', hasFile: false },
  { sprk_documentid: NOEXT, sprk_name: 'Draft note', createdon: '2026-03-04T10:00:00Z', hasFile: true },
];

async function openRecordList(entity: 'sprk_servicerequest' | 'sprk_matter', id: string): Promise<HTMLElement> {
  openedFrom = entity === 'sprk_matter' ? 'matter' : 'request';
  installNet({ request: MORE_DOCS, matter: MORE_DOCS });
  render(<Harness entity={entity} id={id} />);
  const parent = await screen.findByRole('dialog');
  await within(parent).findByTestId('record-template-columns', undefined, WAIT);
  await within(parent).findByRole('button', { name: 'Redline.docx' }, WAIT);
  return parent;
}

const dialogCount = (): number => document.querySelectorAll('[id^="sprk-modal-title-"]').length;

describe('a document name whose file has no preview downloads it instead of opening its record', () => {
  it(
    "service request: Redline.docx downloads through the request's route; no Document record opens",
    async () => {
      const parent = await openRecordList('sprk_servicerequest', REQUEST);
      fireEvent.click(within(parent).getByRole('button', { name: 'Redline.docx' }));
      await waitFor(() => expect(h.bffApiBlob).toHaveBeenCalledTimes(1), WAIT);
      expect(h.bffApiBlob.mock.calls[0][0]).toBe(
        `/api/v1/external/servicerequests/${REQUEST}/documents/${DOCX}/content`
      );
      expect(window.URL.createObjectURL).toHaveBeenCalledTimes(1);
      await settle(400);
      expect(dialogCount()).toBe(1);
    },
    SLOW
  );

  it(
    "matter: Redline.docx downloads through the matter's route; no Document record opens",
    async () => {
      const parent = await openRecordList('sprk_matter', MATTER);
      fireEvent.click(within(parent).getByRole('button', { name: 'Redline.docx' }));
      await waitFor(() => expect(h.bffApiBlob).toHaveBeenCalledTimes(1), WAIT);
      expect(h.bffApiBlob.mock.calls[0][0]).toBe(`/api/v1/external/matters/${MATTER}/documents/${DOCX}/content`);
      await settle(400);
      expect(dialogCount()).toBe(1);
      expect(moduleReadsOf('sprk_document')).toBe(0);
    },
    SLOW
  );

  it(
    'a failed direct download is shown, as the row Download shows it',
    async () => {
      const parent = await openRecordList('sprk_servicerequest', REQUEST);
      h.bffApiBlob.mockRejectedValue(new ApiError(500, 'Server error'));
      fireEvent.click(within(parent).getByRole('button', { name: 'Redline.docx' }));
      expect(await within(parent).findByText(/could not be downloaded just now/, undefined, WAIT)).toBeTruthy();
      expect(dialogCount()).toBe(1);
    },
    SLOW
  );

  for (const [name, title] of [
    ['Contract.pdf', 'Document Contract.pdf'],
    ['Placeholder.docx', 'Document Placeholder.docx'],
    ['Draft note', 'Document Draft note'],
  ] as const) {
    it(
      `control: "${name}" (previewable, no file, or no extension) still opens its record and downloads nothing on the click`,
      async () => {
        const parent = await openRecordList('sprk_servicerequest', REQUEST);
        const blobCallsBefore = h.bffApiBlob.mock.calls.filter(c => c[1] === undefined).length;
        fireEvent.click(within(parent).getByRole('button', { name }));
        expect(await screen.findByRole('dialog', { name: title }, WAIT)).toBeTruthy();
        // A preview read (with options) may follow for the PDF; the click itself starts no download.
        expect(h.bffApiBlob.mock.calls.filter(c => c[1] === undefined).length).toBe(blobCallsBefore);
      },
      SLOW
    );
  }
});

describe('isNonPreviewableFileName', () => {
  it('is true only for a name with a non-previewable extension', () => {
    for (const name of ['a.docx', 'A.DOCX', 'notes.txt', 'x.pdf.docx', 'sheet.xlsx', 'mail.msg']) {
      expect(isNonPreviewableFileName(name)).toBe(true);
    }
    for (const name of [
      'a.pdf',
      'A.PNG',
      'b.jpeg',
      'c.webp',
      'd.gif',
      'Draft note',
      '',
      null,
      undefined,
      '  ',
      'x.docx.pdf',
      // A dot in a title is not an extension: these open their record.
      'Smith v. Jones',
      'Agreement v1.2',
      'Acme Inc. Contract',
      'Acme Inc.',
      'Notes.',
    ]) {
      expect(isNonPreviewableFileName(name)).toBe(false);
    }
  });
});
