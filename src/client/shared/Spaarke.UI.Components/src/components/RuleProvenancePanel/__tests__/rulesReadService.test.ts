/**
 * rulesReadService (spaarke-rules-engine-r1 task 601): the wire contract of the timeline and provenance read routes (tasks 419/420).
 *
 * Pinned:
 *  - each call GETs the contract's route, with includeProjected as asked;
 *  - a failure arrives both ways (a thrown ApiError / AuthError, a returned non-2xx Response) and a network fault is its own sentence;
 *  - a 403 and a 404 are one "not available" sentence (neither tells what exists), the family route's 503 before an IP family source
 *    exists is "not available yet", and the server's own `detail` is never shown;
 *  - every documented errorCode of the timeline and provenance routes has its own sentence (a source scan of the server's code classes,
 *    so a new server code fails here);
 *  - a 200 that is not the contract's shape is never an answer;
 *  - the reason of a left-out Task: every failure is the one answer `cannotBeShown`, and nothing of it is logged;
 *  - RULE_ASSURANCE_NOT_VERIFIED is the server's AssuranceText.NotVerified (a source scan, so the two cannot drift).
 */

import * as fs from 'fs';
import * as path from 'path';
import {
  FAMILY_NOT_AVAILABLE_YET_MESSAGE,
  FAMILY_UNAVAILABLE_CODE,
  NOT_AVAILABLE_MESSAGE,
  RULE_ASSURANCE_NOT_VERIFIED,
  createRulesReadService,
  messageForRulesRead,
} from '../rulesReadService';

const BASE = 'https://bff.example.test/';
const TASK = '10000000-0000-4000-8000-000000000001';
const RIGHT = '20000000-0000-4000-8000-000000000001';
const FAMILY = '30000000-0000-4000-8000-000000000001';
const SERVER = path.resolve(__dirname, '../../../../../../../server');

const json = (status: number, body: unknown): Response =>
  ({ ok: status >= 200 && status < 300, status, json: async () => body }) as unknown as Response;

const thrown = (name: string, extra: Record<string, unknown>): Error =>
  Object.assign(new Error('boom'), { name }, extra);

const rightBody = {
  rightId: RIGHT,
  asOf: '2026-12-21',
  includeProjected: true,
  entries: [],
  suppressedProjected: 0,
  projection: null,
  diagnostics: [],
};

beforeEach(() => jest.spyOn(console, 'warn').mockImplementation(() => undefined));
afterEach(() => jest.restoreAllMocks());

describe('rulesReadService wire contract', () => {
  it('GETs the three routes, with includeProjected as asked', async () => {
    const fetchFn = jest
      .fn()
      .mockResolvedValueOnce(json(200, { taskId: TASK, source: 'manual', sources: [] }))
      .mockResolvedValueOnce(json(200, rightBody))
      .mockResolvedValueOnce(
        json(200, {
          familyId: FAMILY,
          asOf: '2026-12-21',
          includeProjected: false,
          members: [],
          entries: [],
          diagnostics: [],
        })
      );
    const service = createRulesReadService({ fetch: fetchFn, baseUrl: BASE });

    expect((await service.getTaskProvenance(TASK)).ok).toBe(true);
    expect((await service.getRightTimeline(RIGHT, true)).ok).toBe(true);
    expect((await service.getFamilyTimeline(FAMILY, false)).ok).toBe(true);

    expect(fetchFn.mock.calls.map(c => c[0])).toEqual([
      `https://bff.example.test/api/rules/tasks/${TASK}/provenance`,
      `https://bff.example.test/api/rules/rights/${RIGHT}/timeline?includeProjected=true`,
      `https://bff.example.test/api/rules/families/${FAMILY}/timeline?includeProjected=false`,
    ]);
    fetchFn.mock.calls.forEach(c => expect(c[1].method).toBe('GET'));
  });

  it('a thrown 404 and a thrown 403 are the same "not available" sentence; the server detail is never shown', async () => {
    for (const status of [403, 404]) {
      const fetchFn = jest
        .fn()
        .mockRejectedValue(thrown('ApiError', { status, problemDetails: { detail: 'Right ACME-123 is walled' } }));
      const answer = await createRulesReadService({ fetch: fetchFn, baseUrl: BASE }).getRightTimeline(RIGHT, true);
      expect(answer).toEqual({ ok: false, status, errorCode: null, message: NOT_AVAILABLE_MESSAGE });
    }
  });

  it('the family route 503 with family_unavailable reads "not available yet", returned or thrown', async () => {
    const returned = jest.fn().mockResolvedValue(json(503, { errorCode: FAMILY_UNAVAILABLE_CODE }));
    const a = await createRulesReadService({ fetch: returned, baseUrl: BASE }).getFamilyTimeline(FAMILY, true);
    expect(a).toEqual({
      ok: false,
      status: 503,
      errorCode: FAMILY_UNAVAILABLE_CODE,
      message: FAMILY_NOT_AVAILABLE_YET_MESSAGE,
    });

    const thrower = jest
      .fn()
      .mockRejectedValue(thrown('ApiError', { status: 503, problemDetails: { errorCode: FAMILY_UNAVAILABLE_CODE } }));
    const b = await createRulesReadService({ fetch: thrower, baseUrl: BASE }).getFamilyTimeline(FAMILY, true);
    expect(b.ok).toBe(false);
    expect(b.ok === false && b.message).toBe(FAMILY_NOT_AVAILABLE_YET_MESSAGE);
  });

  it('an exhausted sign-in and a network fault are their own sentences', async () => {
    const auth = await createRulesReadService({
      fetch: jest.fn().mockRejectedValue(thrown('AuthError', {})),
      baseUrl: BASE,
    }).getTaskProvenance(TASK);
    expect(auth.ok === false && auth.status).toBe(401);
    expect(auth.ok === false && auth.message).toMatch(/sign-in/i);

    const net = await createRulesReadService({
      fetch: jest.fn().mockRejectedValue(new TypeError('Failed to fetch')),
      baseUrl: BASE,
    }).getTaskProvenance(TASK);
    expect(net.ok === false && net.status).toBeNull();
    expect(net.ok === false && net.message).toMatch(/could not be reached/);
  });

  it('a 200 that is not the contract shape is never an answer', async () => {
    const bad = [
      ['provenance', { source: 'engine' }],
      ['provenance-engine-without-stamp', { taskId: TASK, source: 'engine', sources: [] }],
      ['right', { rightId: RIGHT, entries: 'nope' }],
      ['family', { familyId: FAMILY, entries: [] }],
    ] as const;
    for (const [route, body] of bad) {
      const service = createRulesReadService({ fetch: jest.fn().mockResolvedValue(json(200, body)), baseUrl: BASE });
      const answer =
        route === 'right'
          ? await service.getRightTimeline(RIGHT, true)
          : route === 'family'
            ? await service.getFamilyTimeline(FAMILY, true)
            : await service.getTaskProvenance(TASK);
      expect(answer.ok).toBe(false);
    }
  });
});

describe('getLeftOutReason', () => {
  const task = { actionId: TASK, rightId: RIGHT, ruleKey: 'US-PAT-OA', memberKey: 'b1/respond & file' };
  const ask = (fetchFn: jest.Mock) => createRulesReadService({ fetch: fetchFn, baseUrl: BASE }).getLeftOutReason(task);

  it('GETs the route with the three keys of the Task, and gives the reason or that there is none', async () => {
    const fetchFn = jest
      .fn()
      .mockResolvedValueOnce(json(200, { state: 'shown', reason: 'Agreed <b>by phone</b>' }))
      .mockResolvedValueOnce(json(200, { state: 'none' }));

    expect(await ask(fetchFn)).toEqual({ state: 'shown', reason: 'Agreed <b>by phone</b>' });
    expect(await ask(fetchFn)).toEqual({ state: 'none' });

    expect(fetchFn.mock.calls[0][0]).toBe(
      `https://bff.example.test/api/rules/actions/${TASK}/left-out-reason?rightId=${RIGHT}&ruleKey=US-PAT-OA&memberKey=b1%2Frespond%20%26%20file`
    );
    expect(fetchFn.mock.calls[0][1].method).toBe('GET');
  });

  it.each<[string, () => jest.Mock]>([
    ['cannotBeShown', () => jest.fn().mockResolvedValue(json(200, { state: 'cannotBeShown' }))],
    ['a returned 404', () => jest.fn().mockResolvedValue(json(404, { reasonCode: 'x' }))],
    [
      'a returned 503',
      () => jest.fn().mockResolvedValue(json(503, { errorCode: 'rules.timeline.left_out_unavailable' })),
    ],
    ['a thrown 404', () => jest.fn().mockRejectedValue(thrown('ApiError', { status: 404 }))],
    ['a thrown 503', () => jest.fn().mockRejectedValue(thrown('ApiError', { status: 503 }))],
    ['an ended sign-in', () => jest.fn().mockRejectedValue(thrown('AuthError', {}))],
    ['a network fault', () => jest.fn().mockRejectedValue(new TypeError('Failed to fetch'))],
    ['a text without a reason', () => jest.fn().mockResolvedValue(json(200, { state: 'shown' }))],
    ['another shape', () => jest.fn().mockResolvedValue(json(200, null))],
  ])('%s is the same answer, and nothing is logged', async (_, fetchFn) => {
    const logs = (['log', 'info', 'warn', 'error', 'debug'] as const).map(level =>
      jest.spyOn(console, level).mockImplementation(() => undefined)
    );
    expect(await ask(fetchFn())).toEqual({ state: 'cannotBeShown' });
    logs.forEach(log => expect(log).not.toHaveBeenCalled());
  });
});

describe('rulesReadService wording', () => {
  const codesOf = (file: string, className: string): string[] => {
    const source = fs.readFileSync(file, 'utf8');
    const start = source.indexOf(`public static class ${className}`);
    expect(start).toBeGreaterThanOrEqual(0);
    const body = source.slice(start, source.indexOf('\n}', start));
    return Array.from(body.matchAll(/public const string \w+ = "([^"]+)";/g), m => m[1]);
  };

  const TIMELINE_MODELS = path.join(SERVER, 'api/Sprk.Bff.Api/Services/Rules/Timeline/TimelineModels.cs');

  /** The codes of the notes a timeline carries: each `TimelineDiagnostic` the server makes, which brings its own sentence. */
  const timelineNoteCodes = (): string[] => {
    const source = fs.readFileSync(TIMELINE_MODELS, 'utf8');
    return Array.from(
      source.matchAll(/public static TimelineDiagnostic \w+ \{ get; \} = new\(\s*TimelineCodes\.(\w+),\s*"[^"]+"\)/g),
      m => {
        const value = new RegExp(`public const string ${m[1]} = "([^"]+)";`).exec(source);
        expect(value).not.toBeNull();
        return value![1];
      }
    );
  };

  it('every documented timeline errorCode has its own sentence (source scan of TimelineCodes)', () => {
    const notes = timelineNoteCodes();
    const codes = codesOf(TIMELINE_MODELS, 'TimelineCodes').filter(code => !notes.includes(code));
    expect(codes.length).toBeGreaterThan(5);
    const withoutSentence = codes.filter(code => messageForRulesRead(500, code) === messageForRulesRead(500, null));
    expect(withoutSentence).toEqual([]);
  });

  it('only the notes that bring their own sentence are left out of that scan', () => {
    const notes = timelineNoteCodes();
    expect(notes).toContain('rules.timeline.caller_scoped_facts');
    expect(notes).toContain('rules.timeline.action_corrected');
    expect(notes).not.toContain('rules.timeline.not_found');
    expect(notes).not.toContain('rules.timeline.engine_fault');
  });

  it('every provenance errorCode the panel can get has its own sentence (source scan of ProvenanceErrors)', () => {
    const codes = codesOf(
      path.join(SERVER, 'api/Sprk.Bff.Api/Services/Rules/Provenance/ProvenanceModels.cs'),
      'ProvenanceErrors'
    )
      // The by-version report's codes belong to the admin report, not the panel.
      .filter(code => code.startsWith('rules.provenance.'));
    expect(codes.length).toBeGreaterThan(3);
    for (const code of codes) {
      expect(messageForRulesRead(500, code)).not.toBe(messageForRulesRead(500, null));
    }
  });

  it('RULE_ASSURANCE_NOT_VERIFIED is the server AssuranceText.NotVerified', () => {
    const source = fs.readFileSync(path.join(SERVER, 'shared/Spaarke.Rules/Explanation/AssuranceText.cs'), 'utf8');
    const match = /public const string NotVerified = "([^"]+)";/.exec(source);
    expect(match).not.toBeNull();
    expect(RULE_ASSURANCE_NOT_VERIFIED).toBe(match![1]);
  });

  it('never says "Missed"', () => {
    const source = fs.readFileSync(path.resolve(__dirname, '../rulesReadService.ts'), 'utf8');
    expect(source).not.toMatch(/['"`][^'"`]*\bMissed\b[^'"`]*['"`]/);
  });
});
