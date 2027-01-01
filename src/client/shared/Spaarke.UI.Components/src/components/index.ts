// App-level Error Boundary — wrap Code Page roots to prevent blank-page crashes
export * from './AppErrorBoundary';

// Per-widget Error Boundary — isolate widget crashes inside workspace shells
export * from './WidgetErrorBoundary';

// Fluent UI v9 Wrappers (Spaarke standards)
export * from './SprkButton';

// Dataset components — legacy view components retired in Phase F (task 051).
// Only ViewSelector remains; the new DataGrid framework lives under './DataGrid'.
export * from './DatasetGrid/ViewSelector';

// Page Chrome components (OOB parity)
export * from './PageChrome';

// Rich Text Editor
export * from './RichTextEditor';

// Dialogs
export * from './ChoiceDialog';

// AI Summary dialog frame — shared by the to-do and activity-feed AI Summary dialogs (#3122)
export * from './AISummaryDialog';

// EventDueDateCard removed (VHVU-042): canonical copy now lives in @spaarke/visuals
// (the only consumer, VisualHost, imports it from there). This copy was unused.

// Side Pane components (reusable across entity detail side panes)
export * from './SidePane';

// SprkChat - Reusable chat component with SSE streaming
export * from './SprkChat';

// DiffCompareView - AI revision diff comparison (side-by-side + inline)
export * from './DiffCompareView';

// LookupField - Reusable search-as-you-type lookup
export * from './LookupField';

// AiSummaryPopover - Reusable AI summary popover with lazy fetch and copy
export * from './AiSummaryPopover';

// FindSimilarViewerDialog - Reusable iframe dialog for DocumentRelationshipViewer
// (#714: renamed from FindSimilarDialog to end the name collision with the FindSimilar wizard family)
export * from './FindSimilarViewer';

// RelationshipCountCard - Document relationship count with drill-through
export * from './RelationshipCountCard';

// DocumentRelationshipGraph - graph data, API hook and node card shared by the
// DocumentRelationshipViewer code page and PCF (#3093)
export * from './DocumentRelationshipGraph';

// SearchFilters - FilterDropdown + DateRangeFilter shared by the SemanticSearch code page and PCF (#3093)
export * from './SearchFilters';

// Playbook - Shared playbook card grid, scope configuration, and analysis services
export * from './Playbook';

// Wizard - Multi-step dialog shell and infrastructure
export * from './Wizard';
// InAppWizardHost (task 112, D-26) — exported here, not from the domain-free Wizard barrel,
// because it mounts the five Create wizards.
export { InAppWizardHost } from './Wizard/InAppWizardHost';
export type {
  IInAppWizardHostProps,
  IInAppWizardRenderContext,
  InAppHostedWizardName,
  InAppWizardRenderer,
  InAppWizardRenderers,
} from './Wizard/InAppWizardHost';

// FileUpload - Generic drag-and-drop file upload components
export * from './FileUpload';

// CreateRecordWizard - Reusable multi-step record creation wizard
export * from './CreateRecordWizard';

// AiFieldTag - "AI" badge pill for pre-filled form fields
export * from './AiFieldTag';

// AiProgressStepper - Multi-step progress indicator for AI analysis operations
export * from './AiProgressStepper';

// LinearRunProgress - Presenter for Linear AI Consumer SSE progress events
// (paired with the `useLinearRunProgress` hook). Wave 12 R7 — shared substrate
// for Document Upload + Summarize + Context-pane consumers.
export * from './LinearRunProgress';

// InlineAiToolbar - Floating AI action toolbar that appears on text selection
export * from './InlineAiToolbar';

// CreateMatterWizard - Extracted matter creation wizard (IDataService abstraction)
export * from './CreateMatterWizard';

// CreateProjectWizard - Extracted project creation wizard (IDataService abstraction)
export * from './CreateProjectWizard';

// CreateEventWizard - Extracted event creation wizard (IDataService abstraction)
export * from './CreateEventWizard';

// CreateInvoiceWizard - Create New Invoice wizard (IDataService abstraction, task 030)
export * from './CreateInvoiceWizard';

// InvoiceSubmission - shared "submit an invoice PDF" wizard + Processing/Result screen (ebilling-r1 task 051;
// callbacks injected, so the external SPA and the internal entry point (task 052) both use it)
export * from './InvoiceSubmission';

// CreateReportCardWizard - Create New Report Card wizard (IDataService abstraction, task 040)
export * from './CreateReportCardWizard';

// CreateIpRightWizard - Create IP Right wizard (BFF lookups + BFF create; spaarke-ip-module-r1 task 042)
export * from './CreateIpRightWizard';

// IpRightActions - the "Right actions" dialog of an IP right (stage, base dates, key fields through their typed BFF routes)
export * from './IpRightActions';

// CreateTodoWizard - Extracted todo creation wizard (IDataService, todoflag=true)
export * from './CreateTodoWizard';

// CreateWorkAssignmentWizard - Extracted work assignment wizard (WizardShell direct)
export * from './CreateWorkAssignmentWizard';

// SummarizeFilesWizard - Extracted file summarization wizard (IDataService abstraction)
export * from './SummarizeFilesWizard';

// SlashCommandMenu - Floating command palette triggered by '/' in SprkChat input
export * from './SlashCommandMenu';

// PlaybookLibraryShell - Shared playbook browsing + execution shell (extracted from AnalysisBuilder)
export * from './PlaybookLibraryShell';

// WorkspaceShell - Declarative workspace layout (shell, section panels, action cards, metric cards)
export * from './WorkspaceShell';

// AssociateToStep - Wizard step for optionally associating a new record with an existing parent
export * from './AssociateToStep';

// PanelSplitter - Draggable, keyboard-accessible vertical panel divider
export * from './PanelSplitter';

// TodoDetail - Shared To Do Detail component (context-agnostic, ADR-012)
export * from './TodoDetail';

// ThemeToggle - Sun/moon toggle button for dark mode switching
export * from './ThemeToggle';

// DisplaySizeMenu - App-shell "Display size" (Default/Large/Extra-large) menu
// driving the P0.5 uiScale control (spec FR-06 / design §6.9)
export * from './DisplaySizeMenu';

// RecordCardShell - Shared card shell for all entity record cards (Documents, Matters, Todos, etc.)
export * from './RecordCardShell';

// FilePreviewDialog - Shared document preview dialog (iframe + toolbar actions)
export * from './FilePreview';

// DocumentToolbar - Reusable icon toolbar (reload/add/email/open) for document grids
export * from './DocumentToolbar';

// DocumentEmailWizard - Multi-select wizard for emailing one or more documents
export * from './DocumentEmailWizard';

// ThreePaneLayout - Reusable three-pane shell with draggable splitters (Wave 1, task 010)
export * from './ThreePaneLayout';

// PaneHeader - Canonical pane-header primitive (icon + title + rightSlot) for SpaarkeAi three-pane shell (FR-01, task 010)
export * from './PaneHeader';

// PaneHeaderToolsMenu - Shared pane-header "⋮ tools" trigger + dropdown (C-12, spaarke-ontology-platform-r1 reuse audit D5)
export * from './PaneHeaderToolsMenu';

// TagFilter - Generic multi-select chip filter for Fluent v9 (FR-SC-01, matter-ui-r1 task 010)
export * from './TagFilter';

// RowActionMenu - the ONE shared descriptor-driven row-action menu (C-9; DocumentRowMenu and the four former
// bespoke row menus are built on it)
export * from './RowActionMenu';

// DocumentRowMenu - 3-dot row-action menu for document grids (FR-SC-02, matter-ui-r1 task 011)
export * from './DocumentRowMenu';

// EmptyState - Generic centered icon+heading+description empty-state shell (C-11, spaarke-ontology-platform-r1 reuse audit D6)
export * from './EmptyState';

// ContentStateMessage - what a surface shows for content the server returned with a state (unavailable / try again)
export * from './ContentStateMessage';

// DataGrid - Spaarke DataGrid Framework R1 (task 001: tokens; tasks 003-008: component + chips + command bar)
export * from './DataGrid';

// Kanban - Generic Kanban primitives (board + slot-based card + column types)
// Hoisted from SmartTodo-local per smart-todo-decoupling-r3 task 010 (NFR-02 + FR-08).
export * from './Kanban';

// RecordNavigationModalShell - Universal modal shell for cross-record navigation
// + cross-frame dirty-check protocol (smart-todo-r4 task 010, FR-12/FR-14)
export * from './RecordNavigationModalShell';

// SelectionAwareToolbar - Slot-based action toolbar visible only when ≥1 item selected (R4 task 012 / B FR-08)
export * from './SelectionAwareToolbar';

// ViewToggle - List/Card segmented control matching SemanticSearchControl icon set (R4 task 012 / B FR-09)
export * from './ViewToggle';

// OrientationToggle - Horizontal ↔ vertical layout toggle icon button (R4 task 012 / F FR-28)
export * from './OrientationToggle';

// PolymorphicPicker - Shared Fluent v9 entity picker (title + ToolbarButton + Menu)
// backed by Xrm.Utility.lookupObjects. Extracted from RegardingResolver + AssociationResolver
// per set-regarding-and-field-mapping-resolver-r1 FR-C2-01 + FR-A1-03 (Wave 2 task 021).
export * from './PolymorphicPicker';

// HeaderToolbar - Icon-slot toolbar for record-header composition
// (record-header-and-notepad-r1 FR-01, task 002)
export * from './HeaderToolbar';

// RecordCommandBar - Record-level action bar (hide-don't-disable descriptors,
// overflow menu) composing HeaderToolbar, plus the RECORD_ACTION_ICONS map
// (spaarke-SPA-external-access-platform-r4 FR-04/FR-05, task 001)
export * from './RecordCommandBar';

// RecordHeader - Card chrome (RecordHeaderShell), grid primitive (FieldGrid),
// and four field renderers (TextField, LookupField, OptionSetField, TextareaField)
// (record-header-and-notepad-r1 FR-02/03/04, tasks 003–008)
export * from './RecordHeader';

// (WizardRegistry / resolveWizard DELETED 2026-10-03 — reuse audit C-20: zero consumers; its own
// header instructed edits that were silent no-ops. The ONE live wizard-key resolver is
// VisualHost's local WIZARD_KEY_TO_PAGE / resolveWizardPage in VisualHostRoot.tsx.)

// WizardFollowOns - Shared, config-driven "Next Steps" follow-on card grid +
// reusable follow-on steps (incl. net-new AddTodoFollowOnStep), the generalized
// successors to the duplicated Next-Steps/SendEmail copies in CreateRecordWizard/
// CreateMatterWizard/CreateWorkAssignmentWizard/SummarizeFilesWizard
// (visual-host-create-button-r1 §5.9, task 020).
//
// Task 021 deleted CreateRecordWizard's old FollowOnSteps/AssignWork/CreateEvent
// copies, removing the name collision that previously forced a curated re-export
// here — so this is now a plain `export *`.
export * from './WizardFollowOns';

// EmailComposer - Canonical email-composer engine + sub-components + the three
// semantic wrappers (task 020/021, FR-12, ADR-045). Replaces the 6 ad-hoc client
// send-email implementations.
export * from './EmailComposer';

// (#713, 2026-08-03: the LEGACY components/SendEmailDialog is DELETED — the
// explicit re-export below is now the sole SendEmailDialog source, kept for
// import-shape stability alongside the EmailComposer star.)
// Name-collision disambiguation (task 021): the NEW canonical dialog wrapper
// (`EmailComposer/wrappers/SendEmailDialog`, mount='dialog', onSent/onClose API)
// wins the `SendEmailDialog` / `ISendEmailDialogProps` names on the main barrel
// over the LEGACY single-caller `components/SendEmailDialog` (onSend API) per
// design §5.1.1 — "becomes the canonical dialog wrapper". An explicit re-export
// shadows the two `export *` sources so the resolution is deterministic (both
// legacy `export * from './SendEmailDialog'` above and the engine star would
// otherwise silently drop the ambiguous name). The legacy component file is
// preserved and still reachable via the `pcf-safe` subpath + its explicit path
// until task 060 (W6) migrates FilePreviewDialog off the old `onSend` API.
export { SendEmailDialog, type ISendEmailDialogProps } from './EmailComposer';

// CommunicationTimeline - Polling conversation/timeline component (task 060,
// FR-10, ADR-026 Path-A exception). Renders a thread's persisted
// `sprk_communication` rows (email + chat interleaved, reply-nested), a
// compose box reusing `<EmailComposer/>` sub-components, an unread
// indicator, and polls the BFF thread-read + unread-count endpoints
// (task 050) on a configurable ~5s interval. NO client-side ACS SDK (NFR-04).
export * from './CommunicationTimeline';

// ConversationView - Teams-style chat-bubble renderer keyed on SENDER IDENTITY
// (systemuserid, from FR-18), not email-string (task 011, FR-02/03). New
// presentation over the CommunicationTimeline core (reducer/poll/buildTimeline
// reused, not forked): mine-right/others-left alignment, day dividers, and
// per-message status on own bubbles.
export * from './ConversationView';

// ConversationWorkspace - Mount-agnostic two-pane shell: thread list (name +
// unread + word-filter + create-＋) beside a conversation, optional `regarding`
// filter (task 012, FR-01/10/16). Right pane wired via the `renderConversation`
// seam - Phase-4 hosts (PCF/widget/code-page) inject ConversationView + the
// current user's systemuserid. All-mode -> FR-16 list; record-mode -> existing
// by-regarding read (CLAUDE.md §6.5 Path A exception, both server-access-filtered).
export * from './ConversationWorkspace';

// MessageQuickView - Fluent v9 Popover: 200-char message preview (email shows
// to/from/date/subject) + an open→pin action that calls the host-wired `onPin`,
// which drives ConversationView's new `scrollToMessage(id)` imperative handle
// (forwardRef) to scroll + transiently highlight the bubble (task 023, FR-05).
export * from './MessageQuickView';

// NewThreadModal - Fluent v9 modal to create a named, record-anchored thread
// (POST /threads) with an optional first message via the existing send engine.
export * from './NewThreadModal';

// NewDirectMessageModal - start (find-or-create) a 1:1 Direct conversation with one
// internal user (POST /threads/direct) and an optional first message (fm task 055).
export * from './NewDirectMessageModal';

// ModalWindowControls - the standard Spaarke modal window-controls cluster
// (maximize/restore + close ×), right-aligned in a dialog header. Shared so all
// modals standardize on the same chrome (owner UAT 2026-07-31 item 4).
export * from './ModalWindowControls';

// TrackingFieldTrio - Entity-agnostic Monitor/High-Priority/Access-Permission
// flag trio, lifted from the TrackingFieldTrio PCF (task 023, FR-14). Options
// (segments + field labels) are injected via props — no `sprk_communication`
// hardcoding in the shared core. Consumed by the PCF (deep `dist` import) and
// the Phase-3 reading-pane tracking view (task 035).
export * from './TrackingFieldTrio';

// SprkModal - the canonical Spaarke modal system (spaarke-modal-system, FR-01):
// the Fluent v9 Dialog-envelope shell + six presets (Confirm/Choice/Form/Preview/
// Browse/Wizard), all thin configs sharing one size scale, standard header/footer,
// and dismiss semantics. No name collisions with existing exports (verified task
// 009) -> a plain `export *`; see docs/standards/MODAL-DESIGN-SYSTEM.md + ADR-050.
export * from './SprkModal';

// GetStartedCards - the shared "Quick Start" create menu (GetStartedCardsWidget) +
// the full-menu create-record chooser (CreateRecordChooserModal). Relocated here from
// @spaarke/ai-widgets (email-communication-intelligence-r2 task 064) so ANY surface —
// the SpaarkeAi Assistant, the reconciliation AI-widget, the standalone reconciliation
// code page, and future surfaces — can present the full create menu without depending
// on the heavy ai-widgets bundle. `@spaarke/ai-widgets` re-exports these for back-compat.
export { GetStartedCardsWidget } from './GetStartedCards/GetStartedCardsWidget';
export type { GetStartedCardId, GetStartedCardsWidgetProps } from './GetStartedCards/GetStartedCardsWidget';
export { CreateRecordChooserModal } from './GetStartedCards/CreateRecordChooserModal';
export type {
  CreateRecordChooserModalProps,
  ChooserCreatedRecordRef,
  ChooserFileArgs,
} from './GetStartedCards/CreateRecordChooserModal';

// StatusBadge - generic status/severity badge (label + tone), no domain
// vocabulary. The ONE legitimately-new UI primitive added by
// spaarke-ontology-platform-r1 task 012 (C-4, spec FR-28/FR-41).
export * from './StatusBadge';

// AccessGrantModal - the person-icon access-grant modal opened from
// TrackingFieldTrio's onOpenGrantModal (task 040 → 041, teams-app-r1). Built
// directly on the SprkModal base shell (Family 2 per MODAL-DECISION-CRITERIA);
// writes sprk_externalrecordaccess exclusively through the built BFF endpoints
// (/grant, /invite, /revoke) — context-agnostic (ADR-012), no Xrm
// dependency in the shared core.
export * from './AccessGrantModal';

// RecordFamilyModal - lists a record's Family (GET /api/v1/records/{table}/{id}/family, FR-31) on the
// BrowseModal preset and hands the rows the person ticked to a caller-supplied action handler
// (field-mapping-server-write-path-r1 task 073, FR-32). Opened from TrackingFieldTrio's onOpenFamily (task 074).
export * from './RecordFamilyModal';

// StatusBadge - generic status/severity badge (label + tone), no domain
// vocabulary. The ONE legitimately-new UI primitive added by
// spaarke-ontology-platform-r1 task 012 (C-4, spec FR-28/FR-41); `success`
// tone added by task 057 (D-24).
export * from './StatusBadge';

// ConsoleKit - Spaarke Console kit pieces with no Fluent/shared equivalent:
// EvidenceLine, StatusBar, RecordRow, AggregateCard + the console-state to
// StatusBadge-tone table (spaarke-ontology-platform-r1 task 057, FR-28/D-24).
export * from './ConsoleKit';

// Worklist - MatterCard, the ONE worklist row component (one card per core record,
// one IssueLine per Work Item; data-driven variants). spaarke-ontology-platform-r1
// task 051 (FR-25/FR-28, D-24).
export * from './Worklist';

// DecisionRecords - the Decision Record tab (task 045, D-47): decided items + their record, class filter, Open = wizard read-only.
export * from './DecisionRecords';

// DecisionWizard - the decision wizard: one WizardShell consumer for every Decide and Do decision,
// mounted in-app (D-26), posting one review to the commit route (D-17). spaarke-ontology-platform-r1
// task 058 (FR-26, FR-28).
export * from './DecisionWizard';

// OntologyAdmin - the "Ontology admin" workspace tab shell (Rules, Classification) and its capability probe client;
// registered by the host only when the probe says the caller can author policies (D-22). spaarke-ontology-platform-r1
// task 104 (FR-56).
export * from './OntologyAdmin';

// RecordDecisions - one record's open Decide items decided in the embedded DecisionWizard, hosted by the Record Decisions dialog
// code page (spaarke-intake-pipeline-r1 task 018, FR-11). Main barrel only: not pcf-safe.
export * from './RecordDecisions';

// DocumentSubjectPicker - "choose what Legal reviews": a table of uploaded files with their recognised type, 1-3 ticks, an
// inline warning and optional reason for a file not recognised as the request type. Generic over the request type; hosts pass
// rows and callbacks. spaarke-intake-pipeline-r1 task 021c-6. Main barrel only: not pcf-safe.
export * from './DocumentSubjectPicker';

// DocketClosing - quick close, bulk quick close and confirm for rules-engine Tasks, over the task 409 closure routes
// (spaarke-rules-engine-r1 task 602, FR-19). Main barrel only: not pcf-safe.
export * from './DocketClosing';

// DocketTaskChoice - the Tasks an Action would create and which of them the person leaves out (spaarke-rules-engine-r1 task 408b-2).
// Main barrel only: not pcf-safe.
export * from './DocketTaskChoice';

// RuleProvenancePanel - where a rules-engine Task came from (side panel), and the timeline/provenance read client
// (spaarke-rules-engine-r1 task 601, FR-27, FR-37). Main barrel only: not pcf-safe.
export * from './RuleProvenancePanel';
