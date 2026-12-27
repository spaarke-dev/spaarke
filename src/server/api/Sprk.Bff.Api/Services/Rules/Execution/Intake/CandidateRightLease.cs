using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Execution.Intake;

/// <summary>
/// One writer of a right's candidate keys at a time (spaarke-rules-engine-r1 task 500b): held while a candidate is created, or its key is changed, from the read of
/// the right's candidates to the write. The caller renews it (<see cref="ConfirmAsync"/>) just before its write.
/// </summary>
/// <remarks>
/// <para><b>Order.</b> It has its own name beside the engine's lease per right (<c>RenewalRightGuard.LeaseIdOf</c>). A path that needs both takes this one first.
/// Both are asked for without waiting: one that is held elsewhere is an answer, "unavailable", so two holders never wait for each other.</para>
/// <para>A lease that is not granted, not renewed, or whose store faults is <see cref="CandidateUnavailableException"/>: nothing is written and the channel retries.</para>
/// </remarks>
internal sealed class CandidateRightLease : IAsyncDisposable
{
    /// <summary>How long the lease is held without being renewed.</summary>
    internal static readonly TimeSpan Duration = TimeSpan.FromMinutes(2);

    private readonly IScheduledJobLease _lease;
    private readonly Guid _rightId;
    private readonly string _token;
    private readonly ILogger _logger;

    private CandidateRightLease(IScheduledJobLease lease, Guid rightId, string token, ILogger logger)
    {
        _lease = lease;
        _rightId = rightId;
        _token = token;
        _logger = logger;
    }

    /// <summary>The lease's name.</summary>
    internal static string IdOf(Guid rightId) => $"rules-candidate-right:{rightId:D}";

    /// <summary>Takes the lease of <paramref name="rightId"/>, or throws.</summary>
    internal static async Task<CandidateRightLease> TakeAsync(IScheduledJobLease lease, Guid rightId, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(lease);
        ScheduledJobLeaseGrant grant;
        try
        {
            grant = await lease.TryAcquireAsync(IdOf(rightId), occurrenceUtc: null, Duration, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw NotHeld(logger, rightId, ex.GetType().Name);
        }

        return grant is { Status: ScheduledJobLeaseStatus.Granted, Token: { } token }
            ? new CandidateRightLease(lease, rightId, token, logger)
            : throw NotHeld(logger, rightId, grant.Status.ToString());
    }

    /// <summary>Renews the lease, or throws.</summary>
    internal async Task ConfirmAsync(CancellationToken ct)
    {
        bool held;
        try
        {
            held = await _lease.RenewAsync(IdOf(_rightId), _token, Duration, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw NotHeld(_logger, _rightId, ex.GetType().Name);
        }

        if (!held)
            throw NotHeld(_logger, _rightId, "lost");
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _lease.ReleaseAsync(IdOf(_rightId), _token, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[RULES-INTAKE] the candidate lease of right {RightId} was not released ({ExceptionType}).", _rightId, ex.GetType().Name);
        }
    }

    private static CandidateUnavailableException NotHeld(ILogger logger, Guid rightId, string why)
    {
        logger.LogWarning("[RULES-INTAKE] the candidate lease of right {RightId} is not held ({Reason}); nothing written.", rightId, why);
        return new CandidateUnavailableException("The candidate lease of the right is not held.");
    }
}
