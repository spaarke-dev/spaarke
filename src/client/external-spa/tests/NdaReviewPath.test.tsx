/**
 * spaarke-intake-pipeline-r1 task 021c-6 - the NDA Assessment wizard's review path: "Documents" and "Choose what Legal reviews".
 *
 * Real: the wizard, the shared `WizardShell`, `FileUploadZone`, `DocumentSubjectPicker` and the intake client (paths, bodies,
 * ProblemDetails parsing). Substituted: the network seam (`bffApiCall`), answering the create, upload, classify and submit routes
 * of notes/021c-design.md section 8, and the record opener.
 */
import * as React from 'react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

const { bffApiCall, openRecord } = vi.hoisted(() => ({ bffApiCall: vi.fn(), openRecord: vi.fn() }));

vi.mock('../src/auth/bff-client', async () => {
  const actual = await vi.importActual<typeof import('../src/auth/bff-client')>('../src/auth/bff-client');
  return { ...actual, bffApiCall, bffApiBlob: vi.fn() };
});
vi.mock('../src/components/detail/RecordOpener', () => ({ useOpenRecord: () => openRecord }));

import { ApiError } from '../src/types';
import { NdaAssessmentWizard } from '../src/intake/NdaAssessmentWizard';
import {
  classifyDocument,
  isIntakeDoorOff,
  reviewErrorMessage,
  submitForReview,
  storedReasonLength,
  uploadRequestDocument,
  type DocumentClassification,
} from '../src/api/intake-client';

// ---------------------------------------------------------------------------
// Fixtures
// ---------------------------------------------------------------------------

const REQUEST_ID = '00000000-0000-4000-8000-0000000c0001';
const CREATE_PATH = '/api/v1/external/servicerequests';
const BASE = `${CREATE_PATH}/${REQUEST_ID}`;
const SUBMIT_PATH = `${BASE}/submit`;
const RUN_ID = '00000000-0000-4000-8000-0000000b0001';

const docId = (n: number): string => `00000000-0000-4000-8000-00000000d${String(n).padStart(3, '0')}`;

const NDA_CLASS: Omit<DocumentClassification, 'documentId'> = {
  status: 'classified',
  typeKey: 'nda',
  typeLabel: 'Non-Disclosure Agreement',
  confidence: 0.94,
  matchesRequestType: true,
  suggested: true,
  source: 'classifier',
  reviewable: true,
};
const MSA_CLASS: Omit<DocumentClassification, 'documentId'> = {
  status: 'classified',
  typeKey: 'msa',
  typeLabel: 'Master Services Agreement',
  confidence: 0.88,
  matchesRequestType: false,
  suggested: false,
  source: 'classifier',
  reviewable: true,
};
/** Task 021 review: an NDA the review cannot read (not a .docx): recognised, but never suggested and not reviewable. */
const NDA_PDF_CLASS: Omit<DocumentClassification, 'documentId'> = {
  ...NDA_CLASS,
  suggested: false,
  reviewable: false,
};

const problem = (status: number, extra: Record<string, unknown> = {}): string =>
  JSON.stringify({ status, title: 'refused', ...extra });

interface Server {
  /** Classification by uploaded file name; a name with no entry classifies as "unavailable". */
  classes: Record<string, Omit<DocumentClassification, 'documentId'>>;
  uploads: string[];
  classified: string[];
  created: number;
  submitted: any[];
  /** Hold every classify call until released, to measure concurrency. */
  gate?: { inFlight: number; max: number; waiters: Array<() => void> };
  failUploadOnce?: Set<string>;
  failCreateOnce?: boolean;
  submitError?: () => unknown;
}

let server: Server;
const nameOfDoc = new Map<string, string>();

function installServer(over: Partial<Server> = {}): void {
  server = { classes: {}, uploads: [], classified: [], created: 0, submitted: [], ...over };
  nameOfDoc.clear();
  bffApiCall.mockImplementation(async (path: string, init?: RequestInit) => {
    if (path === CREATE_PATH) {
      if (server.failCreateOnce) {
        server.failCreateOnce = false;
        throw new ApiError(503, problem(503, { errorCode: 'EXT_INTAKE_DATAVERSE_UNAVAILABLE' }));
      }
      server.created += 1;
      return { sprk_servicerequestid: REQUEST_ID };
    }
    if (path === `${BASE}/documents`) {
      const file = (init!.body as FormData).get('file') as File;
      if (server.failUploadOnce?.delete(file.name)) {
        throw new ApiError(
          409,
          problem(409, { detail: `A file named '${file.name}' already exists in this request.` })
        );
      }
      server.uploads.push(file.name);
      const id = docId(server.uploads.length);
      nameOfDoc.set(id, file.name);
      return { sprk_documentid: id };
    }
    const m = path.match(/\/documents\/([^/]+)\/classification$/);
    if (m) {
      server.classified.push(m[1]);
      if (server.gate) {
        const g = server.gate;
        g.inFlight += 1;
        g.max = Math.max(g.max, g.inFlight);
        await new Promise<void>(resolve => g.waiters.push(resolve));
        g.inFlight -= 1;
      }
      const cls = server.classes[nameOfDoc.get(m[1])!];
      return cls
        ? { documentId: m[1], ...cls }
        : {
            documentId: m[1],
            status: 'unavailable',
            typeKey: null,
            typeLabel: null,
            confidence: null,
            matchesRequestType: false,
            suggested: false,
            source: 'classifier',
            reviewable: true,
          };
    }
    if (path === SUBMIT_PATH) {
      server.submitted.push(JSON.parse((init as RequestInit).body as string));
      if (server.submitError) throw server.submitError();
      return { runId: RUN_ID };
    }
    throw new Error(`unexpected call ${path}`);
  });
}

const renderWizard = (onClose = vi.fn()) =>
  render(
    <FluentProvider theme={webLightTheme}>
      <NdaAssessmentWizard open onClose={onClose} onOpenServiceRequests={vi.fn()} />
    </FluentProvider>
  );

const change = (label: RegExp | string, value: string): void => {
  fireEvent.change(screen.getByLabelText(label), { target: { value } });
};
const radio = (name: string): void => {
  fireEvent.click(screen.getByRole('radio', { name }));
};
const clickButton = (name: string): void => {
  fireEvent.click(screen.getByRole('button', { name }));
};
const nextButton = (): HTMLButtonElement => screen.getByRole('button', { name: 'Next' }) as HTMLButtonElement;

/** The review path up to the "Documents" step. */
function fillReviewToDocuments(): void {
  radio('Review the other party’s NDA (they sent their own draft)');
  change(/Who is the other party/, 'Contoso Ltd');
  change(/What is your relationship with them/, 'vendor');
  clickButton('Next');
  change(/What is the NDA for/, 'Evaluate their analytics platform for the Q3 pilot');
  radio('Both sides');
  clickButton('Next'); // -> timing
  clickButton('Next'); // -> documents
}

const addFiles = (...names: string[]): void => {
  const input = document.querySelector('input[type="file"]') as HTMLInputElement;
  const files = names.map(
    n =>
      new File(['docx bytes'], n, { type: 'application/vnd.openxmlformats-officedocument.wordprocessingml.document' })
  );
  fireEvent.change(input, { target: { files } });
};

const box = (name: string): HTMLInputElement =>
  screen.getByRole('checkbox', { name: `Choose ${name}` }) as HTMLInputElement;

const callsTo = (pred: (path: string) => boolean) => bffApiCall.mock.calls.filter(c => pred(c[0] as string));

beforeEach(() => {
  cleanup();
  bffApiCall.mockReset();
  openRecord.mockReset();
  installServer();
});

// ---------------------------------------------------------------------------
// Steps
// ---------------------------------------------------------------------------

describe('NDA review path: steps', () => {
  it('adds "Documents" and "Choose what Legal reviews" when Review is chosen, and drops them for Issue', () => {
    renderWizard();
    expect(screen.queryByText('Documents')).toBeNull();
    radio('Review the other party’s NDA (they sent their own draft)');
    expect(screen.getByText('Documents')).toBeTruthy();
    expect(screen.getByText('Choose what Legal reviews')).toBeTruthy();
    radio('Issue our standard NDA');
    expect(screen.queryByText('Documents')).toBeNull();
    expect(screen.queryByText('Choose what Legal reviews')).toBeNull();
    radio('Review the other party’s NDA (they sent their own draft)');
    expect(screen.getByText('Choose what Legal reviews')).toBeTruthy();
  });

  it('nothing is created or uploaded before the "Choose what Legal reviews" step opens', () => {
    renderWizard();
    fillReviewToDocuments();
    addFiles('nda.docx');
    expect(screen.getByText('nda.docx')).toBeTruthy();
    expect(bffApiCall).not.toHaveBeenCalled();
  });

  it('Documents needs at least one file before Next', () => {
    renderWizard();
    fillReviewToDocuments();
    expect(nextButton().disabled).toBe(true);
    addFiles('nda.docx');
    expect(nextButton().disabled).toBe(false);
  });
});

// ---------------------------------------------------------------------------
// Create, upload, classify, pick, submit
// ---------------------------------------------------------------------------

describe('NDA review path: create, upload, classify, submit', () => {
  it('creates the request once, uploads each file once, classifies each, pre-ticks the NDA and submits the ticked ids', async () => {
    installServer({ classes: { 'nda.docx': NDA_CLASS, 'msa.docx': MSA_CLASS } });
    renderWizard();
    fillReviewToDocuments();
    addFiles('nda.docx', 'msa.docx');
    clickButton('Next');

    await waitFor(() => expect(box('nda.docx').checked).toBe(true));
    await screen.findByText('Master Services Agreement');
    expect(box('msa.docx').checked).toBe(false);

    // the request: review envelope, created exactly once
    expect(server.created).toBe(1);
    const create = callsTo(p => p === CREATE_PATH)[0];
    expect(JSON.parse((create[1] as RequestInit).body as string)).toMatchObject({
      requestType: 100000000,
      title: 'NDA – Contoso Ltd',
      answers: { ndaAction: 'review', counterpartyName: 'Contoso Ltd' },
    });
    // each file uploaded once, to the existing document route, then classified once
    expect(server.uploads).toEqual(['nda.docx', 'msa.docx']);
    expect(server.classified).toEqual([docId(1), docId(2)]);

    fireEvent.click(screen.getByRole('button', { name: 'Submit request' }));
    await screen.findByText('NDA request sent to Legal');
    expect(server.submitted).toEqual([{ subjectDocumentIds: [docId(1)] }]);
    expect(screen.queryByText(/under Documents/)).toBeNull();
    expect(screen.getByText(/Legal has the document you chose and will review it/)).toBeTruthy();

    fireEvent.click(screen.getByRole('button', { name: 'Open request' }));
    expect(openRecord).toHaveBeenCalledWith({ entityName: 'sprk_servicerequest', recordId: REQUEST_ID });
  });

  it('Submit waits until every row has settled, and needs at least one tick', async () => {
    const gate = { inFlight: 0, max: 0, waiters: [] as Array<() => void> };
    installServer({ classes: { 'nda.docx': NDA_CLASS }, gate });
    renderWizard();
    fillReviewToDocuments();
    addFiles('nda.docx');
    clickButton('Next');

    await waitFor(() => expect(gate.inFlight).toBe(1));
    expect(screen.getByText('Checking…')).toBeTruthy();
    expect((screen.getByRole('button', { name: 'Submit request' }) as HTMLButtonElement).disabled).toBe(true);

    gate.waiters.splice(0).forEach(r => r());
    await waitFor(() => expect(box('nda.docx').checked).toBe(true));
    expect((screen.getByRole('button', { name: 'Submit request' }) as HTMLButtonElement).disabled).toBe(false);

    fireEvent.click(box('nda.docx')); // untick: no subject
    expect((screen.getByRole('button', { name: 'Submit request' }) as HTMLButtonElement).disabled).toBe(true);
  });

  it('classifies at most 3 files at a time', async () => {
    const gate = { inFlight: 0, max: 0, waiters: [] as Array<() => void> };
    const names = ['a.docx', 'b.docx', 'c.docx', 'd.docx', 'e.docx'];
    installServer({ classes: Object.fromEntries(names.map(n => [n, MSA_CLASS])), gate });
    renderWizard();
    fillReviewToDocuments();
    addFiles(...names);
    clickButton('Next');

    await waitFor(() => expect(gate.inFlight).toBe(3));
    // let one finish: the 4th starts, never more than 3 at once
    gate.waiters.shift()!();
    await waitFor(() => expect(server.classified.length).toBe(4));
    while (server.classified.length < 5 || gate.waiters.length > 0) {
      gate.waiters.splice(0).forEach(r => r());
      await new Promise(r => setTimeout(r, 10));
    }
    await waitFor(() => expect(screen.queryByText('Checking…')).toBeNull());
    expect(gate.max).toBe(3);
    expect(server.classified).toHaveLength(5);
  });

  it('keeps the request across Back: no second request, no second upload, no second classification', async () => {
    installServer({ classes: { 'nda.docx': NDA_CLASS } });
    renderWizard();
    fillReviewToDocuments();
    addFiles('nda.docx');
    clickButton('Next');
    await waitFor(() => expect(box('nda.docx').checked).toBe(true));

    clickButton('Back');
    expect(screen.getByText('Already added to your request:')).toBeTruthy();
    clickButton('Next');
    await waitFor(() => expect(box('nda.docx').checked).toBe(true));

    expect(server.created).toBe(1);
    expect(server.uploads).toEqual(['nda.docx']);
    expect(server.classified).toHaveLength(1);
  });

  it('a file added after the first visit is uploaded on the next visit, and only that file', async () => {
    installServer({ classes: { 'nda.docx': NDA_CLASS, 'annex.docx': MSA_CLASS } });
    renderWizard();
    fillReviewToDocuments();
    addFiles('nda.docx');
    clickButton('Next');
    await waitFor(() => expect(box('nda.docx').checked).toBe(true));
    clickButton('Back');
    addFiles('annex.docx');
    clickButton('Next');
    await screen.findByText('Master Services Agreement');
    expect(server.created).toBe(1);
    expect(server.uploads).toEqual(['nda.docx', 'annex.docx']);
    expect(server.classified).toHaveLength(2);
  });

  it('a ticked file that is not an NDA shows the warning and the reason box, and the reason is sent', async () => {
    installServer({ classes: { 'nda.docx': NDA_CLASS, 'msa.docx': MSA_CLASS } });
    renderWizard();
    fillReviewToDocuments();
    addFiles('nda.docx', 'msa.docx');
    clickButton('Next');
    await screen.findByText('Master Services Agreement');

    fireEvent.click(box('msa.docx'));
    expect(screen.getByText('Not recognised as a non-disclosure agreement — it will still be reviewed')).toBeTruthy();
    change(/Why is this a non-disclosure agreement/, 'The NDA terms are in section 9.');

    fireEvent.click(screen.getByRole('button', { name: 'Submit request' }));
    await screen.findByText('NDA request sent to Legal');
    expect(server.submitted).toEqual([
      {
        subjectDocumentIds: [docId(1), docId(2)],
        assertions: [{ documentId: docId(2), reason: 'The NDA terms are in section 9.' }],
      },
    ]);
  });

  it('an empty reason is not sent', async () => {
    installServer({ classes: { 'msa.docx': MSA_CLASS } });
    renderWizard();
    fillReviewToDocuments();
    addFiles('msa.docx');
    clickButton('Next');
    await screen.findByText('Master Services Agreement');
    fireEvent.click(box('msa.docx'));
    fireEvent.click(screen.getByRole('button', { name: 'Submit request' }));
    await screen.findByText('NDA request sent to Legal');
    expect(server.submitted).toEqual([{ subjectDocumentIds: [docId(1)] }]);
  });

  it('blocks a 4th tick with a message', async () => {
    const names = ['a.docx', 'b.docx', 'c.docx', 'd.docx'];
    installServer({ classes: Object.fromEntries(names.map(n => [n, NDA_CLASS])) });
    renderWizard();
    fillReviewToDocuments();
    addFiles(...names);
    clickButton('Next');
    // all four are suggested, but only 3 are pre-ticked
    await waitFor(() => expect(screen.queryByText('Checking…')).toBeNull());
    expect(names.filter(n => box(n).checked)).toHaveLength(3);
    const unticked = names.find(n => !box(n).checked)!;
    fireEvent.click(box(unticked));
    expect(screen.getByRole('status').textContent).toContain('You can choose up to 3 documents');
    expect(box(unticked).checked).toBe(false);
  });

  it('a file the review cannot read is not ticked, cannot be ticked, says why, and is not submitted', async () => {
    installServer({ classes: { 'nda.docx': NDA_CLASS, 'nda.pdf': NDA_PDF_CLASS } });
    renderWizard();
    fillReviewToDocuments();
    addFiles('nda.docx', 'nda.pdf');
    clickButton('Next');
    await waitFor(() => expect(box('nda.docx').checked).toBe(true));
    await screen.findByText('Only Word (.docx) files can be reviewed');
    expect(box('nda.pdf').checked).toBe(false);
    expect(box('nda.pdf').disabled).toBe(true);
    fireEvent.click(box('nda.pdf'));
    expect(box('nda.pdf').checked).toBe(false);

    fireEvent.click(screen.getByRole('button', { name: 'Submit request' }));
    await screen.findByText('NDA request sent to Legal');
    expect(server.submitted).toEqual([{ subjectDocumentIds: [docId(1)] }]);
  });

  it('a file that cannot be classified says so and can still be ticked and submitted', async () => {
    installServer({ classes: {} });
    renderWizard();
    fillReviewToDocuments();
    addFiles('scan.docx');
    clickButton('Next');
    await screen.findByText('Couldn’t classify');
    expect(box('scan.docx').checked).toBe(false);
    fireEvent.click(box('scan.docx'));
    fireEvent.click(screen.getByRole('button', { name: 'Submit request' }));
    await screen.findByText('NDA request sent to Legal');
    expect(server.submitted[0].subjectDocumentIds).toEqual([docId(1)]);
  });
});

// ---------------------------------------------------------------------------
// Failures
// ---------------------------------------------------------------------------

describe('NDA review path: failures', () => {
  it('a 409 EXT_INTAKE_DOOR_OFF on submit shows the success screen', async () => {
    installServer({
      classes: { 'nda.docx': NDA_CLASS },
      submitError: () => new ApiError(409, problem(409, { errorCode: 'EXT_INTAKE_DOOR_OFF' })),
    });
    renderWizard();
    fillReviewToDocuments();
    addFiles('nda.docx');
    clickButton('Next');
    await waitFor(() => expect(box('nda.docx').checked).toBe(true));
    fireEvent.click(screen.getByRole('button', { name: 'Submit request' }));
    await screen.findByText('NDA request sent to Legal');
    expect(screen.getByText(/attached to the request, and Legal will pick it up/)).toBeTruthy();
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('another submit refusal keeps the wizard open with the server message, and a retry can succeed', async () => {
    installServer({
      classes: { 'nda.docx': NDA_CLASS },
      submitError: () =>
        new ApiError(
          400,
          problem(400, {
            errorCode: 'EXT_INTAKE_SUBJECTS_INVALID',
            detail: 'One of the documents is not on this request.',
          })
        ),
    });
    renderWizard();
    fillReviewToDocuments();
    addFiles('nda.docx');
    clickButton('Next');
    await waitFor(() => expect(box('nda.docx').checked).toBe(true));
    fireEvent.click(screen.getByRole('button', { name: 'Submit request' }));
    expect((await screen.findByRole('alert')).textContent).toContain('One of the documents is not on this request.');
    expect(screen.queryByText('NDA request sent to Legal')).toBeNull();
    expect(box('nda.docx').checked).toBe(true);

    server.submitError = undefined;
    fireEvent.click(screen.getByRole('button', { name: 'Submit request' }));
    await screen.findByText('NDA request sent to Legal');
    expect(server.created).toBe(1);
  });

  it('a failed request creation shows the message and "Try again" creates it once', async () => {
    installServer({ classes: { 'nda.docx': NDA_CLASS }, failCreateOnce: true });
    renderWizard();
    fillReviewToDocuments();
    addFiles('nda.docx');
    clickButton('Next');
    await screen.findByText(/Nothing was submitted/);
    expect(server.uploads).toEqual([]);

    clickButton('Try again');
    await waitFor(() => expect(box('nda.docx').checked).toBe(true));
    expect(server.created).toBe(1);
    expect(server.uploads).toEqual(['nda.docx']);
  });

  it('a failed upload shows "Not added" with the reason; Retry uploads only that file', async () => {
    installServer({
      classes: { 'a.docx': NDA_CLASS, 'b.docx': NDA_CLASS },
      failUploadOnce: new Set(['b.docx']),
    });
    renderWizard();
    fillReviewToDocuments();
    addFiles('a.docx', 'b.docx');
    clickButton('Next');
    await screen.findByText(/A file named 'b.docx' already exists/);
    expect(screen.getByText('Not added')).toBeTruthy();
    expect(box('b.docx').disabled).toBe(true);
    await waitFor(() => expect(box('a.docx').checked).toBe(true));

    clickButton('Retry');
    await waitFor(() => expect(box('b.docx').checked).toBe(true));
    expect(server.uploads).toEqual(['a.docx', 'b.docx']);
    expect(server.created).toBe(1);
  });

  it('warns when the answers were edited after the request was created', async () => {
    installServer({ classes: { 'nda.docx': NDA_CLASS } });
    renderWizard();
    fillReviewToDocuments();
    addFiles('nda.docx');
    clickButton('Next');
    await waitFor(() => expect(box('nda.docx').checked).toBe(true));
    expect(screen.queryByText(/You changed your answers/)).toBeNull();

    clickButton('Back'); // documents
    clickButton('Back'); // timing
    clickButton('Back'); // terms
    change(/What is the NDA for/, 'A different purpose');
    clickButton('Next');
    clickButton('Next');
    clickButton('Next');
    await screen.findByText(/You changed your answers/);
    expect(server.created).toBe(1);
  });
});

// ---------------------------------------------------------------------------
// intake-client
// ---------------------------------------------------------------------------

describe('intake-client: review path calls', () => {
  beforeEach(() => {
    bffApiCall.mockReset();
    bffApiCall.mockResolvedValue({});
  });

  it('uploadRequestDocument posts multipart to the request document route and returns the new id', async () => {
    bffApiCall.mockResolvedValue({ sprk_documentid: docId(7) });
    const file = new File(['x'], 'nda.docx');
    await expect(uploadRequestDocument(REQUEST_ID, file)).resolves.toEqual({ sprk_documentid: docId(7) });
    const [path, init] = bffApiCall.mock.calls[0];
    expect(path).toBe(`${BASE}/documents`);
    expect((init as RequestInit).method).toBe('POST');
    expect(((init as RequestInit).body as FormData).get('file')).toBe(file);
    expect((init as RequestInit).headers).toEqual({});
  });

  it('classifyDocument posts to the per-document classification route', async () => {
    await classifyDocument(REQUEST_ID, docId(1));
    expect(bffApiCall.mock.calls[0][0]).toBe(`${BASE}/documents/${docId(1)}/classification`);
    expect((bffApiCall.mock.calls[0][1] as RequestInit).method).toBe('POST');
  });

  it('refuses an id that is not a GUID before any request (no path injection)', async () => {
    await expect(classifyDocument(REQUEST_ID, '../x')).rejects.toThrow('Invalid document id');
    await expect(uploadRequestDocument('1/../2', new File([], 'a.docx'))).rejects.toThrow('Invalid request id');
    expect(bffApiCall).not.toHaveBeenCalled();
  });

  it('submitForReview posts the ids and only non-empty reasons of ticked documents', async () => {
    await submitForReview(REQUEST_ID, {
      subjectDocumentIds: [docId(1), docId(2)],
      assertions: [
        { documentId: docId(1), reason: '   ' },
        { documentId: docId(2), reason: '  because  ' },
        { documentId: docId(9), reason: 'not ticked' },
      ],
    });
    const [path, init] = bffApiCall.mock.calls[0];
    expect(path).toBe(SUBMIT_PATH);
    expect(JSON.parse((init as RequestInit).body as string)).toEqual({
      subjectDocumentIds: [docId(1), docId(2)],
      assertions: [{ documentId: docId(2), reason: 'because' }],
    });
  });

  it('submitForReview counts a note as the server stores it: 150 apostrophes go whole, 75 quotes are the most', async () => {
    const whole = "don't ".repeat(25).trim().padEnd(150, "'");
    expect(storedReasonLength(whole)).toBe(150);
    await submitForReview(REQUEST_ID, {
      subjectDocumentIds: [docId(1)],
      assertions: [{ documentId: docId(1), reason: whole }],
    });
    const [, init] = bffApiCall.mock.calls[0];
    expect(JSON.parse((init as RequestInit).body as string).assertions[0].reason).toBe(whole);

    bffApiCall.mockClear();
    const quotes = '"'.repeat(76);
    expect(storedReasonLength(quotes)).toBe(152);
    // An emoji counts 12, as the server stores it (two six-character escapes).
    expect(storedReasonLength('ok \u{1F600}')).toBe(3 + 12);
    await expect(
      submitForReview(REQUEST_ID, {
        subjectDocumentIds: [docId(1)],
        assertions: [{ documentId: docId(1), reason: quotes }],
      })
    ).rejects.toThrow(/150 characters/);
    expect(bffApiCall).not.toHaveBeenCalled();
  });

  it.each([
    ['none', []],
    ['four', [docId(1), docId(2), docId(3), docId(4)]],
    ['duplicates', [docId(1), docId(1)]],
  ])('submitForReview refuses %s locally', async (_n, ids) => {
    await expect(submitForReview(REQUEST_ID, { subjectDocumentIds: ids })).rejects.toThrow(/between 1 and 3/);
    expect(bffApiCall).not.toHaveBeenCalled();
  });

  it('isIntakeDoorOff reads errorCode or reasonCode of a 409 only', () => {
    expect(isIntakeDoorOff(new ApiError(409, problem(409, { errorCode: 'EXT_INTAKE_DOOR_OFF' })))).toBe(true);
    expect(isIntakeDoorOff(new ApiError(409, problem(409, { reasonCode: 'EXT_INTAKE_DOOR_OFF' })))).toBe(true);
    expect(isIntakeDoorOff(new ApiError(409, problem(409, { errorCode: 'EXT_INTAKE_ALREADY_SUBMITTED' })))).toBe(false);
    expect(isIntakeDoorOff(new ApiError(500, problem(500, { errorCode: 'EXT_INTAKE_DOOR_OFF' })))).toBe(false);
    expect(isIntakeDoorOff(new Error('x'))).toBe(false);
  });

  it('reviewErrorMessage maps ProblemDetails to user-facing text', () => {
    expect(reviewErrorMessage(new ApiError(400, problem(400, { errorCode: 'EXT_INTAKE_SUBJECTS_INVALID' })))).toMatch(
      /between 1 and 3/
    );
    expect(reviewErrorMessage(new ApiError(409, problem(409, { errorCode: 'EXT_INTAKE_ALREADY_SUBMITTED' })))).toMatch(
      /already sent to Legal/
    );
    expect(reviewErrorMessage(new ApiError(409, problem(409, { detail: 'A file named x exists.' })))).toBe(
      'A file named x exists.'
    );
    expect(reviewErrorMessage(new ApiError(413, problem(413)))).toMatch(/too large/);
    expect(reviewErrorMessage(new ApiError(429, problem(429)))).toMatch(/too quickly/);
    expect(reviewErrorMessage(new TypeError('Failed to fetch'))).toMatch(/could not be submitted/);
  });
});
