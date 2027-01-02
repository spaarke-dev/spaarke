using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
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

/// <summary>The match confirmation request (task 034).</summary>
/// <param name="File">The file the pairs were shown from (<see cref="MatchPairsPage.File"/>).</param>
/// <param name="Pairs">1 to <see cref="MatchConfirmationService.MaxPairsPerCall"/> pairs, each once.</param>
public sealed record OnboardingMatchConfirmationsRequest(
    [property: JsonPropertyName("file")] string? File, [property: JsonPropertyName("pairs")] IReadOnlyList<OnboardingMatchToConfirm?>? Pairs);

/// <summary>One pair of an <see cref="OnboardingMatchConfirmationsRequest"/>.</summary>
/// <param name="PairId">The pair.</param>
/// <param name="ShownHash">The hash it was shown with (<see cref="MatchShownPair.ShownHash"/>).</param>
public sealed record OnboardingMatchToConfirm(
    [property: JsonPropertyName("pairId")] Guid PairId, [property: JsonPropertyName("shownHash")] string? ShownHash);

/// <summary>The match confirmation response (task 034).</summary>
/// <param name="BatchId">The batch.</param>
/// <param name="Pairs">One answer per pair asked, in that order.</param>
public sealed record OnboardingMatchConfirmationsDto(Guid BatchId, IReadOnlyList<MatchConfirmed> Pairs);

/// <summary>The stage start request (task 042); an empty body is the same as false.</summary>
/// <param name="VoidApproval">The caller knows that the start voids the batch's approval.</param>
public sealed record OnboardingStageStartRequest([property: JsonPropertyName("voidApproval")] bool VoidApproval = false);

/// <summary>The stage start response (task 042).</summary>
/// <param name="BatchId">The batch.</param>
/// <param name="Stage">The stage.</param>
/// <param name="RunId">The run that records it.</param>
/// <param name="ExecutionName">The execution's name in Azure; null when it is not known.</param>
/// <param name="StartConfirmed">False when it is not known whether the job started.</param>
public sealed record OnboardingStageStartDto(Guid BatchId, string Stage, Guid RunId, string? ExecutionName, bool StartConfirmed);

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
            .WithDescription("Body { reportHash, mappingVersion, triggerPolicyHash }: the values the approver saw. Only members of the configured batch approver team, for a batch that team owns; an unknown batch, one the caller cannot read and one the caller may not approve are the same 404 ONBOARDING_BATCH_NOT_FOUND, and any other failed check is 403 ONBOARDING_CAPABILITY_REQUIRED. The batch must be Validated (409 ONBOARDING_BATCH_WRONG_STATE), have no run that is waiting or running (409 ONBOARDING_STAGE_ALREADY_RUNNING) or that failed as the last extract, map or validate (409 ONBOARDING_LAST_STAGE_RUN_FAILED), and runs that are clear (409 ONBOARDING_STAGE_RUNS_UNCLEAR), and hold exactly these values with its staged validation report unchanged and stating the batch's fallback team, or that it has none (409 ONBOARDING_BATCH_CHANGED). With a fallback team the report states at least one enabled person in it (409 ONBOARDING_FALLBACK_TEAM_WITHOUT_PEOPLE). A batch whose creator is not known is refused (409 ONBOARDING_STAGER_UNKNOWN). With four-eyes on, an approver who created, staged or validated the batch, wrote its policy request, or chose or cleared its fallback team, is refused (403 ONBOARDING_FOUR_EYES_REQUIRED) and any other unknown person refuses (409 ONBOARDING_STAGER_UNKNOWN). On success the report is stored under the batch, one Decision Record states the approval and the batch is Approved; a repeat by the same approver with the same values returns 200 and writes nothing. A batch whose fallback team cannot be read, as in an environment without its columns, is 503 ONBOARDING_APPROVAL_UNAVAILABLE and nothing is written.")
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

        // Task 034: a person looks at the matches of the last validation and confirms them. Component justification (CLAUDE.md §11): Existing - the
        // approve route. Extension - it judges a Validated batch as a whole and shows no row. Cost of doing nothing - a batch with a match that a
        // person must judge can never be validated.
        group.MapGet("/batches/{batchId:guid}/match-pairs", ListMatchPairsAsync)
            .AddImportBatchAuthorizationFilter(OnboardingCapability.ApproveBatch, "batchId")
            .WithName("AdminOnboardingBatchMatchPairs")
            .WithSummary("Show the matches of an import batch that a person has to confirm")
            .WithDescription("Query skip (0 or more; default 0): 50 pairs at a time, from the batch's last validation. Only members of the configured batch approver team, for a batch that team owns and the caller can read; every other batch is the same 404 ONBOARDING_BATCH_NOT_FOUND. Only while the batch is Staged (409 ONBOARDING_BATCH_WRONG_STATE), and only when its last validation is about its last map run (409 ONBOARDING_MATCH_PAIRS_CHANGED). A run that is waiting or running, a last extract or map that failed, and runs that are not clear are 409 too (ONBOARDING_STAGE_ALREADY_RUNNING, ONBOARDING_LAST_STAGE_RUN_FAILED, ONBOARDING_STAGE_RUNS_UNCLEAR). A record is shown as the caller can read it: a value they cannot read is marked so. A pair without shownHash cannot be confirmed by the caller; code says why.")
            .Produces<MatchPairsPage>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/batches/{batchId:guid}/match-confirmations", ConfirmMatchesAsync)
            .AddImportBatchAuthorizationFilter(OnboardingCapability.ApproveBatch, "batchId")
            .WithMetadata(new RequestSizeLimitAttribute(MaxMatchConfirmationsBytes))
            .WithName("AdminOnboardingBatchMatchConfirmations")
            .WithSummary("Confirm matches of an import batch")
            .WithDescription("Body { file, pairs: [{ pairId, shownHash }] }: 1 to 50 pairs with the hashes the match-pairs route gave. Authorized as that route is, with the same 404 and 409 answers. Whoever created or staged the batch, or started one of its stages, cannot confirm (403 ONBOARDING_FOUR_EYES_REQUIRED), and nobody can while one of them is not known (409 ONBOARDING_STAGER_UNKNOWN). Each pair is answered on its own: confirmed, or a code. Each confirmation is one Decision Record; a repeat writes nothing.")
            .Produces<OnboardingMatchConfirmationsDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Task 042: a person sees where the last extract found the source unreadable. Component justification (CLAUDE.md §11): Existing - the
        // match-pairs route, whose shape it copies. Extension - that one is about the rows of a Staged batch, and a refused extract staged none.
        // Cost of doing nothing - only somebody with access to the storage account can tell which file the job could not read.
        group.MapGet("/batches/{batchId:guid}/extract-refusal", GetExtractRefusalAsync)
            .AddImportBatchAuthorizationFilter(OnboardingCapability.ApproveBatch, "batchId")
            .WithName("AdminOnboardingBatchExtractRefusal")
            .WithSummary("Show where the last extract of an import batch found its source unreadable")
            .WithDescription("Names of files, sets, options and columns, and positions of columns; no value. Only members of the configured batch approver team, for a batch that team owns and the caller can read; every other batch is the same 404 ONBOARDING_BATCH_NOT_FOUND. 404 ONBOARDING_REPORT_NOT_STORED: no such report is stored for the batch's last extract. 503 ONBOARDING_REPORT_UNAVAILABLE: it could not be read.")
            .Produces<OnboardingExtractRefusal>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Task 042: a person sees the report they are asked to approve, or why the batch cannot be. Component justification (CLAUDE.md §11):
        // Existing - the approve route, which takes the report's hash. Extension - it changes the batch and shows nothing. Cost of doing nothing -
        // the approver names the hash of a report that they cannot look at.
        group.MapGet("/batches/{batchId:guid}/validation-report", GetValidationReportAsync)
            .AddImportBatchAuthorizationFilter(OnboardingCapability.ApproveBatch, "batchId")
            .WithName("AdminOnboardingBatchValidationReport")
            .WithSummary("Show the validation report of an import batch")
            .WithDescription("The report of the batch's last validation with reportHash, mappingVersion and triggerPolicyHash, the values an approval names. leftOut names what the report states and the answer does not show. canBeApproved is false when the report blocks and absent otherwise. Authorized as the extract-refusal route is, with the same 404s. 409 ONBOARDING_BATCH_CHANGED: the stored report is not the batch's. 409 ONBOARDING_LAST_STAGE_RUN_FAILED, ONBOARDING_STAGE_ALREADY_RUNNING and ONBOARDING_STAGE_RUNS_UNCLEAR as on an approval. 503 ONBOARDING_REPORT_UNAVAILABLE: it could not be read.")
            .Produces<OnboardingValidationReport>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Task 042: a person starts a stage. Component justification (CLAUDE.md §11): Existing - the trigger policy route, whose shape it copies.
        // Extension - that one stores a value and starts nothing. Cost of doing nothing - a stage started from Azure names no person.
        group.MapPost("/batches/{batchId:guid}/stages/{stage}/start", StartStageAsync)
            .AddImportBatchAuthorizationFilter(OnboardingCapability.OperateBatch, "batchId")
            .WithMetadata(new RequestSizeLimitAttribute(MaxStageStartBytes))
            .WithName("AdminOnboardingBatchStageStart")
            .WithSummary("Start a stage of an import batch")
            .WithDescription("Stage: extract, profile, map or validate (400 ONBOARDING_INVALID_REQUEST otherwise). Body: empty, or { voidApproval }. Only members of the batch's owner team; an unknown batch and one the caller may not operate are the same 404 ONBOARDING_BATCH_NOT_FOUND. Every start leaves the batch Staged, records the caller as its stager and clears its last validation and any approval; an Approved batch takes extract only, with voidApproval true (409 ONBOARDING_APPROVAL_WOULD_BE_VOIDED). A stage the status does not allow is 409 ONBOARDING_BATCH_WRONG_STATE; an open run of any stage 409 ONBOARDING_STAGE_ALREADY_RUNNING; runs that are not clear, or too many, 409 ONBOARDING_STAGE_RUNS_UNCLEAR; a batch that changed meanwhile 409 ONBOARDING_BATCH_CHANGED (read it again); no team that would own the run 409 ONBOARDING_OWNER_UNRESOLVED; a rollback role that is held, or not known not to be, 409 ONBOARDING_ROLLBACK_ROLE_HELD. 202 names the run; startConfirmed false says that it is not known whether the job started, and nothing is started again by itself. A start that was not accepted is 502 ONBOARDING_STAGE_START_FAILED: the batch is then Staged and its validation is gone. An environment without the job, or a read or write that failed, is 503.")
            .Produces<OnboardingStageStartDto>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return app;
    }

    /// <summary>A run of the batch is open (409; nothing written).</summary>
    public const string StageAlreadyRunningCode = OnboardingStageStartService.AlreadyRunningCode;

    /// <summary>The start would void an approval and the request does not say that it may (409; nothing written).</summary>
    public const string ApprovalWouldBeVoidedCode = "ONBOARDING_APPROVAL_WOULD_BE_VOIDED";

    /// <summary>This environment has no onboarding job (503; nothing written).</summary>
    public const string JobNotConfiguredCode = "ONBOARDING_JOB_NOT_CONFIGURED";

    /// <summary>Something that the start needs could not be read or written (503).</summary>
    public const string StageStartUnavailableCode = "ONBOARDING_STAGE_START_UNAVAILABLE";

    private const int MaxStageStartBytes = 4 * 1024;

    private static async Task<IResult> StartStageAsync(
        Guid batchId, string stage, HttpContext http, OnboardingStageStartService starts, CancellationToken cancellationToken)
    {
        // The person recorded is the caller the filter resolved from their own token; nothing in the request names a person.
        if (ImportBatchAuthorizationFilter.DecisionOf(http) is not { IsGranted: true, SystemUserId: not null } caller)
        {
            return ImportBatchAuthorizationFilter.Refusal(http);
        }

        if (await ReadVoidApprovalAsync(http, cancellationToken).ConfigureAwait(false) is not { } voidApproval)
        {
            return InvalidRequest(http, OnboardingBatchRequests.InvalidRequestCode, "body");
        }

        var result = await starts.StartAsync(batchId, stage, voidApproval, caller, cancellationToken).ConfigureAwait(false);
        return result.Outcome switch
        {
            OnboardingStageStartOutcome.Accepted => Results.Json(
                new OnboardingStageStartDto(batchId, stage, result.RunId!.Value, result.ExecutionName, result.IsConfirmed), statusCode: StatusCodes.Status202Accepted),
            OnboardingStageStartOutcome.UnknownStage => InvalidRequest(http, OnboardingBatchRequests.InvalidRequestCode, "stage"),
            OnboardingStageStartOutcome.NotFound => ImportBatchAuthorizationFilter.BatchNotFound(http),
            OnboardingStageStartOutcome.WrongState => Conflict(ImportBatchStateMachine.WrongStateCode, "The batch's status does not allow this stage."),
            OnboardingStageStartOutcome.ApprovalWouldBeVoided => Conflict(ApprovalWouldBeVoidedCode,
                "The batch is approved. A new extract voids the approval; the request has to say so."),
            OnboardingStageStartOutcome.AlreadyRunning => Conflict(StageAlreadyRunningCode, "A stage of the batch is waiting to start, or running."),
            OnboardingStageStartOutcome.RunsUnclear => Conflict(ImportBatchStageRuns.RunsUnclearCode,
                "The batch's stage runs are not clear, or there are too many of them, so no stage can be started."),
            OnboardingStageStartOutcome.OwnerUnresolved => Conflict(OwnerUnresolvedCode,
                "The batch approver team cannot be resolved, so no run can be owned; an administrator fixes the setting."),
            OnboardingStageStartOutcome.Changed => Conflict(ImportBatchStore.ChangedCode, "The batch changed while the stage was being started; read it again."),
            OnboardingStageStartOutcome.RollbackRoleHeld => Conflict(RollbackRole.HeldCode,
                "The migration user holds the rollback role, or that could not be told; no stage is started meanwhile."),
            OnboardingStageStartOutcome.StartFailed => Problem(http, StatusCodes.Status502BadGateway, "Bad Gateway", ImportBatchStageRuns.StartFailedCode,
                "The start of the stage was not accepted and its run is closed. The batch is Staged and its last validation is gone; read it again before the stage is started again."),
            OnboardingStageStartOutcome.NotConfigured => Problem(http, StatusCodes.Status503ServiceUnavailable, "Service Unavailable", JobNotConfiguredCode,
                "This environment has no onboarding job, so no stage can be started."),
            _ => Problem(http, StatusCodes.Status503ServiceUnavailable, "Service Unavailable", StageStartUnavailableCode,
                "The stage was not started, because the batch or its runs could not be read or written. Read the batch again and try later."),
        };

        IResult Conflict(string code, string detail) => Problem(http, StatusCodes.Status409Conflict, "Conflict", code, detail);
    }

    /// <summary>What the body says about the approval: false for an empty body; null for a body that is anything but <c>{ voidApproval }</c>.</summary>
    private static async Task<bool?> ReadVoidApprovalAsync(HttpContext http, CancellationToken ct)
    {
        try
        {
            using var text = new MemoryStream();
            await http.Request.Body.CopyToAsync(text, ct).ConfigureAwait(false);
            if (text.Length == 0)
            {
                return false;
            }

            return http.Request.HasJsonContentType()
                ? JsonSerializer.Deserialize<OnboardingStageStartRequest>(text.ToArray(), StrictJson)?.VoidApproval : null;
        }
        catch (Exception ex) when (ex is JsonException or BadHttpRequestException)
        {
            return null;
        }
    }

    /// <summary>The request about matches is not valid (400).</summary>
    public const string MatchInvalidRequestCode = "ONBOARDING_MATCH_INVALID_REQUEST";

    /// <summary>The batch's last validation left no pairs for its last map run, or not those that the request names (409).</summary>
    public const string MatchPairsChangedCode = "ONBOARDING_MATCH_PAIRS_CHANGED";

    /// <summary>Something that the call needs could not be read (503).</summary>
    public const string MatchUnavailableCode = "ONBOARDING_MATCH_UNAVAILABLE";

    private const int MaxMatchConfirmationsBytes = 64 * 1024;

    private static readonly JsonSerializerOptions StrictJson = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        MaxDepth = 8,
    };

    /// <summary>The batch has no such report now (404).</summary>
    public const string ReportNotStoredCode = "ONBOARDING_REPORT_NOT_STORED";

    /// <summary>A report could not be read (503).</summary>
    public const string ReportUnavailableCode = "ONBOARDING_REPORT_UNAVAILABLE";

    private static async Task<IResult> GetExtractRefusalAsync(
        Guid batchId, HttpContext http, OnboardingReportService reports, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (ImportBatchAuthorizationFilter.DecisionOf(http) is not { IsGranted: true, SystemUserId: { } caller })
        {
            return ImportBatchAuthorizationFilter.Refusal(http);
        }

        var (outcome, refusal) = await reports.ReadExtractRefusalAsync(
            batchId, caller, http.User, TokenHelper.ExtractBearerTokenOrNull(http), cancellationToken).ConfigureAwait(false);
        return refusal is not null ? Results.Ok(refusal) : ReportRefusal(http, outcome,
            "No report on an unreadable source is stored for the batch's last extract. Its run states how it ended; writing the report may have failed.");
    }

    private static async Task<IResult> GetValidationReportAsync(
        Guid batchId, HttpContext http, OnboardingReportService reports, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (ImportBatchAuthorizationFilter.DecisionOf(http) is not { IsGranted: true, SystemUserId: { } caller })
        {
            return ImportBatchAuthorizationFilter.Refusal(http);
        }

        var (outcome, report) = await reports.ReadValidationReportAsync(
            batchId, caller, http.User, TokenHelper.ExtractBearerTokenOrNull(http), cancellationToken).ConfigureAwait(false);
        return report is not null ? Results.Ok(report) : ReportRefusal(http, outcome,
            "No validation report can be shown for the batch as it is now. The run of its last validation states how it ended.");
    }

    private static IResult ReportRefusal(HttpContext http, OnboardingReportOutcome outcome, string noReport) => outcome switch
    {
        OnboardingReportOutcome.NotFound => ImportBatchAuthorizationFilter.BatchNotFound(http),
        OnboardingReportOutcome.NoReport => Problem(http, StatusCodes.Status404NotFound, "Not Found", ReportNotStoredCode, noReport),
        OnboardingReportOutcome.Changed => Problem(http, StatusCodes.Status409Conflict, "Conflict", ImportBatchStore.ChangedCode,
            "The stored report is not the one of the batch's last validation; validate the batch again."),
        OnboardingReportOutcome.LastRunFailed => Problem(http, StatusCodes.Status409Conflict, "Conflict", ImportBatchStageRuns.LastRunFailedCode,
            "The batch's last extract, map or validate run failed or was closed; start that stage again."),
        OnboardingReportOutcome.RunOpen => Problem(http, StatusCodes.Status409Conflict, "Conflict", StageAlreadyRunningCode,
            "A stage of the batch is waiting to start, or running; look at its report when that has ended."),
        OnboardingReportOutcome.RunsUnclear => Problem(http, StatusCodes.Status409Conflict, "Conflict", ImportBatchStageRuns.RunsUnclearCode,
            "The batch's stage runs are not clear, or there are too many of them, so its last validation cannot be told."),
        _ => Problem(http, StatusCodes.Status503ServiceUnavailable, "Service Unavailable", ReportUnavailableCode,
            "The report could not be read. Try again later."),
    };

    private static async Task<IResult> ListMatchPairsAsync(
        Guid batchId, HttpContext http, MatchConfirmationService matches, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (ImportBatchAuthorizationFilter.DecisionOf(http) is not { IsGranted: true, SystemUserId: { } caller })
        {
            return ImportBatchAuthorizationFilter.Refusal(http);
        }

        // Read here, not bound by the framework, so that a value that is no number gets this route's own 400.
        var stated = http.Request.Query["skip"];
        int? skip = stated.Count switch
        {
            0 => 0,
            1 when int.TryParse(stated[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) => number,
            _ => null,
        };
        var (outcome, page) = await matches.ListAsync(batchId, skip, caller, http.User, TokenHelper.ExtractBearerTokenOrNull(http), cancellationToken)
            .ConfigureAwait(false);
        return page is null ? MatchRefusal(http, outcome, "skip") : Results.Ok(page);
    }

    private static async Task<IResult> ConfirmMatchesAsync(
        Guid batchId, HttpContext http, MatchConfirmationService matches, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        // The person recorded is the caller the filter resolved from their own token; nothing in the body names a person.
        if (ImportBatchAuthorizationFilter.DecisionOf(http) is not { IsGranted: true, SystemUserId: { } caller })
        {
            return ImportBatchAuthorizationFilter.Refusal(http);
        }

        var request = await ReadConfirmationsAsync(http, cancellationToken).ConfigureAwait(false);
        var wrong = request is null ? "body"
            : !MatchPairs.IsHash(request.File) ? "file"
            : request.Pairs is not { Count: >= 1 and <= MatchConfirmationService.MaxPairsPerCall } pairs
                || pairs.Any(pair => pair is null || pair.PairId == Guid.Empty || !MatchPairs.IsHash(pair.ShownHash))
                || pairs.DistinctBy(pair => pair!.PairId).Count() != pairs.Count ? "pairs" : null;

        // The service says that a request is not whole, after it asked whether the caller may see the batch.
        var (outcome, confirmed) = await matches.ConfirmAsync(
                batchId, request?.File, wrong is null ? [.. request!.Pairs!.Select(pair => new MatchToConfirm(pair!.PairId, pair.ShownHash!))] : null, caller, http.User,
                TokenHelper.ExtractBearerTokenOrNull(http), cancellationToken)
            .ConfigureAwait(false);
        return confirmed is null ? MatchRefusal(http, outcome, wrong ?? "body") : Results.Ok(new OnboardingMatchConfirmationsDto(batchId, confirmed));
    }

    private static async Task<OnboardingMatchConfirmationsRequest?> ReadConfirmationsAsync(HttpContext http, CancellationToken ct)
    {
        if (!http.Request.HasJsonContentType())
        {
            return null;
        }

        try
        {
            return await http.Request.ReadFromJsonAsync<OnboardingMatchConfirmationsRequest>(StrictJson, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or BadHttpRequestException)
        {
            return null;
        }
    }

    private static IResult MatchRefusal(HttpContext http, MatchCallOutcome outcome, string field) => outcome switch
    {
        MatchCallOutcome.Invalid => InvalidRequest(http, MatchInvalidRequestCode, field),
        MatchCallOutcome.NotFound => ImportBatchAuthorizationFilter.BatchNotFound(http),
        MatchCallOutcome.WrongState => Problem(http, StatusCodes.Status409Conflict, "Conflict", ImportBatchStateMachine.WrongStateCode,
            "Matches can be looked at and confirmed only while the batch is Staged; re-stage a Validated batch first."),
        MatchCallOutcome.Changed => Problem(http, StatusCodes.Status409Conflict, "Conflict", MatchPairsChangedCode,
            "The batch has no matches of a validation of its last map run, or not those that were shown; validate it, or read them again."),
        MatchCallOutcome.LastRunFailed => Problem(http, StatusCodes.Status409Conflict, "Conflict", ImportBatchStageRuns.LastRunFailedCode,
            "The batch's last extract or map run failed or was closed; start that stage again before its matches are confirmed."),
        MatchCallOutcome.RunOpen => Problem(http, StatusCodes.Status409Conflict, "Conflict", StageAlreadyRunningCode,
            "A stage of the batch is waiting to start, or running; look at its matches when that has ended."),
        MatchCallOutcome.RunsUnclear => Problem(http, StatusCodes.Status409Conflict, "Conflict", ImportBatchStageRuns.RunsUnclearCode,
            "The batch's stage runs are not clear, or there are too many of them, so its matches cannot be confirmed."),
        MatchCallOutcome.StagerUnknown => Problem(http, StatusCodes.Status409Conflict, "Conflict", OnboardingApprovalService.StagerUnknownCode,
            "Who created or staged the batch is not known, so nobody can confirm its matches."),
        MatchCallOutcome.FourEyesRequired => Problem(http, StatusCodes.Status403Forbidden, "Forbidden", OnboardingApprovalService.FourEyesRequiredCode,
            "Someone who did not create or stage the batch, or start one of its stages, confirms its matches."),
        _ => Problem(http, StatusCodes.Status503ServiceUnavailable, "Service Unavailable", MatchUnavailableCode,
            "The batch's matches could not be read; nothing was recorded. Try again later."),
    };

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
            OnboardingApprovalOutcome.LastRunFailed or OnboardingApprovalOutcome.RunOpen or OnboardingApprovalOutcome.RunsUnclear =>
                Problem(http, StatusCodes.Status409Conflict, "Conflict", result.Code!, result.Detail),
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
