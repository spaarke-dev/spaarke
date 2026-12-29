using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Models.Jobs;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Api.Admin;

/// <summary>
/// The 200 body of the list, oldest first. <see cref="NextFromSequenceNumber"/> is null only when the queue was read to its end; else pass it
/// as <c>fromSequenceNumber</c> for the next page.
/// </summary>
public sealed record HeldEmailListDto(IReadOnlyList<HeldEmail> Emails, long? NextFromSequenceNumber);

/// <summary>
/// The admin commands for held inbound e-mail (admin-monitoring-list-r1 FR-22): list the messages in the dead-letter queue of the
/// communication queue, send one again, remove one. The queue is the source of truth; nothing is stored elsewhere.
/// </summary>
/// <remarks>
/// <para><b>Authorization (ADR-008).</b> The whole group is <c>RequireAuthorization("SystemAdmin")</c>, as
/// <see cref="IntakeRunsAdminEndpoints"/>.</para>
/// <para><b>Data (ADR-015).</b> Answers and logs carry <see cref="HeldEmail"/> fields only: ids, a time and codes.</para>
/// <para><b>ProblemDetails (ADR-019).</b> Every answer other than success carries an <c>errorCode</c> and the <c>correlationId</c>.</para>
/// <para>Component Justification (CLAUDE.md §11): (1) Existing: <see cref="IntakeRunsAdminEndpoints"/> lists and sends only messages with an
/// intake run id. (2) Extension: the queue service is extended; the intake routes are about runs, which a held e-mail has not. (3) Cost of
/// doing nothing: the alert <c>communications:held</c> gives a number, and nobody can see or settle the e-mails behind it.</para>
/// </remarks>
public static class HeldEmailAdminEndpoints
{
    /// <summary>There is no separate communication queue on this environment, or it could not be read.</summary>
    public const string UnavailableCode = "HELD_EMAIL_UNAVAILABLE";

    public const string NotFoundCode = "HELD_EMAIL_NOT_FOUND";

    /// <summary>The message is in the queue but could not be taken from it: another action holds it, or too many messages are before it.</summary>
    public const string BusyCode = "HELD_EMAIL_BUSY";

    /// <summary>
    /// Sending again was not confirmed. The message is still in the queue unless another action settled it, and a copy may have been sent:
    /// Service Bus can take the copy and then fail to remove the message.
    /// </summary>
    public const string SendFailedCode = "HELD_EMAIL_SEND_FAILED";

    public const string InvalidRequestCode = "HELD_EMAIL_INVALID_REQUEST";

    /// <summary>The caller has no Entra object id, so the log could not say who removed the message.</summary>
    public const string CallerUnknownCode = "HELD_EMAIL_CALLER_UNKNOWN";

    internal const int DefaultTop = 100;
    internal const int MaxTop = 200;

    public static IEndpointRouteBuilder MapHeldEmailAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app
            .MapGroup("/api/admin/communications/held")
            .RequireAuthorization("SystemAdmin")
            .WithTags("Admin Held Email");

        group.MapGet("", ListAsync)
            .WithName("AdminHeldEmailList")
            .WithSummary("List the held inbound e-mails")
            .WithDescription("The messages in the dead-letter queue of the communication queue, oldest first: sequence number, time, job id, correlation id, reason code and, when known, the communication id. `held` is false for an e-mail that had left the mailbox before its first delivery (nothing to do). `sendAgainRefusal` says why a message cannot be sent again. `top` (default 100, at most 200) and `fromSequenceNumber` page the list; `nextFromSequenceNumber` is null when the end was reached.")
            .Produces<HeldEmailListDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/{sequenceNumber:long}/send-again", SendAgainAsync)
            .WithName("AdminHeldEmailSendAgain")
            .WithSummary("Send one held e-mail again")
            .WithDescription("Puts the message back on the communication queue as a first attempt and takes it out of the list. If it fails again it comes back with a new sequence number. 409 HELD_EMAIL_TOO_OLD for an e-mail that is filed and first came in 14 days ago or more: complete it by hand, then remove it. 409 HELD_EMAIL_NOT_AN_EMAIL_JOB for a message that is not about an e-mail.")
            .Produces<HeldEmail>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapDelete("/{sequenceNumber:long}", RemoveAsync)
            .WithName("AdminHeldEmailRemove")
            .WithSummary("Remove one held e-mail from the queue")
            .WithDescription("Deletes the message from the dead-letter queue; it cannot be brought back. The e-mail in the mailbox and its record do not change. The application log keeps who removed which message.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return app;
    }

    private static async Task<IResult> ListAsync(
        HttpContext http,
        DeadLetterQueueService queues,
        TimeProvider time,
        [FromQuery] string? top,
        [FromQuery] string? fromSequenceNumber,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        if (!IntakeRunsAdminEndpoints.TryParsePositive(top, DefaultTop, MaxTop, out var limit)
            || !IntakeRunsAdminEndpoints.TryParseSequence(fromSequenceNumber, out var from))
        {
            return Problem(http, StatusCodes.Status400BadRequest, "Invalid Request", InvalidRequestCode,
                "top must be a whole number of 1 or more, and fromSequenceNumber a whole number of 0 or more.");
        }

        if (queues.CommunicationQueueName is null)
        {
            return NoQueue(http);
        }

        try
        {
            var (messages, next) = await queues.ListCommunicationMessagesAsync(limit, from, cancellationToken).ConfigureAwait(false);
            var now = time.GetUtcNow();
            return Results.Ok(new HeldEmailListDto(messages.Select(message => HeldEmail.From(message, now)).ToList(), next));
        }
        catch (Exception ex) when (IntakeRunsAdminEndpoints.ServiceBusFault(ex, cancellationToken))
        {
            return Unreadable(http, logger, ex);
        }
    }

    private static async Task<IResult> SendAgainAsync(
        HttpContext http,
        ClaimsPrincipal user,
        long sequenceNumber,
        DeadLetterQueueService queues,
        TimeProvider time,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        if (queues.CommunicationQueueName is not { } queue)
        {
            return NoQueue(http);
        }

        try
        {
            if (await queues.GetMessageAsync(sequenceNumber, cancellationToken, queue).ConfigureAwait(false) is not { } message)
            {
                return NotFound(http);
            }

            var email = HeldEmail.From(message, time.GetUtcNow());
            switch (email.SendAgainRefusal)
            {
                case HeldEmailRefusal.TooOld:
                    return Problem(http, StatusCodes.Status409Conflict, "Conflict", HeldEmailRefusal.TooOld,
                        "This e-mail is filed, but it is too late to complete it by sending it again. Complete it by hand, then remove it from this list.");
                case not null:
                    return Problem(http, StatusCodes.Status409Conflict, "Conflict", email.SendAgainRefusal,
                        "This message is not a job for an inbound e-mail, so sending it again does not help. Remove it from this list.");
            }

            // Not the request's token: a caller who goes away must not stop this between the send and the removal, which would leave both.
            var sent = await queues.RedriveMessagesAsync(
                new RedriveRequest { SequenceNumbers = [sequenceNumber], MaxMessages = 1 }, CancellationToken.None, queue).ConfigureAwait(false);
            if (sent.SuccessCount != 1)
            {
                return Problem(http, StatusCodes.Status503ServiceUnavailable, "Service Unavailable", SendFailedCode,
                    "It is not certain that the message was sent again. Read the list again before you retry; an e-mail that is already complete is not processed twice.");
            }

            LogAction(logger, "sent again", CallerResolution.ResolveObjectId(user), email);
            return Results.Json(email, statusCode: StatusCodes.Status202Accepted);
        }
        catch (Exception ex) when (IntakeRunsAdminEndpoints.ServiceBusFault(ex, cancellationToken))
        {
            return Unreadable(http, logger, ex);
        }
    }

    private static async Task<IResult> RemoveAsync(
        HttpContext http,
        ClaimsPrincipal user,
        long sequenceNumber,
        DeadLetterQueueService queues,
        TimeProvider time,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        if (CallerResolution.ResolveObjectId(user) is not { } caller)
        {
            return Problem(http, StatusCodes.Status401Unauthorized, "Unauthorized", CallerUnknownCode,
                "Your user could not be identified, so nothing was removed.");
        }

        if (queues.CommunicationQueueName is not { } queue)
        {
            return NoQueue(http);
        }

        try
        {
            if (await queues.GetMessageAsync(sequenceNumber, cancellationToken, queue).ConfigureAwait(false) is not { } message)
            {
                return NotFound(http);
            }

            // Before the call: Service Bus can remove the message and then fail to answer, and the log must still say who did it.
            var email = HeldEmail.From(message, time.GetUtcNow());
            LogAction(logger, "removal started", caller, email);

            // Not the request's token: a caller who goes away must not hide how the removal ended.
            if (!await queues.RemoveMessageAsync(sequenceNumber, queue, CancellationToken.None).ConfigureAwait(false))
            {
                return Problem(http, StatusCodes.Status409Conflict, "Conflict", BusyCode,
                    "The message could not be taken from the queue. Another action may be using it: read the list again and retry.");
            }

            LogAction(logger, "removed", caller, email);
            return Results.NoContent();
        }
        catch (Exception ex) when (IntakeRunsAdminEndpoints.ServiceBusFault(ex, cancellationToken))
        {
            return Unreadable(http, logger, ex);
        }
    }

    private static void LogAction(ILogger logger, string action, string? caller, HeldEmail email) => logger.LogInformation(
        "Held e-mail {Action} by oid={Oid}: sequence number {SequenceNumber}, job {JobId}, reason {ReasonCode}, communication {CommunicationId}",
        action, caller ?? "(unknown)", email.SequenceNumber, email.JobId, email.ReasonCode, email.CommunicationId);

    private static IResult NoQueue(HttpContext http) =>
        Problem(http, StatusCodes.Status503ServiceUnavailable, "Service Unavailable", UnavailableCode,
            "This environment has no separate queue for inbound e-mail.");

    private static IResult NotFound(HttpContext http) =>
        Problem(http, StatusCodes.Status404NotFound, "Not Found", NotFoundCode, "No message with that sequence number is in the queue.");

    private static IResult Unreadable(HttpContext http, ILogger logger, Exception ex)
    {
        // The exception text can name the entity and the namespace: log the type only.
        logger.LogError("The held e-mails could not be read or settled ({ExceptionType})", ex.GetType().Name);
        return Problem(http, StatusCodes.Status503ServiceUnavailable, "Service Unavailable", UnavailableCode,
            "The queue could not be reached right now. Read the list again before you retry.");
    }

    private static IResult Problem(HttpContext http, int status, string title, string code, string detail) =>
        Results.Problem(title: title, detail: detail, statusCode: status, extensions: new Dictionary<string, object?>
        {
            ["errorCode"] = code,
            ["correlationId"] = http.TraceIdentifier,
        });
}
