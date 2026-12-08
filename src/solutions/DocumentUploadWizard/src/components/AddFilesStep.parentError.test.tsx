/**
 * AddFilesStep — an unsupported parent type is stated on the Add Files step (#3355).
 *
 * The wizard resolves the parent's document lookup before any upload and passes the refusal down as `parentError`;
 * the step shows it as an error. Rendered with `react-dom/server` (node jest config), shared zones stubbed.
 *
 * Classification (ADR-038 §7): MAINTAIN — the wizard's refusal message contract.
 */
import * as React from "react";
import { renderToStaticMarkup } from "react-dom/server";

jest.mock("@spaarke/ui-components/components/FileUpload", () => ({
    FileUploadZone: () => <div data-testid="drop-zone" />,
    UploadedFileList: () => <div data-testid="file-list" />,
}));

import { AddFilesStep } from "./AddFilesStep";

const props = {
    files: [],
    onFilesAdded: () => undefined,
    onFileRemoved: () => undefined,
    parentEntityName: "Pat Example",
    parentEntityType: "contact",
};

describe("AddFilesStep parentError", () => {
    it("shows the refusal message when the parent type cannot hold documents", () => {
        const message = "Documents can't be uploaded to a contact record. No files were uploaded.";
        const html = renderToStaticMarkup(<AddFilesStep {...props} parentError={message} />);

        expect(html).toContain("Documents can&#x27;t be uploaded to a contact record. No files were uploaded.");
    });

    it("shows no error for a supported parent", () => {
        const html = renderToStaticMarkup(<AddFilesStep {...props} parentEntityType="sprk_matter" />);

        expect(html).not.toContain("can&#x27;t be uploaded");
        expect(html).not.toContain("No files were uploaded");
    });
});
