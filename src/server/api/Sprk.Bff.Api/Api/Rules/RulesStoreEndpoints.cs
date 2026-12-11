using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Api.Rules;

// The Store area of the docketing rules engine (spaarke-rules-engine-r1 task 210, FR-13):
//   POST /api/rules/releases          import a rules release (bundle.json + manifest.json) and apply it; administrators.
//   GET  /api/rules/releases/current  the applied release's manifest row; administrators.
// Authorization is the existing administrator policy "SystemAdmin" (Admin or SystemAdmin app role; ADR-028): a non-admin is 403 and an
// anonymous caller 401. Task 418 adds the docketing administrator marker on both routes (RequireDocketingAdministrator: the caller's own
// prvReadsprk_RuleSimulation, asked of Dataverse as the caller; not held is 403, a fault is 403 system_failure). Errors are ProblemDetails with a stable errorCode (ADR-019); logs
// carry ids only (ADR-044, ADR-015).
public static partial class RulesEndpoints
{
    /// <summary>The envelope (form fields and part headers) allowed above the two files.</summary>
    private const long EnvelopeBytes = 1024 * 1024;

    static partial void RegisterStoreRoutes(RouteGroupBuilder group)
    {
        group.MapPost("/releases", ImportRelease)
            .RequireAuthorization("SystemAdmin")
            .RequireDocketingAdministrator()
            .DisableAntiforgery() // multipart upload; auth is the JWT and the administrator policy, not a form token
            .Accepts<IFormFile>("multipart/form-data")
            .WithMetadata(new RequestSizeLimitAttribute(ReleaseImporter.MaxBundleBytes + ReleaseImporter.MaxManifestBytes + EnvelopeBytes))
            .WithName("ImportRulesRelease")
            .WithSummary("Import a rules release (bundle.json and manifest.json) and apply it")
            .WithDescription("Multipart fields: bundle (file), manifest (file), effectiveFrom (optional, uuuu-MM-dd). Verifies the bundle against its manifest (RFC 8785 content hash), stores both files, writes the release row and marks the release applied. Idempotent: the same release again writes nothing.")
            .Produces<ReleaseImportResponse>(StatusCodes.Status200OK)
            .Produces<ReleaseImportResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/releases/current", GetCurrentRelease)
            .RequireAuthorization("SystemAdmin")
            .RequireDocketingAdministrator()
            .WithName("GetCurrentRulesRelease")
            .WithSummary("The applied rules release's manifest row")
            .Produces<AppliedReleaseResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    internal static async Task<IResult> ImportRelease(
        HttpContext http, ReleaseImporter importer, ICallerSystemUserResolver callers, ILogger<ReleaseImporter> logger, CancellationToken ct)
    {
        // The acting user: the approving administrator's systemuser. The file store refuses an app-only create, and the row records who applied.
        var caller = await callers.ResolveAsync(http.User, ct);
        if (!caller.IsResolved || !Guid.TryParse(caller.SystemUserId, out var systemUserId) || systemUserId == Guid.Empty)
        {
            logger.LogWarning("Rules release import refused: the caller has no active systemuser ({Reason})", caller.UnresolvedReason);
            return Problem(StatusCodes.Status403Forbidden, "rules.release.caller_unresolved", "The caller has no active Dataverse user.", http);
        }

        var request = http.Request;
        var cap = ReleaseImporter.MaxBundleBytes + ReleaseImporter.MaxManifestBytes + EnvelopeBytes;
        if (request.ContentLength > cap)
        {
            return Problem(StatusCodes.Status413PayloadTooLarge, ReleaseImportErrors.BundleTooLarge, "The request is larger than a release import accepts.", http);
        }

        // A chunked body has no Content-Length: the server stops reading it at the cap (the 413 below).
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = cap;
        }

        if (!request.HasFormContentType)
        {
            // No Content-Type at all: ReadFormAsync would throw. (A wrong one never gets here: the route's Accepts answers 415.)
            return Problem(StatusCodes.Status400BadRequest, "rules.release.files_missing", "The request body must be multipart/form-data.", http);
        }

        IFormCollection form;
        try
        {
            form = await request.ReadFormAsync(ct);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return Problem(StatusCodes.Status413PayloadTooLarge, ReleaseImportErrors.BundleTooLarge, "The request is larger than a release import accepts.", http);
        }
        catch (Exception ex) when (ex is InvalidDataException or BadHttpRequestException or IOException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("A rules release import body could not be read ({ExceptionType}); answered 400", ex.GetType().Name);
            return Problem(StatusCodes.Status400BadRequest, "rules.release.files_missing", "The request body is not valid multipart/form-data.", http);
        }

        var bundle = form.Files.GetFile("bundle");
        var manifest = form.Files.GetFile("manifest");
        if (bundle is null || bundle.Length == 0 || manifest is null || manifest.Length == 0)
        {
            return Problem(StatusCodes.Status400BadRequest, "rules.release.files_missing", "Both the bundle and the manifest files are required.", http);
        }

        if (bundle.Length > ReleaseImporter.MaxBundleBytes || manifest.Length > ReleaseImporter.MaxManifestBytes)
        {
            return Problem(StatusCodes.Status413PayloadTooLarge, ReleaseImportErrors.BundleTooLarge, "A release file is larger than an import accepts.", http);
        }

        var bundleBytes = await ReadAllAsync(bundle, ct);
        var manifestBytes = await ReadAllAsync(manifest, ct);
        var result = await importer.ImportAsync(
            new ReleaseImportRequest(bundleBytes, manifestBytes, form["effectiveFrom"].ToString(), systemUserId, CallerResolution.ResolveObjectIdGuid(http.User)), ct);

        switch (result.Outcome)
        {
            case ReleaseImportOutcome.Applied:
                return Results.Ok(ResponseOf("applied", result));
            case ReleaseImportOutcome.AlreadyApplied:
                return Results.Ok(ResponseOf("alreadyApplied", result));
            case ReleaseImportOutcome.PendingScan:
                return Results.Json(ResponseOf("pendingScan", result), statusCode: StatusCodes.Status202Accepted);
            default:
                logger.LogWarning("Rules release import refused ({ErrorCode})", result.ErrorCode);
                return Problem(StatusOf(result.ErrorCode), result.ErrorCode!, result.Detail ?? "The release was not imported.", http, result.OwnerRefusal?.RefusalCode);
        }
    }

    internal static async Task<IResult> GetCurrentRelease(HttpContext http, RuleStore store, CancellationToken ct)
    {
        var applied = await store.ReadAppliedReleaseAsync(ct);
        switch (applied.State)
        {
            case AppliedReleaseState.None:
                return Problem(StatusCodes.Status404NotFound, "rules.release.none_applied", "No rules release has been applied.", http);
            case AppliedReleaseState.Found:
                var row = applied.Release!;
                return Results.Ok(new AppliedReleaseResponse(
                    row.RuleSetId, row.ReleaseId!, row.VersionLabel, row.ContentHash!, row.SchemaVersion, row.AppliedOn!.Value, row.AppliedBy, row.EffectiveFrom));
            default:
                return Problem(StatusCodes.Status503ServiceUnavailable, ReleaseImportErrors.StoreUnavailable, "The applied release cannot be read as a loadable release.", http);
        }
    }

    private static ReleaseImportResponse ResponseOf(string status, ReleaseImportResult result) => new(
        status, result.ReleaseId, result.VersionLabel, result.ContentHash, result.RuleSetId, result.BundleFileId, result.AppliedOn, result.HandlerFailures);

    private static async Task<byte[]> ReadAllAsync(IFormFile file, CancellationToken ct)
    {
        await using var stream = file.OpenReadStream();
        using var buffer = new MemoryStream(checked((int)file.Length));
        await stream.CopyToAsync(buffer, ct);
        return buffer.ToArray();
    }

    /// <summary>The HTTP status of a refusal: input the administrator can fix is 400/422, a clash with what is stored is 409, a store that cannot answer is 503.</summary>
    internal static int StatusOf(string? errorCode) => errorCode switch
    {
        ReleaseImportErrors.EffectiveFromInvalid => StatusCodes.Status400BadRequest,
        ReleaseImportErrors.BundleTooLarge => StatusCodes.Status413PayloadTooLarge,
        ReleaseImportErrors.ManifestInvalid or ReleaseImportErrors.BundleUnreadable or ReleaseImportErrors.BundleMismatch
            or ReleaseImportErrors.ContentInvalid or ReleaseImportErrors.BundleQuarantined
            or ReleaseImportErrors.HeldChangeUnsafe => StatusCodes.Status422UnprocessableEntity, // HeldChangeUnsafe: temporary, until 413c
        ReleaseImportErrors.ContentConflict or ReleaseImportErrors.Retired or ReleaseImportErrors.Superseded or ReleaseImportErrors.OwnerUnresolved
            or ReleaseImportErrors.ConcurrentChange => StatusCodes.Status409Conflict,
        ReleaseImportErrors.StoreUnavailable or ReleaseImportErrors.FileStoreNotConfigured => StatusCodes.Status503ServiceUnavailable,
        _ => StatusCodes.Status500InternalServerError,
    };

    private static IResult Problem(int status, string errorCode, string detail, HttpContext http, string? reasonCode = null)
    {
        var extensions = new Dictionary<string, object?> { ["errorCode"] = errorCode, ["traceId"] = http.TraceIdentifier };
        if (reasonCode is not null)
        {
            extensions["reasonCode"] = reasonCode;
        }

        return Results.Problem(statusCode: status, detail: detail, extensions: extensions);
    }
}
