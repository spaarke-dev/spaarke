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
import * as ReactDOM from 'react-dom';
import { render, screen, waitFor, act, within } from '@testing-library/react';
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

/**
 * The dialog whose `aria-labelledby` title reads `name`. Tabster marks the dialogs behind an active modal aria-hidden on a
 * deferred pass (~250 ms; FAILURE-MODES G-21), and an aria-hidden element has NO accessible name (accname step 2A in
 * dom-accessibility-api, whatever `hidden: true` says), so `getByRole('dialog', { name })` finds the record dialog behind
 * a child only when that pass has not run yet. The title is read directly, so the answer does not depend on the race.
 */
const dialogNamed = (name: string, root: HTMLElement = document.body): HTMLElement => {
  const titled = Array.from(root.querySelectorAll<HTMLElement>('[role="dialog"]')).filter(
    dialog =>
      (dialog.getAttribute('aria-labelledby') ?? '')
        .split(/\s+/)
        .filter(Boolean)
        .map(id => dialog.ownerDocument.getElementById(id)?.textContent?.trim() ?? '')
        .join(' ') === name
  );
  if (titled.length !== 1) throw new Error(`Expected one dialog titled "${name}", found ${titled.length}`);
  return titled[0];
};
/** Tabster may mark a dialog aria-hidden in jsdom (FAILURE-MODES G-21), so controls are read with `hidden`. */
const buttonNamed = (name: string): HTMLElement => screen.getByRole('button', { name, hidden: true });

// --- A record dialog with a child dialog opened from a button inside it --------------------------------------------

interface RecordHostApi {
  setShowOpener: (show: boolean) => void;
  setOpenerDisabled: (disabled: boolean) => void;
  setShowNote: (show: boolean) => void;
}
let recordApi: RecordHostApi | null = null;

const RecordHost: React.FC<{ onChildClose?: () => void; targetDocument?: Document }> = ({
  onChildClose,
  targetDocument,
}) => {
  const [record, setRecord] = React.useState(false);
  const [child, setChild] = React.useState(false);
  const [showOpener, setShowOpener] = React.useState(true);
  const [openerDisabled, setOpenerDisabled] = React.useState(false);
  const [showNote, setShowNote] = React.useState(false);
  recordApi = { setShowOpener, setOpenerDisabled, setShowNote };
  const closeChild = (): void => {
    onChildClose?.();
    setChild(false);
  };
  return (
    <FluentProvider theme={webLightTheme} targetDocument={targetDocument}>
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
        {showNote && <span>Saved</span>}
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
    </FluentProvider>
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

  it('must fire: the opener stays disabled through the retries: focus goes to the record dialog (on the last attempt)', async () => {
    render(<RecordHost />);
    const { record, opener } = await openRecordThenChild();
    act(() => recordApi!.setOpenerDisabled(true));

    closeChildWithCancel();

    await waitFor(() => expect(active()).toBe(record), WAIT);
    expect(opener).toBeDisabled();
  });

  it('must not fire: an opener disabled at close but enabled again within the retries gets focus back', async () => {
    // A briefly busy opener (a FormModal button that opened a nested ConfirmModal): the retries wait for it rather than
    // hand focus to the dialog at once.
    render(<RecordHost />);
    const { record, opener } = await openRecordThenChild();
    act(() => recordApi!.setOpenerDisabled(true));

    closeChildWithCancel();
    await settle(120); // a couple of the 50 ms retries have run while it is disabled
    expect(active()).not.toBe(record);
    act(() => recordApi!.setOpenerDisabled(false));

    await waitFor(() => expect(active()).toBe(opener), WAIT);
    await settle();
    expect(active()).toBe(opener);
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

describe('#2707 gap 1 in a frame: an opener that takes no focus', () => {
  // In a frame a failed focus() is not judged a refusal (the parent page may still hold the focus and the retry is the
  // cure), so the opener keeps its retries; it gives way to the record dialog only on the last attempt.
  let frame: HTMLIFrameElement;
  let unmountHost: (() => void) | undefined;

  afterEach(() => {
    unmountHost?.(); // before the frame goes, so React unmounts into a live document
    unmountHost = undefined;
    frame.remove();
    recordApi = null;
  });

  /** RecordHost rendered in an iframe; the opener's focus() is replaced by `focusOpener` once the child is open. */
  async function openInFrame(
    focusOpener: (realFocus: () => void) => void
  ): Promise<{ frameDoc: Document; record: HTMLElement; opener: HTMLElement }> {
    frame = document.createElement('iframe');
    document.body.appendChild(frame);
    const frameDoc = frame.contentDocument as Document;
    const mount = frameDoc.createElement('div');
    frameDoc.body.appendChild(mount);
    unmountHost = render(<RecordHost targetDocument={frameDoc} />, { container: mount }).unmount;
    const inFrame = within(frameDoc.body);
    openWithClick(inFrame.getByRole('button', { name: 'Open record' }));
    await waitFor(() => inFrame.getByRole('dialog', { name: 'Record', hidden: true }), WAIT);
    const opener = inFrame.getByRole('button', { name: 'New message', hidden: true });
    openWithClick(opener);
    const child = await waitFor(() => inFrame.getByRole('dialog', { name: 'Child', hidden: true }), WAIT);
    await waitFor(() => expect(child.contains(frameDoc.activeElement)).toBe(true), WAIT);
    const realFocus = Object.getPrototypeOf(opener).focus as (this: HTMLElement) => void;
    jest.spyOn(opener, 'focus').mockImplementation(() => focusOpener(() => realFocus.call(opener)));
    return { frameDoc, record: dialogNamed('Record', frameDoc.body), opener };
  }

  function closeChildInFrame(frameDoc: Document): void {
    act(() => within(frameDoc.body).getByRole('button', { name: 'Child Cancel', hidden: true }).click());
  }

  it('must not fire: the first attempt takes no focus, a later one does: focus lands on the opener', async () => {
    let calls = 0;
    const { frameDoc, record, opener } = await openInFrame(realFocus => {
      calls += 1;
      if (calls > 1) realFocus();
    });

    closeChildInFrame(frameDoc);

    await waitFor(() => expect(frameDoc.activeElement).toBe(opener), WAIT);
    await settle();
    expect(frameDoc.activeElement).toBe(opener);
    expect(frameDoc.activeElement).not.toBe(record);
    expect(calls).toBeGreaterThan(1);
  });

  it('must fire: no attempt takes focus: focus lands on the record dialog on the last attempt', async () => {
    let calls = 0;
    const { frameDoc, record } = await openInFrame(() => {
      calls += 1;
    });

    closeChildInFrame(frameDoc);

    await waitFor(() => expect(frameDoc.activeElement).toBe(record), WAIT);
    // The opener kept its retries first (every one but the last).
    expect(calls).toBeGreaterThan(1);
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

  it('must not fire: other changes inside the record leave focus on the opener, and do not end the watch', async () => {
    render(<RecordHost />);
    const { record, opener } = await openRecordThenChild();
    closeChildWithCancel();
    await waitFor(() => expect(active()).toBe(opener), WAIT);

    // A real DOM change inside the record while the opener stays.
    act(() => recordApi!.setShowNote(true));
    await settle();
    expect(screen.getByText('Saved')).toBeInTheDocument();
    expect(active()).toBe(opener);

    // The watch is still on after that change: removing the opener now still moves focus to the record.
    act(() => recordApi!.setShowOpener(false));
    await waitFor(() => expect(active()).toBe(record), WAIT);
  });
});

// --- A record dialog whose child is opened from a menu portalled outside it (D-50) ---------------------------------

/**
 * A record dialog with a menu button and its open menu portalled outside the dialog. By default the menu is wired to its
 * trigger as Fluent v9 does it (MenuTrigger gets an id, MenuList carries `aria-labelledby` with it; no `aria-controls`);
 * `link="controls"` wires it the other way round instead.
 */
const MenuHost: React.FC<{ triggerExpanded?: boolean; decoy?: boolean; link?: 'labelledby' | 'controls' }> = ({
  triggerExpanded = true,
  decoy = false,
  link = 'labelledby',
}) => {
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
          id="more-trigger"
          aria-expanded={menuOpen && triggerExpanded ? 'true' : 'false'}
          aria-controls={menuOpen && link === 'controls' ? 'more-menu' : undefined}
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
        <div
          role="menu"
          id="more-menu"
          aria-labelledby={link === 'labelledby' ? 'more-trigger' : undefined}
          aria-label={link === 'controls' ? 'More actions' : undefined}
        >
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
      {/* Mounted straight into <body> once the menu is open, so it comes AFTER the record dialog's portal in document
          order: the "last open menu button" fallback alone would pick it. */}
      {decoy &&
        menuOpen &&
        ReactDOM.createPortal(
          <button type="button" aria-haspopup="menu" aria-expanded="true">
            Another open menu
          </button>,
          document.body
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

/** The decoy is an open menu button later in document order than the real trigger (what makes the decoy tests bite). */
function expectDecoyAfter(more: HTMLElement): void {
  const decoy = buttonNamed('Another open menu');
  expect(more.compareDocumentPosition(decoy) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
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

  it("must fire: the menu button the menu's aria-labelledby names (Fluent's wiring) wins over a later open menu button", async () => {
    render(<MenuHost decoy />);
    const { more } = await openRecordAndMenu();
    expectDecoyAfter(more);
    chooseMenuItem();
    await screen.findByRole('dialog', { name: 'Child', hidden: true });

    closeChildWithCancel();

    await waitFor(() => expect(active()).toBe(more), WAIT);
  });

  it('must fire: with no aria-labelledby, the menu button whose aria-controls names the menu wins over a later one', async () => {
    render(<MenuHost decoy link="controls" />);
    const { more } = await openRecordAndMenu();
    expectDecoyAfter(more);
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
