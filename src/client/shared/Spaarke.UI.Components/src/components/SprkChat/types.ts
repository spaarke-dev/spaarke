/**
 * SprkChat Types
 *
 * Type definitions for the SprkChat component and its sub-components.
 * Aligns with the ChatEndpoints.cs API contract (AIPL-054).
 *
 * @see ADR-012 - Shared Component Library
 * @see ADR-021 - Fluent UI v9
 * @see ADR-022 - React 16 APIs only
 */

// Type-only import: keeps types.ts free of runtime dependencies on the hook.
// `ChatAttachment` is the canonical attachment-ready payload shape produced
// by `useChatFileAttachment`. Used by `ISprkChatProps.onAttachmentReady`
// (R4 task 042 / W-4).
// `AttachmentChip` is the in-flight chip shape (status: extracting | ready |
// error) used by R5 task 020 / D2-11 chat-pane orchestration props for the
// "N files attached" indicator, per-file remove cascade, and ready-batch
// inline-confirmation injection.
import type { ChatAttachment, AttachmentChip } from './hooks/useChatFileAttachment';
import type { INextStepChip } from './OutcomeCard';
import type { AuthenticatedFetchFn as ThrowingFetchFn } from '../../utils/fetchTypes';

// ─────────────────────────────────────────────────────────────────────────────
// Chat Message Types
// ─────────────────────────────────────────────────────────────────────────────

/** Role of a chat message, matching the server-side ChatMessageRole enum. */
export type ChatMessageRole = 'User' | 'Assistant' | 'System';

// ─────────────────────────────────────────────────────────────────────────────
// Message Metadata Types (Phase 2E / 2F structured response wiring)
// ─────────────────────────────────────────────────────────────────────────────

/**
 * A plan step as received in a plan_preview message's metadata.
 * Mirrors PlanStep from PlanPreviewCard but is defined here to avoid
 * circular imports between types.ts and PlanPreviewCard.tsx.
 */
export interface IChatMessagePlanStep {
  /** Stable unique identifier for this step. */
  id: string;
  /** Human-readable description of what this step does. */
  description: string;
  /** Current execution status; defaults to 'pending' before execution begins. */
  status: 'pending' | 'running' | 'completed' | 'failed';
  /** Optional partial result text shown below the step description. */
  result?: string;
}

/**
 * Optional metadata on a chat message carrying structured response data.
 *
 * When `responseType` is present the message is rendered by SprkChatMessageRenderer
 * or PlanPreviewCard rather than as plain text.
 *
 * - 'markdown'            → SprkChatMessageRenderer (default plain-text card)
 * - 'citations'           → SprkChatMessageRenderer citations layout
 * - 'diff'                → SprkChatMessageRenderer diff card
 * - 'entity_card'         → SprkChatMessageRenderer entity card
 * - 'action_confirmation' → SprkChatMessageRenderer action confirmation card
 * - 'plan_preview'        → PlanPreviewCard (plan gate — task 2F)
 * - 'outcome_card'        → SprkChatMessageRenderer OutcomeCard (Completion Engine — task 035)
 */
export interface IChatMessageMetadata {
  /**
   * Discriminates the card renderer to use.
   * When absent or 'markdown', the message renders as plain text (legacy behaviour).
   */
  responseType?:
    | 'markdown'
    | 'citations'
    | 'diff'
    | 'entity_card'
    | 'action_confirmation'
    | 'plan_preview'
    | 'document_status'
    // spaarke-ai-architecture-redesign-r2 task 035 (FR-A1-06) — structured side-effect
    // completion card. `data` carries the server OutcomeCard v1 shape; rendered by
    // SprkChatMessageRenderer via the OutcomeCard component.
    | 'outcome_card'
    // chat-routing-redesign-r1 task 117b — file-aware playbook options card.
    // Rendered by SprkChatMessageRenderer with click handlers passed from
    // SprkChat (onSelectPlaybook, onOpenLibraryModal) — FR-50 + FR-51.
    | 'playbook_options'
    | string;

  /**
   * Structured response data passed to SprkChatMessageRenderer.
   * Shape depends on responseType:
   *   markdown:            { text: string }
   *   citations:           { text: string; citations: ICitationRef[] }
   *   diff:                { summary: string; proposedText: string }
   *   entity_card:         { entityName, entityType, entityId, fields? }
   *   action_confirmation: { actionName, status, summary }
   */
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  data?: Record<string, any>;

  /**
   * Plan title shown in PlanPreviewCard header.
   * Only meaningful when responseType === 'plan_preview'.
   */
  planTitle?: string;

  /** Characters at the start of the content that are shown as plain words, not as markdown. */
  plainLength?: number;

  /**
   * Ordered plan steps for PlanPreviewCard.
   * Only meaningful when responseType === 'plan_preview'.
   */
  plan?: IChatMessagePlanStep[];

  /**
   * Citations of a streamed Assistant reply, stored on the message when the `citations`
   * SSE event arrives so its [N] markers stay clickable after later turns are added.
   */
  citations?: ICitation[];

  /**
   * spaarkeai-compose-r2 DEF-12 — marks this Assistant message as the CONFIRMATION for an
   * applied Compose AI edit (a pending redline in the document). When present, the message
   * renders the per-message Accept / Reject / Try-another controls (in place of the removed
   * in-editor `compose-redline-controls` bar) — but ONLY while this edit is still the live
   * pending one (SprkChat gates on `activeComposeEditLedgerRef` matching `ledgerRef`). The
   * message body stays summary-only; the reasoning lives in the Context Execution Trace, and
   * the proposed text is the redline in the document — neither is dumped here.
   */
  composeEdit?: {
    /** Addressable ledger key `{bindingId}@t{n}` of the applied compose output (the control target). */
    ledgerRef: string;
    /** `sprk_playbookconsumer` Binding id that produced the edit. */
    bindingId: string;
  };

  /**
   * spaarkeai-compose-r2 FIX #7a — marks this Assistant message as the PERSISTENT confirmation for a
   * Compose document persisted via "Add to DMS" (create-on-save). When present (and the host provides
   * `onOpenSavedPreview`), the message renders an "Open preview" button that opens the File Preview
   * modal for `documentId`. Replaces the transient in-editor Saved ✓ banner's preview link.
   */
  savedPreview?: {
    /** `sprk_documentid` of the persisted document (the File Preview modal target). */
    documentId: string;
    /** Display name for the preview modal title. */
    fileName?: string;
  };

  /**
   * P1-5 (assistant-enhancements-r1 UAT 2026-07-18) — short collapsed label for a
   * `responseType: 'file-status'` message ("I have your file…" / "Classified … as …").
   * These per-file processing entries were dominating the transcript; SprkChatMessage
   * renders them as a compact, collapsed-by-default `<details>` row whose summary is this
   * label and whose expanded body is the full `content`. Absent → a generic label.
   */
  fileStatusSummary?: string;
}

/** A single chat message, matching ChatSessionMessageInfo from the history endpoint. */
export interface IChatMessage {
  /** Message role */
  role: ChatMessageRole;
  /** Message text content */
  content: string;
  /** UTC timestamp when the message was created */
  timestamp: string;
  /**
   * Optional structured response metadata (Phase 2E / 2F).
   * When present and responseType is not 'markdown', the message is rendered
   * by SprkChatMessageRenderer or PlanPreviewCard instead of plain text.
   */
  metadata?: IChatMessageMetadata;
}

// ─────────────────────────────────────────────────────────────────────────────
// Chat Session Types
// ─────────────────────────────────────────────────────────────────────────────

/** A chat session, matching ChatSessionCreatedResponse from the create endpoint. */
export interface IChatSession {
  /** The session identifier */
  sessionId: string;
  /** UTC timestamp of session creation */
  createdAt: string;
}

// ─────────────────────────────────────────────────────────────────────────────
// SSE Event Types
// ─────────────────────────────────────────────────────────────────────────────

// ─────────────────────────────────────────────────────────────────────────────
// AI Pane SSE Event Types (output_pane / source_pane / source_highlight)
// ─────────────────────────────────────────────────────────────────────────────

/**
 * A raw SSE pane-routing event forwarded from the BFF stream.
 * These events carry widgetType + payload and are consumed by OutputPanel
 * and SourcePanel to render the correct widget. They are NOT chat tokens;
 * SprkChat routes them via the onPaneEvent callback rather than rendering them.
 *
 * The one pane-event definition (DEF-006, P-6). `@spaarke/ai-widgets` aliases
 * it as `AiPaneEvent`; it lives here because this package cannot import
 * ai-widgets (ai-widgets depends on ui-components).
 */
export interface IAiPaneEvent {
  /** Discriminates the target pane and event semantics. */
  event: 'output_pane' | 'source_pane' | 'source_highlight';
  /**
   * Widget type string matching OutputWidgetType or SourceWidgetType enum values
   * (e.g. "AnalysisEditor", "DocumentViewer"). Present on output_pane and source_pane events.
   */
  widgetType?: string;
  /**
   * Widget-specific data payload (shape is widget-dependent).
   * Present on output_pane and source_pane events; absent on source_highlight.
   */
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  payload?: any;
  /**
   * Source reference identifier for the widget being highlighted.
   * Present on source_highlight events.
   */
  sourceRef?: string;
  /**
   * Selection reference within the source widget (e.g. citation ID or range).
   * Present on source_highlight events.
   */
  selectionRef?: string;
}

/**
 * SSE event types emitted by the streaming endpoints.
 *
 * Phase 2F additions (task 072):
 * - 'plan_preview'       — emitted by /messages when compound intent is detected
 * - 'plan_step_start'    — emitted by /plan/approve before each step begins
 * - 'plan_step_complete' — emitted by /plan/approve after each step finishes
 */
export type ChatSseEventType =
  | 'token'
  | 'done'
  | 'error'
  | 'suggestions'
  | 'citations'
  | 'typing_start'
  | 'typing_end'
  | 'plan_preview'
  | 'plan_step_start'
  | 'plan_step_complete'
  | 'document_processing_start'
  | 'document_processing_complete'
  | 'document_processing_error'
  | 'action_confirmation'
  | 'action_success'
  | 'action_error'
  | 'dialog_open'
  | 'navigate'
  | 'document_stream_start'
  | 'document_stream_token'
  | 'document_stream_end'
  // R6 Pillar 6c / task 095 — ContextEventEmitter trace bridge. Carries one
  // of the 6 typed context.* events from the BFF to the frontend via the
  // chat SSE stream. The frontend SprkChat host forwards verbatim to the
  // `context` PaneEventBus channel where ExecutionTraceWidget renders it.
  // ADR-015 binding: payload contains typed enumerated fields ONLY (no user
  // content). ADR-030 compliant: existing `context` channel, additive event
  // types (see ContextPaneEvent in @spaarke/ai-widgets).
  | 'context_event'
  // chat-routing-redesign-r1 task 117a/117b — file-aware playbook routing
  // surfaces top-N candidates + an Open Library CTA inline in the chat.
  | 'playbook_options'
  // FR-P2-03 task 032 — capture_mode: modal wizard escape for a suspended
  // capability invocation with missing required args (pending elicitation
  // Gate marker precedes this event — ADR-040).
  | 'elicitation_modal'
  // spaarke-ai-architecture-redesign-r2 task 044 / task 044c — emitted by
  // SideEffectGateAIFunction.cs (~line 490) on the AUTO-EXECUTE (no-dialog) gate
  // leg, AFTER the Confirmation Policy v2 engine resolved to Execute/ExecuteWithUndo
  // and the tool ran without a confirmation dialog. Carries the task-035 Completion
  // Engine's OutcomeCard view-projection (ChatSseActionOutcomeData) — the
  // counterpart to `action_confirmation` for the no-dialog path. The client routes
  // this to the SAME `outcome_card` render the gate-RESUME leg uses.
  | 'action_outcome'
  // spaarkeai-assistant-enhancements-r1 P0(b) (2026-07-17) — TEXT/agent-path
  // surface launch. Emitted by BindingCapabilityTool.cs when a capability the
  // agent turn selected routes to a `surface_launch`-disposition Binding: the
  // client opens the pre-seeded create surface (matter/event/task wizard, …)
  // via `launchSurface`. The Click path already branches on the terminal
  // chunk's `disposition`; this is its text-path analogue (SessionOutput ledger
  // entry precedes this event — ADR-040).
  | 'surface_launch';

/**
 * The structural kind of a follow-up suggestion (spaarkeai-assistant-enhancements-r4
 * task 021a/021b — grounded, capability-backed suggestions; design delta §5/§5a/§9a).
 *
 * Replaces the legacy untyped `suggestions: string[]` wire shape. The kind is
 * STRUCTURAL (never a keyword heuristic on the label — that heuristic is banned by
 * ASSISTANT-UI-ELEMENT-CRITERIA), so a genuine action can never render as a
 * conversational pill and vice-versa:
 *   - `capability` — "does something": carries a real `targetBindingId` the model
 *     selected from the closed candidate menu (ADR-039). Clicking dispatches that
 *     exact Binding via the existing Click path. Guaranteed to work.
 *   - `question`   — "asks the assistant something": carries only `label`. Clicking
 *     re-enters the grounded agent loop (safe by construction — ADR-039 grounded
 *     outcomes: dispatch, cited answer, clarifying question, or honest refusal).
 *   - `action`     — one of the deterministic missing-context shortcuts keyed off
 *     `actionId` ∈ {upload, search, select} (the legacy `[action:*]` chips, now
 *     carried structurally instead of as a string prefix).
 */
export type SprkChatFollowupKind = 'capability' | 'question' | 'action';

/**
 * One typed follow-up suggestion emitted by the `suggestions` SSE event
 * (021a `ChatSseFollowupItem`, camelCase on the wire). Branch on `kind` — NOT on
 * the presence of `targetBindingId`/`actionId` (nulls are serialized). Server
 * authors the label grammar so it agrees with the affordance (imperative for
 * capability/action, interrogative for question).
 */
export interface ISprkChatFollowup {
  /** Structural kind — drives both routing and the rendered chip variant. */
  kind: SprkChatFollowupKind;
  /** Chip text (always present). */
  label: string;
  /** The Binding to dispatch via the Click path — present + non-null ONLY for `kind === 'capability'`. */
  targetBindingId?: string | null;
  /** The deterministic shortcut id — present + non-null ONLY for `kind === 'action'` ∈ {upload, search, select}. */
  actionId?: string | null;
}

/** A parsed SSE event from the stream, matching ChatSseEvent from the server. */
export interface IChatSseEvent {
  /** Event type */
  type: ChatSseEventType;
  /** Text content for token events; error message for error; null for done/suggestions/citations */
  content: string | null;
  /** Typed follow-up items for "suggestions" events; null/undefined for other event types (021a wire shape). */
  suggestions?: ISprkChatFollowup[];
  /** Structured payload for rich event types (citations). Maps to ChatSseEvent.Data on the server. */
  data?: IChatSseEventData | null;
}

/**
 * Structured data payload carried by rich SSE event types.
 * For "citations" events, contains the ordered citations array.
 * For "suggestions" events, contains the suggestions string array.
 * For "plan_preview" events, contains the plan preview payload (Phase 2F).
 * For "plan_step_start" events, contains the step ID and index (Phase 2F).
 * For "plan_step_complete" events, contains the step result or error (Phase 2F).
 */
export interface IChatSseEventData {
  /** On a "token" event: the token is shown as plain words, not as markdown. */
  plainWords?: boolean;

  /** Citation items from a "citations" event. */
  citations?: ICitationSseItem[];
  /** Typed follow-up items from a "suggestions" event (1-3 items; 021a `ChatSseFollowupItem[]`). */
  suggestions?: ISprkChatFollowup[];

  // ── plan_preview fields (task 071, Phase 2F) ────────────────────────────────
  /** Unique plan ID echoed back on POST /plan/approve. Only in 'plan_preview' events. */
  planId?: string;
  /** Display title for the PlanPreviewCard header. Only in 'plan_preview' events. */
  planTitle?: string;
  /** Ordered steps for PlanPreviewCard. Only in 'plan_preview' events. */
  steps?: IPlanPreviewStep[];
  /** Optional analysis record ID for write-back plans. Only in 'plan_preview' events. */
  analysisId?: string;
  /** Canonical field path for write-back steps. Only in 'plan_preview' events. */
  writeBackTarget?: string;

  // ── plan_step_start fields (task 072, Phase 2F) ─────────────────────────────
  /** Step identifier. In 'plan_step_start' and 'plan_step_complete' events. */
  stepId?: string;
  /** 0-based step index. Only in 'plan_step_start' events. */
  stepIndex?: number;

  // ── plan_step_complete fields (task 072, Phase 2F) ──────────────────────────
  /**
   * Execution status: "completed" or "failed" (plan_step_complete) — OR the
   * OutcomeCard terminal disposition "succeeded" | "partial" | "failed"
   * (action_outcome, task 044c). Widened beyond the two-value plan_step_complete
   * union so both event shapes type-check without a literal-union collision;
   * each handler reads only the values relevant to its own event type.
   */
  status?: 'completed' | 'failed' | 'succeeded' | 'partial' | string;
  /** Brief result snippet shown on success. Only in 'plan_step_complete' events. */
  result?: string | null;
  /** Machine-readable error code on failure. Only in 'plan_step_complete' events. */
  errorCode?: string | null;
  /** Human-readable error message on failure. Only in 'plan_step_complete' events. */
  errorMessage?: string | null;

  // ── action_confirmation fields (task R2-039) ─────────────────────────────────
  /** Action identifier. In 'action_confirmation', 'action_success', 'action_error' events. */
  actionId?: string;
  /** Human-readable action name. In 'action_confirmation' events. */
  actionName?: string;
  /** Action summary. In 'action_confirmation' events. */
  summary?: string;
  /** Extracted parameters. In 'action_confirmation' events. */
  parameters?: Record<string, string>;
  /** Human-readable message. In 'action_success' and 'action_error' events. */
  message?: string;

  // ── dialog_open fields (task R2-039) ─────────────────────────────────────────
  /** Code Page web resource name. In 'dialog_open' events. */
  targetPage?: string;
  /** Pre-populated field values for the dialog. In 'dialog_open' events. */
  prePopulateFields?: Record<string, string>;
  /** Optional dialog width percentage. In 'dialog_open' events. */
  width?: number;
  /** Optional dialog height percentage. In 'dialog_open' events. */
  height?: number;

  // ── navigate fields (task R2-052) ───────────────────────────────────────────
  /** Fully constructed navigation URL. In 'navigate' events. */
  url?: string;
  // targetPage is reused from dialog_open fields above for navigate events.
  // parameters is reused from action_confirmation fields above for navigate events.
  /** Playbook ID that triggered the navigation. In 'navigate' events. */
  playbookId?: string;
  /** Playbook display name. In 'dialog_open' and 'navigate' events. */
  playbookName?: string;

  // ── playbook_options fields (chat-routing-redesign-r1 task 117a/117b) ───────
  // Carried verbatim in the SSE `data` envelope. Locked by spec FR-49.
  /** Top-N candidate playbooks. Present only in `playbook_options` events. */
  candidates?: IPlaybookOptionCandidate[];
  /** Whether the chat should also render the Open Library CTA. Always `true` per FR-51. */
  libraryModalCta?: boolean;
  /** Session attachment identifiers correlating the candidates to uploaded files. */
  sessionAttachmentIds?: string[];
  /** Whether the upstream reranker ran for this event. Telemetry signal. */
  rerankInvoked?: boolean;
  /** Controlled-vocabulary tag describing the rerank outcome (when invoked). */
  rerankReason?: string | null;

  // ── context_event fields (R6 task 095 — Pillar 6c trace bridge) ─────────────
  //
  // Discriminant + 6 typed sub-shapes, mirroring ContextPaneEvent in
  // @spaarke/ai-widgets/events/PaneEventTypes. ADR-015 binding: ONLY the typed
  // enumerated fields below are read — never arbitrary free-form attributes.
  //
  // The frontend SprkChat host receives `context_event` SSE events and forwards
  // each payload verbatim to the `context` PaneEventBus channel so subscribers
  // (ExecutionTraceWidget) can render in real time.

  /**
   * Trace event sub-type. Matches the six R6 task 059 / 063 discriminants,
   * plus `tool_chain` (ai-architecture-redesign-r1 task 046 / FR-P3-07 — a
   * session-ledger ToolChain segment persisted by the BFF; ADR-040 storage-
   * precedes-rendering) and the `consumer_chips` client-tolerance leg.
   * Present on 'context_event' SSE events ONLY.
   */
  contextEventType?:
    | 'tool_call_started'
    | 'tool_call_completed'
    | 'knowledge_retrieved'
    | 'playbook_node_executing'
    | 'playbook_node_completed'
    | 'decision_made'
    | 'tool_chain'
    | 'consumer_chips'
    | 'workspace_open_tab';

  /** ISO-8601 UTC timestamp of the trace event. Present on 'context_event'. */
  contextTimestamp?: string;

  /** Registered tool name (tool_call_* events). */
  contextToolName?: string;

  /** Tool / decision correlation GUID (tool_call_*, decision_made). */
  contextDecisionId?: string;

  /** Tool outcome enum (tool_call_completed). */
  contextOutcome?: string;

  /** Wall-clock duration ms (tool_call_completed, playbook_node_completed). */
  contextDurationMs?: number;

  /** Knowledge source identifier (knowledge_retrieved). */
  contextKnowledgeSourceId?: string;

  /** Numeric relevance score 0..1 (knowledge_retrieved). */
  contextRelevanceScore?: number;

  /** Result count (knowledge_retrieved). */
  contextResultCount?: number;

  /** Playbook GUID (playbook_node_*). */
  contextPlaybookId?: string;

  /** Node GUID (playbook_node_*). */
  contextNodeId?: string;

  /** Node type enum (playbook_node_executing). */
  contextNodeType?: string;

  /** Routing-layer identifier (decision_made). */
  contextLayer?: string;

  /** Decision enum-like string (decision_made). */
  contextDecision?: string;

  /** Capability name (decision_made). */
  contextCapabilityName?: string;

  // ── tool_chain fields (ai-architecture-redesign-r1 task 046 / FR-P3-07) ──
  //
  // The PERSISTED session-ledger ToolChain segment (ADR-040: the BFF appends
  // the segment to the ledger, THEN emits this frame). NFR-07 / ADR-015
  // binding: identifiers / redacted filter summaries / counts / durations
  // ONLY — argsSummary is redacted at recording time server-side; citation
  // ids stay in the ledger (a count rides the wire).

  /** 1-based session turn of the persisted ToolChain segment (tool_chain). */
  contextTurn?: number;

  /** The persisted ledger segment's ordered tool calls (tool_chain). */
  contextToolChainCalls?: ReadonlyArray<{
    toolId?: string;
    argsSummary?: string;
    resultCount?: number;
    citationCount?: number;
    durationMs?: number;
  }>;

  // ── workspace_open_tab fields (ai-architecture-redesign-r1 G-P3 UAT round-2 R2-D) ──
  //
  // Server-initiated LIVE workspace tab open (SendWorkspaceArtifactHandler,
  // widgetType 'Workspace' — e.g. the Compose layout). The host bridge
  // dispatches PaneEventBus `workspace.widget_load` with these fields — the
  // same mechanism the Workspaces menu uses. ADR-015: registry key + tab
  // title + identifiers only.

  /** Client workspace-widget registry key (workspace_open_tab), e.g. 'workspace'. */
  contextWidgetType?: string;

  /** Tab display title (workspace_open_tab). */
  contextDisplayName?: string;

  /** Server-generated tab correlation id (workspace_open_tab). */
  contextTabId?: string;

  /** JSON-serialized widgetData for the tab's widget (workspace_open_tab). */
  contextWidgetDataJson?: string;

  // ── consumer_chips fields (ai-architecture-redesign-r1 task 023 / FR-P1-04) ──
  //
  // Next-step chips sourced from a Binding row's `sprk_chiptransitions` (D4 /
  // ADR-039). RESOLVED at task 023b: the SHIPPED server chip contract is the
  // task-022 Event stream's top-level `chips` ChatSseEvent
  // (`data: {sourceBindingId, chips: EventChip[]}` with EventChip =
  // `{targetBindingId, label, args?}`) — the server does NOT emit
  // `consumer_chips` context events (single-wire-shape decision; EventChip
  // also rides inside event_confirmation/event_notice payloads). This
  // `contextChips` leg remains as client-side tolerance only. Hosts parse ANY
  // chip payload via `parseConsumerChips` (services/dispatchConsumer.ts, which
  // accepts both spellings) and dispatch clicks through the ONE
  // `dispatchConsumer(bindingId, args)` helper.
  //
  // ADR-015: chip labels + binding ids are maker-authored configuration
  // content (Tier 1 safe) — no user content on this event.

  /**
   * Chip transitions from the just-completed Binding. Present when
   * `contextEventType === 'consumer_chips'`. Entries follow the Binding
   * column's authored JSON shape (`target_binding_id`, `chip_label`,
   * optional `prefill_slots`, optional `requires_attachments`).
   */
  contextChips?: ReadonlyArray<{
    target_binding_id?: string;
    chip_label?: string;
    prefill_slots?: Record<string, unknown>;
    requires_attachments?: boolean;
  }>;

  // ── action_outcome fields (spaarke-ai-architecture-redesign-r2 task 044 / 044c) ──
  //
  // Mirrors `Sprk.Bff.Api.Api.Ai.ChatSseActionOutcomeData` (camelCase wire shape),
  // emitted by SideEffectGateAIFunction.cs (~line 490) on the AUTO-EXECUTE
  // (no-dialog) gate leg. `actionName` is reused from the action_confirmation
  // fields above. The client maps these fields to an `IOutcomeCard` via
  // `actionOutcomeDataToCard` (OutcomeCard.tsx) and renders it through the SAME
  // `outcome_card` path the gate-RESUME leg uses (SprkChat.tsx ~761) — never a
  // second card/render path.

  /** User-facing outcome sentence (rendered verbatim). Only in 'action_outcome' events. */
  userSummary?: string;
  /** Server-composed record/deep link (Undo target or email review-and-send record); null when none. Only in 'action_outcome' events. */
  linkUrl?: string | null;
  /** Human-readable link label; null when no link. Only in 'action_outcome' events. */
  linkLabel?: string | null;
  /** Declared affordance chip labels (e.g. "Undo"). Only in 'action_outcome' events. */
  nextSteps?: string[];
  /** The stored `loop@t{n}` ledger key this card renders (ADR-040). Only in 'action_outcome' events. */
  ledgerOutputKey?: string;
}

// ─────────────────────────────────────────────────────────────────────────────
// Playbook Options Types (chat-routing-redesign-r1 task 117a/117b — FR-49 / 50 / 51)
// ─────────────────────────────────────────────────────────────────────────────

/**
 * A single playbook candidate surfaced in a `playbook_options` SSE event.
 * Mirrors the BFF `PlaybookOptionCandidate` record in
 * the retired BFF options SSE event type (deleted in task 035 / FR-P2-06).
 *
 * ADR-015: All fields are tier-1 safe — admin-facing display name + opaque IDs +
 * controlled-vocabulary reason. No user message content, no file content.
 */
export interface IPlaybookOptionCandidate {
  /** Opaque immutable Dataverse PK (`sprk_aiplaybook` GUID, string form). */
  playbookId: string;
  /**
   * Portable cross-environment short code. May be empty string when the upstream
   * selector did not supply a code (the orchestrator may enrich before emit).
   */
  playbookCode: string;
  /** Admin-facing playbook name (`sprk_name`). Tier-1 safe — configuration content. */
  displayName: string;
  /** Aggregated similarity score in the unit interval [0, 1]. */
  confidence: number;
  /**
   * Controlled-vocabulary reason tag (e.g. `top-confidence`, `llm-rerank-from-5`,
   * `timeout-graceful-degrade`). NEVER free-form NL.
   */
  reason: string;
}

/**
 * Payload for the legacy `playbook_options` SSE event. The BFF stopped emitting
 * this event at the FR-P2-05/06 hard cutover (ai-architecture-redesign-r1 tasks
 * 034/035); the client handler surface is P3 FR-P3-06 consolidation scope.
 */
export interface IPlaybookOptionsPayload {
  /**
   * Ordered top-N candidates (highest confidence first). May be empty when no
   * playbook crossed the secondary confidence threshold (graceful no-match path).
   */
  candidates: IPlaybookOptionCandidate[];
  /**
   * Always `true` per FR-51 — the chat ALWAYS renders an Open Library CTA
   * alongside the candidates (or alone in the no-match case).
   */
  libraryModalCta: boolean;
  /**
   * Deterministic session attachment identifiers. Opaque IDs only — NO filenames,
   * MIME types, sizes, or content (ADR-015 tier-1).
   */
  sessionAttachmentIds: string[];
  /** Whether the upstream (retired) rerank service was invoked to refine the list. */
  rerankInvoked: boolean;
  /**
   * Controlled-vocabulary tag explaining the rerank outcome. `null`/absent when
   * `rerankInvoked` is `false`.
   */
  rerankReason?: string | null;
}

/**
 * One missing input field on an `elicitation_modal` SSE event (FR-P2-03,
 * spaarke-ai-architecture-redesign-r1 task 032). Name/prompt/type come from the
 * Binding's DECLARED input schema (`sprk_inputschema`) — the wizard must render
 * these fields verbatim, never invent its own (ADR-039 grounded outputs).
 *
 * @see `Sprk.Bff.Api.Api.Ai.ChatSseElicitationFieldData`
 */
export interface IElicitationModalField {
  /** Declared schema field name. */
  name: string;
  /** Maker-authored elicitation prompt (`elicitation_prompt` ?? `description`); null when undeclared. */
  prompt?: string | null;
  /** Declared JSON-schema type token, when present. */
  type?: string | null;
}

/**
 * Payload for the `elicitation_modal` SSE event (FR-P2-03): a capability
 * invocation is suspended awaiting missing required inputs, and its Binding
 * declares `capture_mode: modal` — the wizard surface collects the fields
 * instead of conversational Q&A.
 *
 * Host contract: render a form/wizard for `missingFields` (pre-filling
 * `providedArgs`), then complete by invoking the ONE client dispatch helper —
 * `dispatchConsumer(bindingId, { slots: completedArgs })` — which executes the
 * Binding and resolves the pending elicitation gate server-side (the P3 matter
 * pre-fill wizard builds on this contract).
 *
 * @see `Sprk.Bff.Api.Api.Ai.ChatSseElicitationModalData`
 */
export interface IElicitationModalPayload {
  /** Pending elicitation gate id (session-ledger correlation key). */
  gateId: string;
  /** Target Binding row GUID — the ONLY routing datum (ADR-039). */
  bindingId: string;
  /** Stable consumer-type code (presentation fallback title). */
  consumerType: string;
  /** The Binding's maker-authored tool description, when present. */
  title?: string | null;
  /** Declared required fields still missing. */
  missingFields: IElicitationModalField[];
  /** Arguments already supplied (wizard pre-fill); null/absent when none. */
  providedArgs?: Record<string, unknown> | null;
}

/**
 * Payload for the `surface_launch` SSE event (spaarkeai-assistant-enhancements-r1
 * P0(b), 2026-07-17): a capability the agent turn selected resolved to a Binding
 * whose disposition is `surface_launch` — a client-owned pass-through. The server
 * drafted + grounded a payload and ledger-wrote it (ADR-040); the CLIENT opens the
 * pre-seeded surface.
 *
 * Host contract: call the ONE shared `launchSurface({ consumerType, draftValues,
 * resolvedLookups, bffBaseUrl })` (surface-handoff task 012) — the SAME registry
 * lookup the chip/Click path uses (`useConsumerChips`), ZERO intent detection
 * (ADR-039: `consumerType` IS the server's routing decision). Lift `resolvedLookups`
 * out of `payload` so the enriched closed-set ids pre-select dropdowns and never
 * land in a free-text field.
 *
 * @see `Sprk.Bff.Api.Api.Ai.ChatSseSurfaceLaunchData`
 */
export interface ISurfaceLaunchPayload {
  /** The dispatched Binding row GUID (audit/trace; routing is on `consumerType`). */
  bindingId: string;
  /** Stable consumer-type code — the registry key the host maps to a launch surface. */
  consumerType: string;
  /** Enriched draft payload (draft slot values + `resolvedLookups` + `fileIds`) to pre-seed the surface; null/absent when none. */
  payload?: Record<string, unknown> | null;
}

/**
 * A single step as received in the 'plan_preview' SSE event data.
 * Maps to ChatSsePlanStep on the backend.
 */
export interface IPlanPreviewStep {
  /** Step identifier (e.g., "step-1"). */
  id: string;
  /** Human-readable description shown in PlanPreviewCard. */
  description: string;
  /** Initial status: always "pending" at plan_preview time. */
  status: 'pending' | 'running' | 'completed' | 'failed';
}

/**
 * A single citation item as received in a "citations" SSE event.
 * Maps to ChatSseCitationItem on the backend.
 */
export interface ICitationSseItem {
  /** 1-based citation number matching [N] markers in the response text. */
  id: number;
  /** Display name of the source document or knowledge article. */
  sourceName: string;
  /** Page number in the source document (null when not available). */
  page?: number | null;
  /** Short excerpt from the matched content. */
  excerpt: string;
  /** Chunk ID from the search index for traceability. Optional for web citations. */
  chunkId?: string;
  /**
   * Citation source type.
   * - 'document' (default) — internal SPE document/knowledge article
   * - 'web' — external web search result
   * When absent, defaults to 'document' for backward compatibility.
   */
  sourceType?: CitationSourceType;
  /** Full URL of the web search result. Present when sourceType is 'web'. */
  url?: string;
  /** Short text snippet from the web search result. Present when sourceType is 'web'. */
  snippet?: string;
}

// ─────────────────────────────────────────────────────────────────────────────
// Context Selector Types
// ─────────────────────────────────────────────────────────────────────────────

/** A selectable document option for the context selector. */
export interface IDocumentOption {
  /** Document ID */
  id: string;
  /** Display name */
  name: string;
}

/** A selectable playbook option for the context selector. */
export interface IPlaybookOption {
  /** Playbook ID (GUID) */
  id: string;
  /** Display name */
  name: string;
  /** Optional description */
  description?: string;
  /** Whether this playbook is public/shared */
  isPublic?: boolean;
}

/**
 * Host context describing WHERE SprkChat is embedded.
 * Enables entity-scoped search and playbook discovery without
 * coupling SprkChat to any specific host workspace.
 */
export interface IHostContext {
  /** Business entity type (e.g., "matter", "project", "invoice", "account", "contact") */
  entityType: string;
  /** GUID of the parent entity record */
  entityId: string;
  /** Display name of the parent entity (for logging/UI) */
  entityName?: string;
  /** Workspace hosting SprkChat (e.g., "LegalWorkspace", "AnalysisWorkspace") */
  workspaceType?: string;
  /** Page type where SprkChat is embedded (e.g., "form", "list", "dashboard", "workspace", "unknown") */
  pageType?: string;
}

/** A predefined prompt suggestion shown before the first message. */
export interface IPredefinedPrompt {
  /** Unique key */
  key: string;
  /** Display label */
  label: string;
  /** Full prompt text sent when clicked */
  prompt: string;
}

// ─────────────────────────────────────────────────────────────────────────────
// Auth Function Types (Auth v2 — function-based contract; no token snapshots)
// ─────────────────────────────────────────────────────────────────────────────

/**
 * Authenticated fetch function — caller-supplied (every host passes `@spaarke/auth`'s
 * `authenticatedFetch`) so this library does not take a runtime dependency on @spaarke/auth.
 * The function MUST attach a fresh Bearer token (and X-Tenant-Id when applicable)
 * to every call and re-acquire on 401. See `@spaarke/auth/authenticatedFetch`.
 *
 * Typed as the THROWING fetch (`utils/fetchTypes`' structural copy of `@spaarke/auth`'s type): it resolves
 * only with a 2xx and THROWS `ApiError` / `AuthError` for every failure, so these hooks handle failures
 * in their `catch` and never branch on a returned status. Every SprkChat host injects `@spaarke/auth`'s
 * `authenticatedFetch`.
 *
 * Auth v2 (D-AUTH-1, D-AUTH-7): tokens are NEVER snapshotted as strings in component
 * state; callers always go through this function.
 */
export type AuthenticatedFetchFn = ThrowingFetchFn;

/**
 * Token getter for code paths that cannot use `authenticatedFetch` (e.g., SSE streams
 * opened via `fetch()` + `ReadableStream`, or XHR uploads that need progress events).
 * MUST be called immediately before opening each stream — never snapshotted into
 * component state. Callers of `useSseStream.startStream` pass this through so the
 * hook can re-fetch a fresh token on every stream open.
 */
export type AccessTokenGetter = () => Promise<string>;

// ─────────────────────────────────────────────────────────────────────────────
// Component Props
// ─────────────────────────────────────────────────────────────────────────────

/** Props for the main SprkChat component. */
export interface ISprkChatProps {
  /** Existing session ID to resume (omit to create new session) */
  sessionId?: string;
  /** Document ID for the chat context */
  documentId?: string;
  /**
   * Analysis record ID (sprk_analysisoutput GUID without braces).
   * When provided, SprkChat fetches analysis-scoped context mapping from
   * GET /api/ai/chat/context-mappings/analysis/{analysisId} and populates
   * QuickActionChips with the returned inline actions.
   * Omit for non-analysis contexts (generic chat mode).
   */
  analysisId?: string;
  /**
   * Playbook ID (GUID string) governing the agent's behavior.
   * When undefined/omitted, the session is created without a playbook
   * (generic conversational mode) and the playbook selector is hidden.
   * This is a valid configuration — not an error state.
   */
  playbookId?: string;
  /** Base URL for the BFF API (e.g., "https://spe-api-dev-67e2xz.azurewebsites.net") */
  apiBaseUrl: string;
  /**
   * Authenticated fetch function — typically `authenticatedFetch` from `@spaarke/auth`
   * (or the `authenticatedFetch` value returned by `useAuth()`). MUST attach a fresh
   * Bearer token on every call and re-acquire on 401. SprkChat passes this to its
   * internal hooks (useChatSession, useChatPlaybooks, useChatContextMapping,
   * useDynamicSlashCommands) so every JSON API call goes through it.
   *
   * Auth v2 (D-AUTH-1, D-AUTH-7): replaces the old `accessToken: string` prop, which
   * was a token snapshot trap — any token captured at mount time would expire mid-session.
   */
  authenticatedFetch: AuthenticatedFetchFn;
  /**
   * Fresh-token getter for SSE / XHR code paths (`useSseStream`, `SprkChatUploadZone`,
   * editor-refine streams, plan-approve streams, document-persist calls). These cannot
   * use `authenticatedFetch` directly because they need the raw `fetch()`+`ReadableStream`
   * or `XMLHttpRequest` plumbing. Callers MUST re-invoke `getAccessToken()` immediately
   * before opening each stream — the token MUST NOT be cached in component state.
   *
   * Typically wired to the `getAccessToken` value returned by `useAuth()`.
   */
  getAccessToken: AccessTokenGetter;
  /** Callback fired when a new session is created */
  onSessionCreated?: (session: IChatSession) => void;
  /**
   * Callback fired when the host-provided `sessionId` (via `initialSessionId`)
   * is no longer valid on the server (Redis TTL expired, session cleaned up).
   *
   * The host SHOULD clear its persisted session state (e.g., localStorage /
   * sessionStorage) when this fires. SprkChat will automatically create a
   * fresh session and call `onSessionCreated` with the new session id
   * immediately after, so downstream widgets (uploads, playbook picker, etc.)
   * pick up the new id via the normal `onSessionCreated` flow.
   *
   * R7 Wave 12.3 Phase 12.3a UAT fix (2026-07-03) — prevents mismatched
   * session IDs between chat and parallel widgets (uploads etc.) when a
   * previously-persisted session has been cleaned up server-side.
   */
  onSessionStale?: (staleSessionId: string) => void;
  /**
   * Callback fired when the user switches playbooks via the context selector
   * or playbook chips. Allows the host to update its own state and persist
   * the choice (e.g., to sessionStorage).
   */
  onPlaybookChange?: (playbookId: string) => void;
  /** Optional CSS class name applied to the root element */
  className?: string;
  /**
   * Host-provided content rendered directly ABOVE the input zone (below the
   * message transcript). Layout slot only — SprkChat applies no styling and
   * attaches no behavior; the host owns the slot's content and interactions.
   *
   * Added for the Click-path next-step chip strip (ai-architecture-redesign-r1
   * G-P1 UAT round-2, 2026-07-06): suggested-next-step affordances belong at
   * the conversation's leading edge (above the composer), not above the
   * transcript. Renders nothing when omitted/null.
   */
  aboveInputSlot?: React.ReactNode;
  /**
   * Host-provided content rendered at the END of the message transcript, INSIDE
   * the scrollable message list — directly beneath the last assistant message.
   * Pure layout seam like `aboveInputSlot`: SprkChat applies no styling and
   * attaches no behavior; the host owns the slot's content and interactions.
   *
   * Added for the Click-path next-step consumer chips (ai-architecture-redesign-r1
   * G-P2 UAT round-1 finding 1, 2026-07-06): the operator ruled the chips belong
   * inline in the conversation flow (beneath the "Classified…" entry), not in the
   * strip above the composer. Renders nothing when omitted/null.
   *
   * Auto-scroll: SprkChat re-anchors the transcript to the bottom when this node's
   * identity changes, so freshly arrived chips land visible. Hosts SHOULD memoize
   * the node (React.useMemo keyed on the slot's actual data) so unrelated host
   * re-renders don't force a scroll-to-bottom.
   */
  transcriptFooterSlot?: React.ReactNode;
  /**
   * Whether assistant messages offer the "Insert" (insert-into-editor) affordance.
   * The affordance dispatches an IDocumentInsertEvent on the `sprk-document-insert`
   * BroadcastChannel — meaningful ONLY in hosts with an insert target listening
   * (AnalysisWorkspace's Lexical editor via useDocumentInsert). Defaults to FALSE:
   * hosts without an insert target (e.g. the SpaarkeAi conversation pane) must not
   * show a button that does nothing (G-P2 UAT round-1 finding 2, 2026-07-06).
   */
  enableInsertToEditor?: boolean;
  /**
   * DEF-08 Part B: called when the user clicks "Open in Compose" on a completed assistant message.
   * Opt-in per host (SpaarkeAi's ConversationPane provides it): the host opens a (reused) Compose
   * editor tab seeded with the message's text as an editable draft. Omitted → no button rendered.
   * @param content - the assistant message text to seed the Compose draft with.
   */
  onOpenInCompose?: (content: string) => void;
  /**
   * spaarkeai-compose-r2 R4 — "Insert into document". When the host provides this, a completed
   * Assistant message renders an "Insert into document" button that inserts the message's text into
   * the open Compose editor as a tracked change at the user's current selection/cursor (a live
   * selection → strike+replace; else insert at cursor). Opt-in per host (SpaarkeAi's ConversationPane
   * passes it ONLY when a Compose editor is registered on the cross-pane bridge); omitting it renders
   * no button. Distinct from the legacy `onInsert` (BroadcastChannel → Lexical editor) path.
   * @param content - the Assistant message text to insert into the Compose document.
   */
  onInsertToCompose?: (content: string) => void;
  /**
   * spaarkeai-compose-r2 FIX #7a — "Open preview" on a persistent "Saved to the DMS" message. When
   * the host provides this, an Assistant message carrying `metadata.savedPreview` renders an "Open
   * preview" button that opens the File Preview modal for the saved document. Opt-in per host
   * (SpaarkeAi's ConversationPane); omitting it renders no button.
   * @param documentId - the persisted `sprk_documentid` to preview.
   * @param fileName - optional display name for the modal title.
   */
  onOpenSavedPreview?: (documentId: string, fileName?: string) => void;
  /**
   * spaarkeai-compose-r2 DEF-12 — per-message Compose-edit controls. When the host provides these,
   * an Assistant message carrying `metadata.composeEdit` renders Accept / Reject / Try-another
   * controls (the Assistant becomes the AI↔user interaction surface; the cramped in-editor bar is
   * removed). Each callback receives the message's `ledgerRef` + `bindingId` so the host routes it
   * to the EXISTING handlers: Accept → `usePendingRedline.accept` (via the compose bridge), Reject →
   * `useEditSupersession.undo` (ledger retraction), Try-another → `useEditSupersession.tryAnother`.
   * The controls render ONLY on the message whose `ledgerRef` equals {@link activeComposeEditLedgerRef}
   * (the live pending edit); once accepted/rejected the host clears it and the controls disappear.
   */
  onComposeEditAccept?: (ledgerRef: string, bindingId: string) => void;
  onComposeEditReject?: (ledgerRef: string, bindingId: string) => void;
  onComposeEditTryAnother?: (ledgerRef: string, bindingId: string) => void;
  /**
   * spaarkeai-compose-r2 FIX #3 — "Keep redline". Dismisses the Assistant action prompt but LEAVES the
   * pending redline marks in place so the user keeps editing (the host clears only the tracked edit;
   * it does NOT accept, undo, or reject). Optional; omitting it renders that control disabled.
   */
  onComposeEditKeep?: (ledgerRef: string, bindingId: string) => void;
  /**
   * spaarkeai-compose-r2 DEF-12 — the `ledgerRef` of the currently-live pending Compose edit (or
   * null when none). Only the confirmation message whose `metadata.composeEdit.ledgerRef` matches
   * this value shows its Accept/Reject/Try-another controls; stale confirmations (superseded edits)
   * render inert. Driven by the host's `useEditSupersession.lastEdit`.
   */
  activeComposeEditLedgerRef?: string | null;
  /** Available documents for context switching */
  documents?: IDocumentOption[];
  /** Available playbooks for context switching */
  playbooks?: IPlaybookOption[];
  /**
   * Opt in to playbook DISCOVERY: fetch `GET /api/ai/chat/playbooks` and merge the caller's
   * playbooks into the "Playbook:" selector + the empty-transcript playbook chips.
   * Default **false** — the SpaarkeAi Assistant selects capabilities from the ADR-039 closed
   * catalog, not by user playbook pick, and the endpoint returns every playbook the user owns
   * (uncurated). Explicitly passed `playbooks` still render regardless of this flag.
   */
  enablePlaybookDiscovery?: boolean;
  /** Predefined prompt suggestions shown before conversation starts */
  predefinedPrompts?: IPredefinedPrompt[];
  /** Content element ref for highlight-refine feature (detects text selection) */
  contentRef?: React.RefObject<HTMLElement | null>;
  /** Maximum character count for input (default 2000) */
  maxCharCount?: number;
  /** Host context describing where SprkChat is embedded (entity type, entity ID, workspace) */
  hostContext?: IHostContext;
  /**
   * SprkChatBridge instance for cross-pane communication.
   * When provided, SprkChat subscribes to `selection_changed` events
   * from the Analysis Workspace editor and displays selection context
   * in the highlight-refine toolbar.
   *
   * Pass null or omit when no bridge is available (standalone mode).
   */
  bridge?: import('../../services/SprkChatBridge').SprkChatBridge | null;

  /**
   * Direct callback for document stream SSE events (Task 007).
   *
   * When provided, SprkChat forwards document_stream_start/token/end events
   * through this callback instead of (or in addition to) the BroadcastChannel
   * bridge. This enables zero-serialization streaming in the unified
   * AnalysisWorkspace where SprkChat and the editor share the same React tree.
   *
   * When both `bridge` and `onDocumentStreamEvent` are provided, events are
   * forwarded to BOTH (bridge for legacy compatibility, callback for direct path).
   * When only `onDocumentStreamEvent` is provided (bridge is null), events go
   * exclusively through the callback.
   *
   * SECURITY (ADR-015): Only content tokens and structural metadata are included.
   */
  onDocumentStreamEvent?: ((event: IDocumentStreamSseEvent) => void) | null;

  /**
   * Pre-loaded chat messages to display before the session starts.
   * Typically sourced from the sprk_chathistory field on the analysis record
   * so that prior conversation context is visible when the workspace reopens.
   */
  initialMessages?: IChatMessage[];

  /**
   * Callback fired for AI pane-routing SSE events (output_pane / source_pane / source_highlight).
   *
   * When provided, SprkChat forwards pane-routing events from the BFF stream to this callback.
   * OutputPanel and SourcePanel subscribe (via the host AI session context) to receive events and render
   * the correct widget type with the event's payload.
   *
   * Uses the same synchronous callback ref pattern as onDocumentStreamEvent — events are
   * delivered synchronously from the fetch loop without React state batching.
   */
  onPaneEvent?: ((event: IAiPaneEvent) => void) | null;

  /**
   * Callback fired for `playbook_options` SSE events
   * (chat-routing-redesign-r1 task 117a/117b — FR-49 / 50 / 51).
   *
   * When provided, SprkChat forwards the BFF-emitted top-N candidate playbook list
   * + Open Library CTA flag verbatim. The host (typically ConversationPane) renders
   * the candidates as inline link buttons within the chat thread and wires click
   * handlers to dispatch playbook execution.
   *
   * Uses the synchronous callback-ref pattern (same as onPaneEvent) — delivered
   * from the fetch loop without React state batching.
   *
   * ADR-015 (binding): the callback MUST NOT be logged verbatim by the host. The
   * payload is tier-1 safe by construction but accumulating it in telemetry
   * defeats the point.
   */
  onPlaybookOptions?: ((payload: IPlaybookOptionsPayload) => void) | null;

  /**
   * Callback fired for `elicitation_modal` SSE events (FR-P2-03,
   * spaarke-ai-architecture-redesign-r1 task 032 — capture_mode: modal escape).
   *
   * The host opens its wizard/form surface for the payload's `missingFields`
   * (pre-filling `providedArgs`) and completes by invoking
   * `dispatchConsumer(payload.bindingId, { slots })` — the server resolves the
   * pending elicitation gate at the dispatch seam. When omitted, the event is
   * logged and dropped (the assistant's chat notice still tells the user a form
   * was intended; conversational elicitation resumes on their next reply).
   *
   * Synchronous callback-ref pattern (same as onPlaybookOptions).
   */
  onElicitationModal?: ((payload: IElicitationModalPayload) => void) | null;

  /**
   * Callback fired for `surface_launch` SSE events
   * (spaarkeai-assistant-enhancements-r1 P0(b) — the TEXT/agent-path create-flow
   * fix). Emitted when a capability the agent turn selected routes to a
   * `surface_launch`-disposition Binding. The host opens the pre-seeded create
   * surface via the shared `launchSurface({ consumerType, draftValues,
   * resolvedLookups, bffBaseUrl })` — the SAME registry the chip/Click path uses.
   * When omitted, the event is logged and dropped (the assistant's chat notice
   * still tells the user the surface was intended).
   *
   * Synchronous callback-ref pattern (same as onElicitationModal).
   */
  onSurfaceLaunch?: ((payload: ISurfaceLaunchPayload) => void) | null;

  /**
   * Callback fired when the user clicks a candidate playbook link button rendered
   * by `SprkChatMessageRenderer` for `responseType === 'playbook_options'`
   * (chat-routing-redesign-r1 task 117b — FR-50).
   *
   * SprkChat threads this through to `SprkChatMessage` when rendering a structured
   * playbook_options message. Implementations typically queue a chat turn naming the
   * chosen playbook (the host's `pendingOutboundMessage` seam), which SprkChat sends
   * to `/api/ai/chat/sessions/{sessionId}/messages` like any other turn. The old
   * playbook-dispatch click route was deleted (FR-P2-06).
   *
   * When the prop is omitted the candidate buttons render disabled.
   */
  onSelectPlaybook?: (playbookId: string, sessionAttachmentIds: string[]) => void;

  /**
   * Callback fired when the user clicks the "Open Library" link rendered alongside
   * a `playbook_options` message (chat-routing-redesign-r1 task 117b — FR-51).
   *
   * Receives the session attachment IDs so the host can pre-filter the Library
   * modal by attachment classification when available. When the prop is omitted
   * the link renders disabled.
   */
  onOpenLibraryModal?: (sessionAttachmentIds: string[]) => void;

  /**
   * Callback fired when the user clicks a next-step chip rendered by `OutcomeCard`
   * for `responseType === 'outcome_card'` (spaarke-ai-architecture-redesign-r2 task 062 —
   * FR-A1-06 / FR-B-13 workspace-intelligence precursor).
   *
   * The chip's `targetBindingId` (present when `actionKind === 'invoke_capability'`,
   * sourced ONLY from the Binding's DECLARED `sprk_chiptransitions` — never model-invented)
   * is the routing datum the ONE Click-path helper needs:
   * `dispatchConsumer(chip.targetBindingId, args)` from `services/dispatchConsumer.ts`.
   * SprkChat threads this straight through to `SprkChatMessage`/`SprkChatMessageRenderer`;
   * it never calls dispatchConsumer itself (ADR-012 context-agnostic).
   *
   * When the prop is omitted the chips render disabled.
   */
  onNextStep?: (chip: INextStepChip) => void;

  /**
   * Callback fired when the user clicks a CAPABILITY follow-up suggestion chip
   * (spaarkeai-assistant-enhancements-r4 task 021b — grounded, capability-backed
   * suggestions; design delta §5/§9a).
   *
   * Receives the suggestion's `targetBindingId` — a real `sprk_playbookconsumer`
   * Binding id the model selected from the closed candidate menu (ADR-039). The
   * host dispatches it through the SAME shared Click path every other consumer
   * chip uses — `dispatchConsumer(targetBindingId, args)` / `chips.dispatchBinding`
   * in SpaarkeAi's ConversationPane — exactly as `onNextStep` routes an
   * `invoke_capability` OutcomeCard chip. SprkChat NEVER calls dispatchConsumer
   * itself (ADR-012 context-agnostic; the shared lib must not import the host's
   * dispatch surface).
   *
   * Only `capability`-kind suggestions use this seam. `question`-kind chips
   * re-enter the loop via the internal send path; `action`-kind chips route to
   * the deterministic upload/search/select shortcuts internally. When this prop
   * is omitted, capability chips are inert on click (no dead-end — they simply
   * do nothing rather than mis-dispatching).
   */
  onSuggestionCapabilitySelect?: (targetBindingId: string) => void;

  /**
   * Callback fired when a chat attachment finishes client-side extraction and
   * transitions to "ready" status (R4 task 042 / W-4).
   *
   * Fires ONCE per file that reaches `ready` state — files in `extracting` or
   * `error` state do NOT fire. Hosts (e.g. ConversationPane in SpaarkeAi) use
   * this to dispatch `widget_load` on the workspace PaneEventBus channel so
   * the file mounts as a workspace tab while the user composes their message.
   *
   * The callback receives ONE `ChatAttachment` per invocation (per ready file).
   * If multiple files are added together, the callback is called multiple
   * times — once per file as each finishes extraction.
   *
   * Out of scope by design (per Risk R-7): batched delivery, cancellation,
   * progress reporting. Hosts that need batching can debounce in their own
   * handler.
   *
   * The host MUST treat this callback as a SIDE-EFFECT signal — SprkChat
   * still owns the attachment chip lifecycle and the outbound message body
   * carries the attachments regardless of whether the host responds. The
   * callback fires AFTER text extraction completes so `textContent` is
   * always populated on the delivered attachment.
   *
   * Auth invariant (ADR-028): no auth context flows through this callback.
   * The host calls back into its own auth surface if it needs to make BFF
   * requests downstream.
   */
  onAttachmentReady?: (attachment: ChatAttachment) => void;

  /**
   * Callback fired whenever the chat-attachment chip list changes (add, remove,
   * status transition) — R5 task 020 / D2-11.
   *
   * Fires with the current chip array (NOT a delta). Hosts use this to render a
   * persistent "N files attached" indicator, derive an `uploadedFileCount` for
   * tri-mode `/summarize` routing (R5 FR-03), or sync their own session-side
   * mirror of the chip lifecycle.
   *
   * Independent of `onAttachmentReady`:
   *   - `onAttachmentReady` fires ONCE per file that reaches `status === 'ready'`.
   *   - `onAttachmentsChanged` fires on EVERY chip list mutation (including
   *      `extracting`-state inserts and `removeFile` splices).
   *
   * The chip array is a new reference on every change so React equality guards
   * fire correctly when host state subscribes via `useEffect([chips])`.
   *
   * The host MUST treat this as a SIDE-EFFECT signal — SprkChat still owns the
   * chip lifecycle. The callback fires inside a React effect so it runs after
   * the chip render has committed.
   *
   * ADR-012 invariant: the callback receives the generic `AttachmentChip` shape
   * (chip id, filename, mimeType, status, etc.) — NO host-specific types cross
   * the shared-library boundary.
   */
  onAttachmentsChanged?: (chips: AttachmentChip[]) => void;

  /**
   * When true, the composer input + send are DISABLED because the host is running
   * an orchestration the user's next message would race
   * (spaarkeai-assistant-enhancements-r1 UAT: a file's upload → classify → summarize
   * runs on the Event path AFTER the chip is `ready`, and a message typed during it
   * was dropped). OR'd with SprkChat's own busy signals (message streaming, typing,
   * a file still `extracting`), so the input locks for the WHOLE orchestration and
   * re-enables when the host clears this. Omitted/false → only SprkChat's internal
   * busy signals gate the input (prior behavior).
   */
  inputBusy?: boolean;

  /**
   * CHAT-6 (UAT 2026-07-19): when true, hide the toolbar-strip slash-command
   * ("Prompt") button. Some hosts (SpaarkeAi Assistant) treat slash commands as an
   * advanced affordance not worth surfacing by default. The slash menu is still
   * reachable by typing `/`. Omitted/false → the button renders (prior behavior).
   */
  hidePromptMenu?: boolean;

  /**
   * CHAT-4 (UAT 2026-07-19): when true, suppress SprkChat's built-in
   * "No messages yet" empty state. Hosts that render their own get-started
   * surface (SpaarkeAi WelcomeStartCards) set this so the two don't both show.
   * Omitted/false → the built-in empty state renders (prior behavior).
   */
  hideEmptyState?: boolean;

  /**
   * CHAT-5 (UAT 2026-07-19): placeholder text for the composer input. Omitted →
   * the default 'Type a message...'.
   */
  inputPlaceholder?: string;

  /**
   * CHAT-5 (UAT 2026-07-19): minimum visible rows for the composer textarea (a
   * taller default composer). Omitted → the Fluent Textarea default height.
   */
  inputMinRows?: number;

  /**
   * Callback fired when the user clicks the dismiss button on an attachment
   * chip — R5 task 020 / D2-11.
   *
   * Fires BEFORE `useChatFileAttachment.removeFile(index)` is invoked, so the
   * host can capture the chip metadata (id, filename, etc.) before it's spliced
   * from local state. SprkChat still calls `removeFile(index)` immediately
   * after this callback returns — the host MUST NOT splice the chip itself.
   *
   * Hosts (e.g. ConversationPane) use this to cascade the removal to the BFF
   * session manifest (task 004's `ChatSession.UploadedFiles[]`) and the AI
   * Search session-files index (task 007's cleanup path). The host owns its
   * own auth boundary for those BFF calls.
   *
   * The callback is fire-and-forget: SprkChat does NOT await any returned
   * Promise. Host failures (e.g. transient HTTP errors during cleanup) do NOT
   * block the local chip removal — orphaned manifest/index entries are
   * bounded by the session-end cleanup HostedService (R5 task 007).
   */
  onAttachmentRemoved?: (chip: AttachmentChip, index: number) => void;

  /**
   * One-shot local message to inject into the chat thread — R5 task 020 / D2-11.
   *
   * When this prop transitions from `null` (or absent) to a non-null message,
   * SprkChat appends the message to its in-memory thread via the same
   * `useChatSession.addMessage` path used for streamed turns. The host is
   * responsible for clearing the prop back to `null` after dispatch (typically
   * via the `onLocalMessageInjected` callback below) so the same message is
   * not injected twice across renders.
   *
   * Use cases (R5 chat-pane orchestration UX):
   *   - Inline file-confirmation: "I have your 3 files: a.pdf, b.docx, c.md"
   *   - Multi-file combined-summary deterministic interjection:
   *     "I'll combine all 3 files into a single summary."
   *
   * Per R5 spec FR-03 + ADR-012: these messages are CLIENT-RENDERED only —
   * NOT persisted server-side as model-generated turns. The host emits them
   * deterministically; the BFF chat history does NOT contain them.
   *
   * ADR-022 invariant: the message follows the standard `IChatMessage` shape
   * with `role: 'Assistant'` (so it renders in the assistant message slot
   * with the existing styles); use `metadata.responseType === 'markdown'` for
   * plain-text confirmations. No new chat-message role is introduced.
   *
   * @example
   * const [pendingInjection, setPendingInjection] = useState<IChatMessage | null>(null);
   * // ... in a useEffect on chip-ready transitions:
   * setPendingInjection({
   *   role: 'Assistant',
   *   content: "I have your 3 files: a.pdf, b.docx, c.md",
   *   timestamp: new Date().toISOString(),
   * });
   * // Pass to SprkChat:
   * <SprkChat injectLocalMessage={pendingInjection} onLocalMessageInjected={() => setPendingInjection(null)} />
   */
  injectLocalMessage?: IChatMessage | null;

  /**
   * Callback fired after a `injectLocalMessage` is dispatched to the chat
   * thread — R5 task 020 / D2-11.
   *
   * The host uses this to clear the `injectLocalMessage` prop back to `null`
   * so subsequent renders do not re-inject the same message. Pairs with
   * `injectLocalMessage` above.
   */
  onLocalMessageInjected?: () => void;

  /**
   * One-shot host→send request — spaarkeai-assistant-enhancements-r2 task
   * 042c-fr-c4 (FR-C4). Mirrors the `injectLocalMessage`/`onLocalMessageInjected`
   * opt-in pattern above, but for an OUTBOUND message instead of a local
   * interjection.
   *
   * When this prop transitions from `null` (or absent) to a non-null string
   * AND SprkChat is not already streaming/sending, SprkChat invokes its OWN
   * `handleSend(pendingOutboundMessage)` exactly once — the SAME send path a
   * user's composer click takes, so `onBeforeSendMessage` and
   * `onDecorateOutboundBody` still run and the turn is a real
   * `SendMessage` turn. The host then clears the slot via
   * `onOutboundConsumed` (below). This is a host-driven programmatic send: it
   * lets a deterministic host affordance (e.g. a "Summarize this email" chip)
   * produce a real chat turn without the host re-implementing SprkChat's
   * streaming transcript.
   *
   * One-shot semantics (identical to `injectLocalMessage`): SprkChat records
   * the last value it consumed and skips re-render re-fires; it also resets
   * that record when the slot returns to `null`, so re-arming with the SAME
   * string (after a `null`) sends again. If the component is streaming or has
   * no active session when the slot arms, SprkChat waits and sends when the
   * stream clears (the slot is NOT consumed until the send actually happens,
   * so a busy component never drops the request).
   *
   * Undefined/null ⇒ ZERO behavior change — existing consumers that never
   * pass this prop are byte-identical.
   *
   * @example
   * const [pendingSend, setPendingSend] = useState<string | null>(null);
   * // deterministic affordance click:
   * setPendingSend("Summarize this email");
   * // Pass to SprkChat:
   * <SprkChat pendingOutboundMessage={pendingSend} onOutboundConsumed={() => setPendingSend(null)} />
   */
  pendingOutboundMessage?: string | null;

  /**
   * Ack fired after SprkChat consumes a `pendingOutboundMessage` (i.e. after it
   * has actually invoked `handleSend` for that armed value) —
   * spaarkeai-assistant-enhancements-r2 task 042c-fr-c4 (FR-C4).
   *
   * The host uses this to clear the `pendingOutboundMessage` prop back to
   * `null` so subsequent renders do not re-send the same message. Pairs with
   * `pendingOutboundMessage` above.
   */
  onOutboundConsumed?: () => void;

  /**
   * FR-05 (spaarkeai-compose-r7 task 061, UC-6) — one-shot host→focus seam. When the host bumps this
   * number to a NEW value, SprkChat focuses its chat input once (via the SprkChatInput `focusInput()`
   * imperative handle). Mirrors the `pendingOutboundMessage` host→send seam: a monotonically increasing
   * nonce the host increments in response to a cross-pane `conversation.focus_chat_input` PaneEventBus
   * event (dispatched by the Compose editor's Ctrl+Shift+Space hotkey). SprkChat records the last value
   * it acted on and skips re-render re-fires. Undefined ⇒ ZERO behavior change (existing consumers are
   * byte-identical). A number (not a boolean) so repeated focus requests are each distinct.
   */
  focusInputSignal?: number;

  /**
   * Hook fired BEFORE SprkChat starts an outbound message stream — R5 task
   * 020 / D2-11.
   *
   * Receives the message text the user is about to send. The host MAY use this
   * to inject a deterministic interjection (e.g. R5 FR-03 multi-file combined-
   * summary interjection: "I'll combine all 3 files into a single summary.")
   * via `injectLocalMessage` BEFORE the model response begins.
   *
   * This callback is INFORMATIONAL — it does NOT short-circuit or cancel the
   * send. The host cannot abort the message via this hook; that decision
   * remains owned by SprkChat (the user clicked Send).
   *
   * An `injectLocalMessage` set during the callback reaches SprkChat on the
   * next render, after the user's message and the assistant streaming
   * placeholder were added. SprkChat inserts it immediately BEFORE the
   * placeholder, so the interjection appears after the user's message and
   * before the model response (FR-03).
   *
   * ADR-012 invariant: the callback receives the generic message text only —
   * NO host-specific context. The host owns its own state (uploadedFileCount,
   * routing decisions) and consults its own helpers (`routeSummarizeIntent`).
   */
  onBeforeSendMessage?: (messageText: string) => void;

  /**
   * Fires for each `context_event` SSE event received from the BFF (R6
   * Pillar 6c / task 095). The caller MUST forward `data` verbatim to the
   * `context` PaneEventBus channel so subscribers (ExecutionTraceWidget)
   * render in real time. Payload contains typed enumerated fields ONLY
   * (ADR-015 tier-1 safe by BFF construction).
   *
   * Same synchronous callback-ref pattern as onPaneEvent / onPlaybookOptions
   * — invoked from the fetch loop without React state batching.
   *
   * R6 task 095 — trace bridge (2026-06-26).
   */
  onContextEvent?: ((data: IChatSseEventData) => void) | null;

  /**
   * Fires whenever the internal `messages` array changes (new user message,
   * new assistant response, streamed token update, refine/status message
   * inserted, history loaded from BFF).
   *
   * The host receives a SNAPSHOT of the current message list — useful for
   * features that need read-only access to conversation state without
   * embedding SprkChat's internal hooks (e.g. R6 Pillar 8 task 097b
   * `/export` markdown generation, or future "summarize this conversation"
   * affordances).
   *
   * Use this callback to maintain a host-side ref/state of messages; do NOT
   * use it to drive React state cascades — call sites are inside the chat
   * render loop, and high-frequency setState here will re-render SprkChat.
   *
   * ADR-015: the callback delivers the same message content already rendered
   * to the chat surface. Hosts must NOT log it verbatim into telemetry; the
   * host's own ADR-015 boundary applies (deterministic IDs + counts only).
   *
   * R6 task 097b / TIER-C surface completion (2026-06-25).
   */
  onMessagesChange?: (messages: IChatMessage[]) => void;

  /**
   * Outbound-body decoration hook — R6 task 080+ Pillar 8 (Command Router)
   * integration point. Fires BETWEEN body construction and `startStream`.
   *
   * The host receives the base outbound body (`{ message, documentId, attachments? }`)
   * and MAY return:
   *   - the body unchanged (no decoration);
   *   - a NEW body with additional fields (e.g. `resolvedReferences`);
   *   - `null` to CANCEL the BFF send (hard-slash commands like `/clear`, `/help`,
   *     `/export` are dispatched client-side and produce no LLM round-trip).
   *
   * The hook is async-capable: implementations awaiting reference resolution
   * (e.g. `@matter`, `#contract.pdf`) return a `Promise`. SprkChat awaits the
   * result before starting the stream.
   *
   * ADR-012 invariant: SprkChat is context-agnostic. The shared lib applies the
   * returned body verbatim; it has no knowledge of Pillar 8 vocabulary. The host
   * (ConversationPane in SpaarkeAi) owns CommandRouter, HardSlashExecutor,
   * SoftSlashRouter, and ReferenceResolver. This prop is the single, generic
   * integration seam.
   *
   * Failure handling: if the hook throws or rejects, SprkChat logs and falls
   * back to the undecorated base body (send proceeds). Host failures must not
   * break the send lifecycle.
   *
   * @example Hard-slash cancel (client-side dispatch only)
   * onDecorateOutboundBody={async (body) => {
   *   const intent = parse(body.message as string);
   *   if (intent.isHardSlash) {
   *     await executeHardSlash(intent, ctx);
   *     return null;  // cancel BFF send
   *   }
   *   return body;
   * }}
   *
   * @example Soft-slash + reference decoration
   * onDecorateOutboundBody={async (body) => {
   *   const intent = parse(body.message as string);
   *   let decorated = decorateBody(intent, body);
   *   if (intent.references.length > 0) {
   *     const resolved = await ReferenceResolver.resolveAll(intent.references, ctx);
   *     decorated = { ...decorated, resolvedReferences: resolved };
   *   }
   *   return decorated;
   * }}
   */
  onDecorateOutboundBody?: (
    body: Record<string, unknown>
  ) => Promise<Record<string, unknown> | null> | Record<string, unknown> | null;

  /**
   * Fires with the FULL citation list (`ICitation[]`, including `excerpt` +
   * `source`) whenever the SSE `citations` event populates a non-empty set for
   * the latest assistant answer (the SAME data SprkChat already renders as
   * `[N]` superscript markers via `SprkChatMessage`'s `citations` prop —
   * see `streamCitations` in `useSseStream`).
   *
   * This is an OBSERVATION callback (mirrors `onMessagesChange` /
   * `onPaneEvent`) — SprkChat's own citation rendering is unaffected whether
   * or not a host provides this prop. Added for spaarkeai-compose-r2 task 072
   * (FR-35 Document Q&A stretch): the Compose host uses the excerpt text to
   * drive an in-document ephemeral highlight of the cited span. Never fires
   * for an uncited answer (empty citations array) — hosts MUST NOT treat the
   * absence of a call as an error; it is the expected "ungrounded/no citation"
   * case (ADR-039 grounded-output invariant).
   *
   * ADR-015: citation `excerpt` text is the SAME content already rendered to
   * the user in the transcript (not a new content surface) — hosts bridging
   * this to telemetry must still strip it per the existing citation-content
   * privacy contract.
   */
  onCitations?: ((citations: ICitation[]) => void) | null;
}

/** Props for SprkChatMessage sub-component. */
export interface ISprkChatMessageProps {
  /** The message to display */
  message: IChatMessage;
  /** Whether this message is currently being streamed */
  isStreaming?: boolean;
  /**
   * Citation metadata for this message (assistant messages only).
   * When provided, [N] markers in the message text are rendered as
   * interactive CitationMarker components with popover details.
   */
  citations?: ICitation[];
}

/** Props for SprkChatInput sub-component. */
export interface ISprkChatInputProps {
  /** Callback fired when user sends a message */
  onSend: (message: string) => void;
  /** Whether the input is disabled (e.g., during streaming) */
  disabled?: boolean;
  /** Maximum character count (default 2000) */
  maxCharCount?: number;
  /** Placeholder text */
  placeholder?: string;
  /** CHAT-5 (UAT 2026-07-19): minimum visible rows for the textarea (taller composer). */
  minRows?: number;
  /**
   * Optional dynamic slash commands appended to the static DEFAULT_SLASH_COMMANDS.
   * Use to inject playbook-capability commands resolved from the context mapping
   * endpoint at runtime.
   *
   * When omitted, only DEFAULT_SLASH_COMMANDS are shown in the menu.
   */
  dynamicSlashCommands?: import('../SlashCommandMenu/slashCommandMenu.types').SlashCommand[];
  /**
   * FR-09 (task 025): When true, hide the in-input `[/]` slash-command button.
   * Consumers (SprkChat) that render their own prompt-menu button in a toolbar
   * strip above the input use this to avoid duplicating the affordance.
   * The slash menu is still reachable by typing `/`, or by invoking
   * `triggerSlashMode()` via the imperative handle.
   */
  hideSlashButton?: boolean;
  /**
   * UAT 2026-07-21: content rendered at the LEFT of the composer's bottom
   * toolbar tray. SprkChat passes its Attach (paperclip) button here so the
   * paperclip sits in the tray (left) opposite the Send button (right).
   * When omitted, the tray-left is empty and Send stays right-aligned.
   */
  toolbarLeadingSlot?: import('react').ReactNode;
}

/**
 * Imperative handle exposed by SprkChatInput (FR-09, task 025).
 *
 * Allows a parent that owns the toolbar strip (SprkChat) to open the slash
 * command menu from an external button without re-implementing the wiring.
 */
export interface ISprkChatInputHandle {
  /**
   * Open the slash command menu by writing `/` into the textarea, notifying
   * the slash hook, and focusing the input.
   */
  triggerSlashMode: () => void;

  /**
   * FR-05 (spaarkeai-compose-r7 task 061, UC-6) — move keyboard focus into the chat textarea
   * WITHOUT altering its content (unlike `triggerSlashMode`, which writes `/`). Consumed by SprkChat's
   * `focusInputSignal` host→focus seam so a cross-pane Ctrl+Shift+Space can land the caret in the composer.
   */
  focusInput: () => void;
}

/** Props for SprkChatContextSelector sub-component. */
export interface ISprkChatContextSelectorProps {
  /** Currently selected document ID */
  selectedDocumentId?: string;
  /** Currently selected playbook ID */
  selectedPlaybookId?: string;
  /** Available documents */
  documents: IDocumentOption[];
  /** Available playbooks */
  playbooks: IPlaybookOption[];
  /** Callback when document selection changes */
  onDocumentChange: (documentId: string) => void;
  /** Callback when playbook selection changes */
  onPlaybookChange: (playbookId: string) => void;
  /** Whether selection is disabled */
  disabled?: boolean;
  /** Currently selected additional document IDs for multi-document context */
  additionalDocumentIds?: string[];
  /** Callback when additional document selection changes */
  onAdditionalDocumentsChange?: (documentIds: string[]) => void;
  /** Maximum number of additional documents allowed (default 5) */
  maxAdditionalDocuments?: number;
}

/** Props for SprkChatPredefinedPrompts sub-component. */
export interface ISprkChatPredefinedPromptsProps {
  /** Available prompt suggestions */
  prompts: IPredefinedPrompt[];
  /** Callback fired when a prompt is selected */
  onSelect: (prompt: string) => void;
  /** Whether prompts are disabled */
  disabled?: boolean;
}

/**
 * A quick action preset for the highlight-refine toolbar.
 * Clicking a quick action chip fills the instruction and auto-submits.
 */
export interface IQuickAction {
  /** Unique key for the action */
  key: string;
  /** Display label shown on the chip */
  label: string;
  /** Instruction text sent as the refinement instruction */
  instruction: string;
}

/** Default quick action presets for highlight-refine. */
export const DEFAULT_QUICK_ACTIONS: IQuickAction[] = [
  { key: 'simplify', label: 'Simplify', instruction: 'Simplify this text' },
  {
    key: 'expand',
    label: 'Expand',
    instruction: 'Expand this text with more detail',
  },
  {
    key: 'concise',
    label: 'Make Concise',
    instruction: 'Make this text more concise',
  },
  {
    key: 'formal',
    label: 'Make Formal',
    instruction: 'Rewrite this text in a more formal tone',
  },
];

/**
 * Structured refinement request emitted by SprkChatHighlightRefine.
 * Contains selected text, instruction, source identification, and optional quick action key.
 */
export interface IRefineRequest {
  /** The full selected text to refine */
  selectedText: string;
  /** The refinement instruction (free-text or from quick action) */
  instruction: string;
  /** Source of the selection: "editor" for cross-pane, "chat" for local DOM */
  source: 'editor' | 'chat';
  /** Key of the quick action used (undefined if free-text instruction) */
  quickAction?: string;
}

/** Props for SprkChatHighlightRefine sub-component. */
export interface ISprkChatHighlightRefineProps {
  /** Ref to the content area where text selection is detected */
  contentRef: React.RefObject<HTMLElement | null>;
  /** Callback to initiate refinement (legacy: selectedText + instruction) */
  onRefine: (selectedText: string, instruction: string) => void;
  /** Callback emitting a structured RefineRequest (preferred over onRefine) */
  onRefineRequest?: (request: IRefineRequest) => void;
  /** Whether refinement is currently in progress */
  isRefining?: boolean;
  /** Cross-pane selection received from SprkChatBridge (overrides local DOM selection when present) */
  crossPaneSelection?: ICrossPaneSelection | null;
  /**
   * Configurable quick action presets shown as chips in the toolbar.
   * Defaults to DEFAULT_QUICK_ACTIONS (Simplify, Expand, Make Concise, Make Formal).
   * Pass an empty array to hide quick actions.
   */
  quickActions?: IQuickAction[];
  /** Callback fired when the toolbar is dismissed (close button, Escape, click-outside) */
  onDismiss?: () => void;
}

/** Props for SprkChatSuggestions sub-component. */
export interface ISprkChatSuggestionsProps {
  /**
   * Typed follow-up items to display as clickable chips (max 3 shown; 021b).
   * Rendered as ONE chip family with two learnable variants driven by the
   * structural `kind`: capability/action = bordered + trailing arrow (they DO
   * something); question = lighter pill, no arrow (it ASKS).
   */
  suggestions: ISprkChatFollowup[];
  /** Callback fired when a suggestion chip is clicked; receives the full typed item. */
  onSelect: (item: ISprkChatFollowup) => void;
  /** Controls visibility with fade-in / slide-up animation. */
  visible: boolean;
}

// ─────────────────────────────────────────────────────────────────────────────
// Citation Types
// ─────────────────────────────────────────────────────────────────────────────

/**
 * Discriminates between internal document citations and external web search citations.
 * - 'document' — internal SPE file reference (default; omit for backward compatibility)
 * - 'web'      — external web search result with URL
 */
export type CitationSourceType = 'document' | 'web';

/**
 * A citation reference from the AI response, linking back to a
 * source document, page, and text excerpt.
 *
 * When `sourceType` is 'web', the citation represents an external web search
 * result and MUST include `url` and `snippet`. The `chunkId` field is optional
 * for web citations. Web citations display an "[External Source]" badge per ADR-015.
 */
export interface ICitation {
  /** Numeric citation ID displayed as superscript [N]. */
  id: number;
  /** Display name of the source document or resource. */
  source: string;
  /** Page number within the source (optional; typically absent for web citations). */
  page?: number;
  /** Text excerpt from the source that supports the citation. */
  excerpt: string;
  /** Chunk identifier from the RAG pipeline (for traceability). Optional for web citations. */
  chunkId?: string;
  /** URL to open the source document directly (optional for document citations). */
  sourceUrl?: string;
  /**
   * Citation source type discriminator.
   * - 'document' (default) — internal SPE document reference
   * - 'web' — external web search result
   * When absent, defaults to 'document' for backward compatibility.
   */
  sourceType?: CitationSourceType;
  /** Full URL of the web search result. Required when sourceType is 'web'. */
  url?: string;
  /** Short text snippet from the web search result. Required when sourceType is 'web'. */
  snippet?: string;
}

/** Props for the CitationMarker inline component. */
export interface ICitationMarkerProps {
  /** Citation data to display. */
  citation: ICitation;
}

/**
 * Props for the SprkChatCitationPopover controlled component.
 * Use when the parent manages open/close state explicitly.
 */
export interface ISprkChatCitationPopoverProps {
  /** Citation data to display in the popover. */
  citation: ICitation;
  /** Whether the popover is currently open (controlled mode). */
  open?: boolean;
  /** Callback fired when open state changes (click-outside, Escape, etc.). */
  onOpenChange?: (open: boolean) => void;
  /** Trigger element (typically a superscript marker). */
  children: React.ReactElement;
}

// ─────────────────────────────────────────────────────────────────────────────
// Document Insert Event Types (Phase 2D: Insert-to-Editor)
// ─────────────────────────────────────────────────────────────────────────────

/**
 * BroadcastChannel event dispatched when the user clicks the "Insert" button
 * on an AI response message in SprkChat.
 *
 * The AnalysisWorkspace Lexical editor subscribes to the `sprk-document-insert`
 * channel and handles this event in task 051 (Insert-at-Cursor handler).
 *
 * @see ADR-012 - Shared Component Library; no Xrm/PCF imports
 * @see ADR-015 - Auth tokens MUST NOT be transmitted via BroadcastChannel
 * @see spec-2D - Insert-to-Editor phase requirements
 */
export interface IDocumentInsertEvent {
  /** Discriminator — always 'document_insert'. */
  type: 'document_insert';
  /** The content to insert into the editor. */
  content: string;
  /**
   * Content format.
   * - 'text' — plain text; editor inserts as-is at cursor/selection
   * - 'html' — HTML string; editor parses and inserts as rich content
   */
  contentType: 'text' | 'html';
  /**
   * Where to insert the content.
   * - 'cursor' — insert at current cursor position
   * - 'selection' — replace current selection with content
   */
  insertAt: 'cursor' | 'selection';
  /** Unix timestamp (Date.now()) when the event was dispatched. */
  timestamp: number;
}

// ─────────────────────────────────────────────────────────────────────────────
// Cross-Pane Selection Types (SprkChatBridge → SprkChat)
// ─────────────────────────────────────────────────────────────────────────────

/**
 * Parsed selection context from a cross-pane selection_changed event.
 * The raw bridge event carries text + offsets + a JSON-encoded `context` string.
 * This interface represents the fully-parsed result stored in SprkChat state.
 *
 * @see SelectionChangedPayload in SprkChatBridge.ts
 * @see useSelectionBroadcast in AnalysisWorkspace (emitter side)
 */
export interface ICrossPaneSelection {
  /** Plain text of the selection (may be truncated for display; full text kept in fullText) */
  text: string;
  /** Full untruncated selection text */
  fullText: string;
  /** HTML content of the selected range (from the editor) */
  selectedHtml: string;
  /** Start offset within the editor content */
  startOffset: number;
  /** End offset within the editor content */
  endOffset: number;
  /** Source pane that emitted the selection (e.g., "analysis-editor") */
  source: string;
}

/** Maximum character length for the truncated `text` preview. Selections longer than this are clipped. */
export const CROSS_PANE_SELECTION_MAX_PREVIEW = 5000;

// ─────────────────────────────────────────────────────────────────────────────
// Document Stream Event Types (Phase 2D: Streaming Insert bridge events)
// ─────────────────────────────────────────────────────────────────────────────

/**
 * Discriminated union for document stream SSE events used by useStreamingInsert.
 * These mirror the bridge event payload shapes from SprkChatBridge.
 */
export type IDocumentStreamEvent =
  | {
      type: 'document_stream_start';
      operationId: string;
      targetPosition?: string;
    }
  | {
      type: 'document_stream_token';
      operationId: string;
      token: string;
    }
  | {
      type: 'document_stream_end';
      operationId: string;
      cancelled?: boolean;
    }
  | {
      type: 'document_replace';
      operationId: string;
      content: string;
    }
  | {
      type: 'progress';
      operationId: string;
      message?: string;
    };

// ─────────────────────────────────────────────────────────────────────────────
// Document Stream SSE Event (Task R2-051: BFF SSE → SprkChatBridge forwarding)
// ─────────────────────────────────────────────────────────────────────────────

/**
 * A document stream SSE event received from the BFF on the /messages endpoint.
 * useSseStream stores these in pendingDocumentStreamEvent state; SprkChat.tsx
 * watches via useEffect and forwards each to SprkChatBridge.emit().
 *
 * Matches the DocumentStreamEvent hierarchy in DocumentStreamEvent.cs:
 * - document_stream_start: { operationId, targetPosition, operationType }
 * - document_stream_token: { operationId, token, index }
 * - document_stream_end:   { operationId, cancelled, totalTokens }
 *
 * SECURITY (ADR-015): Only content tokens and structural metadata.
 * Auth tokens and user PII are NEVER included.
 */
export type IDocumentStreamSseEvent =
  | {
      type: 'document_stream_start';
      operationId: string;
      targetPosition: string;
      operationType: 'insert' | 'replace' | 'diff';
    }
  | {
      type: 'document_stream_token';
      operationId: string;
      token: string;
      index: number;
    }
  | {
      type: 'document_stream_end';
      operationId: string;
      cancelled: boolean;
      totalTokens: number;
    };

// ─────────────────────────────────────────────────────────────────────────────
// Action Confirmation Types (Task R2-039: HITL vs Autonomous Execution)
// ─────────────────────────────────────────────────────────────────────────────

/**
 * Pending action awaiting user confirmation (HITL — requiresConfirmation=true).
 * Shown via the ConfirmModal preset (spaarke-modal-system task 042 — the retired
 * hand-rolled ActionConfirmationDialog overlay used to render this). On Confirm,
 * the action is dispatched to the BFF; on Cancel, the pending action is cleared
 * without side effects.
 *
 * @see spec-FR-07 — HITL confirmation dialog
 * @see ADR-021 — Fluent v9 Dialog component
 */
export interface IPendingAction {
  /** Unique action identifier from the playbook dispatcher. */
  actionId: string;
  /** Human-readable action name (e.g., "Send Email", "Create Record"). */
  actionName: string;
  /** Brief description of what the action will do. */
  summary: string;
  /** Extracted parameters shown as key-value pairs in the dialog (e.g., "Recipient: john@example.com"). */
  parameters: Record<string, string>;
  /** The session ID to dispatch the confirmed action to. */
  sessionId: string;
}

/**
 * Payload for the `dialog_open` SSE event.
 * Instructs the frontend to open a Code Page dialog via Xrm.Navigation.navigateTo.
 *
 * @see spec-FR-08 — Dialog open event
 * @see ADR-006 — Code Page dialogs via Xrm.Navigation.navigateTo
 */
export interface IDialogOpenPayload {
  /** Web resource name of the Code Page to open (e.g., "sprk_emailcomposer"). */
  targetPage: string;
  /** Pre-populated field values to pass as URL query params in the navigateTo data attribute. */
  prePopulateFields: Record<string, string>;
  /** Optional dialog width percentage (default 85). */
  width?: number;
  /** Optional dialog height percentage (default 85). */
  height?: number;
}

/**
 * Payload for the `action_confirmation` SSE event (requiresConfirmation=true).
 * The BFF sends this when a playbook action requires user confirmation before execution.
 */
export interface IActionConfirmationPayload {
  /** Unique action identifier. */
  actionId: string;
  /** Human-readable action name. */
  actionName: string;
  /** Brief summary of the proposed action. */
  summary: string;
  /** Extracted parameters as key-value pairs. */
  parameters: Record<string, string>;
}

/**
 * Payload for `action_success` SSE event (requiresConfirmation=false — autonomous execution).
 */
export interface IActionSuccessPayload {
  /** Action identifier that completed. */
  actionId: string;
  /** Human-readable success message. */
  message: string;
}

/**
 * Payload for `action_error` SSE event (action execution failed).
 */
export interface IActionErrorPayload {
  /** Action identifier that failed. */
  actionId: string;
  /** Human-readable error message. */
  message: string;
}

/**
 * Payload for the `navigate` SSE event (Task R2-052).
 * Instructs the frontend to navigate to a Dataverse record, external URL,
 * or Code Page via Xrm.Navigation.navigateTo or Xrm.Navigation.openUrl.
 *
 * @see ADR-006 — Code Page dialogs via Xrm.Navigation.navigateTo
 */
export interface INavigatePayload {
  /** Fully constructed navigation URL (e.g., Dataverse record URL). Null when targetPage is provided. */
  url?: string;
  /** Code Page web resource name for internal navigation. Null when url is provided. */
  targetPage?: string;
  /** Extracted parameters for the navigation target (e.g., matterId, entityId). */
  parameters: Record<string, string>;
  /** Playbook ID that triggered the navigation. */
  playbookId?: string;
}

// ─────────────────────────────────────────────────────────────────────────────
// Hook Return Types
// ─────────────────────────────────────────────────────────────────────────────

/** Return type for the useSseStream hook. */
export interface IUseSseStreamResult {
  /** Accumulated token content as a single string */
  content: string;
  /** Whether the stream has completed */
  isDone: boolean;
  /** Error if the stream failed */
  error: Error | null;
  /** Whether a stream is currently active */
  isStreaming: boolean;
  /**
   * Whether the AI is processing the request (typing indicator should be shown).
   * True between `typing_start` and either the first `token` event or `typing_end`.
   * Used to display the animated typing indicator before content arrives.
   */
  isTyping: boolean;
  /** Typed follow-up suggestions received from the suggestions SSE event (1-3 items; 021a wire shape) */
  suggestions: ISprkChatFollowup[];
  /** Citation metadata received from the citations SSE event, keyed by citation ID for fast lookup */
  citations: ICitation[];
  /** Characters at the start of the streamed content that are shown as plain words. Zero when there are none. */
  plainLength: number;
  /**
   * Plan ID received from a 'plan_preview' SSE event (Phase 2F).
   * Set when the last stream response included a plan_preview event.
   * Used by SprkChat.tsx to call POST /plan/approve with the correct planId.
   * Reset to null at the start of each new stream.
   */
  pendingPlanId: string | null;
  /**
   * Full plan_preview event data (Phase 2F).
   * Contains planTitle, steps, analysisId, writeBackTarget alongside planId.
   * Used by SprkChat.tsx to populate message metadata for PlanPreviewCard rendering.
   * Reset to null at the start of each new stream.
   */
  pendingPlanData: IChatSseEventData | null;
  /**
   * Pending action/dialog event from the SSE stream (Task R2-039; `action_outcome`
   * added task 044c).
   * Set when action_confirmation, action_success, action_error, dialog_open,
   * navigate, or action_outcome events arrive.
   * SprkChat watches this via useEffect and dispatches to the appropriate handler.
   * Reset to null at the start of each new stream.
   */
  pendingActionEvent: {
    type: 'action_confirmation' | 'action_success' | 'action_error' | 'dialog_open' | 'navigate' | 'action_outcome';
    data: IChatSseEventData;
  } | null;
  /**
   * Start a new SSE stream.
   *
   * Auth v2 (D-AUTH-7): callers pass an `AccessTokenGetter` (NOT a token string).
   * The hook invokes the getter once, immediately before opening the stream, so the
   * token is always fresh for THIS stream open. The token is never snapshotted in
   * React state and never reused across stream opens.
   */
  startStream: (url: string, body: Record<string, unknown>, getAccessToken: AccessTokenGetter) => void;
  /** Cancel the active stream */
  cancelStream: () => void;
  /** Clear stored suggestions (called when user sends a new message) */
  clearSuggestions: () => void;
  /** Clear the pending action event after it has been handled (Task R2-039). */
  clearPendingActionEvent: () => void;

  /**
   * Pending document stream event from the BFF SSE stream (Task R2-051).
   * Set when document_stream_start, document_stream_token, or document_stream_end
   * events arrive on the main /messages SSE stream. SprkChat.tsx watches this via
   * useEffect and forwards each event to SprkChatBridge for cross-pane delivery
   * to the AnalysisWorkspace Lexical editor.
   *
   * SECURITY (ADR-015): Only content tokens and structural metadata are included.
   * Auth tokens, credentials, and user PII are NEVER present in these events.
   *
   * Reset to null after SprkChat.tsx processes the event.
   */
  pendingDocumentStreamEvent: IDocumentStreamSseEvent | null;

  /** Clear the pending document stream event after it has been forwarded (Task R2-051). */
  clearPendingDocumentStreamEvent: () => void;

  /**
   * Register a callback for document stream events (Task R2-051).
   *
   * Unlike pendingDocumentStreamEvent (state-based), this callback is invoked
   * synchronously from the fetch loop for every document_stream_start/token/end
   * event. This prevents React state batching from coalescing rapid token events.
   *
   * SprkChat.tsx registers a callback that calls bridge.emit() for each event.
   * Pass null to unregister.
   *
   * SECURITY (ADR-015): The callback receives only content tokens and structural
   * metadata. Auth tokens are NEVER included.
   */
  setOnDocumentStreamEvent: (handler: ((event: IDocumentStreamSseEvent) => void) | null) => void;

  /**
   * Register a callback for AI pane-routing SSE events (output_pane / source_pane / source_highlight).
   *
   * Uses the same synchronous callback ref pattern as setOnDocumentStreamEvent.
   * Invoked from the fetch loop whenever an event whose top-level `event` field
   * is "output_pane", "source_pane", or "source_highlight" is received from the BFF.
   *
   * OutputPanel and SourcePanel subscribe via the host AI session context to receive these
   * events and render the appropriate widget type with the event's payload.
   * Pass null to unregister.
   */
  setOnPaneEvent: (handler: ((event: IAiPaneEvent) => void) | null) => void;

  /**
   * Register a callback for `playbook_options` SSE events
   * (chat-routing-redesign-r1 task 117a/117b — FR-49 / 50 / 51).
   *
   * Uses the same synchronous callback-ref pattern as `setOnPaneEvent` so the
   * payload is delivered from the fetch loop without React state batching.
   * Pass `null` to unregister.
   *
   * ADR-015: the callback receives ONLY tier-1 safe data — opaque IDs, admin
   * display names, controlled-vocabulary reason tags. The host MUST NOT log the
   * payload verbatim into Application Insights / browser telemetry.
   */
  setOnPlaybookOptions: (handler: ((payload: IPlaybookOptionsPayload) => void) | null) => void;

  /**
   * R6 Pillar 6c / task 095 — register/unregister a synchronous callback for
   * `context_event` SSE forwarding (trace bridge from BFF ContextEventEmitter
   * to PaneEventBus `context` channel).
   *
   * Same callback-ref pattern as setOnPlaybookOptions — payload delivered
   * verbatim from the fetch loop without React state batching. Host (typically
   * ConversationPane) dispatches each event to the `context` PaneEventBus
   * channel so ExecutionTraceWidget renders in real time. Pass `null` to
   * unregister.
   *
   * ADR-015: the callback receives ONLY typed enumerated fields (toolName,
   * decisionId, outcome, durationMs, etc.) — no user content.
   */
  setOnContextEvent: (handler: ((data: IChatSseEventData) => void) | null) => void;

  /**
   * FR-P2-03 (task 032) — register/unregister a synchronous callback for
   * `elicitation_modal` SSE forwarding (capture_mode: modal wizard escape).
   *
   * Same callback-ref pattern as setOnPlaybookOptions. SprkChat wires this to
   * its `onElicitationModal` prop; the host opens the wizard and completes via
   * `dispatchConsumer(bindingId, { slots })`. Pass `null` to unregister.
   */
  setOnElicitationModal: (handler: ((payload: IElicitationModalPayload) => void) | null) => void;

  /**
   * spaarkeai-assistant-enhancements-r1 P0(b) — register/unregister a synchronous
   * callback for `surface_launch` SSE forwarding (the TEXT/agent-path create-flow
   * launch). Same callback-ref pattern as setOnElicitationModal. SprkChat wires
   * this to its `onSurfaceLaunch` prop; the host opens the pre-seeded surface via
   * the shared `launchSurface`. Pass `null` to unregister.
   */
  setOnSurfaceLaunch: (handler: ((payload: ISurfaceLaunchPayload) => void) | null) => void;
}

// ─────────────────────────────────────────────────────────────────────────────
// Document Upload Status Types (Phase 3E: Upload Processing Feedback)
// ─────────────────────────────────────────────────────────────────────────────

/**
 * Processing status of an uploaded document.
 * - 'processing' — Document Intelligence is extracting text
 * - 'complete'   — Extraction finished, document added to context
 * - 'error'      — Extraction failed
 */
export type DocumentProcessingStatus = 'processing' | 'complete' | 'error';

/**
 * A system message representing document upload processing status.
 * Inserted into the chat message stream when a document is uploaded.
 * Updated in-place as SSE events arrive (processing_start → complete | error).
 *
 * @see spec-FR-13 — Document upload via drag-and-drop
 * @see ADR-015 — MUST NOT display extracted document text
 */
export interface IDocumentStatusMessage {
  /** Unique document identifier from the BFF upload response. */
  documentId: string;
  /** Original file name displayed in the status message. */
  fileName: string;
  /** Current processing status. */
  status: DocumentProcessingStatus;
  /** Number of pages extracted (available after 'complete' status). */
  pageCount?: number;
  /** Error description (available after 'error' status). */
  error?: string;
  /** UTC timestamp when the processing started. */
  startedAt: number;
  /**
   * SPE persistence state for the "Save to matter files" action (FR-14).
   * - 'idle'   — save button shown (default when containerId is available)
   * - 'saving' — save in progress (spinner on button)
   * - 'saved'  — copy persisted to SPE (shows "Saved — View in Files" link)
   * - 'error'  — persistence failed (button restored, toast shown by parent)
   *
   * @see spec-FR-14 — Optional SPE persistence for uploaded documents
   * @see spec-NFR-06 — Save creates a COPY in SPE; session-scoped temp document remains
   */
  persistenceState?: 'idle' | 'saving' | 'saved' | 'error';
  /** SharePoint file URL returned by BFF after successful SPE persistence. */
  savedFileUrl?: string;
}

/**
 * Extended chat message that can optionally carry document status data.
 * When `metadata.responseType === 'document_status'` and `documentStatus` is
 * present, SprkChatMessage delegates rendering to SprkChatDocumentStatus.
 *
 * This type extends IChatMessage to keep backward compatibility — existing
 * messages without documentStatus continue to render normally.
 */
export interface IDocumentStatusChatMessage extends IChatMessage {
  /** Document processing status metadata. Present only for document_status messages. */
  documentStatus?: IDocumentStatusMessage;
}

/** Props for the SprkChatDocumentStatus component. */
export interface ISprkChatDocumentStatusProps {
  /** Document processing status data. */
  status: IDocumentStatusMessage;
  /**
   * Callback to persist the uploaded document to SPE (matter files).
   * Called when the user clicks "Save to matter files".
   * Only invoked when containerId is present (FR-14).
   */
  onSaveToMatterFiles?: (documentId: string) => void;
  /**
   * Whether the host context has a containerId (SPE container available).
   * When false/undefined, the "Save to matter files" button is hidden.
   */
  hasContainerId?: boolean;
}

/**
 * Timeout threshold in milliseconds for document processing (NFR-02: 15 seconds).
 * When processing exceeds this threshold, the UI shows an extended wait message.
 */
export const DOCUMENT_PROCESSING_TIMEOUT_MS = 15_000;

// ─────────────────────────────────────────────────────────────────────────────
// Action Menu Types (SprkChatActionMenu — Phase 2E)
// ─────────────────────────────────────────────────────────────────────────────

/**
 * Category that groups actions in the SprkChatActionMenu.
 * Maps to CATEGORY_CONFIG keys in SprkChatActionMenu.tsx.
 */
export type ChatActionCategory = 'playbooks' | 'actions' | 'search' | 'settings';

/**
 * A single action item rendered in the SprkChatActionMenu.
 * Returned by GET /api/ai/chat/sessions/{id}/actions.
 */
export interface IChatAction {
  /** Unique action identifier (e.g., "reanalyze", "summarize", a playbookId GUID). */
  id: string;
  /** Display label shown in the menu. */
  label: string;
  /** Category grouping for the action. */
  category: ChatActionCategory;
  /** Optional description shown as secondary text. */
  description?: string;
  /** Optional keyboard shortcut hint (e.g., "⌘K"). */
  shortcut?: string;
  /** Whether this action is currently disabled. */
  disabled?: boolean;
}

/** Imperative handle exposed by SprkChatActionMenu via forwardRef. */
export interface ISprkChatActionMenuHandle {
  /** Navigate to the previous action in the menu. */
  navigateUp(): void;
  /** Navigate to the next action in the menu. */
  navigateDown(): void;
  /** Select the currently active action. */
  selectActive(): void;
  /** Focus the menu element. */
  focus(): void;
}

/** Props for the SprkChatActionMenu component. */
export interface ISprkChatActionMenuProps {
  /** Available actions to display. */
  actions: IChatAction[];
  /** Whether the menu is open/visible. */
  isOpen: boolean;
  /** Callback fired when an action is selected. */
  onSelect: (action: IChatAction) => void;
  /** Callback fired when the menu should close (Escape, click-outside). */
  onDismiss: () => void;
  /** Current filter text (from the input). */
  filterText?: string;
  /** Ref to the anchor element (e.g., the input) for click-outside detection. */
  anchorRef?: React.RefObject<HTMLElement | null>;
  /** Whether actions are being loaded. */
  isLoading?: boolean;
  /** Error message to display instead of actions. */
  errorMessage?: string | null;
}

// ─────────────────────────────────────────────────────────────────────────────

/** Return type for the useChatSession hook. */
export interface IUseChatSessionResult {
  /** The current session */
  session: IChatSession | null;
  /** Message history */
  messages: IChatMessage[];
  /** Whether a session operation is in progress */
  isLoading: boolean;
  /** Error from the last session operation */
  error: Error | null;
  /** Create a new session */
  createSession: (documentId?: string, playbookId?: string, hostContext?: IHostContext) => Promise<IChatSession | null>;
  /**
   * Resume an EXISTING server-side session by seeding local state with its ID.
   * Does NOT contact the server — callers should invoke `loadHistory()` afterwards.
   * When the server-side session is stale (Redis TTL expired), `loadHistory` reports
   * `staleSession: true` so the host can clear its persisted ID + create fresh.
   *
   * R7 Wave 12.3 Phase 12.3a UAT fix (2026-07-03) — pairs with SprkChat's
   * `initialSessionId` prop to avoid the double-session bug where uploads and messages
   * used mismatched session IDs.
   */
  resumeSession: (sessionId: string) => void;
  /**
   * Load message history for the current session.
   * Returns `{ ok: true }` on success (may be empty history).
   * Returns `{ ok: false, staleSession: true }` when server responds 404 — host should
   * clear its persisted session ID and call `createSession()`.
   */
  loadHistory: () => Promise<{ ok: boolean; staleSession?: boolean }>;
  /** Switch document/playbook context (optionally with additional document IDs) */
  switchContext: (
    documentId?: string,
    playbookId?: string,
    hostContext?: IHostContext,
    additionalDocumentIds?: string[]
  ) => Promise<void>;
  /** Delete the current session */
  deleteSession: () => Promise<void>;
  /** Add a message to the local history (used by streaming) */
  addMessage: (message: IChatMessage) => void;
  /** Update the last message content (used during streaming) */
  updateLastMessage: (content: string) => void;
  /**
   * Insert a message immediately before the last one. SprkChat uses this for messages the
   * host injects while a streaming reply occupies the last position, so the stream keeps
   * writing to its own bubble instead of overwriting the injected message.
   */
  insertMessageBeforeLast: (message: IChatMessage) => void;
  /**
   * Update the metadata of the last message in history.
   * Used by Phase 2F (task 072) to set plan_preview metadata after a plan_preview SSE event
   * and to update plan step statuses during plan execution streaming.
   */
  updateLastMessageMetadata: (metadata: IChatMessageMetadata) => void;
  /**
   * Update a specific message's metadata by index (Phase 2F — task 072).
   * Used to update plan step statuses during plan execution streaming when the plan
   * preview card is not the last message.
   *
   * Accepts either a plain metadata object (merged with the existing metadata) or a
   * function updater `(current) => newMetadata` for safe updates that read current state.
   */
  updateMessageMetadataAt: (
    index: number,
    metadataOrUpdater: IChatMessageMetadata | ((current: IChatMessageMetadata | undefined) => IChatMessageMetadata)
  ) => void;
}
