/**
 * Widget-level tests for the submit card MCP App (spaarke-intake-pipeline-r1 task 044, FR-21).
 *
 * The widget's own `App` over the REAL widget transport; only the host's `callTool` (the postMessage bridge) and `openLink` are doubles. The
 * document arrives as the `structuredContent` of `spaarke_submit_request`; Submit is the app-only `spaarke_commit_request_submit`.
 */
import * as React from 'react';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { App, NOT_CONNECTED, NO_RESULT, OPENING } from '../App';
import { TEXT, parseOpening, parseSubmit, safeLink } from '../submit/submitData';
import { McpHostContext, type McpHostConnection } from '../../../shared/mcp/mcpHostContext';

const DOCUMENT = '04400000-0000-4000-8000-0000000000d1';
const CARD = '04400000-0000-4000-8000-0000000000ca';
const REQUEST = '04400000-0000-4000-8000-0000000000e1';
const LINK = `https://org.example.com/main.aspx?pagetype=entityrecord&etn=sprk_servicerequest&id=${REQUEST}`;
const FILE = 'Acme NDA.docx';

const opening = (extra: Record<string, unknown> = {}) => ({
  documentId: DOCUMENT,
  fileName: FILE,
  requestTypes: ['nda'],
  cardKey: CARD,
  ...extra,
});

type Answer =
  | { structuredContent?: unknown; isError?: boolean; content?: Array<{ type: string; text?: string }> }
  | Error
  | 'never';

const submitted = (extra: Record<string, unknown> = {}) => ({
  structuredContent: { requestId: REQUEST, requestNumber: 'RQST-0044', link: LINK, ...extra },
});
const refused = (reasonCode: string, status: number, message = `words of ${reasonCode}`) => ({
  isError: true,
  structuredContent: { reasonCode, message, status, correlationId: 'c' },
  content: [{ type: 'text', text: message }],
});

/** A host whose callTool answers from a queue (the last answer repeats). */
function host(openingResult: unknown, answers: Answer[] = [submitted()], extra: Partial<McpHostConnection> = {}) {
  const calls: Array<{ name: string; args: Record<string, unknown> }> = [];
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
  return { connection, calls, openLink };
}

function mount(connection: McpHostConnection, props: React.ComponentProps<typeof App> = {}) {
  return render(
    <McpHostContext.Provider value={connection}>
      <App {...props} />
    </McpHostContext.Provider>
  );
}

const submitButton = () => screen.getByRole('button', { name: TEXT.submit });
const noSubmit = () => screen.queryByRole('button', { name: /submit/i });
const nda = () => screen.getByRole('radio', { name: TEXT.nda });
const undecided = () => screen.getByRole('radio', { name: TEXT.undecided });
const press = () => fireEvent.click(submitButton());

let fetchSpy: jest.Mock;

beforeEach(() => {
  fetchSpy = jest.fn(() => Promise.reject(new Error('the widget must not call fetch')));
  (globalThis as { fetch?: unknown }).fetch = fetchSpy;
});

afterEach(() => {
  expect(fetchSpy).not.toHaveBeenCalled();
  cleanup();
  delete (globalThis as { fetch?: unknown }).fetch;
});

describe('the open card', () => {
  it('shows the file, the type choice, what Submit does and one Submit, and sends nothing', () => {
    const { connection, calls } = host(opening());
    mount(connection);

    expect(screen.getByText(FILE)).toBeInTheDocument();
    expect(screen.getByRole('radiogroup', { name: TEXT.typeLabel })).toBeInTheDocument();
    expect(undecided()).toBeChecked();
    expect(nda()).not.toBeChecked();
    expect(
      screen.getByText('A copy of this document goes to a new request that your team can open.')
    ).toBeInTheDocument();
    expect(submitButton()).toHaveAccessibleDescription(TEXT.copy);
    expect(screen.getAllByRole('button')).toHaveLength(1);
    expect(calls).toEqual([]);
  });

  it('preselects the type the opening names', () => {
    mount(host(opening({ requestType: 'nda' })).connection);
    expect(nda()).toBeChecked();
  });

  it('has no NDA choice when the server offers none, and a plain name when there is none', () => {
    mount(host(opening({ requestTypes: [], requestType: 'nda', fileName: undefined })).connection);
    expect(screen.queryByRole('radio', { name: TEXT.nda })).toBeNull();
    expect(undecided()).toBeChecked();
    expect(screen.getByText(TEXT.noName)).toBeInTheDocument();
  });

  it('follows the host theme', () => {
    const { container } = mount(host(opening(), [submitted()], { hostContext: { theme: 'dark' } }).connection);
    expect(container.querySelector('[data-theme]')).toHaveAttribute('data-theme', 'dark');
  });
});

describe('a press', () => {
  it('sends the document, the card key and the chosen type once, and is busy meanwhile', async () => {
    const { connection, calls } = host(opening());
    mount(connection);
    fireEvent.click(nda());

    const button = submitButton();
    // Two presses before the card is drawn again.
    act(() => {
      button.click();
      button.click();
    });

    const busy = await screen.findByRole('button', { name: TEXT.submitting });
    expect(busy).toHaveAttribute('aria-disabled', 'true');
    expect(busy).toHaveAttribute('aria-busy', 'true');
    expect(nda()).toBeDisabled();
    await screen.findByText('Submitted: RQST-0044');
    expect(calls).toEqual([
      {
        name: 'spaarke_commit_request_submit',
        args: { documentId: DOCUMENT, idempotencyKey: CARD, requestType: 'nda' },
      },
    ]);
  });

  it('sends no type for "Let Spaarke decide"', async () => {
    const { connection, calls } = host(opening());
    mount(connection);
    press();
    await screen.findByText('Submitted: RQST-0044');
    expect(calls[0].args).toEqual({ documentId: DOCUMENT, idempotencyKey: CARD });
  });

  it('after a success shows the number and the link, moves focus to the answer, and has no Submit', async () => {
    const { connection, openLink } = host(opening());
    mount(connection);
    press();

    const answer = await screen.findByText('Submitted: RQST-0044');
    expect(noSubmit()).toBeNull();
    expect(screen.queryByRole('radiogroup')).toBeNull();
    await waitFor(() => expect(document.activeElement).toContainElement(answer));
    await act(async () => fireEvent.click(screen.getByRole('button', { name: TEXT.open })));
    expect(openLink).toHaveBeenCalledWith(LINK);
    expect(screen.queryByText(TEXT.linkNotOpened)).toBeNull();
  });

  it('is a success without a number and without a usable link', async () => {
    mount(host(opening(), [submitted({ requestNumber: undefined, link: 'javascript:alert(1)' })]).connection);
    press();
    expect(await screen.findByText(TEXT.submitted)).toBeInTheDocument();
    expect(screen.queryByRole('button')).toBeNull();
  });

  it('says so when the host does not open the link', async () => {
    mount(host(opening(), [submitted()], { openLink: jest.fn(async () => false) }).connection);
    press();
    fireEvent.click(await screen.findByRole('button', { name: TEXT.open }));
    expect(await screen.findByText(TEXT.linkNotOpened)).toBeInTheDocument();
  });
});

describe('an unknown outcome', () => {
  const unknown: Array<[string, Answer, string]> = [
    ['the host times out', 'never', TEXT.unknown],
    ['the host rejects', new Error('MCP error -32001'), TEXT.unknown],
    [
      'an unexpected server fault',
      { isError: true, content: [{ type: 'text', text: 'An error occurred.' }] },
      TEXT.unknown,
    ],
    ['a success that cannot be read', { structuredContent: { ok: true } }, TEXT.unknown],
    ['a 503', refused('INTAKE_UNAVAILABLE', 503), 'words of INTAKE_UNAVAILABLE'],
    ['a press still running', refused('mcp.idempotency_in_progress', 409), 'words of mcp.idempotency_in_progress'],
  ];

  it.each(unknown)('%s: says why, locks the type, and Submit repeats the same press', async (_name, answer, words) => {
    const { connection, calls } = host(opening({ requestType: 'nda' }), [answer, submitted()]);
    mount(connection, { callTimeoutMs: 50 });
    press();

    expect(await screen.findByRole('alert')).toHaveTextContent(words);
    expect(nda()).toBeDisabled();
    expect(undecided()).toBeDisabled();
    expect(screen.getByText(TEXT.typeLocked)).toBeInTheDocument();
    press();

    await screen.findByText('Submitted: RQST-0044');
    expect(calls).toHaveLength(2);
    expect(calls[1]).toEqual(calls[0]);
    expect(calls[1].args).toEqual({ documentId: DOCUMENT, idempotencyKey: CARD, requestType: 'nda' });
  });

  it('says that it may have been sent and that Submit does not send it twice', () => {
    expect(TEXT.unknown).toBe(
      'No answer arrived. The document may have been sent. Press Submit again to check: it is not sent twice.'
    );
  });
});

describe('a refusal', () => {
  it.each([
    ['INTAKE_DISABLED', 503],
    ['INTAKE_DOCUMENT_REFUSED', 409],
    ['INTAKE_DOCUMENT_NOT_FOUND', 404],
    ['INTAKE_FORBIDDEN', 403],
    ['INTAKE_FILE_TOO_LARGE', 413],
    ['INTAKE_IDEMPOTENCY_KEY_REUSED', 409],
    ['INTAKE_OWNER_UNRESOLVED', 500],
  ])('%s is final: the words of the server and no Submit', async (reasonCode, status) => {
    mount(host(opening(), [refused(reasonCode, status)]).connection);
    press();
    expect(await screen.findByRole('alert')).toHaveTextContent(`words of ${reasonCode}`);
    expect(screen.queryByRole('button')).toBeNull();
    expect(screen.queryByRole('radiogroup')).toBeNull();
  });

  it.each([
    ['mcp.invalid_argument', 400, TEXT.failed],
    ['DATAVERSE_USER_CONTEXT_REQUIRED', 401, TEXT.signIn],
  ])('%s shows a line for people, not the words for the model', async (reasonCode, status, line) => {
    mount(host(opening(), [refused(reasonCode, status, "'documentId' must be a GUID")]).connection);
    press();
    expect(await screen.findByRole('alert')).toHaveTextContent(line);
    expect(screen.queryByText(/documentId/)).toBeNull();
  });

  it('of the type waits for the other choice, then sends it with the same key', async () => {
    const { connection, calls } = host(opening({ requestType: 'nda' }), [
      refused('INTAKE_NOT_REVIEWABLE', 400),
      submitted(),
    ]);
    mount(connection);
    press();

    expect(await screen.findByRole('alert')).toHaveTextContent('words of INTAKE_NOT_REVIEWABLE');
    expect(submitButton()).toHaveAttribute('aria-disabled', 'true');
    expect(submitButton()).toHaveAccessibleDescription('words of INTAKE_NOT_REVIEWABLE');
    press();
    expect(calls).toHaveLength(1);

    fireEvent.click(undecided());
    press();
    await screen.findByText('Submitted: RQST-0044');
    expect(calls[1].args).toEqual({ documentId: DOCUMENT, idempotencyKey: CARD });
  });
});

describe('the opening', () => {
  it.each([
    ['nothing usable', {}],
    ['a text', 'text'],
    ['no document', opening({ documentId: 'x' })],
    ['no card key', opening({ cardKey: undefined })],
    ['no types', opening({ requestTypes: undefined })],
  ])('with %s is one line and no Submit', (_name, result) => {
    mount(host(result).connection);
    expect(screen.getByRole('alert')).toHaveTextContent(TEXT.malformed);
    expect(noSubmit()).toBeNull();
  });

  it('that failed says why: the words of the server, or a plain line for any other reason', () => {
    const body = (reasonCode: string) => refused(reasonCode, 404).structuredContent;
    const { unmount } = mount(host(body('INTAKE_DOCUMENT_NOT_FOUND')).connection);
    expect(screen.getByRole('alert')).toHaveTextContent('words of INTAKE_DOCUMENT_NOT_FOUND');
    expect(noSubmit()).toBeNull();
    unmount();

    mount(host(body('mcp.invalid_argument')).connection);
    expect(screen.getByRole('alert')).toHaveTextContent(TEXT.notOpened);
  });

  it('is a skeleton while it loads, and a line when it never comes or the host failed', async () => {
    const { unmount } = mount(host(null).connection, { resultWaitMs: 20 });
    expect(screen.getByRole('status', { name: OPENING })).toBeInTheDocument();
    expect(await screen.findByRole('alert')).toHaveTextContent(NO_RESULT);
    unmount();

    mount(host(null, [], { isConnected: false, error: new Error('x') }).connection);
    expect(screen.getByRole('alert')).toHaveTextContent(NOT_CONNECTED);
  });
});

describe('the parsers', () => {
  it('take only web links', () => {
    expect(safeLink(LINK)).toBe(LINK);
    for (const bad of ['javascript:alert(1)', 'main.aspx', '', 7]) expect(safeLink(bad)).toBeNull();
  });

  it('never throw', () => {
    for (const bad of [null, undefined, 7, [], 'x']) expect(parseOpening(bad).status).toBe('malformed');
    expect(parseSubmit({}).status).toBe('retry');
  });
});
