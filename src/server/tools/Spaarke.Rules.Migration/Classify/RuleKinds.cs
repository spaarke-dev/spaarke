namespace Spaarke.Rules.Migration.Classify;

/// <summary>What a legacy rule becomes in the new design (review Q10.2 and R2: three artifact kinds, not one).</summary>
public static class ArtifactKinds
{
    public const string Rule = "rule";
    public const string SignalMapEntry = "signal-map-entry";
    public const string ActionTypeEntry = "action-type-entry";
    public const string None = "none";
}

/// <summary>A rule kind (the review's pattern code) with its design equivalent.</summary>
public sealed record RuleKind(string Code, string DesignEquivalent);

/// <summary>
/// The rule kinds of the legacy review, section Q1.1, assigned to every legacy rule.
/// <c>T-OTHER</c> and <c>EMPTY</c> are the two catch-alls: a rule that lands there is reported as broken.
/// </summary>
public static class RuleKinds
{
    public static readonly RuleKind ActTask = new("ACT-TASK", "DeadlineFamily on the Action base date");
    public static readonly RuleKind IpTask = new("IP-TASK", "DeadlineFamily on an asset-date anchor");
    public static readonly RuleKind DocAction = new("DOC-ACTION", "Signal-map entry (not a rule)");
    public static readonly RuleKind IpCycle1 = new("IP-CYCLE1", "CycleSchedule first period, or DeadlineFamily on an asset date when one-shot");
    public static readonly RuleKind ManualAction = new("MANUAL-ACTION", "Action type catalog entry (not a rule)");
    public static readonly RuleKind TMiss = new("T-MISS", "DeadlineFamily tier, activation on Missed");
    public static readonly RuleKind DocTask = new("DOC-TASK", "Signal-map entry for an outgoing filing, or a deadline needing a synthesised Action type");
    public static readonly RuleKind TRecur = new("T-RECUR", "CycleSchedule next period on the completion Action");
    public static readonly RuleKind IpDerive = new("IP-DERIVE", "FieldDerivation");
    public static readonly RuleKind Close = new("CLOSE", "closedByAction / CloseEvent");
    public static readonly RuleKind TExt = new("T-EXT", "DeadlineFamily tier, activation on Outcome(Extended)");
    public static readonly RuleKind TDoneTask = new("T-DONE-TASK", "Completion Action plus DeadlineFamily");
    public static readonly RuleKind TCreated = new("T-CREATED", "Anchor on a date carried by another task (gap G7)");
    public static readonly RuleKind IpAction = new("IP-ACTION", "Milestone Action raised from an asset date");
    public static readonly RuleKind TDoneClose = new("T-DONE-CLOSE", "Completion Action plus closedByAction");
    public static readonly RuleKind ActAction = new("ACT-ACTION", "System Action or alias");
    public static readonly RuleKind TDoneAction = new("T-DONE-ACTION", "Completion Action declared on the Task type");
    public static readonly RuleKind TOther = new("T-OTHER", "Task-chain rule that fits no pattern (broken)");
    public static readonly RuleKind Empty = new("EMPTY", "No outcomes: drop (broken)");

    public static IReadOnlyList<RuleKind> All { get; } =
    [
        ActTask, IpTask, DocAction, IpCycle1, ManualAction, TMiss, DocTask, TRecur, IpDerive, Close,
        TExt, TDoneTask, TCreated, IpAction, TDoneClose, ActAction, TDoneAction, TOther, Empty,
    ];

    /// <summary>The artifact a rule of this kind becomes. A DOC-TASK with no due date logs an outgoing filing: a signal-map entry.</summary>
    public static string ArtifactOf(RuleKind kind, bool hasDueOffset)
    {
        if (kind == DocAction)
        {
            return ArtifactKinds.SignalMapEntry;
        }

        if (kind == ManualAction)
        {
            return ArtifactKinds.ActionTypeEntry;
        }

        if (kind == DocTask && !hasDueOffset)
        {
            return ArtifactKinds.SignalMapEntry;
        }

        return kind == Empty ? ArtifactKinds.None : ArtifactKinds.Rule;
    }
}
