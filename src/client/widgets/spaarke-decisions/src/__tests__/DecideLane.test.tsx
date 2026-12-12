/**
 * The Decide lane in the widget (task 031; FR-05, FR-12; EB-D-194, D-208). The real code runs from the host down: `DecideLane` ->
 * the shared `WorklistLanePanel` / `buildLaneView` -> `createWorklistService` -> the paged fetch -> the MCP shim. The only doubles are
 * the HOST (`callServerTool`) and its `openLink`; `onOpenWizard` is the event task 032 consumes.
 *
 * Stated contract (acceptance criteria; ISS-013 made the lane cards only):
 *  - header 'Decide', the count and 'Items that need your decision'; category cards with count and oldest age (a click filters what
 *    Start review walks); counts equal `spaarke_show_decisions`' per-category counts for the same data
 *  - the lane shows no Show / Hide items toggle and no rows, and stores nothing in the browser
 *  - Start review walks every non-billing item across pages with an 'n of N' label (item 200 of 200 reached); each step raises
 *    `onOpenWizard`
 *  - a view of billing items only (the 'Invoice decisions' card): Start review walks the INVOICES, opening each invoice's Invoice Review
 *    page through the host (invoiceId, lineId only when present, encoded once), one stop per invoice, with the review bar's Previous /
 *    Next; it never raises `onOpenWizard` and does not wait for a free wizard slot
 *  - a view with any non-billing item keeps the wizard walk and skips the billing items
 *  - negative: an invoice with no usable id, or with no console base, has no link and no wizard opens
 *  - loading, empty and error states; an isError result shows the server's message
 */
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { createWorklistService } from '@spaarke/ui-components/components/Worklist/worklistService';
import { DecideLane, type DecideLaneProps, type OpenWizardEvent } from '../lane/DecideLane';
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

interface Mounted {
  onOpenWizard: jest.Mock<void, [OpenWizardEvent]>;
  openLink: jest.Mock<Promise<boolean>, [string]>;
}

function renderLane(callTool: CallServerTool, props: Partial<DecideLaneProps> = {}): Mounted {
  const service = createWorklistService({ fetch: createDecideLaneFetch(callTool), baseUrl: '' });
  const onOpenWizard = jest.fn<void, [OpenWizardEvent]>();
  const openLink = jest.fn<Promise<boolean>, [string]>(async () => true);
  render(
    <FluentProvider theme={webLightTheme}>
      <DecideLane
        service={service}
        consoleBaseUrl={CONSOLE_BASE}
        openLink={openLink}
        onOpenWizard={onOpenWizard}
        today={TODAY}
        {...props}
      />
    </FluentProvider>
  );
  return { onOpenWizard, openLink };
}

const lane = () => screen.getByTestId('worklist-lane-Decide');
const ready = () => screen.findByTestId('decide-lane');
const card = (label: string) => within(lane()).getByRole('button', { name: new RegExp(`^${label},`) });
const cardLabels = () =>
  within(within(lane()).getByRole('group', { name: 'Decide filters' }))
    .getAllByRole('button')
    .map(b => b.getAttribute('aria-label') ?? '');
const startReview = () => fireEvent.click(screen.getByTestId('lane-start-Decide'));
const position = () => screen.getByTestId('decide-review-position');
/** The Invoice Review link for `invoiceId` (lower-case guid), with the line only when given. */
const invoiceLink = (invoiceId: string, lineId?: string) =>
  `${CONSOLE_BASE}/main.aspx?pagetype=webresource&webresourceName=sprk_invoicereviewpage&data=invoiceId%3D${invoiceId}${lineId ? `%26lineId%3D${lineId}` : ''}`;

// ---- the 70-item lane: 3 matters, 2 billing items ------------------------------------------------------------------------------

const A = MATTERS.a.id;
const B = MATTERS.b.id;
const C = MATTERS.c.id;

function seventyItems(): SlimRow[] {
  const rows: SlimRow[] = [];
  for (let n = 1; n <= 30; n += 1) {
    rows.push(
      row(n, { core: A, workType: n <= 18 ? 'askOutsideCounsel' : n <= 26 ? 'approveOrRebudget' : 'chaseReply' })
    );
  }
  for (let n = 31; n <= 55; n += 1) {
    // 51-55 have no work type: they are Other.
    rows.push(row(n, { core: B, workType: n <= 40 ? 'chaseReply' : n <= 50 ? 'askOutsideCounsel' : undefined }));
  }
  for (let n = 56; n <= 70; n += 1) {
    rows.push(row(n, { core: C, workType: n <= 65 ? 'approveOrRebudget' : 'askOutsideCounsel' }));
  }
  // Two billing Work Items inside matter A: an invoice line, and a whole invoice.
  rows[2] = row(3, { core: A, workType: 'approveOrRebudget', invoiceReview: { invoiceId: INVOICE, lineId: LINE } });
  rows[19] = row(20, { core: A, workType: 'approveOrRebudget', invoiceReview: { invoiceId: guid('b', 9) } });
  return rows;
}

/**
 * Task 022's shared corpus: for each case, the Decide lane's items and the cards the BFF's `spaarke_show_decisions` reports (key, label,
 * count, in display order). The widget's cards must equal the same expectations, so the two partitions cannot drift apart. The
 * partition is NOT restated here.
 */
interface ParityCase {
  name: string;
  items: Array<{ lane: string; workType: string | null; invoiceReview: { invoiceId: string; lineId?: string } | null }>;
  expected: Array<{ key: string; label: string; count: number }>;
}
const PARITY_CASES: ParityCase[] = JSON.parse(
  readFileSync(resolve(__dirname, '../../../../../../tests/fixtures/decide-lane-category-parity/cases.json'), 'utf8')
).cases;

describe('the lane renders the Console lane', () => {
  it("shows the header 'Decide', the count and the subtitle", async () => {
    renderLane(pagingHost(seventyItems()).callTool);
    await ready();
    expect(within(lane()).getByRole('heading', { name: 'Decide' })).toBeInTheDocument();
    expect(screen.getByTestId('lane-subtitle-Decide')).toHaveTextContent('Items that need your decision');
    expect(screen.getByTestId('lane-count-Decide')).toHaveTextContent('70');
  });

  it('shows a card per category with the counts spaarke_show_decisions reports for the same data, and the oldest age', async () => {
    renderLane(pagingHost(seventyItems()).callTool);
    await ready();

    // Hand-checked: A has 17 ask, 7 approve, 4 chase and the 2 billing items; B 10 chase, 10 ask, 5 other; C 10 approve, 5 ask.
    const expected: Record<string, number> = {
      All: 70,
      'Invoice decisions': 2,
      'Ask outside counsel': 32,
      'Approve or rebudget': 17,
      'Chase a reply': 14,
      Other: 5,
    };

    const labels = cardLabels();
    expect(labels).toHaveLength(6);
    for (const [name, count] of Object.entries(expected)) {
      const one = labels.find(l => l.startsWith(`${name},`));
      expect(one).toBeDefined();
      expect(one).toMatch(new RegExp(`^${name}, ${count} Decide items`));
      expect(one).toContain('oldest 3 days'); // every row was raised 2026-10-06; today is 2026-10-09
    }
    // The cards partition the lane.
    const typeSum = Object.entries(expected)
      .filter(([name]) => name !== 'All')
      .reduce((n, [, c]) => n + c, 0);
    expect(typeSum).toBe(70);
  });

  it.each(PARITY_CASES.map(c => [c.name, c] as const))(
    'cards equal the shared parity corpus (task 022): %s',
    async (_name, parityCase) => {
      const rows = parityCase.items
        .filter(item => item.lane === 'Decide') // the paging tool reads the Decide lane
        .map((item, n) =>
          row(n + 1, {
            core: A,
            ...(item.workType ? { workType: item.workType } : {}),
            ...(item.invoiceReview ? { invoiceReview: item.invoiceReview } : {}),
          })
        );
      renderLane(pagingHost(rows).callTool);
      await ready();

      const allCount = parityCase.expected.find(e => e.key === 'all')!.count;
      expect(screen.getByTestId('lane-count-Decide')).toHaveTextContent(String(allCount));
      if (allCount === 0) {
        // An empty lane shows no cards: every expected count is zero.
        expect(parityCase.expected.every(e => e.count === 0)).toBe(true);
        expect(within(lane()).queryByRole('group', { name: 'Decide filters' })).not.toBeInTheDocument();
        return;
      }
      const labels = cardLabels();
      expect(labels).toHaveLength(parityCase.expected.length);
      parityCase.expected.forEach((expectedCard, i) => {
        expect(labels[i]).toMatch(new RegExp(`^${expectedCard.label}, ${expectedCard.count} Decide items?`));
      });
    }
  );

  it('shows cards only: no Show / Hide items toggle, no list region, no row, and nothing in browser storage (ISS-013)', async () => {
    const setItem = jest.spyOn(Storage.prototype, 'setItem');
    const getItem = jest.spyOn(Storage.prototype, 'getItem');
    renderLane(pagingHost(seventyItems()).callTool);
    await ready();

    expect(within(lane()).getByRole('group', { name: 'Decide filters' })).toBeInTheDocument();
    expect(screen.getByTestId('lane-start-Decide')).toBeEnabled();
    expect(screen.queryByTestId('lane-toggle-Decide')).not.toBeInTheDocument();
    expect(screen.queryByTestId('lane-region-Decide')).not.toBeInTheDocument();
    expect(screen.queryByTestId('lane-showing-Decide')).not.toBeInTheDocument();
    expect(screen.queryByTestId('matter-card')).not.toBeInTheDocument();
    expect(screen.queryByTestId('issue-line')).not.toBeInTheDocument();
    expect(screen.queryByTestId('billing-finding')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /show items|hide items/i })).not.toBeInTheDocument();

    // A card only filters: still no list, still no toggle.
    fireEvent.click(card('Chase a reply'));
    expect(screen.queryByTestId('lane-region-Decide')).not.toBeInTheDocument();
    expect(screen.queryByTestId('lane-toggle-Decide')).not.toBeInTheDocument();
    expect(screen.queryByTestId('issue-line')).not.toBeInTheDocument();
    expect(setItem).not.toHaveBeenCalled();
    expect(getItem).not.toHaveBeenCalled();
    setItem.mockRestore();
    getItem.mockRestore();
  });

  it('clicking a card filters what Start review walks and clicking it again returns to All; the count describes the whole lane', async () => {
    renderLane(pagingHost(seventyItems()).callTool);
    await ready();

    fireEvent.click(card('Chase a reply'));
    expect(card('Chase a reply')).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByTestId('lane-count-Decide')).toHaveTextContent('70'); // the count describes the whole lane
    startReview();
    expect(position()).toHaveTextContent('1 of 14');

    fireEvent.click(card('Chase a reply'));
    expect(card('Chase a reply')).toHaveAttribute('aria-pressed', 'false');
    expect(screen.queryByTestId('decide-review-bar')).not.toBeInTheDocument(); // the walked list was the old view's
    startReview();
    expect(position()).toHaveTextContent('1 of 68'); // 70 minus the 2 billing items, which the wizard does not walk
  });

  it('reads every page before it is shown, so the counts are the lane’s, not the first page’s', async () => {
    const host = pagingHost(seventyItems(), 50);
    renderLane(host.callTool);
    await ready();
    expect(host.calls.map(c => c.args)).toEqual([{}, { cursor: 'cursor-50' }]);
    expect(screen.getByTestId('lane-count-Decide')).toHaveTextContent('70');
  });

  it('shows no "done today" line unless a count is given (an older server sends none)', async () => {
    renderLane(pagingHost(seventyItems()).callTool);
    await ready();
    expect(within(lane()).queryByText(/done today/)).not.toBeInTheDocument();
  });

  it('shows "n of m done today" on the All card when a count is given', async () => {
    renderLane(pagingHost(seventyItems()).callTool, { doneToday: 5 });
    await ready();
    expect(within(lane()).getByText('5 of 75 done today')).toBeInTheDocument();
  });
});

describe('Start review raises the wizard event (task 032 consumes it)', () => {
  it('raises onOpenWizard with the signal id, its core, and the non-billing visible list in order', async () => {
    const rows = seventyItems();
    const { onOpenWizard, openLink } = renderLane(pagingHost(rows).callTool);
    await ready();

    startReview();

    expect(onOpenWizard).toHaveBeenCalledTimes(1);
    const event = onOpenWizard.mock.calls[0][0];
    expect(event.signalId).toBe(rows[0].signalId);
    // The paged read carries no record type, so the event names none (and not the shared parser's placeholder).
    expect(event.core).toEqual({ recordId: A });
    expect(event.core).not.toHaveProperty('recordType');
    const nonBilling = rows.filter(r => !r.invoiceReview).map(r => r.signalId);
    expect(event.visibleList).toEqual(nonBilling);
    expect(event.total).toBe(68);
    expect(event.position).toBe(1);
    expect(openLink).not.toHaveBeenCalled(); // the view has non-billing items: the wizard walk, not the invoice walk
  });

  it('walks within the filter: the wizard browses only what the card selects', async () => {
    const rows = seventyItems();
    const { onOpenWizard } = renderLane(pagingHost(rows).callTool);
    await ready();
    fireEvent.click(card('Other'));
    startReview();
    const event = onOpenWizard.mock.calls[0][0];
    expect(event.signalId).toBe(rows[50].signalId);
    expect(event.core).toEqual({ recordId: B });
    expect(event.visibleList).toEqual(rows.slice(50, 55).map(r => r.signalId));
  });
});

describe('Start review walks the whole lane across pages', () => {
  it('reaches item 200 of 200 in a 200-item lane, skipping billing items, with an "n of N" label', async () => {
    jest.setTimeout(120000);
    // 200 decidable rows over four matters, plus a billing item on each of two page boundaries (rows 50/51 and 100/101).
    const ordered: SlimRow[] = [];
    const matters = [A, B, C, MATTERS.d.id];
    for (let n = 1; n <= 200; n += 1) {
      ordered.push(row(n, { core: matters[Math.floor((n - 1) / 50)], workType: 'askOutsideCounsel' }));
      if (n === 49)
        ordered.push(
          row(901, { core: matters[0], workType: 'approveOrRebudget', invoiceReview: { invoiceId: INVOICE } })
        );
      if (n === 98)
        ordered.push(
          row(902, { core: matters[1], workType: 'approveOrRebudget', invoiceReview: { invoiceId: guid('b', 2) } })
        );
    }
    const host = pagingHost(ordered, 50);
    const { onOpenWizard } = renderLane(host.callTool);
    await ready();
    expect(host.calls.map(c => c.args.cursor)).toEqual([
      undefined,
      'cursor-50',
      'cursor-100',
      'cursor-150',
      'cursor-200',
    ]);
    expect(screen.getByTestId('lane-count-Decide')).toHaveAttribute('aria-label', '202 Decide items'); // the badge itself caps at 99+, as in the Console

    startReview();
    expect(screen.getByTestId('decide-review-position')).toHaveTextContent('1 of 200');
    expect(onOpenWizard).toHaveBeenCalledTimes(1);
    expect(onOpenWizard.mock.calls[0][0]).toMatchObject({ signalId: ordered[0].signalId, position: 1, total: 200 });

    const seen = [onOpenWizard.mock.calls[0][0].signalId];
    for (let i = 1; i < 200; i += 1) {
      fireEvent.click(screen.getByTestId('decide-review-next'));
      seen.push(onOpenWizard.mock.calls[i][0].signalId);
    }

    expect(screen.getByTestId('decide-review-position')).toHaveTextContent('200 of 200');
    expect(screen.getByTestId('decide-review-next')).toBeDisabled();
    expect(seen).toEqual(ordered.filter(r => !r.invoiceReview).map(r => r.signalId));
    expect(seen[199]).toBe(row(200).signalId);
    expect(seen).not.toContain(row(901).signalId);
    expect(seen).not.toContain(row(902).signalId);
    expect(onOpenWizard.mock.calls.every(([e]) => e.total === 200 && e.visibleList.length === 200)).toBe(true);
  }, 120000);

  it('Previous steps back, Stop review removes the bar, and a filter change ends the walk', async () => {
    const rows = seventyItems();
    const { onOpenWizard } = renderLane(pagingHost(rows).callTool);
    await ready();

    startReview();
    fireEvent.click(screen.getByTestId('decide-review-next'));
    expect(screen.getByTestId('decide-review-position')).toHaveTextContent('2 of 68');
    expect(screen.getByTestId('decide-review-previous')).toBeEnabled();
    fireEvent.click(screen.getByTestId('decide-review-previous'));
    expect(screen.getByTestId('decide-review-position')).toHaveTextContent('1 of 68');
    expect(screen.getByTestId('decide-review-previous')).toBeDisabled();
    expect(onOpenWizard).toHaveBeenCalledTimes(3);

    fireEvent.click(card('Other'));
    expect(screen.queryByTestId('decide-review-bar')).not.toBeInTheDocument();

    startReview();
    expect(screen.getByTestId('decide-review-position')).toHaveTextContent('1 of 5');
    fireEvent.click(screen.getByTestId('decide-review-stop'));
    expect(screen.queryByTestId('decide-review-bar')).not.toBeInTheDocument();
  });

  it('starts on the first decidable item when the lane begins with a billing item', async () => {
    const rows = [
      row(1, { core: A, workType: 'approveOrRebudget', invoiceReview: { invoiceId: INVOICE } }),
      row(2, { core: A, workType: 'chaseReply' }),
    ];
    const { onOpenWizard } = renderLane(pagingHost(rows).callTool);
    await ready();
    startReview();
    expect(onOpenWizard).toHaveBeenCalledTimes(1);
    expect(onOpenWizard.mock.calls[0][0]).toMatchObject({ signalId: rows[1].signalId, position: 1, total: 1 });
  });
});

describe('billing Work Items are walked as invoices, never in the wizard (EB-D-194, D-208, ISS-013)', () => {
  const I2 = guid('b', 2);
  const I3 = guid('b', 3);
  /** One non-billing item, then billing items on three invoices: two findings on INVOICE (one with a line) and one each on I2 and I3. */
  const billingLane = () => [
    row(1, { core: A, workType: 'chaseReply' }),
    row(2, {
      core: A,
      workType: 'approveOrRebudget',
      invoiceReview: { invoiceId: INVOICE.toUpperCase(), lineId: `{${LINE.toUpperCase()}}` },
    }),
    row(3, { core: A, workType: 'approveOrRebudget', invoiceReview: { invoiceId: I2 } }),
    row(4, { core: A, workType: 'approveOrRebudget', invoiceReview: { invoiceId: INVOICE } }),
    row(5, { core: A, workType: 'approveOrRebudget', invoiceReview: { invoiceId: I3 } }),
  ];

  it('shows no billing row at all: no Finding, no link, no list, however the lane is filtered', async () => {
    renderLane(pagingHost(billingLane()).callTool);
    await ready();
    expect(screen.queryByTestId('billing-finding')).not.toBeInTheDocument();
    expect(screen.queryByTestId('billing-finding-link')).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /Open in Invoice Review/ })).not.toBeInTheDocument();
    fireEvent.click(card('Invoice decisions'));
    expect(screen.queryByTestId('billing-finding')).not.toBeInTheDocument();
    expect(screen.queryByTestId('issue-line')).not.toBeInTheDocument();
    expect(screen.queryByTestId('lane-region-Decide')).not.toBeInTheDocument();
  });

  it('a view with a non-billing item keeps the wizard walk: billing items are skipped and opened nowhere', async () => {
    const rows = billingLane();
    const { onOpenWizard, openLink } = renderLane(pagingHost(rows).callTool);
    await ready();
    startReview();
    expect(onOpenWizard).toHaveBeenCalledTimes(1);
    expect(onOpenWizard.mock.calls[0][0]).toMatchObject({ signalId: rows[0].signalId, total: 1 });
    expect(onOpenWizard.mock.calls[0][0].visibleList).toEqual([rows[0].signalId]);
    expect(position()).toHaveTextContent('1 of 1');
    expect(openLink).not.toHaveBeenCalled();
  });

  it('under the Invoice decisions card Start review opens the first invoice through the host, with lower-case guids, the line only when present, encoded once', async () => {
    const { onOpenWizard, openLink } = renderLane(pagingHost(billingLane()).callTool);
    await ready();
    fireEvent.click(card('Invoice decisions'));
    startReview();

    await waitFor(() => expect(openLink).toHaveBeenCalledTimes(1));
    // The first finding is on INVOICE, with its line: the page opens on that line.
    expect(openLink).toHaveBeenCalledWith(invoiceLink(INVOICE, LINE));
    expect(openLink.mock.calls[0][0]).toContain('data=invoiceId%3D');
    expect(openLink.mock.calls[0][0]).not.toContain('%7B'); // no braces
    expect(position()).toHaveTextContent('1 of 3'); // three invoices, not four findings
    expect(screen.getByTestId('decide-review-previous')).toBeDisabled();
    expect(onOpenWizard).not.toHaveBeenCalled();
    expect(screen.queryByTestId('decide-lane-notice')).not.toBeInTheDocument();
  });

  it('Next and Previous open the next and previous INVOICE; two findings on one invoice are one step', async () => {
    const { onOpenWizard, openLink } = renderLane(pagingHost(billingLane()).callTool);
    await ready();
    fireEvent.click(card('Invoice decisions'));
    startReview();
    await waitFor(() => expect(openLink).toHaveBeenCalledTimes(1));

    fireEvent.click(screen.getByTestId('decide-review-next'));
    await waitFor(() => expect(openLink).toHaveBeenCalledTimes(2));
    expect(openLink).toHaveBeenLastCalledWith(invoiceLink(I2)); // the finding of INVOICE's second row is not a stop of its own
    expect(position()).toHaveTextContent('2 of 3');
    expect(screen.getByTestId('decide-review-previous')).toBeEnabled();

    fireEvent.click(screen.getByTestId('decide-review-next'));
    await waitFor(() => expect(openLink).toHaveBeenCalledTimes(3));
    expect(openLink).toHaveBeenLastCalledWith(invoiceLink(I3));
    expect(position()).toHaveTextContent('3 of 3');
    expect(screen.getByTestId('decide-review-next')).toBeDisabled();

    fireEvent.click(screen.getByTestId('decide-review-previous'));
    await waitFor(() => expect(openLink).toHaveBeenCalledTimes(4));
    expect(openLink).toHaveBeenLastCalledWith(invoiceLink(I2));
    expect(position()).toHaveTextContent('2 of 3');

    expect(onOpenWizard).not.toHaveBeenCalled();
    expect(screen.queryByTestId('decide-lane-notice')).not.toBeInTheDocument();

    fireEvent.click(screen.getByTestId('decide-review-stop'));
    expect(screen.queryByTestId('decide-review-bar')).not.toBeInTheDocument();
  });

  it('a lane of billing items only walks the invoices from All, too', async () => {
    const rows = billingLane().slice(1);
    const { onOpenWizard, openLink } = renderLane(pagingHost(rows).callTool);
    await ready();
    startReview();
    await waitFor(() => expect(openLink).toHaveBeenCalledWith(invoiceLink(INVOICE, LINE)));
    expect(position()).toHaveTextContent('1 of 3');
    expect(onOpenWizard).not.toHaveBeenCalled();
  });

  it('the invoice walk needs no free wizard slot: it opens even while a decision is open, and says nothing about one', async () => {
    const { onOpenWizard, openLink } = renderLane(pagingHost(billingLane()).callTool, { canOpenWizard: () => false });
    await ready();
    fireEvent.click(card('Invoice decisions'));
    startReview();
    await waitFor(() => expect(openLink).toHaveBeenCalledTimes(1));
    fireEvent.click(screen.getByTestId('decide-review-next'));
    await waitFor(() => expect(openLink).toHaveBeenCalledTimes(2));
    expect(screen.queryByTestId('decide-lane-notice')).not.toBeInTheDocument();
    expect(onOpenWizard).not.toHaveBeenCalled();
  });

  it('negative: with no usable console base the invoice has no link: a notice, no openLink, no wizard', async () => {
    for (const consoleBaseUrl of [null, undefined, 'http://org.crm.dynamics.com', 'not a url']) {
      const view = renderLane(pagingHost(billingLane()).callTool, { consoleBaseUrl });
      await ready();
      fireEvent.click(card('Invoice decisions'));
      startReview();
      expect(await screen.findByTestId('decide-lane-notice')).toHaveTextContent('Invoice Review link unavailable');
      expect(view.openLink).not.toHaveBeenCalled();
      expect(view.onOpenWizard).not.toHaveBeenCalled();
      document.body.innerHTML = '';
    }
  });

  it('negative: an invoice whose id is empty after cleaning is not a stop; with nothing else to walk the lane says so', async () => {
    const rows = [row(1, { core: A, workType: 'approveOrRebudget', invoiceReview: { invoiceId: '{}' } })];
    const { onOpenWizard, openLink } = renderLane(pagingHost(rows).callTool);
    await ready();
    startReview();
    expect(await screen.findByTestId('decide-lane-notice')).toHaveTextContent(
      'Invoice decisions are decided in Invoice Review'
    );
    expect(screen.queryByTestId('decide-review-bar')).not.toBeInTheDocument();
    expect(openLink).not.toHaveBeenCalled();
    expect(onOpenWizard).not.toHaveBeenCalled();
  });

  it('an invoice whose id is unusable is not a stop; the walk goes on to the next invoice', async () => {
    const rows = [
      row(1, { core: A, workType: 'approveOrRebudget', invoiceReview: { invoiceId: INVOICE } }),
      row(2, { core: A, workType: 'approveOrRebudget', invoiceReview: { invoiceId: '{}' } }),
      row(3, { core: A, workType: 'approveOrRebudget', invoiceReview: { invoiceId: guid('b', 3) } }),
    ];
    const { openLink } = renderLane(pagingHost(rows).callTool);
    await ready();
    startReview();
    await waitFor(() => expect(openLink).toHaveBeenCalledTimes(1));
    expect(position()).toHaveTextContent('1 of 2');
    fireEvent.click(screen.getByTestId('decide-review-next'));
    await waitFor(() => expect(openLink).toHaveBeenCalledTimes(2));
    expect(openLink).toHaveBeenLastCalledWith(invoiceLink(guid('b', 3)));
  });

  it('says Invoice Review could not be opened when the host refuses or throws, and the walk stays where it is', async () => {
    const { openLink } = renderLane(pagingHost(billingLane()).callTool);
    await ready();
    fireEvent.click(card('Invoice decisions'));

    openLink.mockResolvedValueOnce(false);
    startReview();
    expect(await screen.findByTestId('decide-lane-notice')).toHaveTextContent('Invoice Review could not be opened');
    expect(position()).toHaveTextContent('1 of 3');

    openLink.mockRejectedValueOnce(new Error('blocked'));
    fireEvent.click(screen.getByTestId('decide-review-next'));
    await waitFor(() => expect(openLink).toHaveBeenCalledTimes(2));
    expect(await screen.findByTestId('decide-lane-notice')).toHaveTextContent('Invoice Review could not be opened');
  });
});

describe('loading, empty and error states', () => {
  it('shows a loading state until the lane is read', async () => {
    let finish!: () => void;
    const gate = new Promise<void>(resolve => (finish = resolve));
    const host = pagingHost(seventyItems());
    renderLane(async (name, args) => {
      await gate;
      return host.callTool(name, args);
    });
    expect(screen.getByTestId('decide-lane-loading')).toBeInTheDocument();
    expect(screen.queryByTestId('worklist-lane-Decide')).not.toBeInTheDocument();
    finish();
    await ready();
    expect(screen.queryByTestId('decide-lane-loading')).not.toBeInTheDocument();
  });

  it('shows the empty state for an empty lane, with the header and a disabled Start review', async () => {
    renderLane(pagingHost([]).callTool);
    await ready();
    expect(screen.getByTestId('lane-empty-Decide')).toHaveTextContent('Nothing to decide.');
    expect(screen.getByTestId('lane-count-Decide')).toHaveTextContent('0');
    expect(screen.getByTestId('lane-start-Decide')).toBeDisabled();
  });

  it("shows the server's message when the tool answers isError, and Try again reads the lane again", async () => {
    const good = pagingHost(seventyItems());
    let calls = 0;
    renderLane(async (name, args) => {
      calls += 1;
      return calls === 1
        ? toolError('ontology.signal.worklist_unavailable', 'The worklist is unavailable right now.', 503)
        : good.callTool(name, args);
    });
    const error = await screen.findByTestId('decide-lane-error');
    expect(error).toHaveTextContent('The worklist is unavailable right now.');
    expect(screen.getByRole('heading', { name: 'Decide' })).toBeInTheDocument();

    fireEvent.click(within(error).getByRole('button', { name: 'Try again' }));
    await ready();
    expect(screen.getByTestId('lane-count-Decide')).toHaveTextContent('70');
  });

  it('shows the text of a failure that has no domain answer (bad arguments, an exception)', async () => {
    renderLane(async () => ({
      isError: true,
      content: [{ type: 'text', text: 'An error occurred invoking the tool.' }],
    }));
    expect(await screen.findByTestId('decide-lane-error')).toHaveTextContent('An error occurred invoking the tool.');
  });

  it('a 403 is the caller’s access: no Try again button', async () => {
    renderLane(async () => toolError('ontology.signal.not_permitted', 'You do not have access.', 403));
    const error = await screen.findByTestId('decide-lane-error');
    expect(error).toHaveTextContent('Contact your administrator');
    expect(within(error).queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
  });

  it('a host call that rejects shows a plain error, not an empty lane', async () => {
    renderLane(() => Promise.reject(new Error('host went away')));
    expect(await screen.findByTestId('decide-lane-error')).toHaveTextContent('The worklist could not be read.');
    expect(screen.queryByTestId('lane-empty-Decide')).not.toBeInTheDocument();
  });
});

describe('the review bar and the failure notice are in reach (review finding F1)', () => {
  const FOLLOWING = Node.DOCUMENT_POSITION_FOLLOWING;
  const follows = (a: Element, b: Element) => (a.compareDocumentPosition(b) & FOLLOWING) !== 0;

  it('puts the review bar directly under the lane header: before the cards, in DOM and tab order', async () => {
    renderLane(pagingHost(seventyItems()).callTool);
    await ready();
    startReview();

    const bar = screen.getByTestId('decide-review-bar');
    expect(lane()).toContainElement(bar);
    expect(follows(screen.getByTestId('lane-start-Decide'), bar)).toBe(true); // after the header
    const cards = within(lane()).getByRole('group', { name: 'Decide filters' });
    expect(follows(bar, cards)).toBe(true);

    // Tab order is DOM order here (no tabindex): the bar's controls come before the first card.
    const firstCard = within(cards).getAllByRole('button')[0];
    for (const id of ['decide-review-previous', 'decide-review-next', 'decide-review-stop']) {
      expect(follows(screen.getByTestId(id), firstCard)).toBe(true);
      expect(screen.getByTestId(id).hasAttribute('tabindex')).toBe(false);
    }
  });

  it('keeps the live region on the position label only, not around the buttons', async () => {
    renderLane(pagingHost(seventyItems()).callTool);
    await ready();
    startReview();

    const bar = screen.getByTestId('decide-review-bar');
    const label = screen.getByTestId('decide-review-position');
    expect(label).toHaveAttribute('role', 'status');
    expect(label).toHaveAttribute('aria-live', 'polite');
    expect(bar).not.toHaveAttribute('role', 'status');
    expect(within(bar).getAllByRole('status')).toEqual([label]);
    for (const id of ['decide-review-previous', 'decide-review-next', 'decide-review-stop']) {
      expect(screen.getByTestId(id).closest('[role="status"]')).toBeNull();
    }
  });

  it('shows a failure notice as an alert directly under the header, before the cards', async () => {
    const rows = [
      row(1, { core: A, workType: 'approveOrRebudget', invoiceReview: { invoiceId: INVOICE } }),
      row(2, { core: A, workType: 'chaseReply' }),
    ];
    const { openLink } = renderLane(pagingHost(rows).callTool);
    await ready();
    fireEvent.click(card('Invoice decisions'));
    openLink.mockResolvedValueOnce(false);
    startReview();

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Invoice Review could not be opened');
    expect(alert).toBe(screen.getByTestId('decide-lane-notice'));
    expect(lane()).toContainElement(alert);
    expect(follows(screen.getByTestId('lane-start-Decide'), alert)).toBe(true);
    expect(follows(alert, within(lane()).getByRole('group', { name: 'Decide filters' }))).toBe(true);
  });

  it('announces the "link unavailable" notice as an alert too', async () => {
    renderLane(
      pagingHost([row(1, { core: A, workType: 'approveOrRebudget', invoiceReview: { invoiceId: INVOICE } })]).callTool,
      { consoleBaseUrl: null }
    );
    await ready();
    fireEvent.click(card('Invoice decisions'));
    startReview();
    expect(await screen.findByRole('alert')).toHaveTextContent('Invoice Review link unavailable');
  });
});

describe('the wizard event carries the core record id only (review finding F4)', () => {
  it('every review step names { recordId } with no recordType; a Not filed item names null', async () => {
    const rows = [
      row(1, { core: A, workType: 'chaseReply' }),
      row(2, { core: B, workType: 'chaseReply' }),
      row(3, { workType: 'chaseReply' }), // no core: Not filed
    ];
    const { onOpenWizard } = renderLane(pagingHost(rows).callTool);
    await ready();

    startReview();
    fireEvent.click(screen.getByTestId('decide-review-next'));
    fireEvent.click(screen.getByTestId('decide-review-next'));

    expect(onOpenWizard.mock.calls.map(([e]) => e.core)).toEqual([{ recordId: A }, { recordId: B }, null]);
    for (const [event] of onOpenWizard.mock.calls) {
      expect(event.core === null || !('recordType' in event.core)).toBe(true);
    }
  });
});

describe('a new service starts a new lane (review finding K4)', () => {
  const treeFor = (service: ReturnType<typeof createWorklistService>, consoleBaseUrl: string | null = CONSOLE_BASE) => (
    <FluentProvider theme={webLightTheme}>
      <DecideLane service={service} consoleBaseUrl={consoleBaseUrl} openLink={async () => true} today={TODAY} />
    </FluentProvider>
  );
  const serviceOver = (rows: SlimRow[]) =>
    createWorklistService({ fetch: createDecideLaneFetch(pagingHost(rows).callTool), baseUrl: '' });

  it('drops a review in progress, so no stale ids survive', async () => {
    const first = [row(1, { core: A, workType: 'chaseReply' }), row(2, { core: A, workType: 'chaseReply' })];
    const second = [row(11, { core: B, workType: 'chaseReply' })];
    const { rerender } = render(treeFor(serviceOver(first)));
    await ready();
    startReview();
    expect(screen.getByTestId('decide-review-position')).toHaveTextContent('1 of 2');

    rerender(treeFor(serviceOver(second)));
    await ready();
    expect(screen.queryByTestId('decide-review-bar')).not.toBeInTheDocument();
    expect(screen.getByTestId('lane-count-Decide')).toHaveTextContent('1');
    startReview();
    expect(position()).toHaveTextContent('1 of 1');
  });

  it('drops a notice from the old lane', async () => {
    const billingOnly = [row(1, { core: A, workType: 'approveOrRebudget', invoiceReview: { invoiceId: INVOICE } })];
    // No console base: the invoice has no link, which is a notice.
    const { rerender } = render(treeFor(serviceOver(billingOnly), null));
    await ready();
    fireEvent.click(card('Invoice decisions'));
    startReview();
    expect(screen.getByTestId('decide-lane-notice')).toBeInTheDocument();

    rerender(treeFor(serviceOver([row(5, { core: B, workType: 'chaseReply' })])));
    await ready();
    expect(screen.queryByTestId('decide-lane-notice')).not.toBeInTheDocument();
  });
});
