/**
 * InvoiceSubmissionWizard — `recordFirms` (ebilling-r1 DEF-072, owner option b; uac-r2 APPROVED 2026-11-28 with four conditions).
 *
 * A record with no firm is said before the upload, and the user can add a law firm there. The wizard, WizardShell, the file zone and the
 * add panel run for real; only the host's callbacks are fakes. Must-fire and must-not-fire cases from the design (section 5) plus
 * uac-r2's two: the "stays even if you don't finish" sentence shows before the add, and a pending access pass shows Retry and still
 * continues.
 */
import * as React from 'react';
import { act, fireEvent, screen, waitFor } from '@testing-library/react';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import {
  InvoiceSubmissionWizard,
  NO_FIRM_ON_RECORD_MESSAGE,
  RECORD_FIRM_ACCESS_PENDING_MESSAGE,
} from '../InvoiceSubmissionWizard';
import type { InvoiceSubmissionWizardProps } from '../InvoiceSubmissionWizard';
import { RECORD_FIRM_SEARCH_DEBOUNCE_MS, describeRecordFirmAddAccess } from '../RecordFirmAddPanel';
import type { InvoiceCoreRecordOption, InvoiceRecordFirmAddOutcome, InvoiceRecordFirms } from '../types';

const MATTER: InvoiceCoreRecordOption = {
  kind: 'matter',
  recordId: '11111111-1111-4111-8111-111111111111',
  name: 'Acme v. Roadrunner',
  number: 'M-1001',
};
const PROJECT: InvoiceCoreRecordOption = {
  kind: 'project',
  recordId: '22222222-2222-4222-8222-222222222222',
  name: 'Patent portfolio',
  number: 'P-77',
};
const ALPHA = { firmId: 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa', name: 'Alpha LLP' };
const BETA = { firmId: 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb', name: 'Beta & Co' };
const SUBMISSION_ID = '33333333-3333-4333-8333-333333333333';
const NOTICE = "Alpha LLP's people will get access to this record.";

const added = (
  over: Partial<Extract<InvoiceRecordFirmAddOutcome, { kind: 'added' }>> = {}
): InvoiceRecordFirmAddOutcome => ({
  kind: 'added',
  firms: [ALPHA],
  accessState: 'applied',
  notice: NOTICE,
  ...over,
});

function seam(over: Partial<{ [K in keyof InvoiceRecordFirms]: jest.Mock }> = {}) {
  return {
    loadRecordFirms: jest.fn().mockResolvedValue([]),
    listLawFirms: jest.fn().mockResolvedValue({ items: [ALPHA, BETA], hasMore: false }),
    addFirm: jest.fn().mockResolvedValue(added()),
    ...over,
  };
}

function mount(over: Partial<InvoiceSubmissionWizardProps> = {}, firms = seam()) {
  const f = {
    loadRecords: jest.fn().mockResolvedValue({ records: [MATTER, PROJECT] }),
    submit: jest.fn().mockResolvedValue({ submissionId: SUBMISSION_ID, trackingNumber: 'TRK-0001' }),
    getStatus: jest.fn().mockResolvedValue({ submissionId: SUBMISSION_ID, status: 'Accepted' }),
    onClose: jest.fn(),
  };
  const utils = renderWithProviders(
    <InvoiceSubmissionWizard
      embedded
      pollIntervalMs={10}
      lockedRecord={MATTER}
      loadRecords={f.loadRecords}
      submit={f.submit}
      getStatus={f.getStatus}
      onClose={f.onClose}
      recordFirms={firms}
      {...over}
    />
  );
  return { ...utils, ...f, firms };
}

const next = () => screen.getByRole('button', { name: /^next$/i });
const fileInput = (container: HTMLElement) => container.querySelector('input[type="file"]') as HTMLInputElement | null;
const pdf = () => new File(['%PDF-1.4'], 'invoice.pdf', { type: 'application/pdf' });
const addOpen = () => screen.getByTestId('record-firm-add-open');
const confirmAdd = () => screen.getByTestId('record-firm-confirm');

/** Every add the wizard sent: the record and a firm id, nothing else (the seam's body is `{ add }` only, adapter test). */
function expectAddCalls(firms: ReturnType<typeof seam>, expected: number) {
  expect(firms.addFirm).toHaveBeenCalledTimes(expected);
  for (const call of firms.addFirm.mock.calls) {
    expect(call).toHaveLength(2);
    expect(typeof call[1]).toBe('string');
  }
}

async function openPanelAndChoose(firmName = 'Alpha LLP') {
  fireEvent.click(await screen.findByTestId('record-firm-add-open'));
  fireEvent.click(await screen.findByRole('option', { name: firmName }));
}

async function finishSubmit(container: HTMLElement) {
  fireEvent.change(fileInput(container)!, { target: { files: [pdf()] } });
  await waitFor(() => expect(next()).toBeEnabled());
  fireEvent.click(next());
  fireEvent.change(await screen.findByLabelText(/Firm invoice number/i), { target: { value: 'INV-9' } });
  fireEvent.click(screen.getByRole('button', { name: /^submit invoice$/i }));
  await screen.findByText('Invoice received');
}

describe('recordFirms: a record with no firm is said before the upload (must-fire)', () => {
  it('locked launch: the no-firm state shows in place of the upload, with "Add a law firm…"', async () => {
    const utils = mount();
    expect(await screen.findByTestId('record-no-firm')).toHaveTextContent(NO_FIRM_ON_RECORD_MESSAGE);
    expect(addOpen()).toHaveTextContent('Add a law firm…');
    expect(fileInput(utils.container)).toBeNull();
    expect(utils.firms.loadRecordFirms).toHaveBeenCalledWith(MATTER);
    expect(utils.submit).not.toHaveBeenCalled();
  });

  it('unlocked launch: after a record is chosen and Next, the File step shows the no-firm state', async () => {
    const utils = mount({ lockedRecord: undefined });
    fireEvent.click(await screen.findByRole('radio', { name: /Patent portfolio/ }));
    await waitFor(() => expect(next()).toBeEnabled());
    fireEvent.click(next());
    expect(await screen.findByTestId('record-no-firm')).toBeInTheDocument();
    expect(fileInput(utils.container)).toBeNull();
    expect(utils.firms.loadRecordFirms).toHaveBeenLastCalledWith(PROJECT);
  });

  it('a failed read shows its message with Retry, and Retry reads again', async () => {
    const firms = seam({
      loadRecordFirms: jest.fn().mockRejectedValueOnce(new Error('Could not check.')).mockResolvedValue([ALPHA]),
    });
    const utils = mount({}, firms);
    expect(await screen.findByTestId('record-firms-read-failed')).toHaveTextContent('Could not check.');
    expect(fileInput(utils.container)).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: /^retry$/i }));
    await waitFor(() => expect(fileInput(utils.container)).not.toBeNull());
    expect(firms.loadRecordFirms).toHaveBeenCalledTimes(2);
  });
});

describe('recordFirms: adding a law firm (must-fire)', () => {
  it('the access statement, with "stays even if you don\'t finish", shows before the add; nothing is sent before the press', async () => {
    const utils = mount();
    fireEvent.click(await screen.findByTestId('record-firm-add-open'));
    await screen.findByRole('option', { name: 'Alpha LLP' });
    // Before a firm is chosen: no statement, and Add firm is off.
    expect(screen.queryByTestId('record-firm-access-statement')).not.toBeInTheDocument();
    expect(confirmAdd()).toBeDisabled();
    fireEvent.click(screen.getByRole('option', { name: 'Alpha LLP' }));
    const statement = await screen.findByTestId('record-firm-access-statement');
    expect(statement).toHaveTextContent(describeRecordFirmAddAccess('Alpha LLP', 'Acme v. Roadrunner (M-1001)'));
    expect(statement).toHaveTextContent(
      "Adding Alpha LLP to Acme v. Roadrunner (M-1001) will give the firm's people access to this record, the same as assigning it on the record."
    );
    expect(statement).toHaveTextContent("This happens now and stays even if you don't finish the invoice.");
    expect(utils.firms.addFirm).not.toHaveBeenCalled();
  });

  it('Add firm sends the one add, shows the server notice as returned, and continues to the upload and the submit', async () => {
    const utils = mount();
    await openPanelAndChoose();
    fireEvent.click(confirmAdd());
    expect(await screen.findByTestId('record-firm-added-notice')).toHaveTextContent(NOTICE);
    expectAddCalls(utils.firms, 1);
    expect(utils.firms.addFirm).toHaveBeenCalledWith(MATTER, ALPHA.firmId);
    expect(screen.queryByTestId('record-no-firm')).not.toBeInTheDocument();
    await waitFor(() => expect(fileInput(utils.container)).not.toBeNull());
    await finishSubmit(utils.container);
    expect(utils.submit).toHaveBeenCalledTimes(1);
    expect(utils.submit.mock.calls[0][0].record).toEqual(MATTER);
    expectAddCalls(utils.firms, 1);
  });

  it('a null notice says nothing about access', async () => {
    const utils = mount({}, seam({ addFirm: jest.fn().mockResolvedValue(added({ notice: null })) }));
    await openPanelAndChoose();
    fireEvent.click(confirmAdd());
    await waitFor(() => expect(fileInput(utils.container)).not.toBeNull());
    expect(screen.queryByTestId('record-firm-added-notice')).not.toBeInTheDocument();
    expect(screen.queryByText(/access/i)).not.toBeInTheDocument();
  });

  it('a pending access pass shows the 095g sentence with Retry and still continues; Retry sends the same add', async () => {
    const addFirm = jest
      .fn()
      .mockResolvedValueOnce(added({ accessState: 'pending' }))
      .mockResolvedValueOnce(added({ accessState: 'applied' }));
    const utils = mount({}, seam({ addFirm }));
    await openPanelAndChoose();
    fireEvent.click(confirmAdd());
    expect(await screen.findByTestId('record-firm-access-pending')).toHaveTextContent(
      RECORD_FIRM_ACCESS_PENDING_MESSAGE
    );
    expect(RECORD_FIRM_ACCESS_PENDING_MESSAGE).toBe('Saved. Spaarke is still updating who can see this record.');
    // It continues: the upload is there although the pass is pending.
    await waitFor(() => expect(fileInput(utils.container)).not.toBeNull());
    fireEvent.click(screen.getByTestId('record-firm-access-retry'));
    await waitFor(() => expect(screen.queryByTestId('record-firm-access-pending')).not.toBeInTheDocument());
    expect(addFirm).toHaveBeenNthCalledWith(2, MATTER, ALPHA.firmId);
    expectAddCalls(utils.firms, 2);
  });

  it('a 200 without firms reads them again before the upload', async () => {
    const firms = seam({
      loadRecordFirms: jest.fn().mockResolvedValueOnce([]).mockResolvedValue([ALPHA]),
      addFirm: jest.fn().mockResolvedValue(added({ firms: null })),
    });
    const utils = mount({}, firms);
    await openPanelAndChoose();
    fireEvent.click(confirmAdd());
    await waitFor(() => expect(fileInput(utils.container)).not.toBeNull());
    expect(firms.loadRecordFirms).toHaveBeenCalledTimes(2);
  });

  it('a refusal shows its sentence in the panel and keeps the no-firm state (no upload)', async () => {
    const message = "You can't add this firm to this record. Ask someone who can edit the record.";
    const utils = mount(
      {},
      seam({ addFirm: jest.fn().mockResolvedValue({ kind: 'refused', message, firmsMayHaveChanged: false }) })
    );
    await openPanelAndChoose();
    fireEvent.click(confirmAdd());
    expect(await screen.findByTestId('record-firm-refusal')).toHaveTextContent(message);
    expect(screen.getByTestId('record-no-firm')).toBeInTheDocument();
    expect(fileInput(utils.container)).toBeNull();
    expect(utils.firms.loadRecordFirms).toHaveBeenCalledTimes(1);
  });

  it('a refusal that says the firms changed reads them again; a firm found there continues', async () => {
    const firms = seam({
      loadRecordFirms: jest.fn().mockResolvedValueOnce([]).mockResolvedValue([BETA]),
      addFirm: jest.fn().mockResolvedValue({ kind: 'refused', message: 'changed', firmsMayHaveChanged: true }),
    });
    const utils = mount({}, firms);
    await openPanelAndChoose();
    fireEvent.click(confirmAdd());
    await waitFor(() => expect(fileInput(utils.container)).not.toBeNull());
    expect(firms.loadRecordFirms).toHaveBeenCalledTimes(2);
  });

  it('the search is sent to the firm list after the debounce', async () => {
    jest.useFakeTimers();
    try {
      const utils = mount();
      await act(async () => {
        jest.advanceTimersByTime(0);
      });
      fireEvent.click(await screen.findByTestId('record-firm-add-open'));
      fireEvent.change(
        screen.getByTestId('record-firm-search').querySelector('input') ?? screen.getByTestId('record-firm-search'),
        {
          target: { value: 'Alp' },
        }
      );
      await act(async () => {
        jest.advanceTimersByTime(RECORD_FIRM_SEARCH_DEBOUNCE_MS + 10);
      });
      expect(utils.firms.listLawFirms).toHaveBeenLastCalledWith({ search: 'Alp', page: 1 });
    } finally {
      jest.useRealTimers();
    }
  });

  it('Cancel closes the search without sending anything', async () => {
    const utils = mount();
    await openPanelAndChoose();
    fireEvent.click(screen.getByTestId('record-firm-cancel'));
    await waitFor(() => expect(screen.queryByTestId('record-firm-add')).not.toBeInTheDocument());
    expect(addOpen()).toBeInTheDocument();
    expect(utils.firms.addFirm).not.toHaveBeenCalled();
  });
});

describe('recordFirms: must-not-fire', () => {
  it('without the seam: no check and no add button; the upload shows as before', async () => {
    const utils = mount({ recordFirms: undefined });
    await waitFor(() => expect(fileInput(utils.container)).not.toBeNull());
    expect(screen.queryByTestId('record-firm-gate')).not.toBeInTheDocument();
    expect(screen.queryByTestId('record-firm-add-open')).not.toBeInTheDocument();
  });

  it('a record with a firm: no no-firm state and no add button', async () => {
    const utils = mount({}, seam({ loadRecordFirms: jest.fn().mockResolvedValue([ALPHA]) }));
    await waitFor(() => expect(fileInput(utils.container)).not.toBeNull());
    expect(screen.queryByTestId('record-no-firm')).not.toBeInTheDocument();
    expect(screen.queryByTestId('record-firm-add-open')).not.toBeInTheDocument();
    expect(screen.queryByTestId('record-firm-added-notice')).not.toBeInTheDocument();
  });

  it("a correction launch: its firm is the invoice's own, so nothing is read and nothing is offered", async () => {
    const firms = seam();
    const utils = mount(
      {
        lockedRecord: undefined,
        correction: {
          invoiceId: '55555555-5555-4555-8555-555555555555',
          firmInvoiceNumber: 'INV-1',
          record: MATTER,
          firmId: ALPHA.firmId,
          firmName: ALPHA.name,
        },
        loadRecords: jest.fn().mockResolvedValue({ records: [MATTER] }),
      },
      firms
    );
    await waitFor(() => expect(fileInput(utils.container)).not.toBeNull());
    expect(firms.loadRecordFirms).not.toHaveBeenCalled();
    expect(screen.queryByTestId('record-firm-gate')).not.toBeInTheDocument();
  });

  it("while the record's firms are read, there is no upload and Next stays off", async () => {
    const utils = mount({}, seam({ loadRecordFirms: jest.fn(() => new Promise(() => undefined)) }));
    expect(await screen.findByText('Checking the firms on this record')).toBeInTheDocument();
    expect(fileInput(utils.container)).toBeNull();
    expect(next()).toBeDisabled();
  });
});

/** A promise the test resolves when it wants. */
function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>(r => {
    resolve = r;
  });
  return { promise, resolve };
}
const back = () => screen.getByRole('button', { name: /^back$/i });

describe('recordFirms: review round (Back, a failed read after the add, focus, stale reads)', () => {
  it('Back while the add waits: the answer still counts, and the File step shows it (no second add is offered)', async () => {
    const answer = deferred<InvoiceRecordFirmAddOutcome>();
    const firms = seam({ addFirm: jest.fn().mockReturnValue(answer.promise) });
    const utils = mount({ lockedRecord: undefined }, firms);
    fireEvent.click(await screen.findByRole('radio', { name: /Patent portfolio/ }));
    await waitFor(() => expect(next()).toBeEnabled());
    fireEvent.click(next());
    await openPanelAndChoose();
    fireEvent.click(confirmAdd());
    fireEvent.click(back());
    fireEvent.click(next());
    // The panel shown again is locked while the first add waits: nothing more can be sent.
    expect(await screen.findByTestId('record-firm-confirm')).toHaveAttribute('aria-disabled', 'true');
    fireEvent.click(confirmAdd());
    await act(async () => {
      answer.resolve(added());
    });
    expect(await screen.findByTestId('record-firm-added-notice')).toHaveTextContent(NOTICE);
    await waitFor(() => expect(fileInput(utils.container)).not.toBeNull());
    expect(screen.queryByTestId('record-firm-add-open')).toBeNull();
    expectAddCalls(firms, 1);
  });

  it('a 200 with no firms and a pending pass whose re-read fails: the notice and the Retry stay on screen', async () => {
    const firms = seam({
      loadRecordFirms: jest.fn().mockResolvedValueOnce([]).mockRejectedValue(new Error('Could not check.')),
      addFirm: jest.fn().mockResolvedValue(added({ firms: null, accessState: 'pending' })),
    });
    mount({}, firms);
    await openPanelAndChoose();
    fireEvent.click(confirmAdd());
    expect(await screen.findByTestId('record-firms-read-failed')).toHaveTextContent('Could not check.');
    expect(screen.getByTestId('record-firm-added-notice')).toHaveTextContent(NOTICE);
    expect(screen.getByTestId('record-firm-access-pending')).toHaveTextContent(RECORD_FIRM_ACCESS_PENDING_MESSAGE);
    expect(screen.getByTestId('record-firm-access-retry')).toBeEnabled();
  });

  it('a refusal keeps keyboard focus on "Add firm" (it is never disabled under the focus)', async () => {
    const answer = deferred<InvoiceRecordFirmAddOutcome>();
    const firms = seam({ addFirm: jest.fn().mockReturnValue(answer.promise) });
    mount({}, firms);
    await openPanelAndChoose();
    confirmAdd().focus();
    fireEvent.click(confirmAdd());
    expect(confirmAdd()).toHaveAttribute('aria-disabled', 'true');
    expect(confirmAdd()).not.toBeDisabled();
    await act(async () => {
      answer.resolve({ kind: 'refused', message: 'Nope.', firmsMayHaveChanged: false });
    });
    expect(await screen.findByTestId('record-firm-refusal')).toHaveTextContent('Nope.');
    expect(document.activeElement).toBe(confirmAdd());
  });

  it('Cancel gives focus back to "Add a law firm…"', async () => {
    mount();
    fireEvent.click(await screen.findByTestId('record-firm-add-open'));
    await screen.findByTestId('record-firm-add');
    fireEvent.click(screen.getByTestId('record-firm-cancel'));
    await waitFor(() => expect(document.activeElement).toBe(addOpen()));
  });

  it('an older read that answers after the add never puts the no-firm state back', async () => {
    const reread = deferred<unknown[]>();
    const firms = seam({
      loadRecordFirms: jest
        .fn()
        .mockResolvedValueOnce([])
        .mockReturnValueOnce(reread.promise)
        .mockResolvedValue([ALPHA]),
      addFirm: jest
        .fn()
        .mockResolvedValueOnce({ kind: 'refused', message: 'The firms changed.', firmsMayHaveChanged: true })
        .mockResolvedValue(added()),
    });
    const utils = mount({}, firms);
    await openPanelAndChoose();
    fireEvent.click(confirmAdd());
    expect(await screen.findByTestId('record-firm-refusal')).toHaveTextContent('The firms changed.');
    await waitFor(() => expect(firms.loadRecordFirms).toHaveBeenCalledTimes(2));
    fireEvent.click(confirmAdd());
    await waitFor(() => expect(fileInput(utils.container)).not.toBeNull());
    await act(async () => {
      reread.resolve([]);
    });
    expect(screen.queryByTestId('record-no-firm')).toBeNull();
    expect(fileInput(utils.container)).not.toBeNull();
  });
});
