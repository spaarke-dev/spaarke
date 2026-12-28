using System.Text.Json;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Services.Onboarding;

namespace Sprk.Bff.Api.Api.Admin;

/// <summary>The approve request body: what the approver saw and approves (FR-03, D-ON-23).</summary>
/// <param name="ReportHash">The validation report's SHA-256, as the batch holds it (<c>sprk_reporthash</c>).</param>
/// <param name="MappingVersion">The mapping version, as the batch holds it (<c>sprk_mappingversion</c>).</param>
/// <param name="TriggerPolicyHash">The SHA-256 of the batch's stored trigger policy.</param>
public sealed record OnboardingApproveBatchRequest(string? ReportHash, int? MappingVersion, string? TriggerPolicyHash);

/// <summary>The approve response.</summary>
/// <param name="BatchId">The batch.</param>
/// <param name="Status">Always <c>Approved</c>.</param>
/// <param name="DecisionRecordId">The approval's Decision Record.</param>
/// <param name="ReportFileId">The stored validation report (<c>sprk_storedfile</c>).</param>
/// <param name="AlreadyApproved">True when this was a repeat of a completed approval and nothing was written.</param>
public sealed record OnboardingBatchApprovalDto(Guid BatchId, string Status, Guid? DecisionRecordId, Guid? ReportFileId, bool AlreadyApproved);

/// <summary>The create response (task 048): the batch, its status, and whether this call created it.</summary>
public sealed record OnboardingBatchDto(Guid BatchId, string Status, bool Created);

/// <summary>The trigger policy request response (task 048): the batch, its status after the call, and whether anything was written.</summary>
public sealed record OnboardingTriggerPolicyRequestDto(Guid BatchId, string Status, bool Changed);

/// <summary>The fallback team response (task 035).</summary>
/// <param name="BatchId">The batch.</param>
/// <param name="Status">Its status.</param>
/// <param name="Changed">Whether anything was written.</param>
/// <param name="TeamId">The team the batch now holds; null when it holds none.</param>
/// <param name="TeamName">Its name.</param>
/// <param name="EnabledPeople">How many enabled people are in it; null when that is not known, which is not zero.</param>
public sealed record OnboardingFallbackTeamDto(Guid BatchId, string Status, bool Changed, Guid? TeamId, string? TeamName, int? EnabledPeople);

/// <summary>
/// The onboarding admin routes (spaarke-data-onboarding-r1 task 036c, spec FR-03). The group requires an authenticated caller (401
/// otherwise); each route adds <see cref="ImportBatchAuthorizationFilter"/> with its capability (ADR-008). Every non-2xx is ProblemDetails
/// with <c>errorCode</c> and <c>correlationId</c> (ADR-019).
/// </summary>
public static class OnboardingAdminEndpoints
{
    /// <summary>The longest hash the request may carry.</summary>
    internal const int MaxHashLength = 128;

    public static IEndpointRouteBuilder MapOnboardingAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app
            .MapGroup("/api/admin/onboarding")
            .RequireAuthorization()
            .WithTags("Admin Onboarding");

        group.MapPost("/batches/{batchId:guid}/approve", ApproveBatchAsync)
            .AddImportBatchAuthorizationFilter(OnboardingCapability.ApproveBatch, "batchId")
            .WithName("AdminOnboardingBatchApprove")
            .WithSummary("Approve a validated import batch")
            .WithDescription("Body { reportHash, mappingVersion, triggerPolicyHash }: the values the approver saw. Only members of the configured batch approver team, for a batch that team owns; an unknown batch, one the caller cannot read and one the caller may not approve are the same 404 ONBOARDING_BATCH_NOT_FOUND, and any other failed check is 403 ONBOARDING_CAPABILITY_REQUIRED. The batch must be Validated (409 ONBOARDING_BATCH_WRONG_STATE), and hold exactly these values with its staged validation report unchanged and stating the batch's fallback team, or that it has none (409 ONBOARDING_BATCH_CHANGED). With a fallback team the report states at least one enabled person in it (409 ONBOARDING_FALLBACK_TEAM_WITHOUT_PEOPLE). A batch whose creator is not known is refused (409 ONBOARDING_STAGER_UNKNOWN). With four-eyes on, an approver who created, staged or validated the batch, wrote its policy request, or chose or cleared its fallback team, is refused (403 ONBOARDING_FOUR_EYES_REQUIRED) and any other unknown person refuses (409 ONBOARDING_STAGER_UNKNOWN). On success the report is stored under the batch, one Decision Record states the approval and the batch is Approved; a repeat by the same approver with the same values returns 200 and writes nothing. A batch whose fallback team cannot be read, as in an environment without its columns, is 503 ONBOARDING_APPROVAL_UNAVAILABLE and nothing is written.")
            .Produces<OnboardingBatchApprovalDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Task 048: create a batch (no batch exists yet, so the capability is membership of the configured approver team).
        group.MapPost("/batches", CreateBatchAsync)
            .AddImportBatchAuthorizationFilter(OnboardingCapability.OperateBatch)
            .WithName("AdminOnboardingBatchCreate")
            .WithSummary("Create a Draft import batch")
            .WithDescription("Body { name, customerId, sourceSystem, kind (Pre-load, Main or Delta), cutoverDate (yyyy-MM-dd), triggerPolicyRequest }. Only members of the configured batch approver team (403 ONBOARDING_CAPABILITY_REQUIRED otherwise). The batch is owned by that team and records the caller as the person who asked; its id is customer id + name, so a repeat with the same fields returns 200 and writes nothing, and one with other fields is 409 ONBOARDING_BATCH_EXISTS. Correction is refused (400 ONBOARDING_BATCH_KIND_INVALID). No usable approver team: 409 ONBOARDING_OWNER_UNRESOLVED; the team lacks the approver role: 503 ONBOARDING_APPROVER_ROLE_MISSING.")
            .Produces<OnboardingBatchDto>(StatusCodes.Status201Created)
            .Produces<OnboardingBatchDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Task 048: the operator's trigger policy request (D-ON-21/23); the job expands and validates it at validate.
        group.MapPut("/batches/{batchId:guid}/trigger-policy", SetTriggerPolicyRequestAsync)
            .AddImportBatchAuthorizationFilter(OnboardingCapability.OperateBatch, "batchId")
            .WithName("AdminOnboardingBatchTriggerPolicy")
            .WithSummary("Set an import batch's trigger policy request")
            .WithDescription("Body { preset: initial-import | delta | custom, recordCutoff (yyyy-MM-dd, initial-import only), document (custom only) }. Structure only: column names are checked by the job at validate. Only members of the batch's owner team; an unknown batch and one the caller may not operate are the same 404 ONBOARDING_BATCH_NOT_FOUND. The request replaces the stored one whole. While Draft only the batch's creator may change it (409 ONBOARDING_POLICY_CHANGE_CREATOR_ONLY otherwise); the caller is recorded as the request's author (create and every change), whom four-eyes bars from approving. Validated and later is 409 ONBOARDING_BATCH_WRONG_STATE (re-stage first). A request equal to the stored one writes nothing.")
            .Produces<OnboardingTriggerPolicyRequestDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // Task 035: the team that owns the rows of the load nothing else gives an owner. Component justification (CLAUDE.md §11):
        // Existing - the trigger policy route, whose shape it copies. Extension - that one replaces another value, under another status rule.
        // Cost of doing nothing - no person can choose the team, and such a row is refused.
        group.MapPut("/batches/{batchId:guid}/fallback-team", SetFallbackTeamAsync)
            .AddImportBatchAuthorizationFilter(OnboardingCapability.OperateBatch, "batchId")
            .WithName("AdminOnboardingBatchFallbackTeam")
            .WithSummary("Choose or clear an import batch's fallback team")
            .WithDescription("Body { teamId }: a team's id, or null to have none; the member is required. The team owns the rows of the load that name no record and have no creator who may own them. Only members of the batch's owner team; an unknown batch and one the caller may not operate are the same 404 ONBOARDING_BATCH_NOT_FOUND. Only while the batch is Staged (409 ONBOARDING_BATCH_WRONG_STATE). The team is a non-default Owner team in the customer's business units that may own such rows (409 ONBOARDING_FALLBACK_TEAM_NOT_ALLOWED). The caller is recorded as the person who chose or cleared it, whom four-eyes bars from approving. The choice the batch already holds writes nothing. The answer states the team's name and how many enabled people are in it (null when not known). A batch or a team that cannot be read, as in an environment without the columns, is 503 ONBOARDING_FALLBACK_TEAM_UNAVAILABLE and nothing is written.")
            .Produces<OnboardingFallbackTeamDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return app;
    }

    private static async Task<IResult> CreateBatchAsync(HttpContext http, OnboardingBatchCreateService batches, CancellationToken cancellationToken)
    {
        // The person recorded is the caller the filter resolved from their own token; nothing in the body names a person.
        if (ImportBatchAuthorizationFilter.DecisionOf(http) is not { IsGranted: true, SystemUserId: { } caller })
        {
            return ImportBatchAuthorizationFilter.Refusal(http);
        }

        using var document = await ReadJsonAsync(http, cancellationToken).ConfigureAwait(false);
        if (document is null)
        {
            return InvalidRequest(http, OnboardingBatchRequests.InvalidRequestCode, "body");
        }

        var (input, refusal) = OnboardingBatchRequests.ParseCreate(document.RootElement);
        if (input is null)
        {
            return InvalidRequest(http, refusal!.Code, refusal.Field);
        }

        var result = await batches.CreateAsync(input, caller, cancellationToken).ConfigureAwait(false);
        return result.Outcome switch
        {
            OnboardingBatchCreateOutcome.Created => Results.Json(
                new OnboardingBatchDto(result.BatchId, StatusName(result.Status), Created: true), statusCode: StatusCodes.Status201Created),
            OnboardingBatchCreateOutcome.Existing => Results.Ok(new OnboardingBatchDto(result.BatchId, StatusName(result.Status), Created: false)),
            OnboardingBatchCreateOutcome.Conflict => Problem(http, StatusCodes.Status409Conflict, "Conflict", BatchExistsCode,
                "A batch with this customer id and name exists with other fields."),
            OnboardingBatchCreateOutcome.OwnerUnresolved => Problem(http, StatusCodes.Status409Conflict, "Conflict", OwnerUnresolvedCode,
                "The batch approver team cannot be resolved, so no batch can be owned; an administrator fixes the setting."),
            _ => Problem(http, StatusCodes.Status503ServiceUnavailable, "Service Unavailable", ApproverRoleMissingCode,
                "The batch approver team cannot own batches: it lacks the Spaarke Onboarding Approver role. An administrator fixes the team."),
        };
    }

    private static async Task<IResult> SetTriggerPolicyRequestAsync(
        Guid batchId, HttpContext http, OnboardingBatchCreateService batches, CancellationToken cancellationToken)
    {
        if (ImportBatchAuthorizationFilter.DecisionOf(http) is not { IsGranted: true, SystemUserId: { } caller })
        {
            return ImportBatchAuthorizationFilter.Refusal(http);
        }

        using var document = await ReadJsonAsync(http, cancellationToken).ConfigureAwait(false);
        if (document is null)
        {
            return InvalidRequest(http, OnboardingBatchRequests.InvalidRequestCode, "body");
        }

        var (request, refusal) = OnboardingBatchRequests.ParsePolicyRequest(document.RootElement);
        if (request is null)
        {
            return InvalidRequest(http, refusal!.Code, refusal.Field);
        }

        var result = await batches.SetTriggerPolicyRequestAsync(batchId, request, caller, cancellationToken).ConfigureAwait(false);
        return result.Outcome switch
        {
            OnboardingPolicyRequestOutcome.Stored or OnboardingPolicyRequestOutcome.Unchanged => Results.Ok(new OnboardingTriggerPolicyRequestDto(
                batchId, StatusName(result.Status), Changed: result.Outcome == OnboardingPolicyRequestOutcome.Stored)),
            OnboardingPolicyRequestOutcome.NotFound => ImportBatchAuthorizationFilter.BatchNotFound(http),
            OnboardingPolicyRequestOutcome.Changed => Problem(http, StatusCodes.Status409Conflict, "Conflict", ImportBatchStore.ChangedCode,
                "The batch changed while the request was being stored; read it again and retry."),
            OnboardingPolicyRequestOutcome.CreatorOnly => Problem(http, StatusCodes.Status409Conflict, "Conflict", PolicyChangeCreatorOnlyCode,
                "While the batch is Draft, only the person who created it can change its trigger policy request; stage it first."),
            _ => Problem(http, StatusCodes.Status409Conflict, "Conflict", ImportBatchStateMachine.WrongStateCode,
                "The trigger policy request can be changed only while the batch is Draft or Staged; re-stage a Validated batch first."),
        };
    }

    private static async Task<IResult> SetFallbackTeamAsync(
        Guid batchId, HttpContext http, OnboardingBatchCreateService batches, CancellationToken cancellationToken)
    {
        // The person recorded is the caller the filter resolved from their own token; nothing in the body names a person.
        if (ImportBatchAuthorizationFilter.DecisionOf(http) is not { IsGranted: true, SystemUserId: { } caller })
        {
            return ImportBatchAuthorizationFilter.Refusal(http);
        }

        using var document = await ReadJsonAsync(http, cancellationToken).ConfigureAwait(false);
        if (document is null)
        {
            return InvalidRequest(http, OnboardingBatchRequests.InvalidRequestCode, "body");
        }

        var (teamId, refusal) = OnboardingBatchRequests.ParseFallbackTeam(document.RootElement);
        if (refusal is not null)
        {
            return InvalidRequest(http, refusal.Code, refusal.Field);
        }

        var result = await batches.SetFallbackTeamAsync(batchId, teamId, caller, cancellationToken).ConfigureAwait(false);
        return result.Outcome switch
        {
            OnboardingFallbackTeamOutcome.Stored or OnboardingFallbackTeamOutcome.Unchanged => Results.Ok(new OnboardingFallbackTeamDto(
                batchId, StatusName(result.Status), Changed: result.Outcome == OnboardingFallbackTeamOutcome.Stored,
                result.TeamId, result.TeamName, result.EnabledPeople)),
            OnboardingFallbackTeamOutcome.NotFound => ImportBatchAuthorizationFilter.BatchNotFound(http),
            OnboardingFallbackTeamOutcome.Changed => Problem(http, StatusCodes.Status409Conflict, "Conflict", ImportBatchStore.ChangedCode,
                "The batch changed while the fallback team was being stored; read it again and retry."),
            OnboardingFallbackTeamOutcome.WrongState => Problem(http, StatusCodes.Status409Conflict, "Conflict", ImportBatchStateMachine.WrongStateCode,
                "The fallback team can be changed only while the batch is Staged; re-stage a Validated batch first."),
            OnboardingFallbackTeamOutcome.TeamNotAllowed => Problem(http, StatusCodes.Status409Conflict, "Conflict", FallbackTeamNotAllowedCode,
                "The team cannot be a fallback team; choose another Owner team of the customer's business units."),
            _ => Problem(http, StatusCodes.Status503ServiceUnavailable, "Service Unavailable", FallbackTeamUnavailableCode,
                "The batch or the team could not be read, so nothing was stored; try again later."),
        };
    }

    /// <summary>The chosen team may not own the rows of a load (409; nothing written). The answer does not say which rule refused it.</summary>
    public const string FallbackTeamNotAllowedCode = "ONBOARDING_FALLBACK_TEAM_NOT_ALLOWED";

    /// <summary>The batch or the team could not be read, or the check of the team could not finish (503; nothing written).</summary>
    public const string FallbackTeamUnavailableCode = "ONBOARDING_FALLBACK_TEAM_UNAVAILABLE";

    /// <summary>A repeat of a create with other fields (409).</summary>
    public const string BatchExistsCode = "ONBOARDING_BATCH_EXISTS";

    /// <summary>A Draft batch's trigger policy request changed by someone other than its creator (409; nothing written; uac-r2 F1(B) condition 5, kept under F1(A)).</summary>
    public const string PolicyChangeCreatorOnlyCode = "ONBOARDING_POLICY_CHANGE_CREATOR_ONLY";

    /// <summary>No usable approver team owns the batch (409; nothing written).</summary>
    public const string OwnerUnresolvedCode = "ONBOARDING_OWNER_UNRESOLVED";

    /// <summary>Dataverse refuses the approver team as owner: it lacks the approver role (503; nothing written).</summary>
    public const string ApproverRoleMissingCode = "ONBOARDING_APPROVER_ROLE_MISSING";

    private static string StatusName(ImportBatchStatus? status) => status?.ToString() ?? "Unknown";

    /// <summary>A 400 naming the field, never echoing a value (ADR-019).</summary>
    private static IResult InvalidRequest(HttpContext http, string code, string field) =>
        Problem(http, StatusCodes.Status400BadRequest, "Invalid Request", code, $"The request's {field} is missing or not valid.");

    /// <summary>The body as a JSON document, or null when it is not JSON or cannot be read (every such body is this route's 400).</summary>
    private static async Task<JsonDocument?> ReadJsonAsync(HttpContext http, CancellationToken ct)
    {
        if (!http.Request.HasJsonContentType())
        {
            return null;
        }

        try
        {
            return await JsonDocument.ParseAsync(http.Request.Body, new JsonDocumentOptions { AllowTrailingCommas = false, MaxDepth = 32 }, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or BadHttpRequestException)
        {
            return null;
        }
    }

    private static async Task<IResult> ApproveBatchAsync(
        Guid batchId,
        HttpContext http,
        OnboardingApprovalService approvals,
        CancellationToken cancellationToken)
    {
        // The approver is the caller the filter resolved from their own token (036c item g); no person is read from the request.
        if (ImportBatchAuthorizationFilter.DecisionOf(http) is not { IsGranted: true, SystemUserId: { } approver })
        {
            return ImportBatchAuthorizationFilter.Refusal(http);
        }

        // The body is read here, not bound by the framework, and the route declares no Accepts metadata (which would let routing answer a
        // bare 415 first), so EVERY unreadable body (another content type, an unknown charset, malformed, a value of the wrong type such
        // as {"mappingVersion":"x"}) gets this route's own 400 with errorCode and correlationId (ADR-019; review passes 1 and 2).
        var request = await ReadBodyAsync(http, cancellationToken).ConfigureAwait(false);
        if (request is null
            || !IsHash(request.ReportHash) || !IsHash(request.TriggerPolicyHash)
            || request.MappingVersion is not { } mappingVersion || mappingVersion < 0)
        {
            return Problem(http, StatusCodes.Status400BadRequest, "Invalid Request", OnboardingApprovalService.InvalidRequestCode,
                "reportHash and triggerPolicyHash must be hexadecimal hashes and mappingVersion a whole number of 0 or more.");
        }

        var result = await approvals.ApproveAsync(
                batchId, new OnboardingApprovalInput(request.ReportHash!.Trim(), mappingVersion, request.TriggerPolicyHash!.Trim()), approver,
                TokenHelper.ExtractBearerTokenOrNull(http), cancellationToken)
            .ConfigureAwait(false);

        return result.Outcome switch
        {
            OnboardingApprovalOutcome.Approved or OnboardingApprovalOutcome.AlreadyApproved => Results.Ok(new OnboardingBatchApprovalDto(
                batchId, "Approved", result.DecisionRecordId, result.ReportFileId, result.Outcome == OnboardingApprovalOutcome.AlreadyApproved)),
            OnboardingApprovalOutcome.NotFound => Problem(http, StatusCodes.Status404NotFound, "Not Found", ImportBatchStore.NotFoundCode,
                "No import batch with that id exists."),
            OnboardingApprovalOutcome.WrongState => Problem(http, StatusCodes.Status409Conflict, "Conflict", ImportBatchStateMachine.WrongStateCode, result.Detail),
            OnboardingApprovalOutcome.Changed => Problem(http, StatusCodes.Status409Conflict, "Conflict", ImportBatchStore.ChangedCode, result.Detail),
            OnboardingApprovalOutcome.StagerUnknown => Problem(http, StatusCodes.Status409Conflict, "Conflict", OnboardingApprovalService.StagerUnknownCode, result.Detail),
            OnboardingApprovalOutcome.FourEyesRequired => Problem(http, StatusCodes.Status403Forbidden, "Forbidden", OnboardingApprovalService.FourEyesRequiredCode, result.Detail),
            OnboardingApprovalOutcome.FallbackTeamWithoutPeople => Problem(http, StatusCodes.Status409Conflict, "Conflict", OnboardingApprovalService.FallbackTeamWithoutPeopleCode, result.Detail),
            _ => Problem(http, StatusCodes.Status503ServiceUnavailable, "Service Unavailable", OnboardingApprovalService.UnavailableCode, result.Detail),
        };
    }

    /// <summary>The approve body, or null when it is not JSON, is malformed, or holds a value of the wrong type.</summary>
    private static async Task<OnboardingApproveBatchRequest?> ReadBodyAsync(HttpContext http, CancellationToken ct)
    {
        if (!http.Request.HasJsonContentType())
        {
            return null;
        }

        try
        {
            return await http.Request.ReadFromJsonAsync<OnboardingApproveBatchRequest>(ct).ConfigureAwait(false);
        }
        // As IntakeRunsAdminEndpoints: a malformed body, an unknown charset (InvalidOperationException) and an unreadable or oversized body
        // (BadHttpRequestException) are all this route's 400, never the global 500 (review pass 2, finding 1).
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or BadHttpRequestException)
        {
            return null;
        }
    }

    private static bool IsHash(string? value) =>
        value?.Trim() is { Length: > 0 and <= MaxHashLength } text && text.All(char.IsAsciiHexDigit);

    private static IResult Problem(HttpContext http, int status, string title, string code, string detail) =>
        Results.Problem(title: title, detail: detail, statusCode: status, extensions: new Dictionary<string, object?>
        {
            ["errorCode"] = code,
            ["correlationId"] = http.TraceIdentifier,
        });
}
