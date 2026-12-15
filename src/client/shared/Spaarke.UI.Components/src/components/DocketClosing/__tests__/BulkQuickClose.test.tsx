/**
 * BulkQuickClose (spaarke-rules-engine-r1 task 602, FR-19, NFR-13).
 *
 * Pinned:
 *  - the picker lists only the outcomes every selected Task's type allows;
 *  - three Tasks with one the server refuses: "2 closed, 1 not closed", each row says which, and the failed row gives its plain reason;
 *  - the request carries one item per Task (its own right) and the one outcome;
 *  - NEGATIVE: a call that fails as a whole shows its reason once, no rows and no "closed" count;
 *  - nothing selected or no outcome in common offers nothing; every control works from the keyboard.
 */

import '@testing-library/jest-dom';
import * as React from 'react';
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { BulkQuickClose, commonOutcomes } from '../BulkQuickClose';
import type { BulkCloseTask } from '../BulkQuickClose';
import type { DocketBulkResult } from '../docketClosingService';
import { closed, failed, makeService, renderWithTheme, TASK, TASK_B, TASK_C } from './docketTestKit';

const RIGHT_A = '20000000-0000-4000-8000-00000000000a';
const RIGHT_B = '20000000-0000-4000-8000-00000000000b';
const RIGHT_C = '20000000-0000-4000-8000-00000000000c';

const tasks: BulkCloseTask[] = [
  { taskId: TASK, rightId: RIGHT_A, label: 'File response to Office Action', outcomes: ['Completed', 'Extended', 'Waived'] },
  { taskId: TASK_B, rightId: RIGHT_B, label: 'Pay maintenance fee', outcomes: ['Completed', 'Waived', 'Missed'] },
  { taskId: TASK_C, rightId: RIGHT_C, label: 'Docket renewal', outcomes: ['Waived', 'Completed'] },
];

const twoOfThree: DocketBulkResult = {
  succeeded: 2,
  failed: 1,
  items: [
    { taskId: TASK, result: 'succeeded', status: 200, errorCode: null, close: closed({ taskId: TASK, outcome: 'Completed' }) },
    { taskId: TASK_B, result: 'forbidden', status: 403, errorCode: 'sdap.access.deny.insufficient_rights', close: null },
    { taskId: TASK_C, result: 'succeeded', status: 200, errorCode: null, close: closed({ taskId: TASK_C, siblingsClosed: 1 }) },
  ],
};

const combo = () => screen.getByRole('combobox');
async function pick(label: string) {
  fireEvent.click(combo());
  fireEvent.click(await screen.findByRole('option', { name: label }));
}

describe('BulkQuickClose', () => {
  it('lists only the outcomes every selected Task allows', async () => {
    renderWithTheme(<BulkQuickClose service={makeService({})} tasks={tasks} />);
    fireEvent.click(combo());
    const options = await screen.findAllByRole('option');
    // Extended is allowed by one Task only; Date passed by one only; Completed and Waived by all three.
    expect(options.map(o => o.textContent)).toEqual(['Completed', 'Waived']);
  });

  it('commonOutcomes: the intersection in the first Task\'s order, empty when any Task has none', () => {
    expect(commonOutcomes(tasks)).toEqual(['Completed', 'Waived']);
    expect(commonOutcomes([...tasks, { taskId: 'x', rightId: 'y', label: 'No list', outcomes: undefined }])).toEqual([]);
    expect(commonOutcomes([])).toEqual([]);
  });

  it('shows 2 closed and 1 not closed, with the failed Task\'s own reason', async () => {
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
    expect(within(rows[1]).getByText("You can see this item but you don't have permission to change it.")).toBeInTheDocument();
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
    const service = makeService({ closeBulk: failed(400, 'rules.closure.bulk_over_cap', 'Too many Tasks were selected for one bulk close. Select fewer and try again.') });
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
      />,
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
      </FluentProvider>,
    );
    await waitFor(() => expect(screen.queryByText(/not closed/)).toBeNull());
    expect(screen.getByRole('button', { name: 'Close 2 tasks' })).toBeDisabled();
  });
});
