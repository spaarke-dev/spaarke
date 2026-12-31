using NodaTime.Text;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Interactive;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>
/// What an Action that is not recorded yet would bring, for the person who is about to record it and may leave out Tasks (spaarke-rules-engine-r1 task 408b-2). Made of the plan
/// <see cref="TaskChoiceDoor.CheckAsync"/> compares a list with, so <see cref="PreviewedTask.TaskId"/> and <see cref="PreviewedTask.DueDate"/> are sent back as they are here.
/// </summary>
/// <remarks>
/// <para><b>What it does not say.</b> It is made from what the person can read, and says nothing about a plan made from more; there is no code and no count. A fact that is not there and one the
/// person cannot read are named alike. No value of a fact is in it.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="InteractivePreviewResponse"/>, the explained plan of an Action that is recorded. (2) Extension: that
/// one needs the Action's row, prints the facts a rule read and says neither what can be left out nor what goes with it. (3) Cost of doing nothing: a person leaves out Tasks they were
/// never shown.</para>
/// </remarks>
/// <param name="CanLeaveOut">Whether Tasks can be left out here at all. False: the Tasks are shown, and a list of them is refused.</param>
/// <param name="Tasks">The Tasks, in plan order. A Task that is created closed is not there.</param>
/// <param name="Stays">Everything else the plan does. None of it can be left out.</param>
/// <param name="LaterTasks">The later Tasks that depend on <paramref name="Tasks"/>, block by block; a block without later Tasks is not there.</param>
/// <param name="UnavailableFacts">The names of the facts that are not known or that the person cannot read. What depends on one of them is not in the plan, or not certain.</param>
internal sealed record TaskChoicePreview(
    bool CanLeaveOut, IReadOnlyList<PreviewedTask> Tasks, IReadOnlyList<PreviewedEffect> Stays, IReadOnlyList<PreviewedLaterTasks> LaterTasks, IReadOnlyList<string> UnavailableFacts)
{
    /// <summary>The preview of <paramref name="draft"/>. Pure.</summary>
    /// <param name="draft">The plan and what it was made with.</param>
    /// <param name="canLeaveOut"><see cref="CanLeaveOut"/>.</param>
    /// <param name="alsoUnavailable">More fact names the person cannot read.</param>
    internal static TaskChoicePreview Of(DraftedPlan draft, bool canLeaveOut, IEnumerable<string> alsoUnavailable)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(alsoUnavailable);
        var tasks = new List<PreviewedTask>();
        var stays = new List<PreviewedEffect>();
        foreach (var intent in draft.Plan.Intents)
        {
            if (intent is not CreateTaskIntent create)
            {
                stays.Add(new PreviewedEffect(intent.Kind.ToString(), intent.MemberKey));
            }
            else if (create.ClosedOutcome is not null)
            {
                // The closed record of a renewal period that is not paid: no work for anybody, beside the Tasks of the other side.
            }
            else if (create.EventKind != PlanEventKind.Task)
            {
                stays.Add(new PreviewedEffect(create.EventKind.ToString(), create.TypeCode));
            }
            else
            {
                var offered = TaskChoices.CanBeLeftOut(create);
                tasks.Add(new PreviewedTask(
                    create.IntentId,
                    create.DueDate is { } due ? LocalDatePattern.Iso.Format(due) : null,
                    NameOf(create.TypeCode, draft.Catalog),
                    create.TaskClass?.ToString(),
                    offered,
                    offered && TaskChoices.NeedsReason(create, draft.Catalog),
                    create.Alternative?.ToString()));
            }
        }

        var later = LeftOutTasks.RelationsOfPlan(draft.Plan, draft.Rules).Select(block => new PreviewedLaterTasks(
            block.TaskIds,
            [.. block.Later.Select(one => new PreviewedLaterTask(NameOf(one.Member.TaskType, draft.Catalog), one.Member.Class.ToString(), one.OnMissOrOutcomeOf, one.OnCompletionDateOf))]));

        return new TaskChoicePreview(
            canLeaveOut, tasks, stays, [.. later], [.. draft.UnavailableFacts.Concat(alsoUnavailable).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]);
    }

    private static string NameOf(string typeCode, CatalogSet catalog) => catalog.FindTaskType(typeCode)?.Label ?? typeCode;
}

/// <summary>One Task of the plan.</summary>
/// <param name="TaskId">Its id in the plan of the Action with the id it will have (<see cref="LeaveOutRequest.TaskId"/>).</param>
/// <param name="DueDate">Its due date, <c>yyyy-MM-dd</c> (<see cref="LeaveOutRequest.DueDate"/>).</param>
/// <param name="Name">The name of its Task type; the type's code when the catalog has none.</param>
/// <param name="TaskClass">Mandatory, Recommended or Optional; null when the rule gives none.</param>
/// <param name="CanBeLeftOut">Whether it is a Task that can be left out (<see cref="TaskChoices.CanBeLeftOut"/>), where Tasks can be left out at all.</param>
/// <param name="ReasonRequired">Whether it is left out only with a reason (<see cref="TaskChoices.NeedsReason"/>). False when it cannot be left out.</param>
/// <param name="Alternative">The side of a renewal period it is on, of which one at most is created; null for every other Task.</param>
internal sealed record PreviewedTask(string TaskId, string? DueDate, string Name, string? TaskClass, bool CanBeLeftOut, bool ReasonRequired, string? Alternative);

/// <summary>Something the plan does beside creating a Task.</summary>
/// <param name="Kind">The kind of the intent (<c>UpdateField</c>, <c>Notify</c>, <c>CloseTask</c>, ...), or <c>SystemAction</c>.</param>
/// <param name="Key">What tells it from another one of its kind: a field, a template, a purpose, an Action type. Never a value.</param>
internal sealed record PreviewedEffect(string Kind, string Key);

/// <summary>
/// The later Tasks of one block. With a set of Tasks left out: a later Task never comes when the set has one of the Tasks it names, or all of <paramref name="TaskIds"/>; when the set has only
/// others of them, it comes only while another Task of the block is open; when it has none of them, nothing changes for the block.
/// </summary>
/// <param name="TaskIds">Every Task the plan creates in the block.</param>
/// <param name="Later">Its later Tasks.</param>
internal sealed record PreviewedLaterTasks(IReadOnlyList<string> TaskIds, IReadOnlyList<PreviewedLaterTask> Later);

/// <summary>A Task that a later event may bring.</summary>
/// <param name="Name">As <see cref="PreviewedTask.Name"/>.</param>
/// <param name="TaskClass">As <see cref="PreviewedTask.TaskClass"/>.</param>
/// <param name="OnMissOrOutcomeOf">The Tasks on whose miss or outcome it starts (<see cref="LaterTaskRelation.OnMissOrOutcomeOf"/>).</param>
/// <param name="OnCompletionDateOf">The Tasks whose completion date it is calculated from (<see cref="LaterTaskRelation.OnCompletionDateOf"/>).</param>
internal sealed record PreviewedLaterTask(string Name, string TaskClass, IReadOnlyList<string> OnMissOrOutcomeOf, IReadOnlyList<string> OnCompletionDateOf);
