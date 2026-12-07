/**
 * WizardShell.successScreen.test.tsx - the additive `successScreen` prop: a success screen the host shows and takes away
 * itself (the decision wizard's "Decision recorded", whose save ends in `resetKey`, not in `onFinish`'s return value).
 * Absent, nothing changes: only the success screen `onFinish` returns is shown.
 */
import * as React from 'react';
import { fireEvent, screen, waitFor } from '@testing-library/react';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import { WizardShell } from '../WizardShell';
import type { IWizardShellProps, IWizardStepConfig, IWizardSuccessConfig } from '../wizardShellTypes';

function step(id: string): IWizardStepConfig {
  return {
    id,
    label: `Step ${id}`,
    renderContent: () => <div data-testid={`content-${id}`}>content-{id}</div>,
    canAdvance: () => true,
  };
}

function props(overrides: Partial<IWizardShellProps> = {}): IWizardShellProps {
  return {
    open: true,
    title: 'Decide',
    steps: [step('a'), step('b')],
    onClose: jest.fn(),
    onFinish: jest.fn().mockResolvedValue(undefined),
    ...overrides,
  };
}

const success = (onDone: () => void): IWizardSuccessConfig => ({
  icon: null,
  title: 'All done',
  body: <span data-testid="host-success-body">recorded</span>,
  actions: (
    <button type="button" onClick={onDone}>
      Done
    </button>
  ),
});

const button = (name: string) => screen.getByRole('button', { name: new RegExp(`^${name}$`, 'i') });
const maybeButton = (name: string) => screen.queryByRole('button', { name: new RegExp(`^${name}$`, 'i') });

describe('WizardShell successScreen', () => {
  it('while set, it replaces the step content and its actions are the whole footer', () => {
    const onDone = jest.fn();
    renderWithProviders(<WizardShell {...props({ successScreen: success(onDone) })} />);
    expect(screen.getByText('All done')).toBeInTheDocument();
    expect(screen.getByTestId('host-success-body')).toBeInTheDocument();
    expect(screen.queryByTestId('content-a')).toBeNull();
    // No standard footer: no Cancel, no Next.
    expect(maybeButton('Cancel')).toBeNull();
    expect(maybeButton('Next')).toBeNull();
    fireEvent.click(button('Done'));
    expect(onDone).toHaveBeenCalledTimes(1);
  });

  it('also replaces a footer override (the override applies to the steps only)', () => {
    renderWithProviders(
      <WizardShell
        {...props({
          successScreen: success(jest.fn()),
          footer: () => ({ end: <button type="button">Override</button> }),
        })}
      />
    );
    expect(maybeButton('Override')).toBeNull();
    expect(button('Done')).toBeInTheDocument();
  });

  it('set back to null, the steps and the footer come back where they were', () => {
    const { rerender } = renderWithProviders(<WizardShell {...props()} />);
    fireEvent.click(button('Next'));
    expect(screen.getByTestId('content-b')).toBeInTheDocument();
    rerender(<WizardShell {...props({ successScreen: success(jest.fn()) })} />);
    expect(screen.queryByTestId('content-b')).toBeNull();
    rerender(<WizardShell {...props({ successScreen: null })} />);
    expect(screen.getByTestId('content-b')).toBeInTheDocument();
    expect(button('Back')).toBeInTheDocument();
  });

  it('absent, the success screen onFinish returns is shown as before', async () => {
    const onFinish = jest.fn().mockResolvedValue(success(jest.fn()));
    renderWithProviders(<WizardShell {...props({ steps: [step('a')], onFinish })} />);
    fireEvent.click(button('Finish'));
    await waitFor(() => expect(screen.getByText('All done')).toBeInTheDocument());
    expect(screen.queryByTestId('content-a')).toBeNull();
  });
});
