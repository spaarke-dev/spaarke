/**
 * MatterService — the BU cascade is no longer written onto the matter (task 021, FR-16)
 *
 * History: spaarke-multi-container-multi-index-r1 (FR-WIZ-01 / FR-WIZ-08) cascaded `sprk_searchindexname` (and the
 * `sprk_ai_search_index` bind) from the user's owning Business Unit onto the create payload, and task 076 (2026-09-03)
 * deleted the `sprk_containerid` writes. Task 041 (FR-40) made both index columns the SERVER's on a matter: the index
 * follows the content type, and the create path drops whatever a caller sends for either. Task 021 moves the wizard onto
 * `POST /api/v1/child-records/sprk_matter` with the user's own values only, so the last client-side cascade write goes.
 *
 * Contract: `matterService.createMatter` takes no cascade-defaults parameter (DI-044 / #3190 removed the dead one, and
 * the wizard no longer resolves them on submit). The BU is never a source for the matter's own columns.
 *
 * Covered (all negative on the create body):
 *   - `sprk_searchindexname`, `sprk_ai_search_index` (the bind, whichever nav-prop casing) and `sprk_containerid` are
 *     NEVER in the body -- however the service was constructed;
 *   - the matter is created and no BU lookup is made on the client.
 */

import { MatterService } from '../matterService';
import type { ICreateMatterFormState } from '../formTypes';
import type { IDataService } from '../../../types/serviceInterfaces';
import { EntityCreationService } from '../../../services/EntityCreationService';
import type { IUploadedFile } from '../wizardTypes';

const MOCK_CONTAINER_ID = 'spe-container-from-host';
const BFF_BASE = 'https://example.test';
const ROUTE = `${BFF_BASE}/api/v1/child-records/sprk_matter`;

function makeForm(overrides?: Partial<ICreateMatterFormState>): ICreateMatterFormState {
  return {
    matterTypeId: '',
    matterTypeName: '',
    practiceAreaId: '',
    practiceAreaName: '',
    matterName: 'Test Matter',
    assignedAttorneyId: '',
    assignedAttorneyName: '',
    assignedParalegalId: '',
    assignedParalegalName: '',
    assignedOutsideCounselId: '',
    assignedOutsideCounselName: '',
    summary: '',
    ...overrides,
  };
}

function makeDataService(): IDataService {
  return {
    createRecord: jest.fn().mockResolvedValue('xrm-created-guid'),
    retrieveRecord: jest.fn().mockResolvedValue({}),
    retrieveMultipleRecords: jest.fn().mockResolvedValue({ entities: [] }),
    updateRecord: jest.fn().mockResolvedValue(undefined),
    deleteRecord: jest.fn().mockResolvedValue(undefined),
  };
}

/** Answers the create route with an id and every other call (the access sync) with an empty 200. */
function makeFetch(): jest.Mock {
  return jest.fn(async (url: string) =>
    String(url).startsWith(ROUTE)
      ? ({
          ok: true,
          status: 201,
          json: async () => ({ id: 'created-record-guid' }),
          text: async () => '',
        } as unknown as Response)
      : ({ ok: true, status: 200, json: async () => ({}), text: async () => '' } as unknown as Response)
  );
}

/** The body POSTed to the create route. */
function createBody(fetchMock: jest.Mock): Record<string, unknown> {
  const call = fetchMock.mock.calls.find(([url]) => String(url).startsWith(ROUTE));
  expect(call).toBeDefined();
  return JSON.parse((call![1] as RequestInit).body as string);
}

function expectNoCascadeColumns(body: Record<string, unknown>): void {
  expect(body).not.toHaveProperty('sprk_searchindexname');
  expect(body).not.toHaveProperty('sprk_containerid');
  expect(Object.keys(body).filter(k => /ai_search_index/i.test(k))).toEqual([]);
}

describe('MatterService — no BU cascade is written onto the matter (task 021)', () => {
  beforeEach(() => {
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
  });

  afterEach(() => {
    jest.restoreAllMocks();
    jest.clearAllMocks();
  });

  it('writes none of the cascade columns when the service holds a host container', async () => {
    const fetchMock = makeFetch();

    const service = new MatterService(makeDataService(), fetchMock, BFF_BASE, MOCK_CONTAINER_ID);
    const result = await service.createMatter(makeForm(), [], {});

    expect(result.status).toBe('success');
    const body = createBody(fetchMock);
    expectNoCascadeColumns(body);
    expect(JSON.stringify(body)).not.toContain(MOCK_CONTAINER_ID);
  });

  it('writes no container with or without a host-injected container', async () => {
    const fetchMock = makeFetch();

    await new MatterService(makeDataService(), fetchMock, BFF_BASE, undefined).createMatter(makeForm(), [], {});
    expectNoCascadeColumns(createBody(fetchMock));

    const second = makeFetch();
    await new MatterService(makeDataService(), second, BFF_BASE, MOCK_CONTAINER_ID).createMatter(makeForm(), [], {});
    const body = createBody(second);
    expectNoCascadeColumns(body);
    expect(JSON.stringify(body)).not.toContain(MOCK_CONTAINER_ID);
  });

  it('creates the matter and makes no BU lookup on the client', async () => {
    const fetchMock = makeFetch();
    const dataService = makeDataService();

    const result = await new MatterService(dataService, fetchMock, BFF_BASE, MOCK_CONTAINER_ID).createMatter(
      makeForm(),
      [],
      {}
    );

    expect(result.status).toBe('success');
    expectNoCascadeColumns(createBody(fetchMock));
    expect(dataService.retrieveRecord).not.toHaveBeenCalledWith('businessunit', expect.anything(), expect.anything());
    expect(dataService.retrieveRecord).not.toHaveBeenCalledWith('systemuser', expect.anything(), expect.anything());
  });
});

// bff-performance-r1 (FR-02): the server queues indexing when a file is attached, so Finish sends no `index-file` request
// and its result carries no per-file indexing warning. (Before, task 021 fix round 1 checked the call named no index.)
describe('MatterService — Finish sends no index-file request (bff-performance-r1 FR-02)', () => {
  beforeEach(() => {
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    jest.spyOn(console, 'error').mockImplementation(() => undefined);
  });

  afterEach(() => {
    jest.restoreAllMocks();
  });

  it('uploads and links two files without posting index-file, and adds no indexing warning', async () => {
    const files = [
      { id: 'item-1', name: 'a.pdf', size: 10, webUrl: 'https://x/a.pdf', driveId: 'b!drive' },
      { id: 'item-2', name: 'b.pdf', size: 10, webUrl: 'https://x/b.pdf', driveId: 'b!drive' },
    ];
    // One chain per file (bff-performance-r1 FR-03, task 033): upload, document and attach behind one call.
    const link = jest.spyOn(EntityCreationService.prototype, 'uploadAndCreateDocuments').mockResolvedValue({
      upload: { success: true, successCount: 2, failureCount: 0, uploadedFiles: files, errors: [] },
      documents: { success: true, linkedCount: 2, createdDocumentIds: ['doc-1', 'doc-2'], warnings: [] },
      documentProfile: Promise.resolve(),
    });
    const fetchMock = makeFetch();

    const result = await new MatterService(
      makeDataService(),
      fetchMock,
      BFF_BASE,
      MOCK_CONTAINER_ID,
      'tenant-1'
    ).createMatter(
      makeForm(),
      [
        { id: 'u1', name: 'a.pdf' },
        { id: 'u2', name: 'b.pdf' },
      ] as unknown as IUploadedFile[],
      {}
    );

    expect(result.status).not.toBe('error');
    expect(link).toHaveBeenCalledTimes(1);
    expect(fetchMock.mock.calls.filter(([url]) => String(url).includes('index-file'))).toHaveLength(0);
    expect(result.warnings.filter(w => /index/i.test(w))).toEqual([]);
  });
});
