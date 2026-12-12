/**
 * RecordFirmAddPanel — ADR-051 lazy scroll (ebilling-r1 DEF-072): the list asks for the next page when its bottom sentinel comes into
 * view, never through a pager or "Load more". jsdom has no IntersectionObserver, so a stub reports the sentinel in view on demand.
 */
import * as React from 'react';
import { act, screen, waitFor } from '@testing-library/react';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import { RecordFirmAddPanel } from '../RecordFirmAddPanel';

const firm = (n: number) => ({ firmId: `aaaaaaaa-aaaa-4aaa-8aaa-${String(n).padStart(12, '0')}`, name: `Firm ${n}` });

interface ObserverStub {
  callback: IntersectionObserverCallback;
  target: Element | null;
  disconnected: boolean;
}
let observers: ObserverStub[] = [];
const original = (globalThis as { IntersectionObserver?: unknown }).IntersectionObserver;

beforeEach(() => {
  observers = [];
  (globalThis as { IntersectionObserver?: unknown }).IntersectionObserver = class {
    private readonly entry: ObserverStub;
    constructor(callback: IntersectionObserverCallback) {
      this.entry = { callback, target: null, disconnected: false };
      observers.push(this.entry);
    }
    observe(target: Element) {
      this.entry.target = target;
    }
    disconnect() {
      this.entry.disconnected = true;
    }
    unobserve() {
      /* not used */
    }
    takeRecords() {
      return [];
    }
  };
});
afterEach(() => {
  (globalThis as { IntersectionObserver?: unknown }).IntersectionObserver = original;
});

/** The live observer reports the sentinel in view. */
function sentinelInView() {
  const live = observers.filter(o => !o.disconnected && o.target);
  const current = live[live.length - 1];
  current.callback(
    [{ isIntersecting: true, target: current.target } as unknown as IntersectionObserverEntry],
    {} as IntersectionObserver
  );
}

describe('RecordFirmAddPanel: ADR-051 lazy scroll', () => {
  it('asks for page 2, then page 3, as the sentinel comes into view, and adds their rows; no pager', async () => {
    const listLawFirms = jest
      .fn()
      .mockResolvedValueOnce({ items: [firm(1), firm(2)], hasMore: true })
      .mockResolvedValueOnce({ items: [firm(3), firm(4)], hasMore: true })
      .mockResolvedValueOnce({ items: [firm(5)], hasMore: false });
    renderWithProviders(
      <RecordFirmAddPanel recordLabel="Acme" listLawFirms={listLawFirms} addFirm={jest.fn()} onCancel={jest.fn()} />
    );
    await screen.findByRole('option', { name: 'Firm 2' });
    expect(screen.getByTestId('record-firm-sentinel')).toBeInTheDocument();
    await act(async () => sentinelInView());
    await screen.findByRole('option', { name: 'Firm 4' });
    await act(async () => sentinelInView());
    await screen.findByRole('option', { name: 'Firm 5' });
    expect(listLawFirms.mock.calls.map(c => c[0].page)).toEqual([1, 2, 3]);
    expect(screen.getAllByRole('option')).toHaveLength(5);
    // The last page has no more: the sentinel is gone, and there is no pager or "Load more".
    await waitFor(() => expect(screen.queryByTestId('record-firm-sentinel')).toBeNull());
    expect(screen.queryByRole('button', { name: /load more|next page/i })).toBeNull();
  });
});
