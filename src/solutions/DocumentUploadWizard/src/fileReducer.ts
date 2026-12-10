/**
 * fileReducer.ts — the wizard's file state (selected files, validation errors, per-file upload progress).
 *
 * Lives beside `fileSelection.ts` rather than inside `DocumentUploadWizardDialog.tsx` so the transitions
 * can be tested without mounting the dialog (which needs auth and the BFF).
 */

import { addSelectedFiles } from "./fileSelection";
import type { IFileState, FileAction } from "./types";

export const INITIAL_FILE_STATE: IFileState = {
    selectedFiles: [],
    validationErrors: [],
    uploadProgress: [],
};

export function fileReducer(state: IFileState, action: FileAction): IFileState {
    switch (action.type) {
        case "ADD_FILES": {
            // A re-picked file is ignored; a different file with a selected file's name is refused
            // (every row, retry and result below is keyed by name — task 128 review K1).
            // `action.rejected` (files the drop zone refused in this same selection) is kept with them.
            const { selectedFiles, validationErrors } = addSelectedFiles(
                state.selectedFiles,
                action.files,
                action.rejected,
            );
            return { ...state, selectedFiles, validationErrors };
        }
        case "REMOVE_FILE":
            // The errors describe the last selection; once the user changes the list they are stale.
            return {
                ...state,
                selectedFiles: state.selectedFiles.filter((f) => f.id !== action.fileId),
                validationErrors: [],
            };
        case "SET_VALIDATION_ERRORS":
            return { ...state, validationErrors: action.errors };
        case "CLEAR_VALIDATION_ERRORS":
            return { ...state, validationErrors: [] };
        case "START_UPLOAD":
            return {
                ...state,
                uploadProgress: state.selectedFiles.map((f) => ({
                    fileId: f.id,
                    status: "uploading" as const,
                    progressPercent: 0,
                })),
            };
        case "UPDATE_PROGRESS":
            return {
                ...state,
                uploadProgress: state.uploadProgress.map((p) =>
                    p.fileId === action.fileId
                        ? { ...p, progressPercent: action.progressPercent }
                        : p
                ),
            };
        case "UPLOAD_FILE_COMPLETED":
            return {
                ...state,
                uploadProgress: state.uploadProgress.map((p) =>
                    p.fileId === action.fileId
                        ? { ...p, status: "completed" as const, progressPercent: 100 }
                        : p
                ),
            };
        case "UPLOAD_FILE_FAILED":
            return {
                ...state,
                uploadProgress: state.uploadProgress.map((p) =>
                    p.fileId === action.fileId
                        ? { ...p, status: "failed" as const, errorMessage: action.errorMessage }
                        : p
                ),
            };
        case "RESET":
            return INITIAL_FILE_STATE;
        default:
            return state;
    }
}
