/**
 * CreateInvoiceWizard — one title bar (ebilling-r1 ISS-061, GitHub #3365).
 *
 * Opened from a record form, the wizard's code page runs under the platform dialog (`Xrm.Navigation.navigateTo` target 2), which draws its
 * own title bar and close button. The embedded wizard therefore draws neither (the same as Create Matter: `CreateRecordWizard` passes
 * `hideTitle={embedded}`). The Console's in-app host mounts it NOT embedded, in a `SprkModal` that has no platform chrome, and keeps its
 * own header.
 */
import * as React from 'react';
import { screen } from '@testing-library/react';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import type { IDataService } from '../../../types/serviceInterfaces';
import { CreateInvoiceWizard } from '../CreateInvoiceWizard';

const fetchFn = jest.fn(async () => ({ ok: true, status: 200, json: async () => [] }));
const dataService = {
  retrieveMultipleRecords: jest.fn(async () => ({ entities: [] })),
  createRecord: jest.fn(),
  updateRecord: jest.fn(),
  deleteRecord: jest.fn(),
  retrieveRecord: jest.fn(),
} as unknown as IDataService;

function mount(embedded: boolean) {
  return renderWithProviders(
    <CreateInvoiceWizard
      open
      embedded={embedded}
      onClose={jest.fn()}
      dataService={dataService}
      authenticatedFetch={fetchFn as unknown as typeof fetch}
      bffBaseUrl="https://bff.example.test"
    />
  );
}

describe('CreateInvoiceWizard — title bar', () => {
  it('must fire: embedded (the dialog host) draws no title bar and no close button of its own', async () => {
    mount(true);
    await screen.findByText(/Choose the record this invoice is for/);
    expect(screen.queryByText('Create New Invoice')).toBeNull();
    expect(screen.queryByRole('heading', { name: /Create New Invoice/ })).toBeNull();
    // The footer's Cancel stays (the wizard's own, not a title-bar ×).
    expect(screen.queryByRole('button', { name: /^close$/i })).toBeNull();
    expect(screen.getByRole('button', { name: /^cancel$/i })).toBeInTheDocument();
  });

  it('must not fire: not embedded (the Console modal) keeps its header with the title and the close button', async () => {
    mount(false);
    await screen.findByText(/Choose the record this invoice is for/);
    expect(screen.getByText('Create New Invoice')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /close/i })).toBeInTheDocument();
  });
});
