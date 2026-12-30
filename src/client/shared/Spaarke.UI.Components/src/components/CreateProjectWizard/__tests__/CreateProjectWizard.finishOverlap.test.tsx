/**
 * CreateProjectWizard.finishOverlap.test.tsx — bff-performance-r1 FR-03, task 033.
 *
 * The Project wizard's Finish runs the files' chains (upload → document → attach per file) and the email together: an
 * email without wizard files does not wait for the documents; one that attaches them starts only after they exist.
 * Warnings keep their order and text. Runs the wizard's own `onFinish` (the generic shell is a stub that hands over its
 * config; the project create is a double) over the real EntityCreationService and a fetch double at the HTTP boundary.
 */
import * as React from 'react';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import type { ICreateRecordWizardConfig, IFinishContext, IFollowOnState } from '../../CreateRecordWizard';
import type { IDataService } from '../../../types/serviceInterfaces';
import type { IUploadedFile } from '../../FileUpload/fileUploadTypes';
import { CreateProjectWizard } from '../CreateProjectWizard';
import { throwingAuthenticatedFetch } from '../../../__tests__/helpers/authenticatedFetchDouble';
import {
  finishBff,
  finishFile,
  finishRoutes,
  heldFetch,
  settle,
  uploadName,
} from '../../../__tests__/helpers/heldFetch';
import { EMPTY_COMPOSED_EMAIL, setWizardFileIncluded } from '../../EmailComposer/composeOnlySend';
import type { IComposedEmail } from '../../EmailComposer/composeOnlySend';

const mockShell: { config?: ICreateRecordWizardConfig } = {};
jest.mock('../../CreateRecordWizard', () => ({
  CreateRecordWizard: (props: { config: ICreateRecordWizardConfig }) => {
    mockShell.config = props.config;
    return null;
  },
}));

const PROJECT_ID = '11111111-1111-1111-1111-111111111111';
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

const BFF = 'https://bff.example.test';
const FILES = ['a.pdf', 'b.pdf', 'c.pdf'].map(finishFile) as unknown as IUploadedFile[];
const EMAIL: IComposedEmail = { ...EMPTY_COMPOSED_EMAIL, to: [{ email: 'client@example.test' }], subject: 'Hello' };
const EMAIL_WITHOUT_FILES = FILES.reduce((e, f) => setWizardFileIncluded(e, f.id, false), EMAIL);

const context = (email: IComposedEmail): IFinishContext => ({
  uploadedFiles: FILES,
  speContainerId: '',
  selectedActions: ['send-email'],
  followOn: { email } as unknown as IFollowOnState,
  association: null,
  selectedExistingRecord: null,
});

function start(http: ReturnType<typeof heldFetch>, email: IComposedEmail) {
  renderWithProviders(
    <CreateProjectWizard
      open
      onClose={jest.fn()}
      dataService={{} as IDataService}
      authenticatedFetch={throwingAuthenticatedFetch(http.fetch) as never}
      bffBaseUrl={BFF}
      initialFormValues={{ projectName: 'Acme', isSecure: false }}
    />
  );
  return mockShell.config!.onFinish(context(email));
}

describe('CreateProjectWizard Finish overlaps files and email (bff-performance-r1 FR-03)', () => {
  let spies: jest.SpyInstance[];
  beforeEach(() => {
    mockShell.config = undefined;
    spies = (['info', 'error', 'warn'] as const).map(m => jest.spyOn(console, m).mockImplementation(() => {}));
  });
  afterEach(() => spies.forEach(s => s.mockRestore()));

  it('an email without wizard files starts before the documents exist', async () => {
    const bff = finishBff({ recordTable: 'sprk_project', recordId: PROJECT_ID });
    const http = heldFetch(bff.answer);
    http.hold(finishRoutes.attach);

    const run = start(http, EMAIL_WITHOUT_FILES);
    await settle();
    expect(http.count('start', finishRoutes.send)).toBe(1);
    expect(http.held.filter(h => finishRoutes.attach(h.url))).toHaveLength(3);

    http.hold(() => false);
    http.release();
    const result = await run;
    expect(result.warnings ?? []).toEqual([]);
    expect(bff.sends[0].attachmentDocumentIds ?? []).toEqual([]);
  });

  it('an email that attaches the wizard files starts only after their documents exist', async () => {
    const bff = finishBff({ recordTable: 'sprk_project', recordId: PROJECT_ID });
    const http = heldFetch(bff.answer);
    http.hold(url => finishRoutes.attach(url) || finishRoutes.analyze(url));

    const run = start(http, EMAIL);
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
    expect(result.warnings ?? []).toEqual([]);
    expect(bff.sends[0].attachmentDocumentIds).toEqual(['doc-a', 'doc-b', 'doc-c']);
  });

  it('a 3-file Finish keeps warnings and order: a failed document is left out of the email', async () => {
    const bff = finishBff({ recordTable: 'sprk_project', recordId: PROJECT_ID, failCreateFor: ['b.pdf'] });
    const http = heldFetch(bff.answer);
    http.hold(finishRoutes.upload);

    const run = start(http, EMAIL);
    await settle();
    for (const name of ['c.pdf', 'b.pdf', 'a.pdf']) {
      http.release(url => finishRoutes.upload(url) && uploadName(url) === name);
      await settle();
    }
    http.hold(() => false);
    const result = await run;

    expect(result.warnings).toEqual([
      'Failed to create document record for "b.pdf": create refused',
      'Not attached to the email: b.pdf. The file was not uploaded or filed as a document.',
    ]);
    expect(bff.sends[0].attachmentDocumentIds).toEqual(['doc-a', 'doc-c']);
  });
});
