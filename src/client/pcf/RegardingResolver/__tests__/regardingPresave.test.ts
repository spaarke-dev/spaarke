/**
 * `sprk_todo_regarding_presave.js` (v1.5.1) — completing a NEW form from the RegardingResolver control's pick.
 *
 * The control puts a pick on the form at once; the script makes sure the whole choice rides the INSERT, the FR-26
 * core-ancestor stamps included: a missing stamp is a silent under-grant. The suite drives the real script, in a window
 * of its own, against a form that STORES what is set, so whole forms are compared before and after.
 */

/* eslint-disable @typescript-eslint/no-explicit-any */

import * as fs from 'fs';
import * as path from 'path';

const SOURCE = fs.readFileSync(
  path.resolve(__dirname, '../../../webresources/js/sprk_todo_regarding_presave.js'),
  'utf8'
);
const PENDING = '__sprk_regarding_pending__';

const MATTER = '33333333-3333-3333-3333-333333333333';
const PROJECT = '44444444-4444-4444-4444-444444444444';
const COMM = 'c0000001-0000-0000-0000-000000000001';

/** Runs the real script with `scriptWindow` as its `window`. */
function loadIn(scriptWindow: any) {
  const mod: { exports: any } = { exports: {} };
  new Function('window', 'module', SOURCE)(scriptWindow, mod);
  return mod.exports;
}

/** A page window with `depth` nested frames. Dataverse: the control runs in the page, the form script one frame in. */
function nestedFrames(depth: number) {
  const page: any = {};
  page.parent = page;
  let inner = page;
  for (let i = 0; i < depth; i++) inner = { parent: inner };
  return { page, inner };
}

/** A form with exactly the columns of `store`; any other column is not on the form (`getAttribute` gives null). */
function makeForm(store: Record<string, unknown>, { table = 'sprk_todo', formType = 1 } = {}) {
  const writes: string[] = [];
  const setSubmitMode = jest.fn();
  const handlers: { save: any[]; postSave: any[] } = { save: [], postSave: [] };
  const formContext = {
    ui: { getFormType: () => formType },
    data: {
      entity: {
        getEntityName: () => table,
        addOnSave: (h: unknown) => handlers.save.push(h),
        addOnPostSave: (h: unknown) => handlers.postSave.push(h),
      },
    },
    getAttribute: (name: string) =>
      name in store
        ? {
            getValue: () => store[name],
            setValue: (v: unknown) => {
              writes.push(name);
              store[name] = v;
            },
            setSubmitMode,
          }
        : null,
  };
  return { formContext, store, writes, setSubmitMode, handlers };
}

const lookup = (id: string, name: string, entityType: string) => [{ id, name, entityType }];
const matterStamp = {
  entityType: 'sprk_matter',
  entitySet: 'sprk_matters',
  lookupAttribute: 'sprk_regardingmatter',
  recordId: MATTER,
};

/** An email filed under a matter: the chosen lookup and the stamp are two columns. */
const emailPick = () => ({
  hostEntity: 'sprk_todo',
  entityType: 'sprk_communication',
  lookupAttribute: 'sprk_regardingcommunication',
  recordId: COMM,
  recordName: 'Re: discovery',
  recordUrl: 'https://x/email',
  recordNumber: 'COM-1' as string | null,
  ancestorStamps: [matterStamp] as unknown[],
  clearLookups: ['sprk_regardingproject', 'sprk_regardingworkassignment'],
});
/** What the control leaves on the form for it. */
const emailOnForm = (): Record<string, unknown> => ({
  sprk_regardingrecordid: COMM,
  sprk_regardingrecordname: 'Re: discovery',
  sprk_regardingrecordurl: 'https://x/email',
  sprk_regardingrecordnumber: 'COM-1',
  sprk_regardingcommunication: lookup(COMM, 'Re: discovery', 'sprk_communication'),
  sprk_regardingmatter: lookup(MATTER, '', 'sprk_matter'),
  sprk_regardingproject: null,
  sprk_regardingworkassignment: null,
});

/** A matter picked directly: the chosen lookup IS the stamp. */
const matterPick = () => ({
  hostEntity: 'sprk_todo',
  entityType: 'sprk_matter',
  lookupAttribute: 'sprk_regardingmatter',
  recordId: MATTER,
  recordName: 'Smith v. Jones',
  recordUrl: 'https://x/matter',
  recordNumber: 'MAT-1' as string | null,
  ancestorStamps: [matterStamp] as unknown[],
  clearLookups: ['sprk_regardingcommunication', 'sprk_regardingproject', 'sprk_regardingworkassignment'],
});
const matterOnForm = (): Record<string, unknown> => ({
  sprk_regardingrecordid: MATTER,
  sprk_regardingrecordname: 'Smith v. Jones',
  sprk_regardingrecordurl: 'https://x/matter',
  sprk_regardingrecordnumber: 'MAT-1',
  sprk_regardingcommunication: null,
  sprk_regardingmatter: lookup(MATTER, 'Smith v. Jones', 'sprk_matter'),
  sprk_regardingproject: null,
  sprk_regardingworkassignment: null,
});
const blankForm = () => Object.fromEntries(Object.keys(matterOnForm()).map(k => [k, null])) as Record<string, unknown>;

const errorSpy = () => console.error as jest.Mock;
const warnSpy = () => console.warn as jest.Mock;

beforeEach(() => {
  jest.spyOn(console, 'error').mockImplementation(() => undefined);
  jest.spyOn(console, 'warn').mockImplementation(() => undefined);
  jest.spyOn(console, 'log').mockImplementation(() => undefined);
});
afterEach(() => jest.restoreAllMocks());

/** Saves `form` with `payload` on the page window and the script one frame in. */
function save(form: ReturnType<typeof makeForm>, payload: unknown, success: boolean | null = null) {
  const { page, inner } = nestedFrames(1);
  page[PENDING] = payload;
  const script = loadIn(inner);
  script.onSave({ getFormContext: () => form.formContext });
  if (success !== null)
    script.onPostSave({
      getFormContext: () => form.formContext,
      getEventArgs: () => ({ getIsSaveSuccess: () => success }),
    });
  return { page, script };
}

describe('the form is completed, and nothing more', () => {
  test.each([
    ['a matter', matterPick, matterOnForm],
    ['an email under a matter', emailPick, emailOnForm],
  ])('a complete form is left exactly as it is: %s', (_what, pick, onForm) => {
    const form = makeForm(onForm());
    save(form, pick());
    expect(form.writes).toEqual([]);
    expect(form.store).toEqual(onForm());
  });

  test.each([
    ['a matter', matterPick, matterOnForm],
    ['an email under a matter', emailPick, emailOnForm],
  ])('whatever is missing is added: %s', (_what, pick, onForm) => {
    const form = makeForm({ ...blankForm(), sprk_regardingrecordid: pick().recordId });
    save(form, pick());
    expect(form.store).toEqual(onForm());
  });

  test.each([
    ['changed to another one', lookup(PROJECT, 'Other', 'sprk_matter')],
    ['emptied', null],
  ])('the chosen lookup was %s after the pick: the row is all of the pick', (_what, value) => {
    const form = makeForm({ ...matterOnForm(), sprk_regardingmatter: value });
    save(form, matterPick());
    expect(form.store).toEqual(matterOnForm());
  });

  test('another lookup was filled after the pick: the row is all of the pick', () => {
    const form = makeForm({ ...emailOnForm(), sprk_regardingproject: lookup(PROJECT, 'B', 'sprk_project') });
    save(form, emailPick());
    expect(form.store).toEqual(emailOnForm());
  });

  test('a contact on a new message is completed in its person lookup (#5206)', () => {
    const form = makeForm(
      { ...emailOnForm(), sprk_regardingmatter: null, sprk_regardingperson: null },
      { table: 'sprk_communication' }
    );
    save(form, {
      ...emailPick(),
      hostEntity: 'sprk_communication',
      entityType: 'contact',
      lookupAttribute: 'sprk_regardingperson',
      ancestorStamps: [],
    });
    expect(form.store.sprk_regardingperson).toEqual(lookup(COMM, 'Re: discovery', 'contact'));
  });

  test('a stamp in another column that was changed is set back', () => {
    const form = makeForm({ ...emailOnForm(), sprk_regardingmatter: lookup(PROJECT, 'B', 'sprk_matter') });
    save(form, emailPick());
    expect(form.store).toEqual(emailOnForm());
  });

  test('a less complete payload for the same record takes nothing away', () => {
    const form = makeForm(matterOnForm());
    save(form, { ...matterPick(), recordName: 'MAT-1', recordNumber: null, ancestorStamps: [], clearLookups: [] });
    expect(form.store).toEqual(matterOnForm());
  });

  test('a column that is also the chosen lookup or a stamp is never cleared', () => {
    const form = makeForm(emailOnForm());
    save(form, { ...emailPick(), clearLookups: ['sprk_regardingcommunication', 'sprk_regardingmatter'] });
    expect(form.writes).toEqual([]);
  });

  test('no column is forced into the save', () => {
    const form = makeForm({ ...blankForm(), sprk_regardingrecordid: COMM });
    save(form, emailPick());
    expect(form.writes.length).toBeGreaterThan(0);
    expect(form.setSubmitMode).not.toHaveBeenCalled();
  });

  test.each([
    ['a stamp', emailPick, emailOnForm],
    ['a core record chosen directly', matterPick, matterOnForm],
  ])(
    'FR-26: %s whose column is not on the form is an error naming it; the rest is completed',
    (_what, pick, onForm) => {
      const store = { ...onForm(), sprk_regardingrecordname: null };
      delete (store as any).sprk_regardingmatter;
      const form = makeForm(store);
      save(form, pick());
      expect(errorSpy()).toHaveBeenCalledTimes(1);
      expect(String(errorSpy().mock.calls[0][0])).toMatch(/FR-26.*sprk_regardingmatter/);
      expect(form.store.sprk_regardingrecordname).toBe(pick().recordName);
    }
  );

  test('a clear for a column that is not on the form is a warning, not an error', () => {
    const form = makeForm(matterOnForm());
    save(form, { ...matterPick(), clearLookups: ['sprk_regardingservicerequest'] });
    expect(errorSpy()).not.toHaveBeenCalled();
    expect(warnSpy().mock.calls.some(c => String(c[0]).includes('sprk_regardingservicerequest'))).toBe(true);
  });

  test('a payload without stamps and clears, or with malformed ones, still completes the form', () => {
    const { ancestorStamps: _s, clearLookups: _c, ...bare } = matterPick();
    for (const payload of [
      bare,
      { ...matterPick(), ancestorStamps: [null, { entityType: 'sprk_project' }], clearLookups: [null, 7] },
    ]) {
      const form = makeForm({ ...blankForm(), sprk_regardingrecordid: MATTER });
      save(form, payload);
      expect(form.store).toEqual(matterOnForm());
      expect(errorSpy()).not.toHaveBeenCalled();
    }
  });
});

describe('only the choice made on the form being saved (#5193, #5200)', () => {
  const inProject = { sprk_regardingproject: lookup(PROJECT, 'B', 'sprk_project') };

  test.each([
    ['a blank new form', {}, {}],
    ['a new form under another record', inProject, {}],
    ['a new form under another record, with its record id', { ...inProject, sprk_regardingrecordid: PROJECT }, {}],
    [
      'a form with another record id, whose lookup was changed to this record',
      { sprk_regardingrecordid: PROJECT, sprk_regardingmatter: lookup(MATTER, '', 'sprk_matter') },
      {},
    ],
    ['a payload of a form of another table', { sprk_regardingrecordid: MATTER }, { hostEntity: 'sprk_event' }],
    ['a payload without a table', { sprk_regardingrecordid: MATTER }, { hostEntity: undefined }],
    ['a payload without a record', { sprk_regardingrecordid: MATTER }, { recordId: undefined }],
    ['a payload without a type', { sprk_regardingrecordid: MATTER }, { entityType: undefined }],
  ])('%s takes nothing; the payload stays where it is', (_what, holds, over) => {
    const before = { ...blankForm(), ...holds };
    const form = makeForm({ ...before });
    const payload = { ...matterPick(), ...over };

    const { page } = save(form, payload, true);

    expect(form.writes).toEqual([]);
    expect(form.store).toEqual(before);
    expect(page[PENDING]).toBe(payload);
    expect(warnSpy().mock.calls.some(c => String(c[0]).includes('nothing staged'))).toBe(true);
  });

  test('a form with neither the record id nor the lookup takes nothing', () => {
    const form = makeForm({ sprk_regardingrecordname: null });
    save(form, matterPick());
    expect(form.writes).toEqual([]);
  });

  test('the lookup decides while the record id is empty (braces and capitals aside)', () => {
    const id = `{${COMM.toUpperCase()}}`;
    const form = makeForm({
      ...blankForm(),
      sprk_regardingcommunication: lookup(id, 'Re: discovery', 'sprk_communication'),
    });
    save(form, emailPick());
    expect(form.store.sprk_regardingrecordid).toBe(COMM);
    expect(form.store.sprk_regardingmatter).toEqual(lookup(MATTER, '', 'sprk_matter'));
  });

  test('two open forms with different picks: each is saved with its own', () => {
    const { page, inner } = nestedFrames(1);
    const first = makeForm(emailOnForm());
    const second = makeForm(matterOnForm());
    page[PENDING] = matterPick(); // the later pick replaced the first one on the shared window
    const script = loadIn(inner);
    const saved = (form: typeof first) => {
      script.onSave({ getFormContext: () => form.formContext });
      script.onPostSave({
        getFormContext: () => form.formContext,
        getEventArgs: () => ({ getIsSaveSuccess: () => true }),
      });
    };

    saved(first);
    expect(first.store).toEqual(emailOnForm());
    expect(page[PENDING]).toBeDefined(); // still the second form's

    saved(second);
    expect(second.store).toEqual(matterOnForm());
    expect(PENDING in page).toBe(false);
  });

  test('a quick create over an open form of another table, same record: each keeps its own', () => {
    const outer = makeForm(matterOnForm(), { table: 'sprk_event' });
    save(outer, { ...matterPick(), recordName: 'MAT-1', recordNumber: null }, true);
    expect(outer.writes).toEqual([]);
  });

  test.each([2, 3, 4])('form type %i (saved, read-only, disabled) is not touched, nor the payload', formType => {
    const form = makeForm({ ...blankForm(), sprk_regardingrecordid: MATTER }, { formType });
    const payload = matterPick();
    const { page } = save(form, payload, true);
    expect(form.writes).toEqual([]);
    expect(page[PENDING]).toBe(payload);
  });
});

describe('the payload is removed after a successful save (#5200)', () => {
  test('saved: removed. Not saved: it stays, and the next try completes the form again', () => {
    const form = makeForm(matterOnForm());
    const { page, script } = save(form, matterPick(), false);
    expect(page[PENDING]).toBeDefined();

    form.store.sprk_regardingrecordname = null;
    script.onSave({ getFormContext: () => form.formContext });
    expect(form.store).toEqual(matterOnForm());
    script.onPostSave({
      getFormContext: () => form.formContext,
      getEventArgs: () => ({ getIsSaveSuccess: () => true }),
    });
    expect(PENDING in page).toBe(false);
  });

  test('a payload that came after the save started is not removed', () => {
    const form = makeForm(matterOnForm());
    const { page, script } = save(form, matterPick());
    const newer = emailPick();
    page[PENDING] = newer;
    script.onPostSave({
      getFormContext: () => form.formContext,
      getEventArgs: () => ({ getIsSaveSuccess: () => true }),
    });
    expect(page[PENDING]).toBe(newer);
  });

  test.each([2, 1])('a save that was stopped, then a save of another form (type %i): the payload stays', formType => {
    const { page, script } = save(makeForm(matterOnForm()), matterPick()); // stopped: no PostSave
    const other = makeForm(emailOnForm(), { formType });
    const args = { getFormContext: () => other.formContext, getEventArgs: () => ({ getIsSaveSuccess: () => true }) };
    script.onSave(args);
    script.onPostSave(args);
    expect(page[PENDING]).toBeDefined();
  });

  test("another form's PostSave between a form's save and its end removes nothing", () => {
    const { page, script } = save(makeForm(matterOnForm()), matterPick());
    const other = makeForm(emailOnForm());
    script.onPostSave({
      getFormContext: () => other.formContext,
      getEventArgs: () => ({ getIsSaveSuccess: () => true }),
    });
    expect(page[PENDING]).toBeDefined();
  });

  test('onLoad registers both handlers once, and works where the form has no PostSave event', () => {
    const script = loadIn(nestedFrames(1).inner);
    const form = makeForm(matterOnForm());
    script.onLoad({ getFormContext: () => form.formContext });
    expect(form.handlers).toEqual({ save: [script.onSave], postSave: [script.onPostSave] });

    const old = makeForm(matterOnForm());
    delete (old.formContext.data.entity as any).addOnPostSave;
    script.onLoad({ getFormContext: () => old.formContext });
    expect(old.handlers.save).toHaveLength(1);
    expect(errorSpy()).not.toHaveBeenCalled();
  });
});

describe('the payload is found in the window the control runs in (#5200)', () => {
  const incomplete = () => makeForm({ ...blankForm(), sprk_regardingrecordid: MATTER });

  test.each([0, 1, 2])('%i frame(s) up', depth => {
    const { page, inner } = nestedFrames(depth);
    page[PENDING] = matterPick();
    const form = incomplete();
    loadIn(inner).onSave({ getFormContext: () => form.formContext });
    expect(form.store).toEqual(matterOnForm());
  });

  test("another form's payload in a nearer window does not hide this form's", () => {
    const { page, inner } = nestedFrames(1);
    inner[PENDING] = emailPick();
    page[PENDING] = matterPick();
    const form = incomplete();
    loadIn(inner).onSave({ getFormContext: () => form.formContext });
    expect(form.store).toEqual(matterOnForm());
    expect(inner[PENDING]).toBeDefined();
  });

  test('no payload anywhere: nothing changes', () => {
    const form = incomplete();
    loadIn(nestedFrames(2).inner).onSave({ getFormContext: () => form.formContext });
    expect(form.writes).toEqual([]);
    expect(warnSpy()).not.toHaveBeenCalled();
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
    const form = incomplete();
    loadIn({ parent: foreign }).onSave({ getFormContext: () => form.formContext });
    expect(form.writes).toEqual([]);
    expect(errorSpy()).not.toHaveBeenCalled();
  });
});
