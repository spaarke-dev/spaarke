/**
 * EmailView — the Word pane's Email tab (task 096, owner UAT round 4 items 6-8).
 *
 * Renders the REAL shared compose engine (`EmailComposer`, `@spaarke/ui-components`, through its pane wrapper
 * `SendEmailPane`), resolved through the package's exact alias — never a local copy — and drives a real send through it. The only double is the
 * network (`global.fetch`); the request the engine actually sends to `POST /api/communications/send` is
 * asserted field by field.
 *
 * Pins: the form is the shared engine (To/Cc, Subject, Attachments, Related to, body, Send) pre-filled from the
 * document and its record; Send posts `sendMode: "user"`, the document as `attachmentDocumentIds`, the record as
 * `associations`, `archiveToSpe: false`, with the pane's bearer token; success shows "Email sent" + "Open in
 * Spaarke" for the communication and resets the form; a refused send (403/400/500) shows the server's reason and
 * nothing is reported as sent; a 2xx without a record id says "sent, but not recorded"; a document not yet in
 * Spaarke offers "Save to Spaarke first" and no Send at all.
 */
import { render, screen, fireEvent, waitFor, within, act } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { EmailView, type EmailViewProps } from '../EmailView';
import { openRecord } from '../../../services/openRecordLauncher';

jest.mock('../../../services/openRecordLauncher', () => {
  const actual = jest.requireActual('../../../services/openRecordLauncher');
  return { ...actual, openRecord: jest.fn(() => ({ opened: true })) };
});

// jsdom gaps the shared rich-text editor (lexical) touches — same polyfills the shared library's own jest setup
// installs (`Spaarke.UI.Components/jest.setup.js`).
beforeAll(() => {
  if (!window.matchMedia) {
    Object.defineProperty(window, 'matchMedia', {
      writable: true,
      value: (query: string) => ({
        matches: false,
        media: query,
        onchange: null,
        addListener: () => undefined,
        removeListener: () => undefined,
        addEventListener: () => undefined,
        removeEventListener: () => undefined,
        dispatchEvent: () => false,
      }),
    });
  }
  if (!Element.prototype.scrollIntoView) {
    Element.prototype.scrollIntoView = () => undefined;
  }
  const rangeProto = Range.prototype as unknown as Record<string, unknown>;
  if (typeof rangeProto['getBoundingClientRect'] !== 'function') {
    rangeProto['getBoundingClientRect'] = () => ({
      x: 0,
      y: 0,
      top: 0,
      left: 0,
      right: 0,
      bottom: 0,
      width: 0,
      height: 0,
    });
  }
  if (typeof rangeProto['getClientRects'] !== 'function') {
    rangeProto['getClientRects'] = () => [];
  }
});

const DOC = '11111111-1111-1111-1111-111111111111';
const REC = '22222222-2222-2222-2222-222222222222';
const COMM = '33333333-3333-3333-3333-333333333333';
const ORG = 'https://contoso.crm.dynamics.com';
const BFF = 'https://bff.contoso.test';

function fakeResponse(status: number, body: unknown): Response {
  const text = JSON.stringify(body);
  const make = (): Response =>
    ({
      ok: status >= 200 && status < 300,
      status,
      headers: { get: (h: string) => (h.toLowerCase() === 'content-type' ? 'application/problem+json' : null) },
      json: async () => JSON.parse(text),
      text: async () => text,
      clone: () => make(),
    }) as unknown as Response;
  return make();
}

/** A non-JSON failure body as the pane fetch RETURNS it (e.g. an App Service 502 HTML page, or an empty 500). */
function textResponse(status: number, text: string, contentType: string | null): Response {
  const make = (): Response =>
    ({
      ok: false,
      status,
      headers: { get: (h: string) => (h.toLowerCase() === 'content-type' ? contentType : null) },
      json: async () => JSON.parse(text),
      text: async () => text,
      clone: () => make(),
    }) as unknown as Response;
  return make();
}

let fetchMock: jest.Mock;

beforeEach(() => {
  fetchMock = jest.fn();
  (global as unknown as { fetch: unknown }).fetch = fetchMock;
  (openRecord as jest.Mock).mockClear();
});

function renderView(overrides: Partial<EmailViewProps> = {}) {
  const props: EmailViewProps = {
    document: { documentId: DOC, documentName: 'Master Agreement', fileName: 'Master Agreement.docx' },
    relatedRecord: { entityType: 'sprk_matter', id: REC, typeLabel: 'Matter', displayName: 'Smith v. Jones' },
    orgUrl: ORG,
    bffBaseUrl: BFF,
    fromMailbox: 'ralph@contoso.test',
    getAccessToken: async () => 'pane-token',
    onSearchContacts: async () => [],
    canOpenRecord: true,
    onGoToSave: jest.fn(),
    ...overrides,
  };
  const utils = render(
    <FluentProvider theme={webLightTheme}>
      <EmailView {...props} />
    </FluentProvider>
  );
  return { ...utils, props };
}

/** Type an address into the engine's To field and commit it (Enter), as a user would. */
function addToRecipient(address: string) {
  const to = screen.getByRole('group', { name: 'To' });
  const input = within(to).getByRole('textbox');
  fireEvent.change(input, { target: { value: address } });
  fireEvent.keyDown(input, { key: 'Enter' });
}

async function clickSend() {
  const from = screen.getByRole('group', { name: 'From' });
  await act(async () => {
    fireEvent.click(within(from).getByRole('button', { name: /send/i }));
  });
}

describe('EmailView renders the SHARED compose engine', () => {
  it('resolves the wrapper to the shared library source — not a local copy', () => {
    expect(require.resolve('@spaarke/ui-components/send-email-pane').replace(/\\/g, '/')).toMatch(
      /\/shared\/Spaarke\.UI\.Components\/src\/components\/EmailComposer\/wrappers\/SendEmailPane\.tsx$/
    );
  });

  it('shows the engine’s composer: From (my mailbox), To, Cc, Subject, Attachments (1), Related to (1), body', async () => {
    renderView();

    expect(await screen.findByRole('region', { name: 'Email composer' })).toBeInTheDocument();
    const from = screen.getByRole('group', { name: 'From' });
    expect(within(from).getByText('ralph@contoso.test')).toBeInTheDocument();
    expect(screen.getByRole('group', { name: 'To' })).toBeInTheDocument();
    expect(screen.getByRole('group', { name: 'Cc' })).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Subject' })).toHaveValue('Master Agreement');
    expect(screen.getByText('Attachments (1)')).toBeInTheDocument();
    expect(screen.getByText('Related to (1)')).toBeInTheDocument();
    // The related record chip (engine's AssociationChips) and the body's record link both name the matter.
    expect(screen.getAllByText(/Smith v\. Jones/).length).toBeGreaterThan(0);
    expect(screen.getByText('Attached: Master Agreement.docx')).toBeInTheDocument();
  });
});

describe('Send', () => {
  it('posts the exact request to POST /api/communications/send as the user, with the document and the record', async () => {
    fetchMock.mockResolvedValue(fakeResponse(200, { communicationId: COMM }));
    renderView();
    await screen.findByRole('region', { name: 'Email composer' });

    addToRecipient('jane@acme.test');
    await clickSend();

    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(1));
    const [url, init] = fetchMock.mock.calls[0] as [string, RequestInit & { headers: Record<string, string> }];
    expect(url).toBe(`${BFF}/api/communications/send`);
    expect(init.method).toBe('POST');
    expect(init.headers.Authorization).toBe('Bearer pane-token');

    const body = JSON.parse(String(init.body));
    expect(body).toMatchObject({
      to: ['jane@acme.test'],
      subject: 'Master Agreement',
      bodyFormat: 'HTML',
      communicationType: 'Email',
      sendMode: 'User',
      archiveToSpe: false,
      attachmentDocumentIds: [DOC],
      associations: [
        {
          entityType: 'sprk_matter',
          entityId: REC,
          entityName: 'Smith v. Jones',
          entityUrl: `${ORG}/main.aspx?etn=sprk_matter&id=${REC}&pagetype=entityrecord`,
        },
      ],
    });
    expect(body.body).toContain('Please see the attached document.');
    expect(body.body).toContain(`etn=sprk_matter`);
    expect(body.body).not.toMatch(/sharepoint|share-link/i);
    // Nothing secret travels in the payload.
    expect(String(init.body)).not.toContain('pane-token');
  });

  it('success → "Email sent" with "Open in Spaarke" for the communication, and the form resets', async () => {
    fetchMock.mockResolvedValue(fakeResponse(200, { communicationId: COMM }));
    renderView();
    await screen.findByRole('region', { name: 'Email composer' });

    addToRecipient('jane@acme.test');
    expect(within(screen.getByRole('group', { name: 'To' })).getByText(/jane@acme\.test/)).toBeInTheDocument();
    await clickSend();

    expect(await screen.findByText('Email sent')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /open in spaarke/i }));
    expect(openRecord).toHaveBeenCalledWith({ orgUrl: ORG, entityType: 'sprk_communication', recordId: COMM });

    // Reset: the engine is remounted with its pre-fill — the typed recipient is gone, the subject is back.
    await waitFor(() =>
      expect(within(screen.getByRole('group', { name: 'To' })).queryByText(/jane@acme\.test/)).not.toBeInTheDocument()
    );
    expect(screen.getByRole('textbox', { name: 'Subject' })).toHaveValue('Master Agreement');
  });

  it('no "Open in Spaarke" when the host cannot open a browser window (NFR-10)', async () => {
    fetchMock.mockResolvedValue(fakeResponse(200, { communicationId: COMM }));
    renderView({ canOpenRecord: false });
    await screen.findByRole('region', { name: 'Email composer' });

    addToRecipient('jane@acme.test');
    await clickSend();

    expect(await screen.findByText('Email sent')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /open in spaarke/i })).not.toBeInTheDocument();
  });

  it.each([
    [403, 'You do not have access to this document.'],
    [400, 'At least one recipient is required.'],
    [500, 'Unexpected error (OBO): consent required'],
  ])('a refused send (%i) shows the server’s reason and nothing is reported as sent', async (status, detail) => {
    fetchMock.mockResolvedValue(fakeResponse(status, { title: 'Refused', detail, status }));
    renderView();
    await screen.findByRole('region', { name: 'Email composer' });

    addToRecipient('jane@acme.test');
    await clickSend();

    // The server's reason, inside the shared failure wording (`describeSendFailure`).
    expect(
      await screen.findByText(content => content.startsWith('Email not sent:') && content.includes(detail))
    ).toBeInTheDocument();
    expect(screen.queryByText('Email sent')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /open in spaarke/i })).not.toBeInTheDocument();
    // The form is kept so the user can fix and retry.
    expect(within(screen.getByRole('group', { name: 'To' })).getByText(/jane@acme\.test/)).toBeInTheDocument();
  });

  it.each([
    [
      'a returned 502 HTML error page',
      502,
      '<!DOCTYPE html><html><body><h1>502 - Web server received an invalid response</h1></body></html>',
      'text/html',
    ],
    ['a bare 500 with no body', 500, '', null],
  ])('%s → the shared wording, never the raw body or "HTTP n"', async (_label, status, text, contentType) => {
    fetchMock.mockResolvedValue(textResponse(status, text, contentType));
    renderView();
    await screen.findByRole('region', { name: 'Email composer' });

    addToRecipient('jane@acme.test');
    await clickSend();

    const message = await screen.findByText(content => content.startsWith('Email not sent:'));
    expect(message.textContent).toContain("The email service couldn't send this right now. Try again shortly.");
    expect(message.textContent).not.toMatch(/<|DOCTYPE|HTTP \d{3}/);
    expect(screen.queryByText('Email sent')).not.toBeInTheDocument();
  });

  it('a 2xx without a record id → "Email sent, but not recorded" (never silent, never "Email sent")', async () => {
    fetchMock.mockResolvedValue(fakeResponse(200, { communicationId: null }));
    renderView();
    await screen.findByRole('region', { name: 'Email composer' });

    addToRecipient('jane@acme.test');
    await clickSend();

    expect(await screen.findByText('Email sent, but not recorded')).toBeInTheDocument();
    expect(screen.queryByText('Email sent')).not.toBeInTheDocument();
  });

  it('no response at all → "may not have been sent — check Sent Items" (never "sent", never a flat "not sent")', async () => {
    fetchMock.mockRejectedValue(new TypeError('Failed to fetch'));
    renderView();
    await screen.findByRole('region', { name: 'Email composer' });

    addToRecipient('jane@acme.test');
    await clickSend();

    expect(
      await screen.findByText(/Email may not have been sent — no response from Spaarke \(Failed to fetch\)/)
    ).toBeInTheDocument();
    expect(screen.queryByText('Email sent')).not.toBeInTheDocument();
  });
});

describe('a document not yet in Spaarke', () => {
  it('explains, offers "Save to Spaarke first", and offers no Send at all', () => {
    const { props } = renderView({ document: null });

    expect(screen.getByText('This document is not in Spaarke yet.', { exact: false })).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Email composer' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^send/i })).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Save to Spaarke first' }));
    expect(props.onGoToSave).toHaveBeenCalledTimes(1);
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it('while the pane is still checking, shows progress instead of either state', () => {
    renderView({ document: null, identityStatus: 'checking' });

    expect(screen.getByText(/checking whether this document is in spaarke/i)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Save to Spaarke first' })).not.toBeInTheDocument();
  });

  it('a FAILED check never claims the document is new — it points to the Save tab, with no Send', () => {
    const { props } = renderView({ document: null, identityStatus: 'unconfirmed' });

    expect(screen.getByText('Could not confirm this document')).toBeInTheDocument();
    expect(screen.queryByText(/not in Spaarke yet/i)).not.toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Email composer' })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Go to Save' }));
    expect(props.onGoToSave).toHaveBeenCalledTimes(1);
  });
});

// Ontology task 189 (#3806, D-220): the template picker and the AI sparkle, over the SAME BFF routes every host uses,
// through the pane's own fetch (bearer token) — and a failure in any of them never raises the send banner.
describe('templates and AI draft', () => {
  const TEMPLATES_URL = `${BFF}/api/communications/templates`;

  /** Answers by URL; the send route answers a recorded send. */
  function routeFetch(routes: Record<string, () => Promise<Response>>) {
    fetchMock.mockImplementation((url: string) => {
      const route = Object.keys(routes).find(r => url === `${BFF}${r}`);
      if (route) return routes[route]!();
      if (url === `${BFF}/api/communications/send`)
        return Promise.resolve(fakeResponse(200, { communicationId: COMM }));
      return Promise.reject(new Error(`unexpected ${url}`));
    });
  }

  async function openTemplates() {
    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: 'Apply template' }));
    });
  }

  /** The pane's send-outcome banners ("not sent" / "may not have been sent"): none may appear. */
  function expectNoSendBanner() {
    expect(screen.queryByText(/Email not sent/)).not.toBeInTheDocument();
    expect(screen.queryByText(/Email may not have been sent/)).not.toBeInTheDocument();
    expect(screen.queryByText('Email sent')).not.toBeInTheDocument();
  }

  it('shows the template picker and the AI sparkle', async () => {
    renderView();
    await screen.findByRole('region', { name: 'Email composer' });

    expect(screen.getByRole('button', { name: 'Apply template' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Draft with AI' })).toBeInTheDocument();
  });

  it('lists templates from GET {bffBaseUrl}/api/communications/templates with the pane’s token', async () => {
    routeFetch({
      '/api/communications/templates': async () =>
        fakeResponse(200, { templates: [{ id: 't-1', name: 'Engagement letter' }], truncated: false }),
    });
    renderView();
    await screen.findByRole('region', { name: 'Email composer' });

    await openTemplates();

    expect(await screen.findByRole('menuitem', { name: 'Engagement letter' })).toBeInTheDocument();
    const [url, init] = fetchMock.mock.calls[0] as [string, RequestInit & { headers: Record<string, string> }];
    expect(url).toBe(TEMPLATES_URL);
    expect(init.method).toBe('GET');
    expect(init.headers.Authorization).toBe('Bearer pane-token');
  });

  it('a guest without template access (403) sees no templates and no error — and Send still works', async () => {
    routeFetch({
      '/api/communications/templates': async () =>
        fakeResponse(403, { title: 'Forbidden', extensions: { code: 'TEMPLATE_LIST_FORBIDDEN' } }),
    });
    renderView();
    await screen.findByRole('region', { name: 'Email composer' });

    await openTemplates();

    expect(await screen.findByRole('menuitem', { name: 'No templates available' })).toBeInTheDocument();
    expect(screen.queryByText('Could not load templates.')).not.toBeInTheDocument();
    expectNoSendBanner();

    fireEvent.keyDown(document.activeElement ?? document.body, { key: 'Escape' });
    addToRecipient('jane@acme.test');
    await clickSend();
    expect(await screen.findByText('Email sent')).toBeInTheDocument();
  });

  it('a caller-lookup outage (503 TEMPLATE_LIST_UNAVAILABLE) says it could not load — it is not "no templates"', async () => {
    routeFetch({
      '/api/communications/templates': async () =>
        fakeResponse(503, { title: 'Service Unavailable', extensions: { code: 'TEMPLATE_LIST_UNAVAILABLE' } }),
    });
    renderView();
    await screen.findByRole('region', { name: 'Email composer' });

    await openTemplates();

    expect(await screen.findByRole('menuitem', { name: 'Could not load templates.' })).toBeInTheDocument();
    expect(screen.queryByText('No templates available')).not.toBeInTheDocument();
    expectNoSendBanner();
  });

  it('a template list that gets no response raises no send banner (the picker says it could not load)', async () => {
    routeFetch({ '/api/communications/templates': () => Promise.reject(new TypeError('Failed to fetch')) });
    renderView();
    await screen.findByRole('region', { name: 'Email composer' });

    await openTemplates();

    expect(await screen.findByRole('menuitem', { name: 'Could not load templates.' })).toBeInTheDocument();
    expectNoSendBanner();
  });

  it('a template render that gets no response raises no send banner', async () => {
    routeFetch({
      '/api/communications/templates': async () =>
        fakeResponse(200, { templates: [{ id: 't-1', name: 'Engagement letter' }], truncated: false }),
      '/api/communications/template/render': () => Promise.reject(new TypeError('Failed to fetch')),
    });
    renderView();
    await screen.findByRole('region', { name: 'Email composer' });
    await openTemplates();

    await act(async () => {
      fireEvent.click(await screen.findByRole('menuitem', { name: 'Engagement letter' }));
    });
    // The body is pre-filled, so applying asks first; confirm it.
    const confirm = await screen.findByRole('alertdialog', { hidden: true });
    await act(async () => {
      fireEvent.click(within(confirm).getByRole('button', { name: 'Apply', hidden: true }));
    });

    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(`${BFF}/api/communications/template/render`, expect.anything())
    );
    // Let the rejected render settle before asserting nothing was raised.
    await act(async () => {
      await Promise.resolve();
    });
    expectNoSendBanner();
    expect(screen.getByRole('textbox', { name: 'Subject' })).toHaveValue('Master Agreement');
    // The failure is still visible to the user, outside the (closed) menu: a bar, not a send banner (PR #3827 review).
    expect(await screen.findByText('Could not apply the template.')).toBeInTheDocument();
  });

  // word-add-in-r1 (PR #3827): the template's merge fields come from the record the document is filed to. The pane
  // makes that record the first association, and the render names it as regarding. Without a record, it names none.
  it.each([
    ['a filed record → the render names it as regarding', true],
    ['no filed record → the render names no regarding', false],
  ])('%s', async (_label, filed) => {
    let renderBody: Record<string, unknown> | undefined;
    routeFetch({
      '/api/communications/templates': async () =>
        fakeResponse(200, { templates: [{ id: 't-1', name: 'Engagement letter' }], truncated: false }),
    });
    const listAndSend = fetchMock.getMockImplementation()!;
    fetchMock.mockImplementation((url: string, init?: RequestInit) => {
      if (url === `${BFF}/api/communications/template/render`) {
        renderBody = JSON.parse(String(init?.body));
        return Promise.resolve(fakeResponse(200, { subject: 'Engagement', body: '<p>Hi</p>', isHtml: true }));
      }
      return listAndSend(url, init);
    });
    renderView(filed ? {} : { relatedRecord: null });
    await screen.findByRole('region', { name: 'Email composer' });
    await openTemplates();

    await act(async () => {
      fireEvent.click(await screen.findByRole('menuitem', { name: 'Engagement letter' }));
    });
    const confirm = screen.queryByRole('alertdialog', { hidden: true });
    if (confirm) {
      await act(async () => {
        fireEvent.click(within(confirm).getByRole('button', { name: 'Apply', hidden: true }));
      });
    }

    await waitFor(() => expect(renderBody).toBeDefined());
    expect(renderBody!['templateId']).toBe('t-1');
    if (filed) {
      expect(renderBody).toMatchObject({ regardingEntityType: 'sprk_matter', regardingRecordId: REC });
    } else {
      expect(renderBody!['regardingEntityType']).toBeUndefined();
      expect(renderBody!['regardingRecordId']).toBeUndefined();
    }
  });

  it('an AI draft that gets no response raises no send banner', async () => {
    routeFetch({ '/api/communications/draft': () => Promise.reject(new TypeError('Failed to fetch')) });
    renderView();
    await screen.findByRole('region', { name: 'Email composer' });

    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: 'Draft with AI' }));
    });
    fireEvent.change(await screen.findByRole('textbox', { name: 'AI prompt' }), {
      target: { value: 'Make it shorter' },
    });
    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: 'Generate' }));
    });

    // The composer reports the failure where it happened; the pane raises nothing.
    expect(await screen.findByText('AI drafting is unavailable right now.')).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(`${BFF}/api/communications/draft`, expect.anything());
    expectNoSendBanner();
  });
});

describe('recipient search', () => {
  it('searches the add-in’s contacts and shows each contact’s email', async () => {
    const onSearchContacts = jest.fn(async () => [
      { id: 'c1', name: 'Jane Cooper', email: 'jane.cooper@acme.test' },
      { id: 'c2', name: 'Jane Cooper', email: 'jane.cooper@beta.test' },
    ]);
    renderView({ onSearchContacts });
    await screen.findByRole('region', { name: 'Email composer' });

    const input = within(screen.getByRole('group', { name: 'To' })).getByRole('textbox');
    fireEvent.change(input, { target: { value: 'Jane' } });

    expect(await screen.findByText(/jane\.cooper@acme\.test/, {}, { timeout: 3000 })).toBeInTheDocument();
    expect(screen.getByText(/jane\.cooper@beta\.test/)).toBeInTheDocument();
    expect(onSearchContacts).toHaveBeenCalledWith('Jane');
  });
});
