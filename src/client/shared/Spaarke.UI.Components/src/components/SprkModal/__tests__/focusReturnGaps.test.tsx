/**
 * focusReturnGaps.test.tsx - focus return for a SprkModal opened from inside another open dialog (#2707), and the
 * aria-hidden state of a child opened right after its parent (#2704).
 *
 * #2707 moved three cases into SprkModal that the external SPA used to work around (`restoreFocusTo` /
 * `currentFocusTarget`, R4 task 004 fix round 1 and D-50):
 *  1. the opener is gone or cannot take focus when the child closes: the dialog it sat in gets focus;
 *  2. the opener gets focus back and is removed right after (a re-read withdraws the action): the dialog gets focus;
 *  3. the opener is an item of a popup menu portalled outside the dialog: focus goes to the menu's trigger button.
 * Every case has must-fire tests and must-not-fire tests (the opener-still-present path is unchanged). Each test asserts
 * where focus ENDS, after the restore's timer and bounded retry have run.
 */
import * as React from 'react';
import { render, screen, waitFor, act } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { SprkModal } from '../SprkModal';

const Provider: React.FC<{ children: React.ReactNode }> = ({ children }) => (
  <FluentProvider theme={webLightTheme}>{children}</FluentProvider>
);

/** Lets the restore's setTimeout(0) and its 50 ms retries all run. */
const settle = (ms = 400) => act(() => new Promise<void>(resolve => setTimeout(resolve, ms)));
const active = () => document.activeElement;
/** Generous under a loaded machine (FAILURE-MODES G-24): the return runs on timers and a bounded retry. */
const WAIT = { timeout: 5000 };

/** The opener gets real focus first, as a click does. */
function openWithClick(button: HTMLElement): void {
  act(() => {
    button.focus();
    button.click();
  });
}

/** Tabster may mark a dialog aria-hidden in jsdom (FAILURE-MODES G-21), so dialogs and their controls are read with `hidden`. */
const dialogNamed = (name: string): HTMLElement => screen.getByRole('dialog', { name, hidden: true });
const buttonNamed = (name: string): HTMLElement => screen.getByRole('button', { name, hidden: true });

// --- A record dialog with a child dialog opened from a button inside it --------------------------------------------

interface RecordHostApi {
  setShowOpener: (show: boolean) => void;
  setOpenerDisabled: (disabled: boolean) => void;
}
let recordApi: RecordHostApi | null = null;

const RecordHost: React.FC<{ onChildClose?: () => void }> = ({ onChildClose }) => {
  const [record, setRecord] = React.useState(false);
  const [child, setChild] = React.useState(false);
  const [showOpener, setShowOpener] = React.useState(true);
  const [openerDisabled, setOpenerDisabled] = React.useState(false);
  recordApi = { setShowOpener, setOpenerDisabled };
  const closeChild = (): void => {
    onChildClose?.();
    setChild(false);
  };
  return (
    <Provider>
      <button type="button" onClick={() => setRecord(true)}>
        Open record
      </button>
      <SprkModal open={record} onClose={() => setRecord(false)} title="Record">
        {showOpener && (
          <button type="button" disabled={openerDisabled} onClick={() => setChild(true)}>
            New message
          </button>
        )}
        <button type="button">Other</button>
        <SprkModal
          open={child}
          onClose={closeChild}
          title="Child"
          footerStart={
            <button type="button" onClick={closeChild}>
              Child Cancel
            </button>
          }
        >
          <p>child body</p>
        </SprkModal>
      </SprkModal>
    </Provider>
  );
};

/** Opens the record, then the child from "New message"; returns the record dialog and the opener. */
async function openRecordThenChild(): Promise<{ record: HTMLElement; opener: HTMLElement }> {
  openWithClick(screen.getByRole('button', { name: 'Open record' }));
  await screen.findByRole('dialog', { name: 'Record', hidden: true });
  const opener = buttonNamed('New message');
  openWithClick(opener);
  await screen.findByRole('dialog', { name: 'Child', hidden: true });
  await waitFor(() => expect(dialogNamed('Child').contains(active())).toBe(true), WAIT);
  return { record: dialogNamed('Record'), opener };
}

function closeChildWithCancel(): void {
  act(() => buttonNamed('Child Cancel').click());
}

describe('#2707 gap 1: the opener is gone or cannot take focus when the child closes', () => {
  afterEach(() => {
    recordApi = null;
  });

  it('must fire: the opener was removed while the child was open: focus goes to the record dialog it sat in', async () => {
    render(<RecordHost />);
    const { record } = await openRecordThenChild();
    act(() => recordApi!.setShowOpener(false));

    closeChildWithCancel();

    await waitFor(() => expect(active()).toBe(record), WAIT);
    await settle();
    expect(active()).toBe(record);
  });

  it('must fire: the opener is disabled when the child closes: focus goes to the record dialog', async () => {
    render(<RecordHost />);
    const { record, opener } = await openRecordThenChild();
    act(() => recordApi!.setOpenerDisabled(true));

    closeChildWithCancel();

    await waitFor(() => expect(active()).toBe(record), WAIT);
    expect(opener).toBeDisabled();
  });

  it('must fire: the opener is there but refuses focus (hidden, not focusable): focus goes to the record dialog', async () => {
    render(<RecordHost />);
    const { record, opener } = await openRecordThenChild();
    // jsdom has no layout, so a hidden button still takes focus there; model a browser refusing it.
    const realFocus = HTMLElement.prototype.focus;
    const focusSpy = jest.spyOn(HTMLElement.prototype, 'focus').mockImplementation(function (
      this: HTMLElement,
      ...args
    ) {
      if (this === opener) return;
      realFocus.apply(this, args);
    });
    try {
      closeChildWithCancel();
      await waitFor(() => expect(active()).toBe(record), WAIT);
    } finally {
      focusSpy.mockRestore();
    }
  });

  it('must not fire: the opener is still there: focus goes back to it, not to the record dialog', async () => {
    render(<RecordHost />);
    const { opener } = await openRecordThenChild();

    closeChildWithCancel();

    await waitFor(() => expect(active()).toBe(opener), WAIT);
    await settle();
    expect(active()).toBe(opener);
  });

  it('must not fire: an opener on the page (no dialog around it) that was removed: focus is not forced anywhere', async () => {
    const PageHost: React.FC = () => {
      const [open, setOpen] = React.useState(false);
      const [showOpener, setShowOpener] = React.useState(true);
      return (
        <Provider>
          {showOpener && (
            <button type="button" onClick={() => setOpen(true)}>
              Open it
            </button>
          )}
          <SprkModal
            open={open}
            onClose={() => {
              setShowOpener(false);
              setOpen(false);
            }}
            title="T"
          >
            <p>body</p>
          </SprkModal>
        </Provider>
      );
    };
    render(<PageHost />);
    openWithClick(screen.getByRole('button', { name: 'Open it' }));
    await screen.findByRole('dialog');
    act(() => screen.getByRole('button', { name: /close/i }).click());
    await settle();
    expect(screen.queryByRole('dialog', { hidden: true })).toBeNull();
    expect(active()).toBe(document.body);
  });
});

describe('#2707 gap 2: the opener gets focus back and is removed right after', () => {
  afterEach(() => {
    recordApi = null;
  });

  it('must fire: the re-read removes the opener after it took focus back: focus goes to the record dialog', async () => {
    render(<RecordHost />);
    const { record, opener } = await openRecordThenChild();
    closeChildWithCancel();
    await waitFor(() => expect(active()).toBe(opener), WAIT);

    // The withdrawn action's render lands after the child has closed and focus went back.
    act(() => recordApi!.setShowOpener(false));

    expect(opener.isConnected).toBe(false);
    await waitFor(() => expect(active()).toBe(record), WAIT);
  });

  it('must not fire: the user moved focus to another control first: removing the opener leaves it there', async () => {
    render(<RecordHost />);
    const { opener } = await openRecordThenChild();
    closeChildWithCancel();
    await waitFor(() => expect(active()).toBe(opener), WAIT);
    const other = buttonNamed('Other');
    act(() => other.focus());

    act(() => recordApi!.setShowOpener(false));
    await settle();

    expect(active()).toBe(other);
  });

  it('must not fire: the opener stays: focus stays on it', async () => {
    render(<RecordHost />);
    const { opener } = await openRecordThenChild();
    closeChildWithCancel();
    await waitFor(() => expect(active()).toBe(opener), WAIT);
    act(() => recordApi!.setOpenerDisabled(false)); // an unrelated re-render of the record
    await settle();
    expect(active()).toBe(opener);
  });
});

// --- A record dialog whose child is opened from a menu portalled outside it (D-50) ---------------------------------

const MenuHost: React.FC<{ triggerExpanded?: boolean; decoy?: boolean }> = ({ triggerExpanded = true, decoy = false }) => {
  const [record, setRecord] = React.useState(false);
  const [menuOpen, setMenuOpen] = React.useState(false);
  const [child, setChild] = React.useState(false);
  const closeChild = (): void => setChild(false);
  return (
    <Provider>
      <button type="button" onClick={() => setRecord(true)}>
        Open record
      </button>
      <SprkModal open={record} onClose={() => setRecord(false)} title="Record">
        <button
          type="button"
          aria-haspopup="menu"
          aria-expanded={menuOpen && triggerExpanded ? 'true' : 'false'}
          aria-controls={menuOpen ? 'more-menu' : undefined}
          onClick={() => setMenuOpen(true)}
        >
          More actions
        </button>
        <button type="button" onClick={() => setChild(true)}>
          Refresh
        </button>
        <SprkModal
          open={child}
          onClose={closeChild}
          title="Child"
          footerStart={
            <button type="button" onClick={closeChild}>
              Child Cancel
            </button>
          }
        >
          <p>child body</p>
        </SprkModal>
      </SprkModal>
      {/* Rendered outside the record dialog, as Fluent portals a menu. */}
      {menuOpen && (
        <div role="menu" id="more-menu" aria-label="More actions">
          <div
            role="menuitem"
            tabIndex={-1}
            onClick={() => {
              setMenuOpen(false);
              setChild(true);
            }}
          >
            Delete request
          </div>
        </div>
      )}
      {decoy && (
        <button type="button" aria-haspopup="menu" aria-expanded="true">
          Another open menu
        </button>
      )}
    </Provider>
  );
};

async function openRecordAndMenu(): Promise<{ record: HTMLElement; more: HTMLElement }> {
  openWithClick(screen.getByRole('button', { name: 'Open record' }));
  await screen.findByRole('dialog', { name: 'Record', hidden: true });
  const more = buttonNamed('More actions');
  openWithClick(more);
  await screen.findByRole('menu', { hidden: true });
  return { record: dialogNamed('Record'), more };
}

function chooseMenuItem(): void {
  openWithClick(screen.getByRole('menuitem', { name: 'Delete request', hidden: true }));
}

describe('#2707 gap 3: the opener is an item of a popup menu portalled outside the dialog', () => {
  it('must fire: focus goes back to the menu button inside the record (the item is gone)', async () => {
    render(<MenuHost />);
    const { more } = await openRecordAndMenu();
    chooseMenuItem();
    await screen.findByRole('dialog', { name: 'Child', hidden: true });
    expect(screen.queryByRole('menu', { hidden: true })).toBeNull();

    closeChildWithCancel();

    await waitFor(() => expect(active()).toBe(more), WAIT);
    await settle();
    expect(active()).toBe(more);
  });

  it('must fire: the menu button named by aria-controls wins over a later open menu button', async () => {
    render(<MenuHost decoy />);
    const { more } = await openRecordAndMenu();
    chooseMenuItem();
    await screen.findByRole('dialog', { name: 'Child', hidden: true });

    closeChildWithCancel();

    await waitFor(() => expect(active()).toBe(more), WAIT);
  });

  it('must fire: with no open menu button found, focus lands in the topmost dialog (the record), not on the page body', async () => {
    render(<MenuHost triggerExpanded={false} />);
    const { record } = await openRecordAndMenu();
    chooseMenuItem();
    await screen.findByRole('dialog', { name: 'Child', hidden: true });

    closeChildWithCancel();

    await waitFor(() => expect(active()).toBe(record), WAIT);
  });

  it('must not fire: a control inside the dialog stays the opener even while a menu button there is expanded', async () => {
    render(<MenuHost />);
    await openRecordAndMenu();
    const refresh = buttonNamed('Refresh');
    openWithClick(refresh);
    await screen.findByRole('dialog', { name: 'Child', hidden: true });

    closeChildWithCancel();

    await waitFor(() => expect(active()).toBe(refresh), WAIT);
    await settle();
    expect(active()).toBe(refresh);
  });
});

// --- #2704: a child opened right after its parent is not left aria-hidden ------------------------------------------

describe('#2704: a child SprkModal opened right after its parent opens', () => {
  it('must fire: with no settle wait between the two opens, the child is not aria-hidden while the record behind it is', async () => {
    render(<RecordHost />);
    act(() => {
      const openRecord = screen.getByRole('button', { name: 'Open record' });
      openRecord.focus();
      openRecord.click();
    });
    // No wait: the child opens while the record's Tabster modal layer is still being set up.
    openWithClick(buttonNamed('New message'));

    // Past Tabster's deferred aria-hidden pass (~250 ms).
    await settle(700);

    const child = dialogNamed('Child');
    expect(child.closest('[aria-hidden="true"]')).toBeNull();
    expect(buttonNamed('Other').closest('[aria-hidden="true"]')).not.toBeNull();
    expect(screen.getByRole('dialog', { name: 'Child' })).toBe(child);
  });
});
