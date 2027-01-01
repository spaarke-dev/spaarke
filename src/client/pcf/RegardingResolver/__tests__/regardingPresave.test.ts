/**
 * `sprk_todo_regarding_presave.js` (v1.5.1) — CREATE-mode staging bridge tests.
 *
 * This web resource is the ONLY thing that gets the FR-26 core-ancestor stamp
 * onto a brand-new child record's INSERT. If it silently skips a stamp the row
 * saves looking perfectly correct while being invisible to everyone whose access
 * comes from that ancestor — so the failure mode is a silent under-grant, and
 * the file has a documented history of subtle staging bugs (SRFR-032/040/050).
 * Hence a test, even though it is a form script.
 *
 * The suite drives the real script (required through `module.exports`, which the
 * IIFE exposes for exactly this) against a fake `formContext` that records every
 * `setValue` in call order — because for FR-26 the ORDER is load-bearing, not
 * just the final values.
 */

/* eslint-disable @typescript-eslint/no-explicit-any, @typescript-eslint/no-require-imports */

import * as fs from 'fs';
import * as path from 'path';

const presave = require('../../../webresources/js/sprk_todo_regarding_presave.js');

const PENDING_GLOBAL = '__sprk_regarding_pending__';

const MATTER = '33333333-3333-3333-3333-333333333333';
const PROJECT = '44444444-4444-4444-4444-444444444444';
const COMM = 'c0000001-0000-0000-0000-000000000001';

interface SetCall {
  seq: number;
  field: string;
  value: unknown;
}

/**
 * A form whose attribute set is EXPLICIT. Anything not listed is "not on the
 * form" and `getAttribute` returns null — which is the real Dataverse behaviour
 * and the trap `sprk_regardingrecordurl` fell into for two releases (SRFR-043).
 */
/**
 * How a fake attribute answers `setSubmitMode` (v1.4.0, task 168):
 * - 'spy'    — records the call (the real Dataverse attribute API);
 * - 'absent' — the attribute has no `setSubmitMode` function at all;
 * - 'throws' — `setSubmitMode` records the call, then throws.
 */
type SubmitModeBehaviour = 'spy' | 'absent' | 'throws';

interface FakeAttribute {
  getValue: () => unknown;
  setValue: (v: unknown) => void;
  setSubmitMode?: (mode: string) => void;
}

/**
 * What the form holds before the save. 'own' — the record of the pending payload, as the control leaves it there after
 * a pick or an auto-detect; otherwise the values given (v1.5.0, #5193).
 */
type FormHolds = 'own' | Record<string, unknown>;

function makeFormContext(
  fieldsOnForm: string[],
  formType = 1,
  submitMode: SubmitModeBehaviour = 'spy',
  holds: FormHolds = 'own'
) {
  const calls: SetCall[] = [];
  // setSubmitMode calls share `seq` with setValue, so "after its setValue" is observable.
  const submits: SetCall[] = [];
  let seq = 0;
  const attrs = new Map<string, FakeAttribute>();
  for (const f of fieldsOnForm) {
    const attr: FakeAttribute = {
      getValue: () => {
        if (holds !== 'own') return holds[f] ?? null;
        const pending = (window as any)[PENDING_GLOBAL];
        if (f === 'sprk_regardingrecordid') return pending?.recordId ?? null;
        return f === pending?.lookupAttribute ? [{ id: `{${String(pending.recordId).toUpperCase()}}` }] : null;
      },
      setValue: (v: unknown) => {
        calls.push({ seq: seq++, field: f, value: v });
      },
    };
    if (submitMode !== 'absent') {
      attr.setSubmitMode = (mode: string) => {
        submits.push({ seq: seq++, field: f, value: mode });
        if (submitMode === 'throws') {
          throw new Error('setSubmitMode unavailable');
        }
      };
    }
    attrs.set(f, attr);
  }
  const formContext = {
    ui: { getFormType: () => formType },
    data: { entity: { addOnSave: jest.fn() } },
    getAttribute: (name: string) => attrs.get(name) ?? null,
  };
  return { formContext, calls, submits };
}

function execCtx(formContext: unknown) {
  return { getFormContext: () => formContext };
}

/** All lookup attributes a fully-composed `sprk_todo` CREATE form would expose. */
const FULL_FORM = [
  'sprk_regardingrecordid',
  'sprk_regardingrecordname',
  'sprk_regardingrecordurl',
  'sprk_regardingrecordnumber',
  'sprk_regardingcommunication',
  'sprk_regardingmatter',
  'sprk_regardingproject',
  'sprk_regardingworkassignment',
];

function lastValueFor(calls: SetCall[], field: string): unknown {
  const hits = calls.filter(c => c.field === field);
  return hits.length > 0 ? hits[hits.length - 1].value : undefined;
}

describe('sprk_todo_regarding_presave (FR-26 CREATE-mode staging)', () => {
  let errorSpy: jest.SpyInstance;
  let warnSpy: jest.SpyInstance;

  beforeEach(() => {
    delete (window as any)[PENDING_GLOBAL];
    errorSpy = jest.spyOn(console, 'error').mockImplementation(() => undefined);
    warnSpy = jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    jest.spyOn(console, 'log').mockImplementation(() => undefined);
  });

  afterEach(() => {
    jest.restoreAllMocks();
    delete (window as any)[PENDING_GLOBAL];
  });

  test('version is 1.5.1 (the payload is found in the window the control runs in)', () => {
    expect(presave.VERSION).toBe('1.5.1');
  });

  // -------------------------------------------------------------------------
  // SET
  // -------------------------------------------------------------------------

  test('stages the core-ancestor stamp onto the form so it rides the INSERT', () => {
    const { formContext, calls } = makeFormContext(FULL_FORM);
    (window as any)[PENDING_GLOBAL] = {
      hostEntity: 'sprk_todo',
      entityType: 'sprk_communication',
      lookupAttribute: 'sprk_regardingcommunication',
      recordId: COMM,
      recordName: 'Re: discovery',
      recordUrl: 'https://x/main.aspx?etn=sprk_communication&id=' + COMM,
      recordNumber: null,
      clearLookups: [],
      ancestorStamps: [
        {
          entityType: 'sprk_matter',
          entitySet: 'sprk_matters',
          lookupAttribute: 'sprk_regardingmatter',
          recordId: MATTER,
        },
      ],
    };

    presave.onSave(execCtx(formContext));

    // The relationship lookup AND the access edge both staged.
    expect(lastValueFor(calls, 'sprk_regardingcommunication')).toEqual([
      expect.objectContaining({ id: COMM, entityType: 'sprk_communication' }),
    ]);
    expect(lastValueFor(calls, 'sprk_regardingmatter')).toEqual([
      expect.objectContaining({ id: MATTER, entityType: 'sprk_matter' }),
    ]);
    expect(errorSpy).not.toHaveBeenCalled();
  });

  test('a stamp whose column is not on the form is an ERROR naming the column, and does not block the save', () => {
    // `sprk_regardingmatter` deliberately absent — the exact silent-under-grant
    // shape this handler must never swallow.
    const { formContext, calls } = makeFormContext([
      'sprk_regardingrecordid',
      'sprk_regardingrecordname',
      'sprk_regardingcommunication',
    ]);
    (window as any)[PENDING_GLOBAL] = {
      entityType: 'sprk_communication',
      lookupAttribute: 'sprk_regardingcommunication',
      recordId: COMM,
      recordName: 'C1',
      ancestorStamps: [
        {
          entityType: 'sprk_matter',
          entitySet: 'sprk_matters',
          lookupAttribute: 'sprk_regardingmatter',
          recordId: MATTER,
        },
      ],
    };

    expect(() => presave.onSave(execCtx(formContext))).not.toThrow();

    expect(errorSpy).toHaveBeenCalled();
    const message = String(errorSpy.mock.calls[0][0]);
    expect(message).toContain('sprk_regardingmatter');
    expect(message).toMatch(/FR-26/);
    // The rest of the staging still happened — we degrade, we do not abort.
    expect(lastValueFor(calls, 'sprk_regardingcommunication')).toBeDefined();
  });

  // -------------------------------------------------------------------------
  // REPARENT before the first save
  // -------------------------------------------------------------------------

  test('stages the clear of a previously-picked lookup (reparent before first save)', () => {
    const { formContext, calls } = makeFormContext(FULL_FORM);
    (window as any)[PENDING_GLOBAL] = {
      entityType: 'sprk_communication',
      lookupAttribute: 'sprk_regardingcommunication',
      recordId: COMM,
      recordName: 'C2',
      // The first pick had put a Project stamp on the form; the second pick's
      // ancestor is a Matter, so the Project stamp must be nulled or the INSERT
      // carries both.
      clearLookups: ['sprk_regardingproject', 'sprk_regardingworkassignment'],
      ancestorStamps: [
        {
          entityType: 'sprk_matter',
          entitySet: 'sprk_matters',
          lookupAttribute: 'sprk_regardingmatter',
          recordId: MATTER,
        },
      ],
    };

    presave.onSave(execCtx(formContext));

    expect(lastValueFor(calls, 'sprk_regardingproject')).toBeNull();
    expect(lastValueFor(calls, 'sprk_regardingworkassignment')).toBeNull();
    expect(lastValueFor(calls, 'sprk_regardingmatter')).toEqual([expect.objectContaining({ id: MATTER })]);
  });

  test('clears are applied BEFORE sets — a stamp can never be nulled by a clear', () => {
    // Defensive-ordering pin. The shared builder never emits the same column in
    // both lists, but if the order here were reversed, the ordinary case where
    // the chosen target IS a core entity (pick a Matter directly) would null the
    // very access edge it just wrote. Forcing the overlap makes the ordering
    // itself observable from a single attribute's final value.
    const { formContext, calls } = makeFormContext(FULL_FORM);
    (window as any)[PENDING_GLOBAL] = {
      entityType: 'sprk_matter',
      lookupAttribute: 'sprk_regardingmatter',
      recordId: MATTER,
      recordName: 'Smith v. Jones',
      clearLookups: ['sprk_regardingmatter', 'sprk_regardingproject'],
      ancestorStamps: [
        {
          entityType: 'sprk_matter',
          entitySet: 'sprk_matters',
          lookupAttribute: 'sprk_regardingmatter',
          recordId: MATTER,
        },
      ],
    };

    presave.onSave(execCtx(formContext));

    const matterCalls = calls.filter(c => c.field === 'sprk_regardingmatter');
    expect(matterCalls.length).toBeGreaterThanOrEqual(2);
    expect(matterCalls[0].value).toBeNull(); // clear ran first…
    // …and the stamp is what survives.
    expect(lastValueFor(calls, 'sprk_regardingmatter')).toEqual([expect.objectContaining({ id: MATTER })]);
  });

  test('a clear for a column not on the form is a warn, not an error', () => {
    const { formContext } = makeFormContext(['sprk_regardingrecordid', 'sprk_regardingmatter']);
    (window as any)[PENDING_GLOBAL] = {
      entityType: 'sprk_matter',
      lookupAttribute: 'sprk_regardingmatter',
      recordId: MATTER,
      recordName: 'X',
      clearLookups: ['sprk_regardingservicerequest'],
      ancestorStamps: [
        {
          entityType: 'sprk_matter',
          entitySet: 'sprk_matters',
          lookupAttribute: 'sprk_regardingmatter',
          recordId: MATTER,
        },
      ],
    };

    presave.onSave(execCtx(formContext));

    // Nothing was staged there to clear, so it is diagnostic only — the inverse
    // of a missing stamp column.
    expect(errorSpy).not.toHaveBeenCalled();
    expect(warnSpy.mock.calls.some(c => String(c[0]).includes('sprk_regardingservicerequest'))).toBe(true);
  });

  // -------------------------------------------------------------------------
  // Gates + hygiene
  // -------------------------------------------------------------------------

  test('UPDATE mode stages nothing (the PCF already wrote via updateRecord)', () => {
    const { formContext, calls } = makeFormContext(FULL_FORM, 2);
    (window as any)[PENDING_GLOBAL] = {
      entityType: 'sprk_matter',
      lookupAttribute: 'sprk_regardingmatter',
      recordId: MATTER,
      ancestorStamps: [
        {
          entityType: 'sprk_matter',
          entitySet: 'sprk_matters',
          lookupAttribute: 'sprk_regardingmatter',
          recordId: MATTER,
        },
      ],
    };

    presave.onSave(execCtx(formContext));
    expect(calls).toHaveLength(0);
  });

  test('read-only / disabled forms stage nothing AND drop the stale pending payload', () => {
    for (const formType of [3, 4]) {
      const { formContext, calls } = makeFormContext(FULL_FORM, formType);
      (window as any)[PENDING_GLOBAL] = {
        entityType: 'sprk_matter',
        lookupAttribute: 'sprk_regardingmatter',
        recordId: MATTER,
        ancestorStamps: [
          {
            entityType: 'sprk_matter',
            entitySet: 'sprk_matters',
            lookupAttribute: 'sprk_regardingmatter',
            recordId: MATTER,
          },
        ],
      };
      presave.onSave(execCtx(formContext));
      expect(calls).toHaveLength(0);
      expect((window as any)[PENDING_GLOBAL]).toBeUndefined();
    }
  });

  test('the pending payload is dropped after staging so a re-save cannot re-apply it', () => {
    const { formContext } = makeFormContext(FULL_FORM);
    (window as any)[PENDING_GLOBAL] = {
      entityType: 'sprk_matter',
      lookupAttribute: 'sprk_regardingmatter',
      recordId: MATTER,
      recordName: 'X',
      ancestorStamps: [
        {
          entityType: 'sprk_matter',
          entitySet: 'sprk_matters',
          lookupAttribute: 'sprk_regardingmatter',
          recordId: MATTER,
        },
      ],
    };

    presave.onSave(execCtx(formContext));
    expect((window as any)[PENDING_GLOBAL]).toBeUndefined();
  });

  test('backward compatible with a v1.2.0-shaped payload (no ancestorStamps / clearLookups)', () => {
    const { formContext, calls } = makeFormContext(FULL_FORM);
    (window as any)[PENDING_GLOBAL] = {
      hostEntity: 'sprk_todo',
      entityType: 'sprk_matter',
      lookupAttribute: 'sprk_regardingmatter',
      recordId: MATTER,
      recordName: 'Smith v. Jones',
      recordUrl: 'https://x/main.aspx?etn=sprk_matter&id=' + MATTER,
      recordNumber: 'MAT-1',
    };

    expect(() => presave.onSave(execCtx(formContext))).not.toThrow();
    expect(lastValueFor(calls, 'sprk_regardingrecordname')).toBe('Smith v. Jones');
    expect(lastValueFor(calls, 'sprk_regardingmatter')).toEqual([expect.objectContaining({ id: MATTER })]);
    expect(errorSpy).not.toHaveBeenCalled();
  });

  test('an incomplete payload is refused before anything is staged', () => {
    const { formContext, calls } = makeFormContext(FULL_FORM);
    (window as any)[PENDING_GLOBAL] = { recordName: 'no entityType or recordId' };

    presave.onSave(execCtx(formContext));
    expect(calls).toHaveLength(0);
  });

  test('malformed stamp entries are skipped rather than staged as garbage', () => {
    const { formContext, calls } = makeFormContext(FULL_FORM);
    (window as any)[PENDING_GLOBAL] = {
      entityType: 'sprk_matter',
      lookupAttribute: 'sprk_regardingmatter',
      recordId: MATTER,
      recordName: 'X',
      ancestorStamps: [
        null,
        { entityType: 'sprk_project' }, // no lookupAttribute / recordId
        { lookupAttribute: 'sprk_regardingproject', recordId: PROJECT, entityType: 'sprk_project' },
      ],
    };

    expect(() => presave.onSave(execCtx(formContext))).not.toThrow();
    expect(lastValueFor(calls, 'sprk_regardingproject')).toEqual([expect.objectContaining({ id: PROJECT })]);
  });

  test('onLoad registers the OnSave handler exactly once', () => {
    const { formContext } = makeFormContext(FULL_FORM);
    presave.onLoad(execCtx(formContext));
    expect(formContext.data.entity.addOnSave).toHaveBeenCalledTimes(1);
    expect(formContext.data.entity.addOnSave).toHaveBeenCalledWith(presave.onSave);
  });
});

// ---------------------------------------------------------------------------
// v1.4.0 (unified-access-control-r2 task 168, owner round 8 item 3)
//
// The four sprk_regarding{core} controls are READ-ONLY on the to-do, event,
// communication and analysis forms. A value this script stages onto a disabled
// control must still ride the INSERT, so every lookup it stages or clears gets
// setSubmitMode("always") AFTER its setValue. Without it a disabled control could
// drop a staged stamp from the INSERT — a silent under-grant.
// ---------------------------------------------------------------------------

describe('sprk_todo_regarding_presave v1.4.0 — submit mode for locked controls', () => {
  let errorSpy: jest.SpyInstance;
  let logSpy: jest.SpyInstance;

  beforeEach(() => {
    delete (window as any)[PENDING_GLOBAL];
    errorSpy = jest.spyOn(console, 'error').mockImplementation(() => undefined);
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    logSpy = jest.spyOn(console, 'log').mockImplementation(() => undefined);
  });

  afterEach(() => {
    jest.restoreAllMocks();
    delete (window as any)[PENDING_GLOBAL];
  });

  /** A communication pick whose matter stamp is derived, after an earlier project pick is cleared. */
  function pendingCommunicationUnderMatter(): Record<string, unknown> {
    return {
      hostEntity: 'sprk_todo',
      entityType: 'sprk_communication',
      lookupAttribute: 'sprk_regardingcommunication',
      recordId: COMM,
      recordName: 'Re: discovery',
      recordUrl: 'https://x/main.aspx?etn=sprk_communication&id=' + COMM,
      recordNumber: 'COM-1',
      clearLookups: ['sprk_regardingproject'],
      ancestorStamps: [
        {
          entityType: 'sprk_matter',
          entitySet: 'sprk_matters',
          lookupAttribute: 'sprk_regardingmatter',
          recordId: MATTER,
        },
      ],
    };
  }

  function callsFor(list: SetCall[], field: string): SetCall[] {
    return list.filter(c => c.field === field);
  }

  test('the chosen lookup gets setSubmitMode("always") after its setValue', () => {
    const { formContext, calls, submits } = makeFormContext(FULL_FORM);
    (window as any)[PENDING_GLOBAL] = pendingCommunicationUnderMatter();

    presave.onSave(execCtx(formContext));

    const sets = callsFor(calls, 'sprk_regardingcommunication');
    const subs = callsFor(submits, 'sprk_regardingcommunication');
    expect(sets).toHaveLength(1);
    expect(subs).toHaveLength(1);
    expect(subs[0].value).toBe('always');
    expect(subs[0].seq).toBe(sets[0].seq + 1);
  });

  test('each ancestor stamp gets setSubmitMode("always") after its setValue', () => {
    const { formContext, calls, submits } = makeFormContext(FULL_FORM);
    (window as any)[PENDING_GLOBAL] = {
      ...pendingCommunicationUnderMatter(),
      clearLookups: [],
      ancestorStamps: [
        {
          entityType: 'sprk_matter',
          entitySet: 'sprk_matters',
          lookupAttribute: 'sprk_regardingmatter',
          recordId: MATTER,
        },
        {
          entityType: 'sprk_project',
          entitySet: 'sprk_projects',
          lookupAttribute: 'sprk_regardingproject',
          recordId: PROJECT,
        },
      ],
    };

    presave.onSave(execCtx(formContext));

    for (const field of ['sprk_regardingmatter', 'sprk_regardingproject']) {
      const sets = callsFor(calls, field);
      const subs = callsFor(submits, field);
      expect(sets).toHaveLength(1);
      expect(subs).toHaveLength(1);
      expect(subs[0].value).toBe('always');
      expect(subs[0].seq).toBe(sets[0].seq + 1);
    }
  });

  test('each cleared lookup gets setSubmitMode("always") after its null setValue', () => {
    const { formContext, calls, submits } = makeFormContext(FULL_FORM);
    (window as any)[PENDING_GLOBAL] = {
      ...pendingCommunicationUnderMatter(),
      clearLookups: ['sprk_regardingproject', 'sprk_regardingworkassignment'],
    };

    presave.onSave(execCtx(formContext));

    for (const field of ['sprk_regardingproject', 'sprk_regardingworkassignment']) {
      const sets = callsFor(calls, field);
      const subs = callsFor(submits, field);
      expect(sets).toHaveLength(1);
      expect(sets[0].value).toBeNull();
      expect(subs).toHaveLength(1);
      expect(subs[0].value).toBe('always');
      expect(subs[0].seq).toBe(sets[0].seq + 1);
    }
  });

  test('a lookup staged with an id that cleans to empty gets setSubmitMode("always") after its null setValue', () => {
    // setLookupIfPresent's empty-id branch ("{}" strips to "") stages a NULL, exactly as a clear does. A
    // disabled control must not drop that null from the INSERT either (task 168 r1, verifier item 3).
    const { formContext, calls, submits } = makeFormContext(FULL_FORM);
    (window as any)[PENDING_GLOBAL] = {
      ...pendingCommunicationUnderMatter(),
      clearLookups: [],
      ancestorStamps: [
        {
          entityType: 'sprk_project',
          entitySet: 'sprk_projects',
          lookupAttribute: 'sprk_regardingproject',
          recordId: '{}',
        },
      ],
    };

    presave.onSave(execCtx(formContext));

    const sets = callsFor(calls, 'sprk_regardingproject');
    const subs = callsFor(submits, 'sprk_regardingproject');
    expect(sets).toHaveLength(1);
    expect(sets[0].value).toBeNull();
    expect(subs).toHaveLength(1);
    expect(subs[0].value).toBe('always');
    expect(subs[0].seq).toBe(sets[0].seq + 1);

    // The same branch through the helper directly, and its return value.
    const { formContext: single, calls: singleCalls, submits: singleSubs } = makeFormContext(['sprk_regardingmatter']);
    expect(presave._internals.setLookupIfPresent(single, 'sprk_regardingmatter', '{}', '', 'sprk_matter')).toBe(true);
    expect(singleCalls).toEqual([{ seq: 0, field: 'sprk_regardingmatter', value: null }]);
    expect(singleSubs).toEqual([{ seq: 1, field: 'sprk_regardingmatter', value: 'always' }]);
  });

  test('NEGATIVE: no setSubmitMode for an attribute that is not on the form', () => {
    const onForm = FULL_FORM.filter(f => f !== 'sprk_regardingmatter' && f !== 'sprk_regardingproject');
    const { formContext, submits } = makeFormContext(onForm);
    (window as any)[PENDING_GLOBAL] = pendingCommunicationUnderMatter();

    presave.onSave(execCtx(formContext));

    expect(callsFor(submits, 'sprk_regardingmatter')).toHaveLength(0);
    expect(callsFor(submits, 'sprk_regardingproject')).toHaveLength(0);
    // The missing stamp column is still the FR-26 error (behaviour unchanged).
    expect(errorSpy.mock.calls.some(c => String(c[0]).includes('sprk_regardingmatter'))).toBe(true);
  });

  test('NEGATIVE: UPDATE, read-only and disabled forms stage nothing and never call setSubmitMode', () => {
    for (const formType of [2, 3, 4]) {
      const { formContext, calls, submits } = makeFormContext(FULL_FORM, formType);
      (window as any)[PENDING_GLOBAL] = pendingCommunicationUnderMatter();
      presave.onSave(execCtx(formContext));
      expect(calls).toHaveLength(0);
      expect(submits).toHaveLength(0);
    }
  });

  test('NEGATIVE: the text fields are staged but get no setSubmitMode call', () => {
    const { formContext, calls, submits } = makeFormContext(FULL_FORM);
    (window as any)[PENDING_GLOBAL] = pendingCommunicationUnderMatter();

    presave.onSave(execCtx(formContext));

    for (const field of [
      'sprk_regardingrecordid',
      'sprk_regardingrecordname',
      'sprk_regardingrecordurl',
      'sprk_regardingrecordnumber',
    ]) {
      expect(callsFor(calls, field)).toHaveLength(1);
      expect(callsFor(submits, field)).toHaveLength(0);
    }
  });

  test('an attribute without a setSubmitMode function is still staged and returns true', () => {
    const { formContext, calls, submits } = makeFormContext(FULL_FORM, 1, 'absent');
    (window as any)[PENDING_GLOBAL] = pendingCommunicationUnderMatter();

    presave.onSave(execCtx(formContext));

    expect(submits).toHaveLength(0);
    expect(lastValueFor(calls, 'sprk_regardingmatter')).toEqual([expect.objectContaining({ id: MATTER })]);
    expect(lastValueFor(calls, 'sprk_regardingcommunication')).toEqual([expect.objectContaining({ id: COMM })]);
    expect(errorSpy).not.toHaveBeenCalled();

    const { formContext: single } = makeFormContext(['sprk_regardingmatter'], 1, 'absent');
    expect(presave._internals.setLookupIfPresent(single, 'sprk_regardingmatter', MATTER, '', 'sprk_matter')).toBe(true);
    expect(presave._internals.clearLookupIfPresent(single, 'sprk_regardingmatter')).toBe(true);
  });

  test('a throwing setSubmitMode leaves the value staged: the stamp counts as staged and no "not on this form" error is logged', () => {
    const { formContext, calls, submits } = makeFormContext(FULL_FORM, 1, 'throws');
    (window as any)[PENDING_GLOBAL] = pendingCommunicationUnderMatter();

    expect(() => presave.onSave(execCtx(formContext))).not.toThrow();

    expect(callsFor(submits, 'sprk_regardingmatter')).toHaveLength(1);
    expect(lastValueFor(calls, 'sprk_regardingmatter')).toEqual([expect.objectContaining({ id: MATTER })]);
    expect(errorSpy).not.toHaveBeenCalled();
    const summary = logSpy.mock.calls.find(c => String(c[0]).includes('Staged resolver fields for INSERT'));
    expect(summary?.[1]).toEqual(expect.objectContaining({ ancestorStampsStaged: '1/1', lookupsCleared: '1/1' }));

    const { formContext: single } = makeFormContext(['sprk_regardingmatter'], 1, 'throws');
    expect(presave._internals.setLookupIfPresent(single, 'sprk_regardingmatter', MATTER, '', 'sprk_matter')).toBe(true);
    expect(presave._internals.clearLookupIfPresent(single, 'sprk_regardingmatter')).toBe(true);
  });
});

// ---------------------------------------------------------------------------
// v1.5.0 (#5193) — a new record takes only the related record chosen on its own form.
// ---------------------------------------------------------------------------

describe('sprk_todo_regarding_presave v1.5.0 — the form confirms the payload', () => {
  const payload = (over: Record<string, unknown> = {}) => ({
    hostEntity: 'sprk_todo',
    entityType: 'sprk_matter',
    lookupAttribute: 'sprk_regardingmatter',
    recordId: MATTER,
    recordName: 'Smith v. Jones',
    recordUrl: 'https://x/',
    recordNumber: 'MAT-1',
    ancestorStamps: [],
    clearLookups: [],
    ...over,
  });
  let warnSpy: jest.SpyInstance;

  beforeEach(() => {
    warnSpy = jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    jest.spyOn(console, 'log').mockImplementation(() => undefined);
    jest.spyOn(console, 'error').mockImplementation(() => undefined);
  });

  afterEach(() => {
    jest.restoreAllMocks();
    delete (window as any)[PENDING_GLOBAL];
  });

  const lookupOf = (id: string) => [{ id, name: '', entityType: 'sprk_matter' }];
  const withoutMatter = FULL_FORM.filter(f => f !== 'sprk_regardingmatter');

  test.each([
    ['a blank new form', FULL_FORM, {}],
    ['a new form under another record', FULL_FORM, { sprk_regardingmatter: lookupOf(PROJECT) }],
    [
      'a new form under another record, with that record id',
      FULL_FORM,
      { sprk_regardingmatter: lookupOf(PROJECT), sprk_regardingrecordid: PROJECT },
    ],
    ['a form without the lookup, with an empty record id', withoutMatter, {}],
    ['a form without the lookup, with another record id', withoutMatter, { sprk_regardingrecordid: PROJECT }],
    ['a form with neither column', ['sprk_regardingrecordname'], {}],
  ] as Array<[string, string[], Record<string, unknown>]>)('%s stages nothing and says so', (_what, fields, holds) => {
    const { formContext, calls, submits } = makeFormContext(fields, 1, 'spy', holds);
    (window as any)[PENDING_GLOBAL] = payload();

    presave.onSave(execCtx(formContext));

    expect(calls).toHaveLength(0);
    expect(submits).toHaveLength(0);
    expect(warnSpy.mock.calls.some(c => String(c[0]).includes('nothing staged'))).toBe(true);
  });

  test.each([
    ['the lookup holds it (braces and capitals aside)', FULL_FORM, { sprk_regardingmatter: lookupOf(`{${MATTER}}`) }],
    ['the form has no such lookup, and the record id holds it', withoutMatter, { sprk_regardingrecordid: MATTER }],
    ['the lookup was emptied by hand after the pick', FULL_FORM, { sprk_regardingrecordid: MATTER }],
    [
      'the lookup was changed by hand after the pick',
      FULL_FORM,
      { sprk_regardingmatter: lookupOf(PROJECT), sprk_regardingrecordid: MATTER },
    ],
  ] as Array<[string, string[], Record<string, unknown>]>)('staged when %s', (_what, fields, holds) => {
    const { formContext, calls } = makeFormContext(fields, 1, 'spy', holds);
    (window as any)[PENDING_GLOBAL] = payload();

    presave.onSave(execCtx(formContext));

    expect(lastValueFor(calls, 'sprk_regardingrecordnumber')).toBe('MAT-1');
    expect((window as any)[PENDING_GLOBAL]).toBeUndefined();
  });

  test.each(['before', 'after'])(
    'a new form under another record, saved %s its own record id is filled, takes nothing',
    when => {
      const { formContext, calls } = makeFormContext(FULL_FORM, 1, 'spy', {
        sprk_regardingproject: [{ id: PROJECT, name: 'B', entityType: 'sprk_project' }],
        sprk_regardingrecordid: when === 'after' ? PROJECT : null,
      });
      (window as any)[PENDING_GLOBAL] = payload();

      presave.onSave(execCtx(formContext));

      expect(calls).toHaveLength(0);
    }
  );
});

// ---------------------------------------------------------------------------
// v1.5.1 (#5200) — the control runs in the page's window, the script in a frame inside it. Every suite above runs both
// in one window, so this one gives the script a window of its own.
// ---------------------------------------------------------------------------

describe('sprk_todo_regarding_presave v1.5.1 — the payload is found in the window the control runs in', () => {
  const SOURCE = fs.readFileSync(
    path.resolve(__dirname, '../../../webresources/js/sprk_todo_regarding_presave.js'),
    'utf8'
  );

  /** Runs the real script with `scriptWindow` as its `window`. */
  function loadIn(scriptWindow: any) {
    const mod: { exports: any } = { exports: {} };
    new Function('window', 'module', SOURCE)(scriptWindow, mod);
    return mod.exports;
  }

  /** A page window with `depth` nested frames; returns the page window and the innermost frame. */
  function nestedFrames(depth: number) {
    const page: any = {};
    page.parent = page;
    let inner = page;
    for (let i = 0; i < depth; i++) inner = { parent: inner };
    return { page, inner };
  }

  const payload = (recordId = MATTER, recordName = 'Smith v. Jones') => ({
    hostEntity: 'sprk_todo',
    entityType: 'sprk_matter',
    lookupAttribute: 'sprk_regardingmatter',
    recordId,
    recordName,
    recordUrl: 'https://x/',
    recordNumber: 'MAT-1',
    ancestorStamps: [],
    clearLookups: [],
  });
  const ownForm = (formType = 1) => makeFormContext(FULL_FORM, formType, 'spy', { sprk_regardingrecordid: MATTER });

  beforeEach(() => {
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    jest.spyOn(console, 'log').mockImplementation(() => undefined);
    jest.spyOn(console, 'error').mockImplementation(() => undefined);
  });
  afterEach(() => jest.restoreAllMocks());

  test.each([0, 1, 2])('staged and removed there, %i frame(s) up', depth => {
    const { page, inner } = nestedFrames(depth);
    page[PENDING_GLOBAL] = payload();
    const { formContext, calls } = ownForm();

    loadIn(inner).onSave(execCtx(formContext));

    expect(lastValueFor(calls, 'sprk_regardingrecordname')).toBe('Smith v. Jones');
    expect(lastValueFor(calls, 'sprk_regardingrecordnumber')).toBe('MAT-1');
    expect(PENDING_GLOBAL in page).toBe(false);
  });

  test('the nearest window that holds one wins', () => {
    const { page, inner } = nestedFrames(1);
    page[PENDING_GLOBAL] = payload(PROJECT, 'Another');
    inner[PENDING_GLOBAL] = payload();
    const { formContext, calls } = ownForm();

    loadIn(inner).onSave(execCtx(formContext));

    expect(lastValueFor(calls, 'sprk_regardingrecordname')).toBe('Smith v. Jones');
    expect(PENDING_GLOBAL in inner).toBe(false);
    expect(page[PENDING_GLOBAL].recordId).toBe(PROJECT);
  });

  test('a form that does not confirm it takes nothing from a window above either', () => {
    const { page, inner } = nestedFrames(1);
    page[PENDING_GLOBAL] = payload();
    const { formContext, calls } = makeFormContext(FULL_FORM, 1, 'spy', {});

    loadIn(inner).onSave(execCtx(formContext));

    expect(calls).toHaveLength(0);
  });

  test('a read-only form stages nothing and removes it there', () => {
    const { page, inner } = nestedFrames(1);
    page[PENDING_GLOBAL] = payload();
    const { formContext, calls } = ownForm(3);

    loadIn(inner).onSave(execCtx(formContext));

    expect(calls).toHaveLength(0);
    expect(PENDING_GLOBAL in page).toBe(false);
  });

  test('a window of another origin ends the search; the save goes on', () => {
    const foreign = new Proxy(
      {},
      {
        get: () => {
          throw new Error('Blocked a frame from accessing a cross-origin frame.');
        },
      }
    );
    const { formContext, calls } = ownForm();

    loadIn({ parent: foreign }).onSave(execCtx(formContext));

    expect(calls).toHaveLength(0);
    expect(console.error).not.toHaveBeenCalled();
  });
});
