/**
 * uploadOrchestrator.ts
 *
 * Coordinates the 4-phase upload pipeline for the DocumentUploadWizard:
 *
 *   Phase 1: Upload files to SPE via MultiFileUploadService (parallel)
 *   Phase 2: Create sprk_document records in Dataverse via DocumentRecordService
 *   Phase 3: Kick off Document Profile playbook (background, non-blocking)
 *   Phase 4: Fire-and-forget RAG indexing POST /api/ai/rag/index-file
 *
 * Design decisions:
 *   - Per-file error isolation: one file failure does not abort the batch
 *   - Progress callbacks for per-file status updates
 *   - Phases 3 & 4 are fire-and-forget (don't block wizard completion)
 *   - Chunked upload detection: files > threshold use upload session (future)
 *
 * @see ADR-007  - All SPE operations through BFF API
 * @see ADR-013  - AI Architecture (RAG indexing)
 */

import type {
    ITokenProvider,
    IDataverseClient,
    ILogger,
    SpeFileMetadata,
    ParentContext,
    DocumentFormData,
    CreateResult,
    EntityDocumentConfig,
    UploadFilesResult,
    UploadTarget,
    ParentBinding,
} from "@spaarke/ui-components/services/document-upload";
import {
    FileUploadService,
    MultiFileUploadService,
    NavMapClient,
    DocumentRecordService,
    resolveParentBinding,
    withBffChildCreates,
    consoleLogger,
} from "@spaarke/ui-components/services/document-upload";
import type { EntityConfigResolver } from "@spaarke/ui-components/services/document-upload";
// SdapApiClient is the shared upload client. On 2026-09-03 ui-components' own parallel SdapApiClient
// was deleted in favour of @spaarke/sdap-client's; on 2026-11-24 (DEF-001) that package was folded
// back into ui-components (services/sdap), so there is still exactly one, imported from the main barrel.
import { cleanGuid, SdapApiClient, type ConflictBehaviorOption } from "@spaarke/ui-components";
import { buildRagIndexFileBody } from "./ragIndexFileBody";
import { labelWithArticle } from "../entityLabel";

import { authenticatedFetch } from "@spaarke/auth";

// ---------------------------------------------------------------------------
// Types
// ---------------------------------------------------------------------------

/** Per-file status during the orchestrated upload pipeline. */
export type FileUploadPhase =
    | "queued"
    | "uploading"
    | "creating-record"
    | "profiling"
    | "complete"
    | "error";

/** Progress update emitted by the orchestrator for each file. */
export interface OrchestratorFileProgress {
    /** File name (correlates to the original File object). */
    fileName: string;
    /** Current phase in the pipeline. */
    phase: FileUploadPhase;
    /** Upload progress percentage (0-100, only meaningful during "uploading"). */
    uploadPercent: number;
    /** Error message if phase is "error". */
    errorMessage?: string;
    /** Created Dataverse record ID (populated after Phase 2). */
    documentRecordId?: string;
    /**
     * Present when this file stopped on a NAME COLLISION rather than a real failure.
     *
     * Nothing was written to SPE, so the row can offer "Keep both" (task 171: no replace) and the
     * caller re-invokes {@link orchestrateUpload} for just this file with the chosen
     * `conflictBehavior`.
     */
    nameConflict?: { fileName: string };
}

/** Overall result of the orchestrated upload. */
export interface OrchestratorResult {
    /** True if at least one file completed all phases successfully. */
    success: boolean;
    /** Total files attempted. */
    totalFiles: number;
    /** Files that completed all phases. */
    successCount: number;
    /** Files that failed at any phase. */
    failureCount: number;
    /** Per-file detailed results. */
    fileResults: OrchestratorFileResult[];
}

/** Detailed result for a single file across all phases. */
export interface OrchestratorFileResult {
    fileName: string;
    /** SPE metadata (populated after Phase 1 upload). */
    speMetadata?: SpeFileMetadata;
    /** Dataverse record creation result (populated after Phase 2). */
    createResult?: CreateResult;
    /** Whether this file completed successfully through all critical phases (1 & 2). */
    success: boolean;
    /** Error message if any critical phase failed. */
    errorMessage?: string;
    /**
     * The server's non-fatal warnings on this file's document create (a mapping source it could not read, a mapped value
     * it did not write). Present only when non-empty; the file still succeeded.
     */
    warnings?: string[];
    /** Set when the file stopped on a recoverable name collision — see OrchestratorFileProgress. */
    nameConflict?: { fileName: string };
}

/** Configuration for the upload orchestrator. */
export interface UploadOrchestratorConfig {
    /** BFF API base URL. */
    bffBaseUrl: string;
    /** Token provider for BFF API calls (SPE operations). */
    bffTokenProvider: ITokenProvider;
    /** Dataverse client for record operations. */
    dataverseClient: IDataverseClient;
    /** Entity config resolver for DocumentRecordService. */
    entityConfigResolver: EntityConfigResolver;
    /** Parent context (entity type, ID, container). */
    parentContext: ParentContext;
    /** Azure AD tenant ID — required for RAG indexing (Phase 4). */
    tenantId?: string;
    /** Logger implementation. */
    logger?: ILogger;
    /** Callback invoked on 401 to clear token caches. */
    onUnauthorized?: () => void;
}

// ---------------------------------------------------------------------------
// Upload target (task 076)
// ---------------------------------------------------------------------------

/**
 * Map the wizard's parent context onto the upload contract the bytes go out on.
 *
 * The wizard has exactly two branches and they are decided by the SAME condition
 * `DocumentRecordService` already uses to decide whether to bind a parent lookup — so a file can
 * never be uploaded against one record and filed under another.
 *
 *   · a parent was resolved (associate branch)  -> `PUT /api/obo/records/{entity}/{id}/files/{path}`
 *   · the user skipped associate                -> `PUT /api/obo/me/files/{path}`
 *
 * The GUID is normalized because the server route is constrained `{recordId:guid}`: a brace-wrapped
 * id would MISS the route and 404, surfacing as a bare "upload failed" with no clue why. Ids reach
 * this wizard from `Xrm.Utility.lookupObjects` and from URL parameters, both of which produce
 * brace-wrapped values.
 */
export function resolveUploadTarget(parentContext: ParentContext): UploadTarget {
    const entity = parentContext.parentEntityName?.trim() ?? "";
    const recordId = cleanGuid(parentContext.parentRecordId ?? "");

    if (!entity || !recordId) {
        return { kind: "no-record" };
    }
    return { kind: "record", entityLogicalName: entity, recordId };
}

// ---------------------------------------------------------------------------
// Parent preflight (#3355)
// ---------------------------------------------------------------------------

/**
 * Outcome of {@link checkUploadParent}. `unsupported` = the parent's type has no document lookup (the
 * record can never be created); `unavailable` = the answer could not be obtained (network, auth, server),
 * so the caller may retry.
 */
export type UploadParentCheck =
    | { ok: true; binding?: ParentBinding }
    | { ok: false; reason: "unsupported" | "unavailable"; message: string };

/**
 * True when a failed parent lookup means the parent type is one `sprk_document` cannot bind to: no entity config, or
 * NavMap answering its own "relationship not found" 404 (`NavMapEndpoints`: "Lookup navigation not found for {child}.{relationship}",
 * carried on `originalMessage`). Any other 404 (a wrong base URL, a proxy page) does not prove the type is unsupported, so
 * it is reported as "unavailable"; the upload is refused either way (fail closed).
 */
function isUnsupportedParentError(error: unknown): boolean {
    const e = error as { name?: string; status?: number; originalMessage?: string } | null;
    if (e?.name === "UnsupportedParentError") return true;
    return e?.status === 404 && /^Lookup navigation not found for /.test(e.originalMessage ?? "");
}

async function checkParentWith(
    navMapClient: NavMapClient,
    config: Pick<UploadOrchestratorConfig, "entityConfigResolver" | "parentContext" | "logger">,
): Promise<UploadParentCheck> {
    const target = resolveUploadTarget(config.parentContext);
    if (target.kind === "no-record") {
        // Unfiled upload: no lookup is bound, so there is no parent type to refuse.
        return { ok: true };
    }
    try {
        const binding = await resolveParentBinding(
            navMapClient,
            config.entityConfigResolver,
            target.entityLogicalName,
            config.logger ?? consoleLogger,
        );
        return { ok: true, binding };
    } catch (error) {
        if (isUnsupportedParentError(error)) {
            return {
                ok: false,
                reason: "unsupported",
                message: `Documents can't be uploaded to ${labelWithArticle(target.entityLogicalName)} record. No files were uploaded.`,
            };
        }
        // The cause goes to the log; the user is told what to do (there is no in-wizard retry).
        (config.logger ?? consoleLogger).warn("UploadOrchestrator", "Parent lookup could not be confirmed", error);
        return {
            ok: false,
            reason: "unavailable",
            message:
                "Couldn't confirm that documents can be uploaded to this record, so no files were uploaded. " +
                "Close the wizard and try again in a few minutes.",
        };
    }
}

/**
 * Resolve the parent's document lookup WITHOUT uploading anything (#3355).
 *
 * The record-create step needs the parent's lookup navigation (`GET /api/navmap/sprk_document/{relationship}/lookup`).
 * Before this check ran first, a parent type with no lookup (e.g. `contact`) only failed AFTER the bytes were stored,
 * leaving a file with no document record. The wizard calls this when the parent is known (to refuse on the Add Files
 * step) and {@link orchestrateUpload} calls it again before Phase 1, so no caller can store a file it cannot file.
 */
export async function checkUploadParent(
    config: Pick<
        UploadOrchestratorConfig,
        "bffBaseUrl" | "bffTokenProvider" | "entityConfigResolver" | "parentContext" | "logger" | "onUnauthorized"
    >,
): Promise<UploadParentCheck> {
    const navMapClient = new NavMapClient({
        baseUrl: config.bffBaseUrl,
        getAccessToken: config.bffTokenProvider,
        logger: config.logger ?? consoleLogger,
        onUnauthorized: config.onUnauthorized,
    });
    return checkParentWith(navMapClient, config);
}

// `CHUNKED_UPLOAD_THRESHOLD_BYTES = 4 MB` was DELETED here 2026-09-02. It had zero references —
// no branch ever read it — but it was the third copy of a 4 MiB limit that no server ever enforced
// (`PathValidator.SmallUploadMaxBytes`, deleted in `4044286a6`, was the same fiction). The simple
// PUT this pipeline uses accepts up to 250 MB. Do not reintroduce a size constant here: the only
// honest place for an upload ceiling is the client that actually chooses a transfer strategy.

// ---------------------------------------------------------------------------
// Upload Orchestrator
// ---------------------------------------------------------------------------

/**
 * Orchestrate the full upload pipeline for a set of files.
 *
 * @param files - Files selected by the user in Step 1
 * @param config - Orchestrator configuration
 * @param onProgress - Per-file progress callback
 * @param conflictBehavior - OMIT on the first attempt: the BFF then defaults to `fail`, so a
 *   same-named file reports `nameConflict` with the existing file untouched. Pass `'rename'`
 *   (never `'replace'` — refused since task 171) only when the caller is RETRYING the files in `files` after the user chose. A
 *   retry is normally a single-file call, since one decision covers one file.
 * @returns Overall orchestration result
 */
export async function orchestrateUpload(
    files: File[],
    rawConfig: UploadOrchestratorConfig,
    onProgress?: (progress: OrchestratorFileProgress) => void,
    conflictBehavior?: ConflictBehaviorOption,
): Promise<OrchestratorResult> {
    // Normalise the parent once (the entity name is trimmed) so the preflight, the upload target, the mapping source and the
    // record create all read the same string.
    const config: UploadOrchestratorConfig = {
        ...rawConfig,
        parentContext: {
            ...rawConfig.parentContext,
            parentEntityName: rawConfig.parentContext.parentEntityName?.trim() ?? "",
        },
    };
    const logger = config.logger ?? consoleLogger;

    logger.info("UploadOrchestrator", `Starting upload pipeline for ${files.length} files`);

    // Initialize service graph.
    //
    // Auth is `authenticatedFetch` (ADR-028) — the same function this file already uses for RAG
    // indexing below — rather than `config.bffTokenProvider`. Both resolve to the same
    // SpaarkeAuthProvider token; `authenticatedFetch` additionally owns the 401 retry + cache clear
    // that `onUnauthorized` was passed in to trigger, so nothing is lost by not forwarding it here.
    // `bffTokenProvider` / `onUnauthorized` stay on the config: NavMapClient still takes them.
    const sdapClient = new SdapApiClient({
        baseUrl: config.bffBaseUrl,
        authenticatedFetch,
    });

    const fileUploadService = new FileUploadService(sdapClient, logger);
    const multiFileUploadService = new MultiFileUploadService(fileUploadService, logger);

    const navMapClient = new NavMapClient({
        baseUrl: config.bffBaseUrl,
        getAccessToken: config.bffTokenProvider,
        logger,
        onUnauthorized: config.onUnauthorized,
    });

    // UAC-r2 task 147 r1 (owner round 28 item 1): the document rows are created through the BFF (G5) — the server decides
    // their owner (the Secure Record Owners team when the parent is secure); nothing is created as the user.
    //
    // field-mapping-server-write-path-r1 (FR-16): the create sends only the user's values and the filing parent's bind.
    // The server applies the field mapping, owner and I-1 stamp. The route infers a mapping source only for a matter or
    // project create, so the parent the documents are filed under is NAMED as the mapping source (query parameters,
    // nothing added to the body). An unfiled upload names none and maps nothing.
    const parentEntity = config.parentContext.parentEntityName?.trim() ?? "";
    const parentRecordId = cleanGuid(config.parentContext.parentRecordId ?? "");
    const mappingSource = parentEntity && parentRecordId ? { entity: parentEntity, id: parentRecordId } : undefined;
    const documentRecordService = new DocumentRecordService({
        dataverseClient: withBffChildCreates(config.dataverseClient, authenticatedFetch, config.bffBaseUrl, mappingSource),
        navMapClient,
        getEntityConfig: config.entityConfigResolver,
        // unified-access-control-r2 task 166 f1: the row is created WITHOUT its SPE pointer; the BFF attaches the
        // uploaded file (POST /api/v1/documents/{id}/file) and stamps the pointer after verifying it.
        attachFile: (documentId, file) => sdapClient.attachDocumentFile(documentId, file),
        logger,
    });

    // Track per-file results
    const fileResults: OrchestratorFileResult[] = files.map((f) => ({
        fileName: f.name,
        success: false,
    }));

    // Emit initial queued status for all files
    for (const file of files) {
        onProgress?.({
            fileName: file.name,
            phase: "queued",
            uploadPercent: 0,
        });
    }

    // ── Preflight: the parent must be fileable BEFORE any byte is stored (#3355) ──
    // A parent type `sprk_document` has no lookup to would upload fine and then fail Phase 2, leaving a stored
    // file with no document record. Resolve the same lookup Phase 2 needs first; on failure nothing is uploaded.
    const parentCheck = await checkParentWith(navMapClient, config);
    if (!parentCheck.ok) {
        logger.warn("UploadOrchestrator", `Parent preflight failed (${parentCheck.reason}); nothing uploaded`);
        for (const file of files) {
            onProgress?.({
                fileName: file.name,
                phase: "error",
                uploadPercent: 0,
                errorMessage: parentCheck.message,
            });
        }
        for (const r of fileResults) {
            r.errorMessage = parentCheck.message;
        }
        return {
            success: false,
            totalFiles: files.length,
            successCount: 0,
            failureCount: files.length,
            fileResults,
        };
    }

    // ── Phase 1: Upload files to SPE ────────────────────────────────────────
    logger.info("UploadOrchestrator", "Phase 1: Uploading files to SPE");

    // Emit uploading status
    for (const file of files) {
        onProgress?.({
            fileName: file.name,
            phase: "uploading",
            uploadPercent: 0,
        });
    }

    // Task 076: the destination is the OWNING RECORD, or an explicit "there is none" — never a
    // container. `parentContext` already carries the same `(entity, id)` pair the wizard uses for
    // the Dataverse lookup binding, so the record the bytes are authorized against and the record
    // they are filed under are the same one by construction.
    //
    // "Skip associate" takes the record-less branch: the user declined a parent, so there is no
    // record to resolve a container from and the server files it in the acting user's business-unit
    // container. That is the ONLY branch that reaches `PUT /api/obo/me/files/{path}`.
    const target = resolveUploadTarget(config.parentContext);

    const uploadResult: UploadFilesResult = await multiFileUploadService.uploadFiles(
        {
            files,
            target,
            conflictBehavior,
        },
        (progress) => {
            // Map MultiFileUploadService progress to orchestrator progress
            const percent = progress.status === "complete" ? 100
                : progress.status === "failed" ? 0
                : 50; // "uploading" — no granular % from MultiFileUploadService

            onProgress?.({
                fileName: progress.currentFileName,
                phase: progress.status === "failed" ? "error" : "uploading",
                uploadPercent: percent,
                errorMessage: progress.error,
                nameConflict: progress.nameConflict,
            });
        },
    );

    // Results are attributed to the file the user PICKED (`sourceFileName`), never to the name SPE
    // stored: on a "keep both" retry SPE stores `a.docx` as `a 1.docx`, and matching on the stored
    // name left the picked file's row at "Uploading (100%)" and counted a created document as a
    // failure (owner UAT 2026-10-11, task 128). Every progress event and fileResult below is keyed
    // by the source name; the stored name is only carried in `speMetadata` / `createResult`.
    const uploads = uploadResult.uploads;

    // Mark failed uploads in fileResults
    for (const err of uploadResult.errors) {
        const idx = fileResults.findIndex((r) => r.fileName === err.fileName);
        if (idx >= 0) {
            fileResults[idx].errorMessage = err.error;
            // Carried onto both the result and the progress event: the result drives the wizard's
            // final counts, the progress event drives the row that offers the user the choice.
            fileResults[idx].nameConflict = err.nameConflict;
            onProgress?.({
                fileName: err.fileName,
                phase: "error",
                uploadPercent: 0,
                errorMessage: err.error,
                nameConflict: err.nameConflict,
            });
        }
    }

    // Mark successful uploads
    for (const { sourceFileName, metadata } of uploads) {
        const idx = fileResults.findIndex((r) => r.fileName === sourceFileName);
        if (idx >= 0) {
            fileResults[idx].speMetadata = metadata;
            onProgress?.({
                fileName: sourceFileName,
                phase: "uploading",
                uploadPercent: 100,
            });
        }
    }

    // ── Phase 2: Create Dataverse records ───────────────────────────────────
    const successfulUploads = uploads.map((u) => u.metadata);

    if (successfulUploads.length > 0) {
        logger.info("UploadOrchestrator", `Phase 2: Creating ${successfulUploads.length} Dataverse records`);

        // Emit creating-record status
        for (const { sourceFileName } of uploads) {
            onProgress?.({
                fileName: sourceFileName,
                phase: "creating-record",
                uploadPercent: 100,
            });
        }

        // Build form data — use file name as document name
        const formData: DocumentFormData = {
            documentName: "", // Will fall back to file name per file in DocumentRecordService
        };

        // No search index is resolved or sent here (field-mapping-server-write-path-r1, FR-16 / FR-40): the index
        // follows the content type and the server owns it, so neither the record payload nor the index-file body
        // carries one. The server also applies the field mapping, the owner and the I-1 stamp.
        const createResults = await documentRecordService.createDocuments(
            successfulUploads,
            config.parentContext,
            formData,
            // The binding the preflight resolved: record creation does not ask NavMap again, so a lookup that fails after
            // the files are stored cannot leave a file without its record (#3355).
            parentCheck.binding,
        );

        // Map creation results back to fileResults. `createDocuments` creates sequentially and
        // returns one result per input, in input order, so `createResults[i]` belongs to
        // `uploads[i]`. Its `fileName` is the STORED name, which is why it is not the key.
        if (createResults.length !== uploads.length) {
            logger.warn(
                "UploadOrchestrator",
                `Record create returned ${createResults.length} results for ${uploads.length} uploads; unmatched results fall back to the stored name`,
            );
        }
        const created = createResults.map((cr, i) => ({
            cr,
            sourceFileName: uploads[i]?.sourceFileName ?? cr.fileName,
        }));

        for (const { cr, sourceFileName } of created) {
            const idx = fileResults.findIndex((r) => r.fileName === sourceFileName);
            if (idx >= 0) {
                fileResults[idx].createResult = cr;
                if (cr.success) {
                    fileResults[idx].success = true;
                    fileResults[idx].errorMessage = undefined;
                    if (cr.warnings && cr.warnings.length > 0) {
                        fileResults[idx].warnings = [...cr.warnings];
                    }
                    onProgress?.({
                        fileName: sourceFileName,
                        phase: "creating-record",
                        uploadPercent: 100,
                        documentRecordId: cr.recordId,
                    });
                } else {
                    fileResults[idx].errorMessage = cr.error;
                    onProgress?.({
                        fileName: sourceFileName,
                        phase: "error",
                        uploadPercent: 100,
                        errorMessage: cr.error,
                    });
                }
            }
        }

        // ── Phase 3 & 4: Background tasks (fire-and-forget) ────────────────
        const successfulCreated = created.filter(({ cr }) => cr.success);
        const successfulRecords = successfulCreated.map(({ cr }) => cr);

        if (successfulRecords.length > 0) {
            logger.info("UploadOrchestrator", `Phase 3-4: Kicking off background tasks for ${successfulRecords.length} files`);

            const emitForSuccessful = (phase: FileUploadPhase): void => {
                for (const { cr, sourceFileName } of successfulCreated) {
                    onProgress?.({
                        fileName: sourceFileName,
                        phase,
                        uploadPercent: 100,
                        documentRecordId: cr.recordId,
                    });
                }
            };

            // Update progress to "profiling" for successful records
            emitForSuccessful("profiling");

            // Fire-and-forget: don't await, don't block wizard
            void kickOffBackgroundTasks(
                successfulRecords,
                config,
                logger,
            ).then(() => {
                // Update progress to "complete" for all successful files
                emitForSuccessful("complete");
            }).catch((err) => {
                // Background task errors are non-critical
                logger.warn("UploadOrchestrator", "Background tasks encountered errors (non-critical)", err);
                // Still mark as complete since Phases 1 & 2 succeeded
                emitForSuccessful("complete");
            });

            // Immediately mark successful records as complete (don't wait for background)
            emitForSuccessful("complete");
        }
    }

    // ── Build final result ──────────────────────────────────────────────────
    const successCount = fileResults.filter((r) => r.success).length;
    const failureCount = fileResults.filter((r) => !r.success).length;

    const result: OrchestratorResult = {
        success: successCount > 0,
        totalFiles: files.length,
        successCount,
        failureCount,
        fileResults,
    };

    logger.info("UploadOrchestrator", `Pipeline complete: ${successCount}/${files.length} successful`);

    return result;
}

// ---------------------------------------------------------------------------
// Background tasks (Phase 3 & 4)
// ---------------------------------------------------------------------------

/**
 * Kick off background tasks for successfully uploaded & recorded files.
 * These are non-blocking and non-critical.
 */
async function kickOffBackgroundTasks(
    successfulRecords: CreateResult[],
    config: UploadOrchestratorConfig,
    logger: ILogger,
): Promise<void> {
    const tasks: Promise<void>[] = [];

    for (const record of successfulRecords) {
        if (!record.recordId || !record.itemId) continue;

        // Phase 3: Document Profile — REMOVED.
        // The legacy /api/ai/tools/document-profile/enqueue endpoint no longer exists.
        // Document Profile now runs through the AI playbook system and is triggered
        // by the SummaryStep component (useAiSummary hook) during Step 2 rendering.
        // No fire-and-forget call needed here.

        // Phase 4: RAG indexing (fire-and-forget)
        // tenantId is required by the BFF /api/ai/rag/index-file endpoint.
        // Resolve from config or fall back to empty (BFF will reject with 400 if missing).
        const effectiveTenantId = config.tenantId ?? '';
        if (!effectiveTenantId) {
            logger.warn("UploadOrchestrator", `tenantId missing — RAG indexing will fail for ${record.fileName}`);
        }
        // 🔴 The `?? config.parentContext.containerId` fallback was DELETED here 2026-09-03 with the
        // record-keyed cutover. It named the container the CLIENT resolved at wizard-open time,
        // which under this contract is not where the bytes went — indexing there would read the
        // wrong drive and 404, or worse, index a same-named file that is not this one. `driveId` is
        // now always the SERVER's answer, carried through `SpeFileMetadata.driveId`. A file that
        // somehow arrives without one is SKIPPED with a warning rather than indexed at a guess.
        if (!record.driveId) {
            logger.warn(
                "UploadOrchestrator",
                `RAG indexing skipped for ${record.fileName}: the upload response carried no driveId.`,
            );
            continue;
        }

        tasks.push(
            triggerRagIndexing(
                record.driveId,
                record.itemId,
                record.fileName,
                effectiveTenantId,
                record.recordId,
                config.parentContext,
                config,
                logger,
            ).catch((err) => {
                logger.warn("UploadOrchestrator", `RAG indexing failed for ${record.fileName} (non-critical)`, err);
            }),
        );
    }

    await Promise.allSettled(tasks);
}

// Phase 3 (triggerDocumentProfile) REMOVED — the legacy endpoint
// /api/ai/tools/document-profile/enqueue no longer exists on the BFF.
// Document Profile is now handled by the AI playbook system via
// SummaryStep → useAiSummary hook during wizard Step 2 rendering.

/**
 * Phase 4: Trigger RAG indexing via BFF API.
 * POST /api/ai/rag/index-file
 *
 * Passes documentId + parentEntity so the indexed chunks are linked back to the Dataverse
 * record. Without these the chunks are orphans — present in the index but disconnected from
 * Dataverse, breaking Open / Related / Graph affordances and the sprk_searchindexed tracking
 * field on the document record.
 */
async function triggerRagIndexing(
    driveId: string,
    itemId: string,
    fileName: string,
    tenantId: string,
    documentId: string | undefined,
    parentContext: UploadOrchestratorConfig["parentContext"],
    config: UploadOrchestratorConfig,
    logger: ILogger,
): Promise<void> {
    const body = buildRagIndexFileBody({ driveId, itemId, fileName, tenantId, documentId, parentContext });
    const shortEntityType = body.parentEntity?.entityType ?? "";

    try {
        const response = await authenticatedFetch(
            "/api/ai/rag/index-file",
            {
                method: "POST",
                headers: { "Content-Type": "application/json" },
                body: JSON.stringify(body),
            },
        );

        if (response.ok) {
            logger.info(
                "UploadOrchestrator",
                `RAG indexing triggered for: ${fileName} (documentId=${documentId ?? "none"}, parent=${shortEntityType || "none"})`,
            );
        } else {
            const errorBody = await response.text().catch(() => "");
            logger.error(
                "UploadOrchestrator",
                `RAG indexing returned ${response.status} for: ${fileName} — ${errorBody.substring(0, 300)}`,
            );
        }
    } catch (err) {
        logger.error("UploadOrchestrator", `RAG indexing trigger failed for: ${fileName}`, err);
    }
}

// ---------------------------------------------------------------------------
// Entity Config (default for sprk_document parent types)
// ---------------------------------------------------------------------------

/**
 * Default entity document configurations for known parent entity types.
 * Used by the orchestrator's EntityConfigResolver.
 */
const ENTITY_CONFIGS: Record<string, EntityDocumentConfig> = {
    sprk_matter: {
        entityName: "sprk_matter",
        lookupFieldName: "sprk_matter",
        relationshipSchemaName: "sprk_matter_document",
        navigationPropertyName: "sprk_Matter",
        containerIdField: "sprk_containerid",
        displayNameField: "sprk_matternumber",
        entitySetName: "sprk_matters",
    },
    sprk_project: {
        entityName: "sprk_project",
        lookupFieldName: "sprk_project",
        relationshipSchemaName: "sprk_Project_Document_1n",
        navigationPropertyName: "sprk_Project",
        containerIdField: "sprk_containerid",
        displayNameField: "sprk_projectname",
        entitySetName: "sprk_projects",
    },
    sprk_invoice: {
        entityName: "sprk_invoice",
        lookupFieldName: "sprk_invoice",
        relationshipSchemaName: "sprk_invoice_document",
        navigationPropertyName: "sprk_Invoice",
        containerIdField: "sprk_containerid",
        displayNameField: "sprk_invoicenumber",
        entitySetName: "sprk_invoices",
    },
    account: {
        entityName: "account",
        lookupFieldName: "sprk_account",
        relationshipSchemaName: "account_document",
        containerIdField: "sprk_containerid",
        displayNameField: "name",
        entitySetName: "accounts",
    },
    contact: {
        entityName: "contact",
        lookupFieldName: "sprk_contact",
        relationshipSchemaName: "contact_document",
        containerIdField: "sprk_containerid",
        displayNameField: "fullname",
        entitySetName: "contacts",
    },
    sprk_communication: {
        entityName: "sprk_communication",
        lookupFieldName: "sprk_communication",
        relationshipSchemaName: "sprk_Communication_Document_1n",
        containerIdField: "sprk_containerid",
        displayNameField: "sprk_name",
        entitySetName: "sprk_communications",
    },
    sprk_workassignment: {
        entityName: "sprk_workassignment",
        lookupFieldName: "sprk_workassignment",
        relationshipSchemaName: "sprk_WorkAssignment_Document_1n",
        navigationPropertyName: "sprk_WorkAssignment",
        containerIdField: "sprk_containerid",
        displayNameField: "sprk_name",
        entitySetName: "sprk_workassignments",
    },
};

/**
 * Set of entity logical names that have upload configurations.
 * Used by AssociateToStep to filter the dropdown to only supported entities.
 */
export const SUPPORTED_ENTITY_TYPES = new Set(Object.keys(ENTITY_CONFIGS));

/**
 * Default entity config resolver.
 * Returns config for known parent entity types, or null for unknown types.
 */
export function defaultEntityConfigResolver(entityName: string): EntityDocumentConfig | null {
    return ENTITY_CONFIGS[entityName] ?? null;
}
