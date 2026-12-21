namespace Sprk.Bff.Api.Services.Ip.Renewals;

/// <summary>What the engine says about a renewal Task W5's outcome entry names.</summary>
internal enum IpRenewalTaskConfirmationAnswer
{
    /// <summary>The engine confirms it: an engine-stamped, app-created (K3) due or grace Task of this right and period, closed Completed.</summary>
    Known,

    /// <summary>Not confirmed (any other Task, or no engine to ask). W5 refuses the outcome.</summary>
    NotKnown,
}

/// <summary>
/// spaarke-ip-module-r1 task 064a (rules-engine R2, uac-r2): the IP-side seam through which W5's outcome entry has the engine confirm the closed
/// due-date Task, never trusting its caller. The engine's implementation (the <c>IEngineRunConfirmation</c> pattern, task 406) answers
/// <see cref="IpRenewalTaskConfirmationAnswer.Known"/> only when the Task is K3 (engine-stamped and app-created), its <c>sprk_engineright</c>
/// is <paramref name="rightId"/>, the member key its intent key binds is <c>period:N/due</c> or <c>period:N/grace</c> with
/// N = <paramref name="periodNumber"/>, and it is closed Completed.
/// </summary>
/// <remarks>Component justification (CLAUDE.md §11): (1) Existing: <c>IEngineRunConfirmation</c> (an engine run, not a Task). (2) Extension:
/// that seam confirms a run, not a renewal Task, and is the engine's; IP needs its own port so the BFF's IP code does not reach into the engine's
/// task store. (3) Cost of doing nothing: W5's outcome entry would be decided by its caller pin alone (rules-engine R2 TRUST flag).
/// A fault is thrown, and W5 answers Unavailable.</remarks>
internal interface IIpRenewalTaskConfirmation
{
    /// <summary>Whether the engine confirms Task <paramref name="taskEventId"/> as a Completed due or grace Task of the right and period.</summary>
    Task<IpRenewalTaskConfirmationAnswer> VerifyAsync(Guid taskEventId, Guid rightId, int periodNumber, CancellationToken ct);
}

/// <summary>
/// The stub registered until the engine provides the seam: it confirms nothing, so W5's outcome entry refuses every call
/// (<c>ip_renewal.task_unconfirmed</c>). The outcome entry's caller pin is empty meanwhile, so nothing calls it in production.
/// </summary>
internal sealed class NoEngineRenewalTaskConfirmation : IIpRenewalTaskConfirmation
{
    /// <inheritdoc />
    public Task<IpRenewalTaskConfirmationAnswer> VerifyAsync(Guid taskEventId, Guid rightId, int periodNumber, CancellationToken ct) =>
        Task.FromResult(IpRenewalTaskConfirmationAnswer.NotKnown);
}
