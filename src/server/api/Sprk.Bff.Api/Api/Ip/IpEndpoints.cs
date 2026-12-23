using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;

namespace Sprk.Bff.Api.Api.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 021: the IP module's route group, <c>/api/ip</c> (ADR-001), behind authorization on every route
/// (ADR-008; root CLAUDE.md §9). IP records are CREATED through the shared child-records route
/// (<c>POST /api/v1/child-records/{table}</c>, <c>RecordCreationService</c> with the IP table rules), not here.
/// </summary>
/// <remarks>
/// <para><b>Routes.</b> <c>PATCH /api/ip/{table}/{id}/key-fields</c>: the typed key-field change (owner 2026-12-08, E1;
/// <see cref="IpKeyFieldChange"/>). <c>PATCH /api/ip/rights/{id}/stage</c>: the typed stage change (task 023, FR-14;
/// <see cref="IpStageChange"/>). <c>PATCH /api/ip/rights/{id}/base-date</c>: the typed base-date change (B4;
/// <see cref="IpBaseDateChange"/>). Later IP tasks add their routes to this group.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <c>ChildRecordEndpoints</c> (the create and re-file of child
/// records). Extension: its update core is the generic path the owner locked the key fields out of, so the typed change cannot
/// live there without becoming the second update pipeline the owner rejected (E1, option A3). Cost of doing nothing: no route
/// changes a right's office, number or family after create.</para>
/// </remarks>
public static class IpEndpoints
{
    public static void MapIpEndpoints(this WebApplication app)
    {
        // Task 028: the read lookups the wizards fill their pickers from (their own group, /api/ip/lookups).
        app.MapIpLookupEndpoints();

        var group = app.MapGroup("/api/ip")
            .WithTags("IP")
            .RequireRateLimiting("dataverse-query")
            .RequireAuthorization();

        group.MapPatch("/{table}/{id:guid}/key-fields", ChangeKeyFieldsAsync)
            .WithName("ChangeIpKeyFields")
            .WithSummary("Change the key fields of an IP right or family")
            .WithDescription("Changes a right's office, IP type, filing type, application or international number, or family, or " +
                "a family's IP type: the fields every generic update refuses. Body: a JSON object of logical names (a lookup as a bare " +
                "GUID or null, the IP type as its choice value, a number as printed text or null). Read and written as the caller; for a right, " +
                "the caller's Write on it is confirmed first (403 record_creation.denied when denied or not confirmed), then its stored status " +
                "(500 ip_check_failed when it cannot be confirmed; 409 ip_change_conflict when the right changed); " +
                "every IP check runs on the row as it will be and the identity number is derived again. A duplicate identity is 409 " +
                "ip_identity_duplicate. A new filing type on a right in an active stage needs the base date its creating Action code names, " +
                "already on the right (400 ip_base_date_required; set it first through PATCH /api/ip/rights/{id}/base-date).")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // Task 035 (DEF-6): the typed party change; the columns the party rules decide on are fixed after create on the generic paths.
        group.MapPatch("/{table}/{id:guid}/party", ChangePartyAsync)
            .WithName("ChangeIpParty")
            .WithSummary("Change an inventor link or ownership row")
            .WithDescription("Changes an inventor link's order or share, or an ownership row's owner (organisation or contact), share, " +
                "from-date or to-date: the columns the party rules decide on, which every generic update refuses. Body: a JSON object of " +
                "logical names (a lookup as a bare GUID or null, a share as a number, a date as yyyy-MM-dd). The target (right or family) " +
                "never changes: delete the row and create it again. Read and written as the caller; the party rules and the inventor-order " +
                "rule run on the row as it will be, and the row stops following the family (sprk_inheritedfromfamily is cleared). " +
                "A duplicate order is 400 ip_inventor_order_duplicate.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        // Task 025: the one BFF delete of an IP link; every generic delete path refuses the table (GenericDeleteOnlyRefused).
        group.MapDelete("/iprightlinks/{id:guid}", DeleteLinkAsync)
            .WithName("DeleteIpRightLink")
            .WithSummary("Delete an IP link")
            .WithDescription("Deletes one link (sprk_iprightlink) as the caller, unless it is a link the right's filing type requires and the " +
                "right is not Planned: that is 400 ip_required_link_missing and nothing is deleted. A link, or a right, the caller cannot " +
                "read is 404. A link is retyped by deleting it and creating another; its type is fixed after create.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // Task 023: the typed stage change (FR-14); the lifecycle is derived, never written.
        group.MapPatch("/rights/{id:guid}/stage", ChangeStageAsync)
            .WithName("ChangeIpRightStage")
            .WithSummary("Move an IP right to another stage")
            .WithDescription("Moves a right to the stage the body names; the lifecycle and the ST.27 state and stage are derived from the " +
                "stage row (the state of a Closed right from the closed-reason row) and never written directly. Body: sprk_stageid " +
                "(required), sprk_closedreasonid (a closing stage needs one), and optionally sprk_approvedbyuserid or " +
                "sprk_approvedbycontactid and sprk_approvedtofileon. A move to Approved to file stamps the acting user and today when " +
                "none is given. A move out of Planned needs the right's filing date or national-phase entry date (400 ip_base_date_required " +
                "and nothing written, unless it is a close or the filing type's creating Action code is NONE) and a filing type (400 ip_filing_type_required). The right is read as the caller, and their Write and Append on it are confirmed as the caller before any rule, and its stored status is confirmed (500 ip_check_failed when it cannot be); the classification and status checks run on the right as it will be. " +
                "A close without a reason is 400 ip_close_without_reason. A close for a non-routine reason (abandoned, withdrawn, " +
                "surrendered, stop prosecution) is written with its Decision Record in one transaction. Before any write the caller's AppendTo on " +
                "the stage, the closed reason and the approver is confirmed as the caller. A permission that is denied or cannot be confirmed is 403 " +
                "record_creation.denied, one answer for both; an approver who is not found or not available to the caller is 404 " +
                "ip_record_not_found. The change is written by the application, conditional on the version read (409 ip_change_conflict when the " +
                "right changed in between); 500 ip_check_failed when it could not be confirmed: reload before trying again.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        // B4 (owner rule 2026-12-17, uac-r2 option (b)): the typed base-date change; the two base dates are fixed after create on the generic paths.
        group.MapPatch("/rights/{id:guid}/base-date", ChangeBaseDateAsync)
            .WithName("ChangeIpRightBaseDate")
            .WithSummary("Set, correct or clear an IP right's base dates")
            .WithDescription("Changes a right's filing date and/or national-phase entry date: the base dates every generic update refuses. Body: " +
                "sprk_filingdate and/or sprk_nationalphaseentrydate, each a date as yyyy-MM-dd (1753-01-01 or later) or null to clear it. Setting or correcting a date is " +
                "always allowed. Clearing the date the right's filing type's creating Action code needs while the right is in an active stage " +
                "(neither Planned nor Closed) is 400 ip_base_date_required and nothing is written; clearing the other date is allowed; a right with " +
                "no filing type is 400 ip_filing_type_required; a code that cannot be read or names no known date is 500 ip_check_failed. The right " +
                "is read and the code read as the caller, Write on the right is checked as the caller (403 when denied), its stored status is confirmed (500 ip_check_failed when it cannot be), and the dates are written " +
                "by the application, conditional on the version read (409 ip_change_conflict when the right changed in between). When the change sets " +
                "the date the filing type's code names and the right has a creating Action, that Action's base date is set to the same date in " +
                "the same transaction (both or neither; an Action the application did not write for this right is 500 ip_check_failed, nothing " +
                "written). The rules engine is not yet told of a changed date.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        // Task 027 (FR-04, FR-15, FR-27): the IP administrator routes, /api/ip/admin, behind the IP Administrator role. They declare their
        // own group (Api/Ip/IpAdminEndpoints.cs), so the route guard reads them in that file and no group is passed across files.
        app.MapIpAdminEndpoints();

        // Task 036 (FR-19): the family wizard's preview and commit routes, /api/ip/family-wizard (their own group and file, like the admin
        // routes, so the route guard reads the group where it is declared).
        app.MapIpFamilyWizardEndpoints();

        // Task 061 (FR-21): the fact read model, GET /api/ip/rights/{id}/facts (their own group and file, for the same reason).
        app.MapIpFactEndpoints();
    }

    internal static Task<IResult> ChangePartyAsync(
        string table,
        Guid id,
        [FromBody] JsonElement body,
        [FromServices] IDataverseUserClient user,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct) =>
        IpPartyChange.ApplyAsync(table, id, body, user, logger, httpContext.TraceIdentifier, ct);

    internal static Task<IResult> DeleteLinkAsync(
        Guid id,
        [FromServices] IDataverseUserClient user,
        [FromServices] IGenericEntityService entities,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct) =>
        IpLinkChange.DeleteAsync(id, user, entities, logger, httpContext.TraceIdentifier, ct);

    internal static Task<IResult> ChangeStageAsync(
        Guid id,
        [FromBody] JsonElement body,
        [FromServices] IDataverseUserClient user,
        [FromServices] IGenericEntityService entities,
        [FromServices] Sprk.Bff.Api.Services.Signals.DecisionRecordWriter records,
        [FromServices] Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe callerAccess,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct) =>
        IpStageChange.ApplyAsync(id, body, user, entities,
            new IpBaseDateChange.WriteAccess(callerAccess, Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(httpContext)),
            logger, httpContext.TraceIdentifier, ct, clock: null, closeRecords: records,
            confirmed: new IpStageChange.ConfirmedRaise(
                // Resolved lazily, inside the hook's try (like the create hook): a fault building the raiser must not 500 the stage move.
                () => httpContext.RequestServices.GetService<Sprk.Bff.Api.Services.Ip.Engine.IpCreatingActionRaiser>(),
                Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(httpContext)));

    internal static Task<IResult> ChangeBaseDateAsync(
        Guid id,
        [FromBody] JsonElement body,
        [FromServices] IDataverseUserClient user,
        [FromServices] IGenericEntityService entities,
        [FromServices] Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe callerAccess,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct) =>
        IpBaseDateChange.ApplyAsync(id, body, user, entities,
            new IpBaseDateChange.WriteAccess(callerAccess, Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(httpContext)),
            logger, httpContext.TraceIdentifier, ct);

    internal static Task<IResult> ChangeKeyFieldsAsync(
        string table,
        Guid id,
        [FromBody] JsonElement body,
        [FromServices] IDataverseUserClient user,
        [FromServices] IGenericEntityService entities,
        [FromServices] IRecordOwnershipResolver ownership,
        [FromServices] CoreAncestorRestamper restamper,
        [FromServices] Sprk.Bff.Api.Services.Access.SecureChildReconciler children,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct) =>
        // Task 030: a family move re-derives the owner and re-stamps the rows filed under the right.
        IpKeyFieldChange.ApplyAsync(table, id, body, user, entities, logger, httpContext.TraceIdentifier, ct,
            new IpKeyFieldChange.FamilyMove(ownership, restamper, children, CallerObjectId(httpContext)));

    /// <summary>The caller's Entra object id (the <c>oid</c> claim), for the reparent of a family move.</summary>
    private static Guid? CallerObjectId(HttpContext httpContext) =>
        Guid.TryParse(CallerResolution.ResolveObjectId(httpContext.User), out var oid) && oid != Guid.Empty ? oid : null;
}

