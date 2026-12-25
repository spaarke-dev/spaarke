/**
 * fileUploadTypes.ts
 * Type definitions for the FileUpload shared components.
 *
 * These types are generic and domain-agnostic — no wizard or matter-specific
 * concepts. Consumers provide their own validation logic via callbacks.
 */

// ---------------------------------------------------------------------------
// File classification
// ---------------------------------------------------------------------------

/**
 * MIME types FileUploadZone can classify. The extension decides acceptance; a MIME type is used only
 * for a file with no extension, and then only when its file type's extension is in the configured
 * `acceptedExtensions` (the default set stays PDF, DOCX, XLSX).
 */
export type AcceptedMimeType =
  | 'application/pdf'
  | 'application/vnd.openxmlformats-officedocument.wordprocessingml.document'
  | 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet'
  | 'application/vnd.openxmlformats-officedocument.presentationml.presentation'
  | 'text/plain'
  | 'application/vnd.ms-outlook'
  | 'message/rfc822';

/** Category derived from accepted file type — drives icon selection. */
export type UploadedFileType = 'pdf' | 'docx' | 'xlsx' | 'pptx' | 'txt' | 'msg' | 'eml';

// ---------------------------------------------------------------------------
// Data models
// ---------------------------------------------------------------------------

/** A validated file that has been accepted into the upload list. */
export interface IUploadedFile {
  /** Stable unique identifier (generated on acceptance). */
  id: string;
  /** Original file name. */
  name: string;
  /** File size in bytes. */
  sizeBytes: number;
  /** Derived file type for icon / display purposes. */
  fileType: UploadedFileType;
  /** The underlying browser File object (retained for upload). */
  file: File;
}

/**
 * A file the HOST already holds (spaarkeai-mcp-bff-api-r3 task 030, FR-04): plain data, no bytes. The Create Matter and
 * Create Project wizards show it in Add file(s) as added and read-only, and send its `hostFileId` to the AI pre-fill
 * through the host's `authenticatedFetch`; the host saves the file itself, so the wizard never uploads it.
 */
export interface IHostStagedFile {
  /** The host's own id for the file, opaque to the wizard. Sent to the pre-fill; also the list row's key. */
  hostFileId: string;
  /** File name shown in the list (its extension picks the icon). */
  name: string;
  /** File size in bytes, shown in the list. */
  sizeBytes: number;
  /** MIME type; picks the icon when the name has no recognised extension. */
  contentType?: string;
}

/** What one row of {@link IUploadedFileListProps.files} shows: an accepted file, or a host-staged file mapped to it. */
export type IUploadedFileListItem = Pick<IUploadedFile, 'id' | 'name' | 'sizeBytes' | 'fileType'>;

/** A validation failure produced during file acceptance. */
export interface IFileValidationError {
  /** File name that failed validation. */
  fileName: string;
  /** Human-readable reason for rejection. */
  reason: string;
}

// ---------------------------------------------------------------------------
// Validation configuration
// ---------------------------------------------------------------------------

/**
 * Optional validation configuration for FileUploadZone.
 * All fields are optional — sensible defaults are used when omitted.
 */
export interface IFileValidationConfig {
  /** Maximum file size in bytes. Defaults to 10 MB. `Infinity`: no limit here, and none is shown (the server decides). */
  maxFileSizeBytes?: number;
  /**
   * Allowed file extensions (with leading dot, lower-cased). Defaults to ['.pdf', '.docx', '.xlsx'].
   * Recognized: .pdf .docx .xlsx .pptx .txt .msg .eml. A file is accepted only when its type is one of these.
   */
  acceptedExtensions?: string[];
  /**
   * HTML accept attribute value for the file input. When omitted it is the `acceptedExtensions`
   * (comma-separated), or the default list when those are omitted too.
   */
  inputAccept?: string;
  /**
   * Custom validation function applied after built-in checks pass.
   * Return null/undefined for success, or an error reason string for failure.
   */
  customValidator?: (file: File) => string | null | undefined;
}

// ---------------------------------------------------------------------------
// Component prop interfaces
// ---------------------------------------------------------------------------

export interface IFileUploadZoneProps {
  /** Called when the user drops or browses valid files. */
  onFilesAccepted: (files: IUploadedFile[]) => void;
  /** Called when validation errors occur (invalid type / size). */
  onValidationErrors: (errors: IFileValidationError[]) => void;
  /** Optional validation configuration overrides. */
  validationConfig?: IFileValidationConfig;
  /** Whether the upload zone is disabled. */
  disabled?: boolean;
}

export interface IUploadedFileListProps {
  /** Accepted files to display. */
  files: ReadonlyArray<IUploadedFileListItem>;
  /** Called when the user clicks the remove button on a file row. Not called when `readOnly`. */
  onRemove?: (fileId: string) => void;
  /** Whether remove buttons should be disabled. */
  disabled?: boolean;
  /**
   * When `true`, rows have no remove button: the list only shows the files (spaarkeai-mcp-bff-api-r3 task 030, the
   * wizards' host-staged files). Defaults to `false` — every row has its remove button, as before.
   */
  readOnly?: boolean;
}
