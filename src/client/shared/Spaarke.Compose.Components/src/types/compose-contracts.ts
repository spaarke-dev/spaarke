/**
 * Spaarke Compose — Three-Pane Coordination Contracts (R1)
 *
 * Project:     spaarkeai-compose-r1
 * Task:        041 — Create six TypeScript data-contract interfaces
 * Authority:   This file is the PRODUCTION promotion of the locked spike
 *              artifact at `projects/spaarkeai-compose-r1/notes/spikes/
 *              spike-2-prototype/contracts.ts` (Spike #2). Six interfaces, one
 *              per flow per design.md §5. Receivers may be stubs in R1; the
 *              contract IS the deliverable per CLAUDE.md (Implementation Notes).
 *
 * Source-of-truth (BINDING — byte-for-byte preservation required):
 *   - design.md §5 (Six coordinated flows)
 *   - design.md §14 row 2 (HostContext non-extension)
 *   - design.md §11 (component reuse map — PaneEventBus)
 *   - spec.md FR-20 (data contracts ship FIRST; receivers can be stubs)
 *   - Spike #2 report §10.3 (BINDING items for promotion)
 *
 * Promotion-target decision (task 041 / Spike #2 §11 open item #2):
 *   Path A — solution-local types file (this file).
 *   Rationale per CLAUDE.md §11 component justification:
 *     - Existing: no overlap — `src/solutions/SpaarkeAi/src/types/` did not
 *       exist; PaneEventTypes.ts (in `@spaarke/ai-widgets`) covers the FOUR-
 *       channel bus discriminants for non-Compose use cases.
 *     - Extension: technically possible (additive fields on existing
 *       `WorkspacePaneEvent` / `ContextPaneEvent` / `ConversationPaneEvent`),
 *       but those base interfaces already carry 20+ optional fields each;
 *       injecting Compose's 6 new discriminants + ~10 new fields bloats them
 *       further and conflates Compose-specific concerns with the shared bus.
 *     - Cost-of-doing-nothing: Tasks 042/043/045 ship with `any`-typed
 *       payloads; FR-20 fails; no compile-time validation; silent runtime
 *       drift; smoke test cannot assert payload shape.
 *   The shared-lib additive merge (Path B) is DEFERRED to a future task if/
 *   when a second consumer needs these types. R1 ships solution-local + the
 *   spike file remains as design rationale (per Spike #2 §15 handoff note 6).
 *
 * Design constraints (BINDING):
 *  1. Reuse the existing PaneEventBus contract from `@spaarke/ai-widgets`
 *     (`src/client/shared/Spaarke.AI.Widgets/src/events/PaneEventTypes.ts`).
 *     Do NOT create a parallel event bus. The four existing channels
 *     (`workspace`, `context`, `conversation`, `safety`) carry every flow.
 *  2. Per design.md §14 row 2: DO NOT extend HostContext. Transient editor
 *     state (selection span, focused clause, artifact type) is PAYLOAD ONLY,
 *     consumed and discarded.
 *  3. Per refined ADR-013 (2026-05-20): the BFF AI dispatch path is
 *     `IConsumerRoutingService` + the BFF playbook-invocation boundary. Frontend payloads that
 *     trigger AI dispatch carry the JPS scope name (`compose-selection` /
 *     `compose-document`) so the BFF facade can resolve the playbook.
 *     Frontend never speaks directly to AI internals (`IOpenAiClient`,
 *     `IPlaybookService`).
 *  4. ADR-015 Tier 3: any field that COULD carry user content from the editor
 *     (selection text, full document text) is annotated below with a privacy
 *     tier note. Tier 3 work-history (in-memory + opt-in chat memory) is the
 *     ONLY allowed sink; trace channels (`context.tool_call_*`, etc.) MUST
 *     NOT log these fields. Mirrors the existing `selectionText` privacy
 *     contract on `WorkspacePaneEvent.user_selection`.
 *  5. ADR-030 additive-types rule: the six new event-type discriminants are
 *     ADDITIVE on existing four PaneEventBus channels. Existing subscribers
 *     tolerate unknown event.type values per the additive contract.
 *  6. R1 deliverable: contracts defined + Flows 1, 2, 5 wired with stub
 *     receivers logging payloads. Flows 3, 4, 6 are contract-only in R1
 *     (no runtime wiring required; promoted in R2).
 *
 * Channel mapping (per design.md §5 flow → existing PaneEventBus channel):
 *  | Flow | Direction              | Channel dispatched on | Event discriminant     | R1 runtime? |
 *  |------|------------------------|-----------------------|------------------------|-------------|
 *  | 1    | Workspace → Context    | `context`             | `compose_selection_changed` (additive) | YES wire   |
 *  | 2    | Workspace → Assistant  | `conversation`        | `compose_selection_offer` (additive)   | YES wire   |
 *  | 3    | Context → Workspace    | `workspace`           | `compose_context_insert` (additive)    | stub only  |
 *  | 4    | Context → Assistant    | `conversation`        | `compose_context_offer` (additive)     | stub only  |
 *  | 5    | Assistant → Workspace  | `workspace`           | `compose_assistant_insert` (additive)  | YES wire   |
 *  | 6    | Assistant → Context    | `context`             | `compose_assistant_insight` (additive) | stub only  |
 *
 * IMPORTANT — `unknown` is preferred over `any` per ADR-030. Subscribers
 * MUST narrow on `event.type` before reading discriminant-specific fields.
 *
 * @see projects/spaarkeai-compose-r1/notes/spikes/spike-two-three-pane-wiring.md
 * @see projects/spaarkeai-compose-r1/notes/spikes/spike-2-prototype/contracts.ts (locked spike artifact — design rationale)
 * @see src/client/shared/Spaarke.AI.Widgets/src/events/PaneEventTypes.ts (existing PaneEventBus contract)
 */

import type { PaneChannel } from '@spaarke/ai-widgets';

// ---------------------------------------------------------------------------
// R2 FR-29 — Anchored annotations + defined-terms tracking (design.md §8)
// ---------------------------------------------------------------------------
//
// Client mirror of `Sprk.Bff.Api.Models.Ai.Chat.AnchoredAnnotation` /
// `DefinedTerm` (spaarkeai-compose-r2 task 060). Field names are VERBATIM per
// design.md §8's `AnchoredAnnotation` TypeScript declaration.
//
// Path-A deviation note (charter §3.4, design.md §8): AnchoredAnnotation is
// Compose-domain, document-adjacent POSITIONAL UI STATE (like a cursor or a
// fold) — NOT a MemoryItem variant. It is never written via `memory.*`, never
// retrieved by the Context Binder, and never surfaced in the user's memory
// review/delete view. Persisted via the existing Compose session payload (the
// three-tier ChatSession stack the ledger rides) — no new entity.
//
// Persistence: bound to `DocumentId` (document identity), not to a specific
// DOCX version — intended to survive Word handoffs (design.md §8
// "Cross-version persistence").

/**
 * Drift-resistant anchor (content-match + structural hint) locating an
 * {@link AnchoredAnnotation} or a {@link DefinedTerm}'s first usage in the
 * document. Survives document edits better than a raw editor position.
 */
export interface AnchoredAnnotationAnchor {
  /** Content-match pattern (surrounding text) used to re-locate the anchor after edits. */
  textPattern: string;
  /** Structural hint — paragraph index at anchor-creation time (best-effort). */
  paragraphHint: number;
  /** Editor-native span id (TipTap/ProseMirror) — stable for the in-editor session lifetime. */
  spanId: string;
  /**
   * R3 FR-11 (spaarkeai-compose-r3 task 012) — PRIMARY anchor: the `w14:paraId` of the
   * paragraph the anchor lives in, captured from the editor's paraId-carrying node (task 011).
   * Resolution order is paraId-FIRST, then the {@link textPattern}/{@link paragraphHint} fuzzy
   * fallback. Additive + optional: paraId is stable only WITHIN our own load→edit→save round-trip
   * — Word regenerates all paraIds on an external save when tracked changes/comments are present
   * (Open-XML-SDK #925), so an anchor from a Word-touched document carries no paraId and the fuzzy
   * matcher re-anchors it (design §5.2). Absent on legacy anchors created before this field existed.
   * Compose-domain positional UI state (ADR Tension Path A — never written via `memory.*`).
   */
  paraId?: string;
}

/**
 * AI-sourced provenance — the ADR-040 `{bindingId}@t{n}` ledger reference form.
 * References the ledger entry; never duplicates the underlying `SessionOutput`
 * payload as a second source of truth.
 */
export interface AnchoredAnnotationProvenance {
  /** The `sprk_playbookconsumer` Binding id that produced the annotation. */
  bindingId: string;
  /** Addressable ledger key in `{bindingId}@t{n}` form (ADR-040). */
  ledgerRef: string;
}

/**
 * R2 anchored annotation (design.md §8 verbatim shape) — Compose-domain,
 * document-adjacent positional UI state: a comment, insertion/deletion
 * suggestion, or explanation anchored to a position in the open document.
 *
 * Privacy: `body` may carry user- or LLM-generated content (Tier 3 per
 * ADR-015) — same sensitivity tier as `selectionText` / `contentHtml`
 * elsewhere in this file.
 */
export interface AnchoredAnnotation {
  /** Stable annotation id (client-generated). */
  id: string;
  /** Annotation kind (design.md §8 verbatim union). */
  type: 'comment' | 'insertion-suggestion' | 'deletion-suggestion' | 'explanation';
  /** Anchor locating the annotation in the document. */
  anchor: AnchoredAnnotationAnchor;
  /** Annotation body text (Tier 3 — see privacy note above). */
  body: string;
  /** Author display name or identifier (human user, or the producing AI capability). */
  author: string;
  /** ISO-8601 UTC timestamp the annotation was created. */
  timestamp: string;
  /** Who originated the annotation. */
  source: 'human' | 'ai';
  /** AI-sourced annotations carry the producing Binding + ADR-040 ledger ref. */
  provenance?: AnchoredAnnotationProvenance;
}

/**
 * R2 defined-term tracking entry (spec FR-11 `compose-defined-terms`
 * extraction capability) — a term detected/tracked for the session, rendered
 * READ-ONLY in the Context pane (the Context pane is audit-only, never an
 * interactive input surface). Same Path-A deviation note and persistence
 * contract as {@link AnchoredAnnotation}.
 */
export interface DefinedTerm {
  /** The detected term text (e.g. "Confidential Information"). */
  term: string;
  /** The term's definition as stated in the document, when located. */
  definition?: string;
  /** Anchor to the term's first (defining) usage in the document. */
  firstUsageAnchor?: AnchoredAnnotationAnchor;
  /** Human-readable descriptions of usages flagged as inconsistent with the definition. */
  inconsistentUsages?: string[];
  /** Who originated the tracking entry (human-added term vs. AI-extracted). */
  source: 'human' | 'ai';
  /** AI-sourced entries carry the producing Binding + ADR-040 ledger ref. */
  provenance?: AnchoredAnnotationProvenance;
}

/**
 * R2 action-history entry (spaarkeai-compose-r2 FR-33 / task 102) — a read-only projection of one
 * prior ledger action ("prior decision") restored alongside {@link AnchoredAnnotation}s when a
 * document reopen RESUMES its session (design.md §8 cross-version persistence). Client mirror of
 * `Sprk.Bff.Api.Services.Compose.ComposeActionHistoryEntry`; camelCase per the Web serializer.
 * This is a QUERY RESULT projected from the session ledger, never a stored structure — the workspace
 * receives it on the Load response and (in a follow-up UI task) renders it read-only in the Context
 * pane. Identifiers only (Tier 1 safe).
 */
export interface ComposeActionHistoryEntry {
  /** Addressable ledger key `{bindingId}@t{n}` of the underlying output. */
  outputRef: string;
  /** Binding (`sprk_playbookconsumer`) id that produced the output. */
  bindingId: string;
  /** Stable use-case vocabulary id. */
  ucId: string;
  /** Rendering-contract disposition the output was routed under. */
  disposition: string;
  /** 1-based session turn (output ordinal) the action was produced on. */
  turn: number;
  /** Best-effort args summary correlated from a tool-chain entry sharing the turn. */
  args?: string[];
  /** ISO-8601 UTC timestamp the underlying output was written to the ledger. */
  createdAt: string;
  /** True when a later-turn output for the same binding exists (ADR-040 supersession). */
  isSuperseded: boolean;
}

// ---------------------------------------------------------------------------
// R3 FR-08/FR-09 — server pre-parsed `w14:paraId` identity map (design §5)
// ---------------------------------------------------------------------------
//
// Client mirror of `Sprk.Bff.Api.Services.Compose.ParaIdMapEntry` (spaarkeai-
// compose-r3 task 010). The server pre-parses the loaded `.docx`, collects each
// paragraph's existing `w14:paraId` (or mints an OOXML-valid one where absent),
// and projects an ORDERED `paraId → paragraph` map onto the Load response. This
// client carries those ids into the editor as hidden ProseMirror node attributes
// (task 011) so edited paragraphs map back to their original OOXML paragraphs on
// the retained-original delta save (FR-12 / task 020). Field names are camelCase
// per the Web serializer; do NOT fork this shape.
//
// Privacy: identifiers only (Tier 1 safe) — a `w14:paraId` is an opaque 8-hex
// document-structure token, never user content.

/**
 * One entry of the server pre-parse paraId map (design §5, FR-08). `index` is the
 * paragraph's position in document order (matching `body.Descendants<Paragraph>()`
 * on the server, which flattens table-cell + nested-table paragraphs); `paraId`
 * is the 8-hex `w14:paraId` (`ST_LongHexNumber`, `0 < x < 0x80000000`); `isMinted`
 * is true when the server minted the id (the source `.docx` paragraph had none).
 *
 * WS-3/WS-4 fields (ai-advanced-capabilities-agreements-r1 task 011 — client mirror of
 * `Sprk.Bff.Api.Services.Compose.ParaIdMapEntry`'s additive fields, spaarkeai-compose-fidelity-r4.5
 * tasks 031/040): populated ONLY on a Load response built from the projection `Build()` path (the
 * server doc comment: "Only populated on the projection Build() path; the Load-side ParaIdPreParser
 * leaves it null"), so every field below is optional and `undefined`-safe for older callers/fixtures
 * that predate WS-4. `computedNumber`/`listPath` are what `composeCitationResolver.ts` (task 011)
 * reads to resolve a review finding's `sectionRef` ("Section 4.2" / "4.2(b)(iii)" / "Sections 4–7")
 * deterministically to a paraId — see that module for the citation-resolution semantics, mirrored
 * from `Services/Compose/CitationResolver.cs`.
 */
export interface ParaIdMapEntry {
  /** Paragraph position in document order (server `body.Descendants<Paragraph>()` order). */
  index: number;
  /** The 8-hex `w14:paraId` (`ST_LongHexNumber`, `0 < x < 0x80000000`). */
  paraId: string;
  /** True when the server minted this id (source paragraph had no `w14:paraId`). */
  isMinted: boolean;
  /** The exact Word-computed legal number label (e.g. `"4.2"`, `"a)"`, `"•"` for a bullet glyph), or
   *  `undefined` for a non-numbered paragraph / a pre-WS-4 response. */
  computedNumber?: string;
  /** The paragraph's raw `w:ilvl` (0-based numbering level), or `undefined` alongside `computedNumber`. */
  numberingLevel?: number;
  /** The per-level ordinal counter chain (e.g. `[4, 2]` for label `"4.2"`) — the exact matching key
   *  `composeCitationResolver.ts` uses; `undefined` alongside `computedNumber`. */
  listPath?: readonly number[];
  /** The paragraph's style-derived outline level (independent of numbering), or `undefined`. */
  headingLevel?: number;
}

// ---------------------------------------------------------------------------
// Phase-1 mammoth removal — server DOCX→editor projection (design
// notes/design-server-side-docx-html-conversion.md)
// ---------------------------------------------------------------------------
//
// Client mirror of `Sprk.Bff.Api.Services.Compose.ComposeDocxProjection` (via the wire
// `LoadComposeDocumentResponse.projection`). The server's single-walk `ComposeDocxProjectionBuilder`
// assigns each paragraph's `w14:paraId` and emits its editor block from the SAME paragraph instance, so
// the editor mounts `html` DIRECTLY (the paraId extension parses `data-paraid`) instead of running the
// client mammoth convert + position-based `stampParaIds` — eliminating the two-engine drift that caused
// the recurring save-abort bug class.
//
// Privacy: `html` carries document content (Tier 3) — in-memory to the editor render only, never logged.

/** Server DOCX→editor projection status — `success` (fully projected), `partial` (fidelity warnings), `failed` (could not project). */
export type ComposeProjectionStatus = 'success' | 'partial' | 'failed';

/**
 * The server DOCX→editor projection. When present the editor mounts {@link html} directly; when
 * {@link canEdit} is false (or {@link status} is `failed`) the editor fails closed to a read-only /
 * "Open in Word" state rather than mounting a blank editable doc over a non-empty baseline.
 */
export interface ComposeServerProjection {
  /** `success` | `partial` | `failed`. */
  status: ComposeProjectionStatus;
  /** False ⇒ mount read-only / "Open in Word" (fail-closed), never a blank editable doc. */
  canEdit: boolean;
  /** paraId-tagged TipTap HTML (`data-paraid` per block). Tier 3 — never logged. Empty when `status === 'failed'`. */
  html: string;
  /** Machine-readable fidelity warnings — codes + counts only (no document content). */
  warnings: readonly ComposeProjectionWarning[];
  /** Projection contract version (Phase 1: `compose-html-v1`). */
  schemaVersion: string;
}

/** A single projection fidelity warning — a stable `code` and its occurrence `count` (Tier 1 safe). */
export interface ComposeProjectionWarning {
  code: string;
  count: number;
}

// ---------------------------------------------------------------------------
// R3 FR-24 — import round-trip: existing Word revisions projected on Load (design §7)
// ---------------------------------------------------------------------------
//
// Client mirror of `Sprk.Bff.Api.Services.Compose.ImportedRevision` (spaarkeai-compose-r3 task 050) —
// itself a mirror-first projection of the server `RecoveredRevision` shape (kind/id/author/date/text/
// anchorText/paragraphHint) + the E2 `paraId`. On Load the server runs the EXISTING `DocxAnnotationReader`
// on the load-time `.docx` and projects every native `w:ins`/`w:del` (any authorship) here, because the
// mammoth convert (`docxBridge.ts`) FLATTENS those marks to prose. The client renders each as a first-class
// accept/reject-able insertion/deletion mark anchored by `paraId` (primary) with a fuzzy `anchorText` +
// `paragraphHint` fallback for the cross-Word-session case (Word regenerates paraIds on external edits).
// Field names are camelCase per the Web serializer; do NOT fork this shape (reuse `RecoveredRevision`'s
// vocabulary, not a parallel schema).
//
// Privacy: `text` / `anchorText` carry document content (Tier 3) — carried in-memory to the editor render
// only, never on an SSE frame / PaneEventBus payload / log surface (ADR-015). `author` is Word attribution
// (a display name); `id` / `paraId` are opaque identifiers (Tier 1).

/** Native Word tracked-change kind recovered on import — mirrors the server `RecoveredAnnotationKind` (camelCase). */
export type ImportedRevisionKind = 'insertion' | 'deletion';

/**
 * One existing Word revision (`w:ins` / `w:del`) recovered on Load and projected for the editor render
 * (FR-24). `text` is the inserted (or deleted) text itself; `anchorText` is the containing paragraph's
 * settled (non-tracked) text — the fuzzy re-anchor context; `paragraphHint` is the 0-based document-order
 * paragraph index; `paraId` is the E2 `w14:paraId` of that paragraph (the PRIMARY anchor), absent when the
 * server could not resolve one (the client then fuzzy-anchors by `anchorText` + `paragraphHint`).
 */
export interface ImportedRevision {
  /** Tracked-change kind — `insertion` (`w:ins`) or `deletion` (`w:del`). */
  kind: ImportedRevisionKind;
  /** The revision's native OOXML id (`w:ins`/`w:del` `w:id`); may be empty. Tier 1 (opaque id). */
  id: string;
  /** Revision author (Word attribution — a display name). */
  author: string;
  /** ISO-8601 UTC timestamp the revision was authored (`w:date`, normalized to UTC). */
  date: string;
  /** The inserted (or deleted) text itself. Tier 3 (document content). */
  text: string;
  /** The containing paragraph's settled (non-tracked) text — the fuzzy re-anchor context. Tier 3. */
  anchorText: string;
  /** 0-based document-order paragraph index of the containing paragraph (`-1` when unlocated). Tier 1. */
  paragraphHint: number;
  /** PRIMARY anchor — the containing paragraph's E2 `w14:paraId`; absent when unresolved server-side. Tier 1. */
  paraId?: string;
}

// ---------------------------------------------------------------------------
// R3 FR-25 — import round-trip: existing Word comments projected on Load (design §7)
// ---------------------------------------------------------------------------
//
// Client mirror of `Sprk.Bff.Api.Services.Compose.ImportedComment` (spaarkeai-compose-r3 task 051) —
// itself a mirror-first projection of the server `RecoveredComment` shape (id/author/date/commentText/
// anchorText/paragraphHint) + the E2 `paraId`. On Load the server runs the SAME EXISTING
// `DocxAnnotationReader` call that projects `ImportedRevision` above and ALSO projects every native
// `w:comment` here, because the mammoth convert (`docxBridge.ts`) drops comment anchors entirely. The
// client groups same-`anchorText` comments into one `ComposeCommentThreadModel` (first = root, rest =
// flat replies — see `importedComments.ts`) and renders it through the FR-23 `ComposeCommentThread` UI
// (task 044) instead of losing the comment. Field names are camelCase per the Web serializer; do NOT
// fork this shape (reuse `RecoveredComment`'s vocabulary, not a parallel schema).
//
// Privacy: `commentText` / `anchorText` carry document content (Tier 3) — carried in-memory to the
// editor render only, never on an SSE frame / PaneEventBus payload / log surface (ADR-015). `author` is
// Word attribution (a display name); `id` / `paraId` are opaque identifiers (Tier 1).

/**
 * One existing Word comment (`w:comment`) recovered on Load and projected for the editor render (FR-25).
 * `commentText` is the comment's own body; `anchorText` is the document span the comment is ABOUT (what
 * it was left on) — the fuzzy re-anchor context; `paragraphHint` is the 0-based document-order paragraph
 * index; `paraId` is the E2 `w14:paraId` of that paragraph (the PRIMARY anchor), absent when the server
 * could not resolve one (the client then fuzzy-anchors by `anchorText` + `paragraphHint`, mirroring
 * `ImportedRevision`).
 */
export interface ImportedComment {
  /** The comment's native OOXML id (`w:comment` `w:id`); may be empty. Tier 1 (opaque id). */
  id: string;
  /** Comment author (Word attribution — a display name). */
  author: string;
  /** ISO-8601 UTC timestamp the comment was authored (`w:date`, normalized to UTC). */
  date: string;
  /** The comment's own body text. Tier 3 (document content). */
  commentText: string;
  /** The anchored document range's text (what the comment is about) — the fuzzy re-anchor context. Tier 3. */
  anchorText: string;
  /** 0-based document-order paragraph index of the anchor's containing paragraph (`-1` when unlocated). Tier 1. */
  paragraphHint: number;
  /** PRIMARY anchor — the anchor paragraph's E2 `w14:paraId`; absent when unresolved server-side. Tier 1. */
  paraId?: string;
}

// ---------------------------------------------------------------------------
// G1 (FR-01, task 020) — the durable cross-session authored-vs-imported origin marker
// ---------------------------------------------------------------------------
//
// Client mirror of the server `ComposeOrigin` enum (`Sprk.Bff.Api.Services.Compose`), wire-serialized
// via `CamelCaseStringEnumConverter` as `"authored"` | `"imported"`. Persisted on `sprk_document.
// sprk_composeorigin` at create-on-save; returned by both Load (`LoadComposeDocumentResponse.origin`,
// Path A only) and Save (`SaveComposeDocumentResponse.origin`, every save). Routes a REOPENED authored
// document onto the clean renderer/contentModel save path instead of the op-log/tracked path — the
// discriminator this replaces (SPE-id presence) was the exact defect G1 exists to fix; NEVER re-derive
// origin from SPE-id or document content client-side either.
//
// BINDING null-handling contract (mirrors the server `ComposeOrigin` remarks): `origin` is `null`/
// `undefined` for a Path B continuation (no `sprk_document` record yet) OR a legacy pre-existing record
// that predates this field (no backfill). Every consumer MUST treat a missing value as `'imported'` —
// NEVER `state.origin === 'authored'` as the ONLY branch; always compare the positive case.
export type ComposeDocumentOrigin = 'authored' | 'imported';

/**
 * G7 (FR-06, task 022): the Save split-button choice.
 *   - `'version'` (default / primary) — **Save Version**: replace the existing `sprk_document` + SPE item in
 *     place (a transient draft dedups to ONE record via its {@link ComposeDocumentRef.transientKey}).
 *   - `'new'` — **Save New Document**: a deliberate FORK; mint a fresh transient key + force create-on-save so
 *     a brand-new `sprk_document` record is created (the server skips transient-key dedup for this call).
 */
export type ComposeSaveMode = 'version' | 'new';

// ---------------------------------------------------------------------------
// R3 FR-01a — the client content-model save contract (task 027)
// ---------------------------------------------------------------------------
//
// Mirror of the server save DTO `ComposeContentModel` (task 022/026). The client STOPS authoring
// `.docx` bytes: a born-in-editor save sends the full `ComposeContentModel` and the server RENDERS the
// high-fidelity `.docx`; a dirty save of a LOADED doc sends the ID-anchored task-003 operation log
// (`stepOperationInterceptor.ts`) that `ComposeShadowPatchEngine` applies — the R3 paragraph-diff
// contract (`ComposeEditedParagraph[]`) this section originally also mirrored was retired by tasks
// 023/032. Field names are camelCase; the BFF deserializes case-insensitively and `kind`/`alignment`
// map to the server enums (string values).
//
// Privacy: `text`/`runs[].text` carry document content (Tier 3) — carried in-memory to the Save request
// only, never on an SSE frame / PaneEventBus payload / log surface (ADR-015).

/**
 * C2 fix (UAT 2026-07-20): one entry of the ordered load-time paraId map the save sends so the server
 * can stamp MINTED ids physically onto the retained-original baseline's id-less paragraphs before the
 * synthesizer resolves (mirror of the server `Sprk.Bff.Api.Services.Compose.ComposeBaselineParaId`).
 * Built from the LOAD-TIME snapshot (document order), so `text` is the BASELINE (reject-state) text —
 * the server's verification key that prevents stamping an id onto the wrong paragraph. Tier 3.
 */
export interface ComposeBaselineParaId {
  /** Zero-based document-order position of this paragraph. */
  index: number;
  /** The editor's `w14:paraId` for this paragraph (8-hex). */
  paraId: string;
  /** The paragraph's LOAD-TIME reject-state text (verification key). Tier 3 (document content). */
  text: string;
}

/** Block kind — mirrors the server `ComposeBlockKind` (string enum). */
export type ComposeBlockKind = 'Paragraph' | 'Heading' | 'ListItem' | 'Table';

/** Paragraph alignment — mirrors the server `ComposeParagraphAlignment` (string enum). */
export type ComposeAlignment = 'Default' | 'Left' | 'Center' | 'Right' | 'Justify';

/** A tracked-change identity (server task 025 — mirrors the server `ComposeRevision`): the WHO/WHEN of a
 * `w:ins`/`w:del` revision. The revision `w:id` is deliberately NOT here — the server always mints it. */
export interface ComposeRevisionFact {
  kind: 'Inserted' | 'Deleted';
  author?: string;
  /** Revision timestamp as authored (`xsd:dateTime`), raw. */
  date?: string;
}

/** A tracked FORMATTING-change record (server task 025 — mirrors the server `ComposeFormatChange`):
 * `w:pPrChange` / `w:rPrChange` identity + the previous properties as opaque server-set XML (SDK-parse
 * validated server-side; never inspect or edit it client-side). */
export interface ComposeFormatChangeFact {
  author?: string;
  date?: string;
  previousPropertiesXml?: string;
}

/** One inline run — a span of text with optional formatting (mirrors the server `ComposeInlineRun`). */
export interface ComposeInlineRun {
  /** Run text (Tier 3 — document content). */
  text: string;
  bold?: boolean;
  italic?: boolean;
  underline?: boolean;
  /** Server task 023: this run IS a manual page break (`w:br w:type="page"`); every other field is
   * ignored when true. Server-set by the docx→model projection; preserve untouched on re-post. */
  isPageBreak?: boolean;

  /**
   * Task 046 (r8): this run IS a SOFT line break (`w:br` with no type). Same marker-run contract as
   * {@link isPageBreak} — when true every other field on the run is ignored — and mutually exclusive
   * with it. The editor carries these as TipTap `hardBreak` nodes; before this field existed they were
   * dropped from every edited paragraph because the model had nowhere to put them.
   */
  isLineBreak?: boolean;

  /**
   * Task 048 (r8): this run IS a tab (`w:tab`). Marker-run contract for {@link text}, but — unlike the
   * break markers — run PROPERTIES still apply server-side (an underlined tab is the fill-in leader on a
   * signature block). The editor carries these as `composeInlineAtom` nodes of kind `tab`.
   */
  isTab?: boolean;

  /**
   * Task 048 (r8): this run IS a symbol-font glyph (`w:sym`). Carries the font + code point VERBATIM, not
   * the glyph the reader resolved for display — re-authoring the resolved look-alike would turn a
   * Symbol-font § into a different character, and an unresolvable one into the U+FFFD placeholder that
   * exists only to be honest on screen. Same marker/property contract as {@link isTab}.
   */
  symbol?: { font: string; charCode: string };

  /**
   * Task 049 (server) / task 057 (client, r8): this run IS a Word FIELD — `w:fldSimple`, or the
   * `w:fldChar` begin/instrText/separate/result/end run sequence. Same marker/property contract as
   * {@link isTab}: {@link text} is empty and the run's other content fields are ignored.
   *
   * The INSTRUCTION is the field's identity; `cachedResult` is only what Word last displayed. Carrying
   * both means the save changes nothing on screen while the construct stays a field — before this,
   * editing a paragraph replaced `{ REF _Ref_Confidentiality \r \h }` with the literal characters `4`,
   * and the cross-reference went on claiming "Section 4" forever after the agreement renumbered.
   *
   * `complex` records which FORM the document used (`true` = the `w:fldChar` run sequence) so the
   * renderer reproduces it rather than normalising; `locked` (`w:fldLock`) and `dirty` (`w:dirty`) are
   * the author's own instructions about when the field may update — dropping `locked` would silently
   * convert a deliberately frozen field into a live one.
   *
   * Set by the server projection AND, since task 057, by the client mapper from a `field`
   * `composeInlineAtom`'s payload attributes. The client NEVER invents one: an atom that arrived without
   * `data-field-instr` is a field the server said it could not reproduce (nested, or with no recoverable
   * instruction), and it produces no field run at all.
   */
  field?: { instruction: string; cachedResult: string; complex: boolean; locked: boolean; dirty: boolean };

  /** Server task 024: this run IS a comment range anchor (`Start` → `w:commentRangeStart`; `End` →
   * `w:commentRangeEnd` + the folded `w:commentReference` run); every other field is ignored when set.
   * Server-set; preserve untouched on re-post. */
  commentAnchor?: { kind: 'Start' | 'End'; id: number };
  /** Server task 025: the tracked revision this run belongs to (`w:ins`/`w:del` — pending-deleted text is
   * carried as ordinary `text` and re-authored as `w:delText`). Server-set; preserve untouched on
   * re-post — dropping it silently SETTLES the redline (data loss for a legal document). */
  revision?: ComposeRevisionFact;
  /** Server task 025: a tracked run-formatting change (`w:rPrChange`). Server-set; preserve untouched. */
  formatChange?: ComposeFormatChangeFact;
  /** Mirrors server `ComposeInlineRun.Href` (G5, task 033) — the hyperlink target this run is wrapped
   * in. Set by the server projection for imported docs AND by the client mapper from the TipTap `link`
   * mark; the renderer wraps the run in `w:hyperlink`. */
  href?: string;
}

/** A table cell — nested block content (mirrors the server `ComposeTableCell`).
 *
 * The optional structural-fact fields (server task 022 — `gridSpan`, `vMerge`, `width`,
 * `verticalAlignment`) are SERVER-set by the docx→model projection for imported documents; the client
 * mapper never sets them. Preserve untouched on edit-and-repost. */
export interface ComposeTableCell {
  blocks: ComposeContentBlock[];
  isHeader?: boolean;
  gridSpan?: number;
  vMerge?: 'None' | 'Restart' | 'Continue';
  width?: ComposeTableWidth;
  verticalAlignment?: 'top' | 'center' | 'bottom';
}

/** A table row (mirrors the server `ComposeTableRow`). `repeatAsHeaderRow` = `w:trPr/w:tblHeader`
 * (row repeats at the top of every page — server task 022; distinct from the cosmetic cell `isHeader`). */
export interface ComposeTableRow {
  cells: ComposeTableCell[];
  repeatAsHeaderRow?: boolean;
}

/** A native table (mirrors the server `ComposeTable`).
 *
 * The optional structural-fact fields (server task 022) are SERVER-set by the docx→model projection for
 * imported documents: style identity, width, borders (tri-state: absent = born-in-editor renderer chrome;
 * present-but-all-edges-omitted = borderless), explicit grid widths, and `tblLook` hex. `borders` is ALSO
 * the mode discriminator: `styleId`/`width`/`lookHex` are honored only when `borders` is present. The
 * client mapper never sets any of these; preserve untouched on edit-and-repost (like `numId`, dropping
 * them regresses imported-table fidelity — mapper preservation is the 010/012 cutover's obligation). */
export interface ComposeTable {
  rows: ComposeTableRow[];
  styleId?: string;
  width?: ComposeTableWidth;
  borders?: ComposeTableBorders;
  gridColumnWidthsTwips?: string[];
  lookHex?: string;
}

/** A table/cell width (`w:tblW` / `w:tcW`): OOXML `ST_TblWidth` type + raw numeric string (server task 022). */
export interface ComposeTableWidth {
  type: 'auto' | 'dxa' | 'pct' | 'nil';
  value: string;
}

/** The six table border edges (each omitted edge is not emitted; all-omitted = borderless — server task 022). */
export interface ComposeTableBorders {
  top?: ComposeTableBorderEdge;
  left?: ComposeTableBorderEdge;
  bottom?: ComposeTableBorderEdge;
  right?: ComposeTableBorderEdge;
  insideHorizontal?: ComposeTableBorderEdge;
  insideVertical?: ComposeTableBorderEdge;
}

/** One border edge: OOXML `ST_Border` name + size (eighths of a point) + color (hex or `auto`). */
export interface ComposeTableBorderEdge {
  val: string;
  size?: number;
  color?: string;
}

/**
 * One content-model block (mirrors the server `ComposeBlock`). Active fields depend on `kind`:
 * `runs`/`alignment` for Paragraph/Heading/ListItem; `level` for Heading (1-6) and ListItem (nesting
 * depth); `ordered`/`startsNewList` for ListItem; `table` for Table. Each block carries its `paraId`
 * (client-minted; the server mints one where absent).
 */
export interface ComposeContentBlock {
  kind: ComposeBlockKind;
  paraId?: string;
  level?: number;
  ordered?: boolean;
  startsNewList?: boolean;
  /**
   * ListItem only (server task 021): the SOURCE document's numbering-instance identity (`w:numId`),
   * captured by the SERVER-side docx→model projection for imported documents. The client mapper never
   * sets this (born-in-editor items use `startsNewList`); when a server-supplied model is edited and
   * re-posted, preserve the value untouched — the renderer keys list identity/continuity on it.
   */
  numId?: number;
  runs?: ComposeInlineRun[];
  alignment?: ComposeAlignment;
  table?: ComposeTable;
  /** Server task 023: `w:pPr/w:pageBreakBefore` — the paragraph starts on a new page. Server-set by the
   * docx→model projection; preserve untouched on re-post. */
  pageBreakBefore?: boolean;
  /** Server task 025: a tracked revision on this paragraph's MARK (`w:pPr/w:rPr/w:ins|w:del` —
   * `Deleted` = accepting merges this paragraph with the next). Server-set; preserve untouched. */
  markRevision?: ComposeRevisionFact;
  /** Server task 025: a tracked paragraph-formatting change (`w:pPrChange`). Server-set; preserve
   * untouched. */
  propertiesChange?: ComposeFormatChangeFact;
}

/**
 * The paraId-keyed content model for a BORN-IN-EDITOR save (FR-01a) — the authoring source the server
 * renders into a high-fidelity `.docx` (styles + style-linked multi-level numbering + tables + minted
 * paraId). Mirrors the server `ComposeContentModel`.
 */
export interface ComposeContentModel {
  blocks: ComposeContentBlock[];
  /** Server task 024: the document's comments (`word/comments.xml` projection) — ids match the body's
   * `commentAnchor` markers. Server-set; preserve untouched on re-post (in carrier mode the source
   * comments part is authoritative; this list re-authors the part only for blank-package renders). */
  comments?: ComposeComment[];
}

/** One document comment (mirrors the server `ComposeComment` — server task 024). */
export interface ComposeComment {
  id: number;
  author?: string;
  initials?: string;
  /** ISO-8601 timestamp as authored. */
  date?: string;
  /** Plain text (paragraphs joined by `\n`). */
  text?: string;
}

// ---------------------------------------------------------------------------
// Shared types — pointers, not entities
// ---------------------------------------------------------------------------

/**
 * Stable pointer to a document open in Compose.
 *
 * SPE drive-item id is the canonical pointer because it works for both
 * `sprk_document`-bound docs AND ephemeral docs (Path B per design.md §8).
 * Once an ephemeral doc is promoted to a Document on first Save, the
 * `sprkDocumentId` field is also populated — but `speDriveItemId` remains
 * the identity field for session/session-bus correlation.
 *
 * Privacy: identifier only (Tier 1 safe). Not a user-content surface.
 */
export interface ComposeDocumentRef {
  /** SPE drive-item id (always present). Canonical identity. */
  speDriveItemId: string;
  /** Dataverse `sprk_documentid` (present after first-Save promotion). */
  sprkDocumentId?: string;
  /** Optional human-readable file name for UI labelling. */
  fileName?: string;
  /** SPE container id (multi-tenant scoping). */
  containerId?: string;
  /**
   * SPE drive id the document lives in. Populated from the save response after a create-on-save
   * (the born-in-editor doc lands in the BU container's drive, which the host's `driveId` prop does
   * NOT identify). Used by the replace-path save + baseline re-fetch so a SECOND save of a
   * born-in-editor doc resolves its baseline (UAT 2026-07-19 P2).
   */
  driveId?: string;
  /**
   * G7 (FR-06, task 022): the client-minted stable transient-draft key (`crypto.randomUUID()`,
   * {@link mintTransientKey}). Set ONCE when a TRANSIENT draft is mounted (Browse / assistant-upload /
   * AI-draft seed / blank / template — every `mountTransient` / `mountDraftHtml` door) and sent on every
   * create-on-save so repeated calls dedup to ONE `sprk_document` record via the server
   * `sprk_composetransientkey_uk` alt-key instead of minting duplicates (the 8-duplicate defect).
   * Undefined for a loaded/promoted document (it already has a real `speDriveItemId`) and for older
   * mounts that predate G7 (server then skips dedup — unchanged behavior).
   */
  transientKey?: string;
  /**
   * FR-07(b) (spaarkeai-compose-r7, task 010): the **non-rotating logical document id** for an
   * unsaved Compose document. Distinct from {@link transientKey} (a per-mount server-dedup key that
   * is minted fresh at every door and is `undefined` for loaded/promoted docs): `composeLogicalId`
   * is minted ONCE per logical document, persisted to client storage (the list of a tab's drafts,
   * `composeIdentity.ts`), and **rehydrated on re-mount/reload** so the same document keeps one
   * identity. It is the SHARED key for the FR-03 draft-recovery store (task 040) and the FR-07
   * client dedup path (task 011).
   *
   * Consume it via {@link getComposeLogicalIdentity} — NEVER read this field directly for identity
   * (the accessor implements the `sprkDocumentId ?? speDriveItemId ?? composeLogicalId` derivation
   * and guards the `speDriveItemId: ''` transient sentinel). Undefined for a document that already
   * has a real `speDriveItemId`/`sprkDocumentId` (identity comes from those). Client-only — this id
   * NEVER reaches the server save/version contract (ADR-049 unchanged; NFR-03).
   */
  composeLogicalId?: string;
}

/**
 * FR-07(b) (task 010): the single identity accessor for a Compose document. Returns the first
 * non-empty of `sprkDocumentId`, `speDriveItemId`, `composeLogicalId` — guarding the `''`
 * transient sentinel that {@link ComposeDocumentRef.speDriveItemId} carries on transient/draft
 * mounts (a bare `??` would wrongly yield `''`). This is the canonical dedup + draft-store key
 * consumed by FR-03 (task 040) and FR-07 client dedup (task 011); do NOT derive identity any
 * other way.
 */
export function getComposeLogicalIdentity(
  ref: Pick<ComposeDocumentRef, 'sprkDocumentId' | 'speDriveItemId' | 'composeLogicalId'> | null | undefined
): string | undefined {
  if (!ref) return undefined;
  const nonEmpty = (v: string | undefined): string | undefined => (v && v.length > 0 ? v : undefined);
  return nonEmpty(ref.sprkDocumentId) ?? nonEmpty(ref.speDriveItemId) ?? nonEmpty(ref.composeLogicalId);
}

/**
 * Pointer to a chat-session UPLOADED file whose original bytes the BFF retained
 * (ITenantCache `doc-upload-binary`, from the chat upload pipeline). Distinct from
 * {@link ComposeDocumentRef} because an uploaded file has NO SPE drive-item pointer and
 * NO `sprk_document` record yet — it mounts into the editor as a TRANSIENT working draft
 * (spaarkeai-compose-r2 FR-03 / task 012). The document record is created only on first
 * Save (create-on-save, FR-05 / task 013).
 *
 * The workspace fetches the bytes via `POST /api/compose/upload` with `{ sessionId,
 * documentId: sessionFileId }` and routes the base64-decoded content into the editor's
 * `docxBytes` mount seam.
 *
 * Privacy: identifiers only (Tier 1 safe).
 */
export interface ComposeUploadRef {
  /** The chat session id the file was uploaded into (keys the retained-bytes cache). */
  sessionId: string;
  /** The uploaded file's session-scoped id (the `documentId` from the upload 202). */
  sessionFileId: string;
  /** Optional human-readable file name for UI labelling (else resolved from the upload response). */
  fileName?: string;
}

/**
 * FR-15 formatted AI insertions (task 032, client-only per §6.5 Path B amendment) — documentation
 * pointer, not a type. `ComposeDraftPayload.new_text` (the single-edit AI-suggestion payload) is
 * defined in `../widgets/ComposeEditor.tsx` (NOT in this file — `compose-contracts.ts` mirrors the
 * three-pane coordination + workspace-event contracts; `ComposeDraftPayload` lives with the editor
 * that materializes it, per task 030's grep-verified residual note). Recorded here because this file
 * is the project's canonical "wire contract" home and the task-032 POML named this file.
 *
 * `new_text` (and the DEF-11 `ComposeDraftEdit.new_text`) MAY carry a lightweight, SANITIZED inline
 * markup subset — bare `<strong>`/`<b>`, `<em>`/`<i>`, `<u>` open/close tags, no attributes — which
 * `buildInsertionHtml` (`../widgets/hooks/usePendingRedline.ts`) parses into the corresponding
 * bold/italic/underline StarterKit (MIT) marks so an AI-*inserted* redline renders formatted instead
 * of flattening to plain text. This is CLIENT-parsed only: no server `ComposeDraftPayload` record
 * change (the compose ledger payload ships opaque end-to-end — see
 * `docs/architecture/COMPOSE-REDLINE-DERIVED-VIEWS.md`). A plain string `new_text` (no markup) still
 * round-trips unchanged (backward compatible). Any markup outside the whitelist (`<script>`, `<a
 * href>`, an allowed tag name carrying an attribute, unknown tags) is sanitized to inert literal text
 * — see `sanitizeInlineMarkup` in `usePendingRedline.ts` for the allow-list + security rationale.
 */

/**
 * Pointer to an AI-DRAFTED full document to SEED the editor with (spaarkeai-compose-r2 DEF-08).
 * Distinct from {@link ComposeDocumentRef} (a stored SPE document) and {@link ComposeUploadRef}
 * (a retained upload): a draft seed carries the drafted document BODY (as semantic HTML), which
 * mounts into the editor as a TRANSIENT working draft (create-on-save on first Save — the same
 * lifecycle as an upload mount). No SPE pointer, no `sprk_document` record until Save.
 *
 * Two provenance shapes (mutually exclusive):
 *  - **Part A (server-resolved)**: `{ ledgerRef, sessionId }` — the addressable `{bindingId}@t{n}`
 *    key of a `compose`-disposition full-document output (a `compose-draft-document` capability
 *    result) in the session ledger. The workspace resolves the body via
 *    `GET /api/ai/chat/sessions/{sessionId}/compose-outputs` (ADR-040 render-follows-store; the
 *    seed frame carries an identifier, never content — ADR-015).
 *  - **Part B (client-direct)**: `{ html }` — the drafted body supplied inline by the client
 *    ("Open in Compose" per-message affordance). Bypasses the ledger fetch.
 *
 * Privacy: `ledgerRef`/`sessionId` are identifiers (Tier 1 safe). `html` is Tier-3 draft content —
 * carried client-side only (never on an SSE frame / PaneEventBus payload; ADR-015).
 */
export interface ComposeDraftSeedRef {
  /** Part A: the `{bindingId}@t{n}` ledger key of the full-document compose output to seed from. */
  ledgerRef?: string;
  /** Part A: the chat session id to resolve the ledger output from (GET compose-outputs). */
  sessionId?: string;
  /** Part B: the drafted document body as semantic HTML, supplied inline (client-direct). */
  html?: string;
  /** Optional human-readable file name for the transient draft (UI labelling / Save default). */
  fileName?: string;
}

/**
 * Editor selection span — anchors a region of the open document.
 *
 * Per design.md §14 row 2: this is TRANSIENT payload-only state. Subscribers
 * consume and discard. The selection is NOT persisted on the ChatSession.
 *
 * Privacy: `selectionText` is user-content (Tier 3). Subscribers that bridge
 * to LLM prompts MAY include it. Subscribers that bridge to telemetry MUST
 * strip it (mirror the rule on `workspace.user_selection.selectionText`
 * declared in PaneEventTypes.ts).
 */
export interface ComposeSelection {
  /** ProseMirror "from" position (inclusive, character index in TipTap doc). */
  from: number;
  /** ProseMirror "to" position (exclusive). */
  to: number;
  /**
   * The selected text payload.
   *
   * **CAP: ≤2000 characters.** Mirrors design.md FR-20 selection-span sizing
   * (R2 Explain/Replace actions need ≥1 clause; legal clauses are typically
   * <500 chars but defensively allow 2000). Dispatchers MUST truncate at
   * source. Subscribers SHOULD assert and discard oversized payloads.
   *
   * **Tier 3 only** per ADR-015. Subscribers bridging to telemetry strip
   * this field before logging. Subscribers bridging to LLM prompts include
   * it (that is the design intent).
   */
  selectionText: string;
  /**
   * Short human-readable context label (e.g. "Heading 2", "Clause 3.4",
   * "Table cell"). Optional; emitters supply when ProseMirror node-type
   * narrowing is cheap. Subscribers use for chip preview labelling.
   *
   * Tier 1 safe (configuration metadata).
   */
  contextLabel?: string;
}

// ---------------------------------------------------------------------------
// Flow 1 — Workspace → Context (R1 WIRED)
// ---------------------------------------------------------------------------

/**
 * Flow 1: Workspace → Context. User selects a clause in the Compose editor;
 * the Context pane surfaces matching precedent, playbook entries, prior
 * negotiation history.
 *
 * Channel: `context` (additive discriminant `compose_selection_changed`).
 * Producer: Compose editor surface (ComposeEditor.tsx; ComposeWorkspace.tsx
 *           in R1). Dispatches on TipTap selection-change debounce.
 * Consumer (R1): stub — Context pane subscribes, logs payload, no UI change.
 * Consumer (R2): Context pane drives precedent/playbook/history lookup.
 *
 * Dispatcher contract:
 *   dispatch('context', { type: 'compose_selection_changed', documentRef, selection, sessionId, timestamp });
 *
 * Subscriber contract (R2):
 *   - Narrow on event.type === 'compose_selection_changed'
 *   - Fetch precedent matches via existing precedent lookup service
 *   - Update Context pane right-rail list
 *
 * Frequency: debounced per editor selection-change (target: 250ms debounce
 * to avoid spamming during text drag).
 *
 * @binding spec.md FR-20 · design.md §5 flow #1 · Spike #2 §3 flow 1
 */
export interface ComposeWorkspaceToContextFlow {
  /** Always 'compose_selection_changed' — additive discriminant on `context` channel. */
  type: 'compose_selection_changed';

  /** Document pointer (Tier 1 safe). */
  documentRef: ComposeDocumentRef;

  /** Selection payload (Tier 3 — user-content via `selectionText`). */
  selection: ComposeSelection;

  /**
   * ChatSession id correlating this flow to the active Compose session
   * (existing ChatSession infrastructure per design.md §6).
   * Tier 1 safe (deterministic identifier).
   */
  sessionId: string;

  /**
   * ISO-8601 UTC timestamp at which the selection event fired.
   * Tier 1 safe (metadata).
   */
  timestamp: string;
}

// ---------------------------------------------------------------------------
// Flow 2 — Workspace → Assistant (R1 WIRED)
// ---------------------------------------------------------------------------

/**
 * Flow 2: Workspace → Assistant. User selects text; Assistant offers
 * playbook actions ("Explain / Replace with standard / Compare / Draft
 * alternative") via the JPS `compose-selection` scope.
 *
 * Channel: `conversation` (additive discriminant `compose_selection_offer`).
 * Producer: Compose editor surface — emits when selection settles (debounce)
 *           AND the selection meets a minimum-size threshold (e.g. ≥10 chars).
 * Consumer (R1): ConversationPane subscribes, logs payload, no UI change
 *                beyond a chip preview (matching existing selection_changed
 *                behaviour on `workspace` channel).
 * Consumer (R2): ConversationPane renders action menu (Explain / Replace /
 *                Compare / Draft alternative) bound to JPS scope inputs.
 *                Action invocation routes through `POST /api/compose/action/
 *                {consumerType}` per design.md §12 + FR-21.
 *
 * Dispatcher contract:
 *   dispatch('conversation', { type: 'compose_selection_offer', documentRef, selection, jpsScope, sessionId, timestamp });
 *
 * Why this is on `conversation` channel (not `workspace`):
 *  - The existing `workspace.selection_changed` already exists for chip
 *    preview routing. Compose's flow goes deeper: it announces availability
 *    of JPS-scope-compatible inputs for AI action dispatch. ConversationPane
 *    is the natural primary subscriber.
 *  - This is additive: `conversation.compose_selection_offer` does NOT
 *    replace `workspace.selection_changed`; both fire (the chip preview
 *    flow runs in parallel via existing mechanism).
 *
 * @binding spec.md FR-20 · design.md §5 flow #2 · Spike #2 §3 flow 2
 */
export interface ComposeWorkspaceToAssistantFlow {
  /** Always 'compose_selection_offer' — additive on `conversation` channel. */
  type: 'compose_selection_offer';

  /** Document pointer (Tier 1 safe). */
  documentRef: ComposeDocumentRef;

  /** Selection payload (Tier 3 — `selectionText` is user-content). */
  selection: ComposeSelection;

  /**
   * JPS scope name binding this offer to a registered scope.
   *
   * R1 value: always `'compose-selection'`.
   * R2+ may add more scopes (e.g. `'compose-clause-explain'`).
   *
   * The Assistant uses this to look up which playbook actions are valid
   * for this selection context. The BFF endpoint POST
   * `/api/compose/action/{consumerType}` resolves via
   * `IConsumerRoutingService.ResolveAsync(consumerType, jpsScope, ...)`
   * (refined ADR-013 facade — NOT direct AI internals).
   *
   * Tier 1 safe (configuration identifier).
   */
  jpsScope: 'compose-selection';

  /** ChatSession id. Tier 1 safe. */
  sessionId: string;

  /** ISO-8601 UTC timestamp. Tier 1 safe. */
  timestamp: string;
}

// ---------------------------------------------------------------------------
// Flow 3 — Context → Workspace (CONTRACT-ONLY in R1; stub receiver)
// ---------------------------------------------------------------------------

/**
 * Flow 3: Context → Workspace. User drags a precedent clause from Context
 * pane; it drops into the editor at cursor position.
 *
 * Channel: `workspace` (additive discriminant `compose_context_insert`).
 * Producer (R2): Context pane drag/drop handler.
 * Consumer (R1): Compose editor subscribes, logs payload (NO insertion).
 * Consumer (R2): Compose editor inserts content at cursor with
 *                provenance trail.
 *
 * R1 status: contract defined, stub receiver. The shape must be locked
 * even though the runtime is deferred to R2 — otherwise R2 retrofits
 * break Compose's editor.
 *
 * Privacy: `contentHtml` carries clause text (Tier 3 — same status as
 * selection payload).
 *
 * @binding spec.md FR-20 · design.md §5 flow #3 · Spike #2 §3 flow 3
 */
export interface ComposeContextToWorkspaceFlow {
  /** Always 'compose_context_insert' — additive on `workspace` channel. */
  type: 'compose_context_insert';

  /** Target document. Tier 1 safe. */
  documentRef: ComposeDocumentRef;

  /**
   * Source identifier — the precedent / playbook clause being inserted.
   * Stable ID from the precedent / clause-library system (TBD which
   * Dataverse entity in R2). Tier 1 safe.
   */
  sourceClauseId: string;

  /**
   * The content payload to insert into the editor.
   *
   * **Format**: serialized HTML or ProseMirror JSON. Final shape is a
   * Spike #1 outcome (TipTap OOB roundtrip determines DOCX↔ProseMirror
   * canonical form). Receivers narrow on a `format` discriminant at
   * runtime.
   *
   * **CAP**: ≤32 KB serialized (typical clauses are <2 KB; defensive
   * upper bound for full templates).
   *
   * Tier 3 (carries clause text content).
   */
  contentHtml: string;

  /**
   * Format hint for the content payload. R1 contract supports both;
   * R2 narrows per Spike #1 outcome.
   *
   * - `'html'` — raw HTML markup string
   * - `'prosemirror-json'` — ProseMirror document JSON serialization
   *
   * Tier 1 safe (enum-like configuration).
   */
  format: 'html' | 'prosemirror-json';

  /**
   * Target insertion position in the editor. Optional — if absent,
   * receiver uses current cursor position.
   *
   * Tier 1 safe (numeric position).
   */
  insertAt?: number;

  /** ChatSession id. Tier 1 safe. */
  sessionId: string;

  /** ISO-8601 UTC timestamp. Tier 1 safe. */
  timestamp: string;
}

// ---------------------------------------------------------------------------
// Flow 4 — Context → Assistant (CONTRACT-ONLY in R1; stub receiver)
// ---------------------------------------------------------------------------

/**
 * Flow 4: Context → Assistant. User says "Use this precedent" on a Context
 * pane entry; Assistant takes it as a tool input for the next action.
 *
 * Channel: `conversation` (additive discriminant `compose_context_offer`).
 * Producer (R2): Context pane action handler.
 * Consumer (R1): ConversationPane subscribes, logs payload (no UI change).
 * Consumer (R2): ConversationPane stages the precedent as a JPS scope
 *                input for the next playbook invocation.
 *
 * R1 status: contract defined, stub receiver. Locking the shape now
 * prevents R2 retrofit churn.
 *
 * Privacy: `contentHtml` carries clause text (Tier 3).
 *
 * @binding spec.md FR-20 · design.md §5 flow #4 · Spike #2 §3 flow 4
 */
export interface ComposeContextToAssistantFlow {
  /** Always 'compose_context_offer' — additive on `conversation` channel. */
  type: 'compose_context_offer';

  /** Active document for context (informational; receiver may use). */
  documentRef: ComposeDocumentRef;

  /** Source precedent / clause id. Tier 1 safe. */
  sourceClauseId: string;

  /**
   * Content payload to offer as scope input. Same format + cap as Flow 3.
   * Tier 3 (carries clause text content).
   */
  contentHtml: string;

  /**
   * JPS scope name to which this offer binds.
   *
   * R1 value: always `'compose-document'` (whole-doc scope — receiver
   * treats the precedent as document-level input). R2 may add narrower
   * scopes.
   *
   * Tier 1 safe.
   */
  jpsScope: 'compose-document';

  /** ChatSession id. Tier 1 safe. */
  sessionId: string;

  /** ISO-8601 UTC timestamp. Tier 1 safe. */
  timestamp: string;
}

// ---------------------------------------------------------------------------
// Flow 5 — Assistant → Workspace (R1 WIRED with manual-confirm gate)
// ---------------------------------------------------------------------------

/**
 * Flow 5: Assistant → Workspace. Assistant drafts text (output of a JPS
 * playbook action like Draft Alternative); the draft inserts into the
 * editor at cursor with a provenance trail.
 *
 * Channel: `workspace` (additive discriminant `compose_assistant_insert`).
 * Producer: ConversationPane after a playbook action completes (R1 smoke
 *           test triggers via `compose-summarize` but does NOT auto-insert
 *           — summary lands in Assistant pane; Flow 5 is for R2 actions
 *           like Draft Alternative that DO insert).
 * Consumer (R1): ComposeEditor subscribes, logs payload + on user confirm
 *                inserts via TipTap commands. The "user confirm" step is
 *                R1 (avoids auto-injection UX risk pre-actions); the
 *                automatic-insertion variant is R2.
 * Consumer (R2): same path, but with auto-insertion + provenance badge.
 *
 * R1 runtime: Flow 5 is wired with stub receiver that LOGS but does NOT
 * insert. The smoke test for actual insertion is R2.
 *
 * Privacy: `contentHtml` carries LLM-generated draft text (Tier 3 — same
 * sensitivity tier as user content; LLM outputs can echo input).
 *
 * @binding spec.md FR-20 · design.md §5 flow #5 · Spike #2 §3 flow 5
 */
export interface ComposeAssistantToWorkspaceFlow {
  /** Always 'compose_assistant_insert' — additive on `workspace` channel. */
  type: 'compose_assistant_insert';

  /** Target document. Tier 1 safe. */
  documentRef: ComposeDocumentRef;

  /**
   * Identifier of the playbook node / action that produced this draft.
   *
   * Format: stable node key (matches `nodeId` on the existing
   * `context.playbook_node_completed` trace event). Receiver uses to
   * render provenance badge ("From playbook X, node Y").
   *
   * Tier 1 safe.
   */
  sourceNodeId: string;

  /**
   * Identifier of the playbook (R1 = Document Summary playbook id
   * `47686eb1-9916-f111-8343-7c1e520aa4df` for the smoke test).
   *
   * Tier 1 safe.
   */
  sourcePlaybookId: string;

  /**
   * Draft content payload to insert. Same format + cap as Flow 3.
   * Tier 3 (LLM-generated content).
   */
  contentHtml: string;

  /**
   * Format hint. Same enum as Flow 3.
   * Tier 1 safe.
   */
  format: 'html' | 'prosemirror-json';

  /**
   * Insertion mode signal.
   *
   * - `'replace-selection'` — replace currently-selected range
   * - `'insert-at-cursor'`  — insert at current cursor position
   * - `'append'`            — append to end of document
   *
   * Receiver chooses based on action semantics; emitters supply this so
   * different playbook node types can drive different insertion behaviour.
   * Tier 1 safe.
   */
  insertMode: 'replace-selection' | 'insert-at-cursor' | 'append';

  /**
   * If true, R2 auto-inserts; if false, R1+R2 require user-confirm.
   * R1 stub receiver ignores this flag (logs only).
   * R1 DEFAULT (per Spike #2 §10.3 binding item): `true` — avoids
   * auto-injection UX risk pre-R2 actions.
   * Tier 1 safe.
   */
  requireUserConfirm: boolean;

  /** ChatSession id. Tier 1 safe. */
  sessionId: string;

  /** ISO-8601 UTC timestamp. Tier 1 safe. */
  timestamp: string;

  /**
   * FR-04 render-follows-store reference (spaarkeai-compose-r2 task 016).
   *
   * When present, this is the addressable ledger key `{bindingId}@t{n}` of the
   * STORED `compose`-disposition SessionOutput the workspace must materialize
   * FROM (ADR-040: the durable ledger entry is the source of truth, never the
   * event payload — that is what makes the drafted content refresh-durable).
   * ComposeWorkspace re-reads the stored output via the session-ledger read
   * endpoint (`GET /api/ai/chat/sessions/{id}/compose-outputs`) and inserts it
   * via `ComposeEditorHandle.materializeComposeDraft`.
   *
   * When ABSENT, this is a legacy Flow-5 event and the workspace keeps the R1
   * manual-confirm staging path (the `contentHtml` payload above). The dispatch
   * bridge (the compose SSE frame → Flow-5 hand-off) populates this from the
   * `ledger_ref` on the `ComposeDispositionFrame`.
   *
   * Tier 1 safe (an addressable identifier, not content).
   */
  ledgerRef?: string;
}

// ---------------------------------------------------------------------------
// Flow 6 — Assistant → Context (CONTRACT-ONLY in R1; stub receiver)
// ---------------------------------------------------------------------------

/**
 * Flow 6: Assistant → Context. Assistant produces a derived insight
 * (extracted entity, identified risk, summary statement); the insight
 * persists to matter knowledge graph via Context pane.
 *
 * Channel: `context` (additive discriminant `compose_assistant_insight`).
 * Producer (R2): ConversationPane / orchestrator after a JPS action
 *                yields an insight node-output.
 * Consumer (R1): Context pane subscribes, logs payload (no persistence).
 * Consumer (R2): Context pane persists to matter knowledge graph + renders
 *                in right-rail "derived insights" list.
 *
 * R1 status: contract defined, stub receiver. The matter knowledge graph
 * persistence mechanism is itself a deferred surface (R2 work).
 *
 * Privacy: `insightText` carries LLM-generated insight text (Tier 3).
 *
 * @binding spec.md FR-20 · design.md §5 flow #6 · Spike #2 §3 flow 6
 */
export interface ComposeAssistantToContextFlow {
  /** Always 'compose_assistant_insight' — additive on `context` channel. */
  type: 'compose_assistant_insight';

  /** Source document. Tier 1 safe. */
  documentRef: ComposeDocumentRef;

  /**
   * Insight kind — enum-like configuration identifier. Receiver routes
   * to the right knowledge-graph projection.
   *
   * R1 set is a starter; R2 expands:
   *  - `'summary'`      — document-level summary
   *  - `'risk'`         — identified risk / red flag
   *  - `'entity'`       — extracted entity (party, date, monetary value)
   *  - `'clause-type'`  — clause classification
   *  - `'recommendation'` — drafting recommendation
   *
   * Tier 1 safe.
   */
  insightKind: 'summary' | 'risk' | 'entity' | 'clause-type' | 'recommendation';

  /**
   * Insight text. Cap: ≤4000 characters (longer than selection cap
   * because insights are derivative narratives).
   *
   * Tier 3 (LLM-generated content).
   */
  insightText: string;

  /**
   * Optional source span linking the insight back to the document region
   * it was derived from. When present, Context pane can render a
   * "Highlight in document" affordance.
   *
   * Tier 1 safe (numeric positions).
   */
  sourceSpan?: { from: number; to: number };

  /**
   * Identifier of the producing playbook node — matches existing
   * `context.playbook_node_completed.nodeId` trace event.
   * Tier 1 safe.
   */
  sourceNodeId: string;

  /** ChatSession id. Tier 1 safe. */
  sessionId: string;

  /** ISO-8601 UTC timestamp. Tier 1 safe. */
  timestamp: string;
}

// ---------------------------------------------------------------------------
// Aggregate event-type unions per channel (for subscriber narrowing)
// ---------------------------------------------------------------------------

/**
 * Compose-specific additions to the existing `workspace` channel.
 * Subscribers narrow first on event.type === 'compose_*' to handle
 * Compose flows distinctly from existing workspace events.
 */
export type ComposeWorkspaceEvent = ComposeContextToWorkspaceFlow | ComposeAssistantToWorkspaceFlow;

/**
 * Compose-specific additions to the existing `context` channel.
 */
export type ComposeContextEvent = ComposeWorkspaceToContextFlow | ComposeAssistantToContextFlow;

/**
 * Compose-specific additions to the existing `conversation` channel.
 */
export type ComposeConversationEvent = ComposeWorkspaceToAssistantFlow | ComposeContextToAssistantFlow;

/**
 * Catch-all union of every Compose flow event for diagnostics / logging.
 *
 * Use when a single subscriber routes ALL Compose flows uniformly (e.g.
 * the R1 stub receivers / smoke harness). Production subscribers should
 * narrow to the channel-specific union (`ComposeWorkspaceEvent` etc.)
 * instead.
 */
export type AnyComposeFlowEvent =
  | ComposeWorkspaceToContextFlow
  | ComposeWorkspaceToAssistantFlow
  | ComposeContextToWorkspaceFlow
  | ComposeContextToAssistantFlow
  | ComposeAssistantToWorkspaceFlow
  | ComposeAssistantToContextFlow;

// ---------------------------------------------------------------------------
// ComposeEventBusContract — discriminated dispatch shapes per channel
// ---------------------------------------------------------------------------

/**
 * Channel-keyed dispatch contract for the Compose event surface.
 *
 * Used by the PaneEventBus dispatcher wiring (tasks 042/043/045) to validate
 * that an event of a given discriminant is dispatched on its correct channel
 * per the channel-routing map (`COMPOSE_FLOW_CHANNEL_MAP`).
 *
 * Each key is a `PaneChannel` value; each value is the discriminated union of
 * Compose flow events that ride that channel.
 *
 * Example (subscriber-side narrowing):
 * ```ts
 * usePaneEvent('workspace', (event) => {
 *   // Existing WorkspacePaneEvent handlers still work — event.type can
 *   // still be 'widget_load' etc.
 *   //
 *   // Compose-specific handling: narrow on the additive discriminants.
 *   if (event.type === 'compose_context_insert' || event.type === 'compose_assistant_insert') {
 *     const composeEvent = event as ComposeEventBusContract['workspace'];
 *     // Now `composeEvent.type` narrows to the two Compose `workspace`
 *     // event types and field access is type-safe.
 *   }
 * });
 * ```
 *
 * @binding Spike #2 §10.2 promotion contract + POML §steps[3] stub-receiver
 *          enablement.
 */
export interface ComposeEventBusContract {
  /** Compose discriminants additive on the `workspace` channel. */
  workspace: ComposeWorkspaceEvent;
  /** Compose discriminants additive on the `context` channel. */
  context: ComposeContextEvent;
  /** Compose discriminants additive on the `conversation` channel. */
  conversation: ComposeConversationEvent;
  /**
   * Compose dispatches NOTHING on the safety channel. Declared here for
   * exhaustiveness — Compose flows never carry safety annotations
   * directly; the safety perimeter operates upstream of Compose dispatch.
   */
  safety: never;
}

// ---------------------------------------------------------------------------
// Channel-routing helpers (declarative; no runtime side-effects)
// ---------------------------------------------------------------------------

/**
 * Channel-routing table — maps each flow to its target PaneEventBus
 * channel. Use this when wiring dispatchers; do NOT inline the mapping
 * elsewhere (single source of truth principle).
 *
 * The values are constrained to `PaneChannel` so a typo (e.g. dispatching
 * on `'conversations'` instead of `'conversation'`) is a compile error.
 *
 * @binding Spike #2 §10.3 binding item: "Channel mapping per §2" preserved
 *          byte-for-byte from the locked spike artifact.
 */
export const COMPOSE_FLOW_CHANNEL_MAP: Record<string, PaneChannel> = {
  flow1_workspace_to_context: 'context',
  flow2_workspace_to_assistant: 'conversation',
  flow3_context_to_workspace: 'workspace',
  flow4_context_to_assistant: 'conversation',
  flow5_assistant_to_workspace: 'workspace',
  flow6_assistant_to_context: 'context',
} as const;

/**
 * R1-runtime vs R1-stub vs R2-runtime matrix per flow + receiver.
 *
 * R1-runtime  = wired end-to-end; stub receivers actually log on event arrival
 * R1-stub     = contract defined; subscriber registers and receives but no UI change
 * R2-runtime  = full feature behaviour (insertion, persistence, action menu)
 *
 * Consumed by the Phase 6 smoke test to assert that the receivers it expects
 * to be wired (Flows 1, 2, 5) are flagged `r1Wired: true` here.
 *
 * @binding Spike #2 §8 R1 vs R2 receiver matrix; POML acceptance criterion #4.
 */
export const COMPOSE_FLOW_RECEIVER_MATRIX = {
  flow1_workspace_to_context: {
    r1Wired: true,
    r1Behaviour: 'log + (R2) Context pane right-rail precedent lookup',
    r2Behaviour: 'precedent/playbook/history lookup with rendered results',
  },
  flow2_workspace_to_assistant: {
    r1Wired: true,
    r1Behaviour: 'log + (R1 chip preview) — existing chip preview UX via parallel workspace.selection_changed',
    r2Behaviour: 'render Explain/Replace/Compare/Draft action menu bound to JPS scope',
  },
  flow3_context_to_workspace: {
    r1Wired: false,
    r1Behaviour: 'stub — log payload only; no editor mutation',
    r2Behaviour: 'insert clause content at cursor with provenance trail',
  },
  flow4_context_to_assistant: {
    r1Wired: false,
    r1Behaviour: 'stub — log payload only',
    r2Behaviour: 'stage precedent as JPS scope input for next playbook invocation',
  },
  flow5_assistant_to_workspace: {
    r1Wired: true,
    r1Behaviour: 'log + (R1 manual-Confirm) UI; insertion gated behind explicit user confirm',
    r2Behaviour: 'auto-insertion with provenance badge + redo affordance',
  },
  flow6_assistant_to_context: {
    r1Wired: false,
    r1Behaviour: 'stub — log payload only; no persistence',
    r2Behaviour: 'persist to matter knowledge graph + render in derived-insights rail',
  },
} as const;

// ---------------------------------------------------------------------------
// Stub receiver contract — R1 logging-only subscribers
// ---------------------------------------------------------------------------

/**
 * Stub receiver function type for R1 contract-only flows.
 *
 * Stub receivers in R1 subscribe to the appropriate PaneEventBus channel,
 * narrow on event.type, and call `logFlowEvent(...)`. They do NOT perform
 * runtime side-effects (no insertion, no persistence, no UI mutation).
 *
 * Promotion to R2: replace `logFlowEvent` with the real handler. The
 * subscriber/dispatcher contract on this file does NOT change.
 *
 * @example
 * // R1 stub:
 * usePaneEvent('workspace', (event) => {
 *   if (event.type === 'compose_assistant_insert') {
 *     logFlowEvent('flow-5', event as unknown as ComposeAssistantToWorkspaceFlow);
 *   }
 * });
 */
export type StubReceiver = (flowName: string, event: AnyComposeFlowEvent) => void;

/**
 * Reference stub-receiver implementation. Receives every flow event,
 * logs to console, returns. Used by the R1 stub subscribers (Phase 4
 * tasks 042 / 043 / 045).
 *
 * **Privacy note**: this function logs `sessionId`, `timestamp`, and
 * `documentRef` (all Tier 1 safe identifiers) but DOES NOT log
 * `selectionText`, `contentHtml`, or `insightText` (Tier 3 user content).
 * This deliberately mirrors the `selectionText` privacy contract on the
 * existing PaneEventBus — Compose flows MUST NOT smuggle user content
 * onto telemetry / log surfaces.
 */
export const logFlowEvent: StubReceiver = (flowName, event) => {
  // eslint-disable-next-line no-console
  console.info(`[Compose Flow ${flowName}] event.type=${event.type}`, {
    sessionId: event.sessionId,
    timestamp: event.timestamp,
    documentRef: event.documentRef,
  });
};

// ---------------------------------------------------------------------------
// R4 FR-11 — the shared, versioned OPERATION SCHEMA (spaarkeai-compose-r4 task 003)
// ---------------------------------------------------------------------------
//
// The op-schema spine both the client (ProseMirror step interceptor, task 020) and
// the server (ComposeShadowPatchEngine, task 030) implement identically. Authored in
// the sibling module `./compose-operations.ts` and RE-EXPORTED here (project §11:
// EXTEND the contracts module, do NOT fork/duplicate it) so `compose-contracts.ts`
// remains the single client contract surface. Server mirror:
// `Sprk.Bff.Api.Services.Compose.Operations.ComposeOperation`.
export {
  COMPOSE_OPERATION_SCHEMA_VERSION,
  COMPOSE_OPERATION_TYPES,
  isComposeOperation,
  isComposeOperationLog,
} from './compose-operations';
export type {
  ComposeOperationType,
  ComposeRunPoint,
  ComposeRunRange,
  ComposeMarkType,
  ComposeBlockAttr,
  ComposeParagraphPosition,
  InsertTextOperation,
  DeleteRangeOperation,
  ReplaceRangeOperation,
  SetMarkOperation,
  ClearMarkOperation,
  SplitParagraphOperation,
  MergeParagraphOperation,
  InsertParagraphOperation,
  DeleteParagraphOperation,
  SetBlockAttrOperation,
  ComposeOperation,
  ComposeOperationLog,
  ComposeAnchoredComment,
} from './compose-operations';
