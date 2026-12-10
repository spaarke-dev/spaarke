/**
 * CreateRecordWizard — hideNextSteps behavior (spaarke-ip-module-r1 task 042)
 *
 * `ICreateRecordWizardConfig.hideNextSteps` controls whether the "Next Steps" follow-on step is in the sequence:
 *   - undefined (default) -> the step is shown, as before (every other wizard);
 *   - true                -> the step is omitted, so the entity's info step is last and carries Finish.
 *
 * Added for `CreateIpRightWizard` (an IP right has no follow-on actions). DOM-level assertions only (ADR-038).
 *
 * ADR-038 class: MAINTAIN.
 */
import * as React from 'react';
import { screen } from '@testing-library/react';

import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import { CreateRecordWizard } from '../CreateRecordWizard';
import type { ICreateRecordWizardConfig, ICreateRecordWizardProps } from '../types';

const noopWebApi: ICreateRecordWizardProps['webApi'] = {
  retrieveMultipleRecords: async () => ({ entities: [] }),
  retrieveRecord: async () => ({}),
  createRecord: async () => ({ id: 'stub' }),
};

function buildConfig(hideNextSteps?: boolean): ICreateRecordWizardConfig {
  return {
    title: 'Create IP Right',
    entityLabel: 'IP right',
    hideFilesStep: true,
    hideNextSteps,
    infoStep: {
      id: 'create-record',
      label: 'IP Right Details',
      canAdvance: () => true,
      renderContent: () => <div>ip right info</div>,
    },
    onFinish: async () => ({ title: 'done', body: <div>ok</div>, actions: <div /> }),
  };
}

function renderWizard(hideNextSteps?: boolean) {
  renderWithProviders(
    <CreateRecordWizard open onClose={jest.fn()} webApi={noopWebApi} config={buildConfig(hideNextSteps)} />
  );
}

describe('CreateRecordWizard — hideNextSteps', () => {
  it('shows the "Next Steps" step when hideNextSteps is undefined (default behavior)', () => {
    renderWizard(undefined);
    expect(screen.queryAllByText('Next Steps').length).toBeGreaterThan(0);
    expect(screen.getByRole('button', { name: 'Next' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Finish' })).not.toBeInTheDocument();
  });

  it('omits the "Next Steps" step when hideNextSteps is true, and the info step carries Finish', () => {
    renderWizard(true);
    expect(screen.queryAllByText('Next Steps').length).toBe(0);
    expect(screen.queryAllByText('IP Right Details').length).toBeGreaterThan(0);
    expect(screen.getByRole('button', { name: 'Finish' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Next' })).not.toBeInTheDocument();
  });
});
