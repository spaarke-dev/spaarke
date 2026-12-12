/**
 * internalInvoiceSubmission — the DEF-072 seam (`recordFirms`): ebilling 095g's two routes as the internal host uses them for a record
 * with no firm (uac-r2 APPROVED 2026-11-28 with four conditions). Every assertion is about what goes on the wire and what the wizard
 * gets back. The add's body is asserted on EVERY call: exactly `{ add }`, never `remove` or `confirmRevoke`.
 */
import type { IDataService } from '../../../types/serviceInterfaces';
import type { InvoiceCoreRecordOption } from '../../InvoiceSubmission';
import {
  LAW_FIRM_LIST_DENIED_MESSAGE,
  LAW_FIRM_LIST_GENERIC_MESSAGE,
  LAW_FIRM_PAGE_SIZE,
  RECORD_FIRM_ADD_DENIED_MESSAGE,
  RECORD_FIRM_ADD_GENERIC_MESSAGE,
  RECORD_FIRM_ADD_HAS_FIRM_MESSAGE,
  createInternalInvoiceSubmission,
} from '../internalInvoiceSubmission';
import { RECORD_FIRM_ADD_UNCONFIRMED_MESSAGE } from '../../InvoiceSubmission/RecordFirmAddPanel';

const BASE = 'https://bff.example.test';
const MATTER_ID = '11111111-1111-4111-8111-111111111111';
const FIRM_A = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa';
const SUBMISSION_ID = '33333333-3333-4333-8333-333333333333';
const MATTER: InvoiceCoreRecordOption = { kind: 'matter', recordId: MATTER_ID, name: 'Acme v. Roadrunner' };
const FIRMS_GET = `${BASE}/api/finance/core-records/Matter/${MATTER_ID}/firms`;

const reply = (status: number, body: unknown) => ({
  ok: status >= 200 && status < 300,
  status,
  json: async () => body,
});

/** What `@spaarke/auth`'s `authenticatedFetch` throws for a non-2xx answer. */
function refuse(status: number, problem: Record<string, unknown> | null) {
  const err = new Error(`HTTP ${status}`) as Error & { status: number; problemDetails: unknown };
  err.name = 'ApiError';
  err.status = status;
  err.problemDetails = problem;
  return err;
}

type Handler = (url: string, init?: RequestInit) => unknown;

/**
 * `readsFirms`: the handler answers the GET of the record's firms itself. Otherwise that GET (the add reads it right before it sends)
 * answers "no firm", so the handler only has to answer the add.
 */
function setup(handler: Handler, opts: { readsFirms?: boolean } = {}) {
  const calls: { url: string; init?: RequestInit }[] = [];
  const fetch = jest.fn(async (url: string, init?: RequestInit) => {
    calls.push({ url, init });
    const out = !opts.readsFirms && url === FIRMS_GET && init?.method === 'GET' ? reply(200, []) : handler(url, init);
    if (out instanceof Error) throw out;
    return out as Response;
  });
  const dataService = { retrieveMultipleRecords: jest.fn(async () => ({ entities: [] })) } as unknown as IDataService;
  const client = createInternalInvoiceSubmission({ fetch, baseUrl: `${BASE}/`, dataService });
  return { client, calls, fetch };
}

const posts = (calls: { url: string; init?: RequestInit }[]) => calls.filter(c => c.init?.method === 'POST');

/** Every add on the wire: POST, JSON, the body exactly `{ add }`. */
function expectAddOnlyBodies(calls: { url: string; init?: RequestInit }[]) {
  for (const call of posts(calls).filter(c => c.url.endsWith('/firms'))) {
    const body = JSON.parse(String(call.init?.body)) as Record<string, unknown>;
    expect(Object.keys(body)).toEqual(['add']);
    expect(body).not.toHaveProperty('remove');
    expect(body).not.toHaveProperty('confirmRevoke');
  }
}

afterEach(() => jest.clearAllMocks());

describe('recordFirms.addFirm: the request', () => {
  it("POSTs exactly { add } (bare lower-case GUID) to the record's firms route", async () => {
    const { client, calls } = setup(() =>
      reply(200, { changed: true, firms: [{ firmId: FIRM_A, name: 'Alpha LLP' }] })
    );
    await client.recordFirms.addFirm(
      { ...MATTER, recordId: `{${MATTER_ID.toUpperCase()}}` },
      `{${FIRM_A.toUpperCase()}}`
    );
    // The record's firms are read first (condition 1, checked again), then the one add.
    expect(calls).toHaveLength(2);
    expect(calls[0]).toMatchObject({ url: FIRMS_GET, init: { method: 'GET' } });
    expect(calls[1].url).toBe(FIRMS_GET);
    expect(calls[1].init?.method).toBe('POST');
    expect((calls[1].init?.headers as Record<string, string>)['Content-Type']).toBe('application/json');
    expect(JSON.parse(String(calls[1].init?.body))).toEqual({ add: FIRM_A });
    expectAddOnlyBodies(calls);
  });

  it('(must-not-fire) a firm id that is not a GUID is refused here: nothing is sent', async () => {
    const { client, calls } = setup(() => reply(200, {}));
    const outcome = await client.recordFirms.addFirm(MATTER, 'not-a-guid');
    expect(outcome).toEqual({ kind: 'refused', message: RECORD_FIRM_ADD_GENERIC_MESSAGE, firmsMayHaveChanged: false });
    expect(calls).toHaveLength(0);
  });
});

describe('recordFirms.addFirm: the 200', () => {
  it('passes the notice as returned, the firms and the pending access state', async () => {
    const { client, calls } = setup(() =>
      reply(200, {
        changed: true,
        firms: [{ firmId: FIRM_A, name: 'Alpha LLP' }, { bad: 1 }],
        access: { state: 'pending' },
        notice: "Alpha LLP's people will get access to this record when it is active again.",
      })
    );
    const outcome = await client.recordFirms.addFirm(MATTER, FIRM_A);
    expect(outcome).toEqual({
      kind: 'added',
      firms: [{ firmId: FIRM_A, name: 'Alpha LLP' }],
      accessState: 'pending',
      notice: "Alpha LLP's people will get access to this record when it is active again.",
    });
    expectAddOnlyBodies(calls);
  });

  it('a null notice stays null, and no `firms` is null (the wizard reads them again)', async () => {
    const { client } = setup(() =>
      reply(200, { changed: true, firms: null, access: { state: 'applied' }, notice: null })
    );
    expect(await client.recordFirms.addFirm(MATTER, FIRM_A)).toEqual({
      kind: 'added',
      firms: null,
      accessState: 'applied',
      notice: null,
    });
  });

  it('after the add, the submit uses the firms the 200 returned (the old "no firm" answer is gone)', async () => {
    let firmsOnRecord: unknown[] = [];
    const { client, calls } = setup(
      (url, init) => {
        if (url === FIRMS_GET && init?.method === 'GET') return reply(200, firmsOnRecord);
        if (url === FIRMS_GET && init?.method === 'POST') {
          firmsOnRecord = [{ firmId: FIRM_A, name: 'Alpha LLP' }];
          return reply(200, { changed: true, firms: firmsOnRecord, access: { state: 'applied' }, notice: null });
        }
        if (url.includes('/invoice-submissions')) return reply(202, { submissionId: SUBMISSION_ID });
        throw new Error(`unexpected ${url}`);
      },
      { readsFirms: true }
    );
    expect(await client.recordFirms.loadRecordFirms(MATTER)).toEqual([]);
    await client.recordFirms.addFirm(MATTER, FIRM_A);
    await client.submit({ record: MATTER, file: new File(['%PDF'], 'a.pdf'), firmInvoiceNumber: 'INV-1' });
    const submitCall = calls.find(c => c.url.includes('/invoice-submissions'));
    expect(submitCall?.url).toContain(`firmId=${FIRM_A}`);
    expectAddOnlyBodies(calls);
  });

  it('after an add whose 200 has no firms, the submit reads the firms again', async () => {
    let firmsOnRecord: unknown[] = [];
    const { client, calls } = setup(
      (url, init) => {
        if (url === FIRMS_GET && init?.method === 'GET') return reply(200, firmsOnRecord);
        if (url === FIRMS_GET && init?.method === 'POST') {
          firmsOnRecord = [{ firmId: FIRM_A, name: 'Alpha LLP' }];
          return reply(200, { changed: true, firms: null });
        }
        if (url.includes('/invoice-submissions')) return reply(202, { submissionId: SUBMISSION_ID });
        throw new Error(`unexpected ${url}`);
      },
      { readsFirms: true }
    );
    await client.recordFirms.loadRecordFirms(MATTER);
    await client.recordFirms.addFirm(MATTER, FIRM_A);
    await client.submit({ record: MATTER, file: new File(['%PDF'], 'a.pdf'), firmInvoiceNumber: 'INV-1' });
    // At selection, right before the add, and at the submit (which never trusts an older answer).
    expect(calls.filter(c => c.url === FIRMS_GET && c.init?.method === 'GET')).toHaveLength(3);
    expect(calls.find(c => c.url.includes('/invoice-submissions'))?.url).toContain(`firmId=${FIRM_A}`);
  });
});

describe('recordFirms.addFirm: refusals (uac-r2 condition 4: one text for every 404)', () => {
  it.each([
    ['thrown, record_unavailable', refuse(404, { reasonCode: 'sdap.access.deny.record_unavailable' })],
    ['thrown, another code', refuse(404, { errorCode: 'something.else' })],
    ['thrown, no body', refuse(404, null)],
    ['returned, record_unavailable', reply(404, { reasonCode: 'sdap.access.deny.record_unavailable' })],
    ['returned, no body', reply(404, null)],
  ])(
    '404 (%s) has the one sentence, which names neither the record nor the firm as the cause',
    async (_name, answer) => {
      const { client, calls } = setup(() => answer);
      expect(await client.recordFirms.addFirm(MATTER, FIRM_A)).toEqual({
        kind: 'refused',
        message: RECORD_FIRM_ADD_DENIED_MESSAGE,
        firmsMayHaveChanged: false,
      });
      expect(RECORD_FIRM_ADD_DENIED_MESSAGE).toBe(
        "You can't add this firm to this record. Ask someone who can edit the record."
      );
      expectAddOnlyBodies(calls);
    }
  );

  it.each([
    [
      409,
      'ebilling.firm_assign.record_restricted',
      'This record is Restricted to internal users, so no firm can be given access to it.',
      false,
    ],
    [
      409,
      'ebilling.firm_assign.record_secure',
      'This record is secure, so assigning a firm would give it no access. Use Manage Access to add named people.',
      false,
    ],
    [422, 'ebilling.firm_assign.firm_inactive', 'This firm is inactive. Choose another firm.', false],
    [422, 'ebilling.firm_assign.not_a_law_firm', 'This organization is not a law firm. Choose a law firm.', false],
    [409, 'ebilling.firm_assign.firm_no_access', "This firm can't be given access to this record.", false],
    [409, 'ebilling.firm_assign.record_changed', 'The firms on this record changed. Check them and try again.', true],
    [409, 'ebilling.firm_assign.firm_already_assigned', 'That firm is already assigned to this record.', true],
    [503, 'ebilling.submission.record_unavailable', "Spaarke couldn't do this right now. Try again.", false],
  ])('%i %s: its 095g sentence (keyed on the code, never on detail)', async (status, code, message, changed) => {
    const { client } = setup(() => reply(status, { errorCode: code, detail: 'server detail that is never shown' }));
    expect(await client.recordFirms.addFirm(MATTER, FIRM_A)).toEqual({
      kind: 'refused',
      message,
      firmsMayHaveChanged: changed,
    });
  });

  it('a 400 or an unknown 4xx code: nothing was changed', async () => {
    const { client } = setup(() => reply(400, { errors: { add: ['bad'] } }));
    expect(await client.recordFirms.addFirm(MATTER, FIRM_A)).toMatchObject({
      message: RECORD_FIRM_ADD_GENERIC_MESSAGE,
    });
  });

  it('no answer, or a 5xx with no known code: it may have been added, and the same add is safe', async () => {
    // The add may have happened, so the wizard reads the firms again (it must not offer the add on a record that now has one).
    const network = setup(() => new TypeError('Failed to fetch'));
    expect(await network.client.recordFirms.addFirm(MATTER, FIRM_A)).toEqual({
      kind: 'refused',
      message: RECORD_FIRM_ADD_UNCONFIRMED_MESSAGE,
      firmsMayHaveChanged: true,
    });
    const fault = setup(() => refuse(500, null));
    expect(await fault.client.recordFirms.addFirm(MATTER, FIRM_A)).toEqual({
      kind: 'refused',
      message: RECORD_FIRM_ADD_UNCONFIRMED_MESSAGE,
      firmsMayHaveChanged: true,
    });
  });
});

describe('recordFirms.listLawFirms', () => {
  it('asks one page with the bounded search and reads the page tolerantly', async () => {
    const { client, calls } = setup(() =>
      reply(200, { items: [{ firmId: FIRM_A, name: 'Alpha LLP' }, { firmId: 7 }], page: 2, hasMore: true })
    );
    const page = await client.recordFirms.listLawFirms({ search: `  ${'x'.repeat(120)}  `, page: 2 });
    expect(page).toEqual({ items: [{ firmId: FIRM_A, name: 'Alpha LLP' }], hasMore: true });
    expect(calls[0].url).toBe(
      `${BASE}/api/finance/firms?search=${'x'.repeat(100)}&page=2&pageSize=${LAW_FIRM_PAGE_SIZE}`
    );
    expect(calls[0].init?.method).toBe('GET');
  });

  it('a blank search is left out', async () => {
    const { client, calls } = setup(() => reply(200, { items: [], hasMore: false }));
    await client.recordFirms.listLawFirms({ search: '   ', page: 1 });
    expect(calls[0].url).toBe(`${BASE}/api/finance/firms?page=1&pageSize=${LAW_FIRM_PAGE_SIZE}`);
  });

  it('the uniform 404 says the caller cannot list firms; a 503 or a body that is not a page is never an empty list', async () => {
    await expect(
      setup(() => refuse(404, { reasonCode: 'x' })).client.recordFirms.listLawFirms({ page: 1 })
    ).rejects.toThrow(LAW_FIRM_LIST_DENIED_MESSAGE);
    await expect(setup(() => reply(503, null)).client.recordFirms.listLawFirms({ page: 1 })).rejects.toThrow(
      LAW_FIRM_LIST_GENERIC_MESSAGE
    );
    await expect(setup(() => reply(200, { nope: true })).client.recordFirms.listLawFirms({ page: 1 })).rejects.toThrow(
      LAW_FIRM_LIST_GENERIC_MESSAGE
    );
  });
});

describe('recordFirms.loadRecordFirms', () => {
  it("reads the record's firms fresh every time (not the cached answer)", async () => {
    const { client, calls } = setup(() => reply(200, [{ firmId: FIRM_A, name: 'Alpha LLP' }]), { readsFirms: true });
    await client.recordFirms.loadRecordFirms(MATTER);
    await client.recordFirms.loadRecordFirms(MATTER);
    expect(calls.filter(c => c.url === FIRMS_GET)).toHaveLength(2);
  });

  it('a failed read rejects with its sentence', async () => {
    const { client } = setup(() => refuse(503, null), { readsFirms: true });
    await expect(client.recordFirms.loadRecordFirms(MATTER)).rejects.toThrow(
      "The firms on this record couldn't be checked. Try again."
    );
  });

  it('turned off (503 ebilling.disabled) says so, not "Try again"', async () => {
    const { client } = setup(() => refuse(503, { errorCode: 'ebilling.disabled' }), { readsFirms: true });
    await expect(client.recordFirms.loadRecordFirms(MATTER)).rejects.toThrow('Invoice submission is not available.');
  });
});

describe('recordFirms.addFirm: condition 1 checked again right before the send', () => {
  const FIRM_B = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb';

  it('(must-fire) the record has another firm now: refused, the firms are read again, and nothing is sent', async () => {
    const { client, calls } = setup(
      (url, init) => {
        if (url === FIRMS_GET && init?.method === 'GET') return reply(200, [{ firmId: FIRM_B, name: 'Beta LLP' }]);
        throw new Error(`unexpected ${init?.method} ${url}`);
      },
      { readsFirms: true }
    );
    expect(await client.recordFirms.addFirm(MATTER, FIRM_A)).toEqual({
      kind: 'refused',
      message: RECORD_FIRM_ADD_HAS_FIRM_MESSAGE,
      firmsMayHaveChanged: true,
    });
    expect(posts(calls)).toHaveLength(0);
  });

  it('(must-not-fire) the record has only the same firm (Retry of a pending pass): the add is sent', async () => {
    const { client, calls } = setup(
      (url, init) => {
        if (url === FIRMS_GET && init?.method === 'GET') {
          return reply(200, [{ firmId: FIRM_A.toUpperCase(), name: 'Alpha LLP' }]);
        }
        return reply(200, {
          changed: false,
          firms: [{ firmId: FIRM_A, name: 'Alpha LLP' }],
          access: { state: 'applied' },
        });
      },
      { readsFirms: true }
    );
    expect(await client.recordFirms.addFirm(MATTER, FIRM_A)).toMatchObject({ kind: 'added' });
    expect(posts(calls)).toHaveLength(1);
    expectAddOnlyBodies(calls);
  });

  it('the read fails: refused with its sentence, read again later, and nothing is sent', async () => {
    const { client, calls } = setup(
      (url, init) => {
        if (url === FIRMS_GET && init?.method === 'GET') return refuse(503, null);
        throw new Error(`unexpected ${init?.method} ${url}`);
      },
      { readsFirms: true }
    );
    expect(await client.recordFirms.addFirm(MATTER, FIRM_A)).toEqual({
      kind: 'refused',
      message: "The firms on this record couldn't be checked. Try again.",
      firmsMayHaveChanged: true,
    });
    expect(posts(calls)).toHaveLength(0);
  });

  it('a submit with no firm named reads the firms fresh: a firm added since selection is not named silently', async () => {
    let firmsOnRecord: unknown[] = [{ firmId: FIRM_A, name: 'Alpha LLP' }];
    const { client, calls } = setup(
      (url, init) => {
        if (url === FIRMS_GET && init?.method === 'GET') return reply(200, firmsOnRecord);
        throw new Error(`unexpected ${init?.method} ${url}`);
      },
      { readsFirms: true }
    );
    await client.recordFirms.loadRecordFirms(MATTER);
    firmsOnRecord = [...firmsOnRecord, { firmId: FIRM_B, name: 'Beta LLP' }];
    await expect(
      client.submit({ record: MATTER, file: new File(['%PDF'], 'a.pdf'), firmInvoiceNumber: 'INV-1' })
    ).rejects.toMatchObject({ errorCode: 'ebilling.submission.firm_required' });
    expect(calls.some(c => c.url.includes('/invoice-submissions'))).toBe(false);
  });
});
