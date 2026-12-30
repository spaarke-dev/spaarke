namespace Sprk.Bff.Api.Services.Ip.Renewals;

/// <summary>What the engine says about the Tasks of a renewal period: is a person closing one right now?</summary>
internal abstract record IpRenewalCloseInProgressAnswer
{
    private IpRenewalCloseInProgressAnswer()
    {
    }

    /// <summary>No Task of the period is being closed.</summary>
    internal sealed record None : IpRenewalCloseInProgressAnswer;

    /// <summary>A Task of the period is being closed.</summary>
    /// <param name="TaskId">The Task (an <c>sprk_event</c>): its name and the person are shown only to a caller who may read it.</param>
    /// <param name="TaskName">The Task's name, for the person who has to finish it. Never logged.</param>
    /// <param name="PersonId">Who started the close, as a <c>systemuserid</c>.</param>
    /// <param name="Since">When it was started.</param>
    internal sealed record InProgress(Guid TaskId, string TaskName, Guid PersonId, DateTimeOffset Since) : IpRenewalCloseInProgressAnswer;

    /// <summary>It cannot be told now. Never read as <see cref="None"/>.</summary>
    internal sealed record Unavailable : IpRenewalCloseInProgressAnswer;
}

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand (slice S4): the IP-side seam that asks the engine whether a Task of a period is being closed, before a
/// person closes that period by hand.
/// </summary>
/// <remarks><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="IIpRenewalTaskConfirmation"/>. Extension: that one answers about a Task
/// that is closed already, by its id; this one is asked before, by the period. Cost of doing nothing: a period is closed under a Task that somebody is
/// finishing, and the two give it different outcomes. A fault is thrown or answered <see cref="IpRenewalCloseInProgressAnswer.Unavailable"/>; the caller treats
/// both as a retry.</remarks>
internal interface IIpRenewalCloseInProgress
{
    /// <summary>Whether a Task of period <paramref name="periodNumber"/> of right <paramref name="rightId"/>, row <paramref name="renewalId"/>, is being closed.</summary>
    Task<IpRenewalCloseInProgressAnswer> ReadAsync(Guid renewalId, Guid rightId, int periodNumber, CancellationToken ct);
}

/// <summary>The answer until the engine registers its own: it cannot be told, so no period is closed by hand.</summary>
internal sealed class NoEngineRenewalCloseInProgress : IIpRenewalCloseInProgress
{
    /// <inheritdoc />
    public Task<IpRenewalCloseInProgressAnswer> ReadAsync(Guid renewalId, Guid rightId, int periodNumber, CancellationToken ct) =>
        Task.FromResult<IpRenewalCloseInProgressAnswer>(new IpRenewalCloseInProgressAnswer.Unavailable());
}
