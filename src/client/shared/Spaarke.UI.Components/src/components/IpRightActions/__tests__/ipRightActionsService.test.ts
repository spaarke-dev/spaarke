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
  fetchIpRightStageChoices,
  IpRightActionError,
  readIpRightActionsLaunch,
  readIpRightForActions,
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
  { id: G(20), name: 'Draft', lifecycle: PLANNED, order: 10 },
  { id: G(21), name: 'Filed', lifecycle: PENDING, order: 20 },
  { id: G(29), name: 'Abandoned', lifecycle: CLOSED, order: 90 },
];

const ok = () => ({ ok: true, status: 204, text: async () => '', json: async () => ({}) }) as unknown as Response;
const failed = (status: number, body: unknown) =>
  ({ ok: false, status, text: async () => (typeof body === 'string' ? body : JSON.stringify(body)) }) as unknown as Response;

describe('the bodies', () => {
  it('stage: the stage alone for an open stage; the stage and its reason for a closing one', () => {
    expect(buildStageChange(current(), { stageId: G(21), closedReasonId: '' }, STAGES)).toEqual({ sprk_stageid: G(21) });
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
    expect(buildBaseDateChange(current(), { sprk_filingdate: '2026-01-15', sprk_nationalphaseentrydate: '2026-02-01' })).toEqual({
      sprk_filingdate: '2026-01-15',
    });
    expect(buildBaseDateChange(current(), { sprk_filingdate: '', sprk_nationalphaseentrydate: '' })).toEqual({
      sprk_nationalphaseentrydate: null,
    });
  });

  it('dates, negative: nothing changed, a partial date, or a date before 1753 sends nothing', () => {
    expect(buildBaseDateChange(current(), { sprk_filingdate: '', sprk_nationalphaseentrydate: '2026-02-01' })).toBeNull();
    expect(buildBaseDateChange(current(), { sprk_filingdate: '2026-1', sprk_nationalphaseentrydate: '2026-02-01' })).toBeNull();
    expect(buildBaseDateChange(current(), { sprk_filingdate: '1752-12-31', sprk_nationalphaseentrydate: '2026-02-01' })).toBeNull();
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
    expect(buildKeyFieldChange(was, { ...currentKeyFields(was), sprk_parentrightid: '', sprk_applicationnumber: ' ' })).toEqual({
      sprk_parentrightid: null,
      sprk_applicationnumber: null,
    });
  });

  it('key fields, negative: nothing changed, or a cleared filing type (the route refuses it), sends nothing', () => {
    expect(buildKeyFieldChange(current(), currentKeyFields(current()))).toBeNull();
    expect(buildKeyFieldChange(current(), { ...currentKeyFields(current()), sprk_filingtypeid: '' })).toBeNull();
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
      failed(400, { title: 'Invalid request', detail: 'Nothing was changed: the date is missing.', errorCode: 'ip_base_date_required' })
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
    const err = (await changeIpRightKeyFields(fetch, 'https://bff.test', RIGHT, { sprk_register: 'X' }).catch(e => e)) as IpRightActionError;
    expect(err.problem).toEqual({ status: 409, title: 'Conflict', detail: 'The right changed.', code: 'ip_change_conflict' });
  });

  it('negative: a body that is not ProblemDetails gives the status alone, never the body', async () => {
    const fetch = jest.fn(async () => failed(500, '<html>secret</html>'));
    const err = (await changeIpRightBaseDates(fetch, 'https://bff.test', RIGHT, { sprk_filingdate: null }).catch(e => e)) as IpRightActionError;
    expect(err.problem).toEqual({ status: 500, title: 'The change failed (HTTP 500)', detail: undefined, code: undefined });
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
    for (const column of ['_sprk_stageid_value', 'sprk_lifecycle', '_sprk_filingtypeid_value', '_sprk_officeid_value', '_sprk_parentrightid_value', 'sprk_entitysize', 'sprk_markform', 'sprk_kindofmark', 'sprk_register', 'sprk_filingdate', 'sprk_nationalphaseentrydate']) {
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
