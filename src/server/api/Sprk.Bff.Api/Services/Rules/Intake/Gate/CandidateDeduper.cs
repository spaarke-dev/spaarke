namespace Sprk.Bff.Api.Services.Rules.Intake.Gate;

/// <summary>The result of merging a signal into a candidate: the candidate and whether anything about it changed.</summary>
/// <param name="Candidate">The merged candidate.</param>
/// <param name="Changed">False when the signal added nothing (a re-poll of a source the candidate already cites): the caller writes nothing.</param>
internal sealed record CandidateMerge(DocketCandidate Candidate, bool Changed);

/// <summary>
/// Cross-channel dedupe (spaarke-rules-engine-r1 task 500; FR-28; design 9.0 step 4): the same event reported by two channels (the feed and the
/// email copy of one office action) is one candidate that cites both sources. The key is right + Action type code + office date
/// (<see cref="CandidateKey"/>).
/// </summary>
/// <remarks>
/// <para><b>What a merge does.</b> Sources and facts are unioned. The band is recomputed from the two: a reason that a source cannot lift by
/// agreeing (a failed post-check, a conflict between two sources' facts: <see cref="GateCodes.HardRed"/>) keeps the candidate red; otherwise
/// the better band wins, because two independent signals that agree on the right, the code and the date corroborate one another (never above
/// yellow: the gate's output is the only input). The resolution method that outranks the other (code, then form, then title, then AI) is kept.</para>
/// <para><b>A terminal candidate</b> (confirmed, corrected or dismissed) only gains sources: a late copy of an Action a person already
/// handled never reopens it or creates a second Action.</para>
/// <para><b>Known limit.</b> When two sources disagree on the office date, the keys differ and two candidates stand; the dual-path
/// mismatch report (design 9.0 step 4: the authenticated feed wins and the difference is shown) is task 510's (<c>DualPathVerifier</c>), not the gate's.</para>
/// </remarks>
internal static class CandidateDeduper
{
    /// <summary>Builds the candidate of a first signal, with the band the gate decided.</summary>
    internal static DocketCandidate NewCandidate(Guid id, CandidateSignal signal, GateDecision decision)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(decision);

        var facts = signal.Facts.ToList();
        var reasons = decision.Reasons.ToList();
        if (HasConflict(facts) && !reasons.Contains(GateCodes.FactsConflict))
            reasons.Add(GateCodes.FactsConflict);

        return new DocketCandidate
        {
            Id = id,
            RightId = signal.RightId,
            RightMatch = signal.RightMatch,
            Resolution = signal.Resolution,
            OfficeDate = signal.OfficeDate,
            Band = reasons.Count == 0 ? decision.Band : ConfidenceBand.Red,
            BandReasons = reasons,
            Sources = [signal.Source],
            Facts = facts,
            SourceDocumentId = signal.SourceDocumentId,
            Plan = signal.Plan,
        };
    }

    /// <summary>Merges <paramref name="incoming"/>'s signal (already gated) into <paramref name="existing"/>. Both name the same key.</summary>
    internal static CandidateMerge Merge(DocketCandidate existing, DocketCandidate incoming)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(incoming);
        var sameKey = existing.Key == incoming.Key;
        if (!sameKey && existing.Original?.Key != incoming.Key)
            throw new ArgumentException("Only candidates with the same key (right, Action type code, office date) merge.", nameof(incoming));

        var sources = existing.Sources.ToList();
        foreach (var source in incoming.Sources)
        {
            if (!sources.Any(s => s.Channel == source.Channel && string.Equals(s.SignalRef, source.SignalRef, StringComparison.Ordinal)))
                sources.Add(source);
        }

        // A terminal candidate, or one a person corrected to another key (the incoming signal is a late copy of the original), only gains sources.
        if (existing.IsTerminal || !sameKey)
            return sources.Count == existing.Sources.Count
                ? new CandidateMerge(existing, false)
                : new CandidateMerge(existing with { Sources = sources }, true);

        var facts = existing.Facts.ToList();
        foreach (var fact in incoming.Facts)
        {
            if (!facts.Any(f => string.Equals(f.Name, fact.Name, StringComparison.Ordinal) && string.Equals(f.Value, fact.Value, StringComparison.Ordinal)))
                facts.Add(fact);
        }

        var hard = existing.BandReasons.Concat(incoming.BandReasons).Where(GateCodes.HardRed.Contains).Distinct(StringComparer.Ordinal).ToList();
        if (HasConflict(facts) && !hard.Contains(GateCodes.FactsConflict))
            hard.Add(GateCodes.FactsConflict);

        ConfidenceBand band;
        IReadOnlyList<string> reasons;
        if (hard.Count > 0)
        {
            band = ConfidenceBand.Red;
            reasons = hard;
        }
        else if (existing.Band == ConfidenceBand.Yellow || incoming.Band == ConfidenceBand.Yellow)
        {
            band = ConfidenceBand.Yellow;
            reasons = [];
        }
        else
        {
            band = ConfidenceBand.Red;
            reasons = existing.BandReasons.Concat(incoming.BandReasons).Distinct(StringComparer.Ordinal).ToList();
        }

        // The code stays as it was first written: the row's claim key and its seal are made of it.
        var resolution = incoming.Resolution.Method < existing.Resolution.Method
            ? incoming.Resolution with { ActionTypeCode = existing.Resolution.ActionTypeCode }
            : existing.Resolution;
        var merged = existing with
        {
            Sources = sources,
            Facts = facts,
            Band = band,
            BandReasons = reasons,
            Resolution = resolution,
            RightMatch = existing.RightMatch == RightMatch.Exact || incoming.RightMatch == RightMatch.Exact ? RightMatch.Exact : RightMatch.Weak,
            Plan = existing.Plan ?? incoming.Plan,
            SourceDocumentId = existing.SourceDocumentId ?? incoming.SourceDocumentId,
        };

        var changed = sources.Count != existing.Sources.Count
                      || facts.Count != existing.Facts.Count
                      || merged.Band != existing.Band
                      || !merged.BandReasons.SequenceEqual(existing.BandReasons, StringComparer.Ordinal)
                      || merged.Resolution != existing.Resolution
                      || merged.RightMatch != existing.RightMatch
                      || (existing.Plan is null && merged.Plan is not null)
                      || (existing.SourceDocumentId is null && merged.SourceDocumentId is not null);
        return new CandidateMerge(changed ? merged : existing, changed);
    }

    /// <summary>Whether two facts of one name carry different values.</summary>
    internal static bool HasConflict(IEnumerable<ExtractedFact> facts) =>
        facts.GroupBy(f => f.Name, StringComparer.Ordinal).Any(g => g.Select(f => f.Value).Distinct(StringComparer.Ordinal).Skip(1).Any());
}
