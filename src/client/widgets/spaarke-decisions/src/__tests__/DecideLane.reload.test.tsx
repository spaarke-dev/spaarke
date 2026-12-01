/**
 * The Decide lane after the wizard (task 032): the four fixes the task 031 reviews handed over, and the lane read again in place.
 *
 *  (a) `reloadToken`: a change reads the lane again WITHOUT the loading state, so a recorded decision leaves the lane and the count drops
 *      by one while the lane, the filter, the notice and the review under way (a wizard walk or an invoice walk) stay where they were
 *  (b) a billing link still opening when the `service` changes does not put its failure notice on the new lane
 *  (c) the same notice twice is announced twice (a new alert, not the same one left standing)
 *  (d) a new `service` is a new read, so the card filter goes back to All
 * The real code runs from the host down (the lane, the shared panel, the shared worklist service, the shim); the double is the host.
 */
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { INVOICE_REVIEW_FAILED } from '@spaarke/ui-components/components/Worklist/openInvoiceReview';
import {
  createWorklistService,
  type WorklistData,
  type WorklistService,
} from '@spaarke/ui-components/components/Worklist/worklistService';
import { DecideLane, INVOICE_LINK_UNAVAILABLE, WIZARD_OPEN_NOTICE, type DecideLaneProps } from '../lane/DecideLane';
import { createDecideLaneFetch } from '../lane/decideLaneFetch';
import type { CallServerTool } from '../mcp/mcpFetch';
import {
  CONSOLE_BASE,
  INVOICE,
  LINE,
  MATTERS,
  guid,
  installResponseStandIn,
  pagingHost,
  row,
  toolError,
  type SlimRow,
} from './laneFixtures';

installResponseStandIn();

const TODAY = new Date(2026, 9, 9, 10, 30);
const A = MATTERS.a.id;

/** Items 1-2 ask outside counsel, 3 is a billing item, 4-5 chase a reply. */
const fiveItems = (): SlimRow[] => [
  row(1, { core: A, workType: 'askOutsideCounsel' }),
  row(2, { core: A, workType: 'askOutsideCounsel' }),
  row(3, { core: A, workType: 'approveOrRebudget', invoiceReview: { invoiceId: INVOICE, lineId: LINE } }),
  row(4, { core: A, workType: 'chaseReply' }),
  row(5, { core: A, workType: 'chaseReply' }),
];

function mountLane(rows: SlimRow[], props: Partial<DecideLaneProps> = {}) {
  const host = pagingHost(rows);
  // The host answers until a test says the next reads fail.
  let failing = false;
  const callTool: CallServerTool = async (name, args) =>
    failing ? toolError('x', 'The decisions could not be read.', 500) : host.callTool(name, args);
  const newService = (): WorklistService =>
    createWorklistService({ fetch: createDecideLaneFetch(callTool), baseUrl: '' });
  const service = newService();
  const onData = jest.fn<void, [WorklistData | null]>();
  const openLink = jest.fn<Promise<boolean>, [string]>(async () => true);
  const ui = (s: WorklistService, extra: Partial<DecideLaneProps> = {}) => (
    <FluentProvider theme={webLightTheme}>
      <DecideLane
        service={s}
        consoleBaseUrl={CONSOLE_BASE}
        openLink={openLink}
        onData={onData}
        today={TODAY}
        {...props}
        {...extra}
      />
    </FluentProvider>
  );
  const view = render(ui(service));
  return {
    host,
    service,
    newService,
    onData,
    openLink,
    ui,
    view,
    failReads: () => {
      failing = true;
    },
  };
}

const lane = () => screen.getByTestId('worklist-lane-Decide');
const ready = () => screen.findByTestId('decide-lane');
const position = () => screen.getByTestId('decide-review-position');
const startReview = () => fireEvent.click(screen.getByTestId('lane-start-Decide'));
const count = () => screen.getByTestId('lane-count-Decide');
const card = (label: string) => within(lane()).getByRole('button', { name: new RegExp(`^${label},`) });

describe('(a) reloadToken: the lane is read again in place', () => {
  it('a change reads the lane again with no loading state; the recorded item leaves and the count drops by one', async () => {
    const rows = fiveItems();
    const { host, service, ui, view, onData } = mountLane(rows);
    await ready();
    expect(count()).toHaveTextContent('5');
    const readsBefore = host.calls.length;

    rows.splice(1, 1); // item 2 was recorded: the server no longer lists it
    view.rerender(ui(service, { reloadToken: 1 }));

    // At once: the lane is still on screen, with the old count, while the read is in flight.
    expect(screen.queryByTestId('decide-lane-loading')).toBeNull();
    expect(count()).toHaveTextContent('5');

    await waitFor(() => expect(count()).toHaveTextContent('4'));
    expect(host.calls.length).toBeGreaterThan(readsBefore);
    // The wizard is told the lane it can open on, and was not told "no lane" during an in-place read.
    expect(onData.mock.calls.map(c => c[0] === null)).toEqual([true, false, false]);
    const last = onData.mock.calls[onData.mock.calls.length - 1][0];
    expect(last?.Decide.flatMap(g => g.items.map(i => i.signalId))).not.toContain(guid('5', 2));
  });

  it('no change of the token reads nothing again', async () => {
    const { host, service, ui, view } = mountLane(fiveItems());
    await ready();
    const reads = host.calls.length;
    view.rerender(ui(service, { reloadToken: 0 }));
    view.rerender(ui(service));
    await act(async () => undefined);
    expect(host.calls.length).toBe(reads);
  });

  it('keeps the card filter and a notice that was showing', async () => {
    const rows = fiveItems();
    const { service, ui, view } = mountLane(rows, { canOpenWizard: () => false });
    await ready();

    fireEvent.click(card('Ask outside counsel'));
    startReview();
    // A decision is already open (the host says so), so the lane puts a notice up.
    expect(await screen.findByTestId('decide-lane-notice')).toHaveTextContent(WIZARD_OPEN_NOTICE);

    rows.splice(3, 1); // item 4 (not in this view) is recorded
    view.rerender(ui(service, { reloadToken: 1 }));
    await waitFor(() => expect(screen.getByTestId('lane-count-Decide')).toHaveTextContent('4'));

    expect(card('Ask outside counsel')).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByTestId('decide-lane-notice')).toHaveTextContent(WIZARD_OPEN_NOTICE);
  });

  it('a review under way keeps its place among the items still in the lane', async () => {
    const rows = fiveItems();
    const { service, ui, view } = mountLane(rows);
    await ready();

    fireEvent.click(screen.getByTestId('lane-start-Decide'));
    expect(screen.getByTestId('decide-review-position')).toHaveTextContent('1 of 4');
    fireEvent.click(screen.getByTestId('decide-review-next'));
    expect(screen.getByTestId('decide-review-position')).toHaveTextContent('2 of 4');

    rows.splice(1, 1); // the item being reviewed (item 2) is recorded
    view.rerender(ui(service, { reloadToken: 1 }));

    await waitFor(() => expect(screen.getByTestId('decide-review-position')).toHaveTextContent('2 of 3'));
  });

  describe('an invoice walk (a view of billing items only) is trimmed to the invoices still in the lane', () => {
    const I2 = guid('b', 2);
    const I3 = guid('b', 3);
    const invoiceRows = (): SlimRow[] => [
      row(1, { core: A, workType: 'chaseReply' }),
      row(2, { core: A, workType: 'approveOrRebudget', invoiceReview: { invoiceId: INVOICE } }),
      row(3, { core: A, workType: 'approveOrRebudget', invoiceReview: { invoiceId: I2 } }),
      row(4, { core: A, workType: 'approveOrRebudget', invoiceReview: { invoiceId: I3 } }),
    ];

    it('keeps its place among the invoices that are still there', async () => {
      const rows = invoiceRows();
      const { service, ui, view, openLink } = mountLane(rows);
      await ready();
      fireEvent.click(card('Invoice decisions'));
      startReview();
      fireEvent.click(screen.getByTestId('decide-review-next'));
      await waitFor(() => expect(openLink).toHaveBeenCalledTimes(2));
      expect(position()).toHaveTextContent('2 of 3');

      rows.splice(2, 1); // the invoice being reviewed (I2) is decided in Invoice Review: the server no longer lists it
      view.rerender(ui(service, { reloadToken: 1 }));

      // I2 is gone: the walk keeps I1 and I3, and stays at the place I2 held (now I3). Nothing is opened by the trim itself.
      await waitFor(() => expect(position()).toHaveTextContent('2 of 2'));
      expect(card('Invoice decisions')).toHaveAttribute('aria-pressed', 'true');
      expect(openLink).toHaveBeenCalledTimes(2);
      expect(screen.getByTestId('decide-review-next')).toBeDisabled();
    });

    it('keeps the current invoice when an earlier one has gone', async () => {
      const rows = invoiceRows();
      const { service, ui, view, openLink } = mountLane(rows);
      await ready();
      fireEvent.click(card('Invoice decisions'));
      startReview();
      fireEvent.click(screen.getByTestId('decide-review-next'));
      fireEvent.click(screen.getByTestId('decide-review-next'));
      await waitFor(() => expect(openLink).toHaveBeenCalledTimes(3));
      expect(position()).toHaveTextContent('3 of 3');

      rows.splice(1, 1); // the first invoice (INVOICE) is decided
      view.rerender(ui(service, { reloadToken: 1 }));

      await waitFor(() => expect(position()).toHaveTextContent('2 of 2')); // still I3, now second of two
      fireEvent.click(screen.getByTestId('decide-review-previous'));
      await waitFor(() => expect(openLink).toHaveBeenCalledTimes(4));
      expect(openLink.mock.calls[3][0]).toContain(`invoiceId%3D${I2}`);
    });

    it('ends when no invoice it was walking is left', async () => {
      const rows = invoiceRows();
      const { service, ui, view } = mountLane(rows);
      await ready();
      fireEvent.click(card('Invoice decisions'));
      startReview();
      expect(position()).toHaveTextContent('1 of 3');

      rows.splice(1, 3); // every billing item is decided
      view.rerender(ui(service, { reloadToken: 1 }));
      await waitFor(() => expect(count()).toHaveTextContent('1'));
      expect(screen.queryByTestId('decide-review-bar')).toBeNull();
    });
  });

  it('the review ends when nothing it was walking is left', async () => {
    const rows = [
      row(1, { core: A, workType: 'chaseReply' }),
      row(2, { core: A, workType: 'approveOrRebudget', invoiceReview: { invoiceId: INVOICE } }),
    ];
    const { service, ui, view } = mountLane(rows);
    await ready();
    fireEvent.click(screen.getByTestId('lane-start-Decide'));
    expect(screen.getByTestId('decide-review-position')).toHaveTextContent('1 of 1');

    rows.splice(0, 1);
    view.rerender(ui(service, { reloadToken: 1 }));
    await waitFor(() => expect(screen.getByTestId('lane-count-Decide')).toHaveTextContent('1'));
    expect(screen.queryByTestId('decide-review-bar')).toBeNull();
  });

  it('a read that fails after a decision is shown as the lane error with Try again, not as a stale lane', async () => {
    const { service, ui, view, onData, failReads } = mountLane(fiveItems());
    await ready();
    onData.mockClear();

    failReads();
    view.rerender(ui(service, { reloadToken: 1 }));

    expect(await screen.findByTestId('decide-lane-error')).toHaveTextContent('The decisions could not be read.');
    expect(screen.getByRole('button', { name: 'Try again' })).toBeInTheDocument();
    // The wizard is told there is no lane to open on.
    expect(onData).toHaveBeenLastCalledWith(null);
  });

  it('a new service is a new read (the loading state), not an in-place one', async () => {
    const { newService, ui, view, onData } = mountLane(fiveItems());
    await ready();
    onData.mockClear();
    view.rerender(ui(newService(), { reloadToken: 1 }));
    expect(screen.getByTestId('decide-lane-loading')).toBeInTheDocument();
    expect(onData).toHaveBeenCalledWith(null);
    await ready();
  });
});

describe('(b) a billing link still opening when the service changes', () => {
  /** An `openLink` that answers when the test says so. */
  function deferredLink() {
    let settle!: (opened: boolean) => void;
    const openLink = jest.fn(() => new Promise<boolean>(resolve => (settle = resolve)));
    return { openLink, settle: (opened: boolean) => act(async () => settle(opened)) };
  }

  it('control: the failure notice is shown on the lane the link was clicked in', async () => {
    const link = deferredLink();
    mountLane(fiveItems(), { openLink: link.openLink });
    await ready();
    fireEvent.click(card('Invoice decisions'));
    startReview(); // the invoice walk opens the first invoice's page through the host
    await link.settle(false);
    expect(await screen.findByTestId('decide-lane-notice')).toHaveTextContent(INVOICE_REVIEW_FAILED);
  });

  it('a late failure after the service changed puts no notice on the new lane', async () => {
    const link = deferredLink();
    const { newService, ui, view } = mountLane(fiveItems(), { openLink: link.openLink });
    await ready();
    fireEvent.click(card('Invoice decisions'));
    startReview();

    view.rerender(ui(newService(), { openLink: link.openLink }));
    await ready();
    await link.settle(false);

    expect(screen.queryByTestId('decide-lane-notice')).toBeNull();
  });

  it('a link that opened has no notice either way', async () => {
    const link = deferredLink();
    mountLane(fiveItems(), { openLink: link.openLink });
    await ready();
    fireEvent.click(card('Invoice decisions'));
    startReview();
    await link.settle(true);
    expect(screen.queryByTestId('decide-lane-notice')).toBeNull();
  });
});

describe('(c) the same notice twice is announced twice', () => {
  it('starting an invoice review with no link, again, shows a new alert rather than the one already standing', async () => {
    mountLane(fiveItems(), { consoleBaseUrl: null });
    await ready();
    fireEvent.click(card('Invoice decisions'));

    fireEvent.click(screen.getByTestId('lane-start-Decide'));
    const first = await screen.findByTestId('decide-lane-notice');
    expect(first).toHaveTextContent(INVOICE_LINK_UNAVAILABLE);

    fireEvent.click(screen.getByTestId('lane-start-Decide'));
    const second = await screen.findByTestId('decide-lane-notice');
    expect(second).toHaveTextContent(INVOICE_LINK_UNAVAILABLE);
    expect(second).not.toBe(first); // a new element: the live region announces it again
    expect(first.isConnected).toBe(false);
  });
});

describe('(d) a new service is a new read: the card filter goes back to All', () => {
  it('a filter chosen on the old lane does not narrow the new one', async () => {
    const { newService, ui, view } = mountLane(fiveItems());
    await ready();
    fireEvent.click(card('Ask outside counsel'));
    startReview();
    expect(position()).toHaveTextContent('1 of 2');
    expect(card('Ask outside counsel')).toHaveAttribute('aria-pressed', 'true');

    view.rerender(ui(newService()));
    await ready();

    expect(card('All')).toHaveAttribute('aria-pressed', 'true');
    startReview();
    expect(position()).toHaveTextContent('1 of 4'); // every non-billing item; the billing item is not a wizard stop
  });
});

describe('one decision at a time (canOpenWizard)', () => {
  it('a review step is refused too, and the review keeps naming the item that is in front of the user', async () => {
    const onOpenWizard = jest.fn();
    let open = true;
    mountLane(fiveItems(), { onOpenWizard, canOpenWizard: () => !open });
    await ready();
    open = false;
    fireEvent.click(screen.getByTestId('lane-start-Decide'));
    expect(screen.getByTestId('decide-review-position')).toHaveTextContent('1 of 4');
    expect(onOpenWizard).toHaveBeenCalledTimes(1);

    open = true; // the wizard opened for item 1 is still open
    fireEvent.click(screen.getByTestId('decide-review-next'));
    expect(await screen.findByTestId('decide-lane-notice')).toHaveTextContent(WIZARD_OPEN_NOTICE);
    expect(screen.getByTestId('decide-review-position')).toHaveTextContent('1 of 4');
    expect(onOpenWizard).toHaveBeenCalledTimes(1);

    open = false; // closed: the step now goes through
    fireEvent.click(screen.getByTestId('decide-review-next'));
    expect(screen.getByTestId('decide-review-position')).toHaveTextContent('2 of 4');
    expect(onOpenWizard).toHaveBeenCalledTimes(2);
  });

  it('Start review is refused while one is open, and a lane that is never told is always allowed', async () => {
    const onOpenWizard = jest.fn();
    const first = mountLane(fiveItems(), { onOpenWizard, canOpenWizard: () => false });
    await ready();
    fireEvent.click(screen.getByTestId('lane-start-Decide'));
    expect(await screen.findByTestId('decide-lane-notice')).toHaveTextContent(WIZARD_OPEN_NOTICE);
    expect(screen.queryByTestId('decide-review-bar')).toBeNull();
    expect(onOpenWizard).not.toHaveBeenCalled();
    first.view.unmount();

    mountLane(fiveItems(), { onOpenWizard });
    await ready();
    fireEvent.click(screen.getByTestId('lane-start-Decide'));
    expect(onOpenWizard).toHaveBeenCalledTimes(1);
  });
});
