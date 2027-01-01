/**
 * DocketReviewQueueWidget (spaarke-rules-engine-r1 task 600, FR-36, NFR-13): the queue, its card and the administrators' list over the
 * review queue routes' own client and a fake BFF, and the host's wiring to Xrm and the pane event bus.
 *
 * Pinned: red items show who reviews them; a feature that is off says so and is never an empty list; a user who is not internal sees
 * that sentence and nothing else; missing suggestions are said without a number; the list reads on by continuation and an expired one
 * starts at page one by itself once; a row changes only from what the server answered; while a decision is being sent there is no way
 * out, and a decision answered after the view had gone is said in the list; a typed correction is not dropped without asking; the
 * administrators' view exists only when its route lets the person in, says when it is not available, and is read again after a
 * decision; every row and action is reachable with the keyboard.
 */
import '@testing-library/jest-dom';
import * as React from 'react';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webDarkTheme, webLightTheme } from '@fluentui/react-components';
import {
  BFF,
  CANDIDATE,
  COLLEAGUE,
  EMAIL,
  ME,
  RED_CANDIDATE,
  RIGHT,
  VERSION,
  card,
  disposition,
  fakeBff,
  fakeWebApi,
  hostOf,
  item,
  page,
  problem,
  redItem,
  stubResizeObserver,
  type Reply,
} from './DocketReviewQueueWidget.fixtures';

let mockFetch: jest.Mock;
jest.mock('../../../providers/useAiSession', () => ({
  __esModule: true,
  useAiSession: () => ({ authenticatedFetch: mockFetch, bffBaseUrl: 'https://bff.example' }),
}));

import { DocketReviewQueueWidgetView } from '../DocketReviewQueueWidgetView';
import { DocketReviewQueueWidget } from '../DocketReviewQueueWidget';
import { forgetAllDrafts } from '../DocketReviewQueueWidgetDrafts';
import { forgetAllNotSaved } from '../DocketReviewQueueWidgetNotSaved';
import { PaneEventBus } from '../../../events/PaneEventBus';
import { PaneEventBusProvider } from '../../../events/PaneEventBusContext';
import type { ReviewHost } from '../DocketReviewCard';

/** jsdom has no IntersectionObserver: the stub lets a test bring the end of the list into view. */
let observers: Array<{ callback: IntersectionObserverCallback; live: boolean }> = [];
beforeAll(() => {
  stubResizeObserver();
  (global as unknown as { IntersectionObserver: unknown }).IntersectionObserver = class {
    private readonly entry: { callback: IntersectionObserverCallback; live: boolean };
    constructor(callback: IntersectionObserverCallback) {
      this.entry = { callback, live: true };
      observers.push(this.entry);
    }
    observe() {}
    unobserve() {}
    disconnect() {
      this.entry.live = false;
    }
  };
});
const scrollToEnd = async () => {
  await act(async () => {
    for (const o of observers.filter(x => x.live)) {
      o.callback([{ isIntersecting: true } as IntersectionObserverEntry], {} as IntersectionObserver);
    }
  });
};

beforeEach(() => {
  observers = [];
  forgetAllNotSaved();
  forgetAllDrafts();
  jest.spyOn(console, 'warn').mockImplementation(() => {});
});
afterEach(() => {
  jest.restoreAllMocks();
  delete (window as unknown as { Xrm?: unknown }).Xrm;
});

const QUEUE = 'GET ';
const ATTENTION = 'GET /attention';

function setup(
  routes: Record<string, Reply | Reply[]>,
  overrides: Partial<ReviewHost> = {},
  Around: React.ElementType = React.Fragment
) {
  const bff = fakeBff(routes);
  const host = hostOf(bff, overrides);
  const view = render(
    <Around>
      <FluentProvider theme={webLightTheme}>
        <DocketReviewQueueWidgetView host={host} />
      </FluentProvider>
    </Around>
  );
  return { bff, host, ...view };
}

/** A request held until `release` is called. */
function held() {
  let letGo = () => {};
  const wait = new Promise<void>(resolve => (letGo = resolve));
  return { wait, release: () => act(async () => letGo()) };
}

const rows = () => screen.queryAllByTestId('docket-review-row');
const queueReads = (bff: ReturnType<typeof fakeBff>) => bff.calls('GET', '');
const click = async (element: HTMLElement) => {
  await act(async () => {
    fireEvent.click(element);
  });
};
const openRow = async (index = 0) => click(within(rows()[index]).getByRole('button'));

describe('the queue', () => {
  it('shows red items with who reviews them', async () => {
    setup({
      [QUEUE]: {
        body: page([
          redItem(),
          redItem({ candidateId: CANDIDATE, ownerId: COLLEAGUE, needsOwner: false, ageDays: 1, channels: ['Email'] }),
        ]),
      },
    });
    await waitFor(() => expect(rows()).toHaveLength(2));

    expect(within(rows()[0]).getByText('Red')).toBeInTheDocument();
    expect(within(rows()[0]).getByText('Needs a reviewer')).toBeInTheDocument();
    expect(rows()[0]).toHaveTextContent('Office feed');
    expect(rows()[0]).toHaveTextContent('26 days old');
    expect(await within(rows()[1]).findByText('Reviewer: Casey Colleague')).toBeInTheDocument();
    expect(await within(rows()[1]).findByText('P-100 Widget patent')).toBeInTheDocument();
    expect(within(rows()[1]).getByText('Non-final Office Action mailed')).toBeInTheDocument();
    expect(rows()[1]).toHaveTextContent('1 day old');
  });

  it('says "Not finished" on the row of a confirmation that is not finished', async () => {
    setup({ [QUEUE]: { body: page([item({ status: 'finishing' })]) } });
    await waitFor(() => expect(rows()).toHaveLength(1));
    expect(rows()[0]).toHaveTextContent('Not finished');
    expect(rows()[0]).not.toHaveTextContent('Being recorded');
  });

  it('says nothing is waiting only after it was read', async () => {
    let release = () => {};
    const wait = new Promise<void>(resolve => (release = resolve));
    setup({ [QUEUE]: { body: page([]), wait } });
    expect(screen.queryByText('No suggestions are waiting.')).not.toBeInTheDocument();
    await act(async () => release());
    expect(await screen.findByText('No suggestions are waiting.')).toBeInTheDocument();
  });

  it('says that nothing is waiting only where nothing may be missing, else only the note', async () => {
    const empty = 'No suggestions are waiting.';
    const note = 'Some suggestions could not be checked and may be missing.';

    const complete = setup({ [QUEUE]: { body: page([]) } });
    expect(await screen.findByText(empty)).toBeInTheDocument();
    expect(screen.queryByText(note)).not.toBeInTheDocument();
    complete.unmount();

    setup({ [QUEUE]: { body: page([], { incomplete: true }) } });
    expect(await screen.findByText(note)).toBeInTheDocument();
    expect(screen.queryByText(empty)).not.toBeInTheDocument();
  });

  it('says that nothing matches the filters only where nothing may be missing, else only the note', async () => {
    const noMatch = 'No suggestions match these filters.';
    const note = 'Some suggestions could not be checked and may be missing.';
    const filterByBand = () =>
      act(async () => {
        fireEvent.change(screen.getByLabelText('Band'), { target: { value: 'red' } });
      });

    const complete = setup({ [QUEUE]: { body: page([]) } });
    await screen.findByText('No suggestions are waiting.');
    await filterByBand();
    expect(await screen.findByText(noMatch)).toBeInTheDocument();
    complete.unmount();

    const { bff } = setup({ [QUEUE]: { body: page([], { incomplete: true }) } });
    await screen.findByText(note);
    await filterByBand();
    await waitFor(() => expect(queueReads(bff)).toHaveLength(2));
    expect(await screen.findByText(note)).toBeInTheDocument();
    expect(screen.queryByText(noMatch)).not.toBeInTheDocument();
  });

  it('says the feature is not available here, not an empty list', async () => {
    setup({ [QUEUE]: problem(503, 'rules.candidate.unavailable') });
    expect(
      await screen.findByText('The review queue is not available in this environment right now.')
    ).toBeInTheDocument();
    expect(screen.queryByText('No suggestions are waiting.')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
  });

  it('shows a user who is not internal that sentence and nothing else', async () => {
    setup({
      [QUEUE]: {
        status: 403,
        body: { title: 'Forbidden', status: 403, reasonCode: 'sdap.access.deny.internal_callers_only' },
      },
    });
    expect(await screen.findByText('Only internal users can use this.')).toBeInTheDocument();
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
    expect(screen.queryByRole('form', { name: 'Filters' })).not.toBeInTheDocument();
  });

  it('offers to read again when the list could not be read', async () => {
    const { bff } = setup({ [QUEUE]: [{ network: true }, { body: page([item()]) }] });
    await click(await screen.findByRole('button', { name: 'Try again' }));
    await waitFor(() => expect(rows()).toHaveLength(1));
    expect(queueReads(bff)).toHaveLength(2);
  });

  it('says that some suggestions may be missing, without a number, and keeps saying it', async () => {
    setup({
      [QUEUE]: [{ body: page([item()], { incomplete: true, continuation: 'next' }) }, { body: page([redItem()]) }],
    });
    const note = await screen.findByText('Some suggestions could not be checked and may be missing.');
    expect(note.textContent).not.toMatch(/\d/);
    await scrollToEnd();
    await waitFor(() => expect(rows()).toHaveLength(2));
    expect(screen.getByText('Some suggestions could not be checked and may be missing.')).toBeInTheDocument();
  });

  it('asks the server with the filters, and narrows to those that need a reviewer itself', async () => {
    const { bff } = setup({
      [QUEUE]: { body: page([item(), redItem({ ownerId: COLLEAGUE, needsOwner: false })]) },
    });
    await waitFor(() => expect(rows()).toHaveLength(2));

    await act(async () => {
      fireEvent.change(screen.getByLabelText('Band'), { target: { value: 'red' } });
    });
    await act(async () => {
      fireEvent.change(screen.getByLabelText('Reviewer'), { target: { value: 'me' } });
    });
    fireEvent.change(screen.getByLabelText('Office'), { target: { value: 'us' } });
    fireEvent.change(screen.getByLabelText('Minimum age in days'), { target: { value: '30' } });
    await click(screen.getByRole('button', { name: 'Apply' }));

    const last = queueReads(bff)[queueReads(bff).length - 1].query;
    expect(Object.fromEntries(last)).toEqual({ band: 'red', ownerId: ME, office: 'US', minAgeDays: '30' });

    const before = queueReads(bff).length;
    await act(async () => {
      fireEvent.change(screen.getByLabelText('Reviewer'), { target: { value: 'none' } });
    });
    await waitFor(() => expect(rows()).toHaveLength(1));
    expect(rows()[0]).toHaveTextContent('Needs a reviewer');
    expect(queueReads(bff).length).toBeLessThanOrEqual(before + 1);
    expect(queueReads(bff)[queueReads(bff).length - 1].query.has('ownerId')).toBe(false);
  });

  it('does not send a filter that is not valid', async () => {
    const { bff } = setup({ [QUEUE]: { body: page([]) } });
    await screen.findByText('No suggestions are waiting.');
    fireEvent.change(screen.getByLabelText('Office'), { target: { value: 'u1' } });
    await click(screen.getByRole('button', { name: 'Apply' }));
    expect(screen.getByText('Enter two letters.')).toBeInTheDocument();
    expect(queueReads(bff)).toHaveLength(1);
  });

  it('reads on by continuation when the end comes into view, also after a short page', async () => {
    const { bff } = setup({
      [QUEUE]: [{ body: page([], { continuation: 'c1' }) }, { body: page([item()]) }],
    });
    await screen.findByTestId('docket-review-more');
    expect(screen.queryByText('No suggestions are waiting.')).not.toBeInTheDocument();
    await scrollToEnd();
    await waitFor(() => expect(rows()).toHaveLength(1));
    expect(queueReads(bff)[1].query.get('continuation')).toBe('c1');
    expect(screen.queryByTestId('docket-review-more')).not.toBeInTheDocument();
  });

  it('starts at page one when the list has expired', async () => {
    const { bff } = setup({
      [QUEUE]: [
        { body: page([item()], { continuation: 'c1' }) },
        problem(400, 'rules.review.invalid_continuation'),
        { body: page([redItem()]) },
      ],
    });
    await screen.findByTestId('docket-review-more');
    await scrollToEnd();
    expect(await screen.findByText('This list has expired. It was read again from the start.')).toBeInTheDocument();
    await waitFor(() => expect(rows()).toHaveLength(1));
    expect(queueReads(bff)).toHaveLength(3);
    expect(queueReads(bff)[2].query.has('continuation')).toBe(false);
  });

  it('starts an expired list by itself once, and asks when it expires again', async () => {
    const expired = problem(400, 'rules.review.invalid_continuation');
    const first = { body: page([item()], { continuation: 'c1' }) };
    const { bff } = setup({ [QUEUE]: [first, expired, first, expired, { body: page([redItem()]) }] });
    await screen.findByTestId('docket-review-more');
    await scrollToEnd();
    await screen.findByText('This list has expired. It was read again from the start.');
    await screen.findByTestId('docket-review-more');
    await scrollToEnd();
    await scrollToEnd();

    expect(queueReads(bff)).toHaveLength(4);
    expect(screen.getByText('This list has expired.')).toBeInTheDocument();
    await click(screen.getByRole('button', { name: 'Read again from the start' }));
    await waitFor(() => expect(queueReads(bff)).toHaveLength(5));
    expect(queueReads(bff)[4].query.has('continuation')).toBe(false);
    await waitFor(() => expect(rows()).toHaveLength(1));
  });

  it('keeps what was read and asks again only on request when a later page fails', async () => {
    const { bff } = setup({
      [QUEUE]: [{ body: page([item()], { continuation: 'c1' }) }, { network: true }, { body: page([redItem()]) }],
    });
    await screen.findByTestId('docket-review-more');
    await scrollToEnd();
    const again = await screen.findByRole('button', { name: 'Try again' });
    await scrollToEnd();
    expect(queueReads(bff)).toHaveLength(2);
    expect(rows()).toHaveLength(1);
    await click(again);
    await waitFor(() => expect(rows()).toHaveLength(2));
  });
});

describe('the queue and the card', () => {
  const ONE = `/${CANDIDATE}`;

  it('drops the row once the server has taken the decision, and returns focus to the list', async () => {
    const { bff } = setup({
      [QUEUE]: { body: page([item(), redItem()]) },
      // The card cannot be read after the decision, so the row goes on the decision alone.
      [`GET ${ONE}`]: [{ body: card() }, problem(503, 'rules.candidate.unavailable')],
      [`POST ${ONE}/confirm`]: { body: disposition() },
    });
    await waitFor(() => expect(rows()).toHaveLength(2));
    await openRow();
    expect(screen.getByRole('button', { name: 'Back to the list' })).toHaveFocus();
    await click(await screen.findByRole('button', { name: 'Confirm' }));
    await click(screen.getByRole('button', { name: 'Back to the list' }));

    expect(rows()).toHaveLength(1);
    expect(rows()[0]).toHaveTextContent('Red');
    expect(queueReads(bff)).toHaveLength(1);
  });

  it('leaves the row as it was when the decision failed, and returns focus to it', async () => {
    setup({
      [QUEUE]: { body: page([item()]) },
      [`GET ${ONE}`]: { body: card() },
      [`POST ${ONE}/dismiss`]: problem(409, 'rules.candidate.conflict'),
    });
    await waitFor(() => expect(rows()).toHaveLength(1));
    await openRow();
    await click(await screen.findByRole('button', { name: 'Dismiss' }));
    await click(screen.getByRole('button', { name: 'Dismiss suggestion' }));
    expect(screen.getByTestId('docket-review-notice')).toHaveTextContent('Someone changed this in the meantime.');
    await click(screen.getByRole('button', { name: 'Back to the list' }));
    expect(rows()).toHaveLength(1);
    expect(within(rows()[0]).getByRole('button')).toHaveFocus();
  });

  it('shows on the row the reviewer the card was read with', async () => {
    setup({
      [QUEUE]: { body: page([item()]) },
      [`GET ${ONE}`]: [
        { body: card() },
        { body: card({ reviewerState: 'assigned' }, { ownerId: ME, needsOwner: false }) },
      ],
      [`POST ${ONE}/reassign`]: { body: disposition({ status: 'open', ownerId: ME, actionEventId: null }) },
    });
    await waitFor(() => expect(rows()).toHaveLength(1));
    await openRow();
    await click(await screen.findByRole('button', { name: 'Assign to me' }));
    await click(screen.getByRole('button', { name: 'Back to the list' }));
    expect(await within(rows()[0]).findByText('Reviewer: Robin Reader')).toBeInTheDocument();
  });

  it('does not say on the row that a reviewer is needed when the card could not check', async () => {
    setup({
      [QUEUE]: { body: page([item()]) },
      [`GET ${ONE}`]: { body: card({ reviewerState: 'unknown' }) },
    });
    await waitFor(() => expect(rows()).toHaveLength(1));
    await openRow();
    await screen.findByRole('article');
    await click(screen.getByRole('button', { name: 'Back to the list' }));
    expect(rows()).toHaveLength(1);
    expect(within(rows()[0]).queryByText('Needs a reviewer')).not.toBeInTheDocument();
  });

  it('drops a row whose suggestion turns out to be decided or gone', async () => {
    setup({
      [QUEUE]: { body: page([item(), redItem()]) },
      [`GET ${ONE}`]: { body: card({}, { status: 'dismissed' }) },
      [`GET /${RED_CANDIDATE}`]: problem(404, 'sdap.access.deny.record_unavailable'),
    });
    await waitFor(() => expect(rows()).toHaveLength(2));
    await openRow();
    await screen.findByRole('article');
    await click(screen.getByRole('button', { name: 'Back to the list' }));
    expect(rows()).toHaveLength(1);
    await openRow();
    expect(await screen.findByText('This suggestion is not available.')).toBeInTheDocument();
    await click(screen.getByRole('button', { name: 'Back to the list' }));
    expect(rows()).toHaveLength(0);
  });

  const backButton = () => screen.getByRole('button', { name: 'Back to the list' });

  it('offers no way out while a decision is being sent', async () => {
    const { wait, release } = held();
    const onEscape = jest.fn();
    const bff = fakeBff({
      [QUEUE]: { body: page([item()]) },
      [`GET ${ONE}`]: { body: card() },
      [`POST ${ONE}/confirm`]: { body: disposition(), wait },
    });
    render(
      <FluentProvider theme={webLightTheme}>
        <div onKeyDown={onEscape}>
          <DocketReviewQueueWidgetView host={hostOf(bff)} />
        </div>
      </FluentProvider>
    );
    await waitFor(() => expect(rows()).toHaveLength(1));
    await openRow();
    const confirm = await screen.findByRole('button', { name: 'Confirm' });
    await click(confirm);

    expect(backButton()).toHaveAttribute('aria-disabled', 'true');
    await click(backButton());
    expect(screen.getByRole('article')).toBeInTheDocument();
    fireEvent.keyDown(confirm, { key: 'Escape' });
    expect(onEscape).not.toHaveBeenCalled();

    await release();
    expect(backButton()).not.toHaveAttribute('aria-disabled', 'true');
    fireEvent.keyDown(backButton(), { key: 'Escape' });
    expect(onEscape).toHaveBeenCalledTimes(1);
    await click(backButton());
    expect(screen.queryByRole('article')).not.toBeInTheDocument();
  });

  it('says in the list that a decision was not taken when the view had gone before the answer', async () => {
    const { wait, release } = held();
    const routes = {
      [QUEUE]: { body: page([item()]) },
      [`GET ${ONE}`]: { body: card() },
      [`POST ${ONE}/confirm`]: { ...problem(409, 'rules.candidate.conflict'), wait },
    };
    const first = setup(routes);
    await waitFor(() => expect(rows()).toHaveLength(1));
    await openRow();
    await click(await screen.findByRole('button', { name: 'Confirm' }));
    first.unmount();
    await release();

    setup(routes);
    const said = await screen.findByTestId('docket-review-not-saved');
    expect(said).toHaveTextContent('Someone changed this in the meantime.');
    expect(await within(said).findByText('Non-final Office Action mailed, P-100 Widget patent')).toBeInTheDocument();
    await click(within(said).getByRole('button', { name: 'Close message' }));
    expect(screen.queryByTestId('docket-review-not-saved')).not.toBeInTheDocument();
  });

  it('asks before Back drops a typed correction', async () => {
    setup({ [QUEUE]: { body: page([item()]) }, [`GET ${ONE}`]: { body: card() } });
    await waitFor(() => expect(rows()).toHaveLength(1));
    await openRow();
    await click(await screen.findByRole('button', { name: 'Correct' }));
    fireEvent.change(screen.getByLabelText('Office date'), { target: { value: '2026-12-03' } });

    await click(backButton());
    expect(screen.getByRole('alertdialog')).toHaveTextContent('Drop what you typed?');
    await click(screen.getByRole('button', { name: 'Keep typing' }));
    expect(screen.getByLabelText('Office date')).toHaveValue('2026-12-03');

    await click(backButton());
    await click(screen.getByRole('button', { name: 'Leave without saving' }));
    expect(screen.queryByRole('article')).not.toBeInTheDocument();
    await waitFor(() => expect(within(rows()[0]).getByRole('button')).toHaveFocus());
  });

  describe('a typed correction, after the view was off the page', () => {
    const typeDate = async (routes: Record<string, Reply | Reply[]>) => {
      const first = setup(routes);
      await waitFor(() => expect(rows()).toHaveLength(1));
      await openRow();
      await click(await screen.findByRole('button', { name: 'Correct' }));
      fireEvent.change(screen.getByLabelText('Office date'), { target: { value: '2026-12-03' } });
      return first;
    };
    const plain = { [QUEUE]: { body: page([item()]) }, [`GET ${ONE}`]: { body: card() } };
    const save = () => click(screen.getByRole('button', { name: 'Save correction and record' }));

    it.each([
      ['', React.Fragment],
      [' (effects run twice)', React.StrictMode],
    ])('is there again, takes no focus, and is still asked about before it is dropped%s', async (_, around) => {
      (await typeDate(plain)).unmount();

      const second = setup(plain, {}, around);
      expect(await screen.findByLabelText('Office date')).toHaveValue('2026-12-03');
      expect(document.body).toHaveFocus();
      await click(backButton());
      expect(screen.getByRole('alertdialog')).toHaveTextContent('Drop what you typed?');
      await click(screen.getByRole('button', { name: 'Leave without saving' }));
      second.unmount();

      setup(plain);
      await waitFor(() => expect(rows()).toHaveLength(1));
      expect(screen.queryByRole('article')).not.toBeInTheDocument();
    });

    it('shows only what the person changed when it can no longer be edited', async () => {
      const fact = (name: string, value: string | null, valueState = 'shown') => ({
        name,
        value,
        valueState,
        grounding: null,
      });
      const before = card({ facts: [fact('assetNumber', '7654321'), fact('kindCode', 'B9')] });
      const after = card({ facts: [fact('assetNumber', '7654321'), fact('kindCode', null, 'withheld')] });
      const routes = (now: unknown) => ({ [QUEUE]: { body: page([item()]) }, [`GET ${ONE}`]: { body: now } });
      const first = setup(routes(before));
      await waitFor(() => expect(rows()).toHaveLength(1));
      await openRow();
      await click(await screen.findByRole('button', { name: 'Correct' }));
      expect(screen.getByDisplayValue('B9')).toBeInTheDocument();
      fireEvent.change(screen.getByDisplayValue('7654321'), { target: { value: '7654322' } });
      first.unmount();

      const { container } = setup(routes(after));
      expect(await screen.findByDisplayValue('7654322')).toHaveAttribute('readonly');
      expect(screen.queryByDisplayValue('B9')).not.toBeInTheDocument();
      expect(container).not.toHaveTextContent('B9');
      expect(within(screen.getByRole('form', { name: 'Correction' })).getAllByRole('textbox')).toHaveLength(1);
    });

    it('is not there when the person had put the first values back', async () => {
      const first = await typeDate(plain);
      fireEvent.change(screen.getByLabelText('Office date'), { target: { value: '2026-12-01' } });
      first.unmount();

      setup(plain);
      await waitFor(() => expect(rows()).toHaveLength(1));
    });

    it('is not there once it was saved, also when the answer came later', async () => {
      const { wait, release } = held();
      const routes = { ...plain, [`POST ${ONE}/correct`]: { body: disposition({ status: 'corrected' }), wait } };
      const first = await typeDate(routes);
      await save();
      first.unmount();
      await release();

      setup(routes);
      await waitFor(() => expect(rows()).toHaveLength(1));
      await openRow();
      await screen.findByRole('article');
      expect(screen.queryByLabelText('Office date')).not.toBeInTheDocument();
    });

    it('is there again, with the message, when it was not saved', async () => {
      const { wait, release } = held();
      const routes = { ...plain, [`POST ${ONE}/correct`]: { ...problem(503, 'x'), wait } };
      const first = await typeDate(routes);
      await save();
      first.unmount();
      await release();

      setup(routes);
      expect(await screen.findByTestId('docket-review-not-saved')).toBeInTheDocument();
      expect(await screen.findByLabelText('Office date')).toHaveValue('2026-12-03');
    });

    it.each([
      ['saved', { body: disposition({ status: 'corrected' }) }, 'corrected', 0],
      ['refused', problem(503, 'x'), 'open', 1],
    ] as const)(
      'is read-only while its save still runs, and is shown as it ended: %s',
      async (_, reply, status, left) => {
        const { wait, release } = held();
        const routes = {
          [QUEUE]: { body: page([item()]) },
          [`GET ${ONE}`]: [{ body: card() }, { body: card() }, { body: card({}, { status }) }],
          [`POST ${ONE}/correct`]: { ...reply, wait },
        };
        const { bff, unmount } = await typeDate(routes);
        await save();
        unmount();

        render(
          <FluentProvider theme={webLightTheme}>
            <DocketReviewQueueWidgetView host={hostOf(bff)} />
          </FluentProvider>
        );
        await waitFor(() => expect(rows()).toHaveLength(1));
        await openRow();
        expect(await screen.findByLabelText('Office date')).toHaveAttribute('readonly');
        expect(screen.getByText('Saving...')).toBeInTheDocument();
        await save();
        expect(bff.calls('POST', `${ONE}/correct`)).toHaveLength(1);

        await release();
        await waitFor(() => expect(screen.queryByText('Saving...')).not.toBeInTheDocument());
        expect(screen.queryAllByLabelText('Office date')).toHaveLength(left);
        expect(screen.queryAllByTestId('docket-review-not-saved')).toHaveLength(left);
        await click(backButton());
        expect(screen.queryAllByRole('alertdialog')).toHaveLength(left);
      }
    );

    it('comes back with the message of another decision that was not taken, until a later one is', async () => {
      const { wait, release } = held();
      const first = await typeDate({ ...plain, [`POST ${ONE}/reassign`]: { ...problem(503, 'x'), wait } });
      await click(screen.getByRole('button', { name: 'Assign to me' }));
      first.unmount();
      await release();

      setup({ ...plain, [`POST ${ONE}/correct`]: { body: disposition({ status: 'corrected' }) } });
      expect(await screen.findByLabelText('Office date')).toHaveValue('2026-12-03');
      expect(screen.getByTestId('docket-review-not-saved')).toBeInTheDocument();
      await save();
      expect(screen.queryByTestId('docket-review-not-saved')).not.toBeInTheDocument();
    });

    it('is there again after a save that failed on screen', async () => {
      const routes = { ...plain, [`POST ${ONE}/correct`]: problem(503, 'x') };
      const first = await typeDate(routes);
      await save();
      first.unmount();

      setup(routes);
      expect(await screen.findByLabelText('Office date')).toHaveValue('2026-12-03');
    });

    it('is not kept or asked about when the suggestion is not there for the person any more', async () => {
      (await typeDate(plain)).unmount();

      setup({ [QUEUE]: { body: page([]) }, [`GET ${ONE}`]: problem(404, 'sdap.access.deny.record_unavailable') });
      expect(await screen.findByText('This suggestion is not available.')).toBeInTheDocument();
      await click(backButton());
      expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
      expect(screen.queryByText('This suggestion is not available.')).not.toBeInTheDocument();
    });
  });

  it('goes back without asking when nothing was typed', async () => {
    setup({ [QUEUE]: { body: page([item()]) }, [`GET ${ONE}`]: { body: card() } });
    await waitFor(() => expect(rows()).toHaveLength(1));
    await openRow();
    await click(await screen.findByRole('button', { name: 'Correct' }));
    await click(backButton());
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
    expect(rows()).toHaveLength(1);
  });

  it('says so when a record cannot be opened', async () => {
    const openRecord = jest.fn(async () => {
      throw new Error('no');
    });
    setup({ [QUEUE]: { body: page([item()]) }, [`GET ${ONE}`]: { body: card() } }, { openRecord });
    await waitFor(() => expect(rows()).toHaveLength(1));
    await openRow();
    await click(await screen.findByRole('button', { name: 'Open the email' }));
    expect(screen.getByText('The record could not be opened.')).toBeInTheDocument();
  });

  it('is used with the keyboard alone', async () => {
    const user = userEvent.setup();
    setup({ [QUEUE]: { body: page([item()]) }, [`GET ${ONE}`]: { body: card() } });
    await waitFor(() => expect(rows()).toHaveLength(1));
    const row = within(rows()[0]).getByRole('button');
    for (let i = 0; i < 12 && document.activeElement !== row; i += 1) await user.tab();
    expect(row).toHaveFocus();
    await user.keyboard('{Enter}');
    expect(await screen.findByRole('article')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Back to the list' })).toHaveFocus();
  });
});

describe('the reviewer filter after the card was read again', () => {
  const ONE = `/${CANDIDATE}`;
  const mine = { ownerId: ME, needsOwner: false };
  const theirs = { ownerId: COLLEAGUE, needsOwner: false };
  const assigned = (owner: typeof mine) => ({ body: card({ reviewerState: 'assigned' }, owner) });
  const unknown = { body: card({ reviewerState: 'unknown' }, { ownerId: null, needsOwner: false }) };
  const reassigned = (ownerId: string) => ({
    body: disposition({ status: 'open', ownerId, actionEventId: null }),
  });
  const gone = problem(503, 'rules.candidate.unavailable');
  const toColleague = () => click(screen.getByRole('button', { name: 'Choose a reviewer' }));
  const backToList = () => click(screen.getByRole('button', { name: 'Back to the list' }));
  const filterBy = (value: string) =>
    act(async () => {
      fireEvent.change(screen.getByLabelText('Reviewer'), { target: { value } });
    });

  /** The list of two suggestions, the first of them open, under the reviewer filter given. */
  async function openFirst(filter: string, routes: Record<string, Reply | Reply[]>) {
    const set = setup(
      { [QUEUE]: { body: page([item(mine), redItem(mine)]) }, ...routes },
      { pickReviewer: async () => COLLEAGUE }
    );
    await waitFor(() => expect(rows()).toHaveLength(2));
    await filterBy(filter);
    await waitFor(() => expect(rows()).toHaveLength(2));
    await openRow();
    await screen.findByRole('article');
    return set;
  }

  it.each([
    ['the card says so', assigned(theirs)],
    ['the card cannot be read again', gone],
  ])('does not show under "Me" a suggestion now assigned to somebody else, when %s', async (_, secondRead) => {
    const { bff, container } = await openFirst('me', {
      [`GET ${ONE}`]: [assigned(mine), secondRead],
      [`POST ${ONE}/reassign`]: reassigned(COLLEAGUE),
    });
    await toColleague();
    expect(screen.getByRole('article')).toBeInTheDocument();
    const reads = queueReads(bff).length;
    await backToList();

    expect(rows()).toHaveLength(1);
    expect(rows()[0]).toHaveTextContent('Red');
    expect(container.querySelector('[tabindex="-1"]')).toHaveFocus();
    expect(queueReads(bff)).toHaveLength(reads);
  });

  it.each(['anyone', 'me'])('keeps the row under "%s" while it still matches, with the focus on it', async filter => {
    await openFirst(filter, { [`GET ${ONE}`]: assigned(mine) });
    await backToList();

    expect(rows()).toHaveLength(2);
    expect(within(rows()[0]).getByRole('button')).toHaveFocus();
  });

  it('keeps the row, with the new reviewer, when no filter is active', async () => {
    await openFirst('anyone', {
      [`GET ${ONE}`]: [assigned(mine), assigned(theirs)],
      [`POST ${ONE}/reassign`]: reassigned(COLLEAGUE),
    });
    await toColleague();
    await backToList();

    expect(rows()).toHaveLength(2);
    expect(await within(rows()[0]).findByText('Reviewer: Casey Colleague')).toBeInTheDocument();
  });

  it('shows the row again when the suggestion was taken back before going back', async () => {
    await openFirst('me', {
      [`GET ${ONE}`]: [assigned(mine), assigned(theirs), assigned(mine)],
      [`POST ${ONE}/reassign`]: [reassigned(COLLEAGUE), reassigned(ME)],
    });
    await toColleague();
    await click(screen.getByRole('button', { name: 'Assign to me' }));
    await backToList();

    expect(rows()).toHaveLength(2);
    expect(within(rows()[0]).getByRole('button')).toHaveFocus();
  });

  it.each([
    ['still lists it', [item(mine), redItem(mine)], 2],
    ['no longer lists it', [redItem(mine)], 1],
  ])('reads "Me" again on the way back when the card could not check, and the server %s', async (_, after, count) => {
    const { wait, release } = held();
    const all = { body: page([item(mine), redItem(mine)]) };
    const { bff, container } = await openFirst('me', {
      [QUEUE]: [all, all, { body: page(after), wait }],
      [`GET ${ONE}`]: unknown,
    });
    const reads = queueReads(bff).length;
    await backToList();
    expect(queueReads(bff)).toHaveLength(reads + 1);
    expect(queueReads(bff)[reads].query.get('ownerId')).toBe(ME);
    await release();

    expect(rows()).toHaveLength(count);
    if (count === 2) expect(within(rows()[0]).getByRole('button')).toHaveFocus();
    else expect(container.querySelector('[tabindex="-1"]')).toHaveFocus();
  });

  it('reads nothing again when the card could not check and no filter is active', async () => {
    const { bff } = await openFirst('anyone', { [`GET ${ONE}`]: unknown });
    const reads = queueReads(bff).length;
    await backToList();

    expect(rows()).toHaveLength(2);
    expect(queueReads(bff)).toHaveLength(reads);
  });
});

describe("the administrators' view", () => {
  const caseOf = (kind: string, reason: string | null = null, candidateId = CANDIDATE) => ({
    candidateId,
    kind,
    reason,
    rightId: RIGHT,
  });

  it('is not there, and no error is shown, when the server does not let the person in', async () => {
    const { bff } = setup({ [QUEUE]: { body: page([item()]) } });
    await waitFor(() => expect(rows()).toHaveLength(1));
    expect(bff.calls('GET', '/attention')).toHaveLength(1);
    expect(screen.queryByRole('tab')).not.toBeInTheDocument();
    expect(screen.queryByText(/administrator/i)).not.toBeInTheDocument();
  });

  it('lists what needs attention and says that some is not open to the person, without a number', async () => {
    const { host } = setup({
      [QUEUE]: { body: page([]) },
      [ATTENTION]: {
        body: {
          cases: [
            caseOf('confirmationStopped', 'right_changed'),
            caseOf('deleted', null, RED_CANDIDATE),
            caseOf('rowRefused', 'rules.candidate.row_hash', '50000000-0000-4000-8000-000000000300'),
            caseOf('reviewerCannotRead', null, '50000000-0000-4000-8000-000000000400'),
            caseOf('eventNotTold', null, '50000000-0000-4000-8000-000000000500'),
          ],
          continuation: null,
          notAllShown: true,
        },
      },
    });
    await click(await screen.findByRole('tab', { name: 'Needs attention' }));

    const cases = screen.getAllByTestId('docket-attention-case');
    expect(cases[0]).toHaveTextContent('A confirmation could not be finished. Check the right, then confirm it again.');
    expect(cases[0]).toHaveTextContent('The right changed after the confirmation.');
    expect(cases[1]).toHaveTextContent('A suggestion was deleted before anyone decided it. Check the right.');
    expect(cases[2]).toHaveTextContent('Reason: rules.candidate.row_hash');
    expect(cases[3]).toHaveTextContent('The reviewer cannot open this right. Choose another one.');
    expect(cases[4]).toHaveTextContent('nobody could be told');

    const note = screen.getByText('There is something here you cannot open. Another administrator may be able to.');
    expect(note.textContent).not.toMatch(/\d/);

    const openable = (index: number) =>
      within(cases[index]).queryByRole('button', { name: 'Open the suggestion' }) !== null;
    expect([0, 1, 2, 3, 4].map(openable)).toEqual([true, false, false, true, true]);
    fireEvent.click(within(cases[1]).getByRole('button', { name: 'Open the right' }));
    expect(host.openRecord).toHaveBeenCalledWith('sprk_ipright', RIGHT);
    expect(screen.queryByRole('button', { name: /seen|dismiss/i })).not.toBeInTheDocument();
  });

  it('says that nothing needs attention only where nothing is held back, else only the note', async () => {
    const empty = 'Nothing needs attention.';
    const note = 'There is something here you cannot open. Another administrator may be able to.';
    const answering = (notAllShown: boolean) => ({
      [QUEUE]: { body: page([]) },
      [ATTENTION]: { body: { cases: [], continuation: null, notAllShown } },
    });

    const complete = setup(answering(false));
    await click(await screen.findByRole('tab', { name: 'Needs attention' }));
    expect(screen.getByText(empty)).toBeInTheDocument();
    expect(screen.queryByText(note)).not.toBeInTheDocument();
    complete.unmount();

    setup(answering(true));
    await click(await screen.findByRole('tab', { name: 'Needs attention' }));
    expect(screen.getByText(note)).toBeInTheDocument();
    expect(screen.queryByText(empty)).not.toBeInTheDocument();
  });

  it('opens the card of a case', async () => {
    setup({
      [QUEUE]: { body: page([]) },
      [ATTENTION]: {
        body: { cases: [caseOf('confirmationStopped', 'tries_spent')], continuation: null, notAllShown: false },
      },
      [`GET /${CANDIDATE}`]: { body: card({ stopReason: 'tries_spent' }, { status: 'finishing' }) },
    });
    await click(await screen.findByRole('tab', { name: 'Needs attention' }));
    await click(screen.getByRole('button', { name: 'Open the suggestion' }));
    expect(await screen.findByRole('button', { name: 'Confirm again' })).toBeInTheDocument();
  });

  it('does not ask to confirm again where that cannot be done', async () => {
    setup({
      [QUEUE]: { body: page([]) },
      [ATTENTION]: {
        body: { cases: [caseOf('confirmationStopped', 'right_closed')], continuation: null, notAllShown: false },
      },
    });
    await click(await screen.findByRole('tab', { name: 'Needs attention' }));
    expect(screen.getByTestId('docket-attention-case')).toHaveTextContent('The right is closed.');
    expect(screen.getByTestId('docket-attention-case')).not.toHaveTextContent('confirm it again');
  });

  it('says that the list is not available, and Refresh asks for it again', async () => {
    const off = problem(503, 'rules.candidate.unavailable');
    const { bff } = setup({
      [QUEUE]: { body: page([item()]) },
      [ATTENTION]: [off, off, { body: { cases: [], continuation: null, notAllShown: false } }],
    });
    await click(await screen.findByRole('tab', { name: 'Needs attention' }));
    const words = 'The review queue is not available in this environment right now.';
    expect(screen.getByText(words)).toBeInTheDocument();

    await click(screen.getByRole('tab', { name: 'Queue' }));
    await click(screen.getByRole('button', { name: 'Refresh' }));
    expect(bff.calls('GET', '/attention')).toHaveLength(2);
    await click(screen.getByRole('tab', { name: 'Needs attention' }));
    await click(screen.getByRole('button', { name: 'Refresh' }));
    expect(screen.getByText('Nothing needs attention.')).toBeInTheDocument();
  });

  it.each([
    ['500', { status: 500, body: {} }],
    ['no answer', { network: true }],
  ])('says that the first read of the list failed (%s), and reads it again when asked', async (_, failed) => {
    setup({
      [QUEUE]: { body: page([item()]) },
      [ATTENTION]: [failed, { body: { cases: [], continuation: null, notAllShown: false } }],
    });
    await click(await screen.findByRole('tab', { name: 'Needs attention' }));
    expect(screen.getByText('This could not be read right now. Try again.')).toBeInTheDocument();
    await click(screen.getByRole('button', { name: 'Try again' }));
    expect(screen.getByText('Nothing needs attention.')).toBeInTheDocument();
  });

  it('lists an Action that is not as it was confirmed, on the right it was confirmed for', async () => {
    const cases = [
      caseOf('actionNotAsConfirmed', 'moved'),
      caseOf('actionNotAsConfirmed', 'not_as_confirmed', RED_CANDIDATE),
    ];
    const { host } = setup({
      [QUEUE]: { body: page([]) },
      [ATTENTION]: { body: { cases, continuation: null, notAllShown: false } },
    });
    await click(await screen.findByRole('tab', { name: 'Needs attention' }));
    const listed = screen.getAllByTestId('docket-attention-case');

    expect(listed).toHaveLength(2);
    expect(listed[0]).toHaveTextContent('The Action was moved to another right.');
    expect(listed[1]).toHaveTextContent('The Action is not as it was confirmed.');
    for (const one of listed) {
      expect(one).toHaveTextContent('No Tasks are made from it now. Tasks made before are still there.');
      expect(one).not.toHaveTextContent('Reason:');
    }
    await click(within(listed[0]).getByRole('button', { name: 'Open the right' }));
    expect(host.openRecord).toHaveBeenCalledWith('sprk_ipright', RIGHT);
  });

  it('lists the rights with an office update that could not be saved, each with a link to the right only', async () => {
    const waiting = (rightId: string) => ({ candidateId: null, kind: 'officeAnswerWaiting', reason: null, rightId });
    const keys = jest.spyOn(console, 'error').mockImplementation(() => undefined);
    const { host } = setup({
      [QUEUE]: { body: page([]) },
      [ATTENTION]: { body: { cases: [waiting(RIGHT), waiting(CANDIDATE)], continuation: null, notAllShown: false } },
    });
    await click(await screen.findByRole('tab', { name: 'Needs attention' }));
    const listed = screen.getAllByTestId('docket-attention-case');

    expect(listed).toHaveLength(2);
    for (const one of listed) {
      expect(one).toHaveTextContent(
        "An office update for this right could not be saved for more than 7 days. Check the office's record yourself."
      );
      expect(within(one).queryByRole('button', { name: 'Open the suggestion' })).not.toBeInTheDocument();
    }
    await click(within(listed[1]).getByRole('button', { name: 'Open the right' }));
    expect(host.openRecord).toHaveBeenCalledWith('sprk_ipright', CANDIDATE);
    // React names two children with one key here.
    expect(keys.mock.calls.filter(call => String(call[0]).includes('same key'))).toHaveLength(0);
    keys.mockRestore();
  });

  it('lists the closes that were not finished, each with a link to its Task and to the right', async () => {
    const [ONE_TASK, OTHER_TASK] = [ME, CANDIDATE];
    const close = (taskId: string, reason: string) => ({
      candidateId: null,
      kind: 'closeNotFinished',
      reason,
      rightId: RIGHT,
      taskId,
    });
    const keys = jest.spyOn(console, 'error').mockImplementation(() => undefined);
    const cases = [
      close(ONE_TASK, 'tries_spent'),
      close(OTHER_TASK, 'not_trusted'),
      // A Task that was closed twice.
      close(OTHER_TASK, 'not_trusted'),
    ];
    const { host } = setup({
      [QUEUE]: { body: page([]) },
      [ATTENTION]: { body: { cases, continuation: null, notAllShown: false } },
    });
    await click(await screen.findByRole('tab', { name: 'Needs attention' }));
    const listed = screen.getAllByTestId('docket-attention-case');
    expect(listed).toHaveLength(3);
    expect(listed[0]).toHaveTextContent('This Task was closed, but its next Tasks may be missing. Check them.');
    expect(listed[1]).toHaveTextContent('The choice of Tasks could not be used, so all Tasks were created.');
    for (const one of listed) {
      expect(one).not.toHaveTextContent('Reason:');
      expect(within(one).queryByRole('button', { name: 'Open the suggestion' })).not.toBeInTheDocument();
    }
    await click(within(listed[1]).getByRole('button', { name: 'Open task' }));
    expect(host.openRecord).toHaveBeenLastCalledWith('sprk_event', OTHER_TASK);
    await click(within(listed[1]).getByRole('button', { name: 'Open the right' }));
    expect(host.openRecord).toHaveBeenLastCalledWith('sprk_ipright', RIGHT);
    expect(keys.mock.calls.filter(call => String(call[0]).includes('same key'))).toHaveLength(0);
    keys.mockRestore();
  });

  it('is read again after a decision', async () => {
    const cases = (list: unknown[]) => ({ body: { cases: list, continuation: null, notAllShown: false } });
    const { bff } = setup({
      [QUEUE]: { body: page([]) },
      [ATTENTION]: [cases([caseOf('confirmationStopped', 'tries_spent')]), cases([])],
      [`GET /${CANDIDATE}`]: { body: card({ stopReason: 'tries_spent' }, { status: 'finishing' }) },
      [`POST /${CANDIDATE}/confirm`]: { body: disposition() },
    });
    await click(await screen.findByRole('tab', { name: 'Needs attention' }));
    await click(screen.getByRole('button', { name: 'Open the suggestion' }));
    await click(await screen.findByRole('button', { name: 'Confirm again' }));
    expect(bff.calls('GET', '/attention')).toHaveLength(2);
    await click(screen.getByRole('button', { name: 'Back to the list' }));
    expect(screen.getByText('Nothing needs attention.')).toBeInTheDocument();
  });
});

describe('the widget in the Console', () => {
  const webApi = fakeWebApi();
  const lookupObjects = jest.fn(async () => [
    { id: `{${COLLEAGUE.toUpperCase()}}`, name: 'Casey Colleague', entityType: 'systemuser' },
  ]);
  const navigateTo = jest.fn(async () => undefined);
  const ONE = `/${CANDIDATE}`;

  function mount(routes: Record<string, Reply | Reply[]>) {
    const bff = fakeBff(routes);
    mockFetch = bff.fetch;
    (window as unknown as { Xrm: unknown }).Xrm = {
      WebApi: webApi,
      Utility: {
        getGlobalContext: () => ({ userSettings: { userId: `{${ME.toUpperCase()}}` } }),
        lookupObjects,
      },
      Navigation: { navigateTo },
    };
    const bus = new PaneEventBus();
    const events: unknown[] = [];
    bus.subscribe('workspace', event => events.push(event));
    render(
      <FluentProvider theme={webDarkTheme}>
        <PaneEventBusProvider bus={bus}>
          <DocketReviewQueueWidget data={null} widgetType="docket-review-queue" />
        </PaneEventBusProvider>
      </FluentProvider>
    );
    return { bff, events };
  }

  it('reads through the session, reads names as the signed-in user and picks a person', async () => {
    const { bff, events } = mount({
      [QUEUE]: { body: page([item()]) },
      [`GET ${ONE}`]: [{ body: card() }, { body: card() }, { body: card({}, { status: 'confirmed' }) }],
      [`POST ${ONE}/reassign`]: { body: disposition({ status: 'open', ownerId: COLLEAGUE, actionEventId: null }) },
      [`POST ${ONE}/confirm`]: { body: disposition() },
    });
    await waitFor(() => expect(rows()).toHaveLength(1));
    expect(mockFetch.mock.calls[0][0]).toBe(`${BFF}/api/rules/review-queue`);
    expect(await within(rows()[0]).findByText('P-100 Widget patent')).toBeInTheDocument();
    expect(screen.getByRole('option', { name: 'Me' })).toBeInTheDocument();

    await openRow();
    await click(await screen.findByRole('button', { name: 'Choose a reviewer' }));
    expect(lookupObjects).toHaveBeenCalledWith({
      entityTypes: ['systemuser'],
      defaultEntityType: 'systemuser',
      allowMultiSelect: false,
      filters: [
        {
          entityLogicalName: 'systemuser',
          filterXml:
            '<filter><condition attribute="isdisabled" operator="eq" value="0"/>' +
            '<condition attribute="applicationid" operator="null"/></filter>',
        },
      ],
    });
    expect(bff.calls('POST', `${ONE}/reassign`)[0].body).toEqual({ ownerId: COLLEAGUE, version: VERSION });

    await click(screen.getByRole('button', { name: 'Open the email' }));
    expect(navigateTo).toHaveBeenCalledWith(
      { pageType: 'entityrecord', entityName: 'sprk_communication', entityId: EMAIL },
      expect.anything()
    );

    await click(screen.getByRole('button', { name: 'Confirm' }));
    await click(screen.getByRole('button', { name: 'Open the timeline' }));
    expect(events).toContainEqual({
      type: 'widget_load',
      widgetType: 'docket-timeline',
      widgetData: { rightId: RIGHT },
      displayName: 'Docket timeline',
    });
  });

  it('says that the list of people could not be opened, and nothing when the person chose nobody', async () => {
    const { bff } = mount({ [QUEUE]: { body: page([item()]) }, [`GET ${ONE}`]: { body: card() } });
    await waitFor(() => expect(rows()).toHaveLength(1));
    await openRow();
    const failed = 'The list of people could not be opened.';
    lookupObjects.mockResolvedValueOnce([]);
    await click(await screen.findByRole('button', { name: 'Choose a reviewer' }));
    expect(screen.queryByText(failed)).not.toBeInTheDocument();

    lookupObjects.mockRejectedValueOnce(new Error('no'));
    await click(screen.getByRole('button', { name: 'Choose a reviewer' }));
    expect(screen.getByText(failed)).toBeInTheDocument();
    expect(bff.calls('POST', `${ONE}/reassign`)).toHaveLength(0);
  });
});
