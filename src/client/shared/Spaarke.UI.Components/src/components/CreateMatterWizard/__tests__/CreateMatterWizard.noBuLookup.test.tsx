/**
 * CreateMatterWizard — a matter create makes no systemuser or businessunit read (DI-044 / #3190).
 *
 * `onFinish` used to await the host's `resolveUserBuDefaults()` (a systemuser read, then a businessunit read) on every
 * submit and pass the result on as `_cascadeDefaults`, which `matterService.createMatter` never read. The prop and the
 * parameter are gone. The wizard's own `onFinish` runs here (the generic shell is a stub that hands over its config; the
 * matter service is a double). Pinned:
 *   - a host that still passes `resolveUserBuDefaults` is never called back, and nothing reads systemuser/businessunit;
 *   - `createMatter` is called without a cascade-defaults argument (form, files, follow-on, progress, association).
 */
import * as React from 'react';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import type { ICreateRecordWizardConfig, IFinishContext, IFollowOnState } from '../../CreateRecordWizard';
import type { IDataService } from '../../../types/serviceInterfaces';
import { CreateMatterWizard } from '../CreateMatterWizard';
import { MatterService } from '../matterService';

const mockShell: { config?: ICreateRecordWizardConfig } = {};
jest.mock('../CreateRecordStep', () => ({ CreateRecordStep: () => null }));
jest.mock('../../CreateRecordWizard', () => ({
  CreateRecordWizard: (props: { config: ICreateRecordWizardConfig }) => {
    mockShell.config = props.config;
    return null;
  },
}));
jest.mock('../matterService', () => {
  const actual = jest.requireActual('../matterService');
  return {
    ...actual,
    MatterService: jest.fn().mockImplementation(() => ({
      createMatter: jest.fn().mockResolvedValue({
        status: 'success',
        matterId: 'e1950000-0000-4000-8000-000000000001',
        matterName: 'New Matter',
        warnings: [],
      }),
    })),
  };
});

const dataService = {
  createRecord: jest.fn(async () => '33333333-3333-3333-3333-333333333333'),
  retrieveRecord: jest.fn(async () => ({})),
  retrieveMultipleRecords: jest.fn(async () => ({ entities: [] })),
  updateRecord: jest.fn(async () => undefined),
  deleteRecord: jest.fn(),
} as unknown as IDataService;

function finishContext(): IFinishContext {
  return {
    uploadedFiles: [],
    speContainerId: '',
    selectedActions: [],
    followOn: {} as IFollowOnState,
    association: null,
    selectedExistingRecord: null,
  };
}

describe('CreateMatterWizard — no BU lookup on submit (DI-044)', () => {
  beforeEach(() => {
    (MatterService as unknown as jest.Mock).mockClear();
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
  });
  afterEach(() => jest.restoreAllMocks());

  it('never calls a host resolveUserBuDefaults and reads no systemuser or businessunit', async () => {
    const resolveUserBuDefaults = jest.fn(async () => ({ businessUnitId: 'bu-1', containerId: 'container-1' }));
    // The prop no longer exists on the wizard; an older host that still passes it must be ignored, not awaited.
    const legacyHostProps = { resolveUserBuDefaults } as Record<string, unknown>;
    renderWithProviders(
      <CreateMatterWizard
        open
        onClose={jest.fn()}
        dataService={dataService}
        authenticatedFetch={jest.fn() as never}
        bffBaseUrl="https://bff.test"
        {...legacyHostProps}
      />
    );

    await mockShell.config!.onFinish(finishContext());

    expect(resolveUserBuDefaults).not.toHaveBeenCalled();
    const reads = [
      ...(dataService.retrieveRecord as jest.Mock).mock.calls,
      ...(dataService.retrieveMultipleRecords as jest.Mock).mock.calls,
    ].map(c => String(c[0]));
    expect(reads.filter(e => e === 'systemuser' || e === 'businessunit')).toEqual([]);
  });

  it('calls createMatter with no cascade-defaults argument', async () => {
    renderWithProviders(
      <CreateMatterWizard
        open
        onClose={jest.fn()}
        dataService={dataService}
        authenticatedFetch={jest.fn() as never}
        bffBaseUrl="https://bff.test"
      />
    );

    await mockShell.config!.onFinish(finishContext());

    const instance = (MatterService as unknown as jest.Mock).mock.results[0].value as { createMatter: jest.Mock };
    expect(instance.createMatter).toHaveBeenCalledTimes(1);
    // form, uploaded files, follow-on actions, upload-progress callback, association -- five arguments, none of them BU defaults.
    expect(instance.createMatter.mock.calls[0]).toHaveLength(5);
  });
});
