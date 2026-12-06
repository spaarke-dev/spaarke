/**
 * Invoice Review right pane (owner 2026-11-30): a hide / show button for the row details, and an up / down divider between the row details
 * and the document. The page runs for real on the kit's fake API; the divider's clamping is unit-tested on `clampStackedRatio`.
 * jsdom measures every box as 0 px tall, so key moves here run through the unmeasured bounds (10-90 %).
 */
import '@testing-library/jest-dom';
import { fireEvent, render, screen, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { InvoiceReviewPage } from '../components/InvoiceReviewPage';
import { clampStackedRatio } from '../components/useStackedSplit';
import { INVOICE_ID, flagged, line, lineId, mockApi, review } from './testKit';

function renderPage() {
  return render(
    <FluentProvider theme={webLightTheme}>
      <InvoiceReviewPage invoiceId={INVOICE_ID} api={mockApi(review([line(1), flagged(2)])) as never} pollIntervalMs={60_000} theme={webLightTheme} />
    </FluentProvider>
  );
}

const SPLIT_KEY = 'sprk-invoice-review-pane-split';
// jsdom normalises the CSS value ("50.0%" reads back "50%"): compare the number.
const topBasis = () => parseFloat(screen.getByTestId('row-details-top').style.flexBasis);
const divider = () => screen.getByRole('separator', { name: 'Resize row details and document' });
// The divider as a handle to press, move or drag: found by its aria-label (a role query over the whole page computes the role of every
// match, which is slow, #1906). What it does is asserted on the pane's size.
const dividerHandle = () => screen.getByLabelText('Resize row details and document');
const pane = () => screen.getByTestId('row-details-pane');

beforeEach(() => {
  window.localStorage.clear();
});

describe('hide and show the row details pane', () => {
  it('the hide button sits in the pane header after the tabs; hiding hides the pane and both dividers and focuses Show', async () => {
    renderPage();
    await screen.findByTestId('review-title');
    const hide = screen.getByRole('button', { name: 'Hide row details' });
    expect(pane()).toContainElement(hide);
    const reviewTab = within(pane()).getByRole('tab', { name: 'Review' });
    expect(reviewTab.compareDocumentPosition(hide) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(screen.getByRole('separator', { name: 'Resize panels' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Show row details' })).not.toBeInTheDocument();

    hide.focus();
    fireEvent.click(hide);

    expect(pane()).not.toBeVisible();
    expect(screen.queryByRole('separator', { name: 'Resize panels' })).not.toBeInTheDocument();
    expect(screen.queryByRole('separator', { name: 'Resize row details and document' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Show row details' })).toHaveFocus();
  });

  it('hiding keeps an unsaved decision: the reason typed is still there when the pane is shown again', async () => {
    renderPage();
    await screen.findByTestId('review-title');
    fireEvent.click(screen.getByTestId(`line-row-${lineId(2)}`));
    const linePane = await screen.findByTestId(`pane-line-${lineId(2)}`);
    fireEvent.click(within(linePane).getByRole('radio', { name: 'Disallow' }));
    fireEvent.change(within(linePane).getByLabelText('Reason for line 2'), { target: { value: 'Duplicate of line 1' } });

    // Handles to press: found by test id (a role query over the whole page is slow, #1906); the pane's visibility and the focus assert the outcome.
    fireEvent.click(screen.getByTestId('hide-row-details'));
    fireEvent.click(screen.getByTestId('show-row-details'));

    expect(pane()).toBeVisible();
    expect(screen.getByLabelText('Reason for line 2')).toHaveValue('Duplicate of line 1');
    expect(within(pane()).getByRole('button', { name: 'Hide row details' })).toHaveFocus();
  });

  it('the hidden state is remembered for the next open, and Show brings the pane back', async () => {
    const first = renderPage();
    await screen.findByTestId('review-title');
    fireEvent.click(screen.getByTestId('hide-row-details'));
    first.unmount();

    renderPage();
    await screen.findByTestId('review-title');
    expect(pane()).not.toBeVisible();
    fireEvent.click(screen.getByTestId('show-row-details'));
    expect(pane()).toBeVisible();
    expect(screen.queryByRole('button', { name: 'Show row details' })).not.toBeInTheDocument();
  });
});

describe('the row details / document divider', () => {
  it('starts at half, moves with ArrowDown / ArrowUp, resets on Enter and double-click, and is remembered', async () => {
    const first = renderPage();
    await screen.findByTestId('review-title');
    expect(divider()).toHaveAttribute('aria-orientation', 'horizontal');
    expect(topBasis()).toBe(50);

    fireEvent.keyDown(dividerHandle(), { key: 'ArrowDown' });
    fireEvent.keyDown(dividerHandle(), { key: 'ArrowDown' });
    expect(topBasis()).toBe(60);
    expect(divider()).toHaveAttribute('aria-valuenow', '60');
    fireEvent.keyDown(dividerHandle(), { key: 'ArrowUp' });
    expect(topBasis()).toBe(55);
    expect(window.localStorage.getItem(SPLIT_KEY)).toBe('0.55');

    first.unmount();
    renderPage();
    await screen.findByTestId('review-title');
    expect(topBasis()).toBe(55);

    fireEvent.keyDown(dividerHandle(), { key: 'Enter' });
    expect(topBasis()).toBe(50);
    fireEvent.keyDown(dividerHandle(), { key: 'End' });
    expect(topBasis()).toBe(90);
    fireEvent.keyDown(dividerHandle(), { key: 'Home' });
    expect(topBasis()).toBe(10);
    fireEvent.doubleClick(dividerHandle());
    expect(topBasis()).toBe(50);
  });

  it('ignores other keys and a stored value that is not a share', async () => {
    window.localStorage.setItem(SPLIT_KEY, '7');
    renderPage();
    await screen.findByTestId('review-title');
    expect(topBasis()).toBe(50);
    fireEvent.keyDown(dividerHandle(), { key: 'ArrowLeft' });
    fireEvent.keyDown(dividerHandle(), { key: 'a' });
    expect(topBasis()).toBe(50);
  });

  it('dragging follows the pointer inside the measured minimums, then gives the cursor back on mouseup', async () => {
    renderPage();
    await screen.findByTestId('review-title');
    // The pane body (the divider's parent) measured as a 600 px column starting at the top of the page.
    const body = dividerHandle().parentElement!;
    jest.spyOn(body, 'getBoundingClientRect').mockReturnValue({ top: 0, height: 600, bottom: 600, left: 0, right: 400, width: 400, x: 0, y: 0, toJSON: () => ({}) });

    fireEvent.mouseDown(dividerHandle());
    expect(document.body.style.cursor).toBe('row-resize');
    fireEvent.mouseMove(document, { clientY: 240 });
    expect(topBasis()).toBe(40);
    fireEvent.mouseMove(document, { clientY: 30 });
    expect(topBasis()).toBe(20); // 120 px of 600 for the row details
    fireEvent.mouseMove(document, { clientY: 590 });
    expect(topBasis()).toBeCloseTo((1 - 160 / 600) * 100, 0); // 160 px kept for the document
    fireEvent.mouseUp(document);
    expect(document.body.style.cursor).toBe('');
    expect(document.body.style.userSelect).toBe('');
    fireEvent.mouseMove(document, { clientY: 300 });
    expect(topBasis()).toBeCloseTo((1 - 160 / 600) * 100, 0); // no longer dragging
  });

  it('a stored sliver (saved in a short window) opens at the 10 % bound, not as a sliver', async () => {
    window.localStorage.setItem(SPLIT_KEY, '0.03');
    renderPage();
    await screen.findByTestId('review-title');
    expect(topBasis()).toBe(10);
  });
});

describe('clampStackedRatio', () => {
  it('keeps the top at least minTop and the bottom at least minBottom', () => {
    expect(clampStackedRatio(0.05, 600, 120, 160)).toBeCloseTo(0.2);
    expect(clampStackedRatio(0.95, 600, 120, 160)).toBeCloseTo(1 - 160 / 600);
    expect(clampStackedRatio(0.5, 600, 120, 160)).toBe(0.5);
  });

  it('in a tall column the 10-90 % bounds still hold', () => {
    expect(clampStackedRatio(0.02, 3000, 120, 160)).toBe(0.1);
    expect(clampStackedRatio(0.99, 3000, 120, 160)).toBe(0.9);
  });

  it('a column too short for both minimums, or not measured, keeps the requested share inside 10-90 %', () => {
    expect(clampStackedRatio(0.3, 200, 120, 160)).toBe(0.3);
    expect(clampStackedRatio(0.03, 200, 120, 160)).toBe(0.1);
    expect(clampStackedRatio(1.4, 0, 120, 160)).toBe(0.9);
    expect(clampStackedRatio(-0.2, 0, 120, 160)).toBe(0.1);
  });
});
