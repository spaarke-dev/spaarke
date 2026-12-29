using Sprk.Bff.Api.Services.Rules.Evaluation;

namespace Sprk.Bff.Api.Services.Rules.Execution.Deletion;

/// <summary>What the read "what hangs on this Action" answered. <see cref="CannotTell"/> is the default on purpose: an answer nobody gave is never "nothing hangs on it".</summary>
internal enum ActionDeletionReadState
{
    /// <summary>It cannot be said (<see cref="ActionDeletionRead.Code"/>). Nothing may be deleted on this answer.</summary>
    CannotTell = 0,

    /// <summary>Everything that hangs on the Action is in the answer.</summary>
    Read = 1,

    /// <summary>There is no row of this id (Dataverse's own answer).</summary>
    NotFound = 2,

    /// <summary>The row is one the engine made and is no Action: a Task, a held item, a notice or a claim.</summary>
    NotAnAction = 3,
}

/// <summary>What a row that goes with an Action is. For a warning and for the marks; it decides nothing about trust.</summary>
internal enum ActionDeletionRowKind
{
    /// <summary>A Task that is open work.</summary>
    OpenTask,

    /// <summary>A Task that is not open work.</summary>
    ClosedTask,

    /// <summary>A closed due or grace Task of a renewal period whose own outcome says Completed. The Task says it, not IP's record of the payment.</summary>
    PaidTask,

    /// <summary>The record that a period is not to be renewed.</summary>
    DoNotRenewRecord,

    /// <summary>Waits for a person: a held Task or a held change, or one that waited.</summary>
    HeldItem,

    /// <summary>A notice on a right.</summary>
    Notice,

    /// <summary>The open Task that asks for the true outcome of a renewal period that was closed by mistake: nothing asks for it any more once it is gone. Closed, it is a
    /// <see cref="Notice"/>.</summary>
    MistakeToCorrect,

    /// <summary>The claim of a renewal period: without it the period counts as never raised by this Action.</summary>
    PeriodClaim,

    /// <summary>Any other row that holds a place for an outcome and is no work of a person.</summary>
    Claim,
}

/// <summary>What happens to a later Action that is kept when the chosen one is deleted.</summary>
internal enum ActionWhenKept
{
    /// <summary>It goes on: its Tasks close, and its renewal period is followed by the next one. Also every Action whose own source Action stays.</summary>
    GoesOn,

    /// <summary>Its Tasks close and complete. An evaluation of it that has not run yet, or runs again, plans nothing.</summary>
    PlansNothingMore,

    /// <summary>It does not say which Action it came from, so once that is deleted its Tasks cannot be closed by the engine's route either.</summary>
    CannotGoOn,
}

/// <summary>One row that goes with an Action.</summary>
/// <param name="Id">The row.</param>
/// <param name="RowVersion">Its version when it was read: the delete is conditional on it.</param>
/// <param name="Kind">What it is.</param>
/// <param name="RightId">The right it is about, from its own proven stamp.</param>
/// <param name="Period">The renewal period it is a part of, if any. For a period that was closed by mistake it is read from the Task's name, which a person can change: then it
/// is null.</param>
/// <param name="IsOpen">Whether its status is that of open work, whatever its kind.</param>
internal sealed record ActionDeletionRow(Guid Id, long RowVersion, ActionDeletionRowKind Kind, Guid? RightId, int? Period, bool IsOpen);

/// <summary>An Action with the rows that go with it.</summary>
/// <param name="Id">The Action.</param>
/// <param name="RowVersion">Its version when it was read.</param>
/// <param name="SourceActionId">The Action it hangs on; null for the chosen one.</param>
/// <param name="RightId">The right it is about. An engine Action's is its own proven one.</param>
/// <param name="TypeCode">Its type.</param>
/// <param name="Period">The renewal period whose end it records, if its key is that of a period without a mark. When it is kept and the Action its period was raised under goes, a
/// mistake in that period can only be corrected by hand afterwards (<c>IpRenewalCompletionCodes.MistakeAfterDelete</c>), and the next period is not planned by itself in that case; the
/// warning of the delete says both.</param>
/// <param name="BaseDate">Its date.</param>
/// <param name="WhenKept">What happens to it when the chosen Action alone is deleted.</param>
/// <param name="Rows">What goes with it, by id. Empty: nothing.</param>
internal sealed record ActionDeletionNode(
    Guid Id, long RowVersion, Guid? SourceActionId, Guid? RightId, string? TypeCode, int? Period, DateOnly? BaseDate, ActionWhenKept WhenKept,
    IReadOnlyList<ActionDeletionRow> Rows)
{
    /// <summary>What an Action of the engine recorded, for the marks of its delete; null for a person's Action or IP's. The key and the source Action are proven values. The run is
    /// a column of the same proven row that its seal does not cover.</summary>
    internal ActionDeletionOutcome? Outcome { get; init; }
}

/// <summary>The answer of <see cref="ActionDeletion.ReadAsync"/>.</summary>
/// <param name="State">What it is.</param>
/// <param name="Chosen">The Action asked about; set only for <see cref="ActionDeletionReadState.Read"/>.</param>
/// <param name="Later">The Actions that hang on it, directly or through another, nearest first; empty for every other state.</param>
/// <param name="Code">For <see cref="ActionDeletionReadState.CannotTell"/>: why (<see cref="ActionDeletionCodes"/>).</param>
internal sealed record ActionDeletionRead(ActionDeletionReadState State, ActionDeletionNode? Chosen, IReadOnlyList<ActionDeletionNode> Later, string? Code)
{
    internal static ActionDeletionRead CannotTell(string code) => new(ActionDeletionReadState.CannotTell, null, [], code);
}

/// <summary>The person's choice.</summary>
internal enum ActionDeletionChoice
{
    /// <summary>The chosen Action and what goes with it. Every later Action is kept.</summary>
    ThisAction = 1,

    /// <summary>The chosen Action and every later one, each with what goes with it.</summary>
    AllActions = 2,
}

/// <summary>The marks to write in the transaction that deletes one Action.</summary>
/// <param name="ActionId">The Action that transaction deletes.</param>
/// <param name="Requests">The creates to put into it. Empty when every mark is there already.</param>
internal sealed record ActionDeletionPart(Guid ActionId, IReadOnlyList<Microsoft.Xrm.Sdk.Messages.CreateRequest> Requests);

/// <summary>The answer of <see cref="ActionDeletion.PrepareAsync"/>: the parts, or why there are none. Without parts nothing may be deleted; it may be tried again.</summary>
/// <param name="Parts">One for each Action that goes, in the order to delete them when they do not go in one transaction: the farthest first, the chosen one last.</param>
/// <param name="Code">Why there are none.</param>
internal sealed record ActionDeletionPreparation(IReadOnlyList<ActionDeletionPart>? Parts, string? Code);

/// <summary>Why a read or a preparation cannot tell (ADR-015: codes only).</summary>
internal static class ActionDeletionCodes
{
    /// <summary>A row that names the Action, or the Action itself, is not proven to be the engine's own.</summary>
    internal const string RowUnproven = "rules.action_delete.row_unproven";

    /// <summary>More rows hang on the Action than one read takes.</summary>
    internal const string TooManyRows = "rules.action_delete.too_many_rows";

    /// <summary>A read faulted, or its answer was not whole.</summary>
    internal const string Unavailable = "rules.action_delete.unavailable";

    /// <summary>A mark is there that cannot be read or trusted.</summary>
    internal const string MarkUnreadable = "rules.action_delete.mark_unreadable";

    /// <summary>An evaluation of the Action, or of a later one, is running and can still make rows. It may be tried again: an evaluation ends, and one that stopped without an end
    /// counts as running for a limited time only.</summary>
    internal const string EvaluationRunning = "rules.action_delete.evaluation_running";

    /// <summary>The owner of the marks is not exactly one team.</summary>
    internal const string OwnerUnresolved = "rules.action_delete.owner_unresolved";

    internal static readonly IReadOnlyList<string> All = [RowUnproven, TooManyRows, Unavailable, MarkUnreadable, EvaluationRunning, OwnerUnresolved];
}
