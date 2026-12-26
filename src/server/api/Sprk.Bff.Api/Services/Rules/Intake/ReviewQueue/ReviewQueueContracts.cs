using System.Text.Json;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;

/// <summary>Stable codes of the review queue's own refusals (ADR-019). The dispositions keep the gate's codes (<see cref="GateCodes"/>).</summary>
internal static class ReviewQueueCodes
{
    internal const string InvalidRequest = "rules.review.invalid_request";
    internal const string InvalidContinuation = "rules.review.invalid_continuation";

    /// <summary>A fact value is withheld from the caller, so they can neither confirm nor correct the candidate (403).</summary>
    internal const string SourceWithheld = "rules.review.source_withheld";
}

/// <summary>Where a candidate stands, as the queue shows it.</summary>
internal static class ReviewQueueStatus
{
    internal const string Open = "open";

    /// <summary>A person confirmed or corrected it and its Action is not recorded yet: not done; the next confirm finishes it.</summary>
    internal const string Finishing = "finishing";

    internal const string Confirmed = "confirmed";
    internal const string Corrected = "corrected";
    internal const string Dismissed = "dismissed";

    internal static string Of(DocketCandidate candidate) => candidate.State switch
    {
        CandidateState.Pending => Open,
        CandidateState.Dismissed => Dismissed,
        _ when candidate.ActionEventId is null => Finishing,
        CandidateState.Confirmed => Confirmed,
        _ => Corrected,
    };

    /// <summary>Whether the candidate still waits for someone.</summary>
    internal static bool IsWaiting(DocketCandidate candidate) => Of(candidate) is Open or Finishing;
}

/// <summary>One row of the queue.</summary>
/// <param name="NeedsOwner">A red candidate that waits and has no owner.</param>
/// <param name="ReceivedOn">The day the earliest source was received.</param>
internal sealed record ReviewQueueItem(
    Guid CandidateId,
    Guid RightId,
    string ActionTypeCode,
    DateOnly OfficeDate,
    string Band,
    IReadOnlyList<string> BandReasons,
    string Status,
    Guid? OwnerId,
    bool NeedsOwner,
    DateOnly? ReceivedOn,
    int? AgeDays,
    IReadOnlyList<string> Channels);

/// <summary>A page of the queue. There is deliberately no total: a short page simply continues.</summary>
internal sealed record ReviewQueuePage(IReadOnlyList<ReviewQueueItem> Items, string? Continuation);

/// <summary>A source of a candidate: a channel signal, by reference.</summary>
internal sealed record ReviewCardSource(string Channel, string SignalRef, DateOnly ReceivedOn);

/// <summary>Where in a source a fact was read.</summary>
internal sealed record ReviewCardSpan(string SourceRef, int Start, int Length);

/// <summary>
/// A fact and its grounding (null: the fact has none). <see cref="Value"/> is null and <see cref="ValueState"/> is "withheld" when the caller
/// cannot read the part it was read from (<see cref="CandidateFactVisibility"/>).
/// </summary>
internal sealed record ReviewCardFact(string Name, string? Value, string ValueState, ReviewCardSpan? Grounding);

/// <summary>An evidence span. <see cref="Text"/> is null and <see cref="TextState"/> says why (see <see cref="ReviewCardBuilder"/>).</summary>
internal sealed record ReviewCardEvidence(string FactName, string SourceRef, int Start, int Length, string? Text, string TextState);

/// <summary>
/// The stored plan, as a preview: the evaluation that follows a confirm computes the plan again. The body is computed from the facts, so it is
/// null, with <see cref="PlanState"/> "withheld", when any fact value is withheld.
/// </summary>
internal sealed record ReviewCardPlan(string Label, string PlanHash, string ReleaseId, string PlanState, JsonElement? Plan);

/// <summary>The card of one candidate.</summary>
internal sealed record ReviewCard(
    ReviewQueueItem Candidate,
    string RightMatch,
    string Method,
    double? Confidence,
    Guid? ActionEventId,
    Guid? SourceDocumentId,
    IReadOnlyList<ReviewCardSource> Sources,
    IReadOnlyList<ReviewCardFact> Facts,
    IReadOnlyList<ReviewCardEvidence> Evidence,
    ReviewCardPlan? Plan);

/// <summary>
/// A labelled example: what the channels proposed and what a person made of it, for measuring and tuning the extraction. Codes, channel, method,
/// band, confidence, fact names and which fields changed; no id, value, date, span, reference or person.
/// </summary>
internal sealed record LabelledExample(
    string ActionTypeCode,
    string CorrectedActionTypeCode,
    IReadOnlyList<string> Channels,
    string Method,
    string Band,
    double? Confidence,
    IReadOnlyList<string> FactNames,
    IReadOnlyList<string> CorrectedFactNames,
    IReadOnlyList<string> ChangedFields,
    IReadOnlyList<string> ChangedFactNames);

/// <summary>A page of labelled examples.</summary>
internal sealed record LabelledExamplePage(IReadOnlyList<LabelledExample> Examples, string? Continuation);

/// <summary>The answer to a disposition that applied (or had already been applied).</summary>
/// <param name="Outcome">"applied" or "alreadyDone".</param>
/// <param name="ActionEventId">For a confirm or a correct: the recorded Action. Its evaluation creates the Tasks.</param>
internal sealed record ReviewDispositionResponse(Guid CandidateId, string Outcome, string Status, Guid? OwnerId, Guid? ActionEventId);

/// <summary>Who to move a candidate to.</summary>
internal sealed record ReviewReassignRequest(Guid? OwnerId);
