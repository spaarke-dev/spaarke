using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;

namespace Sprk.Bff.Api.Api;

/// <summary>
/// The BFF write path for CHILD records created or re-filed in the BROWSER (unified-access-control-r2 task 147 r1; owner
/// round 28 item 1, "E1 = A1, the existing G5 pattern"). Every product writer that used to call
/// <c>Xrm.WebApi.createRecord</c> / <c>updateRecord</c> on a to-do, event, memo, invoice, report card, analysis or document
/// sends the SAME Web API payload here instead.
/// </summary>
/// <remarks>
/// <para><b>Why.</b> A browser create runs as the user, so Dataverse makes the USER the owner, in the user's own business
/// unit — a child of a secure project would be readable by everyone in that unit with ordinary depth (C10 part 2). The
/// owner is a server invariant (ADR-002 WP-1/WP-3): it must be decided here, never by the client.</para>
/// <para><b>Create (G5).</b> AS THE CALLER, under their own token: Create (and Append) on the table, AppendTo on every
/// record the payload binds, and no owner, audit, creator-person or field-secured column in the payload (the column
/// policy, so an app-only create can never pass field security). Then the APPLICATION creates the row, owned by the team
/// <see cref="IRecordOwnershipResolver"/> names — the named Secure team under a secure parent (secure-if-any), the
/// parent's business-unit team otherwise, the caller's business-unit team for an unfiled row (owner round 5) — and
/// records the caller in <c>sprk_createdbyperson</c>. The core is the ONE server create,
/// <see cref="RecordCreationService"/> (field-mapping-server-write-path-r1 task 017; it ported
/// the owned create the chat create tool used, owner round 7 item 3, deleted in 017). The core-ancestor stamp is
/// then derived by the server (<see cref="CoreAncestorRestamper"/>, WP-1): a stamp the client previewed is only a preview.</para>
/// <para><b>Re-file.</b> The caller's own PATCH (as the caller — Dataverse authorizes it, field security included),
/// inside <see cref="OwnedChildWrite.RefileAsync"/>: AppendTo on every record the row is moved under, F3 on a move out
/// of a secure record (owner round 10 item 7), the owner decided BEFORE the PATCH and assigned after it, read back. The
/// same core the chat update tool uses. Events and communications are re-filed through their own route families
/// (<c>PATCH /api/v1/events/{id}/filing</c>, <c>PATCH /api/communications/{id}/filing</c> — round 28: "never a second
/// one"; round 36: those two change ONLY the filing — the regarding lookups and their ADR-024 resolver fields — and carry
/// their family's as-caller Write check as an endpoint filter), which call <see cref="UpdateAsync"/>; a document is
/// re-filed through <c>PUT /api/v1/documents/{id}</c>. After every re-file, <see cref="SecureChildReconciler.AfterRefileAsync"/>
/// mirrors the row and runs task 148's pass over everything filed under it when it moved under, out of or between secure
/// records (round 36).</para>
/// <para><b>Uniform not-found (round 9).</b> A record the payload binds that the caller cannot append to and one that does
/// not exist get the SAME 404; so do a row the caller cannot read and one that does not exist.</para>
/// <para><b>Placement (CLAUDE.md §10; bff-extensions.md).</b> In the BFF: it is the invariant owner's write path (the
/// resolver, the synchronizer's sharees via the 2-minute job, the restamper all live here), BFF identity for the app-only
/// create, request-scoped, no background work, no package. CRUD code: it consumes no AI capability (no
/// <c>IOpenAiClient</c> / <c>IPlaybookService</c>); <see cref="OwnedChildWrite"/> and
/// <see cref="DataverseWriteItemMapper"/> are the shared Dataverse write cores (Services/Dataverse; the chat tools use them too, D-66)
/// and depend on nothing in Services/Ai.</para>
/// <para><b>Work assignments (spaarke-ontology-platform-r1 task 046, D-21; uac-r2 D-113).</b> The one server create path for
/// <c>sprk_workassignment</c>, a ROOT: the same G5 core with the secure-create plan (<see cref="SecureRootFilingGate"/>), so a
/// work assignment filed under a secure matter or project is created INTO isolation and completed here
/// (the service's post-create step), then its "Assigned *" contacts get their access. Provisioning's own columns are
/// refused (the registry's <see cref="RecordTableRule.TableServerOwnedColumns"/>). The Create Work Assignment wizard posts its payload here; a decision's
/// Assign Work follow-on calls the same handler in-process (<c>DecisionRouteCores.CreateChildAsync</c>). A caller with no
/// Dataverse identity is #1312's single 403 on this create route.</para>
/// </remarks>
public static class ChildRecordEndpoints
{
    /// <summary>
    /// The tables a browser writer creates through this route (task 147's census, note §2a). <c>sprk_budget</c> and
    /// <c>sprk_kpiassessment</c> are the secure-record ribbon's "New Budget" / "New KPI Assessment" (owner round 28 item 2,
    /// E2; the r1c live inventory of every main form found the KPI assessment on the matter, project and report card forms):
    /// the native subgrid "+ New" under a secure record is replaced by a command that creates the row here and then opens
    /// it — these tables have no product create surface of their own. ebilling-r1 task 164a-1 (uac-r2 Q6): an invoice line
    /// (<c>sprk_billingevent</c>) is no longer created here; its new rows have one server-side owner (extraction, a line
    /// decision, Add line), and the general create refuses it (<see cref="RecordTableRule.GenericCreateRefused"/>).
    /// ebilling-r1 task 096b (EB-D-201): an invoice (<c>sprk_invoice</c>) is no longer created here either; invoices are created
    /// only by submission (the Create Invoice wizard and the Outlook Submit Invoice, both on the submission operation). A POST for
    /// either table is the route's unsupported-table answer, before any Dataverse call. The invoice stays in
    /// <see cref="RefileTables"/> (re-filing is unchanged).
    /// </summary>
    internal static readonly IReadOnlySet<string> CreateTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "sprk_todo", "sprk_event", "sprk_memo", "sprk_reportcard", "sprk_analysis", "sprk_document",
        "sprk_budget", "sprk_kpiassessment",
        // spaarke-ontology-platform-r1 task 046 (D-21; uac-r2's answer D-113 on #1355): the Create Work Assignment wizard's
        // create and a decision's Assign Work follow-on — ONE server create path for the table, this one. A work assignment is
        // a ROOT, not a child: the secure-create plan decides how it is made (filed under a secure matter or project → INTO
        // isolation, task 158 r1) and the service completes it (its post-create step).
        "sprk_workassignment",
        // field-mapping-server-write-path-r1 task 020 (spec FR-15): the Matter and Project wizards' create. Both are ROOTS:
        // a project filed under a secure matter or project is created INTO isolation by the same secure-create plan as a work
        // assignment; a matter is owned record-first (FR-09). Field mapping is the server's (FR-02, FR-03): see
        // InferMappingSourceTables.
        "sprk_matter", "sprk_project",
        // spaarke-ip-module-r1 task 021 (FR-07): the IP data tables are created only through the BFF, here; a right with no family
        // gets a one-member family (RecordCreationService). The IP reference tables are not created here (FR-04).
        "sprk_ipfamily", "sprk_ipright", "sprk_iprightlink", "sprk_ipinventor", "sprk_ipinventorlink", "sprk_ipownership",
        // task 051 (FR-12): a trademark class row and a design item, created here with the class and design rules applied.
        "sprk_iptrademarkclass", "sprk_ipdesignitem",
    };

    /// <summary>
    /// Task 020 (spec FR-03, FR-15): the create tables whose create asks the service for field mapping when the caller names
    /// no <c>mappingSource</c> — the source is then inferred from what the row is filed under (the regarding pair, else the
    /// single typed parent; none is a silent no-op). Only tables whose browser writers no longer map on the client: the Matter
    /// and Project wizards create here only once they stop (tasks 021, 022). Every other create table asks for mapping only
    /// when the caller names a source, so a create with no <c>mappingSource</c> is exactly what it was before task 020.
    /// A table joins this set (the one switch) only when its browser creates name no source. Wizards that name their source
    /// keep their table out of it: the Event wizard (task 023) names the regarding parent, and the Document Upload wizard
    /// (task 029) names the filing parent, so <c>sprk_event</c> and <c>sprk_document</c> are not here.
    /// </summary>
    internal static readonly IReadOnlySet<string> InferMappingSourceTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "sprk_matter", "sprk_project",
    };

    /// <summary>
    /// Task 020: the entity a malformed <c>mappingSource</c> is passed to the resolver as when only an unreadable id was named
    /// — not a logical name, so the source is "named but undetermined" (no mapping, one warning), never "not named" (which
    /// would infer some other record).
    /// </summary>
    internal const string MalformedMappingSourceEntity = "?";

    /// <summary>
    /// The tables a browser writer re-files through <c>PATCH /api/v1/child-records/{table}/{id}</c> (note §2b). An event
    /// and a communication are re-filed through their own families, a document through <c>PUT /api/v1/documents/{id}</c>
    /// — one re-file route per table.
    /// </summary>
    internal static readonly IReadOnlySet<string> RefileTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "sprk_todo", "sprk_memo", "sprk_invoice", "sprk_reportcard", "sprk_analysis",
    };

    // unified-access-control-r2 task 195 (#2352): the same route also files a PROJECT under its matter — a filing-only body
    // (its regarding pair, nothing else), dispatched by RefileAsync to ProjectMatterFiling before this child set is asked,
    // never to OwnedChildWrite.RefileAsync or the caller's own PATCH.

    /// <summary>The stable reason code of the uniform not-found (a record the payload binds, or the row itself).</summary>
    internal const string NotFoundCode = "child_record.not_found";

    /// <summary>A table these routes do not write.</summary>
    internal const string UnsupportedTableCode = "child_record.table_unsupported";

    /// <summary>
    /// Ontology task 046 (NFR-10, D-29): a caller WhoAmI cannot name under their own token is #1312's single 403 — the same
    /// code the events list and the decision plan answer.
    /// </summary>
    internal const string CallerUnresolvedReasonCode = Sprk.Bff.Api.Api.Events.EventEndpoints.CallerUnresolvedReasonCode;

    /// <summary>The payload is not a Web API payload this route accepts.</summary>
    internal const string InvalidPayloadCode = "child_record.invalid_payload";

    /// <summary>
    /// Task 049 fix round 2: the <c>secure</c> query parameter is not <c>true</c> or <c>false</c>, or asks for a table whose
    /// create cannot be made secure (only a project or a work assignment can be). Nothing is read or written.
    /// </summary>
    internal const string SecureIntentInvalidCode = "child_record.secure_intent_invalid";

    /// <summary>Task 049 fix round 2: the tables a create can ask to be secure from creation.</summary>
    internal static readonly IReadOnlySet<string> SecureIntentTables =
        new HashSet<string>(StringComparer.Ordinal) { "sprk_project", "sprk_workassignment" };

    /// <summary>The caller's own rights refused the write (a table privilege, a field-secured or server-owned column).</summary>
    internal const string DeniedCode = "child_record.denied";

    /// <summary>
    /// A filing route's payload names something other than the filing (owner round 36: "it changes only the filing: the
    /// regarding lookups and their ADR-024 pair"). Nothing is read or written.
    /// </summary>
    internal const string NotFilingCode = "child_record.not_filing";

    private const string FilingColumnPrefix = "sprk_regarding";

    private const string BindSuffix = "@odata.bind";

    /// <summary>
    /// The filing columns of an event or a communication: its entity-specific regarding lookups (<c>sprk_regarding{table}</c>
    /// — every ownership-parent lookup either table has, <see cref="SecureChildLineage"/>) and the ADR-024 resolver fields
    /// (<c>sprk_regardingrecordtype</c>, <c>…recordid</c>, <c>…recordname</c>, <c>…recordurl</c>, <c>…recordnumber</c>) —
    /// all, and only, the columns named <c>sprk_regarding…</c>. Navigation properties carry the schema-name casing
    /// (<c>sprk_RegardingMatter</c>), so the comparison ignores case.
    /// </summary>
    internal static bool IsFilingColumn(string column) =>
        column.StartsWith(FilingColumnPrefix, StringComparison.OrdinalIgnoreCase) && column.Length > FilingColumnPrefix.Length;

    /// <summary>
    /// rules-engine task 405ag: the two type columns an EVENT's filing route takes beside the filing columns or alone, so that a changed type is saved
    /// with what the event is filed under. Navigation properties carry the schema-name casing, so the comparison ignores case.
    /// </summary>
    private static readonly IReadOnlySet<string> EventTypeColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.TypeCodeColumn,
        Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.TypeLookupColumn,
    };

    /// <summary>
    /// The request-shape rule of a filing route (no I/O — it runs before the authorization filter, so a 400 never becomes a
    /// 403 and discloses nothing about a record): a JSON object naming at least one property, every one a filing column or
    /// its <c>@odata.bind</c>, or (task 405ag) one of an event's two type columns. <c>null</c> when the body may proceed.
    /// </summary>
    internal static IResult? FilingShapeProblem(JsonElement body, string entity)
    {
        var isEvent = string.Equals(entity, "sprk_event", StringComparison.Ordinal);
        if (body.ValueKind != JsonValueKind.Object || !body.EnumerateObject().Any())
        {
            return Problem(StatusCodes.Status400BadRequest, NotFilingCode, isEvent
                ? "Name what the event is filed under (its regarding lookups and regarding fields), or its type. Nothing was saved."
                : $"Name what the {Noun(entity)} is filed under (its regarding lookups and regarding fields). Nothing was saved.");
        }

        foreach (var property in body.EnumerateObject())
        {
            var name = property.Name.EndsWith(BindSuffix, StringComparison.Ordinal)
                ? property.Name[..^BindSuffix.Length]
                : property.Name;
            if (!IsFilingColumn(name) && !(isEvent && EventTypeColumns.Contains(name)))
            {
                return Problem(StatusCodes.Status400BadRequest, NotFilingCode, isEvent
                    ? $"Only what the event is filed under and its type can be changed here: '{property.Name}' is not one of its " +
                      "regarding lookups, regarding fields or type fields. Nothing was saved."
                    : $"Only what the {Noun(entity)} is filed under can be changed here: '{property.Name}' is not one of its " +
                      "regarding lookups or regarding fields. Nothing was saved.");
            }
        }

        return null;
    }

    /// <summary>A communication's association status column: the one non-filing column its filing route accepts, alone.</summary>
    internal const string AssociationStatusColumn = "sprk_associationstatus";

    /// <summary>The defined <c>sprk_associationstatus</c> option values (task 158 part 3b, uac-r2 condition b).</summary>
    private static readonly IReadOnlySet<int> AssociationStatusValues = new HashSet<int>
    {
        Sprk.Bff.Api.Services.Communication.Engine.AssociationStatusCodes.Resolved,
        Sprk.Bff.Api.Services.Communication.Engine.AssociationStatusCodes.PendingReview,
        Sprk.Bff.Api.Services.Communication.Engine.AssociationStatusCodes.Unresolved,
        Sprk.Bff.Api.Services.Communication.Engine.AssociationStatusCodes.Suggested,
        Sprk.Bff.Api.Services.Communication.Engine.AssociationStatusCodes.Ambiguous,
    };

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 158 part 3b (owner ruling 2, uac-r2 condition a): whether a communication filing route's body
    /// is the ONE alternative to a filing — a JSON object whose only property is <c>sprk_associationstatus</c> (the review
    /// panel's Confirm and Undo). The status beside anything else (a filing column, <c>@odata.etag</c>, any key) is no such body.
    /// </summary>
    internal static bool IsAssociationStatusOnly(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object)
            return false;

        using var properties = body.EnumerateObject();
        return properties.MoveNext()
               && string.Equals(properties.Current.Name, AssociationStatusColumn, StringComparison.Ordinal)
               && !properties.MoveNext();
    }

    /// <summary>
    /// The request-shape rule of the COMMUNICATION filing route (no I/O, before any rights question): a filing
    /// (<see cref="FilingShapeProblem"/>), or a status-only body (<see cref="IsAssociationStatusOnly"/>) whose value is a defined
    /// option value or null (uac-r2 condition b; anything else is 400 <see cref="InvalidPayloadCode"/>). <c>null</c> when the body
    /// may proceed.
    /// </summary>
    internal static IResult? CommunicationFilingShapeProblem(JsonElement body)
    {
        if (!IsAssociationStatusOnly(body))
            return FilingShapeProblem(body, "sprk_communication");

        var value = body.GetProperty(AssociationStatusColumn);
        return value.ValueKind == JsonValueKind.Null
               || (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var status) && AssociationStatusValues.Contains(status))
            ? null
            : Problem(StatusCodes.Status400BadRequest, InvalidPayloadCode,
                "The communication's association status must be one of its defined values, or empty. Nothing was saved.");
    }

    /// <summary>Registers the child-record routes.</summary>
    public static void MapChildRecordEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/child-records")
            .WithTags("Child Records")
            .RequireRateLimiting("dataverse-query")
            .RequireAuthorization();

        // POST /api/v1/child-records/{table} — create (G5): checked as the caller, created by the application, owned by
        // the resolver's team. Authorization is decided in the handler, as the caller, on every record the body binds.
        group.MapPost("/{table}", CreateAsync)
            .WithName("CreateChildRecord")
            .WithSummary("Create a child record (to-do, event, memo, report card, analysis, document, budget, KPI assessment), a work assignment, a matter or a project")
            .WithDescription("Takes the Dataverse Web API payload a browser writer would have sent. Checks AS THE CALLER " +
                "that they could create it (table privilege, AppendTo on every record it binds, no owner or field-secured " +
                "column), then the application creates it owned by the team the ownership rule names (the Secure Record " +
                "Owners team under a secure record) and records the caller as its creator person. The optional query " +
                "parameters mappingSourceEntity and mappingSourceId name the record to copy mapped fields from (fill-only; " +
                "read as the caller: one the caller cannot read gives no mapped values and a warning, never an error). " +
                "Without them a matter or project infers the source from what it is filed under; other tables map nothing. " +
                "The optional query parameter mappingPurpose (a field-mapping purpose code such as divisional) chooses the " +
                "source-to-target profile for that purpose, else the pair's general profile; an unknown purpose, or a purpose " +
                "on a create that copies no fields, is 400 record_creation.mapping_purpose_unknown. " +
                "The optional query parameter secure=true (sprk_project and sprk_workassignment only) creates the record " +
                "secure from creation: the caller first needs Write and the table's Share privilege on the record as an " +
                "ordinary create would make it (the provision-project delegation rule, refused in its 403 shape), and the " +
                "record is created owned by the Secure Record Owners team and shared to the caller before anything else. " +
                "An IP right (sprk_ipright) created in an active stage (neither Planned nor Closed) needs the base date its filing " +
                "type's creating-action code names (400 ip_base_date_required), and a filing type (400 ip_filing_type_required); a code " +
                "that cannot be read, is empty or names no known date is 500 ip_check_failed. Nothing is created. An IP right on a phase route " +
                "gets the filing date recorded on its PCT application when it gives none (400 ip_filing_date_not_pct for another one); with none " +
                "recorded its filing date is before the national-phase entry date (400 ip_filing_date_is_entry_date, ip_filing_date_after_entry). A validation " +
                "or a unitary patent gets the one recorded on its European patent the same way (400 ip_filing_date_not_european for another one).")
            .Produces(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // PATCH /api/v1/child-records/{table}/{id} — re-file (the caller's own PATCH, owner decided and assigned).
        group.MapPatch("/{table}/{id:guid}", RefileAsync)
            .WithName("RefileChildRecord")
            .WithSummary("Re-file a child record (to-do, memo, invoice, report card, analysis), or file a project under its matter")
            .WithDescription("Applies the caller's own update (as the caller). When it changes what the row is filed " +
                "under, the caller needs AppendTo on every record it is moved under and, to move it out of a secure " +
                "record, Full Access on that record or to be its creator; the owner is re-derived and assigned. For " +
                "sprk_project the body is the regarding pair only ({\"sprk_regardingrecordid\": \"<matter id>\", " +
                "\"sprk_regardingrecordtype@odata.bind\": \"/sprk_recordtype_refs(<matter record type id>)\"}); the " +
                "caller needs Write and Append on the project and AppendTo on the matter, and the application writes the pair.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            // fm task 054 piece 3b: the owner the update needs could not be read now (nothing written; try again).
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // PUT /api/v1/child-records/sprk_project/{projectId}/matters/{matterId} — link an existing project and an existing
        // matter (the N:N sprk_Project_Matter_nn) AS THE CALLER (spaarkeai-mcp-bff-api-r3 task 028, FR-16; owner 2026-12-13,
        // ADR-002 path C). Both records are decided before the handler by the one record-route decision
        // (RecordRouteAccessAuthorizationFilter, fixed-entity-set form): Read + Append on the project and on the
        // matter (a symmetric N:N needs Append on both tables); no Read is the uniform 404, Read without the right is 403.
        group.MapPut("/sprk_project/{projectId:guid}/matters/{matterId:guid}", LinkProjectToMatterAsync)
            .AddRecordRouteAccessAuthorizationFilter(ChildRecordEndpoints.LinkProjectOperation, ProjectEntitySet, "projectId")
            .AddRecordRouteAccessAuthorizationFilter(ChildRecordEndpoints.LinkMatterOperation, MatterEntitySet, "matterId")
            .WithName("LinkProjectToMatter")
            .WithSummary("Link an existing project to an existing matter (the Project-Matter association)")
            .WithDescription("Writes the sprk_Project_Matter_nn association AS THE CALLER. The caller needs Read and Append on " +
                "the project and on the matter; a record the caller cannot read, or that does not exist, is the " +
                "uniform 404. Idempotent: linking a pair that is already linked answers 204 and writes nothing new. The link " +
                "confers no access and does not file the project under the matter (that is PATCH .../sprk_project/{id}).")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    // ── Task 028: link a project and a matter (sprk_Project_Matter_nn) as the caller ──────────────────────────────────

    /// <summary>Task 028: the operation the project side of the link costs (<c>OperationAccessPolicy</c>: Read + Append).</summary>
    internal const string LinkProjectOperation = "project.link_matter";

    /// <summary>Task 028: the operation the matter side of the link costs (<c>OperationAccessPolicy</c>: Read + Append, the N:N is symmetric).</summary>
    internal const string LinkMatterOperation = "matter.link_project";

    /// <summary>The project entity set (live metadata; the same constant as <c>RecordNoAccessEndpoint</c>).</summary>
    internal const string ProjectEntitySet = "sprk_projects";

    /// <summary>The matter entity set (live metadata).</summary>
    internal const string MatterEntitySet = "sprk_matters";

    /// <summary>The project's collection-valued navigation property of the Project ↔ Matter N:N (the wizards' own $ref).</summary>
    internal const string ProjectMatterNavigation = "sprk_Project_Matter_nn";

    /// <summary>Task 028: the link could not be written or decided now (a Dataverse fault, throttling, no OBO); nothing to retry but the call.</summary>
    internal const string LinkUnavailableCode = "child_record.link_unavailable";

    /// <summary>Task 028: the words of <see cref="LinkUnavailableCode"/>. Fixed: never Dataverse's own text (ADR-019).</summary>
    internal const string LinkUnavailableDetail =
        "The project and the matter could not be linked right now. Try again.";

    /// <summary>
    /// <c>PUT /api/v1/child-records/sprk_project/{projectId}/matters/{matterId}</c> (task 028). Reached only after the route's two
    /// <see cref="RecordRouteAccessAuthorizationFilter"/> decisions allowed both records. The write is the caller's own
    /// <c>POST sprk_projects({projectId})/sprk_Project_Matter_nn/$ref</c> through <see cref="IDataverseUserClient"/> (OBO; no app-only
    /// client is reachable from here), so Dataverse applies the caller's own rights to it as well.
    /// <list type="bullet">
    /// <item>Written: 204.</item>
    /// <item>The write failed but the pair is linked (already linked before, or by a concurrent call; Dataverse answers a duplicate
    /// association with an error): 204 — a retried wizard shows no warning. Read as the caller.</item>
    /// <item>Dataverse refused the caller (401/403): 403 with the record-route filter's own body; 404: the uniform 404.</item>
    /// <item>Anything else (a fault, throttling, no OBO, the environment URL missing): 503 <see cref="LinkUnavailableCode"/>, fixed text.</item>
    /// </list>
    /// Logs carry the two ids, the status and the correlation id only (NFR-05).
    /// </summary>
    internal static async Task<IResult> LinkProjectToMatterAsync(
        Guid projectId,
        Guid matterId,
        [FromServices] IDataverseUserClient user,
        [FromServices] IOptions<DataverseOptions> dataverse,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        // The @odata.id of a $ref must be an absolute URL (Dataverse Web API, "Associate and disassociate table rows").
        var environmentUrl = dataverse.Value.EnvironmentUrl.Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(environmentUrl))
        {
            logger.LogError(
                "[CHILD-RECORD] link of project {ProjectId} to matter {MatterId}: no Dataverse environment URL is configured (correlationId={CorrelationId})",
                projectId, matterId, httpContext.TraceIdentifier);
            return Problem(StatusCodes.Status503ServiceUnavailable, LinkUnavailableCode, LinkUnavailableDetail);
        }

        var reference = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["@odata.id"] = $"{environmentUrl}/api/data/v9.2/{MatterEntitySet}({matterId:D})",
        });
        var write = await user.PostAsync(
                $"/api/data/v9.2/{ProjectEntitySet}({projectId:D})/{ProjectMatterNavigation}/$ref", reference, ct)
            .ConfigureAwait(false);
        if (write.IsSuccess)
        {
            logger.LogInformation(
                "[CHILD-RECORD] linked project {ProjectId} to matter {MatterId} as the caller (correlationId={CorrelationId})",
                projectId, matterId, httpContext.TraceIdentifier);
            return Results.NoContent();
        }

        if (await IsProjectLinkedToMatterAsync(user, projectId, matterId, ct).ConfigureAwait(false))
        {
            logger.LogInformation(
                "[CHILD-RECORD] project {ProjectId} is already linked to matter {MatterId} (write status={Status}, correlationId={CorrelationId})",
                projectId, matterId, write.StatusCode, httpContext.TraceIdentifier);
            return Results.NoContent();
        }

        logger.LogWarning(
            "[CHILD-RECORD] link of project {ProjectId} to matter {MatterId} refused: status={Status} code={Code} (correlationId={CorrelationId})",
            projectId, matterId, write.StatusCode, write.ErrorCode, httpContext.TraceIdentifier);
        return write.StatusCode switch
        {
            StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden => ProblemDetailsHelper.Forbidden(
                RecordRouteAccessAuthorizationFilter.InsufficientRightsReasonCode,
                RecordRouteAccessAuthorizationFilter.InsufficientRightsDetail,
                httpContext.TraceIdentifier),
            StatusCodes.Status404NotFound => ProblemDetailsHelper.UniformRecordNotFound(httpContext),
            _ => Problem(StatusCodes.Status503ServiceUnavailable, LinkUnavailableCode, LinkUnavailableDetail),
        };
    }

    /// <summary>
    /// Task 028: whether the caller's own read finds <paramref name="matterId"/> in the project's <see cref="ProjectMatterNavigation"/>
    /// collection. A failed read is "not known to be linked" (the write's own failure is then answered).
    /// </summary>
    private static async Task<bool> IsProjectLinkedToMatterAsync(
        IDataverseUserClient user, Guid projectId, Guid matterId, CancellationToken ct)
    {
        var read = await user.GetAsync(
                $"{ProjectEntitySet}({projectId:D})/{ProjectMatterNavigation}?$select=sprk_matterid&$filter=sprk_matterid eq {matterId:D}&$top=1",
                ct)
            .ConfigureAwait(false);
        return read.IsSuccess
               && read.Body is { ValueKind: JsonValueKind.Object } body
               && body.TryGetProperty("value", out var rows)
               && rows.ValueKind == JsonValueKind.Array
               && rows.GetArrayLength() > 0;
    }

    /// <summary>POST /api/v1/child-records/{table}.</summary>
    /// <remarks>
    /// Field-mapping-server-write-path-r1 task 017: a thin adapter over the ONE server create
    /// (<see cref="RecordCreationService"/>, as the caller). Every payload-dependent check (WhoAmI, the column policy,
    /// AppendTo, the pre-write rules, the secure-create plan), the owner, the app-only create and every post-create step (the
    /// root's completion, the "Assigned *" grants, the I-1 re-stamp, I-16, the sharee mirror, the membership event) run
    /// there, once (ADR-008 path A). The route keeps its own accept-list and renders the service's refusal in its own
    /// contract (<see cref="RefusalResult"/>, NFR-07).
    /// <para><b>Field mapping (task 020, FR-03, FR-15).</b> Asked for only when the caller names a source
    /// (<paramref name="mappingSourceEntity"/> + <paramref name="mappingSourceId"/>, query parameters so the body stays the
    /// Web API payload), or when the table infers one (<see cref="InferMappingSourceTables"/>). The named source is never trusted
    /// on its own: the service's resolver decides it, and the caller's own Read on it is probed before it is read (FR-04) —
    /// a missing, unreadable or malformed source is one outcome, no mapped value and one warning, never a refusal. With no
    /// source named, every other table's create is exactly what it was: no mapping is asked for (its browser writers still
    /// map on the client until their wizard moves, tasks 023-029).</para>
    /// <para><b>Secure from creation (task 049 fix round 2).</b> <paramref name="secure"/> = <c>true</c> asks for the record to
    /// be secure from creation (<see cref="RecordCreationRequest.SecureFromCreation"/>); only <see cref="SecureIntentTables"/>
    /// accept it, and a value that is not <c>true</c> or <c>false</c> is 400 <see cref="SecureIntentInvalidCode"/>. The
    /// caller's rights refusal is rendered in the delegation filter's own shape (<see cref="DelegationRuleFilter.DenyResult"/>).</para>
    /// </remarks>
    internal static async Task<IResult> CreateAsync(
        string table,
        [FromBody] JsonElement body,
        [FromServices] IDataverseUserClient user,
        [FromServices] RecordCreationService recordCreation,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct,
        [FromQuery] string? mappingSourceEntity = null,
        [FromQuery] string? mappingSourceId = null,
        [FromQuery] string? secure = null,
        [FromQuery] string? mappingPurpose = null)
    {
        var create = await CreateAsCallerAsync(
                table, body, user, recordCreation, httpContext, logger, ct, mappingSourceEntity, mappingSourceId, secure,
                mappingPurpose)
            .ConfigureAwait(false);
        if (create.Problem is { } problem)
            return problem;

        var (entity, outcome) = (create.Entity, create.Outcome!);
        if (outcome.Refusal is { } refusal)
        {
            logger.LogWarning(
                "[CHILD-RECORD] create of {Entity} refused: {Kind} {Code} (clientStatus={ClientStatus}, correlationId={CorrelationId})",
                entity, refusal.Kind, refusal.Code, refusal.ClientFailure?.StatusCode, outcome.CorrelationId);
            return RefusalResult(refusal, entity, httpContext.TraceIdentifier);
        }

        if (outcome.CreatedId is not { } id)
        {
            // Neither a row nor a refusal: never a 201 (fail closed).
            return Problem(StatusCodes.Status500InternalServerError, NoDecisionCode, "The record was not created.");
        }

        logger.LogInformation("[CHILD-RECORD] created {Entity} {Id} (team-owned, isolated={Isolated}, warnings={Warnings})",
            entity, id, outcome.Isolated, outcome.Warnings.Count);
        // spaarke-ip-module-r1 task 062 (FR-23): a right's creating Action is raised by RecordCreationService.CreateAsync after the commit (one
        // place for every create path; uac-r2 pass 1 on the dateless active create), never here.
        return Results.Created($"/api/v1/child-records/{entity}/{id:D}",
            outcome.Warnings.Count == 0 ? new { id } : (object)new { id, warnings = outcome.Warnings });
    }

    /// <summary>
    /// The route's create, up to the service's outcome: the accept-list, the secure intent, the field-mapping source, the access
    /// window and <see cref="RecordCreationService.CreateAsync"/> with this request's memos. <see cref="CreateAsync"/> renders it;
    /// spaarkeai-mcp-bff-api-r3 task 026 (FR-06) calls it too, so the Copilot commit is the route's create, the same request, as
    /// the same caller (one owner, ADR-002; the per-request memos and the create window stay in this file, as their guards require).
    /// </summary>
    /// <returns>The normalized table, then either the service's outcome or the route's own problem (nothing created).</returns>
    internal static async Task<CallerCreate> CreateAsCallerAsync(
        string table,
        JsonElement body,
        IDataverseUserClient user,
        RecordCreationService recordCreation,
        HttpContext httpContext,
        ILogger logger,
        CancellationToken ct,
        string? mappingSourceEntity = null,
        string? mappingSourceId = null,
        string? secure = null,
        string? mappingPurpose = null)
    {
        var entity = (table ?? string.Empty).Trim().ToLowerInvariant();
        if (!CreateTables.Contains(entity))
            return new CallerCreate(entity, null, Problem(StatusCodes.Status400BadRequest, UnsupportedTableCode, $"'{table}' records are not created here."));

        var secureIntent = SecureIntentOf(entity, secure, out var secureProblem);
        if (secureProblem is not null)
            return new CallerCreate(entity, null, secureProblem);

        RecordCreationMapping? mapping = null;
        var mappingSource = MappingSourceOf(entity, mappingSourceEntity, mappingSourceId);

        // spaarke-ip-module-r1 task 034: a purpose applies to the mapping this create asks for; with none, it is refused, never
        // ignored. An unknown purpose is refused by the service (the same 400 and code).
        if (mappingPurpose is not null && mappingSource is null)
        {
            return new CallerCreate(entity, null, Problem(StatusCodes.Status400BadRequest, RecordCreationRefusal.MappingPurposeUnknownCode,
                "A field-mapping purpose was named, but this create copies no fields: name the record to copy from " +
                "(mappingSourceEntity and mappingSourceId). Nothing was saved."));
        }

        if (mappingSource is { } source)
        {
            // Resolved here, only when a mapping is built (task 020 review #7): a create that maps nothing never asks for it.
            var callerAccess = httpContext.RequestServices?.GetService<CallerRecordAccessProbe>();
            if (callerAccess is null)
            {
                // Fail closed: without the probe the source cannot be read AS THE CALLER (FR-04), and a create that silently
                // dropped the mapping it was asked for would be wrong without a word.
                logger.LogError("[CHILD-RECORD] create of {Entity}: field mapping was asked for, but no caller-access probe is registered", entity);
                return new CallerCreate(entity, null, Problem(StatusCodes.Status500InternalServerError, NoDecisionCode, "The record was not created."));
            }

            mapping = RecordCreationMapping.ForCaller(
                callerAccess, TokenHelper.ExtractBearerTokenOrNull(httpContext), source.Table, source.Id, purpose: mappingPurpose,
                callerIsInternal: token => MappingSourceReadProbe.IsInternalCallerAsync(httpContext, logger, token));
        }

        // Create-latency item 2: a create outside a decision commit gets an access window of its own, which the create closes
        // before its one write; inside a commit (its window serving or suspended) none is opened.
        using var createWindow = await OpenCreateAccessWindowAsync(user, httpContext, logger, ct).ConfigureAwait(false);

        var outcome = await recordCreation.CreateAsync(
                new RecordCreationRequest(entity, new RecordCreationPayload.WebApi(body))
                {
                    CorrelationId = httpContext.TraceIdentifier,
                    Mapping = mapping,
                    SecureFromCreation = secureIntent,
                    // ISS-010 (#3184): every create of this request shares its table-metadata answers (the decision commit runs four).
                    MetadataReads = CallerMetadataReadMemo.RequestScope.Of(httpContext),
                    // ISS-010 D1: and its business-unit and team configuration answers (one read each per request).
                    OwnerConfigurationReads = RecordOwnerLookupCache.ForRequest(httpContext),
                    AccessWindowClosedAtWrite = createWindow,
                },
                // ISS-010 C: inside an access window (a decision commit's, or this create's own), the caller's client answers its
                // access GETs from the window.
                RecordCreationPrincipal.ForCaller(DecisionAccessWindow.Of(httpContext)?.CallerClient(user) ?? user, CallerObjectId(httpContext)),
                ct)
            .ConfigureAwait(false);

        return new CallerCreate(entity, outcome, null);
    }

    /// <summary>What <see cref="CreateAsCallerAsync"/> ends in: the service's outcome, or (nothing asked of it) the route's problem.</summary>
    internal sealed record CallerCreate(string Entity, RecordCreationOutcome? Outcome, IResult? Problem);

    /// <summary>
    /// Create-latency design 2026-12-07, item 2 (uac-r2 conditions): the access window of this one create
    /// (<see cref="DecisionAccessWindow.OpenForCreate"/>), keyed to the caller's own <c>WhoAmI</c> (answered through
    /// <c>CallerWhoAmIMemo</c>, the same answer step 1 then reads). <see langword="null"/> (nothing opened) when the request already
    /// holds a window (a decision commit's, serving or suspended), the off switch is off, the caller's client is not the
    /// <see cref="DataverseUserClient"/> (the only client a window serves), or the caller cannot be named (step 1 then refuses).
    /// </summary>
    internal static async Task<DecisionAccessWindow?> OpenCreateAccessWindowAsync(
        IDataverseUserClient user, HttpContext httpContext, ILogger logger, CancellationToken ct)
    {
        if (user is not DataverseUserClient
            || DecisionAccessWindow.Of(httpContext) is not null // a commit's serving window (a suspended one: OpenForCreate refuses)
            || !DecisionAccessWindow.IsEnabled(httpContext.RequestServices?.GetService<IConfiguration>(), logger))
        {
            return null;
        }

        try
        {
            var me = await CallerWriteAuthorization.WhoAmIAsync(user, ct).ConfigureAwait(false);
            return me.Failure is null ? DecisionAccessWindow.OpenForCreate(httpContext, me.SystemUserId, logger) : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return null; // no window: every ask goes to Dataverse, and step 1 answers for the caller as before
        }
    }

    /// <summary>
    /// Task 020 (FR-03): whether a create of <paramref name="entity"/> asks for field mapping and, if the caller named one,
    /// the source to pass on — <c>null</c> when no mapping is asked for. No I/O, and no validation beyond the shape: the
    /// resolver decides the source (a half-named pair, or a table that is not a logical name, is its "undetermined" — no
    /// mapping, one warning), so this never refuses and never says anything about a record.
    /// </summary>
    internal static (string? Table, Guid? Id)? MappingSourceOf(string entity, string? sourceEntity, string? sourceId)
    {
        var namesEntity = !string.IsNullOrWhiteSpace(sourceEntity);
        var namesId = !string.IsNullOrWhiteSpace(sourceId);
        if (!namesEntity && !namesId)
            return InferMappingSourceTables.Contains(entity) ? (null, null) : null;

        Guid? id = namesId && Guid.TryParse(sourceId!.Trim(), out var parsed) && parsed != Guid.Empty ? parsed : null;
        // Only an id was named and it is not one: still a NAMED source — undetermined, never a cue to infer another record.
        var table = namesEntity ? sourceEntity!.Trim() : id is null ? MalformedMappingSourceEntity : null;
        return (table, id);
    }

    /// <summary>
    /// Task 049 fix round 2: the <c>secure</c> query parameter. Absent or empty is no intent; <c>true</c> / <c>false</c>
    /// (any case) are the intent; anything else, or <c>true</c> for a table outside <see cref="SecureIntentTables"/>, is a
    /// 400 <see cref="SecureIntentInvalidCode"/> in <paramref name="problem"/>. No I/O.
    /// </summary>
    internal static bool SecureIntentOf(string entity, string? secure, out IResult? problem)
    {
        problem = null;
        if (string.IsNullOrWhiteSpace(secure))
            return false;

        if (!bool.TryParse(secure.Trim(), out var asked))
        {
            problem = Problem(StatusCodes.Status400BadRequest, SecureIntentInvalidCode,
                "The 'secure' query parameter must be 'true' or 'false'. Nothing was created.");
            return false;
        }

        if (asked && !SecureIntentTables.Contains(entity))
        {
            problem = Problem(StatusCodes.Status400BadRequest, SecureIntentInvalidCode,
                $"A {Noun(entity)} cannot be created secure: only a project or a work assignment can be. Nothing was created.");
            return false;
        }

        return asked;
    }

    /// <summary>The route's code for a create that ended without a decision.</summary>
    internal const string NoDecisionCode = "child_record.no_decision";

    /// <summary>
    /// Task 017 (NFR-07): a <see cref="RecordCreationService"/> refusal in THIS route's contract. Every refusal the route gave
    /// before it moved onto the service keeps its status, its <c>reasonCode</c> and its body builder:
    /// <list type="bullet">
    /// <item>a caller Dataverse cannot name: the single 403 <see cref="CallerUnresolvedReasonCode"/>, its words unchanged;</item>
    /// <item>a question asked as the caller that failed at Dataverse: the caller's own status, code and message
    /// (<see cref="CallerFailure"/>) — an upstream 401 stays 401 here (task 017 notes, K-4);</item>
    /// <item>a record the row names that is missing or not the caller's to use: the uniform not-found
    /// (<see cref="ParentNotFound"/>), one body whatever the cause;</item>
    /// <item>a server-owned column, or the caller's own rights: 403 <see cref="DeniedCode"/>;</item>
    /// <item>a payload the route does not accept: 400 <see cref="InvalidPayloadCode"/>;</item>
    /// <item>a pre-write rule's coded refusal (the invoice-family guard): its own code, 400 — 500 when it could not decide —
    /// and "The {noun} was not saved: …", <see cref="InvoiceFamilyRefused"/>'s shape;</item>
    /// <item>the secure-create plan's 403 and 500 codes, and an isolated root removed again: their codes with the service's
    /// words (the route's own, <see cref="PlanRefused"/>);</item>
    /// <item>no owner: 409 through <see cref="ProblemDetailsHelper.RecordOwnerRefused(string?, string?, string, string?)"/>,
    /// with <c>traceId</c>;</item>
    /// <item>no decision: 500 <see cref="NoDecisionCode"/>.</item>
    /// </list>
    /// A refusal the route never gave — a check that faulted (503, NFR-01), a number conflict — is rendered by the shared map
    /// (<see cref="RecordCreationProblemMap"/>, ADR-019).
    /// </summary>
    internal static IResult RefusalResult(RecordCreationRefusal refusal, string entity, string traceId)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        var noun = Noun(entity);
        return refusal switch
        {
            // spaarke-ip-module-r1 task 021 (FR-07, ADR-019): an IP refusal carries its stable ip_ code as errorCode (and
            // reasonCode) with the correlation id, through the shared map: 400 for a rule, 409 for a duplicate identity, 500 undecided.
            { Code: var ipCode } when IpErrorCodes.IsIpCode(ipCode) => RecordCreationProblemMap.ToResult(refusal, entity, traceId),
            { Kind: RecordCreationRefusalKind.PrincipalUnresolved } => Problem(StatusCodes.Status403Forbidden,
                CallerUnresolvedReasonCode, $"You could not be identified in Dataverse, so the {noun} was not created."),
            { Kind: RecordCreationRefusalKind.Upstream, ClientFailure: { } failure } => CallerFailure(failure, entity),
            { Kind: RecordCreationRefusalKind.NotFoundOrDenied } => ParentNotFound(entity),
            { Kind: RecordCreationRefusalKind.BlockedColumn } => Problem(StatusCodes.Status403Forbidden, DeniedCode, refusal.Detail),
            { Kind: RecordCreationRefusalKind.Forbidden, Code: RecordCreationRefusal.DeniedCode } =>
                Problem(StatusCodes.Status403Forbidden, DeniedCode, refusal.Detail),
            // Task 049 fix round 2 (UAC-r2 D1): the secure-from-creation create's rights refusal is the delegation filter's,
            // in the filter's own shape.
            {
                Kind: RecordCreationRefusalKind.Forbidden, Code: DelegationRuleFilter.DenyWriteRequired
                    or DelegationRuleFilter.DenyShareRequired or DelegationRuleFilter.DenyCheckFailed
            } =>
                DelegationRuleFilter.DenyResult(refusal.Code, refusal.Detail, traceId),
            { Kind: RecordCreationRefusalKind.Invalid, Code: RecordCreationRefusal.InvalidPayloadCode } =>
                Problem(StatusCodes.Status400BadRequest, InvalidPayloadCode, refusal.Detail),
            { Kind: RecordCreationRefusalKind.Invalid, Code: RecordCreationRefusal.TableUnsupportedCode } =>
                Problem(StatusCodes.Status400BadRequest, UnsupportedTableCode, $"'{entity}' records are not created here."),
            { Kind: RecordCreationRefusalKind.Invalid or RecordCreationRefusalKind.Undecided, PreWrite.Code: not null } =>
                Problem(refusal.Kind == RecordCreationRefusalKind.Undecided
                        ? StatusCodes.Status500InternalServerError
                        : StatusCodes.Status400BadRequest,
                    refusal.Code, $"The {noun} was not saved: {refusal.Detail}"),
            { Kind: RecordCreationRefusalKind.Undecided, Code: RecordCreationRefusal.NoDecisionCode } =>
                Problem(StatusCodes.Status500InternalServerError, NoDecisionCode, "The record was not created."),
            { Kind: RecordCreationRefusalKind.Forbidden } => Problem(StatusCodes.Status403Forbidden, refusal.Code, refusal.Detail),
            { Kind: RecordCreationRefusalKind.Undecided } =>
                Problem(StatusCodes.Status500InternalServerError, refusal.Code, refusal.Detail),
            { Kind: RecordCreationRefusalKind.OwnerUnresolved, OwnerDecision: { IsForbidden: true } forbidden } =>
                ProblemDetailsHelper.RecordOwnerRefused(forbidden, noun, traceId),
            { Kind: RecordCreationRefusalKind.OwnerUnresolved } =>
                ProblemDetailsHelper.RecordOwnerRefused(refusal.Code, refusal.Detail, noun, traceId),
            _ => RecordCreationProblemMap.ToResult(refusal, entity, traceId),
        };
    }

    /// <summary>
    /// Ontology task 046: the secure-create plan's refusal (task 158 r1), in this route's contract. No AppendTo on a secure
    /// parent named only by the polymorphic pair is the uniform not-found (a typed lookup's is, too — the plan must not tell
    /// a caller which record is secure; the core (<see cref="CallerWriteAuthorization.PairTargetAsync"/>, #1612) decides the pair before
    /// the plan runs, so this arm is defence in depth); a caller walled off a secure parent is 403; a check that could not be made or a
    /// named team that could not be resolved is 500; a server-only column is 403; anything else (an unreadable parent flag)
    /// is the owner refusal, 409 — never "not secure". The split is <c>RecordCreationService.KindFor</c>'s.
    /// </summary>
    internal static IResult PlanRefused(RecordOwnerResolution plan, string entity, string traceId) => plan.RefusalCode switch
    {
        DataverseUserClientErrorCodes.AccessDenied => ParentNotFound(entity),
        Sprk.Bff.Api.Api.ExternalAccess.ProvisionProjectEndpoint.ReasonCreatorNoAccess
            or AccessFollowsParent.SecureFlagReasonCode
            or AccessInheritance.ServerOnlyReasonCode =>
            Problem(StatusCodes.Status403Forbidden, plan.RefusalCode!,
                $"The {Noun(entity)} was not created: {plan.Reason ?? "it may not be filed there"}."),
        Sprk.Bff.Api.Api.ExternalAccess.ProvisionProjectEndpoint.ReasonCreatorNoAccessUnverifiable
            or RecordOwnerRefusal.SecureOwnerTeamUnresolved =>
            Problem(StatusCodes.Status500InternalServerError, plan.RefusalCode!,
                $"The {Noun(entity)} was not created: {plan.Reason ?? "whether it may be filed there could not be decided"}."),
        _ => ProblemDetailsHelper.RecordOwnerRefused(plan, Noun(entity), traceId),
    };

    /// <summary>
    /// ebilling-r1 FR-05 (ISS-010, #1973): the invoice-family guard's refusal, run by the write core
    /// (<see cref="OwnedChildWrite.CheckInvoiceFamilyAsync"/>), in this route's contract with the guard's own stable code as
    /// <c>reasonCode</c>. What the row names is wrong (none, two or three core records, a value that is not a lookup, an
    /// invoice superseding one of another core record): 400. A read the guard needed that could not be used: 500 (fail
    /// closed, never "not set"). A record that cannot be found: the uniform not-found.
    /// </summary>
    internal static IResult InvoiceFamilyRefused(InvoiceFamilyCoreRecord refusal, string entity) => refusal.RefusalCode switch
    {
        InvoiceFamilyCoreRecordGuard.RecordNotFoundCode => ParentNotFound(entity),
        InvoiceFamilyCoreRecordGuard.ReadFailedCode or InvoiceFamilyCoreRecordGuard.UnknownEntityCode =>
            Problem(StatusCodes.Status500InternalServerError, refusal.RefusalCode!, $"The {Noun(entity)} was not saved: {refusal.Reason}"),
        _ => Problem(StatusCodes.Status400BadRequest, refusal.RefusalCode ?? InvalidPayloadCode,
            $"The {Noun(entity)} was not saved: {refusal.Reason}"),
    };

    /// <summary>
    /// #2799 (uac-r2): a locked invoice-family column the caller's update wrote, in this route's contract. Denied (no Write or
    /// Append on the row, no AppendTo on a record it names, or either does not exist — one answer) is the route's 403; an
    /// unanswered check is the invoice-family "could not be read" answer; nothing is written on either. Partly saved (K-1) is a
    /// 500 with fixed text.
    /// </summary>
    internal static IResult LockedWriteRefused(InvoiceFamilyLockedWrite.CallerPatchKind kind, string entity) => kind switch
    {
        InvoiceFamilyLockedWrite.CallerPatchKind.Denied => Problem(StatusCodes.Status403Forbidden, DeniedCode,
            $"The {Noun(entity)} was not saved: you do not have permission to change what it is filed under."),
        InvoiceFamilyLockedWrite.CallerPatchKind.PartlySaved => Problem(StatusCodes.Status500InternalServerError,
            InvoiceFamilyLockedWrite.LockedWritePartlySavedCode, InvoiceFamilyLockedWrite.PartlySavedMessage),
        _ => Problem(StatusCodes.Status500InternalServerError, InvoiceFamilyCoreRecordGuard.ReadFailedCode,
            $"The {Noun(entity)} was not saved: whether you may change what it is filed under could not be checked; nothing was written."),
    };

    /// <summary>
    /// A WhoAmI failure that means the caller has no Dataverse identity — Dataverse refusing them, no user context on the
    /// request, or no On-Behalf-Of token for them — the codes <c>SignalCoreRecordAccess</c> reads as unresolved (D-29).
    /// Throttling, a 5xx or a transport fault says nothing about who they are and stays their own error.
    /// </summary>
    internal static bool IsUnresolvedCaller(DataverseUserResponse failure) =>
        failure.ErrorCode is DataverseUserClientErrorCodes.AccessDenied
            or DataverseUserClientErrorCodes.UserContextRequired
            or DataverseUserClientErrorCodes.OboExchangeFailed
            or DataverseUserClientErrorCodes.OboNotConfigured;

    /// <summary>PATCH /api/v1/child-records/{table}/{id}.</summary>
    /// <remarks>
    /// <para><b><c>sprk_project</c></b> (unified-access-control-r2 task 195, #2352): files the project under a matter through
    /// its ADR-024 regarding pair — the shape <see cref="RecordCreationService"/> accepts on a project create, and the ONLY
    /// body accepted here for a project:</para>
    /// <code>
    /// PATCH /api/v1/child-records/sprk_project/{projectId}
    /// {
    ///   "sprk_regardingrecordid": "&lt;matter id&gt;",
    ///   "sprk_regardingrecordtype@odata.bind": "/sprk_recordtype_refs(&lt;the sprk_matter record type id&gt;)"
    /// }
    /// </code>
    /// <para>Both properties as strings, nothing else (the navigation property's case is not significant; a clear is not
    /// accepted). The optional query parameter <c>move</c> (default <c>false</c>) asks to move a project that is already filed
    /// under another record: without <c>?move=true</c> such a project is 409 <see cref="ProjectMatterFiling.AlreadyFiledCode"/>
    /// and nothing is written (a re-file is never a side effect); an unfiled project, or the same matter, is decided alike
    /// either way. The core is <see cref="ProjectMatterFiling.FileAsync"/>, shared with the chat update tool: 204 when filed,
    /// and when it was already filed under that matter (nothing written); 400 <see cref="NotFilingCode"/> for any other body,
    /// <see cref="InvalidPayloadCode"/> for a pair that is not whole, <see cref="ProjectMatterFiling.NotAMatterCode"/> when the
    /// pair names anything but a matter; 404 <see cref="NotFoundCode"/> for a project or matter the caller cannot use or that
    /// does not exist (one answer); 403 <see cref="DeniedCode"/> without Write and Append on the project; 409
    /// <see cref="ProjectMatterFiling.ChangedConcurrentlyCode"/> when the project changed while it was being filed,
    /// <see cref="ProjectMatterFiling.SecureMatterCode"/> under a secure matter (not supported yet, #1506), and the
    /// secure-root gate's refusals in their usual statuses. Nothing is written on any refusal. A project moved from a secure
    /// matter to an ordinary one is filed and stays secure.</para>
    /// </remarks>
    internal static Task<IResult> RefileAsync(
        string table,
        Guid id,
        [FromBody] JsonElement body,
        [FromServices] IDataverseUserClient user,
        [FromServices] IRecordOwnershipResolver ownership,
        [FromServices] CoreAncestorRestamper restamper,
        [FromServices] SecureChildReconciler children,
        [FromServices] IGenericEntityService appOnlyEntities,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct,
        [FromServices] SecureRootFilingGate? rootFiling = null,
        [FromServices] IFieldMappingDataverseService? appOnlyFields = null,
        [FromQuery] bool move = false)
    {
        var entity = (table ?? string.Empty).Trim().ToLowerInvariant();
        if (entity == ProjectMatterFiling.Table)
            return FileProjectAsync(id, body, user, restamper, rootFiling, appOnlyFields, httpContext, logger, ct, move);

        return RefileTables.Contains(entity)
            ? UpdateAsync(entity, id, body, user, ownership, restamper, children, httpContext, logger, ct,
                appOnlyEntities: appOnlyEntities)
            : Task.FromResult(Problem(StatusCodes.Status400BadRequest, UnsupportedTableCode,
                $"'{table}' records are not re-filed here."));
    }

    /// <summary>
    /// Task 195: the request-shape rule of a project's filing (no I/O): a JSON object with exactly the pair's id
    /// (<c>sprk_regardingrecordid</c>, a string) and its record-type bind (<c>sprk_regardingrecordtype@odata.bind</c>, a
    /// string). <c>null</c> when the body may proceed.
    /// </summary>
    internal static IResult? ProjectFilingShapeProblem(JsonElement body)
    {
        const string detail = "A project is filed here by its regarding pair only: 'sprk_regardingrecordid' (the matter's id) " +
                              "and 'sprk_regardingrecordtype@odata.bind' (the matter record type). Nothing was saved.";
        if (body.ValueKind != JsonValueKind.Object)
            return Problem(StatusCodes.Status400BadRequest, NotFilingCode, detail);

        bool id = false, type = false;
        foreach (var property in body.EnumerateObject())
        {
            if (!id && property.Value.ValueKind == JsonValueKind.String
                && string.Equals(property.Name, SecureRootInheritance.PairIdColumn, StringComparison.OrdinalIgnoreCase))
            {
                id = true;
                continue;
            }

            if (!type && property.Value.ValueKind == JsonValueKind.String
                && string.Equals(property.Name, SecureRootInheritance.PairTypeColumn + BindSuffix, StringComparison.OrdinalIgnoreCase))
            {
                type = true;
                continue;
            }

            return Problem(StatusCodes.Status400BadRequest, NotFilingCode, detail);
        }

        return id && type ? null : Problem(StatusCodes.Status400BadRequest, NotFilingCode, detail);
    }

    /// <summary>
    /// Task 195: <c>PATCH /api/v1/child-records/sprk_project/{id}</c> — the shape rule, the Web API payload mapped as the
    /// caller, then the one core (<see cref="ProjectMatterFiling.FileAsync"/>) with the route's re-stamp as its after-write
    /// step. See <see cref="RefileAsync"/> for the contract.
    /// </summary>
    internal static async Task<IResult> FileProjectAsync(
        Guid id,
        JsonElement body,
        IDataverseUserClient user,
        CoreAncestorRestamper restamper,
        SecureRootFilingGate? rootFiling,
        IFieldMappingDataverseService? appOnlyFields,
        HttpContext httpContext,
        ILogger logger,
        CancellationToken ct,
        bool move = false)
    {
        const string entity = ProjectMatterFiling.Table;
        if (ProjectFilingShapeProblem(body) is { } shape)
            return shape;

        if (rootFiling is null)
        {
            // Fail closed: without the gate nothing can tell whether the matter is secure.
            return Problem(StatusCodes.Status500InternalServerError, NoDecisionCode, "The project was not filed.");
        }

        var mapped = await DataverseWriteItemMapper.MapWebApiPayloadAsync(user, entity, body, ct).ConfigureAwait(false);
        if (mapped.ValidationError is { } invalid)
            return Problem(StatusCodes.Status400BadRequest, InvalidPayloadCode, invalid);
        if (mapped.ClientFailure is { } mapFailure)
            return CallerFailure(mapFailure, entity);

        var outcome = await ProjectMatterFiling.FileAsync(
                user, appOnlyFields, rootFiling, id, mapped.Item!, logger, httpContext.TraceIdentifier, ct, move: move,
                afterWrite: async () =>
                {
                    var restamp = await restamper.AfterWriteAsync(entity, id, mapped.Item!.Columns, CancellationToken.None)
                        .ConfigureAwait(false);
                    if (!restamp.Complete)
                    {
                        logger.LogWarning(
                            "[CHILD-RECORD] filed {Entity} {Id}, but the core-ancestor re-stamp did not finish (failures={Failures}); " +
                            "the reconciliation job repairs it, unless the table is held back there", entity, id, restamp.Failures.Count);
                    }
                })
            .ConfigureAwait(false);

        if (outcome.Wrote)
        {
            if (outcome.Secured is { IsComplete: false } secured)
            {
                logger.LogWarning("[CHILD-RECORD] filed {Entity} {Id}, but securing it did not finish ({Code}); the job completes it.",
                    entity, id, secured.ReasonCode);
            }

            return Results.NoContent();
        }

        logger.LogWarning("[CHILD-RECORD] filing of {Entity} {Id} refused: {Kind} {Code} (clientStatus={ClientStatus})",
            entity, id, outcome.Kind, outcome.Refusal?.RefusalCode, outcome.ClientFailure?.StatusCode);
        return ProjectFilingRefused(outcome, httpContext.TraceIdentifier);
    }

    /// <summary>Task 195: a refusal of <see cref="ProjectMatterFiling.FileAsync"/> in this route's contract.</summary>
    internal static IResult ProjectFilingRefused(ProjectMatterFiling.Outcome outcome, string traceId)
    {
        const string entity = ProjectMatterFiling.Table;
        const string notFound = "The project, or the matter it would be filed under, was not found. The project was not saved.";
        return outcome switch
        {
            { Kind: ProjectMatterFiling.OutcomeKind.ClientFailure, ClientFailure: { } failure } => CallerFailure(failure, entity),
            { Kind: ProjectMatterFiling.OutcomeKind.NotFound } => Problem(StatusCodes.Status404NotFound, NotFoundCode, notFound),
            { Kind: ProjectMatterFiling.OutcomeKind.Denied } => Problem(StatusCodes.Status403Forbidden, DeniedCode,
                outcome.Detail ?? "You do not have permission to change what this project is filed under."),
            { Kind: ProjectMatterFiling.OutcomeKind.Invalid } => Problem(StatusCodes.Status400BadRequest, InvalidPayloadCode,
                outcome.Detail ?? "The project was not saved."),
            { Kind: ProjectMatterFiling.OutcomeKind.NotAMatter } => Problem(StatusCodes.Status400BadRequest,
                ProjectMatterFiling.NotAMatterCode, outcome.Detail!),
            { Kind: ProjectMatterFiling.OutcomeKind.SecureMatter } => Problem(StatusCodes.Status409Conflict,
                ProjectMatterFiling.SecureMatterCode, outcome.Detail!),
            { Kind: ProjectMatterFiling.OutcomeKind.AlreadyFiled } => Problem(StatusCodes.Status409Conflict,
                ProjectMatterFiling.AlreadyFiledCode, outcome.Detail!),
            { Kind: ProjectMatterFiling.OutcomeKind.Conflict } => Problem(StatusCodes.Status409Conflict,
                ProjectMatterFiling.ChangedConcurrentlyCode, outcome.Detail!),
            { Kind: ProjectMatterFiling.OutcomeKind.Refused, Refusal: { } refusal } => refusal.RefusalCode switch
            {
                // The secure-create plan's split (PlanRefused), in a filing's words.
                DataverseUserClientErrorCodes.AccessDenied => Problem(StatusCodes.Status404NotFound, NotFoundCode, notFound),
                Sprk.Bff.Api.Api.ExternalAccess.ProvisionProjectEndpoint.ReasonCreatorNoAccess
                    or AccessFollowsParent.SecureFlagReasonCode
                    or AccessInheritance.ServerOnlyReasonCode =>
                    Problem(StatusCodes.Status403Forbidden, refusal.RefusalCode!,
                        $"The project was not filed: {refusal.Reason ?? "it may not be filed there"}."),
                Sprk.Bff.Api.Api.ExternalAccess.ProvisionProjectEndpoint.ReasonCreatorNoAccessUnverifiable
                    or RecordOwnerRefusal.SecureOwnerTeamUnresolved =>
                    Problem(StatusCodes.Status500InternalServerError, refusal.RefusalCode!,
                        $"The project was not filed: {refusal.Reason ?? "whether it may be filed there could not be decided"}."),
                _ => ProblemDetailsHelper.RecordOwnerRefused(refusal, Noun(entity), traceId),
            },
            _ => Problem(StatusCodes.Status500InternalServerError, NoDecisionCode, outcome.Detail ?? "The project was not filed."),
        };
    }

    /// <summary>
    /// The ONE browser re-file, shared by <c>PATCH /api/v1/child-records/{table}/{id}</c>,
    /// <c>PATCH /api/v1/events/{id}/filing</c> and <c>PATCH /api/communications/{id}/filing</c>.
    /// </summary>
    /// <param name="filingOnly">The event and communication filing routes (owner round 36): the payload may name only filing
    /// columns (<see cref="FilingShapeProblem"/>) — the routes' shape filter asks first; the handler asks again, so the
    /// contract holds for any caller of this method. A navigation property is the schema name of its lookup column
    /// (<c>sprk_RegardingMatter</c> → <c>sprk_regardingmatter</c>, live metadata, task 159 note §0.2(b)), so naming only
    /// <c>sprk_regarding…</c> properties writes only <c>sprk_regarding…</c> columns; an unknown navigation property is the
    /// mapper's 400.</param>
    /// <param name="appOnlyEntities">ebilling-r1 D-96: the app-only reader an invoice's lines are counted with when an update
    /// moves the invoice to another core record. Null on the event and communication filing routes, which write no invoice;
    /// an invoice core-lookup change without it fails closed.</param>
    /// <param name="ownerLookups">Task 166: the request's configuration cache, handed down the re-file by
    /// <c>PATCH /api/communications/{id}/filing</c> only. Null (every other route and in-process caller): each read is asked.</param>
    /// <param name="parallelFamilyProbes">Task 166: the same route's opt-in to the family walk's parallel probes.</param>
    /// <param name="deferredWalks">Task 166: the same request's documents whose family is walked with the record's own.</param>
    internal static async Task<IResult> UpdateAsync(
        string entity,
        Guid id,
        JsonElement body,
        IDataverseUserClient user,
        IRecordOwnershipResolver ownership,
        CoreAncestorRestamper restamper,
        SecureChildReconciler children,
        HttpContext httpContext,
        ILogger logger,
        CancellationToken ct,
        bool filingOnly = false,
        IGenericEntityService? appOnlyEntities = null,
        RecordOwnerLookupCache? ownerLookups = null,
        bool parallelFamilyProbes = false,
        DeferredFamilyWalks? deferredWalks = null)
    {
        RecordOwnerLookupCache.RequireRequestScoped(ownerLookups);

        // Task 166 (uac-r2 B3): the filing change asks a table's schema (its entity set) in several steps, as the same caller;
        // each EntityDefinitions read is made once for the request. Every row and access answer is read each time.
        if (ownerLookups is not null)
            user = CallerMetadataReadMemo.For(user, CallerMetadataReadMemo.RequestScope.Of(httpContext));

        // Task 158 part 3b: the communication's filing route also takes a status-only body (CommunicationFilingShapeProblem); the
        // event's stays filing-only.
        var statusOnly = filingOnly
                         && string.Equals(entity, "sprk_communication", StringComparison.Ordinal)
                         && IsAssociationStatusOnly(body);
        if (filingOnly
            && (string.Equals(entity, "sprk_communication", StringComparison.Ordinal)
                ? CommunicationFilingShapeProblem(body)
                : FilingShapeProblem(body, entity)) is { } shape)
        {
            return shape;
        }

        // The core record pair is fixed after create on BFF update paths (RecordTableRule.FixedAfterCreateColumns): asked on the
        // body's shape alone, before any read or write, so the contract holds for any table a caller of this core passes.
        if (RecordTableRules.RefuseFixedAfterCreateColumns(
                entity, body.ValueKind == JsonValueKind.Object ? body.EnumerateObject().Select(p => p.Name) : []) is { } fixedRefusal)
        {
            return Problem(StatusCodes.Status403Forbidden, DeniedCode, $"The {Noun(entity)} was not saved: {fixedRefusal.Reason}.");
        }

        // Task 048 fix round 1 (K1): a Signal, a Decision Record and a Budget Revision are changed only by their writers
        // (RecordTableRule.CreatedOnlyByItsWriter). Asked here, on the table alone, before any read or write, so the contract holds
        // for any table a caller of this core passes (the browser re-file routes, the chat re-file and the decision executors'
        // in-process update), whatever that caller checks first. Nothing is written.
        if (RecordTableRules.RefuseWriterOnlyTableUpdate(entity) is { } writerOnly)
            return Problem(StatusCodes.Status403Forbidden, DeniedCode, writerOnly.Reason!);

        // ebilling-r1 task 165d fix round (EB-D-207; uac-r2 U1 option A): and a column only the table's typed writer sets (the invoice's AP
        // export claim), on the body's shape alone, before any read or write. This route writes AS the caller, so only the column check is
        // asked here, never RefuseAppOnlyWrite. Nothing is written.
        if (RecordTableRules.RefuseWriterOnlyColumns(
                entity, body.ValueKind == JsonValueKind.Object ? body.EnumerateObject().Select(p => p.Name) : []) is { } writerOnlyColumn)
        {
            return Problem(StatusCodes.Status403Forbidden, RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode,
                $"The {Noun(entity)} was not saved: {writerOnlyColumn.Reason}.");
        }

        // And a message column of a communication, written only by the services that own message rows: on the body's shape alone,
        // before any read or write. Nothing is written.
        if (RecordTableRules.RefuseMessageColumns(
                entity, body.ValueKind == JsonValueKind.Object ? body.EnumerateObject().Select(p => p.Name) : []) is { } messageColumn)
        {
            return Problem(StatusCodes.Status403Forbidden, RecordTableRules.MessageServicesOnlyReasonCode,
                $"The {Noun(entity)} was not saved: {messageColumn.Reason}.");
        }

        var meta = await user.GetAsync(
            $"EntityDefinitions(LogicalName='{entity}')?$select=EntitySetName,PrimaryIdAttribute", ct).ConfigureAwait(false);
        if (!meta.IsSuccess)
            return CallerFailure(meta, entity);
        var entitySet = GetString(meta.Body, "EntitySetName");
        var primaryId = GetString(meta.Body, "PrimaryIdAttribute") ?? entity + "id";
        if (entitySet is null)
            return Problem(StatusCodes.Status500InternalServerError, "child_record.metadata", $"Table '{entity}' has no entity set.");

        // Ontology task 228 (#1984, D-111): an update that closes a To Do (completes or dismisses it) is checked below for an open
        // inquiry; the To Do's notes and matter, which that check reads, ride along on the row read.
        var closesTodo = string.Equals(entity, InquiryDispositionService.TodoTable, StringComparison.OrdinalIgnoreCase)
                         && InquiryDispositionService.ClosesTodo(body);

        // The caller must be able to READ the row; a row they cannot read and a row that does not exist get the same 404.
        // Its owning team rides along: a row that was isolated and is moved out loses its mirrored shares below.
        var row = await user.GetAsync(
            $"{entitySet}({id:D})?$select={primaryId},_owningteam_value"
            + (closesTodo ? $",{SignalReadService.TodoNotesColumn},{SignalReadService.TodoMatterColumn}" : string.Empty), ct).ConfigureAwait(false);
        if (!row.IsSuccess)
        {
            return row.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound
                ? Problem(StatusCodes.Status404NotFound, NotFoundCode, $"The {Noun(entity)} was not found.")
                : CallerFailure(row, entity);
        }

        if (closesTodo && await InquiryTodoCloseRefusalAsync(user, id, row.Body, logger, ct).ConfigureAwait(false) is { } inquiryRefusal)
            return inquiryRefusal;

        // Task 039 (FR-38): on a search-indexed table (an invoice, here) both index columns are the SERVER's — step 8 of the create
        // writes them from the owning business unit — so a body that names either has it dropped, never refused, and the
        // row's index stays as it is. Review R2 (NFR-07: drop, never refuse): a body that held ONLY the index is left with nothing to
        // write, and answers its normal success with nothing written (as it did before 039); a body that was empty to begin with
        // keeps the mapper's empty-update refusal.
        var indexDrop = RecordTableRules.DropSearchIndexFromUpdate(
            entity, id, body, RecordTableRules.SearchIndexOriginCaller, logger, httpContext.TraceIdentifier);
        body = indexDrop.Body;
        if (indexDrop.Emptied)
            return Results.NoContent();

        var mapped = await DataverseWriteItemMapper.MapWebApiPayloadAsync(user, entity, body, ct).ConfigureAwait(false);
        if (mapped.ValidationError is { } invalid)
            return Problem(StatusCodes.Status400BadRequest, InvalidPayloadCode, invalid);
        if (mapped.ClientFailure is { } mapFailure)
            return CallerFailure(mapFailure, entity);

        var serverOwned = mapped.Item!.Columns.FirstOrDefault(c =>
            OwnedChildWrite.ServerOwnedColumns.Contains(c) || RecordCreatorPerson.NamesColumn(c));
        if (serverOwned is not null)
        {
            return Problem(StatusCodes.Status403Forbidden, DeniedCode,
                $"Column '{serverOwned}' is set by the server — omit it.");
        }

        // Task 045b (owner decision 4 of 2026-11-04; rulings Q2, Q4, Q7): the ADR-024 pair is kept whole and in step BEFORE
        // anything is checked or written (the update planner, as the caller), so the re-file core's checks and the PATCH see the
        // pair as it will be written. A failed read is the caller's own failure; nothing is written.
        var prepared = await OwnedChildWrite.KeepRegardingPairWholeAsync(user, entity, entitySet, id, mapped.Item!, logger, ct)
            .ConfigureAwait(false);
        if (prepared.Refusal is { } pairRefusal)
        {
            return pairRefusal switch
            {
                { ClientFailure: { } failure } => CallerFailure(failure, entity),
                { Invalid: { } pairInvalid } => Problem(StatusCodes.Status400BadRequest, InvalidPayloadCode,
                    $"The {Noun(entity)} was not saved: {pairInvalid}"),
                { ParentUnavailable: true } => ParentNotFound(entity),
                // Task 045d: an invoice-family row's resolver fields that could not be derived — the guard's code, as the re-file core's.
                { InvoiceFamilyRefusal: { } family } => InvoiceFamilyRefused(family, entity),
                { Denied: { } denied } => Problem(StatusCodes.Status403Forbidden, DeniedCode, denied),
                _ => Problem(StatusCodes.Status500InternalServerError, "child_record.no_decision", "The record was not updated."),
            };
        }

        mapped = mapped with { Item = prepared.Item };

        // Task 035 (FR-13, FR-20): an edit of an inventor link or ownership row marks it LOCAL in the same write, so a later family push
        // asks a Confirm instead of overwriting it. Other tables: nothing is added. uac-r2 review F1: the marks are the server's columns
        // (a caller may not set them), so they stay APART from the caller's item: the re-file core refuses such columns on the item it is
        // given, and adds the marks to its own write only after (OwnedChildWrite.WithServerMarks).
        var serverMarks = IpFieldOwnership.LocalMarksFor(entity, mapped.Item!.Columns.Concat(mapped.Item.Lookups.Select(l => l.Column)));

        // #2799 (uac-r2): the application writer of a locked invoice-family column (checked as the caller first). Absent, a write
        // of one is unanswered and nothing is written (fail closed); a write without one never uses it.
        var lockedFields = httpContext.RequestServices?.GetService<IFieldMappingDataverseService>();

        OwnedChildWrite.RefileOutcome outcome;
        try
        {
            outcome = await OwnedChildWrite.RefileAsync(
                user, ownership, entity, id, entitySet, primaryId, mapped.Item!, CallerObjectId(httpContext), ct, appOnlyEntities,
                // fm task 054 piece 3b: the step that returns an unfiled Direct message to the Direct team.
                httpContext.RequestServices?.GetService<Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep>(),
                lockedFields, logger, httpContext.TraceIdentifier,
                serverMarks: serverMarks,
                renewals: httpContext.RequestServices?.GetService<Microsoft.Extensions.Options.IOptions<Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.IpRenewalsOptions>>(),
                releases: httpContext.RequestServices?.GetService<Sprk.Bff.Api.Services.Rules.Closures.ClosureReleaseInForce>(),
                ownerLookups: ownerLookups, parallelFamilyProbes: parallelFamilyProbes, deferredWalks: deferredWalks)
                .ConfigureAwait(false);

            // Task 158 fix round 1 (finding 5): a plain update that moves a communication's regarding pair is routed through
            // ReparentAsync (EmailDocumentFilingMirror.AroundPlainWriteAsync), which can meet the same unsettled owner; it is
            // answered by the same catch, never the global 500.
            if (outcome.NotARefile)
            {
                // An update that changes nothing the row is filed under: the caller's own PATCH, authorized by Dataverse. #2799: a
                // locked invoice-family column in it is checked as the caller and written as the app (a body without one: as before).
                // spaarkeai-word-add-in-r1 task 158: a communication's regarding link that is no ownership parent, or its association
                // status, runs the email-document mirror around the PATCH (OwnedChildWrite.PlainUpdateAsync); its refusal and its
                // unfinished result are answered below exactly as a re-file's are.
                // Task 035, uac-r2 review F1: this PATCH is the caller's item plus the server's marks, added here after the core's refusals.
                var item = OwnedChildWrite.WithServerMarks(entity, mapped.Item!, serverMarks);
                var acceptedChange = outcome.ActionChange;
                outcome = await OwnedChildWrite.PlainUpdateAsync(
                        user, httpContext.RequestServices?.GetService<Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror>(),
                        entity, id, item,
                        token => InvoiceFamilyLockedWrite.PatchAsCallerAsync(
                            user, lockedFields, entity, entitySet, id, item.JsonBody, logger, httpContext.TraceIdentifier, token),
                        ct, ownerLookups, parallelFamilyProbes, deferredWalks)
                    .ConfigureAwait(false);

                // Rules-engine task 405ag: written (PlainUpdateAsync answers NotARefile for that alone), so the engine rows of an Action this update
                // changed are read once more.
                if (outcome.NotARefile)
                    Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.SignalAfterWrite(acceptedChange, logger);
            }
        }
        catch (RecordOwnerUnsettledException)
        {
            // #2143: a concurrent writer kept the re-filed row's owner from settling. The caller's PATCH was written and its
            // filing put back or superseded (RecordOwnerUnsettledException remarks): reload and retry — not the global 500.
            logger.LogWarning("[CHILD-RECORD] re-file of {Entity} {Id}: its owner could not be settled against concurrent writers",
                entity, id);
            return ProblemDetailsHelper.RecordOwnerUnsettled(Noun(entity), httpContext.TraceIdentifier);
        }

        if (!outcome.NotARefile && !outcome.Written)
        {
            logger.LogWarning(
                "[CHILD-RECORD] re-file of {Entity} {Id} refused: denied={Denied} forbidden={Forbidden} owner={OwnerCode} " +
                "family={FamilyCode} clientStatus={ClientStatus}", entity, id, outcome.Denied is not null, outcome.Forbidden is not null,
                outcome.OwnerRefusal?.RefusalCode, outcome.InvoiceFamilyRefusal?.RefusalCode, outcome.ClientFailure?.StatusCode);
            return outcome switch
            {
                { ClientFailure: { } failure } => CallerFailure(failure, entity),
                { Invalid: { } pairInvalid } => Problem(StatusCodes.Status400BadRequest, InvalidPayloadCode,
                    $"The {Noun(entity)} was not saved: {pairInvalid}"),
                { ParentUnavailable: true } => ParentNotFound(entity),
                { InvoiceFamilyRefusal: { } family } => InvoiceFamilyRefused(family, entity),
                { LockedWrite: { } locked } => LockedWriteRefused(locked, entity),
                { Denied: { } denied } => Problem(StatusCodes.Status403Forbidden, DeniedCode, denied),
                { Forbidden: { } forbidden } => ProblemDetailsHelper.RecordOwnerRefused(forbidden, Noun(entity), httpContext.TraceIdentifier),
                // rules-engine 408b, uac-r2 pass 1 (F1-a): a row the engine-event lock's read did not find (gone since the caller's row
                // read above) gets the same 404 as a row that does not exist, never a retryable answer.
                { OwnerRefusal.RefusalCode: Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.NotFound } =>
                    Problem(StatusCodes.Status404NotFound, NotFoundCode, $"The {Noun(entity)} was not found."),
                { OwnerRefusal: { } refusal } => ProblemDetailsHelper.RecordOwnerRefused(refusal, Noun(entity), httpContext.TraceIdentifier),
                { SecureFilingRefused: { } secure } => ProblemDetailsHelper.RecordOwnerRefused(secure, Noun(entity), httpContext.TraceIdentifier),
                _ => Problem(StatusCodes.Status500InternalServerError, "child_record.no_decision", "The record was not updated."),
            };
        }

        // spaarkeai-word-add-in-r1 task 156 (uac-r2 Q4): THE step after a committed re-file — the re-stamp, the inherited Access
        // Permission refresh and the secure-child follow-up (RefileCompletionStep, moved there unchanged). Whether the row was
        // isolated before the write is read from its owning team, read as the caller before the write (it rides along on `row`).
        await RefileCompletionStep.AfterWriteAsync(
            entity, id, mapped.Item!.Columns, outcome,
            async () => GetString(row.Body, "_owningteam_value") is { } before && Guid.TryParse(before, out var beforeTeam)
                        && await children.IsFoundSecureOwnerTeamAsync(beforeTeam, ownerLookups, CancellationToken.None).ConfigureAwait(false),
            restamper, children, logger, ownerLookups, parallelFamilyProbes, deferredWalks).ConfigureAwait(false);

        // spaarkeai-word-add-in-r1 task 154 (review M3): a written re-file of an email communication whose email documents could not
        // all be re-filed with it is no success: 409 refile_unfinished, naming no record. The communication's change stands and it
        // carries the retry marker for task 158's pass (EmailDocumentFilingMirror).
        if (outcome.Resolution?.DocumentFilingUnfinished == true)
        {
            logger.LogWarning("[CHILD-RECORD] re-file of {Entity} {Id} written, but its email documents are not all re-filed with it",
                entity, id);
            // ADR-019: a title of its own — the communication's change was saved, so never "Record not saved".
            return Problem(StatusCodes.Status409Conflict, Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.UnfinishedReasonCode,
                Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.UnfinishedMessage,
                title: Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.UnfinishedTitle);
        }

        // Task 158 part 3b (uac-r2 condition d): a status change answers how many of the email's documents the person could not
        // re-file (left behind, the status stands), so the review panel never claims everything was filed.
        if (statusOnly)
            return Results.Ok(new CommunicationStatusChanged(outcome.Resolution?.EmailDocumentsNotWritable.Count ?? 0));

        // Task 158 fix round 1 (finding 4e; uac-r2 Undo ruling condition 4): a filing change of a communication that left some of
        // the email's documents behind (the person may not write them, G5) says how many, in the status change's 200 body, so the
        // panel's Undo (which clears the filing first) never claims they moved. With none left behind it answers 204, as before.
        if (filingOnly
            && string.Equals(entity, "sprk_communication", StringComparison.Ordinal)
            && outcome.Resolution?.EmailDocumentsNotWritable.Count is > 0 and var leftBehind)
        {
            return Results.Ok(new CommunicationStatusChanged(leftBehind));
        }

        return Results.NoContent();
    }

    /// <summary>
    /// Task 158 part 3b: the 200 body of a status-only change on <c>PATCH /api/communications/{id}/filing</c> — the number of the
    /// email's documents the caller may not write, which therefore did not follow (0 when none, or when nothing moved). Fix
    /// round 1 (finding 4e): also the 200 body of a filing change on that route that left at least one behind.
    /// </summary>
    internal sealed record CommunicationStatusChanged(int DocumentsLeftBehind);

    /// <summary>
    /// Ontology task 228 (#1984, D-111): an update that closes the "Record the outcome" To Do of an OPEN budget inquiry is refused with
    /// the commit route's 409 <see cref="DecisionCommitReasons.InquiryDispositionRequired"/>: that To Do is closed only by recording the
    /// inquiry's disposition (<c>POST /api/v1/inquiries/{id}/disposition</c>), which completes it. The identification is the worklist's
    /// own (<see cref="InquiryDispositionService.FindOpenInquiryOfTodoAsync"/>, as the caller: the To Do's notes hint, else its matter's
    /// open outbound inquiries; open and outbound only). A To Do with no inquiry, or whose inquiry is closed, is not refused (null). A
    /// lookup fault fails closed: 503 <see cref="InquiryCheckUnavailableCode"/>, logged; nothing is written either way.
    /// </summary>
    internal static async Task<IResult?> InquiryTodoCloseRefusalAsync(
        IDataverseUserClient user, Guid todoId, JsonElement? todo, ILogger logger, CancellationToken ct)
    {
        Guid? matterId = Guid.TryParse(GetString(todo, SignalReadService.TodoMatterColumn), out var matter) ? matter : null;
        var match = await InquiryDispositionService.FindOpenInquiryOfTodoAsync(
            user, logger, todoId, GetString(todo, SignalReadService.TodoNotesColumn), matterId, ct).ConfigureAwait(false);

        switch (match.Match)
        {
            case InquiryTodoMatch.OpenInquiry:
                logger.LogInformation(
                    "[CHILD-RECORD] closing To Do {Id} refused: it records the outcome of open inquiry {ServiceRequestId}", todoId, match.ServiceRequestId);
                return Problem(StatusCodes.Status409Conflict, DecisionCommitReasons.InquiryDispositionRequired, InquiryDispositionRequiredDetail);
            case InquiryTodoMatch.Unavailable:
                logger.LogWarning(
                    "[CHILD-RECORD] closing To Do {Id} refused: whether it records an open inquiry's outcome could not be read ({Reason})",
                    todoId, match.Reason);
                return Problem(StatusCodes.Status503ServiceUnavailable, InquiryCheckUnavailableCode,
                    "Whether this to-do records the outcome of a budget inquiry could not be checked, so nothing was saved. Try again.");
            default:
                return null;
        }
    }

    /// <summary>Ontology task 228: the words of the 409 for an open inquiry's To Do (shown to the person as is).</summary>
    internal const string InquiryDispositionRequiredDetail =
        "This to-do is completed by recording how the budget inquiry turned out, not here. Open it from the Worklist and record the " +
        "outcome; that completes the to-do. Nothing was saved.";

    /// <summary>Ontology task 228: whether a To Do records an open inquiry's outcome could not be read; nothing was written.</summary>
    internal const string InquiryCheckUnavailableCode = "child_record.inquiry_check_unavailable";

    private static Guid? CallerObjectId(HttpContext httpContext) =>
        Guid.TryParse(CallerResolution.ResolveObjectId(httpContext.User), out var oid) && oid != Guid.Empty ? oid : null;

    /// <summary>A failure the caller's own token met at Dataverse — their own status and message (never escalated).</summary>
    private static IResult CallerFailure(DataverseUserResponse response, string entity) =>
        response.StatusCode is >= 400 and < 600
            ? Problem(response.StatusCode, response.ErrorCode ?? "child_record.dataverse",
                response.ErrorMessage ?? $"The {Noun(entity)} could not be saved.")
            : Problem(StatusCodes.Status502BadGateway, response.ErrorCode ?? "child_record.dataverse",
                response.ErrorMessage ?? $"The {Noun(entity)} could not be saved.");

    private static IResult ParentNotFound(string entity) =>
        Problem(StatusCodes.Status404NotFound, NotFoundCode,
            $"A record this {Noun(entity)} is filed under was not found. The {Noun(entity)} was not saved.");

    private static IResult Problem(int status, string code, string detail, string? title = null) =>
        Results.Problem(statusCode: status, title: title ?? status switch
        {
            StatusCodes.Status400BadRequest => "Invalid request",
            StatusCodes.Status403Forbidden => "Not permitted",
            StatusCodes.Status404NotFound => "Not found",
            _ => "Record not saved",
        }, detail: detail, extensions: new Dictionary<string, object?> { ["reasonCode"] = code });

    /// <summary>The user-facing noun for a table, in the refusal messages.</summary>
    internal static string Noun(string entity) => entity switch
    {
        "sprk_todo" => "to-do",
        "sprk_event" => "event",
        "sprk_memo" => "memo",
        "sprk_invoice" => "invoice",
        "sprk_reportcard" => "report card",
        "sprk_analysis" => "analysis",
        "sprk_document" => "document",
        "sprk_communication" => "communication",
        "sprk_budget" => "budget",
        "sprk_kpiassessment" => "KPI assessment",
        "sprk_billingevent" => "billing event",
        "sprk_workassignment" => "work assignment",
        "sprk_project" => "project",
        "sprk_matter" => "matter",
        "sprk_ipfamily" => "IP family",
        "sprk_ipright" => "IP right",
        "sprk_iprightlink" => "IP right link",
        "sprk_ipinventor" => "inventor",
        "sprk_ipinventorlink" => "inventor link",
        "sprk_ipownership" => "IP ownership record",
        "sprk_iptrademarkclass" => "trademark class",
        "sprk_ipdesignitem" => "design item",
        _ => "record",
    };

    private static string? GetString(JsonElement? element, string property) =>
        element is { } e && e.TryGetProperty(property, out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString()
            : null;
}
