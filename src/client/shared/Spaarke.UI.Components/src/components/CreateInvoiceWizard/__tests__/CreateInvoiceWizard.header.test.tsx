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

const INVOICE_ID = '44444444-4444-4444-8444-444444444444';
const correctionFetch = jest.fn(async (url: string) =>
  url.endsWith(`/api/finance/invoices/${INVOICE_ID}/correction-prefill`)
    ? {
        ok: true,
        status: 200,
        json: async () => ({
          invoiceId: INVOICE_ID,
          firm: { id: 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa', name: 'Alpha LLP' },
          coreRecord: {
            entityType: 'Matter',
            entityId: '11111111-1111-4111-8111-111111111111',
            name: 'Acme v. Roadrunner',
          },
          invoiceStatus: 'InReview',
          trackingNumber: 'INV-9.1',
          firmInvoiceNumber: 'INV-9',
          canCorrect: true,
          reason: null,
        }),
      }
    : { ok: false, status: 404, json: async () => ({ errorCode: 'test.unrouted' }) }
);

function mountCorrection(embedded: boolean) {
  return renderWithProviders(
    <CreateInvoiceWizard
      open
      embedded={embedded}
      onClose={jest.fn()}
      dataService={dataService}
      authenticatedFetch={correctionFetch as unknown as typeof fetch}
      bffBaseUrl="https://bff.example.test"
      correctionInvoiceId={INVOICE_ID}
    />
  );
}

describe('CreateInvoiceWizard — corrected-invoice title bar', () => {
  it('must fire: embedded, the corrected-invoice wizard draws no title of its own', async () => {
    mountCorrection(true);
    // The wizard root is still named by its title (aria-label), but no visible title text or close button is drawn.
    await screen.findByLabelText('Submit corrected invoice');
    expect(screen.queryByText('Submit corrected invoice')).toBeNull();
    expect(screen.queryByRole('button', { name: /^close$/i })).toBeNull();
  });

  it('must not fire: not embedded (the Console modal), the corrected-invoice wizard keeps its title and close button', async () => {
    mountCorrection(false);
    await screen.findByLabelText('Submit corrected invoice');
    expect(screen.getByText('Submit corrected invoice')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /close/i })).toBeInTheDocument();
  });
});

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
