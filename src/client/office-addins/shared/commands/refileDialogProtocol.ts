/**
 * The pane ↔ dialog message protocol of the Outlook Change / Clear filing dialog (spaarkeai-word-add-in-r1 task 157b).
 *
 * The dialog page is UI only: it has no sign-in of its own, so it asks the PANE (its opener, `refileDialog.ts`) to run
 * every record search and the filing PATCH, and the pane answers. Messages are JSON strings: the page sends with
 * `Office.context.ui.messageParent`, the pane answers with `dialog.messageChild` (DialogApi 1.2 — without it the pane
 * offers no Change at all; see `canChangeFilingInDialog`).
 *
 * Pure and React-free: imported by the pane's opener AND by the dialog page bundle, which must not pull in the pane's
 * auth or fetch modules. Type imports only from the pane.
 */

import type { EntitySearchResult, EntityType } from '@shared/taskpane/hooks/useEntitySearch';
import type { ResolvedRelatedRecord } from '@shared/taskpane/services/documentIdentityService';

/** The record types the dialog's picker can ever offer (as the save picker: `SAVE_TARGET_TYPES`). */
export const REFILE_TARGET_TYPES: readonly EntityType[] = ['Matter', 'Project'];

const TARGET_TYPE_BY_LOGICAL_NAME: Readonly<Record<string, EntityType>> = {
  sprk_matter: 'Matter',
  sprk_project: 'Project',
};

/**
 * The types the picker offers for an email filed to `current`: Matter AND Project (task 157 rule 5, owner 2026-12-15
 * "Server fills the type" — a cross-type Change sends the new id with no type and the server's update planner fills it).
 * Not filed, or filed to a type the picker cannot offer → none (the dialog then offers Clear only).
 */
export function refileTargetTypesFor(current: ResolvedRelatedRecord | null | undefined): readonly EntityType[] {
  const type = current ? TARGET_TYPE_BY_LOGICAL_NAME[current.entityType.trim().toLowerCase()] : undefined;
  return type && REFILE_TARGET_TYPES.includes(type) ? REFILE_TARGET_TYPES : [];
}

/**
 * Task 157 fix round 1 (K3): whether a Change to `record` is one the dialog may ask for — its type is among
 * {@link refileTargetTypesFor}(`current`). The pane refuses any other Change without a request, whatever the page sent.
 */
export function isRefileTargetAllowed(
  current: ResolvedRelatedRecord | null | undefined,
  record: Pick<EntitySearchResult, 'logicalName'>
): boolean {
  const type = TARGET_TYPE_BY_LOGICAL_NAME[record.logicalName.trim().toLowerCase()];
  return !!type && refileTargetTypesFor(current).includes(type);
}

/** Fix round 1 (K3): the pane's answer to a Change it refuses by type. */
export const REFILE_TARGET_NOT_ALLOWED_TEXT = "This email can't be moved to that kind of record here.";

// ── Words (pinned by the tests; owner and review copy) ─────────────────────────────────────────────────────────────

/** M3: a 409 refile_unfinished. */
export const REFILE_UNFINISHED_TEXT = 'The move did not finish; try again';
/** A 200 documentsLeftBehind: the change stands, some files stayed where they were. */
export const DOCUMENTS_LEFT_BEHIND_TEXT = 'Some of its saved files could not be moved.';
/** The Clear confirmation. */
export function clearConfirmText(recordName: string): string {
  return `Remove this email and its saved files from ${recordName}?`;
}
/** The one-line note the pane shows instead of Change when the host lacks DialogApi 1.2 (decision in 157-brief "Split"). */
export const CHANGE_NEEDS_NEWER_OUTLOOK_TEXT = 'Changing the filing needs a newer version of Outlook';
/**
 * Fix round 4: shown by the pane (not the dialog) when a Change / Clear ended `unfinished`. The dialog closes on that
 * outcome, so the pane says it after re-reading the filing.
 */
export const FILING_CHANGE_UNFINISHED_TEXT =
  "The filing change did not finish. The filing shown is the email's current filing; use Change to try again.";

/** A record's name for the user: its descriptive name, else its primary name, else its number. */
export function recordLabel(record: ResolvedRelatedRecord | null | undefined): string {
  return record?.displayName || record?.name || record?.number || 'this record';
}

// ── What the dialog is told when it opens ───────────────────────────────────────────────────────────────────────────

export interface RefileDialogInit {
  /** Where C is filed now (`null`: not filed — no Clear). */
  currentRecord: ResolvedRelatedRecord | null;
}

/** The pane's answer to a Change or Clear. */
export type RefileApplyResult =
  | { status: 'changed'; record: ResolvedRelatedRecord; documentsLeftBehind: number }
  | { status: 'cleared'; documentsLeftBehind: number }
  | { status: 'refused'; detail: string }
  | { status: 'unfinished' }
  | { status: 'error'; message: string };

// ── Dialog → pane (messageParent) ───────────────────────────────────────────────────────────────────────────────────

export type DialogToPaneMessage =
  /** The page is listening (its parent-message handler is registered). */
  | { type: 'ready' }
  /** Run a record search for the picker. */
  | { type: 'search'; requestId: number; query: string; entityType: EntityType }
  /** Move C to `record` (a picker row). */
  | { type: 'change'; requestId: number; record: EntitySearchResult }
  /** Clear C's filing. Sent only after the user confirmed in the dialog. */
  | { type: 'clear'; requestId: number }
  /** Cancel / Close: the user is done. */
  | { type: 'close' };

// ── Pane → dialog (messageChild) ────────────────────────────────────────────────────────────────────────────────────

export type PaneToDialogMessage =
  | ({ type: 'init' } & RefileDialogInit)
  | { type: 'search-result'; requestId: number; results: EntitySearchResult[] }
  | { type: 'search-error'; requestId: number; message: string }
  | { type: 'apply-result'; requestId: number; result: RefileApplyResult };

function parseObject(raw: unknown): Record<string, unknown> | null {
  if (typeof raw !== 'string') {
    return null;
  }
  try {
    const value: unknown = JSON.parse(raw);
    return value !== null && typeof value === 'object' ? (value as Record<string, unknown>) : null;
  } catch {
    return null;
  }
}

const isRequestId = (value: unknown): value is number => typeof value === 'number' && Number.isFinite(value);

function isSearchRow(value: unknown): value is EntitySearchResult {
  const row = value as Partial<EntitySearchResult> | null;
  return (
    !!row &&
    typeof row === 'object' &&
    typeof row.id === 'string' &&
    typeof row.logicalName === 'string' &&
    typeof row.name === 'string' &&
    typeof row.entityType === 'string'
  );
}

/** A message from the page, or `null` for anything this protocol does not define (ignored). */
export function parseDialogMessage(raw: unknown): DialogToPaneMessage | null {
  const data = parseObject(raw);
  switch (data?.type) {
    case 'ready':
    case 'close':
      return { type: data.type };
    case 'search':
      return isRequestId(data.requestId) &&
        typeof data.query === 'string' &&
        REFILE_TARGET_TYPES.includes(data.entityType as EntityType)
        ? { type: 'search', requestId: data.requestId, query: data.query, entityType: data.entityType as EntityType }
        : null;
    case 'change':
      return isRequestId(data.requestId) && isSearchRow(data.record)
        ? { type: 'change', requestId: data.requestId, record: data.record }
        : null;
    case 'clear':
      return isRequestId(data.requestId) ? { type: 'clear', requestId: data.requestId } : null;
    default:
      return null;
  }
}

/** A message from the pane, or `null` for anything this protocol does not define (ignored). */
export function parsePaneMessage(raw: unknown): PaneToDialogMessage | null {
  const data = parseObject(raw);
  switch (data?.type) {
    case 'init':
      return { type: 'init', currentRecord: (data.currentRecord as ResolvedRelatedRecord | null | undefined) ?? null };
    case 'search-result':
      return isRequestId(data.requestId) && Array.isArray(data.results)
        ? { type: 'search-result', requestId: data.requestId, results: data.results.filter(isSearchRow) }
        : null;
    case 'search-error':
      return isRequestId(data.requestId) && typeof data.message === 'string'
        ? { type: 'search-error', requestId: data.requestId, message: data.message }
        : null;
    case 'apply-result': {
      const result = data.result as RefileApplyResult | undefined;
      return isRequestId(data.requestId) && result && typeof result === 'object' && typeof result.status === 'string'
        ? { type: 'apply-result', requestId: data.requestId, result }
        : null;
    }
    default:
      return null;
  }
}
