/**
 * DataGridPageShell.themeToggle.test -- the opt-in `showThemeToggle` prop (spec FR-19, task 042).
 *
 * Must-fire: with `showThemeToggle` true the shell renders one Light/Dark toggle in the strip above the grid.
 * Must-not-fire pairs: with the prop false or omitted the shell renders no toggle and no strip, so every existing
 * consumer is unchanged. The grid itself is a stand-in: only the shell's own output is under test.
 */
import * as React from 'react';
import { render, screen } from '@testing-library/react';
import { DataGridPageShell } from '../DataGridPageShell';
import type { IDataverseClient } from '../../../services/IDataverseClient';

jest.mock('../DataGrid', () => ({
  DataGrid: () => <div data-testid="grid-stub" />,
}));

// The shell must not construct an Xrm client in jsdom: pass one in.
const CLIENT = {} as unknown as IDataverseClient;

// The toggle's accessible name starts "Current theme:" (ThemeToggle.tsx).
const TOGGLE_NAME = /current theme/i;

describe('DataGridPageShell showThemeToggle', () => {
  it('renders exactly one theme toggle, above the grid, when showThemeToggle is true', () => {
    render(<DataGridPageShell configId="cfg" dataverseClient={CLIENT} showThemeToggle />);

    expect(screen.getAllByRole('button', { name: TOGGLE_NAME })).toHaveLength(1);
    const strip = screen.getByTestId('datagrid-theme-strip');
    const grid = screen.getByTestId('grid-stub');
    expect(strip.contains(screen.getByRole('button', { name: TOGGLE_NAME }))).toBe(true);
    // The strip comes before the grid in document order.
    expect(strip.compareDocumentPosition(grid) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('renders no toggle and no strip when showThemeToggle is false', () => {
    render(<DataGridPageShell configId="cfg" dataverseClient={CLIENT} showThemeToggle={false} />);

    expect(screen.queryByRole('button', { name: TOGGLE_NAME })).toBeNull();
    expect(screen.queryByTestId('datagrid-theme-strip')).toBeNull();
    expect(screen.getByTestId('grid-stub')).toBeTruthy();
  });

  it('renders no toggle and no strip when showThemeToggle is omitted (existing consumers)', () => {
    render(<DataGridPageShell configId="cfg" dataverseClient={CLIENT} />);

    expect(screen.queryByRole('button', { name: TOGGLE_NAME })).toBeNull();
    expect(screen.queryByTestId('datagrid-theme-strip')).toBeNull();
    expect(screen.getByTestId('grid-stub')).toBeTruthy();
  });
});
