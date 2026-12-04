/**
 * openWhileClosing.test.tsx - a SprkModal that opens in the same update that closes another one is the active modal
 * layer, not hidden behind `aria-hidden` (#1906; Console Quick Start > Create Invoice).
 *
 * Fluent's Dialog makes a modal the active Tabster layer only through focus. When modal A closes as modal B opens, B's
 * surface can be focused before Tabster has built B's layer, so the focus activates nothing; A's layer then goes, Tabster
 * falls back to "no active modal", and its delayed aria-hidden pass hides B too. SprkModal activates its own layer on open.
 *
 * Each test asserts the state AFTER Tabster's 250 ms aria-hidden pass has run.
 */
import * as React from 'react';
import { render, screen, act } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { SprkModal } from '../SprkModal';

const settle = (ms = 600) => act(() => new Promise<void>(resolve => setTimeout(resolve, ms)));

/** Quick Start's shape: a card in modal A launches modal B and closes A in the same click. */
const HandOffHost: React.FC<{ launchB?: boolean }> = ({ launchB = true }) => {
  const [aOpen, setAOpen] = React.useState(true);
  const [bOpen, setBOpen] = React.useState(false);
  return (
    <FluentProvider theme={webLightTheme}>
      <SprkModal open={aOpen} onClose={() => setAOpen(false)} title="Launcher">
        <button
          type="button"
          onClick={() => {
            if (launchB) setBOpen(true);
            setAOpen(false);
          }}
        >
          Launch
        </button>
      </SprkModal>
      <SprkModal open={bOpen} onClose={() => setBOpen(false)} title="Launched">
        <p>launched body</p>
      </SprkModal>
    </FluentProvider>
  );
};

describe('SprkModal opened while another closes (#1906)', () => {
  it('the opened modal stays reachable by role: its surface is not aria-hidden after Tabster settles', async () => {
    render(<HandOffHost />);
    await settle();

    act(() => {
      const launch = screen.getByRole('button', { name: 'Launch' });
      launch.focus();
      launch.click();
    });
    await settle();

    const dialog = screen.getByRole('dialog', { name: 'Launched' });
    expect(dialog).not.toHaveAttribute('aria-hidden');
    expect(screen.queryByRole('dialog', { name: 'Launcher' })).toBeNull();
  });

  it('must not fire: closing the only modal leaves nothing hidden and no dialog behind', async () => {
    render(<HandOffHost launchB={false} />);
    await settle();

    act(() => {
      const launch = screen.getByRole('button', { name: 'Launch' });
      launch.focus();
      launch.click();
    });
    await settle();

    expect(screen.queryByRole('dialog')).toBeNull();
    // Tabster's own focus-trap dummies are aria-hidden by design; nothing else may be.
    expect(document.querySelectorAll('[aria-hidden="true"]:not([data-tabster-dummy])')).toHaveLength(0);
  });
});
