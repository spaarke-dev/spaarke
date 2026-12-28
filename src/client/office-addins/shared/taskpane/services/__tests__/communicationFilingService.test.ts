/**
 * Task 157b: the Outlook Change / Clear dialog's filing client — `PATCH /api/communications/{id}/filing`.
 *
 * Bodies: Change is the move shape (`EmailDocumentFilingMirrorRoutesTests.FileUnderMatter`), plus a null of the old
 * lookup when the picked record is of another type; Clear is the review panel's Undo shape
 * (`CommunicationStatusOnlyFilingPatchTests.ClearTheFilingAsync`). Answers: 204 → ok; 200 documentsLeftBehind → ok with
 * N; 403 → refused with the server's detail; 409 refile_unfinished → unfinished; anything else → error. Never throws.
 */
import {
  buildClearBody,
  buildMoveBody,
  changeCommunicationFiling,
  clearCommunicationFiling,
  FILING_REFUSED_FALLBACK,
  patchCommunicationFiling,
} from '../communicationFilingService';

const mockFetch = jest.fn();
global.fetch = mockFetch;

const COMM = '{C0C0C0C0-0000-0000-0000-00000000000C}';
const COMM_CLEAN = 'c0c0c0c0-0000-0000-0000-00000000000c';
const OLD_MATTER = { entityType: 'sprk_matter', id: 'AAAAAAAA-0000-0000-0000-00000000000A' };
const NEW_MATTER = { entityType: 'sprk_matter', id: '{BBBBBBBB-0000-0000-0000-00000000000B}' };
const NEW_PROJECT = { entityType: 'sprk_project', id: 'dddddddd-0000-0000-0000-00000000000d' };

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

function sentBody(): Record<string, unknown> {
  return JSON.parse(mockFetch.mock.calls[0]![1].body as string) as Record<string, unknown>;
}

beforeEach(() => {
  mockFetch.mockReset();
  request.getAccessToken.mockResolvedValue('tok');
});

describe('buildMoveBody (the pinned move shape)', () => {
  it('same type: only the new lookup, bound to the canonical id', () => {
    expect(buildMoveBody(NEW_MATTER, OLD_MATTER)).toEqual({
      'sprk_RegardingMatter@odata.bind': '/sprk_matters(bbbbbbbb-0000-0000-0000-00000000000b)',
    });
  });

  // Task 157 rule 5 (owner 2026-12-15 "Server fills the type"): a cross-type move also sends the new pair id, no type
  // (updated deliberately; refileDialog.crossType.test.tsx pins both bodies).
  it('another type: the new lookup set, the old one nulled (re-filing means moving), and the new pair id', () => {
    expect(buildMoveBody(NEW_PROJECT, OLD_MATTER)).toEqual({
      'sprk_RegardingProject@odata.bind': '/sprk_projects(dddddddd-0000-0000-0000-00000000000d)',
      'sprk_RegardingMatter@odata.bind': null,
      sprk_regardingrecordid: 'dddddddd-0000-0000-0000-00000000000d',
    });
  });

  it('no current record: only the new lookup', () => {
    expect(buildMoveBody(NEW_PROJECT, null)).toEqual({
      'sprk_RegardingProject@odata.bind': '/sprk_projects(dddddddd-0000-0000-0000-00000000000d)',
    });
  });

  it('a type C is never filed to (account), or a non-GUID id → null, nothing to send', () => {
    expect(buildMoveBody({ entityType: 'account', id: NEW_PROJECT.id }, OLD_MATTER)).toBeNull();
    expect(buildMoveBody({ entityType: 'sprk_matter', id: 'not-a-guid' }, OLD_MATTER)).toBeNull();
  });

  it('never sends the pair type or a display column on a move; the pair id only on a cross-type move', () => {
    const pairColumns = (body: Record<string, unknown>) =>
      Object.keys(body).filter(k => k.toLowerCase().startsWith('sprk_regardingrecord'));
    expect(pairColumns(buildMoveBody(NEW_MATTER, OLD_MATTER)!)).toEqual([]);
    expect(pairColumns(buildMoveBody(NEW_PROJECT, OLD_MATTER)!)).toEqual(['sprk_regardingrecordid']);
  });
});

// Fix round 1 (finding 5): the body now nulls every filing of C; the whole body is pinned in
// communicationFilingService.fullClear.test.ts. These keep the per-type part.
describe('buildClearBody (every filing of C)', () => {
  it.each([
    ['sprk_matter', 'sprk_RegardingMatter'],
    ['sprk_project', 'sprk_RegardingProject'],
    ['sprk_invoice', 'sprk_RegardingInvoice'],
    ['sprk_workassignment', 'sprk_RegardingWorkAssignment'],
  ])('%s → pair id + name nulled and %s@odata.bind nulled', (entityType, navigation) => {
    expect(buildClearBody({ entityType, id: OLD_MATTER.id })).toMatchObject({
      sprk_regardingrecordid: null,
      sprk_regardingrecordname: null,
      [`${navigation}@odata.bind`]: null,
    });
  });

  it('a type C is never filed to → null', () => {
    expect(buildClearBody({ entityType: 'contact', id: OLD_MATTER.id })).toBeNull();
  });
});

describe('patchCommunicationFiling: the request', () => {
  it('PATCHes /api/communications/{clean id}/filing with the JSON body and a bearer token', async () => {
    respond(204);
    await changeCommunicationFiling(request, NEW_MATTER, OLD_MATTER);

    expect(mockFetch).toHaveBeenCalledTimes(1);
    const [url, init] = mockFetch.mock.calls[0]!;
    expect(url).toBe(`https://bff/api/communications/${COMM_CLEAN}/filing`);
    expect(init.method).toBe('PATCH');
    expect(init.headers).toMatchObject({ 'Content-Type': 'application/json', Authorization: 'Bearer tok' });
    expect(sentBody()).toEqual({
      'sprk_RegardingMatter@odata.bind': '/sprk_matters(bbbbbbbb-0000-0000-0000-00000000000b)',
    });
  });

  it('Clear sends the clear shape', async () => {
    respond(204);
    await clearCommunicationFiling(request, OLD_MATTER);
    expect(sentBody()).toEqual(buildClearBody(OLD_MATTER));
  });

  it('a target that cannot be filed to sends nothing and is an error', async () => {
    const outcome = await changeCommunicationFiling(request, { entityType: 'contact', id: NEW_PROJECT.id }, OLD_MATTER);
    expect(mockFetch).not.toHaveBeenCalled();
    expect(outcome).toMatchObject({ ok: false, reason: 'error' });
  });

  it('a communication id that is not a GUID sends nothing', async () => {
    const outcome = await patchCommunicationFiling({ ...request, communicationId: 'x' }, { a: null });
    expect(mockFetch).not.toHaveBeenCalled();
    expect(outcome).toMatchObject({ ok: false, reason: 'error' });
  });
});

describe('patchCommunicationFiling: each answer', () => {
  it('204 → ok, nothing left behind', async () => {
    respond(204);
    await expect(changeCommunicationFiling(request, NEW_MATTER, OLD_MATTER)).resolves.toEqual({
      ok: true,
      documentsLeftBehind: 0,
    });
  });

  it('200 { documentsLeftBehind: 2 } → ok with 2', async () => {
    respond(200, { documentsLeftBehind: 2 });
    await expect(clearCommunicationFiling(request, OLD_MATTER)).resolves.toEqual({ ok: true, documentsLeftBehind: 2 });
  });

  it("403 → refused with the server's ProblemDetails detail, verbatim", async () => {
    const detail = 'You need Append To on Project Beta to file this email there. Nothing was changed.';
    respond(403, {
      type: 'https://tools.ietf.org/html/rfc9110#section-15.5.4',
      title: 'Forbidden',
      status: 403,
      detail,
      reasonCode: 'child_record.denied',
    });
    await expect(changeCommunicationFiling(request, NEW_PROJECT, OLD_MATTER)).resolves.toEqual({
      ok: false,
      reason: 'refused',
      detail,
    });
  });

  it('403 without a detail → refused with the fallback text', async () => {
    respond(403);
    await expect(changeCommunicationFiling(request, NEW_PROJECT, OLD_MATTER)).resolves.toEqual({
      ok: false,
      reason: 'refused',
      detail: FILING_REFUSED_FALLBACK,
    });
  });

  it('409 reasonCode=refile_unfinished → unfinished', async () => {
    respond(409, {
      title: 'Conflict',
      status: 409,
      detail: 'was saved; refile_unfinished',
      reasonCode: 'refile_unfinished',
    });
    await expect(changeCommunicationFiling(request, NEW_MATTER, OLD_MATTER)).resolves.toEqual({
      ok: false,
      reason: 'unfinished',
    });
  });

  it('409 with another reason code → error with its detail, not unfinished', async () => {
    respond(409, { title: 'Conflict', status: 409, detail: 'Someone else changed it.', reasonCode: 'other' });
    await expect(changeCommunicationFiling(request, NEW_MATTER, OLD_MATTER)).resolves.toEqual({
      ok: false,
      reason: 'error',
      message: 'Someone else changed it.',
    });
  });

  it('404 → error (not refused) with the server detail', async () => {
    respond(404, { type: 't', title: 'Not Found', status: 404, detail: 'The record was not found.' });
    await expect(changeCommunicationFiling(request, NEW_MATTER, OLD_MATTER)).resolves.toEqual({
      ok: false,
      reason: 'error',
      message: 'The record was not found.',
    });
  });

  it('500 without a body → error with a status-aware message', async () => {
    respond(500);
    const outcome = await changeCommunicationFiling(request, NEW_MATTER, OLD_MATTER);
    expect(outcome).toMatchObject({ ok: false, reason: 'error' });
    expect((outcome as { message: string }).message).toMatch(/try again/i);
  });

  it('network failure → error, never throws', async () => {
    mockFetch.mockRejectedValue(new TypeError('Failed to fetch'));
    await expect(changeCommunicationFiling(request, NEW_MATTER, OLD_MATTER)).resolves.toMatchObject({
      ok: false,
      reason: 'error',
    });
  });
});
