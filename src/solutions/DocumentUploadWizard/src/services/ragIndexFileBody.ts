/**
 * The one builder of the wizard's POST /api/ai/rag/index-file body, used by the Find Similar step (`findSimilarIndexing.ts`,
 * GitHub #3299). The upload itself sends no index request (the server queues it when a file is attached, bff-performance-r1
 * FR-02); the index the attach route queues derives its parent from the document row. This request names the wizard's parent
 * explicitly, so a document whose row names no core record (for example one filed under a contact) is still indexed with the
 * parent the user chose.
 */
import type { ParentContext } from "@spaarke/ui-components/services/document-upload";

export interface RagIndexFileBody {
    driveId: string;
    itemId: string;
    fileName: string;
    tenantId: string;
    documentId: string | undefined;
    parentEntity: { entityType: string; entityId: string; entityName: string } | undefined;
}

export function buildRagIndexFileBody(args: {
    driveId: string;
    itemId: string;
    fileName: string;
    tenantId: string;
    documentId: string | undefined;
    parentContext: ParentContext;
}): RagIndexFileBody {
    const { parentContext } = args;
    // Map Dataverse logical name (e.g., "sprk_matter") to the short form the BFF stores
    // ("matter"). Mirrors the convention used by RagEndpoints.SendToIndex when building
    // ParentEntityContext from a Document's lookups.
    const shortEntityType = parentContext.parentEntityName?.startsWith("sprk_")
        ? parentContext.parentEntityName.substring("sprk_".length)
        : parentContext.parentEntityName ?? "";

    return {
        driveId: args.driveId,
        itemId: args.itemId,
        fileName: args.fileName,
        tenantId: args.tenantId,
        documentId: args.documentId,
        parentEntity:
            shortEntityType && parentContext.parentRecordId
                ? {
                      entityType: shortEntityType,
                      entityId: parentContext.parentRecordId,
                      entityName: parentContext.parentDisplayName ?? "",
                  }
                : undefined,
    };
}
