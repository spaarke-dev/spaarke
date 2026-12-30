/**
 * HeaderToolbar — optional slot flag `disabledFocusable` (ebilling-r1 task 200).
 *
 * With the flag the slot button stays in the tab order and keeps focus, is
 * announced as unavailable (aria-disabled) and ignores clicks. Without it the
 * slot renders exactly as before: no aria-disabled, clickable.
 */

import * as React from 'react';
import { fireEvent, screen } from '@testing-library/react';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import { HeaderToolbar } from '../HeaderToolbar';
import type { IHeaderToolbarSlot } from '../types';

const IconStub: React.FC = () => <span aria-hidden="true">i</span>;

function slot(extra: Partial<IHeaderToolbarSlot> = {}): IHeaderToolbarSlot {
  return { key: 'refresh', icon: <IconStub />, onClick: jest.fn(), tooltip: 'Refresh', ...extra };
}

describe('HeaderToolbar slot disabledFocusable', () => {
  it('keeps the button focusable, marks it aria-disabled and ignores clicks', () => {
    const onClick = jest.fn();
    renderWithProviders(<HeaderToolbar title="T" iconSlots={[slot({ onClick, disabledFocusable: true })]} />);
    const button = screen.getByTestId('header-toolbar-button-refresh');

    expect(button).toHaveAttribute('aria-disabled', 'true');
    expect(button).not.toHaveAttribute('disabled');
    button.focus();
    expect(document.activeElement).toBe(button);
    fireEvent.click(button);
    expect(onClick).not.toHaveBeenCalled();
  });

  it('without the flag (or false) the slot markup is unchanged and clickable', () => {
    const onClick = jest.fn();
    const { unmount } = renderWithProviders(<HeaderToolbar title="T" iconSlots={[slot({ onClick })]} />);
    const button = screen.getByTestId('header-toolbar-button-refresh');
    expect(button).not.toHaveAttribute('aria-disabled');
    fireEvent.click(button);
    expect(onClick).toHaveBeenCalledTimes(1);
    const before = screen.getByTestId('header-toolbar').outerHTML;
    unmount();

    renderWithProviders(<HeaderToolbar title="T" iconSlots={[slot({ onClick, disabledFocusable: false })]} />);
    expect(screen.getByTestId('header-toolbar').outerHTML).toBe(before);
  });
});
