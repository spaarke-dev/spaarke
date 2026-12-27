using Microsoft.Extensions.Logging;

namespace Sprk.Bff.Api.Services.Rules.Intake.Gate;

/// <summary>How a submitted signal ended.</summary>
internal enum IntakeState
{
    /// <summary>A new candidate was stored.</summary>
    Created,

    /// <summary>The signal was merged into an existing candidate (it cites one more source or adds facts).</summary>
    Merged,

    /// <summary>The signal added nothing (a source the candidate already cites): nothing was written.</summary>
    Unchanged,

    /// <summary>The signal or the candidate was refused for good (<see cref="IntakeResult.Code"/>).</summary>
    Refused,

    /// <summary>The store is not available or kept changing; nothing was lost, the channel retries.</summary>
    Unavailable,
}

/// <summary>The result of <see cref="CandidateIntake.SubmitAsync"/>.</summary>
/// <param name="State">How it ended.</param>
/// <param name="Candidate">The candidate that stands for the signal (created, merged into, or already holding it), when there is one.</param>
/// <param name="Code">A stable code for a refusal or an unavailable store.</param>
internal sealed record IntakeResult(IntakeState State, DocketCandidate? Candidate, string? Code = null);

/// <summary>
/// The one entry every channel calls with a resolved, matched signal (spaarke-rules-engine-r1 task 500; FR-28): the gate decides the band
/// (<see cref="CandidateGate"/>), the deduper merges it into the candidate that already holds its key (<see cref="CandidateDeduper"/>), and
/// the store keeps one candidate per key (<see cref="ICandidateStore"/>).
/// </summary>
/// <remarks>
/// <para><b>Background, no person.</b> The channels run in the background (pollers, the email job) as the application; there is no caller to
/// check here. What a person sees is checked at read (<see cref="CandidateDispositions.GetAsync"/>).</para>
/// <para><b>Race.</b> Two channels submitting one event at once: the store's key claim lets one create; the other is told the key is held,
/// reads the holder and merges. A stale replace re-reads and merges again (at most <see cref="MaxAttempts"/> times).</para>
/// <para><b>Nothing is dropped.</b> An oversize payload or an invalid signal is refused with a code, never truncated, so the channel keeps the
/// item (design 9: every ingested item ends in a disposition).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>sprk_event</c> as the row, the signal map's trust. (2) Extension:
/// composes the gate and the deduper over the store seam; no channel has an equivalent. (3) Cost of doing nothing: every channel dedupes, grades
/// and stores for itself (FR-28).</para>
/// </remarks>
internal sealed class CandidateIntake
{
    /// <summary>How many times a submission re-reads after losing a race.</summary>
    internal const int MaxAttempts = 4;

    private readonly ICandidateStore _store;
    private readonly ILogger<CandidateIntake> _logger;

    public CandidateIntake(ICandidateStore store, ILogger<CandidateIntake> logger)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Grades, dedupes and stores one signal.</summary>
    internal async Task<IntakeResult> SubmitAsync(CandidateSignal signal, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(signal);
        if (Problem(signal) is not null)
            return new IntakeResult(IntakeState.Refused, null, GateCodes.CandidateInvalid);

        var incoming = CandidateDeduper.NewCandidate(Guid.NewGuid(), signal, CandidateGate.Decide(signal));
        try
        {
            for (var attempt = 0; attempt < MaxAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                var existing = await _store.FindByKeyAsync(incoming.Key, ct).ConfigureAwait(false);
                if (existing is null)
                {
                    if (!CandidatePayload.Fits(incoming))
                        return Refused(incoming, GateCodes.PayloadTooLarge);

                    var created = await _store.CreateAsync(incoming, ct).ConfigureAwait(false);
                    if (created.Outcome == CandidateStoreOutcome.Created)
                    {
                        _logger.LogInformation("[RULES-INTAKE] candidate {CandidateId} created: band {Band}, channel {Channel}.",
                            created.Candidate?.Id ?? incoming.Id, incoming.ShownBand, incoming.Sources[0].Channel);
                        return new IntakeResult(IntakeState.Created, created.Candidate ?? incoming);
                    }

                    continue; // another channel created it first: read the holder and merge
                }

                var merge = CandidateDeduper.Merge(existing, incoming);
                if (!merge.Changed)
                    return new IntakeResult(IntakeState.Unchanged, existing);
                if (!CandidatePayload.Fits(merge.Candidate))
                    return Refused(merge.Candidate, GateCodes.PayloadTooLarge);

                var replaced = await _store.ReplaceAsync(merge.Candidate, existing.Version, ct).ConfigureAwait(false);
                if (replaced.Outcome == CandidateStoreOutcome.Replaced)
                {
                    _logger.LogInformation("[RULES-INTAKE] candidate {CandidateId} merged: band {Band}, {Sources} sources.",
                        existing.Id, merge.Candidate.ShownBand, merge.Candidate.Sources.Count);
                    return new IntakeResult(IntakeState.Merged, replaced.Candidate ?? merge.Candidate);
                }
            }

            return new IntakeResult(IntakeState.Unavailable, null, GateCodes.Conflict);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The type is logged, never the message (it can name a column value). The channel retries.
            _logger.LogWarning("[RULES-INTAKE] the candidate store faulted ({ExceptionType}); the signal is not lost, the channel retries.", ex.GetType().Name);
            return new IntakeResult(IntakeState.Unavailable, null, GateCodes.Unavailable);
        }
    }

    private IntakeResult Refused(DocketCandidate candidate, string code)
    {
        _logger.LogWarning("[RULES-INTAKE] candidate {CandidateId} refused: {Code}.", candidate.Id, code);
        return new IntakeResult(IntakeState.Refused, null, code);
    }

    /// <summary>Why the signal is not a candidate, or null. Codes and ids only: nothing here depends on client data.</summary>
    private static string? Problem(CandidateSignal signal)
    {
        if (signal.RightId == Guid.Empty
            || !DocketCandidate.IsWellFormedCode(signal.Resolution.ActionTypeCode)
            || !DocketCandidate.IsWellFormedRef(signal.Source.SignalRef)
            || !Enum.IsDefined(signal.Source.Channel)
            || !Enum.IsDefined(signal.Resolution.Method))
        {
            return GateCodes.CandidateInvalid;
        }

        foreach (var fact in signal.Facts)
        {
            if (string.IsNullOrWhiteSpace(fact.Name) || fact.Value is null
                || (fact.Span is { } span && (!DocketCandidate.IsWellFormedRef(span.SourceRef) || span.Start < 0 || span.Length < 0)))
            {
                return GateCodes.CandidateInvalid;
            }
        }

        return null;
    }
}
