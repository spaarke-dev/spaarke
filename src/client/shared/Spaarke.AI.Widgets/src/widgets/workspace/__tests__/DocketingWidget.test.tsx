/**
 * The Docketing tab (spaarke-rules-engine-r1 task 609): the notices of the rules engine and, beside them, task 600's review queue, over
 * the real client and a fake BFF.
 *
 * Pinned: each outcome kind has its words, its record and a way to it; a kind this screen does not know still shows; every notice is in
 * exactly one of the two views; a record that cannot be read is neither named nor linked; a list that could not be read is no empty
 * list and no zero; a dismissed notice stays away; a typed correction survives a look at the notices.
 */
import '@testing-library/jest-dom';
import * as fs from 'fs';
import * as path from 'path';
import * as React from 'react';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import {
  CANDIDATE,
  EVENT_A,
  NOTICES,
  card,
  dismissRoute,
  fakeBff,
  item,
  notice,
  page,
  problem,
  stubResizeObserver,
  type Reply,
} from './DocketReviewQueueWidget.fixtures';

let mockFetch: jest.Mock;
jest.mock('../../../providers/useAiSession', () => ({
  __esModule: true,
  useAiSession: () => ({ isAuthenticated: true, authenticatedFetch: mockFetch, bffBaseUrl: 'https://bff.example' }),
}));

import { DocketingWidget } from '../DocketingWidget';
import { NOTICES_STEP } from '../DocketingNotices';
import { docketingNotices } from '../DocketingNoticesModel';
import { candidateNotices } from '../DocketReviewQueueWidgetModel';
import { useWaitingNoticeCount } from '../docketingEntry';
import { ARRIVALS_WINDOW_MS, announceNoticesArrived, announceNoticesChanged } from '../noticesChanged';

const MATTER = '60000000-0000-4000-8000-000000000001';
const PROJECT = '60000000-0000-4000-8000-000000000002';
const WORK = '60000000-0000-4000-8000-000000000003';
const UNVERIFIED =
  'This Task appears to be overdue, but its record could not be verified. Please check it with your docketing team.';
const NEUTRAL = 'You have a docketing notice. Please check it with your docketing team.';
const NOT_READABLE = 'The record this notice is about could not be read.';
const KINDS = ['candidate-stopped', 'candidate-deleted', 'candidate-event-joined', 'candidate-action-changed'];

const ROWS: Record<string, Record<string, unknown>> = {
  sprk_event: {
    sprk_eventname: 'Respond to Office Action',
    sprk_duedate: '2027-01-05',
    sprk_finalduedate: '2027-04-05',
  },
  sprk_matter: { sprk_mattername: 'Acme v. Example' },
  sprk_project: { sprk_projectname: 'Portfolio review' },
  sprk_workassignment: { sprk_name: 'Draft response' },
  sprk_ipright: { sprk_name: 'Widget patent', sprk_referencenumber: 'P-100' },
};
const retrieveRecord = jest.fn();
const navigateTo = jest.fn();
let seen: IntersectionObserverCallback[] = [];

beforeAll(stubResizeObserver);
beforeEach(() => {
  seen = [];
  (global as unknown as { IntersectionObserver: unknown }).IntersectionObserver = class {
    constructor(callback: IntersectionObserverCallback) {
      seen.push(callback);
    }
    observe() {}
    unobserve() {}
    disconnect() {}
  };
  jest.spyOn(console, 'warn').mockImplementation(() => {});
  retrieveRecord.mockReset().mockImplementation(async (table: string) => {
    if (!ROWS[table]) throw new Error('not readable');
    return ROWS[table];
  });
  navigateTo.mockReset().mockResolvedValue(undefined);
  (window as unknown as { Xrm: unknown }).Xrm = {
    WebApi: { retrieveRecord, retrieveMultipleRecords: jest.fn(async () => ({ entities: [] })) },
    Navigation: { navigateTo },
  };
});
afterEach(() => {
  jest.restoreAllMocks();
  jest.useRealTimers();
  delete (window as unknown as { Xrm?: unknown }).Xrm;
});

const pending = (...items: unknown[]): Reply => ({ body: { items } });
const done: Reply = { status: 204 };
const taskNotice = (id: string, kind: string, overrides: Record<string, unknown> = {}) =>
  notice(id, kind, { regardingRecordType: 'sprk_event', regardingRecordId: EVENT_A, ...overrides });

const Waiting: React.FC = () => (
  <output data-testid="waiting">
    {String(
      useWaitingNoticeCount({ isAuthenticated: true, authenticatedFetch: mockFetch, bffBaseUrl: 'https://bff.example' })
    )}
  </output>
);

/** The tab, and beside it what the header button counts. */
function open(routes: Record<string, Reply | Reply[]>) {
  const bff = fakeBff({ 'GET ': { body: page([item()]) }, [`GET /${CANDIDATE}`]: { body: card() }, ...routes });
  mockFetch = bff.fetch;
  const view = render(
    <FluentProvider theme={webLightTheme}>
      <Waiting />
      <DocketingWidget data={null} widgetType="docketing" />
    </FluentProvider>
  );
  return { bff, ...view };
}
const notices = () => screen.queryAllByTestId('docketing-notice');
const loaded = (count: number) => waitFor(() => expect(notices()).toHaveLength(count));
const click = (element: HTMLElement) => act(async () => void fireEvent.click(element));
const dismiss = (at = 0) => within(notices()[at]).getByRole('button', { name: 'Dismiss notice' });
const tab = (name: RegExp) => screen.getByRole('tab', { name });

describe('what a notice says and opens', () => {
  it.each([
    ['Notify', 'sprk_matter', MATTER, 'Acme v. Example', 'A docketing rule sent you a notice about this record.'],
    ['Notify', 'sprk_project', PROJECT, 'Portfolio review', 'A docketing rule sent you a notice about this record.'],
    ['Notify', 'sprk_workassignment', WORK, 'Draft response', 'A docketing rule sent you a notice about this record.'],
    [
      'Notify',
      'sprk_event',
      EVENT_A,
      'Respond to Office Action',
      'A docketing rule sent you a notice about this record.',
    ],
    ['task-missed', 'sprk_event', EVENT_A, 'Respond to Office Action', 'Date passed: this Task was still open'],
    ['task-unverified', 'sprk_event', EVENT_A, 'Respond to Office Action', UNVERIFIED],
    [
      'reminder',
      'sprk_event',
      EVENT_A,
      'Respond to Office Action',
      'Reminder: please check this Task and its due date.',
    ],
  ])('%s about a %s', async (kind, table, id, name, words) => {
    open({
      [NOTICES]: pending(
        notice('n-1', kind, { regardingRecordType: table, regardingRecordId: id, ruleKey: 'US-KEY-1' })
      ),
    });
    await loaded(1);

    expect(await within(notices()[0]).findByText(name)).toBeInTheDocument();
    expect(notices()[0]).toHaveTextContent(words);
    expect(notices()[0]).not.toHaveTextContent(/US-KEY-1|missed/i);

    await click(within(notices()[0]).getByRole('button', { name: 'Open' }));
    expect(navigateTo).toHaveBeenCalledWith(
      { pageType: 'entityrecord', entityName: table, entityId: id },
      expect.anything()
    );
    expect(notices()).toHaveLength(1);
  });

  it('shows the due dates of a Task as the calendar days they are', async () => {
    open({ [NOTICES]: pending(taskNotice('n-1', 'reminder')) });
    const local = (month: number) =>
      new Date(2027, month, 5).toLocaleDateString(undefined, { year: 'numeric', month: 'short', day: 'numeric' });

    expect(await screen.findByText(`Due ${local(0)} · Final due date ${local(3)}`)).toBeInTheDocument();
  });

  it('says the same with an empty rule key', async () => {
    open({ [NOTICES]: pending(taskNotice('n-1', 'reminder', { ruleKey: 'K' }), taskNotice('n-2', 'reminder')) });
    await loaded(2);
    await waitFor(() => expect(screen.getAllByRole('button', { name: 'Open' })).toHaveLength(2));

    expect(notices()[1].textContent).toBe(notices()[0].textContent);
  });

  it('shows a kind it does not know, a missing kind and an envelope of another shape in neutral words', async () => {
    open({
      [NOTICES]: pending(
        taskNotice('n-1', 'something-new'),
        taskNotice('n-2', 'candidate-something-new'),
        taskNotice('n-3', 'constructor'),
        taskNotice('n-4', 'x', { outcomeKind: undefined }),
        { outboxRowId: 'n-5', kind: 'rules-notice', envelope: null },
        { outboxRowId: 'n-6', kind: 'rules-notice', envelope: 'text' }
      ),
    });
    await loaded(6);

    notices().forEach(one => expect(one).toHaveTextContent(NEUTRAL));
    expect(within(notices()[4]).getAllByRole('button')).toHaveLength(1);
    expect(notices()[4]).not.toHaveTextContent(NOT_READABLE);
  });

  it('uses the server’s words for an unverified Task, and has words of its own for every kind of the server', () => {
    const server = fs.readFileSync(
      path.join(
        __dirname,
        ...Array(7).fill('..'),
        'server/api/Sprk.Bff.Api/Services/Notifications/Envelopes/RulesNoticeEnvelope.cs'
      ),
      'utf8'
    );
    expect(server).toContain(`"${UNVERIFIED}"`);

    const kinds = Array.from(server.matchAll(/const string \w+OutcomeKind = "([^"]+)"/g), m => m[1]);
    expect(kinds.length).toBeGreaterThanOrEqual(8);
    const rows = kinds.map(kind => taskNotice(kind, kind));
    expect(candidateNotices(rows).map(n => n.outboxRowId)).toEqual(kinds.filter(k => k.startsWith('candidate-')));
    const here = docketingNotices(rows);
    expect(here.map(n => n.outboxRowId)).toEqual(kinds.filter(k => !k.startsWith('candidate-')));
    here.forEach(n => expect(n.text).not.toBe(NEUTRAL));
  });
});

describe('a record the person cannot read', () => {
  it('is not named and not linked; the notice can still be dismissed', async () => {
    retrieveRecord.mockRejectedValue(new Error('no access'));
    const { bff } = open({ [NOTICES]: pending(taskNotice('n-1', 'reminder')), [dismissRoute('n-1')]: done });
    await loaded(1);

    expect(await screen.findByText(NOT_READABLE)).toBeInTheDocument();
    expect(notices()[0].textContent).toBe(
      `Reminder: please check this Task and its due date.${NOT_READABLE}Dismiss notice`
    );
    await click(dismiss());
    expect(notices()).toHaveLength(0);
    expect(bff.calls('POST', '/api/notifications/n-1/dismiss')).toHaveLength(1);
  });

  it('is the same for a table no notice names, which is not asked for', async () => {
    open({ [NOTICES]: pending(notice('n-1', 'Notify', { regardingRecordType: 'systemuser' })) });

    expect(await screen.findByText(NOT_READABLE)).toBeInTheDocument();
    expect(retrieveRecord).not.toHaveBeenCalled();
    expect(screen.queryByRole('button', { name: 'Open' })).not.toBeInTheDocument();
  });

  it('has a plain word when the record has no name', async () => {
    retrieveRecord.mockResolvedValue({ sprk_mattername: null });
    open({
      [NOTICES]: pending(notice('n-1', 'Notify', { regardingRecordType: 'sprk_matter', regardingRecordId: MATTER })),
    });

    expect(await screen.findByText('Matter')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Open' })).toBeInTheDocument();
  });

  it('is said when opening it does not work', async () => {
    navigateTo.mockRejectedValue(new Error('no'));
    open({ [NOTICES]: pending(taskNotice('n-1', 'reminder')) });
    await click(await screen.findByRole('button', { name: 'Open' }));

    expect(await screen.findByText('The record could not be opened.')).toBeInTheDocument();
  });
});

describe('the two views', () => {
  const mixed = () => [
    taskNotice('n-1', 'task-missed'),
    ...KINDS.map((kind, at) => notice(`c-${at}`, kind)),
    taskNotice('n-2', 'candidate-something-new'),
    { ...taskNotice('s-1', 'reminder'), kind: 'suggestion' },
  ];

  it('hold each rules notice exactly once', async () => {
    open({ [NOTICES]: pending(...mixed()) });
    await loaded(2);
    expect(screen.getByTestId('waiting')).toHaveTextContent('6');
    expect(tab(/^Notices.*2 notices/)).toHaveAttribute('aria-selected', 'true');
    expect(screen.queryByTestId('docket-review-queue-widget')).not.toBeInTheDocument();

    await click(tab(/^Suggested Actions.*4 notices/));
    await waitFor(() => expect(screen.getAllByTestId('docket-review-notice')).toHaveLength(4));
    expect(notices()).toHaveLength(2);
  });

  it('show a notice that was delivered twice once', async () => {
    open({ [NOTICES]: pending(taskNotice('n-1', 'reminder'), taskNotice('n-1', 'reminder')) });
    await loaded(1);
    expect(screen.getByTestId('waiting')).toHaveTextContent('1');
    expect(tab(/^Notices.*1 notice$/)).toBeInTheDocument();
  });

  it('show a notice about a suggestion that was delivered twice once', async () => {
    open({ [NOTICES]: pending(notice('c-1', KINDS[0]), notice('c-1', KINDS[0])) });
    await click(await screen.findByRole('tab', { name: /^Suggested Actions.*1 notice$/ }));

    expect(await screen.findAllByTestId('docket-review-notice')).toHaveLength(1);
  });

  it('count again when the person refreshes the review queue', async () => {
    open({ [NOTICES]: [...Array(4).fill(pending(notice('c-1', KINDS[0]))), pending()] });
    await click(await screen.findByRole('tab', { name: /^Suggested Actions.*1 notice$/ }));
    await screen.findByTestId('docket-review-notice');

    await click(screen.getByRole('button', { name: 'Refresh' }));

    await waitFor(() => expect(screen.getByTestId('waiting')).toHaveTextContent('0'));
    expect(screen.queryByTestId('docket-review-notice')).not.toBeInTheDocument();
    expect(tab(/^Suggested Actions$/)).toBeInTheDocument();
  });

  it('count again after a dismissal in the review queue', async () => {
    const all = [taskNotice('n-1', 'reminder'), notice('c-1', KINDS[0])];
    open({
      [NOTICES]: [...Array(4).fill(pending(...all)), pending(all[0])],
      [dismissRoute('c-1')]: done,
    });
    await loaded(1);
    await click(tab(/^Suggested Actions/));
    const row = await screen.findByTestId('docket-review-notice');

    await click(within(row).getByRole('button', { name: 'Dismiss notice' }));

    await waitFor(() => expect(screen.getByTestId('waiting')).toHaveTextContent('1'));
    expect(tab(/^Suggested Actions$/)).toBeInTheDocument();
  });

  it('keep a typed correction while the person looks at the notices', async () => {
    open({ [NOTICES]: pending(taskNotice('n-1', 'reminder')) });
    await loaded(1);
    await click(tab(/^Suggested Actions/));
    await click(within(await screen.findByTestId('docket-review-row')).getByRole('button'));
    await click(await screen.findByRole('button', { name: 'Correct' }));
    fireEvent.change(screen.getByLabelText('Office date'), { target: { value: '2026-12-03' } });

    await click(tab(/^Notices/));
    expect(screen.queryByRole('button', { name: 'Back to the list' })).not.toBeInTheDocument();
    await click(tab(/^Suggested Actions/));

    expect(screen.getByLabelText('Office date')).toHaveValue('2026-12-03');
  });
});

describe('reading and dismissing', () => {
  it('says when there are none', async () => {
    open({});
    expect(await screen.findByText('You have no notices.')).toBeInTheDocument();
    expect(screen.getByTestId('waiting')).toHaveTextContent('0');
  });

  it.each([
    ['a 503', problem(503, 'x')],
    ['no answer', { network: true } as Reply],
  ])('says after %s that they could not be read; that is no empty list and no zero', async (_name, failed) => {
    open({ [NOTICES]: [failed, failed, failed, pending(taskNotice('n-1', 'reminder'))] });

    expect(await screen.findByText('Your notices could not be read.')).toBeInTheDocument();
    expect(screen.queryByText('You have no notices.')).not.toBeInTheDocument();
    expect(screen.getByTestId('waiting')).toHaveTextContent('null');

    await click(screen.getByRole('button', { name: 'Refresh' }));
    await loaded(1);
    expect(screen.queryByText('Your notices could not be read.')).not.toBeInTheDocument();
    expect(screen.getByTestId('waiting')).toHaveTextContent('1');
  });

  it('takes a dismissed notice out of the list and the count, and a late read does not bring it back', async () => {
    const both = pending(taskNotice('n-1', 'reminder'), taskNotice('n-2', 'task-missed'));
    open({
      [NOTICES]: [both, both, both, pending(taskNotice('n-2', 'task-missed')), both],
      [dismissRoute('n-1')]: done,
    });
    await loaded(2);

    await userEvent.click(dismiss());
    await loaded(1);
    expect(dismiss()).toHaveFocus();
    await waitFor(() => expect(screen.getByTestId('waiting')).toHaveTextContent('1'));

    // The next answer still holds it.
    await act(async () => announceNoticesChanged());
    expect(notices()).toHaveLength(1);
    expect(screen.getByTestId('waiting')).toHaveTextContent('1');
  });

  it('keeps a notice whose dismissal did not work, and says so', async () => {
    open({ [NOTICES]: pending(taskNotice('n-1', 'reminder')), [dismissRoute('n-1')]: problem(503, 'x') });
    await loaded(1);
    await click(dismiss());

    expect(within(notices()[0]).getByRole('alert')).toHaveTextContent('The notice could not be dismissed. Try again.');
    expect(screen.getByTestId('waiting')).toHaveTextContent('1');
  });

  it('reads a record once, and again only when the person refreshes', async () => {
    open({ [NOTICES]: pending(taskNotice('n-1', 'reminder')) });
    await screen.findByText('Respond to Office Action');
    retrieveRecord.mockRejectedValue(new Error('no access'));

    await act(async () => announceNoticesChanged());
    expect(retrieveRecord).toHaveBeenCalledTimes(1);
    expect(screen.getByText('Respond to Office Action')).toBeInTheDocument();

    await click(screen.getByRole('button', { name: 'Refresh' }));
    expect(await screen.findByText(NOT_READABLE)).toBeInTheDocument();
    expect(screen.queryByText('Respond to Office Action')).not.toBeInTheDocument();
  });

  it('moves the focus to Refresh when the last one has gone', async () => {
    open({ [NOTICES]: [pending(taskNotice('n-1', 'reminder'))], [dismissRoute('n-1')]: done });
    await loaded(1);
    await userEvent.click(dismiss());

    await waitFor(() => expect(screen.getByRole('button', { name: 'Refresh' })).toHaveFocus());
  });

  it('reads once for notices that arrive together', async () => {
    const { bff } = open({ [NOTICES]: [pending(), pending(), pending(), pending(taskNotice('n-1', 'reminder'))] });
    await screen.findByText('You have no notices.');
    const before = bff.calls('GET', '/api/notifications/pending').length;
    jest.useFakeTimers();
    announceNoticesArrived();
    announceNoticesArrived();
    announceNoticesArrived();
    await act(async () => void jest.advanceTimersByTime(ARRIVALS_WINDOW_MS));
    jest.useRealTimers();

    await loaded(1);
    // One read each for the count and the tab.
    expect(bff.calls('GET', '/api/notifications/pending')).toHaveLength(before + 2);
  });

  it('shows a long list in parts, and reads only the records it shows', async () => {
    const many = Array.from({ length: NOTICES_STEP + 3 }, (_, at) => taskNotice(`n-${at}`, 'reminder'));
    open({ [NOTICES]: pending(...many) });
    await loaded(NOTICES_STEP);
    expect(retrieveRecord).toHaveBeenCalledTimes(NOTICES_STEP);

    await act(async () =>
      seen[seen.length - 1]([{ isIntersecting: true } as IntersectionObserverEntry], {} as IntersectionObserver)
    );

    expect(notices()).toHaveLength(NOTICES_STEP + 3);
    expect(screen.queryByTestId('docketing-notices-more')).not.toBeInTheDocument();
  });
});

it('counts again when the tab opens after a count that did not work', async () => {
  mockFetch = fakeBff({ [NOTICES]: [problem(503, 'x'), pending(taskNotice('n-1', 'reminder'))] }).fetch;
  const Host: React.FC<{ opened: boolean }> = ({ opened }) => (
    <FluentProvider theme={webLightTheme}>
      <Waiting />
      {opened ? <DocketingWidget data={null} widgetType="docketing" /> : null}
    </FluentProvider>
  );
  const { rerender } = render(<Host opened={false} />);
  await act(async () => {});
  expect(screen.getByTestId('waiting')).toHaveTextContent('null');

  rerender(<Host opened />);
  await waitFor(() => expect(screen.getByTestId('waiting')).toHaveTextContent('1'));
});

it('goes on counting while the session renews its token', async () => {
  const bff = fakeBff({ [NOTICES]: [pending(taskNotice('n-1', 'reminder')), pending()] });
  const Renewing: React.FC<{ isAuthenticated: boolean }> = ({ isAuthenticated }) => (
    <>
      {String(
        useWaitingNoticeCount({ isAuthenticated, authenticatedFetch: bff.fetch, bffBaseUrl: 'https://bff.example' })
      )}
    </>
  );
  const { container, rerender } = render(<Renewing isAuthenticated />);
  await waitFor(() => expect(container).toHaveTextContent('1'));

  rerender(<Renewing isAuthenticated={false} />);
  await act(async () => announceNoticesChanged());
  expect(container).toHaveTextContent('0');
});

it('reads nothing before the person is signed in', async () => {
  const bff = fakeBff({});
  const Early: React.FC = () => (
    <>
      {String(
        useWaitingNoticeCount({
          isAuthenticated: false,
          authenticatedFetch: bff.fetch as never,
          bffBaseUrl: 'https://bff.example',
        })
      )}
    </>
  );
  const { container } = render(<Early />);
  await act(async () => {});
  expect(container).toHaveTextContent('null');
  expect(bff.sent).toHaveLength(0);
});

it('does not read again because the session hands out a new fetch', async () => {
  const bff = fakeBff({ [NOTICES]: pending(taskNotice('n-1', 'reminder')) });
  const Changing: React.FC = () => (
    <>
      {String(
        useWaitingNoticeCount({
          isAuthenticated: true,
          authenticatedFetch: ((url: string, init?: RequestInit) => bff.fetch(url, init)) as never,
          bffBaseUrl: 'https://bff.example',
        })
      )}
    </>
  );
  const { container, rerender } = render(<Changing />);
  await waitFor(() => expect(container).toHaveTextContent('1'));
  rerender(<Changing />);
  await act(async () => {});
  expect(bff.sent).toHaveLength(1);
});
