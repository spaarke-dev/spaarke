/**
 * EntityCreationService — order-preserving concurrent file chains (bff-performance-r1 task 032, spec FR-03).
 *
 * The uploads and the per-file document create → attach chains run concurrently, at most 3 at once, and the Document
 * Profile (`/analyze`) requests go out together once every document exists. Callers read position 0 as the first file
 * the user chose (the Analysis wizard's primary document), so results must stay in input order whatever order the
 * requests finish in.
 *
 * Every request goes to a controllable fetch: a test decides when, and in which order, each request answers. No timers;
 * `settle()` only lets already-queued promise callbacks run.
 */
import { EntityCreationService, type ISpeFileMetadata, type IUploadProgress } from '../EntityCreationService';
import type { IWebApiWithCreate } from '../../types/WebApiLike';
import type { IUploadedFile } from '../../components/FileUpload/fileUploadTypes';

const BFF = 'https://bff.example';

interface IPending {
  url: string;
  init?: RequestInit;
  answer: (response: Response) => void;
  fail: (err: unknown) => void;
}

function response(status: number, body: unknown = {}): Response {
  return {
    ok: status >= 200 && status < 300,
    status,
    statusText: '',
    json: async () => body,
    text: async () => JSON.stringify(body),
  } as unknown as Response;
}

/** A fetch whose requests stay pending until the test answers them; tracks how many are pending at once. */
function controllableFetch() {
  const pending: IPending[] = [];
  const started: string[] = [];
  let inFlight = 0;
  let maxInFlight = 0;
  const fetch = jest.fn(
    (url: string, init?: RequestInit) =>
      new Promise<Response>((resolve, reject) => {
        started.push(url);
        inFlight++;
        maxInFlight = Math.max(maxInFlight, inFlight);
        pending.push({
          url,
          init,
          answer: r => {
            inFlight--;
            resolve(r);
          },
          fail: e => {
            inFlight--;
            reject(e);
          },
        });
      })
  );
  return {
    fetch,
    pending,
    started,
    get maxInFlight() {
      return maxInFlight;
    },
    /** Remove and return the first pending request whose URL matches. */
    take(match: (url: string) => boolean): IPending {
      const i = pending.findIndex(p => match(p.url));
      if (i < 0) throw new Error(`No pending request matches; pending: ${pending.map(p => p.url).join(', ')}`);
      return pending.splice(i, 1)[0];
    },
  };
}

/** Let every already-queued promise callback run (no timers). */
async function settle(): Promise<void> {
  for (let i = 0; i < 50; i++) await Promise.resolve();
}

function wizardFile(name: string): IUploadedFile {
  return { id: `f-${name}`, name, sizeBytes: 1, fileType: 'pdf', file: new File(['x'], name) };
}

function uploadAnswer(name: string): Response {
  return response(200, { id: `item-${name}`, name, size: 1, driveId: 'b!drive', isFolder: false });
}

function speFile(name: string): ISpeFileMetadata {
  return { id: `item-${name}`, name, size: 1, driveId: 'b!drive', clientFileId: `f-${name}` };
}

function webApi(): IWebApiWithCreate & { deleteRecord: jest.Mock } {
  return {
    retrieveRecord: jest.fn(),
    retrieveMultipleRecords: jest.fn(),
    createRecord: jest.fn(),
    deleteRecord: jest.fn().mockResolvedValue(undefined),
  } as unknown as IWebApiWithCreate & { deleteRecord: jest.Mock };
}

const isUpload = (name: string) => (url: string) => url.includes('/files/') && url.endsWith(`/${name}`);
const isDocumentCreate = (url: string) => url.endsWith('/api/v1/child-records/sprk_document');
const isAttachOf = (docId: string) => (url: string) => url.endsWith(`/api/v1/documents/${docId}/file`);
const isAnalyze = (url: string) => url.endsWith('/analyze');

/** The pending document create for `name` (the payload names the file). */
function takeCreate(ctl: ReturnType<typeof controllableFetch>, name: string): IPending {
  const i = ctl.pending.findIndex(
    p => isDocumentCreate(p.url) && JSON.parse(String(p.init?.body)).sprk_documentname === name
  );
  if (i < 0) throw new Error(`No pending create for ${name}`);
  return ctl.pending.splice(i, 1)[0];
}

/** Answer every request as a success, newest first (so chains finish out of input order), until none is left. */
async function answerAllNewestFirst(ctl: ReturnType<typeof controllableFetch>): Promise<void> {
  for (let guard = 0; guard < 200; guard++) {
    await settle();
    const next = ctl.pending.pop();
    if (!next) return;
    if (next.url.includes('/files/')) {
      next.answer(uploadAnswer(decodeURIComponent(next.url.split('/').pop()!)));
    } else if (next.url.endsWith('/child-records/sprk_document')) {
      const name = JSON.parse(String(next.init?.body)).sprk_documentname as string;
      next.answer(response(201, { id: `doc-${name.replace('.pdf', '')}` }));
    } else {
      next.answer(response(200, {}));
    }
  }
  throw new Error('requests kept coming');
}

describe('EntityCreationService concurrent file chains (FR-03)', () => {
  let spies: jest.SpyInstance[];
  beforeEach(() => {
    spies = (['info', 'error', 'warn'] as const).map(m => jest.spyOn(console, m).mockImplementation(() => {}));
  });
  afterEach(() => spies.forEach(s => s.mockRestore()));

  it('uploads overlap and come back in input order when they finish in reverse', async () => {
    const ctl = controllableFetch();
    const service = new EntityCreationService(webApi(), ctl.fetch, BFF);

    const run = service.uploadFilesToSpe('sprk_matter', 'm-1', ['a.pdf', 'b.pdf', 'c.pdf'].map(wizardFile));
    await settle();

    // All three are in flight before any answers.
    expect(ctl.pending.map(p => p.url.split('/').pop())).toEqual(['a.pdf', 'b.pdf', 'c.pdf']);
    for (const name of ['c.pdf', 'b.pdf', 'a.pdf']) {
      ctl.take(isUpload(name)).answer(uploadAnswer(name));
      await settle();
    }

    const result = await run;
    expect(result.uploadedFiles.map(f => f.clientFileId)).toEqual(['f-a.pdf', 'f-b.pdf', 'f-c.pdf']);
    expect(result.successCount).toBe(3);
  });

  it('never has more than 3 uploads in flight', async () => {
    const ctl = controllableFetch();
    const service = new EntityCreationService(webApi(), ctl.fetch, BFF);
    const names = ['1.pdf', '2.pdf', '3.pdf', '4.pdf', '5.pdf', '6.pdf', '7.pdf'];

    const run = service.uploadFilesToSpe('sprk_matter', 'm-1', names.map(wizardFile));
    await answerAllNewestFirst(ctl);
    const result = await run;

    expect(ctl.maxInFlight).toBe(3);
    expect(result.uploadedFiles.map(f => f.name)).toEqual(names);
  });

  it('a failed middle upload keeps its place in errors and the others keep their order', async () => {
    const ctl = controllableFetch();
    const service = new EntityCreationService(webApi(), ctl.fetch, BFF);

    const run = service.uploadFilesToSpe('sprk_matter', 'm-1', ['a.pdf', 'b.pdf', 'c.pdf'].map(wizardFile));
    await settle();
    ctl.take(isUpload('c.pdf')).answer(uploadAnswer('c.pdf'));
    ctl.take(isUpload('b.pdf')).fail(new Error('network down'));
    await settle();
    ctl.take(isUpload('a.pdf')).answer(uploadAnswer('a.pdf'));

    const result = await run;
    expect(result.uploadedFiles.map(f => f.name)).toEqual(['a.pdf', 'c.pdf']);
    expect(result.errors).toEqual([{ fileName: 'b.pdf', error: 'network down' }]);
    expect(result.failureCount).toBe(1);
  });

  it('reports progress as files finished of total, never decreasing', async () => {
    const ctl = controllableFetch();
    const service = new EntityCreationService(webApi(), ctl.fetch, BFF);
    const events: IUploadProgress[] = [];

    const run = service.uploadFilesToSpe(
      'sprk_matter',
      'm-1',
      ['a.pdf', 'b.pdf', 'c.pdf', 'd.pdf'].map(wizardFile),
      p => events.push({ ...p })
    );
    await settle();
    ctl.take(isUpload('c.pdf')).answer(uploadAnswer('c.pdf'));
    await settle();
    ctl.take(isUpload('a.pdf')).fail(new Error('refused'));
    await answerAllNewestFirst(ctl);
    await run;

    const counts = events.map(e => e.current);
    expect(counts).toEqual([...counts].sort((x, y) => x - y));
    expect(events.every(e => e.total === 4)).toBe(true);
    expect(events.filter(e => e.status === 'uploading')).toHaveLength(4);
    expect(events.filter(e => e.status !== 'uploading').map(e => e.current)).toEqual([1, 2, 3, 4]);
    expect(events.find(e => e.status === 'failed')).toMatchObject({ currentFileName: 'a.pdf', error: 'refused' });
  });

  it('files with the same name upload one after another in the order chosen', async () => {
    const ctl = controllableFetch();
    const service = new EntityCreationService(webApi(), ctl.fetch, BFF);
    const first = wizardFile('scan.pdf');
    const second = { ...wizardFile('SCAN.pdf'), id: 'f-second' };

    const run = service.uploadFilesToSpe('sprk_matter', 'm-1', [first, wizardFile('other.pdf'), second]);
    await settle();
    // The second "scan" waits for the first; "other" does not.
    expect(ctl.pending.map(p => p.url.split('/').pop())).toEqual(['scan.pdf', 'other.pdf']);
    ctl.take(isUpload('scan.pdf')).answer(uploadAnswer('scan.pdf'));
    await settle();
    expect(ctl.pending.map(p => p.url.split('/').pop())).toEqual(['other.pdf', 'SCAN.pdf']);
    await answerAllNewestFirst(ctl);

    expect((await run).uploadedFiles.map(f => f.clientFileId)).toEqual(['f-scan.pdf', 'f-other.pdf', 'f-second']);
  });

  it('document chains overlap, keep input order, and a failed create keeps its warning text and place', async () => {
    const ctl = controllableFetch();
    const service = new EntityCreationService(webApi(), ctl.fetch, BFF);
    const files = ['a.pdf', 'b.pdf', 'c.pdf'].map(speFile);

    const run = service.createDocumentRecords('sprk_matters', 'm-1', 'sprk_Matter', files);
    await settle();
    expect(ctl.pending).toHaveLength(3); // three creates in flight at once

    takeCreate(ctl, 'c.pdf').answer(response(201, { id: 'doc-c' }));
    takeCreate(ctl, 'b.pdf').fail(new Error('create refused'));
    await settle();
    ctl.take(isAttachOf('doc-c')).answer(response(200, {}));
    await settle();
    takeCreate(ctl, 'a.pdf').answer(response(201, { id: 'doc-a' }));
    await settle();
    ctl.take(isAttachOf('doc-a')).answer(response(200, {}));
    await answerAllNewestFirst(ctl); // the /analyze requests

    const result = await run;
    expect(result.createdDocumentIds).toEqual(['doc-a', 'doc-c']);
    expect(result.documentIdByClientFileId).toEqual({ 'f-a.pdf': 'doc-a', 'f-c.pdf': 'doc-c' });
    expect(result.warnings).toEqual(['Failed to create document record for "b.pdf": create refused']);
    expect(result.linkedCount).toBe(2);
  });

  it('an attach refusal still removes that file’s row while the other chains complete', async () => {
    const ctl = controllableFetch();
    const api = webApi();
    const service = new EntityCreationService(api, ctl.fetch, BFF);

    const run = service.createDocumentRecords('sprk_matters', 'm-1', 'sprk_Matter', ['a.pdf', 'b.pdf'].map(speFile));
    await settle();
    takeCreate(ctl, 'a.pdf').answer(response(201, { id: 'doc-a' }));
    takeCreate(ctl, 'b.pdf').answer(response(201, { id: 'doc-b' }));
    await settle();
    ctl.take(isAttachOf('doc-a')).answer(response(409, { detail: 'not here' }));
    ctl.take(isAttachOf('doc-b')).answer(response(200, {}));
    await answerAllNewestFirst(ctl);

    const result = await run;
    expect(api.deleteRecord).toHaveBeenCalledWith('sprk_document', 'doc-a');
    expect(api.deleteRecord).toHaveBeenCalledTimes(1);
    expect(result.createdDocumentIds).toEqual(['doc-b']);
    expect(result.warnings).toHaveLength(1);
    expect(result.warnings[0]).toContain('"a.pdf"');
  });

  it('never has more than 3 document chains in flight', async () => {
    const ctl = controllableFetch();
    const service = new EntityCreationService(webApi(), ctl.fetch, BFF);
    const names = ['1.pdf', '2.pdf', '3.pdf', '4.pdf', '5.pdf', '6.pdf'];

    const run = service.createDocumentRecords('sprk_matters', 'm-1', 'sprk_Matter', names.map(speFile));
    // Each chain has one request pending at a time, so before any /analyze goes out the pending count is the number
    // of chains in flight.
    let maxChains = 0;
    for (let guard = 0; guard < 200; guard++) {
      await settle();
      if (ctl.pending.some(p => isAnalyze(p.url)) || ctl.pending.length === 0) break;
      maxChains = Math.max(maxChains, ctl.pending.length);
      const next = ctl.pending.pop()!;
      if (next.url.endsWith('/child-records/sprk_document')) {
        const name = JSON.parse(String(next.init?.body)).sprk_documentname as string;
        next.answer(response(201, { id: `doc-${name.replace('.pdf', '')}` }));
      } else {
        next.answer(response(200, {}));
      }
    }
    await answerAllNewestFirst(ctl);
    const result = await run;

    expect(maxChains).toBe(3);
    expect(result.createdDocumentIds).toEqual(['doc-1', 'doc-2', 'doc-3', 'doc-4', 'doc-5', 'doc-6']);
  });

  it('sends the /analyze requests together, only after every document exists', async () => {
    const ctl = controllableFetch();
    const service = new EntityCreationService(webApi(), ctl.fetch, BFF);

    const run = service.createDocumentRecords(
      'sprk_matters',
      'm-1',
      'sprk_Matter',
      ['a.pdf', 'b.pdf', 'c.pdf'].map(speFile)
    );
    await settle();
    for (const name of ['a', 'b', 'c']) takeCreate(ctl, `${name}.pdf`).answer(response(201, { id: `doc-${name}` }));
    await settle();
    ctl.take(isAttachOf('doc-a')).answer(response(200, {}));
    ctl.take(isAttachOf('doc-b')).answer(response(200, {}));
    await settle();
    expect(ctl.started.some(isAnalyze)).toBe(false); // doc-c is not attached yet

    ctl.take(isAttachOf('doc-c')).answer(response(200, {}));
    await settle();
    // All three are pending at the same time: none waited for another to answer.
    expect(ctl.pending.filter(p => isAnalyze(p.url)).map(p => p.url)).toEqual([
      `${BFF}/api/documents/doc-a/analyze`,
      `${BFF}/api/documents/doc-b/analyze`,
      `${BFF}/api/documents/doc-c/analyze`,
    ]);
    await answerAllNewestFirst(ctl);
    await run;
  });

  it('Analysis wizard flow: the first file chosen stays the primary document when it finishes last', async () => {
    const ctl = controllableFetch();
    const service = new EntityCreationService(webApi(), ctl.fetch, BFF);

    // Mirrors CreateAnalysisWizardWidget: parentless upload, then standalone documents, then [0] is the primary.
    const upload = service.uploadFilesWithoutRecord(['big.pdf', 'b.pdf', 'c.pdf'].map(wizardFile));
    await settle();
    ctl.take(isUpload('c.pdf')).answer(uploadAnswer('c.pdf'));
    ctl.take(isUpload('b.pdf')).answer(uploadAnswer('b.pdf'));
    await settle();
    ctl.take(isUpload('big.pdf')).answer(uploadAnswer('big.pdf'));
    const uploadResult = await upload;
    expect(uploadResult.uploadedFiles[0]?.clientFileId).toBe('f-big.pdf');

    const docs = service.createDocumentRecords('', '', '', uploadResult.uploadedFiles);
    await answerAllNewestFirst(ctl); // newest first: big.pdf's chain finishes last
    const docResult = await docs;

    expect(docResult.createdDocumentIds[0]).toBe('doc-big');
    expect(docResult.createdDocumentIds).toEqual(['doc-big', 'doc-b', 'doc-c']);
  });

  it('with no files nothing is sent and no progress event claims work', async () => {
    const ctl = controllableFetch();
    const service = new EntityCreationService(webApi(), ctl.fetch, BFF);
    const onProgress = jest.fn();

    const upload = await service.uploadFilesToSpe('sprk_matter', 'm-1', [], onProgress);
    const docs = await service.createDocumentRecords('sprk_matters', 'm-1', 'sprk_Matter', []);

    expect(ctl.fetch).not.toHaveBeenCalled();
    expect(onProgress).not.toHaveBeenCalled();
    expect(upload).toMatchObject({ success: true, successCount: 0, uploadedFiles: [], errors: [] });
    expect(docs).toMatchObject({ success: true, linkedCount: 0, createdDocumentIds: [], warnings: [] });
  });
});
