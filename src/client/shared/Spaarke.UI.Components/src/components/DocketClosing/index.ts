// DocketClosing: outcome-based closing of rules-engine Tasks - quick close, bulk quick close and confirm
// (spaarke-rules-engine-r1 task 602, FR-19, NFR-13). Used by the timeline (601) and the review queue. Main barrel only: not pcf-safe
// (the outcome picker is a portal Dropdown).
export { QuickCloseButton } from './QuickCloseButton';
export type { QuickCloseButtonProps } from './QuickCloseButton';
export { BulkQuickClose, commonOutcomes, NO_SELECTION_MESSAGE, NO_COMMON_OUTCOME_MESSAGE } from './BulkQuickClose';
export type { BulkQuickCloseProps, BulkCloseTask } from './BulkQuickClose';
export { ConfirmClose, CONFIRM_HINT, ASSIGNEES_NOT_FILLED_MESSAGE } from './ConfirmClose';
export type { ConfirmCloseProps } from './ConfirmClose';
export { DocketOutcomePicker, NO_OUTCOMES_MESSAGE, OUTCOME_PLACEHOLDER } from './DocketOutcomePicker';
export type { DocketOutcomePickerProps } from './DocketOutcomePicker';
export { createDocketClosingService, messageForFailure, messageForBulkItem, outcomeLabel, closeNotes } from './docketClosingService';
export type {
  DocketBulkItem,
  DocketBulkItemOutcome,
  DocketBulkItemResult,
  DocketBulkResult,
  DocketCall,
  DocketCloseRequest,
  DocketCloseResult,
  DocketClosingService,
  DocketCompletionState,
  DocketConfirmRequest,
  DocketConfirmResult,
  DocketFailure,
} from './docketClosingService';
