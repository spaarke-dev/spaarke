/**
 * EntityCreationService - which document belongs to which uploaded file (#3897).
 *
 * `createDocumentRecords` pushes a created id only for a file whose document was created, so `createdDocumentIds` is NOT
 * index-aligned with the files passed in once one create fails. The result carries `documentIdByClientFileId`, keyed by
 * the wizard's `IUploadedFile.id` (stamped on each upload result as `clientFileId`), so a caller that must attach "this
 * file's document" never maps by position.
 */
import { bffChildWriteFetch } from '../../__mocks__/bffChildWriteFake';
import { EntityCreationService, type ISpeFileMetadata, type AuthenticatedFetchFn } from '../EntityCreationService';
import type { IWebApiWithCreate } from '../../types/WebApiLike';

const makeAuthFetch = (): AuthenticatedFetchFn =>
  jest.fn().mockResolvedValue({ ok: true, status: 200, json: async () => ({}) } as Response);

/** A web API whose create fails for the file names in `failFor` (the payload names the file) and answers `doc-N` otherwise. */
function makeWebApi(failFor: string[] = []): IWebApiWithCreate {
  let n = 0;
  return {
    retrieveRecord: jest.fn(),
    retrieveMultipleRecords: jest.fn(),
    createRecord: jest.fn().mockImplementation(async (_entity: string, payload: Record<string, unknown>) => {
      if (failFor.includes(String(payload['sprk_documentname']))) throw new Error('refused');
      n++;
      return { id: `doc-${n}` };
    }),
  } as unknown as IWebApiWithCreate;
}

const files: ISpeFileMetadata[] = [
  { id: 'item-1', name: 'a.pdf', size: 1, driveId: 'b!d', clientFileId: 'f-a' },
  { id: 'item-2', name: 'b.pdf', size: 2, driveId: 'b!d', clientFileId: 'f-b' },
  { id: 'item-3', name: 'c.pdf', size: 3, driveId: 'b!d', clientFileId: 'f-c' },
];

describe('EntityCreationService.createDocumentRecords documentIdByClientFileId (#3897)', () => {
  let spies: jest.SpyInstance[];
  beforeEach(() => {
    spies = (['info', 'error', 'warn'] as const).map(m => jest.spyOn(console, m).mockImplementation(() => {}));
  });
  afterEach(() => spies.forEach(s => s.mockRestore()));

  it('maps each file id to its own document when every create succeeds', async () => {
    const webApi = makeWebApi();
    const service = new EntityCreationService(
      webApi,
      bffChildWriteFetch(webApi, makeAuthFetch()),
      'https://bff.example'
    );

    const result = await service.createDocumentRecords('sprk_matters', 'm-1', 'sprk_Matter', files);

    expect(result.documentIdByClientFileId).toEqual({ 'f-a': 'doc-1', 'f-b': 'doc-2', 'f-c': 'doc-3' });
  });

  it('a failed create leaves its file out: the later files keep THEIR documents, not the earlier slot', async () => {
    const webApi = makeWebApi(['a.pdf']);
    const service = new EntityCreationService(
      webApi,
      bffChildWriteFetch(webApi, makeAuthFetch()),
      'https://bff.example'
    );

    const result = await service.createDocumentRecords('sprk_matters', 'm-1', 'sprk_Matter', files);

    // By position the first created id would be taken for a.pdf; the key says it belongs to b.pdf.
    expect(result.createdDocumentIds).toHaveLength(2);
    expect(result.documentIdByClientFileId).toEqual({ 'f-b': 'doc-1', 'f-c': 'doc-2' });
    expect(result.documentIdByClientFileId).not.toHaveProperty('f-a');
    expect(result.warnings.join(' ')).toContain('a.pdf');
  });

  it('a file with no clientFileId (a caller outside the wizards) is created and simply has no key', async () => {
    const webApi = makeWebApi();
    const service = new EntityCreationService(
      webApi,
      bffChildWriteFetch(webApi, makeAuthFetch()),
      'https://bff.example'
    );

    const result = await service.createDocumentRecords('sprk_matters', 'm-1', 'sprk_Matter', [
      { id: 'item-9', name: 'z.pdf', size: 9, driveId: 'b!d' },
    ]);

    expect(result.createdDocumentIds).toEqual(['doc-1']);
    expect(result.documentIdByClientFileId).toEqual({});
  });
});

describe('EntityCreationService.indexUploadedFiles document ids (#3897)', () => {
  let spies: jest.SpyInstance[];
  beforeEach(() => {
    spies = (['info', 'error', 'warn'] as const).map(m => jest.spyOn(console, m).mockImplementation(() => {}));
  });
  afterEach(() => spies.forEach(s => s.mockRestore()));

  it('with the second of three document creates failed, the third file is indexed with its own id and the second with none', async () => {
    const indexBodies: Array<Record<string, unknown>> = [];
    const inner = jest.fn().mockImplementation(async (url: string, init?: RequestInit) => {
      if (String(url).endsWith('/api/ai/rag/index-file')) indexBodies.push(JSON.parse(String(init?.body)));
      return { ok: true, status: 200, json: async () => ({ success: true, chunksIndexed: 1 }) } as unknown as Response;
    });
    const webApi = makeWebApi(['b.pdf']);
    const service = new EntityCreationService(webApi, bffChildWriteFetch(webApi, inner), 'https://bff.example');

    const link = await service.createDocumentRecords('sprk_matters', 'm-1', 'sprk_Matter', files);
    expect(link.documentIdByClientFileId).toEqual({ 'f-a': 'doc-1', 'f-c': 'doc-2' });

    const warnings = await service.indexUploadedFiles(
      files,
      'tenant-1',
      { entityType: 'sprk_matter', entityId: 'm-1', entityName: 'M' },
      link.documentIdByClientFileId
    );

    expect(warnings).toEqual([]);
    const byItem = Object.fromEntries(indexBodies.map(b => [b.itemId as string, b.documentId]));
    expect(byItem).toEqual({ 'item-1': 'doc-1', 'item-2': undefined, 'item-3': 'doc-2' });
  });

  it('with no map, every file is indexed without a document id (as before when the array was absent)', async () => {
    const indexBodies: Array<Record<string, unknown>> = [];
    const inner = jest.fn().mockImplementation(async (_url: string, init?: RequestInit) => {
      indexBodies.push(JSON.parse(String(init?.body)));
      return { ok: true, status: 200, json: async () => ({ success: true }) } as unknown as Response;
    });
    const service = new EntityCreationService({} as IWebApiWithCreate, inner, 'https://bff.example');

    await service.indexUploadedFiles(files, 'tenant-1');

    expect(indexBodies).toHaveLength(3);
    expect(indexBodies.every(b => b.documentId === undefined)).toBe(true);
  });
});
