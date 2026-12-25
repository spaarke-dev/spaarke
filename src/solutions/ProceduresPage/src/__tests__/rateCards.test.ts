/**
 * A Rate card Procedure's rates on the page (#4465): which buttons show, what each call sends, what a refused workbook and the publish dialog
 * say, and what the panel renders.
 *
 * The rendering tests use `react-dom/server` (the suite runs in a node environment) with the shared presets replaced by plain stand-ins, so
 * they check what the page's own components put on screen, not the presets.
 */

import * as fs from 'fs';
import * as path from 'path';
import * as React from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import {
  createProcedureApi,
  describeFailure,
  rowErrorsOf,
  type ProcedureView,
  type RateCardView,
} from '../services/procedureApi';
import {
  NO_RATES_CHECK,
  PROCEDURE_RELOADED_LINE,
  PUBLISH_RATES_FIRST,
  PUBLISH_RATES_HIDDEN,
  RATES_NOT_READ,
  RATES_PARTLY_HIDDEN,
  afterWriteFailure,
  canImportRates,
  defaultRateName,
  deleteRatesMessage,
  draftLeftOutLine,
  publishRatesCheck,
  publishRatesMessage,
  rateCardControls,
  rateNameProblem,
  ratesImportedNotice,
  ratesUnavailableText,
  rowErrorText,
} from '../services/procedureActions';
import { downloadRateTemplate, REVOKE_AFTER_MS } from '../services/fileActions';
import { RateCardsPanel } from '../components/RateCardsPanel';
import { PublishModal, RateImportModal } from '../components/VersionModals';
import { ALL_PERMITTED, V1, V2, failed, offline, ok, problem, version, view } from './testKit';

type Props = Record<string, unknown> & { children?: React.ReactNode };

jest.mock('@spaarke/ui-components', () => {
  const R = jest.requireActual('react');
  return {
    FormModal: ({ open, title, submitLabel, submitDisabled, children }: Props) =>
      open
        ? R.createElement('div', null, title, children, R.createElement('button', { disabled: !!submitDisabled, 'data-submit': true }, submitLabel))
        : null,
    FileUploadZone: () => null,
    StatusBadge: ({ label }: Props) => R.createElement('span', null, label),
  };
});

const CARD = '55555555-5555-5555-5555-555555555555';
const card = (overrides: Partial<RateCardView> = {}): RateCardView => ({
  id: CARD, name: '2026 rates', status: 'Draft', effectiveFrom: '2026-01-01', effectiveTo: null, ...overrides,
});
const RATE = { type: 'RateCard' };
const rateView = (versions = [version({ rateCards: [card()] })], overrides: Partial<ProcedureView> = {}) =>
  view(versions, { type: 'RateCard', ...overrides });

// ─────────────────────────────────────────────────────────────────────────────
// Controls
// ─────────────────────────────────────────────────────────────────────────────

describe('import rates', () => {
  const importOn = (overrides: Parameters<typeof version>[0], viewOverrides: Partial<ProcedureView> = {}) => {
    const v = rateView([version(overrides)], viewOverrides);
    return canImportRates('byFlags', v, v.versions[0], 'none');
  };

  it('a Draft version of an Active Procedure, with both flags', () => {
    expect(importOn({})).toBe(true);
  });

  it.each(['Active', 'Superseded', 'Retired'])('not on a %s version', status => {
    expect(importOn({ status })).toBe(false);
  });

  it('not on a retired Procedure, without the version upload flag, without the import flag, or read-only', () => {
    expect(importOn({}, { status: 'Retired' })).toBe(false);
    for (const canUploadFile of [false, null, undefined]) expect(importOn({ canUploadFile })).toBe(false);
    for (const flag of [false, null, undefined]) {
      expect(importOn({}, { permissions: { ...ALL_PERMITTED, canImportRateCards: flag } })).toBe(false);
    }
    expect(importOn({}, { permissions: null })).toBe(false);
    const v = rateView();
    expect(canImportRates('readOnly', v, v.versions[0], 'none')).toBe(false);
    expect(canImportRates('byFlags', v, v.versions[0], 'pending')).toBe(false); // as Upload document
    expect(canImportRates('byFlags', null, v.versions[0], 'none')).toBe(false);
  });
});

describe('publish rates and delete draft', () => {
  const controls = (status: string, c = card(), viewOverrides: Partial<ProcedureView> = {}) => {
    const v = rateView([version({ status })], viewOverrides);
    return rateCardControls('byFlags', v, v.versions[0], c);
  };

  it.each(['Draft', 'Active', 'Superseded'])('a Draft card of a %s version has both', status => {
    expect(controls(status)).toEqual({ publish: true, remove: true });
  });

  it('a Retired version: delete, no publish', () => {
    expect(controls('Retired')).toEqual({ publish: false, remove: true });
  });

  it('a retired Procedure: delete stays, publish does not show', () => {
    expect(controls('Draft', card(), { status: 'Retired' })).toEqual({ publish: false, remove: true });
  });

  it.each(['Draft', 'Active', 'Superseded', 'Retired'])('a Published card of a %s version never has either', status => {
    expect(controls(status, card({ status: 'Published' }))).toEqual({ publish: false, remove: false });
  });

  it('a missing, null or false flag hides both; so does read-only', () => {
    for (const flag of [false, null, undefined]) {
      expect(controls('Draft', card(), { permissions: { ...ALL_PERMITTED, canManageRateCards: flag } })).toEqual({ publish: false, remove: false });
    }
    expect(controls('Draft', card(), { permissions: undefined })).toEqual({ publish: false, remove: false });
    const v = rateView();
    expect(rateCardControls('readOnly', v, v.versions[0], card())).toEqual({ publish: false, remove: false });
  });
});

describe('what the publish dialog says about the rates', () => {
  it('names each Draft card, and allows publishing when a Published card exists', () => {
    const v = version({ rateCards: [card({ name: 'A' }), card({ name: 'P', status: 'Published' }), card({ name: null })] });
    expect(publishRatesCheck(RATE, v)).toEqual({ hidden: false, draftNames: ['A', 'Unnamed'], ratesMissing: false, document: 'guidelines.pdf' });
    expect(draftLeftOutLine('A')).toBe("Draft rates 'A' won't be used for billing.");
  });

  it('no Published card: rates are missing (Draft only, or none at all)', () => {
    expect(publishRatesCheck(RATE, version({ rateCards: [card()] }))).toEqual({ hidden: false, draftNames: ['2026 rates'], ratesMissing: true, document: 'guidelines.pdf' });
    expect(publishRatesCheck(RATE, version({ rateCards: [] }))).toEqual({ hidden: false, draftNames: [], ratesMissing: true, document: 'guidelines.pdf' });
  });

  it('rateCards null or missing (not read), or another type of Procedure: nothing about rates', () => {
    const unread = { ...NO_RATES_CHECK, document: 'guidelines.pdf' };
    expect(publishRatesCheck(RATE, version({ rateCards: null }))).toEqual(unread);
    expect(publishRatesCheck(RATE, version())).toEqual(unread);
    expect(publishRatesCheck({ type: 'Guideline' }, version({ rateCards: [card()] }))).toEqual(NO_RATES_CHECK);
    expect(publishRatesCheck({ type: 'Guideline', rateCardsHidden: true }, version())).toEqual(NO_RATES_CHECK);
  });

  it.each([
    ['a visible Draft', [card({ name: 'A' })], ['A']],
    ['no visible card', [], []],
    ['rate cards not read', null, []],
  ])('some rates hidden, %s: the visible drafts, who checks the rest, and Publish never off', (_name, rateCards, draftNames) => {
    const check = publishRatesCheck({ type: 'RateCard', rateCardsHidden: true }, version({ rateCards }));
    expect(check).toEqual({ hidden: true, draftNames, ratesMissing: false, document: 'guidelines.pdf' });
    const html = dialog(check);
    expect(PUBLISH_RATES_HIDDEN).toBe("You can't see all of this version's rates. The server checks them when you publish.");
    expect(html).toContain('You can&#x27;t see all of this version&#x27;s rates. The server checks them when you publish.');
    expect(html.includes('Draft rates &#x27;A&#x27;')).toBe(draftNames.length > 0);
    expect(html).not.toContain('rates first');
    expect(html).not.toMatch(/<button disabled="" data-submit/);
  });

  const dialog = (rates = NO_RATES_CHECK) =>
    renderToStaticMarkup(
      React.createElement(PublishModal, {
        open: true, version: version(), busy: false, fieldErrors: [], notice: null, onClose: () => undefined, onPublish: () => undefined, rates,
      })
    );

  it('renders the warning and leaves Publish on when only Drafts are left over', () => {
    const html = dialog({ hidden: false, draftNames: ['A'], ratesMissing: false, document: null });
    expect(html).toContain('Draft rates &#x27;A&#x27; won&#x27;t be used for billing.');
    expect(html).not.toContain('rates first');
    expect(html).not.toMatch(/<button disabled="" data-submit/);
  });

  it('renders "publish rates first" and turns Publish off without published rates', () => {
    const html = dialog({ hidden: false, draftNames: [], ratesMissing: true, document: null });
    expect(PUBLISH_RATES_FIRST).toBe("Publish this version's rates first.");
    expect(html).toContain('Publish this version&#x27;s rates first.');
    expect(html).toMatch(/<button disabled="" data-submit/);
  });

  it('with nothing to say, neither shows and Publish is on', () => {
    const html = dialog();
    expect(html).not.toContain('rates');
    expect(html).not.toMatch(/<button disabled="" data-submit/);
  });

  it('names the document to check, which may be the workbook of other rates (#4602)', () => {
    const published = [card({ status: 'Published' })];
    const text = 'This version&#x27;s document is B.xlsx. Check that it holds the published rates: it can&#x27;t be replaced after you publish.';
    const html = dialog(publishRatesCheck(RATE, version({ rateCards: published, fileName: 'B.xlsx' })));
    expect(html).toContain(text);
    expect(html).not.toMatch(/<button disabled="" data-submit/); // a reminder, not a refusal
    expect(dialog(publishRatesCheck({ ...RATE, rateCardsHidden: true }, version({ rateCards: [], fileName: 'B.xlsx' })))).toContain(text);
    expect(publishRatesCheck(RATE, version({ rateCards: published, fileName: null })).document).toBe('the attached document');
  });

  it('says nothing about a document when there is none, when rates come first, or on another type', () => {
    expect(publishRatesCheck(RATE, version({ rateCards: [], fileId: null, fileName: null })).document).toBeNull();
    expect(dialog(publishRatesCheck(RATE, version({ rateCards: [card()] })))).not.toContain('document is');
    expect(dialog(publishRatesCheck({ type: 'Guideline' }, version()))).not.toContain('document is');
  });
});

// ─────────────────────────────────────────────────────────────────────────────
// The panel
// ─────────────────────────────────────────────────────────────────────────────

describe('the rates panel', () => {
  const panel = (v: ProcedureView, access: 'byFlags' | 'readOnly' = 'byFlags') =>
    renderToStaticMarkup(
      React.createElement(RateCardsPanel, {
        view: v, access, drafting: {}, busy: false, onImport: () => undefined, onPublish: () => undefined, onDelete: () => undefined,
      })
    );

  it('shows each version newest first, with its cards, and "No rates yet." for a version without', () => {
    const html = panel(rateView([
      version({ id: V1, versionNumber: 1, status: 'Active', rateCards: [card({ status: 'Published', effectiveTo: '2026-07-01' })] }),
      version({ id: V2, versionNumber: 2, rateCards: [] }),
    ]));
    expect(html.indexOf(`rates-version-${V2}`)).toBeLessThan(html.indexOf(`rates-version-${V1}`));
    expect(html).toContain('No rates yet.');
    expect(html).toContain('2026 rates');
    expect(html).toContain('Published');
    expect(html).toContain('from 2026-01-01 to 2026-07-01');
    expect(html).toContain(`import-rates-${V2}`);
    expect(html).not.toContain(`import-rates-${V1}`);
    expect(html).not.toContain('Publish rates');
    expect(html).not.toContain('Delete draft');
  });

  it('a Draft card has its buttons; read-only has none', () => {
    expect(panel(rateView())).toContain(`publish-rates-${CARD}`);
    expect(panel(rateView())).toContain(`delete-rates-${CARD}`);
    const readOnly = panel(rateView(), 'readOnly');
    expect(readOnly).not.toContain('Publish rates');
    expect(readOnly).not.toContain('Delete draft');
    expect(readOnly).not.toContain('Import rates');
  });

  it('some rates hidden: the lists as usual with one note, and an empty list never claims there are no rates', () => {
    const v = rateView(
      [
        version({ id: V1, versionNumber: 1, status: 'Active', rateCards: [] }),
        version({ id: V2, versionNumber: 2, rateCards: [card()] }),
      ],
      { rateCardsHidden: true }
    );
    const html = panel(v);
    expect(RATES_PARTLY_HIDDEN).toBe("Some rates aren't shown because you don't have permission to see them.");
    expect(html.split('Some rates aren&#x27;t shown because you don&#x27;t have permission to see them.')).toHaveLength(2);
    expect(html).toContain('No rates that you can see.');
    expect(html).not.toContain('No rates yet.');
    expect(html).toContain(`rates-version-${V1}`);
    expect(html).toContain(`publish-rates-${CARD}`);
  });

  it.each([null, undefined])('rate cards %s: they could not be read, never "No rates yet"', rateCards => {
    for (const rateCardsHidden of [false, null, undefined]) {
      const v = rateView([version({ rateCards })], { rateCardsHidden });
      expect(ratesUnavailableText(v)).toBe(RATES_NOT_READ);
      const html = panel(v);
      expect(html).toContain(RATES_NOT_READ);
      for (const absent of ['rates-version-', 'No rates', 'Import rates', 'permission']) expect(html).not.toContain(absent);
    }
  });

  it('with the cards read and none hidden there is no such sentence', () => {
    expect(ratesUnavailableText(rateView())).toBeNull();
    expect(panel(rateView())).not.toContain('rates-unavailable');
    expect(panel(rateView())).not.toContain('rates-partly-hidden');
  });
});

// ─────────────────────────────────────────────────────────────────────────────
// The import dialog and its wording
// ─────────────────────────────────────────────────────────────────────────────

describe('the import dialog', () => {
  it('lists the refused rows as text, and Import is off until a file is chosen', () => {
    const html = renderToStaticMarkup(
      React.createElement(RateImportModal, {
        open: true, version: version(), busy: false, notice: null,
        rowErrors: [{ sheet: 'Rates', row: 12, column: 'Effective From', message: 'Enter a date.' }],
        onClose: () => undefined, onFileChosen: () => undefined, onImport: () => undefined, onDownloadTemplate: () => undefined,
      })
    );
    expect(html).toContain('<li>Rates, row 12, Effective From: Enter a date.</li>');
    expect(html).toContain('Download the template');
    expect(html).toMatch(/<button disabled="" data-submit/);
  });

  it('a row line leaves out what the server did not say', () => {
    expect(rowErrorText({ sheet: 'Rates', row: null, column: null, message: 'The sheet is empty.' })).toBe('Rates: The sheet is empty.');
    expect(rowErrorText({ sheet: null, row: null, column: null, message: 'Not a workbook.' })).toBe('Not a workbook.');
  });

  it('the name defaults to the file name without its extension, at most 200 characters, and is required', () => {
    expect(defaultRateName('Acme rates 2026.v2.xlsx')).toBe('Acme rates 2026.v2');
    expect(defaultRateName(`${'a'.repeat(300)}.xlsx`)).toHaveLength(200);
    expect(rateNameProblem('  ')).toBe('Enter a name.');
    expect(rateNameProblem('a'.repeat(200))).toBeUndefined();
    expect(rateNameProblem('a'.repeat(201))).toBe('Use at most 200 characters.');
  });

  it('the success notice and the confirmations', () => {
    expect(ratesImportedNotice({ rateCount: 12 }).lines).toEqual(['Imported 12 rates as a draft. Publish the rates to use them for billing.']);
    expect(ratesImportedNotice({ rateCount: 1 }).lines[0]).toMatch(/^Imported 1 rate as a draft\./);
    expect(publishRatesMessage(card())).toBe(
      "Publish '2026 rates'? Billing will use these rates once the version is in force. Published rates can't be changed or deleted."
    );
    expect(deleteRatesMessage(card())).toBe(
      "Delete the draft '2026 rates'? Its rates are removed and can't be restored. Published rates are not affected."
    );
  });
});

// ─────────────────────────────────────────────────────────────────────────────
// The calls
// ─────────────────────────────────────────────────────────────────────────────

describe('the rate card calls', () => {
  const R = 'https://bff.example.test/api/finance/ratecards';
  const api = (fetchFn: jest.Mock) => createProcedureApi(fetchFn, 'https://bff.example.test/');
  const responds = (body: unknown) =>
    jest.fn().mockResolvedValue({ json: async () => body, blob: async () => new Blob(['x']) });

  it('template: GET import-template, the bytes', async () => {
    const fetchFn = responds({});
    const r = await api(fetchFn).rateCardTemplate();
    expect(fetchFn.mock.calls).toEqual([[`${R}/import-template`, { method: 'GET' }]]);
    expect(r.ok && r.value.blob).toBeInstanceOf(Blob);
  });

  it('import: one multipart POST with the encoded name and the file under "file"', async () => {
    const fetchFn = responds({ rateCardId: CARD, rateCount: 3 });
    const r = await api(fetchFn).importRateCard(V1.toUpperCase(), 'A & B #1 + 100%?', new Blob(['x']), 'rates.xlsx');
    expect(fetchFn).toHaveBeenCalledTimes(1);
    const [url, init] = fetchFn.mock.calls[0];
    expect(url).toBe(`${R}/import?procedureVersionId=${V1}&name=A%20%26%20B%20%231%20%2B%20100%25%3F`);
    expect(init.method).toBe('POST');
    expect(init.headers).toBeUndefined();
    expect(((init.body as FormData).get('file') as File).name).toBe('rates.xlsx');
    expect(r).toEqual({ ok: true, value: { rateCardId: CARD, rateCount: 3 } });
  });

  it('import refused: the sheet, row and column of each problem are kept', async () => {
    const errors = [{ sheet: 'Rates', row: 12, column: 'Effective From', message: 'Enter a date.' }];
    const err = problem(400, 'ratecard.import_invalid', { detail: '1 problem(s) found; nothing was imported.', errors });
    const r = await api(jest.fn().mockRejectedValue(err)).importRateCard(V1, 'n', new Blob(['x']), 'r.xlsx');
    expect(!r.ok && r.failure.rowErrors).toEqual(errors);
    expect(!r.ok && r.failure.errorCode).toBe('ratecard.import_invalid');
    expect(rowErrorsOf(new TypeError('Failed to fetch'))).toEqual([]);
    expect(rowErrorsOf(problem(409, 'ratecard.conflict'))).toEqual([]);
  });

  it('publish: POST {id}/publish with no body', async () => {
    const fetchFn = responds({ rateCardId: CARD, status: 'Published', timekeepersApproved: 2 });
    await api(fetchFn).publishRateCard(CARD);
    expect(fetchFn.mock.calls).toEqual([[`${R}/${CARD}/publish`, { method: 'POST' }]]);
  });

  it('delete: DELETE {id}; the 204 is a success without reading a body', async () => {
    const json = jest.fn().mockRejectedValue(new SyntaxError('Unexpected end of JSON input'));
    const blob = jest.fn();
    const fetchFn = jest.fn().mockResolvedValue({ json, blob });
    const r = await api(fetchFn).deleteRateCard(CARD);
    expect(fetchFn.mock.calls).toEqual([[`${R}/${CARD}`, { method: 'DELETE' }]]);
    expect(r).toEqual({ ok: true, value: undefined });
    expect(json).not.toHaveBeenCalled();
    expect(blob).not.toHaveBeenCalled();
  });

  it('the template download saves the bytes under the template file name and releases the URL later', async () => {
    const deps = { createObjectUrl: jest.fn(() => 'blob:x'), revokeObjectUrl: jest.fn(), later: jest.fn(), saveUrl: jest.fn() };
    const blob = new Blob(['x']);
    expect((await downloadRateTemplate({ rateCardTemplate: async () => ok({ blob }) }, deps)).ok).toBe(true);
    expect(deps.saveUrl).toHaveBeenCalledWith('blob:x', 'rate-card-import-template.xlsx');
    expect(deps.later).toHaveBeenCalledWith(expect.any(Function), REVOKE_AFTER_MS);
    deps.saveUrl.mockClear();
    expect((await downloadRateTemplate({ rateCardTemplate: async () => offline() }, deps)).ok).toBe(false);
    expect(deps.saveUrl).not.toHaveBeenCalled();
  });
});

// ─────────────────────────────────────────────────────────────────────────────
// Refusals
// ─────────────────────────────────────────────────────────────────────────────

describe('refused rate writes and version publishes', () => {
  const failureOf = (status: number, code: string, detail: string) => {
    const r = failed(status, code, { detail });
    if (r.ok) throw new Error('expected a failure');
    return r.failure;
  };

  it.each([
    ['publish', 409, 'procedure.rates_missing'],
    ['publish', 409, 'procedure.rates_conflict'],
    ['publishRates', 409, 'ratecard.conflict'],
    ['deleteRates', 409, 'ratecard.not_draft'],
    ['deleteRates', 409, 'ratecard.changed'],
    ['deleteRates', 404, 'ratecard.not_found'],
  ] as const)('%s %s %s: the server detail, a reload, no success', (kind, status, code) => {
    const d = afterWriteFailure(kind, failureOf(status, code, 'Do this next.'));
    expect(d.reload).toBe(true);
    expect(d.notice.intent).toBe('error');
    expect(describeFailure(d.notice.failure!)).toBe(`Do this next. (${code})`);
  });

  it.each(['importRates', 'publishRates', 'deleteRates'] as const)('%s with no response: reload and check, never a blind retry', kind => {
    const r = offline();
    if (r.ok) throw new Error('expected a failure');
    const d = afterWriteFailure(kind, r.failure);
    expect(d.reload).toBe(true);
    expect(d.notice.retry).toBeFalsy();
    expect(d.notice.lines.join(' ')).toContain(PROCEDURE_RELOADED_LINE);
  });

  it.each([['publish', 'procedure.rates_unknown'], ['publishRates', 'ratecard.rates_unknown']] as const)(
    '%s 503 %s: the server text, a reload, no retry',
    (kind, code) => {
      const d = afterWriteFailure(kind, failureOf(503, code, 'Try again in a moment.'));
      expect(d.reload).toBe(true);
      expect(d.notice.retry).toBeFalsy();
      expect(d.notice.intent).not.toBe('success');
      expect(d.notice.title).toMatch(/not published$/); // the server refuses before it writes anything
      expect(describeFailure(d.notice.failure!)).toBe(`Try again in a moment. (${code})`);
    }
  );

  it('a 500 ratecard.import_failed says nothing was saved, as the server does', () => {
    const d = afterWriteFailure('importRates', failureOf(500, 'ratecard.import_failed', 'Nothing was saved.'));
    expect(d.notice.title).toBe('The rates were not imported');
    expect(d.notice.lines).toEqual([]);
  });

  it('an import refused for want of a file store wrote nothing; one the server could not confirm says so', () => {
    const refused = afterWriteFailure('importRates', failureOf(503, 'stored_file.store_not_configured', 'No file store.'));
    expect(refused.notice.title).toBe('The rates were not imported');
    expect(refused.notice.lines).toEqual([]);
    const unknown = afterWriteFailure('importRates', failureOf(500, 'ratecard.import_unknown', 'Check the rates.'));
    expect(unknown.notice.title).toBe('Whether the rates were imported is not known');
    expect(unknown.reload).toBe(true);
  });

  it('a refused workbook keeps the import dialog open', () => {
    expect(afterWriteFailure('importRates', failureOf(400, 'ratecard.import_invalid', 'x')).keepDialog).toBe(true);
  });
});

// ─────────────────────────────────────────────────────────────────────────────
// Wiring in the detail view (read as source: the view loads over effects, which a static render does not run)
// ─────────────────────────────────────────────────────────────────────────────

describe('the buttons of a rate card', () => {
  it('name the card they act on, for a screen reader', () => {
    const html = renderToStaticMarkup(
      React.createElement(RateCardsPanel, {
        view: rateView(), access: 'byFlags', drafting: {}, busy: false, onImport: () => undefined, onPublish: () => undefined, onDelete: () => undefined,
      })
    );
    expect(html).toContain('aria-label="Publish rates: 2026 rates"');
    expect(html).toContain('aria-label="Delete draft: 2026 rates"');
  });
});

describe('the detail view', () => {
  const code = fs.readFileSync(path.resolve(__dirname, '../components/ProcedureDetailView.tsx'), 'utf8');

  it('shows the rates panel only on a Rate card Procedure, with the access the grid uses', () => {
    expect(code).toMatch(/\{view\.type === 'RateCard' && \(\s*<RateCardsPanel\s+view=\{view\}\s+access=\{writeAccess\}/);
  });

  it('gives the publish dialog the version\'s rates', () => {
    expect(code).toMatch(/const publishCheck =\s*dialog\.kind === 'publish'\s*\?\s*publishRatesCheck\(view,/);
    expect(code).toMatch(/rates=\{publishCheck\}/);
  });

  it('confirms before publishing rates and before deleting a draft', () => {
    expect(code).toMatch(/onPublish=\{card => openRatesDialog\(\{ kind: 'publishRates', card \}\)\}/);
    expect(code).toMatch(/onDelete=\{card => openRatesDialog\(\{ kind: 'deleteRates', card \}\)\}/);
    expect(code).toMatch(/confirmLabel="Delete draft"\s+destructive/);
  });

  // What the confirm button of a dialog runs, and which API call that function makes.
  const confirms = (source: string, kind: string) =>
    new RegExp(`onConfirm=\\{\\(\\) => dialog\\.kind === '${kind}' && void (\\w+)\\(dialog\\.card\\)\\}`).exec(source)?.[1];
  const calls = (source: string, fn: string) =>
    [...(new RegExp(`const ${fn} = async [\\s\\S]*?\\n  \\};`).exec(source)?.[0] ?? '').matchAll(/await api\.(\w+)\(/g)].map(m => m[1]);

  it.each([['deleteRates', 'deleteRateCard'], ['publishRates', 'publishRateCard']])('confirming %s calls only %s', (kind, call) => {
    expect(confirms(code, kind)).toBe(kind);
    expect(calls(code, kind)).toEqual([call]);
    // Must-fire control: the delete confirmation wired to the publish (uac-r2, #4506).
    expect(confirms(code.replace(`&& void ${kind}(dialog.card)}`, '&& void other(dialog.card)}'), kind)).toBe('other');
  });
});
