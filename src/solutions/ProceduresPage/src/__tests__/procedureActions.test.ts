/**
 * The decisions the Procedures views render (ebilling-r1 task 196): acceptance criteria 4 and 5, uac-r2 conditions 1 and 5, ontology-r1
 * condition 1 and points 2-5. The views call these functions; nothing in a view decides access, reload or wording on its own.
 */

import { describeFailure, toFailure } from '../services/procedureApi';
import {
  BILLING_ADMIN_ONLY_TITLE,
  accessAfterWriteFailure,
  afterWriteFailure,
  canCreateProcedure,
  groupPublishErrors,
  overlapLine,
  procedureControls,
  publishResultNotice,
  retireVersionMessage,
  versionControls,
  type WriteKind,
} from '../services/procedureActions';
import { V1, V2, problem, version, view } from './testKit';

const f = (status: number, code: string | null, extra: Record<string, unknown> = {}) => toFailure(problem(status, code, extra));
const network = () => toFailure(new TypeError('Failed to fetch'));

describe('403: billing administrators only, every write button hidden', () => {
  // RuleReview's rule (services/ruleSetApi.ts isBillingAdminRefusal; uac-r2 re-check round 3, F1): only the billing-admin reason.
  it('must-fire: the billing-admin 403 (insufficient_privilege) turns the page read-only and says so; never a success', () => {
    for (const kind of ['create', 'update', 'publish', 'retire'] as const) {
      const d = afterWriteFailure(kind, f(403, null, { reasonCode: 'sdap.access.deny.insufficient_privilege' }));
      expect(d.readOnly).toBe(true);
      expect(d.notice.title).toBe(BILLING_ADMIN_ONLY_TITLE);
      expect(d.notice.intent).not.toBe('success');
    }
    expect(accessAfterWriteFailure('admin', f(403, null, { reasonCode: 'sdap.access.deny.insufficient_privilege' }))).toBe('readOnly');
  });

  it('must-not-fire: any other 403 shows the server message with Retry and keeps the page as it was', () => {
    for (const reasonCode of ['sdap.access.deny.insufficient_rights', 'sdap.access.error.system_failure', null]) {
      const failure = f(403, null, { reasonCode, detail: 'The access check could not be completed.' });
      const d = afterWriteFailure('publish', failure);
      expect(d.readOnly).toBe(false);
      expect(d.reload).toBe(false);
      expect(d.notice.title).not.toBe(BILLING_ADMIN_ONLY_TITLE);
      // NoticeBar shows the server's message from notice.failure (describeFailure).
      expect(d.notice.failure).toBe(failure);
      expect(describeFailure(d.notice.failure!)).toContain('The access check could not be completed.');
      expect(d.notice.retry).toBe(true);
      expect(accessAfterWriteFailure('admin', failure)).toBe('admin');
    }
  });

  it('must-not-fire: the privilege reason on a non-403, a 409 or a 400 leaves the access as it was', () => {
    expect(accessAfterWriteFailure('admin', f(500, null, { reasonCode: 'sdap.access.deny.insufficient_privilege' }))).toBe('admin');
    expect(accessAfterWriteFailure('admin', f(409, 'procedure.concurrent_edit'))).toBe('admin');
    expect(accessAfterWriteFailure('admin', f(400, 'procedure.invalid'))).toBe('admin');
  });

  it('read-only: no Procedure button and no version button, on any version', () => {
    const v = view([version({ status: 'Draft' }), version({ id: V2, versionNumber: 2, status: 'Active' })]);
    expect(procedureControls('readOnly', v)).toEqual({ edit: false, addVersion: false, retire: false });
    for (const ver of v.versions) {
      expect(Object.values(versionControls('readOnly', v, ver, 'none')).some(Boolean)).toBe(false);
    }
  });

  it('before the Procedure\'s own read succeeded nothing is offered (a list row never enables a write)', () => {
    expect(procedureControls('admin', null)).toEqual({ edit: false, addVersion: false, retire: false });
    expect(Object.values(versionControls('unknown', null, version(), 'none')).some(Boolean)).toBe(false);
  });

  it('after the read, a billing administrator gets the writes the version\'s state allows', () => {
    const v = view([version({ status: 'Draft' })]);
    expect(procedureControls('admin', v)).toEqual({ edit: true, addVersion: false, retire: true });
    expect(versionControls('admin', v, v.versions[0], 'none')).toEqual({
      changeDates: true, upload: true, startDrafting: true, publish: true, publishEnabled: true, retire: true,
    });
  });
});

describe('writes show only on a positive billing-admin signal (review finding 1)', () => {
  const v = view([version({ status: 'Draft' })]);

  it('unknown (a successful read is not the signal): no Procedure button, no version button, no New Procedure', () => {
    expect(procedureControls('unknown', v)).toEqual({ edit: false, addVersion: false, retire: false });
    expect(Object.values(versionControls('unknown', v, v.versions[0], 'none')).some(Boolean)).toBe(false);
    expect(canCreateProcedure('unknown')).toBe(false);
    expect(canCreateProcedure('readOnly')).toBe(false);
  });

  it('must-fire: only admin shows them', () => {
    expect(canCreateProcedure('admin')).toBe(true);
    expect(procedureControls('admin', v).edit).toBe(true);
  });
});

describe('create is an unknown-outcome write (review finding 2)', () => {
  it('no response or a 5xx: the dialog closes, the list refreshes, the outcome is unknown, and there is no Retry', () => {
    for (const failure of [f(0, null), f(500, 'procedure.write_failed'), f(503, null)]) {
      const d = afterWriteFailure('create', failure);
      expect(d.keepDialog).toBe(false);
      expect(d.reload).toBe(true);
      expect(d.notice.retry).toBeFalsy();
      expect(d.notice.title).toBe('Whether the Procedure was created is not known');
      expect(d.notice.lines.join(' ')).toContain('check it for the Procedure before creating it again');
    }
  });

  it('must-not-fire: a 400 keeps the create dialog open with its field errors', () => {
    const d = afterWriteFailure('create', f(400, 'procedure.invalid', { errors: [{ field: 'name', message: 'Name is required.' }] }));
    expect(d.keepDialog).toBe(true);
    expect(d.reload).toBe(false);
  });

  it('a non-billing-admin 403 on create keeps the dialog but offers no Retry (no Retry on the create dialog)', () => {
    const d = afterWriteFailure('create', f(403, null, { reasonCode: 'sdap.access.error.system_failure' }));
    expect(d.keepDialog).toBe(true);
    expect(d.notice.retry).toBe(false);
  });
});

describe('drafting (ontology-r1 condition 1, ISS-074)', () => {
  const v = view([version({ status: 'Draft' })]);

  it('while drafting is pending Publish shows but is disabled, and upload / start drafting are hidden', () => {
    const c = versionControls('admin', v, v.versions[0], 'pending');
    expect(c.publish).toBe(true);
    expect(c.publishEnabled).toBe(false);
    expect(c.upload).toBe(false);
    expect(c.startDrafting).toBe(false);
  });

  it('once drafted Publish is enabled and drafting is not offered again', () => {
    const c = versionControls('admin', v, v.versions[0], 'drafted');
    expect(c.publishEnabled).toBe(true);
    expect(c.startDrafting).toBe(false);
  });

  it('when the poll ran out, Start drafting is offered again (the server gate still decides publish)', () => {
    expect(versionControls('admin', v, v.versions[0], 'notFinished').startDrafting).toBe(true);
  });

  it('when the run did not finish (no run pending, no marker), Start drafting is offered again', () => {
    const c = versionControls('admin', v, v.versions[0], 'didNotFinish');
    expect(c.startDrafting).toBe(true);
    expect(c.publishEnabled).toBe(true);
  });

  it('no document, no drafting', () => {
    const noFile = view([version({ fileId: null, fileName: null })]);
    expect(versionControls('admin', noFile, noFile.versions[0], 'none').startDrafting).toBe(false);
  });

  it('a 409 ruleset.drafting_in_progress on publish shows the server\'s message, says why, and reloads', () => {
    const d = afterWriteFailure('publish', f(409, 'ruleset.drafting_in_progress', { detail: 'Rules are being drafted.' }));
    expect(d.reload).toBe(true);
    expect(d.notice.lines.join(' ')).toContain('still being drafted');
    expect(d.notice.failure?.detail).toBe('Rules are being drafted.');
  });

  it('a 503 ruleset.drafting_state_unknown on publish shows the server\'s message and reloads, with no Retry', () => {
    const d = afterWriteFailure('publish', f(503, 'ruleset.drafting_state_unknown', { detail: 'Publish was refused.' }));
    expect(d.reload).toBe(true);
    expect(d.notice.retry).toBeFalsy();
    expect(d.notice.failure?.detail).toBe('Publish was refused.');
  });
});

describe('unknown outcomes on publish and retire reload, never a blind retry (ontology-r1 point 4)', () => {
  const kinds: WriteKind[] = ['publish', 'retireVersion', 'retire'];
  it.each(kinds)('%s: a lost response or a 5xx "may or may not" reloads and offers no Retry', kind => {
    for (const failure of [network(), f(500, 'procedure.write_failed', { detail: 'The publish may or may not have completed.' }), f(502, null)]) {
      const d = afterWriteFailure(kind, failure);
      expect(d.reload).toBe(true);
      expect(d.notice.retry).toBeFalsy();
      expect(d.notice.intent).not.toBe('success');
    }
  });

  it('must-not-fire: a network failure of a write whose outcome is not in doubt offers Retry and changes nothing', () => {
    const d = afterWriteFailure('update', network());
    expect(d.notice.retry).toBe(true);
    expect(d.reload).toBe(false);
  });
});

describe('the other refusals', () => {
  it('409 reloads and the page says what changed; scope_locked names the fields the admin changed', () => {
    const d = afterWriteFailure('update', f(409, 'procedure.scope_locked', { detail: 'Create a new Procedure to change who it governs.' }), { scopeFieldsChanged: ['Firm'] });
    expect(d.reload).toBe(true);
    expect(d.notice.lines[0]).toMatch(/^Firm cannot change/);
    expect(d.notice.failure?.detail).toBe('Create a new Procedure to change who it governs.');
  });

  it('409 version_overlap: the reloaded view names the overlapping version by number', () => {
    const reloaded = view([
      version({ id: V1, versionNumber: 1, status: 'Active', effectiveFrom: '2026-01-01', effectiveTo: null }),
      version({ id: V2, versionNumber: 2, status: 'Draft', effectiveFrom: null }),
    ]);
    expect(overlapLine(reloaded, V2, { effectiveFrom: '2026-03-01', effectiveTo: null })).toBe('The dates overlap version 1 (from 2026-01-01).');
    expect(overlapLine(reloaded, V2, { effectiveFrom: '2025-01-01', effectiveTo: '2026-01-01' })).toBeNull();
  });

  it('409 procedure.ruleset_missing is explained and reloads', () => {
    const d = afterWriteFailure('publish', f(409, 'procedure.ruleset_missing'));
    expect(d.reload).toBe(true);
    expect(d.notice.lines.join(' ')).toContain('no rule set');
  });

  it('400 keeps the dialog open with the field errors inline; nothing reloads', () => {
    const errors = [{ policyId: null, rule: null, field: 'name', message: 'name may not be blank', reason: null }];
    const d = afterWriteFailure('create', f(400, 'procedure.invalid', { errors }));
    expect(d.keepDialog).toBe(true);
    expect(d.reload).toBe(false);
    expect(d.fieldErrors).toEqual(errors);
  });

  it('400 publish_invalid: errors grouped by rule, the version\'s own first, "Open rules" for a rule still Proposed', () => {
    const errors = [
      { policyId: 'p1', rule: 'Daily cap', field: 'state', message: 'This rule is still Proposed.', reason: null },
      { policyId: null, rule: null, field: 'file', message: 'A version needs its Procedure file.', reason: null },
      { policyId: 'p1', rule: 'Daily cap', field: 'ruleBody', message: 'must be at most 24', reason: 'maximum' },
    ];
    const d = afterWriteFailure('publish', f(400, 'procedure.publish_invalid', { errors }));
    expect(d.notice.openRules).toBe(true);
    expect(groupPublishErrors(d.fieldErrors)).toEqual([
      { rule: null, proposed: false, messages: ['A version needs its Procedure file.'] },
      { rule: 'Daily cap', proposed: true, messages: ['This rule is still Proposed.', 'must be at most 24'] },
    ]);
  });

  it('422 too_many_rules and source_missing say what to do; 503 ebilling.disabled is the banner', () => {
    expect(afterWriteFailure('publish', f(422, 'procedure.too_many_rules')).notice.lines.join(' ')).toContain('more rules');
    expect(afterWriteFailure('draft', f(422, 'ruleset.source_missing')).notice.lines.join(' ')).toContain('Upload the document first');
    expect(afterWriteFailure('draft', f(409, 'ruleset.already_drafted')).notice.openRules).toBe(true);
    expect(afterWriteFailure('update', f(503, 'ebilling.disabled')).disabled).toBe(true);
  });
});

describe('publish result in counts, never ids (ontology-r1 points 2, 3)', () => {
  const published = (rules: { supersededVersionId: string | null }[], rulesRejected = 0, supersededVersionId: string | null = V1) => ({
    version: version({ id: V2, versionNumber: 2, status: 'Active', effectiveFrom: '2026-07-01' }),
    supersededVersionId,
    rules: rules.map((r, i) => ({ policyId: `p${i}`, versionId: `pv${i}`, versionNumber: 1, ...r })),
    rulesRejected,
  });
  const reloaded = view([
    version({ id: V1, versionNumber: 1, status: 'Superseded', effectiveFrom: '2026-01-01', effectiveTo: '2026-07-01' }),
    version({ id: V2, versionNumber: 2, status: 'Active', effectiveFrom: '2026-07-01' }),
  ]);

  it('N rules in force, M replacing an earlier version; the superseded version by number with its new end date', () => {
    const n = publishResultNotice(published([{ supersededVersionId: 'old' }, { supersededVersionId: null }, { supersededVersionId: null }]), reloaded);
    expect(n.intent).toBe('success');
    expect(n.lines).toContain('Version 2 is in force from 2026-07-01: 3 rules in force, 1 replacing an earlier version.');
    expect(n.lines).toContain('Version 1 is now Superseded and ends on 2026-07-01.');
    expect(n.lines.join(' ')).not.toMatch(/[0-9a-f]{8}-[0-9a-f]{4}/);
  });

  it('0 rules: says the version is in force with no rules, so nothing is checked', () => {
    const n = publishResultNotice(published([]), reloaded);
    expect(n.lines[0]).toBe('Version 2 is in force from 2026-07-01 with no rules, so nothing is checked against it.');
    expect(n.openRules).toBe(false);
  });

  it('rules rejected in review are neutral information, not a failure', () => {
    const n = publishResultNotice(published([{ supersededVersionId: null }], 2), reloaded);
    expect(n.intent).toBe('success');
    expect(n.lines).toContain('2 rules you rejected in review were not put in force.');
    expect(publishResultNotice(published([{ supersededVersionId: null }], 0), reloaded).lines.join(' ')).not.toContain('rejected');
  });

  it('when the reload failed the superseded version is not named by id', () => {
    const n = publishResultNotice(published([]), null);
    expect(n.lines).toContain('The version it replaces is now Superseded.');
  });
});

describe('retire version confirmation (C1, from RetireVersionAsync and the resolver)', () => {
  it('an Active version: its window loses its version; its rules stay enabled; nothing re-checked or closed', () => {
    const lines = retireVersionMessage(version({ versionNumber: 2, status: 'Active', effectiveFrom: '2026-01-01', effectiveTo: null }));
    expect(lines.join(' ')).toContain('Version 2 will be retired and never selected again.');
    expect(lines.join(' ')).toContain('Invoices dated from 2026-01-01 will have no version of this Procedure in force');
    expect(lines.join(' ')).toContain('Its rules stay enabled');
    expect(lines.join(' ')).toContain('No invoice is re-checked and no finding is closed.');
  });

  it('a Draft never in force moves no invoice', () => {
    expect(retireVersionMessage(version({ status: 'Draft' })).join(' ')).toContain('It is not in force');
  });
});
