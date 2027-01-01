using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// unified-access-control-r2 task 146 (GitHub #1034) — the census of server CREATES of child records. Every place the
/// server builds a new row of a table that is a child (or content) of a project, matter or work assignment is listed
/// here with its count and its disposition, and the list is asserted against the source. An unlisted create of a
/// child table fails the build, so the next writer cannot quietly create a secure record's child in an ordinary
/// business unit — the defect C10 half 2 closed (write-path invariant I-2).
/// </summary>
/// <remarks>
/// <para><b>Dispositions.</b> <c>Routed</c>: the file decides the row's owner through <c>IRecordOwnershipResolver</c>
/// and writes it — asserted by <see cref="EveryRoutedEntryRoutesThroughTheResolver"/>. <c>Seam</c>: the create sits
/// in a shared persistence method that REFUSES a row without a resolved owner team, so every caller is forced to
/// resolve one — asserted by <see cref="EverySeamRefusesAnOwnerlessCreate"/>. <c>Waived</c>: the row is deliberately
/// not re-owned, with a reason and a kind — <c>Pending</c> (an open owner decision, named) or <c>Permanent</c>.</para>
/// <para><b>What the scanner sees, and what it does not.</b> It counts the create shapes that name a table literally
/// or through a <c>const</c>: <c>new Entity("t")</c> / <c>new DataverseEntity(T)</c> (single argument — a two-argument
/// construction is an update or a keyed upsert target, unless its id is fresh or the row is handed to a create),
/// <c>new Entity { LogicalName = "t" }</c> and <c>e.LogicalName = "t"</c> after <c>new Entity()</c> (b2-r1; unless given
/// an existing id that is not handed to a create), a create-by-upsert of a fresh id, and a Web API POST to a literal
/// entity set. b2-r2: a row given a caller-chosen id and handed to <c>Create</c> / <c>Create…Async</c> /
/// <c>new CreateRequest { Target = … }</c> is a create (Dataverse creates with a supplied id). The shapes it does not see are listed under "KNOWN LIMITS" in
/// the maintenance procedure. Writers whose
/// create it cannot see — a create-by-upsert PATCH, a keyed <c>UpsertRequest</c>, a POST to a computed URL, a
/// caller of a seam, a REPARENT (an update that files a child under a new parent) — are listed in
/// <see cref="UnscannedWriters"/>, and each must still call the resolver
/// (<see cref="EveryUnscannedWriterRoutesThroughTheResolver"/>). Crude by design, like every
/// <see cref="SourceScan"/> rule: <see cref="Detector_NegativeControl"/> proves it fires and that it ignores the
/// shapes that are not creates.</para>
/// <para><b>No DI resolution anywhere in this file</b> (ADR-038 ban B3).</para>
/// </remarks>
public partial class RecordOwnerAssignmentCensusTests
{
    /// <summary>
    /// The child and content tables, from LIVE metadata (spaarkedev1, 2026-10-01: the OneToMany relationships of
    /// sprk_project, sprk_matter and sprk_workassignment, plus the content rows that hang off a communication, an
    /// analysis, a document, an event, an invoice and a budget). All UserOwned.
    /// </summary>
    /// <remarks>Task 182 (ontology child-record contract C7, audit F4): the ontology's three secure children —
    /// <c>sprk_signal</c>, <c>sprk_decisionrecord</c>, <c>sprk_budgetrevision</c> — joined the list. Internal so
    /// <see cref="SecureFamilyConsistencyTests"/> can tie it to the lineage and the codified role set.
    /// ebilling-r1 task 011: the retired invoice-line-item table left the list (D-18: <c>sprk_billingevent</c>,
    /// already listed, is the Invoice Line). Nothing in src ever created it, so no census entry changed.</remarks>
    internal static readonly string[] ChildTables =
    {
        "sprk_agreement", "sprk_analysis", "sprk_billingevent", "sprk_budget", "sprk_communication",
        "sprk_communicationthread", "sprk_document", "sprk_event", "sprk_invoice", "sprk_kpiassessment", "sprk_memo",
        "sprk_reportcard", "sprk_spendsignal", "sprk_spendsnapshot", "sprk_todo", "sprk_workassignment",
        "sprk_servicerequest", "sprk_analysisoutput", "sprk_communicationattachment", "sprk_communicationparticipant",
        "sprk_emailreviewlog", "sprk_communicationchannelref", "sprk_fileversion", "sprk_emailartifact",
        "sprk_attachmentartifact", "sprk_eventlog", "sprk_budgetbucket", "sprk_processingjob",
        "sprk_signal", "sprk_decisionrecord", "sprk_budgetrevision",
        // ebilling-r1 task 013: the invoice family's new secure children (no server create exists yet).
        "sprk_invoicesubmission", "sprk_invoiceapproval", "sprk_externalidentifier", "sprk_invoicecorrection",
        // #2084 (owner round 102 item 4): a matter-scoped rule and its versions joined the secure family.
        "sprk_policy", "sprk_policyversion",
        // ebilling-r1 task 089a (procedure model 5.2): a Procedure assignment and a record-scoped rule set joined the secure
        // family (a rule set's rules, sprk_policy above, follow it).
        "sprk_procedureassignment", "sprk_ruleset",
        // ebilling-r1 task 086 (procedure model 5.2): an invoice's Stored File is its invoice's child (a leaf; SecureChildLineage). The
        // table also holds Procedure-source and export files, which name no invoice; every create of the table is censused.
        "sprk_storedfile",
        // spaarke-data-onboarding-r1 task 048 (uac-r2 2026-12-08: "counted in the census"): an import batch, a non-secure core like the
        // service request; census-only (no lineage row, no role entry). Its one create routes its owner (owner D-ON-24).
        "sprk_importbatch",
        // spaarke-ip-module-r1 task 030 (uac-r2 conditions §3a): the IP family's children with a write path (task 021), each
        // created through RecordCreationService (Routed below). The family itself is a root (SecureChildLineage.NonGrantRoots).
        "sprk_ipright", "sprk_iprightlink", "sprk_ipinventorlink", "sprk_ipownership",
        // spaarke-ip-module-r1 task 050: the right's class rows and design item rows. No server create exists yet; task 051's
        // write path creates them through RecordCreationService, like the rows above.
        "sprk_iptrademarkclass", "sprk_ipdesignitem",
        // spaarke-ip-module-r1 task 060: the right's renewal period rows. Task 063's W3 writer (IpRenewalPeriodWriter, Routed below)
        // creates them as the application with a deterministic id, through the resolver.
        "sprk_iprenewal",
        // spaarke-ip-module-r1 task 037b (b1): the family's wizard run rows, created only by IpWizardRunWriter as the application,
        // owned through the resolver as the family's child (Routed below).
        "sprk_ipwizardrun",
    };

    private enum Disposition
    {
        Routed,
        Seam,
        Waived,
    }

    private enum WaiverKind
    {
        None,
        Pending,
        Permanent,
    }

    /// <param name="OwnerFile">For <see cref="Disposition.Routed"/>: the file that resolves the owner when it is not
    /// the file that builds the row (a mapper whose caller owns the write).</param>
    private sealed record CensusEntry(
        string FileName,
        string Table,
        int Sites,
        Disposition Disposition,
        string Reason,
        WaiverKind Waiver = WaiverKind.None,
        string? OwnerFile = null);

    // =============================================================================================
    // THE CENSUS
    // ---------------------------------------------------------------------------------------------
    // MAINTENANCE PROCEDURE — read before changing a number here.
    //   1. A failure is NOT a prompt to bump a count. It means a create of a secure record's child appeared, moved or
    //      vanished. A new create must decide its owner through IRecordOwnershipResolver (every parent lookup it
    //      writes, secure-if-any) and refuse when none resolves, in its own error contract — then be listed Routed.
    //   2. Counts are per (file, table), so removing one site and adding another elsewhere cannot pass unnoticed.
    //   3. Never add a Waived entry to make a build green. A row that carries a secure record's content or names its
    //      participants is a child and is routed, not waived (task 146 constraint).
    //   4. KNOWN LIMITS (b2-r1, verifier b2 items 5 and 6) — shapes neither census sees. In src/server today (Grep,
    //      2026-10-02) none of them creates a listed child table or writes an owner (the keyed UpsertRequest of the spend snapshot
    //      writer was retired in ebilling-r1 task 197; the other KeyAttributeCollection uses are keyed READS or a
    //      non-child junction). A writer that needs one must list itself in UnscannedWriters (which must call the
    //      resolver) or extend the scanner with a negative control, never rely on the gap:
    //        - creates: a table name that is neither a literal nor a const (a variable / a computed entity set), a keyed
    //          construction (`new Entity(t, keyName, keyValue)` / a KeyAttributeCollection), a target-typed construction
    //          (`Entity row = new("t")`), an UpsertRequest / CreateRequest / ExecuteMultiple built elsewhere, a POST to a
    //          computed URL, string-embedded JSON;
    //        - creates with a CALLER-CHOSEN id (b2-r2, verifier b2-r1 item 5 seed 4): a row given a non-fresh id is
    //          counted only when the same member hands it to `Create(…)` / `Create…Async(…)` / `new CreateRequest
    //          { Target = … }`. Such a row UPSERTED (`UpsertAsync`, `UpsertRequest`), or handed to a create in another
    //          member or file, is not counted — and Dataverse creates on an upsert of an absent id, so a deterministic or
    //          idempotency id there evades the count (a `Guid.NewGuid()` / `Generate…Id(…)` id IS counted, see IsFreshId);
    //        - owner writes: `new KeyValuePair<string, object>("ownerid", …)`, `AddRange`, a DTO property serialized as
    //          `[JsonPropertyName("ownerid@odata.bind")]`, an owner key held in a non-const field or built at runtime
    //          (an interpolation WITH holes, `$"owner{x}"`, or a concatenation), an AssignRequest. A hole-free
    //          interpolated or verbatim key — `$"ownerid"`, `@"ownerid"`, `$@"ownerid@odata.bind"` — IS seen (b2-r2,
    //          verifier b2-r1 item 5 seed 1);
    //        - the value check follows a builder's arguments only within its own FILE (calls from another file are not
    //          seen), and its taint is name-based: a variable assigned from ANY call to a member that reaches the resolver
    //          counts as a resolution, and a later reassignment of that name from something else (`team =
    //          request.MatterId;`) does not clear it (verifier b2-r1 item 5 seed 3); an owner value is accepted when it
    //          MENTIONS one resolved name, so a conditional or coalesce whose other branch is not a resolution (`c ? other
    //          : team`, `other ?? team`) passes (seed 2 — b2-r2 refuses a value that parses a GUID from text,
    //          `Guid.TryParse` included, but not every such branch);
    //        - table resolution (uac-r2 review of spaarke-data-onboarding-r1 task 014, round 1, 2026-12-08): (i) a BARE
    //          identifier table name still falls back to another file's const of the same name (only a member access was
    //          fixed); no live mis-resolution was found. (ii) In a file already named in Seams or UnscannedWriters, a qualified
    //          table (`Type.Const`) that no longer resolves drops out SILENTLY — from this census and from the task 061
    //          registry scan alike — because EveryComputedTableCreateIsInANamedFile reports only files that are not named.
    //      Behaviour tests (SecureChildOwnership*Tests, InvoiceReviewWritePathTests, TodoGenerationAssignedToTests) pin
    //      each EXISTING writer's owner; these limits bite only on new code.
    // =============================================================================================
    /// <summary>The one waiver text for RuleSetService's sprk_ruleset, sprk_policy and sprk_policyversion creates (ebilling-r1).</summary>
    /// <remarks>ebilling-r1 task 089a (procedure model 5.1 / 5.2, ontology O1, F3-e) rewrote it: the scope review it waited on is decided
    /// (record-scoped rule sets and their rules are secure children; Procedure rule sets are not), so the waiver now covers ONLY rows
    /// that name no core record, and <see cref="WaivedRuleFamilyWritersNameNoRecordScope"/> fails the build when a waived file gains one.</remarks>
    private const string RuleSetServicePolicyWaiver =
        "ebilling-r1 RuleSetService: Procedure rule sets only (and the pre-Procedure ClientDefault / Firm sets), with their Billing-domain "
        + "policies and policy versions (CreateAsync's upload, CreateDraftRuleAsync's policy and first version, EditAsync's edit-path version, "
        + "and task 081's Procedure copy-forward version through PlanCopyForwardAsync). None of these rows names a core record: a Procedure "
        + "rule set hangs off its sprk_procedure, a billing policy off its rule set, a version off its policy, and model 5.2 rules that "
        + "Procedure rule sets are NOT secure children. Each create's owner is still decided by IRecordOwnershipResolver, through "
        + "RuleSetService.ContentOwnerContext (ForRow with no parents, EB-D-168a: the restricted-content owner team, or a refusal that "
        + "writes nothing). "
        + "Record-scoped rule sets (sprk_scope Record / Firm record, a sprk_matter / sprk_project / sprk_workassignment lookup) and their "
        + "record rules (BRR- codes) are NOT covered: they are secure children of their core record (SecureChildLineage, "
        + "OwnershipParentEntities), and every writer of one must route its owner through IRecordOwnershipResolver with that parent "
        + "(ForRow / ForChild over the row, EB-D-168) and be listed Routed in its own file. "
        + "One exception, ebilling-r1 task 117 (the O-17 sweep, model 5.2 / 12; ADR-002: no plugin, the BFF write path cleans up after a "
        + "core-record delete; ADR-036: an IScheduledJob runs it): RuleSetService.RetireUnlinkedRecordSetsAsync UPDATES record-scoped sets "
        + "whose core lookups are all null — statecode / statuscode (Inactive, Retired) on the set and sprk_enabled = No on its live Billing "
        + "policies, and nothing else: no create, no owner write, no lookup write, no Assign, no delete "
        + "(RuleSetServiceRecordSetRetireWritesStatusOnly, with must-fire and must-not-fire controls). It decides no owner, so it needs no "
        + "Routed entry; its record-scope predicate sits in RecordRuleSet, so condition (1) still holds. "
        + "Condition (1): no waived rule-set file names a record scope (WaivedRuleFamilyWritersNameNoRecordScope, with must-fire and "
        + "must-not-fire controls). Condition (2): RuleSetService never writes sprk_matter on sprk_policy, on create or update "
        + "(RuleSetServiceNoMatterScopeGuardTests and RuleSetServiceOwnerTests.NoWrittenPolicyOrVersionRowCarriesAMatter_OnCreateOrUpdate). "
        + "Condition (3): every create resolves the owner the same way (RuleSetServiceOwnerTests and ProcedureServiceTests pin the "
        + "no-parent context and the ApplyTo). Condition (4): Billing-domain rows only; Ontology-domain policies stay under the authoring "
        + "entries. "
        + "Known limit: a core lookup set on such a row outside the BFF (form edit) is not seen here; SecureChildReconciliationJob re-owns "
        + "the row under its new parent. "
        + "Permanent from 089a (2026-11-03): agreed as Pending with ontology-r1 2026-10-20, decided by model 5.2.";

    private static readonly IReadOnlyList<CensusEntry> Census = new[]
    {
        // ── Seams: shared persistence methods that refuse a row with no resolved owner team ─────────────────────
        new CensusEntry("DataverseServiceClientImpl.cs", "sprk_document", 1, Disposition.Seam,
            "CreateDocumentAsync — throws when CreateDocumentRequest.OwningTeamId is absent; every caller resolves the "
            + "team (Office save, upload finalization, email attachments, POST /api/v1/documents)."),
        new CensusEntry("DataverseServiceClientImpl.cs", "sprk_analysis", 1, Disposition.Seam,
            "CreateAnalysisAsync — throws without an owning team; AnalysisEndpoints, AnalysisResultPersistence and NdaIntakeHarness "
            + "resolve it from the document / regarding record (AppOnlyAnalysisService no longer creates one: consolidation-r1 task 066)."),
        new CensusEntry("DataverseServiceClientImpl.cs", "sprk_analysisoutput", 1, Disposition.Seam,
            "CreateAnalysisOutputAsync — throws without AnalysisOutputEntity.OwningTeamId; the output is content of its "
            + "analysis (AI output about a possibly secure document) and is owned like it."),
        new CensusEntry("DataverseServiceClientImpl.cs", "sprk_emailartifact", 1, Disposition.Seam,
            "CreateEmailArtifactAsync — refuses without the OwningTeamId request property; UploadFinalizationWorker "
            + "passes its document's team (task 146)."),
        new CensusEntry("DataverseServiceClientImpl.cs", "sprk_attachmentartifact", 1, Disposition.Seam,
            "CreateAttachmentArtifactAsync — refuses without the OwningTeamId request property; UploadFinalizationWorker "
            + "passes its document's team (task 146)."),
        // Field-mapping-server-write-path-r1 task 031 fix round 1: DataverseWebApiService.CreateEventAsync (the sprk_event POST,
        // a Seam) was deleted - POST /api/v1/events creates through RecordCreationService - so its entry is gone.

        // ── Routed: the file resolves the owner and writes it ───────────────────────────────────────────────────
        new CensusEntry("DataverseWebApiService.cs", "sprk_eventlog", 1, Disposition.Routed,
            "CreateEventLogAsync takes the owner positionally; EventsCapability resolves it as content of the event "
            + "(RecordOwnershipContext.ContentOf) for every log row it writes.",
            OwnerFile: "EventsCapability.cs"),
        new CensusEntry("ObservationMirrorMapper.cs", "sprk_analysis", 1, Disposition.Routed,
            "The mapper builds the mirrored analysis row; DataverseObservationMirror resolves its owner from the row's "
            + "parent lookups (ForChild) and skips the mirror on a refusal.",
            OwnerFile: "DataverseObservationMirror.cs"),
        new CensusEntry("CommunicationService.cs", "sprk_communication", 4, Disposition.Routed,
            "Outbound email, message and shared sends, and the external thread post (spaarke-SPA-external-access-platform-r3 "
            + "task 034, PostToRecordThreadAsync): ForChild over every parent lookup on the row (secure-if-any); a "
            + "Message filed under no record is the Direct message owner team's (UnfiledOwnership.DirectMessageTeam), any other unfiled "
            + "send keeps its creator (E1); a refusal throws before the create."),
        new CensusEntry("CommunicationService.cs", "sprk_document", 3, Disposition.Routed,
            "Archived .eml and attachment documents — content of the communication (ContentOf), resolved before the SPE "
            + "upload so a refusal leaves neither bytes nor a row."),
        new CensusEntry("CommunicationService.cs", "sprk_communicationattachment", 1, Disposition.Routed,
            "Attachment rows — content of the communication (ContentOf); a refusal writes none."),
        new CensusEntry("EmailUploadCaptureService.cs", "sprk_communication", 1, Disposition.Routed,
            "Upload capture evaluates the association BEFORE the create and owns the row from the decision's records "
            + "(secure-if-any); a refusal skips the capture."),
        new CensusEntry("IncomingCommunicationProcessor.cs", "sprk_communication", 1, Disposition.Routed,
            "Inbound email: association evaluated before the create; a refusal throws RecordOwnerUnresolvedException "
            + "and the job HOLDS the email (retry, dead-letter, administrator alert — owner amendment R3)."),
        new CensusEntry("IncomingCommunicationProcessor.cs", "sprk_document", 2, Disposition.Routed,
            "Inbound .eml archive and attachment documents — owned like the email (the owner resolved before its create)."),
        new CensusEntry("IncomingCommunicationProcessor.cs", "sprk_communicationattachment", 1, Disposition.Routed,
            "Inbound attachment rows — owned like the email (the owner resolved before its create)."),
        new CensusEntry("MessageAttachmentMaterializer.cs", "sprk_document", 1, Disposition.Routed,
            "Chat attachment document — content of the message (ContentOf), resolved before the SPE upload; a refusal is "
            + "a 409 rejection. #3880: a group message's attachment is created through EmailDocumentFilingMirror.CreateFiling, "
            + "which, while the message is Resolved, replaces that owner with the resolver's ForChild answer for the document "
            + "(filed like the message); a Direct message's keeps the ContentOf owner."),
        new CensusEntry("MessageAttachmentMaterializer.cs", "sprk_communicationattachment", 1, Disposition.Routed,
            "Chat attachment link row — content of the message, same owner as its document."),
        new CensusEntry("IpWizardRunWriter.cs", "sprk_ipwizardrun", 1, Disposition.Routed,
            "spaarke-ip-module-r1 task 037b (b1): a family wizard run row is the family's child (RecordOwnershipContext.ForChild: the basis "
            + "right is a citation, the users are not parents); a refusal writes nothing (OwnerRefused)."),
        new CensusEntry("IpWizardLinkWriter.cs", "sprk_iprightlink", 1, Disposition.Routed,
            "spaarke-ip-module-r1 task 037b (b3a; uac-r2 b3a ruling 1): the family wizard run job's fixed-body, app-only priority link "
            + "writer, a named exception to FR-27 (its only caller is the run job, IpWizardRunJobWriterGuardTests). The link is a child of "
            + "its rows (RecordOwnershipContext.ForChild, the same question as a caller-made link), so a Secure family's link is the Secure "
            + "owners'; any answer that is not Owned throws RecordOwnerUnresolvedException and the delivery is retried."),
        new CensusEntry("IpCreatingActionWriter.cs", "sprk_event", 1, Disposition.Routed,
            "spaarke-ip-module-r1 task 062 (uac-r2 rulings 2026-12-15 Q1-4, 2026-12-16 1d): the fixed-body, app-only writer of a right's "
            + "creating Action (createdonbehalfby null; its only caller is IpCreatingActionRaiser, after the acting user's AppendTo check, "
            + "IpCreatingActionWriterGuardTests). The Action is the right's child (RecordOwnershipContext.ForChild over sprk_regardingipright, "
            + "secure-if-any), so a Secure family's Action is the Secure owners'; any answer that is not Owned throws RecordOwnerUnresolvedException "
            + "and nothing is written. No requester is named, so no creator person is stamped."),
        new CensusEntry("RenewalFindingTasks.cs", "sprk_event", 1, Disposition.Routed,
            "spaarke-rules-engine-r1 task 405m: the fixed-body, app-only create of the one Task that lists what to check about a right's renewals (no "
            + "principal; its one caller is the daily renewal check, RenewalFindingTaskGuardTests). The Task is the right's child "
            + "(RecordOwnershipContext.ForChild over sprk_regardingipright), so it is owned as the engine's other Tasks of the right are; any answer "
            + "that is not Owned makes nothing. No requester is named, so no creator person is stamped."),
        new CensusEntry("IpRenewalPeriodWriter.cs", "sprk_iprenewal", 1, Disposition.Routed,
            "spaarke-ip-module-r1 task 063 (slice 063a; contract §3.3 W3, uac-r2 conditions 2026-12-17): THE app-only writer of the rules engine's "
            + "renewal period row (createdonbehalfby null; no principal; its callers pinned empty until rules task 405, "
            + "IpRenewalPeriodWriterCallerGuardTests). The row is the right's child (RecordOwnershipContext.ForChild over sprk_rightid and the family "
            + "stamp, secure-if-any), resolved at write time; an answer that is not Owned is refused (ip_renewal.owner_unresolved) and nothing is "
            + "written. No requester is named, so no creator person is stamped."),
        new CensusEntry("CommunicationParticipantIndexer.cs", "sprk_communicationparticipant", 1, Disposition.Routed,
            "Participant index rows name the people on a message — content of it (ContentOf); a refusal writes none "
            + "(best-effort index, self-heals next pass)."),
        new CensusEntry("CommunicationEnrichmentService.cs", "sprk_emailreviewlog", 7, Disposition.Routed,
            "AI review-log rows carry the message's suggestions — content of the communication (ContentOf); a refusal "
            + "throws inside the best-effort enrichment step. The seventh is the \"Submit as request\" suggestion "
            + "(spaarke-intake-pipeline-r1 task 041): the same CreateReviewLogAsync, so the same owner and refusal."),
        new CensusEntry("CommunicationProposalApplyService.cs", "sprk_emailreviewlog", 3, Disposition.Routed,
            "Apply / dismiss / undo audit rows — owner resolved BEFORE the target write; a refusal is a 409."),
        new CensusEntry("SubmitAsRequestAccept.cs", "sprk_emailreviewlog", 1, Disposition.Routed,
            "The accepted \"Submit as request\" audit row (spaarke-intake-pipeline-r1 task 041) — owner resolved BEFORE the request is created; a refusal is a 409."),
        new CensusEntry("CommunicationCreateTaskApplyService.cs", "sprk_emailreviewlog", 3, Disposition.Routed,
            "Create-task / ad-hoc / undo audit rows — owner resolved BEFORE the task is created; a refusal is a 409."),
        new CensusEntry("ThreadResolver.cs", "sprk_communicationthread", 3, Disposition.Routed,
            "Record threads (owner S6): a thread anchored to an ownership parent is owned by that record's team; a "
            + "Direct thread and the per-user master keep their creator (E2). A message joining a record thread is "
            + "re-filed under its record (ReparentAsync)."),
        new CensusEntry("ComposeCreateOnSavePromoter.cs", "sprk_document", 1, Disposition.Routed,
            "Compose promote: owned from the inherited filing links (secure-if-any) or the caller; the SPE alternate "
            + "key is NOT relaxed; a refusal writes no row and the save answers partially-recorded."),
        new CensusEntry("TaskActionCore.cs", "sprk_event", 1, Disposition.Routed,
            "AI create-task: ForChild over the stamped parents; the caller-supplied owner no longer owns a filed task "
            + "(B2: the assignee belongs in Assigned To, task 152)."),
        new CensusEntry("DurableRunRowStore.cs", "sprk_processingjob", 1, Disposition.Routed,
            "spaarke-ai-platform-consolidation-r1 task 063e: TryCreateRunAsync, the one create of a durable run (job type 7), moved from IntakeRunStore. "
            + "ForChild over the parents the row names; a run that names none is refused and nothing is written. "
            + "Its caller today is IntakeRunStore (spaarke-intake-pipeline-r1 tasks 013 and 021): the run of a service request, owned from that request "
            + "(secure-if-any); a refusal throws IntakeRunOwnerRefusedException. Unlike the Office job row it names a core record, so it is routed, not waived."),
        new CensusEntry("OnboardingStageRunCreator.cs", "sprk_processingjob", 1, Disposition.Routed,
            "spaarke-data-onboarding-r1 task 036b round 2 (uac-r2 2026-12-08): CreateRunAsync, the stage run of an onboarding batch (job type 8, "
            + "Queued), the ONLY stage-run create (the job creates none; ImportBatchStageRuns has no create). ForChild over the row's own "
            + "sprk_importbatch lookup (036a's rule: the configured batch approver team); no method takes an owner id; a refusal throws "
            + "OnboardingStageRunOwnerRefusedException and creates nothing. Replaces round 1's create in ImportBatchStageRuns.cs."),
        new CensusEntry("ImportBatchSignalClaim.cs", "sprk_processingjob", 1, Disposition.Waived,
            "spaarke-data-onboarding-r1 task 063 (ADR-004 A2 / Path C): TryClaimAsync, the receive-side ATOMIC CLAIM of a batch signal by a "
            + "consumer (the rules engine's docket build). One create of a job type 8 marker row whose primary id is derived from the consumer "
            + "and the signal key; a second create of that id is refused by Dataverse (DuplicateRecord), so the row IS the claim, held as a "
            + "lease (2026-12-13): a duplicate answers Done, Held or, once the lease expired, takes the row back with one row-version-conditional "
            + "update of its nonce, start date and status (never its owner). "
            + "It carries ids, the signal key, a nonce, a status and dates only (no content, no participants) and is never shown to a person, so it "
            + "is a transport marker like the ACS thread-key mapping row, not a record of the batch's audience: it names no owner and no "
            + "person (the creating application identity owns it). It is a type 8 row of the batch, so it IS visible to readers that list the "
            + "batch's job rows: it is never a stage run (its stage is signal-{type} and its key starts onb-sig:), and the batch approval's "
            + "stage run query excludes it through ImportBatchStageRuns.IsSignalClaim (review F2). On a duplicate id the claim reads createdby "
            + "and accepts only its own application user's row (ONBOARDING_SIGNAL_CLAIM_FOREIGN_ROW otherwise). Waiver ACCEPTED by uac-r2 "
            + "on 2026-12-13, on that condition.",
            WaiverKind.Permanent),
        new CensusEntry("OnboardingBatchCreateService.cs", "sprk_importbatch", 1, Disposition.Waived,
            "spaarke-data-onboarding-r1 task 048 (uac-r2 2026-12-08/09, owner D-ON-24): CreateAsync, the ONLY create of an import batch "
            + "(POST /api/admin/onboarding/batches). Like the Console door's service request it is a non-secure ROOT that names no parent "
            + "record: its owner is still the resolver's answer (ForChild over the row; the resolver's table rule gives the configured batch "
            + "approver team, bound by its id; OwnerWriteEntry below), no method takes an owner id, and a refusal creates nothing (409 "
            + "ONBOARDING_OWNER_UNRESOLVED). It is never Secure-owned (the table rule returns before any fallback and the row has no parent), "
            + "so it is not in the Secure Record Owner role set; it IS in the creator-person set (StampedOutsideCodifiedChildren).",
            WaiverKind.Permanent),
        new CensusEntry("RunRecorder.cs", "sprk_processingjob", 1, Disposition.Routed,
            "spaarke-rules-engine-r1 task 401: StartAsync, the run record of one rules evaluation (job type RulesEvaluation, deterministic id). "
            + "Owned through RecordOwnershipContext.ContentOf over its source Action (sprk_event): the Action's team, the teams of the records it is filed under, or the "
            + "creator only while the Action is unfiled; a refusal throws RulesRunOwnerRefusedException and creates nothing. No person asked (the engine)."),
        new CensusEntry("IpProcessingJobStore.cs", "sprk_processingjob", 2, Disposition.Waived,
            "spaarke-ip-module-r1 (PCT filing date, slice 3): the change request of a right's filing date, parent or filing type (job type 10), owned by the "
            + "Secure Record owner team. KeepBeforeChangeAsync: a row of the application's own store, the second change request of a parent change whose owner was not settled. "
            + "RowForTransaction: in the transaction of the change it is about (the base-date change, a key-field change with another "
            + "parent, filing type or filing date, a late move of a creating Action). Without exactly one team nothing is written.",
            WaiverKind.Permanent),
        new CensusEntry("RunRecorder.Candidate.cs", "sprk_processingjob", 1, Disposition.Waived,
            "spaarke-rules-engine-r1 tasks 500b and 405as: OpenSecureTeamRowAsync, for the register entry of a docket candidate and for the tries of finishing "
            + "a close (job type RulesEvaluation, deterministic ids): a row of the application's own store, created before what it is about. An entry holds ids, "
            + "codes and states only and names no person. The tries hold ids, a code, the number of tries and one value of the close, and name no person. "
            + "Its shape: RunRowLines.",
            WaiverKind.Permanent),
        new CensusEntry("DurableRunStore.cs", "sprk_processingjob", 1, Disposition.Waived,
            "spaarke-ai-platform-consolidation-r1 task 063h: OpenDocumentRunRowAsync, a workflow's run over documents (job type 7, harness key wf:{key}, fixed id): "
            + "a row of the application's own store, created before the run it records. It is always owned by the Secure Record owner team; its documents and its "
            + "starter are in its state column only. The ownership resolver is asked over every document first, and a refusal writes nothing. Its shape: RunRowLines.",
            WaiverKind.Permanent),
        new CensusEntry("RunRecorder.TaskChoice.cs", "sprk_processingjob", 1, Disposition.Seam,
            "spaarke-rules-engine-r1 task 408b-2: CreateTaskChoiceRowAsync, the Tasks a person left out when recording an Action (job type RulesEvaluation, "
            + "deterministic id): owned by the team its caller resolved for the Action itself; throws without one, and the write answers owner undecided."),
        new CensusEntry("RunRecorder.CloseChoice.cs", "sprk_processingjob", 1, Disposition.Routed,
            "spaarke-rules-engine-r1 task 408b-2: OpenCloseChoiceAsync, the record of a close with the Tasks a person left out at it (job type RulesEvaluation, "
            + "deterministic id): owned through RecordOwnershipContext.ContentOf over the source Action, as the completion Action of that close is; without a team nothing is written."),
        new CensusEntry("RunRecorder.Deletion.cs", "sprk_processingjob", 1, Disposition.Waived,
            "spaarke-rules-engine-r1 task 405an (uac-r2 2026-12-26): DeletionMarkRequest, the mark that a person deleted an Action or the Action of a "
            + "renewal period (job type RulesEvaluation, fixed id), created in the delete's own transaction and so not through RecordCreationService. It "
            + "holds ids, a period, the key of an outcome and a moment, no name and no business text. Its owner is the Secure Record owner team (SecureTeamRunRow, RunRowLines); "
            + "without that one team nothing is prepared, so nothing is written or deleted.",
            WaiverKind.Permanent),
        new CensusEntry("InquiryReplyTodoCreator.cs", "sprk_todo", 1, Disposition.Routed,
            "Ontology task 071 (D-111): the \"Record the outcome of the budget inquiry\" To Do raised when a reply arrives: ForChild "
            + "over the matter it is filed against (secure-if-any); the person it is for is Assigned To (task 152's rule); a "
            + "refusal creates nothing and is logged (email capture never fails on it)."),
        new CensusEntry("DocumentCheckoutService.cs", "sprk_fileversion", 1, Disposition.Routed,
            "A file version is content of its document (ContentOf); a refusal is a 409 and nothing is written."),
        // Field-mapping-server-write-path-r1 task 030a: POST /api/office/todo creates its sprk_todo through RecordCreationService
        // (the unified create decides the owner from the record regarding and the carriers), so OfficeService.cs's entry is gone.
        new CensusEntry("TodoGenerationService.cs", "sprk_todo", 1, Disposition.Routed,
            "Generated to-dos are owned from their source event (ownershipSource); a refusal counts the rule failed."),

        // ── Task 146 b2 (verifier AC10): create-by-upsert sites the scanner now sees (a PATCH of a fresh id) ─────────
        // ebilling-r1 050a (D-134): the invoice confirm no longer creates sprk_invoice (its create-by-upsert entry is gone); the
        // submission job creates it (UnscannedWriter InvoiceSubmissionPersister.cs below). No confirm path creates an invoice; other
        // sprk_invoice creators remain on purpose (task 013: ChildRecordEndpoints CreateTables via RecordCreationService since task 017,
        // the chat create_record tool, the decision route).
        new CensusEntry("InvoiceSubmissionService.cs", "sprk_invoicesubmission", 1, Disposition.Routed,
            "ebilling-r1 task 044 (FR-17): the submission row is built here and created by TrackingNumberAllocator with its number "
            + "(D-87). Its owner is ResolveOwnerAsync ForParents over the one core record it is filed against (secure-if-any) and "
            + "applied with RecordOwnerResolution.ApplyTo; an unresolved owner refuses (409) before the PDF is staged (task 092: to "
            + "the Finance file store, no SPE document) or any write."),

        // ── Waived─────────────────────────────────────────────────────────────────────────────────────────────
        new CensusEntry("DirectThreadAccessService.cs", "sprk_communicationthread", 1, Disposition.Waived,
            "A Direct (two-party) thread has no regarding record and is private by per-participant shares — per-user by "
            + "design (task 146 constraint 'per-user artifacts'; escalation E2).",
            WaiverKind.Permanent),
        new CensusEntry("IntakeRequestSubmitService.cs", "sprk_servicerequest", 1, Disposition.Waived,
            "spaarke-intake-pipeline-r1 task 022 (FR-14): the Console door's request is a ROOT that names no parent record at create (the "
            + "chat-session upload is the only input; the file is filed on the request afterwards, not the request on a record). Like "
            + "ExternalIntakeEndpoints (UnscannedWriters: the Front Door's own request, owned by the requester's business unit default "
            + "team) it is owned by the acting user's default team, resolved by the one owner question BEFORE the create "
            + "(RecordOwnershipContext WhenUnfiled = ActingUserTeam; OwnerWriteEntry below); a refusal creates nothing (403 / 500). It is "
            + "never a secure child, so it is not in the Secure Record Owner role set or the creator-person set; the requester is recorded on "
            + "the run (sprk_initiatedby) and the document (sprk_createdbyperson). OWNER DECISION NEEDED if a Console request may be "
            + "filed under a secure record later: then it becomes Routed and needs the role-set and creator-person columns. Task 040: the same "
            + "create serves the email door, where nobody is signed in: the request is owned by the default team of the MAILBOX's business "
            + "unit (the resolver's own-row question over sprk_communicationaccount), and a refusal creates nothing and retries the job.",
            WaiverKind.Permanent),
        new CensusEntry("DataverseServiceClientImpl.cs", "sprk_processingjob", 1, Disposition.Waived,
            "An Office job-tracking row (status and progress), authorized by its sprk_initiatedby creator lookup and "
            + "read app-only; not a child of any root in live metadata.",
            WaiverKind.Permanent),
        new CensusEntry("InvoiceSubmissionService.cs", "sprk_document", 1, Disposition.Waived,
            "ebilling-r1 task 095 (review K2): ResolveCommunicationFilingAsync's in-memory probe of a document linked only to the "
            + "communication, handed to the filing walk, which reads its columns; it is never written, so there is no row to own.",
            WaiverKind.Permanent),
        new CensusEntry("EngineEventCreator.cs", "sprk_event", 1, Disposition.Waived,
            "spaarke-rules-engine-r1 task 404 (uac-r2 accepted 2026-12-10): probe passed to AssignedToDefaults, never written. DecideAssigneeAsync's in-memory row handed to AssignedToDefaults.ApplyAsync, which only "
            + "sets sprk_assignedto on it; it is never written, so there is no row to own. The engine row itself is created through "
            + "RecordCreationService (the ownership resolver over the source Action).",
            WaiverKind.Permanent),
        new CensusEntry("OfficeService.cs", "sprk_document", 2, Disposition.Waived,
            "spaarkeai-word-add-in-r1 task 155b-2: DecideEmailSaveFilingAsync's two in-memory rows, never written — the probe .eml the "
            + "create helper plans (EmailDocumentFilingMirror.CreateFiling.PlanAsync) and the staged row its Access Permission decision "
            + "reads (DecideAccessOnlyAsync). The .eml itself is created by OfficeDocumentPersistence (G1/G3/G6 of OfficeDocumentSaveGuardTests), "
            + "team-owned by the owner question the save asks before any write, so there is no row here to own.",
            WaiverKind.Permanent),
        // ebilling-r1 (waiver agreed with spaarke-ontology-platform-r1 2026-10-20; task 089a narrowed it to Procedure rule sets and made
        // it Permanent, model 5.2): the census keys on (file, table), so the one waiver is two entries with one text: sprk_policy (1
        // site: CreateDraftRuleAsync's policy) and sprk_policyversion (3 sites: CreateDraftRuleAsync's first version, EditAsync's edit-path
        // version created with the caller-chosen id VersionIdFor, and the copy-forward version). Task 116 retired RuleSetService.CreateAsync
        // (the uploaded rule set), so RuleSetService.cs creates no sprk_ruleset; a Procedure's set is ProcedureService's UnscannedWriter below.
        new CensusEntry("RuleSetService.cs", "sprk_policy", 1, Disposition.Waived, RuleSetServicePolicyWaiver, WaiverKind.Permanent),
        new CensusEntry("RuleSetService.cs", "sprk_policyversion", 3, Disposition.Waived, RuleSetServicePolicyWaiver, WaiverKind.Permanent),
        // ebilling-r1 task 086 (procedure model 5.2/9.1): the invoice Stored File joins the secure family as a leaf child of sprk_invoice.
        new CensusEntry("StoredFileService.cs", "sprk_storedfile", 1, Disposition.Routed,
            "ebilling-r1 task 086: BuildRow is the one sprk_storedfile create. Its owner is a resolution handed in and written with ApplyTo "
            + "(a refused owner throws, nothing is written): StageCreateFlipAsync asks the row's own question (OwnerQuestionOf: ForRow over "
            + "sprk_storedfile and the lookups BuildRow writes) with the caller as RequestedBy and refuses OwnerUnresolved before any stage or "
            + "write; the Submit Invoice persister passes its one StoredFileOwnerContext resolution (ForRow for sprk_storedfile over the "
            + "invoice's core record), so the file is owned with its invoice (uac-r2 194b R4b-2: an ordinary answer is the restricted-content team)."),
        // ebilling-r1 task 089b (procedure model 5.1 / 6.2 / 6.3, EB-D-168): a Procedure assignment or rule Exclude is a secure child of its core record.
        new CensusEntry("ProcedureAssignmentService.cs", "sprk_procedureassignment", 1, Disposition.Routed,
            "ebilling-r1 task 089b/089c: AssignmentCreateAsync is the one sprk_procedureassignment create (assign, pin, exclude a Procedure; "
            + "exclude or change a rule). It builds the row, asks the row's own question (RecordOwnershipContext.ForChild: the core record is its "
            + "one parent, the Procedure, pinned version and excluded rule are citations) with the caller as RequestedBy, refuses before any write "
            + "when no team is resolved, and writes the answer with ApplyTo (a hard-deny table: an ordinary record's row goes to the "
            + "restricted-content owner team)."),
        // ebilling-r1 task 089c (procedure model 5.2 / 6.3, EB-D-168, 089a K1): the change-rule writer of a record's record-scoped set, its
        // record rule and that rule's versions. Listed Routed, so RuleFamilyWaiverProblems checks the file asks the resolver.
        new CensusEntry("ProcedureAssignmentService.cs", "sprk_ruleset", 1, Disposition.Routed,
            "ebilling-r1 task 089c: RecordRuleSetCreateAsync is the one record-scoped sprk_ruleset create (a change rule's stage 1). It builds "
            + "the set with its one core-record lookup and record scope (RecordRuleSet.RequireOneHome), asks the row's own question "
            + "(ForChild: the core record is its one parent; the firm is no ownership parent) with the caller as RequestedBy, refuses before any "
            + "write when no team is resolved, and writes the answer with ApplyTo."),
        // spaarke-rules-engine-r1 task 210 (FR-13): the rules release import writes the release's Official-scope manifest row.
        new CensusEntry("ReleaseImporter.cs", "sprk_ruleset", 1, Disposition.Routed,
            "spaarke-rules-engine-r1 task 210: CreateRowAsync is the one release-row create (POST /api/rules/releases, SystemAdmin). The row is an Official "
            + "Docketing rule set with no record lookup, so its owner question is the row's own (RuleSetService.ContentOwnerContext: ForRow on the "
            + "hard-deny sprk_ruleset, the caller's object id as RequestedBy), asked of IRecordOwnershipResolver before any write; a refusal ends the "
            + "import with the resolver's own code and nothing is written (ReleaseImporterTests.OwnerRefused_NothingWritten). The answer is written with ApplyTo."),
        // spaarke-rules-engine-r1 task 418: the docketing settings admin service (SystemAdmin + the docketing administrator marker).
        new CensusEntry("DocketingSettingsService.cs", "sprk_policy", 1, Disposition.Routed,
            "spaarke-rules-engine-r1 task 418: EnsureSeededAsync is the one DK-SETTINGS sprk_policy create, only when no Docketing-domain DK-SETTINGS "
            + "policy exists (the seeder's fixed id, so a second policy is never made). The row has no record lookup, so it asks its own question "
            + "(ForRow on sprk_policy, the caller as RequestedBy) of IRecordOwnershipResolver before any write; a refusal returns 409 "
            + "owner_unresolved and nothing is written (DocketingSettingsServiceTests). The answer is written with ApplyTo."),
        new CensusEntry("DocketingSettingsService.cs", "sprk_policyversion", 1, Disposition.Routed,
            "spaarke-rules-engine-r1 task 418: CreateVersionAsync is the one settings-version create (the seeded v1 and each proposal, not in force "
            + "until apply). It asks ForRow on sprk_policyversion with its policy (sprk_policy lookup) as the ownership parent and the caller as RequestedBy, refuses before any write (409 owner_unresolved), "
            + "and writes the answer with ApplyTo."),
        new CensusEntry("ProcedureAssignmentService.cs", "sprk_policy", 1, Disposition.Routed,
            "ebilling-r1 task 089c: RecordRuleCreateAsync is the one record-rule sprk_policy create (a change rule's stage 2, after its set "
            + "exists). It asks the row's own question (ForChild: the record-scoped set is its parent, so the rule follows its record) with the "
            + "caller as RequestedBy, refuses before any write when no team is resolved, and writes the answer with ApplyTo."),
        new CensusEntry("ProcedureAssignmentService.cs", "sprk_policyversion", 1, Disposition.Routed,
            "ebilling-r1 task 089c: RecordRuleVersionCreateAsync is the one record-rule sprk_policyversion create (a change rule's stage 3, "
            + "after its policy exists). It asks the row's own question (ForChild: the record rule is its parent; the base version it names in "
            + "sprk_basedonversion is no ownership parent) with the caller as RequestedBy, refuses before any write, and writes it with ApplyTo."),
        // WorkAssignmentEndpoints.cs's sprk_workassignment create is gone: task 166 deleted the caller-less route (S-76,
        // owner round 10 item 1), so its Pending waiver went with it (batch-4 integration).

        // ── Task 182 (ontology child-record contract C7, audit F4): the ontology writers, as they stand at the head of
        // docs/ontology-platform-design. Each entry says what the code does TODAY. A Pending waiver is not a way
        // to turn the build green: it names the ontology task that routes the writer (contract §4), and that task
        // moves its entry to Routed when it lands (142 moved the Decision Record's, 143 the Signal's). ─────────────────────────────────────
        new CensusEntry("DecisionActionExecutors.cs", "sprk_budgetrevision", 1, Disposition.Routed,
            "Ontology task 044 (D-33/D-38): ReviseBudgetExecutor resolves the revision's owner through "
            + "IRecordOwnershipResolver in its preflight (secure-if-any over the matter and the budget), refuses before any "
            + "write when no owner is resolved, and writes the answer onto the row with ApplyTo before the create."),
        new CensusEntry("DecisionRecordWriter.cs", "sprk_decisionrecord", 1, Disposition.Routed,
            "Ontology task 142 (contract C1/C2/C3/C9, audit F1/F2/F3): WriteAsync files the record under its subject through "
            + "the shared regarding builder, stamps it from the subject (CoreAncestorResolver), and writes "
            + "RecordOwnershipResolver's answer over EVERY parent (the core record, the record's subject, every derived core "
            + "and every resolved Signal's subject) onto the row with ApplyTo, with the deciding user as RequestedBy; a "
            + "refusal or a fault writes nothing. A personal no-core To Do's record goes to its Assigned To's business-unit "
            + "team (D-134), with secure-parent precedence. The commit route refuses a record whose Signals span two secure "
            + "families (#1778) before any write. Ontology task 042: WriteGateDecisionAsync (the communications gate's decision, "
            + "authorize and deny) reaches the SAME single create (CreateAsync, pinned by DecisionRecordContextImmutabilityTests) "
            + "and the SAME owner answer over the core, the communication and every derived core; it asks with no requester. "
            + "Ontology task 042b (D-169): a user-owned gate record of an UNFILED communication is then shared Read with the "
            + "communication's internal sharees (GateDecisionRecordSharing, never a team-owned or secure record); filing the "
            + "communication re-owns it to the resolver's team, reads the owner back, and only then revokes those shares."),
        new CensusEntry("SignalWriter.cs", "sprk_signal", 1, Disposition.Routed,
            "Ontology task 143 (contract C3, audit F2/F3, D-130): BuildEntity writes RecordOwnershipResolver's answer over the "
            + "Signal's parents (its core record, its subject and every core-ancestor stamp) onto the row with ApplyTo, with "
            + "the requesting person as RequestedBy (null for every job-raised Signal). A no-core Signal takes the same "
            + "resolver over its subject, and a personal no-core To Do's Signal goes to its Assigned To's business-unit team "
            + "(D-134, PersonalToDoAssignee) with secure-parent precedence. A refusal, or an answer that names no team, writes "
            + "nothing; no owningbusinessunit is written. The job's no-core follow re-owns through SecureChildReconciler."
            + "ReownOrdinaryRowAsync (UAC task 183)."),
    };

    /// <summary>
    /// Writers whose create or re-file the scanner cannot see. Each must still call the resolver.
    /// </summary>
    private sealed record UnscannedWriter(string FileName, string Shape, string Reason);

    private static readonly IReadOnlyList<UnscannedWriter> UnscannedWriters = new[]
    {
        new UnscannedWriter("InvoiceSubmissionPersister.cs",
            "transaction CreateRequests of sprk_invoice (via 014's BuildInvoiceCreateRequest), sprk_billingevent and sprk_invoiceapproval rows built with deterministic ids, "
            + "and (task 092) an upload's sprk_storedfile row (via StoredFileService.BuildRow, deterministic id StoredFileIds.ForUpload), "
            + "and (task 094) a Submit Invoice source's copy row (via StoredFileService.BuildRow, deterministic id StoredFileIds.ForSourceVersion)",
            "ebilling-r1 task 049 part C: ResolveOwnerAsync ForParents over the submission's one core record (secure-if-any), applied with "
            + "RecordOwnerResolution.ApplyTo to every row (BuildRow applies the same owner to the Stored File); an unresolved owner refuses "
            + "before the transaction, so nothing is created."),
        new UnscannedWriter("InvoiceLineDecisionService.cs",
            "transaction UpsertRequests of sprk_invoicecorrection rows built with deterministic ids (the Accepted-in-bulk rows)",
            "ebilling-r1 task 100: ResolveOwnerAsync ForParents over the invoice's one core record (secure-if-any), applied with "
            + "RecordOwnerResolution.ApplyTo to every row; an unresolved owner refuses before the first write, so nothing is created."),
        new UnscannedWriter("InvoiceCorrectionService.cs",
            "transaction UpsertRequest of one sprk_invoicecorrection row (Corrected or Confirmed individually) built with a deterministic id",
            "ebilling-r1 task 101 part B1: ResolveOwnerAsync over the row's own question (RecordOwnershipContext.ForChild, the same one the "
            + "secure-child reconciler asks), applied with RecordOwnerResolution.ApplyTo; an unresolved owner refuses before the write, so nothing is created."),
        // ── spaarke-rules-engine-r1 task 413a-2 (D4): sprk_rulesimulation is a writer-only registry table (CreatedOnlyByItsWriter); not a
        // child table (uac-r2 review 10.2: no census, lineage or secure-role entry), so it is named here as its typed writer ──────────────
        new UnscannedWriter("ChangeSetStore.cs",
            "app-only create of one sprk_rulesimulation row (a recalculation change set) with a deterministic id from the run id",
            "spaarke-rules-engine-r1 task 413a-2b (D6): ResolveOwnerAsync over RecordOwnershipContext.ForRulesChangeSet(sprk_rulesimulation) "
            + "(ChangeSetStore.OwnerQuestionOf: no parent, no caller; the customer's restricted-content owner team above the application user's "
            + "own business unit), asked at write time, applied with RecordOwnerResolution.ApplyTo; a refusal writes nothing. The report is a "
            + "Stored File created through StoredFileService.CreateRulesChangeSetReportFileAsync, asked the same question for sprk_storedfile "
            + "(RulesChangeSetOwnerCallerGuardTests)."),
        // ── spaarke-rules-engine-r1 task 412: sprk_docketreminder is a writer-only registry table, owned like a rules change set. It holds a
        // lookup to its Task but is deliberately NOT in SecureChildLineage or ChildTables (uac-r2 ruling 2026-12-22): no person holds Read on it,
        // so nothing needs to follow the Task when it turns Secure or is re-owned. Do not add it there; giving a person Read reopens the ruling ──
        new UnscannedWriter("ReminderStore.cs",
            "app-only create of one sprk_docketreminder row per (Task, offset, due date, recipient key), held to one by the table's unique key: the delivery log (task 412) and a person's snooze, suppression or override (#4473)",
            "spaarke-rules-engine-r1 task 412 (uac-r2 ruling 2026-12-22): ResolveOwnerAsync over RecordOwnershipContext.ForRulesReminder "
            + "(ReminderStore.OwnerQuestionOf: no parent, no caller; the customer's restricted-content owner team), asked at write time, applied "
            + "with RecordOwnerResolution.ApplyTo; a refusal writes nothing: the delivery job retries, a person's request is a 503 (RulesChangeSetOwnerCallerGuardTests)."),
        new UnscannedWriter("InvoiceAdjustmentService.cs",
            "transaction CreateRequest of one sprk_billingevent Adjustment line built with a deterministic id",
            "ebilling-r1 task 102: ResolveOwnerAsync ForParents over the invoice's one core record (secure-if-any), applied with "
            + "RecordOwnerResolution.ApplyTo to the row; an unresolved owner refuses before the write, so nothing is created."),
        new UnscannedWriter("InvoiceLineAddService.cs",
            "transaction CreateRequest of one sprk_billingevent Fee or Expense line built with a deterministic id (ExtractionProvenance.AddedLineIdFor)",
            "ebilling-r1 task 164: ResolveOwnerAsync over the row's own question (RecordOwnershipContext.ForChild), applied with "
            + "RecordOwnerResolution.ApplyTo; an unresolved owner refuses before the write, so nothing is created."),
        new UnscannedWriter("ExternalProjectDataEndpoints.cs", "Web API POST to a computed URL (document, event, to-do)",
            "The external routes resolve the root's owner before the create; ExternalDataService refuses an empty team."),
        new UnscannedWriter("ExternalIntakeEndpoints.cs", "Web API POST of a sprk_servicerequest (the Legal Front Door intake)",
            "A service request is a root with no parent, so the owner is the default team of the business unit that owns the "
            + "requester's contact (target = the contact; owner decision 2026-10-11, I-6), resolved before the create; "
            + "unresolved refuses with 500 EXT_INTAKE_OWNER_UNRESOLVED and ExternalDataService refuses an empty team."),
        new UnscannedWriter("EventsCapability.cs", "seam caller (CreateEventLogAsync)",
            "The event row is created by RecordCreationService (field-mapping task 031), which decides its owner; the audit row takes the "
            + "owner the service wrote. The re-file route (PUT /{id}) was deleted by task 159 (owner round 10 item 1). spaarkeai-mcp-bff-api-r2 task 006 moved the create and complete bodies out of EventEndpoints.cs into this file."),
        new UnscannedWriter("AnalysisEndpoints.cs", "seam caller (CreateAnalysisAsync)",
            "Promote resolves the owner from the document and regarding record; create goes through RecordCreationService (field-mapping "
            + "task 031). A refusal is a 409 (the fork route was deleted by task 162)."),
        new UnscannedWriter("AnalysisResultPersistence.cs", "seam caller (CreateAnalysisAsync, CreateAnalysisOutputAsync)",
            "Outputs are owned like their analysis; a refusal skips the analysis and its outputs."),
        new UnscannedWriter("NdaIntakeHarness.cs", "seam caller (CreateAnalysisAsync, CreateAnalysisOutputAsync, CreateDocumentAsync)",
            "spaarke-intake-pipeline-r1 task 015: the NDA review regarding its service request and of the submitted draft, its clause "
            + "table, and the output documents, each owned from ForChild over its own lookups (secure-if-any) before the create; a "
            + "refusal throws before anything is created. Deterministic ids; a row found at one is used only when its provenance holds."),
        new UnscannedWriter("DataverseObservationMirror.cs", "owner of ObservationMirrorMapper's row",
            "ForChild over the mirrored row; a refusal skips the mirror."),
        new UnscannedWriter("UploadFinalizationWorker.cs", "seam caller (CreateDocumentAsync, artifact creates)",
            "Office upload documents and their artifacts carry the resolved / carried team."),
        new UnscannedWriter("DataverseDocumentsEndpoints.cs", "seam caller (POST)",
            "The created document carries the resolved team; the PUT re-file runs through DocumentRefileCore (task 159)."),
        new UnscannedWriter("DocumentRefileCore.cs", "document re-file core (ReparentAsync)",
            "Task 159 (word-add-in-r1): an update that files the document under a record is a reparent, in the one document re-file core."),
        new UnscannedWriter("IpKeyFieldChange.ParentMove.cs", "version-conditional write of an IP right's or family's key fields",
            "spaarke-ip-module-r1 task 030: the family is a secure root, so a right's family move (sprk_familyid, with its "
            + "sprk_regardingipfamily stamp) is a re-file: ReparentAsync decides the right's owner over the new family BEFORE the "
            + "application's transaction runs inside it, and refuses without writing. The transaction also writes the first filing right of the family "
            + "the right leaves back as read, a cross-reference that files nothing. The other key fields (office, filing type, numbers, IP "
            + "type) are lookups to reference rows and scalars: no ownership parent, so they file nothing."),
        // (RecordMatchEndpoints.cs — the associate-record re-file — left with its routes: task 164, owner round 10 item 1.)
        new UnscannedWriter("DataverseUpdateHandler.cs", "generic update re-file (EntityReference values)",
            "An EntityReference onto a parent of a child table is a reparent."),
        new UnscannedWriter("UpdateRecordActionCore.cs", "generic update re-file (lookups)",
            "A lookup onto a parent of a child table is a reparent."),
        new UnscannedWriter("IncomingAssociationResolver.cs", "communication re-file (regarding writes)",
            "Filing a communication under a record re-derives its owner before the regarding is written."),
        new UnscannedWriter("CommunicationService.cs", "explicit respond-into-thread stamp",
            "Joining a record thread files the message under the thread's record (shared ThreadResolver step)."),

        // ── task 146 r2: the chat tools that write AS THE USER (verifier items 2 and 6) ──────────────────────────────
        new UnscannedWriter("DataverseCreateRecordHandler.cs", "run-as-user POST to a computed entity set (any table)",
            "Owner S1 (1) / G5: a CHILD row filed under a record is checked as the caller, then created by the APPLICATION "
            + "owned by the resolver's team (RecordCreationService.CreateAsync since field-mapping task 017, 2d-3); any other "
            + "table filed under a SECURE record is refused."),
        new UnscannedWriter("EmailDraftToolHandler.cs", "run-as-user POST of a sprk_communication draft",
            "Owner S1 (1) / G5: a draft filed under a record is created by the APPLICATION owned by the resolver's team, the "
            + "drafter recorded as sprk_sentby; an unfiled draft is still created as the user (E1). Since field-mapping task "
            + "017 (2d-4) through RecordCreationService.CreateAsync (as the caller)."),
        new UnscannedWriter("OwnedChildWrite.cs", "run-as-user re-file PATCH of a child, then its owner re-derived (RefileAsync)",
            "The shared re-file core (unified-access-control-r2's): the caller's own PATCH, then ReparentAsync. Its create "
            + "half (the chat tools' owned create, OwnedChildWrite.CreateAsync) was deleted in field-mapping task 017 (2d-5); "
            + "every owned create now runs through RecordCreationService."),
        new UnscannedWriter("RecordCreationService.cs", "app-only create-by-upsert of any registered table (task 013, FR-06)",
            "The unified create (Services/RecordCreation): the table is a parameter, so the scanner sees no create site; the "
            + "owner is the resolver's (DecideOwnerAsync) or the secure-create plan's named team, after the as-the-caller checks."),
        new UnscannedWriter("RecordUpdateService.cs", "run-as-user PATCH of any table (lookups allowed)",
            "A lookup change on a CHILD table is a re-file (ReparentAsync: the caller's PATCH, then the owner assigned and "
            + "read back); any other table moved under a SECURE record is refused. Since task 147 r1 through the shared "
            + "OwnedChildWrite.RefileAsync. #1616: a project's BFF-managed (field-secured) pair is written update-only by the "
            + "application after the caller's AppendTo/Write/Append checks, conditioned on the row version (task 195: ProjectMatterFiling.FileAsync); "
            + "the owner is never written there. Task 041 (spaarkeai-mcp-bff-api-r3) moved this write out of "
            + "DataverseUpdateRecordHandler into RecordUpdateService, shared with the Copilot record tools, whose versioned PATCH "
            + "refuses every reparentable child, so it never re-files."),

        // ── task 147 r1 (owner round 28 item 1): the browser's child writers, through the BFF ─────────────────────────
        new UnscannedWriter("ChildRecordEndpoints.cs", "app-only create (G5) + run-as-user re-file PATCH of a child table",
            "POST /api/v1/child-records/{table}: RecordCreationService.CreateAsync since field-mapping task 017 (the ONE "
            + "server create: as-the-caller checks, the resolver's owner or the secure-create plan's named team, the app-only "
            + "create, then the post-create steps). PATCH /api/v1/child-records/{table}/{id}, /api/v1/events/{id}/filing and "
            + "/api/communications/{id}/filing: OwnedChildWrite.RefileAsync (ReparentAsync); a PATCH that files nothing is the "
            + "caller's own update. Task 195: PATCH .../sprk_project/{id} takes the filing pair only, written by "
            + "ProjectMatterFiling.FileAsync (the application, version-conditioned; the owner is never written there)."),

        // ── #2084 (owner round 102 item 4, option A3 agreed with spaarke-ontology-platform-r1) ─────────────────────────
        new UnscannedWriter("OntologyAdminAuthoringService.cs",
            "run-as-user POSTs to computed entity sets (sprk_policies, sprk_policyversions) + the publish's scope PATCH of sprk_policy.sprk_matter",
            "PUBLISH (PublishVersionAsync): IRecordOwnershipResolver decides the new version's owner (secure-if-any over the rule, its "
            + "stored matter and the requested matter) BEFORE the version POST, the end stamp and the pointer/scope PATCH. The Secure "
            + "team answer is a 409 ontology.admin.rule_held_secure with nothing written (the caller has no Assign on the table and "
            + "user roles are not widened); an ordinary answer binds no owner, so the version stays the caller's; a refusal or fault "
            + "is a 503 with nothing written. SAVE (SavePolicyAsync, the rule and its first version in one deep insert) is WAIVED "
            + "(Permanent, agreed with ontology): the rule is created as the caller, author-owned, because CheckScopeAsync refuses a "
            + "Secure or Restricted matter scope before the create, so a new rule is never filed under a Secure matter; one whose "
            + "matter turns Secure later is re-owned by SecureChildReconciler and the two-minute SecureChildReconciliationJob."),
        // ── ebilling-r1 task 089a (model 5.2): sprk_ruleset is a census table, and a Procedure's rule set is built by a helper in
        // another file (RuleSetService.NewProcedureRuleSet, a two-argument construction) and created through a CreateRequest batch ──
        new UnscannedWriter("ProcedureService.cs",
            "CreateRequest batch of a Procedure and its sprk_ruleset (RuleSetService.NewProcedureRuleSet, caller-chosen id)",
            "CreateAsync asks IRecordOwnershipResolver two questions before anything is written: the Procedure is the "
            + "customer's restricted-content owner team's (ProcedureService.OwnerQuestionOf, ISS-080) and its rule set is a hard-deny row "
            + "(RuleSetService.ContentOwnerContext, EB-D-168a: the restricted-content owner team); a refusal of either writes nothing. "
            + "A Procedure rule set names no core record, so it is not a secure child (model 5.2) and falls under the RuleSetService "
            + "waiver's conditions (WaivedRuleFamilyWritersNameNoRecordScope scans this file too)."),
        // ── ebilling-r1 #4482: sprk_ratecard is registered (its publish stamp), so the typed writer that always created it is named here ──
        new UnscannedWriter("RateCardImportService.cs",
            "creates of a Draft sprk_ratecard with its rates (the import), and the copy planned for a Procedure's next version (PlanCopyForwardAsync)",
            "ImportAsync asks IRecordOwnershipResolver with no parents (CardOwnerContext: a card is reusable, not a core record's child) and "
            + "refuses before anything is written when no owner resolves; the copy takes the owner its caller resolved the same way. The card "
            + "names no core record, so it is not a secure child."),
        // ── spaarke-ontology-platform-r1 task 042b (D-169): the gate Decision Record follows its communication's filing ──────
        new UnscannedWriter("GateDecisionRecordSharing.cs", "AssignRequest re-own of a filed communication's gate Decision Record",
            "Called once per communication re-file from SecureChildReconciler.AfterRefileAsync (after UAC's own steps; 042b round 2). "
            + "ReownAfterFilingAsync asks IRecordOwnershipResolver over the communication and the record's core stamps "
            + "(KeepCreatorUnlessTargetIsTeamOwned); a secure answer is left to SecureChildReconciler, Unchanged or a refusal "
            + "keeps the user owner and its shares. The assign is read back before any share is revoked. uac-r2 task 198 Part E "
            + "(ontology D-215): a gate record of an unfiled Direct-team-owned message is assigned to the Direct-message owner team "
            + "(ReownToDirectAsync: at write, on a grant of the message, and on a re-file that unfiles it back to Direct), read back "
            + "before its participants are granted and any other share revoked; filing a Direct record keeps its participants' Read."),
    };

    /// <summary>
    /// The typed writers of a writer-only PER-USER registry table, by (file, table): a table <c>RecordTableRule.GenericCreateRefused</c>
    /// flags (so the service refuses it) whose rows are owned by their one user by design (<c>OwnedChildWrite.PerUserTables</c>), so its
    /// writer asks no resolver and cannot be an <see cref="UnscannedWriters"/> entry. Task 061 excuses the pair only; each entry must
    /// also have a <see cref="OwnerWriteKind.PerUser"/> owner-write entry for its file (<see cref="EveryPerUserWriterOnlyCreatorIsConsistent"/>).
    /// </summary>
    private sealed record PerUserWriterOnlyCreator(string FileName, string Table, string Reason);

    private static readonly IReadOnlyList<PerUserWriterOnlyCreator> PerUserWriterOnlyCreators = new[]
    {
        new PerUserWriterOnlyCreator("OutboxService.cs", "sprk_notificationoutbox",
            "See #4168: the notification outbox is writer-only (the chat create tool posted forged rows as the caller). OutboxService.WriteAsync "
            + "creates each row app-only, owned by its recipient user (the PerUser owner write), and is the table's only creator."),
    };

    /// <summary>Seams that must refuse an owner-less create, by the method that builds the row.</summary>
    private sealed record OwnerSeam(string FileName, string Method, Regex Guard);

    private static readonly IReadOnlyList<OwnerSeam> Seams = new[]
    {
        new OwnerSeam("DataverseServiceClientImpl.cs", "CreateDocumentAsync", Refusal),
        new OwnerSeam("DataverseServiceClientImpl.cs", "BuildAnalysisForCreateAsync", Refusal),
        new OwnerSeam("DataverseServiceClientImpl.cs", "BuildAnalysisOutputForCreate", Refusal),
        new OwnerSeam("DataverseServiceClientImpl.cs", "CreateEmailArtifactAsync", Calls("RequireArtifactOwner")),
        new OwnerSeam("DataverseServiceClientImpl.cs", "CreateAttachmentArtifactAsync", Calls("RequireArtifactOwner")),
        new OwnerSeam("DataverseServiceClientImpl.cs", "RequireArtifactOwner", Refusal),
        // r2 (verifier items 3 and 15): a builder must REFUSE an empty team AND BIND the team it was handed — dropping the
        // bind used to pass every test, leaving the external create owned by the BFF application user.
        new OwnerSeam("ExternalDataService.cs", "BuildDocumentCreatePayload", RefusesAndBindsTheOwner),
        new OwnerSeam("ExternalDataService.cs", "BuildEventCreatePayload", RefusesAndBindsTheOwner),
        new OwnerSeam("ExternalDataService.cs", "BuildTodoCreatePayload", RefusesAndBindsTheOwner),
        new OwnerSeam("ExternalDataService.cs", "BuildServiceRequestCreatePayload", RefusesAndBindsTheOwner),
        new OwnerSeam("ExternalDataService.cs", "RequireOwner", Refusal),
        // R3 task 047 (UAC re-check F3): the WorkforceHome contact create refuses an empty owning team.
        new OwnerSeam("ContactIdentityStore.cs", "CreatePayload", Refusal),
        // ISS-005 (#1673 review F1): the invite's contact create binds the customer business unit's default team, or refuses.
        // Slice C2c: that create is the binder's guarded invite create (the invite service calls it).
        new OwnerSeam("ContactIdentityBinder.cs", "CreateInviteContactGuardedAsync", Refusal),
        // spaarke-data-onboarding-r1 task 014 (invariant registry contract rev. 4.1 §2.8): the onboarding bulk writer builds its
        // Create target ONLY here. It refuses a row with no team as owner (BulkWriteRow.Owner, the caller's answer; the row is then
        // rejected onboarding.owner_unbound and never sent) and binds the owner as given. The writer's table is the request's
        // (computed), so the child census and the task 061 registry scan cannot see this create; this entry and
        // BulkRecordWriterSendGuardTests (every send only after the registry ran on the chunk) are what pin it.
        new OwnerSeam("BulkRecordWriter.cs", "BuildCreateTarget", RefusesAndBindsTheOwner),
        new OwnerSeam("BulkRecordWriter.cs", "RequireOwner", RefusesAnUnboundOwner),
        // spaarke-rules-engine-r1 task 408b-2: the row of the Tasks a person left out when recording an Action.
        new OwnerSeam("RunRecorder.TaskChoice.cs", "CreateTaskChoiceRowAsync", Refusal),
    };

    /// <summary>The refusal every seam throws: "... refusing to create ... app-owned ..." (a stray throw elsewhere in
    /// the method does not satisfy it).</summary>
    private static Regex Refusal => new(@"throw new InvalidOperationException\([\s\S]{0,400}?refusing to create");

    private static Regex Calls(string helper) => new(@"\b" + Regex.Escape(helper) + @"\s*\(");

    // =============================================================================================
    // THE OWNER-WRITE CENSUS (task 146 r2, verifier items 1 and 15)
    // ---------------------------------------------------------------------------------------------
    // Every member of the server that WRITES an owner — `x["ownerid"] =`, `["ownerid@odata.bind"] =`, or the same through
    // a const holding either key — listed with its count and kind. The create census above sees creates; it could not see
    // an owner OVERRIDE on an existing row: CommunicationEnrichmentService.AssignOwningTeamAsync (FR-E7 category routing)
    // set ownerid to a team looked up by NAME in any business unit, re-owning a secure record's email out of isolation,
    // inside a file the census already listed as Routed. A new owner write anywhere now fails until it is classified.
    // MAINTENANCE: a failure is not a prompt to bump a count. A child's owner comes from IRecordOwnershipResolver.
    // =============================================================================================

    private enum OwnerWriteKind
    {
        /// <summary>The resolver itself (ApplyTo, the reparent's assignment).</summary>
        Resolver,

        /// <summary>A shared create that writes the team its caller resolved and refuses an empty one (<see cref="Seams"/>).</summary>
        Seam,

        /// <summary>Writes a team the resolver answered — asserted: the file calls the resolver.</summary>
        Routed,

        /// <summary>A ROOT's own ownership — provisioning's (task 144 / owner S6), not a child's.</summary>
        Root,

        /// <summary>A per-user artifact owned by its user by design (task 146 constraint "per-user artifacts").</summary>
        PerUser,

        /// <summary>An owner set only on a row filed under NOTHING — asserted: the member checks the filing first.</summary>
        UnfiledOnly,

        /// <summary>An owner on a row that rules judge and that is never sent — asserted: the file is in
        /// <see cref="JudgedAndNeverSent"/>, so it calls nothing that writes.</summary>
        JudgedOnly,

        /// <summary>
        /// Task 148 r1: puts a row back on the owner it had when the SAME pass began (read by that pass before its own
        /// write), as a compensation for a later step of the pass that failed — never an owner decided another way. Asserted:
        /// the member's owner value is its start-owner parameter, and the file's only caller of it passes the snapshot.
        /// </summary>
        Restore,

        /// <summary>
        /// UAC task 183 (owner round 96, D-135): re-owns an ORDINARY Decision Record or Signal to the ordinary team its caller
        /// names (ontology task 148's follow-the-assignee job) — never into or out of the Secure Record business unit, which
        /// stays the secure pass's. Asserted (<see cref="EveryOrdinaryReownWriteSitsBehindItsGuards"/>): before its owner write
        /// the member checks the table against its two-table set, resolves the Secure Record business unit, and returns
        /// <c>RefusedSecure</c>.
        /// </summary>
        OrdinaryReown,

        /// <summary>
        /// Owner decision 2026-10-29 ("the family members have the same ownership"; amends <see cref="Root"/> for ORDINARY
        /// roots): re-owns an ordinary work assignment or project to the team its family answers (the follow-parents pass of
        /// <c>SecureRootInheritance</c> names it from the resolver) — never into or out of the Secure Record business unit, and
        /// never a root whose <c>sprk_issecure</c> is not an explicit false (Make Secure / Remove Secure stay provisioning's).
        /// Asserted (<see cref="EveryRootFollowsFilingWriteSitsBehindItsGuards"/>): before its owner write the member checks the
        /// table against its two-table set, resolves the Secure Record business unit, returns <c>RefusedSecure</c> and refuses
        /// a flag that is not false; the write is the conditional If-Match update through the shared read-back sequence.
        /// </summary>
        RootFollowsFiling,

        /// <summary>
        /// field-mapping-server-write-path-r1 task 054 pieces 3a and 3b, the Direct owner rule: assigns a Direct message filed under NO
        /// record, and its content rows, to the configured Direct message owner team (<c>DirectMessageOwnerStep</c>) at the join and on
        /// an unfile, conditional on the row version. A message filed under a record stays the resolver's. Asserted
        /// (<c>DirectMessageOwnerStepGuardTests</c>): it is the only member that reads the Direct team's id and writes an owner.
        /// </summary>
        DirectMessageTeam,

        /// <summary>
        /// #2300 (H12b policies seed), decision D-197: a NEW ontology policy or policy version row that the provisioning control plane
        /// creates on a customer environment is owned by that customer's memberless "Spaarke Restricted Content Owners" team. H7c
        /// creates the team and hands its id to H12b through <c>InterStepState.RestrictedContentOwnerTeamId</c>; the seed re-checks it
        /// (Owner team, not default, no member) before any write. Why the resolver does not apply: these are configuration rows that
        /// name no core record (no parent to answer from), and the control plane has no reference to the BFF, so it cannot call
        /// <c>IRecordOwnershipResolver</c>; the team is the one the resolver itself gives a no-parent row (EB-D-168a). An existing row
        /// is never re-owned. Asserted (<see cref="EveryRestrictedContentConfigurationWriteIsNarrow"/>): the member's owner value is
        /// the team id parsed from <c>RestrictedContentOwnerTeamId</c>, and the file creates only <c>sprk_policy</c> and
        /// <c>sprk_policyversion</c> rows.
        /// </summary>
        RestrictedContentConfiguration,

        /// <summary>
        /// #2429 (H12b field-mapping seed), field-mapping-server-write-path-r1 design §13.3a FR-39, and #3515 (H12b search-index catalog
        /// seed, owner decision 2026-10-29 (B)): a NEW <c>sprk_fieldmappingprofile</c>, <c>sprk_fieldmappingrule</c> or
        /// <c>sprk_aisearchindex</c> row that the provisioning control plane creates on a customer environment is owned by that customer's memberless "Spaarke
        /// Customer Configuration Owners" team in its top business unit (customer configuration belongs there, never the root: UAC
        /// round 136). H7c creates and verifies the team and hands its id to H12b through
        /// <c>InterStepState.CustomerConfigurationOwnerTeamId</c>; the seeds never resolve it themselves. Why the resolver does not
        /// apply: configuration rows name no core record, and the control plane has no reference to the BFF. An existing row owned by anyone
        /// else is re-owned to the team (design §13.3a; owner decision 2026-12-01) through an owner-only member, so nothing else of it
        /// is written. The sibling of <see cref="RestrictedContentConfiguration"/>: another team, other tables. Asserted
        /// (<see cref="EveryCustomerConfigurationWriteIsNarrow"/>): the member's owner value is the team id parsed from
        /// <c>CustomerConfigurationOwnerTeamId</c>, the file creates only rows of those three tables, and a PATCH carries an owner only through an owner-only member.
        /// </summary>
        CustomerConfiguration,

        /// <summary>
        /// spaarke-rules-engine-r1 task 405an (uac-r2 2026-12-26): a <c>sprk_processingjob</c> row of a listed job type, created owned by the Secure
        /// Record owner team, outside RecordCreationService, by one of two routes (<see cref="RunRowRoute"/>): in the transaction of the change it is
        /// about, or alone before it, by the one method of a store for all its callers. Required: the row is of the application's own store, and maintenance rule 3
        /// above holds for it as for every waived row; no other table and no unlisted job type; the team is the answer of
        /// <c>SecureChildShareSynchronizer.ResolveSecureOwnerTeamAsync</c>, asked in the same method, with no other source; with no team, or several,
        /// nothing is written; the owner is in the create, the id is fixed, and a row that is found under it is used only when it is intact and of the same
        /// job type. Each line (<see cref="RunRowLines"/>) names file, method, route, job types, callers and its own reason, and has its own review by
        /// uac-r2. Asserted (<see cref="EverySecureTeamRunRowKeepsItsShape"/>).
        /// </summary>
        SecureTeamRunRow,

        /// <summary>
        /// Task 182: a write the contract forbids, listed only until the named ontology task removes it. Used only by
        /// <see cref="BusinessUnitWrites"/> (a direct <c>owningbusinessunit</c> write is never anything else).
        /// </summary>
        Pending,
    }

    private sealed record OwnerWriteEntry(string FileName, string Member, int Writes, OwnerWriteKind Kind, string Reason);

    private static readonly IReadOnlyList<OwnerWriteEntry> OwnerWrites = new[]
    {
        new OwnerWriteEntry("InvariantCheck.cs", "BindOwnerToJudge", 1, OwnerWriteKind.JudgedOnly,
            "The validation of an onboarding batch gives the row that the record rules judge the owner that the load would give it "
            + "(data-onboarding task 034 slice 8b). The row is not sent; the load asks for the owner anew."),
        new OwnerWriteEntry("RecordOwnershipResolver.cs", "ApplyTo", 1, OwnerWriteKind.Resolver,
            "Writes the resolved team onto a row about to be created; refuses to apply a refusal."),
        new OwnerWriteEntry("RecordOwnershipResolver.cs", "SettleOwnerAsync", 2, OwnerWriteKind.Resolver,
            "The re-file's separate owner assignment (ReparentAsync), read back. #2143: written conditionally at the row "
            + "version read after the change, from the owner its parents give at that version (re-derived every attempt); "
            + "re-read on a mismatch (bounded); a refused re-derivation writes none. The second write (F1-b): attempts "
            + "that run out toward the Secure team end in one unconditional write of the Secure team (fail closed)."),
        new OwnerWriteEntry("RecordOwnershipResolver.cs", "ReleaseOwnSecureWriteAsync", 1, OwnerWriteKind.Resolver,
            "#2143 round 2 (F2): after the F1-b unconditional Secure write, a fresh read whose parents no longer resolve to the "
            + "Secure team (a mover took the row out first) gets back the owner those parents give — conditionally at the fresh "
            + "version, only when the Secure owner is this call's own write and the row was outside the Secure Record business "
            + "unit at this call's last read; read back; the call then throws RecordOwnerUnsettledException."),

        new OwnerWriteEntry("DataverseServiceClientImpl.cs", "CreateDocumentAsync", 1, OwnerWriteKind.Seam,
            "CreateDocumentRequest.OwningTeamId — throws without it."),
        new OwnerWriteEntry("DataverseServiceClientImpl.cs", "BuildAnalysisForCreateAsync", 1, OwnerWriteKind.Seam,
            "The caller's resolved team — throws without it (CreateAnalysisAsync's row builder, task 015)."),
        new OwnerWriteEntry("DataverseServiceClientImpl.cs", "BuildAnalysisOutputForCreate", 1, OwnerWriteKind.Seam,
            "AnalysisOutputEntity.OwningTeamId — throws without it (CreateAnalysisOutputAsync's row builder, task 015)."),
        new OwnerWriteEntry("DataverseServiceClientImpl.cs", "CreateEmailArtifactAsync", 1, OwnerWriteKind.Seam,
            "The OwningTeamId request property — RequireArtifactOwner refuses without it."),
        new OwnerWriteEntry("DataverseServiceClientImpl.cs", "CreateAttachmentArtifactAsync", 1, OwnerWriteKind.Seam,
            "The OwningTeamId request property — RequireArtifactOwner refuses without it."),
        new OwnerWriteEntry("DataverseWebApiService.cs", "CreateEventLogAsync", 1, OwnerWriteKind.Seam,
            "The owner EventEndpoints resolved as content of the event; null only when the resolver answered Unchanged."),
        new OwnerWriteEntry("ExternalDataService.cs", "BuildDocumentCreatePayload", 1, OwnerWriteKind.Seam,
            "The team the external route resolved from the project — RequireOwner refuses an empty one."),
        new OwnerWriteEntry("ExternalDataService.cs", "BuildEventCreatePayload", 1, OwnerWriteKind.Seam,
            "The team the external route resolved from the project — RequireOwner refuses an empty one."),
        new OwnerWriteEntry("ExternalDataService.cs", "BuildTodoCreatePayload", 1, OwnerWriteKind.Seam,
            "The team the external route resolved from the root — RequireOwner refuses an empty one."),
        new OwnerWriteEntry("ExternalDataService.cs", "BuildServiceRequestCreatePayload", 1, OwnerWriteKind.Seam,
            "The team the intake route resolved from the requester's contact (its business unit's default team) — RequireOwner refuses an empty one."),
        new OwnerWriteEntry("ContactIdentityStore.cs", "CreatePayload", 1, OwnerWriteKind.Seam,
            "R3 task 047 (ADR-028 A9 registration): a WorkforceHome contact is a person, not a secure record's child; its owner is "
            + "the default team of the configured customer business unit (ExternalAccess:CustomerBusinessUnitId; the Secure Record "
            + "business unit is refused by id), resolved by the binder before the create. ISS-005 (#1673): the Workforce plane's "
            + "creates (first sign-in, licensed-user link) are owned by the same team, resolved by the same binder lookup and "
            + "refused the same way when it does not resolve; a binder over ANOTHER environment binds none. The rule is "
            + "plane-independent (the CIAM plane creates nothing today); CreatePayload throws on an empty team on any plane."),
        new OwnerWriteEntry("BulkRecordWriter.cs", "BuildCreateTarget", 1, OwnerWriteKind.Seam,
            "spaarke-data-onboarding-r1 task 014: the owner the caller answered for the onboarding row (BulkWriteRow.Owner, a "
            + "team) — RequireOwner refuses the row (onboarding.owner_unbound) when there is none; the Update target never sets it."),
        new OwnerWriteEntry("ContactIdentityBinder.cs", "CreateInviteContactGuardedAsync", 1, OwnerWriteKind.Seam,
            "ISS-005 (#1673 review F1; slice C2c moved the create into the binder's guarded invite create, which checks for a "
            + "removal immediately before it writes): the invite's new contact is owned by the default team of the customer business unit "
            + "(ExternalAccess:CustomerBusinessUnitId), resolved by the binder's one owner lookup before anything is written; the "
            + "invite is refused (sdap.access.registration_owner_unconfigured) when it does not resolve, and the builder throws on an "
            + "empty team. A contact the invite reuses is never re-owned."),

        new OwnerWriteEntry("DurableRunRowStore.cs", "TryCreateRunAsync", 1, OwnerWriteKind.Routed,
            "spaarke-ai-platform-consolidation-r1 task 063e: a durable run is owned from the parents its row names (ForChild, "
            + "secure-if-any). The write moved from IntakeRunStore (spaarke-intake-pipeline-r1 tasks 013 and 021), whose run names its service request."),
        new OwnerWriteEntry("OnboardingStageRunCreator.cs", "CreateRunAsync", 1, OwnerWriteKind.Routed,
            "spaarke-data-onboarding-r1 task 036b round 2 (uac-r2 2026-12-08): a stage run is owned from its import batch (ForChild over its "
            + "sprk_importbatch lookup, 036a's approver-team rule); the caller passes no owner and a refusal writes no row."),
        new OwnerWriteEntry("OnboardingBatchCreateService.cs", "CreateAsync", 1, OwnerWriteKind.Routed,
            "spaarke-data-onboarding-r1 task 048 (owner D-ON-24): an import batch is owned by the team the resolver's sprk_importbatch table "
            + "rule returned (the configured approver team, by id only); CreateAsync refuses when the resolution is not owned."),
        new OwnerWriteEntry("RunRecorder.cs", "StartAsync", 1, OwnerWriteKind.Routed,
            "spaarke-rules-engine-r1 task 401: a rules run is owned over its source Action (ContentOf sprk_event, asked at write time); a refusal creates nothing."),
        new OwnerWriteEntry("IpProcessingJobStore.cs", "KeepBeforeChangeAsync", 1, OwnerWriteKind.SecureTeamRunRow,
            "spaarke-ip-module-r1: the second change request of a parent change, owned by the Secure Record owner team the method asks for; none or several creates nothing."),
        new OwnerWriteEntry("IpProcessingJobStore.cs", "RowForTransaction", 1, OwnerWriteKind.SecureTeamRunRow,
            "spaarke-ip-module-r1: the change request of a base-date or key-field change, owned by the Secure Record owner team its caller asked for in the same method."),
        new OwnerWriteEntry("RunRecorder.Candidate.cs", "OpenSecureTeamRowAsync", 1, OwnerWriteKind.SecureTeamRunRow,
            "spaarke-rules-engine-r1 tasks 500b and 405as: the register entry of a docket candidate and the tries of finishing a close; the Secure Record owner team, asked in the method; none or several creates nothing."),
        new OwnerWriteEntry("DurableRunStore.cs", "OpenDocumentRunRowAsync", 1, OwnerWriteKind.SecureTeamRunRow,
            "spaarke-ai-platform-consolidation-r1 task 063h: a workflow's run over documents; the Secure Record owner team, asked in the method; none or several creates nothing."),
        new OwnerWriteEntry("RunRecorder.TaskChoice.cs", "CreateTaskChoiceRowAsync", 1, OwnerWriteKind.Seam,
            "spaarke-rules-engine-r1 task 408b-2: the owner the Action itself gets, resolved by the caller; throws without a team."),
        new OwnerWriteEntry("RunRecorder.CloseChoice.cs", "OpenCloseChoiceAsync", 1, OwnerWriteKind.Routed,
            "spaarke-rules-engine-r1 task 408b-2: the record of a close with a list is owned over the source Action (ContentOf sprk_event, asked at write time); a refusal creates nothing."),
        new OwnerWriteEntry("RunRecorder.Deletion.cs", "DeletionMarkRequest", 1, OwnerWriteKind.SecureTeamRunRow,
            "spaarke-rules-engine-r1 task 405an (uac-r2 2026-12-26): the mark \"deleted by a person\", in the delete's own transaction; its caller asks for the "
            + "Secure Record owner team and prepares nothing without it."),
        new OwnerWriteEntry("IntakeRequestSubmitService.cs", "CreateRequestAsync", 1, OwnerWriteKind.Routed,
            "spaarke-intake-pipeline-r1 task 022 (FR-14): the Console door's service request is owned by the team the resolver returned for the "
            + "acting user (ActingUserTeam; the caller is an internal user with no contact), and the email door's (task 040) by the team it returned for the mailbox's "
            + "business unit; an email a person accepted (task 041) by the acting user's team, as the Console door's. CreateRequestAsync refuses when "
            + "the resolution is not owned."),
        new OwnerWriteEntry("DocumentCheckoutService.cs", "CreateFileVersionAsync", 1, OwnerWriteKind.Routed,
            "A file version is content of its document (ContentOf)."),
        new OwnerWriteEntry("TodoGenerationService.cs", "CreateTodoAsync", 1, OwnerWriteKind.Routed,
            "Generated to-dos owned from their source event."),
        new OwnerWriteEntry("ExternalTeamShareSynchronizer.cs", "ReownAsync", 1, OwnerWriteKind.Routed,
            "uac-r2 task 191c (design v2 §3.8): a row a user flagged sprk_isexternal = true owns is re-owned to the answer of "
            + "its own I-6 question (ForExistingRowAsync over the row, the flagged owner as the acting user), conditional on the "
            + "version read with the owner check and read back; never the External Collaborators team, never the Secure team "
            + "(the secure reconciler's move), never an unfiled communication (146 E1). Off unless "
            + "ExternalAccess:ExternalTeamShare:ReownWritesEnabled."),
        new OwnerWriteEntry("DataverseObservationMirror.cs", "MirrorAsync", 1, OwnerWriteKind.Routed,
            "ForChild over the mirrored analysis row."),
        new OwnerWriteEntry("GrantExternalAccessEndpoint.cs", "BuildGrantPayload", 1, OwnerWriteKind.Routed,
            "UAC task 099b (D-11, #1010): a new sprk_externalrecordaccess row owned record-first from its grant root, resolved by "
            + "CreateGrantAsync (ResolveGrantOwnerAsync) — the one grant core every grant route and the Assigned-To rule call; the "
            + "builder throws on an empty team and the core refuses (503/500) rather than write an application-owned row."),
        new OwnerWriteEntry("ComposeCreateOnSavePromoter.cs", "PromoteIfEphemeralAsync", 1, OwnerWriteKind.Routed,
            "Owned from the inherited filing links or the caller."),
        // (OfficeService.cs.QuickCreateAsync's invoice leg and its owner write were deleted by ebilling-r1 task 096: an
        // invoice is created only by submission; Matter and Project quick-create go through RecordCreationService.)
        // (OfficeService.cs.CreateTodoAsync writes no owner since field-mapping task 030a: RecordCreationService.cs's
        // OwnedCreateFields, below, writes the Office To Do's.)
        new OwnerWriteEntry("EmailUploadCaptureService.cs", "CaptureWithOutcomeAsync", 1, OwnerWriteKind.Routed, // word-add-in-r1 task 121: the body moved (CaptureAsync wraps it)
            "Upload capture — the team the evaluated filing resolved."),
        new OwnerWriteEntry("IncomingCommunicationProcessor.cs", "CreateCommunicationRecordAsync", 1, OwnerWriteKind.Routed,
            "Inbound email — the team the evaluated filing resolved."),
        new OwnerWriteEntry("IncomingCommunicationProcessor.cs", "ApplyOwner", 1, OwnerWriteKind.Routed,
            "Inbound .eml / attachment rows — owned like the email."),
        new OwnerWriteEntry("ThreadResolver.cs", "CreateRecordThreadAsync", 1, OwnerWriteKind.Routed,
            "A thread created for a message — its anchor record's team (S6); a Direct thread keeps its creator (E2)."),
        new OwnerWriteEntry("ThreadResolver.cs", "CreateThreadAsync", 1, OwnerWriteKind.Routed,
            "A thread created on request — the record's team for an ownership parent (409 on refusal), else the caller."),
        new OwnerWriteEntry("ThreadResolver.cs", "FindOrCreateDefaultThreadAsync", 1, OwnerWriteKind.Routed,
            "A record's default thread — its record's team; the per-user master thread keeps its user (E2)."),
        new OwnerWriteEntry("ThreadResolver.cs", "AnchorThreadForFilingAsync", 1, OwnerWriteKind.Routed, // word-add-in-r1 task 129
            "A thread that follows its email's filing — re-anchored to the record and owned by its team (S6); a refusal leaves it untouched."),
        new OwnerWriteEntry("ThreadResolver.cs", "ReconcileAnchoredThreadOwnerAsync", 1, OwnerWriteKind.Routed, // word-add-in-r1 task 129 sweep
            "An existing anchored thread gets its anchor record's team (S6, the same ResolveRecordThreadOwnershipAsync); a refusal, a " +
            "secure current owner or target, or a party anchor leaves it untouched; only the owner is written."),
        new OwnerWriteEntry("TaskActionCore.cs", "CreateAsync", 1, OwnerWriteKind.Routed,
            "AI create-task — ForChild over the stamped parents."),
        new OwnerWriteEntry("InquiryReplyTodoCreator.cs", "CreateIfNeededAsync", 1, OwnerWriteKind.Routed,
            "The budget-inquiry outcome To Do (ontology 071) - ForChild over its matter, the resolver's team; nothing is created on a refusal."),
        // Field-mapping task 017 (2d-5): OwnedChildWrite.cs's two owner writes (CreateAsync, CreateIntoIsolationAsync) were
        // deleted with its create half; RecordCreationService.cs's OwnedCreateFields and IsolatedCreateFields (below) are them.
        new OwnerWriteEntry("SecureChildReconciler.cs", "AssignAsync", 1, OwnerWriteKind.Routed,
            "Task 148: an EXISTING child of a root moved into or out of isolation (provisioning, unsecure, the sweep) — the " +
            "team IRecordOwnershipResolver answered for the row's own parents, its own update, read back."),
        new OwnerWriteEntry("SecureChildReconciler.cs", "RestoreStartOwnerAsync", 1, OwnerWriteKind.Restore,
            "Task 148 r1: a row the same pass moved is put back on the owner the pass read before its write — a child taken " +
            "out of isolation whose mirrored shares could not all be removed (back on the Secure team, so no later pass reads " +
            "it as never isolated), or a row the pass pulled into isolation whose support then left (back on its ordinary " +
            "owner); read back."),
        // UAC task 194: the write moved, unchanged, into the member both entry points share (ReownOrdinaryRowAsync forwards to
        // it with its two-table contract; the reconciler's ordinary-parent-move pass calls it for any lineage child).
        new OwnerWriteEntry("SecureChildReconciler.cs", "ReownOrdinaryRowCoreAsync", 1, OwnerWriteKind.OrdinaryReown,
            "UAC task 183 (owner round 96, D-135 item 2): an ORDINARY sprk_decisionrecord or sprk_signal re-owned to the ordinary " +
            "team ontology task 148's job names (the To Do's assignee's team) — refused when the row's owner, its business unit " +
            "or the team is in the Secure Record business unit, or the row is user-owned. The write is a conditional Web API PATCH " +
            "(If-Match on the guard read's versionnumber; a 412 is Conflict, a 404 NotFound) that shares the pass's evict and " +
            "read-back (WriteOwnerAndReadBackAsync). No identity gains Write on a Decision Record. UAC task 194 (#2339): the same " +
            "member re-owns a default-team-owned lineage child of a reassigned ORDINARY record to the team IRecordOwnershipResolver " +
            "answers for it (ReconcileOrdinaryParentMoveAsync), behind the same guards."),
        new OwnerWriteEntry("SecureChildReconciler.cs", "ReownFiledRootAsync", 1, OwnerWriteKind.RootFollowsFiling,
            "Owner decision 2026-10-29 (a family shares one ownership): an ORDINARY sprk_workassignment or sprk_project re-owned to " +
            "the ordinary team SecureRootInheritance's follow-parents pass names from IRecordOwnershipResolver (the resolver over " +
            "its filing; an unfiled person-owned root, its person's business-unit team) — refused when the root's owner, its " +
            "business unit or the team is in the Secure Record business unit, its sprk_issecure is not an explicit false, or it " +
            "is owned by a named (non-default) team. A conditional Web API PATCH (If-Match on the guard read's versionnumber) " +
            "through WriteOwnerAndReadBackAsync (evict, read back). Report-only unless SecureRoot:Inheritance:RootOwnerWritesEnabled " +
            "AND SecureChild:Reconciliation:OrdinaryMovesWritesEnabled are true (a cross-unit re-own moves where the root's " +
            "documents are expected; the ordinary-moves pass moves them). Its callers: EveryRootReownCallerIsCensused."),
        // The Office quick-create of a MATTER or PROJECT (a root) writes its owner through the unified create below
        // (RecordCreationService.cs: OwnedCreateFields, IsolatedCreateFields) since field mapping task 018; task 018c deleted
        // the Office creation core and its three owner writes (CreateMatterAsync, CreateProjectAsync, IsolateProjectCreate).
        // field-mapping-server-write-path-r1 task 013: the unified create (Services/RecordCreation/RecordCreationService.cs)
        // ports OwnedChildWrite's two owner writes unchanged; tasks 017/018 re-pointed the callers and 017 (2d-5) deleted them. (UAC-r2 F-3: ServerFiles()
        // keys files by NAME — why the Office core was renamed away from this file's name before 018c deleted it.)
        new OwnerWriteEntry("RecordCreationService.cs", "OwnedCreateFields", 1, OwnerWriteKind.Routed,
            "Task 013: the unified create of an OWNED row — the resolver's team (DecideOwnerAsync), after the as-the-caller checks."),
        // field-mapping-server-write-path-r1 task 016: Repair mode (FR-14) re-owns an EXISTING systemuser-owned row.
        new OwnerWriteEntry("RecordCreationService.cs", "RepairOwnerAsync", 1, OwnerWriteKind.Routed,
            "Task 016: Repair of a user- or application-owned EXISTING row — the resolver's team over the row's own parents " +
            "(ResolveOwnerOverAsync, the create's step 7), fill-only: a team-owned row, a registry ownership exception, a " +
            "secure-flagged root (flag not an explicit false; task 144 provisions it), a refusal, or — on an ownership-parent " +
            "table only — an owner in another business unit leaves it unchanged (a leaf row, which nothing inherits access " +
            "through, is moved); one conditional update, then the owner-change eviction. Task 052b: its one production caller is " +
            "the scheduled repair pass (RecordRepairPassJob, which writes no owner itself; RecordRepairReachabilityTests); a " +
            "contact's team is the resolver's customer-unit answer (the binder's lookup, composed into the resolver)."),
        new OwnerWriteEntry("RecordCreationService.cs", "IsolatedCreateFields", 1, OwnerWriteKind.Root,
            "Task 013: a work assignment / project (a root) filed under a secure record, created INTO isolation by the unified " +
            "create — owned by the named team SecureRootFilingGate.PlanCreateAsync resolves (the service's isolated create, which " +
            "replaced OwnedChildWrite.CreateIntoIsolationAsync, deleted in task 017)."),

        new OwnerWriteEntry("ProvisionProjectEndpoint.cs", "MoveOwnerAsync", 1, OwnerWriteKind.Root,
            "Secure provisioning assigns the ROOT to the named Secure team (task 144), and its compensation moves the ROOT " +
            "back to the owner read before the call (task 133 renamed AssignOwnerToSecureTeamAsync to serve both)."),
        // One entry for both callers of this primitive (batch 4 integration: 133's compensation and 148's unsecure were each
        // censused on their own branch; the 148 merge joined them). The row is one a ROOT's own Assign cascades to
        // (sharepointdocumentlocation / sharepointdocument — never a sprk_* child).
        new OwnerWriteEntry("AssignCascadeChildOwners.cs", "RestoreOneAsync", 1, OwnerWriteKind.Root,
            "A row a ROOT's Assign cascades to (document location / document). Provisioning's compensation (task 133 c1, owner " +
            "round 10 item 4): after a VERIFIED move of the ROOT back, put back on the owner it had before the call, read from " +
            "the snapshot taken before any write — the root move's own side effect, undone. Unsecure (task 148, owner round 13 " +
            "item 1): placed on the owner SecureChildReconciler resolved for a child of that root through " +
            "IRecordOwnershipResolver. Read back in both."),
        new OwnerWriteEntry("UnsecureProjectEndpoint.cs", "UnsecureRecordAsync", 1, OwnerWriteKind.Root,
            "Un-securing hands the ROOT back to a user (task 144 / F3). Task 158: the record's own steps moved from the " +
            "handler into UnsecureRecordAsync, which also unsecures each alsoUnsecure related record an F3 holder names."),
        // WorkAssignmentEndpoints.CreateWorkAssignmentAsync: deleted with its route by task 166 (S-76; batch-4 integration).

        new OwnerWriteEntry("OutboxService.cs", "WriteAsync", 1, OwnerWriteKind.PerUser,
            "sprk_notificationoutbox — one row per recipient user."),
        new OwnerWriteEntry("WorkspaceLayoutService.cs", "CreateLayoutAsync", 1, OwnerWriteKind.PerUser,
            "sprk_workspacelayout — a user's own layout."),
        new OwnerWriteEntry("NotificationService.cs", "CreateNotificationAsync", 1, OwnerWriteKind.PerUser,
            "appnotification — owned by its recipient so only they see it."),
        new OwnerWriteEntry("NotificationActionCore.cs", "BuildNotificationEntity", 1, OwnerWriteKind.PerUser,
            "appnotification from a playbook — owned by its recipient."),
        new OwnerWriteEntry("DirectThreadAccessService.cs", "FindOrCreateDirectThreadAsync", 1, OwnerWriteKind.PerUser,
            "A Direct (two-party) thread — per-participant by design (E2)."),
        new OwnerWriteEntry("ThreadResolver.cs", "OwnDirectThreadBy", 1, OwnerWriteKind.PerUser,
            "messaging-r4 task 022 (owner 2026-12-11, uac-r2 F2): the new Direct thread of an unfiled Message not routed to a pair — "
            + "owned by its sender so the Direct grant lets them read what they sent (E2); never a record thread (no anchor)."),
        new OwnerWriteEntry("PlaybookService.cs", "BuildCreatePayload", 1, OwnerWriteKind.PerUser,
            "sprk_analysisplaybook — a playbook definition owned by the person who created it, so task 164's OwnerOnly "
            + "(caller systemuserid == _ownerid_value) admits its creator; never a business record's child (dev gate D-G6-2)."),

        // spaarke-ontology-platform-r1 task 043 (owner D-129): DecisionRecordWriter.WriteAsync no longer writes an owner of its own; both
        // the core and the no-core Decision Record take the resolver's answer through ApplyTo (the censused resolver write), so the
        // former PerUser entry for the no-core item's owner is gone.
        // spaarke-ontology-platform-r1 task 143 (D-130): SignalWriter writes no owner of its own either. BuildEntity applies the
        // resolver's answer (ApplyTo) on every path, and ReassignNoCoreOwnerAsync re-owns through SecureChildReconciler.
        // ReownOrdinaryRowAsync (listed above), so the former PerUser entries for the no-core item's owner are gone.
        // spaarke-ontology-platform-r1 task 149 (D-144 as amended, owner ruling on uac-r2 F1 of PR #1907): the ONE owner write the Decision
        // Record writer makes itself. A gate decision about an UNFILED communication (the resolver answered Unchanged: not team-owned and
        // filed under nothing) is owned by the communication's own owning user, as read from the row; the business unit's default team is
        // never applied, and the secure-if-any check (the Secure Record team) is still the resolver's. Task 042b (D-169): that
        // user-owned record is shared Read with the communication's internal sharees, and re-owned to the resolver's team on filing
        // (GateDecisionRecordSharing, an UnscannedWriter above).
        new OwnerWriteEntry("DecisionRecordWriter.cs", "FiledAndOwnedAsync", 1, OwnerWriteKind.Routed,
            "D-144 as amended: only after IRecordOwnershipResolver answered Unchanged for a communication-gate decision and the second ask "
            + "answered an ordinary team or NoDefaultOwnerTeam; every other answer refuses; the owner is the communication's own owner "
            + "(user or application user)."),
        new OwnerWriteEntry("CommunicationEnrichmentService.cs", "AssignOwningTeamAsync", 1, OwnerWriteKind.UnfiledOnly,
            "FR-E7 category routing — a communication FILED under a record is the resolver's (r2): routing applies only to "
            + "a row filed under nothing (IsFiledOrUnreadableAsync first)."),
        new OwnerWriteEntry("DirectMessageOwnerStep.cs", "WriteDirectTeamOwnerAsync", 1, OwnerWriteKind.DirectMessageTeam,
            "The Direct owner rule's one writer over an existing row (fm 054 pieces 3a and 3b): a Direct message filed under no record, and the content "
            + "rows that had its owner, to the resolved Direct message owner team. Reached from the join (GrantAtJoinAsync / "
            + "OwnDirectAfterContentAsync, from CommunicationService) and from an unfile (AfterReparentAsync, behind "
            + "UnfiledOwnershipFor on the four re-file writers), and from the share job for a shared Message an application user still "
            + "owns (MoveSharedMessageAsync). Owner only, conditional on the row version, evicted and read back; no other member of the "
            + "server assigns an existing communication to the Direct team (DirectMessageOwnerStepGuardTests). A new Message row filed "
            + "under no record takes that owner in its create, from the record ownership resolver's answer (ApplyTo)."),

        // #2300, decision D-197 (policy rows on a customer environment are owned by its Restricted Content Owners team); EB-D-168a (the
        // same team the resolver gives a row with no parent). The control plane cannot reach IRecordOwnershipResolver (no BFF reference).
        new OwnerWriteEntry("DataverseWebApiPolicySeeder.cs", "PolicyCreateBody", 1, OwnerWriteKind.RestrictedContentConfiguration,
            "H12b policies seed (#2300): a NEW ontology sprk_policy row (config/*.policies.json, no core record) is created owned by the "
            + "customer's memberless Restricted Content Owners team, whose id H7c records in InterStepState.RestrictedContentOwnerTeamId "
            + "and the seed re-checks before any write (D-197); an existing row is never re-owned."),
        new OwnerWriteEntry("DataverseWebApiPolicySeeder.cs", "VersionCreateBody", 1, OwnerWriteKind.RestrictedContentConfiguration,
            "H12b policies seed (#2300): a NEW sprk_policyversion row of an ontology policy is created owned by the same Restricted Content "
            + "Owners team as its policy (D-197); an existing version is never re-owned."),
        // spaarke-rules-engine-r1 task 304: the docketing settings policy is a policy row like the ontology ones (D-197, U-06 Q5).
        new OwnerWriteEntry("DataverseWebApiDocketingSettingsSeeder.cs", "PolicyBody", 1, OwnerWriteKind.RestrictedContentConfiguration,
            "H12b docketing-settings seed (rules-engine task 304): the NEW DK-SETTINGS sprk_policy row (Docketing domain, no core record) is "
            + "created owned by the customer's memberless Restricted Content Owners team (InterStepState.RestrictedContentOwnerTeamId, "
            + "re-checked before any write), as D-197 gives policy rows; an existing row is never re-owned."),
        new OwnerWriteEntry("DataverseWebApiDocketingSettingsSeeder.cs", "VersionBody", 1, OwnerWriteKind.RestrictedContentConfiguration,
            "H12b docketing-settings seed (rules-engine task 304): the NEW version 1 of DK-SETTINGS is created owned by the same Restricted "
            + "Content Owners team as its policy (D-197); later versions belong to the docketing settings service (task 418)."),

        // #2429; field-mapping design §13.3a FR-39 (the seeder owns its rows to the Customer Configuration Owners team, on the create).
        // The control plane cannot reach IRecordOwnershipResolver (no BFF reference), and these rows name no core record.
        new OwnerWriteEntry("DataverseWebApiFieldMappingSeeder.cs", "ProfileCreateBody", 1, OwnerWriteKind.CustomerConfiguration,
            "H12b field-mapping seed (FR-39, #2429): a NEW sprk_fieldmappingprofile row is created owned by the customer's memberless "
            + "Customer Configuration Owners team, whose id H7c records in InterStepState.CustomerConfigurationOwnerTeamId; the owner is "
            + "read back; an existing row owned by anyone else is re-owned through ReownBody (named in the result)."),
        new OwnerWriteEntry("DataverseWebApiFieldMappingSeeder.cs", "RuleCreateBody", 1, OwnerWriteKind.CustomerConfiguration,
            "H12b field-mapping seed (FR-39, #2429): a NEW sprk_fieldmappingrule row is created owned by the same Customer Configuration "
            + "Owners team as its profile; read back; an existing rule owned by anyone else is re-owned through ReownBody."),
        new OwnerWriteEntry("DataverseWebApiFieldMappingSeeder.cs", "ReownBody", 1, OwnerWriteKind.CustomerConfiguration,
            "H12b field-mapping seed re-own (design §13.3a: an existing row whose owner is not the team is reassigned to it; owner "
            + "decision 2026-12-01): an EXISTING profile or rule owned by anyone else (pre-FR-39 rows are root-owned by the control-plane "
            + "identity, which users of the customer's business units cannot read, #2399) is re-owned to the same Customer Configuration "
            + "Owners team by a conditional PATCH (If-Match: *) whose body is this owner bind alone; the owner is read back."),
        // #3515; owner decision 2026-10-29 (B) (provisioning seeds the sprk_aisearchindex picker rows, owned by the same team, design
        // §13.3a). The control plane cannot reach IRecordOwnershipResolver (no BFF reference), and these rows name no core record.
        new OwnerWriteEntry("DataverseWebApiSearchIndexCatalogSeeder.cs", "IndexRowCreateBody", 1, OwnerWriteKind.CustomerConfiguration,
            "H12b search-index catalog seed (#3515, owner decision 2026-10-29 (B)): a NEW sprk_aisearchindex picker row (files: Document; "
            + "records: Matter, Project, Invoice) is created owned by the Customer Configuration Owners team (design §13.3a: whatever "
            + "creates these rows follows FR-39's rules); read back (a mis-owned run's rows are deleted); an existing row is never "
            + "overwritten; one owned by anyone else is re-owned through ReownBody."),
        new OwnerWriteEntry("DataverseWebApiSearchIndexCatalogSeeder.cs", "ReownBody", 1, OwnerWriteKind.CustomerConfiguration,
            "H12b search-index catalog seed re-own (design §13.3a; owner decision 2026-12-01): an EXISTING sprk_aisearchindex row of a "
            + "seeded key owned by anyone else is re-owned to the Customer Configuration Owners team by a conditional PATCH (If-Match: *) "
            + "whose body is this owner bind alone, before any create; the owner is read back. Rows of other keys are never touched."),
    };

    /// <summary>The gate an <see cref="OwnerWriteKind.UnfiledOnly"/> member must call before its owner write.</summary>
    private const string UnfiledGate = "IsFiledOrUnreadableAsync";

    /// <summary>
    /// The owner key as a literal: <c>"ownerid"</c> or <c>"ownerid@odata.bind"</c>, plain, verbatim (<c>@"…"</c>) or
    /// interpolated with no holes (<c>$"…"</c>, <c>$@"…"</c>, <c>@$"…"</c>) — b2-r2, verifier b2-r1 item 5 seed 1: the
    /// prefixed forms are the same key and were unseen. An interpolation WITH holes is a key built at runtime (KNOWN LIMITS).
    /// </summary>
    private const string OwnerKeyLiteral = @"(?:\$@|@\$|\$|@)?""ownerid(?:@odata\.bind)?""";

    /// <summary>A const whose value is the owner key — <c>"ownerid"</c> or <c>"ownerid@odata.bind"</c> (any
    /// <see cref="OwnerKeyLiteral"/> spelling).</summary>
    private static readonly Regex OwnerKeyConst = new(
        @"const\s+string\s+(?<name>\w+)\s*=\s*" + OwnerKeyLiteral + @"\s*;", RegexOptions.Compiled);

    /// <summary>A column whose writes are censused: its key as a literal (every spelling) and a const that holds it.</summary>
    private sealed record WrittenKey(string Literal, Regex Const);

    private static readonly WrittenKey OwnerKey = new(OwnerKeyLiteral, OwnerKeyConst);

    [Fact(DisplayName = "Task 146 r2: every owner write in the server is censused, by member, with its kind")]
    public void EveryOwnerWriteIsCensused()
    {
        var problems = WriteCensusProblems(ScanOwnerWrites(ServerFiles()), OwnerWrites, "owner write");

        Assert.True(
            problems.Count == 0,
            "The owner-write census does not match the source (unified-access-control-r2 task 146 r2). A child's owner is "
            + "IRecordOwnershipResolver's answer — no writer computes a team itself. Route the new write through the resolver "
            + "(or classify it with its reason), then list it:\n" + string.Join("\n", problems));
    }

    /// <summary>
    /// Field-mapping-server-write-path-r1 task 052b (UAC-r2 round 130 rule): the scheduled repair pass changes an owner only
    /// through Repair mode, whose owner write is censused above and takes the resolver's answer. The job itself writes no owner
    /// and asks no owner question of its own, so there is no second owner decision.
    /// </summary>
    [Fact(DisplayName = "Task 052b: the repair pass writes no owner and decides no owner itself")]
    public void TheRepairPass_WritesNoOwner_AndDecidesNoOwner()
    {
        var files = ServerFiles();
        Assert.True(files.ContainsKey("RecordRepairPassJob.cs"), "the repair pass moved; re-point this test");
        var job = new Dictionary<string, string> { ["RecordRepairPassJob.cs"] = files["RecordRepairPassJob.cs"] };

        Assert.Empty(ScanOwnerWrites(job));
        Assert.DoesNotMatch(ResolverCall, job["RecordRepairPassJob.cs"]);
        Assert.DoesNotMatch(ForgedResolution, job["RecordRepairPassJob.cs"]);
        // Must fire: the same scan finds an owner write added to the job.
        var seeded = SourceScan.CodeText(new[]
        {
            "public sealed class RecordRepairPassJob",
            "{",
            "    private void OwnRow(Entity row, Guid t) { row[\"ownerid\"] = new EntityReference(\"team\", t); }",
            "}",
        });
        Assert.Single(ScanOwnerWrites(new Dictionary<string, string> { ["RecordRepairPassJob.cs"] = seeded }));
    }

    // UAC task 183: an OrdinaryReown owner write is not a resolver answer — its team is the caller's — so it is allowed only
    // behind its own guards, in this order, before the write: the two-table check, the Secure Record business unit resolved,
    // and a RefusedSecure return. Removing any of them from the member fails here (and the behaviour tests fail too).
    private static readonly string[] OrdinaryReownGuards =
        { "OrdinaryReownTables.Contains(", "ResolveSecureBusinessUnitAsync(", "OrdinaryRowReownOutcome.RefusedSecure" };

    [Fact(DisplayName = "Task 183: an OrdinaryReown owner write sits behind the table check and the Secure Record business-unit guard")]
    public void EveryOrdinaryReownWriteSitsBehindItsGuards()
    {
        var files = ServerFiles();
        var globalKeys = GlobalOwnerKeys(files);
        var problems = OwnerWrites
            .Where(e => e.Kind == OwnerWriteKind.OrdinaryReown)
            .Select(e => CodeOf(files, e.FileName) is { } code && MethodBody(code, e.Member) is { } body
                ? OrdinaryReownGuardsComeFirst(body, globalKeys) ? null : $"{e.FileName}.{e.Member}: a guard is missing or after the owner write"
                : $"{e.FileName}.{e.Member}: not found")
            .Where(p => p is not null)
            .ToList();
        Assert.True(problems.Count == 0,
            "OrdinaryReown owner writes without their guards (task 183):" + Environment.NewLine + string.Join(Environment.NewLine, problems));

        // Negative control: the seeded member loses one guard at a time.
        const string write = "fields[\"ownerid\"] = new EntityReference(\"team\", teamId);";
        var guarded = "{ if (!OrdinaryReownTables.Contains(name)) throw new ArgumentException(); "
                      + "var bu = await SecureRecordOwnerTeam.ResolveSecureBusinessUnitAsync(d, c, ct); "
                      + "if (bu.Id == x) return Result(OrdinaryRowReownOutcome.RefusedSecure); " + write + " }";
        Assert.True(OrdinaryReownGuardsComeFirst(guarded));
        foreach (var guard in OrdinaryReownGuards)
            Assert.False(OrdinaryReownGuardsComeFirst(guarded.Replace(guard, "Other(")), $"without {guard}");
        Assert.False(OrdinaryReownGuardsComeFirst("{ " + write + " " + guarded[1..]), "a write before the guards");
    }

    // Owner decision 2026-10-29: a RootFollowsFiling owner write is not a resolver answer applied by the resolver — its team is
    // the caller's — so it is allowed only behind its guards, in this order, before the write: the two-table check, the Secure
    // Record business unit resolved, a RefusedSecure return, and the flag refused unless explicitly false. Its write is the
    // conditional If-Match update through the shared write / evict / read-back sequence.
    // Fix round (A-K6): the never-INTO-the-Secure-unit check on the TARGET's business unit is pinned too (between the
    // never-out-of refusal and the flag), so a refactor that drops it fails here, not only in the writer's unit test.
    private static readonly string[] RootFollowsFilingGuards =
    {
        "FiledRootReownTables.Contains(", "ResolveSecureBusinessUnitAsync(", "OrdinaryRowReownOutcome.RefusedSecure",
        "targetBu == secureIn", "GetAttributeValue<bool?>(IsSecureColumn) != false",
    };

    private static readonly string[] RootFollowsFilingWriteShape = { "UpdateIfMatchAsync(", "WriteOwnerAndReadBackAsync(" };

    [Fact(DisplayName = "Owner 2026-10-29: a RootFollowsFiling owner write sits behind the table, Secure-unit and flag guards and is If-Match")]
    public void EveryRootFollowsFilingWriteSitsBehindItsGuards()
    {
        var files = ServerFiles();
        var globalKeys = GlobalOwnerKeys(files);
        var entries = OwnerWrites.Where(e => e.Kind == OwnerWriteKind.RootFollowsFiling).ToList();
        Assert.NotEmpty(entries); // the root-follows-filing writer is censused
        var problems = entries
            .Select(e => CodeOf(files, e.FileName) is { } code && MethodBody(code, e.Member) is { } body
                ? RootFollowsFilingGuardsComeFirst(body, globalKeys) ? null : $"{e.FileName}.{e.Member}: a guard is missing or after the owner write, or the write is not If-Match"
                : $"{e.FileName}.{e.Member}: not found")
            .Where(p => p is not null)
            .ToList();
        Assert.True(problems.Count == 0,
            "RootFollowsFiling owner writes without their guards (owner decision 2026-10-29):" + Environment.NewLine +
            string.Join(Environment.NewLine, problems));

        // Must-fire control: the seeded member loses one guard (or the If-Match shape) at a time.
        const string write = "var ownerBind = new Dictionary<string, object> { [\"ownerid@odata.bind\"] = $\"/teams({t:D})\" };";
        const string tail = " await WriteOwnerAndReadBackAsync(n, id, e, c => _webApi.UpdateIfMatchAsync(s, id, ownerBind, etag, c)); }";
        var guarded = "{ if (!FiledRootReownTables.Contains(name)) throw new ArgumentException(); "
                      + "var bu = await SecureRecordOwnerTeam.ResolveSecureBusinessUnitAsync(d, c, ct); "
                      + "if (bu.Id == x) return Result(OrdinaryRowReownOutcome.RefusedSecure); "
                      + "if (secureBu is { } secureIn && targetBu == secureIn) return Result(OrdinaryRowReownOutcome.RefusedSecure); "
                      + "if (row.GetAttributeValue<bool?>(IsSecureColumn) != false) return Result(OrdinaryRowReownOutcome.RefusedSecure); "
                      + write + tail;
        Assert.True(RootFollowsFilingGuardsComeFirst(guarded), "the seeded member passes");
        foreach (var guard in RootFollowsFilingGuards.Concat(RootFollowsFilingWriteShape))
            Assert.False(RootFollowsFilingGuardsComeFirst(guarded.Replace(guard, "Other(")), $"without {guard}");
        Assert.False(RootFollowsFilingGuardsComeFirst("{ " + write + " " + guarded[1..]), "a write before the guards");
    }

    private static bool RootFollowsFilingGuardsComeFirst(string memberBody, IReadOnlySet<string>? globalKeys = null)
    {
        var writes = OwnerWritesIn(memberBody, globalKeys ?? new HashSet<string>()).Select(w => w.Index).ToList();
        if (writes.Count == 0)
            return false;

        var at = 0;
        foreach (var guard in RootFollowsFilingGuards)
        {
            var index = memberBody.IndexOf(guard, at, StringComparison.Ordinal);
            if (index < 0 || index > writes.Min())
                return false;
            at = index + guard.Length;
        }

        return RootFollowsFilingWriteShape.All(shape => memberBody.IndexOf(shape, writes.Min(), StringComparison.Ordinal) > 0);
    }

    // #2300 / D-197: a RestrictedContentConfiguration owner write is not a resolver answer (the control plane cannot call the resolver),
    // so it is allowed only in its narrow shape: the owner value is the team id the file parsed from RestrictedContentOwnerTeamId (H7c's
    // team, handed over in InterStepState), never a literal or a team found another way, and the file's creates are literal POSTs to the
    // two policy tables only. A PATCH in that file never carries an owner (an existing row is never re-owned): no owner key, no "ownerid"
    // text, no call of the censused owner member and no local assigned from it in a PATCH statement. Widening any of these fails here; the
    // controls below prove each check fires.
    // #2429 review (both kinds; TeamValueProblems and SendShapeProblems): the team id is checked by VALUE along the file's call chain,
    // not only by name. The parsed local is bound once (by the TryParse of the kind's own property) and never reassigned; the file never
    // reads the other kind's team property; and every call, in the file, of a member that declares a parameter of that name (the
    // censused member, and every helper between it and the parse) passes exactly that local in that position. Every HTTP method is a
    // literal argument (HttpMethod.Get/Post/...) or a parameter forwarded unchanged: no HttpMethod local, field, ternary or
    // construction, no PostAsync / PostAsJsonAsync / PutAsync / PatchAsync, and every HttpMethod.Post is followed by its entity set (so
    // the literal-POST check above sees it). Within ONE file, name-based, like the rest of this census (KNOWN LIMITS above).
    private static readonly Regex RestrictedContentTeamParse = new(
        @"\bGuid\.TryParse\s*\(\s*[\w.]*\bRestrictedContentOwnerTeamId\s*,\s*out\s+(?:var|Guid)\s+(?<name>\w+)\s*\)", RegexOptions.Compiled);

    private static readonly Regex PostEntitySet = new(@"\bHttpMethod\.Post\s*,\s*(?<set>""[^""]*""|[^,)]+)", RegexOptions.Compiled);

    private static readonly string[] RestrictedContentConfigurationSets = { "\"sprk_policies\"", "\"sprk_policyversions\"" };

    /// <summary>A PATCH statement: from <c>HttpMethod.Patch</c> to the end of its statement.</summary>
    private static readonly Regex PatchStatement = new(@"\bHttpMethod\.Patch\b[^;]*;", RegexOptions.Compiled);

    [Fact(DisplayName = "#2300 (D-197): a RestrictedContentConfiguration owner write takes the H7c team id and its file creates only policy rows")]
    public void EveryRestrictedContentConfigurationWriteIsNarrow()
    {
        var files = ServerFiles();
        var globalKeys = GlobalOwnerKeys(files);
        var entries = OwnerWrites.Where(e => e.Kind == OwnerWriteKind.RestrictedContentConfiguration).ToList();
        Assert.NotEmpty(entries); // the H12b policies seed is censused
        var problems = entries
            .SelectMany(e => CodeOf(files, e.FileName) is { } code
                ? RestrictedContentConfigurationProblems(code, e.FileName, e.Member, globalKeys)
                : new[] { $"{e.FileName}: not found" })
            .Distinct()
            .ToList();
        Assert.True(problems.Count == 0,
            "RestrictedContentConfiguration owner writes outside their narrow shape (#2300, D-197):" + Environment.NewLine +
            string.Join(Environment.NewLine, problems));

        // Must-not-fire control: the sanctioned shape.
        const string parse = "if (!Guid.TryParse(input.RestrictedContentOwnerTeamId, out var teamId)) return; ";
        const string post = "await dv.SendAsync(HttpMethod.Post, \"sprk_policies\", Body(p)); " +
            "await dv.SendAsync(HttpMethod.Patch, $\"sprk_policies({p.Id:D})\", new Dictionary<string, object?> { [\"sprk_inforceto\"] = end }); ";
        const string member = "private Dictionary<string, object?> Body(PolicyEntry p) => new() { [\"sprk_name\"] = p.Name, [\"ownerid@odata.bind\"] = $\"/teams({teamId:D})\" };";
        var sanctioned = "class S { async Task Run() { " + parse + post + "} " + member + " }";
        var none = new HashSet<string>();
        Assert.Empty(RestrictedContentConfigurationProblems(sanctioned, "Seeded.cs", "Body", none));

        // Must-fire controls, one change at a time: an owner taken from anything else, a parsed literal id, no parse of the H7c team id,
        // a create of another table, a POST to a computed entity set.
        Assert.NotEmpty(RestrictedContentConfigurationProblems(sanctioned.Replace("({teamId:D})", "({otherTeam:D})"), "Seeded.cs", "Body", none));
        Assert.NotEmpty(RestrictedContentConfigurationProblems(
            sanctioned.Replace("({teamId:D})", "({teamId:D}{Guid.Parse(x)})"), "Seeded.cs", "Body", none));
        Assert.NotEmpty(RestrictedContentConfigurationProblems(sanctioned.Replace("RestrictedContentOwnerTeamId", "OtherTeamId"), "Seeded.cs", "Body", none));
        Assert.NotEmpty(RestrictedContentConfigurationProblems(sanctioned.Replace("\"sprk_policies\"", "\"sprk_documents\""), "Seeded.cs", "Body", none));
        Assert.NotEmpty(RestrictedContentConfigurationProblems(sanctioned.Replace("\"sprk_policies\"", "entitySet"), "Seeded.cs", "Body", none));

        // Must-fire controls for a PATCH: an inline owner key, the owner member as its body, a local assigned from the owner member.
        Assert.NotEmpty(RestrictedContentConfigurationProblems(
            sanctioned.Replace("[\"sprk_inforceto\"] = end", "[\"ownerid@odata.bind\"] = $\"/teams({teamId:D})\""), "Seeded.cs", "Body", none));
        Assert.NotEmpty(RestrictedContentConfigurationProblems(
            sanctioned.Replace("new Dictionary<string, object?> { [\"sprk_inforceto\"] = end }", "Body(p)"), "Seeded.cs", "Body", none));
        Assert.NotEmpty(RestrictedContentConfigurationProblems(
            sanctioned.Replace("await dv.SendAsync(HttpMethod.Patch", "var b = Body(p); await dv.SendAsync(HttpMethod.Patch")
                .Replace("new Dictionary<string, object?> { [\"sprk_inforceto\"] = end }", "b"), "Seeded.cs", "Body", none));

        // #2429 review (TeamValueProblems, SendShapeProblems): the other kind's team id read in the file, a POST helper, a non-literal method.
        Assert.NotEmpty(RestrictedContentConfigurationProblems(
            sanctioned.Replace(parse, parse + "var x = Guid.Parse(input.CustomerConfigurationOwnerTeamId); "), "Seeded.cs", "Body", none));
        Assert.NotEmpty(RestrictedContentConfigurationProblems(
            sanctioned.Replace(post, post + "await http.PostAsJsonAsync(\"sprk_policies\", Body(p)); "), "Seeded.cs", "Body", none));
        Assert.NotEmpty(RestrictedContentConfigurationProblems(
            sanctioned.Replace("dv.SendAsync(HttpMethod.Post, ", "dv.SendAsync(create ? HttpMethod.Post : HttpMethod.Patch, "), "Seeded.cs", "Body", none));
    }

    /// <summary>The problems of one <see cref="OwnerWriteKind.RestrictedContentConfiguration"/> member (see the section comment).</summary>
    private static IEnumerable<string> RestrictedContentConfigurationProblems(
        string code, string fileName, string member, IReadOnlySet<string> globalKeys)
        => TeamConfigurationProblems(code, fileName, member, globalKeys, RestrictedContentShape);

    // #2429 / FR-39: a CustomerConfiguration owner write has the same narrow shape as a RestrictedContentConfiguration one, with its own
    // team and tables: the owner value is the team id the file parsed from CustomerConfigurationOwnerTeamId (H7c's Customer Configuration
    // Owners team, handed over in InterStepState), the file's creates are literal POSTs to the field-mapping and search-index catalog
    // tables only, and a PATCH carries an owner only through an OWNER-ONLY member (design §13.3a re-own, owner decision 2026-12-01): its
    // body writes the owner key and nothing else, so re-owning an existing row never writes another column of it.
    private static readonly Regex CustomerConfigurationTeamParse = new(
        @"\bGuid\.TryParse\s*\(\s*[\w.]*\bCustomerConfigurationOwnerTeamId\s*,\s*out\s+(?:var|Guid)\s+(?<name>\w+)\s*\)", RegexOptions.Compiled);

    private static readonly string[] CustomerConfigurationSets =
        { "\"sprk_fieldmappingprofiles\"", "\"sprk_fieldmappingrules\"", "\"sprk_aisearchindexes\"" };

    /// <summary>One team-owned configuration kind's narrow shape: the kind, the team id it parses, the only tables it creates, and
    /// whether an existing row may be re-owned to the team through an owner-only member.</summary>
    private sealed record TeamConfigurationShape(string Kind, string TeamProperty, Regex TeamParse, string[] Sets, bool AllowsOwnerOnlyReown);

    private static readonly TeamConfigurationShape RestrictedContentShape = new(
        nameof(OwnerWriteKind.RestrictedContentConfiguration), "RestrictedContentOwnerTeamId", RestrictedContentTeamParse, RestrictedContentConfigurationSets,
        AllowsOwnerOnlyReown: false);

    private static readonly TeamConfigurationShape CustomerConfigurationShape = new(
        nameof(OwnerWriteKind.CustomerConfiguration), "CustomerConfigurationOwnerTeamId", CustomerConfigurationTeamParse, CustomerConfigurationSets,
        AllowsOwnerOnlyReown: true);

    /// <summary>A dictionary key write of any kind (<c>["name"] =</c>) in a member body.</summary>
    private static readonly Regex AnyKeyWrite = new(@"\[\s*(?:""[^""]*""|\w+)\s*\]\s*=(?![=>])", RegexOptions.Compiled);

    /// <summary>
    /// An owner-only member: EXACTLY an expression-bodied new dictionary (at most a <c>StringComparer</c> argument) whose initializer
    /// is the owner key and one string value, so a PATCH that sends it changes the owner and nothing else (design §13.3a re-own). A
    /// block body, a dictionary built from another one, any other key or a value that is not a string literal is not owner-only.
    /// </summary>
    private static bool IsOwnerOnlyMember(string body, IReadOnlySet<string> globalKeys)
        => OwnerWritesIn(body, globalKeys).Count() == 1 && AnyKeyWrite.Matches(body).Count == 1 && OwnerOnlyShape.IsMatch(body);

    /// <summary>The one owner-only member shape: <c>... Name(params) =&gt; new[ Type](StringComparer.X?) { [key] = "..." }</c>.</summary>
    private static readonly Regex OwnerOnlyShape = new(
        @"^[^;{=]*\([^)]*\)\s*=>\s*new\s*(?:[\w.]+(?:<[^>]*>)?\s*)?\(\s*(?:StringComparer\.\w+)?\s*\)\s*\{\s*\[\s*(?:""[^""]*""|\w+)\s*\]\s*=\s*\$?""[^""]*""\s*,?\s*\}\s*$",
        RegexOptions.Compiled);

    /// <summary>
    /// Why a re-own PATCH's table is not proven to be one of the kind's configuration tables, or null. The table is what precedes the
    /// row id in the PATCH's target: a literal (<c>"sprk_x(..."</c>, <c>$"sprk_x(..."</c>), a <c>const string</c> of the file, or a
    /// parameter of the method that sends the PATCH, which every call of that method in the file passes as such a literal or const,
    /// by position. Anything else (a local, a field, a named argument, a computed name) fails: a re-own never reaches another table.
    /// </summary>
    private static string? ReownTargetProblem(string code, string statement, int patchIndex, TeamConfigurationShape shape)
    {
        var target = ReownTarget.Match(statement);
        if (!target.Success)
            return "sends to a target whose table is not visible (a literal, a const or a forwarded parameter, then the row id)";

        var name = target.Groups["lit"].Success ? $"\"{target.Groups["lit"].Value}\"" : target.Groups["id"].Value;
        var resolved = ResolveSet(code, name);
        if (resolved is not null)
            return shape.Sets.Contains(resolved, StringComparer.Ordinal) ? null : $"re-owns a row of {resolved}, not only {string.Join(" / ", shape.Sets.Select(x => x.Trim('"')))}";

        // A parameter of the enclosing method: every call of that method passes a configuration table in its position.
        var method = EnclosingMethodDecl.Matches(code[..patchIndex]).LastOrDefault();
        var parameters = method is null ? Array.Empty<string>() : TopLevelArguments(method.Groups["params"].Value);
        var position = Array.FindIndex(parameters, p => Regex.IsMatch(p, @"\bstring\s+" + Regex.Escape(name) + @"\s*$"));
        if (position < 0)
            return $"sends to `{name}`, which is not a literal, a const or a parameter of the method that sends it";

        var callName = method!.Groups["name"].Value;
        var calls = new Regex(@"(?<![\w.])" + Regex.Escape(callName) + @"\s*\(").Matches(code).Where(c => c.Index != method.Groups["name"].Index).ToList();
        if (calls.Count == 0)
            return $"sends to parameter `{name}` of {callName}, which nothing in the file calls";

        foreach (var call in calls)
        {
            var args = TopLevelArguments(ArgumentText(code, call.Index + call.Length));
            var value = position < args.Length && !args[position].Contains(':') ? ResolveSet(code, args[position].Trim()) : null;
            if (value is null || !shape.Sets.Contains(value, StringComparer.Ordinal))
                return $"sends to parameter `{name}` of {callName}, and a call passes `{(position < args.Length ? args[position].Trim() : "(nothing)")}`, " +
                    $"not one of {string.Join(" / ", shape.Sets.Select(x => x.Trim('"')))}";
        }

        return null;
    }

    /// <summary>The table part of a PATCH target: <c>HttpMethod.Patch, ... "sprk_x(</c> / <c>{Name}(</c> / <c>Name + "(</c>.</summary>
    private static readonly Regex ReownTarget = new(
        @"HttpMethod\.Patch\s*,[^;]*?(?:\$?""(?:\{Api\}|/api/data/v9\.2/)?(?<lit>\w+)\(|\{(?<id>\w+)\}\()", RegexOptions.Compiled);

    /// <summary>A literal (<c>"sprk_x"</c>) or a <c>const string</c> of the file, as a quoted literal; null otherwise.</summary>
    private static string? ResolveSet(string code, string expression)
    {
        if (Regex.IsMatch(expression, @"^""\w+""$"))
            return expression;

        var constant = Regex.Match(code, @"\bconst\s+string\s+" + Regex.Escape(expression) + @"\s*=\s*(?<v>""\w+"")\s*;");
        return constant.Success ? constant.Groups["v"].Value : null;
    }

    private static readonly Regex EnclosingMethodDecl = new(
        @"(?:public|internal|private|protected)[^;{}=()]*?\b(?<name>\w+)\s*\((?<params>[^)]*)\)\s*(?:\{|=>)", RegexOptions.Compiled);

    /// <summary>The text between the parenthesis opened just before <paramref name="start"/> and its match.</summary>
    private static string ArgumentText(string code, int start)
    {
        var depth = 1;
        for (var i = start; i < code.Length; i++)
        {
            if (code[i] == '(')
                depth++;
            else if (code[i] == ')' && --depth == 0)
                return code[start..i];
        }

        return code[start..];
    }

    /// <summary>Splits an argument or parameter list at its top-level commas (parentheses, brackets, braces and strings nest).</summary>
    private static string[] TopLevelArguments(string text)
    {
        var parts = new List<string>();
        var depth = 0;
        var inString = false;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"' && (i == 0 || text[i - 1] != '\\'))
                inString = !inString;
            else if (!inString && c is '(' or '[' or '{' or '<')
                depth++;
            else if (!inString && (c is ')' or ']' or '}' || (c == '>' && (i == 0 || text[i - 1] != '='))))
                depth--;
            else if (!inString && c == ',' && depth == 0)
            {
                parts.Add(text[start..i]);
                start = i + 1;
            }
        }

        parts.Add(text[start..]);
        return parts.Where(p => p.Trim().Length > 0).ToArray();
    }

    /// <summary>The PATCH request local a statement assigns: <c>var r = ... HttpMethod.Patch ...;</c>.</summary>
    private static readonly Regex PatchRequestLocal = new(@"\b(?<name>\w+)\s*=\s*[^;=]*\bHttpMethod\.Patch\b", RegexOptions.Compiled);

    /// <summary>Each PATCH statement of <paramref name="code"/>, followed by every <c>&lt;request&gt;.Content = ...;</c> statement of
    /// the request local it assigns (a body set after the request is built is part of the PATCH), with its position.</summary>
    private static IEnumerable<(string Statement, int Index)> PatchStatementsWithContent(string code)
    {
        foreach (Match patch in PatchStatement.Matches(code))
        {
            var start = code.LastIndexOfAny(new[] { ';', '{', '}' }, patch.Index) + 1;
            var statement = code[start..(patch.Index + patch.Length)];
            var local = PatchRequestLocal.Match(statement);
            if (local.Success)
            {
                var content = new Regex(@"\b" + Regex.Escape(local.Groups["name"].Value) + @"\.Content\s*=[^;]*;");
                statement += " " + string.Join(" ", content.Matches(code, patch.Index + patch.Length).Select(m => m.Value));
            }

            yield return (statement, patch.Index);
        }
    }

    [Fact(DisplayName = "#2429 (FR-39): a CustomerConfiguration owner write takes the H7c configuration team id and its file creates only configuration rows")]
    public void EveryCustomerConfigurationWriteIsNarrow()
    {
        var files = ServerFiles();
        var globalKeys = GlobalOwnerKeys(files);
        var entries = OwnerWrites.Where(e => e.Kind == OwnerWriteKind.CustomerConfiguration).ToList();
        Assert.NotEmpty(entries); // the H12b field-mapping and search-index catalog seeds are censused
        var problems = entries
            .SelectMany(e => CodeOf(files, e.FileName) is { } code
                ? TeamConfigurationProblems(code, e.FileName, e.Member, globalKeys, CustomerConfigurationShape)
                : new[] { $"{e.FileName}: not found" })
            .Distinct()
            .ToList();
        Assert.True(problems.Count == 0,
            "CustomerConfiguration owner writes outside their narrow shape (#2429, FR-39):" + Environment.NewLine +
            string.Join(Environment.NewLine, problems));

        // Must-not-fire controls: the sanctioned shape, for each of the three tables.
        const string parse = "if (!Guid.TryParse(input.CustomerConfigurationOwnerTeamId, out var teamId)) return; ";
        const string member = "private static Dictionary<string, object?> Body(string n, Guid teamId) => new() { [\"sprk_name\"] = n, [\"ownerid@odata.bind\"] = $\"/teams({teamId:D})\" };";
        static string Sanctioned(string set) =>
            "class S { async Task Run() { " + parse + "using var r = BuildRequest(HttpMethod.Post, " + set + ", envUri, t); r.Content = Json(Body(n, teamId)); } " + member + " }";
        var none = new HashSet<string>();
        foreach (var set in CustomerConfigurationSets)
            Assert.Empty(TeamConfigurationProblems(Sanctioned(set), "Seeded.cs", "Body", none, CustomerConfigurationShape));

        // Must-fire controls, one change at a time: an owner taken from anything else, a parsed literal id, the other team's id, a create
        // of another table (a policy row is the other kind's), a POST to a computed entity set, a PATCH that carries an owner.
        var sanctioned = Sanctioned("\"sprk_fieldmappingprofiles\"");
        Assert.NotEmpty(TeamConfigurationProblems(sanctioned.Replace("({teamId:D})", "({otherTeam:D})"), "Seeded.cs", "Body", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(
            sanctioned.Replace("({teamId:D})", "({teamId:D}{Guid.Parse(x)})"), "Seeded.cs", "Body", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(
            sanctioned.Replace("CustomerConfigurationOwnerTeamId", "RestrictedContentOwnerTeamId"), "Seeded.cs", "Body", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(Sanctioned("\"sprk_policies\""), "Seeded.cs", "Body", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(Sanctioned("\"sprk_matters\""), "Seeded.cs", "Body", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(Sanctioned("entitySet"), "Seeded.cs", "Body", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(
            sanctioned.Replace("} private", "await Send(HttpMethod.Patch, $\"sprk_fieldmappingrules({id})\", Body(n, teamId)); } private"),
            "Seeded.cs", "Body", none, CustomerConfigurationShape));

        // #2429 review — the team id by VALUE. Must-not-fire: a helper between the parse and the owner member that forwards the parsed id,
        // a forwarding request builder (its method a parameter, compared with a literal), and a GET.
        const string chain =
            "class S { async Task Run() { " + parse + "await Create(n, teamId); } " +
            "async Task Create(string n, Guid teamId) { using var r = BuildRequest(HttpMethod.Post, \"sprk_fieldmappingrules\", envUri, t); " +
            "r.Content = Json(Body(n, teamId)); using var g = BuildRequest(HttpMethod.Get, \"sprk_fieldmappingrules\", envUri, t); } " +
            "static HttpRequestMessage BuildRequest(HttpMethod method, string set, Uri u, string t) { var m = new HttpRequestMessage(method, " +
            "new Uri(u, set)); if (method == HttpMethod.Patch) m.Headers.Add(\"If-Match\", $\"{set}, {t}\"); return m; } " + member + " }";
        Assert.Empty(TeamConfigurationProblems(chain, "Seeded.cs", "Body", none, CustomerConfigurationShape));

        // Must-fire, one change at a time: the other kind's team id passed into the owner member; another value passed into it; another
        // value passed into a helper on the way; the same by a named argument; the parsed local reassigned or bound a second time; the
        // other kind's property read anywhere in the file; an owner member nobody in the file calls.
        Assert.NotEmpty(TeamConfigurationProblems(
            sanctioned.Replace("Body(n, teamId))", "Body(n, Guid.Parse(input.RestrictedContentOwnerTeamId)))"), "Seeded.cs", "Body", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(sanctioned.Replace("Body(n, teamId))", "Body(n, otherTeam))"), "Seeded.cs", "Body", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(chain.Replace("Create(n, teamId)", "Create(n, otherTeam)"), "Seeded.cs", "Body", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(
            chain.Replace("Create(n, teamId)", "Create(teamId: otherTeam, n: n)"), "Seeded.cs", "Body", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(sanctioned.Replace(parse, parse + "teamId = otherTeam; "), "Seeded.cs", "Body", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(
            sanctioned.Replace(parse, parse + "Guid.TryParse(other, out teamId); "), "Seeded.cs", "Body", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(
            sanctioned.Replace(parse, parse + "var x = input.RestrictedContentOwnerTeamId; "), "Seeded.cs", "Body", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(
            sanctioned.Replace("Json(Body(n, teamId))", "Json(payload)"), "Seeded.cs", "Body", none, CustomerConfigurationShape));

        // Must-fire — the send shape: a method held in a local, constructed, chosen by a ternary or fully qualified; a POST helper beside
        // the literal POST; a POST whose entity set is not its next argument.
        const string post = "BuildRequest(HttpMethod.Post, ";
        Assert.NotEmpty(TeamConfigurationProblems(
            sanctioned.Replace(post, "BuildRequest(method, ").Replace(parse, parse + "var method = HttpMethod.Post; "), "Seeded.cs", "Body", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(sanctioned.Replace(post, "BuildRequest(new HttpMethod(\"POST\"), "), "Seeded.cs", "Body", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(
            sanctioned.Replace(post, "BuildRequest(create ? HttpMethod.Post : HttpMethod.Patch, "), "Seeded.cs", "Body", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(
            sanctioned.Replace(post, "BuildRequest(System.Net.Http.HttpMethod.Post, "), "Seeded.cs", "Body", none, CustomerConfigurationShape));
        foreach (var helper in new[] { "http.PostAsync(url, ", "http.PostAsJsonAsync(url, ", "SendPostAsJsonAsync(\"sprk_matters\", ", "http.PatchAsync(url, " })
        {
            Assert.NotEmpty(TeamConfigurationProblems(
                sanctioned.Replace("} private", "await " + helper + "Json(Body(n, teamId))); } private"), "Seeded.cs", "Body", none, CustomerConfigurationShape));
        }

        Assert.NotEmpty(TeamConfigurationProblems(
            sanctioned.Replace("} private", "await Send(Json(Body(n, teamId)), HttpMethod.Post); } private"), "Seeded.cs", "Body", none, CustomerConfigurationShape));

        // And the two kinds stay apart: a policy seed's sanctioned shape is not a CustomerConfiguration one, nor the reverse.
        Assert.NotEmpty(TeamConfigurationProblems(sanctioned, "Seeded.cs", "Body", none, RestrictedContentShape));

        // Design §13.3a re-own (owner decision 2026-12-01). Must-not-fire: an existing row re-owned by a PATCH whose body, set on the
        // next statement, is an OWNER-ONLY member; checked as the re-own member and as the create member.
        const string reownMember = "private static Dictionary<string, object?> Reown(Guid teamId) => new() { [\"ownerid@odata.bind\"] = $\"/teams({teamId:D})\" };";
        const string reownSend = "using var p = BuildRequest(HttpMethod.Patch, new Uri(envUri, $\"sprk_fieldmappingrules({id:D})\"), t); " +
            "p.Headers.Add(\"If-Match\", \"*\"); p.Content = Json(Reown(teamId)); ";
        var reown = sanctioned.Replace("} private", reownSend + "} " + reownMember + " private");
        Assert.Empty(TeamConfigurationProblems(reown, "Seeded.cs", "Reown", none, CustomerConfigurationShape));
        Assert.Empty(TeamConfigurationProblems(reown, "Seeded.cs", "Body", none, CustomerConfigurationShape));

        // Must-fire, one change at a time: the re-own member writes another column too; the CREATE member's body set on a PATCH on the
        // next statement (the request local is followed); an inline owner in the PATCH's content; the re-own member given another
        // team; and the re-own shape under the policies kind, which never re-owns.
        Assert.NotEmpty(TeamConfigurationProblems(
            reown.Replace("{ [\"ownerid@odata.bind\"] = $\"/teams({teamId:D})\" };", "{ [\"ownerid@odata.bind\"] = $\"/teams({teamId:D})\", [\"sprk_name\"] = \"x\" };"),
            "Seeded.cs", "Reown", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(
            reown.Replace("p.Content = Json(Reown(teamId));", "p.Content = Json(Body(n, teamId));"), "Seeded.cs", "Body", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(
            reown.Replace("p.Content = Json(Reown(teamId));", "p.Content = Json(new Dictionary<string, object?> { [\"ownerid@odata.bind\"] = $\"/teams({teamId:D})\" });"),
            "Seeded.cs", "Body", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(
            reown.Replace("Json(Reown(teamId))", "Json(Reown(otherTeam))"), "Seeded.cs", "Reown", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(
            reown.Replace("CustomerConfigurationOwnerTeamId", "RestrictedContentOwnerTeamId").Replace("\"sprk_fieldmappingprofiles\"", "\"sprk_policies\""),
            "Seeded.cs", "Reown", none, RestrictedContentShape));

        // #2429 review — the owner-only member is checked by SHAPE, not by its key count: a block body that copies a create body and
        // sets the owner, and a dictionary built from the create body, are not owner-only.
        Assert.NotEmpty(TeamConfigurationProblems(
            reown.Replace("=> new() { [\"ownerid@odata.bind\"] = $\"/teams({teamId:D})\" };",
                "{ var b = Body(\"n\", teamId); b[\"ownerid@odata.bind\"] = $\"/teams({teamId:D})\"; return b; }"),
            "Seeded.cs", "Reown", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(
            reown.Replace("=> new() { [\"ownerid@odata.bind\"]", "=> new(Body(\"n\", teamId)) { [\"ownerid@odata.bind\"]"),
            "Seeded.cs", "Reown", none, CustomerConfigurationShape));

        // #2429 review — the re-own PATCH's TABLE. Must-not-fire: a const of the file, and a parameter of the sending method that every
        // call passes as a configuration table. Must-fire: a literal of another table, a const of another table, a parameter one call
        // passes as another table, a parameter passed by a name, a table held in a local.
        Assert.NotEmpty(TeamConfigurationProblems(
            reown.Replace("$\"sprk_fieldmappingrules({id:D})\"", "$\"sprk_matters({id:D})\""), "Seeded.cs", "Reown", none, CustomerConfigurationShape));
        var viaConst = reown.Replace("$\"sprk_fieldmappingrules({id:D})\"", "$\"{Set}({id:D})\"")
            .Replace("class S {", "class S { private const string Set = \"sprk_fieldmappingrules\";");
        Assert.Empty(TeamConfigurationProblems(viaConst, "Seeded.cs", "Reown", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(
            viaConst.Replace("= \"sprk_fieldmappingrules\";", "= \"sprk_matters\";"), "Seeded.cs", "Reown", none, CustomerConfigurationShape));
        var viaParameter = reown.Replace(reownSend,
                "await ReownOne(\"sprk_fieldmappingrules\", id, teamId); await ReownOne(\"sprk_fieldmappingprofiles\", id, teamId); ")
            .Replace("} " + reownMember, "} private async Task ReownOne(string entitySet, Guid id, Guid teamId) { " +
                reownSend.Replace("$\"sprk_fieldmappingrules({id:D})\"", "$\"{entitySet}({id:D})\"") + "} " + reownMember);
        Assert.Empty(TeamConfigurationProblems(viaParameter, "Seeded.cs", "Reown", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(
            viaParameter.Replace("ReownOne(\"sprk_fieldmappingprofiles\"", "ReownOne(\"sprk_matters\""), "Seeded.cs", "Reown", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(
            viaParameter.Replace("ReownOne(\"sprk_fieldmappingprofiles\", id, teamId)", "ReownOne(id: id, teamId: teamId, entitySet: other)"),
            "Seeded.cs", "Reown", none, CustomerConfigurationShape));
        Assert.NotEmpty(TeamConfigurationProblems(
            reown.Replace("$\"sprk_fieldmappingrules({id:D})\"", "$\"{set}({id:D})\"").Replace(reownSend, "var set = Pick(); " + reownSend),
            "Seeded.cs", "Reown", none, CustomerConfigurationShape));
    }

    /// <summary>The problems of one team-owned configuration member of <paramref name="shape"/> (see the two section comments).</summary>
    private static IEnumerable<string> TeamConfigurationProblems(
        string code, string fileName, string member, IReadOnlySet<string> globalKeys, TeamConfigurationShape shape)
    {
        var team = shape.TeamParse.Match(code);
        if (!team.Success)
        {
            yield return $"{fileName}: does not parse its owner team from {shape.TeamProperty}";
            yield break;
        }

        if (MethodBody(code, member) is not { } body)
        {
            yield return $"{fileName}.{member}: member not found";
            yield break;
        }

        var writes = OwnerWritesIn(body, globalKeys).ToList();
        if (writes.Count == 0)
            yield return $"{fileName}.{member}: censused as {shape.Kind} but writes no owner";

        var teamName = new Regex(@"\b" + Regex.Escape(team.Groups["name"].Value) + @"\b");
        foreach (var (_, valueStart) in writes)
        {
            var (end, _) = ValueEnd(body, valueStart);
            var value = body[valueStart..end];
            if (HardCodedId.IsMatch(value) || !teamName.IsMatch(value))
                yield return $"{fileName}.{member}: owner value `{value.Trim()}` is not the team id parsed from {shape.TeamProperty}";
        }

        var sets = PostEntitySet.Matches(code).Select(m => m.Groups["set"].Value.Trim()).ToList();
        if (sets.Count == 0)
            yield return $"{fileName}: creates nothing through a literal POST";

        foreach (var set in sets.Where(s => !shape.Sets.Contains(s, StringComparer.Ordinal)))
            yield return $"{fileName}: creates through a POST to {set}, not only {string.Join(" / ", shape.Sets.Select(x => x.Trim('"')))} ({shape.Kind})";

        // A PATCH carries no owner (RestrictedContentConfiguration: an existing row is never re-owned). The PATCH is its statement plus
        // every `<request>.Content = ...` statement of the request local it assigns, so a body set on the next line is seen too.
        // CustomerConfiguration (design §13.3a; owner decision 2026-12-01) may re-own an existing row, but only through an OWNER-ONLY
        // member (its body writes the owner key and no other key): no inline owner, and never a create member's body in a PATCH.
        var memberCall = new Regex(@"\b" + Regex.Escape(member) + @"\s*\(");
        var ownerLocals = new Regex(@"\bvar\s+(?<name>\w+)\s*=\s*" + Regex.Escape(member) + @"\s*\(").Matches(code)
            .Select(m => new Regex(@"\b" + Regex.Escape(m.Groups["name"].Value) + @"\b")).ToList();
        var reownMember = shape.AllowsOwnerOnlyReown && IsOwnerOnlyMember(body, globalKeys);
        foreach (var (statement, patchIndex) in PatchStatementsWithContent(code))
        {
            var inline = OwnerWritesIn(statement, globalKeys).Any() || statement.Contains("ownerid", StringComparison.OrdinalIgnoreCase);
            var viaMember = memberCall.IsMatch(statement) || ownerLocals.Any(local => local.IsMatch(statement));
            if (inline || (viaMember && !reownMember))
                yield return $"{fileName}: a PATCH carries an owner (`{statement.Trim()}`)" + (shape.AllowsOwnerOnlyReown
                    ? "; an existing row is re-owned only through an owner-only member"
                    : "; an existing row is never re-owned");
            else if (viaMember && ReownTargetProblem(code, statement, patchIndex, shape) is { } target)
                yield return $"{fileName}: a re-own PATCH (`{statement.Trim()}`) {target}";
        }

        foreach (var problem in TeamValueProblems(code, fileName, member, team.Groups["name"].Value, shape))
            yield return problem;

        foreach (var problem in SendShapeProblems(code, fileName, shape))
            yield return problem;
    }

    /// <summary>The InterStepState team-id properties of the team-owned configuration kinds: a file of one kind never reads another's.</summary>
    private static readonly string[] TeamConfigurationProperties = { "RestrictedContentOwnerTeamId", "CustomerConfigurationOwnerTeamId" };

    /// <summary>
    /// #2429 review: the team id reaches the owner value by VALUE, within the file (see the section comment): bound once by the kind's own
    /// parse, never reassigned, the other kind's property never read, and every call of a member that declares a parameter named like
    /// the parsed local passes exactly that local there.
    /// </summary>
    private static IEnumerable<string> TeamValueProblems(string code, string fileName, string member, string teamLocal, TeamConfigurationShape shape)
    {
        foreach (var other in TeamConfigurationProperties.Where(p => p != shape.TeamProperty))
        {
            if (Regex.IsMatch(code, @"\b" + Regex.Escape(other) + @"\b"))
                yield return $"{fileName}: reads {other}, another kind's team id; a {shape.Kind} file reads only {shape.TeamProperty}";
        }

        var local = Regex.Escape(teamLocal);
        if (Regex.Matches(code, @"\bout\s+(?:var\s+|Guid\s+)?" + local + @"\b").Count != 1)
            yield return $"{fileName}: binds `{teamLocal}` more than once; it is bound only by the parse of {shape.TeamProperty}";

        foreach (Match assignment in Regex.Matches(code, @"(?<![\w.])" + local + @"\s*(?:=(?![=>])|\?\?=)"))
            yield return $"{fileName}: assigns `{teamLocal}` (line {SourceScan.LineOf(code, assignment.Index)}); the team id parsed from {shape.TeamProperty} is never replaced";

        var declarations = CallableDeclarations(code);
        if (declarations.Any(d => d.Name == member && d.TeamIndex(teamLocal) >= 0)
            && !CallsOf(code, member).Any(call => !IsDeclaration(call.Args, teamLocal)))
            yield return $"{fileName}.{member}: takes `{teamLocal}` but is never called in this file, so the value it receives is not checked";

        foreach (var name in declarations.Where(d => d.TeamIndex(teamLocal) >= 0).Select(d => d.Name).Distinct(StringComparer.Ordinal))
        {
            var overloads = declarations.Where(d => d.Name == name).ToList();
            foreach (var call in CallsOf(code, name))
            {
                if (IsDeclaration(call.Args, teamLocal))
                    continue;

                var candidates = overloads.Where(d => d.Required <= call.Args.Count && call.Args.Count <= d.Parameters.Count).ToList();
                if (candidates.Count > 0 && candidates.All(d => d.TeamIndex(teamLocal) < 0))
                    continue; // another overload, which takes no team id

                var index = candidates.Select(d => d.TeamIndex(teamLocal)).FirstOrDefault(i => i >= 0, overloads.First(d => d.TeamIndex(teamLocal) >= 0).TeamIndex(teamLocal));
                var value = TeamArgument(call.Args, teamLocal, index);
                if (value != teamLocal)
                    yield return $"{fileName}: {name}(…) at line {SourceScan.LineOf(code, call.Index)} passes `{value ?? "(nothing)"}` as `{teamLocal}`; " +
                                 $"every call passes the team id parsed from {shape.TeamProperty}";
            }
        }
    }

    /// <summary>The value a call passes for the parameter <paramref name="name"/>: its named argument, else the one at <paramref name="index"/>.</summary>
    private static string? TeamArgument(IReadOnlyList<string> args, string name, int index)
    {
        var named = new Regex(@"^" + Regex.Escape(name) + @"\s*:(?!:)\s*(?<value>.+)$", RegexOptions.Singleline);
        foreach (var arg in args)
        {
            if (named.Match(arg) is { Success: true } m)
                return m.Groups["value"].Value.Trim();
        }

        return index < args.Count && !NamedArgument.IsMatch(args[index]) ? args[index] : null;
    }

    private static readonly Regex NamedArgument = new(@"^[A-Za-z_]\w*\s*:(?!:)", RegexOptions.Compiled);

    /// <summary>A parameter declaration: an optional modifier, a type, the name, an optional default.</summary>
    private static Regex ParameterNamed(string name) => new(
        @"^(?:\[[^\]]*\]\s*)?(?:(?:this|params|in|scoped)\s+)?(?<type>[A-Za-z_][\w.]*(?:<.*>)?\??(?:\[\])?)\s+" + Regex.Escape(name) + @"(?:\s*=.*)?$",
        RegexOptions.Singleline);

    private static bool IsDeclaration(IReadOnlyList<string> args, string teamLocal)
        => args.Any(a => ParameterNamed(teamLocal).Match(a) is { Success: true } m && m.Groups["type"].Value is not ("out" or "ref" or "var" or "return" or "await" or "new"));

    private sealed record CallableDeclaration(string Name, IReadOnlyList<string> Parameters, int Required)
    {
        public int TeamIndex(string teamLocal)
        {
            for (var i = 0; i < Parameters.Count; i++)
            {
                if (ParameterNamed(teamLocal).Match(Parameters[i]) is { Success: true } m && m.Groups["type"].Value is not ("out" or "ref" or "var"))
                    return i;
            }

            return -1;
        }
    }

    private static readonly Regex CallableOpen = new(@"(?<![\w.])(?<name>[A-Za-z_]\w*)\s*(?:<[^<>();]*>)?\s*\(", RegexOptions.Compiled);

    private static readonly HashSet<string> NotCallables = new(StringComparer.Ordinal)
    {
        "if", "while", "for", "foreach", "switch", "catch", "using", "lock", "return", "nameof", "typeof", "sizeof", "default", "when", "new",
        "await", "throw", "checked", "unchecked", "fixed",
    };

    /// <summary>Every member (method, local function, constructor, primary constructor) whose parameter list declares a typed parameter.</summary>
    private static List<CallableDeclaration> CallableDeclarations(string code)
    {
        var result = new List<CallableDeclaration>();
        foreach (Match open in CallableOpen.Matches(code))
        {
            var name = open.Groups["name"].Value;
            if (NotCallables.Contains(name) || ArgumentsAt(code, open.Index + open.Length - 1) is not { } parsed)
                continue;

            var parameters = parsed.Args;
            if (parameters.Count == 0 || !parameters.All(p => Regex.IsMatch(p, @"^(?:\[[^\]]*\]\s*)?(?:(?:this|params|in|out|ref|scoped)\s+)?[A-Za-z_][\w.]*(?:<.*>)?\??(?:\[\])?\s+[A-Za-z_]\w*(?:\s*=.*)?$", RegexOptions.Singleline))
                || parameters.Any(p => Regex.IsMatch(p, @"^(?:out|ref)\s+var\s")))
                continue;

            result.Add(new CallableDeclaration(name, parameters, parameters.Count(p => !p.Contains('=', StringComparison.Ordinal))));
        }

        return result;
    }

    /// <summary>Every call (or declaration) of <paramref name="name"/>: its index and its top-level arguments.</summary>
    private static IEnumerable<(int Index, List<string> Args)> CallsOf(string code, string name)
    {
        foreach (Match open in new Regex(@"(?<![\w])" + Regex.Escape(name) + @"\s*(?:<[^<>();]*>)?\s*\(").Matches(code))
        {
            if (ArgumentsAt(code, open.Index + open.Length - 1) is { } parsed)
                yield return (open.Index, parsed.Args);
        }
    }

    /// <summary>
    /// The top-level, trimmed arguments of the parenthesised list that opens at <paramref name="open"/>, skipping string and char literals
    /// (interpolation holes included) and splitting only at depth 0; a <c>&lt;</c> right after an identifier opens a generic argument
    /// list. Null when the list does not close.
    /// </summary>
    private static (List<string> Args, int Close)? ArgumentsAt(string code, int open)
    {
        var args = new List<string>();
        var depth = 0;
        var angle = 0;
        var start = open + 1;
        var i = open + 1;
        while (i < code.Length)
        {
            var c = code[i];
            if (c is '"' or '\'')
            {
                i = SkipLiteral(code, i);
                continue;
            }

            if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c == '<' && i > 0 && (char.IsLetterOrDigit(code[i - 1]) || code[i - 1] == '_'))
            {
                angle++;
            }
            else if (c == '>' && angle > 0 && code[i - 1] != '=')
            {
                angle--;
            }
            else if (c is ')' or ']' or '}')
            {
                if (depth == 0)
                {
                    if (c != ')')
                        return null;
                    var last = code[start..i].Trim();
                    if (last.Length > 0 || args.Count > 0)
                        args.Add(last);
                    return (args, i);
                }

                depth--;
            }
            else if (c == ',' && depth == 0 && angle == 0)
            {
                args.Add(code[start..i].Trim());
                start = i + 1;
            }
            else if (c == ';' && depth == 0)
            {
                return null;
            }

            i++;
        }

        return null;
    }

    /// <summary>The index after the string or char literal that starts at <paramref name="i"/>. A non-verbatim literal ends at a line
    /// break too (the comment stripping can cut one short), so a damaged literal never swallows the rest of the file.</summary>
    private static int SkipLiteral(string code, int i)
    {
        if (code[i] == '\'')
        {
            i++;
            while (i < code.Length && code[i] != '\'' && code[i] != '\n')
                i += code[i] == '\\' ? 2 : 1;
            return Math.Min(i + 1, code.Length);
        }

        var verbatim = false;
        var interpolated = false;
        for (var j = i - 1; j >= 0 && code[j] is '@' or '$'; j--)
        {
            verbatim |= code[j] == '@';
            interpolated |= code[j] == '$';
        }

        i++;
        while (i < code.Length)
        {
            var c = code[i];
            if (!verbatim && c == '\n')
                return i;
            if (!verbatim && c == '\\')
            {
                i += 2;
                continue;
            }

            if (c == '"')
            {
                if (verbatim && i + 1 < code.Length && code[i + 1] == '"')
                {
                    i += 2;
                    continue;
                }

                return i + 1;
            }

            if (interpolated && c == '{')
            {
                if (i + 1 < code.Length && code[i + 1] == '{')
                {
                    i += 2;
                    continue;
                }

                var holeDepth = 1;
                i++;
                while (i < code.Length && holeDepth > 0)
                {
                    if (code[i] is '"' or '\'')
                    {
                        i = SkipLiteral(code, i);
                        continue;
                    }

                    if (code[i] == '{')
                        holeDepth++;
                    else if (code[i] == '}')
                        holeDepth--;
                    i++;
                }

                continue;
            }

            i++;
        }

        return code.Length;
    }

    private static readonly Regex HttpMethodToken = new(@"\bHttpMethod\b", RegexOptions.Compiled);

    private static readonly Regex HttpMethodLiteral = new(@"^HttpMethod\.(?:Get|Post|Put|Patch|Delete|Head|Options)\b(?!\s*\()", RegexOptions.Compiled);

    private static readonly Regex HttpMethodParameter = new(@"^HttpMethod\s+[A-Za-z_]\w*\s*[,)]", RegexOptions.Compiled);

    private static readonly Regex HelperSend = new(@"\b\w*(?:Post|Put|Patch)(?:AsJson)?Async\s*\(", RegexOptions.Compiled);

    /// <summary>
    /// #2429 review: every request's method is a literal argument, or a parameter forwarded unchanged, so the literal-POST check sees every
    /// create (see the section comment).
    /// </summary>
    private static IEnumerable<string> SendShapeProblems(string code, string fileName, TeamConfigurationShape shape)
    {
        foreach (Match send in HelperSend.Matches(code))
            yield return $"{fileName}: sends through {send.Value.TrimEnd('(', ' ')} (line {SourceScan.LineOf(code, send.Index)}); a {shape.Kind} " +
                         "file sends only requests whose method is a literal HttpMethod argument";

        var literalPosts = 0;
        foreach (Match token in HttpMethodToken.Matches(code))
        {
            var before = code[..token.Index].TrimEnd();
            var rest = code[token.Index..];
            var argumentPosition = before.EndsWith('(') || before.EndsWith(',');
            var comparison = before.EndsWith("==", StringComparison.Ordinal) || before.EndsWith("!=", StringComparison.Ordinal);
            if (HttpMethodLiteral.Match(rest) is { Success: true } literal)
            {
                var after = rest[literal.Length..].TrimStart();
                if (comparison)
                    continue;
                if (argumentPosition && (after.StartsWith(',') || after.StartsWith(')')))
                {
                    if (literal.Value == "HttpMethod.Post")
                        literalPosts++;
                    continue;
                }
            }
            else if (argumentPosition && HttpMethodParameter.IsMatch(rest))
            {
                continue; // a parameter of a forwarding helper
            }

            var end = rest.IndexOfAny(new[] { ';', '\n' });
            var snippet = (end > 0 ? rest[..end] : rest).Trim();
            yield return $"{fileName}: an HTTP method that is not a literal argument (line {SourceScan.LineOf(code, token.Index)}: `{snippet}`); " +
                         $"a {shape.Kind} file's sends name HttpMethod.Get/Post/Patch/... directly or forward a parameter";
        }

        if (literalPosts != PostEntitySet.Matches(code).Count)
            yield return $"{fileName}: an HttpMethod.Post is not followed by its entity set ({literalPosts} POST(s), " +
                         $"{PostEntitySet.Matches(code).Count} with an entity set); a {shape.Kind} file's creates name their table next to the method";
    }

    /// <summary>
    /// Ontology task 148 (uac-r2 F3): every CALLER of <c>SecureChildReconciler.ReownOrdinaryRowAsync</c>, by member, with its
    /// count. The entry point's team is the caller's, so each caller must decide it from the resolver's answer (D-130/D-134)
    /// with secure-parent precedence; a new caller is reviewed here, not found later.
    /// </summary>
    private sealed record OrdinaryReownCaller(string FileName, string Member, int Calls, string Reason);

    private static readonly IReadOnlyList<OrdinaryReownCaller> OrdinaryReownCallers = new[]
    {
        new OrdinaryReownCaller("SignalWriter.cs", "ReassignNoCoreOwnerAsync", 1,
            "Ontology task 143: the nightly evaluator's no-core Signal follows its item's owner answer (the team DeriveCoreRecordAsync " +
            "resolved through IRecordOwnershipResolver, D-130/D-134)."),
        new OrdinaryReownCaller("TodoAssigneeOwnerReconciliationJob.cs", "RepairAsync", 1,
            "Ontology task 148 (D-135 item 2): a personal To Do's Signal or Decision Record follows its current Assigned To's team " +
            "(PersonalToDoAssignee + IRecordOwnershipResolver.ForUserTeam), or the resolver's answer for the To Do; skipped when " +
            "the row's parents resolve secure or refuse, when the row is cored, user-owned or Secure-team-owned. Report-only " +
            "unless Ontology:TodoAssigneeOwner:WritesEnabled=true."),
    };

    private static readonly Regex OrdinaryReownCall = new(@"\.ReownOrdinaryRowAsync\s*\(", RegexOptions.Compiled);

    /// <summary>
    /// Fix round (A-K6): every CALLER of <c>SecureChildReconciler.ReownFiledRootAsync</c>, by member, with its count (the
    /// <see cref="EveryOrdinaryReownCallerIsCensused"/> precedent). The writer's team is the caller's, so each caller must take
    /// it from the resolver over the root's family, behind both write switches; a new caller is reviewed here.
    /// </summary>
    private static readonly IReadOnlyList<OrdinaryReownCaller> RootReownCallers = new[]
    {
        new OrdinaryReownCaller("SecureRootInheritance.Cascade.cs", "FollowFamilyOwnersAsync", 1,
            "Owner decision 2026-10-29: the follow-parents pass's root-owner step re-owns an ordinary work assignment or project to " +
            "the team IRecordOwnershipResolver answers for its family (the question creation asks for the row; an unfiled " +
            "person-owned root, its person's business-unit team) — only when SecureRoot:Inheritance:RootOwnerWritesEnabled AND " +
            "SecureChild:Reconciliation:OrdinaryMovesWritesEnabled are true and the recent-changes stop is not set."),
    };

    private static readonly Regex RootReownCall = new(@"\.ReownFiledRootAsync\s*\(", RegexOptions.Compiled);

    [Fact(DisplayName = "Fix round (A-K6): every caller of ReownFiledRootAsync is censused, by member, with its count")]
    public void EveryRootReownCallerIsCensused()
    {
        var actual = ScanCalls(ServerFiles(), RootReownCall);
        var expected = RootReownCallers.ToDictionary(c => (c.FileName, c.Member), c => c.Calls);
        var problems = new List<string>();
        foreach (var ((file, member), lines) in actual.OrderBy(kv => kv.Key.File, StringComparer.Ordinal))
        {
            if (!expected.TryGetValue((file, member), out var count))
                problems.Add($"UNLISTED root re-own caller {file}.{member}: lines {string.Join(", ", lines)}");
            else if (count != lines.Count)
                problems.Add($"COUNT CHANGED for {file}.{member}: census says {count}, source has {lines.Count}");
        }

        problems.AddRange(expected.Keys.Where(k => !actual.ContainsKey(k)).Select(k => $"STALE census entry {k.FileName}.{k.Member}"));
        Assert.True(problems.Count == 0,
            "The ReownFiledRootAsync caller census does not match the source (owner decision 2026-10-29, fix round A-K6). A caller " +
            "names the team, so it must take it from the resolver over the root's family; list it with its reason:\n" +
            string.Join("\n", problems));

        // Negative control: the scan sees a call (and attributes it to its member) and ignores the declaration.
        var seeded = new Dictionary<string, string>
        {
            ["Seed.cs"] = "public sealed class Seed {\n public async Task<int> Caller(Guid id) {\n" +
                          "  var r = await reconciler.ReownFiledRootAsync(\"sprk_project\", id, team, ct);\n return 1; }\n" +
                          " public async Task<OrdinaryRowReownResult> ReownFiledRootAsync(string table, Guid id, Guid teamId, CancellationToken ct) { return null; }\n}",
        };
        Assert.Equal(new[] { ("Seed.cs", "Caller") }, ScanCalls(seeded, RootReownCall).Keys.ToArray());
    }

    [Fact(DisplayName = "Ontology 148: every caller of ReownOrdinaryRowAsync is censused, by member, with its count")]
    public void EveryOrdinaryReownCallerIsCensused()
    {
        var actual = ScanCalls(ServerFiles(), OrdinaryReownCall);
        var expected = OrdinaryReownCallers.ToDictionary(c => (c.FileName, c.Member), c => c.Calls);
        var problems = new List<string>();
        foreach (var ((file, member), lines) in actual.OrderBy(kv => kv.Key.File, StringComparer.Ordinal))
        {
            if (!expected.TryGetValue((file, member), out var count))
                problems.Add($"UNLISTED re-own caller {file}.{member}: lines {string.Join(", ", lines)}");
            else if (count != lines.Count)
                problems.Add($"COUNT CHANGED for {file}.{member}: census says {count}, source has {lines.Count}");
        }

        problems.AddRange(expected.Keys.Where(k => !actual.ContainsKey(k)).Select(k => $"STALE census entry {k.FileName}.{k.Member}"));
        Assert.True(problems.Count == 0,
            "The ReownOrdinaryRowAsync caller census does not match the source (ontology task 148, uac-r2 F3). A caller names the " +
            "team, so it must take it from the resolver with secure-parent precedence; list it with its reason:\n" +
            string.Join("\n", problems));

        // Negative control: the scan sees a call (and attributes it to its member) and ignores the declaration.
        var seeded = new Dictionary<string, string>
        {
            ["Seed.cs"] = "public sealed class Seed {\n public async Task<int> Caller(Guid id) {\n" +
                          "  var r = await reconciler.ReownOrdinaryRowAsync(\"sprk_signal\", id, team, ct);\n return 1; }\n" +
                          " public async Task<OrdinaryRowReownResult> ReownOrdinaryRowAsync(string table, Guid id, Guid teamId, CancellationToken ct) { return null; }\n}",
        };
        Assert.Equal(new[] { ("Seed.cs", "Caller") }, ScanCalls(seeded, OrdinaryReownCall).Keys.ToArray());
    }

    // ── Ontology 042b round 3 (adversarial K3): the Assign primitive ─────────────────────────────────────────────────────────────
    // OntologyWriterDataverseClient.AssignAsync re-owns a row of ANY table through an SDK AssignRequest, a shape the owner-write scanner
    // above does not see (MAINTENANCE PROCEDURE item 4). Every caller of it, and every AssignRequest, is listed here by member with its
    // count, so a new caller fails the build until it is reviewed (it must take its owner from IRecordOwnershipResolver).
    private sealed record AssignCaller(string FileName, string Member, int Calls, string Reason);

    private static readonly IReadOnlyList<AssignCaller> AssignCallers = new[]
    {
        new AssignCaller("OntologyWriterDataverseClient.cs", "AssignAsync", 1,
            "The primitive itself: an SDK AssignRequest on the ontology writer's connection, which holds Assign on sprk_decisionrecord only "
            + "(D-33c); any other table fails on the platform."),
        new AssignCaller("GateDecisionRecordSharing.cs", "ReownAsync", 1,
            "Ontology 042b (D-169): the gate Decision Record re-own, only after IRecordOwnershipResolver answered an ordinary team for the "
            + "communication and the record's stamps; the owner is read back before any share is revoked."),
        new AssignCaller("GateDecisionRecordSharing.cs", "ReownToDirectAsync", 1,
            "uac-r2 task 198 Part E (ontology D-215): the gate Decision Record of an unfiled message the Direct-message owner team owns "
            + "(the one Direct check, ids only) is assigned to that team; the caches are evicted and the owner read back before any "
            + "participant is granted or any other share revoked. A Secure-team-owned record is left to SecureChildReconciler."),
        new AssignCaller("RuleSetEndpoints.cs", "AssignRuleSet", 1,
            "ebilling-r1: RuleSetService.AssignAsync assigns a billing rule set to a scope (ClientDefault or a firm). It writes rule-set "
            + "columns, not an owner, and builds no AssignRequest; listed because the call regex matches any .AssignAsync."),
    };

    // 042b round 4: a member access on AssignAsync with any spacing (a call, a method group, `this.`, `?.`, a line break after the dot or
    // before the parenthesis), and `new AssignRequest` however qualified (`global::`, a namespace).
    private static readonly Regex AssignCall = new(
        @"\.\s*AssignAsync\b|\bnew\s+(?:global::)?(?:\w+\s*\.\s*)*AssignRequest\b", RegexOptions.Compiled);

    // 042b round 4: a regex over call shapes cannot see an AssignRequest built through a using alias (`new Assign { ... }`) or a
    // target-typed `new()`. Both need the TYPE named somewhere in code (the alias's declaration, the variable's or parameter's type), so the
    // type token itself is censused, by member, wherever it appears outside comments. Only the primitive names it today.
    private static readonly Regex AssignRequestToken = new(@"\bAssignRequest\b", RegexOptions.Compiled);

    private static readonly IReadOnlyList<AssignCaller> AssignRequestTokens = new[]
    {
        new AssignCaller("OntologyWriterDataverseClient.cs", "AssignAsync", 1,
            "The primitive itself: the one AssignRequest the server builds (see AssignCallers)."),
    };

    private static List<string> AssignCensusProblems(
        Dictionary<(string File, string Member), List<int>> actual, IReadOnlyList<AssignCaller> listed)
    {
        var expected = listed.ToDictionary(c => (c.FileName, c.Member), c => c.Calls);
        var problems = new List<string>();
        foreach (var ((file, member), lines) in actual.OrderBy(kv => kv.Key.File, StringComparer.Ordinal))
        {
            if (!expected.TryGetValue((file, member), out var count))
                problems.Add($"UNLISTED Assign caller {file}.{member}: lines {string.Join(", ", lines)}");
            else if (count != lines.Count)
                problems.Add($"COUNT CHANGED for {file}.{member}: census says {count}, source has {lines.Count}");
        }

        problems.AddRange(expected.Keys.Where(k => !actual.ContainsKey(k)).Select(k => $"STALE Assign census entry {k.FileName}.{k.Member}"));
        return problems;
    }

    [Fact(DisplayName = "Ontology 042b r3: every AssignAsync call and AssignRequest in the server is censused, by member, with its count")]
    public void EveryAssignCallerIsCensused()
    {
        var files = ServerFiles();
        var problems = AssignCensusProblems(ScanCalls(files, AssignCall), AssignCallers)
            .Concat(AssignCensusProblems(ScanCalls(files, AssignRequestToken), AssignRequestTokens).Select(p => "AssignRequest token: " + p))
            .ToList();
        Assert.True(problems.Count == 0,
            "The Assign census does not match the source (ontology 042b rounds 3-4). An Assign re-owns a row of any table outside the "
            + "owner-write scanner; a new caller, or a new mention of the AssignRequest type (an alias, a target-typed new()), must take its "
            + "owner from IRecordOwnershipResolver and be listed with its reason:\n"
            + string.Join("\n", problems));
    }

    [Fact(DisplayName = "Ontology 042b r3/r4: negative control — every AssignAsync access and AssignRequest shape fails the Assign census; a declaration does not")]
    public void AssignCallDetector_NegativeControl()
    {
        var code = SourceScan.CodeText(new[]
        {
            "using AssignAlias = Microsoft.Crm.Sdk.Messages.AssignRequest;",
            "internal sealed class Seeded",
            "{",
            "    public Task AssignAsync(string table, Guid id, EntityReference assignee, CancellationToken ct = default) => Task.CompletedTask;",
            "    private async Task Rogue(Guid id, Guid team) { await _writer.AssignAsync(\"account\", id, new EntityReference(\"team\", team)); }",
            "    private Task Raw(Guid id, Guid team) => _org.ExecuteAsync(new AssignRequest { Target = new EntityReference(\"contact\", id) });",
            "    private Task Qualified(Guid id) => _org.ExecuteAsync(new Microsoft.Crm.Sdk.Messages.AssignRequest { Target = null });",
            "    private Task Global(Guid id) => _org.ExecuteAsync(new global::Microsoft.Crm.Sdk.Messages.AssignRequest { Target = null });",
            "    private Task Aliased(Guid id) => _org.ExecuteAsync(new AssignAlias { Target = null });",
            "    private Task TargetTyped(Guid id) { AssignRequest request = new() { Target = null }; return _org.ExecuteAsync(request); }",
            "    private async Task DotThenBreak(Guid id) { await _writer.",
            "        AssignAsync(\"account\", id, null!); }",
            "    private async Task BreakThenParen(Guid id) { await _writer.AssignAsync",
            "        (\"account\", id, null!); }",
            "    private Func<string, Guid, EntityReference, CancellationToken, Task> MethodGroup() { var f = _writer.AssignAsync; return f; }",
            "    private async Task ThisCall(Guid id) { await this.AssignAsync(\"account\", id, null!); }",
            "    private async Task Conditional(Guid id) { await _writer?.AssignAsync(\"account\", id, null!)!; }",
            "    private async Task Threads(ThreadResolutionRequest r) { await _threads.ResolveAndAssignAsync(r); }",
            "    private async Task Private(Guid id) { await AssignAsync(\"sprk_signal\", id, null!); }",
            "    private Task Request(Guid id) => _org.ExecuteAsync(new AssignRequestFactory().Build(id));",
            "    // a comment naming _writer.AssignAsync( and new AssignRequest is not code",
            "}",
        });
        var files = new Dictionary<string, string> { ["Seeded.cs"] = code };
        var sites = ScanCalls(files, AssignCall);
        var tokens = ScanCalls(files, AssignRequestToken);

        // Must fire (the call regex): every member access on AssignAsync and every `new [global::][Ns.]AssignRequest`.
        Assert.Equal(
            new[] { "BreakThenParen", "Conditional", "DotThenBreak", "Global", "MethodGroup", "Qualified", "Raw", "Rogue", "ThisCall" },
            sites.Keys.Select(k => k.Member).OrderBy(m => m, StringComparer.Ordinal));

        // Must fire (the type token): the alias's declaration (outside any member) and the target-typed new()'s variable type — the two
        // shapes the call regex cannot see — plus every spelled AssignRequest.
        Assert.Equal(
            new[] { "(file)", "Global", "Qualified", "Raw", "TargetTyped" },
            tokens.Keys.Select(k => k.Member).OrderBy(m => m, StringComparer.Ordinal));

        // Must not fire on either: the declaration, ResolveAndAssignAsync, the unqualified private call, AssignRequestFactory, the comment.
        foreach (var quiet in new[] { "Seeded", "AssignAsync", "Threads", "Private", "Request" })
        {
            Assert.DoesNotContain(sites.Keys, k => k.Member == quiet);
            Assert.DoesNotContain(tokens.Keys, k => k.Member == quiet);
        }

        var problems = AssignCensusProblems(sites, new[] { new AssignCaller("Seeded.cs", "Raw", 1, "listed"), new AssignCaller("Seeded.cs", "Gone", 1, "stale") });
        Assert.Equal(9, problems.Count);
        Assert.Contains(problems, p => p.StartsWith("UNLISTED Assign caller Seeded.cs.Rogue", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("STALE Assign census entry Seeded.cs.Gone", StringComparison.Ordinal));
        Assert.Empty(AssignCensusProblems(sites, sites.Select(kv => new AssignCaller(kv.Key.File, kv.Key.Member, kv.Value.Count, "x")).ToList()));
        Assert.Contains(AssignCensusProblems(tokens, AssignRequestTokens), p => p.StartsWith("UNLISTED Assign caller Seeded.cs.(file)", StringComparison.Ordinal));
    }

    /// <summary>(file, member) → the 1-based lines of each match of <paramref name="call"/>.</summary>
    private static Dictionary<(string File, string Member), List<int>> ScanCalls(IReadOnlyDictionary<string, string> files, Regex call)
    {
        var sites = new Dictionary<(string, string), List<int>>();
        foreach (var (fileName, code) in files)
        {
            var members = MemberDeclaration.Matches(code).ToList();
            foreach (Match match in call.Matches(code))
            {
                var site = (fileName, MemberNameAt(code, members, match.Index));
                if (!sites.TryGetValue(site, out var list))
                    sites[site] = list = new List<int>();
                list.Add(SourceScan.LineOf(code, match.Index));
            }
        }

        return sites;
    }

    /// <summary>True when every <see cref="OrdinaryReownGuards"/> appears, in order, before the member's first owner write.</summary>
    private static bool OrdinaryReownGuardsComeFirst(string memberBody, IReadOnlySet<string>? globalKeys = null)
    {
        var writes = OwnerWritesIn(memberBody, globalKeys ?? new HashSet<string>()).Select(w => w.Index).ToList();
        if (writes.Count == 0)
            return false;

        var at = 0;
        foreach (var guard in OrdinaryReownGuards)
        {
            var index = memberBody.IndexOf(guard, at, StringComparison.Ordinal);
            if (index < 0 || index > writes.Min())
                return false;
            at = index + guard.Length;
        }

        return true;
    }

    /// <summary>The scan of one written key against its census list: unlisted members, changed counts, stale entries.</summary>
    private static List<string> WriteCensusProblems(
        IReadOnlyDictionary<(string File, string Member), List<int>> actual, IEnumerable<OwnerWriteEntry> entries, string what)
    {
        var expected = entries.ToDictionary(e => (e.FileName, e.Member), e => e.Writes);
        var problems = new List<string>();

        foreach (var ((file, member), lines) in actual.OrderBy(kv => kv.Key.File, StringComparer.Ordinal))
        {
            if (!expected.TryGetValue((file, member), out var count))
                problems.Add($"UNLISTED {what} in {file}.{member}: lines {string.Join(", ", lines)}");
            else if (count != lines.Count)
                problems.Add($"COUNT CHANGED for {file}.{member}: census says {count}, source has {lines.Count} (lines {string.Join(", ", lines)})");
        }

        foreach (var key in expected.Keys.Where(k => !actual.ContainsKey(k)))
            problems.Add($"CENSUSED BUT ABSENT: {key.FileName}.{key.Member}. Remove the entry if the {what} was deleted.");

        return problems;
    }

    // =============================================================================================
    // DIRECT owningbusinessunit WRITES (task 182, ontology child-record contract C3/C7, audit F4)
    // ---------------------------------------------------------------------------------------------
    // A row's business unit DERIVES from its owner (RecordOwnershipResolver remarks). A writer that sets
    // owningbusinessunit itself places the row in a business unit no owner decision chose, so its readers are not the
    // resolver's (contract C3: "No direct owningbusinessunit writes"). Every such write in the server is listed here,
    // by member, with the ontology task that removes it, and an unlisted one fails the build. The scan is the owner-write
    // scan (every shape and spelling it sees, KNOWN LIMITS included) run on the owningbusinessunit key.
    // MAINTENANCE: never list a new write. Route the owner through IRecordOwnershipResolver and let the unit derive.
    // =============================================================================================

    private static readonly WrittenKey BusinessUnitKey = new(
        @"(?:\$@|@\$|\$|@)?""owningbusinessunit(?:@odata\.bind)?""",
        new Regex(@"const\s+string\s+(?<name>\w+)\s*=\s*(?:\$@|@\$|\$|@)?""owningbusinessunit(?:@odata\.bind)?""\s*;", RegexOptions.Compiled));

    // Empty since ontology task 143 removed the last one (SignalWriter.BuildEntity's FR-14 write): every Signal now takes the
    // resolver's team, and its business unit derives from it.
    private static readonly IReadOnlyList<OwnerWriteEntry> BusinessUnitWrites = Array.Empty<OwnerWriteEntry>();

    [Fact(DisplayName = "Task 182: every direct owningbusinessunit write in the server is censused, and each is Pending removal")]
    public void EveryBusinessUnitWriteIsCensused()
    {
        var problems = WriteCensusProblems(ScanWrites(ServerFiles(), BusinessUnitKey), BusinessUnitWrites, "owningbusinessunit write");
        problems.AddRange(BusinessUnitWrites
            .Where(e => e.Kind != OwnerWriteKind.Pending || !Regex.IsMatch(e.Reason, @"\bontology task \d+"))
            .Select(e => $"{e.FileName}.{e.Member}: a direct owningbusinessunit write is only ever Pending removal by a named ontology task"));

        Assert.True(
            problems.Count == 0,
            "Direct owningbusinessunit writes that the census does not match (task 182, contract C3). A row's business unit "
            + "derives from the owner IRecordOwnershipResolver decides; no writer sets it:\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "Task 182: negative control — an unlisted owningbusinessunit write fails the census; a read or a column list does not")]
    public void BusinessUnitWriteDetector_NegativeControl()
    {
        var code = SourceScan.CodeText(new[]
        {
            "internal sealed class Seeded",
            "{",
            "    private const string BuKey = \"owningbusinessunit\";",
            "    private void Indexer(Entity row, Guid bu) { row[\"owningbusinessunit\"] = new EntityReference(\"businessunit\", bu); }",
            "    private void Bind(Dictionary<string, object?> body, Guid bu) { body.Add(\"owningbusinessunit@odata.bind\", $\"/businessunits({bu})\"); }",
            "    private void ThroughConst(Entity row, Guid bu) { row.SetAttributeValue(BuKey, new EntityReference(\"businessunit\", bu)); }",
            "    private void Verbatim(Entity row, Guid bu) { row[@\"owningbusinessunit\"] = new EntityReference(\"businessunit\", bu); }",
            "    private void Reads(Entity row) { var bu = row.GetAttributeValue<EntityReference>(\"owningbusinessunit\"); var c = new ColumnSet(\"owningbusinessunit\"); var v = row[\"owningbusinessunit\"] == null; }",
            "    private static readonly HashSet<string> SystemColumns = new() { \"ownerid\", \"owningteam\", \"owningbusinessunit\" };",
            "    private void Selects(List<string> c) { c.Add(\"owningbusinessunit\"); var s = \"_owningbusinessunit_value\"; }",
            "}",
        });
        var files = new Dictionary<string, string> { ["Seeded.cs"] = code };

        var sites = ScanWrites(files, BusinessUnitKey);
        Assert.Equal(
            new[] { "Bind", "Indexer", "ThroughConst", "Verbatim" },
            sites.Keys.Select(k => k.Member).OrderBy(m => m, StringComparer.Ordinal));

        // Listing three of the four leaves the fourth UNLISTED; a listed write that is gone is CENSUSED BUT ABSENT.
        var listed = new[] { "Indexer", "Bind", "ThroughConst", "Gone" }
            .Select(m => new OwnerWriteEntry("Seeded.cs", m, 1, OwnerWriteKind.Pending, "ontology task 0"));
        var problems = WriteCensusProblems(sites, listed, "owningbusinessunit write");
        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, p => p.StartsWith("UNLISTED owningbusinessunit write in Seeded.cs.Verbatim", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("CENSUSED BUT ABSENT: Seeded.cs.Gone", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Task 146 r2: Routed owner writes sit in files that call the resolver; UnfiledOnly writes check the filing first")]
    public void EveryOwnerWriteKeepsItsKind()
    {
        var files = ServerFiles();
        var problems = new List<string>();

        foreach (var entry in OwnerWrites.Where(e => e.Kind == OwnerWriteKind.Routed))
        {
            if (CodeOf(files, entry.FileName) is not { } code || !ResolverCall.IsMatch(code))
                problems.Add($"{entry.FileName}.{entry.Member}: Routed, but the file makes no IRecordOwnershipResolver call");
        }

        var globalKeys = GlobalOwnerKeys(files);
        foreach (var entry in OwnerWrites.Where(e => e.Kind == OwnerWriteKind.UnfiledOnly))
        {
            var body = CodeOf(files, entry.FileName) is { } code ? MethodBody(code, entry.Member) : null;
            if (body is null || !UnfiledOnlyGateComesFirst(body, globalKeys))
                problems.Add($"{entry.FileName}.{entry.Member}: UnfiledOnly, but it does not call {UnfiledGate} before its owner write");
        }

        problems.AddRange(OwnerWrites.Where(e => e.Kind == OwnerWriteKind.JudgedOnly && !JudgedAndNeverSent.ContainsKey(e.FileName))
            .Select(e => $"{e.FileName}.{e.Member}: JudgedOnly, but the file is not in {nameof(JudgedAndNeverSent)}"));

        Assert.True(problems.Count == 0, "Owner writes that no longer keep their kind:\n" + string.Join("\n", problems));
    }

    /// <summary>True when <paramref name="memberBody"/> calls the filing gate before its first owner write — of ANY shape
    /// the owner-write census sees (b2-r1: it used to look at <c>["ownerid"] =</c> only).</summary>
    private static bool UnfiledOnlyGateComesFirst(string memberBody, IReadOnlySet<string>? globalKeys = null)
    {
        var gate = Regex.Match(memberBody, @"\b" + UnfiledGate + @"\s*\(");
        var writes = OwnerWritesIn(memberBody, globalKeys ?? new HashSet<string>()).Select(w => w.Index).ToList();
        return gate.Success && writes.Count > 0 && gate.Index < writes.Min();
    }

    [Fact(DisplayName = "Task 146 r2: negative control — an unlisted owner override is found, by member; a lost filing gate is found")]
    public void OwnerWriteDetector_NegativeControl()
    {
        // The verifier's finding, seeded: a category-routing owner override inside a file the create census lists.
        var code = SourceScan.CodeText(new[]
        {
            "internal sealed class Seeded",
            "{",
            "    private const string OwnerKey = \"ownerid@odata.bind\";",
            "    private async Task AssignCategoryTeamAsync(Dictionary<string, object> fields, Guid teamId)",
            "    {",
            "        fields[\"ownerid\"] = new EntityReference(\"team\", teamId);",
            "    }",
            "    private void Bind(Dictionary<string, object?> body, Guid team) { body[OwnerKey] = $\"/teams({team})\"; }",
            "    private void Read(Entity e) { var o = e.GetAttributeValue<EntityReference>(\"ownerid\"); var x = e[\"ownerid\"] == null; }",
            "}",
        });

        var sites = ScanOwnerWrites(new Dictionary<string, string> { ["Seeded.cs"] = code });

        Assert.Equal(2, sites.Count);
        Assert.Single(sites[("Seeded.cs", "AssignCategoryTeamAsync")]);
        Assert.Single(sites[("Seeded.cs", "Bind")]);

        Assert.False(UnfiledOnlyGateComesFirst(
            "{ var teamId = await ResolveTeamIdByNameAsync(n, ct); fields[\"ownerid\"] = new EntityReference(\"team\", teamId); }"));
        Assert.True(UnfiledOnlyGateComesFirst(
            "{ if (await " + UnfiledGate + "(id, ct)) return; fields[\"ownerid\"] = new EntityReference(\"team\", t); }"));

        // b2-r1: an owner write of another shape BEFORE the gate is found too.
        Assert.False(UnfiledOnlyGateComesFirst(
            "{ row.SetAttributeValue(\"ownerid\", new EntityReference(\"team\", t)); if (await " + UnfiledGate
            + "(id, ct)) return; fields[\"ownerid\"] = new EntityReference(\"team\", t); }"));
    }

    /// <summary>(file, member) → the 1-based lines of each owner write in it.</summary>
    private static Dictionary<(string File, string Member), List<int>> ScanOwnerWrites(IReadOnlyDictionary<string, string> files)
        => ScanWrites(files, OwnerKey);

    /// <summary>(file, member) → the 1-based lines of each write of <paramref name="key"/> in it (task 182: the owner-write
    /// scan, for any written key).</summary>
    private static Dictionary<(string File, string Member), List<int>> ScanWrites(IReadOnlyDictionary<string, string> files, WrittenKey key)
    {
        var globalKeys = GlobalKeys(files, key);
        var sites = new Dictionary<(string, string), List<int>>();
        foreach (var (fileName, code) in files)
        {
            var members = MemberDeclaration.Matches(code).ToList();
            foreach (var (index, _) in KeyWritesIn(code, key, globalKeys))
            {
                var site = (fileName, MemberNameAt(code, members, index));
                if (!sites.TryGetValue(site, out var list))
                    sites[site] = list = new List<int>();
                list.Add(SourceScan.LineOf(code, index));
            }
        }

        return sites;
    }

    /// <summary>Every const, anywhere in the server, whose value is an owner key.</summary>
    private static HashSet<string> GlobalOwnerKeys(IReadOnlyDictionary<string, string> files) => GlobalKeys(files, OwnerKey);

    /// <summary>Every const, anywhere in the server, whose value is <paramref name="key"/>.</summary>
    private static HashSet<string> GlobalKeys(IReadOnlyDictionary<string, string> files, WrittenKey key) =>
        files.Values
            .SelectMany(code => key.Const.Matches(code).Select(m => m.Groups["name"].Value))
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The owner writes in <paramref name="code"/>: the index of each and the index its VALUE starts at. Four shapes
    /// (task 146 b2 and b2-r1, verifier AC10 and b2 item 6 — the last three were proven blind by seeding):
    /// <list type="bullet">
    /// <item><c>x["ownerid"] = v</c> / <c>x["ownerid@odata.bind"] = v</c> (or through a const holding either key);</item>
    /// <item><c>x.Add("ownerid", v)</c> / <c>x.Attributes.Add(…)</c> / <c>TryAdd</c>;</item>
    /// <item><c>x.SetAttributeValue("ownerid", v)</c> (b2-r1);</item>
    /// <item>a collection-initializer element <c>{ "ownerid", v }</c> — only when the element CLOSES after its value, so a
    /// list of column names (<c>{ "ownerid", "owninguser", … }</c>) is not an owner write.</item>
    /// </list>
    /// </summary>
    private static IEnumerable<(int Index, int ValueStart)> OwnerWritesIn(string code, IReadOnlySet<string> globalKeys)
        => KeyWritesIn(code, OwnerKey, globalKeys);

    /// <summary>The writes of <paramref name="key"/> in <paramref name="code"/>, in the four shapes of
    /// <see cref="OwnerWritesIn"/> (task 182: the same scan for any written key).</summary>
    private static IEnumerable<(int Index, int ValueStart)> KeyWritesIn(string code, WrittenKey key, IReadOnlySet<string> globalKeys)
    {
        var keys = string.Join("|", key.Const.Matches(code).Select(m => Regex.Escape(m.Groups["name"].Value))
            .Concat(globalKeys.Select(Regex.Escape))
            .Distinct()
            .Prepend(key.Literal));

        foreach (Match m in new Regex(@"\[\s*(?:" + keys + @")\s*\]\s*=(?![=>])").Matches(code))
            yield return (m.Index, m.Index + m.Length);

        foreach (Match m in new Regex(@"\.(?:Add|TryAdd|SetAttributeValue)\s*\(\s*(?:" + keys + @")\s*,").Matches(code))
            yield return (m.Index, m.Index + m.Length);

        foreach (Match m in new Regex(@"\{\s*(?:" + keys + @")\s*,").Matches(code))
        {
            // A dictionary element is an INNER brace — preceded by its initializer's '{' or a ',' — that closes after its
            // value. A set initializer's own brace (`new() { "ownerid", "owninguser" }`) follows ')' or a type name.
            var before = code[..m.Index].TrimEnd();
            var (_, terminator) = ValueEnd(code, m.Index + m.Length);
            if (terminator == '}' && before.Length > 0 && before[^1] is '{' or ',')
                yield return (m.Index, m.Index + m.Length);
        }
    }

    /// <summary>The index of the bracket that closes the one opened at <paramref name="open"/> (commas ignored).</summary>
    private static int MatchingClose(string code, int open)
    {
        var depth = 0;
        for (var i = open; i < code.Length; i++)
        {
            if (code[i] is '(' or '[' or '{')
                depth++;
            else if (code[i] is ')' or ']' or '}' && --depth == 0)
                return i;
        }

        return code.Length;
    }

    /// <summary>
    /// Where a value that starts at <paramref name="start"/> ends: the first <c>;</c> or <c>,</c> at nesting depth 0, or
    /// the bracket that closes its enclosing construct — and which of those it was.
    /// </summary>
    private static (int End, char Terminator) ValueEnd(string code, int start)
    {
        var depth = 0;
        for (var i = start; i < code.Length; i++)
        {
            var c = code[i];
            if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}')
            {
                if (depth == 0)
                    return (i, c);
                depth--;
            }
            else if ((c is ';' or ',') && depth == 0)
            {
                return (i, c);
            }
        }

        return (code.Length, '\0');
    }

    /// <summary>The name of the member declared last before <paramref name="index"/> — "(file)" when none.</summary>
    private static string MemberNameAt(string code, IReadOnlyList<Match> members, int index)
    {
        var declaration = members.LastOrDefault(d => d.Index <= index);
        return declaration is null
            ? "(file)"
            : Regex.Match(code[declaration.Index..], @"\b(?<name>\w+)\s*(?:<[^>()]*>)?\s*\(").Groups["name"].Value;
    }

    // =============================================================================================
    // PER-MEMBER VALUE CHECK (task 146 b2, verifier GAP "census check is per file, not per member")
    // ---------------------------------------------------------------------------------------------
    // EveryOwnerWriteKeepsItsKind only asks whether the FILE calls the resolver, so a Routed member could write any team
    // while a sibling member made the call — proven by seeding a hard-coded team into ThreadResolver's default-thread
    // owner write. This asks it of the VALUE: every owner write in a Routed member must take its value from a resolution
    // made in that member (a resolver call, or a call to a member of the file that reaches one), from a
    // RecordOwnerResolution handed to it, or — for a builder — from a parameter that EVERY same-file call passes a
    // resolution in (the argument itself, in the caller; b2-r1). The b2 builder rule ("every caller reaches the resolver")
    // passed any parameter of a member that called the resolver itself, because its callers reached it through that very
    // member — the verifier proved it in ThreadResolver.FindOrCreateDefaultThreadAsync (verifier b2 item 5).
    // =============================================================================================

    [Fact(DisplayName = "Task 146 b2: every Routed owner write takes its value from a resolution in the member that writes it")]
    public void EveryRoutedOwnerWriteTakesItsValueFromAResolution()
    {
        var files = ServerFiles();
        var globalKeys = GlobalOwnerKeys(files);
        var problems = OwnerWrites
            .Where(e => e.Kind == OwnerWriteKind.Routed)
            .SelectMany(e => CodeOf(files, e.FileName) is { } code
                ? RoutedValueProblems(code, e.FileName, e.Member, globalKeys)
                : new[] { $"{e.FileName}: not found" })
            .ToList();

        Assert.True(
            problems.Count == 0,
            "Routed owner writes whose value is not a resolution made in (or handed to) the member that writes it (task 146 "
            + "b2). A child's owner is IRecordOwnershipResolver's answer — write THAT answer, not a team found another way:\n"
            + string.Join("\n", problems));
    }

    // Task 148 r1: a Restore owner write is a compensation — it may only write back the owner its pass read before its own
    // write. Asserted on the VALUE (it comes from the member's single start-owner parameter, never a literal) and on every
    // same-file CALL (the argument is that pass's snapshot: a `start…` name or a `.Previous` the pass recorded).
    [Fact(DisplayName = "Task 148 r1: a Restore owner write writes back only the start owner its pass recorded")]
    public void EveryRestoreOwnerWriteWritesBackOnlyTheStartOwnerItsPassRecorded()
    {
        var files = ServerFiles();
        var globalKeys = GlobalOwnerKeys(files);
        var problems = new List<string>();

        foreach (var entry in OwnerWrites.Where(e => e.Kind == OwnerWriteKind.Restore))
        {
            if (CodeOf(files, entry.FileName) is not { } code || MethodBody(code, entry.Member) is not { } body)
            {
                problems.Add($"{entry.FileName}.{entry.Member}: not found");
                continue;
            }

            var parameters = ParametersOf(body, entry.Member).Select(p => p.Name).ToList();
            var startParameters = parameters.Where(p => p.StartsWith("start", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
            if (startParameters.Count != 1)
            {
                problems.Add($"{entry.FileName}.{entry.Member}: Restore needs exactly one start-owner parameter (named start…)");
                continue;
            }

            var fromStart = ResolvedNamesIn(body, entry.Member, new HashSet<string>(StringComparer.Ordinal), startParameters);
            foreach (var (_, valueStart) in OwnerWritesIn(body, globalKeys))
            {
                var (end, _) = ValueEnd(body, valueStart);
                var value = body[valueStart..end];
                var identifiers = Regex.Matches(value, @"\b[A-Za-z_]\w*\b").Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
                if (HardCodedId.IsMatch(value) || !identifiers.Overlaps(fromStart))
                    problems.Add($"{entry.FileName}.{entry.Member}: owner value `{value.Trim()}` is not its start-owner parameter");
            }

            var members = MemberDeclaration.Matches(code).ToList();
            var declarationParens = members
                .Where(d => MemberNameAt(code, members, d.Index) == entry.Member)
                .Select(d => code.IndexOf('(', d.Index))
                .ToHashSet();
            var calls = Regex.Matches(code, @"\b" + Regex.Escape(entry.Member) + @"\s*\(")
                .Where(m => !declarationParens.Contains(m.Index + m.Length - 1))
                .ToList();
            if (calls.Count == 0)
                problems.Add($"{entry.FileName}.{entry.Member}: never called");

            foreach (var site in calls)
            {
                var open = site.Index + site.Length - 1;
                var arguments = ArgumentsByParameter(SplitTopLevel(code[(open + 1)..MatchingClose(code, open)]), parameters);
                var snapshot = arguments.TryGetValue(startParameters.Single(), out var argument)
                               && !HardCodedId.IsMatch(argument)
                               && Regex.IsMatch(argument, @"\bstart\w*\b|\.Previous\b");
                if (!snapshot)
                    problems.Add($"{entry.FileName}.{entry.Member}: a call passes `{argument?.Trim()}`, not the pass's start-owner snapshot");
            }
        }

        Assert.True(
            problems.Count == 0,
            "Restore owner writes that could write something other than the owner their pass read first (task 148 r1):\n"
            + string.Join("\n", problems));
    }

    /// <summary>The value problems of one Routed member's owner writes (see the section comment).</summary>
    private static IEnumerable<string> RoutedValueProblems(
        string code, string fileName, string member, IReadOnlySet<string> globalKeys)
    {
        var body = MethodBody(code, member);
        if (body is null)
        {
            yield return $"{fileName}.{member}: member not found";
            yield break;
        }

        // b2-r1 (verifier item 5): the member under check never counts as reaching the resolver for its OWN value — a
        // caller that reaches the resolver only THROUGH this member resolved nothing it could hand in.
        var reaching = MembersReachingTheResolver(code, exclude: member);
        var tainted = ResolvedNamesIn(body, member, reaching, ParametersFedByResolution(code, member));

        var writes = OwnerWritesIn(body, globalKeys).ToList();
        if (writes.Count == 0)
            yield return $"{fileName}.{member}: censused as Routed but writes no owner";

        foreach (var (index, valueStart) in writes)
        {
            var (end, _) = ValueEnd(body, valueStart);
            var value = body[valueStart..end];
            if (HardCodedId.IsMatch(value))
            {
                yield return $"{fileName}.{member}: hard-coded owner `{value.Trim()}`";
                continue;
            }

            var identifiers = Regex.Matches(value, @"\b[A-Za-z_]\w*\b").Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
            if (!identifiers.Overlaps(tainted) && !ResolverOrReachingCall(reaching).IsMatch(value))
                yield return $"{fileName}.{member}: owner value `{value.Trim()}` is not a resolution made in this member";
        }
    }

    /// <summary>A GUID literal or a GUID parsed from text — never a resolver's answer. b2-r2 (verifier b2-r1 item 5 seed 2):
    /// <c>Guid.TryParse</c> / <c>ParseExact</c> too, so a conditional that parses its owner from text is refused even when
    /// its other branch is the resolution.</summary>
    private static readonly Regex HardCodedId = new(
        @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}|\bGuid\.(?:Try)?Parse(?:Exact)?\s*\(|\bnew\s+Guid\s*\(",
        RegexOptions.Compiled);

    private static Regex ResolverOrReachingCall(IReadOnlySet<string> reaching) => new(
        @"\b(?:ResolveOwnerAsync|ResolveOwningTeamAsync|ReparentAsync|AssignToThreadReconcilingOwnerAsync|ResolveDocumentOwnerTeamAsync"
        + string.Concat(reaching.Select(r => "|" + Regex.Escape(r))) + @")\s*(?:<[^>()]*>)?\s*\(");

    /// <summary>
    /// The members of <paramref name="code"/> that reach the resolver: those whose body calls it, and — to a fixpoint —
    /// those whose body calls one of them (<c>ThreadResolver.ResolveRecordThreadOwnerAsync</c>,
    /// <c>ExternalProjectDataEndpoints.ResolveChildOwnerAsync</c>). <paramref name="exclude"/> is never counted as
    /// reaching, so neither is a member that reaches the resolver only through it.
    /// </summary>
    private static HashSet<string> MembersReachingTheResolver(string code, string? exclude = null)
    {
        var names = MemberDeclaration.Matches(code)
            .Select(m => Regex.Match(code[m.Index..], @"\b(?<name>\w+)\s*(?:<[^>()]*>)?\s*\(").Groups["name"].Value)
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var bodies = names.ToDictionary(n => n, n => MethodBody(code, n) ?? string.Empty, StringComparer.Ordinal);

        var reaching = new HashSet<string>(StringComparer.Ordinal);
        bool grew;
        do
        {
            grew = false;
            var call = ResolverOrReachingCall(reaching);
            foreach (var name in names.Where(n => !reaching.Contains(n) && n != exclude))
            {
                // A member's own declaration ("Name(") is not a call of itself.
                var body = bodies[name];
                var firstParen = body.IndexOf('(');
                if (firstParen >= 0 && call.IsMatch(body[(firstParen + 1)..]))
                {
                    reaching.Add(name);
                    grew = true;
                }
            }
        }
        while (grew);

        return reaching;
    }

    /// <summary>
    /// The parameters of <paramref name="member"/> that are fed a resolution at EVERY call of it in this file (and it is
    /// called at least once) — so a builder of the owned row may write them. Decided per ARGUMENT (b2-r1, verifier item 5):
    /// the argument bound to the parameter (by position, or by name) must itself be a resolution in the CALLER — a
    /// resolving call, or a name the caller's own taint holds — and never a GUID literal. The caller's taint is computed
    /// without this member in the reaching set and without a builder clause of its own (a builder fed by a builder fails
    /// closed). The b2 rule only asked whether every caller REACHED the resolver; a caller that reached it only through
    /// the member itself always did, so any parameter passed — proven by the verifier with
    /// <c>anchor!.RecordId</c> and <c>ParseKey(keyId)</c> in <c>ThreadResolver.FindOrCreateDefaultThreadAsync</c>.
    /// Calls from OTHER files are not followed: a builder whose owner rests on its parameters must be private to the
    /// file in practice (none today: the spend signal writer's <c>UpsertSignalAsync</c> was retired in ebilling-r1 task 197; <c>InvoiceReviewService.BuildInvoiceCreateFields</c>
    /// went with ebilling-r1 050a).
    /// </summary>
    private static IReadOnlySet<string> ParametersFedByResolution(string code, string member)
    {
        var none = new HashSet<string>(StringComparer.Ordinal);
        var body = MethodBody(code, member);
        if (body is null)
            return none;

        var parameters = ParametersOf(body, member).Select(p => p.Name).ToList();
        if (parameters.Count == 0)
            return none;

        var members = MemberDeclaration.Matches(code).ToList();

        // The '(' that opens each declaration of the member — a match ending there is the declaration, not a call.
        var declarationParens = members
            .Where(d => MemberNameAt(code, members, d.Index) == member)
            .Select(d => code.IndexOf('(', d.Index))
            .ToHashSet();
        var calls = Regex.Matches(code, @"\b" + Regex.Escape(member) + @"\s*(?:<[^>()]*>)?\s*\(")
            .Where(m => !declarationParens.Contains(m.Index + m.Length - 1))
            .ToList();
        if (calls.Count == 0)
            return none;

        var reaching = MembersReachingTheResolver(code, exclude: member);
        var call = ResolverOrReachingCall(reaching);
        var callerTaint = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var fed = new HashSet<string>(parameters, StringComparer.Ordinal);

        foreach (var site in calls)
        {
            var caller = MemberNameAt(code, members, site.Index);
            if (!callerTaint.TryGetValue(caller, out var resolved))
            {
                callerTaint[caller] = resolved = MethodBody(code, caller) is { } callerBody
                    ? ResolvedNamesIn(callerBody, caller, reaching, none)
                    : new HashSet<string>(StringComparer.Ordinal);
            }

            var open = site.Index + site.Length - 1;
            var arguments = ArgumentsByParameter(SplitTopLevel(code[(open + 1)..MatchingClose(code, open)]), parameters);
            foreach (var parameter in parameters.Where(fed.Contains).ToList())
            {
                var isResolution = arguments.TryGetValue(parameter, out var argument)
                                   && !HardCodedId.IsMatch(argument)
                                   && (call.IsMatch(argument)
                                       || Regex.Matches(argument, @"\b[A-Za-z_]\w*\b").Any(m => resolved.Contains(m.Value)));
                if (!isResolution)
                    fed.Remove(parameter);
            }
        }

        return fed;
    }

    /// <summary>The arguments of one call keyed by the parameter each binds to: <c>name: value</c> by name, the rest by
    /// position. A parameter left to its default is absent.</summary>
    private static Dictionary<string, string> ArgumentsByParameter(IEnumerable<string> arguments, IReadOnlyList<string> parameters)
    {
        var bound = new Dictionary<string, string>(StringComparer.Ordinal);
        var position = 0;
        foreach (var raw in arguments.Select(a => a.Trim()).Where(a => a.Length > 0))
        {
            var named = Regex.Match(raw, @"^(?<n>[A-Za-z_]\w*)\s*:(?!:)\s*(?<v>[\s\S]*)$");
            if (named.Success && parameters.Contains(named.Groups["n"].Value))
                bound[named.Groups["n"].Value] = named.Groups["v"].Value;
            else if (position < parameters.Count)
                bound[parameters[position]] = raw;
            position++;
        }

        return bound;
    }

    /// <summary>The parameters of <paramref name="member"/>, in order (name and declaration text). The list opens right
    /// after the member's NAME (a tuple return type has a '(' of its own before it).</summary>
    private static IReadOnlyList<(string Name, string Text)> ParametersOf(string body, string member)
    {
        var name0 = Regex.Match(body, @"\b" + Regex.Escape(member) + @"\s*(?:<[^>()]*>)?\s*\(");
        if (!name0.Success)
            return Array.Empty<(string, string)>();

        var open = name0.Index + name0.Length - 1;
        return SplitTopLevel(body[(open + 1)..MatchingClose(body, open)])
            .Select(p => (Name: Regex.Match(p, @"(?<name>\w+)\s*(?:=[^,]*)?\s*$").Groups["name"].Value, Text: p))
            .Where(p => p.Name.Length > 0)
            .ToList();
    }

    /// <summary>
    /// The names in <paramref name="body"/> that hold a resolution (a crude taint): parameters typed
    /// <c>RecordOwnerResolution</c>; the parameters in <paramref name="fedParameters"/> (fed a resolution at every call,
    /// <see cref="ParametersFedByResolution"/>); any variable assigned from a resolver call, a call to a reaching member,
    /// or an expression over a resolved name; any pattern variable bound from a resolved name or a resolving call
    /// (<c>recordOwner is { } ownerTeamId</c>, <c>await ResolveSnapshotOwnerAsync(…) is not { } owningTeamId</c>) — to a
    /// fixpoint.
    /// </summary>
    private static HashSet<string> ResolvedNamesIn(
        string body, string member, IReadOnlySet<string> reaching, IReadOnlySet<string> fedParameters)
    {
        var resolved = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (name, text) in ParametersOf(body, member))
        {
            if (fedParameters.Contains(name) || text.Contains("RecordOwnerResolution", StringComparison.Ordinal))
                resolved.Add(name);
        }

        var call = ResolverOrReachingCall(reaching);
        var assignments = Regex.Matches(body, @"(?<lhs>(?:\bvar\s+)?(?:\([^()=]*\)|[A-Za-z_][\w\.]*))\s*=(?![=>])(?<rhs>[^;]*)");
        bool grew;
        do
        {
            grew = false;
            foreach (Match a in assignments)
            {
                var rhs = a.Groups["rhs"].Value;
                var taintedRhs = call.IsMatch(rhs)
                                 || Regex.Matches(rhs, @"\b[A-Za-z_]\w*\b").Any(m => resolved.Contains(m.Value));
                if (!taintedRhs)
                    continue;

                foreach (Match n in Regex.Matches(a.Groups["lhs"].Value.Replace("var", " ", StringComparison.Ordinal), @"\b[A-Za-z_]\w*\b"))
                {
                    var name = n.Value.Split('.').Last();
                    if (resolved.Add(name))
                        grew = true;
                }
            }

            // Pattern bindings: the expression the pattern tests — back to the nearest condition or statement boundary —
            // must be a resolving call or name a resolved value.
            foreach (Match b in Regex.Matches(body, @"\bis\s+(?:not\s+)?\{[^}]*\}\s+(?<v>\w+)"))
            {
                var lead = body[Math.Max(0, b.Index - 300)..b.Index];
                var cut = new[] { "if (", "if(", "&&", "||", ";", "{", "}", "return " }
                    .Select(t => lead.LastIndexOf(t, StringComparison.Ordinal))
                    .Max();
                var tested = cut >= 0 ? lead[cut..] : lead;
                var fromResolution = call.IsMatch(tested)
                                     || Regex.Matches(tested, @"\b[A-Za-z_]\w*\b").Any(m => resolved.Contains(m.Value));
                if (fromResolution && resolved.Add(b.Groups["v"].Value))
                    grew = true;
            }
        }
        while (grew);

        return resolved;
    }

    /// <summary>Splits a parameter or argument list on its top-level commas.</summary>
    private static IEnumerable<string> SplitTopLevel(string list)
    {
        var depth = 0;
        var start = 0;
        for (var i = 0; i < list.Length; i++)
        {
            var c = list[i];
            if (c is '(' or '[' or '{' or '<')
                depth++;
            else if (c is ')' or ']' or '}' or '>')
                depth--;
            else if (c == ',' && depth == 0)
            {
                yield return list[start..i];
                start = i + 1;
            }
        }

        if (start < list.Length)
            yield return list[start..];
    }

    [Fact(DisplayName = "Task 146 b2: negative control — the per-member value check flags a hard-coded or sibling-resolved owner")]
    public void RoutedValueCheck_NegativeControl()
    {
        var code = SourceScan.CodeText(new[]
        {
            "internal sealed class Seeded",
            "{",
            "    private static readonly Guid OtherTeam = Guid.NewGuid();",
            "    private async Task<Guid?> ResolveRowOwnerAsync(Guid id, CancellationToken ct)",
            "    {",
            "        var owner = await _ownership.ResolveOwnerAsync(Context(id), ct);",
            "        return owner.OwningTeamId;",
            "    }",
            "    private async Task ResolvedHereAsync(Entity row, CancellationToken ct)",
            "    {",
            "        var recordOwner = await ResolveRowOwnerAsync(row.Id, ct);",
            "        if (recordOwner is { } teamId)",
            "            row[\"ownerid\"] = new EntityReference(\"team\", teamId);",
            "    }",
            "    private async Task SiblingResolvesAsync(Entity row, CancellationToken ct)",
            "    {",
            "        var unused = await ResolveRowOwnerAsync(row.Id, ct);",
            "        row[\"ownerid\"] = new EntityReference(\"team\", OtherTeam);",
            "    }",
            "    private void HardCoded(Entity row, RecordOwnerResolution owner)",
            "    {",
            "        row.Attributes.Add(\"ownerid\", new EntityReference(\"team\", Guid.Parse(\"0f0f0f0f-0000-4000-8000-000000000001\")));",
            "    }",
            "    private void FromResolution(Entity row, RecordOwnerResolution owner)",
            "    {",
            "        row[\"ownerid\"] = new EntityReference(\"team\", owner.OwningTeamId!.Value);",
            "    }",
            "    private static Dictionary<string, object> BuildFields(Guid teamId) => new() { { \"ownerid\", new EntityReference(\"team\", teamId) } };",
            "    private static Dictionary<string, object> BuildUnfedFields(Guid teamId) => new() { { \"ownerid\", new EntityReference(\"team\", teamId) } };",
            "    private async Task FeedsAsync(Guid id, CancellationToken ct)",
            "    {",
            "        var team = await _ownership.ResolveOwningTeamAsync(Context(id), ct);",
            "        var fields = BuildFields(team!.Value);",
            "    }",
            "    private void FeedsBadly() { var fields = BuildUnfedFields(OtherTeam); }",
            "}",
        });
        var keys = new HashSet<string>();

        Assert.Empty(RoutedValueProblems(code, "Seeded.cs", "ResolvedHereAsync", keys));
        Assert.Single(RoutedValueProblems(code, "Seeded.cs", "SiblingResolvesAsync", keys)); // the verifier's seed shape
        Assert.Single(RoutedValueProblems(code, "Seeded.cs", "HardCoded", keys));
        Assert.Empty(RoutedValueProblems(code, "Seeded.cs", "FromResolution", keys));
        Assert.Empty(RoutedValueProblems(code, "Seeded.cs", "BuildFields", keys));
        Assert.Single(RoutedValueProblems(code, "Seeded.cs", "BuildUnfedFields", keys)); // fed by a non-resolving caller
    }

    [Fact(DisplayName = "Task 146 b2-r1: negative control — a parameter-sourced owner fails, even in a member that resolves itself")]
    public void RoutedValueCheck_NegativeControl_ParameterSourcedOwner()
    {
        // The verifier's b2 item 5, seeded: a member that calls the resolver ITSELF writes the owner from a parameter. Its
        // only caller reaches the resolver through that very member, so the b2 rule ("every caller reaches the resolver")
        // tainted every parameter and passed both writes.
        var code = SourceScan.CodeText(new[]
        {
            "internal sealed class Seeded",
            "{",
            "    private static readonly Guid OtherTeam = Guid.NewGuid();",
            "    private async Task<Guid?> ResolveRowOwnerAsync(Anchor? anchor, CancellationToken ct)",
            "    {",
            "        var owner = await _ownership.ResolveOwnerAsync(Context(anchor), ct);",
            "        return owner.OwningTeamId;",
            "    }",
            "    private async Task<Guid> FindOrCreateFromAnchorAsync(string keyId, Anchor? anchor, CancellationToken ct)",
            "    {",
            "        var recordOwner = await ResolveRowOwnerAsync(anchor, ct);",
            "        var thread = new Entity(\"sprk_communicationthread\");",
            "        if (recordOwner is { } ownerTeamId)",
            "            thread[\"ownerid\"] = new EntityReference(\"team\", anchor!.RecordId);",
            "        return await _svc.CreateAsync(thread, ct);",
            "    }",
            "    private async Task<Guid> FindOrCreateFromKeyAsync(string keyId, Anchor? anchor, CancellationToken ct)",
            "    {",
            "        var recordOwner = await ResolveRowOwnerAsync(anchor, ct);",
            "        var thread = new Entity(\"sprk_communicationthread\");",
            "        if (recordOwner is { } ownerTeamId)",
            "            thread[\"ownerid\"] = new EntityReference(\"team\", ParseKey(keyId));",
            "        return await _svc.CreateAsync(thread, ct);",
            "    }",
            "    private async Task<Guid> FindOrCreateOwnedAsync(string keyId, Anchor? anchor, CancellationToken ct)",
            "    {",
            "        var recordOwner = await ResolveRowOwnerAsync(anchor, ct);",
            "        var thread = new Entity(\"sprk_communicationthread\");",
            "        if (recordOwner is { } ownerTeamId)",
            "            thread[\"ownerid\"] = new EntityReference(\"team\", ownerTeamId);",
            "        return await _svc.CreateAsync(thread, ct);",
            "    }",
            "    private async Task LadderAsync(Request request, CancellationToken ct)",
            "    {",
            "        var anchor = await ReadAnchorAsync(request.Id, ct);",
            "        var a = await FindOrCreateFromAnchorAsync(anchor.RecordId, anchor, ct);",
            "        var k = await FindOrCreateFromKeyAsync(anchor.RecordId, anchor, ct);",
            "        var o = await FindOrCreateOwnedAsync(anchor.RecordId, anchor, ct);",
            "    }",
            // A caller that DOES resolve — and hands the builder something else.
            "    private static Dictionary<string, object> BuildHandedFields(string name, Guid teamId) => new() { { \"ownerid\", new EntityReference(\"team\", teamId) } };",
            "    private async Task ResolvesButHandsAnotherTeamAsync(Guid id, CancellationToken ct)",
            "    {",
            "        var team = await _ownership.ResolveOwningTeamAsync(Context(id), ct);",
            "        var fields = BuildHandedFields(\"x\", OtherTeam);",
            "    }",
            // The same builder shape, fed its resolution by NAME at every call — accepted.
            "    private static Dictionary<string, object> BuildNamedFields(string name, Guid teamId) => new() { { \"ownerid\", new EntityReference(\"team\", teamId) } };",
            "    private async Task FeedsByNameAsync(Guid id, CancellationToken ct)",
            "    {",
            "        var team = await _ownership.ResolveOwningTeamAsync(Context(id), ct);",
            "        var fields = BuildNamedFields(teamId: team!.Value, name: \"x\");",
            "    }",
            "}",
        });
        var keys = new HashSet<string>();

        Assert.Single(RoutedValueProblems(code, "Seeded.cs", "FindOrCreateFromAnchorAsync", keys)); // anchor!.RecordId
        Assert.Single(RoutedValueProblems(code, "Seeded.cs", "FindOrCreateFromKeyAsync", keys));    // ParseKey(keyId)
        Assert.Empty(RoutedValueProblems(code, "Seeded.cs", "FindOrCreateOwnedAsync", keys));       // its own resolution
        Assert.Single(RoutedValueProblems(code, "Seeded.cs", "BuildHandedFields", keys));           // a resolving caller, another value
        Assert.Empty(RoutedValueProblems(code, "Seeded.cs", "BuildNamedFields", keys));             // fed by name
    }

    [Fact(DisplayName = "Task 146 b2-r2: negative control — a prefixed owner key is checked; an owner parsed from text in a branch fails")]
    public void RoutedValueCheck_NegativeControl_PrefixedKeyAndParsedBranch()
    {
        // The verifier's b2-r1 item 5 seeds 1 and 2: `x[$"ownerid"] =` / `x[@"ownerid"] =` were not owner writes to the
        // census, and `c && Guid.TryParse(key, out var k) ? k : team` passed because it MENTIONS the resolved name.
        var code = SourceScan.CodeText(new[]
        {
            "internal sealed class Seeded",
            "{",
            "    private async Task<Guid> PrefixedKeyAsync(Guid id, CancellationToken ct)",
            "    {",
            "        var ownerTeamId = await _ownership.ResolveOwningTeamAsync(Context(id), ct);",
            "        var thread = new Entity(\"sprk_communicationthread\");",
            "        thread[@\"ownerid\"] = new EntityReference(\"team\", ownerTeamId!.Value);",
            "        return await _svc.CreateAsync(thread, ct);",
            "    }",
            "    private async Task<Guid> InterpolatedKeyOtherTeamAsync(Guid id, CancellationToken ct)",
            "    {",
            "        var ownerTeamId = await _ownership.ResolveOwningTeamAsync(Context(id), ct);",
            "        var thread = new Entity(\"sprk_communicationthread\");",
            "        thread[$\"ownerid\"] = new EntityReference(\"team\", Guid.NewGuid());",
            "        return await _svc.CreateAsync(thread, ct);",
            "    }",
            "    private async Task<Guid> ParsedBranchAsync(string keyId, Guid id, CancellationToken ct)",
            "    {",
            "        var ownerTeamId = await _ownership.ResolveOwningTeamAsync(Context(id), ct) ?? Guid.Empty;",
            "        var thread = new Entity(\"sprk_communicationthread\");",
            "        thread[\"ownerid\"] = new EntityReference(\"team\", ownerTeamId != Guid.Empty && Guid.TryParse(keyId, out var k) ? k : ownerTeamId);",
            "        return await _svc.CreateAsync(thread, ct);",
            "    }",
            "}",
        });
        var keys = new HashSet<string>();

        // Seen AND accepted: an unseen write would report "censused as Routed but writes no owner".
        Assert.Empty(RoutedValueProblems(code, "Seeded.cs", "PrefixedKeyAsync", keys));
        Assert.Contains("is not a resolution", Assert.Single(RoutedValueProblems(code, "Seeded.cs", "InterpolatedKeyOtherTeamAsync", keys)));
        Assert.Contains("hard-coded owner", Assert.Single(RoutedValueProblems(code, "Seeded.cs", "ParsedBranchAsync", keys)));
    }

    /// <summary>
    /// Task 146 b2: a <c>RecordOwnerResolution</c> carrying a team can be made only by the resolver. A writer that built
    /// one itself (<c>RecordOwnerResolution.Owned(team)</c>) would pass every Routed check while choosing its own team.
    /// </summary>
    [Fact(DisplayName = "Task 146 b2: no server code outside the resolver makes an Owned resolution")]
    public void NoServerCodeForgesAnOwnedResolution()
    {
        var forged = ServerFiles()
            .Where(f => f.Key != "RecordOwnershipResolver.cs")
            .SelectMany(f => ForgedResolution.Matches(f.Value).Select(m => $"{f.Key}:{SourceScan.LineOf(f.Value, m.Index)}"))
            .ToList();

        Assert.True(forged.Count == 0,
            "An owned RecordOwnerResolution may be made only by RecordOwnershipResolver (task 146 b2): " + string.Join(", ", forged));
        Assert.True(ForgedResolution.IsMatch("var r = RecordOwnerResolution.Owned(team);"), "negative control");
        Assert.True(ForgedResolution.IsMatch("var r = resolution with { OwningTeamId = other };"), "negative control");
        Assert.False(ForgedResolution.IsMatch("return RecordOwnerResolution.Refused(code, reason);"), "positive control");
    }

    private static readonly Regex ForgedResolution = new(
        @"\bRecordOwnerResolution\s*\.\s*Owned\s*\(|\bnew\s+(?:[\w\.]+\.)?RecordOwnerResolution\s*\(|\bwith\s*\{[^}]*\bOwningTeamId\s*=",
        RegexOptions.Compiled);

    /// <summary>An external payload builder that refuses an empty team (<c>RequireOwner(owningTeamId, …)</c>) AND writes
    /// <c>[OwnerBindKey] = $"/teams({owningTeamId})"</c> — the very team it was handed, onto the payload it returns.</summary>
    /// <remarks>spaarke-data-onboarding-r1 task 014: or the SDK shape of the same rule, pinned WHOLE (uac-r2 review round 1 item 5;
    /// it used to check only that the text was present): the method body is exactly the refusal
    /// <c>if (RequireOwner(row.Owner, out var o) is { } c) { refusal = c; return null; }</c>, then <c>var t = new Entity(…);</c>,
    /// then straight-line statements (no branch, loop, <c>?</c>, block or preprocessor line; no reassignment or member write of
    /// <c>o</c>, no reassignment of <c>t</c>), then <c>t[OwnerColumn] = o;</c> — the target's LAST owner assignment — then only
    /// statements that touch neither <c>t</c>, <c>o</c>, an indexer nor an owner key, then <c>return t;</c>.</remarks>
    private static Regex RefusesAndBindsTheOwner => new(
        @"(?s)^(?:(?=.*\bRequireOwner\s*\(\s*owningTeamId\b)(?=.*\[\s*OwnerBindKey\s*\]\s*=\s*\$""/teams\(\{owningTeamId\}\)"")"
        + @"|[^{]*\{\s*"
        + @"if\s*\(\s*RequireOwner\s*\(\s*row\s*\.\s*Owner\s*,\s*out\s+var\s+(?<owner>\w+)\s*\)\s*is\s*\{\s*\}\s*(?<code>\w+)\s*\)\s*"
        + @"\{\s*refusal\s*=\s*\k<code>\s*;\s*return\s+null\s*;\s*\}\s*"
        + @"var\s+(?<target>\w+)\s*=\s*new\s+Entity\s*\([^;{}]*\)\s*;"
        + @"(?:(?!" + StraightLineBreaker + @"|\b\k<owner>\s*(?:[-+*/%&|^?]?=(?!=)|\+\+|--|\.\s*\w+\s*=(?!=))|\b(?:ref|out)\s+\k<owner>\b"
        + @"|\b\k<target>\s*=(?!=))[^{}#])*?"
        + @"\b\k<target>\s*\[\s*OwnerColumn\s*\]\s*=\s*\k<owner>\s*;"
        + @"(?:(?!" + StraightLineBreaker + @"|\b\k<target>\b|\b\k<owner>\b|\[|OwnerColumn|ownerid|Attributes)[^{}#])*?"
        + @"\breturn\s+\k<target>\s*;\s*\}\s*$)");

    /// <summary>A token that ends straight-line code: a branch, a loop, a jump, a handler, or a conditional operator.</summary>
    private const string StraightLineBreaker =
        @"\b(?:if|else|switch|case|when|while|for|foreach|do|goto|return|yield|throw|try|catch|finally|lock|using)\b|\?";

    /// <summary>spaarke-data-onboarding-r1 task 014: the bulk writer's owner check, pinned WHOLE (uac-r2 review round 1 item 5):
    /// it reads the owner captured at classification (a <c>CapturedOwner?</c> value), accepts only a team AND a
    /// non-empty id, answers a NEW <c>EntityReference</c> built from that value, and otherwise answers the stable refusal code.</summary>
    private static Regex RefusesAnUnboundOwner => new(
        @"(?s)^[^{(]*\(\s*CapturedOwner\s*\?\s*(?<in>\w+)\s*,\s*out\s+EntityReference\s+owner\s*\)\s*\{\s*"
        + @"if\s*\(\s*\k<in>\s+is\s*\{\s*Table\s*:\s*""team""\s*\}\s*(?<b>\w+)\s*&&\s*\k<b>\s*\.\s*Id\s*!=\s*Guid\s*\.\s*Empty\s*\)\s*"
        + @"\{\s*owner\s*=\s*new\s+EntityReference\s*\(\s*\k<b>\s*\.\s*Table\s*,\s*\k<b>\s*\.\s*Id\s*\)\s*;\s*return\s+null\s*;\s*\}\s*"
        + @"owner\s*=\s*null!\s*;\s*return\s+BulkWriteCodes\s*\.\s*OwnerUnbound\s*;\s*\}\s*$");

    [Fact(DisplayName = "Task 014: the owner-seam guards fire on the bulk writer's SDK shape and on nothing weaker")]
    public void OwnerSeamGuards_MatchTheSdkShapeOnly()
    {
        const string seam = "private static Entity? BuildCreateTarget(RunContext run, PreparedRow row, out string? refusal)\n    {\n"
            + "        if (RequireOwner(row.Owner, out var owner) is { } code)\n        {\n            refusal = code;\n            return null;\n        }\n\n"
            + "        var target = new Entity(run.Request.Table);\n        CopyPayload(run, row, target);\n        target[OwnerColumn] = owner;\n"
            + "        refusal = null;\n        return target;\n    }";
        const string bind = "        target[OwnerColumn] = owner;\n";
        Assert.Matches(RefusesAndBindsTheOwner, seam);                                                       // must not fire
        Assert.Matches(RefusesAndBindsTheOwner, seam.Replace("\n", " "));                                     // must not fire: one line

        // Must fire: the bind dropped, another value bound, the refusal ignored, or no check at all.
        Assert.DoesNotMatch(RefusesAndBindsTheOwner, seam.Replace(bind, ""));
        Assert.DoesNotMatch(RefusesAndBindsTheOwner, seam.Replace("target[OwnerColumn] = owner;", "target[OwnerColumn] = fallback;"));
        Assert.DoesNotMatch(RefusesAndBindsTheOwner, seam.Replace("refusal = code;\n            return null;", "refusal = code;"));
        Assert.DoesNotMatch(RefusesAndBindsTheOwner, seam.Replace("if (RequireOwner(row.Owner, out var owner) is { } code)\n        {\n            refusal = code;\n            return null;\n        }",
            "var owner = row.Attributes[OwnerColumn];"));

        // uac-r2 review round 1 item 5. Must fire: the owner replaced between the check and the bind; the bind on another
        // entity; the bind in a dead branch (braced, unbraced, preprocessor); the bind not the target's last owner assignment;
        // the owner mutated after the bind; the check reading the caller's attributes instead of the captured owner.
        Assert.DoesNotMatch(RefusesAndBindsTheOwner, seam.Replace(bind, "        owner = run.FallbackOwner;\n" + bind));
        Assert.DoesNotMatch(RefusesAndBindsTheOwner, seam.Replace(bind, "        owner.Id = run.FallbackOwnerId;\n" + bind));
        Assert.DoesNotMatch(RefusesAndBindsTheOwner, seam.Replace(bind, "        var scratch = new Entity(run.Request.Table);\n        scratch[OwnerColumn] = owner;\n"));
        Assert.DoesNotMatch(RefusesAndBindsTheOwner, seam.Replace(bind, bind + "        scratch[OwnerColumn] = owner;\n"));
        Assert.DoesNotMatch(RefusesAndBindsTheOwner, seam.Replace(bind, "        if (false)\n        {\n    " + bind + "        }\n"));
        Assert.DoesNotMatch(RefusesAndBindsTheOwner, seam.Replace(bind, "        if (run.Never) target[OwnerColumn] = owner;\n"));
        Assert.DoesNotMatch(RefusesAndBindsTheOwner, seam.Replace(bind, "#if NEVER\n" + bind + "#endif\n"));
        Assert.DoesNotMatch(RefusesAndBindsTheOwner, seam.Replace(bind, "        target[OwnerColumn] = run.Never ? owner : fallback;\n"));
        Assert.DoesNotMatch(RefusesAndBindsTheOwner, seam.Replace(bind, bind + "        target[OwnerColumn] = fallback;\n"));
        Assert.DoesNotMatch(RefusesAndBindsTheOwner, seam.Replace(bind, bind + "        target.Attributes[\"ownerid\"] = fallback;\n"));
        Assert.DoesNotMatch(RefusesAndBindsTheOwner, seam.Replace(bind, bind + "        Rebind(target);\n"));
        Assert.DoesNotMatch(RefusesAndBindsTheOwner, seam.Replace(bind, bind + "        target = other;\n"));
        Assert.DoesNotMatch(RefusesAndBindsTheOwner, seam.Replace("return target;", "return other;"));
        Assert.DoesNotMatch(RefusesAndBindsTheOwner, seam.Replace("RequireOwner(row.Owner,", "RequireOwner(row.Attributes,"));

        const string check = "private static string? RequireOwner(CapturedOwner? captured, out EntityReference owner)\n    {\n"
            + "        if (captured is { Table: \"team\" } bound && bound.Id != Guid.Empty)\n        {\n"
            + "            owner = new EntityReference(bound.Table, bound.Id);\n            return null;\n        }\n\n"
            + "        owner = null!;\n        return BulkWriteCodes.OwnerUnbound;\n    }";
        Assert.Matches(RefusesAnUnboundOwner, check);                                                         // must not fire
        Assert.DoesNotMatch(RefusesAnUnboundOwner, check.Replace(" && bound.Id != Guid.Empty", ""));            // must fire
        Assert.DoesNotMatch(RefusesAnUnboundOwner, check.Replace("{ Table: \"team\" } ", "{ } "));
        Assert.DoesNotMatch(RefusesAnUnboundOwner, check.Replace("return BulkWriteCodes.OwnerUnbound;", "return null;"));

        // uac-r2 review round 1 item 5. Must fire: `||` for `&&`; another principal beside the team, a system user included, or in its place; the shared object handed
        // back instead of a new reference; a second exit; the check reading something other than the captured value.
        Assert.DoesNotMatch(RefusesAnUnboundOwner, check.Replace("&& bound.Id", "|| bound.Id"));
        Assert.DoesNotMatch(RefusesAnUnboundOwner, check.Replace("\"team\"", "\"team\" or \"systemuser\""));
        Assert.DoesNotMatch(RefusesAnUnboundOwner, check.Replace("\"team\"", "\"systemuser\""));
        Assert.DoesNotMatch(RefusesAnUnboundOwner, check.Replace("new EntityReference(bound.Table, bound.Id)", "fallback"));
        Assert.DoesNotMatch(RefusesAnUnboundOwner, check.Replace("        owner = null!;", "        if (lenient) { owner = fallback; return null; }\n        owner = null!;"));
        Assert.DoesNotMatch(RefusesAnUnboundOwner, check.Replace("if (captured is", "if (other is"));
    }


    /// <summary>A resolver call — the ONE owner (task 146 constraint: no writer computes a team itself). Field-mapping task
    /// 017 (2d-4): the unified create through the scoped <c>RecordCreationService</c> held as <c>recordCreation</c> /
    /// <c>_recordCreation</c> (itself an UnscannedWriter whose step 7 calls the resolver). 2d-5 deleted the chat tools' old
    /// owned-create path, <c>OwnedChildWrite.CreateAsync</c>, so a call of it no longer counts (the symbol does not exist).</summary>
    private static readonly Regex ResolverCall = new(
        @"\b(ResolveOwnerAsync|ResolveOwningTeamAsync|ReparentAsync|AssignToThreadReconcilingOwnerAsync|ResolveDocumentOwnerTeamAsync|OwnedChildWrite\.RefileAsync|_?recordCreation\.CreateAsync)\s*\(",
        RegexOptions.Compiled);

    [Fact(DisplayName = "Task 017: the unified create counts as routing the owner; another CreateAsync does not")]
    public void TheUnifiedCreateCountsAsAResolverCall()
    {
        Assert.True(ResolverCall.IsMatch("var outcome = await _recordCreation.CreateAsync(request, principal, ct);"), "must fire");
        Assert.True(ResolverCall.IsMatch("await recordCreation.CreateAsync(new RecordCreationRequest(t, p), principal, ct)"), "must fire");
        Assert.False(ResolverCall.IsMatch("await _entities.CreateAsync(entity, ct);"), "must not fire: a raw create");
        Assert.False(ResolverCall.IsMatch("await myrecordCreation.CreateAsync(x);"), "must not fire: another receiver");
    }

    [Fact(DisplayName = "Task 017 (2d-5): the deleted owned create, or any other unknown create, no longer counts as routing the owner")]
    public void TheDeletedOwnedCreate_NoLongerCountsAsAResolverCall()
    {
        // Must fire (the guard reports the writer): a file whose only owner routing is a create that names no resolver is
        // "no IRecordOwnershipResolver call" — the deleted OwnedChildWrite.CreateAsync included.
        var unknownCreate = SourceScan.CodeText(new[]
        {
            "internal sealed class NewOwnedWriter(IFieldMappingDataverseService appOnly)",
            "{",
            "    var outcome = await OwnedChildWrite.CreateAsync(user, ownership, appOnly, table, item, null, oid, ct);",
            "    var other = await SomeCore.CreateAsync(table, item, ct);",
            "    await appOnly.UpdateRecordFieldsAsync(table, Guid.NewGuid(), fields, ct);",
            "}",
        });
        Assert.False(ResolverCall.IsMatch(unknownCreate), "must fire: an unknown create is not a resolver call");

        // Must not fire: the same writer through the service, or through the re-file core, is.
        Assert.Matches(ResolverCall, unknownCreate + "\n    await _recordCreation.CreateAsync(request, principal, ct);");
        Assert.Matches(ResolverCall, "await OwnedChildWrite.RefileAsync(user, ownership, table, id, item, ct);");
    }

    /// <summary>An owner write onto a row about to be created.</summary>
    private static readonly Regex OwnerWrite = new(
        @"""ownerid""|ownerid@odata\.bind|\.ApplyTo\s*\(|ApplyContentOwner\s*\(|ApplyOwner\s*\(|OwningTeamId\s*=|ArtifactOwningTeamProperty|OwnerBindKey",
        RegexOptions.Compiled);

    private static readonly Regex EntityCreate = new(
        @"new\s+(?:Microsoft\.Xrm\.Sdk\.)?(?:DataverseEntity|Entity)\s*\(\s*(?:""(?<lit>[a-z_]+)""|(?<id>[A-Za-z_][\w\.]*))\s*\)",
        RegexOptions.Compiled);

    private static readonly Regex WebApiPost = new(
        @"(?:SendPostAsJsonAsync|PostAsJsonAsync)\s*\(\s*(?:""(?<lit>[a-z_]+)""|(?<id>[A-Za-z_][\w\.]*))",
        RegexOptions.Compiled);

    private static readonly Regex HttpPost = new(
        @"new\s+HttpRequestMessage\s*\(\s*HttpMethod\.Post\s*,\s*""(?<lit>[a-z_]+)""",
        RegexOptions.Compiled);

    private static readonly Regex StringConst = new(
        @"const\s+string\s+(?<name>\w+)\s*=\s*""(?<value>[a-z_]+)""\s*;",
        RegexOptions.Compiled);

    private static readonly Regex TypeDeclaration = new(
        @"\b(?:class|record|struct|interface)\s+(?<type>[A-Za-z_]\w*)",
        RegexOptions.Compiled);

    /// <summary>
    /// type name → its string consts (ebilling-r1 task 086): each const belongs to the nearest type declared before it in its file.
    /// Crude like every <see cref="SourceScan"/> rule (a const after a nested type's end is given to the nested type); a type name
    /// declared in two files keeps the first. Used only to resolve a qualified <c>Type.Name</c>, so a miss falls back as before.
    /// </summary>
    private static Dictionary<string, Dictionary<string, string>> TypeScopedConsts(IEnumerable<string> sources)
    {
        var byType = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var code in sources)
        {
            var types = TypeDeclaration.Matches(code).Select(t => (t.Index, Name: t.Groups["type"].Value)).ToList();
            var seenHere = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match m in StringConst.Matches(code))
            {
                var owner = types.LastOrDefault(t => t.Index < m.Index).Name;
                if (owner is null || (byType.ContainsKey(owner) && !seenHere.Contains(owner)))
                    continue; // no type before it, or the type name was already claimed by another file
                seenHere.Add(owner);
                if (!byType.TryGetValue(owner, out var consts))
                    byType[owner] = consts = new Dictionary<string, string>(StringComparer.Ordinal);
                consts.TryAdd(m.Groups["name"].Value, m.Groups["value"].Value);
            }
        }

        return byType;
    }

    // =============================================================================================

    [Fact(DisplayName = "Task 146: every server create of a child-record table is in the census, with the expected count")]
    public void EveryChildCreateSiteIsCensused()
    {
        var actual = ScanSites(ServerFiles());
        var expected = Census.ToDictionary(e => (e.FileName, e.Table), e => e.Sites);
        var problems = new List<string>();

        foreach (var ((fileName, table), sites) in actual.OrderBy(kv => kv.Key.Item1, StringComparer.Ordinal))
        {
            if (!expected.TryGetValue((fileName, table), out var count))
            {
                problems.Add($"UNLISTED create of {table} in {fileName}:\n" + string.Join("\n", sites.Select(s => $"    {s}")));
            }
            else if (sites.Count != count)
            {
                problems.Add($"COUNT CHANGED for {table} in {fileName}: census says {count}, source has {sites.Count}:\n"
                             + string.Join("\n", sites.Select(s => $"    {s}")));
            }
        }

        foreach (var key in expected.Keys.Where(k => !actual.ContainsKey(k)))
        {
            problems.Add($"CENSUSED BUT ABSENT: {key.Item2} in {key.Item1}. Remove the entry if the create was deleted.");
        }

        Assert.True(
            problems.Count == 0,
            "The child-record create census does not match the source (unified-access-control-r2 task 146).\n\n"
            + "A failure is NOT a prompt to bump a count: a create of a secure record's child appeared, moved or "
            + "vanished. Route its owner through IRecordOwnershipResolver (every parent lookup it writes, "
            + "secure-if-any; refuse in the writer's own error contract), then list it — see the MAINTENANCE "
            + "PROCEDURE above the census.\n\n"
            + string.Join("\n\n", problems));
    }

    [Fact(DisplayName = "Task 146: every Routed entry decides its owner through the resolver and writes it")]
    public void EveryRoutedEntryRoutesThroughTheResolver()
    {
        var files = ServerFiles();
        var problems = new List<string>();
        foreach (var entry in Census.Where(e => e.Disposition == Disposition.Routed))
        {
            var ownerFile = entry.OwnerFile ?? entry.FileName;
            var code = CodeOf(files, ownerFile);
            if (code is null)
            {
                problems.Add($"{entry.Table} in {entry.FileName}: owner file {ownerFile} not found");
                continue;
            }

            if (!ResolverCall.IsMatch(code))
                problems.Add($"{entry.Table} in {entry.FileName}: {ownerFile} makes no IRecordOwnershipResolver call");

            if (!OwnerWrite.IsMatch(CodeOf(files, entry.FileName) ?? string.Empty) && !OwnerWrite.IsMatch(code))
                problems.Add($"{entry.Table} in {entry.FileName}: no owner write (ownerid / ApplyTo / OwningTeamId)");
        }

        Assert.True(problems.Count == 0, "Routed census entries that no longer route their owner:\n" + string.Join("\n", problems));
    }

    /// <summary>
    /// Task 146 r1 (verifier item 6): the file-level check above passes when a file holds ANY resolver call and ANY owner
    /// write — so removing one site's owner write in a multi-site file went unnoticed (IncomingCommunicationProcessor's
    /// attachment document, CommunicationService's shared-mailbox send). This asserts it PER SITE: the row a Routed create
    /// builds must itself receive an owner write in the member that builds it (see <see cref="SiteOwnerProblems"/>).
    /// </summary>
    [Fact(DisplayName = "Task 146 r1: every Routed create SITE writes its own row's owner, in the member that builds it")]
    public void EveryRoutedCreateSiteWritesItsOwnRowsOwner()
    {
        var files = ServerFiles();
        var routed = Census
            .Where(e => e.Disposition == Disposition.Routed && e.OwnerFile is null)
            .Select(e => (e.FileName, e.Table))
            .ToHashSet();

        var problems = ScanSiteIndexes(files)
            .Where(kv => routed.Contains(kv.Key))
            .SelectMany(kv => SiteOwnerProblems(files[kv.Key.File], kv.Key.File, kv.Key.Table, kv.Value))
            .ToList();

        Assert.True(
            problems.Count == 0,
            "Routed create sites whose row receives no owner write in the member that builds it (task 146 r1). Write "
            + "the resolved owner onto THAT row — resolution.ApplyTo(row), row[\"ownerid\"] = …, or the file's "
            + "Apply…Owner(row, …) helper — before it is created:\n" + string.Join("\n", problems));
    }

    /// <summary>
    /// Run-as-user writes that neither create a row nor change what a row is filed under (so not census entries), each
    /// with its reason. With <see cref="Census"/> and <see cref="UnscannedWriters"/> (which must call the resolver) this
    /// classifies every run-as-user POST and PATCH in the BFF.
    /// </summary>
    /// <remarks>r2: the two run-as-user create tools are no longer escalated — they route their owner (owner S1 / G5) and
    /// are <see cref="UnscannedWriters"/>; so is the update tool, whose re-file the r1 census never saw (verifier item 2).</remarks>
    private static readonly IReadOnlyDictionary<string, string> RunAsUserWritesThatFileNothing = new Dictionary<string, string>
    {
        ["ProjectMatterFiling.cs"] = "uac-r2 task 195: the chat update tool's other columns of a project, PATCHed as the caller after "
                                     + "the regarding pair is stripped from the body. They are the general update tool's columns, governed "
                                     + "by the caller's own Dataverse rights (Assign included), as on any update. The pair, a project's only "
                                     + "filing, is not in that PATCH: the application writes it, version-conditioned (an "
                                     + "ExternalDocumentNarrowingGuard writer), so this PATCH files the project under nothing.",
        ["InvoiceFamilyLockedWrite.cs"] = "#2799: PatchAsCallerAsync PATCHes, as the caller, the columns of an invoice-family row other than "
                                          + "its locked lookups (LockedColumnsOf: the core record and invoice lookups, its filing), which the "
                                          + "application writes after the caller's Write/Append/AppendTo checks; the owner is never written. "
                                          + "It only splits the body its caller built: a re-file's is OwnedChildWrite.RefileAsync's (an "
                                          + "UnscannedWriter, ReparentAsync re-derives the owner after it), and the ordinary updates of "
                                          + "ChildRecordEndpoints and RecordUpdateService (task 041) are PATCHes that file nothing.",
        ["IpAdminService.cs"] = "spaarke-ip-module-r1 task 027: the caller's own version-conditional PATCH of a family's or right's reference number, key copy and "
                                + "alias (text), and the application's version-conditional update of a filing type's three firm columns (a name, a flag, a suffix). No lookup is "
                                + "written, so neither files the row under anything or decides an owner.",
        ["IpPartyChange.cs"] = "spaarke-ip-module-r1 task 035 (DEF-6): the caller's own version-conditional PATCH of an inventor link's or ownership "
                               + "row's order, share, period and owner (an organisation or a contact, a party, not an ownership parent) and its "
                               + "inherited flag. The row's right and family are fixed (ParseChange refuses both; FixedAfterCreateColumns), "
                               + "so the PATCH files the row under nothing and decides no owner; the owner lookups name who holds the right.",
        ["IpKeyFieldChange.cs"] = "spaarke-ip-module-r1: the caller's own version-conditional PATCH of a right's or family's other key fields (office, numbers, IP type and "
                                  + "the like: scalars and lookups to reference rows; a family's first filing right is a citation, OwnershipParents.IsCitation). It names neither the family, its stamp nor the parent right: those are the application's "
                                  + "write inside the ONE reparent (IpKeyFieldChange.ParentMove.cs, an UnscannedWriter). So it files nothing and decides no owner.",
        ["DataverseSearchDataHandler.cs"] = "POSTs to the Dataverse search action (searchquery) — a READ; writes no row.",
        ["InquiryDispositionService.cs"] = "Ontology task 071 (D-111): the caller's own PATCHes of scalar columns only (the inquiry's "
                                           + "disposition and state, the reply's association status, the outcome To Do's state): no lookup "
                                           + "is written, so nothing is created or re-filed.",
        ["WorkProductRecordPersister.cs"] = "PATCHes ONE registry-declared text column (the work-product envelope JSON) on "
                                            + "the session's host record — never a lookup, so it files nothing anywhere.",
        ["DecisionActionExecutors.cs"] = "Ontology platform R1 task 044: the caller PATCHes ONE budget amount column (sprk_totalbudget, D-55) and, on a work "
                                         + "assignment, sprk_responseduedate / sprk_respondedon / sprk_responseoutcome after their Write — plain columns, never a "
                                         + "lookup or an owner, so nothing is re-filed. The budget revision is created by the writer, owned through "
                                         + "IRecordOwnershipResolver (ApplyTo); the To Do and event writes go through the child-records cores.",
        ["EventDueAssigneeWrite.cs"] = "Ontology platform R1 task 044 (#29): PATCHes an event's sprk_duedate and/or its assignee CONTACT "
                                       + "(sprk_assignedto, statuscode Reassigned, reassigned-by) as the caller, after their Write. It writes no "
                                       + "regarding/filing lookup and no owner, so the row is filed under the same records and owned by the same "
                                       + "team before and after; re-filing stays on PATCH /events/{id}/filing.",
        ["OntologyAdminRulesService.cs"] = "#2084: the Ontology admin rule routes PATCH a sprk_policy as the caller with scalar columns only: On/Off "
                                           + "(SetEnabledAsync, sprk_enabled) and Retire (RetireAsync, statecode / statuscode / sprk_retiredreason), "
                                           + "both through WriteAsync. Neither writes sprk_matter, a lookup or an owner, so the rule keeps its filing "
                                           + "and its owner; a rule the Secure team holds is unreadable to a non-member, whose PATCH Dataverse refuses.",
        ["OntologyAdminClassificationService.cs"] = "Ontology platform R1 task 103 (D-22, FR-59): creates and PATCHes rows of sprk_triagecategory as the caller, "
                                                    + "writing only its own scalar columns (sprk_name, sprk_classifierguidance, sprk_enabled). The table is "
                                                    + "organisation-owned reference data (no ownerid, no business-unit filing) and no lookup is written, so "
                                                    + "nothing is created under a record or re-filed.",
    };

    [Fact(DisplayName = "Task 146 r2: every run-as-user POST and PATCH in the BFF is classified — routed, or files nothing")]
    public void EveryRunAsUserWriteIsClassified()
    {
        var files = ServerFiles();
        var unclassified = UnclassifiedRunAsUserWrites(files);

        Assert.True(
            unclassified.Count == 0,
            "Run-as-user (IDataverseUserClient) POSTs / PATCHes that the census does not classify (task 146 r2). A run-as-"
            + "user CREATE of a child record leaves it owned by the caller in an ordinary business unit, and a run-as-user "
            + "PATCH of a lookup re-files a child with no owner re-derivation: route the owner through IRecordOwnershipResolver "
            + "and list the file in UnscannedWriters; a write that files nothing goes in RunAsUserWritesThatFileNothing with "
            + "its reason:\n  " + string.Join("\n  ", unclassified));

        var stale = RunAsUserWritesThatFileNothing.Keys
            .Where(name => CodeOf(files, name) is not { } code || !RunAsUserWrite.IsMatch(code))
            .Select(name => $"{name}: no run-as-user write any more — delete the entry")
            .ToList();
        Assert.True(stale.Count == 0, "Stale run-as-user classification entries:\n" + string.Join("\n", stale));
    }

    /// <summary>
    /// A POST or PATCH through the run-as-user client: the handlers' field <c>_dataverse</c>, or — task 147 r1 — the
    /// <c>user</c> parameter the shared re-file core (<c>OwnedChildWrite.RefileAsync</c>) and the browser child-record
    /// routes take it as. The census had seen only the field name, so a re-file core taking the client as a parameter would
    /// have been invisible to it.
    /// </summary>
    /// <remarks>#2084: also the field <c>_user</c> (the Ontology admin services' name for the run-as-user client), which the scan did not
    /// see, so their creates and re-files of <c>sprk_policy</c> / <c>sprk_policyversion</c> went unclassified.</remarks>
    private static readonly Regex RunAsUserWrite = new(@"\b(?:_dataverse|_user|user)\s*\.\s*(?:PostAsync|PatchAsync)\s*\(", RegexOptions.Compiled);

    /// <summary>Files that POST or PATCH through the run-as-user client and are classified nowhere.</summary>
    private static List<string> UnclassifiedRunAsUserWrites(IReadOnlyDictionary<string, string> files)
    {
        var classified = RunAsUserWritesThatFileNothing.Keys
            .Concat(Census.Select(e => e.FileName))
            .Concat(UnscannedWriters.Select(w => w.FileName))
            .ToHashSet(StringComparer.Ordinal);

        return files
            .Where(f => f.Value.Contains("IDataverseUserClient", StringComparison.Ordinal) && RunAsUserWrite.IsMatch(f.Value))
            .Select(f => f.Key)
            .Where(name => !classified.Contains(name))
            .ToList();
    }

    [Fact(DisplayName = "Task 146 r2: negative control — an unlisted run-as-user POST or PATCH fails the classification")]
    public void RunAsUserWriteDetector_NegativeControl()
    {
        var files = new Dictionary<string, string>
        {
            ["NewCreateHandler.cs"] = SourceScan.CodeText(new[]
            {
                "internal sealed class NewCreateHandler(IDataverseUserClient _dataverse)",
                "{",
                "    Task A() => _dataverse.PostAsync($\"/api/data/v9.2/{set}\", body, ct);",
                "}",
            }),
            ["NewRefileHandler.cs"] = SourceScan.CodeText(new[]
            {
                "internal sealed class NewRefileHandler(IDataverseUserClient _dataverse)",
                "{",
                "    Task A() => _dataverse.PatchAsync($\"{set}({id:D})\", body, ct);",
                "}",
            }),
            ["DataverseSearchDataHandler.cs"] = "IDataverseUserClient _dataverse; _dataverse.PostAsync(x);",
            // Task 147 r1: the client held as a PARAMETER named user (the shared re-file core's shape).
            ["NewParameterRefile.cs"] = SourceScan.CodeText(new[]
            {
                "internal static class NewParameterRefile",
                "{",
                "    static Task A(IDataverseUserClient user) => user.PatchAsync($\"{set}({id:D})\", body, ct);",
                "}",
            }),
            // #2084: the client held in a field named _user (the Ontology admin services' shape).
            ["NewUserFieldCreate.cs"] = SourceScan.CodeText(new[]
            {
                "internal sealed class NewUserFieldCreate(IDataverseUserClient _user)",
                "{",
                "    Task A() => _user.PostAsync(ApiRoot + EntitySet, body, ct);",
                "}",
            }),
            // Must not fire: a write through another client whose name merely ends in "user".
            ["NotARunAsUserWrite.cs"] = "IDataverseUserClient unused; _appuser.PostAsync(x); superuser.PatchAsync(y);",
        };

        Assert.Equal(new[] { "NewCreateHandler.cs", "NewRefileHandler.cs", "NewParameterRefile.cs", "NewUserFieldCreate.cs" },
            UnclassifiedRunAsUserWrites(files));
    }

    [Fact(DisplayName = "Task 146: every seam refuses a create with no resolved owner team")]
    public void EverySeamRefusesAnOwnerlessCreate()
    {
        var files = ServerFiles();
        var problems = new List<string>();
        foreach (var seam in Seams)
        {
            var code = CodeOf(files, seam.FileName);
            var body = code is null ? null : MethodBody(code, seam.Method);
            if (body is null)
                problems.Add($"{seam.FileName}.{seam.Method}: method not found");
            else if (!seam.Guard.IsMatch(body))
                problems.Add($"{seam.FileName}.{seam.Method}: no owner refusal (expected /{seam.Guard}/)");
        }

        Assert.True(problems.Count == 0, "Owner seams that no longer refuse an owner-less create:\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "Task 146: every writer the scanner cannot see still calls the resolver")]
    public void EveryUnscannedWriterRoutesThroughTheResolver()
    {
        var files = ServerFiles();
        var problems = UnscannedWriters
            .Where(w => CodeOf(files, w.FileName) is not { } code || !ResolverCall.IsMatch(code))
            .Select(w => $"{w.FileName} ({w.Shape}): no IRecordOwnershipResolver call")
            .ToList();

        Assert.True(problems.Count == 0, "Listed writers that no longer route their owner:\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "Task 146: every census entry is explained; every waiver names its kind")]
    public void EveryEntryIsExplained()
    {
        var problems = Census
            .Where(e => string.IsNullOrWhiteSpace(e.Reason) || e.Reason.Trim().Length < 60
                        || (e.Disposition == Disposition.Waived) != (e.Waiver != WaiverKind.None)
                        || !ChildTables.Contains(e.Table))
            .Select(e => $"{e.Table} in {e.FileName}")
            .ToList();

        Assert.True(
            problems.Count == 0,
            "Every entry needs a substantive reason, a known child table, and — exactly when waived — a Pending or "
            + "Permanent kind: " + string.Join(", ", problems));
    }

    // =============================================================================================
    // field-mapping-server-write-path-r1 task 061 (spec FR-27): every server create of a registry table goes through
    // RecordCreationService, or is a named exception.
    // ---------------------------------------------------------------------------------------------
    // The table list is the registry's own (RecordTableRules.All), never a second list. The scan is the census scanner
    // (ScanSites) run over those tables instead of ChildTables, so it also sees the roots and platform tables the child
    // census does not name (sprk_matter, sprk_project, task, contact, account, sprk_procedureversion).
    // A create of a registry table outside the service's own files is accepted only when it is a NAMED exception:
    //   (a) a Census entry for (file, table): a Seam, Routed or Waived writer with its reason (EveryEntryIsExplained holds the
    //       reason to 60 characters), or
    //   (b) the table is writer-only in the registry (RecordTableRule.GenericCreateRefused: the service refuses it, so its typed
    //       writer is the only creator) and the file is an UnscannedWriters entry, which carries a reason and must call the resolver.
    // The registry has no per-creator exception surface (its NamedRule exceptions are ownership and mapping rules), and adding
    // one is production surface this test-only task does not add; the census is the one list of creators outside the service.
    // ROOT AND PLATFORM TABLES (sprk_matter, sprk_project, task, contact, account) CANNOT BE CENSUS-EXCUSED. The census lists
    // child tables only (ChildTables; EveryEntryIsExplained refuses an entry for any other table), and exception (a) applies to
    // a child table only, so a create of one of them outside the service fails here. They must go through RecordCreationService,
    // or, if the registry makes them writer-only (GenericCreateRefused), through a typed writer named in UnscannedWriters.
    // Known limit of (b): UnscannedWriters names a file, not tables, so it excuses any writer-only table that file creates.
    // The service's own files are the exact RecordCreationServiceFileNames, kept equal to the folder's partial declarations.
    // Anything else is a create the service does not own: route it through RecordCreationService, or name it in the census.
    // Enforced by: the tests below (the `Task 061` group), run by `dotnet test tests/Spaarke.ArchTests`.
    // =============================================================================================

    /// <summary>A registry entry in <c>RecordTableRules.cs</c>: <c>Table = "name"</c>. The client guard
    /// (<c>noClientRegistryCreate.test.ts</c>) reads the table list with the same pattern; <see cref="RegistryTableListParsedFromSource_MatchesTheRegistry"/> pins it.</summary>
    private static readonly Regex RegistryTableEntry = new(
        @"\bTable\s*=\s*""(?<t>[A-Za-z_][A-Za-z0-9_]*)""", RegexOptions.Compiled);

    /// <summary>The tables a registry source declares, lower-case, in order, without repeats.</summary>
    private static List<string> RegistryTablesParsedFrom(string registrySource)
        => RegistryTableEntry.Matches(SourceScan.CodeText(registrySource.Split('\n')))
            .Select(m => m.Groups["t"].Value.ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>The service's own files, by exact name: the class and its partials in <c>Services/RecordCreation</c>. Creating is its job,
    /// so they are not scanned. <see cref="RecordCreationServiceFiles_AreExactlyThePartialDeclarations"/> keeps the list equal to the
    /// folder's partial declarations, so a new partial is a decision here, never a silent exemption.</summary>
    private static readonly string[] RecordCreationServiceFileNames =
    {
        "RecordCreationService.cs", "RecordCreationService.Mapping.cs", "RecordCreationService.Repair.cs",
        "RecordCreationService.RouteAuthorized.cs", "RecordCreationService.SecureFromCreation.cs",
        // spaarke-rules-engine-r1 task 402: the engine route (uac-r2 C2/C3) and the origin refusal (Q-305-1); it creates nothing itself.
        "RecordCreationService.EngineRoute.cs",
        // spaarke-ip-module-r1 task 037b (uac-r2 b2b pass 1, F4 (b)): the wizard member's run-key channel (an argument rule and a column filter); it creates nothing itself.
        "RecordCreationService.IpWizardRunKey.cs",
    };

    private static bool IsRecordCreationServiceFile(string path)
    {
        var normalized = path.Replace('\\', '/');
        return RecordCreationServiceFileNames.Any(name =>
            normalized.EndsWith("/Services/RecordCreation/" + name, StringComparison.Ordinal));
    }

    /// <summary>File name → comment-stripped code for every server source file except the service's own (same keying as <see cref="ServerFiles"/>).</summary>
    private static Dictionary<string, string> ServerFilesOutsideTheService()
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in SourceScan.ServerSourceFiles().Where(p => !IsRecordCreationServiceFile(p)))
        {
            var name = Path.GetFileName(path);
            var code = SourceScan.CodeText(SourceScan.ReadLines(path));
            files[name] = files.TryGetValue(name, out var existing) ? existing + "\n" + code : code;
        }

        return files;
    }

    /// <summary>
    /// The problems of one scan: every create of a registry table in <paramref name="files"/> that is neither a Census exception
    /// <paramref name="censusExceptions"/> nor (for a table in <paramref name="writerOnlyTables"/>) in a file of
    /// <paramref name="unscannedWriterFiles"/>. The caller leaves the service's own files out of <paramref name="files"/>.
    /// </summary>
    private static List<string> RegistryCreateProblems(
        IReadOnlyDictionary<string, string> files,
        IReadOnlyCollection<string> registryTables,
        IReadOnlySet<string> writerOnlyTables,
        IReadOnlySet<(string File, string Table)> censusExceptions,
        IReadOnlySet<string> unscannedWriterFiles,
        IReadOnlySet<(string File, string Table)>? perUserWriters = null,
        IReadOnlySet<string>? perUserTables = null)
    {
        var problems = new List<string>();
        foreach (var ((fileName, table), lines) in ScanSites(files, registryTables)
                     .OrderBy(kv => kv.Key.Table, StringComparer.Ordinal).ThenBy(kv => kv.Key.File, StringComparer.Ordinal))
        {
            // A census entry excuses a CHILD table only (the census is the child-record census: EveryEntryIsExplained refuses an entry for
            // any other table). A root or platform table has no census exception, whatever a caller passes in.
            var namedByCensus = ChildTables.Contains(table) && censusExceptions.Contains((fileName, table));
            // Known limit: an UnscannedWriters entry names a FILE (Shape and Reason are prose, with no table list), so it excuses any
            // writer-only table the scanner sees that file create, not one named table. The scanner only reports tables the file
            // actually creates, and a writer-only table has no other legitimate creator, so the gap is a second writer-only table
            // created in a file that is already a named typed writer. A per-table list would be a second list; not added.
            var namedAsItsWriter = writerOnlyTables.Contains(table) && unscannedWriterFiles.Contains(fileName);
            // See #4168: a writer-only PER-USER table's typed writer, by (file, table) — never a file-wide pass, never a team-owned table.
            var namedAsItsPerUserWriter = writerOnlyTables.Contains(table)
                && perUserTables is not null && perUserTables.Contains(table)
                && perUserWriters is not null && perUserWriters.Contains((fileName, table));
            if (!namedByCensus && !namedAsItsWriter && !namedAsItsPerUserWriter)
                problems.Add($"{fileName} creates {table} (line{(lines.Count > 1 ? "s" : string.Empty)} {string.Join(", ", lines)})");
        }

        return problems;
    }

    private static IReadOnlyList<Sprk.Bff.Api.Services.RecordCreation.RecordTableRule> RegistryRules()
        => Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.All;

    /// <summary>The real exception sets, read from the registry, the census and the unscanned-writer list.</summary>
    private static List<string> RealRegistryCreateProblems(IReadOnlyDictionary<string, string> files)
    {
        var rules = RegistryRules();
        return RegistryCreateProblems(
            files,
            rules.Select(r => r.Table).ToList(),
            rules.Where(r => r.GenericCreateRefused).Select(r => r.Table).ToHashSet(StringComparer.Ordinal),
            Census.Where(e => !string.IsNullOrWhiteSpace(e.Reason)).Select(e => (e.FileName, e.Table)).ToHashSet(),
            UnscannedWriters.Where(w => !string.IsNullOrWhiteSpace(w.Reason)).Select(w => w.FileName).ToHashSet(StringComparer.Ordinal),
            PerUserWriterOnlyCreators.Where(w => !string.IsNullOrWhiteSpace(w.Reason)).Select(w => (w.FileName, w.Table)).ToHashSet(),
            Sprk.Bff.Api.Services.Dataverse.OwnedChildWrite.PerUserTables.ToHashSet(StringComparer.Ordinal));
    }

    [Fact(DisplayName = "#4168: every per-user writer-only creator names a writer-only per-user table and a PerUser owner write in its file")]
    public void EveryPerUserWriterOnlyCreatorIsConsistent()
    {
        Assert.NotEmpty(PerUserWriterOnlyCreators);
        var problems = new List<string>();
        foreach (var w in PerUserWriterOnlyCreators)
        {
            if (string.IsNullOrWhiteSpace(w.Reason) || w.Reason.Trim().Length < 60)
                problems.Add($"{w.FileName}/{w.Table}: no substantive reason");
            if (Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.Find(w.Table) is not { GenericCreateRefused: true })
                problems.Add($"{w.FileName}/{w.Table}: the table is not writer-only in the registry (RecordTableRule.GenericCreateRefused)");
            if (!Sprk.Bff.Api.Services.Dataverse.OwnedChildWrite.PerUserTables.Contains(w.Table))
                problems.Add($"{w.FileName}/{w.Table}: the table is not per-user (OwnedChildWrite.PerUserTables)");
            if (!OwnerWrites.Any(o => o.FileName == w.FileName && o.Kind == OwnerWriteKind.PerUser))
                problems.Add($"{w.FileName}/{w.Table}: no PerUser owner-write entry for the file");
        }

        Assert.True(problems.Count == 0, "A per-user writer-only creator is not what it claims:\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "#4168: control — a per-user writer-only creator excuses its own (file, table) only, and only for a writer-only per-user table")]
    public void RegistryCreateGuard_PerUserWriterExcusesItsOwnPairOnly()
    {
        var registry = new[] { "sprk_notificationoutbox", "sprk_signal", "sprk_workspacelayout" };
        var files = new Dictionary<string, string>
        {
            // must not fire: the listed pair.
            ["OutboxService.cs"] = SourceScan.CodeText(new[]
            {
                "internal sealed class OutboxService",
                "{",
                "    void A() { var o = new Entity(\"sprk_notificationoutbox\"); }",
                // must fire: the same file creating another writer-only table (not per-user).
                "    void B() { var s = new Entity(\"sprk_signal\"); }",
                "}",
            }),
            // must fire: the per-user writer-only table created by a file that is not its listed writer.
            ["Forger.cs"] = SourceScan.CodeText(new[] { "internal sealed class Forger", "{", "    void A() { var o = new Entity(\"sprk_notificationoutbox\"); }", "}" }),
            // must fire: a listed pair whose table is per-user but NOT writer-only.
            ["LayoutWriter.cs"] = SourceScan.CodeText(new[] { "internal sealed class LayoutWriter", "{", "    void A() { var l = new Entity(\"sprk_workspacelayout\"); }", "}" }),
        };

        var problems = RegistryCreateProblems(
            files, registry,
            writerOnlyTables: new HashSet<string> { "sprk_notificationoutbox", "sprk_signal" },
            censusExceptions: new HashSet<(string, string)>(),
            unscannedWriterFiles: new HashSet<string>(),
            perUserWriters: new HashSet<(string, string)> { ("OutboxService.cs", "sprk_notificationoutbox"), ("LayoutWriter.cs", "sprk_workspacelayout") },
            perUserTables: new HashSet<string> { "sprk_notificationoutbox", "sprk_workspacelayout" });

        Assert.Equal(3, problems.Count);
        Assert.Contains(problems, p => p.StartsWith("OutboxService.cs creates sprk_signal", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Forger.cs creates sprk_notificationoutbox", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("LayoutWriter.cs creates sprk_workspacelayout", StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => p.StartsWith("OutboxService.cs creates sprk_notificationoutbox", StringComparison.Ordinal));

        // must fire: the listed pair is not excused when the table is not per-user.
        Assert.Contains(
            RegistryCreateProblems(files, registry, new HashSet<string> { "sprk_notificationoutbox", "sprk_signal" }, new HashSet<(string, string)>(),
                new HashSet<string>(), new HashSet<(string, string)> { ("OutboxService.cs", "sprk_notificationoutbox") }, new HashSet<string>()),
            p => p.StartsWith("OutboxService.cs creates sprk_notificationoutbox", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Task 061 (FR-27): every server create of a registry table goes through RecordCreationService or is a named exception")]
    public void EveryRegistryTableCreateIsTheServiceOrANamedException()
    {
        var problems = RealRegistryCreateProblems(ServerFilesOutsideTheService());

        Assert.True(
            problems.Count == 0,
            "A server create of a table in the record-table registry (RecordTableRules) that neither goes through "
            + "RecordCreationService nor is a named exception (field-mapping-server-write-path-r1 task 061, FR-27). The service "
            + "decides the owner, applies field mapping and stamps the filing; a create beside it skips all three. Route the create "
            + "through RecordCreationService.CreateAsync. A creator that must stay outside it (a typed writer, an ingestor) is named: "
            + "list it in the census above (Seam / Routed / Waived, with its reason) and pin the owner classes it calls, or, for a "
            + "writer-only registry table, in UnscannedWriters:\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "Task 061 (FR-27): the scan is not vacuous — it sees registry creates outside the service and callers of the service")]
    public void RegistryCreateScanIsNotVacuous()
    {
        var rules = RegistryRules();
        var files = ServerFilesOutsideTheService();
        var sites = ScanSites(files, rules.Select(r => r.Table).ToList());

        // The scan reads the roots and platform tables the child census never named, and the census's own tables.
        Assert.True(rules.Count >= 20, $"the registry holds {rules.Count} tables; a registry read that finds fewer than 20 read the wrong thing");
        Assert.True(sites.Select(kv => kv.Key.Table).Distinct().Count() >= 8,
            "the scan saw creates of fewer than 8 registry tables outside the service: it is not reading the server sources");

        // Positive evidence of "goes through the service": files that depend on it, outside its own files.
        var callers = files.Where(f => Regex.IsMatch(f.Value, @"\bRecordCreationService\b")).Select(f => f.Key).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.True(callers.Count >= 8,
            "fewer than 8 server files outside the service depend on RecordCreationService (found: " + string.Join(", ", callers) + ")");
        Assert.Contains("ChildRecordEndpoints.cs", callers);
        Assert.Contains("DataverseCreateRecordHandler.cs", callers);
    }

    [Fact(DisplayName = "Task 061 (FR-27): the table list the client guard parses from RecordTableRules.cs equals the registry")]
    public void RegistryTableListParsedFromSource_MatchesTheRegistry()
    {
        // The registry and its partial declarations beside it (RecordTableRules.{Area}.cs: the IP tables live in
        // RecordTableRules.Ip.cs, spaarke-ip-module-r1 task 021), read as the client guard reads them (REGISTRY_PARTIAL_PATTERN).
        var folder = Path.Combine(SourceScan.RepoRoot, "src", "server", "api", "Sprk.Bff.Api", "Services", "RecordCreation");
        var partials = Directory.EnumerateFiles(folder, "RecordTableRules.*.cs")
            .Where(p => Regex.IsMatch(Path.GetFileName(p), @"^RecordTableRules\.[A-Za-z0-9]+\.cs$"))
            .OrderBy(p => p, StringComparer.Ordinal);
        var source = string.Join("\n", new[] { Path.Combine(folder, "RecordTableRules.cs") }.Concat(partials).Select(SourceScan.ReadText));

        var parsed = RegistryTablesParsedFrom(source);
        var registry = RegistryRules().Select(r => r.Table.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToList();
        Assert.Contains("sprk_ipright", parsed); // declared only in RecordTableRules.Ip.cs: the partials are read

        // Set equality: the client reads a set of tables, so the declaration order of RecordTableRules.All does not matter.
        Assert.True(
            parsed.ToHashSet(StringComparer.Ordinal).SetEquals(registry),
            "The client guard (src/client/shared/Spaarke.UI.Components/src/__tests__/architecture/noClientRegistryCreate.test.ts) "
            + "reads the registry's tables from RecordTableRules.cs with the pattern Table = \"name\". That text no longer yields the live "
            + "registry's tables, so the client guard would scan the wrong list. Keep every registry entry in the form "
            + "`Table = \"name\"` (in RecordTableRules.cs or a RecordTableRules.{Area}.cs partial beside it), or fix both parsers.\n  parsed:   " + string.Join(", ", parsed) + "\n  registry: " + string.Join(", ", registry));
    }

    [Fact(DisplayName = "Task 061 (FR-27): the service's file list is exactly the folder's partial declarations of RecordCreationService")]
    public void RecordCreationServiceFiles_AreExactlyThePartialDeclarations()
    {
        var folder = Path.Combine(
            SourceScan.RepoRoot, "src", "server", "api", "Sprk.Bff.Api", "Services", "RecordCreation");
        var declaring = Directory.EnumerateFiles(folder, "*.cs")
            .Where(f => Regex.IsMatch(SourceScan.CodeText(SourceScan.ReadLines(f)), @"\bpartial\s+class\s+RecordCreationService\b"))
            .Select(f => Path.GetFileName(f))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(RecordCreationServiceFileNames.OrderBy(n => n, StringComparer.Ordinal).ToList(), declaring);
    }

    [Fact(DisplayName = "Task 061 (FR-27): control — a census exception never excuses a root or platform table; the service's list rejects lookalikes (must fire)")]
    public void RegistryCreateGuard_RootTablesAreNotCensusExcused()
    {
        var registry = new[] { "sprk_matter", "task", "sprk_event" };
        var files = new Dictionary<string, string>
        {
            ["ListedWriter.cs"] = SourceScan.CodeText(new[]
            {
                "internal sealed class ListedWriter",
                "{",
                "    void A() { var m = new Entity(\"sprk_matter\"); }",
                "    void B() { var t = new Entity(\"task\"); }",
                "    void C() { var e = new Entity(\"sprk_event\"); }",
                "}",
            }),
        };

        // Even with (file, table) pairs passed as census exceptions, only the child table (sprk_event) is excused.
        var problems = RegistryCreateProblems(
            files, registry,
            writerOnlyTables: new HashSet<string>(),
            censusExceptions: new HashSet<(string, string)> { ("ListedWriter.cs", "sprk_matter"), ("ListedWriter.cs", "task"), ("ListedWriter.cs", "sprk_event") },
            unscannedWriterFiles: new HashSet<string>());

        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, p => p.StartsWith("ListedWriter.cs creates sprk_matter", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("ListedWriter.cs creates task", StringComparison.Ordinal));

        // The real census holds no entry for a table outside ChildTables, so none can be passed in for real.
        Assert.DoesNotContain(Census, e => !ChildTables.Contains(e.Table));
    }

    [Fact(DisplayName = "Task 061 (FR-27): the client guard exists and reads the registry from its source")]
    public void ClientRegistryCreateGuardExists()
    {
        var guard = Path.Combine(
            SourceScan.RepoRoot, "src", "client", "shared", "Spaarke.UI.Components", "src", "__tests__", "architecture", "noClientRegistryCreate.test.ts");

        Assert.True(File.Exists(guard), "the FR-27 client guard is missing: " + guard);
        var text = SourceScan.ReadText(guard);
        Assert.Contains("RecordCreation/RecordTableRules.cs", text);
        Assert.Contains("bffChildWriteAdapter.ts", text);
    }

    [Fact(DisplayName = "Task 061 (FR-27): control — a direct create of a registry table fails the guard, whatever its shape (must fire)")]
    public void RegistryCreateGuard_MustFire()
    {
        var registry = new[] { "sprk_matter", "sprk_event", "task", "contact", "sprk_procedureversion" };
        var files = new Dictionary<string, string>
        {
            // Comment-stripped exactly as ServerFiles() strips the real source.
            ["Seeded.cs"] = SourceScan.CodeText(new[]
            {
                "internal sealed class Seeded",
                "{",
                "    private const string ContactTable = \"contact\";",
                "    void A() { var root = new Entity(\"sprk_matter\"); }",
                "    void B() { var child = new DataverseEntity(\"sprk_event\"); }",
                "    void C() { _ = SendPostAsJsonAsync(\"tasks\", payload, ct); }",
                "    void D() { var c = new Entity(ContactTable); }",
                "    void E() { var v = new Entity(\"sprk_procedureversion\"); }",
                "}",
            }),
        };

        var problems = RegistryCreateProblems(
            files, registry,
            writerOnlyTables: new HashSet<string> { "sprk_procedureversion" },
            censusExceptions: new HashSet<(string, string)>(),
            unscannedWriterFiles: new HashSet<string> { "SomeOtherWriter.cs" });

        Assert.Equal(5, problems.Count);
        Assert.All(new[] { "sprk_matter", "sprk_event", "task", "contact", "sprk_procedureversion" },
            table => Assert.Contains(problems, p => p.Contains($"Seeded.cs creates {table}", StringComparison.Ordinal)));
    }

    [Fact(DisplayName = "Task 061 (FR-27): control — a census exception, a writer-only table's unscanned writer, a non-registry table and a non-create pass (must not fire)")]
    public void RegistryCreateGuard_MustNotFire()
    {
        var registry = new[] { "sprk_matter", "sprk_event", "sprk_procedureversion" };
        var files = new Dictionary<string, string>
        {
            // A named census exception: a (file, table) pair the census lists.
            ["ListedWriter.cs"] = SourceScan.CodeText(new[] { "internal sealed class ListedWriter", "{", "    void A() { var e = new Entity(\"sprk_event\"); }", "}" }),
            // A writer-only registry table created by its unscanned writer.
            ["TypedWriter.cs"] = SourceScan.CodeText(new[] { "internal sealed class TypedWriter", "{", "    void A() { var v = new Entity(\"sprk_procedureversion\"); }", "}" }),
            // Not creates, or not registry tables.
            ["NotACreate.cs"] = SourceScan.CodeText(new[]
            {
                "internal sealed class NotACreate",
                "{",
                "    void A(Guid id) { var update = new Entity(\"sprk_matter\", id); }",
                "    // var commented = new Entity(\"sprk_matter\");",
                "    void B() { var other = new Entity(\"appnotification\"); }",
                "    void C() { var s = \"sprk_matter\"; }",
                "}",
            }),
        };

        var problems = RegistryCreateProblems(
            files, registry,
            writerOnlyTables: new HashSet<string> { "sprk_procedureversion" },
            censusExceptions: new HashSet<(string, string)> { ("ListedWriter.cs", "sprk_event") },
            unscannedWriterFiles: new HashSet<string> { "TypedWriter.cs" });

        Assert.Empty(problems);
    }

    [Fact(DisplayName = "Task 061 (FR-27): control — an unscanned writer is an exception only for a writer-only table; a census entry only for its own table (must fire)")]
    public void RegistryCreateGuard_ExceptionsAreNotBlanketPasses()
    {
        var registry = new[] { "sprk_matter", "sprk_event", "sprk_procedureversion" };
        var files = new Dictionary<string, string>
        {
            // The unscanned writer's file creating an ordinary registry table (not writer-only): not excused.
            ["TypedWriter.cs"] = SourceScan.CodeText(new[] { "internal sealed class TypedWriter", "{", "    void A() { var m = new Entity(\"sprk_matter\"); }", "}" }),
            // The census lists this file for sprk_event only: a create of sprk_matter in it is not covered.
            ["ListedWriter.cs"] = SourceScan.CodeText(new[]
            {
                "internal sealed class ListedWriter",
                "{",
                "    void A() { var e = new Entity(\"sprk_event\"); }",
                "    void B() { var m = new Entity(\"sprk_matter\"); }",
                "}",
            }),
            // The writer-only table created by a file that is NOT an unscanned writer.
            ["Rogue.cs"] = SourceScan.CodeText(new[] { "internal sealed class Rogue", "{", "    void A() { var v = new Entity(\"sprk_procedureversion\"); }", "}" }),
        };

        var problems = RegistryCreateProblems(
            files, registry,
            writerOnlyTables: new HashSet<string> { "sprk_procedureversion" },
            censusExceptions: new HashSet<(string, string)> { ("ListedWriter.cs", "sprk_event") },
            unscannedWriterFiles: new HashSet<string> { "TypedWriter.cs" });

        Assert.Equal(3, problems.Count);
        Assert.Contains(problems, p => p.StartsWith("TypedWriter.cs creates sprk_matter", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("ListedWriter.cs creates sprk_matter", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Rogue.cs creates sprk_procedureversion", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Task 061 (FR-27): control — the service's own files are not scanned; a lookalike file name is (must fire)")]
    public void RegistryCreateGuard_ServiceFilesAreExemptByPathOnly()
    {
        const string ServiceDir = "C:\\repo\\src\\server\\api\\Sprk.Bff.Api\\Services\\RecordCreation\\";
        Assert.True(IsRecordCreationServiceFile(ServiceDir + "RecordCreationService.cs"));
        Assert.True(IsRecordCreationServiceFile(ServiceDir + "RecordCreationService.Mapping.cs"));
        Assert.True(IsRecordCreationServiceFile("/repo/src/server/api/Sprk.Bff.Api/Services/RecordCreation/RecordCreationService.Repair.cs"));
        Assert.False(IsRecordCreationServiceFile(ServiceDir + "RecordCreationServiceExtras.cs")); // a lookalike in the same folder
        Assert.False(IsRecordCreationServiceFile(ServiceDir + "RecordCreationService.Unknown.cs")); // a new partial is not exempt until listed
        Assert.False(IsRecordCreationServiceFile(ServiceDir + "RecordRepairPassJob.cs"));
        Assert.False(IsRecordCreationServiceFile(ServiceDir + "RecordTableRules.cs"));
        Assert.False(IsRecordCreationServiceFile("C:\\repo\\src\\server\\api\\Sprk.Bff.Api\\Services\\Office\\RecordCreationService.cs"));
    }

    [Fact(DisplayName = "Task 061 (FR-27): control — the registry parse reads every entry and ignores comments; a drifted source differs from the registry (must fire)")]
    public void RegistryTableParse_Control()
    {
        var source = string.Join("\n", new[]
        {
            "new RecordTableRule { Table = \"sprk_Memo\", Kind = RecordTableKind.Child },",
            "new RecordTableRule",
            "{",
            "    Table = \"sprk_matter\",",
            "},",
            "// new RecordTableRule { Table = \"sprk_commented\", Kind = RecordTableKind.Child },",
            "new RecordTableRule { Table = \"sprk_matter\", Kind = RecordTableKind.Root },",
        });

        Assert.Equal(new[] { "sprk_memo", "sprk_matter" }, RegistryTablesParsedFrom(source));
        Assert.Empty(RegistryTablesParsedFrom("public record PreWriteRow(string TableName); var x = Tables[\"sprk_matter\"];"));

        // A registry entry written in another form is not parsed, so the parity test would fail on it.
        Assert.DoesNotContain("sprk_other", RegistryTablesParsedFrom("new RecordTableRule { Kind = Root, Table=Name(\"sprk_other\") }"));
    }

    // =============================================================================================
    // ebilling-r1 task 089a (model 5.1 / 5.2, ontology O1, F3-e): the rule-set waiver covers no record scope
    // =============================================================================================

    /// <summary>The rule tables a record-scoped rule set brings into the secure family (the set, its rules, their versions).</summary>
    private static readonly string[] RuleFamilyTables = { "sprk_ruleset", "sprk_policy", "sprk_policyversion" };

    /// <summary>Unscanned writers of a Procedure rule set, held to the waiver's condition as the waived files are.</summary>
    private static readonly string[] ProcedureRuleSetUnscannedFiles = { "ProcedureService.cs" };

    /// <summary>
    /// What makes a rule-set, rule or version row record-scoped (model 6.3): a core-record lookup written on it, a record scope
    /// (<c>sprk_scope</c> Record 100000002 / Firm record 100000003, or a <c>RuleSetScope</c> or 089c <c>RecordRuleSet.Scope*</c>
    /// member for one), or a record-rule code or
    /// key (D-202: <c>BRR-{id:N}</c>, <c>IdOf("ebilling-record-rule-…")</c>). A waived file may hold none of them.
    /// </summary>
    private static readonly (string Name, Regex Pattern)[] RecordScopeMarkers =
    {
        ("a core-record lookup", new Regex(@"""sprk_(?:matter|project|workassignment)(?:@odata\.bind)?""\s*(?:\]\s*=|,)", RegexOptions.Compiled)),
        ("a const naming a core-record lookup", new Regex(@"\bconst\s+string\s+\w+\s*=\s*""sprk_(?:matter|project|workassignment)""", RegexOptions.Compiled)),
        ("a record scope", new Regex(
            @"\bRuleSetScope\s*\.\s*(?:Record|FirmRecord)\b|\bRecordRuleSet\s*\.\s*Scope(?:Record|FirmRecord)\b|""sprk_scope""\s*\]\s*=\s*new\s+OptionSetValue\(\s*10000000[23]\s*\)|\benum\s+RuleSetScope\b[^}]*\b10000000[23]\b",
            RegexOptions.Compiled)),
        ("a record-rule code or key", new Regex(@"""BRR-|ebilling-record-rule-", RegexOptions.Compiled)),
    };

    /// <summary>
    /// The problems of the rule-set waiver: a waived rule-table entry (or a listed Procedure rule-set writer) whose file names a record
    /// scope, and a Routed rule-table entry whose owner file never asks <c>IRecordOwnershipResolver</c>. It sees only the files the
    /// census lists (Waived, Routed) or <c>unscannedFiles</c> names: a record-rule writer in a file that is in none of them is not
    /// caught here, so 089c must list its writer Routed or as an unscanned writer (089a review K1). The census itself still fails an
    /// unlisted create in a scanned file.
    /// </summary>
    private static List<string> RuleFamilyWaiverProblems(
        IEnumerable<CensusEntry> census, IEnumerable<string> unscannedFiles, IReadOnlyDictionary<string, string> files)
    {
        var problems = new List<string>();
        var entries = census.Where(e => RuleFamilyTables.Contains(e.Table, StringComparer.OrdinalIgnoreCase)).ToList();

        var waivedFiles = entries
            .Where(e => e.Disposition == Disposition.Waived)
            .Select(e => e.FileName)
            .Concat(unscannedFiles)
            .Distinct(StringComparer.Ordinal);
        foreach (var file in waivedFiles)
        {
            var code = CodeOf(files, file);
            if (code is null)
            {
                problems.Add($"{file}: not found (the waiver's condition would be vacuous)");
                continue;
            }

            // One problem per marker kind and file, naming every line it is on.
            foreach (var (name, pattern) in RecordScopeMarkers)
            {
                var hits = pattern.Matches(code).Select(m => $"line {SourceScan.LineOf(code, m.Index)}: {m.Value}").ToList();
                if (hits.Count > 0)
                {
                    problems.Add($"{file}: waived rule-set writer names {name} ({string.Join("; ", hits)})");
                }
            }
        }

        foreach (var entry in entries.Where(e => e.Disposition == Disposition.Routed))
        {
            var ownerFile = entry.OwnerFile ?? entry.FileName;
            if (CodeOf(files, ownerFile) is not { } code || !ResolverCall.IsMatch(code))
            {
                problems.Add($"{entry.Table} in {entry.FileName}: Routed, but {ownerFile} never asks IRecordOwnershipResolver");
            }
        }

        return problems;
    }

    [Fact(DisplayName = "ebilling-r1 089a: the RuleSetService waiver covers Procedure rule sets only; no waived rule-set writer names a record scope")]
    public void WaivedRuleFamilyWritersNameNoRecordScope()
    {
        var files = ServerFiles();

        // Not vacuous: the waived file holds the two rule-table entries (task 116 retired its sprk_ruleset create; a new one fails the
        // census), and every listed unscanned writer is in UnscannedWriters.
        Assert.Equal(
            new[] { "sprk_policy", "sprk_policyversion" },
            Census.Where(e => e.FileName == "RuleSetService.cs" && e.Disposition == Disposition.Waived)
                .Select(e => e.Table).OrderBy(t => t, StringComparer.Ordinal).ToArray());
        Assert.All(ProcedureRuleSetUnscannedFiles, f => Assert.Contains(UnscannedWriters, w => w.FileName == f));

        var problems = RuleFamilyWaiverProblems(Census, ProcedureRuleSetUnscannedFiles, files);
        Assert.True(
            problems.Count == 0,
            "A record-scoped rule set, record rule or its version is secure content of its core record (procedure model 5.2): its "
            + "writer must route its owner through IRecordOwnershipResolver with that record as the parent (ForRow / ForChild, "
            + "EB-D-168), in its own file, listed Routed. The RuleSetService waiver covers Procedure rule sets only.\n"
            + string.Join("\n", problems));
    }

    private static Dictionary<string, string> SeededRuleFiles() => new(StringComparer.Ordinal)
    {
        ["RecordRules.cs"] = SourceScan.CodeText(new[]
        {
            "internal sealed class RecordRules",
            "{",
            "    void Set(Guid matterId) { var set = new Entity(\"sprk_ruleset\") { [\"sprk_matter\"] = new EntityReference(\"sprk_matter\", matterId),",
            "        [\"sprk_scope\"] = new OptionSetValue(100000002) }; _entities.Create(set); }",
            "    void Rule(Guid setId, Guid id) { var p = new Entity(\"sprk_policy\") { [\"sprk_code\"] = $\"BRR-{id:N}\",",
            "        [\"sprk_ruleset\"] = new EntityReference(\"sprk_ruleset\", setId) }; _entities.Create(p); }",
            "}",
        }),
        ["RoutedRecordRules.cs"] = SourceScan.CodeText(new[]
        {
            "internal sealed class RoutedRecordRules",
            "{",
            "    async Task Set(Guid matterId) { var set = new Entity(\"sprk_ruleset\") { [\"sprk_matter\"] = new EntityReference(\"sprk_matter\", matterId) };",
            "        var owner = await _ownership.ResolveOwnerAsync(RecordOwnershipContext.ForRow(set), ct); owner.ApplyTo(set); _entities.Create(set); }",
            "}",
        }),
        ["ProcedureSets.cs"] = SourceScan.CodeText(new[]
        {
            "internal sealed class ProcedureSets",
            "{",
            "    // a comment naming [\"sprk_matter\"] = is stripped, as in the real scan",
            "    public enum RuleSetScope { ClientDefault = 100000000, Firm = 100000001 }",
            "    // 089c: the shared one-home guard and the record-scope read are no record scope of their own (must not fire)",
            "    void Guard(Entity row) { RecordRuleSet.RequireOneHome(row); if (RecordRuleSet.IsRecordScoped(row)) { return; } }",
            "    void Set(Guid procedureId) { var set = new Entity(\"sprk_ruleset\") { [\"sprk_procedure\"] = new EntityReference(\"sprk_procedure\", procedureId),",
            "        [\"sprk_scope\"] = new OptionSetValue(100000001) }; _entities.Create(set); }",
            "    void Rule(Guid setId) { var p = new Entity(\"sprk_policy\") { [\"sprk_ruleset\"] = new EntityReference(\"sprk_ruleset\", setId) };",
            "        _entities.Create(p); }",
            "}",
        }),
    };

    private const string SeededWaiver = "seeded: a waiver text long enough for the census's explanation rule, naming nothing in particular.";

    [Fact(DisplayName = "ebilling-r1 089a: control — a waived record-scoped rule-set create and a waived record-rule policy create fire (must fire)")]
    public void RuleFamilyWaiver_RecordScopedWaivedCreates_Fire()
    {
        var census = new[]
        {
            new CensusEntry("RecordRules.cs", "sprk_ruleset", 1, Disposition.Waived, SeededWaiver, WaiverKind.Permanent),
            new CensusEntry("RecordRules.cs", "sprk_policy", 1, Disposition.Waived, SeededWaiver, WaiverKind.Permanent),
        };

        var problems = RuleFamilyWaiverProblems(census, Array.Empty<string>(), SeededRuleFiles());

        Assert.Contains(problems, p => p.Contains("RecordRules.cs") && p.Contains("a core-record lookup"));
        Assert.Contains(problems, p => p.Contains("RecordRules.cs") && p.Contains("a record scope"));
        Assert.Contains(problems, p => p.Contains("RecordRules.cs") && p.Contains("a record-rule code or key"));
    }

    [Theory(DisplayName = "ebilling-r1 089a: control — each record-scope marker alone fires in a waived file (must fire)")]
    [InlineData("row[\"sprk_project\"] = new EntityReference(\"sprk_project\", id);", "a core-record lookup")]
    [InlineData("row[\"sprk_workassignment@odata.bind\"] = $\"/sprk_workassignments({id})\";", "a core-record lookup")]
    [InlineData("SetLookup(row, \"sprk_matter\", MatterTable, id);", "a core-record lookup")]
    [InlineData("private const string CoreLookup = \"sprk_workassignment\";", "a const naming a core-record lookup")]
    [InlineData("row[\"sprk_scope\"] = new OptionSetValue((int)RuleSetScope.FirmRecord);", "a record scope")]
    [InlineData("row[\"sprk_scope\"] = new OptionSetValue(100000003);", "a record scope")]
    [InlineData("row[\"sprk_scope\"] = new OptionSetValue(RecordRuleSet.ScopeFirmRecord);", "a record scope")]
    [InlineData("var scope = RecordRuleSet . ScopeRecord;", "a record scope")]
    [InlineData("public enum RuleSetScope { ClientDefault = 100000000, Firm = 100000001, Record = 100000002 }", "a record scope")]
    [InlineData("var id = IdOf($\"ebilling-record-rule-{setId:D}-{baseId:D}\");", "a record-rule code or key")]
    public void RuleFamilyWaiver_EachMarker_Fires(string planted, string marker)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Planted.cs"] = SourceScan.CodeText(new[] { "internal sealed class Planted", "{", "    void M() { " + planted + " }", "}" }),
        };
        var census = new[] { new CensusEntry("Planted.cs", "sprk_ruleset", 1, Disposition.Waived, SeededWaiver, WaiverKind.Permanent) };

        var problems = RuleFamilyWaiverProblems(census, Array.Empty<string>(), files);

        Assert.Single(problems);
        Assert.Contains(marker, problems[0]);
    }

    [Fact(DisplayName = "ebilling-r1 089a: control — a record-scoped create listed Routed without a resolver call fires; a listed unscanned writer is scanned (must fire)")]
    public void RuleFamilyWaiver_RoutedWithoutResolverOrUnscannedRecordWriter_Fires()
    {
        var census = new[] { new CensusEntry("RecordRules.cs", "sprk_ruleset", 1, Disposition.Routed, SeededWaiver) };
        Assert.Equal(
            new[] { "sprk_ruleset in RecordRules.cs: Routed, but RecordRules.cs never asks IRecordOwnershipResolver" },
            RuleFamilyWaiverProblems(census, Array.Empty<string>(), SeededRuleFiles()));

        // An unscanned Procedure rule-set writer that gains a record scope fires although no census entry names it.
        Assert.NotEmpty(RuleFamilyWaiverProblems(Array.Empty<CensusEntry>(), new[] { "RecordRules.cs" }, SeededRuleFiles()));

        // A listed file that no longer exists is reported, not silently skipped.
        Assert.Equal(
            new[] { "Gone.cs: not found (the waiver's condition would be vacuous)" },
            RuleFamilyWaiverProblems(Array.Empty<CensusEntry>(), new[] { "Gone.cs" }, SeededRuleFiles()));
    }

    [Fact(DisplayName = "ebilling-r1 089a: control — a waived Procedure rule-set create, a Procedure-scoped policy create and a routed record-scoped create pass (must not fire)")]
    public void RuleFamilyWaiver_ProcedureCreatesAndRoutedRecordCreates_DoNotFire()
    {
        var census = new[]
        {
            new CensusEntry("ProcedureSets.cs", "sprk_ruleset", 1, Disposition.Waived, SeededWaiver, WaiverKind.Permanent),
            new CensusEntry("ProcedureSets.cs", "sprk_policy", 1, Disposition.Waived, SeededWaiver, WaiverKind.Permanent),
            new CensusEntry("RoutedRecordRules.cs", "sprk_ruleset", 1, Disposition.Routed, SeededWaiver),
        };

        Assert.Empty(RuleFamilyWaiverProblems(census, new[] { "ProcedureSets.cs" }, SeededRuleFiles()));
    }

    /// <summary>The member of the waived <c>RuleSetService.cs</c> that writes record-scoped sets (the waiver's task 117 exception).</summary>
    private const string RecordSetRetireMember = "RetireUnlinkedRecordSetsAsync";

    /// <summary>The only columns the task 117 exception may write.</summary>
    private static readonly string[] RecordSetRetireWritableKeys = { "statecode", "statuscode", "sprk_enabled" };

    /// <summary>What the task 117 exception may never do: create, re-own, re-link, Assign or delete.</summary>
    private static readonly (string Name, Regex Pattern)[] RecordSetRetireForbidden =
    {
        ("a create", new Regex(@"\bnew\s+(?:Entity|DataverseEntity)\s*\(|\bCreateRequest\b|\bCreate\w*Async\s*\(|\bUpsert\w*\b", RegexOptions.Compiled)),
        ("an owner or creator-person write", new Regex(@"""ownerid|""sprk_createdbyperson|\bApplyTo\s*\(|\bResolveOwner\w*\s*\(", RegexOptions.Compiled)),
        ("a lookup write", new Regex(@"\bnew\s+EntityReference\s*\(|@odata\.bind", RegexOptions.Compiled)),
        ("an Assign", new Regex(@"\bAssign\w*\b", RegexOptions.Compiled)),
        ("a delete", new Regex(@"\bDelete\w*\s*\(", RegexOptions.Compiled)),
    };

    private static readonly Regex RetireWrittenKey = new(@"\[\s*""(?<key>[^""]+)""\s*\]\s*=(?!=)", RegexOptions.Compiled);

    /// <summary>
    /// The problems of the waiver's task 117 exception in <paramref name="code"/>: the member must exist once and update something, write
    /// only <see cref="RecordSetRetireWritableKeys"/>, and hold none of <see cref="RecordSetRetireForbidden"/>.
    /// </summary>
    private static List<string> RecordSetRetireProblems(string? code)
    {
        if (code is null)
            return new List<string> { "RuleSetService.cs: not found (the exception's condition would be vacuous)" };
        var regions = MemberRegions(code, RecordSetRetireMember).ToList();
        if (regions.Count != 1)
            return new List<string> { $"{RecordSetRetireMember}: expected one member, found {regions.Count}" };

        var problems = new List<string>();
        var region = regions[0];
        if (!Regex.IsMatch(region, @"\bUpdateAsync\s*\("))
            problems.Add($"{RecordSetRetireMember}: sends no update (the condition would be vacuous)");
        foreach (var key in RetireWrittenKey.Matches(region).Select(m => m.Groups["key"].Value).Distinct(StringComparer.Ordinal))
        {
            if (!RecordSetRetireWritableKeys.Contains(key, StringComparer.Ordinal))
                problems.Add($"{RecordSetRetireMember}: writes {key}");
        }

        foreach (var (name, pattern) in RecordSetRetireForbidden)
        {
            if (pattern.Match(region) is { Success: true } hit)
                problems.Add($"{RecordSetRetireMember}: {name} ({hit.Value})");
        }

        return problems;
    }

    [Fact(DisplayName = "ebilling-r1 117: the RuleSetService waiver's one record-scoped exception writes status and sprk_enabled only")]
    public void RuleSetServiceRecordSetRetireWritesStatusOnly()
    {
        var problems = RecordSetRetireProblems(CodeOf(ServerFiles(), "RuleSetService.cs"));
        Assert.True(
            problems.Count == 0,
            "The RuleSetService waiver lets task 117's retire write a record-scoped set's statecode / statuscode and its policies' "
            + "sprk_enabled only (ADR-002, ADR-036). Anything else on a record-scoped row is a secure child's write and must be Routed.\n"
            + string.Join("\n", problems));
    }

    private static string SeededRetire(string body) => SourceScan.CodeText(new[]
    {
        "internal sealed class Seeded",
        "{",
        "    internal async Task<int> RetireUnlinkedRecordSetsAsync(bool apply, CancellationToken ct)",
        "    {",
        "        await _entities.UpdateAsync(\"sprk_policy\", id, new Dictionary<string, object> { [\"sprk_enabled\"] = false }, ct);",
        "        await _entities.UpdateAsync(\"sprk_ruleset\", id, new Dictionary<string, object> { [\"statecode\"] = new OptionSetValue(1),",
        "            [\"statuscode\"] = new OptionSetValue(2) }, ct);",
        "        " + body,
        "        return 0;",
        "    }",
        "",
        "    internal sealed record Next(int A);",
        "}",
    });

    [Theory(DisplayName = "ebilling-r1 117: control — a retire that writes another column, creates, re-owns, re-links, Assigns or deletes fires (must fire)")]
    [InlineData("var f = new Dictionary<string, object> { [\"sprk_matter\"] = null! };", "writes sprk_matter")]
    [InlineData("var f = new Dictionary<string, object> { [\"ownerid\"] = team };", "writes ownerid")]
    [InlineData("var row = new Entity(\"sprk_ruleset\");", "a create")]
    [InlineData("await _entities.CreateAsync(row, ct);", "a create")]
    [InlineData("owner.ApplyTo(row);", "an owner or creator-person write")]
    [InlineData("var r = new EntityReference(\"sprk_matter\", id);", "a lookup write")]
    [InlineData("await _entities.ExecuteAsync(new AssignRequest(), ct);", "an Assign")]
    [InlineData("await _entities.DeleteAsync(\"sprk_ruleset\", id, ct);", "a delete")]
    public void RecordSetRetire_Control_Fires(string planted, string problem)
    {
        var problems = RecordSetRetireProblems(SeededRetire(planted));

        Assert.Contains(problems, p => p.Contains(problem, StringComparison.Ordinal));
    }

    [Fact(DisplayName = "ebilling-r1 117: control — a retire that writes status and sprk_enabled only passes; a missing or update-less member fires")]
    public void RecordSetRetire_Control_StatusOnlyPasses_VacuousFires()
    {
        Assert.Empty(RecordSetRetireProblems(SeededRetire("_logger.LogInformation(\"retired\");")));
        Assert.NotEmpty(RecordSetRetireProblems(SourceScan.CodeText(new[] { "internal sealed class Seeded", "{", "}" })));
        Assert.NotEmpty(RecordSetRetireProblems(null));
        Assert.NotEmpty(RecordSetRetireProblems(SourceScan.CodeText(new[]
        {
            "internal sealed class Seeded",
            "{",
            "    internal Task<int> RetireUnlinkedRecordSetsAsync(bool apply, CancellationToken ct) => Task.FromResult(0);",
            "}",
        })));
    }

    // =============================================================================================
    // Negative controls
    // =============================================================================================

    [Fact(DisplayName = "Task 146: negative control — the detector finds both create forms and ignores non-creates")]
    public void Detector_NegativeControl()
    {
        var seeded = new Dictionary<string, string>
        {
            // Comment-stripped exactly as ServerFiles() strips the real source.
            ["Seeded.cs"] = SourceScan.CodeText(new[]
            {
                "internal sealed class Seeded",
                "{",
                "    private const string MemoEntity = \"sprk_memo\";",
                "    void A() { var a = new Entity(\"sprk_todo\"); }",
                "    void B() { var b = new DataverseEntity(MemoEntity); }",
                "    void C() { _ = SendPostAsJsonAsync(\"sprk_events\", payload, ct); }",
                "    void D() { var update = new Entity(\"sprk_todo\", id); }",
                "    // var commented = new Entity(\"sprk_document\");",
                "    void E() { var notAChild = new Entity(\"appnotification\"); }",
                "}",
            }),
        };

        var sites = ScanSites(seeded);

        Assert.Equal(3, sites.Count);
        Assert.True(sites.ContainsKey(("Seeded.cs", "sprk_todo")));
        Assert.True(sites.ContainsKey(("Seeded.cs", "sprk_memo")));
        Assert.True(sites.ContainsKey(("Seeded.cs", "sprk_event")));
        Assert.Single(sites[("Seeded.cs", "sprk_todo")]); // the two-argument update is not a create
    }

    [Fact(DisplayName = "ebilling-r1 086: negative control — a qualified const is resolved in the type it names, not by its last segment")]
    public void Detector_NegativeControl_QualifiedConstsResolveInTheirType()
    {
        // The shape that hid StoredFileService's create: three files declare a const `Entity`; the create names the one of
        // StoredFileSchema, and the creating file has its own `Entity` const as well.
        var files = new Dictionary<string, string>
        {
            ["A.cs"] = SourceScan.CodeText(new[] { "public sealed class Search", "{", "    public const string Entity = \"entity\";", "}" }),
            ["Contracts.cs"] = SourceScan.CodeText(new[]
            {
                "public static class OtherSchema", "{", "    public const string Entity = \"sprk_document\";", "}",
                "public static class StoredFileSchema", "{", "    public const string Entity = \"sprk_storedfile\";", "}",
            }),
            ["Writer.cs"] = SourceScan.CodeText(new[]
            {
                "public sealed class Writer",
                "{",
                "    public const string Entity = \"sprk_todo\";",
                "    public CreateRequest A(Guid id) { var row = new Entity(StoredFileSchema.Entity, id); return new CreateRequest { Target = row }; }",
                "    public CreateRequest B(Guid id) { var row = new Entity(Unknown.Entity, id); return new CreateRequest { Target = row }; }",
                "}",
            }),
        };

        var sites = ScanSites(files);

        // Every table here is a census child table, so each assertion can fire.
        Assert.Single(sites[("Writer.cs", "sprk_storedfile")]);           // must fire: A resolved in StoredFileSchema
        Assert.False(sites.ContainsKey(("Writer.cs", "sprk_document")));   // never OtherSchema.Entity (same name, another type)
        // A did not take the local const. Task 014: neither does B — a type no file declares resolves to nothing (a computed
        // table), where it used to fall back to the local const by its last segment.
        Assert.False(sites.ContainsKey(("Writer.cs", "sprk_todo")));
        var computed = new List<(string File, int Index)>();
        ScanSiteIndexes(files, computed: computed);
        Assert.Equal(new[] { "Writer.cs" }, computed.Select(c => c.File).Distinct());
        Assert.Single(computed);
    }

    // =============================================================================================
    // spaarke-data-onboarding-r1 task 014: a create whose table the scanner cannot resolve is a known limit — never silent.
    // ---------------------------------------------------------------------------------------------
    // The census and the task 061 registry scan count creates by table. A create that names its table through a parameter, a
    // local or a member access (`new Entity(run.Request.Table)`) has no table to count, so it is invisible to both. Each such
    // file must therefore be a NAMED writer: an OwnerSeam (its owner rule pinned by method) or an UnscannedWriter (its
    // resolver call pinned). A part of a partial class (`X.Part.cs`) is named through its main file (`X.cs`).
    // Scope: the Entity-construction shapes. A Web API POST's first argument is a URL, almost always computed (probes,
    // `$ref` associations), so a computed one stays the census's existing known limit rather than a named-file demand.
    // Ratchet: ComputedTableBaseline lists the files that already had such a create when the rule landed, each with its
    // reason; a new file fails, and a baseline file that no longer has one fails until its entry is removed.
    // =============================================================================================

    /// <summary>Files that already built a computed-table create when the task 014 rule landed (ratchet; work down, never add).</summary>
    private static readonly IReadOnlyDictionary<string, string> ComputedTableBaseline = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["InvoiceLifecycleService.cs"] =
            "ebilling-r1 task 014's BuildInvoiceCreateRequest copies the caller's sprk_invoice row (new Entity(invoice.LogicalName, "
            + "invoice.Id)) into a CreateRequest. Its one caller is InvoiceSubmissionPersister (an UnscannedWriter, which applies the "
            + "resolver's owner to every row). Before task 014 the scanner read invoice.LogicalName as an unrelated column const, so "
            + "this create was never seen; naming it is a follow-up for the ebilling owner (spaarke-data-onboarding-r1 task 014 notes). "
            + "Tracked by #3934 (ebilling-r1 names the create via an OwnerSeam, then deletes this entry).",
    };

    /// <summary>
    /// Files that build a row of a computed table which is judged and never sent. Such a file calls nothing that writes to Dataverse
    /// (<see cref="WriteCall"/>), so its row is no create; one that starts to write fails here. That the row does not leave the file is
    /// pinned by <see cref="OnboardingRecordRulesGuardTests"/>.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> JudgedAndNeverSent = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["InvariantCheck.cs"] =
            "The validation of an onboarding batch hands each staged row to the record rules (data-onboarding task 034 slice 8b). The load "
            + "makes the row again with BulkRecordWriter, which is a named writer.",
    };

    private static readonly Regex WriteCall = new(
        @"(?<!\bKeyValuePair)\.\s*(?:Create|Upsert|Update|BulkUpdate|Delete|Associate|Execute|Assign|Send|Post|Patch|Put)\w*(?:\s*\(|Async\b)|\b(?:Create|Upsert|Update|Assign)\w*Request\b|\bBulkRecordWriter\b",
        RegexOptions.CultureInvariant);

    [Fact(DisplayName = "A row that is judged and never sent is built only in a listed file that writes nothing")]
    public void AJudgedRow_IsBuiltOnlyInAFileThatWritesNothing()
    {
        var files = ServerFiles();
        foreach (var (file, reason) in JudgedAndNeverSent)
        {
            Assert.True(reason.Trim().Length >= 60, $"{file} carries its reason");
            Assert.True(ComputedTableProblems(files, new HashSet<string>()).Any(p => p.StartsWith(file + " line ", StringComparison.Ordinal)),
                $"{file} builds no row of a computed table any more: remove its entry");
            Assert.False(WriteCall.IsMatch(files[file]), $"{file} calls '{WriteCall.Match(files[file]).Value}': it is a writer, and belongs in Seams or UnscannedWriters");
        }

        // Controls: what a write looks like, and what the listed file does say.
        Assert.All(
            new[] { "await _s.CreateAsync(row, ct);", "x.UpsertMultipleAsync(rows)", "new CreateRequest { Target = row }", "service.Execute(request)", "new BulkRecordWriter(a)", "Run(dataverse.CreateAsync)" },
            code => Assert.Matches(WriteCall, code));
        Assert.DoesNotMatch(WriteCall, "new InvariantRow(entity, InvariantOperation.Create) { MappedCreatorId = id }");
        Assert.DoesNotMatch(WriteCall, "KeyValuePair.Create(line.Key, line.Value)");
    }

    [Fact(DisplayName = "Task 014: every create of a computed table is in a file named in Seams or UnscannedWriters")]
    public void EveryComputedTableCreateIsInANamedFile()
    {
        var files = ServerFiles();
        var named = Seams.Select(s => s.FileName).Concat(UnscannedWriters.Select(w => w.FileName)).ToHashSet(StringComparer.Ordinal);
        var problems = ComputedTableProblems(files, named)
            .Where(p => p[..p.IndexOf(" line ", StringComparison.Ordinal)] is var file && !ComputedTableBaseline.ContainsKey(file) && !JudgedAndNeverSent.ContainsKey(file))
            .ToList();
        var stale = ComputedTableBaseline.Keys
            .Where(f => !ComputedTableProblems(files, named).Any(p => p.StartsWith(f + " line ", StringComparison.Ordinal)))
            .ToList();

        Assert.True(problems.Count == 0,
            "A create whose table the census scanner cannot resolve (a parameter, a local or a member access of no declaring type) "
            + "is invisible to the child census and the task 061 registry scan. Name its table with a literal or a findable "
            + "Type.Const, or list the file as an OwnerSeam (with its owner guard) or an UnscannedWriter (it must call the "
            + "resolver):\n  " + string.Join("\n  ", problems));
        Assert.True(stale.Count == 0,
            "ComputedTableBaseline entries with no computed-table create left (remove them; the ratchet only shrinks): "
            + string.Join(", ", stale));
        Assert.All(ComputedTableBaseline.Values, reason => Assert.True(reason.Trim().Length >= 60, "every baseline entry carries its reason"));
    }

    [Fact(DisplayName = "Task 014: controls — a member access is computed, not an unrelated const; a named file passes")]
    public void ComputedTableControls()
    {
        var files = new Dictionary<string, string>
        {
            ["Decisions.cs"] = SourceScan.CodeText(new[]
            {
                "public sealed class DecisionStore", "{", "    private const string Table = \"sprk_todo\";",
                "    public Entity Make() => new Entity(Table);", "}",
            }),
            ["BulkWriter.cs"] = SourceScan.CodeText(new[]
            {
                "public sealed class BulkWriter", "{",
                "    private static Entity Build(RunContext run) { var row = new Entity(run.Request.Table); return row; }", "}",
            }),
            ["Generic.cs"] = SourceScan.CodeText(new[]
            {
                "public sealed class Generic", "{",
                "    public Task CreateAsync(string entityName) { var e = new Entity(entityName); return _svc.CreateAsync(e); }", "}",
            }),
        };

        // The member access no longer reads as the other file's `Table` const: only Decisions.cs's bare const counts.
        var sites = ScanSites(files);
        Assert.Single(sites[("Decisions.cs", "sprk_todo")]);
        Assert.False(sites.ContainsKey(("BulkWriter.cs", "sprk_todo")));

        // Must fire: two computed-table files, neither named.
        Assert.Equal(new[] { "BulkWriter.cs line 3", "Generic.cs line 3" },
            ComputedTableProblems(files, new HashSet<string>(StringComparer.Ordinal)));

        // Must not fire: both named; the literal-table file is never a problem.
        Assert.Empty(ComputedTableProblems(files, new HashSet<string>(StringComparer.Ordinal) { "BulkWriter.cs", "Generic.cs" }));

        // A partial-class part is named through its main file; a different type's file is not.
        var parts = new Dictionary<string, string>
        {
            ["Generic.Mapping.cs"] = files["Generic.cs"],
            ["GenericOther.cs"] = files["Generic.cs"],
        };
        Assert.Equal(new[] { "GenericOther.cs line 3" },
            ComputedTableProblems(parts, new HashSet<string>(StringComparer.Ordinal) { "Generic.cs" }));

        // Out of scope (known limit): a Web API POST to a computed URL is not an entity-table create.
        var post = new Dictionary<string, string>
        {
            ["Probe.cs"] = SourceScan.CodeText(new[]
            {
                "public sealed class Probe", "{",
                "    public Task RunAsync(string relativeUri) => _client.PostAsJsonAsync(relativeUri, body, ct);", "}",
            }),
        };
        Assert.Empty(ComputedTableProblems(post, new HashSet<string>(StringComparer.Ordinal)));
    }

    /// <summary><c>X.Part.cs</c> → <c>X.cs</c> (a part of a partial class); any other name is returned unchanged.</summary>
    private static string MainFileOfPartial(string fileName)
    {
        var segments = fileName.Split('.');
        return segments.Length > 2 ? segments[0] + ".cs" : fileName;
    }

    private static List<string> ComputedTableProblems(IReadOnlyDictionary<string, string> files, IReadOnlySet<string> named)
    {
        var computed = new List<(string File, int Index)>();
        ScanSiteIndexes(files, computed: computed);
        return computed
            .Where(c => !named.Contains(c.File) && !named.Contains(MainFileOfPartial(c.File)))
            .Select(c => $"{c.File} line {SourceScan.LineOf(files[c.File], c.Index)}")
            .Distinct()
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
    }

    [Fact(DisplayName = "Task 146 b2: negative control — a create-by-upsert or a fresh-id construction is a create; an update is not")]
    public void Detector_NegativeControl_UpsertAndFreshIdCreates()
    {
        // The verifier's AC10 seed (a): an owner-less create-by-upsert of sprk_todo was invisible to the census.
        var code = SourceScan.CodeText(new[]
        {
            "internal sealed class Seeded",
            "{",
            "    private const string TodoEntity = \"sprk_todo\";",
            "    private async Task A() { await _f.UpdateRecordFieldsAsync(\"sprk_todo\", Guid.NewGuid(), fields, ct); }",
            "    private async Task B() { var id = Guid.NewGuid(); await _f.UpdateRecordFieldsAsync(TodoEntity, id, fields, ct); }",
            "    private async Task C() { var key = GenerateDeterministicId(m, t); await _f.UpdateRecordFieldsAsync(TodoEntity, key, fields, ct); }",
            "    private async Task D() { var row = new Entity(\"sprk_todo\", Guid.NewGuid()); await _s.UpsertAsync(row, ct); }",
            "    private async Task E(Guid existing) { await _f.UpdateRecordFieldsAsync(\"sprk_todo\", existing, fields, ct); }",
            "    private void F(Guid existing) { var update = new Entity(\"sprk_todo\", existing); }",
            "}",
        });

        var sites = ScanSites(new Dictionary<string, string> { ["Seeded.cs"] = code });

        Assert.Equal(4, sites[("Seeded.cs", "sprk_todo")].Count); // A, B, C, D — never the updates E and F
    }

    [Fact(DisplayName = "Task 146 b2-r1: negative control — a create naming its table through LogicalName is a create; an update is not")]
    public void Detector_NegativeControl_LogicalNameCreates()
    {
        // The verifier's b2 item 6 seed: `new Entity { LogicalName = "sprk_todo" }` + CreateAsync — an owner-less app-only
        // create of a listed table — was invisible to the census.
        var code = SourceScan.CodeText(new[]
        {
            "internal sealed class Seeded",
            "{",
            "    private const string TodoEntity = \"sprk_todo\";",
            "    private async Task A() { var row = new Entity { LogicalName = \"sprk_todo\" }; await _s.CreateAsync(row, ct); }",
            "    private async Task B() { await _s.CreateAsync(new Entity() { LogicalName = TodoEntity, [\"sprk_name\"] = \"x\" }, ct); }",
            "    private async Task C() { var row = new Entity(); row.LogicalName = \"sprk_todo\"; await _s.CreateAsync(row, ct); }",
            "    private async Task D(Guid existing) { await _s.UpdateAsync(new Entity { LogicalName = \"sprk_todo\", Id = existing }, ct); }",
            "    private async Task E() { var row = new Entity { LogicalName = \"sprk_todo\", Id = Guid.NewGuid() }; await _s.UpsertAsync(row, ct); }",
            "    private void F() { var request = new RetrieveEntityRequest { LogicalName = \"sprk_todo\" }; }",
            "    private async Task G(RecordOwnerResolution owner) { var row = new Entity { LogicalName = \"sprk_todo\", [\"sprk_regarding\"] = new EntityReference { LogicalName = \"sprk_matter\", Id = m } }; owner.ApplyTo(row); await _s.CreateAsync(row, ct); }",
            "    private void H(Guid existing) { var row = new Entity(); row.LogicalName = \"sprk_todo\"; row.Id = existing; }",
            "    private async Task I(Guid team) { var row = new Entity(); row.LogicalName = \"sprk_todo\"; row.SetAttributeValue(\"ownerid\", new EntityReference(\"team\", team)); await _s.CreateAsync(row, ct); }",
            "}",
        });
        var files = new Dictionary<string, string> { ["Seeded.cs"] = code };

        var sites = ScanSites(files);

        Assert.Equal(new[] { 4, 5, 6, 8, 10, 12 }, sites[("Seeded.cs", "sprk_todo")].OrderBy(l => l)); // A B C E G I
        Assert.False(sites.ContainsKey(("Seeded.cs", "sprk_matter")));                                 // the nested reference

        // As Routed sites: A, B, C and E write no owner on their row; G (ApplyTo) and I (SetAttributeValue) do.
        var problems = SiteOwnerProblems(code, "Seeded.cs", "sprk_todo", ScanSiteIndexes(files)[("Seeded.cs", "sprk_todo")]).ToList();
        Assert.Equal(4, problems.Count);
        Assert.DoesNotContain(problems, p => p.Contains("Seeded.cs:10", StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => p.Contains("Seeded.cs:12", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Task 146 b2-r2: negative control — a row given a caller-chosen id and handed to a create is a create; an update is not")]
    public void Detector_NegativeControl_CallerChosenIdCreates()
    {
        // The verifier's b2-r1 item 5 seed 4: `new Entity(EntityTodo, seededId)` / `new Entity { LogicalName = EntityTodo,
        // Id = seededId }` passed to CreateAsync were read as updates — but Dataverse creates with a supplied id.
        var code = SourceScan.CodeText(new[]
        {
            "internal sealed class Seeded",
            "{",
            "    private const string TodoEntity = \"sprk_todo\";",
            "    private async Task A(Guid seeded) { var row = new Entity(TodoEntity, seeded); row[\"sprk_name\"] = \"x\"; await _s.CreateAsync(row, ct); }",
            "    private async Task B(Guid seeded) { await _s.CreateAsync(new Entity { LogicalName = TodoEntity, Id = seeded }, ct); }",
            "    private async Task C(Guid seeded) { var row = new Entity(); row.LogicalName = \"sprk_todo\"; row.Id = seeded; await _s.CreateAsync(row, ct); }",
            "    private async Task D(Guid seeded) { await _svc.ExecuteAsync(new CreateRequest { Target = new Entity(\"sprk_todo\", seeded) }, ct); }",
            "    private void E(Guid seeded) { var row = new Entity(\"sprk_todo\", seeded); _svc.Create(row); }",
            "    private async Task F(Guid existing) { var row = new Entity(\"sprk_todo\", existing); await _s.UpdateAsync(row, ct); }",
            "    private async Task G(Guid existing) { var row = new Entity { LogicalName = \"sprk_todo\", Id = existing }; await _s.UpsertAsync(row, ct); }",
            "    private async Task H(Guid existing) { var update = new Entity(\"sprk_todo\", existing); await _s.UpdateAsync(update, ct); var other = new Entity(\"sprk_memo\"); await _s.CreateAsync(other, ct); }",
            "    private async Task I(Guid seeded, RecordOwnerResolution owner) { var row = new Entity(TodoEntity, seeded); owner.ApplyTo(row); await _s.CreateAsync(row, ct); }",
            "    private async Task J(Request request) { var row = new Entity(TodoEntity, request!.RecordId); await _s.CreateAsync(row, ct); }",
            "}",
        });
        var files = new Dictionary<string, string> { ["Seeded.cs"] = code };

        var sites = ScanSites(files);

        // A-E, I and J (a member-access id); never the update F, the upsert G (KNOWN LIMITS) or H's update beside another
        // row's create.
        Assert.Equal(new[] { 4, 5, 6, 7, 8, 12, 13 }, sites[("Seeded.cs", "sprk_todo")].OrderBy(l => l));
        Assert.Equal(new[] { 11 }, sites[("Seeded.cs", "sprk_memo")]);

        // As Routed sites: A-E and J write no owner on their row; I (ApplyTo) does.
        var problems = SiteOwnerProblems(code, "Seeded.cs", "sprk_todo", ScanSiteIndexes(files)[("Seeded.cs", "sprk_todo")]).ToList();
        Assert.Equal(6, problems.Count);
        Assert.DoesNotContain(problems, p => p.Contains("Seeded.cs:12", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "uac-r2 F3: negative control — a row given a computed (call) id and handed to a create is a create; an update is not")]
    public void Detector_NegativeControl_ComputedIdCreates()
    {
        // RuleSetService's edit-path version: `new Entity(VersionEntity, VersionIdFor(policyId, number))` handed to CreateAsync.
        // The id was matched as an identifier only, so a call id was not counted although census item 4 says it is.
        var code = SourceScan.CodeText(new[]
        {
            "internal sealed class Computed",
            "{",
            "    private const string VersionEntity = \"sprk_policyversion\";",
            "    private async Task A(Guid policyId, int number) { var row = new Entity(VersionEntity, IdFor(policyId, number)); row[\"sprk_name\"] = \"x\"; await _s.CreateAsync(row, ct); }",
            "    private async Task B(Guid policyId, int number) { await _s.CreateAsync(new Entity(VersionEntity, IdFor(policyId, number)), ct); }",
            "    private async Task C(Guid policyId, int number) { var row = new Entity(VersionEntity, IdFor(policyId, number)); await _s.UpdateAsync(row, ct); }",
            "    private async Task D(Guid policyId, int number) { var row = new Entity(VersionEntity, IdFor(policyId, number)); Log(row); }",
            "}",
        });
        var files = new Dictionary<string, string> { ["Computed.cs"] = code };

        var sites = ScanSites(files);

        // A (through a variable) and B (inline) are creates; the update C and the row that is only logged (D) are not.
        Assert.Equal(new[] { 4, 5 }, sites[("Computed.cs", "sprk_policyversion")].OrderBy(l => l));
    }

    [Fact(DisplayName = "Task 146 b2: negative control — Add(...) and initializer owner writes are found; a list of column names is not")]
    public void OwnerWriteDetector_NegativeControl_AddAndInitializerForms()
    {
        // The verifier's AC10 seeds (b) and (c), plus the shapes that are NOT owner writes.
        var code = SourceScan.CodeText(new[]
        {
            "internal sealed class Seeded",
            "{",
            "    private void AttributesAdd(Entity row, Guid t) { row.Attributes.Add(\"ownerid\", new EntityReference(\"team\", t)); }",
            "    private void DictionaryAdd(Dictionary<string, object> f, Guid t) { f.Add(\"ownerid@odata.bind\", $\"/teams({t})\"); }",
            "    private Dictionary<string, object> Initializer(Guid t) => new() { { \"ownerid\", new EntityReference(\"team\", t) } };",
            "    private static readonly HashSet<string> ServerColumns = new() { \"ownerid\", \"owninguser\", \"createdby\" };",
            "    private void ColumnList(List<string> c) { c.Add(\"ownerid\"); }",
            // b2-r1 (verifier b2 item 6): the SDK's SetAttributeValue — an owner write; one on another column is not.
            "    private void SetOwner(Entity row, Guid t) { row.SetAttributeValue(\"ownerid\", new EntityReference(\"team\", t)); }",
            "    private void SetPaging(XElement root, string c) { root.SetAttributeValue(\"paging-cookie\", c); }",
            "}",
        });

        var sites = ScanOwnerWrites(new Dictionary<string, string> { ["Seeded.cs"] = code });

        Assert.Equal(4, sites.Count);
        Assert.Contains(("Seeded.cs", "AttributesAdd"), sites.Keys);
        Assert.Contains(("Seeded.cs", "DictionaryAdd"), sites.Keys);
        Assert.Contains(("Seeded.cs", "Initializer"), sites.Keys);
        Assert.Contains(("Seeded.cs", "SetOwner"), sites.Keys);
    }

    [Fact(DisplayName = "Task 146 b2-r2: negative control — an interpolated or verbatim owner key is an owner write; another column is not")]
    public void OwnerWriteDetector_NegativeControl_PrefixedKeyLiterals()
    {
        // The verifier's b2-r1 item 5 seed 1: `entity[$"ownerid"] = …` and `entity[@"ownerid"] = …` passed every census test.
        var code = SourceScan.CodeText(new[]
        {
            "internal sealed class Seeded",
            "{",
            "    private const string VerbatimKey = @\"ownerid\";",
            "    private void Interpolated(Entity row, Guid t) { row[$\"ownerid\"] = new EntityReference(\"team\", t); }",
            "    private void Verbatim(Entity row, Guid t) { row[@\"ownerid\"] = new EntityReference(\"team\", t); }",
            "    private void VerbatimInterpolatedBind(Dictionary<string, object> f, Guid t) { f.Add($@\"ownerid@odata.bind\", $\"/teams({t})\"); }",
            "    private void ThroughVerbatimConst(Entity row, Guid t) { row.SetAttributeValue(VerbatimKey, new EntityReference(\"team\", t)); }",
            "    private void OtherColumns(Entity row, string v) { row[$\"owneridname\"] = v; row[@\"sprk_name\"] = v; }",
            "}",
        });

        var sites = ScanOwnerWrites(new Dictionary<string, string> { ["Seeded.cs"] = code });

        Assert.Equal(4, sites.Count);
        Assert.Contains(("Seeded.cs", "Interpolated"), sites.Keys);
        Assert.Contains(("Seeded.cs", "Verbatim"), sites.Keys);
        Assert.Contains(("Seeded.cs", "VerbatimInterpolatedBind"), sites.Keys);
        Assert.Contains(("Seeded.cs", "ThroughVerbatimConst"), sites.Keys);
    }

    [Fact(DisplayName = "Task 146 b2: negative control — the per-site check needs an owner on an upsert's field map")]
    public void PerSiteDetector_NegativeControl_Upserts()
    {
        var code = SourceScan.CodeText(new[]
        {
            "internal sealed class Seeded",
            "{",
            "    private async Task OwnedInlineAsync(Guid team)",
            "    {",
            "        var fields = new Dictionary<string, object?> { [\"sprk_name\"] = \"x\", [\"ownerid@odata.bind\"] = $\"/teams({team})\" };",
            "        await _f.UpdateRecordFieldsAsync(\"sprk_todo\", Guid.NewGuid(), fields, ct);",
            "    }",
            "    private async Task OwnedByBuilderAsync(Guid team)",
            "    {",
            "        var fields = BuildFields(team);",
            "        await _f.UpdateRecordFieldsAsync(\"sprk_todo\", Guid.NewGuid(), fields, ct);",
            "    }",
            "    private static Dictionary<string, object?> BuildFields(Guid team)",
            "    {",
            "        var f = new Dictionary<string, object?>();",
            "        f[\"ownerid@odata.bind\"] = $\"/teams({team})\";",
            "        return f;",
            "    }",
            "    private async Task OwnerlessAsync()",
            "    {",
            "        var fields = new Dictionary<string, object?> { [\"sprk_name\"] = \"x\" };",
            "        await _f.UpdateRecordFieldsAsync(\"sprk_todo\", Guid.NewGuid(), fields, ct);",
            "    }",
            "}",
        });
        var files = new Dictionary<string, string> { ["Seeded.cs"] = code };

        var sites = ScanSiteIndexes(files)[("Seeded.cs", "sprk_todo")];
        var problems = SiteOwnerProblems(code, "Seeded.cs", "sprk_todo", sites).ToList();

        Assert.Equal(3, sites.Count);
        Assert.Contains(problems, p => p.Contains("Seeded.cs:22", StringComparison.Ordinal));
        Assert.Single(problems);
    }

    /// <summary>
    /// Task 146 b2 (AC14 in code): every table whose rows the server can hand the Secure team is in the ONE codified
    /// Secure Record Owner role set (<c>config/secure-record-owner-role.json</c>) — otherwise Dataverse refuses the owner
    /// ("Read Privilege Check For Owner failed"). The tables are the resolver's child set
    /// (<c>RecordOwnershipResolver.IsReparentableChild</c>: the chat tools and every re-file) and every Routed or Seam create
    /// in the census (content rows owned like their secure parent), and the external-access grant table (UAC task 099b, D-11:
    /// a grant on a secure root is created owned by the Secure team, and <c>SecureChildReconciler</c> moves a root's grant
    /// rows to it on Make Secure — review round 3, F4).
    /// </summary>
    [Fact(DisplayName = "Task 146 b2: the codified Secure Record Owner role set covers every table the server can hand the Secure team")]
    public void CodifiedSecureOwnerRoleSet_CoversEveryTableTheServerCanHandTheSecureTeam()
    {
        var missing = MissingFromCodifiedSecureOwnerRoleSet(SourceScan.ReadText(SecureOwnerRoleConfigPath));
        Assert.True(
            missing.Count == 0,
            "Tables the server can make the Secure Record team own, missing from config/secure-record-owner-role.json — "
            + "add each through the file's howToExtend procedure (refusal first), then the live role per task 145's "
            + "procedure: " + string.Join(", ", missing));
    }

    [Fact(DisplayName = "UAC 099b r3 F4: negative control — removing the grant table from the role config fails the guard")]
    public void RemovingTheGrantTableFromTheRoleConfig_FailsTheGuard()
    {
        var config = System.Text.Json.Nodes.JsonNode.Parse(SourceScan.ReadText(SecureOwnerRoleConfigPath))!;
        var tables = config["tables"]!.AsArray();
        tables.Remove(tables.Single(t => (string?)t!["logicalName"] == Sprk.Bff.Api.Services.Access.SecureChildReconciler.GrantTable));

        Assert.Equal(
            new[] { Sprk.Bff.Api.Services.Access.SecureChildReconciler.GrantTable },
            MissingFromCodifiedSecureOwnerRoleSet(config.ToJsonString()));
    }

    private static string SecureOwnerRoleConfigPath => Path.Combine(SourceScan.RepoRoot, "config", "secure-record-owner-role.json");

    /// <summary>Every table the server can hand the Secure team that the role config <paramref name="json"/> does not list.</summary>
    private static List<string> MissingFromCodifiedSecureOwnerRoleSet(string json)
    {
        using var config = System.Text.Json.JsonDocument.Parse(json);
        var codified = config.RootElement.GetProperty("tables").EnumerateArray()
            .Select(t => t.GetProperty("logicalName").GetString()!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var required = Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver.OwnershipParentEntities
            .Where(Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver.IsReparentableChild)
            .Concat(Census.Where(e => e.Disposition is Disposition.Routed or Disposition.Seam).Select(e => e.Table))
            .Append(Sprk.Bff.Api.Services.Access.SecureChildReconciler.GrantTable)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return required.Where(t => !codified.Contains(t)).OrderBy(t => t, StringComparer.Ordinal).ToList();
    }

    // =============================================================================================
    // THE PERSON WHO ASKED (task 146 c1-r1, owner round 13 item 9, 2026-10-03, BINDING)
    // ---------------------------------------------------------------------------------------------
    // "Children the BFF creates as the application record the person who asked: sprk_createdbyperson is added to the
    // child tables ... and stamped by every app-create writer, so F3's 'or the creator' branch works for them."
    // (1) Every child table a census create writes carries the column (RecordCreatorPerson.StampedChildTables — the same
    //     list the schema script creates, ChildRecordCreatorPersonSchemaAgreementTests), and the set stays inside the
    //     codified Secure Record Owner role set (the child tables this task governs).
    // (2) Every app-create writer that acts for a person names that person in the member that creates (or decides the
    //     owner of) the row. The writers that act for NOBODY are listed apart, each with its reason, so the boundary is
    //     reviewed, not assumed. Behaviour tests pin the stamp for every family a harness can drive
    //     (SecureChildOwnership*Tests, OfficeRecordOwnershipTests, EventEndpointsMembershipPublishingTests); this list
    //     also pins the members no harness drives (the upload worker, the checkout file version, the shared seams).
    // =============================================================================================

    /// <summary>One app-create writer that acts for a person: the member that must name them.</summary>
    private sealed record PersonBearingWriter(string File, string Member, string Person);

    private static readonly IReadOnlyList<PersonBearingWriter> PersonBearingWriters = new[]
    {
        // Field-mapping task 017 (2d-5): OwnedChildWrite.cs's CreateAsync (the chat caller) was deleted; the chat creates and
        // email.draft name their caller through RecordCreationService.DecideOwnerAsync (next).
        new PersonBearingWriter("RecordCreationService.cs", "DecideOwnerAsync", "task 013: the caller (WhoAmI) or the system principal's RequestedBy"),
        new PersonBearingWriter("DataverseDocumentsEndpoints.cs", "CreateDocumentAsync", "POST /api/v1/documents caller (oid)"),
        new PersonBearingWriter("InvoiceSubmissionService.cs", "DecideAsync",
            "the submitter of an invoice (ebilling-r1 task 044; the one decision both SubmitAsync and 050a's SubmitExistingDocumentAsync "
            + "call): the internal caller (oid) or a workforce SPA caller (systemuser); a CIAM contact is recorded as sprk_submitter "
            + "(task 092: an upload creates no document; the Stored File the persister creates carries the workforce submitter as its creator person, none for a contact)"),
        // Field-mapping task 031 (FR-19): POST /api/v1/events and POST /api/ai/analysis/create create their row through
        // RecordCreationService (the row above: DecideOwnerAsync names the caller via WhoAmI), so EventEndpoints.OwnershipContextFor,
        // EventEndpoints.CreateEventInDataverseAsync and AnalysisEndpoints.CreateAnalysis no longer create or decide an owner and
        // left this list. The event's creation LOG row (below, and here) still names the person whose create it records.
        new PersonBearingWriter("EventsCapability.cs", "WriteCreatedAuditLogAsync", "the caller whose create the event's creation log row records"),
        new PersonBearingWriter("EventsCapability.cs", "ResolveEventLogOwnerAsync", "the caller whose change a log row records"),
        // (ForkAnalysis left with POST /api/ai/analysis/fork, deleted by task 162 under owner round 10 item 1.)
        new PersonBearingWriter("AnalysisEndpoints.cs", "PromoteSession", "promote caller"),
        new PersonBearingWriter("AnalysisResultPersistence.cs", "StoreDocumentProfileOutputsAsync", "the user who ran the profile"),
        new PersonBearingWriter("AnalysisResultPersistence.cs", "PersistReviewMemoAsync", "the user who generated the memo"),
        new PersonBearingWriter("AnalysisOrchestrationService.cs", "ExecutePlaybookAsync", "hands the HTTP caller to the profile store"),
        new PersonBearingWriter("ReviewMemoEndpoints.cs", "GenerateReviewMemo", "hands the HTTP caller to the memo store"),
        new PersonBearingWriter("ComposeCreateOnSavePromoter.cs", "PromoteIfEphemeralAsync", "the saving user (oid)"),
        new PersonBearingWriter("DocumentCheckoutService.cs", "CreateFileVersionAsync", "the user checking the document out"),
        new PersonBearingWriter("CommunicationService.cs", "ResolveOutboundOwnerAsync", "the sender of an outbound communication"),
        new PersonBearingWriter("CommunicationService.cs", "ResolveContentOwnerAsync", "the sender / archiver of its .eml and attachment rows"),
        new PersonBearingWriter("CommunicationService.cs", "SendAsync", "shared-mailbox sender (HTTP caller)"),
        new PersonBearingWriter("CommunicationService.cs", "SendAsUserAsync", "user-mode sender (oid)"),
        new PersonBearingWriter("CommunicationService.cs", "SendMessageAsync", "message sender (HTTP caller)"),
        new PersonBearingWriter("CommunicationService.cs", "ArchiveExistingAsync", "the caller asking for an archive"),
        new PersonBearingWriter("CommunicationEndpoints.cs", "ArchiveCommunicationAsync", "hands the HTTP caller to the archive"),
        new PersonBearingWriter("EmailUploadCaptureService.cs", "CaptureWithOutcomeAsync", "the Office user who saved the email"), // task 121: the body moved
        new PersonBearingWriter("MessageAttachmentMaterializer.cs", "MaterializeAsync", "the message's sender, when the caller knows them"),
        new PersonBearingWriter("ThreadResolver.cs", "CreateRecordThreadAsync", "the caller creating a record thread"),
        new PersonBearingWriter("CommunicationProposalApplyService.cs", "ResolveAuditRowOwnerAsync", "the confirming user"),
        new PersonBearingWriter("SubmitAsRequestAccept.cs", "ResolveAuditOwnerAsync", "the accepting user"),
        new PersonBearingWriter("CommunicationCreateTaskApplyService.cs", "ResolveAuditRowOwnerAsync", "the confirming user"),
        new PersonBearingWriter("CommunicationCreateTaskApplyService.cs", "ApplyAsync", "the confirming user, on the task it creates"),
        new PersonBearingWriter("TaskActionCore.cs", "CreateAsync", "the person who asked for the task (RequestedBySystemUserId)"),
        new PersonBearingWriter("ActionSeam.cs", "CreateTaskAsync", "hands RequestedBySystemUserId to the task core"),
        // ebilling-r1 task 095: SaveAsync's body moved, unchanged in this respect, to SaveCoreAsync (shared with the from-email submission's
        // in-process save, IOfficeSubmissionEmailSave); SaveAsync is now a one-line delegation.
        new PersonBearingWriter("OfficeService.cs", "SaveCoreAsync", "the Office user saving a document (carried to the worker)"),
        // (OfficeService.cs.QuickCreateAsync no longer writes a row itself: ebilling-r1 task 096 deleted the invoice leg.)
        // (OfficeService.ResolveTodoOwnerTeamAsync was deleted by field-mapping task 030a: the Office To Do is created through
        // RecordCreationService, whose DecideOwnerAsync names the caller via WhoAmI.)
        new PersonBearingWriter("OfficeDocumentPersistence.cs", "CreateDocumentWithSpePointersAsync", "the saving user, on the document"),
        new PersonBearingWriter("OfficeJobQueue.cs", "QueueUploadFinalizationAsync", "carries the saving user to the worker"),
        new PersonBearingWriter("UploadFinalizationWorker.cs", "CreateDocumentRecordAsync", "the carried saving user"),
        new PersonBearingWriter("UploadFinalizationWorker.cs", "CreateEmailArtifactAsync", "the carried saving user"),
        new PersonBearingWriter("UploadFinalizationWorker.cs", "CreateAttachmentArtifactAsync", "the carried saving user"),
        new PersonBearingWriter("UploadFinalizationWorker.cs", "ProcessSingleAttachmentAsync", "the carried saving user"),
        new PersonBearingWriter("FinanceEndpoints.cs", "ConfirmInvoiceReview",
            "hands the HTTP caller to the confirm's submission (ebilling-r1 050a: InvoiceReviewService passes its oid to the intake)"),
        new PersonBearingWriter("InvoiceSubmissionPersister.cs", "PersistCoreAsync", "the submitter the submission recorded at intake, stamped on the invoice, lines and approval (ebilling-r1 D-130 3; task 094: PersistAsync wraps it to delete a staged copy no commit wrote)"),
        new PersonBearingWriter("UpdateRecordActionCore.cs", "UpdateAsync", "the impersonated user, for F3 (owner round 13 item 8)"),
        new PersonBearingWriter("DataverseUpdateHandler.cs", "UpdateAsync", "the impersonated user, for F3 (#2257)"),
        new PersonBearingWriter("DecisionActionExecutors.cs", "PlanAsync", "the caller whose decision commit revises the budget (ontology task 147, #1777)"),
        new PersonBearingWriter("DecisionRecordWriter.cs", "OwnershipContextOf", "the deciding user (ConfirmedByUserId) of the Decision Record (ontology task 142, #1783); none for a communications-gate decision (task 042: Guid.Empty, no person), a condition-cleared closure (task 153: the nightly job asks for nobody), or a standing-instruction renewal decision (IP task 064a: nobody asked; W5's standing path, ConfirmedByUserId Guid.Empty, no requester)"),
        new PersonBearingWriter("SignalWriter.cs", "OwnershipContextOf", "the person who asked for the Signal (SignalWriteRequest.RequestedBy; null for every job-raised Signal) (ontology task 143, #1783)"),
        new PersonBearingWriter("DataverseServiceClientImpl.cs", "CreateDocumentAsync", "seam: writes CreatedByPersonId"),
        new PersonBearingWriter("DataverseServiceClientImpl.cs", "BuildAnalysisForCreateAsync", "seam: writes CreatedByPersonId"),
        new PersonBearingWriter("DataverseServiceClientImpl.cs", "BuildAnalysisOutputForCreate", "seam: writes CreatedByPersonId"),
        new PersonBearingWriter("DataverseServiceClientImpl.cs", "CreateEmailArtifactAsync", "seam: maps CreatedByPersonId"),
        // R3 task 030 (FR-25): the external portal stamps its resolved principal (systemuser -> sprk_createdbyperson, contact -> sprk_createdbycontact).
        new PersonBearingWriter("ExternalDataService.cs", "StampCreator", "the resolved external principal"),
        // R3 task 034 (FR-11): the external thread post stamps its resolved author (StampCreator) on the sprk_communication it creates.
        new PersonBearingWriter("CommunicationService.cs", "PostToRecordThreadAsync", "the external-plane author (StampCreator)"),
        new PersonBearingWriter("DataverseServiceClientImpl.cs", "CreateAttachmentArtifactAsync", "seam: maps CreatedByPersonId"),
        new PersonBearingWriter("DataverseWebApiService.cs", "CreateEventLogAsync", "seam: binds createdByPersonId"),
        // ebilling-r1 task 081 (procedure model 13, O-23): the calling admin creates Procedures, their versions and the copied policy
        // versions, and RuleSetService's uploads and drafts. Two questions: a Procedure's or its version's
        // (ProcedureService.OwnerQuestionOf, ISS-080) and a hard-deny row's (a rule set, a policy, a version; EB-D-168a). Each
        // names the caller (RequestedBy), which ApplyTo stamps.
        new PersonBearingWriter("ProcedureService.cs", "OwnerQuestionOf", "the calling admin (oid) of a Procedure or Procedure Version create"),
        new PersonBearingWriter("RuleSetService.cs", "ContentOwnerContext", "the calling admin (oid) of a rule set, policy or policy version create"),
        // ebilling-r1 task 086: every Stored File records the person who asked (none for a job or a contact uploader, model 5.2 K6).
        new PersonBearingWriter("StoredFileService.cs", "StageCreateFlipAsync", "the caller (or the app create's requestedBy) as RequestedBy of the file's owner"),
        // spaarke-rules-engine-r1 Q-700-1: an Official rules release's files and row record the approving administrator (RequestedBy).
        new PersonBearingWriter("StoredFileService.cs", "OfficialRulesReleaseQuestionOf", "the approving administrator (requestedBy) of an Official rules release file"),
        new PersonBearingWriter("ReleaseImporter.cs", "OwnerQuestionOf", "the approving administrator (oid) of an Official rules release row"),
        // spaarke-rules-engine-r1 413a-2b (D6): a rules change set's row and report record the person who started it (RequestedBy; none for a job).
        new PersonBearingWriter("StoredFileService.cs", "RulesChangeSetQuestionOf", "the person who started a rules change set (requestedBy) of its report file"),
        new PersonBearingWriter("ChangeSetStore.cs", "OwnerQuestionOf", "the person who started a rules change set (requestedBy) of its simulation row"),
        // ebilling-r1 task 089b: an override row records the calling billing admin (the owner question's RequestedBy, which ApplyTo stamps).
        new PersonBearingWriter("ProcedureAssignmentService.cs", "AssignmentCreateAsync", "the calling billing admin (oid) of an assignment, rule Exclude or rule change"),
        // ebilling-r1 task 089c: a change rule's record-scoped set, record rule and version record the calling billing admin too.
        new PersonBearingWriter("ProcedureAssignmentService.cs", "RecordRuleSetCreateAsync", "the calling billing admin (oid) of a record's record-scoped set"),
        new PersonBearingWriter("ProcedureAssignmentService.cs", "RecordRuleCreateAsync", "the calling billing admin (oid) of a record rule"),
        new PersonBearingWriter("ProcedureAssignmentService.cs", "RecordRuleVersionCreateAsync", "the calling billing admin (oid) of a record rule's version"),
        new PersonBearingWriter("StoredFileService.cs", "BuildRow", "the person handed in (creatorPersonId), stamped with RecordCreatorPerson"),
        // spaarke-data-onboarding-r1 task 036b round 2 (uac-r2 2026-12-08): the BFF create of a stage run records the calling person in
        // sprk_createdbyperson (and sprk_initiatedby); the approval's four-eyes check (task 036c) reads it on every run of the batch.
        new PersonBearingWriter("OnboardingStageRunCreator.cs", "CreateRunAsync", "the person starting the stage (callingPerson, the systemuser of the caller)"),
        // spaarke-data-onboarding-r1 task 048: the batch create records the calling operator, resolved by the route's filter from their own token.
        new PersonBearingWriter("OnboardingBatchCreateService.cs", "CreateAsync", "the operator creating the batch (callingPerson, the systemuser of the caller)"),
    };

    /// <summary>
    /// Stamped tables that are deliberately NOT in the codified Secure Record Owner child set: they record their creator person but are not
    /// a secure record's children, so task 146's role set does not govern them. Each entry names why. Anything else in
    /// <c>StampedChildTables</c> must be a codified child.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> StampedOutsideCodifiedChildren =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_procedure"] = "ebilling-r1 task 081: a Procedure is a billing document filed under no record (model 5.1: owned by the "
                + "admin's business-unit team, no parents); it records the admin who created it (model 13, O-23)",
            ["sprk_procedureversion"] = "ebilling-r1 task 081: a version of a Procedure, owned and recorded as the Procedure is",
            ["sprk_importbatch"] = "spaarke-data-onboarding-r1 task 048: an import batch is a non-secure core owned by the configured approver "
                + "team (owner D-ON-24), filed under no record; it records the operator who created it",
            // ebilling-r1 task 089a: sprk_ruleset and sprk_procedureassignment left this list; they are codified secure children now.
        };

    private static List<string> StampedOutsideCodified(
        IEnumerable<string> stamped, IReadOnlySet<string> codifiedChildren, IReadOnlyDictionary<string, string> exempt) =>
        stamped.Where(t => !codifiedChildren.Contains(t) && !exempt.ContainsKey(t)).OrderBy(t => t, StringComparer.Ordinal).ToList();

    [Fact(DisplayName = "Task 081: controls — a stamped table outside the codified set is reported unless it is a listed exemption")]
    public void StampedOutsideCodified_Controls()
    {
        var codified = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sprk_todo" };
        var exempt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["sprk_procedure"] = "reason" };

        // Must fire: a stamped table that is neither codified nor exempt.
        Assert.Equal(new[] { "sprk_newtable" }, StampedOutsideCodified(new[] { "sprk_todo", "sprk_procedure", "sprk_newtable" }, codified, exempt));

        // Must not fire: codified or exempt tables only.
        Assert.Empty(StampedOutsideCodified(new[] { "sprk_todo", "sprk_procedure" }, codified, exempt));

        // Every exemption names a reason and is actually stamped (a stale entry is reported by the test below too).
        Assert.All(StampedOutsideCodifiedChildren, e => Assert.False(string.IsNullOrWhiteSpace(e.Value)));
    }

    /// <summary>
    /// The census writers that act for NOBODY, and so record no person — reviewed, not assumed (each reason names why no
    /// person asked). A writer moved from here to <see cref="PersonBearingWriters"/> must start naming its person.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> PersonLessWriters = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["RunRecorder.cs"] = "rules evaluation run record (task 401): written by the rules.evaluate job for the engine; no person started the chain",
        ["RunRecorder.CloseChoice.cs"] = "record of a close with a list (task 408b-2): the engine's own row; the person who closed is in its document and in the Task's provenance",
        ["RunRecorder.Candidate.cs"] = "register entry of a docket candidate (task 500b): written by the candidate store for the engine; no person started the chain. The tries of finishing a close (task 405as): written by a job; ids, a code, the number of tries and one value of the close, no person. Who closed is in the Task's provenance",
        ["DurableRunStore.cs"] = "a workflow's run over documents (task 063h): the engine's own row. Who started it is in the run's state, which the runner reads, and not in a column of the row",
        ["IncomingCommunicationProcessor.cs"] = "inbound mail: nobody in the organisation asked for it (the sender is outside it)",
        ["CommunicationParticipantIndexer.cs"] = "derived index rows of a communication: system work",
        ["CommunicationEnrichmentService.cs"] = "background enrichment and its review logs: system work",
        ["TodoGenerationService.cs"] = "scheduled to-do generation: system work",
        ["DataverseObservationMirror.cs"] = "insight observation mirror: system work",
        ["DirectThreadAccessService.cs"] = "Direct thread (E2): owned by the caller themselves, never filed under a record",
        ["IpRenewalPeriodWriter.cs"] = "scheduled renewal periods: nobody asked (the rules engine's W3 output, app-only, no principal; "
            + "spaarke-ip-module-r1 task 063, uac-r2 condition f)",
        ["IpRenewalCompletionIntake.cs"] = "a renewal period IP recorded (rules engine task 405b): closes that period's engine Tasks and records its completion "
            + "Action as the system; the payload's actor kind names nobody, so no person is recorded",
        ["SignalReevaluationJob.cs"] = "job-raised Signals (the nightly pass and the event triggers, through the same evaluate-plan-write path): "
            + "nobody asked, so SignalWriteRequest.RequestedBy is null (ontology task 143)",
        ["ImportBatchStageRuns.cs"] = "the onboarding job's side of a stage run (find the queued run, adopt it, complete it): the job acts for "
            + "nobody and writes no person column. The run's person is stamped by the BFF's OnboardingStageRunCreator at create "
            + "(spaarke-data-onboarding-r1 task 036b round 2, uac-r2 2026-12-08)",
    };

    private static readonly Regex PersonToken = new(
        @"\b(?:RequestedBy|requestedBy|RequestedBySystemUserId|RecordRequester|CreatedByPerson|CreatedByPersonId|createdByPersonId|createdByPerson|StampCreatorOn|RecordCreatorPerson|RecordCreatorPersonColumn|SecureExitCaller|StampCreator|EnsureCanStampCreator)\b",
        RegexOptions.Compiled);

    /// <summary>
    /// The created tables without the creator-person column. No table is exempt: task 182 carried one reasoned exemption
    /// (<c>sprk_budgetrevision</c>, #1777) until ontology task 147 made <c>ReviseBudgetExecutor</c> pass <c>RequestedBy</c>
    /// and added the table to <c>RecordCreatorPerson.StampedChildTables</c>; a table that gains a gap needs the column, not a waiver.
    /// </summary>
    private static List<string> MissingCreatorPersonColumn(IReadOnlySet<string> created, IReadOnlySet<string> stamped) =>
        created
            .Where(t => !stamped.Contains(t))
            .OrderBy(t => t, StringComparer.Ordinal)
            .ToList();

    [Fact(DisplayName = "Task 147: negative control — a created table without the creator-person column is reported, with no exemption for any table")]
    public void CreatorPersonColumn_NegativeControl()
    {
        var created = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sprk_budgetrevision", "sprk_todo", "sprk_newchild" };

        // A table the stamped set lacks is reported, including the former exemption's table: nothing is waived.
        Assert.Equal(new[] { "sprk_budgetrevision", "sprk_newchild" },
            MissingCreatorPersonColumn(created, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sprk_todo" }));

        // A table that carries the column is not reported.
        Assert.Empty(MissingCreatorPersonColumn(created,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sprk_budgetrevision", "sprk_todo", "sprk_newchild" }));

        // The real stamped set carries the budget revision (ontology task 147), the Decision Record (task 142) and the Signal
        // (task 143), so none is reported.
        Assert.Contains("sprk_budgetrevision", Sprk.Bff.Api.Services.Dataverse.RecordCreatorPerson.StampedChildTables);
        Assert.Contains("sprk_decisionrecord", Sprk.Bff.Api.Services.Dataverse.RecordCreatorPerson.StampedChildTables);
        Assert.Contains("sprk_signal", Sprk.Bff.Api.Services.Dataverse.RecordCreatorPerson.StampedChildTables);
    }

    [Fact(DisplayName = "Task 146 c1-r1: every child table a census create writes carries the creator-person column, inside the codified set")]
    public void EveryChildTableTheServerCreatesCarriesTheCreatorPersonColumn()
    {
        var stamped = Sprk.Bff.Api.Services.Dataverse.RecordCreatorPerson.StampedChildTables;
        var created = Census.Where(e => e.Disposition is Disposition.Routed or Disposition.Seam).Select(e => e.Table)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = MissingCreatorPersonColumn(created, stamped);
        Assert.True(missing.Count == 0,
            "Child tables the server creates app-only, without the creator-person column in RecordCreatorPerson."
            + "StampedChildTables (and scripts/Set-ChildRecordCreatorPersonSchema.ps1): " + string.Join(", ", missing));

        using var config = System.Text.Json.JsonDocument.Parse(
            SourceScan.ReadText(Path.Combine(SourceScan.RepoRoot, "config", "secure-record-owner-role.json")));
        var codifiedChildren = config.RootElement.GetProperty("tables").EnumerateArray()
            .Where(t => t.GetProperty("kind").GetString() == "child")
            .Select(t => t.GetProperty("logicalName").GetString()!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var outside = StampedOutsideCodified(stamped, codifiedChildren, StampedOutsideCodifiedChildren);
        Assert.True(outside.Count == 0,
            "Stamped child tables outside the codified Secure Record Owner child set (the tables task 146 governs): "
            + string.Join(", ", outside));

        // An exemption for a table that is no longer stamped, or that has since been codified, is stale.
        var stale = StampedOutsideCodifiedChildren.Keys.Where(t => !stamped.Contains(t) || codifiedChildren.Contains(t)).ToList();
        Assert.True(stale.Count == 0, "Stale StampedOutsideCodifiedChildren entries: " + string.Join(", ", stale));
    }

    [Fact(DisplayName = "Task 146 c1-r1: every app-create writer that acts for a person names that person")]
    public void EveryAppCreateWriterThatActsForAPersonNamesThem()
    {
        var files = ServerFiles();
        var problems = PersonCoverageProblems(files, PersonBearingWriters).ToList();
        foreach (var (file, why) in PersonLessWriters)
        {
            if (CodeOf(files, file) is null)
                problems.Add($"{file}: listed as person-less ({why}) but no such file exists — remove the stale entry");
        }

        Assert.True(problems.Count == 0,
            "App-create writers that act for a person must record them (owner round 13 item 9; task note §17):\n  "
            + string.Join("\n  ", problems));
    }

    private static IEnumerable<string> PersonCoverageProblems(
        IReadOnlyDictionary<string, string> files, IEnumerable<PersonBearingWriter> writers)
    {
        foreach (var writer in writers)
        {
            if (CodeOf(files, writer.File) is not { } code)
            {
                yield return $"{writer.File}: listed ({writer.Person}) but no such file exists";
                continue;
            }

            var regions = MemberRegions(code, writer.Member).ToList();
            if (regions.Count == 0)
            {
                yield return $"{writer.File}.{writer.Member}: listed ({writer.Person}) but no such member exists";
                continue;
            }

            if (!regions.Any(PersonToken.IsMatch))
                yield return $"{writer.File}.{writer.Member}: creates (or decides the owner of) a row for {writer.Person} without naming them";
        }
    }

    /// <summary>The text of every member named <paramref name="member"/> — from its declaration to the next one.</summary>
    private static IEnumerable<string> MemberRegions(string code, string member)
    {
        var members = MemberDeclaration.Matches(code).ToList();
        for (var i = 0; i < members.Count; i++)
        {
            if (MemberNameAt(code, members, members[i].Index) != member)
                continue;
            var end = i + 1 < members.Count ? members[i + 1].Index : code.Length;
            yield return code[members[i].Index..end];
        }
    }

    [Fact(DisplayName = "Task 146 c1-r1: negative control — the person check flags a listed writer that names nobody")]
    public void PersonCoverage_NegativeControl()
    {
        var code = SourceScan.CodeText(new[]
        {
            "internal sealed class Seeded",
            "{",
            "    private async Task<Guid> NamesThePersonAsync(RecordOwnershipContext context)",
            "    {",
            "        var owner = await _ownership.ResolveOwnerAsync(context with { RequestedBy = RecordRequester.Of(me) }, ct);",
            "        owner.ApplyTo(row);",
            "    }",
            "    private async Task<Guid> NamesNobodyAsync(RecordOwnershipContext context)",
            "    {",
            "        var owner = await _ownership.ResolveOwnerAsync(context, ct); // RequestedBy is only in a comment",
            "        owner.ApplyTo(row);",
            "    }",
            "}",
        });
        var files = new Dictionary<string, string> { ["Seeded.cs"] = code };

        var problems = PersonCoverageProblems(files, new[]
        {
            new PersonBearingWriter("Seeded.cs", "NamesThePersonAsync", "a"),
            new PersonBearingWriter("Seeded.cs", "NamesNobodyAsync", "b"),
            new PersonBearingWriter("Seeded.cs", "Missing", "c"),
        }).ToList();

        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, p => p.Contains("NamesNobodyAsync", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("Missing", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Task 146 r1: negative control — the per-site check flags the one site in a multi-site member that lost its owner")]
    public void PerSiteDetector_NegativeControl()
    {
        // The shape of the plants the file-level check missed: two creates in one member, ONE owner write.
        var code = SourceScan.CodeText(new[]
        {
            "internal sealed class Seeded",
            "{",
            "    private async Task ArchiveAsync(RecordOwnerResolution owner)",
            "    {",
            "        var attachmentDoc = new DataverseEntity(\"sprk_document\");",
            "        ApplyOwner(attachmentDoc, owner);",
            "        await _svc.CreateAsync(attachmentDoc, ct);",
            "        var emlDoc = new DataverseEntity(\"sprk_document\");",
            "        await _svc.CreateAsync(emlDoc, ct);",
            "    }",
            "    private async Task InlineAsync(RecordOwnerResolution owner)",
            "    {",
            "        await _svc.CreateAsync(new Entity(\"sprk_document\") { [\"ownerid\"] = team }, ct);",
            "        await _svc.CreateAsync(new Entity(\"sprk_document\") { [\"sprk_name\"] = \"x\" }, ct);",
            "    }",
            "    private async Task ResolvedAsync(RecordOwnerResolution owner)",
            "    {",
            "        var row = new Entity(\"sprk_document\");",
            "        owner.ApplyTo(row);",
            "        await _svc.CreateAsync(row, ct);",
            "    }",
            "}",
        });
        var files = new Dictionary<string, string> { ["Seeded.cs"] = code };

        var sites = ScanSiteIndexes(files)[("Seeded.cs", "sprk_document")];
        var problems = SiteOwnerProblems(code, "Seeded.cs", "sprk_document", sites).ToList();

        Assert.Equal(5, sites.Count);
        Assert.Equal(2, problems.Count); // the emlDoc (its member has an owner write — for the OTHER row) and the bare inline create
        Assert.Contains(problems, p => p.Contains("Seeded.cs:8", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("Seeded.cs:14", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Task 146: negative control — the scan reaches every server assembly")]
    public void Scan_ReachesEveryServerAssembly()
    {
        var scanned = SourceScan.ServerSourceFiles().Select(SourceScan.Relative).ToList();
        Assert.Contains(scanned, f => f.Contains("Spaarke.Dataverse", StringComparison.Ordinal));
        Assert.Contains(scanned, f => f.Contains("Sprk.Bff.Api", StringComparison.Ordinal));
        Assert.Contains(scanned, f => f.Contains("Spaarke.Core", StringComparison.Ordinal));
        // spaarke-data-onboarding-r1 036b review: the onboarding job is under src/server/services, inside the scan root, so a
        // sprk_processingjob create there is a census row too (OnboardingStageRunCreateBoundaryTests pins that it has none).
        Assert.Contains(scanned, f => f.Contains("Sprk.Onboarding.Job", StringComparison.Ordinal));
    }

    // =============================================================================================

    /// <summary>File name → comment-stripped code, for every server source file.</summary>
    internal static Dictionary<string, string> ServerFiles()
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in SourceScan.ServerSourceFiles())
        {
            var name = Path.GetFileName(path);
            var code = SourceScan.CodeText(SourceScan.ReadLines(path));
            // Same-named files in different folders are concatenated: the census keys on file NAME (as the
            // credential census does), and a duplicate name must not hide one file's sites behind the other's.
            files[name] = files.TryGetValue(name, out var existing) ? existing + "\n" + code : code;
        }

        return files;
    }

    private static string? CodeOf(IReadOnlyDictionary<string, string> files, string fileName)
        => files.TryGetValue(fileName, out var code) ? code : null;

    /// <summary>(file, table) → the 1-based lines of each create site.</summary>
    /// <remarks>Task 061 (field-mapping-server-write-path-r1, FR-27): <paramref name="tables"/> is the set of tables whose creates are
    /// counted; it defaults to <see cref="ChildTables"/>, so every existing caller is unchanged.</remarks>
    internal static Dictionary<(string File, string Table), List<int>> ScanSites(
        IReadOnlyDictionary<string, string> files, IReadOnlyCollection<string>? tables = null)
        => ScanSiteIndexes(files, tables).ToDictionary(
            kv => kv.Key,
            kv => kv.Value.Select(index => SourceScan.LineOf(files[kv.Key.File], index)).ToList());

    /// <summary>A member declaration line: an access modifier, then a parameter list (methods, constructors, local
    /// members with a modifier). Field initializers (<c>= new(...)</c>) are excluded by the no-<c>=</c> rule.</summary>
    private static readonly Regex MemberDeclaration = new(
        @"^[ \t]*(?:public|internal|private|protected)\b[^;=\n]*?\(",
        RegexOptions.Compiled | RegexOptions.Multiline);

    /// <summary>
    /// The owner problems of one routed file's create sites (task 146 r1): each site's row must receive an owner write in
    /// the MEMBER that builds it — the text from the member declaration before the site to the next one. When the row is
    /// assigned to a variable, the write must name THAT variable (<c>v["ownerid"] =</c>, <c>.ApplyTo(v)</c>,
    /// <c>Apply…Owner(v, …)</c>) or sit in the construction's own initializer; an inline construction falls back to any
    /// owner write in the member. Crude by design, like every <see cref="SourceScan"/> rule — proven to bite by
    /// <see cref="PerSiteDetector_NegativeControl"/>.
    /// </summary>
    private static IEnumerable<string> SiteOwnerProblems(string code, string fileName, string table, IEnumerable<int> siteIndexes)
    {
        var members = MemberDeclaration.Matches(code).Select(m => m.Index).ToList();

        string RegionAt(int index)
        {
            var start = members.LastOrDefault(i => i <= index);
            var end = members.FirstOrDefault(i => i > index);
            return code[start..(end > index ? end : code.Length)];
        }

        // `row["ownerid"]` / `fields["ownerid@odata.bind"]` — or either through a const whose value is the key.
        var ownerKey = string.Join("|", OwnerKeyConst.Matches(code)
            .Select(m => Regex.Escape(m.Groups["name"].Value))
            .Distinct()
            .Prepend(OwnerKeyLiteral));

        // Members of this file that write an owner onto their FIRST parameter — a create helper the row is handed to
        // (CommunicationEnrichmentService.CreateReviewLogAsync(entity, …) resolves and applies the owner itself).
        var ownerWritingHelpers = MemberDeclaration.Matches(code)
            .Select(m => (Match: m, Signature: Regex.Match(code[m.Index..], @"\b(?<name>\w+)\s*\(\s*(?:[\w\.<>\?]+\s+)(?<param>\w+)\s*[,)]")))
            .Where(x => x.Signature.Success
                        && WritesOwnerOn(RegionAt(x.Match.Index), x.Signature.Groups["param"].Value, ownerKey, helpers: null))
            .Select(x => x.Signature.Groups["name"].Value)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var index in siteIndexes)
        {
            var region = RegionAt(index);
            var statementEnd = code.IndexOf(';', index);
            var construction = code[index..(statementEnd < 0 ? code.Length : statementEnd)];
            var lead = code[Math.Max(0, index - 120)..index];
            var assigned = Regex.Match(lead, @"\b(?<v>[A-Za-z_]\w*)\s*=\s*$");

            // b2-r1: `e.LogicalName = "t";` — the row is `e`, named by the site itself.
            var namedRow = Regex.Match(construction, @"^(?<v>[A-Za-z_]\w*)\s*\.\s*LogicalName\s*=");
            if (namedRow.Success)
                assigned = namedRow;

            var isPost = !namedRow.Success
                         && (!construction.StartsWith("new", StringComparison.Ordinal)
                             || construction.StartsWith("new HttpRequestMessage", StringComparison.Ordinal));

            bool written;
            if (Regex.IsMatch(construction, ownerKey))
            {
                written = true; // the construction's own initializer sets the owner
            }
            else if (construction.StartsWith("UpdateRecordFieldsAsync", StringComparison.Ordinal))
            {
                // Task 146 b2: a create-by-upsert — its row is the field map (third argument), which must carry the owner:
                // in its own initializer, by a write onto it, or by the same-file builder it is assigned from.
                var open = construction.IndexOf('(');
                var arguments = SplitTopLevel(construction[(open + 1)..]).Select(a => a.Trim()).ToList();
                var fields = arguments.Count > 2 ? arguments[2] : string.Empty;
                written = Regex.IsMatch(fields, @"^[A-Za-z_]\w*$")
                    && (WritesOwnerOn(region, fields, ownerKey, ownerWritingHelpers)
                        || InitializerOrBuilderOwns(code, region, fields, ownerKey, RegionAt));
            }
            else if (isPost)
            {
                // A Web API POST: the row is a JSON payload built in the member — its owner bind must be there.
                written = OwnerWrite.IsMatch(region);
            }
            else if (assigned.Success)
            {
                var v = assigned.Groups["v"].Value;
                written = WritesOwnerOn(region, v, ownerKey, ownerWritingHelpers)
                          || BuilderCallersWriteOwner(code, region, v, ownerKey, ownerWritingHelpers, RegionAt);
            }
            else
            {
                // An inline construction cannot be named afterwards, so its owner is either in its own initializer
                // (handled above) or it is handed straight to an owner-writing call.
                written = Regex.IsMatch(lead, @"(?:\bApply\w*Owner\w*|\.ApplyTo)\s*\(\s*$");
            }

            if (!written)
                yield return $"    {fileName}:{SourceScan.LineOf(code, index)} — {table} created with no owner write on its row";
        }
    }

    /// <summary>
    /// True when the field map <paramref name="v"/> owns its row: its initializer in <paramref name="region"/> (up to the
    /// end of the statement) names an owner key, or it is assigned from a call to a same-file member that writes one.
    /// </summary>
    private static bool InitializerOrBuilderOwns(
        string code, string region, string v, string ownerKey, Func<int, string> regionAt)
    {
        var assignment = Regex.Match(region, $@"\b{Regex.Escape(v)}\s*=\s*(?<rhs>[^;]*;)");
        if (!assignment.Success)
            return false;

        var rhs = assignment.Groups["rhs"].Value;
        if (Regex.IsMatch(rhs, ownerKey))
            return true;

        var builder = Regex.Match(rhs, @"^\s*(?:await\s+)?(?<name>[A-Za-z_]\w*)\s*\(");
        if (!builder.Success)
            return false;

        var declaration = Regex.Match(code,
            @"^[ \t]*(?:public|internal|private|protected)\b[^;=\n]*?\b" + Regex.Escape(builder.Groups["name"].Value) + @"\s*\(",
            RegexOptions.Multiline);
        return declaration.Success && Regex.IsMatch(regionAt(declaration.Index), $@"\[\s*(?:{ownerKey})\s*\]\s*=");
    }

    /// <summary>True when <paramref name="region"/> writes an owner onto the row variable <paramref name="v"/>.</summary>
    private static bool WritesOwnerOn(string region, string v, string ownerKey, IReadOnlySet<string>? helpers)
    {
        var name = Regex.Escape(v);
        if (Regex.IsMatch(region,
                $@"\b{name}\s*\[\s*(?:{ownerKey})\s*\]\s*=|\b{name}(?:\.Attributes)?\.(?:Add|TryAdd|SetAttributeValue)\s*\(\s*(?:{ownerKey})\s*,"
                + $@"|\.ApplyTo\s*\(\s*{name}\s*\)|\bApply\w*Owner\w*\s*\(\s*{name}\b"))
        {
            return true;
        }

        return helpers is { Count: > 0 }
               && Regex.IsMatch(region, $@"\b(?:{string.Join("|", helpers.Select(Regex.Escape))})\s*\(\s*{name}\b");
    }

    /// <summary>
    /// A BUILDER member — one that returns the row it constructs (<c>return v;</c>) without owning it — is acceptable
    /// only when EVERY caller of it in the file writes the owner onto what it receives
    /// (<c>var row = BuildRow(…); owner.ApplyTo(row);</c>). A builder nobody calls fails.
    /// </summary>
    private static bool BuilderCallersWriteOwner(
        string code, string region, string v, string ownerKey, IReadOnlySet<string> helpers, Func<int, string> regionAt)
    {
        if (!Regex.IsMatch(region, $@"\breturn\s+{Regex.Escape(v)}\s*;"))
            return false;

        var builder = Regex.Match(region, @"^[ \t]*(?:public|internal|private|protected)\b[^;=\n]*?\b(?<name>\w+)\s*\(",
            RegexOptions.Multiline);
        if (!builder.Success)
            return false;

        var calls = Regex.Matches(code,
            $@"\b(?<w>[A-Za-z_]\w*)\s*=\s*(?:await\s+)?{Regex.Escape(builder.Groups["name"].Value)}\s*\(");
        return calls.Count > 0 && calls.All(c => WritesOwnerOn(regionAt(c.Index), c.Groups["w"].Value, ownerKey, helpers));
    }

    /// <summary>(file, table) → the character index of each create site.</summary>
    /// <remarks>Task 061 (FR-27): <paramref name="tables"/> is the set of tables whose creates are counted, <see cref="ChildTables"/> when
    /// <c>null</c> (every census caller); the registry guard passes the registry's tables.</remarks>
    /// <remarks>spaarke-data-onboarding-r1 task 014: a qualified name (<c>X.Table</c>, <c>request.Table</c>) resolves ONLY in the type
    /// it names. It used to fall back to any const of its last segment, so the bulk writer's <c>new Entity(run.Request.Table)</c>
    /// read as a create of an unrelated <c>const string Table</c> (sprk_decisionrecord). A create whose table resolves to nothing
    /// — a member access of no declaring type, a parameter, a local — is a COMPUTED table, the scanner's known limit; when
    /// <paramref name="computed"/> is given, each such site is added to it so its file can be required to be named
    /// (<see cref="EveryComputedTableCreateIsInANamedFile"/>).</remarks>
    private static Dictionary<(string File, string Table), List<int>> ScanSiteIndexes(
        IReadOnlyDictionary<string, string> files, IReadOnlyCollection<string>? tables = null,
        List<(string File, int Index)>? computed = null)
    {
        IReadOnlyCollection<string> counted = tables ?? ChildTables;

        // Constants are resolved within the file first, then across the server (a qualified ComposeService.X).
        var globalConsts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var code in files.Values)
        {
            foreach (Match m in StringConst.Matches(code))
                globalConsts.TryAdd(m.Groups["name"].Value, m.Groups["value"].Value);
        }

        // ebilling-r1 task 086: a QUALIFIED const (StoredFileSchema.Entity) is resolved in the type it names first. By its last
        // segment alone it took the first `Entity` const of any file (SemanticSearchRequest's "entity"), so StoredFileService's
        // sprk_storedfile create was invisible; a same-named local const of the using file must not win either.
        var typeConsts = TypeScopedConsts(files.Values);

        var sites = new Dictionary<(string, string), List<int>>();
        foreach (var (fileName, code) in files)
        {
            var localConsts = StringConst.Matches(code)
                .GroupBy(m => m.Groups["name"].Value)
                .ToDictionary(g => g.Key, g => g.First().Groups["value"].Value, StringComparer.Ordinal);

            string? Resolve(Match m)
            {
                if (m.Groups["lit"].Success)
                    return m.Groups["lit"].Value;
                var parts = m.Groups["id"].Value.Split('.');
                var name = parts[^1];
                if (parts.Length > 1)
                    return typeConsts.TryGetValue(parts[^2], out var scoped) && scoped.TryGetValue(name, out var qualified) ? qualified : null;
                return localConsts.TryGetValue(name, out var v) ? v : globalConsts.GetValueOrDefault(name);
            }

            // A create whose table expression resolves to nothing is recorded as computed (task 014).
            string? Track(Match m, int index)
            {
                var table = Resolve(m);
                if (table is null && m.Groups["id"].Success)
                    computed?.Add((fileName, index));
                return table;
            }

            void Add(string? table, int index)
            {
                if (table is null || !counted.Contains(table))
                    return;
                var key = (fileName, table);
                if (!sites.TryGetValue(key, out var list))
                    sites[key] = list = new List<int>();
                list.Add(index);
            }

            foreach (Match m in EntityCreate.Matches(code))
                Add(Track(m, m.Index), m.Index);

            foreach (Match m in WebApiPost.Matches(code))
                Add(TableOfEntitySet(Resolve(m), counted), m.Index);

            foreach (Match m in HttpPost.Matches(code))
                Add(TableOfEntitySet(Resolve(m), counted), m.Index);

            // Task 146 b2 (verifier AC10): creates the literal shapes above cannot see, proven blind by seeding —
            // a create-by-upsert (a PATCH of a FRESH id — Guid.NewGuid(), or a variable assigned one or a generated id in
            // the same member) and a two-argument construction with a fresh id.
            var members = MemberDeclaration.Matches(code).Select(d => d.Index).ToList();
            foreach (Match m in CreateByUpsert.Matches(code))
            {
                if (IsFreshId(code, members, m.Index, m.Groups["rid"].Value))
                    Add(Track(m, m.Index), m.Index);
            }

            // b2-r2 (verifier b2-r1 item 5 seed 4): a construction with a CALLER-CHOSEN id handed to a create is a create.
            foreach (Match m in FreshEntityCreate.Matches(code))
            {
                if (IsFreshId(code, members, m.Index, m.Groups["rid"].Value) || HandedToACreate(code, members, m.Index))
                    Add(Track(m, m.Index), m.Index);
            }

            // Task 146 b2-r1 (verifier b2 item 6): a construction that names its table through LogicalName — in its
            // object initializer (`new Entity { LogicalName = "t" }`), or assigned in the same member after a
            // parameterless construction (`var e = new Entity(); e.LogicalName = "t";`). A create, exactly like the
            // one-argument form, unless the row is given an EXISTING id (`Id = existing` / `e.Id = existing`).
            foreach (Match m in InitializerEntityCreate.Matches(code))
            {
                var open = m.Index + m.Length - 1;
                var initializer = TopLevelOfInitializer(code[open..(MatchingClose(code, open) + 1)]);
                var named = InitializerLogicalName.Match(initializer);
                if (!named.Success)
                    continue;

                var id = InitializerId.Match(initializer);
                if (!id.Success || IsFreshId(code, members, m.Index, id.Groups["rid"].Value)
                    || HandedToACreate(code, members, m.Index))
                    Add(Track(named, m.Index), m.Index);
            }

            foreach (Match m in LogicalNameAssignment.Matches(code))
            {
                var v = Regex.Escape(m.Groups["v"].Value);
                var start = members.LastOrDefault(i => i <= m.Index);
                var end = members.FirstOrDefault(i => i > m.Index);
                var member = code[start..(end > m.Index ? end : code.Length)];
                var constructed = Regex.IsMatch(member,
                    $@"\b{v}\s*=\s*new\s+(?:Microsoft\.Xrm\.Sdk\.)?(?:DataverseEntity|Entity)\s*(?:\(\s*\))?\s*[;{{]"
                    + $@"|\b(?:DataverseEntity|Entity)\s+{v}\s*=\s*new\s*\(\s*\)");
                if (!constructed)
                    continue;

                var id = Regex.Match(member, $@"\b{v}\s*\.\s*Id\s*=\s*(?<rid>Guid\.NewGuid\(\)|[A-Za-z_][\w\.]*)");
                if (!id.Success || IsFreshId(code, members, m.Index, id.Groups["rid"].Value)
                    || HandedToACreate(code, members, m.Index, row: m.Groups["v"].Value))
                    Add(Track(m, m.Index), m.Index);
            }
        }

        return sites;
    }

    /// <summary>An entity construction with an object initializer and no constructor argument — the match ends at the
    /// initializer's opening brace.</summary>
    private static readonly Regex InitializerEntityCreate = new(
        @"new\s+(?:Microsoft\.Xrm\.Sdk\.)?(?:DataverseEntity|Entity)\s*(?:\(\s*\))?\s*\{",
        RegexOptions.Compiled);

    /// <summary>The table an entity initializer names (top level only — not a nested EntityReference's).</summary>
    private static readonly Regex InitializerLogicalName = new(
        @"\bLogicalName\s*=\s*(?:""(?<lit>[a-z_]+)""|(?<id>[A-Za-z_][\w\.]*))",
        RegexOptions.Compiled);

    /// <summary>The id an entity initializer gives its row (top level only).</summary>
    private static readonly Regex InitializerId = new(
        @"\bId\s*=\s*(?<rid>Guid\.NewGuid\(\)|[A-Za-z_][\w\.]*)",
        RegexOptions.Compiled);

    /// <summary><c>e.LogicalName = "t";</c> — a create when <c>e</c> was constructed without a table in the same member.</summary>
    private static readonly Regex LogicalNameAssignment = new(
        @"\b(?<v>[A-Za-z_]\w*)\s*\.\s*LogicalName\s*=\s*(?:""(?<lit>[a-z_]+)""|(?<id>[A-Za-z_][\w\.]*))\s*;",
        RegexOptions.Compiled);

    /// <summary>An initializer's text with every NESTED brace's content blanked, so a nested
    /// <c>new EntityReference { LogicalName = …, Id = … }</c> is never read as the row's own table or id.</summary>
    private static string TopLevelOfInitializer(string braced)
    {
        var chars = braced.ToCharArray();
        var depth = 0;
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] == '{')
            {
                depth++;
                if (depth > 1)
                    chars[i] = ' ';
            }
            else if (chars[i] == '}')
            {
                if (depth > 1)
                    chars[i] = ' ';
                depth--;
            }
            else if (depth > 1)
            {
                chars[i] = ' ';
            }
        }

        return new string(chars);
    }

    /// <summary>A field-map PATCH of a record id — a CREATE when the id is fresh (Dataverse upserts).</summary>
    private static readonly Regex CreateByUpsert = new(
        @"UpdateRecordFieldsAsync\s*\(\s*(?:""(?<lit>[a-z_]+)""|(?<id>[A-Za-z_][\w\.]*))\s*,\s*(?<rid>Guid\.NewGuid\(\)|[A-Za-z_]\w*)",
        RegexOptions.Compiled);

    /// <summary>A two-argument construction — a create (or upsert target) when the id is fresh, or when the row is handed
    /// to a create. b2-r2: the id may be a member access (<c>request.RecordId</c>, <c>anchor!.Id</c>), so such a row
    /// handed to a create is seen too. F3 (uac-r2 review): the id may also be a call (<c>VersionIdFor(policyId, number)</c>, one level
    /// of parentheses), so a row with a computed id handed to a create is counted.</summary>
    private static readonly Regex FreshEntityCreate = new(
        @"new\s+(?:Microsoft\.Xrm\.Sdk\.)?(?:DataverseEntity|Entity)\s*\(\s*(?:""(?<lit>[a-z_]+)""|(?<id>[A-Za-z_][\w\.]*))\s*,\s*(?<rid>Guid\.NewGuid\(\)|[A-Za-z_][\w\.!]*(?:\([^()]*\))?)\s*\)",
        RegexOptions.Compiled);

    /// <summary>True when <paramref name="id"/> is <c>Guid.NewGuid()</c>, or a variable the same member assigns from
    /// <c>Guid.NewGuid()</c> or a generated id (a deterministic upsert key).</summary>
    private static bool IsFreshId(string code, IReadOnlyList<int> members, int index, string id)
    {
        if (id.StartsWith("Guid.NewGuid", StringComparison.Ordinal))
            return true;

        var start = members.LastOrDefault(i => i <= index);
        var region = code[start..index];
        return Regex.IsMatch(region,
            @"\b" + Regex.Escape(id) + @"\s*=\s*(?:Guid\.NewGuid\s*\(\s*\)|[\w\.]*Generate\w*Id\s*\()");
    }

    /// <summary>A create call left open just before a construction: <c>CreateAsync(</c> / <c>Create(</c> /
    /// <c>CreateReviewLogAsync(</c>, or <c>new CreateRequest { … Target =</c>.</summary>
    private static readonly Regex CreateCallOpen = new(
        @"(?:\b(?:Create|Create\w*Async)\s*\(|\bnew\s+CreateRequest\b[^;]*?\bTarget\s*=)\s*$",
        RegexOptions.Compiled);

    /// <summary>
    /// b2-r2 (verifier b2-r1 item 5 seed 4): true when the row constructed at <paramref name="index"/> — or the row variable
    /// <paramref name="row"/> — is handed to a CREATE in the same member: inline (<c>CreateAsync(new Entity(T, id), ct)</c>,
    /// <c>new CreateRequest { Target = new Entity(T, id) }</c>) or through the variable it is assigned to. Dataverse creates
    /// with a supplied id, so a caller-chosen id does not make such a row an update. An UPSERT of a caller-chosen id is not
    /// seen (KNOWN LIMITS).
    /// </summary>
    private static bool HandedToACreate(string code, IReadOnlyList<int> members, int index, string? row = null)
    {
        var start = members.LastOrDefault(i => i <= index);
        var end = members.FirstOrDefault(i => i > index);
        var member = code[start..(end > index ? end : code.Length)];
        if (row is null)
        {
            var lead = code[start..index];
            if (CreateCallOpen.IsMatch(lead))
                return true;

            var assigned = Regex.Match(lead, @"\b(?<v>[A-Za-z_]\w*)\s*=\s*$");
            if (!assigned.Success)
                return false;
            row = assigned.Groups["v"].Value;
        }

        var v = Regex.Escape(row);
        return Regex.IsMatch(member,
            $@"\b(?:Create|Create\w*Async)\s*\(\s*{v}\s*[,)]|\bnew\s+CreateRequest\b[^;]*?\bTarget\s*=\s*{v}\b");
    }

    private static string? TableOfEntitySet(string? entitySet, IReadOnlyCollection<string> tables)
    {
        if (string.IsNullOrEmpty(entitySet))
            return null;
        if (entitySet == "sprk_analyses")
            return "sprk_analysis";
        return entitySet.EndsWith('s') && tables.Contains(entitySet[..^1]) ? entitySet[..^1] : null;
    }

    /// <summary>The text of the first method named <paramref name="method"/> (declaration to its closing brace).</summary>
    private static string? MethodBody(string code, string method)
    {
        var decl = new Regex(@"(?:public|internal|private|protected)[^;{=]*?\b" + Regex.Escape(method) + @"\s*\(");
        var m = decl.Match(code);
        if (!m.Success)
            return null;

        var open = code.IndexOf('{', m.Index);
        if (open < 0)
            return null;

        var depth = 0;
        for (var i = open; i < code.Length; i++)
        {
            if (code[i] == '{')
                depth++;
            else if (code[i] == '}' && --depth == 0)
                return code[m.Index..(i + 1)];
        }

        return null;
    }
}
