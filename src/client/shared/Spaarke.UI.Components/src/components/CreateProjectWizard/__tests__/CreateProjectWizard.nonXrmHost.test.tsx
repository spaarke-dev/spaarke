/**
 * CreateProjectWizard in a host with no Dataverse (spaarkeai-mcp-bff-api-r3 task 028, FR-16; owner 2026-12-13, ADR-002 path C).
 *
 * The wizard runs where there is no `window.Xrm` and no Dataverse cookie (the Copilot record-create widget, task 029). Every
 * write goes through the host's injected `authenticatedFetch`; the global `fetch` is a spy that must never be called. Pinned:
 *   - a project linked to a matter: the link is `PUT /api/v1/child-records/sprk_project/{projectId}/matters/{matterId}` through
 *     the injected fetch (then the filing PATCH, as before); no `/api/data` request, no global fetch;
 *   - the link refused: the "Association with … could not be created" warning, which also says the project is not
 *     filed under the matter (#4588); the project stays created;
 *   - no injected fetch at all: the link and the "Assign work" follow-on are not sent (never unauthenticated); each says so.
 *
 * The generic shell is a stub that hands over its config, the project create is a double; the link and filing functions are
 * the real ones (the projectFiling suite's pattern).
 *
 * Classification (ADR-038 §7): MAINTAIN — pins the wizard's no-direct-Dataverse contract (FR-16).
 */
import * as React from 'react';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import type { ICreateRecordWizardConfig, IFinishContext, IFollowOnState } from '../../CreateRecordWizard';
import type { IDataService } from '../../../types/serviceInterfaces';
import type { AssociationResult } from '../../AssociateToStep/types';
import { CreateProjectWizard } from '../CreateProjectWizard';
import { throwingAuthenticatedFetch } from '../../../__tests__/helpers/authenticatedFetchDouble';

const mockShell: { config?: ICreateRecordWizardConfig } = {};
jest.mock('../../CreateRecordWizard', () => ({
  CreateRecordWizard: (props: { config: ICreateRecordWizardConfig }) => {
    mockShell.config = props.config;
    return null;
  },
}));

const PROJECT_ID = 'c0280000-0000-4000-8000-000000000011';
const MATTER_ID = 'd0280000-0000-4000-8000-000000000012';
const MATTER_TYPE_ID = 'e8547bb4-8600-f111-8407-7c1e520aa4df';
const BFF = 'https://bff.example.test';
const LINK_URL = `${BFF}/api/v1/child-records/sprk_project/${PROJECT_ID}/matters/${MATTER_ID}`;

jest.mock('../projectService', () => ({
  ProjectService: jest.fn().mockImplementation(() => ({
    createProject: jest.fn().mockResolvedValue({
      success: true,
      projectId: 'c0280000-0000-4000-8000-000000000011',
      projectName: 'Acme',
      warnings: [],
    }),
  })),
}));

const dataService = {
  createRecord: jest.fn(),
  retrieveRecord: jest.fn(),
  retrieveMultipleRecords: jest.fn(async (entity: string) =>
    entity === 'sprk_recordtype_ref'
      ? { entities: [{ sprk_recordtype_refid: MATTER_TYPE_ID, sprk_recorddisplayname: 'Matter' }] }
      : { entities: [] }
  ),
  updateRecord: jest.fn().mockResolvedValue(undefined),
  deleteRecord: jest.fn(),
} as unknown as IDataService;

const noContent = { ok: true, status: 204, json: async () => ({}), text: async () => '' } as unknown as Response;
const forbidden = {
  ok: false,
  status: 403,
  json: async () => ({
    title: 'Not permitted',
    status: 403,
    detail: 'You do not have the rights this operation requires on a record it names.',
  }),
} as unknown as Response;

/** The injected fetch: every request recorded as "METHOD url"; the link answered by `linkResponse`, anything else 204. */
function hostFetch(requests: string[], linkResponse: Response = noContent) {
  return throwingAuthenticatedFetch(async (url: string, init?: RequestInit) => {
    requests.push(`${init?.method ?? 'GET'} ${url}`);
    return url === LINK_URL ? linkResponse : noContent;
  });
}

const matter: AssociationResult = {
  entityType: 'sprk_matter',
  recordId: `{${MATTER_ID.toUpperCase()}}`,
  recordName: 'MAT-1',
};

function contextWith(
  association: AssociationResult | null,
  followOn: Partial<IFollowOnState> = {},
  actions: string[] = []
): IFinishContext {
  return {
    uploadedFiles: [],
    speContainerId: '',
    selectedActions: actions as IFinishContext['selectedActions'],
    followOn: followOn as IFollowOnState,
    association,
    selectedExistingRecord: null,
  };
}

function render(props: Partial<React.ComponentProps<typeof CreateProjectWizard>>) {
  renderWithProviders(
    <CreateProjectWizard
      open
      onClose={jest.fn()}
      dataService={dataService}
      initialFormValues={{ projectName: 'Acme', isSecure: false }}
      {...props}
    />
  );
  return mockShell.config!;
}

describe('CreateProjectWizard — no Xrm host: the matter link goes through the BFF route (task 028)', () => {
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

  it('links the project to the matter through the injected fetch to the route, and never calls the global fetch', async () => {
    const requests: string[] = [];

    const success = await render({ authenticatedFetch: hostFetch(requests) as never, bffBaseUrl: BFF }).onFinish(
      contextWith(matter)
    );

    expect((window as unknown as { Xrm?: unknown }).Xrm).toBeUndefined();
    expect(requests[0]).toBe(`PUT ${LINK_URL}`);
    expect(requests.some(r => r.startsWith(`PATCH ${BFF}/api/v1/child-records/sprk_project/${PROJECT_ID}`))).toBe(true);
    expect(requests.some(r => r.includes('/api/data'))).toBe(false);
    expect(globalFetch).not.toHaveBeenCalled();
    expect(success.warnings ?? []).toEqual([]);
  });

  it('a refused link shows the existing association warning; the project stays created and is not filed', async () => {
    const requests: string[] = [];

    const success = await render({
      authenticatedFetch: hostFetch(requests, forbidden) as never,
      bffBaseUrl: BFF,
    }).onFinish(contextWith(matter));

    const warnings = (success.warnings ?? []).join('\n');
    expect(warnings).toMatch(
      /^Association with "MAT-1" could not be created: .* — You can link the record manually from the project form\. The project is also not filed under this matter\. Its access does not follow the matter until it is filed\.$/m
    );
    expect(warnings).toContain('You do not have the rights this operation requires on a record it names.');
    expect(success.title).toBe('Project created with warnings');
    expect(requests.filter(r => r.startsWith('PATCH '))).toEqual([]);
    expect(globalFetch).not.toHaveBeenCalled();
  });

  it('no injected fetch: neither the link nor the "Assign work" follow-on is sent, and each says so', async () => {
    const success = await render({}).onFinish(
      contextWith(matter, { assignWorkName: 'Review the lease', assignWorkDescription: '' }, ['assign-counsel'])
    );

    expect(globalFetch).not.toHaveBeenCalled();
    const warnings = (success.warnings ?? []).join('\n');
    expect(warnings).toContain(
      'Work assignment could not be created (this screen is not connected to the Spaarke service).'
    );
    expect(warnings).toMatch(
      /Association with "MAT-1" could not be created: this screen is not connected to the Spaarke service/
    );
  });
});
