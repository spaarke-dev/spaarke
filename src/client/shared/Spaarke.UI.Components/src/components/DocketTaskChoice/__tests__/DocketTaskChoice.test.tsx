/**
 * DocketTaskChoice (spaarke-rules-engine-r1 task 408b-2).
 *
 * Pinned:
 *  - every box starts ticked; only a Task the server lets be left out has a box that can be cleared, and the others say why; where no Task
 *    can be left out there are no boxes;
 *  - a cleared Task asks for a reason, required only where the server says so; ticking again drops the reason; one reason for all;
 *  - the sentences, word for word, and when each is said;
 *  - a group with a legend, fields tied to their help and their error, live regions, and use with the keyboard alone;
 *  - keyboard focus stays in the block when a new preview takes the field away.
 */
import '@testing-library/jest-dom';
import * as React from 'react';
import { fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { DocketTaskChoice, type DocketTaskChoiceProps } from '../DocketTaskChoice';
import { NO_TASK_CHOICES, type DocketTaskChoices, type DocketTaskPreview } from '../taskChoiceModel';
import { later, preview, task } from './taskChoiceKit';

const seen: { choices: DocketTaskChoices } = { choices: NO_TASK_CHOICES };

/** Holds the choices as a host does. */
const Host: React.FC<Partial<DocketTaskChoiceProps> & { plan: DocketTaskPreview }> = ({ plan, ...rest }) => {
  const [choices, setChoices] = React.useState<DocketTaskChoices>(NO_TASK_CHOICES);
  seen.choices = choices;
  return (
    <FluentProvider theme={webLightTheme}>
      <DocketTaskChoice preview={plan} choices={choices} onChange={setChoices} {...rest} />
    </FluentProvider>
  );
};
const show = (plan: DocketTaskPreview = preview(), rest: Partial<DocketTaskChoiceProps> = {}) =>
  render(<Host plan={plan} {...rest} />);

const box = (name: string) => screen.getByRole('checkbox', { name });
const reasonOf = (name: string) => within(screen.getByRole('group', { name })).getByRole('textbox');
const result = () => screen.getByTestId('docket-task-choice-result');
const INTRO = "Clear the box of a Task you don't want. The others are created after you confirm.";
const REQUIRED = 'Why is this Task not needed? (required)';
const OPTIONAL = 'Why is this Task not needed? (optional)';
const FOR_ALL = 'Use this reason for all cleared Tasks';

describe('the boxes', () => {
  it('start ticked, in a group whose legend says what clearing one does', () => {
    show();
    const group = screen.getByRole('group', { name: INTRO });
    const boxes = within(group).getAllByRole('checkbox');
    expect(boxes).toHaveLength(3);
    for (const one of boxes) {
      expect(one).toBeChecked();
      expect(one).toBeEnabled();
    }
    expect(box('Task a')).toHaveAccessibleDescription('Due 2099-03-01Mandatory');
    expect(result()).toHaveTextContent('3 of 3 Tasks will be created.');
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
  });

  it('can be cleared only where the server lets the Task be left out; the others say why', () => {
    show(
      preview({
        tasks: [
          task('a'),
          task('b', { canBeLeftOut: false }),
          task('c', { canBeLeftOut: false, alternative: 'OpenTasks', taskClass: null }),
        ],
      })
    );
    const rows = screen.getAllByTestId('docket-task-choice-row');
    expect(box('Task a')).toBeEnabled();
    expect(rows[0]).not.toHaveTextContent('Always created');
    expect(box('Task b')).toBeDisabled();
    expect(box('Task b')).toBeChecked();
    expect(rows[1]).toHaveTextContent('Always created');
    expect(box('Task c')).toBeDisabled();
    expect(rows[2]).toHaveTextContent('Created only if this side of the renewal applies');
    expect(rows[2]).not.toHaveTextContent('Always created');
    // The side of a renewal is in no count.
    expect(result()).toHaveTextContent('2 of 2 Tasks will be created.');
  });

  it('are not there for the sides of a renewal either, of which one at most is created', () => {
    const side = task('c', { canBeLeftOut: false, alternative: 'OpenTasks' });
    show(preview({ canLeaveOut: false, tasks: [task('a'), side] }));
    expect(screen.getByText("You can't leave out Tasks here.")).toBeInTheDocument();
    expect(document.body).not.toHaveTextContent('All of them are created');
  });

  it('are not there when no Task can be left out here', () => {
    show(preview({ canLeaveOut: false }), { changed: true });
    expect(screen.queryByRole('checkbox')).not.toBeInTheDocument();
    expect(screen.queryByText(INTRO)).not.toBeInTheDocument();
    expect(screen.getByText("You can't leave out Tasks here. All of them are created.")).toBeInTheDocument();
    expect(screen.getAllByTestId('docket-task-choice-row')).toHaveLength(3);
    // There is no choice to check.
    expect(screen.queryByText(/Check your choices/)).not.toBeInTheDocument();
    expect(document.body).not.toHaveTextContent('Always created');
  });

  it('say a date that has passed, and none', () => {
    show(preview({ tasks: [task('a', { dueDate: '2001-01-01' }), task('b', { dueDate: null })] }), {
      today: '2026-12-30',
    });
    const rows = screen.getAllByTestId('docket-task-choice-row');
    expect(rows[0]).toHaveTextContent('Date passed');
    expect(rows[1]).toHaveTextContent('No due date');
    expect(rows[1]).not.toHaveTextContent('Date passed');
    expect(box('Task b')).toBeDisabled();
  });

  it('can not be changed while the host is saving', () => {
    show(preview(), { disabled: true });
    for (const one of screen.getAllByRole('checkbox')) expect(one).toBeDisabled();
  });
});

describe('the reason', () => {
  it('is asked for once a box is cleared, required only where the server says so, with its help', () => {
    show();
    fireEvent.click(box('Task a'));
    fireEvent.click(box('Task b'));
    expect(within(screen.getByRole('group', { name: 'Task a' })).getByLabelText(REQUIRED)).toBeRequired();
    expect(within(screen.getByRole('group', { name: 'Task b' })).getByLabelText(OPTIONAL)).not.toBeRequired();
    expect(reasonOf('Task a')).toHaveAccessibleDescription(
      'People who can open this Action and its right can read the reason.'
    );
    expect(screen.queryByText(/legal deadline/)).not.toBeInTheDocument();
  });

  it('is said to be missing at its field, where the host asks for it, until there is one', () => {
    show(preview(), { missingAt: ['a', 'b'] });
    fireEvent.click(box('Task a'));
    fireEvent.click(box('Task b'));
    expect(reasonOf('Task a')).toHaveAccessibleDescription(/^Give a reason\. This Task has a legal deadline\./);
    expect(reasonOf('Task a')).toBeInvalid();
    // An optional one never is.
    expect(reasonOf('Task b')).toBeValid();
    fireEvent.change(reasonOf('Task a'), { target: { value: 'Settled' } });
    expect(reasonOf('Task a')).toBeValid();
    expect(screen.queryByText(/legal deadline/)).not.toBeInTheDocument();
  });

  it('is said to be too long at once, and stays as it was typed', () => {
    show();
    fireEvent.click(box('Task b'));
    fireEvent.change(reasonOf('Task b'), { target: { value: 'x'.repeat(501) } });
    expect(reasonOf('Task b')).toHaveAccessibleDescription(/^Use 500 characters or fewer\./);
    expect(reasonOf('Task b')).toHaveValue('x'.repeat(501));
    fireEvent.change(reasonOf('Task b'), { target: { value: 'x'.repeat(500) } });
    expect(reasonOf('Task b')).toBeValid();
  });

  it('is gone when the box is ticked again', () => {
    show();
    fireEvent.click(box('Task a'));
    fireEvent.change(reasonOf('Task a'), { target: { value: 'Settled' } });
    expect(seen.choices.get('a')).toEqual({ dueDate: '2099-03-01', reason: 'Settled' });
    fireEvent.click(box('Task a'));
    expect(seen.choices.size).toBe(0);
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
    fireEvent.click(box('Task a'));
    expect(reasonOf('Task a')).toHaveValue('');
  });

  it('can be used for all cleared Tasks, from two on, and not while it is empty', () => {
    show();
    fireEvent.click(box('Task a'));
    fireEvent.change(reasonOf('Task a'), { target: { value: 'Settled' } });
    expect(screen.queryByRole('button', { name: FOR_ALL })).not.toBeInTheDocument();
    fireEvent.click(box('Task b'));
    const at = (name: string) => within(screen.getByRole('group', { name })).getByRole('button', { name: FOR_ALL });
    fireEvent.click(at('Task b'));
    expect(reasonOf('Task a')).toHaveValue('Settled');
    fireEvent.click(at('Task a'));
    expect(reasonOf('Task b')).toHaveValue('Settled');
    // The Task that is still ticked has none.
    expect(Array.from(seen.choices.keys())).toEqual(['a', 'b']);
  });

  it('gets keyboard focus when the host asks', () => {
    const { rerender } = show();
    fireEvent.click(box('Task a'));
    fireEvent.click(box('Task b'));
    rerender(<Host plan={preview()} focusOn={{ taskId: 'b', count: 1 }} />);
    expect(reasonOf('Task b')).toHaveFocus();
  });
});

describe('what is said', () => {
  it('names the later Tasks that go with a cleared one, and that a later Action can bring it back', () => {
    show(
      preview({
        laterTasks: [{ taskIds: ['a', 'b'], later: [later('Late fee', ['a']), later('Reminder'), later('Report')] }],
      })
    );
    expect(result()).not.toHaveTextContent('later');
    fireEvent.click(box('Task a'));
    expect(result()).toHaveAttribute('role', 'status');
    expect(within(result()).getByText("These later Tasks won't be created either: Late fee.")).toBeInTheDocument();
    expect(
      within(result()).getByText(
        'These later Tasks are created only while another Task of this group is open: Reminder, Report.'
      )
    ).toBeInTheDocument();
    expect(
      within(result()).getByText('A later Action can still create a Task that you leave out here.')
    ).toBeInTheDocument();
    expect(result()).toHaveTextContent('2 of 3 Tasks will be created.');
    fireEvent.click(box('Task a'));
    expect(result()).toHaveTextContent(/^3 of 3 Tasks will be created\.$/);
  });

  it('says when no Task is left, also when the Action has none', () => {
    const { unmount } = show(preview({ tasks: [task('b')] }));
    fireEvent.click(box('Task b'));
    expect(within(result()).getByText('No Tasks will be created. The Action is still recorded.')).toBeInTheDocument();
    unmount();
    show(preview({ tasks: [], canLeaveOut: false }));
    expect(within(result()).getByText('No Tasks will be created. The Action is still recorded.')).toBeInTheDocument();
    expect(screen.queryByText(/You can't leave out Tasks here/)).not.toBeInTheDocument();
  });

  it('says what else confirming does, without the names of fields or codes', () => {
    show(
      preview({
        stays: [
          { kind: 'CloseTask', key: 'purpose-9' },
          { kind: 'Notify', key: 'template-9' },
        ],
      })
    );
    expect(
      screen.getByText(
        'Confirming also does this, whichever Tasks you choose: closes Tasks that are open now, notifies people.'
      )
    ).toBeInTheDocument();
    expect(document.body).not.toHaveTextContent(/-9/);
  });

  it('says that something may be missing, without saying what', () => {
    show(preview({ unavailableFacts: ['asset.status.lifecycle'] }));
    expect(
      screen.getByText('Some information is missing or not visible to you, so the list of Tasks may not be complete.')
    ).toBeInTheDocument();
    expect(document.body).not.toHaveTextContent('lifecycle');
  });

  it('says in a live region that the Tasks were read again for another Action', () => {
    const { rerender } = show();
    const region = screen.getByTestId('docket-task-choice-changed');
    expect(region).toHaveAttribute('role', 'status');
    expect(region).toBeEmptyDOMElement();
    rerender(<Host plan={preview()} changed />);
    expect(region).toHaveTextContent('The Action changed, so the Tasks were read again. Check your choices.');
  });

  it('says nothing about what will happen while the Tasks are those of an earlier preview', () => {
    show(preview({ stays: [{ kind: 'Notify', key: 'x' }] }), { outdated: true });
    fireEvent.click(box('Task b'));
    expect(result()).toBeEmptyDOMElement();
    expect(screen.queryByText(/^Confirming also/)).not.toBeInTheDocument();
  });
});

describe('at the closing of a Task', () => {
  const CLOSING_INTRO = "Clear the box of a Task you don't want. The others are created after you close this Task.";

  it('the sentences are about the close, and the others are the same', () => {
    const { rerender } = show(preview({ stays: [{ kind: 'Notify', key: 'x' }] }), { door: 'closing' });
    expect(screen.getByRole('group', { name: CLOSING_INTRO })).toBeInTheDocument();
    expect(
      screen.getByText('Closing also does this, whichever Tasks you choose: notifies people.')
    ).toBeInTheDocument();
    for (const name of ['Task a', 'Task b', 'Task c']) fireEvent.click(box(name));
    for (const name of ['Task a', 'Task b', 'Task c']) {
      expect(reasonOf(name)).toHaveAccessibleDescription(
        'People who can open the next Action and its right can read the reason.'
      );
    }
    expect(within(result()).getByText('No Tasks will be created. This Task is still closed.')).toBeInTheDocument();
    expect(
      within(result()).getByText('A later Action can still create a Task that you leave out here.')
    ).toBeInTheDocument();
    rerender(<Host plan={preview()} door="closing" changed />);
    expect(screen.getByTestId('docket-task-choice-changed')).toHaveTextContent(
      'The Tasks changed since you opened this. Nothing was closed. Check them again.'
    );
    expect(document.body).not.toHaveTextContent(/confirm|still recorded|The Action changed/i);
  });
});

describe('the keyboard', () => {
  it('clears a box, writes the reason and uses it for all', async () => {
    const user = userEvent.setup();
    show();
    await user.tab();
    expect(box('Task a')).toHaveFocus();
    await user.keyboard(' ');
    expect(box('Task a')).not.toBeChecked();
    await user.tab();
    expect(reasonOf('Task a')).toHaveFocus();
    await user.keyboard('Settled');
    await user.tab();
    expect(box('Task b')).toHaveFocus();
    await user.keyboard(' ');
    await user.tab({ shift: true });
    expect(screen.getAllByRole('button', { name: FOR_ALL })[0]).toHaveFocus();
    await user.keyboard('{Enter}');
    expect(reasonOf('Task b')).toHaveValue('Settled');
  });

  it('keeps focus in the block when a new preview takes the field away', () => {
    const { rerender } = show();
    fireEvent.click(box('Task a'));
    reasonOf('Task a').focus();
    rerender(<Host plan={preview({ tasks: [task('b')] })} />);
    expect(screen.getByTestId('docket-task-choice')).toHaveFocus();
  });
});
