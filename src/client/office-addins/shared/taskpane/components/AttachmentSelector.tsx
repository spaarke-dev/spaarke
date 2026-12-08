import React, { useCallback, useMemo, type KeyboardEvent } from 'react';
import {
  makeStyles,
  tokens,
  Checkbox,
  Text,
  Badge,
  Card,
  CardHeader,
  Spinner,
  mergeClasses,
} from '@fluentui/react-components';
import {
  AttachRegular,
  DocumentRegular,
  DocumentPdfRegular,
  ImageRegular,
  ArchiveRegular,
  NoteRegular,
  ErrorCircleRegular,
  CheckmarkCircleRegular,
} from '@fluentui/react-icons';
import type { AttachmentInfo } from '@shared/adapters/types';
import { MAX_ATTACHMENT_BYTES } from '../services/emailContentCapture';
import type { AttachmentSavedState } from '../services/savedEmailAttachments';

/**
 * Styles using Fluent UI v9 design tokens (ADR-021).
 */
const useStyles = makeStyles({
  container: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    width: '100%',
  },
  header: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: tokens.spacingHorizontalS,
  },
  headerLeft: {
    display: 'flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalS,
  },
  attachmentCount: {
    marginLeft: 'auto',
  },
  attachmentList: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXS,
  },
  attachmentItem: {
    display: 'flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalS,
    padding: tokens.spacingVerticalS,
    backgroundColor: tokens.colorNeutralBackground2,
    borderRadius: tokens.borderRadiusMedium,
    cursor: 'pointer',
    transition: 'background-color 0.1s ease-in-out',
    '&:hover': {
      backgroundColor: tokens.colorNeutralBackground2Hover,
    },
    '&:focus-visible': {
      outline: `2px solid ${tokens.colorBrandStroke1}`,
      outlineOffset: '2px',
    },
  },
  attachmentItemDisabled: {
    opacity: 0.6,
    cursor: 'not-allowed',
    '&:hover': {
      backgroundColor: tokens.colorNeutralBackground2,
    },
  },
  attachmentItemError: {
    borderLeft: `3px solid ${tokens.colorPaletteRedBorder2}`,
  },
  // Task 141: a row that cannot be ticked because of what it IS (saved, or not determined) — not greyed like a disabled row.
  attachmentItemStatic: {
    cursor: 'default',
    '&:hover': {
      backgroundColor: tokens.colorNeutralBackground2,
    },
  },
  // Task 141: the saved mark sits where the checkbox would be, so the names line up.
  savedMark: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    width: '32px',
    flexShrink: 0,
    fontSize: '20px',
    color: tokens.colorPaletteGreenForeground1,
  },
  attachmentIcon: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    width: '24px',
    height: '24px',
    color: tokens.colorNeutralForeground2,
  },
  attachmentInfo: {
    display: 'flex',
    flexDirection: 'column',
    flex: 1,
    minWidth: 0,
    overflow: 'hidden',
  },
  attachmentName: {
    fontWeight: tokens.fontWeightSemibold,
    textOverflow: 'ellipsis',
    overflow: 'hidden',
    whiteSpace: 'nowrap',
  },
  attachmentMeta: {
    display: 'flex',
    gap: tokens.spacingHorizontalS,
    color: tokens.colorNeutralForeground3,
    fontSize: tokens.fontSizeBase200,
  },
  attachmentSize: {
    color: tokens.colorNeutralForeground3,
  },
  attachmentError: {
    color: tokens.colorPaletteRedForeground1,
    fontSize: tokens.fontSizeBase200,
    marginTop: tokens.spacingVerticalXXS,
  },
  selectAllContainer: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    marginBottom: tokens.spacingVerticalXS,
    paddingBottom: tokens.spacingVerticalXS,
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
  },
  totalSize: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground3,
  },
  totalSizeWarning: {
    color: tokens.colorPaletteYellowForeground1,
  },
  totalSizeError: {
    color: tokens.colorPaletteRedForeground1,
  },
  loadingContainer: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    padding: tokens.spacingVerticalL,
  },
  emptyState: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    padding: tokens.spacingVerticalL,
    color: tokens.colorNeutralForeground3,
  },
  errorMessage: {
    color: tokens.colorPaletteRedForeground1,
    fontSize: tokens.fontSizeBase200,
    marginTop: tokens.spacingVerticalXS,
  },
  partialSavedNote: {
    color: tokens.colorNeutralForeground2,
    fontSize: tokens.fontSizeBase200,
    marginTop: tokens.spacingVerticalXS,
  },
});

/**
 * Maximum file size per attachment: what ONE save request can carry (task 116a — 20 MB).
 *
 * Was 25 MB per file / 100 MB total "per spec". Those numbers held only while the server fetched attachments from
 * the mailbox through Graph. Since task 116a the add-in reads the selected attachments and sends them, base64, in
 * the save request, which the BFF caps at 30,000,000 bytes — a 25 MB file can never fit. The picker now refuses
 * exactly what the save cannot carry, so the user sees it when ticking the box, not after pressing Save.
 */
const MAX_FILE_SIZE = MAX_ATTACHMENT_BYTES;

/**
 * Maximum total size of the selected attachments — the same 20 MB, since they all travel in one save request
 * (task 116a). The save itself also checks the exact sizes and says which attachments it left out.
 */
const MAX_TOTAL_SIZE = MAX_ATTACHMENT_BYTES;

/**
 * Blocked file extensions for security.
 */
const BLOCKED_EXTENSIONS = [
  '.exe',
  '.dll',
  '.bat',
  '.cmd',
  '.ps1',
  '.vbs',
  '.js',
  '.jar',
  '.msi',
  '.scr',
  '.com',
  '.pif',
  '.reg',
];

/**
 * Get icon for attachment based on content type.
 */
function getAttachmentIcon(contentType: string, fileName: string): React.ReactElement {
  const lowerName = fileName.toLowerCase();

  if (contentType.startsWith('image/')) {
    return <ImageRegular />;
  }
  if (contentType === 'application/pdf' || lowerName.endsWith('.pdf')) {
    return <DocumentPdfRegular />;
  }
  if (
    contentType.includes('zip') ||
    contentType.includes('rar') ||
    contentType.includes('tar') ||
    contentType.includes('gzip')
  ) {
    return <ArchiveRegular />;
  }
  if (contentType.includes('text/') || lowerName.endsWith('.txt') || lowerName.endsWith('.md')) {
    return <NoteRegular />;
  }
  return <DocumentRegular />;
}

/**
 * Format file size for display.
 */
function formatFileSize(bytes: number): string {
  if (bytes === 0) return '0 B';
  const k = 1024;
  const sizes = ['B', 'KB', 'MB', 'GB'];
  const i = Math.floor(Math.log(bytes) / Math.log(k));
  return `${parseFloat((bytes / Math.pow(k, i)).toFixed(1))} ${sizes[i]}`;
}

/**
 * Check if file type is blocked.
 */
function isBlockedFileType(fileName: string): boolean {
  const lowerName = fileName.toLowerCase();
  return BLOCKED_EXTENSIONS.some(ext => lowerName.endsWith(ext));
}

/**
 * Validation result for an attachment.
 */
interface AttachmentValidation {
  isValid: boolean;
  errorMessage?: string;
}

/**
 * Validate an attachment against size and type restrictions.
 */
function validateAttachment(attachment: AttachmentInfo): AttachmentValidation {
  if (isBlockedFileType(attachment.name)) {
    return {
      isValid: false,
      errorMessage: 'This file type is blocked for security reasons',
    };
  }

  if (attachment.size > MAX_FILE_SIZE) {
    return {
      isValid: false,
      errorMessage: `File exceeds ${formatFileSize(MAX_FILE_SIZE)} limit`,
    };
  }

  return { isValid: true };
}

/**
 * Props for the AttachmentSelector component.
 */
export interface AttachmentSelectorProps {
  /** List of available attachments */
  attachments: AttachmentInfo[];
  /** Currently selected attachment IDs */
  selectedIds: Set<string>;
  /** Callback when selection changes */
  onSelectionChange: (selectedIds: Set<string>) => void;
  /** Whether the selector is disabled */
  disabled?: boolean;
  /** Whether attachments are loading */
  isLoading?: boolean;
  /** Error message to display */
  errorMessage?: string;
  /** Optional label for the selector */
  label?: string;
  /** Whether to show the header with count */
  showHeader?: boolean;
  /**
   * Task 141: each attachment's saved state (keyed by attachment id), for an email already saved in Spaarke. A `saved`
   * attachment shows a check mark labelled "Saved" instead of a checkbox and cannot be ticked; an `unknown` one (the pane
   * was not told) shows neither and cannot be ticked; an `unsaved` one is a checkbox as usual. A `notSaveable` one (task
   * 141 review: no email save creates a document for it) shows "Can't be saved" and cannot be ticked. An `adding` one (a
   * queued add names it and its job has not finished) shows "Adding…" and cannot be ticked. Absent: every
   * attachment is a checkbox, as before.
   */
  savedStates?: ReadonlyMap<string, AttachmentSavedState>;
  /**
   * Task 141: attachments shown without a checkbox although not saved — nothing the pane can do would save them (the saved
   * email is not filed to a record, or the stored email does not hold them).
   */
  nonSelectableIds?: ReadonlySet<string>;
  /**
   * Task 145: one line for each name only partly saved ("1 of 2 files named image001.png is already saved"). Every
   * attachment of such a name stays tickable; the server decides by content which one is already saved. Shown below the list.
   */
  partialSavedNotes?: readonly string[];
  /** Accessible label for screen readers */
  'aria-label'?: string;
  /** Class name for custom styling */
  className?: string;
}

/**
 * AttachmentSelector component for selecting email attachments.
 *
 * Supports:
 * - Checkbox selection for individual attachments
 * - Select all/none functionality
 * - File size validation (20 MB per file and in total — what one save can carry, task 116a)
 * - Blocked file type detection
 * - File type icons
 * - Full keyboard navigation
 * - Dark mode and high-contrast support (ADR-021)
 * - WCAG 2.1 AA accessibility
 *
 * @example
 * ```tsx
 * const [selectedIds, setSelectedIds] = useState<Set<string>>(new Set());
 *
 * <AttachmentSelector
 *   attachments={attachments}
 *   selectedIds={selectedIds}
 *   onSelectionChange={setSelectedIds}
 *   showHeader
 * />
 * ```
 */
// Note (typecheck-debt task 006): previously `forwardRef<HTMLDivElement, ...>`, forwarding to the
// root `Card`'s `ref`. No caller anywhere in the codebase (production or tests) ever passed a `ref`
// to `<AttachmentSelector>`, and forwarding it no longer typechecks under this package's React 19 +
// @fluentui/react-components@^9.54.0 combination — Fluent's `ForwardRefComponent<CardProps>`
// ref-element inference resolves to `Ref<never>` for slot-based components under these React 19
// types (see notes/typecheck-fix-patterns.md). Converted to a plain function component: zero
// behavior change for any existing caller, and removes an already-broken, unused capability.
export const AttachmentSelector: React.FC<AttachmentSelectorProps> = props => {
  const {
    attachments,
    selectedIds,
    onSelectionChange,
    disabled = false,
    isLoading = false,
    errorMessage,
    label = 'Attachments',
    showHeader = true,
    savedStates,
    nonSelectableIds,
    partialSavedNotes,
    'aria-label': ariaLabel,
    className,
  } = props;

  const styles = useStyles();

  // Validate all attachments
  const validationResults = useMemo(() => {
    const results = new Map<string, AttachmentValidation>();
    attachments.forEach(att => {
      results.set(att.id, validateAttachment(att));
    });
    return results;
  }, [attachments]);

  // Calculate total selected size
  const totalSelectedSize = useMemo(() => {
    return attachments.filter(att => selectedIds.has(att.id)).reduce((sum, att) => sum + att.size, 0);
  }, [attachments, selectedIds]);

  // Check if total size exceeds limit
  const isTotalSizeExceeded = totalSelectedSize > MAX_TOTAL_SIZE;

  // Task 141: whether a row can be ticked at all — not when it is saved, being added, not determined, never saveable, or
  // marked non-selectable.
  const isSelectable = useCallback(
    (attachmentId: string) => {
      const state = savedStates?.get(attachmentId);
      if (state === 'saved' || state === 'unknown' || state === 'notSaveable' || state === 'adding') return false;
      return !nonSelectableIds?.has(attachmentId);
    },
    [savedStates, nonSelectableIds]
  );
  const selectableCount = useMemo(
    () => attachments.filter(att => isSelectable(att.id)).length,
    [attachments, isSelectable]
  );

  // Handle individual attachment toggle
  const handleToggle = useCallback(
    (attachmentId: string) => {
      if (disabled) return;
      if (!isSelectable(attachmentId)) return;

      const validation = validationResults.get(attachmentId);
      if (!validation?.isValid) return;

      const newSelected = new Set(selectedIds);
      if (newSelected.has(attachmentId)) {
        newSelected.delete(attachmentId);
      } else {
        newSelected.add(attachmentId);
      }
      onSelectionChange(newSelected);
    },
    [disabled, isSelectable, validationResults, selectedIds, onSelectionChange]
  );

  // Handle keyboard navigation
  const handleKeyDown = useCallback(
    (event: KeyboardEvent<HTMLDivElement>, attachmentId: string) => {
      if (event.key === 'Enter' || event.key === ' ') {
        event.preventDefault();
        handleToggle(attachmentId);
      }
    },
    [handleToggle]
  );

  // Loading state
  if (isLoading) {
    return (
      <Card className={mergeClasses(styles.container, className)}>
        {showHeader && <CardHeader image={<AttachRegular />} header={<Text weight="semibold">{label}</Text>} />}
        <div className={styles.loadingContainer}>
          <Spinner size="small" label="Loading attachments..." />
        </div>
      </Card>
    );
  }

  // Empty state
  if (attachments.length === 0) {
    return (
      <Card className={mergeClasses(styles.container, className)}>
        {showHeader && <CardHeader image={<AttachRegular />} header={<Text weight="semibold">{label}</Text>} />}
        <div className={styles.emptyState}>
          <AttachRegular style={{ fontSize: '32px', marginBottom: tokens.spacingVerticalS }} />
          <Text>No attachments</Text>
        </div>
      </Card>
    );
  }

  return (
    <Card className={mergeClasses(styles.container, className)} role="group" aria-label={ariaLabel || label}>
      {/* Header with count */}
      {showHeader && (
        <CardHeader
          image={<AttachRegular />}
          header={
            <div className={styles.header}>
              <div className={styles.headerLeft}>
                <Text weight="semibold">{label}</Text>
              </div>
              {/* Task 141: the count is of what can be ticked; with nothing tickable there is no count. */}
              {selectableCount > 0 && (
                <Badge appearance="filled" color="informative" className={styles.attachmentCount}>
                  {selectedIds.size}/{savedStates || nonSelectableIds ? selectableCount : attachments.length}
                </Badge>
              )}
            </div>
          }
        />
      )}

      {/* Attachment List */}
      <div className={styles.attachmentList} role="list" aria-label="Attachment list">
        {attachments.map(attachment => {
          const validation = validationResults.get(attachment.id);
          const isValid = validation?.isValid ?? true;
          const savedState = savedStates?.get(attachment.id);
          const selectable = isSelectable(attachment.id);
          const isSelected = selectable && selectedIds.has(attachment.id);
          const isDisabled = disabled || !isValid;

          return (
            <div
              key={attachment.id}
              className={mergeClasses(
                styles.attachmentItem,
                selectable ? isDisabled && styles.attachmentItemDisabled : styles.attachmentItemStatic,
                !isValid && selectable && styles.attachmentItemError
              )}
              role="listitem"
              tabIndex={isDisabled || !selectable ? -1 : 0}
              onClick={() => handleToggle(attachment.id)}
              onKeyDown={e => handleKeyDown(e, attachment.id)}
              {...(selectable ? { 'aria-selected': isSelected, 'aria-disabled': isDisabled } : {})}
              data-saved-state={savedState}
            >
              {savedState === 'saved' ? (
                <span className={styles.savedMark}>
                  <CheckmarkCircleRegular role="img" aria-label="Saved" />
                </span>
              ) : selectable ? (
                <Checkbox
                  checked={isSelected}
                  disabled={isDisabled}
                  onChange={() => handleToggle(attachment.id)}
                  aria-label={`Select ${attachment.name}`}
                  tabIndex={-1}
                />
              ) : (
                <span className={styles.savedMark} aria-hidden="true" />
              )}

              <div className={styles.attachmentIcon}>{getAttachmentIcon(attachment.contentType, attachment.name)}</div>

              <div className={styles.attachmentInfo}>
                <span className={styles.attachmentName} title={attachment.name}>
                  {attachment.name}
                </span>
                <div className={styles.attachmentMeta}>
                  <span className={styles.attachmentSize}>{formatFileSize(attachment.size)}</span>
                  {attachment.isInline && (
                    <Badge appearance="outline" size="small">
                      Inline
                    </Badge>
                  )}
                  {savedState === 'adding' && (
                    <Badge appearance="outline" size="small">
                      Adding…
                    </Badge>
                  )}
                  {savedState === 'notSaveable' && (
                    <Badge appearance="outline" size="small">
                      Can&apos;t be saved
                    </Badge>
                  )}
                </div>
                {!isValid && selectable && validation?.errorMessage && (
                  <span className={styles.attachmentError}>
                    <ErrorCircleRegular style={{ marginRight: '4px' }} />
                    {validation.errorMessage}
                  </span>
                )}
              </div>

              {isSelected && isValid && (
                <CheckmarkCircleRegular style={{ color: tokens.colorPaletteGreenForeground1 }} aria-hidden="true" />
              )}
            </div>
          );
        })}
      </div>

      {/* Task 145: a name only partly saved — its attachments stay tickable. */}
      {partialSavedNotes?.map(note => (
        <span key={note} className={styles.partialSavedNote} data-testid="attachment-partial-saved-note">
          {note}
        </span>
      ))}

      {/* Error Message */}
      {errorMessage && (
        <span className={styles.errorMessage} role="alert">
          {errorMessage}
        </span>
      )}

      {/* Total size warning */}
      {isTotalSizeExceeded && (
        <span className={styles.errorMessage} role="alert">
          Total size exceeds {formatFileSize(MAX_TOTAL_SIZE)} limit. Please uncheck some attachments.
        </span>
      )}
    </Card>
  );
};

export default AttachmentSelector;
