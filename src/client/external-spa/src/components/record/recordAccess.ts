/**
 * recordAccess — what the caller may do on one record, from what the BFF answered for it
 * (spaarke-SPA-external-access-platform-r4 task 006, FR-06 / FR-07 / NFR-04).
 *
 * ONE PLACE FOR:
 *   (a) the right behind each of the record's create actions (Upload, New message, Add event; each in its own
 *       section's header since task 009): `createRightOf`, used by every list inside the record template, so they follow
 *       one rule; and the list-host rule of EventsCalendar and a project's DocumentLibrary, the same in and out of the
 *       template (`levelVerdictOf`, `listCreateRightOf`; D-9: the project page follows it too). Add event is also shown
 *       only when the list names at least one event type the caller may pick (`addEventRightOf`, `creatableEventTypes`,
 *       task 015);
 *   (a2) whether "Submit invoice" is offered (task 007, FR-10): `submitInvoiceRightOf`, from the record's `/me`
 *       `canSubmitInvoice` flag (#3576 / #3159) and the firm-records answers (read by `actions/SubmitInvoiceAction.tsx`);
 *       and whether "Invite user" and "Access you granted" are (`inviteActionLevelOf`, `inviteLevelOf`: the project's `/me`
 *       `canInvite` / `canListIssuedGrants`);
 *   (b) the header's "Your access" value: `yourAccessOf`, from `recordAccessFactsOf` (the caller's `/me` level for the
 *       record, nothing else);
 *   (c) the one short "why" line a read-only section shows: `readOnlyNoteOf`;
 *   and the texts of (b) and (c): `RECORD_ACCESS_TEXT` (the level labels: `ACCESS_LEVEL_LABELS`, the ONE label map of the
 *   SPA since task 011 / D-11).
 *
 * WHERE THE ANSWERS COME FROM (never a guess, ADR-003 fail closed):
 *   - each list's `canCreate` (and, for an event, its `creatableEventTypes`): the BFF's answer of the matching POST for this caller on
 *     this record (task 002 / 008: the documents, event and message lists of projects, matters and work assignments; the
 *     message thread of every record). It is the ONLY source for a matter, a work assignment, an invoice and a service
 *     request.
 *   - a project's `/me` level, for a caller WITHOUT `writeAccessPerRecord` (the ONE exception: a level decides writes
 *     only there): it must also allow a create. When the project's list also answered, both must allow (on the project
 *     page too, D-9). A matter's or work assignment's `/me` `records` level never decides a write.
 *   - the LABEL ("Your access", task 011): `/me` `projects` for a project, `/me` `records` for a matter or work assignment
 *     (task 008). Display only. A `writeAccessPerRecord` caller is the composed READ view (uac-r2 A2), which would
 *     contradict their working create actions, so the line is not shown for them at all and their actions keep following
 *     the lists' `canCreate` / `creatableEventTypes`. A record `/me` has no entry for (an invoice, a service request, a
 *     document, or a matter the BFF did not list) shows no level.
 * Unknown (the list still loading, failed, or silent; `/me` not read) is `null`: the action is hidden and nothing is said.
 *
 * The client decides only what is SHOWN. It never sends a level, and every action is still checked by the server
 * (ADR-028 A1); a 403 from an offered action shows the action's existing error and changes nothing.
 */
import type { InvoiceCoreRecordKind } from '@spaarke/ui-components/components/InvoiceSubmission';
import type { InvoiceFirmRecordsResponse } from '../../api/web-api-client';
import type { ExternalUserContextResponse, MeActionFlags } from '../../auth/bff-client';
import { canCreate as levelCanCreate, canInvite, mapAccessLevelString } from '../../hooks/useAccessLevel';
import { AccessLevel } from '../../types';
import type { RecordHostAction, RecordSectionId, RecordToolbarActionId } from './recordTemplate.types';

/** The create actions a record's lists offer to the template (task 004; in their sections' headers since task 009). */
export type RecordCreateActionId = Extract<RecordToolbarActionId, 'upload' | 'newMessage' | 'addEvent'>;

export const RECORD_CREATE_ACTIONS: readonly RecordCreateActionId[] = ['upload', 'newMessage', 'addEvent'];

/** May the caller create: `true`, `false`, or `null` = not known (yet). Only `true` offers the action. */
export type CreateRight = boolean | null;

// ---------------------------------------------------------------------------
// Texts (FR-07): the header labels and the read-only lines, in one map
// ---------------------------------------------------------------------------

/** The read-only line of a section, per what is read-only in it. */
interface ReadOnlyLines {
  documents: string;
  messages: string;
  /** Events: its event list is read-only. */
  events: string;
}

/**
 * The label of each access level, as Manage Access shows it ("View Only" / "Collaborate" / "Full Access"; owner
 * 2026-11-13). The ONE label map of the SPA (task 011, D-11 #2718): `ProjectPage`, `ContactsOrganizations`,
 * `OutsideCounselDashboard` and `InviteUserDialog` read it too.
 */
export const ACCESS_LEVEL_LABELS: Readonly<Record<AccessLevel, string>> = {
  [AccessLevel.ViewOnly]: 'View Only',
  [AccessLevel.Collaborate]: 'Collaborate',
  [AccessLevel.FullAccess]: 'Full Access',
};

export const RECORD_ACCESS_TEXT: {
  /** "Your access" for a record, from its `/me` level (the labels the rest of the SPA uses). */
  level: Readonly<Record<AccessLevel, string>>;
  /**
   * For a caller whose deciding `/me` level is KNOWN to be View Only (a project): the line names the level the action
   * needs. Only then is the level known to be the reason.
   */
  grantLines: ReadOnlyLines;
  /**
   * Every other read-only answer (a Collaborate / Full Access caller refused by a role ceiling, a record `/me` has no
   * level for - an invoice, a service request -, a workforce contact, a `writeAccessPerRecord` caller): the list said only
   * `false`, not why, so no grant level is named.
   */
  neutralLines: ReadOnlyLines;
} = {
  level: ACCESS_LEVEL_LABELS,
  grantLines: {
    documents: 'You can view these documents. Uploading needs Collaborate access.',
    messages: 'You can read this thread. Posting needs Collaborate access.',
    events: 'You can view these events. Adding one needs Collaborate access.',
  },
  neutralLines: {
    documents: 'You can view these documents, but not upload to this record.',
    messages: 'You can read this thread, but not post to it.',
    events: 'You can view these events, but not add one.',
  },
};

// ---------------------------------------------------------------------------
// (a) One create action's right
// ---------------------------------------------------------------------------

export interface CreateRightInput {
  /** The list has answered (it is not on its first read and the read did not fail). */
  loaded: boolean;
  /** The list's `canCreate`; `null` / `undefined` when it said nothing. */
  listCanCreate: boolean | null | undefined;
  /**
   * What the caller's `/me` level says. Set ONLY for a project caller WITHOUT `writeAccessPerRecord` (the one case where
   * a level decides a write); `undefined` for every other record and caller (the list alone decides; a matter's or work
   * assignment's level is display only).
   */
  levelAllows?: boolean;
}

/**
 * The right behind one create action inside the record template. Not loaded = unknown. With no level to go by, the list's
 * `canCreate` decides, and a missing one is unknown. With a level (a project, a level-decided caller), the level decides
 * where the list said nothing and both must allow where it did.
 */
export function createRightOf({ loaded, listCanCreate, levelAllows }: CreateRightInput): CreateRight {
  if (!loaded) return null;
  if (levelAllows === undefined) return typeof listCanCreate === 'boolean' ? listCanCreate : null;
  return levelAllows && listCanCreate !== false;
}

/**
 * What a list host's `/me` level says about a create: a level the host passed (a project) for a caller whose write
 * access is NOT per record, Collaborate / Full Access allowing; `undefined` otherwise (the list's `canCreate` decides).
 */
export function levelVerdictOf(
  accessLevel: AccessLevel | undefined,
  writeAccessPerRecord: boolean
): boolean | undefined {
  return accessLevel !== undefined && !writeAccessPerRecord ? levelCanCreate(accessLevel) : undefined;
}

/**
 * The create rule of a list that owns a create dialog (EventsCalendar, DocumentLibrary's Upload on a project),
 * in one place and the same in and out of the record template:
 *   - `right`: the shared rule (`createRightOf`), reported with the action offer;
 *   - `allowed`: whether the list offers its create at all: only a known `true`.
 * D-9 (#2716): the project page used to offer on the `/me` level alone (`levelAllows ?? …`), so a level-decided caller
 * whose list answered `canCreate: false` (a workforce role ceiling the level does not show) was offered a create the POST
 * refuses with 403. Now the level and the list must both allow there too, and nothing is offered before the list answers.
 */
export function listCreateRightOf(input: CreateRightInput): { right: CreateRight; allowed: boolean } {
  const right = createRightOf(input);
  return { right, allowed: right === true };
}

/**
 * The right behind "Add event" (tasks 012 / 015, FR-35): the caller's create right on the record (`eventRight`, the shared
 * `listCreateRightOf` rule) AND at least one event type they may pick. Every event is typed (owner Q-2) and the type options
 * are exactly the list's `creatableEventTypes`, so a caller with the create right but no creatable type could not complete the
 * form: that is a "no" (014 K3), and the section's read-only line says so. A list that sent no `creatableEventTypes` at all
 * (an older BFF) says nothing about types: unknown, never "any", so Add event stays hidden (hide, don't guess). This replaced
 * the Task choice's own right (`canCreateTask`), which is no longer read.
 */
export function addEventRightOf(
  eventRight: CreateRight,
  creatableEventTypes: readonly unknown[] | null | undefined
): CreateRight {
  if (eventRight !== true) return eventRight;
  if (!Array.isArray(creatableEventTypes)) return null;
  return creatableEventTypes.length > 0;
}

/** Strict `/me` label → level: anything else is not an answer (unlike `mapAccessLevelString`, which defaults to ViewOnly). */
function levelOf(label: string | null | undefined): AccessLevel | undefined {
  switch (label) {
    case 'ViewOnly':
      return AccessLevel.ViewOnly;
    case 'Collaborate':
      return AccessLevel.Collaborate;
    case 'FullAccess':
      return AccessLevel.FullAccess;
    default:
      return undefined;
  }
}

/**
 * The `/me` level that decides a create on this record for a level-decided caller: a project (the only records `/me`
 * carries a level for) unless the caller has `writeAccessPerRecord`. Fail-safe, as `useAccessLevel` and the R3 record
 * view: while `/me` is unknown (or failed) and when the project has no entry, it is View Only, so nothing is offered on
 * a project before `/me` has answered. `undefined` for every other record and every per-record caller (the list decides).
 */
export function decidingLevelOf(
  root: string | undefined,
  recordId: string,
  callerContext: ExternalUserContextResponse | null
): AccessLevel | undefined {
  if (root !== 'projects' || callerContext?.writeAccessPerRecord === true) return undefined;
  const entry = callerContext?.projects.find(p => p.projectId.toLowerCase() === recordId.toLowerCase());
  return mapAccessLevelString(entry?.accessLevel);
}

/** `/me` `records[].recordType` of each route root that has an entry there (task 008): matters and work assignments. */
const RECORD_TYPE_OF_ROOT: Readonly<Record<string, string>> = {
  matters: 'matter',
  workassignments: 'workassignment',
};

/**
 * The caller's `/me` level for this record as an ANSWER, for the header's "Your access" (task 011): a project's `/me`
 * `projects` entry, or a matter's / work assignment's `/me` `records` entry (task 008), with a recognised label.
 * `undefined` for every other record (an invoice, a service request, a document: `/me` has no level for them), while
 * `/me` is unknown, and when the record has no entry (nothing is guessed).
 *
 * DISPLAY ONLY (uac-r2 A2). A level decides a write only for a project caller without `writeAccessPerRecord`
 * (`decidingLevelOf`); a matter's or work assignment's `records` level never does. For a `writeAccessPerRecord` caller
 * the level is the composed READ view: `yourAccessOf` does not show it, `decidingLevelOf` answers `undefined`, and their
 * create actions keep following the lists' `canCreate` / `creatableEventTypes`.
 */
export function recordLevelOf(
  root: string | undefined,
  recordId: string,
  callerContext: ExternalUserContextResponse | null
): AccessLevel | undefined {
  return levelOf(meEntryOf(root, recordId, callerContext)?.accessLevel);
}

/** One `/me` entry: its display level and the BFF's action flags (`MeActionFlags`). */
type MeEntry = MeActionFlags & { accessLevel: string };

/**
 * The caller's `/me` entry for this record: its `projects` entry for a project, its `records` entry for a matter or a work
 * assignment (matched case-insensitively by id). `undefined` while `/me` is unknown, for every other root, and when the
 * record has no entry.
 */
function meEntryOf(
  root: string | undefined,
  recordId: string,
  callerContext: ExternalUserContextResponse | null
): MeEntry | undefined {
  if (!root || !callerContext) return undefined;
  const wanted = recordId.toLowerCase();
  if (root === 'projects') {
    // A malformed `/me` (no `projects` array) has no entry: hidden, never a crash.
    if (!Array.isArray(callerContext.projects)) return undefined;
    return callerContext.projects.find(p => p.projectId.toLowerCase() === wanted);
  }
  const recordType = Object.prototype.hasOwnProperty.call(RECORD_TYPE_OF_ROOT, root)
    ? RECORD_TYPE_OF_ROOT[root]
    : undefined;
  if (!recordType || !Array.isArray(callerContext.records)) return undefined;
  return callerContext.records.find(r => r.recordType === recordType && r.recordId.toLowerCase() === wanted);
}

/** What the template knows about the caller on this record, for "Your access" and the read-only lines. */
export interface RecordAccessFacts {
  /** `/me`, or null while it is unknown (not read, or its read failed). */
  callerContext: ExternalUserContextResponse | null;
  /** The caller's `/me` level for this record as an answer (`recordLevelOf`), to display; undefined when there is none. */
  level: AccessLevel | undefined;
  /**
   * The level that gates Upload and Add event is a fail-safe GUESS, not an answer: a level-decided project
   * caller whose `/me` has no (recognisable) entry for the project. `decidingLevelOf` then hides those actions as View
   * Only, but what the caller may do there is unknown, so nothing is said about it (FR-07: unknown shows nothing).
   */
  levelGuessed: boolean;
}

export function recordAccessFactsOf(
  root: string | undefined,
  recordId: string,
  callerContext: ExternalUserContextResponse | null
): RecordAccessFacts {
  const level = recordLevelOf(root, recordId, callerContext);
  const levelGuessed =
    callerContext !== null && level === undefined && decidingLevelOf(root, recordId, callerContext) !== undefined;
  return { callerContext, level, levelGuessed };
}

/**
 * The caller's `/me` level on this PROJECT when "Access you granted" (the caller's issued grants, `GET /contact-grants`) is
 * shown, else `undefined` (R4 D-53, #3469; #3576).
 *
 * The SERVER decides (#3576, FR-06/07: no offered action may answer 403): the project's `/me` entry must say
 * `canListIssuedGrants: true`, which the BFF computes with the list route's own decision — the Workforce-role ceiling
 * the route declares, then `ContactGrantorAuthorizationFilter` (a contact principal with Collaborate or Full Access). So a
 * workforce systemuser (403 `use_manage_access`) and a workforce contact whose role lacks the list's privileges get
 * `false`, and a workforce contact whose role holds them gets `true`, with no plane guess here. `false`, `null` and absent
 * (unknown, or a BFF that predates the flag) all hide it, silently.
 *
 * The FLAG alone decides whether it is shown (uac-r2 review of #3630): the `/me` display level is not consulted for that,
 * because it counts Create while the route's grant ceiling (`GrantCeilingFor`) needs only Read and Write, so a second rule
 * here could hide what the route admits. The returned level is only the invite dialog's ceiling (`inviteCeilingOf`). Only a
 * project (`root` `projects`) qualifies for now: `/me` flags matters and work assignments too, but the Contacts section is
 * the project's. A display rule only: the server re-checks every call.
 */
export function inviteLevelOf(
  root: string | undefined,
  recordId: string,
  callerContext: ExternalUserContextResponse | null
): AccessLevel | undefined {
  if (root !== 'projects') return undefined;
  if (meEntryOf(root, recordId, callerContext)?.canListIssuedGrants !== true) return undefined;
  return inviteCeilingOf(root, recordId, callerContext);
}

/**
 * The highest level the invite dialog offers once the flag said yes: the caller's `/me` level when it is Collaborate or
 * Full Access, else Collaborate. A `true` grant flag means the route's `GrantingLevel` is Collaborate or higher (it refuses
 * View Only), so Collaborate is always grantable then; a level the client cannot read never hides the action. The server
 * still checks every grant against the caller's own level.
 */
function inviteCeilingOf(
  root: string,
  recordId: string,
  callerContext: ExternalUserContextResponse | null
): AccessLevel {
  const level = recordLevelOf(root, recordId, callerContext);
  return level !== undefined && canInvite(level) ? level : AccessLevel.Collaborate;
}

/**
 * The level behind the "Invite user" ACTION (`POST /contact-grants`) on this PROJECT, else `undefined` (#3576). As
 * `inviteLevelOf`, but the entry must say `canInvite: true`: the BFF's answer of the grant route's own decision (its
 * Workforce-role ceiling, a contact principal, Collaborate or Full Access, AND an active organization — the route's 403
 * `no_organization`), so neither the caller's plane nor `/me` `firms` is consulted. A workforce contact whose role holds the
 * grant privileges is offered it; a CIAM partner the BFF did not flag is not. `false`, `null` and absent all hide it.
 */
export function inviteActionLevelOf(
  root: string | undefined,
  recordId: string,
  callerContext: ExternalUserContextResponse | null
): AccessLevel | undefined {
  if (root !== 'projects') return undefined;
  if (meEntryOf(root, recordId, callerContext)?.canInvite !== true) return undefined;
  return inviteCeilingOf(root, recordId, callerContext);
}

/**
 * Whether the issued-grants list offers Revoke on each row of this PROJECT (`POST /contact-grants/revoke`): the entry must
 * say `canRevokeIssuedGrants: true`, the BFF's answer of the revoke route's own decision (its Workforce-role ceiling, Write on
 * the grant row, then the revoker's record check, a contact principal with Collaborate or Full Access). A caller whose role
 * may list but not revoke sees the list without Revoke. `false`, `null` and absent all hide it. The list itself follows
 * `inviteLevelOf` (`canListIssuedGrants`). A display rule only: the server re-checks every revoke.
 */
export function mayRevokeIssuedGrants(
  root: string | undefined,
  recordId: string,
  callerContext: ExternalUserContextResponse | null
): boolean {
  if (root !== 'projects') return false;
  return meEntryOf(root, recordId, callerContext)?.canRevokeIssuedGrants === true;
}

/** The rights a project caller's `/me` level gates (the message thread is not one: it follows the thread alone). */
const LEVEL_GATED_RIGHTS: readonly RecordCreateActionId[] = ['upload', 'addEvent'];

// ---------------------------------------------------------------------------
// What the template knows: the rights the record's lists reported
// ---------------------------------------------------------------------------

export type RecordCreateRights = Readonly<Partial<Record<RecordCreateActionId, CreateRight>>>;

/**
 * The rights the record's lists reported with their action offers (only the create actions this record's config lists,
 * in its toolbar or a section's header; a list that has not reported yet is unknown).
 */
export function createRightsOf(
  actionIds: readonly RecordToolbarActionId[],
  offers: Partial<Record<RecordToolbarActionId, RecordHostAction>>
): RecordCreateRights {
  const rights: Partial<Record<RecordCreateActionId, CreateRight>> = {};
  for (const id of RECORD_CREATE_ACTIONS) {
    if (actionIds.includes(id)) rights[id] = offers[id]?.right ?? null;
  }
  return rights;
}

/** Whether a create action is shown: its list offers it AND reported the right as `true` (never a guess). */
export function isCreateActionOffered(offer: RecordHostAction | undefined): boolean {
  return offer?.visible === true && offer.right === true;
}

export function isRecordCreateAction(id: RecordToolbarActionId): id is RecordCreateActionId {
  return (RECORD_CREATE_ACTIONS as readonly string[]).includes(id);
}

// ---------------------------------------------------------------------------
// (a2) "Submit invoice" (R4 task 007, FR-10)
// ---------------------------------------------------------------------------

/** The invoice-submission kind of each record entity that offers "Submit invoice"; every other entity has none. */
const INVOICE_KIND_OF_ENTITY: Readonly<Record<string, InvoiceCoreRecordKind>> = {
  sprk_matter: 'matter',
  sprk_project: 'project',
  sprk_workassignment: 'workassignment',
};

/** The record entity of each invoice-submission kind: the inverse of the map above (ebilling-r1 iss052, the result screen's links). */
export const ENTITY_OF_INVOICE_KIND = Object.freeze(
  Object.fromEntries(Object.entries(INVOICE_KIND_OF_ENTITY).map(([entity, kind]) => [kind, entity]))
) as Readonly<Record<InvoiceCoreRecordKind, string>>;

export function invoiceKindOfEntity(entity: string): InvoiceCoreRecordKind | undefined {
  return Object.prototype.hasOwnProperty.call(INVOICE_KIND_OF_ENTITY, entity)
    ? INVOICE_KIND_OF_ENTITY[entity]
    : undefined;
}

/**
 * One firm's firm-records answer as the rule reads it: `'failed'` for a read that failed, `undefined` while it has not
 * answered. The answer's own `partial` / `truncated` flags are not used: a record LISTED is linked, whatever else is
 * flagged, and one that is NOT listed is not shown even when the answer says it may be incomplete (hide, don't guess:
 * the action is never offered on `firms` alone, task 007 escalation 2).
 */
export type FirmRecordsRead = InvoiceFirmRecordsResponse | 'failed' | undefined;

/**
 * The ids of the caller's firms from `/me`: `[]` when `firms` is absent, null or empty. Read by the record view's "Submit
 * invoice" (`submitInvoiceRightOf`: each firm's firm-records read), by `actions/SubmitInvoiceAction.tsx` (the firm-records
 * reads of its record check) and by the outcome section. The Invoices grid command does not use the ids, only whether any
 * firm is listed (`callerMaySubmitInvoices`).
 */
export function callerFirmIdsOf(callerContext: ExternalUserContextResponse | null): readonly string[] {
  const firms = callerContext?.firms;
  return Array.isArray(firms) ? firms.map(f => f.firmId) : [];
}

/**
 * Whether "Submit invoice" may be offered at all (the Invoices grid command): at least one `/me` entry, a project or a
 * `records` matter / work assignment, says `canSubmitInvoice: true` (#3576 / #3159). The BFF computes that flag with the
 * submit route's own decision: the Workforce-role ceiling the route declares, then the caller-and-record part of
 * `ExternalInvoiceSubmissionAuthorizationFilter` (not a systemuser, Read and Create on the record, at least one firm). It is
 * sent only with eBilling on. So a workforce contact whose role may submit IS offered it (owner, #3159), one whose role may
 * not is not, and no plane is guessed here. `false`, `null` and absent all hide it, silently. `/me` must also list at least
 * one firm (`firms` a non-empty array): every submit path reads a firm's firm-records first, so with `firms` null (eBilling
 * off, or the firm names could not be read) or empty there is nothing to submit for. A malformed `/me` (`projects` or
 * `records` not an array) hides it too. A display rule only: the server re-checks every submission.
 */
export function callerMaySubmitInvoices(callerContext: ExternalUserContextResponse | null): boolean {
  if (!callerContext) return false;
  if (!Array.isArray(callerContext.firms) || callerContext.firms.length === 0) return false;
  return (
    (Array.isArray(callerContext.projects) && callerContext.projects.some(p => p.canSubmitInvoice === true)) ||
    (Array.isArray(callerContext.records) && callerContext.records.some(r => r.canSubmitInvoice === true))
  );
}

/** The route root of each invoice-submission kind, for its `/me` entry (`meEntryOf`). */
const ROOT_OF_INVOICE_KIND: Readonly<Record<InvoiceCoreRecordKind, string>> = {
  matter: 'matters',
  project: 'projects',
  workassignment: 'workassignments',
};

/** Whether THIS record's `/me` entry says `canSubmitInvoice: true` (see `callerMaySubmitInvoices`); unknown is no. */
export function recordMaySubmitInvoice(
  callerContext: ExternalUserContextResponse | null,
  kind: InvoiceCoreRecordKind | undefined,
  recordId: string
): boolean {
  if (!kind) return false;
  return meEntryOf(ROOT_OF_INVOICE_KIND[kind], recordId, callerContext)?.canSubmitInvoice === true;
}

const FIRM_RECORD_LIST_OF_KIND: Readonly<Record<InvoiceCoreRecordKind, 'matters' | 'projects' | 'workAssignments'>> = {
  matter: 'matters',
  project: 'projects',
  workassignment: 'workAssignments',
};

/**
 * Whether the record view offers "Submit invoice" on this record. The record's own `/me` entry must say
 * `canSubmitInvoice: true` (`recordMaySubmitInvoice`: the route's ceiling and caller-and-record checks) AND the
 * firm-records answer of at least one of the caller's firms (`/me` `firms`) must list this record's id under its kind (the
 * firm's link to the record, D-106, which `/me` does not decide). A failed, unanswered or non-listing answer is a no
 * (hidden), for every firm. The server re-checks Read, Create and the firm link on submit; this is the display rule only.
 */
export function submitInvoiceRightOf(input: {
  callerContext: ExternalUserContextResponse | null;
  kind: InvoiceCoreRecordKind | undefined;
  recordId: string;
  reads: Readonly<Record<string, FirmRecordsRead>>;
}): boolean {
  const { callerContext, kind, recordId, reads } = input;
  if (!kind || !recordMaySubmitInvoice(callerContext, kind, recordId)) return false;
  const wanted = recordId.toLowerCase();
  return callerFirmIdsOf(callerContext).some(firmId => {
    const read = reads[firmId];
    if (!read || read === 'failed') return false;
    return (read[FIRM_RECORD_LIST_OF_KIND[kind]] ?? []).some(id => id.toLowerCase() === wanted);
  });
}

// ---------------------------------------------------------------------------
// (a3) What the caller may do with ONE event (R4 task 015, FR-36 / S-1, S-3)
// ---------------------------------------------------------------------------

/** What an event row says about the caller's rights on it: the BFF's own answers (`PATCH /events/{id}` would admit it). */
export interface EventRightsFacts {
  canEdit?: boolean | null;
  canChangeStatus?: boolean | null;
  allowedStatuses?: readonly number[] | null;
  canReassign?: boolean | null;
}

/** Edit is offered only on an explicit `canEdit: true`; absent (an older BFF) is "not said", never "can". */
export function eventEditRightOf(event: EventRightsFacts | null | undefined): boolean {
  return event?.canEdit === true;
}

/**
 * The statuses a Change status dialog offers: exactly the BFF's `allowedStatuses`, and only when `canChangeStatus` is an
 * explicit `true`. Empty = the action is not offered at all.
 */
export function eventStatusChoicesOf(event: EventRightsFacts | null | undefined): readonly number[] {
  if (event?.canChangeStatus !== true || !Array.isArray(event.allowedStatuses)) return [];
  return event.allowedStatuses.filter((s): s is number => typeof s === 'number');
}

/** Reassign (the Edit dialog's Assigned To) needs `canEdit` and an explicit `canReassign: true` (open work only). */
export function eventReassignRightOf(event: EventRightsFacts | null | undefined): boolean {
  return event?.canEdit === true && event.canReassign === true;
}

// ---------------------------------------------------------------------------
// (b) "Your access"
// ---------------------------------------------------------------------------

/**
 * The header's "Your access" value (FR-07), or `null` to show nothing: the caller's `/me` level for this record, as the
 * Manage Access label ("View Only" / "Collaborate" / "Full Access"; task 011, owner 2026-11-13). Nothing is inferred from
 * the lists: a record `/me` has no level for (an invoice, a service request, a document, a matter or work assignment the
 * BFF did not list), `/me` not read, or a project level that is only a fail-safe guess, shows nothing. So does a
 * `writeAccessPerRecord` caller (review round 1): their level is the composed READ view, and "View Only" beside create
 * actions that work would contradict itself. The lists' rights decide the actions, never this label.
 */
export function yourAccessOf({ callerContext, level, levelGuessed }: RecordAccessFacts): string | null {
  if (!callerContext || levelGuessed || level === undefined) return null;
  if (callerContext.writeAccessPerRecord === true) return null;
  return RECORD_ACCESS_TEXT.level[level];
}

// ---------------------------------------------------------------------------
// (c) The read-only line of a section
// ---------------------------------------------------------------------------

/**
 * The one line saying why a section is read-only (FR-07), or `null` when it is not, or not known to be. Only a section
 * that owns a create right has one (Documents, Messages, Events). The line names a grant level only when
 * the deciding `/me` level is KNOWN to be View Only; every other "no" (a ceiling, a per-record caller, a record `/me`
 * has no level for) gets the neutral wording. (Task 011: a level decides only for a project caller without
 * `writeAccessPerRecord`; a per-record caller's level is the read view, so it never triggers the grant wording.) A right decided by a guessed level (`levelGuessed`) is not known, so it
 * gets no line.
 */
export function readOnlyNoteOf(
  section: RecordSectionId,
  rights: RecordCreateRights,
  facts: RecordAccessFacts
): string | null {
  if (!facts.callerContext) return null;
  // The grant wording needs the level to be THE reason: a View Only level that decides (a caller without
  // `writeAccessPerRecord`). For a per-record caller the label is only the read view (A2): neutral wording.
  const levelDecides = facts.callerContext.writeAccessPerRecord !== true;
  const lines =
    facts.level === AccessLevel.ViewOnly && levelDecides
      ? RECORD_ACCESS_TEXT.grantLines
      : RECORD_ACCESS_TEXT.neutralLines;
  const known: RecordCreateRights = facts.levelGuessed
    ? Object.fromEntries(
        Object.entries(rights).filter(([id]) => !(LEVEL_GATED_RIGHTS as readonly string[]).includes(id))
      )
    : rights;
  switch (section) {
    case 'documents':
      return known.upload === false ? lines.documents : null;
    case 'messages':
      return known.newMessage === false ? lines.messages : null;
    case 'tasksEvents':
      return known.addEvent === false ? lines.events : null;
    default:
      return null;
  }
}
