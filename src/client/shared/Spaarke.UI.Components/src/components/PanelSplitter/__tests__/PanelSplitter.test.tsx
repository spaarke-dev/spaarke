/**
 * PanelSplitter: the default vertical divider is unchanged, and the additive `orientation="horizontal"` mode (stacked panels,
 * ebilling-r1 Invoice Review right pane) reports itself as a horizontal separator with its own name and still wires the caller's handlers.
 */
import * as React from 'react';
import { render, screen, fireEvent } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { PanelSplitter } from '../PanelSplitter';

const renderWithTheme = (ui: React.ReactElement) => render(<FluentProvider theme={webLightTheme}>{ui}</FluentProvider>);

const handlers = () => ({ onMouseDown: jest.fn(), onKeyDown: jest.fn(), onDoubleClick: jest.fn() });

describe('PanelSplitter', () => {
  it('defaults to a vertical separator named "Resize panels"', () => {
    renderWithTheme(<PanelSplitter {...handlers()} isDragging={false} currentRatio={0.6} />);
    const sep = screen.getByRole('separator');
    expect(sep.getAttribute('aria-orientation')).toBe('vertical');
    expect(sep.getAttribute('aria-label')).toBe('Resize panels');
    expect(sep.getAttribute('aria-valuenow')).toBe('60');
  });

  it('horizontal mode reports a horizontal separator with the given name and calls the handlers', () => {
    const h = handlers();
    renderWithTheme(
      <PanelSplitter
        {...h}
        isDragging={false}
        currentRatio={0.25}
        orientation="horizontal"
        ariaLabel="Resize row details and document"
      />
    );
    const sep = screen.getByRole('separator', { name: 'Resize row details and document' });
    expect(sep.getAttribute('aria-orientation')).toBe('horizontal');
    expect(sep.getAttribute('aria-valuenow')).toBe('25');
    fireEvent.mouseDown(sep);
    fireEvent.keyDown(sep, { key: 'ArrowDown' });
    fireEvent.doubleClick(sep);
    expect(h.onMouseDown).toHaveBeenCalledTimes(1);
    expect(h.onKeyDown).toHaveBeenCalledTimes(1);
    expect(h.onDoubleClick).toHaveBeenCalledTimes(1);
  });
});
