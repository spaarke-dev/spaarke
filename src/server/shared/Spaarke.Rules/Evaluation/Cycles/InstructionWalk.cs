using System.Globalization;
using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Evaluation.Cycles;

/// <summary>
/// The walk over the levels of the client's standing renewal instruction: the right, its procedural parent, its family, in that order (IP fact
/// contract 1.6.0, section 1.12). Which level ends the walk is said here only: whoever walks the levels asks <see cref="EndsAt"/> and holds no
/// copy of the rule.
/// </summary>
/// <remarks>
/// A from-period counts the periods of the record it is stored on. So a parent or family level that starts after period 1 is not carried over to
/// a right below it: the walk ends there for every period and for everything that level holds (code, service start date), no level behind it is
/// asked, and the period has no standing decision. The right's own level from any period from 1 on, and a parent or family level that applies
/// from period 1, are read as the contract says.
/// </remarks>
public static class InstructionWalk
{
    /// <summary>The source code of the right's own level.</summary>
    public const string Right = "RIGHT";

    /// <summary>The source code of the procedural parent's level.</summary>
    public const string Parent = "PARENT";

    /// <summary>The source code of the family's level.</summary>
    public const string Family = "FAMILY";

    /// <summary>
    /// What a person is told about a period whose walk ended at a parent or family level (<see cref="EndedAtRelatedLevel"/>), and about no other one. It names
    /// no level, record or value.
    /// </summary>
    public const string NotAppliedText =
        "An instruction from a related record was not applied to this period, because the years may be counted differently there. If nobody has decided yet, please decide for this period.";

    // How the fact document says that a right has no level: a first level with these two codes and no from-period.
    internal const string DefaultSource = "DEFAULT";

    /// <summary>
    /// Whether a level that holds an instruction ends the walk, for every period. Asked for each level the walk reaches, before the level is used
    /// or passed, and never for a level behind the one that covers the period. False means that the ordinary rule goes on (the level covers the
    /// period, or passes it to the next). The answer for a right without any level (source DEFAULT) is not a level and is not asked about.
    /// </summary>
    /// <param name="source">The level's source code, compared exactly. A null, empty or unknown one ends the walk.</param>
    /// <param name="fromPeriod">The level's from-period; null when the level has none and so applies to every period. One below 1 ends the walk.</param>
    public static bool EndsAt(string? source, long? fromPeriod) =>
        source is not (Right or Parent or Family) || fromPeriod < 1 || RelatedLevelThatEnds(source, fromPeriod) is not null;

    /// <summary>
    /// The parent or family level that ends the walk because it starts after period 1; null for every other level, also for one that ends the walk for
    /// another reason (a from-period below 1, an unknown source). It tells the end a person is told about on the period's Tasks from the end that is only
    /// logged. Whenever it answers a level, <see cref="EndsAt"/> is true.
    /// </summary>
    /// <param name="source">The level's source code, compared exactly.</param>
    /// <param name="fromPeriod">The level's from-period; null when the level has none.</param>
    public static string? RelatedLevelThatEnds(string? source, long? fromPeriod) => source is Parent or Family && fromPeriod > 1 ? source : null;

    /// <summary>
    /// Whether the plan's walk ended at a parent or family level that starts after period 1, as the renewal's own trace says. False when the trace does not say:
    /// Monitor only, and a plan stored before the trace named whose level each one is.
    /// </summary>
    /// <param name="renewal">The renewal, of a plan just made or of a stored one.</param>
    public static bool EndedAtRelatedLevel(RaiseRenewalIntent renewal) => WalkOf(renewal).RelatedEnd is not null;

    /// <summary>
    /// Whether the plan's walk ended at a level that cannot be used for another reason: a from-period below 1, or a source that is none of the three. No person is told
    /// on the period's Tasks; the run logs it. False when the trace does not say, as for <see cref="EndedAtRelatedLevel"/>.
    /// </summary>
    /// <param name="renewal">The renewal.</param>
    public static bool EndedAtUnusableLevel(RaiseRenewalIntent renewal) => WalkOf(renewal) is { Ended: true, RelatedEnd: null };

    /// <summary>
    /// Whose level covers the renewal's period, as its own trace says: <see cref="Right"/>, <see cref="Parent"/> or <see cref="Family"/>. Null when no level does,
    /// when the walk ended, and when the trace does not say.
    /// </summary>
    /// <param name="renewal">The renewal, of a plan just made or of a stored one.</param>
    public static string? CoveringLevel(RaiseRenewalIntent renewal) => WalkOf(renewal).Source;

    /// <summary>
    /// The service start date of the level that covers the period, as the renewal's own trace names it; null when the trace names none. The level is found as the
    /// planner finds it, so a fact the trace holds for another reason is not taken for it. A plan without the sources of the levels is read by their from-periods.
    /// </summary>
    internal static LocalDate? TracedServiceStart(RaiseRenewalIntent renewal) =>
        WalkOf(renewal).Level is { } covering && FactOf(renewal, covering.ServiceStart)?.Value is { } text && LocalDatePattern.Iso.Parse(text) is { Success: true } date
            ? date.Value
            : null;

    /// <summary>
    /// What the client's standing instruction decides of the renewal's period, one of <see cref="RenewalStandingDecision"/>, by the planner's own rule
    /// (<see cref="StandingInstruction.Decides"/>): <see cref="RenewalStandingDecision.None"/> when it leaves the period to a person. Unlike
    /// <see cref="RaiseRenewalIntent.StandingDecision"/>, which says the instruction whatever became of it.
    /// </summary>
    /// <param name="renewal">The renewal, of a plan just made or of a stored one.</param>
    public static string DecisionOf(RaiseRenewalIntent renewal)
    {
        ArgumentNullException.ThrowIfNull(renewal);
        var code = renewal.StandingDecision ?? RenewalStandingDecision.None;
        return new StandingInstruction { Code = code, ServiceStart = TracedServiceStart(renewal), Walked = [] }.Decides(renewal.DueDate) ? code : RenewalStandingDecision.None;
    }

    /// <summary>The first level of a right without any instruction (source DEFAULT): an answer, not a level, so nothing asks whether it ends the walk.</summary>
    internal static bool IsNoLevel(StandingInstructionLevel level, string? code, string? source, long? fromPeriod) =>
        level.Holder is null && code == StandingInstruction.AskCode && source == DefaultSource && fromPeriod is null;

    /// <summary>
    /// The one walk over a plan's trace, for every reader above: the levels the planner reached, in its order. A from-period that is there and cannot be read
    /// stops it with no answer; it is never taken for "no from-period".
    /// </summary>
    private static TracedWalk WalkOf(RaiseRenewalIntent renewal)
    {
        ArgumentNullException.ThrowIfNull(renewal);
        foreach (var level in CyclePlanner.InstructionLevels)
        {
            if (FactOf(renewal, level.Code)?.Value is not { } code)
            {
                break;
            }

            var (said, from) = (FactOf(renewal, level.Source), FactOf(renewal, level.FromPeriod));
            long? fromPeriod = null;
            if (from?.Value is { } text)
            {
                if (!long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
                {
                    break;
                }

                fromPeriod = number;
            }

            if (said is not null)
            {
                if (from is null || IsNoLevel(level, code, said.Value, fromPeriod))
                {
                    break;
                }

                if (EndsAt(said.Value, fromPeriod))
                {
                    return new TracedWalk(null, null, true, RelatedLevelThatEnds(said.Value, fromPeriod));
                }
            }

            if (!(fromPeriod > renewal.PeriodNumber))
            {
                return new TracedWalk(level, said?.Value, false, null);
            }
        }

        return default;
    }

    private static TraceFact? FactOf(RaiseRenewalIntent renewal, string name) =>
        renewal.Trace.Facts.FirstOrDefault(fact => string.Equals(fact.Name, name, StringComparison.Ordinal));

    /// <param name="Level">The level that covers the period.</param>
    /// <param name="Source">Whose it is, when the trace says so.</param>
    /// <param name="Ended">A level ended the walk.</param>
    /// <param name="RelatedEnd">The parent or family level that ended it because it starts after period 1.</param>
    private readonly record struct TracedWalk(StandingInstructionLevel? Level, string? Source, bool Ended, string? RelatedEnd);
}
