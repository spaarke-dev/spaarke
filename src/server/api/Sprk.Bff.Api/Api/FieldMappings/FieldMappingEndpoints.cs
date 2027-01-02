using Microsoft.AspNetCore.Mvc;
using Microsoft.Xrm.Sdk;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Sprk.Bff.Api.Api.FieldMappings.Dtos;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models.FieldMapping;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.Ip;
using RecordFamilyCaller = Sprk.Bff.Api.Services.Dataverse.RecordFamilyCaller;
using RecordFamilyEdges = Sprk.Bff.Api.Services.Dataverse.RecordFamilyEdges;
using RecordFamilyMember = Sprk.Bff.Api.Services.Dataverse.RecordFamilyMember;
using RecordFamilyReader = Sprk.Bff.Api.Services.Dataverse.RecordFamilyReader;
using RecordFamilyReadOutcome = Sprk.Bff.Api.Services.Dataverse.RecordFamilyReadOutcome;

namespace Sprk.Bff.Api.Api.FieldMappings;

/// <summary>
/// API endpoints for field mapping profile operations.
/// Used by PCF controls and external integrations to query field mapping configurations.
/// </summary>
/// <remarks>
/// Follows ADR-001: Minimal API pattern (no controllers).
/// Follows ADR-008: Endpoint filters for authorization.
/// Follows ADR-019: ProblemDetails for error responses.
/// </remarks>
public static class FieldMappingEndpoints
{
    /// <summary>
    /// Registers field mapping endpoints with the application.
    /// </summary>
    public static void MapFieldMappingEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/field-mappings")
            .WithTags("Field Mappings")
            .RequireRateLimiting("dataverse-query")
            .RequireAuthorization(); // All endpoints require authentication

        // GET /api/v1/field-mappings/profiles
        group.MapGet("profiles", GetProfilesAsync)
            .WithName("GetFieldMappingProfiles")
            .WithSummary("Get all field mapping profiles")
            .WithDescription("Returns all active field mapping profiles, optionally filtered by source or target entity.")
            .Produces<FieldMappingProfileListResponse>(200)
            .Produces(401)  // Unauthorized
            .Produces(500); // Internal Server Error

        // POST /api/v1/field-mappings/validate
        group.MapPost("validate", ValidateMappingAsync)
            .WithName("ValidateFieldMapping")
            .WithSummary("Validate type compatibility for a field mapping rule")
            .WithDescription("Validates whether a source field type can be mapped to a target field type. " +
                "Uses the Strict type compatibility matrix. Returns validation result with compatible type suggestions.")
            .Produces<ValidateMappingResponse>(200)
            .ProducesValidationProblem()
            .Produces(401)  // Unauthorized
            .Produces(500); // Internal Server Error

        // GET /api/v1/field-mappings/profiles/{sourceEntity}/{targetEntity}
        group.MapGet("profiles/{sourceEntity}/{targetEntity}", GetProfileByEntityPairAsync)
            .WithName("GetFieldMappingProfileByEntityPair")
            .WithSummary("Get field mapping profile for an entity pair")
            .WithDescription("Returns the field mapping profile with all rules for a specific source/target entity pair. Returns 404 if no profile exists.")
            .Produces<FieldMappingProfileWithRulesDto>(200)
            .Produces(401)  // Unauthorized
            .Produces(404)  // Not Found
            .Produces(500); // Internal Server Error

        // POST /api/v1/field-mappings/push
        group.MapPost("push", PushFieldMappingsAsync)
            .WithName("PushFieldMappings")
            .WithSummary("Push field mappings from parent to all related child records")
            .WithDescription("Pushes field values from a parent record to all related child records based on " +
                "the active field mapping profile for the entity pair: Copy rules set to Manual Refresh, through the same engine " +
                "the create path uses. Optional: preview (writes nothing, lists what would change), includeAssignedTo (needs Write " +
                "on the source), childIds (the confirmed children; the server re-derives them as the caller). " +
                "Limit: 500 child records per operation. Continues on partial failure.")
            .Produces<PushFieldMappingsResponse>(200)
            .ProducesValidationProblem()
            .Produces(401)  // Unauthorized
            .Produces(403)  // includeAssignedTo without Write on the source (task 040)
            .Produces(404)  // Profile Not Found
            .Produces(409)  // Parent lookup missing or ambiguous in relationship metadata (task 166 r1)
            .Produces(500); // Internal Server Error
    }

    /// <summary>
    /// Validates type compatibility for a proposed field mapping rule.
    /// </summary>
    /// <param name="request">Validation request with source and target field types.</param>
    /// <param name="logger">Logger for diagnostics.</param>
    /// <returns>Validation result with compatibility status and suggestions.</returns>
    private static IResult ValidateMappingAsync(
        [FromBody] ValidateMappingRequest request,
        ILogger<Program> logger)
    {
        logger.LogInformation(
            "Validating field mapping type compatibility. SourceType={SourceType}, TargetType={TargetType}",
            request.SourceFieldType, request.TargetFieldType);

        // Validate request
        if (string.IsNullOrWhiteSpace(request.SourceFieldType))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["sourceFieldType"] = ["Source field type is required."]
            });
        }

        if (string.IsNullOrWhiteSpace(request.TargetFieldType))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["targetFieldType"] = ["Target field type is required."]
            });
        }

        try
        {
            var result = TypeCompatibilityValidator.Validate(
                request.SourceFieldType,
                request.TargetFieldType);

            logger.LogDebug(
                "Validation result: IsValid={IsValid}, Level={Level}, Errors={ErrorCount}",
                result.IsValid, result.CompatibilityLevel, result.Errors.Length);

            return TypedResults.Ok(result);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error validating field mapping type compatibility");

            return Results.Problem(
                detail: "An error occurred while validating type compatibility",
                statusCode: 500,
                title: "Internal Server Error",
                type: "https://tools.ietf.org/html/rfc7231#section-6.6.1");
        }
    }

    /// <summary>
    /// Gets all field mapping profiles with optional filtering.
    /// </summary>
    /// <param name="sourceEntity">Optional filter by source entity logical name.</param>
    /// <param name="targetEntity">Optional filter by target entity logical name.</param>
    /// <param name="isActive">Optional filter by active status. Defaults to true.</param>
    /// <param name="dataverseService">Dataverse service for querying.</param>
    /// <param name="logger">Logger for diagnostics.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>List of field mapping profiles.</returns>
    private static async Task<IResult> GetProfilesAsync(
        [FromQuery] string? sourceEntity,
        [FromQuery] string? targetEntity,
        [FromQuery] bool? isActive,
        IFieldMappingDataverseService dataverseService,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        logger.LogInformation(
            "Retrieving field mapping profiles. SourceEntity={SourceEntity}, TargetEntity={TargetEntity}, IsActive={IsActive}",
            sourceEntity, targetEntity, isActive);

        try
        {
            // Query profiles from Dataverse with optional filtering
            var profiles = await QueryFieldMappingProfilesAsync(
                dataverseService,
                sourceEntity,
                targetEntity,
                isActive ?? true,
                ct);

            var response = new FieldMappingProfileListResponse
            {
                Items = profiles,
                TotalCount = profiles.Length
            };

            logger.LogDebug("Returning {Count} field mapping profiles", profiles.Length);

            return TypedResults.Ok(response);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error retrieving field mapping profiles");

            return Results.Problem(
                detail: "An error occurred while retrieving field mapping profiles",
                statusCode: 500,
                title: "Internal Server Error",
                type: "https://tools.ietf.org/html/rfc7231#section-6.6.1");
        }
    }

    /// <summary>
    /// Queries field mapping profiles from Dataverse.
    /// </summary>
    private static async Task<FieldMappingProfileDto[]> QueryFieldMappingProfilesAsync(
        IFieldMappingDataverseService dataverseService,
        string? sourceEntity,
        string? targetEntity,
        bool isActive,
        CancellationToken ct)
    {
        var entities = await dataverseService.QueryFieldMappingProfilesAsync(ct);

        // Apply client-side filtering for optional parameters
        var filtered = entities.AsEnumerable();

        if (!string.IsNullOrWhiteSpace(sourceEntity))
        {
            filtered = filtered.Where(e => string.Equals(e.SourceEntity, sourceEntity, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(targetEntity))
        {
            filtered = filtered.Where(e => string.Equals(e.TargetEntity, targetEntity, StringComparison.OrdinalIgnoreCase));
        }

        if (isActive)
        {
            filtered = filtered.Where(e => e.IsActive);
        }

        return filtered.Select(MapProfileEntityToDto).ToArray();
    }

    /// <summary>
    /// Maps a Dataverse FieldMappingProfileEntity to a DTO.
    /// </summary>
    private static FieldMappingProfileDto MapProfileEntityToDto(FieldMappingProfileEntity entity)
    {
        return new FieldMappingProfileDto
        {
            Id = entity.Id,
            Name = entity.Name ?? string.Empty,
            SourceEntity = entity.SourceEntity ?? string.Empty,
            TargetEntity = entity.TargetEntity ?? string.Empty,
            SyncMode = MapSyncModeToString(entity.SyncMode),
            IsActive = entity.IsActive
        };
    }

    /// <summary>
    /// Maps sync mode integer to string representation.
    /// </summary>
    private static string MapSyncModeToString(int syncMode)
    {
        return syncMode switch
        {
            0 => FieldMappingSyncMode.OneTime,
            1 => FieldMappingSyncMode.ManualRefresh,
            _ => FieldMappingSyncMode.OneTime
        };
    }

    /// <summary>
    /// Gets a field mapping profile with all rules for a specific source/target entity pair.
    /// </summary>
    /// <param name="sourceEntity">Logical name of the source entity (e.g., "sprk_matter", "account").</param>
    /// <param name="targetEntity">Logical name of the target entity (e.g., "sprk_event").</param>
    /// <param name="dataverseService">Dataverse service for querying.</param>
    /// <param name="logger">Logger for diagnostics.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Profile with rules or 404 if not found.</returns>
    private static async Task<IResult> GetProfileByEntityPairAsync(
        string sourceEntity,
        string targetEntity,
        IFieldMappingDataverseService dataverseService,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        logger.LogInformation(
            "Retrieving field mapping profile for entity pair. SourceEntity={SourceEntity}, TargetEntity={TargetEntity}",
            sourceEntity, targetEntity);

        // Validate inputs
        if (string.IsNullOrWhiteSpace(sourceEntity))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["sourceEntity"] = ["Source entity is required."]
            });
        }

        if (string.IsNullOrWhiteSpace(targetEntity))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["targetEntity"] = ["Target entity is required."]
            });
        }

        try
        {
            // Query profile with rules from Dataverse
            var profile = await QueryProfileWithRulesByEntityPairAsync(
                dataverseService,
                sourceEntity,
                targetEntity,
                ct);

            if (profile is null)
            {
                logger.LogDebug(
                    "No field mapping profile found for entity pair. SourceEntity={SourceEntity}, TargetEntity={TargetEntity}",
                    sourceEntity, targetEntity);

                return Results.Problem(
                    detail: $"No field mapping profile found for source entity '{sourceEntity}' and target entity '{targetEntity}'.",
                    statusCode: 404,
                    title: "Profile Not Found",
                    type: "https://tools.ietf.org/html/rfc7231#section-6.5.4");
            }

            logger.LogDebug(
                "Returning profile {ProfileId} with {RuleCount} rules for entity pair",
                profile.Id, profile.Rules.Length);

            return TypedResults.Ok(profile);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Error retrieving field mapping profile for entity pair. SourceEntity={SourceEntity}, TargetEntity={TargetEntity}",
                sourceEntity, targetEntity);

            return Results.Problem(
                detail: "An error occurred while retrieving the field mapping profile",
                statusCode: 500,
                title: "Internal Server Error",
                type: "https://tools.ietf.org/html/rfc7231#section-6.6.1");
        }
    }

    /// <summary>
    /// Queries a field mapping profile with its rules from Dataverse by entity pair.
    /// </summary>
    private static async Task<FieldMappingProfileWithRulesDto?> QueryProfileWithRulesByEntityPairAsync(
        IFieldMappingDataverseService dataverseService,
        string sourceEntity,
        string targetEntity,
        CancellationToken ct)
    {
        // PPI-024: Use $expand to get profile + rules in a single Dataverse call (2 calls → 1).
        // Falls back to sequential calls if $expand is not supported by the implementation.
        var profile = await dataverseService.GetFieldMappingProfileWithRulesAsync(sourceEntity, targetEntity, activeRulesOnly: true, ct);
        if (profile is null)
        {
            return null;
        }

        return new FieldMappingProfileWithRulesDto
        {
            Id = profile.Id,
            Name = profile.Name ?? string.Empty,
            SourceEntity = profile.SourceEntity ?? string.Empty,
            TargetEntity = profile.TargetEntity ?? string.Empty,
            SyncMode = MapSyncModeToString(profile.SyncMode),
            IsActive = profile.IsActive,
            Rules = (profile.Rules ?? []).Select(MapRuleEntityToDto).ToArray()
        };
    }

    /// <summary>
    /// Maps a Dataverse FieldMappingRuleEntity to a DTO.
    /// </summary>
    /// <remarks>
    /// Internal (not private) so the test assembly (InternalsVisibleTo, see .csproj) can exercise
    /// the projection directly without reflection — see FieldMappingRuleProjectionTests.
    /// </remarks>
    internal static FieldMappingRuleDto MapRuleEntityToDto(FieldMappingRuleEntity entity)
    {
        return new FieldMappingRuleDto
        {
            Id = entity.Id,
            SourceField = entity.SourceField ?? string.Empty,
            SourceFieldType = MapFieldTypeToString(entity.SourceFieldType),
            TargetField = entity.TargetField ?? string.Empty,
            TargetFieldType = MapFieldTypeToString(entity.TargetFieldType),
            Priority = entity.ExecutionOrder,
            MappingType = MapMappingTypeToString(entity.MappingType),
            DefaultValue = entity.DefaultValue,
            Expression = entity.Expression,
            IsRequired = entity.IsRequired,
            CompatibilityMode = MapCompatibilityModeToString(entity.CompatibilityMode)
        };
    }

    /// <summary>
    /// Maps the sprk_mapping_type int choice to its string representation.
    /// </summary>
    private static string MapMappingTypeToString(int mappingType)
    {
        return mappingType switch
        {
            0 => "Copy",
            1 => "Default",
            2 => "Concat",
            3 => "Template",
            _ => "Copy"
        };
    }

    /// <summary>
    /// Maps the sprk_compatibilitymode int choice to its string representation.
    /// </summary>
    private static string MapCompatibilityModeToString(int compatibilityMode)
    {
        return compatibilityMode switch
        {
            0 => "Strict",
            1 => "Resolve",
            _ => "Strict"
        };
    }

    /// <summary>
    /// Maps field type integer to string representation.
    /// </summary>
    private static string MapFieldTypeToString(int fieldType)
    {
        return fieldType switch
        {
            0 => "Text",
            1 => "Lookup",
            2 => "OptionSet",
            3 => "Number",
            4 => "DateTime",
            5 => "Boolean",
            6 => "Memo",
            _ => "Text"
        };
    }

    /// <summary>
    /// Maximum number of child records allowed per push operation.
    /// </summary>
    private const int MaxChildRecordsPerPush = 500;

    /// <summary>DI-045 (#2098): the configuration key of the seconds a push may spend before it stops starting children.</summary>
    internal const string ChildWriteBudgetConfigKey = "FieldMappingPush:ChildWriteBudgetSeconds";

    /// <summary>DI-045 (#2098): the default budget. The host's request limit is 230 s; this leaves room for the child in progress
    /// (about 17 Dataverse calls) and the response.</summary>
    internal const int DefaultChildWriteBudgetSeconds = 150;

    /// <summary>DI-045 (#2098): the most the budget setting may read as; a larger value is read as this, so a mistyped setting cannot
    /// put the push back over the host's 230 s request limit.</summary>
    internal const int MaxChildWriteBudgetSeconds = 180;

    /// <summary>
    /// DI-045 (#2098): the time a push may spend before it stops starting children, from <see cref="ChildWriteBudgetConfigKey"/>.
    /// Absent, not a whole number, or not above zero: <see cref="DefaultChildWriteBudgetSeconds"/>. Above
    /// <see cref="MaxChildWriteBudgetSeconds"/>: that maximum, with one Warning naming the setting and the value.
    /// </summary>
    internal static TimeSpan ResolveChildWriteBudget(IConfiguration configuration, ILogger? logger = null)
    {
        if (!int.TryParse(configuration[ChildWriteBudgetConfigKey], System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var seconds) || seconds <= 0)
            return TimeSpan.FromSeconds(DefaultChildWriteBudgetSeconds);

        if (seconds > MaxChildWriteBudgetSeconds)
        {
            logger?.LogWarning(
                "Setting {Setting} is {Value} s, above the maximum of {Max} s; the push budget is {Max} s",
                ChildWriteBudgetConfigKey, seconds, MaxChildWriteBudgetSeconds, MaxChildWriteBudgetSeconds);
            return TimeSpan.FromSeconds(MaxChildWriteBudgetSeconds);
        }

        return TimeSpan.FromSeconds(seconds);
    }

    /// <summary>
    /// DI-045 (#2098): the request time budget of one apply, with the place it reports the children it stopped before. One
    /// object, so a caller cannot give the check without somewhere for the remainder to go (or the reverse).
    /// </summary>
    /// <param name="isSpent">Answers true once the budget is spent; asked only before a child other than the first.</param>
    internal sealed class PushChildBudget(Func<bool> isSpent)
    {
        /// <summary>True once the budget is spent.</summary>
        public bool IsSpent() => isSpent();

        /// <summary>The ids of the children the apply never started, in order; empty when every child was attempted.</summary>
        public List<Guid> NotAttempted { get; } = [];
    }

    /// <summary>
    /// Pushes field mappings from a parent record to its related child records: the Copy rules of Manual Refresh, through the
    /// canonical engine (task 040, FR-23), with an optional preview, a confirmed child list and the Assigned-To rules (FR-34).
    /// </summary>
    /// <param name="request">Push request with source entity, record ID, target entity and the optional FR-34 members.</param>
    /// <param name="dataverseService">Dataverse service for querying and updating records.</param>
    /// <param name="logger">Logger for diagnostics.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Push result with counts of updated, failed, and skipped records; for a preview, the changes it would make.</returns>
    /// <remarks>
    /// <para><b>Children.</b> An ordinary request finds them as it always has (the one lookup the target holds to the source). A
    /// request that previews, or names the children it confirmed, finds them through the family
    /// (<see cref="FieldMappingPushFamily"/>): a Filing edge, the source their primary parent.</para>
    /// <para><b>Assigned To.</b> <c>includeAssignedTo</c> adds the rules that fill the target's Assigned-To columns and needs
    /// Write on the SOURCE; without Write it is a 403 and nothing is read.</para>
    /// </remarks>
    private static async Task<IResult> PushFieldMappingsAsync(
        [FromBody] PushFieldMappingsRequest request,
        IFieldMappingDataverseService dataverseService,
        [FromServices] Sprk.Bff.Api.Services.Dataverse.CoreAncestorRestamper restamper,
        [FromServices] Sprk.Bff.Api.Services.Access.SecureRootFilingGate rootFiling,
        IServiceScopeFactory scopes,
        // Task 166 (S-67): the caller's own rights decide — source Read via the OBO probe, children read and
        // written AS the caller (MSCRMCallerID impersonation). See the gate below.
        CallerRecordAccessProbe probe,
        IImpersonatedCommunicationQuery impersonatedQuery,
        IGenericEntityService entityService,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct,
        // Task 040: the family (preview, confirmed children), the Assigned-To policy flags of a preview, and the registry the
        // Assigned-To classifier reads. Required: a host without them fails the request (500) instead of pushing without them.
        [FromServices] Sprk.Bff.Api.Services.Dataverse.RecordFamilyReader familyReader,
        [FromServices] Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalParticipationService participations,
        [FromServices] Microsoft.Extensions.Options.IOptions<Sprk.Bff.Api.Services.Ai.Membership.MembershipOptions> membership,
        // Task 022 fix round 4: the Secure Record owner team's configuration, for the mapping-source rule.
        [FromServices] IConfiguration configuration,
        // Task 067: the app-only read of the one source row a Filing-edge push copies from (the existing app-only seam).
        [FromServices] IAppOnlyCommunicationQuery appOnlyQuery,
        // DI-045 (#2098): the clock the request's child-write time budget runs on. Optional so a host that registers none (tests)
        // measures on the system clock; the BFF registers it (several modules, TryAddSingleton).
        [FromServices] TimeProvider? time = null)
    {
        // DI-045 (#2098): the budget runs from here, so the reads before the child loop count against it.
        var clock = time ?? TimeProvider.System;
        var pushStarted = clock.GetTimestamp();

        logger.LogInformation(
            "Pushing field mappings. SourceEntity={SourceEntity}, SourceRecordId={SourceRecordId}, TargetEntity={TargetEntity}, "
            + "Preview={Preview}, IncludeAssignedTo={IncludeAssignedTo}",
            request.SourceEntity, request.SourceRecordId, request.TargetEntity, request.Preview, request.IncludeAssignedTo);

        // Validate request
        var validationErrors = ValidatePushRequest(request);
        if (validationErrors.Count > 0)
        {
            return Results.ValidationProblem(validationErrors);
        }

        // ── Task 166 (S-67): authorize the SOURCE as the caller, and establish who the caller IS, BEFORE anything ──
        //
        // This route read the source's mapped fields app-only, queried up to 500 children app-only, and PATCHed each
        // one app-only — for any source id any signed-in caller named. It was latent only because a doubled
        // `_…_value` wrap made the child query 400; fixing that bug without this gate would have made it a mass
        // write over children of records the caller cannot see. So the gate and the fix land together, gate first:
        //   (1) the caller must hold Read on the SOURCE record (CallerRecordAccessProbe, as the caller);
        //   (2) the caller's systemuserid must resolve (WhoAmI on their own token), because every child read and
        //       write below runs IMPERSONATED as that user — Dataverse then shows and writes only children THEY may.
        // An unmapped source type, an unreadable or non-existent source, a missing token, an unresolvable caller and
        // a probe fault are ONE 404, and no profile query, source read, child query or write has happened.
        var callerSystemUserId = await AuthorizePushSourceAsync(request, probe, httpContext, logger, ct);
        if (callerSystemUserId is null)
        {
            return SourceRecordNotFound();
        }

        // Task 040 (FR-34): the Assigned-To rules write access-conferring columns, so they need Write on the SOURCE. Asked on the
        // same equalised gate as the Read above; it can only be reached by a caller who already read the source, so the 403
        // reveals nothing. Before the profile, the source or any child is read.
        if (request.IncludeAssignedTo
            && !await CallerMayWriteSourceAsync(request, probe, TokenHelper.ExtractBearerTokenOrNull(httpContext), logger, ct))
        {
            return AssignedToNeedsSourceWrite();
        }

        try
        {
            // Step 1: Find mapping profile for entity pair (rules as entities: the sync mode decides which a push applies).
            var profile = await dataverseService.GetFieldMappingProfileWithRulesAsync(
                request.SourceEntity, request.TargetEntity, activeRulesOnly: true, ct);

            if (profile is null)
            {
                logger.LogWarning(
                    "No field mapping profile found for push. SourceEntity={SourceEntity}, TargetEntity={TargetEntity}",
                    request.SourceEntity, request.TargetEntity);

                return Results.Problem(
                    detail: $"No field mapping profile found for source entity '{request.SourceEntity}' and target entity '{request.TargetEntity}'.",
                    statusCode: 404,
                    title: "Profile Not Found",
                    type: "https://tools.ietf.org/html/rfc7231#section-6.5.4",
                    // Task 076c: a stable code so a client can tell "no profile for this pair" (per-table, the caller already
                    // read the source) from the source-not-found 404 above (uniform, no code, a whole failure).
                    extensions: new Dictionary<string, object?>
                    {
                        ["reasonCode"] = ProfileMissingReasonCode,
                    });
            }

            var profileRules = profile.Rules ?? [];
            if (profileRules.Count == 0)
            {
                logger.LogWarning(
                    "Profile has no mapping rules. ProfileId={ProfileId}",
                    profile.Id);

                return TypedResults.Ok(new PushFieldMappingsResponse
                {
                    Success = true,
                    TargetEntity = request.TargetEntity,
                    TotalRecords = 0,
                    UpdatedCount = 0,
                    FailedCount = 0,
                    SkippedCount = 0,
                    Warnings = ["Profile has no mapping rules configured."],
                    // Task 076c: a preview is answered AS a preview (the Family page rejects a 200 that is not one).
                    Preview = request.Preview ? true : null,
                    Changes = request.Preview ? [] : null,
                    SkippedNoWriteCount = request.Preview ? 0 : null,
                    Truncated = request.Preview ? false : null,
                });
            }

            // Task 040 (FR-23): a push applies Copy rules set to Manual Refresh, through the canonical engine; the rest are
            // counted and skipped. The Assigned-To columns are the bound registry's, for any table (the one classifier).
            // DI-053: a rule whose target is a typed-writer column is refused here, before anything is read or written, in
            // every mode (ordinary and family, preview and apply), and named in a warning (selection.Warnings).
            var isAssignedToColumn = PushRuleSelection.AssignedToColumnsOf(membership.Value.AccessConferringRoles);
            var selection = PushRuleSelection.Select(
                profileRules, request.SourceEntity, request.TargetEntity, request.IncludeAssignedTo, isAssignedToColumn);
            if (selection.Warnings.Count > 0)
            {
                logger.LogInformation(
                    "Push named {Count} skipped rule(s) in its warnings. ProfileId={ProfileId}",
                    selection.Warnings.Count, profile.Id);
            }

            var rules = selection.Rules.Select(MapRuleEntityToDto).ToArray();
            if (rules.Length == 0)
            {
                logger.LogInformation(
                    "No rule of the profile is applied by a push. ProfileId={ProfileId}, Skipped={Skipped}", profile.Id, selection.SkippedCount);

                return TypedResults.Ok(new PushFieldMappingsResponse
                {
                    Success = true,
                    TargetEntity = request.TargetEntity,
                    TotalRecords = 0,
                    UpdatedCount = 0,
                    FailedCount = 0,
                    SkippedCount = 0,
                    // DI-053: when rules were refused, their warnings say why; the generic sentence is only for a profile with nothing set to push.
                    Warnings = selection.Warnings.Count == 0 ? ["None of this profile's rules is set to be pushed."] : [.. selection.Warnings],
                    SkippedRuleCount = selection.SkippedCount,
                    OneTimeRuleColumns = [.. selection.OneTimeRuleColumns],
                    Preview = request.Preview ? true : null,
                    Changes = request.Preview ? [] : null,
                    SkippedNoWriteCount = request.Preview ? 0 : null,
                    Truncated = request.Preview ? false : null,
                });
            }

            // The message columns of a communication are written only by the services that own message rows: a push with a rule to
            // apply that targets one is refused whole, a preview too, before the source or a child is read. The rule stays valid:
            // a send applies a rule from an analysis to an empty subject or body (SendTimeFieldMapping).
            if (Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.RefuseMessageColumns(
                    request.TargetEntity, rules.Select(r => r.TargetField)) is { } messageColumn)
            {
                logger.LogInformation(
                    "Push refused: {Code}. ProfileId={ProfileId}. Nothing was read or updated.", messageColumn.RefusalCode, profile.Id);
                return MessageColumnPushRefused(messageColumn);
            }

            // Which children a push reaches decides whether the field-secured-source rule applies, so it is settled before the
            // source is read. Family mode finds the children through a Filing edge (step 3). An ordinary request finds them
            // through the target's ONE lookup to the source (step 3a), resolved here from the target's many-to-one
            // relationships, read once as the caller: they also tell the lookup writes which navigation property binds each
            // target lookup.
            var familyMode = request.Preview || request.ChildIds is not null;
            IReadOnlyList<Dictionary<string, System.Text.Json.JsonElement>>? targetRelationships = null;
            string? parentLookup = null;
            if (!familyMode)
            {
                // Step 3a (task 166 r1, owner round 21 item 3): WHICH lookup on the target names the source is read from
                // relationship metadata — the target's many-to-one relationships whose referenced entity is the source —
                // instead of the `sprk_regarding{base}` naming convention, which sprk_invoice (it carries sprk_matter) does
                // not follow. Exactly one lookup is required; none or several fail closed before any child is read.
                targetRelationships = await ReadManyToOneRelationshipsAsync(
                    impersonatedQuery, request.TargetEntity, callerSystemUserId.Value, ct);
                (parentLookup, var parentLookupCount) = ResolveParentLookup(targetRelationships, request.SourceEntity, request.TargetEntity);
                if (parentLookup is null)
                {
                    logger.LogWarning(
                        "Push refused: {TargetEntity} has {Count} lookup(s) to {SourceEntity} in relationship metadata; exactly "
                        + "one is required to find the children. Nothing was read or updated.",
                        request.TargetEntity, parentLookupCount, request.SourceEntity);
                    return ParentLookupNotResolvable(request.SourceEntity, request.TargetEntity, parentLookupCount);
                }
            }
            else if (!RecordFamilyReader.HasListedEdge(RecordFamilyEdges.FamilyKind.Filing, request.SourceEntity, request.TargetEntity))
            {
                // Task 040 (FR-34): family mode finds the children through a listed Filing edge from the source to the target (a
                // typed lookup, or the regarding pair). Task 067: decided here, before the source is read in any way, so a pair
                // with no such edge reads nothing of the source, as the caller or app-only.
                logger.LogWarning(
                    "Push refused: no Filing edge joins {SourceEntity} to {TargetEntity}, so the children cannot be found. "
                    + "Nothing was read or updated.", request.SourceEntity, request.TargetEntity);
                return ParentLookupNotResolvable(request.SourceEntity, request.TargetEntity, 0);
            }

            // Task 065 (owner 2026-11-26): the field-secured-source rule is lifted only for rows filed under the source by a
            // listed Filing edge: family mode (its children are found through one), or an ordinary request whose parent lookup
            // IS the column of such an edge from the source table to the target table. Every other related row keeps the rule
            // (step 2a). A lifted value still copies only when the caller can read it (step 2 reads as the caller), and a copied
            // value is readable by whoever can read the child column.
            var filedUnderTheSource = familyMode || IsListedFilingEdgeColumn(request.SourceEntity, request.TargetEntity, parentLookup);

            var skippedRuleCount = selection.SkippedCount;
            string[] sourceRuleWarnings = [.. selection.Warnings];
            IReadOnlyList<Dictionary<string, System.Text.Json.JsonElement>>? sourceAttributeRows = null;
            if (!filedUnderTheSource)
            {
                // Step 2a (DI-051, #3258): the source's attribute catalog, read AS THE CALLER with each column's IsSecured. A rule
                // that reads a field-secured source column is not pushed, whatever the caller may read: a secured value written
                // into an unsecured child column would be readable by everyone who can read the child. Anything but an explicit
                // IsSecured == false counts as secured (fail closed). The rule is create's (FieldSecuredSourceRule, the one
                // predicate); each skipped rule's target column is named in a warning and the rule is counted with the skipped
                // rules.
                sourceAttributeRows = await impersonatedQuery.QueryAsync(
                    FieldMappingPushLookups.AttributeMetadataPath(request.SourceEntity),
                    FieldMappingPushLookups.SourceAttributeMetadataQuery,
                    callerSystemUserId.Value,
                    ct);
                var (pushable, securedSourced) = FieldSecuredSourceRule.Split(
                    selection.Rules, FieldMappingPushLookups.SecuredColumns(sourceAttributeRows));
                skippedRuleCount += securedSourced.Count;
                sourceRuleWarnings = [.. sourceRuleWarnings, .. SecuredSourceWarnings(securedSourced)];
                if (securedSourced.Count > 0)
                {
                    logger.LogInformation(
                        "Push skipped {Count} rule(s) whose source column is field-secured. ProfileId={ProfileId}",
                        securedSourced.Count, profile.Id);
                    rules = pushable.Select(MapRuleEntityToDto).ToArray();
                }

                if (rules.Length == 0)
                {
                    return TypedResults.Ok(new PushFieldMappingsResponse
                    {
                        Success = true,
                        TargetEntity = request.TargetEntity,
                        TotalRecords = 0,
                        UpdatedCount = 0,
                        FailedCount = 0,
                        SkippedCount = 0,
                        Warnings = sourceRuleWarnings,
                        SkippedRuleCount = skippedRuleCount,
                        OneTimeRuleColumns = [.. selection.OneTimeRuleColumns],
                        Preview = request.Preview ? true : null,
                        Changes = request.Preview ? [] : null,
                        SkippedNoWriteCount = request.Preview ? 0 : null,
                        Truncated = request.Preview ? false : null,
                    });
                }
            }

            // Step 2: Get source record field values — AS THE CALLER (task 166 r2). The row-level Read gate above
            // does not cover field-level security: an app-only read would return a secured source column the caller
            // cannot read and copy it into children they CAN read. Impersonated, Dataverse returns such a column as
            // null (the rule is then skipped), and a source the caller cannot read at all returns no row (404).
            // Lookup-aware (2026-10-06): which rule fields are lookups — and which exist at all — is read from the
            // source's metadata, so a lookup is selected as `_x_value` and an unknown field never poisons the read.
            var sourceFields = rules.Select(r => r.SourceField).Distinct().ToArray();
            // #4671: a preview on a Filing edge also needs each source column's IsSecured (step 2a, which reads it, is not run there).
            if (request.Preview && sourceAttributeRows is null)
            {
                sourceAttributeRows = await impersonatedQuery.QueryAsync(
                    FieldMappingPushLookups.AttributeMetadataPath(request.SourceEntity),
                    FieldMappingPushLookups.SourceAttributeMetadataQuery,
                    callerSystemUserId.Value,
                    ct);
            }

            var callerRead = await RetrieveSourceRecordValuesAsCallerAsync(
                impersonatedQuery,
                entityService,
                request.SourceEntity,
                request.SourceRecordId,
                sourceFields,
                sourceAttributeRows,
                callerSystemUserId.Value,
                ct,
                withFieldSecurity: IpFamilyValues.Tracks(request.TargetEntity));
            var sourceValues = callerRead.Values;

            if (sourceValues is null)
            {
                logger.LogWarning(
                    "Source record not found. SourceEntity={SourceEntity}, SourceRecordId={SourceRecordId}",
                    request.SourceEntity, request.SourceRecordId);

                return SourceRecordNotFound();
            }

            // Task 067 (owner 2026-11-27; UAC-r2 C1–C4): for rows filed under the source by a listed Filing edge, the mapped
            // columns are copied whatever the caller can read on them. Only after the caller's Read on the source (the probe
            // above) and the caller's own read of it (a row came back): the same one row is read again app-only, $select of
            // exactly its mapped columns except the access-model columns, which keep the caller's value. Every other push reads
            // only as the caller.
            // A preview returns only what the caller's own read returned (callerValues): a lifted value is written to the
            // children by the apply, never shown in any response. liftedFields are the source fields whose value the caller's
            // read did not return and the app-only read did (C7 logs them, after the write).
            var callerValues = new Dictionary<string, object?>(sourceValues, sourceValues.Comparer);
            var liftedFields = new HashSet<string>(StringComparer.Ordinal);

            // DEF-31: into an IP right, the source fields whose rules are always asked about: the caller's own read returned nothing for them and the
            // column is field-secured, or its metadata does not say that it is not. Decided on the caller's read alone, before the one below.
            var hiddenFields = IpFamilyValues.Tracks(request.TargetEntity)
                ? callerValues
                    .Where(v => v.Value is null && !callerRead.NotSecured.Contains(v.Key) && !AccessModelSourceColumns.Contains(v.Key))
                    .Select(v => v.Key)
                    .ToHashSet(StringComparer.Ordinal)
                : null;
            // #4671: on a preview into every other table, the fields the person may not be able to see. A right has the rule above.
            var unseenFields = request.Preview && filedUnderTheSource && !IpFamilyValues.Tracks(request.TargetEntity)
                ? FieldMappingPushFamily.UnseenSourceFields(callerValues, FieldMappingPushLookups.SecuredColumns(sourceAttributeRows!))
                : null;
            if (filedUnderTheSource)
            {
                var accessModelTargets = AccessModelSourceColumns.TargetsOfRulesReadingOne(selection.Rules);
                if (accessModelTargets.Count > 0)
                    sourceRuleWarnings = [.. sourceRuleWarnings, .. accessModelTargets.Select(AccessModelSourceColumns.ReadAsTheCallerWarning)];

                var lifted = await RetrieveFilingParentValuesAppOnlyAsync(
                    appOnlyQuery, callerRead, request.SourceEntity, request.SourceRecordId, sourceFields, ct);
                if (lifted is null)
                {
                    logger.LogWarning(
                        "Source record not found app-only after the caller read it. SourceEntity={SourceEntity}, SourceRecordId={SourceRecordId}",
                        request.SourceEntity, request.SourceRecordId);
                    return SourceRecordNotFound();
                }

                foreach (var (field, value) in lifted)
                {
                    if (value is not null && sourceValues.GetValueOrDefault(field) is null)
                    {
                        // A column that is not secured was empty when the caller read it: a value since then waits for the next push.
                        if (hiddenFields?.Contains(field) == false)
                            continue;
                        liftedFields.Add(field);
                    }

                    sourceValues[field] = value;
                }
            }

            // Family mode reads the target's many-to-one relationships here, once, for the lookup writes.
            targetRelationships ??= await ReadManyToOneRelationshipsAsync(
                impersonatedQuery, request.TargetEntity, callerSystemUserId.Value, ct);

            // Step 3: the children — AS THE CALLER (task 166), so a child they cannot read never enters the set, the counts, the
            // errors or the field results.
            Guid[] childIds;
            IReadOnlyList<RecordFamilyMember> familyChildren = [];
            var familyTruncated = false;
            var refusedChildIds = new List<Guid>();
            if (!familyMode)
            {
                // The parent lookup was resolved (step 3a) before the source was read.
                var childRecords = await QueryChildRecordsAsync(
                    impersonatedQuery,
                    entityService,
                    parentLookup!,
                    request.SourceRecordId,
                    request.TargetEntity,
                    callerSystemUserId.Value,
                    MaxChildRecordsPerPush,
                    ct);

                if (childRecords.TotalCount > MaxChildRecordsPerPush)
                {
                    return TooManyChildren(childRecords.TotalCount);
                }

                childIds = childRecords.RecordIds;
            }
            else
            {
                // Task 040 (FR-34): through the family — a Filing edge (a typed lookup, or the regarding pair), the source the
                // child's primary parent. The server derives the children itself, as the caller; confirmed ids are intersected.
                // The listed Filing edge was required before the source was read (above).
                if (Sprk.Bff.Api.Infrastructure.Authentication.CallerResolution.ResolveObjectIdGuid(httpContext.User) is not { } objectId
                    || objectId == Guid.Empty)
                {
                    return Results.Problem(
                        statusCode: StatusCodes.Status401Unauthorized,
                        title: "Unauthorized",
                        detail: "User identity not found.",
                        type: "https://tools.ietf.org/html/rfc7235#section-3.1");
                }

                var family = await familyReader.ReadChildrenAsync(
                    new RecordFamilyCaller(objectId, callerSystemUserId.Value),
                    RecordFamilyEdges.FamilyKind.Filing,
                    request.SourceEntity,
                    request.SourceRecordId,
                    request.TargetEntity,
                    MaxChildRecordsPerPush,
                    ct);
                if (family.Outcome != RecordFamilyReadOutcome.Read)
                {
                    return SourceRecordNotFound();
                }

                var (confirmed, refused) = FieldMappingPushFamily.Confirm(family.Children, request.ChildIds);
                familyChildren = confirmed;
                familyTruncated = family.Truncated;
                refusedChildIds.AddRange(refused);
                childIds = confirmed.Select(c => c.Id).ToArray();
            }

            // Step 3b (2026-10-06): a rule whose TARGET is a lookup is written as `{nav}@odata.bind` — decided once here,
            // since the source value is the same for every child. A rule whose referent cannot be resolved is refused
            // on its own (an Error field result); it never fails the push or the other rules.
            // A preview plans only from the caller's own read; a field they may not see is planned with a stand-in (#4671), so a rule
            // that could never be bound is known from the metadata, whatever the field holds. Into an IP right (DEF-31) the preview plans
            // from the values the apply plans from: what the person can't see is a Confirm item with a fixed text there.
            var lookupBinds = await FieldMappingPushLookups.PlanLookupWritesAsync(
                rules,
                !request.Preview || IpFamilyValues.Tracks(request.TargetEntity)
                    ? sourceValues
                    : unseenFields is null
                        ? callerValues
                        : FieldMappingPushFamily.WithStandIns(callerValues, unseenFields, callerRead.Attributes, callerRead.Referents),
                FieldMappingPushLookups.TargetLookups(targetRelationships),
                request.TargetEntity,
                entityService,
                ct);

            // Task 022 fix round 4 (the mapping-source rule): every value a push writes is copied from the source, so each child
            // is asked, on the preview and on the apply, whether the source may be copied into it.
            var sourceGate = FieldMappingPushSourceGate.For(
                entityService, configuration, request.SourceEntity, request.SourceRecordId, logger);

            if (request.Preview)
            {
                var preview = await FieldMappingPushFamily.PreviewAsync(
                    new FieldMappingPushFamily.PreviewInput(
                        request.TargetEntity, familyChildren, familyTruncated, rules,
                        // DEF-31: into an IP right what the caller can't see is a Confirm item with a fixed text, as in the apply.
                        IpFamilyValues.Tracks(request.TargetEntity) ? sourceValues : callerValues, lookupBinds,
                        skippedRuleCount, isAssignedToColumn, sourceGate, refusedChildIds,
                        HiddenSourceFields: hiddenFields, UnseenSourceFields: unseenFields),
                    TokenHelper.ExtractBearerTokenOrNull(httpContext),
                    callerSystemUserId.Value,
                    probe,
                    impersonatedQuery,
                    entityService,
                    participations.GetEffectiveRootRecordFlagsAsync,
                    ct,
                    logger);
                return TypedResults.Ok(preview with
                {
                    Warnings = [.. preview.Warnings, .. sourceRuleWarnings],
                    OneTimeRuleColumns = [.. selection.OneTimeRuleColumns],
                });
            }

            var refusals = refusedChildIds
                .Select(id => new PushFieldMappingsError { RecordId = id, Error = FieldMappingPushFamily.ChildNotInPushMessage })
                .ToArray();

            if (childIds.Length == 0)
            {
                logger.LogInformation("No child records found to update");

                return TypedResults.Ok(new PushFieldMappingsResponse
                {
                    Success = refusals.Length == 0,
                    TargetEntity = request.TargetEntity,
                    TotalRecords = refusals.Length,
                    UpdatedCount = 0,
                    FailedCount = refusals.Length,
                    SkippedCount = 0,
                    Errors = refusals,
                    Warnings = sourceRuleWarnings,
                    SkippedRuleCount = skippedRuleCount,
                    OneTimeRuleColumns = [.. selection.OneTimeRuleColumns],
                });
            }

            // Step 4: For each child, apply mapping rules and update
            var writtenRules = new HashSet<Guid>();
            var emailDocumentSkips = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var confirmList = new List<PushConfirmItem>();
            var confirmedUnseen = new HashSet<Guid>();
            // DI-045 (#2098): a push writes one child at a time and must answer before the host's request limit, so it stops
            // starting children once the budget is spent and returns the ones it never started (the client sends them again).
            var childWriteBudget = ResolveChildWriteBudget(configuration, logger);
            var budget = new PushChildBudget(() => clock.GetElapsedTime(pushStarted) >= childWriteBudget);
            var notAttemptedChildIds = budget.NotAttempted;
            var (updatedCount, failedCount, skippedCount, errors, fieldResults) = await ApplyMappingsToChildRecordsAsync(
                sourceGate,
                dataverseService,
                restamper,
                rules,
                sourceValues,
                request.TargetEntity,
                childIds,
                callerSystemUserId.Value,
                logger,
                ct,
                scopes,
                rootFiling,
                lookupBinds,
                entityService,
                impersonatedQuery,
                // #2799: a locked invoice-family column is checked as the caller (this probe, naming them) and written as the app.
                lockedWriteProbe: probe,
                writtenRules: writtenRules,
                emailDocumentSkippedColumns: emailDocumentSkips,
                confirmedUnseen: confirmedUnseen,
                // Task 080 (UAC-r2 condition 1): the email-document markers are read only for children the caller may write.
                writableAmong: (ids, token) => CallerWritableAmongAsync(
                    probe, TokenHelper.ExtractBearerTokenOrNull(httpContext), entityService, request.TargetEntity, ids, token),
                // Task 035: the overwrites the person confirmed, and where the fields kept are reported.
                confirmedOverwrites: request.ConfirmedOverwrites,
                confirmItems: confirmList,
                hiddenSourceFields: hiddenFields,
                budget: budget,
                renewals: httpContext.RequestServices?.GetService<Microsoft.Extensions.Options.IOptions<Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.IpRenewalsOptions>>(),
                releases: httpContext.RequestServices?.GetService<Sprk.Bff.Api.Services.Rules.Closures.ClosureReleaseInForce>());

            if (notAttemptedChildIds.Count > 0)
            {
                logger.LogInformation(
                    "Push stopped at its time budget. BudgetSeconds={BudgetSeconds}, Attempted={Attempted}, NotAttempted={NotAttempted}",
                    (int)childWriteBudget.TotalSeconds, childIds.Length - notAttemptedChildIds.Count, notAttemptedChildIds.Count);
            }

            // Task 080: each column a rule did not write on at least one email-document child is named once (the column only).
            sourceRuleWarnings = [.. sourceRuleWarnings, .. emailDocumentSkips.Select(EmailDocumentMappingTargets.SkipWarning)];

            // DEF-31: said once whenever a field was confirmed whose new value the person can't see, whatever became of it.
            if (confirmedUnseen.Count > 0)
                sourceRuleWarnings = [.. sourceRuleWarnings, FieldMappingPushFamilyValues.UnseenWarning];

            // Task 067 (C7): one Information line per rule that wrote, into at least one child, a value of the filing parent the
            // caller's own read did not return: the rule id and the source and target column names, never the value. Only after
            // the writes, so a refused, previewed or unwritten push logs nothing.
            foreach (var rule in rules.Where(r => liftedFields.Contains(r.SourceField) && writtenRules.Contains(r.Id)))
            {
                logger.LogInformation(
                    "[FIELD-MAPPING-SOURCE] push: rule {RuleId} copied {SourceTable}.{SourceColumn} into {TargetColumn} from " +
                    "the filing parent without the caller's column read",
                    rule.Id, request.SourceEntity, rule.SourceField, rule.TargetField);
            }

            failedCount += refusals.Length;
            var success = updatedCount > 0 || (failedCount == 0 && childIds.Length > 0);

            // DI-045 (#2098): the counts are over the children the push attempted; the ones it never started are listed apart.
            var attemptedTotal = childIds.Length - notAttemptedChildIds.Count + refusals.Length;
            logger.LogInformation(
                "Push completed. Total={Total}, Updated={Updated}, Failed={Failed}, Skipped={Skipped}, SkippedRules={SkippedRules}",
                attemptedTotal, updatedCount, failedCount, skippedCount, skippedRuleCount);

            return TypedResults.Ok(new PushFieldMappingsResponse
            {
                Success = success,
                TargetEntity = request.TargetEntity,
                TotalRecords = attemptedTotal,
                UpdatedCount = updatedCount,
                FailedCount = failedCount,
                SkippedCount = skippedCount,
                Errors = [.. errors, .. refusals],
                FieldResults = fieldResults,
                Warnings = sourceRuleWarnings,
                SkippedRuleCount = skippedRuleCount,
                OneTimeRuleColumns = [.. selection.OneTimeRuleColumns],
                ConfirmItems = IpFamilyValues.Tracks(request.TargetEntity) ? [.. confirmList] : null,
                NotAttemptedChildIds = notAttemptedChildIds.Count > 0 ? [.. notAttemptedChildIds] : null,
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Error pushing field mappings. SourceEntity={SourceEntity}, SourceRecordId={SourceRecordId}, TargetEntity={TargetEntity}",
                request.SourceEntity, request.SourceRecordId, request.TargetEntity);

            return Results.Problem(
                detail: "An error occurred while pushing field mappings",
                statusCode: 500,
                title: "Internal Server Error",
                type: "https://tools.ietf.org/html/rfc7231#section-6.6.1");
        }
    }

    /// <summary>
    /// Task 065: true when <paramref name="parentLookup"/> (an ordinary push's resolved parent lookup) is the column of a
    /// listed Filing edge from <paramref name="sourceEntity"/> down to <paramref name="targetEntity"/>, so the pushed rows are
    /// filed under the source and the field-secured-source rule is lifted for them. Any other lookup to the source, a table pair
    /// with no listed Filing edge, or no lookup at all keeps the rule. Answered from the edge catalogue alone (no read).
    /// </summary>
    internal static bool IsListedFilingEdgeColumn(string sourceEntity, string targetEntity, string? parentLookup)
    {
        if (string.IsNullOrWhiteSpace(parentLookup)
            || !RecordFamilyReader.HasListedEdge(RecordFamilyEdges.FamilyKind.Filing, sourceEntity, targetEntity))
        {
            return false;
        }

        var source = sourceEntity.Trim();
        var target = targetEntity.Trim();
        var column = parentLookup.Trim();
        return RecordFamilyEdges.Of(RecordFamilyEdges.FamilyKind.Filing).Any(e =>
            string.Equals(e.ParentTable, source, StringComparison.OrdinalIgnoreCase)
            && string.Equals(e.ChildTable, target, StringComparison.OrdinalIgnoreCase)
            && string.Equals(e.LookupColumn, column, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// DI-051 (#3258): one warning per target column a rule skipped under <see cref="FieldSecuredSourceRule"/> would have filled,
    /// in column order. It names the column and the reason, never a value.
    /// </summary>
    internal static string[] SecuredSourceWarnings(IEnumerable<FieldMappingRuleEntity> securedSourced) =>
        securedSourced
            .Select(r => r.TargetField?.Trim())
            .Where(c => !string.IsNullOrEmpty(c))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.Ordinal)
            .Select(c => $"'{c}' was not updated: {FieldSecuredSourceRule.NotCopiedReason}.")
            .ToArray();

    /// <summary>The 400 for more children than one push handles.</summary>
    private static IResult TooManyChildren(int found) =>
        Results.Problem(
            detail: $"Too many child records ({found}). Maximum allowed per push operation is {MaxChildRecordsPerPush}. " +
                "Consider filtering to a subset or using pagination.",
            statusCode: 400,
            title: "Limit Exceeded",
            type: "https://tools.ietf.org/html/rfc7231#section-6.5.1");

    /// <summary>Stable reason code of the Assigned-To refusal (task 040).</summary>
    internal const string AssignedToNeedsSourceWriteReasonCode = "field_mapping_assigned_to_requires_source_write";

    /// <summary>
    /// 403: <c>includeAssignedTo</c> was asked by a caller who can read the source but not write it. Fixed text; names no record.
    /// </summary>
    private static IResult AssignedToNeedsSourceWrite() =>
        Results.Problem(
            statusCode: StatusCodes.Status403Forbidden,
            title: "Forbidden",
            detail: "You need permission to edit this record to update Assigned To on its related records. Nothing was updated.",
            type: "https://tools.ietf.org/html/rfc7231#section-6.5.3",
            extensions: new Dictionary<string, object?> { ["reasonCode"] = AssignedToNeedsSourceWriteReasonCode });

    /// <summary>400: a rule the push would apply targets a message column of a communication
    /// (<see cref="Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.RefuseMessageColumns"/>).</summary>
    private static IResult MessageColumnPushRefused(Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution refused) =>
        Results.Problem(
            statusCode: StatusCodes.Status400BadRequest,
            title: "Bad Request",
            detail: $"Nothing was updated: {refused.Reason}.",
            type: "https://tools.ietf.org/html/rfc7231#section-6.5.1",
            extensions: new Dictionary<string, object?> { ["reasonCode"] = refused.RefusalCode });

    /// <summary>
    /// Whether the caller holds Write on the push SOURCE (task 040, FR-34), asked of the equalised gate probe under the "write"
    /// key. A probe fault, an unmapped source type and an unanswered question are all "no" — fail closed.
    /// </summary>
    private static async Task<bool> CallerMayWriteSourceAsync(
        PushFieldMappingsRequest request, CallerRecordAccessProbe probe, string? token, ILogger logger, CancellationToken ct)
    {
        if (!MappingSourceReadProbe.TryResolveSourceEntitySet(request.SourceEntity, out var entitySet))
            return false;

        try
        {
            var rights = await probe.GetCallerRightsForAuthorizationGateAsync(token, entitySet, request.SourceRecordId, ct);
            return OperationAccessPolicy.HasRequiredRights(rights, WriteOperation);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "[FIELD-MAPPING-PUSH] The source Write check faulted for {EntitySet}({SourceRecordId}); denying (403).",
                entitySet, request.SourceRecordId);
            return false;
        }
    }

    /// <summary>The existing <see cref="OperationAccessPolicy"/> key for writing a record.</summary>
    private const string WriteOperation = "write";

    /// <summary>
    /// Validates the push request and returns any validation errors.
    /// </summary>
    private static Dictionary<string, string[]> ValidatePushRequest(PushFieldMappingsRequest request)
    {
        var errors = new Dictionary<string, string[]>();

        if (string.IsNullOrWhiteSpace(request.SourceEntity))
        {
            errors["sourceEntity"] = ["Source entity is required."];
        }
        else if (!IsLogicalName(request.SourceEntity))
        {
            // Task 166 r1: entity names are interpolated into Dataverse queries and metadata paths.
            errors["sourceEntity"] = ["Source entity must be a Dataverse logical name (letters, digits and underscores)."];
        }

        if (request.SourceRecordId == Guid.Empty)
        {
            errors["sourceRecordId"] = ["Source record ID is required and must be a valid GUID."];
        }

        if (string.IsNullOrWhiteSpace(request.TargetEntity))
        {
            errors["targetEntity"] = ["Target entity is required."];
        }
        else if (!IsLogicalName(request.TargetEntity))
        {
            errors["targetEntity"] = ["Target entity must be a Dataverse logical name (letters, digits and underscores)."];
        }
        else if (Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.RefuseWriterOnlyTableUpdate(request.TargetEntity) is { } writerOnly)
        {
            // Task 048 (owner decision 2026-11-04, D-204 extended to updates): a Signal, a Decision Record and a Budget Revision
            // are changed only by their writers (RecordTableRule.CreatedOnlyByItsWriter). A push aimed at one is refused on the
            // request, before the source is authorized and before any profile, row or child is read or written.
            errors["targetEntity"] = [writerOnly.Reason!];
        }

        if (request.ChildIds is { } childIds && (childIds.Length > MaxChildRecordsPerPush || childIds.Any(id => id == Guid.Empty)))
        {
            errors["childIds"] = [$"Child IDs must be valid GUIDs, at most {MaxChildRecordsPerPush}."];
        }

        return errors;
    }

    /// <summary>
    /// The source-row query issued AS THE CALLER (task 166 r2): the mapped fields of exactly the authorized source row.
    /// </summary>
    /// <remarks>
    /// <c>internal</c> so a test can pin the exact string. A rule field that is not a logical name is never interpolated
    /// into the query (it reads as null, so its rule is skipped); the row's own id column is always selected, so the
    /// <c>$select</c> is never empty.
    /// </remarks>
    internal static string BuildSourceRecordQuery(string sourceEntity, Guid sourceRecordId, IEnumerable<string> fields)
    {
        var select = fields.Where(IsLogicalName).Append($"{sourceEntity}id").Distinct(StringComparer.OrdinalIgnoreCase);
        return $"$select={string.Join(",", select)}&$filter={sourceEntity}id eq {sourceRecordId:D}&$top=1";
    }

    /// <summary>
    /// Retrieves the source record's mapped field values AS THE CALLER (task 166 r2) through the same impersonated seam
    /// the child query uses — so field-level security applies: a secured column the caller cannot read comes back
    /// null and its rule is skipped, instead of being copied into children the caller can read. No row (the caller
    /// cannot read the source, or it does not exist) → <see langword="null"/> (the route's 404). No app-only fallback:
    /// a fault propagates to the route's 500.
    /// </summary>
    /// <remarks>
    /// Replaces the app-only <c>IFieldMappingDataverseService.RetrieveRecordFieldsAsync</c> call. Values are converted
    /// exactly as that method converts them (string, Int64 or double, bool, null, else raw JSON text), so the rule
    /// engine sees the same shapes.
    /// <para><b>Lookup-aware (2026-10-06).</b> The source's attribute metadata (read as the caller, like everything
    /// here) decides each field's column: a lookup is selected as <c>_x_value</c> and returned as a
    /// <see cref="SourceLookupValue"/> under the rule's own key; a field that is not a readable attribute of the source
    /// is not selected and is absent from the result (its rule is skipped as "not found"). Before this, one lookup rule
    /// made Dataverse reject the whole read (400 0x80060888) and every push of the profile 500ed. Only when a selected
    /// field is a lookup are the source's relationships read, to learn which table each single-table lookup
    /// references.</para>
    /// <para><paramref name="withFieldSecurity"/>: the catalog is read with each column's <c>IsSecured</c>, for
    /// <see cref="SourceRecordRead.NotSecured"/>.</para>
    /// </remarks>
    private static async Task<SourceRecordRead> RetrieveSourceRecordValuesAsCallerAsync(
        IImpersonatedCommunicationQuery impersonatedQuery,
        IGenericEntityService entityService,
        string sourceEntity,
        Guid sourceRecordId,
        string[] fields,
        IReadOnlyList<Dictionary<string, System.Text.Json.JsonElement>>? sourceAttributeRows,
        Guid callerSystemUserId,
        CancellationToken ct,
        bool withFieldSecurity)
    {
        // DI-051: when step 2a read the catalog as the caller (with IsSecured) to split the rules, it is not read twice. A push
        // that lifts the field-secured-source rule (task 065) skips step 2a, so the catalog is read here, as the caller (a preview
        // of one read it just before, with IsSecured: #4671).
        sourceAttributeRows ??= await impersonatedQuery.QueryAsync(
            FieldMappingPushLookups.AttributeMetadataPath(sourceEntity),
            withFieldSecurity ? FieldMappingPushLookups.SourceAttributeMetadataQuery : FieldMappingPushLookups.AttributeMetadataQuery,
            callerSystemUserId,
            ct);
        var attributes = FieldMappingPushLookups.ReadableAttributes(sourceAttributeRows);
        var notSecured = FieldMappingPushLookups.ColumnsNotSecured(sourceAttributeRows);

        var selectsALookup = fields.Any(f => attributes.TryGetValue(f, out var type) && FieldMappingPushLookups.IsLookupType(type));
        var referents = selectsALookup
            ? FieldMappingPushLookups.SingleTableReferents(
                await ReadManyToOneRelationshipsAsync(impersonatedQuery, sourceEntity, callerSystemUserId, ct), attributes)
            : new Dictionary<string, string>();

        var entitySet = await entityService.GetEntitySetNameAsync(sourceEntity, ct);
        var rows = await impersonatedQuery.QueryAsync(
            entitySet,
            BuildSourceRecordQuery(sourceEntity, sourceRecordId, FieldMappingPushLookups.SourceSelectColumns(fields, attributes)),
            callerSystemUserId,
            ct);

        if (rows.Count == 0)
        {
            return new SourceRecordRead(null, entitySet, attributes, referents, notSecured);
        }

        return new SourceRecordRead(
            FieldMappingPushLookups.MapSourceRow(rows[0], fields, attributes, referents, ToClrValue), entitySet, attributes, referents, notSecured);
    }

    /// <summary>
    /// The caller's read of the push source (<see cref="RetrieveSourceRecordValuesAsCallerAsync"/>): the mapped values, or
    /// <see langword="null"/> when no row came back; and what the read was built from (the entity set, the source's readable
    /// attributes and its single-table lookup referents, all read as the caller), so a Filing-edge push's app-only read of the
    /// same row (<see cref="RetrieveFilingParentValuesAppOnlyAsync"/>) selects and converts the same way.
    /// <paramref name="NotSecured"/> are the columns the catalog says are not field-secured; empty when it was read without that.
    /// </summary>
    private sealed record SourceRecordRead(
        Dictionary<string, object?>? Values,
        string EntitySet,
        IReadOnlyDictionary<string, string> Attributes,
        IReadOnlyDictionary<string, string> Referents,
        IReadOnlySet<string> NotSecured);

    /// <summary>
    /// Task 067 (owner 2026-11-27; UAC-r2 C1, C3, C4): a Filing-edge push's app-only read of the ONE source row it already read as
    /// the caller — <c>$select</c> of exactly the mapped fields that are not access-model columns
    /// (<see cref="AccessModelSourceColumns"/>), selected and converted as the caller's read was. Returns the lifted values, an
    /// empty map when no lifted field is a readable attribute (nothing is read), or <see langword="null"/> when no row came back
    /// (the route's one 404). Asked only after the caller's Read probe allowed the source and the caller's own read returned it.
    /// A fault propagates to the route's 500.
    /// </summary>
    private static async Task<Dictionary<string, object?>?> RetrieveFilingParentValuesAppOnlyAsync(
        IAppOnlyCommunicationQuery appOnlyQuery,
        SourceRecordRead callerRead,
        string sourceEntity,
        Guid sourceRecordId,
        string[] fields,
        CancellationToken ct)
    {
        var lifted = fields.Where(f => !AccessModelSourceColumns.Contains(f)).ToArray();
        var select = FieldMappingPushLookups.SourceSelectColumns(lifted, callerRead.Attributes);
        if (select.Length == 0)
        {
            return new Dictionary<string, object?>();
        }

        var rows = await appOnlyQuery.QueryAsync(
            callerRead.EntitySet, BuildSourceRecordQuery(sourceEntity, sourceRecordId, select), ct);
        return rows.Count == 0
            ? null
            : FieldMappingPushLookups.MapSourceRow(rows[0], lifted, callerRead.Attributes, callerRead.Referents, ToClrValue);
    }

    /// <summary>The JSON → CLR conversion the app-only field read applies (kept identical for the rule engine): a whole JSON
    /// number is a <see cref="long"/>, any other a <see cref="double"/>. DI-189 (#3432): the cast is what keeps it a long — an
    /// unannotated <c>? l : GetDouble()</c> conditional is typed double, so every number arrived as a double and a choice never
    /// became a <see cref="SourceChoiceValue"/> (<see cref="FieldMappingPushLookups.MapSourceRow"/> matches a long).</summary>
    internal static object? ToClrValue(System.Text.Json.JsonElement element) => element.ValueKind switch
    {
        System.Text.Json.JsonValueKind.String => element.GetString(),
        System.Text.Json.JsonValueKind.Number => element.TryGetInt64(out var l) ? (object)l : element.GetDouble(),
        System.Text.Json.JsonValueKind.True => true,
        System.Text.Json.JsonValueKind.False => false,
        System.Text.Json.JsonValueKind.Null => null,
        System.Text.Json.JsonValueKind.Undefined => null,
        _ => element.GetRawText(),
    };

    /// <summary>
    /// The ONE "source not found" answer (task 166): an unknown source id, a source the caller cannot read, an
    /// unmapped source type, a missing token, an unresolvable caller and a probe fault all return exactly this. It
    /// names neither the id nor the entity, so the route cannot be used to learn which records exist.
    /// </summary>
    internal static IResult SourceRecordNotFound() =>
        Results.Problem(
            detail: "Source record not found.",
            statusCode: 404,
            title: "Source Record Not Found",
            type: "https://tools.ietf.org/html/rfc7231#section-6.5.4");

    /// <summary>
    /// Task 166 (S-67): the caller's Read on the push SOURCE, then the caller's systemuserid. Returns the
    /// systemuserid to impersonate for every child read and write, or <see langword="null"/> — DENY — when any
    /// step cannot establish it.
    /// </summary>
    /// <remarks>
    /// Reuses, does not fork: the entity set comes from <see cref="EntityAccessFilter.TryResolveEntitySet"/> (a miss
    /// denies — a type whose per-record access cannot be evaluated is a type this route must not push from), the
    /// rights from <see cref="CallerRecordAccessProbe.GetCallerRightsForAuthorizationGateAsync"/> under the existing <c>"read"</c> key,
    /// and the identity from <see cref="CallerRecordAccessProbe.GetCallerSystemUserIdAsync"/> (WhoAmI on the caller's
    /// own token — the one identity path that cannot be fooled). The try covers the decision only.
    /// <para>Task 043 (owner 2026-11-04): the entity set is the mapping-source one
    /// (<see cref="MappingSourceReadProbe.TryResolveSourceEntitySet"/>: that map, then <c>sprk_document</c> on the Document
    /// access path's set, and an IP family, which only an internal user pushes from). A document source is also put to THE external document narrowing
    /// (<see cref="InternalPlaneDocumentNarrowing.ForCallerAsync"/>) after the caller's Read allowed it: a caller who is not an
    /// internal systemuser pushes from it only when the narrowing shows it, and a narrowing fault shows none (the same 404).</para>
    /// </remarks>
    internal static async Task<Guid?> AuthorizePushSourceAsync(
        PushFieldMappingsRequest request,
        CallerRecordAccessProbe probe,
        HttpContext httpContext,
        ILogger logger,
        CancellationToken ct)
    {
        var token = TokenHelper.ExtractBearerTokenOrNull(httpContext);
        var sourceEntitySet = request.SourceEntity;
        try
        {
            // Task 040 (DI-002): THE caller-Read decision (MappingSourceReadProbe), not a second copy of its sequence: the
            // mapping-source entity set (a document included), the equalised gate probe, and Read under the "read" key. It
            // never throws except a cancellation; a probe fault is a decision of its own, answered as the same 404.
            var read = await MappingSourceReadProbe.CheckCallerReadOfSourceAsync(
                probe, token, request.SourceEntity, request.SourceRecordId, ct);
            sourceEntitySet = string.IsNullOrEmpty(read.EntitySet) ? request.SourceEntity : read.EntitySet;
            if (read.Decision == CallerReadDecision.EntityTypeNotAuthorizable)
            {
                logger.LogWarning(
                    "[FIELD-MAPPING-PUSH] Denied: source entity '{SourceEntity}' is not a table a push is authorized from. "
                    + "Answered 404.", request.SourceEntity);
                return null;
            }

            if (read.Decision == CallerReadDecision.ProbeFailed)
            {
                logger.LogError(read.Failure,
                    "[FIELD-MAPPING-PUSH] The source authorization check faulted for {EntitySet}({SourceRecordId}); denying "
                    + "(404).", sourceEntitySet, request.SourceRecordId);
                return null;
            }

            if (!read.IsAllowed)
            {
                logger.LogWarning(
                    "[FIELD-MAPPING-PUSH] Denied: caller holds {Rights} on {EntitySet}({SourceRecordId}); Read required. "
                    + "Answered 404 — nothing read or written.", read.Rights, sourceEntitySet, request.SourceRecordId);
                return null;
            }

            if (MappingSourceReadProbe.IsDocumentSource(request.SourceEntity))
            {
                var documentId = request.SourceRecordId.ToString();
                var visibility = await InternalPlaneDocumentNarrowing.ForCallerAsync(
                    httpContext, [documentId], PushDocumentNarrowingSurface, logger);
                if (!visibility.IsShown(documentId))
                {
                    logger.LogWarning(
                        "[FIELD-MAPPING-PUSH] Denied: the external document narrowing does not show the source document to this "
                        + "caller. Answered 404 — nothing read or written.");
                    return null;
                }
            }

            // spaarke-ip-module-r1: an IP family is pushed from by internal users only. Any other caller, and one who cannot be told
            // to be internal, gets the answer of a caller without Read, before the family is read.
            if (MappingSourceReadProbe.IsIpFamilySource(request.SourceEntity)
                && !await MappingSourceReadProbe.IsInternalCallerAsync(httpContext, logger, ct))
            {
                logger.LogWarning(
                    "[FIELD-MAPPING-PUSH] Denied: a push from an IP family is for internal users only. Answered 404 — nothing "
                    + "read or written.");
                return null;
            }

            var callerSystemUserId = await probe.GetCallerSystemUserIdAsync(token, ct);
            if (callerSystemUserId is null || callerSystemUserId == Guid.Empty)
            {
                logger.LogWarning(
                    "[FIELD-MAPPING-PUSH] Denied: the caller's Dataverse systemuserid could not be resolved, so children "
                    + "cannot be read or written as the caller. Answered 404 (no app-only fallback).");
                return null;
            }

            return callerSystemUserId;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "[FIELD-MAPPING-PUSH] The source authorization check faulted for {EntitySet}({SourceRecordId}); denying "
                + "(404).", sourceEntitySet, request.SourceRecordId);
            return null;
        }
    }

    /// <summary>Task 043: the narrowing's log label for a push from a document (no ids).</summary>
    private const string PushDocumentNarrowingSurface = "field-mapping-push-source";

    /// <summary>
    /// Builds the child-record query issued AS THE CALLER (task 166). <paramref name="parentLookupAttribute"/> is the
    /// target's lookup LOGICAL name (from <see cref="ResolveParentLookup"/>), and the <c>_…_value</c> wrap is
    /// applied EXACTLY ONCE, here. The old path wrapped an already-wrapped name a second time
    /// (<c>__sprk_regardingmatter_value_value</c>) — Dataverse answered 400 and the route always 500ed.
    /// </summary>
    /// <remarks><c>internal</c> so a test can pin the exact string — the double prefix must not come back.</remarks>
    internal static string BuildChildRecordQuery(string parentLookupAttribute, Guid sourceRecordId, string targetEntity, int top)
        => $"$filter=_{parentLookupAttribute}_value eq {sourceRecordId:D}"
           + $"&$select={targetEntity}id&$top={top}";

    /// <summary>
    /// The relationship-metadata collection the parent lookup is resolved from: the TARGET's many-to-one
    /// relationships (task 166 r1, owner round 21 item 3). <paramref name="targetEntity"/> has passed
    /// <see cref="IsLogicalName"/>, so it cannot break out of the quoted key.
    /// </summary>
    /// <remarks>#2253 fix round 3 (F1): <see cref="IsLogicalName"/> admits a leading digit or underscore, so the bare
    /// table-name check is asked here too, where the key is built.</remarks>
    internal static string ParentLookupMetadataPath(string targetEntity)
        => $"EntityDefinitions(LogicalName='{DataverseIdentifier.RequireTableName(targetEntity, nameof(targetEntity))}')/ManyToOneRelationships";

    /// <summary>
    /// The columns read from each relationship (filtered in memory, so no metadata $filter support is assumed). The
    /// navigation property (2026-10-06) is what a lookup write binds through; the parent-lookup match ignores it.
    /// </summary>
    internal const string ParentLookupMetadataQuery = FieldMappingPushLookups.RelationshipMetadataQuery;

    /// <summary>An entity's many-to-one relationships, read AS THE CALLER through the impersonated seam.</summary>
    internal static Task<IReadOnlyList<Dictionary<string, System.Text.Json.JsonElement>>> ReadManyToOneRelationshipsAsync(
        IImpersonatedCommunicationQuery impersonatedQuery, string entity, Guid callerSystemUserId, CancellationToken ct)
        => impersonatedQuery.QueryAsync(ParentLookupMetadataPath(entity), ParentLookupMetadataQuery, callerSystemUserId, ct);

    /// <summary>
    /// Task 166 r1 (owner round 21 item 3): the target's ONE lookup that references the source entity, from
    /// relationship metadata read AS THE CALLER (the same impersonated seam the child query uses). Returns the lookup's
    /// logical name, or <see langword="null"/> with the number of matching lookups found (0 = none, &gt;1 = ambiguous) —
    /// both fail closed: with no lookup the children cannot be found, and with several the route cannot know which
    /// one names the parent, so it must not guess and write to children it may have chosen wrongly.
    /// </summary>
    /// <remarks>
    /// Replaces the <c>sprk_regarding{base}</c> naming convention (<c>DetermineParentLookupField</c>, deleted), which the
    /// live "Matter to Invoice (Attorney Matrix)" profile broke: <c>sprk_invoice</c> carries <c>sprk_matter</c>, not
    /// <c>sprk_regardingmatter</c>. Live metadata 2026-10-04 (read-only): sprk_workassignment, sprk_event and
    /// sprk_reportcard each have exactly one lookup to sprk_matter (sprk_regardingmatter); sprk_invoice has exactly one
    /// (sprk_matter). No schema change, no per-table convention, no deactivated profile. A metadata fault propagates
    /// to the route's 500 — never to a guessed lookup.
    /// <para>Task 043 review round 2 (F1): a DOCUMENT source whose target has several lookups to it is resolved by
    /// <see cref="DocumentOwnershipParentColumn"/> (<c>sprk_analysis</c> has three: <c>sprk_documentid</c>,
    /// <c>sprk_outputfileid</c>, <c>sprk_regardingdocument</c>). Every other source, and a target that defines no such column,
    /// keeps the 409. <c>Matches</c> stays the number of lookups found, so the 409's wording is unchanged.</para>
    /// <para>fm task 056: lookups that cite (<see cref="Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver.IsCitation"/>) are
    /// left out before counting; they never file a row, so they never name its parent. <c>Matches</c> counts the rest.</para>
    /// <para>spaarke-ip-module-r1: lookups that count for the Secure decision only
    /// (<see cref="Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver.IsSecureOnlyParent"/>) are left out before counting too, as
    /// <see cref="Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext.FilingParentsOf"/> leaves them out. A document source is answered
    /// first, over all its lookups: Document to Analysis is its only rule, and a document target with several is refused, with
    /// <c>Matches</c> naming them all.</para>
    /// </remarks>
    internal static (string? Attribute, int Matches) ResolveParentLookup(
        IEnumerable<Dictionary<string, System.Text.Json.JsonElement>> relationships,
        string sourceEntity,
        string targetEntity)
    {
        var lookups = relationships
            .Where(r => r.TryGetValue("ReferencedEntity", out var referenced)
                        && referenced.ValueKind == System.Text.Json.JsonValueKind.String
                        && string.Equals(referenced.GetString(), sourceEntity, StringComparison.OrdinalIgnoreCase))
            .Select(r => r.TryGetValue("ReferencingAttribute", out var attribute)
                         && attribute.ValueKind == System.Text.Json.JsonValueKind.String
                ? attribute.GetString()
                : null)
            .Where(a => !string.IsNullOrWhiteSpace(a) && IsLogicalName(a!))
            .Select(a => a!)
            // A citation names a record without filing the row under it, so it is never the parent lookup (fm task 056: a
            // private message's context reference is one, beside the typed regarding lookup to the same table).
            .Where(a => !Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver.IsCitation(targetEntity, a, sourceEntity))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        // A document source with several lookups: only the analysis is resolved; every other target, a document's own lookups
        // included, is refused here, before a lookup is left out of the count below.
        if (lookups.Length > 1 && MappingSourceReadProbe.IsDocumentSource(sourceEntity))
            return (DocumentOwnershipParentColumn(targetEntity, lookups), lookups.Length);

        // A lookup that counts for the Secure decision only files nothing, so it is never the parent lookup.
        var matches = lookups
            .Where(a => !Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver.IsSecureOnlyParent(targetEntity, a))
            .ToArray();

        return (matches.Length == 1 ? matches[0] : null, matches.Length);
    }

    /// <summary>
    /// Task 043 review round 2 (F1): of <paramref name="targetEntity"/>'s lookups to <c>sprk_document</c>
    /// (<paramref name="documentLookups"/>), the one that files its row under the document, as ownership defines it and fixed in
    /// code by the target table, never by the request: citations (<see cref="Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver.IsCitation"/>) and
    /// Secure-only links (<see cref="Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver.IsSecureOnlyParent"/>) left out, then the first in the table's
    /// ownership primary order (<see cref="Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext.InPrimaryOrder{TValue}"/>, the order
    /// <c>RecordOwnershipContext.PrimaryOrdered</c> reads). It must be a column the table's declared order
    /// (<see cref="Sprk.Bff.Api.Services.Access.SecureChildLineage.Table.LookupOrder"/>) names; a table with no declared order,
    /// or a first column it does not name (the order's by-name fallback), defines none, and <see langword="null"/> keeps the 409.
    /// For <c>sprk_analysis</c> this is <c>sprk_documentid</c>, the analysed document (its writer's primary).
    /// </summary>
    internal static string? DocumentOwnershipParentColumn(string targetEntity, IReadOnlyCollection<string> documentLookups)
    {
        // Review round 2 follow-up: the owner's rule (2026-11-04) makes a document a mapping source for an ANALYSIS. Only that
        // target is resolved here; every other target with several lookups to a document (a document's own, an invoice
        // submission's) keeps the existing 409, unchanged.
        if (!string.Equals(targetEntity, DocumentPushTarget, StringComparison.OrdinalIgnoreCase))
            return null;

        if (!Sprk.Bff.Api.Services.Access.SecureChildLineage.Children.TryGetValue(targetEntity, out var lineage))
            return null;

        var filing = documentLookups
            .Where(c => !Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver.IsCitation(targetEntity, c, "sprk_document")
                        && !Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver.IsSecureOnlyParent(targetEntity, c))
            .Select(c => new KeyValuePair<string, string>(c, c));
        var first = Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext.InPrimaryOrder(targetEntity, filing).Select(c => c.Key).FirstOrDefault();

        // Hardening (re-check K4): the one column this rule may answer is the analysed document; any other first column, for
        // example when the metadata lacks sprk_documentid, keeps the 409.
        return first is not null
               && string.Equals(first, DocumentPushParentColumn, StringComparison.OrdinalIgnoreCase)
               && lineage.LookupOrder.Contains(first, StringComparer.OrdinalIgnoreCase)
            ? first
            : null;
    }

    /// <summary>The one target a push from a document resolves among several document lookups (task 043): the analysis.</summary>
    internal const string DocumentPushTarget = "sprk_analysis";

    /// <summary>The analysis column a push from a document filters on: the analysed document (task 043).</summary>
    internal const string DocumentPushParentColumn = "sprk_documentid";

    /// <summary>A Dataverse logical name: letters, digits and underscores only (it is interpolated into OData).</summary>
    internal static bool IsLogicalName(string value)
        => value.Length is > 0 and <= 128 && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    /// <summary>Stable reason codes for the two parent-lookup refusals (task 166 r1).</summary>
    internal const string ParentLookupMissingReasonCode = "field_mapping_parent_lookup_missing";
    internal const string ParentLookupAmbiguousReasonCode = "field_mapping_parent_lookup_ambiguous";

    /// <summary>Stable reason code of the push route's 404 when no active profile maps the (source, target) pair (task 076c).</summary>
    internal const string ProfileMissingReasonCode = "field_mapping_profile_missing";

    /// <summary>
    /// 409: the profile's target table has no lookup — or more than one — to the source in relationship metadata, so
    /// the push cannot tell which children belong to this record. Nothing was read or updated. The source was already
    /// authorized for the caller, so naming the two tables discloses nothing they could not see.
    /// </summary>
    private static IResult ParentLookupNotResolvable(string sourceEntity, string targetEntity, int matches) =>
        Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "Parent Lookup Not Resolvable",
            detail: matches == 0
                ? $"'{targetEntity}' has no lookup to '{sourceEntity}', so its records related to this one cannot be found. Nothing was updated."
                : $"'{targetEntity}' has {matches} lookups to '{sourceEntity}', so which one names the parent is ambiguous. Nothing was updated.",
            type: "https://tools.ietf.org/html/rfc7231#section-6.5.8",
            extensions: new Dictionary<string, object?>
            {
                ["reasonCode"] = matches == 0 ? ParentLookupMissingReasonCode : ParentLookupAmbiguousReasonCode,
            });

    /// <summary>
    /// Queries child records related to the source record, AS THE CALLER (task 166): Dataverse returns only the
    /// children the caller may read, so a child they cannot see never reaches the counts, errors or field results.
    /// </summary>
    /// <remarks>
    /// Replaces the app-only <c>IFieldMappingDataverseService.QueryChildRecordIdsAsync</c> call (which also carried
    /// the double-prefix bug). No app-only fallback: an impersonation fault surfaces as the route's 500, never as an
    /// unscoped read.
    /// </remarks>
    private static async Task<(Guid[] RecordIds, int TotalCount)> QueryChildRecordsAsync(
        IImpersonatedCommunicationQuery impersonatedQuery,
        IGenericEntityService entityService,
        string parentLookupAttribute,
        Guid sourceRecordId,
        string targetEntity,
        Guid callerSystemUserId,
        int maxRecords,
        CancellationToken ct)
    {
        var entitySet = await entityService.GetEntitySetNameAsync(targetEntity, ct);
        var odataQuery = BuildChildRecordQuery(parentLookupAttribute, sourceRecordId, targetEntity, maxRecords + 1);

        var rows = await impersonatedQuery.QueryAsync(entitySet, odataQuery, callerSystemUserId, ct);

        var idColumn = $"{targetEntity}id";
        var recordIds = rows
            .Select(row => row.TryGetValue(idColumn, out var value)
                           && value.ValueKind == System.Text.Json.JsonValueKind.String
                           && Guid.TryParse(value.GetString(), out var id)
                ? id
                : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToArray();

        // Return with count (limit to maxRecords + 1 for checking if more exist)
        var limitedRecordIds = recordIds.Take(maxRecords + 1).ToArray();
        return (limitedRecordIds.Take(maxRecords).ToArray(), limitedRecordIds.Length);
    }

    /// <summary>
    /// Applies mapping rules to each child record and updates them.
    /// </summary>
    /// <remarks>Internal (not private) so the test assembly can drive it directly: task 156 (the re-file cascade), and
    /// task 142's writer test, which asserts the inline Assigned-To trigger after a push that wrote a root's "Assigned *"
    /// column (InternalsVisibleTo).
    /// <para>Task 022 fix round 4: <paramref name="sourceGate"/> is the mapping-source rule for the push's source. It is a
    /// required, non-nullable parameter, so the compiler holds every caller to pass one.</para>
    /// <para>Task 067 (C7): when <paramref name="writtenRules"/> is given, the id of each rule whose value a WRITTEN child's write carried
    /// is added to it (a rule mapped on a child that was refused, whose key was dropped, or that a later rule replaced, is not).</para>
    /// <para>DI-045 (#2098): when <paramref name="budget"/> says it is spent before a child other than the first, no child from that
    /// one on is started; their ids are added to <see cref="PushChildBudget.NotAttempted"/> and are in none of the counts. With no
    /// <paramref name="budget"/> every child is attempted, as before.</para>
    /// <para>DEF-31: <paramref name="hiddenSourceFields"/> are the source fields the caller can't see; they count on a right only. When
    /// <paramref name="confirmedUnseen"/> is given, each right whose confirmation of such a field counted is added to it.</para></remarks>
    internal static async Task<(int Updated, int Failed, int Skipped, PushFieldMappingsError[] Errors, FieldMappingResultDto[] FieldResults)> ApplyMappingsToChildRecordsAsync(
        FieldMappingPushSourceGate sourceGate,
        IFieldMappingDataverseService dataverseService,
        Sprk.Bff.Api.Services.Dataverse.CoreAncestorRestamper restamper,
        FieldMappingRuleDto[] rules,
        Dictionary<string, object?> sourceValues,
        string targetEntity,
        Guid[] childRecordIds,
        Guid callerSystemUserId,
        ILogger logger,
        CancellationToken ct,
        IServiceScopeFactory? scopes = null,
        Sprk.Bff.Api.Services.Access.SecureRootFilingGate? rootFiling = null,
        IReadOnlyDictionary<FieldMappingRuleDto, LookupBindPlan>? lookupBinds = null,
        IGenericEntityService? appOnlyEntities = null,
        IImpersonatedCommunicationQuery? callerQuery = null,
        CallerRecordAccessProbe? lockedWriteProbe = null,
        ISet<Guid>? writtenRules = null,
        ISet<string>? emailDocumentSkippedColumns = null,
        ISet<Guid>? confirmedUnseen = null,
        Func<IReadOnlyList<Guid>, CancellationToken, Task<IReadOnlyCollection<Guid>>>? writableAmong = null,
        IReadOnlyCollection<PushConfirmedOverwrite>? confirmedOverwrites = null,
        IList<PushConfirmItem>? confirmItems = null,
        IReadOnlySet<string>? hiddenSourceFields = null,
        PushChildBudget? budget = null,
        Microsoft.Extensions.Options.IOptions<Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.IpRenewalsOptions>? renewals = null,
        Sprk.Bff.Api.Services.Rules.Closures.ClosureReleaseInForce? releases = null)
    {
        var errors = new List<PushFieldMappingsError>();
        var fieldResults = new List<FieldMappingResultDto>();
        var updated = 0;
        var failed = 0;
        var skipped = 0;

        // Task 048 fix round 1 (K1): a Signal, a Decision Record and a Budget Revision are changed only by their writers
        // (RecordTableRule.CreatedOnlyByItsWriter). The push's request check refuses such a target first; this method asks it too,
        // on the table alone before any child is read or written, so it holds for any caller. Every child fails, none is written.
        if (Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.RefuseWriterOnlyTableUpdate(targetEntity) is { } writerOnly)
        {
            return (0, childRecordIds.Length, 0,
                childRecordIds.Select(id => new PushFieldMappingsError { RecordId = id, Error = writerOnly.Reason! }).ToArray(), []);
        }

        // The endpoint refuses a push whose rules target a message column of a communication; this method asks it too, on the
        // rules alone before any child is read or written, so it holds for any caller. Every child fails, none is written.
        if (Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.RefuseMessageColumns(
                targetEntity, rules.Select(r => r.TargetField)) is { } messageColumn)
        {
            return (0, childRecordIds.Length, 0,
                childRecordIds.Select(id => new PushFieldMappingsError
                {
                    RecordId = id,
                    Error = $"{messageColumn.Reason}.",
                    ReasonCode = messageColumn.RefusalCode,
                }).ToArray(), []);
        }

        // #2091 round 4: on a reparentable child, a lookup rule writes the column it NAMES or nothing (refused per rule).
        // Task 022 fix round 5 (F1): decided by the one helper the preview calls too, so both ask the gate with one payload.
        if (lookupBinds is not null)
            lookupBinds = FieldMappingPushLookups.ConfineToNamedColumn(targetEntity, lookupBinds);

        // Task 080: which children are email documents (EmailDocumentMappingTargets), read app-only in batches before any child is
        // written, and only when a rule targets a column refused on an email document only. A child the read does not return
        // counts as one (fail closed); a fault fails the push before anything is written.
        var notWritable = new HashSet<Guid>();
        var emailDocuments = await EmailDocumentMappingTargets.EmailDocumentsAmongAsync(
            appOnlyEntities, targetEntity, childRecordIds, rules.Select(r => (string?)r.TargetField),
            // Only children the caller may write (asked as the caller) are read; with no answer, none is (every child counts as one).
            writableAmong ?? NoChildWritable,
            ct,
            notWritable: notWritable);

        static PushFieldMappingsError SourceRefused(Guid id, string code) =>
            new() { RecordId = id, Error = FieldMappingPushSourceGate.MessageFor(code), ReasonCode = code };

        // DEF-31: which rights the person may write, asked as the person before the application writes anything to one: once for all of them,
        // when it is first needed. An answer that cannot be had is a no, and the next right asks again.
        IReadOnlyCollection<Guid>? writableRights = null;
        async Task<bool> MayWriteAsync(Guid id, CancellationToken token)
        {
            try
            {
                writableRights ??= await (writableAmong ?? NoChildWritable)(childRecordIds, token);
                return writableRights.Contains(id);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
            {
                logger.LogWarning(
                    "Field-mapping push: the caller's rights on {Table} {RecordId} could not be asked: {Fault}", targetEntity, id, ex.GetType().Name);
                return false;
            }
        }

        // DEF-31: the target's columns that are not field-secured, read as the person once, when a right is first decided on.
        IReadOnlySet<string>? notSecured = null;
        async Task<IReadOnlySet<string>> NotSecuredAsync(CancellationToken token) =>
            notSecured ??= FieldMappingPushLookups.ColumnsNotSecured(await callerQuery!.QueryAsync(
                FieldMappingPushLookups.AttributeMetadataPath(targetEntity), FieldMappingPushLookups.SourceAttributeMetadataQuery, callerSystemUserId, token));

        // DEF-31: the right that is being written with a field the person confirmed without seeing its new value; null for every other child.
        FieldMappingPushFamilyValues.UnseenWrite? unseen = null;

        // The child after this one. A right that could not be written with such a field in it comes once more, without it and on the same
        // decision; what the first try counted and reported is taken back. There is no third.
        int NextChild(int index)
        {
            if (unseen is not { IsSecondTry: false, IsFinal: false } first || failed == first.Failed)
            {
                unseen = null;
                return index + 1;
            }

            logger.LogWarning(
                "Field-mapping push: {Table} {RecordId} could not be written with {Columns} (rules {RuleIds}): {Fault}; it is done once more without",
                targetEntity, childRecordIds[index], string.Join(',', first.Columns), string.Join(',', first.RuleIds), first.Fault);
            (updated, failed) = (first.Updated, first.Failed);
            errors.RemoveRange(first.Errors, errors.Count - first.Errors);
            first.IsSecondTry = true;
            return index;
        }

        // DEF-31: a right that changed between its decision and its mark is started again from its first step; how often this one was.
        var (startedChild, starts) = (-1, 0);
        var confirmItemsBefore = 0;
        for (var childIndex = 0; childIndex < childRecordIds.Length; childIndex = NextChild(childIndex))
        {
            ct.ThrowIfCancellationRequested();
            if (unseen is null)
                (startedChild, starts) = (childIndex, childIndex == startedChild ? starts + 1 : 1);

            // DI-045 (#2098): checked between children, never inside one, so a child that starts always finishes its follow-up steps
            // (re-file owner step, core-ancestor restamp). The first child is always attempted, so every request makes progress. The
            // children left are reported, not failed: none of them was written, and sending them again continues the push.
            if (childIndex > 0 && unseen is null && budget?.IsSpent() == true)
            {
                budget.NotAttempted.AddRange(childRecordIds[childIndex..]);
                break;
            }

            var childRecordId = childRecordIds[childIndex];

            // Task 080 (UAC-r2 F1): a child the caller may not write (asked as the caller, above) fails here, before any rule, as
            // the preview counts it: it is never written, and nothing about it is reported but the refusal. Never left to the
            // write itself: if the rights answer was not to be had, that write could succeed unchecked.
            if (notWritable.Contains(childRecordId))
            {
                failed++;
                errors.Add(new PushFieldMappingsError
                {
                    RecordId = childRecordId,
                    Error = ChildNotWritableMessage,
                    ReasonCode = ChildNotWritableCode,
                });
                continue;
            }

            try
            {
                // DEF-31: a second try (NextChild) has its payload and its decision already.
                var updatePayload = unseen?.Payload ?? [];
                var recordFieldResults = unseen?.Results ?? [];
                var mappedRules = unseen?.Rules ?? [];
                var hiddenKeys = new HashSet<string>(StringComparer.Ordinal);

                foreach (var rule in unseen is null ? rules.OrderBy(r => r.Priority).ThenBy(r => r.Id) : Enumerable.Empty<FieldMappingRuleDto>())
                {
                    // Task 022c (unified-access-control-r2, 2026-11-12): an access column is never a mapping target, on any table
                    // and from any source (RecordCreationService.AccessColumnsNeverMapped, the list Repair uses). A stored rule
                    // aimed at one is skipped, with its one code, and the rest of the push applies. Asked first, so a document's
                    // access columns carry this code too.
                    if (IsAccessColumnNeverMapped(rule.TargetField))
                    {
                        recordFieldResults.Add(new FieldMappingResultDto
                        {
                            SourceField = rule.SourceField,
                            TargetField = rule.TargetField,
                            Status = FieldMappingStatus.Skipped,
                            ErrorMessage = AccessColumnNotMappedMessage,
                        });
                        continue;
                    }

                    // Task 189 (D7 T7a, security pass 2): a document's Access Permission and its own-narrowing record are
                    // set by Spaarke (max(own, inherited)). A rule targeting either on a document is skipped, and the rest
                    // of the push applies: one push from a Standard matter would otherwise clear the own narrowing of every
                    // child document it reaches. Task 188 round 4e: the same for its D7 link columns (sprk_parentdocument,
                    // sprk_relatedcommunication; InheritedAccessPermission.DocumentLinkColumns), which decide whether partners see it.
                    // #2247: on every table, the owner and the creator. #2253 fix round 1 (K2): the push runs AS its caller,
                    // so it asks as WriteIdentity.Caller: these refusals and the table-name check only. The access columns
                    // themselves are never a push's target (task 022c, the check above). DI-053: a rule whose target is a
                    // typed-writer column (access tables, a secure root's columns, the access-column registry) never reaches
                    // this loop from the endpoint: PushRuleSelection refuses it with the app-only predicate first.
                    if (Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.RefuseAppOnlyWrite(
                            targetEntity, [rule.TargetField],
                            Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.WriteIdentity.Caller, logger) is { } setBySpaarke)
                    {
                        recordFieldResults.Add(new FieldMappingResultDto
                        {
                            SourceField = rule.SourceField,
                            TargetField = rule.TargetField,
                            Status = FieldMappingStatus.Skipped,
                            // The writer-only column refusal's Reason carries no code (the throwing writers add it); this skip is the code's
                            // only carrier on the push, so it is appended here.
                            ErrorMessage = setBySpaarke.RefusalCode == Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode
                                ? $"{setBySpaarke.Reason} ({setBySpaarke.RefusalCode}); the rule was skipped and nothing was written for it."
                                // Task 015 slice 4b commit 3: a malformed target skips this rule only, in its own words.
                                : setBySpaarke.RefusalCode == Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.ColumnKeyMalformedReasonCode
                                    ? Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.MalformedMappingTargetSkipped(rule.TargetField)
                                    : setBySpaarke.Reason,
                        });
                        continue;
                    }

                    // The core record pair (sprk_corerecordtype + sprk_corerecordid) is fixed after create on BFF update paths
                    // (RecordTableRule.FixedAfterCreateColumns): a rule aimed at either is skipped, as above, and the rest applies.
                    if (Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.RefuseFixedAfterCreateColumns(
                            targetEntity, [rule.TargetField]) is { } fixedAfterCreate)
                    {
                        recordFieldResults.Add(new FieldMappingResultDto
                        {
                            SourceField = rule.SourceField,
                            TargetField = rule.TargetField,
                            Status = FieldMappingStatus.Skipped,
                            ErrorMessage = $"{fixedAfterCreate.Reason}; the rule was skipped and nothing was written for it.",
                        });
                        continue;
                    }

                    // Task 080: on an email document a record lookup follows its email (one writer), so a rule onto one is skipped
                    // for THIS child only, visibly and by its column; the same rule still writes every other child.
                    if (EmailDocumentMappingTargets.Refuses(targetEntity, rule.TargetField, emailDocuments.Contains(childRecordId)))
                    {
                        recordFieldResults.Add(new FieldMappingResultDto
                        {
                            SourceField = rule.SourceField,
                            TargetField = rule.TargetField,
                            Status = FieldMappingStatus.Skipped,
                            ErrorMessage = EmailDocumentMappingTargets.SkipWarning(rule.TargetField),
                            RecordId = childRecordId,
                        });
                        continue;
                    }

                    // Task 039 (FR-38): on a search-indexed table both index columns are the SERVER's (step 8 of the create writes
                    // them from the owning business unit), so a rule aimed at either is skipped — never written, never an error —
                    // and the dropped value is logged, ids only (the rule is applied to a scratch payload to read it).
                    if (Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.OwnsSearchIndex(targetEntity)
                        && Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.SearchIndexColumnOf(rule.TargetField) is not null)
                    {
                        // Round 3 (G6): ApplyMappingRule only READS lookupBinds (an IReadOnlyDictionary: TryGetValue) and writes only to the
                        // payload it is given, so this call adds nothing to the shared lookupBinds and the scratch payload is never written.
                        var scratch = new Dictionary<string, object?>();
                        ApplyMappingRule(rule, sourceValues, scratch, lookupBinds, logger);
                        Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.DropSearchIndexFromUpdate(
                            targetEntity, childRecordId, scratch, Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.SearchIndexOriginMapping, logger);
                        recordFieldResults.Add(new FieldMappingResultDto
                        {
                            SourceField = rule.SourceField,
                            TargetField = rule.TargetField,
                            Status = FieldMappingStatus.Skipped,
                            ErrorMessage = "The search index is set by the server and cannot be copied.",
                        });
                        continue;
                    }

                    var isRight = IpFamilyValues.Tracks(targetEntity);
                    FieldMappingResultDto fieldResult;
                    string? key;
                    object? value;
                    var hidden = false;
                    if (isRight)
                    {
                        (fieldResult, key, value, hidden) =
                            FieldMappingPushFamilyValues.ApplyRule(rule, sourceValues, hiddenSourceFields, lookupBinds, logger);
                    }
                    else
                    {
                        var ruleValues = new Dictionary<string, object?>();
                        fieldResult = ApplyMappingRule(rule, sourceValues, ruleValues, lookupBinds, logger);
                        (key, value) = fieldResult.Status == FieldMappingStatus.Mapped ? ruleValues.Single() : default;
                    }

                    recordFieldResults.Add(fieldResult);

                    // On a right a rule can have a key and nothing to write: an earlier rule's value stays there, and so does that rule.
                    if (isRight && key is not null)
                        FieldMappingPushFamilyValues.Put(updatePayload, hiddenKeys, key, value, hidden);

                    if (fieldResult.Status == FieldMappingStatus.Mapped && key is not null
                        && !(isRight && FieldMappingPushFamilyValues.IsNothing(value)))
                    {
                        // #4671: one entry per column, the last rule's, as the preview lists it. Two rules can write one column under
                        // two keys: a lookup that can name two tables has a bind key for each. On a right, Put has done that already.
                        foreach (var earlier in FieldMappingPushFamily.TakeEarlier(mappedRules, m => m.Rule, rule))
                        {
                            // A key that a rule on another column also wrote stays.
                            if (!isRight && !mappedRules.Any(m => m.Key == earlier.Key))
                                updatePayload.Remove(earlier.Key);
                        }

                        if (!isRight)
                            updatePayload[key] = value;
                        mappedRules.Add((rule, key));
                    }
                }

                // Task 039 (FR-38) safety net: the bind plans (lookupBinds) are built from the target's metadata, apart from the rule's
                // TargetField, so a plan can name an index key under a rule whose TargetField does not (an alias of the navigation
                // property). Whatever sits under either index column's key is removed from the final payload too, and logged.
                // Round 3 (G3): both drops here use the shared update-path sequence (DropSearchIndexFromUpdate).
                Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.DropSearchIndexFromUpdate(
                    targetEntity, childRecordId, updatePayload,
                    Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.SearchIndexOriginMapping, logger);

                // Task 022c: the same safety net for the access columns. A bind plan can name an access column's key under a rule
                // whose TargetField does not (an alias), so whatever sits under one is removed from the final payload, and logged.
                DropAccessColumns(targetEntity, childRecordId, updatePayload, logger);

                // Task 080: the same safety net for an email document's record lookups (a bind key read as its column).
                foreach (var key in updatePayload.Keys
                             .Where(k => EmailDocumentMappingTargets.Refuses(targetEntity, k, emailDocuments.Contains(childRecordId)))
                             .ToList())
                {
                    updatePayload.Remove(key);
                }

                // Task 035, DEF-31 (FR-13, FR-20): on a right, a field that holds something else than the family gave last is NOT
                // overwritten: it stays, and the push returns a Confirm item with the old and new value. A field that holds the family's
                // value already is not written either. Every other table: untouched.
                var familyValues = unseen?.Gate;
                var alreadyTheSame = unseen?.AlreadyTheSame ?? [];
                if (unseen is null)
                    confirmItemsBefore = confirmItems?.Count ?? 0;
                if (unseen is null && updatePayload.Count > 0 && IpFamilyValues.Tracks(targetEntity))
                {
                    // The source rule comes first, as in the preview: a right the source's values may not be copied to is only refused, never
                    // asked about. It is asked again below on what is left to write.
                    if (await sourceGate.RefusalForChildAsync(
                            targetEntity, childRecordId, FieldMappingPushFamilyValues.ForTheSourceRule(updatePayload, hiddenKeys), ct) is { } notCopied)
                    {
                        failed++;
                        errors.Add(SourceRefused(childRecordId, notCopied));
                        continue;
                    }

                    familyValues = await FieldMappingPushFamilyValues.GateAsync(
                        callerQuery, appOnlyEntities, targetEntity, childRecordId, updatePayload, confirmedOverwrites,
                        callerSystemUserId, hiddenKeys, NotSecuredAsync, sourceGate.SourceRecord, ct, logger);
                    if (familyValues.Failure is { } unreadable)
                    {
                        failed++;
                        errors.Add(new PushFieldMappingsError { RecordId = childRecordId, Error = unreadable });
                        continue;
                    }

                    // The application marks a right before the person's write (Write, below), so their Write on it is asked first. No Write, or
                    // no answer: neither writes it, and nothing about it is reported but the refusal. It is asked for a confirmed field whose new
                    // value the person can't see too, from any source: no write of theirs may follow to answer it.
                    if (updatePayload.Count > familyValues.SameKeys.Count + familyValues.KeptKeys.Count
                        && (sourceGate.IsFrom(IpFamilyInvariant.FamilyTable)
                            || updatePayload.Keys.Any(k => hiddenKeys.Contains(k) && !familyValues.KeptKeys.Contains(k)))
                        && !await MayWriteAsync(childRecordId, ct))
                    {
                        failed++;
                        errors.Add(new PushFieldMappingsError { RecordId = childRecordId, Error = ChildNotWritableMessage, ReasonCode = ChildNotWritableCode });
                        continue;
                    }

                    foreach (var key in familyValues.SameKeys)
                    {
                        if (updatePayload.Remove(key, out var value))
                            alreadyTheSame[key] = value;
                    }

                    foreach (var kept in familyValues.KeptKeys)
                    {
                        updatePayload.Remove(kept);
                        var keptColumn = FieldMappingPushFamilyValues.ColumnOfKey(kept);
                        for (var i = 0; i < recordFieldResults.Count; i++)
                        {
                            if (string.Equals(recordFieldResults[i].TargetField, keptColumn, StringComparison.OrdinalIgnoreCase)
                                && recordFieldResults[i].Status == FieldMappingStatus.Mapped)
                            {
                                recordFieldResults[i] = recordFieldResults[i] with
                                {
                                    Status = FieldMappingStatus.Skipped,
                                    ErrorMessage = FieldMappingPushFamilyValues.KeptMessage,
                                    RecordId = childRecordId,
                                };
                            }
                        }
                    }

                    foreach (var item in familyValues.Confirm)
                        confirmItems?.Add(item);

                    var unseenKeys = updatePayload.Keys.Where(hiddenKeys.Contains).ToHashSet(StringComparer.Ordinal);
                    FieldMappingPushFamilyValues.RemoveNothing(updatePayload);
                    if (unseenKeys.Count > 0)
                    {
                        unseen = new FieldMappingPushFamilyValues.UnseenWrite(
                            unseenKeys, updatePayload, familyValues, alreadyTheSame, recordFieldResults, mappedRules, updated, failed, errors.Count);
                    }
                }

                if (updatePayload.Count > 0)
                {
                    // Task 022 fix round 4 (the mapping-source rule): values copied from a secure source are written only into a
                    // row owned by that source's isolation owner (MappingSourceCopyGate, the one predicate), and a push from a
                    // secure source never changes a child's filing (UAC-r2 (a)). A child either refuses, or whose answer cannot
                    // be told, is not written at all; its entry carries the stable code.
                    if (await sourceGate.RefusalForChildAsync(targetEntity, childRecordId, updatePayload, ct) is { } sourceRefusal)
                    {
                        failed++;
                        errors.Add(SourceRefused(childRecordId, sourceRefusal));
                        unseen?.Fault = sourceRefusal;
                        continue;
                    }

                    if (unseen is not null)
                        confirmedUnseen?.Add(childRecordId);

                    // ebilling-r1 DEF-022 (#2056): an invoice or invoice line names exactly one core record, a line regards its
                    // invoice's, and an invoice re-file keeps its lines (D-96) — decided before the write on the stored lookups
                    // (read as the app) overlaid with this payload. Reported by code only: the reason can name records the
                    // caller has not read. Runs FIRST, before any re-file step (agreed with unified-access-control-r2, #2094).
                    // Task 045b: and before the pair planner below, so a family row's refusal keeps its own code; the planner
                    // never writes a lookup this guard decides on (only the pair and its display columns), so the decision is the
                    // same. The filing gate below (work assignment, project — never a family table) stays after the planner.
                    // Task 045g: the push writes AS THE CALLER, so a refusal of rules 1-3 is decided on the rows as the caller
                    // reads them. A row not found keeps its own answer here: the push's ids come from a query the caller read
                    // (#2081 fix round 2).
                    if (await Sprk.Bff.Api.Services.Dataverse.InvoiceFamilyCoreRecordGuard.CheckGenericUpdateAsync(
                            targetEntity, childRecordId, updatePayload, appOnlyEntities, ct,
                            asPerson: Sprk.Bff.Api.Services.Dataverse.OwnedChildWrite.PersonRowReader(
                                callerQuery, appOnlyEntities, callerSystemUserId)) is { RefusalCode: { } familyCode })
                    {
                        failed++;
                        errors.Add(new PushFieldMappingsError
                        {
                            RecordId = childRecordId,
                            Error = $"Not written: {Sprk.Bff.Api.Services.Dataverse.InvoiceFamilyCoreRecordGuard.CodeOnlyRefusalMessage(familyCode)}"
                        });
                        continue;
                    }

                    // Task 045b (owner rulings Q4, Q7): the push never writes the pair, but a lookup it moves or clears takes the
                    // pair that repeated it along (the update planner, with the push's own app-only reader), before the checks
                    // below and the write. The planner adds no check; the same call decides a sent regarding record URL (task 045f),
                    // which the push never maps. A failed read fails THIS child (RecordOwnerUnresolvedException, below).
                    // The push derives display values as the caller (CallerDisplayReader): a record the caller cannot read has
                    // its display columns cleared; any other failed read fails this child.
                    updatePayload = await Sprk.Bff.Api.Services.Dataverse.OwnedChildWrite.KeepRegardingPairWholeAppOnlyAsync(
                        appOnlyEntities, targetEntity, childRecordId, updatePayload, "FIELD-MAPPING-PUSH", logger, ct,
                        lookupsAreMapped: true,
                        displayRecord: Sprk.Bff.Api.Services.Dataverse.OwnedChildWrite.CallerDisplayReader(
                            callerQuery, appOnlyEntities, callerSystemUserId));

                    // Task 045d (owner ruling Q8 (a); owner, 2026-11-12, option (b)): an invoice-family child whose own core
                    // lookup this push sets takes the resolver fields of the record it will name, in this same child write (after
                    // the pair planner so they win). The stored row and the catalog are read app-only; the name and number as
                    // the caller, as the planner reads display values here (a record the caller cannot read has them cleared).
                    // They are the server's, never copied from the source, so they are added after the source gate and the
                    // access-column scrub above, and are no access column. A derive that cannot be done fails THIS child as
                    // the guard above does: its code only.
                    var familyFields = await Sprk.Bff.Api.Services.Dataverse.OwnedChildWrite.KeepInvoiceFamilyResolverFieldsAppOnlyAsync(
                        appOnlyEntities, targetEntity, childRecordId, updatePayload, "FIELD-MAPPING-PUSH",
                        Sprk.Bff.Api.Services.Dataverse.OwnedChildWrite.CallerDisplayReader(
                            callerQuery, appOnlyEntities, callerSystemUserId),
                        logger, ct);
                    if (familyFields.RefusalCode is { } derivedCode)
                    {
                        failed++;
                        errors.Add(new PushFieldMappingsError
                        {
                            RecordId = childRecordId,
                            Error = $"Not written: {Sprk.Bff.Api.Services.Dataverse.InvoiceFamilyCoreRecordGuard.CodeOnlyRefusalMessage(derivedCode)}"
                        });
                        continue;
                    }

                    updatePayload = familyFields.Payload;

                    // Task 158 (owner round 6): a work assignment or project this push files under a matter or project —
                    // whether that record is secure must be readable, or this record is not written (fail closed; a
                    // host without the gate refuses such a write too).
                    if (Sprk.Bff.Api.Services.Access.SecureRootInheritance.Inherits(targetEntity))
                    {
                        var refusal = rootFiling is not null
                            ? await rootFiling.CheckAsync(targetEntity, childRecordId, updatePayload, ct)
                            : Sprk.Bff.Api.Services.Access.SecureRootInheritance.FilingColumnsOf(targetEntity.Trim().ToLowerInvariant())
                                .Overlaps(updatePayload.Keys.Select(Sprk.Bff.Api.Services.Access.SecureRootInheritance.NormalizeColumn))
                                ? Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.Refused(
                                    Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.ParentUndetermined,
                                    "whether the record it would be filed under is secure cannot be checked here")
                                : null;
                        if (refusal is not null)
                        {
                            // #1437: the code only; the reason can name records the caller has not read, so it is logged.
                            LogRefileRefusal(logger, "root filing check", targetEntity, childRecordId, refusal);
                            failed++;
                            errors.Add(new PushFieldMappingsError
                            {
                                RecordId = childRecordId,
                                Error = RefileRefusedMessage(refusal.RefusalCode),
                            });
                            continue;
                        }
                    }

                    // #2091 round 3: a rule that writes a filing lookup (`{nav}@odata.bind`) onto a reparentable child RE-FILES
                    // it — its owner is re-derived before the write and the ONE step after a re-file runs after it, as on
                    // every other re-file writer. A malformed bind, an owner that cannot be decided, or a host that cannot
                    // re-own refuses THIS child only (per-row, like every other failure here).
                    // #2110 (ontology K3): with the lineage lookups the push sets that are no ownership parent (a message's
                    // thread), so the reparent can tell whether it moved one (ParentsUnchanged).
                    var parentChanges = Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver.IsReparentableChild(targetEntity)
                        ? Sprk.Bff.Api.Services.Dataverse.RecordReparent.WithLineageLookupsIn(
                            targetEntity,
                            Sprk.Bff.Api.Services.Dataverse.RecordReparent.ParentChangesWithClearsIn(targetEntity, updatePayload),
                            updatePayload)
                        : new Dictionary<string, Microsoft.Xrm.Sdk.EntityReference?>();
                    var mayRefile = Sprk.Bff.Api.Services.Dataverse.RecordReparent.MayRefile(targetEntity, parentChanges);

                    // fm task 056 (owner 2026-11-22, Q5): a private message is never filed or moved to another thread. A push that
                    // sets only a typed regarding that is no ownership parent is a plain write the re-file below never sees, so the
                    // rule is asked here, on the columns this child's write sends, for both paths, after the bind check above and
                    // before anything is written (app-only read; a fault, or no app-only reader, refuses). A refused child is not
                    // written; the push goes on to the next child.
                    if (await Sprk.Bff.Api.Services.Communication.Access.PrivateMessageWriteGuard.RefuseUpdateAsync(
                            appOnlyEntities, targetEntity, childRecordId, updatePayload.Keys, logger, ct) is { } privateRefusal)
                    {
                        LogRefileRefusal(logger, "private-message check", targetEntity, childRecordId, privateRefusal);
                        failed++;
                        errors.Add(new PushFieldMappingsError
                        {
                            RecordId = childRecordId,
                            Error = PrivateMessageRefusedMessage(privateRefusal.RefusalCode),
                            ReasonCode = privateRefusal.RefusalCode,
                        });
                        continue;
                    }

                    // rules-engine task 408b (uac-r2 ruling 2026-12-11): an engine or system event's right, family and type are fixed after
                    // create, asked on the columns this child's write sends, before anything is written (app-only read of the stored
                    // origin; a fault, or no app-only reader, refuses). A refused child is not written; the push goes on to the next child.
                    // Task 405ag: and an Action deadlines were made from keeps them too. A child the caller cannot read gets no such answer: Dataverse
                    // answers the write. The push writes on no row version, so it gives no way back.
                    var acceptedChange = new Sprk.Bff.Api.Services.Rules.Execution.EngineEventAcceptedChange();
                    if (await Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.RefuseUpdateAsync(
                            appOnlyEntities, targetEntity, childRecordId, updatePayload,
                            Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.AsPerson(
                                callerQuery, appOnlyEntities, callerSystemUserId, targetEntity, childRecordId),
                            logger, ct, accepted: acceptedChange) is { } lockRefusal)
                    {
                        LogRefileRefusal(logger, "engine-event lock", targetEntity, childRecordId, lockRefusal);
                        failed++;
                        if (lockRefusal.RefusalCode == Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.NotFound)
                        {
                            // uac-r2 pass 1 (F1-a): a child the lock's read did not find gets the push's usual not-found entry (as the
                            // update-only write's KeyNotFoundException below), never a retryable answer.
                            var notFound = Sprk.Bff.Api.Services.Dataverse.DataverseUpdateHandler.RecordNotFoundPhrase(
                                personWording: false,
                                refersToOtherRecord: Sprk.Bff.Api.Services.Dataverse.DataverseUpdateHandler.CarriesLookupBind(updatePayload.Keys));
                            errors.Add(new PushFieldMappingsError
                            {
                                RecordId = childRecordId,
                                Error = $"Not written: the {notFound}; nothing was written for it ({Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.RecordMissing})."
                            });
                            continue;
                        }

                        errors.Add(new PushFieldMappingsError
                        {
                            RecordId = childRecordId,
                            Error = EngineEventLockRefusedMessage(lockRefusal),
                            ReasonCode = lockRefusal.RefusalCode,
                        });
                        continue;
                    }

                    // rules-engine task 405b (#4428, uac-r2 ruling 2026-12-22): a renewal due or grace Task, and an engine Task whose type records an Action
                    // when it is completed, is completed on the closure route only.
                    // The child ids are ones the caller read. A refused child is not written; the push goes on to the next child.
                    if (await Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.RefuseUpdateAsync(
                            appOnlyEntities, renewals, releases, targetEntity, childRecordId, updatePayload, personCanRead: null, logger, ct) is { } renewalRefusal)
                    {
                        LogRefileRefusal(logger, "renewal-task check", targetEntity, childRecordId, renewalRefusal);
                        failed++;
                        errors.Add(new PushFieldMappingsError
                        {
                            RecordId = childRecordId,
                            // #4428: a person reads this text, and the code is its own member, so the newer words go without it.
                            Error = Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.IsAnotherTask(renewalRefusal.RefusalCode, renewalRefusal.Reason)
                                ? $"Not written: {renewalRefusal.Reason}."
                                : $"Not written: {renewalRefusal.Reason} ({renewalRefusal.RefusalCode}).",
                            ReasonCode = renewalRefusal.RefusalCode,
                        });
                        continue;
                    }

                    using var refileScope = mayRefile ? scopes?.CreateScope() : null;
                    var children = refileScope?.ServiceProvider.GetService<Sprk.Bff.Api.Services.Access.SecureChildReconciler>();
                    var ownership = refileScope?.ServiceProvider.GetService<Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver>();

                    // Task 166: written AS THE CALLER (MSCRMCallerID) — Dataverse applies their Write on the child,
                    // so no app-only child write remains on this route.
                    // ebilling-r1 #2081: an invoice or line is written UPDATE-ONLY (If-Match: *, still as the caller). The
                    // guard above read its row; one deleted since must not be re-created by the upsert. The not-found answer
                    // is thrown so a re-file stops before its owner step, and it fails THIS child with the guard's code.
                    // #2799 (uac-r2): a locked invoice-family column is checked AS THE CALLER (Write/Append on the row, AppendTo
                    // on each record it names) and written AS THE APP; a refusal is the helper's code, nothing written.
                    string? goneCode = null;
                    var recordNotFound = false;
                    async Task Write(CancellationToken token)
                    {
                        // DEF-31: after the last refusal and in front of every way a right is written, the application marks the columns this
                        // write holds. Not marked: not written. The mark of a first try stands for its second one.
                        if (familyValues is not null && unseen?.IsMarked != true)
                        {
                            await FieldMappingPushFamilyValues.MarkAsync(appOnlyEntities, sourceGate, childRecordId, familyValues, updatePayload.Keys, token);
                            unseen?.IsMarked = true;
                        }

                        if (Sprk.Bff.Api.Services.Dataverse.InvoiceFamilyCoreRecordGuard.IsUpdateOnlyTarget(targetEntity))
                        {
                            goneCode = await Sprk.Bff.Api.Services.Dataverse.InvoiceFamilyLockedWrite.UpdateExistingSplitAsync(
                                dataverseService, targetEntity, childRecordId, updatePayload, callerSystemUserId, notFoundAsReadFailed: false,
                                Sprk.Bff.Api.Services.Dataverse.InvoiceFamilyLockedWrite.RightsOfPrincipal(lockedWriteProbe, callerSystemUserId),
                                logger, token);
                            if (goneCode is not null)
                            {
                                throw Sprk.Bff.Api.Services.Dataverse.InvoiceFamilyLockedWrite.RefusalException(targetEntity, goneCode);
                            }

                            return;
                        }

                        // Every other table is written UPDATE-ONLY too (still as the caller): the push updates existing records
                        // and never creates one. An id that names no row writes nothing and fails THIS child (caught below).
                        try
                        {
                            await dataverseService.UpdateExistingRecordFieldsAsync(
                                targetEntity, childRecordId, updatePayload, callerSystemUserId, token);
                        }
                        catch (KeyNotFoundException)
                        {
                            recordNotFound = true;
                            throw;
                        }

                        // Task 405ag: this child is written, so the engine rows of an Action the push changed are read once more.
                        Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.SignalAfterWrite(acceptedChange, logger);
                    }

                    Func<Task<bool>>? wasIsolated = null;
                    var refiled = false;
                    Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution? refiledBy = null;
                    Sprk.Bff.Api.Services.Access.SecureRemovalCaller? secureExitCaller = null;
                    try
                    {
                        if (!mayRefile)
                        {
                            // Task 158 part 3e (owner 2026-12-06, option A): a push that changes a communication's filing without a
                            // re-file — a regarding lookup that is no ownership parent, the regarding pair, or the association status —
                            // runs the email-document mirror's session around its write, as the person it acts as. A host without
                            // the mirror writes alone, as every plain writer does.
                            var regardingLinks = Sprk.Bff.Api.Services.Dataverse.RecordReparent.RegardingLinksSetIn(targetEntity, updatePayload);
                            var status = Sprk.Bff.Api.Services.Dataverse.RecordReparent.AssociationStatusSetIn(targetEntity, updatePayload);
                            var pair = Sprk.Bff.Api.Services.Dataverse.RecordReparent.RegardingPairWrittenIn(targetEntity, updatePayload);
                            using var mirrorScope = Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.AppliesTo(targetEntity)
                                                    && (regardingLinks.Count > 0 || status is not null || pair.SetsEither)
                                ? scopes?.CreateScope()
                                : null;
                            if (mirrorScope?.ServiceProvider.GetService<Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror>() is { } mirror)
                            {
                                var plain = await mirror.AroundPlainWriteAsync(
                                    new Sprk.Bff.Api.Services.Dataverse.RecordReparent
                                    {
                                        EntityLogicalName = targetEntity,
                                        RecordId = childRecordId,
                                        ParentChanges = parentChanges,
                                        RegardingLinksSet = regardingLinks,
                                        AssociationStatusSet = status,
                                        RegardingPairWritten = pair,
                                        SecureExitCaller = Sprk.Bff.Api.Services.Access.SecureRemovalCaller.ForImpersonatedUser(
                                            callerSystemUserId,
                                            mirrorScope.ServiceProvider.GetService<Sprk.Bff.Api.Services.Access.IDataverseRecordShareService>()),
                                    },
                                    current: null,
                                    async token =>
                                    {
                                        await Write(token);
                                        return true;
                                    },
                                    ct);
                                if (plain.IsRefused)
                                {
                                    // As the re-file below answers the mirror's refusal: the code only, nothing written.
                                    LogRefileRefusal(logger, "email-document filing", targetEntity, childRecordId, plain);
                                    failed++;
                                    errors.Add(new PushFieldMappingsError
                                    {
                                        RecordId = childRecordId,
                                        Error = plain.MirrorTargetUnavailable
                                            ? $"Not written: the {Sprk.Bff.Api.Services.Dataverse.DataverseUpdateHandler.RecordNotFoundPhrase(personWording: false, refersToOtherRecord: true)}; nothing was written for it ({Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.RecordMissing})."
                                            : RefileRefusedMessage(plain.RefusalCode),
                                    });
                                    continue;
                                }

                                // Not a re-file (no step after one runs); an unfinished alignment is reported below as a re-file's is.
                                refiledBy = plain;
                            }
                            else
                            {
                                await Write(ct);
                            }
                        }
                        else if (children is null || ownership is null)
                        {
                            failed++;
                            errors.Add(new PushFieldMappingsError
                            {
                                RecordId = childRecordId,
                                Error = "Not written: this push moves what the record is filed under, and its owner cannot be re-derived here.",
                            });
                            continue;
                        }
                        else
                        {
                            wasIsolated = await Sprk.Bff.Api.Services.Access.RefileIsolationRead.BeforeWriteAsync(
                                children, targetEntity.Trim().ToLowerInvariant(), childRecordId, ct);

                            var directOwner = refileScope!.ServiceProvider
                                .GetService<Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep>();
                            var reparent = await ownership.ReparentAsync(
                                new Sprk.Bff.Api.Services.Dataverse.RecordReparent
                                {
                                    EntityLogicalName = targetEntity,
                                    RecordId = childRecordId,
                                    ParentChanges = parentChanges,
                                    CallerSystemUserId = callerSystemUserId,
                                    // fm task 054 piece 3b: the one unfile rule every re-file writer takes (an eligible Direct
                                    // message returns to the Direct team; any other communication linked to nothing goes to its creator's team or keeps its owner, #2722).
                                    WhenUnfiled = Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep.UnfiledOwnershipFor(
                                        targetEntity, actsForAPerson: true, directOwner),
                                    RegardingLinksSet = Sprk.Bff.Api.Services.Dataverse.RecordReparent.RegardingLinksSetIn(
                                        targetEntity, updatePayload),
                                    UnfileRuleColumnsWritten = Sprk.Bff.Api.Services.Dataverse.RecordReparent.UnfileRuleColumnsWrittenIn(
                                        targetEntity, updatePayload),
                                    // Task 158 part 3d: the regarding pair the push writes (a switch of the primary runs the mirror).
                                    RegardingPairWritten = Sprk.Bff.Api.Services.Dataverse.RecordReparent.RegardingPairWrittenIn(
                                        targetEntity, updatePayload),
                                    // Task 158 fix round 2 (item G): a status CLEAR that reaches this branch carries the filing
                                    // PATCH's signal, so the mirror runs and finishes (a marker C carries is cleared).
                                    // Task 158 (review): the status the push SETS is carried too, so the mirror judges the row with
                                    // the status it is saved with.
                                    AssociationStatusSet = Sprk.Bff.Api.Services.Dataverse.RecordReparent.AssociationStatusSetIn(
                                        targetEntity, updatePayload),
                                    AssociationStatusCleared = Sprk.Bff.Api.Services.Dataverse.RecordReparent.AssociationStatusClearedIn(
                                        targetEntity, updatePayload),
                                    // A move out of a secure root (owner round 10 item 7) is asked of the person this push acts as.
                                    SecureExitCaller = secureExitCaller = Sprk.Bff.Api.Services.Access.SecureRemovalCaller.ForImpersonatedUser(
                                        callerSystemUserId,
                                        refileScope!.ServiceProvider.GetService<Sprk.Bff.Api.Services.Access.IDataverseRecordShareService>()),
                                },
                                Write,
                                ct);
                            if (reparent.IsRefused)
                            {
                                // #1437: the code only; the reason can name records the caller has not read, so it is logged.
                                LogRefileRefusal(logger, "re-file", targetEntity, childRecordId, reparent);
                                failed++;
                                errors.Add(new PushFieldMappingsError
                                {
                                    RecordId = childRecordId,
                                    // Task 154 (review M5): a record the communication's email documents would be filed to that the
                                    // person may not read or append to is answered as a record this write refers to that is not found.
                                    Error = reparent.MirrorTargetUnavailable
                                        ? $"Not written: the {Sprk.Bff.Api.Services.Dataverse.DataverseUpdateHandler.RecordNotFoundPhrase(personWording: false, refersToOtherRecord: true)}; nothing was written for it ({Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.RecordMissing})."
                                        : RefileRefusedMessage(reparent.RefusalCode),
                                });
                                continue;
                            }

                            // Piece 3b: an unfiled Direct message returns to the Direct team now, before the step after the re-file.
                            if (directOwner is not null)
                                await directOwner.AfterReparentAsync(childRecordId, reparent, CancellationToken.None);

                            // #2091 round 4: a rule that re-binds the parent the child already holds moves nothing — no step.
                            refiled = !reparent.ParentsUnchanged;
                            refiledBy = reparent;
                        }
                    }
                    catch (FieldMappingPushFamilyValues.NotMarkedException notMarked)
                    {
                        // Nothing was written as the person. A right that changed since it was decided on is read and decided again, whole. Not
                        // one that has nothing to write but fields the person confirmed unseen: it is done, as when the family holds nothing.
                        if (unseen is not { OnlyUnseen: true })
                        {
                            while (confirmItems?.Count > confirmItemsBefore)
                                confirmItems.RemoveAt(confirmItems.Count - 1);
                            if (notMarked.RowChanged && starts < IpFamilyValueWriter.MaxTries)
                            {
                                confirmedUnseen?.Remove(childRecordId);
                                unseen = null;
                                childIndex--;
                                continue;
                            }

                            unseen?.IsFinal = true;
                        }

                        unseen?.Fault = FieldMappingPushFamilyValues.FaultOf(notMarked.InnerException!);

                        logger.LogWarning(
                            "Field-mapping push: {Table} {RecordId} was not written, because its record of the family's values could not be marked: {Fault}",
                            targetEntity, childRecordId, notMarked.InnerException!.GetType().Name);
                        failed++;
                        errors.Add(new PushFieldMappingsError
                        {
                            RecordId = childRecordId,
                            Error = notMarked.RowChanged
                                ? FieldMappingPushFamilyValues.ChangedMeanwhileMessage
                                : FieldMappingPushFamilyValues.UnreadableMessage,
                        });
                        continue;
                    }
                    catch (KeyNotFoundException) when (recordNotFound)
                    {
                        // The record is gone (or never existed), or a row a lookup in this write names does not exist (both answer
                        // 404); nothing was written or re-owned.
                        // DEF-31: a record a field confirmed unseen names may be the one that is not there; without such a field it is the
                        // right, or a record the other fields name, and it stays so.
                        unseen?.IsFinal = !unseen.OnlyUnseen && !unseen.NamesARecord;
                        unseen?.Fault = nameof(KeyNotFoundException);
                        failed++;
                        var notFound = Sprk.Bff.Api.Services.Dataverse.DataverseUpdateHandler.RecordNotFoundPhrase(
                            personWording: false,
                            refersToOtherRecord: Sprk.Bff.Api.Services.Dataverse.DataverseUpdateHandler.CarriesLookupBind(updatePayload.Keys));
                        errors.Add(new PushFieldMappingsError
                        {
                            RecordId = childRecordId,
                            Error = $"Not written: the {notFound}; nothing was written for it ({Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.RecordMissing})."
                        });
                        continue;
                    }
                    catch (Sprk.Bff.Api.Services.Dataverse.RecordOwnerUnresolvedException) when (goneCode is not null)
                    {
                        // ebilling-r1 #2081: the invoice or line is gone now; nothing was written or re-owned. #2799: or the
                        // locked-column check refused (nothing written), or only the other columns were saved (K-1, fixed text).
                        failed++;
                        errors.Add(new PushFieldMappingsError
                        {
                            RecordId = childRecordId,
                            Error = goneCode == Sprk.Bff.Api.Services.Dataverse.InvoiceFamilyLockedWrite.LockedWritePartlySavedCode
                                ? Sprk.Bff.Api.Services.Dataverse.InvoiceFamilyLockedWrite.PartlySavedMessage
                                : $"Not written: {Sprk.Bff.Api.Services.Dataverse.InvoiceFamilyLockedWrite.RefusalMessage(goneCode)}"
                        });
                        continue;
                    }

                    updated++;

                    // DEF-31: the values are written, so what the family gave is recorded over the marks, by the application. Never cancelled
                    // with the request, never fails the child.
                    if (familyValues is not null)
                        await FieldMappingPushFamilyValues.RecordAsync(appOnlyEntities, sourceGate, childRecordId, familyValues, logger);

                    if (writtenRules is not null)
                    {
                        foreach (var (mapped, key) in mappedRules)
                        {
                            if (updatePayload.ContainsKey(key))
                                writtenRules.Add(mapped.Id);
                        }
                    }

                    // Task 156 (owner round 4 item 5, option b): a mapping rule can write a lookup — including what this
                    // record is filed under or its matter / project — so the copies that depend on it are re-stamped in
                    // the same operation. A write that cannot move a stamp reads nothing; a child that fails is logged
                    // and repaired by the reconciliation job, unless its table is held back there, and never fails this push.
                    await restamper.AfterWriteAsync(targetEntity, childRecordId, updatePayload.Keys, CancellationToken.None);

                    // Task 158: a work assignment or project this push filed under a secure record is secured now (never
                    // thrown; an incomplete securing is logged and the secure-root inheritance job completes it).
                    if (rootFiling is not null)
                        await rootFiling.SecureAfterWriteAsync(targetEntity, childRecordId, updatePayload.Keys, traceId: null);

                    // #2091, AFTER the re-stamp: the re-filed child's mirror and the pass over everything filed under it.
                    // Never throws; the child's update stands.
                    if (refiled && children is not null && wasIsolated is not null)
                    {
                        // #2143 round 7 (F1): with the person the re-file's F3 check acted for.
                        await children.AfterRefileAsync(
                            targetEntity.Trim().ToLowerInvariant(), childRecordId, wasIsolated,
                            Sprk.Bff.Api.Services.Access.RefileThreadStep.Reconcile, secureExitCaller, refiledBy, CancellationToken.None);
                    }

                    // Task 142 (L1): a push that wrote a ROOT's "Assigned *" column (a project/matter/work assignment
                    // child of the source) materializes its Assigned-To access now. A non-root target or a non-registry
                    // column is a no-op; after the update committed; never throws, never fails this push.
                    await Sprk.Bff.Api.Services.ExternalAccess.AssignedAccessMaterializer.RunAfterWriteAsync(
                        scopes, targetEntity, childRecordId, updatePayload.Keys, grantorOid: null, logger, ct);

                    // spaarkeai-word-add-in-r1 task 154 (review R2-S8 M3): the child — an email communication — was re-filed, but
                    // its email documents could not all be re-filed with it. Written (counted updated), and reported with the stable
                    // code and a fixed sentence that names no record; the communication is marked for task 158's pass.
                    if (refiledBy?.DocumentFilingUnfinished == true)
                    {
                        errors.Add(new PushFieldMappingsError
                        {
                            RecordId = childRecordId,
                            Error = Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.UnfinishedMessage,
                            ReasonCode = Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.UnfinishedReasonCode,
                        });
                    }
                }
                else
                {
                    // DEF-31: a confirmed field the source has nothing for counts as one that was written, and so does one that could not be.
                    if (unseen is not null)
                    {
                        updated++;
                        confirmedUnseen?.Add(childRecordId);
                    }
                    else
                    {
                        skipped++;
                    }

                    // DEF-31: nothing to write, but the record of what the family gave may be missing.
                    if (familyValues?.Give.Count > 0)
                    {
                        await FieldMappingPushFamilyValues.RecordUnwrittenAsync(
                            appOnlyEntities, sourceGate, MayWriteAsync, targetEntity, childRecordId, familyValues, alreadyTheSame,
                            logger, ct);
                    }
                }

                fieldResults.AddRange(recordFieldResults);

                // Task 080: a column is named only from a child whose results are reported (a child refused whole is not).
                // Only for that reason: a field that is kept on an IP right is a skip of its own.
                if (emailDocumentSkippedColumns is not null)
                {
                    foreach (var skip in recordFieldResults.Where(r => r.RecordId is not null && r.Status == FieldMappingStatus.Skipped
                                 && EmailDocumentMappingTargets.Refuses(targetEntity, r.TargetField, emailDocuments.Contains(childRecordId))))
                        emailDocumentSkippedColumns.Add(skip.TargetField);
                }
            }
            catch (Sprk.Bff.Api.Services.Dataverse.RecordOwnerUnsettledException)
            {
                // #2143 round 2 (K4): a concurrent writer kept the re-filed child's owner from settling. The response names
                // the row by id only, in a fixed string — never the exception's message (table, id and ownership detail); the
                // log names the table and the id. No step after the re-file ran for this row.
                logger.LogWarning(
                    "Field-mapping push: the re-filed child's owner could not be settled against concurrent writers. "
                    + "TargetEntity={TargetEntity}, RecordId={RecordId}",
                    targetEntity, childRecordId);

                failed++;
                errors.Add(new PushFieldMappingsError
                {
                    RecordId = childRecordId,
                    Error = "Not settled: the record was changed by someone else while this push re-filed it. Reload it and push again.",
                });
            }
            catch (Sprk.Bff.Api.Services.Dataverse.RecordOwnerUnresolvedException unresolved)
            {
                // A re-file the owner could not be resolved for: the response carries the STABLE refusal code and a fixed sentence,
                // never the exception's message (its reason can name records the caller has not read; #1437). The detail is logged.
                var correlationId = System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
                logger.LogWarning(unresolved,
                    "Field-mapping push: no owner could be resolved for the child. TargetEntity={TargetEntity}, RecordId={RecordId}, "
                    + "RefusalCode={RefusalCode}, CorrelationId={CorrelationId}",
                    targetEntity, childRecordId, unresolved.RefusalCode, correlationId);

                failed++;
                errors.Add(new PushFieldMappingsError
                {
                    RecordId = childRecordId,
                    Error = RefileRefusedMessage(unresolved.RefusalCode),
                });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw; // the request was cancelled: the push stops; a cancellation is never one child's failure
            }
            catch (Exception ex)
            {
                // #1437 / ADR-019 (task 040): the response names the row by id only, in a FIXED string. The exception's message can
                // carry a table, an id, a column or a Dataverse fault body, so it goes to the log only, with the correlation id
                // that lets support find the entry.
                var correlationId = System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
                if (unseen is null)
                {
                    logger.LogWarning(ex,
                        "Failed to update child record. TargetEntity={TargetEntity}, RecordId={RecordId}, CorrelationId={CorrelationId}",
                        targetEntity, childRecordId, correlationId);
                }
                else
                {
                    // DEF-31: a write with a field the person confirmed unseen is logged with the failure's code only.
                    unseen.Fault = FieldMappingPushFamilyValues.FaultOf(ex);
                    logger.LogWarning(
                        "Failed to update child record. TargetEntity={TargetEntity}, RecordId={RecordId}, Fault={Fault}, CorrelationId={CorrelationId}",
                        targetEntity, childRecordId, unseen.Fault, correlationId);
                }

                failed++;
                errors.Add(new PushFieldMappingsError
                {
                    RecordId = childRecordId,
                    Error = ChildUpdateFailedMessage,
                });
            }
        }

        return (updated, failed, skipped, errors.ToArray(), fieldResults.ToArray());
    }

    /// <summary>
    /// The text of a child whose re-file was refused (#1437, ADR-019): a fixed sentence and the STABLE refusal code. The
    /// resolver's reason can name records the caller has not read, so it is logged (<see cref="LogRefileRefusal"/>), never returned.
    /// </summary>
    internal static string RefileRefusedMessage(string? refusalCode) =>
        $"Not written: this record could not be re-filed, so nothing was written for it ({refusalCode}).";

    /// <summary>
    /// fm task 056: the text of a child the private-message guard refused — a fixed sentence per outcome and the STABLE code (the
    /// guard's reason is logged, never returned): a private message is never filed (409), or the check could not be made now (503).
    /// </summary>
    internal static string PrivateMessageRefusedMessage(string? refusalCode) =>
        refusalCode == Sprk.Bff.Api.Services.Communication.Access.PrivateMessageWriteGuard.CheckUnavailable
            ? $"Not written: whether this record is a private message could not be checked now, so nothing was written for it; try again ({refusalCode})."
            : $"Not written: this record is a private message, which is never filed, so nothing was written for it ({refusalCode}).";

    /// <summary>rules-engine task 408b: the push's words for a child the engine-event lock refused (<see cref="Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock"/>).</summary>
    internal static string EngineEventLockRefusedMessage(Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution refusal) =>
        refusal.RefusalCode switch
        {
            // Task 405ag: the lock's own words, which name no record.
            Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.HasDeadlinesReasonCode =>
                $"Not written: {refusal.Reason} ({refusal.RefusalCode}).",
            Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.CheckUnavailable =>
                $"Not written: whether this event's right, family, type and base date may change could not be checked now, so nothing was written for it; try again ({refusal.RefusalCode}).",
            Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.BaseDateReasonCode =>
                $"Not written: {Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.BaseDateReason}, so nothing was written for it ({refusal.RefusalCode}).",
            _ => $"Not written: this is an engine or system event, whose right, family and type are fixed when it is created, so nothing was written for it ({refusal.RefusalCode}).",
        };

    /// <summary>Logs a refused re-file's reason with a correlation id; the response carries the code only.</summary>
    private static void LogRefileRefusal(
        ILogger logger, string step, string targetEntity, Guid childRecordId, Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution refusal)
    {
        var correlationId = System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
        logger.LogWarning(
            "Field-mapping push: the {Step} refused the child. TargetEntity={TargetEntity}, RecordId={RecordId}, "
            + "RefusalCode={RefusalCode}, Reason={Reason}, CorrelationId={CorrelationId}",
            step, targetEntity, childRecordId, refusal.RefusalCode, refusal.Reason, correlationId);
    }

    /// <summary>The fixed text of a child whose update faulted (#1437, ADR-019): nothing of the fault is put in the response.</summary>
    internal const string ChildUpdateFailedMessage = "This record could not be updated. Try again, or contact support if it keeps failing.";

    /// <summary>
    /// Applies a single mapping rule to a push: the gates that are the push's own, then the canonical engine's Copy.
    /// </summary>
    /// <remarks>
    /// Internal (not private) so the test assembly (InternalsVisibleTo, see .csproj) can exercise
    /// the push-path engine helper directly without reflection — see FieldMappingRuleProjectionTests.
    /// <para><b>No value logic of its own (task 040, FR-23).</b> What a Copy writes is decided by
    /// <see cref="CreateTimeFieldMapping.ApplyCopyOverwrite"/> — the code the create path runs — between the two translations
    /// in <see cref="FieldMappingPushValues"/>. The gates here are the push's: a source field the read did not return, a null
    /// source value, a rule that is not a Copy rule (never applied on a push) and the Strict type matrix. A rule that is not a
    /// Copy rule is normally filtered out before it reaches this method (<see cref="PushRuleSelection"/>); this is the guard
    /// that holds for any caller.</para>
    /// <para><b>Lookups (2026-10-06).</b> A rule in <paramref name="lookupBinds"/> targets a lookup: it writes its planned
    /// <c>{nav}@odata.bind</c>, or — when the plan refused it — reports an Error and writes nothing. A source lookup
    /// copied into a non-lookup target writes the referenced record's display name, never its raw id.</para>
    /// </remarks>
    internal static FieldMappingResultDto ApplyMappingRule(
        FieldMappingRuleDto rule,
        Dictionary<string, object?> sourceValues,
        Dictionary<string, object?> updatePayload,
        IReadOnlyDictionary<FieldMappingRuleDto, LookupBindPlan>? lookupBinds = null,
        ILogger? logger = null)
    {
        logger ??= Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        FieldMappingResultDto Result(string status, string? message = null) => new()
        {
            SourceField = rule.SourceField,
            TargetField = rule.TargetField,
            Status = status,
            ErrorMessage = message
        };

        try
        {
            // Check if source field exists in source values
            if (!sourceValues.TryGetValue(rule.SourceField, out var sourceValue))
            {
                return Result(FieldMappingStatus.Skipped, "Source field not found in source record");
            }

            // Skip if source value is null (unless rule requires it)
            if (sourceValue is null)
            {
                return Result(FieldMappingStatus.Skipped, "Source value is null");
            }

            // FR-23: a push applies Copy rules only. Default, Concat and Template are skipped, never errored.
            if (!FieldMappingPushValues.IsCopy(rule))
            {
                return Result(FieldMappingStatus.Skipped, NotACopyRuleMessage);
            }

            // Validate type compatibility
            var validation = TypeCompatibilityValidator.Validate(rule.SourceFieldType, rule.TargetFieldType);
            if (!validation.IsValid)
            {
                return Result(FieldMappingStatus.Error, $"Type compatibility error: {string.Join("; ", validation.Errors)}");
            }

            LookupBindPlan? bind = null;
            if (lookupBinds is not null && lookupBinds.TryGetValue(rule, out bind) && (bind.BindKey is null || bind.BindValue is null))
            {
                return Result(FieldMappingStatus.Error, bind.Problem ?? "The lookup could not be resolved; it was not copied.");
            }

            // A source lookup copied into a text target writes the referenced record's display name, never its raw id.
            if (sourceValue is SourceLookupValue { DisplayName: null or "" }
                && FieldMappingPushValues.FieldTypeOf(rule.TargetFieldType) is CreateTimeFieldMapping.FieldTypeText or CreateTimeFieldMapping.FieldTypeMemo
                && bind is null)
            {
                return Result(FieldMappingStatus.Skipped, "The source lookup's display name is not available");
            }

            var engineRule = FieldMappingPushValues.ToEngineRule(rule);
            var typedSource = new Entity("source");
            typedSource[engineRule.SourceField] = FieldMappingPushValues.ToSourceValue(
                sourceValue, rule.SourceFieldType, out var label, out var originalDateText);
            if (label is not null)
            {
                typedSource.FormattedValues[engineRule.SourceField] = label;
            }

            var typedTarget = new Entity("target");
            var engineWarnings = new List<string>();
            var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var faulted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var correlationId = CorrelationId();
            using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId }))
            {
                CreateTimeFieldMapping.ApplyCopyOverwrite(
                    [engineRule], typedTarget, typedSource, EmptyProtectedColumns, engineWarnings, logger, written, faulted);
            }

            if (faulted.Count > 0)
            {
                // #1437 (task 040 fix round 1, F2): an engine fault is an Error, never a skip. The engine logged the exception
                // inside the correlation scope above; this entry ties the rule to the same id.
                logger.LogError(
                    "Field-mapping push: the rule {SourceField} -> {TargetField} faulted in the mapping engine and was not copied. "
                    + "CorrelationId={CorrelationId}",
                    rule.SourceField, rule.TargetField, correlationId);
                return Result(FieldMappingStatus.Error, RuleFailedMessage);
            }

            if (written.Count == 0 || !typedTarget.Attributes.TryGetValue(engineRule.TargetField.Trim(), out var mapped))
            {
                return Result(FieldMappingStatus.Skipped, engineWarnings.FirstOrDefault() ?? "Nothing was copied for this rule.");
            }

            if (mapped is EntityReference reference)
            {
                if (bind?.BindKey is null || bind.BindValue is null)
                {
                    // A bare id (a source that arrived as an id alone, with no table) and no navigation plan: the id is written
                    // under the rule's own column, as a push always has. A source that names its table needs a plan to be bound.
                    if (bind is null && string.IsNullOrEmpty(reference.LogicalName))
                    {
                        updatePayload[rule.TargetField] = reference.Id;
                        return Result(FieldMappingStatus.Mapped);
                    }

                    return Result(FieldMappingStatus.Error, "The lookup could not be resolved; it was not copied.");
                }

                updatePayload[bind.BindKey] = bind.BindValue;
                return Result(FieldMappingStatus.Mapped);
            }

            if (!FieldMappingPushValues.TryToWire(mapped, originalDateText, out var wire))
            {
                return Result(FieldMappingStatus.Skipped, "The value has no form the target column can take; it was not copied.");
            }

            updatePayload[rule.TargetField] = wire;
            return Result(FieldMappingStatus.Mapped);
        }
        catch (Exception ex)
        {
            // #1437: the detail of a faulting rule is never put in the response; it is logged with a correlation id.
            logger.LogError(ex,
                "Field-mapping push: the rule {SourceField} -> {TargetField} faulted and was not copied. CorrelationId={CorrelationId}",
                rule.SourceField, rule.TargetField, CorrelationId());
            return Result(FieldMappingStatus.Error, RuleFailedMessage);
        }
    }

    /// <summary>The id a log entry is found by: the request's trace id, else a fresh one.</summary>
    private static string CorrelationId() =>
        System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");

    /// <summary>Task 080 (UAC-r2 F1): the stable code and fixed text for a child the caller may not write, failed before any rule
    /// when the push asked the caller's rights (to read the email-document markers of writable children only).</summary>
    internal const string ChildNotWritableCode = "field_mapping.push.child_not_writable";

    internal const string ChildNotWritableMessage = "Not written: you may not change this record";

    /// <summary>Task 080: the write filter when a caller of <see cref="ApplyMappingsToChildRecordsAsync"/> gives none: no child is
    /// taken as writable, so no marker is read and, when the markers are needed, every child fails as not writable (fail
    /// closed).</summary>
    private static Task<IReadOnlyCollection<Guid>> NoChildWritable(IReadOnlyList<Guid> ids, CancellationToken ct) =>
        Task.FromResult<IReadOnlyCollection<Guid>>([]);

    /// <summary>Task 080: the children among <paramref name="ids"/> the CALLER may write, asked as the caller in one batch (the
    /// preview's question). An answer that cannot be had reads as no Write, and so does every one when their number is not that of the
    /// ids: which answer is whose is not known then.</summary>
    private static async Task<IReadOnlyCollection<Guid>> CallerWritableAmongAsync(
        CallerRecordAccessProbe probe, string? callerToken, IGenericEntityService entityService, string targetEntity,
        IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0)
            return [];
        var set = await entityService.GetEntitySetNameAsync(targetEntity, ct);
        var rights = await probe.GetCallerRightsForRecordsAsync(callerToken, ids.Select(id => (set, id)).ToList(), ct);
        return rights.Count != ids.Count
            ? []
            : ids.Where((_, i) => OperationAccessPolicy.HasRequiredRights(rights[i], WriteOperation)).ToList();
    }

    /// <summary>
    /// Whether a rule's target column is one a push may write at all: the table is not writer-only, the column is not set by
    /// Spaarke (an access column of a document, the owner and creator), not fixed after create, not a message column of a
    /// communication, and not a search-index column.
    /// The same tests the per-child loop applies, so the preview lists only what the loop would write. The push runs AS its
    /// caller, so it asks as WriteIdentity.Caller (the loop's comment explains the choice).
    /// </summary>
    internal static bool PushMayWrite(string targetEntity, string targetField) =>
        Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.RefuseWriterOnlyTableUpdate(targetEntity) is null
        && Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.RefuseAppOnlyWrite(
            targetEntity, [targetField], Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.WriteIdentity.Caller) is null
        && !IsAccessColumnNeverMapped(targetField)
        && Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.RefuseFixedAfterCreateColumns(targetEntity, [targetField]) is null
        && Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.RefuseMessageColumns(targetEntity, [targetField]) is null
        && !(Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.OwnsSearchIndex(targetEntity)
             && Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.SearchIndexColumnOf(targetField) is not null);

    /// <summary>
    /// Task 022c (unified-access-control-r2, 2026-11-12): a rule whose target is an access column
    /// (<see cref="Sprk.Bff.Api.Services.RecordCreation.RecordCreationService.AccessColumnsNeverMapped"/>) is skipped by a push, on
    /// every table and from every source. The access columns change only through the access endpoints and the stamp / reconcile
    /// path. The regarding pair is not an access column: a push still re-files (FR-23).
    /// </summary>
    internal const string AccessColumnNotMappedReasonCode = "field_mapping.push.access_column_not_mapped";

    /// <summary>The per-rule text of <see cref="AccessColumnNotMappedReasonCode"/> (its only carrier on the push, as for the
    /// writer-only column refusal).</summary>
    internal const string AccessColumnNotMappedMessage =
        "This column decides who can see the record and is never copied by a push (" + AccessColumnNotMappedReasonCode
        + "); the rule was skipped and nothing was written for it.";

    /// <summary>Whether <paramref name="targetField"/> (a column name or a Web API key) is an access column a push never writes:
    /// <see cref="Sprk.Bff.Api.Services.RecordCreation.RecordCreationService.AccessColumnsNeverMapped"/>, matched as the push
    /// matches columns (<see cref="Sprk.Bff.Api.Services.Access.SecureRootInheritance.NormalizeColumn"/>). Pure.</summary>
    internal static bool IsAccessColumnNeverMapped(string? targetField) =>
        !string.IsNullOrWhiteSpace(targetField)
        && Sprk.Bff.Api.Services.RecordCreation.RecordCreationService.AccessColumnsNeverMapped.Contains(
            Sprk.Bff.Api.Services.Access.SecureRootInheritance.NormalizeColumn(targetField));

    /// <summary>
    /// Task 022c: removes from a push's final <paramref name="payload"/> every key whose column is an access column
    /// (<see cref="IsAccessColumnNeverMapped"/>, any key form: a bind key, a <c>_x_value</c> key, any case), and logs each by
    /// table, record and column (never its value). Returns how many keys were removed.
    /// </summary>
    internal static int DropAccessColumns(string targetEntity, Guid recordId, IDictionary<string, object?> payload, ILogger logger)
    {
        var dropped = payload.Keys.Where(IsAccessColumnNeverMapped).ToList();
        foreach (var key in dropped)
        {
            payload.Remove(key);
            logger.LogWarning(
                "[FIELD-MAPPING-PUSH] {Table} {RecordId}: the access column {Column} is never a mapping target; it was removed "
                + "from the push's payload ({Code})",
                targetEntity, recordId, Sprk.Bff.Api.Services.Access.SecureRootInheritance.NormalizeColumn(key),
                AccessColumnNotMappedReasonCode);
        }

        return dropped.Count;
    }

    /// <summary>The fixed text of a rule that is not a Copy rule (task 040: a push applies Copy rules only).</summary>
    internal const string NotACopyRuleMessage = "Only Copy rules are applied by a push; this rule was not applied.";

    /// <summary>The fixed text of a rule that faulted while it was applied (#1437: the detail is logged, never returned).</summary>
    internal const string RuleFailedMessage = "This rule could not be applied; it was not copied.";

    /// <summary>The engine's own protected set is empty on a push: the push's gates (the app-only refusals, the fixed-after-create
    /// columns, the search index) run before a rule reaches the engine, and the pair and resolver columns are the engine's refusal.</summary>
    private static readonly IReadOnlySet<string> EmptyProtectedColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
}
