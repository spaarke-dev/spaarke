namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

/// <summary>
/// Canonical set of consumer-type identifiers used by
/// <see cref="IConsumerRoutingService.ResolveAsync"/>. Each constant is the
/// stable string key that BFF consumers pass when resolving their playbook
/// and that admins set in the <c>sprk_consumertype</c> column of the
/// <c>sprk_playbookconsumer</c> Dataverse table.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this class exists</b>: <c>sprk_consumertype</c> is free-text on the
/// Dataverse side (NVARCHAR(250)) — admins can type anything in Power Apps.
/// The 2026-06-24 UAT-2 incident (Matter pre-fill broken because the Power
/// Apps form received <c>matter-pre-fil</c> missing the final l) is the
/// failure mode this class defends against on the BFF side. By referencing
/// <c>ConsumerTypes.MatterPreFill</c> rather than the literal string
/// <c>"matter-pre-fill"</c>, callers cannot typo the consumer-type code
/// — the compiler catches it.
/// </para>
/// <para>
/// <b>The Dataverse-side typo class is NOT prevented by this code</b>. A
/// future enhancement (suggestion S-5C from the 2026-06-24 code review)
/// is a startup health log that compares the Dataverse-side consumertypes
/// against this constant list and warns on mismatch. That is queued for
/// task 028e (Phase 1R exit gate).
/// </para>
/// <para>
/// <b>Adding a new consumer type</b>:
/// </para>
/// <list type="number">
///   <item>Add a <c>public const string</c> here.</item>
///   <item>Create the corresponding <c>sprk_playbookconsumer</c> row(s) in
///         Dataverse (or extend <c>scripts/dataverse/Seed-PlaybookConsumers.ps1</c>).</item>
///   <item>Update the relevant consumer (or new consumer) to inject
///         <see cref="IConsumerRoutingService"/> and call
///         <c>ResolveAsync(ConsumerTypes.YourNewType)</c>.</item>
/// </list>
/// </remarks>
public static class ConsumerTypes
{
    /// <summary>
    /// <c>MatterPreFillService</c> (workspace) — pre-fills a new Matter form
    /// from uploaded documents (NFR-07 contract preserved).
    /// </summary>
    public const string MatterPreFill = "matter-pre-fill";

    /// <summary>
    /// <c>ProjectPreFillService</c> (workspace) — pre-fills a new Project
    /// form from uploaded documents (NFR-07 contract preserved).
    /// </summary>
    public const string ProjectPreFill = "project-pre-fill";

    /// <summary>
    /// <c>WorkspaceAiService</c> — generates the workspace tile AI summary
    /// (Document Profile playbook).
    /// </summary>
    public const string AiSummary = "ai-summary";

    /// <summary>
    /// <c>WorkspaceFileEndpoints</c> — file summarization endpoint behind
    /// the Workspace summarize button (Summarize File playbook).
    /// </summary>
    public const string SummarizeFile = "summarize-file";

    /// <summary>
    /// the /summarize dispatch path — chat-side summarize-document
    /// flow (summarize-document-for-chat@v1 playbook).
    /// </summary>
    public const string ChatSummarize = "chat-summarize";

    /// <summary>
    /// <c>EventRulesService</c> — document_uploaded event-rule member order 1
    /// (UC-A-7 Layer-0 classification; CLS-CHAT@v1 prompted Action). Added by
    /// spaarke-ai-architecture-redesign-r1 task 022 (FR-P1-03); the Binding row's
    /// <c>sprk_oneventbindings</c> carries <c>[{"event":"document_uploaded","order":1}]</c>.
    /// </summary>
    public const string ChatClassify = "chat-classify";

    /// <summary>
    /// <c>AppOnlyAnalysisService</c> — email analysis pipeline (Email
    /// Analysis playbook, app-only execution context).
    /// </summary>
    public const string EmailAnalysis = "email-analysis";

    /// <summary>
    /// <c>CommunicationEnrichmentService</c> (email-communication-intelligence-r1 task 023, FR-05) —
    /// the FR-05 email-triage capability. A Linear AI Consumer (routed like <see cref="DocumentProfile"/>/
    /// <see cref="MatterPreFill"/>: no <c>toolDescription</c>/<c>surfaces</c> — this Binding is invoked
    /// directly from the Communication enrichment path via <see cref="ICommunicationTriageAi"/>, never
    /// chat/loop-projected). Resolves to the catalog-authored <c>TRIAGE-EMAIL</c> Action
    /// (<c>sprk_actioncode = "triage-email"</c>, task 022) which structures the ALREADY-PRODUCED
    /// <c>AiClassificationRung</c> classification signal into <c>{category, summary, obligations[],
    /// priority, reviewOutcome}</c> — no second full LLM pass.
    /// </summary>
    public const string EmailTriage = "email-triage";

    /// <summary>
    /// <c>CommunicationEnrichmentService</c> (email-communication-intelligence-r1 task 030, FR-09) —
    /// the Job B "propose" capability. A Linear AI Consumer (routed like <see cref="EmailTriage"/>: no
    /// <c>toolDescription</c>/<c>surfaces</c> — invoked directly off the Communication enrichment path via
    /// <see cref="ICommunicationProposeAi"/>, never chat/loop-projected). Resolves to the catalog-authored
    /// <c>PROPOSE-FIELD-UPDATES</c> Action (<c>sprk_actioncode = "propose-field-updates"</c>, task 030),
    /// which extracts candidate NEW values for the operator-owned allow-list fields
    /// (<c>sprk_emailupdatefield</c> enabled rows) — each with a verbatim citation + confidence — for the
    /// record the email is associated to. Job B's OWN targeted field-value extraction (a single Action
    /// call), NOT a second classification pass (the triage output is reused as grounding only).
    /// </summary>
    public const string EmailPropose = "email-propose";

    /// <summary>
    /// <c>CommunicationEnrichmentService</c> (email-communication-intelligence-r1 task 040, FR-14) —
    /// the Job C "email implies work" capability. A Linear AI Consumer (routed like <see cref="EmailPropose"/>/
    /// <see cref="EmailTriage"/>: no <c>toolDescription</c>/<c>surfaces</c> — invoked directly off the
    /// Communication enrichment path via <see cref="ICommunicationCreateTaskAi"/>, never chat/loop-projected).
    /// Resolves to the catalog-authored <c>CREATE-TASK-FROM-EMAIL</c> Action
    /// (<c>sprk_actioncode = "create-task-from-email"</c>, task 040), which extracts candidate follow-up
    /// tasks/events (subject/description/optional due date) — each with a verbatim citation + confidence —
    /// grounded in the already-produced triage output. A non-deadline-bearing candidate is created
    /// immediately via the shipped <c>IActionSeam.CreateTaskAsync</c> write core; a deadline-bearing
    /// candidate is stored PENDING (<c>sprk_emailreviewlog</c> Proposed row) for human confirm (NFR-06 /
    /// ADR-015) — never auto-finalized. Job C's OWN targeted extraction (a single Action call), NOT a
    /// second classification pass (the triage output is reused as grounding only).
    /// </summary>
    public const string EmailCreateTask = "email-create-task";

    /// <summary>
    /// <c>DailyBriefingCompositeService</c> — the Daily Briefing coded composite
    /// (FR-P3-04, spaarke-ai-architecture-redesign-r1 task 043; the platform's FIRST
    /// full <c>coded</c> Action). Two Binding rows: <c>default</c> (informational —
    /// widget render via /render + /narrate) and <c>email</c> (email disposition —
    /// Communication-service delivery via /email; scheduled trigger declared in
    /// <c>sprk_oneventbindings</c>). Resolves the Action's <c>sprk_workflowclass</c>
    /// through <see cref="IConsumerRoutingService.ResolveBindingAsync"/>.
    /// </summary>
    public const string DailyBriefingNarrate = "daily-briefing-narrate";

    /// <summary>
    /// the AnalysisEndpoints document-profile pipeline — Document Upload / Profile Document
    /// linear consumer. R7 Wave 12 (2026-07-02) — migrated off the Playbook
    /// Engine per <c>docs/architecture/SPAARKE-LINEAR-AI-CONSUMER-ARCHITECTURE.md</c>.
    /// Routes via the <c>sprk_playbookconsumer</c> routing table
    /// (Wave 12.3 retired the config-map lookup). FR-P3-01 (task 040) deleted
    /// the <c>LinearConsumers:PlaybookIds</c> reverse-lookup config too:
    /// <c>AnalysisEndpoints.ExecuteAnalysis</c> now detects a Document Profile
    /// dispatch by comparing the incoming legacy <c>PlaybookId</c> against this
    /// Binding row's <c>sprk_playbook</c> lookup (preserving the client
    /// contract with the Binding table as the only routing surface).
    /// </summary>
    public const string DocumentProfile = "document-profile";

    /// <summary>
    /// <c>ComposeSummarize</c> — Compose drafting-workspace summarize flow
    /// (spaarkeai-compose-r1; `ConsumerTypes.ComposeSummarize` in that
    /// project's branch). Constant added here 2026-07-05 by
    /// spaarke-ai-architecture-redesign-r1 gate 014: the Binding row exists on
    /// spaarkedev1 and the FR-P0-04 boot reconciliation requires constants ↔
    /// rows parity. Identical declaration expected from the compose-r1 merge.
    /// </summary>
    public const string ComposeSummarize = "compose-summarize";

    /// <summary>
    /// The per-tenant honest-refusal capability (FR-P2-04 / ADR-039 grounded-execution
    /// clause (d); canonical doc §3.10.7.2 Layer 4). When the agent-turn loop matches
    /// nothing in the closed catalog and cannot ground a cited ad-hoc answer, it
    /// invokes THIS Binding — the refusal template is catalog data (the Binding's
    /// REF-CHAT@v1 prompted Action), never hardcoded copy. Projected into the loop
    /// as <c>RefusalCapabilityTool</c>; emits <c>dispatch_refused</c> telemetry
    /// (the refusal-backlog product signal). Added by
    /// spaarke-ai-architecture-redesign-r1 task 033.
    /// </summary>
    public const string NoMatchHandler = "no_match_handler";

    /// <summary>
    /// The draft-correspondence proving capability (FR-P3-02 / spec §Owner
    /// Clarifications): a prompted Action (DRAFT-CORR@v1) that composes professional
    /// correspondence grounded in the session's documents and ledger outputs, projected
    /// into the agent loop as <c>capability_draft-correspondence</c>. The companion
    /// <c>email.draft</c> typed tool (declared <c>side_effect_class: communicate</c> —
    /// confirmation-gated) materializes the reviewed draft as a Spaarke
    /// <c>sprk_communication</c> DRAFT record in the Communication (Email) service —
    /// NOT an Outlook draft; sending stays user-initiated there (DRAFT-ONLY; FR-P4-07
    /// defers assistant-initiated send). Added by spaarke-ai-architecture-redesign-r1
    /// task 041.
    /// </summary>
    public const string DraftCorrespondence = "draft-correspondence";

    /// <summary>
    /// The Insights Engine playbook-path catalog (FR-P3-01,
    /// spaarke-ai-architecture-redesign-r1 task 040). Replaces the deleted
    /// Insights playbook-name appsettings map (+ its default-name config
    /// key — both retired at the cutover): the canonical playbook name
    /// (e.g. <c>matter-health-single</c>, <c>universal-ingest@v1</c>) is the
    /// Binding row's <c>sprk_consumercode</c>; the per-environment
    /// <c>sprk_analysisplaybook</c> GUID is its <c>sprk_playbook</c> lookup.
    /// Readers (<c>InsightEndpoints</c>, <c>AssistantToolCallHandler</c>,
    /// <c>InsightsOrchestrator</c>, <c>TopicRegistryTtlLookup</c>) resolve via
    /// <see cref="IConsumerRoutingService.ResolveBindingAsync"/> with EXACT
    /// consumer-code matching (the default-row fallback is rejected so unknown
    /// canonical names still fail clean). The <c>default</c> row is the
    /// Assistant-path default when the classifier supplies no hint.
    /// </summary>
    public const string InsightsAsk = "insights-ask";

    /// <summary>
    /// The Insights Engine RAG search surface (FR-P3-01, task 040 — catalog
    /// registration). <c>POST /api/insights/search</c> wraps <c>IRagService</c>
    /// directly (no engine target), so no code resolves this Binding today; the
    /// row exists for FR-P0-04 constants ↔ rows parity and anchors the later
    /// loop-side insights capability projection.
    /// </summary>
    public const string InsightsSearch = "insights-search";

    /// <summary>
    /// The create-task capability (FR-P3-03 / UC-H-1, canonical walkthrough steps
    /// 10-14): a prompted Action (CREATE-TASK@v1) that drafts a well-formed follow-up
    /// task proposal grounded in the session's documents and ledger outputs, projected
    /// into the agent loop as <c>capability_create-task</c>. The Action's input schema
    /// declares <c>due_date</c> + <c>assign_to</c> REQUIRED, so missing values produce
    /// the FR-P2-03 loop-native clarifying turn. The WRITE leg is the EXISTING
    /// <c>dataverse.create_record</c> typed handler (declared
    /// <c>side_effect_class: write</c> — confirmation-gated; executed on confirm by
    /// <c>TypedHandlerResumeExecutor</c>) creating <c>sprk_event</c> with
    /// <c>sprk_eventtype_ref = Task</c>, carrying provenance refs (source document +
    /// source analysis <c>{bindingId}@t{n}</c>) per the Binding's tool description.
    /// Added by spaarke-ai-architecture-redesign-r1 task 042.
    /// </summary>
    public const string CreateTask = "create-task";

    /// <summary>
    /// <c>ComposeEditor</c> BubbleMenu toolbar (Compose R2 FR-07, task 040) —
    /// read-only clause explanation grounded in matter/firm playbook and
    /// precedent context. Consumes the <c>compose-selection</c> scope;
    /// Informational disposition (no edit). Constant registered by core task
    /// AIR2-E42 per the compose-r2 handoff (B5,
    /// <c>notes/HANDOFF-to-redesign-r2-ai-execution-foundation.md</c>); the
    /// live Binding row (<c>sprk_playbookconsumer</c>) is staged mirror-first
    /// at <c>infra/dataverse/sprk_playbookconsumer-rows.json</c> and deployed
    /// by compose-r2 task 047 (deploy gate). Registering the constant here
    /// ahead of that deploy is deliberate: it lets the deployed row land
    /// without a code change, at the cost of an interim
    /// <see cref="RoutingConsumerTypeHealthCheck"/> <c>ConstantsWithoutRows</c>
    /// finding on any environment where the row is not yet live.
    /// </summary>
    public const string ComposeExplainClause = "compose-explain-clause";

    /// <summary>
    /// <c>ComposeEditor</c> BubbleMenu toolbar (Compose R2 FR-08, task 041) —
    /// read-only comparison of the selected clause against the matter/firm
    /// playbook (matches, deviations, risk score). Consumes
    /// <c>compose-selection</c>; Informational disposition. See
    /// <see cref="ComposeExplainClause"/> remarks for the registration
    /// provenance shared by all five compose-r2 constants.
    /// </summary>
    public const string ComposeCompareToPlaybook = "compose-compare-to-playbook";

    /// <summary>
    /// The return-from-Word summarization flow (Compose R2 FR-10, task 043) —
    /// plain-language summary of a reviewer's Word tracked changes
    /// (insertions/deletions/comments). Consumes <c>compose-document</c>;
    /// Informational disposition; invoked by the return-from-Word flow
    /// (compose-r2 task 054). See <see cref="ComposeExplainClause"/> remarks.
    /// </summary>
    public const string ComposeSummarizeWordChanges = "compose-summarize-word-changes";

    /// <summary>
    /// The Compose defined-terms scan (Compose R2 FR-11, task 044) —
    /// read-only consistency check of a document's defined terms, rendered
    /// in the Context pane. Consumes <c>compose-document</c>; Informational
    /// disposition. See <see cref="ComposeExplainClause"/> remarks.
    /// </summary>
    public const string ComposeDefinedTerms = "compose-defined-terms";

    /// <summary>
    /// The ONE edit-producing Compose R2 capability (FR-09, task 042) —
    /// proposes an alternative rewrite of the selected clause as a pending
    /// track-change (structured edit + rationale + sources) the attorney
    /// accepts, replaces, or undoes. Declares the <c>compose</c> Binding
    /// disposition (<c>BindingDisposition.Compose</c>, 100000006) — the
    /// dispatched output is ledger-written before render (ADR-040) and
    /// undo/replace is ledger supersession, never client DOM undo. Consumes
    /// <c>compose-selection</c>. See <see cref="ComposeExplainClause"/>
    /// remarks for the registration provenance.
    /// </summary>
    public const string ComposeDraftAlternative = "compose-draft-alternative";

    /// <summary>
    /// The Compose full-document drafting capability (DEF-08 Part A, spaarkeai-compose-r2) —
    /// a prompted Action (<c>compose-draft-document</c>) that drafts a COMPLETE, editor-ready
    /// document (letter / memo / response / notice / agreement / general) as semantic HTML with a
    /// title, grounded in the session's documents and ledger outputs. Declares the core
    /// <c>compose</c> Binding disposition (<see cref="BindingDisposition.Compose"/>, 100000006) —
    /// the full-document output is ledger-written before render (ADR-040). Distinct from
    /// <see cref="DraftCorrespondence"/> (Informational, inline email/letter prose): this output is
    /// an editor-seedable full-document body (<c>body_html</c>) that
    /// <c>SendWorkspaceArtifactHandler</c> resolves from the session ledger to SEED an opened
    /// Compose tab with a ledgerRef (the DEF-08 blank-tab fix). §11 justification lives in
    /// <c>infra/dataverse/actions/compose-draft-document.action.json</c>. Registered ahead of the
    /// live Binding-row deploy (mirror-first at
    /// <c>infra/dataverse/sprk_playbookconsumer-rows.json</c>); interim
    /// <see cref="RoutingConsumerTypeHealthCheck"/> <c>ConstantsWithoutRows</c> finding until seeded.
    /// </summary>
    public const string ComposeDraftDocument = "compose-draft-document";

    /// <summary>
    /// The create-matter capability (FR-A1-13 / UC-B-6, DEF-003 / #593,
    /// spaarke-ai-architecture-redesign-r2 task 042): a prompted Action
    /// (CREATE-MATTER@v1) that DRAFTS a proposed matter (name, description,
    /// practice-area/matter-type LABEL suggestions, source citations) grounded in
    /// the session's documents, projected into the agent loop as
    /// <c>capability_create-matter</c>. Authored EXACTLY like create-task (R19
    /// minimal shape — no forced-elicitation required fields; the model may still
    /// ask conversationally per the Binding's tool description). The WRITE leg is
    /// the EXISTING <c>dataverse.create_record</c> typed handler (declared
    /// <c>side_effect_class: write</c> — confirmation-gated; executed on confirm by
    /// <c>TypedHandlerResumeExecutor</c>) creating <c>sprk_matter</c>, resolving the
    /// practice-area/matter-type LABELS to <c>sprk_practicearea_ref</c> /
    /// <c>sprk_mattertype_ref</c> lookup GUIDs in-turn and carrying a provenance line
    /// naming the source document. Registered at the G-R2-A gate-deploy step together
    /// with its live Binding/Action row (per
    /// <c>projects/spaarke-ai-architecture-redesign-r2/notes/jps/create-matter-binding-row-pending-seed.json</c>
    /// deploySequence); flipping GU-065/066/067 to catalogStatus=existing is the
    /// atomic golden-utterance half of the same change.
    /// </summary>
    public const string CreateMatter = "create-matter";

    /// <summary>
    /// The Compose whole-document revision capability (DEF-11, spaarkeai-compose-r2) — a
    /// prompted Action (<c>compose-revise-document</c>) that revises the ENTIRE document
    /// currently open in Compose against a chosen <c>revisionIntent</c> (align-clauses,
    /// flag-risks, improve-clarity, custom), emitting a dual-channel payload: structured
    /// <c>edits[]</c> (pending track-changes, same shape as
    /// <see cref="ComposeDraftAlternative"/>'s payload) and/or anchored <c>comments[]</c>
    /// (review-flag comments, DEF-13 path). Declares the core <c>compose</c> Binding
    /// disposition (<see cref="BindingDisposition.Compose"/>, 100000006) — the payload is
    /// ledger-written before render (ADR-040). Distinct from <see cref="ComposeDraftAlternative"/>
    /// (a single selected clause, one edit) and <see cref="ComposeDraftDocument"/> (drafts a
    /// brand-new document from scratch): this capability revises an EXISTING whole document.
    /// When invoked from the text/agent path, <c>BindingCapabilityTool</c> routes the dispatch
    /// to the session's <c>ActiveDocument.DocumentSessionId</c> (the DOCUMENT session, per the
    /// DEF-09 precedent) when one is registered, falling back to the chat session otherwise.
    /// §11 justification lives in <c>infra/dataverse/actions/compose-revise-document.action.json</c>.
    /// Registered ahead of the live Binding-row deploy (mirror-first at
    /// <c>infra/dataverse/sprk_playbookconsumer-rows.json</c>); interim
    /// <see cref="RoutingConsumerTypeHealthCheck"/> <c>ConstantsWithoutRows</c> finding until seeded.
    /// </summary>
    public const string ComposeReviseDocument = "compose-revise-document";

    /// <summary>
    /// <c>AssistantSuggestionService</c> (spaarkeai-assistant-enhancements-r2 task 022, FR-B3/B5) —
    /// the proactive-suggestion capability. A Linear AI Consumer resolving the catalog-authored
    /// <c>SUGGEST-FOLLOWUPS</c> Action (<c>sprk_actioncode = "suggest-followups"</c>): given the
    /// focused workspace tab's compact server-derived visible state + a deterministically
    /// contextType-pre-filtered candidate capability set (<see cref="Binding.ContextTypeTags"/>,
    /// task 021), it SELECTS + phrases up to 3 content-specific follow-on chips. A PROPOSER, not a
    /// dispatcher — the chips ride the existing deterministic Click path when clicked; this Action
    /// never dispatches, executes, or stores anything (no second dispatch protocol / no second intent
    /// mechanism, ADR-039). Invoked from the <c>POST /api/ai/chat/sessions/{id}/suggest</c> endpoint via
    /// <see cref="Sprk.Bff.Api.Services.Ai.Chat.IAssistantSuggestionService"/>, never chat/loop-projected.
    /// Live Binding row seeded on spaarkedev1 (task 022); mirror at
    /// <c>infra/dataverse/actions/suggest-followups.action.json</c>.
    /// </summary>
    public const string AssistantSuggest = "assistant-suggest";

    // ── eBilling (ebilling-r1 task 041, D-52) ─────────────────────────────────────────────────────
    // Linear AI Consumers invoked only through the IInvoiceAi facade (never chat/loop-projected).
    // A constant joins All in the same change that seeds its Binding row. RoutingConsumerTypeHealthCheck reports an
    // All entry with no Binding row as Degraded (forward-declared) and a Binding row with no All entry as
    // Unhealthy (the admin-typo class), so the row must never be seeded on an environment whose BFF lacks the constant.

    /// <summary>
    /// <see cref="IInvoiceAi.ClassifyAsync"/> — Finance attachment classification (spec
    /// <c>INVOICE-CLASSIFY@v1</c>, FR-46). Action <c>invoice-classify</c> + Binding seeded by ebilling-r1 task 042
    /// (<c>infra/dataverse/actions/invoice-classify.action.json</c>, <c>sprk_playbookconsumer-rows.json</c>); this
    /// constant is in <see cref="All"/> from the same change.
    /// </summary>
    public const string InvoiceClassify = "invoice-classify";

    /// <summary>
    /// <see cref="IInvoiceAi.CodeLinesAsync"/> — UTBMS line coding and observations (spec
    /// <c>INVOICE-LINE-CODE@v1</c>, FR-22). Action <c>invoice-line-code</c> + Binding seeded by ebilling-r1 task 047
    /// (<c>infra/dataverse/actions/invoice-line-code.action.json</c>, <c>sprk_playbookconsumer-rows.json</c>); this
    /// constant is in <see cref="All"/> from the same change.
    /// </summary>
    public const string InvoiceLineCode = "invoice-line-code";

    /// <summary>
    /// <see cref="IInvoiceAi.MatchCodeSetAsync"/> — decides which pre-ranked code set a matter type or practice area maps to, or
    /// that none fits (spec <c>INVOICE-CODESET-MATCH@v1</c>, FR-22, D-93). Action <c>invoice-codeset-match</c> + Binding mirrored by
    /// ebilling-r1 task 054 (<c>infra/dataverse/actions/invoice-codeset-match.action.json</c>, <c>sprk_playbookconsumer-rows.json</c>;
    /// live seeding in task 053's deploy order); this constant is in <see cref="All"/> from the same change.
    /// </summary>
    public const string InvoiceCodeSetMatch = "invoice-codeset-match";

    /// <summary>
    /// <see cref="IInvoiceAi.DraftRulesAsync"/> — billing-rule drafting from a guideline document (spec
    /// <c>BILLING-RULE-DRAFT@v1</c>, FR-27). Action <c>billing-rule-draft</c> + Binding mirrored by ebilling-r1 task 075
    /// (<c>infra/dataverse/actions/billing-rule-draft.action.json</c>, <c>sprk_playbookconsumer-rows.json</c>; live seeding in
    /// task 053's deploy order); this constant is in <see cref="All"/> from the same change.
    /// </summary>
    public const string BillingRuleDraft = "billing-rule-draft";

    /// <summary>
    /// <see cref="IInvoiceAi.DraftFirmNoticeAsync"/> — firm-notice prose drafting (spec
    /// <c>INVOICE-FIRM-NOTICE@v1</c>, FR-50). Action <c>invoice-firm-notice</c> + Binding mirrored by ebilling-r1 task 131
    /// (<c>infra/dataverse/actions/invoice-firm-notice.action.json</c>, <c>sprk_playbookconsumer-rows.json</c>; live seeding
    /// is task 136's deploy order, with the BFF); this constant is in <see cref="All"/> from the same change.
    /// </summary>
    public const string InvoiceFirmNotice = "invoice-firm-notice";

    // ── Agreements / NDA (ai-advanced-capabilities-agreements-r1 + -nda-r1; constants added by spaarke-intake-pipeline-r1 task 005) ──
    // Their Binding rows were seeded earlier (sprk_playbookconsumer-rows.json), but with no constant here
    // RoutingConsumerTypeHealthCheck reported each as an Unhealthy row-without-constant on /healthz/catalog. The
    // chat/Compose clients dispatch by these strings; the constants only make the closed catalog (ADR-039) match the rows.

    /// <summary>
    /// Reasoning-tier agreement classifier (Action <c>agreement-classify</c>, Binding row in
    /// <c>infra/dataverse/sprk_playbookconsumer-rows.json</c>). Dispatched deterministically by the
    /// client's review-intent gate; routing behaviour unchanged by this constant.
    /// </summary>
    public const string AgreementClassify = "agreement-classify";

    /// <summary>
    /// Whole-document advisory NDA review. The consumer type stays <c>nda-review</c> although the bound
    /// Action was generalised to <c>agreement-review</c> (the asymmetry is intentional; see the row's
    /// <c>$comment-agreements-r1-002</c>).
    /// </summary>
    public const string NdaReview = "nda-review";

    /// <summary>
    /// Plain-language explainer of the firm NDA standard (Action <c>nda-standard-summary</c>, Binding row in
    /// <c>infra/dataverse/sprk_playbookconsumer-rows.json</c>).
    /// </summary>
    public const string NdaStandardSummary = "nda-standard-summary";

    // ── Intake pipeline (spaarke-intake-pipeline-r1 task 012, FR-08) ──

    /// <summary>
    /// Intake harness selection. <c>IntakeHarnessRegistry</c> resolves this consumer type with
    /// <c>consumerCode</c> = the request type and a <see cref="RoutingContext"/> carrying
    /// <see cref="RoutingContext.RequestType"/> (and <see cref="RoutingContext.DocumentType"/> when
    /// classified); the matched row's <see cref="Binding.ConsumerCode"/> is the harness key. One
    /// row per harness in <c>infra/dataverse/sprk_playbookconsumer-rows.json</c> (first: <c>nda</c>).
    /// Never chat/loop-projected (no tool description, no chips, no event bindings).
    /// </summary>
    public const string IntakeHarness = "intake-harness";

    /// <summary>
    /// App-only NDA edit plan (Action <c>agreement-edit-plan</c>, Binding row in
    /// <c>infra/dataverse/sprk_playbookconsumer-rows.json</c>; spaarke-intake-pipeline-r1 task 004, FR-02).
    /// Reached only through <see cref="IAgreementAi.BuildEditPlanAsync"/> (never chat/loop-projected: the Binding
    /// carries no tool description). The model writes topic-keyed edits against the pinned NDA standard; the facade
    /// completes and validates the plan. <c>agreement-review</c>'s closed output contract is not involved.
    /// </summary>
    public const string AgreementEditPlan = "agreement-edit-plan";

    /// <summary>
    /// App-only rewrite of the NDA edits that were refused (Action <c>agreement-edit-replan</c>, Binding row in
    /// <c>infra/dataverse/sprk_playbookconsumer-rows.json</c>; spaarke-intake-pipeline-r1 task 015b, FR-09f). One call per run,
    /// reached only through <see cref="IAgreementAi.ReplanRefusedEditsAsync"/> (never chat/loop-projected: the Binding carries no
    /// tool description). Returns at most one replacement per refused edit, on the same topic; the facade pre-checks each one by exact match.
    /// </summary>
    public const string AgreementEditReplan = "agreement-edit-replan";

    // ── Assistant surface launches + Compose click-path edits (constants added by fix/ai-catalog-boot-drift) ──
    // Their Binding rows were seeded earlier (live on spaarkedev1; list-tasks and the two compose-* rows are also in
    // sprk_playbookconsumer-rows.json), but with no constant here RoutingConsumerTypeHealthCheck reported each as an
    // Unhealthy row-without-constant at every boot. The clients dispatch by these strings; the constants only make the
    // closed catalog (ADR-039) match the rows. Routing behaviour unchanged.

    /// <summary>
    /// "My Tasks" view (spaarkeai-assistant-enhancements-r1 task 050). Action <c>list-tasks</c>, Binding row in
    /// <c>infra/dataverse/sprk_playbookconsumer-rows.json</c> with the <c>surface_launch</c> disposition: the client
    /// (<c>surfaceLaunchRegistry.ts</c>) opens the My Tasks workspace grid tab. Read-only; routing behaviour unchanged
    /// by this constant.
    /// </summary>
    public const string ListTasks = "list-tasks";

    /// <summary>
    /// Personal To Do creation (spaarkeai-assistant-enhancements-r1 task 002, FR-A1/FR-A2). Action
    /// <c>CREATE-TODO@v1</c>, Binding live on spaarkedev1 (dev export
    /// <c>scripts/seed-data/ai-content/sprk_playbookconsumer.json</c>) with the <c>surface_launch</c> disposition:
    /// the client (<c>surfaceLaunchRegistry.ts</c> / <c>launchSurface.ts</c>) opens the <c>sprk_todo</c> form, which
    /// owns the write. Routing behaviour unchanged by this constant.
    /// </summary>
    public const string CreateTodo = "create-todo";

    /// <summary>
    /// Project creation (spaarkeai-assistant-enhancements-r1, UAT1 2026-07-18; mirror of <see cref="CreateMatter"/>).
    /// Action <c>CREATE-PROJECT@v1</c> (<c>scripts/Author-CreateProjectCapability.ps1</c>), Binding live on spaarkedev1
    /// (dev export <c>scripts/seed-data/ai-content/sprk_playbookconsumer.json</c>) with the <c>surface_launch</c>
    /// disposition: the drafted proposal pre-seeds the Create Project wizard, which owns the write. Routing behaviour
    /// unchanged by this constant.
    /// </summary>
    public const string CreateProject = "create-project";

    /// <summary>
    /// Compose toolbar "Make more concise" (ai-advanced-capabilities-nda-r1, Contextual AI Tool Library phase 3).
    /// Action <c>compose-make-concise</c>, Binding row in <c>infra/dataverse/sprk_playbookconsumer-rows.json</c> with
    /// the <c>compose</c> disposition (a pending track-change on the selected clause). Dispatched by the Compose
    /// click-path; routing behaviour unchanged by this constant.
    /// </summary>
    public const string ComposeMakeConcise = "compose-make-concise";

    /// <summary>
    /// Compose toolbar "Describe a change" (ai-advanced-capabilities-nda-r1, Contextual AI Tool Library phase 3).
    /// Action <c>compose-rewrite-instruction</c>, Binding row in <c>infra/dataverse/sprk_playbookconsumer-rows.json</c>
    /// with the <c>compose</c> disposition; takes the selection plus a free-text instruction. Dispatched by the Compose
    /// click-path; routing behaviour unchanged by this constant.
    /// </summary>
    public const string ComposeRewriteInstruction = "compose-rewrite-instruction";

    /// <summary>
    /// App-only edit plan against the signed-in caller's compiled positions for one side (Action <c>agreement-position-plan</c>, Binding row in
    /// <c>infra/dataverse/sprk_playbookconsumer-rows.json</c>; specialist-legal-agents-contracts-r2 task 010, FR-02). Reached only through
    /// <see cref="IAgreementAi.BuildPositionPlanAsync"/> (never chat/loop-projected: the Binding carries no tool description). The sibling of
    /// <see cref="AgreementEditPlan"/>, whose Action is untouched; the model tier is the profile's, passed on every run (FR-03).
    /// </summary>
    public const string AgreementPositionPlan = "agreement-position-plan";

    /// <summary>
    /// App-only summary of the substantive changes of a counterparty's markup against the signed-in caller's compiled positions for one side (Action
    /// <c>agreement-redline-summary</c>, Binding row in <c>infra/dataverse/sprk_playbookconsumer-rows.json</c>; specialist-legal-agents-contracts-r2 task 021,
    /// FR-18). Reached only through <see cref="IAgreementAi.SummarizeRedlineAsync"/> (never chat/loop-projected: the Binding carries no tool description). The
    /// model tier is the profile's, passed on every run (FR-03).
    /// </summary>
    public const string AgreementRedlineSummary = "agreement-redline-summary";

    /// <summary>
    /// App-only extraction of key terms from one agreement's text into a table of cells, one per requested column (Action <c>agreement-key-terms</c>, Binding row in
    /// <c>infra/dataverse/sprk_playbookconsumer-rows.json</c>; specialist-legal-agents-contracts-r2 task 022, FR-19). Reached only through
    /// <see cref="IAgreementAi.ExtractKeyTermsAsync"/> (never chat/loop-projected: the Binding carries no tool description). The model tier is the caller's, passed on
    /// every run (FR-03); the facade verifies every quote against the agreement text before a cell is returned.
    /// </summary>
    public const string AgreementKeyTerms = "agreement-key-terms";

    /// <summary>
    /// App-only extraction of the obligations and deadlines one agreement states, as proposals each with a verified quote (Action <c>agreement-obligations</c>, Binding row in
    /// <c>infra/dataverse/sprk_playbookconsumer-rows.json</c>; specialist-legal-agents-contracts-r2 task 023 part A, FR-20). Reached only through
    /// <see cref="IAgreementAi.ExtractObligationsAsync"/> (never chat/loop-projected: the Binding carries no tool description). The model tier is the caller's, passed on
    /// every run (FR-03); the facade drops every proposal whose quote is not in the agreement text. It proposes only: nothing is stored or created.
    /// </summary>
    public const string AgreementObligations = "agreement-obligations";

    /// <summary>
    /// Read-only list of all consumer-type constants. Intended for startup
    /// health-log diffing against Dataverse (chat-routing-redesign-r1 task
    /// 028e exit gate).
    /// </summary>
    public static readonly IReadOnlyList<string> All = new[]
    {
        MatterPreFill,
        ProjectPreFill,
        AiSummary,
        SummarizeFile,
        ChatSummarize,
        ChatClassify,
        EmailAnalysis,
        EmailTriage,
        EmailPropose,
        EmailCreateTask,
        DailyBriefingNarrate,
        DocumentProfile,
        ComposeSummarize,
        NoMatchHandler,
        DraftCorrespondence,
        InsightsAsk,
        InsightsSearch,
        CreateTask,
        ComposeExplainClause,
        ComposeCompareToPlaybook,
        ComposeSummarizeWordChanges,
        ComposeDefinedTerms,
        ComposeDraftAlternative,
        ComposeDraftDocument,
        CreateMatter,
        ComposeReviseDocument,
        AssistantSuggest,
        InvoiceClassify,
        InvoiceLineCode,
        InvoiceCodeSetMatch,
        BillingRuleDraft,
        InvoiceFirmNotice,
        AgreementClassify,
        NdaReview,
        NdaStandardSummary,
        IntakeHarness,
        AgreementEditPlan,
        AgreementEditReplan,
        AgreementPositionPlan,
        AgreementRedlineSummary,
        AgreementKeyTerms,
        AgreementObligations,
        ListTasks,
        CreateTodo,
        CreateProject,
        ComposeMakeConcise,
        ComposeRewriteInstruction,
    };
}
