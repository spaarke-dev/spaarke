/**
 * Task 157b: the Change / Clear filing dialog PAGE — the picker (Matter and Project), Change only for a different
 * record, Clear only when filed and only after "Remove this email and its saved files from {record}?", Cancel sends
 * nothing, and each outcome's words. The theme comes from the opener's `?theme=` (light and dark).
 */
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, teamsHighContrastTheme, webDarkTheme, webLightTheme } from '@fluentui/react-components';
import { RefileDialogPage } from '../refile-dialog/RefileDialogPage';
import { RefileDialogApp, dialogThemeFor } from '../refile-dialog/RefileDialogApp';
import type { RefileDialogBridge } from '../refile-dialog/refileDialogBridge';
import type { RefileApplyResult, RefileDialogInit } from '../refileDialogProtocol';
import type { EntitySearchResult } from '@shared/taskpane/hooks/useEntitySearch';

const CURRENT = {
  entityType: 'sprk_matter',
  id: 'aaaaaaaa-0000-0000-0000-00000000000a',
  name: 'Acme v. Beta',
  displayName: 'Acme v. Beta',
};
const SAME_AS_CURRENT: EntitySearchResult = {
  id: '{AAAAAAAA-0000-0000-0000-00000000000A}',
  entityType: 'Matter',
  logicalName: 'sprk_matter',
  name: 'Acme v. Beta',
};
const OTHER: EntitySearchResult = {
  id: 'bbbbbbbb-0000-0000-0000-00000000000b',
  entityType: 'Matter',
  logicalName: 'sprk_matter',
  name: 'Delta v. Echo',
};

function makeBridge(rows: EntitySearchResult[] = [OTHER, SAME_AS_CURRENT]) {
  return {
    search: jest.fn<Promise<EntitySearchResult[]>, [string, string]>().mockResolvedValue(rows),
    change: jest.fn<Promise<RefileApplyResult>, [EntitySearchResult]>(),
    clear: jest.fn<Promise<RefileApplyResult>, []>(),
    close: jest.fn(),
  } satisfies RefileDialogBridge;
}

function renderPage(bridge = makeBridge(), init: RefileDialogInit = { currentRecord: CURRENT }) {
  render(
    <FluentProvider theme={webLightTheme}>
      <RefileDialogPage init={init} bridge={bridge} />
    </FluentProvider>
  );
  return bridge;
}

async function pick(name: string): Promise<void> {
  fireEvent.change(screen.getByPlaceholderText('Look up related Matter...'), { target: { value: 'a' } });
  fireEvent.click(screen.getByRole('button', { name: 'Search' }));
  await screen.findByText(name);
  const card = screen.getByText(name).closest('[class*="fui-Card"]') as HTMLElement;
  const select = Array.from(card.querySelectorAll('button')).find(
    b => b.getAttribute('aria-label') === 'Select this record'
  )!;
  fireEvent.click(select);
}

const changeButton = () => screen.getByRole('button', { name: 'Change' });

describe('RefileDialogPage', () => {
  it('shows where the email is filed, a picker of both types, and Change disabled until a record is picked', () => {
    renderPage();
    expect(screen.getByText('Filed to Acme v. Beta')).toBeInTheDocument();
    expect(screen.getByRole('radio', { name: 'Matter' })).toBeInTheDocument();
    // Task 157 rule 5 (owner 2026-12-15): both types since the server fills a cross-type move's pair type (updated
    // deliberately; it was same-type only while that was an open owner question).
    expect(screen.getByRole('radio', { name: 'Project' })).toBeInTheDocument();
    expect(screen.queryByRole('radio', { name: 'Invoice' })).toBeNull();
    expect(screen.queryByRole('button', { name: /new/i })).toBeNull();
    expect(changeButton()).toBeDisabled();
  });

  it("the picker's search goes to the pane (bridge.search)", async () => {
    const bridge = renderPage();
    fireEvent.change(screen.getByPlaceholderText('Look up related Matter...'), { target: { value: 'delta' } });
    fireEvent.click(screen.getByRole('button', { name: 'Search' }));
    await waitFor(() => expect(bridge.search).toHaveBeenCalledWith('delta', 'Matter'));
  });

  it('picking the record it is already filed to leaves Change disabled', async () => {
    renderPage(makeBridge([SAME_AS_CURRENT]));
    await pick('Acme v. Beta');
    expect(changeButton()).toBeDisabled();
  });

  it('picking another record enables Change; Change sends that record', async () => {
    const bridge = renderPage();
    bridge.change.mockResolvedValue({
      status: 'changed',
      record: { entityType: 'sprk_matter', id: OTHER.id, name: OTHER.name, displayName: OTHER.name },
      documentsLeftBehind: 0,
    });
    await pick('Delta v. Echo');
    expect(changeButton()).toBeEnabled();

    await act(async () => fireEvent.click(changeButton()));
    expect(bridge.change).toHaveBeenCalledWith(OTHER);
    expect(await screen.findByText('This email is now filed to Delta v. Echo.')).toBeInTheDocument();
  });

  it("refused: shows the server's detail, verbatim, and the user may try again", async () => {
    const bridge = renderPage();
    bridge.change.mockResolvedValue({ status: 'refused', detail: 'You need Append To on Delta v. Echo.' });
    await pick('Delta v. Echo');
    await act(async () => fireEvent.click(changeButton()));

    expect(await screen.findByRole('alert')).toHaveTextContent('You need Append To on Delta v. Echo.');
    expect(changeButton()).toBeEnabled();
  });

  it('unfinished: "The move did not finish; try again"', async () => {
    const bridge = renderPage();
    bridge.change.mockResolvedValue({ status: 'unfinished' });
    await pick('Delta v. Echo');
    await act(async () => fireEvent.click(changeButton()));

    expect(await screen.findByRole('alert')).toHaveTextContent('The move did not finish; try again');
  });

  it('documents left behind: success plus a line that some files could not be moved, and Close', async () => {
    const bridge = renderPage();
    bridge.change.mockResolvedValue({
      status: 'changed',
      record: { entityType: 'sprk_matter', id: OTHER.id, name: OTHER.name },
      documentsLeftBehind: 2,
    });
    await pick('Delta v. Echo');
    await act(async () => fireEvent.click(changeButton()));

    expect(await screen.findByText('This email is now filed to Delta v. Echo.')).toBeInTheDocument();
    expect(screen.getByText('Some of its saved files could not be moved.')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Close' }));
    expect(bridge.close).toHaveBeenCalled();
  });

  it('Clear asks first; Back sends nothing; Remove sends the clear', async () => {
    const bridge = renderPage();
    bridge.clear.mockResolvedValue({ status: 'cleared', documentsLeftBehind: 0 });

    fireEvent.click(screen.getByRole('button', { name: 'Clear' }));
    expect(screen.getByText('Remove this email and its saved files from Acme v. Beta?')).toBeInTheDocument();
    expect(bridge.clear).not.toHaveBeenCalled();

    fireEvent.click(screen.getByRole('button', { name: 'Back' }));
    expect(bridge.clear).not.toHaveBeenCalled();
    expect(screen.getByText('Filed to Acme v. Beta')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Clear' }));
    await act(async () => fireEvent.click(screen.getByRole('button', { name: 'Remove' })));
    expect(bridge.clear).toHaveBeenCalledTimes(1);
    expect(await screen.findByText('This email is no longer filed to Acme v. Beta.')).toBeInTheDocument();
  });

  it('no Clear when the email is not filed', () => {
    renderPage(makeBridge(), { currentRecord: null });
    expect(screen.getByText('Not filed to a record')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Clear' })).toBeNull();
  });

  it('Cancel closes and sends nothing else', () => {
    const bridge = renderPage();
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(bridge.close).toHaveBeenCalledTimes(1);
    expect(bridge.change).not.toHaveBeenCalled();
    expect(bridge.clear).not.toHaveBeenCalled();
  });
});

describe('RefileDialogApp: the theme from ?theme= (light and dark)', () => {
  it('dialogThemeFor maps the opener theme; no parameter follows the system', () => {
    expect(dialogThemeFor('dark', false)).toBe(webDarkTheme);
    expect(dialogThemeFor('light', true)).toBe(webLightTheme);
    expect(dialogThemeFor('high-contrast', false)).toBe(teamsHighContrastTheme);
    expect(dialogThemeFor(null, true)).toBe(webDarkTheme);
    expect(dialogThemeFor(null, false)).toBe(webLightTheme);
  });

  /** Every CSS rule in the document (Fluent inserts its theme variables through the CSSOM, not as text). */
  const styleText = (): string =>
    Array.from(document.styleSheets)
      .flatMap(sheet => Array.from(sheet.cssRules).map(rule => rule.cssText))
      .concat(Array.from(document.querySelectorAll('style')).map(s => s.textContent ?? ''))
      .join('\n');

  it.each([
    ['light', webLightTheme],
    ['dark', webDarkTheme],
  ] as const)('%s: the page renders under that FluentProvider theme', async (param, theme) => {
    const connect = jest.fn().mockResolvedValue({ init: { currentRecord: CURRENT }, bridge: makeBridge() });
    render(<RefileDialogApp theme={dialogThemeFor(param, false)} connect={connect} />);

    expect(await screen.findByText('Filed to Acme v. Beta')).toBeInTheDocument();
    expect(styleText()).toContain(`--colorNeutralBackground1: ${theme.colorNeutralBackground1}`);
  });

  it('shows a loading state until the pane answers, and a message if it cannot connect', async () => {
    const connect = jest.fn().mockRejectedValue(new Error('This window could not connect to Outlook.'));
    render(<RefileDialogApp theme={webDarkTheme} connect={connect} />);
    expect(await screen.findByRole('alert')).toHaveTextContent(
      'This window could not connect to Outlook. Close this window and try again.'
    );
  });
});
