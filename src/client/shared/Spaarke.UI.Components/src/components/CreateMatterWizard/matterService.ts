/**
 * matterService.ts
 * Matter creation flow orchestrator for the Create New Matter wizard.
 *
 * Responsibilities:
 *   1. Create the sprk_matter record through the BFF child-records route
 *      (`POST /api/v1/child-records/sprk_matter`); the server owns field mapping, the owner,
 *      the search-index default, the I-1 stamp and the matter number
 *   2. Upload files to SPE via BFF SpeFileStore endpoint
 *   3. Execute selected follow-on actions (assign counsel, draft summary, send email)
 *
 * Partial failure handling:
 *   - Matter record creation failure -> hard error (abort, return error result)
 *   - File upload failure -> soft warning (matter created, return warning result)
 *   - Follow-on action failure -> soft warning (matter created, log per-action error)
 *
 * All methods return ICreateMatterResult -- never throw.
 *
 * Dependencies are injected via constructor -- no solution-specific imports.
 * authenticatedFetch and bffBaseUrl are passed at construction time.
 */

import { describeWebApiCreateError } from '../../utils/webApiCreateError';
import type { ICreateMatterFormState } from './formTypes';
import type { IUploadedFile } from './wizardTypes';
import type { IDataService } from '../../types/serviceInterfaces';
import type { ILookupItem } from '../../types/LookupTypes';
import type { AssociationResult } from '../AssociateToStep/types';
import { readSseStream, parseSseEvent } from '../../hooks/useSseStream';
import { EntityCreationService } from '../../services/EntityCreationService';
import type { IUploadProgress, AuthenticatedFetchFn } from '../../services/EntityCreationService';
import type { ResponseFetchFn } from '../../utils/fetchTypes';
import { createRecordViaBffWithWarnings } from '../../utils/adapters/bffChildWriteAdapter';
import { cleanGuid, discoverNavProps, toNavPropMap } from '../../services/PolymorphicResolverService';
import {
  attachWizardFilesToEmail,
  emailAttachesWizardFiles,
  sendComposedEmail,
} from '../EmailComposer/composeOnlySend';
import type { IComposedEmail } from '../EmailComposer/composeOnlySend';
import { createWebApiFromDataService } from '../../utils/adapters/dataServiceWebApiAdapter';

// ---------------------------------------------------------------------------
// Contact type (used by contact search results)
// ---------------------------------------------------------------------------

/**
 * Minimal contact shape returned by searchContacts.
 * Mirrors the LegalWorkspace IContact interface for backward compatibility.
 */
export interface IContact {
  sprk_contactid: string;
  sprk_name: string;
  sprk_email?: string;
}

// ---------------------------------------------------------------------------
// Result types
// ---------------------------------------------------------------------------

export type CreateMatterResultStatus = 'success' | 'partial' | 'error';

export interface ICreateMatterResult {
  /** Overall status. */
  status: CreateMatterResultStatus;
  /** The GUID of the created sprk_matter record (present on success and partial). */
  matterId?: string;
  /** Display name of the created matter. */
  matterName?: string;
  /** Human-readable error message (set on error status). */
  errorMessage?: string;
  /** Non-fatal warnings (e.g. file upload failed after record was created). */
  warnings: string[];
}

// ---------------------------------------------------------------------------
// Follow-on action inputs
// ---------------------------------------------------------------------------

export interface IAssignCounselInput {
  /** Contact GUID to assign as lead counsel. */
  contactId: string;
  /** Display name (used for optimistic UI, not sent to server). */
  contactName: string;
}

export interface IDraftSummaryInput {
  /** Recipient email addresses for distribution. */
  recipientEmails: string[];
}

export interface IFollowOnActions {
  assignCounsel?: IAssignCounselInput;
  draftSummary?: IDraftSummaryInput;
  /** Task 182 (D-219): the composed email, sent with `sendComposedEmail` and the new matter as the association. */
  sendEmail?: { email: IComposedEmail; onResolveShareLink?: (documentId: string) => Promise<string | null> };
}

// ---------------------------------------------------------------------------
// Metadata discovery -- find correct OData navigation property names
// ---------------------------------------------------------------------------
//
// Nav-prop DISCOVERY is the shared `discoverNavProps` in PolymorphicResolverService
// (task 016 convergence — one implementation across all 7 wizard services).
// matterService resolves lookups BY COLUMN NAME, so it derives a
// `Record<columnName, navProp>` map from the shared array result via
// `toNavPropMap(await discoverNavProps(entity))`. The derived map is
// byte-identical to matter's former private map-form discovery, so the emitted
// @odata.bind keys/values are unchanged. See notes/task-011-BLOCKED.md.

/**
 * Resolve a navigation property name for a lookup column.
 * Uses discovered metadata if available, falls back to column logical name.
 */
function _resolveNavProp(navPropMap: Record<string, string>, columnLogical: string): string {
  return navPropMap[columnLogical] ?? columnLogical;
}

// ---------------------------------------------------------------------------
// MatterService class
// ---------------------------------------------------------------------------

export class MatterService {
  private readonly _dataService: IDataService;
  private readonly _entityService: EntityCreationService;
  /** Drives the BFF create (`createRecordViaBffWithWarnings`) and the post-create access sync in `createMatter`. */
  private readonly _authenticatedFetch: AuthenticatedFetchFn;
  private readonly _bffBaseUrl: string;

  constructor(
    dataService: IDataService,
    authenticatedFetch: AuthenticatedFetchFn,
    bffBaseUrl: string,
    private readonly _containerId?: string,
    /**
     * AAD tenant ID. No longer read: the server queues post-upload RAG indexing (bff-performance-r1, FR-02), so the
     * client sends no index request. Kept so existing hosts keep compiling.
     */
    _tenantId?: string,
    /**
     * The fetch the nav-prop discovery (`discoverNavProps`) runs through (spaarkeai-mcp-bff-api-r3 task 030, FR-04g): a
     * host with no Dataverse session answers the metadata request itself. Omitted: the global fetch, as before.
     */
    private readonly _navPropFetch?: typeof fetch
  ) {
    this._dataService = dataService;
    this._authenticatedFetch = authenticatedFetch;
    this._bffBaseUrl = bffBaseUrl;
    // EntityCreationService expects IWebApiWithCreate which has createRecord returning { id: string }.
    // Wrap IDataService to adapt createRecord return type.
    const webApiAdapter = createWebApiFromDataService(dataService);
    this._entityService = new EntityCreationService(webApiAdapter, authenticatedFetch, bffBaseUrl);
  }

  /**
   * Full matter creation flow:
   *   1. Create the sprk_matter record through the BFF child-records route (user-entered values only)
   *   2. Upload files to SPE via BFF (using EntityCreationService)
   *   3. Create sprk_document records linking files to the matter
   *   4. Execute selected follow-on actions
   *
   * Returns ICreateMatterResult -- never throws.
   *
   * Field-mapping write path (project field-mapping-server-write-path-r1, task 021, FR-16): the
   * payload holds ONLY what the user entered or picked. This method does not map fields, generate a
   * matter number, resolve an owner or default a search index -- the server does each of them in the
   * one create (fill-only mapping FR-02, owner FR-09, search index FR-38/FR-40, number I-11: the
   * platform autonumber). A mapped value the caller may not write is dropped by the server with a
   * warning, which arrives in `warnings`.
   *
   * @param form Form state captured by the wizard.
   * @param uploadedFiles Files to upload to SPE after the matter is created.
   * @param followOnActions Optional follow-on workflow steps (assign counsel, etc.).
   * @param onUploadProgress Optional callback fired during SPE file uploads.
   * @param association Optional parent record selected via the wizard's AssociateToStep
   *   (Project/Account today; same-entity Matter parents are not precluded, ADR-024). It is sent to
   *   the route as the explicit `mappingSource` (`?mappingSourceEntity=&mappingSourceId=`), because
   *   the matter payload carries no filing key the server could infer the source from. The body
   *   never carries it. When omitted, no source is named and the server maps nothing.
   */
  async createMatter(
    form: ICreateMatterFormState,
    uploadedFiles: IUploadedFile[],
    followOnActions: IFollowOnActions,
    onUploadProgress?: (progress: IUploadProgress) => void,
    association?: AssociationResult | null
  ): Promise<ICreateMatterResult> {
    const warnings: string[] = [];

    // -- Step 1: Create Dataverse record --
    let matterId: string;

    // Discover correct OData navigation property names from entity metadata
    // (shared discovery + column-keyed adapter — task 016).
    const navPropMap = toNavPropMap(await discoverNavProps('sprk_matter', this._navPropFetch));

    // Build full entity payload with scalar fields + lookup bindings
    const entity: Record<string, unknown> = {
      sprk_mattername: form.matterName.trim(),
    };
    if (form.summary && form.summary.trim() !== '') {
      entity['sprk_matterdescription'] = form.summary.trim();
    }
    // 🔴 The `entity['sprk_containerid'] = this._containerId` write that stood here was DELETED
    // 2026-09-03 by task 076 (harmful write "W1", second half). Do not reintroduce it.
    //
    // W1 was originally scoped as "delete `applyDefaultContainerId`" — but deleting only that would
    // have left THIS write alive and W1 unfixed. This assignment ran FIRST, deliberately, so that
    // the INV-5 guard inside the BU cascade would treat it as an explicit override and preserve it.
    // The two were a pair: the helper was the fallback, this was the primary.
    //
    // The value is the container the HOST resolved when the wizard opened, from the acting user's
    // business unit. Stamping it on the row asserts a storage location the client has no authority
    // to choose, and for a secure record it is simply the wrong one.
    //
    // Nothing is lost: `RecordContainerResolver.ResolveForRecordAsync` reads the record's own
    // `sprk_containerid` first and falls back to the record's `owningbusinessunit` container — which
    // for a non-secure matter is the SAME value this used to write. For a secure record the column
    // is stamped SERVER-side by provisioning, which is the only authority that should write it.

    // Task 021 (FR-16): the payload is the user's own values -- nothing else.
    //   - The BU cascade (`sprk_searchindexname`, the `sprk_ai_search_index` bind) is NOT written: both columns are the
    //     server's on a matter (FR-38; `RecordTableRule.SearchIndexed`), and since task 041 (FR-40) the index follows the
    //     content type. The server drops either from a caller's payload, so sending them could only be noise.
    //   - `sprk_matternumber` is NOT generated (was the matter type code plus six random digits): the platform autonumber issues it (I-11,
    //     owner decision 2026-10-02, task 076), and the route refuses a caller-supplied number.
    //   - `sprk_containerid` stays unwritten (task 076 W1); the server derives the container from the record.
    //   - No owner, owning team or impersonation value (FR-09): the BFF decides ownership from the caller.

    // Add lookup bindings using discovered nav-prop names
    const lookups: Array<{ col: string; entitySet: string; guid: string }> = [];
    if (form.matterTypeId)
      lookups.push({ col: 'sprk_mattertype', entitySet: 'sprk_mattertype_refs', guid: form.matterTypeId });
    if (form.practiceAreaId)
      lookups.push({ col: 'sprk_practicearea', entitySet: 'sprk_practicearea_refs', guid: form.practiceAreaId });
    if (form.assignedAttorneyId)
      lookups.push({ col: 'sprk_assignedattorney1', entitySet: 'contacts', guid: form.assignedAttorneyId });
    if (form.assignedParalegalId)
      lookups.push({ col: 'sprk_assignedparalegal1', entitySet: 'contacts', guid: form.assignedParalegalId });
    if (form.assignedOutsideCounselId)
      lookups.push({
        col: 'sprk_assignedlawfirm1',
        entitySet: 'sprk_organizations',
        guid: form.assignedOutsideCounselId,
      });

    for (const lk of lookups) {
      const navProp = navPropMap[lk.col] ?? lk.col;
      // cleanGuid: some sources (Xrm picker/lookupObjects, created-record ids) return
      // registry-format GUIDs wrapped in braces ("{GUID}"). Dataverse rejects
      // `({GUID})` in the key predicate with "Bad Request - Error in query syntax."
      entity[`${navProp}@odata.bind`] = `/${lk.entitySet}(${cleanGuid(lk.guid)})`;
    }

    try {
      console.info('[MatterService] createRecord payload:', JSON.stringify(entity, null, 2));
      // Task 021 (FR-16): the create goes to the BFF child-records route, never to Xrm.WebApi. The server maps the
      // fields fill-only (the user's own value wins), owns the record by the caller's business-unit team, and the
      // platform autonumber issues the matter number. The AssociateToStep selection is the explicit mapping source; it
      // travels in the query string, so the body stays the user's own values. A server warning (a source that could not
      // be read, a mapped value that was not written) is shown like any other.
      const created = await createRecordViaBffWithWarnings(
        this._authenticatedFetch,
        this._bffBaseUrl,
        'sprk_matter',
        entity,
        association?.recordId && association.entityType
          ? { mappingSource: { entity: association.entityType, id: association.recordId } }
          : undefined
      );
      matterId = created.id;
      warnings.push(...created.warnings);
      console.info('[MatterService] createRecord success, matterId:', matterId);
    } catch (err) {
      console.error('[MatterService] createRecord error:', err);
      // #2382: a privilege refusal becomes one plain sentence; the full error is logged above.
      // The matter is a root create (no parent): the route's uniform not-found can only be a selected value.
      const described = describeWebApiCreateError(err, 'matter', { rootCreate: true });
      const message = described.message;
      return {
        status: 'error',
        errorMessage: described.isAccessDenied ? message : `Failed to create matter record: ${message}`,
        warnings: [],
      };
    }

    // The matter's "Assigned *" people get their access from the create above, not from a client call: on a root create
    // the server grants the maker's own Assigned-To share inside the request and queues the full I-12 L1 pass for every
    // other subject (tasks 049/049b; the queue's own failure runs the full pass inline, the reconciliation job is the
    // backstop). So there is no client access sync here (task 021 fix round 1; the work-assignment wizard dropped its call
    // the same way, task 046) and an assigned attorney or paralegal may see the matter a moment after the wizard closes.

    // -- Steps 2 and 3, overlapped (bff-performance-r1 FR-03, task 033) --
    //
    // Each step starts as soon as its own inputs exist: the files' chains (upload → document → attach per file) and the
    // follow-on actions run together once the matter exists. A send that attaches wizard files waits for their documents;
    // a send without them never does. "Distribute summary" and "send email" go out together. Both sends are filed under
    // the matter, so — as before — they start after the counsel update when that is chosen. Warnings are collected per
    // step and pushed below in the order the steps used to run, whatever order they finish in.
    const filesStep = this._fileWizardDocuments(matterId, form, uploadedFiles, onUploadProgress);
    const counselStep = followOnActions.assignCounsel
      ? this._assignCounsel(matterId, followOnActions.assignCounsel, navPropMap)
      : Promise.resolve(undefined);
    const draftSummary = followOnActions.draftSummary;
    const summaryStep = draftSummary
      ? counselStep.then(() => this._distributeSummary(matterId, form.matterName, draftSummary))
      : Promise.resolve(undefined);
    const sendEmail = followOnActions.sendEmail;
    const emailStep = sendEmail
      ? (emailAttachesWizardFiles(sendEmail.email, uploadedFiles)
          ? Promise.all([counselStep, filesStep]).then(([, files]) => files.documentIdByFileId)
          : counselStep.then(() => ({}))
        ).then(documentIdByFileId =>
          this._sendFollowOnEmail(matterId, form, uploadedFiles, sendEmail, documentIdByFileId)
        )
      : Promise.resolve(undefined);

    // Every step settles before any result is read, so no request is left running behind a returned result.
    await Promise.allSettled([filesStep, counselStep, summaryStep, emailStep]);
    const files = await filesStep;
    const counselResult = await counselStep;
    const summaryResult = await summaryStep;
    const emailWarnings = await emailStep;
    // The Document Profile requests went out when the last document existed; the Finish ends after them.
    await files.documentProfile;

    warnings.push(...files.warnings);
    if (counselResult && !counselResult.success) {
      warnings.push(counselResult.warning ?? 'Failed to assign counsel. Please assign manually.');
    }
    if (summaryResult && !summaryResult.success) {
      warnings.push(summaryResult.warning ?? 'Failed to distribute summary email. Please send manually.');
    }
    if (emailWarnings) warnings.push(...emailWarnings);

    return {
      status: warnings.length > 0 ? 'partial' : 'success',
      matterId,
      matterName: form.matterName.trim(),
      warnings,
    };
  }

  // -- Private helpers --

  /**
   * Upload the wizard files against the matter and file each as a `sprk_document` under it, one chain per file
   * (`uploadAndCreateDocuments`). The `sprk_document` → matter nav-prop is discovered while the uploads run. Returns the
   * step's warnings in the order the step always produced them, the document per wizard file (#3897: the Finish email
   * attaches the chosen ones), and the Document Profile requests to await.
   *
   * Task 076: the upload is keyed on the MATTER, not on a container this service resolved when the wizard opened, so a
   * caller whose business unit has no container stamped still uploads: the server resolves one from the matter itself.
   * No indexing call (bff-performance-r1, FR-02): the server queues the RAG indexing job when a file is attached to its
   * document, and a final failure reaches the uploader as a notification.
   */
  private async _fileWizardDocuments(
    matterId: string,
    form: ICreateMatterFormState,
    uploadedFiles: IUploadedFile[],
    onUploadProgress: ((progress: IUploadProgress) => void) | undefined
  ): Promise<{ warnings: string[]; documentIdByFileId: Record<string, string>; documentProfile: Promise<void> }> {
    const warnings: string[] = [];
    if (uploadedFiles.length === 0) {
      return { warnings, documentIdByFileId: {}, documentProfile: Promise.resolve() };
    }

    const {
      upload: uploadResult,
      documents: linkResult,
      documentProfile,
    } = await this._entityService.uploadAndCreateDocuments(
      { entityLogicalName: 'sprk_matter', recordId: matterId },
      uploadedFiles,
      {
        parentEntityName: 'sprk_matters',
        parentEntityId: matterId,
        // Discovered during the uploads; each document create waits for it.
        navigationProperty: discoverNavProps('sprk_document', this._navPropFetch).then(entries =>
          _resolveNavProp(toNavPropMap(entries), 'sprk_matter')
        ),
        // No `containerId`: `sprk_graphdriveid` comes from the drive the SERVER reported on each upload result,
        // which is the only value that can be trusted to say where the bytes actually landed.
        options: { parentRecordName: form.matterName.trim() },
      },
      onUploadProgress
    );

    if (!uploadResult.success) {
      warnings.push(
        `File upload failed (${uploadResult.failureCount} of ${uploadedFiles.length}). ` +
          'Files can be added from the matter record.'
      );
    } else if (linkResult.warnings.length > 0) {
      warnings.push(...linkResult.warnings);
    }

    if (uploadResult.failureCount > 0 && uploadResult.successCount > 0) {
      warnings.push(
        `${uploadResult.failureCount} file(s) failed to upload: ` + uploadResult.errors.map(e => e.fileName).join(', ')
      );
    }

    return { warnings, documentIdByFileId: linkResult.documentIdByClientFileId ?? {}, documentProfile };
  }

  /**
   * The Finish email (task 182, D-219) with the wizard files the user kept attached as the documents created from them
   * (#3897). A chosen file whose upload or document create failed is left out and named in a warning. Returns the
   * warnings in their old order: the left-out files, then a failed send.
   */
  private async _sendFollowOnEmail(
    matterId: string,
    form: ICreateMatterFormState,
    uploadedFiles: IUploadedFile[],
    sendEmail: NonNullable<IFollowOnActions['sendEmail']>,
    documentIdByFileId: Record<string, string>
  ): Promise<string[]> {
    const warnings: string[] = [];
    const withFiles = attachWizardFilesToEmail(sendEmail.email, uploadedFiles, documentIdByFileId);
    if (withFiles.warning) warnings.push(withFiles.warning);
    const emailResult = await sendComposedEmail(withFiles.email, {
      associations: [{ entityType: 'sprk_matter', entityId: matterId, entityName: form.matterName.trim() }],
      authenticatedFetch: this._authenticatedFetch,
      bffBaseUrl: this._bffBaseUrl,
      onResolveShareLink: sendEmail.onResolveShareLink,
    });
    if (!emailResult.success) {
      warnings.push(emailResult.warning ?? 'The email was not sent. Send it from the matter.');
    }
    return warnings;
  }

  private async _assignCounsel(
    matterId: string,
    input: IAssignCounselInput,
    navPropMap: Record<string, string>
  ): Promise<{ success: boolean; warning?: string }> {
    try {
      const navProp = _resolveNavProp(navPropMap, 'sprk_assignedlawfirm1');
      const updatePayload: Record<string, unknown> = {
        [`${navProp}@odata.bind`]: `/contacts(${cleanGuid(input.contactId)})`,
      };
      await this._dataService.updateRecord('sprk_matter', matterId, updatePayload);
      return { success: true };
    } catch (err) {
      const message = err instanceof Error ? err.message : 'Unknown error';
      return {
        success: false,
        warning: `Could not assign counsel (${message}). Please assign from the matter record.`,
      };
    }
  }

  private async _distributeSummary(
    matterId: string,
    matterName: string,
    input: IDraftSummaryInput
  ): Promise<{ success: boolean; warning?: string }> {
    if (input.recipientEmails.length === 0) {
      return { success: true };
    }

    return this._entityService.sendEmail({
      to: input.recipientEmails,
      subject: `Matter Summary: ${matterName}`,
      body: `Summary distribution for matter "${matterName}" to: ${input.recipientEmails.join('; ')}`,
      associations: [{ entityType: 'sprk_matter', entityId: matterId, entityName: matterName }],
    });
  }
}

// ---------------------------------------------------------------------------
// Contact search helper (for lookup fields)
// ---------------------------------------------------------------------------

/**
 * Search contact records by name fragment.
 * Uses standard Dataverse contact entity (fullname, emailaddress1).
 * Returns up to 10 matching contacts.
 * Throws on error -- callers should handle gracefully.
 */
export async function searchContacts(dataService: IDataService, nameFilter: string): Promise<IContact[]> {
  if (!nameFilter || nameFilter.trim().length < 2) {
    return [];
  }

  const safeFilter = nameFilter.trim().replace(/'/g, "''");
  const query =
    `?$select=contactid,fullname,emailaddress1` +
    `&$filter=contains(fullname,'${safeFilter}')` +
    `&$orderby=fullname asc` +
    `&$top=10`;

  console.info('[MatterService] searchContacts query:', 'contact', query);
  try {
    const result = await dataService.retrieveMultipleRecords('contact', query);
    console.info('[MatterService] searchContacts results:', result.entities.length);
    // Map to IContact shape for backward compatibility
    return result.entities.map(e => ({
      sprk_contactid: e['contactid'] as string,
      sprk_name: e['fullname'] as string,
      sprk_email: (e['emailaddress1'] as string) || '',
    }));
  } catch (err) {
    console.error('[MatterService] searchContacts error:', err);
    throw err;
  }
}

// Contact lookup for LookupField: re-exported from the canonical shared implementation
// (services/userLookup: active contacts only, matches name or email) instead of a second copy (#2866).
export { searchContactsAsLookup } from '../../services/userLookup';

// ---------------------------------------------------------------------------
// Matter Type search helper
// ---------------------------------------------------------------------------

/**
 * Search sprk_mattertype records by name fragment.
 * Returns up to 10 matching matter types as ILookupItem.
 */
export async function searchMatterTypes(dataService: IDataService, nameFilter: string): Promise<ILookupItem[]> {
  if (!nameFilter || nameFilter.trim().length < 1) {
    return [];
  }

  const safeFilter = nameFilter.trim().replace(/'/g, "''");
  const query =
    `?$select=sprk_mattertype_refid,sprk_mattertypename` +
    `&$filter=contains(sprk_mattertypename,'${safeFilter}')` +
    `&$orderby=sprk_mattertypename asc` +
    `&$top=10`;

  console.info('[MatterService] searchMatterTypes query:', 'sprk_mattertype_ref', query);
  try {
    const result = await dataService.retrieveMultipleRecords('sprk_mattertype_ref', query);
    console.info('[MatterService] searchMatterTypes results:', result.entities.length, result.entities);
    return result.entities.map(e => ({
      id: e['sprk_mattertype_refid'] as string,
      name: e['sprk_mattertypename'] as string,
    }));
  } catch (err) {
    console.error('[MatterService] searchMatterTypes error:', err);
    throw err;
  }
}

// ---------------------------------------------------------------------------
// Practice Area search helper
// ---------------------------------------------------------------------------

/**
 * Search sprk_practicearea records by name fragment.
 * Returns up to 10 matching practice areas as ILookupItem.
 */
export async function searchPracticeAreas(dataService: IDataService, nameFilter: string): Promise<ILookupItem[]> {
  if (!nameFilter || nameFilter.trim().length < 1) {
    return [];
  }

  const safeFilter = nameFilter.trim().replace(/'/g, "''");
  const query =
    `?$select=sprk_practicearea_refid,sprk_practiceareaname` +
    `&$filter=contains(sprk_practiceareaname,'${safeFilter}')` +
    `&$orderby=sprk_practiceareaname asc` +
    `&$top=10`;

  console.info('[MatterService] searchPracticeAreas query:', 'sprk_practicearea_ref', query);
  try {
    const result = await dataService.retrieveMultipleRecords('sprk_practicearea_ref', query);
    console.info('[MatterService] searchPracticeAreas results:', result.entities.length, result.entities);
    return result.entities.map(e => ({
      id: e['sprk_practicearea_refid'] as string,
      name: e['sprk_practiceareaname'] as string,
    }));
  } catch (err) {
    console.error('[MatterService] searchPracticeAreas error:', err);
    throw err;
  }
}

// ---------------------------------------------------------------------------
// AI draft summary helper (used by CreateRecordStep; the DraftSummaryStep it was written for was retired by ontology task 184)
// ---------------------------------------------------------------------------

export interface IAiDraftSummaryResponse {
  /** The generated summary text. Empty when the draft failed (see {@link isFallback}). */
  summary: string;
  /**
   * True when no draft could be produced (no host, HTTP failure such as 429 rate limit or 503 AI disabled,
   * timeout, network error, error chunk, empty stream). `summary` is then empty and the caller must leave the
   * user's existing text untouched and tell the user the AI draft is unavailable.
   */
  isFallback?: boolean;
}

/** The user-facing line a step shows when {@link IAiDraftSummaryResponse.isFallback} is true. No raw error text. */
export const AI_DRAFT_UNAVAILABLE_MESSAGE = 'AI draft is unavailable right now. Try again later.';

const AI_DRAFT_FAILED: IAiDraftSummaryResponse = { summary: '', isFallback: true };

export interface StreamAiSummaryCallbacks {
  onProgress?: (stepId: string) => void;
}

/** Which record the shared AI-draft endpoint writes a description for. */
export type AiDraftRecordKind = 'matter' | 'project';

/** The fields the draft is written from. For a matter `name`/`type` are the matter's; for a project, the project's. */
export interface IAiDraftRequest {
  kind: AiDraftRecordKind;
  name: string;
  type: string;
  practiceArea: string;
}

/**
 * Streams the BFF AI endpoint to generate a draft description for a matter or a project (SSE).
 * One helper serves both Create wizards (the endpoint is POST /api/workspace/matters/ai-summary;
 * a project adds `recordKind: 'project'`, a matter's body is unchanged from before task 239).
 * Fires onProgress callbacks as the backend emits progress events.
 * When the endpoint is unavailable or fails, resolves `{ summary: '', isFallback: true }` (never throws) so the
 * caller keeps the user's text and shows {@link AI_DRAFT_UNAVAILABLE_MESSAGE}.
 *
 * @param request - The record kind and the fields to draft from
 * @param callbacks - SSE progress callbacks
 * @param signal - Optional abort signal
 * @param authenticatedFetch - Authenticated fetch function for BFF API calls
 * @param bffBaseUrl - BFF API base URL
 */
export async function streamAiDraftDescription(
  request: IAiDraftRequest,
  callbacks: StreamAiSummaryCallbacks = {},
  signal?: AbortSignal,
  authenticatedFetch?: ResponseFetchFn,
  bffBaseUrl?: string
): Promise<IAiDraftSummaryResponse> {
  const { onProgress } = callbacks;
  const { kind, name, type, practiceArea } = request;

  // If no authenticatedFetch is provided, there is no draft to return
  if (!authenticatedFetch || !bffBaseUrl) {
    return AI_DRAFT_FAILED;
  }

  try {
    // task 045 (FR-P3-06, NFR-08): the canonical readSseStream + parseSseEvent
    // own the fetch/reader/buffer/`data:`-parse machinery; the caller's
    // authenticatedFetch is supplied as fetchImpl (it owns auth per ADR-028).
    // Per-chunk handling preserved verbatim; ANY failure (HTTP non-OK, empty
    // body, network, error chunk) lands in the catch below → graceful fallback,
    // exactly as before. The server's `data: [DONE]` terminator parses to null
    // and is skipped (the stream closes right after it).
    let resultSummary: string | null = null;

    await readSseStream({
      url: `${bffBaseUrl}/api/workspace/matters/ai-summary`,
      body:
        kind === 'project'
          ? { recordKind: 'project', projectName: name, projectType: type, practiceArea }
          : { matterName: name, matterType: type, practiceArea },
      fetchImpl: (url, init) => authenticatedFetch(url, init),
      signal,
      onLine: (line: string) => {
        const chunk = parseSseEvent(line) as unknown as {
          type?: string;
          step?: string;
          content?: string;
        } | null;
        if (!chunk) return;

        if (chunk.type === 'progress' && chunk.step && onProgress) {
          onProgress(chunk.step);
        } else if (chunk.type === 'result' && chunk.content) {
          try {
            // eslint-disable-next-line @typescript-eslint/no-explicit-any
            const parsed = JSON.parse(chunk.content) as any;
            if (parsed?.summary) resultSummary = String(parsed.summary);
          } catch {
            /* skip malformed result */
          }
        } else if (chunk.type === 'error') {
          throw new Error(chunk.content ?? 'Summary generation failed');
        }
      },
    });

    return resultSummary ? { summary: resultSummary } : AI_DRAFT_FAILED;
  } catch {
    return AI_DRAFT_FAILED;
  }
}

/**
 * Streams the BFF AI endpoint to generate a draft matter summary (SSE) — the matter form of
 * {@link streamAiDraftDescription}.
 *
 * @param matterName - Name of the matter
 * @param matterType - Type of the matter
 * @param practiceArea - Practice area
 * @param callbacks - SSE progress callbacks
 * @param signal - Optional abort signal
 * @param authenticatedFetch - Authenticated fetch function for BFF API calls
 * @param bffBaseUrl - BFF API base URL
 */
export async function streamAiDraftSummary(
  matterName: string,
  matterType: string,
  practiceArea: string,
  callbacks: StreamAiSummaryCallbacks = {},
  signal?: AbortSignal,
  authenticatedFetch?: ResponseFetchFn,
  bffBaseUrl?: string
): Promise<IAiDraftSummaryResponse> {
  return streamAiDraftDescription(
    { kind: 'matter', name: matterName, type: matterType, practiceArea },
    callbacks,
    signal,
    authenticatedFetch,
    bffBaseUrl
  );
}

/**
 * @deprecated Use streamAiDraftSummary for SSE-based progress feedback.
 * Calls the BFF AI endpoint to generate a draft matter summary (REST, no progress).
 *
 * @param matterName - Name of the matter
 * @param matterType - Type of the matter
 * @param practiceArea - Practice area
 * @param authenticatedFetch - Authenticated fetch function for BFF API calls
 * @param bffBaseUrl - BFF API base URL
 */
export async function fetchAiDraftSummary(
  matterName: string,
  matterType: string,
  practiceArea: string,
  authenticatedFetch?: ResponseFetchFn,
  bffBaseUrl?: string
): Promise<IAiDraftSummaryResponse> {
  return streamAiDraftSummary(matterName, matterType, practiceArea, {}, undefined, authenticatedFetch, bffBaseUrl);
}

// ---------------------------------------------------------------------------
// Organization search helper (for Outside Counsel lookup)
// ---------------------------------------------------------------------------

/**
 * Search sprk_organization records by name fragment.
 * Returns up to 10 matching organizations as ILookupItem.
 */
export async function searchOrganizationsAsLookup(
  dataService: IDataService,
  nameFilter: string
): Promise<ILookupItem[]> {
  if (!nameFilter || nameFilter.trim().length < 2) {
    return [];
  }

  const safeFilter = nameFilter.trim().replace(/'/g, "''");
  const query =
    `?$select=sprk_organizationid,sprk_organizationname` +
    `&$filter=contains(sprk_organizationname,'${safeFilter}')` +
    `&$orderby=sprk_organizationname asc` +
    `&$top=10`;

  console.info('[MatterService] searchOrganizations query:', 'sprk_organization', query);
  try {
    const result = await dataService.retrieveMultipleRecords('sprk_organization', query);
    console.info('[MatterService] searchOrganizations results:', result.entities.length);
    return result.entities.map(e => ({
      id: e['sprk_organizationid'] as string,
      name: e['sprk_organizationname'] as string,
    }));
  } catch (err) {
    console.error('[MatterService] searchOrganizations error:', err);
    throw err;
  }
}

// ---------------------------------------------------------------------------
// User search helper (for the Send Email follow-on -- lookup systemuser table)
// ---------------------------------------------------------------------------

// Re-exported from the canonical shared implementation (services/userLookup) rather
// than kept as a second copy here (#2866). Existing imports from this module keep working.
export { searchUsersAsLookup } from '../../services/userLookup';
