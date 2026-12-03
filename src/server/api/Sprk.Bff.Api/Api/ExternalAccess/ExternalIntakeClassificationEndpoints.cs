// spaarke-intake-pipeline-r1 tasks 021c-4 and 021c-5 (notes/021c-design.md §1, §2, §3 "Classify", §8) — the Front Door review path's two
// routes on the caller's own service request: classify one uploaded document for the subject picker, and submit the ticked documents.
//
// POST /api/v1/external/servicerequests/{id}/documents/{documentId}/classification (021c-4) and
// POST /api/v1/external/servicerequests/{id}/submit (021c-5). Mounted UNDER the shared /api/v1/external group (ExternalAccessEndpoints),
// so they inherit the ExternalCollaboration policy (401 without a token), the CallerPrincipalAuthorizationFilter and the workforce
// ceiling filter; nothing about the group changes here.
//
// Gates, in order, the same for both routes (RequestGateAsync), each before any AI call or write:
//   1. The group's principal filter (inherited) and the route's workforce ceiling. Classify: UploadServiceRequestDocument, the upload
//      route's own ceiling (a caller who could not upload the file may not classify it). Submit: SubmitServiceRequest, the create
//      route's ceiling (uac-r2 ruling: submit completes the requester's own create).
//   2. The record gate: ExternalProjectDataEndpoints.RightsForDocumentParentAsync, the same gate the upload route asks, must give
//      Create on the request. A read fault is that gate's own 503. Anything short of Create is the uniform 404 (no data, nothing that
//      tells whether the request exists).
//   3. The intake settings, read inside a try: an invalid value is 503 EXT_INTAKE_SETTINGS_UNREADABLE for these routes only.
//   4. The Front Door door: off is 409 EXT_INTAKE_DOOR_OFF.
// Submit only: 5. the selection (400 EXT_INTAKE_SUBJECTS_INVALID: 0 or more than IntakePipeline:MaxSubjectsPerRun ids, a repeated id,
//   an assertion naming an unticked document or a second one for a document, a reason whose stored length, IntakeRunState.StoredReasonLength, is over FrontDoorIntake.MaxAssertionReasonLength, 150).
// Then, both: the document gates, on the document (classify) or on EVERY ticked id (submit). First IntakeRunStore.IsRequesterContentAsync —
// an active document filed on THIS request whose creator column, by the upload writer's own creator rule, names THIS caller. Anything
// else (another requester's file, a run output, an inactive file, a file of another request, an unknown id) is the same uniform 404.
// Then the download route's single-document check (ExternalProjectDataEndpoints.IsDocumentReadableUnderAsync: the secure-root rule, the
// document narrowing, invoice hiding): a file the caller could not download is the same uniform 404, and a check that could not be
// decided is 503 EXT_INTAKE_DATAVERSE_UNAVAILABLE. Submit applies it to the requester's other uploads that the run lists as content too
// (FrontDoorIntake.SubmitAsync, mayUseListed): those are left out when refused, and an undecided one makes no run.
// Task 021 review: the classify answer says whether the request type's harness can review the file (IntakeSubjectClassifier
// .IsReviewableAsync, the harness's own file rule: NDA = .docx only), and submit refuses a ticked file it cannot review (400
// EXT_INTAKE_SUBJECTS_INVALID), so one such file never holds the whole run.
//
// Classify: a request that already has an intake run is 409 EXT_INTAKE_ALREADY_SUBMITTED; then IntakeSubjectClassifier (the one
// classifier the run's Classify stage uses too) with a 60 s budget. Out of budget, AI switched off or any classifier fault is 200 status
// "unavailable"; no readable text is 200 status "unreadable". The answer is design §8's shape only: never the reasoning, never document
// text. Rate limit "ai-batch" (an AI call per request).
// Submit: FrontDoorIntake.SubmitAsync starts the request's one run (or, for the same subject set, returns it): 202 { runId }. A
// different set after a run exists is 409 EXT_INTAKE_ALREADY_SUBMITTED; a fault before the run is accounted for is 503
// EXT_INTAKE_DATAVERSE_UNAVAILABLE (retry the same submit). Rate limit "dataverse-query" (the create route's, a write path).
// Logs carry ids, counts and exception type names only (ADR-015); never a requester's note.
//
// Component Justification (CLAUDE.md §11): (1) Existing — the upload route's record gate and ceiling, the run's Classify call
// (IntakeSubjectClassifier), the create route (ExternalIntakeEndpoints). (2) Extension — the gates are called, not copied, and the
// classifier is the run's; the create runs before any upload so it cannot carry a selection. This file adds the routes only.
// (3) Cost of doing nothing — the requester cannot see which uploaded file is the NDA, nor choose what Legal reviews (design §8).

using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Api.ExternalAccess.Dtos;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;

namespace Sprk.Bff.Api.Api.ExternalAccess;

/// <summary>The Front Door review path's classify and submit routes (tasks 021c-4, 021c-5). See the file header.</summary>
public static class ExternalIntakeClassificationEndpoints
{
    /// <summary>The classification budget (design §1): past it the answer is <c>unavailable</c>.</summary>
    public static readonly TimeSpan ClassificationBudget = TimeSpan.FromSeconds(60);

    /// <summary>The submit body cap: a few ids and at most three 150-character notes. Minimal API binds the body before any gate.</summary>
    public const int MaxSubmitBodyBytes = 64 * 1024;

    /// <summary>
    /// Registers the classify and submit routes on the shared external collaboration group. The group's policy, principal filter and
    /// ceiling filter are inherited; this adds the routes only.
    /// </summary>
    public static RouteGroupBuilder MapExternalIntakeClassificationEndpoints(this RouteGroupBuilder externalGroup)
    {
        externalGroup.MapPost("/servicerequests/{id:guid}/documents/{documentId:guid}/classification", ClassifyDocumentAsync)
            .WithName("ClassifyExternalServiceRequestDocument")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.UploadServiceRequestDocument)
            .RequireRateLimiting("ai-batch")
            .WithSummary("Classify one document the caller uploaded to their own service request")
            .WithDescription(
                "The document's type for the Front Door subject picker: status (classified, unreadable or unavailable), type key and " +
                "label, confidence, whether it is the request type's document, whether it is suggested, the source (classifier or " +
                "profile), and whether the request type's review can read the file (reviewable). Only the requester, on a document they uploaded to this request; anyone else, and an unknown id, gets 404. " +
                "409 EXT_INTAKE_DOOR_OFF while the Front Door is off, 409 EXT_INTAKE_ALREADY_SUBMITTED once the request has an intake " +
                "run, 503 when the request or the settings cannot be read.")
            .Produces<ExternalDocumentClassificationDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        externalGroup.MapPost("/servicerequests/{id:guid}/submit", SubmitForReviewAsync)
            .WithName("SubmitExternalServiceRequestForReview")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.SubmitServiceRequest)
            .RequireRateLimiting("dataverse-query")
            .WithMetadata(new RequestSizeLimitAttribute(MaxSubmitBodyBytes))
            .WithSummary("Submit the documents the caller ticked on their own service request for Legal's review")
            .WithDescription(
                "Starts the request's one Front Door intake run with the ticked documents as its subjects (1 to " +
                "IntakePipeline:MaxSubjectsPerRun distinct ids of documents the caller uploaded to this request), and stores the " +
                "optional note on a ticked document as a classifier signal. 202 { runId }; the same set again returns the same run. " +
                "400 EXT_INTAKE_SUBJECTS_INVALID for a bad selection or a file the request type's review cannot read, 404 for a document that is not the caller's own upload to this " +
                "request (and for anyone but the requester), 409 EXT_INTAKE_DOOR_OFF while the Front Door is off, 409 " +
                "EXT_INTAKE_ALREADY_SUBMITTED for a different set once the request has a run, 503 when the request or the settings " +
                "cannot be read or written right now (retry the same submit).")
            .Accepts<SubmitForReviewRequest>("application/json")
            .Produces<SubmitForReviewAcceptedDto>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return externalGroup;
    }

    private static async Task<IResult> ClassifyDocumentAsync(
        Guid id,
        Guid documentId,
        HttpContext httpContext,
        ExternalDataService dataService,
        ExternalModuleRegistry modules,
        [FromServices] ExternalInvoiceHiding? hideInvoices,
        IOptionsMonitor<IntakePipelineOptions> intakeOptions,
        IntakeRunStore store,
        IntakeSubjectClassifier classifier,
        [FromServices] TimeProvider? time,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        // 1–4. The principal, the record gate (Create), the settings, the door.
        var (principal, _, refusal) = await RequestGateAsync(
            "Classify", id, httpContext, dataService, modules, hideInvoices, intakeOptions, logger, ct).ConfigureAwait(false);
        if (refusal is not null)
        {
            return refusal;
        }

        // 5 and 6. The document gate, then the request's run and whether its harness can review the file. A read fault is a retry-able 503
        // (nothing was classified).
        IntakeRequestSnapshot? request;
        var reviewable = false;
        try
        {
            if (!await store.IsRequesterContentAsync(id, documentId, principal!, ct).ConfigureAwait(false))
            {
                logger.LogWarning(
                    "[EXT-INTAKE] Classify refused for contact {ContactId}: document {DocumentId} is not their active upload to request {RequestId}",
                    principal!.ContactId, documentId, id);
                return ProblemDetailsHelper.UniformRecordNotFound(httpContext);
            }

            // Then the download route's single-document check, so a file the caller could not download is not classified either.
            var (readable, faulted) = await MayUseDocumentAsync(id, documentId, principal!, dataService, hideInvoices, logger, ct).ConfigureAwait(false);
            if (faulted)
            {
                logger.LogWarning("[EXT-INTAKE] Classify of document {DocumentId} on request {RequestId}: the document check could not be decided",
                    documentId, id);
                return Problem(StatusCodes.Status503ServiceUnavailable, "Service Unavailable",
                    "The request could not be checked right now. Try again shortly.", ExternalIntakeEndpoints.ErrorDataverseUnavailable);
            }

            if (!readable)
            {
                logger.LogWarning(
                    "[EXT-INTAKE] Classify refused for contact {ContactId}: document {DocumentId} is not readable to them on request {RequestId}",
                    principal!.ContactId, documentId, id);
                return ProblemDetailsHelper.UniformRecordNotFound(httpContext);
            }

            request = await store.ReadRequestAsync(id, ct).ConfigureAwait(false);
            if (request is not null && request.CurrentRunId is null)
            {
                reviewable = await classifier.IsReviewableAsync(IntakeSubjectClassifier.RequestTypeToken(request.RequestType), documentId, ct)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("[EXT-INTAKE] Classify of document {DocumentId} on request {RequestId}: Dataverse unavailable ({ExceptionType})",
                documentId, id, ex.GetType().Name);
            return Problem(StatusCodes.Status503ServiceUnavailable, "Service Unavailable",
                "The request could not be checked right now. Try again shortly.", ExternalIntakeEndpoints.ErrorDataverseUnavailable);
        }

        if (request is null)
        {
            return ProblemDetailsHelper.UniformRecordNotFound(httpContext);
        }

        if (request.CurrentRunId is not null)
        {
            return Problem(StatusCodes.Status409Conflict, "Conflict",
                "This request has already been submitted for review.", ExternalIntakeEndpoints.ErrorAlreadySubmitted);
        }

        // The classification, inside its budget. Any failure but the caller's own cancellation is "unavailable".
        var requestType = IntakeSubjectClassifier.RequestTypeToken(request.RequestType);
        using var budget = new CancellationTokenSource(ClassificationBudget, time ?? TimeProvider.System);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, budget.Token);
        try
        {
            var result = await classifier.ClassifyAsync(requestType, documentId, documentId, linked.Token).ConfigureAwait(false);
            logger.LogInformation(
                "[EXT-INTAKE] Classified document {DocumentId} on request {RequestId}: {Status} from {Source}, matches {Matches}, reviewable {Reviewable}",
                documentId, id, result.Status, result.Source, result.MatchesRequestType, reviewable);
            return Results.Ok(ToDto(documentId, result, reviewable));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("[EXT-INTAKE] Classify of document {DocumentId} on request {RequestId} unavailable ({ExceptionType})",
                documentId, id, ex.GetType().Name);
            return Results.Ok(ToDto(documentId, new IntakeSubjectResult
            {
                Status = IntakeSubjectStatus.Unavailable,
                Source = IntakeSubjectClassifier.SubDomainOf(requestType) is null
                    ? IntakeSubjectClassifier.SourceProfile
                    : IntakeSubjectClassifier.SourceClassifier,
            }, reviewable));
        }
    }

    private static async Task<IResult> SubmitForReviewAsync(
        Guid id,
        SubmitForReviewRequest? body,
        HttpContext httpContext,
        ExternalDataService dataService,
        ExternalModuleRegistry modules,
        [FromServices] ExternalInvoiceHiding? hideInvoices,
        IOptionsMonitor<IntakePipelineOptions> intakeOptions,
        IntakeRunStore store,
        IntakeSubjectClassifier classifier,
        FrontDoorIntake frontDoor,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        // 1–4. The principal, the record gate (Create), the settings, the door: the classify route's gates, in its order.
        var (principal, options, refusal) = await RequestGateAsync(
            "Submit", id, httpContext, dataService, modules, hideInvoices, intakeOptions, logger, ct).ConfigureAwait(false);
        if (refusal is not null)
        {
            return refusal;
        }

        // 5. The selection. Nothing is read or written for a refused one.
        var subjects = body?.SubjectDocumentIds ?? [];
        var assertions = body?.Assertions ?? [];
        if (SelectionProblem(subjects, assertions, options!.EffectiveMaxSubjectsPerRun()) is { } invalid)
        {
            logger.LogInformation("[EXT-INTAKE] Submit refused for request {RequestId}: invalid selection ({Rule}, {SubjectCount} ids, {AssertionCount} notes)",
                id, invalid, subjects.Count, assertions.Count);
            return Problem(StatusCodes.Status400BadRequest, "Bad Request",
                $"Choose between 1 and {options.EffectiveMaxSubjectsPerRun()} different documents you uploaded to this request, with at most one note " +
                $"of up to {FrontDoorIntake.MaxAssertionReasonLength} characters for each.", ExternalIntakeEndpoints.ErrorSubjectsInvalid);
        }

        // 6. The document gate on EVERY ticked id: any refusal is the uniform 404. Then (task 021 review) every ticked file must be one the
        // request type's harness can review, else the selection is invalid (400), checked only on the caller's own uploads so it tells
        // nothing about anyone else's file. A read fault is a retry-able 503 (nothing was written).
        try
        {
            foreach (var documentId in subjects)
            {
                if (!await store.IsRequesterContentAsync(id, documentId, principal!, ct).ConfigureAwait(false))
                {
                    logger.LogWarning(
                        "[EXT-INTAKE] Submit refused for contact {ContactId}: document {DocumentId} is not their active upload to request {RequestId}",
                        principal!.ContactId, documentId, id);
                    return ProblemDetailsHelper.UniformRecordNotFound(httpContext);
                }

                // Then the download route's single-document check on the same id: a ticked file the caller could not download is refused.
                var (readable, faulted) = await MayUseDocumentAsync(id, documentId, principal!, dataService, hideInvoices, logger, ct).ConfigureAwait(false);
                if (faulted)
                {
                    logger.LogWarning("[EXT-INTAKE] Submit on request {RequestId}: the document check of {DocumentId} could not be decided", id, documentId);
                    return Problem(StatusCodes.Status503ServiceUnavailable, "Service Unavailable",
                        "The request could not be checked right now. Try again shortly.", ExternalIntakeEndpoints.ErrorDataverseUnavailable);
                }

                if (!readable)
                {
                    logger.LogWarning(
                        "[EXT-INTAKE] Submit refused for contact {ContactId}: document {DocumentId} is not readable to them on request {RequestId}",
                        principal!.ContactId, documentId, id);
                    return ProblemDetailsHelper.UniformRecordNotFound(httpContext);
                }
            }

            var requestType = IntakeSubjectClassifier.RequestTypeToken((await store.ReadRequestAsync(id, ct).ConfigureAwait(false))?.RequestType);
            foreach (var documentId in subjects)
            {
                if (!await classifier.IsReviewableAsync(requestType, documentId, ct).ConfigureAwait(false))
                {
                    logger.LogInformation("[EXT-INTAKE] Submit refused for request {RequestId}: document {DocumentId} is not a reviewable file",
                        id, documentId);
                    return Problem(StatusCodes.Status400BadRequest, "Bad Request",
                        "Only Word (.docx) files can be reviewed. Untick any other file and submit again.", ExternalIntakeEndpoints.ErrorSubjectsInvalid);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("[EXT-INTAKE] Submit on request {RequestId}: Dataverse unavailable ({ExceptionType})", id, ex.GetType().Name);
            return Problem(StatusCodes.Status503ServiceUnavailable, "Service Unavailable",
                "The request could not be checked right now. Try again shortly.", ExternalIntakeEndpoints.ErrorDataverseUnavailable);
        }

        // 7. The run. The requester's other uploads it lists as content go through the same single-document check (true: list it, false:
        // leave it out, null: not decided, so no run is made).
        var result = await frontDoor.SubmitAsync(
            id, principal!, subjects, assertions.Select(a => new FrontDoorSubjectAssertion(a.DocumentId, a.Reason)).ToList(),
            httpContext.TraceIdentifier,
            async (listedId, token) =>
            {
                var (listedReadable, listedFaulted) = await MayUseDocumentAsync(
                    id, listedId, principal!, dataService, hideInvoices, logger, token).ConfigureAwait(false);
                return listedFaulted ? (bool?)null : listedReadable;
            },
            ct).ConfigureAwait(false);
        logger.LogInformation("[EXT-INTAKE] Submit of request {RequestId}: {Outcome}, run {RunId}", id, result.Outcome, result.RunId);
        return result.Outcome switch
        {
            FrontDoorSubmitOutcome.Accepted => Results.Accepted(value: new SubmitForReviewAcceptedDto { RunId = result.RunId.ToString("D") }),
            FrontDoorSubmitOutcome.AlreadySubmitted => Problem(StatusCodes.Status409Conflict, "Conflict",
                "This request has already been submitted for review with other documents.", ExternalIntakeEndpoints.ErrorAlreadySubmitted),
            FrontDoorSubmitOutcome.OwnerUnresolved => Problem(StatusCodes.Status500InternalServerError, "Internal Server Error",
                "The request could not be submitted for review. Contact your administrator.", ExternalIntakeEndpoints.ErrorOwnerUnresolved),
            _ => Problem(StatusCodes.Status503ServiceUnavailable, "Service Unavailable",
                "The request could not be submitted right now. Try again shortly.", ExternalIntakeEndpoints.ErrorDataverseUnavailable),
        };
    }

    /// <summary>
    /// Gates 1–4 of both routes, in order: the resolved principal, the upload route's record gate with Create (else the uniform 404), the
    /// intake settings read inside a try (503), and the Front Door door (409). Exactly one of the principal (with the settings) and a
    /// refusal is set.
    /// </summary>
    private static async Task<(CallerPrincipal? Principal, IntakePipelineOptions? Options, IResult? Refusal)> RequestGateAsync(
        string action,
        Guid id,
        HttpContext httpContext,
        ExternalDataService dataService,
        ExternalModuleRegistry modules,
        ExternalInvoiceHiding? hideInvoices,
        IOptionsMonitor<IntakePipelineOptions> intakeOptions,
        ILogger logger,
        CancellationToken ct)
    {
        if (httpContext.Items[CallerPrincipal.HttpContextItemsKey] is not CallerPrincipal principal)
        {
            return (null, null, Results.Problem(
                statusCode: StatusCodes.Status500InternalServerError,
                title: "Internal Server Error",
                detail: "Authentication context not available — ensure AddCallerPrincipalAuthorizationFilter is applied"));
        }

        // 2. The record gate: the upload route's own, and Create (the caller could upload to this request).
        var (rights, fault, _) = await ExternalProjectDataEndpoints.RightsForDocumentParentAsync(
                principal, ExternalDataService.DocumentParentKind.ServiceRequest, id, dataService, modules, ct, hideInvoices: hideInvoices)
            .ConfigureAwait(false);
        if (fault is not null)
        {
            return (null, null, fault);
        }

        if (!rights.HasFlag(Spaarke.Dataverse.AccessRights.Create))
        {
            logger.LogWarning("[EXT-INTAKE] {Action} refused for contact {ContactId}: no Create on request {RequestId}",
                action, principal.ContactId, id);
            return (null, null, ProblemDetailsHelper.UniformRecordNotFound(httpContext));
        }

        // 3. The settings, read here only (a bad value must not fail any other route).
        IntakePipelineOptions options;
        try
        {
            options = intakeOptions.CurrentValue;
        }
        catch (Exception ex)
        {
            logger.LogError("[EXT-INTAKE] {Action} on request {RequestId}: the intake settings could not be read ({ExceptionType})",
                action, id, ex.GetType().Name);
            return (null, null, Problem(StatusCodes.Status503ServiceUnavailable, "Service Unavailable",
                "Document review is not available right now. Try again later.", ExternalIntakeEndpoints.ErrorIntakeSettingsUnreadable));
        }

        // 4. The door.
        if (!options.IsDoorEnabled(FrontDoorIntake.DoorName))
        {
            return (null, null, Problem(StatusCodes.Status409Conflict, "Conflict",
                "Document review is not available for requests right now.", ExternalIntakeEndpoints.ErrorDoorOff));
        }

        return (principal, options, null);
    }

    /// <summary>
    /// The download route's single-document check (<see cref="ExternalProjectDataEndpoints.IsDocumentReadableUnderAsync"/>, called, not
    /// copied) for <paramref name="documentId"/> under the service request: the secure-root rule, the document narrowing and invoice hiding.
    /// <c>Faulted</c> is a decision that could not be made (never a refusal); <c>Readable</c> is only ever true when it is not faulted.
    /// </summary>
    private static async Task<(bool Readable, bool Faulted)> MayUseDocumentAsync(
        Guid requestId,
        Guid documentId,
        CallerPrincipal caller,
        ExternalDataService dataService,
        ExternalInvoiceHiding? hideInvoices,
        ILogger logger,
        CancellationToken ct)
    {
        var document = await dataService.GetDocumentParentAndNameAsync(
            ExternalDataService.DocumentParentKind.ServiceRequest, documentId, ct).ConfigureAwait(false);
        var (readable, invoiceFaulted) = await ExternalProjectDataEndpoints.IsDocumentReadableUnderAsync(
            document, documentId, requestId, caller, dataService, ct, hideInvoices, logger).ConfigureAwait(false);
        return (readable && !invoiceFaulted, invoiceFaulted);
    }

    /// <summary>The selection rule that refuses the submit body (design §8), or null when it is valid. A rule name, never a value.</summary>
    internal static string? SelectionProblem(IReadOnlyList<Guid> subjects, IReadOnlyList<SubjectAssertionRequest?> assertions, int maxSubjects)
    {
        if (subjects.Count == 0 || subjects.Count > maxSubjects)
        {
            return "count";
        }

        if (subjects.Distinct().Count() != subjects.Count)
        {
            return "duplicate";
        }

        var noted = new HashSet<Guid>();
        foreach (var assertion in assertions)
        {
            if (assertion is null || !subjects.Contains(assertion.DocumentId))
            {
                return "assertion-not-ticked";
            }

            if (!noted.Add(assertion.DocumentId))
            {
                return "assertion-repeated";
            }

            // The stored measure of the trimmed note (IntakeRunState.StoredReasonLength: its JSON form, a quote counts two), so a note this
            // accepts is stored whole and BoundReason never cuts it.
            if (assertion.Reason?.Trim() is { Length: > 0 } note && IntakeRunState.StoredReasonLength(note) > FrontDoorIntake.MaxAssertionReasonLength)
            {
                return "reason-too-long";
            }
        }

        return null;
    }

    /// <summary>
    /// Design §8's body. <c>suggested</c> follows the match for a classifier answer, is always false from the profile, and is false for a
    /// file the request type's harness cannot review (task 021 review: such a file is never pre-ticked).
    /// </summary>
    internal static ExternalDocumentClassificationDto ToDto(Guid documentId, IntakeSubjectResult result, bool reviewable) => new()
    {
        DocumentId = documentId.ToString("D"),
        Status = result.Status switch
        {
            IntakeSubjectStatus.Classified => "classified",
            IntakeSubjectStatus.Unreadable => "unreadable",
            _ => "unavailable",
        },
        TypeKey = result.TypeKey,
        TypeLabel = result.TypeLabel,
        Confidence = result.Confidence,
        MatchesRequestType = result.MatchesRequestType,
        Suggested = result.Source == IntakeSubjectClassifier.SourceClassifier && result.MatchesRequestType && reviewable,
        Source = result.Source,
        Reviewable = reviewable,
    };

    private static IResult Problem(int status, string title, string detail, string errorCode) =>
        Results.Problem(statusCode: status, title: title, detail: detail,
            extensions: new Dictionary<string, object?> { ["errorCode"] = errorCode });
}
