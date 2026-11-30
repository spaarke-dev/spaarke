/**
 * `sprk_servicerequestribbon.js` 1.0.0 - Claim / Approve / Reject on the model-driven sprk_servicerequest main form
 * (spaarke-intake-pipeline-r1 task 018, FR-11).
 *
 * The script is a classic Dataverse web resource, not a module, so the suite runs the REAL file the way the form does: it is
 * injected as a <script> into the jsdom window (top-level `var Spaarke` becomes a global), with only the platform edges
 * replaced: `Xrm` (WebApi, Navigation), `Spaarke.BffAuth` (its `authenticatedFetch` is the ONE network seam, so every request
 * the script sends is asserted as sent), `window.prompt` and the form context.
 *
 * It lives in the @spaarke/auth jest project because that is a project CI already runs that loads a web resource the same way
 * (bffAuthWebResource.test.ts) and the script's only library is Spaarke.BffAuth. (The other ribbon-script suites sit in
 * Spaarke.UI.Components/src/__tests__; moving this file there is a one-line path change.)
 *
 * Pinned (task 018 acceptance criteria):
 *  - enable rules: Claim only when the stage is Awaiting approval or Needs triage AND no claimer; Approve / Reject only when the
 *    stage is Awaiting approval; an unreadable or masked stage, or an unsaved record, hides them (fail closed);
 *  - the host is stripped of a trailing /api, so no URL is ever .../api/api/...;
 *  - Claim posts to the claim route; Approve / Reject read the worklist, the plan and post to the decision route ONCE, in that
 *    order;
 *  - the review lists every plan action exactly once, exactly one taken, confirmed true, a fresh reviewId, and no dismissal,
 *    alsoResolve, nextSteps, retry or sendChoice;
 *  - an `unfinished` review in the plan stops with the Console message and posts nothing;
 *  - Reject with a cancelled or empty reason makes no BFF call; a cancelled confirm makes none either;
 *  - every request goes through Spaarke.BffAuth.authenticatedFetch; a null token shows an error and sends nothing, and the page's
 *    own fetch is never used;
 *  - each claim and commit outcome shows its mapped notification, and the refresh cases refresh;
 *  - the script makes no Xrm.WebApi write and logs neither the rejection reason nor the approval note.
 */
import * as fs from 'fs';
import * as path from 'path';

/* eslint-disable @typescript-eslint/no-explicit-any */

const SCRIPT = path.resolve(__dirname, '../../../../solutions/webresources/sprk_servicerequestribbon.js');

const BFF = 'https://bff.example.test';
const REQUEST_ID = 'aaaaaaaa-1111-2222-3333-444444444444';
const SIGNAL_ID = 'bbbbbbbb-1111-2222-3333-444444444444';
const OTHER_SIGNAL_ID = 'cccccccc-1111-2222-3333-444444444444';
const AWAITING = 100000003;
const NEEDS_TRIAGE = 100000002;
const IN_REVIEW = 100000001;
const CLAIMER = 'dddddddd-1111-2222-3333-444444444444';

type Win = typeof window & { Spaarke?: any; Xrm?: any; prompt?: any; fetch?: any };
const win = window as Win;

const jsonResponse = (status: number, body: unknown) =>
  ({ ok: status >= 200 && status < 300, status, json: async () => body }) as unknown as Response;

const problem = (status: number, reasonCode: string) => jsonResponse(status, { status, reasonCode, detail: 'fixed' });

/** The intake approval plan exactly as the route returns it (tests/integration/contract/.../plan.200.intake-approval.json). */
const approvalPlan = (extra: Record<string, unknown> = {}) => ({
  signalId: SIGNAL_ID,
  lane: 'Decide',
  actions: [
    {
      code: 'approve-intake',
      parameters: [{ code: 'note', kind: 'TextArea', required: false }],
      excludes: ['reject-intake'],
    },
    {
      code: 'reject-intake',
      parameters: [{ code: 'reason', kind: 'TextArea', required: true }],
      excludes: ['approve-intake'],
    },
  ],
  nextSteps: [],
  dismissalReasons: [],
  unfinished: null,
  ...extra,
});

/** A worklist body with the request's Decide-lane approval item, an unrelated matter item and a Do-lane item of the request. */
const worklist = (signalIds: string[] = [SIGNAL_ID]) => ({
  set: 'lanes',
  lanes: [
    {
      lane: 'Decide',
      groups: [
        {
          core: { recordType: 'sprk_matter', recordId: 'eeeeeeee-1111-2222-3333-444444444444' },
          notFiled: false,
          items: [{ signalId: 'ffffffff-1111-2222-3333-444444444444', lane: 'Decide', status: 'Open' }],
        },
        {
          core: { recordType: 'sprk_servicerequest', recordId: REQUEST_ID.toUpperCase() },
          notFiled: false,
          items: signalIds.map(signalId => ({ signalId, lane: 'Decide', status: 'Open' })),
        },
      ],
    },
    {
      lane: 'Do',
      groups: [
        {
          core: { recordType: 'sprk_servicerequest', recordId: REQUEST_ID },
          notFiled: false,
          items: [{ signalId: '99999999-1111-2222-3333-444444444444', lane: 'Do', status: 'Open' }],
        },
      ],
    },
  ],
});

interface World {
  ribbon: any;
  authenticatedFetch: jest.Mock;
  pageFetch: jest.Mock;
  retrieveRecord: jest.Mock;
  writes: { createRecord: jest.Mock; updateRecord: jest.Mock; deleteRecord: jest.Mock; execute: jest.Mock };
  openConfirmDialog: jest.Mock;
  prompt: jest.Mock;
}

function load(envUrl: string = `${BFF}/api`): World {
  delete win.Spaarke;
  const authenticatedFetch = jest.fn();
  const pageFetch = jest.fn();
  const retrieveRecord = jest.fn();
  const writes = { createRecord: jest.fn(), updateRecord: jest.fn(), deleteRecord: jest.fn(), execute: jest.fn() };
  const openConfirmDialog = jest.fn().mockResolvedValue({ confirmed: true });
  const prompt = jest.fn();
  win.fetch = pageFetch;
  win.prompt = prompt;
  win.Xrm = {
    WebApi: {
      retrieveRecord,
      retrieveMultipleRecords: jest.fn().mockResolvedValue({
        entities: [
          {
            environmentvariabledefinitionid: 'def',
            defaultvalue: envUrl,
            environmentvariabledefinition_environmentvariablevalue: [],
          },
        ],
      }),
      ...writes,
    },
    Navigation: { openConfirmDialog, openAlertDialog: jest.fn().mockResolvedValue(undefined) },
  };
  win.Spaarke = { BffAuth: { getToken: jest.fn(), authenticatedFetch } };

  const script = document.createElement('script');
  script.textContent = fs.readFileSync(SCRIPT, 'utf8');
  document.head.appendChild(script);

  const ribbon = win.Spaarke?.ServiceRequestRibbon;
  expect(ribbon?.VERSION).toBe('1.0.0'); // the real script ran
  return { ribbon, authenticatedFetch, pageFetch, retrieveRecord, writes, openConfirmDialog, prompt };
}

function form(id: string = REQUEST_ID) {
  return {
    data: {
      entity: { getId: () => (id ? `{${id.toUpperCase()}}` : '') },
      refresh: jest.fn().mockResolvedValue(undefined),
    },
    ui: { setFormNotification: jest.fn(), clearFormNotification: jest.fn(), refreshRibbon: jest.fn() },
  };
}

/** The (text, level) pairs the form was told to show. */
const shown = (f: ReturnType<typeof form>) => f.ui.setFormNotification.mock.calls.map(c => [c[0], c[1]]);

/** The calls the script made through the helper: [method, url, parsed body]. */
const calls = (w: World) =>
  w.authenticatedFetch.mock.calls.map(c => [c[1]?.method, c[0], c[1]?.body ? JSON.parse(c[1].body) : undefined, c[2]]);

/** Routes the helper by method and URL path: unspecified routes answer 500. */
function route(w: World, answers: Record<string, Response | null>) {
  w.authenticatedFetch.mockImplementation(async (url: string, init: { method: string }) => {
    const key = `${init.method} ${url.replace(BFF, '')}`;
    return key in answers ? answers[key] : problem(500, 'unexpected-route');
  });
}

const CLAIM = `POST /api/v1/intake/requests/${REQUEST_ID}/claim`;
const WORKLIST = 'GET /api/v1/signals/worklist';
const planOf = (id: string) => `GET /api/v1/signals/${id}/decision-plan`;
const decisionOf = (id: string) => `POST /api/v1/signals/${id}/decision`;

let consoleSpies: jest.SpyInstance[];
beforeEach(() => {
  consoleSpies = (['log', 'info', 'warn', 'error'] as const).map(m =>
    jest.spyOn(console, m).mockImplementation(() => undefined)
  );
});
afterEach(() => {
  consoleSpies.forEach(s => s.mockRestore());
});

describe('base URL (host only)', () => {
  it.each([
    ['https://bff.example.test/api', BFF],
    ['https://bff.example.test/api/', BFF],
    ['https://bff.example.test/', BFF],
    ['https://bff.example.test', BFF],
    ['  https://bff.example.test/API  ', BFF],
    ['https://bff.example.test/apis', 'https://bff.example.test/apis'],
    [null, ''],
  ])('normalizeBaseUrl(%p) is %p', (raw, expected) => {
    expect(load().ribbon.normalizeBaseUrl(raw)).toBe(expected);
  });

  it('claim never builds an /api/api URL when the environment variable ends in /api', async () => {
    const w = load(`${BFF}/api`);
    route(w, { [CLAIM]: jsonResponse(200, { requestId: REQUEST_ID, claimed: true }) });
    await w.ribbon.claim(form());
    const urls = calls(w).map(c => c[1]);
    expect(urls).toEqual([`${BFF}/api/v1/intake/requests/${REQUEST_ID}/claim`]);
    expect(urls.join(' ')).not.toContain('/api/api');
  });
});

describe('enable rules', () => {
  const stateOf = (w: World, row: unknown) => w.retrieveRecord.mockResolvedValue(row);

  it.each([
    { name: 'Awaiting approval, nobody claimed', stage: AWAITING, claimer: null, claim: true, approve: true },
    { name: 'Needs triage, nobody claimed', stage: NEEDS_TRIAGE, claimer: null, claim: true, approve: false },
    { name: 'Awaiting approval, claimed', stage: AWAITING, claimer: CLAIMER, claim: false, approve: true },
    { name: 'Needs triage, claimed', stage: NEEDS_TRIAGE, claimer: CLAIMER, claim: false, approve: false },
    { name: 'In review', stage: IN_REVIEW, claimer: null, claim: false, approve: false },
    { name: 'Closed', stage: 100000005, claimer: null, claim: false, approve: false },
    { name: 'a masked stage (field security)', stage: undefined, claimer: null, claim: false, approve: false },
  ])('$name: Claim=$claim, Approve/Reject=$approve', async ({ stage, claimer, claim, approve }) => {
    const w = load();
    stateOf(w, { sprk_intakestage: stage, _sprk_assignedtointernal_value: claimer });
    expect(await w.ribbon.canClaim(form())).toBe(claim);
    w.ribbon._reset();
    stateOf(w, { sprk_intakestage: stage, _sprk_assignedtointernal_value: claimer });
    expect(await w.ribbon.isAwaitingApproval(form())).toBe(approve);
  });

  it('hides both commands when the row cannot be read or the record is unsaved (fail closed)', async () => {
    const w = load();
    w.retrieveRecord.mockRejectedValue(new Error('denied'));
    expect(await w.ribbon.canClaim(form())).toBe(false);
    expect(await w.ribbon.isAwaitingApproval(form())).toBe(false);
    expect(await w.ribbon.canClaim(form(''))).toBe(false);
  });

  it('asks the server once for the burst of rules, as a read of the saved row only', async () => {
    const w = load();
    w.retrieveRecord.mockResolvedValue({ sprk_intakestage: AWAITING, _sprk_assignedtointernal_value: null });
    const f = form();
    await Promise.all([w.ribbon.canClaim(f), w.ribbon.isAwaitingApproval(f)]);
    expect(w.retrieveRecord).toHaveBeenCalledTimes(1);
    expect(w.retrieveRecord).toHaveBeenCalledWith(
      'sprk_servicerequest',
      REQUEST_ID,
      '?$select=sprk_intakestage,_sprk_assignedtointernal_value'
    );
  });
});

describe('finding the approval item', () => {
  it('takes only the Decide-lane rows whose core record is this request', () => {
    const { ribbon } = load();
    expect(ribbon.candidateSignalIds(worklist([SIGNAL_ID, OTHER_SIGNAL_ID]), REQUEST_ID)).toEqual([
      SIGNAL_ID,
      OTHER_SIGNAL_ID,
    ]);
    expect(ribbon.candidateSignalIds(worklist(), `{${REQUEST_ID.toUpperCase()}}`)).toEqual([SIGNAL_ID]);
    expect(ribbon.candidateSignalIds(worklist(), '00000000-0000-0000-0000-000000000000')).toEqual([]);
    expect(ribbon.candidateSignalIds(null, REQUEST_ID)).toEqual([]);
    expect(ribbon.candidateSignalIds({ lanes: 'x' }, REQUEST_ID)).toEqual([]);
  });
});

describe('the review', () => {
  it('lists every plan action once, exactly one taken, confirmed, and nothing else', () => {
    const { ribbon } = load();
    const approve = ribbon.buildReview(approvalPlan(), 'approve-intake', { note: 'ok' }, 'rid-1');
    expect(approve).toEqual({
      reviewId: 'rid-1',
      confirmed: true,
      actions: [
        { code: 'approve-intake', taken: true, values: { note: 'ok' } },
        { code: 'reject-intake', taken: false },
      ],
    });
    const reject = ribbon.buildReview(approvalPlan(), 'reject-intake', { reason: 'no' }, 'rid-2');
    expect(reject.actions).toEqual([
      { code: 'approve-intake', taken: false },
      { code: 'reject-intake', taken: true, values: { reason: 'no' } },
    ]);
    for (const review of [approve, reject]) {
      expect(Object.keys(review).sort()).toEqual(['actions', 'confirmed', 'reviewId']);
      expect(review.actions.filter((a: { taken: boolean }) => a.taken)).toHaveLength(1);
    }
  });

  it('is null when the plan does not offer the chosen action', () => {
    const { ribbon } = load();
    expect(ribbon.buildReview({ actions: [{ code: 'something-else' }] }, 'approve-intake', {}, 'r')).toBeNull();
  });

  it('gets a fresh, well-formed id every time', () => {
    const { ribbon } = load();
    const a = ribbon.newReviewId();
    const b = ribbon.newReviewId();
    expect(a).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/);
    expect(a).not.toBe(b);
  });
});

describe('Claim outcomes', () => {
  it.each([
    [jsonResponse(200, { claimed: true }), 'You have claimed this request', 'INFO', true],
    [problem(401, 'x'), "Only the request's owning team can claim it", 'ERROR', false],
    [problem(403, 'INTAKE_FORBIDDEN'), "Only the request's owning team can claim it", 'ERROR', false],
    [problem(404, 'INTAKE_RUN_NOT_FOUND'), 'This request no longer needs a decision', 'ERROR', false],
    [problem(409, 'INTAKE_ALREADY_CLAIMED'), 'Someone else has claimed this request', 'ERROR', true],
    [problem(409, 'INTAKE_RUN_WRONG_STATE'), 'This request is no longer waiting for approval or triage', 'ERROR', true],
    [problem(503, 'INTAKE_DISABLED'), 'Intake approval is switched off right now', 'ERROR', false],
    [problem(503, 'INTAKE_UNAVAILABLE'), 'Could not reach Spaarke. Try again.', 'ERROR', false],
  ])('answer %#', async (answer, text, level, refreshes) => {
    const w = load();
    route(w, { [CLAIM]: answer });
    const f = form();
    await w.ribbon.claim(f);
    expect(shown(f)).toEqual([[text, level]]);
    expect(f.data.refresh).toHaveBeenCalledTimes(refreshes ? 1 : 0);
  });

  it('an earlier success message never clears a later error that reused the notification id', async () => {
    jest.useFakeTimers();
    try {
      const w = load();
      const f = form();
      route(w, { [CLAIM]: jsonResponse(200, {}) });
      await w.ribbon.claim(f); // INFO: its 8 s timer is pending
      route(w, { [CLAIM]: problem(409, 'INTAKE_ALREADY_CLAIMED') });
      f.ui.clearFormNotification.mockClear();
      await w.ribbon.claim(f); // ERROR replaces it (the command itself clears first)
      f.ui.clearFormNotification.mockClear();
      jest.advanceTimersByTime(9000);
      expect(f.ui.clearFormNotification).not.toHaveBeenCalled();
    } finally {
      jest.useRealTimers();
    }
  });

  it('a network failure says Could not reach Spaarke', async () => {
    const w = load();
    w.authenticatedFetch.mockRejectedValue(new TypeError('offline'));
    const f = form();
    await w.ribbon.claim(f);
    expect(shown(f)).toEqual([['Could not reach Spaarke. Try again.', 'ERROR']]);
  });
});

describe('Approve', () => {
  it('reads the worklist and the plan, then posts ONE review; refreshes on success', async () => {
    const w = load();
    w.prompt.mockReturnValue('  looks fine  ');
    route(w, {
      [WORKLIST]: jsonResponse(200, worklist()),
      [planOf(SIGNAL_ID)]: jsonResponse(200, approvalPlan()),
      [decisionOf(SIGNAL_ID)]: jsonResponse(200, { reviewId: 'x', steps: [], signals: [], warnings: [] }),
    });
    const f = form();
    await w.ribbon.approve(f);

    const made = calls(w);
    expect(made.map(c => `${c[0]} ${String(c[1]).replace(BFF, '')}`)).toEqual([
      WORKLIST,
      planOf(SIGNAL_ID),
      decisionOf(SIGNAL_ID),
    ]);
    expect(made.every(c => c[3] === BFF)).toBe(true); // the helper is told the host-only base URL
    const review = made[2][2];
    expect(Object.keys(review).sort()).toEqual(['actions', 'confirmed', 'reviewId']);
    expect(review.confirmed).toBe(true);
    expect(review.actions).toEqual([
      { code: 'approve-intake', taken: true, values: { note: 'looks fine' } },
      { code: 'reject-intake', taken: false },
    ]);
    expect(shown(f)).toEqual([['You approved this request', 'INFO']]);
    expect(f.data.refresh).toHaveBeenCalledTimes(1);
  });

  it('sends no note value when the note is left empty', async () => {
    const w = load();
    w.prompt.mockReturnValue('');
    route(w, {
      [WORKLIST]: jsonResponse(200, worklist()),
      [planOf(SIGNAL_ID)]: jsonResponse(200, approvalPlan()),
      [decisionOf(SIGNAL_ID)]: jsonResponse(200, {}),
    });
    await w.ribbon.approve(form());
    expect(calls(w)[2][2].actions[0]).toEqual({ code: 'approve-intake', taken: true, values: {} });
  });

  it('skips a request item whose plan does not offer approve-intake and uses the next one', async () => {
    const w = load();
    w.prompt.mockReturnValue('');
    route(w, {
      [WORKLIST]: jsonResponse(200, worklist([OTHER_SIGNAL_ID, SIGNAL_ID])),
      [planOf(OTHER_SIGNAL_ID)]: jsonResponse(200, { actions: [{ code: 'complete-triage' }] }),
      [planOf(SIGNAL_ID)]: jsonResponse(200, approvalPlan()),
      [decisionOf(SIGNAL_ID)]: jsonResponse(200, {}),
    });
    await w.ribbon.approve(form());
    expect(
      calls(w)
        .filter(c => c[0] === 'POST')
        .map(c => c[1])
    ).toEqual([`${BFF}/api/v1/signals/${SIGNAL_ID}/decision`]);
  });

  it('says there is no open item yet, and posts nothing, when no row offers approve-intake', async () => {
    const w = load();
    w.prompt.mockReturnValue('');
    route(w, { [WORKLIST]: jsonResponse(200, { lanes: [] }) });
    const f = form();
    await w.ribbon.approve(f);
    expect(shown(f)).toEqual([['This request has no open approval item yet. Refresh in a minute.', 'WARNING']]);
    expect(calls(w).filter(c => c[0] === 'POST')).toEqual([]);
  });

  it('stops with the Console message and posts nothing when the plan carries an unfinished review', async () => {
    const w = load();
    w.prompt.mockReturnValue('');
    route(w, {
      [WORKLIST]: jsonResponse(200, worklist()),
      [planOf(SIGNAL_ID)]: jsonResponse(
        200,
        approvalPlan({ unfinished: { reviewId: 'old', signalId: SIGNAL_ID, review: {}, failure: {} } })
      ),
    });
    const f = form();
    await w.ribbon.approve(f);
    expect(shown(f)).toEqual([
      ['A decision on this request was started but not finished. Finish it from the Spaarke Console.', 'WARNING'],
    ]);
    expect(calls(w).filter(c => c[0] === 'POST')).toEqual([]);
  });

  it('makes no call when the note prompt or the confirm dialog is cancelled', async () => {
    const w = load();
    w.prompt.mockReturnValue(null);
    await w.ribbon.approve(form());
    expect(w.authenticatedFetch).not.toHaveBeenCalled();

    w.prompt.mockReturnValue('note');
    w.openConfirmDialog.mockResolvedValue({ confirmed: false });
    await w.ribbon.approve(form());
    expect(w.authenticatedFetch).not.toHaveBeenCalled();
  });
});

describe('Reject', () => {
  const happy = (w: World) =>
    route(w, {
      [WORKLIST]: jsonResponse(200, worklist()),
      [planOf(SIGNAL_ID)]: jsonResponse(200, approvalPlan()),
      [decisionOf(SIGNAL_ID)]: jsonResponse(200, {}),
    });

  it('posts ONE review with the trimmed reason taken and approve not taken', async () => {
    const w = load();
    happy(w);
    w.prompt.mockReturnValue('  duplicate request  ');
    const f = form();
    await w.ribbon.reject(f);
    const posts = calls(w).filter(c => c[0] === 'POST');
    expect(posts).toHaveLength(1);
    expect(posts[0][2].actions).toEqual([
      { code: 'approve-intake', taken: false },
      { code: 'reject-intake', taken: true, values: { reason: 'duplicate request' } },
    ]);
    expect(shown(f)).toEqual([['You rejected this request', 'INFO']]);
  });

  it('makes no BFF call when the reason prompt is cancelled', async () => {
    const w = load();
    happy(w);
    w.prompt.mockReturnValue(null);
    const f = form();
    await w.ribbon.reject(f);
    expect(w.authenticatedFetch).not.toHaveBeenCalled();
    expect(shown(f)).toEqual([]);
  });

  it.each(['', '   ', '\n\t'])('makes no BFF call and says a reason is required for the reason %p', async reason => {
    const w = load();
    happy(w);
    w.prompt.mockReturnValue(reason);
    const f = form();
    await w.ribbon.reject(f);
    expect(w.authenticatedFetch).not.toHaveBeenCalled();
    expect(shown(f)).toEqual([['A reason is required to reject a request. Nothing was changed.', 'WARNING']]);
  });

  it('makes no BFF call when the confirm dialog is cancelled', async () => {
    const w = load();
    happy(w);
    w.prompt.mockReturnValue('a reason');
    w.openConfirmDialog.mockResolvedValue({ confirmed: false });
    await w.ribbon.reject(form());
    expect(w.authenticatedFetch).not.toHaveBeenCalled();
  });

  it('posts once for a double click', async () => {
    const w = load();
    happy(w);
    w.prompt.mockReturnValue('a reason');
    const f = form();
    await Promise.all([w.ribbon.reject(f), w.ribbon.reject(f)]);
    expect(calls(w).filter(c => c[0] === 'POST')).toHaveLength(1);
  });
});

describe('Commit outcomes', () => {
  it.each([
    [problem(403, 'x'), 'You cannot decide this request (claim it first, or you are not on its owning team)', false],
    [problem(404, 'x'), 'This approval item no longer exists', true],
    [problem(409, 'x'), 'This request was already decided or is not claimed by you', true],
    [problem(422, 'ontology.decision.record_refused'), 'Spaarke could not accept this decision', false],
    [problem(500, 'x'), 'The decision did not finish. Open the Spaarke Console to finish it.', false],
    [problem(503, 'x'), 'Could not record the decision right now. Try again.', false],
  ])('answer %#', async (answer, text, refreshes) => {
    const w = load();
    w.prompt.mockReturnValue('');
    route(w, {
      [WORKLIST]: jsonResponse(200, worklist()),
      [planOf(SIGNAL_ID)]: jsonResponse(200, approvalPlan()),
      [decisionOf(SIGNAL_ID)]: answer,
    });
    const f = form();
    await w.ribbon.approve(f);
    expect(shown(f)).toEqual([[text, 'ERROR']]);
    expect(f.data.refresh).toHaveBeenCalledTimes(refreshes ? 1 : 0);
  });

  it('a network failure on the commit reports it could not be recorded, never a success', async () => {
    const w = load();
    w.prompt.mockReturnValue('');
    w.authenticatedFetch.mockImplementation(async (url: string, init: { method: string }) => {
      if (init.method === 'POST') throw new TypeError('offline');
      return url.endsWith('/worklist') ? jsonResponse(200, worklist()) : jsonResponse(200, approvalPlan());
    });
    const f = form();
    await w.ribbon.approve(f);
    expect(shown(f)).toEqual([['Could not record the decision right now. Try again.', 'ERROR']]);
  });

  it.each([
    ['worklist', { [WORKLIST]: problem(503, 'ontology.signal.worklist_unavailable') }],
    ['plan', { [WORKLIST]: jsonResponse(200, worklist()), [planOf(SIGNAL_ID)]: problem(503, 'x') }],
  ])('a failed %s read shows a message and posts nothing', async (_name, answers) => {
    const w = load();
    w.prompt.mockReturnValue('');
    route(w, answers as Record<string, Response>);
    const f = form();
    await w.ribbon.approve(f);
    expect(shown(f)).toEqual([["Could not read this request's approval item right now. Try again.", 'ERROR']]);
    expect(calls(w).filter(c => c[0] === 'POST')).toEqual([]);
  });
});

describe('authentication', () => {
  it('shows an error and sends nothing when the helper has no token (null response)', async () => {
    const w = load();
    w.authenticatedFetch.mockResolvedValue(null);
    w.prompt.mockReturnValue('a reason');
    const f = form();
    await w.ribbon.claim(f);
    await w.ribbon.reject(f);
    expect(shown(f)).toEqual([
      ['Sign-in needed. Reload the page and try again. Nothing was changed.', 'ERROR'],
      ['Sign-in needed. Reload the page and try again. Nothing was changed.', 'ERROR'],
    ]);
    // One attempt per command (the claim; the reject's worklist read): nothing after a missing token, and the page's own
    // fetch (an anonymous or hand-authenticated call) is never used.
    expect(w.authenticatedFetch).toHaveBeenCalledTimes(2);
    expect(w.pageFetch).not.toHaveBeenCalled();
  });

  it('shows an error and makes no call when Spaarke.BffAuth is not loaded', async () => {
    const w = load();
    delete win.Spaarke.BffAuth;
    const f = form();
    await w.ribbon.claim(f);
    expect(shown(f)).toEqual([
      ['The sign-in helper for this command is not loaded on this form. Reload the page and try again.', 'ERROR'],
    ]);
    expect(w.pageFetch).not.toHaveBeenCalled();
  });

  it('asks to save first on an unsaved record and makes no call', async () => {
    const w = load();
    const f = form('');
    await w.ribbon.claim(f);
    expect(shown(f)).toEqual([['Save the request first.', 'ERROR']]);
    expect(w.authenticatedFetch).not.toHaveBeenCalled();
  });
});

describe('writes and logging', () => {
  it('writes nothing through Xrm.WebApi in any command', async () => {
    const w = load();
    w.prompt.mockReturnValue('a reason');
    route(w, {
      [CLAIM]: jsonResponse(200, {}),
      [WORKLIST]: jsonResponse(200, worklist()),
      [planOf(SIGNAL_ID)]: jsonResponse(200, approvalPlan()),
      [decisionOf(SIGNAL_ID)]: jsonResponse(200, {}),
    });
    await w.ribbon.claim(form());
    await w.ribbon.approve(form());
    await w.ribbon.reject(form());
    Object.values(w.writes).forEach(fn => expect(fn).not.toHaveBeenCalled());
  });

  it('contains no Xrm.WebApi write call in its source', () => {
    const source = fs.readFileSync(SCRIPT, 'utf8');
    expect(source).not.toMatch(
      /WebApi\s*\.\s*(createRecord|updateRecord|deleteRecord|execute|executeMultiple|online)\b/
    );
  });

  it('logs neither the rejection reason nor the approval note', async () => {
    const w = load();
    route(w, {
      [WORKLIST]: jsonResponse(200, worklist()),
      [planOf(SIGNAL_ID)]: jsonResponse(200, approvalPlan()),
      [decisionOf(SIGNAL_ID)]: problem(422, 'ontology.decision.record_refused'),
    });
    w.prompt.mockReturnValueOnce('SECRET-REASON-TEXT');
    await w.ribbon.reject(form());
    w.prompt.mockReturnValueOnce('SECRET-NOTE-TEXT');
    await w.ribbon.approve(form());
    const logged = consoleSpies
      .flatMap(s => s.mock.calls)
      .map((args: unknown[]) => args.map(a => String(a)).join(' '))
      .join('\n');
    expect(logged).not.toContain('SECRET-REASON-TEXT');
    expect(logged).not.toContain('SECRET-NOTE-TEXT');
    expect(logged).toContain('422'); // status and reason code are logged
  });
});
