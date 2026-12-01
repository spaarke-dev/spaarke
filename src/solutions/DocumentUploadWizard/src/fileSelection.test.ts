/**
 * fileSelection.test.ts — a batch never holds two files with the same name.
 *
 * Task 128 review K1: the wizard keys rows, retries and results by file name, and one SPE folder holds one file per
 * name (ignoring case). Two picked `report.docx` files of different sizes both got uploaded rows, but the second one's
 * outcome landed on the first row: the summary said 1 succeeded and 1 failed when 2 documents existed.
 *
 * Classification (ADR-038 §7): MAINTAIN — the wizard's selection contract.
 */
import { addSelectedFiles } from "./fileSelection";
import type { IUploadedFile } from "./types";

const file = (id: string, name: string, sizeBytes: number): IUploadedFile =>
    ({ id, name, sizeBytes, fileType: "word" }) as unknown as IUploadedFile;

describe("addSelectedFiles", () => {
    it("adds files with new names", () => {
        const { selectedFiles, validationErrors } = addSelectedFiles([file("1", "a.docx", 10)], [file("2", "b.docx", 20)]);

        expect(selectedFiles.map((f) => f.id)).toEqual(["1", "2"]);
        expect(validationErrors).toEqual([]);
    });

    it("ignores a re-picked file (same name and size) without an error, as before", () => {
        const { selectedFiles, validationErrors } = addSelectedFiles([file("1", "a.docx", 10)], [file("2", "a.docx", 10)]);

        expect(selectedFiles.map((f) => f.id)).toEqual(["1"]);
        expect(validationErrors).toEqual([]);
    });

    it("refuses a different file with a selected file's name, ignoring case, and says why", () => {
        const { selectedFiles, validationErrors } = addSelectedFiles(
            [file("1", "report.docx", 10)],
            [file("2", "Report.DOCX", 99)],
        );

        expect(selectedFiles.map((f) => f.id)).toEqual(["1"]);
        expect(validationErrors).toHaveLength(1);
        expect(validationErrors[0].fileName).toBe("Report.DOCX");
        expect(validationErrors[0].reason).toContain('"report.docx" is already selected');
    });

    it("refuses the second of two same-named files picked together", () => {
        const { selectedFiles, validationErrors } = addSelectedFiles([], [file("1", "a.docx", 10), file("2", "a.docx", 11)]);

        expect(selectedFiles.map((f) => f.id)).toEqual(["1"]);
        expect(validationErrors.map((e) => e.fileName)).toEqual(["a.docx"]);
    });

    it("keeps the drop zone's refusals from the same selection, ahead of the name-collision errors (#3176)", () => {
        const rejected = [{ fileName: "setup.exe", reason: "File type not supported. Accepted types: PDF." }];
        const { selectedFiles, validationErrors } = addSelectedFiles(
            [file("1", "report.docx", 10)],
            [file("2", "Report.DOCX", 99), file("3", "b.docx", 5)],
            rejected,
        );

        expect(selectedFiles.map((f) => f.id)).toEqual(["1", "3"]);
        expect(validationErrors.map((e) => e.fileName)).toEqual(["setup.exe", "Report.DOCX"]);
    });

    it("reports a selection that was only refused (nothing accepted)", () => {
        const rejected = [{ fileName: "big.pdf", reason: "File exceeds the 25.0 MB limit (30.0 MB)." }];
        const { selectedFiles, validationErrors } = addSelectedFiles([], [], rejected);

        expect(selectedFiles).toEqual([]);
        expect(validationErrors).toEqual(rejected);
    });
});
