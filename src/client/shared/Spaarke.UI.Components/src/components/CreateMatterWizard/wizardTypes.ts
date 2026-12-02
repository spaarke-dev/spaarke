/**
 * wizardTypes.ts
 * Type definitions for the Create New Matter multi-step wizard dialog.
 */

import type { IUploadedFile, IFileValidationError } from '../FileUpload/fileUploadTypes';

// ---------------------------------------------------------------------------
// Wizard step definitions
// ---------------------------------------------------------------------------

/** Unique identifiers for each step in the wizard. */
export type WizardStepId = 'add-files' | 'create-record' | 'next-steps' | string; // allows dynamic follow-on steps added in task 024

/** Status of a wizard step from the sidebar stepper's perspective. */
export type WizardStepStatus = 'pending' | 'active' | 'completed';

/** Descriptor for a single step shown in the sidebar. */
export interface IWizardStep {
  /** Unique identifier, used as key and for routing step content. */
  id: WizardStepId;
  /** Display label shown in the sidebar. */
  label: string;
  /** Whether the step is currently active / completed / pending. */
  status: WizardStepStatus;
}

// ---------------------------------------------------------------------------
// File upload types
// ---------------------------------------------------------------------------

// These four are the shared FileUpload types, re-exported so the wizard and the drop zone it renders can never
// drift apart (the zone's UploadedFileType gained pptx / txt / msg / eml in #3176; a private copy rejected them).
export type {
  AcceptedMimeType,
  UploadedFileType,
  IUploadedFile,
  IFileValidationError,
} from '../FileUpload/fileUploadTypes';

// ---------------------------------------------------------------------------
// Wizard reducer actions (file-upload domain only)
// ---------------------------------------------------------------------------

/**
 * Actions for the file-upload domain reducer in WizardDialog.
 * Navigation actions (NEXT_STEP, PREV_STEP, GO_TO_STEP, ADD_DYNAMIC_STEP,
 * REMOVE_DYNAMIC_STEP) have been migrated to WizardShellAction in
 * components/Wizard/wizardShellTypes.ts.
 */
export type WizardAction =
  | { type: 'ADD_FILES'; files: IUploadedFile[] }
  | { type: 'REMOVE_FILE'; fileId: string }
  | { type: 'SET_VALIDATION_ERRORS'; errors: IFileValidationError[] }
  | { type: 'CLEAR_VALIDATION_ERRORS' };

// ---------------------------------------------------------------------------
// Component prop interfaces
// ---------------------------------------------------------------------------

export interface IWizardDialogProps {
  /** Whether the dialog is currently open. */
  open: boolean;
  /** Callback invoked when the user clicks Cancel or closes the dialog. */
  onClose: () => void;
}

export interface IWizardStepperProps {
  /** Ordered step descriptors to render in the sidebar. */
  steps: IWizardStep[];
}

export interface IFileUploadZoneProps {
  /** Called when the user drops or browses valid files. */
  onFilesAccepted: (files: IUploadedFile[]) => void;
  /** Called when validation errors occur (invalid type / size). */
  onValidationErrors: (errors: IFileValidationError[]) => void;
}

export interface IUploadedFileListProps {
  /** Accepted files to display. */
  files: IUploadedFile[];
  /** Called when the user clicks the remove button on a file row. */
  onRemove: (fileId: string) => void;
}
