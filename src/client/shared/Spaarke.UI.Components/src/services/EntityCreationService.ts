/**
 * EntityCreationService.ts
 * Generic service for entity creation workflows (Matter, Project, Event, etc.).
 *
 * Responsibilities:
 *   1. Upload files to SPE via BFF OBO endpoint
 *   2. Create Dataverse entity records: a table the BFF creates (`BFF_CHILD_CREATE_TABLES` — the child tables, work
 *      assignment, matter and project) through `POST /api/v1/child-records/{table}`; any other table via WebApi
 *   3. Create sprk_document records linking uploaded files to the parent entity
 *   4. Trigger Document Profile analysis via BFF Service Bus
 *
 * Entity-agnostic: uses entityName and navigation properties as parameters,
 * not hardcoded to any specific entity.
 *
 * Dependencies are injected via constructor (no solution-specific imports):
 *   - webApi: Dataverse WebApi interface (IWebApiWithCreate)
 *   - authenticatedFetch: BFF-authenticated fetch function
 *   - bffBaseUrl: BFF API base URL
 *
 * @example
 * ```typescript
 * import { EntityCreationService } from '@spaarke/ui-components';
 * import { authenticatedFetch } from '../services/authInit';
 * import { getBffBaseUrl } from '../config/bffConfig';
 *
 * const service = new EntityCreationService(webApi, authenticatedFetch, getBffBaseUrl());
 *
 * // Create the record FIRST — the upload is keyed on it, and the server resolves the storage
 * // container from that same record (task 076). There is no container parameter. A matter is created through the
 * // BFF (POST /api/v1/child-records/sprk_matter): the server decides its owner and applies field mapping.
 * const matterId = await service.createEntityRecord('sprk_matter', matterData);
 * // One chain per file: its upload, then its document create, then its attach (bff-performance-r1 FR-03).
 * const { upload, documents, documentProfile } = await service.uploadAndCreateDocuments(
 *   { entityLogicalName: 'sprk_matter', recordId: matterId },
 *   files,
 *   { parentEntityName: 'sprk_matters', parentEntityId: matterId, navigationProperty: 'sprk_Matter' }
 * );
 * await documentProfile; // the Document Profile requests, before the Finish ends
 * ```
 */

import { createChildRecordViaBff, isBffChildCreateTable } from '../utils/adapters/bffChildWriteAdapter';
import type { IWebApiLike, IWebApiWithCreate } from '../types/WebApiLike';
import type { IUploadedFile } from '../components/FileUpload/fileUploadTypes';
import { SdapApiClient, type DriveItem } from './sdap';
import { cleanGuid } from '../utils/guid';
import type { ResponseFetchFn } from '../utils/fetchTypes';
// PolymorphicResolverService not needed — document records use canonical field set only

// ---------------------------------------------------------------------------
// Types
// ---------------------------------------------------------------------------

/**
 * Cascade defaults derived from the current user's owning Business Unit.
 *
 * 🔴 **No search index is read from the business unit or written by any client** (field-mapping-server-write-path-r1
 * FR-40, task 035). The index follows the record's content type and is the server's to set; `sprk_searchindexname`
 * and the `sprk_ai_search_index` bind are neither selected here nor sent on a create or an index-file call, and the
 * server logs a warning (`client_search_index_dropped`) if one arrives.
 *
 * 🔴 **`sprk_containerid` is NO LONGER cascaded onto any create payload** (task 076, 2026-09-03).
 * A storage location is not the client's to choose; the server derives it from the record. The
 * `containerId` field below is still RETURNED by `resolveUserBuDefaults` because callers outside
 * the create-payload path read it (notably Compose's `resolveContainer`) — but nothing writes it
 * to `sprk_containerid` any more, and nothing should.
 *
 * The container field is OPTIONAL on `businessunit`; when unset it is `undefined`.
 */
export interface IUserBuCascadeDefaults {
  /** `businessunit.sprk_containerid` for the current user's owning BU, or undefined if unset. */
  containerId?: string;
  /** GUID of the user's owning Business Unit (always set when the lookup succeeded). */
  businessUnitId?: string;
}

/** Result of a file upload operation. */
export interface IFileUploadResult {
  /** Whether at least some files were uploaded successfully. */
  success: boolean;
  /** Number of files that uploaded successfully. */
  successCount: number;
  /** Number of files that failed. */
  failureCount: number;
  /** Metadata for successfully uploaded files (drive item IDs), in the order the files were passed in. */
  uploadedFiles: ISpeFileMetadata[];
  /** Per-file error details, in the order the files were passed in. */
  errors: Array<{ fileName: string; error: string }>;
}

/** SPE file metadata returned from the BFF upload endpoint. */
export interface ISpeFileMetadata {
  id: string;
  name: string;
  /** The name the user gave the file, when the server stored it under another free name. */
  requestedName?: string;
  size: number;
  webUrl?: string;
  /**
   * SPE drive ID this item belongs to. Populated from `DriveItem.parentReference.driveId`
   * on the BFF upload response.
   * Optional for backwards compatibility with response payloads that pre-date the field.
   */
  driveId?: string;
  /**
   * The `IUploadedFile.id` of the file this upload came from, set by {@link EntityCreationService.uploadFilesToSpe}.
   * An upload or a document create that fails drops its file from the result lists, so a result's position is NOT the
   * input's position: this is the only key that says which input file a result belongs to.
   */
  clientFileId?: string;
}

/** Result of creating sprk_document records. */
export interface IDocumentLinkResult {
  success: boolean;
  linkedCount: number;
  /**
   * GUIDs of successfully created sprk_document records, in the order the files were passed in. A file whose create
   * failed has no entry, so this list is NOT index-aligned with the files passed in: map a file to its document with
   * `documentIdByClientFileId`.
   */
  createdDocumentIds: string[];
  /**
   * `sprk_document` GUID by `ISpeFileMetadata.clientFileId` (the wizard's `IUploadedFile.id`), for the files whose
   * document was created. Optional for results built by callers and test doubles that pre-date the field.
   */
  documentIdByClientFileId?: Record<string, string>;
  warnings: string[];
}

/**
 * One extra `@odata.bind` to emit on a `sprk_document` create payload, alongside
 * the primary bind. `sprk_document` exposes separate typed lookups per parent
 * type (`sprk_matter`, `sprk_project`, `sprk_invoice`, `sprk_event`, …), so one
 * document row can natively bind to multiple parents (design.md §5.8) — e.g. the
 * host record AND the newly-created child record.
 */
export interface IAdditionalBind {
  /** Target entity SET name (plural, e.g. `'sprk_matters'`). */
  entitySet: string;
  /** GUID of the target record. Brace-wrapped GUIDs are normalized automatically. */
  id: string;
  /** Navigation property name on `sprk_document` (e.g. `'sprk_Matter'`). */
  navProp: string;
}

/** Input for sending email via BFF Communication service. */
export interface ISendEmailInput {
  to: string | string[];
  cc?: string | string[];
  subject: string;
  body: string;
  bodyFormat?: 'HTML' | 'PlainText'; // matches server enum BodyFormat (Sprk.Bff.Api.Services.Communication.Models.BodyFormat); 'Text' was an incorrect alias and is rejected by the BFF (2026-05-25)
  associations?: Array<{
    entityType: string;
    entityId: string;
    entityName?: string;
  }>;
}

/** Result of a send-email operation. */
export interface ISendEmailResult {
  success: boolean;
  warning?: string;
}

/**
 * Progress callback for multi-file uploads.
 *
 * Files upload concurrently (at most 3 at once, a large file alone; bff-performance-r1 FR-03), so events for
 * different files interleave. `current` is therefore a COUNT, not a position: the number of files finished (uploaded or
 * failed) out of `total` when the event fires. It never decreases. An `'uploading'` event fires when that file's upload
 * starts and reports the count finished before it (it can be 0); a `'complete'` or `'failed'` event includes the file
 * it names. No event fires for an empty file list. A callback that throws is logged and ignored.
 */
export interface IUploadProgress {
  /** Files finished (uploaded or failed) out of `total` when this event fired; never decreases. */
  current: number;
  total: number;
  /** The file this event is about. */
  currentFileName: string;
  status: 'uploading' | 'complete' | 'failed';
  error?: string;
}

/**
 * Authenticated fetch function signature (injected by caller).
 *
 * Despite the name, this is the EITHER-shape fetch ({@link ResponseFetchFn}), not `@spaarke/auth`'s
 * throwing `AuthenticatedFetchFn`: the send path is also reached from the Outlook add-in, whose fetch
 * returns failures (`spaarke-send-email-pane.d.ts`). The name is kept because it is public. Surfaces
 * that are only ever given `@spaarke/auth`'s `authenticatedFetch` should take the throwing type from
 * `utils/fetchTypes` instead.
 */
export type AuthenticatedFetchFn = ResponseFetchFn;

// ---------------------------------------------------------------------------
// Bounded, order-preserving concurrency (bff-performance-r1 FR-03)
// ---------------------------------------------------------------------------

/**
 * Most per-file chains (an upload, or a document create + attach) in flight at once. Before FR-03 every file waited for
 * the previous one, so Finish time grew by the whole chain per file.
 */
const FILE_CHAIN_CONCURRENCY = 3;

/**
 * A file bigger than this uploads with NO other upload in flight (bff-performance-r1 task 032 review, F1).
 *
 * Each upload has its own fixed timeout (5 minutes, `SdapApiClient`), and uploads in flight together share the user's
 * upstream bandwidth, so a file sharing with two others can take up to 3× as long as it would alone. Below this size
 * three files sharing still finish inside the timeout on any link of about 0.84 Mbit/s or better (3 × 10 MiB in 300 s);
 * above it a file runs alone, so it gets the whole link, exactly as it did before uploads overlapped. 10 MiB is also
 * the file picker's default limit (`FileUploadZone`), so today's wizard files keep the full overlap and only a caller
 * that raises that limit gets the alone rule. Reasoning: `projects/bff-performance-r1/notes/task-032-notes.md`.
 */
const LARGE_UPLOAD_BYTES = 10 * 1024 * 1024;

/** Most Document Profile (`/analyze`) requests in flight at once; each only queues a job for an existing document. */
const ANALYZE_CONCURRENCY = 3;

/**
 * Admits uploads in the order they ask: any number of ordinary ones together (the caller's lanes cap how many), or one
 * "alone" upload with nothing else in flight. An alone upload waits for the uploads in flight to finish, and while it
 * waits or runs nothing queued behind it starts, so it cannot be starved by a stream of small files.
 *
 * `acquire` resolves with the function that releases the slot; call it exactly once, when that upload has finished.
 */
function createUploadGate(): { acquire: (alone: boolean) => Promise<() => void> } {
  let running = 0;
  let aloneRunning = false;
  const queue: Array<{ alone: boolean; admit: () => void }> = [];

  const pump = (): void => {
    while (queue.length > 0 && !aloneRunning) {
      const head = queue[0];
      if (head.alone && running > 0) return;
      queue.shift();
      running++;
      aloneRunning = head.alone;
      head.admit();
    }
  };

  return {
    acquire: alone =>
      new Promise<() => void>(resolve => {
        queue.push({
          alone,
          admit: () =>
            resolve(() => {
              running--;
              aloneRunning = false;
              pump();
            }),
        });
        pump();
      }),
  };
}

/**
 * Call a consumer's progress callback without letting it break the upload run: a throwing callback would otherwise
 * reject one lane while the other uploads carry on unawaited (task 032 review, K4). The throw is logged and ignored.
 */
function reportProgress(
  onProgress: ((progress: IUploadProgress) => void) | undefined,
  progress: IUploadProgress
): void {
  if (!onProgress) return;
  try {
    onProgress(progress);
  } catch (err) {
    // eslint-disable-next-line no-restricted-syntax -- deliberate: a throwing consumer progress callback must not break the upload run; it is logged and the upload carries on
    console.warn('[EntityCreationService] onProgress callback threw; the upload carries on:', err);
  }
}

/**
 * Run `worker` over `items` with at most `limit` running at once and return the results in INPUT order, whatever order
 * they finish in. Callers read position 0 as the primary file (the Analysis wizard), so the order is the contract.
 *
 * `worker` must not reject: each caller catches its own failure and returns it as that item's result, so one failed
 * file never stops the others or loses its place.
 */
async function mapInInputOrder<T, R>(
  items: readonly T[],
  limit: number,
  worker: (item: T, index: number) => Promise<R>
): Promise<R[]> {
  const results = new Array<R>(items.length);
  let next = 0;
  const lane = async (): Promise<void> => {
    while (next < items.length) {
      const index = next++;
      results[index] = await worker(items[index], index);
    }
  };
  await Promise.all(Array.from({ length: Math.min(limit, items.length) }, lane));
  return results;
}

// ---------------------------------------------------------------------------
// EntityCreationService
// ---------------------------------------------------------------------------

export class EntityCreationService {
  /** Lazily-constructed SDAP API client for BFF operations (upload and attach). */
  private _sdapClient: SdapApiClient | null = null;

  constructor(
    private readonly _webApi: IWebApiWithCreate,
    private readonly _authenticatedFetch: AuthenticatedFetchFn,
    private readonly _bffBaseUrl: string
  ) {}

  /**
   * Lazy accessor for `SdapApiClient`. Constructed on first use with the same
   * `authenticatedFetch` + `bffBaseUrl` already injected into this service.
   */
  private _getSdapClient(): SdapApiClient {
    if (!this._sdapClient) {
      this._sdapClient = new SdapApiClient({
        baseUrl: this._bffBaseUrl,
        authenticatedFetch: this._authenticatedFetch,
      });
    }
    return this._sdapClient;
  }

  // -------------------------------------------------------------------------
  // INV-5-safe cascade helpers (spaarke-multi-container-multi-index-r1 / FR-WIZ-01..08)
  // -------------------------------------------------------------------------

  /**
   * Normalize a GUID for use in an `@odata.bind` URL: strip surrounding curly
   * braces (as returned by `Xrm.Utility.lookupObjects` / some Xrm context APIs)
   * and lowercase. Mirrors the normalization in
   * `PolymorphicResolverService.applyResolverFields` — the OData bind syntax
   * rejects brace-wrapped GUIDs with HTTP 400 "Error in query syntax".
   */
  private static _cleanGuid(id: string): string {
    return cleanGuid(id);
  }

  /**
   * 🔴 **`applyDefaultContainerId` was DELETED 2026-09-03 by unified-access-control-r2 task 076
   * (harmful write "W1"). Do not reintroduce it.**
   *
   * It stamped the ACTING USER's business-unit container onto every newly-created row — including
   * secure projects, unconditionally and with no suppression. `CreateProjectWizard/projectService.ts`
   * set `sprk_issecure` and then called `applyUserBuDefaults` regardless, so a project marked secure
   * was born pointing at the SHARED container. Because SharePoint Embedded permissions are
   * additive-only, nothing later retracts content placed there.
   *
   * `sprk_containerid` is now written by exactly one authority: the server. For a secure project it
   * is stamped by provisioning (BFF task 021); for everything else the container is DERIVED at use
   * time from the record's own business unit, so there is nothing for a create payload to default.
   * A client that writes this column is asserting a storage location it has no authority to choose —
   * which is the shape this whole task exists to remove.
   */

  /**
   * 🔴 **`applyDefaultSearchIndexName` and `applyUserBuDefaults` were DELETED by field-mapping-server-write-path-r1
   * task 035 (FR-40). Do not reintroduce them.** They stamped the acting user's business-unit search index onto the
   * create payload. The index follows the record's content type and is the server's to set; the server drops a client
   * value and logs a warning when one arrives.
   */

  /**
   * Resolve the current user's owning Business Unit and its container (`sprk_containerid`). No search index column is read.
   *
   * Chain (matches the SemanticSearchControl NavigationService + SummarizeFilesWizard pattern):
   *   systemuser(userId) → `_businessunitid_value` → businessunit(buId)
   *     → `sprk_containerid`
   *
   * Caller responsibilities:
   *   - Determine `userId` upstream (e.g. via `Xrm.Utility.getUserId()` in a Code Page / PCF host).
   *     This helper stays Xrm-host-agnostic per ADR-012 so it can be unit-tested without
   *     a real Xrm global.
   *
   * Behavior:
   *   - Returns `{ containerId: undefined, businessUnitId: undefined }`
   *     if the user has no `_businessunitid_value` (rare).
   *   - Returns `containerId` as `undefined` when the BU exists but the field is unset
   *     (Spaarke Dev 1 / Test 1 case per Phase A.5 — operator setup may lag).
   *   - Returns trimmed-empty strings as `undefined` (treated as unset).
   *   - Never throws on Dataverse "field exists but is null" — only network / 4xx errors propagate.
   *
   * @param webApi Xrm.WebApi-compatible interface (PCF context.webAPI or wrapped Xrm.WebApi).
   * @param userId GUID of the current user (with or without surrounding braces).
   * @returns The user's BU id and container; `containerId` may be `undefined` if unset on the BU.
   *
   * @see spec.md FR-WIZ-01..05
   * @see design.md §5.0 (BU cascade source)
   */
  static async resolveUserBuDefaults(webApi: IWebApiLike, userId: string): Promise<IUserBuCascadeDefaults> {
    const cleanUserId = cleanGuid(userId);

    // Step 1: user → BU id
    const userRecord = await webApi.retrieveRecord('systemuser', cleanUserId, '?$select=_businessunitid_value');
    const rawBuId = userRecord['_businessunitid_value'];
    const buId = typeof rawBuId === 'string' && rawBuId.trim() !== '' ? rawBuId : undefined;
    if (!buId) {
      return { containerId: undefined, businessUnitId: undefined };
    }

    // Step 2: BU → cascade fields
    const buRecord = await webApi.retrieveRecord('businessunit', buId, '?$select=sprk_containerid');

    const normalize = (v: unknown): string | undefined => {
      if (typeof v !== 'string') return undefined;
      const trimmed = v.trim();
      return trimmed === '' ? undefined : trimmed;
    };

    return {
      businessUnitId: buId,
      containerId: normalize(buRecord['sprk_containerid']),
    };
  }

  /**
   * Upload files to SPE against their OWNING RECORD (task 076 contract).
   *
   * Uses: `PUT /api/obo/records/{entityLogicalName}/{recordId}/files/{path}`
   *
   * 🔴 **The container is NOT a parameter, and that is the point.** The server resolves the
   * container from the same record it authorizes the caller against, so the authorization key and
   * the storage destination are one value and cannot disagree. Before task 076 the caller named a
   * container resolved at wizard-OPEN time, which meant a secure record created with files put those
   * files in the shared business-unit container — and SPE permissions are additive-only, so nothing
   * retracts that afterwards.
   *
   * **Signature changed 2026-09-03** from `(containerId, files, onProgress)`. The arity change is
   * deliberate: it makes every un-migrated call site a COMPILE ERROR rather than a silent
   * pass-through of a string that happens to still fit.
   *
   * No post-upload indexing call is needed: the server queues RAG indexing when a file is attached to its document
   * (bff-performance-r1, FR-02), and a final failure reaches the uploader as a notification.
   *
   * @param entityLogicalName Dataverse logical name of the owning record (e.g. `'sprk_matter'`)
   * @param recordId GUID of the owning record — must already exist when this is called
   * @param files Files to upload
   * @param onProgress Optional progress callback
   */
  async uploadFilesToSpe(
    entityLogicalName: string,
    recordId: string,
    files: IUploadedFile[],
    onProgress?: (progress: IUploadProgress) => void
  ): Promise<IFileUploadResult> {
    // The server route is constrained `{recordId:guid}`, so a brace-wrapped or upper-cased GUID
    // would MISS THE ROUTE and 404 — surfacing to the user as a plain "upload failed" with no clue
    // that the id shape was the cause. Brace-wrapped GUIDs demonstrably reach this service (that is
    // why `createDocumentRecords` already normalizes its `parentEntityId` the same way), and the
    // ids flowing in here come from a variety of wizard hosts and Xrm lookups.
    const cleanRecordId = EntityCreationService._cleanGuid(recordId);

    return await this._uploadEach(
      files,
      file => this._uploadForRecord(entityLogicalName, cleanRecordId, file),
      onProgress
    );
  }

  /**
   * Upload files that genuinely have NO owning record yet; the server resolves the container from
   * the ACTING USER's business unit.
   *
   * Uses: `PUT /api/obo/me/files/{path}`
   *
   * ⚠️ **Only for the flows that cannot create the record first.** If a record exists, use
   * {@link uploadFilesToSpe} — sending the bytes here stores them in the caller's business-unit
   * container instead of the record's, which for a secure record is the wrong container and is not
   * reversible. At HEAD there are exactly TWO such flows — `createXrmEmailComposeHandlers.ts`
   * (EmailComposer local attachment) and `CreateAnalysisWizardWidget.tsx` (Analysis wizard standalone
   * document) — and task 076's classification (`notes/task-076-client-cutover-and-supplier-
   * classification.md:54-55`) reads both as **parentless**: an email attachment on an unsent draft
   * and a standalone analysis document genuinely have no record to belong to when the bytes move.
   * (A third flow, DocumentUploadWizard's "skip associate", was cut over to {@link uploadFilesToSpe}
   * by task 076 and is no longer a caller here.)
   *
   * Note this is still NOT a client-named container: the client supplies nothing, and a caller can
   * only ever write into their own BU's container, which they are entitled to anyway.
   */
  async uploadFilesWithoutRecord(
    files: IUploadedFile[],
    onProgress?: (progress: IUploadProgress) => void
  ): Promise<IFileUploadResult> {
    return await this._uploadEach(files, file => this._uploadWithoutRecord(file), onProgress);
  }

  /**
   * Upload files and file each one as a `sprk_document`, ONE CHAIN PER FILE: that file's upload, then its document
   * create, then its attach (bff-performance-r1 FR-03, task 033). A file's document is created as soon as its own
   * upload finishes, without waiting for the other files' uploads, which {@link uploadFilesToSpe} followed by
   * {@link createDocumentRecords} cannot do.
   *
   * The same rules as those two methods hold: at most {@link FILE_CHAIN_CONCURRENCY} chains at once; a file bigger than
   * {@link LARGE_UPLOAD_BYTES} uploads with no other upload in flight; files that share a name run one after another in
   * the order chosen; results, errors and warnings are in input order with the same texts; a failed upload gets no
   * document; an attach the server refuses removes that file's row. `onProgress` reports the uploads exactly as
   * {@link IUploadProgress} describes.
   *
   * `navigationProperty` may be a promise, so a caller can discover it while the uploads run; a document create waits
   * for it. A rejected promise is that file's create failure (a warning), like any other create failure.
   *
   * The Document Profile (`/analyze`) requests start once every chain has finished, at most {@link ANALYZE_CONCURRENCY}
   * at once, and are NOT awaited here: `documentProfile` settles when they are done (it never rejects; a failure is only
   * logged, as in {@link createDocumentRecords}). So a caller can start a step that needs the documents (an email that
   * attaches them) while the requests go out, and awaits `documentProfile` before it finishes.
   *
   * @param upload the owning record to upload against (`PUT /api/obo/records/...`, as {@link uploadFilesToSpe}), or
   *   `null` for files with no owning record yet (`PUT /api/obo/me/files/...`, as {@link uploadFilesWithoutRecord})
   * @param files the wizard's files, in the order the user chose them
   * @param link the document rows' parent and options, as {@link createDocumentRecords} takes them
   * @param onProgress optional upload progress callback
   * @returns `upload` as {@link uploadFilesToSpe} returns it; `documents` as {@link createDocumentRecords} returns it for
   *   the uploaded files; `documentProfile` (see above). Never rejects.
   */
  async uploadAndCreateDocuments(
    upload: { entityLogicalName: string; recordId: string } | null,
    files: IUploadedFile[],
    link: {
      parentEntityName: string;
      parentEntityId: string;
      navigationProperty: string | Promise<string>;
      options?: Parameters<EntityCreationService['createDocumentRecords']>[4];
    },
    onProgress?: (progress: IUploadProgress) => void
  ): Promise<{ upload: IFileUploadResult; documents: IDocumentLinkResult; documentProfile: Promise<void> }> {
    const uploadOne = upload
      ? (() => {
          const cleanRecordId = EntityCreationService._cleanGuid(upload.recordId);
          return (file: File) => this._uploadForRecord(upload.entityLogicalName, cleanRecordId, file);
        })()
      : (file: File) => this._uploadWithoutRecord(file);

    // A promise nobody has awaited yet must not surface as an unhandled rejection; each create awaits it itself.
    const navigationProperty = Promise.resolve(link.navigationProperty);
    navigationProperty.catch(() => undefined);

    const { upload: uploadResult, after } = await this._runFileChains(files, uploadOne, onProgress, uploaded =>
      this._createAndAttachDocument(
        uploaded,
        link.parentEntityName,
        link.parentEntityId,
        navigationProperty,
        link.options
      )
    );

    // The uploaded files' document outcomes, in input order (a failed upload has none).
    const outcomes: Array<{ documentId: string | undefined; warnings: string[] }> = [];
    after.forEach(outcome => {
      if (outcome) outcomes.push(outcome);
    });
    const documents = EntityCreationService._collectDocumentOutcomes(uploadResult.uploadedFiles, outcomes);

    const documentProfile =
      documents.createdDocumentIds.length > 0
        ? this._triggerDocumentAnalysis(documents.createdDocumentIds, documents.warnings)
        : Promise.resolve();

    return { upload: uploadResult, documents, documentProfile };
  }

  /**
   * One record-keyed upload that keeps both files when the name is taken. The records of a business unit share one flat
   * container, so the name may belong to ANOTHER record's file; refusing it would drop the user's file (GitHub #4623).
   * `rename` never overwrites: the server stores the file under a free name.
   */
  private _uploadForRecord(entityLogicalName: string, recordId: string, file: File): Promise<DriveItem> {
    return this._getSdapClient().uploadFileForRecord(entityLogicalName, recordId, file, { conflictBehavior: 'rename' });
  }

  /** One upload with no owning record yet, into the business unit's same shared container: both files are kept too. */
  private _uploadWithoutRecord(file: File): Promise<DriveItem> {
    return this._getSdapClient().uploadFileWithoutRecord(file, { conflictBehavior: 'rename' });
  }

  /**
   * Shared per-file upload for both upload contracts.
   *
   * Extracted with the record-keyed cutover so the two cannot drift in progress reporting, error
   * collection, or DriveItem→ISpeFileMetadata mapping. Divergence between two copies of one upload
   * path is a failure this project has already paid for more than once.
   *
   * Uploads run concurrently, at most {@link FILE_CHAIN_CONCURRENCY} at once (bff-performance-r1 FR-03); a file
   * bigger than {@link LARGE_UPLOAD_BYTES} uploads with no other upload in flight. `uploadedFiles` and `errors` are
   * in the order the files were passed in, whatever order the uploads finish in; a failed file is in `errors` at its
   * own position among the failures. A progress callback that throws is logged and ignored.
   */
  private async _uploadEach(
    files: IUploadedFile[],
    uploadOne: (file: File) => Promise<DriveItem>,
    onProgress?: (progress: IUploadProgress) => void
  ): Promise<IFileUploadResult> {
    return (await this._runFileChains(files, uploadOne, onProgress, undefined)).upload;
  }

  /**
   * The per-file chains behind {@link _uploadEach} and {@link uploadAndCreateDocuments}: each file's upload, then — when
   * `afterUpload` is given and the upload succeeded — `afterUpload` for that file, in the same chain. At most
   * {@link FILE_CHAIN_CONCURRENCY} chains at once; a file bigger than {@link LARGE_UPLOAD_BYTES} uploads with no other
   * upload in flight (chains past their upload carry on); files that share a name run their whole chains one after
   * another in input order.
   *
   * `after[i]` is `afterUpload`'s result for file `i`, or `undefined` when that file's upload failed (or there is no
   * `afterUpload`). `afterUpload` must not reject: it returns its own failure.
   */
  private async _runFileChains<R>(
    files: IUploadedFile[],
    uploadOne: (file: File) => Promise<DriveItem>,
    onProgress: ((progress: IUploadProgress) => void) | undefined,
    afterUpload: ((uploaded: ISpeFileMetadata) => Promise<R>) | undefined
  ): Promise<{ upload: IFileUploadResult; after: Array<R | undefined> }> {
    if (files.length === 0) {
      return {
        upload: {
          success: true,
          successCount: 0,
          failureCount: 0,
          uploadedFiles: [],
          errors: [],
        },
        after: [],
      };
    }

    // One slot per input file, filled as uploads finish, read back in input order (bff-performance-r1 FR-03).
    const slots = new Array<{ uploaded: ISpeFileMetadata } | { error: string }>(files.length);
    const after = new Array<R | undefined>(files.length).fill(undefined);
    let finished = 0;
    const gate = createUploadGate();

    const uploadAt = async (i: number): Promise<void> => {
      const file = files[i];
      // A large file uploads with no other upload in flight, so it never shares bandwidth against its timeout (F1).
      const release = await gate.acquire(file.file.size > LARGE_UPLOAD_BYTES);
      reportProgress(onProgress, {
        current: finished,
        total: files.length,
        currentFileName: file.name,
        status: 'uploading',
      });

      let slot: { uploaded: ISpeFileMetadata } | { error: string };
      try {
        // The shared client owns URL construction (including encoding the file name) and failure
        // translation.
        const item = await uploadOne(file.file);

        // DriveItem -> ISpeFileMetadata. `size` is nullable on the shared type (folders); an
        // uploaded file always has one, and 0 is the honest fallback for a zero-byte upload.
        //
        // `driveId` is where the bytes ACTUALLY landed, per the server. Under the record-keyed
        // contract that is the only trustworthy value — the caller no longer chooses, so any
        // client-side container is at best a guess and at worst (a secure record) simply wrong.
        // The server always populates it (`ParentReference?.DriveId ?? containerId`).
        slot = {
          uploaded: {
            id: item.id,
            name: item.name,
            requestedName: file.name,
            size: item.size ?? 0,
            webUrl: item.webUrl,
            driveId: item.driveId,
            clientFileId: file.id,
          },
        };
      } catch (err) {
        slot = { error: err instanceof Error ? err.message : 'Upload failed' };
      } finally {
        release();
      }

      slots[i] = slot;
      finished++;
      reportProgress(onProgress, {
        current: finished,
        total: files.length,
        currentFileName: file.name,
        ...('uploaded' in slot ? { status: 'complete' as const } : { status: 'failed' as const, error: slot.error }),
      });

      // The rest of this file's chain (its document create and attach) runs in the same lane, right after its upload.
      if (afterUpload && 'uploaded' in slot) {
        after[i] = await afterUpload(slot.uploaded);
      }
    };

    // Files that share a name (SharePoint compares names case-insensitively) upload one after another in the order the
    // user chose them, so — as with the old one-by-one loop — the first one keeps the name and a later one gets the
    // server's answer to a taken name. Run concurrently, which of them won would depend on network timing.
    const groups = new Map<string, number[]>();
    files.forEach((file, i) => {
      const key = file.name.toLowerCase();
      const group = groups.get(key);
      if (group) group.push(i);
      else groups.set(key, [i]);
    });
    await mapInInputOrder(Array.from(groups.values()), FILE_CHAIN_CONCURRENCY, async group => {
      for (const i of group) await uploadAt(i);
    });

    const uploadedFiles: ISpeFileMetadata[] = [];
    const errors: Array<{ fileName: string; error: string }> = [];
    slots.forEach((slot, i) => {
      if ('uploaded' in slot) uploadedFiles.push(slot.uploaded);
      else errors.push({ fileName: files[i].name, error: slot.error });
    });

    return {
      upload: {
        success: uploadedFiles.length > 0,
        successCount: uploadedFiles.length,
        failureCount: errors.length,
        uploadedFiles,
        errors,
      },
      after,
    };
  }

  /**
   * Create a Dataverse entity record: through the BFF for a table it creates (`isBffChildCreateTable`), else via WebApi.
   *
   * @param entityName Dataverse logical name (e.g., 'sprk_matter', 'sprk_project')
   * @param entityData Entity payload with field values and @odata.bind lookups
   * @returns The GUID of the created record
   */
  async createEntityRecord(entityName: string, entityData: Record<string, unknown>): Promise<string> {
    // UAC-r2 task 147 r1 (owner round 28 item 1): a CHILD record is created through the BFF (G5) — the server decides its
    // owner. So are the roots in the same set (work assignment; matter and project since field-mapping-server-write-path-r1
    // task 020): the server decides the owner, applies field mapping and creates a project under a secure record secure.
    if (isBffChildCreateTable(entityName)) {
      return createChildRecordViaBff(this._authenticatedFetch, this._bffBaseUrl, entityName, entityData);
    }
    const result = await this._webApi.createRecord(entityName, entityData);
    return result.id;
  }

  /**
   * Create sprk_document records in Dataverse linking uploaded SPE files to a parent entity.
   *
   * Each document record is created with:
   *   - sprk_documentname / sprk_filename: file name
   *   - sprk_filesize: file size in bytes
   *   - Navigation property @odata.bind to parent entity
   * and then its file is ATTACHED by the BFF ({@link attachUploadedFile}), which stamps the SPE pointer
   * (`sprk_graphdriveid` / `sprk_graphitemid`), `sprk_hasfile` and `sprk_filepath` server-side
   * (unified-access-control-r2 task 166 f1). A row whose file the BFF refuses is removed and reported.
   *
   * The per-file create → attach chains run concurrently, at most {@link FILE_CHAIN_CONCURRENCY} at once
   * (bff-performance-r1 FR-03); `createdDocumentIds` and `warnings` are in input order whatever order the
   * chains finish in. Once every chain has finished, the Document Profile requests go out together.
   *
   * @param parentEntityName Logical name of the parent entity set (e.g., 'sprk_matters')
   * @param parentEntityId GUID of the parent entity record
   * @param navigationProperty Navigation property name on sprk_document (e.g., 'sprk_Matter')
   * @param uploadedFiles SPE file metadata from uploadFilesToSpe()
   * @param options Additional context for the document records. `additionalBinds`
   *   (added by visual-host-create-button-r1 task 013 per design.md §5.8) lets a
   *   caller bind the SAME document to one or more extra parents — e.g. the
   *   Visual Host launch's host record — alongside the primary bind, since
   *   `sprk_document` exposes separate typed lookups per parent type. Omitting
   *   it preserves the historical single-bind behavior exactly (backward
   *   compatible — this service is shared by multiple wizards).
   */
  async createDocumentRecords(
    parentEntityName: string,
    parentEntityId: string,
    navigationProperty: string,
    uploadedFiles: ISpeFileMetadata[],
    options?: {
      /**
       * FALLBACK SPE drive id, used only when an uploaded file carries no `driveId` of its own.
       *
       * ⚠️ Corrected 2026-09-03: this was documented as *"stored as sprk_graphdriveid and
       * sprk_containerid"*. The second half was never true — this method has never written
       * `sprk_containerid`, and `sprk_document` deliberately keeps that column NULL (a fact
       * `DocumentRecordService.payload.test.ts` pins as a NEGATIVE assertion). A doc comment
       * describing a write that does not happen is how this project has repeatedly turned a comment
       * into a believed constraint — see FAILURE-MODES AP-12.
       *
       * Prefer leaving this unset: `createDocumentRecords` now reads `file.driveId`, the drive the
       * SERVER reported on the upload, which is the only value that says where the bytes actually
       * landed. Pass it only when building document rows for files not uploaded via
       * `uploadFilesToSpe`.
       */
      containerId?: string;
      /** Parent record display name — stored in sprk_regardingrecordname for resolver fields */
      parentRecordName?: string;
      /** Parent entity logical name (e.g., 'sprk_matter'). If omitted, derived from parentEntityName by removing trailing 's'. */
      parentEntityLogicalName?: string;
      /**
       * Extra `@odata.bind` entries to emit on EVERY created document, alongside
       * the primary `navigationProperty` bind (e.g. bind to both the host record
       * and the newly-created child record). Each entry's nav-prop must differ
       * from the primary bind and from every other entry — a duplicate nav-prop
       * is skipped (primary always wins) and reported as a warning rather than
       * silently overwriting a bind.
       */
      additionalBinds?: IAdditionalBind[];
    }
  ): Promise<IDocumentLinkResult> {
    // Each file's create → attach chain runs concurrently with the others, at most FILE_CHAIN_CONCURRENCY at once
    // (bff-performance-r1 FR-03). Each chain returns its own outcome; the outcomes are read back in input order below.
    const outcomes = await mapInInputOrder(uploadedFiles, FILE_CHAIN_CONCURRENCY, file =>
      this._createAndAttachDocument(file, parentEntityName, parentEntityId, navigationProperty, options)
    );
    const result = EntityCreationService._collectDocumentOutcomes(uploadedFiles, outcomes);

    // Queue Document Profile analysis for each created document via BFF Service Bus
    if (result.createdDocumentIds.length > 0) {
      await this._triggerDocumentAnalysis(result.createdDocumentIds, result.warnings);
    }

    return result;
  }

  /**
   * One file's document chain: create its `sprk_document` row under the parent, then attach the uploaded file (removing
   * the row if the attach is refused). Never rejects: a failure is returned as that file's warning,
   * `Failed to create document record for "<name>": <message>`.
   */
  private async _createAndAttachDocument(
    file: ISpeFileMetadata,
    parentEntityName: string,
    parentEntityId: string,
    navigationPropertyOrPromise: string | Promise<string>,
    options: Parameters<EntityCreationService['createDocumentRecords']>[4]
  ): Promise<{ documentId: string | undefined; warnings: string[] }> {
    const fileWarnings: string[] = [];
    try {
      // A caller may still be discovering the nav-prop (uploadAndCreateDocuments); a failure there is this file's.
      const navigationProperty = await navigationPropertyOrPromise;

      // 🔴 `sprk_graphdriveid` MUST record where the bytes ACTUALLY landed, which is the drive the
      // SERVER chose and reported back on the upload response — not a container the caller picked.
      //
      // Before task 076's cutover this read `containerId ?? null`, i.e. the container the wizard
      // resolved when it OPENED. That was survivable only while the client also named the upload
      // destination, so the two happened to agree. Under the record-keyed contract the server
      // resolves the container from the owning record, so for a SECURE record they provably
      // DISAGREE: the bytes go to the record's own container while this column would have pointed
      // at the shared business-unit one — a dangling pointer that 404s on every subsequent
      // download, on exactly the records that matter most.
      //
      // `driveId` is always populated server-side (`ParentReference?.DriveId ?? containerId`), so
      // the `options.containerId` fallback below is retained only for callers that build document
      // rows for files they did not upload through `uploadFilesToSpe`.
      const driveId = file.driveId ?? options?.containerId ?? undefined;

      // Payload aligned with canonical DocumentRecordService fields.
      //
      // 🔴 NO SPE POINTER IN THE CREATE PAYLOAD (unified-access-control-r2 task 166 f1; owner round 21 item 1 (i)).
      // `sprk_graphitemid` / `sprk_graphdriveid` are the pointer the BFF follows AS THE APPLICATION on every
      // download, so they are field-secured and writable by the BFF identity only. The row is created without them
      // (and without `sprk_hasfile` / `sprk_filepath`, which the BFF writes WITH the pointer so "has a file" and
      // "points at a file" never disagree), then {@link attachUploadedFile} asks the BFF to verify and stamp them.
      const documentEntity: Record<string, unknown> = {
        sprk_documentname: file.requestedName ?? file.name,
        sprk_filename: file.name,
        sprk_filesize: file.size ?? null,
      };

      // Add @odata.bind navigation property to link document to parent entity.
      // GUID normalization (strip braces, lowercase) mirrors the convention used
      // by PolymorphicResolverService.applyResolverFields — defensive against a
      // caller passing a brace-wrapped GUID (e.g. sourced from an Xrm lookup
      // control) straight through to the OData bind URL.
      const usedNavProps = new Set<string>();
      if (navigationProperty) {
        const cleanParentId = EntityCreationService._cleanGuid(parentEntityId);
        documentEntity[`${navigationProperty}@odata.bind`] = `/${parentEntityName}(${cleanParentId})`;
        usedNavProps.add(navigationProperty);
      }

      // Additional binds (design.md §5.8 multi-parent dual-bind — e.g. bind the
      // same document to both the Visual Host launch's host record and the
      // newly-created child record). Backward compatible: omitting
      // `options.additionalBinds` leaves this loop a no-op and the payload
      // identical to the pre-existing single-bind shape. A duplicate nav-prop
      // (incl. one colliding with the primary bind) is skipped + warned rather
      // than silently overwriting an already-set bind.
      for (const bind of options?.additionalBinds ?? []) {
        if (usedNavProps.has(bind.navProp)) {
          const msg = `Skipped duplicate additionalBinds nav-prop "${bind.navProp}" for "${file.requestedName ?? file.name}" — a bind for this nav-prop was already set on the payload.`;
          console.warn(`[EntityCreationService] ${msg}`);
          fileWarnings.push(msg);
          continue;
        }
        const cleanBindId = EntityCreationService._cleanGuid(bind.id);
        documentEntity[`${bind.navProp}@odata.bind`] = `/${bind.entitySet}(${cleanBindId})`;
        usedNavProps.add(bind.navProp);
      }

      console.info('[EntityCreationService] createDocumentRecord payload:', JSON.stringify(documentEntity, null, 2));
      // UAC-r2 task 147 r1 (owner round 28 item 1): the document row is created through the BFF (G5) — the server
      // decides its owner (the Secure Record Owners team when its parent is secure) and records the caller as its
      // creator person; a refusal is this file's warning.
      const documentId = await createChildRecordViaBff(
        this._authenticatedFetch,
        this._bffBaseUrl,
        'sprk_document',
        documentEntity
      );

      // The BFF stamps the pointer after verifying the file (task 166 f1). A row whose file could not be attached
      // is removed rather than left looking like a document with no file.
      try {
        await this.attachUploadedFile(documentId, { id: file.id, driveId });
      } catch (attachErr) {
        await this._deleteUnattachedDocument(documentId);
        throw attachErr;
      }

      return { documentId, warnings: fileWarnings };
    } catch (err) {
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      const errObj = err as any;
      const message = errObj?.message || (err instanceof Error ? err.message : 'Unknown error');
      console.error('[EntityCreationService] createDocumentRecord failed:', message, err);
      fileWarnings.push(`Failed to create document record for "${file.requestedName ?? file.name}": ${message}`);
      return { documentId: undefined, warnings: fileWarnings };
    }
  }

  /**
   * The document outcomes of `uploadedFiles` (same order, one each) as an {@link IDocumentLinkResult}, in input order
   * whatever order the chains finished in: callers read `createdDocumentIds[0]` as the first file chosen (the Analysis
   * wizard's primary document). A failed file has no id but its warning keeps its place.
   */
  private static _collectDocumentOutcomes(
    uploadedFiles: ISpeFileMetadata[],
    outcomes: Array<{ documentId: string | undefined; warnings: string[] }>
  ): IDocumentLinkResult {
    const warnings: string[] = [];
    let linkedCount = 0;
    const createdDocumentIds: string[] = [];
    const documentIdByClientFileId: Record<string, string> = {};
    outcomes.forEach((outcome, i) => {
      warnings.push(...outcome.warnings);
      if (outcome.documentId === undefined) return;
      createdDocumentIds.push(outcome.documentId);
      const clientFileId = uploadedFiles[i].clientFileId;
      if (clientFileId) documentIdByClientFileId[clientFileId] = outcome.documentId;
      linkedCount++;
    });

    return {
      success: linkedCount > 0 || uploadedFiles.length === 0,
      linkedCount,
      createdDocumentIds,
      documentIdByClientFileId,
      warnings,
    };
  }

  /**
   * Ask the BFF to attach a file this caller uploaded to the `sprk_document` this caller created
   * (`POST /api/v1/documents/{id}/file`, unified-access-control-r2 task 166 f1).
   *
   * The ONLY way the client gives a document its file: the pointer columns are field-secured and
   * writable by the BFF identity only. The BFF checks that the caller created the row and uploaded
   * the file and that the file sits in the container derived for the row, then stamps the pointer,
   * `sprk_hasfile` and `sprk_filepath` server-side.
   *
   * @param documentId GUID of the `sprk_document` just created
   * @param file the upload response (`id` = drive item id, `driveId` = where the bytes landed)
   * @throws the server's refusal (403 / 409) — the caller decides what to do with the row
   */
  async attachUploadedFile(documentId: string, file: { id: string; driveId?: string }): Promise<void> {
    await this._getSdapClient().attachDocumentFile(documentId, file);
  }

  /**
   * Best-effort removal of a document row whose file could not be attached, so the user never sees a
   * "document" that has no file. Uses `deleteRecord` when the host WebApi offers it (Xrm.WebApi does);
   * never throws — the attach failure is what the caller reports.
   */
  private async _deleteUnattachedDocument(documentId: string): Promise<void> {
    if (typeof this._webApi.deleteRecord !== 'function') {
      return;
    }

    try {
      await this._webApi.deleteRecord('sprk_document', documentId);
    } catch (err) {
      console.warn(`[EntityCreationService] Could not remove document ${documentId} whose file was not attached:`, err);
    }
  }

  /**
   * Trigger Document Profile analysis for created documents via the BFF.
   * Calls POST /api/documents/{id}/analyze which queues a Service Bus job
   * for each document. Failures are non-fatal (added as warnings).
   */
  private async _triggerDocumentAnalysis(documentIds: string[], _warnings: string[]): Promise<void> {
    // Overlapped, at most ANALYZE_CONCURRENCY at once (bff-performance-r1 FR-03): each request only queues a job, and
    // every document already exists.
    await mapInInputOrder(documentIds, ANALYZE_CONCURRENCY, async docId => {
      try {
        const response = await this._authenticatedFetch(`${this._bffBaseUrl}/api/documents/${docId}/analyze`, {
          method: 'POST',
        });
        if (response.ok) {
          console.info(`[EntityCreationService] Document analysis queued for ${docId}`);
        } else {
          console.warn(`[EntityCreationService] Failed to queue analysis for ${docId}: HTTP ${response.status}`);
        }
      } catch (err) {
        console.warn(`[EntityCreationService] Could not queue analysis for ${docId}:`, err);
      }
    });
  }

  /**
   * Send an email via the BFF Communication service (Graph API).
   *
   * Normalizes `to`/`cc` from string or array (splits on `;,`).
   * Returns `{ success, warning? }` — never throws.
   */
  async sendEmail(input: ISendEmailInput): Promise<ISendEmailResult> {
    try {
      const normalize = (val: string | string[] | undefined): string[] => {
        if (!val) return [];
        const arr = Array.isArray(val) ? val : val.split(/[;,]/);
        return arr.map(a => a.trim()).filter(Boolean);
      };

      const to = normalize(input.to);
      if (to.length === 0) {
        return { success: true };
      }

      const cc = normalize(input.cc);
      const response = await this._authenticatedFetch(`${this._bffBaseUrl}/api/communications/send`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          to,
          cc: cc.length > 0 ? cc : undefined,
          subject: input.subject,
          body: input.body,
          bodyFormat: input.bodyFormat ?? 'HTML',
          associations: input.associations,
        }),
      });

      if (!response.ok) {
        const errorText = await response.text().catch(() => 'Unknown error');
        console.warn('[EntityCreationService] Email send failed:', response.status, errorText);
        return {
          success: false,
          warning: `Could not send email (${response.status}). Please send manually.`,
        };
      }

      return { success: true };
    } catch (err) {
      const message = err instanceof Error ? err.message : 'Unknown error';
      return {
        success: false,
        warning: `Could not send email (${message}). Please send manually.`,
      };
    }
  }
}
