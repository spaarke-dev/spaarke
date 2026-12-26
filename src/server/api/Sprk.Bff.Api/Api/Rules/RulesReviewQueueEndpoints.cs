using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;

namespace Sprk.Bff.Api.Api.Rules;

// The ReviewQueue area of the docketing rules engine (spaarke-rules-engine-r1 task 501; FR-28, FR-29, design 7.3):
//   GET  /api/rules/review-queue                       the waiting yellow and red candidates of rights the caller can read, one page.
//   GET  /api/rules/review-queue/{id}                  one candidate's card: sources, evidence spans, facts, plan preview.
//   POST /api/rules/review-queue/{id}/confirm          records the candidate's Action once; its evaluation creates the Tasks.
//   POST /api/rules/review-queue/{id}/correct          stores the correction beside the original, then confirms the corrected Action.
//   POST /api/rules/review-queue/{id}/reassign         moves a waiting candidate to another reviewer who can read the right.
//   POST /api/rules/review-queue/{id}/dismiss          ends a waiting candidate; creates nothing.
//   GET  /api/rules/review-queue/labelled-examples     corrected candidates as labelled examples, without identifiers or values.
// Authorization (ADR-008, ADR-003; notes/task-501-review-queue.md): the /api/rules group requires sign-in (401). Then, AS THE CALLER and fail closed:
//   1. every route but the export: internal callers only (task 422's filter, RequireInternalCallerAsync), which publishes the reviewer.
//   2. {id} routes: the caller must read the candidate's right (RequireReadableCandidate): a missing and an unreadable candidate are the one 404.
//   3. the four dispositions: the caller must also write the right (RequireWritableCandidate): Read without Write is a 403.
//      confirm and correct (RequireConfirmableCandidate) also need the ordinary event create's check on the right and every fact value readable.
//   Fact values on the card follow their source (CandidateFactVisibility).
//   list: each candidate is checked in ReviewQueueService.ListAsync. export: the "SystemAdmin" policy and the docketing administrator marker.
// Dispositions go through CandidateDispositions only. Errors are ProblemDetails with a stable errorCode (ADR-019); logs carry ids and codes (ADR-015).
public static partial class RulesEndpoints
{
    static partial void RegisterReviewQueueRoutes(RouteGroupBuilder group)
    {
        group.MapGet("/review-queue", ListReviewQueue)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .WithName("ListRulesReviewQueue")
            .WithSummary("The docket candidates waiting for review")
            .WithDescription("Internal users only. Yellow and red candidates that wait for a person, of rights the caller can read, oldest first. Filters: ownerId, band (yellow|red), office (two-letter code), minAgeDays; pageSize 1-100 (default 25). Pass the continuation back, with the same filters and within 15 minutes, for the next page; it is returned when another candidate follows, or when the read stopped at its row budget (the page may then hold fewer than pageSize items). incomplete is true when a read check faulted and those candidates are not listed. No total is returned. status is open or finishing (confirmed, the Action not yet recorded). needsOwner marks an unowned red candidate. 503 rules.candidate.unavailable when candidates cannot be read.")
            .Produces<ReviewQueuePage>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/review-queue/labelled-examples", ExportLabelledExamples)
            .RequireAuthorization("SystemAdmin")
            .RequireDocketingAdministrator()
            .WithName("ExportRulesLabelledExamples")
            .WithSummary("Corrected candidates as labelled examples")
            .WithDescription("Rules administrators only. Codes, channels, method, band, confidence, fact names and which fields changed; no ids, values, dates, spans, references or people. A code or fact name that the applied release or the extraction does not declare is \"unknown\"; 503 when the release cannot be read. pageSize 1-100 (default 25) and continuation.")
            .Produces<LabelledExamplePage>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/review-queue/{id:guid}", GetReviewCard)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .RequireReadableCandidate()
            .WithName("GetRulesReviewCard")
            .WithSummary("One docket candidate's review card")
            .WithDescription("Internal users only; the caller needs Read on the candidate's right. Sources, evidence spans, facts with their grounding, and the stored plan labelled as a preview. A fact value is shown only when the caller can read the email or document it was read from, or typed it in a correction (otherwise valueState withheld, with no span, and the plan body and hash with it). A source reference and the source document id are returned only when the caller can read them. Evidence text is withheld: the spans carry positions only.")
            .Produces<ReviewCard>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/review-queue/{id:guid}/confirm", ConfirmCandidate)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .RequireConfirmableCandidate()
            .WithName("ConfirmRulesCandidate")
            .WithSummary("Confirm a docket candidate")
            .WithDescription("Internal users only; the caller needs Write on the candidate's right, what creating an event under it needs, and every fact value readable (403 rules.review.source_withheld). Records the candidate's Action once and queues its evaluation, which creates the Tasks: the answer carries the Action's id. A repeat is a 200 alreadyDone with the same id.")
            .ProducesDisposition();

        group.MapPost("/review-queue/{id:guid}/correct", CorrectCandidate)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .RequireConfirmableCandidate()
            .WithName("CorrectRulesCandidate")
            .WithSummary("Correct a docket candidate and confirm it")
            .WithDescription("Internal users only; the caller needs what confirm needs, and each span in the body names a source part they can read; a fact may be typed without one. Body: actionTypeCode, officeDate and/or facts (the whole list); at least one. The original is kept beside the correction, then the corrected Action is recorded as by confirm.")
            .ProducesDisposition();

        group.MapPost("/review-queue/{id:guid}/reassign", ReassignCandidate)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .RequireWritableCandidate()
            .WithName("ReassignRulesCandidate")
            .WithSummary("Move a docket candidate to another reviewer")
            .WithDescription("Internal users only; the caller needs Write on the candidate's right. Body: ownerId, a user who can read the right (422 rules.candidate.assignee_invalid otherwise).")
            .ProducesDisposition();

        group.MapPost("/review-queue/{id:guid}/dismiss", DismissCandidate)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .RequireWritableCandidate()
            .WithName("DismissRulesCandidate")
            .WithSummary("Dismiss a docket candidate")
            .WithDescription("Internal users only; the caller needs Write on the candidate's right. Ends a waiting candidate and creates nothing.")
            .ProducesDisposition();
    }

    private static RouteHandlerBuilder ProducesDisposition(this RouteHandlerBuilder route) =>
        route.Produces<ReviewDispositionResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

    internal static async Task<IResult> ListReviewQueue(
        [FromQuery] string? ownerId, [FromQuery] string? band, [FromQuery] string? office, [FromQuery] string? minAgeDays,
        [FromQuery] string? pageSize, [FromQuery] string? continuation, HttpContext http, CancellationToken ct)
    {
        Guid? owner = null;
        if (ownerId is not null)
        {
            if (!Guid.TryParse(ownerId, out var parsed) || parsed == Guid.Empty)
                return InvalidReviewRequest("ownerId must be a user id.", http);
            owner = parsed;
        }

        ConfidenceBand? wanted = band?.ToLowerInvariant() switch
        {
            "yellow" => ConfidenceBand.Yellow,
            "red" => ConfidenceBand.Red,
            _ => null,
        };
        if (band is not null && wanted is null)
            return InvalidReviewRequest("band must be yellow or red.", http);

        var officeCode = office?.ToUpperInvariant();
        if (officeCode is not null && !OfficeCodePattern().IsMatch(officeCode))
            return InvalidReviewRequest("office must be a two-letter office code.", http);

        int? age = null;
        if (minAgeDays is not null)
        {
            if (!int.TryParse(minAgeDays, NumberStyles.None, CultureInfo.InvariantCulture, out var days) || days > ReviewQueueService.MaxAgeDays)
                return InvalidReviewRequest($"minAgeDays must be 0 to {ReviewQueueService.MaxAgeDays}.", http);
            age = days;
        }

        if (!TryReadPage(pageSize, continuation, http, out var size, out var invalid))
            return invalid;
        if (ReviewQueueCursor.Holder.Of(http.User) is null)
            return ReviewerUnknown(http);

        try
        {
            var service = http.RequestServices.GetRequiredService<ReviewQueueService>();
            var page = await service.ListAsync(new ReviewQueueFilter(size, continuation, owner, wanted, officeCode, age), http.User, ct);
            return page is null ? InvalidContinuation(http) : Results.Ok(page);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A store or an access check that faults shows nothing: never an empty or a partly checked page.
            LogReviewFault(http, "list", ex);
            return CandidateAuthorization.Unavailable(http);
        }
    }

    internal static async Task<IResult> ExportLabelledExamples(
        [FromQuery] string? pageSize, [FromQuery] string? continuation, HttpContext http, CancellationToken ct)
    {
        if (!TryReadPage(pageSize, continuation, http, out var size, out var invalid))
            return invalid;
        if (ReviewQueueCursor.Holder.Of(http.User) is null)
            return ReviewerUnknown(http);

        try
        {
            var service = http.RequestServices.GetRequiredService<ReviewQueueService>();
            var page = await service.LabelledExamplesAsync(size, continuation, http.User, ct);
            return page is null ? InvalidContinuation(http) : Results.Ok(page);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogReviewFault(http, "export", ex);
            return CandidateAuthorization.Unavailable(http);
        }
    }

    internal static async Task<IResult> GetReviewCard(Guid id, HttpContext http, CancellationToken ct)
    {
        if (CandidateAuthorization.AuthorizedCandidate(http) is not { } candidate || candidate.Id != id)
            return ProblemDetailsHelper.UniformRecordNotFound(http);

        var visible = await http.RequestServices.GetRequiredService<CandidateFactVisibility>().CardAsync(candidate, ReviewerOf(http), http, ct);
        return Results.Ok(ReviewCardBuilder.Card(candidate, http.RequestServices.GetRequiredService<ReviewQueueService>().Today, visible));
    }

    internal static async Task<IResult> ConfirmCandidate(Guid id, HttpContext http, CancellationToken ct)
    {
        if (Closer(http) is not { } reviewer)
            return ReviewerUnknown(http);
        if (CandidateAuthorization.AuthorizedCandidate(http) is not { } checkedCandidate || checkedCandidate.Id != id)
            return ProblemDetailsHelper.UniformRecordNotFound(http);

        return DispositionAnswer(
            await Dispositions(http).ConfirmAsync(id, checkedCandidate.Version, http.User, reviewer, http.TraceIdentifier, ct), http);
    }

    internal static async Task<IResult> CorrectCandidate(Guid id, [FromBody] CandidateCorrectionRequest? body, HttpContext http, CancellationToken ct)
    {
        if (Closer(http) is not { } reviewer)
            return ReviewerUnknown(http);
        if (body is null)
            return InvalidReviewRequest("The request names no correction.", http);
        if (body.Facts is { } facts && facts.Any(f => f is null || !LabelledExampleExporter.IsFactName(f.Name)))
            return InvalidReviewRequest("Each fact needs a name of letters and digits that starts with a small letter.", http);
        if (CandidateAuthorization.AuthorizedCandidate(http) is not { } checkedCandidate || checkedCandidate.Id != id)
            return ProblemDetailsHelper.UniformRecordNotFound(http);

        return DispositionAnswer(
            await Dispositions(http).CorrectAsync(id, checkedCandidate.Version, body, http.User, reviewer, http.TraceIdentifier, ct), http);
    }

    internal static async Task<IResult> ReassignCandidate(Guid id, [FromBody] ReviewReassignRequest? body, HttpContext http, CancellationToken ct)
    {
        if (body?.OwnerId is not { } owner || owner == Guid.Empty)
            return InvalidReviewRequest("The request needs the new ownerId.", http);

        return DispositionAnswer(await Dispositions(http).ReassignAsync(id, owner, http.User, ct), http);
    }

    internal static async Task<IResult> DismissCandidate(Guid id, HttpContext http, CancellationToken ct)
    {
        if (Closer(http) is not { } reviewer)
            return ReviewerUnknown(http);

        return DispositionAnswer(await Dispositions(http).DismissAsync(id, http.User, reviewer, ct), http);
    }

    /// <summary>The reviewer the internal-caller filter published, or null.</summary>
    internal static Guid? ReviewerOf(HttpContext http) => Closer(http);

    private static CandidateDispositions Dispositions(HttpContext http) => http.RequestServices.GetRequiredService<CandidateDispositions>();

    /// <summary>The one mapping of a disposition's result to an HTTP answer.</summary>
    private static IResult DispositionAnswer(DispositionResult result, HttpContext http)
    {
        switch (result.Outcome)
        {
            case DispositionOutcome.Applied or DispositionOutcome.AlreadyDone when result.Candidate is { } candidate:
                return Results.Ok(new ReviewDispositionResponse(
                    candidate.Id,
                    result.Outcome == DispositionOutcome.Applied ? "applied" : "alreadyDone",
                    ReviewQueueStatus.Of(candidate),
                    candidate.OwnerId,
                    result.ActionEventId ?? candidate.ActionEventId));
            case DispositionOutcome.NotFound:
                return ProblemDetailsHelper.UniformRecordNotFound(http);
            case DispositionOutcome.Conflict:
                return ReviewProblem(StatusCodes.Status409Conflict, result.Code ?? GateCodes.Conflict,
                    "The candidate changed while this was applied. Read it again and retry.", http);
            case DispositionOutcome.Refused:
                var status = result.Code switch
                {
                    GateCodes.Dismissed or GateCodes.AlreadyConfirmed or GateCodes.KeyHeld => StatusCodes.Status409Conflict,
                    GateCodes.CorrectionInvalid or GateCodes.CandidateInvalid => StatusCodes.Status400BadRequest,
                    _ => StatusCodes.Status422UnprocessableEntity,
                };
                return ReviewProblem(status, result.Code ?? GateCodes.RecordRefused, "The candidate as it stands does not take this.", http);
            default:
                return CandidateAuthorization.Unavailable(http);
        }
    }

    private static IResult ReviewProblem(int status, string code, string detail, HttpContext http) => Results.Problem(
        statusCode: status, detail: detail,
        extensions: new Dictionary<string, object?> { ["errorCode"] = code, ["traceId"] = http.TraceIdentifier });

    private static IResult InvalidReviewRequest(string detail, HttpContext http) =>
        ReviewProblem(StatusCodes.Status400BadRequest, ReviewQueueCodes.InvalidRequest, detail, http);

    private static IResult InvalidContinuation(HttpContext http) =>
        ReviewProblem(StatusCodes.Status400BadRequest, ReviewQueueCodes.InvalidContinuation,
            "The continuation is not one this queue issued to you for this request, or it has expired.", http);

    /// <summary>The internal-caller filter did not publish a reviewer (the route lost it): refuse rather than decide as nobody.</summary>
    private static IResult ReviewerUnknown(HttpContext http) => ProblemDetailsHelper.Forbidden(
        Spaarke.Core.Auth.AuthorizationResult.SystemFailureReasonCode,
        "Who you are could not be verified, so this operation is refused.", http.TraceIdentifier);

    private static bool TryReadPage(string? pageSize, string? continuation, HttpContext http, out int size, out IResult invalid)
    {
        size = ReviewQueueService.DefaultPageSize;
        invalid = Results.Empty;
        if (pageSize is not null
            && (!int.TryParse(pageSize, NumberStyles.None, CultureInfo.InvariantCulture, out size) || size < 1 || size > ReviewQueueService.MaxPageSize))
        {
            invalid = InvalidReviewRequest($"pageSize must be 1 to {ReviewQueueService.MaxPageSize}.", http);
            return false;
        }

        if (continuation is { Length: > ReviewQueueService.MaxContinuationLength })
        {
            invalid = InvalidContinuation(http);
            return false;
        }

        return true;
    }

    private static void LogReviewFault(HttpContext http, string read, Exception ex) =>
        http.RequestServices.GetService<ILogger<ReviewQueueService>>()?
            .LogWarning("[RULES-REVIEW] the {Read} read faulted ({ExceptionType}); nothing is shown. CorrelationId: {CorrelationId}",
                read, ex.GetType().Name, http.TraceIdentifier);

    [GeneratedRegex(@"\A[A-Z]{2}\z", RegexOptions.CultureInvariant)]
    private static partial Regex OfficeCodePattern();
}
