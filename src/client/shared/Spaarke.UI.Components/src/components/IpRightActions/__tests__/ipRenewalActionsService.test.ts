/**
 * ipRenewalActionsService.test.ts - the data side of "Close period", "Closed by mistake" and "Record true outcome"
 * (spaarke-ip-module-r1, slice S9).
 *
 *   1. Every code that the routes can answer has a text of its own. The codes are read from the server's source, so a new one fails here.
 *      No text shows a code or a word of the server's inside.
 *   2. A preview that is not the contract's shape is never a period, and never "not reported".
 *   3. The request is exactly the route's body, with the row version as it was shown.
 *   4. Which answers leave open whether the change was recorded, and which settle a request sent again.
 *   5. The change of the decision on a period: its preview, its request, its words; and the sentence about a payment under way.
 *
 * ADR-038 class: MAINTAIN - the wire contract of the routes, and the words for each refusal.
 */
import * as fs from 'fs';
import * as path from 'path';

import {
  EMPTY_RENEWAL_FORM,
  IP_RENEWAL_EARLIEST_PAID_ON,
  IP_RENEWAL_PAY_UNDER_WAY,
  IP_RENEWAL_REASON_MAX,
  IP_RENEWAL_REFERENCE_MAX,
  IP_RENEWAL_TEXT_CODES,
  buildRenewalRequest,
  commandRefusal,
  describeRenewal,
  offeredAnswers,
  paidOnProblem,
  parseRenewalView,
  readIpRenewalActionsLaunch,
  readRenewalView,
  readIsIpAdministrator,
  renewalProblemText,
  sendRenewalRequest,
  settlesRenewalRequest,
  type IIpRenewalForm,
  type IIpRenewalRequest,
} from '../ipRenewalActionsService';

const ID = '10000000-0000-4000-8000-000000000001';
const STATEMENT = '20000000-0000-4000-8000-000000000002';
/** Above 2^53: a number would lose its last digit. */
const VERSION = '9007199254740993';
const TODAY = '2027-03-10';
const BASE = 'https://bff.example.test/';

const SERVER = path.resolve(__dirname, '../../../../../../../server');
const IP = path.join(SERVER, 'api/Sprk.Bff.Api/Services/Ip');
const read = (file: string) => fs.readFileSync(file, 'utf8');

const response = (status: number, body?: unknown): Response =>
  ({
    ok: status < 300,
    status,
    json: async () => {
      if (body === undefined) throw new SyntaxError('no body');
      return body;
    },
    text: async () => (body === undefined ? '' : JSON.stringify(body)),
  }) as unknown as Response;

// ---------------------------------------------------------------------------
// The codes of the server
// ---------------------------------------------------------------------------

/** `Class.Name` -> the value of each string constant of the files, aliases followed. */
function constantsOf(files: string[]): Map<string, string> {
  const raw = new Map<string, string>();
  for (const file of files) {
    const owner = path.basename(file).split('.')[0];
    for (const [, name, value] of read(file).matchAll(/const string (\w+)\s*=\s*([^;]+);/g)) {
      raw.set(`${owner}.${name}`, value.trim());
    }
  }
  const valueOf = (key: string, owner: string): string | undefined => {
    const text = raw.get(key);
    if (text === undefined) return undefined;
    if (text.startsWith('"')) return text.slice(1, -1);
    return valueOf(text.includes('.') ? text : `${owner}.${text}`, text.split('.')[0]);
  };
  return new Map(
    [...raw.keys()].flatMap(k => (valueOf(k, k.split('.')[0]) ? [[k, valueOf(k, k.split('.')[0])!]] : []))
  );
}

/** Every code that the by-hand routes can answer, as `Class.Name`. */
function answeredCodes(sources: string): string[] {
  const own = [...sources.matchAll(/\bIpErrorCodes\.\w+/g)].map(m => m[0]);
  // A code of the writer that goes to the person as it is: `A or B => new(status, code,`, or named itself in a refusal.
  const arms = [...sources.matchAll(/((?:\w+Rules\.\w+Code(?:\s+or\s+)?)+)\s*=>\s*new\(StatusCodes\.\w+, code,/g)];
  expect(arms).toHaveLength([...sources.matchAll(/new\(StatusCodes\.\w+, code,/g)].length);
  const passed = arms.flatMap(m => m[1].split(/\s+or\s+/));
  const named = [...sources.matchAll(/new\(StatusCodes\.\w+, (\w+Rules\.\w+Code),/g)].map(m => m[1]);
  return [...new Set([...own, ...passed, ...named])];
}

const byHand = fs
  .readdirSync(IP)
  .filter(f => /^IpRenewalByHand.*\.cs$/.test(f))
  .map(f => read(path.join(IP, f)))
  .join('\n')
  .replace(/\/\/.*$/gm, '');

describe('a text for every code', () => {
  const constants = constantsOf([
    path.join(IP, 'IpErrorCodes.cs'),
    path.join(SERVER, 'shared/Spaarke.Dataverse/Ip/IpRefusalCodes.cs'),
    path.join(SERVER, 'shared/Spaarke.Rules.Data/IpRenewalCodes.cs'),
    path.join(IP, 'Renewals/IpRenewalDecisionRules.cs'),
    path.join(IP, 'Renewals/IpRenewalPeriodRules.cs'),
  ]);

  it('every code of the three routes has one', () => {
    const answered = answeredCodes(byHand);
    expect(answered.length).toBeGreaterThan(25);
    const values = answered.map(name => [name, constants.get(name)] as const);
    expect(values.filter(([, value]) => value === undefined)).toEqual([]);
    expect(values.filter(([, value]) => !IP_RENEWAL_TEXT_CODES.includes(value!))).toEqual([]);
  });

  it('the scan sees a code that is new (its control)', () => {
    const more = `${byHand}\n IpRenewalDecisionRules.ScopeOffCode => new(StatusCodes.Status409Conflict, code, "x")`;
    expect(answeredCodes(more)).toContain('IpRenewalDecisionRules.ScopeOffCode');
    expect(IP_RENEWAL_TEXT_CODES).not.toContain(constants.get('IpRenewalDecisionRules.ScopeOffCode'));
  });

  it('the codes of the filters before the routes have one', () => {
    const filters = [
      ['api/Sprk.Bff.Api/Api/Filters/IpAdministratorAuthorizationFilter.cs', 'AdministratorRequiredReasonCode'],
      ['api/Sprk.Bff.Api/Api/Filters/FinanceAuthorizationFilter.cs', 'InternalCallersOnlyReasonCode'],
      ['shared/Spaarke.Core/Auth/AuthorizationService.cs', 'SystemFailureReasonCode'],
    ].map(([file, name]) => new RegExp(`const string ${name} = "([^"]+)"`).exec(read(path.join(SERVER, file)))?.[1]);
    for (const code of filters) expect(IP_RENEWAL_TEXT_CODES).toContain(code);
  });

  it.each(IP_RENEWAL_TEXT_CODES)('%s: plain words, with a next step and nothing internal', code => {
    const { title, body } = renewalProblemText({ status: 409, code });
    expect(title).not.toBe('');
    expect(body).not.toBe('');
    expect(`${title} ${body}`).not.toMatch(
      /ip_|_|rowVersion|statementId|'\w+' |Decision Record|HTTP|\bcode\b|lease|\bW5\b/
    );
  });

  it.each([0, 400, 401, 403, 404, 405, 408, 418, 429, 500, 502])(
    'an answer %s without a code has one, and never the text of the server',
    status => {
      const text = renewalProblemText({ status, detail: "'rowVersion' must be the version" });
      expect(text.title).not.toBe('');
      expect(text.body).not.toMatch(/rowVersion/);
    }
  );

  it('a code that is not known reads like its status, never as the code', () => {
    const text = renewalProblemText({ status: 409, code: 'ip_renewal.something_new', detail: 'internal' });
    expect(`${text.title} ${text.body}`).not.toMatch(/something_new|internal/);
  });

  it('shows the sentence of the server only where it says more', () => {
    const detail =
      'The true outcome of this period is already recorded: paid on 2027-01-04. The period was not changed.';
    expect(renewalProblemText({ status: 409, code: 'ip_renewal_true_outcome_recorded', detail }).body).toBe(detail);
    expect(renewalProblemText({ status: 400, code: 'ip_renewal_correction_invalid', detail }).body).not.toBe(detail);
  });
});

describe('a promise', () => {
  it('nothing here or in the routes says that a daily check does the rest, but one sentence after a changed decision', () => {
    const here = path.resolve(__dirname, '..');
    const files = [
      ...fs
        .readdirSync(here)
        .filter(f => /\.tsx?$/.test(f))
        .map(f => path.join(here, f)),
      ...fs
        .readdirSync(IP)
        .filter(f => /^IpRenewalByHand.*\.cs$/.test(f))
        .map(f => path.join(IP, f)),
      path.join(IP, 'Engine/IpPeriodCloseRaise.cs'),
    ];
    expect(files.length).toBeGreaterThan(8);
    const sentence = 'Missing Tasks are added by the next daily check.';
    const said = (f: string) => read(f).replace(/\/\*[\s\S]*?\*\/|\/\/.*$/gm, '');
    expect(files.filter(f => said(f).includes(sentence)).map(f => path.basename(f))).toEqual(['IpRenewalActions.tsx']);
    expect(files.filter(f => /daily\s+check/i.test(said(f).replace(sentence, '')))).toEqual([]);
  });

  it('a report that does not fit the period sends an administrator to support, and anyone else to an administrator', () => {
    const problem = { status: 500, code: 'ip_renewal_mistake_not_trusted' };
    expect(renewalProblemText(problem).body).toMatch(/Ask an IP administrator/);
    const own = renewalProblemText(problem, true);
    expect(`${own.title} ${own.body}`).not.toMatch(/administrator/i);
    expect(own.body).toMatch(/Contact support/);
    expect(renewalProblemText({ status: 409, code: 'ip_change_conflict' }, true)).toEqual(
      renewalProblemText({ status: 409, code: 'ip_change_conflict' })
    );
  });
});

describe('what a refusal says of the change', () => {
  /** The server keeps its record of the change before it writes the period, so a refusal can come when that record is there. */
  it('no text says that nothing was changed, here or in the routes', () => {
    const texts = IP_RENEWAL_TEXT_CODES.map(code => renewalProblemText({ status: 409, code }).body);
    const bare = [400, 401, 403, 404, 418, 429].map(status => renewalProblemText({ status }).body);
    expect([...texts, ...bare].filter(t => /nothing (was|has been|is) changed/i.test(t))).toEqual([]);
    expect(texts.filter(t => /The period was not changed\./.test(t)).length).toBeGreaterThan(25);
    expect(byHand).not.toMatch(/nothing was changed/i);
    expect(byHand).toContain('"so the period was not changed."');
  });

  it.each(['close', 'decision'] as const)(
    'a right without one family, for %s: the words of the server, and no retry',
    action => {
      const text = renewalProblemText({ status: 409, code: 'ip_family_missing', detail: 'x' }, false, action);
      expect(byHand).toContain(`"${text.title}."`);
      expect(text.body).toBe('The period was not changed. Ask an administrator to look at it.');
      expect(settlesRenewalRequest({ status: 409, code: 'ip_family_missing' } as never)).toBe(true);
    }
  );

  it.each(['ip_renewal.busy', 'ip_renewal.lease_lost'])('%s: the same request finishes it', code => {
    expect(renewalProblemText({ status: 503, code }).body).toBe(
      'The period was not changed. Wait a moment. Send the same request again to finish it.'
    );
    expect(byHand).toContain('Wait a moment. Send the same request again to finish it.');
  });
});

it("the first date of a payment is the server's", () => {
  const [, y, m, d] = /EarliestPaidOn = new\((\d+), (\d+), (\d+)\)/.exec(byHand)!;
  expect(IP_RENEWAL_EARLIEST_PAID_ON).toBe([y, m.padStart(2, '0'), d.padStart(2, '0')].join('-'));
  const paid = (paidOn: string) => paidOnProblem({ ...EMPTY_RENEWAL_FORM, outcome: 'PAID', paidOn }, TODAY);
  expect(paid('1899-12-31')).toBe('The date must be on or after 1 January 1900.');
  expect(paid('1900-01-01')).toBeNull();
});

it('the lengths are those of the server', () => {
  const of = (file: string, name: string) =>
    Number(new RegExp(`const int ${name} = (\\d+)`).exec(read(path.join(IP, 'Renewals', file)))?.[1]);
  expect(IP_RENEWAL_REASON_MAX).toBe(of('IpRenewalDecisionInput.cs', 'ReasonMaxLength'));
  expect(IP_RENEWAL_REFERENCE_MAX).toBe(of('IpPeriodCloseRecords.cs', 'ReferenceMaxLength'));
});

// ---------------------------------------------------------------------------
// The previews
// ---------------------------------------------------------------------------

const refusal = (code: string) => ({ code, detail: 'why' });
const CLOSE_BODY = {
  period: 5,
  dueDate: '2027-03-01',
  lastPayableDate: '2027-09-01',
  outcome: 'NONE',
  rowVersion: VERSION,
  answers: [
    { outcome: 'PAID_OTHER_CHANNEL', available: true },
    { outcome: 'NOT_PAYABLE', available: false },
  ],
  refusal: null,
  closesOpenTasks: true,
};
const MISTAKE_BODY = {
  period: 5,
  dueDate: '2027-03-01',
  lastPayableDate: '2027-09-01',
  outcome: 'NOT_PAYABLE',
  paidOn: null,
  rowVersion: VERSION,
  stated: { statementId: STATEMENT, statedOn: '2027-03-05T09:00:00Z', trusted: true },
  statementRefusal: refusal('ip_renewal_mistake_already_stated'),
  answers: [
    { outcome: 'PAID', refusal: null },
    { outcome: 'PAID_OTHER_CHANNEL', refusal: null },
    { outcome: 'NOT_PAYABLE', refusal: refusal('ip_renewal_close_not_available') },
    { outcome: 'ABANDONED', refusal: refusal('ip_renewal_abandon_later_period') },
  ],
};
const UNTRUSTED_BODY = {
  ...MISTAKE_BODY,
  stated: { ...MISTAKE_BODY.stated, trusted: false },
  answers: [
    { outcome: 'PAID', refusal: refusal('ip_renewal_mistake_not_trusted') },
    { outcome: 'NOT_PAYABLE', refusal: refusal('ip_renewal_close_not_available') },
  ],
};
const form = (over: Partial<IIpRenewalForm> = {}): IIpRenewalForm => ({
  ...EMPTY_RENEWAL_FORM,
  reason: ' Wrong month ',
  ...over,
});

describe('the launch', () => {
  it('names a renewal and a command', () => {
    expect(readIpRenewalActionsLaunch({ renewalId: `{${ID.toUpperCase()}}`, action: 'mistake' })).toEqual({
      renewalId: ID,
      action: 'mistake',
    });
  });

  it.each([{ rightId: ID }, { renewalId: ID }, { renewalId: ID, action: 'pay' }])('is another one for %p', params => {
    expect(readIpRenewalActionsLaunch(params as Record<string, string>)).toBeNull();
  });

  it('names no renewal when the id is not one', () => {
    expect(readIpRenewalActionsLaunch({ renewalId: `${ID}/x`, action: 'close' })).toEqual({
      renewalId: '',
      action: 'close',
    });
  });
});

describe('the previews', () => {
  it.each([
    ['no object', null],
    ['no row version', { ...MISTAKE_BODY, rowVersion: undefined }],
    ['a row version that is a number', { ...MISTAKE_BODY, rowVersion: 12 }],
    ['no word about a report', { ...MISTAKE_BODY, stated: undefined }],
    ['a report without its id', { ...MISTAKE_BODY, stated: { trusted: true } }],
    ['a report that does not say if it can be used', { ...MISTAKE_BODY, stated: { statementId: STATEMENT } }],
    ['no word about the report being possible', { ...MISTAKE_BODY, statementRefusal: undefined }],
    ['no answers', { ...MISTAKE_BODY, answers: undefined }],
    ['an answer without its refusal', { ...MISTAKE_BODY, answers: [{ outcome: 'PAID' }] }],
  ])('%s is no period', (_, body) => {
    expect(parseRenewalView('outcome', body)).toBeNull();
    expect(parseRenewalView('mistake', body)).toBeNull();
  });

  it('offers only what is available; another refusal stays with its answer', () => {
    const close = parseRenewalView('close', CLOSE_BODY)!;
    expect(offeredAnswers(close, false).map(a => a.outcome)).toEqual(['PAID_OTHER_CHANNEL']);
    const outcome = parseRenewalView('outcome', MISTAKE_BODY)!;
    expect(offeredAnswers(outcome, false).map(a => [a.outcome, a.refusal?.code ?? null])).toEqual([
      ['PAID', null],
      ['PAID_OTHER_CHANNEL', null],
      ['ABANDONED', 'ip_renewal_abandon_later_period'],
    ]);
  });

  it("a report that can't be used refuses the ordinary way whole, and is no obstacle on the administrator's", () => {
    const view = parseRenewalView('outcome', UNTRUSTED_BODY)!;
    expect(commandRefusal('outcome', view, false)?.code).toBe('ip_renewal_mistake_not_trusted');
    expect(commandRefusal('outcome', view, true)).toBeNull();
    expect(offeredAnswers(view, true)).toEqual([{ outcome: 'PAID', refusal: null }]);
  });

  it('a command without an answer that is available is not available', () => {
    const view = parseRenewalView('close', { ...CLOSE_BODY, answers: [{ outcome: 'NOT_PAYABLE', available: false }] })!;
    expect(commandRefusal('close', view, false)?.code).toBe('ip_renewal_close_not_available');
  });
});

// ---------------------------------------------------------------------------
// The request
// ---------------------------------------------------------------------------

describe('the request', () => {
  const build = (action: 'close' | 'mistake' | 'outcome', body: unknown, given: IIpRenewalForm, admin = false) =>
    buildRenewalRequest(action, parseRenewalView(action, body), given, TODAY, admin)?.body ?? null;
  const shown = { reason: 'Wrong month', rowVersion: VERSION };

  it('is the body of its route, exactly, with the row version as shown', () => {
    expect(build('close', CLOSE_BODY, form({ outcome: 'PAID_OTHER_CHANNEL' }))).toEqual({
      outcome: 'PAID_OTHER_CHANNEL',
      ...shown,
    });
    expect(build('mistake', { ...MISTAKE_BODY, stated: null, statementRefusal: null }, form())).toEqual(shown);
    expect(
      build('outcome', MISTAKE_BODY, form({ outcome: 'PAID_OTHER_CHANNEL', paidOn: '2027-03-01', reference: 'R1' }))
    ).toEqual({
      statementId: STATEMENT,
      outcome: 'PAID_OTHER_CHANNEL',
      ...shown,
    });
    expect(build('outcome', MISTAKE_BODY, form({ outcome: 'PAID', paidOn: TODAY, reference: ' R1 ' }))).toEqual({
      statementId: STATEMENT,
      outcome: 'PAID',
      ...shown,
      paidOn: TODAY,
      reference: 'R1',
    });
  });

  it.each<[string, Partial<IIpRenewalForm>]>([
    ['no reason', { reason: '  ' }],
    ['a reason that is too long', { reason: 'x'.repeat(2001) }],
    ['no date', { paidOn: '' }],
    ['a date in the future', { paidOn: '2027-03-11' }],
    ['a date that is none', { paidOn: '2027-02-30' }],
    ['no reference', { reference: ' ' }],
    ['a reference that is too long', { reference: 'x'.repeat(101) }],
    ['no outcome', { outcome: '' }],
    ['an outcome that is refused', { outcome: 'ABANDONED' }],
    ['an outcome that is not available', { outcome: 'NOT_PAYABLE' }],
  ])('is none with %s', (_, over) => {
    const given = form({ outcome: 'PAID', paidOn: TODAY, reference: 'R1', ...over });
    expect(build('outcome', MISTAKE_BODY, given)).toBeNull();
  });

  it('is none for an answer that is not available, a command that is refused, and before a period is shown', () => {
    expect(build('close', CLOSE_BODY, form({ outcome: 'NOT_PAYABLE' }))).toBeNull();
    const closed = { ...CLOSE_BODY, refusal: refusal('ip_renewal_already_closed') };
    expect(build('close', closed, form({ outcome: 'PAID_OTHER_CHANNEL' }))).toBeNull();
    expect(build('mistake', MISTAKE_BODY, form())).toBeNull();
    expect(build('outcome', UNTRUSTED_BODY, form({ outcome: 'PAID', paidOn: TODAY, reference: 'R1' }))).toBeNull();
    expect(buildRenewalRequest('mistake', null, form(), TODAY, false)).toBeNull();
  });
});

describe('sending', () => {
  const request = (over: Partial<IIpRenewalRequest> = {}): IIpRenewalRequest => ({
    action: 'outcome',
    asAdministrator: false,
    body: { reason: 'x', rowVersion: VERSION },
    ...over,
  });

  it.each([
    [request({ action: 'close' }), `/api/ip/renewals/${ID}/close-period`],
    [request({ action: 'mistake' }), `/api/ip/renewals/${ID}/closed-by-mistake`],
    [request(), `/api/ip/renewals/${ID}/true-outcome`],
    [request({ asAdministrator: true }), `/api/ip/admin/renewals/${ID}/true-outcome`],
  ])('posts the body to its route: %#', async (given, route) => {
    const fetch = jest.fn().mockResolvedValue(response(200, { followsWithDailyCheck: true, followUp: 'not_taken' }));
    await expect(sendRenewalRequest(fetch, BASE, ID, given)).resolves.toEqual({
      outcome: 'done',
      followUp: 'not_taken',
    });
    const [url, init] = fetch.mock.calls[0];
    expect([url, init.method, init.body]).toEqual([
      `https://bff.example.test${route}`,
      'POST',
      JSON.stringify(given.body),
    ]);
  });

  it.each<[unknown, string | null]>([
    [{ followsWithDailyCheck: false, followUp: null }, null],
    [{ followsWithDailyCheck: true, followUp: 'never_planned' }, 'never_planned'],
    [{ followsWithDailyCheck: true, followUp: 'ended_not_paid' }, 'ended_not_paid'],
    [{ followsWithDailyCheck: true, followUp: 'not_confirmed' }, 'not_confirmed'],
    [{ followsWithDailyCheck: true, followUp: 'switched_off' }, 'switched_off'],
    [{ followsWithDailyCheck: true, followUp: 'task_closed' }, 'task_closed'],
    [{ followsWithDailyCheck: true, followUp: 'unassigned' }, 'unassigned'],
    [{ followsWithDailyCheck: true, followUp: 'something_new' }, 'not_confirmed'],
    [{ followsWithDailyCheck: true }, 'not_confirmed'],
    [{}, null],
    [undefined, null],
  ])('%j says of the Tasks: %s', async (body, followUp) => {
    const fetch = jest.fn().mockResolvedValue(response(200, body));
    await expect(sendRenewalRequest(fetch, BASE, ID, request())).resolves.toEqual({ outcome: 'done', followUp });
  });

  it("knows every word of the server's for it", () => {
    const all = /internal static class FollowUps\s*\{([\s\S]*?)\n {4}\}/.exec(byHand)?.[1] ?? '';
    const words = [...all.matchAll(/internal const string \w+ = "(\w+)"/g)].map(m => m[1]);
    expect(words).toEqual([
      'never_planned',
      'ended_not_paid',
      'not_taken',
      'not_confirmed',
      'switched_off',
      'task_closed',
      'unassigned',
      'missing_tasks_daily_check',
      'open_tasks_stay_open',
    ]);
  });

  const apiError = (status: number, errorCode?: string) =>
    Object.assign(new Error('x'), { name: 'ApiError', status, problemDetails: errorCode ? { errorCode } : null });

  it.each<[string, () => Promise<Response>, string]>([
    ['no connection', () => Promise.reject(new TypeError('failed')), 'unknown'],
    ['a server error without a code', () => Promise.resolve(response(502)), 'unknown'],
    ['a server error with a code that is not known', () => Promise.reject(apiError(500, 'ip_renewal.new')), 'unknown'],
    ['"could not be confirmed"', () => Promise.reject(apiError(500, 'ip_renewal_close_not_confirmed')), 'unknown'],
    ['"could not be read"', () => Promise.reject(apiError(503, 'ip_renewal_mistake_unreadable')), 'unknown'],
    ['"not available"', () => Promise.reject(apiError(503, 'ip_renewal_close_not_available')), 'refused'],
    ['"busy"', () => Promise.reject(apiError(503, 'ip_renewal.busy')), 'refused'],
    ['"changed"', () => Promise.resolve(response(409, { errorCode: 'ip_change_conflict' })), 'refused'],
    [
      'no sign-in',
      () => Promise.reject(Object.assign(new Error('x'), { name: 'AuthError', code: 'token_unavailable' })),
      'refused',
    ],
  ])('%s leaves the request %s', async (_, answer, outcome) => {
    expect((await sendRenewalRequest(jest.fn(answer), BASE, ID, request())).outcome).toBe(outcome);
  });

  it.each<[number, string | undefined, boolean]>([
    [409, 'ip_change_conflict', true],
    [409, 'ip_renewal_true_outcome_recorded', true],
    [500, 'ip_renewal_mistake_not_trusted', true],
    [503, 'ip_renewal_close_not_available', false],
    [503, 'ip_renewal.busy', false],
    [500, 'ip_check_failed', false],
    [404, 'ip_record_not_found', false],
    [403, 'ip_administrator_required', false],
    [429, undefined, false],
    [0, undefined, false],
  ])('%s %s on a repeat settles it: %s', (status, code, settles) => {
    expect(settlesRenewalRequest({ status, title: '', code })).toBe(settles);
  });

  it('asks who is an IP administrator, and never takes a failure for an answer', async () => {
    await expect(readIsIpAdministrator(jest.fn().mockResolvedValue(response(200, {})), BASE)).resolves.toBe(true);
    const no = jest.fn().mockResolvedValue(response(403, { reasonCode: 'ip_administrator_required' }));
    await expect(readIsIpAdministrator(no, BASE)).resolves.toBe(false);
    await expect(readIsIpAdministrator(jest.fn().mockResolvedValue(response(500)), BASE)).rejects.toBeDefined();
    await expect(readIsIpAdministrator(jest.fn().mockResolvedValue(response(403)), BASE)).rejects.toBeDefined();
  });
});

// ---------------------------------------------------------------------------
// The change of the decision
// ---------------------------------------------------------------------------

const answer = (decision: string, over: Record<string, unknown> = {}) => ({
  decision,
  reasonRequired: false,
  followUp: null,
  refusal: null,
  ...over,
});
const DECISION_BODY = {
  period: 5,
  dueDate: '2027-03-01',
  lastPayableDate: '2027-09-01',
  decision: 'UNDECIDED',
  decidedBy: null,
  outcome: 'NONE',
  rowVersion: VERSION,
  paymentUnderWay: false,
  instructionNotice: null,
  answers: [
    answer('PAY'),
    answer('HOLD'),
    answer('ABANDON', { reasonRequired: true, followUp: 'open_tasks_stay_open' }),
  ],
  refusal: null,
};
const decisionView = (over: Record<string, unknown> = {}) =>
  parseRenewalView('decision', { ...DECISION_BODY, ...over })!;

describe('the change of a decision', () => {
  it('is a command of the launch', () => {
    expect(readIpRenewalActionsLaunch({ renewalId: ID, action: 'decision' })).toEqual({
      renewalId: ID,
      action: 'decision',
    });
  });

  it('the members the page reads are the ones the server writes', () => {
    const source = read(path.join(IP, 'IpRenewalByHand.Decision.cs'));
    const membersOf = (record: string) =>
      new RegExp(`record ${record}\\(([\\s\\S]*?)\\);`)
        .exec(source)![1]
        .split(',')
        .map(p => p.trim().split(/\s+/).pop()!)
        .map(n => n[0].toLowerCase() + n.slice(1));
    expect(membersOf('PeriodDecisionPreview').sort()).toEqual(Object.keys(DECISION_BODY).sort());
    expect(membersOf('DecisionOption').sort()).toEqual(Object.keys(answer('PAY')).sort());
  });

  it('is read from its own route, with the row version as text', async () => {
    const fetch = jest.fn().mockResolvedValue(response(200, DECISION_BODY));
    const view = await readRenewalView(fetch, BASE, ID, 'decision');
    expect(fetch.mock.calls[0][0]).toBe(`https://bff.example.test/api/ip/renewals/${ID}/decision`);
    expect(view.rowVersion).toBe(VERSION);
    expect(view.answers.map(a => [a.outcome, a.reasonRequired])).toEqual([
      ['PAY', false],
      ['HOLD', false],
      ['ABANDON', true],
    ]);
  });

  it.each([
    ['no decision', { decision: undefined }],
    ['no word about a payment', { paymentUnderWay: undefined }],
    ['no answers', { answers: undefined }],
    ['an answer that does not say if it needs a reason', { answers: [{ decision: 'PAY', refusal: null }] }],
    ['an answer without its refusal', { answers: [{ decision: 'PAY', reasonRequired: false }] }],
    ['no word about a refusal', { refusal: undefined }],
    ['a row version that is a number', { rowVersion: 12 }],
  ])('%s is no period', (_, over) => {
    expect(parseRenewalView('decision', { ...DECISION_BODY, ...over })).toBeNull();
  });

  it('a decision that is not known here is not offered, and nothing is said of it', () => {
    const view = decisionView({
      decision: 'LATER',
      decidedBy: 'SOMETHING',
      answers: [answer('PAY'), answer('LATER')],
    });
    expect(view.answers.map(a => a.outcome)).toEqual(['PAY']);
    expect(describeRenewal(view).filter(l => /^Decision|^Decided/.test(l))).toEqual([]);
  });

  it.each([
    ['UNDECIDED', null, ['Decision: Undecided']],
    ['PAY', 'PERSON', ['Decision: Pay', 'Decided by a person']],
    ['HOLD', 'INSTRUCTION', ['Decision: Hold', 'Decided by an instruction']],
    ['ABANDON', 'PERSON', ['Decision: Do not pay', 'Decided by a person']],
  ])('%s by %s is said in words', (decision, decidedBy, lines) => {
    const said = describeRenewal(decisionView({ decision, decidedBy }));
    expect(said.filter(l => /^Decision|^Decided/.test(l))).toEqual(lines);
    expect(said).toContain('The fee can be paid until 1 September 2027');
  });

  const build = (over: Partial<IIpRenewalForm>, body: Record<string, unknown> = {}) =>
    buildRenewalRequest('decision', decisionView(body), { ...EMPTY_RENEWAL_FORM, ...over }, TODAY, false)?.body ?? null;

  it('sends the decision and the version, and a reason only when one is given', () => {
    expect(build({ outcome: 'PAY', reason: '  ' })).toEqual({ decision: 'PAY', rowVersion: VERSION });
    expect(build({ outcome: 'HOLD', reason: ' Wait ' })).toEqual({
      decision: 'HOLD',
      rowVersion: VERSION,
      reason: 'Wait',
    });
    expect(build({ outcome: 'ABANDON', reason: 'Sold' })).toEqual({
      decision: 'ABANDON',
      rowVersion: VERSION,
      reason: 'Sold',
    });
  });

  it('is none without the reason that the chosen answer needs, or with one that is too long', () => {
    expect(build({ outcome: 'ABANDON', reason: ' ' })).toBeNull();
    expect(build({ outcome: 'PAY', reason: 'x'.repeat(IP_RENEWAL_REASON_MAX + 1) })).toBeNull();
    expect(build({ outcome: '' })).toBeNull();
  });

  it('is none for an answer that is refused, and for a period that is refused', () => {
    const answers = [answer('PAY'), answer('HOLD', { refusal: refusal('ip_renewal_payment_under_way') })];
    expect(build({ outcome: 'HOLD' }, { answers })).toBeNull();
    expect(build({ outcome: 'PAY' }, { answers })).not.toBeNull();
    expect(build({ outcome: 'PAY' }, { refusal: refusal('ip_renewal_period_not_open') })).toBeNull();
  });

  it('says what a payment under way means only while "Pay" can be chosen', () => {
    expect(decisionView({ paymentUnderWay: true }).paymentNotice).toBe(IP_RENEWAL_PAY_UNDER_WAY);
    expect(IP_RENEWAL_PAY_UNDER_WAY).toBe(
      'A payment for this period is under way. Choosing Pay records you as the person who decided; the payment goes on.'
    );
    expect(decisionView().paymentNotice).toBeNull();
    expect(decisionView({ paymentUnderWay: true, answers: [answer('HOLD')] }).paymentNotice).toBeNull();
    const refused = [answer('PAY', { refusal: refusal('ip_renewal_period_not_open') })];
    expect(decisionView({ paymentUnderWay: true, answers: refused }).paymentNotice).toBeNull();
    expect(
      decisionView({ paymentUnderWay: true, refusal: refusal('ip_renewal_period_not_open') }).paymentNotice
    ).toBeNull();
  });

  it("has its own words where a close's do not fit", () => {
    const said = IP_RENEWAL_TEXT_CODES.map(code => {
      const { title, body } = renewalProblemText({ status: 409, code }, false, 'decision');
      return `${title} ${body}`;
    });
    expect(said.filter(t => /closed by hand|was not closed|ip_|rowVersion|Decision Record/.test(t))).toEqual([]);
    for (const code of ['ip_renewal_close_design_item', 'ip_check_failed', 'ip_renewal_close_invalid']) {
      expect(renewalProblemText({ status: 409, code }, false, 'decision')).not.toEqual(
        renewalProblemText({ status: 409, code })
      );
    }
  });

  it('after a conflict it says to reload, and nothing of whether the change took place', () => {
    const text = renewalProblemText({ status: 409, code: 'ip_change_conflict' }, false, 'decision');
    expect(text).toEqual({
      title: 'The period was changed in the meantime',
      body: 'Reload it to see its decision.',
    });
    // The other commands keep theirs.
    expect(renewalProblemText({ status: 409, code: 'ip_change_conflict' }).title).toBe(
      'The renewal changed in the meantime'
    );
  });

  const send = (given: Response) =>
    sendRenewalRequest(jest.fn().mockResolvedValue(given), BASE, ID, {
      action: 'decision',
      asAdministrator: false,
      body: { decision: 'PAY', rowVersion: VERSION },
    });

  it('posts to the route of the decision', async () => {
    const fetch = jest.fn().mockResolvedValue(response(200, { alreadyRecorded: false, followUp: null }));
    await sendRenewalRequest(fetch, BASE, ID, {
      action: 'decision',
      asAdministrator: false,
      body: { decision: 'PAY', rowVersion: VERSION },
    });
    const [url, init] = fetch.mock.calls[0];
    expect([url, init.method, init.body]).toEqual([
      `https://bff.example.test/api/ip/renewals/${ID}/decision`,
      'POST',
      JSON.stringify({ decision: 'PAY', rowVersion: VERSION }),
    ]);
  });

  it.each<[Record<string, unknown>, string | null]>([
    [{ alreadyRecorded: false, followUp: 'missing_tasks_daily_check' }, 'missing_tasks_daily_check'],
    [{ alreadyRecorded: false, followUp: 'open_tasks_stay_open' }, 'open_tasks_stay_open'],
    [{ alreadyRecorded: true, followUp: null }, null],
    [{ alreadyRecorded: false, followUp: 'something_new' }, null],
  ])('%j is done', async (body, followUp) => {
    await expect(send(response(200, body))).resolves.toEqual({ outcome: 'done', followUp });
  });

  it('an answer that is not confirmed leaves the request open', async () => {
    const notConfirmed = response(500, { errorCode: 'ip_renewal_close_not_confirmed' });
    await expect(send(notConfirmed)).resolves.toMatchObject({ outcome: 'unknown' });
  });

  it('a state that could not be read is a refusal, and settles no earlier request', async () => {
    const unreadable = { status: 503, code: 'ip_renewal_mistake_unreadable' };
    const answered = await send(response(503, { errorCode: unreadable.code }));
    expect(answered).toMatchObject({ outcome: 'refused', problem: unreadable });
    expect(settlesRenewalRequest({ ...unreadable, title: '' })).toBe(false);
  });

  it("dates that do not fit together: the server's words, and an administrator", () => {
    const text = renewalProblemText({ status: 409, code: 'ip_renewal.dates_do_not_fit' }, false, 'decision');
    expect(byHand).toContain(`$"${text.title}, {NotChanged}"`);
    expect(text.body).toBe('The period was not changed. Ask an administrator to look at them.');
  });

  it("a decision that is not known: the server's words, and an administrator", () => {
    const text = renewalProblemText({ status: 409, code: 'ip_renewal.decision_unknown' }, false, 'decision');
    expect(byHand).toContain(`$"${text.title}, {NotChanged} Ask an administrator`);
    expect(text.body).toBe('The period was not changed. Ask an administrator to look at it.');
  });
});

describe('a payment under way at a close', () => {
  const said = 'A payment for this period is under way. Closing the period does not stop that payment.';

  it('is said as the server sends it, and not at all by a server that does not send it', () => {
    expect(parseRenewalView('close', { ...CLOSE_BODY, paymentNotice: said })!.paymentNotice).toBe(said);
    expect(parseRenewalView('close', { ...CLOSE_BODY, paymentNotice: null })!.paymentNotice).toBeNull();
    expect(parseRenewalView('close', CLOSE_BODY)!.paymentNotice).toBeNull();
  });

  it('is in the answer of the close', async () => {
    const after = 'A payment for this period was under way. Closing the period did not stop it.';
    const fetch = jest.fn().mockResolvedValue(response(200, { followUp: null, paymentNotice: after }));
    await expect(
      sendRenewalRequest(fetch, BASE, ID, { action: 'close', asAdministrator: false, body: {} })
    ).resolves.toEqual({ outcome: 'done', followUp: null, paymentNotice: after });
  });
});
