/**
 * ISS-076 (#4301) review F3: the rule set page wires each server flag to its own control. `RuleSetDetailView` is rendered (server rendering, a
 * node environment as the other page tests, no DOM library) on a rule set already read (`initialDetail`: effects do not run in server
 * rendering), with one flag true at a time, and the markup says which write controls it offers. A swap of two flags between the props that
 * `RuleSetDetailView` passes (`canEdit`/`canDecide`, `canAssign`/`canSetVisibility`) shows here; the pieces' own tests (writePermissions.test.ts)
 * cannot see it. The shared `@spaarke/ui-components` is replaced by probes so no `dist` build is needed.
 */

import * as React from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { detail, proposal, mockApi } from './testKit';
import { NO_PERMISSIONS, type PageAccess, type RuleSetPermissions } from '../services/ruleSetApi';
import type { FirmLookup } from '../services/firmLookup';
import type { ProcedureLinks, ProcedureOf } from '../services/procedureLinks';

jest.mock(
  '@spaarke/ui-components',
  () => ({
    __esModule: true,
    thinScrollbarStyle: {},
    StatusBadge: (props: { label: string }) => React.createElement('span', null, props.label),
    DataverseLookupField: () => React.createElement('div', { 'data-probe': 'firm-field' }),
    PanelSplitter: () => null,
    FormModal: () => null,
    useTwoPanelLayout: () => ({
      containerRef: { current: null },
      primaryWidth: 1,
      detailWidth: 1,
      splitterHandlers: {},
      isDragging: false,
      currentRatio: 0.5,
    }),
  }),
  { virtual: true }
);

import { RuleSetDetailView } from '../components/RuleSetDetailView';

const FLAGS: (keyof RuleSetPermissions)[] = ['canEditRule', 'canDecideRule', 'canPublish', 'canAssign', 'canSetVisibility'];
const only = (flag: keyof RuleSetPermissions): RuleSetPermissions => ({ ...NO_PERMISSIONS, [flag]: true });
const ALL: RuleSetPermissions = { canEditRule: true, canDecideRule: true, canPublish: true, canAssign: true, canSetVisibility: true };

const firmLookup: FirmLookup = { navigationService: undefined, search: jest.fn(async () => []), names: jest.fn(async () => ({})) };
const procedureLinks: ProcedureLinks = { all: jest.fn(async () => ({})), of: jest.fn(async () => null) };

const PROCEDURE = { name: 'P', appliesTo: 'All records', firmId: null };

/**
 * The control is offered: in the markup (by test id) and, for the ones that are always there but can be disabled, not disabled. Save and
 * Save assignment are disabled until something is changed, so for them presence is the answer.
 */
const PRESENCE_ONLY = ['save-edit', 'assign-save'];
function offered(html: string, testId: string): boolean {
  const tag = new RegExp(`<[a-z]+[^>]*data-testid="${testId}"[^>]*>`).exec(html)?.[0];
  return tag !== undefined && (PRESENCE_ONLY.includes(testId) || !/\sdisabled(=|\s|>)/.test(tag));
}

/**
 * The page on a rule set with a rule to decide (the one shown) and an accepted rule to publish, as the caller whose flags are `permissions`,
 * and the write controls it offers (present, and enabled where the control can be disabled).
 */
function controlsOffered(permissions: RuleSetPermissions, access: PageAccess = 'unknown', procedure: ProcedureOf = null): string[] {
  const html = render(permissions, access, procedure);
  return ['save-edit', 'accept', 'reject', 'publish', 'assign-save', 'visibility-switch'].filter(id => offered(html, id)).sort();
}

function render(permissions: RuleSetPermissions, access: PageAccess, procedure: ProcedureOf): string {
  const read = detail(
    [proposal(), proposal({ policyId: '33333333-3333-3333-3333-333333333333', policyCode: 'POL-2', state: 'Accepted', versionId: 'v-2' })],
    { permissions }
  );
  return renderToStaticMarkup(
    React.createElement(RuleSetDetailView, {
      api: mockApi(),
      firmLookup,
      procedureLinks,
      ruleSetId: read.ruleSet.id,
      access,
      onBack: jest.fn(),
      onFailure: jest.fn(),
      onListChanged: jest.fn(),
      initialDetail: read,
      initialProcedure: procedure,
    })
  );
}

describe('RuleSetDetailView offers each write control only for its own flag (ISS-076 review F3)', () => {
  it('must-fire: a reader (no flag) is offered nothing, and every flag true is offered everything', () => {
    expect(controlsOffered(NO_PERMISSIONS)).toEqual([]);
    expect(controlsOffered(ALL)).toEqual(['accept', 'assign-save', 'publish', 'reject', 'save-edit', 'visibility-switch']);
  });

  it.each([
    ['canEditRule', ['save-edit']],
    ['canDecideRule', ['accept', 'reject']],
    ['canPublish', ['publish']],
    ['canAssign', ['assign-save']],
    ['canSetVisibility', ['visibility-switch']],
  ] as [keyof RuleSetPermissions, string[]][])('must-fire: %s alone offers only %j', (flag, expected) => {
    expect(controlsOffered(only(flag))).toEqual([...expected].sort());
  });

  it('every flag is covered by a case above (a new flag needs a control)', () => {
    expect(FLAGS).toHaveLength(5);
  });

  it('must-fire: after a billing-admin 403 (readOnly) nothing is offered, whatever the flags say', () => {
    expect(controlsOffered(ALL, 'readOnly')).toEqual([]);
  });

  it.each([
    ['a Procedure\'s rule set with a Draft version', { ...PROCEDURE, hasDraftVersion: true }, ['accept', 'reject', 'save-edit']],
    ['a Procedure\'s rule set, Draft version not known', PROCEDURE, ['accept', 'reject', 'save-edit']],
    ['a rule set whose Procedure could not be read', 'unknown', ['accept', 'publish', 'reject', 'save-edit']],
  ] as [string, ProcedureOf, string[]][])(
    'must-fire: %s offers no assignment and no visibility change, and keeps the rule controls (#4531)',
    (_, procedure, expected) => {
      expect(controlsOffered(ALL, 'unknown', procedure)).toEqual(expected);
    }
  );

  it('must-fire: a Procedure with no Draft version offers no change the server would refuse, and says where to make it (#4571)', () => {
    const none: ProcedureOf = { ...PROCEDURE, hasDraftVersion: false };
    expect(controlsOffered(ALL, 'unknown', none)).toEqual([]);
    const html = render(ALL, 'unknown', none);
    expect(html).toContain('data-testid="detail-no-draft"');
    expect(html).toContain('Add a version in the Procedures page');
    expect(html).not.toContain('Edit it to draft a new version');
    expect(html).not.toContain('publish-in-procedures');
  });

  it('a Procedure\'s rules say where they are published, only to a caller who may publish (#4571)', () => {
    const draft: ProcedureOf = { ...PROCEDURE, hasDraftVersion: true };
    expect(render(ALL, 'unknown', draft)).toContain('publish-in-procedures');
    expect(render(only('canEditRule'), 'unknown', draft)).not.toContain('publish-in-procedures');
    expect(render(ALL, 'unknown', draft)).not.toContain('detail-no-draft');
    expect(render(ALL, 'unknown', null)).not.toContain('publish-in-procedures');
  });

  it('a reader sees the read-only line, not the Draft version one', () => {
    const html = render(NO_PERMISSIONS, 'unknown', { ...PROCEDURE, hasDraftVersion: false });
    expect(html).toContain('detail-readonly');
    expect(html).not.toContain('detail-no-draft');
  });
});
