/**
 * The unfinished follow-ups: what each kind says, the link to the right, and that loading, nothing, not read and not complete never look alike.
 */
import '@testing-library/jest-dom';
import { fireEvent, render, screen, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { OTHERS_EXIST, UnfinishedPanel, saysOf } from '../components/UnfinishedPanel';
import { UNFINISHED_KINDS, type UnfinishedEntry, type UnfinishedList } from '../services/ipAdminApi';
import { RIGHT_ID, bad, fakeApi, nothingUnfinished, ok } from './testKit';

const entry = (over: Partial<UnfinishedEntry> = {}): UnfinishedEntry => ({
  kind: 'CHANGE_OPEN',
  right: { id: RIGHT_ID, name: 'A widget' },
  code: null,
  since: '2026-12-01T07:00:00Z',
  ...over,
});

const renderPanel = (api = fakeApi()) => {
  render(
    <FluentProvider theme={webLightTheme}>
      <UnfinishedPanel api={api} />
    </FluentProvider>
  );
  return api;
};
const renderList = (over: Partial<UnfinishedList>) => renderPanel(fakeApi({ getUnfinished: jest.fn(async () => ok({ ...nothingUnfinished, ...over })) }));

/** Which of the panel's states are on screen. */
const states = () =>
  ['failed', 'not-read', 'not-complete', 'nothing', 'list', 'others'].filter(name => screen.queryByTestId(`unfinished-${name}`) !== null);

describe('UnfinishedPanel', () => {
  it('shows each right as a link, with the plain words, the code and since when', async () => {
    renderList({ entries: [entry({ code: 'some.code' }), entry({ kind: 'CHANGE_NOT_USABLE', right: null, code: 'ip_job_row.not_trusted', since: null })] });
    const rows = within(await screen.findByTestId('unfinished-list')).getAllByRole('row').slice(1);
    const link = within(rows[0]).getByRole('link', { name: 'A widget' });
    expect(link).toHaveAttribute('href', `/main.aspx?pagetype=entityrecord&etn=sprk_ipright&id=${RIGHT_ID}`);
    expect(rows[0]).toHaveTextContent('the follow-up of the change is not finished');
    expect(rows[0]).toHaveTextContent('some.code');
    expect(rows[0]).toHaveTextContent('2026');
    expect(within(rows[1]).queryByRole('link')).toBeNull();
    expect(rows[1]).toHaveTextContent("There are recorded changes that can't be used");
    expect(states()).toEqual(['list']);
  });

  it('every kind of the server has its own words, and so have the three codes that change them', () => {
    const words = UNFINISHED_KINDS.map(kind => saysOf(entry({ kind })));
    words.push(saysOf(entry({ kind: 'OTHER_FILING_DATE', code: 'NO_DATE' })), saysOf(entry({ kind: 'FILING_TYPE_ACTION', code: 'ip_filing_type.action_deleted_earlier' })), saysOf(entry({ code: 'ip_date_copy.setting_off' })));
    expect(new Set(words).size).toBe(UNFINISHED_KINDS.length + 3);
    expect(words).not.toContain('Something is not finished.');
    expect(saysOf(entry({ kind: 'OTHER_FILING_DATE', code: 'OTHER_DATE' }))).toBe(words[2]);
    expect(saysOf(entry({ kind: 'A_NEW_KIND' }))).toBe('Something is not finished.');
  });

  it('a follow-up that only waits for the setting says that the setting was off when it last came to the right, and that nothing is wrong there', async () => {
    renderList({ entries: [entry({ code: 'ip_date_copy.setting_off' })] });
    const cells = within(await screen.findByTestId('unfinished-list')).getAllByRole('cell');
    expect(cells[1].textContent).toBe(
      'The filing date of this right was changed. When the follow-up last came to this right, the setting that gives the date to other ' +
        'rights (Ip:PctFilingDateCorrection:Enabled) was off. Once it is on, the follow-up goes on by itself within about a day. ' +
        'This is no fault, and nothing has to be corrected on this right.ip_date_copy.setting_off'
    );
  });

  it('another filing date and a missing one name both places the date can come from', () => {
    expect(saysOf(entry({ kind: 'OTHER_FILING_DATE', code: 'OTHER_DATE' }))).toBe(
      'This right has another filing date than the PCT application or European patent it comes from.'
    );
    expect(saysOf(entry({ kind: 'OTHER_FILING_DATE', code: 'NO_DATE' }))).toBe(
      'This right has no filing date, and the PCT application or European patent it comes from has one.'
    );
  });

  it('a statement about priority says what is stated and that there is a link, and the part has its own name', async () => {
    expect(UNFINISHED_KINDS[UNFINISHED_KINDS.length - 2]).toBe('PRIORITY_STATEMENT');
    renderList({ entries: [entry({ kind: 'PRIORITY_STATEMENT', since: null })], notRead: ['PRIORITY_STATEMENT'] });
    const cells = within(await screen.findByTestId('unfinished-list')).getAllByRole('cell');
    expect(cells.map(cell => cell.textContent)).toEqual(['A widget', 'This right says that no priority is claimed, and it has a link that claims priority.', '']);
    expect(screen.getByTestId('unfinished-not-read')).toHaveTextContent('entries can be missing: statements about priority. Refresh the list.');
  });

  it('a renewal that is not paid says that the right is not closed, and the part has its own name', async () => {
    expect(UNFINISHED_KINDS[UNFINISHED_KINDS.length - 1]).toBe('NOT_PAID_NOT_CLOSED');
    renderList({ entries: [entry({ kind: 'NOT_PAID_NOT_CLOSED', since: null })], notRead: ['NOT_PAID_NOT_CLOSED'] });
    const cells = within(await screen.findByTestId('unfinished-list')).getAllByRole('cell');
    expect(cells.map(cell => cell.textContent)).toEqual(['A widget', 'A renewal of this right is recorded as not paid, and the right is not closed.', '']);
    expect(screen.getByTestId('unfinished-not-read')).toHaveTextContent('entries can be missing: renewals that are not paid, of rights that are not closed. Refresh the list.');
  });

  it('loading is neither empty nor a failure', () => {
    renderPanel(fakeApi({ getUnfinished: jest.fn(() => new Promise(() => undefined)) as never }));
    expect(screen.getByText('Loading the unfinished follow-ups…')).toBeInTheDocument();
    expect(states()).toEqual([]);
    expect(screen.getByTestId('unfinished-refresh')).toBeDisabled();
  });

  it('nothing unfinished says so', async () => {
    renderList({});
    expect(await screen.findByTestId('unfinished-nothing')).toHaveTextContent(/^Nothing is unfinished\.$/);
    expect(states()).toEqual(['nothing']);
  });

  it('a part that was not read is named and is never "nothing"', async () => {
    renderList({ notRead: ['OTHER_FILING_DATE', 'A_NEW_KIND'] });
    expect(await screen.findByTestId('unfinished-not-read')).toHaveTextContent('filing dates that come from a PCT application or a European patent; A_NEW_KIND');
    expect(states()).toEqual(['not-read']);
  });

  it('a part that was not read: the text says what to do when it stays so, and promises no time', async () => {
    renderList({ notRead: ['CHANGE_OPEN'] });
    const text = (await screen.findByTestId('unfinished-not-read')).textContent;
    expect(text).toMatch(/: follow-ups of changes\. Refresh the list\. If they still can't be read, ask your system administrator\.$/);
    expect(text).not.toMatch(/minutes/);
  });

  it('an entry without a time shows none', async () => {
    renderList({ entries: [entry({ kind: 'ENGINE_REFUSED', code: 'engine.code', since: null })] });
    const cells = within(await screen.findByTestId('unfinished-list')).getAllByRole('cell');
    expect(cells.map(cell => cell.textContent)).toEqual([
      'A widget',
      'The rules engine did not accept the follow-up of this right.engine.code',
      '',
    ]);
  });

  it('a list that is not complete says so and is never "nothing"', async () => {
    renderList({ notComplete: true });
    expect(await screen.findByTestId('unfinished-not-complete')).toHaveTextContent('This list is not complete.');
    expect(states()).toEqual(['not-complete']);
  });

  it('rights the administrator cannot open are one general line', async () => {
    renderList({ othersExist: true });
    expect(await screen.findByTestId('unfinished-others')).toHaveTextContent(OTHERS_EXIST);
    expect(OTHERS_EXIST).toBe("There are also entries for rights you can't open. Ask somebody with access to secure rights to open this list.");
    expect(states()).toEqual(['others']);
  });

  it.each([
    [0, 'Could not read the unfinished follow-ups. Try again in a few minutes.'],
    [500, 'Could not read the unfinished follow-ups. Try again in a few minutes.'],
    [409, 'Could not read the unfinished follow-ups. Try again in a few minutes.'],
    [403, 'You are not allowed to read the unfinished follow-ups. Only an IP administrator can.'],
  ])('a failed read (%i) without words of the server says nothing about changes', async (status, text) => {
    renderPanel(fakeApi({ getUnfinished: jest.fn(async () => bad({ status, detail: null })) }));
    expect((await screen.findByTestId('unfinished-failed')).textContent).toBe(text);
  });

  it("a failed read shows the server's words, and Refresh reads again", async () => {
    const getUnfinished = jest.fn().mockResolvedValueOnce(bad({ status: 500, detail: 'The server said this.' })).mockResolvedValueOnce(ok({ ...nothingUnfinished, entries: [entry()] }));
    renderPanel(fakeApi({ getUnfinished }));
    expect(await screen.findByTestId('unfinished-failed')).toHaveTextContent('The server said this.');
    expect(states()).toEqual(['failed']);
    fireEvent.click(screen.getByTestId('unfinished-refresh'));
    expect(await screen.findByTestId('unfinished-list')).toBeInTheDocument();
    expect(states()).toEqual(['list']);
  });
});
