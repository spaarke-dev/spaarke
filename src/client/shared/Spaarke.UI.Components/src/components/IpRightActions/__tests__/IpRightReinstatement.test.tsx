/**
 * @jest-environment ./jest.newYorkEnvironment.js
 *
 * IpRightReinstatement.test.tsx - "Reinstate" in the "Right actions" dialog (spaarke-ip-module-r1, task 064 slice R2).
 *
 * Drives the real dialog with a fake BFF and a fake data service, at 21:00 on 23 December 2026 in New York (UTC: the 24th):
 *   1. A right closed with code LAPSED gets "Reinstate" first; every other right, and one whose reason code was not read, keeps
 *      "Change stage". Correcting the reason offers closing stages and other reasons only.
 *   2. The button is enabled only with every answer given and a preview for exactly the date in the form; a new date drops the older
 *      answer, also when it arrives late.
 *   3. The request is sent once, exactly; a refusal keeps the dialog and the answers; "period changed" and a version conflict ask the
 *      preview again and send nothing by themselves.
 *   4. A lost answer: "Try again" sends the identical request, with no new preview before it.
 *   5. A stage change refused because the right is closed as lapsed offers the reinstatement, when the right read again is that.
 *   6. An ordinary reopen shows the note about an abandoned period.
 *   7. Nothing is written through the data service.
 *   8. No way to reinstate is offered unless the server's preview says that it is available; the closed reason can still be corrected.
 *
 * ADR-038 class: MAINTAIN - the only way a lapsed right goes back to an active stage.
 */
import * as React from 'react';
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';

import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import { IpRightActionsDialog } from '../IpRightActionsDialog';
import { REINSTATEMENT_NOT_AVAILABLE, REINSTATEMENT_NOT_YET } from '../ipReinstatementService';
import type { IDataService } from '../../../types/serviceInterfaces';

const G = (n: number) => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
const RIGHT = G(1);
const [PLANNED, IN_FORCE, CLOSED] = [659490000, 659490002, 659490003];
const F = '@OData.Community.Display.V1.FormattedValue';
/** Above 2^53: a number would lose its last digit. */
const VERSION = '9007199254740993';
const NOTE = /If the last renewal period was abandoned, no renewals are planned until that decision is changed\./;

const response = (body: unknown, status = 200): Response =>
  ({
    ok: status >= 200 && status < 300,
    status,
    json: async () => body,
    text: async () => (body === undefined ? '' : JSON.stringify(body)),
  }) as unknown as Response;
const refusal = (status: number, errorCode: string | undefined, detail: string, title = 'Refused') =>
  response({ title, detail, errorCode }, status);

const row = (over: Record<string, unknown> = {}) => ({
  sprk_name: 'Widget patent',
  sprk_iptype: 659490000,
  _sprk_stageid_value: G(29),
  [`_sprk_stageid_value${F}`]: 'Ended',
  sprk_lifecycle: CLOSED,
  _sprk_closedreasonid_value: G(42),
  [`_sprk_closedreasonid_value${F}`]: 'Not renewed',
  ...over,
});
const closedAs = (reason: number) => row({ _sprk_closedreasonid_value: G(reason) });
const IN_FORCE_ROW = row({
  _sprk_stageid_value: G(22),
  sprk_lifecycle: IN_FORCE,
  _sprk_closedreasonid_value: null,
});

const STAGE_ROWS = [
  { sprk_ipstage_refid: G(20), sprk_code: 'DRAFT', sprk_name: 'Draft', sprk_lifecycle: PLANNED, sprk_order: 10 },
  { sprk_ipstage_refid: G(22), sprk_code: 'GRANTED', sprk_name: 'Granted', sprk_lifecycle: IN_FORCE, sprk_order: 30 },
  { sprk_ipstage_refid: G(23), sprk_code: 'WILL_LAPSE', sprk_name: 'Let go', sprk_lifecycle: IN_FORCE, sprk_order: 40 },
  { sprk_ipstage_refid: G(29), sprk_code: 'ENDED', sprk_name: 'Ended', sprk_lifecycle: CLOSED, sprk_order: 90 },
];
// The names say nothing about a lapse on purpose, and one says it wrongly: only the code counts.
const REASON_ROWS = [
  { sprk_ipclosedreason_refid: G(42), sprk_code: 'LAPSED', sprk_name: 'Not renewed' },
  { sprk_ipclosedreason_refid: G(41), sprk_code: 'EXPIRED', sprk_name: 'Lapsed at full term' },
  { sprk_ipclosedreason_refid: G(40), sprk_code: 'ABANDONED', sprk_name: 'Given up' },
];

const PREVIEW = {
  lapsedPeriod: 5 as number | null,
  lapsedPeriodDueDate: '2026-03-01' as string | null,
  lapsedPeriodOpen: true as boolean | null,
  hasDesignItemRows: false,
  rowVersion: VERSION,
};

interface ICall {
  method: string;
  url: string;
  raw?: string;
}

interface ISetup {
  /** Answers to the question asked with each read of a lapsed right, whether it can be reinstated; the last one stays. */
  available?: Array<() => Promise<Response>>;
  /** The right's rows, one per read; the last one stays. */
  rows?: Record<string, unknown>[];
  reasons?: () => Promise<{ entities: Record<string, unknown>[] }>;
  /** Answers per preview; the last one stays. */
  previews?: Array<() => Promise<Response>>;
  /** Answers per POST or PATCH; the last one stays. */
  changes?: Array<() => Promise<Response>>;
  embedded?: boolean;
}

function renderDialog({ rows = [row()], reasons, previews, changes, embedded, available }: ISetup = {}) {
  const calls: ICall[] = [];
  // The first request for a preview after a read of the right is the dialog's own question; the form's come after it.
  const questions: string[] = [];
  let asksFirst = false;
  const next = <T,>(list: T[], done: number): T => list[Math.min(done, list.length - 1)];
  const of = (method: string, part = '') => calls.filter(c => c.method === method && c.url.includes(part));
  const fetch = jest.fn(async (url: string, init?: RequestInit) => {
    const method = init?.method ?? 'GET';
    if (asksFirst && url.includes('/reinstatement?')) {
      asksFirst = false;
      questions.push(url);
      return next(available ?? [async () => response(PREVIEW)], questions.length - 1)();
    }
    const done = url.includes('/reinstatement?')
      ? of('GET', '/reinstatement?').length
      : of('POST').length + of('PATCH').length;
    calls.push({ method, url, raw: init?.body as string | undefined });
    if (url.includes('/api/ip/lookups/')) return response({ items: [] });
    if (url.includes('/reinstatement?')) return next(previews ?? [async () => response(PREVIEW)], done)();
    if (method === 'POST' || method === 'PATCH') return next(changes ?? [async () => response(undefined, 204)], done)();
    throw new Error(`unexpected request ${method} ${url}`);
  });

  const write = jest.fn();
  let reads = 0;
  const retrieveRecord = jest.fn(async () => {
    asksFirst = true;
    return next(rows, reads++);
  });
  const dataService = {
    retrieveRecord,
    retrieveMultipleRecords: jest.fn(async (entity: string) => {
      if (entity === 'sprk_ipstage_ref') return { entities: STAGE_ROWS };
      if (entity === 'sprk_ipclosedreason_ref') return reasons ? reasons() : { entities: REASON_ROWS };
      return { entities: [] };
    }),
    createRecord: write,
    updateRecord: write,
    deleteRecord: write,
  } as unknown as IDataService;

  const onClose = jest.fn();
  const onChanged = jest.fn();
  renderWithProviders(
    <IpRightActionsDialog
      open
      onClose={onClose}
      onChanged={onChanged}
      rightId={RIGHT}
      dataService={dataService}
      authenticatedFetch={fetch}
      bffBaseUrl="https://bff.test"
      embedded={embedded}
    />
  );
  return {
    onClose,
    onChanged,
    write,
    retrieveRecord,
    questions,
    previews: () => of('GET', '/reinstatement?'),
    posts: () => of('POST'),
    patches: () => of('PATCH'),
  };
}

const button = (name: string) => screen.getByRole('button', { name });
const radio = (name: string) => screen.getByRole('radio', { name });
const dateInput = (name: RegExp) => screen.getByLabelText(name) as HTMLInputElement;
const setDate = (name: RegExp, value: string) => fireEvent.change(dateInput(name), { target: { value } });
const DECISION = /^Date of the office's decision/;
const stageSelect = (name = /^New stage/) => screen.getByRole('combobox', { name }) as HTMLSelectElement;
const optionsOf = (select: HTMLSelectElement) => Array.from(select.options).map(o => o.textContent);
const status = () => screen.getByRole('status', { name: 'Lapsed renewal period' });

const ready = () => screen.findByText('Widget patent');

/** Every answer but the date: the stage, and a fee that does not apply. */
function answerTheRest() {
  fireEvent.change(stageSelect(), { target: { value: G(22) } });
  fireEvent.click(radio('Not applicable'));
}

/** The whole form for one date, with its preview on screen. */
async function fill(date = '2026-12-01') {
  await ready();
  setDate(DECISION, date);
  answerTheRest();
  await within(status()).findByText(/Lapsed period: 5/);
}

const REQUEST = {
  stageId: G(22),
  reinstatedOn: '2026-12-01',
  fee: 'NOT_APPLICABLE',
  shownLapsedPeriod: 5,
  rowVersion: VERSION,
};

/** A promise the test settles. */
function later<T>() {
  let resolve: (value: T) => void = () => undefined;
  const promise = new Promise<T>(r => {
    resolve = r;
  });
  return { promise, resolve };
}
const settle = () => act(async () => void (await new Promise(resolve => setTimeout(resolve, 0))));

beforeAll(() => {
  // The date only: the timers testing-library waits with stay real.
  jest.useFakeTimers({
    now: new Date('2026-12-24T02:00:00Z'),
    doNotFake: [
      'hrtime',
      'nextTick',
      'performance',
      'queueMicrotask',
      'requestAnimationFrame',
      'cancelAnimationFrame',
      'requestIdleCallback',
      'cancelIdleCallback',
      'setImmediate',
      'clearImmediate',
      'setInterval',
      'clearInterval',
      'setTimeout',
      'clearTimeout',
    ],
  });
});
afterAll(() => {
  jest.useRealTimers();
});

describe('which rights are reinstated', () => {
  test('closed with code LAPSED: Reinstate is first and chosen, whatever the reason is called', async () => {
    renderDialog();
    await ready();
    expect(screen.getByRole('tab', { name: 'Reinstate', selected: true })).toBeInTheDocument();
    expect(screen.queryByRole('tab', { name: 'Change stage' })).not.toBeInTheDocument();
    expect(radio('Reinstate this right')).toBeChecked();
    expect(button('Reinstate')).toBeDisabled();
    expect(screen.getByRole('tab', { name: 'Set dates' })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Change key fields' })).toBeInTheDocument();
  });

  test('the new stage is an active one: not Planned, not Closed, not the one with code WILL_LAPSE', async () => {
    renderDialog();
    await ready();
    expect(optionsOf(stageSelect())).toEqual(['Choose a stage', 'Granted']);
  });

  test.each([
    ['closed for another reason, though its name says lapsed', closedAs(41)],
    ['in force', IN_FORCE_ROW],
  ])('must not fire: a right %s keeps the ordinary section', async (_name, right) => {
    renderDialog({ rows: [right] });
    await ready();
    expect(screen.getByRole('tab', { name: 'Change stage', selected: true })).toBeInTheDocument();
    expect(screen.queryByRole('radio', { name: 'Reinstate this right' })).not.toBeInTheDocument();
    expect(optionsOf(stageSelect(/^Stage/))).toHaveLength(5);
  });

  test('must not fire: when the closed reasons cannot be read, the ordinary section is shown and the server decides', async () => {
    const { patches } = renderDialog({
      reasons: async () => {
        throw new Error('Forbidden');
      },
    });
    await ready();
    fireEvent.change(stageSelect(/^Stage/), { target: { value: G(22) } });
    fireEvent.click(button('Change stage'));
    await waitFor(() => expect(patches()).toHaveLength(1));
  });

  test('Correct the closed reason: closing stages and other reasons only, through the stage route', async () => {
    const { patches, posts, onClose } = renderDialog();
    await ready();
    fireEvent.click(radio('Correct the closed reason'));
    expect(optionsOf(stageSelect(/^Stage/))).toEqual(['Choose a stage', 'Ended (Closed)']);
    const reasons = stageSelect(/^Closed reason/);
    expect(optionsOf(reasons)).toEqual(['Choose a reason', 'Lapsed at full term', 'Given up']);
    expect(button('Save closed reason')).toBeDisabled();
    fireEvent.change(reasons, { target: { value: G(41) } });
    fireEvent.click(button('Save closed reason'));
    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
    expect(patches().map(c => JSON.parse(c.raw as string))).toEqual([
      { sprk_stageid: G(29), sprk_closedreasonid: G(41) },
    ]);
    expect(posts()).toHaveLength(0);
  });
});

describe('whether reinstating is offered', () => {
  const notAvailable = async () =>
    refusal(409, 'ip_reinstatement.not_available', 'Reinstating a right is not available yet.', 'Conflict');

  /** The section of a lapsed right with nothing in it that reinstates. */
  const expectNoOffer = () => {
    expect(screen.getByRole('tab', { name: 'Change stage', selected: true })).toBeInTheDocument();
    expect(screen.queryByText(/reinstat/i)).not.toBeInTheDocument();
    expect(screen.queryByLabelText(DECISION)).not.toBeInTheDocument();
  };

  test.each<[string, () => Promise<Response>]>([
    ['the server says it is not available yet', notAvailable],
    ['the server does not have the route', async () => response(undefined, 404)],
    ['the answer cannot be read', async () => response('<html>')],
    ['the caller may not change the right', async () => refusal(403, 'record_creation.denied', 'No.')],
    ['the check failed', async () => refusal(500, 'ip_check_failed', 'No.')],
    [
      'no answer came',
      async () => {
        throw new TypeError('Failed to fetch');
      },
    ],
  ])('hidden when %s; the closed reason is corrected all the same', async (_name, answer) => {
    const { patches, posts, previews, questions, onClose } = renderDialog({ available: [answer] });
    await ready();
    expectNoOffer();
    expect(questions).toEqual([`https://bff.test/api/ip/rights/${RIGHT}/reinstatement?reinstatedOn=2026-12-23`]);
    expect(optionsOf(stageSelect(/^Stage/))).toEqual(['Choose a stage', 'Ended (Closed)']);
    const reasons = stageSelect(/^Closed reason/);
    expect(optionsOf(reasons)).toEqual(['Choose a reason', 'Lapsed at full term', 'Given up']);
    fireEvent.change(reasons, { target: { value: G(41) } });
    fireEvent.click(button('Save closed reason'));
    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
    expect(patches().map(c => JSON.parse(c.raw as string))).toEqual([
      { sprk_stageid: G(29), sprk_closedreasonid: G(41) },
    ]);
    expect([posts().length, previews().length]).toEqual([0, 0]);
  });

  test.each([
    ['ip_reinstatement.invalid', 400],
    ['ip_reinstatement.history_unreadable', 503],
  ])(
    "offered when the reinstatement's own rules answer (%s): that comes only when it is available",
    async (code, http) => {
      renderDialog({ available: [async () => refusal(http, code, 'No.')] });
      await ready();
      expect(screen.getByRole('tab', { name: 'Reinstate', selected: true })).toBeInTheDocument();
      expect(radio('Reinstate this right')).toBeChecked();
    }
  );

  test('must not fire: a right that is not closed as lapsed is not asked about', async () => {
    const { questions } = renderDialog({ rows: [closedAs(41)] });
    await ready();
    expect(questions).toHaveLength(0);
  });

  test('a stage change refused because the right is closed as lapsed: the words of the server, and no offer', async () => {
    const detail = 'This right is closed as lapsed, so nothing was changed. Reinstating a right is not available yet.';
    const { questions } = renderDialog({
      rows: [IN_FORCE_ROW, row()],
      available: [notAvailable],
      changes: [async () => refusal(400, 'ip_stage.reinstatement_required', detail)],
    });
    await ready();
    fireEvent.change(stageSelect(/^Stage/), { target: { value: G(23) } });
    fireEvent.click(button('Change stage'));
    await screen.findByText(detail);
    await waitFor(() => expect(questions).toHaveLength(1));
    await settle();
    expect(screen.queryByRole('button', { name: 'Reinstate this right' })).not.toBeInTheDocument();
  });

  test.each(['the preview', 'the request'])(
    'a page that is already open says it plainly when %s finds it not available, and Reload takes the offer away',
    async where => {
      const { posts } = renderDialog({
        available: [async () => response(PREVIEW), notAvailable],
        previews: [where === 'the preview' ? notAvailable : async () => response(PREVIEW)],
        changes: [notAvailable],
      });
      await ready();
      setDate(DECISION, '2026-12-01');
      answerTheRest();
      if (where === 'the request') {
        await within(status()).findByText(/Lapsed period: 5/);
        fireEvent.click(button('Reinstate'));
      }
      await screen.findByText(REINSTATEMENT_NOT_YET);
      expect(screen.queryByText('Conflict')).not.toBeInTheDocument();
      expect(posts()).toHaveLength(where === 'the request' ? 1 : 0);
      if (where === 'the preview') expect(button('Reinstate')).toBeDisabled();

      fireEvent.click(button('Reload'));
      await screen.findByRole('tab', { name: 'Change stage' });
      expectNoOffer();
    }
  );
});

describe('the form', () => {
  test('a full form is sent once, exactly; the dialog reports the change and closes; nothing is written through the data service', async () => {
    const { posts, patches, onClose, onChanged, write } = renderDialog();
    await fill();
    expect(within(status()).getByText('Lapsed period: 5, due 1 March 2026')).toBeInTheDocument();
    expect(
      within(status()).getByText(
        'It is still open. If you reinstate the right, the renewal Task for this period will not come back.'
      )
    ).toBeInTheDocument();
    fireEvent.click(button('Reinstate'));

    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
    expect(onChanged).toHaveBeenCalledTimes(1);
    expect(posts()).toHaveLength(1);
    expect(posts()[0].url).toBe(`https://bff.test/api/ip/rights/${RIGHT}/reinstate`);
    expect(JSON.parse(posts()[0].raw as string)).toStrictEqual(REQUEST);
    expect(patches()).toHaveLength(0);
    expect(write).not.toHaveBeenCalled();
  });

  test('embedded (the code page): the same form and button', async () => {
    const { posts, onClose } = renderDialog({ embedded: true });
    await fill();
    fireEvent.click(button('Reinstate'));
    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
    expect(posts()).toHaveLength(1);
  });

  test('none found is shown and sent as null; designs are named when there are rows for them', async () => {
    const none = {
      ...PREVIEW,
      lapsedPeriod: null,
      lapsedPeriodDueDate: null,
      lapsedPeriodOpen: null,
      hasDesignItemRows: true,
    };
    const { posts } = renderDialog({ previews: [async () => response(none)] });
    await ready();
    setDate(DECISION, '2026-12-01');
    await within(status()).findByText('No lapsed renewal period was found.');
    expect(within(status()).getByText('Renewals of individual designs are not changed by this.')).toBeInTheDocument();
    answerTheRest();
    fireEvent.click(button('Reinstate'));
    await waitFor(() => expect(posts()).toHaveLength(1));
    expect(JSON.parse(posts()[0].raw as string)).toStrictEqual({ ...REQUEST, shownLapsedPeriod: null });
  });

  test('the fee: nothing is chosen, each answer asks for what it needs, and only then the button is enabled', async () => {
    const { posts } = renderDialog();
    await ready();
    setDate(DECISION, '2026-12-01');
    await within(status()).findByText(/Lapsed period: 5/);
    fireEvent.change(stageSelect(), { target: { value: G(22) } });
    for (const name of ['Paid', 'Not paid yet', 'Not applicable']) expect(radio(name)).not.toBeChecked();
    expect(
      screen.getByText("This answer can't be changed afterwards. If it turns out to be wrong, add a task.")
    ).toBeInTheDocument();
    expect(button('Reinstate')).toBeDisabled();

    fireEvent.click(radio('Paid'));
    expect(button('Reinstate')).toBeDisabled();
    setDate(/^Paid on/, '2026-12-24');
    expect(screen.getByText("The date can't be in the future.")).toBeInTheDocument();
    expect(button('Reinstate')).toBeDisabled();
    setDate(/^Paid on/, '2026-12-23');
    expect(button('Reinstate')).toBeEnabled();
    expect(screen.queryByText('A task to pay the fee will be created.')).not.toBeInTheDocument();

    fireEvent.click(radio('Not paid yet'));
    expect(screen.getByText('A task to pay the fee will be created.')).toBeInTheDocument();
    // The paid date was given for another answer.
    expect(dateInput(/^Date\b(?! of)/).value).toBe('');
    setDate(/^Date\b(?! of)/, '2027-02-01');
    expect(radio('Pay by')).not.toBeChecked();
    expect(radio('Follow up on')).not.toBeChecked();
    expect(button('Reinstate')).toBeDisabled();
    fireEvent.click(radio('Follow up on'));
    fireEvent.click(button('Reinstate'));
    await waitFor(() => expect(posts()).toHaveLength(1));
    expect(JSON.parse(posts()[0].raw as string)).toStrictEqual({
      ...REQUEST,
      fee: 'NOT_PAID',
      feeDate: '2027-02-01',
      feeDateKind: 'FOLLOW_UP',
    });
  });

  test("the date is compared with the person's own today: the 24th is the future on the evening of the 23rd", async () => {
    const { previews } = renderDialog();
    await ready();
    setDate(DECISION, '2026-12-24');
    expect(screen.getByText("The date can't be in the future.")).toBeInTheDocument();
    await settle();
    expect(previews()).toHaveLength(0);
    setDate(DECISION, '2026-12-23');
    await within(status()).findByText(/Lapsed period: 5/);
    expect(previews().map(c => c.url.split('?')[1])).toEqual(['reinstatedOn=2026-12-23']);
  });
});

describe('the preview belongs to the date', () => {
  test('a new date clears the shown answer and disables the button until its own answer is there', async () => {
    const second = later<Response>();
    const { posts } = renderDialog({ previews: [async () => response(PREVIEW), () => second.promise] });
    await fill();
    expect(button('Reinstate')).toBeEnabled();

    setDate(DECISION, '2026-12-02');
    expect(within(status()).queryByText(/Lapsed period/)).not.toBeInTheDocument();
    expect(within(status()).getByText(/Checking the lapsed period/)).toBeInTheDocument();
    expect(button('Reinstate')).toBeDisabled();

    await act(async () => second.resolve(response({ ...PREVIEW, lapsedPeriod: 6, rowVersion: '77' })));
    await within(status()).findByText(/Lapsed period: 6/);
    fireEvent.click(button('Reinstate'));
    await waitFor(() => expect(posts()).toHaveLength(1));
    expect(JSON.parse(posts()[0].raw as string)).toStrictEqual({
      ...REQUEST,
      reinstatedOn: '2026-12-02',
      shownLapsedPeriod: 6,
      rowVersion: '77',
    });
  });

  test('back to an earlier date asks again: its old answer is not shown', async () => {
    const third = later<Response>();
    const { previews } = renderDialog({
      previews: [async () => response(PREVIEW), async () => response(PREVIEW), () => third.promise],
    });
    await fill();
    setDate(DECISION, '2026-12-02');
    await within(status()).findByText(/Lapsed period/);
    setDate(DECISION, '2026-12-01');
    await settle();
    expect(within(status()).queryByText(/Lapsed period: /)).not.toBeInTheDocument();
    expect(previews()).toHaveLength(3);
  });

  test('an answer to the older date that arrives last is dropped', async () => {
    const first = later<Response>();
    renderDialog({ previews: [() => first.promise, async () => response({ ...PREVIEW, lapsedPeriod: 6 })] });
    await ready();
    setDate(DECISION, '2026-12-01');
    setDate(DECISION, '2026-12-02');
    answerTheRest();
    await within(status()).findByText(/Lapsed period: 6/);
    await act(async () => first.resolve(response(PREVIEW)));
    await settle();
    expect(within(status()).getByText(/Lapsed period: 6/)).toBeInTheDocument();
    expect(within(status()).queryByText(/Lapsed period: 5/)).not.toBeInTheDocument();
    expect(button('Reinstate')).toBeEnabled();
  });

  test('an answer to the older date that arrives first is not shown for the new one', async () => {
    const first = later<Response>();
    const second = later<Response>();
    renderDialog({ previews: [() => first.promise, () => second.promise] });
    await ready();
    setDate(DECISION, '2026-12-01');
    setDate(DECISION, '2026-12-02');
    answerTheRest();
    await act(async () => first.resolve(response(PREVIEW)));
    await settle();
    expect(within(status()).queryByText(/Lapsed period: /)).not.toBeInTheDocument();
    expect(button('Reinstate')).toBeDisabled();
  });

  test('an older server says so, and only that; the button stays disabled', async () => {
    const { posts } = renderDialog({ previews: [async () => response(undefined, 404)] });
    await ready();
    setDate(DECISION, '2026-12-01');
    answerTheRest();
    await within(status()).findByText(REINSTATEMENT_NOT_AVAILABLE);
    expect(button('Reinstate')).toBeDisabled();
    expect(posts()).toHaveLength(0);
  });

  test('a preview the server could not answer now is shown as sent and can be asked again', async () => {
    renderDialog({
      previews: [
        async () => refusal(503, 'ip_reinstatement.history_unreadable', 'The history could not be read.'),
        async () => response(PREVIEW),
      ],
    });
    await ready();
    setDate(DECISION, '2026-12-01');
    await within(status()).findByText('The history could not be read.');
    expect(screen.queryByText(REINSTATEMENT_NOT_AVAILABLE)).not.toBeInTheDocument();
    fireEvent.click(button('Check again'));
    await within(status()).findByText(/Lapsed period: 5/);
  });
});

describe('the answer of the server', () => {
  test.each([
    [400, 'ip_reinstatement.stage_not_active', 'Choose an active stage.'],
    [403, 'record_creation.denied', 'You may not change this right.'],
    [500, 'ip_check_failed', 'A check could not be completed.'],
  ])('a %i refusal is shown as sent; the dialog and every answer stay', async (code, errorCode, detail) => {
    const { posts, previews, onClose, onChanged } = renderDialog({
      changes: [async () => refusal(code, errorCode, detail, 'The title')],
    });
    await fill();
    fireEvent.click(button('Reinstate'));
    const alert = await screen.findByRole('alert');
    expect(within(alert).getByText('The title')).toBeInTheDocument();
    expect(within(alert).getByText(detail)).toBeInTheDocument();
    expect(within(alert).queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
    expect(dateInput(DECISION).value).toBe('2026-12-01');
    expect(stageSelect().value).toBe(G(22));
    expect(radio('Not applicable')).toBeChecked();
    expect(within(status()).getByText(/Lapsed period: 5/)).toBeInTheDocument();
    expect(button('Reinstate')).toBeEnabled();
    expect(posts()).toHaveLength(1);
    expect(previews()).toHaveLength(1);
    expect(onChanged).not.toHaveBeenCalled();
    expect(onClose).not.toHaveBeenCalled();
  });

  test.each(['ip_reinstatement.period_changed', 'ip_change_conflict'])(
    '%s: the preview is asked again, nothing is sent by itself, and the next press sends what is shown now',
    async errorCode => {
      const second = later<Response>();
      const { posts, previews } = renderDialog({
        previews: [async () => response(PREVIEW), () => second.promise],
        changes: [async () => refusal(409, errorCode, 'Look again.'), async () => response(undefined, 204)],
      });
      await fill();
      fireEvent.click(button('Reinstate'));
      await screen.findByText('Look again.');
      expect(within(status()).queryByText(/Lapsed period: /)).not.toBeInTheDocument();
      expect(button('Reinstate')).toBeDisabled();

      await act(async () => second.resolve(response({ ...PREVIEW, lapsedPeriod: 6, rowVersion: '9007199254740995' })));
      await within(status()).findByText(/Lapsed period: 6/);
      await settle();
      expect(posts()).toHaveLength(1);
      expect(previews()).toHaveLength(2);
      expect(screen.getByText('Look again.')).toBeInTheDocument();
      expect(stageSelect().value).toBe(G(22));

      fireEvent.click(button('Reinstate'));
      await waitFor(() => expect(posts()).toHaveLength(2));
      expect(JSON.parse(posts()[1].raw as string)).toStrictEqual({
        ...REQUEST,
        shownLapsedPeriod: 6,
        rowVersion: '9007199254740995',
      });
    }
  );

  test('already reinstated: Reload reads the right again', async () => {
    const { retrieveRecord } = renderDialog({
      rows: [row(), IN_FORCE_ROW],
      changes: [async () => refusal(409, 'ip_reinstatement.already_reinstated', 'This right is already reinstated.')],
    });
    await fill();
    fireEvent.click(button('Reinstate'));
    fireEvent.click(within(await screen.findByRole('alert')).getByRole('button', { name: 'Reload' }));
    await screen.findByRole('tab', { name: 'Change stage' });
    expect(retrieveRecord).toHaveBeenCalledTimes(2);
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });
});

describe('a lost answer', () => {
  const noConnection = async () => {
    throw new TypeError('Failed to fetch');
  };

  test('says it is not known, locks the form, and Try again sends the identical request with no new preview', async () => {
    const { posts, previews, onClose, onChanged } = renderDialog({
      // A second preview would answer another version: the first try moved it.
      previews: [async () => response(PREVIEW), async () => response({ ...PREVIEW, rowVersion: '1' })],
      changes: [noConnection, async () => response(undefined, 204)],
    });
    await fill();
    fireEvent.click(button('Reinstate'));
    const alert = await screen.findByRole('alert');
    expect(within(alert).getByText('It is not known whether the right was reinstated')).toBeInTheDocument();
    expect(button('Reinstate')).toBeDisabled();
    expect(dateInput(DECISION)).toBeDisabled();
    expect(stageSelect()).toBeDisabled();
    expect(onChanged).not.toHaveBeenCalled();
    await settle();
    expect(posts()).toHaveLength(1);

    fireEvent.click(within(alert).getByRole('button', { name: 'Try again' }));
    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
    expect(onChanged).toHaveBeenCalledTimes(1);
    expect(posts()).toHaveLength(2);
    expect(posts()[1].raw).toBe(posts()[0].raw);
    expect(JSON.parse(posts()[1].raw as string)).toStrictEqual(REQUEST);
    expect(previews()).toHaveLength(1);
  });

  test('a save that the server could not confirm is one: its words are shown, and only the same request can be sent', async () => {
    const { posts, onClose } = renderDialog({
      changes: [
        async () => refusal(500, 'ip_save_not_confirmed', 'The save could not be confirmed.'),
        async () => response(undefined, 204),
      ],
    });
    await fill();
    fireEvent.click(button('Reinstate'));
    const alert = await screen.findByRole('alert');
    expect(within(alert).getByText('It is not known whether the right was reinstated')).toBeInTheDocument();
    expect(within(alert).getByText('The save could not be confirmed.')).toBeInTheDocument();
    expect(button('Reinstate')).toBeDisabled();
    fireEvent.click(within(alert).getByRole('button', { name: 'Try again' }));
    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
    expect(posts()[1].raw).toBe(posts()[0].raw);
  });

  test('a corrected closed reason that may have been saved: no way to the reinstatement before the right was read again', async () => {
    const { retrieveRecord } = renderDialog({
      changes: [async () => refusal(500, 'ip_save_not_confirmed', 'The save could not be confirmed.')],
    });
    await ready();
    fireEvent.click(radio('Correct the closed reason'));
    fireEvent.change(stageSelect(/^Closed reason/), { target: { value: G(41) } });
    fireEvent.click(button('Save closed reason'));
    const alert = await screen.findByRole('alert');
    expect(button('Save closed reason')).toBeDisabled();
    expect(radio('Reinstate this right')).toBeDisabled();
    expect(stageSelect(/^Closed reason/)).toBeDisabled();
    fireEvent.click(within(alert).getByRole('button', { name: 'Reload' }));
    await waitFor(() => expect(retrieveRecord).toHaveBeenCalledTimes(2));
    await ready();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(radio('Reinstate this right')).toBeEnabled();
  });

  test('the message is brought into view and keeps its full height, so its button can be reached in a small window', async () => {
    const original = Element.prototype.scrollIntoView;
    const scrolled = jest.fn();
    Element.prototype.scrollIntoView = function scrollIntoView(this: Element) {
      scrolled(this);
    };
    try {
      renderDialog({ previews: [async () => response(PREVIEW)], changes: [noConnection] });
      await fill();
      fireEvent.click(button('Reinstate'));
      const alert = await screen.findByRole('alert');
      expect(scrolled).toHaveBeenCalledWith(alert);
      expect(getComputedStyle(alert).flexShrink).toBe('0');
    } finally {
      Element.prototype.scrollIntoView = original;
    }
  });

  test.each([
    ['is lost too', noConnection],
    ['is a check that failed', async () => refusal(503, 'ip_reinstatement.record_unreadable', 'Could not be checked.')],
    [
      'finds no sign-in',
      async () => {
        throw Object.assign(new Error('x'), { name: 'AuthError', code: 'no_token' });
      },
    ],
  ])('it stays unknown when the answer to the retry %s', async (_name, second) => {
    const { posts, previews } = renderDialog({
      changes: [async () => response(undefined, 504), second, async () => response(undefined, 204)],
    });
    await fill();
    fireEvent.click(button('Reinstate'));
    fireEvent.click(await screen.findByRole('button', { name: 'Try again' }));
    await waitFor(() => expect(posts()).toHaveLength(2));
    await waitFor(() => expect(button('Try again')).toBeEnabled());
    fireEvent.click(button('Try again'));
    await waitFor(() => expect(posts()).toHaveLength(3));
    expect(posts()[2].raw).toBe(posts()[0].raw);
    expect(previews()).toHaveLength(1);
  });

  test.each([
    ['ip_reinstatement.record_unreadable', 503],
    ['ip_check_failed', 500],
    // The server answers this without looking for the first request.
    ['ip_reinstatement.not_available', 409],
  ])('a repeat answered %s stays unknown, and does not say that nothing was changed', async (code, httpStatus) => {
    const { posts } = renderDialog({
      changes: [noConnection, async () => refusal(httpStatus, code, 'It failed, so nothing was changed.')],
    });
    await fill();
    fireEvent.click(button('Reinstate'));
    fireEvent.click(await screen.findByRole('button', { name: 'Try again' }));
    await waitFor(() => expect(posts()).toHaveLength(2));
    await waitFor(() => expect(button('Try again')).toBeEnabled());
    const alert = screen.getByRole('alert');
    expect(alert).toHaveTextContent('It is not known whether the right was reinstated');
    expect(alert).not.toHaveTextContent(/nothing was changed/i);
  });

  test("the server's own words are shown when it says that it could not confirm the reinstatement", async () => {
    renderDialog({
      changes: [async () => refusal(500, 'ip_reinstatement.not_confirmed', 'The right may already be reinstated.')],
    });
    await fill();
    fireEvent.click(button('Reinstate'));
    expect(await screen.findByRole('alert')).toHaveTextContent('The right may already be reinstated.');
    expect(button('Try again')).toBeEnabled();
  });

  test('a record that blocks the reinstatement settles it: its text is shown, and no repeat is offered', async () => {
    const detail = 'An existing Decision Record blocks this. Ask an administrator to resolve it.';
    const { posts } = renderDialog({
      changes: [noConnection, async () => refusal(500, 'ip_reinstatement.blocked_by_existing_record', detail)],
    });
    await fill();
    fireEvent.click(button('Reinstate'));
    fireEvent.click(await screen.findByRole('button', { name: 'Try again' }));
    expect(await screen.findByText(detail)).toBeInTheDocument();
    expect(screen.queryByText('It is not known whether the right was reinstated')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
    expect(posts()).toHaveLength(2);
  });

  test.each([
    ['as a dialog', false],
    ['as a page', true],
  ])('closed %s while it is not known: what is behind it is told, before the close', async (_name, embedded) => {
    const { onChanged, onClose } = renderDialog({ changes: [noConnection], embedded });
    await fill();
    fireEvent.click(button('Reinstate'));
    await screen.findByRole('button', { name: 'Try again' });
    expect(onChanged).not.toHaveBeenCalled();
    fireEvent.click(button('Cancel'));
    expect(onClose).toHaveBeenCalledTimes(1);
    expect(onChanged).toHaveBeenCalledTimes(1);
    expect(onChanged.mock.invocationCallOrder[0]).toBeLessThan(onClose.mock.invocationCallOrder[0]);
  });

  test('must not fire: closed without a request, or after a refusal, nothing behind it is told of a change', async () => {
    const { onChanged, onClose } = renderDialog({
      changes: [async () => refusal(400, 'ip_reinstatement.invalid', 'Not accepted.')],
    });
    await fill();
    fireEvent.click(button('Cancel'));
    fireEvent.click(button('Reinstate'));
    await screen.findByText('Not accepted.');
    fireEvent.click(button('Cancel'));
    expect(onClose).toHaveBeenCalledTimes(2);
    expect(onChanged).not.toHaveBeenCalled();
  });

  test('a refusal by a rule settles it: the refusal is shown and the form is open again', async () => {
    const { previews } = renderDialog({
      changes: [noConnection, async () => refusal(409, 'ip_change_conflict', 'The record changed.')],
    });
    await fill();
    fireEvent.click(button('Reinstate'));
    fireEvent.click(await screen.findByRole('button', { name: 'Try again' }));
    await screen.findByText('The record changed.');
    expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
    await waitFor(() => expect(button('Reinstate')).toBeEnabled());
    expect(previews()).toHaveLength(2);
  });
});

describe('from the ordinary stage change', () => {
  const required = async () =>
    refusal(400, 'ip_stage.reinstatement_required', 'This right is closed as lapsed, so nothing was changed.');

  test('refused because the right is closed as lapsed by now: the detail, and the way to reinstate it', async () => {
    const { posts, patches } = renderDialog({ rows: [IN_FORCE_ROW, row()], changes: [required] });
    await ready();
    fireEvent.change(stageSelect(/^Stage/), { target: { value: G(23) } });
    fireEvent.click(button('Change stage'));
    await screen.findByText('This right is closed as lapsed, so nothing was changed.');
    fireEvent.click(await screen.findByRole('button', { name: 'Reinstate this right' }));
    expect(screen.getByRole('tab', { name: 'Reinstate', selected: true })).toBeInTheDocument();
    expect(radio('Reinstate this right')).toBeChecked();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(dateInput(DECISION)).toBeInTheDocument();
    expect(patches()).toHaveLength(1);
    expect(posts()).toHaveLength(0);
  });

  test('refused while correcting the reason: the offer goes to the reinstatement', async () => {
    renderDialog({ changes: [required] });
    await ready();
    fireEvent.click(radio('Correct the closed reason'));
    fireEvent.change(stageSelect(/^Closed reason/), { target: { value: G(41) } });
    fireEvent.click(button('Save closed reason'));
    fireEvent.click(await screen.findByRole('button', { name: 'Reinstate this right' }));
    expect(radio('Reinstate this right')).toBeChecked();
    expect(button('Reinstate')).toBeInTheDocument();
  });

  test('must not fire: no offer when the right read again is not closed as lapsed', async () => {
    const { retrieveRecord } = renderDialog({ rows: [IN_FORCE_ROW], changes: [required] });
    await ready();
    fireEvent.change(stageSelect(/^Stage/), { target: { value: G(23) } });
    fireEvent.click(button('Change stage'));
    await screen.findByText('This right is closed as lapsed, so nothing was changed.');
    await waitFor(() => expect(retrieveRecord).toHaveBeenCalledTimes(2));
    await settle();
    expect(screen.queryByRole('button', { name: 'Reinstate this right' })).not.toBeInTheDocument();
  });

  test('an ordinary reopen shows the note; another closing stage, Planned, or a right that is not closed does not', async () => {
    const { posts } = renderDialog({ rows: [closedAs(40)] });
    await ready();
    const select = stageSelect(/^Stage/);
    expect(screen.queryByText(NOTE)).not.toBeInTheDocument();
    fireEvent.change(select, { target: { value: G(20) } });
    expect(screen.queryByText(NOTE)).not.toBeInTheDocument();
    fireEvent.change(select, { target: { value: G(22) } });
    expect(screen.getByText(NOTE)).toBeInTheDocument();
    expect(button('Change stage')).toBeEnabled();
    expect(posts()).toHaveLength(0);
  });

  test('must not fire: a right in force that moves to another active stage has no note', async () => {
    renderDialog({ rows: [IN_FORCE_ROW] });
    await ready();
    fireEvent.change(stageSelect(/^Stage/), { target: { value: G(23) } });
    expect(screen.queryByText(NOTE)).not.toBeInTheDocument();
  });
});
