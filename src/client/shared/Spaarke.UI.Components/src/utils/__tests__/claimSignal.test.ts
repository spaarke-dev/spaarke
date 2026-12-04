/**
 * claimSignal (spaarke-intake-pipeline-r1 task 025): the ONE Claim call behind both the Worklist service and the Decision wizard
 * service. Pinned here: the route, every status / reasonCode -> its fixed sentence, a THROWN `ApiError` / `AuthError` and a RETURNED
 * non-2xx `Response` both handled, it never throws, the server's own detail is never shown, and both services use it.
 */

import { createDecisionWizardService } from '../../components/DecisionWizard/decisionWizardService';
import { createWorklistService } from '../../components/Worklist/worklistService';
import {
  CLAIM_ALREADY_CLAIMED_MESSAGE,
  CLAIM_DISABLED_MESSAGE,
  CLAIM_FORBIDDEN_MESSAGE,
  CLAIM_NOT_FOUND_MESSAGE,
  CLAIM_SIGN_IN_MESSAGE,
  CLAIM_UNAVAILABLE_MESSAGE,
  CLAIM_WRONG_STATE_MESSAGE,
  claimSignal,
} from '../claimSignal';

const BASE = 'https://bff.example.test';
const ID = '11111111-1111-1111-1111-111111111111';

/** What `@spaarke/auth`'s fetch throws, structurally (the helper reads `name`, `status` and `problemDetails`). */
function thrownApi(status: number, problemDetails: Record<string, unknown> | null) {
  return Object.assign(new Error(`HTTP ${status}`), { name: 'ApiError', status, problemDetails });
}
const thrownAuth = () => Object.assign(new Error('no token'), { name: 'AuthError' });

function returned(status: number, body: unknown = null): Response {
  return {
    ok: status >= 200 && status < 300,
    status,
    json: async () => {
      if (body === null) throw new Error('no body');
      return body;
    },
  } as unknown as Response;
}

beforeEach(() => jest.spyOn(console, 'warn').mockImplementation(() => undefined));
afterEach(() => jest.restoreAllMocks());

describe('claimSignal', () => {
  it('POSTs to {base}/api/v1/signals/{id}/claim with no body, and a 200 is ok', async () => {
    const fetch = jest.fn().mockResolvedValue(returned(200, { signalId: ID, claim: { state: 'mine' } }));

    const result = await claimSignal({ fetch, baseUrl: `${BASE}/`, signalId: ID });

    expect(result).toEqual({ ok: true });
    expect(fetch).toHaveBeenCalledTimes(1);
    const [url, init] = fetch.mock.calls[0];
    expect(url).toBe(`${BASE}/api/v1/signals/${ID}/claim`);
    expect(init.method).toBe('POST');
    expect(init.body).toBeUndefined();
  });

  const cases: Array<[string, number, string | null, string]> = [
    ['401', 401, null, CLAIM_SIGN_IN_MESSAGE],
    ['403 INTAKE_FORBIDDEN', 403, 'INTAKE_FORBIDDEN', CLAIM_FORBIDDEN_MESSAGE],
    ['403 caller_unresolved', 403, 'sdap.access.deny.caller_unresolved', CLAIM_FORBIDDEN_MESSAGE],
    ['404 record_unavailable', 404, 'sdap.access.deny.record_unavailable', CLAIM_NOT_FOUND_MESSAGE],
    ['409 INTAKE_ALREADY_CLAIMED', 409, 'INTAKE_ALREADY_CLAIMED', CLAIM_ALREADY_CLAIMED_MESSAGE],
    ['409 INTAKE_RUN_WRONG_STATE', 409, 'INTAKE_RUN_WRONG_STATE', CLAIM_WRONG_STATE_MESSAGE],
    ['409 other', 409, 'SOMETHING_ELSE', CLAIM_WRONG_STATE_MESSAGE],
    ['503 INTAKE_DISABLED', 503, 'INTAKE_DISABLED', CLAIM_DISABLED_MESSAGE],
    ['503 INTAKE_UNAVAILABLE', 503, 'INTAKE_UNAVAILABLE', CLAIM_UNAVAILABLE_MESSAGE],
    ['503 access_unavailable', 503, 'ontology.signal.access_unavailable', CLAIM_UNAVAILABLE_MESSAGE],
    ['500', 500, null, CLAIM_UNAVAILABLE_MESSAGE],
  ];

  it.each(cases)(
    'a THROWN ApiError (%s) -> its fixed sentence, never the server detail',
    async (_n, status, reason, message) => {
      const fetch = jest
        .fn()
        .mockRejectedValue(thrownApi(status, { reasonCode: reason, detail: 'record Acme-123 secret' }));

      const result = await claimSignal({ fetch, baseUrl: BASE, signalId: ID });

      expect(result).toEqual({ ok: false, message });
    }
  );

  it.each(cases)('a RETURNED non-2xx (%s) -> the same sentence', async (_n, status, reason, message) => {
    const fetch = jest
      .fn()
      .mockResolvedValue(returned(status, { reasonCode: reason, detail: 'record Acme-123 secret' }));

    const result = await claimSignal({ fetch, baseUrl: BASE, signalId: ID });

    expect(result).toEqual({ ok: false, message });
  });

  it('the 403 and 404 sentences name no cause the status cannot establish (a reader without Write, a caller with no linked contact)', () => {
    // The uniform 404 covers "gone" and "readable but not changeable"; the 403 covers team membership and contact resolution alike.
    expect(CLAIM_NOT_FOUND_MESSAGE).toBe("This item isn't available for you to claim.");
    expect(CLAIM_FORBIDDEN_MESSAGE).toBe("You can't claim this item.");
  });

  it('a returned non-2xx with an unreadable body is mapped by its status alone', async () => {
    const fetch = jest.fn().mockResolvedValue(returned(409));

    expect(await claimSignal({ fetch, baseUrl: BASE, signalId: ID })).toEqual({
      ok: false,
      message: CLAIM_WRONG_STATE_MESSAGE,
    });
  });

  it('an AuthError is the sign-in sentence; a network failure is the generic one; neither throws', async () => {
    const auth = await claimSignal({ fetch: jest.fn().mockRejectedValue(thrownAuth()), baseUrl: BASE, signalId: ID });
    const net = await claimSignal({
      fetch: jest.fn().mockRejectedValue(new TypeError('Failed to fetch')),
      baseUrl: BASE,
      signalId: ID,
    });

    expect(auth).toEqual({ ok: false, message: CLAIM_SIGN_IN_MESSAGE });
    expect(net).toEqual({ ok: false, message: CLAIM_UNAVAILABLE_MESSAGE });
  });

  it('logs the id, status and reason code only (ADR-015)', async () => {
    const fetch = jest
      .fn()
      .mockRejectedValue(thrownApi(409, { reasonCode: 'INTAKE_ALREADY_CLAIMED', detail: 'Pat Doe' }));

    await claimSignal({ fetch, baseUrl: BASE, signalId: ID });

    const logged = JSON.stringify((console.warn as jest.Mock).mock.calls);
    expect(logged).toContain(ID);
    expect(logged).toContain('INTAKE_ALREADY_CLAIMED');
    expect(logged).not.toContain('Pat Doe');
  });
});

describe('both services claim through it', () => {
  it('the Worklist service POSTs to the claim route', async () => {
    const fetch = jest.fn().mockResolvedValue(returned(200, { signalId: ID }));

    const result = await createWorklistService({ fetch, baseUrl: BASE }).claim!(ID);

    expect(result).toEqual({ ok: true });
    expect(fetch).toHaveBeenCalledWith(
      `${BASE}/api/v1/signals/${ID}/claim`,
      expect.objectContaining({ method: 'POST' })
    );
  });

  it('the Decision wizard service POSTs to the claim route and maps a refusal', async () => {
    const fetch = jest.fn().mockRejectedValue(thrownApi(404, { reasonCode: 'sdap.access.deny.record_unavailable' }));

    const result = await createDecisionWizardService({ fetch, baseUrl: BASE }).claim!(ID);

    expect(result).toEqual({ ok: false, message: CLAIM_NOT_FOUND_MESSAGE });
    expect(fetch).toHaveBeenCalledWith(
      `${BASE}/api/v1/signals/${ID}/claim`,
      expect.objectContaining({ method: 'POST' })
    );
  });
});
