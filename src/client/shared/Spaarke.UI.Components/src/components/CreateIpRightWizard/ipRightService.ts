/**
 * ipRightService.ts — the data side of the IP create wizard (spaarke-ip-module-r1 task 042; FR-07, FR-25, FR-28).
 *
 * Everything the wizard reads or writes about an IP right goes to the BFF or is a read as the caller:
 *
 *   - the pickers (offices, filing types, allowed parents) are the BFF's `GET /api/ip/lookups/*` (task 028). They come from
 *     the BFF because the BFF holds the classification rules; a list and a save cannot disagree. A lookup narrows what a
 *     picker offers, it is not the check: the save runs the rules again and its refusal reaches the user here.
 *   - the stage list is a reference-table READ as the caller (`dataService.retrieveMultipleRecords`); no write.
 *   - the create is `POST /api/v1/child-records/sprk_ipright` (`createRecordViaBffWithWarnings`). A right that names no family
 *     gets its one-member family from the same call (FR-09), so "new family" and "the right" are one BFF call.
 *
 * No `Xrm.WebApi` write exists in this wizard (ADR-002, FR-07): `createRecord`, `updateRecord` and `deleteRecord` of the
 * data service are never called, and a test pins it.
 *
 * Failures: the host's `authenticatedFetch` (`@spaarke/auth`) THROWS an `ApiError` for a non-2xx, and the external SPA's
 * fetch RETURNS one. Both reach the caller as an {@link IpRightApiError} carrying the BFF's message, so the wizard shows the
 * refusal in its own words and stays open (`thrownFetchError.ts`).
 *
 * Logging: nothing here logs. A right's title and numbers are never written to a console or a log line (NFR-04).
 *
 * @see src/server/api/Sprk.Bff.Api/Api/Ip/IpLookupEndpoints.cs
 * @see src/server/api/Sprk.Bff.Api/Api/ChildRecordEndpoints.cs
 */
import type { IDataService } from '../../types/serviceInterfaces';
import type { ResponseFetchFn } from '../../utils/fetchTypes';
import { isDateOnlyString } from '../../utils/dateLocal';
import { bareGuidOrEmpty, cleanGuid } from '../../utils/guid';
import { createRecordViaBffWithWarnings, ChildRecordWriteError } from '../../utils/adapters/bffChildWriteAdapter';
import { isApiError, problemOf } from '../../utils/thrownFetchError';

// ---------------------------------------------------------------------------
// Shapes
// ---------------------------------------------------------------------------

/** The IP types, as the global choice `sprk_iptype` (values from 659490000) and the words the lookup routes also take. */
export const IP_TYPE_OPTIONS = [
  { value: 659490000, word: 'patent', label: 'Patent' },
  { value: 659490001, word: 'utilityModel', label: 'Utility model' },
  { value: 659490002, word: 'design', label: 'Design' },
  { value: 659490003, word: 'trademark', label: 'Trademark' },
  { value: 659490004, word: 'spc', label: 'Supplementary protection certificate' },
] as const;

/** One IP type's choice value. */
export type IpTypeValue = (typeof IP_TYPE_OPTIONS)[number]['value'];

/** The `sprk_iplifecycle` choice values (the stage's lifecycle). */
export const IP_LIFECYCLE = { Planned: 659490000, Pending: 659490001, InForce: 659490002, Closed: 659490003 } as const;

/**
 * The two base-date columns of a right and their display names (the field's label). The server decides which one a filing type's
 * creating Action code needs (`IpCreatingActionRaiser.BaseDateColumnOf`); the wizard mirrors that map to ask for the date up
 * front, and the server still decides (a refusal reaches the user verbatim).
 */
export const IP_BASE_DATE_COLUMNS = {
  filing: { column: 'sprk_filingdate', label: 'Filing Date' },
  /** The same column on a right that takes its date from a PCT application ({@link ipFilingDateSource}). */
  internationalFiling: { column: 'sprk_filingdate', label: 'International Filing Date' },
  nationalPhaseEntry: { column: 'sprk_nationalphaseentrydate', label: 'National Phase Entry Date' },
} as const;

/** One base date: its column and its label. */
export type IpBaseDate = (typeof IP_BASE_DATE_COLUMNS)[keyof typeof IP_BASE_DATE_COLUMNS];

/** One of the base-date column names. */
export type IpBaseDateColumn = IpBaseDate['column'];

/**
 * Where a right takes its filing date from when that is its parent (the server's `IpInternationalFilingDate`): a PCT application (the
 * national and the regional phase) or a European patent (the validation and the unitary patent).
 */
export type IpFilingDateSource = 'pct' | 'european';

/** The source as a sentence names it. */
export const IP_DATE_SOURCE_NAMES: Readonly<Record<IpFilingDateSource, string>> = {
  pct: 'the PCT application',
  european: 'the European patent',
};

/** `sprk_ipfilingtype_ref.sprk_route` -> the source (the server's `OriginOf`). */
const SOURCE_OF_ROUTE = new Map<unknown, IpFilingDateSource>([
  [659490002, 'pct'],
  [659490004, 'pct'],
  [659490005, 'european'],
  [659490006, 'european'],
]);

/** Where the filing date of a right on this route comes from; `null` when it is the right's own. */
export function ipFilingDateSource(route: unknown): IpFilingDateSource | null {
  return SOURCE_OF_ROUTE.get(route) ?? null;
}

/** The filing type codes of each source (the server's `PctApplicationCode` and `EuropeanPatentCodes`). */
const SOURCE_CODES: Readonly<Record<IpFilingDateSource, readonly unknown[]>> = {
  pct: ['WO-PAT-PCT'],
  european: ['EP-PAT-APP', 'EP-PAT-EPCT', 'EP-PAT-DIV'],
};

/** The creating Action codes the server maps to a base date (`IpCreatingActionRaiser.FilingCode`, `NationalPhaseEntryCode`). */
const FILING_ACTION_CODE = 'ASSET.FILING.RECORDED';
const NATIONAL_PHASE_ENTRY_ACTION_CODE = 'ASSET.NATIONAL_PHASE_ENTRY.RECORDED';

/**
 * The base date a filing type's creating Action code needs: the same map as the server's `BaseDateColumnOf`. `null` for `NONE` (no
 * date), and for an empty, missing or unknown code (the server refuses those itself; the wizard asks for no date and shows
 * that refusal).
 */
export function baseDateOfCreatingActionCode(code: string | null | undefined): IpBaseDate | null {
  switch (code?.trim()) {
    case FILING_ACTION_CODE:
      return IP_BASE_DATE_COLUMNS.filing;
    case NATIONAL_PHASE_ENTRY_ACTION_CODE:
      return IP_BASE_DATE_COLUMNS.nationalPhaseEntry;
    default:
      return null;
  }
}

/** Dataverse stores no date before this; the server refuses an earlier base date (`IpBaseDateChange.EarliestDataverseDate`). */
export const EARLIEST_DATAVERSE_DATE = '1753-01-01';

/** An office a picker offers (`GET /api/ip/lookups/offices`). */
export interface IIpOffice {
  id: string;
  /** ST.3 code, e.g. `US`, `EP`, `WO`. */
  code: string;
  name?: string;
}

/** The filing type's parent rule (`GET /api/ip/lookups/filing-types`). */
export type IpParentRule = 'none' | 'optional' | 'required';

/** A filing type valid for the chosen type and office. */
export interface IIpFilingTypeOption {
  id: string;
  code: string;
  name: string;
  parentRule: IpParentRule;
  /** The parent must sit at the same office as the right. */
  parentSameOffice: boolean;
}

/** A right the filing type allows as parent (`GET /api/ip/lookups/allowed-parents`). Numbers only, never the title. */
export interface IIpParentOption {
  id: string;
  referenceNumber?: string;
  applicationNumber?: string;
  filingTypeCode?: string;
}

/** A stage of the right's IP type (reference data). */
export interface IIpStageOption {
  id: string;
  code: string;
  name: string;
  lifecycle: number;
  order: number;
}

/** A BFF refusal or failure, carrying the BFF's own message (ProblemDetails `detail`) and its stable reason code. */
export class IpRightApiError extends Error {
  readonly status: number;
  readonly reasonCode?: string;

  constructor(message: string, status: number, reasonCode?: string) {
    super(message);
    this.name = 'IpRightApiError';
    this.status = status;
    this.reasonCode = reasonCode;
  }
}

// ---------------------------------------------------------------------------
// Request helpers
// ---------------------------------------------------------------------------

function joinUrl(bffBaseUrl: string, path: string): string {
  return `${bffBaseUrl.replace(/\/+$/, '')}${path}`;
}

function reasonCodeOf(problem: Record<string, unknown> | null | undefined): string | undefined {
  const code = problem?.['reasonCode'] ?? problem?.['errorCode'];
  return typeof code === 'string' ? code : undefined;
}

/** A returned non-2xx as an {@link IpRightApiError}. */
async function failureOf(response: Response, fallback: string): Promise<IpRightApiError> {
  // An unreadable body, or one that is not JSON (it could carry anything): say nothing of it; the status alone.
  const problem = await response
    .text()
    .then(raw => JSON.parse(raw) as Record<string, unknown> | null)
    .catch(() => null);
  const detail =
    (typeof problem?.['detail'] === 'string' && problem['detail']) ||
    (typeof problem?.['title'] === 'string' && problem['title']) ||
    undefined;
  return new IpRightApiError(
    detail ?? `${fallback} (HTTP ${response.status}).`,
    response.status,
    reasonCodeOf(problem)
  );
}

/** The error a throwing fetch gave, as an {@link IpRightApiError}; anything that is not an HTTP failure is rethrown as it is. */
export function asIpRightApiError(err: unknown): unknown {
  if (err instanceof IpRightApiError) return err;
  if (err instanceof ChildRecordWriteError) return new IpRightApiError(err.message, err.status, err.reasonCode);
  if (isApiError(err)) return new IpRightApiError(err.message, err.status, reasonCodeOf(problemOf(err)));
  return err;
}

async function getItems<T>(
  authenticatedFetch: ResponseFetchFn,
  bffBaseUrl: string,
  path: string,
  query: Record<string, string | undefined>,
  parse: (row: Record<string, unknown>) => T | null,
  fallback: string
): Promise<T[]> {
  const params = new URLSearchParams();
  for (const [key, value] of Object.entries(query)) {
    if (value !== undefined && value !== '') params.set(key, value);
  }
  let response: Response;
  try {
    response = await authenticatedFetch(joinUrl(bffBaseUrl, `${path}?${params.toString()}`), {
      method: 'GET',
      headers: { Accept: 'application/json' },
    });
  } catch (err) {
    throw asIpRightApiError(err);
  }
  if (!response.ok) throw await failureOf(response, fallback);

  const body = (await response.json().catch(() => null)) as { items?: unknown } | null;
  if (!body || !Array.isArray(body.items)) {
    // A list is never guessed: an answer that is not a list is a failure, not an empty picker.
    throw new IpRightApiError(`${fallback}: the answer was not a list.`, response.status);
  }
  const items: T[] = [];
  for (const row of body.items) {
    if (typeof row !== 'object' || row === null) continue;
    const parsed = parse(row as Record<string, unknown>);
    if (parsed) items.push(parsed);
  }
  return items;
}

function text(value: unknown): string | undefined {
  return typeof value === 'string' && value.length > 0 ? value : undefined;
}

// ---------------------------------------------------------------------------
// Lookups (BFF, task 028) — all GET; the filing type, office and family ids are the only things sent
// ---------------------------------------------------------------------------

/** The offices where a filing type of the IP type is valid. */
export function fetchIpOffices(
  authenticatedFetch: ResponseFetchFn,
  bffBaseUrl: string,
  ipType: number
): Promise<IIpOffice[]> {
  return getItems(
    authenticatedFetch,
    bffBaseUrl,
    '/api/ip/lookups/offices',
    { ipType: String(ipType) },
    row => {
      const id = text(row['id']);
      const code = text(row['code']);
      return id && code ? { id: cleanGuid(id), code, name: text(row['name']) } : null;
    },
    'The offices could not be loaded'
  );
}

/** The filing types valid for the IP type at the office (the firm's names applied, hidden ones left out). */
export function fetchIpFilingTypes(
  authenticatedFetch: ResponseFetchFn,
  bffBaseUrl: string,
  ipType: number,
  officeCode: string
): Promise<IIpFilingTypeOption[]> {
  return getItems(
    authenticatedFetch,
    bffBaseUrl,
    '/api/ip/lookups/filing-types',
    { ipType: String(ipType), office: officeCode },
    row => {
      const id = text(row['id']);
      const code = text(row['code']);
      if (!id || !code) return null;
      const rule = row['parentRule'];
      return {
        id: cleanGuid(id),
        code,
        name: text(row['name']) ?? code,
        // An unknown rule word is treated as the strictest: the parent is then asked for, never silently skipped.
        parentRule: rule === 'none' || rule === 'optional' || rule === 'required' ? rule : 'required',
        parentSameOffice: row['parentSameOffice'] === true,
      };
    },
    'The filing types could not be loaded'
  );
}

/** The family's rights the filing type allows as a parent (`office` is sent when the rule says the parent shares the office). */
export function fetchIpAllowedParents(
  authenticatedFetch: ResponseFetchFn,
  bffBaseUrl: string,
  filingTypeCode: string,
  familyId: string,
  officeCode?: string
): Promise<IIpParentOption[]> {
  return getItems(
    authenticatedFetch,
    bffBaseUrl,
    '/api/ip/lookups/allowed-parents',
    { filingType: filingTypeCode, familyId: cleanGuid(familyId), office: officeCode },
    row => {
      const id = text(row['id']);
      return id
        ? {
            id: cleanGuid(id),
            referenceNumber: text(row['referenceNumber']),
            applicationNumber: text(row['applicationNumber']),
            filingTypeCode: text(row['filingTypeCode']),
          }
        : null;
    },
    'The parent rights could not be loaded'
  );
}

/** How a parent is shown in its picker: its numbers (the title is never returned), then the filing type. */
export function describeIpParent(parent: IIpParentOption): string {
  const numbers = [parent.referenceNumber, parent.applicationNumber].filter((n): n is string => !!n);
  const head = numbers.length > 0 ? numbers.join(' · ') : 'Right without a number';
  return parent.filingTypeCode ? `${head} (${parent.filingTypeCode})` : head;
}

// ---------------------------------------------------------------------------
// Stages (a reference-table read as the caller)
// ---------------------------------------------------------------------------

/**
 * The stages a new right of the IP type may start in: the live stages that do not close the right. A close needs a reason and a
 * non-routine one is a Decision (task 023), so the wizard never offers a Closed stage; the stage route closes a right.
 * Lowest `sprk_order` first.
 */
export async function fetchIpStages(dataService: IDataService, ipType: number): Promise<IIpStageOption[]> {
  const result = await dataService.retrieveMultipleRecords(
    'sprk_ipstage_ref',
    `?$select=sprk_ipstage_refid,sprk_code,sprk_name,sprk_lifecycle,sprk_order&$filter=statecode eq 0 and sprk_iptype eq ${Number(ipType)}&$orderby=sprk_order asc`
  );
  const stages: IIpStageOption[] = [];
  for (const row of result.entities) {
    const id = text(row['sprk_ipstage_refid']);
    const name = text(row['sprk_name']);
    const lifecycle = row['sprk_lifecycle'];
    if (!id || !name || typeof lifecycle !== 'number') continue;
    if (lifecycle === IP_LIFECYCLE.Closed) continue;
    stages.push({
      id: cleanGuid(id),
      code: text(row['sprk_code']) ?? '',
      name,
      lifecycle,
      order: typeof row['sprk_order'] === 'number' ? (row['sprk_order'] as number) : 0,
    });
  }
  return stages.sort((a, b) => a.order - b.order);
}

/**
 * A stage whose lifecycle is ACTIVE: neither Planned nor Closed (the server's `IpBaseDateRule.IsActive`). A create into an active
 * stage needs the filing type's base date (400 `ip_base_date_required` without it).
 */
export function isActiveIpLifecycle(lifecycle: number): boolean {
  return lifecycle !== IP_LIFECYCLE.Planned && lifecycle !== IP_LIFECYCLE.Closed;
}

/** What decides the dates a filing type asks for. */
export interface IIpFilingTypeDates {
  /** The creating Action code; `null` when the row has none. */
  actionCode: string | null;
  /** Where the filing date of its rights comes from ({@link ipFilingDateSource}); `null` when it is their own. */
  source: IpFilingDateSource | null;
}

/**
 * The filing type's creating Action code (`sprk_creatingactioncode`) and where its route takes the filing date from, read as the caller:
 * the `filing-types` lookup returns neither, and the server reads the same columns the same way for its checks. A failed read rejects
 * (the caller shows it and does not guess a date).
 */
export async function fetchIpFilingTypeDates(
  dataService: IDataService,
  filingTypeId: string
): Promise<IIpFilingTypeDates> {
  // An id that is not exactly one GUID sends nothing (it could carry a path into the read); the caller shows this and blocks Create.
  const id = bareGuidOrEmpty(filingTypeId);
  if (!id) throw new IpRightApiError('The filing type is not one the wizard can read.', 0);
  const row = await dataService.retrieveRecord(
    'sprk_ipfilingtype_ref',
    id,
    '?$select=sprk_creatingactioncode,sprk_route'
  );
  return { actionCode: text(row['sprk_creatingactioncode']) ?? null, source: ipFilingDateSource(row['sprk_route']) };
}

/**
 * The filing date a right takes from its parent, `yyyy-MM-dd`, read as the caller: the parent's own, when the parent is a right of the
 * `source`. `null` for every other parent and for one that can't be read: that answer says nothing more, and the server decides.
 */
export async function readIpParentFilingDate(
  dataService: IDataService,
  parentId: string,
  source: IpFilingDateSource
): Promise<string | null> {
  const id = bareGuidOrEmpty(parentId);
  if (!id) return null;
  try {
    const parent = await dataService.retrieveRecord(
      'sprk_ipright',
      id,
      '?$select=sprk_filingdate,_sprk_filingtypeid_value'
    );
    const date = (text(parent['sprk_filingdate']) ?? '').slice(0, 10);
    const filingTypeId = bareGuidOrEmpty(text(parent['_sprk_filingtypeid_value']) ?? '');
    if (!isDateOnlyString(date) || !filingTypeId) return null;
    const filingType = await dataService.retrieveRecord('sprk_ipfilingtype_ref', filingTypeId, '?$select=sprk_code');
    return SOURCE_CODES[source].includes(filingType['sprk_code']) ? date : null;
  } catch {
    return null;
  }
}

/** The stage a new right starts in unless the user chooses another: the first one in order (Draft, a Planned stage). */
export function defaultIpStage(stages: readonly IIpStageOption[]): IIpStageOption | undefined {
  return stages[0];
}

// ---------------------------------------------------------------------------
// The create (BFF)
// ---------------------------------------------------------------------------

/** What the wizard collected. Every id is bare lowercase (ADR-044). */
export interface IIpRightCreateInput {
  ipType: number;
  name: string;
  officeId: string;
  filingTypeId: string;
  stageId: string;
  /** Empty = a new family (the BFF makes the one-member family in the same call). */
  familyId: string;
  /** Empty = no parent. */
  parentId: string;
  /** Empty = no matter (FR-28: a right works with and without one). */
  matterId: string;
  applicationNumber: string;
  /**
   * The base date a filing type in an ACTIVE stage needs, `yyyy-MM-dd` (the Date Only format the child-record create takes).
   * Absent = none is sent (Planned, no stage, or a `NONE` code).
   */
  baseDate?: { column: IpBaseDateColumn; value: string };
  /**
   * The filing date a person entered for a right that takes it from its parent, `yyyy-MM-dd`. Absent = none is sent (the server takes
   * the date of the PCT application or European patent).
   */
  internationalFilingDate?: string;
}

/**
 * The Web API payload of the create. Property names are the lowercase logical names; only the lookup binds carry the schema
 * casing (`sprk_FamilyId@odata.bind`). Optional parts are left out, never sent empty: no family key = a new family, no matter
 * key = a right with no matter.
 */
export function buildIpRightPayload(input: IIpRightCreateInput): Record<string, unknown> {
  const payload: Record<string, unknown> = {
    sprk_name: input.name.trim(),
    sprk_iptype: input.ipType,
    'sprk_OfficeId@odata.bind': `/sprk_countryregion_refs(${cleanGuid(input.officeId)})`,
    'sprk_FilingTypeId@odata.bind': `/sprk_ipfilingtype_refs(${cleanGuid(input.filingTypeId)})`,
    'sprk_StageId@odata.bind': `/sprk_ipstage_refs(${cleanGuid(input.stageId)})`,
  };
  const applicationNumber = input.applicationNumber.trim();
  if (applicationNumber) payload['sprk_applicationnumber'] = applicationNumber;
  if (input.familyId) payload['sprk_FamilyId@odata.bind'] = `/sprk_ipfamilies(${cleanGuid(input.familyId)})`;
  if (input.parentId) payload['sprk_ParentRightId@odata.bind'] = `/sprk_iprights(${cleanGuid(input.parentId)})`;
  if (input.matterId) payload['sprk_MatterId@odata.bind'] = `/sprk_matters(${cleanGuid(input.matterId)})`;
  if (input.baseDate?.value) payload[input.baseDate.column] = input.baseDate.value;
  if (input.internationalFilingDate) payload['sprk_filingdate'] = input.internationalFilingDate;
  return payload;
}

/** The created right and what the BFF said beside it. */
export interface IIpRightCreateResult {
  rightId: string;
  warnings: string[];
}

/**
 * Creates the right through the BFF (one call; the family too when none is named). Rejects with an {@link IpRightApiError}
 * carrying the BFF's message and reason code: nothing was created.
 */
export async function createIpRight(
  authenticatedFetch: ResponseFetchFn,
  bffBaseUrl: string,
  input: IIpRightCreateInput
): Promise<IIpRightCreateResult> {
  try {
    const { id, warnings } = await createRecordViaBffWithWarnings(
      authenticatedFetch,
      bffBaseUrl,
      'sprk_ipright',
      buildIpRightPayload(input)
    );
    return { rightId: id, warnings };
  } catch (err) {
    throw asIpRightApiError(err);
  }
}

/** What the success screen shows about the new right: its numbers, read back as the caller. Best effort. */
export interface IIpRightSummary {
  referenceNumber?: string;
  familyReferenceNumber?: string;
}

/** Reads the new right's reference number and its family's. A read that fails gives `{}`: the right exists either way. */
export async function readIpRightSummary(dataService: IDataService, rightId: string): Promise<IIpRightSummary> {
  try {
    const right = await dataService.retrieveRecord(
      'sprk_ipright',
      cleanGuid(rightId),
      '?$select=sprk_referencenumber,_sprk_familyid_value'
    );
    const summary: IIpRightSummary = { referenceNumber: text(right['sprk_referencenumber']) };
    const familyId = text(right['_sprk_familyid_value']);
    if (familyId) {
      summary.familyReferenceNumber = await dataService
        .retrieveRecord('sprk_ipfamily', cleanGuid(familyId), '?$select=sprk_referencenumber')
        .then(family => text(family['sprk_referencenumber']))
        // The family number is a nicety on the success screen.
        .catch(() => undefined);
    }
    return summary;
  } catch {
    return {};
  }
}
