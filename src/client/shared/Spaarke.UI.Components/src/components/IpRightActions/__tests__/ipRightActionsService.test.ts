/**
 * ipRightActionsService.test.ts - the "Right actions" data side (spaarke-ip-module-r1, right-actions slice).
 *
 * Pinned:
 *   1. Each change call sends exactly its route's body: PATCH to `/api/ip/rights/{id}/stage`, `/api/ip/rights/{id}/base-date` and
 *      `/api/ip/sprk_ipright/{id}/key-fields`, JSON, no If-Match (the routes read the row version themselves).
 *   2. The bodies carry only what changed, in the route's shapes (ParseChange): a lookup as a bare GUID or null, a choice as its
 *      number or null, text trimmed or null, a date as yyyy-MM-dd or null; a closing stage carries its reason.
 *   3. Negative: nothing to send gives null (no call): an unchanged form, a closing stage without a reason, a cleared filing type,
 *      a date before 1753.
 *   4. A refusal reaches the caller verbatim (ProblemDetails title, detail and ip_ code), whether the fetch throws an `ApiError`
 *      (`@spaarke/auth`) or returns a non-2xx.
 *   5. The read selects the columns the dialog shows and maps the formatted lookup names; the launch id must be a GUID.
 *
 * ADR-038 class: MAINTAIN - the contract between the dialog and the three typed BFF routes.
 */
import {
  buildBaseDateChange,
  buildKeyFieldChange,
  buildStageChange,
  changeIpRightBaseDates,
  changeIpRightKeyFields,
  changeIpRightStage,
  currentKeyFields,
  fetchIpDateSourceTypes,
  fetchIpRightStageChoices,
  filingDateWithType,
  filingDateWithTypeProblem,
  IpRightActionError,
  NO_RIGHT_NAMED,
  readIpRightActionsLaunch,
  readIpRightForActions,
  readIpRightNames,
  RIGHT_NAMES_PER_READ,
  type IIpRightCurrent,
  type IIpStageChoice,
} from '../ipRightActionsService';
import type { IDataService } from '../../../types/serviceInterfaces';

const G = (n: number) => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
const RIGHT = G(1);
const PLANNED = 659490000;
const PENDING = 659490001;
const CLOSED = 659490003;

const current = (over: Partial<IIpRightCurrent> = {}): IIpRightCurrent => ({
  id: RIGHT,
  name: 'Widget',
  ipType: 659490000,
  stage: { id: G(20), name: 'Draft' },
  lifecycle: PLANNED,
  closedReason: { id: '', name: '' },
  filingType: { id: G(10), name: 'Utility' },
  office: { id: G(2), name: 'US' },
  parent: { id: '', name: '' },
  family: { id: G(5), name: 'F' },
  applicationNumber: '16/100',
  internationalNumber: '',
  entitySize: 100000000,
  markForm: null,
  kindOfMark: null,
  register: '',
  filingDate: '',
  nationalPhaseEntryDate: '2026-02-01',
  ...over,
});

const STAGES: IIpStageChoice[] = [
  { id: G(20), code: 'DRAFT', name: 'Draft', lifecycle: PLANNED, order: 10 },
  { id: G(21), code: 'FILED', name: 'Filed', lifecycle: PENDING, order: 20 },
  { id: G(29), code: 'ABANDONED', name: 'Abandoned', lifecycle: CLOSED, order: 90 },
];

const ok = () => ({ ok: true, status: 204, text: async () => '', json: async () => ({}) }) as unknown as Response;
const failed = (status: number, body: unknown) =>
  ({
    ok: false,
    status,
    text: async () => (typeof body === 'string' ? body : JSON.stringify(body)),
  }) as unknown as Response;

describe('the bodies', () => {
  it('stage: the stage alone for an open stage; the stage and its reason for a closing one', () => {
    expect(buildStageChange(current(), { stageId: G(21), closedReasonId: '' }, STAGES)).toEqual({
      sprk_stageid: G(21),
    });
    expect(buildStageChange(current(), { stageId: G(29), closedReasonId: G(40) }, STAGES)).toEqual({
      sprk_stageid: G(29),
      sprk_closedreasonid: G(40),
    });
  });

  it('stage, negative: nothing to send for the same stage, an unknown stage, or a close without a reason', () => {
    expect(buildStageChange(current(), { stageId: G(20), closedReasonId: '' }, STAGES)).toBeNull();
    expect(buildStageChange(current(), { stageId: G(99), closedReasonId: '' }, STAGES)).toBeNull();
    expect(buildStageChange(current(), { stageId: G(29), closedReasonId: '' }, STAGES)).toBeNull();
  });

  it('dates: only the changed date, as yyyy-MM-dd, and a cleared one as null', () => {
    expect(
      buildBaseDateChange(current(), { sprk_filingdate: '2026-01-15', sprk_nationalphaseentrydate: '2026-02-01' })
    ).toEqual({
      sprk_filingdate: '2026-01-15',
    });
    expect(buildBaseDateChange(current(), { sprk_filingdate: '', sprk_nationalphaseentrydate: '' })).toEqual({
      sprk_nationalphaseentrydate: null,
    });
  });

  it('dates: an unchanged date is sent only when it is set again; an empty one never', () => {
    const held = { sprk_filingdate: '', sprk_nationalphaseentrydate: '2026-02-01' };
    expect(buildBaseDateChange(current(), held, ['sprk_nationalphaseentrydate'])).toEqual({
      sprk_nationalphaseentrydate: '2026-02-01',
    });
    expect(buildBaseDateChange(current(), held, ['sprk_filingdate'])).toBeNull();
    // Cleared after the choice was made: the clear is sent.
    expect(
      buildBaseDateChange(current(), { ...held, sprk_nationalphaseentrydate: '' }, ['sprk_nationalphaseentrydate'])
    ).toEqual({ sprk_nationalphaseentrydate: null });
  });

  it('dates, negative: nothing changed, a partial date, or a date before 1753 sends nothing', () => {
    expect(
      buildBaseDateChange(current(), { sprk_filingdate: '', sprk_nationalphaseentrydate: '2026-02-01' })
    ).toBeNull();
    expect(
      buildBaseDateChange(current(), { sprk_filingdate: '2026-1', sprk_nationalphaseentrydate: '2026-02-01' })
    ).toBeNull();
    expect(
      buildBaseDateChange(current(), { sprk_filingdate: '1752-12-31', sprk_nationalphaseentrydate: '2026-02-01' })
    ).toBeNull();
  });

  it('key fields: only what changed, in the route shapes', () => {
    const form = {
      ...currentKeyFields(current()),
      sprk_officeid: G(3).toUpperCase(),
      sprk_filingtypeid: G(11),
      sprk_parentrightid: G(30),
      sprk_applicationnumber: '  16/200 ',
      sprk_entitysize: '',
      sprk_markform: '100000002',
      sprk_register: 'Principal',
    };
    expect(buildKeyFieldChange(current(), form)).toEqual({
      sprk_officeid: G(3),
      sprk_filingtypeid: G(11),
      sprk_parentrightid: G(30),
      sprk_applicationnumber: '16/200',
      sprk_entitysize: null,
      sprk_markform: 100000002,
      sprk_register: 'Principal',
    });
  });

  it('key fields: a cleared parent and a cleared number are sent as null', () => {
    const was = current({ parent: { id: G(30), name: 'P-1' } });
    expect(
      buildKeyFieldChange(was, { ...currentKeyFields(was), sprk_parentrightid: '', sprk_applicationnumber: ' ' })
    ).toEqual({
      sprk_parentrightid: null,
      sprk_applicationnumber: null,
    });
  });

  it('key fields, negative: nothing changed, or a cleared filing type (the route refuses it), sends nothing', () => {
    expect(buildKeyFieldChange(current(), currentKeyFields(current()))).toBeNull();
    expect(buildKeyFieldChange(current(), { ...currentKeyFields(current()), sprk_filingtypeid: '' })).toBeNull();
  });
});

describe('the filing date with a filing type or parent change', () => {
  const TYPES = new Map<string, 'pct' | 'european'>([
    [G(12), 'pct'],
    [G(13), 'pct'],
    [G(14), 'european'],
    [G(15), 'european'],
  ]);
  const PCT = { loading: false, date: '2024-05-06' };
  const NOTHING = { loading: false, date: null };
  const plain = current({ filingDate: '2026-01-15' });
  const phase = current({
    filingType: { id: G(12), name: 'National stage' },
    parent: { id: G(30), name: 'P-1' },
    filingDate: '2024-01-01',
  });
  const need = (
    was: IIpRightCurrent,
    change: Partial<ReturnType<typeof currentKeyFields>>,
    pct: Parameters<typeof filingDateWithType>[3]
  ) => filingDateWithType(was, { ...currentKeyFields(was), ...change }, TYPES, pct);

  it('asks when the type enters or leaves the PCT phase routes on a right with a filing date', () => {
    expect(need(plain, { sprk_filingtypeid: G(12) }, NOTHING)).toEqual({
      kind: 'ask',
      source: 'pct',
      noneYet: true,
    });
    expect(need(plain, { sprk_filingtypeid: G(12), sprk_parentrightid: G(30) }, NOTHING)).toEqual({
      kind: 'ask',
      source: 'pct',
      noneYet: true,
    });
    expect(need(phase, { sprk_filingtypeid: G(10) }, PCT)).toEqual({
      kind: 'ask',
      source: null,
      noneYet: true,
    });
  });

  it('no filing date yet: open in every stage on a PCT phase route, elsewhere only while the right is not in an active stage', () => {
    const noneYet = (was: IIpRightCurrent, type: number, lifecycle: number | null) =>
      (need({ ...was, lifecycle }, { sprk_filingtypeid: G(type) }, NOTHING) as { noneYet?: boolean }).noneYet;
    // null: not read, so as an active one.
    const stages = [PLANNED, CLOSED, PENDING, null];
    expect(stages.map(lifecycle => noneYet(plain, 12, lifecycle))).toEqual([true, true, true, true]);
    expect(stages.map(lifecycle => noneYet(phase, 10, lifecycle))).toEqual([true, true, false, false]);

    const form = { ...currentKeyFields(plain), sprk_filingtypeid: G(12) };
    const ask = (open: boolean) => ({ kind: 'ask', source: 'pct', noneYet: open }) as const;
    expect(filingDateWithTypeProblem(ask(true), null)).toBeNull();
    expect(buildKeyFieldChange(plain, form, ask(true), null)).toEqual({
      sprk_filingtypeid: G(12),
      sprk_filingdate: null,
    });
    // An empty date is not "none yet", and where none is not offered the clear is never sent.
    expect(buildKeyFieldChange(plain, form, ask(true), '')).toBeNull();
    expect(filingDateWithTypeProblem(ask(false), null)).toBe('Give the filing date for the new filing type.');
    expect(buildKeyFieldChange(plain, form, ask(false), null)).toBeNull();
    expect(buildKeyFieldChange(plain, form, { kind: 'fromParent', source: 'pct', date: '2024-05-06' }, null)).toEqual({
      sprk_filingtypeid: G(12),
    });
  });

  it('a PCT application with a date gives it instead, for a new type or a new parent', () => {
    const shown = { kind: 'fromParent', source: 'pct', date: '2024-05-06' };
    expect(need(plain, { sprk_filingtypeid: G(12), sprk_parentrightid: G(30) }, PCT)).toEqual(shown);
    expect(need(phase, { sprk_parentrightid: G(31) }, PCT)).toEqual(shown);
    expect(need(phase, { sprk_filingtypeid: G(13) }, { loading: true, date: null })).toEqual({
      kind: 'pending',
      source: 'pct',
    });
  });

  it('a validation or unitary patent: asks on the crossing, shows the date of its European patent, and offers no date only when not active', () => {
    expect(need(plain, { sprk_filingtypeid: G(14) }, NOTHING)).toEqual({
      kind: 'ask',
      source: 'european',
      noneYet: true,
    });
    expect(need({ ...plain, lifecycle: PENDING }, { sprk_filingtypeid: G(14) }, NOTHING)).toEqual({
      kind: 'ask',
      source: 'european',
      noneYet: false,
    });
    // From a PCT phase route to a validation the date comes from elsewhere too.
    expect(need(phase, { sprk_filingtypeid: G(14) }, NOTHING)).toEqual({
      kind: 'ask',
      source: 'european',
      noneYet: true,
    });
    expect(need(plain, { sprk_filingtypeid: G(14), sprk_parentrightid: G(30) }, PCT)).toEqual({
      kind: 'fromParent',
      source: 'european',
      date: '2024-05-06',
    });
    const validation = current({ filingType: { id: G(14), name: 'Validation' }, filingDate: '2019-03-04' });
    expect(need(validation, { sprk_filingtypeid: G(15) }, NOTHING)).toEqual({ kind: 'none' });
    const loading = need(plain, { sprk_filingtypeid: G(14), sprk_parentrightid: G(30) }, { loading: true, date: null });
    expect(filingDateWithTypeProblem(loading, '')).toBe('Checking the filing date of the European patent.');
  });

  it('must not ask: no crossing, no stored filing date, no type chosen, or another field changed', () => {
    const none = { kind: 'none' };
    expect(need(plain, { sprk_filingtypeid: G(11) }, NOTHING)).toEqual(none);
    expect(need(phase, { sprk_filingtypeid: G(13) }, NOTHING)).toEqual(none);
    expect(need(phase, { sprk_register: 'X' }, NOTHING)).toEqual(none);
    expect(need(current(), { sprk_filingtypeid: G(12) }, NOTHING)).toEqual(none);
    expect(need(phase, { sprk_filingtypeid: '' }, NOTHING)).toEqual(none);
  });

  it('the asked date is sent with the change; without it, or while the parent is read, nothing is sent', () => {
    const form = { ...currentKeyFields(plain), sprk_filingtypeid: G(12) };
    const ask = { kind: 'ask', source: 'pct', noneYet: false } as const;
    expect(buildKeyFieldChange(plain, form, ask, '2024-05-06')).toEqual({
      sprk_filingtypeid: G(12),
      sprk_filingdate: '2024-05-06',
    });
    expect(buildKeyFieldChange(plain, form, ask, '')).toBeNull();
    expect(filingDateWithTypeProblem(ask, '')).toBe('Give the filing date for the new filing type.');
    expect(filingDateWithTypeProblem(ask, '1752-12-31')).toBe('A date must be on or after 1 January 1753.');
    expect(buildKeyFieldChange(plain, form, { kind: 'pending', source: 'pct' }, '2024-05-06')).toBeNull();
    expect(
      buildKeyFieldChange(plain, form, { kind: 'fromParent', source: 'pct', date: '2024-05-06' }, '2020-01-01')
    ).toEqual({
      sprk_filingtypeid: G(12),
    });
  });

  it('the filing types that take their date from the parent are read once, whatever their state', async () => {
    const retrieveMultipleRecords = jest.fn(async () => ({
      entities: [
        { sprk_ipfilingtype_refid: G(12).toUpperCase(), sprk_route: 659490002 },
        { sprk_ipfilingtype_refid: G(13), sprk_route: 659490004 },
        { sprk_ipfilingtype_refid: G(10), sprk_route: 659490000 },
        { sprk_ipfilingtype_refid: G(14), sprk_route: null },
        { sprk_ipfilingtype_refid: G(15), sprk_route: 659490005 },
        { sprk_ipfilingtype_refid: G(16), sprk_route: 659490006 },
      ],
    }));
    const types = await fetchIpDateSourceTypes({ retrieveMultipleRecords } as unknown as IDataService);
    expect([...types]).toEqual([
      [G(12), 'pct'],
      [G(13), 'pct'],
      [G(15), 'european'],
      [G(16), 'european'],
    ]);
    expect(retrieveMultipleRecords.mock.calls).toEqual([
      ['sprk_ipfilingtype_ref', '?$select=sprk_ipfilingtype_refid,sprk_route'],
    ]);
  });
});

describe('the notices of a saved key-field change', () => {
  const change = (response: Partial<Response>) =>
    changeIpRightKeyFields(async () => ({ ok: true, ...response }) as Response, 'https://bff.test', RIGHT, {
      sprk_register: 'X',
    });

  it('a 200 gives every message, verbatim and in order; a 204 gives none', async () => {
    const notices = [
      { code: 'a', message: 'First,  as sent.' },
      { code: 'b', message: 'Second.' },
    ];
    await expect(change({ status: 200, text: async () => JSON.stringify({ notices }) })).resolves.toEqual([
      'First,  as sent.',
      'Second.',
    ]);
    await expect(change({ status: 204, text: async () => '' })).resolves.toEqual([]);
  });

  it.each([
    ['not JSON', async () => '<html>'],
    ['no notices', async () => '{}'],
    ['null', async () => 'null'],
    ['notices that are no list', async () => '{"notices":"x"}'],
    ['notices without a message', async () => '{"notices":[null,{"code":"a"},{"message":" "}]}'],
    [
      'a body that fails to arrive',
      async () => {
        throw new Error('aborted');
      },
    ],
  ])('a body with %s is a saved change without notices', async (_name, text) => {
    await expect(change({ status: 200, text })).resolves.toEqual([]);
  });
});

describe('the calls', () => {
  it.each([
    ['stage', () => changeIpRightStage, `/api/ip/rights/${RIGHT}/stage`, { sprk_stageid: G(21) }],
    ['base-date', () => changeIpRightBaseDates, `/api/ip/rights/${RIGHT}/base-date`, { sprk_filingdate: null }],
    ['key-fields', () => changeIpRightKeyFields, `/api/ip/sprk_ipright/${RIGHT}/key-fields`, { sprk_register: 'X' }],
  ] as const)('%s: one PATCH of exactly the body to its route, no If-Match', async (_name, call, path, body) => {
    const fetch = jest.fn(async () => ok());
    const send = call() as unknown as (f: typeof fetch, base: string, id: string, b: unknown) => Promise<void>;
    await send(fetch, 'https://bff.test/', `{${RIGHT.toUpperCase()}}`, body);
    expect(fetch).toHaveBeenCalledTimes(1);
    const [url, init] = fetch.mock.calls[0] as unknown as [string, RequestInit];
    expect(url).toBe(`https://bff.test${path}`);
    expect(init.method).toBe('PATCH');
    expect(JSON.parse(init.body as string)).toEqual(body);
    expect(init.headers).toEqual({ 'Content-Type': 'application/json', Accept: 'application/json' });
  });

  it('a returned refusal reaches the caller verbatim: title, detail and code', async () => {
    const fetch = jest.fn(async () =>
      failed(400, {
        title: 'Invalid request',
        detail: 'Nothing was changed: the date is missing.',
        errorCode: 'ip_base_date_required',
      })
    );
    const err = await changeIpRightStage(fetch, 'https://bff.test', RIGHT, { sprk_stageid: G(21) }).catch(e => e);
    expect(err).toBeInstanceOf(IpRightActionError);
    expect((err as IpRightActionError).problem).toEqual({
      status: 400,
      title: 'Invalid request',
      detail: 'Nothing was changed: the date is missing.',
      code: 'ip_base_date_required',
    });
  });

  it('a thrown ApiError (@spaarke/auth) reaches the caller verbatim', async () => {
    const thrown = Object.assign(new Error('x'), {
      name: 'ApiError',
      status: 409,
      problemDetails: { title: 'Conflict', detail: 'The right changed.', reasonCode: 'ip_change_conflict' },
    });
    const fetch = jest.fn(async () => {
      throw thrown;
    });
    const err = (await changeIpRightKeyFields(fetch, 'https://bff.test', RIGHT, { sprk_register: 'X' }).catch(
      e => e
    )) as IpRightActionError;
    expect(err.problem).toEqual({
      status: 409,
      title: 'Conflict',
      detail: 'The right changed.',
      code: 'ip_change_conflict',
    });
  });

  const NO_ANSWER = {
    status: 0,
    title: 'The change may have been saved',
    detail: 'The server gave no answer. Reload to see the current values.',
    mayBeSaved: true,
  };
  const signIn = (code?: string) => Object.assign(new Error('Sign-in failed.'), { name: 'AuthError', code });
  const notSent = { status: 0, title: 'The change could not be sent', detail: 'Sign-in failed.' };

  it.each([
    ['no connection', new TypeError('Failed to fetch'), NO_ANSWER],
    ['a request that was stopped', Object.assign(new Error('aborted'), { name: 'AbortError' }), NO_ANSWER],
    ['a session that got no response', signIn('no_response'), NO_ANSWER],
    ['no access token', signIn('no_token'), notSent],
    ['a sign-in that has not started', signIn('not_initialized'), notSent],
    ['a sign-in that was refused each time', signIn('auth_exhausted'), notSent],
  ])('%s: the change may have been saved, unless it certainly was not carried out', async (_name, thrown, problem) => {
    const fetch = jest.fn(async () => {
      throw thrown;
    });
    const base = 'https://bff.test';
    const calls: Array<() => Promise<unknown>> = [
      () => changeIpRightStage(fetch, base, RIGHT, { sprk_stageid: G(21) }),
      () => changeIpRightBaseDates(fetch, base, RIGHT, { sprk_filingdate: null }),
      () => changeIpRightKeyFields(fetch, base, RIGHT, { sprk_register: 'X' }),
    ];
    for (const call of calls) {
      const err = (await call().catch(e => e)) as IpRightActionError;
      expect(err.problem).toEqual(problem);
      expect(err.thrown).toBe(thrown);
    }
  });

  it.each<[string, string, true | undefined]>([
    ['the server could not confirm the save', 'ip_save_not_confirmed', true],
    ['a check that failed (must not fire)', 'ip_check_failed', undefined],
  ])('%s: the words of the server, and whether it may have been saved', async (_name, errorCode, mayBeSaved) => {
    const body = { title: 'Not confirmed', detail: 'The words of the server.', errorCode };
    const base = 'https://bff.test';
    const answered = async () => failed(500, body);
    // @spaarke/auth throws for the same answer.
    const thrown = async () => {
      throw Object.assign(new Error('x'), { name: 'ApiError', status: 500, problemDetails: body });
    };
    for (const fetch of [answered, thrown]) {
      const calls: Array<() => Promise<unknown>> = [
        () => changeIpRightStage(fetch, base, RIGHT, { sprk_stageid: G(21) }),
        () => changeIpRightBaseDates(fetch, base, RIGHT, { sprk_filingdate: null }),
        () => changeIpRightKeyFields(fetch, base, RIGHT, { sprk_register: 'X' }),
      ];
      for (const call of calls) {
        const err = (await call().catch(e => e)) as IpRightActionError;
        expect(err.problem).toEqual({
          status: 500,
          title: body.title,
          detail: body.detail,
          code: errorCode,
          mayBeSaved,
        });
      }
    }
  });

  it.each([408, 500, 502, 503, 504])(
    'an HTTP %i without a code of ours: the change may have been saved, and the body is not shown',
    async status => {
      const base = 'https://bff.test';
      const answered = async () => failed(status, '<html>secret</html>');
      const thrown = async () => {
        throw Object.assign(new Error('x'), { name: 'ApiError', status });
      };
      for (const fetch of [answered, thrown]) {
        const calls: Array<() => Promise<unknown>> = [
          () => changeIpRightStage(fetch, base, RIGHT, { sprk_stageid: G(21) }),
          () => changeIpRightBaseDates(fetch, base, RIGHT, { sprk_filingdate: null }),
          () => changeIpRightKeyFields(fetch, base, RIGHT, { sprk_register: 'X' }),
        ];
        for (const call of calls) {
          const err = (await call().catch(e => e)) as IpRightActionError;
          expect(err.problem).toEqual({
            status,
            title: 'The change may have been saved',
            detail: 'The server gave no answer. Reload to see the current values.',
            mayBeSaved: true,
          });
        }
      }
    }
  );

  it('negative: a refusal whose body is not ProblemDetails gives the status alone, never the body', async () => {
    const fetch = jest.fn(async () => failed(404, '<html>secret</html>'));
    const err = (await changeIpRightBaseDates(fetch, 'https://bff.test', RIGHT, { sprk_filingdate: null }).catch(
      e => e
    )) as IpRightActionError;
    expect(err.problem).toEqual({
      status: 404,
      title: 'The change failed (HTTP 404)',
      detail: undefined,
      code: undefined,
    });
  });
});

describe('the reads', () => {
  it('reads the right with the columns the dialog shows and the formatted lookup names', async () => {
    const retrieveRecord = jest.fn(async () => ({
      sprk_name: 'Widget',
      sprk_iptype: 659490000,
      _sprk_stageid_value: G(20).toUpperCase(),
      '_sprk_stageid_value@OData.Community.Display.V1.FormattedValue': 'Draft',
      sprk_lifecycle: PLANNED,
      sprk_filingdate: '2026-01-15',
      sprk_nationalphaseentrydate: null,
      sprk_entitysize: 100000001,
    }));
    const dataService = { retrieveRecord } as unknown as IDataService;
    const right = await readIpRightForActions(dataService, RIGHT);
    const [table, id, options] = retrieveRecord.mock.calls[0] as unknown as [string, string, string];
    expect(table).toBe('sprk_ipright');
    expect(id).toBe(RIGHT);
    for (const column of [
      '_sprk_stageid_value',
      'sprk_lifecycle',
      '_sprk_filingtypeid_value',
      '_sprk_officeid_value',
      '_sprk_parentrightid_value',
      'sprk_entitysize',
      'sprk_markform',
      'sprk_kindofmark',
      'sprk_register',
      'sprk_filingdate',
      'sprk_nationalphaseentrydate',
    ]) {
      expect(options).toContain(column);
    }
    expect(right.stage).toEqual({ id: G(20), name: 'Draft' });
    expect(right.filingDate).toBe('2026-01-15');
    expect(right.nationalPhaseEntryDate).toBe('');
    expect(right.entitySize).toBe(100000001);
    expect(right.office).toEqual({ id: '', name: '' });
  });

  it('the stage list keeps closing stages (the stage route closes a right), in order', async () => {
    const dataService = {
      retrieveMultipleRecords: jest.fn(async () => ({
        entities: [
          { sprk_ipstage_refid: G(29), sprk_name: 'Abandoned', sprk_lifecycle: CLOSED, sprk_order: 90 },
          { sprk_ipstage_refid: G(20), sprk_name: 'Draft', sprk_lifecycle: PLANNED, sprk_order: 10 },
        ],
      })),
    } as unknown as IDataService;
    expect((await fetchIpRightStageChoices(dataService, 659490000)).map(s => s.name)).toEqual(['Draft', 'Abandoned']);
  });

  it('the launch id must be a GUID; anything else names no right', () => {
    expect(readIpRightActionsLaunch({ rightId: `{${RIGHT.toUpperCase()}}` })).toBe(RIGHT);
    expect(readIpRightActionsLaunch({ rightId: "x');drop" })).toBe('');
    expect(readIpRightActionsLaunch({})).toBe('');
  });
});

describe('ids are GUIDs before they reach a URL or a body (uac-r2)', () => {
  const PATH_LIKE = 'x/../../api/ip/admin/stages';
  const TRAILING = `${RIGHT}/x`;

  it.each([
    ['a path-like id', PATH_LIKE],
    ['a GUID with a trailing /x', TRAILING],
  ])('must fire: %s names no right and no call is made, on every route', async (_label, bad) => {
    expect(readIpRightActionsLaunch({ rightId: bad })).toBe('');
    const fetch = jest.fn(async () => ok());
    for (const call of [
      () => changeIpRightStage(fetch, 'https://bff.test', bad, { sprk_stageid: G(21) }),
      () => changeIpRightBaseDates(fetch, 'https://bff.test', bad, { sprk_filingdate: null }),
      () => changeIpRightKeyFields(fetch, 'https://bff.test', bad, { sprk_register: 'X' }),
    ]) {
      const err = (await call().catch(e => e)) as IpRightActionError;
      expect(err).toBeInstanceOf(IpRightActionError);
      expect(err.problem).toEqual({ status: 0, title: NO_RIGHT_NAMED });
    }
    expect(fetch).not.toHaveBeenCalled();
    const retrieveRecord = jest.fn();
    await expect(readIpRightForActions({ retrieveRecord } as unknown as IDataService, bad)).rejects.toBeInstanceOf(
      IpRightActionError
    );
    expect(retrieveRecord).not.toHaveBeenCalled();
  });

  it('must not fire: a braced upper-case GUID is accepted and normalised in the path', async () => {
    expect(readIpRightActionsLaunch({ rightId: `{${RIGHT.toUpperCase()}}` })).toBe(RIGHT);
    const fetch = jest.fn(async () => ok());
    await changeIpRightStage(fetch, 'https://bff.test', `{${RIGHT.toUpperCase()}}`, { sprk_stageid: G(21) });
    expect((fetch.mock.calls[0] as unknown as [string])[0]).toBe(`https://bff.test/api/ip/rights/${RIGHT}/stage`);
  });

  it('must fire: a body id that is not a GUID is never sent (closed reason, key-field lookups)', () => {
    expect(buildStageChange(current(), { stageId: G(29), closedReasonId: `${G(40)}/x` }, STAGES)).toBeNull();
    for (const field of ['sprk_officeid', 'sprk_filingtypeid', 'sprk_parentrightid'] as const) {
      expect(buildKeyFieldChange(current(), { ...currentKeyFields(current()), [field]: '../x' })).toBeNull();
    }
  });

  it('must not fire: braced upper-case body ids are sent bare and lower-case', () => {
    expect(
      buildKeyFieldChange(current(), { ...currentKeyFields(current()), sprk_parentrightid: `{${G(30).toUpperCase()}}` })
    ).toEqual({ sprk_parentrightid: G(30) });
  });

  it('must fire: a read row whose lookup id is not a GUID gives no id', async () => {
    const dataService = {
      retrieveRecord: jest.fn(async () => ({
        _sprk_officeid_value: '../x',
        [`_sprk_officeid_value@OData.Community.Display.V1.FormattedValue`]: 'US',
      })),
    } as unknown as IDataService;
    expect((await readIpRightForActions(dataService, RIGHT)).office).toEqual({ id: '', name: '' });
  });
});

describe('the answer of saved dates', () => {
  const answered = (status: number, raw: string) =>
    changeIpRightBaseDates(
      (async () => ({ ok: true, status, text: async () => raw })) as never,
      'https://bff.test',
      RIGHT,
      { sprk_filingdate: null }
    );

  test('the sentences verbatim and the rights with a known outcome; anything else is nothing said', async () => {
    const id = '00000000-0000-4000-8000-00000000000A';
    const rights = [{ id, outcome: 'NOT_YET' }, { id, outcome: 'OTHER' }, { id: 'x', outcome: 'FOLLOWED' }, null];
    expect(await answered(200, JSON.stringify({ rights, notices: [{ code: 'a', message: 'Said.' }] }))).toEqual({
      notices: ['Said.'],
      rights: [{ id: id.toLowerCase(), outcome: 'NOT_YET' }],
    });
    for (const [status, raw] of [
      [204, ''],
      [200, '<html>'],
      [200, 'null'],
      [200, '{"rights":7,"notices":{}}'],
    ] as Array<[number, string]>)
      expect(await answered(status, raw)).toEqual({ notices: [], rights: [] });
  });

  test('the names of many rights are read in parts, and one part that fails fails the read', async () => {
    const ids = Array.from(
      { length: RIGHT_NAMES_PER_READ + 1 },
      (_, n) => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`
    );
    const read = jest.fn(async (_: string, options: string) => ({
      entities: ids
        .filter(id => options.includes(id))
        .map(id => ({ sprk_iprightid: id.toUpperCase(), sprk_name: `N${id}` })),
    }));
    const names = await readIpRightNames({ retrieveMultipleRecords: read } as never, ids);
    expect(read).toHaveBeenCalledTimes(2);
    expect(ids.map(id => names.get(id))).toEqual(ids.map(id => `N${id}`));

    read.mockResolvedValueOnce({ entities: [] }).mockRejectedValueOnce(new Error('no'));
    await expect(readIpRightNames({ retrieveMultipleRecords: read } as never, ids)).rejects.toThrow('no');
  });
});
