/**
 * ipRightActionsService.ts — the data side of the "Right actions" dialog (spaarke-ip-module-r1, right-actions slice).
 *
 * After create, a right's stage, base dates and key fields are fixed on every generic update path; each changes only through its
 * typed BFF route. This file reads what the dialog shows and builds the ONE body each route takes:
 *
 *   - `PATCH /api/ip/rights/{id}/stage`        — `sprk_stageid` (required) and `sprk_closedreasonid` (a closing stage needs one).
 *                                                A non-routine close is written with its Decision Record by the route itself.
 *   - `PATCH /api/ip/rights/{id}/base-date`    — `sprk_filingdate` and/or `sprk_nationalphaseentrydate`, `yyyy-MM-dd` or `null`.
 *                                                It answers 200 with `notices` and, for a PCT application or a European patent,
 *                                                `rights`: what the rights below it hold after the change.
 *   - `PATCH /api/ip/sprk_ipright/{id}/key-fields` — the key fields the route's closed set accepts for a right (`ParseChange`):
 *                                                a lookup as a bare GUID or `null`, a choice as its number or `null`, text or `null`;
 *                                                and `sprk_filingdate` beside a new filing type that asks for it. It answers 204, or
 *                                                200 with `notices` about the saved change.
 *
 * The reinstatement of a right closed as lapsed has its own pair of routes and its own file, `ipReinstatementService.ts`.
 *
 * None of the three routes takes an If-Match or a row version: each reads the right's `versionnumber` itself and writes conditional on it
 * (a change in between is 409 `ip_change_conflict`). Only the columns that changed are sent.
 *
 * Reads are as the caller through the data service (the right, its stage list and the closed reasons are reference reads, as the
 * create wizard's stage list is); the office, filing-type and parent lists are the BFF's `/api/ip/lookups` (task 028), the same
 * lists the create wizard uses. Nothing here writes through `Xrm.WebApi`: `createRecord`, `updateRecord` and `deleteRecord` of the
 * data service are never called (a test pins it).
 *
 * Failures: `@spaarke/auth`'s fetch THROWS an `ApiError` (status + parsed ProblemDetails) and the external SPA's fetch RETURNS a
 * non-2xx. Both reach the caller as an {@link IpRightActionError} carrying the ProblemDetails `title` and `detail` verbatim, so
 * the dialog shows the BFF's own words.
 *
 * Logging: nothing here logs (NFR-04: a right's title and numbers are never written to a console).
 *
 * @see src/server/api/Sprk.Bff.Api/Api/Ip/IpEndpoints.cs
 * @see src/server/api/Sprk.Bff.Api/Services/Ip/IpStageChange.cs, IpBaseDateChange.cs, IpKeyFieldChange.cs
 */
import type { IDataService } from '../../types/serviceInterfaces';
import type { ResponseFetchFn } from '../../utils/fetchTypes';
import { bareGuidOrEmpty } from '../../utils/guid';
import { isApiError, problemOf } from '../../utils/thrownFetchError';
import { CHECKING_PARENT_DATE } from '../CreateIpRightWizard/ipRightRules';
import {
  EARLIEST_DATAVERSE_DATE,
  IP_LIFECYCLE,
  ipFilingDateSource,
  isActiveIpLifecycle,
  type IpFilingDateSource,
} from '../CreateIpRightWizard/ipRightService';

// ---------------------------------------------------------------------------
// Names and closed sets
// ---------------------------------------------------------------------------

/** The code page's web resource name (and the in-app host's launch name). */
export const IP_RIGHT_ACTIONS_NAME = 'sprk_iprightactions';

/** The two base-date columns the base-date route changes. */
export const IP_BASE_DATE_COLUMNS = ['sprk_filingdate', 'sprk_nationalphaseentrydate'] as const;
export type IpBaseDateColumn = (typeof IP_BASE_DATE_COLUMNS)[number];

/**
 * The key fields of a right this dialog changes: a subset of the route's closed set for `sprk_ipright` (`IpKeyFieldChange`
 * `FieldsByTable`). The route also takes `sprk_iptype` and `sprk_familyid`; the dialog does not offer them (see the notes).
 */
export const IP_RIGHT_KEY_FIELDS = [
  'sprk_officeid',
  'sprk_filingtypeid',
  'sprk_parentrightid',
  'sprk_applicationnumber',
  'sprk_internationalnumber',
  'sprk_entitysize',
  'sprk_markform',
  'sprk_kindofmark',
  'sprk_register',
] as const;
export type IpRightKeyField = (typeof IP_RIGHT_KEY_FIELDS)[number];

/** The lifecycle labels (`sprk_iplifecycle`). */
export const IP_LIFECYCLE_LABELS: Readonly<Record<number, string>> = {
  [IP_LIFECYCLE.Planned]: 'Planned',
  [IP_LIFECYCLE.Pending]: 'Pending',
  [IP_LIFECYCLE.InForce]: 'In force',
  [IP_LIFECYCLE.Closed]: 'Closed',
};

/** The fact choices (`sprk_ipright` local option sets, SpaarkeMaster `Entity.xml`). */
export const IP_ENTITY_SIZE_OPTIONS = [
  { value: 100000000, label: 'Large' },
  { value: 100000001, label: 'Small' },
  { value: 100000002, label: 'Micro' },
] as const;

export const IP_MARK_FORM_OPTIONS = [
  { value: 100000000, label: 'Word' },
  { value: 100000001, label: 'Figurative' },
  { value: 100000002, label: 'Combined' },
  { value: 100000003, label: '3D shape' },
  { value: 100000004, label: 'Colour' },
  { value: 100000005, label: 'Sound' },
  { value: 100000006, label: 'Motion' },
  { value: 100000007, label: 'Multimedia' },
  { value: 100000008, label: 'Hologram' },
  { value: 100000009, label: 'Position' },
  { value: 100000010, label: 'Pattern' },
] as const;

export const IP_KIND_OF_MARK_OPTIONS = [
  { value: 100000000, label: 'Individual' },
  { value: 100000001, label: 'Collective' },
  { value: 100000002, label: 'Certification' },
] as const;

const ISO_DATE = /^\d{4}-\d{2}-\d{2}$/;

// `bareGuidOrEmpty` (uac-r2) and `EARLIEST_DATAVERSE_DATE` now live in `utils/guid.ts` and the create wizard's service, which the create
// wizard shares; they stay exported from here for this dialog's callers.
export { bareGuidOrEmpty, EARLIEST_DATAVERSE_DATE };

/** The right the launch names: a bare lowercase GUID, or `''` when the launch data names none or something that is not a GUID. */
export function readIpRightActionsLaunch(params: Record<string, string | undefined>): string {
  return bareGuidOrEmpty(params['rightId']);
}

/** The refusal of an id that is not a GUID: nothing is read or sent. */
export const NO_RIGHT_NAMED =
  'No IP right was named, so there is nothing to change. Close this dialog and open it from the right.';

// ---------------------------------------------------------------------------
// Shapes
// ---------------------------------------------------------------------------

/** A lookup value as read: its id (bare lowercase, `''` when empty) and its display name. */
export interface IIpLookupValue {
  id: string;
  name: string;
}

/** The right as the dialog shows it. Dates are `yyyy-MM-dd` or `''`; choices are numbers or `null`; text is `''` when empty. */
export interface IIpRightCurrent {
  id: string;
  name: string;
  ipType: number | null;
  stage: IIpLookupValue;
  lifecycle: number | null;
  closedReason: IIpLookupValue;
  filingType: IIpLookupValue;
  office: IIpLookupValue;
  parent: IIpLookupValue;
  family: IIpLookupValue;
  applicationNumber: string;
  internationalNumber: string;
  entitySize: number | null;
  markForm: number | null;
  kindOfMark: number | null;
  register: string;
  filingDate: string;
  nationalPhaseEntryDate: string;
}

/** A stage of the right's IP type, closing stages included (the stage route closes a right). */
export interface IIpStageChoice {
  id: string;
  /** The stage's code, `''` when it was not read. */
  code: string;
  name: string;
  lifecycle: number;
  order: number;
}

/** A closed reason; a non-routine one is recorded as a decision by the stage route. */
export interface IIpClosedReasonChoice {
  id: string;
  code: string;
  name: string;
  nonRoutine: boolean;
}

/** A refusal or failure as the BFF stated it (ProblemDetails), verbatim. */
export interface IIpActionProblem {
  /** HTTP status; `0` when the request never got an answer. */
  status: number;
  title: string;
  detail?: string;
  /** The stable `ip_` code (`errorCode` / `reasonCode`), when the BFF gave one. */
  code?: string;
  /**
   * The change got no answer, the server could not confirm it ({@link IP_SAVE_NOT_CONFIRMED}), or the server wrote it and did not settle
   * the right's owner ({@link IP_OWNER_UNSETTLED}): it may have been saved.
   */
  mayBeSaved?: true;
}

/** Thrown by the calls: the problem, verbatim, and what the fetch threw when it threw. */
export class IpRightActionError extends Error {
  readonly problem: IIpActionProblem;
  readonly thrown?: unknown;

  constructor(problem: IIpActionProblem, thrown?: unknown) {
    super(problem.detail ?? problem.title);
    this.name = 'IpRightActionError';
    this.problem = problem;
    this.thrown = thrown;
  }
}

// ---------------------------------------------------------------------------
// Reads (as the caller)
// ---------------------------------------------------------------------------

const FORMATTED = '@OData.Community.Display.V1.FormattedValue';

function text(value: unknown): string {
  return typeof value === 'string' ? value : '';
}

function choice(value: unknown): number | null {
  return typeof value === 'number' ? value : null;
}

function dateOnly(value: unknown): string {
  const raw = text(value).slice(0, 10);
  return ISO_DATE.test(raw) ? raw : '';
}

function lookup(row: Record<string, unknown>, column: string): IIpLookupValue {
  const key = `_${column}_value`;
  const id = bareGuidOrEmpty(text(row[key]));
  return { id, name: id ? text(row[`${key}${FORMATTED}`]) : '' };
}

const RIGHT_SELECT = [
  'sprk_name',
  'sprk_iptype',
  '_sprk_stageid_value',
  'sprk_lifecycle',
  '_sprk_closedreasonid_value',
  '_sprk_filingtypeid_value',
  '_sprk_officeid_value',
  '_sprk_parentrightid_value',
  '_sprk_familyid_value',
  'sprk_applicationnumber',
  'sprk_internationalnumber',
  'sprk_entitysize',
  'sprk_markform',
  'sprk_kindofmark',
  'sprk_register',
  'sprk_filingdate',
  'sprk_nationalphaseentrydate',
].join(',');

/** Reads the right's current values as the caller. Rejects when the right cannot be read. */
export async function readIpRightForActions(dataService: IDataService, rightId: string): Promise<IIpRightCurrent> {
  const id = bareGuidOrEmpty(rightId);
  if (!id) throw new IpRightActionError({ status: 0, title: NO_RIGHT_NAMED });
  const row = (await dataService.retrieveRecord('sprk_ipright', id, `?$select=${RIGHT_SELECT}`)) as Record<
    string,
    unknown
  >;
  return {
    id,
    name: text(row['sprk_name']),
    ipType: choice(row['sprk_iptype']),
    stage: lookup(row, 'sprk_stageid'),
    lifecycle: choice(row['sprk_lifecycle']),
    closedReason: lookup(row, 'sprk_closedreasonid'),
    filingType: lookup(row, 'sprk_filingtypeid'),
    office: lookup(row, 'sprk_officeid'),
    parent: lookup(row, 'sprk_parentrightid'),
    family: lookup(row, 'sprk_familyid'),
    applicationNumber: text(row['sprk_applicationnumber']),
    internationalNumber: text(row['sprk_internationalnumber']),
    entitySize: choice(row['sprk_entitysize']),
    markForm: choice(row['sprk_markform']),
    kindOfMark: choice(row['sprk_kindofmark']),
    register: text(row['sprk_register']),
    filingDate: dateOnly(row['sprk_filingdate']),
    nationalPhaseEntryDate: dateOnly(row['sprk_nationalphaseentrydate']),
  };
}

/** The live stages of the IP type, closing stages included, lowest `sprk_order` first. */
export async function fetchIpRightStageChoices(dataService: IDataService, ipType: number): Promise<IIpStageChoice[]> {
  const result = await dataService.retrieveMultipleRecords(
    'sprk_ipstage_ref',
    `?$select=sprk_ipstage_refid,sprk_code,sprk_name,sprk_lifecycle,sprk_order&$filter=statecode eq 0 and sprk_iptype eq ${Number(ipType)}&$orderby=sprk_order asc`
  );
  const stages: IIpStageChoice[] = [];
  for (const row of result.entities) {
    const id = bareGuidOrEmpty(text(row['sprk_ipstage_refid']));
    const name = text(row['sprk_name']);
    const lifecycle = row['sprk_lifecycle'];
    if (!id || !name || typeof lifecycle !== 'number') continue;
    stages.push({
      id,
      code: text(row['sprk_code']),
      name,
      lifecycle,
      order: typeof row['sprk_order'] === 'number' ? (row['sprk_order'] as number) : 0,
    });
  }
  return stages.sort((a, b) => a.order - b.order);
}

/** The live closed reasons, by name. */
export async function fetchIpClosedReasonChoices(dataService: IDataService): Promise<IIpClosedReasonChoice[]> {
  const result = await dataService.retrieveMultipleRecords(
    'sprk_ipclosedreason_ref',
    '?$select=sprk_ipclosedreason_refid,sprk_code,sprk_name,sprk_nonroutine&$filter=statecode eq 0&$orderby=sprk_name asc'
  );
  const reasons: IIpClosedReasonChoice[] = [];
  for (const row of result.entities) {
    const id = bareGuidOrEmpty(text(row['sprk_ipclosedreason_refid']));
    const name = text(row['sprk_name']);
    if (!id || !name) continue;
    reasons.push({ id, code: text(row['sprk_code']), name, nonRoutine: row['sprk_nonroutine'] === true });
  }
  return reasons;
}

/** Filing type id -> where its rights take their filing date from; a type whose rights have their own date is not in the map. */
export type IpDateSourceTypes = ReadonlyMap<string, IpFilingDateSource>;

/**
 * The filing types whose route takes the filing date from the parent: a PCT application or a European patent. A retired filing type
 * counts too: a right may still have it.
 */
export async function fetchIpDateSourceTypes(dataService: IDataService): Promise<IpDateSourceTypes> {
  const result = await dataService.retrieveMultipleRecords(
    'sprk_ipfilingtype_ref',
    '?$select=sprk_ipfilingtype_refid,sprk_route'
  );
  const types = new Map<string, IpFilingDateSource>();
  for (const row of result.entities) {
    const id = bareGuidOrEmpty(text(row['sprk_ipfilingtype_refid']));
    const source = ipFilingDateSource(row['sprk_route']);
    if (id && source) types.set(id, source);
  }
  return types;
}

// ---------------------------------------------------------------------------
// The bodies (pure)
// ---------------------------------------------------------------------------

/** What the stage section holds. */
export interface IIpStageForm {
  stageId: string;
  closedReasonId: string;
}

/**
 * The stage route's body, or `null` when there is nothing to send: no stage chosen, a closing stage with no reason, or the
 * right already where the form says. A closing stage carries its reason; any other stage sends the stage alone (the route clears
 * the closed reason itself).
 */
export function buildStageChange(
  current: IIpRightCurrent,
  form: IIpStageForm,
  stages: readonly IIpStageChoice[]
): Record<string, string> | null {
  const stage = stages.find(s => s.id === form.stageId);
  if (!stage || !bareGuidOrEmpty(stage.id)) return null;
  if (stage.lifecycle === IP_LIFECYCLE.Closed) {
    if (!bareGuidOrEmpty(form.closedReasonId)) return null;
    if (stage.id === current.stage.id && form.closedReasonId === current.closedReason.id) return null;
    return { sprk_stageid: stage.id, sprk_closedreasonid: form.closedReasonId };
  }
  if (stage.id === current.stage.id) return null;
  return { sprk_stageid: stage.id };
}

/** What the dates section holds: `yyyy-MM-dd`, or `''` for no date. */
export type IIpDatesForm = Record<IpBaseDateColumn, string>;

/** The dates as the right holds them. */
export function currentDates(current: IIpRightCurrent): IIpDatesForm {
  return { sprk_filingdate: current.filingDate, sprk_nationalphaseentrydate: current.nationalPhaseEntryDate };
}

const TOO_EARLY = 'A date must be on or after 1 January 1753.';

/** Why a date cannot be sent, in the user's words; `null` when every date is well formed. */
export function datesProblem(form: IIpDatesForm): string | null {
  for (const column of IP_BASE_DATE_COLUMNS) {
    const value = form[column];
    if (value === '') continue;
    if (!ISO_DATE.test(value)) return 'Enter each date in full, or clear it.';
    if (value < EARLIEST_DATAVERSE_DATE) return TOO_EARLY;
  }
  return null;
}

/**
 * The base-date route's body: each changed date, as `yyyy-MM-dd` or `null` (cleared), and each unchanged date that is set `again`
 * (the server then gives the right's Action that date). `null` when there is nothing to send or a date is malformed.
 */
export function buildBaseDateChange(
  current: IIpRightCurrent,
  form: IIpDatesForm,
  again: readonly IpBaseDateColumn[] = []
): Record<string, string | null> | null {
  if (datesProblem(form) !== null) return null;
  const before = currentDates(current);
  const body: Record<string, string | null> = {};
  for (const column of IP_BASE_DATE_COLUMNS) {
    if (form[column] !== before[column]) body[column] = form[column] === '' ? null : form[column];
    else if (form[column] !== '' && again.includes(column)) body[column] = form[column];
  }
  return Object.keys(body).length > 0 ? body : null;
}

/** What the key-fields section holds: ids bare lowercase (`''` = none), choices as their number text (`''` = none), text as typed. */
export type IIpKeyFieldsForm = Record<IpRightKeyField, string>;

/** The key fields as the right holds them. */
export function currentKeyFields(current: IIpRightCurrent): IIpKeyFieldsForm {
  const num = (value: number | null) => (value === null ? '' : String(value));
  return {
    sprk_officeid: current.office.id,
    sprk_filingtypeid: current.filingType.id,
    sprk_parentrightid: current.parent.id,
    sprk_applicationnumber: current.applicationNumber,
    sprk_internationalnumber: current.internationalNumber,
    sprk_entitysize: num(current.entitySize),
    sprk_markform: num(current.markForm),
    sprk_kindofmark: num(current.kindOfMark),
    sprk_register: current.register,
  };
}

const LOOKUP_KEYS: readonly IpRightKeyField[] = ['sprk_officeid', 'sprk_filingtypeid', 'sprk_parentrightid'];
const CHOICE_KEYS: readonly IpRightKeyField[] = ['sprk_entitysize', 'sprk_markform', 'sprk_kindofmark'];

/** Why the key fields cannot be sent, in the user's words; `null` when they can. */
export function keyFieldsProblem(form: IIpKeyFieldsForm): string | null {
  if (!form.sprk_officeid) return 'Choose an office.';
  // The route refuses a cleared filing type: a right keeps one; it can be changed to another.
  if (!form.sprk_filingtypeid) return 'Choose a filing type valid at the office.';
  return null;
}

/**
 * What a filing type or parent change does to the filing date, as far as the dialog can tell (the server decides):
 *   - `pending`: whether the new parent is the PCT application or European patent with a date is still being read;
 *   - `fromParent`: the right gets that date: shown, and not sent;
 *   - `ask`: the new filing type takes the date from elsewhere than the old one (the right itself, a PCT application, a European
 *     patent) and the right has a filing date, so the route takes the filing date for the new type with the change. `source` is the
 *     new type's (`null`: its own date). `noneYet`: the right can also be left without one. On a PCT phase route that is so in every
 *     stage, because the base date an active right needs there is its entry date; on another route only while the right is not in an
 *     active stage.
 */
export type IpFilingDateWithType =
  | { kind: 'none' }
  | { kind: 'pending'; source: IpFilingDateSource }
  | { kind: 'fromParent'; source: IpFilingDateSource; date: string }
  | { kind: 'ask'; source: IpFilingDateSource | null; noneYet: boolean };

const NO_FILING_DATE_CHANGE: IpFilingDateWithType = { kind: 'none' };

/**
 * The parent whose filing date the change can bring: named by a right that takes its date from its parent, after a filing type or parent
 * change; else `''`.
 */
export function dateParentAfterChange(
  current: IIpRightCurrent,
  form: IIpKeyFieldsForm,
  dateTypes: IpDateSourceTypes
): string {
  if (!dateTypes.has(form.sprk_filingtypeid)) return '';
  const changed = form.sprk_filingtypeid !== current.filingType.id || form.sprk_parentrightid !== current.parent.id;
  return changed ? form.sprk_parentrightid : '';
}

/** {@link IpFilingDateWithType} for the form; `parent` is the read of {@link dateParentAfterChange}. */
export function filingDateWithType(
  current: IIpRightCurrent,
  form: IIpKeyFieldsForm,
  dateTypes: IpDateSourceTypes,
  parent: { loading: boolean; date: string | null }
): IpFilingDateWithType {
  if (!form.sprk_filingtypeid) return NO_FILING_DATE_CHANGE;
  const source = dateTypes.get(form.sprk_filingtypeid) ?? null;
  if (source && dateParentAfterChange(current, form, dateTypes)) {
    if (parent.loading) return { kind: 'pending', source };
    if (parent.date) return { kind: 'fromParent', source, date: parent.date };
  }
  if (!current.filingDate || (dateTypes.get(current.filingType.id) ?? null) === source) return NO_FILING_DATE_CHANGE;
  // A lifecycle that was not read counts as active: the server refuses the clear when the filing type needs the date.
  const notActive = current.lifecycle !== null && !isActiveIpLifecycle(current.lifecycle);
  return { kind: 'ask', source, noneYet: source === 'pct' || notActive };
}

/**
 * Why the filing date for the new filing type cannot be sent, in the user's words; `null` when it can, or when none is asked for.
 * A `null` value is "no filing date yet".
 */
export function filingDateWithTypeProblem(need: IpFilingDateWithType, value: string | null): string | null {
  if (need.kind === 'pending') return CHECKING_PARENT_DATE[need.source];
  if (need.kind !== 'ask') return null;
  if (value === null && need.noneYet) return null;
  if (value === null || !ISO_DATE.test(value)) return 'Give the filing date for the new filing type.';
  return value < EARLIEST_DATAVERSE_DATE ? TOO_EARLY : null;
}

/**
 * The key-fields route's body: each changed field only, in the route's shapes (a lookup as a bare GUID or `null`, a choice as its
 * number or `null`, text trimmed or `null`), and the filing date when the change asks for it (`null` = none yet). `null` when nothing
 * changed or the form cannot be sent.
 */
export function buildKeyFieldChange(
  current: IIpRightCurrent,
  form: IIpKeyFieldsForm,
  dateNeed: IpFilingDateWithType = NO_FILING_DATE_CHANGE,
  filingDate: string | null = ''
): Record<string, string | number | null> | null {
  if (keyFieldsProblem(form) !== null || filingDateWithTypeProblem(dateNeed, filingDate) !== null) return null;
  // A lookup that is neither empty nor a GUID is never sent (it would be the route's shape refusal at best).
  if (LOOKUP_KEYS.some(field => form[field] !== '' && !bareGuidOrEmpty(form[field]))) return null;
  const before = currentKeyFields(current);
  const body: Record<string, string | number | null> = {};
  for (const field of IP_RIGHT_KEY_FIELDS) {
    const next = LOOKUP_KEYS.includes(field) || CHOICE_KEYS.includes(field) ? form[field] : form[field].trim();
    const was = LOOKUP_KEYS.includes(field) || CHOICE_KEYS.includes(field) ? before[field] : before[field].trim();
    if (next === was) continue;
    if (next === '') body[field] = null;
    else if (CHOICE_KEYS.includes(field)) body[field] = Number(next);
    else if (LOOKUP_KEYS.includes(field)) body[field] = bareGuidOrEmpty(next);
    else body[field] = next;
  }
  if (dateNeed.kind === 'ask') body['sprk_filingdate'] = filingDate;
  return Object.keys(body).length > 0 ? body : null;
}

// ---------------------------------------------------------------------------
// The calls (BFF)
// ---------------------------------------------------------------------------

function joinUrl(bffBaseUrl: string, path: string): string {
  return `${bffBaseUrl.replace(/\/+$/, '')}${path}`;
}

/** The titles for a failure the BFF gave none for: an answer that is a failure, and a request that got no answer. */
export interface IIpFailureTitles {
  failed: string;
  notSent: string;
}

const CHANGE_TITLES: IIpFailureTitles = { failed: 'The change failed', notSent: 'The change could not be sent' };

/** The server's code for a save that may or may not have happened. */
export const IP_SAVE_NOT_CONFIRMED = 'ip_save_not_confirmed';

/**
 * The server's code for a change of the parent or the family that was written and after which the owner was not settled. Its text is shown
 * as it is: the change may have been saved or put back.
 */
export const IP_OWNER_UNSETTLED = 'record_owner_unsettled';

/** A change that got no answer: it may have been sent, and saved. */
const NO_ANSWER: IIpActionProblem = {
  status: 0,
  title: 'The change may have been saved',
  detail: 'The server gave no answer. Reload to see the current values.',
  mayBeSaved: true,
};

/**
 * Whether a fetch that threw certainly carried nothing out: the session has no valid sign-in, or the page has not started it. Any other
 * failure can come after the request was sent.
 */
function wasNotCarriedOut(err: unknown): boolean {
  const { name, code } = (typeof err === 'object' && err !== null ? err : {}) as { name?: unknown; code?: unknown };
  return name === 'AuthError' && code !== 'no_response';
}

function problemFromBody(
  status: number,
  problem: Record<string, unknown> | null | undefined,
  titles: IIpFailureTitles
): IIpActionProblem {
  const title = typeof problem?.['title'] === 'string' && problem['title'] ? (problem['title'] as string) : '';
  const detail =
    typeof problem?.['detail'] === 'string' && problem['detail'] ? (problem['detail'] as string) : undefined;
  const code = problem?.['errorCode'] ?? problem?.['reasonCode'];
  return {
    status,
    title: title || `${titles.failed} (HTTP ${status})`,
    detail,
    code: typeof code === 'string' ? code : undefined,
  };
}

async function problemOfResponse(response: Response, titles: IIpFailureTitles): Promise<IIpActionProblem> {
  // An unreadable body, or one that is not ProblemDetails (it could carry anything): the status alone.
  const parsed = await response
    .text()
    .then(raw => JSON.parse(raw) as unknown)
    .catch(() => null);
  const body = typeof parsed === 'object' && parsed !== null ? (parsed as Record<string, unknown>) : null;
  return problemFromBody(response.status, body, titles);
}

/** The problem a thrown fetch error carries; anything that is not an HTTP failure becomes a status-0 problem with its message. */
export function problemOfThrown(err: unknown, titles: IIpFailureTitles = CHANGE_TITLES): IIpActionProblem {
  if (err instanceof IpRightActionError) return err.problem;
  if (isApiError(err)) return problemFromBody(err.status, problemOf(err), titles);
  const message = err instanceof Error && err.message ? err.message : undefined;
  return { status: 0, title: titles.notSent, detail: message };
}

/** The right's id for a route path; an id that is not a GUID is refused here, before any request. */
export function rightPathId(rightId: string): string {
  const id = bareGuidOrEmpty(rightId);
  if (!id) throw new IpRightActionError({ status: 0, title: NO_RIGHT_NAMED });
  return id;
}

/** One request to an IP route: the successful response, or an {@link IpRightActionError}. */
export async function sendIpRequest(
  authenticatedFetch: ResponseFetchFn,
  bffBaseUrl: string,
  method: 'GET' | 'PATCH' | 'POST',
  path: string,
  body?: unknown,
  titles: IIpFailureTitles = CHANGE_TITLES
): Promise<Response> {
  let response: Response;
  try {
    response = await authenticatedFetch(joinUrl(bffBaseUrl, path), {
      method,
      headers:
        body === undefined
          ? { Accept: 'application/json' }
          : { 'Content-Type': 'application/json', Accept: 'application/json' },
      ...(body === undefined ? {} : { body: JSON.stringify(body) }),
    });
  } catch (err) {
    throw new IpRightActionError(problemOfThrown(err, titles), err);
  }
  if (!response.ok) throw new IpRightActionError(await problemOfResponse(response, titles));
  return response;
}

/** Whether an answer without a code of ours leaves open if the request landed: a time-out or a server error, also one of a gateway. */
export function isUncodedServerFailure(problem: IIpActionProblem): boolean {
  return problem.code === undefined && (problem.status === 408 || problem.status >= 500);
}

/**
 * One change of the right: the successful response, or an {@link IpRightActionError}. One that got no answer of ours, or that the server
 * could not confirm, says that it may have been saved.
 */
async function patch(
  authenticatedFetch: ResponseFetchFn,
  bffBaseUrl: string,
  path: string,
  body: Record<string, unknown>
): Promise<Response> {
  try {
    return await sendIpRequest(authenticatedFetch, bffBaseUrl, 'PATCH', path, body);
  } catch (err) {
    if (!(err instanceof IpRightActionError)) throw err;
    if (err.problem.status === 0 && !wasNotCarriedOut(err.thrown)) throw new IpRightActionError(NO_ANSWER, err.thrown);
    if (isUncodedServerFailure(err.problem))
      throw new IpRightActionError({ ...NO_ANSWER, status: err.problem.status }, err.thrown);
    if (err.problem.code === IP_SAVE_NOT_CONFIRMED || err.problem.code === IP_OWNER_UNSETTLED)
      throw new IpRightActionError({ ...err.problem, mayBeSaved: true }, err.thrown);
    throw err;
  }
}

/** The body of a saved change; one that can't be read is empty: the change is saved either way. */
async function savedAnswerOf(response: Response): Promise<Record<string, unknown>> {
  try {
    const body = JSON.parse(await response.text()) as unknown;
    return typeof body === 'object' && body !== null ? (body as Record<string, unknown>) : {};
  } catch {
    return {};
  }
}

function listOf(body: Record<string, unknown>, name: string): Array<Record<string, unknown> | null> {
  const list = body[name];
  return Array.isArray(list) ? (list as Array<Record<string, unknown> | null>) : [];
}

/** The messages of `{"notices":[{"code","message"}]}`, verbatim. */
function noticesOf(body: Record<string, unknown>): string[] {
  return listOf(body, 'notices')
    .map(notice => text(notice?.['message']))
    .filter(message => message.trim() !== '');
}

/** What a right below a PCT application or a European patent holds after a change of that right's filing date. */
export type IpFollowOutcome = 'FOLLOWED' | 'OTHER_DATE' | 'NOT_YET';

/** One right below the changed one, as the server names it: only rights the person can read are in the answer. */
export interface IIpFollowedRight {
  id: string;
  outcome: IpFollowOutcome;
}

/** What the server said about saved dates. */
export interface IIpBaseDateAnswer {
  /** Its sentences, verbatim. */
  notices: string[];
  rights: IIpFollowedRight[];
}

const FOLLOW_OUTCOMES: readonly unknown[] = ['FOLLOWED', 'OTHER_DATE', 'NOT_YET'];

/** The rights of a base-date answer; an entry without an id or with another outcome is left out. */
function followedRightsOf(body: Record<string, unknown>): IIpFollowedRight[] {
  return listOf(body, 'rights')
    .map(right => ({ id: bareGuidOrEmpty(text(right?.['id'])), outcome: right?.['outcome'] as IpFollowOutcome }))
    .filter(right => right.id !== '' && FOLLOW_OUTCOMES.includes(right.outcome));
}

/** How many rights one read of names asks for. */
export const RIGHT_NAMES_PER_READ = 50;

/** The names of rights, read as the person through the data service. Rejects when one of the reads fails; a right without a name is left out. */
export async function readIpRightNames(
  dataService: IDataService,
  rightIds: readonly string[]
): Promise<ReadonlyMap<string, string>> {
  const names = new Map<string, string>();
  for (let from = 0; from < rightIds.length; from += RIGHT_NAMES_PER_READ) {
    const filter = rightIds
      .slice(from, from + RIGHT_NAMES_PER_READ)
      .map(id => `sprk_iprightid eq ${rightPathId(id)}`)
      .join(' or ');
    const result = await dataService.retrieveMultipleRecords(
      'sprk_ipright',
      `?$select=sprk_iprightid,sprk_name&$filter=${filter}`
    );
    for (const row of result.entities) {
      const id = bareGuidOrEmpty(text(row['sprk_iprightid']));
      const name = text(row['sprk_name']);
      if (id && name) names.set(id, name);
    }
  }
  return names;
}

/** `PATCH /api/ip/rights/{id}/stage`. Rejects with an {@link IpRightActionError}: nothing was changed, unless its problem says `mayBeSaved`. */
export async function changeIpRightStage(
  authenticatedFetch: ResponseFetchFn,
  bffBaseUrl: string,
  rightId: string,
  body: Record<string, string>
): Promise<void> {
  await patch(authenticatedFetch, bffBaseUrl, `/api/ip/rights/${rightPathId(rightId)}/stage`, body);
}

/**
 * `PATCH /api/ip/rights/{id}/base-date`. Resolves with what the server said about the saved dates (nothing for a 204). Rejects with an
 * {@link IpRightActionError}: nothing was changed, unless its problem says `mayBeSaved`.
 */
export async function changeIpRightBaseDates(
  authenticatedFetch: ResponseFetchFn,
  bffBaseUrl: string,
  rightId: string,
  body: Record<string, string | null>
): Promise<IIpBaseDateAnswer> {
  const answer = await savedAnswerOf(
    await patch(authenticatedFetch, bffBaseUrl, `/api/ip/rights/${rightPathId(rightId)}/base-date`, body)
  );
  return { notices: noticesOf(answer), rights: followedRightsOf(answer) };
}

/**
 * `PATCH /api/ip/sprk_ipright/{id}/key-fields`. Resolves with the notices of the saved change (none for a 204). Rejects with an
 * {@link IpRightActionError}: nothing was changed, unless its problem says `mayBeSaved`.
 */
export async function changeIpRightKeyFields(
  authenticatedFetch: ResponseFetchFn,
  bffBaseUrl: string,
  rightId: string,
  body: Record<string, string | number | null>
): Promise<string[]> {
  return noticesOf(
    await savedAnswerOf(
      await patch(authenticatedFetch, bffBaseUrl, `/api/ip/sprk_ipright/${rightPathId(rightId)}/key-fields`, body)
    )
  );
}
