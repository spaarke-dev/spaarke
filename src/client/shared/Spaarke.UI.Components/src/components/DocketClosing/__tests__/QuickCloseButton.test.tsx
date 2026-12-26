/**
 * QuickCloseButton (spaarke-rules-engine-r1 task 602, FR-19, NFR-13).
 *
 * Pinned:
 *  - the outcome picker lists exactly the outcomes handed in (the server's list for the Task type), never a built-in list;
 *  - "Missed" is never shown: the outcome reads "Date passed" (and the request still carries the server's own name);
 *  - nothing is chosen for the person: Close is off until an outcome is picked; with no outcomes the bar says so and offers nothing;
 *  - the request carries the Task, the chosen outcome and the right (and the date only when asked for);
 *  - NEGATIVE: a failed call shows its plain reason, never "Closed as ...", and does not call onClosed;
 *  - every control works from the keyboard.
 */

import '@testing-library/jest-dom';
import * as React from 'react';
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { QuickCloseButton } from '../QuickCloseButton';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { closed, failed, makeService, renderWithTheme, RIGHT, TASK, TASK_B } from './docketTestKit';

const OUTCOMES = ['Completed', 'Waived', 'Abandoned'];

const combo = () => screen.getByRole('combobox');
const closeButton = () => screen.getByRole('button', { name: /^Close task$/ });

async function pick(label: string) {
  fireEvent.click(combo());
  fireEvent.click(await screen.findByRole('option', { name: label }));
}

describe('QuickCloseButton', () => {
  it('lists only the outcomes handed in for the Task type', async () => {
    renderWithTheme(<QuickCloseButton service={makeService({})} taskId={TASK} rightId={RIGHT} outcomes={OUTCOMES} />);
    fireEvent.click(combo());
    const options = await screen.findAllByRole('option');
    expect(options.map(o => o.textContent)).toEqual(['Completed', 'Waived', 'Abandoned']);
    expect(screen.queryByRole('option', { name: 'Extended' })).toBeNull();
    expect(screen.queryByRole('option', { name: 'Date passed' })).toBeNull();
  });

  it('shows the Missed outcome as "Date passed" and sends the server\'s own name', async () => {
    const service = makeService({ close: { ok: true, value: closed({ outcome: 'Missed', status: 'Closed' }) } });
    renderWithTheme(<QuickCloseButton service={service} taskId={TASK} rightId={RIGHT} outcomes={['Completed', 'Missed']} />);
    fireEvent.click(combo());
    expect(await screen.findByRole('option', { name: 'Date passed' })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('option', { name: 'Date passed' }));
    fireEvent.click(closeButton());
    await screen.findByText('Closed as Date passed.');
    expect(service.close).toHaveBeenCalledWith({ taskId: TASK, outcome: 'Missed', rightId: RIGHT, completedDate: undefined });
    expect(document.body.textContent ?? '').not.toMatch(/missed/i);
  });

  it('chooses nothing for the person: Close is off until an outcome is picked', async () => {
    const service = makeService({});
    renderWithTheme(<QuickCloseButton service={service} taskId={TASK} rightId={RIGHT} outcomes={OUTCOMES} />);
    expect(closeButton()).toBeDisabled();
    await pick('Waived');
    expect(closeButton()).toBeEnabled();
    expect(service.close).not.toHaveBeenCalled();
  });

  it('closes with the chosen outcome, shows the result and tells the host', async () => {
    const service = makeService({ close: { ok: true, value: closed({ outcome: 'Waived', status: 'Closed', siblingsClosed: 2 }) } });
    const onClosed = jest.fn();
    renderWithTheme(<QuickCloseButton service={service} taskId={TASK} rightId={RIGHT} outcomes={OUTCOMES} onClosed={onClosed} />);
    await pick('Waived');
    fireEvent.click(closeButton());
    expect(await screen.findByText(/Closed as Waived\. 2 related Tasks were closed with it\./)).toBeInTheDocument();
    expect(service.close).toHaveBeenCalledTimes(1);
    expect(service.close).toHaveBeenCalledWith({ taskId: TASK, outcome: 'Waived', rightId: RIGHT, completedDate: undefined });
    expect(onClosed).toHaveBeenCalledTimes(1);
    expect(onClosed.mock.calls[0][0].outcome).toBe('Waived');
    // Closed once; the bar does not offer a second close.
    expect(closeButton()).toBeDisabled();
  });

  it('NEGATIVE: a failed close shows its reason, never a success, and does not tell the host', async () => {
    const service = makeService({
      close: failed(409, 'rules.closure.already_closed', 'This Task is already closed with another outcome.'),
    });
    const onClosed = jest.fn();
    renderWithTheme(<QuickCloseButton service={service} taskId={TASK} rightId={RIGHT} outcomes={OUTCOMES} onClosed={onClosed} />);
    await pick('Completed');
    fireEvent.click(closeButton());
    const alert = await screen.findByRole('alert');
    expect(within(alert).getByText('This Task is already closed with another outcome.')).toBeInTheDocument();
    expect(screen.queryByText(/Closed as/)).toBeNull();
    expect(onClosed).not.toHaveBeenCalled();
    // The person can try again.
    expect(closeButton()).toBeEnabled();
  });

  it('offers nothing when the host has no outcomes for the Task type (no built-in fallback)', () => {
    const service = makeService({});
    renderWithTheme(<QuickCloseButton service={service} taskId={TASK} rightId={RIGHT} outcomes={undefined} />);
    expect(screen.getByText(/outcomes aren't available/)).toBeInTheDocument();
    expect(combo()).toBeDisabled();
    expect(closeButton()).toBeDisabled();
  });

  it('sends the completion date only when the host asks for the field and a date is entered', async () => {
    const service = makeService({});
    renderWithTheme(
      <QuickCloseButton service={service} taskId={TASK} rightId={RIGHT} outcomes={OUTCOMES} allowCompletedDate today="2026-12-14" />,
    );
    const date = screen.getByLabelText('Completion date') as HTMLInputElement;
    expect(date.max).toBe('2026-12-14');
    fireEvent.change(date, { target: { value: '2026-12-10' } });
    await pick('Completed');
    fireEvent.click(closeButton());
    await waitFor(() => expect(service.close).toHaveBeenCalled());
    expect(service.close).toHaveBeenCalledWith({ taskId: TASK, outcome: 'Completed', rightId: RIGHT, completedDate: '2026-12-10' });
  });

  it('shows the completion date field when the server answers that this Task needs a date, and sends it (task 405b)', async () => {
    const service = makeService({
      close: failed(400, 'rules.closure.completed_date_required', 'A renewal Task closed as Completed needs the date the renewal was paid.'),
    });
    renderWithTheme(<QuickCloseButton service={service} taskId={TASK} rightId={RIGHT} outcomes={OUTCOMES} today="2027-01-20" />);
    await pick('Completed');
    expect(screen.queryByLabelText('Completion date')).toBeNull();
    fireEvent.click(closeButton());
    fireEvent.change(await screen.findByLabelText('Completion date'), { target: { value: '2027-01-15' } });
    fireEvent.click(closeButton());
    await waitFor(() => expect(service.close).toHaveBeenCalledTimes(2));
    expect(service.close).toHaveBeenLastCalledWith({ taskId: TASK, outcome: 'Completed', rightId: RIGHT, completedDate: '2027-01-15' });
  });

  it('works from the keyboard: Tab to the picker, arrows and Enter to choose, Tab to Close, Enter to close', async () => {
    const user = userEvent.setup();
    const service = makeService({});
    renderWithTheme(<QuickCloseButton service={service} taskId={TASK} rightId={RIGHT} outcomes={OUTCOMES} />);
    await user.tab();
    expect(combo()).toHaveFocus();
    await user.keyboard('{ArrowDown}');
    await screen.findAllByRole('option');
    await user.keyboard('{ArrowDown}{Enter}');
    await waitFor(() => expect(closeButton()).toBeEnabled());
    await user.tab();
    expect(closeButton()).toHaveFocus();
    await user.keyboard('{Enter}');
    await screen.findByText(/Closed as/);
    expect(service.close).toHaveBeenCalledTimes(1);
    expect(service.close.mock.calls[0][0].outcome).toBe('Waived');
  });
});

describe('QuickCloseButton reuse', () => {
  it('starts clean when the same instance is shown for another Task', async () => {
    const service = makeService({});
    const { rerender } = renderWithTheme(<QuickCloseButton service={service} taskId={TASK} rightId={RIGHT} outcomes={OUTCOMES} />);
    await pick('Waived');
    fireEvent.click(closeButton());
    await screen.findByText(/Closed as/);
    rerender(
      <FluentProvider theme={webLightTheme}>
        <QuickCloseButton service={service} taskId={TASK_B} rightId={RIGHT} outcomes={OUTCOMES} />
      </FluentProvider>,
    );
    await waitFor(() => expect(screen.queryByText(/Closed as/)).toBeNull());
    expect(closeButton()).toBeDisabled();
  });
});
