/**
 * matterService.finishOverlap.test.ts — bff-performance-r1 FR-03, task 033.
 *
 * Create Matter's Finish starts each step as soon as its own inputs exist: once the matter exists, the files' chains
 * (upload → document → attach per file), "distribute summary" and an email WITHOUT wizard files all start together; an
 * email that attaches wizard files starts only after those documents exist (never after the Document Profile requests).
 * Warnings keep the order and text they had when the steps ran one after another.
 *
 * Runs the real MatterService and EntityCreationService over a fetch double at the HTTP boundary; the test holds chosen
 * requests in flight to see what starts while they are pending.
 */
import { MatterService } from '../matterService';
import { _resetNavPropCacheForTests } from '../../../services/PolymorphicResolverService';
import { EMPTY_COMPOSED_EMAIL, setWizardFileIncluded } from '../../EmailComposer/composeOnlySend';
import type { IComposedEmail } from '../../EmailComposer/composeOnlySend';
import type { ICreateMatterFormState } from '../formTypes';
import type { IUploadedFile } from '../wizardTypes';
import type { IDataService } from '../../../types/serviceInterfaces';
import {
  finishBff,
  finishFile,
  finishRoutes,
  heldFetch,
  settle,
  uploadName,
} from '../../../__tests__/helpers/heldFetch';

const BFF = 'https://bff.example.test';
const MATTER_ID = '0b5c1a2e-0000-4000-8000-00000000a001';

const FORM = { matterName: 'Acme v. Widgets', summary: '' } as unknown as ICreateMatterFormState;
const FILES = ['a.pdf', 'b.pdf', 'c.pdf'].map(finishFile) as unknown as IUploadedFile[];

const EMAIL: IComposedEmail = {
  ...EMPTY_COMPOSED_EMAIL,
  to: [{ email: 'client@acme.example', resolved: false }],
  subject: 'New matter',
  body: 'The matter is open.',
};
/** The same email with every wizard file taken out: it attaches nothing from the wizard. */
const EMAIL_WITHOUT_FILES = FILES.reduce((e, f) => setWizardFileIncluded(e, f.id, false), EMAIL);

const dataService: IDataService = {
  createRecord: jest.fn(),
  retrieveRecord: jest.fn().mockResolvedValue({}),
  retrieveMultipleRecords: jest.fn().mockResolvedValue({ entities: [] }),
  updateRecord: jest.fn().mockResolvedValue(undefined),
  deleteRecord: jest.fn().mockResolvedValue(undefined),
};

describe('MatterService Finish overlaps its steps (bff-performance-r1 FR-03)', () => {
  const originalFetch = globalThis.fetch;
  let spies: jest.SpyInstance[];
  beforeEach(() => {
    _resetNavPropCacheForTests();
    // Dataverse metadata for nav-prop discovery: sprk_document.sprk_matter -> sprk_Matter.
    globalThis.fetch = jest.fn(async () => ({
      ok: true,
      status: 200,
      json: async () => ({
        value: [
          {
            ReferencingAttribute: 'sprk_matter',
            ReferencingEntityNavigationPropertyName: 'sprk_Matter',
            ReferencedEntity: 'sprk_matter',
          },
        ],
      }),
    })) as never;
    spies = (['info', 'warn', 'error'] as const).map(m => jest.spyOn(console, m).mockImplementation(() => undefined));
  });
  afterEach(() => {
    globalThis.fetch = originalFetch;
    spies.forEach(s => s.mockRestore());
    _resetNavPropCacheForTests();
  });

  it('"distribute summary" and an email without wizard files go out together, before the documents exist', async () => {
    const bff = finishBff({ recordTable: 'sprk_matter', recordId: MATTER_ID });
    const http = heldFetch(bff.answer);
    http.hold(url => finishRoutes.attach(url) || finishRoutes.send(url));

    const run = new MatterService(dataService, http.fetch, BFF).createMatter(FORM, FILES, {
      draftSummary: { recipientEmails: ['partner@acme.example'] },
      sendEmail: { email: EMAIL_WITHOUT_FILES },
    });
    await settle();

    // Both sends are in flight at the same time, and no document has been attached yet.
    expect(http.count('start', '/api/communications/send')).toBe(2);
    expect(http.count('end', '/api/communications/send')).toBe(0);
    expect(http.held.filter(h => finishRoutes.attach(h.url))).toHaveLength(3);
    expect(http.count('end', finishRoutes.attach)).toBe(0);

    http.hold(() => false);
    http.release();
    const result = await run;

    expect(result.status).toBe('success');
    expect(result.warnings).toEqual([]);
    expect(bff.sends).toHaveLength(2);
    expect(bff.sends.map(s => s.subject)).toEqual(
      expect.arrayContaining(['Matter Summary: Acme v. Widgets', 'New matter'])
    );
    const email = bff.sends.find(s => s.subject === 'New matter')!;
    expect(email.attachmentDocumentIds ?? []).toEqual([]);
  });

  it('an email that attaches the wizard files starts only after their documents exist, not after /analyze', async () => {
    const bff = finishBff({ recordTable: 'sprk_matter', recordId: MATTER_ID });
    const http = heldFetch(bff.answer);
    http.hold(url => finishRoutes.attach(url) || finishRoutes.analyze(url));

    const run = new MatterService(dataService, http.fetch, BFF).createMatter(FORM, FILES, {
      sendEmail: { email: EMAIL },
    });
    await settle();
    expect(http.held.filter(h => finishRoutes.attach(h.url))).toHaveLength(3);

    // Two of the three documents exist: still no send.
    http.release(url => url.includes('/doc-a/file') || url.includes('/doc-b/file'));
    await settle();
    expect(http.count('start', '/api/communications/send')).toBe(0);

    // The last one exists: the send starts while the Document Profile requests are still in flight.
    http.release(url => url.includes('/doc-c/file'));
    await settle();
    expect(http.count('start', '/api/communications/send')).toBe(1);
    expect(http.held.filter(h => finishRoutes.analyze(h.url)).length).toBeGreaterThan(0);
    expect(http.indexOf('start', finishRoutes.send)).toBeGreaterThan(http.lastIndexOf('end', finishRoutes.attach));

    http.hold(() => false);
    http.release();
    const result = await run;
    expect(result.status).toBe('success');
    expect(bff.sends[0].attachmentDocumentIds).toEqual(['doc-a', 'doc-b', 'doc-c']);
  });

  it('a 3-file Finish keeps warnings and order: a failed document is left out of the email with the same warnings', async () => {
    const bff = finishBff({ recordTable: 'sprk_matter', recordId: MATTER_ID, failCreateFor: ['b.pdf'] });
    const http = heldFetch(bff.answer);
    // The uploads finish in reverse order of the files chosen.
    http.hold(url => finishRoutes.upload(url));

    const run = new MatterService(dataService, http.fetch, BFF).createMatter(FORM, FILES, {
      sendEmail: { email: EMAIL },
    });
    await settle();
    for (const name of ['c.pdf', 'b.pdf', 'a.pdf']) {
      http.release(url => finishRoutes.upload(url) && uploadName(url) === name);
      await settle();
    }
    http.hold(() => false);
    const result = await run;

    expect(result.status).toBe('partial');
    expect(result.warnings).toHaveLength(2);
    expect(result.warnings[0]).toMatch(/^Failed to create document record for "b\.pdf": .+/);
    expect(result.warnings[1]).toBe(
      'Not attached to the email: b.pdf. The file was not uploaded or filed as a document.'
    );
    expect(bff.sends).toHaveLength(1);
    expect(bff.sends[0].attachmentDocumentIds).toEqual(['doc-a', 'doc-c']);
  });
});
