/**
 * uploadOrchestrator.parentCheck.test.ts — a parent type that cannot hold documents is refused BEFORE any upload (#3355).
 *
 * Seen on DEV 2026-11-29: the wizard opened on a contact stored the file (`PUT /api/obo/records/contact/{id}/files/...` -> 200)
 * and only then asked NavMap for `sprk_document.contact_document`, got 404, and failed the record create, leaving a stored
 * file with no document record. The lookup is now resolved first; when it cannot be, no upload call is made.
 *
 * The real `orchestrateUpload` and the real `resolveParentBinding` run; only the HTTP-facing collaborators are stubbed
 * (NavMapClient answers per relationship, MultiFileUploadService counts the uploads it is asked to make).
 *
 * Classification (ADR-038 §7): MAINTAIN — the wizard's "no stored file without a document record" contract.
 */

const calls = { uploadFiles: 0, createDocuments: 0, lookups: [] as string[] };

/** NavMap answers: `sprk_matter_document` resolves; anything else is the 404 the BFF returns for an unknown relationship. */
let navMapStatus: number | null = null;

jest.mock(
    "@spaarke/ui-components/services/document-upload",
    () => {
        const actual = jest.requireActual("@spaarke/ui-components/services/document-upload");
        class MultiFileUploadService {
            async uploadFiles(request: { files: File[] }) {
                calls.uploadFiles++;
                const uploads = request.files.map((f) => ({
                    sourceFileName: f.name,
                    metadata: { id: `item-${f.name}`, name: f.name, driveId: "drive-1" },
                }));
                return {
                    success: true,
                    totalFiles: uploads.length,
                    successCount: uploads.length,
                    failureCount: 0,
                    uploadedFiles: uploads.map((u) => u.metadata),
                    uploads,
                    errors: [],
                };
            }
        }
        class NavMapClient {
            async getLookupNavigation(_child: string, relationship: string) {
                calls.lookups.push(relationship);
                if (navMapStatus !== null) {
                    throw Object.assign(new Error(`Failed to get lookup navigation for sprk_document.${relationship}: server error`), {
                        status: navMapStatus,
                    });
                }
                if (relationship === "sprk_matter_document") {
                    return { navigationPropertyName: "sprk_Matter", targetEntity: "sprk_matter", source: "dataverse" };
                }
                throw Object.assign(
                    new Error(
                        `Failed to get lookup navigation for sprk_document.${relationship}: Metadata not found. The entity or relationship may not exist in Dataverse.`,
                    ),
                    { status: 404 },
                );
            }
        }
        class DocumentRecordService {
            async createDocuments(files: { id: string; name: string; driveId?: string }[]) {
                calls.createDocuments++;
                return files.map((f, i) => ({
                    success: true,
                    fileName: f.name,
                    recordId: `doc-${i}`,
                    documentId: `doc-${i}`,
                    driveId: f.driveId,
                    itemId: f.id,
                }));
            }
        }
        return {
            FileUploadService: class {},
            MultiFileUploadService,
            NavMapClient,
            DocumentRecordService,
            resolveParentBinding: actual.resolveParentBinding,
            withBffChildCreates: (client: unknown) => client,
            consoleLogger: { info: () => undefined, warn: () => undefined, error: () => undefined, debug: () => undefined },
        };
    },
    { virtual: true },
);
jest.mock(
    "@spaarke/ui-components",
    () => ({ cleanGuid: (s: string) => s, SdapApiClient: class {} }),
    { virtual: true },
);
jest.mock("@spaarke/auth", () => ({ authenticatedFetch: jest.fn(async () => ({ ok: true, json: async () => ({}) })) }), {
    virtual: true,
});

import {
    orchestrateUpload,
    checkUploadParent,
    defaultEntityConfigResolver,
    type OrchestratorFileProgress,
} from "./uploadOrchestrator";

const logger = { info: () => undefined, warn: () => undefined, error: () => undefined, debug: () => undefined };

const configFor = (parentEntityName: string) =>
    ({
        bffBaseUrl: "https://bff.example",
        bffTokenProvider: async () => "token",
        dataverseClient: {},
        entityConfigResolver: defaultEntityConfigResolver,
        parentContext: { parentEntityName, parentRecordId: "rec-1", parentDisplayName: "Parent" },
        tenantId: "tenant-1",
        logger,
    }) as unknown as Parameters<typeof orchestrateUpload>[1];

const file = (name: string): File => ({ name, size: 1 }) as unknown as File;

beforeEach(() => {
    calls.uploadFiles = 0;
    calls.createDocuments = 0;
    calls.lookups.length = 0;
    navMapStatus = null;
});

describe("orchestrateUpload — an unsupported parent is refused before anything is uploaded (#3355)", () => {
    it("makes no upload call and no record create for a contact parent, and fails every file with the message", async () => {
        const progress: OrchestratorFileProgress[] = [];

        const result = await orchestrateUpload([file("a.docx"), file("b.docx")], configFor("contact"), (p) => progress.push(p));

        expect(calls.lookups).toEqual(["contact_document"]);
        expect(calls.uploadFiles).toBe(0);
        expect(calls.createDocuments).toBe(0);
        expect(result.success).toBe(false);
        expect(result.successCount).toBe(0);
        expect(result.failureCount).toBe(2);
        const message = "Documents can't be uploaded to a contact record. No files were uploaded.";
        expect(result.fileResults.map((r) => [r.fileName, r.success, r.errorMessage])).toEqual([
            ["a.docx", false, message],
            ["b.docx", false, message],
        ]);
        // Neither file ever reached "uploading": the rows go from queued straight to error.
        expect(progress.some((p) => p.phase === "uploading")).toBe(false);
        expect(progress.filter((p) => p.phase === "error").map((p) => [p.fileName, p.errorMessage])).toEqual([
            ["a.docx", message],
            ["b.docx", message],
        ]);
    });

    it("refuses a parent type with no entity config without uploading", async () => {
        const result = await orchestrateUpload([file("a.docx")], configFor("sprk_unknown"));

        expect(calls.uploadFiles).toBe(0);
        expect(result.failureCount).toBe(1);
        expect(result.fileResults[0].errorMessage).toContain("sprk_unknown");
    });

    it("does not upload when the lookup cannot be resolved for a transient reason, and says so (retryable)", async () => {
        navMapStatus = 503;

        const result = await orchestrateUpload([file("a.docx")], configFor("contact"));

        expect(calls.uploadFiles).toBe(0);
        expect(result.fileResults[0].errorMessage).toMatch(/no files were uploaded/i);
        expect(result.fileResults[0].errorMessage).not.toContain("can't be uploaded to a contact record");
    });

    it("still uploads and creates the document record for a supported parent (sprk_matter)", async () => {
        const result = await orchestrateUpload([file("a.docx")], configFor("sprk_matter"));

        expect(calls.lookups).toEqual(["sprk_matter_document"]);
        expect(calls.uploadFiles).toBe(1);
        expect(calls.createDocuments).toBe(1);
        expect(result.success).toBe(true);
        expect(result.fileResults[0]).toMatchObject({ fileName: "a.docx", success: true });
        expect(result.fileResults[0].createResult?.recordId).toBe("doc-0");
    });

    it("does not ask NavMap for an unfiled upload (no parent, so nothing to refuse)", async () => {
        const result = await orchestrateUpload([file("a.docx")], configFor(""));

        expect(calls.lookups).toEqual([]);
        expect(calls.uploadFiles).toBe(1);
        expect(result.success).toBe(true);
    });
});

describe("checkUploadParent — the Add Files step's preflight", () => {
    it("reports an unsupported parent type as 'unsupported' with the user-facing message", async () => {
        const check = await checkUploadParent(configFor("contact"));

        expect(check).toEqual({
            ok: false,
            reason: "unsupported",
            message: "Documents can't be uploaded to a contact record. No files were uploaded.",
        });
        expect(calls.uploadFiles).toBe(0);
    });

    it("reports a transient failure as 'unavailable', not 'unsupported'", async () => {
        navMapStatus = 503;

        const check = await checkUploadParent(configFor("contact"));

        expect(check.ok).toBe(false);
        expect(check.ok === false && check.reason).toBe("unavailable");
    });

    it("passes a supported parent and an unfiled upload", async () => {
        expect(await checkUploadParent(configFor("sprk_matter"))).toEqual({ ok: true });
        expect(await checkUploadParent(configFor(""))).toEqual({ ok: true });
    });
});
