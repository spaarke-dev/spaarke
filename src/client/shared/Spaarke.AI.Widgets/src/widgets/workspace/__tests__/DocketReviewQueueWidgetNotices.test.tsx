/**
 * The notices above the docket review queue (spaarke-rules-engine-r1 task 600), over the review queue's own client and a fake BFF.
 *
 * Pinned: only the four notices about docket suggestions are shown, in the server's words; every other row is left alone; a right that
 * cannot be read is neither named nor linked; a failed read is one sentence and the queue works as before; a notice ends only by the
 * person's click, is sent once, and stays when the dismissal does not work; keyboard focus goes on to a sensible place.
 */
import '@testing-library/jest-dom';
import * as fs from 'fs';
import * as path from 'path';
import * as React from 'react';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import {
  NOTICES,
  RIGHT,
  dismissRoute,
  fakeBff,
  fakeWebApi,
  hostOf,
  item,
  notice,
  page,
  problem,
  stubResizeObserver,
  type Reply,
} from './DocketReviewQueueWidget.fixtures';
import { DocketReviewQueueWidgetView } from '../DocketReviewQueueWidgetView';
import { createReviewNames } from '../DocketReviewQueueWidgetNames';
import { forgetAllNotSaved } from '../DocketReviewQueueWidgetNotSaved';
import type { ReviewHost } from '../DocketReviewCard';

beforeAll(() => {
  stubResizeObserver();
  (global as unknown as { IntersectionObserver: unknown }).IntersectionObserver = class {
    observe() {}
    unobserve() {}
    disconnect() {}
  };
});
beforeEach(() => {
  forgetAllNotSaved();
  jest.spyOn(console, 'warn').mockImplementation(() => {});
});
afterEach(() => jest.restoreAllMocks());

const QUEUE = 'GET ';
const STOPPED = 'A confirmation of a docket candidate could not be finished. Please check it in the review queue.';
const DELETED = 'A docket candidate was deleted before it was decided. Please check the right.';
const JOINED = 'A new office event belongs to a docket candidate that was already decided. Please check the right.';
const CHANGED =
  'The Action of a confirmed docket candidate is not as it was confirmed. Please check the right and its Tasks with your docketing team.';
const NOT_READ = 'Your notices about suggestions could not be read.';
const NOT_DISMISSED = 'The notice could not be dismissed. Try again.';

const pending = (...items: unknown[]): Reply => ({ body: { items } });
const one = () => pending(notice('n-1', 'candidate-stopped'));
const three = () =>
  pending(
    notice('n-1', 'candidate-stopped'),
    notice('n-2', 'candidate-deleted'),
    notice('n-3', 'candidate-event-joined')
  );
const done: Reply = { status: 204 };

function setup(routes: Record<string, Reply | Reply[]>, overrides: Partial<ReviewHost> = {}) {
  const bff = fakeBff({ [QUEUE]: { body: page([item()]) }, ...routes });
  const host = hostOf(bff, overrides);
  render(
    <FluentProvider theme={webLightTheme}>
      <DocketReviewQueueWidgetView host={host} />
    </FluentProvider>
  );
  return { bff, host };
}

const notices = () => screen.queryAllByTestId('docket-review-notice');
const rows = () => screen.queryAllByTestId('docket-review-row');
const posts = (bff: ReturnType<typeof fakeBff>) => bff.sent.filter(s => s.method === 'POST');
const dismissButton = (index = 0) => within(notices()[index]).getByRole('button', { name: 'Dismiss notice' });
const click = async (element: HTMLElement) => {
  await act(async () => {
    fireEvent.click(element);
  });
};
/** A click that also takes the focus, as a person's does. */
const press = (element: HTMLElement) => userEvent.click(element);
/** Waits until the notices and the queue have both been answered. */
const loaded = async (count: number) => {
  await waitFor(() => expect(rows()).toHaveLength(1));
  await waitFor(() => expect(notices()).toHaveLength(count));
};
function held() {
  let letGo = () => {};
  const wait = new Promise<void>(resolve => (letGo = resolve));
  return { wait, release: () => act(async () => letGo()) };
}

describe('which notices are shown', () => {
  it('shows the four kinds with their fixed texts, with the right and a way to it', async () => {
    const { bff, host } = setup({
      [NOTICES]: pending(
        notice('n-1', 'candidate-stopped'),
        notice('n-2', 'candidate-deleted'),
        notice('n-3', 'candidate-event-joined'),
        notice('n-4', 'candidate-action-changed')
      ),
    });
    await loaded(4);
    await screen.findAllByRole('button', { name: 'Open the right' });

    [STOPPED, DELETED, JOINED, CHANGED].forEach((text, at) => {
      expect(within(notices()[at]).getByText(text)).toBeInTheDocument();
      expect(within(notices()[at]).getByText('P-100 Widget patent')).toBeInTheDocument();
    });
    const read = bff.calls('GET', '/api/notifications/pending');
    expect(read).toHaveLength(1);
    expect(read[0].query.toString()).toBe('kind=rules-notice');

    await click(within(notices()[2]).getByRole('button', { name: 'Open the right' }));
    expect(host.openRecord).toHaveBeenCalledWith('sprk_ipright', RIGHT);
    expect(posts(bff)).toHaveLength(0);
  });

  it('says the words the server holds for each kind', () => {
    const server = fs.readFileSync(
      path.join(
        __dirname,
        ...Array(7).fill('..'),
        'server/api/Sprk.Bff.Api/Services/Notifications/Envelopes/RulesNoticeEnvelope.cs'
      ),
      'utf8'
    );
    // The server gets the fourth kind by a separate change; its words are compared once it is there.
    [STOPPED, DELETED, JOINED].forEach(text => expect(server).toContain(`"${text}"`));
    if (server.includes('"candidate-action-changed"')) expect(server).toContain(`"${CHANGED}"`);
  });

  it('leaves every other kind alone, and says nothing about it', async () => {
    const { bff } = setup({
      [NOTICES]: pending(
        notice('n-2', 'Notify'),
        notice('n-3', 'task-missed'),
        notice('n-4', 'task-unverified'),
        notice('n-5', 'reminder'),
        notice('n-6', 'candidate-something-new'),
        { ...notice('n-7', 'candidate-stopped'), kind: 'suggestion' },
        notice('n-1', 'candidate-stopped')
      ),
    });
    await loaded(1);
    const section = screen.getByRole('region', { name: 'Notices' });

    expect(within(section).getAllByRole('listitem')).toHaveLength(1);
    // Nothing but the one notice: no count and no word about the rest.
    expect(section.textContent).toBe(`P-100 Widget patent${STOPPED}Open the rightDismiss notice`);
    expect(posts(bff)).toHaveLength(0);
  });

  it('has no notices section when there is nothing for this screen', async () => {
    const { bff } = setup({ [NOTICES]: pending(notice('n-2', 'Notify')) });
    await waitFor(() => expect(rows()).toHaveLength(1));
    await waitFor(() => expect(bff.calls('GET', '/api/notifications/pending')).toHaveLength(1));

    expect(screen.queryByRole('region', { name: 'Notices' })).not.toBeInTheDocument();
  });

  it('shows the text alone when the right cannot be read, with no word about why', async () => {
    const webApi = fakeWebApi();
    webApi.retrieveRecord.mockRejectedValue(new Error('not readable'));
    setup({ [NOTICES]: one() }, { names: createReviewNames(webApi) });
    await loaded(1);

    const shown = notices()[0];
    expect(shown).toHaveTextContent(STOPPED);
    expect(shown.textContent).toBe(`${STOPPED}Dismiss notice`);
    expect(within(shown).getAllByRole('button')).toHaveLength(1);
  });

  it('is not shown to a person the queue is not for', async () => {
    setup({ [QUEUE]: problem(403, 'sdap.access.deny.internal_callers_only'), [NOTICES]: one() });

    expect(await screen.findByText('Only internal users can use this.')).toBeInTheDocument();
    expect(notices()).toHaveLength(0);
  });
});

describe('when the notices cannot be read', () => {
  it.each([
    ['a 503', problem(503, 'rules.candidate.unavailable')],
    ['no answer', { network: true } as Reply],
    ['an answer of another shape', { body: { rows: [] } } as Reply],
  ])('says it in one sentence after %s, and the queue works as before', async (_name, failed) => {
    setup({ [NOTICES]: [failed, one()] });
    await waitFor(() => expect(rows()).toHaveLength(1));

    expect(await screen.findByText(NOT_READ)).toBeInTheDocument();
    expect(screen.getByLabelText('Band')).toBeEnabled();
    expect(within(rows()[0]).getByRole('button')).toBeEnabled();

    await click(screen.getByRole('button', { name: 'Refresh' }));
    expect(screen.queryByText(NOT_READ)).not.toBeInTheDocument();
    expect(notices()).toHaveLength(1);
  });

  it('shows the queue while the notices are still being read', async () => {
    const slow = held();
    setup({ [NOTICES]: { ...one(), wait: slow.wait } });
    await waitFor(() => expect(rows()).toHaveLength(1));

    expect(notices()).toHaveLength(0);
    await slow.release();
    expect(notices()).toHaveLength(1);
  });
});

describe('dismissing a notice', () => {
  it('ends it with one POST, and only after the click', async () => {
    const { bff } = setup({ [NOTICES]: one(), [dismissRoute('n-1')]: done });
    await loaded(1);
    expect(posts(bff)).toHaveLength(0);

    await click(dismissButton());

    expect(notices()).toHaveLength(0);
    expect(posts(bff).map(p => p.path)).toEqual(['/api/notifications/n-1/dismiss']);
  });

  it.each([
    ['a 503', problem(503, 'rules.candidate.unavailable')],
    ['a 403', problem(403, 'OID_NOT_RESOLVED')],
    ['no answer', { network: true } as Reply],
  ])('keeps the notice and says so after %s; the person can try again', async (_name, failed) => {
    const { bff } = setup({ [NOTICES]: one(), [dismissRoute('n-1')]: [failed, done] });
    await loaded(1);

    await click(dismissButton());
    expect(notices()).toHaveLength(1);
    expect(within(notices()[0]).getByRole('alert')).toHaveTextContent(NOT_DISMISSED);
    expect(posts(bff)).toHaveLength(1);

    await click(dismissButton());
    expect(notices()).toHaveLength(0);
    expect(posts(bff)).toHaveLength(2);
  });

  it('takes away a notice the server no longer has pending', async () => {
    setup({ [NOTICES]: one(), [dismissRoute('n-1')]: { status: 404 } });
    await loaded(1);

    await click(dismissButton());

    expect(notices()).toHaveLength(0);
  });

  it('sends a double click once', async () => {
    const slow = held();
    const { bff } = setup({ [NOTICES]: one(), [dismissRoute('n-1')]: { ...done, wait: slow.wait } });
    await loaded(1);
    const button = dismissButton();

    await act(async () => {
      fireEvent.click(button);
      fireEvent.click(button);
    });
    await click(button);

    expect(posts(bff)).toHaveLength(1);
    expect(button).toHaveAttribute('aria-disabled', 'true');
    await slow.release();
    expect(notices()).toHaveLength(0);
  });

  it('is not undone by a read that was already on its way', async () => {
    const slow = held();
    setup({ [NOTICES]: [one(), { ...one(), wait: slow.wait }], [dismissRoute('n-1')]: done });
    await loaded(1);
    await click(screen.getByRole('button', { name: 'Refresh' }));

    await click(dismissButton());
    await slow.release();

    expect(notices()).toHaveLength(0);
  });
});

describe('keyboard focus after a notice has gone', () => {
  const routes = () => ({
    [NOTICES]: three(),
    [dismissRoute('n-1')]: done,
    [dismissRoute('n-2')]: done,
    [dismissRoute('n-3')]: done,
  });

  it('moves to the next notice', async () => {
    setup(routes());
    await loaded(3);

    await press(dismissButton(1));

    expect(notices()).toHaveLength(2);
    expect(dismissButton(1)).toHaveFocus();
  });

  it('moves to the one before when it was the last', async () => {
    setup(routes());
    await loaded(3);

    await press(dismissButton(2));

    expect(dismissButton(1)).toHaveFocus();
  });

  it('moves to the filters, which follow the notices, when none is left', async () => {
    setup({ [NOTICES]: one(), [dismissRoute('n-1')]: done });
    await loaded(1);

    await press(dismissButton());

    expect(screen.getByLabelText('Band')).toHaveFocus();
  });

  it('stays where the person has moved it in the meantime', async () => {
    const slow = held();
    setup({ [NOTICES]: three(), [dismissRoute('n-1')]: { ...done, wait: slow.wait } });
    await loaded(3);
    await press(dismissButton(0));
    const elsewhere = screen.getByLabelText('Office');
    act(() => elsewhere.focus());

    await slow.release();

    expect(notices()).toHaveLength(2);
    expect(elsewhere).toHaveFocus();
  });
});
