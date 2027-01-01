/**
 * DocketTaskChoice - the Tasks an Action would create, each with a box the person clears when they don't want it
 * (spaarke-rules-engine-r1 task 408b-2). Props in, events out: the host reads the preview, holds the choices and sends them. Used by the
 * review card of a suggested Action and by the closing of a Task; `door` picks the sentences that differ between them.
 *
 * - Every box is ticked until the person clears it. A Task that can't be left out has a box that can't be cleared and says why; where no
 *   Task can be left out there are no boxes.
 * - A cleared Task asks for a reason. Ticking its box again drops the reason. Reasons are only in `choices`: this component keeps, logs
 *   and stores none.
 * - A missing reason is said at its field once the host has asked for it (`missingAt`), one that is too long at once.
 * - While `outdated`, the Tasks are those of an earlier preview, so nothing is said about what will happen.
 * - What changes with a choice is in live regions. Keyboard focus stays in the block when the field that had it goes away.
 *
 * Component justification (CLAUDE.md section 11): (1) Existing: `DocumentSubjectPicker` ticks files, and the review card's own list shows
 * a stored plan. (2) Extension: neither has a Task's reason, date and later Tasks, and the card's list is in a package this one can't use.
 * (3) Cost of doing nothing: each place that records an Action builds this choice again.
 *
 * Fluent v9 tokens only (ADR-021). No React 18-only API; not exported from the PCF-safe barrel.
 */

import * as React from 'react';
import {
  Badge,
  Button,
  Checkbox,
  Field,
  Text,
  Textarea,
  makeStyles,
  mergeClasses,
  tokens,
  useId,
} from '@fluentui/react-components';
import {
  canClear,
  createdTasks,
  effectNames,
  laterTaskEffect,
  reasonTooLong,
  type DocketPreviewTask,
  type DocketTaskChoices,
  type DocketTaskPreview,
} from './taskChoiceModel';

export const ALWAYS_CREATED = 'Always created';
export const RENEWAL_SIDE_ONLY = 'Created only if this side of the renewal applies';
export const REASON_REQUIRED_LABEL = 'Why is this Task not needed? (required)';
export const REASON_OPTIONAL_LABEL = 'Why is this Task not needed? (optional)';
export const REASON_FOR_ALL_LABEL = 'Use this reason for all cleared Tasks';
export const REASON_MISSING = 'Give a reason. This Task has a legal deadline.';
export const REASON_TOO_LONG = 'Use 500 characters or fewer.';
export const LATER_ACTION_NOTE = 'A later Action can still create a Task that you leave out here.';
export const CANNOT_LEAVE_OUT = "You can't leave out Tasks here. All of them are created.";
/** The same where the Tasks are on two sides of a renewal period, of which one at most is created. */
export const CANNOT_LEAVE_OUT_SIDES = "You can't leave out Tasks here.";
export const FACTS_MISSING =
  'Some information is missing or not visible to you, so the list of Tasks may not be complete.';

const laterNever = (names: string[]) => `These later Tasks won't be created either: ${names.join(', ')}.`;
const laterWhileOpen = (names: string[]) =>
  `These later Tasks are created only while another Task of this group is open: ${names.join(', ')}.`;

/** Where the person chooses: at a suggested Action that is confirmed, or at a Task that is closed. */
export type DocketTaskChoiceDoor = 'recording' | 'closing';

/** The sentences that differ by door. */
export const DOOR_WORDS: Readonly<
  Record<DocketTaskChoiceDoor, { intro: string; reasonHelp: string; alsoDoes: string; none: string; changed: string }>
> = {
  recording: {
    intro: "Clear the box of a Task you don't want. The others are created after you confirm.",
    reasonHelp: 'People who can open this Action and its right can read the reason.',
    alsoDoes: 'Confirming also does this, whichever Tasks you choose:',
    none: 'No Tasks will be created. The Action is still recorded.',
    changed: 'The Action changed, so the Tasks were read again. Check your choices.',
  },
  closing: {
    intro: "Clear the box of a Task you don't want. The others are created after you close this Task.",
    reasonHelp: 'People who can open the next Action and its right can read the reason.',
    alsoDoes: 'Closing also does this, whichever Tasks you choose:',
    none: 'No Tasks will be created. This Task is still closed.',
    changed: 'The Tasks changed since you opened this. Nothing was closed. Check them again.',
  },
};

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalS,
    minWidth: 0,
    overflowWrap: 'anywhere',
    color: tokens.colorNeutralForeground1,
  },
  group: { minWidth: 0, margin: 0, padding: 0, border: 'none' },
  legend: { padding: 0, marginBottom: tokens.spacingVerticalS },
  list: {
    listStyleType: 'none',
    margin: 0,
    padding: 0,
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalXS,
  },
  item: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalXXS,
    minWidth: 0,
    paddingTop: tokens.spacingVerticalXS,
    paddingBottom: tokens.spacingVerticalXS,
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
    borderRadius: tokens.borderRadiusMedium,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
  },
  /** A box that can't be cleared is dimmed; the name of its Task is not. */
  name: { color: tokens.colorNeutralForeground1 },
  meta: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    columnGap: tokens.spacingHorizontalS,
    rowGap: tokens.spacingVerticalXXS,
  },
  quiet: { color: tokens.colorNeutralForeground2 },
  reason: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'stretch',
    rowGap: tokens.spacingVerticalXS,
    minWidth: 0,
    paddingBottom: tokens.spacingVerticalXS,
  },
  forAll: { alignSelf: 'flex-start', maxWidth: '100%' },
  said: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalXS },
});

export interface DocketTaskChoiceProps {
  /** `recording` when absent. */
  door?: DocketTaskChoiceDoor;
  preview: DocketTaskPreview;
  /** The Tasks the person has cleared (`keepTaskChoices` after a new preview). */
  choices: DocketTaskChoices;
  onChange: (choices: DocketTaskChoices) => void;
  /** True when these Tasks were read again because the Action changed, or a choice no longer held. */
  changed?: boolean;
  /** True while `preview` is an earlier one: a newer is being read, or could not be. */
  outdated?: boolean;
  /** True while the choices can't be changed, such as while they are being saved. */
  disabled?: boolean;
  /** The Tasks at which a missing reason is said. */
  missingAt?: readonly string[];
  /** Another `count` moves keyboard focus to the reason of that Task. */
  focusOn?: { taskId: string; count: number } | null;
  /** Today as yyyy-MM-dd: a date before it reads "Date passed". */
  today?: string;
  className?: string;
}

interface TaskRowProps {
  task: DocketPreviewTask;
  /** The base of the row's element ids. */
  id: string;
  props: DocketTaskChoiceProps;
  register: (taskId: string, field: HTMLTextAreaElement | null) => void;
}

const TaskRow: React.FC<TaskRowProps> = ({ task, id, props, register }) => {
  const styles = useStyles();
  const { preview, choices, onChange, disabled, missingAt, today } = props;
  const { taskId, dueDate } = task;
  const nameId = `${id}-name`;
  const metaId = `${id}-meta`;
  const choice = choices.get(taskId);
  const clearable = canClear(preview, task);

  const tick = (ticked: boolean) => {
    if (!dueDate) return;
    const next = new Map(choices);
    if (ticked) next.delete(taskId);
    else next.set(taskId, { dueDate, reason: '' });
    onChange(next);
  };
  const write = (reason: string) => onChange(new Map(choices).set(taskId, { dueDate: dueDate ?? '', reason }));
  const copyToAll = (reason: string) => {
    const next = new Map<string, { dueDate: string; reason: string }>();
    choices.forEach((one, other) => next.set(other, { ...one, reason }));
    onChange(next);
  };

  const missing = !!choice && task.reasonRequired && !choice.reason.trim() && !!missingAt?.includes(taskId);
  const problem = choice && reasonTooLong(choice.reason) ? REASON_TOO_LONG : missing ? REASON_MISSING : undefined;
  const name = (
    <Text id={nameId} weight="semibold" className={styles.name}>
      {task.name}
    </Text>
  );

  return (
    <li className={styles.item} data-testid="docket-task-choice-row">
      {preview.canLeaveOut ? (
        <Checkbox
          checked={!choice}
          disabled={disabled || !clearable}
          label={name}
          aria-describedby={metaId}
          onChange={(_, data) => tick(data.checked === true)}
        />
      ) : (
        name
      )}
      <div id={metaId} className={styles.meta}>
        <Text>{dueDate ? `Due ${dueDate}` : 'No due date'}</Text>
        {dueDate && today && dueDate < today ? (
          <Badge appearance="tint" color="danger" shape="rounded">
            Date passed
          </Badge>
        ) : null}
        {task.taskClass ? <Text className={styles.quiet}>{task.taskClass}</Text> : null}
        {task.alternative ? (
          <Text className={styles.quiet}>{RENEWAL_SIDE_ONLY}</Text>
        ) : preview.canLeaveOut && !clearable ? (
          <Text className={styles.quiet}>{ALWAYS_CREATED}</Text>
        ) : null}
      </div>
      {choice ? (
        // The group names the Task its field and its button are about.
        <div role="group" aria-labelledby={nameId} className={styles.reason}>
          <Field
            label={task.reasonRequired ? REASON_REQUIRED_LABEL : REASON_OPTIONAL_LABEL}
            hint={DOOR_WORDS[props.door ?? 'recording'].reasonHelp}
            validationMessage={problem}
          >
            <Textarea
              ref={field => register(taskId, field)}
              value={choice.reason}
              readOnly={disabled}
              resize="vertical"
              autoComplete="off"
              aria-required={task.reasonRequired}
              onChange={(_, data) => write(data.value)}
            />
          </Field>
          {choices.size > 1 ? (
            <Button
              size="small"
              className={styles.forAll}
              // Without a reason here it would empty the others.
              disabledFocusable={disabled || !choice.reason.trim()}
              onClick={() => copyToAll(choice.reason)}
            >
              {REASON_FOR_ALL_LABEL}
            </Button>
          ) : null}
        </div>
      ) : null}
    </li>
  );
};

export const DocketTaskChoice: React.FC<DocketTaskChoiceProps> = props => {
  const { door = 'recording', preview, choices, changed, outdated, focusOn, className } = props;
  const words = DOOR_WORDS[door];
  const styles = useStyles();
  const id = useId('docket-task-choice');
  const root = React.useRef<HTMLDivElement>(null);
  const fields = React.useRef(new Map<string, HTMLTextAreaElement>());
  const register = React.useCallback((taskId: string, field: HTMLTextAreaElement | null) => {
    if (field) fields.current.set(taskId, field);
    else fields.current.delete(taskId);
  }, []);

  const focusCount = focusOn?.count ?? 0;
  const focusTask = focusOn?.taskId;
  React.useEffect(() => {
    if (focusCount > 0 && focusTask !== undefined) fields.current.get(focusTask)?.focus();
  }, [focusCount, focusTask]);

  // A new preview may take away the field the person is in.
  const inside = React.useRef(false);
  React.useLayoutEffect(() => {
    const block = root.current;
    if (inside.current && block && block.ownerDocument.activeElement === block.ownerDocument.body) block.focus();
  }, [preview]);

  const { tasks, canLeaveOut } = preview;
  const later = laterTaskEffect(choices, preview);
  const count = createdTasks(choices, preview);
  const effects = effectNames(preview.stays);
  const list =
    tasks.length > 0 ? (
      <ul className={styles.list}>
        {tasks.map((task, index) => (
          <TaskRow key={task.taskId} task={task} id={`${id}-${index}`} props={props} register={register} />
        ))}
      </ul>
    ) : null;

  return (
    <div
      ref={root}
      tabIndex={-1}
      className={mergeClasses(styles.root, className)}
      data-testid="docket-task-choice"
      onFocus={() => (inside.current = true)}
      onBlur={() => (inside.current = false)}
    >
      {/* Always in the page, so that a new sentence is announced. */}
      <div role="status" aria-atomic="false" data-testid="docket-task-choice-changed">
        {changed && canLeaveOut ? <Text>{words.changed}</Text> : null}
      </div>
      {preview.unavailableFacts.length > 0 ? <Text>{FACTS_MISSING}</Text> : null}
      {!canLeaveOut && tasks.length > 0 ? (
        <Text>{tasks.some(task => task.alternative) ? CANNOT_LEAVE_OUT_SIDES : CANNOT_LEAVE_OUT}</Text>
      ) : null}
      {tasks.some(task => canClear(preview, task)) ? (
        <fieldset className={styles.group}>
          <legend className={styles.legend}>
            <Text>{words.intro}</Text>
          </legend>
          {list}
        </fieldset>
      ) : (
        list
      )}
      {!outdated && effects.length > 0 ? <Text>{`${words.alsoDoes} ${effects.join(', ')}.`}</Text> : null}
      <div role="status" aria-atomic="false" className={styles.said} data-testid="docket-task-choice-result">
        {outdated ? null : (
          <>
            {later.never.length > 0 ? <Text>{laterNever(later.never)}</Text> : null}
            {later.whileOpen.map((names, index) => (
              <Text key={index}>{laterWhileOpen(names)}</Text>
            ))}
            {choices.size > 0 ? <Text>{LATER_ACTION_NOTE}</Text> : null}
            {count && (canLeaveOut || count.all === 0) ? (
              <Text weight="semibold">
                {count.created === 0 ? words.none : `${count.created} of ${count.all} Tasks will be created.`}
              </Text>
            ) : null}
          </>
        )}
      </div>
    </div>
  );
};
