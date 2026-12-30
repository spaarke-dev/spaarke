/** @jest-environment ../../client/shared/Spaarke.UI.Components/jest.newYorkEnvironment.js */
/**
 * legalWorkspace.invoicesTab.dateOnly.tz.test.tsx (GitHub #3859).
 *
 * The invoice card shows the invoice's own day in a zone behind UTC, in both shapes the Web API can answer:
 * "yyyy-MM-dd" (sprk_invoicedate is Date Only) and a midnight UTC timestamp (before that change; the code is
 * deployed first). The old `new Date(value).toLocaleDateString()` showed the previous day for both.
 *
 * LegalWorkspace has no Jest config of its own: its tests live here (GitHub #3868). New York comes from the
 * environment on line 1.
 */
import React from 'react';
import { render, screen } from '@testing-library/react';

const mockInvoices = jest.fn();

jest.mock('../../../../../LegalWorkspace/src/hooks/useInvoicesList', () => ({
  useInvoicesList: () => ({
    invoices: mockInvoices(),
    isLoading: false,
    error: null,
    totalCount: 1,
    refetch: jest.fn(),
  }),
}));
jest.mock('../../../../../LegalWorkspace/src/components/RecordCards/RecordCard', () => ({
  RecordCard: ({ primaryFields }: { primaryFields: string[] }) => <div data-testid="fields">{primaryFields.join('|')}</div>,
}));
jest.mock('../../../../../LegalWorkspace/src/components/RecordCards/RecordCardList', () => ({
  RecordCardList: ({ children }: { children: React.ReactNode }) => <div>{children}</div>,
}));

import { InvoicesTab } from '../../../../../LegalWorkspace/src/components/RecordCards/InvoicesTab';

function shownFields(invoiceDate: string | undefined): string | null {
  mockInvoices.mockReturnValue([
    { sprk_invoiceid: 'i1', sprk_name: 'INV-1', sprk_invoicenumber: 'INV-1', sprk_invoicedate: invoiceDate },
  ]);
  render(<InvoicesTab service={{} as never} userId="u" contactId={null} />);
  return screen.getByTestId('fields').textContent;
}

describe('InvoicesTab invoice date (#3859)', () => {
  it('runs in a zone behind UTC', () => {
    expect(new Date('2026-10-01').getDate()).toBe(30);
  });

  it.each([
    ['a bare date (Date Only column)', '2026-10-01'],
    ['a midnight UTC timestamp (before the change)', '2026-10-01T00:00:00Z'],
    ['a form entry at local midnight', '2026-10-01T04:00:00Z'],
  ])('shows the first of the month for %s', (_name, value) => {
    expect(shownFields(value)).toBe(`INV-1|${new Date(2026, 9, 1).toLocaleDateString()}`);
  });

  it('shows no date when the invoice has none', () => {
    expect(shownFields(undefined)).toBe('INV-1');
  });
});
