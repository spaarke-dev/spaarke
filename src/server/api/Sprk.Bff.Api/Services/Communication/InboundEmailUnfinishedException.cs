namespace Sprk.Bff.Api.Services.Communication;

/// <summary>Why a run over an inbound email did not finish (#2625).</summary>
public enum InboundEmailUnfinishedReason
{
    /// <summary>The email is filed, but at least one of its files is not stored.</summary>
    StorageIncomplete,

    /// <summary>Whether the email already has a row could not be read, so nothing was decided.</summary>
    LookupFailed,

    /// <summary>Another run works on the same email.</summary>
    LockNotAcquired,

    /// <summary>Any other failure after the row was created.</summary>
    Other,
}

/// <summary>
/// #2625: the run over an inbound email stopped before its end. The job is retried and the next run goes on where this one stopped
/// (<c>IncomingCommunicationJobHandler</c>). Not <c>RecordOwnerUnresolvedException</c>, which says that nothing was written.
/// </summary>
/// <remarks>The message is the dead-letter text: fixed wording, the count and the communication's id, never a subject, a sender, a file
/// name or a record name.</remarks>
public sealed class InboundEmailUnfinishedException : Exception
{
    public InboundEmailUnfinishedException(
        InboundEmailUnfinishedReason reason, Guid? communicationId, int missingFiles = 0, Exception? innerException = null)
        : base(Describe(reason, communicationId, missingFiles), innerException)
    {
        Reason = reason;
        CommunicationId = communicationId;
        MissingFiles = missingFiles;
    }

    public InboundEmailUnfinishedReason Reason { get; }

    public Guid? CommunicationId { get; }

    /// <summary>How many files are not stored (<see cref="InboundEmailUnfinishedReason.StorageIncomplete"/>).</summary>
    public int MissingFiles { get; }

    private static string Describe(InboundEmailUnfinishedReason reason, Guid? communicationId, int missingFiles)
    {
        var text = reason switch
        {
            InboundEmailUnfinishedReason.StorageIncomplete => $"Inbound email filed, but {missingFiles} file(s) could not be stored.",
            InboundEmailUnfinishedReason.LookupFailed => "Whether the inbound email is already in Spaarke could not be read.",
            InboundEmailUnfinishedReason.LockNotAcquired => "Another run is working on the inbound email.",
            _ => "The processing of the inbound email stopped before its end.",
        };
        return communicationId is { } id ? $"{text} Communication: {id:D}" : text;
    }
}
