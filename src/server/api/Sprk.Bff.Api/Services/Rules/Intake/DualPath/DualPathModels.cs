using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Intake.DualPath;

/// <summary>
/// What two paths' readings of one Action came to (spaarke-rules-engine-r1 task 510; FR-34; design 9.0 step 4, 9.1 step 5). When several things
/// differ, the outcome is the first that applies in this order (a difference earlier in the list makes the later ones beside the point); every
/// difference is still listed in <see cref="DualPathVerdict.Differences"/>.
/// </summary>
internal enum DualPathOutcome
{
    /// <summary>Right, Action type code, office date, shared facts and (where both have one) the computed plans agree. Evidence is strengthened; the band is the deduper's (never above yellow).</summary>
    Agreed,

    /// <summary>The paths matched different rights. Nothing else is compared: a person decides the right first (red plus an escalation note).</summary>
    RightDiffers,

    /// <summary>The paths resolved different Action type codes (two channels, or the deterministic map and the AI interpreter). Red.</summary>
    ActionDiffers,

    /// <summary>The paths read different office dates. Red, with both dates (the authoritative path's date stands on the candidate).</summary>
    DateDiffers,

    /// <summary>Right, code and date agree but the computed plans do not (a computed date, or an intent only one plan has), or a plan cannot be read. Red.</summary>
    PlanDiffers,

    /// <summary>A fact both paths extracted carries different values. Red.</summary>
    FactsDiffer,
}

/// <summary>Which path a side of a comparison is: its best-authority source and how it resolved the Action type.</summary>
/// <param name="Channel">The channel of the side's most authoritative source.</param>
/// <param name="SignalRef">That source's raw signal id (never content).</param>
/// <param name="Method">How the side resolved the Action type code (an AI reading is <see cref="ResolutionMethod.Ai"/>).</param>
internal sealed record DualPathSide(CandidateChannel Channel, string SignalRef, ResolutionMethod Method);

/// <summary>One thing the two paths disagree about, with both values. Values are codes, ids, dates and extracted fact values (client data): never log them (ADR-015).</summary>
/// <param name="Field">What differs: <c>rightId</c>, <c>actionTypeCode</c>, <c>officeDate</c>, <c>fact:{name}</c>, <c>plan</c>, <c>plan:{intent}</c> or <c>plan:{intent}:{date field}</c>.</param>
/// <param name="AuthoritativeValue">The value the authoritative side read.</param>
/// <param name="OtherValue">The value the other side read.</param>
internal sealed record DualPathDifference(string Field, string AuthoritativeValue, string OtherValue);

/// <summary>
/// The result of verifying two readings of one Action.
/// </summary>
/// <param name="Outcome">How the comparison came out.</param>
/// <param name="Candidate">The one candidate that stands for both readings: yellow (never green) with both sources when they agree, red with both values as conflicting facts when they do not.
/// A candidate a person already handled (confirmed, corrected, dismissed) is never reopened or rewritten: an agreeing copy only adds its source; on a disagreement
/// this is the other, pending reading, red, with both values and the handled one's sources (when both were handled, the authoritative one, unchanged).</param>
/// <param name="Differences">Everything that differs, with both values; empty when the paths agree.</param>
/// <param name="AuthoritativeSide">The side whose reading stands on <paramref name="Candidate"/> (deterministic over AI, then feed over third-party data, email and request); when the other reading was already handled, the candidate is built on the other, pending one.</param>
/// <param name="OtherSide">The other side.</param>
/// <param name="Marker"><see cref="DualPathCodes.AgreedMarker"/> when the paths agreed; null otherwise.</param>
/// <param name="EscalationNote">A constant sentence for the review card when the paths disagree about the right itself; null otherwise.</param>
/// <param name="PlanCompared">Whether the computed plans were compared (both candidates carried one and the right, code and date agreed).</param>
internal sealed record DualPathVerdict(
    DualPathOutcome Outcome,
    DocketCandidate Candidate,
    IReadOnlyList<DualPathDifference> Differences,
    DualPathSide AuthoritativeSide,
    DualPathSide OtherSide,
    string? Marker,
    string? EscalationNote,
    bool PlanCompared);

/// <summary>The stable codes and constant texts of the dual-path verifier (ADR-015: codes, never text built from client data). Each code fits <c>sprk_processingjob.sprk_errorcode</c> (50 characters).</summary>
internal static class DualPathCodes
{
    /// <summary>The mark an agreed pair earns (acceptance: "marked dual-path agreed").</summary>
    internal const string AgreedMarker = "dual-path agreed";

    /// <summary>The paths matched different rights.</summary>
    internal const string RightDiffers = "rules.dualpath.right_differs";

    /// <summary>The paths resolved different Action type codes.</summary>
    internal const string ActionDiffers = "rules.dualpath.action_differs";

    /// <summary>The paths read different office dates.</summary>
    internal const string DateDiffers = "rules.dualpath.date_differs";

    /// <summary>The computed plans differ, or one cannot be read.</summary>
    internal const string PlanDiffers = "rules.dualpath.plan_differs";

    /// <summary>A shared fact carries different values.</summary>
    internal const string FactsDiffer = "rules.dualpath.facts_differ";

    /// <summary>The escalation note for <see cref="DualPathOutcome.RightDiffers"/> (a constant sentence: no right, code or date in it).</summary>
    internal const string RightDiffersNote =
        "The two sources disagree about which right this Action belongs to. A person must decide the right before anything is docketed.";

    /// <summary>The prefix of the conflicting facts the verifier writes onto a red candidate (so a later merge keeps it red). No extractor uses it.</summary>
    internal const string FactPrefix = "dualPath.";

    /// <summary>Every code, for the length test.</summary>
    internal static readonly IReadOnlyList<string> All = [RightDiffers, ActionDiffers, DateDiffers, PlanDiffers, FactsDiffer];
}
