/**
 * Invoice Review: the command bar, the record header and the lines grid's sort and filter (ebilling-r1 DEF-074, #3367).
 *
 * The page, the real shared RecordCommandBar / RecordFormHeader / HeaderCellContent and the grid run for real; the API is the kit's fake. The
 * rules themselves (indicator priority, comparators, the filter predicate) are `reviewModel.test.ts`'s; this checks the page uses them.
 */
import '@testing-library/jest-dom';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webDarkTheme, webLightTheme, type Theme } from '@fluentui/react-components';
import { InvoiceReviewPage } from '../components/InvoiceReviewPage';
import { INVOICE_ID, flagged, line, lineId, mockApi, review, type MockApi } from './testKit';

function renderPage(api: MockApi, opts: { theme?: Theme; passTheme?: boolean; firmNeeded?: boolean } = {}) {
  const theme = opts.theme ?? webLightTheme;
  return render(
    <FluentProvider theme={theme}>
      <InvoiceReviewPage
        invoiceId={INVOICE_ID}
        api={api as never}
        pollIntervalMs={60_000}
        firmNeeded={opts.firmNeeded}
        theme={opts.passTheme === false ? undefined : theme}
      />
    </FluentProvider>
  );
}

const row = (n: number) => screen.getByTestId(`line-row-${lineId(n)}`);
const shownSequences = () =>
  // The kit's line ids end in the sequence number (lineId(n)): read it back off the row's test id.
  screen.queryAllByTestId(/^line-row-/).map(r => Number(r.getAttribute('data-testid')!.slice(-12)));
const commandIds = () =>
  within(screen.getByTestId('record-command-bar'))
    .getAllByRole('button')
    .map(b => b.getAttribute('data-testid'));

async function openColumnMenu(name: string) {
  // A filtered column is named "<label> column options, filtered": match the start. Found by its aria-label rather than by role and
  // name: a role query over the whole page computes the role of every element in the grid, which is slow (#1906).
  fireEvent.click(await screen.findByLabelText(new RegExp(`^${name}`)));
}

async function sortBy(column: string, direction: 'asc' | 'desc') {
  await openColumnMenu(`${column} column options`);
  fireEvent.click(await screen.findByTestId(`header-cell-content-menu-sort-${direction}`));
}

/**
 * Opens a column's "Filter by" form (the shared menu opens it after a short delay) and returns it. Query the form, not the whole page:
 * a role query over the whole page computes the role and name of every element in the grid, and made these tests slow enough to pass
 * the 20 s limit on a slow CI runner (#1906).
 */
async function openFilter(column: string, attribute: string): Promise<HTMLElement> {
  await openColumnMenu(`${column} column options`);
  fireEvent.click(await screen.findByTestId(`header-cell-content-menu-filter-${attribute}`));
  const close = await screen.findByTestId(`header-cell-content-filter-close-${attribute}`);
  return close.closest('.fui-PopoverSurface') as HTMLElement;
}

const apply = (form: HTMLElement) => fireEvent.click(within(form).getByRole('button', { name: 'Apply' }));

describe('command bar and record header (DEF-074 task 3)', () => {
  const three = () => review([line(1), flagged(2), flagged(3)]);

  it('reads top to bottom: command bar, record header, banners, totals, main area; no footer, no progress caption', async () => {
    const { container } = renderPage(mockApi(three()), { firmNeeded: true });
    await screen.findByTestId('review-title');
    const bar = screen.getByTestId('command-bar');
    const header = screen.getByTestId('record-form-header');
    const banner = screen.getByTestId('firm-first-notice');
    const totals = screen.getByLabelText('Totals');
    const main = row(1);
    const follows = (a: Element, b: Element) => (a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0;
    expect(follows(bar, header)).toBe(true);
    expect(follows(header, banner)).toBe(true);
    expect(follows(banner, totals)).toBe(true);
    expect(follows(totals, main)).toBe(true);
    expect(container.querySelector('footer')).toBeNull();
    expect(screen.queryByTestId('progress')).not.toBeInTheDocument();
  });

  it('the header: title, status badge, tracking number, and the matter, period and invoice date value-over-label', async () => {
    renderPage(mockApi(three()));
    expect(await screen.findByTestId('review-title')).toHaveTextContent('Example Firm LLP · Invoice INV-2025-78232');
    const header = screen.getByTestId('record-form-header');
    expect(within(header).getByText('In review')).toBeInTheDocument();
    expect(screen.getByTestId('record-form-header-subtitle')).toHaveTextContent('INV-2025-78232.3');
    expect(screen.getByTestId('record-form-header-field-core')).toHaveTextContent('Matter');
    expect(screen.getByTestId('core-link')).toHaveTextContent('Example matter');
    expect(screen.getByTestId('record-form-header-field-period')).toHaveTextContent('Period');
    expect(screen.getByTestId('record-form-header-field-period')).toHaveTextContent('1 Mar 2025 – 31 Mar 2025');
    expect(screen.getByTestId('record-form-header-field-invoice-date')).toHaveTextContent('1 Apr 2025');
  });

  it('commands in order, labelled with icon and text; Accept all clean counts the clean lines', async () => {
    renderPage(mockApi(three()));
    await screen.findByTestId('review-title');
    expect(commandIds()).toEqual(['accept-clean', 'correct-header', 'add-line']);
    expect(screen.getByTestId('accept-clean')).toHaveTextContent('Accept all clean lines (1)');
    expect(screen.getByTestId('correct-header')).toHaveTextContent('Correct an invoice value…');
    expect(screen.getByTestId('add-line')).toHaveTextContent('Add line…');
    expect(screen.getByTestId('record-command-bar')).toHaveAttribute('data-variant', 'labelled');
  });

  it('with ticked lines, Accept all clean gives way to Accept selected (n), Disallow selected (n) and Clear selection; clearing swaps back', async () => {
    renderPage(mockApi(three()));
    await screen.findByTestId('review-title');
    fireEvent.click(within(row(2)).getByLabelText('Select line 2'));
    fireEvent.click(within(row(3)).getByLabelText('Select line 3'));
    expect(commandIds()).toEqual(['bulk-accept', 'bulk-disallow', 'clear-selection', 'correct-header', 'add-line']);
    expect(screen.getByTestId('bulk-accept')).toHaveTextContent('Accept selected (2)…');
    expect(screen.getByTestId('bulk-disallow')).toHaveTextContent('Disallow selected (2)…');
    expect(screen.queryByTestId('accept-clean')).not.toBeInTheDocument();
    fireEvent.click(screen.getByTestId('clear-selection'));
    expect(commandIds()).toEqual(['accept-clean', 'correct-header', 'add-line']);
  });

  it('must-not-fire: access hides the commands, it never disables them (a view-only caller sees none of them in the DOM)', async () => {
    const base = three();
    renderPage(mockApi({ ...base, flags: { ...base.flags, canDecide: false } }));
    await screen.findByTestId('review-title');
    for (const id of ['accept-clean', 'correct-header', 'add-line', 'bulk-accept', 'bulk-disallow']) {
      expect(screen.queryByTestId(id)).not.toBeInTheDocument();
    }
  });

  it('a command is disabled while a write is out and does not fire; "Saving…" ends the bar; both pass when the write finishes', async () => {
    const api = mockApi(three());
    const send = api.acceptClean.getMockImplementation()!;
    let release: () => void = () => undefined;
    const gate = new Promise<void>(resolve => {
      release = resolve;
    });
    api.acceptClean.mockImplementation(async (...args: Parameters<typeof send>) => {
      await gate;
      return send(...args);
    });
    renderPage(api);
    await screen.findByTestId('review-title');
    // Must-not-fire first: idle, the command is enabled and nothing says Saving.
    expect(screen.getByTestId('correct-header')).not.toHaveAttribute('aria-disabled', 'true');
    expect(screen.queryByText('Saving…')).not.toBeInTheDocument();

    fireEvent.click(screen.getByTestId('accept-clean'));
    await waitFor(() => expect(screen.getByTestId('correct-header')).toHaveAttribute('aria-disabled', 'true'));
    expect(within(screen.getByTestId('record-command-bar')).getByText('Saving…')).toBeInTheDocument();
    expect(screen.getByTestId('accept-clean')).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByTestId('add-line')).toHaveAttribute('aria-disabled', 'true');
    fireEvent.click(screen.getByTestId('correct-header'));
    fireEvent.click(screen.getByTestId('accept-clean'));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(api.acceptClean).toHaveBeenCalledTimes(1);

    await act(async () => {
      release();
    });
    await waitFor(() => expect(screen.getByTestId('correct-header')).not.toHaveAttribute('aria-disabled', 'true'));
    expect(screen.queryByText('Saving…')).not.toBeInTheDocument();
  });

  it('the command bar slot replaces the default bar, and is given the page commands and the trailing content', async () => {
    const seen: { ids: string[]; trailing: unknown }[] = [];
    render(
      <FluentProvider theme={webLightTheme}>
        <InvoiceReviewPage
          invoiceId={INVOICE_ID}
          api={mockApi(three()) as never}
          pollIntervalMs={60_000}
          commandBar={ctx => {
            seen.push({ ids: ctx.pageActions.filter(a => a.visible).map(a => a.id), trailing: ctx.trailing });
            return <div data-testid="custom-bar">custom</div>;
          }}
        />
      </FluentProvider>
    );
    await screen.findByTestId('review-title');
    expect(screen.getByTestId('custom-bar')).toBeInTheDocument();
    expect(screen.queryByTestId('record-command-bar')).not.toBeInTheDocument();
    expect(seen[seen.length - 1].ids).toEqual(['accept-clean', 'correct-header', 'add-line']);
    expect(seen[seen.length - 1].trailing).toBeNull();
  });
});

describe('lines grid: sort (DEF-074 task 5)', () => {
  const lines = () => [
    line(1, { amount: 300, date: '2025-03-10' }),
    line(2, { amount: 900, date: '2025-03-12' }),
    line(3, { amount: 100, date: '2025-03-11' }),
  ];

  it('opens on invoice order, with no column marked sorted', async () => {
    renderPage(mockApi(review(lines())));
    await screen.findByTestId('review-title');
    expect(shownSequences()).toEqual([1, 2, 3]);
    screen.getAllByRole('columnheader').forEach(h => expect(h).not.toHaveAttribute('aria-sort'));
  });

  it('A to Z and Z to A on Amount reorder the rows and mark the column; another column replaces the sort', async () => {
    // The Amount header, read fresh each time from its own options button. A role-and-name query works out the name of every header
    // (each holds a menu button), which cost about a second per check (#1906).
    const amountHeader = () => {
      const header = screen.getByLabelText(/^Amount column options/).closest('[role="columnheader"]');
      expect(header).not.toBeNull();
      return header as HTMLElement;
    };
    renderPage(mockApi(review(lines())));
    await screen.findByTestId('review-title');
    await sortBy('Amount', 'asc');
    await waitFor(() => expect(shownSequences()).toEqual([3, 1, 2]));
    expect(amountHeader()).toHaveAttribute('aria-sort', 'ascending');
    await sortBy('Amount', 'desc');
    await waitFor(() => expect(shownSequences()).toEqual([2, 1, 3]));
    expect(amountHeader()).toHaveAttribute('aria-sort', 'descending');
    await sortBy('Date', 'asc');
    await waitFor(() => expect(shownSequences()).toEqual([1, 3, 2]));
    expect(amountHeader()).not.toHaveAttribute('aria-sort');
    // The sort moved to Date: the mark is on a header, so the negative check above is not passing on a header without the attribute.
    expect(screen.getByLabelText(/^Date column options/).closest('[role="columnheader"]')).toHaveAttribute('aria-sort', 'ascending');
  });

  it('"Next to decide" keeps invoice order, not the sort order', async () => {
    const ls = [line(1, { amount: 50 }), flagged(2, { amount: 100 }), flagged(3, { amount: 900 })];
    renderPage(mockApi(review(ls)));
    await screen.findByTestId('review-title');
    await sortBy('Amount', 'desc');
    await waitFor(() => expect(shownSequences()).toEqual([3, 2, 1]));
    // Line 3 is on top of the grid, but the first line to decide in the invoice is line 2.
    fireEvent.click(screen.getByTestId('start-first'));
    expect(await screen.findByTestId(`pane-line-${lineId(2)}`)).toBeInTheDocument();
  });

  it('columns take their own widths (Fluent applies columnSizingOptions only with resizableColumns): the tick column is narrow, Narrative is wide', async () => {
    renderPage(mockApi(review(lines())));
    await screen.findByTestId('review-title');
    const width = (name: RegExp) => parseFloat(screen.getByRole('columnheader', { name }).style.width);
    const headers = screen.getAllByRole('columnheader');
    const tick = parseFloat(headers[0].style.width);
    // Before the fix every header had no width of its own and the columns shared the grid equally (76 px each on dev).
    expect(tick).toBeGreaterThan(0);
    expect(width(/Narrative/)).toBeGreaterThan(tick * 2);
    expect(width(/Narrative/)).toBeGreaterThan(width(/Hours/));
  });

  it('the Indicators column has no sort (filter only)', async () => {
    renderPage(mockApi(review(lines())));
    await screen.findByTestId('review-title');
    await openColumnMenu('Indicators column options');
    await screen.findByTestId('header-cell-content-menu-filter-indicators');
    expect(screen.queryByTestId('header-cell-content-menu-sort-asc')).not.toBeInTheDocument();
  });
});

describe('lines grid: filters (DEF-074 task 5)', () => {
  const lines = () => [
    line(1, { narrative: 'Alpha work' }),
    flagged(2, { reviewerAdded: true, narrative: 'Beta work' }),
    line(3, { status: 'Accepted', statusLabel: 'Accepted', approvedAmount: 1125, reviewerAdded: true, narrative: 'Gamma work' }),
    flagged(4, { narrative: 'Delta work' }),
  ];

  it('Indicators filter: "Added by reviewer" is an option; the grid shows those lines, says so, and Show all restores them', async () => {
    renderPage(mockApi(review(lines())));
    await screen.findByTestId('review-title');
    const form = await openFilter('Indicators', 'indicators');
    expect(within(form).getByRole('checkbox', { name: 'Low confidence' })).toBeInTheDocument();
    expect(within(form).getByRole('checkbox', { name: 'Not on roster' })).toBeInTheDocument();
    expect(within(form).getByRole('checkbox', { name: 'AI observation' })).toBeInTheDocument();
    fireEvent.click(within(form).getByRole('checkbox', { name: 'Added by reviewer' }));
    apply(form);
    await waitFor(() => expect(shownSequences()).toEqual([2, 3]));
    expect(screen.getByTestId('showing-count')).toHaveTextContent('Showing 2 of 4');
    fireEvent.click(within(screen.getByTestId('showing-count')).getByText('Show all'));
    await waitFor(() => expect(shownSequences()).toEqual([1, 2, 3, 4]));
    expect(screen.queryByTestId('showing-count')).not.toBeInTheDocument();
  });

  it('a text filter on Narrative narrows the rows', async () => {
    renderPage(mockApi(review(lines())));
    await screen.findByTestId('review-title');
    const form = await openFilter('Narrative', 'narrative');
    fireEvent.change(within(form).getByRole('textbox'), { target: { value: 'delta' } });
    apply(form);
    await waitFor(() => expect(shownSequences()).toEqual([4]));
    expect(screen.getByTestId('showing-count')).toHaveTextContent('Showing 1 of 4');
  });

  it('the count cards and a column filter combine: the To decide card (lines 2 and 4) with a Narrative filter leaves line 4', async () => {
    renderPage(mockApi(review(lines())));
    await screen.findByTestId('review-title');
    fireEvent.click(screen.getByLabelText(/To decide, 2 lines/));
    await waitFor(() => expect(shownSequences()).toEqual([2, 4]));
    const form = await openFilter('Narrative', 'narrative');
    fireEvent.change(within(form).getByRole('textbox'), { target: { value: 'delta' } });
    apply(form);
    await waitFor(() => expect(shownSequences()).toEqual([4]));
  });

  it('a filter that shows nothing keeps the headers (so it can be cleared) and says so', async () => {
    renderPage(mockApi(review(lines())));
    await screen.findByTestId('review-title');
    const form = await openFilter('Narrative', 'narrative');
    fireEvent.change(within(form).getByRole('textbox'), { target: { value: 'no such words' } });
    apply(form);
    await waitFor(() => expect(screen.getByTestId('no-lines')).toBeInTheDocument());
    expect(shownSequences()).toEqual([]);
    expect(screen.getByRole('button', { name: /Narrative column options, filtered/ })).toBeInTheDocument();
    fireEvent.click(within(screen.getByTestId('showing-count')).getByText('Show all'));
    await waitFor(() => expect(shownSequences()).toEqual([1, 2, 3, 4]));
    expect(screen.queryByTestId('no-lines')).not.toBeInTheDocument();
  });

  it('select all ticks only the shown, decidable lines; ticks survive a filter change and the bulk label counts them all', async () => {
    renderPage(mockApi(review(lines())));
    await screen.findByTestId('review-title');
    const form = await openFilter('Indicators', 'indicators');
    fireEvent.click(within(form).getByRole('checkbox', { name: 'Added by reviewer' }));
    apply(form);
    await waitFor(() => expect(shownSequences()).toEqual([2, 3]));

    fireEvent.click(screen.getByLabelText('Select all lines that can be decided'));
    // Line 2 (flagged, shown) is ticked. Line 3 is shown but accepted (not decidable): no tick box. Lines 1 and 4 are hidden: never ticked.
    expect(within(row(2)).getByRole('checkbox')).toBeChecked();
    expect(within(row(3)).queryByRole('checkbox')).not.toBeInTheDocument();
    expect(screen.getByTestId('bulk-accept')).toHaveTextContent('Accept selected (1)…');

    fireEvent.click(within(screen.getByTestId('showing-count')).getByText('Show all'));
    await waitFor(() => expect(shownSequences()).toEqual([1, 2, 3, 4]));
    expect(within(row(2)).getByRole('checkbox')).toBeChecked();
    expect(within(row(1)).getByRole('checkbox')).not.toBeChecked();
    expect(within(row(4)).getByRole('checkbox')).not.toBeChecked();
    expect(screen.getByTestId('bulk-accept')).toHaveTextContent('Accept selected (1)…');
  });

  it('select all with a filter that hides a ticked line leaves that tick, and unticking select-all clears only the shown lines', async () => {
    renderPage(mockApi(review(lines())));
    await screen.findByTestId('review-title');
    // Tick line 4 first, then filter to the reviewer-added lines and select all there.
    fireEvent.click(within(row(4)).getByLabelText('Select line 4'));
    const form = await openFilter('Indicators', 'indicators');
    fireEvent.click(within(form).getByRole('checkbox', { name: 'Added by reviewer' }));
    apply(form);
    await waitFor(() => expect(shownSequences()).toEqual([2, 3]));
    const all = screen.getByLabelText('Select all lines that can be decided');
    fireEvent.click(all);
    expect(screen.getByTestId('bulk-accept')).toHaveTextContent('Accept selected (2)…');
    fireEvent.click(all);
    // Line 2 is cleared; line 4 (hidden by the filter) is still ticked.
    expect(screen.getByTestId('bulk-accept')).toHaveTextContent('Accept selected (1)…');
  });
});

describe('lines grid: header menus follow the theme (DEF-074 task 5, dark mode)', () => {
  const providerBackground = (el: HTMLElement) =>
    getComputedStyle(el.closest('.fui-FluentProvider') as HTMLElement).getPropertyValue('--colorNeutralBackground1');

  it('must-fire: given the dark theme, the sort menu is wrapped in a dark provider', async () => {
    renderPage(mockApi(review([line(1)])), { theme: webDarkTheme });
    await screen.findByTestId('review-title');
    await openColumnMenu('Amount column options');
    const item = await screen.findByTestId('header-cell-content-menu-sort-asc');
    expect(providerBackground(item)).toBe(webDarkTheme.colorNeutralBackground1);
  });

  it('control: without the theme prop the shared menu falls back to the light theme under a dark page (why the page passes the theme down)', async () => {
    renderPage(mockApi(review([line(1)])), { theme: webDarkTheme, passTheme: false });
    await screen.findByTestId('review-title');
    await openColumnMenu('Amount column options');
    const item = await screen.findByTestId('header-cell-content-menu-sort-asc');
    expect(providerBackground(item)).toBe(webLightTheme.colorNeutralBackground1);
  });

  it('must-not-fire: the light theme leaves the menu light', async () => {
    renderPage(mockApi(review([line(1)])), { theme: webLightTheme });
    await screen.findByTestId('review-title');
    await openColumnMenu('Amount column options');
    const item = await screen.findByTestId('header-cell-content-menu-sort-asc');
    expect(providerBackground(item)).toBe(webLightTheme.colorNeutralBackground1);
  });
});
