/**
 * The choice of Tasks on the review card (spaarke-rules-engine-r1 task 408b-2), over the review queue routes' own client and a fake BFF.
 *
 * Pinned: the preview is read when the card offers a decision and again for another type or date, after a pause, and only the latest
 * answer counts; without a preview the card shows what it did before and Confirm works; with a cleared Task Confirm waits for a valid
 * preview; a request names Tasks only when some are cleared, and is otherwise the same to the byte; a missing or too long reason is said
 * at its field and nothing is sent; Tasks that changed are read again with the choices kept, and nothing is sent by itself; and the
 * reasons are in no draft, storage, log or address.
 */
import '@testing-library/jest-dom';
import * as React from 'react';
import { act, fireEvent, render, renderHook, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { DocketReviewCard } from '../DocketReviewCard';
import { useCardPreview } from '../DocketReviewCardPreview';
import type { PreviewAsk } from '../DocketReviewQueueWidgetModel';
import { forgetAllDrafts, keptDraft } from '../DocketReviewQueueWidgetDrafts';
import {
  CANDIDATE,
  EVENT_A,
  VERSION,
  card,
  disposition,
  fakeBff,
  hostOf,
  problem,
  stubResizeObserver,
  type Reply,
} from './DocketReviewQueueWidget.fixtures';

beforeAll(stubResizeObserver);
let warn: jest.SpyInstance;
beforeEach(() => {
  forgetAllDrafts();
  warn = jest.spyOn(console, 'warn').mockImplementation(() => {});
});
afterEach(() => jest.restoreAllMocks());

const ONE = `/${CANDIDATE}`;
const PREVIEW = `POST ${ONE}/preview`;
const CONFIRM = `POST ${ONE}/confirm`;
const CORRECT = `POST ${ONE}/correct`;

const planned = (taskId: string, overrides: Record<string, unknown> = {}) => ({
  taskId,
  dueDate: '2099-03-01',
  name: `Task ${taskId}`,
  taskClass: 'Optional',
  canBeLeftOut: true,
  reasonRequired: false,
  alternative: null,
  ...overrides,
});
const required = planned('a', { taskClass: 'Mandatory', reasonRequired: true });
const tasksOf = (tasks: unknown[], overrides: Record<string, unknown> = {}) => ({
  canLeaveOut: true,
  tasks,
  stays: [],
  laterTasks: [],
  unavailableFacts: [],
  ...overrides,
});
const PLAN = tasksOf([required, planned('b')]);
const moved = tasksOf([planned('a', { dueDate: '2099-04-01', reasonRequired: true }), planned('b')]);

function setup(routes: Record<string, Reply | Reply[]>) {
  const bff = fakeBff({ [`GET ${ONE}`]: { body: card() }, [PREVIEW]: { body: PLAN }, ...routes });
  const show = () =>
    render(
      <FluentProvider theme={webLightTheme}>
        <DocketReviewCard candidateId={CANDIDATE} host={hostOf(bff)} />
      </FluentProvider>
    );
  return { bff, show, ...show() };
}

const loaded = () => screen.findByRole('article', { name: 'Review card' });
const chosen = () => screen.findByTestId('docket-task-choice');
const box = (name: string) => screen.getByRole('checkbox', { name });
const reasonOf = (name: string) => within(screen.getByRole('group', { name })).getByRole('textbox');
const button = (name: string) => screen.getByRole('button', { name });
const notice = () => screen.getByTestId('docket-review-notice');
const state = () => screen.getByTestId('docket-review-preview-state');
const date = () => screen.getByLabelText('Office date');
const type = (field: HTMLElement, value: string) => fireEvent.change(field, { target: { value } });
const click = async (name: string) => {
  await act(async () => {
    fireEvent.click(button(name));
  });
};
const off = (name: string) => expect(button(name)).toHaveAttribute('aria-disabled', 'true');
const on = (name: string) => expect(button(name)).not.toHaveAttribute('aria-disabled', 'true');
const held = () => {
  let letGo = () => {};
  const wait = new Promise<void>(resolve => (letGo = resolve));
  return { wait, release: () => act(async () => letGo()) };
};
const UNAVAILABLE = "The Tasks can't be shown now. Nothing was changed. Try again.";
const unavailable = problem(503, 'rules.candidate.choice_unavailable');
const raw = (bff: ReturnType<typeof fakeBff>, route: string, index = 0) =>
  bff.calls('POST', `${ONE}/${route}`)[index].init.body;

describe('the preview', () => {
  it('is read once when the card is opened for a decision, and takes the place of the stored plan', async () => {
    const { bff } = setup({});
    await chosen();
    expect(bff.calls('POST', `${ONE}/preview`).map(c => c.body)).toEqual([{ version: VERSION }]);
    const section = screen.getByRole('region', { name: 'Deadlines this would create' });
    expect(within(section).getAllByRole('checkbox')).toHaveLength(2);
    expect(screen.queryByTestId('docket-review-planned-task')).not.toBeInTheDocument();
    expect(state()).toBeEmptyDOMElement();
  });

  it.each([
    ['a decided suggestion', card({}, { status: 'confirmed' }), 0],
    ['a recording that runs', card({}, { status: 'finishing' }), 0],
    ['a recording that has stopped', card({ stopReason: 'tries_spent' }, { status: 'finishing' }), 1],
    ['a card without a version', card({ version: null }), 0],
    [
      'a card with a withheld value',
      card({ facts: [{ name: 'x', value: null, valueState: 'withheld', grounding: null }] }),
      0,
    ],
  ])('of %s is read only where a decision is offered', async (_, shown, times) => {
    const { bff } = setup({ [`GET ${ONE}`]: { body: shown } });
    await loaded();
    if (times > 0) await chosen();
    else await act(async () => {});
    expect(bff.calls('POST', `${ONE}/preview`)).toHaveLength(times);
    expect(screen.queryAllByTestId('docket-task-choice')).toHaveLength(times);
  });

  it('that the server does not have changes nothing on the card', async () => {
    const { bff } = setup({ [PREVIEW]: { status: 404, body: null }, [CONFIRM]: { body: disposition() } });
    await loaded();
    expect(await screen.findByText('Respond to Office Action')).toBeInTheDocument();
    expect(screen.getAllByTestId('docket-review-planned-task')).toHaveLength(1);
    expect(state()).toBeEmptyDOMElement();
    expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
    await click('Confirm');
    expect(raw(bff, 'confirm')).toBe('{"version":"v1"}');
  });

  it.each([
    ['cannot be made', unavailable],
    ['does not arrive', { network: true }],
    ['is not of the known shape', { body: { tasks: 'x' } }],
  ])('that %s is said, can be tried again, and does not hold Confirm back', async (_, reply) => {
    const { bff } = setup({ [PREVIEW]: [reply, { body: PLAN }] });
    await loaded();
    expect(await screen.findByText(UNAVAILABLE)).toBeInTheDocument();
    expect(state()).toHaveAttribute('role', 'status');
    expect(screen.getAllByTestId('docket-review-planned-task')).toHaveLength(1);
    on('Confirm');

    await click('Try again');
    await chosen();
    expect(screen.queryByText(UNAVAILABLE)).not.toBeInTheDocument();
    // The button has gone: focus is in the section it was in.
    expect(screen.getByRole('region', { name: 'Deadlines this would create' })).toHaveFocus();
    expect(bff.calls('POST', `${ONE}/preview`)).toHaveLength(2);
  });

  it('of a card that has moved on is read again with the card', async () => {
    const { bff } = setup({
      [`GET ${ONE}`]: [{ body: card() }, { body: card({ version: 'v2' }) }],
      [PREVIEW]: [problem(409, 'rules.candidate.conflict'), { body: PLAN }],
    });
    expect(await screen.findByText('Someone changed this in the meantime.')).toBeInTheDocument();
    await click('Try again');
    await chosen();
    const sent = bff.calls('POST', `${ONE}/preview`);
    expect(sent[sent.length - 1].body).toEqual({ version: 'v2' });
  });

  it('that is refused says why, in the words of a refused decision', async () => {
    setup({ [PREVIEW]: problem(403, 'rules.candidate.not_permitted') });
    expect(await screen.findByText('You cannot record events on this right.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
  });

  it('does not hold Confirm back while it is being read', async () => {
    const { wait, release } = held();
    const { bff } = setup({ [PREVIEW]: { body: PLAN, wait }, [CONFIRM]: { body: disposition() } });
    await loaded();
    expect(state()).toHaveTextContent('Reading...');
    expect(screen.getAllByTestId('docket-review-planned-task')).toHaveLength(1);
    await click('Confirm');
    expect(raw(bff, 'confirm')).toBe('{"version":"v1"}');
    await release();
  });
});

describe('another type or date', () => {
  it('is asked for once the typing has paused, and the change is said', async () => {
    const { bff } = setup({ [PREVIEW]: [{ body: PLAN }, { body: moved }] });
    await chosen();
    await click('Correct');
    type(date(), '2026-12-02');
    type(date(), '2026-12-03');
    type(screen.getByLabelText('Event type code'), 'US.PAT.OA.FINAL.MAILED');
    expect(bff.calls('POST', `${ONE}/preview`)).toHaveLength(1);

    const said = 'The Action changed, so the Tasks were read again. Check your choices.';
    await waitFor(() => expect(screen.getByTestId('docket-task-choice-changed')).toHaveTextContent(said));
    expect(bff.calls('POST', `${ONE}/preview`).map(c => c.body)).toEqual([
      { version: VERSION },
      { version: VERSION, actionTypeCode: 'US.PAT.OA.FINAL.MAILED', officeDate: '2026-12-03' },
    ]);
    expect(screen.getAllByTestId('docket-task-choice-row')[0]).toHaveTextContent('Due 2099-04-01');
  });

  it('is not asked for while it is incomplete, nor for another fact', async () => {
    const { bff } = setup({});
    await chosen();
    await click('Correct');
    type(date(), '');
    type(screen.getByLabelText('Asset number'), '7654999');
    await act(() => new Promise(resolve => setTimeout(resolve, 700)));
    expect(bff.calls('POST', `${ONE}/preview`)).toHaveLength(1);
  });

  it('that is emptied again leaves the Tasks of the last complete one', async () => {
    const { bff } = setup({ [PREVIEW]: [{ body: PLAN }, { body: moved }, { body: PLAN }] });
    await chosen();
    await click('Correct');
    type(date(), '2026-12-03');
    await waitFor(() => expect(screen.getByText('Due 2099-04-01')).toBeInTheDocument());
    type(date(), '');
    await act(() => new Promise(resolve => setTimeout(resolve, 700)));
    expect(bff.calls('POST', `${ONE}/preview`)).toHaveLength(2);
    expect(screen.getByText('Due 2099-04-01')).toBeInTheDocument();
  });

  it('is not asked for of a card that is about to be read again', async () => {
    const { wait, release } = held();
    const { bff } = setup({
      [`GET ${ONE}`]: [{ body: card() }, { body: card({}, { status: 'corrected' }), wait }],
      [PREVIEW]: [{ body: PLAN }, { body: moved }],
      [CORRECT]: { body: disposition({ status: 'corrected' }) },
    });
    await chosen();
    await click('Correct');
    type(date(), '2026-12-03');
    await waitFor(() => expect(screen.getByText('Due 2099-04-01')).toBeInTheDocument());
    await click('Save correction and record');
    // The correction is saved and off the card; the card itself is still the earlier one.
    await act(() => new Promise(resolve => setTimeout(resolve, 700)));
    expect(bff.calls('POST', `${ONE}/preview`)).toHaveLength(2);
    await release();
    await waitFor(() => expect(screen.queryByTestId('docket-task-choice')).not.toBeInTheDocument());
    expect(bff.calls('POST', `${ONE}/preview`)).toHaveLength(2);
  });

  it('drops the choices whose Task is gone or has another date, and keeps the others with their reason', async () => {
    const { bff } = setup({
      [PREVIEW]: [{ body: tasksOf([...PLAN.tasks, planned('c')]) }, { body: moved }],
      [CORRECT]: { body: disposition({ status: 'corrected' }) },
    });
    await chosen();
    for (const one of ['Task a', 'Task b', 'Task c']) {
      fireEvent.click(box(one));
      type(reasonOf(one), `Reason of ${one}`);
    }
    await click('Correct');
    type(date(), '2026-12-03');
    // Not against the Tasks of the other date.
    off('Save correction and record');
    fireEvent.submit(screen.getByRole('form', { name: 'Correction' }));
    expect(bff.calls('POST', `${ONE}/correct`)).toHaveLength(0);

    await waitFor(() => on('Save correction and record'));
    expect(box('Task a')).toBeChecked();
    expect(box('Task b')).not.toBeChecked();
    expect(reasonOf('Task b')).toHaveValue('Reason of Task b');

    await click('Save correction and record');
    expect(bff.calls('POST', `${ONE}/correct`)[0].body).toEqual({
      actionTypeCode: null,
      officeDate: '2026-12-03',
      facts: null,
      knownActionEventIds: null,
      version: VERSION,
      leaveOut: [{ taskId: 'b', dueDate: '2099-03-01', reason: 'Reason of Task b' }],
    });
    expect(notice()).toHaveTextContent('Confirmed. The Tasks appear in a few moments, without the ones you left out.');
  });

  it('never lets an older answer take the place of a newer one', async () => {
    const { wait, release } = held();
    const { bff } = setup({ [PREVIEW]: [{ body: PLAN }, { body: tasksOf([planned('old')]), wait }, { body: moved }] });
    await chosen();
    await click('Correct');
    type(date(), '2026-12-02');
    await waitFor(() => expect(bff.calls('POST', `${ONE}/preview`)).toHaveLength(2));
    type(date(), '2026-12-03');
    await waitFor(() => expect(screen.getByText('Due 2099-04-01')).toBeInTheDocument());
    await release();
    expect(screen.getByText('Due 2099-04-01')).toBeInTheDocument();
    expect(screen.queryByText('Task old')).not.toBeInTheDocument();
  });
});

describe('what is sent', () => {
  it('is the same to the byte as before when no Task is cleared', async () => {
    const { bff } = setup({
      [CONFIRM]: [
        problem(409, 'rules.candidate.action_exists', { actionEventIds: [EVENT_A] }),
        { body: disposition() },
      ],
      [CORRECT]: { body: disposition({ status: 'corrected' }) },
    });
    await chosen();
    // Cleared and ticked again is not cleared.
    fireEvent.click(box('Task b'));
    fireEvent.click(box('Task b'));
    await click('Confirm');
    await click('Correct');
    type(date(), '2026-12-03');
    await click('Save correction and record');
    expect(raw(bff, 'confirm')).toBe('{"version":"v1"}');
    expect(raw(bff, 'correct')).toBe(
      '{"actionTypeCode":null,"officeDate":"2026-12-03","facts":null,"knownActionEventIds":null,"version":"v1"}'
    );
    expect(notice()).toHaveTextContent('Recorded. The deadlines are being calculated.');
  });

  it('names the cleared Tasks with their date and reason, also when a further Action is recorded', async () => {
    const { bff } = setup({
      [PREVIEW]: { body: tasksOf([...PLAN.tasks, planned('c')]) },
      [`GET ${ONE}`]: [{ body: card() }, { body: card() }, { body: card({}, { status: 'confirmed' }) }],
      [CONFIRM]: [
        problem(409, 'rules.candidate.action_exists', { actionEventIds: [EVENT_A] }),
        { body: disposition() },
      ],
    });
    await chosen();
    fireEvent.click(box('Task a'));
    fireEvent.click(box('Task b'));
    type(reasonOf('Task a'), 'Settled');
    await click('Confirm');
    await click('Record another one');

    const leaveOut = [
      { taskId: 'a', dueDate: '2099-03-01', reason: 'Settled' },
      { taskId: 'b', dueDate: '2099-03-01', reason: null },
    ];
    expect(bff.calls('POST', `${ONE}/confirm`).map(c => c.body)).toEqual([
      { version: VERSION, leaveOut },
      { version: VERSION, knownActionEventIds: [EVENT_A], leaveOut },
    ]);
    expect(notice()).toHaveTextContent('Confirmed. The Tasks appear in a few moments, without the ones you left out.');
    expect(screen.queryByTestId('docket-task-choice')).not.toBeInTheDocument();
  });

  it.each(['Confirm', 'Save correction and record'])('promises no Task when all were left out: %s', async button => {
    setup({
      [PREVIEW]: { body: tasksOf([planned('b')]) },
      [CONFIRM]: { body: disposition() },
      [CORRECT]: { body: disposition({ status: 'corrected' }) },
    });
    await chosen();
    fireEvent.click(box('Task b'));
    if (button !== 'Confirm') {
      await click('Correct');
      type(date(), '2026-12-03');
      await waitFor(() => on(button));
    }
    await click(button);
    expect(notice()).toHaveTextContent('Confirmed. No Tasks will be created. The Action is still recorded.');
    expect(notice()).not.toHaveTextContent('appear');
  });

  it('claims nothing about the Tasks when the decision had been taken before', async () => {
    setup({ [CONFIRM]: { body: disposition({ outcome: 'alreadyDone' }) } });
    await chosen();
    fireEvent.click(box('Task b'));
    await click('Confirm');
    expect(notice()).toHaveTextContent('This was already done.');
    expect(notice()).not.toHaveTextContent('left out');
  });

  it('names no Task where none can be left out', async () => {
    const { bff } = setup({
      [PREVIEW]: { body: tasksOf(PLAN.tasks, { canLeaveOut: false }) },
      [CONFIRM]: { body: disposition() },
    });
    await chosen();
    expect(screen.getByText("You can't leave out Tasks here. All of them are created.")).toBeInTheDocument();
    expect(screen.queryByRole('checkbox')).not.toBeInTheDocument();
    await click('Confirm');
    expect(raw(bff, 'confirm')).toBe('{"version":"v1"}');
  });
});

describe('a reason that cannot be sent', () => {
  it('is said at its field, focus goes to the first, and nothing is sent', async () => {
    const both = tasksOf([planned('b'), required, planned('c', { reasonRequired: true })]);
    const { bff } = setup({ [PREVIEW]: { body: both } });
    await chosen();
    for (const one of ['Task a', 'Task b', 'Task c']) fireEvent.click(box(one));
    expect(screen.queryByText(/legal deadline/)).not.toBeInTheDocument();
    await click('Confirm');

    expect(bff.calls('POST', `${ONE}/confirm`)).toHaveLength(0);
    expect(screen.getAllByText('Give a reason. This Task has a legal deadline.')).toHaveLength(2);
    expect(reasonOf('Task a')).toHaveFocus();
    // Asked again, it goes there again.
    button('Confirm').focus();
    await click('Confirm');
    expect(reasonOf('Task a')).toHaveFocus();
  });

  it('is too long: nothing is sent, not even for a Task that needs none', async () => {
    const { bff } = setup({});
    await chosen();
    fireEvent.click(box('Task b'));
    type(reasonOf('Task b'), 'x'.repeat(501));
    await click('Confirm');
    expect(screen.getByText('Use 500 characters or fewer.')).toBeInTheDocument();
    expect(reasonOf('Task b')).toHaveFocus();
    expect(bff.calls('POST', `${ONE}/confirm`)).toHaveLength(0);
  });

  it('is asked for at the field when the server needs one that the screen did not ask for', async () => {
    const { bff } = setup({
      [PREVIEW]: [{ body: tasksOf([planned('a'), planned('b')]) }, { body: PLAN }],
      [CONFIRM]: problem(422, 'rules.candidate.choice_reason_needed'),
    });
    await chosen();
    fireEvent.click(box('Task a'));
    await click('Confirm');
    await waitFor(() => expect(reasonOf('Task a')).toHaveFocus());
    expect(reasonOf('Task a')).toHaveAccessibleDescription(/^Give a reason\. This Task has a legal deadline\./);
    expect(bff.calls('POST', `${ONE}/confirm`)).toHaveLength(1);
  });
});

describe('with a cleared Task', () => {
  it('Confirm waits for a valid preview, says so, and is free again once every box is ticked', async () => {
    const { wait, release } = held();
    const { bff } = setup({
      [`GET ${ONE}`]: [{ body: card() }, { body: card({ version: 'v2' }) }],
      [PREVIEW]: [{ body: PLAN }, { ...unavailable, wait }],
      [`POST ${ONE}/reassign`]: { body: disposition({ status: 'open' }) },
    });
    await chosen();
    fireEvent.click(box('Task b'));
    on('Confirm');
    await click('Assign to me');

    // Another version of the card: its preview is being read, and then cannot be.
    off('Confirm');
    expect(button('Confirm')).toHaveAccessibleDescription('Reading...');
    await release();
    off('Confirm');
    expect(button('Confirm')).toHaveAccessibleDescription(UNAVAILABLE);
    await click('Confirm');
    expect(bff.calls('POST', `${ONE}/confirm`)).toHaveLength(0);

    fireEvent.click(box('Task b'));
    on('Confirm');
  });

  it('Tasks that changed are said and read again, the choices that still hold stay, and nothing is sent by itself', async () => {
    const { bff } = setup({
      [PREVIEW]: [{ body: PLAN }, { body: moved }],
      [CONFIRM]: [problem(409, 'rules.candidate.choice_not_as_planned'), { body: disposition() }],
    });
    await chosen();
    fireEvent.click(box('Task a'));
    type(reasonOf('Task a'), 'Settled');
    fireEvent.click(box('Task b'));
    type(reasonOf('Task b'), 'Not needed');
    await click('Confirm');

    expect(notice()).toHaveTextContent('The Tasks changed since you opened this. Nothing was saved. Check them again.');
    await waitFor(() => on('Confirm'));
    expect(bff.calls('POST', `${ONE}/preview`)).toHaveLength(2);
    expect(bff.calls('POST', `${ONE}/confirm`)).toHaveLength(1);
    expect(box('Task a')).toBeChecked();
    expect(reasonOf('Task b')).toHaveValue('Not needed');
    // The Action is the same, and the change is said already.
    expect(screen.getByTestId('docket-task-choice-changed')).toBeEmptyDOMElement();

    await click('Confirm');
    expect(bff.calls('POST', `${ONE}/confirm`)[1].body).toEqual({
      version: VERSION,
      leaveOut: [{ taskId: 'b', dueDate: '2099-03-01', reason: 'Not needed' }],
    });
  });

  it('a choice that a new version of the card ends is said', async () => {
    setup({
      [`GET ${ONE}`]: [{ body: card() }, { body: card({ version: 'v2' }) }],
      [PREVIEW]: [{ body: PLAN }, { body: moved }],
      [`POST ${ONE}/reassign`]: { body: disposition({ status: 'open' }) },
    });
    await chosen();
    fireEvent.click(box('Task a'));
    await click('Assign to me');
    await waitFor(() => expect(box('Task a')).toBeChecked());
    expect(screen.getByTestId('docket-task-choice-changed')).toHaveTextContent('Check your choices.');
  });

  it('a check the server could not make is not said to be unknown: nothing was changed', async () => {
    setup({ [CONFIRM]: unavailable });
    await chosen();
    fireEvent.click(box('Task b'));
    await click('Confirm');
    expect(notice()).toHaveTextContent(UNAVAILABLE);
    expect(notice()).not.toHaveTextContent('not known');
  });

  it('the boxes and reasons cannot be changed while the decision is being saved', async () => {
    const { wait, release } = held();
    setup({ [CONFIRM]: { ...problem(422, 'rules.candidate.record_refused'), wait } });
    await chosen();
    fireEvent.click(box('Task b'));
    type(reasonOf('Task b'), 'Not needed');
    await click('Confirm');
    expect(box('Task a')).toBeDisabled();
    expect(reasonOf('Task b')).toHaveAttribute('readonly');
    await release();
    expect(box('Task a')).toBeEnabled();
    expect(reasonOf('Task b')).toHaveValue('Not needed');
  });
});

describe('the reasons', () => {
  it('are gone once no decision is offered, also when one is offered again', async () => {
    const { service } = hostOf(fakeBff({ [PREVIEW]: { body: PLAN } }));
    const ask = { version: VERSION, actionTypeCode: null, officeDate: null, action: 'X', incomplete: false };
    const { result, rerender } = renderHook(
      ({ asked }: { asked: PreviewAsk | null }) => useCardPreview(service, CANDIDATE, asked),
      { initialProps: { asked: ask as PreviewAsk | null } }
    );
    await waitFor(() => expect(result.current.upToDate).toBe(true));
    act(() => result.current.setChoices(new Map([['b', { dueDate: '2099-03-01', reason: 'Settled' }]])));
    expect(result.current.choices.size).toBe(1);
    rerender({ asked: null });
    expect(result.current.choices.size).toBe(0);
    rerender({ asked: ask });
    await waitFor(() => expect(result.current.upToDate).toBe(true));
    expect(result.current.choices.size).toBe(0);
  });

  const TYPED = 'Reason-that-stays-here';

  it('are in no draft, storage, log or address, and are gone with the card', async () => {
    const logs = (['log', 'info', 'error', 'debug'] as const).map(level =>
      jest.spyOn(console, level).mockImplementation(() => {})
    );
    const stored = jest.spyOn(Storage.prototype, 'setItem');
    const { bff, show, unmount } = setup({ [CONFIRM]: problem(409, 'rules.candidate.choice_not_as_planned') });
    await chosen();
    fireEvent.click(box('Task a'));
    type(reasonOf('Task a'), TYPED);
    await click('Correct');
    type(date(), '2026-12-03');
    await click('Close correction');
    await act(async () => {
      fireEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Drop it' }));
    });
    await waitFor(() => on('Confirm'));
    await click('Confirm');
    expect(raw(bff, 'confirm')).toContain(TYPED);
    await click('Correct');
    type(date(), '2026-12-04');

    expect(keptDraft(CANDIDATE)).not.toBeNull();
    expect(JSON.stringify(keptDraft(CANDIDATE))).not.toContain(TYPED);
    expect(JSON.stringify(stored.mock.calls)).not.toContain(TYPED);
    for (const log of [warn, ...logs]) expect(JSON.stringify(log.mock.calls)).not.toContain(TYPED);
    expect(warn).toHaveBeenCalled();
    for (const [url] of bff.fetch.mock.calls) expect(url).not.toContain(TYPED);
    // The preview is asked for without them.
    for (const { body } of bff.calls('POST', `${ONE}/preview`)) expect(JSON.stringify(body)).not.toContain(TYPED);

    unmount();
    show();
    await chosen();
    expect(box('Task a')).toBeChecked();
    expect(document.body).not.toHaveTextContent(TYPED);
    expect(screen.queryByDisplayValue(TYPED)).not.toBeInTheDocument();
  });
});
