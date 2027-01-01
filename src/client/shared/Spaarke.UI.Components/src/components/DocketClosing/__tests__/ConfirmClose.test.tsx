/**
 * @jest-environment ./jest.newYorkEnvironment.js
 */

/**
 * ConfirmClose (spaarke-rules-engine-r1 task 602, FR-19, NFR-13).
 *
 * Pinned:
 *  - a confirmation shows the created Task (its name, and an Open action that hands the Task's id to the host);
 *  - confirming an item the server already confirmed says so and never claims a second Task;
 *  - blank assignees show the one constant caveat; the server's code is not shown;
 *  - NEGATIVE: a failed confirm shows its reason and never a created Task, and does not tell the host;
 *  - a confirmation asks for no preview and leaves no Task out;
 *  - the request carries the item, its right and the version when one is given; the button works from the keyboard;
 *  - a held renewal item (task 405n): an updated item shows its new dates (in New York, so a shift by time zone would fail) and is sent
 *    again only on a second click, with the new version; a changed item or version starts clean; the period's Task is named when it came;
 *    a note beside a confirmation is shown in plain words.
 */

import '@testing-library/jest-dom';
import * as React from 'react';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import userEvent from '@testing-library/user-event';
import { ConfirmClose, ASSIGNEES_NOT_FILLED_MESSAGE } from '../ConfirmClose';
import { messageForConfirmNote, messageForFailure } from '../docketClosingService';
import type { DocketFailure } from '../docketClosingService';
import { failed, makeService, renderWithTheme, RIGHT, TASK, TASK_B } from './docketTestKit';

const confirmButton = () => screen.getByRole('button', { name: /^Confirm/ });

describe('ConfirmClose', () => {
  it('asks for no preview and names no Task to leave out', async () => {
    const service = makeService({});
    renderWithTheme(<ConfirmClose service={service} itemId={TASK} rightId={RIGHT} />);
    fireEvent.click(confirmButton());
    await screen.findByText(/Task created:/);
    expect(JSON.stringify(service.confirm.mock.calls)).not.toContain('leaveOut');
    expect(service.previewClose).not.toHaveBeenCalled();
  });

  it('shows the created Task and lets the host open it', async () => {
    const service = makeService({
      confirm: { ok: true, value: { taskId: TASK, confirmationState: 'Confirmed', repeated: false } },
    });
    const onOpenTask = jest.fn();
    const onConfirmed = jest.fn();
    renderWithTheme(
      <ConfirmClose
        service={service}
        itemId={TASK}
        rightId={RIGHT}
        itemLabel="File response to Office Action"
        onOpenTask={onOpenTask}
        onConfirmed={onConfirmed}
      />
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
    renderWithTheme(
      <ConfirmClose service={makeService({})} itemId={TASK} rightId={RIGHT} itemLabel="Pay maintenance fee" />
    );
    fireEvent.click(confirmButton());
    expect(await screen.findByText('Pay maintenance fee')).toBeInTheDocument();
    expect(screen.getByText(/Task created:/)).toBeInTheDocument();
  });

  it('says so when the item was already confirmed, and claims no second Task', async () => {
    const service = makeService({
      confirm: { ok: true, value: { taskId: TASK, confirmationState: 'Confirmed', repeated: true } },
    });
    renderWithTheme(<ConfirmClose service={service} itemId={TASK} rightId={RIGHT} itemLabel="Pay maintenance fee" />);
    fireEvent.click(confirmButton());
    expect(await screen.findByText(/already confirmed; no second Task was created/)).toBeInTheDocument();
    expect(screen.queryByText(/Task created:/)).toBeNull();
  });

  it('shows one constant caveat when the Task was created without its assignees, and never the server code', async () => {
    const service = makeService({
      confirm: {
        ok: true,
        value: {
          taskId: TASK,
          confirmationState: 'Confirmed',
          repeated: false,
          assigneesNotFilled: 'role_read_failed',
        },
      },
    });
    renderWithTheme(<ConfirmClose service={service} itemId={TASK} rightId={RIGHT} itemLabel="Pay maintenance fee" />);
    fireEvent.click(confirmButton());
    expect(await screen.findByText(ASSIGNEES_NOT_FILLED_MESSAGE)).toBeInTheDocument();
    expect(document.body.textContent ?? '').not.toContain('role_read_failed');
  });

  it('NEGATIVE: a failed confirm shows its reason and never a created Task', async () => {
    const service = makeService({
      confirm: failed(
        409,
        'rules.closure.plan_not_stored',
        "This item can't be confirmed because the plan that held it was not kept."
      ),
    });
    const onConfirmed = jest.fn();
    renderWithTheme(
      <ConfirmClose
        service={service}
        itemId={TASK}
        rightId={RIGHT}
        itemLabel="Pay maintenance fee"
        onConfirmed={onConfirmed}
      />
    );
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
    const { rerender } = renderWithTheme(
      <ConfirmClose service={service} itemId={TASK} rightId={RIGHT} itemLabel="A" />
    );
    fireEvent.click(confirmButton());
    await screen.findByText(/Task created:/);
    rerender(
      <FluentProvider theme={webLightTheme}>
        <ConfirmClose service={service} itemId={TASK_B} rightId={RIGHT} itemLabel="B" />
      </FluentProvider>
    );
    await waitFor(() => expect(screen.queryByText(/Task created:/)).toBeNull());
    expect(confirmButton()).toBeEnabled();
  });
});

const UPDATED = 'rules.renewal.item_updated';
const PERIOD_TASK = 'rules.renewal.period_task_exists';

const refusal = (code: string, extra: Partial<DocketFailure> = {}): DocketFailure => ({
  ...failed(409, code, messageForFailure(409, code, null)),
  ...extra,
});
const confirmation = (note?: string) => ({
  ok: true as const,
  value: { taskId: TASK, confirmationState: 'Confirmed', repeated: false, note },
});
const day = (y: number, m: number, d: number) =>
  new Date(y, m - 1, d).toLocaleDateString(undefined, { year: 'numeric', month: 'short', day: 'numeric' });
const element = (service: ReturnType<typeof makeService>, props: { itemId?: string; version?: string } = {}) => (
  <FluentProvider theme={webLightTheme}>
    <ConfirmClose service={service} itemId={props.itemId ?? TASK} rightId={RIGHT} version={props.version} />
  </FluentProvider>
);
const sentVersion = (service: ReturnType<typeof makeService>, call: number) =>
  service.confirm.mock.calls[call][0].version;
const click = async () => {
  await act(async () => {
    fireEvent.click(confirmButton());
  });
};

describe('ConfirmClose with a renewal item', () => {
  it('runs in a zone behind UTC, so a date shifted by time zone would show', () => {
    expect(new Date('2027-03-01').getDate()).toBe(28);
  });

  it('sends the version it was given, and none when it was given none', async () => {
    const withVersion = makeService({});
    render(element(withVersion, { version: '41' }));
    await click();
    expect(sentVersion(withVersion, 0)).toBe('41');

    const without = makeService({});
    const { container } = render(element(without));
    await act(async () => {
      fireEvent.click(within(container).getByRole('button', { name: /^Confirm/ }));
    });
    expect(without.confirm).toHaveBeenCalledTimes(1);
    expect(sentVersion(without, 0)).toBeUndefined();
  });

  it('on an updated item: stays open, shows the new dates, and sends the new version on a second click only', async () => {
    const service = makeService({});
    service.confirm.mockResolvedValueOnce(
      refusal(UPDATED, {
        currentVersion: '42',
        dueDate: '2027-03-01',
        finalDueDate: '2027-09-01',
        baseDate: '2026-09-01',
      })
    );
    render(element(service, { version: '41' }));
    await click();

    const alert = screen.getByRole('alert');
    expect(alert).toHaveTextContent('Check the new dates, then confirm again.');
    expect(within(alert).getByText(`Due date: ${day(2027, 3, 1)}`)).toBeInTheDocument();
    expect(within(alert).getByText(`Final due date: ${day(2027, 9, 1)}`)).toBeInTheDocument();
    expect(within(alert).getByText(`Base date: ${day(2026, 9, 1)}`)).toBeInTheDocument();
    expect(screen.queryByText(/Task created:/)).toBeNull();
    expect(confirmButton()).toBeEnabled();
    expect(service.confirm).toHaveBeenCalledTimes(1);

    await click();
    expect(service.confirm).toHaveBeenCalledTimes(2);
    expect(sentVersion(service, 1)).toBe('42');
    expect(screen.getByText(/Task created:/)).toBeInTheDocument();
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('a second update does the same again, showing only what the latest answer said', async () => {
    const service = makeService({});
    service.confirm
      .mockResolvedValueOnce(refusal(UPDATED, { currentVersion: '42', dueDate: '2027-03-01', baseDate: '2026-09-01' }))
      .mockResolvedValueOnce(refusal(UPDATED, { currentVersion: '43', dueDate: '2027-04-01' }));
    render(element(service, { version: '41' }));
    await click();
    await click();

    expect(service.confirm).toHaveBeenCalledTimes(2);
    expect(screen.getByRole('alert')).toHaveTextContent(`Due date: ${day(2027, 4, 1)}`);
    expect(screen.queryByText(`Due date: ${day(2027, 3, 1)}`)).toBeNull();
    expect(screen.queryByText(/Base date:/)).toBeNull();
    await click();
    expect(sentVersion(service, 2)).toBe('43');
    expect(service.confirm).toHaveBeenCalledTimes(3);
  });

  it('an update without a version keeps the version held, and without dates shows none', async () => {
    const service = makeService({});
    service.confirm
      .mockResolvedValueOnce(refusal(UPDATED, { currentVersion: '42' }))
      .mockResolvedValueOnce(refusal(UPDATED));
    render(element(service, { version: '41' }));
    await click();
    await click();
    expect(screen.getByRole('alert')).not.toHaveTextContent(/date:/i);
    await click();
    expect(sentVersion(service, 2)).toBe('42');
  });

  it('another failure after an update keeps the new dates beside it, and the new version', async () => {
    const service = makeService({});
    service.confirm
      .mockResolvedValueOnce(refusal(UPDATED, { currentVersion: '42', dueDate: '2027-03-01' }))
      .mockResolvedValueOnce(
        failed(503, 'rules.closure.unavailable', 'The server could not finish this right now. Try again.')
      );
    render(element(service, { version: '41' }));
    await click();
    await click();
    const alert = screen.getByRole('alert');
    expect(alert).toHaveTextContent('The server could not finish this right now.');
    expect(alert).toHaveTextContent(`Due date: ${day(2027, 3, 1)}`);
    await click();
    expect(sentVersion(service, 2)).toBe('42');
  });

  it.each([
    ['version', { version: '50' }],
    ['item', { itemId: TASK_B, version: '41' }],
  ])('a changed %s starts clean and sends what it was given', async (_what, next) => {
    const service = makeService({});
    service.confirm.mockResolvedValueOnce(refusal(UPDATED, { currentVersion: '42', dueDate: '2027-03-01' }));
    const { rerender } = render(element(service, { version: '41' }));
    await click();
    rerender(element(service, next));
    expect(screen.queryByRole('alert')).toBeNull();
    service.confirm.mockResolvedValueOnce(failed(503, null, 'Try later.'));
    await click();
    expect(sentVersion(service, 1)).toBe(next.version);
    expect(screen.getByRole('alert')).not.toHaveTextContent('Due date');
  });

  it.each([
    ['refusal', refusal(UPDATED, { currentVersion: '42', dueDate: '2027-03-01' })],
    ['confirmation', confirmation()],
  ])('a %s that arrives for an earlier version is not shown', async (_what, late) => {
    const service = makeService({});
    let answer: (value: unknown) => void = () => undefined;
    service.confirm.mockImplementationOnce(() => new Promise(resolve => (answer = resolve)));
    const { rerender } = render(element(service, { version: '41' }));
    await click();
    rerender(element(service, { version: '50' }));
    await act(async () => answer(late));
    expect(screen.queryByRole('alert')).toBeNull();
    expect(screen.queryByText(/Task created:/)).toBeNull();
    await click();
    expect(sentVersion(service, 1)).toBe('50');
  });

  it('tells the host of a confirmation that arrives after the version changed', async () => {
    const service = makeService({});
    const onConfirmed = jest.fn();
    let answer: (value: unknown) => void = () => undefined;
    service.confirm.mockImplementationOnce(() => new Promise(resolve => (answer = resolve)));
    const withHost = (version: string) => (
      <FluentProvider theme={webLightTheme}>
        <ConfirmClose service={service} itemId={TASK} rightId={RIGHT} version={version} onConfirmed={onConfirmed} />
      </FluentProvider>
    );
    const { rerender } = render(withHost('41'));
    await click();
    rerender(withHost('50'));
    await act(async () => answer(confirmation()));
    expect(onConfirmed).toHaveBeenCalledTimes(1);
  });

  it("names the period's Task when it came", async () => {
    const service = makeService({
      confirm: refusal(PERIOD_TASK, { periodTaskId: TASK_B, periodTaskName: 'Pay the renewal fee' }),
    });
    render(element(service, { version: '41' }));
    await click();
    const alert = screen.getByRole('alert');
    expect(alert).toHaveTextContent('This renewal period already has this Task, so nothing was written.');
    expect(within(alert).getByText('Existing Task: Pay the renewal fee')).toBeInTheDocument();
    expect(alert).not.toHaveTextContent(TASK_B);
  });

  it('names no Task when none came', async () => {
    render(element(makeService({ confirm: refusal(PERIOD_TASK, { periodTaskId: TASK_B }) }), { version: '41' }));
    await click();
    expect(screen.getByRole('alert')).not.toHaveTextContent('Existing Task');
  });

  it('names no Task beside the unproven answer', async () => {
    const service = makeService({
      confirm: refusal('rules.renewal.period_task_unproven', { periodTaskName: 'Pay the renewal fee' }),
    });
    render(element(service, { version: '41' }));
    await click();
    expect(screen.getByRole('alert')).not.toHaveTextContent('Pay the renewal fee');
  });

  it.each(['rules.renewal.item_out_of_date', 'rules.renewal.unavailable'])(
    'shows the note %s beside the confirmation, in plain words',
    async note => {
      render(element(makeService({ confirm: confirmation(note) }), { version: '41' }));
      await click();
      const status = screen.getByRole('status');
      expect(status).toHaveTextContent(/Task created:/);
      expect(within(status).getByText(messageForConfirmNote(note) as string)).toBeInTheDocument();
      expect(document.body).not.toHaveTextContent(note);
      expect(document.body).not.toHaveTextContent('nothing was written');
    }
  );

  it.each([undefined, 'rules.renewal.something_new'])('shows no note for %p', async note => {
    render(element(makeService({ confirm: confirmation(note) }), { version: '41' }));
    await click();
    expect(screen.getByRole('status')).not.toHaveTextContent(/Check its dates|rules\./);
  });
});
