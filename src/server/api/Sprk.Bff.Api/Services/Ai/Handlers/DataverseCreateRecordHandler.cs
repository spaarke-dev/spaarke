using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sprk.Bff.Api.Services.Ai.Handoff;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Handlers.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ai.Handlers;

/// <summary>
/// Chat-side typed handler for the <c>dataverse.create_record</c> tool — inserts one row into
/// a Dataverse table over the user-OBO Web API
/// (spaarke-ai-architecture-redesign-r1 task 009, FR-P0-07 write half).
/// </summary>
/// <remarks>
/// <para>
/// <b>ADR-039 contract freeze</b>: name + argument shape mirror the GA Dataverse MCP
/// <c>create_record</c> tool — <c>create_record(tablename, item)</c> where <c>item</c> is a
/// key/value object of column logical names (lookups as
/// <c>{"relatedTable","name","recordId"}</c>; choice columns as numeric option values;
/// multi-select as comma-separated values). See <see cref="DataverseToolNames"/> for the
/// frozen-name citation and <see cref="DataverseWriteItemMapper"/> for the item contract.
/// </para>
/// <para>
/// <b>SIDE-EFFECT tool</b>: the <c>sprk_analysistool</c> row declares
/// <c>sprk_sideeffectclass = Write (100000001)</c>. The P2 confirmation gate (FR-P2-02,
/// task 031) suspends/resumes this tool BY THAT DECLARED CLASS — deliberately, NO gating or
/// confirmation logic lives in this handler; when invoked, it executes.
/// </para>
/// <para>
/// <b>User-OBO (spec MUST rule)</b>: the insert executes through
/// <see cref="IDataverseUserClient"/> under the CALLING USER's exchanged token. A create the
/// user lacks privileges for fails with the user's own access error (403 →
/// <see cref="DataverseUserClientErrorCodes.AccessDenied"/>); a table invisible to the user
/// 404s at metadata resolution BEFORE any write is attempted.
/// </para>
/// <para>
/// <b>The User-OBO rule is AMENDED for creates — owner round 7 item 3 (2026-10-02), CLAUDE.md §6.5 path B</b>
/// (unified-access-control-r2 task 146; supersedes the r2 path-A exception, which covered filed child rows only). The
/// G5 pattern applies to every create: the handler checks AS THE CALLER that they could create the row themselves
/// (Create/Append privileges, AppendTo on every record a lookup names, no field-secured or owner/audit column), then the
/// APPLICATION creates it OWNED BY THE TEAM the one <see cref="Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver"/>
/// names — the named Secure team under a secure parent, otherwise the parent's (or, unfiled, the caller's)
/// business-unit team — and records the caller in the table's Assigned-To / "for" column where one exists
/// (<see cref="OwnedChildWrite.ForPersonColumns"/>). The creator is kept (a run-as-user create) only where the
/// resolver's own rules keep it: per-user tables, unfiled communications/threads (E1/E2), and tables with no user/team
/// ownership (<see cref="OwnedChildWrite.PathFor"/>); such a create filed under a SECURE record is refused. A table
/// outside the ownership set that would be owned by the Secure team is refused too. A work assignment or project filed
/// under a secure matter or project (task 158, owner rounds 6 and 31) is created INTO isolation — by the application, owned
/// by the named Secure Record Owners team, flagged in the create, its <c>sprk_createdbyperson</c> the caller — after the
/// as-caller pre-check (including AppendTo on each secure parent) and the caller's No Access check against every secure
/// parent and the record itself; then provisioning's own re-entry steps share it to the caller (read back; a share that
/// fails deletes the row again), give it its own container and its parents' sharees. No business-unit-visible window,
/// and never a row nobody can open (S5). The amendment is recorded in spaarke-ai-architecture-redesign-r1's spec (A-UAC146)
/// and the task 146 note §13; provisioning's app-only follow-on steps for a work assignment or project created under a
/// secure record are its extension A-UAC158 (§6.5 path B, ACCEPTED by owner round 32, 2026-10-04; task 158 note §14).
/// </para>
/// <para>
/// <b>The creator stamp (unified-access-control-r2 task 133; owner round 7 item 2; task 146 c1-r1).</b> A row the
/// application creates records the PERSON who asked for it in the server-stamped, field-secured
/// <c>sprk_createdbyperson</c> (<see cref="RecordCreatorPerson"/>) — IN THE CREATE PAYLOAD, through the owner decision
/// (<c>RecordOwnershipContext.RequestedBy</c> → <c>RecordOwnerResolution.StampCreatorOn</c>, in
/// <see cref="Sprk.Bff.Api.Services.RecordCreation.RecordCreationService"/>'s step 11, since task 017 replaced the owned
/// create that did it first). That supersedes task 133's interim shape (a user-OBO create followed by
/// one app-only column update), which is removed: there is exactly one stamp. An item that names the column is refused
/// before any Dataverse call (pre-suspend in <c>ValidateChat</c>, and again here): a caller never chooses who created a
/// record. A run-as-user create (per-user tables, unfiled communications, organization-owned tables) needs no stamp — its
/// <c>createdby</c> is the person.
/// </para>
/// <para>
/// <b>ADR-015 / NFR-07</b>: telemetry carries table logical name, column COUNT, outcome,
/// duration, and the created record id — never column values.
/// </para>
/// </remarks>
internal sealed partial class DataverseCreateRecordHandler : IToolHandler
{
    private const string HandlerIdValue = nameof(DataverseCreateRecordHandler);

    /// <summary>
    /// G-P3 UAT round-5 R5-E (2026-07-07): HARD block on <c>sprk_document</c> creates.
    /// Round-3's R3-4 fix banned fileless document creation at the DESCRIPTION level only —
    /// the model ignored the guidance and created a bare, broken sprk_document row (no SPE
    /// file, empty profile, Similar Documents errors). Guidance is not enforcement: this
    /// handler now REJECTS the table outright (<see cref="ToolErrorCodes.ValidationFailed"/>,
    /// before any Dataverse call) in BOTH <see cref="ValidateChat"/> (the gate-resume leg
    /// runs it before <see cref="ExecuteChatAsync"/>) and <see cref="ExecuteChatAsync"/>
    /// (defense in depth). Spaarke documents require the full ingestion pipeline (file
    /// upload → SPE storage → document profile → indexing) that only the Document Upload
    /// wizard drives. Exposed internal for the enforcement tests.
    /// </summary>
    internal const string BlockedTableLogicalName = "sprk_document";

    /// <summary>
    /// The single rejection message for blocked <c>sprk_document</c> creates. Serves BOTH
    /// audiences on purpose: the gate failure leg persists this text verbatim into the ❌
    /// transcript message (user-facing honesty) AND into conversation history the model
    /// reads on the next turn (model-facing remediation — never retry, offer alternatives).
    /// </summary>
    internal const string SprkDocumentCreateBlockedMessage =
        "Spaarke document records can't be created from chat — this create was REJECTED and nothing " +
        "was written. Documents need the full ingestion pipeline (file upload → secure storage → " +
        "document profile) that the Document Upload wizard drives; a row created here would be a " +
        "broken, fileless document. Use the Document Upload wizard to add a document, or upload the " +
        "file into this chat and I can work with it in-session. Do NOT retry this create — " +
        "sprk_document is blocked on this tool unconditionally and no argument change makes it " +
        "valid; offer an alternative instead (Document Upload wizard, create a task, or draft an email).";

    /// <summary>
    /// Refusal-affordance composer (spaarke-ai-architecture-redesign-r2 task 040, FR-A1-11,
    /// design D-F0(d), NFR-10): appends a SERVER-composed, actionable Document Upload wizard
    /// deep-link to <see cref="SprkDocumentCreateBlockedMessage"/> so the R5-E hard-block
    /// refusal is never a dead end. The link travels on the SAME refusal-message channel the
    /// R5-E block already relies on (<see cref="ToolValidationResult.Errors"/> in
    /// <see cref="ValidateChat"/> — the gate-resume leg's first stop — and
    /// <see cref="ToolResult.ErrorMessage"/> in <see cref="ExecuteChatAsync"/> defense-in-depth);
    /// composing it via <see cref="HandoffUrlBuilder"/> keeps the URL server-trusted (D-F0(b): the
    /// model never invents the link a user clicks), and it never grants or softens the block
    /// itself — the create is REJECTED unconditionally regardless of this link's composition.
    /// Host-scopes to the chat session's bound matter (<paramref name="matterId"/>) when known;
    /// degrades to a valid unscoped wizard link otherwise (see
    /// <see cref="HandoffUrlBuilder.BuildDocumentUploadWizardUrl(Guid?)"/>).
    /// </summary>
    internal string BuildBlockedMessageWithAffordance(Guid? matterId)
    {
        var url = _handoffUrlBuilder.BuildDocumentUploadWizardUrl(matterId);
        return $"{SprkDocumentCreateBlockedMessage} Open the correct path now: [Document Upload wizard]({url})";
    }

    /// <summary>
    /// ebilling-r1 review of f758480f3c (2026-10-30): the e-billing rows the server writes as the record of a decision or a
    /// correction — an invoice submission, approval or correction — that ebilling's services read as such. Never created
    /// from chat: refused outright, with the <c>sprk_document</c> block's mechanism and shape
    /// (<see cref="ToolErrorCodes.ValidationFailed"/>, before any Dataverse call, in both <see cref="ValidateChat"/> and
    /// <see cref="ExecuteChatAsync"/>), whatever the record-creation registry accepts for the table.
    /// <para>ebilling-r1 (2026-10-30, decisions.md): also <see cref="ExternalIdentifierTable"/>. Its only writer is ebilling's
    /// resolution step (task 044), which normalises the value and fills the issuing organisation the alternate key needs; a
    /// chat-created row could route later invoices to the wrong matter.</para>
    /// </summary>
    internal static readonly IReadOnlySet<string> ServerWrittenInvoiceFamilyTables = new HashSet<string>(StringComparer.Ordinal)
    {
        "sprk_invoicesubmission", "sprk_invoiceapproval", "sprk_invoicecorrection", ExternalIdentifierTable,
    };

    /// <summary>ebilling-r1 (2026-10-30): the external identifier e-billing resolves invoices to matters by.</summary>
    internal const string ExternalIdentifierTable = "sprk_externalidentifier";

    /// <summary>
    /// Field-mapping-server-write-path-r1 task 042c fix round 4 (owner decision 2026-11-04, ontology D-204): a Signal, a Decision
    /// Record and a Budget Revision are created only by their writers, so this tool refuses them outright, with the
    /// <c>sprk_document</c> block's mechanism and shape (<see cref="ToolErrorCodes.ValidationFailed"/>, before any Dataverse call,
    /// in both <see cref="ValidateChat"/> and <see cref="ExecuteChatAsync"/>). The set is the registry's own flag
    /// (<see cref="RecordTableRule.GenericCreateRefused"/>), which <see cref="RecordCreationService"/> also refuses, so the two
    /// cannot drift apart. ebilling-r1 task 164a-1 (uac-r2 Q6): an invoice line too — its generic create alone is refused
    /// (<see cref="RecordTableRule.GenericCreateOnlyRefused"/>); its update and delete are as before.
    /// </summary>
    internal static bool IsCreatedOnlyByItsWriter(string tablename) =>
        RecordTableRules.Find(tablename) is { GenericCreateRefused: true };

    /// <summary>ebilling-r1 task 164a-1: the invoice line, whose generic create alone is refused (its own refusal words).</summary>
    internal const string InvoiceLineTable = "sprk_billingevent";

    /// <summary>ebilling-r1 DEF-061 fix round 1: the Procedure Version, created and published only by <c>ProcedureService</c> (its own refusal words).</summary>
    internal const string ProcedureVersionTable = "sprk_procedureversion";

    /// <summary>ebilling-r1 #4482: the Procedure, created only by <c>ProcedureService</c> (its own refusal words).</summary>
    internal const string ProcedureTable = "sprk_procedure";

    /// <summary>ebilling-r1 #4482: the rate card, created only by <c>RateCardImportService</c> (its own refusal words).</summary>
    internal const string RateCardTable = "sprk_ratecard";

    /// <summary>spaarke-data-onboarding-r1 task 036b: the onboarding import batch, created and moved only by its writers (its own refusal words).</summary>
    internal const string ImportBatchTable = "sprk_importbatch";

    /// <summary>spaarke-ai-platform-consolidation-r1 task 062 (uac-r2 review): the playbook run row, written only by <c>PlaybookRunRecordStore</c> (its own refusal words).</summary>
    internal const string PlaybookRunTable = "sprk_playbookrun";

    /// <summary>ebilling-r1 task 096b (EB-D-201): the invoice, created only by the submission operation (the Create Invoice wizard).</summary>
    internal const string InvoiceTable = "sprk_invoice";

    /// <summary>
    /// ebilling-r1 task 096b (EB-D-201): this tool never creates an invoice — an invoice is created only by submission. The block is
    /// in this handler alone (the <c>sprk_document</c> mechanism, both <see cref="ValidateChat"/> and <see cref="ExecuteChatAsync"/>),
    /// not the registry's <see cref="RecordTableRule.GenericCreateOnlyRefused"/> flag, which would also refuse the Office quick create
    /// and the service-level seams that still create an invoice as the caller.
    /// </summary>
    internal static bool IsInvoiceCreate(string tablename) => string.Equals(tablename, InvoiceTable, StringComparison.Ordinal);

    /// <summary>The single rejection message for an <see cref="IsInvoiceCreate"/> create (user- and model-facing).</summary>
    internal static string InvoiceCreateBlockedMessage(string tablename) =>
        $"'{tablename}' records can't be created from chat — this create was REJECTED and nothing was written. An invoice is " +
        "created only when it is submitted. " +
        $"Do NOT retry this create — {tablename} is blocked on this tool unconditionally and no argument change makes it " +
        "valid; open the Create Invoice wizard from the matter, project or work assignment and submit the invoice there.";

    /// <summary>The rejection message for a create of a message (<see cref="RecordTableRules.RefuseMessageCreate"/>), with the code.</summary>
    internal static string MessageCreateBlockedMessage(RecordOwnerResolution refused) =>
        $"The record was NOT created: {refused.Reason} ({refused.RefusalCode}).";

    /// <summary>spaarke-rules-engine-r1 task 418 (uac-r2 pass 1 item 2): the policy and its versions, written only by their typed writers (their own refusal words).</summary>
    internal const string PolicyTable = "sprk_policy";

    /// <summary>The policy version (see <see cref="PolicyTable"/>).</summary>
    internal const string PolicyVersionTable = "sprk_policyversion";

    /// <summary>The single rejection message for an <see cref="IsCreatedOnlyByItsWriter"/> create (user- and model-facing).</summary>
    internal static string CreatedOnlyByItsWriterCreateBlockedMessage(string tablename) =>
        string.Equals(tablename, InvoiceLineTable, StringComparison.Ordinal)
            ? $"'{tablename}' records can't be created from chat — this create was REJECTED and nothing was written. Invoice " +
              "lines are created only by Spaarke's e-billing services, when an invoice is read or a line is added in its review. " +
              $"Do NOT retry this create — {tablename} is blocked on this tool unconditionally and no argument change makes it " +
              "valid; add the line from the invoice's review instead."
            : string.Equals(tablename, ProcedureVersionTable, StringComparison.Ordinal)
            ? $"'{tablename}' records can't be created from chat — this create was REJECTED and nothing was written. Procedure " +
              "versions are created and published only from the Procedure's versions page. " +
              $"Do NOT retry this create — {tablename} is blocked on this tool unconditionally and no argument change makes it " +
              "valid; create the version from the Procedure's versions page instead."
            : string.Equals(tablename, ProcedureTable, StringComparison.Ordinal)
            ? $"'{tablename}' records can't be created from chat — this create was REJECTED and nothing was written. " +
              "Procedures are created only from the Procedures page. " +
              $"Do NOT retry this create — {tablename} is blocked on this tool unconditionally and no argument change makes it " +
              "valid; create the Procedure from the Procedures page instead."
            : string.Equals(tablename, RateCardTable, StringComparison.Ordinal)
            ? $"'{tablename}' records can't be created from chat — this create was REJECTED and nothing was written. " +
              "Rate cards are created only by importing a rate file into a draft version of a Rate card Procedure. " +
              $"Do NOT retry this create — {tablename} is blocked on this tool unconditionally and no argument change makes it " +
              "valid; import the rates from the Procedure's versions page instead."
            : string.Equals(tablename, ImportBatchTable, StringComparison.Ordinal)
            ? $"'{tablename}' records can't be created from chat — this create was REJECTED and nothing was written. Import " +
              "batches are created and moved through their steps only by Spaarke's data onboarding. " +
              $"Do NOT retry this create — {tablename} is blocked on this tool unconditionally and no argument change makes it " +
              "valid; start or continue the import from data onboarding instead."
            : string.Equals(tablename, PlaybookRunTable, StringComparison.Ordinal)
            ? $"'{tablename}' records can't be created from chat — this create was REJECTED and nothing was written. Playbook " +
              "run records are written only by Spaarke itself, when a playbook runs. " +
              $"Do NOT retry this create — {tablename} is blocked on this tool unconditionally and no argument change makes it " +
              "valid; start the playbook instead."
            : string.Equals(tablename, PolicyTable, StringComparison.Ordinal) || string.Equals(tablename, PolicyVersionTable, StringComparison.Ordinal)
            ? $"'{tablename}' records can't be created from chat — this create was REJECTED and nothing was written. Policies " +
              "and policy versions are written only from their administration pages (docketing settings, billing rules, ontology policies). " +
              $"Do NOT retry this create — {tablename} is blocked on this tool unconditionally and no argument change makes it " +
              "valid; make the change on its administration page instead."
            : $"'{tablename}' records can't be created from chat — this create was REJECTED and nothing was written. They are " +
              "created only by Spaarke itself: a signal when its rule is evaluated, a decision record or a budget revision when a " +
              $"decision is committed. Do NOT retry this create — {tablename} is blocked on this tool unconditionally and no argument " +
              "change makes it valid; work from the signal or its decision instead.";

    /// <summary>The single rejection message for a <see cref="ServerWrittenInvoiceFamilyTables"/> create (user- and model-facing).</summary>
    internal static string ServerWrittenInvoiceFamilyCreateBlockedMessage(string tablename) =>
        string.Equals(tablename, ExternalIdentifierTable, StringComparison.Ordinal)
            ? $"'{tablename}' records can't be created from chat — this create was REJECTED and nothing was written. They are " +
              "written by Spaarke's e-billing services only, when an invoice is resolved to its matter. " +
              $"Do NOT retry this create — {tablename} is blocked on this tool unconditionally and no argument change makes it " +
              "valid; an external identifier is recorded when e-billing resolves an invoice."
            : $"'{tablename}' records can't be created from chat — this create was REJECTED and nothing was written. They are " +
              "written by Spaarke's e-billing services only, as the record of an invoice submission, approval or correction. " +
              $"Do NOT retry this create — {tablename} is blocked on this tool unconditionally and no argument change makes it " +
              "valid; submit, approve or correct the invoice from the invoice itself instead.";

    [GeneratedRegex(@"^[a-z][a-z0-9_]*\z")]
    private static partial Regex LogicalNameRegex();

    /// <summary>
    /// The refusal for an item naming the server-stamped creator column (task 133). Model-facing and user-safe: it
    /// names the column and that dropping it makes the create valid.
    /// </summary>
    internal const string CreatorPersonColumnRefusal =
        "The column 'sprk_createdbyperson' records who created the record and is set by the server only, so this " +
        "create was REJECTED and nothing was written. Omit that column and create the record again: it is filled in " +
        "with the calling user automatically.";

    private readonly IDataverseUserClient _dataverse;
    private readonly ILogger<DataverseCreateRecordHandler> _logger;
    private readonly HandoffUrlBuilder _handoffUrlBuilder;
    private readonly Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver _ownership;
    private readonly Sprk.Bff.Api.Services.Ai.Membership.IIdentityNormalizationService _identity;
    private readonly IServiceScopeFactory? _scopes;
    private readonly RecordCreationService _recordCreation;
    private readonly IHttpContextAccessor? _requests;

    /// <param name="scopes">Task 142 (L1): the scope the Assigned-To materializer is resolved from after a root is
    /// created. Optional so a host composing the tool framework without the external-access module still resolves this
    /// handler (CLAUDE.md §10 F.1); the materializer itself is looked up with GetService and skipped when absent.</param>
    /// <param name="recordCreation">Field-mapping-server-write-path-r1 task 017 (2d-3): the ONE server create every owned
    /// create goes through, as the caller. Scoped and registered unconditionally (OfficeModule); this handler is scoped too.</param>
    /// <param name="requests">bff-performance-r1 task 011: the request whose table-metadata reads are shared
    /// (<see cref="ChatToolMetadataReads"/>). Registered by AddToolFramework (AddHttpContextAccessor); optional so a test
    /// composition keeps compiling — absent, each call keeps a memo of its own.</param>
    public DataverseCreateRecordHandler(
        IDataverseUserClient dataverse,
        ILogger<DataverseCreateRecordHandler> logger,
        HandoffUrlBuilder handoffUrlBuilder,
        Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver ownership,
        Sprk.Bff.Api.Services.Ai.Membership.IIdentityNormalizationService identity,
        RecordCreationService recordCreation,
        IServiceScopeFactory? scopes = null,
        IHttpContextAccessor? requests = null)
    {
        _scopes = scopes;
        _requests = requests;
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _handoffUrlBuilder = handoffUrlBuilder ?? throw new ArgumentNullException(nameof(handoffUrlBuilder));
        // Task 146 r2 (S1 / G5): both unconditionally registered (MetadataServiceExtensions / GraphModule), so this
        // handler's tool-framework registration gains no asymmetric dependency (CLAUDE.md §10 F.1).
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        // Owner round 7 item 3: the caller's LINKED contact (task 141) names them in a contact-typed "for" column.
        // Unconditionally registered (MembershipModule), so no asymmetric registration (CLAUDE.md §10 F.1).
        _identity = identity ?? throw new ArgumentNullException(nameof(identity));
        // Task 017 (2d-3): the plan, the owner, the isolated root's completion and every post-create step are the service's.
        _recordCreation = recordCreation ?? throw new ArgumentNullException(nameof(recordCreation));
    }

    /// <inheritdoc />
    public string HandlerId => HandlerIdValue;

    /// <inheritdoc />
    public ToolHandlerMetadata Metadata { get; } = new(
        Name: "Dataverse Create Record",
        // FR-A-01 (AIR2-020): mirror of the authored sprk_description in infra/dataverse/sprk_analysistool-dataverse-create-record-row.json — keep byte-equal; edit the JSON, not this literal.
        Description: @"Inserts one row into a Dataverse table under the calling user's permissions and returns the created record id as a citable path (tables/{table}/records/{guid}). Call dataverse.describe first if the table's schema is unknown — do NOT guess column logical names from display names. Values: strings/numbers/booleans for simple fields; numeric option values for choice columns (NEVER labels — use dataverse.describe to find the numeric values); comma-separated numeric values for multi-select choice; lookup fields as {""relatedTable"": ""..."", ""recordId"": ""guid""} — recordId is REQUIRED: resolve the target record's GUID FIRST via dataverse.search_data or dataverse.read_query IN THE SAME TURN you draft the proposal, BEFORE asking the user to confirm; a lookup without recordId is rejected. NEVER use OData annotations as item keys — no '@odata.bind', no '@' or '.' in any key: the ONLY way to set a lookup on this transport is the {relatedTable, recordId} object form, and choice columns take plain numeric values. If you cannot resolve a GUID for an optional lookup or the numeric value for an optional choice, OMIT that column and mention the value in a text column instead — never guess. sprk_matter write contract (from live metadata — verify anything else with dataverse.describe): sprk_mattername (text, REQUIRED); sprk_matterdescription (multiline text); sprk_mattertype is a LOOKUP to sprk_mattertype_ref and sprk_practicearea is a LOOKUP to sprk_practicearea_ref — resolve the reference row's GUID via dataverse.read_query first and send {""relatedTable"":""sprk_mattertype_ref"",""recordId"":""guid""} (same pattern for practice area with sprk_practicearea_ref), or OMIT the column and put the value in sprk_matterdescription. Records you create belong to the calling user automatically — never set owner/assignee columns for the requesting user themselves. The platform numbers matters, projects, budgets and events itself: sprk_matternumber, sprk_projectnumber, sprk_budgetnumber and sprk_eventnumber are set by the server, so NEVER send any of them (a create that names one is refused before anything is written). HARD RULE — sprk_document creates are BLOCKED: this tool REJECTS any create on the sprk_document table before anything is written (VALIDATION_FAILED). Spaarke document records require the full ingestion pipeline (file upload → SharePoint Embedded storage → document profile → indexing) that only the Document Upload wizard drives; no chat tool can upload file content. Never attempt or retry a sprk_document create — no argument change makes it valid. If asked to create a document or save chat output 'to documents', say honestly that documents can't be created from chat and point the user to the Document Upload wizard (or offer an alternative: work with a file uploaded into this chat, create a task, draft an email, or open a workspace tab). WRITE tool: executes with the user's own privileges; if the user cannot create rows in the table, the call fails with their access error. Spaarke entity map: 'matter' = sprk_matter (name column sprk_mattername), 'project' = sprk_project (sprk_projectname), 'document' = sprk_document (sprk_documentname — creation BLOCKED on this tool, Document Upload wizard only); people = contact, companies = account.",
        Version: "1.0.0",
        SupportedInputTypes: new[] { "text/plain" },
        Parameters: new[]
        {
            new ToolParameterDefinition(
                "tablename",
                "The logical (schema) name of the table to insert into (e.g. 'account', 'sprk_event'). " +
                "Use dataverse.describe with path 'tables/' to find logical names.",
                ToolParameterType.String,
                Required: true),
            new ToolParameterDefinition(
                "item",
                "Record field values as key-value pairs. Keys are PLAIN column logical names from dataverse.describe — " +
                "NEVER OData annotations ('sprk_column@odata.bind' is invalid on this transport and is rejected). " +
                "Values: strings, numbers, or booleans for simple fields. For lookup/customer fields use an object: " +
                "{\"relatedTable\": \"account\", \"name\": \"Contoso Ltd\", \"recordId\": \"guid\"} — recordId is " +
                "REQUIRED on this transport (resolve it first via dataverse.search_data / dataverse.read_query; " +
                "never send a lookup with only a name). For choice fields use the numeric option value, never the " +
                "label. For multi-select choice use comma-separated values like \"100000002,100000004\". Omit any " +
                "optional column whose value you cannot resolve precisely rather than guessing.",
                ToolParameterType.Object,
                Required: true)
        });

    /// <inheritdoc />
    public IReadOnlyList<ToolType> SupportedToolTypes { get; } = new[] { ToolType.Custom };

    /// <inheritdoc />
    public InvocationContextKind SupportedInvocationContexts => InvocationContextKind.Chat;

    /// <inheritdoc />
    public ToolValidationResult Validate(ToolExecutionContext context, AnalysisTool tool) =>
        ToolValidationResult.Failure(
            "DataverseCreateRecordHandler is chat-context-only (agent-loop tool). Playbook-context invocation is unsupported.");

    /// <inheritdoc />
    public Task<ToolResult> ExecuteAsync(ToolExecutionContext context, AnalysisTool tool, CancellationToken cancellationToken) =>
        Task.FromResult(ToolResult.Error(
            HandlerId, tool.Id, tool.Name,
            "DataverseCreateRecordHandler is chat-context-only (agent-loop tool). Playbook-context invocation is unsupported.",
            ToolErrorCodes.ValidationFailed));

    /// <inheritdoc />
    public ToolValidationResult ValidateChat(ChatInvocationContext context, AnalysisTool tool)
    {
        if (string.IsNullOrWhiteSpace(context.TenantId))
            return ToolValidationResult.Failure("TenantId is required.");

        if (!TryParseArgs(context.ToolArgumentsJson, out var tablename, out var item, out var error))
            return ToolValidationResult.Failure(error!);

        // Task 133: the creator column is server-stamped — refused pre-suspend, so no confirm dialog is shown for a
        // create that can never run.
        if (RecordCreatorPerson.IsNamedIn(item))
            return ToolValidationResult.Failure(CreatorPersonColumnRefusal);

        // R5-E HARD RULE: sprk_document creates never execute. This ValidateChat now runs at
        // TWO points on the gated path, so the rejection fires before any Dataverse wire call on
        // every path: (1) AIR2-034 (FR-A1-05) PRE-SUSPEND — SideEffectGateAIFunction runs it via
        // ToolHandlerToAIFunctionAdapter.ValidateForGate BEFORE suspending, so a doomed
        // sprk_document create renders this honest ❌ + affordance and is NEVER shown a confirm
        // dialog (no Confirm→❌ dead-end); and (2) the gate-resume leg (TypedHandlerResumeExecutor)
        // re-runs it under the confirming user's OBO scope BEFORE ExecuteChatAsync (defense in
        // depth / TOCTOU). AIR2-040 (FR-A1-11): the refusal carries a server-composed, host-scoped
        // Document Upload deep-link — the block itself is unconditional and unaffected by the affordance.
        if (string.Equals(tablename, BlockedTableLogicalName, StringComparison.Ordinal))
            return ToolValidationResult.Failure(BuildBlockedMessageWithAffordance(context.MatterId));

        // ebilling-r1 task 096b (EB-D-201): an invoice is created only by submission, the same hard block.
        if (IsInvoiceCreate(tablename))
            return ToolValidationResult.Failure(InvoiceCreateBlockedMessage(tablename));

        // ebilling-r1 review of f758480f3c (2026-10-30): server-written e-billing rows, the same hard block.
        if (ServerWrittenInvoiceFamilyTables.Contains(tablename))
            return ToolValidationResult.Failure(ServerWrittenInvoiceFamilyCreateBlockedMessage(tablename));

        // Task 042c fix round 4 (owner decision D-204): created only by their writers, the same hard block (and, task 164a-1, an
        // invoice line, whose generic create alone is refused).
        if (IsCreatedOnlyByItsWriter(tablename))
            return ToolValidationResult.Failure(CreatedOnlyByItsWriterCreateBlockedMessage(tablename));

        // A message is created only by the services that own message rows, the same hard block; email.draft drafts one.
        if (RecordTableRules.RefuseMessageCreate(tablename) is { } messageCreate)
            return ToolValidationResult.Failure(MessageCreateBlockedMessage(messageCreate));

        // Task 017 review F-2 (AIR2-034): a column the service refuses at step 2 is refused before the dialog, not after the
        // user confirms it.
        if (BlockedColumnBeforeSuspend(tablename, item) is { } blocked)
            return ToolValidationResult.Failure(blocked);

        return ToolValidationResult.Success();
    }

    /// <inheritdoc />
    /// <remarks>
    /// #2485: the refusal <see cref="ValidateChat"/> cannot make without a read — a table the service does not create
    /// (<see cref="RecordTableRules.Find"/> has no rule for it) whose rows have an owner, so the create would take the owned path
    /// (<see cref="OwnedChildWrite.PathFor"/>) and be refused after the confirmation. Asked as the caller, in the words of that
    /// refusal. A registered table and a per-user table are answered without a read. A thread is refused only when it is filed
    /// (unfiled, it keeps its creator and is created as the user), so its item is mapped first. A table or an item that cannot be
    /// read is no proof, so it keeps its dialog and the post-confirm check decides.
    /// </remarks>
    public async ValueTask<ToolValidationResult> ValidateChatBeforeConfirmAsync(
        ChatInvocationContext context, AnalysisTool tool, CancellationToken cancellationToken)
    {
        if (!TryParseArgs(context.ToolArgumentsJson, out var tablename, out var item, out _)
            || RecordTableRules.Find(tablename) is not null
            || OwnedChildWrite.PerUserTables.Contains(tablename))
        {
            return ToolValidationResult.Success();
        }

        var metadata = ChatToolMetadataReads.For(_dataverse, _requests);
        var table = await metadata.GetAsync(TableMetadataPath(tablename), cancellationToken).ConfigureAwait(false);
        if (table is not { IsSuccess: true, Body: { } body }
            || GetString(body, "OwnershipType") is not { } ownershipType
            || !OwnedChildWrite.HasRowOwner(ownershipType))
        {
            return ToolValidationResult.Success();
        }

        if (OwnedChildWrite.KeepsItsCreatorWhenUnfiled(tablename))
        {
            var mapped = await DataverseWriteItemMapper.MapAsync(metadata, tablename, item, cancellationToken).ConfigureAwait(false);
            if (mapped.ValidationError is not null || mapped.ClientFailure is not null
                || OwnedChildWrite.PathFor(tablename, mapped.Item!, ownershipType) != OwnedChildWrite.WritePath.Owned)
            {
                return ToolValidationResult.Success();
            }
        }

        return ToolValidationResult.Failure(
            RefusalText(RecordCreationRefusal.TableUnsupported(tablename), tablename, correlationId: string.Empty));
    }

    /// <summary>The one table-metadata read of this tool, before and after the confirmation.</summary>
    private static string TableMetadataPath(string tablename) =>
        $"EntityDefinitions(LogicalName='{tablename}')?$select=EntitySetName,PrimaryIdAttribute,OwnershipType";

    /// <summary>
    /// Task 017 review F-2 (AIR2-034: a create that can never succeed is refused before it suspends): the text of the refusal
    /// <see cref="RecordCreationService"/> gives at step 2 for a column the server owns (the autonumber, a root's container /
    /// secure business unit / Access Permission, the owner and audit columns), or null when the pre-check cannot PROVE the
    /// refusal. It asks the service's own pure rule (<see cref="RecordCreationService.CallerBlockedColumnRefusal"/>) and words
    /// it as the post-confirm refusal is (<see cref="RefusalText"/>) — only the timing changes.
    /// </summary>
    /// <remarks>
    /// <para>Proof is limited to what needs no I/O. A registered table (<see cref="RecordTableRules.Find"/>) is the service's;
    /// a table outside the registry is refused as <c>table_unsupported</c> only if it is team- or user-owned, which is table
    /// metadata and not known here (an organisation-owned table is a valid run-as-user create):
    /// <see cref="ValidateChatBeforeConfirmAsync"/> reads it and refuses before the dialog. A per-user table and a communication or thread (unfiled, it keeps its creator) may take the run-as-user path
    /// (<see cref="OwnedChildWrite.PathFor"/>), where the service is not asked, so they are not pre-refused either — except
    /// for a BFF-owned communication column (fm task 054b), which every create path refuses.</para>
    /// </remarks>
    internal static string? BlockedColumnBeforeSuspend(string tablename, JsonElement item)
    {
        // fm task 054b: a BFF-owned column of a communication or its thread is refused on every create path (the run-as-user
        // POST and the one server create alike), so it is proven here — before the per-user / keeps-its-creator exit below.
        if (item.ValueKind == JsonValueKind.Object
            && InheritedAccessPermission.BffOwnedCommunicationColumnIn(tablename, item.EnumerateObject().Select(p => p.Name))
                is { } bffColumn)
        {
            return RefusalText(BffOwnedColumnRefusal(bffColumn), tablename, correlationId: string.Empty);
        }

        if (item.ValueKind != JsonValueKind.Object
            || RecordTableRules.Find(tablename) is not { } rule
            || OwnedChildWrite.PerUserTables.Contains(tablename)
            || OwnedChildWrite.KeepsItsCreatorWhenUnfiled(tablename))
        {
            return null;
        }

        // The mapper's own spelling of a column name (DataverseWriteItemMapper: trimmed, lower-cased).
        var columns = item.EnumerateObject().Select(p => p.Name.Trim().ToLowerInvariant()).ToList();
        return RecordCreationService.CallerBlockedColumnRefusal(rule, RecordCreationService.NounOf(tablename), columns) is { } refusal
            ? RefusalText(refusal, tablename, correlationId: string.Empty)
            : null;
    }

    /// <summary>
    /// fm task 054b: the refusal for a model item naming a BFF-owned column of a communication or its thread
    /// (<see cref="InheritedAccessPermission.BffOwnedCommunicationColumns"/>), in the words of the service's step-2 refusal
    /// (<see cref="RecordCreationService.CallerBlockedColumnRefusal"/>). Asked before the confirm dialog and again before the
    /// run-as-user POST.
    /// </summary>
    private static RecordCreationRefusal BffOwnedColumnRefusal(string column) =>
        new(RecordCreationRefusalKind.BlockedColumn, RecordCreationRefusal.BlockedColumnCode,
            $"Column '{column}' is set by the server on a record the application creates for you — omit it.");

    /// <inheritdoc />
    public async Task<ToolResult> ExecuteChatAsync(
        ChatInvocationContext context,
        AnalysisTool tool,
        CancellationToken cancellationToken)
    {
        var startedAt = DateTimeOffset.UtcNow;
        var stopwatch = Stopwatch.StartNew();

        if (!TryParseArgs(context.ToolArgumentsJson, out var tablename, out var item, out var parseError))
        {
            return Error(tool, parseError!, ToolErrorCodes.ValidationFailed, startedAt);
        }

        // Task 133 (defense in depth — ValidateChat already rejects): the creator column is server-stamped.
        if (RecordCreatorPerson.IsNamedIn(item))
        {
            return LogOutcome(context, tablename,
                Error(tool, CreatorPersonColumnRefusal, ToolErrorCodes.ValidationFailed, startedAt), stopwatch);
        }

        // R5-E HARD RULE (defense in depth — ValidateChat already rejects): sprk_document
        // creates are blocked BEFORE any Dataverse call. TryParseArgs lower-cases the
        // table name, so casing variants cannot slip past. AIR2-040 (FR-A1-11): same
        // affordance-carrying refusal as ValidateChat, for parity on this defense-in-depth path.
        if (string.Equals(tablename, BlockedTableLogicalName, StringComparison.Ordinal))
        {
            return LogOutcome(context, tablename,
                Error(tool, BuildBlockedMessageWithAffordance(context.MatterId), ToolErrorCodes.ValidationFailed, startedAt),
                stopwatch);
        }

        // ebilling-r1 task 096b (EB-D-201; defense in depth — ValidateChat already rejects): an invoice is created only by submission.
        if (IsInvoiceCreate(tablename))
        {
            return LogOutcome(context, tablename,
                Error(tool, InvoiceCreateBlockedMessage(tablename), ToolErrorCodes.ValidationFailed, startedAt),
                stopwatch);
        }

        // ebilling-r1 review of f758480f3c (defense in depth — ValidateChat already rejects): server-written e-billing rows.
        if (ServerWrittenInvoiceFamilyTables.Contains(tablename))
        {
            return LogOutcome(context, tablename,
                Error(tool, ServerWrittenInvoiceFamilyCreateBlockedMessage(tablename), ToolErrorCodes.ValidationFailed, startedAt),
                stopwatch);
        }

        // Task 042c fix round 4 (defense in depth — ValidateChat already rejects): created only by their writers (and, task
        // 164a-1, an invoice line).
        if (IsCreatedOnlyByItsWriter(tablename))
        {
            return LogOutcome(context, tablename,
                Error(tool, CreatedOnlyByItsWriterCreateBlockedMessage(tablename), ToolErrorCodes.ValidationFailed, startedAt),
                stopwatch);
        }

        // Defense in depth (ValidateChat already rejects): a message is created only by the services that own message rows.
        if (RecordTableRules.RefuseMessageCreate(tablename) is { } messageCreate)
        {
            return LogOutcome(context, tablename,
                Error(tool, MessageCreateBlockedMessage(messageCreate), ToolErrorCodes.ValidationFailed, startedAt),
                stopwatch);
        }

        try
        {
            // Entity-set + primary-id resolution under the USER's token (read-handler pattern):
            // a table invisible to the user 404s here, BEFORE any write is attempted. Task 011: this call's metadata reads (this
            // one and the write mapper's) are asked once per request (ChatToolMetadataReads); every other read, each access
            // check and the create stay on the caller's own client.
            var metadata = ChatToolMetadataReads.For(_dataverse, _requests);
            var metaResponse = await metadata.GetAsync(
                TableMetadataPath(tablename),
                cancellationToken).ConfigureAwait(false);
            if (!metaResponse.IsSuccess)
            {
                return LogOutcome(context, tablename, MapClientError(tool, metaResponse, startedAt), stopwatch);
            }
            var entitySetName = GetString(metaResponse.Body!.Value, "EntitySetName");
            var primaryIdAttribute = GetString(metaResponse.Body!.Value, "PrimaryIdAttribute");
            var ownershipType = GetString(metaResponse.Body!.Value, "OwnershipType");
            if (entitySetName is null || primaryIdAttribute is null)
            {
                return LogOutcome(context, tablename,
                    Error(tool, $"Table '{tablename}' has no entity-set / primary-id metadata.", ToolErrorCodes.InternalError, startedAt),
                    stopwatch);
            }

            // Task 039 review R7 (FR-38): on a search-indexed table both index columns are the SERVER's (step 8 of the create
            // writes them), so the model's item has them dropped BEFORE it is mapped — never refused, as the chat UPDATE does. The
            // service strips the same columns from the mapped item, but by then a lookup the mapper cannot read (a malformed
            // recordId) has already failed the whole create.
            // Task 019 review: removed WITHOUT logging - the update helper logs at once, with no record id and no applied index,
            // and even when the value equals the one step 8 applies. The drops go to the service with the request, which logs
            // them at step 12 (record id, applied index, only when they differ).
            var searchIndexDrops = new List<RecordTableRules.DroppedSearchIndexValue>();
            if (RecordTableRules.OwnsSearchIndex(tablename))
                item = RecordTableRules.WithoutSearchIndex(item, RecordTableRules.SearchIndexOriginCaller, searchIndexDrops);

            var mapped = await DataverseWriteItemMapper.MapAsync(metadata, tablename, item, cancellationToken).ConfigureAwait(false);
            if (mapped.ValidationError is not null)
            {
                return LogOutcome(context, tablename, Error(tool, mapped.ValidationError, ToolErrorCodes.ValidationFailed, startedAt), stopwatch);
            }
            if (mapped.ClientFailure is not null)
            {
                return LogOutcome(context, tablename, MapClientError(tool, mapped.ClientFailure, startedAt), stopwatch);
            }

            // Owner round 7 item 3 (G5 for every create; §6.5 path B): checked as the caller, created by the application
            // owned by the resolver's team, the caller named in the table's "for" column. The creator is kept only where
            // the resolver's own rules keep it (OwnedChildWrite.PathFor).
            if (OwnedChildWrite.PathFor(tablename, mapped.Item!, ownershipType) == OwnedChildWrite.WritePath.Owned)
            {
                var (forMapped, serverSet, forFailure) = await WithForPersonAsync(
                    tablename, item, mapped.Item!, cancellationToken).ConfigureAwait(false);
                if (forFailure is not null)
                {
                    return LogOutcome(context, tablename, MapClientError(tool, forFailure, startedAt), stopwatch);
                }

                // Field-mapping-server-write-path-r1 task 017 (2d-3): the ONE server create, as the caller (ADR-028). Every
                // payload check (AppendTo on every record the row names, the invoice-family rule), the secure-create plan
                // (task 158: a work assignment or project under a secure record is created INTO isolation), the owner, the
                // I-1 stamp and I-16 in the create body (step 10), the isolated root's completion, the "Assigned *" grants and
                // the sharee mirror run there, once. The "for" person stays here (the service writes no "for" column): the
                // caller named in it is SERVER-set, so it costs no AppendTo — the request's ServerSetLookupColumns, as before.
                // A refusal or a fault creates nothing; there is no fallback create (NFR-01).
                var outcome = await _recordCreation.CreateAsync(
                        new RecordCreationRequest(tablename, new RecordCreationPayload.Mapped(forMapped))
                        {
                            ServerSetLookupColumns = serverSet,
                            CorrelationId = context.DecisionId.ToString("N"),
                            // Task 017 r3 (UAC-r2 F1): as before the service and as every other AI-tool write - no grantor, so
                            // an external "Assigned To" contact gets the grant but no invitation attributed to the confirming user.
                            Grantor = AssignedAccessGrantor.None,
                            PreDroppedSearchIndex = searchIndexDrops,
                        },
                        RecordCreationPrincipal.ForCaller(_dataverse, CallerObjectId(context)),
                        cancellationToken)
                    .ConfigureAwait(false);

                return LogOutcome(context, tablename,
                    OwnedCreateResult(tool, tablename, forMapped, outcome, startedAt), stopwatch);
            }

            // fm task 054b: a communication's participants and thread lookup, and a thread's type and default flag, are the BFF's
            // own (InheritedAccessPermission.BffOwnedCommunicationColumns): the run-as-user create below never takes one from the
            // model's item. The same words as the service's step-2 refusal (RecordCreationService.CallerBlockedColumnRefusal).
            if (InheritedAccessPermission.BffOwnedCommunicationColumnIn(tablename, mapped.Item!.Columns) is { } bffColumn)
            {
                var blocked = BffOwnedColumnRefusal(bffColumn);
                return LogOutcome(context, tablename,
                    Error(tool, RefusalText(blocked, tablename, context.DecisionId.ToString("N")), RefusalErrorCode(blocked), startedAt),
                    stopwatch);
            }

            // A create that keeps its creator (per-user / unfiled communication / no user-team ownership) filed under a
            // SECURE record cannot be re-owned here and must not sit in the caller's ordinary business unit: refused
            // (fail closed). Filed under ordinary records — or under nothing — it stays a run-as-user create.
            if (await RefuseSecureFilingAsync(tool, tablename, mapped.Item!, context, startedAt, cancellationToken)
                    .ConfigureAwait(false) is { } refusal)
            {
                return LogOutcome(context, tablename, refusal, stopwatch);
            }

            // Prefer: return=representation so the created row (incl. primary id) comes back
            // without a second GET — task-008 review knob on PostAsync.
            var response = await _dataverse.PostAsync(
                $"/api/data/v9.2/{entitySetName}",
                mapped.Item!.JsonBody,
                preferRepresentation: true,
                cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccess)
            {
                // Privilege-denied create surfaces the USER's own access error — never escalates.
                return LogOutcome(context, tablename, MapClientError(tool, response, startedAt), stopwatch);
            }

            // A run-as-user create has no step 12 and no step 8: the index columns are simply not written, so the drop is logged
            // here (no applied index, so "unchanged"). Only after the POST succeeded: a refused or failed create dropped nothing.
            if (searchIndexDrops.Count > 0)
            {
                RecordTableRules.LogSearchIndexDropped(
                    _logger, tablename, recordId: null, searchIndexDrops, applied: null, context.DecisionId.ToString("N"));
            }

            var warnings = new List<string>();
            Guid? createdId = null;
            if (response.Body is { } body &&
                body.ValueKind == JsonValueKind.Object &&
                body.TryGetProperty(primaryIdAttribute, out var idProp) &&
                idProp.ValueKind == JsonValueKind.String &&
                Guid.TryParse(idProp.GetString(), out var parsedId))
            {
                createdId = parsedId;
            }
            else
            {
                warnings.Add("The record was created but Dataverse did not echo the created row; the record id could not be determined. " +
                             "Use dataverse.search_data or dataverse.read_query to locate the new record.");
            }

            // Task 142 (L1, owner Q5 + R3): a created project/matter/work assignment's "Assigned *" contacts get their
            // Collaborate grant or share now. After the create committed; never throws, never fails this create.
            if (createdId is { } createdRoot)
            {
                await Sprk.Bff.Api.Services.ExternalAccess.AssignedAccessMaterializer.RunAfterWriteAsync(
                    _scopes, tablename, createdRoot, writtenColumns: null, grantorOid: null, _logger, cancellationToken)
                    .ConfigureAwait(false);
            }

            var citationPath = createdId.HasValue
                ? DataverseRecordCitations.RecordPath(tablename, createdId.Value)
                : null;

            var result = ToolResult.Ok(
                HandlerId, tool.Id, tool.Name,
                data: new
                {
                    tool = DataverseToolNames.CreateRecord,
                    tablename,
                    recordId = createdId?.ToString("D"),
                    path = citationPath,
                    columnsSet = mapped.Item.Columns,
                    columnCount = mapped.Item.Columns.Count
                },
                summary: createdId.HasValue
                    ? $"Created record {createdId:D} in '{tablename}' ({mapped.Item.Columns.Count} columns set, under the calling user's permissions)."
                    : $"Created a record in '{tablename}' ({mapped.Item.Columns.Count} columns set); id not echoed.",
                confidence: 1.0,
                execution: Timed(startedAt),
                warnings: warnings);

            if (createdId.HasValue)
            {
                result = result with
                {
                    Metadata = new Dictionary<string, object?>
                    {
                        [ToolResultMetadataKeys.Citations] = new[] { DataverseRecordCitations.ForRecord(tablename, createdId.Value) },
                        // R4-6: user-facing outcome sentence (the transcript ✅ message renders
                        // this verbatim — no instruction-to-model text). R4-3: the record
                        // reference the gate-resume seam composes the clickable MDA link from.
                        [ToolResultMetadataKeys.UserSummary] =
                            $"Record created in '{tablename}' (id {createdId:D}).",
                        [ToolResultMetadataKeys.CreatedRecord] = new ToolCreatedRecord(tablename, createdId.Value)
                    }
                };
            }

            return LogOutcome(context, tablename, result, stopwatch);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Error(tool, "dataverse.create_record was cancelled.", ToolErrorCodes.Cancelled, startedAt);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "[dataverse.create_record] failed decisionId={DecisionId}: {ErrorType}",
                context.DecisionId, ex.GetType().Name);
            return Error(tool, "dataverse.create_record failed unexpectedly.", ToolErrorCodes.InternalError, startedAt);
        }
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    /// <summary>The caller's Entra object id (the chat context's <c>oid</c>), when known.</summary>
    private static Guid? CallerObjectId(ChatInvocationContext context) =>
        Guid.TryParse(context.UserId, out var oid) && oid != Guid.Empty ? oid : null;

    /// <summary>
    /// Owner round 7 item 3: the item with the caller named in the table's "for" column
    /// (<see cref="OwnedChildWrite.ForPersonColumns"/>) — re-mapped, so the column's navigation property comes from metadata
    /// like any other lookup — and that column as SERVER-set (it names the caller, so it costs no AppendTo check). A value
    /// the request supplies is never overwritten; a caller with no linked contact (task 141) leaves a contact column blank
    /// (logged). Nothing is added for a table with no "for" column.
    /// </summary>
    private async Task<(DataverseWriteItemMapper.MappedItem Item, IReadOnlySet<string>? ServerSet, DataverseUserResponse? Failure)>
        WithForPersonAsync(string tablename, JsonElement item, DataverseWriteItemMapper.MappedItem mapped, CancellationToken ct)
    {
        if (OwnedChildWrite.ForPersonColumns.GetValueOrDefault(tablename) is not { } forColumn
            || OwnedChildWrite.Sets(item, forColumn.Column))
        {
            return (mapped, null, null);
        }

        var me = await CallerWriteAuthorization.WhoAmIAsync(_dataverse, ct).ConfigureAwait(false);
        if (me.Failure is { } failure)
            return (mapped, null, failure);

        Guid? person = me.SystemUserId;
        if (string.Equals(forColumn.RelatedTable, "contact", StringComparison.OrdinalIgnoreCase))
        {
            person = await LinkedContactAsync(me.SystemUserId, ct).ConfigureAwait(false);
            if (person is null)
            {
                _logger.LogWarning(
                    "assigned_unset: entity={Entity} column={Column} reason=caller_has_no_linked_contact — the record is created "
                    + "owned by its team with the 'for' column blank (never a team, never an email match; task 146 b2)",
                    tablename, forColumn.Column);
                return (mapped, null, null);
            }
        }

        // Task 011: the re-map re-reads the table's relationships, which the first map read in this request (ChatToolMetadataReads).
        var remapped = await DataverseWriteItemMapper.MapAsync(
            ChatToolMetadataReads.For(_dataverse, _requests), tablename, OwnedChildWrite.WithLookup(item, forColumn.Column, forColumn.RelatedTable, person.Value), ct)
            .ConfigureAwait(false);
        if (remapped.ClientFailure is { } remapFailure)
            return (mapped, null, remapFailure);
        if (remapped.Item is null)
        {
            // The table's metadata does not carry the column as a lookup of that table: create without it (logged).
            _logger.LogWarning(
                "assigned_unset: entity={Entity} column={Column} reason=column_not_mapped — {Error}",
                tablename, forColumn.Column, remapped.ValidationError);
            return (mapped, null, null);
        }

        return (remapped.Item, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { forColumn.Column }, null);
    }

    /// <summary>The caller's LINKED contact (task 141's <c>PersonIdentity.ContactId</c>) — never an email match; null when
    /// there is none or it cannot be read.</summary>
    private async Task<Guid?> LinkedContactAsync(Guid systemUserId, CancellationToken ct)
    {
        try
        {
            var person = await _identity.ResolveAsync(systemUserId, ct).ConfigureAwait(false);
            return person.ContactId is { } contactId && contactId != Guid.Empty ? contactId : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[dataverse.create_record] the caller's linked contact could not be resolved");
            return null;
        }
    }

    /// <summary>The tool result of an owned (G5) create through <see cref="RecordCreationService"/>: the same success shape as a
    /// run-as-user create, or the service's refusal in this tool's EXISTING error codes (<see cref="RefusalErrorCode"/>) with
    /// the shared map's text, or — an isolated root whose securing did not finish — today's error with its reason code.</summary>
    internal ToolResult OwnedCreateResult(
        AnalysisTool tool, string tablename, DataverseWriteItemMapper.MappedItem item, RecordCreationOutcome outcome,
        DateTimeOffset startedAt)
    {
        // Task 158 r1 (owner round 31 item 2): created into isolation, but it could not be shared to the caller — the row was
        // deleted again, so the create is refused (never a row nobody can open), with provisioning's reason code as before.
        if (outcome.Refusal is not null && outcome.IsolatedCompletion is { RowRemoved: true } removed)
        {
            return Error(tool,
                $"The record was NOT created: a '{tablename}' filed under a secure record is created secure and shared to you, " +
                $"and that share could not be made ({removed.ReasonCode}), so the new record was removed again. " +
                "Nothing was created.",
                removed.ReasonCode ?? ToolErrorCodes.InternalError, startedAt);
        }

        if (outcome.Refusal is { } refusal)
        {
            return Error(tool, RefusalText(refusal, tablename, outcome.CorrelationId), RefusalErrorCode(refusal), startedAt);
        }

        if (outcome.CreatedId is not { } createdId)
        {
            // Neither a row nor a refusal: never a success (fail closed).
            return Error(tool, "The record was NOT created.", ToolErrorCodes.InternalError, startedAt);
        }

        // Created into isolation, NOT shared to the caller, and the delete failed too: say exactly that (task 158 r1; the
        // service reports provisioning's answer on IsolatedCompletion, task 017 2d-3).
        // Task 158 r1c-v1 (verifier item 7): a self-heal is promised only when the job can deliver it — never after
        // provisioning REFUSED (e.g. the caller walled off between the plan and the provisioning), which every run refuses again.
        if (outcome.IsolatedCompletion is { RowStranded: true } stranded)
        {
            return Error(tool,
                $"Record {createdId:D} was created in '{tablename}' as a secure record, but it could not be shared to you and " +
                $"could not be removed again ({stranded.ReasonCode}). " +
                (stranded.CompletesAutomatically
                    ? "It is shared to you automatically once that step succeeds (it is retried every few minutes); until then " +
                      "only an administrator can open it."
                    : "It will not be shared to you automatically: only an administrator can open it, and an administrator needs " +
                      "to review and remove it."),
                stranded.ReasonCode ?? ToolErrorCodes.InternalError, startedAt);
        }

        // Created secure and shared to the caller, but a later step (its own container, its parents' sharees) did not complete
        // — never reported as a plain success (ADR-003). (Shared to the caller means provisioning got past its refusals — every
        // refusal comes before the creator's share — so what is left is a fault the job retries: the promise below holds.)
        if (outcome.IsolatedCompletion is { IsComplete: false } unfinished)
        {
            return Error(tool,
                $"Record {createdId:D} was created in '{tablename}' as a secure record shared to you, but securing it could not " +
                $"be finished yet ({unfinished.ReasonCode}). It is completed automatically within a few minutes; " +
                "until then only you (and the people already given access) can open it.",
                unfinished.ReasonCode ?? ToolErrorCodes.InternalError, startedAt);
        }

        // Task 037 (fix round 1): what the row was WRITTEN with — a copied default the create filled (a work assignment's
        // Assigned To) is reported as set, never as left blank.
        var written = WrittenColumnsOf(item, outcome.WrittenColumns);
        return ToolResult.Ok(
            HandlerId, tool.Id, tool.Name,
            data: new
            {
                tool = DataverseToolNames.CreateRecord,
                tablename,
                recordId = createdId.ToString("D"),
                path = DataverseRecordCitations.RecordPath(tablename, createdId),
                columnsSet = written,
                columnCount = written.Count
            },
            summary: $"Created record {createdId:D} in '{tablename}' ({written.Count} columns set). It is owned by the " +
                     "team of the record it is filed under (or the calling user's own team), checked against the calling " +
                     "user's permissions.",
            confidence: 1.0,
            execution: Timed(startedAt),
            warnings: outcome.Warnings.Count > 0 ? outcome.Warnings : null) with
        {
            Metadata = new Dictionary<string, object?>
            {
                [ToolResultMetadataKeys.Citations] = new[] { DataverseRecordCitations.ForRecord(tablename, createdId) },
                [ToolResultMetadataKeys.UserSummary] = $"Record created in '{tablename}' (id {createdId:D}).",
                [ToolResultMetadataKeys.CreatedRecord] = new ToolCreatedRecord(tablename, createdId)
            }
        };
    }

    /// <summary>
    /// Task 017 (2d-3; ADR-019, NFR-07): the tool error code of a <see cref="RecordCreationService"/> refusal — by KIND, each
    /// to the code this tool gave the same refusal before it moved onto the service (the Office precedent,
    /// <c>OfficeService.MapQuickCreateRefusal</c>). A Dataverse failure asked as the caller keeps its own code (as
    /// <see cref="MapClientError"/> did); the caller's rights, a server-owned column and a record they may not file under are
    /// <see cref="DataverseUserClientErrorCodes.AccessDenied"/> (<c>CallerWriteAuthorization</c>'s <c>Denied</c>); a payload
    /// the service refuses, a secure filing this path may not make, and an I-1 stamp that cannot be derived are
    /// <see cref="ToolErrorCodes.ValidationFailed"/>; a pre-write rule, the secure-create plan, the resolver and provisioning
    /// keep their own stable codes; a fault (<see cref="RecordCreationRefusalKind.Unavailable"/>, the I-1 stamp's included) and
    /// a create with no decision are <see cref="ToolErrorCodes.InternalError"/>, as the old core's throw was.
    /// </summary>
    internal static string? RefusalErrorCode(RecordCreationRefusal refusal)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        return refusal switch
        {
            { Kind: RecordCreationRefusalKind.PrincipalUnresolved or RecordCreationRefusalKind.Upstream, ClientFailure.ErrorCode: { } own }
                when !string.IsNullOrWhiteSpace(own) => own,
            // Task 017 review F-6 (NFR-07): a Dataverse failure that names no code was passed through as it was (MapClientError
            // gave the result the failure's own ErrorCode, null included), never as a code of this tool's own.
            { Kind: RecordCreationRefusalKind.Upstream, ClientFailure: { } nameless } => nameless.ErrorCode,
            { Kind: RecordCreationRefusalKind.PrincipalUnresolved } => DataverseUserClientErrorCodes.AccessDenied,
            { Kind: RecordCreationRefusalKind.NotFoundOrDenied or RecordCreationRefusalKind.BlockedColumn } =>
                DataverseUserClientErrorCodes.AccessDenied,
            { Kind: RecordCreationRefusalKind.Forbidden, Code: RecordCreationRefusal.DeniedCode } => DataverseUserClientErrorCodes.AccessDenied,
            { Kind: RecordCreationRefusalKind.Forbidden } => refusal.Code,
            { Kind: RecordCreationRefusalKind.Invalid or RecordCreationRefusalKind.Undecided, PreWrite.Code: not null } => refusal.Code,
            { Kind: RecordCreationRefusalKind.Invalid } => ToolErrorCodes.ValidationFailed,
            { Kind: RecordCreationRefusalKind.OwnerUnresolved, OwnerDecision.IsSecureOwner: true } => ToolErrorCodes.ValidationFailed,
            { Kind: RecordCreationRefusalKind.OwnerUnresolved } => refusal.Code,
            { Kind: RecordCreationRefusalKind.Undecided, Code: RecordCreationRefusal.NoDecisionCode } => ToolErrorCodes.InternalError,
            { Kind: RecordCreationRefusalKind.Undecided or RecordCreationRefusalKind.Conflict } => refusal.Code,
            _ => ToolErrorCodes.InternalError,
        };
    }

    /// <summary>
    /// Task 017 (2d-3): the refusal's text. A refusal that carries its own stable code to the model (a pre-write rule, the
    /// secure-create plan, the resolver) keeps today's shape — "The record was NOT created: {reason} ({code})." — from the
    /// decided object's own reason (the old core's <c>PlanRefusal</c> / <c>OwnerRefusal</c> / <c>InvoiceFamilyRefusal</c>), and
    /// a secure filing this path may not make keeps the service's sentence (the old core's, verbatim). Every other refusal
    /// takes the shared map's text (<see cref="RecordCreationProblemMap"/>: the uniform not-found, fixed words for a fault or
    /// an upstream failure, otherwise the service's detail) — never Dataverse's.
    /// </summary>
    internal static string RefusalText(RecordCreationRefusal refusal, string tablename, string correlationId)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        var code = RefusalErrorCode(refusal);
        var ownCode = string.Equals(code, refusal.Code, StringComparison.Ordinal);
        return refusal switch
        {
            { Kind: RecordCreationRefusalKind.OwnerUnresolved, OwnerDecision.IsSecureOwner: true } => refusal.Detail,
            { PreWrite: { Code: not null, Detail: { } reason } } when ownCode =>
                $"The record was NOT created: {reason} ({code}).",
            { Kind: RecordCreationRefusalKind.OwnerUnresolved, OwnerDecision.Reason: { } reason } when ownCode =>
                $"The record was NOT created: its owner could not be decided — {reason} ({code}).",
            { OwnerDecision.Reason: { } reason } when ownCode => $"The record was NOT created: {reason} ({code}).",
            _ => RecordCreationProblemMap.ToProblemDetails(
                    refusal, tablename, string.IsNullOrWhiteSpace(correlationId) ? Guid.NewGuid().ToString("N") : correlationId)
                .Detail ?? "The record was NOT created.",
        };
    }

    /// <summary>
    /// Task 017 (2d-3): the columns the created row was written with, as LOGICAL names (the tool's <c>columnsSet</c>): the
    /// item's own columns, plus a copied default the create body carries and the item did not (a work assignment's Assigned
    /// To, task 037), translated back from its bind key. The server's own columns (the owner, the creator person, the I-1
    /// stamp, I-16, the search index) are not the caller's and are not reported, as before.
    /// </summary>
    internal static IReadOnlyList<string> WrittenColumnsOf(
        DataverseWriteItemMapper.MappedItem item, IReadOnlyCollection<string> writtenBodyKeys)
    {
        const string BindSuffix = "@odata.bind";
        var columns = item.Columns.ToList();
        foreach (var key in writtenBodyKeys)
        {
            var name = key.EndsWith(BindSuffix, StringComparison.OrdinalIgnoreCase) ? key[..^BindSuffix.Length] : key;
            if (columns.Contains(name, StringComparer.OrdinalIgnoreCase)
                || item.Lookups.Any(l => string.Equals(l.Column, name, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            // A copied default's navigation property is its column's schema spelling, so it compares case-insensitively.
            if (CopiedDefaultColumns.FirstOrDefault(c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase)) is { } copied)
                columns.Add(copied);
        }

        return columns;
    }

    /// <summary>The target columns of every copied default the registry declares (task 037, FR-36).</summary>
    private static readonly IReadOnlySet<string> CopiedDefaultColumns = RecordTableRules.All
        .SelectMany(rule => rule.ServerDefaults)
        .Where(d => d.CopiedFrom is not null)
        .Select(d => d.Column)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// For a row this handler cannot re-own (a table outside the ownership set, or a root) that names a project, matter
    /// or work assignment: AppendTo on each named record AS THE CALLER, then the one resolver's answer — refused when it
    /// is the Secure team (or a refusal), so the row never sits in the caller's ordinary business unit under a secure
    /// record (task 146 r2). A row that sets the ADR-024 regarding pair also needs AppendTo on the record the pair names
    /// (<see cref="CallerWriteAuthorization.PairTargetAsync"/>), as the owned path asks it. <c>null</c> = proceed as a run-as-user create.
    /// </summary>
    private async Task<ToolResult?> RefuseSecureFilingAsync(
        AnalysisTool tool, string tablename, DataverseWriteItemMapper.MappedItem item, ChatInvocationContext context,
        DateTimeOffset startedAt, CancellationToken ct)
    {
        var parents = OwnedChildWrite.ParentsOf(tablename, item);
        var pair = OwnedChildWrite.PairOf(item);
        if (parents.Count == 0 && !pair.SetsId)
            return null;

        var me = await CallerWriteAuthorization.WhoAmIAsync(_dataverse, ct).ConfigureAwait(false);
        if (me.Failure is { } failure)
            return MapClientError(tool, failure, startedAt);

        // The record the ADR-024 pair names costs AppendTo as a lookup's does (Dataverse checks only the create's lookups;
        // the pair is text): missing, unreadable and unappendable answer alike, secure or not.
        if (pair.SetsId)
        {
            if (pair.InvalidId)
            {
                return Error(tool, $"'{Sprk.Bff.Api.Services.Access.SecureRootInheritance.PairIdColumn}' must hold the id of " +
                                   "the record this row is filed under.", ToolErrorCodes.ValidationFailed, startedAt);
            }

            var target = await CallerWriteAuthorization.PairTargetAsync(
                _dataverse, tablename, pair.IdText, pair.TypeId, pair.TypeEntitySet, item.Lookups, ct).ConfigureAwait(false);
            var pairOutcome = target.Refusal
                ?? (target.Lookup is { } named
                    ? await CallerWriteAuthorization.CheckCallerMayAppendToAsync(_dataverse, me.SystemUserId, new[] { named }, ct).ConfigureAwait(false)
                    : OwnedChildWrite.Outcome.Allowed);
            if (pairOutcome.ClientFailure is { } pairFailure)
                return MapClientError(tool, pairFailure, startedAt);
            if (pairOutcome.Invalid is { } invalid)
                return Error(tool, invalid, ToolErrorCodes.ValidationFailed, startedAt);
            if (pairOutcome.Denied is { } pairDenied)
                return Error(tool, pairDenied, DataverseUserClientErrorCodes.AccessDenied, startedAt);
        }

        if (parents.Count == 0)
            return null;

        var appendTo = await CallerWriteAuthorization.CheckCallerMayAppendToAsync(
            _dataverse, me.SystemUserId,
            // The lookups that file the row (a citation, judged with its target, files nothing: a landed row's batch stamp, 036a).
            item.Lookups.Where(l => Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver.IsOwnershipParent(l.RelatedTable)
                                    && !Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver.IsCitation(tablename, l.Column, l.RelatedTable)),
            ct).ConfigureAwait(false);
        if (appendTo.Denied is { } denied)
            return Error(tool, denied, DataverseUserClientErrorCodes.AccessDenied, startedAt);

        var owner = await _ownership.ResolveOwnerAsync(
            OwnedChildWrite.OwnershipOf(tablename, item, CallerObjectId(context), me.SystemUserId), // 194b R (B3): the one builder
            ct).ConfigureAwait(false);
        if (owner.IsRefused || owner.IsSecureOwner)
        {
            return Error(tool,
                $"A '{tablename}' record cannot be filed under a secure record from chat, and was NOT created" +
                (owner.IsRefused ? $" ({owner.RefusalCode})." : ".") +
                " Create it from the record itself.",
                owner.RefusalCode ?? ToolErrorCodes.ValidationFailed, startedAt);
        }

        return null;
    }

    private ToolResult LogOutcome(ChatInvocationContext context, string tablename, ToolResult result, Stopwatch stopwatch)
    {
        stopwatch.Stop();
        // ADR-015 / NFR-07: entity + outcome + duration + deterministic IDs only — never values.
        _logger.LogInformation(
            "[dataverse.create_record][ADR-015] entity={Entity} outcome={Outcome} decisionId={DecisionId} durationMs={DurationMs}",
            tablename, result.Success ? "ok" : result.ErrorCode, context.DecisionId, stopwatch.ElapsedMilliseconds);
        return result;
    }

    private ToolResult MapClientError(AnalysisTool tool, DataverseUserResponse response, DateTimeOffset startedAt) =>
        ToolResult.Error(
            HandlerId, tool.Id, tool.Name,
            response.ErrorMessage ?? "Dataverse request failed.",
            response.ErrorCode,
            Timed(startedAt));

    private ToolResult Error(AnalysisTool tool, string message, string? code, DateTimeOffset startedAt) =>
        ToolResult.Error(HandlerId, tool.Id, tool.Name, message, code, Timed(startedAt));

    private static ToolExecutionMetadata Timed(DateTimeOffset startedAt) =>
        new() { StartedAt = startedAt, CompletedAt = DateTimeOffset.UtcNow };

    internal static bool TryParseArgs(string? argsJson, out string tablename, out JsonElement item, out string? error)
    {
        tablename = string.Empty;
        item = default;
        error = null;

        if (string.IsNullOrWhiteSpace(argsJson))
        {
            error = "Tool arguments JSON is required (expected { \"tablename\": \"…\", \"item\": { … } }).";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(argsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "Tool arguments must be a JSON object.";
                return false;
            }

            if (!doc.RootElement.TryGetProperty("tablename", out var tableProp) ||
                tableProp.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(tableProp.GetString()))
            {
                error = "Tool arguments must include a non-empty 'tablename' string (the table's logical name).";
                return false;
            }
            tablename = tableProp.GetString()!.Trim().ToLowerInvariant();
            if (!LogicalNameRegex().IsMatch(tablename))
            {
                error = $"'{tablename}' is not a valid table logical name.";
                return false;
            }
            if (ToolExcludedTables.Contains(tablename))
            {
                error = ToolExcludedTables.RefusalMessage;
                return false;
            }

            if (!doc.RootElement.TryGetProperty("item", out var itemProp) || itemProp.ValueKind != JsonValueKind.Object)
            {
                error = "Tool arguments must include an 'item' object of column logical names to values.";
                return false;
            }
            item = itemProp.Clone();
            return true;
        }
        catch (JsonException ex)
        {
            error = $"Tool arguments JSON is malformed: {ex.Message}";
            return false;
        }
    }

    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
}
