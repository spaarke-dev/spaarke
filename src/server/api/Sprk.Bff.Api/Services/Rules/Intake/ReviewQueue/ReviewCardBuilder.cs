using System.Text.Json;
using Sprk.Bff.Api.Services.Rules.Intake.DualPath;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;

/// <summary>Builds the queue row and the card of a candidate the caller has already been found able to read (task 501).</summary>
/// <remarks>
/// <para><b>One way for a feed.</b> A candidate from an office feed (<see cref="DocketCandidate.IsFromOfficeFeed"/>) is shown one way, whatever is stored: red, always
/// with <see cref="ReviewQueueCodes.CheckRightAndType"/>, of the stored reasons only <see cref="ShownOfAFeed"/>, and without method or confidence.</para>
/// <para><b>Quoted text.</b> A span names a source and a position in it. Quoted text may only come from the source itself, read as the caller. No
/// reader returns a source's text, as the caller, in the positions a span uses, so every span is returned without text and marked
/// <see cref="Withheld"/>. The candidate's payload is never a source of quoted text. A fact VALUE, its span and its evidence are shown only when
/// <see cref="CandidateFactVisibility"/> says the caller may see the value; a source reference and the source document only when the caller can
/// read what they name.</para>
/// </remarks>
internal static class ReviewCardBuilder
{
    internal const string Shown = "shown";
    internal const string Withheld = "withheld";
    internal const string PlanPreviewLabel = "preview";

    internal static ReviewQueueItem Item(DocketCandidate candidate, DateOnly today)
    {
        DateOnly? received = candidate.Sources.Count == 0 ? null : candidate.Sources.Min(s => s.ReceivedOn);
        return new ReviewQueueItem(
            candidate.Id,
            candidate.RightId,
            candidate.Resolution.ActionTypeCode,
            candidate.OfficeDate,
            candidate.ShownBand.ToString().ToLowerInvariant(),
            ShownReasons(candidate),
            ReviewQueueStatus.Of(candidate),
            candidate.OwnerId,
            candidate.OwnerId is null && ReviewQueueStatus.IsWaiting(candidate),
            received,
            received is { } day ? Math.Max(0, today.DayNumber - day.DayNumber) : null,
            candidate.Sources.Select(s => s.Channel.ToString()).Distinct(StringComparer.Ordinal).ToList(),
            ReviewStopReason.Of(candidate));
    }

    /// <param name="candidate">The candidate.</param>
    /// <param name="today">The day ages are counted from.</param>
    /// <param name="visible">What the caller may see (<see cref="CandidateFactVisibility.CardAsync"/>).</param>
    /// <param name="reviewer">One of <see cref="ReviewReviewer"/> (<see cref="ReviewQueueService.ReviewerAsync"/>).</param>
    internal static ReviewCard Card(DocketCandidate candidate, DateOnly today, ReviewCardVisibility visible, string reviewer) => new(
        WithReviewer(Item(candidate with { OwnerId = null }, today), candidate.OwnerId, reviewer),
        ReviewVersion.Of(candidate),
        ReviewStopReason.Of(candidate),
        reviewer,
        candidate.IsFromOfficeFeed ? null : candidate.Resolution.Method.ToString(),
        candidate.IsFromOfficeFeed ? null : candidate.Resolution.Confidence,
        candidate.ActionEventId,
        visible.SourceDocument ? candidate.SourceDocumentId : null,
        candidate.Sources.Select((s, i) => new ReviewCardSource(s.Channel.ToString(), visible.Sources[i] ? s.SignalRef : null, s.ReceivedOn)).ToList(),
        candidate.Facts.Select((f, i) => visible.Facts[i]
            ? new ReviewCardFact(f.Name, f.Value, Shown, f.Span is { } span ? new ReviewCardSpan(span.SourceRef, span.Start, span.Length) : null)
            : new ReviewCardFact(f.Name, Value: null, Withheld, Grounding: null)).ToList(),
        candidate.Facts.Where((f, i) => visible.Facts[i] && f.Span is not null)
            .Select(f => new ReviewCardEvidence(f.Name, f.Span!.SourceRef, f.Span.Start, f.Span.Length, Text: null, Withheld)).ToList(),
        Preview(candidate.Plan, visible.OriginalFacts && visible.Facts.All(shown => shown)));

    private static ReviewQueueItem WithReviewer(ReviewQueueItem unowned, Guid? ownerId, string reviewer) => reviewer switch
    {
        ReviewReviewer.Assigned => unowned with { OwnerId = ownerId, NeedsOwner = false },
        ReviewReviewer.None => unowned,
        _ => unowned with { NeedsOwner = false },
    };

    /// <summary>
    /// The reasons as they are shown: <see cref="GateCodes.RightMatchWeak"/> and <see cref="GateCodes.SignalTrustRed"/> are the one code
    /// <see cref="ReviewQueueCodes.CheckRightAndType"/>, each code is there once, and the order is by code, not the stored one. A candidate from an office feed
    /// always has that one code, and of its stored reasons only <see cref="ShownOfAFeed"/>.
    /// </summary>
    private static List<string> ShownReasons(DocketCandidate candidate) =>
        (candidate.IsFromOfficeFeed
            ? candidate.BandReasons.Where(ShownOfAFeed.Contains).Append(ReviewQueueCodes.CheckRightAndType)
            : candidate.BandReasons.Select(reason => reason is GateCodes.RightMatchWeak or GateCodes.SignalTrustRed ? ReviewQueueCodes.CheckRightAndType : reason))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    /// <summary>
    /// The stored reasons a candidate from an office feed is shown with. A closed list: a code that is not on it is left out. Left out on purpose, besides the two
    /// that are shown as one: the AI score's two codes, and the two that say which of right and Action type the paths disagree on
    /// (<see cref="GateCodes.FactsConflict"/> is always beside those).
    /// </summary>
    private static readonly HashSet<string> ShownOfAFeed = new(StringComparer.Ordinal)
    {
        GateCodes.PostCheckFailed, GateCodes.FactsConflict, DualPathCodes.DateDiffers, DualPathCodes.PlanDiffers, DualPathCodes.FactsDiffer,
    };

    private static ReviewCardPlan? Preview(ProposedPlan? plan, bool everyValueShown)
    {
        if (plan is null)
            return null;

        if (!everyValueShown)
            return new ReviewCardPlan(PlanPreviewLabel, PlanHash: null, plan.ReleaseId, Withheld, Plan: null);

        JsonElement? body = null;
        try
        {
            using var document = JsonDocument.Parse(plan.PlanJson);
            body = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            // A stored plan that is not JSON is not shown; its hash and release still are.
        }

        return new ReviewCardPlan(PlanPreviewLabel, plan.PlanHash, plan.ReleaseId, Shown, body);
    }
}
