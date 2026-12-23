using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.Ip;

/// <summary>The derived status columns of a right: written together, never by a caller.</summary>
/// <param name="Lifecycle">The lifecycle (<c>sprk_lifecycle</c>), from the stage.</param>
/// <param name="St27State">The ST.27 state: the stage's, or for a Closed right the closed reason's.</param>
/// <param name="St27Stage">The ST.27 stage, from the stage.</param>
public sealed record IpStatusValues(long Lifecycle, long? St27State, long? St27Stage)
{
    /// <summary>The derived columns (a choice value as its number, a missing ST.27 value as a clear).</summary>
    public IReadOnlyDictionary<string, object?> ToColumns() => new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
    {
        [IpStatus.LifecycleColumn] = Lifecycle,
        [IpStatus.St27StateColumn] = St27State,
        [IpStatus.St27StageColumn] = St27Stage,
    };

    /// <summary>Whether the derived lifecycle is Closed.</summary>
    public bool IsClosed => Lifecycle == IpStatus.ClosedLifecycle;
}

/// <summary>What <see cref="IpStatus.Evaluate"/> decides on.</summary>
/// <param name="Stage">The right's stage; <c>null</c> when it names none.</param>
/// <param name="ClosedReason">The right's closed reason; <c>null</c> when it names none, or when it was not read (a stage that does not close).</param>
/// <param name="ClosedReasonNamed">Whether the right names a closed reason.</param>
/// <param name="RightIpType">The right's IP type; <c>null</c> when it names none.</param>
/// <param name="LifecycleNamed">Whether the row names the lifecycle (a value or a clear).</param>
/// <param name="NamedLifecycle">The lifecycle the row names, when it is a number.</param>
public sealed record IpStatusInput(
    IpStageFacts? Stage, IpClosedReasonFacts? ClosedReason, bool ClosedReasonNamed, long? RightIpType, bool LifecycleNamed, long? NamedLifecycle);

/// <summary>What the status core reads of a right: the lookups it names and what it says of its lifecycle.</summary>
public sealed record IpStatusRow(Guid? StageId, Guid? ClosedReasonId, long? RightIpType, bool LifecycleNamed, long? NamedLifecycle);

/// <summary>
/// What the status core came to: a finding (a refusal, an undecided read or not-found), or the derived columns; with the stage and
/// closed reason it read (the typed stage change needs them for the Decision Record of a non-routine close).
/// </summary>
public sealed record IpStatusOutcome(IpFinding? Finding, IpStatusValues? Derived, IpStageFacts? Stage, IpClosedReasonFacts? ClosedReason)
{
    /// <summary>Whether this is a close for a non-routine reason: a Decision (FR-14), which only the typed stage change writes.</summary>
    public bool IsNonRoutineClose => Derived is { IsClosed: true } && ClosedReason is { NonRoutine: true };
}

/// <summary>
/// spaarke-ip-module-r1 task 023 (FR-06, FR-14; design §5.5.5), moved from the BFF's <c>IpStatusRules</c> in task 029d: the status
/// of a right. The lifecycle and the ST.27 state and stage are DERIVED from the stage row (for a Closed right the ST.27 state from
/// the closed-reason row); a write that names a different lifecycle is refused, a close needs a closed reason, a closed reason
/// needs a closing stage, and the stage is of the right's IP type. Pure: the stage and closed reason are facts
/// (<see cref="IpRuleFacts.StageStatus"/>, <see cref="IpRuleFacts.ClosedReason"/>), and the closed reason is read only for a
/// closing stage whose cheap rules pass. Who may write a close is the caller's: the BFF refuses a non-routine close on create, and
/// the registry form (<see cref="IpStatusDerivation"/>) adds the import's closed-on-landing rule.
/// </summary>
public static class IpStatus
{
    /// <summary>The right's closed-reason lookup.</summary>
    public const string ClosedReasonColumn = "sprk_closedreasonid";

    /// <summary>The right's lifecycle: derived from the stage, never written directly.</summary>
    public const string LifecycleColumn = "sprk_lifecycle";

    /// <summary>The right's ST.27 state: from the stage; for a Closed right from the closed reason.</summary>
    public const string St27StateColumn = "sprk_st27state";

    /// <summary>The right's ST.27 stage: from the stage row.</summary>
    public const string St27StageColumn = "sprk_st27stage";

    /// <summary>The stage table.</summary>
    public const string StageTable = "sprk_ipstage_ref";

    /// <summary>The closed-reason table.</summary>
    public const string ClosedReasonTable = "sprk_ipclosedreason_ref";

    /// <summary>The lifecycle option of a Planned stage (global choice <c>sprk_iplifecycle</c>: Planned, Pending, In force, Closed).</summary>
    public const long PlannedLifecycle = 659490000;

    /// <summary>The lifecycle option of a Closed stage (global choice <c>sprk_iplifecycle</c>: Planned, Pending, In force, Closed).</summary>
    public const long ClosedLifecycle = 659490003;

    /// <summary>The columns the status derives: never written by a caller.</summary>
    public static IReadOnlySet<string> DerivedColumns { get; } =
        new HashSet<string>([LifecycleColumn, St27StateColumn, St27StageColumn], StringComparer.OrdinalIgnoreCase);

    private const string Subject = "its status";

    /// <summary>A stand-in closed reason: lets the cheap rules decide before the closed reason is read.</summary>
    private static readonly IpClosedReasonFacts CheapRulesProbe = new(Guid.Empty, "probe", false, 0, false);

    /// <summary>
    /// The derived columns of <paramref name="input"/>, or the first refusal. A right with no stage has no status: it derives nothing.
    /// </summary>
    public static (IpFinding? Finding, IpStatusValues? Derived) Evaluate(IpStatusInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Stage is null)
        {
            if (input.LifecycleNamed)
            {
                return (IpFinding.Refused(IpRefusalCodes.LifecycleWrittenDirectly,
                    "the lifecycle follows the stage and is never written directly, and this right names no stage"), null);
            }

            return input.ClosedReasonNamed
                ? (IpFinding.Refused(IpRefusalCodes.ClosedReasonWithoutClose,
                    "a closed reason belongs to a closing stage, and this right names no stage"), null)
                : (null, null);
        }

        var stage = input.Stage;
        if (input.RightIpType != stage.IpType)
        {
            return (IpFinding.Refused(IpRefusalCodes.StageIpTypeMismatch,
                $"stage {stage.Code} is for a different IP type than this right's"), null);
        }

        if (input.LifecycleNamed && input.NamedLifecycle != stage.Lifecycle)
        {
            return (IpFinding.Refused(IpRefusalCodes.LifecycleWrittenDirectly,
                $"the lifecycle follows the stage and is never written directly; stage {stage.Code} gives a different one"), null);
        }

        if (stage.Lifecycle != ClosedLifecycle)
        {
            return input.ClosedReasonNamed
                ? (IpFinding.Refused(IpRefusalCodes.ClosedReasonWithoutClose,
                    $"stage {stage.Code} does not close the right, so it takes no closed reason"), null)
                : (null, new IpStatusValues(stage.Lifecycle, stage.St27State, stage.St27Stage));
        }

        if (!input.ClosedReasonNamed)
        {
            return (IpFinding.Refused(IpRefusalCodes.CloseWithoutReason,
                $"stage {stage.Code} closes the right, which needs a closed reason"), null);
        }

        if (input.ClosedReason is null)
        {
            return (IpFinding.Undecided(IpRefusalCodes.CheckFailed,
                "the right's closed reason could not be read, so its status could not be decided"), null);
        }

        // The ST.27 state of a Closed right is the closed reason's (design §5.5.5): one Closed stage cannot tell a restorable right
        // from a terminated one. The ST.27 stage stays the Closed stage's.
        return input.ClosedReason.St27State is { } state
            ? (null, new IpStatusValues(stage.Lifecycle, state, stage.St27Stage))
            : (IpFinding.Undecided(IpRefusalCodes.CheckFailed,
                $"closed reason {input.ClosedReason.Code} has no ST.27 state, so the right's status could not be decided"), null);
    }

    /// <summary>
    /// The facts <see cref="Plan"/> may read for <paramref name="row"/>, for a host that loads them up front: the stage, and the
    /// closed reason when one is named.
    /// </summary>
    public static IReadOnlyList<ReferenceFactRequest> FactsFor(IpStatusRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var facts = new List<ReferenceFactRequest>(2);
        if (row.StageId is { } stage)
            facts.Add(IpRuleFacts.StageStatus.For(stage));
        if (row.ClosedReasonId is { } reason)
            facts.Add(IpRuleFacts.ClosedReason.For(reason));
        return facts;
    }

    /// <summary>
    /// The status of <paramref name="row"/>: <see cref="IpRuleStep.Pending"/> while a fact it reads is not loaded, else
    /// <see cref="IpRuleStep.Status"/>. The stage is read first; the closed reason only for a closing stage whose cheap rules (IP
    /// type, lifecycle) pass with a stand-in reason. A record that does not exist is not-found; one that could not be read is
    /// undecided <see cref="IpRefusalCodes.CheckFailed"/>.
    /// </summary>
    public static IpRuleStep Plan(IpStatusRow row, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(refs);

        IpStageFacts? stage = null;
        if (row.StageId is { } stageId)
        {
            if (IpRuleStep.Read(refs, IpRuleFacts.StageStatus, stageId, "the right's stage", Subject, out var read) is { } stop)
                return Stopped(stop, null);
            stage = read;
        }

        IpClosedReasonFacts? reason = null;
        if (stage is { Lifecycle: ClosedLifecycle } && row.ClosedReasonId is { } reasonId
            && Evaluate(Input(row, stage, CheapRulesProbe)).Finding is null)
        {
            if (IpRuleStep.Read(refs, IpRuleFacts.ClosedReason, reasonId, "the right's closed reason", Subject, out var read) is { } stop)
                return Stopped(stop, stage);
            reason = read;
        }

        var (finding, derived) = Evaluate(Input(row, stage, reason));
        return new IpRuleStep.Status(new IpStatusOutcome(finding, finding is null ? derived : null, stage, reason));
    }

    private static IpStatusInput Input(IpStatusRow row, IpStageFacts? stage, IpClosedReasonFacts? reason) =>
        new(stage, reason, row.ClosedReasonId is not null, row.RightIpType, row.LifecycleNamed, row.NamedLifecycle);

    private static IpRuleStep Stopped(IpRuleStep stop, IpStageFacts? stage) =>
        stop is IpRuleStep.Decided decided ? new IpRuleStep.Status(new IpStatusOutcome(decided.Finding, null, stage, null)) : stop;
}
