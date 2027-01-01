/**
 * QuickCloseButton: the Tasks that a close would create, and leaving some out (spaarke-rules-engine-r1 task 408b-2).
 *
 * Pinned:
 *  - the preview is read for the chosen outcome and date; only the latest answer counts; another Task starts clean;
 *  - a close that leaves nothing out never waits for the preview, and works when it failed or was refused;
 *  - Tasks are left out only against an up-to-date preview, each with a valid reason, and a missing one is asked for at its field;
 *  - after an answer that says the Task is closed, closing again sends no list; after any other failure it sends the same list;
 *  - the sentences after a close; a reason is in the request and nowhere else;
 *  - keyboard focus stays when the Tasks go away.
 */

import '@testing-library/jest-dom';
import * as React from 'react';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { QuickCloseButton, type QuickCloseButtonProps } from '../QuickCloseButton';
import { createDocketClosingService, messageForFailure } from '../docketClosingService';
import type { DocketCall } from '../docketClosingService';
import type { DocketTaskPreview } from '../../DocketTaskChoice/taskChoiceModel';
import { preview, task } from '../../DocketTaskChoice/__tests__/taskChoiceKit';
import { closed, failed, makeService, RIGHT, TASK, TASK_B } from './docketTestKit';

const PLAN = preview();
const ok = (value: DocketTaskPreview): DocketCall<DocketTaskPreview> => ({ ok: true, value });
const refused = (status: number | null, code: string | null) =>
  failed(status, code, messageForFailure(status, code, null));
const closure = (code: string) => `rules.closure.${code}`;

const UNAVAILABLE = "The Tasks can't be shown now. Nothing was closed. Try again.";
const ALREADY = 'This Task was already closed, so this selection changed nothing.';
const CANNOT = "You can't leave out Tasks here. All of them are created.";
const CHANGED = 'The Tasks changed since you opened this. Nothing was closed. Check them again.';

const ui = (service: QuickCloseButtonProps['service'], rest: Partial<QuickCloseButtonProps> = {}) => (
  <FluentProvider theme={webLightTheme}>
    <QuickCloseButton
      service={service}
      taskId={TASK}
      rightId={RIGHT}
      outcomes={['Completed', 'Waived']}
      today="2026-12-30"
      {...rest}
    />
  </FluentProvider>
);

const closeButton = () => screen.getByRole('button', { name: /^Close task$/ });
const box = (name: string) => screen.getByRole('checkbox', { name });
const findBox = (name: string) => screen.findByRole('checkbox', { name });
const reasonOf = (name: string) => within(screen.getByRole('group', { name })).getByRole('textbox');
const type = (field: HTMLElement, value: string) => fireEvent.change(field, { target: { value } });
const previewState = () => screen.getByTestId('docket-close-preview-state');
const noTasks = () => expect(screen.queryByTestId('docket-task-choice')).not.toBeInTheDocument();
const later = { timeout: 3000 };

async function pick(label: string) {
  fireEvent.click(screen.getByRole('combobox'));
  fireEvent.click(await screen.findByRole('option', { name: label }));
}
const press = async (name: string | RegExp = /^Close task$/) => {
  await act(async () => {
    fireEvent.click(screen.getByRole('button', { name }));
  });
};

/** A promise that the test answers. */
function answerLater<T>() {
  let answer: (value: T) => void = () => undefined;
  const promise = new Promise<T>(resolve => {
    answer = resolve;
  });
  return { promise, answer: (value: T) => act(async () => answer(value)) };
}

/** Outcome chosen, Tasks shown, and the optional Task b cleared with a reason. */
async function withTaskBCleared(answers: Parameters<typeof makeService>[0] = {}) {
  const service = makeService({ previewClose: ok(PLAN), ...answers });
  const view = render(ui(service));
  await pick('Completed');
  fireEvent.click(await findBox('Task b'));
  type(reasonOf('Task b'), 'Settled');
  return { service, ...view };
}

const LIST = [{ taskId: 'b', dueDate: '2099-03-01', reason: 'Settled' }];
const CLOSE = { taskId: TASK, outcome: 'Completed', rightId: RIGHT, completedDate: undefined };
const lists = (service: { close: jest.Mock }) =>
  service.close.mock.calls.map(([request]) => ('leaveOut' in request ? request.leaveOut : 'none'));

describe('what was cleared, after a preview that was refused', () => {
  const retry = () => screen.queryByRole('button', { name: 'Try again' });

  it.each(['future_completion', 'completion_before_task', 'completed_date_required'])(
    '%s: it stays, Close waits, and the corrected date sends it',
    async code => {
      const { service, rerender } = await withTaskBCleared();
      rerender(ui(service, { allowCompletedDate: true }));
      service.previewClose.mockResolvedValue(refused(400, closure(code)));
      type(screen.getByLabelText('Completion date'), '2026-12-29');
      await waitFor(() => expect(previewState()).toHaveTextContent(messageForFailure(400, closure(code), null)), later);
      expect(retry()).not.toBeInTheDocument();
      expect(box('Task b')).not.toBeChecked();
      expect(closeButton()).toHaveAttribute('aria-disabled', 'true');

      service.previewClose.mockResolvedValue(ok(PLAN));
      type(screen.getByLabelText('Completion date'), '2026-12-10');
      await waitFor(() => expect(closeButton()).not.toHaveAttribute('aria-disabled', 'true'), later);
      await press();
      expect(lists(service)).toEqual([LIST]);
    }
  );

  it.each<[number, string | null]>([
    [401, null],
    [408, null],
    [429, null],
    [503, closure('release_unavailable')],
  ])('%s %s: it stays, Close waits, and trying again sends it', async (status, code) => {
    const { service } = await withTaskBCleared();
    service.previewClose.mockResolvedValue(refused(status, code));
    await pick('Waived');
    await waitFor(() => expect(previewState()).toHaveTextContent(messageForFailure(status, code, null)), later);
    expect(closeButton()).toHaveAttribute('aria-disabled', 'true');
    service.previewClose.mockResolvedValue(ok(PLAN));
    await press('Try again');
    expect(reasonOf('Task b')).toHaveValue('Settled');
    await press();
    expect(lists(service)).toEqual([LIST]);
  });

  it('what a refusal takes away for good is said with the next Tasks', async () => {
    const { service } = await withTaskBCleared();
    service.previewClose.mockResolvedValue(refused(404, null));
    await pick('Waived');
    await waitFor(noTasks, later);
    service.previewClose.mockResolvedValue(ok(PLAN));
    await pick('Completed');
    await waitFor(() => expect(box('Task b')).toBeChecked(), later);
    expect(screen.getByTestId('docket-task-choice-changed')).toHaveTextContent(CHANGED);
  });

  it('a loss after a quiet read that failed is said', async () => {
    const { service } = await withTaskBCleared({
      close: refused(409, closure('leave_out_not_as_planned')),
    });
    service.previewClose.mockResolvedValue(refused(503, null));
    await press();
    await waitFor(() => expect(previewState()).toHaveTextContent(UNAVAILABLE), later);
    service.previewClose.mockResolvedValue(ok(preview({ tasks: [task('a')] })));
    await pick('Waived');
    await waitFor(() => expect(screen.queryByRole('checkbox', { name: 'Task b' })).not.toBeInTheDocument(), later);
    expect(screen.getByTestId('docket-task-choice-changed')).toHaveTextContent(CHANGED);
  });

  it('a loss is said when another outcome was chosen before the quiet read answered', async () => {
    const { service } = await withTaskBCleared({
      close: refused(409, closure('leave_out_not_as_planned')),
    });
    service.previewClose.mockReturnValue(new Promise(() => undefined));
    await press();
    service.previewClose.mockResolvedValue(ok(preview({ tasks: [task('a')] })));
    await pick('Waived');
    await waitFor(() => expect(screen.queryByRole('checkbox', { name: 'Task b' })).not.toBeInTheDocument(), later);
    expect(screen.getByTestId('docket-task-choice-changed')).toHaveTextContent(CHANGED);
  });

  it.each<[number | null, string | null]>([
    [503, closure('close_unconfirmed')],
    [null, null],
  ])('%s %s of the close: a failed read does not say that nothing was closed', async (status, code) => {
    const { service, rerender } = await withTaskBCleared({ close: refused(status, code) });
    rerender(ui(service, { allowCompletedDate: true }));
    await press();
    service.previewClose.mockResolvedValue(refused(null, null));
    type(screen.getByLabelText('Completion date'), '2026-12-10');
    await waitFor(
      () => expect(previewState()).toHaveTextContent('This could not be done right now. Try again.'),
      later
    );
    expect(previewState()).not.toHaveTextContent('Nothing was closed');
  });

  it('the Task that is open after all is never called closed again', async () => {
    const { service, rerender } = await withTaskBCleared({ close: refused(409, closure('already_closed')) });
    rerender(ui(service, { allowCompletedDate: true }));
    await press();
    await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent(CHANGED), later);
    service.previewClose.mockResolvedValue(refused(503, null));
    type(screen.getByLabelText('Completion date'), '2026-12-10');
    await waitFor(() => expect(previewState()).toHaveTextContent(UNAVAILABLE), later);
    expect(screen.getByRole('alert')).toHaveTextContent(CHANGED);
  });
});

describe('the preview of a close', () => {
  it('is read once an outcome is chosen, with what the close would send, and shows the Tasks', async () => {
    const service = makeService({ previewClose: ok(PLAN) });
    render(ui(service));
    expect(service.previewClose).not.toHaveBeenCalled();
    await pick('Completed');
    expect(await findBox('Task a')).toBeChecked();
    expect(service.previewClose).toHaveBeenCalledTimes(1);
    expect(service.previewClose).toHaveBeenCalledWith(CLOSE);
    expect(
      screen.getByRole('group', {
        name: "Clear the box of a Task you don't want. The others are created after you close this Task.",
      })
    ).toBeInTheDocument();
    expect(service.close).not.toHaveBeenCalled();
  });

  it('is read again for another outcome and date, and keeps a cleared Task that is still there', async () => {
    const { service, rerender } = await withTaskBCleared();
    rerender(ui(service, { allowCompletedDate: true }));
    service.previewClose.mockResolvedValue(ok(preview({ tasks: [task('b'), task('d')] })));
    type(screen.getByLabelText('Completion date'), '2026-12-10');
    expect(previewState()).toHaveTextContent('Reading...');
    expect(await screen.findByRole('checkbox', { name: 'Task d' }, later)).toBeChecked();
    expect(service.previewClose).toHaveBeenCalledTimes(2);
    expect(service.previewClose).toHaveBeenLastCalledWith({ ...CLOSE, completedDate: '2026-12-10' });
    expect(box('Task b')).not.toBeChecked();
    expect(reasonOf('Task b')).toHaveValue('Settled');
    // The person changed the date, and what they cleared is still cleared.
    expect(screen.getByTestId('docket-task-choice-changed')).toBeEmptyDOMElement();
    await press();
    expect(service.close).toHaveBeenCalledWith({ ...CLOSE, completedDate: '2026-12-10', leaveOut: LIST });
  });

  it('takes only the latest answer', async () => {
    const [first, second] = [
      answerLater<DocketCall<DocketTaskPreview>>(),
      answerLater<DocketCall<DocketTaskPreview>>(),
    ];
    const service = makeService({});
    service.previewClose.mockReturnValueOnce(first.promise).mockReturnValueOnce(second.promise);
    render(ui(service));
    await pick('Completed');
    await pick('Waived');
    await waitFor(() => expect(service.previewClose).toHaveBeenCalledTimes(2), later);
    await second.answer(ok(preview({ tasks: [task('new')] })));
    await first.answer(ok(preview({ tasks: [task('old')] })));
    expect(box('Task new')).toBeInTheDocument();
    expect(screen.queryByRole('checkbox', { name: 'Task old' })).not.toBeInTheDocument();
  });

  it('is not read again because the host made a new client', async () => {
    const { service, rerender } = await withTaskBCleared();
    const other = makeService({ previewClose: ok(PLAN) });
    rerender(ui(other));
    expect(other.previewClose).not.toHaveBeenCalled();
    expect(box('Task b')).not.toBeChecked();
    await press();
    expect(other.close).toHaveBeenCalledTimes(1);
    expect(service.close).not.toHaveBeenCalled();
  });

  it('another Task starts clean: no outcome, no Tasks, no choices, and no late answer', async () => {
    const slow = answerLater<ReturnType<typeof refused>>();
    const { service, rerender } = await withTaskBCleared();
    service.close.mockReturnValue(slow.promise);
    await press();
    rerender(ui(service, { taskId: TASK_B }));
    noTasks();
    expect(document.body).not.toHaveTextContent('Settled');
    expect(service.previewClose).toHaveBeenCalledTimes(1);
    await slow.answer(refused(503, closure('unavailable')));
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    await pick('Completed');
    expect(await findBox('Task b')).toBeChecked();
    service.close.mockResolvedValue({ ok: true, value: closed({ taskId: TASK_B }) });
    await press();
    expect(service.close).toHaveBeenLastCalledWith({ ...CLOSE, taskId: TASK_B });
    expect(lists(service)).toEqual([LIST, 'none']);
  });

  it('a close that went through after another Task was shown is told to the host, and not on the other Task', async () => {
    const slow = answerLater<unknown>();
    const service = makeService({ previewClose: ok(PLAN) });
    service.close.mockReturnValue(slow.promise);
    const onClosed = jest.fn();
    const { rerender } = render(ui(service, { onClosed }));
    await pick('Completed');
    await press();
    rerender(ui(service, { onClosed, taskId: TASK_B }));
    await slow.answer({ ok: true, value: closed() });
    expect(onClosed).toHaveBeenCalledTimes(1);
    expect(screen.queryByText(/^Closed/)).not.toBeInTheDocument();
  });
});

describe('a close that leaves nothing out', () => {
  const plain = async (service: ReturnType<typeof makeService>) => {
    expect(closeButton()).toBeEnabled();
    expect(closeButton()).not.toHaveAttribute('aria-disabled', 'true');
    await press();
    expect(service.close).toHaveBeenCalledTimes(1);
    expect(lists(service)).toEqual(['none']);
    expect(await screen.findByText('Closed as Completed.')).toBeInTheDocument();
  };

  it('works while the preview loads', async () => {
    const service = makeService({});
    service.previewClose.mockReturnValue(new Promise(() => undefined));
    render(ui(service));
    await pick('Completed');
    expect(previewState()).toHaveTextContent('Reading...');
    await plain(service);
    expect(previewState()).toBeEmptyDOMElement();
  });

  it.each([
    [null, null],
    [500, null],
    [503, closure('leave_out_unavailable')],
    [403, closure('right_not_writable')],
    [409, closure('row_changed')],
  ])('works after the preview answered %s %s', async (status, code) => {
    const service = makeService({ previewClose: refused(status, code) });
    render(ui(service));
    await pick('Completed');
    await waitFor(() => expect(previewState()).not.toBeEmptyDOMElement());
    await waitFor(() => expect(previewState()).not.toHaveTextContent('Reading...'));
    await plain(service);
  });

  it('works with the Tasks on screen, and where none can be left out', async () => {
    const service = makeService({ previewClose: ok(preview({ canLeaveOut: false })) });
    render(ui(service));
    await pick('Completed');
    expect(await screen.findByText(CANNOT)).toBeInTheDocument();
    expect(screen.queryByRole('checkbox')).not.toBeInTheDocument();
    await plain(service);
    noTasks();
  });
});

describe('a preview that was not given', () => {
  it.each(['leave_out_not_accepted', 'right_not_writable'])('%s: Tasks can not be left out here', async code => {
    render(ui(makeService({ previewClose: refused(403, closure(code)) })));
    await pick('Completed');
    expect(await screen.findByText(CANNOT)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
    noTasks();
  });

  it.each([
    [503, closure('leave_out_unavailable')],
    [500, null],
    [null, null],
  ])('%s %s: says so and offers to read again, with focus kept', async (status, code) => {
    const service = makeService({ previewClose: refused(status, code) });
    render(ui(service));
    await pick('Completed');
    expect(await within(previewState()).findByText(UNAVAILABLE)).toBeInTheDocument();
    service.previewClose.mockResolvedValue(ok(PLAN));
    const again = screen.getByRole('button', { name: 'Try again' });
    again.focus();
    await press('Try again');
    expect(await findBox('Task a')).toBeChecked();
    expect(previewState()).toBeEmptyDOMElement();
    expect(document.body).not.toHaveFocus();
  });

  it('a date the server needs: the field is shown with the sentence', async () => {
    const code = closure('completed_date_required');
    render(ui(makeService({ previewClose: refused(400, code) })));
    await pick('Completed');
    expect(await screen.findByLabelText('Completion date')).toBeInTheDocument();
    expect(previewState()).toHaveTextContent(messageForFailure(400, code, null));
  });

  it('any other refusal has its own sentence, once', async () => {
    const answer = refused(400, closure('decision_member'));
    render(ui(makeService({ previewClose: answer, close: answer })));
    await pick('Completed');
    expect(await within(previewState()).findByText(answer.message)).toBeInTheDocument();
    await press();
    expect(screen.getAllByText(answer.message)).toHaveLength(1);
    expect(screen.getByRole('alert')).toHaveTextContent(answer.message);
  });

  it('a refusal takes the shown Tasks and the choices away, and closing then sends no list', async () => {
    const { service } = await withTaskBCleared();
    service.previewClose.mockResolvedValue(refused(403, closure('right_not_writable')));
    await pick('Waived');
    await waitFor(() => expect(previewState()).toHaveTextContent(CANNOT), later);
    noTasks();
    await press();
    expect(lists(service)).toEqual(['none']);
  });

  it('a fault keeps what was cleared: closing waits for the next read, which sends it', async () => {
    const { service } = await withTaskBCleared();
    service.previewClose.mockResolvedValue(refused(503, closure('leave_out_unavailable')));
    await pick('Waived');
    await waitFor(() => expect(previewState()).toHaveTextContent(UNAVAILABLE), later);
    expect(reasonOf('Task b')).toHaveValue('Settled');
    expect(closeButton()).toHaveAttribute('aria-disabled', 'true');
    await press();
    expect(service.close).not.toHaveBeenCalled();
    service.previewClose.mockResolvedValue(ok(PLAN));
    await press('Try again');
    await waitFor(() => expect(previewState()).toBeEmptyDOMElement());
    await press();
    expect(lists(service)).toEqual([LIST]);
  });

  it('a fault with what was cleared: ticking the box again leaves a plain close', async () => {
    const { service } = await withTaskBCleared();
    service.previewClose.mockResolvedValue(refused(null, null));
    await pick('Waived');
    await waitFor(() => expect(previewState()).toHaveTextContent(UNAVAILABLE), later);
    fireEvent.click(box('Task b'));
    await press();
    expect(lists(service)).toEqual(['none']);
  });

  it('a fault with nothing cleared takes the Tasks of the other outcome away', async () => {
    const service = makeService({ previewClose: ok(PLAN) });
    render(ui(service));
    await pick('Completed');
    await findBox('Task a');
    service.previewClose.mockResolvedValue(refused(500, null));
    await pick('Waived');
    await waitFor(() => expect(previewState()).toHaveTextContent(UNAVAILABLE), later);
    noTasks();
  });

  it('a Task that is closed: says so, without saying how it was closed', async () => {
    render(ui(makeService({ previewClose: refused(409, closure('already_closed')) })));
    await pick('Completed');
    expect(await within(previewState()).findByText(ALREADY)).toBeInTheDocument();
    noTasks();
  });

  it.each(['right_unavailable', 'not_configured'])(
    '%s: has its own sentence, and no other try is offered',
    async code => {
      render(ui(makeService({ previewClose: refused(503, closure(code)) })));
      await pick('Completed');
      expect(await within(previewState()).findByText(messageForFailure(503, closure(code), null))).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
    }
  );
});

describe('leaving Tasks out', () => {
  it('sends them with their dates and reasons, and says after it that the others appear', async () => {
    const { service } = await withTaskBCleared({
      close: { ok: true, value: closed({ siblingsClosed: 1 }) },
    });
    await press();
    expect(service.close).toHaveBeenCalledWith({ ...CLOSE, leaveOut: LIST });
    expect(
      screen.getByText(
        'Closed. The next Tasks appear in a few moments, without the ones you left out. 1 related Task was closed with it.'
      )
    ).toBeInTheDocument();
    expect(screen.queryByText(/^Closed as/)).not.toBeInTheDocument();
    noTasks();
  });

  it('says after it that none is created when all were left out', async () => {
    await withTaskBCleared({ previewClose: ok(preview({ tasks: [task('b')] })) });
    await press();
    expect(
      screen.getByText('Closed as Completed. No Tasks will be created. This Task is still closed.')
    ).toBeInTheDocument();
  });

  it('is off while the Tasks on screen are not those of the outcome on screen', async () => {
    const { service } = await withTaskBCleared();
    const slow = answerLater<DocketCall<DocketTaskPreview>>();
    service.previewClose.mockReturnValue(slow.promise);
    await pick('Waived');
    expect(closeButton()).toHaveAttribute('aria-disabled', 'true');
    expect(closeButton()).toHaveAccessibleDescription('Reading...');
    await press();
    expect(service.close).not.toHaveBeenCalled();
    // Without a cleared Task it is a plain close again.
    fireEvent.click(box('Task b'));
    expect(closeButton()).not.toHaveAttribute('aria-disabled', 'true');
    fireEvent.click(box('Task b'));
    type(reasonOf('Task b'), 'Settled');
    await waitFor(() => expect(service.previewClose).toHaveBeenCalledTimes(2), later);
    await slow.answer(ok(PLAN));
    await press();
    expect(service.close).toHaveBeenCalledWith({ ...CLOSE, outcome: 'Waived', leaveOut: LIST });
  });

  it('is off while the year of the date is being typed, and nothing is asked for it', async () => {
    const { service, rerender } = await withTaskBCleared();
    rerender(ui(service, { allowCompletedDate: true }));
    type(screen.getByLabelText('Completion date'), '0202-12-10');
    expect(closeButton()).toHaveAttribute('aria-disabled', 'true');
    await press();
    expect(service.close).not.toHaveBeenCalled();
    expect(service.previewClose).toHaveBeenCalledTimes(1);
    expect(box('Task b')).not.toBeChecked();
  });

  it('a missing reason is said at its field, which gets focus; a long one is not sent either', async () => {
    const service = makeService({ previewClose: ok(PLAN) });
    render(ui(service));
    await pick('Completed');
    fireEvent.click(await findBox('Task a'));
    expect(screen.queryByText(/legal deadline/)).not.toBeInTheDocument();
    await press();
    expect(reasonOf('Task a')).toHaveFocus();
    expect(reasonOf('Task a')).toHaveAccessibleDescription(/^Give a reason\. This Task has a legal deadline\./);
    type(reasonOf('Task a'), 'x'.repeat(501));
    closeButton().focus();
    await press();
    expect(reasonOf('Task a')).toHaveFocus();
    expect(service.close).not.toHaveBeenCalled();
    type(reasonOf('Task a'), 'Settled');
    await press();
    expect(service.close).toHaveBeenCalledTimes(1);
  });

  it('nothing can be changed while the close runs', async () => {
    const { service } = await withTaskBCleared();
    service.close.mockReturnValue(new Promise(() => undefined));
    await press();
    expect(box('Task a')).toBeDisabled();
    expect(reasonOf('Task b')).toHaveAttribute('readonly');
    await press('Closing');
    expect(service.close).toHaveBeenCalledTimes(1);
  });
});

describe('closing again after a failed close', () => {
  const again = async (service: ReturnType<typeof makeService>) => {
    service.close.mockResolvedValue({ ok: true, value: closed({ repeated: true }) });
    await press();
    expect(service.close).toHaveBeenCalledTimes(2);
  };

  // The server refuses a list for a closed Task, and its next steps are then not run.
  it.each([
    [503, 'renewal_not_recorded'],
    [503, 'completion_not_enqueued'],
    [422, 'renewal_refused'],
    [422, 'completion_refused'],
    [409, 'record_mismatch'],
    [409, 'record_missing'],
    [409, 'record_untrusted'],
    [409, 'closed_without_renewal_record'],
    [422, 'renewal_mistake_stated'],
    [409, 'completed_date_mismatch'],
    [409, 'leave_out_already_closed'],
  ])('%s %s says the Task is closed: the Tasks go away and no list is sent', async (status, code) => {
    const { service } = await withTaskBCleared({ close: refused(status, closure(code)) });
    await press();
    expect(screen.getByRole('alert')).toHaveTextContent(messageForFailure(status, closure(code), null));
    noTasks();
    await again(service);
    expect(service.close).toHaveBeenLastCalledWith(CLOSE);
    expect(lists(service)).toEqual([LIST, 'none']);
    // Nothing is asked about a closed Task.
    expect(service.previewClose).toHaveBeenCalledTimes(1);
    expect(screen.getByText('Closed as Completed. It was already closed with this outcome.')).toBeInTheDocument();
  });

  it('the Tasks stay away for another outcome too', async () => {
    const { service } = await withTaskBCleared({ close: refused(503, closure('completion_not_enqueued')) });
    await press();
    await pick('Waived');
    await again(service);
    expect(lists(service)).toEqual([LIST, 'none']);
    expect(service.previewClose).toHaveBeenCalledTimes(1);
  });

  it.each([
    // The Task may be closed, or nothing is known.
    [503, closure('close_unconfirmed')],
    [409, closure('finish_changed')],
    [null, null],
    [500, null],
    [503, closure('unavailable')],
    // It is not closed.
    [503, closure('leave_out_unavailable')],
    [409, closure('row_changed')],
    [409, closure('renewal_mistake_stated')],
    [422, closure('leave_out_not_available')],
    [422, closure('leave_out_owner_not_decided')],
    [422, closure('leave_out_reason_needed')],
    [400, closure('leave_out_invalid')],
    [403, 'sdap.access.deny.insufficient_rights'],
  ])('%s %s: the choices stay and the same list is sent', async (status, code) => {
    const { service } = await withTaskBCleared({ close: refused(status, code) });
    await press();
    expect(screen.getByRole('alert')).toBeInTheDocument();
    expect(box('Task b')).not.toBeChecked();
    expect(reasonOf('Task b')).toHaveValue('Settled');
    await again(service);
    expect(service.close.mock.calls[1]).toEqual(service.close.mock.calls[0]);
    expect(lists(service)).toEqual([LIST, LIST]);
    expect(service.previewClose).toHaveBeenCalledTimes(1);
  });

  it('a list that is refused because the Task was closed after all: the next try sends none', async () => {
    const { service } = await withTaskBCleared({ close: refused(503, closure('close_unconfirmed')) });
    await press();
    service.close.mockResolvedValue(refused(409, closure('leave_out_already_closed')));
    await press();
    expect(screen.getByRole('alert')).toHaveTextContent(
      'This Task was already closed, so this selection changed nothing.'
    );
    service.close.mockResolvedValue({ ok: true, value: closed({ repeated: true }) });
    await press();
    expect(lists(service)).toEqual([LIST, LIST, 'none']);
  });

  it('other Tasks than planned: said once, read again, and nothing is sent until they are there', async () => {
    const { service } = await withTaskBCleared({ close: refused(409, closure('leave_out_not_as_planned')) });
    const slow = answerLater<DocketCall<DocketTaskPreview>>();
    service.previewClose.mockReturnValue(slow.promise);
    await press();
    expect(service.previewClose).toHaveBeenCalledTimes(2);
    expect(screen.getByRole('alert')).toHaveTextContent(CHANGED);
    expect(closeButton()).toHaveAttribute('aria-disabled', 'true');
    await slow.answer(ok(preview({ tasks: [task('a'), task('b', { dueDate: '2099-04-01' })] })));
    expect(screen.getAllByText(CHANGED)).toHaveLength(1);
    expect(box('Task b')).toBeChecked();
    expect(service.close).toHaveBeenCalledTimes(1);
  });

  // The same answer is given when another Task of the group was closed at that moment.
  it('already closed, and it is: the Tasks are read again and are gone, and no list is sent', async () => {
    const answer = refused(409, closure('already_closed'));
    const { service } = await withTaskBCleared({ close: answer });
    service.previewClose.mockResolvedValue(answer);
    await press();
    expect(service.previewClose).toHaveBeenCalledTimes(2);
    expect(screen.getByRole('alert')).toHaveTextContent(answer.message);
    expect(previewState()).toBeEmptyDOMElement();
    noTasks();
    await again(service);
    expect(lists(service)).toEqual([LIST, 'none']);
  });

  it('already closed, but this Task is open: the choices stay, it is not called closed, and the same list is sent', async () => {
    const answer = refused(409, closure('already_closed'));
    const { service } = await withTaskBCleared({ close: answer });
    await press();
    expect(service.previewClose).toHaveBeenCalledTimes(2);
    expect(screen.getByRole('alert')).toHaveTextContent(CHANGED);
    expect(screen.queryByText(answer.message)).not.toBeInTheDocument();
    expect(reasonOf('Task b')).toHaveValue('Settled');
    await again(service);
    expect(lists(service)).toEqual([LIST, LIST]);
  });

  it('too late: said once, the Tasks are read again and are gone, and a plain close is left', async () => {
    const { service } = await withTaskBCleared({ close: refused(409, closure('leave_out_too_late')) });
    service.previewClose.mockResolvedValue(refused(409, closure('leave_out_too_late')));
    await press();
    expect(service.previewClose).toHaveBeenCalledTimes(2);
    expect(screen.getAllByText('The next Tasks were already created. Nothing was changed.')).toHaveLength(1);
    noTasks();
    await again(service);
    expect(lists(service)).toEqual([LIST, 'none']);
  });
});

describe('the reasons and the keyboard', () => {
  it('a reason is in the request and in no log, storage or address, and is gone with the component', async () => {
    const TYPED = 'Words-that-stay-here';
    const logs = (['log', 'info', 'warn', 'error', 'debug'] as const).map(level =>
      jest.spyOn(console, level).mockImplementation(() => undefined)
    );
    const stored = jest.spyOn(Storage.prototype, 'setItem');
    const answer = (status: number, body: unknown) =>
      ({ ok: status < 400, status, json: async () => body }) as unknown as Response;
    const fetchFn = jest.fn(async (url: string, _init?: RequestInit) =>
      url.endsWith('/preview') ? answer(200, PLAN) : answer(503, { errorCode: closure('close_unconfirmed') })
    );
    const service = createDocketClosingService({ fetch: fetchFn, baseUrl: 'https://bff.example.test' });
    const { unmount } = render(ui(service));
    await pick('Completed');
    fireEvent.click(await findBox('Task b'));
    type(reasonOf('Task b'), TYPED);
    await press();
    expect(fetchFn.mock.calls[1][1]?.body).toContain(TYPED);
    expect(logs[2]).toHaveBeenCalled();
    for (const spy of [...logs, stored]) expect(JSON.stringify(spy.mock.calls)).not.toContain(TYPED);
    for (const [url] of fetchFn.mock.calls) expect(url).not.toContain(TYPED);
    expect(fetchFn.mock.calls[0][1]?.body).not.toContain(TYPED);
    unmount();
    render(ui(service));
    await pick('Completed');
    expect(await findBox('Task b')).toBeChecked();
    expect(screen.queryByDisplayValue(TYPED)).not.toBeInTheDocument();
    jest.restoreAllMocks();
  });

  it('focus stays when the Tasks go away with an answer, or with the close', async () => {
    const { service } = await withTaskBCleared();
    service.previewClose.mockResolvedValue(refused(403, closure('right_not_writable')));
    await pick('Waived');
    reasonOf('Task b').focus();
    await waitFor(() => noTasks(), later);
    expect(document.body).not.toHaveFocus();
    expect(document.activeElement).toContainElement(closeButton());
    closeButton().focus();
    await press();
    expect(await screen.findByText(/^Closed as/)).toBeInTheDocument();
    // The button is off for good now.
    expect(closeButton()).not.toHaveFocus();
    expect(document.activeElement).toContainElement(closeButton());
  });

  it('focus that is elsewhere is left there', async () => {
    const service = makeService({ previewClose: ok(PLAN) });
    render(ui(service));
    await pick('Completed');
    await findBox('Task a');
    (document.activeElement as HTMLElement | null)?.blur();
    await press();
    await screen.findByText(/^Closed as/);
    expect(document.body).toHaveFocus();
  });
});
