/**
 * Task 040 (spaarke-ip-module-r1, FR-24, FR-07): `sprk_ipright_form.js`, the IP Right and IP Family form library.
 *
 * Runs the REAL script the way the form does (injected into the jsdom window, as accessPermissionInherited.test.ts does);
 * only `Xrm.WebApi` and the form context are replaced.
 *
 * In scope: sections follow the filing type's list (and follow it again when another right is opened); a section the script
 * does not own is never touched; the PCT national-phase date shows on PCT national-phase and regional-phase routes only, and
 * on those the filing date is labelled "International Filing Date";
 * the BFF-managed columns are locked (right and family) and an ordinary column is not; no filing type or an unreadable one
 * falls back to the base sections without throwing; a stale read cannot overwrite the current record; the script makes no
 * write call (a recorded Xrm.WebApi and a scan of the source); every section name the deploy script builds is a name some
 * filing-type row lists (criterion 6: the vocabulary is the seed's, never only the form's).
 */
import * as fs from 'fs';
import * as path from 'path';

const CLIENT_ROOT = path.resolve(__dirname, '../../../..');
const REPO_ROOT = path.resolve(CLIENT_ROOT, '../..');
const SCRIPT = path.join(CLIENT_ROOT, 'webresources/js/sprk_ipright_form.js');
const SEED = path.join(REPO_ROOT, 'scripts/seed-data/reference/sprk_ipfilingtype_ref.json');
const DEPLOY = path.join(REPO_ROOT, 'scripts/Deploy-IpMatterManagementUi.ps1');
const RENEWAL_SCHEMA = path.join(REPO_ROOT, 'scripts/Set-IpRenewalSchema.ps1');

const NATIONAL = 659490000;
const PCT_NATIONAL_PHASE = 659490002;
const REGIONAL_PCT = 659490004;
const FT_US_CON = 'aaaaaaaa-0000-0000-0000-000000000001';
const FT_TM = 'aaaaaaaa-0000-0000-0000-000000000002';
const FT_NP = 'aaaaaaaa-0000-0000-0000-000000000003';

type Win = typeof window & { Spaarke?: any; Xrm?: any };
const win = window as Win;

function load(retrieveRecord: jest.Mock) {
  win.Spaarke = undefined; // `var Spaarke` in the script is a non-deletable global
  const writes = {
    createRecord: jest.fn(),
    updateRecord: jest.fn(),
    deleteRecord: jest.fn(),
    upsertRecord: jest.fn(),
    execute: jest.fn(),
    executeMultiple: jest.fn(),
    createMultipleRecords: jest.fn(),
    updateMultipleRecords: jest.fn(),
    retrieveMultipleRecords: jest.fn(),
  };
  win.Xrm = { WebApi: { retrieveRecord, ...writes } };
  const script = document.createElement('script');
  script.textContent = fs.readFileSync(SCRIPT, 'utf8');
  document.head.appendChild(script);
  const ns = win.Spaarke.IpRight;
  expect(ns.VERSION).toBe('1.1.1'); // the real script ran
  ns.resetCache();
  return { ns, writes };
}

interface Section { name: string; visible: boolean }

function formWith(options: {
  sections: string[];
  filingType?: string | null;
  columns?: string[];
}) {
  const sections: Section[] = options.sections.map((name) => ({ name, visible: true }));
  const controlsByColumn: Record<string, { disabled: boolean; visible: boolean }[]> = {};
  const attributes: Record<string, any> = {};
  const changeHandlers: Record<string, Array<(ctx: any) => void>> = {};

  const columns = new Set(options.columns ?? []);
  columns.add('sprk_filingtypeid');
  columns.forEach((column) => {
    const control = { disabled: false, visible: true, setDisabled(d: boolean) { control.disabled = d; }, setVisible(v: boolean) { control.visible = v; } };
    controlsByColumn[column] = [control];
    attributes[column] = {
      controls: { forEach: (fn: (c: any) => void) => controlsByColumn[column].forEach(fn) },
      getValue: () => (column === 'sprk_filingtypeid' && options.filingType ? [{ id: `{${options.filingType.toUpperCase()}}`, entityType: 'sprk_ipfilingtype_ref' }] : null),
      addOnChange: (fn: (ctx: any) => void) => { (changeHandlers[column] ||= []).push(fn); },
    };
  });

  const formContext: any = {
    getAttribute: (name: string) => attributes[name] ?? null,
    getControl: (name: string) => controlsByColumn[name]?.[0] ?? null,
    ui: {
      tabs: {
        forEach: (fn: (tab: any) => void) =>
          fn({
            sections: {
              forEach: (sfn: (s: any) => void) =>
                sections.forEach((s) => sfn({ getName: () => s.name, setVisible: (v: boolean) => { s.visible = v; } })),
            },
          }),
      },
    },
  };
  const executionContext = { getFormContext: () => formContext };
  const visible = (name: string) => sections.find((s) => s.name === name)!.visible;
  const fireChange = (column: string) => changeHandlers[column].forEach((fn) => fn(executionContext));
  return { executionContext, formContext, visible, controlsByColumn, fireChange, changeHandlers };
}

const ALL_SECTIONS = [
  'sec_core', 'sec_numbers', 'sec_dates', 'sec_parties', 'sec_parent', 'sec_priority',
  'sec_patentfacts', 'sec_entitysize', 'sec_pctfacts', 'sec_trademarkfacts', 'sec_designfacts',
];

const rows: Record<string, { sprk_formsections: string; sprk_route: number }> = {
  [FT_US_CON]: { sprk_formsections: 'Core,Numbers,Dates,Parties,Parent,Priority,PatentFacts', sprk_route: NATIONAL },
  [FT_TM]: { sprk_formsections: 'Core,Numbers,Dates,Parties,Priority,TrademarkFacts,Classes', sprk_route: NATIONAL },
  [FT_NP]: { sprk_formsections: 'Core, Numbers ,Dates,Parties,Parent,Priority,PatentFacts', sprk_route: PCT_NATIONAL_PHASE },
};

function retrieveFromRows() {
  return jest.fn((table: string, id: string) => {
    expect(table).toBe('sprk_ipfilingtype_ref');
    return Promise.resolve(rows[id]);
  });
}

describe('sprk_ipright_form.js: sections follow the filing type', () => {
  it('shows only the sections the filing type lists and hides the rest', async () => {
    const { ns } = load(retrieveFromRows());
    const form = formWith({ sections: ALL_SECTIONS, filingType: FT_US_CON });
    await ns.onLoad(form.executionContext);

    for (const listed of ['sec_core', 'sec_numbers', 'sec_dates', 'sec_parties', 'sec_parent', 'sec_priority', 'sec_patentfacts']) {
      expect(form.visible(listed)).toBe(true);
    }
    for (const hidden of ['sec_entitysize', 'sec_pctfacts', 'sec_trademarkfacts', 'sec_designfacts']) {
      expect(form.visible(hidden)).toBe(false);
    }
  });

  it('a trademark right shows no patent section (FR-24 acceptance)', async () => {
    const { ns } = load(retrieveFromRows());
    const form = formWith({ sections: ALL_SECTIONS, filingType: FT_TM });
    await ns.onLoad(form.executionContext);

    expect(form.visible('sec_patentfacts')).toBe(false);
    expect(form.visible('sec_pctfacts')).toBe(false);
    expect(form.visible('sec_entitysize')).toBe(false);
    expect(form.visible('sec_parent')).toBe(false); // not listed for this filing type
    expect(form.visible('sec_trademarkfacts')).toBe(true);
    expect(form.visible('sec_core')).toBe(true);
  });

  it('opening a right with a different filing type changes the sections', async () => {
    const { ns } = load(retrieveFromRows());
    const first = formWith({ sections: ALL_SECTIONS, filingType: FT_US_CON });
    await ns.onLoad(first.executionContext);
    expect(first.visible('sec_patentfacts')).toBe(true);
    expect(first.visible('sec_trademarkfacts')).toBe(false);

    const second = formWith({ sections: ALL_SECTIONS, filingType: FT_TM });
    await ns.onLoad(second.executionContext);
    expect(second.visible('sec_patentfacts')).toBe(false);
    expect(second.visible('sec_trademarkfacts')).toBe(true);
  });

  it('tolerates spaces and mixed case in the list', async () => {
    const { ns } = load(retrieveFromRows());
    const form = formWith({ sections: ALL_SECTIONS, filingType: FT_NP });
    await ns.onLoad(form.executionContext);
    expect(form.visible('sec_numbers')).toBe(true);
    expect(ns.parseSections(' Core, PatentFacts ,, ')).toEqual(['core', 'patentfacts']);
    expect(ns.parseSections(null)).toEqual([]);
  });

  it('never touches a section that is not named sec_<name>', async () => {
    const { ns } = load(retrieveFromRows());
    const form = formWith({ sections: [...ALL_SECTIONS, 'tab_general_section_0', 'notes'], filingType: FT_TM });
    await ns.onLoad(form.executionContext);
    expect(form.visible('tab_general_section_0')).toBe(true);
    expect(form.visible('notes')).toBe(true);
  });

  it('a section listed on the filing type but not on the form is ignored; a form section the type omits is hidden', async () => {
    const { ns } = load(retrieveFromRows());
    const form = formWith({ sections: ['sec_core', 'sec_pctfacts'], filingType: FT_TM }); // TM lists Classes, not on this form
    await ns.onLoad(form.executionContext);
    expect(form.visible('sec_core')).toBe(true);
    expect(form.visible('sec_pctfacts')).toBe(false);
  });

  it('re-applies when the filing type changes on the form', async () => {
    const retrieve = retrieveFromRows();
    const { ns } = load(retrieve);
    const form = formWith({ sections: ALL_SECTIONS, filingType: FT_US_CON });
    await ns.onLoad(form.executionContext);
    expect(form.visible('sec_patentfacts')).toBe(true);
    expect(form.changeHandlers.sprk_filingtypeid).toHaveLength(1);

    // the same form now reports a trademark filing type
    const attr = form.formContext.getAttribute('sprk_filingtypeid');
    attr.getValue = () => [{ id: `{${FT_TM.toUpperCase()}}` }];
    form.fireChange('sprk_filingtypeid');
    await new Promise((r) => setTimeout(r, 0));
    expect(form.visible('sec_patentfacts')).toBe(false);
    expect(form.visible('sec_trademarkfacts')).toBe(true);
  });

  it('reads a filing type once per page, not once per form load', async () => {
    const retrieve = retrieveFromRows();
    const { ns } = load(retrieve);
    await ns.onLoad(formWith({ sections: ALL_SECTIONS, filingType: FT_US_CON }).executionContext);
    await ns.onLoad(formWith({ sections: ALL_SECTIONS, filingType: FT_US_CON }).executionContext);
    expect(retrieve).toHaveBeenCalledTimes(1);
    expect(retrieve).toHaveBeenCalledWith('sprk_ipfilingtype_ref', FT_US_CON, '?$select=sprk_formsections,sprk_route');
  });

  it('a slow read for a record the user has left cannot overwrite the current one', async () => {
    let releaseSlow: (v: any) => void = () => undefined;
    const retrieve = jest.fn((_t: string, id: string) =>
      id === FT_US_CON ? new Promise((resolve) => { releaseSlow = resolve; }) : Promise.resolve(rows[id]),
    );
    const { ns } = load(retrieve);
    const form = formWith({ sections: ALL_SECTIONS, filingType: FT_US_CON });
    const slow = ns.refresh(form.formContext); // pending
    const attr = form.formContext.getAttribute('sprk_filingtypeid');
    attr.getValue = () => [{ id: `{${FT_TM.toUpperCase()}}` }];
    await ns.refresh(form.formContext); // the newer one lands first
    releaseSlow(rows[FT_US_CON]);
    await slow;
    expect(form.visible('sec_trademarkfacts')).toBe(true);
    expect(form.visible('sec_patentfacts')).toBe(false);
  });
});

describe('sprk_ipright_form.js: fallbacks', () => {
  it('no filing type (a new record) shows the base sections and reads nothing', async () => {
    const retrieve = retrieveFromRows();
    const { ns } = load(retrieve);
    const form = formWith({ sections: ALL_SECTIONS, filingType: null });
    await ns.onLoad(form.executionContext);
    expect(retrieve).not.toHaveBeenCalled();
    for (const shown of ['sec_core', 'sec_numbers', 'sec_dates', 'sec_parties']) { expect(form.visible(shown)).toBe(true); }
    for (const hidden of ['sec_parent', 'sec_priority', 'sec_patentfacts', 'sec_trademarkfacts']) { expect(form.visible(hidden)).toBe(false); }
  });

  it('a failed read shows the base sections, warns once and does not throw', async () => {
    const warn = jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    const error = jest.spyOn(console, 'error').mockImplementation(() => undefined);
    const { ns } = load(jest.fn().mockRejectedValue(new Error('no read privilege')));
    const form = formWith({ sections: ALL_SECTIONS, filingType: FT_US_CON });
    await expect(ns.onLoad(form.executionContext)).resolves.toBeUndefined();
    expect(form.visible('sec_core')).toBe(true);
    expect(form.visible('sec_patentfacts')).toBe(false);
    expect(warn).toHaveBeenCalledTimes(1);
    expect(error).not.toHaveBeenCalled(); // the UI test requires no console errors
    warn.mockRestore();
    error.mockRestore();
  });

  it('a filing type that lists nothing falls back to the base sections instead of hiding everything', async () => {
    const { ns } = load(jest.fn().mockResolvedValue({ sprk_formsections: null, sprk_route: NATIONAL }));
    const form = formWith({ sections: ALL_SECTIONS, filingType: FT_US_CON });
    await ns.onLoad(form.executionContext);
    expect(form.visible('sec_core')).toBe(true);
    expect(form.visible('sec_numbers')).toBe(true);
  });
});

describe('sprk_ipright_form.js: National Phase Entry Date (contract 1.4.0)', () => {
  const route = (r: number) => jest.fn().mockResolvedValue({ sprk_formsections: 'Core,Dates', sprk_route: r });

  it.each([[PCT_NATIONAL_PHASE, true], [REGIONAL_PCT, true], [NATIONAL, false], [659490001, false], [659490005, false], [659490006, false]])(
    'route %i shows the date: %s',
    async (r, expected) => {
      const { ns } = load(route(r));
      const form = formWith({ sections: ALL_SECTIONS, filingType: FT_NP, columns: ['sprk_nationalphaseentrydate', 'sprk_allowancedate'] });
      await ns.onLoad(form.executionContext);
      expect(form.controlsByColumn.sprk_nationalphaseentrydate[0].visible).toBe(expected);
      expect(form.controlsByColumn.sprk_allowancedate[0].visible).toBe(true); // never hidden by this script
    },
  );

  it('a form without the column does not fail', async () => {
    const { ns } = load(route(PCT_NATIONAL_PHASE));
    const form = formWith({ sections: ALL_SECTIONS, filingType: FT_NP });
    await expect(ns.onLoad(form.executionContext)).resolves.toBeUndefined();
  });

  it('the date is hidden when the filing type is unknown', async () => {
    const { ns } = load(route(PCT_NATIONAL_PHASE));
    const form = formWith({ sections: ALL_SECTIONS, filingType: null, columns: ['sprk_nationalphaseentrydate'] });
    await ns.onLoad(form.executionContext);
    expect(form.controlsByColumn.sprk_nationalphaseentrydate[0].visible).toBe(false);
  });
});

describe('sprk_ipright_form.js: the label of the filing date', () => {
  const INTERNATIONAL = 'International Filing Date';

  /** A right form whose filing date has a body and a header control, each with a label. */
  function labelled(filingType: string | null, own = 'Filing Date') {
    const form = formWith({ sections: ALL_SECTIONS, filingType, columns: ['sprk_filingdate'] });
    const control = () => {
      const c = { label: own, getLabel: () => c.label, setLabel(label: string) { c.label = label; }, setDisabled: () => undefined };
      return c;
    };
    const controls = [control(), control()];
    form.controlsByColumn.sprk_filingdate.splice(0, 1, ...(controls as any[]));
    const change = async (id: string | null) => {
      form.formContext.getAttribute('sprk_filingtypeid').getValue = () => (id ? [{ id: `{${id.toUpperCase()}}` }] : null);
      form.fireChange('sprk_filingtypeid');
      await new Promise((r) => setTimeout(r, 0));
    };
    return { form, change, labels: () => controls.map((c) => c.label) };
  }

  it.each([[PCT_NATIONAL_PHASE, INTERNATIONAL], [REGIONAL_PCT, INTERNATIONAL], [NATIONAL, 'Filing Date'], [659490001, 'Filing Date'], [659490005, 'Filing Date'], [659490006, 'Filing Date']])(
    'route %i: every control of the column reads "%s" on load',
    async (r, expected) => {
      const { ns } = load(jest.fn().mockResolvedValue({ sprk_formsections: 'Core,Dates', sprk_route: r }));
      const { form, labels } = labelled(FT_NP);
      await ns.onLoad(form.executionContext);
      expect(labels()).toEqual([expected, expected]);
    },
  );

  it('follows the filing type when it changes, and gives the form its own label back', async () => {
    const { ns } = load(retrieveFromRows());
    const { form, change, labels } = labelled(FT_US_CON, 'Date of filing');
    await ns.onLoad(form.executionContext);
    expect(labels()).toEqual(['Date of filing', 'Date of filing']);
    await change(FT_NP);
    expect(labels()).toEqual([INTERNATIONAL, INTERNATIONAL]);
    await change(FT_US_CON);
    expect(labels()).toEqual(['Date of filing', 'Date of filing']);
    await change(FT_NP);
    await change(null);
    expect(labels()).toEqual(['Date of filing', 'Date of filing']);
  });

  it('a filing type that cannot be read leaves the form its own label', async () => {
    const warn = jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    const { ns } = load(jest.fn().mockRejectedValue(new Error('no read privilege')));
    const { form, labels } = labelled(FT_NP);
    await ns.onLoad(form.executionContext);
    expect(labels()).toEqual(['Filing Date', 'Filing Date']);
    warn.mockRestore();
  });

  it('the SpaarkeMaster copy is the same script', () => {
    const copy = path.join(REPO_ROOT, 'src/dataverse/solutions/SpaarkeMaster/WebResources/sprk_ipright_form.js');
    const text = (file: string) => fs.readFileSync(file, 'utf8').replace(/\r\n/g, '\n');
    expect(text(copy) === text(SCRIPT)).toBe(true);
  });
});

describe('sprk_ipright_form.js: BFF-managed columns are read-only', () => {
  it('locks type, office, filing type, parent, family, reference number, office numbers and lifecycle on the right form', async () => {
    const { ns } = load(retrieveFromRows());
    const mustLock = [
      'sprk_iptype', 'sprk_officeid', 'sprk_filingtypeid', 'sprk_parentrightid', 'sprk_familyid', 'sprk_referencenumber',
      'sprk_applicationnumber', 'sprk_publicationnumber', 'sprk_registrationnumber', 'sprk_internationalnumber', 'sprk_lifecycle',
      // B4: the base dates are fixed after create; a native save would bypass the base-date rule.
      'sprk_filingdate', 'sprk_nationalphaseentrydate',
    ];
    for (const column of mustLock) { expect(ns.RIGHT_READ_ONLY).toContain(column); }

    const form = formWith({ sections: ALL_SECTIONS, filingType: FT_US_CON, columns: [...ns.RIGHT_READ_ONLY, 'sprk_name', 'sprk_publicationdate', 'sprk_matterid'] });
    await ns.onLoad(form.executionContext);
    for (const column of ns.RIGHT_READ_ONLY) { expect(form.controlsByColumn[column][0].disabled).toBe(true); }
    for (const editable of ['sprk_name', 'sprk_publicationdate', 'sprk_matterid']) { expect(form.controlsByColumn[editable][0].disabled).toBe(false); }
  });

  it('B4: the base dates are disabled in both SpaarkeMaster form XML copies, and the deploy -Verify list requires them', () => {
    const formDir = path.join(REPO_ROOT, 'src/dataverse/solutions/SpaarkeMaster/Entities/sprk_ipright/FormXml/main');
    const copies = ['{b1f27f03-105e-4f5f-9f94-ad6db9585e95}.xml', '{b1f27f03-105e-4f5f-9f94-ad6db9585e95}_managed.xml'];
    for (const copy of copies) {
      const xml = fs.readFileSync(path.join(formDir, copy), 'utf8');
      for (const column of ['sprk_filingdate', 'sprk_nationalphaseentrydate']) {
        const controls = [...xml.matchAll(new RegExp(`<control [^>]*datafieldname="${column}"[^>]*>`, 'g'))].map((m) => m[0]);
        expect([copy, column, controls.length > 0]).toEqual([copy, column, true]);
        for (const control of controls) { expect([copy, control.includes('disabled="true"')]).toEqual([copy, true]); }
      }
    }
    const deploy = fs.readFileSync(DEPLOY, 'utf8');
    const mustBeLocked = deploy.match(/\$RightMustBeLocked = @\(([^)]*)\)/);
    expect(mustBeLocked).not.toBeNull();
    for (const column of ['sprk_filingdate', 'sprk_nationalphaseentrydate']) { expect(mustBeLocked![1]).toContain(`'${column}'`); }
  });

  it('locks every control bound to a column (a header copy as well as the body one)', async () => {
    const { ns } = load(retrieveFromRows());
    const form = formWith({ sections: ALL_SECTIONS, filingType: FT_US_CON, columns: ['sprk_referencenumber'] });
    const header = { disabled: false, setDisabled(d: boolean) { header.disabled = d; } };
    form.controlsByColumn.sprk_referencenumber.push(header as any);
    await ns.onLoad(form.executionContext);
    expect(form.controlsByColumn.sprk_referencenumber.every((c) => c.disabled)).toBe(true);
  });

  it('the family form locks the type, reference number, first filing right and the access columns', () => {
    const { ns } = load(retrieveFromRows());
    for (const column of ['sprk_iptype', 'sprk_referencenumber', 'sprk_referencenumberalias', 'sprk_firstfilingrightid', 'sprk_issecure', 'sprk_accesspermission']) {
      expect(ns.FAMILY_READ_ONLY).toContain(column);
    }
    const form = formWith({ sections: [], columns: [...ns.FAMILY_READ_ONLY, 'sprk_name', 'sprk_clientid'] });
    ns.onLoadFamily(form.executionContext);
    for (const column of ns.FAMILY_READ_ONLY) { expect(form.controlsByColumn[column][0].disabled).toBe(true); }
    expect(form.controlsByColumn.sprk_name[0].disabled).toBe(false);
    expect(form.controlsByColumn.sprk_clientid[0].disabled).toBe(false);
  });

  it('never locks a column the BFF lets a person edit (name, client, matter, dates other than the base dates, agent)', () => {
    const { ns } = load(retrieveFromRows());
    for (const column of ['sprk_name', 'sprk_clientid', 'sprk_matterid', 'sprk_publicationdate', 'sprk_grantdate', 'sprk_agentid', 'sprk_languagecode']) {
      expect(ns.RIGHT_READ_ONLY).not.toContain(column);
      expect(ns.FAMILY_READ_ONLY).not.toContain(column);
    }
  });
});

/**
 * Task 060 (spaarke-ip-module-r1, FR-21): the IP Renewal form. A renewal row is written by the rules engine and the BFF decision
 * path; a person edits the payer, the money and the agent confirmation. The decision group, the pipeline, the outcome and every
 * date and basis column are locked, so a form save cannot move a period or record a decision around the BFF (FR-07).
 */
describe('sprk_ipright_form.js: the IP Renewal form (task 060)', () => {
  const PERSON_EDITS = [
    'sprk_name', 'sprk_payerkind', 'sprk_payerreference', 'sprk_officialfee', 'sprk_servicefee', 'sprk_surcharge', 'sprk_amountbasis',
    'sprk_quoteurl', 'sprk_orderurl', 'sprk_invoiceid', 'sprk_agentconfirmation', 'sprk_agentconfirmedby', 'sprk_agentconfirmedon',
  ];

  it('locks the period, the engine dates, the decision group, the outcome, the pipeline and the basis facts', async () => {
    const { ns } = load(retrieveFromRows());
    const mustLock = [
      'sprk_rightid', 'sprk_periodnumber', 'sprk_basisdate', 'sprk_duedate', 'sprk_graceperiodend', 'sprk_instructiondeadline',
      'sprk_manuallypinned', 'sprk_decision', 'sprk_decisionactor', 'sprk_decidedbyid', 'sprk_decidedon', 'sprk_decisionreason',
      'sprk_outcome', 'sprk_pipeline', 'sprk_paidon', 'sprk_entitysizeapplied', 'sprk_engineruleref', 'sprk_engineruleversion',
      'sprk_regardingipfamily',
    ];
    for (const column of mustLock) { expect(ns.RENEWAL_READ_ONLY).toContain(column); }
    const form = formWith({ sections: [], columns: [...ns.RENEWAL_READ_ONLY, ...PERSON_EDITS] });
    ns.onLoadRenewal(form.executionContext);
    for (const column of ns.RENEWAL_READ_ONLY) { expect(form.controlsByColumn[column][0].disabled).toBe(true); }
    for (const column of PERSON_EDITS) { expect(form.controlsByColumn[column][0].disabled).toBe(false); }
  });

  it('never locks a column a person edits (payer, money, agent confirmation)', () => {
    const { ns } = load(retrieveFromRows());
    for (const column of PERSON_EDITS) { expect(ns.RENEWAL_READ_ONLY).not.toContain(column); }
  });

  it('every locked column is a column Set-IpRenewalSchema.ps1 creates (the list cannot drift from the table)', () => {
    const { ns } = load(retrieveFromRows());
    const schema = fs.readFileSync(RENEWAL_SCHEMA, 'utf8');
    for (const column of [...ns.RENEWAL_READ_ONLY, ...PERSON_EDITS.filter((c) => c !== 'sprk_name')]) {
      expect([column, schema.includes("'" + column + "'")]).toEqual([column, true]);
    }
  });

  it('opens without a filing type read and without a write call', () => {
    const retrieve = retrieveFromRows();
    const { ns, writes } = load(retrieve);
    ns.onLoadRenewal(formWith({ sections: [], columns: ['sprk_pipeline'] }).executionContext);
    expect(retrieve).not.toHaveBeenCalled();
    for (const [name, fn] of Object.entries(writes)) { expect([name, fn.mock.calls.length]).toEqual([name, 0]); }
  });
});

describe('sprk_ipright_form.js: no write call (ADR-002, FR-07)', () => {
  it('only retrieveRecord is called, through onLoad, a filing-type change and the family onLoad', async () => {
    const retrieve = retrieveFromRows();
    const { ns, writes } = load(retrieve);
    const form = formWith({ sections: ALL_SECTIONS, filingType: FT_US_CON, columns: ['sprk_familyid'] });
    await ns.onLoad(form.executionContext);
    form.fireChange('sprk_filingtypeid');
    await new Promise((r) => setTimeout(r, 0));
    ns.onLoadFamily(formWith({ sections: [], columns: ['sprk_iptype'] }).executionContext);

    expect(retrieve).toHaveBeenCalled();
    for (const [name, fn] of Object.entries(writes)) { expect([name, fn.mock.calls.length]).toEqual([name, 0]); }
  });

  it('the source contains no Xrm.WebApi write call and no save call', () => {
    const source = fs
      .readFileSync(SCRIPT, 'utf8')
      .replace(/\/\*[\s\S]*?\*\//g, '')
      .replace(/^\s*\/\/.*$/gm, '');
    expect(source).not.toMatch(/\.(createRecord|updateRecord|deleteRecord|upsertRecord|execute|executeMultiple|createMultipleRecords|updateMultipleRecords)\s*\(/);
    expect(source).not.toMatch(/\.(save|saveAndClose|setValue)\s*\(/);
    expect(source).not.toMatch(/\bfetch\s*\(|XMLHttpRequest/);
    expect(source).toMatch(/Xrm\.WebApi\.retrieveRecord/);
  });
});

describe('the section vocabulary: forms and filing types agree (task 040 criterion 6)', () => {
  const seed = JSON.parse(fs.readFileSync(SEED, 'utf8'));
  const seedRows: Array<{ sprk_code: string; sprk_formsections: string }> = Array.isArray(seed) ? seed : seed.rows ?? Object.values(seed).find(Array.isArray);
  const vocabulary = new Set(seedRows.flatMap((r) => r.sprk_formsections.split(',').map((s) => s.trim().toLowerCase())));

  it('every filing type lists Core, so a form never opens with nothing shown', () => {
    expect(seedRows.length).toBeGreaterThan(40);
    for (const row of seedRows) { expect([row.sprk_code, row.sprk_formsections.toLowerCase().split(',').map((s) => s.trim()).includes('core')]).toEqual([row.sprk_code, true]); }
  });

  it('every sec_<name> section the deploy script builds is a name some filing-type row lists', () => {
    const deploy = fs.readFileSync(DEPLOY, 'utf8');
    const names = [...deploy.matchAll(/'sec_([a-z0-9]+)'/g)].map((m) => m[1]);
    expect(names.length).toBeGreaterThanOrEqual(8);
    for (const name of new Set(names)) { expect([name, vocabulary.has(name)]).toEqual([name, true]); }
  });
});

/**
 * Task 054 (spaarke-ip-module-r1, FR-24): the trademark and design forms. The form is one main form whose `sec_<name>` sections
 * follow the filing type, so what a trademark or design user sees is decided by the filing-type rows. These tests run the REAL
 * script against EVERY row of the filing-type seed with the section names the deploy script builds on the form, and check the
 * acceptance criteria: a trademark or design right shows no patent section, a patent-like right shows no trademark or design
 * section, the class and design item subgrids show on the types that need them, and designations only on an international
 * registration.
 */
describe('trademark and design forms (task 054): every filing type of the seed, the real script and the sections the deploy script builds', () => {
  type Row = { sprk_code: string; sprk_iptype: number; sprk_formsections: string; sprk_route: number };
  const TRADEMARK = 659490003;
  const DESIGN = 659490002;
  const PATENT_ONLY = ['sec_patentfacts', 'sec_entitysize', 'sec_pctfacts'];
  const MARK_DESIGN_ONLY = ['sec_trademarkfacts', 'sec_classes', 'sec_designfacts', 'sec_designitems', 'sec_designations'];

  const seed = JSON.parse(fs.readFileSync(SEED, 'utf8'));
  const rowsAll: Row[] = (Array.isArray(seed) ? seed : seed.rows) as Row[];
  const deploy = fs.readFileSync(DEPLOY, 'utf8');
  const formSections = [...new Set([...deploy.matchAll(/'(sec_[a-z0-9]+)'/g)].map((m) => m[1]))];

  async function sectionsFor(row: Row) {
    const id = 'bbbbbbbb-0000-0000-0000-000000000001';
    const { ns } = load(jest.fn().mockResolvedValue({ sprk_formsections: row.sprk_formsections, sprk_route: row.sprk_route }));
    const form = formWith({ sections: formSections, filingType: id });
    await ns.onLoad(form.executionContext);
    const shown = formSections.filter((s) => form.visible(s));
    return { shown, hidden: formSections.filter((s) => !form.visible(s)) };
  }

  it('the form builds the trademark and design sections the filing types list', () => {
    expect(rowsAll.length).toBeGreaterThan(40);
    for (const name of ['sec_trademarkfacts', 'sec_classes', 'sec_designitems', 'sec_designations']) { expect(formSections).toContain(name); }
  });

  it('a trademark right shows no patent section and a design right shows no patent section, on every trademark and design filing type', async () => {
    const rows = rowsAll.filter((r) => r.sprk_iptype === TRADEMARK || r.sprk_iptype === DESIGN);
    expect(rows.length).toBeGreaterThanOrEqual(23);
    for (const row of rows) {
      const { shown } = await sectionsFor(row);
      expect([row.sprk_code, shown.filter((s) => PATENT_ONLY.includes(s))]).toEqual([row.sprk_code, []]);
      expect([row.sprk_code, shown.includes('sec_core')]).toEqual([row.sprk_code, true]);
    }
  });

  it('a patent, utility model or SPC right shows no trademark or design section, on every such filing type', async () => {
    const rows = rowsAll.filter((r) => r.sprk_iptype !== TRADEMARK && r.sprk_iptype !== DESIGN);
    expect(rows.length).toBeGreaterThanOrEqual(24);
    for (const row of rows) {
      const { shown } = await sectionsFor(row);
      expect([row.sprk_code, shown.filter((s) => MARK_DESIGN_ONLY.includes(s))]).toEqual([row.sprk_code, []]);
    }
  });

  it('every trademark type shows the mark facts and the class subgrid; every design type shows the design item subgrid', async () => {
    for (const row of rowsAll.filter((r) => r.sprk_iptype === TRADEMARK)) {
      const { shown } = await sectionsFor(row);
      expect([row.sprk_code, shown.includes('sec_trademarkfacts'), shown.includes('sec_classes'), shown.includes('sec_designitems')]).toEqual([row.sprk_code, true, true, false]);
    }
    for (const row of rowsAll.filter((r) => r.sprk_iptype === DESIGN)) {
      const { shown } = await sectionsFor(row);
      expect([row.sprk_code, shown.includes('sec_designitems'), shown.includes('sec_classes'), shown.includes('sec_trademarkfacts')]).toEqual([row.sprk_code, true, false, false]);
    }
  });

  it('designations show under an international registration only (the Madrid and Hague IR filing types), never on a designation itself', async () => {
    const withDesignations = rowsAll.filter((r) => r.sprk_formsections.toLowerCase().split(',').map((s) => s.trim()).includes('designations'));
    expect(withDesignations.map((r) => r.sprk_code).sort()).toEqual(['WO-DES-IR', 'WO-TM-IR']);
    for (const row of rowsAll) {
      const { shown } = await sectionsFor(row);
      expect([row.sprk_code, shown.includes('sec_designations')]).toEqual([row.sprk_code, withDesignations.includes(row)]);
    }
    for (const code of ['XX-TM-MD', 'XX-DES-HD']) {
      const row = rowsAll.find((r) => r.sprk_code === code)!;
      expect([code, (await sectionsFor(row)).shown.includes('sec_parent')]).toEqual([code, true]); // a designation shows its parent IR
    }
  });

  it('opening a trademark and then a patent on the same page switches the trademark sections off again', async () => {
    const tm = rowsAll.find((r) => r.sprk_code === 'WO-TM-IR')!;
    const pat = rowsAll.find((r) => r.sprk_iptype === 659490000 && r.sprk_formsections.includes('PatentFacts'))!;
    const a = await sectionsFor(tm);
    const b = await sectionsFor(pat);
    expect(a.shown).toEqual(expect.arrayContaining(['sec_classes', 'sec_designations']));
    expect(b.shown).toContain('sec_patentfacts');
    expect(b.shown).not.toContain('sec_classes');
  });
});
