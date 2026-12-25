/**
 * The Procedure API client (ebilling-r1 task 196, acceptance criterion 3): every action is ONE ProcedureEndpoints call with the method,
 * path and body asserted, and every failure maps to the one ApiResult shape.
 */

import { createProcedureApi, describeFailure, isEbillingDisabled, isNotAvailable, toFailure } from '../services/procedureApi';
import { fileFailureMessage } from '../services/fileActions';
import { AuthError, FILE_ID, PROC_ID, RULESET_ID, V1, problem } from './testKit';

const BASE = 'https://bff.example.test/';
const P = `https://bff.example.test/api/finance/procedures/${PROC_ID}`;
const V = `${P}/versions/${V1}`;

function harness(body: unknown = {}) {
  const fetchFn = jest.fn().mockResolvedValue({ json: async () => body, blob: async () => new Blob(['x']) });
  return { fetchFn, api: createProcedureApi(fetchFn, BASE) };
}

const jsonInit = (method: string, payload: unknown) => ({
  method,
  headers: { 'Content-Type': 'application/json' },
  body: JSON.stringify(payload),
});

describe('every action is one call: method, path and body', () => {
  const createRequest = {
    name: 'Acme', firmFacingName: null, type: 'Guideline', appliesTo: 'Firm', firmId: 'f', issuedById: null,
    externalContactId: null, internalContactId: null, notes: null,
  };

  const cases: [string, (api: ReturnType<typeof createProcedureApi>) => Promise<unknown>, string, unknown][] = [
    ['read', api => api.get(PROC_ID), P, { method: 'GET' }],
    ['create permissions', api => api.createPermissions(), `https://bff.example.test/api/finance/procedures/permissions`, { method: 'GET' }],
    ['create', api => api.create(createRequest), 'https://bff.example.test/api/finance/procedures', jsonInit('POST', createRequest)],
    ['edit', api => api.update(PROC_ID, { ...createRequest, clearFirm: true }), P, jsonInit('PATCH', { ...createRequest, clearFirm: true })],
    ['add version', api => api.createVersion(PROC_ID, { effectiveFrom: '2026-01-01', effectiveTo: null }), `${P}/versions`,
      jsonInit('POST', { effectiveFrom: '2026-01-01', effectiveTo: null })],
    ['change dates', api => api.changeDates(PROC_ID, V1, { effectiveFrom: null, effectiveTo: null, clearEffectiveTo: true }), V,
      jsonInit('PATCH', { effectiveFrom: null, effectiveTo: null, clearEffectiveTo: true })],
    ['start drafting', api => api.draft(PROC_ID, V1), `${V}/draft`, { method: 'POST' }],
    ['publish', api => api.publish(PROC_ID, V1, '2026-02-01'), `${V}/publish`, jsonInit('POST', { effectiveFrom: '2026-02-01' })],
    ['publish from the version\'s own date', api => api.publish(PROC_ID, V1, null), `${V}/publish`, jsonInit('POST', { effectiveFrom: null })],
    ['retire version', api => api.retireVersion(PROC_ID, V1), `${V}/retire`, { method: 'POST' }],
    ['retire preview', api => api.retirePreview(PROC_ID), `${P}/retire-preview`, { method: 'GET' }],
    ['retire Procedure', api => api.retire(PROC_ID), `${P}/retire`, { method: 'POST' }],
    ['open the document', api => api.fetchFile(FILE_ID), `https://bff.example.test/api/finance/files/${FILE_ID}/content`, { method: 'GET' }],
  ];

  it.each(cases)('%s', async (_name, act, url, init) => {
    const { fetchFn, api } = harness();
    await act(api);
    expect(fetchFn).toHaveBeenCalledTimes(1);
    expect(fetchFn).toHaveBeenCalledWith(url, init);
  });

  it('upload: PUT .../file, multipart with the file under "file", and no Content-Type of its own (the browser sets the boundary)', async () => {
    const { fetchFn, api } = harness();
    const file = new Blob(['%PDF'], { type: 'application/pdf' });
    await api.putFile(PROC_ID, V1, file, 'guidelines.pdf');
    expect(fetchFn).toHaveBeenCalledTimes(1);
    const [url, init] = fetchFn.mock.calls[0];
    expect(url).toBe(`${V}/file`);
    expect(init.method).toBe('PUT');
    expect(init.headers).toBeUndefined();
    expect(init.body).toBeInstanceOf(FormData);
    const sent = (init.body as FormData).get('file') as File;
    expect(sent.name).toBe('guidelines.pdf');
  });

  it('the drafting StatusUrl is read as returned when it is the rule set read, else from the rule set id', async () => {
    const { fetchFn, api } = harness();
    await api.readRuleSet(RULESET_ID, `/api/finance/rulesets/${RULESET_ID}`);
    await api.readRuleSet(RULESET_ID, 'https://elsewhere.example.test/steal');
    expect(fetchFn.mock.calls.map(c => c[0])).toEqual([
      `https://bff.example.test/api/finance/rulesets/${RULESET_ID}`,
      `https://bff.example.test/api/finance/rulesets/${RULESET_ID}`,
    ]);
    for (const [, init] of fetchFn.mock.calls) expect(init).toEqual({ method: 'GET' });
  });

  it('ids are sent lower case', async () => {
    const { fetchFn, api } = harness();
    await api.get(PROC_ID.toUpperCase());
    expect(fetchFn.mock.calls[0][0]).toBe(P);
  });
});

describe('every failure is one ApiResult shape', () => {
  const failing = (err: unknown) => createProcedureApi(jest.fn().mockRejectedValue(err), BASE);

  it('400 keeps the server\'s field errors', async () => {
    const r = await failing(problem(400, 'procedure.invalid', {
      detail: '1 problem(s) found; nothing was written.',
      errors: [{ policyId: null, rule: null, field: 'name', message: 'name may not be blank', reason: null }],
    })).create({} as never);
    expect(r).toEqual({
      ok: false,
      failure: expect.objectContaining({
        status: 400, errorCode: 'procedure.invalid',
        errors: [{ policyId: null, rule: null, field: 'name', message: 'name may not be blank', reason: null }],
      }),
    });
  });

  it('403 and 404 are both "not available"; other codes are not', async () => {
    const r403 = await failing(problem(403, null, { reasonCode: 'sdap.access.deny.insufficient_rights' })).get(PROC_ID);
    const r404 = await failing(problem(404, 'procedure.not_found')).get(PROC_ID);
    const r409 = await failing(problem(409, 'procedure.concurrent_edit')).get(PROC_ID);
    expect(!r403.ok && isNotAvailable(r403.failure)).toBe(true);
    expect(!r404.ok && isNotAvailable(r404.failure)).toBe(true);
    expect(!r409.ok && isNotAvailable(r409.failure)).toBe(false);
    expect(!r403.ok && r403.failure.reasonCode).toBe('sdap.access.deny.insufficient_rights');
  });

  it('must-not-fire (#4489): a 403 system_failure is a check the server could not make, not "not available"', async () => {
    const detail = 'Your permission to do this could not be checked. Try again.';
    const r = await failing(problem(403, null, { reasonCode: 'sdap.access.error.system_failure', detail })).get(PROC_ID);
    expect(!r.ok && isNotAvailable(r.failure)).toBe(false);
    expect(!r.ok && fileFailureMessage(r.failure)).toMatch(/Try again/);
    expect(!r.ok && describeFailure(r.failure)).toContain(detail);
  });

  it('409, 422 and 503 keep their stable codes and the server\'s message', async () => {
    const r409 = await failing(problem(409, 'procedure.scope_locked', { detail: 'Create a new Procedure to change who it governs.' })).update(PROC_ID, {} as never);
    const r422 = await failing(problem(422, 'procedure.too_many_rules', { detail: 'The version has more rules than can be published in one pass.' })).publish(PROC_ID, V1, null);
    const r503 = await failing(problem(503, 'ebilling.disabled')).get(PROC_ID);
    expect(!r409.ok && describeFailure(r409.failure)).toBe('Create a new Procedure to change who it governs. (procedure.scope_locked)');
    expect(!r422.ok && r422.failure).toMatchObject({ status: 422, errorCode: 'procedure.too_many_rules' });
    expect(!r503.ok && isEbillingDisabled(r503.failure)).toBe(true);
  });

  it('a network failure is status 0, never a success', async () => {
    const r = await failing(new TypeError('Failed to fetch')).publish(PROC_ID, V1, null);
    expect(r.ok).toBe(false);
    expect(!r.ok && r.failure).toMatchObject({ status: 0, errorCode: null, signInFailed: false, title: 'The request could not be sent' });
  });

  it('a sign-in failure says so', () => {
    expect(toFailure(new AuthError('no token', 'no_token' as never))).toMatchObject({ status: 0, signInFailed: true, title: 'Sign-in failed' });
  });
});
