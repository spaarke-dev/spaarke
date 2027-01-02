using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Timeline;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>Whether the rules could be asked about a right's renewal (<see cref="RenewalInputsReader.PlanRightAsync"/>).</summary>
internal enum RenewalRightPlanState
{
    /// <summary>They were asked: <see cref="RenewalRightPlan.Slots"/> holds what each slot answers.</summary>
    Planned,

    /// <summary>The right has no facts for this caller.</summary>
    FactsNotFound,

    /// <summary>The facts are not IP's.</summary>
    FactsNotLive,

    /// <summary>The right's links are still being written, so its earliest priority is not known yet.</summary>
    LinksPending,

    /// <summary>The facts and the renewal rows are not of one moment: the right is read again.</summary>
    RowsDiffer,

    /// <summary>The right names a family and the row of that family is not found. A read of it that faults is thrown.</summary>
    FamilyNotFound,
}

/// <summary>What the rules expect of one slot of a right now, and the fingerprint of what that was planned from.</summary>
/// <param name="Expected">The planner's answer (<see cref="ExpectedRenewal.For"/>).</param>
/// <param name="Fingerprint">Today's inputs of the expected period, by this build's planner; null when no period is expected or the inputs have none
/// (another period of the right has an outcome this build does not know, among others).</param>
internal sealed record RenewalSlotPlan(ExpectedRenewalResult Expected, string? Fingerprint);

/// <summary>What the release that was given expects of a right, for a caller that has no Action (task 405l).</summary>
/// <param name="State">Whether the rules were asked.</param>
/// <param name="Facts">The facts they were asked with; null unless <paramref name="State"/> is Planned.</param>
/// <param name="Slots">One answer for each slot; never empty when <paramref name="State"/> is Planned, and empty otherwise.</param>
internal sealed record RenewalRightPlan(RenewalRightPlanState State, FactSnapshot? Facts, IReadOnlyList<RenewalSlotPlan> Slots)
{
    /// <summary>What the rules were asked with; null when they were not.</summary>
    public ProjectionContext? AskedWith { get; init; }

    /// <summary>The right names its family, and that family was read.</summary>
    public bool FamilyIsKnown { get; init; }

    /// <summary>
    /// What the rules give the newest period that stands abandoned under a standing instruction, as a check pass of it would be planned
    /// (<see cref="RenewalInputsReader.CheckPassFactsAsync"/>), one entry for each slot that plans it. Empty when no period stands so, or none of the slots gives it.
    /// </summary>
    public IReadOnlyList<RenewalSlotPlan> OfAbandoned { get; init; } = [];

    internal static RenewalRightPlan NotAsked(RenewalRightPlanState state) => new(state, null, []);
}
