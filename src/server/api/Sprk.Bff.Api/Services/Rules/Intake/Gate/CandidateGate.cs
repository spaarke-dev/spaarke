using Spaarke.Rules.Model;

namespace Sprk.Bff.Api.Services.Rules.Intake.Gate;

/// <summary>The stable codes of the gate and the dispositions (ADR-015: codes, never text built from rule, fact or document content). Each fits <c>sprk_processingjob.sprk_errorcode</c> (50 characters).</summary>
internal static class GateCodes
{
    // Why a candidate is red.

    /// <summary>The right was matched weakly (anything but an exact identifier).</summary>
    internal const string RightMatchWeak = "rules.gate.right_match_weak";

    /// <summary>The signal map's trust for the entry is red (an ambiguous entry, or a cap of red), or the channel gave none.</summary>
    internal const string SignalTrustRed = "rules.gate.signal_trust_red";

    /// <summary>The interpreter's confidence is below the Action type's high threshold.</summary>
    internal const string AiBelowThreshold = "rules.gate.ai_below_threshold";

    /// <summary>An AI result without a usable confidence or threshold (missing, not a number or outside [0, 1]): red, never yellow.</summary>
    internal const string AiConfidenceUnusable = "rules.gate.ai_confidence_unusable";

    /// <summary>A deterministic post-check failed (a channel passes its own check codes; AI results are always post-checked, design 9.0a step 5).</summary>
    internal const string PostCheckFailed = "rules.gate.post_check_failed";

    /// <summary>Two sources of one candidate disagree on a fact (design 9: conflicting dates are red).</summary>
    internal const string FactsConflict = "rules.gate.facts_conflict";

    // Dispositions.

    /// <summary>The candidate does not exist, or the caller cannot read its right (the two are indistinguishable: no existence signal).</summary>
    internal const string NotFound = "rules.candidate.not_found";

    /// <summary>The candidate was dismissed: it cannot be confirmed, corrected or reassigned.</summary>
    internal const string Dismissed = "rules.candidate.dismissed";

    /// <summary>The candidate was already confirmed or corrected: it cannot be dismissed, corrected again or reassigned.</summary>
    internal const string AlreadyConfirmed = "rules.candidate.already_confirmed";

    /// <summary>Another correction was stored before this one: it stands, and the values of this call were not applied.</summary>
    internal const string EarlierCorrection = "rules.candidate.earlier_correction";

    /// <summary>The candidate changed while the disposition ran; nothing was applied twice. Retry.</summary>
    internal const string Conflict = "rules.candidate.conflict";

    /// <summary>A correction names an Action type code that is not well formed, or nothing to change.</summary>
    internal const string CorrectionInvalid = "rules.candidate.correction_invalid";

    /// <summary>The new owner is empty, or cannot read the candidate's right.</summary>
    internal const string AssigneeInvalid = "rules.candidate.assignee_invalid";

    /// <summary>A correction would give the candidate the key of another candidate (the same right, Action type code and office date): confirm that one instead.</summary>
    internal const string KeyHeld = "rules.candidate.key_held";

    /// <summary>The candidate would not fit its payload column; nothing was stored.</summary>
    internal const string PayloadTooLarge = "rules.candidate.payload_too_large";

    /// <summary>The candidate's own fields are invalid (no source, a blank reference, an empty right, a malformed code).</summary>
    internal const string CandidateInvalid = "rules.candidate.invalid";

    /// <summary>The decision is stored, and its Action could not be recorded yet: the resumer finishes it. Nobody has to enter it again.</summary>
    internal const string Finishing = "rules.candidate.finishing";

    /// <summary>
    /// The store, the recorder or the access check is not available (no adapter registered, or it faulted). Retry. From a read, nothing was applied; from a
    /// disposition that faulted, that is not known.
    /// </summary>
    internal const string Unavailable = "rules.candidate.unavailable";

    /// <summary>The recorder refused to record the Action for good.</summary>
    internal const string RecordRefused = "rules.candidate.record_refused";

    /// <summary>The caller may not create an event under the candidate's right. Nothing was written.</summary>
    internal const string NotPermitted = "rules.candidate.not_permitted";

    /// <summary>The Actions of the same type and date on the right that the caller can read are not the ones the call names. Nothing was written.</summary>
    internal const string ActionExists = "rules.candidate.action_exists";

    /// <summary>A row that is not the candidate's Action holds that Action's id or claim. Nothing was written.</summary>
    internal const string ActionIdHeld = "rules.candidate.action_id_held";

    /// <summary>The Action's date is one of the right's own (its filing or national phase entry date) and is entered there. Nothing was written.</summary>
    internal const string DateOnRight = "rules.candidate.date_on_right";

    /// <summary>The right is closed or inactive, so no Action is recorded on it. Nothing was recorded.</summary>
    internal const string RightClosed = "rules.candidate.right_closed";

    /// <summary>Tasks cannot be left out here (task 408b-2). The same answer whatever is asked. Nothing was written.</summary>
    internal const string ChoiceNotAvailable = "rules.candidate.choice_not_available";

    /// <summary>The list of Tasks to leave out is malformed or too long. Nothing was written.</summary>
    internal const string ChoiceInvalid = "rules.candidate.choice_invalid";

    /// <summary>A Task to leave out is not in the plan as it is now, cannot be left out, or has another date. One answer for all three. Nothing was written.</summary>
    internal const string ChoiceNotAsPlanned = "rules.candidate.choice_not_as_planned";

    /// <summary>A Task can only be left out with a reason. Nothing was written.</summary>
    internal const string ChoiceReasonNeeded = "rules.candidate.choice_reason_needed";

    /// <summary>A Task to leave out is named twice. Nothing was written.</summary>
    internal const string ChoiceDuplicate = "rules.candidate.choice_duplicate";

    /// <summary>The candidate's Action is recorded already, so nothing can be left out any more. Nothing was written.</summary>
    internal const string ChoiceTooLate = "rules.candidate.choice_too_late";

    /// <summary>No owner is decided for the Action, so the choice could not be kept. Nothing was written.</summary>
    internal const string ChoiceOwnerNotDecided = "rules.candidate.choice_owner_not_decided";

    /// <summary>The plan the list is checked against cannot be made now. Nothing was written. Retry.</summary>
    internal const string ChoiceUnavailable = "rules.candidate.choice_unavailable";

    /// <summary>Reasons that survive a merge: a source cannot lift them by agreeing (post-checks and fact conflicts).</summary>
    internal static readonly IReadOnlySet<string> HardRed = new HashSet<string>(StringComparer.Ordinal) { PostCheckFailed, FactsConflict };

    /// <summary>Every code, for the length test.</summary>
    internal static readonly IReadOnlyList<string> All =
    [
        RightMatchWeak, SignalTrustRed, AiBelowThreshold, AiConfidenceUnusable, PostCheckFailed, FactsConflict,
        NotFound, Dismissed, AlreadyConfirmed, EarlierCorrection, Conflict, CorrectionInvalid, AssigneeInvalid, KeyHeld, PayloadTooLarge, CandidateInvalid, Finishing, Unavailable, RecordRefused,
        NotPermitted, ActionExists, ActionIdHeld, DateOnRight, RightClosed,
        ChoiceNotAvailable, ChoiceInvalid, ChoiceNotAsPlanned, ChoiceReasonNeeded, ChoiceDuplicate, ChoiceTooLate, ChoiceOwnerNotDecided, ChoiceUnavailable,
    ];
}

/// <summary>What a channel hands the gate: one signal, resolved to an Action type code, matched to a right.</summary>
internal sealed record CandidateSignal
{
    /// <summary>The source (channel, raw signal id, arrival date).</summary>
    public required CandidateSource Source { get; init; }

    /// <summary>The matched right.</summary>
    public required Guid RightId { get; init; }

    /// <summary>How well it matched.</summary>
    public RightMatch RightMatch { get; init; } = RightMatch.Exact;

    /// <summary>The resolved Action code and how.</summary>
    public required CandidateResolution Resolution { get; init; }

    /// <summary>The office date of the Action.</summary>
    public required DateOnly OfficeDate { get; init; }

    /// <summary>
    /// For <see cref="ResolutionMethod.Code"/>, <see cref="ResolutionMethod.Form"/> and <see cref="ResolutionMethod.Title"/>: the signal map's trust
    /// (<c>SignalResolution.Trust</c>). Null is red (fail closed). Ignored for <see cref="ResolutionMethod.Ai"/>.
    /// </summary>
    public SignalMapTrust? Trust { get; init; }

    /// <summary>For <see cref="ResolutionMethod.Ai"/>: the Action type's high threshold in [0, 1] (the signal-map release holds it, design 9.0a). Ignored otherwise.</summary>
    public double? AiHighThreshold { get; init; }

    /// <summary>Failed deterministic post-checks (valid for the right's stage, plausible base date, stated vs computed period, ...). Any one makes the candidate red.</summary>
    public IReadOnlyList<string> FailedChecks { get; init; } = [];

    /// <summary>The extracted facts with grounding.</summary>
    public IReadOnlyList<ExtractedFact> Facts { get; init; } = [];

    /// <summary>The document the signal was read from, when there is one.</summary>
    public Guid? SourceDocumentId { get; init; }

    /// <summary>The dry-run plan, when the channel has one.</summary>
    public ProposedPlan? Plan { get; init; }
}

/// <summary>The gate's decision: the band and, for red, why.</summary>
/// <param name="Band">Yellow or red. There is no other answer.</param>
/// <param name="Reasons">Stable codes (<see cref="GateCodes"/>), empty for yellow.</param>
internal sealed record GateDecision(ConfidenceBand Band, IReadOnlyList<string> Reasons);

/// <summary>
/// The confirmation gate (spaarke-rules-engine-r1 task 500; FR-28, FR-33; design 9, 9.0 trust tiers, 9.0a thresholds; ADR-041, ADR-013): one pure
/// decision for every channel.
/// </summary>
/// <remarks>
/// <para><b>R1 rules.</b> The feed, email, request and third-party channels produce at most <see cref="ConfidenceBand.Yellow"/>: a signal-map
/// trust of green is capped to yellow (the authenticated-feed green is R2, out of scope). An AI-only resolution is yellow when its confidence is
/// at or above the Action type's high threshold and red otherwise, and red when either number is missing or not a number. A weak right match, a
/// failed post-check and an untrusted signal are red. <b>There is no green</b>: the return type has no such value.</para>
/// <para><b>AI never decides dates or rules.</b> The gate only grades a resolution someone else produced; the dates and rules come from the
/// engine at confirmation (ADR-013).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>SignalMapResolver</c> (task 115) gives the trust, ADR-041's
/// confirmation policy is reused (no new gate engine, design 9). (2) Extension: this maps that trust and the interpreter's score to the band;
/// no existing component maps either. (3) Cost of doing nothing: each channel invents its own review flow (FR-28).</para>
/// </remarks>
internal static class CandidateGate
{
    /// <summary>Decides the band of <paramref name="signal"/>.</summary>
    internal static GateDecision Decide(CandidateSignal signal)
    {
        ArgumentNullException.ThrowIfNull(signal);

        var reasons = new List<string>();
        if (signal.RightMatch != RightMatch.Exact)
            reasons.Add(GateCodes.RightMatchWeak);

        if (signal.FailedChecks.Count > 0)
            reasons.Add(GateCodes.PostCheckFailed);

        switch (signal.Resolution.Method)
        {
            case ResolutionMethod.Ai:
                if (AiScoreReason(signal.Resolution.Confidence, signal.AiHighThreshold) is { } aiReason)
                    reasons.Add(aiReason);
                break;

            default:
                // A code, a form number or a title: the signal map's trust, capped at yellow. Green and yellow both earn yellow;
                // red, or no trust given, is red.
                if (signal.Trust is not (SignalMapTrust.Yellow or SignalMapTrust.Green))
                    reasons.Add(GateCodes.SignalTrustRed);
                break;
        }

        return reasons.Count == 0
            ? new GateDecision(ConfidenceBand.Yellow, [])
            : new GateDecision(ConfidenceBand.Red, reasons);
    }

    /// <summary>Why an AI score does not earn yellow, or null when it does. The one place the score rule lives (the interpreter's result reads it too).</summary>
    internal static string? AiScoreReason(double? confidence, double? highThreshold)
    {
        if (!IsFraction(confidence) || !IsFraction(highThreshold))
            return GateCodes.AiConfidenceUnusable;

        return confidence < highThreshold ? GateCodes.AiBelowThreshold : null;
    }

    private static bool IsFraction(double? value) => value is { } number && !double.IsNaN(number) && number >= 0d && number <= 1d;
}
