/**
 * taskChoiceModel - the pure part of the choice of Tasks (spaarke-rules-engine-r1 task 408b-2): the preview an Action's plan is shown with,
 * which of its Tasks the person cleared, and what follows from that. No React, no fetch.
 *
 * Rules held here:
 * - Whether Tasks can be left out, which of them and which only with a reason is the server's answer. Nothing here works it out.
 * - A cleared Task is kept with the due date it was cleared at. It stays cleared in a later preview only while that names the same Task
 *   with the same date and still lets it be left out; otherwise its box is ticked again and its reason is gone.
 * - A later Task never comes when the cleared Tasks include one that it names, or every Task of its block. When they include only others
 *   of the block, it comes only while another Task of the block is open.
 * - Of the two sides of a renewal period one at most is created, so its Tasks are in no count.
 */

/** A Task of the plan (`PreviewedTask`). */
export interface DocketPreviewTask {
  taskId: string;
  /** yyyy-MM-dd. */
  dueDate: string | null;
  name: string;
  /** Mandatory, Recommended or Optional. */
  taskClass: string | null;
  canBeLeftOut: boolean;
  reasonRequired: boolean;
  /** The side of a renewal period it is on; null for every other Task. */
  alternative: string | null;
}

/** Something the plan does beside creating a Task (`PreviewedEffect`). */
export interface DocketPreviewEffect {
  kind: string;
  key: string;
}

/** A Task that a later event may bring (`PreviewedLaterTask`). */
export interface DocketLaterTask {
  name: string;
  taskClass: string | null;
  onMissOrOutcomeOf: string[];
  onCompletionDateOf: string[];
}

/** The later Tasks of one block, whose Tasks in the plan are `taskIds` (`PreviewedLaterTasks`). */
export interface DocketLaterTasks {
  taskIds: string[];
  later: DocketLaterTask[];
}

/** What an Action would bring (`TaskChoicePreview`). */
export interface DocketTaskPreview {
  canLeaveOut: boolean;
  tasks: DocketPreviewTask[];
  stays: DocketPreviewEffect[];
  laterTasks: DocketLaterTasks[];
  /** Names of facts. They are not shown: only that there are some. */
  unavailableFacts: string[];
}

/** One Task that is not created, as a request names it (`LeaveOutRequest`). */
export interface DocketLeaveOut {
  taskId: string;
  dueDate: string;
  reason: string | null;
}

/** The cleared Tasks by their id, each with the date it was cleared at. */
export type DocketTaskChoices = ReadonlyMap<string, { dueDate: string; reason: string }>;

export const NO_TASK_CHOICES: DocketTaskChoices = new Map();

/** The longest reason the server takes, in characters. */
export const MAX_REASON_LENGTH = 500;

const isRecord = (value: unknown): value is Record<string, unknown> => typeof value === 'object' && value !== null;
const isStrings = (value: unknown): boolean => Array.isArray(value) && value.every(one => typeof one === 'string');
const every = (value: unknown, check: (one: Record<string, unknown>) => boolean): boolean =>
  Array.isArray(value) && value.every(one => isRecord(one) && check(one));

/** True for an answer of the preview's shape. */
export function isDocketTaskPreview(value: unknown): value is DocketTaskPreview {
  return (
    isRecord(value) &&
    typeof value.canLeaveOut === 'boolean' &&
    every(value.tasks, one => typeof one.taskId === 'string' && typeof one.name === 'string') &&
    every(value.stays, one => typeof one.kind === 'string') &&
    every(
      value.laterTasks,
      block =>
        isStrings(block.taskIds) &&
        every(
          block.later,
          one => typeof one.name === 'string' && isStrings(one.onMissOrOutcomeOf) && isStrings(one.onCompletionDateOf)
        )
    ) &&
    isStrings(value.unavailableFacts)
  );
}

/** Whether the person can clear this Task's box. */
export const canClear = (preview: DocketTaskPreview, task: DocketPreviewTask): boolean =>
  preview.canLeaveOut && task.canBeLeftOut === true && !!task.dueDate;

/** The choices that still hold for `preview`. */
export function keepTaskChoices(choices: DocketTaskChoices, preview: DocketTaskPreview): DocketTaskChoices {
  const kept = new Map<string, { dueDate: string; reason: string }>();
  preview.tasks.forEach(task => {
    const choice = choices.get(task.taskId);
    if (choice && choice.dueDate === task.dueDate && canClear(preview, task)) kept.set(task.taskId, choice);
  });
  return kept;
}

/** What a request sends for the cleared Tasks, in the order of the plan. */
export function leaveOutOf(choices: DocketTaskChoices, preview: DocketTaskPreview): DocketLeaveOut[] {
  return preview.tasks.flatMap(({ taskId }) => {
    const choice = choices.get(taskId);
    return choice ? [{ taskId, dueDate: choice.dueDate, reason: choice.reason.trim() || null }] : [];
  });
}

export const reasonTooLong = (reason: string): boolean => reason.trim().length > MAX_REASON_LENGTH;

export interface DocketReasonProblem {
  taskId: string;
  problem: 'missing' | 'tooLong';
}

/** The cleared Tasks whose reason cannot be sent, in the order of the plan. */
export function reasonProblems(choices: DocketTaskChoices, preview: DocketTaskPreview): DocketReasonProblem[] {
  return preview.tasks.flatMap<DocketReasonProblem>(({ taskId, reasonRequired }) => {
    const choice = choices.get(taskId);
    if (!choice) return [];
    if (reasonTooLong(choice.reason)) return [{ taskId, problem: 'tooLong' }];
    return reasonRequired && !choice.reason.trim() ? [{ taskId, problem: 'missing' }] : [];
  });
}

/** What the cleared Tasks mean for later ones, by name. */
export interface DocketLaterEffect {
  /** Tasks that never come. */
  never: string[];
  /** Tasks that come only while another Task of their block is open, block by block. */
  whileOpen: string[][];
}

const once = (names: string[]): string[] => Array.from(new Set(names));

export function laterTaskEffect(choices: DocketTaskChoices, preview: DocketTaskPreview): DocketLaterEffect {
  const cleared = (taskId: string) => choices.has(taskId);
  const never: string[] = [];
  const whileOpen: string[][] = [];
  preview.laterTasks.forEach(({ taskIds, later }) => {
    if (!taskIds.some(cleared)) return;
    const all = taskIds.every(cleared);
    const gone = (one: DocketLaterTask) =>
      all || one.onMissOrOutcomeOf.some(cleared) || one.onCompletionDateOf.some(cleared);
    never.push(...later.filter(gone).map(one => one.name));
    const others = later.filter(one => !gone(one)).map(one => one.name);
    if (others.length > 0) whileOpen.push(once(others));
  });
  return { never: once(never), whileOpen };
}

/** How many of the Tasks will be created; null when that cannot be said, because it depends on a side of a renewal period. */
export function createdTasks(
  choices: DocketTaskChoices,
  preview: DocketTaskPreview
): { created: number; all: number } | null {
  const sure = preview.tasks.filter(task => !task.alternative);
  const created = sure.filter(task => !choices.has(task.taskId)).length;
  return created === 0 && sure.length < preview.tasks.length ? null : { created, all: sure.length };
}

/** What a request with these choices leaves out: nothing, some of the Tasks, or every one that is sure to be created otherwise. */
export function leftOutExtent(choices: DocketTaskChoices, preview: DocketTaskPreview): 'nothing' | 'some' | 'all' {
  if (choices.size === 0) return 'nothing';
  return createdTasks(choices, preview)?.created === 0 ? 'all' : 'some';
}

const EFFECT_NAMES: Readonly<Record<string, string>> = {
  CloseTask: 'closes Tasks that are open now',
  UpdateField: 'updates the right',
  CreateRecord: 'suggests a related record',
  CreateFamilyMembers: 'suggests related records',
  Notify: 'notifies people',
  EmailDraft: 'prepares an email draft',
  RaiseRenewal: 'starts the next renewal period',
  SystemAction: 'records another Action',
};
const OTHER_EFFECT = 'makes another change';

/** The plan's other effects in words, each once. The names of fields, templates and codes are not shown. */
export function effectNames(stays: readonly DocketPreviewEffect[]): string[] {
  const named = (kind: string) =>
    Object.prototype.hasOwnProperty.call(EFFECT_NAMES, kind) ? EFFECT_NAMES[kind] : OTHER_EFFECT;
  return once(stays.map(one => named(one.kind)));
}
