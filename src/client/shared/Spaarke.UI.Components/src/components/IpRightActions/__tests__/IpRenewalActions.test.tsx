/**
 * @jest-environment ./jest.newYorkEnvironment.js
 *
 * IpRenewalActions.test.tsx - what the page shows for "Close period", "Closed by mistake" and "Record true outcome"
 * (spaarke-ip-module-r1, slice S9).
 *
 * Drives the real page with a fake BFF, at 21:00 on 9 March 2027 in New York (UTC: the 10th):
 *   1. Each command from its preview through the confirmation to exactly one request.
 *   2. "Not available", another refusal and a failed read: plain words, and no way to send.
 *   3. After "changed" the period is read again, nothing typed is lost, and nothing is sent until the person confirms again.
 *   4. A second press sends nothing; a lost answer is repeated with the identical request.
 *   5. The administrator's way: only for a report that can't be used, only when chosen, and not to a person whom the server refuses as no
 *      IP administrator. When that can't be checked it is offered, and the server decides.
 *   6. Focus and announcements.
 *   7. The change of the decision on a period.
 *   8. A payment under way at a close.
 *
 * ADR-038 class: MAINTAIN - the only way a person closes a renewal period and corrects it.
 */
import * as React from 'react';
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';

import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import { IpRenewalActions } from '../IpRenewalActions';
import type { IpRenewalAction } from '../ipRenewalActionsService';

const ID = '10000000-0000-4000-8000-000000000001';
const STATEMENT = '20000000-0000-4000-8000-000000000002';
const VERSION = '9007199254740993';
const NEXT_VERSION = '9007199254740995';

const response = (status: number, body: unknown = {}): Response =>
  ({
    ok: status < 300,
    status,
    json: async () => body,
    text: async () => JSON.stringify(body),
  }) as unknown as Response;
const refused = (status: number, errorCode?: string, detail = "'rowVersion' internal") =>
  response(status, { title: 'Conflict', detail, errorCode });
const refusal = (code: string, detail = 'The server says why.') => ({ code, detail });

const closeBody = (over: Record<string, unknown> = {}) => ({
  period: 5,
  dueDate: '2027-03-01',
  lastPayableDate: '2027-09-01',
  outcome: 'NONE',
  rowVersion: VERSION,
  answers: [
    { outcome: 'PAID_OTHER_CHANNEL', available: true },
    { outcome: 'NOT_PAYABLE', available: true },
  ],
  refusal: null,
  closesOpenTasks: true,
  ...over,
});
const mistakeBody = (over: Record<string, unknown> = {}) => ({
  period: 5,
  dueDate: '2027-03-01',
  lastPayableDate: '2027-09-01',
  outcome: 'PAID_OTHER_CHANNEL',
  paidOn: null,
  rowVersion: VERSION,
  stated: null,
  statementRefusal: null,
  answers: [],
  ...over,
});
const statedBody = (over: Record<string, unknown> = {}) =>
  mistakeBody({
    stated: { statementId: STATEMENT, statedOn: '2027-03-05T15:00:00Z', trusted: true },
    statementRefusal: refusal('ip_renewal_mistake_already_stated'),
    answers: ['PAID', 'PAID_OTHER_CHANNEL', 'NOT_PAYABLE', 'ABANDONED'].map(outcome => ({ outcome, refusal: null })),
    ...over,
  });
const untrustedBody = () =>
  statedBody({
    stated: { statementId: STATEMENT, statedOn: null, trusted: false },
    answers: ['PAID', 'ABANDONED'].map(outcome => ({ outcome, refusal: refusal('ip_renewal_mistake_not_trusted') })),
  });

interface ISetup {
  action: IpRenewalAction;
  /** Answers per preview; the last one stays. */
  previews: Array<Response | Error>;
  /** Answers per POST; the last one stays. */
  changes?: Array<Response | Error | Promise<Response>>;
  /** Answers to who the person is; the last one stays. */
  administrator?: Response | Error | Array<Response | Error>;
}

function renderPage({ action, previews, changes = [response(200)], administrator }: ISetup) {
  const posts: Array<{ url: string; raw: string }> = [];
  const gets: string[] = [];
  const next = <T,>(list: T[], done: number): T => list[Math.min(done, list.length - 1)];
  const answer = async (given: Response | Error | Promise<Response>) => {
    if (given instanceof Error) throw given;
    return given;
  };
  const fetch = jest.fn(async (url: string, init?: RequestInit) => {
    if (init?.method === 'POST') {
      posts.push({ url, raw: init.body as string });
      return answer(next(changes, posts.length - 1));
    }
    gets.push(url);
    if (url.endsWith('/api/ip/admin/numbering')) {
      const asked = gets.filter(g => g.endsWith('/numbering')).length - 1;
      return answer(next([administrator ?? response(500)].flat(), asked));
    }
    return answer(next(previews, gets.filter(g => !g.endsWith('/numbering')).length - 1));
  });
  const onClose = jest.fn();
  renderWithProviders(
    <IpRenewalActions
      renewalId={ID}
      action={action}
      authenticatedFetch={fetch}
      bffBaseUrl="https://bff.example.test"
      onClose={onClose}
    />
  );
  return { posts, gets, onClose };
}

const button = (name: string | RegExp) => screen.queryByRole('button', { name });
const press = async (name: string | RegExp) => {
  await act(async () => {
    fireEvent.click(screen.getByRole('button', { name }));
  });
};
const type = (label: RegExp, value: string) => fireEvent.change(screen.getByLabelText(label), { target: { value } });
const choose = (name: string) => fireEvent.click(screen.getByRole('radio', { name }));
const period = () => screen.getByRole('status', { name: 'Renewal period' });
const shown = () => within(period()).findByText('Renewal period 5, due 1 March 2027');

async function confirmClose() {
  await shown();
  choose('Not payable');
  type(/^Reason/, 'Fee waived');
  await press('Continue');
}

beforeEach(() => {
  jest.useFakeTimers({
    now: new Date('2027-03-10T02:00:00Z'),
    doNotFake: ['setTimeout', 'setInterval', 'queueMicrotask', 'nextTick'],
  });
  Element.prototype.scrollIntoView = jest.fn();
});
afterEach(() => jest.useRealTimers());

describe('Close period', () => {
  it('shows the period, takes an answer and a reason, asks, and sends exactly that', async () => {
    const { posts, onClose } = renderPage({ action: 'close', previews: [response(200, closeBody())] });
    await shown();
    expect(within(period()).getByText('State: Open')).toBeTruthy();
    expect(button('Continue')).toHaveProperty('disabled', true);
    choose('Not payable');
    expect(button('Continue')).toHaveProperty('disabled', true);
    type(/^Reason/, ' Fee waived ');
    await press('Continue');

    const heading = screen.getByRole('heading', { name: 'Close period 5, due 1 March 2027, as "Not payable"?' });
    expect(document.activeElement).toBe(heading);
    expect(screen.getByText('The open Tasks of this period are closed with it.')).toBeTruthy();
    expect(screen.getByText('Reason: Fee waived')).toBeTruthy();
    expect(posts).toHaveLength(0);

    await press('Close period');
    expect(posts).toEqual([
      {
        url: `https://bff.example.test/api/ip/renewals/${ID}/close-period`,
        raw: JSON.stringify({ outcome: 'NOT_PAYABLE', reason: 'Fee waived', rowVersion: VERSION }),
      },
    ]);
    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
  });

  it('says nothing of Tasks when the server does not', async () => {
    renderPage({ action: 'close', previews: [response(200, closeBody({ closesOpenTasks: false }))] });
    await confirmClose();
    expect(screen.queryByText(/Tasks of this period/)).toBeNull();
  });

  it('offers only the answers that are available', async () => {
    const answers = [
      { outcome: 'PAID_OTHER_CHANNEL', available: true },
      { outcome: 'NOT_PAYABLE', available: false },
    ];
    renderPage({ action: 'close', previews: [response(200, closeBody({ answers }))] });
    await shown();
    expect(screen.getAllByRole('radio').map(r => (r as HTMLInputElement).value)).toEqual(['PAID_OTHER_CHANNEL']);
  });

  it('"Back" keeps the answers, sends nothing and puts the focus on "Continue"', async () => {
    const { posts } = renderPage({ action: 'close', previews: [response(200, closeBody())] });
    await confirmClose();
    await press('Back');
    expect(screen.getByLabelText(/^Reason/)).toHaveProperty('value', 'Fee waived');
    expect(screen.getByRole('radio', { name: 'Not payable' })).toHaveProperty('checked', true);
    expect(document.activeElement).toBe(button('Continue'));
    expect(posts).toHaveLength(0);
  });

  it.each([
    ['never_planned', 'The rules engine never planned this period, so there was no Task to close.'],
    ['ended_not_paid', "This renewal period ended without payment, so its Task can't be closed as paid."],
    ['switched_off', 'This was saved, but renewals are switched off, so no Task or next period was planned.'],
    [
      'task_closed',
      'This was saved, but the Task for it has already been closed. Please check whether something still needs to be done.',
    ],
    ['unassigned', 'The Task was created, but nobody is assigned to it.'],
  ])(
    'an answer about the Tasks that sending again does not change (%s) is said, and no other try is offered',
    async (followUp, text) => {
      const { posts, onClose } = renderPage({
        action: 'close',
        previews: [response(200, closeBody())],
        changes: [response(200, { followsWithDailyCheck: true, followUp })],
      });
      await confirmClose();
      await press('Close period');
      expect((await screen.findByRole('alert')).textContent).toBe(`The period is closed${text}`);
      expect(button('Send again')).toBeNull();
      expect(onClose).not.toHaveBeenCalled();
      await press('Close');
      expect(onClose).toHaveBeenCalledTimes(1);
      expect(posts).toHaveLength(1);
    }
  );

  it('Tasks that were not updated: "Send again" sends the identical request, and the period stays closed when that fails', async () => {
    const notTaken = { followsWithDailyCheck: true, followUp: 'not_taken' };
    const { posts, gets, onClose } = renderPage({
      action: 'close',
      previews: [response(200, closeBody())],
      changes: [
        response(200, notTaken),
        refused(500, 'ip_renewal_close_not_confirmed'),
        response(200, notTaken),
        response(200, { followsWithDailyCheck: false, followUp: null }),
      ],
    });
    await confirmClose();
    await press('Close period');
    const said = () => screen.getByRole('alert').textContent;
    expect(said()).toMatch(/The period is closed.*were not updated yet\. Send it again to try once more\./);
    expect(said()).not.toMatch(/did not work/);

    await press('Send again');
    expect(said()).toMatch(/The period is closed.*Sending it again did not work\. What is recorded stays recorded\./);
    await press('Send again');
    expect(said()).not.toMatch(/did not work/);
    expect(onClose).not.toHaveBeenCalled();
    await press('Send again');
    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
    expect(posts).toHaveLength(4);
    expect(new Set(posts.map(p => p.url + p.raw)).size).toBe(1);
    expect(gets).toHaveLength(1);
  });

  it('a rest that is not confirmed is said so, without a promise', async () => {
    renderPage({
      action: 'close',
      previews: [response(200, closeBody())],
      changes: [response(200, { followsWithDailyCheck: true, followUp: 'not_confirmed' })],
    });
    await confirmClose();
    await press('Close period');
    expect((await screen.findByRole('alert')).textContent).toMatch(/The period is closed.*could not be confirmed\./);
    expect(button('Send again')).toBeTruthy();
  });

  it.each<[string, Response | Error, RegExp]>([
    ['not available', refused(503, 'ip_renewal_close_not_available'), /This is not available now/],
    ['an older server', response(404), /This is not available now/],
    [
      'a check that failed',
      refused(503, 'ip_renewal_tasks_unreadable'),
      /The Tasks of this period could not be checked/,
    ],
    ['no connection', new TypeError('failed'), /The server gave no clear answer/],
    ['an answer that is no period', response(200, {}), /The server gave no clear answer/],
  ])('%s: a clear text and nothing to send', async (_, answer, text) => {
    const { gets } = renderPage({ action: 'close', previews: [answer, response(200, closeBody())] });
    await within(period()).findByText(text);
    expect(period().textContent).not.toMatch(/rowVersion|ip_/);
    expect(button('Continue')).toBeNull();
    expect(screen.queryByRole('radio')).toBeNull();
    await press('Check again');
    await shown();
    expect(gets).toHaveLength(2);
  });

  it('a Task that is being closed: who and since when, in the words of the server', async () => {
    const detail = "The close of the Task 'Pay fee' was started by A. Person on 2027-03-08 and is not finished.";
    const body = closeBody({ refusal: refusal('ip_renewal_task_close_in_progress', detail) });
    renderPage({ action: 'close', previews: [response(200, body)] });
    await within(period()).findByText(new RegExp("The close of the Task 'Pay fee' was started by A\\. Person"));
    expect(button('Continue')).toBeNull();
  });

  it.each([
    ['NOT_PAID', 'State: Not paid'],
    ['OPT100000007', 'State: Another result'],
    ['', 'State: Another result'],
  ])(
    'a period that is closed with %s: its state in words, never as abandoned, and it is no answer to choose',
    async (outcome, state) => {
      const body = closeBody({ outcome, refusal: refusal('ip_renewal_period_not_open', 'This period is not open.') });
      renderPage({ action: 'close', previews: [response(200, body)] });
      await within(period()).findByText(state);
      expect(document.body.textContent).not.toMatch(/abandoned/i);
      expect(screen.queryByRole('radio', { name: 'Not paid' })).toBeNull();
      expect(button('Continue')).toBeNull();
    }
  );
});

describe('after an answer of the server', () => {
  it('"changed": the period is read again, the answers stay, and the next request has the new version', async () => {
    const { posts, gets } = renderPage({
      action: 'close',
      previews: [
        response(200, closeBody()),
        response(200, closeBody({ rowVersion: NEXT_VERSION, outcome: 'ON_HOLD' })),
      ],
      changes: [refused(409, 'ip_change_conflict'), response(200)],
    });
    await confirmClose();
    await press('Close period');

    expect((await screen.findByRole('alert')).textContent).toMatch(/The renewal changed in the meantime/);
    await within(period()).findByText('State: On hold');
    expect(gets).toHaveLength(2);
    expect(posts).toHaveLength(1);
    expect(screen.getByLabelText(/^Reason/)).toHaveProperty('value', 'Fee waived');
    expect(screen.getByRole('radio', { name: 'Not payable' })).toHaveProperty('checked', true);

    await press('Continue');
    await press('Close period');
    expect(JSON.parse(posts[1].raw).rowVersion).toBe(NEXT_VERSION);
  });

  it('nothing can be sent from the period shown before while it is read again', async () => {
    let answer: (r: Response) => void = () => undefined;
    const { posts } = renderPage({
      action: 'close',
      previews: [response(200, closeBody()), new Promise<Response>(r => (answer = r)) as unknown as Response],
      changes: [refused(409, 'ip_change_conflict')],
    });
    await confirmClose();
    await press('Close period');
    await screen.findByRole('alert');
    expect(button('Continue')).toHaveProperty('disabled', true);
    await act(async () => answer(response(200, closeBody())));
    expect(button('Continue')).toHaveProperty('disabled', false);
    expect(posts).toHaveLength(1);
  });

  it('an answer that is not available any more: the text, and what was typed can still be copied', async () => {
    renderPage({
      action: 'close',
      previews: [
        response(200, closeBody()),
        response(200, closeBody({ refusal: refusal('ip_renewal_already_closed') })),
      ],
      changes: [refused(409, 'ip_renewal_already_closed')],
    });
    await confirmClose();
    await press('Close period');
    await within(period()).findByText('This period is already closed');
    expect(screen.getByLabelText(/^Reason/)).toHaveProperty('value', 'Fee waived');
    expect(button('Continue')).toHaveProperty('disabled', true);
  });

  it('two presses send one request', async () => {
    let answer: (r: Response) => void = () => undefined;
    const { posts } = renderPage({
      action: 'close',
      previews: [response(200, closeBody())],
      changes: [new Promise<Response>(r => (answer = r))],
    });
    await confirmClose();
    const send = screen.getByRole('button', { name: 'Close period' });
    await act(async () => {
      fireEvent.click(send);
      send.click();
    });
    expect(posts).toHaveLength(1);
    expect(send).toHaveProperty('disabled', true);
    await act(async () => answer(response(200)));
    expect(posts).toHaveLength(1);
  });

  it('a lost answer: only the identical request can be sent, until one settles it', async () => {
    const { posts, gets, onClose } = renderPage({
      action: 'close',
      previews: [response(200, closeBody())],
      changes: [new TypeError('failed'), refused(503, 'ip_renewal.busy'), response(200)],
    });
    await confirmClose();
    await press('Close period');
    expect((await screen.findByRole('alert')).textContent).toMatch(/It is not known whether this was recorded/);
    expect(button('Close period')).toHaveProperty('disabled', true);
    expect(button('Back')).toHaveProperty('disabled', true);
    await press('Try again');
    // "The period was not changed" is about the repeat only: the first one is still open.
    expect(screen.getByRole('alert').textContent).toMatch(/It is not known whether this was recorded/);
    await press('Try again');
    expect(posts).toHaveLength(3);
    expect(new Set(posts.map(p => p.raw)).size).toBe(1);
    expect(gets).toHaveLength(1);
    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
  });

  it('a repeat that is refused: the text says that it is about the repeat, and the period is read again', async () => {
    const { gets } = renderPage({
      action: 'close',
      previews: [response(200, closeBody()), response(200, closeBody({ outcome: 'NOT_PAYABLE' }))],
      changes: [response(502), refused(409, 'ip_renewal_already_closed')],
    });
    await confirmClose();
    await press('Close period');
    await press('Try again');
    expect((await screen.findByRole('alert')).textContent).toMatch(/already closed.*the request that was sent again/);
    await within(period()).findByText('State: Not payable');
    expect(gets).toHaveLength(2);
  });
});

describe('Closed by mistake', () => {
  it('says that the result is wrong, and sends the reason', async () => {
    const { posts } = renderPage({ action: 'mistake', previews: [response(200, mistakeBody())] });
    await shown();
    expect(screen.queryByRole('radio')).toBeNull();
    type(/^Reason/, 'Other patent');
    await press('Continue');
    expect(screen.getByRole('heading', { name: 'Report a wrong result: period 5, due 1 March 2027?' })).toBeTruthy();
    expect(screen.getByText('It is recorded as "Paid by another channel".')).toBeTruthy();
    await press('Report as closed by mistake');
    expect(posts).toEqual([
      {
        url: `https://bff.example.test/api/ip/renewals/${ID}/closed-by-mistake`,
        raw: JSON.stringify({ reason: 'Other patent', rowVersion: VERSION }),
      },
    ]);
  });

  it('on a closed right: what to do first, and nothing to send', async () => {
    const detail = 'The right is closed. A right that is closed must be made active again first.';
    const body = mistakeBody({ statementRefusal: refusal('ip_renewal_period_not_open', detail) });
    renderPage({ action: 'mistake', previews: [response(200, body)] });
    await within(period()).findByText(/must be made active again first/);
    expect(button('Continue')).toBeNull();
  });
});

describe('Record true outcome', () => {
  it('Paid needs its date and reference; the request has both', async () => {
    const { posts, gets } = renderPage({ action: 'outcome', previews: [response(200, statedBody())] });
    await within(period()).findByText(
      'Reported as closed by mistake on 5 March 2027. The period counts as not settled.'
    );
    choose('Paid');
    type(/^Reason/, 'Receipt found');
    type(/^Reference of the payment/, 'EP-77');
    expect(button('Continue')).toHaveProperty('disabled', true);
    type(/^Paid on/, '2027-03-10'); // the 9th is today here
    expect(screen.getByText("The date can't be in the future.")).toBeTruthy();
    expect(button('Continue')).toHaveProperty('disabled', true);
    type(/^Paid on/, '2027-03-09');
    await press('Continue');
    expect(screen.getByText('Paid on 9 March 2027, reference EP-77')).toBeTruthy();
    await press('Record true outcome');
    expect(posts).toHaveLength(1);
    expect(posts[0].url).toBe(`https://bff.example.test/api/ip/renewals/${ID}/true-outcome`);
    expect(JSON.parse(posts[0].raw)).toEqual({
      statementId: STATEMENT,
      outcome: 'PAID',
      reason: 'Receipt found',
      rowVersion: VERSION,
      paidOn: '2027-03-09',
      reference: 'EP-77',
    });
    // Nobody is asked who is an administrator when the report is in order.
    expect(gets).toEqual([`https://bff.example.test/api/ip/renewals/${ID}/closed-by-mistake`]);
  });

  it.each([
    ['Paid', true],
    ['Paid by another channel', false],
    ['Not payable', false],
    ['Abandoned', true],
  ])('%s: before it is sent, the page says whether it can still be reported as a mistake', async (name, final) => {
    const { posts } = renderPage({ action: 'outcome', previews: [response(200, statedBody())] });
    await shown();
    choose(name);
    if (name === 'Paid') {
      type(/^Paid on/, '2027-03-01');
      type(/^Reference of the payment/, 'EP-77');
    }
    type(/^Reason/, 'Receipt found');
    await press('Continue');
    expect(screen.getByRole('heading', { name: new RegExp(`^Record "${name}" as the true outcome`) })).toBeTruthy();
    expect(screen.queryByText("This can't be reported as a mistake later.") !== null).toBe(final);
    expect(posts).toHaveLength(0);
  });

  it("Abandoned with a later period can't be chosen, and the page says why", async () => {
    const answers = [
      { outcome: 'PAID', refusal: null },
      { outcome: 'ABANDONED', refusal: refusal('ip_renewal_abandon_later_period') },
    ];
    renderPage({ action: 'outcome', previews: [response(200, statedBody({ answers }))] });
    await shown();
    expect(screen.getByRole('radio', { name: 'Abandoned' })).toHaveProperty('disabled', true);
    expect(screen.getByText(/^Abandoned: This period can't be recorded as abandoned\./)).toBeTruthy();
  });

  it('nothing is reported: the text, and nothing to send', async () => {
    renderPage({ action: 'outcome', previews: [response(200, mistakeBody())] });
    await within(period()).findByText('This period is not reported as closed by mistake');
    expect(button('Continue')).toBeNull();
  });
});

describe("a report that can't be used", () => {
  const YES = response(200, {});
  const NO = response(403, { reasonCode: 'ip_administrator_required' });

  it('an IP administrator chooses their own way, and it goes to their route', async () => {
    const { posts } = renderPage({ action: 'outcome', previews: [response(200, untrustedBody())], administrator: YES });
    await shown();
    await screen.findByRole('button', { name: 'Record as IP administrator' });
    expect(screen.queryByRole('radio')).toBeNull();
    expect(button('Continue')).toBeNull();

    await press('Record as IP administrator');
    expect(document.activeElement).toBe(screen.getByRole('radio', { name: 'Paid' }));
    choose('Abandoned');
    type(/^Reason/, 'Checked with the office');
    await press('Continue');
    await press('Record true outcome');
    expect(posts).toEqual([
      {
        url: `https://bff.example.test/api/ip/admin/renewals/${ID}/true-outcome`,
        raw: JSON.stringify({
          statementId: STATEMENT,
          outcome: 'ABANDONED',
          reason: 'Checked with the office',
          rowVersion: VERSION,
        }),
      },
    ]);
  });

  it('a person whom the server refuses is told whom to ask, has nothing to send, and can check again', async () => {
    const administrator = [NO, YES];
    const { gets } = renderPage({ action: 'outcome', previews: [response(200, untrustedBody())], administrator });
    await within(period()).findByText(/Ask an IP administrator to record its true outcome/);
    expect(button('Record as IP administrator')).toBeNull();
    expect(button('Continue')).toBeNull();

    await press('Check again');
    await screen.findByRole('button', { name: 'Record as IP administrator' });
    expect(gets.filter(g => g.endsWith('/numbering'))).toHaveLength(2);
    expect(button('Check again')).toBeNull();
  });

  it.each<[string, Response | Error]>([
    ['a time-out', new TypeError('timed out')],
    ['a server error', response(500)],
    ['a server that is not available', response(503)],
    ['a 403 that does not say why', response(403)],
  ])(
    'when %s leaves open who the person is, the choice is offered, and the server decides',
    async (_, administrator) => {
      const { posts } = renderPage({
        action: 'outcome',
        previews: [response(200, untrustedBody())],
        changes: [refused(403, 'ip_administrator_required')],
        administrator,
      });
      await screen.findByRole('button', { name: 'Record as IP administrator' });
      expect(screen.getByText(/could not be checked, so the server decides when you send it\./)).toBeTruthy();
      expect(posts).toHaveLength(0);

      await press('Record as IP administrator');
      choose('Abandoned');
      type(/^Reason/, 'Checked with the office');
      await press('Continue');
      await press('Record true outcome');
      expect(posts.map(p => p.url)).toEqual([`https://bff.example.test/api/ip/admin/renewals/${ID}/true-outcome`]);
      expect((await screen.findByRole('alert')).textContent).toMatch(/Only an IP administrator can do this/);
      // What was typed stays while the period and the person are read again.
      expect(screen.getByLabelText(/^Reason/)).toHaveProperty('value', 'Checked with the office');
    }
  );

  it('an administrator whose own way is refused is not sent to an administrator', async () => {
    renderPage({
      action: 'outcome',
      previews: [response(200, untrustedBody())],
      changes: [refused(500, 'ip_renewal_mistake_not_trusted')],
      administrator: YES,
    });
    await screen.findByRole('button', { name: 'Record as IP administrator' });
    await press('Record as IP administrator');
    choose('Abandoned');
    type(/^Reason/, 'x');
    await press('Continue');
    await press('Record true outcome');
    const said = (await screen.findByRole('alert')).textContent;
    expect(said).toMatch(/The period was not changed\..*Contact support/);
    expect(said).not.toMatch(/administrator/i);
  });

  it('a report that turns out to be in order takes the ordinary way again', async () => {
    const { posts } = renderPage({
      action: 'outcome',
      previews: [response(200, untrustedBody()), response(200, statedBody())],
      changes: [refused(409, 'ip_renewal_mistake_trusted'), response(200)],
      administrator: YES,
    });
    await screen.findByRole('button', { name: 'Record as IP administrator' });
    await press('Record as IP administrator');
    choose('Abandoned');
    type(/^Reason/, 'x');
    await press('Continue');
    await press('Record true outcome');
    await waitFor(() => expect(button('Continue')).toHaveProperty('disabled', false));
    await press('Continue');
    await press('Record true outcome');
    expect(posts.map(p => p.url.includes('/admin/'))).toEqual([true, false]);
  });
});

it('a launch without a renewal reads and sends nothing', () => {
  const fetch = jest.fn();
  renderWithProviders(
    <IpRenewalActions renewalId="" action="close" authenticatedFetch={fetch} bffBaseUrl="" onClose={jest.fn()} />
  );
  expect(screen.getByRole('alert').textContent).toMatch(/No renewal was named/);
  expect(fetch).not.toHaveBeenCalled();
});

describe('Change decision', () => {
  const answer = (decision: string, over: Record<string, unknown> = {}) => ({
    decision,
    reasonRequired: false,
    followUp: null,
    refusal: null,
    ...over,
  });
  const abandon = answer('ABANDON', { reasonRequired: true });
  const decisionBody = (over: Record<string, unknown> = {}) => ({
    period: 5,
    dueDate: '2027-03-01',
    lastPayableDate: '2027-09-01',
    decision: 'PAY',
    decidedBy: 'INSTRUCTION',
    outcome: 'NONE',
    rowVersion: VERSION,
    paymentUnderWay: false,
    instructionNotice: null,
    answers: [answer('PAY'), answer('HOLD'), abandon],
    refusal: null,
    ...over,
  });
  const changed = (followUp: string | null, alreadyRecorded = false) =>
    response(200, { renewalId: ID, decision: 'HOLD', alreadyRecorded, followUp });
  const route = `https://bff.example.test/api/ip/renewals/${ID}/decision`;
  const NOTICE = 'The instruction says do not renew. Your decision applies to this period only.';
  const PAYING =
    'A payment for this period is under way. Choosing Pay records you as the person who decided; the payment goes on.';

  async function confirmHold() {
    await shown();
    choose('Hold');
    await press('Continue');
  }

  it('shows the decision now, takes another without a reason, asks, and sends exactly that', async () => {
    const { posts, gets, onClose } = renderPage({
      action: 'decision',
      previews: [response(200, decisionBody())],
      changes: [changed(null)],
    });
    await shown();
    expect(gets).toEqual([route]);
    expect(within(period()).getByText('Decision: Pay')).toBeTruthy();
    expect(within(period()).getByText('Decided by an instruction')).toBeTruthy();
    expect(within(period()).getByText('The fee can be paid until 1 September 2027')).toBeTruthy();
    expect(screen.queryByText(NOTICE)).toBeNull();
    expect(screen.queryByText(PAYING)).toBeNull();
    expect(screen.getAllByRole('radio').map(r => (r as HTMLInputElement).value)).toEqual(['PAY', 'HOLD', 'ABANDON']);
    expect(screen.getByRole('radio', { name: 'Do not pay' })).toBeTruthy();

    choose('Hold');
    expect(screen.getByText('Optional. It is kept with the record of this change.')).toBeTruthy();
    await press('Continue');
    const heading = screen.getByRole('heading', {
      name: 'Change the decision on period 5, due 1 March 2027, to "Hold"?',
    });
    expect(document.activeElement).toBe(heading);
    expect(screen.queryByText(/^Reason:/)).toBeNull();

    await press('Change decision');
    expect(posts).toEqual([{ url: route, raw: JSON.stringify({ decision: 'HOLD', rowVersion: VERSION }) }]);
    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
  });

  it('asks for a reason where the chosen answer needs one', async () => {
    const { posts } = renderPage({
      action: 'decision',
      previews: [response(200, decisionBody())],
      changes: [changed(null)],
    });
    await shown();
    choose('Do not pay');
    expect(button('Continue')).toHaveProperty('disabled', true);
    expect(screen.getByLabelText(/^Reason/)).toHaveProperty('required', true);
    choose('Hold');
    expect(button('Continue')).toHaveProperty('disabled', false);
    expect(screen.getByLabelText(/^Reason/)).toHaveProperty('required', false);
    choose('Do not pay');
    type(/^Reason/, 'Sold');
    await press('Continue');
    expect(screen.getByText('Reason: Sold')).toBeTruthy();
    await press('Change decision');
    expect(posts.map(p => p.raw)).toEqual([
      JSON.stringify({ decision: 'ABANDON', rowVersion: VERSION, reason: 'Sold' }),
    ]);
  });

  it('before a decision is chosen, a reason is asked for when every decision on offer needs one', async () => {
    const all = [answer('PAY', { reasonRequired: true }), answer('HOLD', { reasonRequired: true })];
    renderPage({ action: 'decision', previews: [response(200, decisionBody({ decision: 'ABANDON', answers: all }))] });
    await shown();
    expect(screen.getByLabelText(/^Reason/)).toHaveProperty('required', true);
    expect(screen.getByText('It is kept with the record of this change.')).toBeTruthy();
    expect(screen.queryByText(/^Optional/)).toBeNull();
  });

  it('before a decision is chosen, the reason is optional when one on offer needs none', async () => {
    renderPage({ action: 'decision', previews: [response(200, decisionBody())] });
    await shown();
    expect(screen.getByLabelText(/^Reason/)).toHaveProperty('required', false);
    expect(screen.getByText('Optional. It is kept with the record of this change.')).toBeTruthy();
  });

  it.each([
    ['the period is refused', { refusal: refusal('ip_renewal_period_not_open') }],
    [
      'each decision is refused, for reasons of its own',
      {
        answers: [
          answer('PAY', { refusal: refusal('ip_renewal_period_not_open') }),
          answer('HOLD', { refusal: refusal('ip_renewal_payment_under_way') }),
        ],
      },
    ],
  ])('says nothing of the instruction when %s', async (_, over) => {
    renderPage({ action: 'decision', previews: [response(200, decisionBody({ instructionNotice: NOTICE, ...over }))] });
    await shown();
    expect(screen.queryByText(NOTICE)).toBeNull();
  });

  it("a refused answer can't be chosen, and the page says why", async () => {
    const answers = [
      answer('PAY'),
      answer('HOLD', { refusal: refusal('ip_renewal_payment_under_way') }),
      answer('ABANDON', { reasonRequired: true, refusal: refusal('ip_renewal_payment_under_way') }),
    ];
    const body = decisionBody({ paymentUnderWay: true, instructionNotice: NOTICE, answers });
    renderPage({ action: 'decision', previews: [response(200, body)] });
    await shown();
    expect(within(period()).getByText(NOTICE)).toBeTruthy();
    expect(within(period()).getByText(PAYING)).toBeTruthy();
    expect(screen.getByRole('radio', { name: 'Hold' })).toHaveProperty('disabled', true);
    expect(screen.getByRole('radio', { name: 'Do not pay' })).toHaveProperty('disabled', true);
    expect(screen.getByRole('radio', { name: 'Pay' })).toHaveProperty('disabled', false);
    expect(
      screen.getByText(
        /Hold: A payment for this period is under way\. The period was not changed\. This page cannot stop the payment\./
      )
    ).toBeTruthy();

    choose('Pay');
    await press('Continue');
    // What follows is said again before it is sent.
    expect(screen.getByText(NOTICE)).toBeTruthy();
    expect(screen.getByText(PAYING)).toBeTruthy();
  });

  it('a period that no decision changes: the sentence of the server, and nothing to send', async () => {
    const detail = 'This period is not open, so the period was not changed.';
    const body = decisionBody({ refusal: refusal('ip_renewal_period_not_open', detail) });
    renderPage({ action: 'decision', previews: [response(200, body)] });
    await within(period()).findByText(detail);
    expect(screen.queryByRole('radio')).toBeNull();
    expect(button('Continue')).toBeNull();
  });

  it.each([
    [
      'missing_tasks_daily_check',
      'Missing Tasks are added by the next daily check. A Task that was closed earlier is not opened again.',
    ],
    ['open_tasks_stay_open', 'Open Tasks of this period stay open. Please cancel them.'],
  ])('after the change, %s is said word for word', async (followUp, text) => {
    const { onClose } = renderPage({
      action: 'decision',
      previews: [response(200, decisionBody())],
      changes: [changed(followUp)],
    });
    await confirmHold();
    await press('Change decision');
    expect((await screen.findByRole('alert')).textContent).toBe(`The decision is changed${text}`);
    expect(button('Send again')).toBeNull();
    expect(onClose).not.toHaveBeenCalled();
  });

  it.each([
    ['was already recorded', changed(null, true)],
    ['has a follow-up word that is not known here', changed('something_new')],
  ])('an answer that %s counts as done', async (_, given) => {
    const { onClose } = renderPage({ action: 'decision', previews: [response(200, decisionBody())], changes: [given] });
    await confirmHold();
    await press('Change decision');
    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
    expect(screen.getByRole('alert').textContent).toBe('The decision is changed');
  });

  it('an answer that is not confirmed is shown neither as done nor as not changed', async () => {
    const { posts, onClose } = renderPage({
      action: 'decision',
      previews: [response(200, decisionBody())],
      changes: [refused(500, 'ip_renewal_close_not_confirmed'), changed(null, true)],
    });
    await confirmHold();
    await press('Change decision');
    const said = (await screen.findByRole('alert')).textContent;
    expect(said).toMatch(/It is not known whether this was recorded/);
    expect(said).not.toMatch(/is changed|not changed/);
    expect(onClose).not.toHaveBeenCalled();
    await press('Try again');
    expect(new Set(posts.map(p => p.raw)).size).toBe(1);
    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
  });

  it('a state that could not be read is not open: the answers stay, and another decision can be sent', async () => {
    const { posts } = renderPage({
      action: 'decision',
      previews: [response(200, decisionBody())],
      changes: [refused(503, 'ip_renewal_mistake_unreadable'), changed(null)],
    });
    await confirmHold();
    await press('Change decision');
    const said = (await screen.findByRole('alert')).textContent;
    expect(said).toMatch(/The state could not be read/);
    expect(said).not.toMatch(/It is not known whether this was recorded/);
    await shown();
    expect(screen.getByRole('radio', { name: 'Hold' })).toHaveProperty('checked', true);
    choose('Pay');
    await press('Continue');
    await press('Change decision');
    expect(posts.map(p => JSON.parse(p.raw).decision)).toEqual(['HOLD', 'PAY']);
  });

  it('after a conflict the person is told to reload, and reloading reads the period again', async () => {
    const { posts, gets } = renderPage({
      action: 'decision',
      previews: [
        response(200, decisionBody()),
        response(200, decisionBody({ decision: 'ABANDON', decidedBy: 'PERSON', rowVersion: NEXT_VERSION })),
      ],
      changes: [refused(409, 'ip_change_conflict'), changed(null)],
    });
    await confirmHold();
    await press('Change decision');
    expect((await screen.findByRole('alert')).textContent).toBe(
      'The period was changed in the meantimeReload it to see its decision.Reload'
    );
    await press('Reload');
    expect(screen.queryByRole('alert')).toBeNull();
    expect(document.activeElement).toBe(period());
    await within(period()).findByText('Decision: Do not pay');
    expect(gets).toHaveLength(3);

    await press('Continue');
    await press('Change decision');
    expect(JSON.parse(posts[1].raw).rowVersion).toBe(NEXT_VERSION);
  });

  it('an older server has no such route: a clear text and nothing to send', async () => {
    renderPage({ action: 'decision', previews: [response(404)] });
    await within(period()).findByText('This is not available now');
    expect(button('Continue')).toBeNull();
  });
});

describe('a payment under way at a close', () => {
  const before = 'A payment for this period is under way. Closing the period does not stop that payment.';
  const after = 'A payment for this period was under way. Closing the period did not stop it.';

  it('is said before the close and after it, and the dialog stays open for it', async () => {
    const { onClose } = renderPage({
      action: 'close',
      previews: [response(200, closeBody({ paymentNotice: before }))],
      changes: [response(200, { followsWithDailyCheck: false, followUp: null, paymentNotice: after })],
    });
    await shown();
    expect(within(period()).getByText(before)).toBeTruthy();
    await confirmClose();
    expect(screen.getByText(before)).toBeTruthy();
    await press('Close period');
    expect((await screen.findByRole('alert')).textContent).toBe(`The period is closed${after}`);
    expect(onClose).not.toHaveBeenCalled();
  });

  it('a server without the member: nothing is said', async () => {
    const { onClose } = renderPage({ action: 'close', previews: [response(200, closeBody())] });
    await confirmClose();
    expect(screen.queryByText(/payment/i)).toBeNull();
    await press('Close period');
    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
  });
});
