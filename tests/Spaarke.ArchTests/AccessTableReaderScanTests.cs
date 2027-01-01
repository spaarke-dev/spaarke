using System.Text.RegularExpressions;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// #2253 fix round 1 (K3): every Dataverse table the access code names is either refused whole to an app-only generic writer
/// (<see cref="InheritedAccessPermission.AccessTables"/>) or listed here as a table whose rows are not access, with its
/// reason. It replaces the hand-kept drift list in <c>AccessTableAppOnlyWriterTests</c>: a new reader of a new access table
/// fails here until the table is refused or listed.
/// </summary>
/// <remarks>
/// <para><b>What is scanned.</b> The <c>.cs</c> files under the BFF's <c>Infrastructure/ExternalAccess</c>,
/// <c>Services/Access</c>, <c>Services/ExternalAccess</c> and <c>Api/ExternalAccess</c>, and (#2253 fix round 3) every
/// other folder that reads grant, membership, wall, container or secure-root data (<c>ScannedFolders</c>), line
/// comments stripped. A table is
/// named by: a string constant whose name ends in <c>EntityLogicalName</c>, <c>EntitySet</c>, <c>EntitySetName</c>,
/// <c>LogicalName</c>, <c>Entity</c> or <c>Table</c>; a literal passed to <c>QueryExpression</c>, <c>LinkEntity</c>,
/// <c>AddLink</c>, <c>RetrieveAsync</c>, <c>QueryAsync</c>, <c>CreateAsync</c>, <c>UpdateAsync</c> or <c>DeleteAsync</c>;
/// or a URL literal that starts with a collection (<c>"contacts?$</c>, <c>$"systemusers({</c>).</para>
/// <para><b>Collections.</b> An entity-set name is matched to its logical name by Dataverse's plural (<c>s</c>,
/// <c>es</c>, <c>y</c> to <c>ies</c>).</para>
/// <para><b>Controls.</b> <see cref="TheDetector_MustFireAndMustNotFire"/> runs the same detector over fixture text.
/// <see cref="EveryListedTable_IsStillNamed"/> keeps the list from going stale.</para>
/// </remarks>
public class AccessTableReaderScanTests
{
    /// <summary>The tables the access code names whose rows are NOT access, each with its reason.</summary>
    private static readonly IReadOnlyDictionary<string, string> NotAccessTables =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_matter"] = "A secure root: its access columns are refused per column (SecureRootColumns), the rest is ordinary data.",
            // spaarke-ip-module-r1 task 023 c4: named by DecisionRecordWriter (Services/Signals) as the IP close record's subject and core.
            ["sprk_ipright"] = "The IP close Decision Record's subject; the writer reads its family stamp and updates its stage, never an access column.",
            ["sprk_ipfamily"] = "The IP close Decision Record's core (the right's family); the writer only names it as the lookup target.",
            ["sprk_project"] = "A secure root: its access columns are refused per column (SecureRootColumns).",
            ["sprk_workassignment"] = "A secure root: its access columns are refused per column (SecureRootColumns).",
            ["contact"] = "A person: its identity-binding and standing-grant columns are refused per column (AccessColumns).",
            ["sprk_organization"] = "An organisation: its standing-grant columns are refused per column (AccessColumns).",
            ["systemuser"] = "A user: its home link, task-141 link, external flag, business unit, identity and eligibility are refused per column (AccessColumns).",
            ["businessunit"] = "A business unit: its container, name and parent (a plain Update can re-parent it) are refused per column (AccessColumns).",
            ["team"] = "A team: its owner-team predicates are refused per column (AccessColumns); membership is teammembership (refused).",
            ["audit"] = "Column audit history, written only by the platform (Dataverse refuses a create or update of it); the repair pass's core-pair report (task 052d) reads it and decides no access.",
            ["activitypointer"] = "Every activity, read by the repair pass (task 052f) top 1 on regardingobjectid only to tell whether a row has an activity child before an owner write; it decides no access and writes nothing to an activity.",
            ["sprk_document"] = "A child record: its Access Permission, own narrowing, D7 links and BFF-owned columns are refused per column.",
            ["sprk_communication"] = "A child record: its internal-only flag is refused per column (AccessColumns), its owner is refused (OwnerColumns); the rest follows its parents.",
            ["sprk_eventtype_ref"] = "The catalog of event types: the rules job reads a type's code and kind (RulesEventPageReader, task 414c); it decides no access.",
            ["sprk_event"] = "A child record; its access follows its parents, its owner and creator are refused (OwnerColumns, CreatorColumns).",
            ["sprk_todo"] = "A child record; its access follows its parents, its owner and creator are refused.",
            ["sprk_invoice"] = "A child record; its access follows its parents, its owner and creator are refused. Its firm (sprk_vendororg) and its firm hold (sprk_firmhold, task 095c-5, field-secured) decide no access but hold the invoice from approval and export; both are typed-writer only and refused per column (AccessColumns). Its review detail (sprk_reviewdetail, task 082c-2, derived from the open hold reasons) decides no access and no hold; it is typed-writer only and refused per column too (AccessColumns). Its billed total and five derived totals (sprk_totalamount, sprk_feestotal, sprk_expensestotal, sprk_lineadjustmentstotal, sprk_invoiceadjustmentstotal, sprk_approvedtotal, task 166, field-secured) decide no access; their writers are typed (InvoiceTotalsService, the submission persister, InvoiceCorrectionService) and the BFF application user is a Writers-profile member, so they are refused per column too (AccessColumns).",
            ["sprk_servicerequest"] = "A child record; its requester is refused (CreatorColumns), its access follows its parents.",
            ["account"] = "A customer account; no access decision reads its columns.",
            // spaarke-ip-module-r1 task 033: the inbound office-mail rung reads the secure flag to propose nothing for a secure family.
            ["sprk_ipright"] = "An IP right, a child record of its family (task 030). IpOfficeNumberRung (task 033) and IpRightNumberMatcher only READ it (its secure flag and family, its number columns) to propose a right or to propose nothing for a secure one; they write no access column and grant nothing.",
            ["sprk_ipfamily"] = "An IP family, a core record (task 030). IpOfficeNumberRung (task 033) only READS its secure flag so that an email naming a secure family's right is not proposed; it writes no access column and grants nothing.",

            // #2253 fix round 3 (K): found by the wider scan. Refused per column (AccessColumns):
            ["sprk_communicationthread"] = "A thread: its privacy state and thread type are refused per column (AccessColumns); its owner is refused.",
            ["sprk_analysis"] = "An analysis: every anchor lookup the read rule requires Read on is refused per column (AccessColumns).",
            ["sprk_communicationattachment"] = "An attachment row: its file pointer and its communication / document links are refused per column (AccessColumns).",
            // #2253 fix round 4 (F-1): the proposal's message decides who sees and applies it.
            ["sprk_emailreviewlog"] = "The proposal and decision log: its communication, which decides who sees and applies a proposal, is refused per column (AccessColumns); its target is re-checked against the caller's own rights.",
            // ebilling-r1 (master merge): the external submission routes scope a submission by its firm and core record.
            // UAC review F4 (on e371dce6bf): + its invoice and tracking number, which D-176's Duplicate withholding reads.
            ["sprk_invoicesubmission"] = "An invoice submission: its firm (sprk_vendororg) and core-record lookups, which scope the external submission reads, and its invoice (sprk_invoice), which names the invoice its stored findings belong to (InvoiceReviewReadService; SubmissionOverrideService judges a same-invoice repeat Duplicate by the caller's Read of it, #2294), and its tracking number (sprk_trackingnumber, typed-writer only; no longer looked up since #2294) and tracking scope (sprk_trackingscope, task 095c, typed-writer only; no external gate reads it), and its sequence and previous sequence (sprk_submissionsequence, sprk_previoussequence, task 095d-1a, allocator-written only; no external gate reads them), and its firm invoice number (sprk_firminvoicenumber, task 095d-1b, allocator-set and undo-cleared only; the stem of its tracking numbers), and its outcome reason (sprk_outcomereasoncode, task 095c-4, typed-writer only; it stores the firm_missing and Blocked holds), and its stored findings (sprk_findingsjson, task 095d-1c; typed-writer only; its assignFirm member decides the Decision Record), are refused per column (AccessColumns).",

            // uac-r2 task 195: the Project <-> Matter N:N intersect, read for the root-owner report's filing census.
            ["sprk_project_sprk_matter"] = "The Project <-> Matter N:N association: it confers nothing (a project's filing is its regarding pair). The root-owner report only counts where it and the pair disagree (SecureRootInheritance.ProjectFilingCensusAsync); no access decision reads it.",
            // Not access, each read in the code:
            ["sprk_analysisskill"] = "A scope row /create associates; the check is the caller's own rights on the analysis, no column of it is read (AnalysisAuthorizationFilter).",
            ["sprk_analysisknowledge"] = "A scope row /create associates; the check is the caller's own rights on the analysis, no column of it is read (AnalysisAuthorizationFilter).",
            ["sprk_analysistool"] = "A scope row /create associates; the check is the caller's own rights on the analysis, no column of it is read (AnalysisAuthorizationFilter).",
            ["sprk_emailupdatefield"] = "The fields an email proposal may set; the apply runs impersonated (CommunicationProposalApplyService), so Dataverse still enforces the caller's rights.",
            ["sprk_communicationrule"] = "AI confidence thresholds and task due days (CommunicationRuleGate); sprk_flagprivilege is legal privilege, not access.",
            ["sprk_gridconfiguration"] = "UI grid configuration (GridConfigurationService).",
            ["savedquery"] = "View definitions (SavedQueryService).",
            ["privilege"] = "Platform-defined and read-only (Dataverse refuses a write); UserPrivilegeChecker reads its names.",
            ["template"] = "Email templates; the filter checks the caller's own Read on the row (CommunicationRecordAuthorizationFilter).",
            // ebilling-r1 (master merge): the invoice family's FR-05 guard reads these tables' filing lookups.
            // UAC review F4 (option b) / DEF-043 (#2294): its invoice is read, bounded, and not refused (see the reason).
            ["sprk_billingevent"] = "An invoice line, a child record: its access follows its parents (SecureChildLineage); the FR-05 guard reads its core-record lookups and its invoice to keep it filed with its invoice (InvoiceFamilyCoreRecordGuard, OwnedChildWrite). Its invoice (sprk_invoice) is also read, as the caller, to reach a same-invoice repeat Duplicate's current invoice, whose Read decides whether its detail is shown (SignalReadService.DuplicatesShownAsync, #2294). It is NOT refused: a line's invoice is re-pointed only to another invoice of the line's own core record and is never cleared, and every BFF write of it is held to that rule (InvoiceFamilyCoreRecordGuard.LineInvoiceCoreRecordMismatchCode, LineInvoiceClearedCode; task 045g). Generic create refused; update and delete as before (ebilling-r1 task 164a-1, RecordTableRule.GenericCreateOnlyRefused): a new line is written only by its typed writers (extraction, a line decision, Add line). The read is bounded: the line's invoice counts only when it is filed under the Signal's frozen core record (sprk_signal.sprk_corerecordtype / sprk_corerecordid, refused per column). Residual (DEF-043, #2294): a same-invoice repeat on a line re-pointed within the same core record is judged by the invoice it now names; a number-only Duplicate is withheld.",
            // UAC review F4 (on e371dce6bf): found when the scan took in Services/Signals.
            ["sprk_policy"] = "A Signal rule, a child of its matter (SecureChildLineage, #2084): its access follows its parents. The Signals code reads its scope, code, severity and work type to choose which rules apply and how a Signal is labelled (PolicyScopeResolver, SignalReadService), never who may see a row.",
            ["sprk_policyversion"] = "A rule's version (its body), a child of its rule (SecureChildLineage): the Signals code reads it to evaluate and label (DecisionPlanService, SignalReevaluationJob, DecisionRecordWriter); a family child listed by RecordFamilyReader, read as the caller (task 071). No access decision reads its columns.",
            ["sprk_ruleset"] = "Billing rule configuration: BillingFactLoader reads the active rule set to evaluate an invoice. Its firm-visibility columns (sprk_visibletofirms, sprk_scope, sprk_firm) are typed-writer only (RuleSetService, ProcedureService, ProcedureAssignmentService) and refused per column (AccessColumns, ebilling-r1 task 197, #2274); its record lookups file it (SecureChildLineage); its other columns are ordinary data.",
            ["sprk_budget"] = "A budget, a child record (SecureChildLineage): a rule predicate compares its figures (PredicateCompiler) and a decision action revises them (DecisionActionExecutors); no access decision reads its columns.",
            ["sprk_budgetrevision"] = "A budget revision, a child of its budget and matter (SecureChildLineage): a decision action writes it (DecisionCommitFollowUps, DecisionActionExecutors); no access decision reads its columns.",
            ["sprk_externalidentifier"] = "A party's identifier for an invoice or core record (D-68), a child record: its access follows its parents (SecureChildLineage); the FR-05 guard reads its core-record and invoice lookups (InvoiceFamilyCoreRecordGuard), and nothing in the BFF reads its value to match or show anything.",
            // ebilling-r1 task 090 (uac-r2 F4): a Stored File's parents. The file store names them only to ask the caller's OWN rights on
            // the row and to confirm a parent still exists; the Stored File row itself is refused whole (AccessTables).
            ["sprk_procedureversion"] = "A Procedure Version, a Stored File parent: the file store asks the caller's own rights through RetrievePrincipalAccess over OBO, so Dataverse decides: an upload needs Read on the row and Write on its Procedure (ISS-082; CallerRecordAccessProbe.GetCallerRightsForAuthorizationGateOrUnknownAsync in StoredFileService, which reads the row's sprk_procedure to name that Procedure), a download Read on the row (StoredFileAccessFilter); sprk_procedure is changed only by its writer (RecordTableRules); the reconcile job reads only its id, to confirm it still exists (StoredFileReconcileJob), and a file's owner follows the row's owner, refused on every table (OwnerColumns). No access decision reads its other columns.",
            ["sprk_billingexport"] = "A billing export batch, a Stored File parent (not a codified secure child, SecureChildLineage): the file store asks the caller's own Write / Read on the row as the caller (CallerRecordAccessProbe.GetCallerRightsForAuthorizationGateAsync), the reconcile job reads only its id to confirm it still exists, and a file's owner follows the row's owner (OwnerColumns). No access decision reads its other columns; the BFF has no writer of it yet (task 150).",
            // spaarke-data-onboarding-r1 task 011: a data-onboarding batch is a Stored File parent (an onboarding report file); the file store names it like the billing export.
            ["sprk_importbatch"] = "A data-onboarding import batch, a Stored File parent (not a codified secure child, SecureChildLineage: deliberately the same as sprk_billingexport): the file store asks the caller's own Write / Read on the row as the caller (CallerRecordAccessProbe.GetCallerRightsForAuthorizationGateAsync), the reconcile job reads only its id to confirm it still exists, and a file's owner follows the row's owner (OwnerColumns). No access decision reads its other columns; the BFF has no writer of it yet.",
            // spaarke-rules-engine-r1 tasks 210 and 303 (ebilling-r1 reviewed): the second Stored File parent of the rules engine's files.
            ["sprk_rulesimulation"] = "A docketing rules simulation run, a Stored File parent (not a codified secure child, SecureChildLineage: the same as sprk_billingexport and sprk_importbatch): the file store asks the caller's own Write / Read on the row as the caller (CallerRecordAccessProbe.GetCallerRightsForAuthorizationGateAsync), the reconcile job reads only its id to confirm it still exists, and a file's owner follows the row's owner (OwnerColumns). No access decision reads its other columns; the BFF has no writer of it yet (task 414).",
            // spaarke-rules-engine-r1 task 412: named by the ownership resolver only to answer the reminder store's owner question.
            ["sprk_docketreminder"] = "A Task's reminder rows (delivery log, snooze, override, suppression): RecordOwnershipResolver names the table to answer ReminderStore's owner question (ForRulesReminder) and reads none of its columns. The reminder sweep reads the rows to decide what to send; each recipient's access is asked on the Task itself (NotificationRecipientAccess). No access decision reads the table.",
            ["organization"] = "The environment's one platform organization row: StoredFileBlobs.ReadOrganizationIdAsync reads only its organizationid, which Dataverse assigns and no write can change, to check that Finance:FileStore:TenantId (the blob names' tenant segment) is this environment. No access decision reads its other columns.",
            // ebilling-r1 merge of master cae791a743: ontology task 167 (D-193) added DecisionParameterSources under Services/Signals,
            // which this scan takes in since UAC review F4.
            ["transactioncurrency"] = "A platform currency row: DecisionParameterSources reads the active currencies' name and ISO code to offer a budget's Currency choice, and checks that a chosen or defaulted currency is active with an ISO code before a budget is written. No access decision reads its columns.",
            // spaarke-intake-pipeline-r1 task 024 (uac-r2 ruling (a)): the run-status route's workforce ceiling names the table.
            ["sprk_processingjob"] = "A processing job (an intake run is job type 7): WorkforceRoleCeilingGate names it only to require the caller's role holds table Read before GET /servicerequests/{id}/runs (ReadServiceRequestRuns, ADR-008 endpoint filter); no access decision reads its columns. Every reader of a run is behind one of four gates, none of them a run column: the internal GET /api/intake/requests/{requestId}/runs needs the caller's own Read on the parent request (IntakeRunStatusAuthorizationFilter -> IntakeRunStatusService.GetCallerRightsAsync, OBO); the external GET /servicerequests/{id}/runs needs the requester decision on the parent request (ExternalIntakeRunStatusAuthorizationFilter -> ExternalMessageEndpoints.GetRecordRightsDecisionAsync); the admin run reads need SystemAdmin (IntakeRunsAdminEndpoints, RequireAuthorization(\"SystemAdmin\")); and the Office job read needs the caller to be the job's recorded creator and answers any intake run as not found (OfficeJobStatusService.GetAsync). Runs are read only by the route's request id, never by their own id from a caller, and the run rows are written only by the intake job's typed writer (IntakeRunStore, ADR-004).",
            // spaarke-rules-engine-r1 task 414c: the tables of the facts of an IP right, named in the library Spaarke.Rules.Data, which this scan takes in.
            ["sprk_iprightlink"] = "A link between two IP rights, a child record: its access follows its parents (SecureChildLineage). IpFactRows (Spaarke.Rules.Data) names it for the facts of a right; the library writes nothing to it.",
            ["sprk_ipwizardrun"] = "A run of the IP family wizard: IpWizardRunRows (Spaarke.Rules.Data) finds it by its run id and reads its family and status, to say that a right's links are not all written; no access decision reads it, and the library writes nothing to it.",
            ["sprk_iptrademarkclass"] = "A trademark class, a child record: its access follows its parents (SecureChildLineage). IpFactRows (Spaarke.Rules.Data) names it for the facts of a right; the library writes nothing to it.",
            ["sprk_ipdesignitem"] = "A design item, a child record: its access follows its parents (SecureChildLineage). IpFactRows (Spaarke.Rules.Data) names it for the facts of a right; the library writes nothing to it.",
            ["sprk_ipownership"] = "An IP ownership record (who owns the right, not the row), a child record: its access follows its parents (SecureChildLineage). IpFactRows (Spaarke.Rules.Data) names it for the facts of a right; the library writes nothing to it.",
            ["sprk_countryregion_ref"] = "A reference list: IpFactRows (Spaarke.Rules.Data) names it for the facts of a right; no access decision reads its columns.",
            ["sprk_ipstage_ref"] = "A reference list: IpFactRows (Spaarke.Rules.Data) names it for the facts of a right; no access decision reads its columns.",
            ["sprk_ipclosedreason_ref"] = "A reference list: IpFactRows (Spaarke.Rules.Data) names it for the facts of a right; no access decision reads its columns.",
            ["sprk_iplinktype_ref"] = "A reference list: IpFactRows (Spaarke.Rules.Data) names it for the facts of a right; no access decision reads its columns.",
            ["sprk_ipfilingtype_ref"] = "A reference list: IpFactRows (Spaarke.Rules.Data) names it for the facts of a right; no access decision reads its columns.",
        };

    /// <summary>
    /// #2253 fix round 3 (K): names the detector matches that are not tables, each with why. Kept apart from
    /// <see cref="NotAccessTables"/> so that list holds only tables.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> NotTables =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["contains"] = "The OData function in a thread-name search filter (CommunicationThreadReadService).",
            ["sprk_entitylogicalname"] = "A column (on sprk_userentityassociation) whose constant's name ends in LogicalName.",
        };

    /// <summary>
    /// UAC review F4 (on e371dce6bf), a ratchet baseline: tables found when the scan took in <c>Services/Signals</c> whose rows are
    /// not access but some of whose columns an access decision DOES read, and which are not yet refused per column
    /// (<see cref="InheritedAccessPermission.AccessColumns"/>). Each reason names the columns. Reported for a decision; a new table
    /// of this kind fails the scan like any other. Remove an entry when its columns are refused (it then moves to
    /// <see cref="NotAccessTables"/>) or judged to decide nothing.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> AccessColumnsNotYetRefused =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_signal"] = "A Signal, a child record (SecureChildLineage). SignalCoreRecordAccess.AuthorizeAsync decides who sees a Signal from its core-record pair (sprk_corerecordtype, sprk_corerecordid: not lineage lookups, so a write of them is no re-file), its lane (sprk_lane: the Do-lane 'mine' rule) and its subject (sprk_regardingrecordid and the subject lookups). The regarding pair (sprk_regardingrecordtype, sprk_regardingrecordid) names the subject: SignalReadService reads a Duplicate's subject (an invoice or an invoice line) from it. Refused per column (AccessColumns, UAC review F4 / DEF-043) as the Signal's typed-writer-only columns: the core-record pair, the regarding pair, and the invoice and invoice-line subject lookups sprk_regardinginvoice / sprk_regardinginvoiceline. They are written once, at create, by SignalWriter (the subject lookup and the pair through TodoRegardingBuilder.ApplySubjectLookupAndPairAsync) on its dedicated client (OntologyWriterDataverseClient), never updated, and no generic path writes a Signal. Also refused (ontology pass 2): sprk_lane and the policy pair sprk_policy / sprk_policyversion, typed-writer-only access inputs set by SignalWriter at create. NOT yet refused: the other subject lookups, and sprk_evidencerefs (known limit K-a, uac-r2 #2294 re-check: its billing.reason ref picks the same-invoice path in SignalReadService, but whoever writes it already controls every word shown, so it re-points no honest reference). UAC task 194b R4b-2b also names it to find the Decision Records that resolved a Signal of a pass (SecureChildReconciler: the steps listing and the Signal's link).",
            ["sprk_decisionrecord"] = "A Decision Record, a child record (SecureChildLineage), append-only by convention. GateDecisionRecordSharing shares a gate record Read with its communication's internal sharees, selecting the records by sprk_confirmedby being empty: a generic write that clears it would make a confirmed record shareable. Not refused per column. UAC task 194b also names it for its owner question (RecordOwnershipResolver: the resolved Signals' subjects, the never-out rule).",
        };

    private static readonly string[] ScannedFolders =
    [
        Path.Combine("Infrastructure", "ExternalAccess"),
        Path.Combine("Services", "Access"),
        Path.Combine("Services", "ExternalAccess"),
        Path.Combine("Api", "ExternalAccess"),
        // #2253 fix round 3 (K): every other folder that reads grant, membership, wall, container or secure-root data.
        Path.Combine("Infrastructure", "Dataverse"),
        Path.Combine("Infrastructure", "Authentication"),
        Path.Combine("Infrastructure", "Graph"),
        Path.Combine("Services", "Dataverse"),
        Path.Combine("Services", "Communication"),
        Path.Combine("Services", "Ai", "Membership"),
        Path.Combine("Services", "Documents"),
        Path.Combine("Services", "RecordCreation"),
        Path.Combine("Api", "Filters"),
        // #2253 fix round 4 (K-2): the SPE admin endpoints and services, which read the container-type configuration.
        Path.Combine("Api", "SpeAdmin"),
        Path.Combine("Services", "SpeAdmin"),
        // UAC review F4 (on e371dce6bf): D-176's Duplicate withholding (EarlierInvoiceReadability, SignalReadService) decides
        // what a reader sees from the submission and billing-event columns it reads.
        Path.Combine("Services", "Signals"),
        // ebilling-r1 task 090 (uac-r2 F4): the Stored File store, whose rows decide which bytes are served to whom.
        Path.Combine("Services", "Finance", "Files"),
    ];

    private static readonly Regex TableConstant = new(
        @"const\s+string\s+(?<name>\w*(?:EntityLogicalName|EntitySetName|EntitySet|LogicalName|Entity|Table))\s*=\s*""(?<table>[a-z][a-z0-9_]*)""",
        RegexOptions.Compiled);

    private static readonly Regex TableArgument = new(
        @"\b(?:QueryExpression|LinkEntity|AddLink|RetrieveAsync|QueryAsync|CreateAsync|UpdateAsync|DeleteAsync)(?:<[\w,\s<>]*>)?\(\s*""(?<table>[a-z][a-z0-9_]*)""",
        RegexOptions.Compiled);

    private static readonly Regex UrlLiteral = new(
        @"\$?""(?<table>[a-z][a-z0-9_]*)(?:\?\$|\(\{)",
        RegexOptions.Compiled);

    [Fact(DisplayName = "#2253 K3: every table the access code names is refused whole or listed as not access")]
    public void EveryTableTheAccessCodeNames_IsRefusedWholeOrListed()
    {
        var offenders = ScanServer()
            .Where(hit => !IsCovered(hit.Table))
            .Select(hit => $"{hit.Table} ({hit.File}:{hit.Line})")
            .Distinct()
            .ToList();

        Assert.True(offenders.Count == 0,
            "These tables are named by the access code but are neither in InheritedAccessPermission.AccessTables nor listed in "
            + "AccessTableReaderScanTests.NotAccessTables with a reason:\n  " + string.Join("\n  ", offenders));
    }

    [Fact(DisplayName = "#2253 K3: every table listed as not access is still named by the access code")]
    public void EveryListedTable_IsStillNamed()
    {
        var named = ScanServer().Select(hit => Logical(hit.Table)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stale = NotAccessTables.Keys.Concat(AccessColumnsNotYetRefused.Keys).Where(t => !named.Contains(t)).ToList();
        Assert.True(stale.Count == 0, "Listed but no longer named (remove them): " + string.Join(", ", stale));
    }

    [Fact(DisplayName = "#2253 K3 control (must fire): the scan reads the library Spaarke.Rules.Data, and a new table named there is not covered")]
    public void ATableNamedInTheLibrary_IsSeen()
    {
        Assert.Contains(ScanServer(), hit => hit.Table == "systemuser" && RulesDataLibrary.IsSource(hit.File));

        var planted = Assert.Single(Scan(RulesDataLibrary.Folder + "NewReader.cs", "private const string GrantTable = \"sprk_newaccesstable\";"));
        Assert.False(IsCovered(planted.Table));
    }

    [Fact(DisplayName = "#2253 K3: no table is both refused whole and listed as not access")]
    public void NoTable_IsBothRefusedAndListed()
    {
        Assert.Empty(NotAccessTables.Keys.Where(InheritedAccessPermission.AccessTables.Contains));
        // A table some of whose columns are refused (AccessColumns) may stay in the baseline for the rest (sprk_signal).
        Assert.Empty(AccessColumnsNotYetRefused.Keys.Where(t =>
            InheritedAccessPermission.AccessTables.Contains(t) || NotAccessTables.ContainsKey(t)));
    }

    [Fact(DisplayName = "#2253 K3: the detector fires on a new access table and not on a comment, a column or a covered set")]
    public void TheDetector_MustFireAndMustNotFire()
    {
        const string mustFire = """
            internal const string EntityLogicalName = "sprk_accessgrantledger";
            var rows = await _dataverse.QueryAsync<Row>("sprk_sharingrules", filter, select, cancellationToken: ct);
            var url = $"sprk_walls({id})/sprk_members";
            var q = new QueryExpression("sprk_delegation");
            """;
        const string mustNotFire = """
            // internal const string EntityLogicalName = "sprk_secretgrant";
            internal const string StandingGrantAttribute = "sprk_standinggrant";
            internal const string RecordTypeLogicalNameColumn = "sprk_recordlogicalname";
            internal const string EntitySet = "sprk_noaccessentries";
            var url = $"teammemberships?$filter=systemuserid eq {id}";
            """;

        Assert.Equal(
            new[] { "sprk_accessgrantledger", "sprk_delegation", "sprk_sharingrules", "sprk_walls" },
            Scan("fixture.cs", mustFire).Where(h => !IsCovered(h.Table)).Select(h => h.Table).Order().ToArray());
        Assert.Empty(Scan("fixture.cs", mustNotFire).Where(h => !IsCovered(h.Table)));
        Assert.DoesNotContain(Scan("fixture.cs", mustNotFire), h => h.Table == "sprk_secretgrant");
    }

    private static IEnumerable<(string Table, string File, int Line)> ScanServer()
    {
        var bff = Path.Combine(SourceScan.RepoRoot, "src", "server", "api", "Sprk.Bff.Api");
        var files = ScannedFolders
            .Select(f => Path.Combine(bff, f))
            .SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories))
            .ToList();
        Assert.NotEmpty(files);
        files.AddRange(RulesDataLibrary.SourceFiles());
        return files.SelectMany(f => Scan(SourceScan.Relative(f), File.ReadAllText(f))).ToList();
    }

    private static IEnumerable<(string Table, string File, int Line)> Scan(string file, string source)
    {
        var code = SourceScan.CodeText(source.Split('\n'));
        foreach (var regex in new[] { TableConstant, TableArgument, UrlLiteral })
        {
            foreach (Match m in regex.Matches(code))
                yield return (m.Groups["table"].Value, file, SourceScan.LineOf(code, m.Index));
        }
    }

    /// <summary>Whether <paramref name="table"/> (a logical name or a collection) is refused whole or listed.</summary>
    private static bool IsCovered(string table)
    {
        var known = InheritedAccessPermission.AccessTables.Concat(NotAccessTables.Keys).Concat(AccessColumnsNotYetRefused.Keys);
        return known.Any(t => SameTable(table, t)) || NotTables.ContainsKey(table);
    }

    /// <summary>The listed or refused logical name <paramref name="table"/> names, or itself.</summary>
    private static string Logical(string table) =>
        InheritedAccessPermission.AccessTables.Concat(NotAccessTables.Keys).Concat(AccessColumnsNotYetRefused.Keys)
            .FirstOrDefault(t => SameTable(table, t)) ?? table;

    [Fact(DisplayName = "#2253 fix round 3: every name listed as not a table is still matched by the detector")]
    public void EveryListedNonTable_IsStillMatched()
    {
        var named = ScanServer().Select(hit => hit.Table).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stale = NotTables.Keys.Where(t => !named.Contains(t)).ToList();
        Assert.True(stale.Count == 0, "Listed but no longer matched (remove them): " + string.Join(", ", stale));
    }

    [Fact(DisplayName = "#2253 fix round 3: the access columns' tables are listed, never also refused whole")]
    public void EveryAccessColumnTable_IsListed_AndNotRefusedWhole()
    {
        foreach (var table in InheritedAccessPermission.AccessColumns.Keys)
        {
            Assert.False(InheritedAccessPermission.AccessTables.Contains(table), table + " is refused whole and per column");

            // #2253 fix round 4 (K-3): and listed, so its reason says it is refused per column (UAC review F4: or, partly refused,
            // in the baseline, whose reason says which columns are and which are not).
            Assert.True(NotAccessTables.ContainsKey(table) || AccessColumnsNotYetRefused.ContainsKey(table),
                table + " has access columns but is not listed in NotAccessTables or AccessColumnsNotYetRefused");
        }

        Assert.DoesNotContain("sprk_recordtype_ref", NotAccessTables.Keys);
        Assert.Contains("sprk_recordtype_ref", InheritedAccessPermission.AccessTables);
    }

    private static bool SameTable(string named, string logical) =>
        string.Equals(named, logical, StringComparison.OrdinalIgnoreCase)
        || string.Equals(named, logical + "s", StringComparison.OrdinalIgnoreCase)
        || string.Equals(named, logical + "es", StringComparison.OrdinalIgnoreCase)
        || (logical.EndsWith('y') && string.Equals(named, logical[..^1] + "ies", StringComparison.OrdinalIgnoreCase));
}
