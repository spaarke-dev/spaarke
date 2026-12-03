/**
 * entityLabel.test.ts — the one entity-label helper behind the Add Files step, the Send Email step's default text and the
 * upload preflight's refusal message (#3355).
 *
 * The Send Email step used to carry its own copy (strip any `^[a-z]+_` prefix; "record" for an empty name). The merged
 * helper must read the same for every parent type the wizard supports, so the expectations below are the old copy's
 * output for each `ENTITY_CONFIGS` entry.
 *
 * Classification (ADR-038 §7): MAINTAIN — user-visible wording shared by three surfaces.
 */

// Stub the shared packages the orchestrator module imports; only its (pure) entity-config table is read here.
jest.mock(
    "@spaarke/ui-components/services/document-upload",
    () => ({
        FileUploadService: class {},
        MultiFileUploadService: class {},
        NavMapClient: class {},
        DocumentRecordService: class {},
        resolveParentBinding: async () => ({}),
        withBffChildCreates: (c: unknown) => c,
        consoleLogger: { info: () => undefined, warn: () => undefined, error: () => undefined, debug: () => undefined },
    }),
    { virtual: true },
);
jest.mock("@spaarke/ui-components", () => ({ cleanGuid: (s: string) => s, SdapApiClient: class {} }), { virtual: true });
jest.mock("@spaarke/auth", () => ({ authenticatedFetch: jest.fn() }), { virtual: true });

import { formatEntityTypeLabel, labelWithArticle } from "./entityLabel";
import { SUPPORTED_ENTITY_TYPES } from "./services/uploadOrchestrator";

/** The Send Email step's former private copy, kept here only to prove the merge changed nothing for supported types. */
function formerEmailStepLabel(entityType: string): string {
    if (!entityType) return "record";
    const stripped = entityType.replace(/^[a-z]+_/, "");
    return stripped.charAt(0).toUpperCase() + stripped.slice(1);
}

describe("formatEntityTypeLabel", () => {
    it("reads the same as the Send Email step's former copy for every supported parent type", () => {
        expect(SUPPORTED_ENTITY_TYPES.size).toBeGreaterThan(0);
        for (const type of SUPPORTED_ENTITY_TYPES) {
            expect(formatEntityTypeLabel(type)).toBe(formerEmailStepLabel(type));
        }
    });

    it("strips any publisher prefix and capitalises", () => {
        expect(formatEntityTypeLabel("sprk_matter")).toBe("Matter");
        expect(formatEntityTypeLabel("new_thing")).toBe("Thing");
        expect(formatEntityTypeLabel("msdyn_workorder")).toBe("Workorder");
        expect(formatEntityTypeLabel("account")).toBe("Account");
    });

    it("reads an empty name as 'Record' by default, and as the label the caller gives (the email text's lowercase 'record')", () => {
        expect(formatEntityTypeLabel("")).toBe("Record");
        expect(formatEntityTypeLabel("", "record")).toBe("record");
    });
});

describe("labelWithArticle", () => {
    it("gives a lowercase label with the right indefinite article", () => {
        expect(labelWithArticle("contact")).toBe("a contact");
        expect(labelWithArticle("account")).toBe("an account");
        expect(labelWithArticle("sprk_event")).toBe("an event");
        expect(labelWithArticle("sprk_matter")).toBe("a matter");
    });
});
