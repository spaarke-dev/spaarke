using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using static Sprk.Bff.Api.Api.Rules.RulesEndpoints;

namespace Sprk.Bff.Api.Api.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 036 (FR-19, NFR-02; design §8): the family wizard's routes, <c>/api/ip/family-wizard</c> (ADR-001), in their
/// own group behind authorization (ADR-008; root CLAUDE.md §9), mapped from <see cref="IpEndpoints.MapIpEndpoints"/>.
/// </summary>
/// <remarks>
/// <para><b>Routes.</b> <c>POST preview</c>: the members a run would create, with their filing types, parents, links, party rows,
/// copied fields, run keys, duplicate-check results and the engine's tasks; writes nothing (<see cref="IpFamilyWizardService.PreviewAsync"/>).
/// <c>POST commit</c>: the same body with the preview's run token; the member rights are created synchronously
/// (<see cref="IpFamilyWizardService.CommitAsync"/>, task 037b b2b) and the run's background job completes the rest. POST for the preview
/// too: the body carries member facts, which never belong in a URL.</para>
/// <para><b>Authorization, in order.</b> The group requires an authenticated caller (401) who is an internal user (403;
/// <see cref="RequireInternalCallerAsync"/>, as on every group under <c>/api/ip</c>). A shape filter refuses a malformed body
/// (no basis right, an unknown action, no offices) with 400 before any I/O about the request, so a 400 never becomes a 403. Then the record filter
/// (<see cref="RecordRouteAccessAuthorizationFilterExtensions"/>, operation <c>read</c>) checks the caller can read the basis right's
/// FAMILY: the family is read off the basis right AS THE CALLER, so a right the caller cannot read, a right that does not exist and a
/// family the caller cannot read are the same 403. The handler then reads everything as the caller (IpFamilyWizardService).</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <c>IpEndpoints</c> (typed changes of one record), <c>IpLookupEndpoints</c>
/// (pickers). Extension: neither previews or commits N new rights, and a group of its own keeps one authorization shape per file (the
/// route guard reads the group in this file). Cost of doing nothing: no route previews a family-wizard run (FR-19).</para>
/// </remarks>
public static class IpFamilyWizardEndpoints
{
    private const string FamilyEntitySet = "sprk_ipfamilies";

    public static void MapIpFamilyWizardEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/ip/family-wizard")
            .WithTags("IP")
            .RequireRateLimiting("dataverse-query")
            .RequireAuthorization()
            .AddEndpointFilter(RequireInternalCallerAsync);

        group.MapPost("/preview", PreviewAsync)
            .AddEndpointFilter(ValidatePreviewRequestAsync)
            .AddRecordRouteAccessAuthorizationFilter("read", ResolveBasisFamilyAsync)
            .WithName("PreviewIpFamilyWizard")
            .WithSummary("Preview the members a family-wizard run would create")
            .WithDescription("Body: basisRightId, action (paris-filing, pct-national-phase, ep-validation, unitary-effect, divisional, " +
                "continuation), members (office code, facts, confirmPossibleDuplicate, approval facts, target filing date), optional runToken " +
                "(issued by the previous preview; a client runId is not read) and matterId. Returns a protected runToken for the commit (with runTokenExpiresOn), and each member's filing type and parent (set automatically), links, " +
                "inventor and ownership rows inherited from the family, copied fields for its purpose key, run key, duplicate-check result " +
                "and status (ready, needs-confirmation, cannot-evaluate-yet, cannot-create, already-created), and the rules engine's tasks. " +
                "Writes nothing. Everything is read as the caller: a record the caller cannot read is left out. The caller must be able to " +
                "read the basis right's family: otherwise 403, the same for a right that does not exist.")
            .Produces<IpFamilyWizardPreview>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        group.MapPost("/commit", CommitAsync)
            .AddEndpointFilter(ValidateWizardRequestAsync)
            .AddRecordRouteAccessAuthorizationFilter("read", ResolveBasisFamilyAsync)
            .WithName("CommitIpFamilyWizard")
            .WithSummary("Commit a family-wizard run")
            .WithDescription("The preview's body with the preview's runToken; or, on the engine path, only runId (the rules-engine run), " +
                "familyId, intentId and optional approvals (memberKey, approvedByUserId, approvedOn): the server composes the members from " +
                "the engine's stored proposal, and a body that also sends members is a 400. The server re-composes the run, checks the caller, binds the " +
                "run and creates the member rights (Planned) synchronously; the links and the Decision Record are completed by the run's " +
                "background job (jobState). Returns runId, familyId, jobState and per member index, runKey, status (created, " +
                "already-created, refused, planned), rightId and errorCode. 201 when this call created a member, else 200; every " +
                "whole-request refusal of access, run or token is the same 403.")
            .Produces<IpFamilyWizardCommitResult>(StatusCodes.Status201Created)
            .Produces<IpFamilyWizardCommitResult>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    internal static Task<IResult> PreviewAsync(
        [FromBody] IpFamilyWizardRequest request,
        [FromServices] IpFamilyWizardService wizard,
        HttpContext httpContext,
        CancellationToken ct) =>
        wizard.PreviewAsync(request, httpContext.TraceIdentifier, ct);

    /// <summary>
    /// Task 037b (b2b): the commit's synchronous part (<see cref="IpFamilyWizardService.CommitAsync"/>). The caller is the authenticated
    /// request's (its bearer token and object id), never anything from the body. The engine path's handle (engine run, intent) is in the
    /// body and only the engine's own answer turns it into a run (<see cref="IpWizardRunBinding"/>).
    /// </summary>
    internal static async Task<IResult> CommitAsync(
        [FromBody] IpFamilyWizardRequest request,
        [FromServices] IpFamilyWizardService wizard,
        HttpContext httpContext,
        CancellationToken ct)
    {
        var caller = new IpWizardCommitCaller(
            Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(httpContext),
            Guid.TryParse(CallerResolution.ResolveObjectId(httpContext.User), out var oid) && oid != Guid.Empty ? oid : null);
        return ResultOf(await wizard.CommitAsync(request, caller, httpContext.TraceIdentifier, ct).ConfigureAwait(false));
    }

    /// <summary>The commit's HTTP answer: the whole-request refusal as it is; 201 when this call created a member; else 200.</summary>
    internal static IResult ResultOf(IpFamilyWizardCommitResult result) =>
        result.Failure ?? (result.CreatedAny ? Results.Json(result, statusCode: StatusCodes.Status201Created) : Results.Ok(result));

    /// <summary>The shape filter: a malformed body is a 400 before the family check, so it never becomes a 403. No I/O.</summary>
    private static ValueTask<object?> ValidateWizardRequestAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        Validate(context, next, IpFamilyWizardService.ShapeProblem);

    /// <summary>The preview's shape filter: the commit's, and the engine path is not previewed (task 037b engine path).</summary>
    private static ValueTask<object?> ValidatePreviewRequestAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        Validate(context, next, IpFamilyWizardService.PreviewShapeProblem);

    private static ValueTask<object?> Validate(
        EndpointFilterInvocationContext context, EndpointFilterDelegate next, Func<IpFamilyWizardRequest?, string?> shapeProblem)
    {
        var request = context.Arguments.OfType<IpFamilyWizardRequest>().FirstOrDefault();
        return shapeProblem(request) is { } problem
            ? ValueTask.FromResult<object?>(IpLookupEndpoints.Problem(StatusCodes.Status400BadRequest, IpErrorCodes.WizardRequestInvalid, problem,
                context.HttpContext.TraceIdentifier))
            : next(context);
    }

    /// <summary>
    /// The record the routes are authorized on: the basis right's family, read off the right AS THE CALLER. A right the caller cannot
    /// read, a right that does not exist, a right with no family and a failed read all throw, and a throw denies (one 403).
    /// </summary>
    private static async ValueTask<(string EntitySet, Guid RecordId)?> ResolveBasisFamilyAsync(EndpointFilterInvocationContext context)
    {
        var request = context.Arguments.OfType<IpFamilyWizardRequest>().FirstOrDefault()
                      ?? throw new InvalidOperationException("The request names no basis right.");
        // Task 037b engine path: the body names the family itself (the shape filter required it); the route is authorized on it directly,
        // and the commit's gate then requires Write on it as the caller.
        if (request.IsEnginePath)
            return (FamilyEntitySet, request.FamilyId ?? throw new InvalidOperationException("The engine path names no family."));
        var basis = request.BasisRightId ?? throw new InvalidOperationException("The request names no basis right.");
        var user = context.HttpContext.RequestServices.GetRequiredService<IDataverseUserClient>();
        var family = $"_{IpFamilyInvariant.FamilyColumn}_value";
        var answer = await user.GetAsync($"sprk_iprights?$select=sprk_iprightid,{family}&$filter=sprk_iprightid eq {basis:D}",
            context.HttpContext.RequestAborted).ConfigureAwait(false);
        if (answer.IsSuccess && answer.Body is { ValueKind: JsonValueKind.Object } body
            && body.TryGetProperty("value", out var rows) && rows.ValueKind == JsonValueKind.Array && rows.GetArrayLength() == 1
            && rows[0].TryGetProperty(family, out var value) && Guid.TryParse(value.GetString(), out var familyId) && familyId != Guid.Empty)
        {
            return (FamilyEntitySet, familyId);
        }

        throw new InvalidOperationException("The basis right's family could not be read as the caller.");
    }
}
