using System.Text.Json;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;

/// <summary>Builds the queue row and the card of a candidate the caller has already been found able to read (task 501).</summary>
/// <remarks>
/// <b>Quoted text.</b> A span names a source and a position in it. Quoted text may only come from the source itself, read as the caller. No
/// reader returns a source's text, as the caller, in the positions a span uses, so every span is returned without text and marked
/// <see cref="Withheld"/>. The candidate's payload is never a source of quoted text. A fact VALUE is shown only when the caller can read the part
/// it was read from (<see cref="CandidateFactVisibility"/>).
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
            candidate.Band.ToString().ToLowerInvariant(),
            candidate.BandReasons,
            ReviewQueueStatus.Of(candidate),
            candidate.OwnerId,
            candidate.Band == ConfidenceBand.Red && candidate.OwnerId is null && ReviewQueueStatus.IsWaiting(candidate),
            received,
            received is { } day ? Math.Max(0, today.DayNumber - day.DayNumber) : null,
            candidate.Sources.Select(s => s.Channel.ToString()).Distinct(StringComparer.Ordinal).ToList());
    }

    /// <param name="candidate">The candidate.</param>
    /// <param name="today">The day ages are counted from.</param>
    /// <param name="readable">One answer per fact, in order (<see cref="CandidateFactVisibility.ReadableAsync"/>).</param>
    internal static ReviewCard Card(DocketCandidate candidate, DateOnly today, IReadOnlyList<bool> readable) => new(
        Item(candidate, today),
        candidate.RightMatch.ToString(),
        candidate.Resolution.Method.ToString(),
        candidate.Resolution.Confidence,
        candidate.ActionEventId,
        candidate.SourceDocumentId,
        candidate.Sources.Select(s => new ReviewCardSource(s.Channel.ToString(), s.SignalRef, s.ReceivedOn)).ToList(),
        candidate.Facts.Select((f, i) => new ReviewCardFact(
            f.Name, readable[i] ? f.Value : null, readable[i] ? Shown : Withheld,
            f.Span is { } span ? new ReviewCardSpan(span.SourceRef, span.Start, span.Length) : null)).ToList(),
        candidate.Facts.Where(f => f.Span is not null)
            .Select(f => new ReviewCardEvidence(f.Name, f.Span!.SourceRef, f.Span.Start, f.Span.Length, Text: null, Withheld)).ToList(),
        Preview(candidate.Plan, candidate.Facts.Select((_, i) => readable[i]).All(shown => shown)));

    private static ReviewCardPlan? Preview(ProposedPlan? plan, bool everyValueShown)
    {
        if (plan is null)
            return null;

        if (!everyValueShown)
            return new ReviewCardPlan(PlanPreviewLabel, plan.PlanHash, plan.ReleaseId, Withheld, Plan: null);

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
