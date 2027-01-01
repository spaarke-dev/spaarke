using System.Globalization;
using System.Text.Json;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;

/// <summary>Stable codes of the review queue's own refusals (ADR-019). The dispositions keep the gate's codes (<see cref="GateCodes"/>).</summary>
internal static class ReviewQueueCodes
{
    internal const string InvalidRequest = "rules.review.invalid_request";
    internal const string InvalidContinuation = "rules.review.invalid_continuation";

    /// <summary>A fact value is withheld from the caller, so they can neither confirm nor correct the candidate (403).</summary>
    internal const string SourceWithheld = "rules.review.source_withheld";

    /// <summary>
    /// A reason of a red candidate, as the list and the card show it: check the right and the Action type. One code for the gate's two
    /// (<see cref="GateCodes.RightMatchWeak"/>, <see cref="GateCodes.SignalTrustRed"/>), which stay as they are in the store. A candidate from an office feed
    /// always has it.
    /// </summary>
    internal const string CheckRightAndType = "rules.review.check_right_and_type";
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

/// <summary>
/// Why the finishing of a stored confirmation was stopped, as the card says it: the resumer's own code when it is one of these, otherwise <see cref="Other"/>.
/// The first three say only what a reader of the right can see on it; the two about the Action say neither who nor when.
/// </summary>
internal static class ReviewStopReason
{
    /// <summary>It was stopped for a reason that has no word here.</summary>
    internal const string Other = "stopped";

    private static readonly HashSet<string> Shown = new(StringComparer.Ordinal)
    {
        CandidateResumer.RightChanged, CandidateStop.RightClosed, CandidateStop.RightGone, CandidateResumer.TriesSpent, CandidateResumer.NoPerson,
        CandidateStop.ActionDeleted, CandidateStop.ActionNotFound,
    };

    /// <summary>Null when it was not stopped: the candidate waits, is being finished, or is done. One that waits again after a stop has the reason too.</summary>
    internal static string? Of(DocketCandidate candidate) =>
        candidate is not { IsStopped: true, StopReason: { } reason } ? null : Shown.Contains(reason) ? reason : Other;
}

/// <summary>The version of a candidate as the card gives it and the four dispositions take it back: text that says nothing to its holder.</summary>
internal static class ReviewVersion
{
    /// <summary>A version no stored candidate has.</summary>
    private const int NoVersion = 0;

    internal static string Of(DocketCandidate candidate) => candidate.Version.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The version a disposition may act on: the one the person saw when the caller's checks were made on that same one, otherwise one that no candidate has, so
    /// that only a decision that is already stored is answered. False when <paramref name="seen"/> is not a version.
    /// </summary>
    internal static bool TryRead(string? seen, DocketCandidate checkedCandidate, out int version)
    {
        var read = int.TryParse(seen, NumberStyles.None, CultureInfo.InvariantCulture, out version) && version > NoVersion;
        if (version != checkedCandidate.Version)
            version = NoVersion;
        return read;
    }
}

/// <summary>What a card says of its reviewer.</summary>
internal static class ReviewReviewer
{
    /// <summary>The candidate has no reviewer who may review it now: none was named, or the named one may not. The card does not say which.</summary>
    internal const string None = "none";

    /// <summary>The reviewer the card names was checked when it was opened.</summary>
    internal const string Assigned = "assigned";

    /// <summary>A reviewer is named, and whether they may still review it could not be told: the card names nobody and does not say that one is needed.</summary>
    internal const string Unknown = "unknown";
}

/// <summary>One row of the queue.</summary>
/// <param name="Band">The band as it is shown (<see cref="DocketCandidate.ShownBand"/>).</param>
/// <param name="BandReasons">Why it is red: the gate's codes, two of them as <see cref="ReviewQueueCodes.CheckRightAndType"/>; empty for yellow.</param>
/// <param name="OwnerId">The reviewer: in the list as stored, on the card only when they may review it now.</param>
/// <param name="NeedsOwner">It waits and has no reviewer.</param>
/// <param name="ReceivedOn">The day the earliest source was received.</param>
/// <param name="StopReason">Why the finishing of its confirmation was stopped (<see cref="ReviewStopReason"/>); null when it was not.</param>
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
    IReadOnlyList<string> Channels,
    string? StopReason = null);

/// <summary>A page of the queue. There is deliberately no total.</summary>
/// <param name="Items">The candidates.</param>
/// <param name="Continuation">Set when another candidate follows, or when the read stopped at its row budget (the page may then be short).</param>
/// <param name="Incomplete">
/// Candidates may be missing from the list: a right's read check faulted, or the store left rows out (<see cref="CandidatePage.LeftOut"/>, the same for every
/// caller). It never says which or how many.
/// </param>
internal sealed record ReviewQueuePage(IReadOnlyList<ReviewQueueItem> Items, string? Continuation, bool Incomplete);

/// <summary>
/// A source of a candidate: a channel signal. <see cref="SignalRef"/> is set only when it names a part (<see cref="CandidateSourcePart"/>) the
/// caller can read.
/// </summary>
internal sealed record ReviewCardSource(string Channel, string? SignalRef, DateOnly ReceivedOn);

/// <summary>Where in a source a fact was read.</summary>
internal sealed record ReviewCardSpan(string SourceRef, int Start, int Length);

/// <summary>
/// A fact and its grounding (null: the fact has none). When the caller may not see the value (<see cref="CandidateFactVisibility"/>),
/// <see cref="ValueState"/> is "withheld" and <see cref="Value"/> and <see cref="Grounding"/> are null.
/// </summary>
internal sealed record ReviewCardFact(string Name, string? Value, string ValueState, ReviewCardSpan? Grounding);

/// <summary>An evidence span. <see cref="Text"/> is null and <see cref="TextState"/> says why (see <see cref="ReviewCardBuilder"/>).</summary>
internal sealed record ReviewCardEvidence(string FactName, string SourceRef, int Start, int Length, string? Text, string TextState);

/// <summary>
/// The stored plan, as a preview: the evaluation that follows a confirm computes the plan again. The plan is computed from the facts, so its body
/// and hash are null, with <see cref="PlanState"/> "withheld", when any fact value, the original's included, is withheld.
/// </summary>
internal sealed record ReviewCardPlan(string Label, string? PlanHash, string ReleaseId, string PlanState, JsonElement? Plan);

/// <summary>The card of one candidate.</summary>
/// <param name="Candidate">The candidate, with its reviewer as checked now.</param>
/// <param name="Version">What a disposition of this card sends back (<see cref="ReviewVersion"/>).</param>
/// <param name="StopReason">Null while a finishing candidate is being finished; otherwise why that was stopped (<see cref="ReviewStopReason"/>): it needs a person's decision.
/// With status open: its confirmation ended without an Action, and it waits again.</param>
/// <param name="ReviewerState">One of <see cref="ReviewReviewer"/>.</param>
/// <param name="Method">How the Action type was recognised; null, as <paramref name="Confidence"/>, for a candidate from an office feed.</param>
/// <param name="Confidence">The interpreter's confidence, when it chose the Action type.</param>
internal sealed record ReviewCard(
    ReviewQueueItem Candidate,
    string Version,
    string? StopReason,
    string ReviewerState,
    string? Method,
    double? Confidence,
    Guid? ActionEventId,
    Guid? SourceDocumentId,
    IReadOnlyList<ReviewCardSource> Sources,
    IReadOnlyList<ReviewCardFact> Facts,
    IReadOnlyList<ReviewCardEvidence> Evidence,
    ReviewCardPlan? Plan);

/// <summary>
/// A labelled example: what the channels proposed and what a person made of it, for measuring and tuning the extraction. Codes, channel, method,
/// band, confidence, fact names and which fields changed; no id, value, date, span, reference or person. A code or name that is not a known word
/// (<see cref="LabelledExampleWords"/>) is "unknown".
/// </summary>
internal sealed record LabelledExample(
    string ActionTypeCode,
    string CorrectedActionTypeCode,
    IReadOnlyList<string> Channels,
    string? Method,
    string Band,
    double? Confidence,
    IReadOnlyList<string> FactNames,
    IReadOnlyList<string> CorrectedFactNames,
    IReadOnlyList<string> ChangedFields,
    IReadOnlyList<string> ChangedFactNames);

/// <summary>A page of labelled examples.</summary>
internal sealed record LabelledExamplePage(IReadOnlyList<LabelledExample> Examples, string? Continuation);

/// <summary>
/// A page of what a docketing administrator has to look at (task 500b), by candidate id, or by the Task's or the right's where a case has no candidate; the cases of one candidate are on one page. <see cref="NotAllShown"/> says, for
/// the whole list and on every page alike, that there is something the caller cannot open: not how much, nor of which right or candidate.
/// </summary>
internal sealed record AttentionPage(IReadOnlyList<CandidateCase> Cases, string? Continuation, bool NotAllShown);

/// <summary>The answer to a disposition that applied (or had already been applied).</summary>
/// <param name="Outcome">"applied" or "alreadyDone".</param>
/// <param name="ActionEventId">For a confirm or a correct: the recorded Action. Its evaluation creates the Tasks.</param>
internal sealed record ReviewDispositionResponse(Guid CandidateId, string Outcome, string Status, Guid? OwnerId, Guid? ActionEventId);

/// <summary>Who to move a candidate to.</summary>
/// <param name="Version">As in <see cref="CandidateConfirmRequest"/>.</param>
internal sealed record ReviewReassignRequest(Guid? OwnerId, string? Version = null);

/// <summary>What a person says with a dismiss.</summary>
/// <param name="Version">As in <see cref="CandidateConfirmRequest"/>.</param>
internal sealed record ReviewDismissRequest(string? Version);
