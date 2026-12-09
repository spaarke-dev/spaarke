/**
 * CreateProjectWizard.secureHoldBack.test.tsx — unified-access-control-r2 task 150, THE ORDERING TRAP.
 *
 * `sprk_issecure` is field-secured and the client no longer writes it: the server marks a project secure as the first
 * write of provisioning. So a secure-requested project whose provisioning stopped before that write is an ORDINARY
 * record, and a file uploaded to it — or a work assignment, event or email added to it — lands in shared storage that
 * SharePoint Embedded cannot take back. These tests run the wizard's own `onFinish` (the generic shell is a stub that
 * hands over its config; the project create, upload, child and email services are doubles) and assert:
 *   - secure requested + provisioning NOT successful (refused, retryable or not, or no BFF to ask) → no upload, no
 *     document record, no work assignment, no event, no email, and one warning naming what was held back;
 *   - secure requested + provisioning successful → everything is added, AFTER provisioning;
 *   - secure NOT requested → everything is added, and provisioning is never called.
 */
import * as React from 'react';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import type { ICreateRecordWizardConfig, IFinishContext, IFollowOnState } from '../../CreateRecordWizard';
import type { IDataService } from '../../../types/serviceInterfaces';
import type { IUploadedFile } from '../../FileUpload/fileUploadTypes';
import { CreateProjectWizard } from '../CreateProjectWizard';
import { describeHeldBackForSecure } from '../provisioningService';
import { ASSIGNED_ACCESS_SYNC_PATH } from '../../../services/assignedAccessSync';
import { throwingAuthenticatedFetch } from '../../../__tests__/helpers/authenticatedFetchDouble';
import { EMAIL_NOT_SENT_NO_SERVER, EMPTY_COMPOSED_EMAIL } from '../../EmailComposer/composeOnlySend';

const mockShell: { config?: ICreateRecordWizardConfig } = {};
jest.mock('../../CreateRecordWizard', () => ({
  CreateRecordWizard: (props: { config: ICreateRecordWizardConfig }) => {
    mockShell.config = props.config;
    return null;
  },
}));

const PROJECT_ID = '11111111-1111-1111-1111-111111111111';
const BFF = 'https://bff.example.test';

/** One ordered log of every side effect, so a test can assert what happened and in what order. */
const mockCalls: string[] = [];
/** The arguments of every `createDocumentRecords` call, so the parent bind of the project's files can be pinned. */
const mockDocumentCalls: unknown[][] = [];
/** Every call to the removed `indexUploadedFiles` (a sentinel on the double: the wizard must never call it, FR-02). */
const mockIndexCalls: unknown[][] = [];
/** Task 049 fix round 2: whether the project double reports it was created secure from creation. */
const mockCreated = { securedAtCreate: false };

jest.mock('../projectService', () => ({
  ProjectService: jest.fn().mockImplementation(() => ({
    createProject: jest.fn().mockImplementation(async () => {
      mockCalls.push('create-project');
      return {
        success: true,
        projectId: '11111111-1111-1111-1111-111111111111',
        projectName: 'Acme',
        warnings: [],
        ...(mockCreated.securedAtCreate ? { securedAtCreate: true } : {}),
      };
    }),
  })),
}));

jest.mock('../../../services/EntityCreationService', () => ({
  EntityCreationService: jest.fn().mockImplementation(() => ({
    // One chain per file (bff-performance-r1 FR-03, task 033): upload, document and attach behind one call. It is
    // logged as both steps so the "everything is added" lists stay as they were.
    uploadAndCreateDocuments: jest
      .fn()
      .mockImplementation(
        async (
          _target: unknown,
          files: unknown[],
          link: { parentEntityName: string; parentEntityId: string; navigationProperty: string }
        ) => {
          mockCalls.push('upload');
          mockDocumentCalls.push([link.parentEntityName, link.parentEntityId, link.navigationProperty]);
          mockCalls.push('document-records');
          return {
            upload: { uploadedFiles: files.map((_, i) => ({ id: `f${i}` })), errors: [] },
            documents: { warnings: [], createdDocumentIds: [] },
            documentProfile: Promise.resolve(),
          };
        }
      ),
    indexUploadedFiles: jest.fn().mockImplementation(async (...args: unknown[]) => {
      mockIndexCalls.push(args);
      return [];
    }),
    sendEmail: jest.fn().mockImplementation(async () => {
      mockCalls.push('email');
      return { success: true };
    }),
  })),
}));

jest.mock('../../CreateWorkAssignmentWizard/workAssignmentService', () => ({
  WorkAssignmentService: jest.fn().mockImplementation(() => ({
    createWorkAssignment: jest.fn().mockImplementation(async () => {
      mockCalls.push('work-assignment');
      return { status: 'success', warnings: [] };
    }),
  })),
}));

jest.mock('../../CreateEventWizard/eventService', () => ({
  EventService: jest.fn().mockImplementation(() => ({
    createEvent: jest.fn().mockImplementation(async () => {
      mockCalls.push('event');
      return { success: true, warnings: [] };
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

const refused = (reasonCode: string) =>
  ({ ok: false, status: 500, json: async () => ({ reasonCode, detail: 'operator text' }) }) as unknown as Response;

/** Task 049 fix round 2: a 409 ProblemDetails (title and status, so the thrown ApiError carries its reason code). */
const conflict = (reasonCode: string) =>
  ({
    ok: false,
    status: 409,
    json: async () => ({ title: 'Conflict', status: 409, reasonCode, detail: 'operator text' }),
  }) as unknown as Response;

/** Asks for everything the wizard can add: a file, a work assignment, an event and an email. */
const everything: IFinishContext = {
  uploadedFiles: [{ id: 'u1', name: 'brief.pdf' } as unknown as IUploadedFile],
  speContainerId: '',
  selectedActions: ['assign-counsel', 'create-event', 'send-email'],
  followOn: {
    assignWorkName: 'Review',
    assignWorkDescription: '',
    createEventName: 'Kick-off',
    createEventDescription: '',
    emailTo: 'client@example.test',
    emailSubject: 'Hello',
    emailBody: 'Body',
    // Task 182: the composed email the wizard sends through the composer's request path.
    email: {
      ...EMPTY_COMPOSED_EMAIL,
      to: [{ email: 'client@example.test' }],
      bcc: [{ email: 'records@example.test' }],
      subject: 'Hello',
      body: 'Body',
    },
  } as unknown as IFollowOnState,
  association: null,
  selectedExistingRecord: null,
};

/** Task 182: the bodies the wizard posted to /api/communications/send. */
const mockEmailRequests: Record<string, unknown>[] = [];

const ADDS = ['work-assignment', 'event', 'upload', 'document-records', 'email'];

/**
 * The host's authenticated fetch, told apart by route: the provisioning call answers `provisionResponse`; an
 * Assigned-To sync (`syncAssignedAccess`) would be logged as its own entry. Task 022: the wizard makes no such call any
 * more (the server's create runs the Assigned * pass), so no expected sequence below contains it.
 */
// authenticatedFetch THROWS ApiError for a non-2xx: the double turns a refused provision answer into that failure.
const bffFetch = (provisionResponse: Response) =>
  throwingAuthenticatedFetch(async (url: string, init?: RequestInit) => {
    // Task 182: the follow-on email goes through the composer's request path (POST /api/communications/send).
    if (String(url).endsWith('/api/communications/send')) {
      mockCalls.push('email');
      mockEmailRequests.push(JSON.parse(String(init?.body)) as Record<string, unknown>);
      return { ok: true, status: 200, json: async () => ({ communicationId: 'comm-1' }) } as unknown as Response;
    }
    if (String(url).endsWith(ASSIGNED_ACCESS_SYNC_PATH)) {
      mockCalls.push('assigned-access-sync');
      return { ok: true, status: 200, json: async () => ({}) } as unknown as Response;
    }
    mockCalls.push('provision');
    return provisionResponse;
  });

async function finish(isSecure: boolean, authFetch?: jest.Mock) {
  renderWithProviders(
    <CreateProjectWizard
      open
      onClose={jest.fn()}
      dataService={{} as IDataService}
      authenticatedFetch={authFetch as never}
      bffBaseUrl={authFetch ? BFF : undefined}
      initialFormValues={{ projectName: 'Acme', isSecure }}
    />
  );
  return mockShell.config!.onFinish(everything);
}

describe('CreateProjectWizard — a secure-requested project whose provisioning did not succeed gets nothing added (task 150)', () => {
  let consoleSpies: jest.SpyInstance[];

  beforeEach(() => {
    mockShell.config = undefined;
    mockCalls.length = 0;
    mockDocumentCalls.length = 0;
    mockIndexCalls.length = 0;
    mockCreated.securedAtCreate = false;
    consoleSpies = (['info', 'error', 'warn'] as const).map(m => jest.spyOn(console, m).mockImplementation(() => {}));
  });

  afterEach(() => consoleSpies.forEach(s => s.mockRestore()));

  it.each([
    ['an environment refusal (before the server marked it secure)', 'sdap.provision.secure_bu_not_found'],
    ['a retryable refusal', 'sdap.provision.creator_share_failed'],
    ['a failed flag write', 'sdap.provision.secure_flag_not_set'],
    ['a storage failure (marked secure, no container)', 'sdap.provision.container_creation_failed'],
  ])('%s: no file, no document record, no work assignment, no event, no email', async (_label, reasonCode) => {
    const authFetch = bffFetch(refused(reasonCode));

    const success = await finish(true, authFetch);

    expect(mockCalls).toEqual(['create-project', 'provision']);
    expect(success.warnings).toContain(
      describeHeldBackForSecure(['the work assignment', 'the event', 'the files you attached', 'the email'])
    );
  });

  it('secure requested with no BFF to ask: nothing is added either', async () => {
    const success = await finish(true, undefined);

    expect(mockCalls).toEqual(['create-project']);
    expect((success.warnings ?? []).join(' ')).toMatch(/not added to it, so nothing reached shared storage/);
  });

  it('secure requested and provisioned: everything is added — AFTER provisioning', async () => {
    const authFetch = bffFetch(provisioned);

    const success = await finish(true, authFetch);

    expect(mockCalls[0]).toBe('create-project');
    expect(mockCalls[1]).toBe('provision');
    expect(mockCalls.filter(c => c === 'provision')).toHaveLength(1);
    expect(mockCalls.slice(2)).toEqual(expect.arrayContaining(ADDS));
    expect((success.warnings ?? []).join(' ')).not.toMatch(/nothing reached shared storage/);
  });

  it('secure not requested: provisioning is never called and everything is added', async () => {
    const authFetch = bffFetch(provisioned);

    mockEmailRequests.length = 0;
    await finish(false, authFetch);

    expect(mockCalls).not.toContain('provision');
    expect(mockCalls).toEqual(expect.arrayContaining(['create-project', ...ADDS]));
    // Task 182: the email went through the composer's request path, Bcc included, filed under the project.
    expect(mockEmailRequests).toHaveLength(1);
    expect(mockEmailRequests[0]).toEqual(
      expect.objectContaining({
        to: ['client@example.test'],
        bcc: ['records@example.test'],
        sendMode: 'SharedMailbox',
        bodyFormat: 'PlainText',
        associations: [expect.objectContaining({ entityType: 'sprk_project' })],
      })
    );
  });

  it('secure not requested and no BFF: the composed email is not sent, and the success screen says so (task 182)', async () => {
    const success = await finish(false, undefined);

    expect(mockCalls).not.toContain('email');
    expect(success.warnings).toContain(EMAIL_NOT_SENT_NO_SERVER);
  });

  it.each([true, false])(
    'makes no client Assigned-To sync, and makes no index request for the files (task 022, bff-performance-r1 FR-02; secure: %s)',
    async isSecure => {
      const success = await finish(isSecure, bffFetch(provisioned));

      expect(mockCalls).not.toContain('assigned-access-sync');
      // FR-02: the server queues indexing when a file is attached; the wizard asks for none and adds no indexing warning.
      expect(mockCalls).toContain('document-records');
      expect(mockIndexCalls).toHaveLength(0);
      expect((success.warnings ?? []).filter(w => /index/i.test(w))).toEqual([]);
    }
  );

  it('files the project documents under the parent column: sprk_projects / project id / nav prop sprk_Project (task 162)', async () => {
    // Live metadata (spaarkedev1): sprk_document.sprk_project -> nav prop `sprk_Project`, the column the Project form's
    // Documents subgrid reads. `sprk_RelatedProject` (column sprk_relatedproject) is the other lookup and must not be used.
    await finish(false, bffFetch(provisioned));

    expect(mockDocumentCalls).toHaveLength(1);
    const [entitySet, parentId, navProp] = mockDocumentCalls[0];
    expect([entitySet, parentId, navProp]).toEqual(['sprk_projects', PROJECT_ID, 'sprk_Project']);
  });
});

describe('CreateProjectWizard — a project created secure from creation (task 049 fix round 2, UAC-r2 ruling D2)', () => {
  let consoleSpies: jest.SpyInstance[];

  beforeEach(() => {
    mockShell.config = undefined;
    mockCalls.length = 0;
    mockDocumentCalls.length = 0;
    mockIndexCalls.length = 0;
    mockCreated.securedAtCreate = false;
    consoleSpies = (['info', 'error', 'warn'] as const).map(m => jest.spyOn(console, m).mockImplementation(() => {}));
  });

  afterEach(() => consoleSpies.forEach(s => s.mockRestore()));

  it('already_provisioned after a secure-from-creation create is success: nothing is held back', async () => {
    mockCreated.securedAtCreate = true;
    const authFetch = bffFetch(conflict('sdap.provision.already_provisioned'));

    const success = await finish(true, authFetch);

    expect(mockCalls[0]).toBe('create-project');
    expect(mockCalls[1]).toBe('provision');
    expect(mockCalls.slice(2)).toEqual(expect.arrayContaining(ADDS));
    expect((success.warnings ?? []).join(' ')).not.toMatch(/nothing reached shared storage|already secured/);
  });

  it('already_provisioned after an ordinary create stays a failure: everything is held back', async () => {
    const authFetch = bffFetch(conflict('sdap.provision.already_provisioned'));

    const success = await finish(true, authFetch);

    expect(mockCalls).toEqual(['create-project', 'provision']);
    expect(success.warnings).toContain(
      describeHeldBackForSecure(['the work assignment', 'the event', 'the files you attached', 'the email'])
    );
  });

  it('any other refusal after a secure-from-creation create is still a failure: everything is held back', async () => {
    mockCreated.securedAtCreate = true;
    const authFetch = bffFetch(conflict('sdap.provision.owned_by_other_secure_team'));

    await finish(true, authFetch);

    expect(mockCalls).toEqual(['create-project', 'provision']);
  });
});

describe('describeHeldBackForSecure (task 150; owner round 10 item 9, F6 row 1, option A)', () => {
  it('is silent when nothing was held back', () => {
    expect(describeHeldBackForSecure([])).toBeUndefined();
  });

  it('says exactly the copy the owner picked, in the singular and the plural', () => {
    expect(describeHeldBackForSecure(['the event'])).toBe(
      'Because securing the project did not finish, this was not added to it, so nothing reached shared storage: the event. Add it once the project is secured.'
    );
    expect(describeHeldBackForSecure(['the work assignment', 'the event', 'the files you attached'])).toBe(
      'Because securing the project did not finish, these were not added to it, so nothing reached shared storage: the work assignment, the event and the files you attached. Add them once the project is secured.'
    );
  });

  it('names one item in the singular and several in a list', () => {
    expect(describeHeldBackForSecure(['the event'])).toMatch(/this was not added to it.*: the event\. Add it once/);
    expect(describeHeldBackForSecure(['the event', 'the email'])).toMatch(
      /these were not added.*: the event and the email\. Add them/
    );
  });

  it('never advises trying again — the retry is the host action', () => {
    expect(describeHeldBackForSecure(['the event'])).not.toMatch(/try (securing )?(it )?again|retry/i);
  });
});
