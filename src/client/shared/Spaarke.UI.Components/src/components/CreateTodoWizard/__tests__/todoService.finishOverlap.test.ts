/**
 * todoService.finishOverlap.test.ts — bff-performance-r1 FR-03, task 033.
 *
 * Create To Do's Finish runs the files' chains (upload → document → attach per file) and the email together: an email
 * without wizard files starts as soon as the to do exists; one that attaches them starts only after their documents
 * exist. Warnings keep their text; the email's come back separately in `emailWarnings`, as the dialog showed them.
 * Runs the real TodoService and EntityCreationService over a fetch double at the HTTP boundary.
 */
import { TodoService, _resetTodoServiceNavPropCacheForTests } from '../todoService';
import { EMPTY_TODO_FORM, type ICreateTodoFormState } from '../formTypes';
import type { IUploadedFile } from '../../FileUpload/fileUploadTypes';
import { createMockDataService } from '../../../__mocks__/mockDataService';
import { EMPTY_COMPOSED_EMAIL, setWizardFileIncluded } from '../../EmailComposer/composeOnlySend';
import type { IComposedEmail } from '../../EmailComposer/composeOnlySend';
import {
  finishBff,
  finishFile,
  finishRoutes,
  heldFetch,
  settle,
  uploadName,
} from '../../../__tests__/helpers/heldFetch';

const BFF = 'https://bff.example.test';
const TODO_ID = '0b5c1a2e-0000-4000-8000-0000000070d0';
const FORM: ICreateTodoFormState = { ...EMPTY_TODO_FORM, title: 'Review the motion' };
const FILES = ['a.pdf', 'b.pdf', 'c.pdf'].map(finishFile) as unknown as IUploadedFile[];
const EMAIL: IComposedEmail = { ...EMPTY_COMPOSED_EMAIL, to: [{ email: 'client@example.test' }], subject: 'Hello' };
const EMAIL_WITHOUT_FILES = FILES.reduce((e, f) => setWizardFileIncluded(e, f.id, false), EMAIL);

describe('TodoService Finish overlaps files and email (bff-performance-r1 FR-03)', () => {
  const originalFetch = globalThis.fetch;
  let spies: jest.SpyInstance[];
  beforeEach(() => {
    _resetTodoServiceNavPropCacheForTests();
    // Nav-prop discovery finds nothing: the documents bind through the literal fallback `sprk_RelatedToDo`.
    globalThis.fetch = jest.fn(async () => ({ ok: true, status: 200, json: async () => ({ value: [] }) })) as never;
    spies = (['info', 'warn', 'error'] as const).map(m => jest.spyOn(console, m).mockImplementation(() => undefined));
  });
  afterEach(() => {
    globalThis.fetch = originalFetch;
    spies.forEach(s => s.mockRestore());
  });

  const service = (http: ReturnType<typeof heldFetch>) =>
    new TodoService(createMockDataService(), http.fetch as never, BFF);

  it('an email without wizard files starts before the documents exist', async () => {
    const bff = finishBff({ recordTable: 'sprk_todo', recordId: TODO_ID });
    const http = heldFetch(bff.answer);
    http.hold(finishRoutes.attach);

    const run = service(http).createTodo(FORM, null, FILES, { email: EMAIL_WITHOUT_FILES });
    await settle();
    expect(http.count('start', finishRoutes.send)).toBe(1);
    expect(http.held.filter(h => finishRoutes.attach(h.url))).toHaveLength(3);

    http.hold(() => false);
    http.release();
    const result = await run;
    expect(result.success).toBe(true);
    expect(result.warnings ?? []).toEqual([]);
    expect(result.emailWarnings ?? []).toEqual([]);
    expect(bff.sends[0].associations).toEqual([
      expect.objectContaining({ entityType: 'sprk_todo', entityId: TODO_ID }),
    ]);
  });

  it('an email that attaches the wizard files starts only after their documents exist', async () => {
    const bff = finishBff({ recordTable: 'sprk_todo', recordId: TODO_ID });
    const http = heldFetch(bff.answer);
    http.hold(url => finishRoutes.attach(url) || finishRoutes.analyze(url));

    const run = service(http).createTodo(FORM, null, FILES, { email: EMAIL });
    await settle();
    http.release(url => finishRoutes.attach(url) && !url.includes('/doc-c/'));
    await settle();
    expect(http.count('start', finishRoutes.send)).toBe(0);

    // The last document exists: the send starts while the Document Profile requests are still held.
    http.release(url => url.includes('/doc-c/file'));
    await settle();
    expect(http.count('start', finishRoutes.send)).toBe(1);
    expect(http.held.filter(h => finishRoutes.analyze(h.url)).length).toBeGreaterThan(0);

    http.hold(() => false);
    http.release();
    const result = await run;
    expect(http.indexOf('start', finishRoutes.send)).toBeGreaterThan(http.lastIndexOf('end', finishRoutes.attach));
    expect(result.emailWarnings ?? []).toEqual([]);
    expect(bff.sends[0].attachmentDocumentIds).toEqual(['doc-a', 'doc-b', 'doc-c']);
  });

  it('a 3-file Finish keeps the warnings: a failed document is left out of the email', async () => {
    const bff = finishBff({ recordTable: 'sprk_todo', recordId: TODO_ID, failCreateFor: ['b.pdf'] });
    const http = heldFetch(bff.answer);
    http.hold(finishRoutes.upload);

    const run = service(http).createTodo(FORM, null, FILES, { email: EMAIL });
    await settle();
    for (const name of ['c.pdf', 'b.pdf', 'a.pdf']) {
      http.release(url => finishRoutes.upload(url) && uploadName(url) === name);
      await settle();
    }
    http.hold(() => false);
    const result = await run;

    expect(result.warnings).toEqual(['Failed to create document record for "b.pdf": create refused']);
    expect(result.emailWarnings).toEqual([
      'Not attached to the email: b.pdf. The file was not uploaded or filed as a document.',
    ]);
    expect(bff.sends[0].attachmentDocumentIds).toEqual(['doc-a', 'doc-c']);
  });
});
