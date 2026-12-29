/**
 * @jest-environment ./jest.newYorkEnvironment.js
 *
 * ipReinstatementService.test.ts - the data side of "Reinstate this right" (spaarke-ip-module-r1, task 064 slice R2).
 *
 * Runs in America/New_York: a plain date that is read as UTC midnight shows the day before there.
 *
 * Pinned:
 *   1. The request per fee answer, exactly: the fee date and its kind only where they apply; the shown period always, `null` for none
 *      found; the row version as the string of digits it came in (above 2^53).
 *   2. Negative: no request while anything is missing, a date is in the future or malformed, the stage is not one offered, or the
 *      preview was asked for another date.
 *   3. A right is lapsed by the CODE of its closed reason; Planned, Closed and Will lapse are not offered.
 *   4. The preview: its query, what the person reads, an older server (404 and 405 without a code, and nothing else).
 *   5. The answer to a reinstatement: done, refused, or unknown.
 *
 * ADR-038 class: MAINTAIN - the contract between the dialog and the two reinstatement routes.
 */
import {
  EMPTY_REINSTATE_FORM,
  REINSTATEMENT_NOT_AVAILABLE,
  REINSTATEMENT_NOT_YET,
  buildReinstatement,
  describePreview,
  feeDateProblem,
  isLapsedRight,
  previewReinstatement,
  reinstateRight,
  reinstatedOnProblem,
  reinstatementStages,
  type IIpReinstateForm,
  type IIpReinstateRequest,
  type IIpReinstatementPreview,
} from '../ipReinstatementService';
import { IpRightActionError, type IIpRightCurrent, type IIpStageChoice } from '../ipRightActionsService';

const G = (n: number) => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
const RIGHT = G(1);
const [PLANNED, PENDING, IN_FORCE, CLOSED] = [659490000, 659490001, 659490002, 659490003];
/** 2^53 + 1: as a JavaScript number it becomes ...992. */
const VERSION = '9007199254740993';
const TODAY = '2026-12-23';

const STAGES: IIpStageChoice[] = [
  { id: G(20), code: 'DRAFT', name: 'Draft', lifecycle: PLANNED, order: 10 },
  { id: G(21), code: 'FILED', name: 'Filed', lifecycle: PENDING, order: 20 },
  { id: G(22), code: 'GRANTED', name: 'Granted', lifecycle: IN_FORCE, order: 30 },
  { id: G(23), code: 'WILL_LAPSE', name: 'Expected to end', lifecycle: IN_FORCE, order: 40 },
  { id: G(29), code: 'LAPSED', name: 'Lapsed', lifecycle: CLOSED, order: 90 },
];
const OFFERED = reinstatementStages(STAGES);

const form = (over: Partial<IIpReinstateForm> = {}): IIpReinstateForm => ({
  ...EMPTY_REINSTATE_FORM,
  reinstatedOn: '2026-12-01',
  stageId: G(22),
  fee: 'NOT_APPLICABLE',
  ...over,
});
const preview = (over: Partial<IIpReinstatementPreview> = {}): IIpReinstatementPreview => ({
  reinstatedOn: '2026-12-01',
  lapsedPeriod: 5,
  dueDate: '2026-03-01',
  stillOpen: false,
  hasDesignItemRows: false,
  rowVersion: VERSION,
  ...over,
});
const COMMON = { stageId: G(22), reinstatedOn: '2026-12-01', shownLapsedPeriod: 5, rowVersion: VERSION };

const ok = (body: unknown = undefined, status = 200) =>
  ({ ok: true, status, json: async () => body, text: async () => JSON.stringify(body) }) as unknown as Response;
const failed = (status: number, body?: unknown) =>
  ({ ok: false, status, text: async () => (body === undefined ? '' : JSON.stringify(body)) }) as unknown as Response;
const named = (name: string, over: Record<string, unknown>) => Object.assign(new Error('x'), { name, ...over });

describe('the request', () => {
  it.each<[string, Partial<IIpReinstateForm>, object]>([
    ['paid', { fee: 'PAID', feeDate: '2026-11-30' }, { fee: 'PAID', feeDate: '2026-11-30' }],
    [
      'not paid, pay by',
      { fee: 'NOT_PAID', feeDate: '2027-02-01', feeDateKind: 'PAY_BY' },
      { fee: 'NOT_PAID', feeDate: '2027-02-01', feeDateKind: 'PAY_BY' },
    ],
    [
      'not paid, follow up on',
      { fee: 'NOT_PAID', feeDate: '2027-02-01', feeDateKind: 'FOLLOW_UP' },
      { fee: 'NOT_PAID', feeDate: '2027-02-01', feeDateKind: 'FOLLOW_UP' },
    ],
    ['not applicable', { fee: 'NOT_APPLICABLE' }, { fee: 'NOT_APPLICABLE' }],
    [
      'a date and kind left from another answer',
      { feeDate: '2027-02-01', feeDateKind: 'PAY_BY' },
      { fee: 'NOT_APPLICABLE' },
    ],
    [
      'a kind left from another answer',
      { fee: 'PAID', feeDate: '2026-11-30', feeDateKind: 'PAY_BY' },
      { fee: 'PAID', feeDate: '2026-11-30' },
    ],
  ])('%s: exactly these properties', (_name, answers, expected) => {
    const request = buildReinstatement(form(answers), preview(), OFFERED, TODAY);
    expect(request).toStrictEqual({ ...COMMON, ...expected });
  });

  it('sends the period null when none was found, and the row version as the digits it came in', () => {
    const request = buildReinstatement(form(), preview({ lapsedPeriod: null, dueDate: '' }), OFFERED, TODAY);
    expect(JSON.parse(JSON.stringify(request))).toStrictEqual({
      ...COMMON,
      fee: 'NOT_APPLICABLE',
      shownLapsedPeriod: null,
    });
    expect(JSON.stringify(request)).toContain(`"rowVersion":"${VERSION}"`);
  });

  it.each<[string, Partial<IIpReinstateForm>]>([
    ['no date', { reinstatedOn: '' }],
    ['a date in the future', { reinstatedOn: '2026-12-24' }],
    ['no stage', { stageId: '' }],
    ['the stage Will lapse', { stageId: G(23) }],
    ['a planned stage', { stageId: G(20) }],
    ['a closing stage', { stageId: G(29) }],
    ['no fee answer', { fee: '' }],
    ['paid without a date', { fee: 'PAID' }],
    ['paid in the future', { fee: 'PAID', feeDate: '2026-12-24' }],
    ['not paid without a date', { fee: 'NOT_PAID', feeDateKind: 'PAY_BY' }],
    ['not paid without the kind of date', { fee: 'NOT_PAID', feeDate: '2027-02-01' }],
    ['a fee date that does not exist', { fee: 'PAID', feeDate: '2026-02-30' }],
  ])('negative: %s gives no request', (_name, answers) => {
    const shown = preview({ reinstatedOn: answers.reinstatedOn ?? '2026-12-01' });
    expect(buildReinstatement(form(answers), shown, OFFERED, TODAY)).toBeNull();
  });

  it('negative: no preview, or one for another date, gives no request', () => {
    expect(buildReinstatement(form(), null, OFFERED, TODAY)).toBeNull();
    expect(buildReinstatement(form(), preview({ reinstatedOn: '2026-12-02' }), OFFERED, TODAY)).toBeNull();
  });
});

describe('dates', () => {
  it("today is allowed, tomorrow is not, for the office's decision and a paid fee; a date to pay by may come", () => {
    expect(reinstatedOnProblem(form({ reinstatedOn: TODAY }), TODAY)).toBeNull();
    expect(reinstatedOnProblem(form({ reinstatedOn: '2026-12-24' }), TODAY)).toBe("The date can't be in the future.");
    expect(feeDateProblem(form({ fee: 'PAID', feeDate: TODAY }), TODAY)).toBeNull();
    expect(feeDateProblem(form({ fee: 'PAID', feeDate: '2026-12-24' }), TODAY)).toBe(
      "The date can't be in the future."
    );
    expect(feeDateProblem(form({ fee: 'NOT_PAID', feeDate: '2027-06-01' }), TODAY)).toBeNull();
    expect(reinstatedOnProblem(form({ reinstatedOn: '0202-12-01' }), TODAY)).toMatch(/1 January 1753/);
  });

  it('the due date is shown as the day it is, also west of Greenwich', () => {
    expect(new Date('2026-03-01').getDate()).toBe(28); // the guard: this file really runs in New York
    expect(describePreview(preview())).toEqual(['Lapsed period: 5, due 1 March 2026']);
  });
});

describe('which right and which stages', () => {
  const right = (over: Partial<IIpRightCurrent>) =>
    ({ lifecycle: CLOSED, closedReason: { id: G(42), name: 'Any name' }, ...over }) as IIpRightCurrent;
  const reason = (code: string, name = 'Expired') => [{ id: G(42), code, name, nonRoutine: false }];

  it('lapsed is told by the code of the closed reason, never by its name', () => {
    expect(isLapsedRight(right({}), reason('LAPSED'))).toBe(true);
    expect(isLapsedRight(right({ closedReason: { id: G(42), name: 'Lapsed' } }), reason('EXPIRED', 'Lapsed'))).toBe(
      false
    );
  });

  it('negative: a code that was not read, or a right that is not closed, is not lapsed', () => {
    expect(isLapsedRight(right({}), [])).toBe(false);
    expect(isLapsedRight(right({}), reason(''))).toBe(false);
    expect(isLapsedRight(right({ lifecycle: IN_FORCE }), reason('LAPSED'))).toBe(false);
    expect(isLapsedRight(right({ closedReason: { id: '', name: '' } }), [{ ...reason('LAPSED')[0], id: '' }])).toBe(
      false
    );
  });

  it('offers the active stages, without Planned, Closed and the one with code WILL_LAPSE', () => {
    expect(OFFERED.map(s => s.code)).toEqual(['FILED', 'GRANTED']);
  });
});

describe('the preview', () => {
  const answer = {
    lapsedPeriod: 5,
    lapsedPeriodDueDate: '2026-03-01',
    lapsedPeriodOpen: true,
    hasDesignItemRows: true,
    rowVersion: VERSION,
  };
  const ask = (fetch: jest.Mock) => previewReinstatement(fetch, 'https://bff.test/', RIGHT, '2026-12-01');

  it('asks for the date once and reads the answer; the row version keeps every digit', async () => {
    const fetch = jest.fn(async () => ok(answer));
    expect(await ask(fetch)).toEqual(preview({ stillOpen: true, hasDesignItemRows: true }));
    expect(fetch).toHaveBeenCalledTimes(1);
    expect(fetch).toHaveBeenCalledWith(
      `https://bff.test/api/ip/rights/${RIGHT}/reinstatement?reinstatedOn=2026-12-01`,
      {
        method: 'GET',
        headers: { Accept: 'application/json' },
      }
    );
  });

  it('says what was found', () => {
    expect(describePreview(preview({ stillOpen: true }))).toEqual([
      'Lapsed period: 5, due 1 March 2026',
      'It is still open. If you reinstate the right, the renewal Task for this period will not come back.',
    ]);
    expect(describePreview(preview({ dueDate: '' }))).toEqual(['Lapsed period: 5']);
    expect(describePreview(preview({ lapsedPeriod: null, dueDate: '', hasDesignItemRows: true }))).toEqual([
      'No lapsed renewal period was found.',
      'Renewals of individual designs are not changed by this.',
    ]);
  });

  it.each([
    ['a row version that is a number', { ...answer, rowVersion: 123 }],
    ['no row version', { ...answer, rowVersion: undefined }],
    ['no lapsed period, not even null', { ...answer, lapsedPeriod: undefined }],
    ['no JSON object', 'x'],
  ])('negative: an answer with %s is not shown', async (_name, body) => {
    const err = (await ask(jest.fn(async () => ok(body))).catch(e => e)) as IpRightActionError;
    expect(err).toBeInstanceOf(IpRightActionError);
    expect(err.problem.title).toBe('The lapsed period could not be checked');
  });

  it.each([
    ['returned 404', async () => failed(404)],
    ['returned 405', async () => failed(405)],
    [
      'thrown 404 (@spaarke/auth)',
      async () => {
        throw named('ApiError', { status: 404, problemDetails: null });
      },
    ],
  ])('an older server: a %s without a code of ours says so', async (_name, reply) => {
    const err = (await ask(jest.fn(reply as () => Promise<Response>)).catch(e => e)) as IpRightActionError;
    expect(err.problem.title).toBe(REINSTATEMENT_NOT_AVAILABLE);
    expect(err.problem.detail).toBeUndefined();
  });

  it.each([
    [404, { title: 'Not found', detail: 'The record was not found.', errorCode: 'ip_record_not_found' }, 'Not found'],
    [400, undefined, 'The lapsed period could not be checked (HTTP 400)'],
    [403, { title: 'Not permitted', detail: 'You may not.' }, 'Not permitted'],
    [500, undefined, 'The lapsed period could not be checked (HTTP 500)'],
    [
      503,
      { title: 'Record not saved', detail: 'Try later.', errorCode: 'ip_reinstatement.history_unreadable' },
      'Record not saved',
    ],
  ])('must not fire: a %i that is not a missing route is never the older-server text', async (status, body, title) => {
    const err = (await ask(jest.fn(async () => failed(status, body))).catch(e => e)) as IpRightActionError;
    expect(err.problem.title).toBe(title);
    expect(err.problem.detail).toBe(body?.detail);
  });

  it('a server that says reinstating is not available yet: one plain sentence, and its code', async () => {
    const body = { title: 'Conflict', detail: 'As sent.', errorCode: 'ip_reinstatement.not_available' };
    const err = (await ask(jest.fn(async () => failed(409, body))).catch(e => e)) as IpRightActionError;
    expect(err.problem).toEqual({ status: 409, title: REINSTATEMENT_NOT_YET, code: 'ip_reinstatement.not_available' });
  });

  it('must not fire: no connection is not an older server', async () => {
    const fetch = jest.fn(async () => {
      throw new TypeError('Failed to fetch');
    });
    const err = (await ask(fetch).catch(e => e)) as IpRightActionError;
    expect(err.problem).toEqual({
      status: 0,
      title: 'The lapsed period could not be checked',
      detail: 'Failed to fetch',
    });
  });
});

describe('the answer to a reinstatement', () => {
  const request: IIpReinstateRequest = { ...COMMON, fee: 'NOT_APPLICABLE' };
  const send = (reply: () => Promise<Response>) => {
    const fetch = jest.fn(reply);
    return { fetch, answer: reinstateRight(fetch, 'https://bff.test', RIGHT, request) };
  };
  const throwing = (err: unknown) => async () => {
    throw err;
  };

  it('one POST of exactly the request', async () => {
    const { fetch, answer } = send(async () => ok(undefined, 204));
    expect(await answer).toEqual({ outcome: 'done' });
    expect(fetch).toHaveBeenCalledTimes(1);
    const [url, init] = fetch.mock.calls[0] as unknown as [string, RequestInit];
    expect(url).toBe(`https://bff.test/api/ip/rights/${RIGHT}/reinstate`);
    expect(init.method).toBe('POST');
    expect(JSON.parse(init.body as string)).toStrictEqual(request);
  });

  it.each<[string, () => Promise<Response>]>([
    ['no connection', throwing(new TypeError('Failed to fetch'))],
    ['a gateway time-out', async () => failed(504)],
    ['a request time-out', async () => failed(408)],
    [
      'a server error without a code of ours',
      async () => failed(500, { title: 'Internal Server Error', extensions: { code: 'server_error' } }),
    ],
    ['a thrown 502 (@spaarke/auth)', throwing(named('ApiError', { status: 502, problemDetails: null }))],
    [
      'the server says that it could not confirm it',
      async () => failed(500, { title: 'Record not saved', errorCode: 'ip_reinstatement.not_confirmed' }),
    ],
    [
      'the server says that it could not confirm the save',
      async () => failed(500, { title: 'Record not saved', errorCode: 'ip_save_not_confirmed' }),
    ],
  ])('unknown: %s', async (_name, reply) => {
    expect((await send(reply).answer).outcome).toBe('unknown');
  });

  it.each<[string, () => Promise<Response>]>([
    ['a 500 with a code of ours', async () => failed(500, { title: 'Record not saved', errorCode: 'ip_check_failed' })],
    [
      'a 503 with a code of ours',
      async () => failed(503, { title: 'x', errorCode: 'ip_reinstatement.history_unreadable' }),
    ],
    ['a 409', async () => failed(409, { title: 'Conflict', errorCode: 'ip_change_conflict' })],
    ['a 403 without a code', async () => failed(403, { title: 'Not permitted' })],
    ['no sign-in: the request was not carried out', throwing(named('AuthError', { code: 'no_token' }))],
  ])('refused: %s', async (_name, reply) => {
    expect((await send(reply).answer).outcome).toBe('refused');
  });
});
