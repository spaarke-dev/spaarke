using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;

namespace Sprk.Bff.Api.Api.Rules;

// The ReviewQueue area of the docketing rules engine (spaarke-rules-engine-r1 task 501; FR-28, FR-29, design 7.3):
//   GET  /api/rules/review-queue                       the waiting yellow and red candidates of rights the caller can read, one page.
//   GET  /api/rules/review-queue/{id}                  one candidate's card: sources, evidence spans, facts, plan preview.
//   POST /api/rules/review-queue/{id}/preview          what a confirm or a correct would bring: the Tasks of the Action's plan; writes nothing.
//   POST /api/rules/review-queue/{id}/confirm          records the candidate's Action once; its evaluation creates the Tasks.
//   POST /api/rules/review-queue/{id}/correct          stores the correction beside the original, then confirms the corrected Action.
//   POST /api/rules/review-queue/{id}/reassign         moves a waiting candidate to another reviewer who can read the right.
//   POST /api/rules/review-queue/{id}/dismiss          ends a waiting candidate; creates nothing.
//   GET  /api/rules/review-queue/labelled-examples     corrected candidates as labelled examples, without identifiers or values.
//   GET  /api/rules/review-queue/attention             what a docketing administrator has to look at: ids and codes, of rights the caller can read.
// Authorization (ADR-008, ADR-003; notes/task-501-review-queue.md): the /api/rules group requires sign-in (401). Then, AS THE CALLER and fail closed:
//   1. every route but the export and the attention list: internal callers only (task 422's filter, RequireInternalCallerAsync), which publishes the reviewer.
//   2. {id} routes: the caller must read the candidate's right (RequireReadableCandidate): a missing and an unreadable candidate are the one 404.
//   3. the four dispositions: the caller must also write the right (RequireWritableCandidate): Read without Write is a 403.
//      confirm, correct and the preview of either (RequireConfirmableCandidate) also need the ordinary event create's check on the right and every fact value readable.
//   Fact values on the card follow their source (CandidateFactVisibility).
//   list: each candidate is checked in ReviewQueueService.ListAsync. export and attention list: the "SystemAdmin" policy and the docketing administrator marker.
//      attention list: each case's right is also checked, in ReviewQueueService.AttentionAsync.
// Dispositions go through CandidateDispositions only. Errors are ProblemDetails with a stable errorCode (ADR-019); logs carry ids and codes (ADR-015).
public static partial class RulesEndpoints
{
    private const string VersionRule =
        " Body: version, as the card gave it (400 without it); 409 rules.candidate.conflict when the candidate has changed since, and nothing is changed: read the card again. A repeat of a decision that is already stored is answered as such whatever version it names.";

    /// <summary>What both confirming routes say about <c>leaveOut</c> (task 408b-2).</summary>
    private static readonly string LeaveOutRule =
        $" leaveOut, optional: the Tasks of the Action's plan that are not created, each with taskId, dueDate (as shown) and reason, at most {TaskChoiceDoor.MaxTasks}. The person who sends it is who decided. It is checked before anything is stored: 422 {GateCodes.ChoiceNotAvailable} where Tasks cannot be left out, 400 {GateCodes.ChoiceInvalid} or {GateCodes.ChoiceDuplicate}, 409 {GateCodes.ChoiceNotAsPlanned} when a Task is not in the plan as it is now, 422 {GateCodes.ChoiceReasonNeeded}, 409 {GateCodes.ChoiceTooLate} when the Action is recorded already, 422 {GateCodes.ChoiceOwnerNotDecided}, 503 {GateCodes.ChoiceUnavailable}. A repeat of a decision that is stored changes nothing of it: 200 alreadyDone.";

    static partial void RegisterReviewQueueRoutes(RouteGroupBuilder group)
    {
        group.MapGet("/review-queue", ListReviewQueue)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .WithName("ListRulesReviewQueue")
            .WithSummary("The docket candidates waiting for review")
            .WithDescription("Internal users only. Yellow and red candidates that wait for a person, of rights the caller can read, oldest first. Filters: ownerId, band (yellow|red), office (two-letter code), minAgeDays; pageSize 1-100 (default 25). Pass the continuation back, with the same filters and within 15 minutes, for the next page; it is returned when another candidate follows, or when the read stopped at its row budget (the page may then hold fewer than pageSize items). incomplete is true when a read check faulted and those candidates are not listed. No total is returned. status is open or finishing (confirmed, the Action not yet recorded). A candidate from an office feed is shown, and filtered, as red. needsOwner marks a waiting candidate without a reviewer. 503 rules.candidate.unavailable when candidates cannot be read.")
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

        group.MapGet("/review-queue/attention", ListAttention)
            .RequireAuthorization("SystemAdmin")
            .RequireDocketingAdministrator()
            .WithName("ListRulesReviewAttention")
            .WithSummary("Docket candidates a docketing administrator has to look at")
            .WithDescription("Rules administrators only. The cases of rights the caller can read, by candidate: candidateId (null for officeAnswerWaiting only), kind, reason (a code, when there is one) and rightId. kind: deleted (the candidate's row was deleted before it was decided; check the right), confirmationStopped (a confirmation could not be finished; the card says why and what can be decided), rowRefused (the row was changed and cannot be used, and no candidate of its right can be added; put it back or delete it), reviewerCannotRead (reassign it), eventNotTold (an office event joined a candidate that was already decided; check the right), choiceNotUsed (a confirmation was finished with other Tasks than the person decided; check the Tasks of its Action), officeAnswerWaiting (an answer of an office about the right could not be saved for more than 7 days; check the office's record). A case goes when its cause is gone; deleted, eventNotTold and choiceNotUsed stay. notAllShown says that there is something the caller cannot open, never how much or of which right. pageSize 1-100 candidates (default 25) and continuation. 503 rules.candidate.unavailable when the cases cannot be read.")
            .Produces<AttentionPage>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/review-queue/{id:guid}", GetReviewCard)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .RequireReadableCandidate()
            .WithName("GetRulesReviewCard")
            .WithSummary("One docket candidate's review card")
            .WithDescription("Internal users only; the caller needs Read on the candidate's right. Sources, evidence spans, facts with their grounding, and the stored plan labelled as a preview. A fact value is shown only when the caller can read the email or document it was read from, or typed it in a correction (otherwise valueState withheld, with no span, and the plan body and hash with it). A source reference and the source document id are returned only when the caller can read them. Evidence text is withheld: the spans carry positions only. method and confidence are null for a candidate from an office feed. The reviewer is checked when the card is opened (reviewerState): assigned; none, with needsOwner while it waits; or unknown, when the check did not answer. version is what a disposition of this card sends back. stopReason is null while a finishing candidate is being finished; otherwise its confirmation was stopped: right_changed, right_closed, right_gone, tries_spent, no_person, action_deleted, action_not_found, or stopped for any other reason. A finishing candidate that was stopped can be confirmed again. An open one waits for a decision again, and can also be corrected or dismissed.")
            .Produces<ReviewCard>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/review-queue/{id:guid}/preview", PreviewCandidate)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .RequireConfirmableCandidate()
            .WithName("PreviewRulesCandidate")
            .WithSummary("What confirming a docket candidate would bring")
            .WithDescription("Internal users only; the caller needs what confirm needs. Writes nothing. Body: version, as the card gave it; actionTypeCode and/or officeDate, optional: the values a correct would send, of which the preview is then made. tasks: the Tasks of the Action's plan, made now from what the caller can read, with taskId and dueDate as leaveOut takes them, name, taskClass, canBeLeftOut, reasonRequired and alternative (the side of a renewal period, of which one at most is created). canLeaveOut false: Tasks cannot be left out here, and leaveOut is refused. stays: everything else the plan does, by kind and key; none of it can be left out. laterTasks, by block (taskIds): the Tasks a later event may bring. With a set of Tasks left out, one never comes when the set has a Task of its onMissOrOutcomeOf or onCompletionDateOf, or every Task of the block; when the set has only others of the block, it comes only while another Task of the block is open. unavailableFacts: the names of the facts that are not known or that the caller cannot read; what depends on them may be missing. The evaluation after the confirm decides which Tasks are created."
                + $" 409 {GateCodes.Dismissed} or {GateCodes.AlreadyConfirmed} when there is nothing left to decide, 503 {GateCodes.ChoiceUnavailable} when the plan cannot be made now; the other refusals are those of confirm and correct, and 409 {GateCodes.Conflict} when the candidate has changed since that version: read the card again.")
            .Produces<TaskChoicePreview>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/review-queue/{id:guid}/confirm", ConfirmCandidate)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .RequireConfirmableCandidate()
            .WithName("ConfirmRulesCandidate")
            .WithSummary("Confirm a docket candidate")
            .WithDescription($"Internal users only; the caller needs Write on the candidate's right, what creating an event under it needs, and every fact value readable (403 rules.review.source_withheld). Records the candidate's Action once and queues its evaluation, which creates the Tasks: the answer carries the Action's id. A repeat is a 200 alreadyDone with the same id. 409 rules.candidate.action_exists, with actionEventIds, when Actions of the same type and date that the caller can read are already on the right: nothing is recorded. To record a further one, repeat the call with exactly those ids (any order), as knownActionEventIds. The right is read again on every call: 409 with the current actionEventIds when they are not the ones named, also when ids are named and none is found (actionEventIds is then empty). 503 rules.candidate.unavailable when they cannot all be read, or are more than {FactResolverCandidateAccess.MaxActions}."
                + LeaveOutRule + VersionRule)
            .ProducesDisposition();

        group.MapPost("/review-queue/{id:guid}/correct", CorrectCandidate)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .RequireConfirmableCandidate()
            .WithName("CorrectRulesCandidate")
            .WithSummary("Correct a docket candidate and confirm it")
            .WithDescription("Internal users only; the caller needs what confirm needs, and each span in the body names a source part they can read; a fact may be typed without one. Body: actionTypeCode, officeDate and/or facts (the whole list); at least one. The original is kept beside the correction, then the corrected Action is recorded as by confirm. knownActionEventIds as for confirm, for the corrected type and date. When another correction was stored before, that one stands and the values of this call are not applied: 409 rules.candidate.earlier_correction once it is recorded, 503 rules.candidate.finishing until then."
                + LeaveOutRule + VersionRule)
            .ProducesDisposition();

        group.MapPost("/review-queue/{id:guid}/reassign", ReassignCandidate)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .RequireWritableCandidate()
            .WithName("ReassignRulesCandidate")
            .WithSummary("Move a docket candidate to another reviewer")
            .WithDescription("Internal users only; the caller needs Write on the candidate's right. Body: ownerId, an internal user who may review it (422 rules.candidate.assignee_invalid otherwise, also for the current reviewer; the answer does not say why). 503 rules.candidate.unavailable when that could not be told: try again."
                + VersionRule)
            .ProducesDisposition();

        group.MapPost("/review-queue/{id:guid}/dismiss", DismissCandidate)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .RequireWritableCandidate()
            .WithName("DismissRulesCandidate")
            .WithSummary("Dismiss a docket candidate")
            .WithDescription("Internal users only; the caller needs Write on the candidate's right. Ends a waiting candidate and creates nothing."
                + VersionRule)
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

    internal static async Task<IResult> ListAttention(
        [FromQuery] string? pageSize, [FromQuery] string? continuation, HttpContext http, CancellationToken ct)
    {
        if (!TryReadPage(pageSize, continuation, http, out var size, out var invalid))
            return invalid;
        if (ReviewQueueCursor.Holder.Of(http.User) is null)
            return ReviewerUnknown(http);

        try
        {
            var service = http.RequestServices.GetRequiredService<ReviewQueueService>();
            var page = await service.AttentionAsync(size, continuation, http.User, ct);
            return page is null ? InvalidContinuation(http) : Results.Ok(page);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogReviewFault(http, "attention", ex);
            return CandidateAuthorization.Unavailable(http);
        }
    }

    internal static async Task<IResult> GetReviewCard(Guid id, HttpContext http, CancellationToken ct)
    {
        if (CandidateAuthorization.AuthorizedCandidate(http) is not { } candidate || candidate.Id != id)
            return ProblemDetailsHelper.UniformRecordNotFound(http);

        var visible = await http.RequestServices.GetRequiredService<CandidateFactVisibility>().CardAsync(candidate, ReviewerOf(http), http, ct);
        var queue = http.RequestServices.GetRequiredService<ReviewQueueService>();
        return Results.Ok(ReviewCardBuilder.Card(candidate, queue.Today, visible, await queue.ReviewerAsync(candidate, ct)));
    }

    internal static async Task<IResult> PreviewCandidate(Guid id, [FromBody] CandidatePreviewRequest? body, HttpContext http, CancellationToken ct)
    {
        if (Closer(http) is not { } reviewer)
            return ReviewerUnknown(http);
        if (CandidateAuthorization.AuthorizedCandidate(http) is not { } checkedCandidate || checkedCandidate.Id != id)
            return ProblemDetailsHelper.UniformRecordNotFound(http);
        if (!ReviewVersion.TryRead(body?.Version, checkedCandidate, out var version))
            return VersionMissing(http);

        var (refusal, preview) = await Dispositions(http).PreviewAsync(id, version, body!, http.User, reviewer, ct);
        return preview is not null ? Results.Ok(preview)
            : refusal!.Outcome == DispositionOutcome.Unavailable
                ? ReviewProblem(StatusCodes.Status503ServiceUnavailable, GateCodes.ChoiceUnavailable, "The plan of the Action cannot be shown now. Nothing was changed. Try again.", http)
                : DispositionAnswer(refusal, http);
    }

    internal static async Task<IResult> ConfirmCandidate(Guid id, [FromBody] CandidateConfirmRequest? body, HttpContext http, CancellationToken ct)
    {
        if (Closer(http) is not { } reviewer)
            return ReviewerUnknown(http);
        if (CandidateAuthorization.AuthorizedCandidate(http) is not { } checkedCandidate || checkedCandidate.Id != id)
            return ProblemDetailsHelper.UniformRecordNotFound(http);
        if (!ReviewVersion.TryRead(body?.Version, checkedCandidate, out var version))
            return VersionMissing(http);

        return DispositionAnswer(
            await Dispositions(http).ConfirmAsync(id, version, http.User, reviewer, http.TraceIdentifier, ct, body?.KnownActionEventIds, body?.LeaveOut), http);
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
        if (!ReviewVersion.TryRead(body.Version, checkedCandidate, out var version))
            return VersionMissing(http);

        return DispositionAnswer(
            await Dispositions(http).CorrectAsync(id, version, body, http.User, reviewer, http.TraceIdentifier, ct), http);
    }

    internal static async Task<IResult> ReassignCandidate(Guid id, [FromBody] ReviewReassignRequest? body, HttpContext http, CancellationToken ct)
    {
        if (body?.OwnerId is not { } owner || owner == Guid.Empty)
            return InvalidReviewRequest("The request needs the new ownerId.", http);
        if (CandidateAuthorization.AuthorizedCandidate(http) is not { } checkedCandidate || checkedCandidate.Id != id)
            return ProblemDetailsHelper.UniformRecordNotFound(http);
        if (!ReviewVersion.TryRead(body.Version, checkedCandidate, out var version))
            return VersionMissing(http);

        return DispositionAnswer(await Dispositions(http).ReassignAsync(id, version, owner, http.User, ct), http);
    }

    internal static async Task<IResult> DismissCandidate(Guid id, [FromBody] ReviewDismissRequest? body, HttpContext http, CancellationToken ct)
    {
        if (Closer(http) is not { } reviewer)
            return ReviewerUnknown(http);
        if (CandidateAuthorization.AuthorizedCandidate(http) is not { } checkedCandidate || checkedCandidate.Id != id)
            return ProblemDetailsHelper.UniformRecordNotFound(http);
        if (!ReviewVersion.TryRead(body?.Version, checkedCandidate, out var version))
            return VersionMissing(http);

        return DispositionAnswer(await Dispositions(http).DismissAsync(id, version, http.User, reviewer, ct), http);
    }

    /// <summary>The reviewer the internal-caller filter published, or null.</summary>
    internal static Guid? ReviewerOf(HttpContext http) => Closer(http);

    private static CandidateDispositions Dispositions(HttpContext http) => http.RequestServices.GetRequiredService<CandidateDispositions>();

    /// <summary>The one mapping of a disposition's result to an HTTP answer.</summary>
    private static IResult DispositionAnswer(DispositionResult result, HttpContext http)
    {
        // For a correct that met an earlier stored one: a refusal or a conflict is about that one.
        var notApplied = result.EarlierCorrectionStands
            ? " An earlier correction of this candidate was stored, and this answer is about that one. The values you just sent were not applied." : string.Empty;
        switch (result.Outcome)
        {
            case DispositionOutcome.Applied or DispositionOutcome.AlreadyDone when result.EarlierCorrectionStands:
                return ReviewProblem(StatusCodes.Status409Conflict, GateCodes.EarlierCorrection,
                    "An earlier correction of this candidate is stored and recorded. The values you just sent were not applied.", http);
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
                    "The candidate changed while this was applied. Read it again and retry." + notApplied, http);
            case DispositionOutcome.Refused when result.Code == GateCodes.NotPermitted:
                return ReviewProblem(StatusCodes.Status403Forbidden, GateCodes.NotPermitted,
                    "You cannot record an event under this candidate's right, so you cannot confirm or correct it.", http);
            case DispositionOutcome.Refused when result.Code == GateCodes.DateOnRight:
                var field = result.RightDateColumn == IpCreatingActionColumns.RightNationalPhaseEntryDate ? "national phase entry date" : "filing date";
                return ReviewProblem(StatusCodes.Status422UnprocessableEntity, GateCodes.DateOnRight,
                    $"This date is entered on the right itself, in its {field}, not confirmed here.{notApplied}", http);
            case DispositionOutcome.Refused when result.Code == GateCodes.RightClosed:
                return ReviewProblem(StatusCodes.Status422UnprocessableEntity, GateCodes.RightClosed,
                    "The right is closed. Nothing was recorded. If the Action should be recorded, the right must be reopened first." + notApplied, http);
            case DispositionOutcome.Refused or DispositionOutcome.Unavailable when ChoiceProblem(result.Code) is { } problem:
                return ReviewProblem(problem.Status, result.Code!, problem.Detail + " Nothing was stored." + notApplied, http);
            case DispositionOutcome.Refused when result.Code == GateCodes.AssigneeInvalid:
                // One text for every cause: it does not say why.
                return ReviewProblem(StatusCodes.Status422UnprocessableEntity, GateCodes.AssigneeInvalid,
                    "That person cannot be made the reviewer of this candidate. Choose another person.", http);
            case DispositionOutcome.Refused when result is { Code: GateCodes.ActionExists, ActionEventIds: { } existing }:
                return Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    detail: existing.Count == 0
                        ? "The request names Actions in knownActionEventIds, and none of this type and date was found. Repeat it without them to record the candidate's Action."
                        : "The Actions in actionEventIds, of this type and date, are already on the right. Dismiss the candidate, correct it, or record a further Action by naming exactly these in knownActionEventIds.",
                    extensions: new Dictionary<string, object?>
                    {
                        ["errorCode"] = GateCodes.ActionExists,
                        ["actionEventIds"] = existing,
                        ["traceId"] = http.TraceIdentifier,
                    });
            case DispositionOutcome.Refused:
                var status = result.Code switch
                {
                    GateCodes.Dismissed or GateCodes.AlreadyConfirmed or GateCodes.KeyHeld => StatusCodes.Status409Conflict,
                    GateCodes.CorrectionInvalid or GateCodes.CandidateInvalid => StatusCodes.Status400BadRequest,
                    _ => StatusCodes.Status422UnprocessableEntity,
                };
                return ReviewProblem(status, result.Code ?? GateCodes.RecordRefused, "The candidate as it stands does not take this." + notApplied, http);
            case DispositionOutcome.Unavailable when result is { EarlierCorrectionStands: true, Candidate.IsFinishing: true }:
                return ReviewProblem(StatusCodes.Status503ServiceUnavailable, GateCodes.Finishing,
                    "An earlier correction is stored and is being finished. The values you just sent were not applied.", http);
            case DispositionOutcome.Unavailable when result.Candidate is { IsFinishing: true }:
                return ReviewProblem(StatusCodes.Status503ServiceUnavailable, GateCodes.Finishing,
                    "The decision is stored and is being finished. Do not enter it again.", http);
            default:
                return ReviewProblem(StatusCodes.Status503ServiceUnavailable, GateCodes.Unavailable,
                    "The review queue is not available, and it is not known whether this was applied. Read the candidate again before you do anything else.", http);
        }
    }

    /// <summary>What the answer says when the Tasks to leave out were not taken (task 408b-2); null for any other code.</summary>
    private static (int Status, string Detail)? ChoiceProblem(string? code) => code switch
    {
        GateCodes.ChoiceNotAvailable => (StatusCodes.Status422UnprocessableEntity, "Tasks cannot be left out here yet. Send the request without leaveOut."),
        GateCodes.ChoiceInvalid => (StatusCodes.Status400BadRequest,
            $"leaveOut takes at most {TaskChoiceDoor.MaxTasks} Tasks, each with its taskId and its dueDate (yyyy-MM-dd), and a reason of at most {TaskChoiceDoor.MaxReasonLength} characters."),
        GateCodes.ChoiceNotAsPlanned => (StatusCodes.Status409Conflict, "The Tasks in leaveOut are not in the plan as it is now. Look at the plan again."),
        GateCodes.ChoiceReasonNeeded => (StatusCodes.Status422UnprocessableEntity, "A Task in leaveOut can only be left out with a reason."),
        GateCodes.ChoiceDuplicate => (StatusCodes.Status400BadRequest, "leaveOut names a Task twice."),
        GateCodes.ChoiceTooLate => (StatusCodes.Status409Conflict, "The candidate's Action is recorded already, so no Task can be left out any more. Send the request without leaveOut."),
        GateCodes.ChoiceOwnerNotDecided => (StatusCodes.Status422UnprocessableEntity, "It is not decided who will own the Action, so what is left out could not be kept."),
        GateCodes.ChoiceUnavailable => (StatusCodes.Status503ServiceUnavailable, "The plan that leaveOut is checked against cannot be made now. Try again."),
        _ => null,
    };

    private static IResult ReviewProblem(int status, string code, string detail, HttpContext http) => Results.Problem(
        statusCode: status, detail: detail,
        extensions: new Dictionary<string, object?> { ["errorCode"] = code, ["traceId"] = http.TraceIdentifier });

    private static IResult InvalidReviewRequest(string detail, HttpContext http) =>
        ReviewProblem(StatusCodes.Status400BadRequest, ReviewQueueCodes.InvalidRequest, detail, http);

    private static IResult VersionMissing(HttpContext http) =>
        InvalidReviewRequest("The request needs the version of the card it decides on.", http);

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
