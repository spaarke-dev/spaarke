using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ip;

namespace Sprk.Bff.Api.Api.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 036 (FR-19, NFR-02; design §8): the family wizard's routes, <c>/api/ip/family-wizard</c> (ADR-001), in their
/// own group behind authorization (ADR-008; root CLAUDE.md §9), mapped from <see cref="IpEndpoints.MapIpEndpoints"/>.
/// </summary>
/// <remarks>
/// <para><b>Routes.</b> <c>POST preview</c>: the members a run would create, with their filing types, parents, links, party rows,
/// copied fields, run keys, duplicate-check results and the engine's tasks; writes nothing (<see cref="IpFamilyWizardService.PreviewAsync"/>).
/// <c>POST commit</c>: the same body, committed in one change set by task 037 (<c>IpFamilyWizardService.CommitAsync</c>); until then
/// 501 <see cref="IpErrorCodes.WizardCommitNotAvailable"/> and nothing is written. POST for the preview too: the body carries member
/// facts, which never belong in a URL.</para>
/// <para><b>Authorization, in order.</b> The group requires an authenticated caller (401). A shape filter refuses a malformed body
/// (no basis right, an unknown action, no offices) with 400 before any I/O, so a 400 never becomes a 403. Then the record filter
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
            .RequireAuthorization();

        group.MapPost("/preview", PreviewAsync)
            .AddEndpointFilter(ValidateWizardRequestAsync)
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
            .WithSummary("Commit a family-wizard run (task 037)")
            .WithDescription("The preview's body, committed as one change set with a Decision Record entry (task 037). Until task 037 " +
                "lands: 501 ip_wizard_commit_not_available, and nothing is written.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
    }

    internal static Task<IResult> PreviewAsync(
        [FromBody] IpFamilyWizardRequest request,
        [FromServices] IpFamilyWizardService wizard,
        HttpContext httpContext,
        CancellationToken ct) =>
        wizard.PreviewAsync(request, httpContext.TraceIdentifier, ct);

    /// <summary>Task 037 implements the commit (<c>IpFamilyWizardService.CommitAsync</c>); until then nothing is written.</summary>
    internal static IResult CommitAsync([FromBody] IpFamilyWizardRequest request, HttpContext httpContext) =>
        IpLookupEndpoints.Problem(StatusCodes.Status501NotImplemented, IpErrorCodes.WizardCommitNotAvailable,
            "The family wizard's commit is not available yet. Nothing was written.", httpContext.TraceIdentifier);

    /// <summary>The shape filter: a malformed body is a 400 before the family check, so it never becomes a 403. No I/O.</summary>
    private static ValueTask<object?> ValidateWizardRequestAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var request = context.Arguments.OfType<IpFamilyWizardRequest>().FirstOrDefault();
        return IpFamilyWizardService.ShapeProblem(request) is { } problem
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
