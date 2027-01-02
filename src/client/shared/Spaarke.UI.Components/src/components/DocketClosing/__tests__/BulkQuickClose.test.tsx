/**
 * BulkQuickClose (spaarke-rules-engine-r1 task 602, FR-19, NFR-13).
 *
 * Pinned:
 *  - the picker lists only the outcomes every selected Task's type allows;
 *  - three Tasks with one the server refuses: "2 closed, 1 not closed", each row says which, and the failed row gives its plain reason;
 *  - the request carries one item per Task (its own right) and the one outcome;
 *  - NEGATIVE: a call that fails as a whole shows its reason once, no rows and no "closed" count;
 *  - a Task that is closed and not finished is counted and named on its own and can be retried; a renewal Task that needs a date gets one;
 *  - a bulk close asks for no preview and leaves no Task out;
 *  - nothing selected or no outcome in common offers nothing; every control works from the keyboard.
 */

import '@testing-library/jest-dom';
import * as React from 'react';
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { BulkQuickClose, commonOutcomes } from '../BulkQuickClose';
import type { BulkCloseTask } from '../BulkQuickClose';
import type { DocketBulkItemResult, DocketBulkResult } from '../docketClosingService';
import { closed, failed, makeService, renderWithTheme, TASK, TASK_B, TASK_C } from './docketTestKit';

const RIGHT_A = '20000000-0000-4000-8000-00000000000a';
const RIGHT_B = '20000000-0000-4000-8000-00000000000b';
const RIGHT_C = '20000000-0000-4000-8000-00000000000c';

const tasks: BulkCloseTask[] = [
  {
    taskId: TASK,
    rightId: RIGHT_A,
    label: 'File response to Office Action',
    outcomes: ['Completed', 'Extended', 'Waived'],
  },
  { taskId: TASK_B, rightId: RIGHT_B, label: 'Pay maintenance fee', outcomes: ['Completed', 'Waived', 'Missed'] },
  { taskId: TASK_C, rightId: RIGHT_C, label: 'Docket renewal', outcomes: ['Waived', 'Completed'] },
];

const twoOfThree: DocketBulkResult = {
  succeeded: 2,
  failed: 1,
  items: [
    {
      taskId: TASK,
      result: 'succeeded',
      status: 200,
      errorCode: null,
      close: closed({ taskId: TASK, outcome: 'Completed' }),
    },
    {
      taskId: TASK_B,
      result: 'forbidden',
      status: 403,
      errorCode: 'sdap.access.deny.insufficient_rights',
      close: null,
    },
    {
      taskId: TASK_C,
      result: 'succeeded',
      status: 200,
      errorCode: null,
      close: closed({ taskId: TASK_C, siblingsClosed: 1 }),
    },
  ],
};

const combo = () => screen.getByRole('combobox');
async function pick(label: string) {
  fireEvent.click(combo());
  fireEvent.click(await screen.findByRole('option', { name: label }));
}

describe('BulkQuickClose', () => {
  it('asks for no preview and names no Task to leave out', async () => {
    const service = makeService({ closeBulk: { ok: true, value: twoOfThree } });
    renderWithTheme(<BulkQuickClose service={service} tasks={tasks} />);
    await pick('Completed');
    fireEvent.click(screen.getByRole('button', { name: /^Close/ }));
    await waitFor(() => expect(service.closeBulk).toHaveBeenCalledTimes(1));
    expect(JSON.stringify(service.closeBulk.mock.calls)).not.toContain('leaveOut');
    expect(service.previewClose).not.toHaveBeenCalled();
    expect(service.close).not.toHaveBeenCalled();
  });

  it('lists only the outcomes every selected Task allows', async () => {
    renderWithTheme(<BulkQuickClose service={makeService({})} tasks={tasks} />);
    fireEvent.click(combo());
    const options = await screen.findAllByRole('option');
    // Extended is allowed by one Task only; Date passed by one only; Completed and Waived by all three.
    expect(options.map(o => o.textContent)).toEqual(['Completed', 'Waived']);
  });

  it("commonOutcomes: the intersection in the first Task's order, empty when any Task has none", () => {
    expect(commonOutcomes(tasks)).toEqual(['Completed', 'Waived']);
    expect(commonOutcomes([...tasks, { taskId: 'x', rightId: 'y', label: 'No list', outcomes: undefined }])).toEqual(
      []
    );
    expect(commonOutcomes([])).toEqual([]);
  });

  it("shows 2 closed and 1 not closed, with the failed Task's own reason", async () => {
    const service = makeService({ closeBulk: { ok: true, value: twoOfThree } });
    const onDone = jest.fn();
    renderWithTheme(<BulkQuickClose service={service} tasks={tasks} onDone={onDone} />);
    await pick('Completed');
    fireEvent.click(screen.getByRole('button', { name: 'Close 3 tasks' }));
    expect(await screen.findByText('2 closed as Completed, 1 not closed')).toBeInTheDocument();

    const rows = within(screen.getByRole('list', { name: 'Results for each task' })).getAllByRole('listitem');
    expect(rows).toHaveLength(3);
    expect(within(rows[0]).getByText('File response to Office Action')).toBeInTheDocument();
    expect(within(rows[0]).getByText('Closed')).toBeInTheDocument();
    expect(within(rows[1]).getByText('Pay maintenance fee')).toBeInTheDocument();
    expect(within(rows[1]).getByText('Not closed')).toBeInTheDocument();
    expect(
      within(rows[1]).getByText("You can see this item but you don't have permission to change it.")
    ).toBeInTheDocument();
    expect(within(rows[2]).getByText('Closed')).toBeInTheDocument();
    expect(within(rows[2]).getByText('1 related Task was closed with it.')).toBeInTheDocument();
    expect(onDone).toHaveBeenCalledWith(twoOfThree);
  });

  it('sends one item per Task with its own right and the one outcome', async () => {
    const service = makeService({ closeBulk: { ok: true, value: twoOfThree } });
    renderWithTheme(<BulkQuickClose service={service} tasks={tasks} />);
    await pick('Waived');
    fireEvent.click(screen.getByRole('button', { name: 'Close 3 tasks' }));
    await screen.findByText(/not closed/);
    expect(service.closeBulk).toHaveBeenCalledTimes(1);
    expect(service.closeBulk).toHaveBeenCalledWith([
      { taskId: TASK, outcome: 'Waived', rightId: RIGHT_A },
      { taskId: TASK_B, outcome: 'Waived', rightId: RIGHT_B },
      { taskId: TASK_C, outcome: 'Waived', rightId: RIGHT_C },
    ]);
  });

  it('gives a plain reason for each kind of failed item', async () => {
    const service = makeService({
      closeBulk: {
        ok: true,
        value: {
          succeeded: 0,
          failed: 3,
          items: [
            { taskId: TASK, result: 'notFound', status: 404, errorCode: 'rules.closure.not_found', close: null },
            { taskId: TASK_B, result: 'failed', status: 400, errorCode: 'rules.closure.decision_member', close: null },
            { taskId: TASK_C, result: 'failed', status: 503, errorCode: 'rules.closure.unavailable', close: null },
          ],
        },
      },
    });
    renderWithTheme(<BulkQuickClose service={service} tasks={tasks} />);
    await pick('Completed');
    fireEvent.click(screen.getByRole('button', { name: 'Close 3 tasks' }));
    expect(await screen.findByText('0 closed as Completed, 3 not closed')).toBeInTheDocument();
    expect(screen.getByText(/isn't available to you/)).toBeInTheDocument();
    expect(screen.getByText('This Task needs a decision. Open it in the decision flow instead.')).toBeInTheDocument();
    expect(screen.getByText('The server could not finish this right now. Try again.')).toBeInTheDocument();
    expect(screen.queryByText('Closed')).toBeNull();
  });

  it('NEGATIVE: a call that fails as a whole shows its reason, no rows and no closed count', async () => {
    const service = makeService({
      closeBulk: failed(
        400,
        'rules.closure.bulk_over_cap',
        'Too many Tasks were selected for one bulk close. Select fewer and try again.'
      ),
    });
    const onDone = jest.fn();
    renderWithTheme(<BulkQuickClose service={service} tasks={tasks} onDone={onDone} />);
    await pick('Completed');
    fireEvent.click(screen.getByRole('button', { name: 'Close 3 tasks' }));
    const alert = await screen.findByRole('alert');
    expect(within(alert).getByText(/Too many Tasks were selected/)).toBeInTheDocument();
    expect(screen.queryByText(/closed as/)).toBeNull();
    expect(screen.queryByRole('list', { name: 'Results for each task' })).toBeNull();
    expect(screen.queryByText('Closed')).toBeNull();
    expect(onDone).not.toHaveBeenCalled();
    // Nothing was closed, so the person may try again.
    expect(screen.getByRole('button', { name: 'Close 3 tasks' })).toBeEnabled();
  });

  it('offers nothing with no selection, or when the Tasks share no outcome', () => {
    const { unmount } = renderWithTheme(<BulkQuickClose service={makeService({})} tasks={[]} />);
    expect(screen.getByText('Select one or more Tasks to close.')).toBeInTheDocument();
    expect(combo()).toBeDisabled();
    unmount();

    renderWithTheme(
      <BulkQuickClose
        service={makeService({})}
        tasks={[
          { taskId: TASK, rightId: RIGHT_A, label: 'A', outcomes: ['Extended'] },
          { taskId: TASK_B, rightId: RIGHT_B, label: 'B', outcomes: ['Waived'] },
        ]}
      />
    );
    expect(screen.getByText(/no outcome in common/)).toBeInTheDocument();
    expect(combo()).toBeDisabled();
  });

  it('works from the keyboard', async () => {
    const user = userEvent.setup();
    const service = makeService({ closeBulk: { ok: true, value: twoOfThree } });
    renderWithTheme(<BulkQuickClose service={service} tasks={tasks} />);
    await user.tab();
    expect(combo()).toHaveFocus();
    await user.keyboard('{ArrowDown}');
    await screen.findAllByRole('option');
    await user.keyboard('{ArrowDown}{Enter}');
    await waitFor(() => expect(screen.getByRole('button', { name: 'Close 3 tasks' })).toBeEnabled());
    await user.tab();
    expect(screen.getByRole('button', { name: 'Close 3 tasks' })).toHaveFocus();
    await user.keyboard('{Enter}');
    await screen.findByText(/not closed/);
    expect(service.closeBulk.mock.calls[0][0].every((i: { outcome: string }) => i.outcome === 'Waived')).toBe(true);
  });
});

describe('BulkQuickClose: closed, not finished (task 405b)', () => {
  const item = (
    taskId: string,
    errorCode: string | null,
    status = errorCode === null ? 200 : 503
  ): DocketBulkItemResult => ({
    taskId,
    result: errorCode === null ? 'succeeded' : 'failed',
    status,
    errorCode,
    close: errorCode === null ? closed({ taskId }) : null,
  });
  const answer = (...items: DocketBulkItemResult[]) => ({
    ok: true as const,
    value: {
      items,
      succeeded: items.filter(i => i.result === 'succeeded').length,
      failed: items.filter(i => i.result !== 'succeeded').length,
    },
  });
  const rowsOf = () => within(screen.getByRole('list', { name: 'Results for each task' })).getAllByRole('listitem');
  async function closeAll(service: ReturnType<typeof makeService>, onDone?: jest.Mock) {
    renderWithTheme(<BulkQuickClose service={service} tasks={tasks} onDone={onDone} today="2027-01-20" />);
    await pick('Completed');
    fireEvent.click(screen.getByRole('button', { name: 'Close 3 tasks' }));
    await screen.findByRole('list', { name: 'Results for each task' });
  }

  it('counts and names it on its own, and retries only the Tasks a retry can finish', async () => {
    const service = makeService({});
    service.closeBulk
      .mockResolvedValueOnce(
        answer(
          item(TASK, 'rules.closure.renewal_not_recorded'),
          item(TASK_B, 'rules.closure.renewal_refused', 422),
          item(TASK_C, 'rules.closure.decision_member', 400)
        )
      )
      .mockResolvedValueOnce(answer(item(TASK, null)));
    const onDone = jest.fn();
    await closeAll(service, onDone);

    expect(screen.getByText('0 closed as Completed, 2 closed, not finished, 1 not closed')).toBeInTheDocument();
    expect(within(rowsOf()[0]).getByText('Closed, not finished')).toBeInTheDocument();
    expect(within(rowsOf()[0]).getByText(/isn't recorded as paid yet/)).toBeInTheDocument();
    expect(within(rowsOf()[1]).getByText('Closed, not finished')).toBeInTheDocument();
    expect(within(rowsOf()[2]).getByText('Not closed')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Retry 1 unfinished task' }));
    expect(await screen.findByText('1 closed as Completed, 1 closed, not finished, 1 not closed')).toBeInTheDocument();
    expect(service.closeBulk).toHaveBeenLastCalledWith([{ taskId: TASK, outcome: 'Completed', rightId: RIGHT_A }]);
    expect(within(rowsOf()[0]).getByText('Closed')).toBeInTheDocument();
    expect(rowsOf()).toHaveLength(3);
    expect(screen.queryByRole('button', { name: /^Retry/ })).toBeNull();
    expect(onDone).toHaveBeenCalledTimes(2);
  });

  it('finish_changed is not confirmed, with a retry; row_changed and a deleted Action are not closed', async () => {
    const service = makeService({});
    service.closeBulk
      .mockResolvedValueOnce(
        answer(
          item(TASK, 'rules.closure.finish_changed', 409),
          item(TASK_B, 'rules.closure.row_changed', 409),
          item(TASK_C, 'rules.closure.source_action_deleted', 422)
        )
      )
      .mockResolvedValueOnce(answer(item(TASK, null)));
    await closeAll(service);

    expect(screen.getByText('0 closed as Completed, 1 not confirmed, 2 not closed')).toBeInTheDocument();
    expect(within(rowsOf()[0]).getByText('Not confirmed')).toBeInTheDocument();
    expect(screen.queryByText('Closed, not finished')).toBeNull();
    expect(within(rowsOf()[0]).getByText(/may be closed, but its next steps aren't confirmed/)).toBeInTheDocument();
    expect(within(rowsOf()[1]).getByText('Not closed')).toBeInTheDocument();
    expect(within(rowsOf()[2]).getByText('Not closed')).toBeInTheDocument();
    expect(
      within(rowsOf()[2]).getByText(/no longer names the Action it came from.*can't be closed any more/)
    ).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Retry 1 task' }));
    expect(await screen.findByText('1 closed as Completed, 2 not closed')).toBeInTheDocument();
    expect(service.closeBulk).toHaveBeenLastCalledWith([{ taskId: TASK, outcome: 'Completed', rightId: RIGHT_A }]);
  });

  it('a Task closed before with another date is already closed, with no retry of its row; a close with no answer is not confirmed, and its retry sends the same outcome and date', async () => {
    const service = makeService({});
    service.closeBulk
      .mockResolvedValueOnce(
        answer(
          item(TASK, null),
          item(TASK_B, 'rules.closure.completed_date_required', 400),
          item(TASK_C, 'rules.closure.completed_date_required', 400)
        )
      )
      .mockResolvedValueOnce(
        answer(
          item(TASK_B, 'rules.closure.completed_date_mismatch', 409),
          item(TASK_C, 'rules.closure.close_unconfirmed')
        )
      )
      .mockResolvedValueOnce(answer(item(TASK_C, null)));
    await closeAll(service);
    fireEvent.change(screen.getByLabelText('Completion date'), { target: { value: '2027-01-15' } });
    fireEvent.click(screen.getByRole('button', { name: 'Close 2 tasks with this date' }));

    expect(
      await screen.findByText('1 closed as Completed, 1 already closed, 1 not confirmed, 0 not closed')
    ).toBeInTheDocument();
    expect(within(rowsOf()[1]).getByText('Already closed')).toBeInTheDocument();
    expect(
      within(rowsOf()[1]).getByText(
        'This Task is already closed, with another completion date. This attempt changed nothing.'
      )
    ).toBeInTheDocument();
    expect(within(rowsOf()[2]).getByText('Not confirmed')).toBeInTheDocument();
    expect(
      within(rowsOf()[2]).getByText(
        "We couldn't confirm that the task was closed. Try again; it won't be closed twice."
      )
    ).toBeInTheDocument();
    expect(screen.queryByText('Not closed')).toBeNull();

    fireEvent.click(screen.getByRole('button', { name: 'Retry 1 task' }));
    expect(await screen.findByText('2 closed as Completed, 1 already closed, 0 not closed')).toBeInTheDocument();
    expect(service.closeBulk).toHaveBeenLastCalledWith([
      { taskId: TASK_C, outcome: 'Completed', rightId: RIGHT_C, completedDate: '2027-01-15' },
    ]);
    expect(screen.queryByRole('button', { name: /^Retry/ })).toBeNull();
  });

  it('a Task closed before with another outcome is already closed, not "not closed", and offers no retry', async () => {
    const service = makeService({});
    service.closeBulk.mockResolvedValueOnce(
      answer(item(TASK, null), item(TASK_B, 'rules.closure.already_closed', 409), item(TASK_C, null))
    );
    await closeAll(service);

    expect(screen.getByText('2 closed as Completed, 1 already closed, 0 not closed')).toBeInTheDocument();
    expect(within(rowsOf()[1]).getByText('Already closed')).toBeInTheDocument();
    expect(within(rowsOf()[1]).getByText('This Task is already closed with another outcome.')).toBeInTheDocument();
    expect(screen.queryByText('Not closed')).toBeNull();
    expect(screen.queryByRole('button', { name: /^Retry/ })).toBeNull();
  });

  it('a retry that fails as a whole says why, changes no row and can be repeated', async () => {
    const service = makeService({});
    service.closeBulk
      .mockResolvedValueOnce(
        answer(
          item(TASK, 'rules.closure.completion_not_enqueued'),
          item(TASK_B, 'rules.closure.renewal_not_recorded'),
          item(TASK_C, null)
        )
      )
      .mockResolvedValueOnce(
        failed(null, null, 'The server could not be reached. Check your connection and try again.')
      );
    await closeAll(service);

    fireEvent.click(screen.getByRole('button', { name: 'Retry 2 unfinished tasks' }));
    expect(within(await screen.findByRole('alert')).getByText(/could not be reached/)).toBeInTheDocument();
    expect(screen.getByText('1 closed as Completed, 2 closed, not finished, 0 not closed')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Retry 2 unfinished tasks' })).toBeEnabled();
  });

  it('NEGATIVE: a closed Task whose retry is refused stays "closed, not finished" and shows the new reason; the others take their new answer', async () => {
    const service = makeService({});
    service.closeBulk
      .mockResolvedValueOnce(
        answer(
          item(TASK, 'rules.closure.completion_not_enqueued'),
          item(TASK_B, 'rules.closure.renewal_not_recorded'),
          item(TASK_C, null)
        )
      )
      .mockResolvedValueOnce(answer(item(TASK, 'rules.closure.right_link_mismatch', 422), item(TASK_B, null)));
    await closeAll(service);

    fireEvent.click(screen.getByRole('button', { name: 'Retry 2 unfinished tasks' }));
    expect(
      within(await screen.findByRole('alert')).getByText(/don't agree on what they are about/)
    ).toBeInTheDocument();
    expect(screen.getByText('2 closed as Completed, 1 closed, not finished, 0 not closed')).toBeInTheDocument();
    expect(screen.queryByText('Not closed')).toBeNull();
  });

  it.each([
    ['rules.closure.close_unconfirmed', 'rules.closure.unavailable', 503],
    ['rules.closure.close_unconfirmed', 'rules.closure.not_found', 404],
    ['rules.closure.finish_changed', 'rules.closure.right_link_mismatch', 422],
  ])(
    'NEGATIVE: a Task that may be closed (%s) stays "not confirmed", with its retry, when the retry answers %s',
    async (first, second, status) => {
      const service = makeService({});
      service.closeBulk
        .mockResolvedValueOnce(answer(item(TASK, first), item(TASK_B, null), item(TASK_C, null)))
        .mockResolvedValueOnce(answer(item(TASK, second, status)));
      await closeAll(service);

      fireEvent.click(screen.getByRole('button', { name: 'Retry 1 task' }));
      expect(await screen.findByRole('alert')).toBeInTheDocument();
      expect(within(rowsOf()[0]).getByText('Not confirmed')).toBeInTheDocument();
      expect(screen.getByText('2 closed as Completed, 1 not confirmed, 0 not closed')).toBeInTheDocument();
      expect(screen.queryByText('Not closed')).toBeNull();
      expect(screen.getByRole('button', { name: 'Retry 1 task' })).toBeEnabled();
    }
  );

  it('asks one date for the Tasks that need one, sends it for those only, and retries with the same date', async () => {
    const service = makeService({});
    service.closeBulk
      .mockResolvedValueOnce(
        answer(
          item(TASK, null),
          item(TASK_B, 'rules.closure.completed_date_required', 400),
          item(TASK_C, 'rules.closure.completed_date_required', 400)
        )
      )
      .mockResolvedValueOnce(answer(item(TASK_B, null), item(TASK_C, 'rules.closure.renewal_not_recorded')))
      .mockResolvedValueOnce(answer(item(TASK_C, null)));
    await closeAll(service);

    expect(screen.getByText('1 closed as Completed, 2 not closed')).toBeInTheDocument();
    const send = screen.getByRole('button', { name: 'Close 2 tasks with this date' });
    expect(send).toBeDisabled();
    const date = screen.getByLabelText('Completion date');
    expect(date).toHaveAttribute('max', '2027-01-20');
    fireEvent.change(date, { target: { value: '2027-01-15' } });
    fireEvent.click(send);
    expect(await screen.findByText('2 closed as Completed, 1 closed, not finished, 0 not closed')).toBeInTheDocument();
    expect(service.closeBulk).toHaveBeenLastCalledWith([
      { taskId: TASK_B, outcome: 'Completed', rightId: RIGHT_B, completedDate: '2027-01-15' },
      { taskId: TASK_C, outcome: 'Completed', rightId: RIGHT_C, completedDate: '2027-01-15' },
    ]);
    expect(screen.queryByLabelText('Completion date')).toBeNull();

    fireEvent.click(screen.getByRole('button', { name: 'Retry 1 unfinished task' }));
    expect(await screen.findByText('3 closed as Completed, 0 not closed')).toBeInTheDocument();
    expect(service.closeBulk).toHaveBeenLastCalledWith([
      { taskId: TASK_C, outcome: 'Completed', rightId: RIGHT_C, completedDate: '2027-01-15' },
    ]);
  });

  it('keeps the date field when the date itself is refused', async () => {
    const service = makeService({});
    service.closeBulk
      .mockResolvedValueOnce(
        answer(item(TASK, null), item(TASK_B, null), item(TASK_C, 'rules.closure.completed_date_required', 400))
      )
      .mockResolvedValueOnce(answer(item(TASK_C, 'rules.closure.completion_before_task', 400)));
    await closeAll(service);
    fireEvent.change(screen.getByLabelText('Completion date'), { target: { value: '2020-01-15' } });
    fireEvent.click(screen.getByRole('button', { name: 'Close 1 task with this date' }));
    expect(await screen.findByText("A completion date can't be before the Task was created.")).toBeInTheDocument();
    expect(screen.getByLabelText('Completion date')).toBeEnabled();
  });
});

describe('BulkQuickClose reuse', () => {
  it('starts clean when the selection changes after a result', async () => {
    const service = makeService({ closeBulk: { ok: true, value: twoOfThree } });
    const { rerender } = renderWithTheme(<BulkQuickClose service={service} tasks={tasks} />);
    await pick('Completed');
    fireEvent.click(screen.getByRole('button', { name: 'Close 3 tasks' }));
    await screen.findByText(/not closed/);
    rerender(
      <FluentProvider theme={webLightTheme}>
        <BulkQuickClose service={service} tasks={tasks.slice(0, 2)} />
      </FluentProvider>
    );
    await waitFor(() => expect(screen.queryByText(/not closed/)).toBeNull());
    expect(screen.getByRole('button', { name: 'Close 2 tasks' })).toBeDisabled();
  });
});
