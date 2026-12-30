/**
 * RecordHeaderShell — collapse driven by the toolbar's optional `collapse`
 * prop (ebilling-r1 task 200). Collapsed: the body (with the button's
 * aria-controls id) stays in the DOM but hidden and empty, and the toolbar
 * stays. Without `collapse`: the body has no id and no hidden attribute.
 */

import * as React from 'react';
import { screen } from '@testing-library/react';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import { RecordHeaderShell } from '../RecordHeaderShell';
import type { IHeaderToolbarProps } from '../../HeaderToolbar';

const toolbar = (collapsed?: boolean): IHeaderToolbarProps => ({
  title: 'Financials',
  iconSlots: [],
  ...(collapsed === undefined ? {} : { collapse: { collapsed, onToggle: jest.fn(), controlsId: 'fin-body' } }),
});

describe('RecordHeaderShell collapse', () => {
  it('collapsed: body hidden and children not rendered; toolbar still rendered', () => {
    renderWithProviders(
      <RecordHeaderShell toolbar={toolbar(true)}>
        <div data-testid="child">body</div>
      </RecordHeaderShell>
    );
    const body = screen.getByTestId('record-header-shell-body');
    expect(body).toHaveAttribute('id', 'fin-body');
    expect(body).toHaveAttribute('hidden');
    expect(screen.queryByTestId('child')).toBeNull();
    expect(screen.getByTestId('header-toolbar')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Financials' })).toHaveAttribute('aria-controls', 'fin-body');
  });

  it('collapsed wins over loading: no skeleton while collapsed', () => {
    renderWithProviders(
      <RecordHeaderShell toolbar={toolbar(true)} loading>
        <div />
      </RecordHeaderShell>
    );
    expect(screen.queryByTestId('record-header-shell-skeleton')).toBeNull();
  });

  it('expanded: body carries the id, is not hidden, and renders children', () => {
    renderWithProviders(
      <RecordHeaderShell toolbar={toolbar(false)}>
        <div data-testid="child">body</div>
      </RecordHeaderShell>
    );
    const body = screen.getByTestId('record-header-shell-body');
    expect(body).toHaveAttribute('id', 'fin-body');
    expect(body).not.toHaveAttribute('hidden');
    expect(screen.getByTestId('child')).toBeInTheDocument();
  });

  it('without collapse: body has no id and no hidden attribute (pre-change markup)', () => {
    renderWithProviders(
      <RecordHeaderShell toolbar={toolbar()}>
        <div data-testid="child">body</div>
      </RecordHeaderShell>
    );
    const body = screen.getByTestId('record-header-shell-body');
    expect(body).not.toHaveAttribute('id');
    expect(body).not.toHaveAttribute('hidden');
    expect(screen.getByTestId('child')).toBeInTheDocument();
    expect(screen.queryByTestId('header-toolbar-collapse')).toBeNull();
  });
});
