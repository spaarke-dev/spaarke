/**
 * InvoiceSubmissionWizard — `lookupRecord` (ebilling-r1 def071 #3335, def073 #3364): a host that can open a Dataverse lookup gives the
 * Record step ONLY "Choose a record" and the chosen record. The list ("Find a record" and the radio list) is not shown and is not read
 * (`loadRecords` is not called), because a list does not scale to thousands of records. Without the prop the step is exactly what the
 * external SPA (no Xrm) shows: the searchable list.
 */
import * as React from 'react';
import { fireEvent, screen, waitFor } from '@testing-library/react';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import { InvoiceSubmissionWizard } from '../InvoiceSubmissionWizard';
import { InvoiceSubmissionError } from '../types';
import type { InvoiceCoreRecordList, InvoiceCoreRecordOption, InvoiceFirmOption } from '../types';

const MATTER: InvoiceCoreRecordOption = {
  kind: 'matter',
  recordId: '11111111-1111-4111-8111-111111111111',
  name: 'Acme v. Roadrunner',
  number: 'M-1001',
};
const OUTSIDE_PAGE: InvoiceCoreRecordOption = {
  kind: 'project',
  recordId: '33333333-3333-4333-8333-333333333333',
  name: 'Beyond the first page',
};
const OTHER: InvoiceCoreRecordOption = {
  kind: 'workassignment',
  recordId: '44444444-4444-4444-8444-444444444444',
  name: 'Review of the lease',
};
const ALPHA = { firmId: 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa', name: 'Alpha LLP' };
const BETA = { firmId: 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb', name: 'Beta LLP' };

function mount(options: {
  lookupRecord?: () => Promise<InvoiceCoreRecordOption | null>;
  lockedRecord?: InvoiceCoreRecordOption;
  loadRecords?: jest.Mock;
  loadFirms?: () => Promise<InvoiceFirmOption[] | null>;
  submit?: jest.Mock;
}) {
  const loadRecords =
    options.loadRecords ?? jest.fn<Promise<InvoiceCoreRecordList>, []>().mockResolvedValue({ records: [MATTER] });
  const utils = renderWithProviders(
    <InvoiceSubmissionWizard
      embedded
      lookupRecord={options.lookupRecord}
      lockedRecord={options.lockedRecord}
      loadRecords={loadRecords}
      loadFirms={options.loadFirms}
      submit={options.submit ?? jest.fn()}
      getStatus={jest.fn()}
      onClose={jest.fn()}
    />
  );
  return { ...utils, loadRecords };
}

const next = () => screen.getByRole('button', { name: /^next$/i });
const back = () => screen.getByRole('button', { name: /^back$/i });
const chooseButton = () => screen.getByTestId('choose-record-button');
/** The list is never offered in a lookup host. */
const expectNoList = () => {
  expect(screen.queryByRole('radiogroup', { name: /Records/ })).toBeNull();
  expect(screen.queryByText('Find a record')).toBeNull();
  expect(screen.queryByRole('radio', { name: /Acme v\. Roadrunner/ })).toBeNull();
  expect(screen.queryByText(/Loading your records/)).toBeNull();
};

describe('InvoiceSubmissionWizard — lookupRecord (the lookup is the only way; no list)', () => {
  it('must fire: the button picks a record, shows it as selected and enables Next; no list is shown and loadRecords is never called', async () => {
    const lookupRecord = jest.fn().mockResolvedValue(OUTSIDE_PAGE);
    const { loadRecords } = mount({ lookupRecord });
    await screen.findByTestId('choose-record-button');
    expect(next()).toBeDisabled();
    expectNoList();

    fireEvent.click(chooseButton());

    expect(lookupRecord).toHaveBeenCalledTimes(1);
    await waitFor(() =>
      expect(screen.getByTestId('selected-record')).toHaveTextContent('Beyond the first page · Project')
    );
    expect(next()).toBeEnabled();
    expectNoList();
    expect(loadRecords).not.toHaveBeenCalled();
  });

  it('a second lookup replaces the first pick', async () => {
    const lookupRecord = jest.fn().mockResolvedValueOnce(OUTSIDE_PAGE).mockResolvedValueOnce(OTHER);
    mount({ lookupRecord });
    fireEvent.click(await screen.findByTestId('choose-record-button'));
    await waitFor(() => expect(screen.getByTestId('selected-record')).toHaveTextContent('Beyond the first page'));
    fireEvent.click(chooseButton());
    await waitFor(() => expect(screen.getByTestId('selected-record')).toHaveTextContent('Review of the lease'));
  });

  it('a cancelled lookup (null) keeps the previous selection', async () => {
    const lookupRecord = jest.fn().mockResolvedValueOnce(OUTSIDE_PAGE).mockResolvedValueOnce(null);
    mount({ lookupRecord });
    fireEvent.click(await screen.findByTestId('choose-record-button'));
    await waitFor(() => expect(next()).toBeEnabled());

    fireEvent.click(chooseButton());

    await waitFor(() => expect(lookupRecord).toHaveBeenCalledTimes(2));
    await waitFor(() => expect(chooseButton()).toBeEnabled());
    expect(screen.getByTestId('selected-record')).toHaveTextContent('Beyond the first page');
    expect(next()).toBeEnabled();
  });

  it('must fire: a lookup that fails to open shows the error with Retry, never the list; Retry opens it again', async () => {
    const lookupRecord = jest.fn().mockRejectedValueOnce(new Error('no xrm')).mockResolvedValueOnce(OUTSIDE_PAGE);
    const { loadRecords } = mount({ lookupRecord });

    fireEvent.click(await screen.findByTestId('choose-record-button'));

    expect(await screen.findByTestId('record-lookup-error')).toHaveTextContent(/could not be opened/i);
    expect(screen.getByTestId('record-lookup-error')).not.toHaveTextContent(/list/i);
    expectNoList();
    expect(loadRecords).not.toHaveBeenCalled();
    expect(next()).toBeDisabled();

    fireEvent.click(screen.getByTestId('record-lookup-retry'));

    await waitFor(() => expect(screen.getByTestId('selected-record')).toHaveTextContent('Beyond the first page'));
    expect(screen.queryByTestId('record-lookup-error')).toBeNull();
    expect(lookupRecord).toHaveBeenCalledTimes(2);
    expect(next()).toBeEnabled();
  });

  // The adapter reads a record's firms only on submit, so a record looked up before the first submit carries firm key '': the
  // `firm_required` reload (firm B chosen) must not drop it.
  it('must fire: a looked-up record survives the firm step that firm_required brings in, and the submit carries it with the firm', async () => {
    const loadFirms = jest.fn().mockResolvedValueOnce(null).mockResolvedValue([ALPHA, BETA]);
    const submit = jest
      .fn()
      .mockRejectedValueOnce(
        new InvoiceSubmissionError({ statusCode: 400, errorCode: 'ebilling.submission.firm_required' })
      )
      .mockResolvedValue({ submissionId: 's-1', trackingNumber: 'TRK-1' });
    const utils = mount({ lookupRecord: jest.fn().mockResolvedValue(OUTSIDE_PAGE), loadFirms, submit });

    fireEvent.click(await screen.findByTestId('choose-record-button'));
    await waitFor(() => expect(next()).toBeEnabled());
    fireEvent.click(next());
    const input = utils.container.querySelector('input[type="file"]') as HTMLInputElement;
    fireEvent.change(input, {
      target: { files: [new File(['%PDF-1.4'], 'invoice.pdf', { type: 'application/pdf' })] },
    });
    await waitFor(() => expect(next()).toBeEnabled());
    fireEvent.click(next());
    fireEvent.change(await screen.findByLabelText(/Firm invoice number/i), { target: { value: 'INV-9' } });
    fireEvent.click(screen.getByRole('button', { name: /^submit invoice$/i }));

    // The firm step is first now; pick a firm and go on to the Record step: the looked-up record is still the selection.
    expect(await screen.findByText('Choose the firm this invoice is from')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('radio', { name: 'Beta LLP' }));
    fireEvent.click(next());
    await screen.findByTestId('selected-record');
    expect(screen.getByTestId('selected-record')).toHaveTextContent('Beyond the first page · Project');
    expect(next()).toBeEnabled();
    expectNoList();

    fireEvent.click(next());
    await waitFor(() => expect(next()).toBeEnabled());
    fireEvent.click(next());
    fireEvent.click(await screen.findByRole('button', { name: /^submit invoice$/i }));

    await waitFor(() => expect(submit).toHaveBeenCalledTimes(2));
    expect(submit.mock.calls[1][0].record).toEqual(OUTSIDE_PAGE);
    expect(submit.mock.calls[1][0].firmId).toBe(BETA.firmId);
  });

  it('must fire: a record looked up under one firm is dropped when another firm is chosen', async () => {
    mount({
      lookupRecord: jest.fn().mockResolvedValue(OUTSIDE_PAGE),
      loadFirms: jest.fn().mockResolvedValue([ALPHA, BETA]),
    });
    fireEvent.click(await screen.findByRole('radio', { name: 'Alpha LLP' }));
    fireEvent.click(next());
    fireEvent.click(await screen.findByTestId('choose-record-button'));
    await waitFor(() => expect(screen.getByTestId('selected-record')).toHaveTextContent('Beyond the first page'));

    fireEvent.click(back());
    fireEvent.click(await screen.findByRole('radio', { name: 'Beta LLP' }));
    fireEvent.click(next());

    await screen.findByTestId('choose-record-button');
    expect(screen.queryByTestId('selected-record')).toBeNull();
    expect(next()).toBeDisabled();
  });

  it('must not fire: a record looked up under a firm is kept when the same firm is chosen again', async () => {
    mount({
      lookupRecord: jest.fn().mockResolvedValue(OUTSIDE_PAGE),
      loadFirms: jest.fn().mockResolvedValue([ALPHA, BETA]),
    });
    fireEvent.click(await screen.findByRole('radio', { name: 'Alpha LLP' }));
    fireEvent.click(next());
    fireEvent.click(await screen.findByTestId('choose-record-button'));
    await waitFor(() => expect(screen.getByTestId('selected-record')).toHaveTextContent('Beyond the first page'));

    fireEvent.click(back());
    fireEvent.click(await screen.findByRole('radio', { name: 'Alpha LLP' }));
    fireEvent.click(next());

    expect(await screen.findByTestId('selected-record')).toHaveTextContent('Beyond the first page');
    expect(next()).toBeEnabled();
  });

  it('must not fire: with no lookupRecord the step is the searchable list, loadRecords is called, and there is no lookup button', async () => {
    const { loadRecords } = mount({});
    fireEvent.click(await screen.findByRole('radio', { name: /Acme v\. Roadrunner/ }));
    expect(screen.getByText('Find a record')).toBeInTheDocument();
    expect(screen.getByRole('radiogroup', { name: /Records/ })).toBeInTheDocument();
    expect(loadRecords).toHaveBeenCalled();
    expect(screen.queryByTestId('choose-record-button')).toBeNull();
    expect(screen.queryByRole('button', { name: /choose a record/i })).toBeNull();
    expect(screen.queryByTestId('selected-record')).toBeNull();
    expect(next()).toBeEnabled();
  });

  it('must not fire: a locked record has no Record step, so no lookup button; its check still reads the records', async () => {
    const { loadRecords } = mount({ lookupRecord: jest.fn(), lockedRecord: MATTER });
    expect(await screen.findByText(/Upload the invoice PDF/)).toBeInTheDocument();
    expect(screen.queryByTestId('choose-record-button')).toBeNull();
    expect(screen.queryByText(/Choose the record this invoice is for/)).toBeNull();
    expect(loadRecords).toHaveBeenCalled();
  });
});
