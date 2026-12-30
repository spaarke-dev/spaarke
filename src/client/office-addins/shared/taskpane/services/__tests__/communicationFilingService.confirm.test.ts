/**
 * Task 157c (157-brief decision after 157b, "Change confirms the email"): after a successful move, the Change sends the
 * status-only body `{ sprk_associationstatus: Resolved }` to the same filing route. Resolved is 100000000 — the value
 * the shared Communication components send (`ASSOCIATION_STATUS_RESOLVED`, `changeCommunicationStatusViaBff`), never a
 * guess. The answer is mapped like any filing PATCH.
 */
import {
  ASSOCIATION_STATUS_RESOLVED,
  buildConfirmBody,
  confirmCommunicationFiling,
} from '../communicationFilingService';

const mockFetch = jest.fn();
global.fetch = mockFetch;

const COMM = '{C0C0C0C0-0000-0000-0000-00000000000C}';
const request = {
  apiBaseUrl: 'https://bff',
  getAccessToken: jest.fn().mockResolvedValue('tok'),
  communicationId: COMM,
};

function respond(status: number, body?: unknown): void {
  mockFetch.mockResolvedValue({
    ok: status >= 200 && status < 300,
    status,
    json: async () => {
      if (body === undefined) throw new SyntaxError('no body');
      return body;
    },
  });
}

beforeEach(() => {
  mockFetch.mockReset();
  request.getAccessToken.mockResolvedValue('tok');
});

describe('the confirm (status-only) step', () => {
  it('Resolved is the shared components’ value, 100000000', () => {
    expect(ASSOCIATION_STATUS_RESOLVED).toBe(100000000);
  });

  it('the body is the status column only — no regarding column', () => {
    expect(buildConfirmBody()).toEqual({ sprk_associationstatus: 100000000 });
  });

  it('PATCHes /api/communications/{clean id}/filing with the status-only body', async () => {
    respond(204);
    await expect(confirmCommunicationFiling(request)).resolves.toEqual({ ok: true, documentsLeftBehind: 0 });
    expect(mockFetch).toHaveBeenCalledTimes(1);
    const [url, init] = mockFetch.mock.calls[0]!;
    expect(url).toBe('https://bff/api/communications/c0c0c0c0-0000-0000-0000-00000000000c/filing');
    expect(init.method).toBe('PATCH');
    expect(JSON.parse(init.body as string)).toEqual({ sprk_associationstatus: 100000000 });
  });

  it('200 documentsLeftBehind → ok with N', async () => {
    respond(200, { documentsLeftBehind: 3 });
    await expect(confirmCommunicationFiling(request)).resolves.toEqual({ ok: true, documentsLeftBehind: 3 });
  });

  it('409 refile_unfinished → unfinished; 403 → refused; 500 → error (never ok)', async () => {
    respond(409, { status: 409, reasonCode: 'refile_unfinished' });
    await expect(confirmCommunicationFiling(request)).resolves.toEqual({ ok: false, reason: 'unfinished' });
    respond(403, { status: 403, detail: 'No.' });
    await expect(confirmCommunicationFiling(request)).resolves.toEqual({ ok: false, reason: 'refused', detail: 'No.' });
    respond(500);
    await expect(confirmCommunicationFiling(request)).resolves.toMatchObject({ ok: false, reason: 'error' });
  });
});
