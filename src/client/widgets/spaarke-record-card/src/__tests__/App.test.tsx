/**
 * Widget-level tests for the record card MCP App, summary mode (spaarkeai-mcp-bff-api-r3 task 013; spec FR-09, FR-08, NFR-07, NFR-09).
 *
 * The widget's own `App` under a plain host connection (no ext-apps SDK), mounting the REAL shared `RecordCardShell` over the REAL widget
 * transport; only the host's `callTool` (the postMessage bridge) and `openLink` are doubles. The record arrives as the `structuredContent` of
 * `spaarke_show_record` that opened the widget; the card is read through the app-only `spaarke_get_record_card`. The tests prove:
 *  - a matter card calls the tool ONCE and draws icon, number, title, the field rows, Open in Spaarke and the edit hint;
 *  - a field absent from the result (secured) has no row and no placeholder; a field present and blank says "Not set";
 *  - a project card draws the project icon and the project labels (the record type drives both);
 *  - an `isError` answer, a malformed answer, an answer for another record and no answer at all each show ONE line, never a blank card;
 *  - Open in Spaarke asks the host to open the tool's link, and says so when the host does not;
 *  - a confirm opening that names no proposal (no draft id) is one error line and calls no tool (the confirm card itself: ConfirmCard.test.tsx);
 *  - ZERO fetch and ZERO Xrm use; the theme follows the host.
 */
import * as React from 'react';
import { act, cleanup, render, screen, waitFor, within, fireEvent } from '@testing-library/react';
import { BriefcaseRegular, ClipboardTaskRegular } from '@fluentui/react-icons';
import { App } from '../App';
import { CONFIRM_MESSAGES } from '../confirm/proposalTools';
import { EDIT_HINT, LINK_NOT_OPENED, NOT_SET, NO_NAME, OPEN_LABEL, SHORTENED } from '../card/SummaryCard';
import { MESSAGES, parseCardResult, parseOpening, safeLink, type OpeningRecord } from '../card/cardData';
import { McpHostContext, type McpHostConnection } from '../../../shared/mcp/mcpHostContext';

const MATTER = '4f1c7a52-9b0e-4c36-8d11-2a6f5b7c9e01';
const PROJECT = '7d2e91c4-5a3b-4f68-b1c2-0e9d8a7b6c54';
const LINK = 'https://org.example.crm/main.aspx?pagetype=entityrecord&etn=sprk_matter&id=4f1c7a52-9b0e-4c36-8d11-2a6f5b7c9e01';

function field(key: string, label: string, value?: string | null, extra: Record<string, unknown> = {}) {
  return { key, label, editable: key !== 'number', ...(value === undefined ? {} : { value }), ...extra };
}

function matterCard(overrides: Record<string, unknown> = {}) {
  return {
    recordType: 'matter',
    recordId: MATTER,
    rowVersion: '4711',
    consoleLink: LINK,
    fields: [
      field('number', 'Number', '2026-0142'),
      field('title', 'Title', 'Acme acquisition'),
      field('description', 'Description', 'Buy-side diligence.\nSecond line.'),
      field('type', 'Matter Type', 'Transaction', { id: 'aaaaaaaa-1111-4111-8111-aaaaaaaaaaaa' }),
      field('practiceArea', 'Practice Area', 'Corporate', { id: 'bbbbbbbb-2222-4222-8222-bbbbbbbbbbbb' }),
      field('assignedTo', 'Assigned To', 'Dana Reyes', { id: 'cccccccc-3333-4333-8333-cccccccccccc' }),
    ],
    ...overrides,
  };
}

function projectCard() {
  return {
    recordType: 'project',
    recordId: PROJECT,
    rowVersion: '12',
    consoleLink: 'https://org.example.crm/main.aspx?pagetype=entityrecord&etn=sprk_project&id=' + PROJECT,
    fields: [
      field('number', 'Number', 'P-0007'),
      field('title', 'Title', 'Data room clean-up'),
      field('description', 'Description', 'Tidy the folders.'),
      field('type', 'Project Type', 'Internal'),
      field('practiceArea', 'Practice Area', 'Corporate'),
      field('assignedTo', 'Assigned To', 'Dana Reyes'),
    ],
  };
}

const opening = (recordType = 'matter', recordId = MATTER, extra: Record<string, unknown> = {}) => ({
  recordType,
  recordId,
  mode: 'summary',
  ...extra,
});

type Answer = { structuredContent?: unknown; isError?: boolean; content?: Array<{ type: string; text?: string }> } | Error | 'never';
type Calls = Array<{ name: string; args: Record<string, unknown> }>;

const ok = (structuredContent: unknown) => ({ structuredContent });
const failed = (reasonCode: string) => ({
  isError: true,
  structuredContent: { reasonCode, message: 'refused', status: 404 },
  content: [{ type: 'text', text: 'refused' }],
});

/** A host whose callTool answers from a queue (the last answer repeats) after the latency of a bridge round trip. */
function host(openingResult: unknown, answers: Answer[] = [ok(matterCard())], extra: Partial<McpHostConnection> = {}) {
  const calls: Calls = [];
  const queue = [...answers];
  const callTool = jest.fn(async (name: string, args: Record<string, unknown>) => {
    calls.push({ name, args });
    await new Promise(resolve => setTimeout(resolve, 5));
    const answer = queue.length > 1 ? queue.shift()! : queue[0];
    if (answer === 'never') return new Promise<never>(() => undefined);
    if (answer instanceof Error) throw answer;
    return answer;
  });
  const openLink = jest.fn(async () => true);
  const connection: McpHostConnection = {
    isConnected: true,
    error: null,
    hostContext: { theme: 'light' },
    toolResult: openingResult,
    callTool,
    openLink,
    requestDisplayMode: jest.fn(async () => null),
    ...extra,
  };
  return { connection, calls, callTool, openLink };
}

function mount(connection: McpHostConnection, props: React.ComponentProps<typeof App> = {}) {
  const tree = (c: McpHostConnection) => (
    <McpHostContext.Provider value={c}>
      <App {...props} />
    </McpHostContext.Provider>
  );
  const view = render(tree(connection));
  return { ...view, rerenderWith: (next: McpHostConnection) => view.rerender(tree(next)) };
}

/** The markup of an icon, to compare which icon a card drew (icons are SVG with no accessible name). */
function iconMarkup(icon: React.ReactElement): string {
  const { container, unmount } = render(icon);
  const markup = container.querySelector('svg')?.outerHTML ?? '';
  unmount();
  return markup;
}

const cardRegion = () => screen.findByRole('listitem');
const rowOf = (label: string) => screen.getByText(label).closest('div') as HTMLElement;

let fetchSpy: jest.Mock;
let xrmReads: jest.Mock;

beforeEach(() => {
  fetchSpy = jest.fn(() => Promise.reject(new Error('the widget must not call fetch')));
  (globalThis as { fetch?: unknown }).fetch = fetchSpy;
  (globalThis as { XMLHttpRequest?: unknown }).XMLHttpRequest = jest.fn(() => {
    throw new Error('the widget must not use XMLHttpRequest');
  });
  xrmReads = jest.fn();
  Object.defineProperty(window, 'Xrm', {
    configurable: true,
    get() {
      xrmReads();
      return undefined;
    },
  });
});

afterEach(() => {
  cleanup();
  delete (window as { Xrm?: unknown }).Xrm;
  delete (globalThis as { fetch?: unknown }).fetch;
  jest.restoreAllMocks();
});

describe('summary mode: a matter card', () => {
  it('calls spaarke_get_record_card once and draws the header, the field rows, Open in Spaarke and the hint', async () => {
    const { connection, calls } = host(opening());
    mount(connection);

    const card = await cardRegion();
    expect(calls).toEqual([{ name: 'spaarke_get_record_card', args: { recordType: 'matter', recordId: MATTER } }]);

    // Header: icon, number, title.
    expect(within(card).getByText('2026-0142')).toBeInTheDocument();
    expect(within(card).getByRole('heading', { name: 'Acme acquisition' })).toBeInTheDocument();
    expect(card.querySelector('svg')?.outerHTML).toBe(iconMarkup(<BriefcaseRegular />));

    // The fact list: label and value of every field the tool returned, in its order, none for the header fields.
    const terms = within(card).getAllByRole('term').map(t => t.textContent);
    expect(terms).toEqual(['Description', 'Matter Type', 'Practice Area', 'Assigned To']);
    const details = within(card).getAllByRole('definition').map(d => d.textContent);
    expect(details).toEqual(['Buy-side diligence.\nSecond line.', 'Transaction', 'Corporate', 'Dana Reyes']);

    expect(within(card).getByRole('button', { name: OPEN_LABEL })).toBeInTheDocument();
    expect(within(card).getByText(EDIT_HINT)).toBeInTheDocument();
    expect(EDIT_HINT).toBe("To change a field, tell Copilot, for example 'update the title to …'");

    // Settled: the one read stayed one read.
    await waitFor(() => expect(calls).toHaveLength(1));
  });

  it('shows a skeleton while the card loads, then replaces it', async () => {
    const { connection } = host(opening());
    mount(connection);
    expect(screen.getByRole('status', { name: 'Loading the record card' })).toBeInTheDocument();
    await cardRegion();
    expect(screen.queryByRole('status', { name: 'Loading the record card' })).toBeNull();
  });

  it('draws no row and no placeholder for a field the tool left out (secured, NFR-07)', async () => {
    const card = matterCard({ fields: matterCard().fields.filter(f => f.key !== 'description') });
    mount(host(opening(), [ok(card)]).connection);
    const region = await cardRegion();

    expect(within(region).queryByText('Description')).toBeNull();
    expect(within(region).getAllByRole('term').map(t => t.textContent)).toEqual([
      'Matter Type',
      'Practice Area',
      'Assigned To',
    ]);
    expect(within(region).queryByText(NOT_SET)).toBeNull();
    expect(within(region).queryByText('—')).toBeNull();
  });

  it('says "Not set" for a readable field that has no value, and "(shortened)" for a value the tool cut', async () => {
    const card = matterCard({
      fields: [
        field('number', 'Number', '2026-0142'),
        field('title', 'Title', 'Acme acquisition'),
        field('description', 'Description', 'Long text', { truncated: true }),
        field('type', 'Matter Type'),
        field('practiceArea', 'Practice Area', null),
        field('assignedTo', 'Assigned To', ''),
      ],
    });
    mount(host(opening(), [ok(card)]).connection);
    const region = await cardRegion();

    expect(within(region).getAllByText(NOT_SET)).toHaveLength(3);
    expect(within(rowOf('Description')).getByText(SHORTENED, { exact: false })).toBeInTheDocument();
    expect(within(rowOf('Matter Type')).queryByText(SHORTENED, { exact: false })).toBeNull();
  });

  it('a lookup with an id but no value shows "(no name)", not "Not set" (it is not blank)', async () => {
    const card = matterCard({
      fields: [
        field('number', 'Number', '2026-0142'),
        field('title', 'Title', 'Acme acquisition'),
        field('type', 'Matter Type', null, { id: 'aaaaaaaa-1111-4111-8111-aaaaaaaaaaaa' }),
        field('practiceArea', 'Practice Area'),
      ],
    });
    mount(host(opening(), [ok(card)]).connection);
    const region = await cardRegion();
    expect(within(rowOf('Matter Type')).getByText(NO_NAME)).toBeInTheDocument();
    expect(within(rowOf('Matter Type')).queryByText(NOT_SET)).toBeNull();
    expect(within(rowOf('Practice Area')).getByText(NOT_SET)).toBeInTheDocument();
    expect(within(region).getAllByText(NOT_SET)).toHaveLength(1);
  });

  it('draws a header from what is readable when the number or title is secured', async () => {
    const card = matterCard({ fields: matterCard().fields.filter(f => f.key !== 'number' && f.key !== 'title') });
    mount(host(opening(), [ok(card)]).connection);
    const region = await cardRegion();
    // Never an empty heading: the record type names the card.
    expect(within(region).getByRole('heading', { name: 'Matter' })).toBeInTheDocument();
    expect(within(region).queryByText('2026-0142')).toBeNull();
  });
});

describe('summary mode: a project card', () => {
  it('draws the project icon and the project labels (the record type drives both)', async () => {
    const { connection, calls } = host(opening('project', PROJECT), [ok(projectCard())]);
    mount(connection);
    const region = await cardRegion();

    expect(calls[0].args).toEqual({ recordType: 'project', recordId: PROJECT });
    expect(region.querySelector('svg')?.outerHTML).toBe(iconMarkup(<ClipboardTaskRegular />));
    expect(region.querySelector('svg')?.outerHTML).not.toBe(iconMarkup(<BriefcaseRegular />));
    expect(within(region).getByRole('heading', { name: 'Data room clean-up' })).toBeInTheDocument();
    expect(within(region).getAllByRole('term').map(t => t.textContent)).toEqual([
      'Description',
      'Project Type',
      'Practice Area',
      'Assigned To',
    ]);
  });
});

describe('summary mode: a card that cannot be drawn is one line, never a blank card', () => {
  async function oneLine(connection: McpHostConnection, text: string, props: React.ComponentProps<typeof App> = {}) {
    mount(connection, props);
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(text);
    // No card, no Open in Spaarke, no field rows.
    expect(screen.queryByRole('listitem')).toBeNull();
    expect(screen.queryByRole('button')).toBeNull();
    expect(screen.queryAllByRole('term')).toEqual([]);
    expect(screen.getAllByRole('alert')).toHaveLength(1);
  }

  it('a tool error that says not found (or not readable) shows the not-found line', async () => {
    await oneLine(host(opening(), [failed('record.not_found')]).connection, MESSAGES.notFound);
  });

  it('a sign-in error and an access-check outage each have their own line', async () => {
    await oneLine(host(opening(), [failed('DATAVERSE_USER_CONTEXT_REQUIRED')]).connection, MESSAGES.signIn);
    cleanup();
    await oneLine(host(opening(), [failed('ACCESS_CHECK_UNAVAILABLE')]).connection, MESSAGES.unavailable);
  });

  it('any other tool error shows the generic line, not the tool message', async () => {
    await oneLine(host(opening(), [failed('record.something_new')]).connection, MESSAGES.generic);
    expect(screen.queryByText('refused')).toBeNull();
  });

  it.each([
    ['no structuredContent', { content: [{ type: 'text', text: 'hi' }] }],
    ['no fields', ok({ recordType: 'matter', recordId: MATTER })],
    ['fields that are not a list', ok({ recordType: 'matter', recordId: MATTER, fields: 'x' })],
    ['a record type the widget does not know', ok({ ...matterCard(), recordType: 'document' })],
    ['an answer for another record', ok({ ...matterCard(), recordId: PROJECT })],
  ] as Array<[string, Answer]>)('malformed: %s', async (_name, answer) => {
    await oneLine(host(opening(), [answer]).connection, MESSAGES.malformed);
  });

  it('an answer with the record id in another case or in braces is the same record (ADR-044)', async () => {
    mount(host(opening(), [ok(matterCard({ recordId: `{${MATTER.toUpperCase()}}` }))]).connection);
    expect(await cardRegion()).toBeInTheDocument();
  });

  it('a host that rejects the call shows the host line', async () => {
    await oneLine(host(opening(), [new Error('MCP error -32001: Request timed out')]).connection, MESSAGES.host);
    expect(screen.queryByText(/-32001/)).toBeNull();
  });

  it('a host that never answers shows the host line when the call timeout passes', async () => {
    await oneLine(host(opening(), ['never']).connection, MESSAGES.host, { callTimeoutMs: 40 });
  });

  it('skips a field entry that has no key or label, and draws the rest', async () => {
    const card = matterCard({ fields: [...matterCard().fields, { key: 'x' }, 'nonsense', null] });
    mount(host(opening(), [ok(card)]).connection);
    const region = await cardRegion();
    expect(within(region).getAllByRole('term')).toHaveLength(4);
  });
});

describe('the opening result', () => {
  it.each([
    ['null record type', { recordType: null, recordId: MATTER }],
    ['an unknown record type', { recordType: 'document', recordId: MATTER }],
    ['no record id', { recordType: 'matter' }],
    ['an unknown mode', { recordType: 'matter', recordId: MATTER, mode: 'wide' }],
    ['not an object', 'matter'],
  ])('%s is one error line and no tool call', async (_name, result) => {
    const { connection, calls } = host(result);
    mount(connection);
    expect(await screen.findByRole('alert')).toHaveTextContent(MESSAGES.malformed);
    expect(calls).toEqual([]);
  });

  it('a failed show tool (record.not_found) shows the not-found line, not the unreadable line, and calls no tool', async () => {
    const { connection, calls } = host({ reasonCode: 'record.not_found', message: 'refused', status: 404 });
    mount(connection);
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(MESSAGES.notFound);
    expect(screen.queryByText(MESSAGES.malformed)).toBeNull();
    expect(screen.getAllByRole('alert')).toHaveLength(1);
    expect(calls).toEqual([]);
  });

  it('a failed show tool (record.ambiguous) shows a neutral line, not an error, and does not contradict Copilot', async () => {
    const { connection, calls } = host({
      reasonCode: 'record.ambiguous',
      message: 'Two matters match.',
      status: 409,
      candidates: [{ recordId: MATTER }, { recordId: PROJECT }],
    });
    mount(connection);
    const status = await screen.findByRole('status');
    expect(status).toHaveTextContent(MESSAGES.ambiguous);
    expect(MESSAGES.ambiguous).toBe('More than one record matches; Copilot will ask which one.');
    expect(screen.queryByRole('alert')).toBeNull();
    expect(screen.queryByText(MESSAGES.malformed)).toBeNull();
    expect(calls).toEqual([]);
  });

  it('any other failed show tool reasonCode shows the generic line', () => {
    expect(parseOpening({ reasonCode: 'record.something_new', message: 'x', status: 500 })).toEqual({
      status: 'failed',
      kind: 'error',
      message: MESSAGES.generic,
    });
  });

  it.each([
    ['a word', 'not-a-guid'],
    ['a short hex string', '4f1c7a52'],
    ['a GUID with a suffix', `${MATTER}-extra`],
  ])('a record id that is %s is the malformed opening and no tool call', async (_name, recordId) => {
    const { connection, calls } = host({ recordType: 'matter', recordId, mode: 'summary' });
    mount(connection);
    expect(await screen.findByRole('alert')).toHaveTextContent(MESSAGES.malformed);
    expect(calls).toEqual([]);
  });

  it('waits (a skeleton, no call) until the host delivers it, then reads the card', async () => {
    const first = host(null);
    const view = mount(first.connection);
    expect(screen.getByRole('status', { name: 'Opening the record card' })).toBeInTheDocument();
    expect(first.calls).toEqual([]);

    view.rerenderWith({ ...first.connection, toolResult: opening() });
    expect(await cardRegion()).toBeInTheDocument();
    expect(first.calls).toHaveLength(1);
  });

  it('says none arrived when the host never delivers one', async () => {
    mount(host(null).connection, { resultWaitMs: 30 });
    expect(await screen.findByRole('alert')).toHaveTextContent('No record arrived');
  });

  it('says so when the host connection failed', async () => {
    mount(host(null, [ok(matterCard())], { isConnected: false, error: new Error('handshake') }).connection);
    expect(await screen.findByRole('alert')).toHaveTextContent('host connection failed');
  });

  it('a new opening result for another record reads that record', async () => {
    const first = host(opening(), [ok(matterCard()), ok(projectCard())]);
    const view = mount(first.connection);
    await cardRegion();

    view.rerenderWith({ ...first.connection, toolResult: opening('project', PROJECT) });
    expect(await screen.findByRole('heading', { name: 'Data room clean-up' })).toBeInTheDocument();
    expect(first.calls.map(c => c.args.recordId)).toEqual([MATTER, PROJECT]);
  });

  it('parseOpening reads ids as bare lowercase and an absent mode as summary', () => {
    expect(parseOpening({ recordType: 'matter', recordId: `{${MATTER.toUpperCase()}}` })).toEqual({
      status: 'opening',
      opening: { recordType: 'matter', recordId: MATTER, mode: 'summary' },
    });
  });
});

describe('Open in Spaarke', () => {
  it('asks the host to open the tool link, and only that link', async () => {
    const { connection, openLink } = host(opening());
    mount(connection);
    fireEvent.click(await screen.findByRole('button', { name: OPEN_LABEL }));
    await waitFor(() => expect(openLink).toHaveBeenCalledTimes(1));
    expect(openLink).toHaveBeenCalledWith(LINK);
    expect(screen.queryByText(LINK_NOT_OPENED)).toBeNull();
  });

  it('says so when the host did not open it, or throws', async () => {
    const refused = host(opening(), [ok(matterCard())], { openLink: jest.fn(async () => false) });
    mount(refused.connection);
    fireEvent.click(await screen.findByRole('button', { name: OPEN_LABEL }));
    expect(await screen.findByText(LINK_NOT_OPENED)).toBeInTheDocument();
    cleanup();

    const thrown = host(opening(), [ok(matterCard())], {
      openLink: jest.fn(async () => {
        throw new Error('bridge down');
      }),
    });
    mount(thrown.connection);
    fireEvent.click(await screen.findByRole('button', { name: OPEN_LABEL }));
    expect(await screen.findByText(LINK_NOT_OPENED)).toBeInTheDocument();
  });

  it.each([
    ['a script link', 'javascript:alert(1)'],
    ['a relative link', '/main.aspx?id=1'],
    ['no link', undefined],
    ['an empty link', ''],
  ])('draws no button for %s (nothing is ever handed to the host that is not http or https)', async (_name, link) => {
    mount(host(opening(), [ok(matterCard({ consoleLink: link }))]).connection);
    const region = await cardRegion();
    expect(within(region).queryByRole('button')).toBeNull();
    expect(within(region).getByText(EDIT_HINT)).toBeInTheDocument();
  });

  it('is a real button and the only tab stop in the card (keyboard: focus, Enter and Space are the browser button)', async () => {
    mount(host(opening()).connection);
    const region = await cardRegion();
    const button = within(region).getByRole('button', { name: OPEN_LABEL });
    expect(button.tagName).toBe('BUTTON');
    expect(button).not.toBeDisabled();

    const tabStops = Array.from(region.querySelectorAll<HTMLElement>('a[href], button, input, select, textarea, [tabindex]')).filter(
      el => el.getAttribute('tabindex') !== '-1'
    );
    expect(tabStops).toEqual([button]);
    act(() => button.focus());
    expect(document.activeElement).toBe(button);
  });

  it('safeLink accepts only absolute http(s) URLs', () => {
    expect(safeLink('https://a.example/x')).toBe('https://a.example/x');
    expect(safeLink('http://a.example/')).toBe('http://a.example/');
    expect(safeLink('ftp://a.example/')).toBeNull();
    expect(safeLink('data:text/html,hi')).toBeNull();
    expect(safeLink(5)).toBeNull();
  });
});

describe('confirm mode without a proposal (the confirm card is covered in ConfirmCard.test.tsx)', () => {
  const confirmOpening = opening('matter', MATTER, { mode: 'confirm' });

  it('shows one error line and calls no tool when a confirm opening names no draft', () => {
    const { connection, calls } = host(confirmOpening);
    mount(connection);
    expect(screen.getByRole('alert')).toHaveTextContent(CONFIRM_MESSAGES.malformed);
    expect(calls).toEqual([]);
    expect(screen.queryByRole('listitem')).toBeNull();
  });

  it('shows the same line when the mode is the prop (it overrides the opening result)', () => {
    const { connection, calls } = host(opening());
    mount(connection, { mode: 'confirm' });
    expect(screen.getByRole('alert')).toHaveTextContent(CONFIRM_MESSAGES.malformed);
    expect(calls).toEqual([]);
  });

  it('the summary prop draws the card from a confirm opening', async () => {
    mount(host(confirmOpening).connection, { mode: 'summary' });
    expect(await cardRegion()).toBeInTheDocument();
  });
});

describe('theme and isolation', () => {
  it('follows the host theme (light, then dark) and carries no colour of its own', async () => {
    const light = host(opening());
    const view = mount(light.connection);
    await cardRegion();
    expect(document.querySelector('[data-theme="light"]')).not.toBeNull();

    view.rerenderWith({ ...light.connection, hostContext: { theme: 'dark' } });
    await waitFor(() => expect(document.querySelector('[data-theme="dark"]')).not.toBeNull());
    expect(document.querySelector('[data-theme="light"]')).toBeNull();
    // The card is still there after the switch, and nothing was read again for it.
    expect(screen.getByRole('listitem')).toBeInTheDocument();
    expect(light.calls).toHaveLength(1);
  });

  it('makes no network request, uses no XMLHttpRequest and never reads window.Xrm', async () => {
    const { connection } = host(opening());
    mount(connection);
    fireEvent.click(await screen.findByRole('button', { name: OPEN_LABEL }));
    await waitFor(() => expect(connection.openLink).toHaveBeenCalled());
    cleanup();
    mount(host(opening(), [failed('record.not_found')]).connection);
    await screen.findByRole('alert');

    expect(fetchSpy).not.toHaveBeenCalled();
    expect(globalThis.XMLHttpRequest).not.toHaveBeenCalled();
    expect(xrmReads).not.toHaveBeenCalled();
  });
});

describe('parseCardResult', () => {
  const asked: OpeningRecord = { recordType: 'matter', recordId: MATTER, mode: 'summary' };

  it('keeps the tool order, the row version and a safe link; no result is a failure', () => {
    const outcome = parseCardResult({ structuredContent: matterCard() }, asked);
    expect(outcome.status).toBe('card');
    if (outcome.status === 'card') {
      expect(outcome.card.fields.map(f => f.key)).toEqual(['number', 'title', 'description', 'type', 'practiceArea', 'assignedTo']);
      expect(outcome.card.rowVersion).toBe('4711');
      expect(outcome.card.consoleLink).toBe(LINK);
    }
    expect(parseCardResult(null, asked)).toMatchObject({ status: 'failed' });
  });
});
