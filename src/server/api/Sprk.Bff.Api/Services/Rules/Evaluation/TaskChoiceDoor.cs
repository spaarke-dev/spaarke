using System.Globalization;
using System.Security.Claims;
using System.Text;
using NodaTime;
using NodaTime.Text;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Interactive;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>One Task a person asks not to be created when they record an Action (task 408b-2). Whoever sends it is the person: a request names none.</summary>
/// <param name="TaskId">The Task, by its intent id in the plan of the Action that will be recorded.</param>
/// <param name="DueDate">The due date the person saw, <c>yyyy-MM-dd</c>.</param>
/// <param name="Reason">The person's reason. Some Tasks need one.</param>
public sealed record LeaveOutRequest(string? TaskId, string? DueDate, string? Reason = null)
{
    // The reason is not printed: only that there is one.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("TaskId = ").Append(TaskId).Append(", DueDate = ").Append(DueDate).Append(", HasReason = ").Append(!string.IsNullOrWhiteSpace(Reason));
        return true;
    }
}

/// <summary>What <see cref="TaskChoiceDoor.CheckAsync"/> says. <see cref="Unavailable"/> is the default on purpose.</summary>
internal enum TaskChoiceDoorOutcome
{
    /// <summary>The plan could not be made now, so nothing can be said about the Tasks. The same call may be made again.</summary>
    Unavailable = 0,

    /// <summary>
    /// No Task can be left out here: <see cref="TaskChoiceDoor.IsOpen"/>, or an environment that cannot keep a reason (<see cref="RunRecorder.CanKeepReasonsAsync"/>). The same answer
    /// whatever is asked.
    /// </summary>
    NotAvailable,

    /// <summary>The list is malformed: too long, or an entry without a Task or a date, or with a reason that is too long.</summary>
    Invalid,

    /// <summary><see cref="TaskChoiceVerdict.NotAsPlanned"/>.</summary>
    NotAsPlanned,

    /// <summary><see cref="TaskChoiceVerdict.ReasonNeeded"/>.</summary>
    ReasonNeeded,

    /// <summary><see cref="TaskChoiceVerdict.Duplicate"/>.</summary>
    Duplicate,

    /// <summary>More than one choice row holds, with the reasons.</summary>
    TooLarge,

    /// <summary>Every Task can be left out as asked.</summary>
    Accepted,
}

/// <summary>The answer about a list. <paramref name="Entries"/> is what to store, and empty unless it was accepted.</summary>
internal sealed record TaskChoiceDoorAnswer(TaskChoiceDoorOutcome Outcome, IReadOnlyList<TaskChoiceEntry> Entries)
{
    internal static TaskChoiceDoorAnswer Refused(TaskChoiceDoorOutcome outcome) => new(outcome, []);
}

/// <summary>
/// The check that every place where a person records an Action makes of the Tasks they leave out (spaarke-rules-engine-r1 task 408b-2), before anything is written: the list is
/// compared with the plan the Action will have, made just now as that person. And the preview of that plan (<see cref="PreviewAsync"/>). Writes nothing.
/// </summary>
/// <remarks>
/// <para><b>Off.</b> The executor calls <see cref="TaskChoices.Apply"/>; <see cref="AppliedByTheExecutor"/> stays false until its other conditions are met. Without that call a Task that was
/// left out would be created all the same. Enforced by <c>TaskChoiceDoorGuardTests</c>.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="InteractiveRulesService.DraftAsync"/> makes the plan and <see cref="TaskChoices.Check"/>
/// compares; <see cref="RunRecorder"/> stores. (2) Extension: none of them reads a request, and the places that record an Action would each write the bounds, the dates and the switch
/// again. (3) Cost of doing nothing: a person cannot leave out a Task.</para>
/// </remarks>
internal sealed class TaskChoiceDoor
{
    /// <summary>
    /// The one switch. It may become true when the executor's first run of an Action calls <see cref="TaskChoices.Apply"/> with the stored choice, and not before; and in no
    /// environment where <c>sprk_event.sprk_candidatepayload</c> or <c>sprk_processingjob.sprk_taskchoicereasons</c> is missing, not field-secured, or audited: both hold what a person
    /// wrote as a reason, the first until the choice row has it.
    /// </summary>
    /// <remarks>
    /// The value is the same in every environment, so the order is part of the release: in EACH environment <c>Deploy-RulesEventSchema.ps1</c> (with
    /// <c>-SecureCandidatePayload</c> where the column exists already) and <c>Deploy-RulesTaskChoiceReasonColumn.ps1</c> are applied and their <c>-Verify</c>, which asks for the field
    /// security and the auditing of the two columns, ends with 0 before a server with the switch on is deployed there: so before the first list with a reason. A server that comes
    /// before the second script accepts no list (<see cref="CheckAsync"/>); it does not ask about the auditing.
    /// </remarks>
    internal const bool AppliedByTheExecutor = false;

    /// <summary>
    /// Whether the closing of a Task takes a list. The closings' own switch, apart from <see cref="AppliedByTheExecutor"/>: neither opens the other's door. Not a setting: the
    /// doors of all environments are one release's. Enforced by <c>TaskChoiceDoorGuardTests</c>.
    /// </summary>
    /// <remarks>
    /// It may become true when, in EACH environment, the scheduled job <c>rules-task-close-finish</c> (<c>TaskCloseFinishJob</c>, registered disabled) is enabled before a server with the switch on is
    /// deployed there, and the reasons' column is as <see cref="AppliedByTheExecutor"/> says.
    /// </remarks>
    internal const bool ClosingAcceptsAList = false;

    /// <summary>The most Tasks of one list.</summary>
    internal const int MaxTasks = 50;

    /// <summary>The longest reason, in characters.</summary>
    internal const int MaxReasonLength = 500;

    /// <summary>The longest intent id that is compared.</summary>
    internal const int MaxTaskIdLength = 200;

    private readonly IServiceProvider _services;
    private readonly ILogger<TaskChoiceDoor> _logger;

    /// <param name="services">The request's scope: the service that makes the plan cannot be built where the fact source is not configured, so it is asked for only when it is needed.</param>
    /// <param name="logger">The log.</param>
    public TaskChoiceDoor(IServiceProvider services, ILogger<TaskChoiceDoor> logger)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Whether Tasks can be left out. Set by tests only.</summary>
    internal bool IsOpen { get; init; } = AppliedByTheExecutor;

    /// <summary>Whether Tasks can be left out when a Task is closed. Set by tests only.</summary>
    internal bool ClosingTakesAList { get; init; } = ClosingAcceptsAList;

    /// <summary>Whether <paramref name="asked"/> asks for anything. An empty list is no list.</summary>
    internal static bool Asks(IReadOnlyList<LeaveOutRequest>? asked) => asked is { Count: > 0 };

    /// <summary>Checks <paramref name="asked"/> against the plan of <paramref name="action"/> as it is now.</summary>
    /// <param name="asked">What the person asks for; at least one.</param>
    /// <param name="action">The Action, with the id it will have (<c>"D"</c>).</param>
    /// <param name="rightId">The right it is about.</param>
    /// <param name="user">The signed-in person.</param>
    /// <param name="person">Their <c>systemuser</c>.</param>
    /// <param name="ct">The cancellation token.</param>
    internal Task<TaskChoiceDoorAnswer> CheckAsync(
        IReadOnlyList<LeaveOutRequest> asked, EvaluationAction action, Guid rightId, ClaimsPrincipal user, Guid person, CancellationToken ct) =>
        CheckAsync(IsOpen, asked, action, rightId, user, person, ct);

    /// <summary>
    /// <see cref="CheckAsync(IReadOnlyList{LeaveOutRequest}, EvaluationAction, Guid, ClaimsPrincipal, Guid, CancellationToken)"/> for the completion Action of a Task that is about to be closed: the
    /// same check, behind <see cref="ClosingTakesAList"/> alone.
    /// </summary>
    internal Task<TaskChoiceDoorAnswer> CheckClosingAsync(
        IReadOnlyList<LeaveOutRequest> asked, EvaluationAction action, Guid rightId, ClaimsPrincipal user, Guid person, CancellationToken ct) =>
        CheckAsync(ClosingTakesAList, asked, action, rightId, user, person, ct);

    private async Task<TaskChoiceDoorAnswer> CheckAsync(
        bool isOpen, IReadOnlyList<LeaveOutRequest> asked, EvaluationAction action, Guid rightId, ClaimsPrincipal user, Guid person, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(asked);
        ArgumentNullException.ThrowIfNull(action);
        if (!isOpen)
            return TaskChoiceDoorAnswer.Refused(TaskChoiceDoorOutcome.NotAvailable);
        if (await ReasonsRefusalAsync(rightId, ct).ConfigureAwait(false) is { } refused)
            return TaskChoiceDoorAnswer.Refused(refused);
        if (Parse(asked) is not { } requested)
            return TaskChoiceDoorAnswer.Refused(TaskChoiceDoorOutcome.Invalid);

        if (await PlanAsync(action, rightId, user, ct).ConfigureAwait(false) is not { } draft)
            return TaskChoiceDoorAnswer.Refused(TaskChoiceDoorOutcome.Unavailable);

        var check = TaskChoices.Check(draft.Plan, rightId.ToString("D", CultureInfo.InvariantCulture), draft.Catalog, requested);
        return check.Verdict switch
        {
            TaskChoiceVerdict.Accepted => RunRecorder.TaskChoiceFits(Guid.ParseExact(action.ActionId, "D"), rightId, action.TypeCode, person, check.Entries)
                ? new TaskChoiceDoorAnswer(TaskChoiceDoorOutcome.Accepted, check.Entries)
                : TaskChoiceDoorAnswer.Refused(TaskChoiceDoorOutcome.TooLarge),
            TaskChoiceVerdict.Duplicate => TaskChoiceDoorAnswer.Refused(TaskChoiceDoorOutcome.Duplicate),
            TaskChoiceVerdict.ReasonNeeded => TaskChoiceDoorAnswer.Refused(TaskChoiceDoorOutcome.ReasonNeeded),
            _ => TaskChoiceDoorAnswer.Refused(TaskChoiceDoorOutcome.NotAsPlanned),
        };
    }

    /// <summary>
    /// What <paramref name="action"/> would bring, for the person who is about to record it: the plan <see cref="CheckAsync"/> compares a list with. Null when it cannot be told now, whole or in
    /// part. The caller of this method has decided already that the person may record the Action.
    /// </summary>
    /// <param name="action">The Action, as for <see cref="CheckAsync"/>; for the closing of a Task with what it is about.</param>
    /// <param name="rightId">The right it is about.</param>
    /// <param name="user">The signed-in person.</param>
    /// <param name="person">Their <c>systemuser</c>.</param>
    /// <param name="ct">The cancellation token.</param>
    internal Task<TaskChoicePreview?> PreviewAsync(EvaluationAction action, Guid rightId, ClaimsPrincipal user, Guid person, CancellationToken ct) =>
        PreviewAsync(IsOpen, action, rightId, user, person, ct);

    /// <summary><see cref="PreviewAsync(EvaluationAction, Guid, ClaimsPrincipal, Guid, CancellationToken)"/> for the closing of a Task: the same preview, behind <see cref="ClosingTakesAList"/> alone.</summary>
    internal Task<TaskChoicePreview?> PreviewClosingAsync(EvaluationAction action, Guid rightId, ClaimsPrincipal user, Guid person, CancellationToken ct) =>
        PreviewAsync(ClosingTakesAList, action, rightId, user, person, ct);

    private async Task<TaskChoicePreview?> PreviewAsync(bool isOpen, EvaluationAction action, Guid rightId, ClaimsPrincipal user, Guid person, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (await PlanAsync(action, rightId, user, ct).ConfigureAwait(false) is not { } draft
            || await RightStatusFacts.MayReadAsync(_services.GetRequiredService<IGenericEntityService>(), person, rightId, _logger, ct).ConfigureAwait(false) is not { } mayReadStatus)
        {
            return null;
        }

        var refused = isOpen ? await ReasonsRefusalAsync(rightId, ct).ConfigureAwait(false) : TaskChoiceDoorOutcome.NotAvailable;
        return refused == TaskChoiceDoorOutcome.Unavailable ? null : TaskChoicePreview.Of(draft, canLeaveOut: refused is null, mayReadStatus ? [] : RightStatusFacts.Names);
    }

    /// <summary>The plan of <paramref name="action"/> as it is now, for a list and for a preview alike; null when it cannot be made.</summary>
    private async Task<DraftedPlan?> PlanAsync(EvaluationAction action, Guid rightId, ClaimsPrincipal user, CancellationToken ct)
    {
        try
        {
            var answer = await _services.GetRequiredService<InteractiveRulesService>().DraftAsync(action, rightId, user, ct).ConfigureAwait(false);
            if (answer.Value is null)
                _logger.LogWarning("[RULES-CHOICE] right {RightId}: the plan of the Action cannot be made ({Code}); nothing was stored.", rightId, answer.Refusal?.ErrorCode ?? "not_found");
            return answer.Value;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-CHOICE] right {RightId}: the plan of the Action could not be made ({ExceptionType}); nothing was stored.", rightId, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Why this environment takes no list now; null when it can keep the reasons. Asked for every list, also one without a reason.</summary>
    private async Task<TaskChoiceDoorOutcome?> ReasonsRefusalAsync(Guid rightId, CancellationToken ct)
    {
        try
        {
            if (await _services.GetRequiredService<RunRecorder>().CanKeepReasonsAsync(ct).ConfigureAwait(false))
                return null;
            _logger.LogError("[RULES-CHOICE] right {RightId}: {Column} is missing or not field-secured; no Task can be left out, and nothing was stored.", rightId, TaskChoiceReasons.Column);
            return TaskChoiceDoorOutcome.NotAvailable;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-CHOICE] right {RightId}: {Column} could not be looked up ({ExceptionType}); nothing was stored.", rightId, TaskChoiceReasons.Column, ex.GetType().Name);
            return TaskChoiceDoorOutcome.Unavailable;
        }
    }

    /// <summary>The list as <see cref="TaskChoices.Check"/> takes it; null when it is malformed.</summary>
    private static List<TaskChoiceRequest>? Parse(IReadOnlyList<LeaveOutRequest> asked)
    {
        if (asked.Count > MaxTasks)
            return null;
        var requested = new List<TaskChoiceRequest>(asked.Count);
        foreach (var one in asked)
        {
            if (one is null || string.IsNullOrWhiteSpace(one.TaskId) || one.TaskId.Length > MaxTaskIdLength || one.Reason is { Length: > MaxReasonLength }
                || one.DueDate is not { Length: 10 } text || LocalDatePattern.Iso.Parse(text) is not { Success: true, Value: var due })
            {
                return null;
            }

            requested.Add(new TaskChoiceRequest(one.TaskId, due, one.Reason?.Trim()));
        }

        return requested;
    }
}
