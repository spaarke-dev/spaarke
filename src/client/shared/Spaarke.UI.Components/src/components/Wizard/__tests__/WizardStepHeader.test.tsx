/**
 * WizardStepHeader.test.tsx - the step title and subtitle render as separate block-level elements (#3358).
 */
import * as React from 'react';
import { screen } from '@testing-library/react';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import { WizardStepHeader } from '../WizardStepHeader';

describe('WizardStepHeader', () => {
  it('renders the title as an h2 and the subtitle as a p, neither inline', () => {
    renderWithProviders(<WizardStepHeader title="Event Details" subtitle="Enter the details." />);

    const title = screen.getByRole('heading', { level: 2, name: 'Event Details' });
    const subtitle = screen.getByText('Enter the details.');

    expect(title.tagName).toBe('H2');
    expect(subtitle.tagName).toBe('P');
    // Block-level elements (not Fluent's default inline span) so they cannot run onto one line.
    expect(window.getComputedStyle(title).display).not.toBe('inline');
    expect(window.getComputedStyle(subtitle).display).not.toBe('inline');
    // Subtitle follows the title as a separate element.
    expect(title.nextElementSibling).toBe(subtitle);
  });

  it('renders only the h2 when no subtitle is given', () => {
    const { container } = renderWithProviders(<WizardStepHeader title="Only a title" />);

    expect(screen.getByRole('heading', { level: 2, name: 'Only a title' })).toBeInTheDocument();
    expect(container.querySelector('p')).toBeNull();
  });

  it('accepts a React node as the subtitle', () => {
    renderWithProviders(<WizardStepHeader title="T" subtitle={<em data-testid="rich">rich</em>} />);

    expect(screen.getByTestId('rich').closest('p')).not.toBeNull();
  });

  it('applies className to the wrapper', () => {
    const { container } = renderWithProviders(<WizardStepHeader title="T" subtitle="S" className="custom-wrapper" />);

    const wrapper = container.querySelector('.custom-wrapper');
    expect(wrapper).not.toBeNull();
    expect(wrapper?.querySelector('h2')).not.toBeNull();
  });
});
