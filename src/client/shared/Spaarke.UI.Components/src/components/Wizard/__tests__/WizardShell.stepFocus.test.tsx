/**
 * WizardShell.stepFocus.test.tsx - where keyboard focus goes when the step changes (#4851). Next keeps its DOM node and becomes Finish on the
 * last step, so focus must leave it: otherwise a second Enter submits a step the user has not seen.
 */
import * as React from 'react';
import { act, fireEvent, screen } from '@testing-library/react';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import { WizardShell } from '../WizardShell';
import type { IWizardShellHandle, IWizardShellProps, IWizardStepConfig } from '../wizardShellTypes';

function step(id: string, overrides: Partial<IWizardStepConfig> = {}): IWizardStepConfig {
  return {
    id,
    label: `Step ${id}`,
    renderContent: () => <div data-testid={`content-${id}`}>content-{id}</div>,
    canAdvance: () => true,
    ...overrides,
  };
}

function props(overrides: Partial<IWizardShellProps> = {}): IWizardShellProps {
  return {
    open: true,
    title: 'Create',
    steps: [step('a'), step('b')],
    onClose: jest.fn(),
    onFinish: jest.fn().mockResolvedValue(undefined),
    ...overrides,
  };
}

const button = (name: string) => screen.getByRole('button', { name });
/** A keyboard or mouse press: the button has focus when its click arrives. */
const press = (name: string) => {
  button(name).focus();
  fireEvent.click(button(name));
};

describe.each([
  ['modal', false],
  ['embedded', true],
])('WizardShell step focus (%s)', (_name, embedded) => {
  it('Next moves focus off the button that became Finish, onto the new step, named after it', () => {
    renderWithProviders(<WizardShell {...props({ embedded })} />);
    press('Next');
    expect(button('Finish')).not.toHaveFocus();
    expect(screen.getByRole('group', { name: 'Step b' })).toHaveFocus();
    expect(screen.getByRole('group', { name: 'Step b' })).toContainElement(screen.getByTestId('content-b'));
  });

  it('Back and Skip do the same, also when the pressed button is gone on the new step', () => {
    renderWithProviders(<WizardShell {...props({ embedded, steps: [step('a', { isSkippable: true }), step('b')] })} />);
    press('Skip');
    expect(screen.getByRole('group', { name: 'Step b' })).toHaveFocus();
    press('Back');
    expect(screen.getByRole('group', { name: 'Step a' })).toHaveFocus();
  });

  it('a control the new step focuses itself keeps the focus', () => {
    function Focused() {
      const ref = React.useRef<HTMLInputElement>(null);
      React.useEffect(() => ref.current?.focus(), []);
      return <input aria-label="Name" ref={ref} />;
    }
    renderWithProviders(
      <WizardShell {...props({ embedded, steps: [step('a'), step('b', { renderContent: () => <Focused /> })] })} />
    );
    press('Next');
    expect(screen.getByRole('textbox', { name: 'Name' })).toHaveFocus();
  });
});

describe('WizardShell step focus: footer override', () => {
  it('goNext from a host footer moves focus to the new step', () => {
    renderWithProviders(
      <WizardShell {...props({ footer: ctx => ({ end: <button onClick={ctx.goNext}>Forward</button> }) })} />
    );
    press('Forward');
    expect(screen.getByRole('group', { name: 'Step b' })).toHaveFocus();
  });
});

describe('WizardShell step focus: must not fire', () => {
  it.each([
    ['modal', false],
    ['embedded', true],
  ])('a late move (%s) leaves focus in a dialog the user opened above the wizard meanwhile', (_name, embedded) => {
    const shell = React.createRef<IWizardShellHandle>();
    renderWithProviders(
      <>
        <WizardShell {...props({ embedded })} ref={shell} />
        <div role="alertdialog" aria-label="Discard this?">
          <button>Keep editing</button>
        </div>
      </>
    );
    const keep = screen.getByText('Keep editing');
    keep.focus();
    act(() => shell.current?.nextStep());
    expect(screen.getByTestId('content-b')).toBeInTheDocument();
    expect(keep).toHaveFocus();
  });

  it('opening the wizard and re-rendering it without a step move leave the content area as it was', () => {
    const { rerender } = renderWithProviders(<WizardShell {...props({ embedded: true })} />);
    expect(document.body).toHaveFocus();
    expect(screen.queryByRole('group')).toBeNull();
    button('Next').focus();
    rerender(<WizardShell {...props({ embedded: true, title: 'Renamed' })} />);
    expect(button('Next')).toHaveFocus();
  });
});
