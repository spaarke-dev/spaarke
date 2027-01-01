/**
 * createBffEmailComposeHandlers.test.ts — ontology task 189 (#3806, D-220).
 *
 * The Xrm-free template list, template render and AI draft over the BFF, through the host's injected
 * `authenticatedFetch` (ADR-028: no token in the shared code). Pins: the list hits
 * `GET {bff}/api/communications/templates` and maps `{ templates, truncated }`; a 403 (unresolved caller or a guest
 * without template access) is an EMPTY list, never an error; any other failure rejects; render and draft send the
 * exact requests the Xrm hosts always sent.
 */
import { createBffEmailComposeHandlers } from '../createBffEmailComposeHandlers';

const BFF = 'https://bff.example.test';

function jsonResponse(status: number, body: unknown): Response {
  return {
    ok: status >= 200 && status < 300,
    status,
    json: async () => body,
  } as unknown as Response;
}

function setup(response: Response) {
  const authenticatedFetch = jest.fn().mockResolvedValue(response);
  const handlers = createBffEmailComposeHandlers({ authenticatedFetch, bffBaseUrl: `${BFF}/` });
  return { authenticatedFetch, handlers };
}

describe('createBffEmailComposeHandlers — template list', () => {
  it('GETs {bff}/api/communications/templates (trailing slash trimmed) and maps the list', async () => {
    const { authenticatedFetch, handlers } = setup(
      jsonResponse(200, {
        templates: [
          { id: 't-1', name: 'Engagement letter' },
          { id: 't-2', name: 'Status update' },
        ],
        truncated: false,
      })
    );

    const list = await handlers.onListEmailTemplates();

    expect(authenticatedFetch).toHaveBeenCalledTimes(1);
    expect(authenticatedFetch).toHaveBeenCalledWith(`${BFF}/api/communications/templates`, { method: 'GET' });
    expect(list).toEqual({
      templates: [
        { id: 't-1', name: 'Engagement letter' },
        { id: 't-2', name: 'Status update' },
      ],
      truncated: false,
    });
  });

  it('carries truncated: true through, so the composer can say the list is not complete', async () => {
    const { handlers } = setup(jsonResponse(200, { templates: [{ id: 't-1', name: 'A' }], truncated: true }));

    await expect(handlers.onListEmailTemplates()).resolves.toEqual({
      templates: [{ id: 't-1', name: 'A' }],
      truncated: true,
    });
  });

  it('a blank name is "(untitled)" and a row without an id is dropped', async () => {
    const { handlers } = setup(
      jsonResponse(200, { templates: [{ id: 't-1', name: '  ' }, { name: 'No id' }, { id: 't-3' }], truncated: false })
    );

    const list = await handlers.onListEmailTemplates();

    expect(list.templates).toEqual([
      { id: 't-1', name: '(untitled)' },
      { id: 't-3', name: '(untitled)' },
    ]);
  });

  it.each(['TEMPLATE_LIST_FORBIDDEN', 'CALLER_NOT_RESOLVED'])(
    'a 403 with problem code %s (a guest without template access, or an unresolved caller) is an empty list — not an error',
    async code => {
      const { handlers } = setup(jsonResponse(403, { extensions: { code } }));

      await expect(handlers.onListEmailTemplates()).resolves.toEqual({ templates: [], truncated: false });
    }
  );

  it('a 403 with a missing body (nothing to read) counts as forbidden: an empty list', async () => {
    const noBody = jsonResponse(403, undefined);
    const { handlers } = setup(noBody);

    await expect(handlers.onListEmailTemplates()).resolves.toEqual({ templates: [], truncated: false });
  });

  it('a 403 whose body is not JSON counts as forbidden: an empty list', async () => {
    const unparseable = {
      ok: false,
      status: 403,
      json: async () => {
        throw new SyntaxError('Unexpected token < in JSON');
      },
    } as unknown as Response;
    const { handlers } = setup(unparseable);

    await expect(handlers.onListEmailTemplates()).resolves.toEqual({ templates: [], truncated: false });
  });

  it.each([
    ['another problem code', { extensions: { code: 'SOMETHING_ELSE' } }],
    ['a problem body with no code', { title: 'Forbidden', status: 403 }],
  ])('any OTHER 403 (%s) rejects: it is not "no templates"', async (_label, body) => {
    const { handlers } = setup(jsonResponse(403, body));

    await expect(handlers.onListEmailTemplates()).rejects.toThrow('Template list failed (403)');
  });

  it('a 503 TEMPLATE_LIST_UNAVAILABLE rejects, so the composer says it could not load templates', async () => {
    const { handlers } = setup(jsonResponse(503, { extensions: { code: 'TEMPLATE_LIST_UNAVAILABLE' } }));

    await expect(handlers.onListEmailTemplates()).rejects.toThrow('Template list failed (503)');
  });

  it.each([500, 503, 401])(
    'any other failure (%i) rejects, so the composer shows "Could not load templates."',
    async status => {
      const { handlers } = setup(jsonResponse(status, {}));

      await expect(handlers.onListEmailTemplates()).rejects.toThrow(`Template list failed (${status})`);
    }
  );
});

describe('createBffEmailComposeHandlers — render and draft', () => {
  it('render POSTs the template id and the regarding to /api/communications/template/render', async () => {
    const { authenticatedFetch, handlers } = setup(
      jsonResponse(200, { subject: 'Welcome, Acme', body: '<p>Dear Acme,</p>', isHtml: true })
    );

    const rendered = await handlers.onRenderEmailTemplate({
      templateId: 't-1',
      regardingEntityType: 'sprk_matter',
      regardingRecordId: 'm-1',
    });

    expect(authenticatedFetch).toHaveBeenCalledWith(`${BFF}/api/communications/template/render`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ templateId: 't-1', regardingEntityType: 'sprk_matter', regardingRecordId: 'm-1' }),
    });
    expect(rendered).toEqual({ subject: 'Welcome, Acme', body: '<p>Dear Acme,</p>', isHtml: true });
  });

  it('render rejects on a non-2xx', async () => {
    const { handlers } = setup(jsonResponse(404, {}));

    await expect(handlers.onRenderEmailTemplate({ templateId: 't-1' })).rejects.toThrow('Template render failed (404)');
  });

  it('draft POSTs the intent and the current text to /api/communications/draft', async () => {
    const { authenticatedFetch, handlers } = setup(jsonResponse(200, { text: 'Shorter.', isHtml: false }));

    const draft = await handlers.onDraftWithAi({
      intent: 'concise',
      currentBody: 'A long body',
      isHtml: false,
      subject: 'Re: update',
    });

    expect(authenticatedFetch).toHaveBeenCalledWith(`${BFF}/api/communications/draft`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        intent: 'concise',
        userInstruction: undefined,
        currentBody: 'A long body',
        isHtml: false,
        subject: 'Re: update',
      }),
    });
    expect(draft).toEqual({ text: 'Shorter.', isHtml: false });
  });

  it('draft passes on that some formatting was left out', async () => {
    const { handlers } = setup(jsonResponse(200, { text: '<p>x</p>', isHtml: true, formattingLeftOut: true }));

    await expect(handlers.onDraftWithAi({ intent: 'concise', currentBody: '', isHtml: true })).resolves.toEqual({
      text: '<p>x</p>',
      isHtml: true,
      formattingLeftOut: true,
    });
  });

  it('draft rejects on a non-2xx (503: AI unavailable)', async () => {
    const { handlers } = setup(jsonResponse(503, {}));

    await expect(handlers.onDraftWithAi({ intent: 'concise', currentBody: '', isHtml: false })).rejects.toThrow(
      'AI draft failed (503)'
    );
  });
});
