/**
 * WizardShell.messageBar.test.tsx - #3898 (the Create Matter wizard's project filing banner overlapped the Enter Info heading).
 *
 * Cause. The step content area is a column flex container that scrolls (`overflow-y: auto`) when the step is taller than the
 * dialog. A flex item shrinks to fit unless its automatic minimum height (its content) stops it. A Fluent MessageBar root
 * declares an explicit `min-height: 36px`, which REPLACES that automatic minimum, so the bar is squashed to 36px while its
 * text and radio options overflow it and paint over the next sibling (the step heading). The shell keeps any MessageBar
 * that is a direct child of the content area at its content height.
 *
 * jsdom has no layout, so the test asserts the rule the shell ships for that child: the computed `flex-shrink` of a
 * MessageBar placed directly in a step is 0, and a plain sibling keeps the default (1). It fails on the shell without the rule.
 */
import * as React from 'react';
import { screen } from '@testing-library/react';
import { MessageBar, MessageBarBody } from '@fluentui/react-components';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import { WizardShell } from '../WizardShell';
import type { IWizardStepConfig } from '../wizardShellTypes';

const infoStep: IWizardStepConfig = {
  id: 'info',
  label: 'Enter Info',
  canAdvance: () => true,
  // A multi-child fragment, as the Create Matter wizard's info step renders: the banner, then the step.
  renderContent: () => (
    <>
      <MessageBar intent="warning" layout="multiline" data-testid="banner">
        <MessageBarBody>The project is filed under another matter. Move it to the new matter?</MessageBarBody>
      </MessageBar>
      <div data-testid="step-root">
        <h2>Enter Info</h2>
      </div>
    </>
  ),
};

describe('WizardShell content area keeps a MessageBar at its content height (#3898)', () => {
  it('a MessageBar placed directly in a step does not shrink; the step root beside it keeps the default', () => {
    renderWithProviders(
      <WizardShell open title="Create Matter" steps={[infoStep]} onClose={jest.fn()} onFinish={jest.fn()} />
    );

    const banner = screen.getByTestId('banner');
    const stepRoot = screen.getByTestId('step-root');
    expect(banner.parentElement).toBe(stepRoot.parentElement);

    expect(window.getComputedStyle(banner).flexShrink).toBe('0');
    expect(window.getComputedStyle(stepRoot).flexShrink).not.toBe('0');
  });
});
