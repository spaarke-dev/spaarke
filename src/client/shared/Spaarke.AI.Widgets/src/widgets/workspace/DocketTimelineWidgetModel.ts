/**
 * DocketTimelineWidgetModel - the pure part of the docket timeline (spaarke-rules-engine-r1 task 601, FR-20, FR-37): turning the timeline
 * route's answer into the rows, next steps and notes the view shows. No React, no fetch.
 *
 * Rules held here (each from the task's binding constraints):
 * - Projected items are never docketed deadlines (task 114, wave 4b review). Every projected row is labelled "Projected" in text and is
 *   never "overdue": one dated before the as-of date carries only "Check: may be overdue", and nothing counts such rows.
 * - Real wins (task 114, wave 4b fix A): a projected item of the same right, rule key and member key as a real engine Task is dropped.
 *   The server already does this; the view does it again so a merged family list can never show both.
 * - Diagnostics are information, never defects (R4c-7, wave 4b fix A): every kind the projection or a plan can report has its own
 *   case, `NotStarted` and `ExpectedMilestoneRecorded` included, and an unknown kind is shown as information too.
 * - "Missed" is never shown: a status or outcome named so reads "Date passed" (owner 2026-12-12).
 * - A Task a person left out is never a row: it has a list of its own, and is in no count (task 408b-2).
 */

import {
  RULE_LEFT_OUT_TEXT,
  formatDateOnly,
  parseDueDate,
  type RuleLeftOutTaskKey,
  type RuleTimelineEntry,
  type RuleTimelineLeftOutTask,
  type RuleTimelineProjection,
} from '@spaarke/ui-components';

export type TimelineTarget = { kind: 'right'; id: string } | { kind: 'family'; id: string };

/** One row of the timeline. */
export interface TimelineRow {
  key: string;
  entry: RuleTimelineEntry;
  projected: boolean;
  /** The words for what the row is ("Task", "Action", "Renewal period"). */
  kindLabel: string;
  /** The row's title: the event's name, else its type code, else its kind. */
  title: string;
  /** The status shown for an actual row (never "Missed"); "Projected" for a projected row. */
  statusLabel: string;
  /** "Estimated" when a projected row's date depends on an Action that has not happened. */
  estimated: boolean;
  /** True for a projected row dated before the as-of date (K-4b-4): shown as "Check: may be overdue", never counted. */
  mayBeOverdue: boolean;
  /** True for an actual Task with an event id: its provenance can be opened. */
  canExplain: boolean;
  /** True when a rule created the row or would create it (it carries a rule key): the draft assurance label applies (FR-12). */
  ruleMade: boolean;
  /** "Created when ..." for a projected row (FR-37), from its trigger; null for an actual row or an unknown trigger. */
  createdWhen: string | null;
  /** The projected row's rule, inline (FR-37 provenance for an item that has no Task yet); null for an actual row. */
  projectedRule: { ruleKey: string; version: number | null; contentHash: string | null } | null;
  /** The 1-based member number of the row's right in a family view; null for a right view. */
  memberNumber: number | null;
}

/** One Task a person left out. */
export interface LeftOutRow {
  key: string;
  /** As `TimelineRow.title`: a Task that was not created has no name, so its type code. */
  title: string;
  date: string;
  /** Who left it out, and when. */
  line: string;
  hasReason: boolean;
  /** How the reason is asked for. */
  task: RuleLeftOutTaskKey;
  memberLabel: string | null;
}

/** One possible next step. */
export interface NextStepRow {
  key: string;
  text: string;
  ruleKey: string | null;
  memberLabel: string | null;
}

/** One note about the projection (a diagnostic, the caveat). Always information. */
export interface TimelineNote {
  key: string;
  title: string;
  message: string;
  memberLabel: string | null;
}

export const PROJECTED_LABEL = 'Projected';
export const ESTIMATED_LABEL = 'Estimated';
export const MAY_BE_OVERDUE_LABEL = 'Check: may be overdue';

const isRecord = (value: unknown): value is Record<string, unknown> => typeof value === 'object' && value !== null;
const str = (value: unknown): string | null => (typeof value === 'string' && value.length > 0 ? value : null);

/** The words for a status. `Missed` is never shown. */
export function statusLabel(status: string): string {
  const normalized = status.replace(/[\s_-]/g, '').toLowerCase();
  if (normalized === 'missed') return 'Date passed';
  if (normalized === 'notapplicable') return 'Not applicable';
  return status;
}

function kindLabel(kind: string): string {
  return kind === 'RenewalPeriod' ? 'Renewal period' : kind;
}

const isProjected = (entry: RuleTimelineEntry): boolean => entry.source === 'Projected';

/**
 * "Created when ..." for a projected item (FR-37, design 8.8), from its trigger (`ProjectedTrigger`): what has to happen for the item
 * to become a real Task. Reads `origin` only to choose the words: whether the date is an estimate is `dateBasis`'s alone (wave 4b fix A).
 */
export function createdWhen(projectedJson: Record<string, unknown> | null | undefined): string | null {
  const trigger = projectedJson && isRecord(projectedJson.trigger) ? projectedJson.trigger : null;
  if (!trigger) return null;
  const action = str(trigger.actionTypeCode);
  const actionDate = str(trigger.actionDate);
  switch (str(trigger.origin)) {
    case 'RecordedAction':
      return `Created from ${action ?? 'a recorded Action'}${actionDate ? ` recorded on ${actionDate}` : ''}`;
    case 'ExpectedAction':
      return `Created when ${action ?? 'an expected Action'} is recorded${actionDate ? ` (expected ${actionDate})` : ''}`;
    case 'PreviousPeriod': {
      const period = typeof trigger.previousPeriodNumber === 'number' ? trigger.previousPeriodNumber : null;
      return period !== null
        ? `Created when period ${period} is completed`
        : 'Created when the previous period is completed';
    }
    default:
      return null;
  }
}

/** The rule of a projected item, from its JSON (`rule`) with the entry's own key and version as the fallback. */
function projectedRule(entry: RuleTimelineEntry): TimelineRow['projectedRule'] {
  const rule = entry.projected && isRecord(entry.projected.rule) ? entry.projected.rule : null;
  const ruleKey = (rule && str(rule.ruleKey)) ?? entry.ruleKey ?? null;
  if (!ruleKey) return null;
  const version = rule && typeof rule.version === 'number' ? rule.version : (entry.ruleVersion ?? null);
  return { ruleKey, version, contentHash: rule ? str(rule.contentHash) : null };
}

/** The identity of an engine Task or projected item: right + rule key + member key. Null when the entry has no rule stamp. */
function ruleIdentity(entry: RuleTimelineEntry): string | null {
  if (!entry.ruleKey || !entry.memberKey) return null;
  return `${entry.rightId.toLowerCase()}|${entry.ruleKey}|${entry.memberKey}`;
}

/**
 * The rows to show, in the server's order (date order, undated last). Projected rows are dropped when `includeProjected` is false, and
 * when a real engine Task of the same right, rule key and member key exists (real wins).
 */
export function buildRows(
  entries: readonly RuleTimelineEntry[],
  options: { asOf: string; includeProjected: boolean; memberOrder?: readonly string[] }
): TimelineRow[] {
  const realTasks = new Set<string>();
  for (const entry of entries) {
    if (!isProjected(entry) && entry.kind === 'Task') {
      const identity = ruleIdentity(entry);
      if (identity) realTasks.add(identity);
    }
  }

  // uac-r2 (2026-12-21): "Member N" numbers only the readable members the server returned (`members[]`), 1..n with no gaps; never
  // a server-side position, which could hint at a member the caller cannot read.
  const memberIndex = new Map<string, number>();
  options.memberOrder?.forEach((id, index) => memberIndex.set(id.toLowerCase(), index + 1));

  const rows: TimelineRow[] = [];
  entries.forEach((entry, index) => {
    const projected = isProjected(entry);
    if (projected) {
      if (!options.includeProjected) return;
      const identity = ruleIdentity(entry);
      if (identity && realTasks.has(identity)) return;
    }
    const date = entry.date ?? null;
    rows.push({
      key:
        entry.eventId ??
        `${entry.source}-${entry.rightId}-${entry.ruleKey ?? ''}-${entry.memberKey ?? ''}-${date ?? ''}-${index}`,
      entry,
      projected,
      kindLabel: kindLabel(entry.kind),
      title: entry.name ?? entry.typeCode ?? kindLabel(entry.kind),
      statusLabel: projected ? PROJECTED_LABEL : statusLabel(entry.status),
      estimated: projected && entry.dateBasis === 'Estimated',
      // ISO yyyy-MM-dd compares as text.
      mayBeOverdue: projected && date !== null && date < options.asOf,
      canExplain: !projected && entry.kind === 'Task' && typeof entry.eventId === 'string' && entry.eventId.length > 0,
      ruleMade: typeof entry.ruleKey === 'string' && entry.ruleKey.length > 0,
      createdWhen: projected ? createdWhen(entry.projected) : null,
      projectedRule: projected ? projectedRule(entry) : null,
      memberNumber: options.memberOrder ? (memberIndex.get(entry.rightId.toLowerCase()) ?? null) : null,
    });
  });
  return rows;
}

/** The Tasks people left out, in date order. The day it was done is the reader's own calendar day. */
export function buildLeftOut(
  members: ReadonlyArray<{ rightId: string; leftOut: readonly RuleTimelineLeftOutTask[] | null | undefined }>,
  memberOrder?: readonly string[]
): LeftOutRow[] {
  return members
    .flatMap(({ rightId, leftOut }) =>
      (leftOut ?? []).map((left): LeftOutRow => {
        const at = parseDueDate(left.leftOutAt);
        return {
          key: [rightId, left.actionId, left.ruleKey, left.memberKey].join('|'),
          title: left.typeCode ?? kindLabel('Task'),
          date: left.date,
          line: RULE_LEFT_OUT_TEXT.leftOut(left.leftOutByName ?? null, at ? formatDateOnly(at) : left.leftOutAt),
          hasReason: left.hasReason,
          task: { actionId: left.actionId, rightId, ruleKey: left.ruleKey, memberKey: left.memberKey },
          memberLabel: memberLabelFor(rightId, memberOrder),
        };
      })
    )
    .sort((a, b) => (a.date === b.date ? 0 : a.date < b.date ? -1 : 1)); // ISO yyyy-MM-dd compares as text.
}

/** The words for a next step (`NextStepKind`). */
function nextStepText(step: Record<string, unknown>): string {
  const action = str(step.actionTypeCode);
  const task = str(step.taskTypeCode);
  const outcome = str(step.outcome);
  switch (str(step.kind)) {
    case 'CompleteTask':
      return `Close ${task ?? 'the Task'} as ${outcome ? statusLabel(outcome) : 'an outcome its type allows'}${action ? `, which records ${action}` : ''}`;
    case 'ClosesGroup':
      return `Recording ${action ?? 'an Action'} closes the open Tasks of its group`;
    case 'ClosesBlock':
      return `Recording ${action ?? 'an Action'} closes every open Task of this rule`;
    case 'AddsMemberOnAction':
      return `Recording ${action ?? 'an Action'} adds a further Task`;
    case 'AddsMemberOnMiss':
      return 'If a date passes, a further Task is added';
    case 'ConfirmsWatch':
      return `Recording ${action ?? 'an Action'} confirms what is being watched`;
    case 'LapsesWatch':
      return `With no confirming Action by its date, the watch item lapses${action ? ` and records ${action}` : ''}`;
    default:
      return action ?? task ?? 'Another step is possible';
  }
}

function memberLabelFor(rightId: string | null, memberOrder?: readonly string[]): string | null {
  if (!rightId || !memberOrder) return null;
  const index = memberOrder.findIndex(id => id.toLowerCase() === rightId.toLowerCase());
  return index >= 0 ? `Member ${index + 1}` : null;
}

/** The possible next steps of one or more projections (`TimelineProjectionView.nextSteps`), with exact repeats removed. */
export function buildNextSteps(
  projections: ReadonlyArray<{ rightId: string | null; projection: RuleTimelineProjection | null | undefined }>,
  memberOrder?: readonly string[]
): NextStepRow[] {
  const seen = new Set<string>();
  const rows: NextStepRow[] = [];
  for (const { rightId, projection } of projections) {
    const steps = projection && Array.isArray(projection.nextSteps) ? (projection.nextSteps as unknown[]) : [];
    steps.forEach(step => {
      if (!isRecord(step)) return;
      const rule = isRecord(step.rule) ? step.rule : null;
      const text = nextStepText(step);
      const key = [rightId ?? '', str(step.blockId) ?? '', str(step.kind) ?? '', text].join('|');
      if (seen.has(key)) return;
      seen.add(key);
      rows.push({
        key,
        text,
        ruleKey: rule ? str(rule.ruleKey) : null,
        memberLabel: memberLabelFor(rightId, memberOrder),
      });
    });
  }
  return rows;
}

/**
 * The title of a diagnostic kind (`ProjectionDiagnosticKind`, and the plan's `PlanDiagnosticKind.NotStarted`). Every kind is
 * information: none is a defect and none blocks. An unknown kind is information too.
 */
export function diagnosticTitle(kind: string | null): string {
  switch (kind) {
    case 'MissingFact':
      return 'A fact is missing, so later items are not shown';
    case 'HitPolicyConflict':
      return 'More than one rule matched a step';
    case 'OutsideCalendarCoverage':
      return 'A date falls outside the calendars, so it is not shown';
    case 'ContentDefect':
      return 'A rule could not be evaluated as written';
    case 'ExpectedDateElapsed':
      return 'An expected Action is past its expected date and not recorded';
    case 'StepLimitReached':
      return 'The projection stopped at its step limit; more items may follow';
    case 'UnknownRule':
      return "A rule is not in the rules in use, so its next steps aren't known";
    case 'UnknownTaskType':
      return "A Task type is not in the catalog, so its outcomes aren't known";
    case 'CatalogMissing':
      return "There is no catalog, so Task outcomes aren't known";
    case 'ExpectedMilestoneRecorded':
      // Wave 4b fix A: the milestone's date is already recorded, so what it derives is computed from that date, not estimated.
      return 'An expected milestone is already recorded; items from it use the recorded date';
    case 'FirstApplicationTypeNotCounted':
      return 'First application of a type the rule does not count from';
    case 'RenewalPeriodPassedOver':
      // Beside the projected periods: the message says which period, and until when it can or could be paid.
      return 'Renewal period without a record';
    case 'NoRenewalRule':
      return 'No renewal rule found';
    case 'NotStarted':
      // R4c-7: information only. Never a review item, never blocking.
      return 'A rule has not started for this right yet';
    default:
      return 'Note';
  }
}

/** The notes of one or more projections plus the response's caveat. */
export function buildNotes(
  caveats: ReadonlyArray<{ code: string; message: string }>,
  projections: ReadonlyArray<{ rightId: string | null; projection: RuleTimelineProjection | null | undefined }>,
  memberOrder?: readonly string[]
): TimelineNote[] {
  const notes: TimelineNote[] = caveats.map(c => ({
    key: `caveat-${c.code}`,
    title: 'About projected items',
    message: c.message,
    memberLabel: null,
  }));
  for (const { rightId, projection } of projections) {
    const diagnostics =
      projection && Array.isArray(projection.diagnostics) ? (projection.diagnostics as unknown[]) : [];
    diagnostics.forEach((d, index) => {
      if (!isRecord(d)) return;
      const kind = str(d.kind);
      const parts = [str(d.message)];
      // R4c-7: a NotStarted diagnostic shows its stage codes.
      if (kind === 'NotStarted') {
        const stage = str(d.stageCode);
        const starts = Array.isArray(d.startStageCodes)
          ? (d.startStageCodes as unknown[]).filter(s => typeof s === 'string')
          : [];
        if (stage) parts.push(`Stage: ${stage}.`);
        if (starts.length > 0) parts.push(`Starts at: ${starts.join(', ')}.`);
      }
      notes.push({
        key: `diag-${rightId ?? ''}-${index}`,
        title: diagnosticTitle(kind),
        message: parts.filter(Boolean).join(' '),
        memberLabel: memberLabelFor(rightId, memberOrder),
      });
    });
  }
  return notes;
}
