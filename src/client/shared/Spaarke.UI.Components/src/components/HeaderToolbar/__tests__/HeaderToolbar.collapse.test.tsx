/**
 * HeaderToolbar — optional `collapse` prop (ebilling-r1 task 200).
 *
 * With `collapse`, the title is a native button carrying aria-expanded and
 * aria-controls; click, Enter and Space toggle it (native button semantics, so
 * the keyboard path is the browser's, exercised here with user-event). Without
 * `collapse`, the toolbar renders exactly the pre-change markup: a plain <h2>
 * title and no toggle button.
 */

import * as React from 'react';
import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import { HeaderToolbar } from '../HeaderToolbar';
import type { IHeaderToolbarSlot } from '../types';

const IconStub: React.FC<{ label: string }> = ({ label }) => (
  <span data-testid={`icon-${label}`} aria-hidden="true">
    {label}
  </span>
);

const slots: IHeaderToolbarSlot[] = [
  { key: 'note', icon: <IconStub label="note" />, onClick: jest.fn(), tooltip: 'Notes' },
];

/** Caller-owned collapse state, as the PCF owns it. */
const Harness: React.FC<{ onToggleSpy?: () => void; title?: string }> = ({ onToggleSpy, title = 'Financials' }) => {
  const [collapsed, setCollapsed] = React.useState(false);
  return (
    <HeaderToolbar
      title={title}
      iconSlots={slots}
      collapse={{
        collapsed,
        controlsId: 'section-body-1',
        onToggle: () => {
          onToggleSpy?.();
          setCollapsed(c => !c);
        },
      }}
    />
  );
};

describe('HeaderToolbar collapse', () => {
  it('renders the title as a button inside the heading, with aria-expanded and aria-controls', () => {
    renderWithProviders(<Harness />);

    const button = screen.getByRole('button', { name: 'Financials' });
    expect(button).toHaveAttribute('aria-expanded', 'true');
    expect(button).toHaveAttribute('aria-controls', 'section-body-1');
    expect(button).toHaveAttribute('type', 'button');
    expect(screen.getByRole('heading', { level: 2 })).toContainElement(button);
  });

  it('click toggles aria-expanded and the icon strip stays rendered', async () => {
    const user = userEvent.setup();
    renderWithProviders(<Harness />);
    const button = screen.getByRole('button', { name: 'Financials' });

    await user.click(button);
    expect(button).toHaveAttribute('aria-expanded', 'false');
    expect(screen.getByRole('button', { name: 'Notes' })).toBeInTheDocument();

    await user.click(button);
    expect(button).toHaveAttribute('aria-expanded', 'true');
  });

  it('Enter and Space on the focused title toggle it', async () => {
    const user = userEvent.setup();
    const spy = jest.fn();
    renderWithProviders(<Harness onToggleSpy={spy} />);
    const button = screen.getByRole('button', { name: 'Financials' });

    button.focus();
    await user.keyboard('{Enter}');
    expect(button).toHaveAttribute('aria-expanded', 'false');
    await user.keyboard(' ');
    expect(button).toHaveAttribute('aria-expanded', 'true');
    expect(spy).toHaveBeenCalledTimes(2);
  });

  it('still renders a labelled toggle when there is no title, so a collapsed body can be reopened', () => {
    renderWithProviders(<Harness title="" />);
    expect(screen.getByRole('button', { name: 'Show or hide section' })).toHaveAttribute('aria-expanded', 'true');
  });

  it('without collapse: plain h2 title, no toggle button, markup unaffected by an undefined collapse', () => {
    const { container, unmount } = renderWithProviders(<HeaderToolbar title="Financials" iconSlots={slots} />);
    const title = screen.getByTestId('header-toolbar-title');
    expect(title.tagName).toBe('H2');
    expect(title).toHaveTextContent('Financials');
    expect(title.querySelector('button')).toBeNull();
    expect(screen.queryByTestId('header-toolbar-collapse')).toBeNull();
    expect(container.querySelector('[aria-expanded]')).toBeNull();
    // The toolbar subtree only: the FluentProvider wrapper carries a per-render id.
    const before = screen.getByTestId('header-toolbar').outerHTML;
    unmount();

    renderWithProviders(<HeaderToolbar title="Financials" iconSlots={slots} collapse={undefined} />);
    expect(screen.getByTestId('header-toolbar').outerHTML).toBe(before);
  });
});
