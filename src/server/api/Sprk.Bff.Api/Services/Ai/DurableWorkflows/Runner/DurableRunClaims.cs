using Sprk.Bff.Api.Models;

namespace Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;

/// <summary>
/// The claim rules of a durable run row (task 063b; design <c>notes/task-063-design.md</c> §1 "Atomic claim"). The values and rules are
/// intake's (<c>IntakeRunStore</c>, ADR-004 A1 §4, review F1, task 068 #1086), moved unchanged so both runners take and keep a claim the
/// same way.
/// </summary>
/// <remarks>
/// A claim is owned by ONE delivery (<see cref="OwnerFor"/>: the job id plus a per-delivery nonce), so two deliveries of the same message
/// never share a fence. A claim last refreshed less than <see cref="ClaimLease"/> ago by another job is refused; a later delivery of the
/// SAME job takes it over once it is <see cref="OwnerTakeoverAge"/> old (a duplicate send arrives within seconds, a genuine redelivery
/// only after the message lock expired). While a delivery waits on a long step it refreshes the claim every <see cref="Heartbeat"/>
/// (<see cref="DurableRunHeartbeat"/>), so a same-job takeover happens only once the holder stopped heartbeating.
/// </remarks>
public static class DurableRunClaims
{
    /// <summary>Longer than one delivery's worst case (two AI calls and the writes), shorter than the processor's retry window.</summary>
    public static readonly TimeSpan ClaimLease = TimeSpan.FromMinutes(15);

    /// <summary>How old a claim of the same job must be before a later delivery of that job takes it over (the invoice lock's value, #1086).</summary>
    public static readonly TimeSpan OwnerTakeoverAge = TimeSpan.FromMinutes(1);

    /// <summary>The shortest claim heartbeat: one fenced write per beat, so never a tight loop.</summary>
    public static readonly TimeSpan MinHeartbeat = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The longest claim heartbeat: a third of <see cref="OwnerTakeoverAge"/>, so a live holder's claim is never older than the takeover
    /// age even when two refreshes in a row fail (review F1).
    /// </summary>
    public static readonly TimeSpan MaxHeartbeat = OwnerTakeoverAge / 3;

    /// <summary>
    /// The heartbeat interval for a configured number of seconds: not positive → <see cref="MaxHeartbeat"/> (the default, 20 s); otherwise
    /// clamped to [<see cref="MinHeartbeat"/>, <see cref="MaxHeartbeat"/>].
    /// </summary>
    public static TimeSpan Heartbeat(int seconds)
    {
        if (seconds <= 0)
        {
            return MaxHeartbeat;
        }

        var interval = TimeSpan.FromSeconds(seconds);
        return interval < MinHeartbeat ? MinHeartbeat : interval > MaxHeartbeat ? MaxHeartbeat : interval;
    }

    /// <summary>The claim owner of one delivery of <paramref name="jobId"/>: <c>{jobId:N}.{nonce:N}</c>.</summary>
    public static string OwnerFor(Guid jobId) => $"{jobId:N}.{Guid.NewGuid():N}";

    /// <summary>
    /// Whether <paramref name="owner"/> may take over the claim <paramref name="held"/> at <paramref name="now"/>: the same job after
    /// <see cref="OwnerTakeoverAge"/>, another job after <see cref="ClaimLease"/>.
    /// </summary>
    public static bool CanTakeOver(DurableRunClaim held, string owner, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(held);
        var age = now - held.At;
        return string.Equals(JobOf(held.Owner), JobOf(owner), StringComparison.Ordinal) ? age >= OwnerTakeoverAge : age >= ClaimLease;
    }

    /// <summary>The job id part of a claim owner (before the first <c>.</c>).</summary>
    public static string JobOf(string owner) => owner.Split('.')[0];

    /// <summary>A terminal run status (Completed, Failed, Cancelled): the run is never written again except by its own terminal write.</summary>
    public static bool IsTerminalStatus(int? status) =>
        status is (int)ProcessingJobStatus.Completed or (int)ProcessingJobStatus.Failed or (int)ProcessingJobStatus.Cancelled;
}
