/**
 * matterService.emailFiles.test.ts - #3897.
 *
 * The Create Matter wizard uploads the files from its first step and creates their `sprk_document` rows at Finish, then
 * sends the composed email. The email step offers those files with an include box; the send attaches the chosen ones as
 * the documents created from them (`attachmentDocumentIds`, the route's existing document-attachment path).
 *
 * Upload and document creation are doubled at the `EntityCreationService` seam; the send itself runs through the real
 * `sendComposedEmail`, so the assertions are on the `POST /api/communications/send` body.
 */
import { MatterService } from '../matterService';
import { _resetNavPropCacheForTests } from '../../../services/PolymorphicResolverService';
import { EntityCreationService } from '../../../services/EntityCreationService';
import { EMPTY_COMPOSED_EMAIL, setWizardFileIncluded } from '../../EmailComposer/composeOnlySend';
import type { IComposedEmail } from '../../EmailComposer/composeOnlySend';
import type { ICreateMatterFormState } from '../formTypes';
import type { IUploadedFile } from '../wizardTypes';
import type { IDataService } from '../../../types/serviceInterfaces';

const BFF = 'https://example.test';
const MATTER_ID = 'created-matter-guid';

const FORM: ICreateMatterFormState = {
  matterTypeId: '',
  matterTypeName: '',
  practiceAreaId: '',
  practiceAreaName: '',
  matterName: 'Acme v. Widgets',
  assignedAttorneyId: '',
  assignedAttorneyName: '',
  assignedParalegalId: '',
  assignedParalegalName: '',
  assignedOutsideCounselId: '',
  assignedOutsideCounselName: '',
  summary: '',
};

const EMAIL: IComposedEmail = {
  ...EMPTY_COMPOSED_EMAIL,
  to: [{ email: 'client@acme.example', resolved: false }],
  subject: 'New matter',
  body: 'The matter is open.',
  bodyFormat: 'PlainText',
};

const WIZARD_FILES = [
  { id: 'u-1', name: 'brief.pdf', sizeBytes: 10 },
  { id: 'u-2', name: 'terms.docx', sizeBytes: 20 },
  { id: 'u-3', name: 'notes.txt', sizeBytes: 30 },
] as unknown as IUploadedFile[];

const dataService: IDataService = {
  createRecord: jest.fn().mockResolvedValue('unused'),
  retrieveRecord: jest.fn().mockResolvedValue({}),
  retrieveMultipleRecords: jest.fn().mockResolvedValue({ entities: [] }),
  updateRecord: jest.fn().mockResolvedValue(undefined),
  deleteRecord: jest.fn().mockResolvedValue(undefined),
};

function bff() {
  const sends: Array<Record<string, unknown>> = [];
  const authFetch = jest.fn(async (url: string, init?: RequestInit) => {
    if (String(url).startsWith(`${BFF}/api/v1/child-records/sprk_matter`)) {
      return { ok: true, status: 201, json: async () => ({ id: MATTER_ID }) } as unknown as Response;
    }
    if (String(url).includes('/api/communications/send')) {
      sends.push(JSON.parse(init?.body as string));
      return {
        ok: true,
        status: 200,
        headers: { get: () => 'application/json' },
        json: async () => ({ communicationId: 'c-1' }),
      } as unknown as Response;
    }
    return { ok: true, status: 200, json: async () => ({}) } as unknown as Response;
  });
  return { authFetch, sends };
}

/** The upload result for the files that uploaded (a failed one is absent), each stamped with the wizard file's id. */
const uploaded = (...ids: string[]) =>
  ids.map(id => ({ id: `item-${id}`, name: `${id}.bin`, size: 1, driveId: 'b!d', clientFileId: id }));

function doubleUploads(uploadedFiles: ReturnType<typeof uploaded>, documentIdByClientFileId: Record<string, string>) {
  // One chain per file (bff-performance-r1 FR-03, task 033): upload, document and attach behind one call.
  jest.spyOn(EntityCreationService.prototype, 'uploadAndCreateDocuments').mockResolvedValue({
    upload: {
      success: uploadedFiles.length > 0,
      successCount: uploadedFiles.length,
      failureCount: WIZARD_FILES.length - uploadedFiles.length,
      uploadedFiles,
      errors: [],
    },
    documents: {
      success: true,
      linkedCount: Object.keys(documentIdByClientFileId).length,
      createdDocumentIds: Object.values(documentIdByClientFileId),
      documentIdByClientFileId,
      warnings: [],
    },
    documentProfile: Promise.resolve(),
  });
}

describe('MatterService Finish: the email attaches the wizard files the user kept (#3897)', () => {
  const originalFetch = globalThis.fetch;
  beforeEach(() => {
    _resetNavPropCacheForTests();
    globalThis.fetch = jest.fn(async () => ({ ok: true, status: 200, json: async () => ({ value: [] }) })) as never;
    (['info', 'warn', 'error'] as const).forEach(m => jest.spyOn(console, m).mockImplementation(() => undefined));
  });
  afterEach(() => {
    globalThis.fetch = originalFetch;
    jest.restoreAllMocks();
    _resetNavPropCacheForTests();
  });

  it('attaches every file by default, as the documents created from them', async () => {
    doubleUploads(uploaded('u-1', 'u-2', 'u-3'), { 'u-1': 'doc-1', 'u-2': 'doc-2', 'u-3': 'doc-3' });
    const { authFetch, sends } = bff();

    const result = await new MatterService(dataService, authFetch, BFF, undefined, 'tenant-1').createMatter(
      FORM,
      WIZARD_FILES,
      { sendEmail: { email: EMAIL } }
    );

    expect(result.status).toBe('success');
    expect(sends).toHaveLength(1);
    expect(sends[0].attachmentDocumentIds).toEqual(['doc-1', 'doc-2', 'doc-3']);
  });

  it('does not attach a file the user took out of the email', async () => {
    doubleUploads(uploaded('u-1', 'u-2', 'u-3'), { 'u-1': 'doc-1', 'u-2': 'doc-2', 'u-3': 'doc-3' });
    const { authFetch, sends } = bff();

    await new MatterService(dataService, authFetch, BFF, undefined, 'tenant-1').createMatter(FORM, WIZARD_FILES, {
      sendEmail: { email: setWizardFileIncluded(EMAIL, 'u-2', false) },
    });

    expect(sends[0].attachmentDocumentIds).toEqual(['doc-1', 'doc-3']);
  });

  it('a file whose upload failed is left out and named in the warning; the others keep their own documents', async () => {
    // u-1 never uploaded, so the first created document belongs to u-2 (by position it would be taken for u-1).
    doubleUploads(uploaded('u-2', 'u-3'), { 'u-2': 'doc-B', 'u-3': 'doc-C' });
    const { authFetch, sends } = bff();

    const result = await new MatterService(dataService, authFetch, BFF, undefined, 'tenant-1').createMatter(
      FORM,
      WIZARD_FILES,
      { sendEmail: { email: EMAIL } }
    );

    expect(sends).toHaveLength(1);
    expect(sends[0].attachmentDocumentIds).toEqual(['doc-B', 'doc-C']);
    expect(result.status).toBe('partial');
    expect(result.warnings.join(' ')).toContain('Not attached to the email: brief.pdf');
  });

  it('attaches nothing, and says so, when no file reached the record', async () => {
    doubleUploads([], {});
    const { authFetch, sends } = bff();

    const result = await new MatterService(dataService, authFetch, BFF, undefined, 'tenant-1').createMatter(
      FORM,
      WIZARD_FILES,
      { sendEmail: { email: EMAIL } }
    );

    expect(sends).toHaveLength(1);
    expect(sends[0].attachmentDocumentIds ?? []).toEqual([]);
    expect(result.warnings.join(' ')).toContain('brief.pdf, terms.docx, notes.txt');
  });

  it('a wizard with no files sends exactly as before', async () => {
    const { authFetch, sends } = bff();

    const result = await new MatterService(dataService, authFetch, BFF).createMatter(FORM, [], {
      sendEmail: { email: EMAIL },
    });

    expect(result.status).toBe('success');
    expect(sends[0].attachmentDocumentIds ?? []).toEqual([]);
  });
});
