/**
 * SummarizeFilesDialog.createProjectAi.test.tsx — the Summarize host hands its BFF fetch and base URL to the Create
 * Project follow-on step (ontology task 239 review). Without them the step's "Generate with AI" button is hidden, so
 * a dropped prop would silently lose the button (it once showed but never called the AI).
 *
 * Also pins #4272 here: leaving the step and returning (it remounts) neither re-runs the AI pre-fill nor replaces what
 * the user typed.
 *
 * The wizard shell and the follow-on grid are stubbed (as in the provisioningHost test); the real
 * SummarizeCreateProjectStep renders the real CreateProjectStep, so the assertion is on the rendered button.
 */
import * as React from 'react';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import type { IWizardShellProps } from '../../Wizard/wizardShellTypes';
import type { IFollowOnGridProps } from '../../WizardFollowOns';
import type { IDataService } from '../../../types/serviceInterfaces';
import type { IUploadedFile } from '../../FileUpload/fileUploadTypes';
import { SummarizeFilesDialog } from '../SummarizeFilesDialog';

jest.mock('../../Wizard/WizardShell', () => {
  const ReactActual = jest.requireActual('react');
  return {
    WizardShell: ReactActual.forwardRef((props: IWizardShellProps, ref: unknown) => {
      ReactActual.useImperativeHandle(ref, () => ({ addDynamicStep: () => {}, removeDynamicStep: () => {} }));
      return ReactActual.createElement('div', null, props.steps[2].renderContent({} as never));
    }),
  };
});

jest.mock('../../WizardFollowOns', () => {
  const ReactActual = jest.requireActual('react');
  return {
    SendEmailFollowOnStep: () => null,
    FollowOnGrid: (props: IFollowOnGridProps) =>
      ReactActual.createElement(
        'div',
        null,
        ReactActual.createElement(
          'button',
          { onClick: () => props.onSelectionChange(['create-project']) },
          'select create-project'
        ),
        ReactActual.createElement('button', { onClick: () => props.onSelectionChange([]) }, 'leave the step'),
        props.selected.includes('create-project')
          ? props.cards.find(c => c.id === 'create-project')!.renderStep()
          : null
      ),
  };
});

let mockHandoffFiles: IUploadedFile[] = [];
jest.mock('../../CreateRecordWizard/useHandoffFileLeg', () => ({ useHandoffFileLeg: () => mockHandoffFiles }));

const BFF = 'https://bff.example.test';

const dataService = {
  createRecord: jest.fn(),
  retrieveRecord: jest.fn(),
  retrieveMultipleRecords: jest.fn(async () => ({ entities: [] })),
  updateRecord: jest.fn(),
  deleteRecord: jest.fn(),
} as unknown as IDataService;

async function openCreateProjectStep(host: { authenticatedFetch?: unknown; bffBaseUrl?: string }) {
  renderWithProviders(
    <SummarizeFilesDialog
      open
      onClose={jest.fn()}
      dataService={dataService}
      authenticatedFetch={host.authenticatedFetch as never}
      bffBaseUrl={host.bffBaseUrl}
    />
  );
  await userEvent.click(screen.getByRole('button', { name: 'select create-project' }));
  await waitFor(() => expect(screen.getByRole('textbox', { name: 'Project Description' })).toBeInTheDocument());
}

describe('SummarizeFilesDialog — Create Project follow-on "Generate with AI" wiring (task 239)', () => {
  let spies: jest.SpyInstance[];

  const realFetch = (globalThis as { fetch?: typeof fetch }).fetch;

  beforeEach(() => {
    // jsdom has no global fetch; the dialog falls back to it when the host passes none.
    (globalThis as { fetch?: unknown }).fetch = jest.fn();
    spies = (['info', 'error', 'warn'] as const).map(m => jest.spyOn(console, m).mockImplementation(() => {}));
  });

  afterEach(() => {
    mockHandoffFiles = [];
    spies.forEach(s => s.mockRestore());
    (globalThis as { fetch?: typeof fetch }).fetch = realFetch;
  });

  it('shows the button when the host passes its authenticated fetch and BFF base URL', async () => {
    await openCreateProjectStep({ authenticatedFetch: jest.fn(), bffBaseUrl: BFF });

    expect(screen.getByRole('button', { name: /generate description with ai/i })).toBeInTheDocument();
  });

  it('shows no button when the host passes neither (the step has nothing to call)', async () => {
    await openCreateProjectStep({});

    expect(screen.queryByRole('button', { name: /generate description with ai/i })).not.toBeInTheDocument();
  });

  it('keeps a typed project name when the user leaves the step and returns (#4272)', async () => {
    mockHandoffFiles = [
      { id: 'f1', name: 'Brief.pdf', sizeBytes: 8, fileType: 'pdf', file: new File(['%PDF-1.4'], 'Brief.pdf') },
    ] as unknown as IUploadedFile[];
    const authenticatedFetch = jest.fn(async () => ({
      ok: true,
      status: 200,
      json: async () => ({ projectName: 'AI project', description: 'AI description' }),
    }));
    await openCreateProjectStep({ authenticatedFetch, bffBaseUrl: BFF });
    const name = () => screen.getByRole('textbox', { name: 'Project Name' });
    await waitFor(() => expect(name()).toHaveValue('AI project'));
    await userEvent.clear(name());
    await userEvent.type(name(), 'My project');

    await userEvent.click(screen.getByRole('button', { name: 'leave the step' }));
    expect(screen.queryByRole('textbox', { name: 'Project Name' })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'select create-project' }));

    expect(name()).toHaveValue('My project');
    expect(authenticatedFetch).toHaveBeenCalledTimes(1);
  });
});
