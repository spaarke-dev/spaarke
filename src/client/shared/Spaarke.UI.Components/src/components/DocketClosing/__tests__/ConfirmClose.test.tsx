/**
 * ConfirmClose (spaarke-rules-engine-r1 task 602, FR-19, NFR-13).
 *
 * Pinned:
 *  - a confirmation shows the created Task (its name, and an Open action that hands the Task's id to the host);
 *  - confirming an item the server already confirmed says so and never claims a second Task;
 *  - blank assignees show the one constant caveat; the server's code is not shown;
 *  - NEGATIVE: a failed confirm shows its reason and never a created Task, and does not tell the host;
 *  - the request carries the item and its right only; the button works from the keyboard.
 */

import '@testing-library/jest-dom';
import * as React from 'react';
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import userEvent from '@testing-library/user-event';
import { ConfirmClose, ASSIGNEES_NOT_FILLED_MESSAGE } from '../ConfirmClose';
import { failed, makeService, renderWithTheme, RIGHT, TASK, TASK_B } from './docketTestKit';

const confirmButton = () => screen.getByRole('button', { name: /^Confirm/ });

describe('ConfirmClose', () => {
  it('shows the created Task and lets the host open it', async () => {
    const service = makeService({ confirm: { ok: true, value: { taskId: TASK, confirmationState: 'Confirmed', repeated: false } } });
    const onOpenTask = jest.fn();
    const onConfirmed = jest.fn();
    renderWithTheme(
      <ConfirmClose service={service} itemId={TASK} rightId={RIGHT} itemLabel="File response to Office Action" onOpenTask={onOpenTask} onConfirmed={onConfirmed} />,
    );
    expect(screen.getByText('Confirming creates this Task.')).toBeInTheDocument();
    fireEvent.click(confirmButton());
    const open = await screen.findByRole('button', { name: 'Open File response to Office Action' });
    expect(screen.getByText(/Task created:/)).toBeInTheDocument();
    expect(service.confirm).toHaveBeenCalledWith({ itemId: TASK, rightId: RIGHT });
    expect(onConfirmed).toHaveBeenCalledTimes(1);
    fireEvent.click(open);
    expect(onOpenTask).toHaveBeenCalledWith(TASK);
    expect(confirmButton()).toBeDisabled();
  });

  it('names the Task even when the host gives no way to open it', async () => {
    renderWithTheme(<ConfirmClose service={makeService({})} itemId={TASK} rightId={RIGHT} itemLabel="Pay maintenance fee" />);
    fireEvent.click(confirmButton());
    expect(await screen.findByText('Pay maintenance fee')).toBeInTheDocument();
    expect(screen.getByText(/Task created:/)).toBeInTheDocument();
  });

  it('says so when the item was already confirmed, and claims no second Task', async () => {
    const service = makeService({ confirm: { ok: true, value: { taskId: TASK, confirmationState: 'Confirmed', repeated: true } } });
    renderWithTheme(<ConfirmClose service={service} itemId={TASK} rightId={RIGHT} itemLabel="Pay maintenance fee" />);
    fireEvent.click(confirmButton());
    expect(await screen.findByText(/already confirmed; no second Task was created/)).toBeInTheDocument();
    expect(screen.queryByText(/Task created:/)).toBeNull();
  });

  it('shows one constant caveat when the Task was created without its assignees, and never the server code', async () => {
    const service = makeService({
      confirm: { ok: true, value: { taskId: TASK, confirmationState: 'Confirmed', repeated: false, assigneesNotFilled: 'role_read_failed' } },
    });
    renderWithTheme(<ConfirmClose service={service} itemId={TASK} rightId={RIGHT} itemLabel="Pay maintenance fee" />);
    fireEvent.click(confirmButton());
    expect(await screen.findByText(ASSIGNEES_NOT_FILLED_MESSAGE)).toBeInTheDocument();
    expect(document.body.textContent ?? '').not.toContain('role_read_failed');
  });

  it('NEGATIVE: a failed confirm shows its reason and never a created Task', async () => {
    const service = makeService({ confirm: failed(409, 'rules.closure.plan_not_stored', "This item can't be confirmed because the plan that held it was not kept.") });
    const onConfirmed = jest.fn();
    renderWithTheme(<ConfirmClose service={service} itemId={TASK} rightId={RIGHT} itemLabel="Pay maintenance fee" onConfirmed={onConfirmed} />);
    fireEvent.click(confirmButton());
    const alert = await screen.findByRole('alert');
    expect(within(alert).getByText(/plan that held it was not kept/)).toBeInTheDocument();
    expect(screen.queryByText(/Task created/)).toBeNull();
    expect(screen.queryByRole('button', { name: /^Open/ })).toBeNull();
    expect(onConfirmed).not.toHaveBeenCalled();
    expect(confirmButton()).toBeEnabled();
  });

  it('works from the keyboard', async () => {
    const user = userEvent.setup();
    const service = makeService({});
    renderWithTheme(<ConfirmClose service={service} itemId={TASK} rightId={RIGHT} itemLabel="Pay maintenance fee" />);
    await user.tab();
    expect(confirmButton()).toHaveFocus();
    await user.keyboard('{Enter}');
    await screen.findByText(/Task created:/);
    expect(service.confirm).toHaveBeenCalledTimes(1);
  });
});

describe('ConfirmClose reuse', () => {
  it('starts clean when the same instance is shown for another item', async () => {
    const service = makeService({});
    const { rerender } = renderWithTheme(<ConfirmClose service={service} itemId={TASK} rightId={RIGHT} itemLabel="A" />);
    fireEvent.click(confirmButton());
    await screen.findByText(/Task created:/);
    rerender(
      <FluentProvider theme={webLightTheme}>
        <ConfirmClose service={service} itemId={TASK_B} rightId={RIGHT} itemLabel="B" />
      </FluentProvider>,
    );
    await waitFor(() => expect(screen.queryByText(/Task created:/)).toBeNull());
    expect(confirmButton()).toBeEnabled();
  });
});
