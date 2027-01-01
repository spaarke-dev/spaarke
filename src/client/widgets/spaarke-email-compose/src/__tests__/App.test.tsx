/**
 * Widget-level tests for the email compose MCP App (spaarkeai-mcp-bff-api-r2 task 040; spec FR-12, FR-16, NFR-06, NFR-09).
 *
 * The widget's own `App` under a plain host connection (no ext-apps SDK), mounting the REAL shared `EmailComposer` and the real
 * `useMcpEmailHostProps` over the real widget transport; only the host's `callTool` (the postMessage bridge) is a double. The draft
 * arrives as the `structuredContent` of `spaarke_compose_email` that opened the widget. The tests prove:
 *  - only the v1 controls render (exact-label checks, each shown able to fail by a control mount without the host switches);
 *  - the draft pre-fills To, Cc, subject and body; the regarding matter is a fixed chip with no remove control; suggested documents are
 *    already attached;
 *  - Send calls `spaarke_send_email` through the transport with task 011's D4 arguments (regardingId, attachmentDocumentIds, a key);
 *  - the picker lists only the matter's documents (through `spaarke_list_documents` for that matter) and shows an error outcome;
 *  - a `callTool` that never answers is an unknown outcome ("may not have been sent"), and a send retried after it carries the same key;
 *  - ZERO fetch and ZERO Xrm use.
 */
import * as React from 'react';
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { EmailComposer } from '@spaarke/ui-components/components/EmailComposer/EmailComposer';
import { EMAIL_BODY_TEXT } from '@spaarke/ui-components/components/EmailComposer/emailBodyReview';
import { App, RESULT_WAIT_MS, SENT_FILED, SENT_NOT_FILED, SENT_TITLE } from '../App';
import { PICKER_TITLE } from '../compose/DocumentPicker';
import { parseComposeResult, NO_DRAFT_MESSAGE, NO_MATTER_MESSAGE } from '../compose/draft';
import { McpHostContext, type McpHostConnection } from '../../../shared/mcp/mcpHostContext';

// The composer mounts a Lexical editor and Fluent dialogs; on a busy machine the 1 s default of findBy / waitFor is too tight for them.
configure({ asyncUtilTimeout: 5000 });

const MATTER = '4f1c7a52-9b0e-4c36-8d11-2a6f5b7c9e01';
const DOC_SUGGESTED = 'a1111111-1111-4111-8111-111111111111';
const DOC_OTHER = 'b2222222-2222-4222-8222-222222222222';
const BODY_TEXT = 'The hearing date has moved to 3 March.';

function draftResult(overrides: Record<string, unknown> = {}) {
  return {
    draft: {
      to: ['client@example.com'],
      cc: ['partner@example.com'],
      subject: 'Hearing date',
      body: `<p>${BODY_TEXT}</p>`,
      bodyFormat: 'HTML',
      regarding: { entityType: 'sprk_matter', id: MATTER, name: 'Smith v. Jones' },
      suggestedDocuments: [{ id: DOC_SUGGESTED, name: 'Hearing notice.pdf' }],
      ...overrides,
    },
  };
}

type Answer =
  | { structuredContent?: unknown; isError?: boolean; content?: Array<{ type: string; text?: string }> }
  | Error
  | 'never';
type Calls = Array<{ name: string; args: Record<string, unknown> }>;

const SENT = { structuredContent: { communicationId: 'comm-1' } };
const DOCUMENTS = {
  structuredContent: {
    documents: [
      { id: DOC_SUGGESTED, name: 'Hearing notice.pdf', fileType: 'pdf', sizeBytes: 2048 },
      { id: DOC_OTHER, name: 'Witness list.docx', fileType: 'docx', sizeBytes: 4096 },
    ],
  },
};

/**
 * A host whose callTool answers from per-tool queues (the last answer repeats), after the latency of a real bridge round trip: an answer in the
 * same tick would open the picker while the Attach menu is still closing, and the two fight for focus (which a real host never shows).
 */
const BRIDGE_LATENCY_MS = 15;
function host(
  opening: unknown,
  answers: Partial<Record<string, Answer[]>> = {},
  extra: Partial<McpHostConnection> = {}
) {
  const calls: Calls = [];
  const callTool = jest.fn(async (name: string, args: Record<string, unknown>) => {
    calls.push({ name, args });
    await new Promise(resolve => setTimeout(resolve, BRIDGE_LATENCY_MS));
    const queue = answers[name] ?? [];
    const answer = queue.length > 1 ? queue.shift()! : queue[0];
    if (!answer) return { content: [{ type: 'text', text: 'no answer configured' }], isError: true };
    if (answer === 'never') return new Promise<never>(() => undefined);
    if (answer instanceof Error) throw answer;
    return answer;
  });
  const connection: McpHostConnection = {
    isConnected: true,
    error: null,
    hostContext: { theme: 'light' },
    toolResult: opening,
    callTool,
    openLink: jest.fn(async () => true),
    requestDisplayMode: jest.fn(async () => null),
    ...extra,
  };
  return { connection, calls, callTool };
}

function mount(connection: McpHostConnection, props: React.ComponentProps<typeof App> = {}) {
  const view = render(
    <McpHostContext.Provider value={connection}>
      <App {...props} />
    </McpHostContext.Provider>
  );
  return {
    ...view,
    rerenderWith: (next: McpHostConnection) =>
      view.rerender(
        <McpHostContext.Provider value={next}>
          <App {...props} />
        </McpHostContext.Provider>
      ),
  };
}

const sendButton = () => screen.getByRole('button', { name: 'Send' });
const sendCalls = (calls: Calls) => calls.filter(c => c.name === 'spaarke_send_email');

/**
 * Closes the "Email not sent" dialog and waits until it is gone from the DOM. `hidden: true`: jsdom never finishes a dialog's exit animation, so
 * an earlier dialog's modal trap can still be in the page and mark the new one aria-hidden (which also empties its accessible names); the click is the same.
 */
async function dismissFailure() {
  const dialog = await screen.findByRole('alertdialog', { hidden: true }, { timeout: 3000 });
  // By text, not by role and name: a hidden subtree has no accessible name.
  fireEvent.click(await within(dialog).findByText('OK', undefined, { timeout: 3000 }));
  await waitFor(() => expect(document.querySelector('[role="alertdialog"]')).toBeNull());
}

/**
 * After a failed send the user closes the dialog and is back at the draft, as they left it. Read the draft only then: while the dialog is open its
 * modal trap marks the composer aria-hidden, a moment AFTER the dialog appears, so a role query behind the open dialog passes or fails by timing (#1906).
 */
async function expectDraftKept() {
  await dismissFailure();
  expect(await screen.findByRole('textbox', { name: 'Subject' })).toHaveValue('Hearing date');
}

/**
 * The picker dialog and its rows. `hidden: true`: tabster's modal trap marks a dialog's surroundings aria-hidden, and in jsdom (where an exit
 * animation never finishes) a trap left by an earlier dialog or test can mark a new dialog hidden too, which empties accessible names.
 * Names are therefore read from the text, never from the accessibility tree.
 */
const pickerDialog = () => screen.findByRole('dialog', { name: PICKER_TITLE, hidden: true }, { timeout: 5000 });
const pickerGone = () =>
  waitFor(() => expect(screen.queryByRole('dialog', { name: PICKER_TITLE, hidden: true })).toBeNull());
const pickerRows = (dialog: HTMLElement) =>
  within(dialog)
    .getAllByRole('button', { hidden: true })
    .filter(button => /.(pdf|docx)/.test(button.textContent ?? ''));

async function openLinkDocuments() {
  fireEvent.click(screen.getByRole('button', { name: 'Attach' }));
  fireEvent.click(await screen.findByRole('menuitem', { name: 'Link documents' }));
}

let fetchSpy: jest.Mock;
let xrmReads: jest.Mock;

beforeEach(() => {
  fetchSpy = jest.fn(() => Promise.reject(new Error('the widget must not call fetch')));
  (globalThis as { fetch?: unknown }).fetch = fetchSpy;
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
  jest.useRealTimers();
  jest.restoreAllMocks();
});

describe('the compose widget: v1 controls only', () => {
  it('renders the v1 controls', () => {
    mount(host(draftResult()).connection);
    expect(screen.getByRole('region', { name: 'Recipients' })).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Subject' })).toBeInTheDocument();
    expect(sendButton()).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Attach' })).toBeInTheDocument();
  });

  it('draws none of the controls v1 leaves out', async () => {
    mount(host(draftResult()).connection);
    expect(screen.queryByRole('button', { name: 'Bcc' })).toBeNull();
    expect(screen.queryByRole('textbox', { name: 'Bcc' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'From mailbox' })).toBeNull();
    expect(screen.queryByRole('radio', { name: 'Internal Only' })).toBeNull();
    expect(screen.queryByRole('radio', { name: 'External' })).toBeNull();
    expect(screen.queryByLabelText('Internal Only')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Apply template' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Draft with AI' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Link a record' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Save draft' })).toBeNull();
    // "Add files" lives in the Attach menu: open it, and it offers only the matter's documents.
    fireEvent.click(screen.getByRole('button', { name: 'Attach' }));
    expect(await screen.findByRole('menuitem', { name: 'Link documents' })).toBeInTheDocument();
    expect(screen.queryByRole('menuitem', { name: 'Add files' })).toBeNull();
  });

  it('control: a composer mounted WITHOUT the host switches does draw those controls (so the absences above can fail)', async () => {
    render(
      <FluentProvider theme={webLightTheme}>
        <EmailComposer
          mode="compose"
          mount="inline"
          authenticatedFetch={jest.fn()}
          associations={[{ entityType: 'sprk_matter', entityId: MATTER, entityName: 'Smith v. Jones' }]}
          attachmentSources={[{ kind: 'local' }, { kind: 'related' }]}
          recordLookupCatalog={[{ logicalName: 'sprk_document', displayName: 'Document' }]}
          onLookupRecord={async () => null}
          onDraftWithAi={async () => ({ text: '' })}
        />
      </FluentProvider>
    );
    expect(screen.getByRole('button', { name: 'From mailbox' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Bcc' })).toBeInTheDocument();
    expect(screen.getByRole('radio', { name: 'Internal Only' })).toBeInTheDocument();
    expect(screen.getByLabelText('Remove')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Draft with AI' })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Attach' }));
    expect(await screen.findByRole('menuitem', { name: 'Add files' })).toBeInTheDocument();
  });
});

describe('the compose widget: the draft', () => {
  it('pre-fills To, Cc, subject and body from the draft', async () => {
    const { container } = mount(host(draftResult()).connection);
    const recipients = screen.getByRole('region', { name: 'Recipients' });
    expect(recipients.textContent).toContain('client@example.com');
    expect(recipients.textContent).toContain('partner@example.com');
    expect(screen.getByRole('textbox', { name: 'Subject' })).toHaveValue('Hearing date');
    await waitFor(() => expect(container.textContent).toContain(BODY_TEXT));
  });

  it('shows the regarding matter as a chip that cannot be removed', () => {
    const { container } = mount(host(draftResult()).connection);
    expect(container.textContent).toContain('Smith v. Jones');
    expect(screen.queryByLabelText('Remove')).toBeNull();
    expect(screen.queryByRole('button', { name: /remove|dismiss/i })).toBeNull();
  });

  it('pre-attaches the suggested documents', () => {
    const { container } = mount(host(draftResult()).connection);
    expect(container.textContent).toContain('Attachments (1)');
    fireEvent.click(screen.getByRole('button', { name: 'Attachments (1)' }));
    expect(container.textContent).toContain('Hearing notice.pdf');
  });

  it('shows a suggested attachment with its real size and counts it in the budget (#3556)', () => {
    const { container } = mount(
      host(draftResult({ suggestedDocuments: [{ id: DOC_SUGGESTED, name: 'Brightwater NDA.docx', sizeBytes: 30286 }] }))
        .connection
    );
    fireEvent.click(screen.getByRole('button', { name: 'Attachments (1)' }));
    expect(container.textContent).toContain('Brightwater NDA.docx');
    // 30,286 B is 29.6 KB: the row and the budget line both read it, and the budget line no longer starts from zero.
    expect(container.textContent).toContain('29.6 KB / 35.0 MB');
    expect(container.textContent).not.toContain('0 B / 35.0 MB');
  });

  it('flags suggested attachments that together pass the 35 MB budget (#3556)', () => {
    const { container } = mount(
      host(
        draftResult({
          suggestedDocuments: [
            { id: DOC_SUGGESTED, name: 'Big one.pdf', sizeBytes: 20 * 1024 * 1024 },
            { id: DOC_OTHER, name: 'Big two.pdf', sizeBytes: 20 * 1024 * 1024 },
          ],
        })
      ).connection
    );
    fireEvent.click(screen.getByRole('button', { name: 'Attachments (2)' }));
    expect(container.textContent).toContain('40.0 MB / 35.0 MB');
    expect(container.textContent).toContain('Total attachment size exceeds 35.0 MB.');
  });

  it('opens the composer again on a new draft', async () => {
    const first = host(draftResult());
    const view = mount(first.connection);
    expect(screen.getByRole('textbox', { name: 'Subject' })).toHaveValue('Hearing date');
    view.rerenderWith({ ...first.connection, toolResult: draftResult({ subject: 'A different email' }) });
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'Subject' })).toHaveValue('A different email'));
  });
});

describe('the compose widget: Send', () => {
  it('calls spaarke_send_email through the transport with task 011 D4 arguments, then says it was sent', async () => {
    const { connection, calls } = host(draftResult(), { spaarke_send_email: [SENT] });
    mount(connection);
    await waitFor(() => expect(sendButton()).toBeEnabled());
    fireEvent.click(sendButton());

    expect(await screen.findByText(SENT_TITLE)).toBeInTheDocument();
    expect(screen.getByText(SENT_FILED)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Send' })).toBeNull(); // no second Send of the same email

    const sends = sendCalls(calls);
    expect(sends).toHaveLength(1);
    const args = sends[0].args;
    expect(args).toMatchObject({
      to: ['client@example.com'],
      cc: ['partner@example.com'],
      subject: 'Hearing date',
      regardingEntityType: 'sprk_matter',
      regardingId: MATTER,
      attachmentDocumentIds: [DOC_SUGGESTED],
    });
    expect(String(args.body)).toContain(BODY_TEXT);
    expect(String(args.bodyFormat).toLowerCase()).toBe('html');
    expect(typeof args.idempotencyKey).toBe('string');
    expect((args.idempotencyKey as string).length).toBeGreaterThan(8);
    // Nothing the send tool has no field for goes with it.
    expect(Object.keys(args).sort()).toEqual(
      [
        'attachmentDocumentIds',
        'body',
        'bodyFormat',
        'cc',
        'idempotencyKey',
        'regardingEntityType',
        'regardingId',
        'subject',
        'to',
      ].sort()
    );
  });

  it('does not say "sent" when the send was accepted but not confirmed, and keeps the draft', async () => {
    const { connection } = host(draftResult(), { spaarke_send_email: [{ structuredContent: {} }] });
    mount(connection);
    await waitFor(() => expect(sendButton()).toBeEnabled());
    fireEvent.click(sendButton());
    const dialog = await screen.findByRole('alertdialog');
    expect(dialog.textContent).toContain('Email may have been sent');
    expect(dialog.textContent).toContain('Sent Items');
    expect(screen.queryByText(SENT_TITLE)).toBeNull();
    await expectDraftKept();
  });

  it('says the email was sent but not fully filed when the server could not save its copy', async () => {
    const { connection } = host(draftResult(), {
      spaarke_send_email: [{ structuredContent: { communicationId: 'comm-1', filingIncomplete: true } }],
    });
    mount(connection);
    await waitFor(() => expect(sendButton()).toBeEnabled());
    fireEvent.click(sendButton());

    expect(await screen.findByText(SENT_TITLE)).toBeInTheDocument();
    expect(screen.getByText(SENT_NOT_FILED)).toBeInTheDocument();
    expect(screen.queryByText(SENT_FILED)).toBeNull();
    expect(screen.queryByRole('button', { name: 'Send' })).toBeNull();
  });

  it('shows a refusal with its support reference and keeps the draft (a refusal is not a send)', async () => {
    const refusal = {
      isError: true,
      structuredContent: {
        reasonCode: 'sdap.communication.sender_disabled',
        message: 'The shared mailbox is disabled.',
        status: 403,
        correlationId: 'corr-123',
      },
    };
    const { connection, calls } = host(draftResult(), { spaarke_send_email: [refusal] });
    mount(connection);
    await waitFor(() => expect(sendButton()).toBeEnabled());
    fireEvent.click(sendButton());

    const dialog = await screen.findByRole('alertdialog');
    expect(dialog.textContent).toContain('Email not sent');
    expect(dialog.textContent).toContain('corr-123');
    expect(screen.queryByText(SENT_TITLE)).toBeNull();
    expect(sendCalls(calls)).toHaveLength(1);
    await expectDraftKept();
  });

  it('adds a document chosen in the picker to the send', async () => {
    const { connection, calls } = host(draftResult(), {
      spaarke_list_documents: [DOCUMENTS],
      spaarke_send_email: [SENT],
    });
    mount(connection);
    await openLinkDocuments();
    const dialog = await pickerDialog();
    fireEvent.click(pickerRows(dialog).find(row => /Witness list\.docx/.test(row.textContent ?? ''))!);
    await pickerGone();

    await waitFor(() => expect(sendButton()).toBeEnabled());
    fireEvent.click(sendButton());
    await screen.findByText(SENT_TITLE);
    expect([...(sendCalls(calls)[0].args.attachmentDocumentIds as string[])].sort()).toEqual(
      [DOC_SUGGESTED, DOC_OTHER].sort()
    );
  });
});

describe('the compose widget: the document picker', () => {
  it('lists the documents of THE matter (spaarke_list_documents with its id) and nothing else', async () => {
    const { connection, calls } = host(draftResult(), { spaarke_list_documents: [DOCUMENTS] });
    mount(connection);
    await openLinkDocuments();
    const dialog = await pickerDialog();
    expect(pickerRows(dialog)).toHaveLength(2);
    expect(calls.filter(c => c.name === 'spaarke_list_documents')).toEqual([
      { name: 'spaarke_list_documents', args: { regardingEntityType: 'sprk_matter', regardingId: MATTER } },
    ]);
  });

  it('shows the error outcome and its reference when the list is refused', async () => {
    const refused = {
      isError: true,
      structuredContent: {
        reasonCode: 'sdap.documents.forbidden',
        message: 'You cannot read the documents of this matter.',
        status: 403,
        correlationId: 'corr-list-9',
      },
    };
    mount(host(draftResult(), { spaarke_list_documents: [refused] }).connection);
    await openLinkDocuments();
    const dialog = await pickerDialog();
    expect(within(dialog).getByRole('alert', { hidden: true }).textContent).toContain(
      'You cannot read the documents of this matter.'
    );
    expect(dialog.textContent).toContain('Reference: corr-list-9');
    expect(pickerRows(dialog)).toHaveLength(0);
  });

  it('shows an error when the host never answers the list call', async () => {
    mount(host(draftResult(), { spaarke_list_documents: ['never'] }).connection, { callTimeoutMs: 150 });
    await openLinkDocuments();
    const dialog = await pickerDialog();
    expect(within(dialog).getByRole('alert', { hidden: true })).toBeInTheDocument();
    expect(dialog.textContent).toMatch(/did not answer/i);
  });

  it('says so when the matter has no documents, and Cancel closes it', async () => {
    mount(host(draftResult(), { spaarke_list_documents: [{ structuredContent: { documents: [] } }] }).connection);
    await openLinkDocuments();
    const dialog = await pickerDialog();
    expect(dialog.textContent).toContain('no documents');
    fireEvent.click(within(dialog).getByText('Cancel'));
    await pickerGone();
  });
});

describe('the compose widget: a call that gets no answer', () => {
  it('gives up after the timeout and says the email may not have been sent', async () => {
    const { connection, calls } = host(draftResult(), { spaarke_send_email: ['never'] });
    mount(connection, { callTimeoutMs: 150 });
    await waitFor(() => expect(sendButton()).toBeEnabled());
    fireEvent.click(sendButton());

    const dialog = await screen.findByRole('alertdialog', undefined, { timeout: 3000 });
    expect(dialog.textContent).toContain('may not have been sent');
    expect(screen.queryByText(SENT_TITLE)).toBeNull();
    expect(sendCalls(calls)).toHaveLength(1); // never retried by itself
  });

  it('replays the SAME idempotency key when the user presses Send again after the timeout', async () => {
    const { connection, calls } = host(draftResult(), { spaarke_send_email: ['never', SENT] });
    mount(connection, { callTimeoutMs: 150 });
    await waitFor(() => expect(sendButton()).toBeEnabled());
    fireEvent.click(sendButton());
    await dismissFailure();

    await waitFor(() => expect(sendButton()).toBeEnabled());
    fireEvent.click(sendButton());
    expect(await screen.findByText(SENT_TITLE)).toBeInTheDocument();

    const sends = sendCalls(calls);
    expect(sends).toHaveLength(2);
    expect(sends[1].args.idempotencyKey).toBe(sends[0].args.idempotencyKey);
  });

  it('treats a bridge that rejects as an unknown outcome too', async () => {
    const { connection } = host(draftResult(), {
      spaarke_send_email: [new Error('MCP error -32001: Request timed out')],
    });
    mount(connection);
    await waitFor(() => expect(sendButton()).toBeEnabled());
    fireEvent.click(sendButton());
    const dialog = await screen.findByRole('alertdialog');
    expect(dialog.textContent).toContain('may not have been sent');
    expect(dialog.textContent).not.toContain('-32001'); // the bridge text is never shown
  });
});

describe('the compose widget: an email body the server sent back', () => {
  const LINKS = [
    { text: 'the matter', target: 'https://example.test/a' },
    { text: '', target: 'a@example.test' },
  ];

  function bodyRefusal(reasonCode: string, review?: Record<string, unknown>) {
    return {
      isError: true,
      content: [{ type: 'text', text: 'Server text.' }],
      structuredContent: {
        reasonCode,
        message: 'Server text.',
        status: 400,
        correlationId: 'corr-body',
        ...(review ? { review } : {}),
      },
    };
  }

  const REDUCED = bodyRefusal('mcp.email_body_reduced', { reducedBody: '<p>Dear all, only this text</p>', links: [] });

  async function pressSend() {
    await waitFor(() => expect(sendButton()).toBeEnabled());
    fireEvent.click(sendButton());
  }

  async function dialogText() {
    return (await screen.findByRole('alertdialog', { hidden: true }, { timeout: 3000 })).textContent ?? '';
  }

  it('puts the reduced body in the editor, says so in one sentence, and sends only when the person presses Send', async () => {
    const { connection, calls } = host(draftResult(), { spaarke_send_email: [REDUCED, SENT] });
    const { container } = mount(connection);
    await pressSend();

    const text = await dialogText();
    expect(text).toContain(EMAIL_BODY_TEXT.reducedTitle);
    expect(text).toContain(EMAIL_BODY_TEXT.reduced);
    expect(text).not.toContain(EMAIL_BODY_TEXT.linksToo);
    expect(text).not.toContain('Server text.');
    await waitFor(() => expect(container.textContent).toContain('Dear all, only this text'));
    expect(container.textContent).not.toContain(BODY_TEXT);

    await dismissFailure();
    await new Promise(resolve => setTimeout(resolve, 200));
    expect(sendCalls(calls)).toHaveLength(1); // closing the message sends nothing
    expect(screen.queryByText(SENT_TITLE)).toBeNull();

    await pressSend();
    await screen.findByText(SENT_TITLE);
    const sends = sendCalls(calls);
    expect(sends).toHaveLength(2);
    expect(String(sends[1].args.body)).toContain('Dear all, only this text');
    expect(String(sends[1].args.body)).not.toContain(BODY_TEXT);
    expect(sends[1].args.idempotencyKey).not.toBe(sends[0].args.idempotencyKey); // another body, another email
    expect(sends[1].args).not.toHaveProperty('acknowledgedLinks');
  });

  it('keeps the key for the reduced body when an earlier attempt may have gone out', async () => {
    const { connection, calls } = host(draftResult(), { spaarke_send_email: ['never', REDUCED, SENT] });
    mount(connection, { callTimeoutMs: 150 });
    for (let attempt = 0; attempt < 2; attempt += 1) {
      await pressSend();
      await dismissFailure();
    }
    await pressSend();
    await screen.findByText(SENT_TITLE);
    expect(new Set(sendCalls(calls).map(c => c.args.idempotencyKey)).size).toBe(1);
  });

  it('shows where each link goes, and the next Send says which links were shown', async () => {
    const { connection, calls } = host(draftResult(), {
      spaarke_send_email: [bodyRefusal('mcp.email_links_not_acknowledged', { links: LINKS }), SENT],
    });
    const { container } = mount(connection);
    await pressSend();

    const text = await dialogText();
    expect(text).toContain(EMAIL_BODY_TEXT.linksTitle);
    expect(text).toContain(EMAIL_BODY_TEXT.links);
    for (const part of ['the matter', 'https://example.test/a', EMAIL_BODY_TEXT.linkWithoutWords, 'a@example.test'])
      expect(text).toContain(part);
    const dialog = screen.getByRole('alertdialog', { hidden: true });
    expect(dialog.querySelector('a')).toBeNull(); // the addresses are text, not links to open
    expect(container.textContent).toContain(BODY_TEXT); // nothing was left out, so the body stays

    await dismissFailure();
    expect(sendCalls(calls)).toHaveLength(1);
    await pressSend();
    await screen.findByText(SENT_TITLE);
    const sends = sendCalls(calls);
    expect(sends[0].args).not.toHaveProperty('acknowledgedLinks');
    expect(sends[1].args.acknowledgedLinks).toEqual(LINKS);
    expect(sends[1].args.idempotencyKey).toBe(sends[0].args.idempotencyKey);
  });

  it('shows the links that remain together with the reduced body, so one look is enough', async () => {
    const { connection, calls } = host(draftResult(), {
      spaarke_send_email: [
        bodyRefusal('mcp.email_body_reduced', { reducedBody: '<p>Only this text</p>', links: LINKS }),
        SENT,
      ],
    });
    mount(connection);
    await pressSend();
    const text = await dialogText();
    expect(text).toContain(`${EMAIL_BODY_TEXT.reduced} ${EMAIL_BODY_TEXT.linksToo}`);
    expect(text).toContain('https://example.test/a');
    await dismissFailure();
    await pressSend();
    await screen.findByText(SENT_TITLE);
    expect(sendCalls(calls)[1].args.acknowledgedLinks).toEqual(LINKS);
  });

  it('keeps what the person changed while the send ran, instead of the reduced body', async () => {
    const { connection } = host(draftResult(), { spaarke_send_email: [REDUCED] });
    mount(connection);
    await pressSend();
    fireEvent.click(screen.getByRole('button', { name: 'Switch to plain text' }));
    const text = await dialogText();
    expect(text).toContain(EMAIL_BODY_TEXT.notSentTitle);
    expect(text).toContain(EMAIL_BODY_TEXT.ownVersionKept);
    expect(text).not.toContain(EMAIL_BODY_TEXT.reduced); // nothing in the editor was changed
    expect(text).toContain('Reference: corr-body');
    await dismissFailure();
    expect(await screen.findByRole('textbox', { name: 'Message body' })).toHaveValue(BODY_TEXT);
  });

  it('still lists the links when the person changed the email while the send ran: the next Send says they were shown', async () => {
    const { connection, calls } = host(draftResult(), {
      spaarke_send_email: [
        bodyRefusal('mcp.email_body_reduced', { reducedBody: '<p>Only this text</p>', links: LINKS }),
        SENT,
      ],
    });
    mount(connection);
    await pressSend();
    fireEvent.click(screen.getByRole('button', { name: 'Switch to plain text' }));
    const text = await dialogText();
    expect(text).toContain(`${EMAIL_BODY_TEXT.ownVersionKept} ${EMAIL_BODY_TEXT.linksToo}`);
    for (const { target } of LINKS) expect(text).toContain(target);
    await dismissFailure();
    await pressSend();
    await screen.findByText(SENT_TITLE);
    expect(sendCalls(calls)[1].args.acknowledgedLinks).toEqual(LINKS);
    expect(sendCalls(calls)[1].args.body).toBe(BODY_TEXT);
  });

  it('does not add the lines of a linked document a second time to the reduced body', async () => {
    const url = 'https://example.test/record';
    const withLines = `<p>Text</p><p>Linked documents:</p><ul><li><a href="${url}">Witness list.docx</a></li></ul>`;
    const { connection, calls } = host(draftResult(), {
      spaarke_list_documents: [
        { structuredContent: { documents: [{ id: DOC_OTHER, name: 'Witness list.docx', url }] } },
      ],
      spaarke_send_email: [bodyRefusal('mcp.email_body_reduced', { reducedBody: withLines, links: [] }), SENT],
    });
    mount(connection);
    await openLinkDocuments();
    fireEvent.click(pickerRows(await pickerDialog())[0]);
    await pickerGone();
    // By text and label: in jsdom the closed picker's modal trap can still hide the page, which empties accessible names.
    fireEvent.click(await screen.findByText(/^Attachments \(2\)/));
    fireEvent.click(
      await screen.findByLabelText('Insert a link to the Spaarke record for Witness list.docx in the message body')
    );
    await pressSend();
    await dismissFailure();
    await pressSend();
    await screen.findByText(SENT_TITLE);
    const bodies = sendCalls(calls).map(c => String(c.args.body).split('Linked documents:').length - 1);
    expect(bodies).toEqual([1, 1]);
  });

  it.each([
    ['mcp.email_body_too_large', EMAIL_BODY_TEXT.tooLarge],
    ['mcp.email_body_unreadable', EMAIL_BODY_TEXT.unreadable],
    ['mcp.email_body_too_long', EMAIL_BODY_TEXT.tooLong],
  ])('%s: says what to do, keeps the draft and sends nothing by itself', async (reasonCode, sentence) => {
    const { connection, calls } = host(draftResult(), { spaarke_send_email: [bodyRefusal(reasonCode)] });
    const { container } = mount(connection);
    await pressSend();
    const text = await dialogText();
    expect(text).toContain(EMAIL_BODY_TEXT.notSentTitle);
    expect(text).toContain(`${sentence} ${EMAIL_BODY_TEXT.draftKept}`);
    expect(text).not.toContain('Server text.');
    await expectDraftKept();
    expect(container.textContent).toContain(BODY_TEXT);
    expect(sendCalls(calls)).toHaveLength(1);
  });
});

describe('the compose widget: no network, no Xrm', () => {
  it('makes no fetch call and reads no Xrm through a pick, a refused send, a timed-out send and a sent email', async () => {
    const { connection } = host(draftResult(), {
      spaarke_list_documents: [DOCUMENTS],
      spaarke_send_email: [
        { isError: true, structuredContent: { reasonCode: 'x', message: 'no', status: 422 } },
        'never',
        SENT,
      ],
    });
    mount(connection, { callTimeoutMs: 150 });
    await openLinkDocuments();
    const picker = await pickerDialog();
    fireEvent.click(pickerRows(picker).find(row => /Witness list/.test(row.textContent ?? ''))!);
    await pickerGone();

    for (let attempt = 0; attempt < 2; attempt += 1) {
      await waitFor(() => expect(sendButton()).toBeEnabled());
      fireEvent.click(sendButton());
      await dismissFailure();
    }
    await waitFor(() => expect(sendButton()).toBeEnabled());
    fireEvent.click(sendButton());
    await screen.findByText(SENT_TITLE);

    expect(fetchSpy).not.toHaveBeenCalled();
    expect(xrmReads).not.toHaveBeenCalled();
    expect((window as { Xrm?: unknown }).Xrm).toBeUndefined();
  });
});

describe('the compose widget: states and theme', () => {
  it('waits for the draft, then says none came', () => {
    jest.useFakeTimers();
    mount(host(null).connection, { resultWaitMs: RESULT_WAIT_MS });
    expect(screen.getByText('Opening the email draft')).toBeInTheDocument();
    act(() => {
      jest.advanceTimersByTime(RESULT_WAIT_MS + 1);
    });
    expect(screen.getByRole('alert').textContent).toContain('No email draft arrived');
    expect(screen.queryByRole('button', { name: 'Send' })).toBeNull();
  });

  it('says so when the host connection failed', () => {
    mount(host(null, {}, { isConnected: false, error: new Error('boom') }).connection);
    expect(screen.getByRole('alert').textContent).toContain('host connection failed');
  });

  it('shows the tool failure sentence, never a composer, when compose failed', () => {
    mount(
      host({ reasonCode: 'sdap.matter.not_found', message: 'That matter could not be found.', status: 404 }).connection
    );
    expect(screen.getByRole('alert').textContent).toContain('That matter could not be found.');
    expect(screen.queryByRole('button', { name: 'Send' })).toBeNull();
  });

  it('refuses a draft with no matter (the send tool needs one)', () => {
    mount(host(draftResult({ regarding: undefined })).connection);
    expect(screen.getByRole('alert').textContent).toContain(NO_MATTER_MESSAGE);
    expect(screen.queryByRole('button', { name: 'Send' })).toBeNull();
  });

  it('follows the host theme', () => {
    const light = mount(host(draftResult(), {}, { hostContext: { theme: 'light' } }).connection);
    expect(light.container.querySelector('[data-theme="light"]')).not.toBeNull();
    light.unmount();
    const dark = mount(host(draftResult(), {}, { hostContext: { theme: 'dark' } }).connection);
    expect(dark.container.querySelector('[data-theme="dark"]')).not.toBeNull();
  });

  it('is keyboard operable: Send, Attach and the picker rows are buttons in the tab order', async () => {
    mount(host(draftResult(), { spaarke_list_documents: [DOCUMENTS] }).connection);
    expect(sendButton().tabIndex).toBeGreaterThanOrEqual(0);
    expect(screen.getByRole('button', { name: 'Attach' }).tabIndex).toBeGreaterThanOrEqual(0);
    await openLinkDocuments();
    const dialog = await pickerDialog();
    expect(pickerRows(dialog)).toHaveLength(2);
    for (const button of within(dialog).getAllByRole('button', { hidden: true }))
      expect(button.tabIndex).toBeGreaterThanOrEqual(0);
  });
});

describe('parseComposeResult', () => {
  it('reads a draft and drops what is not a usable string or document', () => {
    const parsed = parseComposeResult(
      draftResult({
        to: ['a@example.com', '', 7, '  '],
        cc: 'not-a-list',
        suggestedDocuments: [
          { id: `{${DOC_SUGGESTED}}`, name: 'One.pdf' },
          { id: DOC_SUGGESTED, name: 'Duplicate.pdf' },
          { id: '', name: 'No id.pdf' },
          { id: DOC_OTHER },
          'junk',
        ],
      })
    );
    expect(parsed).toMatchObject({
      status: 'draft',
      draft: {
        to: ['a@example.com'],
        cc: [],
        regarding: { id: MATTER, name: 'Smith v. Jones' },
        suggestedDocuments: [{ id: DOC_SUGGESTED, name: 'One.pdf' }],
      },
    });
  });

  it('keeps a suggested document size that is a non-negative number and treats any other as unknown (#3556)', () => {
    const parsed = parseComposeResult(
      draftResult({
        suggestedDocuments: [
          { id: DOC_SUGGESTED, name: 'Sized.pdf', sizeBytes: 30286 },
          { id: DOC_OTHER, name: 'Zero.pdf', sizeBytes: 0 },
          { id: 'c3333333-3333-4333-8333-333333333333', name: 'Negative.pdf', sizeBytes: -5 },
          { id: 'd4444444-4444-4444-8444-444444444444', name: 'Text.pdf', sizeBytes: '12' },
          { id: 'e5555555-5555-4555-8555-555555555555', name: 'Infinite.pdf', sizeBytes: Infinity },
          { id: 'f6666666-6666-4666-8666-666666666666', name: 'Null.pdf', sizeBytes: null },
          { id: '07777777-7777-4777-8777-777777777777', name: 'Absent.pdf' },
        ],
      })
    );
    expect(parsed.status).toBe('draft');
    const docs = parsed.status === 'draft' ? parsed.draft.suggestedDocuments : [];
    expect(docs.map(d => [d.name, d.sizeBytes])).toEqual([
      ['Sized.pdf', 30286],
      ['Zero.pdf', 0],
      ['Negative.pdf', undefined],
      ['Text.pdf', undefined],
      ['Infinite.pdf', undefined],
      ['Null.pdf', undefined],
      ['Absent.pdf', undefined],
    ]);
  });

  it('refuses a result that is no draft, and a draft for something other than a matter', () => {
    expect(parseComposeResult(undefined)).toEqual({ status: 'invalid', message: NO_DRAFT_MESSAGE });
    expect(parseComposeResult({})).toEqual({ status: 'invalid', message: NO_DRAFT_MESSAGE });
    expect(parseComposeResult(draftResult({ regarding: { entityType: 'sprk_project', id: MATTER } }))).toEqual({
      status: 'invalid',
      message: NO_MATTER_MESSAGE,
    });
  });

  it('reads a tool failure as its sentence', () => {
    expect(parseComposeResult({ reasonCode: 'x', message: 'Nope.', status: 403 })).toEqual({
      status: 'failed',
      message: 'Nope.',
    });
  });
});
