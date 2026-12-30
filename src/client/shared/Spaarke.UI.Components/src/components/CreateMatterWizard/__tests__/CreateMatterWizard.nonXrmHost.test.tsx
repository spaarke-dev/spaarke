/**
 * CreateMatterWizard in a host with no Dataverse (spaarkeai-mcp-bff-api-r3 task 028, FR-16; owner 2026-12-13, ADR-002 path C).
 *
 * The wizard runs where there is no `window.Xrm` and no Dataverse cookie (the Copilot record-create widget, task 029). Every
 * write goes through the host's injected `authenticatedFetch`; the global `fetch` is a spy that must never be called. Pinned:
 *   - a matter linked to a project: the link is `PUT /api/v1/child-records/sprk_project/{projectId}/matters/{matterId}` through
 *     the injected fetch (then the filing PATCH, as before); no `/api/data` request, no global fetch;
 *   - the link refused: the "Matter created, but could not link to …" warning, which also says the project is not filed
 *     under the matter (#4588); the matter stays created; no filing.
 *
 * The generic shell is a stub that hands over its config, the matter create is a double; the link and filing functions are
 * the real ones (the projectFiling suite's pattern).
 *
 * Classification (ADR-038 §7): MAINTAIN — pins the wizard's no-direct-Dataverse contract (FR-16).
 */
import * as React from 'react';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import type { ICreateRecordWizardConfig, IFinishContext, IFollowOnState } from '../../CreateRecordWizard';
import type { IDataService } from '../../../types/serviceInterfaces';
import type { AssociationResult } from '../../AssociateToStep/types';
import { CreateMatterWizard } from '../CreateMatterWizard';
import { throwingAuthenticatedFetch } from '../../../__tests__/helpers/authenticatedFetchDouble';

const mockShell: { config?: ICreateRecordWizardConfig } = {};
jest.mock('../CreateRecordStep', () => ({ CreateRecordStep: () => null }));
jest.mock('../../CreateRecordWizard', () => ({
  CreateRecordWizard: (props: { config: ICreateRecordWizardConfig }) => {
    mockShell.config = props.config;
    return null;
  },
}));

const MATTER_ID = 'e0280000-0000-4000-8000-000000000021';
const PROJECT_ID = 'f0280000-0000-4000-8000-000000000022';
const MATTER_TYPE_ID = 'e8547bb4-8600-f111-8407-7c1e520aa4df';
const BFF = 'https://bff.example.test';
const LINK_URL = `${BFF}/api/v1/child-records/sprk_project/${PROJECT_ID}/matters/${MATTER_ID}`;

jest.mock('../matterService', () => {
  const actual = jest.requireActual('../matterService');
  return {
    ...actual,
    MatterService: jest.fn().mockImplementation(() => ({
      createMatter: jest.fn().mockResolvedValue({
        status: 'success',
        matterId: 'e0280000-0000-4000-8000-000000000021',
        matterName: 'New Matter',
        warnings: [],
      }),
    })),
  };
});

const dataService = {
  createRecord: jest.fn(),
  retrieveRecord: jest.fn().mockResolvedValue({}), // the project's pair: not filed under anything
  retrieveMultipleRecords: jest.fn(async (entity: string) =>
    entity === 'sprk_recordtype_ref'
      ? { entities: [{ sprk_recordtype_refid: MATTER_TYPE_ID, sprk_recorddisplayname: 'Matter' }] }
      : { entities: [] }
  ),
  updateRecord: jest.fn().mockResolvedValue(undefined),
  deleteRecord: jest.fn(),
} as unknown as IDataService;

const noContent = { ok: true, status: 204, json: async () => ({}), text: async () => '' } as unknown as Response;
const unavailable = {
  ok: false,
  status: 503,
  json: async () => ({
    title: 'Record not saved',
    status: 503,
    detail: 'The project and the matter could not be linked right now. Try again.',
    reasonCode: 'child_record.link_unavailable',
  }),
} as unknown as Response;

/** The injected fetch: every request recorded as "METHOD url"; the link answered by `linkResponse`, anything else 204. */
function hostFetch(requests: string[], linkResponse: Response = noContent) {
  return throwingAuthenticatedFetch(async (url: string, init?: RequestInit) => {
    requests.push(`${init?.method ?? 'GET'} ${url}`);
    return url === LINK_URL ? linkResponse : noContent;
  });
}

const project: AssociationResult = {
  entityType: 'sprk_project',
  recordId: `{${PROJECT_ID.toUpperCase()}}`,
  recordName: 'PRJ-1',
};

function contextWith(association: AssociationResult | null): IFinishContext {
  return {
    uploadedFiles: [],
    speContainerId: '',
    selectedActions: [],
    followOn: {} as IFollowOnState,
    association,
    selectedExistingRecord: null,
  };
}

function render(authFetch: jest.Mock) {
  renderWithProviders(
    <CreateMatterWizard
      open
      onClose={jest.fn()}
      dataService={dataService}
      authenticatedFetch={authFetch as never}
      bffBaseUrl={BFF}
    />
  );
  return mockShell.config!;
}

describe('CreateMatterWizard — no Xrm host: the project link goes through the BFF route (task 028)', () => {
  const realFetch = global.fetch;
  let globalFetch: jest.Mock;
  let spies: jest.SpyInstance[];

  beforeEach(() => {
    mockShell.config = undefined;
    delete (window as unknown as { Xrm?: unknown }).Xrm;
    globalFetch = jest.fn(async () => noContent);
    (global as unknown as { fetch: unknown }).fetch = globalFetch;
    spies = (['info', 'error', 'warn'] as const).map(m => jest.spyOn(console, m).mockImplementation(() => {}));
  });

  afterEach(() => {
    spies.forEach(s => s.mockRestore());
    (global as unknown as { fetch: unknown }).fetch = realFetch;
  });

  it('links the matter to the project through the injected fetch to the route, and never calls the global fetch', async () => {
    const requests: string[] = [];

    const success = await render(hostFetch(requests)).onFinish(contextWith(project));

    expect((window as unknown as { Xrm?: unknown }).Xrm).toBeUndefined();
    expect(requests[0]).toBe(`PUT ${LINK_URL}`);
    expect(requests.some(r => r.startsWith(`PATCH ${BFF}/api/v1/child-records/sprk_project/${PROJECT_ID}`))).toBe(true);
    expect(requests.some(r => r.includes('/api/data'))).toBe(false);
    expect(globalFetch).not.toHaveBeenCalled();
    expect(success.warnings ?? []).toEqual([]);
  });

  it('a failed link shows the existing "could not link" warning; the matter stays created and the project is not filed', async () => {
    const requests: string[] = [];

    const success = await render(hostFetch(requests, unavailable)).onFinish(contextWith(project));

    expect(success.warnings).toContain(
      'Matter created, but could not link to "PRJ-1". You can associate them manually from the matter record. ' +
        'The project is also not filed under this matter. Its access does not follow the matter until it is filed.'
    );
    expect(success.title).toBe('Matter created with warnings');
    expect(requests.filter(r => r.startsWith('PATCH '))).toEqual([]);
    expect(globalFetch).not.toHaveBeenCalled();
  });
});
