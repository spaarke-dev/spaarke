/**
 * createXrmEmailComposeHandlers.bffHandlers.test.ts — ontology task 189 (#3806).
 *
 * The Xrm hosts' template render and AI draft now come from the shared, Xrm-free `createBffEmailComposeHandlers` (one
 * copy of the BFF fetch code), and behave exactly as before: same URL, method, headers and body, same mapping, same
 * error. The Xrm template LISTING is unchanged: it still reads `template` through `Xrm.WebApi` and never calls the BFF.
 */
import { createXrmEmailComposeHandlers } from '../createXrmEmailComposeHandlers';
import * as bffFactory from '../createBffEmailComposeHandlers';

const mockGetXrm = jest.fn();
jest.mock('../../../utils/xrmContext', () => ({
  ...jest.requireActual('../../../utils/xrmContext'),
  getXrm: () => mockGetXrm(),
}));

const BFF = 'https://bff.example.test';

function jsonResponse(status: number, body: unknown): Response {
  return { ok: status >= 200 && status < 300, status, json: async () => body } as unknown as Response;
}

describe('createXrmEmailComposeHandlers — render and draft (BFF)', () => {
  beforeEach(() => mockGetXrm.mockReset());
  afterEach(() => jest.restoreAllMocks());

  it('builds render and draft from the shared createBffEmailComposeHandlers', () => {
    const spy = jest.spyOn(bffFactory, 'createBffEmailComposeHandlers');
    const authenticatedFetch = jest.fn();

    const handlers = createXrmEmailComposeHandlers({ authenticatedFetch, bffBaseUrl: BFF });

    expect(spy).toHaveBeenCalledWith({ authenticatedFetch, bffBaseUrl: BFF });
    const shared = spy.mock.results[0]?.value as bffFactory.BffEmailComposeHandlers;
    expect(handlers.onRenderEmailTemplate).toBe(shared.onRenderEmailTemplate);
    expect(handlers.onDraftWithAi).toBe(shared.onDraftWithAi);
  });

  it('render sends the same request as before and maps the result', async () => {
    const authenticatedFetch = jest
      .fn()
      .mockResolvedValue(jsonResponse(200, { subject: 'Welcome', body: '<p>Hi</p>', isHtml: true }));
    const handlers = createXrmEmailComposeHandlers({ authenticatedFetch, bffBaseUrl: `${BFF}/` });

    const rendered = await handlers.onRenderEmailTemplate!({
      templateId: 't-1',
      regardingEntityType: 'sprk_matter',
      regardingRecordId: 'm-1',
    });

    expect(authenticatedFetch).toHaveBeenCalledWith(`${BFF}/api/communications/template/render`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ templateId: 't-1', regardingEntityType: 'sprk_matter', regardingRecordId: 'm-1' }),
    });
    expect(rendered).toEqual({ subject: 'Welcome', body: '<p>Hi</p>', isHtml: true });
  });

  it('draft sends the same request as before; a non-2xx rejects as before', async () => {
    const authenticatedFetch = jest
      .fn()
      .mockResolvedValueOnce(jsonResponse(200, { text: 'Done.' }))
      .mockResolvedValueOnce(jsonResponse(503, {}));
    const handlers = createXrmEmailComposeHandlers({ authenticatedFetch, bffBaseUrl: BFF });
    const request = { intent: 'custom', userInstruction: 'Be brief', currentBody: 'x', isHtml: true, subject: 's' };

    await expect(handlers.onDraftWithAi!(request)).resolves.toEqual({ text: 'Done.', isHtml: undefined });
    expect(authenticatedFetch).toHaveBeenCalledWith(`${BFF}/api/communications/draft`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(request),
    });
    await expect(handlers.onDraftWithAi!(request)).rejects.toThrow('AI draft failed (503)');
  });

  it('without auth or a BFF URL, render and draft are absent (the composer hides them)', () => {
    const handlers = createXrmEmailComposeHandlers({ bffBaseUrl: BFF });

    expect(handlers.onRenderEmailTemplate).toBeUndefined();
    expect(handlers.onDraftWithAi).toBeUndefined();
  });
});

describe('createXrmEmailComposeHandlers — template listing stays on Xrm.WebApi', () => {
  beforeEach(() => mockGetXrm.mockReset());

  it('reads `template` through Xrm.WebApi, returns a plain array, and never calls the BFF', async () => {
    const retrieveMultipleRecords = jest.fn().mockResolvedValue({
      entities: [{ templateid: 't-1', title: 'Welcome Letter' }, { templateid: 't-2', title: '' }, { title: 'No id' }],
    });
    mockGetXrm.mockReturnValue({ WebApi: { retrieveMultipleRecords } });
    const authenticatedFetch = jest.fn();
    const handlers = createXrmEmailComposeHandlers({ authenticatedFetch, bffBaseUrl: BFF });

    const list = await handlers.onListEmailTemplates();

    expect(retrieveMultipleRecords).toHaveBeenCalledWith('template', '?$select=templateid,title&$orderby=title asc');
    expect(list).toEqual([
      { id: 't-1', name: 'Welcome Letter' },
      { id: 't-2', name: '(untitled)' },
    ]);
    expect(authenticatedFetch).not.toHaveBeenCalled();
  });
});
