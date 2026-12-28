/**
 * The Procedures page's decisions, kept free of React so they can be tested (ebilling-r1 task 196; RuleReview `reviewActions.ts` shape).
 *
 * - {@link afterWriteFailure}: what a refused or failed write does to the page (design note section 4, uac-r2 conditions 5-6, ontology-r1
 *   point 4). One answer per failure: reload or not, Retry or not, read-only or not, the notice. A failure is never shown as success.
 * - {@link writeControls}: which write buttons a version or the Procedure shows. Nothing is shown before `GET /procedures/{id}` has
 *   succeeded, nothing after a 403, and Publish is off while drafting is pending (ontology-r1 condition 1, ISS-074).
 * - {@link publishResultNotice}: the publish result in counts, never ids (ontology-r1 points 2, 3).
 * - {@link retireVersionMessage}: what retiring a version does (owner choice C1), derived from the server code, not from the design note.
 * - {@link rateCardControls}, {@link canImportRates}, {@link publishRatesCheck} and the rate wording (#4465): a Rate card Procedure's rates.
 */

import {
  CODE_ALREADY_DRAFTED,
  CODE_DRAFTING_IN_PROGRESS,
  CODE_DRAFTING_STATE_UNKNOWN,
  CODE_PUBLISH_INVALID,
  CODE_FILE_STORE_NOT_CONFIGURED,
  CODE_RATE_IMPORT_FAILED,
  CODES_RATES_UNKNOWN,
  CODE_RULESET_MISSING,
  CODE_SCOPE_LOCKED,
  CODE_SOURCE_MISSING,
  CODE_TOO_MANY_RULES,
  describeFailure,
  isBillingAdminRefusal,
  isEbillingDisabled,
  type ApiFailure,
  type FieldError,
  type ProcedureApi,
  type ProcedurePermissions,
  type VersionPermissionFlag,
  type ProcedureVersionPublished,
  type ProcedureVersionView,
  type ProcedureView,
  type RateCardView,
  type RateRowError,
  type VersionDates,
  isRightsUnanswered,
} from './procedureApi';

// ─────────────────────────────────────────────────────────────────────────────
// Notices
// ─────────────────────────────────────────────────────────────────────────────

export type NoticeIntent = 'error' | 'warning' | 'success' | 'info';

export interface Notice {
  intent: NoticeIntent;
  title?: string;
  /** Sentences shown in order. */
  lines: string[];
  failure?: ApiFailure;
  /** Offer "Open rules" (Rule Review on the Procedure's rule set). */
  openRules?: boolean;
  /** Offer Retry (a network failure of a write whose outcome is not in doubt, or of a read). */
  retry?: boolean;
  /** The label of the action `retry` offers ("Retry" when absent; "Reload" when the action is a reload, not a resend of a write). */
  retryLabel?: string;
}

// ─────────────────────────────────────────────────────────────────────────────
// Access
// ─────────────────────────────────────────────────────────────────────────────

/**
 * Whether the server's permission flags decide the write buttons (`byFlags`), or a write was refused with the billing-admin 403 and every
 * write button is hidden whatever the flags say (`readOnly`, the second safety net). A successful read never grants anything: the buttons
 * come only from the flags (owner option A, review of task 196 finding 1).
 *
 * The flags are UX only. Every write route decides for itself (`BillingAdminAuthorization`), and the page shows its refusal.
 */
export type PageAccess = 'byFlags' | 'readOnly';

/**
 * New Procedure: only when `GET /procedures/permissions` answered `canCreate: true`. Not read yet, a failed or 403 read, or a missing,
 * null or false flag hides it.
 */
export const canCreateProcedure = (access: PageAccess, canCreate: boolean | null | undefined): boolean =>
  access !== 'readOnly' && canCreate === true;

/**
 * Reads `canCreate` (on the first list load). A refusal, and a missing or null flag, are false. A read that got no answer (network, 5xx, a 403
 * whose rights check the server could not make) is null: New Procedure stays hidden, and the page asks again the next time the list is shown.
 */
export async function readCanCreate(api: Pick<ProcedureApi, 'createPermissions'>): Promise<boolean | null> {
  try {
    const result = await api.createPermissions();
    if (result.ok) return result.value.canCreate === true;
    const f = result.failure;
    return f.status === 0 || f.status >= 500 || isRightsUnanswered(f) ? null : false;
  } catch (error: unknown) {
    // The client returns failures as values; anything thrown still means "not shown" (fail closed), and the route decides anyway.
    console.warn('[ProceduresPage] The create permission could not be read; New Procedure is hidden.', error);
    return null;
  }
}

/**
 * The page's access after a failed call: read-only only on the billing-admin refusal (`isBillingAdminRefusal`, reasonCode
 * `sdap.access.deny.insufficient_privilege`); any other failure, another 403 included, leaves it as it was. Mirrors RuleReview
 * `services/ruleSetApi.ts` `accessAfterFailure` (uac-r2 re-check round 3, F1; coordinator decision 2026-12-14 for task 196).
 */
export const accessAfterWriteFailure = (prev: PageAccess, f: ApiFailure): PageAccess => (isBillingAdminRefusal(f) ? 'readOnly' : prev);

export const BILLING_ADMIN_ONLY_TITLE = 'Billing administrators only';
export const BILLING_ADMIN_ONLY_TEXT = 'Changes to Procedures are for billing administrators. The server refused this change, so the change buttons are hidden.';

/** uac-r2 condition 5: the one state shown for a Procedure that is not there and one the caller may not read. */
export const NOT_AVAILABLE_TITLE = 'This Procedure is not available';
export const NOT_AVAILABLE_TEXT = 'It may not exist, or you may not have access to it. Go back to the list to choose another.';

// ─────────────────────────────────────────────────────────────────────────────
// Write failures
// ─────────────────────────────────────────────────────────────────────────────

export type WriteKind =
  | 'create'
  | 'update'
  | 'createVersion'
  | 'changeDates'
  | 'uploadFile'
  | 'draft'
  | 'publish'
  | 'retireVersion'
  | 'retirePreview'
  | 'retire'
  | 'importRates'
  | 'publishRates'
  | 'deleteRates';

/**
 * Writes whose failure can leave the outcome unknown ("may or may not have completed", a lost response): the page reloads and shows the
 * state; it never offers a blind Retry (ontology-r1 point 4). `create` is one: `POST /procedures` is not idempotent, so a lost response may
 * have created the Procedure, and sending it again could create a second (review of task 196, finding 2). `importRates` is the same (a
 * second send could create a second Draft); publishing and deleting a rate card cannot be taken back, so they reload too (#4465).
 */
export const UNKNOWN_OUTCOME_KINDS: ReadonlySet<WriteKind> = new Set<WriteKind>([
  'create', 'publish', 'retireVersion', 'retire', 'importRates', 'publishRates', 'deleteRates',
]);

/** Server refusals answered 5xx that say nothing was written: shown as returned, not as an unknown outcome. */
const NOTHING_WRITTEN_CODES: ReadonlySet<string> = new Set<string>([
  CODE_DRAFTING_STATE_UNKNOWN, CODE_RATE_IMPORT_FAILED, CODE_FILE_STORE_NOT_CONFIGURED, ...CODES_RATES_UNKNOWN,
]);

export interface FailureDecision {
  /** Reload the Procedure from `GET /procedures/{id}` (then say what changed). */
  reload: boolean;
  /** Turn the page read-only (the billing-admin 403 only). */
  readOnly: boolean;
  /** The eBilling flag is off (503 `ebilling.disabled`): the page shows its banner. */
  disabled: boolean;
  /** Per-field errors to show inline in the open dialog (400). */
  fieldErrors: FieldError[];
  /** Keep the dialog open (the admin can correct and resend). */
  keepDialog: boolean;
  notice: Notice;
}

const ACTION_TITLE: Record<WriteKind, string> = {
  create: 'The Procedure was not created',
  update: 'The Procedure was not changed',
  createVersion: 'The version was not added',
  changeDates: 'The dates were not changed',
  uploadFile: 'The document was not stored',
  draft: 'Drafting did not start',
  publish: 'The version was not published',
  retireVersion: 'The version was not retired',
  retirePreview: 'The retire confirmation could not be loaded',
  retire: 'The Procedure was not retired',
  importRates: 'The rates were not imported',
  publishRates: 'The rates were not published',
  deleteRates: 'The draft was not deleted',
};

/** Said by an unknown-outcome notice (publish, retire) once the Procedure has been read again. */
export const PROCEDURE_RELOADED_LINE = 'The Procedure was reloaded: check the state below before doing anything again.';
/** Replaces {@link PROCEDURE_RELOADED_LINE} when the read after the write failed: what is shown is from before the write. */
export const PROCEDURE_NOT_RELOADED_LINE = 'The Procedure could not be reloaded, so what is shown may be out of date. Reload it and check its state before doing anything again.';
export const RELOAD_LABEL = 'Reload';

/**
 * What Retry does in a form dialog: it submits what the form holds now. The page's own retry holds the values of the failed attempt, so after
 * an edit or a new file it would send the old ones. A notice that offers Reload keeps the page's action. The
 * dialogs pass no `onRetry` while a write runs, so a second click cannot send it twice.
 */
export const dialogRetryAction = (notice: Notice, onRetry: (() => void) | undefined, submit: () => void): (() => void) | undefined =>
  onRetry && notice.retryLabel !== RELOAD_LABEL ? submit : onRetry;

/**
 * The notice of a failed write, once the reload it asked for has been tried. When that reload failed, the notice must not claim the
 * Procedure was reloaded: the sentence is replaced and the action offered is Reload, not a resend of the write.
 */
export function afterReload(notice: Notice, reloaded: boolean): Notice {
  if (reloaded || !notice.lines.some(l => l.endsWith(PROCEDURE_RELOADED_LINE))) return notice;
  return {
    ...notice,
    lines: notice.lines.map(l => (l.endsWith(PROCEDURE_RELOADED_LINE) ? l.slice(0, -PROCEDURE_RELOADED_LINE.length) + PROCEDURE_NOT_RELOADED_LINE : l)),
    retry: true,
    retryLabel: RELOAD_LABEL,
  };
}

/**
 * The page when a reload fails while a Procedure is shown: the data on screen is from before and may be stale, so no write button
 * works ({@link accessWhileStale}) and this notice, with Reload, says so. `stale` is true while the last reload failed.
 */
export function failedReloadNotice(failure: ApiFailure): Notice {
  return {
    intent: 'error',
    title: 'The Procedure could not be reloaded',
    lines: ['What is shown may be out of date, so the change buttons are off until it loads again.'],
    failure,
    retry: true,
    retryLabel: RELOAD_LABEL,
  };
}

/** The access the write buttons use: `readOnly` (every write button off) while the shown Procedure is stale. */
export const accessWhileStale = (access: PageAccess, stale: boolean): PageAccess => (stale ? 'readOnly' : access);

const UNKNOWN_TITLE: Partial<Record<WriteKind, string>> = {
  create: 'Whether the Procedure was created is not known',
  publish: 'The publish result is not known',
  retireVersion: 'The retire result is not known',
  retire: 'The retire result is not known',
  importRates: 'Whether the rates were imported is not known',
  publishRates: 'The publish result is not known',
  deleteRates: 'The delete result is not known',
};

/** What the page knows about the attempted write, so a refusal can name what it was about. */
export interface WriteFailureContext {
  /** Update: the scope fields the admin changed (`Applies to`, `Firm`), named by a 409 `procedure.scope_locked`. */
  scopeFieldsChanged?: string[];
}

/** What a failed write does. `kind` is the action; `failure` its {@link ApiFailure}. */
export function afterWriteFailure(kind: WriteKind, failure: ApiFailure, context: WriteFailureContext = {}): FailureDecision {
  const base: FailureDecision = {
    reload: false,
    readOnly: false,
    disabled: false,
    fieldErrors: [],
    keepDialog: false,
    notice: { intent: 'error', title: ACTION_TITLE[kind], lines: [], failure },
  };

  if (isEbillingDisabled(failure)) {
    return { ...base, disabled: true };
  }

  if (isBillingAdminRefusal(failure)) {
    return {
      ...base,
      readOnly: true,
      notice: { intent: 'warning', title: BILLING_ADMIN_ONLY_TITLE, lines: [BILLING_ADMIN_ONLY_TEXT], failure },
    };
  }

  if (failure.status === 403) {
    // Any other 403 (`insufficient_rights`, `system_failure`) refuses this one call, before anything is written: the server's message,
    // Retry, and the page as it was (RuleReview's rule).
    // No Retry on create: the coordinator kept Retry off the create dialog (review of task 196, finding 3).
    return { ...base, keepDialog: true, notice: { ...base.notice, retry: kind !== 'create' && !failure.signInFailed } };
  }

  const unknownOutcome = UNKNOWN_OUTCOME_KINDS.has(kind) && (failure.status === 0 || failure.status >= 500);
  if (unknownOutcome) {
    // A refusal the server named before writing (ISS-074 fail-closed) is shown as returned; anything else may or may not have happened.
    const named = failure.errorCode !== null && NOTHING_WRITTEN_CODES.has(failure.errorCode);
    return {
      ...base,
      reload: true,
      notice: {
        intent: 'warning',
        title: named ? ACTION_TITLE[kind] : UNKNOWN_TITLE[kind],
        lines: named ? [] : [
          kind === 'create'
            ? `${describeFailure(failure)} The list was refreshed: check it for the Procedure before creating it again.`
            : `${describeFailure(failure)} ${PROCEDURE_RELOADED_LINE}`,
        ],
        failure,
      },
    };
  }

  if (failure.status === 0) {
    // No response: nothing is known to have changed, and the write is safe to send again.
    return { ...base, keepDialog: true, notice: { ...base.notice, retry: !failure.signInFailed } };
  }

  if (failure.status === 400) {
    const publishInvalid = failure.errorCode === CODE_PUBLISH_INVALID;
    return {
      ...base,
      keepDialog: true,
      fieldErrors: failure.errors,
      notice: { ...base.notice, openRules: publishInvalid && hasProposedRules(failure.errors) },
    };
  }

  if (failure.status === 409) {
    const lines: string[] = [];
    if (failure.errorCode === CODE_SCOPE_LOCKED) {
      const fields = context.scopeFieldsChanged?.length ? context.scopeFieldsChanged.join(' and ') : 'Applies to and Firm';
      lines.push(`${fields} cannot change: they are locked once a version of this Procedure has been in force.`);
    }
    if (failure.errorCode === CODE_RULESET_MISSING) {
      lines.push('This Procedure has no rule set, so its rules cannot be drafted or published. Contact support.');
    }
    if (failure.errorCode === CODE_DRAFTING_IN_PROGRESS && kind === 'publish') {
      lines.push('Rules are still being drafted for this version; publish when drafting has finished.');
    }
    return {
      ...base,
      reload: true,
      notice: { ...base.notice, lines, openRules: failure.errorCode === CODE_ALREADY_DRAFTED },
    };
  }

  if (failure.status === 422) {
    const lines: string[] = [];
    if (failure.errorCode === CODE_SOURCE_MISSING) lines.push('Upload the document first: drafting reads the version\'s one document.');
    if (failure.errorCode === CODE_TOO_MANY_RULES) lines.push('The version has more rules than the server can handle in one pass. Nothing was changed.');
    return { ...base, notice: { ...base.notice, lines } };
  }

  if (failure.status === 404) {
    // The Procedure or version is gone, or no longer readable: reload shows what the server returns now (uac-r2 condition 6: no text
    // saying which).
    return { ...base, reload: true };
  }

  // 413 and the rest: the server's message as returned. A 5xx of an action whose outcome is not in doubt reloads too (a read is safe).
  return { ...base, reload: failure.status >= 500, keepDialog: failure.status === 413 };
}

/** ontology-r1 point 4: a 400 `procedure.publish_invalid` error on a rule that is still Proposed (the server's `state` field). */
export function hasProposedRules(errors: readonly FieldError[]): boolean {
  return errors.some(e => e.field === 'state' && e.policyId !== null);
}

export interface RuleErrorGroup {
  /** The rule's name, or null for errors about the version itself (its dates, its document). */
  rule: string | null;
  /** True when the rule is still Proposed (offer "Open rules"). */
  proposed: boolean;
  messages: string[];
}

/** ontology-r1 point 4: the publish errors grouped by rule; the version's own errors (dates, file) first, under no rule. */
export function groupPublishErrors(errors: readonly FieldError[]): RuleErrorGroup[] {
  const groups = new Map<string, RuleErrorGroup>();
  for (const e of errors) {
    const key = e.policyId ?? '';
    const group = groups.get(key) ?? { rule: e.policyId ? (e.rule ?? 'A rule') : null, proposed: false, messages: [] };
    group.messages.push(e.message || e.field);
    if (e.field === 'state' && e.policyId) group.proposed = true;
    groups.set(key, group);
  }
  return [...groups.entries()].sort(([a], [b]) => (a === '' ? -1 : b === '' ? 1 : 0)).map(([, g]) => g);
}

/** The fields whose message a change of `key` ends: its own, and the firm's when the server's firm rule reads it (type, appliesTo). */
export const fieldsAnsweredBy = (key: string): string[] => (key === 'type' || key === 'appliesTo' ? [key, 'firmId'] : [key]);

/** Answers to the fields `edited` since the server's answer no longer stand: they are left out until the next answer. */
export function standingErrors(errors: FieldError[], edited: readonly string[]): FieldError[] {
  const changed = new Set(edited.map(f => f.toLowerCase()));
  return errors.filter(e => !changed.has(e.field.toLowerCase()));
}

/** The inline message for one form field from a 400 (`errors[].field`, camelCase as the server names it). */
export function fieldMessage(errors: readonly FieldError[], field: string): string | undefined {
  const hit = errors.filter(e => e.field.toLowerCase() === field.toLowerCase()).map(e => e.message);
  return hit.length ? hit.join(' ') : undefined;
}

// ─────────────────────────────────────────────────────────────────────────────
// What changed (409 reload)
// ─────────────────────────────────────────────────────────────────────────────

/** The in-force versions (Active, Superseded) other than `versionId` whose window overlaps `dates` ([from, to), half-open). */
export function overlappingVersions(view: ProcedureView, versionId: string | null, dates: VersionDates): ProcedureVersionView[] {
  const from = dates.effectiveFrom;
  if (!from) return [];
  const to = dates.effectiveTo;
  return view.versions.filter(v => {
    if (v.id === versionId || !(v.status === 'Active' || v.status === 'Superseded') || !v.effectiveFrom) return false;
    const otherTo = v.effectiveTo;
    return (to === null || v.effectiveFrom < to) && (otherTo === null || from < otherTo);
  });
}

/** A sentence naming the overlapping versions, for the 409 `procedure.version_overlap` notice after the reload. */
export function overlapLine(view: ProcedureView, versionId: string | null, dates: VersionDates): string | null {
  const hits = overlappingVersions(view, versionId, dates);
  if (hits.length === 0) return null;
  return `The dates overlap ${hits.map(v => `version ${v.versionNumber} (${windowText(v)})`).join(' and ')}.`;
}

/** What differs in the Procedure between before and after a reload, as sentences (the 409 "say what changed"). */
export function describeChanges(before: ProcedureView | null, after: ProcedureView): string[] {
  if (!before) return [];
  const lines: string[] = [];
  const field = (label: string, a: unknown, b: unknown) => {
    if ((a ?? null) !== (b ?? null)) lines.push(`${label} is now ${b === null || b === undefined || b === '' ? '(empty)' : String(b)}.`);
  };
  field('Name', before.name, after.name);
  field('Status', before.status, after.status);
  field('Type', before.type, after.type);
  field('Applies to', before.appliesTo, after.appliesTo);
  if ((before.firmId ?? null) !== (after.firmId ?? null)) lines.push('The firm changed.');

  for (const v of after.versions) {
    const old = before.versions.find(o => o.id === v.id);
    if (!old) {
      lines.push(`Version ${v.versionNumber} was added (${v.status}).`);
      continue;
    }
    if (old.status !== v.status) lines.push(`Version ${v.versionNumber} is now ${v.status}.`);
    if (old.effectiveFrom !== v.effectiveFrom || old.effectiveTo !== v.effectiveTo) lines.push(`Version ${v.versionNumber} now runs ${windowText(v)}.`);
    if ((old.fileId ?? null) !== (v.fileId ?? null)) lines.push(`Version ${v.versionNumber} has a new document.`);
  }
  return lines;
}

/** A version's window in words: "from 2026-01-01 to 2026-06-30", "from 2026-01-01", "no dates yet". */
export function windowText(v: Pick<ProcedureVersionView, 'effectiveFrom' | 'effectiveTo'>): string {
  if (!v.effectiveFrom && !v.effectiveTo) return 'no dates yet';
  if (!v.effectiveFrom) return `until ${v.effectiveTo}`;
  return v.effectiveTo ? `from ${v.effectiveFrom} to ${v.effectiveTo}` : `from ${v.effectiveFrom}`;
}

// ─────────────────────────────────────────────────────────────────────────────
// Write controls
// ─────────────────────────────────────────────────────────────────────────────

export interface ProcedureControls {
  edit: boolean;
  addVersion: boolean;
  retire: boolean;
}

export interface VersionControls {
  changeDates: boolean;
  upload: boolean;
  startDrafting: boolean;
  /** Shown (true) and enabled (`publishEnabled`) are separate: while drafting is pending Publish shows, disabled. */
  publish: boolean;
  publishEnabled: boolean;
  retire: boolean;
}

export type WriteButton =
  | 'edit' | 'addVersion' | 'retire' | 'changeDates' | 'upload' | 'startDrafting' | 'publish' | 'retireVersion'
  // `manageRates` is one flag for two buttons: Publish rates and Delete draft.
  | 'importRates' | 'manageRates';

/** Where a button's flag is read: the Procedure's `permissions`, or the version's own field. */
export type FlagSource =
  | { level: 'procedure'; flag: keyof ProcedurePermissions }
  | { level: 'version'; flag: VersionPermissionFlag };

/**
 * Each write button's permission flag, and the level the server sets it on. To move a flag between the Procedure and the version, change
 * its field in `procedureApi.ts` (`ProcedurePermissions` / `ProcedureVersionView` + `VersionPermissionFlag`) and its line here.
 */
export const BUTTON_FLAGS: Readonly<Record<WriteButton, FlagSource>> = {
  edit: { level: 'procedure', flag: 'canEdit' },
  addVersion: { level: 'procedure', flag: 'canAddVersion' },
  retire: { level: 'procedure', flag: 'canRetire' },
  changeDates: { level: 'procedure', flag: 'canChangeVersion' },
  upload: { level: 'version', flag: 'canUploadFile' },
  startDrafting: { level: 'version', flag: 'canDraft' },
  publish: { level: 'procedure', flag: 'canPublish' },
  retireVersion: { level: 'procedure', flag: 'canRetireVersion' },
  importRates: { level: 'procedure', flag: 'canImportRateCards' },
  manageRates: { level: 'procedure', flag: 'canManageRateCards' },
};

/**
 * One write button's permission: true only when the Procedure's own read succeeded, no billing-admin 403 has been seen, and the server's
 * flag (at the level {@link BUTTON_FLAGS} names) is exactly true; missing, null or false hides the button. UX only: the route decides.
 */
export function permitted(
  access: PageAccess,
  view: ProcedureView | null,
  version: ProcedureVersionView | null,
  button: WriteButton
): boolean {
  if (access === 'readOnly' || view === null) return false;
  const source = BUTTON_FLAGS[button];
  if (source.level === 'procedure') return view.permissions?.[source.flag] === true;
  return version !== null && version[source.flag] === true;
}

export function procedureControls(access: PageAccess, view: ProcedureView | null): ProcedureControls {
  const active = view !== null && view.status !== 'Retired';
  return {
    edit: active && permitted(access, view, null, 'edit'),
    addVersion: active && permitted(access, view, null, 'addVersion') && !view.versions.some(v => v.status === 'Draft'),
    retire: active && permitted(access, view, null, 'retire'),
  };
}

/**
 * The drafting state of one version, as the page knows it (`drafting.ts` `resolveDraftingState`): `pending` while a run is queued or
 * running; `drafted` once the marker is set; `didNotFinish` when the server says no run is pending, the marker is not set and this page
 * started one (it may have failed); `notFinished` when the bounded poll ran out without an answer.
 */
export type DraftingState = 'none' | 'pending' | 'drafted' | 'notFinished' | 'didNotFinish';

export function versionControls(
  access: PageAccess,
  view: ProcedureView | null,
  version: ProcedureVersionView,
  drafting: DraftingState
): VersionControls {
  // Each button needs its own flag (permitted) and the version's state; the state rules are unchanged.
  const may = (button: WriteButton) => permitted(access, view, version, button);
  const procedureActive = view !== null && view.status !== 'Retired';
  const draft = version.status === 'Draft';
  const pending = drafting === 'pending';
  const publish = may('publish') && procedureActive && draft;
  return {
    changeDates: may('changeDates') && procedureActive && (draft || version.status === 'Active'),
    upload: may('upload') && procedureActive && draft && !pending,
    startDrafting: may('startDrafting') && procedureActive && draft && !pending && drafting !== 'drafted' && !!version.fileId,
    publish,
    publishEnabled: publish && !pending,
    retire: may('retireVersion') && version.status !== 'Retired',
  };
}

// ─────────────────────────────────────────────────────────────────────────────
// Rates (a Rate card Procedure, #4465)
// ─────────────────────────────────────────────────────────────────────────────

/**
 * Import rates: a Draft version of an Active Procedure, with the import flag and the version's own `canUploadFile` (the import stores the
 * workbook as the version's document). Not while its rules are being drafted, as Upload document.
 */
export function canImportRates(
  access: PageAccess,
  view: ProcedureView | null,
  version: ProcedureVersionView,
  drafting: DraftingState
): boolean {
  return (
    permitted(access, view, version, 'importRates') &&
    version.canUploadFile === true &&
    drafting !== 'pending' &&
    view?.status !== 'Retired' &&
    version.status === 'Draft'
  );
}

export interface RateCardControls {
  publish: boolean;
  remove: boolean;
}

/**
 * The buttons of one rate card. Only a Draft card has any. Publish: on a Draft, Active or Superseded version of an Active Procedure. Delete:
 * on any version, a retired Procedure included (the server allows it).
 */
export function rateCardControls(
  access: PageAccess,
  view: ProcedureView | null,
  version: ProcedureVersionView,
  card: RateCardView
): RateCardControls {
  const manage = permitted(access, view, version, 'manageRates') && card.status === 'Draft';
  return {
    publish: manage && view?.status !== 'Retired' && ['Draft', 'Active', 'Superseded'].includes(version.status),
    remove: manage,
  };
}

/** A rate card's name on screen. */
export const rateCardName = (card: Pick<RateCardView, 'name'>): string => card.name?.trim() || 'Unnamed';

export const RATES_PARTLY_HIDDEN = "Some rates aren't shown because you don't have permission to see them.";
export const NO_RATES_YET = 'No rates yet.';
export const NO_VISIBLE_RATES = 'No rates that you can see.';
export const RATES_NOT_READ = 'The rates could not be read. Reload to try again.';
export const PUBLISH_RATES_HIDDEN = "You can't see all of this version's rates. The server checks them when you publish.";

/**
 * What the rates panel says instead of its per-version list, or null when it shows the list: a version came with no `rateCards` (they could
 * not be read; never "No rates yet" for that).
 */
export function ratesUnavailableText(view: ProcedureView): string | null {
  return view.versions.every(v => Array.isArray(v.rateCards)) ? null : RATES_NOT_READ;
}

/** What a version with no listed card says: with cards left out, only that none can be seen. */
export const emptyRatesText = (view: Pick<ProcedureView, 'rateCardsHidden'>): string =>
  view.rateCardsHidden === true ? NO_VISIBLE_RATES : NO_RATES_YET;

export interface PublishRatesCheck {
  /** Some cards are left out because the caller may not read them: the dialog says the server checks them, and Publish is never off. */
  hidden: boolean;
  /** The version's Draft cards the caller can see: publishing the version leaves them out of billing. */
  draftNames: string[];
  /** The version has no Published card (and none is hidden), so it cannot be published yet. */
  ratesMissing: boolean;
  /** The version's document. Every import replaces it, so it may hold rates that were not published; it is fixed once the version is published (#4602). */
  document: string | null;
}

export const NO_RATES_CHECK: PublishRatesCheck = { hidden: false, draftNames: [], ratesMissing: false, document: null };

/**
 * What the Publish dialog says about a version's rates. Nothing for a Procedure that is not a Rate card. The visible Draft cards are named.
 * With cards left out (`rateCardsHidden`) a Published one may be among them, so Publish is never off; nor when the cards could not be read
 * (`rateCards` null). The route decides.
 */
export function publishRatesCheck(view: Pick<ProcedureView, 'type' | 'rateCardsHidden'>, version: ProcedureVersionView): PublishRatesCheck {
  if (view.type !== 'RateCard') return NO_RATES_CHECK;
  const hidden = view.rateCardsHidden === true;
  const document = version.fileId ? (version.fileName ?? 'the attached document') : null;
  const cards = version.rateCards;
  if (!Array.isArray(cards)) return { ...NO_RATES_CHECK, hidden, document };
  return {
    hidden,
    draftNames: cards.filter(c => c.status === 'Draft').map(rateCardName),
    ratesMissing: !hidden && !cards.some(c => c.status === 'Published'),
    document,
  };
}

export const PUBLISH_RATES_FIRST = "Publish this version's rates first.";
/** Billing reads the published rates, not the document; people read the document. */
export const checkDocumentLine = (document: string): string =>
  `This version's document is ${document}. Check that it holds the published rates: it can't be replaced after you publish.`;
export const draftLeftOutLine = (name: string): string => `Draft rates '${name}' won't be used for billing.`;

export const publishRatesMessage = (card: Pick<RateCardView, 'name'>): string =>
  `Publish '${rateCardName(card)}'? Billing will use these rates once the version is in force. Published rates can't be changed or deleted.`;

export const deleteRatesMessage = (card: Pick<RateCardView, 'name'>): string =>
  `Delete the draft '${rateCardName(card)}'? Its rates are removed and can't be restored. Published rates are not affected.`;

export const RATE_NAME_MAX = 200;

/** The name offered for an import: the file's name without its extension. */
export const defaultRateName = (fileName: string): string =>
  fileName.replace(/\.[^.]*$/, '').trim().slice(0, RATE_NAME_MAX);

/** Why the name cannot be sent, or undefined. */
export function rateNameProblem(name: string): string | undefined {
  const length = name.trim().length;
  if (length === 0) return 'Enter a name.';
  return length > RATE_NAME_MAX ? `Use at most ${RATE_NAME_MAX} characters.` : undefined;
}

/** One refused row as a line: "Rates, row 12, Effective From: ...". */
export function rowErrorText(e: RateRowError): string {
  const where = [e.sheet, e.row === null ? null : `row ${e.row}`, e.column].filter(Boolean).join(', ');
  return where ? `${where}: ${e.message}` : e.message;
}

// ─────────────────────────────────────────────────────────────────────────────
// Results
// ─────────────────────────────────────────────────────────────────────────────

const plural = (n: number, one: string, many: string) => `${n} ${n === 1 ? one : many}`;

/** "Version 2 added. 5 rules copied from version 1." (`ProcedureVersionCreated`; the source version by number, from the reloaded view). */
export function versionCreatedNotice(created: { version: ProcedureVersionView; copiedFromVersionId: string | null; rulesCopied: number }, reloaded: ProcedureView | null): Notice {
  const lines = [`Version ${created.version.versionNumber} was added as a Draft.`];
  const from = created.copiedFromVersionId ? reloaded?.versions.find(v => v.id === created.copiedFromVersionId) : undefined;
  if (created.copiedFromVersionId) {
    lines.push(`${plural(created.rulesCopied, 'rule', 'rules')} copied from ${from ? `version ${from.versionNumber}` : 'the version before it'}.`);
  }
  return { intent: 'success', title: 'Version added', lines };
}

/**
 * The publish result (ontology-r1 points 2, 3): counts, not ids. `reloaded` is the Procedure as read after the publish, so the superseded
 * version is named by its number with its new end date; when the reload failed it is not named. A Rate card version without rules is not
 * "nothing": it is published only with rates, and billing uses them (#4590).
 */
export function publishResultNotice(published: ProcedureVersionPublished, reloaded: ProcedureView | null, type?: string): Notice {
  const v = published.version;
  const total = published.rules.length;
  const replacing = published.rules.filter(r => r.supersededVersionId !== null).length;
  const from = v.effectiveFrom ? ` from ${v.effectiveFrom}` : '';
  const lines: string[] = [];

  if (total === 0 && type === 'RateCard') {
    lines.push(`Version ${v.versionNumber} is in force${from} with its published rates.`);
  } else if (total === 0) {
    lines.push(`Version ${v.versionNumber} is in force${from} with no rules, so nothing is checked against it.`);
  } else {
    lines.push(`Version ${v.versionNumber} is in force${from}: ${plural(total, 'rule', 'rules')} in force, ${replacing} replacing an earlier version.`);
  }

  if (published.supersededVersionId) {
    const old = reloaded?.versions.find(x => x.id === published.supersededVersionId);
    lines.push(old
      ? `Version ${old.versionNumber} is now ${old.status}${old.effectiveTo ? ` and ends on ${old.effectiveTo}` : ''}.`
      : 'The version it replaces is now Superseded.');
  }

  if (published.rulesRejected > 0) {
    lines.push(`${plural(published.rulesRejected, 'rule you rejected in review was', 'rules you rejected in review were')} not put in force.`);
  }

  lines.push('Existing invoices were not re-checked.');
  return { intent: 'success', title: 'Version published', lines, openRules: total > 0 };
}

export function ratesImportedNotice(imported: { rateCount: number }): Notice {
  return {
    intent: 'success',
    title: 'Rates imported',
    lines: [`Imported ${plural(imported.rateCount, 'rate', 'rates')} as a draft. Publish the rates to use them for billing.`],
  };
}

/** The publish confirmation's fixed sentence (ontology-r1 point 5; the publish code: "No invoice is re-checked (model 8.2)"). */
export const PUBLISH_NOT_RECHECKED = 'Existing invoices are not re-checked: the rules apply to invoices checked from now on.';

/**
 * The retire-version confirmation (owner choice C1), derived from the server code, not from the design note:
 *
 * - `ProcedureService.RetireVersionAsync` (ProcedureService.cs, the doc comment and body at lines 897-925): the version goes Retired and "is
 *   never selected again"; "its policies stay enabled (other versions use them), nothing is re-checked and no Signal is closed"; retiring a
 *   Retired version is a no-op. The route summary (ProcedureEndpoints.cs line 206) says the same: "its rules stay enabled; nothing is
 *   closed or re-checked".
 * - `ProcedureResolver.ByDate` / `Pinned` (Services/Signals/Billing/ProcedureResolver.cs lines 636-670): "A Retired version is never in
 *   force": an invoice dated inside its window gets no version of this Procedure (a gap), and a record pinned to it gets the gap
 *   `PinnedVersionRetired`.
 * - Nothing returns a version from Retired (publish takes only a Draft, a date change only a Draft or Active one).
 */
export function retireVersionMessage(v: ProcedureVersionView): string[] {
  const lines = [`Version ${v.versionNumber} will be retired and never selected again.`];
  const wasInForce = v.status === 'Active' || v.status === 'Superseded';
  if (wasInForce && v.effectiveFrom) {
    lines.push(`Invoices dated ${windowText(v)} will have no version of this Procedure in force, and a record pinned to this version gets none.`);
  } else {
    lines.push('It is not in force, so no invoice date moves off it.');
  }
  lines.push('Its rules stay enabled, because other versions may use them. No invoice is re-checked and no finding is closed.');
  lines.push('A retired version cannot be brought back.');
  return lines;
}
