namespace Spaarke.Rules.Plans;

/// <summary>
/// The closed set of intent kinds an outcome plan may carry (ADR-039, design 8.1). The spelling in JSON is the C# name. A kind that
/// is not here has no handler in the executor (task 402) and fails the run, so a new kind is a deliberate change: here, in
/// <see cref="PlanIntent"/>, in <see cref="OutcomeIntentMap"/> and in the executor registry.
/// </summary>
public enum IntentKind
{
    /// <summary>Creates a Task (a block member) or records a system Action: one <c>sprk_event</c> row (design 8.1 CreateEvent).</summary>
    CreateTask,

    /// <summary>Closes or supersedes open Tasks (design 8.1 CloseEvent / SupersedeEvent).</summary>
    CloseTask,

    /// <summary>Writes one allow-listed asset field (design 8.1 UpdateField).</summary>
    UpdateField,

    /// <summary>Proposes one related record (design 8.1 CreateRecord).</summary>
    CreateRecord,

    /// <summary>Proposes a family of related records, one per member (design 8.6).</summary>
    CreateFamilyMembers,

    /// <summary>Notifies a role in-app or in a digest.</summary>
    Notify,

    /// <summary>Prepares an email as a draft. Nothing is sent by the plan (D-DK-08).</summary>
    EmailDraft,

    /// <summary>Raises the next renewal period for the IP module (W3, contract 1.2.0).</summary>
    RaiseRenewal,

    /// <summary>A recalculated change to a Task or field a person has edited or accepted: held for acceptance, never an overwrite (FR-17).</summary>
    HoldChange,
}

/// <summary>What a <see cref="CreateTaskIntent"/> creates: a Task, or a system Action (design 8.1, "CreateEvent (system Action)").</summary>
public enum PlanEventKind
{
    /// <summary>A Task: a deadline or a piece of work with a due date.</summary>
    Task,

    /// <summary>A system Action: internal chaining (a lapse, a status change) with a base date.</summary>
    SystemAction,
}

/// <summary>Whether a <see cref="CloseTaskIntent"/> closes Tasks with an outcome or supersedes them.</summary>
public enum CloseDisposition
{
    /// <summary>Close with a completion outcome (design 8.1 CloseEvent).</summary>
    Close,

    /// <summary>Supersede: the Tasks are replaced by newer ones (design 8.1 SupersedeEvent).</summary>
    Supersede,
}
