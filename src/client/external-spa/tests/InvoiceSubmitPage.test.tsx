// InvoiceSubmitPage (ebilling-r1 task 051, FR-18 / FR-19 / FR-45): the real page, the shared InvoiceSubmissionWizard,
// WizardShell, FileUploadZone, web-api-client, bff-client and backend selection run. fetch and the token acquirer (the
// seam each plane's bootstrap points at its own strategy) are fakes: a URL-routed BFF that records every request.
// Every assertion is about what goes over the wire and what the user sees.
import * as React from 'react';
import * as fs from 'fs';
import * as path from 'path';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { warmHeavyImportsBeforeAll } from './warmHeavyImports';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useNavigate } from 'react-router-dom';

// teams-js fetches its valid-domains list when first loaded; a fake keeps the recorded traffic to the SPA's own calls.
vi.mock('@microsoft/teams-js', () => ({
  app: {
    initialize: vi.fn(),
    getContext: vi.fn(),
    notifyAppLoaded: vi.fn(),
    notifySuccess: vi.fn(),
    notifyFailure: vi.fn(),
  },
  nestedAppAuth: { isNAAChannelRecommended: vi.fn(() => false) },
  authentication: { getAuthToken: vi.fn() },
}));

vi.mock('@azure/msal-react', () => ({
  useMsal: () => ({ instance: { loginRedirect: vi.fn(async () => undefined) }, accounts: [], inProgress: 'none' }),
}));

// The Invoices widget test needs the widget, not the shared grid behind it. The stub stands in for the grid's
// `hostCommands` slot: every host command it is handed is rendered as a button INSIDE the grid element, the way the
// real grid puts it in its own toolbar, so a button outside the grid is a standalone one.
vi.mock('../src/widgets/GridWidgetBody', () => ({
  createGridWidgetBody:
    () => (props: { hostCommands?: ReadonlyArray<{ id: string; label: string; onInvoke: () => void }> }) =>
      React.createElement(
        'div',
        { 'data-testid': 'invoices-grid' },
        'grid',
        ...(props.hostCommands ?? []).map(c =>
          React.createElement('button', { key: c.id, 'data-command-id': c.id, onClick: () => c.onInvoke() }, c.label)
        )
      ),
}));

// iss052: the shell's record opener, observed. The page is rendered without the shell, so the real one would be a no-op; the
// stand-in records every target the result screen's links ask for. Everything else in the module is the real one.
const opener = vi.hoisted(() => ({ openRecord: vi.fn() }));
vi.mock('../src/components/detail/RecordOpener', async importOriginal => ({
  ...(await importOriginal<typeof import('../src/components/detail/RecordOpener')>()),
  useOpenRecord: () => opener.openRecord,
}));

const SLOW = { timeout: 60000 };
const MATTER_ID = '3f2c9a10-5b6d-4e7f-8a9b-0c1d2e3f4a5b';
const PROJECT_ID = '4a2c9a10-5b6d-4e7f-8a9b-0c1d2e3f4a5c';
const SUBMISSION_ID = '5b2c9a10-5b6d-4e7f-8a9b-0c1d2e3f4a5d';
const CONTOSO = {
  customerKey: 'contoso',
  displayName: 'Contoso',
  bffBaseUrl: 'https://contoso-bff.test',
  bffAppId: 'aaaaaaaa-0000-0000-0000-00000000000a',
};

interface Call {
  url: string;
  method: string;
  authorization: string | undefined;
  contentType: string | undefined;
  /** FormData entries (file as its name). */
  form: Record<string, string> | null;
  /** A JSON body, verbatim. */
  json: string | null;
}

/** What the fake BFF answers; per test. */
interface Script {
  /** GET /api/v1/external/invoice-submissions (the probe). */
  probe: () => Response;
  /** POST .../invoice-submissions. */
  submit: () => Response;
  /** GET .../invoice-submissions/{id}, one answer per read (the last repeats). */
  status: Array<() => Response>;
  /** GET /api/v1/external/me (the caller's firms are `firms`). */
  me: () => Response;
  /** GET .../invoice-submissions/firm-records?firmId= (D-106): the caller's readable records the firm is linked to. */
  firmRecords: (firmId: string) => Response;
  /** GET /api/v1/external/ebilling/submissions/{id}/outcome (ebilling-r1 task 134): the report of a Rejected submission. */
  outcome: () => Response;
}

const FIRM_ALPHA = { firmId: 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa', name: 'Alpha LLP' };
const FIRM_BETA = { firmId: 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb', name: 'Beta & Co' };
const FLAGGED_PROJECT = 'dddddddd-dddd-4ddd-8ddd-dddddddddddd';
type SubmitFlag = boolean | null | 'absent';
/**
 * `/me` with these `firms`, and entries carrying the BFF's `canSubmitInvoice` (#3576 / #3159): a flagged-only project, the
 * picker's project (`PROJECT_ID`) and its matter (`MATTER_ID`, a `records` entry). By default the flag is `true` when `firms`
 * is non-empty, `false` when it is empty, and absent when `firms` is not an array (eBilling off: the BFF sends neither).
 * `'absent'` leaves the flag out; `perRecord` overrides it for one record id (the picker lists only flagged records).
 */
const meWith =
  (
    firms: unknown,
    canSubmitInvoice: SubmitFlag = Array.isArray(firms) ? firms.length > 0 : 'absent',
    perRecord: Record<string, SubmitFlag> = {}
  ) =>
  () => {
    const flag = (id: string) => {
      const value = id in perRecord ? perRecord[id] : canSubmitInvoice;
      return value === 'absent' ? {} : { canSubmitInvoice: value };
    };
    return json(200, {
      contactId: 'cccccccc-cccc-4ccc-8ccc-cccccccccccc',
      email: 'ann@firm.example',
      projects: [
        { projectId: FLAGGED_PROJECT, accessLevel: 'Collaborate', ...flag(FLAGGED_PROJECT) },
        { projectId: PROJECT_ID, accessLevel: 'Collaborate', ...flag(PROJECT_ID) },
      ],
      records: [{ recordType: 'matter', recordId: MATTER_ID, accessLevel: 'Collaborate', ...flag(MATTER_ID) }],
      firms,
    });
  };

let calls: Call[];
let script: Script;

const json = (status: number, body: unknown): Response =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

/** The firm-records body: the ids (among the caller's readable records) the firm is linked to. */
const linkedTo = (
  firmId: string,
  matters: string[],
  projects: string[],
  partial = false,
  truncated = false
): Response => json(200, { firmId, matters, projects, workAssignments: [], partial, truncated });

const problem = (status: number, detail: string | undefined, errorCode?: string): Response =>
  json(status, { status, title: 'refused', ...(detail ? { detail } : {}), ...(errorCode ? { errorCode } : {}) });

const statusView = (over: Record<string, unknown> = {}) => ({
  submissionId: SUBMISSION_ID,
  trackingNumber: 'TRK-0001',
  firmInvoiceNumber: 'INV-9',
  status: 'Processing',
  ...over,
});

/** The submission outcome a Rejected submission reads (`FirmOutcome`, camelCase, enums as names). */
const REJECTED_OUTCOME = {
  kind: 'SubmissionRejected',
  trackingNumber: 'TRK-0001',
  statusLabel: 'Rejected',
  billedTotal: null,
  approvedTotal: null,
  degraded: false,
  items: [
    {
      decision: 'RejectionFinding',
      reason: null,
      firmReasons: ['The billed rate is above the approved rate.'],
      citations: [],
      lineNumber: 4,
      valuesRead: [{ name: 'Rate', value: '540' }],
      reasonCode: 'approved_rate.above_approved',
    },
  ],
};

const ACCEPTED_202 = () =>
  json(202, {
    submissionId: SUBMISSION_ID,
    jobId: 'job-1',
    trackingNumber: 'TRK-0001',
    statusUrl: `/api/v1/external/invoice-submissions/${SUBMISSION_ID}`,
  });

beforeEach(() => {
  opener.openRecord.mockReset();
  calls = [];
  script = {
    probe: () => json(200, []),
    submit: ACCEPTED_202,
    status: [() => json(200, statusView({ status: 'Accepted' }))],
    me: meWith([FIRM_ALPHA]),
    // Every firm is linked to the matter and the project unless a test says otherwise.
    firmRecords: firmId => linkedTo(firmId, [MATTER_ID], [PROJECT_ID]),
    outcome: () => json(200, REJECTED_OUTCOME),
  };
  localStorage.clear();
  sessionStorage.clear();
  window.history.replaceState(null, '', '/');
  let statusReads = 0;
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string, init?: RequestInit) => {
      const headers = (init?.headers ?? {}) as Record<string, string>;
      const method = init?.method ?? 'GET';
      const body = init?.body;
      let form: Record<string, string> | null = null;
      if (body instanceof FormData) {
        form = {};
        body.forEach((value, key) => {
          form![key] = value instanceof File ? value.name : String(value);
        });
      }
      calls.push({
        url,
        method,
        authorization: headers.Authorization,
        contentType: headers['Content-Type'],
        form,
        json: typeof body === 'string' ? body : null,
      });

      const p = new URL(url).pathname;
      if (method === 'GET' && p === '/api/v1/external/invoice-submissions') return script.probe();
      if (method === 'GET' && p === '/api/v1/external/me') return script.me();
      if (method === 'GET' && p === `/api/v1/external/ebilling/submissions/${SUBMISSION_ID}/outcome`) {
        return script.outcome();
      }
      if (method === 'GET' && p === '/api/v1/external/invoice-submissions/firm-records') {
        return script.firmRecords(new URL(url).searchParams.get('firmId') ?? '');
      }
      if (method === 'GET' && p === '/api/v1/external/projects') {
        return json(200, {
          value: [{ sprk_projectid: PROJECT_ID, sprk_name: 'Patent portfolio', sprk_referencenumber: 'P-77' }],
        });
      }
      if (method === 'POST' && p === '/api/v1/external/api/dataverse/fetch') {
        const entity = (JSON.parse(String(body)) as { entityName: string }).entityName;
        if (entity === 'sprk_matter') {
          return json(200, {
            entities: [
              { sprk_matterid: MATTER_ID, sprk_mattername: 'Acme v. Roadrunner', sprk_matternumber: 'M-1001' },
            ],
            moreRecords: false,
          });
        }
        return json(200, { entities: [], moreRecords: false });
      }
      if (
        method === 'POST' &&
        /^\/api\/v1\/external\/(matters|projects|workassignments)\/[^/]+\/invoice-submissions$/.test(p)
      ) {
        return script.submit();
      }
      if (method === 'GET' && p.startsWith('/api/v1/external/invoice-submissions/')) {
        const answer = script.status[Math.min(statusReads, script.status.length - 1)];
        statusReads += 1;
        return answer();
      }
      return problem(404, 'unexpected route in test');
    })
  );
});

afterEach(() => {
  vi.unstubAllGlobals();
});

/** Fresh module graph; the plane's backend is activated and its acquirer installed, as the plane bootstrap does. */
async function load(plane: 'ciam' | 'workforce' = 'ciam') {
  vi.resetModules();
  const selection = await import('../src/auth/backend-selection');
  const msalAuth = await import('../src/auth/msal-auth');
  msalAuth.setActiveBffTokenAcquirer(vi.fn(async () => `${plane}-token`));
  selection.activateBackend(plane, { ...CONTOSO });
  const { InvoiceSubmitPage } = await import('../src/pages/InvoiceSubmitPage');
  const { INVOICE_SUBMIT_PATH } = await import('../src/pages/invoiceSubmitLink');
  const { default: InvoicesWidgetBody } = await import('../src/widgets/InvoicesWidget');
  return { InvoiceSubmitPage, INVOICE_SUBMIT_PATH, InvoicesWidgetBody };
}

function renderPage(Page: React.FC, entry: string) {
  return render(
    React.createElement(
      MemoryRouter,
      { initialEntries: [entry] },
      React.createElement(
        Routes,
        null,
        React.createElement(Route, { path: '/invoices/submit', element: React.createElement(Page) }),
        React.createElement(Route, { path: '*', element: React.createElement('div', null, 'left the page') })
      )
    )
  );
}

const next = () => screen.findByRole('button', { name: /^next$/i });
/** The suite does not load jest-dom: a button is enabled when its `disabled` flag is clear. */
const isEnabled = (el: HTMLElement) => !(el as HTMLButtonElement).disabled;

/** Choose the matter, upload a PDF and reach the Details step. */
async function toDetails() {
  fireEvent.click(await screen.findByRole('radio', { name: /Acme v\. Roadrunner/ }, SLOW));
  fireEvent.click(await next());
  const input = await waitFor(() => {
    const el = document.querySelector('input[type="file"]');
    if (!el) throw new Error('no file input yet');
    return el as HTMLInputElement;
  });
  fireEvent.change(input, {
    target: { files: [new File(['%PDF-1.4 test'], 'invoice.pdf', { type: 'application/pdf' })] },
  });
  await waitFor(() => expect(isEnabled(screen.getByRole('button', { name: /^next$/i }))).toBe(true));
  fireEvent.click(await next());
  return screen.findByLabelText(/Firm invoice number/i);
}

const submitCalls = () => calls.filter(c => c.method === 'POST' && c.url.includes('/invoice-submissions'));

// The cold load of Fluent and the icon set, under a 180 s hook budget instead of the first test's 30/60 s (#2964).
warmHeavyImportsBeforeAll();

describe('InvoiceSubmitPage — submit', () => {
  it(
    'a firm user picks an accessible matter, uploads a PDF with the required firm invoice number, sees Processing then Accepted with the tracking number',
    async () => {
      script.status = [
        () => json(200, statusView({ status: 'Processing' })),
        () => json(200, statusView({ status: 'Accepted' })),
      ];
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, '/invoices/submit');

      // The picker offers the caller's projects, matters and work assignments (three reads), narrowed to the records
      // linked to the firm. The availability probe is /me (its `firms`), not a list read; /me is read again for the firms,
      // and once more (once per page) for the records' `canSubmitInvoice` flags.
      const firmInvoiceNumber = await toDetails();
      expect(
        calls
          .filter(c => c.method === 'GET')
          .map(c => new URL(c.url).pathname)
          .sort()
      ).toEqual([
        '/api/v1/external/invoice-submissions/firm-records', // the records linked to the firm (D-106)
        '/api/v1/external/me', // the availability probe
        '/api/v1/external/me', // the caller's firms (one here: no firm step)
        '/api/v1/external/me', // the records' submit flags (#3576)
        '/api/v1/external/projects',
      ]);
      expect(calls.find(c => c.url.includes('/firm-records'))?.url).toContain(`firmId=${FIRM_ALPHA.firmId}`);
      // The probe made no list read: that route is only the fallback when `firms` is absent.
      expect(calls.some(c => new URL(c.url).pathname === '/api/v1/external/invoice-submissions')).toBe(false);
      // Matters and work assignments: one Tier-2-scoped module read each.
      expect(calls.filter(c => c.url.includes('/dataverse/fetch'))).toHaveLength(2);

      // D-91: cannot submit with the firm invoice number blank.
      const submit = screen.getByRole('button', { name: 'Submit invoice' });
      expect(isEnabled(submit)).toBe(false);
      fireEvent.change(firmInvoiceNumber, { target: { value: 'INV-9' } });
      fireEvent.change(screen.getByLabelText(/PO number/i), { target: { value: 'PO-5' } });
      expect(isEnabled(submit)).toBe(true);
      fireEvent.click(submit);

      expect(await screen.findByText('Invoice received', {}, SLOW)).toBeTruthy();
      const posts = submitCalls();
      expect(posts).toHaveLength(1);
      expect(posts[0]).toMatchObject({
        url: `https://contoso-bff.test/api/v1/external/matters/${MATTER_ID}/invoice-submissions`,
        method: 'POST',
        authorization: 'Bearer ciam-token',
        contentType: undefined, // multipart boundary is the browser's
        form: { file: 'invoice.pdf', firmInvoiceNumber: 'INV-9', poNumber: 'PO-5' },
      });
      // The server picks the firm: the client names none.
      expect(posts[0].url).not.toContain('firmId');
      expect(Object.keys(posts[0].form ?? {})).not.toContain('firmId');

      expect((await screen.findAllByText('Processing', {}, SLOW)).length).toBeGreaterThan(0);
      expect(screen.getByTestId('invoice-tracking-number').textContent).toBe('TRK-0001');
      expect(await screen.findByText(/The invoice was accepted/i, {}, { timeout: 10000 })).toBeTruthy();

      // Leaving and returning: the address now carries the submission, without a router navigation.
      expect(window.location.pathname + window.location.search).toBe(`/invoices/submit?submissionId=${SUBMISSION_ID}`);
    },
    SLOW
  );

  it(
    'a Rejected result says it was rejected (no internal reason code, iss052) and shows the outcome report, not the placeholder (task 134)',
    async () => {
      script.status = [() => json(200, statusView({ status: 'Rejected', outcomeReasonCode: 'duplicate_invoice' }))];
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, '/invoices/submit');
      fireEvent.change(await toDetails(), { target: { value: 'INV-9' } });
      fireEvent.click(screen.getByRole('button', { name: 'Submit invoice' }));

      // iss052 fix round 1: the SPA says the invoice was rejected; the internal reason code is not shown to the firm.
      expect(await screen.findByText('The invoice was rejected.', {}, SLOW)).toBeTruthy();
      expect(screen.queryByText(/duplicate_invoice|Reason:/)).toBeNull();
      const report = await screen.findByTestId('invoice-outcome-report', {}, SLOW);
      expect(report.getAttribute('data-kind')).toBe('SubmissionRejected');
      // The shared `renderSubmissionReport` (also used by the record's modal wizard) draws the wrapper.
      expect(screen.getByTestId('submission-outcome-report').contains(report)).toBe(true);
      expect(screen.getByText('Line 4')).toBeTruthy();
      expect(screen.getByText('The billed rate is above the approved rate.')).toBeTruthy();
      expect(screen.queryByTestId('invoice-report-placeholder')).toBeNull();
      expect(calls.some(c => c.url.endsWith(`/api/v1/external/ebilling/submissions/${SUBMISSION_ID}/outcome`))).toBe(
        true
      );
    },
    SLOW
  );

  const REFUSALS: Array<[string, () => Response, RegExp]> = [
    [
      '400 not_pdf (the server detail)',
      () => problem(400, 'Only PDF invoices are accepted.', 'ebilling.submission.not_pdf'),
      /Only PDF invoices are accepted\./,
    ],
    [
      '400 firm_invoice_number_required (code text, no detail)',
      () => problem(400, undefined, 'ebilling.submission.firm_invoice_number_required'),
      /Enter the firm invoice number/,
    ],
    [
      '403 record_forbidden',
      () => problem(403, undefined, 'ebilling.submission.record_forbidden'),
      /do not have access to submit an invoice against this record/i,
    ],
    [
      '413 too_large (the server detail)',
      () => problem(413, 'The file is larger than the 25 MB limit.', 'ebilling.submission.too_large'),
      /larger than the 25 MB limit/,
    ],
    [
      '503 ebilling.disabled',
      () => problem(503, undefined, 'ebilling.disabled'),
      /Invoice submission is not available/,
    ],
  ];

  it.each(REFUSALS)(
    'server %s: the message shows by its code and the flow does not advance',
    async (_name, refusal, message) => {
      script.submit = refusal;
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, '/invoices/submit');
      fireEvent.change(await toDetails(), { target: { value: 'INV-9' } });
      fireEvent.click(screen.getByRole('button', { name: 'Submit invoice' }));

      expect(await screen.findByText(message, {}, SLOW)).toBeTruthy();
      expect(screen.queryByText('Invoice received')).toBeNull();
      expect(submitCalls()).toHaveLength(1);
      // No status read, no address rewrite: nothing was submitted.
      expect(calls.some(c => c.method === 'GET' && c.url.includes(`/invoice-submissions/${SUBMISSION_ID}`))).toBe(
        false
      );
      expect(window.location.search).toBe('');
      expect(screen.getByLabelText(/Firm invoice number/i)).toBeTruthy();
    },
    SLOW
  );

  it(
    'the only requests are the probe, /me (the firms), the record reads and the invoice-submissions routes; nothing targets an invoice line',
    async () => {
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, '/invoices/submit');
      fireEvent.change(await toDetails(), { target: { value: 'INV-9' } });
      fireEvent.click(screen.getByRole('button', { name: 'Submit invoice' }));
      await screen.findByText('Invoice received', {}, SLOW);

      for (const c of calls) {
        const p = new URL(c.url).pathname;
        expect(p).toMatch(
          /^\/api\/v1\/external\/(invoice-submissions(\/[^/]+)?|me|projects|api\/dataverse\/fetch|matters\/[^/]+\/invoice-submissions)$/
        );
        expect(c.url).not.toMatch(/billingevent|invoiceline/i);
        expect(c.json ?? '').not.toMatch(/sprk_billingevent|sprk_invoice\b|sprk_invoicesubmission/i);
      }
      // The matter read asks for the admitted columns only (ExternalAccessModule ReadableColumns).
      const fetches = calls
        .filter(c => c.url.includes('/dataverse/fetch'))
        .map(c => JSON.parse(c.json ?? '{}') as { entityName: string; fetchXml: string });
      const matterRead = fetches.find(f => f.entityName === 'sprk_matter');
      expect([...(matterRead?.fetchXml.matchAll(/attribute name="([^"]+)"/g) ?? [])].map(m => m[1])).toEqual([
        'sprk_matterid',
        'sprk_mattername',
        'sprk_matternumber',
      ]);
    },
    SLOW
  );
});

describe('InvoiceSubmitPage — Choose firm (owner, 2026-10-17: add a firm step)', () => {
  const firmRadio = (name: string) => screen.findByRole('radio', { name }, SLOW);

  it(
    'a caller with several firms must choose one first, and the choice goes over the wire as the firmId query parameter',
    async () => {
      script.me = meWith([FIRM_ALPHA, FIRM_BETA]);
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, '/invoices/submit');

      // The Firm step is first, lists exactly the firms /me returned, and blocks Next until one is picked.
      await firmRadio('Alpha LLP');
      expect(isEnabled(await next())).toBe(false);
      fireEvent.click(screen.getByRole('radio', { name: 'Beta & Co' }));
      expect(isEnabled(await next())).toBe(true);
      fireEvent.click(await next());

      const firmInvoiceNumber = await toDetails();
      fireEvent.change(firmInvoiceNumber, { target: { value: 'INV-9' } });
      fireEvent.click(screen.getByRole('button', { name: 'Submit invoice' }));

      expect(await screen.findByText('Invoice received', {}, SLOW)).toBeTruthy();
      const posts = submitCalls();
      expect(posts).toHaveLength(1);
      expect(posts[0].url).toBe(
        `https://contoso-bff.test/api/v1/external/matters/${MATTER_ID}/invoice-submissions?firmId=${FIRM_BETA.firmId}`
      );
      // firmId is a QUERY parameter (task 044 reads it there); it is not also a form field.
      expect(Object.keys(posts[0].form ?? {})).not.toContain('firmId');
    },
    SLOW
  );

  it(
    'cannot leave the Firm step without a choice',
    async () => {
      script.me = meWith([FIRM_ALPHA, FIRM_BETA]);
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, '/invoices/submit');

      await firmRadio('Alpha LLP');
      expect(isEnabled(await next())).toBe(false);
      expect(screen.queryByRole('radio', { name: /Acme v\. Roadrunner/ })).toBeNull();
      expect(submitCalls()).toHaveLength(0);
    },
    SLOW
  );

  it.each([
    ['one firm', meWith([FIRM_ALPHA])],
    // The firm names could not be read (firms null) while the BFF still flagged the records: the flag decides the picker.
    ['firms unknown (null) but the records flagged', meWith(null, true)],
  ])(
    'with %s there is no firm step and no firmId is sent',
    async (_name, me) => {
      script.me = me;
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, '/invoices/submit');

      const firmInvoiceNumber = await toDetails();
      expect(screen.queryByText('Choose the firm this invoice is from')).toBeNull();
      fireEvent.change(firmInvoiceNumber, { target: { value: 'INV-9' } });
      fireEvent.click(screen.getByRole('button', { name: 'Submit invoice' }));

      expect(await screen.findByText('Invoice received', {}, SLOW)).toBeTruthy();
      const posts = submitCalls();
      expect(posts).toHaveLength(1);
      expect(posts[0].url).not.toContain('firmId');
    },
    SLOW
  );

  it(
    'must-fire (#3576): the picker lists only the records whose /me entry says canSubmitInvoice true',
    async () => {
      script.me = meWith([FIRM_ALPHA], true, { [PROJECT_ID]: false });
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, '/invoices/submit');

      expect(await screen.findByRole('radio', { name: /Acme v\. Roadrunner/ }, SLOW)).toBeTruthy();
      expect(screen.queryByRole('radio', { name: /Patent portfolio/ })).toBeNull();
      // must-not-fire for the /me failure below: an answered /me shows no read error.
      expect(screen.queryByText(/The service is unavailable right now/)).toBeNull();
      expect(screen.queryByText(/could not be confirmed/)).toBeNull();
    },
    SLOW
  );

  it(
    'must-fire (#3576 review): a 503 from the /me read behind the picker shows the unavailable message, not the unconfirmed-submit text',
    async () => {
      // /me is read three times before the picker: the probe, the firms, then the submit flags. Only the third fails, once.
      const ok = meWith([FIRM_ALPHA]);
      let meReads = 0;
      script.me = () => {
        meReads += 1;
        return meReads === 3 ? problem(503, undefined, 'external.me.unavailable') : ok();
      };
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, '/invoices/submit');

      expect(await screen.findByText(/The service is unavailable right now/, {}, SLOW)).toBeTruthy();
      expect(screen.queryByText(/could not be confirmed/)).toBeNull();
      expect(screen.queryByRole('radio', { name: /Acme v\. Roadrunner/ })).toBeNull();
      expect(meReads).toBe(3);
    },
    SLOW
  );

  it.each([
    ['no firm (every flag false)', meWith([])],
    ['flags absent', meWith([FIRM_ALPHA], 'absent')],
  ])(
    'must-fire (#3576): with %s no record is offered',
    async (_name, me) => {
      script.me = me;
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, '/invoices/submit');

      expect(
        await screen.findByText(
          /You do not have a record to submit an invoice against|No record that you can submit/,
          {},
          SLOW
        )
      ).toBeTruthy();
      expect(screen.queryByRole('radio', { name: /Acme v\. Roadrunner/ })).toBeNull();
      expect(screen.queryByRole('radio', { name: /Patent portfolio/ })).toBeNull();
    },
    SLOW
  );

  it(
    'must-not-fire: an entry whose recordId is upper-case still flags its record',
    async () => {
      const upper = () => {
        const body = {
          contactId: 'cccccccc-cccc-4ccc-8ccc-cccccccccccc',
          email: 'ann@firm.example',
          projects: [{ projectId: PROJECT_ID.toUpperCase(), accessLevel: 'Collaborate', canSubmitInvoice: true }],
          records: [
            {
              recordType: 'matter',
              recordId: MATTER_ID.toUpperCase(),
              accessLevel: 'Collaborate',
              canSubmitInvoice: true,
            },
          ],
          firms: [FIRM_ALPHA],
        };
        return json(200, body);
      };
      script.me = upper;
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, '/invoices/submit');

      expect(await screen.findByRole('radio', { name: /Acme v\. Roadrunner/ }, SLOW)).toBeTruthy();
      expect(screen.getByRole('radio', { name: /Patent portfolio/ })).toBeTruthy();
    },
    SLOW
  );

  it(
    'lists only the records linked to the chosen firm (D-106), and asks again when another firm is chosen',
    async () => {
      script.me = meWith([FIRM_ALPHA, FIRM_BETA]);
      // Alpha is linked to the matter only; Beta to the project only.
      script.firmRecords = firmId =>
        firmId === FIRM_ALPHA.firmId ? linkedTo(firmId, [MATTER_ID], []) : linkedTo(firmId, [], [PROJECT_ID]);
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, '/invoices/submit');

      // Nothing about records is asked before a firm is chosen.
      await firmRadio('Alpha LLP');
      expect(calls.some(c => c.url.includes('/firm-records'))).toBe(false);
      expect(calls.some(c => new URL(c.url).pathname === '/api/v1/external/projects')).toBe(false);

      fireEvent.click(screen.getByRole('radio', { name: 'Alpha LLP' }));
      fireEvent.click(await next());
      expect(await screen.findByRole('radio', { name: /Acme v\. Roadrunner/ }, SLOW)).toBeTruthy();
      expect(screen.queryByRole('radio', { name: /Patent portfolio/ })).toBeNull();

      fireEvent.click(screen.getByRole('button', { name: /^back$/i }));
      fireEvent.click(await firmRadio('Beta & Co'));
      fireEvent.click(await next());
      expect(await screen.findByRole('radio', { name: /Patent portfolio/ }, SLOW)).toBeTruthy();
      expect(screen.queryByRole('radio', { name: /Acme v\. Roadrunner/ })).toBeNull();
      expect(
        calls.filter(c => c.url.includes('/firm-records')).map(c => new URL(c.url).searchParams.get('firmId'))
      ).toEqual([FIRM_ALPHA.firmId, FIRM_BETA.firmId]);
    },
    SLOW
  );

  it(
    'says so when no record is linked to the firm, and when the link read failed (partial) it does not read as "none"',
    async () => {
      script.firmRecords = firmId => linkedTo(firmId, [], [], false);
      const { InvoiceSubmitPage } = await load();
      const view = renderPage(InvoiceSubmitPage, '/invoices/submit');
      expect(await screen.findByText(/is linked to this firm/i, {}, SLOW)).toBeTruthy();
      expect(isEnabled(await next())).toBe(false);
      view.unmount();

      script.firmRecords = firmId => linkedTo(firmId, [MATTER_ID], [], true);
      renderPage((await load()).InvoiceSubmitPage, '/invoices/submit');
      expect(await screen.findByRole('radio', { name: /Acme v\. Roadrunner/ }, SLOW)).toBeTruthy();
      expect(screen.getByTestId('records-partial')).toBeTruthy();
    },
    SLOW
  );

  it(
    'says the list is cut short when the firm-records read reports it was truncated at the BFF bound (a linked record may be missing)',
    async () => {
      script.firmRecords = firmId => linkedTo(firmId, [MATTER_ID], [], false, true);
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, '/invoices/submit');
      expect(await screen.findByRole('radio', { name: /Acme v\. Roadrunner/ }, SLOW)).toBeTruthy();
      expect(screen.getByTestId('records-truncated')).toBeTruthy();
      expect(screen.queryByTestId('records-partial')).toBeNull();
    },
    SLOW
  );

  it(
    'a refused or failed firm-records read shows the failure and never an unfiltered list',
    async () => {
      script.firmRecords = () => problem(403, undefined, 'ebilling.submission.use_internal_route');
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, '/invoices/submit');
      expect(await screen.findByText(/submitted from the internal workspace/i, {}, SLOW)).toBeTruthy();
      expect(screen.queryByRole('radio', { name: /Acme v\. Roadrunner/ })).toBeNull();
      expect(screen.queryByRole('radio', { name: /Patent portfolio/ })).toBeNull();
    },
    SLOW
  );

  it(
    'with firms unknown (null) the records are not narrowed (no firm-records read): the server checks the link on submit',
    async () => {
      script.me = meWith(null, true);
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, '/invoices/submit');
      expect(await screen.findByRole('radio', { name: /Acme v\. Roadrunner/ }, SLOW)).toBeTruthy();
      expect(screen.getByRole('radio', { name: /Patent portfolio/ })).toBeTruthy();
      expect(calls.some(c => c.url.includes('/firm-records'))).toBe(false);
    },
    SLOW
  );

  it(
    'a 400 firm_required on submit brings the Choose firm step in, then the chosen firm goes as firmId',
    async () => {
      // /me says null the first time (unknown), several firms after the refusal.
      let meReads = 0;
      script.me = () => (++meReads <= 2 ? meWith(null, true)() : meWith([FIRM_ALPHA, FIRM_BETA])());
      let posts = 0;
      script.submit = () =>
        ++posts === 1 ? problem(400, undefined, 'ebilling.submission.firm_required') : ACCEPTED_202();
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, '/invoices/submit');

      fireEvent.change(await toDetails(), { target: { value: 'INV-9' } });
      fireEvent.click(screen.getByRole('button', { name: 'Submit invoice' }));

      expect(await screen.findByText('Choose the firm this invoice is from', {}, SLOW)).toBeTruthy();
      fireEvent.click(screen.getByRole('radio', { name: 'Beta & Co' }));
      fireEvent.click(await next());
      // The record is still chosen (offered under the firm), the file and the number are kept.
      await screen.findByRole('radio', { name: /Acme v\. Roadrunner/ }, SLOW);
      fireEvent.click(await next());
      await waitFor(() => expect(isEnabled(screen.getByRole('button', { name: /^next$/i }))).toBe(true));
      fireEvent.click(await next());
      expect(((await screen.findByLabelText(/Firm invoice number/i)) as HTMLInputElement).value).toBe('INV-9');
      fireEvent.click(screen.getByRole('button', { name: 'Submit invoice' }));

      expect(await screen.findByText('Invoice received', {}, SLOW)).toBeTruthy();
      const sent = submitCalls();
      expect(sent).toHaveLength(2);
      expect(sent[0].url).not.toContain('firmId');
      expect(sent[1].url).toContain(`?firmId=${FIRM_BETA.firmId}`);
    },
    SLOW
  );

  it(
    'shows the server refusal when the chosen firm is refused, and does not advance',
    async () => {
      script.me = meWith([FIRM_ALPHA, FIRM_BETA]);
      script.submit = () => problem(403, undefined, 'ebilling.submission.firm_forbidden');
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, '/invoices/submit');

      fireEvent.click(await firmRadio('Alpha LLP'));
      fireEvent.click(await next());
      const firmInvoiceNumber = await toDetails();
      fireEvent.change(firmInvoiceNumber, { target: { value: 'INV-9' } });
      fireEvent.click(screen.getByRole('button', { name: 'Submit invoice' }));

      expect(await screen.findByText(/not allowed to submit invoices for this firm/i, {}, SLOW)).toBeTruthy();
      expect(screen.queryByText('Invoice received')).toBeNull();
    },
    SLOW
  );
});

// R4 task 007 (FR-10), agreed with ebilling-r1: `?invoiceRecord={kind}:{guid}` preselects a record in the wizard. The option
// comes from the page's own `loadRecords` result (no name in the address), a firm is never picked by the link, and
// `submissionId` still wins. Every "preselected" test has its "not preselected" twin below.
describe('InvoiceSubmitPage — ?invoiceRecord= preselect (R4 task 007, FR-10)', () => {
  const MATTER_LINK = `/invoices/submit?invoiceRecord=${encodeURIComponent(`matter:${MATTER_ID}`)}`;
  const firmRadio = (name: string) => screen.findByRole('radio', { name }, SLOW);
  const recordRadio = (name: RegExp) => screen.findByRole('radio', { name }, SLOW);
  const isChecked = (el: HTMLElement) => (el as HTMLInputElement).checked;
  const firmRecordReads = () => calls.filter(c => c.url.includes('/firm-records'));
  const projectReads = () => calls.filter(c => new URL(c.url).pathname === '/api/v1/external/projects');

  /** The Record step is shown, its list loaded, and nothing in it is chosen. */
  async function expectNothingChosen() {
    const radios = await screen.findAllByRole('radio', { name: /Acme v\. Roadrunner|Patent portfolio/ }, SLOW);
    for (const radio of radios) expect(isChecked(radio)).toBe(false);
    expect(isEnabled(await next())).toBe(false);
  }

  it(
    'a single-firm caller goes straight to the Record step with the linked record chosen, and no list is read twice',
    async () => {
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, MATTER_LINK);

      const matter = await recordRadio(/Acme v\. Roadrunner/);
      expect(isChecked(matter)).toBe(true);
      // The other record on the list is not chosen, and the wizard lets the caller go on.
      expect(isChecked(screen.getByRole('radio', { name: /Patent portfolio/ }))).toBe(false);
      expect(isEnabled(await next())).toBe(true);
      expect(screen.queryByText('Choose the firm this invoice is from')).toBeNull();
      // The page's own read was handed to the wizard: one firm-records read and one projects read, not two.
      expect(firmRecordReads()).toHaveLength(1);
      expect(projectReads()).toHaveLength(1);
      expect(firmRecordReads()[0].url).toContain(`firmId=${FIRM_ALPHA.firmId}`);
    },
    SLOW
  );

  it(
    'the GUID is matched without regard to case, and the chosen record is the one that gets submitted against',
    async () => {
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, `/invoices/submit?invoiceRecord=matter:${MATTER_ID.toUpperCase()}`);

      expect(isChecked(await recordRadio(/Acme v\. Roadrunner/))).toBe(true);
      fireEvent.click(await next());
      const input = await waitFor(() => {
        const el = document.querySelector('input[type="file"]');
        if (!el) throw new Error('no file input yet');
        return el as HTMLInputElement;
      });
      fireEvent.change(input, {
        target: { files: [new File(['%PDF-1.4 test'], 'invoice.pdf', { type: 'application/pdf' })] },
      });
      await waitFor(() => expect(isEnabled(screen.getByRole('button', { name: /^next$/i }))).toBe(true));
      fireEvent.click(await next());
      fireEvent.change(await screen.findByLabelText(/Firm invoice number/i), { target: { value: 'INV-9' } });
      fireEvent.click(screen.getByRole('button', { name: 'Submit invoice' }));

      expect(await screen.findByText('Invoice received', {}, SLOW)).toBeTruthy();
      expect(submitCalls()).toHaveLength(1);
      expect(submitCalls()[0].url).toBe(
        `https://contoso-bff.test/api/v1/external/matters/${MATTER_ID}/invoice-submissions`
      );
    },
    SLOW
  );

  it(
    'a project link chooses the project',
    async () => {
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, `/invoices/submit?invoiceRecord=${encodeURIComponent(`project:${PROJECT_ID}`)}`);
      expect(isChecked(await recordRadio(/Patent portfolio/))).toBe(true);
      expect(isChecked(screen.getByRole('radio', { name: /Acme v\. Roadrunner/ }))).toBe(false);
    },
    SLOW
  );

  it(
    'must-fire (#3576): a linked record whose /me entry lacks canSubmitInvoice true is neither preselected nor offered',
    async () => {
      script.me = meWith([FIRM_ALPHA], true, { [MATTER_ID]: false });
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, MATTER_LINK);

      expect(isChecked(await recordRadio(/Patent portfolio/))).toBe(false);
      expect(screen.queryByRole('radio', { name: /Acme v\. Roadrunner/ })).toBeNull();
      expect(isEnabled(await next())).toBe(false);
    },
    SLOW
  );

  it.each([
    ['an unknown kind', `invoice:${MATTER_ID}`],
    ['a kind in the wrong case', `Matter:${MATTER_ID}`],
    ['an id that is not a GUID', 'matter:not-a-guid'],
    ['an empty id', 'matter:'],
    ['no colon', `matter${MATTER_ID}`],
    ['no kind', `:${MATTER_ID}`],
    ['an id with trailing text', `matter:${MATTER_ID}x`],
  ])(
    'a malformed link (%s) is ignored: the wizard starts empty, exactly as without a link',
    async (_name, value) => {
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, `/invoices/submit?invoiceRecord=${encodeURIComponent(value)}`);
      await expectNothingChosen();
      // Nothing was read ahead of the wizard: its own single read of each list.
      expect(firmRecordReads()).toHaveLength(1);
      expect(projectReads()).toHaveLength(1);
    },
    SLOW
  );

  it(
    'a record the caller cannot submit for (not on the list) is not preselected, and nothing is invented for it',
    async () => {
      // The firm is linked to the project only: the matter in the link is not offered at all.
      script.firmRecords = firmId => linkedTo(firmId, [], [PROJECT_ID]);
      const { InvoiceSubmitPage } = await load();
      const view = renderPage(InvoiceSubmitPage, MATTER_LINK);
      await expectNothingChosen();
      expect(screen.queryByRole('radio', { name: /Acme v\. Roadrunner/ })).toBeNull();

      // A well-formed id the caller has never heard of: also nothing.
      view.unmount();
      const { InvoiceSubmitPage: Again } = await load();
      renderPage(
        Again,
        `/invoices/submit?invoiceRecord=${encodeURIComponent('matter:99999999-9999-4999-8999-999999999999')}`
      );
      await expectNothingChosen();
    },
    SLOW
  );

  it(
    'a failed record read ahead of the wizard is not kept: the wizard asks again and shows the failure, with nothing chosen',
    async () => {
      script.firmRecords = () => problem(403, undefined, 'ebilling.submission.use_internal_route');
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, MATTER_LINK);
      expect(await screen.findByText(/submitted from the internal workspace/i, {}, SLOW)).toBeTruthy();
      expect(screen.queryByRole('radio')).toBeNull();
      expect(firmRecordReads()).toHaveLength(2); // the page's read failed; the wizard's own read is live
    },
    SLOW
  );

  it(
    'submissionId wins: the resume screen shows, the wizard is not shown, and the record link reads nothing',
    async () => {
      script.status = [() => json(200, statusView({ status: 'Rejected', outcomeReasonCode: 'po_mismatch' }))];
      const { InvoiceSubmitPage } = await load();
      renderPage(
        InvoiceSubmitPage,
        `/invoices/submit?submissionId=${SUBMISSION_ID}&invoiceRecord=${encodeURIComponent(`matter:${MATTER_ID}`)}`
      );
      // iss052 fix round 1: the SPA says the invoice was rejected; the internal reason code is not shown to the firm.
      expect(await screen.findByText('The invoice was rejected.', {}, SLOW)).toBeTruthy();
      expect(screen.queryByText(/po_mismatch|Reason:/)).toBeNull();
      expect(screen.queryByRole('radio')).toBeNull();
      expect(firmRecordReads()).toHaveLength(0);
      expect(projectReads()).toHaveLength(0);
      expect(calls.some(c => c.url.includes('/dataverse/fetch'))).toBe(false);
    },
    SLOW
  );

  // The parser is the one place the link's shape is decided; the page tests above prove what the wizard then shows.
  describe('the link format', () => {
    it(
      'reads {kind}:{guid} for the three kinds, any case of GUID, and from a full address',
      async () => {
        const { parseInvoiceRecordParam } = await import('../src/pages/invoiceSubmitLink');
        for (const kind of ['matter', 'project', 'workassignment'] as const) {
          expect(parseInvoiceRecordParam(`${kind}:${MATTER_ID}`)).toEqual({ kind, recordId: MATTER_ID });
          expect(parseInvoiceRecordParam(`${kind}:${MATTER_ID.toUpperCase()}`)).toEqual({
            kind,
            recordId: MATTER_ID.toUpperCase(),
          });
          const path = `/invoices/submit?invoiceRecord=${kind}%3A${MATTER_ID}`;
          expect(parseInvoiceRecordParam(new URL(path, 'https://x.test').searchParams.get('invoiceRecord'))).toEqual({
            kind,
            recordId: MATTER_ID,
          });
        }
      },
      SLOW
    );

    it.each([
      ['absent', null],
      ['empty', ''],
      ['an unknown kind', `invoice:${MATTER_ID}`],
      ['a kind in the wrong case', `Matter:${MATTER_ID}`],
      ['a work assignment spelled with a space', `work assignment:${MATTER_ID}`],
      ['an id that is not a GUID', 'matter:not-a-guid'],
      ['an empty id', 'matter:'],
      ['no colon', `matter${MATTER_ID}`],
      ['no kind', `:${MATTER_ID}`],
      ['a space before the id', `matter: ${MATTER_ID}`],
      ['trailing text', `matter:${MATTER_ID}x`],
      ['a second record', `matter:${MATTER_ID}:project:${PROJECT_ID}`],
    ])(
      'rejects %s',
      async (_name, value) => {
        const { parseInvoiceRecordParam } = await import('../src/pages/invoiceSubmitLink');
        expect(parseInvoiceRecordParam(value)).toBeNull();
      },
      SLOW
    );
  });

  describe('a caller with several firms', () => {
    beforeEach(() => {
      script.me = meWith([FIRM_ALPHA, FIRM_BETA]);
    });

    it(
      'the firm step stays first and no firm is chosen by the link; the record is chosen once the chosen firm lists it',
      async () => {
        // Alpha is linked to the matter and the project; Beta to the project only.
        script.firmRecords = firmId =>
          firmId === FIRM_ALPHA.firmId
            ? linkedTo(firmId, [MATTER_ID], [PROJECT_ID])
            : linkedTo(firmId, [], [PROJECT_ID]);
        const { InvoiceSubmitPage } = await load();
        renderPage(InvoiceSubmitPage, MATTER_LINK);

        const alpha = await firmRadio('Alpha LLP');
        expect(screen.getByText('Choose the firm this invoice is from')).toBeTruthy();
        expect(isChecked(alpha)).toBe(false);
        expect(isChecked(screen.getByRole('radio', { name: 'Beta & Co' }))).toBe(false);
        expect(isEnabled(await next())).toBe(false);
        expect(screen.queryByRole('radio', { name: /Acme v\. Roadrunner/ })).toBeNull();

        fireEvent.click(alpha);
        fireEvent.click(await next());
        expect(isChecked(await recordRadio(/Acme v\. Roadrunner/))).toBe(true);
        expect(isEnabled(await next())).toBe(true);
        // Each firm's list was read once (the page's read handed to the wizard), none twice.
        expect(
          firmRecordReads()
            .map(c => new URL(c.url).searchParams.get('firmId'))
            .sort()
        ).toEqual([FIRM_ALPHA.firmId, FIRM_BETA.firmId].sort());
      },
      SLOW
    );

    it(
      'a firm whose list does not contain the record starts the Record step empty',
      async () => {
        script.firmRecords = firmId =>
          firmId === FIRM_ALPHA.firmId
            ? linkedTo(firmId, [MATTER_ID], [PROJECT_ID])
            : linkedTo(firmId, [], [PROJECT_ID]);
        const { InvoiceSubmitPage } = await load();
        renderPage(InvoiceSubmitPage, MATTER_LINK);

        fireEvent.click(await firmRadio('Beta & Co'));
        fireEvent.click(await next());
        await expectNothingChosen();
        expect(screen.queryByRole('radio', { name: /Acme v\. Roadrunner/ })).toBeNull();
      },
      SLOW
    );

    it(
      'the record is found when only the second firm lists it, and chosen only for that firm',
      async () => {
        script.firmRecords = firmId =>
          firmId === FIRM_BETA.firmId
            ? linkedTo(firmId, [MATTER_ID], [PROJECT_ID])
            : linkedTo(firmId, [], [PROJECT_ID]);
        const { InvoiceSubmitPage } = await load();
        renderPage(InvoiceSubmitPage, MATTER_LINK);

        fireEvent.click(await firmRadio('Beta & Co'));
        fireEvent.click(await next());
        expect(isChecked(await recordRadio(/Acme v\. Roadrunner/))).toBe(true);

        // Back to the firm step and the other firm: the choice does not follow to a list that lacks the record.
        fireEvent.click(screen.getByRole('button', { name: /^back$/i }));
        fireEvent.click(await firmRadio('Alpha LLP'));
        fireEvent.click(await next());
        await expectNothingChosen();
        expect(screen.queryByRole('radio', { name: /Acme v\. Roadrunner/ })).toBeNull();
      },
      SLOW
    );
  });
});

describe('InvoiceSubmitPage — resume (FR-18)', () => {
  it(
    'returning to the address with a submission id shows the stored result read from the server; no wizard, no upload',
    async () => {
      script.status = [() => json(200, statusView({ status: 'Rejected', outcomeReasonCode: 'po_mismatch' }))];
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, `/invoices/submit?submissionId=${SUBMISSION_ID}`);

      // iss052 fix round 1: the SPA says the invoice was rejected; the internal reason code is not shown to the firm.
      expect(await screen.findByText('The invoice was rejected.', {}, SLOW)).toBeTruthy();
      expect(screen.queryByText(/po_mismatch|Reason:/)).toBeNull();
      expect(screen.getByTestId('invoice-tracking-number').textContent).toBe('TRK-0001');
      expect(screen.queryByRole('radio')).toBeNull();
      expect(submitCalls()).toHaveLength(0);
      expect(calls.some(c => c.url.endsWith(`/api/v1/external/invoice-submissions/${SUBMISSION_ID}`))).toBe(true);
      expect(calls.some(c => c.url.includes('/projects'))).toBe(false);
    },
    SLOW
  );

  it(
    'a Rejected submission on the resume screen shows the same outcome report (task 134), and nothing of it when eBilling is off',
    async () => {
      script.status = [() => json(200, statusView({ status: 'Rejected', outcomeReasonCode: 'po_mismatch' }))];
      const { InvoiceSubmitPage } = await load();
      const first = renderPage(InvoiceSubmitPage, `/invoices/submit?submissionId=${SUBMISSION_ID}`);
      expect((await screen.findByTestId('invoice-outcome-report', {}, SLOW)).getAttribute('data-kind')).toBe(
        'SubmissionRejected'
      );
      expect(screen.queryByTestId('invoice-report-placeholder')).toBeNull();
      first.unmount();

      // The kill switch: the report is hidden entirely (no placeholder either: the host handed the slot).
      script.outcome = () => problem(503, undefined, 'ebilling.disabled');
      renderPage(InvoiceSubmitPage, `/invoices/submit?submissionId=${SUBMISSION_ID}`);
      // iss052 fix round 1: the SPA says the invoice was rejected; the internal reason code is not shown to the firm.
      expect(await screen.findByText('The invoice was rejected.', {}, SLOW)).toBeTruthy();
      expect(screen.queryByText(/po_mismatch|Reason:/)).toBeNull();
      await waitFor(() => expect(calls.filter(c => c.url.endsWith('/outcome')).length).toBeGreaterThanOrEqual(2));
      expect(screen.queryByTestId('invoice-outcome-report')).toBeNull();
      expect(screen.queryByTestId('submission-outcome-report')).toBeNull();
    },
    SLOW
  );

  it(
    'a submission that is still processing shows Processing',
    async () => {
      script.status = [() => json(200, statusView({ status: 'Received' }))];
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, `/invoices/submit?submissionId=${SUBMISSION_ID}`);
      expect((await screen.findAllByText('Processing', {}, SLOW)).length).toBeGreaterThan(0);
      expect(screen.getByText(/You can leave this page/)).toBeTruthy();
    },
    SLOW
  );

  it(
    'a submission that is not the caller’s (uniform 404) says so',
    async () => {
      script.status = [() => problem(404, undefined)];
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, `/invoices/submit?submissionId=${SUBMISSION_ID}`);
      expect(await screen.findByText(/not found, or you do not have access/i, {}, SLOW)).toBeTruthy();
    },
    SLOW
  );

  it(
    'a malformed submission id in the link is refused before any status read',
    async () => {
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, '/invoices/submit?submissionId=not-a-guid');
      expect(await screen.findByText(/submission id in the link is not valid/i, {}, SLOW)).toBeTruthy();
      expect(calls.some(c => c.url.includes('/invoice-submissions/'))).toBe(false);
    },
    SLOW
  );
});

describe('InvoiceSubmitPage — iss052 links to the invoice and its record', () => {
  const INVOICE_ID = '6c2c9a10-5b6d-4e7f-8a9b-0c1d2e3f4a5e';
  const acceptedWithLinks = (over: Record<string, unknown> = {}) =>
    statusView({
      status: 'Accepted',
      invoiceId: INVOICE_ID.toUpperCase(),
      coreRecord: { kind: 0, recordId: MATTER_ID },
      ...over,
    });

  it(
    'the wizard result: "Open invoice" opens the invoice and "Open matter" the matter, through the shell record opener',
    async () => {
      script.status = [() => json(200, acceptedWithLinks())];
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, '/invoices/submit');
      fireEvent.change(await toDetails(), { target: { value: 'INV-9' } });
      fireEvent.click(screen.getByRole('button', { name: 'Submit invoice' }));

      fireEvent.click(await screen.findByRole('button', { name: 'Open invoice' }, SLOW));
      expect(opener.openRecord).toHaveBeenLastCalledWith(
        { entityName: 'sprk_invoice', recordId: INVOICE_ID },
        expect.anything()
      );
      fireEvent.click(screen.getByRole('button', { name: 'Open matter' }));
      expect(opener.openRecord).toHaveBeenLastCalledWith(
        { entityName: 'sprk_matter', recordId: MATTER_ID },
        expect.anything()
      );
      expect(opener.openRecord).toHaveBeenCalledTimes(2);
      // The page stays (the record view opens over it); no id is shown as text.
      expect(screen.queryByText('left the page')).toBeNull();
      expect(screen.queryByText(new RegExp(INVOICE_ID, 'i'))).toBeNull();
    },
    SLOW
  );

  it(
    'the resume view: the same links for a stored Accepted submission on a project',
    async () => {
      script.status = [() => json(200, acceptedWithLinks({ coreRecord: { kind: 1, recordId: PROJECT_ID } }))];
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, `/invoices/submit?submissionId=${SUBMISSION_ID}`);

      fireEvent.click(await screen.findByRole('button', { name: 'Open project' }, SLOW));
      expect(opener.openRecord).toHaveBeenLastCalledWith(
        { entityName: 'sprk_project', recordId: PROJECT_ID },
        expect.anything()
      );
      fireEvent.click(screen.getByRole('button', { name: 'Open invoice' }));
      expect(opener.openRecord).toHaveBeenLastCalledWith(
        { entityName: 'sprk_invoice', recordId: INVOICE_ID },
        expect.anything()
      );
    },
    SLOW
  );

  it(
    'a Rejected submission: no "Open invoice" (even if an id came with it), "Open work assignment" still offered',
    async () => {
      script.status = [
        () =>
          json(
            200,
            acceptedWithLinks({
              status: 'Rejected',
              outcomeReasonCode: 'po_mismatch',
              coreRecord: { kind: 2, recordId: MATTER_ID },
            })
          ),
      ];
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, `/invoices/submit?submissionId=${SUBMISSION_ID}`);

      expect(await screen.findByRole('button', { name: 'Open work assignment' }, SLOW)).toBeTruthy();
      expect(screen.queryByRole('button', { name: 'Open invoice' })).toBeNull();
    },
    SLOW
  );

  it(
    'an Accepted submission with no invoice id (the server withheld it) and no record: no links at all',
    async () => {
      script.status = [() => json(200, statusView({ status: 'Accepted' }))];
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, `/invoices/submit?submissionId=${SUBMISSION_ID}`);

      expect(await screen.findByText(/The invoice was accepted/i, {}, SLOW)).toBeTruthy();
      expect(screen.queryByTestId('invoice-submission-links')).toBeNull();
      expect(opener.openRecord).not.toHaveBeenCalled();
    },
    SLOW
  );

  it.each([
    ['the resume view', `/invoices/submit?submissionId=${SUBMISSION_ID}`],
    ['the wizard result', '/invoices/submit'],
  ] as const)(
    'fix round 1: in %s a Rejected answer with an internal code (invoice.read.unreadable) shows no code text to the firm',
    async (_label, url) => {
      script.status = [
        () => json(200, statusView({ status: 'Rejected', outcomeReasonCode: 'invoice.read.unreadable' })),
      ];
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, url);
      if (url === '/invoices/submit') {
        fireEvent.change(await toDetails(), { target: { value: 'INV-9' } });
        fireEvent.click(screen.getByRole('button', { name: 'Submit invoice' }));
      }

      expect(await screen.findByText('The invoice was rejected.', {}, SLOW)).toBeTruthy();
      expect(document.body.textContent).not.toContain('invoice.read.unreadable');
      expect(document.body.textContent).not.toContain('Reason:');
    },
    SLOW
  );
});

describe('InvoiceSubmitPage — eBilling off (FR-45)', () => {
  it(
    '503 ebilling.disabled from the probe replaces the page with a not-available state; no record is read and nothing can be submitted',
    async () => {
      // eBilling off: /me carries no `firms`, so the probe falls back to the list read, which answers 503 ebilling.disabled.
      script.me = meWith(null);
      script.probe = () => problem(503, 'eBilling is not enabled in this environment.', 'ebilling.disabled');
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, '/invoices/submit');

      expect(await screen.findByTestId('invoice-submit-unavailable', {}, SLOW)).toBeTruthy();
      expect(screen.queryByRole('radio')).toBeNull();
      expect(screen.queryByRole('button', { name: /^next$/i })).toBeNull();
      expect(calls.map(c => new URL(c.url).pathname)).toEqual([
        '/api/v1/external/me',
        '/api/v1/external/invoice-submissions',
      ]);
    },
    SLOW
  );

  it(
    'a 503 that is an outage (another error code) does not read as disabled: the wizard is shown',
    async () => {
      script.me = meWith(null, true);
      script.probe = () => problem(503, 'Submissions could not be read.', 'ebilling.submission.record_unavailable');
      const { InvoiceSubmitPage } = await load();
      renderPage(InvoiceSubmitPage, '/invoices/submit');
      expect(await screen.findByRole('radio', { name: /Acme v\. Roadrunner/ }, SLOW)).toBeTruthy();
      expect(screen.queryByTestId('invoice-submit-unavailable')).toBeNull();
    },
    SLOW
  );
});

describe('Invoices widget — Submit invoice entry (FR-18, FR-45)', () => {
  type BodyProps = { title: string; onNavigate?: (path: string) => void };
  /** The router-owning host (App.tsx -> WorkspaceHomePage) hands the body `navigate`; `withNavigate: false` is a host without one. */
  function renderWidget(Body: React.ComponentType<BodyProps>, withNavigate = true) {
    const Host: React.FC = () => {
      const navigate = useNavigate();
      return React.createElement(Body, { title: 'Invoices', onNavigate: withNavigate ? navigate : undefined });
    };
    return render(
      React.createElement(
        MemoryRouter,
        { initialEntries: ['/'] },
        React.createElement(
          Routes,
          null,
          React.createElement(Route, { path: '/', element: React.createElement(Host) }),
          React.createElement(Route, {
            path: '/invoices/submit',
            element: React.createElement('div', null, 'submit page'),
          })
        )
      )
    );
  }

  it(
    'offers Submit invoice as a grid toolbar command when eBilling answers, and the command opens the submission page',
    async () => {
      const { InvoicesWidgetBody } = await load();
      renderWidget(InvoicesWidgetBody);
      const action = await screen.findByRole('button', { name: /submit invoice/i }, SLOW);
      // It is the grid's own command (handed through `hostCommands`), not a button beside the grid.
      expect(screen.getByTestId('invoices-grid').contains(action)).toBe(true);
      expect(action.getAttribute('data-command-id')).toBe('submit-invoice');
      expect(screen.getAllByRole('button', { name: /submit invoice/i })).toHaveLength(1);
      fireEvent.click(action);
      expect(await screen.findByText('submit page')).toBeTruthy();
    },
    SLOW
  );

  it(
    'reads only /me on mount: no list probe, no record read',
    async () => {
      const { InvoicesWidgetBody } = await load();
      renderWidget(InvoicesWidgetBody);
      await screen.findByRole('button', { name: /submit invoice/i }, SLOW);
      expect(calls.map(c => new URL(c.url).pathname)).toEqual(['/api/v1/external/me']);
    },
    SLOW
  );

  it.each([
    ['eBilling off or an older BFF (firms null)', meWith(null)],
    [
      'firms absent',
      () => json(200, { contactId: 'cccccccc-cccc-4ccc-8ccc-cccccccccccc', email: 'a@b.example', projects: [] }),
    ],
    ['no firm (empty: a systemuser, a deactivated contact)', meWith([])],
    ['a /me that fails', () => problem(500, 'boom')],
  ])(
    'hands the grid no command for %s (the grid stays)',
    async (_name, me) => {
      script.me = me;
      const { InvoicesWidgetBody } = await load();
      renderWidget(InvoicesWidgetBody);
      await waitFor(() => expect(calls.length).toBeGreaterThan(0));
      await new Promise(r => setTimeout(r, 100));
      expect(screen.queryByRole('button', { name: /submit invoice/i })).toBeNull();
      expect(screen.getByTestId('invoices-grid')).toBeTruthy();
      expect(calls.some(c => new URL(c.url).pathname === '/api/v1/external/invoice-submissions')).toBe(false);
    },
    SLOW
  );

  it.each([
    ['false (the submit route would refuse: e.g. a workforce role without SubmitInvoiceTo)', false],
    ['null (a read the BFF could not complete)', null],
    ['absent', 'absent'],
  ] as const)(
    'must-fire (#3576): hands the grid no command when every /me entry says canSubmitInvoice %s, even with firms listed',
    async (_name, flag) => {
      // One-variable twin of the first test: /me still lists a firm; only the server's flag differs.
      script.me = meWith([FIRM_ALPHA], flag);
      const { InvoicesWidgetBody } = await load();
      renderWidget(InvoicesWidgetBody);
      await waitFor(() => expect(calls.length).toBeGreaterThan(0));
      await new Promise(r => setTimeout(r, 100));
      expect(screen.queryByRole('button', { name: /submit invoice/i })).toBeNull();
      expect(screen.getByTestId('invoices-grid')).toBeTruthy();
    },
    SLOW
  );

  it.each([
    ['null (eBilling off, or the firm names could not be read)', null],
    ['empty', []],
    ['not a list (a malformed /me)', 'firm-a'],
  ] as const)(
    'must-fire (K2): hands the grid no command when canSubmitInvoice is true but firms is %s (every submit path reads a firm first)',
    async (_name, firms) => {
      script.me = meWith(firms, true);
      const { InvoicesWidgetBody } = await load();
      renderWidget(InvoicesWidgetBody);
      await waitFor(() => expect(calls.length).toBeGreaterThan(0));
      await new Promise(r => setTimeout(r, 100));
      expect(screen.queryByRole('button', { name: /submit invoice/i })).toBeNull();
      expect(screen.getByTestId('invoices-grid')).toBeTruthy();
    },
    SLOW
  );

  it(
    'must-fire (F1): a malformed /me whose projects is not a list hides the command and does not crash',
    async () => {
      script.me = () => json(200, { contactId: 'c', email: 'a@b.example', projects: null, firms: [FIRM_ALPHA] });
      const { InvoicesWidgetBody } = await load();
      renderWidget(InvoicesWidgetBody);
      await waitFor(() => expect(calls.length).toBeGreaterThan(0));
      await new Promise(r => setTimeout(r, 100));
      expect(screen.queryByRole('button', { name: /submit invoice/i })).toBeNull();
      expect(screen.getByTestId('invoices-grid')).toBeTruthy();
    },
    SLOW
  );

  it(
    'must-not-fire (#3159, capability restored): a workforce-plane contact whose /me entry says canSubmitInvoice true gets the command',
    async () => {
      // The default /me lists a firm and flags its project entry; the plane is not consulted.
      const { InvoicesWidgetBody } = await load('workforce');
      renderWidget(InvoicesWidgetBody);
      const action = await screen.findByRole('button', { name: /submit invoice/i }, SLOW);
      expect(screen.getByTestId('invoices-grid').contains(action)).toBe(true);
    },
    SLOW
  );

  it(
    'without a navigate handed by the host (no router) it renders the grid alone and reads nothing',
    async () => {
      const { InvoicesWidgetBody } = await load();
      renderWidget(InvoicesWidgetBody, false);
      await new Promise(r => setTimeout(r, 100));
      expect(screen.queryByRole('button', { name: /submit invoice/i })).toBeNull();
      expect(screen.getByTestId('invoices-grid')).toBeTruthy();
      expect(calls).toHaveLength(0);
    },
    SLOW
  );

  it(
    'renders with no router at all (the body imports no router API)',
    async () => {
      const { InvoicesWidgetBody } = await load();
      render(React.createElement(InvoicesWidgetBody, { title: 'Invoices' }));
      expect(screen.getByTestId('invoices-grid')).toBeTruthy();
    },
    SLOW
  );
});

describe('InvoiceSubmission files — ADR-021', () => {
  it('use theme tokens only: no hex or rgb colour literal in the new UI files', () => {
    const files = [
      '../src/pages/InvoiceSubmitPage.tsx',
      '../src/widgets/InvoicesWidget.tsx',
      '../../shared/Spaarke.UI.Components/src/components/InvoiceSubmission/InvoiceSubmissionWizard.tsx',
      '../../shared/Spaarke.UI.Components/src/components/InvoiceSubmission/InvoiceSubmissionOutcome.tsx',
    ];
    for (const rel of files) {
      const text = fs.readFileSync(path.resolve(__dirname, rel), 'utf8');
      expect(text, rel).not.toMatch(/#[0-9a-fA-F]{3,8}\b/);
      expect(text, rel).not.toMatch(/\brgba?\(|\bhsla?\(/);
    }
  });
});
