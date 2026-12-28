using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

namespace Sprk.Bff.Api.Services.Rules.Execution;

/// <summary>
/// The claim-only row (spaarke-rules-engine-r1 task 413, <c>notes/task-413-design-escalation.md</c> D7 and D9): the executor claim for a
/// new-version intent id, held by an engine row that is nothing but the claim. Recalculation writes it so a later <c>rules.evaluate</c> of
/// the Action is AlreadyApplied instead of a duplicate Task. Its shape is defined once, here: <see cref="Create"/> builds it and
/// <see cref="Is"/> recognises it, so the two cannot drift apart. None is written for a renewal period's Task (task 405n, slice 2g): the executor looks for that
/// Task before every create, under any key, and a claim that stays after the Task was deleted would keep the period without one.
/// </summary>
/// <remarks>
/// <para><b>Shape.</b> Engine-stamped; confirmation state AutoCreated; its name exactly <see cref="NameOf"/> its rule key; NOT a Task (no
/// event type, never assigned: <see cref="EngineEventCreate.IsTask"/> false); and none of <see cref="AbsentColumns"/>: no member key, block
/// id or closure group (so the matching never takes it for a plan's Task), no date, no description. A held item (Pending) or an UpdateField
/// claim row (another name) is not one.</para>
/// <para><b>D9.</b> Undo (<see cref="UndoService"/>) leaves an untouched claim-only row out: releasing the claim would let the next evaluate
/// create a duplicate (such a row is never a renewal period's). A row of this shape that a person has touched is still checked as touched (fail closed).</para>
/// </remarks>
internal static class ClaimOnlyRow
{
    /// <summary>The name's prefix; the rule key (an id, not client data) follows in parentheses.</summary>
    internal const string NamePrefix = "Recalculation claim";

    /// <summary>The columns a claim-only row never carries.</summary>
    internal static readonly IReadOnlyList<string> AbsentColumns =
    [
        EngineEventColumns.MemberKey, EngineEventColumns.BlockId, EngineEventColumns.ClosureGroup, CreateTaskHandler.TypeCodeColumn,
        AssignedToDefaults.AssignedToAttribute, EventStateColumns.DueDate, EngineEventColumns.FinalDueDate, EngineEventColumns.BaseDate,
        "sprk_description",
    ];

    /// <summary>The columns <see cref="Is"/> reads, besides the ones the check reads (<see cref="EngineRowSeal.ReadColumns"/>).</summary>
    internal static readonly IReadOnlyList<string> ReadColumns =
        [CreateTaskHandler.NameColumn, EngineEventColumns.ConfirmationState, .. AbsentColumns];

    /// <summary>The name of the claim-only row of <paramref name="ruleKey"/>.</summary>
    internal static string NameOf(string ruleKey)
    {
        var name = $"{NamePrefix} ({ruleKey})";
        return name.Length > CreateTaskHandler.NameMaxLength ? name[..CreateTaskHandler.NameMaxLength] : name;
    }

    /// <summary>
    /// The create of the claim-only row holding <paramref name="intentKey"/>, filed under <paramref name="sourceActionId"/>. Task 411c R3 (uac-r2
    /// ruling C): <paramref name="engineRightId"/> is the matched Task's own <c>sprk_engineright</c>, read K3-checked by recalculation's apply
    /// (<see cref="EngineEventColumns.ReadEngineRight"/>), never another lookup.
    /// </summary>
    internal static EngineEventCreate Create(Guid sourceActionId, Guid engineRightId, string intentKey, EngineEventStamp stamp)
    {
        ArgumentNullException.ThrowIfNull(stamp);
        return new EngineEventCreate(sourceActionId, engineRightId, intentKey, stamp, EngineConfirmationState.AutoCreated, EngineConfidenceBand.Green)
        {
            Columns = new Dictionary<string, object?>(StringComparer.Ordinal) { [CreateTaskHandler.NameColumn] = NameOf(stamp.RuleKey) },
            IsTask = false,
        };
    }

    /// <summary>Whether a verified row has the claim-only shape (see the class remarks). Says nothing about whether it was touched.</summary>
    internal static bool Is(VerifiedEngineRow verified)
    {
        ArgumentNullException.ThrowIfNull(verified);
        var row = verified.Row;
        return row.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)?.Value == (int)EngineConfirmationState.AutoCreated
               && string.Equals(row.GetAttributeValue<string>(CreateTaskHandler.NameColumn), NameOf(verified.RuleKey), StringComparison.Ordinal)
               && AbsentColumns.All(column => !Carries(row, column));
    }

    private static bool Carries(Entity row, string column) =>
        row.Attributes.TryGetValue(column, out var value) && value is not null && !(value is string text && string.IsNullOrWhiteSpace(text));
}
