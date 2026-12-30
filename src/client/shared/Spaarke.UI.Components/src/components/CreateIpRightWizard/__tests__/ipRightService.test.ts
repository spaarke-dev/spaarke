/**
 * ipRightService.test.ts - spaarke-ip-module-r1 task 042 (FR-07, FR-25, FR-28).
 *
 * The data side of the IP create wizard:
 *   - the lookups call the BFF's GET routes with the right query and never guess a list;
 *   - the create is ONE `POST /api/v1/child-records/sprk_ipright` whose payload leaves out what the user did not choose;
 *   - a refusal (thrown by `@spaarke/auth`'s fetch, or returned by the SPA's) reaches the caller with the BFF's own message;
 *   - negative: nothing here writes through Xrm / the data service.
 *
 * ADR-038 class: MAINTAIN - the payload shape and the route are the wizard's contract with the BFF write path.
 */
import * as fs from 'fs';
import * as path from 'path';

import {
  IP_BASE_DATE_COLUMNS,
  IpRightApiError,
  baseDateOfCreatingActionCode,
  buildIpRightPayload,
  createIpRight,
  defaultIpStage,
  describeIpParent,
  fetchIpAllowedParents,
  fetchIpFilingTypeDates,
  ipFilingDateSource,
  readIpParentFilingDate,
  fetchIpFilingTypes,
  fetchIpOffices,
  fetchIpStages,
  isActiveIpLifecycle,
  readIpRightSummary,
  type IIpRightCreateInput,
} from '../ipRightService';
import type { IDataService } from '../../../types/serviceInterfaces';

const BFF = 'https://bff.example.test/';
const G = (n: number) => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;

const json = (body: unknown, status = 200): Response =>
  ({ ok: status >= 200 && status < 300, status, json: async () => body, text: async () => JSON.stringify(body) }) as unknown as Response;

/** What `@spaarke/auth`'s `ApiError` looks like to this package (structural: `name` + `status` + `problemDetails`). */
const thrownApiError = (status: number, detail: string, reasonCode?: string): Error =>
  Object.assign(new Error(detail), { name: 'ApiError', status, problemDetails: { detail, reasonCode } });

const input = (over: Partial<IIpRightCreateInput> = {}): IIpRightCreateInput => ({
  ipType: 659490000,
  name: '  Widget  ',
  officeId: G(1).toUpperCase(),
  filingTypeId: `{${G(2)}}`,
  stageId: G(3),
  familyId: '',
  parentId: '',
  matterId: '',
  applicationNumber: '',
  ...over,
});

describe('buildIpRightPayload', () => {
  test('a new family and no matter send neither key; the title is trimmed and ids are bare lowercase (ADR-044)', () => {
    const payload = buildIpRightPayload(input());
    expect(payload).toEqual({
      sprk_name: 'Widget',
      sprk_iptype: 659490000,
      'sprk_OfficeId@odata.bind': `/sprk_countryregion_refs(${G(1)})`,
      'sprk_FilingTypeId@odata.bind': `/sprk_ipfilingtype_refs(${G(2)})`,
      'sprk_StageId@odata.bind': `/sprk_ipstage_refs(${G(3)})`,
    });
    expect(payload).not.toHaveProperty('sprk_FamilyId@odata.bind');
    expect(payload).not.toHaveProperty('sprk_MatterId@odata.bind');
    expect(payload).not.toHaveProperty('sprk_ParentRightId@odata.bind');
    expect(payload).not.toHaveProperty('sprk_applicationnumber');
  });

  test('an existing family, a parent, a matter and an application number are sent when chosen', () => {
    const payload = buildIpRightPayload(
      input({ familyId: G(4), parentId: G(5), matterId: G(6), applicationNumber: ' 12/345,678 ' })
    );
    expect(payload['sprk_FamilyId@odata.bind']).toBe(`/sprk_ipfamilies(${G(4)})`);
    expect(payload['sprk_ParentRightId@odata.bind']).toBe(`/sprk_iprights(${G(5)})`);
    expect(payload['sprk_MatterId@odata.bind']).toBe(`/sprk_matters(${G(6)})`);
    expect(payload['sprk_applicationnumber']).toBe('12/345,678');
  });
});

describe('the base date of an active create (owner decision 2026-12-20)', () => {
  test('the filing date is sent under sprk_filingdate as yyyy-MM-dd', () => {
    const payload = buildIpRightPayload(input({ baseDate: { column: 'sprk_filingdate', value: '2026-03-04' } }));
    expect(payload['sprk_filingdate']).toBe('2026-03-04');
    expect(payload).not.toHaveProperty('sprk_nationalphaseentrydate');
  });

  test('the national-phase entry date is sent under sprk_nationalphaseentrydate, and not as the filing date', () => {
    const payload = buildIpRightPayload(input({ baseDate: { column: 'sprk_nationalphaseentrydate', value: '2026-05-06' } }));
    expect(payload['sprk_nationalphaseentrydate']).toBe('2026-05-06');
    expect(payload).not.toHaveProperty('sprk_filingdate');
  });

  test('no date (Planned, NONE) or an empty one sends neither column', () => {
    expect(buildIpRightPayload(input())).not.toHaveProperty('sprk_filingdate');
    const empty = buildIpRightPayload(input({ baseDate: { column: 'sprk_filingdate', value: '' } }));
    expect(empty).not.toHaveProperty('sprk_filingdate');
    expect(empty).not.toHaveProperty('sprk_nationalphaseentrydate');
  });

  test('the creating Action code names the date as the server does; NONE, empty and unknown name none', () => {
    expect(baseDateOfCreatingActionCode('ASSET.FILING.RECORDED')).toBe(IP_BASE_DATE_COLUMNS.filing);
    expect(baseDateOfCreatingActionCode(' ASSET.NATIONAL_PHASE_ENTRY.RECORDED ')).toBe(IP_BASE_DATE_COLUMNS.nationalPhaseEntry);
    expect(IP_BASE_DATE_COLUMNS.filing.label).toBe('Filing Date');
    expect(IP_BASE_DATE_COLUMNS.nationalPhaseEntry.label).toBe('National Phase Entry Date');
    for (const code of ['NONE', '', '   ', null, undefined, 'SOMETHING.ELSE', 'asset.filing.recorded']) {
      expect(baseDateOfCreatingActionCode(code)).toBeNull();
    }
  });

  test('a lifecycle is active when it is neither Planned nor Closed', () => {
    expect(isActiveIpLifecycle(659490000)).toBe(false);
    expect(isActiveIpLifecycle(659490001)).toBe(true);
    expect(isActiveIpLifecycle(659490002)).toBe(true);
    expect(isActiveIpLifecycle(659490003)).toBe(false);
  });

  test('the phase routes take the date of a PCT application, the validation and unitary routes that of a European patent', () => {
    for (const route of [659490002, 659490004]) expect(ipFilingDateSource(route)).toBe('pct');
    for (const route of [659490005, 659490006]) expect(ipFilingDateSource(route)).toBe('european');
    for (const route of [659490000, 659490001, 659490003, '659490002', '659490006', null, undefined]) {
      expect(ipFilingDateSource(route)).toBeNull();
    }
    expect(IP_BASE_DATE_COLUMNS.internationalFiling).toEqual({ column: 'sprk_filingdate', label: 'International Filing Date' });
  });

  test('an international filing date is sent as the filing date beside the entry date; an empty one is not sent', () => {
    const entry = { column: 'sprk_nationalphaseentrydate', value: '2026-03-04' } as const;
    expect(buildIpRightPayload(input({ baseDate: entry, internationalFilingDate: '2024-05-06' }))).toMatchObject({
      sprk_nationalphaseentrydate: '2026-03-04',
      sprk_filingdate: '2024-05-06',
    });
    expect(buildIpRightPayload(input({ baseDate: entry, internationalFilingDate: '' }))).not.toHaveProperty('sprk_filingdate');
  });

  test('must fire: an id that is not exactly one GUID sends nothing (no read) and rejects with a reason', async () => {
    const retrieveRecord = jest.fn(async () => ({ sprk_creatingactioncode: 'ASSET.FILING.RECORDED' }));
    const ds = { retrieveRecord } as unknown as IDataService;
    for (const bad of [`${G(2)}/../../sprk_ipright`, `x/${G(2)}`, '../x', '', '   ', `${G(2)}?$expand=a`, 'not-a-guid']) {
      await expect(fetchIpFilingTypeDates(ds, bad)).rejects.toBeInstanceOf(IpRightApiError);
    }
    expect(retrieveRecord).not.toHaveBeenCalled();
  });

  test('must not fire: a braced upper-case GUID is read, as the bare lowercase id', async () => {
    const retrieveRecord = jest.fn(async () => ({ sprk_creatingactioncode: 'NONE' }));
    await expect(
      fetchIpFilingTypeDates({ retrieveRecord } as unknown as IDataService, `{${G(2).toUpperCase()}}`)
    ).resolves.toEqual({ actionCode: 'NONE', source: null });
    expect(retrieveRecord).toHaveBeenCalledTimes(1);
    expect(retrieveRecord).toHaveBeenCalledWith('sprk_ipfilingtype_ref', G(2), '?$select=sprk_creatingactioncode,sprk_route');
  });

  test('the creating Action code and the route are read from the filing type row as the caller (bare lowercase id, two columns)', async () => {
    const retrieveRecord = jest.fn(async () => ({ sprk_creatingactioncode: 'ASSET.FILING.RECORDED', sprk_route: 659490000 }));
    const dates = await fetchIpFilingTypeDates({ retrieveRecord } as unknown as IDataService, `{${G(2).toUpperCase()}}`);
    expect(dates).toEqual({ actionCode: 'ASSET.FILING.RECORDED', source: null });
    expect(retrieveRecord).toHaveBeenCalledWith('sprk_ipfilingtype_ref', G(2), '?$select=sprk_creatingactioncode,sprk_route');
    const none = await fetchIpFilingTypeDates({ retrieveRecord: async () => ({}) } as unknown as IDataService, G(2));
    expect(none).toEqual({ actionCode: null, source: null });
    const phase = await fetchIpFilingTypeDates({ retrieveRecord: async () => ({ sprk_route: 659490004 }) } as unknown as IDataService, G(2));
    expect(phase.source).toBe('pct');
    const validation = await fetchIpFilingTypeDates({ retrieveRecord: async () => ({ sprk_route: 659490006 }) } as unknown as IDataService, G(2));
    expect(validation.source).toBe('european');
  });

  describe('the filing date a right takes from its parent', () => {
    /** A parent of the filing type `code` with `date`; `fails` names a table whose read is refused. */
    const reads = (code: string, date: unknown, fails?: string) => {
      const retrieveRecord = jest.fn(async (table: string) => {
        if (table === fails) throw new Error('Forbidden');
        return table === 'sprk_ipright' ? { sprk_filingdate: date, _sprk_filingtypeid_value: G(9).toUpperCase() } : { sprk_code: code };
      });
      return { retrieveRecord, ds: { retrieveRecord } as unknown as IDataService };
    };

    test('a PCT application with a date gives it, read as the caller', async () => {
      const { ds, retrieveRecord } = reads('WO-PAT-PCT', '2024-05-06');
      await expect(readIpParentFilingDate(ds, G(8).toUpperCase(), 'pct')).resolves.toBe('2024-05-06');
      expect(retrieveRecord.mock.calls).toEqual([
        ['sprk_ipright', G(8), '?$select=sprk_filingdate,_sprk_filingtypeid_value'],
        ['sprk_ipfilingtype_ref', G(9), '?$select=sprk_code'],
      ]);
    });

    test('another parent, one without a date and one that cannot be read give the same: nothing, and nothing is logged', async () => {
      const said = (['log', 'warn', 'error', 'info'] as const).map(name => jest.spyOn(console, name).mockImplementation(() => undefined));
      await expect(readIpParentFilingDate(reads('US-PAT-UTL', '2024-05-06').ds, G(8), 'pct')).resolves.toBeNull();
      await expect(readIpParentFilingDate(reads('WO-PAT-PCT', null).ds, G(8), 'pct')).resolves.toBeNull();
      await expect(readIpParentFilingDate(reads('WO-PAT-PCT', '2024-05-06', 'sprk_ipright').ds, G(8), 'pct')).resolves.toBeNull();
      await expect(readIpParentFilingDate(reads('WO-PAT-PCT', '2024-05-06', 'sprk_ipfilingtype_ref').ds, G(8), 'pct')).resolves.toBeNull();
      const none = reads('WO-PAT-PCT', '2024-05-06');
      await expect(readIpParentFilingDate(none.ds, '', 'pct')).resolves.toBeNull();
      expect(none.retrieveRecord).not.toHaveBeenCalled();
      for (const spy of said) {
        expect(spy).not.toHaveBeenCalled();
        spy.mockRestore();
      }
    });

    test.each(['EP-PAT-APP', 'EP-PAT-EPCT', 'EP-PAT-DIV'])('a European patent (%s) gives its date to a European source only', async code => {
      await expect(readIpParentFilingDate(reads(code, '2019-03-04').ds, G(8), 'european')).resolves.toBe('2019-03-04');
      await expect(readIpParentFilingDate(reads(code, '2019-03-04').ds, G(8), 'pct')).resolves.toBeNull();
    });

    test('a European source takes no date from a PCT application, a European patent without one, or one that cannot be read', async () => {
      await expect(readIpParentFilingDate(reads('WO-PAT-PCT', '2024-05-06').ds, G(8), 'european')).resolves.toBeNull();
      await expect(readIpParentFilingDate(reads('EP-PAT-APP', null).ds, G(8), 'european')).resolves.toBeNull();
      await expect(readIpParentFilingDate(reads('EP-PAT-APP', '2019-03-04', 'sprk_ipright').ds, G(8), 'european')).resolves.toBeNull();
    });
  });
});

describe('lookups (BFF GET, task 028)', () => {
  test('offices: asks for the IP type and reads items', async () => {
    const fetchMock = jest.fn(async () => json({ items: [{ id: G(1).toUpperCase(), code: 'US', name: 'United States' }, { id: '', code: 'X' }] }));
    const offices = await fetchIpOffices(fetchMock, BFF, 659490000);
    expect(fetchMock).toHaveBeenCalledWith('https://bff.example.test/api/ip/lookups/offices?ipType=659490000', expect.objectContaining({ method: 'GET' }));
    expect(offices).toEqual([{ id: G(1), code: 'US', name: 'United States' }]);
  });

  test('filing types: asks for type and office; an unknown parent rule is treated as the strictest', async () => {
    const fetchMock = jest.fn(async () =>
      json({
        items: [
          { id: G(2), code: 'DIV', name: 'Divisional', parentRule: 'required', parentSameOffice: true },
          { id: G(3), code: 'ODD', name: 'Odd', parentRule: 'something-new' },
        ],
      })
    );
    const types = await fetchIpFilingTypes(fetchMock, BFF, 659490000, 'US');
    const url = (fetchMock.mock.calls[0] as unknown as [string])[0];
    expect(url).toBe('https://bff.example.test/api/ip/lookups/filing-types?ipType=659490000&office=US');
    expect(types[0]).toMatchObject({ code: 'DIV', parentRule: 'required', parentSameOffice: true });
    expect(types[1]).toMatchObject({ code: 'ODD', parentRule: 'required', parentSameOffice: false });
  });

  test('allowed parents: the filing type and the family id, the office only when given; a number-less right is still listed', async () => {
    const fetchMock = jest.fn(async () => json({ items: [{ id: G(30), referenceNumber: 'P-1', applicationNumber: '16/1', filingTypeCode: 'UTILITY' }, { id: G(31) }] }));
    const parents = await fetchIpAllowedParents(fetchMock, BFF, 'DIV', G(5).toUpperCase(), 'US');
    expect((fetchMock.mock.calls[0] as unknown as [string])[0]).toBe(
      `https://bff.example.test/api/ip/lookups/allowed-parents?filingType=DIV&familyId=${G(5)}&office=US`
    );
    expect(parents).toHaveLength(2);
    expect(describeIpParent(parents[0])).toBe('P-1 · 16/1 (UTILITY)');
    expect(describeIpParent(parents[1])).toBe('Right without a number');
    await fetchIpAllowedParents(fetchMock, BFF, 'DIV', G(5));
    expect((fetchMock.mock.calls[1] as unknown as [string])[0]).not.toContain('office=');
  });

  test('an answer that is not a list is a failure, never an empty picker (fail closed)', async () => {
    await expect(fetchIpOffices(async () => json({ nope: true }), BFF, 659490000)).rejects.toBeInstanceOf(IpRightApiError);
  });

  test('a refusal thrown by the host fetch and one returned by the SPA fetch both carry the BFF message', async () => {
    await expect(
      fetchIpFilingTypes(async () => { throw thrownApiError(404, 'No such office.'); }, BFF, 659490000, 'ZZ')
    ).rejects.toMatchObject({ name: 'IpRightApiError', status: 404, message: 'No such office.' });
    await expect(
      fetchIpFilingTypes(async () => json({ detail: 'Not allowed.', reasonCode: 'ip.denied' }, 403), BFF, 659490000, 'US')
    ).rejects.toMatchObject({ status: 403, message: 'Not allowed.', reasonCode: 'ip.denied' });
  });
});

describe('stages (a read as the caller)', () => {
  const dataService = (rows: Array<Record<string, unknown>>) =>
    ({ retrieveMultipleRecords: jest.fn(async () => ({ entities: rows })) }) as unknown as IDataService;

  test('lists the live stages of the type in order and never offers a Closed stage', async () => {
    const ds = dataService([
      { sprk_ipstage_refid: G(21), sprk_code: 'FILED', sprk_name: 'Filed', sprk_lifecycle: 659490001, sprk_order: 20 },
      { sprk_ipstage_refid: G(20), sprk_code: 'DRAFT', sprk_name: 'Draft', sprk_lifecycle: 659490000, sprk_order: 10 },
      { sprk_ipstage_refid: G(22), sprk_code: 'ABANDONED', sprk_name: 'Abandoned', sprk_lifecycle: 659490003, sprk_order: 90 },
    ]);
    const stages = await fetchIpStages(ds, 659490000);
    expect(stages.map(s => s.code)).toEqual(['DRAFT', 'FILED']);
    expect(defaultIpStage(stages)?.code).toBe('DRAFT');
    const options = (ds.retrieveMultipleRecords as jest.Mock).mock.calls[0] as unknown[];
    expect(options[0]).toBe('sprk_ipstage_ref');
    expect(options[1]).toContain('sprk_iptype eq 659490000');
  });
});

describe('createIpRight (the one write: the BFF)', () => {
  test('posts the payload once to the child-records route and returns the id', async () => {
    const fetchMock = jest.fn(async () => json({ id: G(40).toUpperCase(), warnings: ['mapped value skipped'] }, 201));
    const result = await createIpRight(fetchMock, BFF, input());
    expect(fetchMock).toHaveBeenCalledTimes(1);
    const [url, init] = fetchMock.mock.calls[0] as unknown as [string, RequestInit];
    expect(url).toBe('https://bff.example.test/api/v1/child-records/sprk_ipright');
    expect(init.method).toBe('POST');
    expect(JSON.parse(init.body as string)).toEqual(buildIpRightPayload(input()));
    expect(result.rightId).toEqual(expect.stringMatching(new RegExp(G(40), 'i')));
    expect(result.warnings).toEqual(['mapped value skipped']);
  });

  test('negative: a returned refusal rejects with the BFF message and reason code (nothing was created)', async () => {
    const fetchMock = jest.fn(async () => json({ detail: 'A divisional needs a parent right.', reasonCode: 'ip.parent_required' }, 400));
    await expect(createIpRight(fetchMock, BFF, input())).rejects.toMatchObject({
      name: 'IpRightApiError',
      status: 400,
      message: 'A divisional needs a parent right.',
      reasonCode: 'ip.parent_required',
    });
  });

  test('negative: a refusal THROWN by the host fetch reaches the caller with the same message', async () => {
    const fetchMock = jest.fn(async () => {
      throw thrownApiError(409, 'A right with this number already exists.', 'ip.duplicate_identity');
    });
    await expect(createIpRight(fetchMock, BFF, input())).rejects.toMatchObject({
      name: 'IpRightApiError',
      status: 409,
      message: 'A right with this number already exists.',
      reasonCode: 'ip.duplicate_identity',
    });
  });

  test('negative: a failure that is not an HTTP answer (offline) is rethrown as it is', async () => {
    const offline = new TypeError('Failed to fetch');
    await expect(createIpRight(async () => { throw offline; }, BFF, input())).rejects.toBe(offline);
  });
});

describe('readIpRightSummary', () => {
  test('reads the right and its family numbers; a failed read is an empty summary, never an error', async () => {
    const ds = {
      retrieveRecord: jest.fn(async (entity: string) =>
        entity === 'sprk_ipright'
          ? { sprk_referencenumber: 'PAT-0001', _sprk_familyid_value: G(4) }
          : { sprk_referencenumber: 'FAM-0001' }
      ),
    } as unknown as IDataService;
    await expect(readIpRightSummary(ds, G(40))).resolves.toEqual({ referenceNumber: 'PAT-0001', familyReferenceNumber: 'FAM-0001' });
    const broken = { retrieveRecord: jest.fn(async () => { throw new Error('denied'); }) } as unknown as IDataService;
    await expect(readIpRightSummary(broken, G(40))).resolves.toEqual({});
  });
});

describe('negative: no write outside the BFF (FR-07, ADR-002) and no title in a log (NFR-04)', () => {
  const dir = path.resolve(__dirname, '..');
  const code = (file: string): string =>
    fs
      .readFileSync(path.join(dir, file), 'utf8')
      .replace(/\/\*[\s\S]*?\*\//g, '')
      .replace(/^\s*\/\/.*$/gm, '');

  test.each(['ipRightService.ts', 'ipRightRules.ts', 'CreateIpRightStep.tsx', 'CreateIpRightWizard.tsx'])(
    '%s calls no Xrm / WebApi write and does not log',
    file => {
      const source = code(file);
      expect(source).not.toMatch(/Xrm\b|\.createRecord\(|\.updateRecord\(|\.deleteRecord\(|\.associateRecord\(/);
      expect(source).not.toMatch(/console\.(log|info|warn|error|debug)/);
    }
  );
});
