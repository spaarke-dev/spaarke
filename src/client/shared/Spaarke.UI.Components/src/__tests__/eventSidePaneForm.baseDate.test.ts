/**
 * Task 405h (spaarke-rules-engine-r1), slice 5: `sprk_event_sidepane_form.js`, `onLoadBaseDateLock`, the Base Date
 * (sprk_basedate) read-only on an event the rules engine made (sprk_source = 5).
 *
 * Runs the REAL script the way the form does (injected into the jsdom window, as ipRightForm.test.ts does); only
 * `Xrm.WebApi` and the form context are replaced.
 */
import * as fs from 'fs';
import * as path from 'path';

const SCRIPT = path.resolve(__dirname, '../../../../webresources/js/sprk_event_sidepane_form.js');
const ID = 'aaaaaaaa-0000-4000-8000-000000000001';
const OTHER_ID = 'bbbbbbbb-0000-4000-8000-000000000002';
const ENGINE = 5;

type Win = typeof window & { Spaarke?: any; Xrm?: any };
const win = window as Win;

function load(retrieveRecord: jest.Mock) {
  win.Spaarke = undefined; // `var Spaarke` in the script is a non-deletable global
  win.Xrm = { WebApi: { retrieveRecord } };
  const script = document.createElement('script');
  script.textContent = fs.readFileSync(SCRIPT, 'utf8');
  document.head.appendChild(script);
  return win.Spaarke.EventSidePaneForm;
}

function control(disabled = false) {
  const c = {
    disabled,
    getDisabled: () => c.disabled,
    setDisabled: jest.fn((value: boolean) => {
      c.disabled = value;
    }),
  };
  return c;
}

/** A form over one record; `controls` are every place the form shows the Base Date. */
function formWith(controls = [control()], recordId = `{${ID.toUpperCase()}}`) {
  const others = { sprk_duedate: control(), sprk_eventname: control(), sprk_completeddate: control(true) };
  const state = { recordId };
  const attributeOf = (shown: any[]) => ({ controls: { forEach: (fn: (c: any) => void) => shown.forEach(fn) } });
  const attributes: Record<string, unknown> = { sprk_basedate: attributeOf(controls) };
  for (const [name, other] of Object.entries(others)) attributes[name] = attributeOf([other]);
  const getAttribute = jest.fn((name: string) => attributes[name] ?? null);
  const formContext = { getAttribute, data: { entity: { getId: () => state.recordId } } };
  return { executionContext: { getFormContext: () => formContext }, controls, others, state, getAttribute };
}

/** A read the test answers when it chooses. */
function deferred() {
  let resolve!: (row: unknown) => void;
  let reject!: (error: unknown) => void;
  const promise = new Promise((res, rej) => {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
}

const settle = () => new Promise(resolve => setTimeout(resolve, 0));
const answering = (row: unknown) => jest.fn(() => Promise.resolve(row));
const disabledStates = (controls: Array<{ disabled: boolean }>) => controls.map(c => c.disabled);

beforeEach(() => {
  jest.spyOn(console, 'warn').mockImplementation(() => undefined);
});

afterEach(() => {
  jest.restoreAllMocks();
});

describe('sprk_event_sidepane_form.js: onLoadBaseDateLock', () => {
  it('leaves the Base Date read-only on an engine event, reading the origin from the row', async () => {
    const read = answering({ sprk_source: ENGINE });
    const ns = load(read);
    const form = formWith();

    ns.onLoadBaseDateLock(form.executionContext);
    await settle();

    expect(read).toHaveBeenCalledWith('sprk_event', ID, '?$select=sprk_source');
    expect(disabledStates(form.controls)).toEqual([true]);
  });

  it.each([0, 1, null])('leaves the Base Date editable when the origin is %s', async source => {
    const ns = load(answering({ sprk_source: source }));
    const form = formWith();

    ns.onLoadBaseDateLock(form.executionContext);
    await settle();

    expect(disabledStates(form.controls)).toEqual([false]);
  });

  it('is read-only while the origin is still being read', () => {
    const ns = load(jest.fn(() => deferred().promise));
    const form = formWith();

    ns.onLoadBaseDateLock(form.executionContext);

    expect(disabledStates(form.controls)).toEqual([true]);
  });

  it('stays read-only when the read fails', async () => {
    const ns = load(jest.fn(() => Promise.reject(new Error('read failed'))));
    const form = formWith();

    ns.onLoadBaseDateLock(form.executionContext);
    await settle();

    expect(disabledStates(form.controls)).toEqual([true]);
  });

  it('stays read-only when the read cannot be started', () => {
    const ns = load(
      jest.fn(() => {
        throw new Error('no WebApi');
      })
    );
    const form = formWith();

    expect(() => ns.onLoadBaseDateLock(form.executionContext)).not.toThrow();
    expect(disabledStates(form.controls)).toEqual([true]);
  });

  it('stays read-only when the answer does not carry the origin', async () => {
    const ns = load(answering({}));
    const form = formWith();

    ns.onLoadBaseDateLock(form.executionContext);
    await settle();

    expect(disabledStates(form.controls)).toEqual([true]);
  });

  it('leaves a new record as the form has it and reads nothing', () => {
    const read = answering({ sprk_source: ENGINE });
    const ns = load(read);
    const form = formWith([control(), control(true)], '');

    ns.onLoadBaseDateLock(form.executionContext);

    expect(disabledStates(form.controls)).toEqual([false, true]);
    form.controls.forEach(c => expect(c.setDisabled).not.toHaveBeenCalled());
    expect(read).not.toHaveBeenCalled();
  });

  it('does nothing on a form without the field', () => {
    const read = answering({ sprk_source: ENGINE });
    const ns = load(read);
    const executionContext = { getFormContext: () => ({ getAttribute: () => null }) };

    expect(() => ns.onLoadBaseDateLock(executionContext)).not.toThrow();

    expect(read).not.toHaveBeenCalled();
    expect(console.warn).not.toHaveBeenCalled();
  });

  it('locks and unlocks every place the field is shown', async () => {
    const read = deferred();
    const ns = load(jest.fn(() => read.promise));
    const form = formWith([control(), control(), control()]);

    ns.onLoadBaseDateLock(form.executionContext);
    expect(disabledStates(form.controls)).toEqual([true, true, true]);

    read.resolve({ sprk_source: 1 });
    await settle();
    expect(disabledStates(form.controls)).toEqual([false, false, false]);
  });

  it('does not enable a control the form had disabled', async () => {
    const ns = load(answering({ sprk_source: 1 }));
    const form = formWith([control(true), control()]);

    ns.onLoadBaseDateLock(form.executionContext);
    await settle();

    expect(disabledStates(form.controls)).toEqual([true, false]);
  });

  it('touches no other field', async () => {
    const ns = load(answering({ sprk_source: ENGINE }));
    const form = formWith();

    ns.onLoadBaseDateLock(form.executionContext);
    await settle();

    Object.values(form.others).forEach(c => expect(c.setDisabled).not.toHaveBeenCalled());
    expect(disabledStates(Object.values(form.others))).toEqual([false, false, true]);
  });

  it("is editable again when the same form goes on to a person's event", async () => {
    const rows: Record<string, unknown> = { [ID]: { sprk_source: ENGINE }, [OTHER_ID]: { sprk_source: 1 } };
    const ns = load(jest.fn((_table: string, id: string) => Promise.resolve(rows[id])));
    const form = formWith([control(), control(true)]);

    ns.onLoadBaseDateLock(form.executionContext);
    await settle();
    form.state.recordId = OTHER_ID;
    ns.onLoadBaseDateLock(form.executionContext);
    await settle();

    expect(disabledStates(form.controls)).toEqual([false, true]);
  });

  it('gives a new record the form state back after an engine event', async () => {
    const ns = load(answering({ sprk_source: ENGINE }));
    const form = formWith([control(), control(true)]);

    ns.onLoadBaseDateLock(form.executionContext);
    await settle();
    form.state.recordId = '';
    ns.onLoadBaseDateLock(form.executionContext);

    expect(disabledStates(form.controls)).toEqual([false, true]);
  });

  it('ignores a late answer for a record the form has left', async () => {
    const first = deferred();
    const second = deferred();
    const ns = load(
      jest
        .fn()
        .mockImplementationOnce(() => first.promise)
        .mockImplementationOnce(() => second.promise)
    );
    const form = formWith();

    ns.onLoadBaseDateLock(form.executionContext);
    form.state.recordId = OTHER_ID;
    ns.onLoadBaseDateLock(form.executionContext);
    second.resolve({ sprk_source: ENGINE });
    first.resolve({ sprk_source: 1 });
    await settle();

    expect(disabledStates(form.controls)).toEqual([true]);
  });

  it('starts none of the side pane behaviour', async () => {
    const interval = jest.spyOn(window, 'setInterval');
    const listener = jest.spyOn(window, 'addEventListener');
    const ns = load(answering({ sprk_source: 1 }));
    const nodes = document.querySelectorAll('style, div, button').length;

    ns.onLoadBaseDateLock(formWith().executionContext);
    await settle();

    expect(interval).not.toHaveBeenCalled();
    expect(listener).not.toHaveBeenCalled();
    expect(document.querySelectorAll('style, div, button')).toHaveLength(nodes);
  });
});
