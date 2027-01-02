/**
 * EmailComposer - Canonical email-composer engine (task 020, FR-12)
 *
 * The single React component that knows email-send mechanics. Semantic
 * wrappers (`SendEmailStep` / `SendEmailDialog` / `SendEmailPage`, task 021)
 * are the typical caller-facing surface — see `reference/r3-send-side-design.md`
 * §5.1.2 for when to use the engine directly vs. a wrapper.
 *
 * Standards: ADR-012 (shared component library), ADR-021 (Fluent v9),
 * ADR-028 (auth decoupling), ADR-045 (Communication architecture).
 */

// Engine
export { EmailComposer } from './EmailComposer';

// Semantic wrappers (task 021, FR-12) — the caller-facing API. Callers import a
// wrapper, NOT the engine directly (design §5.1.2 — direct engine use requires a
// code-review-justified comment). Each locks one `mount` value.
export { SendEmailStep } from './wrappers/SendEmailStep';
export type { ISendEmailStepProps } from './wrappers/SendEmailStep';

export { SendEmailDialog } from './wrappers/SendEmailDialog';
export type { ISendEmailDialogProps } from './wrappers/SendEmailDialog';

export { SendEmailPage } from './wrappers/SendEmailPage';
export type { ISendEmailPageProps } from './wrappers/SendEmailPage';

// Fourth mount (spaarkeai-word-add-in-r1 task 096): a chromeless side pane that owns its own send (the Word
// add-in's Email tab). Locks `mount='inline'`; forwards the engine's props as they are.
export { SendEmailPane } from './wrappers/SendEmailPane';
export type { ISendEmailPaneProps } from './wrappers/SendEmailPane';

// Failed-send wording (owner decision 2026-10-09) — the engine's "Email not sent" dialog text, exported
// for hosts that show the failure themselves (`sendFailureDisplay="host"`) and for unit tests.
export {
  describeSendFailure,
  describeDraftSaveFailure,
  toSendCommunicationError,
  SEND_FAILURE_NETWORK_CODE,
  SEND_FAILURE_CLIENT_CODE,
  SEND_FAILURE_UNCONFIRMED_CODE,
} from './describeSendFailure';
export type { ISendFailureDescription } from './describeSendFailure';
// An email body the server sent back for the person to check (MCP host only), and every sentence about it.
export { EMAIL_BODY_TEXT, EmailBodyReviewError } from './emailBodyReview';
export type { IEmailReviewLink } from './emailBodyReview';

// Xrm-backed compose-lookup handler factory (shared by the Email code page +
// the SpaarkeAi `email` widget mounts — see file docblock). The engine stays
// context-agnostic; hosts inject these callbacks.
export {
  createXrmEmailComposeHandlers,
  resolveCurrentUserEmail,
  resolveRecipientPicks,
  EMAIL_RECORD_LOOKUP_CATALOG,
} from './createXrmEmailComposeHandlers';
export type { XrmEmailComposeHandlers, IRecipientPick, RetrieveRecipientRecord } from './createXrmEmailComposeHandlers';
// Xrm-free template list + render + AI draft over the BFF (ontology task 189): for a host without Xrm (the Office
// add-ins); the Xrm factory above reuses its render and draft.
export { createBffEmailComposeHandlers } from './createBffEmailComposeHandlers';
export type { BffEmailComposeHandlers, BffEmailComposeHandlersOptions } from './createBffEmailComposeHandlers';
// The whole Xrm-backed host wiring for an Email surface mount (adapters + compose handlers + From + org URL), so
// the widget, the LegalWorkspace section and the code page cannot drift (#2973).
export { useXrmEmailHostProps } from './useXrmEmailHostProps';
export type { XrmEmailHostProps, UseXrmEmailHostPropsOptions } from './useXrmEmailHostProps';

// MCP-backed host (spaarkeai-mcp-bff-api-r2 task 011): the sibling of the Xrm host for a Copilot widget. The host injects
// a tool-call transport (McpToolCaller) instead of Xrm. The engine gained three optional props it sets (showBcc,
// showInternalOnly, associationsRemovable), all defaulting to the existing behaviour.
export type { McpToolCaller, McpToolCallResult } from './mcpToolCaller';
export { createMcpEmailComposeHandlers, newIdempotencyKey, McpHostRefusal } from './createMcpEmailComposeHandlers';
export type {
  McpEmailComposeHandlers,
  McpEmailRegardingMatter,
  McpMatterDocument,
  McpDocumentListOutcome,
  CreateMcpEmailComposeHandlersOptions,
} from './createMcpEmailComposeHandlers';
export { useMcpEmailHostProps } from './useMcpEmailHostProps';
export type { McpEmailHostProps, UseMcpEmailHostPropsOptions } from './useMcpEmailHostProps';

// Pattern B launcher — opens the standalone Email code page (`sprk_emailpage`)
// as a centered modal dialog for a specific `sprk_communication` record.
// Callers (e.g. a Messages "open email" icon) invoke this instead of
// `Xrm.Navigation.openForm`.
export { openEmailRecord, EMAIL_PAGE_WEBRESOURCE_NAME } from './openEmailRecord';
export type { OpenEmailRecordOptions } from './openEmailRecord';
export { openEmailCompose, composeRegardingParams, parseComposeRegarding } from './openEmailCompose';
export type { OpenEmailComposeOptions, OpenEmailComposeMode, ComposeRegarding } from './openEmailCompose';

// Sub-components (exported for advanced/direct composition + task 023 unit tests)
export { RecipientField } from './subcomponents/RecipientField';
export type { IRecipientFieldProps } from './subcomponents/RecipientField';

export { BodyEditor } from './subcomponents/BodyEditor';
export type { IBodyEditorProps } from './subcomponents/BodyEditor';

export { AttachmentList } from './subcomponents/AttachmentList';
export type { IAttachmentListProps } from './subcomponents/AttachmentList';

export { SendModeRadio } from './subcomponents/SendModeRadio';
export type { ISendModeRadioProps } from './subcomponents/SendModeRadio';

export { InternalOnlySwitch, INTERNAL_ONLY_LABEL, INTERNAL_ONLY_HINT } from './subcomponents/InternalOnlySwitch';
export type { IInternalOnlySwitchProps } from './subcomponents/InternalOnlySwitch';

export { AssociationChips } from './subcomponents/AssociationChips';
export type { IAssociationChipsProps } from './subcomponents/AssociationChips';

export { ComposerActionBar } from './subcomponents/ComposerActionBar';
export type { IComposerActionBarProps } from './subcomponents/ComposerActionBar';

// Compose-only hosts (task 182): the moved plain-text helper, and the collected email + its send at the host's Finish.
// `plainTextToHtml` is the one plain-text -> rich-text converter: every host that pre-fills plain text opens in rich text with it (task 197).
export { plainTextToHtml, toPlainText } from './composeOnlyText';
export {
  EMAIL_NOT_SENT_NO_SERVER,
  EMPTY_COMPOSED_EMAIL,
  attachWizardFilesToEmail,
  isWizardFileIncluded,
  setWizardFileIncluded,
  composedEmailFromState,
  discardComposedEmailUploads,
  pendingAttachments,
  invalidRecipients,
  isComposedEmailReady,
  joinRecipientAddresses,
  sendComposedEmail,
} from './composeOnlySend';
// Task 220 (#2813): a compose-only wizard deletes its Send Email step's unsent uploads when it closes.
export { holdComposedEmailUploadsDuring, useDiscardComposedEmailUploadsOnClose } from './uploadDiscard';
export type {
  IAttachWizardFilesResult,
  IComposedEmail,
  IEmailComposeHandlers,
  IWizardEmailFile,
  ISendComposedEmailOptions,
  ISendComposedEmailResult,
} from './composeOnlySend';

// Reducer + pure helpers (task 023 unit-tests these directly)
export {
  emailComposerReducer,
  initialState,
  initialInternalOnly,
  validateState,
  dedupSubjectPrefix,
  deriveReplyState,
  deriveForwardState,
  deriveDraftState,
  deriveViewState,
  mapStateToDraftUpdate,
  mapStateToSendRequest,
  buildBodyWithAttachmentLinks,
  ATTACHMENT_MAX_COUNT,
  ATTACHMENT_MAX_TOTAL_BYTES,
  ATTACHMENT_WARN_TOTAL_BYTES,
  DEFAULT_MAX_RECIPIENTS,
  validateLocalAttachmentFile,
} from './EmailComposer.reducer';
export type { IValidateOptions } from './EmailComposer.reducer';

// Public types
export type {
  EmailComposerMode,
  EmailComposerMount,
  EmailComposerBodyFormat,
  EmailAttachmentSourceKind,
  IComposerAttachmentSource,
  IAttachmentItem,
  IRecordLookupTarget,
  IPickedRecord,
  IEmailTemplateSummary,
  IEmailTemplateList,
  IEmailTemplateRenderResult,
  IEmailAiDraftAction,
  IEmailAiDraftRequest,
  IEmailAiDraftResult,
  IWizardContext,
  IRecipient,
  IRecipientLookupResult,
  IRecipientLookupSkip,
  ValidationErrorCode,
  IValidationError,
  IValidationResult,
  ISourceCommunicationRecord,
  EmailComposerState,
  EmailComposerAction,
  IEmailComposerProps,
  IEmailComposerHandle,
  EmailComposerRef,
  IUploadedLocalAttachment,
} from './EmailComposer.types';
