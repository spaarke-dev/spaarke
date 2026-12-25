/**
 * FileUploadZone.tsx
 * Generic drag-and-drop file upload zone for the Spaarke shared component library.
 *
 * Default accepted types: PDF (.pdf), DOCX (.docx), XLSX (.xlsx)
 * Default maximum size:   10 MB per file
 *
 * Consumers can override defaults via the `validationConfig` prop, including
 * accepted extensions, max file size, and a custom validator callback.
 * Recognized extensions: .pdf .docx .xlsx .pptx .txt .msg .eml — a file of any other
 * type is rejected through `onValidationErrors`, even when listed in `acceptedExtensions`.
 * The extension decides: a file with an extension is accepted only if that extension is accepted,
 * whatever MIME type the browser reports. A file with no extension is accepted when its MIME type
 * is one of an accepted type.
 *
 * Provides visual feedback (border highlight) on dragover.
 * Zero hardcoded colors — all styling via Fluent v9 semantic tokens.
 */
import * as React from 'react';
import { makeStyles, tokens, Text, mergeClasses } from '@fluentui/react-components';
import { ArrowUploadRegular } from '@fluentui/react-icons';
import {
  IFileUploadZoneProps,
  IUploadedFile,
  IFileValidationError,
  UploadedFileType,
  AcceptedMimeType,
  IFileValidationConfig,
} from './fileUploadTypes';

// ---------------------------------------------------------------------------
// Default constants
// ---------------------------------------------------------------------------

const DEFAULT_MAX_FILE_SIZE_BYTES = 10 * 1024 * 1024; // 10 MB

const DEFAULT_ACCEPTED_EXTENSIONS: ReadonlySet<string> = new Set(['.pdf', '.docx', '.xlsx']);

const MIME_TO_FILE_TYPE: ReadonlyMap<AcceptedMimeType, UploadedFileType> = new Map([
  ['application/pdf', 'pdf'],
  ['application/vnd.openxmlformats-officedocument.wordprocessingml.document', 'docx'],
  ['application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', 'xlsx'],
  ['application/vnd.openxmlformats-officedocument.presentationml.presentation', 'pptx'],
  ['text/plain', 'txt'],
  ['application/vnd.ms-outlook', 'msg'],
  ['message/rfc822', 'eml'],
]);

const EXTENSION_TO_FILE_TYPE: ReadonlyMap<string, UploadedFileType> = new Map([
  ['.pdf', 'pdf'],
  ['.docx', 'docx'],
  ['.xlsx', 'xlsx'],
  ['.pptx', 'pptx'],
  ['.txt', 'txt'],
  ['.msg', 'msg'],
  ['.eml', 'eml'],
]);

/** The extension a file type is configured by (the reverse of EXTENSION_TO_FILE_TYPE). */
const FILE_TYPE_TO_EXTENSION: ReadonlyMap<UploadedFileType, string> = new Map(
  Array.from(EXTENSION_TO_FILE_TYPE, ([ext, type]) => [type, ext] as [UploadedFileType, string])
);

const DEFAULT_INPUT_ACCEPT =
  '.pdf,.docx,.xlsx,application/pdf,application/vnd.openxmlformats-officedocument.wordprocessingml.document,application/vnd.openxmlformats-officedocument.spreadsheetml.sheet';

// ---------------------------------------------------------------------------
// Styles
// ---------------------------------------------------------------------------

const useStyles = makeStyles({
  zone: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    justifyContent: 'center',
    gap: tokens.spacingVerticalS,
    borderTopWidth: '2px',
    borderRightWidth: '2px',
    borderBottomWidth: '2px',
    borderLeftWidth: '2px',
    borderTopStyle: 'dashed',
    borderRightStyle: 'dashed',
    borderBottomStyle: 'dashed',
    borderLeftStyle: 'dashed',
    borderTopColor: tokens.colorNeutralStroke1,
    borderRightColor: tokens.colorNeutralStroke1,
    borderBottomColor: tokens.colorNeutralStroke1,
    borderLeftColor: tokens.colorNeutralStroke1,
    borderRadius: tokens.borderRadiusMedium,
    paddingTop: tokens.spacingVerticalXXL,
    paddingBottom: tokens.spacingVerticalXXL,
    paddingLeft: tokens.spacingHorizontalXL,
    paddingRight: tokens.spacingHorizontalXL,
    cursor: 'pointer',
    transition: 'border-color 0.15s ease, background-color 0.15s ease',
    backgroundColor: tokens.colorNeutralBackground2,
    outline: 'none',
    ':focus-visible': {
      outlineWidth: '2px',
      outlineStyle: 'solid',
      outlineColor: tokens.colorBrandStroke1,
      outlineOffset: '2px',
    },
  },
  zoneDisabled: {
    cursor: 'not-allowed',
    opacity: 0.5,
  },
  zoneDragOver: {
    borderTopColor: tokens.colorBrandStroke1,
    borderRightColor: tokens.colorBrandStroke1,
    borderBottomColor: tokens.colorBrandStroke1,
    borderLeftColor: tokens.colorBrandStroke1,
    backgroundColor: tokens.colorBrandBackground2,
  },
  uploadIcon: {
    color: tokens.colorNeutralForeground3,
    fontSize: '32px',
  },
  uploadIconActive: {
    color: tokens.colorBrandForeground1,
  },
  primaryText: {
    color: tokens.colorNeutralForeground1,
    textAlign: 'center',
  },
  linkText: {
    color: tokens.colorBrandForeground1,
    fontWeight: '600' as const,
  },
  helpText: {
    color: tokens.colorNeutralForeground4,
    textAlign: 'center',
    marginTop: tokens.spacingVerticalXS,
  },
  hiddenInput: {
    display: 'none',
  },
});

// ---------------------------------------------------------------------------
// Utilities
// ---------------------------------------------------------------------------

/** Derive file extension (lower-cased, with dot) from a file name. */
function getExtension(fileName: string): string {
  const lastDot = fileName.lastIndexOf('.');
  if (lastDot === -1) return '';
  return fileName.slice(lastDot).toLowerCase();
}

/** Format byte count as a human-readable string (KB / MB). */
function formatBytes(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

/** Generate a sufficiently unique id for a file entry. */
function generateFileId(): string {
  return `file-${Date.now()}-${Math.random().toString(36).slice(2, 8)}`;
}

/**
 * Resolve the UploadedFileType from the extension, falling back to the MIME type for a file with no
 * usable extension. Returns undefined if the file type is not recognized.
 */
function resolveFileType(mimeType: string, ext: string): UploadedFileType | undefined {
  return EXTENSION_TO_FILE_TYPE.get(ext) ?? MIME_TO_FILE_TYPE.get(mimeType as AcceptedMimeType);
}

/**
 * The list icon type for a file known only by name and MIME type (spaarkeai-mcp-bff-api-r3 task 030: the wizards'
 * host-staged files): the same extension-then-MIME rule the zone applies, or `undefined` when neither is recognised.
 */
export function resolveUploadedFileType(fileName: string, mimeType = ''): UploadedFileType | undefined {
  return resolveFileType(mimeType, getExtension(fileName));
}

/**
 * Build the set of accepted extensions from config, or use defaults.
 */
function getAcceptedExtensions(config?: IFileValidationConfig): ReadonlySet<string> {
  if (config?.acceptedExtensions && config.acceptedExtensions.length > 0) {
    return new Set(config.acceptedExtensions.map(e => e.toLowerCase()));
  }
  return DEFAULT_ACCEPTED_EXTENSIONS;
}

/**
 * The input's `accept` attribute: the caller's `inputAccept` when given, otherwise derived from the
 * caller's `acceptedExtensions`, otherwise the default (PDF, DOCX, XLSX) list.
 */
function getInputAccept(config?: IFileValidationConfig): string {
  if (config?.inputAccept) return config.inputAccept;
  if (config?.acceptedExtensions && config.acceptedExtensions.length > 0) {
    return Array.from(getAcceptedExtensions(config)).join(',');
  }
  return DEFAULT_INPUT_ACCEPT;
}

/**
 * Validates a single File object against the provided configuration.
 * Returns an IUploadedFile on success, or an IFileValidationError on failure.
 */
function validateFile(
  file: File,
  config?: IFileValidationConfig
): { valid: true; result: IUploadedFile } | { valid: false; error: IFileValidationError } {
  const ext = getExtension(file.name);
  const mimeType = file.type;
  const acceptedExtensions = getAcceptedExtensions(config);
  const maxSize = config?.maxFileSizeBytes ?? DEFAULT_MAX_FILE_SIZE_BYTES;

  // The extension decides. The MIME type is trusted only for a file with no extension at all, and then
  // only when it names a type the caller accepts: browsers report text/plain for any text-like file
  // (server.log, Program.cs) and message/rfc822 for .mht, so a MIME match must not override the extension.
  const mimeFileType = MIME_TO_FILE_TYPE.get(mimeType as AcceptedMimeType);
  const mimeValid =
    mimeFileType !== undefined && acceptedExtensions.has(FILE_TYPE_TO_EXTENSION.get(mimeFileType) ?? '');
  const extValid = acceptedExtensions.has(ext);

  if (!extValid && !(ext === '' && mimeValid)) {
    const extList = Array.from(acceptedExtensions)
      .map(e => e.replace('.', '').toUpperCase())
      .join(', ');
    return {
      valid: false,
      error: {
        fileName: file.name,
        reason: `File type not supported. Accepted types: ${extList}.`,
      },
    };
  }

  // Resolve file type (extension first; MIME only for a file with no extension)
  const fileType = resolveFileType(mimeType, ext);

  if (!fileType) {
    return {
      valid: false,
      error: {
        fileName: file.name,
        reason: `File type not supported.`,
      },
    };
  }

  // Validate size
  if (file.size > maxSize) {
    return {
      valid: false,
      error: {
        fileName: file.name,
        reason: `File exceeds the ${formatBytes(maxSize)} limit (${formatBytes(file.size)}).`,
      },
    };
  }

  // Custom validator
  if (config?.customValidator) {
    const customError = config.customValidator(file);
    if (customError) {
      return {
        valid: false,
        error: {
          fileName: file.name,
          reason: customError,
        },
      };
    }
  }

  return {
    valid: true,
    result: {
      id: generateFileId(),
      name: file.name,
      sizeBytes: file.size,
      fileType,
      file,
    },
  };
}

/**
 * Process a FileList (from drop or input change), separating valid files
 * from validation errors.
 */
function processFileList(
  fileList: FileList | null,
  config?: IFileValidationConfig
): {
  accepted: IUploadedFile[];
  errors: IFileValidationError[];
} {
  const accepted: IUploadedFile[] = [];
  const errors: IFileValidationError[] = [];

  if (!fileList) return { accepted, errors };

  Array.from(fileList).forEach(file => {
    const result = validateFile(file, config);
    if (result.valid) {
      accepted.push(result.result);
    } else {
      errors.push(result.error);
    }
  });

  return { accepted, errors };
}

/**
 * Build a human-readable description of accepted file types for the help text.
 */
function buildHelpText(config?: IFileValidationConfig): string {
  const extensions = getAcceptedExtensions(config);
  const extList = Array.from(extensions)
    .map(e => e.replace('.', '').toUpperCase())
    .join(', ');
  const maxSize = config?.maxFileSizeBytes ?? DEFAULT_MAX_FILE_SIZE_BYTES;
  return Number.isFinite(maxSize) ? `Supported: ${extList} (max ${formatBytes(maxSize)} each)` : `Supported: ${extList}`;
}

// ---------------------------------------------------------------------------
// FileUploadZone component (exported)
// ---------------------------------------------------------------------------

export const FileUploadZone: React.FC<IFileUploadZoneProps> = ({
  onFilesAccepted,
  onValidationErrors,
  validationConfig,
  disabled = false,
}) => {
  const styles = useStyles();
  const [isDragOver, setIsDragOver] = React.useState(false);
  const fileInputRef = React.useRef<HTMLInputElement>(null);
  // Key forces React to recreate the input element after each selection,
  // avoiding browser quirks where the change event is swallowed on first click.
  const [inputKey, setInputKey] = React.useState(0);

  const inputAccept = React.useMemo(() => getInputAccept(validationConfig), [validationConfig]);
  const helpText = React.useMemo(() => buildHelpText(validationConfig), [validationConfig]);

  // -------------------------------------------------------------------------
  // Drag-and-drop handlers
  // -------------------------------------------------------------------------

  const handleDragEnter = React.useCallback(
    (e: React.DragEvent<HTMLDivElement>) => {
      e.preventDefault();
      e.stopPropagation();
      if (!disabled) setIsDragOver(true);
    },
    [disabled]
  );

  const handleDragOver = React.useCallback(
    (e: React.DragEvent<HTMLDivElement>) => {
      e.preventDefault();
      e.stopPropagation();
      e.dataTransfer.dropEffect = disabled ? 'none' : 'copy';
      if (!disabled) setIsDragOver(true);
    },
    [disabled]
  );

  const handleDragLeave = React.useCallback((e: React.DragEvent<HTMLDivElement>) => {
    e.preventDefault();
    e.stopPropagation();
    if (!e.currentTarget.contains(e.relatedTarget as Node)) {
      setIsDragOver(false);
    }
  }, []);

  const handleDrop = React.useCallback(
    (e: React.DragEvent<HTMLDivElement>) => {
      e.preventDefault();
      e.stopPropagation();
      setIsDragOver(false);

      if (disabled) return;

      const { accepted, errors } = processFileList(e.dataTransfer.files, validationConfig);

      if (errors.length > 0) {
        onValidationErrors(errors);
      }
      if (accepted.length > 0) {
        onFilesAccepted(accepted);
      }
    },
    [onFilesAccepted, onValidationErrors, validationConfig, disabled]
  );

  // -------------------------------------------------------------------------
  // Click-to-browse handler
  // -------------------------------------------------------------------------

  const handleClick = React.useCallback(() => {
    if (!disabled) fileInputRef.current?.click();
  }, [disabled]);

  const handleKeyDown = React.useCallback(
    (e: React.KeyboardEvent<HTMLDivElement>) => {
      if (disabled) return;
      if (e.key === 'Enter' || e.key === ' ') {
        e.preventDefault();
        fileInputRef.current?.click();
      }
    },
    [disabled]
  );

  const handleInputChange = React.useCallback(
    (e: React.ChangeEvent<HTMLInputElement>) => {
      const files = e.target.files;
      if (!files || files.length === 0) return;

      const { accepted, errors } = processFileList(files, validationConfig);

      if (errors.length > 0) {
        onValidationErrors(errors);
      }
      if (accepted.length > 0) {
        onFilesAccepted(accepted);
      }

      // Force a fresh input element so the same file can be re-selected.
      setInputKey(k => k + 1);
    },
    [onFilesAccepted, onValidationErrors, validationConfig]
  );

  // -------------------------------------------------------------------------
  // Render
  // -------------------------------------------------------------------------

  const zoneClass = mergeClasses(styles.zone, isDragOver && styles.zoneDragOver, disabled && styles.zoneDisabled);
  const iconClass = mergeClasses(styles.uploadIcon, isDragOver && styles.uploadIconActive);

  return (
    <>
      {/* Hidden file input — key forces remount after each selection */}
      <input
        key={inputKey}
        ref={fileInputRef}
        type="file"
        multiple
        accept={inputAccept}
        className={styles.hiddenInput}
        onChange={handleInputChange}
        aria-hidden="true"
        tabIndex={-1}
        disabled={disabled}
      />

      {/* Drop zone */}
      <div
        className={zoneClass}
        role="button"
        tabIndex={disabled ? -1 : 0}
        aria-label={`Drop files here or click to browse. ${helpText}.`}
        aria-disabled={disabled}
        onClick={handleClick}
        onKeyDown={handleKeyDown}
        onDragEnter={handleDragEnter}
        onDragOver={handleDragOver}
        onDragLeave={handleDragLeave}
        onDrop={handleDrop}
      >
        <ArrowUploadRegular className={iconClass} />

        <Text size={300} className={styles.primaryText}>
          Drop files here or <span className={styles.linkText}>click to browse</span>
        </Text>

        <Text size={200} className={styles.helpText}>
          {helpText}
        </Text>
      </div>
    </>
  );
};
