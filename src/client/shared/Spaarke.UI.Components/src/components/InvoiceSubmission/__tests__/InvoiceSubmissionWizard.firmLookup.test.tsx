/**
 * InvoiceSubmissionWizard — `recordFirms.lookupFirm` (ebilling-r1 def073, GitHub #3364): where the host can open a Dataverse lookup, "Add a
 * law firm…" chooses the firm with the side-pane lookup instead of the in-panel search list. Everything after the choice is DEF-072's,
 * unchanged: the access statement, the "Add firm" confirm, the one add (`addFirm(record, firmId)`), the in-flight guard, the refusals.
 * A host with no lookup keeps the search list (the fallback).
 */
import * as React from 'react';
import { fireEvent, screen, waitFor } from '@testing-library/react';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import { InvoiceSubmissionWizard } from '../InvoiceSubmissionWizard';
import { LAW_FIRM_LOOKUP_FAILED_MESSAGE, describeRecordFirmAddAccess } from '../RecordFirmAddPanel';
import type { InvoiceCoreRecordOption, InvoiceFirmOption, InvoiceRecordFirmAddOutcome } from '../types';

const MATTER: InvoiceCoreRecordOption = {
  kind: 'matter',
  recordId: '11111111-1111-4111-8111-111111111111',
  name: 'Acme v. Roadrunner',
  number: 'M-1001',
};
const ALPHA: InvoiceFirmOption = { firmId: 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa', name: 'Alpha LLP' };
const BETA: InvoiceFirmOption = { firmId: 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb', name: 'Beta & Co' };

const added = (): InvoiceRecordFirmAddOutcome => ({
  kind: 'added',
  firms: [ALPHA],
  accessState: 'applied',
  notice: 'Alpha LLP will get access.',
});

function mount(
  seamOver: {
    lookupFirm?: jest.Mock;
    addFirm?: jest.Mock;
    listLawFirms?: jest.Mock;
  } = {},
  withLookup = true
) {
  const firms = {
    loadRecordFirms: jest.fn().mockResolvedValue([]),
    listLawFirms: seamOver.listLawFirms ?? jest.fn().mockResolvedValue({ items: [ALPHA, BETA], hasMore: false }),
    addFirm: seamOver.addFirm ?? jest.fn().mockResolvedValue(added()),
    ...(withLookup ? { lookupFirm: seamOver.lookupFirm ?? jest.fn().mockResolvedValue(ALPHA) } : {}),
  };
  const utils = renderWithProviders(
    <InvoiceSubmissionWizard
      embedded
      lockedRecord={MATTER}
      loadRecords={jest.fn().mockResolvedValue({ records: [MATTER] })}
      submit={jest.fn()}
      getStatus={jest.fn()}
      onClose={jest.fn()}
      recordFirms={firms}
    />
  );
  return { ...utils, firms };
}

const openPanel = async () => fireEvent.click(await screen.findByTestId('record-firm-add-open'));
const lookupButton = () => screen.getByTestId('record-firm-lookup');
const confirmAdd = () => screen.getByTestId('record-firm-confirm');

describe('recordFirms.lookupFirm: the firm is chosen with the side-pane lookup', () => {
  it('must fire: the lookup picks the firm, the access statement shows, and Add firm sends the one add with the picked firm', async () => {
    const utils = mount();
    await openPanel();

    // The panel is the lookup: no search box and no list, and the list is never read.
    expect(await screen.findByTestId('record-firm-lookup')).toHaveTextContent('Choose a law firm');
    expect(screen.queryByTestId('record-firm-search')).toBeNull();
    expect(screen.queryByTestId('record-firm-list')).toBeNull();
    expect(confirmAdd()).toBeDisabled();
    expect(screen.queryByTestId('record-firm-access-statement')).toBeNull();

    fireEvent.click(lookupButton());

    await waitFor(() => expect(screen.getByTestId('record-firm-selected')).toHaveTextContent('Selected: Alpha LLP'));
    expect(screen.getByTestId('record-firm-access-statement')).toHaveTextContent(
      describeRecordFirmAddAccess('Alpha LLP', 'Acme v. Roadrunner (M-1001)')
    );
    // Nothing is sent before the press.
    expect(utils.firms.addFirm).not.toHaveBeenCalled();

    fireEvent.click(confirmAdd());

    expect(await screen.findByTestId('record-firm-added-notice')).toHaveTextContent('Alpha LLP will get access.');
    expect(utils.firms.addFirm).toHaveBeenCalledTimes(1);
    expect(utils.firms.addFirm).toHaveBeenCalledWith(MATTER, ALPHA.firmId);
    expect(utils.firms.listLawFirms).not.toHaveBeenCalled();
  });

  it('a second lookup replaces the choice; the add carries the latest firm', async () => {
    const lookupFirm = jest.fn().mockResolvedValueOnce(ALPHA).mockResolvedValueOnce(BETA);
    const utils = mount({ lookupFirm });
    await openPanel();
    fireEvent.click(await screen.findByTestId('record-firm-lookup'));
    await waitFor(() => expect(screen.getByTestId('record-firm-selected')).toHaveTextContent('Alpha LLP'));
    fireEvent.click(lookupButton());
    await waitFor(() => expect(screen.getByTestId('record-firm-selected')).toHaveTextContent('Beta & Co'));
    fireEvent.click(confirmAdd());
    await waitFor(() => expect(utils.firms.addFirm).toHaveBeenCalledWith(MATTER, BETA.firmId));
    expect(utils.firms.addFirm).toHaveBeenCalledTimes(1);
  });

  it('a cancelled lookup (null) selects nothing and sends nothing', async () => {
    const utils = mount({ lookupFirm: jest.fn().mockResolvedValue(null) });
    await openPanel();
    fireEvent.click(await screen.findByTestId('record-firm-lookup'));
    await waitFor(() => expect(utils.firms.lookupFirm).toHaveBeenCalledTimes(1));
    await waitFor(() => expect(lookupButton()).toBeEnabled());
    expect(screen.queryByTestId('record-firm-selected')).toBeNull();
    expect(screen.queryByTestId('record-firm-access-statement')).toBeNull();
    expect(confirmAdd()).toBeDisabled();
    expect(utils.firms.addFirm).not.toHaveBeenCalled();
  });

  it('must fire: a lookup that fails to open shows the error with Retry (not the list); Retry opens it again', async () => {
    const lookupFirm = jest.fn().mockRejectedValueOnce(new Error('no xrm')).mockResolvedValueOnce(ALPHA);
    const utils = mount({ lookupFirm });
    await openPanel();
    fireEvent.click(await screen.findByTestId('record-firm-lookup'));

    expect(await screen.findByTestId('record-firm-lookup-error')).toHaveTextContent(LAW_FIRM_LOOKUP_FAILED_MESSAGE);
    expect(screen.queryByTestId('record-firm-list')).toBeNull();
    expect(screen.queryByTestId('record-firm-search')).toBeNull();
    expect(utils.firms.listLawFirms).not.toHaveBeenCalled();
    expect(confirmAdd()).toBeDisabled();

    fireEvent.click(screen.getByTestId('record-firm-lookup-retry'));

    await waitFor(() => expect(screen.getByTestId('record-firm-selected')).toHaveTextContent('Alpha LLP'));
    expect(screen.queryByTestId('record-firm-lookup-error')).toBeNull();
    expect(lookupFirm).toHaveBeenCalledTimes(2);
  });

  it("a refusal of the add shows the server's sentence in the panel, keeps the choice, and the panel stays open (DEF-072 unchanged)", async () => {
    const addFirm = jest.fn().mockResolvedValue({
      kind: 'refused',
      message: 'That firm is no longer active.',
      firmsMayHaveChanged: false,
    } satisfies InvoiceRecordFirmAddOutcome);
    const utils = mount({ addFirm });
    await openPanel();
    fireEvent.click(await screen.findByTestId('record-firm-lookup'));
    await waitFor(() => expect(screen.getByTestId('record-firm-selected')).toBeInTheDocument());
    fireEvent.click(confirmAdd());

    expect(await screen.findByTestId('record-firm-refusal')).toHaveTextContent('That firm is no longer active.');
    expect(screen.getByTestId('record-firm-selected')).toHaveTextContent('Alpha LLP');
    expect(screen.getByTestId('record-no-firm')).toBeInTheDocument();
    expect(utils.firms.addFirm).toHaveBeenCalledTimes(1);
  });

  it('must not fire: with no lookupFirm the panel is the search list, as before', async () => {
    const utils = mount({}, false);
    await openPanel();
    expect(await screen.findByTestId('record-firm-search')).toBeInTheDocument();
    fireEvent.click(await screen.findByRole('option', { name: 'Alpha LLP' }));
    expect(screen.queryByTestId('record-firm-lookup')).toBeNull();
    expect(utils.firms.listLawFirms).toHaveBeenCalled();
    fireEvent.click(confirmAdd());
    await waitFor(() => expect(utils.firms.addFirm).toHaveBeenCalledWith(MATTER, ALPHA.firmId));
  });
});
