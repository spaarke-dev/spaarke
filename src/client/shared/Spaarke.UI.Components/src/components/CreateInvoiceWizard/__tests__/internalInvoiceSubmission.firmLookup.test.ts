/**
 * createInvoiceFirmLookup (ebilling-r1 def073, GitHub #3364): the law-firm lookup of "Add a law firm…" over `Xrm.Utility.lookupObjects`
 * through the navigation service. Its filter must be the server's (`GET /api/finance/firms`, `CoreRecordFirmAssignmentService.ListAsync`):
 * `sprk_organization` rows that are active and whose `sprk_organizationtype` is the one active type row coded LAWFIRM. The columns it
 * names are pinned to the SpaarkeMaster schema (Entity.xml), as ISS-060 pins the record columns.
 */
import * as fs from 'fs';
import * as path from 'path';
import type { IDataService, INavigationService } from '../../../types/serviceInterfaces';
import { LAW_FIRM_ORGANIZATION, LAW_FIRM_TYPE, createInvoiceFirmLookup } from '../internalInvoiceSubmission';

const TYPE_ID = 'cccccccc-cccc-4ccc-8ccc-cccccccccccc';
const FIRM_ID = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa';

function nav(results: Array<{ id: string; name: string; entityType: string }>) {
  const openLookup = jest.fn().mockResolvedValue(results);
  return { service: { openLookup } as unknown as INavigationService, openLookup };
}

function data(entities: Array<Record<string, unknown>> | Error) {
  const retrieveMultipleRecords = jest.fn(async () => {
    if (entities instanceof Error) throw entities;
    return { entities };
  });
  return {
    service: { retrieveMultipleRecords } as unknown as Pick<IDataService, 'retrieveMultipleRecords'>,
    retrieveMultipleRecords,
  };
}

describe('createInvoiceFirmLookup', () => {
  it("must fire: opens the lookup over sprk_organization with the server's criteria (active, Law Firm type id) and returns the pick", async () => {
    const { service, openLookup } = nav([
      { id: `{${FIRM_ID.toUpperCase()}}`, name: 'Alpha LLP', entityType: 'sprk_organization' },
    ]);
    const { service: dataService, retrieveMultipleRecords } = data([
      { sprk_organizationtype_refid: `{${TYPE_ID.toUpperCase()}}` },
    ]);

    const picked = await createInvoiceFirmLookup(service, dataService)!();

    // The Law Firm type is found by its stable code among the ACTIVE type rows (the server's ReadLawFirmTypeIdAsync).
    expect(retrieveMultipleRecords).toHaveBeenCalledTimes(1);
    const [entity, query] = retrieveMultipleRecords.mock.calls[0] as unknown as [string, string];
    expect(entity).toBe('sprk_organizationtype_ref');
    expect(query).toContain("sprk_organizationtypecode eq 'LAWFIRM'");
    expect(query).toContain('statecode eq 0');
    expect(openLookup).toHaveBeenCalledTimes(1);
    const options = openLookup.mock.calls[0][0];
    expect(options.entityType).toBe('sprk_organization');
    expect(options.allowMultiSelect).toBe(false);
    // The recent-records list need not apply the filter; it is turned off so only active law firms are offered.
    expect(options.disableMru).toBe(true);
    expect(options.filters).toEqual([
      {
        entityLogicalName: 'sprk_organization',
        filterXml:
          '<filter type="and"><condition attribute="statecode" operator="eq" value="0" />' +
          `<condition attribute="sprk_organizationtype" operator="eq" value="${TYPE_ID}" /></filter>`,
      },
    ]);
    // The id is a bare lower-case GUID (ADR-044), not the braced upper-case form the lookup returns.
    expect(picked).toEqual({ firmId: FIRM_ID, name: 'Alpha LLP' });
  });

  it('reads the type id once, not on every opening', async () => {
    const { service } = nav([]);
    const { service: dataService, retrieveMultipleRecords } = data([{ sprk_organizationtype_refid: TYPE_ID }]);
    const lookup = createInvoiceFirmLookup(service, dataService)!;
    await lookup();
    await lookup();
    expect(retrieveMultipleRecords).toHaveBeenCalledTimes(1);
  });

  it.each([
    ['a cancelled lookup (no rows)', [] as Array<{ id: string; name: string; entityType: string }>],
    ['a row of another table', [{ id: FIRM_ID, name: 'A contact', entityType: 'contact' }]],
    ['a row with no id', [{ id: '', name: 'Nameless', entityType: 'sprk_organization' }]],
  ])('%s picks nothing', async (_label, rows) => {
    const { service } = nav(rows);
    const { service: dataService } = data([{ sprk_organizationtype_refid: TYPE_ID }]);
    expect(await createInvoiceFirmLookup(service, dataService)!()).toBeNull();
  });

  it.each([
    ['no Law Firm type row', []],
    ['more than one', [{ sprk_organizationtype_refid: TYPE_ID }, { sprk_organizationtype_refid: FIRM_ID }]],
  ])(
    'must not fire: %s (the server fails closed too): the lookup is not opened and the call rejects',
    async (_label, rows) => {
      const { service, openLookup } = nav([]);
      const { service: dataService } = data(rows);
      await expect(createInvoiceFirmLookup(service, dataService)!()).rejects.toThrow();
      expect(openLookup).not.toHaveBeenCalled();
    }
  );

  it('must not fire: a failed read of the type row rejects (the panel shows Retry) and does not open the lookup', async () => {
    const { service, openLookup } = nav([]);
    const { service: dataService } = data(new Error('403'));
    await expect(createInvoiceFirmLookup(service, dataService)!()).rejects.toThrow('403');
    expect(openLookup).not.toHaveBeenCalled();
  });

  it('must not fire: with no navigation service there is no lookup (the panel keeps its search list)', () => {
    expect(createInvoiceFirmLookup(undefined, data([]).service)).toBeUndefined();
  });
});

describe('the law-firm lookup names columns that exist (schema pin, as ISS-060)', () => {
  function entitiesDir(): string {
    let dir = __dirname;
    for (let i = 0; i < 12; i++) {
      const candidate = path.join(dir, 'src', 'dataverse', 'solutions', 'SpaarkeMaster', 'Entities');
      if (fs.existsSync(candidate)) return candidate;
      dir = path.dirname(dir);
    }
    throw new Error('SpaarkeMaster Entities folder not found');
  }
  function attributesOf(entity: string): Set<string> {
    const root = entitiesDir();
    const folder = fs.readdirSync(root).find(d => d.toLowerCase() === entity);
    if (!folder) throw new Error(`no Entities folder for ${entity}`);
    const xml = fs.readFileSync(path.join(root, folder, 'Entity.xml'), 'utf8');
    return new Set(Array.from(xml.matchAll(/<attribute\s+PhysicalName="([^"]+)"/g), m => m[1].toLowerCase()));
  }

  it("the type code is the server's (CoreRecordFirmAssignmentService.cs LawFirmOrganizationType)", () => {
    const root = path.resolve(entitiesDir(), '..', '..', '..', '..', 'server', 'api', 'Sprk.Bff.Api');
    const source = fs.readFileSync(
      path.join(root, 'Services', 'Finance', 'CoreRecordFirmAssignmentService.cs'),
      'utf8'
    );
    expect(source).toContain(`public const string Code = "${LAW_FIRM_TYPE.codeValue}";`);
    expect(source).toContain(`TypeEntity = "${LAW_FIRM_TYPE.entity}"`);
    expect(source).toContain(`TypeCodeColumn = "${LAW_FIRM_TYPE.code}"`);
    expect(source).toContain(`OrganizationTypeColumn = "${LAW_FIRM_ORGANIZATION.typeColumn}"`);
  });

  it('sprk_organization has its type column; the type table has its id and code columns', () => {
    expect(attributesOf(LAW_FIRM_ORGANIZATION.entity).has(LAW_FIRM_ORGANIZATION.typeColumn)).toBe(true);
    const type = attributesOf(LAW_FIRM_TYPE.entity);
    expect(type.has(LAW_FIRM_TYPE.id)).toBe(true);
    expect(type.has(LAW_FIRM_TYPE.code)).toBe(true);
  });
});
