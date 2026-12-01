/**
 * uploadOrchestrator.parentCheck.test.ts — a parent type that cannot hold documents is refused BEFORE any upload (#3355).
 *
 * Seen on DEV 2026-11-29: the wizard opened on a contact stored the file (`PUT /api/obo/records/contact/{id}/files/...` -> 200)
 * and only then asked NavMap for `sprk_document.contact_document`, got 404, and failed the record create, leaving a stored
 * file with no document record. The lookup is now resolved first; when it cannot be, no upload call is made, and the
 * binding it resolved is what the record create uses (NavMap is not asked again once files are stored).
 *
 * The real `orchestrateUpload`, `resolveParentBinding` and `DocumentRecordService` run; only the HTTP-facing collaborators are
 * stubbed (NavMapClient answers per relationship, MultiFileUploadService counts the uploads it is asked to make, the
 * Dataverse client records the creates).
 *
 * Classification (ADR-038 §7): MAINTAIN — the wizard's "no stored file without a document record" contract.
 */

const calls = {
    uploadFiles: 0,
    targets: [] as unknown[],
    lookups: [] as string[],
    created: [] as Record<string, unknown>[],
};

/** NavMap behaviour: `status` makes every lookup fail with it; `failAfter` lets that many lookups succeed first. */
const navMap: { status: number | null; failAfter: number | null; originalMessage: string | null } = {
    status: null,
    failAfter: null,
    originalMessage: null,
};

jest.mock(
    "@spaarke/ui-components/services/document-upload",
    () => {
        const actual = jest.requireActual("@spaarke/ui-components/services/document-upload");
        class MultiFileUploadService {
            async uploadFiles(request: { files: File[]; target: unknown }) {
                calls.uploadFiles++;
                calls.targets.push(request.target);
                const uploads = request.files.map((f) => ({
                    sourceFileName: f.name,
                    metadata: { id: `item-${f.name}`, name: f.name, size: 1, driveId: "drive-1" },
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
                const priorCalls = calls.lookups.length;
                calls.lookups.push(relationship);
                const failing = navMap.status !== null || (navMap.failAfter !== null && priorCalls >= navMap.failAfter);
                if (failing) {
                    const status = navMap.status ?? 500;
                    throw Object.assign(
                        new Error(`Failed to get lookup navigation for sprk_document.${relationship}: server error`),
                        { status, originalMessage: navMap.originalMessage ?? `HTTP ${status}` },
                    );
                }
                if (relationship === "sprk_matter_document") {
                    return { navigationPropertyName: "sprk_Matter", targetEntity: "sprk_matter", source: "dataverse" };
                }
                // What `NavMapEndpoints` answers for a relationship that does not exist (404, `error` member carries the text).
                throw Object.assign(
                    new Error(
                        `Failed to get lookup navigation for sprk_document.${relationship}: Metadata not found. The entity or relationship may not exist in Dataverse.`,
                    ),
                    { status: 404, originalMessage: `Lookup navigation not found for sprk_document.${relationship}` },
                );
            }
        }
        return {
            FileUploadService: class {},
            MultiFileUploadService,
            NavMapClient,
            DocumentRecordService: actual.DocumentRecordService,
            resolveParentBinding: actual.resolveParentBinding,
            withBffChildCreates: (client: unknown) => client,
            consoleLogger: {
                info: () => undefined,
                warn: () => undefined,
                error: () => undefined,
                debug: () => undefined,
            },
        };
    },
    { virtual: true },
);
jest.mock(
    "@spaarke/ui-components",
    () => ({
        cleanGuid: (s: string) => s,
        SdapApiClient: class {
            async attachDocumentFile() {
                return undefined;
            }
        },
    }),
    { virtual: true },
);
jest.mock(
    "@spaarke/auth",
    () => ({ authenticatedFetch: jest.fn(async () => ({ ok: true, json: async () => ({}) })) }),
    {
        virtual: true,
    },
);

import {
    orchestrateUpload,
    checkUploadParent,
    defaultEntityConfigResolver,
    type OrchestratorFileProgress,
} from "./uploadOrchestrator";

const logger = { info: () => undefined, warn: () => undefined, error: () => undefined, debug: () => undefined };

const dataverseClient = {
    createRecord: async (_entity: string, data: Record<string, unknown>) => {
        calls.created.push(data);
        return { id: `doc-${calls.created.length - 1}` };
    },
    updateRecord: async () => undefined,
};

const configFor = (parentEntityName: string) =>
    ({
        bffBaseUrl: "https://bff.example",
        bffTokenProvider: async () => "token",
        dataverseClient,
        entityConfigResolver: defaultEntityConfigResolver,
        parentContext: { parentEntityName, parentRecordId: "rec-1", parentDisplayName: "Parent" },
        tenantId: "tenant-1",
        logger,
    }) as unknown as Parameters<typeof orchestrateUpload>[1];

const file = (name: string): File => ({ name, size: 1 }) as unknown as File;

beforeEach(() => {
    calls.uploadFiles = 0;
    calls.targets.length = 0;
    calls.lookups.length = 0;
    calls.created.length = 0;
    navMap.status = null;
    navMap.failAfter = null;
    navMap.originalMessage = null;
});

describe("orchestrateUpload — an unsupported parent is refused before anything is uploaded (#3355)", () => {
    it("makes no upload call and no record create for a contact parent, and fails every file with the message", async () => {
        const progress: OrchestratorFileProgress[] = [];

        const result = await orchestrateUpload([file("a.docx"), file("b.docx")], configFor("contact"), (p) =>
            progress.push(p),
        );

        expect(calls.lookups).toEqual(["contact_document"]);
        expect(calls.uploadFiles).toBe(0);
        expect(calls.created).toEqual([]);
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

    it("names the parent type readably, with the right article, never the raw logical name", async () => {
        const account = await orchestrateUpload([file("a.docx")], configFor("account"));
        const event = await orchestrateUpload([file("a.docx")], configFor("sprk_event"));

        expect(account.fileResults[0].errorMessage).toBe(
            "Documents can't be uploaded to an account record. No files were uploaded.",
        );
        expect(event.fileResults[0].errorMessage).toBe(
            "Documents can't be uploaded to an event record. No files were uploaded.",
        );
        expect(calls.uploadFiles).toBe(0);
    });

    it("refuses a parent type with no entity config without uploading", async () => {
        const result = await orchestrateUpload([file("a.docx")], configFor("sprk_unknown"));

        expect(calls.uploadFiles).toBe(0);
        expect(result.failureCount).toBe(1);
        expect(result.fileResults[0].errorMessage).toContain("unknown record");
    });

    it("does not upload when the lookup cannot be resolved for a transient reason, and tells the user to close and retry later", async () => {
        navMap.status = 503;

        const result = await orchestrateUpload([file("a.docx")], configFor("contact"));

        expect(calls.uploadFiles).toBe(0);
        expect(result.fileResults[0].errorMessage).toBe(
            "Couldn't confirm that documents can be uploaded to this record, so no files were uploaded. Close the wizard and try again in a few minutes.",
        );
    });

    it("does not call a 404 that is not NavMap's own 'relationship not found' answer 'unsupported' (still no upload)", async () => {
        // e.g. a misconfigured base URL or a proxy page: the status is 404 but the body is not NavMap's.
        navMap.status = 404;
        navMap.originalMessage = "HTTP 404: Not Found";

        const check = await checkUploadParent(configFor("contact"));
        const result = await orchestrateUpload([file("a.docx")], configFor("contact"));

        expect(check.ok === false && check.reason).toBe("unavailable");
        expect(calls.uploadFiles).toBe(0);
        expect(result.fileResults[0].errorMessage).not.toContain("can't be uploaded to a contact record");
    });

    it("still uploads and creates the document record for a supported parent (sprk_matter)", async () => {
        const result = await orchestrateUpload([file("a.docx")], configFor("sprk_matter"));

        expect(calls.lookups).toEqual(["sprk_matter_document"]);
        expect(calls.uploadFiles).toBe(1);
        expect(calls.created).toHaveLength(1);
        expect(calls.created[0]["sprk_Matter@odata.bind"]).toBe("/sprk_matters(rec-1)");
        expect(result.success).toBe(true);
        expect(result.fileResults[0]).toMatchObject({ fileName: "a.docx", success: true });
        expect(result.fileResults[0].createResult?.recordId).toBe("doc-0");
    });

    it("creates every record from the preflight's binding even if NavMap fails after the files are stored", async () => {
        // The preflight's lookup succeeds; any later lookup would fail. Record creation must not ask again.
        navMap.failAfter = 1;

        const result = await orchestrateUpload([file("a.docx"), file("b.docx")], configFor("sprk_matter"));

        expect(calls.lookups).toEqual(["sprk_matter_document"]);
        expect(calls.uploadFiles).toBe(1);
        expect(calls.created).toHaveLength(2);
        expect(result.successCount).toBe(2);
        expect(result.failureCount).toBe(0);
    });

    it("reads a whitespace-only parent type as no parent: an unassociated upload and create, with no lookup", async () => {
        // Without the normalisation the record create saw "   " as a parent type, found no entity config for it and failed
        // AFTER the file was stored — while the upload target (which trims) had already filed it as unassociated.
        const result = await orchestrateUpload([file("a.docx")], configFor("   "));

        expect(calls.lookups).toEqual([]);
        expect(calls.targets).toEqual([{ kind: "no-record" }]);
        expect(calls.uploadFiles).toBe(1);
        expect(calls.created).toHaveLength(1);
        expect(Object.keys(calls.created[0]).filter((k) => k.endsWith("@odata.bind"))).toEqual([]);
        expect(result.success).toBe(true);
        expect(result.fileResults[0]).toMatchObject({ fileName: "a.docx", success: true });
    });

    it("uses one trimmed parent type for the preflight, the upload target and the create", async () => {
        const result = await orchestrateUpload([file("a.docx")], configFor("  sprk_matter "));

        expect(calls.lookups).toEqual(["sprk_matter_document"]);
        expect(calls.targets).toEqual([{ kind: "record", entityLogicalName: "sprk_matter", recordId: "rec-1" }]);
        expect(calls.created[0]["sprk_Matter@odata.bind"]).toBe("/sprk_matters(rec-1)");
        expect(result.success).toBe(true);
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
        navMap.status = 503;

        const check = await checkUploadParent(configFor("contact"));

        expect(check.ok).toBe(false);
        expect(check.ok === false && check.reason).toBe("unavailable");
    });

    it("passes a supported parent (with its binding) and an unfiled upload", async () => {
        expect(await checkUploadParent(configFor("sprk_matter"))).toEqual({
            ok: true,
            binding: { navigationPropertyName: "sprk_Matter", targetEntitySetName: "sprk_matters" },
        });
        expect(await checkUploadParent(configFor(""))).toEqual({ ok: true });
    });
});
