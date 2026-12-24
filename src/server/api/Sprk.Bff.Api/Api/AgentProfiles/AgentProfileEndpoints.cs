using System.Text.Json;
using Spaarke.Core.Auth;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Api.AgentProfiles;

/// <summary>
/// The agent profile page's endpoints (specialist-legal-agents-contracts-r2 task 030 · FR-15, FR-26): read the caller's compiled profile with each
/// layer's diff against the firm layer and the editable layers' versions; write the caller's person layer or a matter's layer; roll one back;
/// import a <c>legal-profile.md</c>. The firm and role layers are read-only here.
/// </summary>
/// <remarks>
/// <para><b>Closest existing group: <c>Api/Memory/PinnedMemoryEndpoints.cs</c></b> (group <c>RequireAuthorization()</c> + <c>ai-context</c> rate
/// limit, per-route record filters, <c>Results.Problem</c> with <c>errorCode</c> and <c>correlationId</c>, ids-only logs).</para>
/// <para><b>Internal users only</b> (uac-r2 F1). Every route resolves the caller through <see cref="AgentProfileResolver"/> or
/// <see cref="AgentProfileWriter"/>, which classify the caller with the one externality definition (<c>CallerExternality.ClassifyCallerAsync</c>):
/// a flagged <c>sprk_isexternal</c> caller is the 403 <see cref="AgentProfileResolutionCodes.CallerExternal"/>, a caller with no active systemuser
/// the 403 <see cref="AgentProfileResolutionCodes.CallerUnresolved"/>, and a lookup fault the 503 <see cref="AgentProfileResolutionCodes.ProfileUnavailable"/>.</para>
/// <para><b>Routes.</b> The person routes act on the TOKEN's user only; no route or body value names another user. The matter routes carry
/// <c>{matterId}</c> and are gated by <c>AddRecordRouteAccessAuthorizationFilter</c> on <c>sprk_matters</c> (Read to view, Write to change, as the
/// caller over OBO, fail closed: no Read is the uniform 404, Read without Write is a 403): the existing matter-access check, not a new one.</para>
/// <para><b>Refusals</b> are ProblemDetails with a stable <c>errorCode</c> (<see cref="AgentProfileWriteCodes"/>, <see cref="AgentProfileResolutionCodes"/>)
/// and <c>correlationId</c> (ADR-019). A ratchet refusal lists the violations by kind, topic id, side and layer (never position text; an import answer also returns its unmapped lines, to the author only).</para>
/// <para><b>ADR-015.</b> Nothing from a body is logged; ids and counts only. <b>ADR-002.</b> Every write is the BFF's, in
/// <see cref="AgentProfileWriter"/>.</para>
/// </remarks>
public static class AgentProfileEndpoints
{
    internal const string MatterEntitySet = "sprk_matters";
    internal const string MatterRouteKey = "matterId";

    /// <summary>The largest request body read: a layer body is at most 1,000,000 characters and an import 200,000, plus envelope.</summary>
    internal const int MaxBodyBytes = 2_000_000;

    /// <summary>Maps the profile page's seven endpoints.</summary>
    public static IEndpointRouteBuilder MapAgentProfileEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/agent-profile")
            .RequireAuthorization()
            .RequireRateLimiting("ai-context")
            .WithTags("Agent Profile");

        group.MapGet("", GetOwnAsync).WithName("GetAgentProfile")
            .WithSummary("The caller's compiled agent profile, its layers with diffs against the firm layer, and the editable layers' versions.");
        group.MapGet("/matter/{matterId:guid}", GetForMatterAsync).WithName("GetAgentProfileForMatter")
            .WithSummary("The same, for a matter (the caller needs Read on the matter).")
            .AddRecordRouteAccessAuthorizationFilter("read", MatterEntitySet, MatterRouteKey);

        group.MapPut("/person", PutPersonAsync).WithName("PutAgentProfilePerson")
            .WithSummary("Writes the caller's person layer as a new version (schema-validated, ratchet-checked).");
        group.MapPut("/matter/{matterId:guid}", PutMatterAsync).WithName("PutAgentProfileMatter")
            .WithSummary("Writes a matter's layer as a new version (the caller needs Write on the matter).")
            .AddRecordRouteAccessAuthorizationFilter("write", MatterEntitySet, MatterRouteKey);

        group.MapPost("/person/rollback", RollbackPersonAsync).WithName("RollbackAgentProfilePerson")
            .WithSummary("Creates a new person-layer version copying one of the caller's earlier versions.");
        group.MapPost("/matter/{matterId:guid}/rollback", RollbackMatterAsync).WithName("RollbackAgentProfileMatter")
            .WithSummary("Creates a new matter-layer version copying one of the matter's earlier versions (Write on the matter).")
            .AddRecordRouteAccessAuthorizationFilter("write", MatterEntitySet, MatterRouteKey);

        group.MapPost("/person/import", ImportPersonAsync).WithName("ImportAgentProfilePerson")
            .WithSummary("One-way import of a legal-profile.md's house positions into the caller's person layer, as a new version.");

        return app;
    }

    // ---- reads ---------------------------------------------------------------------------------------------------------

    private static Task<IResult> GetOwnAsync(
        HttpContext http, AgentProfileResolver resolver, AgentProfileWriter writer, CancellationToken ct) =>
        ViewAsync(http, resolver, writer, null, ct);

    private static Task<IResult> GetForMatterAsync(
        Guid matterId, HttpContext http, AgentProfileResolver resolver, AgentProfileWriter writer, CancellationToken ct) =>
        ViewAsync(http, resolver, writer, matterId, ct);

    private static async Task<IResult> ViewAsync(
        HttpContext http, AgentProfileResolver resolver, AgentProfileWriter writer, Guid? matterId, CancellationToken ct)
    {
        // Uncached: the page shows what is stored now, so an edit is visible at once.
        var resolved = await resolver.ResolveUncachedAsync(http.User, matterId, ct);
        if (!resolved.IsResolved || resolved.SystemUserId is not { } userId)
        {
            return Refusal(http, resolved.RefusalCode ?? AgentProfileResolutionCodes.ProfileInvalid, resolved.Detail);
        }

        var editable = await writer.ListEditableAsync(userId, matterId, ct);
        return editable.RefusalCode is not null
            ? Refusal(http, editable.RefusalCode, editable.Detail)
            : Results.Ok(AgentProfileView.Build(resolved, editable.Layers, MatterWritable(http, matterId)));
    }

    /// <summary>
    /// True only when the matter route's own access check (the credited filter) answered with Write for THIS matter. The filter publishes the
    /// caller's rights on the matter it just checked; anything else (no matter, no answer, another record) is read-only: the matter's layer is
    /// never offered for editing on a guess.
    /// </summary>
    private static bool MatterWritable(HttpContext http, Guid? matterId) =>
        matterId is { } matter
        && RecordRouteAccessAuthorizationFilter.TryGetAuthorizedRights(http, MatterEntitySet, matter, out var rights)
        && OperationAccessPolicy.HasRequiredRights(rights, "write");

    // ---- writes --------------------------------------------------------------------------------------------------------

    private static async Task<IResult> PutPersonAsync(HttpContext http, AgentProfileWriter writer, CancellationToken ct) =>
        await PutAsync(http, writer, ProfileLayerKind.Person, null, ct);

    private static async Task<IResult> PutMatterAsync(Guid matterId, HttpContext http, AgentProfileWriter writer, CancellationToken ct) =>
        await PutAsync(http, writer, ProfileLayerKind.Matter, matterId, ct);

    private static async Task<IResult> PutAsync(
        HttpContext http, AgentProfileWriter writer, ProfileLayerKind kind, Guid? matterId, CancellationToken ct)
    {
        var (body, problem) = await ReadBodyAsync(http, ct);
        if (body is null)
        {
            return problem!;
        }

        using (body)
        {
            var root = body.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("layer", out var layer))
            {
                return Refusal(http, AgentProfileWriteCodes.SchemaInvalid, "body-needs-a-layer-member");
            }

            if (!TryReadBaseVersion(root, out var baseVersion))
            {
                return Refusal(http, AgentProfileWriteCodes.SchemaInvalid, "baseVersion-must-be-an-integer");
            }

            return Written(http, await writer.PutAsync(http.User, kind, matterId, layer, baseVersion, ct));
        }
    }

    private static async Task<IResult> RollbackPersonAsync(HttpContext http, AgentProfileWriter writer, CancellationToken ct) =>
        await RollbackAsync(http, writer, ProfileLayerKind.Person, null, ct);

    private static async Task<IResult> RollbackMatterAsync(Guid matterId, HttpContext http, AgentProfileWriter writer, CancellationToken ct) =>
        await RollbackAsync(http, writer, ProfileLayerKind.Matter, matterId, ct);

    private static async Task<IResult> RollbackAsync(
        HttpContext http, AgentProfileWriter writer, ProfileLayerKind kind, Guid? matterId, CancellationToken ct)
    {
        var (body, problem) = await ReadBodyAsync(http, ct);
        if (body is null)
        {
            return problem!;
        }

        using (body)
        {
            var root = body.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("versionId", out var id)
                || id.ValueKind != JsonValueKind.String
                || !Guid.TryParse(id.GetString(), out var versionId))
            {
                return Refusal(http, AgentProfileWriteCodes.SchemaInvalid, "body-needs-a-versionId-guid");
            }

            if (!TryReadBaseVersion(root, out var baseVersion))
            {
                return Refusal(http, AgentProfileWriteCodes.SchemaInvalid, "baseVersion-must-be-an-integer");
            }

            return Written(http, await writer.RollbackAsync(http.User, kind, matterId, versionId, ct, baseVersion));
        }
    }

    private static async Task<IResult> ImportPersonAsync(HttpContext http, AgentProfileWriter writer, CancellationToken ct)
    {
        var (body, problem) = await ReadBodyAsync(http, ct);
        if (body is null)
        {
            return problem!;
        }

        using (body)
        {
            var root = body.RootElement;
            string? Text(string name) =>
                root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                    ? v.GetString()
                    : null;

            if (!TryReadBaseVersion(root, out var baseVersion))
            {
                return Refusal(http, AgentProfileWriteCodes.SchemaInvalid, "baseVersion-must-be-an-integer");
            }

            return Written(http, await writer.ImportAsync(http.User, Text("markdown"), Text("side"), ct, baseVersion));
        }
    }

    /// <summary>
    /// Reads the optional <c>baseVersion</c> (the version number the author acted on; 0 = the layer had no version). Absent or null is "not given":
    /// the write goes over whatever is in force, as before. Anything but an integer is refused.
    /// </summary>
    private static bool TryReadBaseVersion(JsonElement root, out int? baseVersion)
    {
        baseVersion = null;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("baseVersion", out var based) || based.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (based.ValueKind != JsonValueKind.Number || !based.TryGetInt32(out var number))
        {
            return false;
        }

        baseVersion = number;
        return true;
    }

    // ---- responses -----------------------------------------------------------------------------------------------------

    private static IResult Written(HttpContext http, AgentProfileWriteResult result)
    {
        if (!result.IsWritten)
        {
            return Refusal(http, result.RefusalCode ?? AgentProfileResolutionCodes.ProfileInvalid, result.Detail, result.Violations, result.Import);
        }

        return Results.Ok(new
        {
            profileId = result.Written.ProfileId,
            versionId = result.Written.VersionId,
            versionNumber = result.Written.VersionNumber,
            compiled = CompiledProfileView.From(result.Compiled),
            import = result.Import is { } import
                ? new { positionsRead = import.Positions.Count, unmappedCount = import.UnmappedCount, unmapped = import.Unmapped, duplicateTopics = import.DuplicateTopics }
                : null,
        });
    }

    private static int StatusFor(string code) => code switch
    {
        AgentProfileResolutionCodes.CallerUnresolved => StatusCodes.Status403Forbidden,
        AgentProfileResolutionCodes.CallerExternal => StatusCodes.Status403Forbidden,
        AgentProfileWriteCodes.LayerReadOnly => StatusCodes.Status403Forbidden,
        AgentProfileResolutionCodes.NoProfile => StatusCodes.Status409Conflict,
        AgentProfileResolutionCodes.ProfileInvalid => StatusCodes.Status409Conflict,
        AgentProfileWriteCodes.VersionConflict => StatusCodes.Status409Conflict,
        AgentProfileWriteCodes.ProfileChanged => StatusCodes.Status409Conflict,
        AgentProfileWriteCodes.ProfileInactive => StatusCodes.Status409Conflict,
        AgentProfileWriteCodes.VersionLimit => StatusCodes.Status409Conflict,
        AgentProfileWriteCodes.VersionNotFound => StatusCodes.Status404NotFound,
        AgentProfileWriteCodes.RatchetRefused => StatusCodes.Status422UnprocessableEntity,
        AgentProfileWriteCodes.TooManyPositions => StatusCodes.Status422UnprocessableEntity,
        AgentProfileWriteCodes.SchemaInvalid => StatusCodes.Status400BadRequest,
        AgentProfileWriteCodes.LayerMismatch => StatusCodes.Status400BadRequest,
        AgentProfileWriteCodes.ImportInvalid => StatusCodes.Status400BadRequest,
        _ => StatusCodes.Status503ServiceUnavailable, // PROFILE_UNAVAILABLE, PROFILE_WRITE_UNKNOWN and anything unknown: fail closed
    };

    private static IResult Refusal(
        HttpContext http, string code, string? detail, IReadOnlyList<RatchetViolation>? violations = null, HouseImportResult? import = null)
    {
        var extensions = new Dictionary<string, object?>
        {
            ["errorCode"] = code,
            ["correlationId"] = http.TraceIdentifier,
        };
        if (violations is { Count: > 0 })
        {
            extensions["violations"] = violations;
        }

        if (import is not null)
        {
            extensions["import"] = new
            {
                sectionFound = import.SectionFound,
                positionsRead = import.Positions.Count,
                unmappedCount = import.UnmappedCount,
                unmapped = import.Unmapped,
            };
        }

        var status = StatusFor(code);
        return Results.Problem(
            title: code,
            detail: detail,
            statusCode: status,
            type: status >= 500
                ? "https://tools.ietf.org/html/rfc7231#section-6.6.4"
                : "https://tools.ietf.org/html/rfc7231#section-6.5.1",
            extensions: extensions);
    }

    /// <summary>Reads the request body as JSON, at most <see cref="MaxBodyBytes"/>; a failure is a ProblemDetails with a stable code.</summary>
    private static async Task<(JsonDocument? Body, IResult? Problem)> ReadBodyAsync(HttpContext http, CancellationToken ct)
    {
        if (http.Request.ContentLength is > MaxBodyBytes)
        {
            return (null, Results.Problem(
                title: "BODY_TOO_LARGE", detail: "The body is too large.", statusCode: StatusCodes.Status413PayloadTooLarge,
                extensions: new Dictionary<string, object?> { ["errorCode"] = "BODY_TOO_LARGE", ["correlationId"] = http.TraceIdentifier }));
        }

        try
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = await http.Request.Body.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > MaxBodyBytes)
                {
                    return (null, Results.Problem(
                        title: "BODY_TOO_LARGE", detail: "The body is too large.", statusCode: StatusCodes.Status413PayloadTooLarge,
                        extensions: new Dictionary<string, object?> { ["errorCode"] = "BODY_TOO_LARGE", ["correlationId"] = http.TraceIdentifier }));
                }

                buffer.Write(chunk, 0, read);
            }

            return (JsonDocument.Parse(buffer.ToArray()), null);
        }
        catch (JsonException)
        {
            return (null, Refusal(http, AgentProfileWriteCodes.SchemaInvalid, "the-body-is-not-json"));
        }
    }
}
