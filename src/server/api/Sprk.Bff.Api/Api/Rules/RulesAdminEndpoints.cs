using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Rules.Admin;

namespace Sprk.Bff.Api.Api.Rules;

// The Admin area of the docketing rules engine (spaarke-rules-engine-r1 task 418, FR-26, design 14.2): the docketing settings.
//   GET  /api/rules/settings                                   the settings in force (the defaults, seeded false, before the first change)
//   GET  /api/rules/settings/versions/{versionId}              one settings version (404 for an id that is not one of this environment's)
//   POST /api/rules/settings/proposals                         save a change (the whole settings document) as a version not in force
//   POST /api/rules/settings/proposals/{versionId}/apply       put a proposal in force ({ "previewId": ... } when it can switch rules off)
// Every route: the administrator policy "SystemAdmin" (Admin or SystemAdmin app role; anonymous 401, non-admin 403) AND the docketing
// administrator marker (RequireDocketingAdministrator: the caller's own prvReadsprk_RuleSimulation, asked of Dataverse as the caller; not
// held 403, a fault 403 system_failure; owner decision 2026-12-11). The writes are the application's (ADR-028); the caller is recorded as
// the version's author. Errors are ProblemDetails with a stable errorCode (ADR-019); logs carry ids only (ADR-015).
public static partial class RulesEndpoints
{
    /// <summary>The largest proposal body read: the settings column limit in UTF-8 worst case, plus the envelope.</summary>
    private const long SettingsBodyBytes = (DocketingSettingsStore.RuleBodyMaxLength * 4L) + 1024;

    static partial void RegisterAdminRoutes(RouteGroupBuilder group)
    {
        group.MapGet("/settings", GetSettings)
            .RequireAuthorization("SystemAdmin")
            .RequireDocketingAdministrator()
            .WithName("GetDocketingSettings")
            .WithSummary("The docketing settings in force")
            .Produces<SettingsVersionView>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/settings/versions/{versionId:guid}", GetSettingsVersion)
            .RequireAuthorization("SystemAdmin")
            .RequireDocketingAdministrator()
            .WithName("GetDocketingSettingsVersion")
            .WithSummary("One docketing settings version")
            .Produces<SettingsVersionView>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/settings/proposals", ProposeSettings)
            .RequireAuthorization("SystemAdmin")
            .RequireDocketingAdministrator()
            .Accepts<object>("application/json")
            .WithName("ProposeDocketingSettings")
            .WithSummary("Save a docketing settings change as a version that is not in force")
            .WithDescription("Body: the whole settings document (content/docketing/schema/settings.schema.json). Checked against the schema and the applied rules release: a Mandatory rule cannot be switched off or lose its reminders, and a gate can only be made stricter.")
            .Produces<SettingsProposal>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/settings/proposals/{versionId:guid}/apply", ApplySettings)
            .RequireAuthorization("SystemAdmin")
            .RequireDocketingAdministrator()
            .WithName("ApplyDocketingSettings")
            .WithSummary("Put a docketing settings proposal in force")
            .WithDescription("Body (optional): { \"previewId\": \"<sprk_rulesimulation id>\" }. Required when the change can switch rules off: a completed impact preview of this proposal, asked for by the caller, less than 30 minutes old.")
            .Produces<SettingsApplied>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    internal static async Task<IResult> GetSettings(HttpContext http, [FromServices] DocketingSettingsService settings, CancellationToken ct) =>
        await RunSettingsAsync(http, () => settings.GetCurrentAsync(ct), StatusCodes.Status200OK).ConfigureAwait(false);

    internal static async Task<IResult> GetSettingsVersion(Guid versionId, HttpContext http, [FromServices] DocketingSettingsService settings, CancellationToken ct) =>
        await RunSettingsAsync(http, () => settings.GetVersionAsync(versionId, ct), StatusCodes.Status200OK).ConfigureAwait(false);

    internal static async Task<IResult> ProposeSettings(
        HttpContext http, [FromServices] DocketingSettingsService settings, [FromServices] ICallerSystemUserResolver callers,
        [FromServices] ILogger<DocketingSettingsService> logger, CancellationToken ct)
    {
        if (await SettingsCallerOf(http, callers, logger, ct).ConfigureAwait(false) is not { } caller)
        {
            return Problem(StatusCodes.Status403Forbidden, DocketingSettingsErrors.CallerUnresolved, "The caller has no active Dataverse user.", http);
        }

        if (http.Request.ContentLength > SettingsBodyBytes)
        {
            return Problem(StatusCodes.Status413PayloadTooLarge, DocketingSettingsErrors.Invalid, "The settings document is too large.", http);
        }

        string text;
        using (var reader = new StreamReader(http.Request.Body, Encoding.UTF8))
        {
            var buffer = new char[DocketingSettingsStore.RuleBodyMaxLength + 2];
            var read = 0;
            int got;
            while (read < buffer.Length && (got = await reader.ReadAsync(buffer.AsMemory(read), ct).ConfigureAwait(false)) > 0)
            {
                read += got;
            }

            text = new string(buffer, 0, read);
        }

        return await RunSettingsAsync(http, () => settings.ProposeAsync(text, caller, ct), StatusCodes.Status201Created).ConfigureAwait(false);
    }

    internal static async Task<IResult> ApplySettings(
        Guid versionId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ApplySettingsRequest? request, HttpContext http,
        [FromServices] DocketingSettingsService settings, [FromServices] ICallerSystemUserResolver callers,
        [FromServices] ILogger<DocketingSettingsService> logger, CancellationToken ct)
    {
        if (await SettingsCallerOf(http, callers, logger, ct).ConfigureAwait(false) is not { } caller)
        {
            return Problem(StatusCodes.Status403Forbidden, DocketingSettingsErrors.CallerUnresolved, "The caller has no active Dataverse user.", http);
        }

        return await RunSettingsAsync(http, () => settings.ApplyAsync(versionId, request?.PreviewId, caller, ct), StatusCodes.Status200OK).ConfigureAwait(false);
    }

    /// <summary>The apply body: the impact preview's <c>sprk_rulesimulation</c> id, when the change needs one.</summary>
    public sealed record ApplySettingsRequest(Guid? PreviewId);

    private static async Task<SettingsCaller?> SettingsCallerOf(HttpContext http, ICallerSystemUserResolver callers, ILogger logger, CancellationToken ct)
    {
        var resolved = await callers.ResolveAsync(http.User, ct).ConfigureAwait(false);
        if (!resolved.IsResolved || !Guid.TryParse(resolved.SystemUserId, out var systemUserId) || systemUserId == Guid.Empty)
        {
            logger.LogWarning("Docketing settings change refused: the caller has no active systemuser ({Reason})", resolved.UnresolvedReason);
            return null;
        }

        return new SettingsCaller(systemUserId, CallerResolution.ResolveObjectIdGuid(http.User));
    }

    private static async Task<IResult> RunSettingsAsync<T>(HttpContext http, Func<Task<SettingsResult<T>>> operation, int successStatus)
    {
        SettingsResult<T> result;
        try
        {
            result = await operation().ConfigureAwait(false);
        }
        catch (DocketingSettingsUnavailableException unavailable)
        {
            http.RequestServices.GetService<ILogger<DocketingSettingsService>>()?.LogWarning(
                "Docketing settings unavailable ({Reason})", unavailable.Reason);
            return Problem(StatusCodes.Status503ServiceUnavailable, DocketingSettingsErrors.Unavailable, "The docketing settings cannot be read right now.", http);
        }

        if (!result.Succeeded)
        {
            var extensions = new Dictionary<string, object?> { ["errorCode"] = result.ErrorCode, ["traceId"] = http.TraceIdentifier };
            if (result.Problems is { Count: > 0 } problems)
            {
                extensions["problems"] = problems;
            }

            return Results.Problem(statusCode: result.Status, detail: result.Detail, extensions: extensions);
        }

        return successStatus == StatusCodes.Status201Created
            ? Results.Json(result.Value, statusCode: StatusCodes.Status201Created)
            : Results.Ok(result.Value);
    }
}
