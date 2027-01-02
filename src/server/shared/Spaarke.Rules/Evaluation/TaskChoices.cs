using System.Text;
using NodaTime;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Evaluation;

/// <summary>One Task a person left out when recording an Action.</summary>
/// <remarks>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="LeftOutMember"/>, what an evaluation of a LATER Action reads: a member key and
/// a date. (2) Extension: that one has no right, no seen date and no mark, and an evaluation must not be given them. (3) Cost of doing nothing: a Task that was left out
/// is not recognised in the Action's own plan and is created.</para>
/// </remarks>
public sealed record TaskChoiceEntry
{
    /// <summary>The rule key of the Task. With <see cref="MemberKey"/> it is what a Task of a plan is recognised by; the version is no part of it.</summary>
    public required string RuleKey { get; init; }

    /// <summary>The rule version that planned the Task when the person decided. It stays as it was, whatever version is in force later.</summary>
    public required int RuleVersion { get; init; }

    /// <summary>The block the Task would belong to, as it was when the person decided.</summary>
    public required string BlockId { get; init; }

    /// <summary>The member key of the Task, exactly as the plan spells it.</summary>
    public required string MemberKey { get; init; }

    /// <summary>The right the Task would be on, as the host spells its id.</summary>
    public required string RightId { get; init; }

    /// <summary>The due date the person saw.</summary>
    public required LocalDate SeenDueDate { get; init; }

    /// <summary>The person's reason; null when there is none. Never blank.</summary>
    public string? Reason { get; init; }

    /// <summary>True when the entry does not count: the first run planned the Task with another date than the person saw, so the Task was created.</summary>
    public bool NotCounted { get; init; }

    // The synthesized PrintMembers would call LocalDate.ToString(), which depends on the thread culture (RulesPurityTests). The reason is not printed: only that there is one.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("RuleKey = ").Append(RuleKey)
            .Append(", RuleVersion = ").Append(RuleVersion.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Append(", BlockId = ").Append(BlockId)
            .Append(", MemberKey = ").Append(MemberKey)
            .Append(", RightId = ").Append(RightId)
            .Append(", SeenDueDate = ").Append(RuleDateText.Iso(SeenDueDate))
            .Append(", HasReason = ").Append(Reason is not null)
            .Append(", NotCounted = ").Append(NotCounted);
        return true;
    }
}

/// <summary>The Tasks a person left out when recording ONE Action.</summary>
/// <param name="ActionId">The Action, spelled as <see cref="PlanSource.ActionId"/>. A choice never says anything about another Action.</param>
/// <param name="Entries">The Tasks left out.</param>
public sealed record TaskChoice(string ActionId, IReadOnlyList<TaskChoiceEntry> Entries);

/// <summary>A Task of the plan that is not created, and the entry that says so.</summary>
public sealed record LeftOutTask(CreateTaskIntent Task, TaskChoiceEntry Entry);

/// <summary>What a plan comes to under the Action's own choice (<see cref="TaskChoices.Apply"/>).</summary>
public sealed class TaskChoiceResult
{
    /// <summary>The plan's intents without the left-out Tasks, in plan order. Every other intent is in it, whatever the choice says.</summary>
    public required IReadOnlyList<PlanIntent> Intents { get; init; }

    /// <summary>The Tasks that are not created, in plan order.</summary>
    public required IReadOnlyList<LeftOutTask> LeftOut { get; init; }

    /// <summary>
    /// The entries that turned out not to count, for the host to mark (<see cref="TaskChoiceEntry.NotCounted"/>): their Task has another date than the person saw, and is in
    /// <see cref="Intents"/>. Entries that are marked already are not named again.
    /// </summary>
    public required IReadOnlyList<TaskChoiceEntry> NotCounted { get; init; }
}

/// <summary>One Task a person asks to leave out.</summary>
/// <param name="TaskId">The Task in the plan the person saw (<see cref="PlanIntent.IntentId"/>).</param>
/// <param name="SeenDueDate">The due date the person saw.</param>
/// <param name="Reason">The person's reason; blank is none.</param>
public sealed record TaskChoiceRequest(string TaskId, LocalDate SeenDueDate, string? Reason)
{
    // As TaskChoiceEntry: no date in the thread's culture, and no reason.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("TaskId = ").Append(TaskId)
            .Append(", SeenDueDate = ").Append(RuleDateText.Iso(SeenDueDate))
            .Append(", HasReason = ").Append(!string.IsNullOrWhiteSpace(Reason));
        return true;
    }
}

/// <summary>What <see cref="TaskChoices.Check"/> says of a requested choice.</summary>
public enum TaskChoiceVerdict
{
    /// <summary>Refused: a Task is not in the plan, cannot be left out, or has another date than the person saw. One answer for all three.</summary>
    NotAsPlanned = 0,

    /// <summary>Refused: a Task needs a reason (<see cref="LeftOutTasks.NeedsReason"/>) and has none.</summary>
    ReasonNeeded,

    /// <summary>Refused: a Task is named twice.</summary>
    Duplicate,

    /// <summary>Every Task can be left out as asked.</summary>
    Accepted,
}

/// <summary>The answer about a requested choice.</summary>
/// <param name="Verdict">What was decided.</param>
/// <param name="Entries">What to store, in the order asked; empty unless the choice is accepted.</param>
public sealed record TaskChoiceCheck(TaskChoiceVerdict Verdict, IReadOnlyList<TaskChoiceEntry> Entries);

/// <summary>
/// What a person's choice to leave out Tasks does to the plan of the Action it was made for. <see cref="Apply"/> is the ONE function that takes left-out Tasks out of a
/// plan: the executor, the recalculation, the preview and the timeline all call it, so all four show and do the same.
/// </summary>
/// <remarks>
/// <para>Here and not in the BFF, because the timeline and the preview are made from this library too, and every host of them reaches it. Pure.</para>
/// <para><b>What a later Action's evaluation reads</b> is something else: <see cref="EvaluationContext.LeftOut"/>.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="LeftOutTasks"/> answers what leaving out a Task means for later ones and whether
/// a reason is needed. (2) Extension: that one reads a rule document, not a plan; its reason rule is used here. (3) Cost of doing nothing: each of the four
/// readers decides on its own which Tasks are left out, and a Task is created that the preview did not show, or the other way round.</para>
/// </remarks>
public static class TaskChoices
{
    /// <summary>
    /// Whether <paramref name="intent"/> is of a kind a person can leave out: a Task that is work. Never: any other kind of intent and a system Action, a Task of a renewal period,
    /// a Task on one of two alternative sides, and a Task that is created closed. (Every Task that is left by this has a block and a due date.)
    /// </summary>
    public static bool CanBeLeftOut(PlanIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        return intent is CreateTaskIntent { EventKind: PlanEventKind.Task, Alternative: null, ClosedOutcome: null, DueDate: not null, BlockId: not null }
               && !CycleMemberKeys.IsOfPeriod(intent.MemberKey);
    }

    /// <summary>Whether <paramref name="task"/> is left out only with a reason (<see cref="LeftOutTasks.NeedsReason"/>). <see cref="Check"/> asks it, and a preview that says so.</summary>
    /// <param name="task">A Task of a plan.</param>
    /// <param name="catalog">The catalog of the release the plan was made with.</param>
    public static bool NeedsReason(CreateTaskIntent task, CatalogSet catalog)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(catalog);
        return LeftOutTasks.NeedsReason(task.TaskClass, catalog.FindTaskType(task.TypeCode)?.Category);
    }

    /// <summary>
    /// The plan's intents without the Tasks that <paramref name="choice"/> leaves out, and which those are. A Task is left out when an entry that counts names its right, its rule
    /// key and its exact member key, whatever the rule version. So a Task that a later Action adds to a block is not left out because the Task it is about was.
    /// </summary>
    /// <param name="plan">The plan of the Action.</param>
    /// <param name="choice">The Action's own choice; null when there is none. The choice of another Action changes nothing.</param>
    /// <param name="rightId">The right the plan is for, spelled as <see cref="TaskChoiceEntry.RightId"/>.</param>
    /// <param name="firstRun">
    /// True for the first run of the Action, which creates its Tasks: there the date must be the one the person saw too. Another date means that the Task is created, and its entry
    /// is named in <see cref="TaskChoiceResult.NotCounted"/>. False for every later run: a date that changed since does not bring the Task back.
    /// </param>
    public static TaskChoiceResult Apply(OutcomePlan plan, TaskChoice? choice, string rightId, bool firstRun)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(rightId);

        var entries = choice is not null && string.Equals(choice.ActionId, plan.Source.ActionId, StringComparison.Ordinal)
            ? choice.Entries.Where(entry => !entry.NotCounted && string.Equals(entry.RightId, rightId, StringComparison.Ordinal)).ToList()
            : [];
        if (entries.Count == 0)
        {
            return new TaskChoiceResult { Intents = plan.Intents, LeftOut = [], NotCounted = [] };
        }

        var kept = new List<PlanIntent>();
        var leftOut = new List<LeftOutTask>();
        var notCounted = new List<TaskChoiceEntry>();
        foreach (var intent in plan.Intents)
        {
            if (intent is not CreateTaskIntent task || !CanBeLeftOut(task) || entries.Find(entry => Names(entry, task)) is not { } entry)
            {
                kept.Add(intent);
            }
            else if (firstRun && task.DueDate != entry.SeenDueDate)
            {
                kept.Add(intent);
                notCounted.Add(entry);
            }
            else
            {
                leftOut.Add(new LeftOutTask(task, entry));
            }
        }

        return new TaskChoiceResult { Intents = kept, LeftOut = leftOut, NotCounted = notCounted };
    }

    /// <summary>
    /// Checks what a person asks to leave out against a plan made just now, and gives the entries to store. A Task that is not in the plan, one that cannot be left out and one
    /// with another date get the same answer, with nothing that tells them apart.
    /// </summary>
    /// <param name="plan">The plan as it is now.</param>
    /// <param name="rightId">The right the plan is for.</param>
    /// <param name="catalog">The catalog of the release the plan was made with.</param>
    /// <param name="requested">What the person asks for. Nothing asked is accepted, with no entries.</param>
    public static TaskChoiceCheck Check(OutcomePlan plan, string rightId, CatalogSet catalog, IReadOnlyList<TaskChoiceRequest> requested)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(rightId);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(requested);

        if (requested.Select(request => request.TaskId).Distinct(StringComparer.Ordinal).Count() != requested.Count)
        {
            return new TaskChoiceCheck(TaskChoiceVerdict.Duplicate, []);
        }

        var asked = new List<(CreateTaskIntent Task, TaskChoiceRequest Request)>();
        foreach (var request in requested)
        {
            if (plan.Intents.FirstOrDefault(intent => string.Equals(intent.IntentId, request.TaskId, StringComparison.Ordinal)) is not CreateTaskIntent task
                || !CanBeLeftOut(task) || task.DueDate != request.SeenDueDate)
            {
                return new TaskChoiceCheck(TaskChoiceVerdict.NotAsPlanned, []);
            }

            asked.Add((task, request));
        }

        if (asked.Exists(item => string.IsNullOrWhiteSpace(item.Request.Reason) && NeedsReason(item.Task, catalog)))
        {
            return new TaskChoiceCheck(TaskChoiceVerdict.ReasonNeeded, []);
        }

        return new TaskChoiceCheck(TaskChoiceVerdict.Accepted, asked.Select(item => new TaskChoiceEntry
        {
            RuleKey = item.Task.Rule.RuleKey,
            RuleVersion = item.Task.Rule.Version,
            BlockId = item.Task.BlockId!,
            MemberKey = item.Task.MemberKey,
            RightId = rightId,
            SeenDueDate = item.Request.SeenDueDate,
            Reason = string.IsNullOrWhiteSpace(item.Request.Reason) ? null : item.Request.Reason,
        }).ToList());
    }

    private static bool Names(TaskChoiceEntry entry, CreateTaskIntent task) =>
        string.Equals(entry.RuleKey, task.Rule.RuleKey, StringComparison.Ordinal) && string.Equals(entry.MemberKey, task.MemberKey, StringComparison.Ordinal);
}
