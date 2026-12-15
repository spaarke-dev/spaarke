using System.Globalization;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Intake.DualPath;

/// <summary>
/// Dual-path verification (spaarke-rules-engine-r1 task 510; FR-34; design 9.0 step 4, 9.1 step 5): when two independent paths produce a candidate
/// for the same Action (the feed and the email, or the email and its document, or the deterministic signal map and the AI interpreter), compare
/// what they read and what the engine computed from it, and say whether the evidence agrees. Conflicting sources never pass as one candidate.
/// </summary>
/// <remarks>
/// <para><b>Same Action is the caller's claim.</b> The dedupe key includes the office date (<see cref="CandidateKey"/>, D-500-6), so two paths that
/// disagree on the date stand as two candidates and cannot be found by key. The channel or job that knows they describe one office action
/// (the same source document, the same office reference) hands the two candidates here; this type does not pair candidates.</para>
/// <para><b>Agreement</b> (right, Action type code, office date, every fact both extracted, and the computed plans when both have one) merges the
/// two through <see cref="CandidateDeduper.Merge"/>: one candidate citing both sources, the band the deduper gives (yellow when either path was
/// yellow and none failed a post-check or conflicts, otherwise red), and <see cref="DualPathVerdict.Marker"/> set. <b>Agreement never produces green:
/// the result's band is a <see cref="ConfidenceBand"/>, which has no such member.</b></para>
/// <para><b>Disagreement</b> is red, with both values in <see cref="DualPathVerdict.Differences"/> and as conflicting facts on the candidate
/// (<see cref="GateCodes.FactsConflict"/> is recomputed from them on every later merge, so a third signal cannot lift the candidate back to
/// yellow). The authoritative path's right, code and date stand on it: a deterministic reading over an AI reading, then the feed over third-party
/// data, email and request (design 9.0 step 4: "the authenticated feed wins, and the mismatch is shown"). Disagreement about the right itself
/// carries an escalation note.</para>
/// <para><b>Deterministic.</b> Pure over the two candidates: no clock, no store, no AI model call, no logging (the values are client data,
/// ADR-015). The same two candidates give the same verdict whichever is passed first.</para>
/// <para><b>Known limits.</b> Fact values are compared as exact trimmed text, so two spellings of one date in an extracted fact read as a
/// difference (red: the safe direction). A fact only one path extracted is not compared. The stated-period-versus-computed check of design 9.1
/// step 5 is not here (it needs the Action type's stated-period fact and the response member of the plan; see the task notes).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the task 500 deduper (the merge on agreement is its merge), the
/// candidate contract, <c>PlanJson</c> (the plan reader). (2) Extension: a comparison step on top of them, in its own folder; the deduper cannot do
/// it because its key holds the office date and it unions facts without reporting a plan or right conflict. (3) Cost of doing nothing: conflicting
/// sources pass silently as one candidate, or as two that nobody connects (FR-34).</para>
/// </remarks>
internal sealed class DualPathVerifier
{
    /// <summary>Verifies the two readings and returns the one candidate that stands for them. Order of the arguments does not matter.</summary>
    /// <exception cref="ArgumentException">The two are the same candidate, or one has no source.</exception>
    internal DualPathVerdict Verify(DocketCandidate first, DocketCandidate second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        if (first.Id == second.Id)
            throw new ArgumentException("A candidate cannot be verified against itself.", nameof(second));
        if (first.Sources.Count == 0 || second.Sources.Count == 0)
            throw new ArgumentException("A candidate cites at least one source.", first.Sources.Count == 0 ? nameof(first) : nameof(second));

        var (authoritative, other) = Order(first, second);
        var found = Compare(authoritative, other, out var planCompared);
        var differences = found.Select(f => f.Difference).ToList();
        var outcome = found.Count == 0 ? DualPathOutcome.Agreed : found.Min(f => f.Kind);
        var terminal = authoritative.IsTerminal ? authoritative : other.IsTerminal ? other : null;

        DocketCandidate candidate;
        if (terminal is not null)
        {
            // A candidate a person already handled is never reopened or rewritten: an agreeing copy only adds its source (the deduper's rule),
            // a conflicting one is reported in the verdict and changes nothing.
            candidate = outcome == DualPathOutcome.Agreed
                ? CandidateDeduper.Merge(terminal, ReferenceEquals(terminal, authoritative) ? other : authoritative).Candidate
                : terminal;
        }
        else
        {
            candidate = outcome == DualPathOutcome.Agreed
                ? CandidateDeduper.Merge(authoritative, other).Candidate
                : Disagreed(authoritative, other, found);
        }

        return new DualPathVerdict(
            outcome,
            candidate,
            differences,
            SideOf(authoritative),
            SideOf(other),
            outcome == DualPathOutcome.Agreed ? DualPathCodes.AgreedMarker : null,
            outcome == DualPathOutcome.RightDiffers ? DualPathCodes.RightDiffersNote : null,
            planCompared);
    }

    /// <summary>Everything that differs, each tagged with the outcome it would make. Right first, then the rest in order (design: a different right makes the rest beside the point).</summary>
    private static List<(DualPathOutcome Kind, DualPathDifference Difference)> Compare(DocketCandidate a, DocketCandidate b, out bool planCompared)
    {
        planCompared = false;
        var found = new List<(DualPathOutcome, DualPathDifference)>();
        if (a.RightId != b.RightId)
        {
            found.Add((DualPathOutcome.RightDiffers, new DualPathDifference("rightId", a.RightId.ToString("D"), b.RightId.ToString("D"))));
            return found;
        }

        var sameCode = string.Equals(a.Resolution.ActionTypeCode, b.Resolution.ActionTypeCode, StringComparison.Ordinal);
        if (!sameCode)
            found.Add((DualPathOutcome.ActionDiffers, new DualPathDifference("actionTypeCode", a.Resolution.ActionTypeCode, b.Resolution.ActionTypeCode)));

        var sameDate = a.OfficeDate == b.OfficeDate;
        if (!sameDate)
            found.Add((DualPathOutcome.DateDiffers, new DualPathDifference("officeDate", Iso(a.OfficeDate), Iso(b.OfficeDate))));

        foreach (var name in SharedFactNames(a, b))
        {
            var left = ValuesOf(a, name);
            var right = ValuesOf(b, name);
            if (!left.SequenceEqual(right, StringComparer.Ordinal))
                found.Add((DualPathOutcome.FactsDiffer, new DualPathDifference("fact:" + name, string.Join("; ", left), string.Join("; ", right))));
        }

        // Plans differ as a consequence of a different code or date: compare them only when what they were computed from agrees.
        if (sameCode && sameDate && a.Plan is not null && b.Plan is not null)
        {
            planCompared = true;
            foreach (var difference in DualPathPlanComparer.Compare(a.Plan, b.Plan))
                found.Add((DualPathOutcome.PlanDiffers, difference));
        }

        return found;
    }

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static IEnumerable<string> SharedFactNames(DocketCandidate a, DocketCandidate b) =>
        a.Facts.Select(f => f.Name.Trim()).Where(IsExtracted)
            .Intersect(b.Facts.Select(f => f.Name.Trim()).Where(IsExtracted), StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

    /// <summary>The verifier's own conflict facts are output, not extraction: they are never compared.</summary>
    private static bool IsExtracted(string name) => !name.StartsWith(DualPathCodes.FactPrefix, StringComparison.Ordinal);

    private static List<string> ValuesOf(DocketCandidate candidate, string name) =>
        candidate.Facts.Where(f => string.Equals(f.Name.Trim(), name, StringComparison.Ordinal))
            .Select(f => f.Value.Trim()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    /// <summary>The red candidate for a disagreement: the authoritative reading's key, both sources, both values as conflicting facts.</summary>
    private static DocketCandidate Disagreed(
        DocketCandidate authoritative, DocketCandidate other, List<(DualPathOutcome Kind, DualPathDifference Difference)> found)
    {
        var sources = authoritative.Sources.ToList();
        foreach (var source in other.Sources)
        {
            if (!sources.Any(s => s.Channel == source.Channel && string.Equals(s.SignalRef, source.SignalRef, StringComparison.Ordinal)))
                sources.Add(source);
        }

        var facts = authoritative.Facts.ToList();
        foreach (var fact in other.Facts)
        {
            if (!facts.Any(f => string.Equals(f.Name, fact.Name, StringComparison.Ordinal) && string.Equals(f.Value, fact.Value, StringComparison.Ordinal)))
                facts.Add(fact);
        }

        // The two values of everything but a fact (a fact's two values are already in the union), as facts of one name: the deduper recomputes
        // GateCodes.FactsConflict from them on every merge, and that reason survives a merge (GateCodes.HardRed).
        foreach (var (kind, difference) in found.Where(f => f.Kind != DualPathOutcome.FactsDiffer))
        {
            var name = DualPathCodes.FactPrefix + difference.Field;
            facts.Add(new ExtractedFact(name, difference.AuthoritativeValue));
            facts.Add(new ExtractedFact(name, difference.OtherValue));
        }

        var reasons = authoritative.BandReasons.Concat(other.BandReasons)
            .Append(GateCodes.FactsConflict)
            .Concat(found.Select(f => f.Kind).Distinct().Order().Select(CodeOf))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return authoritative with
        {
            Sources = sources,
            Facts = facts,
            Band = ConfidenceBand.Red,
            BandReasons = reasons,
            SourceDocumentId = authoritative.SourceDocumentId ?? other.SourceDocumentId,
        };
    }

    private static string CodeOf(DualPathOutcome kind) => kind switch
    {
        DualPathOutcome.RightDiffers => DualPathCodes.RightDiffers,
        DualPathOutcome.ActionDiffers => DualPathCodes.ActionDiffers,
        DualPathOutcome.DateDiffers => DualPathCodes.DateDiffers,
        DualPathOutcome.PlanDiffers => DualPathCodes.PlanDiffers,
        DualPathOutcome.FactsDiffer => DualPathCodes.FactsDiffer,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Agreement has no reason code."),
    };

    /// <summary>The authoritative reading first: a deterministic resolution over an AI one, then the more authoritative channel, then the id (so the order never depends on the argument order).</summary>
    private static (DocketCandidate Authoritative, DocketCandidate Other) Order(DocketCandidate a, DocketCandidate b)
    {
        var byMethod = ((int)a.Resolution.Method).CompareTo((int)b.Resolution.Method);
        if (byMethod != 0)
            return byMethod < 0 ? (a, b) : (b, a);

        var byChannel = BestAuthority(a).CompareTo(BestAuthority(b));
        if (byChannel != 0)
            return byChannel < 0 ? (a, b) : (b, a);

        return a.Id.CompareTo(b.Id) <= 0 ? (a, b) : (b, a);
    }

    private static DualPathSide SideOf(DocketCandidate candidate)
    {
        var best = candidate.Sources.OrderBy(s => Authority(s.Channel)).First();
        return new DualPathSide(best.Channel, best.SignalRef, candidate.Resolution.Method);
    }

    private static int BestAuthority(DocketCandidate candidate) => candidate.Sources.Min(s => Authority(s.Channel));

    /// <summary>The authenticated feed first (design 9.0 step 4), then third-party data, the email, and a request (an instruction or an associate's report).</summary>
    private static int Authority(CandidateChannel channel) => channel switch
    {
        CandidateChannel.OfficeFeed => 0,
        CandidateChannel.ThirdPartyData => 1,
        CandidateChannel.Email => 2,
        CandidateChannel.Request => 3,
        _ => 4,
    };
}
