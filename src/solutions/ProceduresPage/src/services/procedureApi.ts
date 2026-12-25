/**
 * Procedure API client (ebilling-r1 task 196): every call the Procedures page makes to the BFF, through `authenticatedFetch` (ADR-028).
 *
 * - `/api/finance/procedures/...` (task 081, 116; `ProcedureEndpoints.cs`): read one Procedure, and every Procedure and Procedure Version
 *   write. Each write the page makes is exactly ONE of these calls; the page never writes Dataverse itself (ADR-002). The list of
 *   Procedures is the only read that does not come from here (owner choice A1: `procedureList.ts`, `Xrm.WebApi`, read only).
 * - `GET /api/finance/rulesets/{id}` (task 076): the drafting job's StatusUrl, read while a drafting run is pending (`drafting.ts`).
 * - `GET /api/finance/files/{fileId}/content` (task 090): the bytes of a version's document (owner choice B1).
 * - `/api/finance/ratecards/...` (task 078, #4465; `RateCardImportEndpoints.cs`): the import template, the import of a rate workbook into a
 *   Draft version, and publish / delete of a Draft rate card. Each is one call, like every other write.
 *
 * The `call` / {@link ApiResult} pattern is RuleReview's `ruleSetApi.ts`; the failure shape and `toFailure` are shared with it
 * (`_ebilling-shared/problemFailure.ts`, #2866). `authenticatedFetch` THROWS on any non-2xx (`ApiError`, with the parsed ProblemDetails)
 * and on an exhausted 401 (`AuthError`); it never returns a failed response, so every outcome is decided in one `catch`, through the
 * `@spaarke/auth` guards. Authorization, validation and every lifecycle rule (I-P1..I-P5) live in the server.
 */

import { problemOf, type AuthenticatedFetchFn } from '@spaarke/auth';
import { toFailure, type ApiFailure, type ApiResult } from '../../../_ebilling-shared/problemFailure';

// The failure shape is the e-billing pages' shared one (#2866), re-exported so the page's imports stay where they were.
export {
  CODE_EBILLING_DISABLED,
  REASON_INSUFFICIENT_PRIVILEGE,
  isBillingAdminRefusal,
  isEbillingDisabled,
  toFailure,
} from '../../../_ebilling-shared/problemFailure';
export type { ApiFailure, ApiResult, FieldError } from '../../../_ebilling-shared/problemFailure';

// ─────────────────────────────────────────────────────────────────────────────
// Wire types (ProcedureService.cs / ProcedureEndpoints.cs, camelCase; dates `yyyy-MM-dd`)
// ─────────────────────────────────────────────────────────────────────────────

/** `sprk_proceduretype`, as the server names it. */
export type ProcedureType = 'Guideline' | 'RateCard' | 'BillingInstructions' | 'InternalStandard' | 'Other';
/** `sprk_appliesto`, as the server names it. */
export type ProcedureAppliesTo = 'AllRecords' | 'Firm' | 'AssignedRecordsOnly';

export const PROCEDURE_TYPES: readonly ProcedureType[] = ['Guideline', 'RateCard', 'BillingInstructions', 'InternalStandard', 'Other'];
export const APPLIES_TO: readonly ProcedureAppliesTo[] = ['AllRecords', 'Firm', 'AssignedRecordsOnly'];

export const TYPE_LABEL: Record<string, string> = {
  Guideline: 'Guideline',
  RateCard: 'Rate card',
  BillingInstructions: 'Billing instructions',
  InternalStandard: 'Internal standard',
  Other: 'Other',
};

export const APPLIES_TO_LABEL: Record<string, string> = {
  AllRecords: 'All records',
  Firm: 'Firm',
  AssignedRecordsOnly: 'Assigned records only',
};

export interface ProcedureVersionView {
  id: string;
  versionNumber: number;
  /** `Draft`, `Active`, `Superseded` or `Retired`. */
  status: string;
  effectiveFrom: string | null;
  effectiveTo: string | null;
  previousVersionId: string | null;
  /** B1: the version's one Servable source file, when it has one. Only `GET /procedures/{id}` returns it. */
  fileId?: string | null;
  fileName?: string | null;
  /**
   * ISS-074: true while a drafting run of this version is queued or running, false when neither, null when the server cannot tell.
   * Optional: a server without it reads as unknown (the page falls back to the drafted marker).
   */
  draftingInProgress?: boolean | null;
  /** May the caller upload this version's document. Set on Draft versions only; missing, null or false hides the button (a hint: the route decides). */
  canUploadFile?: boolean | null;
  /** May the caller start drafting this version's rules. Set on Draft versions only; missing, null or false hides the button. */
  canDraft?: boolean | null;
  /**
   * The version's rate cards the caller may read, on a Rate card Procedure (#4465; see the Procedure's `rateCardsHidden`). Null or missing on
   * any other Procedure; on a Rate card one it means they could not be read.
   */
  rateCards?: RateCardView[] | null;
}

/** One rate card of a version. */
export interface RateCardView {
  id: string;
  name: string | null;
  /** `Draft` or `Published`. */
  status: string;
  effectiveFrom: string | null;
  effectiveTo: string | null;
}

/** The permission flags a version carries itself (the rest are on the Procedure, {@link ProcedurePermissions}). */
export type VersionPermissionFlag = 'canUploadFile' | 'canDraft';

export interface ProcedureView {
  id: string;
  name: string;
  firmFacingName: string | null;
  type: string;
  appliesTo: string;
  firmId: string | null;
  issuedById: string | null;
  externalContactId: string | null;
  internalContactId: string | null;
  /** `Active` or `Retired`. */
  status: string;
  notes: string | null;
  ruleSetId: string | null;
  versions: ProcedureVersionView[];
  /** True when at least one rate card is left out of the versions' `rateCards` because the caller may not read it (#4465). */
  rateCardsHidden?: boolean | null;
  /** The caller's write permissions on this Procedure (owner option A). May be null or missing: then every write button is hidden. */
  permissions?: ProcedurePermissions | null;
}

/**
 * Which writes the caller may make on one Procedure, each flag for its write route. A hint for the page only: every route still decides
 * (`BillingAdminAuthorization`). A flag that is missing, null or false hides its button.
 */
export interface ProcedurePermissions {
  canEdit?: boolean | null;
  canAddVersion?: boolean | null;
  canChangeVersion?: boolean | null;
  canPublish?: boolean | null;
  canRetireVersion?: boolean | null;
  canRetire?: boolean | null;
  /** Import a rate workbook (#4465). */
  canImportRateCards?: boolean | null;
  /** Publish and delete Draft rate cards (#4465). */
  canManageRateCards?: boolean | null;
}

/** `GET /api/finance/procedures/permissions`: whether the caller may create a Procedure (a hint; `POST /procedures` decides). */
export interface ProcedureCreatePermissions {
  canCreate?: boolean | null;
}

/** `ProcedureCreateRequest`. Every id member is optional. */
export interface ProcedureCreateRequest {
  name: string | null;
  firmFacingName: string | null;
  type: string | null;
  appliesTo: string | null;
  firmId: string | null;
  issuedById: string | null;
  externalContactId: string | null;
  internalContactId: string | null;
  notes: string | null;
}

/** `ProcedureUpdateRequest`: a null member is left as it is; `clearFirm` removes the firm. */
export interface ProcedureUpdateRequest extends ProcedureCreateRequest {
  clearFirm: boolean;
}

export interface VersionDates {
  effectiveFrom: string | null;
  effectiveTo: string | null;
}

export interface VersionDatesChange extends VersionDates {
  clearEffectiveTo: boolean;
}

export interface ProcedureVersionCreated {
  version: ProcedureVersionView;
  copiedFromVersionId: string | null;
  rulesCopied: number;
}

export interface PublishedRuleVersion {
  policyId: string;
  versionId: string;
  versionNumber: number;
  supersededVersionId: string | null;
}

export interface ProcedureVersionPublished {
  version: ProcedureVersionView;
  supersededVersionId: string | null;
  rules: PublishedRuleVersion[];
  rulesRejected: number;
}

export interface ProcedureRetirePreview {
  warning: string;
  affectedText: string | null;
  visibleOpenInvoices: number | null;
}

export interface ProcedureRetired {
  procedureId: string;
  status: string;
  rulesSwitchedOff: number;
  closeComplete: boolean;
  affectedText: string | null;
  visibleOpenInvoices: number | null;
  message: string | null;
}

export interface ProcedureVersionDraftAccepted {
  procedureVersionId: string;
  ruleSetId: string;
  jobId: string;
  /** The Procedure's rule set read (`/api/finance/rulesets/{id}`). */
  statusUrl: string;
}

export interface ProcedureVersionFileStored {
  procedureVersionId: string;
  fileId: string;
}

/** `201` of the rate workbook import. */
export interface RateCardImported {
  rateCardId: string;
  sourceFileId: string;
  status: string;
  rateCount: number;
  timekeepersCreated: number;
  timekeepersReused: number;
}

export interface RateCardPublished {
  rateCardId: string;
  status: string;
  timekeepersApproved: number;
}

/** One problem of a refused workbook (400 `ratecard.import_invalid`, `errors[]`). */
export interface RateRowError {
  sheet: string | null;
  row: number | null;
  column: string | null;
  message: string;
}

/**
 * The import's result. Its failure also carries the workbook rows: the shared `toFailure` keeps only the `errors` members the other routes
 * send (policy, rule, field), so the sheet, row and column are read here from the same ProblemDetails.
 */
export type RateImportResult =
  | { ok: true; value: RateCardImported }
  | { ok: false; failure: ApiFailure & { rowErrors: RateRowError[] } };

/** The `errors` of a refused import; `[]` for any other failure. */
export function rowErrorsOf(err: unknown): RateRowError[] {
  const errors = problemOf(err)?.errors;
  if (!Array.isArray(errors)) return [];
  const text = (v: unknown) => (typeof v === 'string' && v.length > 0 ? v : null);
  return errors
    .filter((e): e is Record<string, unknown> => typeof e === 'object' && e !== null)
    .map(e => ({
      sheet: text(e.sheet),
      row: typeof e.row === 'number' ? e.row : null,
      column: text(e.column),
      message: text(e.message) ?? '',
    }))
    .filter(e => e.message !== '' || e.sheet !== null || e.column !== null);
}

/**
 * The part of the rule set read (`RuleSetDetail`, task 076) the page uses while a drafting run is pending. `notConverted` is null until
 * the drafting run of the Procedure's highest-numbered version has finished (the drafted marker); `[]` for a run that left nothing out.
 */
export interface RuleSetRead {
  ruleSet: { id: string; status: string };
  /** Optional on the wire: an absent field reads as "not drafted" (`drafting.ts` `isDraftedRead`), never as done. */
  notConverted?: unknown[] | string | null;
  proposals: { policyId: string; state: string }[];
}

export interface FetchedFile {
  blob: Blob;
}

// ─────────────────────────────────────────────────────────────────────────────
// Failures (one shape for every call)
// ─────────────────────────────────────────────────────────────────────────────

export const CODE_SCOPE_LOCKED = 'procedure.scope_locked';
export const CODE_VERSION_OVERLAP = 'procedure.version_overlap';
export const CODE_PUBLISH_INVALID = 'procedure.publish_invalid';
export const CODE_TOO_MANY_RULES = 'procedure.too_many_rules';
export const CODE_RULESET_MISSING = 'procedure.ruleset_missing';
export const CODE_WRITE_FAILED = 'procedure.write_failed';
export const CODE_VERSION_NOT_DRAFT = 'procedure_version.not_draft';
export const CODE_FILE_TOO_LARGE = 'procedure_version.file_too_large';
export const CODE_SOURCE_MISSING = 'ruleset.source_missing';
export const CODE_ALREADY_DRAFTED = 'ruleset.already_drafted';
export const CODE_DRAFTING_IN_PROGRESS = 'ruleset.drafting_in_progress';
export const CODE_DRAFTING_STATE_UNKNOWN = 'ruleset.drafting_state_unknown';
export const CODE_RATE_IMPORT_FAILED = 'ratecard.import_failed';
/** 503 of a rate import (and a file upload) in an environment without a file store: refused before anything is written. */
export const CODE_FILE_STORE_NOT_CONFIGURED = 'stored_file.store_not_configured';
/** 503 of the version's and a rate card's publish: the published rates could not be read, so nothing was published. */
export const CODES_RATES_UNKNOWN = ['procedure.rates_unknown', 'ratecard.rates_unknown'] as const;

/** One line for a failure: the server's detail, as returned, with its stable code. */
export function describeFailure(f: ApiFailure): string {
  const text = f.detail ?? f.title ?? (f.status ? `The server answered ${f.status}.` : 'The request failed.');
  const code = f.errorCode ?? f.reasonCode;
  return code ? `${text} (${code})` : text;
}

/** A 403 whose rights check the server could not make (#4351): nothing is known about the caller's rights, so it is never a refusal. */
export const isRightsUnanswered = (f: ApiFailure): boolean => f.status === 403 && f.reasonCode === 'sdap.access.error.system_failure';

/**
 * uac-r2 condition 5: a Procedure the caller may not read (403) and one that does not exist (404) look the same on the page, so nothing
 * the page shows tells the two apart. A 403 `system_failure` is neither: the server could not check, so it is a failed load with Retry (#4489).
 */
export const isNotAvailable = (f: ApiFailure): boolean =>
  (f.status === 403 && !isRightsUnanswered(f)) || f.status === 404;

// ─────────────────────────────────────────────────────────────────────────────
// Client
// ─────────────────────────────────────────────────────────────────────────────

export interface ProcedureApi {
  get(procedureId: string): Promise<ApiResult<ProcedureView>>;
  /** `GET /procedures/permissions`: may the caller create a Procedure. */
  createPermissions(): Promise<ApiResult<ProcedureCreatePermissions>>;
  create(request: ProcedureCreateRequest): Promise<ApiResult<ProcedureView>>;
  update(procedureId: string, request: ProcedureUpdateRequest): Promise<ApiResult<ProcedureView>>;
  createVersion(procedureId: string, dates: VersionDates): Promise<ApiResult<ProcedureVersionCreated>>;
  changeDates(procedureId: string, versionId: string, change: VersionDatesChange): Promise<ApiResult<ProcedureVersionView>>;
  putFile(procedureId: string, versionId: string, file: Blob, fileName: string): Promise<ApiResult<ProcedureVersionFileStored>>;
  draft(procedureId: string, versionId: string): Promise<ApiResult<ProcedureVersionDraftAccepted>>;
  /** `effectiveFrom` null: the version's own effective-from. */
  publish(procedureId: string, versionId: string, effectiveFrom: string | null): Promise<ApiResult<ProcedureVersionPublished>>;
  retireVersion(procedureId: string, versionId: string): Promise<ApiResult<ProcedureVersionView>>;
  retirePreview(procedureId: string): Promise<ApiResult<ProcedureRetirePreview>>;
  retire(procedureId: string): Promise<ApiResult<ProcedureRetired>>;
  /** The drafting job's StatusUrl (the rule set read); a StatusUrl that is not a rule set read is replaced by the one built from the id. */
  readRuleSet(ruleSetId: string, statusUrl?: string): Promise<ApiResult<RuleSetRead>>;
  /** The bytes of a version's document, from the content route. */
  fetchFile(fileId: string): Promise<ApiResult<FetchedFile>>;
  /** The rate workbook template (.xlsx). */
  rateCardTemplate(): Promise<ApiResult<FetchedFile>>;
  /** Imports a workbook as a Draft rate card of the version; the workbook becomes the version's document. */
  importRateCard(versionId: string, name: string, file: Blob, fileName: string): Promise<RateImportResult>;
  publishRateCard(rateCardId: string): Promise<ApiResult<RateCardPublished>>;
  /** Deletes a Draft rate card (204, no body). */
  deleteRateCard(rateCardId: string): Promise<ApiResult<void>>;
}

export const PROCEDURES_ROUTE = '/api/finance/procedures';
export const RULESETS_ROUTE = '/api/finance/rulesets';
export const RATECARDS_ROUTE = '/api/finance/ratecards';
export const RATE_TEMPLATE_FILE_NAME = 'rate-card-import-template.xlsx';
const RULESET_READ_PATH = /^\/api\/finance\/rulesets\/[0-9a-fA-F-]{36}$/;

export function createProcedureApi(fetchFn: AuthenticatedFetchFn, bffBaseUrl: string): ProcedureApi {
  const host = bffBaseUrl.replace(/\/+$/, '');
  const base = `${host}${PROCEDURES_ROUTE}`;
  const enc = (id: string) => encodeURIComponent(id.toLowerCase());
  const version = (id: string, vid: string) => `${base}/${enc(id)}/versions/${enc(vid)}`;

  async function call<T>(url: string, init: RequestInit, read: (res: { json(): Promise<unknown>; blob(): Promise<Blob> }) => Promise<T>): Promise<ApiResult<T>> {
    try {
      const res = await fetchFn(url, init);
      return { ok: true, value: await read(res as never) };
    } catch (err) {
      return { ok: false, failure: toFailure(err) };
    }
  }

  const json = <T>(url: string, init: RequestInit) => call<T>(url, init, async res => (await res.json()) as T);
  const GET: RequestInit = { method: 'GET' };
  const POST: RequestInit = { method: 'POST' };
  const body = (method: string, payload: unknown): RequestInit => ({
    method,
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(payload),
  });

  return {
    get: id => json<ProcedureView>(`${base}/${enc(id)}`, GET),
    createPermissions: () => json<ProcedureCreatePermissions>(`${base}/permissions`, GET),
    create: request => json<ProcedureView>(base, body('POST', request)),
    update: (id, request) => json<ProcedureView>(`${base}/${enc(id)}`, body('PATCH', request)),
    createVersion: (id, dates) => json<ProcedureVersionCreated>(`${base}/${enc(id)}/versions`, body('POST', dates)),
    changeDates: (id, vid, change) => json<ProcedureVersionView>(version(id, vid), body('PATCH', change)),

    putFile: (id, vid, file, fileName) => {
      // Multipart: the browser sets the boundary, so no Content-Type header is given here.
      const form = new FormData();
      form.append('file', file, fileName);
      return json<ProcedureVersionFileStored>(`${version(id, vid)}/file`, { method: 'PUT', body: form });
    },

    draft: (id, vid) => json<ProcedureVersionDraftAccepted>(`${version(id, vid)}/draft`, POST),
    publish: (id, vid, effectiveFrom) => json<ProcedureVersionPublished>(`${version(id, vid)}/publish`, body('POST', { effectiveFrom })),
    retireVersion: (id, vid) => json<ProcedureVersionView>(`${version(id, vid)}/retire`, POST),
    retirePreview: id => json<ProcedureRetirePreview>(`${base}/${enc(id)}/retire-preview`, GET),
    retire: id => json<ProcedureRetired>(`${base}/${enc(id)}/retire`, POST),

    readRuleSet: (ruleSetId, statusUrl) => {
      const url = statusUrl && RULESET_READ_PATH.test(statusUrl) ? `${host}${statusUrl}` : `${host}${RULESETS_ROUTE}/${enc(ruleSetId)}`;
      return json<RuleSetRead>(url, GET);
    },

    fetchFile: fileId => call<FetchedFile>(`${host}/api/finance/files/${enc(fileId)}/content`, GET, async res => ({ blob: await res.blob() })),

    rateCardTemplate: () => call<FetchedFile>(`${host}${RATECARDS_ROUTE}/import-template`, GET, async res => ({ blob: await res.blob() })),

    importRateCard: async (versionId, name, file, fileName) => {
      // Multipart: the browser sets the boundary, so no Content-Type header is given here.
      const form = new FormData();
      form.append('file', file, fileName);
      const url = `${host}${RATECARDS_ROUTE}/import?procedureVersionId=${enc(versionId)}&name=${encodeURIComponent(name)}`;
      try {
        const res = await fetchFn(url, { method: 'POST', body: form });
        return { ok: true, value: (await res.json()) as RateCardImported };
      } catch (err) {
        return { ok: false, failure: { ...toFailure(err), rowErrors: rowErrorsOf(err) } };
      }
    },

    publishRateCard: id => json<RateCardPublished>(`${host}${RATECARDS_ROUTE}/${enc(id)}/publish`, POST),
    // 204: there is no body, so none is read.
    deleteRateCard: id => call<void>(`${host}${RATECARDS_ROUTE}/${enc(id)}`, { method: 'DELETE' }, async () => undefined),
  };
}
