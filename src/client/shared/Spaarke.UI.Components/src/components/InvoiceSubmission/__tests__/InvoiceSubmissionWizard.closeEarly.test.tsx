/**
 * InvoiceSubmissionWizard result screen, ISS-062 (owner 2026-11-30, "close early + notify"): while the submission is still processing,
 * the result button can read a host-given label ("Close" for the internal wizard) and the caption under "Processing" can say how the
 * user will hear the outcome. Once a final status is read, the button reads `doneLabel` again and the caption goes. A host that gives
 * neither (the external SPA) keeps today's "Done" and today's caption.
 *
 * The wizard, WizardShell and the Processing / Result screen run for real; only the host callbacks are fakes.
 */
import * as React from 'react';
import { fireEvent, screen, waitFor } from '@testing-library/react';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import { InvoiceSubmissionWizard } from '../InvoiceSubmissionWizard';
import { DEFAULT_PROCESSING_NOTE } from '../InvoiceSubmissionOutcome';
import type { InvoiceCoreRecordOption, InvoiceSubmissionStatusView } from '../types';

const MATTER: InvoiceCoreRecordOption = {
  kind: 'matter',
  recordId: '11111111-1111-4111-8111-111111111111',
  name: 'Acme v. Roadrunner',
  number: 'M-1001',
};
const SUBMISSION_ID = '33333333-3333-4333-8333-333333333333';
const NOTE = "You can close this now. You'll be notified.";

const view = (over: Partial<InvoiceSubmissionStatusView> = {}): InvoiceSubmissionStatusView => ({
  submissionId: SUBMISSION_ID,
  trackingNumber: 'TRK-0001',
  firmInvoiceNumber: 'INV-9',
  status: 'Processing',
  ...over,
});

/** Mount the wizard, walk to Submit and submit; resolves once the result screen is up. */
async function submitWith(
  getStatus: jest.Mock,
  props: Partial<React.ComponentProps<typeof InvoiceSubmissionWizard>> = {}
) {
  const onClose = jest.fn();
  const utils = renderWithProviders(
    <InvoiceSubmissionWizard
      embedded
      pollIntervalMs={10}
      loadRecords={jest.fn().mockResolvedValue({ records: [MATTER] })}
      submit={jest.fn().mockResolvedValue({ submissionId: SUBMISSION_ID, trackingNumber: 'TRK-0001' })}
      getStatus={getStatus}
      onClose={onClose}
      {...props}
    />
  );
  fireEvent.click(await screen.findByRole('radio', { name: /Acme v\. Roadrunner/ }));
  fireEvent.click(screen.getByRole('button', { name: /^next$/i }));
  const input = utils.container.querySelector('input[type="file"]') as HTMLInputElement;
  fireEvent.change(input, { target: { files: [new File(['%PDF-1.4'], 'invoice.pdf', { type: 'application/pdf' })] } });
  await waitFor(() => expect(screen.getByRole('button', { name: /^next$/i })).toBeEnabled());
  fireEvent.click(screen.getByRole('button', { name: /^next$/i }));
  fireEvent.change(await screen.findByLabelText(/Firm invoice number/i), { target: { value: 'INV-9' } });
  fireEvent.click(screen.getByRole('button', { name: /^submit invoice$/i }));
  return { ...utils, onClose };
}

const resultButton = () => screen.getByTestId('invoice-result-close');

describe('InvoiceSubmissionWizard result screen — close while processing (ISS-062)', () => {
  it('with a processing label and note: "Close" and the note while processing; Close closes without waiting', async () => {
    const getStatus = jest.fn().mockResolvedValue(view({ status: 'Processing' }));
    const t = await submitWith(getStatus, { processingCloseLabel: 'Close', processingNote: NOTE });

    await screen.findByTestId('invoice-submission-processing-note');
    expect(screen.getByTestId('invoice-submission-processing-note')).toHaveTextContent(NOTE);
    expect(screen.queryByText(DEFAULT_PROCESSING_NOTE)).not.toBeInTheDocument();
    expect(resultButton()).toHaveTextContent(/^Close$/);
    expect(screen.queryByRole('button', { name: /^done$/i })).not.toBeInTheDocument();

    fireEvent.click(resultButton());
    expect(t.onClose).toHaveBeenCalledTimes(1);
  });

  it('the button turns to "Done" and the note goes once a final status is read', async () => {
    const getStatus = jest
      .fn()
      .mockResolvedValueOnce(view({ status: 'Processing' }))
      .mockResolvedValue(view({ status: 'Accepted' }));
    const t = await submitWith(getStatus, { processingCloseLabel: 'Close', processingNote: NOTE });

    await screen.findByTestId('invoice-submission-processing-note');
    expect(resultButton()).toHaveTextContent(/^Close$/);

    await waitFor(() => expect(resultButton()).toHaveTextContent(/^Done$/));
    expect(screen.queryByTestId('invoice-submission-processing-note')).not.toBeInTheDocument();
    fireEvent.click(resultButton());
    expect(t.onClose).toHaveBeenCalledTimes(1);
  });

  it.each(['Rejected', 'Failed'] as const)('%s is final: the button reads "Done"', async status => {
    await submitWith(jest.fn().mockResolvedValue(view({ status })), {
      processingCloseLabel: 'Close',
      processingNote: NOTE,
    });
    await waitFor(() => expect(resultButton()).toHaveTextContent(/^Done$/));
    expect(screen.queryByTestId('invoice-submission-processing-note')).not.toBeInTheDocument();
  });

  it('a held Accepted invoice is final for the button: "Done", although the poll continues', async () => {
    const getStatus = jest
      .fn()
      .mockResolvedValue(view({ status: 'Accepted', warning: { code: 'billing_terms', message: 'Held for review.' } }));
    await submitWith(getStatus, { processingCloseLabel: 'Close', keepPolling: () => true });
    await screen.findByTestId('invoice-submission-held-warning');
    expect(resultButton()).toHaveTextContent(/^Done$/);
  });

  it('a host that gives neither (the SPA) keeps "Done" and the default caption while processing', async () => {
    await submitWith(jest.fn().mockResolvedValue(view({ status: 'Processing' })));
    await screen.findByTestId('invoice-submission-processing-note');
    expect(screen.getByTestId('invoice-submission-processing-note')).toHaveTextContent(DEFAULT_PROCESSING_NOTE);
    expect(resultButton()).toHaveTextContent(/^Done$/);
  });

  it('a blank note falls back to the default caption; doneLabel alone sets both states', async () => {
    await submitWith(jest.fn().mockResolvedValue(view({ status: 'Processing' })), {
      processingNote: '   ',
      doneLabel: 'Finish',
    });
    await screen.findByTestId('invoice-submission-processing-note');
    expect(screen.getByTestId('invoice-submission-processing-note')).toHaveTextContent(DEFAULT_PROCESSING_NOTE);
    expect(resultButton()).toHaveTextContent(/^Finish$/);
  });
});
