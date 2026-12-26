using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Api.Rules;

// The Store area of the docketing rules engine (spaarke-rules-engine-r1 task 210, FR-13):
//   POST /api/rules/releases          import a rules release (bundle.json + manifest.json) and apply it; administrators.
//   GET  /api/rules/releases/current  the applied release's manifest row; administrators.
//   GET  /api/rules/releases/current/rules                 one page of the applied release's rules (slim items, filters, facets); administrators (task 606a, FR-39).
//   GET  /api/rules/releases/{releaseId}/rules/{ruleKey}   one rule version in controlled English with its sources; administrators (task 606a, FR-39).
// Authorization is the existing administrator policy "SystemAdmin" (Admin or SystemAdmin app role; ADR-028): a non-admin is 403 and an
// anonymous caller 401. Task 418 adds the docketing administrator marker on every route (RequireDocketingAdministrator: the caller's own
// prvReadsprk_RuleSimulation, asked of Dataverse as the caller; not held is 403, a fault is 403 system_failure). Errors are ProblemDetails with a stable errorCode (ADR-019); logs
// carry ids only (ADR-044, ADR-015).
// Task 606a placement (bff-extensions.md): in the BFF, beside the release routes, because the release content is read through the BFF's own rules store
// and compiled index (the only reader of the release files; no other host holds them), behind the same administrator gate; no new package, job or store.
// Component justification (CLAUDE.md section 11) for the two read routes: (1) Existing: GET /releases/current returns the release header only, and
// GET /api/rules/tasks/{id}/provenance explains one rule only from a Task's stamp; no route lists or reads a release's rules. (2) Extension: the
// releases/current route is extended by a sub-resource here rather than made to return 1,500 rule bodies (its contract stays the header). (3) Cost of
// doing nothing: the rules browser (task 606, FR-39) cannot list or show a rule.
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
            .WithDescription("Multipart fields: bundle (file), manifest (file), effectiveFrom (optional, uuuu-MM-dd). Verifies the bundle against its manifest (RFC 8785 content hash), validates every rule as publish does (an error refuses the whole release with 422 rules.release.content_invalid; the applied release posted again is a repair and is not refused; findings are returned with their severity), stores both files, writes the release row and marks the release applied. Idempotent: the same release again writes nothing.")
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

        group.MapGet("/releases/current/rules", ListCurrentReleaseRules)
            .RequireAuthorization("SystemAdmin")
            .RequireDocketingAdministrator()
            .WithName("ListCurrentReleaseRules")
            .WithSummary("One page of the applied rules release's rules, with the release's facets")
            .WithDescription("Query: jurisdiction (office code), ipType (PATENT, UTILITY_MODEL, DESIGN, TRADEMARK), ruleType, trigger (Action type code), stage (FILING, PROSECUTION, GRANT, "
                + "MAINTENANCE, APPEALS, FORMALITIES, or unset for the rules with no stage; any other value is 400), q (text in the "
                + "rule key or title), skip (default 0), top (default 50, at most 500; a lazy-scroll client asks page by page, ADR-051). Items are in rule key then version order; facets cover the whole release.")
            .Produces<ReleaseRulesPageResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/releases/{releaseId}/rules/{ruleKey}", GetReleaseRule)
            .RequireAuthorization("SystemAdmin")
            .RequireDocketingAdministrator()
            .WithName("GetReleaseRule")
            .WithSummary("One rule version of an applied rules release, in controlled English with its sources")
            .WithDescription("releaseId is the release id, URL-encoded (it contains '/'). Query: version (optional; default the highest version in the release).")
            .Produces<ReleaseRuleDetailResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    internal static async Task<IResult> ListCurrentReleaseRules(
        HttpContext http, ReleaseRulesReader reader, ILogger<ReleaseRulesReader> logger, CancellationToken ct,
        string? jurisdiction = null, string? ipType = null, string? ruleType = null, string? trigger = null, string? stage = null, string? q = null, string? skip = null, string? top = null)
    {
        if (!TryWhole(skip, 0, 0, int.MaxValue, out var skipValue) || !TryWhole(top, ReleaseRulesQuery.DefaultTop, 1, ReleaseRulesQuery.MaxTop, out var topValue))
        {
            return Problem(StatusCodes.Status400BadRequest, ReleaseRulesErrors.QueryInvalid,
                $"skip must be a whole number of 0 or more, and top a whole number from 1 to {ReleaseRulesQuery.MaxTop}.", http);
        }

        var stageValue = Blank(stage);
        if (stageValue is not null && !string.Equals(stageValue, ReleaseRulesQuery.UnsetStage, StringComparison.OrdinalIgnoreCase) && !RuleStageNames.TryParse(stageValue, out _))
        {
            return Problem(StatusCodes.Status400BadRequest, ReleaseRulesErrors.QueryInvalid,
                $"stage must be one of {string.Join(", ", RuleStageNames.All)}, or {ReleaseRulesQuery.UnsetStage}.", http);
        }

        ReleaseRulesResult<ReleaseRulesPageResponse> result;
        try
        {
            result = await reader.ListCurrentAsync(
                new ReleaseRulesQuery(Blank(jurisdiction), Blank(ipType), Blank(ruleType), Blank(trigger), stageValue, Blank(q), skipValue, topValue), ct);
        }
        catch (Exception ex) when (IsStoreFault(ex, ct))
        {
            logger.LogWarning(ex, "Rules browser list faulted reading the store ({ExceptionType}); answered 503", ex.GetType().Name);
            return Problem(StatusCodes.Status503ServiceUnavailable, ReleaseImportErrors.StoreUnavailable, "The rules store cannot be read now. Try again later.", http);
        }

        return result.Outcome switch
        {
            ReleaseRulesOutcome.Found => Results.Ok(result.Value),
            ReleaseRulesOutcome.NotFound => Problem(StatusCodes.Status404NotFound, result.ErrorCode!, "No rules release has been applied.", http),
            _ => Problem(StatusCodes.Status503ServiceUnavailable, result.ErrorCode!, result.Detail ?? "The applied release cannot be read as a loadable release.", http),
        };
    }

    internal static async Task<IResult> GetReleaseRule(
        HttpContext http, string releaseId, string ruleKey, ReleaseRulesReader reader, ILogger<ReleaseRulesReader> logger, CancellationToken ct, string? version = null)
    {
        int? versionValue = null;
        if (!string.IsNullOrWhiteSpace(version))
        {
            if (!TryWhole(version, 0, 1, int.MaxValue, out var parsed))
            {
                return Problem(StatusCodes.Status400BadRequest, ReleaseRulesErrors.QueryInvalid, "version must be a whole number of 1 or more.", http);
            }

            versionValue = parsed;
        }

        // A release id contains '/', so the caller URL-encodes it; the router leaves an encoded '/' (%2F) encoded in the route value.
        var id = Uri.UnescapeDataString(releaseId);
        ReleaseRulesResult<ReleaseRuleDetailResponse> result;
        try
        {
            result = await reader.ReadRuleAsync(id, ruleKey, versionValue, ct);
        }
        catch (Exception ex) when (IsStoreFault(ex, ct))
        {
            logger.LogWarning(ex, "Rules browser read faulted reading the store ({ExceptionType}); answered 503", ex.GetType().Name);
            return Problem(StatusCodes.Status503ServiceUnavailable, ReleaseImportErrors.StoreUnavailable, "The rules store cannot be read now. Try again later.", http);
        }

        return result.Outcome switch
        {
            ReleaseRulesOutcome.Found => Results.Ok(result.Value),
            ReleaseRulesOutcome.NotFound when result.ErrorCode == ReleaseRulesErrors.ReleaseNotFound =>
                Problem(StatusCodes.Status404NotFound, result.ErrorCode, "No applied rules release has that id.", http),
            ReleaseRulesOutcome.NotFound => Problem(StatusCodes.Status404NotFound, result.ErrorCode!, "The release holds no rule of that key and version.", http),
            ReleaseRulesOutcome.Faulted => Problem(StatusCodes.Status500InternalServerError, result.ErrorCode!, "The rule cannot be explained.", http),
            _ => Problem(StatusCodes.Status503ServiceUnavailable, result.ErrorCode!, result.Detail ?? "The release cannot be read now. Try again later.", http),
        };
    }

    /// <summary>
    /// A fault of what the reader reads through: Dataverse (<see cref="HttpRequestException"/>, an SDK <see cref="System.ServiceModel.FaultException"/>), the file store
    /// (<see cref="Azure.RequestFailedException"/>, <see cref="IOException"/>), or a timeout. Those answer 503 (the caller retries). Anything else is a code bug and
    /// reaches the global 500; a cancellation by the caller is not a fault.
    /// </summary>
    private static bool IsStoreFault(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException or System.ServiceModel.FaultException or Azure.RequestFailedException or IOException or TimeoutException
        || ex is OperationCanceledException && !ct.IsCancellationRequested;

    /// <summary>A whole number from <paramref name="min"/> to <paramref name="max"/>, or <paramref name="fallback"/> when absent.</summary>
    private static bool TryWhole(string? text, int fallback, int min, int max, out int value)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            value = fallback;
            return true;
        }

        return int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out value) && value >= min && value <= max;
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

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
        status, result.ReleaseId, result.VersionLabel, result.ContentHash, result.RuleSetId, result.BundleFileId, result.AppliedOn, result.HandlerFailures, result.Findings);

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
            or ReleaseImportErrors.HeldChangeUnsafe or ReleaseImportErrors.CycleRuleVersions
            => StatusCodes.Status422UnprocessableEntity, // temporary: HeldChangeUnsafe until 413c, CycleRuleVersions until 405aa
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
