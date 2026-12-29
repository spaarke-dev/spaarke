namespace Sprk.Bff.Api.Services.Communication;

/// <summary>Why a run over an inbound email did not finish (#2625).</summary>
public enum InboundEmailUnfinishedReason
{
    /// <summary>The email is filed, but at least one of its files is not stored.</summary>
    StorageIncomplete,

    /// <summary>Whether the email already has a row could not be read, so nothing was decided.</summary>
    LookupFailed,

    /// <summary>The email has no row, and its run could not be recorded as started, so nothing was written.</summary>
    NotStarted,

    /// <summary>The email has no row: a step before the create, or the create itself, failed (#4717).</summary>
    NotCreated,

    /// <summary>The email has no row, and its message is no longer in the mailbox (#4717). No retry brings it back.</summary>
    MessageGone,

    /// <summary>The email has a row; whether its run finished, or what it had decided, could not be read, so nothing was done.</summary>
    StateUnknown,

    /// <summary>The email has a row; its job was sent again after its markers expired, so whether it is complete is not known (#4825). No
    /// retry can tell.</summary>
    TooOldToResume,

    /// <summary>Another run works on the same email.</summary>
    LockNotAcquired,

    /// <summary>The email is filed at an intake mailbox, but its request or the request's run is not complete (intake-pipeline-r1 task 040).</summary>
    IntakeIncomplete,

    /// <summary>The email is filed at an intake mailbox, but its files may not be copied to a request (task 040): a person must act.</summary>
    IntakeRefused,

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

    /// <summary>One-way name of the sender (<see cref="InboundEmailUnfinishedReason.IntakeRefused"/>): the administrators are told once per
    /// sender and day.</summary>
    public string? SenderHash { get; init; }

    /// <summary>The intake request that may already hold a part of the email (<see cref="InboundEmailUnfinishedReason.IntakeRefused"/>).</summary>
    public Guid? LeftRequestId { get; init; }

    public Guid? CommunicationId { get; }

    /// <summary>How many files are not stored, at most (<see cref="InboundEmailUnfinishedReason.StorageIncomplete"/>): a step that
    /// failed as a whole counts every file it had.</summary>
    public int MissingFiles { get; }

    private static string Describe(InboundEmailUnfinishedReason reason, Guid? communicationId, int missingFiles)
    {
        var text = reason switch
        {
            InboundEmailUnfinishedReason.StorageIncomplete => $"Inbound email filed, but up to {missingFiles} file(s) could not be stored.",
            InboundEmailUnfinishedReason.LookupFailed => "Whether the inbound email is already in Spaarke could not be read.",
            InboundEmailUnfinishedReason.NotStarted => "The inbound email was not processed: its start could not be recorded.",
            InboundEmailUnfinishedReason.NotCreated => "The inbound email was not processed: a step before its record was created failed.",
            InboundEmailUnfinishedReason.MessageGone => "The inbound email left the mailbox before it was processed.",
            InboundEmailUnfinishedReason.StateUnknown =>
                "The inbound email is in Spaarke, but whether its processing finished could not be read.",
            InboundEmailUnfinishedReason.TooOldToResume =>
                "The inbound email is in Spaarke, but its job was sent again too late to finish it; it may be incomplete.",
            InboundEmailUnfinishedReason.IntakeIncomplete => "The inbound email is filed, but its intake request is not complete.",
            InboundEmailUnfinishedReason.IntakeRefused => "The inbound email is filed, but its files may not be copied to an intake request.",
            InboundEmailUnfinishedReason.LockNotAcquired => "Another run is working on the inbound email.",
            _ => "The processing of the inbound email stopped before its end.",
        };
        return communicationId is { } id ? $"{text} Communication: {id:D}" : text;
    }
}
