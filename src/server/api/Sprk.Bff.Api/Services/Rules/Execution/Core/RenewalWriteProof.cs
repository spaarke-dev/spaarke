using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Services.Rules.Execution.Core;

/// <summary>
/// The right to make ONE write for one renewal period (spaarke-rules-engine-r1 task 405n; uac-r2 2026-12-22): the right's lease was held and the plan's
/// inputs were equal when it was given. It carries what the write must still find: IP's row state, exactly as W3's read returned it, and the version of
/// each Task the caller named.
/// </summary>
/// <remarks>
/// <para><b>Who makes one.</b> Only <see cref="RenewalRightGuard"/> (<c>RenewalWriteProofGuardTests</c>): the constructor is private and
/// <see cref="Give"/> has one caller. It is a class, so there is no <c>with</c> copy.</para>
/// <para><b>One write.</b> <see cref="SpendAsync"/> checks that the proof is for this right, run, rule and period, was not used before, and renews the lease.
/// A lease that is gone stops the write there.</para>
/// </remarks>
internal sealed class RenewalWriteProof
{
    private readonly (Guid Right, Guid Run, string RuleKey, int Period) _for;
    private readonly IpRenewalExpectedRow? _state;
    private readonly IReadOnlyDictionary<Guid, string> _taskVersions;
    private readonly Func<CancellationToken, Task> _confirmLease;
    private readonly Func<CancellationToken, Task<IpRenewalPeriodRowState>> _readRow;
    private int _spent;

    private RenewalWriteProof(
        (Guid Right, Guid Run, string RuleKey, int Period) @for, IpRenewalExpectedRow? state, IReadOnlyDictionary<Guid, string> taskVersions,
        Func<CancellationToken, Task> confirmLease, Func<CancellationToken, Task<IpRenewalPeriodRowState>> readRow)
    {
        _for = @for;
        _state = state;
        _taskVersions = taskVersions;
        _confirmLease = confirmLease;
        _readRow = readRow;
    }

    /// <summary>The guard's own factory. <paramref name="state"/> is null while the renewal switch is off: no period is raised then, and nothing reads its state.</summary>
    internal static RenewalWriteProof Give(
        Guid rightId, Guid runId, string ruleKey, int period, IpRenewalExpectedRow? state, IReadOnlyDictionary<Guid, string> taskVersions,
        Func<CancellationToken, Task> confirmLease, Func<CancellationToken, Task<IpRenewalPeriodRowState>> readRow) =>
        new((rightId, runId, ruleKey, period), state, taskVersions, confirmLease, readRow);

    /// <summary>The version a named Task had before the facts were read, for <see cref="EngineEventUpdate.ExpectedRowVersion"/>.</summary>
    /// <exception cref="InvalidOperationException">The Task was not named when the proof was asked for.</exception>
    public string VersionOf(Guid taskId) =>
        _taskVersions.TryGetValue(taskId, out var version) ? version : throw new InvalidOperationException("The proof holds no version of this Task.");

    /// <summary>Uses the proof, just before the write it is for: renews the lease and gives IP's row state (null: none was read, so the period itself is not raised with it).</summary>
    /// <exception cref="InvalidOperationException">The proof is for another write, or was used before.</exception>
    /// <exception cref="RenewalGuardUnavailableException">The lease is no longer held, or the lease store cannot be reached.</exception>
    public async Task<IpRenewalExpectedRow?> SpendAsync(Guid rightId, Guid runId, string ruleKey, int period, CancellationToken ct)
    {
        if (_for != (rightId, runId, ruleKey, period))
            throw new InvalidOperationException("The proof is for another renewal write.");
        if (Interlocked.Exchange(ref _spent, 1) != 0)
            throw new InvalidOperationException("The proof was used before.");

        await _confirmLease(ct).ConfigureAwait(false);
        return _state;
    }

    /// <summary>
    /// What the period's own row says now: the last read before a Task's create, after <see cref="SpendAsync"/>. An outcome that arrived since the guard's
    /// first read is seen here.
    /// </summary>
    /// <exception cref="RenewalGuardUnavailableException">The row could not be read.</exception>
    public Task<IpRenewalPeriodRowState> ReadPeriodRowAsync(CancellationToken ct) => _readRow(ct);
}

/// <summary>
/// The guard cannot say now whether a renewal write may go on: nothing was written, and the run is retried with <see cref="Code"/> (never a message: the
/// executor logs codes only, ADR-015).
/// </summary>
internal sealed class RenewalGuardUnavailableException : Exception
{
    public RenewalGuardUnavailableException(string code, bool reinstatementUnread = false)
        : base(code) => (Code, ReinstatementUnread) = (code, reinstatementUnread);

    /// <summary>The stable code (<see cref="ExecutorCodes"/>).</summary>
    public string Code { get; }

    /// <summary>
    /// Task 405d: true when what the right's reinstatements leave of the period cannot be said (<see cref="IpReinstatementUnreadException"/>). What the renewal
    /// switch says about a period's row that cannot be read is never said of it: the run is retried in both positions of the switch.
    /// </summary>
    public bool ReinstatementUnread { get; }
}
