/**
 * CreateRecordWizard — hideNextSteps behavior (spaarkeai-mcp-bff-api-r3 task 027, FR-16 / FR-04d)
 *
 * Verifies that the `ICreateRecordWizardConfig.hideNextSteps` flag controls
 * whether the "Next Steps" step (and with it every follow-on action: email,
 * assign work, event) appears in the wizard sequence:
 *   - hideNextSteps = false/undefined (default) → the step is shown (unchanged behavior)
 *   - hideNextSteps = true                      → the step is omitted entirely and
 *                                                 Finish completes from the entity-info step
 *
 * Covered for the generic wizard and for the two wrappers that expose the prop
 * (CreateMatterWizard, CreateProjectWizard), which must pass it through. These
 * are DOM-level assertions against the rendered wizard stepper and the finish
 * path; the doubles sit at the entity-service boundary (MatterService /
 * ProjectService) and replace only the entity form step (ADR-038).
 *
 * @see ../CreateRecordWizard.tsx (nextSteps branch)
 * @see ./CreateRecordWizard.hideFilesStep.test.tsx (sibling reference shape)
 */

import * as React from 'react';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';

import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import { CreateRecordWizard } from '../CreateRecordWizard';
import type { ICreateRecordWizardConfig, ICreateRecordWizardProps, IFinishContext } from '../types';
import type { IDataService } from '../../../types/serviceInterfaces';
import { CreateMatterWizard } from '../../CreateMatterWizard/CreateMatterWizard';
import { CreateProjectWizard } from '../../CreateProjectWizard/CreateProjectWizard';

// The entity form steps are replaced by a stub that reports a valid form, so the
// entity-info step can advance (or finish) without filling every lookup.
jest.mock('../../CreateMatterWizard/CreateRecordStep', () => {
  const ReactActual = jest.requireActual('react');
  return {
    CreateRecordStep: (props: { onValidChange: (v: boolean) => void }) => {
      ReactActual.useEffect(() => props.onValidChange(true), []);
      return ReactActual.createElement('div', null, 'matter info form');
    },
  };
});
jest.mock('../../CreateProjectWizard/CreateProjectStep', () => {
  const ReactActual = jest.requireActual('react');
  return {
    CreateProjectStep: (props: { onValidChange: (v: boolean) => void }) => {
      ReactActual.useEffect(() => props.onValidChange(true), []);
      return ReactActual.createElement('div', null, 'project info form');
    },
  };
});

const mockCreateMatter = jest.fn();
jest.mock('../../CreateMatterWizard/matterService', () => {
  const actual = jest.requireActual('../../CreateMatterWizard/matterService');
  return {
    ...actual,
    MatterService: jest.fn().mockImplementation(() => ({ createMatter: mockCreateMatter })),
  };
});

const mockCreateProject = jest.fn();
jest.mock('../../CreateProjectWizard/projectService', () => ({
  ProjectService: jest.fn().mockImplementation(() => ({ createProject: mockCreateProject })),
}));

// The component ignores `webApi` (search callbacks flow via config); a minimal
// stub satisfies the required prop type without touching Dataverse.
const noopWebApi: ICreateRecordWizardProps['webApi'] = {
  retrieveMultipleRecords: async () => ({ entities: [] }),
  retrieveRecord: async () => ({}),
  createRecord: async () => ({ id: 'stub' }),
};

const dataService = {
  createRecord: jest.fn(async () => '33333333-3333-3333-3333-333333333333'),
  retrieveRecord: jest.fn(async () => ({})),
  retrieveMultipleRecords: jest.fn(async () => ({ entities: [] })),
  updateRecord: jest.fn(async () => undefined),
  deleteRecord: jest.fn(),
} as unknown as IDataService;

const BFF = 'https://bff.example.test';
// Never called here: the entity services are doubles and no file is uploaded (no pre-fill).
const authFetch = jest.fn() as never;

function buildConfig(hideNextSteps: boolean | undefined, onFinish: ICreateRecordWizardConfig['onFinish']) {
  return {
    title: 'Create New Thing',
    entityLabel: 'thing',
    hideNextSteps,
    infoStep: {
      id: 'create-record',
      label: 'Thing Details',
      canAdvance: () => true,
      renderContent: () => <div>thing info</div>,
    },
    onFinish,
  } satisfies ICreateRecordWizardConfig;
}

const finishButton = () => screen.getByRole('button', { name: 'Finish' });
const nextButton = () => screen.getByRole('button', { name: 'Next' });

describe('CreateRecordWizard — hideNextSteps', () => {
  beforeEach(() => {
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
  });
  afterEach(() => jest.restoreAllMocks());

  it('shows the "Next Steps" step when hideNextSteps is undefined (default behavior)', () => {
    renderWithProviders(
      <CreateRecordWizard open onClose={jest.fn()} webApi={noopWebApi} config={buildConfig(undefined, jest.fn())} />
    );

    expect(screen.queryAllByText('Add file(s)').length).toBeGreaterThan(0);
    expect(screen.queryAllByText('Thing Details').length).toBeGreaterThan(0);
    expect(screen.queryAllByText('Next Steps').length).toBeGreaterThan(0);
  });

  it('omits "Next Steps" when hideNextSteps is true and finishes from the entity-info step', async () => {
    const onFinish = jest.fn(async (_ctx: IFinishContext) => ({
      icon: <span />,
      title: 'Thing created!',
      body: <div>ok</div>,
      actions: <div />,
    }));
    renderWithProviders(
      <CreateRecordWizard open onClose={jest.fn()} webApi={noopWebApi} config={buildConfig(true, onFinish)} />
    );

    expect(screen.queryAllByText('Next Steps').length).toBe(0);
    expect(screen.queryAllByText('Add file(s)').length).toBeGreaterThan(0);
    expect(screen.queryAllByText('Thing Details').length).toBeGreaterThan(0);

    await userEvent.click(nextButton()); // Add file(s) → Thing Details (the last step)
    await userEvent.click(finishButton());

    await waitFor(() => expect(onFinish).toHaveBeenCalledTimes(1));
    expect(onFinish.mock.calls[0][0].selectedActions).toEqual([]);
    expect(await screen.findByText('Thing created!')).toBeInTheDocument();
  });

  // spaarke-ip-module-r1 task 042: CreateIpRightWizard hides both optional steps.
  it('with hideFilesStep as well, the info step is the only step and carries Finish', () => {
    renderWithProviders(
      <CreateRecordWizard
        open
        onClose={jest.fn()}
        webApi={noopWebApi}
        config={{ ...buildConfig(true, jest.fn()), hideFilesStep: true }}
      />
    );

    expect(screen.queryAllByText('Next Steps').length).toBe(0);
    expect(screen.queryAllByText('Add file(s)').length).toBe(0);
    expect(screen.queryAllByText('Thing Details').length).toBeGreaterThan(0);
    expect(finishButton()).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Next' })).not.toBeInTheDocument();
  });
});

describe('CreateMatterWizard / CreateProjectWizard — hideNextSteps pass-through', () => {
  beforeEach(() => {
    mockCreateMatter.mockReset().mockResolvedValue({
      status: 'success',
      matterId: 'e1950000-0000-4000-8000-000000000001',
      matterName: 'New Matter',
      warnings: [],
    });
    mockCreateProject.mockReset().mockResolvedValue({
      success: true,
      projectId: 'c2909000-0000-4000-8000-000000000001',
      projectName: 'New Project',
      warnings: [],
    });
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
  });
  afterEach(() => jest.restoreAllMocks());

  it('matter: Next Steps is present when hideNextSteps is omitted', () => {
    renderWithProviders(
      <CreateMatterWizard
        open
        onClose={jest.fn()}
        dataService={dataService}
        authenticatedFetch={authFetch}
        bffBaseUrl={BFF}
      />
    );

    expect(screen.queryAllByText('Enter Info').length).toBeGreaterThan(0);
    expect(screen.queryAllByText('Next Steps').length).toBeGreaterThan(0);
  });

  it('matter: hideNextSteps drops Next Steps and Finish creates the matter from Enter Info', async () => {
    renderWithProviders(
      <CreateMatterWizard
        open
        onClose={jest.fn()}
        dataService={dataService}
        authenticatedFetch={authFetch}
        bffBaseUrl={BFF}
        hideNextSteps
      />
    );

    expect(screen.queryAllByText('Next Steps').length).toBe(0);

    await userEvent.click(nextButton()); // Add file(s) → Enter Info (the last step)
    expect(await screen.findByText('matter info form')).toBeInTheDocument();
    await waitFor(() => expect(finishButton()).toBeEnabled());
    await userEvent.click(finishButton());

    await waitFor(() => expect(mockCreateMatter).toHaveBeenCalledTimes(1));
    expect(await screen.findByText('Matter created!')).toBeInTheDocument();
  });

  it('project: Next Steps is present when hideNextSteps is omitted', () => {
    renderWithProviders(
      <CreateProjectWizard
        open
        onClose={jest.fn()}
        dataService={dataService}
        authenticatedFetch={authFetch}
        bffBaseUrl={BFF}
      />
    );

    expect(screen.queryAllByText('Enter Info').length).toBeGreaterThan(0);
    expect(screen.queryAllByText('Next Steps').length).toBeGreaterThan(0);
  });

  it('project: hideNextSteps drops Next Steps and Finish creates the project from Enter Info', async () => {
    renderWithProviders(
      <CreateProjectWizard
        open
        onClose={jest.fn()}
        dataService={dataService}
        authenticatedFetch={authFetch}
        bffBaseUrl={BFF}
        hideNextSteps
      />
    );

    expect(screen.queryAllByText('Next Steps').length).toBe(0);

    await userEvent.click(nextButton()); // Add file(s) → Enter Info (the last step)
    expect(await screen.findByText('project info form')).toBeInTheDocument();
    await waitFor(() => expect(finishButton()).toBeEnabled());
    await userEvent.click(finishButton());

    await waitFor(() => expect(mockCreateProject).toHaveBeenCalledTimes(1));
    expect(await screen.findByText(/Project created/)).toBeInTheDocument();
  });
});
