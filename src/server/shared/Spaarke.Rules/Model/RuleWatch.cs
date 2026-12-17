namespace Spaarke.Rules.Model;

/// <summary>
/// The body of a Watch rule (design 6.3, schema $defs/watch): a silent-close window, an "expected by / lapses on" item that closes
/// on a confirming Action or on lapse, and records which.
/// </summary>
public sealed record RuleWatch
{
    public required string TaskType { get; init; }

    public required ContentTaskClass Class { get; init; }

    public required ContentGate Gate { get; init; }

    /// <summary>quick or confirm (validator rule).</summary>
    public required ContentCloseMode CloseMode { get; init; }

    /// <summary>The lapses-on date.</summary>
    public required IReadOnlyList<RuleStep> Formula { get; init; }

    /// <summary>Actions that close the watch as "confirmed".</summary>
    public required IReadOnlyList<string> ConfirmingActions { get; init; }

    /// <summary>The system Action recorded when the window lapses with no confirming Action. Absent: the watch closes as "lapsed" only.</summary>
    public string? LapseAction { get; init; }

    public string? Reminders { get; init; }

    /// <summary>Task 421: which role fills each of the watch Task's assignee slots (never the lapse Action's). Absent: the rule maps no slot.</summary>
    public RuleTaskAssignees? Assignees { get; init; }
}
