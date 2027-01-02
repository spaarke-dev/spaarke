using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Models.Jobs;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Api.Admin;

/// <summary>The logical names of the three intake dead-letter queues, as the admin routes take and return them.</summary>
public static class IntakeDlqQueues
{
    /// <summary>The BFF jobs queue: <c>IntakeRun</c> and <c>IntakeEngineTimeout</c> messages.</summary>
    public const string Jobs = "jobs";

    /// <summary>The engine request queue (<c>intake-engine-requests</c>): <c>IntakeEngineRun</c> messages, consumed by the engine job.</summary>
    public const string EngineRequests = "engine-requests";

    /// <summary>The engine completion queue (<c>intake-engine-completions</c>): <c>IntakeEngineCompleted</c> messages, consumed by the BFF.</summary>
    public const string EngineCompletions = "engine-completions";
}

/// <summary>One intake run in a list (task 023). Ids, stage and status names, codes, admin-attention text, times and counts only.</summary>
public sealed record IntakeRunSummaryDto(
    Guid RunId,
    Guid? RequestId,
    string Status,
    int StatusCode,
    string? CurrentStage,
    string? HarnessKey,
    string? CorrelationId,
    [property: JsonPropertyName("adminAttention")] IntakeAttentionDto? AdminAttention,
    DateTimeOffset? CreatedOn,
    DateTimeOffset? StartedOn,
    DateTimeOffset? CompletedOn,
    int RedriveCount,
    DateTimeOffset? LastRedriveOn);

/// <summary>Why a run needs an administrator: a closed code and the text the orchestrator wrote (ids and codes, never content).</summary>
public sealed record IntakeAttentionDto(string? Code, string? Message);

/// <summary>
/// The 200 body of the run list. <see cref="RequestsWithoutRun"/>, whatever the filters and the page are: the requests a person started from an
/// email (task 041) or, with no email id, from a stored document in Copilot (task 044) whose submit stopped before its run, oldest first, at
/// most 50; null when they could not be read. Accept the email's suggestion again (from Copilot: press Submit on the same card again; when
/// the card can no longer be used, open a new one), or deactivate the request: the suggestion can then be dismissed. Files that were already copied stay on the request.
/// </summary>
public sealed record IntakeRunListDto(
    IReadOnlyList<IntakeRunSummaryDto> Runs, int Page, int Top, bool HasMore, IReadOnlyList<IntakeRequestWithoutRun>? RequestsWithoutRun = null);

/// <summary>One of the ten stages of a run: completed when its result is stored, current when it is the stage the run shows.</summary>
public sealed record IntakeStageDto(string Name, bool Completed, bool Current);

/// <summary>A run held for an administrator: the stage, the closed code and when. <see cref="AwaitsDecision"/>: the Access Permission of the
/// documents is the reason, and only for such a hold may the run be finished without documents.</summary>
public sealed record IntakeHoldDto(string Stage, string Code, DateTimeOffset At, bool AwaitsDecision = false);

/// <summary>An administrator's decision to finish the run without documents: the Entra object id and when.</summary>
public sealed record IntakeWithoutDocumentsDto(string DecidedBy, DateTimeOffset DecidedOn);

/// <summary>The external step a run waits on.</summary>
public sealed record IntakeAwaitingDto(string Step, DateTimeOffset Since, bool Dispatched);

/// <summary>The routing decision the run stored: keys and a triage code only.</summary>
public sealed record IntakeRouteDto(string? RequestType, string? DocumentType, string? HarnessKey, string? TriageCode);

/// <summary>A requester status email that was not sent (task 020, FR-12): the request stage it was for and the closed code. Never the address or the text.</summary>
public sealed record IntakeStatusEmailFailureDto(string Key, string Code);

/// <summary>The 200 body of one run: the list fields plus the stages and the stored state's ids and flags. Never document text.</summary>
public sealed record IntakeRunDetailDto(
    [property: JsonPropertyName("run")] IntakeRunSummaryDto Run,
    DateTimeOffset? ModifiedOn,
    string? EngineExecutionId,
    bool StateReadable,
    IReadOnlyList<IntakeStageDto> Stages,
    [property: JsonPropertyName("held")] IntakeHoldDto? Held,
    [property: JsonPropertyName("awaiting")] IntakeAwaitingDto? Awaiting,
    DateTimeOffset? ClaimedSince,
    DateTimeOffset? ApprovedOn,
    DateTimeOffset? RejectedOn,
    [property: JsonPropertyName("route")] IntakeRouteDto? Route,
    IReadOnlyList<Guid> ContentDocumentIds,
    Guid? OutputDocumentId,
    IReadOnlyList<string> StoredSteps,
    IReadOnlyList<IntakeStatusEmailFailureDto> StatusEmailFailures,
    IntakeWithoutDocumentsDto? WithoutDocuments = null);

/// <summary>One dead-lettered intake message. Ids, the closed reason and counts only: never the body, its properties or its error text.</summary>
public sealed record IntakeDlqMessageDto(
    string Queue,
    long SequenceNumber,
    DateTimeOffset EnqueuedOn,
    string? Reason,
    int DeliveryCount,
    Guid? JobId,
    string? JobType,
    Guid? RunId,
    int? Attempt,
    int? MaxAttempts,
    bool Redrivable);

/// <summary>One queue's part of the DLQ list; <see cref="Available"/> is false (with <see cref="ErrorCode"/>) when its DLQ could not be read.</summary>
public sealed record IntakeDlqQueueDto(
    string Queue,
    bool Available,
    string? ErrorCode,
    IReadOnlyList<IntakeDlqMessageDto> Messages,
    long? NextFromSequenceNumber);

/// <summary>The 200 body of the DLQ list.</summary>
public sealed record IntakeDlqListDto(IReadOnlyList<IntakeDlqQueueDto> Queues);

/// <summary>The body of the re-drive: the sequence numbers (unique within a queue) and the queue they are on (default <c>jobs</c>).</summary>
public sealed record IntakeRedriveRequest(string? Queue, List<long>? SequenceNumbers);

/// <summary>What happened to one requested message: <c>redriven</c>, <c>refused</c> (nothing was sent) or <c>failed</c> (the send was tried).</summary>
public sealed record IntakeRedriveItemDto(long SequenceNumber, string Outcome, string? ErrorCode, Guid? RunId, int? RedriveCount);

/// <summary>The 200 body of the re-drive.</summary>
public sealed record IntakeRedriveResultDto(string Queue, int Redriven, int Refused, int Failed, IReadOnlyList<IntakeRedriveItemDto> Items);

/// <summary>The 202 body of a held run's re-drive (#3353): the run, its re-drive count after the marker, and the hold that was re-driven.</summary>
public sealed record IntakeRunRedriveResultDto(Guid RunId, int RedriveCount, string HeldStage, string HeldCode);

/// <summary>
/// Admin endpoints for intake runs and their dead-lettered messages (spaarke-intake-pipeline-r1 task 023, FR-15, design §10.1 item 3):
/// the run list and one run with its admin-attention text, the dead-lettered intake messages of the three intake queues, and the
/// re-drive of selected ones through the existing <see cref="DeadLetterQueueService"/> (its first production caller).
/// </summary>
/// <remarks>
/// <para><b>Authorization (ADR-008).</b> The whole group is <c>RequireAuthorization("SystemAdmin")</c>, as <see cref="JobsEndpoints"/>; no route
/// overrides it and none is anonymous.</para>
/// <para><b>Runs (ADR-017).</b> Read from the persisted run row (<c>sprk_processingjob</c>, job type Intake run) through
/// <see cref="IntakeRunStore"/>, never from the Office job-status store; an Office row is never returned.</para>
/// <para><b>Re-drive (ADR-004).</b> Only a message whose job type belongs on its queue is listed or re-driven. Per message, in order: the
/// message exists; it is an intake message with a run id and not dead-lettered <c>WrongQueue</c>; the run exists and is not terminal
/// (Completed, Failed, Cancelled: refused <c>INTAKE_RUN_TERMINAL</c>, nothing re-driven); the re-drive marker is written on the run
/// (<see cref="IntakeRunStore.RecordRedriveAsync"/>) BEFORE <see cref="DeadLetterQueueService.RedriveMessagesAsync"/> is called for the
/// accepted set. The re-driven <c>IntakeRun</c> message resumes the run from its stored state (task 013): a stage whose result is stored
/// never runs again.</para>
/// <para><b>Run re-drive (#3353).</b> An engine hold (the hard timeout, a failed output check, a plan that does not fit, a contract error) is
/// written by the timeout or completion handler, which then completes its own message: such a run has nothing in a DLQ.
/// <c>POST /runs/{runId}/redrive</c> resumes any held run without one. The run must exist, not be terminal and be held (re-checked when the
/// marker is written, <see cref="IntakeRunStore.RecordRedriveAsync"/> with <c>requireHeld</c>); the marker is written BEFORE a new
/// <see cref="IntakeRunJobHandler.CreateJob"/> job is sent. The delivery's claim clears the hold; an external step whose wait was cleared
/// is dispatched again under the next attempt (<see cref="IntakeRunState.BeginExternalStep"/>), so a late completion of the old attempt
/// still changes nothing. Two re-drives of the same hold at once can both send a job: the claim lets one delivery work, and the other
/// finds the run running or waiting and does nothing.</para>
/// <para><b>A decision at Return.</b> A run whose documents' Access Permission keeps the result from being returned waits for an
/// administrator (<see cref="IntakeHoldDto.AwaitsDecision"/>): the re-drive returns it again on the levels as they are then, or, with
/// <c>withoutDocuments=true</c>, finishes it without documents. The first decision stands (another one: <c>INTAKE_RUN_NOT_HELD</c>), and the
/// run keeps who made it and when.</para>
/// <para><b>Data (ADR-015).</b> Responses and logs carry ids, stage and status names, closed codes, admin-attention text, times and counts. Never
/// <see cref="DlqMessage.RawBody"/>, a message's properties or error description, or document text.</para>
/// <para><b>ProblemDetails (ADR-019).</b> Every non-2xx carries a stable <c>errorCode</c> and the request's <c>correlationId</c>.</para>
/// <para>Component Justification (CLAUDE.md §11): (1) Existing — <see cref="JobsEndpoints"/> serves <c>Spaarke.Scheduling</c> jobs (a different
/// id space) and <see cref="DeadLetterQueueService"/> had no caller. (2) Extension — a sibling group with the same policy; the service is
/// wired, with an allow-listed queue parameter, not replaced. (3) Cost of doing nothing — a held or dead-lettered intake run is invisible and
/// recoverable only by hand in Service Bus.</para>
/// </remarks>
public static class IntakeRunsAdminEndpoints
{
    public const string RunNotFoundCode = "INTAKE_RUN_NOT_FOUND";
    public const string RunTerminalCode = "INTAKE_RUN_TERMINAL";
    public const string DlqMessageNotFoundCode = "INTAKE_DLQ_MESSAGE_NOT_FOUND";
    public const string DlqUnavailableCode = "INTAKE_DLQ_UNAVAILABLE";

    /// <summary>The message is an intake message that must not be re-driven (dead-lettered WrongQueue, or it names no run).</summary>
    public const string DlqNotRedrivableCode = "INTAKE_DLQ_NOT_REDRIVABLE";

    /// <summary>Other writers kept changing the run, so the re-drive marker could not be written: nothing was re-driven, try again.</summary>
    public const string RunChangedCode = "INTAKE_RUN_CHANGED";

    /// <summary>The message was accepted but the re-drive could not send it: it stays in the DLQ.</summary>
    public const string DlqRedriveFailedCode = "INTAKE_DLQ_REDRIVE_FAILED";

    public const string InvalidRequestCode = "INTAKE_INVALID_REQUEST";

    /// <summary>The run is not held for an administrator (it is running, waiting or was resumed): nothing was marked or sent.</summary>
    public const string RunNotHeldCode = "INTAKE_RUN_NOT_HELD";

    /// <summary>The run was to finish without documents, but its hold does not wait for that decision: nothing was marked or sent.</summary>
    public const string RunNotAwaitingDecisionCode = "INTAKE_RUN_NOT_AWAITING_DECISION";

    /// <summary>The caller has no Entra object id, so the decision could not be recorded: nothing was marked or sent.</summary>
    public const string CallerUnknownCode = "INTAKE_CALLER_UNKNOWN";

    /// <summary>The run is a reply that waits for its request's open review, and that review has not ended: nothing was marked or sent.</summary>
    public const string RunReviewOpenCode = "INTAKE_RUN_REVIEW_OPEN";

    /// <summary>A re-drive of a run whose request is closed, returned or inactive: it is not reopened (task 040).</summary>
    public const string RequestEndedCode = "INTAKE_REQUEST_ENDED";

    /// <summary>A re-drive of an email's run whose email may not be used for an ordinary request now (task 040).</summary>
    public const string RunEmailRefusedCode = "INTAKE_RUN_EMAIL_REFUSED";

    /// <summary>The run's re-drive marker was written but its job could not be sent: nothing resumes the run yet, try again.</summary>
    public const string RunRedriveUnavailableCode = "INTAKE_RUN_REDRIVE_UNAVAILABLE";

    internal const string Redriven = "redriven";
    internal const string Refused = "refused";
    internal const string Failed = "failed";

    internal const int DefaultRunsTop = 50;
    internal const int MaxRunsTop = 200;
    internal const int DefaultDlqTop = 50;
    internal const int MaxDlqTop = 100;
    internal const int MaxRedriveBatch = 50;
    internal const int MaxRequestsWithoutRun = 50;

    private const int DlqScanPageSize = 50;
    private const int DlqMaxScanPages = 10;

    public static IEndpointRouteBuilder MapAdminIntakeRunsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app
            .MapGroup("/api/admin/intake")
            .RequireAuthorization("SystemAdmin")
            .WithTags("Admin Intake");

        group.MapGet("/runs", ListRunsAsync)
            .WithName("AdminIntakeRunsList")
            .WithSummary("List intake runs by stage and status, newest first")
            .WithDescription("Intake runs (sprk_processingjob, job type Intake run), newest first, optionally of one `status` (pending, inprogress, completed, failed, cancelled or 0-4) and one `stage` (receive, store, classify, route, analyse, build, persist, approve, return, record). `top` (default 50, at most 200) and `page` (from 1). Office jobs never appear. 400 INTAKE_INVALID_REQUEST for a value that is not valid.")
            .Produces<IntakeRunListDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/runs/{runId:guid}", GetRunAsync)
            .WithName("AdminIntakeRunsGet")
            .WithSummary("One intake run with its stages and admin-attention text")
            .WithDescription("The run with its ten stages (completed, current), the hold or wait it is in, the routing decision and the ids it stored. 404 INTAKE_RUN_NOT_FOUND when there is no such run or the row is not an intake run.")
            .Produces<IntakeRunDetailDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/runs/{runId:guid}/redrive", RedriveRunAsync)
            .WithName("AdminIntakeRunRedrive")
            .WithSummary("Resume a held intake run that has no dead-lettered message")
            .WithDescription("For a run held for an administrator (for example an engine timeout or a failed output check), whose message was completed rather than dead-lettered. The run must exist (404 INTAKE_RUN_NOT_FOUND), not be Completed, Failed or Cancelled (409 INTAKE_RUN_TERMINAL) and be held (409 INTAKE_RUN_NOT_HELD). A run that was never sent (a reply held behind an open review, a failed send, an email that was not taken) is re-driven only while its request is not closed, returned or inactive (409 INTAKE_REQUEST_ENDED), its email may still be used for the request (409 INTAKE_RUN_EMAIL_REFUSED) and no other review of the request is open (409 INTAKE_RUN_REVIEW_OPEN). The re-drive marker is written on the run, then one IntakeRun job is sent; the run resumes from its stored state and an engine step is dispatched again under a new attempt. A run held at Return because the Access Permission of its documents keeps the result from being returned (held.awaitsDecision) is returned again on the levels as they are now, or, with `withoutDocuments=true`, finished without documents: nothing is released and the requester is told once. That flag is refused for every other run (409 INTAKE_RUN_NOT_AWAITING_DECISION; a value that is not true or false: 400 INTAKE_INVALID_REQUEST), the first decision stands (409 INTAKE_RUN_NOT_HELD), and the run records who decided and when. 202 with the run id, the re-drive count and the hold; 409 INTAKE_RUN_CHANGED when other writers kept changing the run; 503 INTAKE_RUN_REDRIVE_UNAVAILABLE when the job could not be sent (the marker stays; try again).")
            .Produces<IntakeRunRedriveResultDto>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/dlq", ListDeadLettersAsync)
            .WithName("AdminIntakeDlqList")
            .WithSummary("List dead-lettered intake messages")
            .WithDescription("Dead-lettered intake messages of the jobs queue (IntakeRun, IntakeEngineTimeout), the engine request queue and the engine completion queue; `queue` (jobs, engine-requests, engine-completions) limits it to one, omitted lists each configured queue. `top` (default 50, at most 100) and `fromSequenceNumber` page it. Returns ids, the dead-letter reason, the delivery count and whether the message can be re-driven; never a message body. 503 INTAKE_DLQ_UNAVAILABLE when a named queue is not configured or cannot be read.")
            .Produces<IntakeDlqListDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/dlq/redrive", RedriveAsync)
            .WithName("AdminIntakeDlqRedrive")
            .WithSummary("Re-drive selected dead-lettered intake messages")
            .WithDescription("Body { queue?, sequenceNumbers[1..50] }. Each message is checked in turn: it exists (INTAKE_DLQ_MESSAGE_NOT_FOUND), it can be re-driven (INTAKE_DLQ_NOT_REDRIVABLE: a WrongQueue message never is), its run exists (INTAKE_RUN_NOT_FOUND) and is not Completed, Failed or Cancelled (INTAKE_RUN_TERMINAL). The re-drive marker is written on the run before the accepted messages are sent. 200 with one outcome per message, unless every message was refused because its run is Completed, Failed or Cancelled: then 409 INTAKE_RUN_TERMINAL (with the per-message outcomes); 503 INTAKE_DLQ_UNAVAILABLE when the DLQ cannot be read or sent to.")
            .Produces<IntakeRedriveResultDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return app;
    }

    // ── Runs ────────────────────────────────────────────────────────────────────────────────────────────────────

    private static async Task<IResult> ListRunsAsync(
        HttpContext http,
        IntakeRunStore store,
        [FromQuery] string? stage,
        [FromQuery] string? status,
        [FromQuery] string? top,
        [FromQuery] string? page,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        if (!TryParseStatus(status, out var statusValue))
        {
            return Problem(http, StatusCodes.Status400BadRequest, "Invalid Request", InvalidRequestCode,
                "status must be pending, inprogress, completed, failed, cancelled or a value from 0 to 4.");
        }

        if (!TryParseStage(stage, out var stageName))
        {
            return Problem(http, StatusCodes.Status400BadRequest, "Invalid Request", InvalidRequestCode,
                "stage must be one of receive, store, classify, route, analyse, build, persist, approve, return, record.");
        }

        if (!TryParsePositive(top, DefaultRunsTop, MaxRunsTop, out var pageSize) || !TryParsePositive(page, 1, int.MaxValue, out var pageNumber))
        {
            return Problem(http, StatusCodes.Status400BadRequest, "Invalid Request", InvalidRequestCode,
                "top and page must be whole numbers of 1 or more.");
        }

        var result = await store.ListRunsAsync(statusValue, stageName, pageSize, pageNumber, cancellationToken).ConfigureAwait(false);
        return Results.Ok(new IntakeRunListDto(
            result.Runs.Select(ToSummary).ToList(), pageNumber, pageSize, result.HasMore,
            await RequestsWithoutRunAsync(store, logger, cancellationToken).ConfigureAwait(false)));
    }

    /// <summary>Beside the runs: a fault here is told by null and never costs the run list.</summary>
    private static async Task<IReadOnlyList<IntakeRequestWithoutRun>?> RequestsWithoutRunAsync(IntakeRunStore store, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            return await store.ListAcceptedWithoutRunAsync(MaxRequestsWithoutRun, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Intake run list: the requests without a run could not be read ({ExceptionType})", ex.GetType().Name);
            return null;
        }
    }

    private static async Task<IResult> GetRunAsync(
        Guid runId,
        HttpContext http,
        IntakeRunStore store,
        CancellationToken cancellationToken)
    {
        var run = await store.ReadRunAdminAsync(runId, cancellationToken).ConfigureAwait(false);
        return run is null
            ? Problem(http, StatusCodes.Status404NotFound, "Not Found", RunNotFoundCode, "No intake run with that id exists.")
            : Results.Ok(ToDetail(run));
    }

    private static IntakeRunSummaryDto ToSummary(IntakeRunAdminView run) => new(
        run.RunId,
        run.RequestId,
        StatusName(run.Status),
        run.Status ?? -1,
        run.CurrentStage,
        run.HarnessKey,
        run.CorrelationId,
        string.IsNullOrWhiteSpace(run.ErrorCode) && string.IsNullOrWhiteSpace(run.ErrorMessage)
            ? null
            : new IntakeAttentionDto(run.ErrorCode, run.ErrorMessage),
        run.CreatedOn,
        run.StartedOn,
        run.CompletedOn,
        run.RedriveCount,
        run.LastRedriveOn);

    private static IntakeRunDetailDto ToDetail(IntakeRunAdminView run)
    {
        var state = run.State;
        var stages = Enum.GetValues<IntakeRunStage>()
            .Select(stage => new IntakeStageDto(
                stage.ToString(),
                state?.IsCompleted(stage) ?? false,
                string.Equals(run.CurrentStage, stage.ToString(), StringComparison.Ordinal)))
            .ToList();

        return new IntakeRunDetailDto(
            ToSummary(run),
            run.ModifiedOn,
            run.EngineExecutionId,
            StateReadable: !run.StateUnreadable,
            stages,
            state?.Held is { } held ? new IntakeHoldDto(held.Stage, held.Code, held.At, held.AwaitsDecision) : null,
            state?.Awaiting is { } awaiting ? new IntakeAwaitingDto(awaiting.Step, awaiting.Since, awaiting.Dispatched) : null,
            state?.Claim?.At,
            state?.ApprovedOn,
            state?.RejectedOn,
            state?.Route is { } route ? new IntakeRouteDto(route.RequestType, route.DocumentType, route.HarnessKey,
                route.TriageCode ?? (state.Outputs?.UnplacedCounts is { Count: > 0 } ? IntakeRunCodes.TriageUnplacedItems : null)) : null,
            state?.ContentDocumentIds ?? [],
            state?.Outputs?.OutputDocumentId,
            state?.Steps.Keys.Order(StringComparer.Ordinal).ToList() ?? [],
            state?.StatusEmailFailures?.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => new IntakeStatusEmailFailureDto(f.Key, f.Value)).ToList() ?? [],
            state?.WithoutDocuments is { } decision ? new IntakeWithoutDocumentsDto(decision.By, decision.At) : null);
    }

    // ── Runs: re-drive a held run (#3353) ───────────────────────────────────────────────────────────────────────

    private static async Task<IResult> RedriveRunAsync(
        Guid runId,
        HttpContext http,
        System.Security.Claims.ClaimsPrincipal user,
        IntakeRunStore store,
        JobSubmissionService jobs,
        [FromQuery] string? withoutDocuments,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        var finishWithout = false;
        if (withoutDocuments is not null && !bool.TryParse(withoutDocuments, out finishWithout))
        {
            return Problem(http, StatusCodes.Status400BadRequest, "Invalid Request", InvalidRequestCode, "withoutDocuments must be true or false.");
        }

        var caller = CallerResolution.ResolveObjectId(user);
        if (finishWithout && caller is null)
        {
            return Problem(http, StatusCodes.Status401Unauthorized, "Unauthorized", CallerUnknownCode, "Your user could not be identified, so nothing was re-driven.");
        }

        var run = await store.ReadRunAdminAsync(runId, cancellationToken).ConfigureAwait(false);
        if (run is null)
        {
            return Problem(http, StatusCodes.Status404NotFound, "Not Found", RunNotFoundCode, "No intake run with that id exists.");
        }

        if (IntakeRunStore.IsTerminalStatus(run.Status))
        {
            return Problem(http, StatusCodes.Status409Conflict, "Conflict", RunTerminalCode, "The run is already finished, so it was not re-driven.");
        }

        if (run.StateUnreadable || run.State?.Held is not { } held || run.RequestId is not { } requestId)
        {
            return Problem(http, StatusCodes.Status409Conflict, "Conflict", RunNotHeldCode,
                "The run is not held for an administrator, so nothing was re-driven.");
        }

        if (finishWithout && !held.AwaitsDecision)
        {
            return NotAwaitingDecision(http);
        }

        // A run that was never sent: what its door asked is asked again (task 040).
        if (held.Code is IntakeRunCodes.ReplyWaitsForOpenReview or IntakeRunCodes.EnqueueFailed or IntakeRunCodes.EmailNotTaken)
        {
            if (await store.ReadRequestAsync(requestId, cancellationToken).ConfigureAwait(false) is { IsEnded: true })
            {
                return Problem(http, StatusCodes.Status409Conflict, "Conflict", RequestEndedCode,
                    "The request is closed, returned or inactive, so the run was not re-driven.");
            }

            // The door is resolved only for an email's run: another door's re-drive must not depend on it.
            if (IntakeMailboxStep.EmailOfRun(requestId, runId, run.CorrelationId) is { } email
                && !await http.RequestServices.GetRequiredService<IntakeMailboxStep>()
                    .MayStillRunAsync(email, requestId, cancellationToken).ConfigureAwait(false))
            {
                return Problem(http, StatusCodes.Status409Conflict, "Conflict", RunEmailRefusedCode,
                    "The run's email may not be used for this request as it is filed now, or that cannot be told, so the run was not re-driven.");
            }

            // An approval acts on the request's current run only, so the run must take that place before it is sent.
            if (!await store.MakeCurrentRunAsync(requestId, runId, cancellationToken, refuseEnded: true).ConfigureAwait(false))
            {
                return Problem(http, StatusCodes.Status409Conflict, "Conflict", RunReviewOpenCode,
                    "The request has another review that has not ended, so the run was not re-driven. Try again when that review has ended.");
            }
        }

        var mark = await store.RecordRedriveAsync(runId, cancellationToken, requireHeld: true, caller, finishWithout).ConfigureAwait(false);
        switch (mark.Outcome)
        {
            case IntakeRedriveMarkOutcome.Marked:
                break;
            case IntakeRedriveMarkOutcome.NotFound:
                return Problem(http, StatusCodes.Status404NotFound, "Not Found", RunNotFoundCode, "No intake run with that id exists.");
            case IntakeRedriveMarkOutcome.Terminal:
                return Problem(http, StatusCodes.Status409Conflict, "Conflict", RunTerminalCode, "The run is already finished, so it was not re-driven.");
            case IntakeRedriveMarkOutcome.NotHeld:
                return Problem(http, StatusCodes.Status409Conflict, "Conflict", RunNotHeldCode,
                    "The run is not held for an administrator, so nothing was re-driven.");
            case IntakeRedriveMarkOutcome.NotAwaitingDecision:
                return NotAwaitingDecision(http);
            default:
                return Problem(http, StatusCodes.Status409Conflict, "Conflict", RunChangedCode,
                    "The run kept changing, so nothing was re-driven. Try again.");
        }

        var job = IntakeRunJobHandler.CreateJob(requestId, runId, string.IsNullOrWhiteSpace(run.CorrelationId) ? runId.ToString("D") : run.CorrelationId);
        try
        {
            await jobs.SubmitJobAsync(job, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ServiceBusFault(ex, cancellationToken))
        {
            logger.LogError("Intake run {RunId} re-drive: the job could not be sent ({ExceptionType}); the marker stays", runId, ex.GetType().Name);
            return Problem(http, StatusCodes.Status503ServiceUnavailable, "Service Unavailable", RunRedriveUnavailableCode,
                "The run was marked for re-drive but its job could not be sent, so it has not resumed. Try again.",
                new Dictionary<string, object?> { ["redriveCount"] = mark.RedriveCount });
        }

        logger.LogInformation(
            "Intake run {RunId} re-driven by oid={Oid}: held at {Stage} ({Code}), without documents {WithoutDocuments}, re-drive {RedriveCount}, job {JobId}",
            runId, caller ?? "(unknown)", held.Stage, held.Code, finishWithout, mark.RedriveCount, job.JobId);
        return Results.Accepted(value: new IntakeRunRedriveResultDto(runId, mark.RedriveCount, held.Stage, held.Code));
    }

    private static IResult NotAwaitingDecision(HttpContext http) =>
        Problem(http, StatusCodes.Status409Conflict, "Conflict", RunNotAwaitingDecisionCode,
            "The run does not wait for the decision to finish without documents, so nothing was re-driven.");

    private static string StatusName(int? status) =>
        status is { } value && Enum.IsDefined(typeof(ProcessingJobStatus), value)
            ? ((ProcessingJobStatus)value).ToString()
            : "Unknown";

    // ── Dead-letter queues ──────────────────────────────────────────────────────────────────────────────────────

    private static async Task<IResult> ListDeadLettersAsync(
        HttpContext http,
        DeadLetterQueueService dlq,
        [FromQuery] string? queue,
        [FromQuery] string? top,
        [FromQuery] string? fromSequenceNumber,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        if (!TryParsePositive(top, DefaultDlqTop, MaxDlqTop, out var limit) || !TryParseSequence(fromSequenceNumber, out var from))
        {
            return Problem(http, StatusCodes.Status400BadRequest, "Invalid Request", InvalidRequestCode,
                "top must be a whole number from 1 to 100 and fromSequenceNumber a whole number of 0 or more.");
        }

        if (!string.IsNullOrWhiteSpace(queue))
        {
            if (!TryResolveQueue(dlq, queue, out var logical, out var name))
            {
                return Problem(http, StatusCodes.Status400BadRequest, "Invalid Request", InvalidRequestCode,
                    "queue must be jobs, engine-requests or engine-completions.");
            }

            if (name is null)
            {
                return Problem(http, StatusCodes.Status503ServiceUnavailable, "Service Unavailable", DlqUnavailableCode,
                    "That queue is not configured on this stamp.");
            }

            var section = await ReadQueueAsync(dlq, logical, name, limit, from, logger, cancellationToken).ConfigureAwait(false);
            return section.Available
                ? Results.Ok(new IntakeDlqListDto([section]))
                : Problem(http, StatusCodes.Status503ServiceUnavailable, "Service Unavailable", DlqUnavailableCode,
                    "The dead-letter queue could not be read right now. Try again.");
        }

        var sections = new List<IntakeDlqQueueDto>();
        foreach (var (logical, name) in AllQueues(dlq))
        {
            if (name is null)
            {
                continue; // not configured on this stamp (no engine): there is nothing to list
            }

            sections.Add(await ReadQueueAsync(dlq, logical, name, limit, from, logger, cancellationToken).ConfigureAwait(false));
        }

        return Results.Ok(new IntakeDlqListDto(sections));
    }

    /// <summary>
    /// One queue's intake messages: pages through its DLQ (a bounded number of pages) and keeps the intake messages until <paramref name="limit"/>
    /// is reached. A read that fails is reported on the section (<see cref="IntakeDlqQueueDto.Available"/> false), never thrown.
    /// </summary>
    private static async Task<IntakeDlqQueueDto> ReadQueueAsync(
        DeadLetterQueueService dlq, string logical, string name, int limit, long from, ILogger logger, CancellationToken ct)
    {
        var messages = new List<IntakeDlqMessageDto>();
        long? next = null;
        try
        {
            for (var pageIndex = 0; pageIndex < DlqMaxScanPages && messages.Count < limit; pageIndex++)
            {
                var response = await dlq.ListMessagesAsync(DlqScanPageSize, from, ct, name).ConfigureAwait(false);
                var stoppedEarly = false;
                foreach (var message in response.Messages)
                {
                    from = message.SequenceNumber + 1;
                    if (Project(logical, message) is { } dto)
                    {
                        messages.Add(dto);
                        if (messages.Count >= limit)
                        {
                            stoppedEarly = true;
                            break;
                        }
                    }
                }

                if (stoppedEarly || response.HasMore)
                {
                    next = from;
                }
                else
                {
                    next = null;
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The exception text can name the entity and the namespace: log the type only.
            logger.LogError("Intake DLQ list failed for queue {Queue} ({ExceptionType})", logical, ex.GetType().Name);
            return new IntakeDlqQueueDto(logical, Available: false, DlqUnavailableCode, [], NextFromSequenceNumber: null);
        }

        return new IntakeDlqQueueDto(logical, Available: true, ErrorCode: null, messages, next);
    }

    /// <summary>
    /// The intake view of a dead-lettered message, or null when it is not an intake message (another job's message on the jobs queue is
    /// never listed). On the engine queues every message is intake's, so an unreadable body and a WrongQueue message are listed (with no job
    /// type) but are not re-drivable.
    /// </summary>
    internal static IntakeDlqMessageDto? Project(string logicalQueue, DlqMessage message)
    {
        var job = message.Job;
        var isIntakeType = IsIntakeJobType(logicalQueue, job?.JobType);
        var wrongQueue = string.Equals(message.DeadLetterReason, DeadLetterQueueService.WrongQueueReason, StringComparison.Ordinal);
        var onEngineQueue = logicalQueue != IntakeDlqQueues.Jobs;
        if (!isIntakeType && !(onEngineQueue && (wrongQueue || job is null)))
        {
            return null;
        }

        var runId = isIntakeType && Guid.TryParseExact(job!.SubjectId, "D", out var parsed) && parsed != Guid.Empty ? parsed : (Guid?)null;
        return new IntakeDlqMessageDto(
            logicalQueue,
            message.SequenceNumber,
            new DateTimeOffset(DateTime.SpecifyKind(message.EnqueuedTime, DateTimeKind.Utc)),
            message.DeadLetterReason,
            message.DeliveryCount,
            isIntakeType ? job!.JobId : null,
            isIntakeType ? job!.JobType : job is null ? null : "other",
            runId,
            isIntakeType ? job!.Attempt : null,
            isIntakeType ? job!.MaxAttempts : null,
            Redrivable: isIntakeType && !wrongQueue && runId is not null && !IsOtherKindOfEngineMessage(logicalQueue, job));
    }

    /// <summary>
    /// True for a dead-lettered engine request or completion whose operation is not one of intake's (<see cref="IntakeEngineOperations.IsKnown"/>):
    /// a contract agents' message shares the queue and the job type but its run is not an intake run, so intake's re-drive never offers it.
    /// The listing carries no payload, so the operation is read from the idempotency key (<c>IntakeEngine:{runId}:{operation}:{attempt}</c>,
    /// the request's own key, which the engine echoes on its completion; equal to the payload's operation by construction); a key that does
    /// not parse changes nothing here.
    /// </summary>
    private static bool IsOtherKindOfEngineMessage(string logicalQueue, DlqJobInfo? job) =>
        logicalQueue is IntakeDlqQueues.EngineRequests or IntakeDlqQueues.EngineCompletions
        && IntakeEngineDispatchId.TryParseKey(job?.IdempotencyKey, out var dispatch)
        && !IntakeEngineOperations.IsKnown(dispatch.Operation);

    private static bool IsIntakeJobType(string logicalQueue, string? jobType) => logicalQueue switch
    {
        IntakeDlqQueues.Jobs => jobType is IntakeRunJobHandler.JobTypeName or IntakeEngineJobTypes.Timeout,
        IntakeDlqQueues.EngineRequests => jobType == IntakeEngineJobTypes.Request,
        IntakeDlqQueues.EngineCompletions => jobType == IntakeEngineJobTypes.Completed,
        _ => false,
    };

    private static IEnumerable<(string Logical, string? Name)> AllQueues(DeadLetterQueueService dlq)
    {
        yield return (IntakeDlqQueues.Jobs, dlq.JobsQueueName);
        yield return (IntakeDlqQueues.EngineRequests, dlq.EngineRequestQueueName);
        yield return (IntakeDlqQueues.EngineCompletions, dlq.EngineCompletionQueueName);
    }

    /// <summary>False for a logical name that is not one of the three; <paramref name="name"/> is null when the queue is not configured here.</summary>
    private static bool TryResolveQueue(DeadLetterQueueService dlq, string? queue, out string logical, out string? name)
    {
        logical = string.Empty;
        name = null;
        var wanted = string.IsNullOrWhiteSpace(queue) ? IntakeDlqQueues.Jobs : queue.Trim();
        foreach (var candidate in AllQueues(dlq))
        {
            if (string.Equals(candidate.Logical, wanted, StringComparison.OrdinalIgnoreCase))
            {
                logical = candidate.Logical;
                name = candidate.Name;
                return true;
            }
        }

        return false;
    }

    // ── Re-drive ────────────────────────────────────────────────────────────────────────────────────────────────

    private static async Task<IResult> RedriveAsync(
        HttpContext http,
        System.Security.Claims.ClaimsPrincipal user,
        DeadLetterQueueService dlq,
        IntakeRunStore store,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        IntakeRedriveRequest? body;
        try
        {
            body = await http.Request.ReadFromJsonAsync<IntakeRedriveRequest>(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or BadHttpRequestException)
        {
            body = null;
        }

        var sequenceNumbers = body?.SequenceNumbers?.Distinct().ToList();
        if (sequenceNumbers is not { Count: > 0 and <= MaxRedriveBatch } || sequenceNumbers.Any(n => n <= 0))
        {
            return Problem(http, StatusCodes.Status400BadRequest, "Invalid Request", InvalidRequestCode,
                $"The body must be a JSON object with sequenceNumbers: 1 to {MaxRedriveBatch} positive whole numbers.");
        }

        if (!TryResolveQueue(dlq, body!.Queue, out var logical, out var queueName))
        {
            return Problem(http, StatusCodes.Status400BadRequest, "Invalid Request", InvalidRequestCode,
                "queue must be jobs, engine-requests or engine-completions.");
        }

        if (queueName is null)
        {
            return Problem(http, StatusCodes.Status503ServiceUnavailable, "Service Unavailable", DlqUnavailableCode,
                "That queue is not configured on this stamp.");
        }

        var items = new List<IntakeRedriveItemDto>();
        var accepted = new List<(long Sequence, Guid RunId, int RedriveCount)>();
        try
        {
            foreach (var sequence in sequenceNumbers)
            {
                var message = await dlq.GetMessageAsync(sequence, cancellationToken, queueName).ConfigureAwait(false);
                var intake = message is null ? null : Project(logical, message);
                if (intake is null)
                {
                    // Not there, or not an intake message: the same answer, so another job's messages are not told apart.
                    items.Add(Refusal(sequence, DlqMessageNotFoundCode, null));
                    continue;
                }

                if (!intake.Redrivable || intake.RunId is not { } runId)
                {
                    items.Add(Refusal(sequence, DlqNotRedrivableCode, intake.RunId));
                    continue;
                }

                var mark = await store.RecordRedriveAsync(runId, cancellationToken).ConfigureAwait(false);
                switch (mark.Outcome)
                {
                    case IntakeRedriveMarkOutcome.Marked:
                        accepted.Add((sequence, runId, mark.RedriveCount));
                        break;
                    case IntakeRedriveMarkOutcome.Terminal:
                        items.Add(Refusal(sequence, RunTerminalCode, runId));
                        break;
                    case IntakeRedriveMarkOutcome.NotFound:
                        items.Add(Refusal(sequence, RunNotFoundCode, runId));
                        break;
                    default:
                        items.Add(Refusal(sequence, RunChangedCode, runId));
                        break;
                }
            }
        }
        catch (Exception ex) when (ServiceBusFault(ex, cancellationToken))
        {
            logger.LogError("Intake DLQ re-drive could not read queue {Queue} ({ExceptionType}); nothing further was re-driven", logical, ex.GetType().Name);
            return Unavailable(http, items, accepted.Select(a => Failure(a.Sequence, a.RunId, a.RedriveCount)));
        }

        if (accepted.Count > 0)
        {
            RedriveResponse sent;
            try
            {
                sent = await dlq.RedriveMessagesAsync(
                    new RedriveRequest { SequenceNumbers = accepted.Select(a => a.Sequence).ToList(), MaxMessages = accepted.Count },
                    cancellationToken,
                    queueName).ConfigureAwait(false);
            }
            catch (Exception ex) when (ServiceBusFault(ex, cancellationToken))
            {
                logger.LogError("Intake DLQ re-drive could not send on queue {Queue} ({ExceptionType})", logical, ex.GetType().Name);
                return Unavailable(http, items, accepted.Select(a => Failure(a.Sequence, a.RunId, a.RedriveCount)));
            }

            var failedSequences = sent.Errors.Select(e => e.SequenceNumber).ToHashSet();
            foreach (var (sequence, runId, count) in accepted)
            {
                items.Add(failedSequences.Contains(sequence)
                    ? Failure(sequence, runId, count)
                    : new IntakeRedriveItemDto(sequence, Redriven, null, runId, count));
            }
        }

        items.Sort(static (a, b) => a.SequenceNumber.CompareTo(b.SequenceNumber));
        var redriven = items.Count(i => i.Outcome == Redriven);
        var refused = items.Count(i => i.Outcome == Refused);
        var failed = items.Count(i => i.Outcome == Failed);
        logger.LogInformation(
            "Intake DLQ re-drive by oid={Oid}: queue={Queue} requested={Requested} redriven={Redriven} refused={Refused} failed={Failed}",
            CallerResolution.ResolveObjectId(user) ?? "(unknown)", logical, sequenceNumbers.Count, redriven, refused, failed);

        if (items.Count > 0 && items.All(i => i.Outcome == Refused && i.ErrorCode == RunTerminalCode))
        {
            // Every message was refused because its run is finished: nothing was sent, so the refusal is the answer, with each message's
            // outcome. Any other mix (a message that was missing, not re-drivable, failed to send, or was re-driven) is a 200 with the
            // per-message outcomes, so the operator is never told "finished" about a message that was not.
            return Problem(http, StatusCodes.Status409Conflict, "Conflict", RunTerminalCode,
                "The run is already finished, so its message was not re-driven.", new Dictionary<string, object?> { ["items"] = items });
        }

        return Results.Ok(new IntakeRedriveResultDto(logical, redriven, refused, failed, items));
    }

    private static IntakeRedriveItemDto Refusal(long sequence, string code, Guid? runId) => new(sequence, Refused, code, runId, null);

    private static IntakeRedriveItemDto Failure(long sequence, Guid runId, int redriveCount) =>
        new(sequence, Failed, DlqRedriveFailedCode, runId, redriveCount);

    private static IResult Unavailable(HttpContext http, List<IntakeRedriveItemDto> items, IEnumerable<IntakeRedriveItemDto> failed)
    {
        items.AddRange(failed);
        items.Sort(static (a, b) => a.SequenceNumber.CompareTo(b.SequenceNumber));
        return Problem(http, StatusCodes.Status503ServiceUnavailable, "Service Unavailable", DlqUnavailableCode,
            "The dead-letter queue could not be read or sent to right now. Messages not marked as re-driven are still in it.",
            new Dictionary<string, object?> { ["items"] = items });
    }

    /// <summary>
    /// A Service Bus fault (not the caller going away) is an unavailable DLQ; a Dataverse fault propagates to the global handler.
    /// <see cref="ArgumentException"/> is the allow-list refusing a queue name configuration no longer holds.
    /// </summary>
    internal static bool ServiceBusFault(Exception ex, CancellationToken ct) =>
        (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        && ex is Azure.Messaging.ServiceBus.ServiceBusException or UnauthorizedAccessException or TimeoutException or ArgumentException;

    // ── Parsing and ProblemDetails ──────────────────────────────────────────────────────────────────────────────

    private static bool TryParseStatus(string? text, out int? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        // Enum.TryParse reads "a,b" as a flag combination (completed,failed is Failed): one status is asked for, never a list.
        if (text.Contains(','))
        {
            return false;
        }

        var normalized = text.Trim().Replace("-", string.Empty).Replace("_", string.Empty).Replace(" ", string.Empty);
        if (int.TryParse(normalized, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            if (!Enum.IsDefined(typeof(ProcessingJobStatus), number))
            {
                return false;
            }

            value = number;
            return true;
        }

        if (Enum.TryParse<ProcessingJobStatus>(normalized, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed))
        {
            value = (int)parsed;
            return true;
        }

        return false;
    }

    private static bool TryParseStage(string? text, out string? name)
    {
        name = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        // As for the status: "receive,store" is a flag combination to Enum.TryParse, not a stage.
        if (!text.Contains(',') && Enum.TryParse<IntakeRunStage>(text.Trim(), ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            && !int.TryParse(text.Trim(), out _))
        {
            name = parsed.ToString();
            return true;
        }

        return false;
    }

    /// <summary>Absent: <paramref name="fallback"/>. A whole number of 1 or more, capped at <paramref name="max"/>. Anything else: false.</summary>
    internal static bool TryParsePositive(string? text, int fallback, int max, out int value)
    {
        value = fallback;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (!int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed < 1)
        {
            return false;
        }

        value = Math.Min(parsed, max);
        return true;
    }

    internal static bool TryParseSequence(string? text, out long value)
    {
        value = 0;
        return string.IsNullOrWhiteSpace(text)
            || long.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static IResult Problem(
        HttpContext http, int status, string title, string code, string detail, Dictionary<string, object?>? extra = null)
    {
        var extensions = new Dictionary<string, object?>
        {
            ["errorCode"] = code,
            ["correlationId"] = http.TraceIdentifier,
        };
        if (extra is not null)
        {
            foreach (var (key, value) in extra)
            {
                extensions[key] = value;
            }
        }

        return Results.Problem(title: title, detail: detail, statusCode: status, extensions: extensions);
    }
}
