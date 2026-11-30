/**
 * intakeClaimService.test.ts - spaarke-intake-pipeline-r1 task 019.
 *
 * The ONE claim function and the two providers that expose it. The fetch is the boundary: `authenticatedFetch`
 * THROWS for every non-2xx (ApiError) and for a sign-in failure (AuthError), so each outcome is driven by what the
 * real function throws, never by a `{ ok: false }` it cannot return.
 *
 * @see src/solutions/SpaarkeAi/src/services/intakeClaimService.ts
 */

import {
  CLAIM_ALREADY_CLAIMED_MESSAGE,
  CLAIM_DISABLED_MESSAGE,
  CLAIM_FORBIDDEN_MESSAGE,
  CLAIM_NOT_FOUND_MESSAGE,
  CLAIM_SIGN_IN_MESSAGE,
  CLAIM_SUCCESS_MESSAGE,
  CLAIM_UNAVAILABLE_MESSAGE,
  CLAIM_WRONG_STATE_MESSAGE,
  claimIntakeRequest,
  intakePreDecisionProvider,
  intakeRowActionProvider,
  isIntakeItem,
} from '../intakeClaimService';
import { AuthError } from '../../../../../client/shared/Spaarke.Auth/src/errors';
import { httpError } from '../../__tests__/helpers/httpError';

const REQUEST_ID = 'req-1';

function deps(fetchImpl: jest.Mock) {
  return { bffBaseUrl: 'https://bff.test', authenticatedFetch: fetchImpl as unknown as (u: string, i?: RequestInit) => Promise<Response> };
}

function failing(error: unknown) {
  return jest.fn().mockRejectedValue(error);
}

describe('claimIntakeRequest', () => {
  beforeEach(() => {
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
  });
  afterEach(() => jest.restoreAllMocks());

  it('POSTs the claim route for the request and reports success on a 200', async () => {
    const fetchImpl = jest.fn().mockResolvedValue({ ok: true, status: 200 });

    const result = await claimIntakeRequest(REQUEST_ID, deps(fetchImpl));

    expect(result).toEqual({ ok: true, message: CLAIM_SUCCESS_MESSAGE });
    expect(fetchImpl).toHaveBeenCalledTimes(1);
    const [url, init] = fetchImpl.mock.calls[0];
    expect(url).toBe('https://bff.test/api/v1/intake/requests/req-1/claim');
    expect(init).toMatchObject({ method: 'POST' });
  });

  it.each([
    ['403 INTAKE_FORBIDDEN', httpError(403, { status: 403, reasonCode: 'INTAKE_FORBIDDEN' }), CLAIM_FORBIDDEN_MESSAGE],
    ['404 INTAKE_RUN_NOT_FOUND', httpError(404, { status: 404, reasonCode: 'INTAKE_RUN_NOT_FOUND' }), CLAIM_NOT_FOUND_MESSAGE],
    ['409 INTAKE_ALREADY_CLAIMED', httpError(409, { status: 409, reasonCode: 'INTAKE_ALREADY_CLAIMED' }), CLAIM_ALREADY_CLAIMED_MESSAGE],
    ['409 INTAKE_RUN_WRONG_STATE', httpError(409, { status: 409, reasonCode: 'INTAKE_RUN_WRONG_STATE' }), CLAIM_WRONG_STATE_MESSAGE],
    ['503 INTAKE_DISABLED', httpError(503, { status: 503, reasonCode: 'INTAKE_DISABLED' }), CLAIM_DISABLED_MESSAGE],
    ['503 INTAKE_UNAVAILABLE', httpError(503, { status: 503, reasonCode: 'INTAKE_UNAVAILABLE' }), CLAIM_UNAVAILABLE_MESSAGE],
    ['503 with no body', httpError(503), CLAIM_UNAVAILABLE_MESSAGE],
    ['a 409 with an unknown reason', httpError(409, { status: 409, reasonCode: 'SOMETHING_NEW' }), CLAIM_UNAVAILABLE_MESSAGE],
    ['a 500', httpError(500), CLAIM_UNAVAILABLE_MESSAGE],
    ['a sign-in failure (401)', httpError(401), CLAIM_SIGN_IN_MESSAGE],
    ['an exhausted sign-in', new AuthError('sign in again', 'auth_exhausted'), CLAIM_SIGN_IN_MESSAGE],
    ['a network failure', new TypeError('Failed to fetch'), CLAIM_UNAVAILABLE_MESSAGE],
  ])('maps %s to its sentence and never throws', async (_name, error, message) => {
    const result = await claimIntakeRequest(REQUEST_ID, deps(failing(error)));

    expect(result).toEqual({ ok: false, message });
  });

  it('logs the id, status and reason code only (ADR-015)', async () => {
    const warn = jest.spyOn(console, 'warn').mockImplementation(() => undefined);

    await claimIntakeRequest(REQUEST_ID, deps(failing(httpError(409, { status: 409, detail: 'Pat Smith claimed it', reasonCode: 'INTAKE_ALREADY_CLAIMED' }))));

    expect(warn).toHaveBeenCalledTimes(1);
    expect(warn.mock.calls[0][1]).toEqual({ requestId: REQUEST_ID, status: 409, reasonCode: 'INTAKE_ALREADY_CLAIMED' });
    expect(JSON.stringify(warn.mock.calls)).not.toContain('Pat Smith');
  });
});

describe('isIntakeItem', () => {
  const intake = {
    row: { lane: 'Decide', workType: 'reviewIntake' },
    core: { recordType: 'sprk_servicerequest', recordId: REQUEST_ID },
  };

  it('is true for a Decide-lane Service Request item with the intake work type', () => {
    expect(isIntakeItem(intake)).toBe(true);
  });

  it.each([
    ['an invoice item', { ...intake, row: { lane: 'Decide', workType: 'approveOrRebudget' } }],
    ['an item with no work type', { ...intake, row: { lane: 'Decide', workType: null } }],
    ['a Do-lane item', { ...intake, row: { lane: 'Do', workType: 'reviewIntake' } }],
    ['a Not filed item', { ...intake, core: null }],
    ['an item on another record type', { ...intake, core: { recordType: 'sprk_matter', recordId: REQUEST_ID } }],
    ['an item with no record id', { ...intake, core: { recordType: 'sprk_servicerequest', recordId: '' } }],
  ])('is false for %s', (_name, item) => {
    expect(isIntakeItem(item)).toBe(false);
  });
});

describe('the providers', () => {
  const intakeRow = { signalId: 's1', lane: 'Decide' as const, workType: 'reviewIntake' as const };
  const intakeCore = { recordType: 'sprk_servicerequest', recordId: REQUEST_ID };
  const otherRow = { signalId: 's2', lane: 'Decide' as const, workType: 'chaseReply' as const };

  it('the wizard provider names a Claim step for an intake item, and nothing for any other item', async () => {
    const fetchImpl = jest.fn().mockResolvedValue({ ok: true, status: 200 });
    const provider = intakePreDecisionProvider(deps(fetchImpl));

    const step = provider({ row: intakeRow, core: intakeCore, sentence: null, evidence: [], otherOpenItems: [] });
    const none = provider({ row: otherRow, core: { recordType: 'sprk_matter', recordId: 'm1' }, sentence: null, evidence: [], otherOpenItems: [] });

    expect(none).toBeNull();
    expect(step?.label).toBe('Claim');
    expect(fetchImpl).not.toHaveBeenCalled();
    await expect(step!.run()).resolves.toEqual({ ok: true, message: CLAIM_SUCCESS_MESSAGE });
    expect(fetchImpl).toHaveBeenCalledTimes(1);
  });

  it('the row provider names a Claim action for an intake row, and nothing for any other row', async () => {
    const fetchImpl = jest.fn().mockResolvedValue({ ok: true, status: 200 });
    const provider = intakeRowActionProvider(deps(fetchImpl));

    const action = provider(intakeRow, { ...intakeCore, name: 'Request' });

    expect(provider(otherRow, { recordType: 'sprk_matter', recordId: 'm1' })).toBeNull();
    expect(provider(intakeRow, null)).toBeNull();
    expect(action?.label).toBe('Claim');
    await expect(action!.run()).resolves.toEqual({ ok: true, message: CLAIM_SUCCESS_MESSAGE });
    expect(fetchImpl.mock.calls[0][0]).toContain('/req-1/claim');
  });
});
