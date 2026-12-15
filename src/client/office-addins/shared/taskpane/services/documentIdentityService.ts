import { apiClient, ApiClientError } from '@shared/services';
import type { IHostAdapter } from '@shared/adapters/IHostAdapter';
import { cleanGuid } from '@spaarke/ui-components/guid';
import { ACCESS_SYSTEM_FAILURE_REASON_CODE } from '../utils/errorMessages';
import type { SavedAttachmentCounts, SavedAttachmentFile } from './savedEmailAttachments';

/**
 * documentIdentityService.ts
 *
 * Client-side service for FR-01 (spaarkeai-word-add-in-r1 task 013): resolves the open Word
 * document's URL to the `sprk_document` it came from, via task 012's server-side resolver.
 *
 * Underlying BFF endpoint:
 *
 *   POST /api/documents/resolve-identity
 *   { "documentUrl": "<Office.context.document.url, sent exactly as returned>" }
 *
 * Full contract + rationale: `projects/spaarkeai-word-add-in-r1/notes/012-identity-resolver-decisions.md`.
 * `resolved: false` is a SUCCESSFUL answer, not an error — most `reason` values mean "this is a new
 * document, not a Spaarke one." The one exception (`identity_conflict`) and the indeterminate
 * outcomes (503, and a 403 whose `reasonCode` is `sdap.access.error.system_failure`) must NOT be
 * treated as "new" — doing so is how duplicate `sprk_document` rows get minted. This service
 * encodes all of that in {@link DocumentIdentityOutcome} so callers switch on `.kind` instead of
 * re-deriving the rule from HTTP status codes.
 */

/**
 * The record a resolved document is associated with (mirrors the BFF's `RelatedRecordIdentity`).
 *
 * `name` is kept for backward compatibility (the existing Create-To-Do "regarding" wiring reads it) but is NOT
 * reliable as a display name on its own: it is the record's Dataverse PRIMARY NAME attribute, which for
 * `sprk_matter`/`sprk_project` IS the record's NUMBER (verified live 2026-09-14 — see
 * `projects/spaarkeai-word-add-in-r1/notes/026-slot-scope-decision.md` §3), and for `sprk_invoice`/
 * `sprk_workassignment` is the descriptive name. Task 026's related-record card uses `displayName` and
 * `number` instead — both correctly labeled regardless of entity type.
 */
export interface ResolvedRelatedRecord {
  /** Dataverse logical name, e.g. `sprk_matter`. */
  entityType: string;
  /** Record id, canonicalized bare-lowercase (ADR-044). */
  id: string;
  /** The record's primary name attribute value. See the type doc — NOT always a "name". Kept for back-compat. */
  name: string | null;
  /**
   * The record's DESCRIPTIVE name — always a human-readable name, never a number. Optional (not just
   * nullable) so existing literals built before task 026 — e.g. `{ entityType, id, name }` alone — remain
   * valid; `useRelatedRecord` treats an absent value the same as `null`.
   */
  displayName?: string | null;
  /**
   * The record's NUMBER, e.g. `sprk_matternumber`. Null/absent when the type has none, or none is set yet
   * (a pane-created Matter has no number until the separate numbering project ships).
   */
  number?: string | null;
}

/**
 * Outcome of a document-identity resolution attempt. Every server response AND every failure mode
 * (network, 5xx, 401, unexpected 400) maps to exactly one member — `resolveDocumentIdentity` never
 * throws, so callers can `switch` on `.kind` without a try/catch.
 */
export type DocumentIdentityOutcome =
  | {
      /** The URL resolved to a `sprk_document` the caller may read. */
      kind: 'resolved';
      documentId: string;
      documentName: string;
      fileName: string;
      relatedRecord: ResolvedRelatedRecord | null;
      /**
       * Whether `relatedRecord === null` means "filed to NO record" (true / absent — the server read the document's
       * record slots, as the URL resolution does) or merely "the pane does not know" (`false` — a stamp-only
       * resolution, which carries no record at all — or, task 132, a server answer that says the document IS filed to
       * a record this caller may not see: `relatedRecordWithheld`). Task 111: only a KNOWN-unfiled document is offered "File to
       * record"; an unknown one must never be, or a document already filed (even to a slot the pane cannot read) is
       * filed a second time. A later server-side resolution of the stamp returns a record (or `null` with this
       * absent) and the consumers need no change.
       */
      relatedRecordKnown?: boolean;
      /**
       * Task 141: on the email route only, the names of the saved email's child documents (its saved attachments) the caller
       * may read. An attachment is saved when its file name is one of these, case-insensitive. Absent when nothing can be
       * said (the Word routes, an older server, or a failed read): the pane then shows no saved/unsaved marks.
       */
      savedAttachmentNames?: string[];
      /**
       * Task 145: on the email route, how many saved attachment documents of each name the server lists (case-insensitive
       * keys). Sent with `savedAttachmentNames`; absent from an older server, which leaves the name marks as they were.
       */
      savedAttachmentCounts?: SavedAttachmentCounts;
      /**
       * Task 157c: on the email route, the saved attachment documents behind `savedAttachmentNames`, each with its size
       * when the server knows it (S17: the skip is by name AND size). Absent from an older server.
       */
      savedAttachmentFiles?: SavedAttachmentFile[];
      /**
       * Task 157c: on the email route, the email's Communication (C) id — present only when the caller may read C (157a).
       * With it the pane can offer Change (`PATCH /api/communications/{id}/filing`); without it, no Change.
       */
      communicationId?: string;
      /**
       * Task 157 fix round 1 (D-R1): with `communicationId`, the record C ITSELF is filed to, when the caller may read it
       * (157a's checks). Change and Clear act on this record, never on `relatedRecord` (the .eml's own slot, which can
       * differ). Absent → C is unfiled, or its record is not readable: no Change.
       */
      communicationRecord?: ResolvedRelatedRecord;
      /**
       * Task 157 fix round 2b: with `communicationRecord` only, C's association status (the raw `sprk_associationstatus`
       * value). Absent beside a record → C has no status. The Clear dialog skips its confirm on Resolved and puts this back
       * when a clear fails after the confirm.
       */
      communicationStatus?: number;
    }
  | {
      /**
       * Not a Spaarke document — a normal, expected outcome. Covers `not_cloud_document` (a local
       * file), `not_resolvable` (Graph would not resolve the URL for this caller), and
       * `not_spaarke_document` (the file exists but no `sprk_document` tracks it).
       */
      kind: 'new';
      reason: 'not_cloud_document' | 'not_resolvable' | 'not_spaarke_document';
    }
  | {
      /**
       * A row already holds this file's item id under a different drive. NOT "new" — offering
       * save-as-new would collide with `sprk_graphitemid_uk`.
       */
      kind: 'conflict';
    }
  | {
      /**
       * Could not be determined (Graph/Dataverse outage, or an authorization check that failed
       * closed during a Dataverse outage). NEVER treat as "new".
       */
      kind: 'indeterminate';
      reason: 'unavailable' | 'system_failure';
    }
  | {
      /** The caller may reach the file but may not read the `sprk_document` record. */
      kind: 'denied';
    }
  | {
      /** An unexpected failure (network, 5xx, malformed request). */
      kind: 'error';
      message: string;
    };

/**
 * The Save tab's view of the open document's identity (task 024 / FR-11): `'checking'` while resolution
 * is in flight — Save must wait, because a create in that window could mint a duplicate record — and the
 * settled {@link DocumentIdentityOutcome} afterwards. Call sites use `undefined` for "identity does not
 * apply" (a host without `canGetDocumentUrl`, i.e. Outlook).
 */
export type DocumentIdentityState = 'checking' | DocumentIdentityOutcome;

/** @internal Response shape returned by the BFF resolver. */
interface BffRelatedRecord {
  entityType: string;
  id: string;
  name?: string | null;
  displayName?: string | null;
  number?: string | null;
}

/** @internal Response shape returned by the BFF resolver. */
interface BffDocumentIdentityResponse {
  resolved: boolean;
  documentId?: string | null;
  documentName?: string | null;
  fileName?: string | null;
  relatedRecord?: BffRelatedRecord | null;
  /**
   * Task 132 (review F1): `true` only when the document IS filed to a record (through its communication) that this
   * caller may not see — `relatedRecord` is then null although the document is not unfiled. Absent/null otherwise.
   */
  relatedRecordWithheld?: boolean | null;
  reason?: string | null;
  /** Task 141: email route only — the saved attachments' names the caller may read. Omitted when not determined. */
  savedAttachmentNames?: string[] | null;
  /** Task 145: email route only — saved attachment documents per name (a number each). Omitted with `savedAttachmentNames`. */
  savedAttachmentCounts?: Record<string, unknown> | null;
  /** Task 157c (157a): the saved attachment documents with their sizes. Omitted with `savedAttachmentNames`. */
  savedAttachmentFiles?: unknown;
  /** Task 157c (157a): C's id — on a resolved answer when the caller may read C; on `not_saved` only with the record. */
  communicationId?: string | null;
  /** Task 157c (157a): the record C is filed to, when C and the record are readable (S16); fix round 1 (D-R1): on a resolved answer too. */
  communicationRecord?: BffRelatedRecord | null;
  /** Task 157 fix round 2b: C's `sprk_associationstatus`, sent only with `communicationRecord`; omitted when C has none. */
  communicationStatus?: unknown;
}

/** @internal The one ProblemDetails extension this service reads off a 403 (not in the shared `ApiError` type). */
interface ForbiddenProblemDetails {
  reasonCode?: string;
}

/** `AuthorizationService.cs` denies with this code when Dataverse is down during the authorization check. */
const SYSTEM_FAILURE_REASON_CODE = ACCESS_SYSTEM_FAILURE_REASON_CODE;

const RESOLVE_IDENTITY_ENDPOINT = '/api/documents/resolve-identity';

/** Task 112: the same identity, read by document id (for a document identified only by its stamp). */
const identityByIdEndpoint = (documentId: string): string =>
  `/api/documents/${encodeURIComponent(documentId)}/identity`;

/**
 * A resolved BFF identity response as the pane's outcome. The ONE mapping every identity read goes through — the URL
 * route, the by-id route and the email route — so a rule added here cannot drift between Word and Outlook.
 *
 * Task 132 (review F1): `relatedRecordWithheld` means the document is filed to a record this caller may not see, so a
 * null `relatedRecord` is NOT "filed to nothing". It maps to the existing "record unknown" state
 * (`relatedRecordKnown: false`): the pane says the filing record is not available and never offers "File to record",
 * which would add a second parent. A record that came back always wins over the flag.
 */
function toResolvedOutcome(response: BffDocumentIdentityResponse): DocumentIdentityOutcome {
  const recordWithheld = response.relatedRecordWithheld === true && !response.relatedRecord;
  const files = Array.isArray(response.savedAttachmentNames) ? savedAttachmentFilesOf(response) : undefined;
  const communicationId = communicationIdOf(response);
  // Fix round 1 (D-R1): C's own record only beside C's id (both valid, as on the C-only answer). Fix round 2b: its status
  // only with that record.
  const communication = communicationOnlyOf(response);
  const communicationRecord = communication?.communicationRecord;
  const communicationStatus = communication?.communicationStatus;
  return {
    kind: 'resolved',
    documentId: cleanGuid(response.documentId),
    documentName: response.documentName ?? '',
    fileName: response.fileName ?? '',
    relatedRecord: response.relatedRecord ? relatedRecordOf(response.relatedRecord) : null,
    ...(recordWithheld ? { relatedRecordKnown: false } : {}),
    // Task 141: only a list is kept; anything else is "not determined" (no marks), never "none saved".
    ...(Array.isArray(response.savedAttachmentNames)
      ? { savedAttachmentNames: savedAttachmentNamesOf(response) ?? [] }
      : {}),
    // Task 145: the counts only ever accompany the names; a malformed object is "no counts" (the name marks).
    ...(Array.isArray(response.savedAttachmentNames) && savedAttachmentCountsOf(response)
      ? { savedAttachmentCounts: savedAttachmentCountsOf(response) as SavedAttachmentCounts }
      : {}),
    // Task 157c: only beside the names (both from the same read); absent from an older server.
    ...(files ? { savedAttachmentFiles: files } : {}),
    ...(communicationId ? { communicationId } : {}),
    ...(communicationRecord ? { communicationRecord } : {}),
    ...(communicationStatus !== undefined ? { communicationStatus } : {}),
  };
}

/** A BFF record as the pane's record, its id canonical (ADR-044). */
function relatedRecordOf(record: BffRelatedRecord): ResolvedRelatedRecord {
  return {
    entityType: record.entityType,
    id: cleanGuid(record.id),
    name: record.name ?? null,
    displayName: record.displayName ?? null,
    number: record.number ?? null,
  };
}

const GUID_PATTERN = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

/** Task 157c: the answer's `communicationId`, canonical; `undefined` when absent or not a GUID (nothing to PATCH). */
function communicationIdOf(response: BffDocumentIdentityResponse): string | undefined {
  const id = typeof response.communicationId === 'string' ? cleanGuid(response.communicationId) : '';
  return GUID_PATTERN.test(id) ? id : undefined;
}

/**
 * Task 157c: the answer's `savedAttachmentFiles` — entries with a non-blank name; a size only when it is a non-negative
 * finite number (otherwise "no size", and the pane keeps the name rule for that name). `undefined` when absent / not a list.
 */
function savedAttachmentFilesOf(response: BffDocumentIdentityResponse): SavedAttachmentFile[] | undefined {
  const raw = response.savedAttachmentFiles;
  if (!Array.isArray(raw)) return undefined;
  const files: SavedAttachmentFile[] = [];
  for (const entry of raw as unknown[]) {
    const { name, size } = (entry ?? {}) as { name?: unknown; size?: unknown };
    if (typeof name !== 'string' || name.trim() === '') continue;
    files.push(
      typeof size === 'number' && Number.isFinite(size) && size >= 0 ? { name, size: Math.floor(size) } : { name }
    );
  }
  return files;
}

/**
 * Task 157c: the C-only answer of a `not_saved` response — C's id AND the record it is filed to, or `undefined` unless
 * both came (157a sends both or neither; the byte-identical refusal sends neither). Fix round 2b: with them, C's status
 * when the answer carries an integer one (absent → C has no status).
 */
function communicationOnlyOf(
  response: BffDocumentIdentityResponse
): { communicationId: string; communicationRecord: ResolvedRelatedRecord; communicationStatus?: number } | undefined {
  const communicationId = communicationIdOf(response);
  const record = response.communicationRecord;
  if (!communicationId || !record || typeof record.entityType !== 'string' || !cleanGuid(record.id)) return undefined;
  const status = response.communicationStatus;
  return {
    communicationId,
    communicationRecord: relatedRecordOf(record),
    ...(typeof status === 'number' && Number.isInteger(status) ? { communicationStatus: status } : {}),
  };
}

function isAbsoluteUrl(url: string): boolean {
  try {
    // Constructing a URL is the standard-library way to validate absoluteness; a relative or
    // malformed string throws.
    new URL(url);
    return true;
  } catch {
    return false;
  }
}

function asNewReason(
  reason: string | null | undefined
): 'not_cloud_document' | 'not_resolvable' | 'not_spaarke_document' {
  if (reason === 'not_cloud_document' || reason === 'not_resolvable' || reason === 'not_spaarke_document') {
    return reason;
  }
  // An unrecognized reason still means "resolved: false" from a server that documents `reason` as
  // the only non-conflict values — fall back to the safest classification (new document) rather
  // than surface an error for a shape this client doesn't yet know about.
  return 'not_resolvable';
}

/**
 * Resolve an open Word document's URL to the `sprk_document` it came from.
 *
 * @param documentUrl `Office.context.document.url`, sent EXACTLY as returned — no client-side
 * reshaping (Spike-1 verified Word web and Word desktop return byte-identical raw-space paths that
 * resolve). When empty, whitespace, or not an absolute URL (an unsaved document, per task 012's
 * notes §2 rule 3), resolves to `{ kind: 'new', reason: 'not_cloud_document' }` WITHOUT a network
 * call — the server would answer 400 `document_url_required` for the same input.
 */
export async function resolveDocumentIdentity(
  documentUrl: string | null | undefined
): Promise<DocumentIdentityOutcome> {
  const trimmed = documentUrl?.trim();
  if (!trimmed || !isAbsoluteUrl(trimmed)) {
    return { kind: 'new', reason: 'not_cloud_document' };
  }

  try {
    const response = await apiClient.post<BffDocumentIdentityResponse>(RESOLVE_IDENTITY_ENDPOINT, {
      documentUrl: trimmed,
    });

    if (response.resolved) {
      return toResolvedOutcome(response);
    }

    if (response.reason === 'identity_conflict') {
      return { kind: 'conflict' };
    }

    return { kind: 'new', reason: asNewReason(response.reason) };
  } catch (err) {
    if (err instanceof ApiClientError) {
      const status = err.error.status;

      if (status === 503) {
        return { kind: 'indeterminate', reason: 'unavailable' };
      }

      if (status === 403) {
        const reasonCode = (err.error as ForbiddenProblemDetails).reasonCode;
        return reasonCode === SYSTEM_FAILURE_REASON_CODE
          ? { kind: 'indeterminate', reason: 'system_failure' }
          : { kind: 'denied' };
      }

      return { kind: 'error', message: err.message };
    }

    return {
      kind: 'error',
      message: err instanceof Error ? err.message : 'Document identity resolution failed.',
    };
  }
}

/**
 * Apply the owner's binding identity precedence (spaarkeai-word-add-in-r1 task 051, 2026-09-17
 * owner-decisions block — supersedes task 014's POML step 5, "prefer the stamp"):
 *
 * 1. A cloud URL that RESOLVES (this `urlOutcome.kind === 'resolved'`) WINS.
 * 2. The stamp is used only when 012 could not attach the document to a URL at all —
 *    `urlOutcome.kind === 'new'`, whose only three reasons are `not_cloud_document` /
 *    `not_resolvable` / `not_spaarke_document`.
 * 3. A resolved URL whose id DISAGREES with the stamp is `identity_conflict`.
 *
 * Stamp-first has a documented data-loss case (014 §9): a Spaarke document copied into SPE through
 * a non-stamping path carries its SOURCE's stamp X while its URL resolves to row W, so a
 * stamp-preferred default version save would write W's content into X's file.
 *
 * `identity_conflict` reuses the EXISTING `'conflict'` outcome kind rather than adding a new one
 * (root CLAUDE.md §11: extend, don't duplicate) — this is not a stretch: the server's OWN
 * `resolve-identity` response already uses the literal reason string `'identity_conflict'` for the
 * different-drive-same-item case this file maps to `kind: 'conflict'` above, and `SaveModeSection`
 * already renders `'conflict'` as "Save disabled, no save-as-new offered, ask an admin" — exactly
 * the owner's required treatment here too ("no default save target ... never a silent choice
 * between them"). The two conflict CAUSES differ, but the correct user-facing behavior — stop,
 * don't guess — is identical, so one kind correctly serves both.
 *
 * NEVER calls the network. **A stamp is a hint, never an authorization** (014 §3): a stamp-only
 * match below resolves to `'resolved'` with an EMPTY `documentName`/`fileName` and no
 * `relatedRecord` — nothing here can honestly know them without either a Graph round-trip
 * (forbidden: AC1 requires none) or a new BFF endpoint (out of this task's scope; the server half is
 * task 014's, already shipped). The actual authorization is enforced exactly where the URL-resolved
 * path already relies on it — the version-save endpoint's `OfficeVersionSaveAuthorizationFilter`, at
 * the moment of the save itself. `SaveModeSection.resolveSaveMode` already degrades a null
 * `documentLabel` to "the existing document", and `useRelatedRecord` already treats a `null`
 * `relatedRecord` as `'unassociated'` — both pre-existing, unmodified by this function.
 *
 * A pure function (no Office.js, no network, no React) — independently unit-testable, mirroring
 * {@link applyDocumentIdentityOutcome}'s shape.
 *
 * @param urlOutcome The outcome of {@link resolveDocumentIdentity} (or the local `not_cloud_document`
 * short-circuit for a document with no URL at all).
 * @param stampDocumentId The raw id `IHostAdapter.readDocumentStamp()` returned, or `null` for every
 * one of its own failure modes (absent, unsupported, unparseable, disagreeing parts).
 */
/**
 * Task 112 (owner UAT round 11, item 4): completes a STAMP-ONLY resolution (record unknown — see
 * {@link applyStampPrecedence}) from the server: `GET /api/documents/{id}/identity`, behind the same
 * document read authorization as resolve-identity, returns the document's names and its related record. The
 * outcome is then an ordinary, fully-known resolved identity (filed card or the filing picker).
 *
 * Any other outcome is returned unchanged. Every failure (403 — which is also what an unknown id answers — 404,
 * 503, network) keeps the stamp-only outcome as it was: the record stays UNKNOWN, so the pane never offers to
 * file a document whose record it could not read. Never throws.
 */
export async function completeStampIdentity(outcome: DocumentIdentityOutcome): Promise<DocumentIdentityOutcome> {
  if (outcome.kind !== 'resolved' || outcome.relatedRecordKnown !== false || !outcome.documentId) {
    return outcome;
  }
  try {
    const response = await apiClient.get<BffDocumentIdentityResponse>(identityByIdEndpoint(outcome.documentId));
    if (!response.resolved) return outcome;
    const verified = toResolvedOutcome(response);
    // The server answered for the stamped id; a different id would mean a mismatched answer — keep the stamp's.
    return verified.kind === 'resolved' && verified.documentId === outcome.documentId ? verified : outcome;
  } catch {
    return outcome;
  }
}

/** Task 120: the saved-email lookup (`POST /api/documents/resolve-email-identity`). */
const RESOLVE_EMAIL_IDENTITY_ENDPOINT = '/api/documents/resolve-email-identity';

/**
 * Task 120 (owner UAT round 12 O6): is the email open in Outlook already saved to Spaarke? Asks
 * `POST /api/documents/resolve-email-identity` with the email's two keys (see `EmailIdentityKeys`) and returns the
 * saved `.eml` document's identity — the SAME resolved outcome resolve-identity produces, so the Save tab's green box,
 * the "Filed to" card and the filing picker (task 111) work on it unchanged.
 *
 * Returns `null` for EVERY other answer — not saved (200 `not_saved`), 403 (the newest saved copy is not the caller's
 * to read), 503, 400, network: the pane then shows its ordinary save form, exactly as before this lookup existed. An
 * email has no duplicate-row hazard to guard (saving it again is allowed), so unlike a Word document an undetermined
 * answer never blocks Save. Never throws. Keys are sent in the body, never in a URL.
 */
export async function resolveEmailIdentity(
  keys: { internetMessageId: string; exchangeItemId: string | null } | null | undefined,
  /**
   * Task 143: called (before the promise settles) with the `not_saved` answer's `savedAttachmentNames` — the email's
   * attachments saved on their own — only when the email is not saved and the server sent the field. Task 145: the second
   * argument is their per-name counts, present only when the server sent those too.
   */
  onUnsavedEmailSavedAttachmentNames?: (
    names: string[] | undefined,
    counts?: SavedAttachmentCounts,
    extras?: UnsavedEmailAnswerExtras
  ) => void
): Promise<DocumentIdentityOutcome | null> {
  const answer = await resolveEmailIdentityAnswer(keys);
  // Task 157c: the third argument carries what 157a added (sizes, the C-only answer); it is passed only when there is
  // any, so an older server's answer reaches the callback exactly as before. A C-only answer with no saved attachment
  // names also calls it, with the names `undefined` ("not determined" — never an empty "none saved").
  const extras: UnsavedEmailAnswerExtras = {
    ...(answer.savedAttachmentFiles ? { savedAttachmentFiles: answer.savedAttachmentFiles } : {}),
    ...(answer.communicationId && answer.communicationRecord
      ? {
          communicationId: answer.communicationId,
          communicationRecord: answer.communicationRecord,
          // Fix round 2b: C's status, only with its record.
          ...(answer.communicationStatus !== undefined ? { communicationStatus: answer.communicationStatus } : {}),
        }
      : {}),
  };
  const hasExtras = Object.keys(extras).length > 0;
  if (!answer.identity && (answer.savedAttachmentNames || extras.communicationRecord)) {
    if (hasExtras) {
      onUnsavedEmailSavedAttachmentNames?.(answer.savedAttachmentNames, answer.savedAttachmentCounts, extras);
    } else if (answer.savedAttachmentCounts) {
      onUnsavedEmailSavedAttachmentNames?.(answer.savedAttachmentNames, answer.savedAttachmentCounts);
    } else {
      onUnsavedEmailSavedAttachmentNames?.(answer.savedAttachmentNames);
    }
  }
  return answer.identity;
}

/** Task 157c: what a `not_saved` answer adds beyond the standalone names and counts (see {@link EmailIdentityAnswer}). */
export interface UnsavedEmailAnswerExtras {
  savedAttachmentFiles?: SavedAttachmentFile[];
  /** With `communicationRecord`: the C-only answer ("This email is in Spaarke, filed to {record}"). */
  communicationId?: string;
  communicationRecord?: ResolvedRelatedRecord;
  /** Fix round 2b: with `communicationRecord` only, C's association status; absent → C has no status. */
  communicationStatus?: number;
}

/**
 * Task 143: the email lookup's whole answer. `identity` is exactly {@link resolveEmailIdentity}'s result. When the email is
 * NOT saved (`identity` null), `savedAttachmentNames` are the names of its attachments saved on their own (no `.eml`) that
 * the caller may read — present only when the server sent the field. Absent means nothing can be said (an older server,
 * a read fault, a failed lookup): the pane then marks no attachment saved or unsaved (task 141's rule). Never throws.
 */
export interface EmailIdentityAnswer {
  identity: DocumentIdentityOutcome | null;
  savedAttachmentNames?: string[];
  /** Task 145: the per-name counts of those attachments, when the server sent them with the names. */
  savedAttachmentCounts?: SavedAttachmentCounts;
  /** Task 157c: those attachments with their sizes, when the server sent them with the names. */
  savedAttachmentFiles?: SavedAttachmentFile[];
  /**
   * Task 157c (157a, R11): the C-only answer — the email has no readable `.eml`, but its Communication exists, is filed, and
   * the caller may read it and its record. Both or neither; never with an identity.
   */
  communicationId?: string;
  communicationRecord?: ResolvedRelatedRecord;
  /** Fix round 2b: with `communicationRecord` only, C's association status; absent → C has no status. */
  communicationStatus?: number;
}

/** The `savedAttachmentNames` list of a response, the same filter as {@link toResolvedOutcome}; undefined when absent. */
function savedAttachmentNamesOf(response: BffDocumentIdentityResponse): string[] | undefined {
  return Array.isArray(response.savedAttachmentNames)
    ? response.savedAttachmentNames.filter((name): name is string => typeof name === 'string' && name.trim() !== '')
    : undefined;
}

/**
 * Task 145: the `savedAttachmentCounts` map of a response — its non-negative finite numbers by name; `undefined` when the
 * field is absent, not an object, or holds no usable entry (then the pane keeps the name marks).
 */
function savedAttachmentCountsOf(response: BffDocumentIdentityResponse): SavedAttachmentCounts | undefined {
  const raw = response.savedAttachmentCounts;
  if (!raw || typeof raw !== 'object' || Array.isArray(raw)) return undefined;
  const counts: Record<string, number> = {};
  for (const [name, count] of Object.entries(raw)) {
    if (name.trim() !== '' && typeof count === 'number' && Number.isFinite(count) && count >= 0) {
      counts[name] = Math.floor(count);
    }
  }
  return Object.keys(counts).length > 0 ? counts : undefined;
}

/** Task 143: {@link resolveEmailIdentity}, also returning the names a `not_saved` answer carries. */
export async function resolveEmailIdentityAnswer(
  keys: { internetMessageId: string; exchangeItemId: string | null } | null | undefined
): Promise<EmailIdentityAnswer> {
  const internetMessageId = keys?.internetMessageId?.trim();
  if (!internetMessageId) {
    return { identity: null };
  }
  try {
    const response = await apiClient.post<BffDocumentIdentityResponse>(RESOLVE_EMAIL_IDENTITY_ENDPOINT, {
      internetMessageId,
      ...(keys?.exchangeItemId ? { exchangeItemId: keys.exchangeItemId } : {}),
    });
    if (!response.resolved || !cleanGuid(response.documentId)) {
      const names = response.resolved ? undefined : savedAttachmentNamesOf(response);
      const counts = names ? savedAttachmentCountsOf(response) : undefined;
      const files = names ? savedAttachmentFilesOf(response) : undefined;
      const communication = response.resolved ? undefined : communicationOnlyOf(response);
      return {
        identity: null,
        ...(names ? { savedAttachmentNames: names } : {}),
        ...(counts ? { savedAttachmentCounts: counts } : {}),
        ...(files ? { savedAttachmentFiles: files } : {}),
        ...(communication ?? {}),
      };
    }
    return { identity: toResolvedOutcome(response) };
  } catch (err) {
    console.warn('[Spaarke] Email identity lookup failed; showing the save form', err);
    return { identity: null };
  }
}

/**
 * Task 120: the identity of the email document a pane save JUST created — read by its id (task 112's
 * `GET /api/documents/{id}/identity`, through {@link completeStampIdentity}), so closing and reopening the pane, Find
 * and To Do all see the saved `.eml`. A failed read keeps the id with the record UNKNOWN (`relatedRecordKnown: false`):
 * the box then says the filing record is not available here and never offers to file it again. Never throws.
 */
export async function identityOfSavedDocument(documentId: string): Promise<DocumentIdentityOutcome | null> {
  const id = cleanGuid(documentId);
  if (!id) {
    return null;
  }
  return completeStampIdentity({
    kind: 'resolved',
    documentId: id,
    documentName: '',
    fileName: '',
    relatedRecord: null,
    relatedRecordKnown: false,
  });
}

export function applyStampPrecedence(
  urlOutcome: DocumentIdentityOutcome,
  stampDocumentId: string | null
): DocumentIdentityOutcome {
  if (urlOutcome.kind === 'resolved') {
    if (stampDocumentId && cleanGuid(stampDocumentId) !== urlOutcome.documentId) {
      return { kind: 'conflict' };
    }
    return urlOutcome;
  }

  if (urlOutcome.kind === 'new' && stampDocumentId) {
    return {
      kind: 'resolved',
      documentId: cleanGuid(stampDocumentId),
      documentName: '',
      fileName: '',
      relatedRecord: null,
      relatedRecordKnown: false,
    };
  }

  // 'conflict' (012's own different-drive collision) | 'indeterminate' | 'denied' | 'error': the
  // owner's precedence names exactly three 'new' reasons as the stamp's ONLY fallback trigger — none
  // of these outcomes is in that list, so the stamp is not consulted and the outcome is unchanged.
  return urlOutcome;
}

/**
 * Task 111: the identity after the pane FILED the open document to `record` (the "File to record" action). A pure
 * update of a resolved identity for the same document — every other state (and a different document) is returned
 * unchanged, by reference. The record is now known, so `relatedRecordKnown` is dropped.
 */
export function applyFiledRecord(
  identity: DocumentIdentityState | undefined,
  documentId: string,
  record: ResolvedRelatedRecord
): DocumentIdentityState | undefined {
  if (!identity || identity === 'checking' || identity.kind !== 'resolved') {
    return identity;
  }
  if (identity.documentId !== cleanGuid(documentId)) {
    return identity;
  }
  const filed = { ...identity, relatedRecord: record };
  delete filed.relatedRecordKnown;
  return filed;
}

/**
 * What {@link writeIdentityStampAfterSave} did: `'written'` / `'unchanged'` come from the adapter; `'skipped'` = the
 * host cannot write the stamp (or there was no id); `'failed'` = the write was attempted and the host refused it.
 */
export type IdentityStampWriteOutcome = 'written' | 'unchanged' | 'skipped' | 'failed';

/**
 * After a SUCCESSFUL save of the open document, mark it with the saved `sprk_document` id (spaarkeai-word-add-in-r1
 * task 089, UAT-9) — the one call both the pane (`SaveView`) and the ribbon Quick Save make, so the two cannot
 * drift.
 *
 * - **Capability-gated (NFR-10)**: only when `canWriteDocumentStamp` is true — never a `hostType` check. Outlook
 *   and a Word without the `CustomXmlParts` set get `'skipped'` and nothing is attempted.
 * - **Non-fatal (owner, 2026-10-03)**: the save has already succeeded, so a refused write is logged and reported as
 *   `'failed'`, never thrown — the caller still reports the save as a success.
 * - **Canonical id (ADR-044)**: the id is run through `cleanGuid` before it reaches the document.
 * - **A stamp is a hint, never an authorization (014 §3)**: this only records which record the bytes were saved
 *   as; every later use of it still goes through the server's own authorization (the version save's write check).
 */
export async function writeIdentityStampAfterSave(
  adapter: Pick<IHostAdapter, 'getCapabilities' | 'writeDocumentStamp'>,
  documentId: string | null | undefined
): Promise<IdentityStampWriteOutcome> {
  const id = cleanGuid(documentId);
  if (!id) {
    return 'skipped';
  }

  try {
    if (!adapter.getCapabilities().canWriteDocumentStamp) {
      return 'skipped';
    }
    return await adapter.writeDocumentStamp(id);
  } catch (error) {
    console.warn('[Spaarke] The document was saved, but its Spaarke identity mark could not be written', error);
    return 'failed';
  }
}

/**
 * The identity-related subset of `App.savedContext` this service knows how to populate (task 013
 * step 6). `App`'s actual saved-context type is a wider superset (it also carries the Create-To-Do
 * "filed to" fields from `SaveView.onSaved`) — this is the slice `applyDocumentIdentityOutcome`
 * reads and writes.
 */
export interface DocumentIdentityContext {
  /** `sprk_documentid`, bare lowercase (ADR-044). */
  documentId?: string;
  /** `sprk_documentname`. */
  documentName?: string;
  /** `sprk_filename`. */
  fileName?: string;
  /** The record the resolved document belongs to, or `null` when unassociated. */
  relatedRecord?: ResolvedRelatedRecord | null;
  /** Create-To-Do "regarding" fields (see `SavedTodoContext` in `CreateTodoView.tsx`). */
  regardingEntity?: string;
  regardingRecordId?: string;
  regardingName?: string;
}

/**
 * Apply a {@link DocumentIdentityOutcome} to the pane's saved-context state.
 *
 * Merges document identity fields into whatever state already existed — it does NOT replace it
 * (task 013 step 6: "joining the existing save-context shape rather than adding a parallel store").
 * When the resolved document has a related record, it ALSO seeds the same Create-To-Do "regarding"
 * fields `SaveView.onSaved` writes (`toFriendlyRegardingType` mirrors `App.tsx`'s own logical→
 * friendly mapping so a resolved Word document's matter/project/invoice can drive Create To Do too).
 *
 * Every non-`'resolved'` outcome ('new' | 'conflict' | 'indeterminate' | 'denied' | 'error') returns
 * `prev` **by reference, unchanged** — none of them carry a document to display, and returning the
 * same reference lets a React `setState` updater bail out of a re-render for a no-op update.
 *
 * A pure function (no Office.js, no network, no React) so this merge is independently unit-testable
 * — `App.tsx` has no render-based test harness in this codebase (no `App.test.tsx` exists), so this
 * is the only automated proof of the merge behavior acceptance criteria 6-8 depend on.
 */
export function applyDocumentIdentityOutcome(
  prev: DocumentIdentityContext | undefined,
  outcome: DocumentIdentityOutcome,
  toFriendlyRegardingType: (entityType: string) => string
): DocumentIdentityContext | undefined {
  if (outcome.kind !== 'resolved') {
    return prev;
  }

  // Task 132: an answer whose record is UNKNOWN (withheld or unreadable) says nothing about the record, so it never
  // overwrites one this pane already knows for the same document (e.g. just set by "File to record").
  const keepKnownRecord =
    outcome.relatedRecordKnown === false &&
    !outcome.relatedRecord &&
    !!prev?.relatedRecord &&
    !!prev.documentId &&
    prev.documentId.toLowerCase() === outcome.documentId.toLowerCase();
  if (keepKnownRecord) {
    return {
      ...prev,
      documentId: outcome.documentId,
      documentName: outcome.documentName,
      fileName: outcome.fileName,
    };
  }

  return {
    ...prev,
    documentId: outcome.documentId,
    documentName: outcome.documentName,
    fileName: outcome.fileName,
    relatedRecord: outcome.relatedRecord,
    ...(outcome.relatedRecord
      ? {
          regardingEntity: toFriendlyRegardingType(outcome.relatedRecord.entityType),
          regardingRecordId: outcome.relatedRecord.id,
          ...(outcome.relatedRecord.name ? { regardingName: outcome.relatedRecord.name } : {}),
        }
      : {}),
  };
}
