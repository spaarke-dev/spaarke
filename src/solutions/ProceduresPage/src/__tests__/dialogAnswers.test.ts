/**
 * What a dialog does with the answer to an earlier attempt (#4590): choosing a file drops it, and Retry submits what the dialog holds now, not
 * the values of the failed attempt. The suite runs in a node environment, so the mocked parts hand their props to the test.
 */

import * as fs from 'fs';
import * as path from 'path';
import * as React from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { NoticeBar } from '../components/Notices';
import { ProcedureFormModal } from '../components/ProcedureFormModal';
import { PublishModal, RateImportModal, UploadModal, VersionDatesModal } from '../components/VersionModals';
import { RELOAD_LABEL, dialogRetryAction, type Notice } from '../services/procedureActions';
import { EMPTY_PROCEDURE_FORM } from '../services/procedureForm';
import { version } from './testKit';

type Props = Record<string, unknown> & { children?: React.ReactNode };
const mockZones: Props[] = [];

jest.mock('@spaarke/ui-components', () => {
  const R = jest.requireActual('react');
  return {
    FormModal: ({ children }: Props) => R.createElement('div', null, children),
    FileUploadZone: (props: Props) => {
      mockZones.push(props);
      return null;
    },
    DataverseLookupField: () => null,
    StatusBadge: () => null,
  };
});
jest.mock('../components/Notices', () => ({ NoticeBar: jest.fn(() => null) }));

const bar = NoticeBar as unknown as jest.Mock;
const NOTICE: Notice = { intent: 'error', title: 'No answer', lines: [], retry: true };
const nothing = () => undefined;
const file = { id: 'f', name: 'rates.xlsx', file: new File(['x'], 'rates.xlsx') };
const shownRetry = (): (() => void) => bar.mock.calls[bar.mock.calls.length - 1][0].onRetry;

beforeEach(() => {
  mockZones.length = 0;
  bar.mockClear();
});

describe('dialogRetryAction', () => {
  const retry = jest.fn();
  const submit = jest.fn();

  it('submits the dialog; a Reload keeps the action of the page; with no retry there is none', () => {
    expect(dialogRetryAction(NOTICE, retry, submit)).toBe(submit);
    expect(dialogRetryAction({ ...NOTICE, retryLabel: RELOAD_LABEL }, retry, submit)).toBe(retry);
    expect(dialogRetryAction(NOTICE, undefined, submit)).toBeUndefined();
  });
});

describe('Retry in each dialog', () => {
  const common = { open: true, version: version(), busy: false, notice: NOTICE, onClose: nothing };
  const form = {
    open: true, mode: 'edit' as const, initialNames: {}, busy: false, fieldErrors: [], notice: NOTICE, onClose: nothing,
    lookups: { searchFirms: async () => [], searchContacts: async () => [], names: async () => ({}) },
  };

  it('dates, publish and the Procedure form submit their own values', () => {
    const old = jest.fn();
    const dates = jest.fn();
    renderToStaticMarkup(React.createElement(VersionDatesModal, { ...common, mode: 'change', fieldErrors: [], onRetry: old, onSubmit: dates }));
    shownRetry()();
    expect(dates).toHaveBeenCalledTimes(1);

    const publish = jest.fn();
    renderToStaticMarkup(React.createElement(PublishModal, { ...common, fieldErrors: [], onRetry: old, onPublish: publish }));
    shownRetry()();
    expect(publish).toHaveBeenCalledWith(null);

    const save = jest.fn();
    renderToStaticMarkup(
      React.createElement(ProcedureFormModal, {
        ...form, initial: { ...EMPTY_PROCEDURE_FORM, name: 'Guideline' }, onRetry: old, onSubmit: save,
      })
    );
    shownRetry()();
    expect(save).toHaveBeenCalledTimes(1);
    expect(old).not.toHaveBeenCalled();
  });

  it('there is no Retry while a write runs, in any dialog', () => {
    const busy = { ...common, busy: true, onRetry: nothing, fieldErrors: [], onFileChosen: nothing };
    renderToStaticMarkup(React.createElement(VersionDatesModal, { ...busy, mode: 'change', onSubmit: nothing }));
    renderToStaticMarkup(React.createElement(PublishModal, { ...busy, onPublish: nothing }));
    renderToStaticMarkup(React.createElement(UploadModal, { ...busy, onUpload: nothing }));
    renderToStaticMarkup(React.createElement(RateImportModal, { ...busy, rowErrors: [], onImport: nothing, onDownloadTemplate: nothing }));
    renderToStaticMarkup(
      React.createElement(ProcedureFormModal, {
        ...busy, mode: 'create', initial: EMPTY_PROCEDURE_FORM, initialNames: {}, onSubmit: nothing,
        lookups: { searchFirms: async () => [], searchContacts: async () => [], names: async () => ({}) },
      })
    );
    expect(bar.mock.calls.map(c => c[0].onRetry)).toEqual([undefined, undefined, undefined, undefined, undefined]);
  });

  it('the Procedure form does not send a blank name', () => {
    const save = jest.fn();
    renderToStaticMarkup(
      React.createElement(ProcedureFormModal, { ...form, initial: { ...EMPTY_PROCEDURE_FORM, name: ' ' }, onRetry: nothing, onSubmit: save })
    );
    shownRetry()();
    expect(save).not.toHaveBeenCalled();
  });

  it('publish does not go round its own checks', () => {
    const publish = jest.fn();
    const rates = { hidden: false, draftNames: [], ratesMissing: true, document: null };
    renderToStaticMarkup(React.createElement(PublishModal, { ...common, fieldErrors: [], onRetry: nothing, onPublish: publish, rates }));
    shownRetry()();
    expect(publish).not.toHaveBeenCalled();
  });

  it('upload and import never resend a file the dialog no longer holds', () => {
    const old = jest.fn();
    const send = jest.fn();
    renderToStaticMarkup(React.createElement(UploadModal, { ...common, onRetry: old, onFileChosen: nothing, onUpload: send }));
    shownRetry()();
    renderToStaticMarkup(
      React.createElement(RateImportModal, { ...common, rowErrors: [], onRetry: old, onFileChosen: nothing, onImport: send, onDownloadTemplate: nothing })
    );
    shownRetry()();
    expect(send).not.toHaveBeenCalled();
    expect(old).not.toHaveBeenCalled();
  });
});

describe('a new file', () => {
  it('drops the answer about the file before it, in both dialogs, and no size limit is given to the box', () => {
    const chosen = jest.fn();
    const common = { open: true, version: version(), busy: false, notice: NOTICE, onClose: nothing, onFileChosen: chosen };
    renderToStaticMarkup(React.createElement(UploadModal, { ...common, onUpload: nothing }));
    renderToStaticMarkup(React.createElement(RateImportModal, { ...common, rowErrors: [], onImport: nothing, onDownloadTemplate: nothing }));
    expect(mockZones).toHaveLength(2);
    mockZones.forEach((zone, i) => {
      expect(zone.validationConfig).toMatchObject({ maxFileSizeBytes: Infinity });
      (zone.onFilesAccepted as (files: unknown[]) => void)([file]);
      expect(chosen).toHaveBeenCalledTimes(i + 1);
    });
  });

  it('the page clears the message, the field errors and the row errors', () => {
    const code = fs.readFileSync(path.join(__dirname, '../components/ProcedureDetailView.tsx'), 'utf8');
    expect(code.match(/onFileChosen=\{clearDialogAnswer\}/g)).toHaveLength(2);
    expect(code).toMatch(/const clearDialogAnswer = \(\) => \{\s*dialogRetryRef\.current = null;\s*setDialogNotice\(null\);\s*setFieldErrors\(\[\]\);\s*setRowErrors\(\[\]\);\s*\};/);
  });
});

describe('the page and its dialogs keep separate retries', () => {
  const code = fs.readFileSync(path.join(__dirname, '../components/ProcedureDetailView.tsx'), 'utf8');

  it('a failure shown in a dialog never becomes the Retry of a page notice', () => {
    expect(code).toMatch(/!decision\.readOnly\) \{\s*dialogRetryRef\.current = action;\s*setDialogNotice\(shown\);/);
    expect(code).toMatch(/closeDialog\(\);\s*retryRef\.current = action;\s*setNotice\(shown\);/);
    expect(code).toMatch(/const dialogRetry = dialogRetryRef\.current \? \(\) => dialogRetryRef\.current\?\.\(\) : undefined;/);
  });

  it('the page offers no Retry while a write runs', () => {
    expect(code).toMatch(/onRetry=\{!busy && retryRef\.current \?/);
  });

  it('the publish message is told the type of the Procedure', () => {
    expect(code).toContain('publishResultNotice(result.value, after, viewRef.current?.type)');
  });
});

describe('the notice bar', () => {
  it('is not squeezed by the page (a flex column)', () => {
    const code = fs.readFileSync(path.join(__dirname, '../components/Notices.tsx'), 'utf8');
    expect(code).toMatch(/bar: \{ flexShrink: 0 \}/);
    expect(code).toMatch(/<MessageBar className=\{s\.bar\}/);
  });
});
