import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { App } from '../App';
import { axe } from './setup';
import { MATTER_ID, PERSON_V1, failure, mockApi, ok, refused, view, written, type MockApi } from './testKit';

function renderApp(api: MockApi, matterId?: string) {
  return render(
    <FluentProvider theme={webLightTheme}>
      <App api={api} matterId={matterId} />
    </FluentProvider>
  );
}

type User = ReturnType<typeof userEvent.setup>;
const compiledSection = (): HTMLElement => screen.getByRole('heading', { name: 'Compiled profile', level: 2 }).closest('section') as HTMLElement;
const openTab = async (user: User, name: string) => user.click(await screen.findByRole('tab', { name }));

describe('layer view', () => {
  it('shows the compiled profile with where each position comes from', async () => {
    renderApp(mockApi());
    expect(await screen.findByRole('heading', { name: 'Compiled profile', level: 2 })).toBeInTheDocument();
    const table = screen.getByRole('table', { name: 'Positions in force' });
    expect(within(table).getByText('Term is two years at most')).toBeInTheDocument();
    expect(within(table).getByText('Cap liability at fees paid')).toBeInTheDocument();
    expect(within(compiledSection()).getByText('Gate floor').nextElementSibling).toHaveTextContent('Tier2a');
    expect(screen.getByText(/sha256:/)).toBeInTheDocument();
    expect(screen.getByRole('list', { name: 'Replaced firm positions' })).toHaveTextContent('the Person layer replaced the Firm position');
  });

  it('shows the firm, role, person and matter layers, each lower layer against the firm', async () => {
    const user = userEvent.setup();
    renderApp(mockApi(), MATTER_ID);
    await openTab(user, 'Layers');
    for (const name of ['Firm layer', 'Role layer', 'Person layer', 'Matter layer']) {
      expect(await screen.findByRole('button', { name: new RegExp(name) })).toBeInTheDocument();
    }
    // the person layer's diff against the firm layer
    expect(screen.getByText('Overrides the firm position')).toBeInTheDocument();
    expect(screen.getByText(/Tier3 \(firm: Tier2a\): Raises the firm floor/)).toBeInTheDocument();
    // the firm and role layers are read-only, the person and matter layers are editable
    expect(screen.getAllByText('Read-only')).toHaveLength(2);
    expect(screen.getAllByText('Editable')).toHaveLength(2);
  });

  it('asks for the matter profile when opened on a matter', async () => {
    const api = mockApi();
    renderApp(api, MATTER_ID);
    await screen.findByRole('heading', { name: 'Compiled profile' });
    expect(api.get).toHaveBeenCalledWith(MATTER_ID);
  });

  it('shows why the profile could not be read', async () => {
    const api = mockApi();
    api.get.mockResolvedValue(refused(failure({ status: 409, errorCode: 'NO_PROFILE' })));
    renderApp(api);
    expect(await screen.findByText('No firm profile is in force')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Try again' })).toBeInTheDocument();
  });
});

describe('edit and the server refusal', () => {
  async function editPosition(user: User, text: string) {
    await openTab(user, 'Edit');
    const box = await screen.findByRole('textbox', { name: 'Position text, position 1' });
    await user.clear(box);
    await user.type(box, text);
  }

  it('sends the edited layer with its base version', async () => {
    const user = userEvent.setup();
    const api = mockApi();
    renderApp(api);
    await editPosition(user, 'Cap liability at twice the fees');
    await user.click(screen.getByRole('button', { name: 'Save as new version' }));
    await waitFor(() => expect(api.put).toHaveBeenCalledTimes(1));
    const [kind, body, base, matter] = api.put.mock.calls[0];
    expect(kind).toBe('person');
    expect(base).toBe(2);
    expect(matter).toBeUndefined();
    expect(body.layer).toBe('person');
    expect(body.positions?.[0]).toMatchObject({ topicId: 'nda.liability', text: 'Cap liability at twice the fees', locked: false, source: 'person' });
    // success: a notice, and the profile is read again
    expect(await screen.findByText('Saved the person layer as version 3.')).toBeInTheDocument();
    expect(api.get).toHaveBeenCalledTimes(2);
  });

  it('a loosening edit shows the server refusal by topic and kind, and changes nothing', async () => {
    const user = userEvent.setup();
    const api = mockApi();
    api.put.mockResolvedValue(
      refused(
        failure({
          errorCode: 'RATCHET_REFUSED',
          violations: [
            { kind: 'LockedPositionOverride', layer: 'person', subject: 'nda.term/mutual' },
            { kind: 'GateFloorLowered', layer: 'person', subject: 'Tier0' },
          ],
        })
      )
    );
    renderApp(api);
    await editPosition(user, 'Term is ten years');
    await user.click(screen.getByRole('button', { name: 'Save as new version' }));

    const banner = await screen.findByTestId('refusal-banner');
    expect(banner).toHaveAttribute('data-error-code', 'RATCHET_REFUSED');
    expect(within(banner).getByText('The firm rules do not allow this change')).toBeInTheDocument();
    const items = within(within(banner).getByRole('list', { name: 'Refused items' })).getAllByRole('listitem');
    expect(items).toHaveLength(2);
    expect(items[0]).toHaveTextContent('nda.term/mutual');
    expect(items[0]).toHaveTextContent('Overrides a position the firm has locked');
    expect(items[1]).toHaveTextContent('Tier0');
    // nothing changed: the profile was not read again, no success notice, and the draft is still there to fix
    expect(api.get).toHaveBeenCalledTimes(1);
    expect(screen.getByTestId('notice')).toBeEmptyDOMElement();
    expect(screen.getByRole('textbox', { name: 'Position text, position 1' })).toHaveValue('Term is ten years');
    // and the compiled profile still shows what was in force
    await openTab(user, 'Compiled profile');
    expect(screen.getByText('Cap liability at fees paid')).toBeInTheDocument();
    expect(within(compiledSection()).queryByText('Term is ten years')).not.toBeInTheDocument();
  });

  it('a schema refusal is shown in plain words', async () => {
    const user = userEvent.setup();
    const api = mockApi();
    api.put.mockResolvedValue(refused(failure({ status: 400, errorCode: 'SCHEMA_INVALID' })));
    renderApp(api);
    await editPosition(user, 'x');
    await user.click(screen.getByRole('button', { name: 'Save as new version' }));
    expect(await screen.findByText('The layer is not valid')).toBeInTheDocument();
  });

  it('a version conflict offers a reload, which reads the profile again', async () => {
    const user = userEvent.setup();
    const api = mockApi();
    api.put.mockResolvedValue(refused(failure({ status: 409, errorCode: 'VERSION_CONFLICT' })));
    renderApp(api);
    await editPosition(user, 'Cap liability at fees');
    await user.click(screen.getByRole('button', { name: 'Save as new version' }));
    expect(await screen.findByText('This layer changed since you opened it')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Reload' }));
    await waitFor(() => expect(api.get).toHaveBeenCalledTimes(2));
    expect(screen.queryByTestId('refusal-banner')).not.toBeInTheDocument();
  });

  it('PROFILE_CHANGED also offers a reload', async () => {
    const user = userEvent.setup();
    const api = mockApi();
    api.put.mockResolvedValue(refused(failure({ status: 409, errorCode: 'PROFILE_CHANGED' })));
    renderApp(api);
    await editPosition(user, 'Cap liability at fees');
    await user.click(screen.getByRole('button', { name: 'Save as new version' }));
    expect(await screen.findByRole('button', { name: 'Reload' })).toBeInTheDocument();
  });

  it('writes the matter layer through the matter route when it is editable', async () => {
    const user = userEvent.setup();
    const api = mockApi();
    renderApp(api, MATTER_ID);
    await openTab(user, 'Edit');
    await user.click(await screen.findByRole('radio', { name: "This matter's layer" }));
    const box = await screen.findByRole('textbox', { name: 'Position text, position 1' });
    await user.type(box, ' (matter)');
    await user.click(screen.getByRole('button', { name: 'Save as new version' }));
    await waitFor(() => expect(api.put).toHaveBeenCalledTimes(1));
    expect(api.put.mock.calls[0][0]).toBe('matter');
    expect(api.put.mock.calls[0][3]).toBe(MATTER_ID);
  });
});

describe('first write, refresh failures, drafts and focus', () => {
  it('a first write of a layer with no version sends baseVersion 0', async () => {
    const user = userEvent.setup();
    const none = view();
    none.layers = none.layers.filter(l => l.layer !== 'person');
    none.editable = [{ ...none.editable[0], profileId: null, activeVersionNumber: null, versions: [] }, none.editable[1]];
    const api = mockApi(none);
    renderApp(api);
    await openTab(user, 'Edit');
    await user.click(await screen.findByRole('button', { name: 'Add position' }));
    await user.type(screen.getByRole('textbox', { name: 'Topic id, position 1' }), 'nda.term');
    await user.type(screen.getByRole('textbox', { name: 'Position text, position 1' }), 'Two years');
    await user.click(screen.getByRole('button', { name: 'Save as new version' }));
    await waitFor(() => expect(api.put).toHaveBeenCalledTimes(1));
    expect(api.put.mock.calls[0][2]).toBe(0);
  });

  it('a failed manual refresh shows the error, with Reload, and keeps the shown profile', async () => {
    const user = userEvent.setup();
    const api = mockApi();
    renderApp(api);
    await screen.findByRole('heading', { name: 'Compiled profile', level: 2 });
    api.get.mockResolvedValueOnce(refused(failure({ status: 503, errorCode: 'PROFILE_UNAVAILABLE' })));
    await user.click(screen.getByRole('button', { name: 'Refresh' }));
    expect(await screen.findByText('The profile store is not available')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Reload' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Compiled profile', level: 2 })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Reload' }));
    await waitFor(() => expect(screen.queryByText('The profile store is not available')).not.toBeInTheDocument());
  });

  it('a failed reload after a successful save shows the error as well as the saved notice', async () => {
    const user = userEvent.setup();
    const api = mockApi();
    renderApp(api);
    await openTab(user, 'Edit');
    const box = await screen.findByRole('textbox', { name: 'Position text, position 1' });
    await user.type(box, '!');
    api.get.mockResolvedValueOnce(refused(failure({ status: 503, errorCode: 'PROFILE_UNAVAILABLE' })));
    await user.click(screen.getByRole('button', { name: 'Save as new version' }));
    expect(await screen.findByText('Saved the person layer as version 3.')).toBeInTheDocument();
    expect(await screen.findByText('The profile store is not available')).toBeInTheDocument();
  });

  it('keeps the draft across a refresh at the same version and across a change of section', async () => {
    const user = userEvent.setup();
    const api = mockApi();
    renderApp(api);
    await openTab(user, 'Edit');
    const box = await screen.findByRole('textbox', { name: 'Position text, position 1' });
    await user.type(box, ' (draft)');
    await openTab(user, 'Layers');
    await openTab(user, 'Edit');
    await user.click(screen.getByRole('button', { name: 'Refresh' }));
    await waitFor(() => expect(api.get).toHaveBeenCalledTimes(2));
    expect(screen.getByRole('textbox', { name: 'Position text, position 1' })).toHaveValue('person position (draft)');
  });

  it('moves focus to the result notice after a save, and the notice is one persistent live region', async () => {
    const user = userEvent.setup();
    const api = mockApi();
    renderApp(api);
    const region = await screen.findByTestId('notice');
    expect(region).toHaveAttribute('role', 'status');
    expect(region).toHaveAttribute('aria-live', 'polite');
    await openTab(user, 'Versions');
    await user.click(await screen.findByRole('button', { name: 'Roll back the person layer to version 1' }));
    await screen.findByText(/Rolled the person layer back/);
    await waitFor(() => expect(screen.getByTestId('notice')).toHaveFocus());
    expect(screen.getByTestId('notice')).toBe(region);
  });

  it('clears a shown refusal when the layer being edited changes', async () => {
    const user = userEvent.setup();
    const api = mockApi();
    api.put.mockResolvedValue(refused(failure({ status: 400, errorCode: 'SCHEMA_INVALID' })));
    renderApp(api, MATTER_ID);
    await openTab(user, 'Edit');
    await user.type(await screen.findByRole('textbox', { name: 'Position text, position 1' }), '!');
    await user.click(screen.getByRole('button', { name: 'Save as new version' }));
    await screen.findByTestId('refusal-banner');
    await user.click(screen.getByRole('radio', { name: "This matter's layer" }));
    expect(screen.queryByTestId('refusal-banner')).not.toBeInTheDocument();
  });

  it('tolerates a layer whose positions are null', async () => {
    const user = userEvent.setup();
    const v = view();
    v.layers[2] = { ...v.layers[2], body: { ...v.layers[2].body, positions: null }, diffFromFirm: { ...v.layers[2].diffFromFirm!, positions: null } };
    renderApp(mockApi(v));
    await openTab(user, 'Layers');
    expect(await screen.findByRole('heading', { name: 'Layers', level: 2 })).toBeInTheDocument();
    await openTab(user, 'Edit');
    expect(await screen.findByRole('button', { name: 'Add position' })).toBeInTheDocument();
  });
});

describe('read-only matter layer', () => {
  it('has no edit controls and no rollback', async () => {
    const user = userEvent.setup();
    renderApp(mockApi(view(false)), MATTER_ID);
    await openTab(user, 'Edit');
    await user.click(await screen.findByRole('radio', { name: "This matter's layer" }));
    expect(await screen.findByTestId('read-only-note')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Save as new version' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add position' })).not.toBeInTheDocument();
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument();

    await openTab(user, 'Versions');
    expect(screen.queryByRole('button', { name: /Roll back the matter layer/ })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Roll back the person layer to version 1/ })).toBeInTheDocument();
  });
});

describe('rollback', () => {
  it('sends the chosen version and refreshes', async () => {
    const user = userEvent.setup();
    const api = mockApi();
    api.rollback.mockResolvedValue(ok(written(4)));
    renderApp(api);
    await openTab(user, 'Versions');
    await user.click(await screen.findByRole('button', { name: 'Roll back the person layer to version 1' }));
    await waitFor(() => expect(api.rollback).toHaveBeenCalledWith('person', PERSON_V1, 2, undefined));
    expect(await screen.findByText('Rolled the person layer back to version 1, saved as version 4.')).toBeInTheDocument();
    expect(api.get).toHaveBeenCalledTimes(2);
  });

  it('the version in force has no rollback button', async () => {
    const user = userEvent.setup();
    renderApp(mockApi());
    await openTab(user, 'Versions');
    const table = await screen.findByRole('table', { name: 'Person layer versions' });
    expect(within(table).getAllByRole('button')).toHaveLength(1);
    expect(within(table).getByText('In force')).toBeInTheDocument();
  });

  it('a refused rollback is shown and nothing is refreshed', async () => {
    const user = userEvent.setup();
    const api = mockApi();
    api.rollback.mockResolvedValue(refused(failure({ status: 404, errorCode: 'VERSION_NOT_FOUND' })));
    renderApp(api);
    await openTab(user, 'Versions');
    await user.click(await screen.findByRole('button', { name: 'Roll back the person layer to version 1' }));
    expect(await screen.findByText('That version no longer exists')).toBeInTheDocument();
    expect(api.get).toHaveBeenCalledTimes(1);
  });
});

describe('import', () => {
  it('shows the counts and the unmapped lines', async () => {
    const user = userEvent.setup();
    const api = mockApi();
    api.importPerson.mockResolvedValue(
      ok(
        written(5, {
          import: { positionsRead: 7, unmappedCount: 2, unmapped: ['Always push back on indemnities', 'No topic here'], duplicateTopics: ['nda.term'] },
        })
      )
    );
    renderApp(api);
    await openTab(user, 'Import');
    await user.click(await screen.findByRole('textbox', { name: /paste the text/i }));
    await user.paste('## House positions\n- nda.term: two years');
    await user.selectOptions(screen.getByRole('combobox', { name: /side/i }), 'receiving');
    await user.click(screen.getByRole('button', { name: 'Import' }));

    await waitFor(() => expect(api.importPerson).toHaveBeenCalledWith('## House positions\n- nda.term: two years', 'receiving', 2));
    const result = await screen.findByTestId('import-result');
    expect(within(result).getByText('Positions read: 7')).toBeInTheDocument();
    expect(within(result).getByText('Lines not mapped: 2')).toBeInTheDocument();
    const unmapped = within(result).getByRole('list', { name: 'Unmapped lines' });
    expect(within(unmapped).getAllByRole('listitem')).toHaveLength(2);
    expect(within(unmapped).getByText('Always push back on indemnities')).toBeInTheDocument();
    expect(api.get).toHaveBeenCalledTimes(2);
  });

  it('a refused import still shows what was read, and the refusal', async () => {
    const user = userEvent.setup();
    const api = mockApi();
    api.importPerson.mockResolvedValue(
      refused(
        failure({
          status: 400,
          errorCode: 'IMPORT_INVALID',
          importInfo: { sectionFound: true, positionsRead: 0, unmappedCount: 1, unmapped: ['just a sentence'] },
        })
      )
    );
    renderApp(api);
    await openTab(user, 'Import');
    await user.click(await screen.findByRole('textbox', { name: /paste the text/i }));
    await user.paste('## House positions\njust a sentence');
    await user.click(screen.getByRole('button', { name: 'Import' }));
    expect(await screen.findByText('The import could not be used')).toBeInTheDocument();
    const result = await screen.findByTestId('import-result');
    expect(within(result).getByText('Not imported')).toBeInTheDocument();
    expect(within(result).getByText('just a sentence')).toBeInTheDocument();
    expect(api.get).toHaveBeenCalledTimes(1);
  });

  it('cannot import an empty text', async () => {
    const user = userEvent.setup();
    renderApp(mockApi());
    await openTab(user, 'Import');
    expect(await screen.findByRole('button', { name: 'Import' })).toBeDisabled();
  });
});

describe('keyboard and accessible names', () => {
  // Fluent's TabList moves between tabs with the arrow keys through tabster, which jsdom cannot drive; what the page owns is that the
  // controls are reachable from the keyboard and that Enter switches the section.
  it('reaches the refresh control with Tab and switches the section with Enter', async () => {
    const user = userEvent.setup();
    renderApp(mockApi());
    const selected = await screen.findByRole('tab', { name: 'Compiled profile' });
    expect(selected).toHaveAttribute('aria-selected', 'true');
    await user.tab();
    expect(screen.getByRole('button', { name: 'Refresh' })).toHaveFocus();
    screen.getByRole('tab', { name: 'Layers' }).focus();
    await user.keyboard('{Enter}');
    expect(await screen.findByRole('heading', { name: 'Layers', level: 2 })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Layers' })).toHaveAttribute('aria-selected', 'true');
  });

  it('every control has an accessible name', async () => {
    const user = userEvent.setup();
    renderApp(mockApi(), MATTER_ID);
    await screen.findByRole('tablist', { name: 'Profile sections' });
    for (const tab of ['Compiled profile', 'Layers', 'Edit', 'Versions', 'Import']) {
      await openTab(user, tab);
      for (const control of [...screen.queryAllByRole('button'), ...screen.queryAllByRole('textbox'), ...screen.queryAllByRole('combobox')]) {
        const text = (control.getAttribute('aria-label') ?? control.textContent ?? '').trim();
        const labelled = control.getAttribute('aria-labelledby') !== null || ((control as HTMLInputElement).labels?.length ?? 0) > 0;
        expect(text.length > 0 || labelled).toBe(true);
      }
    }
  });

  it.each(['Compiled profile', 'Layers', 'Edit', 'Versions', 'Import'])('passes the accessibility check on the %s section', async tab => {
    const user = userEvent.setup();
    const { container } = renderApp(mockApi(), MATTER_ID);
    await openTab(user, tab);
    await screen.findByRole('tablist');
    expect(await axe(container)).toHaveNoViolations();
  });

  it('the refusal banner passes the accessibility check', async () => {
    const user = userEvent.setup();
    const api = mockApi();
    api.put.mockResolvedValue(
      refused(failure({ errorCode: 'RATCHET_REFUSED', violations: [{ kind: 'ToolsWidened', layer: 'person', subject: 'spaarke_x' }] }))
    );
    const { container } = renderApp(api);
    await openTab(user, 'Edit');
    await user.type(await screen.findByRole('textbox', { name: 'Position text, position 1' }), '!');
    await user.click(screen.getByRole('button', { name: 'Save as new version' }));
    await screen.findByTestId('refusal-banner');
    expect(await axe(container)).toHaveNoViolations();
  });
});
