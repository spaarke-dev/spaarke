import { aliasList, createIpAdminApi, FIRM_COLUMNS, readNumbering, readRenumber, readUnfinished } from '../services/ipAdminApi';
import { BASE, ID_CON, RIGHT_ID, FAMILY_ID, jsonResponse, problem, AuthError } from './testKit';

const calls = (fetchFn: jest.Mock) => fetchFn.mock.calls.map(([url, init]) => ({ url: url as string, init: init as RequestInit }));

describe('the client: routes, verbs and bodies', () => {
  it('reads and sets the numbering at /api/ip/admin/numbering', async () => {
    const fetchFn = jest.fn().mockResolvedValueOnce(jsonResponse({ pattern: '{type}{yyyy}-{seq:4}', scope: 'firm', problem: null })).mockResolvedValueOnce(jsonResponse({ pattern: 'X-{seq:3}', scope: 'type' }));
    const api = createIpAdminApi(fetchFn as never, BASE);

    expect(await api.getNumbering()).toEqual({ ok: true, value: { pattern: '{type}{yyyy}-{seq:4}', scope: 'firm', problem: null } });
    await api.setNumbering('X-{seq:3}', 'type');

    const [get, put] = calls(fetchFn);
    expect(get).toMatchObject({ url: 'https://bff.example.com/api/ip/admin/numbering', init: { method: 'GET' } });
    expect(put.url).toBe('https://bff.example.com/api/ip/admin/numbering');
    expect(put.init.method).toBe('PUT');
    expect(JSON.parse(String(put.init.body))).toEqual({ pattern: 'X-{seq:3}', scope: 'type' });
  });

  it('a filing-type change sends only the firm columns it was given, to PATCH /filing-types/{id}', async () => {
    const fetchFn = jest.fn().mockResolvedValue(jsonResponse(null));
    const api = createIpAdminApi(fetchFn as never, BASE);

    await api.changeFilingType(ID_CON.toUpperCase(), { firmName: 'Our name' });
    await api.changeFilingType(ID_CON, { firmName: null, hidden: true, firmSuffix: 'Z' });

    const [a, b] = calls(fetchFn);
    expect(a.url).toBe(`https://bff.example.com/api/ip/admin/filing-types/${ID_CON}`);
    expect(a.init.method).toBe('PATCH');
    expect(JSON.parse(String(a.init.body))).toEqual({ [FIRM_COLUMNS.firmName]: 'Our name' });
    expect(JSON.parse(String(b.init.body))).toEqual({ sprk_firmnameoverride: null, sprk_ishidden: true, sprk_firmsuffixoverride: 'Z' });
    // The three firm columns are the only keys the client can build.
    expect(Object.values(FIRM_COLUMNS).sort()).toEqual(['sprk_firmnameoverride', 'sprk_firmsuffixoverride', 'sprk_ishidden']);
  });

  it('a renumber is a POST to the family or right route with the number alone', async () => {
    const fetchFn = jest.fn().mockResolvedValue(jsonResponse({ referenceNumber: 'N-1', alias: 'O-1' }));
    const api = createIpAdminApi(fetchFn as never, BASE);

    const right = await api.renumber('right', RIGHT_ID, 'N-1');
    await api.renumber('family', FAMILY_ID, 'N-2');

    expect(right).toEqual({ ok: true, value: { referenceNumber: 'N-1', alias: 'O-1' } });
    const [r, f] = calls(fetchFn);
    expect(r.url).toBe(`https://bff.example.com/api/ip/admin/rights/${RIGHT_ID}/renumber`);
    expect(f.url).toBe(`https://bff.example.com/api/ip/admin/families/${FAMILY_ID}/renumber`);
    expect(r.init.method).toBe('POST');
    expect(JSON.parse(String(r.init.body))).toEqual({ number: 'N-1' });
  });

  it('every URL is under /api/ip/admin and nothing else is called', async () => {
    const fetchFn = jest.fn().mockResolvedValue(jsonResponse({ pattern: 'a-{seq:1}', scope: 'firm', referenceNumber: 'n', alias: null }));
    const api = createIpAdminApi(fetchFn as never, BASE);
    await api.getNumbering();
    await api.setNumbering('a-{seq:1}', 'firm');
    await api.changeFilingType(ID_CON, { hidden: false });
    await api.renumber('right', RIGHT_ID, 'n');
    await api.getUnfinished();
    for (const { url } of calls(fetchFn)) expect(url).toMatch(/^https:\/\/bff\.example\.com\/api\/ip\/admin\//);
  });

  it('an id that is not a GUID is a failure and no call', async () => {
    const fetchFn = jest.fn();
    const api = createIpAdminApi(fetchFn as never, BASE);
    expect((await api.changeFilingType('nope', { hidden: true })).ok).toBe(false);
    expect((await api.renumber('right', '../x', 'N')).ok).toBe(false);
    expect(fetchFn).not.toHaveBeenCalled();
  });
});

describe('failures', () => {
  it('a 403 keeps its status and code; a 400 keeps the BFF sentence', async () => {
    const forbidden = createIpAdminApi(jest.fn().mockRejectedValue(problem(403, 'ip_administrator_required', 'Not permitted')) as never, BASE);
    expect(await forbidden.getNumbering()).toMatchObject({ ok: false, failure: { status: 403, errorCode: 'ip_administrator_required' } });

    const invalid = createIpAdminApi(jest.fn().mockRejectedValue(problem(400, 'ip_key_change_invalid', 'Nothing was changed: the numbering pattern has no {seq:n} token')) as never, BASE);
    expect(await invalid.setNumbering('x', 'firm')).toMatchObject({ ok: false, failure: { status: 400, detail: 'Nothing was changed: the numbering pattern has no {seq:n} token' } });

    const collision = createIpAdminApi(jest.fn().mockRejectedValue(problem(409, 'ip_number_collision', 'Another IP right already has that reference number, so nothing was changed.')) as never, BASE);
    expect(await collision.renumber('right', RIGHT_ID, 'N')).toMatchObject({ ok: false, failure: { status: 409, errorCode: 'ip_number_collision' } });
  });

  it('a sign-in failure is marked', async () => {
    const api = createIpAdminApi(jest.fn().mockRejectedValue(new AuthError('no token', 'token_failed' as never)) as never, BASE);
    expect(await api.getNumbering()).toMatchObject({ ok: false, failure: { signInFailed: true } });
  });

  it('an answer that is not the shape is a failure, never an empty success', async () => {
    for (const body of [null, [], 'x', {}, { pattern: 3 }]) {
      const api = createIpAdminApi(jest.fn().mockResolvedValue(jsonResponse(body)) as never, BASE);
      expect((await api.getNumbering()).ok).toBe(false);
    }
    expect((await createIpAdminApi(jest.fn().mockResolvedValue(jsonResponse({})) as never, BASE).renumber('right', RIGHT_ID, 'N')).ok).toBe(false);
  });
});

describe('readers', () => {
  it('reads a stored problem, a scope word it knows and a renumber with no alias', () => {
    expect(readNumbering({ pattern: null, scope: null, problem: 'bad' })).toEqual({ pattern: null, scope: null, problem: 'bad' });
    expect(readNumbering({ pattern: 'a-{seq:1}', scope: 'weird' })).toMatchObject({ scope: null });
    expect(readRenumber({ referenceNumber: 'N', alias: null })).toEqual({ referenceNumber: 'N', alias: null });
  });

  it('splits the alias on commas', () => {
    expect(aliasList('A-1, B-2 ,')).toEqual(['A-1', 'B-2']);
    expect(aliasList(null)).toEqual([]);
  });
});

describe('the unfinished follow-ups', () => {
  const entry = { kind: 'ENGINE_REFUSED', right: { id: RIGHT_ID.toUpperCase(), name: 'A widget' }, code: 'some.code', since: '2026-12-01T07:00:00Z' };
  const body = { entries: [entry, { kind: 'CHANGE_NOT_USABLE', right: null, code: null, since: null }], othersExist: true, notRead: ['ANSWERS_DIFFER'], notComplete: false };

  it('reads GET /unfinished and keeps everything the server said', async () => {
    const fetchFn = jest.fn().mockResolvedValue(jsonResponse(body));
    expect(await createIpAdminApi(fetchFn as never, BASE).getUnfinished()).toEqual({
      ok: true,
      value: { ...body, entries: [{ ...entry, right: { id: RIGHT_ID, name: 'A widget' } }, body.entries[1]] },
    });
    expect(calls(fetchFn)).toMatchObject([{ url: 'https://bff.example.com/api/ip/admin/unfinished', init: { method: 'GET' } }]);
  });

  it.each([
    ['no list', {}],
    ['no word on other rights', { ...body, othersExist: undefined }],
    ['no word on what was not read', { ...body, notRead: undefined }],
    ['no word on completeness', { ...body, notComplete: undefined }],
    ['an entry without a kind', { ...body, entries: [{ ...entry, kind: '' }] }],
    ['an entry with a right that has no id', { ...body, entries: [{ ...entry, right: { name: 'A widget' } }] }],
  ])('an answer with %s is a failure, never an empty list', async (_, answer) => {
    expect(readUnfinished(answer)).toBeNull();
    expect(await createIpAdminApi(jest.fn().mockResolvedValue(jsonResponse(answer)) as never, BASE).getUnfinished()).toMatchObject({ ok: false });
  });

  it("a refusal keeps the server's own words", async () => {
    const api = createIpAdminApi(jest.fn().mockRejectedValue(problem(500, 'ip_check_failed', 'The server said this.')) as never, BASE);
    expect(await api.getUnfinished()).toMatchObject({ ok: false, failure: { status: 500, errorCode: 'ip_check_failed', detail: 'The server said this.' } });
  });
});
