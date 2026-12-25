/**
 * CreateProjectWizard.emailFiles.test.tsx - #3897.
 *
 * The Project wizard's Finish attaches the wizard files the user kept in the Send Email step to the email it sends, as
 * the documents it created from them. These tests run the wizard's own `onFinish` (the generic shell is a stub that hands
 * over its config; project create, upload and document services are doubles) and assert on the body posted to
 * `POST /api/communications/send`:
 *   - not secure: the chosen files' document ids are attached (by file id), an excluded one is not;
 *   - a secure-requested project whose provisioning did not succeed: files and email are held back, so nothing is sent
 *     and nothing is attached.
 */
import * as React from 'react';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import type { ICreateRecordWizardConfig, IFinishContext, IFollowOnState } from '../../CreateRecordWizard';
import type { IDataService } from '../../../types/serviceInterfaces';
import type { IUploadedFile } from '../../FileUpload/fileUploadTypes';
import { CreateProjectWizard } from '../CreateProjectWizard';
import { throwingAuthenticatedFetch } from '../../../__tests__/helpers/authenticatedFetchDouble';
import { EMPTY_COMPOSED_EMAIL, setWizardFileIncluded } from '../../EmailComposer/composeOnlySend';
import type { IComposedEmail } from '../../EmailComposer/composeOnlySend';

const mockShell: { config?: ICreateRecordWizardConfig } = {};
jest.mock('../../CreateRecordWizard', () => ({
  CreateRecordWizard: (props: { config: ICreateRecordWizardConfig }) => {
    mockShell.config = props.config;
    return null;
  },
}));

const BFF = 'https://bff.example.test';

jest.mock('../projectService', () => ({
  ProjectService: jest.fn().mockImplementation(() => ({
    createProject: jest.fn().mockResolvedValue({
      success: true,
      projectId: '11111111-1111-1111-1111-111111111111',
      projectName: 'Acme',
      warnings: [],
    }),
  })),
}));

// u2 never uploaded: only u1 and u3 have documents, so by position doc-for-u3 would be taken for u2.
jest.mock('../../../services/EntityCreationService', () => ({
  EntityCreationService: jest.fn().mockImplementation(() => ({
    // One chain per file (bff-performance-r1 FR-03, task 033): upload, document and attach behind one call.
    uploadAndCreateDocuments: jest.fn().mockResolvedValue({
      upload: {
        uploadedFiles: [{ id: 'item-1' }, { id: 'item-3' }],
        errors: [{ fileName: 'terms.docx', error: 'refused' }],
      },
      documents: {
        warnings: [],
        createdDocumentIds: ['doc-for-u1', 'doc-for-u3'],
        documentIdByClientFileId: { u1: 'doc-for-u1', u3: 'doc-for-u3' },
      },
      documentProfile: Promise.resolve(),
    }),
  })),
}));

const provisioned = {
  ok: true,
  status: 200,
  json: async () => ({
    businessUnitId: '22222222-2222-2222-2222-222222222222',
    businessUnitName: 'Secure Record',
    ownerTeamId: '33333333-3333-3333-3333-333333333333',
    ownerTeamName: 'Secure Record Owners',
    speContainerId: 'b!container',
    sharedToCreatorSystemUserId: '44444444-4444-4444-4444-444444444444',
    additionalPrincipalsShared: 0,
  }),
} as unknown as Response;

const refused = {
  ok: false,
  status: 500,
  json: async () => ({ reasonCode: 'sdap.provision.secure_bu_not_found', detail: 'operator text' }),
} as unknown as Response;

const sends: Array<Record<string, unknown>> = [];

const bffFetch = (provisionResponse: Response) =>
  throwingAuthenticatedFetch(async (url: string, init?: RequestInit) => {
    if (String(url).endsWith('/api/communications/send')) {
      sends.push(JSON.parse(String(init?.body)) as Record<string, unknown>);
      return { ok: true, status: 200, json: async () => ({ communicationId: 'comm-1' }) } as unknown as Response;
    }
    return provisionResponse;
  });

const FILES = [
  { id: 'u1', name: 'brief.pdf' },
  { id: 'u2', name: 'terms.docx' },
  { id: 'u3', name: 'notes.txt' },
] as unknown as IUploadedFile[];

const context = (email: IComposedEmail): IFinishContext => ({
  uploadedFiles: FILES,
  speContainerId: '',
  selectedActions: ['send-email'],
  followOn: {
    assignWorkName: '',
    assignWorkDescription: '',
    createEventName: '',
    createEventDescription: '',
    emailTo: 'client@example.test',
    emailSubject: 'Hello',
    emailBody: 'Body',
    email,
  } as unknown as IFollowOnState,
  association: null,
  selectedExistingRecord: null,
});

const EMAIL: IComposedEmail = {
  ...EMPTY_COMPOSED_EMAIL,
  to: [{ email: 'client@example.test' }],
  subject: 'Hello',
  body: 'Body',
};

async function finish(isSecure: boolean, authFetch: jest.Mock, email: IComposedEmail) {
  renderWithProviders(
    <CreateProjectWizard
      open
      onClose={jest.fn()}
      dataService={{} as IDataService}
      authenticatedFetch={authFetch as never}
      bffBaseUrl={BFF}
      initialFormValues={{ projectName: 'Acme', isSecure }}
    />
  );
  return mockShell.config!.onFinish(context(email));
}

describe('CreateProjectWizard Finish: the email attaches the wizard files the user kept (#3897)', () => {
  let spies: jest.SpyInstance[];
  beforeEach(() => {
    mockShell.config = undefined;
    sends.length = 0;
    spies = (['info', 'error', 'warn'] as const).map(m => jest.spyOn(console, m).mockImplementation(() => {}));
  });
  afterEach(() => spies.forEach(s => s.mockRestore()));

  it('attaches the document of each file that uploaded, by file id; a failed upload is named in the warnings', async () => {
    const result = await finish(false, bffFetch(provisioned), EMAIL);

    expect(sends).toHaveLength(1);
    expect(sends[0].attachmentDocumentIds).toEqual(['doc-for-u1', 'doc-for-u3']);
    expect((result.warnings ?? []).join(' ')).toContain('Not attached to the email: terms.docx');
  });

  it('does not attach a file the user excluded', async () => {
    await finish(false, bffFetch(provisioned), setWizardFileIncluded(EMAIL, 'u3', false));

    expect(sends[0].attachmentDocumentIds).toEqual(['doc-for-u1']);
  });

  it('secure-blocked: the files and the email are held back, so nothing is sent and nothing is attached', async () => {
    const result = await finish(true, bffFetch(refused), EMAIL);

    expect(sends).toHaveLength(0);
    expect((result.warnings ?? []).join(' ')).not.toContain('Not attached to the email');
  });
});
