using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ip;
using static Sprk.Bff.Api.Api.Rules.RulesEndpoints;

namespace Sprk.Bff.Api.Api.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 027 (FR-04, FR-15, FR-27): the IP administrator routes, <c>/api/ip/admin</c>, its own route group (ADR-001) behind authorization, for internal users only
/// (<see cref="RequireInternalCallerAsync"/>, as every group under <c>/api/ip</c>), AND the IP Administrator role (<see cref="IpAdministratorAuthorizationFilter"/>, ADR-008). An external caller and a
/// caller without the role are 403, an unauthenticated call is 401. What an administrator may change is decided in
/// <see cref="IpAdminService"/>.
/// </summary>
/// <remarks>
/// <para><b>Routes.</b> <c>PATCH /api/ip/admin/filing-types/{id}</c> (a firm's name, hidden flag and suffix only; nothing else, no create);
/// <c>GET</c> and <c>PUT /api/ip/admin/numbering</c> (the family pattern and scope); <c>POST /api/ip/admin/families/{id}/renumber</c> and
/// <c>POST /api/ip/admin/rights/{id}/renumber</c> (an audited renumber that keeps the old number as an alias);
/// <c>POST /api/ip/admin/renewals/{id}/true-outcome</c> (the true outcome of a period whose statement "closed by mistake" has a record that is not trusted;
/// <see cref="IpRenewalByHand"/>). That one also asks the administrator's own rights on the renewal's right and its renewals;
/// <c>GET /api/ip/admin/unfinished</c> (what stays unfinished on IP rights, <see cref="IpUnfinishedList"/>: rights by name only when the administrator can read
/// them, a mistake about a renewal only with the administrator's own rights on the renewal rows, one general mark for all others).</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <c>IpEndpoints</c> (the IP group; its routes are typed record changes by
/// ordinary IP users) and <c>PersonAccessAdministrationEndpoints</c> (the role-gated admin route-group shape). Extension: a separate file
/// so the administrator gate sits on one group and no ordinary route can inherit it by accident, and so parallel IP tasks do not edit
/// one file. Cost of doing nothing: no way to rename, hide or re-suffix a filing type, set the numbering or correct a number (FR-04,
/// FR-15, FR-27).</para>
/// </remarks>
public static class IpAdminEndpoints
{
    /// <summary>Maps the administrator routes: their own group, <c>/api/ip/admin</c>, authorized, rate limited, for internal users only and behind the IP Administrator role.</summary>
    public static void MapIpAdminEndpoints(this WebApplication app)
    {
        var admin = app.MapGroup("/api/ip/admin")
            .WithTags("IP administration")
            .RequireRateLimiting("dataverse-query")
            .RequireAuthorization()
            .AddEndpointFilter(RequireInternalCallerAsync)
            .AddIpAdministratorAuthorizationFilter();

        admin.MapPatch("/filing-types/{id:guid}", ChangeFilingTypeAsync)
            .WithName("ChangeIpFilingTypeFirmColumns")
            .WithSummary("Rename, hide or re-suffix a filing type")
            .WithDescription("Changes the firm's name (sprk_firmnameoverride), hidden flag (sprk_ishidden) and number suffix " +
                "(sprk_firmsuffixoverride) of a filing type the caller can read; a blank name or suffix clears the override. Any other column is " +
                "Spaarke reference data and is refused 400 ip_reference_row_protected before anything is read. No route creates a filing type.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        admin.MapGet("/numbering", GetNumberingAsync)
            .WithName("GetIpFamilyNumbering")
            .WithSummary("Read the family numbering pattern and scope")
            .WithDescription("The firm's pattern and scope for new family reference numbers (the default when none is set). A stored value " +
                "that does not parse is reported in 'problem'.")
            .Produces(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        admin.MapPut("/numbering", SetNumberingAsync)
            .WithName("SetIpFamilyNumbering")
            .WithSummary("Set the family numbering pattern and scope")
            .WithDescription("Body: pattern (tokens {client}, {type}, {yy}, {yyyy} and exactly one {seq:n}) and scope (firm, client or type; " +
                "default firm). An invalid pattern is 400 ip_key_change_invalid. The pattern numbers families created afterwards; no existing " +
                "number changes.")
            .Produces(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        admin.MapPost("/families/{id:guid}/renumber", RenumberFamilyAsync)
            .WithName("RenumberIpFamily")
            .WithSummary("Renumber an IP family")
            .WithDescription(RenumberDescription("family"))
            .Produces(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        admin.MapPost("/rights/{id:guid}/renumber", RenumberRightAsync)
            .WithName("RenumberIpRight")
            .WithSummary("Renumber an IP right")
            .WithDescription(RenumberDescription("right"))
            .Produces(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // Close a renewal period by hand, slice S6: the one way to settle a period whose statement has a record that cannot be used.
        admin.MapPost("/renewals/{id:guid}/true-outcome", RecordTrueOutcomeAsync)
            .WithName("RecordIpRenewalTrueOutcomeAsAdministrator")
            .WithSummary("Record the true outcome when the record of the mistake cannot be used")
            .WithDescription("For a period stated as closed by mistake whose Decision Record is not trusted (ip_renewal_mistake_not_trusted on the ordinary route), and for no " +
                "other (409 ip_renewal_mistake_trusted). The IP Administrator role, and the administrator's own rights on the renewal's right and its renewals (404 " +
                "ip_record_not_found otherwise). The body, the checks and the other answers are those of POST /api/ip/renewals/{id}/true-outcome. The new Decision Record " +
                "says that the statement was not trusted, and why; the statement's own record stays as it is.")
            .Produces<IpRenewalByHand.TrueOutcomeRecorded>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        admin.MapGet("/unfinished", GetUnfinishedAsync)
            .WithName("GetIpUnfinishedFollowUps")
            .WithSummary("List what stays unfinished on IP rights")
            .WithDescription("Read fresh; nothing is stored or changed. 'entries': kind (CHANGE_OPEN, CHANGE_NOT_USABLE, OTHER_FILING_DATE, ENGINE_REFUSED, MISTAKE_NOT_TRUSTED, " +
                "SETTLEMENT_NOT_TRUSTED, ANSWERS_DIFFER, FILING_TYPE_ACTION, PRIORITY_STATEMENT, NOT_PAID_NOT_CLOSED), the right by id and name when the caller can read it (null for CHANGE_NOT_USABLE), a code, and since " +
                "when, where known. CHANGE_OPEN with the code ip_date_copy.setting_off: the setting Ip:PctFilingDateCorrection:Enabled was off when the follow-up last came to the right, " +
                "and nothing else holds it back; no fault, and nothing to correct on the right. 'othersExist': there are also entries about rights, or renewals of rights, that the caller can't read; no number and no kind. " +
                "Entries about statements on priority that the caller can't see in full are not part of this mark. 'notRead': the kinds that could not be read, " +
                "or not all of them; never an empty list instead. 'notComplete': there are more entries than the list goes through.")
            .Produces<IpUnfinishedList.Answer>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status500InternalServerError);
    }

    private static string RenumberDescription(string noun) =>
        $"Body: number. Writes the new reference number and its key copy, appends the old number to the alias and records the change in " +
        $"the audit history (the write is the administrator's own). A number another {noun} holds is 409 ip_number_collision; a {noun} " +
        "the caller cannot read is 404. Numbers of rights under a renumbered family do not change.";

    internal static Task<IResult> ChangeFilingTypeAsync(
        Guid id,
        [FromBody] JsonElement body,
        [FromServices] IDataverseUserClient user,
        [FromServices] IGenericEntityService entities,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct) =>
        // The application writes the row, so it needs the administrator the filter decided on this request.
        IpAdministratorAuthorizationFilter.DecisionOf(httpContext) is { IsAdministrator: true, SystemUserId: { } administrator }
            ? IpAdminService.ChangeFilingTypeAsync(id, body, user, entities, administrator, logger, httpContext.TraceIdentifier, ct)
            : Task.FromResult(IpAdministratorAuthorizationFilter.Refusal(httpContext));

    internal static Task<IResult> GetNumberingAsync(
        [FromServices] IGenericEntityService entities,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct) =>
        IpAdminService.ReadNumberingAsync(entities, logger, httpContext.TraceIdentifier, ct);

    internal static Task<IResult> SetNumberingAsync(
        [FromBody] JsonElement body,
        [FromServices] IGenericEntityService entities,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct) =>
        IpAdminService.SetNumberingAsync(body, entities, Actor(httpContext), logger, httpContext.TraceIdentifier, ct);

    internal static Task<IResult> RenumberFamilyAsync(
        Guid id,
        [FromBody] JsonElement body,
        [FromServices] IDataverseUserClient user,
        [FromServices] IGenericEntityService entities,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct) =>
        IpAdminService.RenumberAsync(IpFamilyInvariant.FamilyTable, id, body, user, entities, Actor(httpContext), logger, httpContext.TraceIdentifier, ct);

    internal static Task<IResult> RenumberRightAsync(
        Guid id,
        [FromBody] JsonElement body,
        [FromServices] IDataverseUserClient user,
        [FromServices] IGenericEntityService entities,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct) =>
        IpAdminService.RenumberAsync(IpFamilyInvariant.RightTable, id, body, user, entities, Actor(httpContext), logger, httpContext.TraceIdentifier, ct);

    internal static Task<IResult> RecordTrueOutcomeAsync(
        Guid id,
        [FromBody] JsonElement body,
        [FromServices] IpRenewalByHand renewals,
        HttpContext httpContext,
        CancellationToken ct) =>
        renewals.RecordTrueOutcomeOfUntrustedStatementAsync(id, body, Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(httpContext), httpContext.TraceIdentifier, ct);

    internal static Task<IResult> GetUnfinishedAsync(
        [FromServices] IGenericEntityService entities,
        [FromServices] IpClosedByMistakeReader mistakes,
        [FromServices] IDataverseUserClient user,
        [FromServices] CallerRecordAccessProbe callerAccess,
        [FromServices] TimeProvider clock,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct) =>
        // The list follows the rights of the administrator the filter decided on this request.
        IpAdministratorAuthorizationFilter.DecisionOf(httpContext) is { IsAdministrator: true, SystemUserId: { } administrator }
            ? IpUnfinishedList.ReadAsync(
                entities, mistakes, user, IpUnfinishedList.RenewalRightsOf(administrator, callerAccess, entities, logger), clock, logger, httpContext.TraceIdentifier, ct)
            : Task.FromResult(IpAdministratorAuthorizationFilter.Refusal(httpContext));

    /// <summary>The acting administrator's systemuserid, as the authorization filter established it (for the audit line).</summary>
    private static Guid? Actor(HttpContext httpContext) => IpAdministratorAuthorizationFilter.DecisionOf(httpContext)?.SystemUserId;
}
