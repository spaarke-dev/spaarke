/**
 * @jest-environment node
 *
 * The record-create widget's three adapters (spaarkeai-mcp-bff-api-r3 task 029, FR-04g, FR-05, FR-06): what each maps to a tool,
 * and that everything else is refused WITHOUT a tool call or a network request. The only double is the host's `callTool`
 * (ADR-038: transport boundary). Node environment: it has the real `Response`.
 */
import { createWidgetMcpTransport } from '../../../shared/mcp/widgetMcpTransport';
import { createMcpDataService, DECLINED_MESSAGE, NOT_SUPPORTED_MESSAGE, readLookupQuery } from '../adapters/mcpDataService';
import { createMcpUploadService, NO_UPLOAD_MESSAGE } from '../adapters/mcpUploadService';
import {
  BFF_BASE_URL,
  COMMIT_TOOL,
  QUERY_REFUSED,
  SECURE_REFUSED,
  commitUnknownDetail,
  createNavPropFetch,
  createRecordCreateFetch,
  type PrefillSource,
} from '../adapters/recordCreateFetch';
import { hintFormValues, parseDraft, prefillAnswer } from '../draft/draft';
import { DRAFT_ID, FILE_1, MATTER_TYPE_ID, RECORD_ID, lookupBody, ok, toolError, type ToolAnswer } from './fixtures';

type Calls = Array<{ name: string; args: Record<string, unknown> }>;

function fakeHost(answer: (name: string, args: Record<string, unknown>) => ToolAnswer = () => ok({})) {
  const calls: Calls = [];
  const callTool = jest.fn(async (name: string, args: Record<string, unknown>) => {
    calls.push({ name, args });
    return answer(name, args);
  });
  return { calls, callTool, transport: createWidgetMcpTransport(callTool) };
}

const readyPrefill = (values: Record<string, string>): PrefillSource => ({ awaitAnswer: () => Promise.resolve(values) });
const neverPrefill: PrefillSource = { awaitAnswer: () => new Promise(() => undefined) };

let fetchSpy: jest.Mock;
beforeEach(() => {
  fetchSpy = jest.fn(() => Promise.reject(new Error('real fetch called')));
  (globalThis as unknown as { fetch: unknown }).fetch = fetchSpy;
});
afterEach(() => expect(fetchSpy).not.toHaveBeenCalled());

describe('recordCreateFetch', () => {
  const build = (host: ReturnType<typeof fakeHost>, prefill: PrefillSource = neverPrefill, recordType: 'matter' | 'project' = 'matter', hooks = {}) =>
    createRecordCreateFetch({ callTool: host.callTool, draftId: DRAFT_ID, recordType, prefill, ...hooks });

  it('answers the pre-fill POST from the draft poll, with the wizard keys, and calls no tool', async () => {
    const host = fakeHost();
    const fetchFn = build(host, readyPrefill({ matterName: 'AI name' }));
    const response = await fetchFn(`${BFF_BASE_URL}/api/workspace/matters/pre-fill`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ hostFileIds: [FILE_1] }),
    });
    expect(response.status).toBe(200);
    expect(await response.json()).toEqual({ matterName: 'AI name' });
    expect(host.calls).toEqual([]);
  });

  it('rejects a waiting pre-fill request as an abort when the wizard aborts it', async () => {
    const host = fakeHost();
    const controller = new AbortController();
    const pending = build(host)(`${BFF_BASE_URL}/api/workspace/matters/pre-fill`, { method: 'POST', body: '{}', signal: controller.signal });
    controller.abort();
    await expect(pending).rejects.toMatchObject({ name: 'AbortError' });
  });

  it('maps the create to ONE spaarke_commit_record_create with the draft id, action commit and the payload', async () => {
    const host = fakeHost(() => ok({ id: RECORD_ID, number: 'MAT-1', title: 'Acme', consoleLink: 'https://x.example/r', warnings: ['w1'] }));
    const committed = jest.fn();
    const events: string[] = [];
    const fetchFn = build(host, neverPrefill, 'matter', {
      onCommitted: committed,
      onCommitStart: () => events.push('start'),
      onCommitEnd: () => events.push('end'),
    });
    const payload = { sprk_mattername: 'Acme', 'sprk_mattertype@odata.bind': `/sprk_mattertype_refs(${MATTER_TYPE_ID})` };
    const response = await fetchFn(`${BFF_BASE_URL}/api/v1/child-records/sprk_matter`, { method: 'POST', body: JSON.stringify(payload) });
    expect(response.status).toBe(200);
    expect(await response.json()).toMatchObject({ id: RECORD_ID, warnings: ['w1'] });
    expect(host.calls).toEqual([{ name: COMMIT_TOOL, args: { draftId: DRAFT_ID, action: 'commit', payload } }]);
    expect(committed).toHaveBeenCalledWith(expect.objectContaining({ id: RECORD_ID, number: 'MAT-1', title: 'Acme' }));
    expect(events).toEqual(['start', 'end']);
  });

  it('turns a commit isError into the route failure the wizard reads (status, detail, reasonCode) and reports no create', async () => {
    const host = fakeHost(() => toolError('record.draft_not_found', 'No draft with that id was found.', 404));
    const committed = jest.fn();
    const response = await build(host, neverPrefill, 'matter', { onCommitted: committed })(
      `${BFF_BASE_URL}/api/v1/child-records/sprk_matter`,
      { method: 'POST', body: '{"sprk_mattername":"A"}' }
    );
    expect(response.status).toBe(404);
    expect(await response.json()).toMatchObject({ detail: 'No draft with that id was found.', reasonCode: 'record.draft_not_found' });
    expect(committed).not.toHaveBeenCalled();
  });

  it.each([
    ['the host is unavailable (the bridge rejects)', () => Promise.reject(new Error('bridge closed')), 'widget.host_unavailable'],
    ['the host never answers', () => new Promise<ToolAnswer>(() => undefined), 'widget.host_timeout'],
  ])('answers a commit with no answer (%s) as an unknown outcome the user can retry', async (_n, call, reasonCode) => {
    for (const recordType of ['matter', 'project'] as const) {
      const transport = createWidgetMcpTransport(call as never, { timeoutMs: 20 });
      const committed = jest.fn();
      const response = await createRecordCreateFetch({
        callTool: transport.callTool,
        draftId: DRAFT_ID,
        recordType,
        prefill: neverPrefill,
        recheck: { everyMs: 1, forMs: 0 },
        onCommitted: committed,
      })(`${BFF_BASE_URL}/api/v1/child-records/sprk_${recordType}`, { method: 'POST', body: '{"x":"y"}' });
      expect(response.status).toBe(500);
      const body = (await response.json()) as { detail: string; reasonCode: string };
      expect(body.detail).toBe(commitUnknownDetail(recordType));
      expect(body.detail).toContain(`the ${recordType} may have been created`);
      expect(body.detail).toContain('Press Finish again to finish it without making a second one, or check in Spaarke.');
      expect(body.reasonCode).toBe(reasonCode);
      expect(committed).not.toHaveBeenCalled();
    }
  });

  it('asks the same commit again after no answer and while the server still runs it, then reports the one create', async () => {
    const answers: Array<() => ToolAnswer | Promise<ToolAnswer>> = [
      () => Promise.reject(new Error('host limit')),
      () => toolError('mcp.idempotency_in_progress', 'Still running.', 409),
      () => ok({ id: RECORD_ID, number: 'MAT-1', title: 'Acme', consoleLink: 'https://x.example/r', warnings: [] }),
    ];
    const asked: unknown[] = [];
    const transport = createWidgetMcpTransport((async (name: string, args: unknown) => {
      asked.push({ name, args });
      return answers[asked.length - 1]();
    }) as never);
    const committed = jest.fn();
    const events: string[] = [];
    const response = await createRecordCreateFetch({
      callTool: transport.callTool,
      draftId: DRAFT_ID,
      recordType: 'matter',
      prefill: neverPrefill,
      recheck: { everyMs: 1, forMs: 5_000 },
      onCommitted: committed,
      onCommitStart: () => events.push('start'),
      onCommitEnd: () => events.push('end'),
    })(`${BFF_BASE_URL}/api/v1/child-records/sprk_matter`, { method: 'POST', body: '{"x":"y"}' });
    expect(response.status).toBe(200);
    expect(asked).toHaveLength(3);
    expect(asked[0]).toEqual({ name: COMMIT_TOOL, args: { draftId: DRAFT_ID, action: 'commit', payload: { x: 'y' } } });
    expect(asked[1]).toEqual(asked[0]);
    expect(asked[2]).toEqual(asked[0]);
    expect(committed).toHaveBeenCalledTimes(1);
    expect(events).toEqual(['start', 'end']);
  });

  const created = ok({ id: RECORD_ID, number: 'MAT-1', title: 'Acme', consoleLink: 'https://x.example/r', warnings: [] });
  const inProgress = toolError('mcp.idempotency_in_progress', 'Still running.', 409);
  const unavailable = toolError('mcp.idempotency_unavailable', 'Nothing was created.', 503);
  const hostText: ToolAnswer = { isError: true, content: [{ type: 'text', text: 'Request timed out' }] };
  const commitWith = async (answers: ToolAnswer[], forMs: number) => {
    let n = 0;
    const host = fakeHost(() => answers[Math.min(n++, answers.length - 1)]);
    const response = await createRecordCreateFetch({
      callTool: createWidgetMcpTransport(host.callTool as never).callTool,
      draftId: DRAFT_ID,
      recordType: 'matter',
      prefill: neverPrefill,
      recheck: { everyMs: 1, forMs },
    })(`${BFF_BASE_URL}/api/v1/child-records/sprk_matter`, { method: 'POST', body: '{"x":"y"}' });
    return { response, calls: n };
  };

  it.each([
    ['the host reports its limit as a text-only error', [hostText, created]],
    ['a later ask meets a cache fault', [inProgress, unavailable, created]],
  ])('goes on asking when %s', async (_n, answers) => {
    const { response, calls } = await commitWith(answers, 5_000);
    expect(response.status).toBe(200);
    expect(calls).toBe(answers.length);
  });

  it.each([
    ['still running', [inProgress]],
    ['a cache fault after no answer', [hostText, unavailable]],
  ])('says the record may exist when the wait ends with %s', async (_n, answers) => {
    const { response } = await commitWith(answers, 20);
    expect(response.status).toBe(500);
    expect(await response.json()).toMatchObject({ detail: commitUnknownDetail('matter') });
  });

  it('keeps a cache fault on the FIRST ask as the tool wrote it: nothing ran', async () => {
    const { response, calls } = await commitWith([unavailable], 5_000);
    expect(calls).toBe(1);
    expect(await response.json()).toMatchObject({ detail: 'Nothing was created.' });
  });

  it('does not ask again after a refusal', async () => {
    const host = fakeHost(() => toolError('record.draft_not_found', 'No draft with that id was found.', 404));
    await build(host)(`${BFF_BASE_URL}/api/v1/child-records/sprk_matter`, { method: 'POST', body: '{"x":"y"}' });
    expect(host.calls).toHaveLength(1);
  });

  it('keeps a domain commit failure as the tool wrote it (the unknown-outcome text is for no answer only)', async () => {
    const host = fakeHost(() => toolError('record.draft_not_found', 'No draft with that id was found.', 404));
    const response = await build(host)(`${BFF_BASE_URL}/api/v1/child-records/sprk_matter`, { method: 'POST', body: '{"x":"y"}' });
    expect(await response.json()).toMatchObject({ detail: 'No draft with that id was found.' });
  });

  it.each([
    ['a secure create', '?secure=true', SECURE_REFUSED],
    ['a create with a mapping source', '?mappingSourceEntity=sprk_project&mappingSourceId=x', QUERY_REFUSED],
  ])('refuses %s before any tool call', async (_n, query, detail) => {
    const host = fakeHost();
    const response = await build(host, neverPrefill, 'project')(`${BFF_BASE_URL}/api/v1/child-records/sprk_project${query}`, {
      method: 'POST',
      body: '{"sprk_projectname":"P"}',
    });
    expect(response.status).toBe(422);
    expect(await response.json()).toMatchObject({ detail });
    expect(host.calls).toEqual([]);
  });

  it.each([
    ['the other record type create', 'POST', '/api/v1/child-records/sprk_project'],
    ['the other record type pre-fill', 'POST', '/api/workspace/projects/pre-fill'],
    ['a GET of the pre-fill route', 'GET', '/api/workspace/matters/pre-fill'],
    ['the AI description stream', 'POST', '/api/ai/analysis/execute'],
    ['an upload route', 'PUT', '/api/obo/records/sprk_matter/x/files/a.pdf'],
    ['a document create', 'POST', '/api/v1/child-records/sprk_document'],
    ['a Dataverse read', 'GET', '/api/data/v9.0/contacts'],
  ])('refuses %s with a refusal status and makes no call', async (_n, method, path) => {
    const host = fakeHost();
    const response = await build(host)(`${BFF_BASE_URL}${path}`, { method, body: method === 'GET' ? undefined : '{}' });
    expect(response.ok).toBe(false);
    expect(response.status).toBe(404);
    expect(await response.json()).toMatchObject({ reasonCode: 'widget.route_unmapped' });
    expect(host.calls).toEqual([]);
  });
});

describe('navPropFetch', () => {
  const discover = async (table: string) => {
    const response = await createNavPropFetch()(
      `/api/data/v9.0/EntityDefinitions(LogicalName='${table}')/ManyToOneRelationships?$select=ReferencingAttribute,ReferencingEntityNavigationPropertyName,ReferencedEntity`,
      { credentials: 'include' }
    );
    expect(response.status).toBe(200);
    return ((await response.json()) as { value: Array<Record<string, string>> }).value;
  };

  it('answers the project discovery with every lookup the project wizard binds, found by referenced entity', async () => {
    const value = await discover('sprk_project');
    expect(value).toEqual(
      expect.arrayContaining([
        {
          ReferencingAttribute: 'sprk_projecttype_ref',
          ReferencingEntityNavigationPropertyName: 'sprk_ProjectType_Ref',
          ReferencedEntity: 'sprk_projecttype_ref',
        },
        {
          ReferencingAttribute: 'sprk_practicearea',
          ReferencingEntityNavigationPropertyName: 'sprk_PracticeArea',
          ReferencedEntity: 'sprk_practicearea_ref',
        },
      ])
    );
    // Attorney and paralegal share the contact table: two entries, told apart by the column hint.
    expect(value.filter(v => v.ReferencedEntity === 'contact').map(v => v.ReferencingAttribute)).toEqual([
      'sprk_assignedattorney1',
      'sprk_assignedparalegal1',
    ]);
    expect(value.filter(v => v.ReferencedEntity === 'sprk_organization')).toHaveLength(1);
  });

  it('answers the matter discovery by column, with the matter type and practice area', async () => {
    const value = await discover('sprk_matter');
    const byColumn = Object.fromEntries(value.map(v => [v.ReferencingAttribute, v.ReferencingEntityNavigationPropertyName]));
    expect(byColumn).toMatchObject({
      sprk_mattertype: 'sprk_MatterType',
      sprk_practicearea: 'sprk_PracticeArea',
      sprk_assignedattorney1: 'sprk_AssignedAttorney1',
      sprk_assignedparalegal1: 'sprk_AssignedParalegal1',
      sprk_assignedlawfirm1: 'sprk_AssignedLawFirm1',
    });
  });

  it('answers an unknown table with an empty list', async () => {
    expect(await discover('sprk_document')).toEqual([]);
  });

  it.each([
    ['a record read', 'GET', '/api/data/v9.0/sprk_matters(1)'],
    ['a metadata write', 'POST', "/api/data/v9.0/EntityDefinitions(LogicalName='x')"],
  ])('refuses %s', async (_n, method, path) => {
    const response = await createNavPropFetch()(path, { method });
    expect(response.status).toBe(404);
  });
});

describe('mcpDataService', () => {
  it('maps a matter type search to spaarke_search_record_lookup and keys rows by the columns the wizard selected', async () => {
    const host = fakeHost(() => ok(lookupBody('Matter Type', [{ id: MATTER_TYPE_ID.toUpperCase(), name: "O'Brien Litigation" }])));
    const result = await createMcpDataService(host.transport, 'matter').retrieveMultipleRecords(
      'sprk_mattertype_ref',
      "?$select=sprk_mattertype_refid,sprk_mattertypename&$filter=contains(sprk_mattertypename,'O''Bri')&$orderby=sprk_mattertypename asc&$top=10"
    );
    expect(host.calls).toEqual([
      { name: 'spaarke_search_record_lookup', args: { recordType: 'matter', field: 'Matter Type', query: "O'Bri" } },
    ]);
    // ADR-044: the id is a bare lowercase GUID.
    expect(result.entities).toEqual([{ sprk_mattertype_refid: MATTER_TYPE_ID, sprk_mattertypename: "O'Brien Litigation" }]);
  });

  it('maps the project lookups to the project field labels', async () => {
    const host = fakeHost(() => ok(lookupBody('x', [])));
    const service = createMcpDataService(host.transport, 'project');
    await service.retrieveMultipleRecords('sprk_projecttype_ref', "?$select=sprk_projecttype_refid,sprk_name&$filter=contains(sprk_name,'In')");
    await service.retrieveMultipleRecords('sprk_practicearea_ref', "?$select=a,b&$filter=contains(b,'Co')");
    expect(host.calls.map(c => c.args)).toEqual([
      { recordType: 'project', field: 'Project Type', query: 'In' },
      { recordType: 'project', field: 'Practice Area', query: 'Co' },
    ]);
  });

  it('rejects with the tool message when the search is refused', async () => {
    const host = fakeHost(() => toolError('record.lookup_unavailable', 'The choices could not be read right now.', 503));
    await expect(
      createMcpDataService(host.transport, 'matter').retrieveMultipleRecords('sprk_practicearea_ref', "?$select=a,b&$filter=contains(b,'x')")
    ).rejects.toThrow('The choices could not be read right now.');
  });

  it.each([['contact'], ['sprk_organization']])('declines a %s search without a tool call', async table => {
    const host = fakeHost();
    await expect(createMcpDataService(host.transport, 'matter').retrieveMultipleRecords(table, "?$filter=contains(fullname,'Da')")).rejects.toThrow(
      DECLINED_MESSAGE
    );
    expect(host.calls).toEqual([]);
  });

  it('refuses every write, single-row read and other table without a tool call', async () => {
    const host = fakeHost();
    const service = createMcpDataService(host.transport, 'matter');
    await expect(service.createRecord('sprk_matter', { a: 1 })).rejects.toThrow(NOT_SUPPORTED_MESSAGE);
    await expect(service.updateRecord('sprk_matter', RECORD_ID, { a: 1 })).rejects.toThrow(NOT_SUPPORTED_MESSAGE);
    await expect(service.deleteRecord('sprk_matter', RECORD_ID)).rejects.toThrow(NOT_SUPPORTED_MESSAGE);
    await expect(service.retrieveRecord('sprk_matter', RECORD_ID)).rejects.toThrow(NOT_SUPPORTED_MESSAGE);
    await expect(service.retrieveMultipleRecords('sprk_projecttype_ref', '')).rejects.toThrow(NOT_SUPPORTED_MESSAGE);
    await expect(service.retrieveMultipleRecords('systemuser', '')).rejects.toThrow(NOT_SUPPORTED_MESSAGE);
    expect(host.calls).toEqual([]);
  });

  it('reads the select columns and the contains text of the wizard query', () => {
    expect(readLookupQuery("?$select=id,name&$filter=contains(name,'a''b')")).toEqual({ idColumn: 'id', nameColumn: 'name', text: "a'b" });
    expect(readLookupQuery(undefined)).toEqual({ idColumn: undefined, nameColumn: undefined, text: '' });
  });

  it.each([
    ['an ampersand', 'M&A', 'M&A'],
    ['spaces around an ampersand', 'Banking & Finance', 'Banking & Finance'],
    ['a percent sequence (no URL decoding)', '50%41', '50%41'],
    ['a lone percent', '100%', '100%'],
    ['an equals sign', 'a=b', 'a=b'],
    ['a doubled quote', "O''Brien", "O'Brien"],
    ['a plus sign', 'C++', 'C++'],
  ])('reads the text of %s from the raw, unencoded query', (_n, wizardText, expected) => {
    const query = `?$select=sprk_practicearea_refid,sprk_practiceareaname&$filter=contains(sprk_practiceareaname,'${wizardText}')&$orderby=sprk_practiceareaname asc&$top=10`;
    expect(readLookupQuery(query)).toEqual({ idColumn: 'sprk_practicearea_refid', nameColumn: 'sprk_practiceareaname', text: expected });
  });
});

describe('mcpUploadService', () => {
  it('uploads nothing and makes no tool call', async () => {
    const host = fakeHost();
    const service = createMcpUploadService();
    await expect(service.uploadFile('sprk_matter', RECORD_ID, {} as File)).rejects.toThrow(NO_UPLOAD_MESSAGE);
    await expect(service.getContainerIdForEntity('sprk_matter', RECORD_ID)).rejects.toThrow(NO_UPLOAD_MESSAGE);
    expect(host.callTool).not.toHaveBeenCalled();
  });
});

describe('draft mapping', () => {
  it('maps the pre-fill values onto each wizard keys and drops keys the form has not got', () => {
    const fields = { title: 'T', description: 'D', type: 'Ty', practiceArea: 'PA', assignedTo: 'Dana' };
    expect(prefillAnswer('matter', fields)).toEqual({ matterName: 'T', summary: 'D', matterTypeName: 'Ty', practiceAreaName: 'PA' });
    expect(prefillAnswer('project', fields)).toEqual({ projectName: 'T', description: 'D', projectTypeName: 'Ty', practiceAreaName: 'PA' });
  });

  it('seeds a lookup hint only once it resolved to a row (bare lowercase GUID)', () => {
    const hints = { title: 'T', description: 'D', type: 'Lit', practiceArea: 'Corp', assignedTo: 'Dana' };
    expect(hintFormValues('matter', hints, { type: { id: MATTER_TYPE_ID.toUpperCase(), name: 'Litigation' } })).toEqual({
      matterName: 'T',
      summary: 'D',
      matterTypeId: MATTER_TYPE_ID,
      matterTypeName: 'Litigation',
    });
  });

  it('reads a draft with lowercase GUIDs and refuses one without a record type', () => {
    const draft = parseDraft({ draftId: DRAFT_ID.toUpperCase(), recordType: 'project', hints: { title: 'x', blank: ' ' }, files: [] });
    expect(draft).toMatchObject({ draftId: DRAFT_ID, recordType: 'project', hints: { title: 'x' } });
    expect(parseDraft({ draftId: DRAFT_ID, recordType: 'invoice' })).toBeNull();
  });
});
