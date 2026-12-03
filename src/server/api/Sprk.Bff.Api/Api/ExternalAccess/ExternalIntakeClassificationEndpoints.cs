// spaarke-intake-pipeline-r1 task 021c-4 (notes/021c-design.md §1, §3 "Classify", §8) — classify one uploaded document of the caller's
// own service request, for the Front Door's subject picker.
//
// POST /api/v1/external/servicerequests/{id}/documents/{documentId}/classification. Mounted UNDER the shared /api/v1/external group
// (ExternalAccessEndpoints), so it inherits the ExternalCollaboration policy (401 without a token), the CallerPrincipalAuthorizationFilter
// and the workforce ceiling filter; nothing about the group changes here.
//
// Gates, in order, each before any AI call:
//   1. The group's principal filter (inherited) and this route's workforce ceiling: UploadServiceRequestDocument, the upload route's
//      own ceiling (a caller who could not upload the file may not classify it).
//   2. The record gate: ExternalProjectDataEndpoints.RightsForDocumentParentAsync, the same gate the upload route asks, must give
//      Create on the request. A read fault is that gate's own 503. Anything short of Create is the uniform 404 (no data, nothing that
//      tells whether the request exists).
//   3. The intake settings, read inside a try: an invalid value is 503 EXT_INTAKE_SETTINGS_UNREADABLE for this route only.
//   4. The Front Door door: off is 409 EXT_INTAKE_DOOR_OFF.
//   5. The document gate: IntakeRunStore.IsRequesterContentAsync — an active document filed on THIS request and created by THIS
//      caller's contact. Anything else (another requester's file, a run output, an inactive file, a file of another request, an
//      unknown id) is the same uniform 404.
//   6. The request: a request that already has an intake run is 409 EXT_INTAKE_ALREADY_SUBMITTED.
// Then IntakeSubjectClassifier (the one classifier the run's Classify stage uses too) with a 60 s budget. Out of budget, AI switched
// off or any classifier fault is 200 status "unavailable"; no readable text is 200 status "unreadable". The answer is design §8's
// shape only: never the reasoning, never document text. Logs carry ids and exception type names only (ADR-015).
// Rate limit "ai-batch" (an AI call per request).
//
// Component Justification (CLAUDE.md §11): (1) Existing — the upload route's record gate and ceiling, the run's Classify call
// (IntakeSubjectClassifier). (2) Extension — the gates are called, not copied, and the classifier is the run's; this file adds the route
// only. (3) Cost of doing nothing — the requester cannot see which uploaded file is the NDA before submitting (design §8 picker).

using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Api.ExternalAccess.Dtos;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;

namespace Sprk.Bff.Api.Api.ExternalAccess;

/// <summary>Classify one uploaded document of the caller's own service request (task 021c-4). See the file header.</summary>
public static class ExternalIntakeClassificationEndpoints
{
    /// <summary>The classification budget (design §1): past it the answer is <c>unavailable</c>.</summary>
    public static readonly TimeSpan ClassificationBudget = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Registers the classify route on the shared external collaboration group. The group's policy, principal filter and ceiling filter
    /// are inherited; this adds the route only.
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
                "label, confidence, whether it is the request type's document, whether it is suggested, and the source (classifier or " +
                "profile). Only the requester, on a document they uploaded to this request; anyone else, and an unknown id, gets 404. " +
                "409 EXT_INTAKE_DOOR_OFF while the Front Door is off, 409 EXT_INTAKE_ALREADY_SUBMITTED once the request has an intake " +
                "run, 503 when the request or the settings cannot be read.")
            .Produces<ExternalDocumentClassificationDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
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
        if (httpContext.Items[CallerPrincipal.HttpContextItemsKey] is not CallerPrincipal principal)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status500InternalServerError,
                title: "Internal Server Error",
                detail: "Authentication context not available — ensure AddCallerPrincipalAuthorizationFilter is applied");
        }

        // 2. The record gate: the upload route's own, and Create (the caller could upload to this request).
        var (rights, fault, _) = await ExternalProjectDataEndpoints.RightsForDocumentParentAsync(
                principal, ExternalDataService.DocumentParentKind.ServiceRequest, id, dataService, modules, ct, hideInvoices: hideInvoices)
            .ConfigureAwait(false);
        if (fault is not null)
        {
            return fault;
        }

        if (!rights.HasFlag(Spaarke.Dataverse.AccessRights.Create))
        {
            logger.LogWarning("[EXT-INTAKE] Classify refused for contact {ContactId}: no Create on request {RequestId}",
                principal.ContactId, id);
            return ProblemDetailsHelper.UniformRecordNotFound(httpContext);
        }

        // 3. The settings, read here only (a bad value must not fail any other route).
        IntakePipelineOptions options;
        try
        {
            options = intakeOptions.CurrentValue;
        }
        catch (Exception ex)
        {
            logger.LogError("[EXT-INTAKE] Classify of document {DocumentId}: the intake settings could not be read ({ExceptionType})",
                documentId, ex.GetType().Name);
            return Problem(StatusCodes.Status503ServiceUnavailable, "Service Unavailable",
                "Classification is not available right now. Try again later.", ExternalIntakeEndpoints.ErrorIntakeSettingsUnreadable);
        }

        // 4. The door.
        if (!options.IsDoorEnabled(FrontDoorIntake.DoorName))
        {
            return Problem(StatusCodes.Status409Conflict, "Conflict",
                "Document review is not available for requests right now.", ExternalIntakeEndpoints.ErrorDoorOff);
        }

        // 5 and 6. The document gate, then the request's run. A read fault is a retry-able 503 (nothing was classified).
        IntakeRequestSnapshot? request;
        try
        {
            if (!await store.IsRequesterContentAsync(id, documentId, principal.ContactId, ct).ConfigureAwait(false))
            {
                logger.LogWarning(
                    "[EXT-INTAKE] Classify refused for contact {ContactId}: document {DocumentId} is not their active upload to request {RequestId}",
                    principal.ContactId, documentId, id);
                return ProblemDetailsHelper.UniformRecordNotFound(httpContext);
            }

            request = await store.ReadRequestAsync(id, ct).ConfigureAwait(false);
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
                "[EXT-INTAKE] Classified document {DocumentId} on request {RequestId}: {Status} from {Source}, matches {Matches}",
                documentId, id, result.Status, result.Source, result.MatchesRequestType);
            return Results.Ok(ToDto(documentId, result));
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
            }));
        }
    }

    /// <summary>Design §8's body. <c>suggested</c> follows the match for a classifier answer and is always false from the profile.</summary>
    internal static ExternalDocumentClassificationDto ToDto(Guid documentId, IntakeSubjectResult result) => new()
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
        Suggested = result.Source == IntakeSubjectClassifier.SourceClassifier && result.MatchesRequestType,
        Source = result.Source,
    };

    private static IResult Problem(int status, string title, string detail, string errorCode) =>
        Results.Problem(statusCode: status, title: title, detail: detail,
            extensions: new Dictionary<string, object?> { ["errorCode"] = errorCode });
}
