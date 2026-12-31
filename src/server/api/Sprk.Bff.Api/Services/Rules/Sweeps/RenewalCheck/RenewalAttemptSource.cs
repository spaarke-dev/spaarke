namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// spaarke-rules-engine-r1 task 405l: where the renewal check learns the newest attempt of each period that was planned again. A period is planned
/// again only since task 405s; until then no period has an attempt, and the answer is an empty list.
/// </summary>
/// <remarks>
/// <para>A read that faults is thrown. The reader answers "could not check" for that right, never "none".</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: none reads attempts. (2) Extension: <c>RunRecorder</c> knows runs and no attempts, and the
/// attempts are task 405s's to define. (3) Cost of doing nothing: <see cref="RenewalComparisonInput.NewestAttempts"/> would have no source, and the task that adds
/// attempts would have to change the reader.</para>
/// </remarks>
/// <param name="read">The read of one right and slot, by period; null: no period was planned again.</param>
internal sealed class RenewalAttemptSource(
    Func<Guid, string, CancellationToken, Task<IReadOnlyDictionary<int, RenewalAttempt>>>? read = null)
{
    private static readonly IReadOnlyDictionary<int, RenewalAttempt> None = new Dictionary<int, RenewalAttempt>();

    /// <summary>The newest attempt of each period of the right and slot that was planned again; empty when none was. A fault is thrown.</summary>
    internal async Task<IReadOnlyDictionary<int, RenewalAttempt>> ReadAsync(Guid rightId, string slot, CancellationToken ct) =>
        read is null
            ? None
            : await read(rightId, slot, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("The attempts of the right were not answered.");
}
