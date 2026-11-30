/**
 * The "Decisions" ribbon launcher (`src/solutions/webresources/sprk_recorddecisions_launcher.js`, `Spaarke.RecordDecisions.open`),
 * spaarke-intake-pipeline-r1 task 018 (FR-11, ADR-006: invocation only).
 *
 * There is no web-resource test runner in the repository, so the script runs in a `vm` sandbox with a fake `Xrm` (ADR-038: the real
 * code, only the platform seams faked). Pinned:
 *  - the dialog is a `navigateTo` webresource page `sprk_recorddecisions` with `entity` and `id` data, target 2, position 1, the shared
 *    wizard size (the literals equal `OOB_MODAL_SIZES.wizard`) and the title "Record Decisions";
 *  - the form refreshes (`refresh(false)`) when the dialog closes, resolved or rejected;
 *  - the data string the launcher builds is accepted by the code page's own parameter reader (a contract test: renaming a key on either
 *    side fails it), with the braces stripped and the id lower-cased;
 *  - the script is invocation only: it runs with NO fetch, XMLHttpRequest or Xrm.WebApi in its sandbox (a call would throw and the dialog
 *    would not open), and its code contains none of them or a token helper (a source scan, with a control that must fire);
 *  - it names no table: it works the same for any entity;
 *  - an unsaved record (no id) or a missing form context opens nothing; dirty edits are saved first and a failed save opens nothing.
 */

import * as fs from 'fs';
import * as path from 'path';
import * as vm from 'vm';
import { parseDataParams } from '../utils/parseDataParams';
import { OOB_MODAL_SIZES } from '../utils/adapters/oobModalSizes';
import { readRecordDecisionsParams } from '../../../../../solutions/RecordDecisions/src/recordDecisionsParams';

const SCRIPT = fs.readFileSync(
  path.join(__dirname, '..', '..', '..', '..', '..', 'solutions', 'webresources', 'sprk_recorddecisions_launcher.js'),
  'utf8'
);

const RECORD_ID = 'A1750000-0000-4000-8000-000000000001';
const BRACED_ID = `{${RECORD_ID}}`;

interface IForm {
  data: {
    entity: { getEntityName: () => string; getId: () => string; getIsDirty?: () => boolean };
    refresh: jest.Mock;
    save?: jest.Mock;
  };
}

function makeForm(over: { entity?: string; id?: string; dirty?: boolean; save?: jest.Mock } = {}): IForm {
  return {
    data: {
      entity: {
        getEntityName: () => over.entity ?? 'sprk_widget',
        getId: () => (over.id === undefined ? BRACED_ID : over.id),
        getIsDirty: () => over.dirty === true,
      },
      refresh: jest.fn(),
      ...(over.save ? { save: over.save } : {}),
    },
  };
}

function harness(navigateResult: 'resolve' | 'reject' = 'resolve') {
  const pages: Array<{ page: Record<string, unknown>; options: Record<string, unknown> }> = [];
  const alerts: Array<{ text?: string }> = [];
  const errors: Array<{ message?: string }> = [];
  const logged: unknown[][] = [];
  let close: () => void = () => undefined;
  const context: Record<string, unknown> = {
    console: { warn: () => undefined, error: (...args: unknown[]) => void logged.push(args), log: () => undefined },
    Promise,
    Object,
    String,
    encodeURIComponent,
    // Deliberately NO fetch, XMLHttpRequest, document or Xrm.WebApi: a launcher that used one would throw in here.
    Xrm: {
      Navigation: {
        openAlertDialog: (a: { text?: string }) => (alerts.push(a), Promise.resolve()),
        openErrorDialog: (e: { message?: string }) => (errors.push(e), Promise.resolve()),
        navigateTo: (page: Record<string, unknown>, options: Record<string, unknown>) => {
          pages.push({ page, options });
          return new Promise<void>((resolve, reject) => {
            close = navigateResult === 'reject' ? () => reject(new Error('closed')) : resolve;
          });
        },
      },
    },
  };
  vm.createContext(context);
  vm.runInContext(SCRIPT, context);
  const open = (form: unknown) =>
    (
      context as unknown as { Spaarke: { RecordDecisions: { open: (f: unknown) => void } } }
    ).Spaarke.RecordDecisions.open(form);
  return { open, pages, alerts, errors, logged, closeDialog: () => close() };
}

const settle = () => new Promise<void>(resolve => setTimeout(resolve, 0));

describe('Spaarke.RecordDecisions.open', () => {
  it('opens the code page as a centred platform dialog at the wizard size, titled Record Decisions, with entity and id', () => {
    const h = harness();
    h.open(makeForm());

    expect(h.pages).toHaveLength(1);
    const { page, options } = h.pages[0];
    expect(page).toMatchObject({ pageType: 'webresource', webresourceName: 'sprk_recorddecisions' });
    expect(options).toMatchObject({ target: 2, position: 1, title: 'Record Decisions' });
    expect(options.width).toEqual(OOB_MODAL_SIZES.wizard.width);
    expect(options.height).toEqual(OOB_MODAL_SIZES.wizard.height);
    expect(h.alerts).toHaveLength(0);
  });

  it('builds data the code page reads back: the table, and the id without braces, lower case', () => {
    const h = harness();
    h.open(makeForm());

    const data = String(h.pages[0].page.data);
    expect(data).toBe(`entity=sprk_widget&id=${RECORD_ID.toLowerCase()}`);
    // The exact string, through the Xrm data envelope, into the page's own reader.
    const parsed = parseDataParams(`?data=${encodeURIComponent(data)}`);
    expect(readRecordDecisionsParams(parsed)).toEqual({ recordType: 'sprk_widget', recordId: RECORD_ID.toLowerCase() });
  });

  it('names no table: the same command on another form opens that record', () => {
    const h = harness();
    h.open(makeForm({ entity: 'sprk_matter' }));
    expect(String(h.pages[0].page.data)).toMatch(/^entity=sprk_matter&id=/);
  });

  it.each([['resolves'], ['rejects']])(
    'refreshes the form (without saving) only once the dialog closes, when it %s',
    async how => {
      const h = harness(how === 'rejects' ? 'reject' : 'resolve');
      const form = makeForm();
      h.open(form);
      await settle();
      expect(form.data.refresh).not.toHaveBeenCalled();

      h.closeDialog();
      await settle();
      expect(form.data.refresh).toHaveBeenCalledTimes(1);
      expect(form.data.refresh).toHaveBeenCalledWith(false);
    }
  );

  it('opens nothing for a record that is not saved, or without a form context', () => {
    const h = harness();
    h.open(makeForm({ id: '' }));
    h.open(undefined);
    h.open({});
    expect(h.pages).toHaveLength(0);
    expect(h.alerts).toHaveLength(3);
  });

  it('saves unsaved edits first, then opens', async () => {
    const save = jest.fn().mockResolvedValue(undefined);
    const h = harness();
    h.open(makeForm({ dirty: true, save }));
    expect(save).toHaveBeenCalledTimes(1);
    expect(h.pages).toHaveLength(0);
    await settle();
    expect(h.pages).toHaveLength(1);
  });

  it('a failed save shows the platform error and opens nothing', async () => {
    const save = jest.fn().mockRejectedValue(new Error('Required field is missing'));
    const h = harness();
    h.open(makeForm({ dirty: true, save }));
    await settle();
    expect(h.pages).toHaveLength(0);
    expect(h.errors).toEqual([{ message: 'Required field is missing' }]);
  });

  it('a rejected save is not swallowed: it is logged once by type and code only, never with the record text, and the form is not refreshed', async () => {
    const SECRET = 'Name "Sample Value" already exists';
    const failure = Object.assign(new Error(SECRET), { errorCode: -2147220969 });
    const save = jest.fn().mockRejectedValue(failure);
    const h = harness();
    const form = makeForm({ dirty: true, save });
    h.open(form);
    await settle();

    expect(h.pages).toHaveLength(0);
    expect(form.data.refresh).not.toHaveBeenCalled();
    expect(h.errors).toHaveLength(1);
    expect(h.logged).toHaveLength(1);
    const text = JSON.stringify(h.logged);
    expect(text).toContain('Error');
    expect(text).toContain('-2147220969');
    expect(text).not.toContain('Sample Value');
    expect(text).not.toContain('already exists');
    // Not the error object itself (its message and stack carry the text).
    expect(h.logged[0].some(arg => arg instanceof Error)).toBe(false);
  });

  it('a rejected save with no usable error is still reported, not swallowed', async () => {
    const save = jest.fn().mockRejectedValue(undefined);
    const h = harness();
    h.open(makeForm({ dirty: true, save }));
    await settle();
    expect(h.pages).toHaveLength(0);
    expect(h.logged).toHaveLength(1);
    expect(h.errors).toHaveLength(1);
    expect(h.errors[0].message).toMatch(/could not be saved/i);
  });
});

describe('the launcher is invocation only (ADR-006), by source', () => {
  const FORBIDDEN: ReadonlyArray<[string, RegExp]> = [
    ['a fetch', /\bfetch\s*\(/],
    ['an XMLHttpRequest', /XMLHttpRequest/],
    ['Xrm.WebApi', /WebApi/],
    ['a token helper', /BffAuth|getToken|authenticatedFetch/],
    ['a BFF route', /\/api\//],
    ['a prompt', /window\.prompt|\bprompt\s*\(/],
    ['a named table', /sprk_servicerequest/],
  ];
  const scan = (source: string) => FORBIDDEN.filter(([, pattern]) => pattern.test(source)).map(([name]) => name);
  const CODE = SCRIPT.replace(/\/\*[\s\S]*?\*\//g, '').replace(/^\s*\/\/.*$/gm, '');

  it('has none of them', () => {
    expect(scan(CODE)).toEqual([]);
  });

  it('control: the scan does fire on a script that has each of them', () => {
    const bad = `fetch('/api/v1/x'); new XMLHttpRequest(); Xrm.WebApi.createRecord(); Spaarke.BffAuth.getToken(); window.prompt(); var t='sprk_servicerequest';`;
    expect(scan(bad)).toHaveLength(FORBIDDEN.length);
  });
});
