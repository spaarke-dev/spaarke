using Sprk.Bff.Api.Models.Jobs;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Sprk.Bff.Api.Services.SystemAlerts;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>Why "send again" is refused for a message (<see cref="HeldEmail.SendAgainRefusal"/>).</summary>
public static class HeldEmailRefusal
{
    /// <summary>The e-mail is filed and its markers have expired, so another run cannot tell what is missing. Complete it by hand, then remove it.</summary>
    public const string TooOld = "HELD_EMAIL_TOO_OLD";

    /// <summary>The message is not a job for an inbound e-mail, so it would only come back. Remove it.</summary>
    public const string NotAnEmailJob = "HELD_EMAIL_NOT_AN_EMAIL_JOB";
}

/// <summary>
/// One message in the dead-letter queue of the communication queue, as the administrators see it (admin-monitoring-list-r1 FR-22). Ids,
/// a time and codes only: never the stored error text, a sender or a subject (ADR-015).
/// </summary>
/// <param name="ReasonCode">A code on the closed list in <see cref="From"/>, or <see cref="UnknownReason"/>.</param>
/// <param name="CommunicationId">The record of the e-mail, when the run that failed knew one. Null does not prove that there is none.</param>
/// <param name="Held">False for an e-mail that had left the mailbox before its first delivery: nobody has to do anything, and it does not count.</param>
/// <param name="SendAgainRefusal">Null when the message can be sent again, else a code of <see cref="HeldEmailRefusal"/>.</param>
public sealed record HeldEmail(
    long SequenceNumber,
    DateTimeOffset EnqueuedOn,
    Guid? JobId,
    string? CorrelationId,
    string ReasonCode,
    Guid? CommunicationId,
    bool Held,
    string? SendAgainRefusal)
{
    /// <summary>The application property with the reason code of the run that failed, on a message with the dead-letter reason <c>Poisoned</c>.</summary>
    public const string ReasonProperty = "HeldReason";

    /// <summary>The application property with the id of the communication the e-mail is filed as.</summary>
    public const string CommunicationIdProperty = "HeldCommunicationId";

    /// <summary>The owner of the record that the e-mail names could not be decided, so nothing was written.</summary>
    public const string RecordOwnerUnresolvedReason = "RecordOwnerUnresolved";

    /// <summary>The job does not say which message of which mailbox it is about.</summary>
    public const string InvalidPayloadReason = "InvalidPayload";

    /// <summary>The message carries a reason that is not on the list. Its text is not shown.</summary>
    public const string UnknownReason = "Unknown";

    private const string Poisoned = "Poisoned";

    private static readonly HashSet<string> RunReasons =
        new(Enum.GetNames<InboundEmailUnfinishedReason>(), StringComparer.Ordinal) { RecordOwnerUnresolvedReason, InvalidPayloadReason };

    /// <summary>The reasons of <see cref="CommunicationJobProcessor"/>, and the two that Service Bus itself gives.</summary>
    private static readonly HashSet<string> QueueReasons = new(StringComparer.Ordinal)
    {
        Poisoned, "MaxRetriesExceeded", "ProcessingError", "InvalidFormat",
        DeadLetterQueueService.WrongQueueReason, DeadLetterQueueService.LeftMailboxReason,
        "TTLExpiredException", "MaxDeliveryCountExceeded",
    };

    /// <summary>Every reason code a held e-mail can have, <see cref="UnknownReason"/> not included.</summary>
    internal static IEnumerable<string> HeldReasonCodes => RunReasons.Concat(QueueReasons).Except([DeadLetterQueueService.LeftMailboxReason]);

    public static HeldEmail From(DlqMessage message, DateTimeOffset now)
    {
        var enqueuedOn = new DateTimeOffset(DateTime.SpecifyKind(message.EnqueuedTime, DateTimeKind.Utc));
        var reason = ReasonOf(message);
        var communicationId = Guid.TryParse(TextOf(message, CommunicationIdProperty), out var id) && id != Guid.Empty ? id : (Guid?)null;
        var isEmailJob = message.Job?.JobType == IncomingCommunicationJobHandler.JobTypeName
            && message.DeadLetterReason != DeadLetterQueueService.WrongQueueReason;

        // Counted from the first day of the e-mail's job, which a message sent again keeps: a failed run renews only some of its markers, and
        // without the others another run would end as complete with parts missing. The time on the queue counts for a job without that day.
        // A message without a communication id may still be filed; the run itself then refuses it when no marker is left (#4825).
        var tooLate = now - InboundRun.MarkerRetention;
        var tooOld = reason == nameof(InboundEmailUnfinishedReason.TooOldToResume)
            || (communicationId is not null && (enqueuedOn <= tooLate || message.Job?.CreatedAt <= tooLate));

        // A body that is not a job reads as one with ids made up at the reading.
        var job = string.IsNullOrEmpty(message.Job?.JobType) ? null : message.Job;

        return new HeldEmail(
            message.SequenceNumber,
            enqueuedOn,
            job?.JobId,
            SystemAlertState.TechnicalIdOrNull(job?.CorrelationId),
            reason,
            communicationId,
            Held: message.DeadLetterReason != DeadLetterQueueService.LeftMailboxReason,
            SendAgainRefusal: !isEmailJob ? HeldEmailRefusal.NotAnEmailJob : tooOld ? HeldEmailRefusal.TooOld : null);
    }

    private static string ReasonOf(DlqMessage message)
    {
        if (message.DeadLetterReason == Poisoned && TextOf(message, ReasonProperty) is { } runReason && RunReasons.Contains(runReason))
        {
            return runReason;
        }

        return message.DeadLetterReason is { } reason && QueueReasons.Contains(reason) ? reason : UnknownReason;
    }

    private static string? TextOf(DlqMessage message, string property) =>
        message.Properties.TryGetValue(property, out var value) ? value as string : null;
}
