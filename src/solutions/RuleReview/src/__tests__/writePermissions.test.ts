/**
 * ISS-076 (#4301): the Rule Review page shows a write control only when the server's flag for it is true. The rule set read carries the
 * caller's write flags (`permissions`, one per write route family); a successful list grants nothing; missing or garbled flags, a rule set
 * not yet read, a failed read and a billing-admin 403 show none. The markup is read from server rendering (a node environment, as the other page
 * tests); the shared `@spaarke/ui-components` is replaced by probes so no `dist` build is needed.
 */

import * as React from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { SET_ID, detail, proposal, summary } from './testKit';
import {
  NO_PERMISSIONS,
  accessAfterList,
  createRuleSetApi,
  effectivePermissions,
  parsePermissions,
  publishButtonShown,
  readOnlyBanner,
  writeControls,
  type RuleSetPermissions,
} from '../services/ruleSetApi';
import type { FirmLookup } from '../services/firmLookup';

jest.mock(
  '@spaarke/ui-components',
  () => ({
    __esModule: true,
    thinScrollbarStyle: {},
    StatusBadge: (props: { label: string }) => React.createElement('span', null, props.label),
    DataverseLookupField: () => React.createElement('div', { 'data-probe': 'firm-field' }),
    PanelSplitter: () => null,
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

import { AssignmentPanel } from '../components/AssignmentPanel';
import { ProposalDetailPane } from '../components/ProposalDetailPane';

const FLAGS: (keyof RuleSetPermissions)[] = ['canEditRule', 'canDecideRule', 'canPublish', 'canAssign', 'canSetVisibility'];
const only = (flag: keyof RuleSetPermissions): RuleSetPermissions => ({ ...NO_PERMISSIONS, [flag]: true });
const ALL: RuleSetPermissions = { canEditRule: true, canDecideRule: true, canPublish: true, canAssign: true, canSetVisibility: true };

const firmLookup: FirmLookup = { navigationService: undefined, search: jest.fn(async () => []), names: jest.fn(async () => ({})) };

const has = (html: string, testId: string): boolean => html.includes(`data-testid="${testId}"`);
const tagOf = (html: string, testId: string): string => new RegExp(`<[a-z]+[^>]*data-testid="${testId}"[^>]*>`).exec(html)?.[0] ?? '';

function pane(controls: RuleSetPermissions): string {
  return renderToStaticMarkup(
    React.createElement(ProposalDetailPane, {
      proposal: proposal(),
      canEdit: controls.canEditRule,
      canDecide: controls.canDecideRule,
      editable: true,
      busy: false,
      ruleSetName: 'Acme guidelines',
      onAccept: jest.fn(),
      onReject: jest.fn(),
      onSave: jest.fn(async () => undefined),
    })
  );
}

function panel(controls: RuleSetPermissions): string {
  return renderToStaticMarkup(
    React.createElement(AssignmentPanel, {
      ruleSet: summary(),
      firmName: null,
      firmLookup,
      canAssign: controls.canAssign,
      canSetVisibility: controls.canSetVisibility,
      busy: false,
      onAssign: jest.fn(),
      onVisibility: jest.fn(),
    })
  );
}

/** Every write control the rule detail and the assignment panel can show, by its test id. */
function writeControlsShown(controls: RuleSetPermissions): string[] {
  const p = pane(controls);
  const a = panel(controls);
  const shown: string[] = [];
  if (has(p, 'save-edit')) shown.push('save-edit');
  if (has(p, 'accept')) shown.push('accept');
  if (has(p, 'reject')) shown.push('reject');
  if (has(a, 'assign-save')) shown.push('assign-save');
  if (!tagOf(a, 'visibility-switch').includes('disabled')) shown.push('visibility-switch');
  return shown;
}

describe('parsePermissions and the rule set read (ISS-076)', () => {
  it('must-fire: missing permissions are all false', () => {
    expect(parsePermissions(undefined)).toEqual(NO_PERMISSIONS);
    expect(parsePermissions(null)).toEqual(NO_PERMISSIONS);
  });

  it('must-fire: garbled permissions are false (only an exact true counts)', () => {
    expect(parsePermissions('yes')).toEqual(NO_PERMISSIONS);
    expect(parsePermissions([true])).toEqual(NO_PERMISSIONS);
    expect(parsePermissions({ canEditRule: 'true', canDecideRule: 1, canPublish: {}, canAssign: null })).toEqual(NO_PERMISSIONS);
  });

  it('must-not-fire: an exact true is kept, flag by flag', () => {
    for (const flag of FLAGS) {
      expect(parsePermissions({ [flag]: true })).toEqual(only(flag));
    }
  });

  it('api.get reads the server flags strictly, and a read without them has every flag false', async () => {
    const answer = (body: unknown) => jest.fn().mockResolvedValue({ json: async () => body });
    const without = await createRuleSetApi(answer({ ruleSet: summary(), notConverted: null, proposals: [] }), 'https://bff').get(SET_ID);
    const withFlags = await createRuleSetApi(
      answer({ ruleSet: summary(), notConverted: null, proposals: [], permissions: { canPublish: true, canAssign: 'true' } }),
      'https://bff'
    ).get(SET_ID);

    expect(without.ok && without.value.permissions).toEqual(NO_PERMISSIONS);
    expect(withFlags.ok && withFlags.value.permissions).toEqual(only('canPublish'));
    expect(withFlags.ok && withFlags.value.ruleSet).toEqual(summary());
  });
});

describe('writeControls and the read-only banner (ISS-076)', () => {
  it('must-fire: flags not known yet (loading, a failed read, a list that merely succeeded) show no write control', () => {
    expect(writeControls('unknown', null)).toEqual(NO_PERMISSIONS);
    expect(writeControls('admin', null)).toEqual(NO_PERMISSIONS);
    expect(writeControls('unknown', undefined)).toEqual(NO_PERMISSIONS);
  });

  it('must-fire: the billing-admin 403 still hides every write control, whatever the flags say (backstop)', () => {
    expect(writeControls('readOnly', ALL)).toEqual(NO_PERMISSIONS);
  });

  it('must-not-fire: known flags are shown exactly', () => {
    expect(writeControls('unknown', ALL)).toEqual(ALL);
    for (const flag of FLAGS) {
      expect(writeControls('unknown', only(flag))).toEqual(only(flag));
    }
  });

  it('the banner shows for a billing-admin 403, and for an open rule set whose flags are all false; not while they are unknown', () => {
    expect(readOnlyBanner('readOnly', ALL)).toBe('notAdmin');
    expect(readOnlyBanner('unknown', { ...NO_PERMISSIONS })).toBe('noRights');
    expect(readOnlyBanner('unknown', null)).toBeNull();
    for (const flag of FLAGS) {
      expect(readOnlyBanner('unknown', only(flag))).toBeNull();
    }
  });
});

describe('the write controls of the rule detail and the assignment panel (ISS-076)', () => {
  it('must-fire: a reader (every flag false) sees no write control, and the read-only line', () => {
    expect(writeControlsShown(NO_PERMISSIONS)).toEqual([]);
    const html = pane(NO_PERMISSIONS);
    expect(has(html, 'detail-readonly')).toBe(true);
    expect(tagOf(html, 'edit-headline')).toContain('disabled');
    expect(has(panel(NO_PERMISSIONS), 'assign-save')).toBe(false);
  });

  it.each([
    ['canEditRule', ['save-edit']],
    ['canDecideRule', ['accept', 'reject']],
    ['canAssign', ['assign-save']],
    ['canSetVisibility', ['visibility-switch']],
    ['canPublish', []], // Publish is on the rule set header; see publishButtonShown below
  ] as [keyof RuleSetPermissions, string[]][])('each flag alone shows only its own control: %s', (flag, expected) => {
    expect(writeControlsShown(only(flag)).sort()).toEqual([...expected].sort());
  });

  it('must-not-fire: every flag true shows every control', () => {
    expect(writeControlsShown(ALL).sort()).toEqual(['accept', 'assign-save', 'reject', 'save-edit', 'visibility-switch']);
    expect(has(pane(ALL), 'detail-readonly')).toBe(false);
  });

  it('decide-only leaves the rule fields read-only (no edit without canEditRule)', () => {
    const html = pane(only('canDecideRule'));
    expect(tagOf(html, 'edit-headline')).toContain('disabled');
    expect(has(html, 'reset-edit')).toBe(false);
  });
});

describe('the in-force hint names only what the caller can do (ISS-076 review F1)', () => {
  const inForce = proposal({ inForce: true });
  const render = (canEdit: boolean, canDecide: boolean): string =>
    renderToStaticMarkup(
      React.createElement(ProposalDetailPane, {
        proposal: inForce,
        canEdit,
        canDecide,
        editable: true,
        busy: false,
        ruleSetName: 'Acme guidelines',
        onAccept: jest.fn(),
        onReject: jest.fn(),
        onSave: jest.fn(async () => undefined),
      })
    );

  it('must-fire: a decide-only caller is not sent to an edit control they do not have', () => {
    const html = render(false, true);
    expect(html).toContain('This version is in force.');
    expect(html).not.toContain('Edit it to draft a new version');
  });

  it('must-not-fire: a caller who can edit is still told to edit it to draft a new version', () => {
    expect(render(true, true)).toContain('This version is in force. Edit it to draft a new version.');
    expect(render(true, false)).not.toContain('This version is in force');
  });
});

describe('which flags the page trusts (effectivePermissions, ISS-076 review F2)', () => {
  const read = { permissions: ALL };

  it('must-fire: no detail yet (before the first read) gives no flags, so no write control shows', () => {
    expect(effectivePermissions(null, false)).toBeNull();
    expect(effectivePermissions(undefined, false)).toBeNull();
    expect(writeControls('admin', effectivePermissions(null, false))).toEqual(NO_PERMISSIONS);
    expect(writeControls('unknown', effectivePermissions(null, false))).toEqual(NO_PERMISSIONS);
  });

  it('must-fire: a failed read hides the earlier flags, even though the earlier detail is still shown', () => {
    expect(effectivePermissions(read, true)).toBeNull();
    expect(writeControls('admin', effectivePermissions(read, true))).toEqual(NO_PERMISSIONS);
  });

  it('must-not-fire: a successful read (or a reload in flight, which keeps the last read) keeps the server flags', () => {
    expect(effectivePermissions(read, false)).toBe(ALL);
    expect(writeControls('admin', effectivePermissions(read, false))).toEqual(ALL);
    expect(effectivePermissions(detail(), false)).toEqual(NO_PERMISSIONS);
  });
});

describe('the Publish button (publishButtonShown, ISS-076 review F2)', () => {
  it('must-fire: hidden without canPublish, whatever the rule set status', () => {
    for (const flag of FLAGS.filter(f => f !== 'canPublish')) {
      expect(publishButtonShown(only(flag), false)).toBe(false);
    }
    expect(publishButtonShown(NO_PERMISSIONS, false)).toBe(false);
  });

  it('must-fire: hidden for a retired rule set even with canPublish', () => {
    expect(publishButtonShown(ALL, true)).toBe(false);
  });

  it('must-fire: hidden after a billing-admin 403 (writeControls clears canPublish) and before the flags are known', () => {
    expect(publishButtonShown(writeControls('readOnly', ALL), false)).toBe(false);
    expect(publishButtonShown(writeControls('admin', effectivePermissions(null, false)), false)).toBe(false);
  });

  it('must-not-fire: shown with canPublish on a rule set that is not retired', () => {
    expect(publishButtonShown(only('canPublish'), false)).toBe(true);
    expect(publishButtonShown(writeControls('admin', only('canPublish')), false)).toBe(true);
  });
});

describe('the page access after a successful list (accessAfterList, ISS-076 review F2)', () => {
  it('must-fire: a successful list does not promote the page to admin', () => {
    expect(accessAfterList('unknown')).toBe('unknown');
    expect(writeControls(accessAfterList('unknown'), null)).toEqual(NO_PERMISSIONS);
  });

  it('must-not-fire: a successful list does not lift a billing-admin 403 either', () => {
    expect(accessAfterList('readOnly')).toBe('readOnly');
    expect(accessAfterList('admin')).toBe('admin');
  });

  it('the test kit detail carries no flags by default (a fixture never grants writes by accident)', () => {
    expect(detail().permissions).toEqual(NO_PERMISSIONS);
  });
});
