/**
 * #4531: a Procedure's rule set shows the Procedure's own "Applies to", which billing uses, never the rule set's older scope.
 */

import * as React from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { SET_ID, summary } from './testKit';

jest.mock('@spaarke/ui-components', () => ({
  __esModule: true,
  thinScrollbarStyle: {},
  StatusBadge: () => null,
  DataverseLookupField: () => React.createElement('div', { 'data-probe': 'firm-field' }),
}));

import { AssignmentPanel } from '../components/AssignmentPanel';
import { describeAppliesTo } from '../components/useFirmNames';
import { createProcedureLinks, describeProcedureScope, hasNoDraftVersion, isProcedureSet, type ProcedureLink, type ProcedureOf } from '../services/procedureLinks';

const FIRM = '0adc0040-9fd7-f111-84e8-00224829aef9';
const NAMES = { [FIRM]: 'Acme LLP' };
const link = (overrides: Partial<ProcedureLink> = {}): ProcedureLink => ({
  name: 'Outside counsel guideline', appliesTo: 'Assigned records only', firmId: null, ...overrides,
});
const row = (procedure: unknown, id = SET_ID) => ({ sprk_rulesetid: id, _sprk_procedure_value: 'p', sprk_Procedure: procedure });

describe('createProcedureLinks', () => {
  const reader = (entities: unknown[]) => {
    const retrieveMultipleRecords = jest.fn(async (_table: string, _options?: string) => ({ entities }) as never);
    return { retrieveMultipleRecords, links: createProcedureLinks({ retrieveMultipleRecords }) };
  };

  it.each([
    [100000000, 'All records'],
    [100000001, 'Firm'],
    [100000002, 'Assigned records only'],
    [999, null],
  ])('reads option %s as %j', async (option, expected) => {
    const { links } = reader([row({ sprk_name: 'P', sprk_appliesto: option, _sprk_firm_value: FIRM.toUpperCase() })]);
    expect(await links.all()).toEqual({ [SET_ID]: { name: 'P', appliesTo: expected, firmId: FIRM } });
  });

  it('must-fire: a Procedure the caller cannot read is still a Procedure rule set, with nothing known about it', async () => {
    const { links } = reader([row(null)]);
    expect(await links.of(SET_ID)).toEqual({ name: null, appliesTo: null, firmId: null });
  });

  it('must-fire: a rule set that is not returned is unknown; only a returned one without a Procedure has none', async () => {
    expect(await reader([]).links.of(SET_ID)).toBe('unknown');
    expect(await reader([{ sprk_rulesetid: SET_ID, _sprk_procedure_value: null, sprk_Procedure: null }]).links.of(SET_ID)).toBeNull();
  });

  it('asks for the one rule set, and for the list only sets with a Procedure', async () => {
    const { links, retrieveMultipleRecords } = reader([]);
    await links.of(SET_ID.toUpperCase());
    await links.all();
    const [table, options] = retrieveMultipleRecords.mock.calls[0];
    expect(table).toBe('sprk_ruleset');
    expect(options).toContain(`$filter=sprk_rulesetid eq ${SET_ID}`);
    expect(retrieveMultipleRecords.mock.calls[1][1]).toContain('$filter=_sprk_procedure_value ne null');
  });

  it('must-fire: a failed read is unknown, never "no Procedure"', async () => {
    const links = createProcedureLinks({ retrieveMultipleRecords: jest.fn(async () => Promise.reject(new Error('x'))) });
    expect(await links.all()).toBe('unknown');
    expect(await links.of(SET_ID)).toBe('unknown');
  });

  describe('whether the Procedure has a Draft version (#4571)', () => {
    const PROCEDURE = '32d19103-6203-46b5-8c8f-4692cf951f00';
    const DRAFT = { sprk_status: 100000000 };
    const ACTIVE = { sprk_status: 100000001 };
    const withVersions = (versions: () => Promise<unknown[]>, procedureId: string = PROCEDURE.toUpperCase()) => {
      const retrieveMultipleRecords = jest.fn(async (table: string, _options?: string) =>
        ({ entities: table === 'sprk_procedureversion' ? await versions() : [{ ...row({ sprk_name: 'P' }), _sprk_procedure_value: procedureId }] }) as never
      );
      return { retrieveMultipleRecords, links: createProcedureLinks({ retrieveMultipleRecords }) };
    };

    it.each([
      ['a Draft next to a published one', [ACTIVE, DRAFT], true],
      ['only a published one', [ACTIVE], false],
      ['no version returned: not readable, so not known', [], undefined],
    ])('%s', async (_, versions, expected) => {
      const { links, retrieveMultipleRecords } = withVersions(async () => versions);
      expect(await links.of(SET_ID)).toMatchObject({ name: 'P' });
      expect(((await links.of(SET_ID)) as ProcedureLink).hasDraftVersion).toBe(expected);
      expect(retrieveMultipleRecords.mock.calls[1]).toEqual([
        'sprk_procedureversion', `?$select=sprk_status&$filter=_sprk_procedure_value eq ${PROCEDURE}`,
      ]);
    });

    it('must-fire: a failed version read keeps the Procedure and leaves the Draft unknown', async () => {
      const { links } = withVersions(async () => Promise.reject(new Error('x')));
      const of = (await links.of(SET_ID)) as ProcedureLink;
      expect(of.name).toBe('P');
      expect(hasNoDraftVersion(of)).toBe(false);
    });

    it('the list does not read versions', async () => {
      const { links, retrieveMultipleRecords } = withVersions(async () => [ACTIVE]);
      await links.all();
      expect(retrieveMultipleRecords).toHaveBeenCalledTimes(1);
    });

    it('only a known answer locks the rules; only a known Procedure takes Publish away', () => {
      expect([link({ hasDraftVersion: false }), link({ hasDraftVersion: true }), link(), null, 'unknown' as const].map(hasNoDraftVersion)).toEqual([
        true, false, false, false, false,
      ]);
      expect([link(), null, 'unknown' as const].map(isProcedureSet)).toEqual([true, false, false]);
    });
  });

  it('never puts an id that is not a GUID in the filter', async () => {
    const { links, retrieveMultipleRecords } = reader([]);
    expect(await links.of("x' or 1 eq 1")).toBe('unknown');
    expect(retrieveMultipleRecords).not.toHaveBeenCalled();
  });
});

describe('the words', () => {
  it.each([
    [link(), 'Assigned records only'],
    [link({ firmId: FIRM }), 'Assigned records only (firm: Acme LLP)'],
    [link({ appliesTo: 'Firm', firmId: FIRM }), 'Firm: Acme LLP'],
    [link({ appliesTo: 'Firm' }), 'Firm (none chosen)'],
    [link({ appliesTo: null, firmId: FIRM }), 'Set on its Procedure'],
  ])('%j reads %j', (value, expected) => {
    expect(describeProcedureScope(value, NAMES)).toBe(expected);
  });

  it('must-fire: the list shows the Procedure\'s setting, not the rule set\'s own "Client default"', () => {
    expect(describeAppliesTo(summary(), { [SET_ID]: link() }, {})).toBe('Assigned records only');
    expect(describeAppliesTo(summary(), 'unknown', {})).toBe('Could not be read');
  });

  it('must-not-fire: a rule set with no Procedure keeps its own scope in the list', () => {
    expect(describeAppliesTo(summary(), {}, {})).toBe('Client default');
    expect(describeAppliesTo(summary({ scope: 'Firm', firmId: FIRM }), {}, NAMES)).toBe('Firm: Acme LLP');
  });
});

describe('AssignmentPanel', () => {
  const render = (procedure: ProcedureOf, scope: 'ClientDefault' | 'Firm' = 'ClientDefault'): string =>
    renderToStaticMarkup(
      React.createElement(AssignmentPanel, {
        ruleSet: summary({ scope, firmId: scope === 'Firm' ? FIRM : null }),
        procedure,
        firmNames: NAMES,
        firmName: null,
        firmLookup: { search: jest.fn(), names: jest.fn() },
        canAssign: true,
        canSetVisibility: true,
        busy: false,
        onAssign: jest.fn(),
        onVisibility: jest.fn(),
      })
    );

  it.each(['ClientDefault', 'Firm'] as const)('must-fire: a Procedure\'s rule set (own scope %s) shows the Procedure\'s setting as text only', scope => {
    const html = render(link(), scope);
    expect(html).toContain('Assigned records only');
    expect(html).toContain('Outside counsel guideline');
    expect(html).not.toContain('Client default');
    for (const control of ['assign-scope', 'assign-save', 'firm-field']) expect(html).not.toContain(control);
  });

  it('must-fire: when the Procedure could not be read it says so and shows neither setting', () => {
    const html = render('unknown');
    expect(html).toContain('Could not be read');
    expect(html).not.toContain('Client default');
    expect(html).not.toContain('assign-save');
  });

  it('must-not-fire: a rule set with no Procedure is assigned here as before', () => {
    const html = render(null);
    expect(html).toContain('Client default');
    expect(html).toContain('assign-save');
    expect(html).not.toContain('procedure-scope');
  });
});
