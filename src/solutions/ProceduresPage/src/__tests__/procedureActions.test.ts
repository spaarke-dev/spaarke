/**
 * The decisions the Procedures views render (ebilling-r1 task 196): acceptance criteria 4 and 5, uac-r2 conditions 1 and 5, ontology-r1
 * condition 1 and points 2-5. The views call these functions; nothing in a view decides access, reload or wording on its own.
 */

import { describeFailure, toFailure, type ApiResult, type ProcedureCreatePermissions, type ProcedureView } from '../services/procedureApi';
import {
  BILLING_ADMIN_ONLY_TITLE,
  BUTTON_FLAGS,
  PROCEDURE_NOT_RELOADED_LINE,
  PROCEDURE_RELOADED_LINE,
  RELOAD_LABEL,
  accessAfterWriteFailure,
  accessWhileStale,
  afterReload,
  afterWriteFailure,
  failedReloadNotice,
  canCreateProcedure,
  canImportRates,
  groupPublishErrors,
  readCanCreate,
  overlapLine,
  procedureControls,
  publishResultNotice,
  rateCardControls,
  retireVersionMessage,
  versionControls,
  type WriteButton,
  type WriteKind,
} from '../services/procedureActions';
import { ALL_PERMITTED, V1, V2, failed, ok, problem, version, view } from './testKit';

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
    expect(accessAfterWriteFailure('byFlags', f(403, null, { reasonCode: 'sdap.access.deny.insufficient_privilege' }))).toBe('readOnly');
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
      expect(accessAfterWriteFailure('byFlags', failure)).toBe('byFlags');
    }
  });

  it('must-not-fire: the privilege reason on a non-403, a 409 or a 400 leaves the access as it was', () => {
    expect(accessAfterWriteFailure('byFlags', f(500, null, { reasonCode: 'sdap.access.deny.insufficient_privilege' }))).toBe('byFlags');
    expect(accessAfterWriteFailure('byFlags', f(409, 'procedure.concurrent_edit'))).toBe('byFlags');
    expect(accessAfterWriteFailure('byFlags', f(400, 'procedure.invalid'))).toBe('byFlags');
  });

  it('read-only: no Procedure button and no version button, on any version', () => {
    const v = view([version({ status: 'Draft' }), version({ id: V2, versionNumber: 2, status: 'Active' })]);
    expect(procedureControls('readOnly', v)).toEqual({ edit: false, addVersion: false, retire: false });
    for (const ver of v.versions) {
      expect(Object.values(versionControls('readOnly', v, ver, 'none')).some(Boolean)).toBe(false);
    }
  });

  it('before the Procedure\'s own read succeeded nothing is offered (a list row never enables a write)', () => {
    expect(procedureControls('byFlags', null)).toEqual({ edit: false, addVersion: false, retire: false });
    expect(Object.values(versionControls('byFlags', null, version(), 'none')).some(Boolean)).toBe(false);
  });

  it('after the read, a billing administrator gets the writes the version\'s state allows', () => {
    const v = view([version({ status: 'Draft' })]);
    expect(procedureControls('byFlags', v)).toEqual({ edit: true, addVersion: false, retire: true });
    expect(versionControls('byFlags', v, v.versions[0], 'none')).toEqual({
      changeDates: true, upload: true, startDrafting: true, publish: true, publishEnabled: true, retire: true,
    });
  });
});

describe('each write button follows its own permission flag (owner option A)', () => {
  const v = view([version({ status: 'Draft' })]);
  const NO_VERSION_FLAGS = { canUploadFile: undefined, canDraft: undefined };

  /** The view with one button's flag set to `value` at the level BUTTON_FLAGS names (so the test follows a flag that moves). */
  function withFlag(base: ProcedureView, button: WriteButton, value: boolean | null | undefined): ProcedureView {
    const source = BUTTON_FLAGS[button];
    if (source.level === 'procedure') return view(base.versions, { permissions: { ...base.permissions, [source.flag]: value } });
    return view(base.versions.map(ver => ({ ...ver, [source.flag]: value })), { permissions: base.permissions });
  }

  const buttons = (pv: ProcedureView): Record<WriteButton, boolean> => {
    const p = procedureControls('byFlags', pv);
    const c = versionControls('byFlags', pv, pv.versions[0], 'none');
    return { edit: p.edit, addVersion: p.addVersion, retire: p.retire, changeDates: c.changeDates, upload: c.upload,
      startDrafting: c.startDrafting, publish: c.publish, retireVersion: c.retire,
      importRates: canImportRates('byFlags', pv, pv.versions[0], 'none'),
      manageRates: rateCardControls('byFlags', pv, pv.versions[0], { id: 'card', name: 'Rates', status: 'Draft', effectiveFrom: null, effectiveTo: null }).remove };
  };

  it('each flag false, null or missing hides exactly its own button', () => {
    // addVersion needs no existing Draft: test it on an Active-only Procedure.
    const active = view([version({ status: 'Active' })]);
    for (const button of Object.keys(BUTTON_FLAGS) as WriteButton[]) {
      const base = button === 'addVersion' ? active : v;
      const before = buttons(base);
      expect([button, before[button]]).toEqual([button, true]);
      for (const value of [false, null, undefined]) {
        const after = buttons(withFlag(base, button, value));
        expect([button, value, after[button]]).toEqual([button, value, false]);
        for (const other of Object.keys(before) as WriteButton[]) {
          // Import stores the workbook as the version's document, so it also needs the version's upload flag.
          const expected = button === 'upload' && other === 'importRates' ? false : before[other];
          if (other !== button) expect([button, other, after[other]]).toEqual([button, other, expected]);
        }
      }
    }
  });

  it('upload and drafting read the version\'s own flags, per version', () => {
    expect(BUTTON_FLAGS.upload).toEqual({ level: 'version', flag: 'canUploadFile' });
    expect(BUTTON_FLAGS.startDrafting).toEqual({ level: 'version', flag: 'canDraft' });
    const two = view([version({ id: V1, canUploadFile: true, canDraft: true }), version({ id: V2, versionNumber: 2, canUploadFile: false, canDraft: undefined })]);
    expect(versionControls('byFlags', two, two.versions[0], 'none')).toMatchObject({ upload: true, startDrafting: true });
    expect(versionControls('byFlags', two, two.versions[1], 'none')).toMatchObject({ upload: false, startDrafting: false });
  });

  it('Publish needs its flag AND the state: a Draft that is not drafting (state rules on top of the flag)', () => {
    expect(versionControls('byFlags', withFlag(v, 'publish', false), v.versions[0], 'none').publishEnabled).toBe(false);
    const pending = versionControls('byFlags', v, v.versions[0], 'pending');
    expect([pending.publish, pending.publishEnabled]).toEqual([true, false]);
    const activeVersion = view([version({ status: 'Active' })]);
    expect(versionControls('byFlags', activeVersion, activeVersion.versions[0], 'none').publish).toBe(false);
  });

  it('missing or null permissions, and missing version flags, hide everything', () => {
    const nulls = Object.fromEntries(Object.keys(ALL_PERMITTED).map(k => [k, null]));
    for (const permissions of [undefined, null, {}, nulls]) {
      const pv = view([version({ status: 'Draft', ...NO_VERSION_FLAGS })], { permissions });
      expect(procedureControls('byFlags', pv)).toEqual({ edit: false, addVersion: false, retire: false });
      expect(Object.values(versionControls('byFlags', pv, pv.versions[0], 'none')).some(Boolean)).toBe(false);
    }
  });

  it('the billing-admin 403 still hides every button whatever the flags say (the second safety net)', () => {
    expect(procedureControls('readOnly', v)).toEqual({ edit: false, addVersion: false, retire: false });
    expect(Object.values(versionControls('readOnly', v, v.versions[0], 'none')).some(Boolean)).toBe(false);
  });
});

describe('New Procedure follows canCreate', () => {
  const api = (result: Promise<ApiResult<ProcedureCreatePermissions>>) => ({ createPermissions: jest.fn(() => result) });

  it('true shows it; false, null, missing, a failed read and a 403 hide it', async () => {
    expect(await readCanCreate(api(Promise.resolve(ok({ canCreate: true }))))).toBe(true);
    expect(await readCanCreate(api(Promise.resolve(ok({ canCreate: false }))))).toBe(false);
    expect(await readCanCreate(api(Promise.resolve(ok({ canCreate: null }))))).toBe(false);
    expect(await readCanCreate(api(Promise.resolve(ok({}))))).toBe(false);
    expect(await readCanCreate(api(Promise.resolve(failed<ProcedureCreatePermissions>(500, null))))).toBeNull(); // no answer: hidden, and asked again
    expect(await readCanCreate(api(Promise.resolve(failed<ProcedureCreatePermissions>(403, null))))).toBe(false);
    expect(await readCanCreate(api(Promise.reject(new Error('lost'))))).toBeNull();
    const unanswered = failed<ProcedureCreatePermissions>(403, null, { reasonCode: 'sdap.access.error.system_failure' });
    expect(await readCanCreate(api(Promise.resolve(unanswered)))).toBeNull();
    expect(canCreateProcedure('byFlags', null)).toBe(false);
  });

  it('canCreateProcedure: only an answered true, and never after the billing-admin 403', () => {
    expect(canCreateProcedure('byFlags', true)).toBe(true);
    for (const answer of [false, null, undefined]) expect(canCreateProcedure('byFlags', answer)).toBe(false);
    expect(canCreateProcedure('readOnly', true)).toBe(false);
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
    const c = versionControls('byFlags', v, v.versions[0], 'pending');
    expect(c.publish).toBe(true);
    expect(c.publishEnabled).toBe(false);
    expect(c.upload).toBe(false);
    expect(c.startDrafting).toBe(false);
  });

  it('once drafted Publish is enabled and drafting is not offered again', () => {
    const c = versionControls('byFlags', v, v.versions[0], 'drafted');
    expect(c.publishEnabled).toBe(true);
    expect(c.startDrafting).toBe(false);
  });

  it('when the poll ran out, Start drafting is offered again (the server gate still decides publish)', () => {
    expect(versionControls('byFlags', v, v.versions[0], 'notFinished').startDrafting).toBe(true);
  });

  it('when the run did not finish (no run pending, no marker), Start drafting is offered again', () => {
    const c = versionControls('byFlags', v, v.versions[0], 'didNotFinish');
    expect(c.startDrafting).toBe(true);
    expect(c.publishEnabled).toBe(true);
  });

  it('no document, no drafting', () => {
    const noFile = view([version({ fileId: null, fileName: null })]);
    expect(versionControls('byFlags', noFile, noFile.versions[0], 'none').startDrafting).toBe(false);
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

  it('0 rules on a Rate card: its rates are in use, so it does not say nothing is checked (#4590)', () => {
    expect(publishResultNotice(published([]), reloaded, 'RateCard').lines[0]).toBe('Version 2 is in force from 2026-07-01 with its published rates.');
    expect(publishResultNotice(published([]), reloaded, 'Guideline').lines[0]).toContain('nothing is checked against it');
    expect(publishResultNotice(published([{ supersededVersionId: null }]), reloaded, 'RateCard').lines[0]).toContain('1 rule in force');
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

describe('a failed reload while a Procedure is shown (review fix)', () => {
  const shown = view([version({ status: 'Draft' }), version({ id: V2, versionNumber: 2, status: 'Active' })]);
  const writeButtons = (access: ReturnType<typeof accessWhileStale>) => {
    const p = procedureControls(access, shown);
    const vs = shown.versions.map(v => versionControls(access, shown, v, 'none'));
    return [p.edit, p.addVersion, p.retire, ...vs.flatMap(c => [c.changeDates, c.upload, c.startDrafting, c.publish, c.publishEnabled, c.retire])];
  };

  it('must-not-fire: with a good load the flags decide, so some write button is on', () => {
    expect(writeButtons(accessWhileStale('byFlags', false)).some(Boolean)).toBe(true);
  });

  it('while stale every write button is off, and the notice is a visible error with Reload', () => {
    expect(accessWhileStale('byFlags', true)).toBe('readOnly');
    expect(writeButtons(accessWhileStale('byFlags', true)).some(Boolean)).toBe(false);
    const failure = f(503, null, { detail: 'Service unavailable.' });
    const n = failedReloadNotice(failure);
    expect(n.intent).toBe('error');
    expect(n.title).toBe('The Procedure could not be reloaded');
    expect(n.failure).toBe(failure);
    expect(n.retry).toBe(true);
    expect(n.retryLabel).toBe(RELOAD_LABEL);
    expect(n.lines.join(' ')).toContain('out of date');
  });

  it('a network failure is the same: stale, with Reload', () => {
    expect(failedReloadNotice(network()).retryLabel).toBe(RELOAD_LABEL);
  });
});

describe('an unknown publish or retire outcome never claims a reload that failed (review fix)', () => {
  const kinds: WriteKind[] = ['publish', 'retireVersion', 'retire'];
  it.each(kinds)('%s: the reload worked, so the notice says the Procedure was reloaded', kind => {
    const d = afterWriteFailure(kind, f(500, 'procedure.write_failed'));
    const n = afterReload(d.notice, true);
    expect(n.lines.join(' ')).toContain(PROCEDURE_RELOADED_LINE);
    expect(n.lines.join(' ')).not.toContain('could not be reloaded');
    expect(n.retry).toBeFalsy();
  });

  it.each(kinds)('%s: the reload failed, so the notice says it could not be reloaded and offers Reload (not a resend)', kind => {
    const failure = f(500, 'procedure.write_failed', { detail: 'The write may or may not have completed.' });
    const d = afterWriteFailure(kind, failure);
    expect(d.reload).toBe(true);
    const n = afterReload(d.notice, false);
    const text = n.lines.join(' ');
    expect(text).toContain('could not be reloaded');
    expect(text).toContain(PROCEDURE_NOT_RELOADED_LINE);
    expect(text).not.toContain(PROCEDURE_RELOADED_LINE);
    expect(text).toContain('may or may not have completed');
    expect(n.retry).toBe(true);
    expect(n.retryLabel).toBe(RELOAD_LABEL);
    expect(n.failure).toBe(failure);
  });

  it('must-not-fire: a refusal that never said "reloaded" (a 400) is left as it is when a reload fails', () => {
    const d = afterWriteFailure('publish', f(400, 'procedure.invalid'));
    expect(afterReload(d.notice, false)).toBe(d.notice);
  });
});
