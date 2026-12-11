using Spaarke.Rules.Dates;

namespace Spaarke.Rules.Timeline;

// What the host reads from settings (tasks 418 and 420) and hands to the projection: how far and how many steps it may look ahead, and
// the Actions the profile expects. Nothing here reads a store; the core is given values.

/// <summary>
/// An Action the profile expects the right to record, and when: <see cref="AnchorFact"/> plus <see cref="Lag"/>. The timeline shows
/// what the rules would create if the Action happened then (design 8.8, FR-20). The date is an estimate from a setting, never a fact
/// of the right: the projection labels it so (<see cref="ProjectedDateBasis.Estimated"/>) and no Task is ever created from it. When the
/// Action is a catalog milestone whose <c>recordsFact</c> the right already holds, recorded data wins: the Action is simulated on the
/// recorded date, its items are <see cref="ProjectedDateBasis.Computed"/>, and a
/// <see cref="ProjectionDiagnosticKind.ExpectedMilestoneRecorded"/> diagnostic says so (review R4b-2).
/// </summary>
/// <remarks>
/// Example: <c>US.PAT.OA.NONFINAL.MAILED</c>, anchor <c>asset.dates.filing</c>, lag <c>P14M</c>, stages <c>FILED</c> and
/// <c>EXAMINATION</c>: "a US application awaiting examination makes a first office action likely" (design 9.0a). The spec is read
/// against the right's facts as they are; it does not read another expectation's outcome.
/// </remarks>
public sealed class ExpectedActionSpec
{
    /// <summary>The Action type code expected (<c>US.PAT.OA.NONFINAL.MAILED</c>). Rules trigger on it as on any recorded Action.</summary>
    public required string ActionTypeCode { get; init; }

    /// <summary>The asset date fact the expected date counts from (<c>asset.dates.filing</c>). A missing or null fact is reported, and nothing is projected from this expectation.</summary>
    public required string AnchorFact { get; init; }

    /// <summary>The time from the anchor to the Action. Added once, with the date library's plus (no roll: an Action's date is not a deadline).</summary>
    public required DatePeriod Lag { get; init; }

    /// <summary>
    /// The stage codes (<c>asset.status.stageCode</c>) in which the Action is expected. Empty: any stage. A right outside these stages
    /// is not expected to record the Action, and the expectation is skipped without a report (decided, nothing to say).
    /// </summary>
    public IReadOnlyList<string> WhenStageCodes { get; init; } = [];

    /// <summary>
    /// Code facts the right holds once the Action is recorded, as <c>(fact, code)</c> pairs (for example <c>asset.status.stageCode</c>
    /// is <c>GRANTED</c>). The host records them when it records the Action and rules read them, so the simulation sets them for the
    /// rules this Action triggers (a maintenance cycle that starts only at stage GRANTED). Applied in ordinal order of the fact name.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, string>> SetsCodes { get; init; } = [];
}

/// <summary>
/// The bounds and the expectations of a projection, read from the host's settings (design 8.8, 14; FR-20). The projection never looks
/// further than <see cref="Horizon"/> from the as-of date and never takes more than <see cref="MaxSteps"/> steps, whatever the rules
/// would go on to produce; a cycle with 20 terms and a limit of 5 shows 5.
/// </summary>
/// <remarks>
/// A <b>step</b> is one Action simulated (an expected Action and every rule it triggers) or one further period of a cycle. The first
/// period of a cycle belongs to the step of the Action that starts it.
/// </remarks>
public sealed class ProjectionSettings
{
    /// <summary>The ceiling on <see cref="MaxSteps"/>: every step is one evaluation, and the projection is computed on read.</summary>
    public const int HardMaxSteps = 1000;

    /// <summary>How far ahead of the as-of date the projection looks (<c>P10Y</c>). Items dated after the as-of date plus this are not projected.</summary>
    public required DatePeriod Horizon { get; init; }

    /// <summary>The most steps the projection takes, at least 1 and at most <see cref="HardMaxSteps"/>.</summary>
    public required int MaxSteps { get; init; }

    /// <summary>The Actions the profile expects. Empty: nothing is projected from an estimate, only from recorded facts and cycles.</summary>
    public IReadOnlyList<ExpectedActionSpec> Expectations { get; init; } = [];

    /// <summary>Checks the settings. A setting that cannot be honoured is the host's to fix, so it is refused loudly rather than adjusted.</summary>
    /// <exception cref="ArgumentNullException">The horizon, the expectations, or a list or lag of an expectation is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="MaxSteps"/> is outside 1 to <see cref="HardMaxSteps"/>.</exception>
    /// <exception cref="ArgumentException">An expectation has a blank code, anchor or code fact, sets a fact twice, or two expectations name one Action type.</exception>
    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(Horizon);
        ArgumentNullException.ThrowIfNull(Expectations);
        if (MaxSteps < 1 || MaxSteps > HardMaxSteps)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxSteps), "The maximum step count is between 1 and " + HardMaxSteps.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var spec in Expectations)
        {
            ArgumentNullException.ThrowIfNull(spec);
            ArgumentException.ThrowIfNullOrWhiteSpace(spec.ActionTypeCode);
            ArgumentException.ThrowIfNullOrWhiteSpace(spec.AnchorFact);
            ArgumentNullException.ThrowIfNull(spec.Lag);
            ArgumentNullException.ThrowIfNull(spec.WhenStageCodes);
            ArgumentNullException.ThrowIfNull(spec.SetsCodes);
            if (!seen.Add(spec.ActionTypeCode))
            {
                throw new ArgumentException("The Action type '" + spec.ActionTypeCode + "' is expected twice; one expectation each.", nameof(Expectations));
            }

            var facts = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (fact, code) in spec.SetsCodes)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(fact);
                ArgumentException.ThrowIfNullOrWhiteSpace(code);
                if (!facts.Add(fact))
                {
                    throw new ArgumentException("The expectation of '" + spec.ActionTypeCode + "' sets the fact '" + fact + "' twice.", nameof(Expectations));
                }
            }
        }
    }
}
