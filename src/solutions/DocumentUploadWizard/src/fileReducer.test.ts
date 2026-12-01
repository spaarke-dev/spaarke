/**
 * fileReducer.test.ts — what the Add Files step's messages do to the wizard's file state (#3176).
 *
 * The drop zone refuses a file (wrong type, over 25 MB) and the wizard must say so; those refusals travel in
 * `ADD_FILES.rejected` (a selection that also has accepted files) or `SET_VALIDATION_ERRORS` (a selection with none).
 * A refusal describes the last selection, so removing a file clears it.
 *
 * Classification (ADR-038 §7): MAINTAIN — the wizard's file-state contract.
 */
import { fileReducer, INITIAL_FILE_STATE } from "./fileReducer";
import type { IFileState, IFileValidationError, IUploadedFile } from "./types";

const file = (id: string, name: string, sizeBytes = 10): IUploadedFile =>
    ({ id, name, sizeBytes, fileType: "docx" }) as unknown as IUploadedFile;

const refusal = (fileName: string): IFileValidationError => ({
    fileName,
    reason: "File type not supported. Accepted types: PDF.",
});

describe("fileReducer — refusals from the drop zone", () => {
    it("ADD_FILES with `rejected` adds the accepted files and keeps the refusals", () => {
        const next = fileReducer(INITIAL_FILE_STATE, {
            type: "ADD_FILES",
            files: [file("1", "ok.eml")],
            rejected: [refusal("setup.exe")],
        });

        expect(next.selectedFiles.map((f) => f.id)).toEqual(["1"]);
        expect(next.validationErrors.map((e) => e.fileName)).toEqual(["setup.exe"]);
    });

    it("ADD_FILES with no `rejected` clears the previous selection's errors", () => {
        const before: IFileState = { ...INITIAL_FILE_STATE, validationErrors: [refusal("old.exe")] };

        const next = fileReducer(before, { type: "ADD_FILES", files: [file("1", "ok.eml")] });

        expect(next.validationErrors).toEqual([]);
    });

    it("SET_VALIDATION_ERRORS shows the refusals of a selection that had no accepted file", () => {
        const next = fileReducer(INITIAL_FILE_STATE, {
            type: "SET_VALIDATION_ERRORS",
            errors: [refusal("setup.exe")],
        });

        expect(next.selectedFiles).toEqual([]);
        expect(next.validationErrors.map((e) => e.fileName)).toEqual(["setup.exe"]);
    });

    it("REMOVE_FILE removes the file and clears the now-stale errors", () => {
        const before: IFileState = {
            ...INITIAL_FILE_STATE,
            selectedFiles: [file("1", "a.docx"), file("2", "b.docx")],
            validationErrors: [refusal("setup.exe")],
        };

        const next = fileReducer(before, { type: "REMOVE_FILE", fileId: "1" });

        expect(next.selectedFiles.map((f) => f.id)).toEqual(["2"]);
        expect(next.validationErrors).toEqual([]);
    });

    it("CLEAR_VALIDATION_ERRORS keeps the selected files", () => {
        const before: IFileState = {
            ...INITIAL_FILE_STATE,
            selectedFiles: [file("1", "a.docx")],
            validationErrors: [refusal("setup.exe")],
        };

        const next = fileReducer(before, { type: "CLEAR_VALIDATION_ERRORS" });

        expect(next.selectedFiles).toHaveLength(1);
        expect(next.validationErrors).toEqual([]);
    });
});
