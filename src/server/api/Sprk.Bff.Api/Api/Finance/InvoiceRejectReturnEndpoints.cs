using Microsoft.AspNetCore.Mvc;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Services.Finance;

namespace Sprk.Bff.Api.Api.Finance;

/// <summary>
/// Reject and Return to Firm of an invoice (ebilling-r1 task 104; FR-36, FR-30, FR-35; D-34, D-43), ADR-001 (Minimal API), ADR-008 (endpoint
/// filters), ADR-019 (stable codes). Own endpoints file beside <see cref="InvoiceApprovalEndpoints"/> (103).
/// </summary>
/// <remarks>
/// <para><b>Authorization, two layers.</b> (1) The route filter, asked of Dataverse AS THE CALLER and failing closed
/// (<see cref="FinanceAuthorizationFilterExtensions"/>): <c>ebilling.invoice.decide</c> (Write on the invoice). (2) The service resolves the
/// caller's eligibility LIVE from the invoice's core record (<see cref="EligibleApproverResolver"/>), matched on the caller's own contact
/// (EB-D-171): a caller with Write who is not an eligible approver gets 403 <c>ebilling.approver.not_eligible</c> and nothing is written.
/// The kill switch (<c>RequireEbillingEnabled</c>, ADR-018) follows the authorization filter and never replaces it.</para>
/// <para><b>Nothing is trusted from the request but the reason and the note.</b> The decider is the caller's <c>systemuserid</c> resolved from the
/// caller's own token; the decision id is derived from the approval portion, so every attempt by every approver is one decision.</para>
/// <para><b>Status codes.</b> 200 decided or already decided (a repeat is a no-op, <c>alreadyDecided</c>); 400 <c>ebilling.notice_refused</c> (task 132, nothing decided) / <c>ebilling.reason_required</c> /
/// <c>ebilling.reason_too_long</c> / <c>ebilling.note_too_long</c> / <c>ebilling.note_invalid_characters</c> (task 095f-2a); 401; 403 (route, not eligible, identity unproven, or no rights to close the invoice's Signals); 404
/// uniform; 409 (not In Review, held, no or ambiguous approval portion, unknown or already-decided approval, approval changed or claimed by
/// another approver, another decision in progress, transition refused, or <c>ebilling.blocked.other_decision_pending</c> while an Override of the
/// invoice's own submission is recorded but not released, ISS-031); 500 (no single core record, a decision the writer refuses); 503
/// <c>ebilling.disabled</c>, <c>ebilling.invoice.decision_check_unavailable</c> (Dataverse did not answer who the caller is, #5028, or the rights to close the Signals, #5004;
/// this call changed nothing), <c>ebilling.invoice.decision_unavailable</c> (nothing changed) or <c>ebilling.invoice.decision_incomplete</c>
/// (repeat the call to finish).</para>
/// </remarks>
public static class InvoiceRejectReturnEndpoints
{
    public static IEndpointRouteBuilder MapInvoiceRejectReturnEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/finance")
            .RequireAuthorization()
            .RequireInternalFinanceCaller() // step 0 on every /api/finance route (section 5.3, task 099)
            .WithTags("Finance");

        // POST /api/finance/invoices/{invoiceId}/reject - reject the whole invoice (final)
        group.MapPost("/invoices/{invoiceId:guid}/reject", Reject)
            .AddFinanceAuthorizationFilter("ebilling.invoice.decide", FinanceAuthorizationFilter.InvoiceEntitySet, routeKey: "invoiceId")
            .RequireEbillingEnabled()
            .WithName("RejectInvoice")
            .WithSummary("Reject an invoice (final; reason required)")
            .WithDescription(
                "Any one eligible approver rejects the whole invoice. A reason is required (400 ebilling.reason_required). Only from In Review " +
                "(409 otherwise). A reviewer-confirmed firm notice that fails the firm screen is refused (400 ebilling.notice_refused) before anything is decided. Moves the invoice to Rejected (Inactive), sets the approval and records one Decision Record naming the " +
                "approver and the reason. A repeat is a no-op.")
            .Produces<InvoiceDecisionResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // POST /api/finance/invoices/{invoiceId}/return - return the invoice to the firm
        group.MapPost("/invoices/{invoiceId:guid}/return", Return)
            .AddFinanceAuthorizationFilter("ebilling.invoice.decide", FinanceAuthorizationFilter.InvoiceEntitySet, routeKey: "invoiceId")
            .RequireEbillingEnabled()
            .WithName("ReturnInvoice")
            .WithSummary("Return an invoice to the firm (reason required)")
            .WithDescription(
                "Any one eligible approver returns the invoice to the firm to correct and resubmit. A reason is required. Only from In Review " +
                "(409 otherwise). Moves the invoice to Returned to Firm (Inactive), sets the approval and records one Decision Record naming " +
                "the approver and the reason. A repeat is a no-op. The firm's accepted resubmission is linked to this invoice.")
            .Produces<InvoiceDecisionResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return app;
    }

    private static Task<IResult> Reject(
        Guid invoiceId, InvoiceDecisionRequest? body, InvoiceRejectReturnService service, HttpContext httpContext,
        [FromServices] EbillingNotificationEnqueuer? notifications, CancellationToken ct) =>
        DecideAsync(InvoiceDecisionKind.Reject, invoiceId, body, service, httpContext, notifications, ct);

    private static Task<IResult> Return(
        Guid invoiceId, InvoiceDecisionRequest? body, InvoiceRejectReturnService service, HttpContext httpContext,
        [FromServices] EbillingNotificationEnqueuer? notifications, CancellationToken ct) =>
        DecideAsync(InvoiceDecisionKind.Return, invoiceId, body, service, httpContext, notifications, ct);

    private static async Task<IResult> DecideAsync(
        InvoiceDecisionKind kind, Guid invoiceId, InvoiceDecisionRequest? body, InvoiceRejectReturnService service, HttpContext httpContext,
        EbillingNotificationEnqueuer? notifications, CancellationToken ct)
    {
        // The decider is the caller (never request input); an unproven identity is refused before anything is read or written.
        var (caller, unidentified) = await FinanceCaller.IdentifyAsync(
            httpContext, InvoiceRejectReturnCodes.DeciderUnresolved, "Your user could not be identified, so the decision was not recorded.",
            InvoiceRejectReturnCodes.CheckUnavailable, ct);
        if (unidentified is not null)
        {
            return unidentified;
        }

        // Task 132 (EB-D-258): a reviewer-confirmed notice the firm screen refuses (or that is too long) would be dropped by the job with the decision
        // already made and the reviewer told 200. So it is screened HERE, with the job's own code, BEFORE anything is decided: refused, the answer is a
        // 400 with the stable reason code, and nothing is decided or queued. No notice (neither part) is not refused: feed and status only.
        if (!string.IsNullOrWhiteSpace(body?.NoticeSubject) || !string.IsNullOrWhiteSpace(body?.NoticeProse))
        {
            var tracking = await service.ReadTrackingNumberAsync(invoiceId, ct);
            var screen = FirmNoticeProse.ScreenConfirmed(
                body?.NoticeSubject, body?.NoticeProse, tracking is null ? null : FirmNoticeProse.CleanText(tracking));
            if (screen.Refusal is { } reason)
            {
                return InvoiceLineReviewEndpoints.Refused(
                    StatusCodes.Status400BadRequest, InvoiceRejectReturnCodes.NoticeRefused,
                    $"The notice to the firm was not accepted ({reason}). Nothing was decided. Edit the notice and try again.");
            }
        }

        var token = TokenHelper.ExtractBearerTokenOrNull(httpContext);
        var result = kind == InvoiceDecisionKind.Reject
            ? await service.RejectAsync(invoiceId, caller, body?.Reason, body?.Note, token, ct)
            : await service.ReturnAsync(invoiceId, caller, body?.Reason, body?.Note, token, ct);

        if (result.Outcome == InvoiceDecisionOutcome.Decided)
        {
            // Task 132 (FR-39, EB-D-258): tell the firm, once the decision is committed. The reviewer-confirmed notice rides on the job; without it the
            // job sends no email (feed and status only). Never fails the decision: the enqueuer logs and returns.
            if (notifications is not null) await notifications.EnqueueAsync(
                kind == InvoiceDecisionKind.Reject ? EbillingNotificationEvent.InvoiceRejected : EbillingNotificationEvent.ReturnedToFirm,
                EbillingNotificationSubject.Invoice, invoiceId, body?.NoticeSubject, body?.NoticeProse, httpContext.TraceIdentifier);
        }

        return result.Outcome is InvoiceDecisionOutcome.Decided or InvoiceDecisionOutcome.AlreadyDecided
            ? TypedResults.Ok(new InvoiceDecisionResponse(
                result.Outcome == InvoiceDecisionOutcome.Decided ? "decided" : "alreadyDecided",
                kind == InvoiceDecisionKind.Reject ? "Rejected" : "Returned",
                result.DecisionId, result.DecisionRecordId))
            : ToProblem(result, httpContext);
    }

    /// <summary>Maps a refused or unfinished call to one HTTP status and one stable code (ADR-019).</summary>
    internal static IResult ToProblem(InvoiceDecisionResult result, HttpContext httpContext) => result.Outcome switch
    {
        InvoiceDecisionOutcome.InvoiceNotFound => FinanceAuthorizationFilter.UniformRecordNotFound(httpContext),
        InvoiceDecisionOutcome.NotEligible or InvoiceDecisionOutcome.Forbidden =>
            ProblemDetailsHelper.Forbidden(result.Code, result.Detail ?? "Not allowed.", httpContext.TraceIdentifier),
        InvoiceDecisionOutcome.InvalidRequest => InvoiceLineReviewEndpoints.Refused(StatusCodes.Status400BadRequest, result.Code, result.Detail),
        InvoiceDecisionOutcome.Held or InvoiceDecisionOutcome.NotInReview or InvoiceDecisionOutcome.Conflict or InvoiceDecisionOutcome.Busy =>
            InvoiceLineReviewEndpoints.Refused(StatusCodes.Status409Conflict, result.Code, result.Detail),
        InvoiceDecisionOutcome.Failed => InvoiceLineReviewEndpoints.Refused(StatusCodes.Status500InternalServerError, result.Code, result.Detail),
        InvoiceDecisionOutcome.Incomplete => Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            detail: result.Detail,
            extensions: new Dictionary<string, object?>
            {
                ["errorCode"] = result.Code,
                ["decisionId"] = result.DecisionId,
                ["failedStep"] = result.FailedStep,
            }),
        _ => InvoiceLineReviewEndpoints.Refused(StatusCodes.Status503ServiceUnavailable, result.Code, result.Detail),
    };
}

/// <summary>The body of a reject or return: the reason, required (400 <c>ebilling.reason_required</c> without it), and (task 095f-2a,
/// EB-D-236) an optional note of at most 2000 characters (400 <c>ebilling.note_too_long</c> / <c>ebilling.note_invalid_characters</c>).
/// <para>Task 132 (EB-D-258): <paramref name="NoticeSubject"/> and <paramref name="NoticeProse"/> are the OPTIONAL reviewer-confirmed firm notice
/// (the subject and prose the reviewer saw and may have edited on the draft route). When either is given, both must pass the firm screen
/// (<see cref="FirmNoticeProse.ScreenConfirmed"/>, the job's own code) BEFORE the decision, else 400 <c>ebilling.notice_refused</c> and nothing is
/// decided. A passing notice is still never trusted as the notice: the job re-composes through <see cref="FirmNoticeComposer"/> (data inserted by
/// code) and screens again. With neither, no firm email is sent for this decision. They never change a decision that is made.</para></summary>
public sealed record InvoiceDecisionRequest(string? Reason, string? Note = null, string? NoticeSubject = null, string? NoticeProse = null);

/// <summary>200 body: <c>decided</c> (this call decided) or <c>alreadyDecided</c> (a no-op), the invoice's outcome (<c>Rejected</c> or
/// <c>Returned</c>), the decision and its Decision Record (null on a no-op that did not look it up).</summary>
public sealed record InvoiceDecisionResponse(string Outcome, string Decision, Guid? DecisionId, Guid? DecisionRecordId);
